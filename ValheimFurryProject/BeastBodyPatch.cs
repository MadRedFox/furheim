using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

// Хост управляет порядком применения позы и временем жизни отдельного скелета.
public interface ITurningProviderV1
{
    bool Ready { get; }
    bool Active { get; }
    ITurningRigV1? Bind(Transform player, Transform model, SkinnedMeshRenderer renderer);
}

public interface ITurningRigV1 : IDisposable
{
    void RestorePose();
    void Apply(Animator animator, Transform? support, bool preserveUpperBody);
}

// Скелет и материал принадлежат конкретному игроку или окну предпросмотра.
[HarmonyPatch(typeof(SpeciesController), nameof(SpeciesController.UpdateStates))]
static partial class BeastBodyPatch
{
    // ── Per-host rig (multi-instance refactor 2026-04-22) ──────────────
    //
    // Per-host state (the live parallel-skeleton instance, bone pairs, bind
    // snapshots, diagnostic flags) used to live as statics inside this class,
    // which caused the live player and the AzuEPI inventory preview Humanoid
    // to fight over a single `_bundleInstance` — every tick the losing side
    // would observe a stale-parent and rebuild, burning FPS.  Each host now
    // gets its own BeastBodyRig MonoBehaviour attached to its Humanoid
    // transform; the 13 old statics are now properties that read/write
    // `_currentRig`'s instance data.
    //
    // `_currentRig` is re-pointed at the start of every entry point:
    //   • Postfix (both Harmony UpdateStates hook and the direct call from
    //     AzuPreviewCompat) points it at the host passed in as `vfpPlayer`.
    //   • BeastBodyRig.LateUpdate points it at `this` before calling
    //     SyncBones, so the hot-loop reads resolve to the right rig.
    internal static BeastBodyRig? _currentRig;
    internal static ITurningProviderV1? TurningProvider;

    /// <summary>Get (or create) the <see cref="BeastBodyRig"/> attached to
    /// <paramref name="host"/>.  Unity GC-collects the component along with
    /// the host GameObject, so no explicit teardown is needed on character
    /// destruction.</summary>
    private static BeastBodyRig GetOrAddRig(Humanoid host)
    {
        var rig = host.GetComponent<BeastBodyRig>();
        if (rig == null) rig = host.gameObject.AddComponent<BeastBodyRig>();
        // Awake is deferred for inactive hosts, so register before setup can use the rig.
        _allRigs.Add(rig);
        // Record the host back-reference for per-host rig operations.
        rig.Host = host;
        return rig;
    }

    // Хост может быть копией в окне предпросмотра, а текущий скелет принадлежать другому игроку.
    internal static bool IsBundleReadyFor(Humanoid host)
    {
        if (host == null) return false;
        var rig = host.GetComponent<BeastBodyRig>();
        var vis = host.m_visEquipment;
        return rig != null && rig.HideHumanBodyBundle && rig.SkeletonReady && rig.BundleInstance != null &&
            vis != null && rig.SourceBody == vis.m_bodyModel && rig.SourceModelIndex == vis.GetModelIndex();
    }

    /// <summary>
    /// If a parallel bundle skeleton is live on <paramref name="host"/>, returns
    /// the bundle Transform equivalent of <paramref name="gameBone"/> (matched
    /// by identity against the rig's <c>BonePairs</c> table).  Returns <c>null</c>
    /// if no rig is live, the skeleton isn't ready, or the bone has no mapped
    /// pair.
    ///
    /// <para>Used by <see cref="HairAndHelmetFix"/> to re-parent the hair/helmet
    /// proxy bone onto the bundle skeleton, so hair sits on the RENDERED beast
    /// head (bundle <c>Head_1</c>) instead of the invisible vanilla head.
    /// SyncBones aligns world-rotations between the two skeletons, so substituting
    /// the bundle bone for the vanilla bone translates the hair by the small
    /// bundle-vs-vanilla head positional delta without inducing rotation skew.</para>
    /// </summary>
    internal static Transform? TryGetBundleBone(Humanoid host, Transform gameBone)
    {
        if (host == null || gameBone == null) return null;
        var rig = host.GetComponent<BeastBodyRig>();
        if (rig == null || !rig.HideHumanBodyBundle || !rig.SkeletonReady || rig.BonePairs == null) return null;
        var pairs = rig.BonePairs;
        for (int i = 0; i < pairs.Length; i++)
        {
            if (ReferenceEquals(pairs[i].Game, gameBone))
                return pairs[i].Bundle;
        }
        return null;
    }

    private sealed class BundleVariant
    {
        public readonly GameObject Prefab;
        public readonly Texture2D Skin;
        public readonly Sprite? Icon;
        public readonly string Key;
        public readonly string Code;
        public readonly string Species;
        public readonly int ArmorModelIndex;
        public readonly FemaleDigitigradeLocomotion.Clips? Clips;
        public readonly AnimationClip? Walk;

        public BundleVariant(AssetBundle bundle, GameObject prefab, Texture2D skin, Sprite? icon, FemaleDigitigradeLocomotion.Clips? clips)
        {
            Prefab = prefab;
            Skin = skin;
            Icon = icon;
            Key = skin.name;
            Code = Key.Substring(0, Key.Length - 2);
            string model = prefab.name;
            Species = model.Substring(0, model.Length - 2);
            ArmorModelIndex = model.EndsWith("_F", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            Clips = clips;
            Walk = clips == null ? null : FemaleDigitigradeLocomotion.LoadWalk(bundle, model, clips);
        }
    }

    private static readonly Dictionary<string, BundleVariant> _bundleVariants
        = new Dictionary<string, BundleVariant>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, HybridFur> _furByModel = new(StringComparer.Ordinal);

    internal static HybridFur.Binding? BindFur(string model, SkinnedMeshRenderer body, Texture2D skin) =>
        _furByModel.TryGetValue(model, out var fur) ? new HybridFur.Binding(fur, body, skin, _transparentPixel!) : null;

    internal static Dictionary<string, Texture2D> GetBundledSkinVariants()
    {
        var skins = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _bundleVariants)
        {
            if (pair.Value.Skin != null)
                skins[pair.Key] = pair.Value.Skin;
        }
        return skins;
    }

    private static Texture2D? GetRigSkin(BeastBodyRig? rig)
    {
        if (rig == null) return null;
        string? key = rig.ActiveBundleVariantKey;
        if (key == null || key.Length == 0 || !_bundleVariants.TryGetValue(key, out var variant))
            return null;
        return DevSkinOverrides.Resolve(variant.Key, variant.Skin);
    }

    private static void BindSkin(Material material, Texture2D skin)
    {
        int mainTexId = Shader.PropertyToID("_MainTex");
        if (material.HasProperty(mainTexId) && material.GetTexture(mainTexId) != skin)
            material.SetTexture(mainTexId, skin);
        if (material.mainTexture != skin)
            material.mainTexture = skin;
    }

    internal static void PruneDestroyedRigs()
    {
        // OnDestroy may not run on a host that was never activated.
        _allRigs.RemoveWhere(rig =>
        {
            if (ReferenceEquals(rig, null)) return true;
            if (rig != null) return false;
            if (rig!.BundleCleanMat != null)
            {
                UnityEngine.Object.Destroy(rig.BundleCleanMat);
                rig.BundleCleanMat = null;
            }
            return true;
        });
    }

    // Includes disabled preview rigs so no material keeps a retired override.
    internal static bool RebindDevSkinOverrides()
    {
        PruneDestroyedRigs();
        bool success = true;
        foreach (var rig in _allRigs)
        {
            if (rig == null) continue;
            var material = rig.BundleCleanMat;
            if (material == null) continue;
            string? key = rig.ActiveBundleVariantKey;
            if (key == null || key.Length == 0 || !_bundleVariants.TryGetValue(key, out var variant))
            {
                success = false;
                continue;
            }
            var skin = DevSkinOverrides.Resolve(key, variant.Skin);
            if (skin == null) continue; // Variants without a bundled skin cannot have an override.
            try
            {
                BindSkin(material, skin);
                rig.Fur?.SetSkin(skin);
            }
            catch (Exception ex)
            {
                if (!_skinRebindFailureLogged)
                    Plugin.Log.LogWarning($"[BeastBodyPatch] Could not refresh a rig's skin: {ex.Message}");
                _skinRebindFailureLogged = true;
                success = false;
            }
        }
        if (success) _skinRebindFailureLogged = false;
        return success;
    }

    private static bool _skinRebindFailureLogged;

    internal static bool TryGetVariantAssets(string key, out GameObject? prefab, out Texture2D? skin)
    {
        prefab = null;
        skin = null;
        if (string.IsNullOrEmpty(key) || !_bundleVariants.TryGetValue(key, out var variant))
            return false;
        prefab = variant.Prefab;
        skin = variant.Skin;
        return true;
    }

    // One-shot gate for the heavy bundle-setup DIAG logs (transform trees,
    // per-SMR bindpose matrices, REST(world) eulers, Hips parent chains).
    // Set true after the first successful SetupBundleSkeleton.  If stale
    // rebuilds ever re-fire (shouldn't, but defensively), subsequent setups
    // skip the ~120-line dump to avoid torching FPS via log I/O + string
    // allocation.  Reset back to false at Init() and on variant-key change
    // so the next character/species logs a fresh baseline.
    // Per-host: each host (live player + AzuEPI preview) logs once.
    private static bool _verboseSetupLogged
    {
        get => _currentRig != null && _currentRig.VerboseSetupLogged;
        set { if (_currentRig != null) _currentRig.VerboseSetupLogged = value; }
    }

#if DEBUG
    private static bool DumpRigDiagnostics => true;
#else
    private static bool DumpRigDiagnostics => false;
#endif

    internal static AssetBundle? SpeciesBundle { get; private set; }
    private static Stream? _speciesStream;

    public static Humanoid? ForeignPreviewTarget;

    // ── Live parallel skeleton (per-host via BeastBodyRig) ─────────────
    // These three used to be statics, which caused ping-pong between the
    // live player and the AzuEPI inventory preview.  Now each host's rig
    // holds its own; the properties below route to `_currentRig`.
    private static GameObject? _bundleInstance
    {
        get => _currentRig?.BundleInstance;
        set { if (_currentRig != null) _currentRig.BundleInstance = value; }
    }
    private static BonePair[]? _bonePairs
    {
        get => _currentRig?.BonePairs;
        set { if (_currentRig != null) _currentRig.BonePairs = value; }
    }
    private static bool _skeletonReady
    {
        get => _currentRig != null && _currentRig.SkeletonReady;
        set { if (_currentRig != null) _currentRig.SkeletonReady = value; }
    }

    // Index into _bonePairs for the Hips bone pair (the parallel skeleton's
    // ROOT bone — its children are all the other bones).  Cached at setup so
    // the SyncBones hot loop can do a root-position sync without a name-
    // based lookup every frame.  -1 if Hips wasn't found (shouldn't happen).
    //
    // Root position sync fixes two symptoms that share a cause:
    //  • character walking → bundle body lags behind the animated game Hips
    //    (Species anim has root-motion translation in Hips relative to Player),
    //    producing visible orbit between bundle body and species head/tail.
    //  • crouching / sitting → game Hips drops in world Y, bundle Hips_1
    //    stays at its authored localPos, lynx floats at standing height.
    // Naive fix (copy game Hips world pos onto bundle Hips_1) overshoots,
    // because the two skeletons have DIFFERENT bind-time hip heights (the
    // bundle's Hips_1 authored localPos was chosen so its own bindposes
    // produce upright geometry — copying the game's hip height on top
    // launches the lynx up by ≈1m).
    //
    // Correct fix: delta-from-bind.  Track how far the game Hips has moved
    // from its bind position (both expressed in Player(Clone)-local space
    // for a stable, character-anchored frame), then add that same delta on
    // top of the bundle's authored bind position.  Each skeleton sits at
    // its own bind at rest, and animates by the same relative motion.
    //
    //   delta   = gameHipsLocalNow - _gameHipsBindPlayerLocal
    //   target  = _bundleHipsBindPlayerLocal + delta     (Player-local)
    //   bundleHips.position = playerRoot.TransformPoint(target)   (→world)
    // Per-host via BeastBodyRig.
    private static int _hipsPairIndex
    {
        get => _currentRig != null ? _currentRig.HipsPairIndex : -1;
        set { if (_currentRig != null) _currentRig.HipsPairIndex = value; }
    }

    // Bind-time Hips position of the GAME skeleton, expressed in
    // Player(Clone)-local space.  Derived from the SMR bindpose math:
    //   bone_lwm_at_bind_now = SMR.localToWorldMatrix * bindpose[i].inverse
    //   worldPos = translation column of that matrix
    //   playerLocal = playerRoot.InverseTransformPoint(worldPos)
    // Populated alongside gameBindRotByName in SetupBundleSkeleton().
    // Per-host via BeastBodyRig.
    private static Vector3 _gameHipsBindPlayerLocal
    {
        get => _currentRig != null ? _currentRig.GameHipsBindPlayerLocal : Vector3.zero;
        set { if (_currentRig != null) _currentRig.GameHipsBindPlayerLocal = value; }
    }

    // Bind-time Hips position of the BUNDLE skeleton, expressed in
    // Player(Clone)-local space.  Captured once at setup, BEFORE any
    // SyncBones call, so the bundle is at its native armature rest
    // (Animator has been disabled).  Per-host via BeastBodyRig.
    private static Vector3 _bundleHipsBindPlayerLocal
    {
        get => _currentRig != null ? _currentRig.BundleHipsBindPlayerLocal : Vector3.zero;
        set { if (_currentRig != null) _currentRig.BundleHipsBindPlayerLocal = value; }
    }

    // True once both bind positions above have been captured successfully.
    // SyncBones gates the delta-from-bind logic on this.  Per-host.
    private static bool _hipsBindCaptured
    {
        get => _currentRig != null && _currentRig.HipsBindCaptured;
        set { if (_currentRig != null) _currentRig.HipsBindCaptured = value; }
    }

    // True when the bundle Hips bind position came from BUNDLE SMR bindposes
    // (i.e. anatomical hip height ≈ 1.08m, with headroom below for sitting).
    // False when we fell back to the bundle Transform (Hips_1 at Y=0, no
    // headroom) — in that case SyncBones must restrict Hips translation to
    // XZ only, otherwise sit/crouch sinks the lynx underground.  Per-host.
    private static bool _useFullXyzHipsSync
    {
        get => _currentRig != null && _currentRig.UseFullXyzHipsSync;
        set { if (_currentRig != null) _currentRig.UseFullXyzHipsSync = value; }
    }

    // One-shot flag: logs post-sync world positions for key bones once after
    // the very first SyncBones call, to compare bundle vs game bone world
    // positions + lossyScale.  See DiagPostSync() below.  Per-host (each
    // host logs once).
    private static bool _postSyncLogged
    {
        get => _currentRig != null && _currentRig.PostSyncLogged;
        set { if (_currentRig != null) _currentRig.PostSyncLogged = value; }
    }

    // One-shot flag: dumps every enabled+active renderer under Player(Clone)/Visual
    // once after the first SyncBones, with world bounds + material shader + main
    // texture name.  Used to hunt down stray grey patches / unexpected meshes
    // rendering on beast characters.  See DiagVisibleRenderers() below.  Per-host.
    private static bool _visibleRenderersLogged
    {
        get => _currentRig != null && _currentRig.VisibleRenderersLogged;
        set { if (_currentRig != null) _currentRig.VisibleRenderersLogged = value; }
    }

    /// <summary>
    /// One entry per matched bone between game and bundle skeletons.
    ///
    /// We retarget in WORLD space rather than local space.  Reason: the game
    /// and bundle skeletons have different hierarchies (game has an Armature
    /// node with 270°X rotation between Visual and Hips; bundle does not) and
    /// often different Blender-imported bone roll axes.  A local-rotation
    /// delta copy (bundleBone.localRotation = correction * gameBone.localRotation)
    /// therefore maps "a tilt forward" in the game onto the bundle's own local
    /// axes, which point a different direction in the world — producing the
    /// "stooped-forward, legs-back" flying pose we observed.
    ///
    /// World-space formula:
    ///     bundleBone.rotation = gameBone.rotation * GameRestWorldInv * BundleRestWorld
    ///
    /// Both rest quaternions are captured at setup time, once.  Per frame we
    /// compute "how much has the game bone rotated in world space since rest"
    /// and apply that exact same world-space rotation onto the bundle's rest
    /// pose — axis alignment between local frames no longer matters.
    /// </summary>
    // Visibility note: `internal` (not `private`) so BeastBodyRig — which
    // owns per-host state including the BonePair[] — can declare the field
    // type.  Both types live in the same assembly, so no public surface.
    internal struct BonePair
    {
        public Transform Game;
        public Transform Bundle;
        // Inverse of the game bone's WORLD rest rotation — derived from SMR
        // bindposes (gameBindRotByName) so it reflects the true avatar bind
        // pose, not an animated Transform snapshot.  Fallback: gameBone.rotation.
        public Quaternion GameRestWorldInv;
        // Bundle bone's WORLD rest rotation — derived from SMR bindposes
        // (bundleBindRotByName), same reason as above.  Using Transform
        // rotation here was contaminated by Unity sampling the prefab's default
        // animation clip's first frame before we disable the Animator (fixed
        // 2026-04-23).  Fallback: bundleBone.rotation.
        public Quaternion BundleRestWorld;
    }

    // Shared empty mesh used to blank out the human body SMR without disabling it.
    // Keeping the SMR enabled prevents the Animator from culling (no T-pose).
    // Created once in Init(); large artificial bounds keep the Animator running even
    // when the character moves far from the origin.
    private static Mesh? _emptyMesh;

    // 1×1 fully-transparent RGBA(0,0,0,0) texture used to silence Custom/Player
    // overlay slots on the bundle material without causing a "white lynx":
    // setting a Unity shader texture property to `null` falls back to the engine's
    // default *white* texture (1,1,1,1 alpha=1), which the shader then composites
    // as full-opacity white over the base — the opposite of what we want.
    // Sampling this transparent texture returns (0,0,0,0), so the overlay path
    // contributes nothing and the base _MainTex shows through unchanged.
    private static Texture2D? _transparentPixel;

    // Scratch MaterialPropertyBlock used by EnforceNeutralSkinTint to push
    // _SkinColor=white onto every bundle SMR.  Custom/Player multiplies
    // _MainTex by _SkinColor (the player's chosen skin tint).  For the human
    // body this produces the customised skin colour; for our bundle SMRs the
    // base _MainTex is the species fur atlas and any tint multiplied in
    // darkens the fur (a dark-skinned Viking ⇒ near-black snow leopard).
    //
    // Per-renderer MPB overrides win over both the shared material's value
    // AND any external SetColor on that material (so VisEquipment scribbling
    // _SkinColor onto Custom/Player materials in the scene can't leak in).
    // One static instance is enough because Unity copies the block's contents
    // into the renderer at SetPropertyBlock-time; we can reuse the buffer.
    private static MaterialPropertyBlock? _bundleSkinColorMpb;
    private static readonly int _skinColorPropId = Shader.PropertyToID("_SkinColor");

    private static Material? _bundleCleanMat
    {
        get => _currentRig?.BundleCleanMat;
        set { if (_currentRig != null) _currentRig.BundleCleanMat = value; }
    }

    /// <summary>
    /// The current host's clone of the bundle skeleton's material (null until
    /// SetupBundleSkeleton has run for that host).  Overlay slots (_ChestTex,
    /// _LegsTex, _ShoulderTex, _UtilityTex and their bump/metal siblings) are
    /// pre-silenced with a 1×1 transparent texture — armor code may overwrite
    /// any of these with beast-UV-space textures to get shader-side compositing
    /// for free.
    /// </summary>
    internal static Material? BundleCleanMaterial => _bundleCleanMat;

    private static readonly Dictionary<int, Mesh> _humanBodyMeshCache = new();

    // Every BeastBodyRig self-registers here in Awake and removes itself in
    // OnDestroy.  OnCameraPreRender walks this set once per frame to enforce
    // the body-blank on each beast host's m_bodyModel — the one place in the
    // mod that is multiplayer-aware by construction rather than by local-only
    // shortcut.  HashSet (not List) so rig teardown is O(1).
    internal static readonly HashSet<BeastBodyRig> _activeRigs = new();
    internal static readonly HashSet<BeastBodyRig> _allRigs = new();

    // Карта и канал общие, но раскладка одежды зависит от атласа тела.
    private enum ClothingLayout { Shared, Doe, Stag, Dragon }
    private static readonly Dictionary<(int, MaskChannel, ClothingLayout), Texture2D> _preMaskedCache = new();

    /// <summary>
    /// Dedup set for <see cref="LogSlotStateOnce"/>.  Key is a hash of
    /// (legItem, chestItem, legTexId, chestTexId) so we log once per
    /// distinct slot state — enough to see changes without spamming every
    /// frame.
    /// </summary>
    private static readonly HashSet<int> _loggedSlotStates = new();

    private const string BundleResource = "ArcticFox.Furheim.assets.bundles.species.bundle";
    internal static IReadOnlyList<(string Code, Sprite? Icon, string Species)> Appearances { get; private set; }
        = Array.Empty<(string, Sprite?, string)>();

    private static void LoadSpeciesBundle()
    {
        if (_speciesStream != null) throw new InvalidOperationException("species.bundle already loaded.");
        _speciesStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BundleResource)
            ?? throw new InvalidDataException($"Missing embedded resource '{BundleResource}'.");
        bool loaded = false;
        try
        {
            SpeciesBundle = AssetBundle.LoadFromStream(_speciesStream);
            if (SpeciesBundle == null)
                throw new InvalidDataException("Unity could not load species.bundle.");
            RegisterSpecies(SpeciesBundle);
            loaded = true;
        }
        finally
        {
            if (!loaded) UnloadSpeciesBundle(true);
        }
    }

    internal static void UnloadSpeciesBundle(bool destroyAssets = false)
    {
        // Unity читает поток при отложенной загрузке ресурсов вплоть до выгрузки бандла.
        if (SpeciesBundle != null) SpeciesBundle.Unload(destroyAssets);
        SpeciesBundle = null;
        _speciesStream?.Dispose();
        _speciesStream = null;
        _bundleVariants.Clear();
        BodyMorph.Clear();
        _furByModel.Clear();
        Appearances = Array.Empty<(string, Sprite?, string)>();
    }

    private static void RegisterSpecies(AssetBundle bundle)
    {
        // В меню и в сохранении один код окраса для обеих моделей тела.
        var clips = FemaleDigitigradeLocomotion.Load(bundle);
        var appearances = new List<(string, Sprite?, string)>();
        void Register(BundleVariant variant)
        {
            _bundleVariants.Add(variant.Key, variant);
            // Мех общий для всех окрасов одного префаба, независимо от пола.
            var prefab = variant.Prefab;
            if (variant.Key != prefab.name) return;
            var fur = HybridFur.Load(bundle, prefab);
            HelmetCheeks.Prepare(prefab, fur?.Mesh);
            BodyMorph.Prepare(prefab, fur?.Mesh);
            if (fur != null) _furByModel.Add(prefab.name, fur);
        }

        FemaleDigitigradeLocomotion.Clips? deerClips = null;
        foreach (var (prefab, skin, icon) in FemaleDigitigradeRig.Load(bundle))
        {
            var motions = prefab.name == "deer_F" ? (deerClips ??= FemaleDigitigradeLocomotion.LoadDeer(bundle)) : clips;
            var variant = new BundleVariant(bundle, prefab, skin, icon, motions);
            Register(variant);
            appearances.Add((variant.Code, icon, variant.Species));
        }
        var maleCoats = FemaleDigitigradeRig.LoadMale(bundle, out var maleClips);
        foreach (var (prefab, skin, icon) in maleCoats)
        {
            // Все мужские окрасы разделяют клипы своей позы покоя.
            var variant = new BundleVariant(bundle, prefab, skin, icon, maleClips);
            if (!_bundleVariants.TryGetValue(variant.Code + "_F", out var female) ||
                female.Code != variant.Code || female.Species != variant.Species)
                throw new InvalidDataException($"Male coat {variant.Key} has no matching coat on {variant.Species}_F.");
            Register(variant);
        }
        Appearances = appearances.AsReadOnly();
        Plugin.Log.LogInfo($"[BeastBodyPatch] Coats in species.bundle: {string.Join(", ", _bundleVariants.Keys)}.");
    }

    internal static void Init()
    {
        LoadSpeciesBundle();

        // Create the shared empty mesh used to hide the human body SMR.
        _emptyMesh = new Mesh();
        _emptyMesh.name = "furheim_empty";
        // Large bounds so the Animator doesn't cull when the character moves around.
        _emptyMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100f);

        // Create the 1×1 transparent texture used to silence Custom/Player overlay slots.
        // Needed because `null` on a shader texture slot maps to Unity's default white
        // texture — which causes full-white compositing on any shader with overlay blending.
        _transparentPixel = new Texture2D(1, 1, TextureFormat.RGBA32, mipChain: false, linear: true);
        _transparentPixel.name = "furheim_transparent_1x1";
        _transparentPixel.SetPixel(0, 0, new Color(0f, 0f, 0f, 0f));
        _transparentPixel.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        _transparentPixel.wrapMode   = TextureWrapMode.Clamp;
        _transparentPixel.filterMode = FilterMode.Point;

        // Register a Camera.onPreRender callback to blank the human body SMR right
        // before each frame is drawn.  Valheim's VisEquipment restore the
        // original sharedMesh during their Update/LateUpdate phases — both of which
        // run BEFORE rendering.  Our UpdateStates postfix therefore loses the race:
        // VisEquipment restores after us, and the human body re-appears for that frame.
        // Camera.onPreRender fires after ALL game logic (Update, LateUpdate, Coroutines)
        // and before the GPU draw, so it is the last writer and always wins.
        Camera.onPreRender += OnCameraPreRender;
        Plugin.Log.LogInfo("[FurryBodyPatch] Camera.onPreRender callback registered.");
    }

    private static BundleVariant? SelectVariant(string? species, int modelIndex)
    {
        if (string.IsNullOrEmpty(species)) return null;
        if (modelIndex == 0 && _bundleVariants.TryGetValue(species + "_M", out var male)) return male;
        _bundleVariants.TryGetValue(species + "_F", out var variant);
        return variant;
    }

    internal static Sprite? GetModelIcon(string code, int modelIndex) => SelectVariant(code, modelIndex)?.Icon;

    [HarmonyPostfix]
    public static void Postfix(SpeciesController __instance)
    {
        if (__instance == null) return;
        var host = __instance.VFPPlayer;
        if (host == null || host.m_visEquipment == null || host.m_visEquipment.m_bodyModel == null) return;
        if (host != ForeignPreviewTarget && Player.m_localPlayer != null && host != Player.m_localPlayer
            && (__instance.m_nview == null || !__instance.m_nview.IsValid()))
            return;

        var vis = host.m_visEquipment;
        var rig = GetOrAddRig(host);
        _currentRig = rig;
        int modelIdx = vis.GetModelIndex();
        var variant = SelectVariant(__instance.CurrentSpecies, modelIdx);
        if (variant == null)
        {
            RestoreViking(host, rig);
            return;
        }

        if (rig.SkeletonReady && (rig.BonePairs == null || rig.BundleInstance == null || rig.BundleInstance.transform.parent != host.transform
            || rig.BundleRenderer == null || rig.BundleCleanMat == null || rig.SourceBody != vis.m_bodyModel || rig.SourceModelIndex != modelIdx
            || rig.ActiveBundleVariantKey == null || !_bundleVariants.TryGetValue(rig.ActiveBundleVariantKey, out var previous)
            || previous.Prefab != variant.Prefab))
        {
            RestoreViking(host, rig);
            rig.ReleaseSkeleton();
        }

        if (!rig.SkeletonReady)
        {
            SetupBundleSkeleton(host, variant);
            if (!rig.SkeletonReady)
            {
                RestoreViking(host, rig);
                return;
            }
        }

        // Смена окраса не должна сбрасывать позу и физику хвоста.
        rig.ActiveBundleVariantKey = variant.Key;
        rig.SetProportions(__instance.Proportions);
        rig.HideHumanBodyBundle = true;
        if (rig.BundleInstance != null && !rig.BundleInstance.activeSelf && !host.IsDead())
            rig.BundleInstance.SetActive(true);
        HideHumanBody(vis.m_bodyModel);
        RefreshArmor(host, rig);
    }

    internal static void RefreshArmor(Humanoid host, BeastBodyRig rig)
    {
        if (rig.BundleRenderer == null || rig.BundleInstance == null) return;
        rig.Armor.Refresh(host.m_visEquipment, rig.BundleRenderer, rig.BundleInstance.transform,
            rig.ArmorModelIndex, rig.ArmorSpecies);
        RefreshArmorVisibility(host, EquipmentVisibility.IsArmorHidden(host));
    }

    internal static void RefreshArmorVisibility(Humanoid host, bool hideArmor)
    {
        // AzuEPI может поменять видимость без полного обновления экземпляра.
        var rig = host.GetComponent<BeastBodyRig>();
        if (rig == null || !rig.HideHumanBodyBundle || rig.BundleCleanMat == null) return;
        rig.Armor.SetHidden(hideArmor);
        var skin = GetRigSkin(rig);
        if (skin == null) return;
        var material = rig.BundleCleanMat;
        BindSkin(material, skin);
        Texture2D? legs = null, chest = null;
        if (hideArmor || !ArmorFixPatch.SupportsFit(rig.ArmorModelIndex, rig.ArmorSpecies))
        {
            ClearOverlays(material);
        }
        else
        {
            var vis = host.m_visEquipment;
            var (legTex, legNorm, legMetal) = ArmorFixPatch.LegOverlay(vis, rig.ArmorModelIndex, rig.ArmorSpecies);
            var (chestTex, chestNorm, chestMetal) = ArmorFixPatch.ChestOverlay(vis, rig.ArmorModelIndex, rig.ArmorSpecies);
            LogSlotStateOnce(vis, legTex, chestTex);
            var layout = rig.ArmorSpecies switch
            {
                "dragon" => ClothingLayout.Dragon,
                "deer" => rig.ArmorModelIndex == 1 ? ClothingLayout.Doe : ClothingLayout.Stag,
                _ => ClothingLayout.Shared
            };
            legs = BindOverlay(material, "_LegsTex", "_LegsColor", "_LegsBumpMap", "_LegsMetal",
                legTex, legNorm, legMetal, MaskChannel.R, layout);
            chest = BindOverlay(material, "_ChestTex", "_ChestColor", "_ChestBumpMap", "_ChestMetal",
                chestTex, chestNorm, chestMetal, MaskChannel.G, layout);
        }
        rig.Fur?.SetCoat(skin, chest, legs);
        rig.Fur?.Sync(covered: false);
    }

    private static void RestoreViking(Humanoid host, BeastBodyRig rig)
    {
        rig.Carried.Clear();
        rig.ReleaseTurning();
        rig.HideHumanBodyBundle = false;
        if (rig.BundleInstance != null && rig.BundleInstance.activeSelf)
            rig.BundleInstance.SetActive(false);
        RestoreHumanBodyMesh(host.m_visEquipment);
        rig.Armor.Clear();
    }

    private static void OnCameraPreRender(Camera _)
    {
        foreach (var rig in _activeRigs)
        {
            if (rig == null || !rig.HideHumanBodyBundle || !rig.SkeletonReady || rig.Host == null) continue;
            var vis = rig.Host.m_visEquipment;
            if (vis == null || vis.m_bodyModel == null) continue;
            if (rig.BundleInstance == null)
            {
                RestoreHumanBodyMesh(vis);
                continue;
            }
            HideHumanBody(vis.m_bodyModel);
        }
    }

    private static void SetupBundleSkeleton(Humanoid vfpPlayer, BundleVariant variant)
    {
        try
        {
            var rig = _currentRig ?? throw new InvalidOperationException("Missing host rig.");
            rig.ActiveBundleVariantKey = variant.Key;
            rig.SourceModelIndex = vfpPlayer.m_visEquipment.GetModelIndex();
            rig.SourceBody = vfpPlayer.m_visEquipment.m_bodyModel;
            Plugin.Log.LogInfo($"[BeastBodyPatch] Activating {variant.Key} on {vfpPlayer.name} (model {rig.SourceModelIndex}).");

            // Reset the one-shot diagnostic flag so POSTSYNC re-logs every
            // time the skeleton is rebuilt (e.g. after config reload or
            // character respawn).  Cheap, one extra flag write per setup.
            _postSyncLogged         = false;
            _visibleRenderersLogged = false;

            // Instantiate the prefab as a child of the player root so it
            // moves, rotates, and scales with the character.
            Transform playerRoot = vfpPlayer.transform;
            _bundleInstance = UnityEngine.Object.Instantiate(variant.Prefab, playerRoot, false);
            _bundleInstance!.name = "furheim_bundle_skeleton";

            // ── DIAG: dump bundle instance transform tree BEFORE we reset
            // localPosition/Rotation/Scale.  Reveals any compensating scale
            // (e.g. 100x or 0.01x) baked into the prefab root or an
            // intermediate Armature node that we might be destroying.
            // Gated behind _verboseSetupLogged so only the first setup per
            // variant runs the ~30-line dump.
            if (DumpRigDiagnostics && !_verboseSetupLogged)
            {
                Plugin.Log.LogInfo("[BeastBodyPatch] DIAG bundle prefab tree (pre-reset):");
                DumpTransformTree(_bundleInstance.transform, 0, maxDepth: 3);
            }

            // ── DIAG: dump game skeleton root tree for comparison.
            // Look for the intermediate Armature node that sits between
            // Visual and Hips with the scale ~95 we suspect is causing
            // the bundle skeleton's bones to be at 1/95th effective scale.
            // Gated behind _verboseSetupLogged (see above).
            if (DumpRigDiagnostics && !_verboseSetupLogged)
            {
                Plugin.Log.LogInfo("[BeastBodyPatch] DIAG game skeleton tree:");
                Transform visualRoot = vfpPlayer.m_visEquipment.m_bodyModel.transform.parent;
                DumpTransformTree(visualRoot, 0, maxDepth: 3);
            }

            Plugin.Log.LogInfo($"[BeastBodyPatch] Bundle skeleton instantiated under '{playerRoot.name}'.");

            // Disable any Animator on the bundle — we drive bones manually.
            var bundleAnimator = _bundleInstance.GetComponentInChildren<Animator>(true);
            if (bundleAnimator != null)
            {
                bundleAnimator.enabled = false;
                Plugin.Log.LogInfo("[BeastBodyPatch] Disabled Animator on bundle skeleton.");
            }

            var renderer = _bundleInstance.GetComponentInChildren<SkinnedMeshRenderer>(true);
            rig.BundleRenderer = renderer;
            // Вариант брони определяется телом зверя независимо от модели викинга.
            rig.ArmorModelIndex = variant.ArmorModelIndex;
            rig.ArmorSpecies = variant.Species;
            if (variant.Clips != null)
                rig.Locomotion = new FemaleDigitigradeLocomotion(variant.Clips, _bundleInstance, renderer, variant.Walk);
            renderer.gameObject.layer = rig.SourceBody.gameObject.layer;
            var template = rig.SourceBody.sharedMaterial;
            if (template == null || template.shader == null)
                template = renderer.sharedMaterial;
            var skin = DevSkinOverrides.Resolve(variant.Key, variant.Skin) ?? variant.Skin;
            _bundleCleanMat = CreateBodyMaterial(template, skin);
            renderer.sharedMaterial = _bundleCleanMat;
            EnforceNeutralSkinTint();

            var suffix = new System.Text.RegularExpressions.Regex(@"(_\d+)?(\.\d+)?$");
            var pairs  = new System.Collections.Generic.List<BonePair>();
            var bundleTransforms = renderer.rootBone.GetComponentsInChildren<Transform>(true);

            // The game skeleton root — the VISUAL node (parent of m_bodyModel).
            //
            // 2026-04-22 fix: previously used `.transform.root` which resolves to
            // `Player(Clone)` — the TOP of the hierarchy.  But our bundle is
            // instantiated under `Player(Clone)` as a sibling of Visual (see
            // SetupBundleSkeleton line ~1637: `Instantiate(_bundlePrefab, playerRoot)`
            // where `playerRoot = vfpPlayer.transform` = Player(Clone)).  So a
            // depth-first search from `.root` descends into BOTH Visual AND
            // furheim_bundle_skeleton.
            //
            // Consequence for bundle-only bones (ears, tail segments, whiskers
            // — bones with NO vanilla Valheim equivalent): FindExact for e.g.
            // "Ear_L" would NOT find it in the game skeleton under Visual, then
            // fall through and find the bundle's OWN `Ear_L` — pairing the bone
            // with itself (or cross-pairing `Ear_L_001` with `Ear_L` after
            // suffix stripping makes both look up by "Ear_L").  Result: upper
            // ear bones driven by base ear bones' rest rotation → visible
            // misplacement, varying per species/sex bundle hierarchy → matches
            // the "ears misbehave on species switch, sometimes only one ear"
            // symptom the user reported.
            //
            // Scoping to `.parent` (= Visual node) restricts the search to the
            // actual game skeleton.  Bundle-only bones become legitimate MISSES
            // (increment `missed` counter, skip adding a pair) — which is the
            // CORRECT behaviour.  Species-specific bundle bones like ear/tail
            // segments are driven by TailPhysics for both tails and ears.
            //
            // Cross-check: line 1876 (`gameVisualRoot`) already uses this exact
            // pattern to build the game bind-pose map, and collects ~60 bones
            // without issue — confirming Visual contains the full game rig.
            Transform gameRoot = vfpPlayer.m_visEquipment.m_bodyModel.transform.parent;

            // ── Build game bone → BIND POSE world rotation map ──────────────
            // 2026-04-19 fix: previously we used `gameBone.rotation` (current
            // animated pose) as the game's "rest reference" for retargeting.
            // That made the bundle's pose-delta = (game animated pose - game
            // animated pose at setup tick) ≈ small idle deltas, while the
            // bundle stayed fixed at its OWN bind pose (T-pose, legs-up).  The
            // result: bundle visibly stuck in its T-pose with tiny breathing
            // wiggles — i.e. the "supine" lynx the user has been seeing.
            //
            // Correct fix: get the game bones' BIND POSE world rotations (not
            // current animated rotations) and use THOSE as the rest reference.
            //
            // Math derivation (no asset re-export needed):
            //   For any SMR with bindposes:
            //     bindpose[i] = inverse(bone_i.localToWorld_at_bind) * SMR.localToWorld_at_bind
            //   Solve for the bone's world matrix at bind:
            //     bone_i.localToWorld_at_bind = SMR.localToWorld_at_bind * bindpose[i].inverse
            //   At runtime, SMR moves with the character (player root rotates
            //   and translates), but SMR-relative-to-character is constant.
            //   So:
            //     bone_i.localToWorld_at_bind_NOW = SMR.localToWorldMatrix * bindpose[i].inverse
            //   This gives the bone's world rotation IF the character were in
            //   bind pose right now, with the player at its current orientation.
            //   The player root yaw cancels out cleanly (it's in both SMR.lwm
            //   and would have been in bone_lwm at bind, factoring through).
            //
            // Walk every SMR under the visual root and collect bindpose-derived
            // rotations AND positions.  First-found wins (multiple SMRs typically agree).
            //
            // Positions are also needed: Hips' bind WORLD position lets us
            // compute `_gameHipsBindPlayerLocal` for delta-from-bind sync
            // (see SyncBones).  We collect for every bone (cheap) so future
            // child-bone position needs are easy.
            var gameBindRotByName = new System.Collections.Generic.Dictionary<string, Quaternion>();
            var gameBindPosByName = new System.Collections.Generic.Dictionary<string, Vector3>();
            var body = vfpPlayer.m_visEquipment.m_bodyModel;
            var gameSmrs = new List<SkinnedMeshRenderer> { body };
            foreach (var smr in gameRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (smr != body) gameSmrs.Add(smr);

            // Сначала берём исходную сетку тела. У надетой брони могут быть другие bindposes.
            foreach (var smr in gameSmrs)
            {
                var source = smr == body ? GetHumanBodySourceMesh(vfpPlayer.m_visEquipment) : smr.sharedMesh;
                if (source == null) continue;
                var poses = source.bindposes;
                var bones = smr.bones;
                if (poses.Length != bones.Length) continue;

                var world = smr.localToWorldMatrix;
                for (int i = 0; i < bones.Length; i++)
                {
                    var bone = bones[i];
                    if (bone == null || gameBindRotByName.ContainsKey(bone.name)) continue;
                    var bind = world * poses[i].inverse;
                    gameBindRotByName.Add(bone.name, bind.rotation);
                    gameBindPosByName.Add(bone.name, bind.GetColumn(3));
                }
            }
            if (!gameBindRotByName.ContainsKey("Hips") || !gameBindRotByName.ContainsKey("Head"))
                throw new InvalidOperationException("Source Hips/Head bind poses not ready. Retrying on the next update.");

            // ── Build BUNDLE bone → BIND POSE world position map ────────────
            // 2026-04-19: the bundle's Hips_1 Transform reports Y=0 at runtime
            // even though Blender authors it at Y≈1.08 m (anatomical hip).
            // Somewhere in the FBX → Unity import pipeline, that translation is
            // being lost on the Transform — but bindposes MUST still encode the
            // correct bind-time bone world position, otherwise skinning would be
            // broken (and the mesh renders fine, so it isn't).
            //
            // So we extract bundle bone bind world positions from bundle SMR
            // bindposes with the SAME math we use on the game side:
            //   bone_i.localToWorld_at_bind_NOW = SMR.localToWorldMatrix * bindpose[i].inverse
            // and then the translation column is the bone's current-in-world
            // bind position.  If the bundle's bindposes really do encode
            // Hips_1 at 1.08 m, this recovers it regardless of what the
            // Transform says — and we can do delta-from-bind against a
            // meaningful reference, not (0, 0, 0).
            var bundleBindPosByName = new System.Collections.Generic.Dictionary<string, Vector3>();
            // 2026-04-23: also collect bundle bone BIND-POSE world ROTATIONS —
            // same math as position, different column.  Previously we used
            // `bundleBone.rotation` captured at setup time as the bundle rest
            // world rotation, but Unity samples the prefab's default animation
            // clip's first frame onto bone Transforms between Instantiate and
            // our Animator.enabled=false.  So `bundleBone.rotation` at line
            // ~2478 was reflecting an ANIMATED pose, not the authored digi-
            // tigrade rest.  On leg bones the sampled pose happened to match
            // the game's bindpose-derived rotation, making the retarget formula
            // `bundle.rotation = game.rotation * inv(gameRestWorld) * bundleRestWorld`
            // collapse to `bundle.rotation = game.rotation` — bundle legs then
            // followed the vanilla plantigrade animation pose, and the male
            // lynx lower leg "ripped off the knee" in the FejdStartup preview.
            //
            // Bindposes are stored on the mesh asset at authoring time, so
            // they're untouched by runtime Animator sampling.  Deriving
            // bundleRestWorld from them gives the true Blender-authored digi-
            // tigrade rest, independent of whatever frame Unity sampled.
            var bundleBindRotByName = new System.Collections.Generic.Dictionary<string, Quaternion>();
            try
            {
                var bundleSmrs = _bundleInstance.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                int bCollected = 0;
                foreach (var bsmr in bundleSmrs)
                {
                    if (bsmr == null || bsmr.sharedMesh == null || bsmr.bones == null) continue;
                    var bps = bsmr.sharedMesh.bindposes;
                    if (bps == null || bps.Length != bsmr.bones.Length) continue;

                    Matrix4x4 smrLwm = bsmr.transform.localToWorldMatrix;
                    for (int i = 0; i < bsmr.bones.Length; i++)
                    {
                        var b = bsmr.bones[i];
                        if (b == null) continue;
                        // Key by the CLEAN (suffix-stripped) bone name so lookup
                        // with game-side names works ("Hips_1" → "Hips").
                        string clean = suffix.Replace(b.name, "");
                        if (bundleBindPosByName.ContainsKey(clean)) continue;

                        Matrix4x4 boneBindLwm = smrLwm * bps[i].inverse;
                        Vector3 pos = boneBindLwm.GetColumn(3);
                        bundleBindPosByName[clean] = pos;
                        bundleBindRotByName[clean] = boneBindLwm.rotation;
                        bCollected++;
                    }
                }
                Plugin.Log.LogInfo($"[BeastBodyPatch] Bundle bind-pose positions + rotations collected from {bundleSmrs.Length} SMRs: {bCollected} unique bones.");

                // ── DIAG: dump every key in the bundle bindpose map ─────────
                // 2026-04-19: first run came back with [found=False] for "Hips"
                // even though 60 unique bones were collected, suggesting
                // Hips_1 has no vertex weights and thus isn't in any SMR's
                // bones[] array.  Listing the actual keys lets us pick the
                // right child bone to derive Hips's bind world pos from.
                if (DumpRigDiagnostics && !_verboseSetupLogged)
                {
                    var keyList = new System.Collections.Generic.List<string>(bundleBindPosByName.Keys);
                    keyList.Sort();
                    Plugin.Log.LogInfo($"[BeastBodyPatch] Bundle bindpose keys ({keyList.Count}): {string.Join(", ", keyList)}");

                    // ── DIAG: per-SMR bindpose consistency check for SEAM bones ──
                    // 2026-04-19 (male-only seam gaps hunt): if two SMRs that
                    // share a bone (e.g. Chest + Lynx both weighted to Neck)
                    // have DIFFERENT bindposes for that bone, skinning maths
                    // pulls the boundary verts in different directions during
                    // animation — visible as little gaps at the seam.  The
                    // parallel-skeleton retarget math can't fix this: the
                    // discrepancy is baked into the mesh assets at export.
                    //
                    // Iterate every seam-critical bone that's referenced by
                    // >1 SMR, derive each SMR's bind-world position + rotation
                    // independently, and log the spread.  If the spread is
                    // >1mm position or >0.1° rotation the bundle has
                    // inconsistent bindposes and needs re-export from a
                    // unified armature (all SMRs skinned from the SAME
                    // armature, not separate copies).
                    //
                    // Only runs once per variant setup (gated).
                    string[] seamBones =
                    {
                        "Neck", "Head", "Jaw",
                        "Spine", "Spine1", "Spine2",
                        "LeftShoulder", "RightShoulder",
                        "LeftArm", "RightArm",
                        "LeftForeArm", "RightForeArm",
                        "LeftUpLeg", "RightUpLeg",
                        "Hips",
                    };
                    foreach (var seamName in seamBones)
                    {
                        // Collect (smrName, bindPos, bindEuler) tuples for every SMR that references this bone.
                        var hits = new System.Collections.Generic.List<(string smr, Vector3 pos, Vector3 euler)>();
                        foreach (var bsmr in bundleSmrs)
                        {
                            if (bsmr == null || bsmr.sharedMesh == null || bsmr.bones == null) continue;
                            var bps = bsmr.sharedMesh.bindposes;
                            if (bps == null || bps.Length != bsmr.bones.Length) continue;

                            Matrix4x4 smrLwm2 = bsmr.localToWorldMatrix;
                            for (int i = 0; i < bsmr.bones.Length; i++)
                            {
                                var bone = bsmr.bones[i];
                                if (bone == null) continue;
                                string clean = suffix.Replace(bone.name, "");
                                if (clean != seamName) continue;

                                Matrix4x4 boneBindLwm = smrLwm2 * bps[i].inverse;
                                Vector3 p = boneBindLwm.GetColumn(3);
                                Vector3 e = boneBindLwm.rotation.eulerAngles;
                                hits.Add((bsmr.name, p, e));
                                break;   // Each SMR references a given bone at most once in .bones[].
                            }
                        }

                        if (hits.Count < 2) continue;   // Only interesting when shared.

                        // Compute spread: max pairwise distance in position + rotation.
                        float maxPosDelta = 0f;
                        float maxRotDelta = 0f;
                        for (int a = 0; a < hits.Count; a++)
                        {
                            for (int b = a + 1; b < hits.Count; b++)
                            {
                                float dp = Vector3.Distance(hits[a].pos, hits[b].pos);
                                // Euler diff clamped mod 360 per axis.
                                Vector3 d = hits[a].euler - hits[b].euler;
                                for (int ax = 0; ax < 3; ax++)
                                {
                                    float v = d[ax];
                                    while (v >  180f) v -= 360f;
                                    while (v < -180f) v += 360f;
                                    d[ax] = Mathf.Abs(v);
                                }
                                float dr = Mathf.Max(d.x, Mathf.Max(d.y, d.z));
                                if (dp > maxPosDelta) maxPosDelta = dp;
                                if (dr > maxRotDelta) maxRotDelta = dr;
                            }
                        }

                        bool inconsistent = maxPosDelta > 0.001f || maxRotDelta > 0.1f;
                        string tag = inconsistent ? "INCONSISTENT" : "consistent";
                        Plugin.Log.LogInfo($"[BeastBodyPatch] SEAM-BIND '{seamName}' across {hits.Count} SMRs: posSpread={maxPosDelta:F5} rotSpread={maxRotDelta:F3}° [{tag}]");
                        if (inconsistent)
                        {
                            foreach (var h in hits)
                            {
                                Plugin.Log.LogInfo($"[BeastBodyPatch]   SMR='{h.smr}' bindPos=({h.pos.x:F5}, {h.pos.y:F5}, {h.pos.z:F5}) bindEuler=({h.euler.x:F2}, {h.euler.y:F2}, {h.euler.z:F2})");
                            }
                        }
                    }

                    // ── DIAG: per-vertex seam weight check ───────────────────
                    // 2026-04-19 — SEAM-BIND came back fully [consistent] on
                    // male, so bindpose divergence isn't the root cause of
                    // the shoulder/neck seam gaps.  Pivot to testing whether
                    // seam VERTEX weights drift across SMR boundaries.  The
                    // method bakes each SMR and spatial-hashes its world-
                    // space rest verts; any cross-SMR pair under 0.5mm that
                    // has a different dominant bone is evidence the seam
                    // will split during motion.  See DiagnoseSeamVerts
                    // XML doc for interpretation guide.
                    try
                    {
                        DiagnoseSeamVerts(bundleSmrs, suffix);
                    }
                    catch (Exception vex)
                    {
                        Plugin.Log.LogWarning($"[BeastBodyPatch] SEAM-VERT diagnostic threw: {vex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[BeastBodyPatch] Failed to build bundle bind-pose map: {ex.Message}.  Will fall back to bundle Transform position for Hips bind.");
            }

            int matched = 0, missed = 0;
            foreach (Transform bundleBone in bundleTransforms)
            {
                // Strip Blender _N suffix to get the clean bone name.
                string cleanName = suffix.Replace(bundleBone.name, "");
                string dotName   = cleanName.Replace('_', '.');

                Transform? gameBone = FindExact(gameRoot, cleanName)
                                   ?? FindExact(gameRoot, dotName);
                if (gameBone == null)
                {
                    missed++;
                    continue;
                }

                // Capture WORLD-SPACE rest rotations for both bones.
                // Per frame (see SyncBones):
                //     bundleBone.rotation = gameBone.rotation * GameRestWorldInv * BundleRestWorld
                //
                // This means: "whatever world-space rotation the game bone has
                // right now, first undo its rest (→ identity-relative delta),
                // then apply the bundle's rest."  Axis-frame differences
                // between the two skeletons cancel out because we never touch
                // local-space rotations.
                //
                // BOTH sides' rest rotations come from SMR bindposes — not
                // current Transform rotations.
                //
                // Game bone's rest: derived from SMR bindposes (see map built
                // above).  Previously used current animated rotation, which
                // produced the "T-pose lynx with tiny idle wiggles" bug (setup-
                // tick pose treated as rest → bundle frozen at its own bind
                // pose forever).  Bindpose-derived gives the true avatar bind.
                //
                // Bundle bone's rest: ALSO bindpose-derived now (2026-04-23).
                // The prior `bundleBone.rotation` capture was contaminated by
                // Unity sampling the prefab's default animation clip's first
                // frame between Instantiate and Animator.enabled=false — so
                // bundleRestWorld reflected an ANIMATED pose, not the authored
                // digitigrade rest.  On leg bones the animated pose happened to
                // match game's plantigrade bindpose exactly, collapsing the
                // retarget formula to `bundle.rotation = game.rotation` and
                // making bundle legs follow vanilla plantigrade animations.
                // Symptom: male lynx lower leg "ripped off the knee" in menu
                // preview.  Using `bundleBindRotByName` (built from mesh bind-
                // poses, untouched by the Animator) fixes this.
                //
                // Fallbacks: if either map doesn't have this bone, keep the
                // old current-pose behaviour (better than skipping the bone).
                Quaternion gameRestWorld;
                if (!gameBindRotByName.TryGetValue(gameBone.name, out gameRestWorld))
                    gameRestWorld = gameBone.rotation;
                Quaternion bundleRestWorld;
                if (!bundleBindRotByName.TryGetValue(cleanName, out bundleRestWorld))
                    bundleRestWorld = bundleBone.rotation;

                // ── DIAG: log WORLD rest rotations for key bones (euler).  If
                // the game and bundle rest quaternions differ sharply, the
                // skeletons were authored in different world orientations
                // (typical: game rig has an Armature node with 270°X while
                // the bundle does not).  World-space retargeting handles this
                // transparently — the values logged here are purely diagnostic.
                // Gated behind _verboseSetupLogged so only the first setup per
                // variant logs these ~15 lines.
                if (DumpRigDiagnostics && !_verboseSetupLogged)
                {
                    string cn = gameBone.name;
                    bool isKeyBone =
                        cn == "Hips" || cn == "Spine" || cn == "Spine1" || cn == "Spine2" ||
                        cn == "Neck" || cn == "Head" ||
                        cn == "LeftUpLeg" || cn == "LeftLeg"   || cn == "LeftFoot"    || cn == "LeftToeBase" ||
                        cn == "LeftShoulder" || cn == "LeftArm" || cn == "LeftForeArm" || cn == "LeftHand";
                    if (isKeyBone)
                    {
                        Vector3 eGame   = gameRestWorld.eulerAngles;
                        Vector3 eBundle = bundleRestWorld.eulerAngles;
                        Plugin.Log.LogInfo($"[BeastBodyPatch] REST(world) '{cn}' game=({eGame.x:F1}, {eGame.y:F1}, {eGame.z:F1}) " +
                                           $"bundle=({eBundle.x:F1}, {eBundle.y:F1}, {eBundle.z:F1})");
                    }
                }

                pairs.Add(new BonePair
                {
                    Game             = gameBone,
                    Bundle           = bundleBone,
                    GameRestWorldInv = Quaternion.Inverse(gameRestWorld),
                    BundleRestWorld  = bundleRestWorld,
                });
                matched++;
            }

            _bonePairs = pairs.ToArray();
            _hipsPairIndex = pairs.FindIndex(pair => pair.Game.name == "Hips");
            if (_hipsPairIndex < 0 || !pairs.Exists(pair => pair.Game.name == "Head"))
                throw new InvalidOperationException($"Could not map Hips and Head from {variant.Prefab.name} to the character.");

            _bundleHipsBindPlayerLocal = playerRoot.InverseTransformPoint(_bonePairs[_hipsPairIndex].Bundle.position);
            _gameHipsBindPlayerLocal = playerRoot.InverseTransformPoint(gameBindPosByName["Hips"]);
            _hipsBindCaptured = true;
            _useFullXyzHipsSync = true;
            Plugin.Log.LogInfo($"[BeastBodyPatch] Bone pairs built: {matched} matched, {missed} bundle-only (tail/ears/etc).");

            foreach (var smr in _bundleInstance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                smr.enabled = true;
                smr.updateWhenOffscreen = false;

                var rootBone = smr.rootBone;

                // ── Heavy per-SMR DIAG block (~12 lines × 7 SMRs = 84 lines).
                // Gated behind _verboseSetupLogged so the rebuild path (if ever
                // triggered on same variant) doesn't torch FPS via log spam.
                if (DumpRigDiagnostics && !_verboseSetupLogged)
                {
                // ── DIAG: bones vs bindposes count (must match or skinning silently breaks).
                int boneCount = smr.bones?.Length ?? 0;
                int bpCount   = smr.sharedMesh != null ? smr.sharedMesh.bindposes.Length : 0;
                int vertCount = smr.sharedMesh?.vertexCount ?? 0;
                string bpOk   = boneCount == bpCount ? "OK" : "MISMATCH";

                Plugin.Log.LogInfo($"[BeastBodyPatch] Bundle SMR '{smr.name}' mesh={smr.sharedMesh?.name ?? "null"} rootBone={rootBone?.name ?? "null"} " +
                                   $"bones={boneCount} bindposes={bpCount} [{bpOk}] verts={vertCount} mat={smr.sharedMaterial?.name ?? "null"} shader={smr.sharedMaterial?.shader?.name ?? "null"} bounds={smr.bounds}");

                // ── DIAG: raw mesh asset bounds + sample bindpose translations.
                // mesh.bounds is the AABB of the raw vertex positions in the mesh
                // asset, independent of bone skinning.  If these extents are near
                // zero, the mesh itself was authored with vertices collapsed to
                // the origin and no runtime bone restore will rescue it — the
                // bundle has to be re-exported from Blender.
                //
                // bindpose[i] = bone_i.worldToLocal_at_bind * SMR.localToWorld_at_bind
                // so the 4th column translation is the bone's bind-time position
                // expressed in SMR-local space (negated, since it's worldToLocal).
                // Non-trivial translations (>> 0) indicate bindposes ARE recoverable:
                // we can compute bone_i.localToWorld = SMR.localToWorld * bindpose.inverse
                // and reconstruct the skeleton's rest pose at runtime.
                if (smr.sharedMesh != null)
                {
                    var mb = smr.sharedMesh.bounds;
                    // High precision (F6) to distinguish "absolute zero" from
                    // "tiny non-zero due to Scale Factor 0.01" at import.
                    Plugin.Log.LogInfo($"[BeastBodyPatch]   MESH '{smr.sharedMesh.name}' bounds: center=({mb.center.x:F6}, {mb.center.y:F6}, {mb.center.z:F6}) extents=({mb.extents.x:F6}, {mb.extents.y:F6}, {mb.extents.z:F6})");

                    // Raw vertex position probe — the ultimate ground truth.
                    // If mesh bounds extents round to zero in F2 display, this
                    // tells us whether real vertex positions are (a) truly
                    // collapsed to origin (verts[0] ≈ verts[1] ≈ origin) or
                    // (b) just tiny (values like 0.0003 that F2 hides).
                    try
                    {
                        var verts = smr.sharedMesh.vertices; // Note: returns a copy — OK for one-shot diagnostic.
                        if (verts != null && verts.Length > 0)
                        {
                            int n = verts.Length;
                            var v0  = verts[0];
                            var vMid = verts[n / 2];
                            var vEnd = verts[n - 1];
                            Plugin.Log.LogInfo($"[BeastBodyPatch]   vert[0]=({v0.x:F6}, {v0.y:F6}, {v0.z:F6}) vert[mid]=({vMid.x:F6}, {vMid.y:F6}, {vMid.z:F6}) vert[end]=({vEnd.x:F6}, {vEnd.y:F6}, {vEnd.z:F6}) (n={n})");

                            // Compute max coordinate magnitude across all verts.
                            float maxAbs = 0f;
                            for (int vi = 0; vi < n; vi++)
                            {
                                float ax = Math.Abs(verts[vi].x);
                                float ay = Math.Abs(verts[vi].y);
                                float az = Math.Abs(verts[vi].z);
                                if (ax > maxAbs) maxAbs = ax;
                                if (ay > maxAbs) maxAbs = ay;
                                if (az > maxAbs) maxAbs = az;
                            }
                            Plugin.Log.LogInfo($"[BeastBodyPatch]   max|coord| across all verts = {maxAbs:F6}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning($"[BeastBodyPatch]   vertex probe failed: {ex.Message}");
                    }

                    var bps = smr.sharedMesh.bindposes;
                    if (bps != null && bps.Length > 0)
                    {
                        var bp0   = bps[0];
                        var bpMid = bps[bps.Length / 2];
                        var bpEnd = bps[bps.Length - 1];
                        Vector3 t0   = new Vector3(bp0.m03,   bp0.m13,   bp0.m23);
                        Vector3 tMid = new Vector3(bpMid.m03, bpMid.m13, bpMid.m23);
                        Vector3 tEnd = new Vector3(bpEnd.m03, bpEnd.m13, bpEnd.m23);
                        // F6 precision + F8 determinant so small-but-valid
                        // values aren't printed as zero.
                        Plugin.Log.LogInfo($"[BeastBodyPatch]   bindpose[0] t=({t0.x:F6}, {t0.y:F6}, {t0.z:F6}) (bone '{(smr.bones != null && smr.bones.Length > 0 ? smr.bones[0]?.name : "?")}') det={bp0.determinant:F8}");
                        Plugin.Log.LogInfo($"[BeastBodyPatch]   bindpose[mid] t=({tMid.x:F6}, {tMid.y:F6}, {tMid.z:F6}) (bone '{(smr.bones != null && bps.Length/2 < smr.bones.Length ? smr.bones[bps.Length/2]?.name : "?")}') det={bpMid.determinant:F8}");
                        Plugin.Log.LogInfo($"[BeastBodyPatch]   bindpose[end] t=({tEnd.x:F6}, {tEnd.y:F6}, {tEnd.z:F6}) (bone '{(smr.bones != null && bps.Length-1 < smr.bones.Length ? smr.bones[bps.Length-1]?.name : "?")}') det={bpEnd.determinant:F8}");

                        // Also log the full bp0 matrix so we can see if
                        // rotation+scale components are sensible or degenerate.
                        Plugin.Log.LogInfo($"[BeastBodyPatch]   bindpose[0] full matrix:\n" +
                                           $"    [{bp0.m00:F4}, {bp0.m01:F4}, {bp0.m02:F4}, {bp0.m03:F6}]\n" +
                                           $"    [{bp0.m10:F4}, {bp0.m11:F4}, {bp0.m12:F4}, {bp0.m13:F6}]\n" +
                                           $"    [{bp0.m20:F4}, {bp0.m21:F4}, {bp0.m22:F4}, {bp0.m23:F6}]\n" +
                                           $"    [{bp0.m30:F4}, {bp0.m31:F4}, {bp0.m32:F4}, {bp0.m33:F4}]");
                    }
                }

                // ── DIAG: log any null bones, which also silently collapse vertices.
                if (smr.bones != null)
                {
                    int nullBones = 0;
                    for (int b = 0; b < smr.bones.Length; b++)
                        if (smr.bones[b] == null) nullBones++;
                    if (nullBones > 0)
                        Plugin.Log.LogWarning($"[BeastBodyPatch]   SMR '{smr.name}' has {nullBones} NULL bones — skinning will collapse for verts weighted to those.");

                    // ── DIAG: log bones[0] full scene path.
                    // If Instantiate properly remapped bones to the instance,
                    // the path starts with /Player(Clone)/furheim_bundle_skeleton/...
                    // If not (Unity bundle quirk), path might start with /lynx/...
                    // (the prefab asset root), causing skinning to use dead transforms.
                    if (smr.bones.Length > 0 && smr.bones[0] != null)
                    {
                        var path = new System.Text.StringBuilder();
                        var t = smr.bones[0];
                        while (t != null) { path.Insert(0, "/" + t.name); t = t.parent; }
                        Plugin.Log.LogInfo($"[BeastBodyPatch]   SMR '{smr.name}' bones[0]='{smr.bones[0].name}' path='{path}'");
                    }
                }
                } // end if (!_verboseSetupLogged) — per-SMR DIAG block
            }

            // ── DIAG: Hips parent chain comparison (game vs bundle).
            // Walks up from each Hips to its top ancestor, logging per-node
            // name + localScale + lossyScale.  Reveals whether bundle is
            // missing an intermediate Armature scale node vs the game.
            // Gated behind _verboseSetupLogged — ~8 lines per setup.
            if (DumpRigDiagnostics && !_verboseSetupLogged && _bonePairs != null)
            {
                for (int i = 0; i < _bonePairs.Length; i++)
                {
                    var p = _bonePairs[i];
                    if (p.Game == null || p.Bundle == null) continue;
                    if (p.Game.name == "Hips")
                    {
                        Plugin.Log.LogInfo($"[BeastBodyPatch] DIAG Hips: game worldPos={p.Game.position} bundle worldPos={p.Bundle.position}");
                        Plugin.Log.LogInfo($"[BeastBodyPatch] DIAG Hips game parent chain:");
                        LogParentChain(p.Game);
                        Plugin.Log.LogInfo($"[BeastBodyPatch] DIAG Hips bundle parent chain:");
                        LogParentChain(p.Bundle);
                        break;
                    }
                }
            }

            // Capture authored tail/ear rest poses for this bundle before its
            // first retargeted frame. Each host owns independent solver state.
            TailPhysics.BindToBundle(_bundleInstance, variant.Prefab.name, variant.Key[variant.Key.Length - 1]);
            rig.Fur = BindFur(variant.Prefab.name, renderer, skin);
            _verboseSetupLogged = true;
            _skeletonReady = true;
            SyncBones();
        }
        catch (Exception ex)
        {
            _currentRig?.ReleaseSkeleton();
            Plugin.Log.LogError($"[BeastBodyPatch] Failed to set up bundle skeleton: {ex}");
        }
    }

    // После анимации переносим повороты в мировых координатах с учётом позы покоя.
    // Локальные координаты и масштаб дочерних костей задаёт сама модель.
    internal static void SyncBones()
    {
        if (_bonePairs == null) return;
        var ears = TailPhysics.Expressions(_bundleInstance);
        ears?.Restore();
        _currentRig?.Turning?.RestorePose();
        var locomotion = _currentRig?.Locomotion;
        locomotion?.RestoreBasePose();

        // 2026-04-19 diagnostic confirmed the bundle's PREFAB REST POSE is
        // the upright T-pose (user saw upright lynx when this loop was
        // skipped).  The previous "supine" bug was caused by gameRestWorld
        // being captured from game's CURRENT ANIMATED pose at setup tick
        // instead of the avatar bind pose.  Fixed by deriving game rest
        // rotations from game SMR bindposes in SetupBundleSkeleton — see
        // `gameBindRotByName` construction there.
        for (int i = 0; i < _bonePairs.Length; i++)
        {
            ref var pair = ref _bonePairs[i];
            if (pair.Game == null || pair.Bundle == null) continue;

            // World-space retargeting: axis-frame-agnostic.
            pair.Bundle.rotation = pair.Game.rotation * pair.GameRestWorldInv * pair.BundleRestWorld;
        }

        // Только таз повторяет смещение относительно позы покоя в системе координат игрока.
        if (_hipsPairIndex >= 0 && _hipsPairIndex < _bonePairs.Length)
        {
            ref var hipsPair = ref _bonePairs[_hipsPairIndex];
            if (hipsPair.Game != null && hipsPair.Bundle != null && _bundleInstance != null)
            {
                // Player(Clone) root — _bundleInstance.parent IS playerRoot
                // (set in SetupBundleSkeleton via Instantiate(prefab, playerRoot)).
                Transform? playerRoot = _bundleInstance.transform.parent;
                if (playerRoot != null && _hipsBindCaptured)
                {
                    Vector3 gameHipsLocalNow = playerRoot.InverseTransformPoint(hipsPair.Game.position);

                    // Вертикальное смещение позволяет модели следовать за анимацией приседания и сидения.
                    float deltaX = gameHipsLocalNow.x - _gameHipsBindPlayerLocal.x;
                    float deltaZ = gameHipsLocalNow.z - _gameHipsBindPlayerLocal.z;
                    float deltaY = _useFullXyzHipsSync
                        ? (gameHipsLocalNow.y - _gameHipsBindPlayerLocal.y)
                        : 0f;

                    Vector3 targetLocal = new Vector3(
                        _bundleHipsBindPlayerLocal.x + deltaX,
                        _bundleHipsBindPlayerLocal.y + deltaY,
                        _bundleHipsBindPlayerLocal.z + deltaZ);

                    // Смещение таза тоже измерено в исходном масштабе модели.
                    hipsPair.Bundle.position = playerRoot.TransformPoint(targetLocal * _currentRig!.Proportions.Scale);
                }
                // else: no Hips bind captured → leave bundle Hips_1 at its
                //       own authored rest.  Walking may orbit; better than
                //       NaN'ing the position.
            }
        }

        // ── DIAG: first-tick post-sync snapshot of key bones ────────────
        // Logs world position + lossyScale for Hips, Spine, Head, Foot.L
        // in BOTH skeletons after one full SyncBones pass.  If lossyScales
        // differ sharply (e.g. game ≈95, bundle ≈1) we've confirmed the
        // hierarchy scale-chain mismatch is the skinning-collapse cause.
        if (DumpRigDiagnostics && !_postSyncLogged)
        {
            _postSyncLogged = true;
            DiagPostSync();
        }

        // ── DIAG: first-tick dump of every enabled renderer under Visual ──
        // Helps hunt stray grey patches: any renderer not in our expected
        // whitelist (7 bundle SMRs + optional hair/helmet/attach_skin) is a
        // suspect.  Material shader + main texture name reveal whether the
        // thing is rendering with beast skin, human skin, or a default mat.
        if (DumpRigDiagnostics && !_visibleRenderersLogged)
        {
            _visibleRenderersLogged = true;
            DiagVisibleRenderers();
        }

        bool animated = false;
        if (locomotion != null && _currentRig?.Host is Player player)
        {
            var equipment = player.m_visEquipment;
            bool preserveUpperBody = equipment.m_currentRightItemHash != 0 || equipment.m_currentLeftItemHash != 0 || player.InAttack();
            var animator = player.m_nview != null && player.m_nview.IsValid() ? player.m_animator : null;
            var ground = player.m_lastGroundBody;
            // Для удалённых игроков доступна скорость аниматора, но не состояние клавиши ходьбы.
            animated = locomotion.Apply(animator, preserveUpperBody, ground != null ? ground.transform : null,
                player != Player.m_localPlayer || player.GetWalk());
            if (animator != null && TurningProvider is { Active: true } provider &&
                _currentRig.HideHumanBodyBundle && _currentRig.SkeletonReady && _currentRig.isActiveAndEnabled &&
                player != ForeignPreviewTarget && !player.IsDead())
            {
                _currentRig.ApplyTurning(provider, animator, ground != null ? ground.transform : null, preserveUpperBody);
            }
            else if (_currentRig.Turning != null) _currentRig.ReleaseTurning();
        }
        if (!animated) TailPhysics.Tick(_bundleInstance);
        if (ears != null && _currentRig?.Host is Player cat)
            ears.Step(cat, Time.time, Time.deltaTime, Time.frameCount);
        _currentRig?.Armor.SyncShapes();
        _currentRig?.Fur?.Sync(covered: false);
        _currentRig?.Armor.StepCapes(Time.deltaTime);
        if (_currentRig is { HideHumanBodyBundle: true, SkeletonReady: true } active &&
            active.Host != null && active.Host.m_visEquipment != null)
            active.Carried.Sync(active, active.Host.m_visEquipment);
    }

    private static readonly string[] OverlayTextures =
    {
        "_ChestTex", "_ChestBumpMap", "_ChestMetal",
        "_LegsTex", "_LegsBumpMap", "_LegsMetal",
        "_ShoulderTex", "_ShoulderBumpMap", "_ShoulderMetal",
        "_UtilityTex", "_UtilityBumpMap", "_UtilityMetal"
    };

    private static readonly string[] OverlayColors =
    {
        "_ChestColor", "_LegsColor", "_ShoulderColor", "_UtilityColor"
    };

    private static void SetLayerTexture(Material material, string name, Texture? value)
    {
        if (material.HasProperty(name) && material.GetTexture(name) != value)
            material.SetTexture(name, value);
    }

    private static void ClearOverlays(Material material)
    {
        // Для карт нормалей нужен нейтральный вектор из шейдера, а не чёрный пиксель.
        foreach (string name in OverlayTextures)
            SetLayerTexture(material, name, name.EndsWith("Tex", StringComparison.Ordinal) ? _transparentPixel : null);
        foreach (string name in OverlayColors)
            if (material.HasProperty(name) && material.GetColor(name) != Color.clear)
                material.SetColor(name, Color.clear);
    }

    internal static Material CreateBodyMaterial(Material template, Texture2D? skin)
    {
        // Не изменяем материал префаба. Игрок и окна предпросмотра могут иметь разный окрас.
        var material = new Material(template);
        if (skin != null)
        {
            material.name = skin.name + " (VFP)";
            BindSkin(material, skin);
        }
        if (material.HasProperty(_skinColorPropId)) material.SetColor(_skinColorPropId, Color.white);
        if (material.HasProperty("_Color")) material.SetColor("_Color", Color.white);
        if (material.HasProperty("_SkinBumpMap")) material.SetTexture("_SkinBumpMap", null);
        if (material.HasProperty("_BumpMap")) material.SetTexture("_BumpMap", null);
        if (material.HasProperty("_MetallicGlossMap")) material.SetTexture("_MetallicGlossMap", null);
        if (material.HasProperty("_SpecGlossMap")) material.SetTexture("_SpecGlossMap", null);
        material.DisableKeyword("_NORMALMAP");
        material.DisableKeyword("_METALLICGLOSSMAP");
        material.DisableKeyword("_SPECGLOSSMAP");
        ClearOverlays(material);
        return material;
    }

    /// <summary>
    /// Pushes <c>_SkinColor = (1,1,1,1)</c> onto every bundle SMR via a
    /// MaterialPropertyBlock so the species fur atlas in <c>_MainTex</c> is
    /// rendered as-authored, independent of the player's chosen skin tint.
    ///
    /// <para>
    /// Background: Custom/Player multiplies <c>_MainTex × _SkinColor</c>.
    /// For the human body that produces the customised skin colour; for
    /// our beast bundle the multiplication darkens / desaturates the fur
    /// (a dark-skinned Viking ⇒ near-black snow leopard).  We can't simply
    /// reset the material's <c>_SkinColor</c> because:
    /// <list type="number">
    ///   <item><see cref="SwapBundleShaders"/> already <c>CopyPropertiesFromMaterial</c>
    ///   from the human body (which inherits the dark <c>_SkinColor</c>);</item>
    ///   <item>VisEquipment iterates Custom/Player materials in the scene
    ///   tree and pushes <c>_SkinColor</c> onto them on every refresh —
    ///   the same leak pattern as <c>_ChestTex</c>/<c>_LegsTex</c>
    ///   (see <see cref="_bundleCleanMat"/>'s history).</item>
    /// </list>
    /// MaterialPropertyBlock overrides win over the shared material's value
    /// for the specific renderer, every frame, until explicitly cleared.
    /// </para>
    /// </summary>
    private static void EnforceNeutralSkinTint()
    {
        if (_bundleInstance == null) return;
        if (_bundleSkinColorMpb == null) _bundleSkinColorMpb = new MaterialPropertyBlock();

        int applied = 0;
        foreach (var smr in _bundleInstance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null) continue;
            // Preserve any existing per-renderer overrides (e.g. armor
            // overlay slots Route B1 may have pushed onto this SMR).
            smr.GetPropertyBlock(_bundleSkinColorMpb);
            _bundleSkinColorMpb.SetColor(_skinColorPropId, Color.white);
            smr.SetPropertyBlock(_bundleSkinColorMpb);
            applied++;
        }
        Plugin.Log.LogInfo($"[BeastBodyPatch] EnforceNeutralSkinTint pushed _SkinColor=white via MPB on {applied} bundle SMR(s).");
    }

    /// <summary>
    /// Recursively logs a transform tree with per-node localPosition,
    /// localRotation, and localScale.  Used in setup diagnostics to spot
    /// intermediate Armature nodes and compensating scale factors.
    /// </summary>
    private static void DumpTransformTree(Transform t, int depth, int maxDepth)
    {
        if (t == null) return;
        string indent = new string(' ', depth * 2);
        Plugin.Log.LogInfo($"[BeastBodyPatch]   {indent}{t.name}  lp={t.localPosition}  lr={t.localRotation.eulerAngles}  ls={t.localScale}  lossyS={t.lossyScale}");
        if (depth >= maxDepth) return;
        for (int i = 0; i < t.childCount; i++)
            DumpTransformTree(t.GetChild(i), depth + 1, maxDepth);
    }

    /// <summary>
    /// Per-vertex seam diagnostic: bakes every bundle SMR at its current rest
    /// pose, world-transforms the baked verts, spatial-hashes them, and for
    /// every pair of verts that end up within 0.5mm of each other across
    /// DIFFERENT SMRs reports whether their dominant bone assignment matches.
    ///
    /// Why this matters (male lynx seam gaps hunt 2026-04-19):
    ///   SEAM-BIND already proved that bindposes for shared bones are
    ///   identical across male's 7 SMRs — so at rest, skinning keeps seam
    ///   verts glued together even without any special care.  But once
    ///   animation kicks in, each seam vert moves according to ITS OWN
    ///   weight-×-bone product.  If the "same" seam vertex is painted to
    ///   Neck in the Chest SMR but to Head in the Lynx SMR (say), animation
    ///   tears them apart by the inter-bone rotation — visible as a
    ///   little gap that opens and closes with motion.  This diagnostic
    ///   finds those cases.
    ///
    /// Interpretation of output:
    ///   - "dominant-bone mismatch" count &gt; 0  →  hypothesis A (weight
    ///     authoring drift at seams).  Fix: re-weight the seam strip in
    ///     Blender so both SMRs agree on which bone owns each seam vert.
    ///   - colocatedPairs == 0                →  seam verts don't even
    ///     share positions at rest.  Hypothesis B: topology/export drift.
    ///     Fix: in Blender, snap-merge seam verts across SMRs before export,
    ///     OR rebuild UV islands so seam runs on identical coords.
    ///
    /// Runs once per SetupBundleSkeleton call (gated by _verboseSetupLogged),
    /// so the O(N·27·K) spatial-hash cost only pays on the first setup per
    /// variant.
    /// </summary>
    /// <summary>
    /// One-line F6 serializer for a 4x4 — four rows "|  m00, m01, m02, m03 |".
    /// </summary>
    private static string Mat4ToLog(Matrix4x4 m)
    {
        return string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            "\n      | {0,10:F6} {1,10:F6} {2,10:F6} {3,10:F6} |" +
            "\n      | {4,10:F6} {5,10:F6} {6,10:F6} {7,10:F6} |" +
            "\n      | {8,10:F6} {9,10:F6} {10,10:F6} {11,10:F6} |" +
            "\n      | {12,10:F6} {13,10:F6} {14,10:F6} {15,10:F6} |",
            m.m00, m.m01, m.m02, m.m03,
            m.m10, m.m11, m.m12, m.m13,
            m.m20, m.m21, m.m22, m.m23,
            m.m30, m.m31, m.m32, m.m33);
    }

    /// <summary>
    /// Dumps raw bindpose + derived world-bind matrices for a fixed list of
    /// leg-chain bones from a Visual root's SMRs.  Used to isolate whether
    /// a bundle's bindposes are authored at the correct digitigrade rest,
    /// independently of any runtime Animator or Transform contamination.
    ///
    /// Per bone we dump:
    ///   - SMR.localToWorldMatrix                       (mesh node frame)
    ///   - bindpose[i]                                  (authored, on mesh)
    ///   - SMR.lwm * bindpose[i].inverse = bone lwm-at-bind
    ///   - decomposed world position + euler            (quick visual check)
    ///   - Transform: localPos/localRot(euler)/localScale + world pos/rot
    ///
    /// Precision: F6 on all values.  F2/F3 hides small bindpose entries at
    /// the bundle's 0.01 effective scale — don't regress.
    /// </summary>
    private static void DumpLegChainBindposes(
        string sideLabel,
        Transform visualRoot,
        System.Text.RegularExpressions.Regex suffix,
        string[] targetBones)
    {
        if (visualRoot == null) { Plugin.Log.LogWarning($"[BeastBodyPatch] LEGDUMP {sideLabel}: visualRoot null"); return; }

        var smrs = visualRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        Plugin.Log.LogInfo($"[BeastBodyPatch] ─── LEG-CHAIN BINDPOSE DUMP [{sideLabel}] ── rootFrame='{visualRoot.name}' smrs={smrs.Length} ───");

        foreach (var target in targetBones)
        {
            bool foundAny = false;
            foreach (var smr in smrs)
            {
                if (smr == null || smr.sharedMesh == null || smr.bones == null) continue;
                var bps = smr.sharedMesh.bindposes;
                if (bps == null || bps.Length != smr.bones.Length) continue;

                for (int i = 0; i < smr.bones.Length; i++)
                {
                    var bone = smr.bones[i];
                    if (bone == null) continue;
                    string clean = suffix.Replace(bone.name, "");
                    if (clean != target) continue;

                    Matrix4x4 smrLwm = smr.localToWorldMatrix;
                    Matrix4x4 bp     = bps[i];
                    Matrix4x4 bpInv  = bp.inverse;
                    Matrix4x4 boneLwmAtBind = smrLwm * bpInv;

                    Vector3 bindWorldPos    = boneLwmAtBind.GetColumn(3);
                    Vector3 bindWorldEuler  = boneLwmAtBind.rotation.eulerAngles;
                    Vector3 smrLocalToWorldOrigin = smrLwm.GetColumn(3);

                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch] [{sideLabel}] bone='{target}' via SMR='{smr.name}' (boneName='{bone.name}')");
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   SMR.localToWorldMatrix:{Mat4ToLog(smrLwm)}");
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   bindpose[{i}]:{Mat4ToLog(bp)}");
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   bone lwm@bind = SMR.lwm * bindpose.inverse:{Mat4ToLog(boneLwmAtBind)}");
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   bindpose-derived worldPos=({bindWorldPos.x:F6}, {bindWorldPos.y:F6}, {bindWorldPos.z:F6}) " +
                        $"worldEuler=({bindWorldEuler.x:F3}, {bindWorldEuler.y:F3}, {bindWorldEuler.z:F3})");
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   Transform@setup: localPos=({bone.localPosition.x:F6}, {bone.localPosition.y:F6}, {bone.localPosition.z:F6}) " +
                        $"localEuler=({bone.localRotation.eulerAngles.x:F3}, {bone.localRotation.eulerAngles.y:F3}, {bone.localRotation.eulerAngles.z:F3}) " +
                        $"localScale=({bone.localScale.x:F6}, {bone.localScale.y:F6}, {bone.localScale.z:F6})");
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   Transform@setup world: worldPos=({bone.position.x:F6}, {bone.position.y:F6}, {bone.position.z:F6}) " +
                        $"worldEuler=({bone.rotation.eulerAngles.x:F3}, {bone.rotation.eulerAngles.y:F3}, {bone.rotation.eulerAngles.z:F3}) " +
                        $"lossyScale=({bone.lossyScale.x:F6}, {bone.lossyScale.y:F6}, {bone.lossyScale.z:F6})");
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   SMR frame origin worldPos=({smrLocalToWorldOrigin.x:F6}, {smrLocalToWorldOrigin.y:F6}, {smrLocalToWorldOrigin.z:F6}) " +
                        $"SMR.transform.lossyScale=({smr.transform.lossyScale.x:F6}, {smr.transform.lossyScale.y:F6}, {smr.transform.lossyScale.z:F6})");

                    // Delta of (bindpose-derived world) vs (Transform-derived world)
                    // — if these disagree for a given bone, the Animator (or
                    // some other runtime writer) has overwritten the Transform
                    // between Instantiate and this log.
                    float posDelta = Vector3.Distance(bindWorldPos, bone.position);
                    float rotDelta = Quaternion.Angle(boneLwmAtBind.rotation, bone.rotation);
                    string tag = (posDelta > 0.001f || rotDelta > 0.1f) ? "DIVERGED" : "matches";
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   bindpose-vs-Transform: posΔ={posDelta:F6} rotΔ={rotDelta:F3}° [{tag}]");

                    foundAny = true;
                    break;   // one SMR per bone is enough
                }
                if (foundAny) break;
            }
            if (!foundAny)
                Plugin.Log.LogInfo($"[BeastBodyPatch] [{sideLabel}] bone='{target}' NOT FOUND in any SMR.bones[]");
        }
        Plugin.Log.LogInfo($"[BeastBodyPatch] ─── END LEG-CHAIN DUMP [{sideLabel}] ───");
    }

    private static void DiagnoseSeamVerts(
        SkinnedMeshRenderer[] bundleSmrs,
        System.Text.RegularExpressions.Regex suffix)
    {
        if (bundleSmrs == null || bundleSmrs.Length < 2) return;
        int smrN = bundleSmrs.Length;

        // Per-SMR: baked world-space verts, raw boneWeights, clean bone names.
        var worldVerts = new Vector3[smrN][];
        var weights    = new BoneWeight[smrN][];
        var bNames     = new string[smrN][];
        var smrNames   = new string[smrN];
        int totalVerts = 0;

        for (int s = 0; s < smrN; s++)
        {
            var smr = bundleSmrs[s];
            smrNames[s] = smr != null ? smr.name : "<null>";
            if (smr == null || smr.sharedMesh == null || smr.bones == null)
            {
                worldVerts[s] = new Vector3[0];
                weights[s]    = new BoneWeight[0];
                bNames[s]     = new string[0];
                continue;
            }

            var baked = new Mesh();
            Vector3[] localVerts;
            try
            {
                smr.BakeMesh(baked);
                localVerts = baked.vertices;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[BeastBodyPatch] SEAM-VERT BakeMesh failed on SMR '{smr.name}': {ex.Message}");
                worldVerts[s] = new Vector3[0];
                weights[s]    = new BoneWeight[0];
                bNames[s]     = new string[0];
                UnityEngine.Object.Destroy(baked);
                continue;
            }
            // Release the temp Mesh asset — it's not GC'd automatically.
            UnityEngine.Object.Destroy(baked);

            var t = smr.transform;
            var wv = new Vector3[localVerts.Length];
            // BakeMesh outputs in SMR-local space (bone transforms applied, SMR
            // transform NOT).  TransformPoint pulls the baked verts into world.
            for (int v = 0; v < localVerts.Length; v++)
                wv[v] = t.TransformPoint(localVerts[v]);

            worldVerts[s] = wv;
            weights[s]    = smr.sharedMesh.boneWeights;
            var bones = smr.bones;
            var names = new string[bones.Length];
            for (int b = 0; b < bones.Length; b++)
                names[b] = bones[b] != null ? suffix.Replace(bones[b].name, "") : "<null>";
            bNames[s]  = names;
            totalVerts += wv.Length;
        }

        // Spatial hash: 1mm cells.  Check 3×3×3 neighbourhood per query so
        // any pair within 0.5mm is guaranteed to meet regardless of which
        // cell boundary they straddle.
        const float cellSize = 0.001f;
        const float maxDist  = 0.0005f;       // "co-located" threshold
        const float maxDistSq = maxDist * maxDist;
        var grid = new Dictionary<(int, int, int), List<(int smr, int vert)>>();
        for (int s = 0; s < smrN; s++)
        {
            var wv = worldVerts[s];
            for (int v = 0; v < wv.Length; v++)
            {
                var p = wv[v];
                int xi = Mathf.FloorToInt(p.x / cellSize);
                int yi = Mathf.FloorToInt(p.y / cellSize);
                int zi = Mathf.FloorToInt(p.z / cellSize);
                var key = (xi, yi, zi);
                if (!grid.TryGetValue(key, out var list))
                    grid[key] = list = new List<(int, int)>();
                list.Add((s, v));
            }
        }

        // Walk every vert once, collect cross-SMR colocated pairs.  Dedupe
        // via (sa < sb) OR (sa == sb && va < vb) ordering — but we skip
        // same-SMR entirely, so just `sa < sb`.
        //
        // Mismatch classification (2026-04-19 — weight x-ray extension):
        //   For every dominant-bone mismatch we now compute cross-weights —
        //   the weight that side A assigns to side B's dominant bone, and
        //   vice versa.  The cross-weights tell us WHY the dominants
        //   disagree:
        //
        //     NEAR-TIE: max(crossA, crossB) > 0.15
        //       At least one side has the other's dominant bone as a
        //       significant secondary influence.  Skinning behaviour
        //       between the two verts is nearly identical; the "mismatch"
        //       is just a ranking flip caused by authoring near-equality
        //       (e.g. Spine2=0.52/Neck=0.48 on A vs Neck=0.51/Spine2=0.49
        //       on B).  Visible gap from this is tiny — a fraction of the
        //       inter-bone rotation at most.
        //
        //     GENUINE: max(crossA, crossB) <= 0.15
        //       Each side firmly picks its own bone and barely acknowledges
        //       the other (e.g. A has Spine2=0.95/Neck=0.05, B has
        //       Neck=0.98/Spine2=0.00 — no significant cross-reference).
        //       Skinning will diverge proportional to the full inter-bone
        //       rotation — this is the kind of mismatch that produces
        //       visible seam gaps under animation.
        //
        //   Raw 4-slot weight dumps are emitted for up to 3 samples per
        //   bone-pair key so the log shows a representative spread without
        //   drowning in Neck-vs-Spine2 duplicates.
        int colocatedPairs    = 0;
        int dominantMismatch  = 0;
        int nearTieMismatches = 0;
        int genuineMismatches = 0;
        var mismatchByPair    = new Dictionary<string, int>();
        var samples           = new List<string>();
        var samplesPerPair    = new Dictionary<string, int>();
        const int maxSamplesPerPair = 3;

        for (int sa = 0; sa < smrN; sa++)
        {
            var wvA = worldVerts[sa];
            var wA  = weights[sa];
            var nA  = bNames[sa];
            for (int va = 0; va < wvA.Length; va++)
            {
                var p = wvA[va];
                int xi0 = Mathf.FloorToInt(p.x / cellSize);
                int yi0 = Mathf.FloorToInt(p.y / cellSize);
                int zi0 = Mathf.FloorToInt(p.z / cellSize);
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!grid.TryGetValue((xi0 + dx, yi0 + dy, zi0 + dz), out var list))
                        continue;
                    for (int k = 0; k < list.Count; k++)
                    {
                        var (sb, vb) = list[k];
                        if (sb <= sa) continue;   // skip same-SMR + dedupe

                        Vector3 q = worldVerts[sb][vb];
                        float dxp = q.x - p.x, dyp = q.y - p.y, dzp = q.z - p.z;
                        float dsq = dxp * dxp + dyp * dyp + dzp * dzp;
                        if (dsq > maxDistSq) continue;

                        colocatedPairs++;

                        BoneWeight wvA_w = wA[va];
                        BoneWeight wvB_w = weights[sb][vb];
                        string[]   nB    = bNames[sb];

                        string domA = DominantBoneName(wvA_w, nA);
                        string domB = DominantBoneName(wvB_w, nB);

                        if (domA != domB)
                        {
                            dominantMismatch++;
                            string pairKey = string.CompareOrdinal(domA, domB) < 0
                                ? $"{domA} vs {domB}"
                                : $"{domB} vs {domA}";
                            mismatchByPair.TryGetValue(pairKey, out int nc);
                            mismatchByPair[pairKey] = nc + 1;

                            // Cross-weights: weight that each side assigns
                            // to the OTHER side's dominant bone.
                            float crossA = WeightOfBone(wvA_w, nA, domB);
                            float crossB = WeightOfBone(wvB_w, nB, domA);
                            bool  nearTie = Mathf.Max(crossA, crossB) > 0.15f;
                            if (nearTie) nearTieMismatches++;
                            else         genuineMismatches++;

                            samplesPerPair.TryGetValue(pairKey, out int pn);
                            if (pn < maxSamplesPerPair)
                            {
                                samplesPerPair[pairKey] = pn + 1;
                                float dMm = Mathf.Sqrt(dsq) * 1000f;
                                string tag   = nearTie ? "NEAR-TIE" : "GENUINE ";
                                string dumpA = FormatWeights(wvA_w, nA);
                                string dumpB = FormatWeights(wvB_w, nB);
                                samples.Add(
                                    $"[{tag}] {pairKey}  '{smrNames[sa]}'[v{va}] {{{dumpA}}} ↔ " +
                                    $"'{smrNames[sb]}'[v{vb}] {{{dumpB}}}  " +
                                    $"cross(A→{domB})={crossA:F3} cross(B→{domA})={crossB:F3}  " +
                                    $"world=({p.x:F3},{p.y:F3},{p.z:F3}) dist={dMm:F2}mm");
                            }
                        }
                    }
                }
            }
        }

        Plugin.Log.LogInfo(
            $"[BeastBodyPatch] SEAM-VERT summary: {smrN} SMRs, {totalVerts} verts total, " +
            $"{colocatedPairs} cross-SMR co-located pairs (<0.5mm), {dominantMismatch} with dominant-bone mismatch.");

        if (dominantMismatch > 0)
        {
            Plugin.Log.LogInfo(
                $"[BeastBodyPatch]   mismatch split: {nearTieMismatches} near-tie (one side has " +
                $"crossWeight>0.15 — superficial rank flip), {genuineMismatches} genuine " +
                $"(both crossWeights ≤0.15 — real skinning divergence).");
            // Sort bone-pair histogram descending by count (manual — no Linq).
            var pairs = new List<KeyValuePair<string, int>>(mismatchByPair);
            pairs.Sort((a, b) => b.Value.CompareTo(a.Value));
            foreach (var kv in pairs)
                Plugin.Log.LogInfo($"[BeastBodyPatch]   bone-pair {{{kv.Key}}}: {kv.Value} mismatch(es)");
            foreach (var line in samples)
                Plugin.Log.LogInfo($"[BeastBodyPatch]   sample: {line}");
        }
        else if (colocatedPairs == 0)
        {
            Plugin.Log.LogInfo(
                "[BeastBodyPatch] SEAM-VERT: zero co-located verts across SMR pairs — seams don't " +
                "share position at rest (hypothesis B: topology gap).  Seam strip verts may " +
                "live only in one SMR while the neighbour SMR ends in free-edge boundary verts " +
                "elsewhere.");
        }
    }

    /// <summary>
    /// Returns the weight that a specific bone (by clean name) has on a
    /// vertex.  Walks all 4 BoneWeight slots and returns 0 if the target
    /// bone is not referenced — used for cross-weight classification in
    /// <see cref="DiagnoseSeamVerts"/>.
    /// </summary>
    private static float WeightOfBone(BoneWeight w, string[] boneNames, string targetBone)
    {
        if (w.boneIndex0 >= 0 && w.boneIndex0 < boneNames.Length && boneNames[w.boneIndex0] == targetBone) return w.weight0;
        if (w.boneIndex1 >= 0 && w.boneIndex1 < boneNames.Length && boneNames[w.boneIndex1] == targetBone) return w.weight1;
        if (w.boneIndex2 >= 0 && w.boneIndex2 < boneNames.Length && boneNames[w.boneIndex2] == targetBone) return w.weight2;
        if (w.boneIndex3 >= 0 && w.boneIndex3 < boneNames.Length && boneNames[w.boneIndex3] == targetBone) return w.weight3;
        return 0f;
    }

    /// <summary>
    /// Formats all 4 non-zero BoneWeight slots as a space-separated string:
    /// "Spine2=0.512 Neck=0.488".  Zero-weight slots are omitted.  Used to
    /// emit readable per-vertex weight dumps in SEAM-VERT samples.
    /// </summary>
    private static string FormatWeights(BoneWeight w, string[] boneNames)
    {
        var sb = new System.Text.StringBuilder(48);
        AppendWeightSlot(sb, w.boneIndex0, w.weight0, boneNames);
        AppendWeightSlot(sb, w.boneIndex1, w.weight1, boneNames);
        AppendWeightSlot(sb, w.boneIndex2, w.weight2, boneNames);
        AppendWeightSlot(sb, w.boneIndex3, w.weight3, boneNames);
        return sb.Length == 0 ? "<empty>" : sb.ToString();
    }

    private static void AppendWeightSlot(
        System.Text.StringBuilder sb, int idx, float weight, string[] boneNames)
    {
        if (weight <= 0.0001f) return;
        if (sb.Length > 0) sb.Append(' ');
        string name = (idx >= 0 && idx < boneNames.Length)
            ? (boneNames[idx] ?? "<null>")
            : $"<idx{idx}>";
        sb.Append(name).Append('=').Append(weight.ToString("F3"));
    }

    /// <summary>
    /// Picks the bone that owns the most weight on a vertex and returns its
    /// clean (suffix-stripped) name.  Ties break deterministically toward
    /// the earlier slot.
    /// </summary>
    private static string DominantBoneName(BoneWeight w, string[] boneNames)
    {
        int best = w.boneIndex0;
        float bw = w.weight0;
        if (w.weight1 > bw) { bw = w.weight1; best = w.boneIndex1; }
        if (w.weight2 > bw) { bw = w.weight2; best = w.boneIndex2; }
        if (w.weight3 > bw) { bw = w.weight3; best = w.boneIndex3; }
        if (best < 0 || best >= boneNames.Length) return $"<idx {best}>";
        return boneNames[best] ?? "<null>";
    }

    /// <summary>
    /// Walks up from a bone through every ancestor, logging each transform's
    /// name + localScale + lossyScale.  Used to compare game vs bundle Hips
    /// parent chains.
    /// </summary>
    private static void LogParentChain(Transform bone)
    {
        var t = bone;
        int depth = 0;
        while (t != null)
        {
            Plugin.Log.LogInfo($"[BeastBodyPatch]   [{depth}] '{t.name}' localScale={t.localScale} lossyScale={t.lossyScale} localRot={t.localRotation.eulerAngles}");
            t = t.parent;
            depth++;
            if (depth > 20) break; // safety
        }
    }

    /// <summary>
    /// One-shot post-sync diagnostic: logs worldPosition + lossyScale for
    /// Hips, Spine, Head, Foot.L in both the game and bundle skeletons.
    /// A large lossyScale disparity confirms the scale-chain bug that
    /// collapses bundle SMR vertex bounds to near-zero.
    /// </summary>
    private static void DiagPostSync()
    {
        if (_bonePairs == null) return;
        string[] keyBones = {
            "Hips", "Spine", "Spine1", "Spine2", "Neck", "Head",
            "LeftUpLeg", "LeftLeg", "LeftFoot", "LeftToeBase",
            "LeftShoulder", "LeftArm", "LeftForeArm", "LeftHand",
            "Foot.L", "Foot_L",
        };
        foreach (var keyName in keyBones)
        {
            for (int i = 0; i < _bonePairs.Length; i++)
            {
                var p = _bonePairs[i];
                if (p.Game == null || p.Bundle == null) continue;
                if (p.Game.name == keyName)
                {
                    Vector3 gRotL = p.Game.localRotation.eulerAngles;
                    Vector3 bRotL = p.Bundle.localRotation.eulerAngles;
                    Vector3 gRotW = p.Game.rotation.eulerAngles;
                    Vector3 bRotW = p.Bundle.rotation.eulerAngles;
                    Plugin.Log.LogInfo($"[BeastBodyPatch] POSTSYNC {keyName}:");
                    Plugin.Log.LogInfo($"[BeastBodyPatch]   game  : worldPos={p.Game.position} lossyScale={p.Game.lossyScale} localRot=({gRotL.x:F1}, {gRotL.y:F1}, {gRotL.z:F1}) worldRot=({gRotW.x:F1}, {gRotW.y:F1}, {gRotW.z:F1})");
                    Plugin.Log.LogInfo($"[BeastBodyPatch]   bundle: worldPos={p.Bundle.position} lossyScale={p.Bundle.lossyScale} localRot=({bRotL.x:F1}, {bRotL.y:F1}, {bRotL.z:F1}) worldRot=({bRotW.x:F1}, {bRotW.y:F1}, {bRotW.z:F1})");
                    Plugin.Log.LogInfo($"[BeastBodyPatch]   deltaPos={p.Game.position - p.Bundle.position}");
                    break;
                }
            }
        }

        // Also log bundle SMR bounds after the first sync — if vertices are
        // now at correct world positions, bounds should have non-zero extents.
        if (_bundleInstance != null)
        {
            foreach (var smr in _bundleInstance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Plugin.Log.LogInfo($"[BeastBodyPatch] POSTSYNC SMR '{smr.name}' bounds={smr.bounds} localBounds={smr.localBounds}");
            }
        }
    }

    /// <summary>
    /// Walks the entire Player(Clone)/Visual subtree and logs every renderer
    /// (both SkinnedMeshRenderer and MeshRenderer).  For each one:
    ///   - path relative to Visual
    ///   - enabled + activeInHierarchy + forceRenderingOff
    ///   - world-space bounds center and extents
    ///   - mesh name + vertex count (for SMRs)
    ///   - every material's shader name + main texture name
    ///
    /// Runs once per bundle setup.  Purpose: diagnose unexpected rendering
    /// (grey patches, stray meshes) by revealing exactly what's on screen
    /// under the player — anything outside the expected whitelist (7 bundle
    /// SMRs, optional hair/beard/helmet, optional attach_skin armor pieces)
    /// is a suspect.
    ///
    /// Material inspection uses <c>sharedMaterials</c> (not <c>materials</c>)
    /// so we don't leak per-instance clones into the scene just to log.
    /// </summary>
    private static void DiagVisibleRenderers()
    {
        try
        {
            var vis = Player.m_localPlayer?.m_visEquipment;
            if (vis == null || vis.m_bodyModel == null)
            {
                Plugin.Log.LogInfo("[BeastBodyPatch] DIAG-RENDERERS: no local player VisEquipment yet — skipping.");
                return;
            }

            Transform visualRoot = vis.m_bodyModel.transform.parent;
            if (visualRoot == null)
            {
                Plugin.Log.LogInfo("[BeastBodyPatch] DIAG-RENDERERS: no Visual root — skipping.");
                return;
            }

            Plugin.Log.LogInfo($"[BeastBodyPatch] ═══ DIAG-RENDERERS: walking '{visualRoot.name}' subtree ═══");

            // Collect SMRs.
            var smrs = visualRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            Plugin.Log.LogInfo($"[BeastBodyPatch] DIAG-RENDERERS: {smrs.Length} SkinnedMeshRenderer(s) under '{visualRoot.name}':");
            for (int i = 0; i < smrs.Length; i++)
            {
                var smr = smrs[i];
                if (smr == null) continue;

                string path      = GetRelativePath(visualRoot, smr.transform);
                bool   active    = smr.gameObject.activeInHierarchy;
                bool   enabledFl = smr.enabled;
                bool   forced    = smr.forceRenderingOff;
                bool   renders   = active && enabledFl && !forced;

                string meshInfo  = smr.sharedMesh != null
                    ? $"mesh='{smr.sharedMesh.name}' verts={smr.sharedMesh.vertexCount}"
                    : "mesh=null";

                var b = smr.bounds;
                string boundsInfo = $"bounds=C({b.center.x:F2}, {b.center.y:F2}, {b.center.z:F2}) E({b.extents.x:F3}, {b.extents.y:F3}, {b.extents.z:F3})";

                Plugin.Log.LogInfo(
                    $"[BeastBodyPatch]   SMR[{i}] {(renders ? "VISIBLE" : "hidden ")} " +
                    $"active={active} enabled={enabledFl} forceOff={forced} | " +
                    $"{path} | {meshInfo} | {boundsInfo}");

                // Materials: shader + main texture.
                var mats = smr.sharedMaterials;
                if (mats == null || mats.Length == 0)
                {
                    Plugin.Log.LogInfo("[BeastBodyPatch]     mats: (none)");
                }
                else
                {
                    for (int m = 0; m < mats.Length; m++)
                    {
                        var mat = mats[m];
                        if (mat == null)
                        {
                            Plugin.Log.LogInfo($"[BeastBodyPatch]     mat[{m}] = NULL");
                            continue;
                        }
                        string shader = mat.shader != null ? mat.shader.name : "<no shader>";
                        string mainTex = "-";
                        try
                        {
                            if (mat.HasProperty("_MainTex") && mat.mainTexture != null)
                                mainTex = mat.mainTexture.name;
                            else if (mat.HasProperty("_BaseMap"))
                            {
                                var t = mat.GetTexture("_BaseMap");
                                if (t != null) mainTex = t.name;
                            }
                        }
                        catch { }
                        Plugin.Log.LogInfo($"[BeastBodyPatch]     mat[{m}] name='{mat.name}' shader='{shader}' mainTex='{mainTex}'");

                        // Custom/Player shader has overlay texture slots that sample
                        // with a different UV channel than beast meshes — known cause
                        // of stray grey patches.  Log every overlay slot for inspection.
                        DumpOverlaySlots(mat);
                    }
                }
            }

            // Collect plain MeshRenderers too (helmets, back-attach props, etc.).
            var mrs = visualRoot.GetComponentsInChildren<MeshRenderer>(true);
            Plugin.Log.LogInfo($"[BeastBodyPatch] DIAG-RENDERERS: {mrs.Length} MeshRenderer(s) under '{visualRoot.name}':");
            for (int i = 0; i < mrs.Length; i++)
            {
                var mr = mrs[i];
                if (mr == null) continue;

                string path      = GetRelativePath(visualRoot, mr.transform);
                bool   active    = mr.gameObject.activeInHierarchy;
                bool   enabledFl = mr.enabled;
                bool   forced    = mr.forceRenderingOff;
                bool   renders   = active && enabledFl && !forced;

                var mf = mr.GetComponent<MeshFilter>();
                string meshInfo = (mf != null && mf.sharedMesh != null)
                    ? $"mesh='{mf.sharedMesh.name}' verts={mf.sharedMesh.vertexCount}"
                    : "mesh=<none>";

                var b = mr.bounds;
                string boundsInfo = $"bounds=C({b.center.x:F2}, {b.center.y:F2}, {b.center.z:F2}) E({b.extents.x:F3}, {b.extents.y:F3}, {b.extents.z:F3})";

                Plugin.Log.LogInfo(
                    $"[BeastBodyPatch]   MR[{i}]  {(renders ? "VISIBLE" : "hidden ")} " +
                    $"active={active} enabled={enabledFl} forceOff={forced} | " +
                    $"{path} | {meshInfo} | {boundsInfo}");

                var mats = mr.sharedMaterials;
                if (mats != null)
                {
                    for (int m = 0; m < mats.Length; m++)
                    {
                        var mat = mats[m];
                        if (mat == null) { Plugin.Log.LogInfo($"[BeastBodyPatch]     mat[{m}] = NULL"); continue; }
                        string shader = mat.shader != null ? mat.shader.name : "<no shader>";
                        string mainTex = "-";
                        try
                        {
                            if (mat.HasProperty("_MainTex") && mat.mainTexture != null)
                                mainTex = mat.mainTexture.name;
                            else if (mat.HasProperty("_BaseMap"))
                            {
                                var t = mat.GetTexture("_BaseMap");
                                if (t != null) mainTex = t.name;
                            }
                        }
                        catch { }
                        Plugin.Log.LogInfo($"[BeastBodyPatch]     mat[{m}] name='{mat.name}' shader='{shader}' mainTex='{mainTex}'");
                        DumpOverlaySlots(mat);
                    }
                }
            }

            // Bundle SMRs live under Player(Clone)/furheim_bundle_skeleton, NOT under
            // Visual — the previous walk misses them.  Dump them here so we can see
            // which textures (overlay slots, _MainTex) the bundle materials carry.
            if (_bundleInstance != null)
            {
                Plugin.Log.LogInfo($"[BeastBodyPatch] ─── DIAG-RENDERERS: walking bundle '{_bundleInstance.name}' subtree ───");
                var bundleSmrs = _bundleInstance.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                Plugin.Log.LogInfo($"[BeastBodyPatch] DIAG-RENDERERS: {bundleSmrs.Length} SMR(s) under bundle:");
                for (int i = 0; i < bundleSmrs.Length; i++)
                {
                    var smr = bundleSmrs[i];
                    if (smr == null) continue;
                    bool active   = smr.gameObject.activeInHierarchy;
                    bool enabledF = smr.enabled;
                    bool forced   = smr.forceRenderingOff;
                    bool renders  = active && enabledF && !forced;
                    string meshInfo = smr.sharedMesh != null
                        ? $"mesh='{smr.sharedMesh.name}' verts={smr.sharedMesh.vertexCount} subMeshes={smr.sharedMesh.subMeshCount}"
                        : "mesh=null";
                    var b = smr.bounds;
                    Plugin.Log.LogInfo(
                        $"[BeastBodyPatch]   BUNDLE-SMR[{i}] {(renders ? "VISIBLE" : "hidden ")} " +
                        $"active={active} enabled={enabledF} forceOff={forced} | name='{smr.name}' | {meshInfo} | " +
                        $"bounds=C({b.center.x:F2},{b.center.y:F2},{b.center.z:F2}) E({b.extents.x:F3},{b.extents.y:F3},{b.extents.z:F3})");

                    var mats = smr.sharedMaterials;
                    if (mats != null)
                    {
                        for (int m = 0; m < mats.Length; m++)
                        {
                            var mat = mats[m];
                            if (mat == null) { Plugin.Log.LogInfo($"[BeastBodyPatch]     mat[{m}] = NULL"); continue; }
                            string shader = mat.shader != null ? mat.shader.name : "<no shader>";
                            string mainTex = mat.mainTexture != null ? mat.mainTexture.name : "-";
                            Plugin.Log.LogInfo($"[BeastBodyPatch]     mat[{m}] name='{mat.name}' shader='{shader}' mainTex='{mainTex}'");
                            DumpOverlaySlots(mat);
                        }
                    }
                }
            }

            Plugin.Log.LogInfo("[BeastBodyPatch] ═══ DIAG-RENDERERS: end of dump ═══");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"[BeastBodyPatch] DiagVisibleRenderers failed: {ex}");
        }
    }

    internal static Transform? FindExact(Transform root, string name)
    {
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            var found = FindExact(root.GetChild(i), name);
            if (found != null) return found;
        }
        return null;
    }

    // Logs every Custom/Player overlay texture slot on a material plus a few common
    // color/tint properties.  Used by DiagVisibleRenderers to diagnose stray grey
    // patches from shader overlay sampling on beast UV.  Properties that don't exist
    // or are null are silently skipped — only assigned slots produce output.
    private static void DumpOverlaySlots(Material mat)
    {
        if (mat == null) return;
        string[] texSlots = {
            "_ChestTex", "_ChestBumpMap", "_ChestMetal",
            "_LegsTex",  "_LegsBumpMap",  "_LegsMetal",
            "_ShoulderTex", "_ShoulderBumpMap", "_ShoulderMetal",
            "_UtilityTex",  "_UtilityBumpMap",  "_UtilityMetal",
            "_BumpMap", "_MetallicGlossMap", "_OcclusionMap",
            "_EmissionMap",
        };
        foreach (var slot in texSlots)
        {
            try
            {
                if (!mat.HasProperty(slot)) continue;
                var t = mat.GetTexture(slot);
                if (t != null)
                    Plugin.Log.LogInfo($"[BeastBodyPatch]       {slot} = '{t.name}' ({t.GetType().Name})");
            }
            catch { }
        }
        // Useful color slots that can manifest as solid grey if mis-set.
        string[] colorSlots = { "_Color", "_ChestColor", "_LegsColor", "_ShoulderColor", "_UtilityColor", "_EmissionColor" };
        foreach (var slot in colorSlots)
        {
            try
            {
                if (!mat.HasProperty(slot)) continue;
                var c = mat.GetColor(slot);
                // Only log non-trivial colors (not pure black or pure white, both default).
                if (c.a < 0.99f || (c.r < 0.99f && c.g < 0.99f && c.b < 0.99f && (c.r > 0.01f || c.g > 0.01f || c.b > 0.01f)))
                    Plugin.Log.LogInfo($"[BeastBodyPatch]       {slot} = ({c.r:F2}, {c.g:F2}, {c.b:F2}, {c.a:F2})");
            }
            catch { }
        }
    }

    // Builds a slash-delimited path from `root` down to `target`, e.g. "Lynx/Head".
    // Used only for diagnostic logging — keeps it readable when verifying SMR names.
    private static string GetRelativePath(Transform root, Transform target)
    {
        if (target == root) return target.name;
        var stack = new System.Collections.Generic.List<string>();
        var t = target;
        while (t != null && t != root)
        {
            stack.Add(t.name);
            t = t.parent;
        }
        if (t != root) return target.name;  // target wasn't actually under root
        stack.Reverse();
        return string.Join("/", stack);
    }

    /// <summary>
    /// Which channel of <c>ArmorFixPatch.PlacementMask</c> gates a given slot:
    /// pants-slot overlays are attenuated by the red channel, chest-slot
    /// overlays by green.  Blue / alpha are reserved for future slots.
    /// </summary>
    private enum MaskChannel { R, G }

    private static Texture2D GetPreMasked(Texture2D src, MaskChannel ch, ClothingLayout layout)
    {
        if (ArmorFixPatch.UsesBodyUV(src)) layout = ClothingLayout.Shared;
        var key = (src.GetInstanceID(), ch, layout);
        if (_preMaskedCache.TryGetValue(key, out var cached)) return cached;
        var mask = ArmorFixPatch.PlacementFor(src);
        if (mask == null) return src;

        int w = src.width, h = src.height;
        Color32[] srcPx = ReadPixels(src, w, h);
        Color32[] maskPx = ReadPixels(mask, w, h);
        for (int i = 0; i < srcPx.Length; i++)
        {
            byte m = ch == MaskChannel.R ? maskPx[i].r : maskPx[i].g;
            srcPx[i].a = (byte)((srcPx[i].a * m) / 255);
        }

        if (layout == ClothingLayout.Dragon) FitDragonAtlas(srcPx, w, h);
        else if (layout != ClothingLayout.Shared) FitDeerAtlas(srcPx, w, h, layout);
        var result = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: true)
        {
            name = $"furheim_masked_{src.name}_{ch}" + (layout == ClothingLayout.Shared ? "" : "_" + layout),
            wrapMode = src.wrapMode,
            filterMode = src.filterMode
        };
        result.SetPixels32(srcPx);
        result.Apply(updateMipmaps: true, makeNoLongerReadable: Application.isPlaying);
        _preMaskedCache[key] = result;
        return result;
    }

    private static void FitDragonAtlas(Color32[] pixels, int width, int height)
    {
        // Сохраняем брюки, оба рукава и торс. Остальные острова заняты головой, когтями и хвостом.
        for (int y = 0; y < height; y++)
        {
            int limit = y < .14f * height ? 0 : y < .38f * height ? (int)(width * .49f) :
                y > .62f * height ? (int)(width * .45f) : width;
            if (limit < width) Array.Clear(pixels, y * width + limit, width - limit);
        }
    }

    private static void FitDeerAtlas(Color32[] pixels, int width, int height, ClothingLayout layout)
    {
        // В атласе 4096 тело занимает нижний левый квадрат 2048 или 3072.
        // Уменьшаем на месте. Каждый исходный пиксель находится не раньше текущего.
        int quarters = layout == ClothingLayout.Doe ? 2 : 3;
        int w = width * quarters / 4, h = height * quarters / 4;
        for (int y = 0; y < h; y++)
        {
            // Справа нужны только рукава. Адреса кошачьих лап заняты хвостом.
            int limit = y < .38f * h || y > .62f * h ? w / 2 : w;
            float sy = (y + .5f) * height / h - .5f;
            int row = (int)sy * width;
            float ty = sy - (int)sy;
            for (int x = 0; x < limit; x++)
            {
                float sx = (x + .5f) * width / w - .5f;
                int i = row + (int)sx;
                float tx = sx - (int)sx;
                pixels[y * width + x] = Color32.Lerp(
                    Color32.Lerp(pixels[i], pixels[i + 1], tx),
                    Color32.Lerp(pixels[i + width], pixels[i + width + 1], tx), ty);
            }
            Array.Clear(pixels, y * width + limit, width - limit);
        }
        Array.Clear(pixels, h * width, (height - h) * width);
    }

    private static Color32[] ReadPixels(Texture2D src, int width, int height)
    {
        // В новых сборках маска и атлас читаются на ЦП без преобразования цветового пространства.
        if (src.isReadable && src.width == width && src.height == height) return src.GetPixels32();

        var previous = RenderTexture.active;
        var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32,
            src.isDataSRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
        var copy = new Texture2D(width, height, TextureFormat.RGBA32, false, !src.isDataSRGB);
        try
        {
            UnityEngine.Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            return copy.GetPixels32();
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            BeastBodyRig.DestroyOwnedObject(copy);
        }
    }

    /// <summary>
    /// Diagnostic for "why is the mask seemingly a no-op?" cases.  Logs once
    /// per distinct equipment-hash and texture-ID tuple so we
    /// can tell whether a non-null chest overlay is coming from a real chest
    /// item being worn, or from something else (shared-atlas registration,
    /// AzuEPI vanity state, etc.).  Cheap: one dictionary hit per tick after
    /// warm-up.
    /// </summary>
    private static void LogSlotStateOnce(
        VisEquipment? vis,
        Texture2D?    legTex,
        Texture2D?    chestTex)
    {
        if (vis == null) return;
        int legItem      = vis.m_legItem;
        int chestItem    = vis.m_chestItem;
        int legVisual    = vis.m_currentLegItemHash;
        int chestVisual  = vis.m_currentChestItemHash;
        int legTexId     = legTex  ?.GetInstanceID() ?? 0;
        int chestTexId   = chestTex?.GetInstanceID() ?? 0;

        // Stable, cheap, conflict-tolerant key — we only need to dedup within
        // a single session, collisions just drop a line.
        int key = (legItem, chestItem, legVisual, chestVisual, legTexId, chestTexId).GetHashCode();
        if (!_loggedSlotStates.Add(key)) return;

        Plugin.Log.LogInfo(
            $"[BeastBodyPatch] Slot state: legItem={legItem} legVisual={legVisual} " +
            $"chestItem={chestItem} chestVisual={chestVisual} " +
            $"→ legTex='{(legTex != null ? legTex.name : "<null>")}'(id={legTexId}) " +
            $"chestTex='{(chestTex != null ? chestTex.name : "<null>")}'(id={chestTexId}).");
    }

    private static Texture2D? BindOverlay(Material material, string colorMap, string tint, string bumpMap, string metalMap,
        Texture2D? diffuse, Texture2D? normal, Texture2D? metallic, MaskChannel channel, ClothingLayout layout)
    {
        // Custom/Player использует альфу основной карты для всего слота.
        // Вспомогательные карты хранят в альфе данные нормали и гладкости.
        var overlay = diffuse != null ? GetPreMasked(diffuse, channel, layout) : _transparentPixel;
        SetLayerTexture(material, colorMap, overlay);
        SetLayerTexture(material, bumpMap, normal);
        SetLayerTexture(material, metalMap, metallic);
        var color = diffuse != null ? Color.white : Color.clear;
        if (material.HasProperty(tint) && material.GetColor(tint) != color)
            material.SetColor(tint, color);
        if (normal != null) material.EnableKeyword("_NORMALMAP");
        return overlay;
    }
}

// Игрок, его предпросмотр и другие персонажи независимо обновляют свои скелеты.
internal sealed class BeastBodyRig : UnityEngine.MonoBehaviour
{
    // Back-reference to the Humanoid we're riding on.
    public Humanoid?      Host;

    // ── Live parallel skeleton state (one set per host) ────────────────
    public GameObject?    BundleInstance;
    internal readonly HairAndHelmetFix.HairClothState HairCloth = new();
    internal readonly ArmorFixPatch.Bindings Armor = new();
    internal readonly CarriedItems Carried = new();
    internal SkinnedMeshRenderer? BundleRenderer;
    internal HybridFur.Binding? Fur;
    internal int ArmorModelIndex;
    internal BodyProportions Proportions { get; private set; }

    internal void SetProportions(BodyProportions value)
    {
        if (Proportions.Matches(value) || BundleInstance == null || BundleRenderer == null) return;
        BodyMorph.Apply(BundleInstance.transform, BundleRenderer, value);
        Proportions = value;
        Armor.SyncShapes();
        Fur?.Sync(false);
    }
    internal string ArmorSpecies = "";
    internal FemaleDigitigradeLocomotion? Locomotion;
    internal ITurningRigV1? Turning { get; private set; }
    private bool _turningChecked;

    internal void ApplyTurning(ITurningProviderV1 provider, Animator animator, Transform? support, bool preserveUpperBody)
    {
        if (!_turningChecked && Host != null && BundleInstance != null && BundleRenderer != null)
        {
            Turning = provider.Bind(Host.transform, BundleInstance.transform, BundleRenderer);
            _turningChecked = true;
        }
        Turning?.Apply(animator, support, preserveUpperBody);
    }

    internal void ReleaseTurning()
    {
        Turning?.Dispose();
        Turning = null;
        _turningChecked = false;
    }

    public BeastBodyPatch.BonePair[]? BonePairs;
    public bool           SkeletonReady;
    public int            HipsPairIndex = -1;
    public Vector3        GameHipsBindPlayerLocal;
    public Vector3        BundleHipsBindPlayerLocal;
    public bool           HipsBindCaptured;
    public bool           UseFullXyzHipsSync;

    // ── Per-variant + per-host runtime state ───────────────────────────
    public string?        ActiveBundleVariantKey;
    [NonSerialized] public Material? BundleCleanMat;

    // ── One-shot diagnostic flags (per host — so each host logs once) ──
    public bool           PostSyncLogged;
    public bool           VisibleRenderersLogged;
    public bool           VerboseSetupLogged;

    public bool HideHumanBodyBundle;
    public int SourceModelIndex;
    public SkinnedMeshRenderer? SourceBody;

    private void Awake()
    {
        // Register ourselves so Camera.onPreRender can enforce the body-blank
        // on our host every frame, regardless of which rig ticked last.  Also
        // re-register in OnEnable in case Unity disables/re-enables the MB.
        BeastBodyPatch._allRigs.Add(this);
        BeastBodyPatch._activeRigs.Add(this);
    }

    private void OnEnable()
    {
        BeastBodyPatch._activeRigs.Add(this);
    }

    private void OnDisable()
    {
        Carried.Clear();
        ReleaseTurning();
        BeastBodyPatch._activeRigs.Remove(this);
    }

    private void LateUpdate()
    {
        // Every frame, point the per-host property shim at THIS rig before
        // driving bone sync — so per-host field reads inside SyncBones
        // resolve to this rig's own BundleInstance / BonePairs / Hips*.
        BeastBodyPatch._currentRig = this;

        // ── Death-state gate (2026-04-25) ───────────────────────────────
        // Valheim's death flow spawns a separate Ragdoll prefab (with the
        // standard human SMRs + armor) at the death position and disables
        // the original Player's own visuals until click-to-respawn.  Our
        // bundle SMRs aren't human-body SMRs and aren't touched by that
        // visual-strip pass — so without this gate they'd stay rendering
        // at the last-synced bone positions while the host's Animator is
        // out cold.  Result without the gate: a "beast statue" frozen mid-
        // pose right next to the human ragdoll (two corpses for the price
        // of one — bad).
        //
        // Respect both death and the current species: respawn may wake a
        // beast bundle, but a switch to human must keep it deactivated.
        // Deactivation also suspends the bundle's physics until it is reused.
        if (BundleInstance != null && Host != null)
        {
            bool shouldHide = Host.IsDead() || !HideHumanBodyBundle;
            if (shouldHide && Turning != null) ReleaseTurning();
            if (BundleInstance.activeSelf == shouldHide)
                BundleInstance.SetActive(!shouldHide);
        }

        if (HideHumanBodyBundle && BundleInstance != null && BundleInstance.activeSelf)
        {
            // Новое снаряжение и облик AzuEPI могут появиться между тиками контроллера.
            if (Host != null && Host.m_visEquipment != null && Armor.Changed(Host.m_visEquipment))
            {
                BeastBodyPatch.RefreshArmor(Host, this);
                EquipmentVisibility.Refresh(Host, true);
            }
            BeastBodyPatch.SyncBones();
        }
        else Carried.Clear();
        if (Host != null && HideHumanBodyBundle) HairAndHelmetFix.SyncHostAttachments(Host);
    }

    private void OnDestroy()
    {
        // Drop our registration so the pre-render callback doesn't keep
        // chasing a destroyed MonoBehaviour into next frame.
        BeastBodyPatch._activeRigs.Remove(this);
        BeastBodyPatch._allRigs.Remove(this);

        // If this rig is the currently-pointed-at one, clear so we don't
        // dangle a destroyed reference into the next frame's entry point.
        if (ReferenceEquals(BeastBodyPatch._currentRig, this))
            BeastBodyPatch._currentRig = null;

        ReleaseSkeleton();
    }

    internal static void DestroyOwnedObject(UnityEngine.Object instance)
    {
        // В редакторе вне Play Mode Unity не выполняет очередь отложенного удаления.
        if (Application.isPlaying) UnityEngine.Object.Destroy(instance);
        else UnityEngine.Object.DestroyImmediate(instance);
    }

    internal void ReleaseSkeleton()
    {
        Carried.Clear();
        ReleaseTurning();
        Armor.Clear();
        Proportions = default;
        Fur = null;
        BundleRenderer = null;
        SkeletonReady = false;
        HideHumanBodyBundle = false;
        HipsPairIndex = -1;
        HipsBindCaptured = false;
        UseFullXyzHipsSync = false;
        BonePairs = null;
        // Экземпляр волос переживает смену скелета. Ссылки на старые коллайдеры больше не годятся.
        HairCloth.Colliders = null;
        Locomotion = null;
        ActiveBundleVariantKey = null;
        SourceBody = null;
        if (BundleInstance != null)
        {
            BundleInstance.SetActive(false);
            TailPhysics.Clear(BundleInstance);
            DestroyOwnedObject(BundleInstance);
            BundleInstance = null;
        }
        if (BundleCleanMat != null)
        {
            DestroyOwnedObject(BundleCleanMat);
            BundleCleanMat = null;
        }
    }
}

// Для предпросмотра применяем тот же облик, что и в игровом мире.
[HarmonyPatch(typeof(SpeciesController), nameof(SpeciesController.SpeciesMenuPreview))]
static class BeastBodyMenuPreviewPatch
{
    [HarmonyPostfix]
    public static void Postfix(SpeciesController __instance)
        => BeastBodyPatch.Postfix(__instance);
}
