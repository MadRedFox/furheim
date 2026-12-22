using System;
using System.IO;
using System.Linq;

namespace ValheimFurryProject;

internal static class CharacterRace
{
    internal static bool TryGet(Player player, out string race) =>
        RaceIdentity.TryRead(player.m_customData, out race);

    internal static string GetEffective(Player player) =>
        TryGet(player, out var race) ? race :
        SpeciesConfig.GetSelectedSpecies(SpeciesEquip.GetHumanoidPlayerName(player));

    // Неизвестный вид из более новой версии оставляем в сохранении, но не подменяем ему тело.
    internal static string WireValue(string race) =>
        SpeciesManager.IsKnown(race) ? race : RaceIdentity.Human;

    internal static bool VerifySave(PlayerProfile profile, byte[] originalData)
    {
        if (profile.m_playerData == null || ReferenceEquals(originalData, profile.m_playerData)) return false;
        var verification = new PlayerProfile(profile.GetFilename(), profile.m_fileSource);
        return verification.Load() && verification.m_playerData != null &&
            verification.m_playerData.SequenceEqual(profile.m_playerData);
    }

    internal static bool IsSaveError(Exception ex) =>
        ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
            or ArgumentException or OverflowException or FormatException;
}
