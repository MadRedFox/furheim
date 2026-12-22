using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

// Меши и материалы относятся к префабу, а покрытие тела и его маска — ко всему комплекту.
static partial class ArmorFixPatch
{
    private struct ArmorMesh
    {
        public string     FitName;
        public Mesh       Mesh;
        public string[]   BoneNames;
        public string     RootName;
        public Bounds     Bounds;
        public Matrix4x4  ToModel;
        public Texture2D? MaterialDiffuse;   // _MainTex on swapped SMR
        public Texture2D? MaterialNormal;    // _BumpMap on swapped SMR
        public Texture2D? MaterialMetallic;  // _MetallicGlossMap / _SpecGlossMap on swapped SMR
        public Texture2D? MaterialEmission;
        public float?     AlphaCutoff;
        public bool       FittedHelmet;
    }

    private struct ArmorEntry
    {
        public int Item;
        public ArmorMesh? Female;
        public ArmorMesh? Male;
        public ArmorMesh? Any;

        public bool HasAnyMesh => Female.HasValue || Male.HasValue || Any.HasValue;

        /// <summary>
        /// Resolves the best mesh variant for the given model index.
        /// modelIdx 1 = female, anything else = male.  Falls back to the
        /// sex-agnostic 'Any' slot if the sex-specific slot is missing.
        /// Returns null if no mesh is registered at all.
        /// </summary>
        public ArmorMesh? Resolve(int modelIdx)
        {
            if (modelIdx == 1)
                return Female ?? Any;
            return Male ?? Any;
        }
    }

    /// <summary>
    /// Texture registration entry: mirrors ArmorEntry's per-sex slot layout
    /// but holds a (diffuse, normal, metallic) texture triple instead of an
    /// ArmorMesh.  Any element may be null — consumers check each out param
    /// independently.
    ///
    /// Metallic maps follow Valheim's standard PBR convention: R channel
    /// encodes metallic-ness (1 = metal, 0 = dielectric), A channel encodes
    /// smoothness/gloss.  Painted in the beast-UV atlas so scales / studs /
    /// rivets register as shiny metal on the beast body's UVs.
    /// </summary>
    private struct TextureEntry
    {
        public Texture2D? Female,         Male,         Any;
        public Texture2D? FemaleNormal,   MaleNormal,   AnyNormal;
        public Texture2D? FemaleMetallic, MaleMetallic, AnyMetallic;

        public bool HasAny =>
            Female != null || Male != null || Any != null ||
            FemaleNormal   != null || MaleNormal   != null || AnyNormal   != null ||
            FemaleMetallic != null || MaleMetallic != null || AnyMetallic != null;

        public (Texture2D? diffuse, Texture2D? normal, Texture2D? metallic) Resolve(int modelIdx)
        {
            if (modelIdx == 1)
                return (Female ?? Any, FemaleNormal ?? AnyNormal, FemaleMetallic ?? AnyMetallic);
            return (Male ?? Any, MaleNormal ?? AnyNormal, MaleMetallic ?? AnyMetallic);
        }
    }

    private static readonly Dictionary<string, ArmorEntry> _meshByName
        = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, ArmorEntry> _meshByHash = new();
    private static readonly Dictionary<(string Species, int Item), ArmorEntry> _speciesMeshes = new();
    private static readonly HashSet<(string Species, int Model)> _bodyFits = new();
    private static readonly Dictionary<string, TextureEntry> _textureByName
        = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, TextureEntry> _textureByHash = new();

    // R отвечает за штаны, G за тунику. Альфа общей текстуры задаёт края ткани.
    internal static Texture2D? PlacementMask { get; private set; }
    private static readonly Dictionary<int, Texture2D> _placementByAtlas = new();

    internal static Texture2D? PlacementFor(Texture2D atlas)
    {
        int id = atlas.GetInstanceID();
        if (_overhaul != null && _overhaul.Masks.TryGetValue(id, out var layer)) return layer;
        return _placementByAtlas.TryGetValue(id, out var mask) ? mask : PlacementMask;
    }

    private static FieldInfo? _legItemField;             // String or Int32  m_legItem
    internal static FieldInfo? _legItemHashField;        // Int32             m_currentLegItemHash
    private static FieldInfo? _chestItemField;           // String or Int32  m_chestItem
    private static FieldInfo? _chestItemHashField;       // Int32             m_currentChestItemHash

    internal static void Init()
    {
        _legItemField       = AccessTools.Field(typeof(VisEquipment), "m_legItem");
        _legItemHashField   = AccessTools.Field(typeof(VisEquipment), "m_currentLegItemHash");
        _chestItemField     = AccessTools.Field(typeof(VisEquipment), "m_chestItem");
        _chestItemHashField = AccessTools.Field(typeof(VisEquipment), "m_currentChestItemHash");

        if (_legItemHashField == null)
            Plugin.Log.LogWarning("[ArmorFixPatch] m_currentLegItemHash not found — falling back to physical leg equipment; vanity matching unavailable.");
        if (_chestItemHashField == null)
            Plugin.Log.LogWarning("[ArmorFixPatch] m_currentChestItemHash not found — falling back to physical chest equipment; vanity matching unavailable.");

        const string resource = "ArcticFox.Furheim.assets.bundles.armor.bundle";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
        if (stream == null)
        {
            Plugin.Log.LogInfo("[ArmorFixPatch] No embedded armor.bundle.");
            return;
        }
        var bundle = AssetBundle.LoadFromStream(stream);
        if (bundle == null)
        {
            Plugin.Log.LogWarning("[ArmorFixPatch] Failed to load armor.bundle.");
            return;
        }
        try
        {
            RegisterBundle(bundle);
        }
        finally
        {
            bundle.Unload(false);
        }
    }

    private static void RegisterBundle(AssetBundle bundle)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var go in bundle.LoadAllAssets<GameObject>())
        {
            if (go == null) continue;
            string n = go.name;
            string? root = null;
            if      (n.EndsWith("_beast_F", StringComparison.OrdinalIgnoreCase)) root = n.Substring(0, n.Length - "_beast_F".Length);
            else if (n.EndsWith("_beast_M", StringComparison.OrdinalIgnoreCase)) root = n.Substring(0, n.Length - "_beast_M".Length);
            else if (n.EndsWith("_beast",   StringComparison.OrdinalIgnoreCase)) root = n.Substring(0, n.Length - "_beast".Length);
            if (!string.IsNullOrEmpty(root))
                roots.Add(root!);
        }

        if (roots.Count == 0)
            Plugin.Log.LogWarning(
                "[ArmorFixPatch] No armor sets discovered in armor.bundle " +
                "(expected at least one root GameObject ending in '_beast[_F|_M]').");
        else
            Plugin.Log.LogInfo(
                $"[ArmorFixPatch] Discovered {roots.Count} armor prefab(s) in bundle: " +
                $"[{string.Join(", ", roots)}].");

        var masks = ReadMaskLinks(bundle);
        foreach (var set in roots.GroupBy(ArmorSetName, StringComparer.OrdinalIgnoreCase))
            RegisterBeastArmorSet(bundle, set.Key, set, masks);

        PlacementMask = bundle.LoadAsset<Texture2D>("ArmorPlacementMask");
        if (PlacementMask == null)
            Plugin.Log.LogWarning("[ArmorFixPatch] ArmorPlacementMask missing. Slot overlays must have separate alpha masks.");

        // ── Cross-register Fenring↔Armor prefix variants ──────────────────
        // Valheim uses "ArmorFenringLegs" / "ArmorFenringChest" as canonical
        // prefab names, but some mods / artists name things "FenringArmor*"
        // (no "Armor" prefix).  Register the mirror-prefix key in every dict
        // so either naming resolves.  Harmless if unused.
        CrossRegisterPrefixVariants(_meshByName,         _meshByHash);
        CrossRegisterPrefixVariants(_textureByName,      _textureByHash);
    }

    // ── Bundle loader ─────────────────────────────────────────────────────

    private static Dictionary<string, Texture2D> ReadMaskLinks(AssetBundle bundle)
    {
        var masks = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        var links = bundle.LoadAsset<TextAsset>("ArmorMasks");
        if (links == null) return masks;
        foreach (var row in links.text.Split('\n'))
        {
            var pair = row.Split('=');
            var texture = pair.Length == 2 ? bundle.LoadAsset<Texture2D>(pair[1]) : null;
            if (texture == null || pair[0].Length == 0 || masks.ContainsKey(pair[0]))
                throw new System.IO.InvalidDataException("Invalid armor mask link " + row);
            masks.Add(pair[0], texture);
        }
        return masks;
    }

    // У драконов отдельные префабы, но карты принадлежат исходным комплектам.
    private static string AtlasRoot(string root) => root.EndsWith("_dragon", StringComparison.OrdinalIgnoreCase)
        ? root.Substring(0, root.Length - "_dragon".Length) : root;

    private static string ArmorSetName(string root)
    {
        root = AtlasRoot(root);
        // Отдельные префабы ArmorIronChest и ArmorIronLegs используют один ArmorIronCharTexture.
        if (root.StartsWith("Armor", StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith("FenringArmor", StringComparison.OrdinalIgnoreCase))
        {
            if (root.EndsWith("Chest", StringComparison.OrdinalIgnoreCase))
                return root.Substring(0, root.Length - "Chest".Length);
            if (root.EndsWith("Legs", StringComparison.OrdinalIgnoreCase))
                return root.Substring(0, root.Length - "Legs".Length);
        }
        return root;
    }

    private static void RegisterBeastArmorSet(AssetBundle bundle, string setName, IEnumerable<string> roots,
        Dictionary<string, Texture2D> masks)
    {
        // ── Resolve character-skin overlays (diffuse + normal + metallic) once per set ─
        string charStem = setName + "CharTexture";
        TextureTriple charTexAny = LoadTexturePair(bundle, charStem, suffix: "_beast");
        TextureTriple charTexF   = LoadTexturePair(bundle, charStem, suffix: "_beast_f");
        TextureTriple charTexM   = LoadTexturePair(bundle, charStem, suffix: "_beast_m");
        RegisterPlacement(charTexAny.Diffuse, "_beast");
        RegisterPlacement(charTexF.Diffuse, "_beast_F");
        RegisterPlacement(charTexM.Diffuse, "_beast_M");

        void RegisterPlacement(Texture2D? atlas, string suffix)
        {
            if (atlas == null) return;
            string name = setName + "PlacementMask" + suffix;
            if (!masks.TryGetValue(name, out var mask)) mask = bundle.LoadAsset<Texture2D>(name);
            if (mask != null) _placementByAtlas.Add(atlas.GetInstanceID(), mask);
        }

        var fem = new Dictionary<string, ArmorMesh>(StringComparer.OrdinalIgnoreCase);
        var mal = new Dictionary<string, ArmorMesh>(StringComparer.OrdinalIgnoreCase);
        var any = new Dictionary<string, ArmorMesh>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var atlas = AtlasRoot(root);
            var common = LoadTexturePair(bundle, atlas, "_beast");
            var glow = bundle.LoadAsset<Texture2D>(atlas + "Glow");
            CollectMeshesFromParent(bundle, root + "_beast_F", fem, LoadTexturePair(bundle, atlas, "_beast_f"), common, glow);
            CollectMeshesFromParent(bundle, root + "_beast_M", mal, LoadTexturePair(bundle, atlas, "_beast_m"), common, glow);
            CollectMeshesFromParent(bundle, root + "_beast", any, common, default, glow);
        }

        // ── Auto-discover piece names ────────────────────────────────────
        // Strip the `_beast[_F|_M]` suffix from each collected mesh name to
        // derive the piece's Valheim prefab name (e.g. `ArmorBerserkerLegs`).
        // Case-insensitive so artists don't have to worry about caps.
        var pieces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectPieceNames(fem, "_beast_F", pieces);
        CollectPieceNames(mal, "_beast_M", pieces);
        CollectPieceNames(any, "_beast",   pieces);

        var texEntry = new TextureEntry
        {
            Female         = charTexF.Diffuse,
            Male           = charTexM.Diffuse,
            Any            = charTexAny.Diffuse,
            FemaleNormal   = charTexF.Normal,
            MaleNormal     = charTexM.Normal,
            AnyNormal      = charTexAny.Normal,
            FemaleMetallic = charTexF.Metallic,
            MaleMetallic   = charTexM.Metallic,
            AnyMetallic    = charTexAny.Metallic,
        };

        // У тряпичных штанов нет attach_skin. Регистрируем оба слота независимо от мешей.
        if (texEntry.HasAny && pieces.Any(p => !p.Contains("_")))
        {
            pieces.Add(setName + "Chest");
            pieces.Add(setName + "Legs");
        }
        foreach (var piece in pieces)
        {
            var entry = new ArmorEntry();
            if (fem.TryGetValue(piece + "_beast_F", out var femMesh)) entry.Female = femMesh;
            if (mal.TryGetValue(piece + "_beast_M", out var maleMesh)) entry.Male = maleMesh;
            if (any.TryGetValue(piece + "_beast", out var anyMesh)) entry.Any = anyMesh;

            int hash = piece.GetStableHashCode();
            if (entry.HasAnyMesh)
            {
                entry.Item = hash;
                _meshByName[piece] = entry;
                _meshByHash[hash] = entry;
                if (piece.Contains("_") || piece.StartsWith("Helmet", StringComparison.OrdinalIgnoreCase))
                    RegisterSpeciesPiece(piece, entry, texEntry);
            }
            if (texEntry.HasAny)
            {
                // У стандартных тряпичных штанов есть только текстура. Дополнение может дать им меш.
                RegisterItemKey(piece, hash);
                _textureByName[piece] = texEntry;
                _textureByHash[hash] = texEntry;
            }

            Plugin.Log.LogInfo($"[ArmorFixPatch] Registered '{piece}' ({hash}): mesh={entry.HasAnyMesh}, overlay={texEntry.HasAny}.");
        }
    }

    private static string SpeciesSuffix(string piece)
    {
        // Имя вида может содержать подчёркивания. Ищем самый длинный суффикс из каталога.
        string species = "";
        foreach (var appearance in BeastBodyPatch.Appearances)
            if (appearance.Species.Length > species.Length &&
                piece.EndsWith("_" + appearance.Species, StringComparison.OrdinalIgnoreCase))
                species = appearance.Species;
        return species;
    }

    private static void RegisterItemKey(string item, int hash)
    {
        if (!_meshByHash.ContainsKey(hash))
        {
            var key = new ArmorEntry { Item = hash };
            _meshByHash.Add(hash, key);
            _meshByName[item] = key;
        }
    }

    private static void RegisterSpeciesPiece(string piece, ArmorEntry entry, TextureEntry overlay)
    {
        string species = SpeciesSuffix(piece);
        if (species.Length == 0)
        {
            Plugin.Log.LogWarning($"[ArmorFixPatch] No species matches '{piece}'.");
            return;
        }
        string item = piece.Substring(0, piece.Length - species.Length - 1);
        int hash = item.GetStableHashCode();
        _speciesMeshes.Add((species, hash), entry);
        // У новых комплектов нет общего меша. Оставляем ключ предмета для поиска
        // по виду, не подменяя существующую общую выкройку старых комплектов.
        if (!item.StartsWith("Helmet", StringComparison.OrdinalIgnoreCase)) RegisterItemKey(item, hash);
        if (item.StartsWith("Armor", StringComparison.OrdinalIgnoreCase))
        {
            if (overlay.HasAny)
            {
                _textureByName[item] = overlay;
                _textureByHash[hash] = overlay;
            }
            if (entry.Male.HasValue || entry.Any.HasValue) _bodyFits.Add((species, 0));
            if (entry.Female.HasValue || entry.Any.HasValue) _bodyFits.Add((species, 1));
        }
    }

    /// <summary>
    /// Strips <paramref name="suffix"/> (case-insensitive) from each key in
    /// <paramref name="meshesByName"/> and adds the resulting piece name to
    /// <paramref name="outPieces"/>.  Keys that don't end in the suffix are
    /// ignored (shouldn't happen given the bundle schema, but defensive).
    /// </summary>
    private static void CollectPieceNames(
        Dictionary<string, ArmorMesh> meshesByName,
        string                         suffix,
        HashSet<string>                outPieces)
    {
        foreach (var key in meshesByName.Keys)
        {
            if (key.Length > suffix.Length &&
                key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                outPieces.Add(key.Substring(0, key.Length - suffix.Length));
            }
        }
    }

    private static void CollectMeshesFromParent(AssetBundle bundle, string parentAssetName,
        Dictionary<string, ArmorMesh> result, TextureTriple maps, TextureTriple fallback, Texture2D? glow)
    {
        var parent = bundle.LoadAsset<GameObject>(parentAssetName);
        if (parent == null)
            return;   // Вариант может отсутствовать, например у женской брони нет мужского префаба.

        var smrs = parent.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var smr in smrs)
        {
            if (smr == null || smr.sharedMesh == null)
                continue;

            var bones = smr.bones;
            var boneNames = new string[bones.Length];
            for (int i = 0; i < bones.Length; i++)
                boneNames[i] = bones[i] != null ? bones[i].name : "";

            var skin = smr.sharedMaterial;
            var mesh = new ArmorMesh
            {
                FitName          = smr.name,
                Mesh             = smr.sharedMesh,
                BoneNames        = boneNames,
                RootName         = smr.rootBone != null ? smr.rootBone.name : "",
                Bounds           = smr.localBounds,
                ToModel          = smr.transform.localToWorldMatrix,
                MaterialDiffuse  = maps.Diffuse ?? skin?.mainTexture as Texture2D ?? fallback.Diffuse,
                MaterialNormal   = maps.Normal ?? fallback.Normal,
                MaterialMetallic = maps.Metallic ?? fallback.Metallic,
                MaterialEmission = glow,
                FittedHelmet     = parentAssetName.StartsWith("FittedHelmets_beast_", StringComparison.OrdinalIgnoreCase),
                AlphaCutoff      = skin != null && skin.IsKeywordEnabled("_ALPHATEST_ON") && skin.HasProperty("_Cutoff")
                    ? skin.GetFloat("_Cutoff") : null,
            };

            // Несколько предметов могут использовать одну геометрию, но у каждого свой рендерер.
            result[mesh.FitName] = mesh;

            Plugin.Log.LogInfo(
                $"[ArmorFixPatch] Collected SMR '{smr.gameObject.name}' " +
                $"(mesh='{smr.sharedMesh.name}', bones={boneNames.Length}) " +
                $"from parent '{parentAssetName}'.");
        }
    }

    /// <summary>
    /// Loads the PBR texture triple `{stem}{suffix}` (diffuse),
    /// `{stem}_n{suffix}` (normal) and `{stem}_m{suffix}` (metallic/gloss)
    /// from the bundle.  Any element may be null if that asset isn't
    /// present — the pipeline skips missing maps cleanly.  The `_n`/`_m`
    /// infixes are inserted BEFORE the suffix, matching the artist-side
    /// file naming convention:
    ///
    ///   stem='ArmorFenring', suffix='_beast'
    ///     → diffuse  'ArmorFenring_beast'
    ///     → normal   'ArmorFenring_n_beast'
    ///     → metallic 'ArmorFenring_m_beast'
    ///
    /// Metallic map convention (Valheim's Custom/Creature, Standard Metallic):
    /// R = metallic (1 = metal, 0 = dielectric), A = smoothness.  Valheim
    /// ships one per armor set (e.g. `BerserkerArmor_m`), painted in the
    /// human UV atlas — we re-author the equivalent in beast UV space so
    /// studs/scales/rivets register as shiny metal on the beast body.
    /// </summary>
    private static TextureTriple LoadTexturePair(AssetBundle bundle, string stem, string suffix)
    {
        var diffuseName  = stem + suffix;
        var normalName   = stem + "_n" + suffix;
        var metallicName = stem + "_m" + suffix;
        return new TextureTriple
        {
            Diffuse  = bundle.LoadAsset<Texture2D>(diffuseName),
            Normal   = bundle.LoadAsset<Texture2D>(normalName),
            Metallic = bundle.LoadAsset<Texture2D>(metallicName),
        };
    }

    private struct TextureTriple
    {
        public Texture2D? Diffuse;
        public Texture2D? Normal;
        public Texture2D? Metallic;
    }

    // ── Prefix-variant cross-registration (generic) ───────────────────────

    /// <summary>
    /// For every key that starts with "Armor" or "Fenring", registers the
    /// alternate prefix form if it is not already present.  Covers the common
    /// Valheim naming divergence: canonical prefab = "ArmorFenringChest",
    /// artist file stem = "FenringArmorChest".  Works generically over the
    /// dict value type (ArmorEntry or TextureEntry).
    /// </summary>
    private static void CrossRegisterPrefixVariants<TVal>(
        Dictionary<string, TVal> byName,
        Dictionary<int,    TVal> byHash)
    {
        var toAdd = new List<(string key, TVal val)>();
        foreach (var kvp in byName)
        {
            string? alt = AltPrefix(kvp.Key);
            if (alt != null && !byName.ContainsKey(alt))
                toAdd.Add((alt, kvp.Value));
        }
        foreach (var (key, val) in toAdd)
        {
            byName[key]                     = val;
            byHash[key.GetStableHashCode()] = val;
            Plugin.Log.LogInfo($"[ArmorFixPatch] Cross-registered prefix variant '{key}'.");
        }
    }

    /// <summary>
    /// Returns the alternate prefix form of an armor name, or null if not
    /// applicable.  "ArmorFenring*" ↔ "FenringArmor*"
    /// </summary>
    private static string? AltPrefix(string name)
    {
        const string A = "Armor";
        const string F = "Fenring";
        if (name.IndexOf(A + F, StringComparison.OrdinalIgnoreCase) == 0)
            return F + A + name.Substring(A.Length + F.Length);
        if (name.IndexOf(F + A, StringComparison.OrdinalIgnoreCase) == 0)
            return A + F + name.Substring(F.Length + A.Length);
        return null;
    }

    /// <summary>
    /// Enumerates every plausible cross-convention spelling of a bone name
    /// so the matcher catches "Spine_1" (Blender duplicate-collection
    /// suffix) vs "Spine" (game), and "Foot.L" (game's dot separator) vs
    /// "Foot_L" (Blender's underscore).  Order is most-specific first so
    /// exact matches win over stripped ones.
    /// </summary>
    private static IEnumerable<string> NameVariants(string name)
    {
        if (string.IsNullOrEmpty(name)) yield break;
        yield return name;

        string dotted       = name.Replace('_', '.');
        string underscored  = name.Replace('.', '_');
        if (dotted      != name) yield return dotted;
        if (underscored != name && underscored != dotted) yield return underscored;

        // Strip Blender's trailing "_N" (multi-collection duplicate suffix).
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*?)_\d+$");
        if (m.Success)
        {
            string stripped = m.Groups[1].Value;
            yield return stripped;
            string strippedDotted      = stripped.Replace('_', '.');
            string strippedUnderscored = stripped.Replace('.', '_');
            if (strippedDotted      != stripped) yield return strippedDotted;
            if (strippedUnderscored != stripped && strippedUnderscored != strippedDotted)
                yield return strippedUnderscored;
        }
    }

    // ── Public lookups ─────────────────────────────────────────────────────

    /// <summary>
    /// Resolve a slot consistently for mesh and texture lookups.  The visual
    /// hash is authoritative even when empty, hidden, or unregistered: the
    /// physical item may differ when a vanity mod is active.
    /// </summary>
    private static bool TryGetSlotEntry<T>(
        VisEquipment vis,
        FieldInfo? visualHashField,
        FieldInfo? itemField,
        Dictionary<string, T> byName,
        Dictionary<int, T> byHash,
        out T entry)
    {
        entry = default!;
        // Never consult the physical item when a visual hash field exists.
        object? item = visualHashField != null
            ? visualHashField.GetValue(vis)
            : itemField?.GetValue(vis);

        // Older versions stored a physical prefab name; Valheim 1.0 stores its hash.
        if (visualHashField == null && item is string name)
            return !string.IsNullOrEmpty(name) && byName.TryGetValue(name, out entry);
        if (item is not int itemHash || itemHash == 0 || itemHash == int.MinValue)
            return false;
        if (byHash.TryGetValue(itemHash, out entry))
            return true;

        // Resolve this same hash to preserve case-insensitive matching on a miss.
        // Registered hashes still work when ObjectDB is unavailable.
        var db = ObjectDB.instance;
        if (db == null) return false;
        var prefab = db.GetItemPrefab(itemHash);
        if (prefab == null) return false;
        string prefabName = prefab.name;
        return !string.IsNullOrEmpty(prefabName) && byName.TryGetValue(prefabName, out entry);
    }

    // Для старых наборов проверяем наличие выкроек по виду и полу.
    internal static bool SupportsFit(int modelIndex, string species) =>
        (modelIndex is 0 or 1) && (species is "fox2" or "cat2" ||
            (species is "deer" or "wolf" or "dragon") && _bodyFits.Contains((species, modelIndex)));

    internal static (Texture2D? diffuse, Texture2D? normal, Texture2D? metallic) LegOverlay(
        VisEquipment vis, int modelIndex, string species = "") =>
        Overlay(vis, modelIndex, species, _legItemHashField, _legItemField);

    internal static (Texture2D? diffuse, Texture2D? normal, Texture2D? metallic) ChestOverlay(
        VisEquipment vis, int modelIndex, string species = "") =>
        Overlay(vis, modelIndex, species, _chestItemHashField, _chestItemField);

    private enum Slot { Chest, Legs, Helmet, Shoulder, Utility, Trinket }

    private static readonly int[] LinenStyles =
    {
        "CapeLinen".GetStableHashCode(), "CapeLinenBlue".GetStableHashCode(),
        "CapeLinenGreen".GetStableHashCode(), "CapeLinenYellow".GetStableHashCode(),
        "CapeLinenGrey".GetStableHashCode(), "CapeLinenBlack".GetStableHashCode()
    };

    // Общий атлас хранится на уровне комплекта. Экземпляры мешей и связи
    // с костями принадлежат конкретному персонажу, включая копию в AzuEPI.
    internal sealed class Bindings
    {
        private readonly List<Binding> _active = new();
        private readonly List<Renderer> _renderers = new();
        private readonly List<Renderer> _parts = new();
        private readonly List<Renderer> _hidden = new();
        private readonly HashSet<Renderer> _unfitted = new();
        private int _legs, _chest, _helmet, _shoulder, _shoulderVariant, _utility, _trinket;
        private List<GameObject>? _legInstances, _chestInstances, _shoulderInstances, _utilityInstances, _trinketInstances;
        private GameObject? _helmetInstance;
        private bool _hideArmor;
        internal bool HasHelmet { get; private set; }

        internal bool Changed(VisEquipment vis) =>
            _legs != vis.m_currentLegItemHash || _chest != vis.m_currentChestItemHash ||
            _helmet != vis.m_currentHelmetItemHash || _shoulder != vis.m_currentShoulderItemHash ||
            _shoulderVariant != vis.m_currentShoulderItemVariant ||
            _utility != vis.m_currentUtilityItemHash || _trinket != vis.m_currentTrinketItemHash ||
            _utilityInstances != vis.m_utilityItemInstances || _trinketInstances != vis.m_trinketItemInstances ||
            _legInstances != vis.m_legItemInstances || _chestInstances != vis.m_chestItemInstances ||
            _helmetInstance != vis.m_helmetItemInstance || _shoulderInstances != vis.m_shoulderItemInstances;

        internal void Refresh(VisEquipment vis, SkinnedMeshRenderer body, Transform root, int modelIndex, string species)
        {
            _legs = vis.m_currentLegItemHash;
            _chest = vis.m_currentChestItemHash;
            _helmet = vis.m_currentHelmetItemHash;
            _shoulder = vis.m_currentShoulderItemHash;
            _shoulderVariant = vis.m_currentShoulderItemVariant;
            _utility = vis.m_currentUtilityItemHash;
            _trinket = vis.m_currentTrinketItemHash;
            _legInstances = vis.m_legItemInstances;
            _chestInstances = vis.m_chestItemInstances;
            _helmetInstance = vis.m_helmetItemInstance;
            _shoulderInstances = vis.m_shoulderItemInstances;
            _utilityInstances = vis.m_utilityItemInstances;
            _trinketInstances = vis.m_trinketItemInstances;
            HasHelmet = false;
            foreach (var binding in _active) binding.Seen = false;
            _unfitted.Clear();
            bool supported = SupportsFit(modelIndex, species);
            ArmorMesh? Fit(ArmorEntry common) =>
                Replacement(species, modelIndex, common.Item) ??
                (_speciesMeshes.TryGetValue((species, common.Item), out var specific)
                    ? specific.Resolve(modelIndex) : species == "dragon" ? null : common.Resolve(modelIndex));
            ArmorMesh? BodyPiece(FieldInfo? hashField, FieldInfo? itemField) =>
                supported && TryGetSlotEntry(vis, hashField, itemField, _meshByName, _meshByHash, out var entry)
                    ? Fit(entry) : null;
            RefreshSlot(Slot.Legs, BodyPiece(_legItemHashField, _legItemField), _legInstances);
            RefreshSlot(Slot.Chest, BodyPiece(_chestItemHashField, _chestItemField), _chestInstances);
            ArmorMesh? Accessory(int hash) => !supported ? null :
                Replacement(species, modelIndex, hash) ??
                (_speciesMeshes.TryGetValue((species, hash), out var item) ? item.Resolve(modelIndex) : null);
            int style = _shoulder == LinenStyles[0] && _shoulderVariant > 0 && _shoulderVariant < LinenStyles.Length
                ? LinenStyles[_shoulderVariant] : _shoulder;
            _meshByHash.TryGetValue(style, out var shoulder);
            // В предыдущем наборе для драконов были только девять шлемов.
            var helmet = Accessory(_helmet);
            if (!supported && species == "dragon" && (modelIndex is 0 or 1) &&
                _speciesMeshes.TryGetValue((species, _helmet), out var dragon) &&
                dragon.Resolve(modelIndex) is ArmorMesh { FittedHelmet: true } fittedHelmet)
                helmet = fittedHelmet;
            RefreshSlot(Slot.Helmet, helmet, null, _helmet);
            RefreshSlot(Slot.Shoulder, supported ? Fit(shoulder) : null, _shoulderInstances, _shoulder);
            RefreshSlot(Slot.Utility, Accessory(_utility), _utilityInstances, _utility);
            RefreshSlot(Slot.Trinket, Accessory(_trinket), _trinketInstances, _trinket);

            for (int i = _active.Count - 1; i >= 0; i--)
            {
                if (_active[i].Seen) continue;
                _active[i].Release();
                _active.RemoveAt(i);
            }
            RestoreUnused();

            void RefreshSlot(Slot slot, ArmorMesh? armor, List<GameObject>? instances, int hash = 0)
            {
                bool optional = slot is not (Slot.Chest or Slot.Legs);
                if (optional && !armor.HasValue && hash != int.MinValue) return;
                _renderers.Clear();
                if (slot == Slot.Helmet) Collect(_helmetInstance);
                else if (instances != null)
                    foreach (var instance in instances) Collect(instance);

                // Нагрудник заменяем на месте. Для поножей используем отдельный
                // рендерер даже у предметов без attach_skin.
                SkinnedMeshRenderer? target = null;
                if (slot == Slot.Chest && armor.HasValue)
                    foreach (var part in _renderers)
                        if (part is SkinnedMeshRenderer skin && skin.sharedMesh != null)
                        {
                            target = skin;
                            break;
                        }
                Renderer? mirror = _renderers.Count == 0 ? null : _renderers[0];
                if (armor is ArmorMesh fitted && !Attach(slot, target, mirror, body, root, fitted))
                {
                    if (optional) return;
                    target = null;
                }
                if (slot == Slot.Helmet && armor.HasValue) HasHelmet = true;
                foreach (var renderer in _renderers)
                {
                    if (renderer == target) continue;
                    _unfitted.Add(renderer);
                    if (renderer.forceRenderingOff) continue;
                    renderer.forceRenderingOff = true;
                    if (!_hidden.Contains(renderer)) _hidden.Add(renderer);
                }
            }

            void Collect(GameObject? instance)
            {
                if (instance == null) return;
                instance.GetComponentsInChildren(true, _parts);
                foreach (var part in _parts)
                    if (part != null && part != body && part != vis.m_bodyModel) _renderers.Add(part);
            }
        }

        private void RestoreUnused()
        {
            for (int i = _hidden.Count - 1; i >= 0; i--)
            {
                var renderer = _hidden[i];
                if (renderer != null && _unfitted.Contains(renderer)) continue;
                if (renderer != null) renderer.forceRenderingOff = false;
                _hidden.RemoveAt(i);
            }
        }

        private bool Attach(Slot slot, SkinnedMeshRenderer? target, Renderer? mirror, SkinnedMeshRenderer body,
            Transform root, ArmorMesh armor)
        {
            for (int i = 0; i < _active.Count; i++)
            {
                var existing = _active[i];
                if (existing.Slot != slot) continue;
                if (existing.Matches(armor, body, target, mirror))
                {
                    existing.Seen = true;
                    return true;
                }
                existing.Release();
                _active.RemoveAt(i);
                break;
            }

            // Сюда входят и кости хвоста, у которых нет пары в скелете викинга.
            var bones = new Transform[armor.BoneNames.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                var bone = FindBone(root, armor.BoneNames[i]);
                if (bone == null)
                {
                    Plugin.Log.LogWarning($"[ArmorFixPatch] Cannot fit '{armor.FitName}': missing bone '{armor.BoneNames[i]}'.");
                    return false;
                }
                bones[i] = bone;
            }
            var rootBone = string.IsNullOrEmpty(armor.RootName) ? body.rootBone : FindBone(root, armor.RootName);
            if (rootBone == null)
            {
                Plugin.Log.LogWarning($"[ArmorFixPatch] Cannot fit '{armor.FitName}': missing root '{armor.RootName}'.");
                return false;
            }
            _active.Add(new Binding(slot, target, mirror, body, armor, bones, rootBone, root));
            return true;
        }

        private static Transform? FindBone(Transform root, string name)
        {
            foreach (var candidate in NameVariants(name))
            {
                var bone = BeastBodyPatch.FindExact(root, candidate);
                if (bone != null) return bone;
            }
            return null;
        }

        internal void SyncShapes()
        {
            SyncVisibility();
            foreach (var binding in _active) binding.SyncShapes();
        }

        internal void SetHidden(bool hideArmor)
        {
            _hideArmor = hideArmor;
            SyncVisibility();
        }

        internal void StepCapes(float deltaTime)
        {
            foreach (var binding in _active) binding.Motion?.Step(deltaTime);
        }

        private void SyncVisibility()
        {
            Binding? chest = null, legs = null;
            foreach (var binding in _active)
            {
                if (binding.Renderer == null)
                {
                    binding.SetCheeks(false);
                    continue;
                }
                if (binding.Slot == Slot.Chest) chest = binding;
                if (binding.Slot == Slot.Legs) legs = binding;
                if (!binding.Owned) continue;
                var mirror = binding.Mirror;
                bool visible = !_hideArmor && (binding.Slot != Slot.Helmet || EquipmentVisibility.ShowHelmet) &&
                    (ReferenceEquals(mirror, null) || (mirror != null && mirror.enabled &&
                       mirror.gameObject.activeInHierarchy && _hidden.Contains(mirror)));
                if (binding.Renderer.enabled != visible) binding.Renderer.enabled = visible;
                binding.SetCheeks(visible && !binding.Renderer.forceRenderingOff);
                if (!visible) binding.Motion?.Reset();
            }
            if (!_hideArmor) legs?.SyncLoincloth(chest);
        }

        internal void Clear()
        {
            foreach (var binding in _active) binding.Release();
            _active.Clear();
            _unfitted.Clear();
            RestoreUnused();
            _parts.Clear();
            _renderers.Clear();
            _legInstances = _chestInstances = _shoulderInstances = _utilityInstances = _trinketInstances = null;
            _helmetInstance = null;
            HasHelmet = false;
            _legs = _chest = _shoulder = _helmet = _shoulderVariant = _utility = _trinket = 0;
        }
    }

    private sealed class Binding
    {
        internal readonly Slot Slot;
        internal readonly bool Owned;
        internal readonly Renderer? Mirror;
        internal readonly SkinnedMeshRenderer Body;
        internal readonly SkinnedMeshRenderer Renderer;
        internal readonly CapeMotion? Motion;
        internal bool Seen = true;
        private readonly Mesh _originalMesh, _source, _copy;
        private readonly string _fitName;
        private readonly Material? _originalMaterial, _material;
        private readonly Transform[] _originalBones;
        private readonly Transform _originalRoot, _root;
        private readonly Bounds _originalBounds;
        private readonly bool _originalOffscreen;
        private readonly int[] _bodyShapes;
        private readonly GuardBend? _leftGuard, _rightGuard;
        private readonly SkirtMotion? _skirt;
        private readonly bool _hasSkirt, _hasLoincloth;
        private bool _loinclothCovered;
        private readonly int _cheekShape = -1;
        private bool _tucked;

        internal void SetCheeks(bool fitted)
        {
            if (_cheekShape < 0 || _tucked == fitted || Body == null) return;
            Body.SetBlendShapeWeight(_cheekShape, fitted ? 100f : 0f);
            _tucked = fitted;
        }

        private bool HasVisibleSkirt => _hasSkirt && Renderer.enabled &&
            !Renderer.forceRenderingOff && Renderer.gameObject.activeInHierarchy;

        internal void SyncLoincloth(Binding? chest)
        {
            if (!_hasLoincloth) return;
            bool covered = chest != null && chest.HasVisibleSkirt;
            if (_loinclothCovered == covered) return;
            // На атласе медведя обувь занимает нижнюю половину, пояс и полы верхнюю.
            // Меняем только индексы копии, сохраняя веса и коррекции лап.
            var triangles = _source.triangles;
            int count = 0;
            if (covered)
            {
                var uv = _source.uv;
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    if (uv[triangles[i]].y >= .5f) continue;
                    triangles[count++] = triangles[i];
                    triangles[count++] = triangles[i + 1];
                    triangles[count++] = triangles[i + 2];
                }
            }
            else count = triangles.Length;
            _copy.SetTriangles(triangles, 0, count, 0, calculateBounds: false);
            _loinclothCovered = covered;
        }

        // Подол поднимается по углу бедра относительно корпуса, независимо от клипа.
        private sealed class SkirtMotion
        {
            private readonly Transform _spine, _spine1, _leftHip, _leftKnee, _rightHip, _rightKnee;
            private readonly int _stride, _lift, _swingL, _swingR, _flare, _gather, _gatherSwing, _gatherFlare;

            private SkirtMotion(Mesh mesh, int lift, int stride, Transform spine, Transform spine1,
                Transform leftHip, Transform leftKnee, Transform rightHip, Transform rightKnee)
            {
                _spine = spine;
                _spine1 = spine1;
                _leftHip = leftHip;
                _leftKnee = leftKnee;
                _rightHip = rightHip;
                _rightKnee = rightKnee;
                _stride = stride;
                _lift = lift;
                _swingL = mesh.GetBlendShapeIndex("Skirt Swing L");
                _swingR = mesh.GetBlendShapeIndex("Skirt Swing R");
                _flare = mesh.GetBlendShapeIndex("Skirt Flare");
                _gather = mesh.GetBlendShapeIndex("Skirt Gather");
                _gatherSwing = mesh.GetBlendShapeIndex("Skirt Gather Swing");
                _gatherFlare = mesh.GetBlendShapeIndex("Skirt Gather Flare");
            }

            internal static SkirtMotion? Bind(Transform instance, Mesh mesh, Mesh body)
            {
                int lift = mesh.GetBlendShapeIndex("Skirt Lift");
                if (lift < 0) return null;
                var spine = BeastBodyPatch.FindExact(instance, "Spine");
                var spine1 = BeastBodyPatch.FindExact(instance, "Spine1");
                var leftHip = BeastBodyPatch.FindExact(instance, "LeftUpLeg");
                var leftKnee = BeastBodyPatch.FindExact(instance, "LeftLeg");
                var rightHip = BeastBodyPatch.FindExact(instance, "RightUpLeg");
                var rightKnee = BeastBodyPatch.FindExact(instance, "RightLeg");
                if (spine == null || spine1 == null || leftHip == null || leftKnee == null || rightHip == null || rightKnee == null)
                {
                    Plugin.Log.LogWarning($"[ArmorFixPatch] Cannot drive skirt on '{mesh.name}': incomplete spine or thigh chain.");
                    return null;
                }
                int stride = body.GetBlendShapeIndex("Stride Knee L");
                var skirt = new SkirtMotion(mesh, lift, stride, spine, spine1, leftHip, leftKnee, rightHip, rightKnee);
                if (stride < 0 || skirt._swingL < 0 || skirt._swingR < 0 || skirt._flare < 0 ||
                    skirt._gather < 0 || skirt._gatherSwing < 0 || skirt._gatherFlare < 0)
                {
                    string reason = stride < 0 ? $"missing 'Stride Knee L' on '{body.name}'" : "incomplete skirt shapes";
                    Plugin.Log.LogWarning($"[ArmorFixPatch] Cannot drive skirt on '{mesh.name}': {reason}.");
                    return null;
                }
                return skirt;
            }

            internal void Apply(SkinnedMeshRenderer body, SkinnedMeshRenderer skirt)
            {
                var up = _spine1.position - _spine.position;
                float angleL = Vector3.Angle(up, _leftHip.position - _leftKnee.position);
                float angleR = Vector3.Angle(up, _rightHip.position - _rightKnee.position);
                float left = Mathf.Clamp01((angleL - 9f) / 38f);
                float right = Mathf.Clamp01((angleR - 9f) / 38f);
                float lift = Mathf.Clamp01((Mathf.Max(angleL, angleR) - 13f) / 69f);
                float open = 1f - lift;
                float flare = Mathf.Max(left, right);
                float gather = Mathf.Clamp01(body.GetBlendShapeWeight(_stride) * .02f);
                skirt.SetBlendShapeWeight(_lift, lift * 100f);
                skirt.SetBlendShapeWeight(_swingL, left * open * 100f);
                skirt.SetBlendShapeWeight(_swingR, right * open * 100f);
                skirt.SetBlendShapeWeight(_flare, flare * open * 100f);
                skirt.SetBlendShapeWeight(_gather, gather * open * 100f);
                skirt.SetBlendShapeWeight(_gatherSwing, gather * left * open * 100f);
                skirt.SetBlendShapeWeight(_gatherFlare, gather * flare * open * 100f);
            }
        }

        // Сгиб ремня зависит от фактического угла скакательного сустава, а не от клипа тела.
        private sealed class GuardBend
        {
            private readonly int _index;
            private readonly Transform _knee, _hock, _toe;

            private GuardBend(int index, Transform knee, Transform hock, Transform toe)
            {
                _index = index;
                _knee = knee;
                _hock = hock;
                _toe = toe;
            }

            internal static GuardBend? Bind(Transform instance, Mesh mesh, int index, string side)
            {
                var knee = BeastBodyPatch.FindExact(instance, side + "Leg");
                var hock = BeastBodyPatch.FindExact(instance, side + "Foot");
                var toe = BeastBodyPatch.FindExact(instance, side + "ToeBase");
                if (knee == null || hock == null || toe == null)
                {
                    string missing = side + (knee == null ? "Leg" : hock == null ? "Foot" : "ToeBase");
                    Plugin.Log.LogWarning($"[ArmorFixPatch] Cannot drive '{mesh.GetBlendShapeName(index)}' on '{mesh.name}': missing bone '{missing}'.");
                    return null;
                }
                return new GuardBend(index, knee, hock, toe);
            }

            internal void Apply(SkinnedMeshRenderer renderer)
            {
                var pivot = _hock.position;
                float angle = Vector3.Angle(_knee.position - pivot, _toe.position - pivot);
                renderer.SetBlendShapeWeight(_index, 100f * Mathf.Clamp01((136f - angle) / 80f));
            }
        }

        internal Binding(Slot slot, SkinnedMeshRenderer? target, Renderer? mirror, SkinnedMeshRenderer body,
            ArmorMesh armor, Transform[] bones, Transform root, Transform instance)
        {
            Slot = slot;
            Body = body;
            Owned = target == null;
            Mirror = mirror;
            if (target == null)
            {
                var item = new GameObject(armor.FitName) { layer = body.gameObject.layer };
                item.transform.SetParent(body.transform.parent, false);
                target = item.AddComponent<SkinnedMeshRenderer>();
            }
            var renderer = Renderer = target;
            _originalMesh = renderer.sharedMesh;
            _originalMaterial = renderer.sharedMaterial;
            _originalBones = renderer.bones;
            _originalRoot = renderer.rootBone;
            _originalBounds = renderer.localBounds;
            _originalOffscreen = renderer.updateWhenOffscreen;
            _root = root;
            _source = armor.Mesh;
            _fitName = armor.FitName;
            if (slot == Slot.Helmet && armor.FittedHelmet)
                _cheekShape = body.sharedMesh.GetBlendShapeIndex(
                    _fitName.StartsWith("HelmetBronze_", StringComparison.Ordinal)
                        ? HelmetCheeks.Upper : HelmetCheeks.Full);
            _copy = UnityEngine.Object.Instantiate(_source);
            _copy.name = _fitName + "(Clone)";
            if (slot != Slot.Helmet && body.sharedMesh.GetBlendShapeIndex(BodyMorph.Broad) >= 0)
                BodyMorph.Fit(_copy, armor.ToModel, body.sharedMesh);
            _bodyShapes = new int[_copy.blendShapeCount];
            for (int i = 0; i < _bodyShapes.Length; i++)
            {
                string name = _copy.GetBlendShapeName(i);
                if (slot == Slot.Legs && name is "Guard Bend L" or "Guard Bend R")
                {
                    _bodyShapes[i] = -1;
                    if (name == "Guard Bend L") _leftGuard = GuardBend.Bind(instance, _copy, i, "Left");
                    else _rightGuard = GuardBend.Bind(instance, _copy, i, "Right");
                }
                else _bodyShapes[i] = body.sharedMesh.GetBlendShapeIndex(name);
            }

            renderer.sharedMesh = _copy;
            renderer.bones = bones;
            renderer.rootBone = root;
            renderer.updateWhenOffscreen = true;
            renderer.localBounds = armor.Bounds;
            if (slot == Slot.Shoulder)
                Motion = CapeMotion.Bind(renderer, instance, _fitName);
            if (slot is Slot.Chest or Slot.Legs)
                _skirt = SkirtMotion.Bind(instance, _copy, body.sharedMesh);
            _hasSkirt = slot == Slot.Chest && (_skirt != null ||
                _fitName is "ArmorRagsChest_beast_F" or "ArmorRagsChest_beast_M" or
                    "ArmorRagsChest_dragon_beast_F" or "ArmorRagsChest_dragon_beast_M");
            _hasLoincloth = slot == Slot.Legs && _fitName.StartsWith("ArmorBerserkerLegs_", StringComparison.Ordinal);
            var template = Owned || _originalMaterial == null ? body.sharedMaterial : _originalMaterial;
            if (template != null)
            {
                _material = FitMaterial(template, armor);
                renderer.sharedMaterial = _material;
            }
            SyncShapes();
        }

        internal bool Matches(ArmorMesh armor, SkinnedMeshRenderer body, SkinnedMeshRenderer? target, Renderer? mirror) =>
            Renderer != null && (Owned ? target == null : Renderer == target) && ReferenceEquals(Mirror, mirror) &&
            armor.FitName == _fitName && armor.Mesh == _source && Body == body && Renderer.sharedMesh == _copy
            && _root != null && Renderer.rootBone == _root;

        internal void SyncShapes()
        {
            if (_bodyShapes.Length == 0 || Renderer == null || Renderer.sharedMesh != _copy || Body == null) return;
            for (int i = 0; i < _bodyShapes.Length; i++)
                if (_bodyShapes[i] >= 0)
                    Renderer.SetBlendShapeWeight(i, Body.GetBlendShapeWeight(_bodyShapes[i]));
            _leftGuard?.Apply(Renderer);
            _rightGuard?.Apply(Renderer);
            _skirt?.Apply(Body, Renderer);
        }

        internal void Release()
        {
            SetCheeks(false);
            Motion?.Release();
            if (Owned && Renderer != null)
            {
                Renderer.enabled = false;
                BeastBodyRig.DestroyOwnedObject(Renderer.gameObject);
            }
            else if (Renderer != null)
            {
                if (Renderer.sharedMesh == _copy)
                {
                    Renderer.sharedMesh = _originalMesh;
                    Renderer.bones = _originalBones;
                    Renderer.rootBone = _originalRoot;
                    Renderer.updateWhenOffscreen = _originalOffscreen;
                    Renderer.localBounds = _originalBounds;
                }
                if (_material != null && Renderer.sharedMaterial == _material)
                    Renderer.sharedMaterial = _originalMaterial;
            }
            if (_copy != null) BeastBodyRig.DestroyOwnedObject(_copy);
            if (_material != null) BeastBodyRig.DestroyOwnedObject(_material);
        }
    }

    private static Material FitMaterial(Material template, ArmorMesh armor)
    {
        // Ванильная юбка использует Custom/Player. Старый _ChestTex закрыл бы новый атлас.
        var material = BeastBodyPatch.CreateBodyMaterial(template, armor.MaterialDiffuse);
        if (armor.MaterialEmission != null && material.HasProperty("_EmissionMap"))
        {
            material.SetTexture("_EmissionMap", armor.MaterialEmission);
            if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", Color.white * 2.5f);
            material.EnableKeyword("_EMISSION");
        }
        // Шейдеры Valheim читают порог напрямую. Для Standard включаем и сам режим отсечения.
        if (armor.AlphaCutoff is float cutoff && material.HasProperty("_Cutoff"))
        {
            material.SetFloat("_Cutoff", cutoff);
            if (material.HasProperty("_Mode"))
            {
                material.SetFloat("_Mode", 1f);
                material.SetOverrideTag("RenderType", "TransparentCutout");
                material.EnableKeyword("_ALPHATEST_ON");
                material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            }
        }
        if (material.HasProperty("_SkinBumpMap")) material.SetTexture("_SkinBumpMap", armor.MaterialNormal);
        if (material.HasProperty("_BumpMap"))
        {
            material.SetTexture("_BumpMap", armor.MaterialNormal);
            if (armor.MaterialNormal != null) material.EnableKeyword("_NORMALMAP");
        }
        if (armor.MaterialMetallic == null)
        {
            // У исходного бронзового нагрудника весь атлас стал бы металлическим.
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
            if (material.HasProperty("_MetalGloss")) material.SetFloat("_MetalGloss", 0f);
            if (material.HasProperty("_UseGlossmap")) material.SetFloat("_UseGlossmap", 0f);
        }
        else
        {
            if (material.HasProperty("_MetallicGlossMap"))
            {
                material.SetTexture("_MetallicGlossMap", armor.MaterialMetallic);
                material.EnableKeyword("_METALLICGLOSSMAP");
            }
            else if (material.HasProperty("_SpecGlossMap"))
            {
                material.SetTexture("_SpecGlossMap", armor.MaterialMetallic);
                material.EnableKeyword("_SPECGLOSSMAP");
            }
            else Plugin.Log.LogWarning($"[ArmorFixPatch] '{material.shader.name}' cannot use '{armor.MaterialMetallic.name}'.");
        }
        return material;
    }
}
