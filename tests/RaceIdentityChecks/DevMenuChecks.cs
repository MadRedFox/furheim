using System.Text;
using BepInEx.Configuration;
using UnityEngine;
using ValheimFurryProject;

internal static class DevMenuChecks
{
    internal static void Run(Action<bool, string> check, ConfigFile config)
    {
#if THUNDERSTORE
        check(!SpeciesConfig.EnableDevMenu, "Thunderstore build exposes the development menu.");
#else
        check(SpeciesConfig.EnableDevMenu, "Local build lost the development menu.");
#endif
        var player = new Player { m_beardItem = "Beard3", m_hairItem = "Hair11" };
        Player.m_localPlayer = player;
        var appearance = new DevAppearance(player);
        check(new BodyProportions(100, 0).Matches(default) &&
              BodyProportions.Decode("115,100").Matches(new(115, 100)) &&
              BodyProportions.Decode("90,-50").Matches(new(90, -50)), "Invalid body range or defaults.");
        foreach (string? bad in new string?[] { null, "", "0,0", "110,-51", "116,1", "100,101", "105,4,5", "abc", "Infinity" })
            check(BodyProportions.Decode(bad).Matches(default), "Accepted malformed proportions " + bad);
        check(!appearance.Changed(player), "Opening the editor changed the appearance.");
        appearance.Model = 1;
        appearance.Hair = "HairFurheim_Silverwind";
        appearance.HairColor = new Vector3(.125f, .5f, 1f);
        const string coat = "cat1_cheetah";
        check(appearance.ClearsBeard && appearance.Changed(player) && player.PublishedChanges == 0 &&
            player.GetPlayerModel() == 0 && player.GetHair() == "Hair11" && player.GetBeard() == "Beard3" &&
            player.GetHairColor() == Vector3.zero, "Draft editing affected the live player.");

        check(!DevNoon.Available, "Time control available without a world.");
        var env = EnvMan.instance = new EnvMan { m_debugTimeOfDay = true, m_debugTime = .8f };
        if (!SpeciesConfig.EnableDevMenu)
        {
            DevNoon.Toggle();
            check(!DevNoon.Available && env.m_debugTime == .8f, "Disabled noon command ran.");
            check(!SpeciesEquip.Set(player, coat, appearance) && player.PublishedChanges == 0 &&
                SpeciesEquip.Set(player, coat), "Disabled editor changed appearance or blocked normal species selection.");
            return;
        }
        ZNet.instance.Server = false;
        DevNoon.Toggle();
        check(!DevNoon.Available && env.m_debugTime == .8f, "A remote client could change time.");
        ZNet.instance.Server = true;
        check(DevNoon.Available && !DevNoon.Held, "A different time override was treated as noon.");
        DevNoon.Toggle();
        check(DevNoon.Held && env.m_debugTimeOfDay && env.m_debugTime == .5f, "Noon was not held.");
        DevNoon.Toggle();
        check(!DevNoon.Held && !env.m_debugTimeOfDay, "Resuming left the clock overridden.");

        var game = Game.instance;
        var proportions = new BodyProportions(110, 83);
        var original = game.GetPlayerProfile().m_playerData;
        check(!SpeciesEquip.Set(player, "fox", appearance, proportions), "Accepted an incompatible fitted haircut.");
        config.Entries["Server/AllowSpeciesChanges"].Value = false;
        check(!SpeciesEquip.Set(player, coat, appearance, proportions), "Appearance bypassed the species permission.");
        config.Entries["Server/AllowSpeciesChanges"].Value = true;
        player.View.Owner = false;
        check(!SpeciesEquip.Set(player, coat, appearance, proportions), "A non-owner could change the appearance.");
        player.View.Owner = true;
        game.Fail = true;
        check(!SpeciesEquip.Set(player, coat, appearance, proportions), "A failed appearance write was accepted.");
        game.Fail = false;
        game.Mismatch = true;
        check(!SpeciesEquip.Set(player, coat, appearance, proportions), "A bad appearance read-back was accepted.");
        game.Mismatch = false;
        check(!player.m_customData.ContainsKey(BodyProportions.Key) &&
            player.View.Data.GetString(BodyProportions.Key, "") == "", "Failed save exposed body changes.");
        check(ReferenceEquals(original, game.GetPlayerProfile().m_playerData) && player.PublishedChanges == 0 &&
            !CharacterRace.TryGet(player, out _) && player.GetPlayerModel() == 0 && player.GetBeard() == "Beard3" &&
            player.GetHair() == "Hair11" && player.GetHairColor() == Vector3.zero, "Appearance rollback failed.");

        string Saved() => Encoding.UTF8.GetString(game.Persisted);
        check(SpeciesEquip.Set(player, coat, appearance, proportions) && !appearance.Changed(player) &&
            Saved() == $"saved:{coat}|1|HairFurheim_Silverwind|BeardNone|{appearance.HairColor}|110,83" &&
            player.PublishedChanges == 4 && player.Controller.CurrentSpecies == coat,
            "Combined selection did not serialize and publish all fields.");
        check(player.m_customData[BodyProportions.Key] == "110,83" &&
              player.View.Data.GetString(BodyProportions.Key, "") == "110,83", "Body settings did not persist or replicate.");
        var remote = new Player();
        remote.View.Owner = false;
        remote.View.Data.Set(BodyProportions.Key, "110,83");
        remote.Controller.UpdateStates();
        check(remote.Controller.Proportions.Matches(proportions) && remote.View.Data.Writes == 1,
            "Remote client rewrote or discarded the body.");
        proportions = new BodyProportions(120, 0);
        check(!SpeciesEquip.Set(player, coat, appearance, proportions), "Invalid proportions passed save validation.");
        proportions = default;
        game.Mismatch = true;
        check(!SpeciesEquip.Set(player, coat, appearance, proportions) && player.m_customData[BodyProportions.Key] == "110,83",
            "Failed reset lost previous proportions.");
        game.Mismatch = false;
        check(SpeciesEquip.Set(player, coat, appearance, proportions) && !player.m_customData.ContainsKey(BodyProportions.Key) &&
            player.View.Data.GetString(BodyProportions.Key, "missing") == "", "Reset left stale proportions.");
        appearance.Model = 0;
        check(SpeciesEquip.Set(player, coat, appearance) && player.GetBeard() == "Beard3" &&
            player.GetHair() == "HairFurheim_Silverwind" && player.GetPlayerModel() == 0,
            "Switching back lost the stored fitted haircut or the original beard.");
        appearance.Hair = "Hair17";
        check(SpeciesEquip.Set(player, coat, appearance) && player.GetHair() == "Hair17" &&
            Saved().Contains("|Hair17|"), "A haircut-only edit was lost.");
        appearance.HairColor = new Vector3(1, 0, .25f);
        game.Mismatch = true;
        check(!SpeciesEquip.Set(player, coat, appearance) && player.GetHairColor() != appearance.HairColor,
            "Color-only read-back failure changed the player.");
        game.Mismatch = false;
        check(SpeciesEquip.Set(player, coat, appearance) && player.GetHairColor() == appearance.HairColor &&
            Saved().EndsWith(appearance.HairColor.ToString(), StringComparison.Ordinal), "Color-only edit was lost.");
        var legacy = Player.m_localPlayer = new Player();
        var legacyDraft = new DevAppearance(legacy) { Hair = "Hair11" };
        check(SpeciesEquip.Set(legacy, CharacterRace.GetEffective(legacy), legacyDraft) &&
            !CharacterRace.TryGet(legacy, out _) && Saved().StartsWith("saved:unconfirmed|", StringComparison.Ordinal),
            "Changing hair confirmed an implicit legacy species.");
    }
}
