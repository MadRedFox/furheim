using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ValheimFurryProject;

internal sealed class FittedBraid : MonoBehaviour
{
    private const string First = "ServalPlait01";
    private static readonly string[] Torso = { "Neck", "Spine2", "Spine1", "Spine" };
    private Transform? _head;
    private Transform[] _torso = Array.Empty<Transform>();
    private DynamicBoneChain? _chain;
    private DynamicBoneCollider? _nape, _shoulders, _back;

    internal static int ValidateAndCountTorsoBones(Haircuts.Fit fit, Transform[] bones, int head, BoneWeight[] weights)
    {
        var used = new HashSet<int>();
        foreach (var w in weights)
        {
            used.Add(w.boneIndex0);
            if (w.weight1 > 0) used.Add(w.boneIndex1);
            if (w.weight2 > 0) used.Add(w.boneIndex2);
            if (w.weight3 > 0) used.Add(w.boneIndex3);
        }
        if (used.Any(i => i < 0 || i >= bones.Length || bones[i] == null))
            throw new InvalidDataException("Missing braid bone.");
        var names = new HashSet<string>(used.Select(i => bones[i].name));
        if (!names.Remove("Head")) throw new InvalidDataException("Missing Head weights on braid.");
        if (fit == Haircuts.Fit.Shoulder)
        {
            // В первой версии коса заканчивалась на Spine2. Нижние два сустава работают вместе.
            if (names.Count is not (2 or 4) || !names.SetEquals(Torso.Take(names.Count)))
                throw new InvalidDataException("Expected Neck and Spine2 with optional Spine1 and Spine on shoulder braid.");
            return names.Count;
        }
        var parent = bones[head];
        for (int i = 1; i <= 7; i++)
        {
            string name = $"ServalPlait{i:00}";
            var next = parent.Find(name);
            if (next == null || !names.Remove(name))
                throw new InvalidDataException($"Missing joint or weights for {name}.");
            parent = next;
        }
        if (names.Count != 0)
            throw new InvalidDataException("Unexpected rear braid influences.");
        return 0;
    }

    internal static SkinnedMeshRenderer Create(GameObject mane, Mesh mesh, Transform[] source, int head,
        Matrix4x4 bind, int torsoCount)
    {
        // AttachItem перезаписывает кости всех активных SkinnedMeshRenderer костями викинга.
        // Включаем косу только после вызова, перед штатным обновлением цвета волос.
        mane.SetActive(false);
        var attach = mane.transform.parent;
        var joints = new Dictionary<string, Transform> { ["Head"] = attach };
        for (int i = 0; i < torsoCount; i++)
        {
            var proxy = new GameObject("Hair" + Torso[i]).transform;
            proxy.SetParent(attach, false);
            joints.Add(Torso[i], proxy);
        }
        if (torsoCount == 0)
        {
            var root = Instantiate(source[head].Find(First), attach, false);
            root.name = First;
            foreach (var joint in root.GetComponentsInChildren<Transform>(true))
                joints.Add(joint.name, joint);
        }
        var skin = mane.AddComponent<SkinnedMeshRenderer>();
        skin.sharedMesh = mesh;
        skin.rootBone = attach;
        // Для неиспользуемых индексов полного скелета достаточно корня.
        skin.bones = Array.ConvertAll(source, joint => joint != null && joints.TryGetValue(joint.name, out var mapped)
            ? mapped : attach);
        var bounds = new Bounds(bind.MultiplyPoint3x4(mesh.bounds.center), Vector3.zero);
        foreach (var point in mesh.vertices) bounds.Encapsulate(bind.MultiplyPoint3x4(point));
        bounds.Expand(.7f / Mathf.Abs(source[head].lossyScale.x));
        skin.localBounds = bounds;
        return skin;
    }

    internal void Bind(Transform head)
    {
        if (_head == head) return;
        _chain?.Suspend();
        _head = head;
        var plait = transform.Find(First);
        if (plait == null)
        {
            if (_torso.Length == 0)
                _torso = Torso.Select(name => transform.Find("Hair" + name)).TakeWhile(joint => joint != null).ToArray();
            SyncBody();
            return;
        }
        _nape ??= Capsule("BraidNape");
        _shoulders ??= Capsule("BraidShoulders");
        _back ??= Capsule("BraidBack");
        SyncBody();
        if (_chain != null) return;
        float scale = Mathf.Abs(plait.lossyScale.x);
        var solver = plait.gameObject.AddComponent<DynamicBone>();
        solver.m_Root = plait;
        solver.m_UpdateMode = DynamicBone.UpdateMode.Normal;
        solver.m_UpdateRate = 60f;
        solver.m_Damping = .28f;
        solver.m_Elasticity = .115f;
        solver.m_Stiffness = .77f;
        solver.m_StiffnessDistrib = AnimationCurve.EaseInOut(0f, 1f, 1f, .32f);
        solver.m_Inert = .52f;
        solver.m_Friction = .16f;
        solver.m_Radius = .024f / scale;
        solver.m_RadiusDistrib = AnimationCurve.Linear(0f, 1f, 1f, .72f);
        solver.m_EndLength = 1f;
        solver.m_Gravity = Vector3.down * (.004f / scale);
        solver.m_Force = Vector3.down * (.0008f / scale);
        solver.m_Colliders = new List<DynamicBoneColliderBase> { _nape, _shoulders, _back };
        _chain = new DynamicBoneChain(solver);
    }

    private DynamicBoneCollider Capsule(string label)
    {
        var node = new GameObject(label);
        node.transform.SetParent(transform, false);
        var collider = node.AddComponent<DynamicBoneCollider>();
        collider.m_Direction = DynamicBoneColliderBase.Direction.Y;
        collider.m_Bound = DynamicBoneColliderBase.Bound.Outside;
        return collider;
    }

    private static void Place(DynamicBoneCollider capsule, Transform a, Transform b, float radius)
    {
        var axis = b.position - a.position;
        capsule.transform.SetPositionAndRotation((a.position + b.position) * .5f,
            Quaternion.FromToRotation(Vector3.up, axis));
        float scale = Mathf.Abs(capsule.transform.lossyScale.x);
        capsule.m_Radius = radius / scale;
        capsule.m_Height = (axis.magnitude + 2f * radius) / scale;
    }

    private void SyncBody()
    {
        var neck = _head!.parent;
        // Поправка волос сдвигает всю причёску, но коллайдеры остаются у тела.
        if (_nape == null)
        {
            var offset = transform.position - _head.position;
            var joint = neck;
            foreach (var proxy in _torso)
            {
                proxy.SetPositionAndRotation(joint.position + offset, joint.rotation);
                joint = joint.parent;
            }
            return;
        }
        var chest = neck.parent;
        Place(_nape, neck, _head, .061f);
        Place(_shoulders!, chest, neck, .071f);
        Place(_back!, chest.parent, chest, .084f);
    }

    internal void Tick()
    {
        if (_head == null) return;
        SyncBody();
        _chain?.Tick();
    }

    internal void Suspend()
    {
        _head = null;
        _chain?.Suspend();
    }

    private void OnDisable() => _chain?.Suspend();
}
