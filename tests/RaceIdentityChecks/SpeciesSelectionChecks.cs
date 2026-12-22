using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ValheimFurryProject;

internal static class SpeciesSelectionChecks
{
    internal static readonly (string Code, string Name, string Model)[] Coats =
    [
        ("fox", "Fox", "fox"),
        ("fox_polar", "Polar Fox", "fox"),
        ("fox_black", "Black Fox", "fox"),
        ("fox2", "Fox 2", "fox2"),
        ("fox2_red", "Red Fox", "fox2"),
        ("fox2_polar", "Polar Fox", "fox2"),
        ("fox2_black", "Black Fox", "fox2"),
        ("cat1", "Cat 1", "cat1"),
        ("cat1_leopard", "Leopard", "cat1"),
        ("cat1_snow_leopard", "Snow Leopard", "cat1"),
        ("cat1_panther", "Panther", "cat1"),
        ("cat1_cheetah", "Cheetah", "cat1"),
        ("cat2", "Cat", "cat2"),
        ("cat2_tabby", "Tabby", "cat2"),
        ("cat2_calico", "Calico", "cat2"),
        ("cat2_siamese", "Siamese", "cat2"),
        ("cat2_black", "Black Cat", "cat2"),
        ("cat2_cheetah", "Cheetah", "cat2"),
        ("deer", "Deer", "deer"),
        ("wolf", "Wolf", "wolf"),
        ("wolf_jackal", "Jackal", "wolf"),
        ("wolf_white", "White Wolf", "wolf"),
        ("wolf_desert", "Desert Wolf", "wolf"),
        ("wolf_painted", "African Wild Dog", "wolf"),
        ("wolf_maned", "Maned Wolf", "wolf"),
        ("dragon", "Dragon", "dragon"),
        ("dragon_emerald", "Emerald", "dragon"),
        ("dragon_crimson", "Crimson", "dragon"),
        ("dragon_gold", "Sun Gold", "dragon"),
        ("dragon_obsidian", "Obsidian", "dragon"),
        ("dragon_amethyst", "Amethyst", "dragon"),
        ("dragon_koi", "Koi", "dragon"),
        ("dragon_macaw", "Macaw", "dragon"),
        ("dragon_aurora", "Aurora", "dragon")
    ];

    private sealed class HairEdit : IDisposable
    {
        internal bool Restored;
        public void Dispose() => Restored = true;
    }

    internal static void Run(Action<bool, string> check)
    {
        var choices = SpeciesManager.SpeciesCodes;
        check(choices.SequenceEqual([RaceIdentity.Human, ..Coats.Select(c => c.Code)]),
            "Unexpected species catalog.");
        var models = Coats.Select(c => c.Model).Distinct().ToArray();
        check(models.Select(SpeciesManager.GetIcon).Distinct().Count() == models.Length,
            "Each model needs its own portrait.");
        foreach (var (code, _, model) in Coats)
            check(SpeciesManager.IsBeast(code) && SpeciesManager.GetIcon(code) != null &&
                SpeciesManager.GetIcon(code) == SpeciesManager.GetIcon(model), $"Wrong portrait for '{code}'.");
        foreach (string unknown in new[] { "future", "cat", "Cat 1", "cat1_F", "cat1_M", "CAT1", "leopard",
                     "cat1_panther_F", "cat1_panther_M", "cat2_F", "cat2_M", "cat2_serval", "serval",
                     "cat2_tabby_F", "cat2_black_M", "cat2_cheeTah", "cheetah",
                     "wolf_F", "wolf_M", "wolf_painted_M", "wolf_silver", "jackal",
                     "dragon_F", "dragon_M", "dragon_koi_F", "dragon_azure", "aurora" })
            check(!SpeciesManager.IsKnown(unknown) && SpeciesManager.GetIcon(unknown) == null &&
                SpeciesManager.GetDisplayName(unknown) == unknown &&
                SpeciesManager.GetDescription(unknown) == "furheim_race_unavailable" &&
                CharacterRace.WireValue(unknown) == RaceIdentity.Human, $"Unexpected alias for '{unknown}'.");
        check(choices.Select(SpeciesManager.GetDescription).Distinct().Count() == choices.Count,
            "Different appearances need separate descriptions.");
        foreach (string code in choices)
        {
            string next = SpeciesSelection.Step(choices, code, 1);
            check(next != code && SpeciesSelection.Step(choices, next, -1) == code,
                $"Selector did not wrap reversibly for '{code}'.");
        }
        check(SpeciesSelection.Step(choices, "unavailable", 1) == RaceIdentity.Human,
            "Unavailable species cannot return to Viking.");
        CheckNavigation(check);

        var data = new Dictionary<string, string> { ["other"] = "unchanged" };
        var hair = new HairEdit();
        try
        {
            using var save = new SpeciesSelection.PreviewSave(data, "fox_polar", new(115, 100)) { Hair = hair };
            check(data[RaceIdentity.Key] == "fox_polar", "Draft missing during serialization.");
            check(data[BodyProportions.Key] == "115,100", "Body missing during creation.");
            throw new IOException("Test failed character creation.");
        }
        catch (IOException)
        {
            check(hair.Restored && data.Count == 1 && data["other"] == "unchanged",
                "Failed creation leaked a draft or overwrote unrelated data.");
        }
        data[RaceIdentity.Key] = RaceIdentity.Human;
        using (new SpeciesSelection.PreviewSave(data, "fox"))
            check(data[RaceIdentity.Key] == "fox", "New draft ignored an existing preview key.");
        check(data[RaceIdentity.Key] == RaceIdentity.Human, "Saving a draft erased a confirmed Viking.");
        data[BodyProportions.Key] = "108,25";
        using (new SpeciesSelection.PreviewSave(data, RaceIdentity.Human, new(115, 100)))
            check(!data.ContainsKey(BodyProportions.Key), "Viking inherited a discarded body draft.");
        using (new SpeciesSelection.PreviewSave(data, "fox"))
            check(!data.ContainsKey(BodyProportions.Key), "Default proportions inherited stale preview data.");
        using (new SpeciesSelection.PreviewSave(data, "fox", new(90, -50)))
            check(data[BodyProportions.Key] == "90,-50", "Creation ignored the minimum size.");
        check(data[BodyProportions.Key] == "108,25", "Creation changed the preview's original proportions.");
        CheckTranslations(check);
        CheckAdditionalModel(check);
        CheckCurrentCatalog(check);
    }

    private static void CheckCurrentCatalog(Action<bool, string> check)
    {
        var original = BeastBodyPatch.Appearances;
        try
        {
            BeastBodyPatch.Appearances = original.Where(a => a.Species is "fox2" or "cat2" or "deer" or "wolf" or "dragon").ToArray();
            SpeciesManager.Init();
            check(SpeciesManager.SpeciesCodes.Count == 27 &&
                SpeciesManager.StepSpecies(RaceIdentity.Human, 1) == "fox2" &&
                SpeciesManager.StepSpecies("fox2_black", 1) == "cat2" &&
                SpeciesManager.StepSpecies("cat2_cheetah", 1) == "deer" &&
                !SpeciesManager.HasCoats("deer") && SpeciesManager.StepSpecies("deer", 1) == "wolf" &&
                SpeciesManager.StepCoat("wolf_maned", 1) == "wolf" &&
                SpeciesManager.StepSpecies("wolf_white", 1) == "dragon" &&
                SpeciesManager.StepCoat("dragon_aurora", 1) == "dragon" &&
                SpeciesManager.StepSpecies("dragon_koi", 1) == RaceIdentity.Human,
                "The current catalog must cycle through Viking, Fox 2, Cat 2, Deer, Wolf and Dragon.");
            foreach (var (code, _, species) in original)
            {
                bool active = species is "fox2" or "cat2" or "deer" or "wolf" or "dragon";
                check(SpeciesManager.IsKnown(code) == active &&
                    CharacterRace.WireValue(code) == (active ? code : RaceIdentity.Human),
                    $"Unexpected appearance after removing the original models for '{code}'.");
            }
        }
        finally
        {
            BeastBodyPatch.Appearances = original;
            SpeciesManager.Init();
        }
    }

    private static void CheckNavigation(Action<bool, string> check)
    {
        string[] models = [RaceIdentity.Human, "fox", "fox2", "cat1", "cat2", "deer", "wolf", "dragon"];
        foreach (var group in Coats.GroupBy(coat => coat.Model))
        {
            string[] codes = group.Select(coat => coat.Code).ToArray();
            foreach (string code in codes)
            {
                check(SpeciesManager.SpeciesFor(code) == group.Key && SpeciesManager.HasCoats(code) == (codes.Length > 1),
                    $"Unexpected coat selection for '{code}'.");
                foreach (int direction in new[] { -1, 1 })
                {
                    check(SpeciesManager.StepSpecies(code, direction) == SpeciesSelection.Step(models, group.Key, direction),
                        $"Species step from '{code}' did not select the next model's first coat.");
                    check(SpeciesManager.StepCoat(code, direction) == SpeciesSelection.Step(codes, code, direction),
                        $"Coat step from '{code}' skipped or left its model.");
                }
            }
        }
        check(SpeciesManager.StepSpecies(RaceIdentity.Human, 1) == "fox" &&
            SpeciesManager.StepSpecies(RaceIdentity.Human, -1) == "dragon", "Unexpected species step from Viking.");
        check(SpeciesManager.StepSpecies("unavailable", 1) == RaceIdentity.Human &&
            SpeciesManager.StepSpecies("unavailable", -1) == "dragon", "Unavailable species could not return to the catalog.");
        foreach (string code in new[] { RaceIdentity.Human, "unavailable" })
        {
            check(!SpeciesManager.HasCoats(code) && SpeciesManager.StepCoat(code, 1) == code &&
                SpeciesManager.StepCoat(code, -1) == code,
                $"Coat step changed '{code}' without a coat list.");
        }
    }

    private static void CheckAdditionalModel(Action<bool, string> check)
    {
        var original = BeastBodyPatch.Appearances;
        var codes = SpeciesManager.SpeciesCodes;
        var portrait = new UnityEngine.Sprite();
        try
        {
            BeastBodyPatch.Appearances = [..original, ("rigtest", portrait, "rigtest")];
            SpeciesManager.Init();
            check(SpeciesManager.SpeciesCodes.SequenceEqual([..codes, "rigtest"]),
                "Catalog order or Viking option lost.");
            check(SpeciesManager.IsBeast("rigtest") && !SpeciesManager.IsBeast("") &&
                CharacterRace.WireValue("rigtest") == "rigtest", "New model failed the replication boundary.");
            check(!SpeciesManager.HasCoats("rigtest") && SpeciesManager.StepSpecies("dragon", 1) == "rigtest" &&
                SpeciesManager.StepCoat("rigtest", 1) == "rigtest", "Single-coat model did not stay selectable.");
            check(SpeciesManager.GetIcon("rigtest") == portrait &&
                SpeciesManager.GetIcon("fox") == SpeciesManager.GetIcon("fox_polar") &&
                SpeciesManager.GetIcon("fox") != portrait && SpeciesManager.GetIcon("cat1") != portrait,
                "Incorrect portrait mapping.");
            check(SpeciesManager.GetDisplayName("rigtest") == "furheim_species_rigtest" &&
                SpeciesManager.GetDescription("rigtest") == "furheim_description_rigtest", "Incorrect translation keys.");

            BeastBodyPatch.Appearances = [..BeastBodyPatch.Appearances, ("fox_spotted", portrait, "rigtest")];
            SpeciesManager.Init();
            check(SpeciesManager.HasCoats("rigtest") && SpeciesManager.SpeciesFor("fox_spotted") == "rigtest" &&
                SpeciesManager.StepCoat("rigtest", 1) == "fox_spotted" &&
                SpeciesManager.StepCoat("fox_black", 1) == "fox", "Coat grouping used the name prefix instead of the model.");
        }
        finally
        {
            BeastBodyPatch.Appearances = original;
            SpeciesManager.Init();
        }
        check(CharacterRace.WireValue("rigtest") == RaceIdentity.Human &&
            SpeciesManager.StepSpecies("dragon", 1) == RaceIdentity.Human, "Stale species leaked after catalog reset.");
    }

    private static void CheckTranslations(Action<bool, string> check, [CallerFilePath] string file = "")
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "ValheimFurryProject"));
        var options = new JsonSerializerOptions { AllowDuplicateProperties = false };
        Dictionary<string, string> Read(string language) =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(root, "Translations", language + ".json")), options)!;
        static string[] Arguments(string value) =>
            Regex.Matches(value, @"\{\d+\}").Select(m => m.Value).Order().ToArray();
        var english = Read("English");
        string[] files = ["CharacterCreationRace.cs", "CharacterCreationRace.Hair.cs", "SpeciesMenu.cs", "SpeciesPanel.cs",
            "SpeciesMenu.Appearance.cs", "SpeciesMenu.Session.cs", "SpeciesMenuCommand.cs",
            "SpeciesManager.cs", "SpeciesConfig.cs", "Haircuts.cs"];
        var keys = files.SelectMany(name => Regex.Matches(File.ReadAllText(Path.Combine(root, name)),
            @"\bfurheim_[a-z0-9_]+[a-z0-9]\b").Select(m => m.Value))
            .Except([new SpeciesMenuCommand().Name]).Concat(
                SpeciesManager.SpeciesCodes.SelectMany(code => new[] {
                    SpeciesManager.GetDisplayName(code), SpeciesManager.GetDescription(code) }))
            .Concat(Coats.Select(c => SpeciesManager.GetCoatName(c.Code)));
        var differences = keys.ToHashSet();
        differences.SymmetricExceptWith(english.Keys);
        check(differences.Count == 0, "Missing or obsolete selector text: " + string.Join(", ", differences));
        check(english["furheim_hair_silverwind"] == "Silverwind", "Unexpected Huntress haircut label.");
        string[] crests = ["Ember", "Tide", "Bloom", "Tempest", "Obsidian", "Cascade",
            "Oracle", "Raider", "Seer", "Valkyrie", "Sovereign"];
        foreach (var crest in crests)
            check(english["furheim_hair_" + crest.ToLowerInvariant()] == crest, $"Unexpected dragon style {crest}.");
        foreach (var style in new[] { "Frost", "Forge", "Ember", "Fjord", "Copper", "Jarl" })
            check(english["furheim_hair_" + style.ToLowerInvariant()] == style, $"Unexpected male haircut label for {style}.");
        check(english["furheim_hair_servalbraid"] == "Serval (shoulder braid)" &&
            english["furheim_hair_servalshort"] == "Serval (short)" &&
            english["furheim_hair_servalback"] == "Serval (back braid)", "Unexpected Serval haircut labels.");
        check(english["furheim_coat"] == "Coat" && english["furheim_coat_fox"] == "Red Fox" && english["furheim_coat_fox2"] == "Winter" &&
            english["furheim_coat_cat1"] == "Huntress" && english["furheim_coat_cat2"] == "Serval" &&
            english["furheim_coat_deer"] == "Amber" && english["furheim_coat_wolf"] == "Silver" &&
            english["furheim_coat_dragon"] == "Azure",
            "Unexpected coat selector labels.");
        foreach (var (code, name, model) in Coats)
        {
            check(english["furheim_species_" + code] == name, $"Unexpected English name for '{code}'.");
            check(SpeciesManager.GetCoatName(code) == (code == model ? "furheim_coat_" : "furheim_species_") + code,
                $"Wrong coat label for '{code}'.");
        }
        foreach (string code in SpeciesManager.SpeciesCodes)
        {
            string suffix = code == RaceIdentity.Human ? "human" : code;
            check(SpeciesManager.GetDisplayName(code) == "furheim_species_" + suffix &&
                SpeciesManager.GetDescription(code) == "furheim_description_" + suffix,
                $"Wrong generated translation keys for '{code}'.");
        }
        var choices = SpeciesManager.SpeciesCodes;
        var species = choices.Select(SpeciesManager.SpeciesFor).Distinct().ToArray();
        foreach (string language in new[] { "English", "Russian", "French", "German", "Portuguese_Brazilian" })
        {
            var translated = language == "English" ? english : Read(language);
            check(translated.Count == english.Count && english.All(pair =>
                translated.TryGetValue(pair.Key, out var value) && !string.IsNullOrWhiteSpace(value) &&
                Arguments(pair.Value).SequenceEqual(Arguments(value))), $"Missing keys or placeholders in {language}.");
            check(crests.Select(s => translated["furheim_hair_" + s.ToLowerInvariant()]).Distinct().Count() == crests.Length,
                $"Duplicate dragon headstyle names in {language}.");
            foreach (var model in Coats.GroupBy(c => c.Model))
                check(model.Select(c => translated[SpeciesManager.GetCoatName(c.Code)]).Distinct().Count() == model.Count(),
                    $"Duplicate coat names for {model.Key} in {language}.");
            check(translated.Where(p => p.Key.StartsWith("furheim_hair_serval")).Select(p => p.Value).Distinct().Count() == 3,
                $"Missing or duplicate Serval haircut names in {language}.");
            string[] cat2Hair = ["servalbraid", "servalshort", "servalback", "moonlit", "wisp", "cobalt", "cirrus", "briar"];
            check(cat2Hair.Select(s => translated["furheim_hair_" + s]).Distinct().Count() == cat2Hair.Length,
                $"Missing or duplicate Cat 2 haircut names in {language}.");
            string[] fox2Hair = ["fox2braid", "fox2short", "fox2back", "moonlit", "wisp", "cobalt", "cirrus", "briar"];
            check(fox2Hair.Select(s => translated["furheim_hair_" + s]).Distinct().Count() == fox2Hair.Length,
                $"Missing or duplicate Fox 2 haircut names in {language}.");
            string[] deerHair = ["deerbraid", "deershort", "deerback", "moonlit", "wisp", "cobalt", "cirrus", "briar",
                "frost", "forge", "ember", "fjord", "copper", "jarl"];
            check(deerHair.Select(s => translated["furheim_hair_" + s]).Distinct().Count() == deerHair.Length &&
                deerHair.Take(3).All(s => translated["furheim_hair_" + s].StartsWith(translated["furheim_coat_deer"])),
                $"Missing or duplicate Amber haircut names in {language}.");
            var wolfHair = deerHair.Select(s => translated["furheim_hair_" + s.Replace("deer", "wolf")]).ToArray();
            check(wolfHair.Distinct().Count() == wolfHair.Length &&
                wolfHair.Take(3).All(s => s.StartsWith(translated["furheim_coat_wolf"])),
                $"Missing or duplicate Silver haircut names in {language}.");
            check(species.Select(code => translated[SpeciesManager.GetDisplayName(code)]).Distinct().Count() == species.Length &&
                choices.Select(code => translated[SpeciesManager.GetDescription(code)]).Distinct().Count() == choices.Count,
                $"Duplicate species names or descriptions in {language}.");
        }
    }
}
