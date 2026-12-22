using System;
using System.Collections.Generic;
using UnityEngine;
using NQ = System.Numerics.Quaternion;
using NV = System.Numerics.Vector3;

// Здесь моделируются только преобразования костей, без движка и анимаций.
public sealed class Humanoid { }
public sealed class VisEquipment
{
    public sealed class Model { public Mesh? m_mesh; }
    public Model[]? m_models;
    public SkinnedMeshRenderer m_bodyModel = null!;
    public int ModelIndex;
    public int GetModelIndex() => ModelIndex;
}

namespace UnityEngine
{
    public sealed class Mesh { }
    public sealed class SkinnedMeshRenderer
    {
        public Mesh? sharedMesh;
        public int GetInstanceID() => GetHashCode();
    }
    public sealed class GameObject
    {
        public readonly Transform transform;
        public GameObject(string name) { transform = new Transform { name = name }; }
    }
    public sealed class Transform
    {
        public string name = "";
        public Transform? parent;
        public Vector3 localPosition, localScale = Vector3.one;
        public Quaternion localRotation = Quaternion.identity;
        public Vector3 position => parent == null ? localPosition : parent.TransformPoint(localPosition);
        public Quaternion rotation => parent == null ? localRotation : parent.rotation * localRotation;
        public Vector3 lossyScale => parent == null ? localScale : Vector3.Scale(parent.lossyScale, localScale);
        public int GetInstanceID() => GetHashCode();
        public void SetParent(Transform target, bool worldPositionStays) => parent = target;
        public Vector3 TransformPoint(Vector3 point)
        {
            var transformed = localRotation * Vector3.Scale(point, localScale) + localPosition;
            return parent == null ? transformed : parent.TransformPoint(transformed);
        }
        public Vector3 InverseTransformPoint(Vector3 point)
        {
            var transformed = Quaternion.Inverse(localRotation) * ((parent == null ? point : parent.InverseTransformPoint(point)) - localPosition);
            return new Vector3(transformed.x / localScale.x, transformed.y / localScale.y, transformed.z / localScale.z);
        }
        public void SetPositionAndRotation(Vector3 point, Quaternion rot)
        {
            localPosition = parent == null ? point : parent.InverseTransformPoint(point);
            localRotation = parent == null ? rot : Quaternion.Inverse(parent.rotation) * rot;
        }
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 one => new(1, 1, 1);
        public float Magnitude => MathF.Sqrt(x * x + y * y + z * z);
        public static Vector3 Scale(Vector3 a, Vector3 b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
    }
    public struct Quaternion
    {
        internal NQ Value;
        public Quaternion(float x, float y, float z, float w) => Value = new NQ(x, y, z, w);
        public static Quaternion identity => new() { Value = NQ.Identity };
        public static Quaternion Inverse(Quaternion value) => new() { Value = NQ.Inverse(value.Value) };
        public static Quaternion operator *(Quaternion a, Quaternion b) => new() { Value = a.Value * b.Value };
        public static Vector3 operator *(Quaternion q, Vector3 point)
        {
            var v = NV.Transform(new NV(point.x, point.y, point.z), q.Value);
            return new Vector3(v.X, v.Y, v.Z);
        }
    }
    public static class Mathf { public static float Abs(float value) => Math.Abs(value); }
}

namespace ValheimFurryProject
{
    static partial class BeastBodyPatch
    {
        private static Mesh? _emptyMesh;
        private static readonly Dictionary<int, Mesh> _humanBodyMeshCache = new();
        internal static readonly Dictionary<(Humanoid, Transform), Transform> Targets = new();
        internal static Transform? TryGetBundleBone(Humanoid host, Transform bone) => Targets.TryGetValue((host, bone), out var target) ? target : null;
        internal static void SetEmptyMesh(Mesh mesh) => _emptyMesh = mesh;
        internal static void HideBody(VisEquipment vis) => HideHumanBody(vis.m_bodyModel);
        internal static void RestoreBody(VisEquipment vis) => RestoreHumanBodyMesh(vis);
    }
    static partial class HairAndHelmetFix
    {
        private static readonly Dictionary<string, Transform> _proxies = new();
        private static readonly Dictionary<Transform, AttachmentProxy> _proxyFrames = new();
        private static readonly Dictionary<Transform, RigidAttachment> _rigidAttachments = new();
        private static readonly Dictionary<Transform, Vector3> _lastAppliedOffset = new();
        private static Vector3 ApplyAttachOffset(Transform item, Vector3 offset) => throw new NotSupportedException("Parentless fallback isn't part of this fixture.");
        internal static Transform Proxy(Humanoid host, Transform bone, Transform target, string group, Vector3 offset) => GetOrUpdateProxy(host, bone, target, group, offset);
        internal static void Rigid(Humanoid host, Transform item, Vector3 offset) => ApplyRigidOffset(host, item, offset);
    }
}
