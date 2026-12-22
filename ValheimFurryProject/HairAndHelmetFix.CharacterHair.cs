using UnityEngine;

namespace ValheimFurryProject;

static partial class HairAndHelmetFix
{
    internal static Vector3 ToVector(HairPosition value) => new(value.X, value.Y, value.Z);

    internal static HairPosition ReadHairDefault(string species, string hair) => ReadDefault("Hair", species, hair);

    private static HairPosition ReadDefault(string section, string species, string item)
    {
        if (string.IsNullOrEmpty(species) || string.IsNullOrEmpty(item)) return default;
        string key = species + "_" + item;

        bool save = _database.SaveOnConfigSet;
        _database.SaveOnConfigSet = false;
        try
        {
            var value = new HairPosition(Db(section, key, "X").Value, Db(section, key, "Y").Value, Db(section, key, "Z").Value);
            return value.IsValid ? value : default;
        }
        finally { _database.SaveOnConfigSet = save; }
    }

    private static HairPosition ReadCharacterHair(Player player, string species, int model, string hair, HairPosition fallback) =>
        string.IsNullOrEmpty(hair) ? fallback : HairPositionData.Read(player.m_customData,
            HairPositionData.Key(species, model, hair), fallback);

    private static void SyncLocalHair(Player player, string species, string hair)
    {
        int model = player.m_visEquipment.GetModelIndex();
        string key = string.IsNullOrEmpty(hair) ? "" : HairPositionData.Key(species, model, hair);
        if (ReferenceEquals(player, _hairOwner) && key == _characterHairKey) return;
        var value = ReadCharacterHair(player, species, model, hair, ReadHairDefault(species, hair));
        _hairOwner = player;
        _characterHairKey = key;
        _syncing = true;
        try
        {
            HairX.Value = value.X;
            HairY.Value = value.Y;
            HairZ.Value = value.Z;
            CurrentHair.Value = string.IsNullOrEmpty(key) ? "" : species + "_" + model + "_" + hair;
        }
        finally { _syncing = false; }
    }

    private static void SaveLocalHairEdit()
    {
        var player = Player.m_localPlayer;
        if (player == null || !ReferenceEquals(player, _hairOwner) || string.IsNullOrEmpty(_characterHairKey)) return;

        string species = CharacterRace.WireValue(CharacterRace.GetEffective(player));
        var vis = player.m_visEquipment;
        if (vis == null || string.IsNullOrEmpty(species) || _characterHairKey !=
            HairPositionData.Key(species, vis.GetModelIndex(), VisItem.Name(vis.m_hairItem))) return;
        var position = new HairPosition(HairX.Value, HairY.Value, HairZ.Value);
        if (!position.IsValid)
        {
            _characterHairKey = "";
            return;
        }
        HairPositionData.Write(player.m_customData, _characterHairKey, position);
    }
}

internal sealed class HairPreviewSource : MonoBehaviour
{
    internal Player? Source;
}
