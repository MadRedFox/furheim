using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ValheimFurryProject;

internal static class SpeciesManager
{
    internal static IReadOnlyList<string> SpeciesCodes { get; private set; } = new[] { RaceIdentity.Human };
    private static readonly Dictionary<string, (string Species, Sprite? Icon)> Entries = new(System.StringComparer.Ordinal);
    private static readonly Dictionary<string, List<string>> Coats = new(System.StringComparer.Ordinal);
    private static readonly List<string> Species = new();

    public static void Init()
    {
        var appearances = BeastBodyPatch.Appearances;
        if (appearances.Count == 0) throw new InvalidDataException("Load species.bundle before initializing species.");
        var choices = new List<string> { RaceIdentity.Human };
        Entries.Clear();
        Coats.Clear();
        Species.Clear();
        Species.Add(RaceIdentity.Human);
        foreach (var (code, icon, species) in appearances)
        {
            // Группу задаёт префаб из каталога. Имена видов и окрасов могут содержать подчёркивания.
            if (!Coats.TryGetValue(species, out var colors))
            {
                if (species != code) throw new InvalidDataException($"Missing primary coat for {species}.");
                Species.Add(species);
                colors = new List<string>();
                Coats.Add(species, colors);
            }
            colors.Add(code);
            Entries.Add(code, (species, icon));
            choices.Add(code);
        }
        SpeciesCodes = choices.AsReadOnly();
    }

    internal static bool IsBeast(string? code) => code != null && Entries.ContainsKey(code);
    public static bool IsKnown(string? code) => code == RaceIdentity.Human || IsBeast(code);
    public static Sprite? GetIcon(string code) => Entries.TryGetValue(code, out var entry) ? entry.Icon : null;

    internal static string SpeciesFor(string code) => Entries.TryGetValue(code, out var entry) ? entry.Species : code;
    internal static bool HasCoats(string code) =>
        Coats.TryGetValue(SpeciesFor(code), out var colors) && colors.Count > 1;
    internal static string StepSpecies(string code, int direction) =>
        SpeciesSelection.Step(Species, SpeciesFor(code), direction);
    internal static string StepCoat(string code, int direction) =>
        Coats.TryGetValue(SpeciesFor(code), out var colors) ? SpeciesSelection.Step(colors, code, direction) : code;

    internal static string GetCoatName(string code) => code switch
    {
        "fox" => Loc.T("furheim_coat_fox"),
        "fox2" => Loc.T("furheim_coat_fox2"),
        "cat1" => Loc.T("furheim_coat_cat1"),
        "cat2" => Loc.T("furheim_coat_cat2"),
        "deer" => Loc.T("furheim_coat_deer"),
        "wolf" => Loc.T("furheim_coat_wolf"),
        "dragon" => Loc.T("furheim_coat_dragon"),
        _ => GetDisplayName(code)
    };

    public static string GetDisplayName(string code) => code switch
    {
        RaceIdentity.Human => Loc.T("furheim_species_human"),
        _ when IsBeast(code) => Loc.T("furheim_species_" + code),
        _ => code
    };

    public static string GetDescription(string code) => Loc.T(code switch
    {
        RaceIdentity.Human => "furheim_description_human",
        _ when IsBeast(code) => "furheim_description_" + code,
        _ => "furheim_race_unavailable"
    });
}
