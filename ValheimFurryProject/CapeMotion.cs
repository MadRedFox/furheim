using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace ValheimFurryProject;

// Пока Magica строит сетку или отключена, используем пружину для каждой полы.
internal sealed class CapeMotion
{
    private static readonly Dictionary<string, ConfigEntry<bool>> Physics = new();
    private SplitCapeCloth? _cloth;
    private readonly SkinnedMeshRenderer _cape;
    private readonly Transform _actor;
    private readonly Transform? _tail, _tip;
    private readonly int _left, _right, _knee, _bend;
    private Vector3 _position, _forward;
    private Vector2 _lift, _velocity;
    private bool _started;

    internal static void Init(ConfigFile config)
    {
        foreach (string item in new[] { "DeerHide", "TrollHide", "Wolf", "Lox" })
        {
            var setting = config.Bind("Capes", item, true,
                "Use Magica Cloth 2 on this fitted split cape. Re-equip the cape after changing this setting.");
            Physics[$"Cape{item}_beast_F"] = Physics[$"Cape{item}_beast_M"] = setting;
            Physics[$"Cape{item}_deer_beast_F"] = Physics[$"Cape{item}_deer_beast_M"] = setting;
            Physics[$"Cape{item}_dragon_beast_F"] = Physics[$"Cape{item}_dragon_beast_M"] = setting;
        }
    }

    internal static CapeMotion? Bind(SkinnedMeshRenderer cape, Transform instance, string source)
    {
        var mesh = cape.sharedMesh;
        int left = mesh.GetBlendShapeIndex("Cape Sweep L");
        int right = mesh.GetBlendShapeIndex("Cape Sweep R");
        if (left < 0 && right < 0) return null;
        if (left < 0 || right < 0)
        {
            Plugin.Log.LogWarning($"[CapeMotion] Incomplete sweep pair on {mesh.name}.");
            return null;
        }
        var motion = new CapeMotion(cape, instance, left, right);
        if (Physics.TryGetValue(source, out var setting) && setting.Value &&
            mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1))
        {
            motion._cloth = cape.gameObject.AddComponent<SplitCapeCloth>();
            motion._cloth.Bind(cape, instance, source.EndsWith("_beast_M", System.StringComparison.Ordinal));
        }
        return motion;
    }

    private CapeMotion(SkinnedMeshRenderer cape, Transform instance, int left, int right)
    {
        _cape = cape;
        _actor = instance.parent;
        _tail = BeastBodyPatch.FindExact(instance, "Tail");
        _tip = BeastBodyPatch.FindExact(instance, "Tail4");
        _left = left;
        _right = right;
        _knee = cape.sharedMesh.GetBlendShapeIndex("Seat Knee R");
        _bend = cape.sharedMesh.GetBlendShapeIndex("Seat Bend L");
    }

    internal void Release()
    {
        if (_cloth != null) _cloth.Release();
    }

    internal void Reset()
    {
        if (_cloth != null) _cloth.Suspend();
        ResetSweep();
    }

    private void ResetSweep()
    {
        if (!_started) return;
        _started = false;
        _velocity = _lift = Vector2.zero;
        if (_cape == null) return;
        _cape.SetBlendShapeWeight(_left, 0);
        _cape.SetBlendShapeWeight(_right, 0);
    }

    internal void Step(float dt)
    {
        if (_cape == null || _actor == null || !_cape.enabled || !_cape.gameObject.activeInHierarchy)
        {
            Reset();
            return;
        }
        if (dt <= 0) return;
        float limit = Mathf.Clamp01(1 - .05f * Mathf.Max(Weight(_knee), Weight(_bend)));
        if (_cloth != null && _cloth.Pose(limit))
        {
            ResetSweep();
            return;
        }
        var forward = _actor.forward;
        var position = _actor.position;
        var offset = position - _position;
        if (!_started || dt > .25f || offset.sqrMagnitude > 4f)
        {
            ResetSweep();
            _started = true;
            _position = position;
            _forward = forward;
            return;
        }

        var right = _actor.right;
        float turn = -Vector3.Dot(_forward, right) / dt;
        _position = position;
        _forward = forward;
        var speed = offset / dt;
        float drag = Mathf.Clamp01(Vector3.Dot(speed, forward) * .13f);
        float side = turn * .12f - Vector3.Dot(speed, right) * .14f;
        if (_tip != null && _tail != null)
        {
            float sway = Vector3.Dot(_tip.position - _tail.position, right);
            side += Mathf.Sign(sway) * Mathf.Max(0, Mathf.Abs(sway) - .025f) * 4;
        }

        // При посадке и подъёме позу задают корректирующие формы. Ограничение
        // применяется после сглаживания, чтобы инерция не увела ткань в хвост.
        var goal = new Vector2(Mathf.Clamp01(drag - side), Mathf.Clamp01(drag + side));
        _lift = Vector2.SmoothDamp(_lift, goal, ref _velocity, .18f, Mathf.Infinity, dt);
        _cape.SetBlendShapeWeight(_left, 100 * limit * Mathf.Clamp01(_lift.x));
        _cape.SetBlendShapeWeight(_right, 100 * limit * Mathf.Clamp01(_lift.y));
    }

    private float Weight(int index) => index < 0 ? 0 : _cape.GetBlendShapeWeight(index);
}
