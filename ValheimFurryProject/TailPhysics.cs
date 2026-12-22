using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using UnityEngine;

namespace ValheimFurryProject;

/// <summary>
/// Dynamic Bone анимирует хвост и уши, для которых нет костей в игровом скелете.
/// <see cref="BindToBundle"/> измеряет модель в исходной позе, а <see cref="Tick"/>
/// обновляет коллайдеры после <see cref="BeastBodyPatch.SyncBones"/>.
/// У каждого персонажа, предпросмотра и тела после смерти своё состояние.
/// </summary>
internal static class TailPhysics
{
    // ── Config ──────────────────────────────────────────────────────────

    private static ConfigEntry<bool>   Enabled = null!;
    private static ConfigEntry<bool> CatEarExpressions = null!;
    private static ConfigEntry<string> TailRoots = null!, EarRoots = null!, WingRoots = null!;
    private static ConfigEntry<bool> WingChains = null!;
    private static ConfigEntry<bool>   AddColliders = null!;
    private static ConfigEntry<float>  UpdateRate = null!, ReferenceScale = null!, SpineColliderSkipWithin = null!, HipColliderRadius = null!;
    private static ChainConfig Tail = null!, Ear = null!, Wing = null!;

    /// <summary>Percent sliders (÷100 in code) plus Gravity/CollisionRadius in 1/10000 model units — the shim's config model.</summary>
    private sealed class ChainConfig
    {
        public ConfigEntry<float> Damping = null!, Elasticity = null!, Stiffness = null!, Inert = null!, Radius = null!, EndLength = null!, ForceY = null!;
        public ConfigEntry<float> DampingTip = null!, ElasticityTip = null!, StiffnessTip = null!, InertTip = null!, GradientShape = null!;
        public IEnumerable<ConfigEntry<float>> All => new[] { Damping, Elasticity, Stiffness, Inert, Radius, EndLength, ForceY, DampingTip, ElasticityTip, StiffnessTip, InertTip, GradientShape };
    }

    private const float Pct     = 100f;
    private const float UiScale = 10000f;

    // ── State ───────────────────────────────────────────────────────────

    private sealed class Bound
    {
        public GameObject Bundle = null!;
        public string Species = "";
        public char   Sex;
        public readonly List<DynamicBoneChain> Chains = new();
        public CatEarMotion? CatEars;
        public bool HasEarChains;
        public readonly List<(DynamicBoneChain? chain, Transform root, Quaternion rest)> Wings = new();
        public bool Flying;
        public readonly List<ColliderBinding> Colliders = new();
    }

    private sealed class ColliderBinding
    {
        public Transform Host = null!;
        public Transform? Toward;
        public DynamicBoneCollider Collider = null!;
        public string Label = "";
        public Vector3 Axis => Toward != null && (Toward.position - Host.position).sqrMagnitude > 1e-12f
            ? (Toward.position - Host.position).normalized : Host.up;

        public void Sync()
        {
            // Bundle axes differ from the vanilla skeleton. A world-unit proxy
            // follows the anatomical axis, independent of authored bone scale.
            if (Host == null || Collider == null) return;
            var t = Collider.transform;
            t.position = Host.position;
            t.rotation = Quaternion.FromToRotation(Vector3.up, Axis);
            var parentScale = t.parent.lossyScale;
            t.localScale = new Vector3(InverseScale(parentScale.x), InverseScale(parentScale.y), InverseScale(parentScale.z));
        }

        private static float InverseScale(float scale) => Mathf.Abs(scale) > 1e-5f ? 1f / Mathf.Abs(scale) : 1f;
    }

    // Keyed by GameObject instance id: Unity's overloaded Equals on destroyed
    // objects is not something a Dictionary key should rely on.
    private static readonly Dictionary<int, Bound> _bound = new();

    // Bundle bones carry Unity "_N" / Blender ".NNN" duplicate suffixes (see
    // BeastBodyPatch.SetupBundleSkeleton); names are compared after stripping them.
    private static readonly Regex Suffix   = new(@"(_\d+)?(\.\d+)?$");
    private static readonly Regex TailName = new(@"tail\d*$", RegexOptions.IgnoreCase);
    private static readonly Regex EarName  = new(@"^ear([._]|\d|$)", RegexOptions.IgnoreCase);
    private static readonly Regex WingName = new(@"wing$", RegexOptions.IgnoreCase);

    // ── Public API ──────────────────────────────────────────────────────

    public static void Init(ConfigFile config)
    {
        BindConfig(config);

        Plugin.Log.LogInfo($"[TailPhysics] Dynamic Bone: enabled={Enabled.Value}, step rate {UpdateRate.Value:F0} Hz, colliders={AddColliders.Value}. " +
                           "Tune live in the Configuration Manager (sections 'TailPhysics*').");
    }

    /// <summary>
    /// Discover tail / ear chains in <paramref name="bundleInstance"/> and start
    /// simulating them.  Call while the bones are still in the prefab's authored
    /// pose (that pose is the rest pose).  Silent no-op for a null bundle.
    /// </summary>
    public static void BindToBundle(GameObject? bundleInstance, string species, char sex)
    {
        Clear(bundleInstance);
        if (bundleInstance == null) return;

        var bound = new Bound { Bundle = bundleInstance, Species = species, Sex = sex };
        _bound[bundleInstance.GetInstanceID()] = bound;
        var lifetime = bundleInstance.GetComponent<TailPhysicsLifetime>();
        if (lifetime == null) lifetime = bundleInstance.AddComponent<TailPhysicsLifetime>();
        lifetime.BundleId = bundleInstance.GetInstanceID();
        if (species == "cat2_F") bound.CatEars = CatEarMotion.Bind(bundleInstance.transform);
        Build(bound, log: true);
    }

    internal static CatEarMotion? Expressions(GameObject? bundle)
    {
        if (bundle == null || !_bound.TryGetValue(bundle.GetInstanceID(), out var bound)) return null;
        return bound.HasEarChains && CatEarExpressions.Value ? bound.CatEars : null;
    }

    /// <summary>Per-frame step for one bundle instance. Call after its bones were posed for this frame.</summary>
    public static void Tick(GameObject? bundleInstance, bool flying = false)
    {
        if (bundleInstance == null || _bound.Count == 0) return;
        if (!_bound.TryGetValue(bundleInstance.GetInstanceID(), out var bound)) return;

        foreach (var collider in bound.Colliders) collider.Sync();
        if (bound.Flying && !flying)
            foreach (var wing in bound.Wings)
                if (wing.root != null) wing.root.localRotation = wing.rest;
        bound.Flying = flying;
        foreach (var chain in bound.Chains)
        {
            if (flying && (bound.Wings.Any(w => w.chain == chain) ||
                           TailName.IsMatch(Clean(chain.Solver.m_Root)))) chain.Suspend();
            else chain.Tick();
        }
    }

    /// <summary>Release the chains of one bundle instance (restores the authored pose if the bones still exist).</summary>
    public static void Clear(GameObject? bundleInstance)
    {
        if (bundleInstance == null) return;
        Clear(bundleInstance.GetInstanceID());
    }

    internal static void Clear(int id)
    {
        if (!_bound.TryGetValue(id, out var bound)) return;
        _bound.Remove(id);
        Release(bound);
    }

    internal static void Suspend(int id)
    {
        if (!_bound.TryGetValue(id, out var bound)) return;
        foreach (var chain in bound.Chains) chain.Suspend();
    }

    /// <summary>Release everything (debug / shutdown).</summary>
    public static void ClearAll()
    {
        foreach (var b in _bound.Values) Release(b);
        _bound.Clear();
    }

    // ── Config ──────────────────────────────────────────────────────────

    private static void BindConfig(ConfigFile config)
    {
        const string S = "Body physics";
        Enabled = config.Bind(S, "Enabled", true,
            new ConfigDescription("Animate tails, ears and wings on supported bodies. Disable to keep their modeled pose.",
                null, new ConfigurationManagerAttributes { Order = 100 }));
        TailRoots = config.Bind(S, "TailRoots", "auto",
            new ConfigDescription("Use 'auto' to find tail roots or enter exact bone names separated by commas.",
                null, new ConfigurationManagerAttributes { Order = 90, IsAdvanced = true }));
        EarRoots = config.Bind(S, "EarRoots", "auto",
            new ConfigDescription("'auto' finds ear roots such as Ear.L and Ear.R. You can list exact bone names separated by commas or leave this empty to disable ear physics.",
                null, new ConfigurationManagerAttributes { Order = 89, IsAdvanced = true }));
        CatEarExpressions = config.Bind(S, "CatEarExpressions", true,
            "Let female cats listen for nearby enemies and fold their ears in combat. Requires both ear chains.");
        WingChains = config.Bind(S, "WingChains", true,
            new ConfigDescription("Dynamic Bone inertia on dragon wings.",
                null, new ConfigurationManagerAttributes { Order = 83 }));
        WingRoots = config.Bind(S, "WingRoots", "auto",
            new ConfigDescription("'auto' finds LeftWing and RightWing roots. A comma-separated list selects exact wing bone names.",
                null, new ConfigurationManagerAttributes { Order = 82, IsAdvanced = true }));
        AddColliders = config.Bind(S, "AddColliders", true,
            new ConfigDescription("Keep the tail out of the pelvis and thighs using a capsule around the spine and one sphere per thigh.",
                null, new ConfigurationManagerAttributes { Order = 88 }));
        UpdateRate = config.Bind(S, "UpdateRate", 60f,
            new ConfigDescription("Simulation steps per second. Use 0 for one step per rendered frame.",
                new AcceptableValueRange<float>(0f, 240f), new ConfigurationManagerAttributes { Order = 87, IsAdvanced = true }));
        ReferenceScale = config.Bind(S, "ReferenceScale", 95f,
            new ConfigDescription("Reference scale for converting Gravity and CollisionRadius from ten-thousandths of a model unit to metres.",
                new AcceptableValueRange<float>(1f, 1000f), new ConfigurationManagerAttributes { Order = 86, IsAdvanced = true }));
        SpineColliderSkipWithin = config.Bind(S, "SpineColliderSkipWithin", 0.07f,
            new ConfigDescription("Metres. A tail whose root bone sits closer than this to the spine axis gets no hip collider (the capsule around that axis would only push such a tail sideways off its own line).",
                new AcceptableValueRange<float>(0f, 0.5f), new ConfigurationManagerAttributes { Order = 85, IsAdvanced = true }));
        HipColliderRadius = config.Bind(S, "HipColliderRadius", 0.12f,
            new ConfigDescription("Radius of the pelvis capsule in metres. Its length follows the distance between the hip joints.",
                new AcceptableValueRange<float>(0f, 0.5f), new ConfigurationManagerAttributes { Order = 84, IsAdvanced = true }));

        Tail = BindChain(config, "Tail motion", damping: 15f, elasticity: 1.7f, stiffness: 3.5f, inert: 10f, gravity: -0.1f,
                         endLength: 10f, dampingTip: 75f, elasticityTip: 78f, stiffnessTip: 66f, inertTip: 100f);
        Ear  = BindChain(config, "Ear motion", damping: 25f, elasticity: 15f, stiffness: 50f, inert: 20f, gravity: 0f);
        Wing = BindChain(config, "Wing motion", damping: 20f, elasticity: 10f, stiffness: 70f, inert: 30f, gravity: 0f, endLength: 0f);

        Enabled.SettingChanged                 += (_, _) => RebuildAll();
        TailRoots.SettingChanged               += (_, _) => RebuildAll();
        EarRoots.SettingChanged                += (_, _) => RebuildAll();
        CatEarExpressions.SettingChanged += (_, _) =>
        {
            foreach (var bound in _bound.Values) bound.CatEars?.Reset();
        };
        WingRoots.SettingChanged               += (_, _) => RebuildAll();
        WingChains.SettingChanged              += (_, _) => RebuildAll();
        AddColliders.SettingChanged            += (_, _) => RebuildAll();
        UpdateRate.SettingChanged              += (_, _) => RebuildAll();
        ReferenceScale.SettingChanged          += (_, _) => RebuildAll();
        SpineColliderSkipWithin.SettingChanged += (_, _) => RebuildAll();
        HipColliderRadius.SettingChanged       += (_, _) => RebuildAll();
        foreach (var c in new[] { Tail, Ear, Wing })
            foreach (var e in c.All)
                e.SettingChanged += (_, _) => RebuildAll();
    }

    private static ChainConfig BindChain(ConfigFile config, string section, float damping, float elasticity, float stiffness, float inert, float gravity,
                                         float endLength = 50f, float dampingTip = 100f, float elasticityTip = 100f, float stiffnessTip = 100f, float inertTip = 100f)
    {
        int order = 50;
        ConfigEntry<float> F(string name, float def, string desc, float min, float max) =>
            config.Bind(section, name, def, new ConfigDescription(desc, new AcceptableValueRange<float>(min, max), new ConfigurationManagerAttributes { Order = order-- }));
        return new ChainConfig
        {
            Damping    = F("Damping", damping, "% — how quickly swinging dies out (0 = swings forever, 100 = no swing).", 0f, 100f),
            Elasticity = F("Elasticity", elasticity, "% — how fast bones spring back to the modelled pose after being displaced (0 = never).", 0f, 100f),
            Stiffness  = F("Stiffness", stiffness, "% — how far bones may leave the modelled pose at all (0 = fully free, 100 = rigid). Main 'hold the pose' knob.", 0f, 100f),
            Inert      = F("Inert", inert, "% — how much of the character's own movement the chain follows instantly (0 = full lag/inertia, 100 = no lag).", 0f, 100f),
            EndLength  = F("EndLength", endLength, "% — extra virtual bone appended at the chain tip, as a percentage of the last bone's length (0 = off).", 0f, 200f),
            ForceY     = F("Gravity", gravity, "Downward pull in ten-thousandths of a model unit per step. Negative values pull down. Zero keeps the idle pose.", -50f, 50f),
            Radius     = F("CollisionRadius", 8f, "Radius for bone collisions, in ten-thousandths of a model unit.", 0f, 500f),

            DampingTip    = F("DampingAtTip", dampingTip, "Damping at the tip as a percentage of the base value. Use 100 for uniform damping.", 0f, 100f),
            ElasticityTip = F("ElasticityAtTip", elasticityTip, "Gradient: Elasticity at the tip as % of the base value (100 = uniform).", 0f, 100f),
            StiffnessTip  = F("StiffnessAtTip", stiffnessTip, "Gradient: Stiffness at the tip as % of the base value (100 = uniform). Lower = a firm base with a free-swinging tip.", 0f, 100f),
            InertTip      = F("InertAtTip", inertTip, "Gradient: Inert at the tip as % of the base value (100 = uniform).", 0f, 100f),
            GradientShape = F("GradientShape", 50f, "How the gradients fall off from base to tip: 50 = straight line, lower = values drop quickly right after the base, higher = stay near the base value for longer and drop near the tip.", 5f, 100f),
        };
    }

    /// <summary>
    /// Base→tip multiplier curve: 1 at the base, tip/100 at the tip,
    /// f(t) = 1 − (1 − tip)·t^k with k = shape/50 (50 → linear). Null when flat.
    /// </summary>
    private static AnimationCurve? Gradient(float tipPercent, float shapePercent)
    {
        float tip = Mathf.Clamp01(tipPercent / Pct);
        if (tip >= 0.999f) return null;
        float k = Mathf.Max(0.05f, shapePercent / 50f);
        const int n = 9;
        var keys = new Keyframe[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)(n - 1);
            keys[i] = new Keyframe(t, 1f - (1f - tip) * Mathf.Pow(t, k));
        }
        var curve = new AnimationCurve(keys);
        for (int i = 0; i < n; i++) curve.SmoothTangents(i, 0f);
        return curve;
    }

    private static void Configure(DynamicBone solver, Transform root, ChainConfig cfg, List<ColliderBinding> colliders)
    {
        float scale = Mathf.Max(Mathf.Abs(root.lossyScale.x), 1e-5f);
        float factor = ReferenceScale.Value / scale;
        float shape = cfg.GradientShape.Value;
        solver.m_Root = root;
        solver.m_UpdateRate = UpdateRate.Value;
        // 1.3.4 Default mode scales a single step by dt; Normal accumulates fixed
        // steps. An UpdateRate of zero still means one step per rendered frame.
        solver.m_UpdateMode = DynamicBone.UpdateMode.Normal;
        solver.m_Damping = cfg.Damping.Value / Pct;
        solver.m_Elasticity = cfg.Elasticity.Value / Pct;
        solver.m_Stiffness = cfg.Stiffness.Value / Pct;
        solver.m_Inert = cfg.Inert.Value / Pct;
        solver.m_EndLength = cfg.EndLength.Value / Pct;
        solver.m_Radius = cfg.Radius.Value / UiScale * factor;
        solver.m_Gravity = Vector3.zero;
        solver.m_Force = new Vector3(0f, cfg.ForceY.Value / UiScale * factor, 0f);
        // Null is the vendor API's documented uniform-distribution value.
        solver.m_DampingDistrib = Gradient(cfg.DampingTip.Value, shape)!;
        solver.m_ElasticityDistrib = Gradient(cfg.ElasticityTip.Value, shape)!;
        solver.m_StiffnessDistrib = Gradient(cfg.StiffnessTip.Value, shape)!;
        solver.m_InertDistrib = Gradient(cfg.InertTip.Value, shape)!;
        solver.m_Colliders = colliders.Select(c => (DynamicBoneColliderBase)c.Collider).ToList();
        solver.m_DistantDisable = false;
        solver.m_Multithread = false;
    }

    // ── Binding ─────────────────────────────────────────────────────────

    private static string Clean(Transform t) => Suffix.Replace(t.name, "");

    private static void BindFoxColliders(Bound bound, Dictionary<string, Transform> bones, List<string> report)
    {
        // У лисы Hips — объект арматуры. Основание позвоночника находится в точке Spine.
        if (!bones.TryGetValue("Spine", out var pelvis) || !bones.TryGetValue("Spine1", out var spine) ||
            !bones.TryGetValue("LeftUpLeg", out var leftHip) || !bones.TryGetValue("LeftLeg", out var leftKnee) ||
            !bones.TryGetValue("RightUpLeg", out var rightHip) || !bones.TryGetValue("RightLeg", out var rightKnee))
        {
            Plugin.Log.LogWarning($"[TailPhysics] '{bound.Species}' lacks spine or thigh joints. Tail collisions disabled.");
            return;
        }

        float hipSpan = Vector3.Distance(leftHip.position, rightHip.position);
        float leftLength = Vector3.Distance(leftHip.position, leftKnee.position);
        float rightLength = Vector3.Distance(rightHip.position, rightKnee.position);
        if (hipSpan <= 0f || leftLength <= 0f || rightLength <= 0f || spine.position == pelvis.position)
        {
            Plugin.Log.LogWarning($"[TailPhysics] '{bound.Species}' has coincident joints. Tail collisions disabled.");
            return;
        }

        // Центр сферы находится в трети пути от тазобедренного сустава до колена.
        Add("Hips", pelvis, spine, HipColliderRadius.Value, 0f, hipSpan);
        Add("LeftUpLeg", leftHip, leftKnee, hipSpan / 2f, leftLength / 3f, 0f);
        Add("RightUpLeg", rightHip, rightKnee, hipSpan / 2f, rightLength / 3f, 0f);

        void Add(string label, Transform host, Transform target, float radius, float center, float segment)
        {
            var proxy = new GameObject("furheim_physics_" + label);
            proxy.transform.SetParent(bound.Bundle.transform, false);
            var collider = proxy.AddComponent<DynamicBoneCollider>();
            var binding = new ColliderBinding { Host = host, Toward = target, Label = label, Collider = collider };
            bound.Colliders.Add(binding);
            binding.Sync();
            collider.m_Direction = DynamicBoneColliderBase.Direction.Y;
            collider.m_Bound = DynamicBoneColliderBase.Bound.Outside;
            collider.m_Radius = radius;
            // Dynamic Bone включает полусферы в высоту капсулы. Нулевая высота задаёт сферу.
            collider.m_Height = segment > 0f ? segment + 2f * radius : 0f;
            collider.m_Center = Vector3.up * center;
            report.Add($"{host.name}→{target.name}");
        }
    }

    private static void Build(Bound bound, bool log)
    {
        var bundle = bound.Bundle;
        if (bundle == null) return;
        if (!Enabled.Value)
        {
            BindStaticWings(bound);
            if (log) Plugin.Log.LogInfo($"[TailPhysics] '{bound.Species}' ({bound.Sex}): disabled by config, bones stay in the modelled pose.");
            return;
        }

        try
        {
            var all = bundle.GetComponentsInChildren<Transform>(true);
            var byClean = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (var t in all)
            {
                string c = Clean(t);
                if (!byClean.ContainsKey(c)) byClean[c] = t;   // first hit wins (breadth-first from the root)
            }

            var colliders = bound.Colliders;
            var colliderReport = new List<string>();
            if (AddColliders.Value) BindFoxColliders(bound, byClean, colliderReport);

            var report = new List<string>();
            int tails = AttachChains(bound, all, byClean, TailRoots.Value, TailName, Tail, colliders, report, "tail");
            int ears  = AttachChains(bound, all, byClean, EarRoots.Value, EarName, Ear, new List<ColliderBinding>(), report, "ear");   // the original ears had no colliders
            int wingStart = bound.Chains.Count;
            bound.HasEarChains = bound.CatEars != null && ears == 2 &&
                bound.Chains.Any(c => c.Solver.m_Root.name == "Ear.L") &&
                bound.Chains.Any(c => c.Solver.m_Root.name == "Ear.R");
            int wings = bound.Species.StartsWith("dragon", StringComparison.OrdinalIgnoreCase) && WingChains.Value
                ? AttachChains(bound, all, byClean, WingRoots.Value, WingName, Wing, new List<ColliderBinding>(), report, "wing") : 0;
            for (int i = wingStart; i < bound.Chains.Count; i++)
            {
                var chain = bound.Chains[i];
                var root = chain.Solver.m_Root;
                bound.Wings.Add((chain, root, root.localRotation));
            }
            if (bound.Wings.Count == 0) BindStaticWings(bound);

            if (log)
            {
                if (tails + ears + wings == 0)
                {
                    var candidates = all.Select(Clean).Where(n => n.IndexOf("tail", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("ear", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("wing", StringComparison.OrdinalIgnoreCase) >= 0).Distinct().Take(20);
                    Plugin.Log.LogInfo($"[TailPhysics] '{bound.Species}' ({bound.Sex}): no tail/ear/wing chain found among {all.Length} bones. Candidates: {string.Join(", ", candidates)}");
                }
                else
                {
                    Plugin.Log.LogInfo($"[TailPhysics] '{bound.Species}' ({bound.Sex}): {tails} tail chain(s), {ears} ear chain(s), {wings} wing chain(s), {colliders.Count} collider(s) on [{string.Join(", ", colliderReport)}]. " +
                                       $"Chains: {string.Join("; ", report)}");
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[TailPhysics] Failed to bind '{bound.Species}': {ex}");
            Release(bound);
        }
    }

    private static int AttachChains(Bound bound, Transform[] all, Dictionary<string, Transform> byClean, string rootsSetting, Regex pattern, ChainConfig cfg,
                                    List<ColliderBinding> colliders, List<string> report, string kind)
    {
        var roots = new List<Transform>();
        if (string.Equals(rootsSetting.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var t in all)
            {
                // Mesh objects such as DragonFemale_Tail are not bone chains.
                if (t == null || t.GetComponent<Renderer>() != null || !pattern.IsMatch(Clean(t))) continue;
                if (t.parent != null && pattern.IsMatch(Clean(t.parent))) continue;   // not the chain root
                roots.Add(t);
            }
        }
        else
        {
            foreach (var name in rootsSetting.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                if (byClean.TryGetValue(name, out var t)) roots.Add(t);
                else Plugin.Log.LogWarning($"[TailPhysics] {kind} root '{name}' not found in the bundle skeleton.");
            }
        }

        int count = 0;
        foreach (var root in roots.Distinct())
        {
            if (root.childCount == 0 && cfg.EndLength.Value <= 0f) continue;
            // Explicit roots may overlap (or a user may name the same root in
            // both groups). Never let two solvers write the same hierarchy.
            if (bound.Chains.Any(c => root.IsChildOf(c.Solver.m_Root) || c.Solver.m_Root.IsChildOf(root)))
            {
                Plugin.Log.LogWarning($"[TailPhysics] Skipping overlapping {kind} chain '{root.name}'.");
                continue;
            }

            // Per-chain hip rule: a tail root on the spine axis would only be pushed sideways by the capsule around it.
            var chainColliders = colliders;
            string axisNote = "";
            var hips = colliders.FirstOrDefault(c => c.Label == "Hips");
            if (hips != null && kind == "tail")
            {
                float offAxis = Vector3.ProjectOnPlane(root.position - hips.Host.position, hips.Axis).magnitude;
                bool skip = offAxis < SpineColliderSkipWithin.Value;
                if (skip) chainColliders = colliders.Where(c => c != hips).ToList();
                axisNote = $", root {offAxis:F2} m off the spine axis{(skip ? " → hip collider skipped" : "")}";
            }

            var solver = root.gameObject.AddComponent<DynamicBone>();
            solver.enabled = false;
            try
            {
                Configure(solver, root, cfg, chainColliders);
                bound.Chains.Add(new DynamicBoneChain(solver));
            }
            catch
            {
                UnityEngine.Object.Destroy(solver);
                throw;
            }
            count++;
            report.Add($"{root.name} (Dynamic Bone, scale {root.lossyScale.x:F0}{(chainColliders.Count > 0 ? ", " + chainColliders.Count + " colliders" : "")}{axisNote})");
        }
        return count;
    }

    // Keep authored wing root poses even when physics is disabled by config.
    private static void BindStaticWings(Bound bound)
    {
        if (!bound.Species.StartsWith("dragon", StringComparison.OrdinalIgnoreCase)) return;
        var all = bound.Bundle.GetComponentsInChildren<Transform>(true);
        var explicitNames = WingRoots.Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
        bool auto = string.Equals(WingRoots.Value.Trim(), "auto", StringComparison.OrdinalIgnoreCase);
        foreach (var root in all)
        {
            var name = Clean(root);
            if (auto ? (!WingName.IsMatch(name) || (root.parent != null && WingName.IsMatch(Clean(root.parent))))
                     : !explicitNames.Contains(name)) continue;
            bound.Wings.Add((null, root, root.localRotation));
        }
    }

    private static void Release(Bound bound)
    {
        bound.CatEars?.Reset();
        bound.HasEarChains = false;
        foreach (var wing in bound.Wings)
            if (wing.root != null) wing.root.localRotation = wing.rest;
        foreach (var chain in bound.Chains)
        {
            try { chain.Release(); } catch { /* bones already destroyed */ }
        }
        bound.Chains.Clear();
        bound.Wings.Clear();
        bound.Flying = false;
        foreach (var binding in bound.Colliders)
        {
            if (binding.Collider == null) continue;
            binding.Collider.enabled = false;
            BeastBodyRig.DestroyOwnedObject(binding.Collider.gameObject);
        }
        bound.Colliders.Clear();
    }

    /// <summary>Config changed: put every bound bundle back into its authored pose and bind again with the new values.</summary>
    private static void RebuildAll()
    {
        foreach (var id in _bound.Keys.ToList())
        {
            var bound = _bound[id];
            if (bound.Bundle == null) { Clear(id); continue; }
            Release(bound);
            Build(bound, log: false);
        }
    }

}

/// <summary>Handles parent deactivation and destruction even when the rig cannot tick.</summary>
internal sealed class TailPhysicsLifetime : MonoBehaviour
{
    internal int BundleId;
    private void OnDisable()
    {
        TailPhysics.Expressions(gameObject)?.Reset();
        TailPhysics.Suspend(BundleId);
    }
    private void OnDestroy() => TailPhysics.Clear(BundleId);
}
