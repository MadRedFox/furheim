using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace ValheimFurryProject;

internal sealed class EquipmentVisibility : MonoBehaviour
{
    private static ConfigEntry<bool> _showHair = null!, _showBeard = null!, _showHelmet = null!;
    private readonly HashSet<GameObject> _hidden = new();
    private readonly HashSet<GameObject> _wanted = new();
    private bool _armorHidden, _helmetHidden;
    internal static bool ShowHelmet => _showHelmet.Value;

    internal static void Init(ConfigFile config)
    {
        const string section = "Equipment";
        _showHair = config.Bind(section, "ShowHair", true, "Show hairstyles in animal form.");
        _showBeard = config.Bind(section, "ShowBeard", true, "Show beards in animal form.");
        _showHelmet = config.Bind(section, "ShowHelmet", true, "Show equipped helmets in animal form.");
    }

    internal static bool IsArmorHidden(Humanoid host)
    {
        var local = Player.m_localPlayer;
        return local != null && (host == local || host.GetComponent<HairPreviewSource>()?.Source == local)
            && SpeciesConfig.IsArmorHidden(SpeciesEquip.GetHumanoidPlayerName(local));
    }

    internal static void Refresh(Humanoid host, bool fox)
    {
        var state = host.GetComponent<EquipmentVisibility>();
        bool hideArmor = fox && IsArmorHidden(host);
        bool hideHelmet = fox && !ShowHelmet;
        bool changed = hideArmor != (state != null && state._armorHidden)
            || hideHelmet != (state != null && state._helmetHidden);
        if (!fox || (!hideArmor && !hideHelmet && _showHair.Value && _showBeard.Value))
        {
            if (state != null) state.Restore();
        }
        else
        {
            if (state == null) state = host.gameObject.AddComponent<EquipmentVisibility>();
            state._armorHidden = hideArmor;
            state._helmetHidden = hideHelmet;
            state.Apply(host.m_visEquipment, hideArmor);
        }
        // Новые рендереры проверяют фактическую видимость исходного предмета.
        if (fox && changed) BeastBodyPatch.RefreshArmorVisibility(host, hideArmor);
    }

    private void Apply(VisEquipment vis, bool hideArmor)
    {
        _wanted.Clear();
        if (hideArmor)
        {
            Include(vis.m_chestItemInstances);
            Include(vis.m_legItemInstances);
            Include(vis.m_shoulderItemInstances);
            Include(vis.m_utilityItemInstances);
            Include(vis.m_trinketItemInstances);
        }
        if (hideArmor || _helmetHidden) Include(vis.m_helmetItemInstance);
        if (!_showHair.Value) Include(vis.m_hairItemInstance);
        if (!_showBeard.Value) Include(vis.m_beardItemInstance);

        // Не включаем предметы, скрытые до нас игрой или модом на внешний вид.
        foreach (var item in _hidden)
            if (item != null && !_wanted.Contains(item)) item.SetActive(true);
        _hidden.RemoveWhere(item => item == null || !_wanted.Contains(item));
        foreach (var item in _wanted)
        {
            if (item == null || !item.activeSelf) continue;
            _hidden.Add(item);
            item.SetActive(false);
        }
    }

    private void Include(List<GameObject>? items)
    {
        if (items != null)
            foreach (var item in items) Include(item);
    }

    private void Include(GameObject? item)
    {
        if (item != null) _wanted.Add(item);
    }

    private void Restore()
    {
        foreach (var item in _hidden)
            if (item != null) item.SetActive(true);
        _armorHidden = _helmetHidden = false;
        _hidden.Clear();
        _wanted.Clear();
    }
}
