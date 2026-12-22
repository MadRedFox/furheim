using BepInEx.Bootstrap;
using UnityEngine;
using ValheimFurryProject;

internal static class InventoryPreviewChecks
{
    internal static void Run(Action<bool, string> check)
    {
        EquipmentVisibility.Init(new BepInEx.Configuration.ConfigFile());
        check(!AzuPreviewCompat.Prepare(), "Missing AzuEPI should skip the optional patch.");
        Chainloader.PluginInfos[Plugin.AzuEpiGuid] = new PluginInfo(new object());
        check(!AzuPreviewCompat.Prepare(), "Missing preview class was accepted.");
        Chainloader.PluginInfos[Plugin.AzuEpiGuid] = new PluginInfo(new InventoryPreviewChecksMarker());
        check(AzuPreviewCompat.Prepare() && AzuPreviewCompat.TargetMethod().GetParameters()
            .Select(p => p.ParameterType).SequenceEqual(new[] { typeof(Player), typeof(Player) }),
            "Could not resolve the exact AzuEPI player overload.");

        var local = new Player();
        Player.m_localPlayer = local;
        local.m_customData[RaceIdentity.Key] = "fox";
        var preview = new Player();
        preview.View.Valid = false;
        var remote = new Player();
        AzuPreviewCompat.Postfix(remote, preview, true);
        AzuPreviewCompat.Postfix(local, remote, true);
        AzuPreviewCompat.Postfix(local, local, true);
        check(BeastBodyPatch.Refreshes == 0, "Inventory patch approved a live destination or foreign source.");
        var previousRig = BeastBodyPatch._currentRig = local;
        AzuPreviewCompat.Postfix(local, preview, true);
        check(preview.Controller.CurrentSpecies == "fox" && preview.GetComponent<HairPreviewSource>()?.Source == local,
            "Inventory clone did not use the local player before ZDO replication.");
        check(BeastBodyPatch.Refreshes == 1 && HairAndHelmetFix.RefreshPatch.Refreshes == 1,
            "Inventory clone missed the full body or attachment update.");
        var helmet = preview.m_visEquipment.m_helmetItemInstance = new GameObject("Helmet");
        SpeciesConfig.SetArmorHidden(local.Name, true);
        AzuPreviewCompat.Postfix(local, preview, false);
        check(BeastBodyPatch.Refreshes == 1 && !helmet.activeSelf && BeastBodyPatch.ArmorVisibility == (preview, true),
            "An unchanged preview missed an armor toggle or forced a body refresh.");
        SpeciesConfig.SetArmorHidden(local.Name, false);
        AzuPreviewCompat.Postfix(local, preview, false);
        check(helmet.activeSelf && BeastBodyPatch.ArmorVisibility == (preview, false),
            "Preview missed an armor restore without an equipment change.");
        BeastBodyPatch.Ready = false;
        AzuPreviewCompat.Postfix(local, preview, false);
        check(BeastBodyPatch.Refreshes == 2 && HairAndHelmetFix.RefreshPatch.Refreshes == 2,
            "An unfinished preview skeleton was never retried.");
        BeastBodyPatch.Ready = true;
        int refreshes = BeastBodyPatch.Refreshes;
        local.m_customData[BodyProportions.Key] = "108,75";
        AzuPreviewCompat.Postfix(local, preview, false);
        refreshes++;
        check(preview.Controller.Proportions.Matches(new(108, 75)) && BeastBodyPatch.Refreshes == refreshes,
            "Body-only change left the inventory preview stale.");
        local.m_customData.Remove(BodyProportions.Key);
        AzuPreviewCompat.Postfix(local, preview, false);
        refreshes++;
        check(preview.Controller.Proportions.Matches(default) && BeastBodyPatch.Refreshes == refreshes,
            "Reset did not restore inventory preview proportions.");
        foreach (var (code, _, _) in SpeciesSelectionChecks.Coats.Skip(1))
        {
            local.m_customData[RaceIdentity.Key] = code;
            AzuPreviewCompat.Postfix(local, preview, false);
            refreshes++;
            check(preview.Controller.CurrentSpecies == code && BeastBodyPatch.Refreshes == refreshes &&
                HairAndHelmetFix.RefreshPatch.Refreshes == refreshes && preview.GetComponent<HairPreviewSource>()?.Source == local,
                $"Changing to '{code}' missed the body or hair refresh.");
        }
        SpeciesConfig.SetArmorHidden(local.Name, true);
        AzuPreviewCompat.Postfix(local, preview, false);
        check(!helmet.activeSelf && BeastBodyPatch.Refreshes == refreshes,
            "Cat 2 preview missed the armor toggle or reloaded an unchanged model.");
        SpeciesConfig.SetArmorHidden(local.Name, false);
        AzuPreviewCompat.Postfix(local, preview, false);
        check(helmet.activeSelf, "Cat 2 preview did not restore armor.");
        local.m_customData[RaceIdentity.Key] = RaceIdentity.Human;
        AzuPreviewCompat.Postfix(local, preview, false);
        check(preview.Controller.CurrentSpecies == RaceIdentity.Human && BeastBodyPatch.Refreshes == refreshes + 1,
            "Inventory clone retained Cat 2 after returning to Human.");
        BeastBodyPatch.Ready = false;
        AzuPreviewCompat.Postfix(local, preview, false);
        check(BeastBodyPatch.Refreshes == refreshes + 1, "Human preview tried to initialize a species skeleton.");
        check(preview.m_customData.Count == 0 && preview.View.Data.Writes == 0 && local.View.Data.Writes == 0,
            "Preview rendering touched a save or ZDO.");
        check(BeastBodyPatch._currentRig == previousRig && BeastBodyPatch.ForeignPreviewTarget == null,
            "Inventory clone retained the active rig or target.");
    }

    private sealed class InventoryPreviewChecksMarker { }
}

namespace BepInEx.Bootstrap
{
    internal sealed record PluginInfo(object Instance);
    internal static class Chainloader
    {
        internal static readonly Dictionary<string, PluginInfo> PluginInfos = new();
    }
}

namespace AzuEPI.Game.PlayerPreview
{
    internal static class VECloneSync
    {
        public static bool MirrorFrom(Player src, Player dst) => true;
        public static bool MirrorFrom(Humanoid src, Humanoid dst) => false;
    }
}

namespace ValheimFurryProject
{
    internal sealed class HairPreviewSource : MonoBehaviour { internal Player? Source; }
    internal static class BeastBodyPatch
    {
        private static readonly Sprite FoxIcon = new();
        private static readonly Sprite Fox2Icon = new();
        private static readonly Sprite CatIcon = new();
        private static readonly Sprite Cat2Icon = new();
        private static readonly Sprite WolfIcon = new();
        private static readonly Sprite DragonIcon = new();
        internal static IReadOnlyList<(string Code, Sprite? Icon, string Species)> Appearances { get; set; } =
        [
            ("fox", FoxIcon, "fox"), ("fox_polar", FoxIcon, "fox"), ("fox_black", FoxIcon, "fox"),
            ("fox2", Fox2Icon, "fox2"), ("fox2_red", Fox2Icon, "fox2"),
            ("fox2_polar", Fox2Icon, "fox2"), ("fox2_black", Fox2Icon, "fox2"),
            ("cat1", CatIcon, "cat1"), ("cat1_leopard", CatIcon, "cat1"),
            ("cat1_snow_leopard", CatIcon, "cat1"), ("cat1_panther", CatIcon, "cat1"),
            ("cat1_cheetah", CatIcon, "cat1"),
            ("cat2", Cat2Icon, "cat2"), ("cat2_tabby", Cat2Icon, "cat2"),
            ("cat2_calico", Cat2Icon, "cat2"), ("cat2_siamese", Cat2Icon, "cat2"),
            ("cat2_black", Cat2Icon, "cat2"), ("cat2_cheetah", Cat2Icon, "cat2"),
            ("deer", new Sprite(), "deer"),
            ("wolf", WolfIcon, "wolf"), ("wolf_jackal", WolfIcon, "wolf"),
            ("wolf_white", WolfIcon, "wolf"), ("wolf_desert", WolfIcon, "wolf"),
            ("wolf_painted", WolfIcon, "wolf"), ("wolf_maned", WolfIcon, "wolf"),
            ("dragon", DragonIcon, "dragon"), ("dragon_emerald", DragonIcon, "dragon"),
            ("dragon_crimson", DragonIcon, "dragon"), ("dragon_gold", DragonIcon, "dragon"),
            ("dragon_obsidian", DragonIcon, "dragon"), ("dragon_amethyst", DragonIcon, "dragon"),
            ("dragon_koi", DragonIcon, "dragon"), ("dragon_macaw", DragonIcon, "dragon"),
            ("dragon_aurora", DragonIcon, "dragon")
        ];
        internal static Humanoid? _currentRig, ForeignPreviewTarget;
        internal static (Humanoid? Host, bool Hidden) ArmorVisibility;
        internal static void RefreshArmorVisibility(Humanoid host, bool hideArmor) => ArmorVisibility = (host, hideArmor);
        internal static int Refreshes;
        internal static bool Ready = true;
        internal static bool IsBundleReadyFor(Humanoid host) => Ready;

        internal static void Postfix(SpeciesController controller)
        {
            if (controller.VFPPlayer != ForeignPreviewTarget) throw new Exception("Unexpected preview target.");
            _currentRig = controller.VFPPlayer;
            Refreshes++;
        }
    }
    internal static class HairAndHelmetFix
    {
        internal static class RefreshPatch
        {
            internal static int Refreshes;
            internal static void Postfix(SpeciesController controller) => Refreshes++;
        }
    }
}
