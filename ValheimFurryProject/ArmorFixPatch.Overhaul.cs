using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

static partial class ArmorFixPatch
{
    // Меш и покрытие заменяются вместе и только для одной комбинации предмета, вида и пола.
    private sealed class Overhaul
    {
        internal readonly Dictionary<(string Species, int Model, int Item), (ArmorMesh Mesh, TextureTriple Overlay)> Fits = new();
        internal readonly Dictionary<int, Texture2D> Masks = new();
        internal readonly HashSet<int> NativeOverlays = new();
    }

    private static Overhaul? _overhaul;
    private static readonly int RootHelmet = "HelmetRoot".GetStableHashCode();

    [HarmonyPatch(typeof(VisEquipment), nameof(VisEquipment.GetHairItem))]
    internal static class ThornHunterHairPatch
    {
        internal static void Prefix(VisEquipment __instance, ref ItemDrop.ItemData.HelmetHairType __0,
            ItemDrop.ItemData.AccessoryType __2)
        {
            // К этому моменту игра уже выбрала видимый шлем с учётом слота внешности.
            if (__2 != ItemDrop.ItemData.AccessoryType.Hair || __0 == ItemDrop.ItemData.HelmetHairType.Default ||
                _overhaul == null || __instance.m_currentHelmetItemHash != RootHelmet) return;

            var rig = __instance.GetComponent<BeastBodyRig>();
            if (rig != null && rig.HideHumanBodyBundle && rig.SourceModelIndex == __instance.GetModelIndex() &&
                SupportsFit(rig.ArmorModelIndex, rig.ArmorSpecies) &&
                Replacement(rig.ArmorSpecies, rig.ArmorModelIndex, RootHelmet).HasValue)
                __0 = ItemDrop.ItemData.HelmetHairType.Default;
        }
    }

    internal static void RefreshPreviewHair(VisEquipment vis)
    {
        // AzuEPI выбирает волосы до подмены тела и затем отключает обновления VisEquipment.
        if (_overhaul == null || vis.m_currentHelmetItemHash != RootHelmet) return;
        int hash = vis.GetHairItem(vis.m_helmetHideHair, vis.m_hairItem, ItemDrop.ItemData.AccessoryType.Hair);
        if (vis.SetHairEquipped(hash))
        {
            if (hash != 0 && Haircuts.Find(hash) == null) vis.UpdateColors();
            vis.UpdateLodgroup();
        }
    }

    internal static bool UsesBodyUV(Texture2D atlas) =>
        _overhaul != null && _overhaul.NativeOverlays.Contains(atlas.GetInstanceID());

    private static ArmorMesh? Replacement(string species, int model, int item) =>
        _overhaul != null && _overhaul.Fits.TryGetValue((species, model, item), out var fit) ? fit.Mesh : null;

    private static (Texture2D? diffuse, Texture2D? normal, Texture2D? metallic) Overlay(
        VisEquipment vis, int model, string species, FieldInfo? visual, FieldInfo? physical)
    {
        if (_overhaul != null &&
            TryGetSlotEntry(vis, visual, physical, _meshByName, _meshByHash, out var armor) &&
            _overhaul.Fits.TryGetValue((species, model, armor.Item), out var fit))
            return (fit.Overlay.Diffuse, fit.Overlay.Normal, fit.Overlay.Metallic);
        return TryGetSlotEntry(vis, visual, physical, _textureByName, _textureByHash, out var entry)
            ? entry.Resolve(model) : default;
    }

    internal static int LoadOverhaul(Stream stream)
    {
        var bundle = AssetBundle.LoadFromStream(stream);
        if (bundle == null)
        {
            Plugin.Log.LogWarning("[FurheimArmorOverhaul] Invalid armor.bundle. Keeping standard armor.");
            return 0;
        }

        var catalog = new Overhaul();
        try
        {
            var masks = ReadMaskLinks(bundle);
            foreach (var prefab in bundle.LoadAllAssets<GameObject>())
            {
                var name = prefab.name;
                int model = name.EndsWith("_beast_F", StringComparison.Ordinal) ? 1 :
                    name.EndsWith("_beast_M", StringComparison.Ordinal) ? 0 : -1;
                if (model < 0) continue;
                var root = name.Substring(0, name.Length - "_beast_F".Length);
                var species = SpeciesSuffix(root);
                if (species.Length == 0)
                {
                    Plugin.Log.LogWarning($"[FurheimArmorOverhaul] Unknown fit {name}.");
                    continue;
                }

                string suffix = name.Substring(root.Length - species.Length - 1);
                string set = root.Substring(0, root.Length - species.Length - 1);
                // Именная карта уже запечена в UV головы и тела данного персонажа.
                var overlay = LoadTexturePair(bundle, name + "CharTexture", "_beast");
                var overlayName = name;
                if (overlay.Diffuse == null)
                {
                    overlayName = set;
                    overlay = LoadTexturePair(bundle, set + "CharTexture", "_beast");
                }
                if (overlay.Diffuse != null)
                {
                    var maskName = overlayName + "PlacementMask_beast";
                    if (!masks.TryGetValue(maskName, out var mask)) mask = bundle.LoadAsset<Texture2D>(maskName);
                    if (mask == null || mask.width != overlay.Diffuse.width || mask.height != overlay.Diffuse.height)
                        throw new InvalidDataException("Missing or incompatible placement mask for " + overlayName);
                    int id = overlay.Diffuse.GetInstanceID();
                    catalog.Masks[id] = mask;
                    if (overlayName == name) catalog.NativeOverlays.Add(id);
                }
                var pieces = new Dictionary<string, ArmorMesh>(StringComparer.Ordinal);
                var maps = LoadTexturePair(bundle, set, "_beast");
                CollectMeshesFromParent(bundle, name, pieces, maps, default, bundle.LoadAsset<Texture2D>(set + "Glow"));
                foreach (var pair in pieces)
                {
                    if (!pair.Key.EndsWith(suffix, StringComparison.Ordinal) || pair.Key.Length <= suffix.Length)
                        throw new InvalidDataException("Incorrect fit suffix on " + pair.Key);
                    string item = pair.Key.Substring(0, pair.Key.Length - suffix.Length);
                    int hash = item.GetStableHashCode();
                    var key = (species, model, hash);
                    if (catalog.Fits.ContainsKey(key)) throw new InvalidDataException("Duplicate fit " + pair.Key);
                    var mesh = pair.Value;
                    if (mesh.MaterialDiffuse == null || mesh.BoneNames.Length == 0 ||
                        mesh.BoneNames.Length != mesh.Mesh.bindposes.Length || Array.Exists(mesh.BoneNames, string.IsNullOrEmpty))
                        throw new InvalidDataException("Incomplete renderer " + pair.Key);
                    mesh.FittedHelmet = item.StartsWith("Helmet", StringComparison.Ordinal);
                    catalog.Fits.Add(key, (mesh, overlay));
                }
            }
            if (catalog.Fits.Count == 0) throw new InvalidDataException("No compatible armor found.");
            _overhaul = catalog;
            Plugin.Log.LogInfo($"[FurheimArmorOverhaul] Loaded {catalog.Fits.Count} fitted replacements.");
            return catalog.Fits.Count;
        }
        catch (InvalidDataException ex)
        {
            Plugin.Log.LogWarning($"[FurheimArmorOverhaul] Keeping standard armor. {ex.Message}");
            return 0;
        }
        finally
        {
            bundle.Unload(_overhaul != catalog);
        }
    }
}
