using System;
using System.Collections.Generic;
using HarmonyLib;
using MagicaCloth2;
using UnityEngine;

namespace ValheimFurryProject;

static partial class HairAndHelmetFix
{
    internal sealed class HairClothState
    {
        internal List<ColliderComponent>? Colliders;
        internal GameObject? Item;
    }

    internal sealed class HairEquipState
    {
        internal Humanoid Host = null!;
        internal HairClothState Cloth = null!;
        internal Vector3 Offset;
        internal Dictionary<Transform, Transform> Proxies = null!;
        internal Dictionary<string, Transform> OriginalBones = null!;
        internal List<ColliderComponent> OriginalColliders = null!;
    }

    [HarmonyPatch(typeof(VisEquipment), nameof(VisEquipment.SetHairEquipped))]
    internal static class HairEquipPatch
    {
        internal static void Prefix(VisEquipment __instance, int __0, out HairEquipState? __state)
        {
            __state = null;
            if (__0 == 0 || __0 == __instance.m_currentHairItemHash || Haircuts.Find(__0) != null) return;
            var controller = __instance.GetComponent<SpeciesController>();
            if (controller == null || !SpeciesManager.IsBeast(controller.CurrentSpecies)) return;
            var host = controller.VFPPlayer;
            if (host == null || host.m_visEquipment != __instance || !BeastBodyPatch.IsBundleReadyFor(host)) return;

            // SetupCloth вызывает ReplaceTransform и запускает сборку до записи m_hairItemInstance.
            // Подменяем ссылки только на время надевания волос, не меняя общие коллекции экипировки.
            var cloth = host.GetComponent<BeastBodyRig>().HairCloth;
            cloth.Colliders ??= CreateHairColliders(__instance, host);
            var offset = ReadOffsets(host, controller).Hair;
            var proxies = BuildProxyMap(__instance, host, GROUP_HAIR, offset);
            var bones = new Dictionary<string, Transform>(__instance.m_boneMap);
            foreach (var pair in proxies) bones[pair.Key.name] = pair.Value;
            __state = new HairEquipState
            {
                Host = host, Cloth = cloth, Offset = offset, Proxies = proxies,
                OriginalBones = __instance.m_boneMap, OriginalColliders = __instance.m_clothColliders
            };
            __instance.m_boneMap = bones;
            __instance.m_clothColliders = cloth.Colliders;
        }

        internal static void Postfix(VisEquipment __instance, bool __result)
        {
            if (!__result || Haircuts.Find(__instance.m_currentHairItemHash) is not { } style ||
                __instance.m_hairItemInstance == null) return;
            // К этому моменту AttachItem уже закончил подмену костей активных рендереров.
            if (__instance.m_hairItemInstance.GetComponentInChildren<SkinnedMeshRenderer>(true) is { } mane)
                mane.gameObject.SetActive(true);
            var controller = __instance.GetComponent<SpeciesController>();
            if (controller == null || controller.VFPPlayer is not { } host || host.m_visEquipment != __instance) return;
            // AzuEPI отключает VisEquipment после первого кадра, а игра обновляет цвет до смены волос.
            __instance.UpdateColors();
            if (!BeastBodyPatch.IsBundleReadyFor(host)) return;
            EquipmentVisibility.Refresh(host, true);
            SyncHaircut(host, controller, style, ReadOffsets(host, controller).Hair);
        }

        internal static void Finalizer(VisEquipment __instance, HairEquipState? __state, bool __result, Exception? __exception)
        {
            if (__state == null) return;
            __instance.m_boneMap = __state.OriginalBones;
            __instance.m_clothColliders = __state.OriginalColliders;
            if (__exception != null || !__result || __instance.m_hairItemInstance == null) return;

            __state.Cloth.Item = __instance.m_hairItemInstance;
            ApplyGroupOffset(__instance, __state.Host, GROUP_HAIR, __state.Offset, __state.Proxies);
        }
    }

    private static void RefreshHairCloth(VisEquipment vis, BeastBodyRig rig, bool beast)
    {
        var item = vis.m_hairItemInstance;
        if (item == null || item.transform.parent != vis.m_bodyModel.transform.parent) return;
        var cloth = rig.HairCloth;
        bool bound = cloth.Item == item;
        if (beast ? bound && cloth.Colliders != null : !bound) return;
        if (item.GetComponentInChildren<MagicaCloth>(true) == null)
        {
            cloth.Item = beast ? item : null;
            return;
        }

        // При смене скелета готовая симуляция всё ещё хранит прежние кости и коллайдеры.
        // Пересоздаём только отображаемую причёску, включая её вариант под шлемом.
        int displayed = vis.m_currentHairItemHash;
        if (displayed == 0 || string.IsNullOrEmpty(VisItem.Name(displayed))) return;
        vis.SetHairEquipped(0);
        vis.SetHairEquipped(displayed);
        vis.UpdateLodgroup();
        vis.UpdateColors();
    }

    private static List<ColliderComponent> CreateHairColliders(VisEquipment vis, Humanoid host)
    {
        var colliders = new List<ColliderComponent>(vis.m_clothColliders.Count + 2);
        float scale = 1f;
        Transform? neck = null;
        // Длина участка Spine2 -> Neck задаёт масштаб торса в локальных единицах скелета.
        if (vis.m_boneMap.TryGetValue("Neck", out var sourceNeck) && sourceNeck != null)
        {
            neck = BeastBodyPatch.TryGetBundleBone(host, sourceNeck);
            if (neck != null && neck.localPosition.sqrMagnitude > 0f)
                scale = Ratio(neck.localPosition.magnitude, sourceNeck.localPosition.magnitude);
        }
        foreach (var source in vis.m_clothColliders)
        {
            if (source == null) continue;
            var parent = BeastBodyPatch.TryGetBundleBone(host, source.transform.parent);
            if (parent == null || source is not (MagicaCapsuleCollider or MagicaSphereCollider))
            {
                colliders.Add(source);
                continue;
            }

            var go = new GameObject("__VFPHair_" + source.name);
            go.SetActive(false);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = source.transform.localPosition * scale;
            go.transform.localRotation = source.transform.localRotation;
            go.transform.localScale = source.transform.localScale * scale;
            ColliderComponent copy;
            if (source is MagicaCapsuleCollider capsule)
            {
                var clone = go.AddComponent<MagicaCapsuleCollider>();
                clone.direction = capsule.direction;
                clone.reverseDirection = capsule.reverseDirection;
                clone.radiusSeparation = capsule.radiusSeparation;
                clone.alignedOnCenter = capsule.alignedOnCenter;
                copy = clone;
            }
            else copy = go.AddComponent<MagicaSphereCollider>();
            copy.center = source.center;
            copy.SetSize(source.GetSize());
            copy.symmetryMode = source.symmetryMode;
            if (source.symmetryTarget != null)
                copy.symmetryTarget = BeastBodyPatch.TryGetBundleBone(host, source.symmetryTarget) ?? source.symmetryTarget;
            copy.enabled = source.enabled;
            go.SetActive(source.gameObject.activeSelf);
            colliders.Add(copy);
        }
        var head = vis.m_boneMap.TryGetValue("Head", out var sourceHead)
            ? BeastBodyPatch.TryGetBundleBone(host, sourceHead) : null;
        if (neck != null && head != null && head.parent == neck && head.localPosition.sqrMagnitude > 0f)
            AddNeckColliders(colliders, neck, head);
        else
            Plugin.Log.LogWarning("[HairAndHelmetFix] Missing Neck -> Head segment. Keeping the available body colliders.");
        return colliders;
    }

    private static void AddNeckColliders(List<ColliderComponent> colliders, Transform neck, Transform head)
    {
        // Единица размера коллайдера равна длине шеи. У Magica Cloth длина капсулы включает оба полушария.
        var span = head.localPosition;
        float length = span.magnitude;
        const float radius = .85f;
        var shaft = new GameObject("__VFPHair_Neck");
        shaft.SetActive(false);
        shaft.transform.SetParent(neck, false);
        shaft.transform.localPosition = span * .5f;
        shaft.transform.localRotation = Quaternion.FromToRotation(Vector3.up, span.normalized);
        shaft.transform.localScale = Vector3.one * length;
        var capsule = shaft.AddComponent<MagicaCapsuleCollider>();
        capsule.direction = MagicaCapsuleCollider.Direction.Y;
        capsule.alignedOnCenter = true;
        capsule.SetSize(new Vector3(radius, radius, 1f + 2f * radius));
        shaft.SetActive(true);
        colliders.Add(capsule);

        // У FemaleDigitigrade ось X головы направлена к затылку. Сфера перекрывает капсулу при повороте.
        var nape = new GameObject("__VFPHair_Nape");
        nape.SetActive(false);
        nape.transform.SetParent(head, false);
        nape.transform.localPosition = new Vector3(.25f, .75f, 0f) * length;
        nape.transform.localScale = Vector3.one * length;
        var sphere = nape.AddComponent<MagicaSphereCollider>();
        sphere.SetSize(1f);
        nape.SetActive(true);
        colliders.Add(sphere);
    }
}
