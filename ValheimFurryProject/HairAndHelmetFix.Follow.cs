using UnityEngine;

namespace ValheimFurryProject;

static partial class HairAndHelmetFix
{
    private struct AttachmentProxy
    {
        internal Humanoid Host;
        internal Transform GameBone;
        internal Transform? OffsetBone;
        internal Vector3 Offset;
    }

    private sealed class RigidAttachment
    {
        internal Humanoid Host = null!;
        internal Transform Joint = null!;
        internal Vector3 Position, Offset;
        internal Quaternion Rotation;
    }

    static partial void SyncFittedBraid(Humanoid host);

    internal static void SyncHostAttachments(Humanoid host)
    {
        foreach (var pair in _proxyFrames)
        {
            var frame = pair.Value;
            if (pair.Key == null || frame.Host != host || frame.GameBone == null) continue;
            var target = BeastBodyPatch.TryGetBundleBone(host, frame.GameBone) ?? frame.GameBone;
            SyncProxy(pair.Key, frame, target);
        }
        foreach (var pair in _rigidAttachments)
            if (pair.Key != null && pair.Value.Host == host) SyncRigid(pair.Key, pair.Value);
        SyncFittedBraid(host);
    }

    private static void SyncProxy(Transform proxy, AttachmentProxy frame, Transform target)
    {
        // Все пряди сдвигаются в осях головы, даже если их концы привязаны к плечам.
        var origin = frame.OffsetBone == null || frame.OffsetBone == frame.GameBone ? target :
            BeastBodyPatch.TryGetBundleBone(frame.Host, frame.OffsetBone) ?? frame.OffsetBone;
        var position = origin.TransformPoint(frame.Offset);
        if (origin != target) position = target.position + (position - origin.position);
        proxy.SetPositionAndRotation(position, target.rotation);
        var sourceScale = frame.GameBone.lossyScale;
        var targetScale = target.lossyScale;
        proxy.localScale = new Vector3(Ratio(targetScale.x, sourceScale.x),
            Ratio(targetScale.y, sourceScale.y), Ratio(targetScale.z, sourceScale.z));
    }

    private static float Ratio(float value, float divisor) => Mathf.Abs(divisor) > 1e-8f ? value / divisor : 1f;

    private static Vector3 ApplyRigidOffset(Humanoid host, Transform item, Vector3 offset)
    {
        var joint = item.parent;
        if (joint == null || joint.parent == null) return ApplyAttachOffset(item, offset);
        if (!_rigidAttachments.TryGetValue(item, out var state) || state.Joint != joint)
        {
            state = new RigidAttachment { Host = host, Joint = joint,
                Position = item.localPosition, Rotation = item.localRotation };
            _rigidAttachments[item] = state;
        }
        state.Offset = offset;
        SyncRigid(item, state);
        return _lastAppliedOffset[item];
    }

    private static void SyncRigid(Transform item, RigidAttachment state)
    {
        if (state.Joint == null || state.Joint.parent == null) return;
        var head = state.Joint.parent;
        var target = BeastBodyPatch.TryGetBundleBone(state.Host, head) ?? head;
        Vector3 headLocal = head.InverseTransformPoint(state.Joint.TransformPoint(state.Position));
        item.SetPositionAndRotation(target.TransformPoint(headLocal + state.Offset),
            target.rotation * Quaternion.Inverse(head.rotation) * state.Joint.rotation * state.Rotation);
        _lastAppliedOffset[item] = item.localPosition - state.Position;
    }

    static Transform GetOrUpdateProxy(Humanoid host, Transform keyBone, Transform parentBone, string groupId,
        Vector3 offset, Transform? offsetBone = null)
    {
        string key = keyBone.GetInstanceID() + "_" + groupId;
        if (!_proxies.TryGetValue(key, out var proxy) || proxy == null)
        {
            var go = new GameObject("__VFPProxy_" + groupId);

            go.transform.SetParent(keyBone, worldPositionStays: false);
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale    = Vector3.one;
            proxy = go.transform;
            _proxies[key] = proxy;
        }
        var frame = new AttachmentProxy { Host = host, GameBone = keyBone, Offset = offset, OffsetBone = offsetBone };
        _proxyFrames[proxy] = frame;
        SyncProxy(proxy, frame, parentBone);
        return proxy;
    }

}
