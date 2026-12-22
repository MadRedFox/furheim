using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace ValheimFurryProject;

[HarmonyPatch]
internal static class AzuPreviewCompat
{
    private static MethodInfo? _mirrorFrom;
    private static bool _missingControllerLogged;

    public static bool Prepare()
    {
        if (_mirrorFrom != null) return true;
        if (!Chainloader.PluginInfos.TryGetValue(Plugin.AzuEpiGuid, out var info)) return false;
        if (info.Instance == null)
        {
            Plugin.Log.LogWarning("[AzuPreviewCompat] AzuEPI could not be initialized. Skipping inventory preview.");
            return false;
        }

        var type = info.Instance.GetType().Assembly.GetType("AzuEPI.Game.PlayerPreview.VECloneSync");
        var method = type?.GetMethod("MirrorFrom",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.ExactBinding,
            binder: null, types: new[] { typeof(Player), typeof(Player) }, modifiers: null);
        if (method == null || method.ReturnType != typeof(bool) || method.ContainsGenericParameters)
        {
            Plugin.Log.LogWarning("[AzuPreviewCompat] Missing bool VECloneSync.MirrorFrom(Player, Player). " +
                "Skipping inventory preview for this AzuEPI version.");
            return false;
        }

        _mirrorFrom = method;
        Plugin.Log.LogInfo("[AzuPreviewCompat] Found AzuEPI inventory preview.");
        return true;
    }

    public static MethodBase TargetMethod() => _mirrorFrom!;

    [HarmonyPostfix]
    public static void Postfix(Player __0, Player __1, bool __result)
    {
        var local = Player.m_localPlayer;
        var preview = __1;
        if (local == null || !ReferenceEquals(local, __0) || preview == null ||
            ReferenceEquals(preview, local) || BeastBodyPatch.ForeignPreviewTarget != null) return;

        var controller = preview.GetComponent<SpeciesController>();
        if (controller == null)
        {
            if (!_missingControllerLogged)
            {
                _missingControllerLogged = true;
                Plugin.Log.LogWarning("[AzuPreviewCompat] AzuEPI preview has no species controller.");
            }
            return;
        }
        if (controller.m_nview != null && controller.m_nview.IsValid()) return;

        // AzuEPI проверяет экипировку, но не вид персонажа и не окрас.
        string species = CharacterRace.WireValue(CharacterRace.GetEffective(local));
        var proportions = SpeciesMenu.PreviewBody(local, BodyProportions.Read(local.m_customData));
        var source = preview.GetComponent<HairPreviewSource>();
        if (!__result && controller.CurrentSpecies == species && controller.Proportions.Matches(proportions) && source != null &&
            ReferenceEquals(source.Source, local))
        {
            if (species == RaceIdentity.Human) return;
            if (BeastBodyPatch.IsBundleReadyFor(preview))
            {
                EquipmentVisibility.Refresh(preview, true);
                return;
            }
        }

        if (source == null) source = preview.gameObject.AddComponent<HairPreviewSource>();
        source.Source = local;
        controller.Proportions = proportions;
        controller.ApplyForeignSpecies(species);

        var previousRig = BeastBodyPatch._currentRig;
        BeastBodyPatch.ForeignPreviewTarget = preview;
        try
        {
            BeastBodyPatch.Postfix(controller);
            HairAndHelmetFix.RefreshPatch.Postfix(controller);
        }
        finally
        {
            BeastBodyPatch.ForeignPreviewTarget = null;
            BeastBodyPatch._currentRig = previousRig;
        }
    }
}
