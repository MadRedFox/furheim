using Jotunn.Managers;

namespace ValheimFurryProject;

internal static partial class SpeciesMenu
{
    private static Player? _owner;
    private static ZNet? _world;
    private static ZRpc? _server;
    private static bool _adminGrant;
    private static string _draft = RaceIdentity.Human;
    private static BodyProportions _bodyDraft;

    // Уничтоженный объект Unity тоже требует закрытия и снятия блокировки ввода.
    private static bool IsOpen => _owner is not null;
    private static bool Ready => Game.instance != null && ZNet.instance != null && Player.m_localPlayer != null &&
        (!SpeciesConfig.EnableDevMenu || !PlayerCustomizaton.IsBarberGuiVisible());
    private static bool CanEdit => IsOpen && Ready && _editor != null && ReferenceEquals(_owner, Player.m_localPlayer) &&
        ReferenceEquals(_world, ZNet.instance) && ReferenceEquals(_server, ZNet.instance.GetServerRPC()) &&
        (SpeciesConfig.AllowSpeciesChange || _adminGrant);
    private static bool BodyChanged => SpeciesManager.IsBeast(_draft) &&
        !_bodyDraft.Matches(BodyProportions.Read(_owner!.m_customData));
    private static bool CanApply => CanEdit && SpeciesManager.IsKnown(_draft) &&
        (_draft != CharacterRace.GetEffective(_owner!) || BodyChanged || _appearance?.Draft.Changed(_owner!) == true);

    internal static bool HasAdminGrant(Player player) => _adminGrant && ReferenceEquals(_owner, player) && CanEdit;

    internal static BodyProportions PreviewBody(Player player, BodyProportions saved) =>
        ReferenceEquals(_owner, player) && CanEdit && SpeciesManager.IsBeast(_draft) ? _bodyDraft : saved;

    private static void Toggle()
    {
        if (IsOpen) Close();
        else Open(false);
    }

    internal static bool OpenForAdmin() => Open(true);

    private static bool Open(bool fromAdmin)
    {
        if (CanEdit) return true;
        Close();
        if (!Ready || (!fromAdmin && !SpeciesConfig.AllowSpeciesChange)) return false;
        var server = ZNet.instance.GetServerRPC();
        if (!ZNet.instance.IsServer() && server?.IsConnected() != true) return false;
        BuildEditor();
        if (_editor == null)
        {
            Plugin.Log.LogWarning("[SpeciesMenu] Jotunn UI is not ready.");
            return false;
        }

        _owner = Player.m_localPlayer;
        _world = ZNet.instance;
        _server = server;
        _adminGrant = fromAdmin && !SpeciesConfig.AllowSpeciesChange;
        _draft = CharacterRace.GetEffective(_owner!);
        _bodyDraft = BodyProportions.Read(_owner!.m_customData);
        _editor.SetActive(true);
        GUIManager.BlockInput(true);
        _appearance?.Begin(_owner!);
        RefreshEditor();
        return true;
    }

    internal static void RefreshIfOpen()
    {
        if (!IsOpen) return;
        if (!CanEdit) Close();
        else RefreshOptions();
    }

    private static void Cycle(int direction, bool coat = false)
    {
        if (!CanEdit) return;
        _draft = coat ? SpeciesManager.StepCoat(_draft, direction) : SpeciesManager.StepSpecies(_draft, direction);
        RefreshEditor();
    }

    private static void Apply()
    {
        if (!CanApply) return;
        var appearance = _appearance?.Draft;
        bool saved = SpeciesEquip.Set(_owner!, _draft, appearance?.Changed(_owner!) == true ? appearance : null,
            BodyChanged ? _bodyDraft : null);
        if (!CanEdit || (saved && _adminGrant))
        {
            Close();
            return;
        }
        if (saved && !SpeciesManager.IsBeast(_draft)) _bodyDraft = BodyProportions.Read(_owner!.m_customData);
        RefreshEditor(Loc.T(saved ? "furheim_ui_saved" : "furheim_race_save_failed"));
    }

    internal static void Close()
    {
        if (!IsOpen) return;
        _adminGrant = false;
        _owner = null;
        _world = null;
        _server = null;
        if (_editor != null) _editor.SetActive(false);
        GUIManager.BlockInput(false);
    }
}
