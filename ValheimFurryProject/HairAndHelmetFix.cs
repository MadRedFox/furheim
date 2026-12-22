using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

static partial class HairAndHelmetFix
{

    internal static ConfigEntry<string> CurrentHair   = null!;
    internal static ConfigEntry<float>  HairX         = null!;
    internal static ConfigEntry<float>  HairY         = null!;
    internal static ConfigEntry<float>  HairZ         = null!;

    internal static ConfigEntry<string> CurrentHelmet = null!;
    internal static ConfigEntry<float>  HelmX         = null!;
    internal static ConfigEntry<float>  HelmY         = null!;
    internal static ConfigEntry<float>  HelmZ         = null!;

    static ConfigFile _database = null!;
    static readonly Dictionary<string, ConfigEntry<float>> _dbCache = new();

    static string _lastHelmetKey = "";
    static Player? _hairOwner;
    static string _characterHairKey = "";

    static bool _syncing;

    internal static void Init(ConfigFile cfg)
    {

        string dir   = Path.GetDirectoryName(cfg.ConfigFilePath) ?? ".";
        string dbPath = Path.Combine(dir, FurheimIds.Guid + "_offsets.cfg");
        LegacySettings.Import(dbPath, offsets: true);
        _database = new ConfigFile(dbPath, true);

        const string HO = "Hair position";
        CurrentHair = cfg.Bind(HO, "Hairstyle", "",
            "Current coat, body and hairstyle. Adjustments in a world save with this character.");
        HairX = cfg.Bind(HO, "Forward", 0f, ForwardHint);
        HairY = cfg.Bind(HO, "Up", 0f, UpHint);
        HairZ = cfg.Bind(HO, "Right", 0f, RightHint);

        const string HE = "Helmet position";
        CurrentHelmet = cfg.Bind(HE, "Helmet", "",
            "Equipped helmet and coat. Adjustments save in " + FurheimIds.Guid + "_offsets.cfg.");
        HelmX = cfg.Bind(HE, "Forward", 0f, ForwardHint);
        HelmY = cfg.Bind(HE, "Up", 0f, UpHint);
        HelmZ = cfg.Bind(HE, "Right", 0f, RightHint);

        HairX.SettingChanged += (_, _) => MirrorMainToDb(GROUP_HAIR,   "X", HairX.Value);
        HairY.SettingChanged += (_, _) => MirrorMainToDb(GROUP_HAIR,   "Y", HairY.Value);
        HairZ.SettingChanged += (_, _) => MirrorMainToDb(GROUP_HAIR,   "Z", HairZ.Value);
        HelmX.SettingChanged += (_, _) => MirrorMainToDb(GROUP_HELMET, "X", HelmX.Value);
        HelmY.SettingChanged += (_, _) => MirrorMainToDb(GROUP_HELMET, "Y", HelmY.Value);
        HelmZ.SettingChanged += (_, _) => MirrorMainToDb(GROUP_HELMET, "Z", HelmZ.Value);

    }

    private const string ForwardHint = "Positive moves forward, negative moves back. 10000 equals one game unit.";
    private const string UpHint = "Positive moves up, negative moves down. 10000 equals one game unit.";
    private const string RightHint = "Positive moves right, negative moves left. 10000 equals one game unit.";

    const string GROUP_HAIR   = "hair";
    const string GROUP_BEARD  = "beard";
    const string GROUP_HELMET = "helmet";

    static (GameObject? instance, int itemHash)[] GroupItems(VisEquipment vis, string groupId) =>
        groupId == GROUP_HAIR
            ? new (GameObject?, int)[] { (vis.m_hairItemInstance, vis.m_currentHairItemHash) }
            : groupId == GROUP_BEARD
            ? new (GameObject?, int)[] { (vis.m_beardItemInstance, vis.m_currentBeardItemHash) }
            : new (GameObject?, int)[] { (vis.m_helmetItemInstance, vis.m_currentHelmetItemHash) };

    static ConfigEntry<float> Db(string section, string compositeKey, string axis)
    {
        string cacheKey = section + "/" + compositeKey + "_" + axis;
        if (!_dbCache.TryGetValue(cacheKey, out var entry))
        {
            string description = axis switch
            {
                "X" => ForwardHint,
                "Y" => UpHint,
                "Z" => RightHint,
                _   => "Divide by 10000 for in-game units."
            };
            entry = _database.Bind(section, compositeKey + "_" + axis, 0f, description);
            _dbCache[cacheKey] = entry;
        }
        return entry;
    }

    static void MirrorMainToDb(string groupId, string axis, float value)
    {
        if (_syncing) return;
        if (groupId == GROUP_HAIR)
        {
            SaveLocalHairEdit();
            return;
        }
        string key = _lastHelmetKey;
        if (string.IsNullOrEmpty(key)) return;
        Db("Helmet", key, axis).Value = value;
    }

    static void SyncHelmetKey(string newKey)
    {
        string lastKey = _lastHelmetKey;
        if (newKey == lastKey) return;

        float x = 0f, y = 0f, z = 0f;

        _syncing = true;
        try
        {
            const string section = "Helmet";

            if (!string.IsNullOrEmpty(lastKey))
            {
                Db(section, lastKey, "X").Value = HelmX.Value;
                Db(section, lastKey, "Y").Value = HelmY.Value;
                Db(section, lastKey, "Z").Value = HelmZ.Value;
            }

            if (!string.IsNullOrEmpty(newKey))
            {
                x = Db(section, newKey, "X").Value;
                y = Db(section, newKey, "Y").Value;
                z = Db(section, newKey, "Z").Value;
            }

            HelmX.Value = x;
            HelmY.Value = y;
            HelmZ.Value = z;
            CurrentHelmet.Value = newKey;
            _lastHelmetKey = newKey;
        }
        finally
        {
            _syncing = false;
        }

    }

    static (Vector3 hair, Vector3 helm) UpdateLocalOffsets(Humanoid vfpPlayer, SpeciesController controller)
    {

        string species = controller.CurrentSpecies;
        var vis = vfpPlayer.m_visEquipment;
        string hairItem = vis != null ? VisItem.Name(vis.m_hairItem)   : "";
        string helmItem = vis != null ? VisItem.Name(vis.m_currentHelmetItemHash) : "";

        string helmKey = (!string.IsNullOrEmpty(species) && !string.IsNullOrEmpty(helmItem))
            ? species + "_" + helmItem : "";

        if (vfpPlayer is Player player) SyncLocalHair(player, species, hairItem);
        SyncHelmetKey(helmKey);

        var hair = new Vector3(HairX.Value, HairY.Value, HairZ.Value) / 10000f;
        var helm = new Vector3(HelmX.Value, HelmY.Value, HelmZ.Value) / 10000f;
        return (hair, helm);
    }

    static readonly Dictionary<string, Transform> _proxies = new();
    static readonly Dictionary<Transform, AttachmentProxy> _proxyFrames = new();
    static readonly Dictionary<Transform, RigidAttachment> _rigidAttachments = new();

    static readonly HashSet<int> _loggedItems = new();

    static readonly Dictionary<Transform, Vector3> _lastAppliedOffset = new();

    [HarmonyPatch(typeof(SpeciesController), nameof(SpeciesController.UpdateStates))]
    internal static class RefreshPatch
    {

        [HarmonyPriority(Priority.Last)]
        internal static void Postfix(SpeciesController __instance)
        {
            if (__instance == null) return;

            var vfpPlayer = __instance.VFPPlayer;
            if (vfpPlayer == null) return;

            var vis = vfpPlayer.m_visEquipment;
            if (vis == null || vis.m_bodyModel == null) return;

            PruneDead();

            bool beast = SpeciesManager.IsBeast(__instance.CurrentSpecies);
            var rig = vfpPlayer.GetComponent<BeastBodyRig>();
            bool beastActive = beast && BeastBodyPatch.IsBundleReadyFor(vfpPlayer);
            if (vfpPlayer == BeastBodyPatch.ForeignPreviewTarget) ArmorFixPatch.RefreshPreviewHair(vis);
            var haircut = Haircuts.Find(vis.m_currentHairItemHash);
            if (haircut == null && rig != null) RefreshHairCloth(vis, rig, beastActive);
            EquipmentVisibility.Refresh(vfpPlayer, beast);

            if (beastActive)
            {
                var (hairOffset, helmOffset, beardOffset) = ReadOffsets(vfpPlayer, __instance);
                if (vfpPlayer == Player.m_localPlayer)
                    OffsetSync.Push(vfpPlayer, hairOffset, helmOffset, beardOffset);
                if (haircut != null) SyncHaircut(vfpPlayer, __instance, haircut, hairOffset);
                else ApplyGroupOffset(vis, vfpPlayer, GROUP_HAIR, hairOffset);
                ApplyGroupOffset(vis, vfpPlayer, GROUP_BEARD,  beardOffset);
                // Подогнанные шлемы уже привязаны к голове зверя и не используют поправки викинга.
                if (rig == null || !rig.Armor.HasHelmet)
                    ApplyGroupOffset(vis, vfpPlayer, GROUP_HELMET, helmOffset);
            }
            else
            {
                if (haircut != null) SyncHaircut(vfpPlayer, __instance, haircut, Vector3.zero);
                if (vfpPlayer == Player.m_localPlayer)
                {
                    _hairOwner = null;
                    _characterHairKey = "";
                    SyncHelmetKey("");
                }
                RestoreHost(vis, vfpPlayer);
            }

        }
    }

    private static void SyncHaircut(Humanoid host, SpeciesController controller, Haircuts.Style style, Vector3 offset)
    {
        var vis = host.m_visEquipment;
        var item = vis.m_hairItemInstance;
        if (item == null) return;
        var mane = item.GetComponentInChildren<Renderer>(true);
        if (mane == null)
        {
            Plugin.Log.LogError($"[Haircuts] Missing {style.Asset} renderer.");
            return;
        }
        // Вид может прийти позже волос из сети или от окна инвентаря. Сохраняем выбор,
        // но показываем причёску только на подходящей модели после загрузки скелета.
        if (!style.CanWear(controller.CurrentSpecies, vis.GetModelIndex()) ||
            !BeastBodyPatch.IsBundleReadyFor(host) || !vis.m_boneMap.TryGetValue("Head", out var head) ||
            BeastBodyPatch.TryGetBundleBone(host, head) is not { } target)
        {
            if (mane.enabled && item.TryGetComponent<FittedBraid>(out var previous)) previous.Suspend();
            mane.enabled = false;
            return;
        }
        var proxy = GetOrUpdateProxy(host, head, target, GROUP_HAIR, offset, head);
        if (item.transform.parent != proxy)
        {
            item.transform.SetParent(proxy, false);
            item.transform.localPosition = Vector3.zero;
            item.transform.localRotation = Quaternion.identity;
            item.transform.localScale = Vector3.one;
        }
        if (mane is SkinnedMeshRenderer)
        {
            if (!item.TryGetComponent<FittedBraid>(out var braid)) braid = item.AddComponent<FittedBraid>();
            braid.Bind(target);
        }
        mane.gameObject.layer = vis.m_bodyModel.gameObject.layer;
        mane.enabled = true;
    }

    static partial void SyncFittedBraid(Humanoid host)
    {
        var vis = host.m_visEquipment;
        if (vis == null || Haircuts.Find(vis.m_currentHairItemHash) == null) return;
        var item = vis.m_hairItemInstance;
        if (item != null && item.activeInHierarchy && item.TryGetComponent<FittedBraid>(out var braid))
            braid.Tick();
    }

    internal static FittedBraid? CopyHaircutToRagdoll(VisEquipment vis, Transform head, string prefab)
    {
        var style = Haircuts.Find(vis.m_currentHairItemHash);
        if (style == null || style.Item == null || prefab != style.Prefab || vis.GetModelIndex() != style.Model) return null;
        var item = vis.m_hairItemInstance;
        if (item == null || !item.activeSelf || !_proxyFrames.TryGetValue(item.transform.parent, out var frame)) return null;
        var source = item.GetComponentInChildren<Renderer>(true);
        if (source == null || !source.enabled) return null;
        // К моменту смерти игра уже могла отключить Visual. Связь с живым скелетом не переносим.
        var attach = UnityEngine.Object.Instantiate(style.Item.transform.Find("attach_skin"), head, false);
        attach.localPosition = frame.Offset;
        var copy = attach.GetComponentInChildren<Renderer>(true);
        copy.gameObject.SetActive(true);
        copy.gameObject.layer = source.gameObject.layer;
        copy.enabled = true;
        var colors = new MaterialPropertyBlock();
        source.GetPropertyBlock(colors);
        copy.SetPropertyBlock(colors);
        if (copy is not SkinnedMeshRenderer) return null;
        var braid = attach.gameObject.AddComponent<FittedBraid>();
        braid.Bind(head);
        return braid;
    }

    [HarmonyPatch(typeof(SpeciesController), nameof(SpeciesController.SpeciesMenuPreview))]
    internal static class RefreshMenuPreviewPatch
    {
        [HarmonyPriority(Priority.Last)]
        static void Postfix(SpeciesController __instance)
            => RefreshPatch.Postfix(__instance);
    }

    private static (Vector3 Hair, Vector3 Helm, Vector3 Beard) ReadOffsets(Humanoid host, SpeciesController controller)
    {
        var vis = host.m_visEquipment;
        string species = controller.CurrentSpecies;
        if (host == Player.m_localPlayer)
        {
            var (hair, helm) = UpdateLocalOffsets(host, controller);
            return (hair, helm, ToVector(ReadHairDefault(species, VisItem.Name(vis.m_hairItem))) / 10000f);
        }

        bool menu = FejdStartup.instance != null && ReferenceEquals(FejdStartup.instance.GetPreviewPlayer(), host);
        var source = host.GetComponent<HairPreviewSource>()?.Source;
        if (!menu && source == null)
            return (OffsetSync.ReadHair(host), OffsetSync.ReadHelm(host), OffsetSync.ReadBeard(host));

        if (source == null) source = (Player)host;
        string style = VisItem.Name(vis.m_hairItem);
        int model = vis.GetModelIndex();
        var baseline = ReadHairDefault(species, style);
        var position = ReadCharacterHair(source, species, model, style, baseline);
        if (menu) position = CharacterCreationRace.GetHairDraft(source, species, model, style, position);
        var helmet = ReadDefault("Helmet", species, VisItem.Name(vis.m_currentHelmetItemHash));
        return (ToVector(position) / 10000f, ToVector(helmet) / 10000f, ToVector(baseline) / 10000f);
    }

    static void ApplyGroupOffset(VisEquipment vis, Humanoid host, string groupId, Vector3 offset,
        Dictionary<Transform, Transform>? proxyMap = null)
    {
        Transform visual = vis.m_bodyModel.transform.parent;
        var items = GroupItems(vis, groupId);

        foreach (var (item, itemHash) in items)
        {
            if (item == null) continue;
            var t = item.transform;

            if (t.parent == visual)
            {

                proxyMap ??= BuildProxyMap(vis, host, groupId, offset);
                int patched = 0;
                foreach (var smr in item.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (PatchSmrBones(smr, proxyMap)) patched++;
                LogItemOnce(groupId, item, itemHash, offset,
                    $"skinned, {patched} renderer(s) bound to attachment proxies");
            }
            else
            {

                Vector3 local  = ApplyRigidOffset(host, t, offset);
                LogItemOnce(groupId, item, itemHash, offset,
                    $"attached to '{(t.parent != null ? t.parent.name : "<none>")}', moved by local ({local.x:F5}, {local.y:F5}, {local.z:F5})");
            }
        }
    }

    static Dictionary<Transform, Transform> BuildProxyMap(VisEquipment vis, Humanoid host, string groupId, Vector3 offset)
    {
        var map = new Dictionary<Transform, Transform>();
        var bodyBones = vis.m_bodyModel.bones;
        if (bodyBones == null) return map;

        bool hair = groupId == GROUP_HAIR;
        var head = hair ? System.Array.Find(bodyBones, bone => bone != null && bone.name == "Head") : null;
        for (int i = 0; i < bodyBones.Length; i++)
        {
            var bone = bodyBones[i];
            if (bone == null) continue;
            if (bone.name is not ("Head" or "Jaw") && !(hair && IsLongHairBone(bone.name))) continue;
            var target = BeastBodyPatch.TryGetBundleBone(host, bone) ?? bone;
            map[bone] = GetOrUpdateProxy(host, bone, target, groupId, offset, head);
        }
        return map;
    }

    // У длинных причёсок есть веса вплоть до плеч и рук, даже если нет симуляции ткани.
    private static bool IsLongHairBone(string name) => name is "Neck" or "Spine" or "Spine1" or "Spine2"
        or "LeftShoulder" or "RightShoulder" or "LeftArm" or "RightArm" or "LeftHandThumb1" or "RightHandThumb1";

    static Vector3 ApplyAttachOffset(Transform item, Vector3 offset)
    {

        Vector3 local = offset;
        var joint = item.parent;
        if (joint != null)
        {
            local = Quaternion.Inverse(joint.localRotation) * offset;
            Vector3 s = joint.localScale;
            local = new Vector3(
                s.x != 0f ? local.x / s.x : 0f,
                s.y != 0f ? local.y / s.y : 0f,
                s.z != 0f ? local.z / s.z : 0f);
        }

        _lastAppliedOffset.TryGetValue(item, out var prev);
        item.localPosition += local - prev;
        _lastAppliedOffset[item] = local;
        return local;
    }

    static void LogItemOnce(string groupId, GameObject item, int itemHash, Vector3 offset, string how)
    {
        if (_loggedItems.Count > 512) _loggedItems.Clear();
        if (!_loggedItems.Add(item.GetInstanceID())) return;

        int meshRenderers    = item.GetComponentsInChildren<MeshRenderer>(true).Length;
        int skinnedRenderers = item.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length;
        Plugin.Log.LogInfo(
            $"[HairAndHelmetFix] {groupId} item '{VisItem.Name(itemHash)}' at '{GetFullPath(item.transform)}' " +
            $"({meshRenderers} mesh / {skinnedRenderers} skinned renderer(s)): {how}.  " +
            $"Offset now ({offset.x * 10000f:0.##}, {offset.y * 10000f:0.##}, {offset.z * 10000f:0.##}) in config units.");
    }

    static string GetFullPath(Transform t)
    {
        if (t == null) return "<null>";
        var parts = new List<string>();
        for (var cur = t; cur != null; cur = cur.parent) parts.Add(cur.name);
        parts.Reverse();
        return "/" + string.Join("/", parts);
    }

    static bool PatchSmrBones(SkinnedMeshRenderer smr, Dictionary<Transform, Transform> proxyMap)
    {
        // Magica Cloth меняет длину массива при переключении сетки. Сохраняем его служебные кости.
        var bones = smr.bones;
        bool changed = false;
        bool bound = false;
        for (int i = 0; i < bones.Length; i++)
        {
            var bone = bones[i];
            if (bone == null) continue;
            if (_proxyFrames.TryGetValue(bone, out var frame)) bone = frame.GameBone;
            if (bone != null && proxyMap.TryGetValue(bone, out var proxy))
            {
                bound = true;
                if (bones[i] == proxy) continue;
                bones[i] = proxy;
                changed = true;
            }
        }
        if (changed) smr.bones = bones;
        return bound;
    }

    static void RestoreHost(VisEquipment vis, Humanoid host)
    {
        if (_lastAppliedOffset.Count == 0 && _proxyFrames.Count == 0) return;

        foreach (var groupId in new[] { GROUP_HAIR, GROUP_BEARD, GROUP_HELMET })
        {
            foreach (var (item, itemHash) in GroupItems(vis, groupId))
            {
                if (item == null) continue;
                if (groupId == GROUP_HAIR && Haircuts.Find(itemHash) != null) continue;

                var t = item.transform;
                if (_rigidAttachments.TryGetValue(t, out var rigid))
                {
                    t.localPosition = rigid.Position;
                    t.localRotation = rigid.Rotation;
                    _rigidAttachments.Remove(t);
                    _lastAppliedOffset.Remove(t);
                }
                if (_lastAppliedOffset.TryGetValue(t, out var applied))
                {
                    t.localPosition -= applied;
                    _lastAppliedOffset.Remove(t);
                }

                foreach (var smr in item.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var bones = smr.bones;
                    bool changed = false;
                    for (int i = 0; i < bones.Length; i++)
                    {
                        if (bones[i] == null || !_proxyFrames.TryGetValue(bones[i], out var frame) || frame.Host != host) continue;
                        bones[i] = frame.GameBone;
                        changed = true;
                    }
                    if (changed) smr.bones = bones;
                }
            }
        }
    }

    static void PruneDead()
    {
        List<Transform>? deadTransforms = null;
        foreach (var kvp in _lastAppliedOffset)
            if (kvp.Key == null) (deadTransforms ??= new()).Add(kvp.Key!);
        if (deadTransforms != null)
            foreach (var k in deadTransforms)
            {
                _lastAppliedOffset.Remove(k);
                _rigidAttachments.Remove(k);
            }

        var deadProxies = new List<Transform>();
        foreach (var pair in _proxyFrames)
            if (pair.Key == null || pair.Value.Host == null || pair.Value.GameBone == null) deadProxies.Add(pair.Key!);
        foreach (var proxy in deadProxies) _proxyFrames.Remove(proxy);
        var deadProxyKeys = new List<string>();
        foreach (var pair in _proxies)
            if (pair.Value == null) deadProxyKeys.Add(pair.Key);
        foreach (var key in deadProxyKeys) _proxies.Remove(key);

    }
}
