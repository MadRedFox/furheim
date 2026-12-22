using BepInEx.Configuration;
using UnityEngine;
using ValheimFurryProject;

internal static class EquipmentVisibilityChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var config = new ConfigFile();
        EquipmentVisibility.Init(config);
        var local = new Player();
        Player.m_localPlayer = local;
        var vis = local.m_visEquipment;
        var hair = vis.m_hairItemInstance = new GameObject("Hair");
        var beard = vis.m_beardItemInstance = new GameObject("Beard");
        var helmet = vis.m_helmetItemInstance = new GameObject("Helmet");
        var chest = new GameObject("Chest");
        var pants = new GameObject("Pants");
        var cape = new GameObject("Cape");
        var belt = new GameObject("Belt");
        var trinket = new GameObject("Trinket");
        var hidden = new GameObject("Hidden by vanity");
        hidden.SetActive(false);
        vis.m_chestItemInstances.Add(chest);
        vis.m_legItemInstances.Add(pants);
        vis.m_legItemInstances.Add(hidden);
        vis.m_shoulderItemInstances.Add(cape);
        vis.m_utilityItemInstances.Add(belt);
        vis.m_trinketItemInstances.Add(trinket);
        EquipmentVisibility.Refresh(local, true);
        check(chest.activeSelf && helmet.activeSelf && !hidden.activeSelf, "Default fox changed armor visibility.");
        SpeciesConfig.SetArmorHidden(local.Name, true);
        EquipmentVisibility.Refresh(local, true);
        check(!chest.activeSelf && !pants.activeSelf && !cape.activeSelf && !belt.activeSelf && !trinket.activeSelf && !helmet.activeSelf,
            "Hide armor missed an equipped slot.");
        check(hair.activeSelf && beard.activeSelf, "Hide armor also hid hair or beard.");
        var replacement = new GameObject("Replacement");
        vis.m_chestItemInstances[0] = replacement;
        EquipmentVisibility.Refresh(local, true);
        check(chest.activeSelf && !replacement.activeSelf, "Armor replacement retained stale visibility.");
        var remote = new Player();
        var remoteHelmet = remote.m_visEquipment.m_helmetItemInstance = new GameObject("Remote helmet");
        EquipmentVisibility.Refresh(remote, true);
        check(remoteHelmet.activeSelf, "Local armor preference affected another player with the same name.");
        var preview = new Player { Name = "Inventory" };
        preview.gameObject.AddComponent<HairPreviewSource>().Source = local;
        var cloneHelmet = preview.m_visEquipment.m_helmetItemInstance = new GameObject("Preview helmet");
        EquipmentVisibility.Refresh(preview, true);
        check(!cloneHelmet.activeSelf, "Inventory preview did not use the owner's armor preference.");
        SpeciesConfig.SetArmorHidden(local.Name, false);
        config.Entries["Equipment/ShowHair"].Value = false;
        config.Entries["Equipment/ShowHelmet"].Value = false;
        EquipmentVisibility.Refresh(local, true);
        check(!helmet.activeSelf && !hair.activeSelf && beard.activeSelf, "Hair and helmet toggles affected beard.");
        check(replacement.activeSelf && pants.activeSelf && cape.activeSelf && belt.activeSelf && trinket.activeSelf && !hidden.activeSelf,
            "Unhiding armor restored an item hidden by another mod or omitted a visible item.");
        config.Entries["Equipment/ShowHair"].Value = true;
        config.Entries["Equipment/ShowBeard"].Value = false;
        EquipmentVisibility.Refresh(local, true);
        check(hair.activeSelf && !beard.activeSelf, "Beard toggle did not operate independently.");
        EquipmentVisibility.Refresh(local, false);
        EquipmentVisibility.Refresh(preview, false);
        check(helmet.activeSelf && hair.activeSelf && beard.activeSelf && cloneHelmet.activeSelf && !hidden.activeSelf,
            "Returning to Human did not restore only the items hidden by the mod.");
    }
}
