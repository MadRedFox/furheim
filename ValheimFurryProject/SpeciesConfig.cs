using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace ValheimFurryProject;

internal static class SpeciesConfig
{
#if THUNDERSTORE
    internal static readonly bool EnableDevMenu = false;
#else
    internal static readonly bool EnableDevMenu = true;
#endif

    public const string DefaultSpecies = RaceIdentity.Human;
    private static readonly Dictionary<string, string> _legacy = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, ConfigEntry<bool>> _hideArmor = new(StringComparer.Ordinal);
    private static ConfigFile _config = null!;
    private static ConfigFile _legacyConfig = null!;
    private static ConfigEntry<bool> _allowChange = null!, _racialFeatures = null!;

    internal static bool AllowSpeciesChange => _allowChange.Value;
    internal static bool EnableRacialFeatures => _racialFeatures.Value;

    public static void Init(ConfigFile config)
    {
        // Читаем старые настройки отдельно, чтобы при просмотре списка персонажей
        // не добавлять в конфигурацию пустые записи для каждого имени.
        _legacyConfig = new ConfigFile(config.ConfigFilePath, saveOnInit: false) { SaveOnConfigSet = false };
        _legacy.Clear();
        _config = config;
        _hideArmor.Clear();
        _allowChange = ServerRule("AllowSpeciesChanges", true, "furheim_cfg_allow_species_change");
        _racialFeatures = ServerRule("EnableRacialFeatures", false, "furheim_cfg_racial_features");
        _allowChange.SettingChanged += RefreshMenu;

        // Для синхронизации Jotunn проверяет сам тип атрибута, а не только его имя.
        ConfigEntry<bool> ServerRule(string key, bool initial, string description) =>
            config.Bind("Server", key, initial, new ConfigDescription(Loc.T(description), null,
                new global::ConfigurationManagerAttributes { IsAdminOnly = true }));
    }

    private static void RefreshMenu(object? sender, EventArgs args) => SpeciesMenu.RefreshIfOpen();

    private static ConfigEntry<bool> ArmorSetting(string playerName)
    {
        if (_hideArmor.TryGetValue(playerName, out var setting)) return setting;
        // Имя персонажа может содержать недопустимые для ключей BepInEx символы.
        string id = Uri.EscapeDataString(playerName).Replace("'", "%27");
        setting = _config.Bind("Character." + id, "HideArmor", false, Loc.F("furheim_cfg_hide_armor", playerName));
        setting.SettingChanged += RefreshMenu;
        _hideArmor.Add(playerName, setting);
        return setting;
    }

    internal static bool IsArmorHidden(string playerName) =>
        !string.IsNullOrEmpty(playerName) && ArmorSetting(playerName).Value;

    internal static void SetArmorHidden(string playerName, bool hidden)
    {
        if (string.IsNullOrEmpty(playerName))
        {
            Plugin.Log.LogWarning("[SpeciesConfig] Cannot change armor visibility without a character name.");
            return;
        }
        ArmorSetting(playerName).Value = hidden;
    }

    public static string GetSelectedSpecies(string playerName)
    {
        if (string.IsNullOrEmpty(playerName)) return DefaultSpecies;
        if (_legacy.TryGetValue(playerName, out var species)) return species;
        if (_legacyConfig == null) throw new InvalidOperationException("SpeciesConfig is not initialized.");

        try
        {
            species = _legacyConfig.Bind($"Species.{playerName}", $"{playerName}_Species", DefaultSpecies).Value;
        }
        catch (ArgumentException ex)
        {
            Plugin.Log.LogWarning($"[SpeciesConfig] Cannot import a legacy entry for '{playerName}': {ex.Message}");
            species = DefaultSpecies;
        }
        return _legacy[playerName] = CharacterRace.WireValue(species);
    }
}
