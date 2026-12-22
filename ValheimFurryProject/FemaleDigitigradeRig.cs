using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace ValheimFurryProject;

internal static class FemaleDigitigradeRig
{
    internal const string CatalogPath = "assets/valheim/rigs/femaledigitigrade.json";
    internal const string MaleCatalogPath = "assets/valheim/rigs/maledigitigrade.json";
    internal const string AnimationRoot = "assets/valheim/animations/femaledigitigrade/";
    internal const string MaleAnimationRoot = "assets/valheim/animations/maledigitigrade/";
    internal const string ModelRoot = "assets/valheim/species/";
    private const string LegacyRoot = "assets/valheim/fox/";

    private sealed class Catalog
    {
        public string id = "";
        public int version = 0;
        public string reference = "";
        public Model[] models = Array.Empty<Model>();
        public string[] correctives = Array.Empty<string>();
    }

    internal sealed class Model
    {
        public string id = "";
        public string[] skins = Array.Empty<string>();
        public string portrait = "";
    }

    private static string ReadCatalog(AssetBundle bundle, string path)
    {
        var file = bundle.LoadAsset<TextAsset>(path);
        if (file == null)
            throw new InvalidDataException($"Missing rig catalog at {path}.");
        return file.text;
    }

    internal static Model[] ParseCatalog(string text) =>
        ParseCatalog(text, CatalogPath, "FemaleDigitigrade", "_F").models;

    internal static Model[] ParseMaleCatalog(string text) =>
        ParseMaleCatalog(text, out _);

    internal static Model[] ParseMaleCatalog(string text, out string[] correctives)
    {
        var catalog = ParseCatalog(text, MaleCatalogPath, "MaleDigitigrade", "_M");
        correctives = catalog.correctives ?? throw new InvalidDataException($"Null correctives in {MaleCatalogPath}.");
        var names = new HashSet<string>(StringComparer.Ordinal) { "Mouth Open" };
        foreach (string name in correctives)
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                throw new InvalidDataException($"Invalid or duplicate motion corrective '{name}' in {MaleCatalogPath}.");
        return catalog.models;
    }

    private static Catalog ParseCatalog(string text, string path, string id, string suffix)
    {
        // В игре типы из DLL BepInEx могут быть недоступны сериализатору Unity.
        Catalog? catalog;
        try
        {
            using var input = new StringReader(text);
            using var reader = new JsonTextReader(input);
            var serializer = JsonSerializer.Create();
            serializer.CheckAdditionalContent = true;
            catalog = serializer.Deserialize<Catalog>(reader);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"Invalid JSON in {path}: {error.Message}", error);
        }

        // В прежних каталогах v1 эталоном была первая лиса.
        if (catalog == null || catalog.id != id || catalog.version != 1 ||
            (catalog.reference != "fox2" + suffix && catalog.reference != "fox" + suffix) || catalog.models == null ||
            !Array.Exists(catalog.models, m => m != null && m.id == catalog.reference))
            throw new InvalidDataException($"Expected a {id} v1 catalog containing its fox2{suffix} or fox{suffix} reference. " +
                $"Read id='{catalog?.id}', version={catalog?.version}, reference='{catalog?.reference}', " +
                $"models={catalog?.models?.Length ?? 0} from {path}.");
        return catalog;
    }

    internal static IEnumerable<(GameObject Prefab, Texture2D Skin, Sprite? Icon)> Load(AssetBundle bundle)
    {
        bool legacy = !bundle.Contains(CatalogPath);
        var models = legacy
            ? new[] { new Model { id = "fox_F", skins = new[] { "fox_F", "fox_polar_F" }, portrait = "fox_Icon" } }
            : ParseCatalog(ReadCatalog(bundle, CatalogPath));
        return LoadModels(bundle, models, legacy, male: false);
    }

    internal static IEnumerable<(GameObject Prefab, Texture2D Skin, Sprite? Icon)> LoadMale(AssetBundle bundle) =>
        LoadMale(bundle, out _);

    internal static IEnumerable<(GameObject Prefab, Texture2D Skin, Sprite? Icon)> LoadMale(
        AssetBundle bundle, out FemaleDigitigradeLocomotion.Clips? clips)
    {
        if (!bundle.Contains(MaleCatalogPath))
        {
            clips = null;
            return Array.Empty<(GameObject, Texture2D, Sprite?)>();
        }
        var models = ParseMaleCatalog(ReadCatalog(bundle, MaleCatalogPath), out var correctives);
        clips = FemaleDigitigradeLocomotion.LoadMale(bundle, correctives);
        return LoadModels(bundle, models, legacy: false, male: true, correctives);
    }

    private static IEnumerable<(GameObject Prefab, Texture2D Skin, Sprite? Icon)> LoadModels(
        AssetBundle bundle, Model[] models, bool legacy, bool male, string[]? correctives = null)
    {
        string root = legacy ? LegacyRoot : ModelRoot;
        string renderer = male ? "bodymale" : "bodyfem";
        string suffix = male ? "_M" : "_F";
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models)
        {
            if (model == null || string.IsNullOrEmpty(model.id) || string.IsNullOrEmpty(model.portrait) ||
                model.skins == null || model.skins.Length == 0 || model.skins[0] != model.id)
                throw new InvalidDataException($"Expected one primary coat per {suffix} model.");
            var prefab = bundle.LoadAsset<GameObject>(root + model.id.ToLowerInvariant() + ".prefab");
            if (prefab == null || prefab.name != model.id)
                throw new InvalidDataException($"Missing prefab {model.id}.");
            var bodies = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (bodies.Length != 1 || bodies[0].sharedMesh == null || bodies[0].rootBone == null ||
                bodies[0].rootBone != prefab.transform.Find("Hips") || bodies[0].transform != prefab.transform.Find(renderer) ||
                bodies[0].bones.Length == 0 || bodies[0].bones.Length != bodies[0].sharedMesh.bindposes.Length)
                throw new InvalidDataException($"Invalid Hips, {renderer} or bind poses on {model.id}.");
            if (!legacy) FemaleDigitigradeLocomotion.ValidateBody(bodies[0].sharedMesh, correctives);
            var icon = bundle.LoadAsset<Sprite>(root + model.portrait.ToLowerInvariant() + ".png");
            if (!legacy && (icon == null || icon.name != model.portrait))
                throw new InvalidDataException($"Missing portrait {model.portrait} for {model.id}.");
            if (icon == null) Plugin.Log.LogWarning($"Missing legacy portrait {model.portrait}.");
            foreach (string key in model.skins)
            {
                if (string.IsNullOrEmpty(key) || key.Length <= 2 || !key.EndsWith(suffix, StringComparison.Ordinal) ||
                    !codes.Add(key))
                    throw new InvalidDataException($"Invalid or duplicate {suffix} coat '{key}'.");
                var skin = bundle.LoadAsset<Texture2D>(root + key.ToLowerInvariant() + ".png");
                if (skin == null || skin.name != key)
                    throw new InvalidDataException($"Missing coat {key} for {model.id}.");
                yield return (prefab, skin, icon);
            }
        }
    }
}
