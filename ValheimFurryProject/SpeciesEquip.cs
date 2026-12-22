using System;

namespace ValheimFurryProject;

internal static class SpeciesEquip
{
    internal const string ZdoKey = FurheimIds.Appearance;

    public static bool Set(Humanoid player, string code, DevAppearance? appearance = null,
        BodyProportions? proportions = null)
    {
        if (player == null || player is not Player local || !ReferenceEquals(local, Player.m_localPlayer) ||
            !SpeciesManager.IsKnown(code))
        {
            Plugin.Log.LogWarning("[SpeciesEquip] The active character or species is no longer available.");
            return false;
        }
        if (!SpeciesConfig.AllowSpeciesChange && !SpeciesMenu.HasAdminGrant(local))
        {
            Plugin.Log.LogWarning("[SpeciesEquip] In-game species changes are disabled.");
            return false;
        }
        if ((appearance != null && (!SpeciesConfig.EnableDevMenu || !appearance.ValidFor(local, code))) ||
            (proportions.HasValue && (!proportions.Value.Valid || !SpeciesManager.IsBeast(code))))
        {
            Plugin.Log.LogWarning("[SpeciesEquip] The requested appearance is unavailable.");
            return false;
        }

        var controller = local.GetComponent<SpeciesController>();
        var view = controller?.m_nview;
        var game = Game.instance;
        var net = ZNet.instance;
        if (controller == null || view == null || !view.IsValid() || !view.IsOwner() || game == null ||
            net == null || SaveSystem.HasSessionFlag(SaveSystemSessionFlags.DontSaveCharacter) || net.HardSaveBlock())
        {
            Plugin.Log.LogWarning("[SpeciesEquip] The local character is not ready or saving is blocked.");
            return false;
        }

        var profile = game.GetPlayerProfile();
        byte[] originalData = profile.m_playerData;
        bool hadRace = CharacterRace.TryGet(local, out var originalRace);
        var originalAppearance = appearance == null ? null : new DevAppearance(local);
        bool changeBody = proportions.HasValue && !proportions.Value.Matches(BodyProportions.Read(local.m_customData));
        bool hadBody = local.m_customData.TryGetValue(BodyProportions.Key, out var originalBody);
        bool saved = false;
        try
        {
            if ((appearance == null && !changeBody) || code != CharacterRace.GetEffective(local))
                local.m_customData[RaceIdentity.Key] = code;
            appearance?.StageForSave(local);
            if (changeBody)
            {
                string encoded = proportions!.Value.Encode();
                if (encoded.Length == 0) local.m_customData.Remove(BodyProportions.Key);
                else local.m_customData[BodyProportions.Key] = encoded;
            }
            game.SavePlayerProfile(setLogoutPoint: false, isFromRpc: true);
            if (!CharacterRace.VerifySave(profile, originalData))
                throw new InvalidOperationException("Could not verify the character save.");
            saved = true;
        }
        catch (Exception ex) when (CharacterRace.IsSaveError(ex))
        {
            Plugin.Log.LogError($"[SpeciesEquip] Could not save appearance for '{code}': {ex}");
            return false;
        }
        finally
        {
            originalAppearance?.StageForSave(local);
            if (!saved)
            {
                if (hadRace) local.m_customData[RaceIdentity.Key] = originalRace;
                else local.m_customData.Remove(RaceIdentity.Key);
                if (changeBody)
                {
                    if (hadBody) local.m_customData[BodyProportions.Key] = originalBody!;
                    else local.m_customData.Remove(BodyProportions.Key);
                }
                profile.m_playerData = originalData;
            }
        }

        // Публикуем новый вид и внешность только после проверки файла персонажа.
        appearance?.Publish(local);
        controller.UpdateStates();
        return true;
    }

    public static string GetHumanoidPlayerName(Humanoid player)
    {
        if (player == null) return "";
        if (player is Player p)
        {
            string name = p.GetPlayerName();
            if (!string.IsNullOrEmpty(name) && name != "Unknown") return name;
        }

        var view = player.GetComponent<ZNetView>();
        if (view != null && view.IsValid()) return view.GetZDO().GetString("playerName", "");
        var fs = FejdStartup.instance;
        if (fs == null || !ReferenceEquals(fs.GetPreviewPlayer(), player) || fs.m_profiles == null ||
            fs.m_profileIndex < 0 || fs.m_profileIndex >= fs.m_profiles.Count) return "";
        return fs.m_profiles[fs.m_profileIndex]?.GetName() ?? "";
    }
}
