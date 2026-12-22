using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ValheimFurryProject;

internal static class LegacySettings
{
    internal static bool Import(string destination, bool offsets = false)
    {
        if (File.Exists(destination)) return false;
        string directory = Path.GetDirectoryName(destination) ?? ".";
        string source = Path.Combine(directory, FurheimIds.LegacyGuid + (offsets ? "_offsets.cfg" : ".cfg"));
        if (!File.Exists(source)) return false;

        // Записываем только целый файл. Исходная конфигурация остаётся для отката.
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var lines = File.ReadAllLines(source, new UTF8Encoding(false, true));
            File.WriteAllLines(temp, Convert(lines, directory, offsets), new UTF8Encoding(false));
            File.Move(temp, destination);
        }
        finally { File.Delete(temp); }
        return true;
    }

    private static IEnumerable<string> Convert(string[] lines, string directory, bool offsets)
    {
        string section = "";
        bool hasVelvet = lines.Any(line => line.Split('=')[0].Trim() == "UseVelvetWalk");
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            if (line[0] == '[' && line[line.Length - 1] == ']')
            {
                section = line.Substring(1, line.Length - 2);
                if (!offsets) section = section switch
                {
                    "UI" => "Controls",
                    "ServerRules" => "Server",
                    "HairVisibility" => "Equipment",
                    "HairOffsets" => "Hair position",
                    "HelmetOffsets" => "Helmet position",
                    "Fox Animations" => "Movement",
                    "CapePhysics" => "Capes",
                    "Development" => "Skin testing",
                    "TailPhysics" => "Body physics",
                    "TailPhysics - Dynamic Bone tail chain" => "Tail motion",
                    "TailPhysics - Dynamic Bone ear chains" => "Ear motion",
                    "TailPhysics - Dynamic Bone wing chains" => "Wing motion",
                    _ when section.StartsWith("Appearance.", StringComparison.Ordinal) =>
                        "Character." + section.Substring("Appearance.".Length),
                    _ => section
                };
                yield return "[" + section + "]";
                continue;
            }

            int split = line.IndexOf('=');
            if (split < 1) throw new InvalidDataException($"Invalid setting in [{section}].");
            string key = line.Substring(0, split).TrimEnd();
            string value = line.Substring(split + 1).TrimStart();
            if (offsets)
            {
                if (section == "Hair") key = key.Replace("_" + FurheimIds.LegacyStyle, "_" + FurheimIds.Hairstyle);
            }
            else
            {
                if (section == "Movement" && key == "UseCat2VelvetWalk" && hasVelvet) continue;
                if (section == "Hair position" && key == "CurrentHair")
                    value = value.Replace("_" + FurheimIds.LegacyStyle, "_" + FurheimIds.Hairstyle);
                if (section == "Skin testing" && key == "DevSkinDirectory" &&
                    string.Equals(value, Path.Combine(directory, FurheimIds.LegacyGuid, "DevTextures"), StringComparison.OrdinalIgnoreCase)
                    && !Directory.Exists(value))
                    value = Path.Combine(directory, FurheimIds.Guid, "DevTextures");

                key = (section, key) switch
                {
                    ("Controls", "OpenMenuShortcut") => "MenuShortcut",
                    ("Server", "AllowSpeciesChange") => "AllowSpeciesChanges",
                    ("Movement", "UseCat2VelvetWalk") => "UseVelvetWalk",
                    ("Hair position", "CurrentHair") => "Hairstyle",
                    ("Helmet position", "CurrentHelmet") => "Helmet",
                    ("Hair position" or "Helmet position", "X") => "Forward",
                    ("Hair position" or "Helmet position", "Y") => "Up",
                    ("Hair position" or "Helmet position", "Z") => "Right",
                    ("Skin testing", "EnableDevSkinOverrides") => "EnableSkinOverrides",
                    ("Skin testing", "RefreshDevSkinsShortcut") => "ReloadShortcut",
                    ("Skin testing", "DevSkinDirectory") => "TextureDirectory",
                    _ => key
                };
            }
            yield return key + " = " + value;
        }
    }
}
