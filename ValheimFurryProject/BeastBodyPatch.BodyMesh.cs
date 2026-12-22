using UnityEngine;

namespace ValheimFurryProject;

static partial class BeastBodyPatch
{
    // У пустой сетки нет bindposes. При смене пола нужен исходник текущей модели.
    internal static Mesh? GetHumanBodySourceMesh(VisEquipment vis)
    {
        var body = vis.m_bodyModel;
        if (body == null) return null;
        if (body.sharedMesh != null && body.sharedMesh != _emptyMesh)
            return body.sharedMesh;
        int index = vis.GetModelIndex();
        if (vis.m_models != null && index >= 0 && index < vis.m_models.Length
            && vis.m_models[index]?.m_mesh != null)
            return vis.m_models[index].m_mesh;
        return _humanBodyMeshCache.TryGetValue(body.GetInstanceID(), out var original) ? original : null;
    }

    private static void HideHumanBody(SkinnedMeshRenderer body)
    {
        if (_emptyMesh == null || body.sharedMesh == null || body.sharedMesh == _emptyMesh) return;
        _humanBodyMeshCache[body.GetInstanceID()] = body.sharedMesh;
        body.sharedMesh = _emptyMesh;
    }

    private static void RestoreHumanBodyMesh(VisEquipment vis)
    {
        var body = vis.m_bodyModel;
        if (body == null) return;
        if (body.sharedMesh == _emptyMesh)
        {
            var original = GetHumanBodySourceMesh(vis);
            if (original != null) body.sharedMesh = original;
        }
        _humanBodyMeshCache.Remove(body.GetInstanceID());
    }
}
