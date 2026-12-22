using System;
using System.Collections.Generic;
using System.Linq;

namespace ValheimFurryProject;

internal static class FurheimIds
{
    internal const string Guid = "ArcticFox.Furheim";
    internal const string Appearance = Guid + ".Appearance";
    internal const string Race = Guid + ".Race";
    internal const string Hair = Guid + ".Hair";
    internal const string Helmet = Guid + ".Helmet";
    internal const string Beard = Guid + ".Beard";
    internal const string Hairstyle = "HairFurheim_";

    internal const string LegacyGuid = "ValheimFurryProject";
    internal const string LegacyRace = LegacyGuid + ".Race";
    internal const string LegacyStyle = "HairVFP_";
    private const string LegacyPositions = LegacyGuid + ".Hair/";

    internal static string UpgradeStyle(string name) =>
        name.StartsWith(LegacyStyle, StringComparison.Ordinal)
            ? Hairstyle + name.Substring(LegacyStyle.Length) : name;

    internal static void UpgradeCharacter(IDictionary<string, string> data)
    {
        // Новая запись имеет приоритет, даже если это пустая строка для викинга.
        void Move(string oldKey, string newKey)
        {
            if (!data.TryGetValue(oldKey, out var value) || data.ContainsKey(newKey)) return;
            data.Add(newKey, value);
            data.Remove(oldKey);
        }

        Move(LegacyRace, Race);
        foreach (string key in data.Keys.Where(k => k.StartsWith(LegacyPositions, StringComparison.Ordinal)).ToArray())
        {
            var parts = key.Substring(LegacyPositions.Length).Split('/');
            if (parts.Length != 3 || (parts[1] != "0" && parts[1] != "1")) continue;
            Move(key, Hair + "/" + parts[0] + "/" + parts[1] + "/" + UpgradeStyle(parts[2]));
        }
    }
}
