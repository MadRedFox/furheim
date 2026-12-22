using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

internal sealed class CatEarMotion
{
    private const float Range = 15f;
    private const float ScanInterval = .2f;
    private const float Hold = 1.25f;
    private static readonly int Movement = Animator.StringToHash("Movement");
    private static readonly int OnGround = Animator.StringToHash("onGround");
    private static readonly int Forward = Animator.StringToHash("forward_speed");
    private static readonly int Sideways = Animator.StringToHash("sideway_speed");

    private readonly Transform _head;
    private readonly Quaternion _axes;
    private readonly Ear _left, _right;
    private readonly List<Character> _nearby = new();
    private Character? _target;
    private float _nextScan, _combatUntil, _fold;
    private Vector2 _listen;
    private int _frame = -1;

    internal static CatEarMotion? Bind(Transform root)
    {
        var head = Array.Find(root.GetComponentsInChildren<Transform>(true), t => t.name == "Head");
        var left = head?.Find("Ear.L");
        var right = head?.Find("Ear.R");
        var leftTip = left?.Find("EarTip.L");
        var rightTip = right?.Find("EarTip.R");
        if (head == null || left == null || right == null || leftTip == null || rightTip == null)
        {
            Plugin.Log.LogWarning("[CatEarMotion] Missing Cat ear joints. Expressions disabled for this rig.");
            return null;
        }
        return new CatEarMotion(root, head, new Ear(left, leftTip, 1f), new Ear(right, rightTip, -1f));
    }

    private CatEarMotion(Transform root, Transform head, Ear left, Ear right)
    {
        _head = head;
        _left = left;
        _right = right;
        // Оси модели в системе головы фиксируем до переноса позы с викинга.
        _axes = Quaternion.Inverse(head.rotation) * root.rotation;
    }

    private sealed class Ear
    {
        private readonly Transform _root, _tip;
        private readonly float _side;
        private readonly Quaternion _restRoot, _restTip;
        private Quaternion _beforeRoot, _beforeTip;
        private bool _posed;

        internal Ear(Transform root, Transform tip, float side)
        {
            _root = root;
            _tip = tip;
            _side = side;
            _restRoot = root.localRotation;
            _restTip = tip.localRotation;
        }

        internal void Restore()
        {
            if (!_posed) return;
            if (_root != null) _root.localRotation = _beforeRoot;
            if (_tip != null) _tip.localRotation = _beforeTip;
            _posed = false;
        }

        internal void Pose(Quaternion axes, float listen, float fold)
        {
            if (listen <= 0f && fold <= 0f) return;
            _beforeRoot = _root.localRotation;
            _beforeTip = _tip.localRotation;
            _posed = true;
            // В Blender +X влево, +Y назад, +Z вверх. Угол кончика измерен
            // относительно головы после поворота основания, а не вокруг оси кости.
            Quaternion Turn(float pitch, float yaw, float roll) =>
                axes * Quaternion.AngleAxis(_side * roll, Vector3.forward)
                     * Quaternion.AngleAxis(-pitch, Vector3.right)
                     * Quaternion.AngleAxis(-_side * yaw, Vector3.up) * Quaternion.Inverse(axes);

            var baseTurn = Turn(15f * fold, 3f * listen + 5f * fold, 8f * fold);
            var tipTurn = Turn(10f * fold, 15f * listen + 10f * fold, 6f * listen + 25f * fold);
            float damp = fold + .35f * listen;
            var root = baseTurn * Quaternion.Slerp(_beforeRoot, _restRoot, damp);
            _root.localRotation = root;
            _tip.localRotation = Quaternion.Inverse(root) * tipTurn * root * Quaternion.Slerp(_beforeTip, _restTip, damp);
        }
    }

    internal void Restore()
    {
        _left.Restore();
        _right.Restore();
    }

    internal void Reset()
    {
        Restore();
        _target = null;
        _nearby.Clear();
        _nextScan = _combatUntil = _fold = 0f;
        _listen = Vector2.zero;
        _frame = -1;
    }

    internal void Threat(float now) => _combatUntil = now + Hold;

    internal void Step(Player player, float now, float dt, int frame)
    {
        if (Player.m_localPlayer == null || player == BeastBodyPatch.ForeignPreviewTarget ||
            player.m_nview == null || !player.m_nview.IsValid() || player.IsDead())
        {
            Reset();
            return;
        }

        // При повторной синхронизации за один кадр меняется только исходная поза.
        if (_frame != frame && dt > 0f)
        {
            _frame = frame;
            bool acting = player.InAttack() || player.IsBlocking() || player.InDodge() || player.IsStaggering();
            bool idle = !acting && Standing(player.m_animator);
            if (now >= _nextScan && (idle || acting))
            {
                _nextScan = now + ScanInterval;
                Scan(player);
            }
            if (_target != null && (_target.IsDead() ||
                (_target.transform.position - player.transform.position).sqrMagnitude > Range * Range))
                _target = null;
            if (acting && _target != null) Threat(now);
            UpdatePose(idle && _target != null ? _target.GetCenterPoint() - _head.position : Vector3.zero,
                now < _combatUntil, dt);
        }
        Apply();
    }

    private static bool Standing(Animator? animator) =>
        animator != null && animator.isInitialized && animator.runtimeAnimatorController != null &&
        animator.GetBool(OnGround) && !animator.IsInTransition(0) &&
        animator.GetCurrentAnimatorStateInfo(0).shortNameHash == Movement &&
        Mathf.Abs(animator.GetFloat(Forward)) < .15f && Mathf.Abs(animator.GetFloat(Sideways)) < .15f;

    private void Scan(Player player)
    {
        _nearby.Clear();
        Character.GetCharactersInRange(player.transform.position, Range, _nearby);
        Character? best = null;
        float bestScore = float.PositiveInfinity;
        foreach (var other in _nearby)
        {
            if (other == null || other == player || other.IsDead() || other.GetBaseAI() is not MonsterAI ai ||
                !BaseAI.IsEnemy(player, other)) continue;
            float distance = Vector3.Distance(player.transform.position, other.transform.position);
            bool audible = distance < other.GetNoiseRange();
            // Сохраняем выбранную цель, пока другой противник не окажется заметно ближе.
            float score = distance * (other == _target ? .75f : 1f) * (ai.IsAlerted() ? .65f : 1f);
            if (score >= bestScore || (!audible && Physics.Linecast(_head.position, other.GetCenterPoint(),
                    BaseAI.m_viewBlockMask, QueryTriggerInteraction.Ignore))) continue;
            bestScore = score;
            best = other;
        }
        _target = best;
        _nearby.Clear();
    }

    private void UpdatePose(Vector3 direction, bool combat, float dt)
    {
        var local = Quaternion.Inverse(_head.rotation * _axes) * direction;
        float side = Mathf.Atan2(-local.x, local.z) * Mathf.Rad2Deg;
        float angle = Mathf.Abs(side);
        // В заднем секторе подключается второе ухо. На границе +/-180 нет скачка.
        float near = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(4f, 80f, angle));
        float far = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(105f, 180f, angle));
        var goal = side >= 0f ? new Vector2(near, far) : new Vector2(far, near);
        if (combat || local.x * local.x + local.z * local.z < .0001f) goal = Vector2.zero;
        _listen = Vector2.MoveTowards(_listen, goal, dt / (goal == Vector2.zero ? .34f : .16f));
        _fold = Mathf.MoveTowards(_fold, combat ? 1f : 0f, dt / (combat ? .15f : .8f));
    }

    private void Apply()
    {
        float fold = Mathf.SmoothStep(0f, 1f, _fold);
        _left.Pose(_axes, _listen.x * (1f - fold), fold);
        _right.Pose(_axes, _listen.y * (1f - fold), fold);
    }
}

[HarmonyPatch(typeof(Player), "RPC_OnTargeted")]
internal static class CatEarThreatPatch
{
    internal static void Postfix(Player __instance, bool sensed, bool alerted)
    {
        if (!alerted || !sensed || __instance != Player.m_localPlayer) return;
        var rig = __instance.GetComponent<BeastBodyRig>();
        if (rig != null && rig.HideHumanBodyBundle)
            TailPhysics.Expressions(rig.BundleInstance)?.Threat(Time.time);
    }
}
