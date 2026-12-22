using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;

namespace ValheimFurryProject;

/// <summary>
/// On player death, Valheim spawns a separate <see cref="Ragdoll"/> prefab
/// (with its own human-body SMRs and its own joint-constrained physics
/// skeleton) and disables the Player's own visuals.  The live
/// <see cref="BeastBodyRig"/>'s parallel-skeleton bundle is parented under
/// <c>Player(Clone)</c> — invisible to that flow — and would otherwise
/// freeze in pose at the place of death.
///
/// This patch instantiates a fresh copy of the dying character's species
/// bundle as a child of the spawned ragdoll, pairs bundle bones to ragdoll
/// bones by name, and drives them every <c>LateUpdate</c> via the same
/// world-space retargeting math the live rig uses.  Result: the corpse the
/// player walks past after dying is a beast that physics-flops with the
/// ragdoll's joint chain, not a frozen statue.
///
/// We hook <see cref="Humanoid.OnRagdollCreated"/> rather than
/// <see cref="Player.OnDeath"/> + a <see cref="Ragdoll.Setup"/> postfix
/// because OnRagdollCreated is the one place that hands us BOTH the dying
/// source AND the spawned ragdoll in the same call, virtual on Humanoid so
/// it fires for any humanoid death (local + remote in MP).  No static
/// "pending source" capture between two patches needed.
/// </summary>
[HarmonyPatch(typeof(Humanoid), nameof(Humanoid.OnRagdollCreated))]
static class BeastRagdollPatch
{
    [HarmonyPostfix]
    public static void Postfix(Humanoid __instance, Ragdoll ragdoll)
    {
        if (__instance == null || ragdoll == null) return;

        try
        {
            var rig = __instance.GetComponent<BeastBodyRig>();
            if (rig == null || !rig.HideHumanBodyBundle || !rig.SkeletonReady) return;
            string? variantKey = rig.ActiveBundleVariantKey;
            if (string.IsNullOrEmpty(variantKey))
            {
                Plugin.Log.LogInfo(
                    $"[BeastRagdollPatch] No active bundle variant on '{__instance.name}' — skipping ragdoll bundle.");
                return;
            }

            if (!BeastBodyPatch.TryGetVariantAssets(variantKey!, out var prefab, out var skin)
                || prefab == null || skin == null)
            {
                Plugin.Log.LogWarning(
                    $"[BeastRagdollPatch] No variant asset registered for key '{variantKey}'.");
                return;
            }

            BuildBundleOnRagdoll(ragdoll, prefab, skin, variantKey!, __instance.m_visEquipment, rig.Proportions);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"[BeastRagdollPatch] Postfix threw: {ex}");
        }
    }

    // ── Setup ────────────────────────────────────────────────────────────

    /// <summary>
    /// Mirror of <c>BeastBodyPatch.SetupBundleSkeleton</c> retargeted onto
    /// the Ragdoll skeleton.  Differences from the live setup:
    ///
    /// <list type="bullet">
    /// <item>Game-side bones come from <c>ragdollRoot</c> walk, not
    /// <c>Visual</c> under Player(Clone).  The Ragdoll prefab's bone
    /// hierarchy is rooted directly under the prefab GameObject.</item>
    /// <item>Reference material for shader swap comes from
    /// <c>ragdoll.m_mainModel.sharedMaterial</c> instead of
    /// <c>vfpPlayer.m_visEquipment.m_bodyModel.sharedMaterial</c>.</item>
    /// <item>No <see cref="BundleVariant"/>-key bookkeeping: the ragdoll
    /// is single-shot.  No species switches happen on a corpse.</item>
    /// <item>No Camera.onPreRender body-blank or per-host diagnostic flag bag.</item>
    /// </list>
    /// </summary>
    private static void BuildBundleOnRagdoll(
        Ragdoll ragdollComp,
        GameObject prefab, Texture2D skin,
        string variantKey, VisEquipment equipment, BodyProportions proportions)
    {
        Transform ragdollRoot = ragdollComp.transform;
        GameObject ragdoll    = ragdollComp.gameObject;

        // ── ORDER MATTERS ──
        // Сохраняем кости до создания модели, иначе поиск по имени может
        // сопоставить кость модели с ней самой вместо кости тела.

        // 1. Capture the ragdoll skeleton's bones + bind-pose world rotations.
        //    Bind rotations: same math as BeastBodyPatch.SetupBundleSkeleton:
        //      bone_lwm_at_bind_now = SMR.localToWorldMatrix * bindpose[i].inverse
        //    Bindposes can't lie — they encode the true bind-time pose used by
        //    the skinning math, even when Transform-derived rotations have been
        //    contaminated by Animator default-clip sampling.
        var ragdollBindRot   = BuildBindRotMap(ragdollRoot, suffixStrip: null);
        var ragdollBoneByName = new Dictionary<string, Transform>();
        foreach (var t in ragdollRoot.GetComponentsInChildren<Transform>(true))
        {
            // First-found wins (skeleton roots aren't expected to have
            // duplicate bone names — but stay defensive).
            if (!ragdollBoneByName.ContainsKey(t.name))
                ragdollBoneByName[t.name] = t;
        }

        var originalRenderers = ragdollRoot.GetComponentsInChildren<Renderer>(true);

        // 3. Instantiate bundle prefab as child of ragdoll.
        //    Local transform reset to identity so the bundle root sits at
        //    the ragdoll origin (matches BeastBodyPatch.SetupBundleSkeleton).
        var bundleInstance = UnityEngine.Object.Instantiate(prefab, ragdollRoot);
        bundleInstance.name = "furheim_ragdoll_bundle";
        bundleInstance.transform.localPosition = Vector3.zero;
        bundleInstance.transform.localRotation = Quaternion.identity;
        bundleInstance.transform.localScale    = Vector3.one;

        // 4. Disable bundle Animator — we drive bones manually via SyncBones.
        var bundleAnimator = bundleInstance.GetComponentInChildren<Animator>(true);
        if (bundleAnimator != null) bundleAnimator.enabled = false;

        var body = bundleInstance.GetComponentInChildren<SkinnedMeshRenderer>(true);
        if (!proportions.Matches(default)) BodyMorph.Apply(bundleInstance.transform, body, proportions);
        var main = ragdollComp.m_mainModel;
        if (main != null) body.gameObject.layer = main.gameObject.layer;

        // 6. Build bundle bone bind-pose world rotations.
        var suffix         = new Regex(@"(_\d+)?(\.\d+)?$");
        var bundleBindRot  = BuildBindRotMap(bundleInstance.transform, suffixStrip: suffix);

        // 7. Build BonePair[] by walking bundle bones and matching ragdoll
        //    bones by name (suffix-stripped, with _→. fallback for Blender
        //    underscore convention vs game dot convention).  Lookup goes
        //    through the dict captured in step 1, NOT a fresh FindExact —
        //    so the search scope is the ragdoll skeleton only, even though
        //    the bundle is now a sibling-subtree under ragdollRoot.
        var pairs   = new List<BeastBodyPatch.BonePair>();
        var bundleTransforms = body.rootBone.GetComponentsInChildren<Transform>(true);
        int matched = 0, missed = 0;
        foreach (Transform bundleBone in bundleTransforms)
        {
            string clean   = suffix.Replace(bundleBone.name, "");
            string dotName = clean.Replace('_', '.');

            if (!ragdollBoneByName.TryGetValue(clean, out var ragdollBone)
                && !ragdollBoneByName.TryGetValue(dotName, out ragdollBone))
            {
                missed++;
                continue;
            }

            Quaternion gameRest;
            if (!ragdollBindRot.TryGetValue(ragdollBone.name, out gameRest))
                gameRest = ragdollBone.rotation;
            Quaternion bundleRest;
            if (!bundleBindRot.TryGetValue(clean, out bundleRest))
                bundleRest = bundleBone.rotation;

            pairs.Add(new BeastBodyPatch.BonePair
            {
                Game             = ragdollBone,
                Bundle           = bundleBone,
                GameRestWorldInv = Quaternion.Inverse(gameRest),
                BundleRestWorld  = bundleRest,
            });
            matched++;
        }

        // 8. Find the Hips pair index for root-position sync.  Without this
        //    the bundle stays welded to ragdoll origin while the ragdoll
        //    Hips rigidbody flies away under physics — beast doesn't follow.
        int hipsIdx = -1;
        for (int i = 0; i < pairs.Count; i++)
        {
            if (pairs[i].Game != null && pairs[i].Game.name == "Hips")
            {
                hipsIdx = i;
                break;
            }
        }

        if (hipsIdx < 0)
        {
            UnityEngine.Object.Destroy(bundleInstance);
            Plugin.Log.LogWarning("[BeastRagdollPatch] No matching Hips bone. Keeping the original ragdoll.");
            return;
        }

        // 9. Attach the rig MonoBehaviour.  Unity GC-collects it (and tears
        //    the bundle down) when the ragdoll is destroyed — TTL expiry,
        //    looter-induced cleanup, scene unload.  No explicit destroy
        //    hook needed.
        var ragdollRig = ragdoll.AddComponent<BeastRagdollRig>();
        ragdollRig.BundleInstance = bundleInstance;
        ragdollRig.BonePairs      = pairs.ToArray();
        ragdollRig.HipsPairIndex  = hipsIdx;
        var template = main != null && main.sharedMaterial != null ? main.sharedMaterial : body.sharedMaterial;
        ragdollRig.BodyMaterial = BeastBodyPatch.CreateBodyMaterial(template, skin);
        body.sharedMaterial = ragdollRig.BodyMaterial;
        ragdollRig.Fur = BeastBodyPatch.BindFur(prefab.name, body, skin);
        foreach (var renderer in originalRenderers)
            if (renderer != null) renderer.enabled = false;

        if (Haircuts.Find(equipment.m_currentHairItemHash) != null)
        {
            var head = pairs.Find(pair => pair.Game.name == "Head").Bundle;
            if (head != null) ragdollRig.Braid = HairAndHelmetFix.CopyHaircutToRagdoll(equipment, head, prefab.name);
        }

        // Capture rest poses now; the first tick seeds the already-posed corpse.
        TailPhysics.BindToBundle(bundleInstance, prefab.name, variantKey[variantKey.Length - 1]);

        Plugin.Log.LogInfo(
            $"[BeastRagdollPatch] Mounted bundle '{variantKey}' on ragdoll: " +
            $"{matched} bone pairs, {missed} unmatched bundle bones (ears/tail are OK to miss), " +
            $"hipsIdx={hipsIdx}.");
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    /// <summary>
    /// Walk every SMR under <paramref name="root"/> and collect each bone's
    /// bind-pose world rotation via <c>SMR.localToWorld * bindpose.inverse</c>.
    /// First-found wins on bone-name collision (multiple SMRs typically agree).
    /// If <paramref name="suffixStrip"/> is provided, keys are normalised by
    /// stripping the Blender <c>_N</c> / <c>.NNN</c> suffix so bundle keys
    /// align with vanilla bone names.
    /// </summary>
    private static Dictionary<string, Quaternion> BuildBindRotMap(
        Transform root, Regex? suffixStrip)
    {
        var map = new Dictionary<string, Quaternion>();
        if (root == null) return map;

        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var smr in smrs)
        {
            if (smr == null || smr.sharedMesh == null || smr.bones == null) continue;
            var bps = smr.sharedMesh.bindposes;
            if (bps == null || bps.Length != smr.bones.Length) continue;

            Matrix4x4 smrLwm = smr.localToWorldMatrix;
            for (int i = 0; i < smr.bones.Length; i++)
            {
                var b = smr.bones[i];
                if (b == null) continue;
                string key = (suffixStrip != null) ? suffixStrip.Replace(b.name, "") : b.name;
                if (map.ContainsKey(key)) continue;

                Matrix4x4 boneBindLwm = smrLwm * bps[i].inverse;
                map[key] = boneBindLwm.rotation;
            }
        }
        return map;
    }
}

/// <summary>
/// Drives a bundle skeleton parented under a <see cref="Ragdoll"/> GameObject
/// from the ragdoll's physics-driven bones every <c>LateUpdate</c>.
///
/// <para>Architecturally analogous to <see cref="BeastBodyRig"/>, but
/// stripped: no host m_dead gating (ragdolls don't respawn), no per-host
/// flag bag and no body-blank cooperation. Tail and ear physics are stepped
/// after the ragdoll skeleton is retargeted.</para>
///
/// <para>Bundle is parented under the Ragdoll prefab root (which is itself
/// stationary — physics happens at the individual bone rigidbodies).  Bundle
/// Hips_1 follows the ragdoll Hips rigidbody by world-position copy each
/// frame; child bones inherit that translation and apply the retargeted
/// rotation.</para>
///
/// <para>OnDestroy fires when Unity destroys the ragdoll GameObject (TTL
/// expiry, scene unload, looter cleanup).  Bundle is a child so it would
/// die anyway, but explicit cleanup is cheap insurance against ordering
/// surprises.</para>
/// </summary>
internal sealed class BeastRagdollRig : MonoBehaviour
{
    public GameObject?                BundleInstance;
    public BeastBodyPatch.BonePair[]? BonePairs;
    public int                        HipsPairIndex = -1;
    public Material?                  BodyMaterial;
    internal HybridFur.Binding? Fur;
    internal FittedBraid? Braid;

    private void LateUpdate()
    {
        if (BonePairs == null) return;

        // World-space rotation retargeting — identical math to
        // BeastBodyPatch.SyncBones.  Axis-frame differences between game
        // and bundle skeletons cancel because we never touch local-space.
        for (int i = 0; i < BonePairs.Length; i++)
        {
            ref var pair = ref BonePairs[i];
            if (pair.Game == null || pair.Bundle == null) continue;
            pair.Bundle.rotation = pair.Game.rotation
                                 * pair.GameRestWorldInv
                                 * pair.BundleRestWorld;
        }

        // Root-position sync: copy ragdoll Hips world position onto bundle
        // Hips_1 so the beast follows the falling body.  The live-player
        // path uses delta-from-bind in Player(Clone)-local space because
        // the player root translates with the character; the ragdoll root
        // is stationary (only its rigidbodies move), so a direct world
        // copy works without bind bookkeeping.
        if (HipsPairIndex >= 0 && HipsPairIndex < BonePairs.Length)
        {
            ref var hips = ref BonePairs[HipsPairIndex];
            if (hips.Game != null && hips.Bundle != null)
                hips.Bundle.position = hips.Game.position;
        }

        TailPhysics.Tick(BundleInstance);
        if (Braid != null) Braid.Tick();
        Fur?.Sync(false);
    }

    private void OnDestroy()
    {
        Fur = null;
        if (BodyMaterial != null) UnityEngine.Object.Destroy(BodyMaterial);
        if (BundleInstance != null)
        {
            TailPhysics.Clear(BundleInstance);
            UnityEngine.Object.Destroy(BundleInstance);
            BundleInstance = null;
        }
    }
}
