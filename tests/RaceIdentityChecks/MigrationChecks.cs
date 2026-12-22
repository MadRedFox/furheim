using ValheimFurryProject;

internal static class MigrationChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var data = new Dictionary<string, string>
        {
            ["ValheimFurryProject.Race"] = "cat2_tabby",
            ["ValheimFurryProject.Hair/cat2_tabby/1/HairVFP_Moonlit"] = "1|0.5|2|-1",
            ["ValheimFurryProject.Hair/fox2/0/Hair2"] = "1|2|3|4",
            ["OtherMod.Hair/cat2/1/HairVFP_Moonlit"] = "other"
        };
        FurheimIds.UpgradeCharacter(data);
        check(data.Count == 4 && data["ArcticFox.Furheim.Race"] == "cat2_tabby" &&
            RaceIdentity.TryRead(data, out var race) && race == "cat2_tabby", "Lost saved coat.");
        check(HairPositionData.Read(data, HairPositionData.Key("cat2_tabby", 1, "HairFurheim_Moonlit"), default)
            .Equals(new HairPosition(.5f, 2, -1)), "Lost fitted style offsets.");
        check(data["ArcticFox.Furheim.Hair/fox2/0/Hair2"] == "1|2|3|4" &&
            data["OtherMod.Hair/cat2/1/HairVFP_Moonlit"] == "other", "Changed unrelated hair data.");
        data["ValheimFurryProject.Race"] = "wolf";
        data["ArcticFox.Furheim.Race"] = "";
        FurheimIds.UpgradeCharacter(data);
        check(RaceIdentity.TryRead(data, out race) && race == "", "Legacy choice replaced a confirmed Viking.");

        var dir = Directory.CreateTempSubdirectory("furheim-config-");
        try
        {
            string FileIn(string name) => Path.Combine(dir.FullName, name);
            string current = FileIn("ArcticFox.Furheim.cfg");
            string offsets = FileIn("ArcticFox.Furheim_offsets.cfg");
            check(!LegacySettings.Import(current) && !File.Exists(current), "Created settings on a fresh install.");
            string previous = FileIn("ValheimFurryProject.cfg");
            const string legacy = """
                [UI]
                OpenMenuShortcut = F7
                [ServerRules]
                AllowSpeciesChange = false
                [Appearance.Fox%20Test]
                HideArmor = true
                [Fox Animations]
                UseCat2VelvetWalk = false
                [HairOffsets]
                CurrentHair = cat2_1_HairVFP_Cobalt
                X = -12.5
                [TailPhysics - Dynamic Bone tail chain]
                InertAtTip = 81
                [Development]
                DevSkinDirectory = D:\My files\A=B
                [Species.Fox]
                Fox_Species = wolf_white
                """;
            File.WriteAllText(previous, legacy);
            check(LegacySettings.Import(current) && File.ReadAllText(previous) == legacy,
                "Import did not preserve the old settings file.");
            string text = File.ReadAllText(current).ReplaceLineEndings("\n");
            foreach (string pair in new[] { "[Controls]\nMenuShortcut = F7", "[Server]\nAllowSpeciesChanges = false",
                "[Character.Fox%20Test]\nHideArmor = true", "[Movement]\nUseVelvetWalk = false",
                "[Hair position]\nHairstyle = cat2_1_HairFurheim_Cobalt\nForward = -12.5",
                "[Tail motion]\nInertAtTip = 81", "[Skin testing]\nTextureDirectory = D:\\My files\\A=B",
                "[Species.Fox]\nFox_Species = wolf_white" })
                check(text.Contains(pair), "Missing migrated setting " + pair);
            File.WriteAllText(current, "keep");
            check(!LegacySettings.Import(current) && File.ReadAllText(current) == "keep", "Overwrote current settings.");
            File.WriteAllText(FileIn("ValheimFurryProject_offsets.cfg"),
                "[Hair]\ncat2_HairVFP_Cobalt_Y = 33\n[Helmet]\ncat2_HelmetIron_Z = 7");
            check(LegacySettings.Import(offsets, true) &&
                File.ReadAllText(offsets).ReplaceLineEndings("\n") ==
                "[Hair]\ncat2_HairFurheim_Cobalt_Y = 33\n[Helmet]\ncat2_HelmetIron_Z = 7\n", "Lost offsets.");
        }
        finally { dir.Delete(true); }
    }
}
