using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace ValheimFurryProject;

// Геометрия и материал общие для всех окрасов одной модели.
internal sealed class HybridFur
{
    private static readonly int Skin = Shader.PropertyToID("_MainTex");
    private static readonly int Chest = Shader.PropertyToID("_ChestTex");
    private static readonly int Legs = Shader.PropertyToID("_LegTex");
    private static readonly int HideEars = Shader.PropertyToID("_HideEars");

    private readonly Mesh _mesh;
    internal Mesh Mesh => _mesh;
    private readonly Material _material;

    private HybridFur(Mesh mesh, Material material)
    {
        _mesh = mesh;
        _material = material;
    }

    internal static HybridFur? Load(AssetBundle bundle, GameObject prefab)
    {
        string path = FemaleDigitigradeRig.ModelRoot + prefab.name.ToLowerInvariant() + "_fur";
        // Старые наборы и модели без меха не содержат ни одного из двух ресурсов.
        if (!bundle.Contains(path + ".asset") && !bundle.Contains(path + "mat.mat")) return null;
        var mesh = bundle.LoadAsset<Mesh>(path + ".asset");
        var material = bundle.LoadAsset<Material>(path + "mat.mat");
        if (mesh == null || material == null || material.shader == null)
            throw new InvalidDataException($"Incomplete fur assets for {prefab.name}.");
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && !material.shader.isSupported)
        {
            Plugin.Log.LogWarning($"[HybridFur] Unsupported shader on {prefab.name}. Keeping the base coat.");
            return null;
        }
        if (!material.HasProperty(Skin) || !material.HasProperty(Chest) ||
            !material.HasProperty(Legs) || !material.HasProperty(HideEars))
            throw new InvalidDataException($"Incorrect fur shader properties on {prefab.name}.");
        var body = prefab.GetComponentInChildren<SkinnedMeshRenderer>(true).sharedMesh;
        var source = body.bindposes;
        var binds = mesh.bindposes;
        if (mesh.blendShapeCount != body.blendShapeCount || binds.Length != source.Length)
            throw new InvalidDataException($"Incorrect fur rig on {prefab.name}.");
        for (int i = 0; i < binds.Length; ++i)
            if (binds[i] != source[i])
                throw new InvalidDataException($"Incorrect fur bind pose {i} on {prefab.name}.");
        for (int i = 0; i < mesh.blendShapeCount; ++i)
            if (mesh.GetBlendShapeName(i) != body.GetBlendShapeName(i))
                throw new InvalidDataException($"Incorrect fur shape {i} on {prefab.name}.");
        Plugin.Log.LogInfo($"[HybridFur] Loaded {prefab.name} with {mesh.vertexCount} fur vertices.");
        return new HybridFur(mesh, material);
    }

    internal sealed class Binding
    {
        internal readonly SkinnedMeshRenderer Renderer;
        private readonly SkinnedMeshRenderer _body;
        private readonly float[] _weights;
        private readonly MaterialPropertyBlock _properties = new();
        private readonly Texture2D _transparent;
        private bool _covered;

        internal Binding(HybridFur fur, SkinnedMeshRenderer body, Texture2D skin, Texture2D transparent)
        {
            _body = body;
            _transparent = transparent;
            _weights = new float[fur._mesh.blendShapeCount];
            var coat = new GameObject(fur._mesh.name) { layer = body.gameObject.layer };
            coat.transform.SetParent(body.transform, false);
            Renderer = coat.AddComponent<SkinnedMeshRenderer>();
            Renderer.sharedMesh = fur._mesh;
            Renderer.sharedMaterial = fur._material;
            Renderer.rootBone = body.rootBone;
            Renderer.bones = body.bones;
            Renderer.quality = body.quality;
            Renderer.localBounds = body.localBounds;
            Renderer.updateWhenOffscreen = body.updateWhenOffscreen;
            _properties.SetFloat(HideEars, 0f);
            SetCoat(skin, null, null);
            Sync(false);
        }

        internal void SetSkin(Texture2D skin)
        {
            _properties.SetTexture(Skin, skin);
            Renderer.SetPropertyBlock(_properties);
        }

        internal void SetCoat(Texture2D skin, Texture2D? chest, Texture2D? legs)
        {
            _properties.SetTexture(Chest, chest != null ? chest : _transparent);
            _properties.SetTexture(Legs, legs != null ? legs : _transparent);
            SetSkin(skin);
        }

        internal void Sync(bool covered)
        {
            if (Renderer.enabled != _body.enabled) Renderer.enabled = _body.enabled;
            if (Renderer.forceRenderingOff != _body.forceRenderingOff) Renderer.forceRenderingOff = _body.forceRenderingOff;
            if (Renderer.gameObject.layer != _body.gameObject.layer) Renderer.gameObject.layer = _body.gameObject.layer;
            if (covered != _covered)
            {
                _covered = covered;
                _properties.SetFloat(HideEars, covered ? 1f : 0f);
                Renderer.SetPropertyBlock(_properties);
            }
            // Порядок каналов проверен при загрузке. Не пересчитываем неизменившиеся коррекции.
            for (int i = 0; i < _weights.Length; ++i)
            {
                float weight = _body.GetBlendShapeWeight(i);
                if (_weights[i] == weight) continue;
                Renderer.SetBlendShapeWeight(i, weight);
                _weights[i] = weight;
            }
        }
    }
}
