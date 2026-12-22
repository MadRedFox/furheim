using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

internal static class Haircuts
{
    internal enum Fit { Head, Shoulder, Back }

    internal sealed class Style(string asset, string species, string label, Fit fit, int model = 1)
    {
        // Игра исключает имена с подчёркиванием из общего списка причёсок.
        internal readonly string Asset = asset;
        internal readonly string Name = FurheimIds.Hairstyle + asset;
        internal readonly int Hash = (FurheimIds.Hairstyle + asset).GetStableHashCode();
        internal readonly string Species = species;
        internal readonly string Label = label;
        internal readonly Fit Binding = fit;
        internal readonly int Model = model;
        internal readonly string Prefab = species + (model == 0 ? "_M" : "_F");
        internal ItemDrop? Item;

        internal bool CanWear(string coat, int model) =>
            model == Model && SpeciesManager.IsBeast(coat) && SpeciesManager.SpeciesFor(coat) == Species;
    }

    internal static readonly Style Silverwind = new("Silverwind", "cat1", "$furheim_hair_silverwind", Fit.Head);
    internal static readonly Style ServalBraid = new("ServalBraid", "cat2", "$furheim_hair_servalbraid", Fit.Shoulder);
    internal static readonly Style ServalShort = new("ServalShort", "cat2", "$furheim_hair_servalshort", Fit.Head);
    internal static readonly Style ServalBack = new("ServalBack", "cat2", "$furheim_hair_servalback", Fit.Back);
    internal static readonly Style Moonlit = new("Moonlit", "cat2", "$furheim_hair_moonlit", Fit.Shoulder);
    internal static readonly Style Wisp = new("Wisp", "cat2", "$furheim_hair_wisp", Fit.Shoulder);
    internal static readonly Style Cobalt = new("Cobalt", "cat2", "$furheim_hair_cobalt", Fit.Shoulder);
    internal static readonly Style Cirrus = new("Cirrus", "cat2", "$furheim_hair_cirrus", Fit.Shoulder);
    internal static readonly Style Briar = new("Briar", "cat2", "$furheim_hair_briar", Fit.Head);
    internal static readonly Style Fox2Braid = new("Fox2Braid", "fox2", "$furheim_hair_fox2braid", Fit.Shoulder);
    internal static readonly Style Fox2Short = new("Fox2Short", "fox2", "$furheim_hair_fox2short", Fit.Head);
    internal static readonly Style Fox2Back = new("Fox2Back", "fox2", "$furheim_hair_fox2back", Fit.Back);
    internal static readonly Style Fox2Moonlit = new("Fox2Moonlit", "fox2", Moonlit.Label, Moonlit.Binding);
    internal static readonly Style Fox2Wisp = new("Fox2Wisp", "fox2", Wisp.Label, Wisp.Binding);
    internal static readonly Style Fox2Cobalt = new("Fox2Cobalt", "fox2", Cobalt.Label, Cobalt.Binding);
    internal static readonly Style Fox2Cirrus = new("Fox2Cirrus", "fox2", Cirrus.Label, Cirrus.Binding);
    internal static readonly Style Fox2Briar = new("Fox2Briar", "fox2", Briar.Label, Briar.Binding);
    internal static readonly Style DeerBraid = new("DeerFemaleBraid", "deer", "$furheim_hair_deerbraid", Fit.Shoulder);
    internal static readonly Style DeerShort = new("DeerFemaleShort", "deer", "$furheim_hair_deershort", Fit.Head);
    internal static readonly Style DeerBack = new("DeerFemaleBack", "deer", "$furheim_hair_deerback", Fit.Back);
    internal static readonly Style DeerMoonlit = new("DeerFemaleMoonlit", "deer", Moonlit.Label, Moonlit.Binding);
    internal static readonly Style DeerWisp = new("DeerFemaleWisp", "deer", Wisp.Label, Wisp.Binding);
    internal static readonly Style DeerCobalt = new("DeerFemaleCobalt", "deer", Cobalt.Label, Cobalt.Binding);
    internal static readonly Style DeerCirrus = new("DeerFemaleCirrus", "deer", Cirrus.Label, Cirrus.Binding);
    internal static readonly Style DeerBriar = new("DeerFemaleBriar", "deer", Briar.Label, Briar.Binding);
    internal static readonly Style WolfBraid = new("WolfFemaleBraid", "wolf", "$furheim_hair_wolfbraid", Fit.Shoulder);
    internal static readonly Style WolfShort = new("WolfFemaleShort", "wolf", "$furheim_hair_wolfshort", Fit.Head);
    internal static readonly Style WolfBack = new("WolfFemaleBack", "wolf", "$furheim_hair_wolfback", Fit.Back);
    internal static readonly Style WolfMoonlit = new("WolfFemaleMoonlit", "wolf", Moonlit.Label, Moonlit.Binding);
    internal static readonly Style WolfWisp = new("WolfFemaleWisp", "wolf", Wisp.Label, Wisp.Binding);
    internal static readonly Style WolfCobalt = new("WolfFemaleCobalt", "wolf", Cobalt.Label, Cobalt.Binding);
    internal static readonly Style WolfCirrus = new("WolfFemaleCirrus", "wolf", Cirrus.Label, Cirrus.Binding);
    internal static readonly Style WolfBriar = new("WolfFemaleBriar", "wolf", Briar.Label, Briar.Binding);

    private static Style[] SharedCuts(string prefix, string species, int model) => new Style[]
    {
        new(prefix + "Frost", species, "$furheim_hair_frost", Fit.Head, model),
        new(prefix + "Forge", species, "$furheim_hair_forge", Fit.Shoulder, model),
        new(prefix + "Ember", species, "$furheim_hair_ember", Fit.Head, model),
        new(prefix + "Fjord", species, "$furheim_hair_fjord", Fit.Shoulder, model),
        new(prefix + "Copper", species, "$furheim_hair_copper", Fit.Head, model),
        new(prefix + "Jarl", species, "$furheim_hair_jarl", Fit.Shoulder, model)
    };

    private static Style[] DragonCrests(string prefix, int model) => new Style[]
    {
        new(prefix + "Ember", "dragon", "$furheim_hair_ember", Fit.Head, model),
        new(prefix + "Tide", "dragon", "$furheim_hair_tide", Fit.Shoulder, model),
        new(prefix + "Bloom", "dragon", "$furheim_hair_bloom", Fit.Head, model),
        new(prefix + "Tempest", "dragon", "$furheim_hair_tempest", Fit.Head, model),
        new(prefix + "Obsidian", "dragon", "$furheim_hair_obsidian", Fit.Head, model),
        new(prefix + "Cascade", "dragon", "$furheim_hair_cascade", Fit.Shoulder, model),
        new(prefix + "Oracle", "dragon", "$furheim_hair_oracle", Fit.Shoulder, model),
        new(prefix + "Raider", "dragon", "$furheim_hair_raider", Fit.Shoulder, model),
        new(prefix + "Seer", "dragon", "$furheim_hair_seer", Fit.Head, model),
        new(prefix + "Valkyrie", "dragon", "$furheim_hair_valkyrie", Fit.Head, model),
        new(prefix + "Sovereign", "dragon", "$furheim_hair_sovereign", Fit.Head, model)
    };

    private static readonly Style[] Styles = new[]
    {
        Silverwind, ServalBraid, ServalShort, ServalBack, Moonlit, Wisp, Cobalt, Cirrus, Briar,
        Fox2Braid, Fox2Short, Fox2Back, Fox2Moonlit, Fox2Wisp, Fox2Cobalt, Fox2Cirrus, Fox2Briar,
        DeerBraid, DeerShort, DeerBack, DeerMoonlit, DeerWisp, DeerCobalt, DeerCirrus, DeerBriar,
        WolfBraid, WolfShort, WolfBack, WolfMoonlit, WolfWisp, WolfCobalt, WolfCirrus, WolfBriar
    }.Concat(SharedCuts("Cat2Male", "cat2", 0))
        .Concat(SharedCuts("Fox2Male", "fox2", 0))
        .Concat(SharedCuts("Cat2Female", "cat2", 1))
        .Concat(SharedCuts("Fox2Female", "fox2", 1))
        .Concat(SharedCuts("DeerFemale", "deer", 1))
        .Concat(SharedCuts("DeerMale", "deer", 0))
        .Concat(SharedCuts("WolfFemale", "wolf", 1))
        .Concat(SharedCuts("WolfMale", "wolf", 0))
        .Concat(DragonCrests("DragonFemale", 1))
        .Concat(DragonCrests("DragonMale", 0)).ToArray();

    internal static Style? Find(int hash)
    {
        foreach (var style in Styles)
            if (style.Hash == hash) return style;
        return null;
    }

    internal static bool Compatible(string hair, string coat, int model)
    {
        foreach (var style in Styles)
            if (style.Name == hair) return style.CanWear(coat, model);
        return true;
    }

    internal static void Init(Func<GameObject, bool> register)
    {
        const string resource = "ArcticFox.Furheim.assets.bundles.haircuts.bundle";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
        var bundle = stream == null ? null : AssetBundle.LoadFromStream(stream);
        if (bundle == null)
        {
            Plugin.Log.LogError("[Haircuts] Cannot open embedded haircuts.bundle.");
            return;
        }
        try
        {
            foreach (var style in Styles)
            {
                ItemDrop item;
                try { item = Create(bundle, style); }
                catch (InvalidDataException error)
                {
                    Plugin.Log.LogError($"[Haircuts] {style.Asset} unavailable. {error.Message}");
                    continue;
                }
                if (!register(item.gameObject))
                {
                    UnityEngine.Object.Destroy(item.gameObject);
                    Plugin.Log.LogError($"[Haircuts] Jotunn could not register {style.Name}.");
                    continue;
                }
                style.Item = item;
            }
        }
        finally { bundle.Unload(false); }
    }

    private static ItemDrop Create(AssetBundle bundle, Style style)
    {
        var prefab = bundle.LoadAsset<GameObject>(style.Asset);
        var source = prefab != null ? prefab.GetComponentInChildren<SkinnedMeshRenderer>(true) : null;
        if (source == null || source.name != "Mane" || source.sharedMesh == null ||
            source.sharedMaterial == null || !source.sharedMaterial.HasProperty("_SkinColor") ||
            source.sharedMaterial.mainTexture == null)
            throw new InvalidDataException("Expected a skinned Mane with a tintable material.");

        var mesh = source.sharedMesh;
        var bones = source.bones;
        int head = Array.FindIndex(bones, bone => bone != null && bone.name == "Head");
        var binds = mesh.bindposes;
        var weights = mesh.boneWeights;
        if (head < 0 || bones.Length != binds.Length || weights.Length != mesh.vertexCount)
            throw new InvalidDataException("Invalid head binding or vertex weights.");
        if (style.Binding == Fit.Head && weights.Any(w => w.boneIndex0 != head || w.weight0 != 1f))
            throw new InvalidDataException("Rigid hairstyle must be bound exclusively to Head.");
        int torsoCount = style.Binding == Fit.Head ? 0 :
            FittedBraid.ValidateAndCountTorsoBones(style.Binding, bones, head, weights);

        var root = new GameObject(style.Name);
        root.SetActive(false);
        var drop = root.AddComponent<ItemDrop>();
        drop.m_itemData.m_shared = new ItemDrop.ItemData.SharedData
        {
            m_name = style.Label,
            m_itemType = ItemDrop.ItemData.ItemType.Customization,
            m_toolTier = 0
        };
        drop.m_itemData.m_dropPrefab = root;
        var attach = new GameObject("attach_skin");
        attach.transform.SetParent(root.transform, false);
        var mane = new GameObject("Mane");
        mane.transform.SetParent(attach.transform, false);
        var bind = binds[head];
        Renderer renderer;
        if (style.Binding == Fit.Head)
        {
            mane.transform.localPosition = bind.GetColumn(3);
            mane.transform.localRotation = bind.rotation;
            mane.transform.localScale = bind.lossyScale;
            mane.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = mane.AddComponent<MeshRenderer>();
        }
        else renderer = FittedBraid.Create(mane, mesh, bones, head, bind, torsoCount);
        renderer.sharedMaterial = source.sharedMaterial;
        renderer.enabled = false;
        return drop;
    }

    // Список общий для всех тел в пределах одного окна. Проверяем и при нажатии стрелок,
    // и при выводе названия, в том числе сразу после смены вида или пола.
    [HarmonyPatch(typeof(PlayerCustomizaton), nameof(PlayerCustomizaton.GetHairIndex))]
    internal static class PickerPatch
    {
        internal static void Prefix(PlayerCustomizaton __instance)
        {
            var list = __instance.m_hairs;
            if (list == null || list.Count == 0) return;
            var player = __instance.GetPlayer();
            var coat = player == null ? "" : CharacterCreationRace.GetPreviewRace(player);
            int model = player == null ? -1 : player.GetPlayerModel();
            UpdatePicker(list, coat, model);
        }
    }

    internal static void UpdatePicker(List<ItemDrop> list, string coat, int model)
    {
        int next = 1;
        foreach (var style in Styles)
        {
            if (style.Item == null) continue;
            int index = list.IndexOf(style.Item);
            if (style.CanWear(coat, model))
            {
                if (index < 0) list.Insert(next, style.Item);
                next++;
            }
            else if (index >= 0) list.RemoveAt(index);
        }
    }
}
