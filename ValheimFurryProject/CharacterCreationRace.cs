using System;
using HarmonyLib;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ValheimFurryProject;

internal static partial class CharacterCreationRace
{
    private static Player? _preview;
    private static PlayerProfile? _profile;
    private static Player? _successfullyLoadedPlayer;
    private static PlayerProfile? _successfullyLoadedProfile;
    private static bool _loadSucceeded;
    private static string _draft = RaceIdentity.Human;
    private static BodyProportions _bodyDraft;
    private static SpeciesPanel.BodyControls? _bodyControls;
    private static string _error = "";
    private static bool _confirming;

    private static GameObject? _panel;
    private static Text? _raceName, _description, _notice;
    private static Image? _icon;
    private static int _iconModelIndex;
    private static Button? _previous, _next, _confirm;
    private static SpeciesPanel.CoatRow? _coat;
    private static readonly HairPositionDraft _hairDraft = new();
    private static bool _showHair, _updatingHairUI;
    private static GameObject? _hairPanel;
    private static Text? _descriptionHeading, _hairStatus;
    private static Button? _descriptionTab, _hairTab, _hairReset;
    private static readonly Slider[] _hairSliders = new Slider[3];
    private static readonly Button[] _hairSteps = new Button[6];
    private static string _hairUIKey = "";

    private static bool IsNew => _profile == null;
    private static int PreviewModelIndex => _preview != null && _preview.m_visEquipment != null
        ? _preview.m_visEquipment.GetModelIndex() : -1;
    private static bool CanChoose => _preview != null && _loadSucceeded &&
        (IsNew || !CharacterRace.TryGet(_preview, out _));

    internal static string GetPreviewRace(Player player) =>
        ReferenceEquals(player, _preview) && _loadSucceeded ? _draft : CharacterRace.GetEffective(player);

    internal static BodyProportions GetPreviewBody(Player player) =>
        ReferenceEquals(player, _preview) && IsNew && _loadSucceeded
            ? SpeciesManager.IsBeast(_draft) ? _bodyDraft : default
            : BodyProportions.Read(player.m_customData);

    private static void Setup(FejdStartup fs, PlayerProfile? profile)
    {
        _preview = fs.GetPreviewPlayer();
        _profile = profile;
        _loadSucceeded = profile == null ||
            (ReferenceEquals(_successfullyLoadedPlayer, _preview) &&
             ReferenceEquals(_successfullyLoadedProfile, profile));
        _draft = _preview == null || profile == null ? RaceIdentity.Human : CharacterRace.GetEffective(_preview);
        _bodyDraft = default;
        if (_preview != null && !CharacterRace.TryGet(_preview, out _) && !SpeciesManager.IsKnown(_draft))
            _draft = RaceIdentity.Human;
        _error = _loadSucceeded ? "" : Loc.T("furheim_race_load_failed");
        _confirming = false;
        _hairDraft.Clear();
        _hairUIKey = "";
        _showHair = false;
        Refresh();
        if (_loadSucceeded && _preview != null)
            _preview.GetComponent<SpeciesController>()?.SpeciesMenuPreview();
    }

    private static void Cycle(int direction, bool coat = false)
    {
        if (!CanChoose) return;
        _draft = coat ? SpeciesManager.StepCoat(_draft, direction) : SpeciesManager.StepSpecies(_draft, direction);
        _error = "";
        _confirming = false;
        Refresh();
        _preview?.GetComponent<SpeciesController>()?.SpeciesMenuPreview();
    }

    private static void ConfirmLegacyRace()
    {
        var fs = FejdStartup.instance;
        var player = _preview;
        var profile = _profile;
        if (fs == null || player == null || profile == null || !CanChoose ||
            !ReferenceEquals(fs.GetPreviewPlayer(), player) ||
            !fs.m_selectCharacterPanel.activeInHierarchy || !SpeciesManager.IsKnown(_draft)) return;

        // Сначала показываем предупреждение. Только повторное нажатие меняет файл персонажа.
        if (!_confirming)
        {
            _confirming = true;
            Refresh();
            return;
        }

        byte[] originalData = profile.m_playerData;
        if (!RaceIdentity.TryCommit(player.m_customData, _draft))
        {
            _error = Loc.T("furheim_race_save_failed");
            Plugin.Log.LogError("[CharacterRace] Preview identity changed during confirmation.");
            Refresh();
            return;
        }
        bool saved = false;
        try
        {
            profile.m_playerData = RaceSaveCapture.WithRace(player, profile, _draft);
            if (!profile.Save()) throw new InvalidOperationException("Character save returned false.");

            if (!CharacterRace.VerifySave(profile, originalData))
                throw new InvalidOperationException("Could not verify the saved character data.");
            saved = true;
            _error = "";
            Plugin.Log.LogInfo($"[CharacterRace] '{profile.GetName()}' committed to '{_draft}'.");
        }
        catch (Exception ex) when (CharacterRace.IsSaveError(ex))
        {
            _error = Loc.T("furheim_race_save_failed");
            Plugin.Log.LogError($"[CharacterRace] Could not save race: {ex}");
        }
        finally
        {
            if (!saved)
            {
                player.m_customData.Remove(RaceIdentity.Key);
                profile.m_playerData = originalData;
            }
            _confirming = false;
            Refresh();
        }
        if (saved) fs.m_csStartButton.Select();
    }

    private static Text AddText(string text, float y, float height, int size, TextAnchor alignment) =>
        SpeciesPanel.AddText(_panel!, text, y, height, size, alignment, 356);

    private static Button AddButton(string text, float x, float y, float width, UnityEngine.Events.UnityAction click) =>
        SpeciesPanel.AddButton(_panel!, text, x, y, width, click);

    private static void Build()
    {
        if (_panel != null || GUIManager.Instance == null || GUIManager.CustomGUIFront == null ||
            !GUIManager.CustomGUIFront.activeInHierarchy) return;
        _panel = GUIManager.Instance.CreateWoodpanel(GUIManager.CustomGUIFront.transform,
            new Vector2(1, .5f), new Vector2(1, .5f), new Vector2(-220, 0), 400, 680, false);
        _panel.name = "Furheim_RaceCreation";
        AddText(Loc.T("furheim_race_title"), 300, 40, 26, TextAnchor.MiddleCenter).color = GUIManager.Instance.ValheimOrange;
        _previous = AddButton("<", -149, 235, 50, () => Cycle(-1));
        _next = AddButton(">", 149, 235, 50, () => Cycle(1));
        var iconObject = new GameObject("RaceIcon", typeof(RectTransform), typeof(Image));
        iconObject.transform.SetParent(_panel.transform, false);
        var rect = iconObject.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(0, 235);
        rect.sizeDelta = new Vector2(76, 76);
        _icon = iconObject.GetComponent<Image>();
        _icon.preserveAspect = true;
        _icon.raycastTarget = false;
        _raceName = AddText("", 175, 36, 25, TextAnchor.MiddleCenter);
        _coat = new SpeciesPanel.CoatRow(_panel, 128, direction => Cycle(direction, true));
        _descriptionHeading = AddText(Loc.T("furheim_species_description"), 76, 32, 21, TextAnchor.MiddleCenter);
        _descriptionHeading.color = GUIManager.Instance.ValheimOrange;
        _description = AddText("", -20, 144, 21, TextAnchor.MiddleCenter);
        _notice = AddText("", -185, 134, 18, TextAnchor.MiddleCenter);
        _confirm = AddButton("", 0, -300, 350, ConfirmLegacyRace);
        _bodyControls = new SpeciesPanel.BodyControls(_panel, -149, value =>
        {
            if (!CanEditAppearance || _showHair) return;
            _bodyDraft = value;
            _preview!.GetComponent<SpeciesController>()?.SpeciesMenuPreview();
        });
        BuildHairControls();
        Refresh();
    }

    private static void CheckDraftHair()
    {
        if (IsNew && _loadSucceeded && _preview != null &&
            !Haircuts.Compatible(_preview.GetHair(), _draft, PreviewModelIndex))
            _preview.SetHair("HairNone");
    }

    private static void Refresh()
    {
        CheckDraftHair();
        if (_panel == null) return;
        _raceName!.text = SpeciesManager.GetDisplayName(SpeciesManager.SpeciesFor(_draft));
        RefreshCoatControls();
        _description!.text = SpeciesManager.GetDescription(_draft);
        _iconModelIndex = PreviewModelIndex;
        _icon!.sprite = BeastBodyPatch.GetModelIcon(_draft, _iconModelIndex);
        _icon.enabled = _icon.sprite != null;
        _previous!.gameObject.SetActive(CanChoose);
        _next!.gameObject.SetActive(CanChoose);
        _confirm!.gameObject.SetActive(!IsNew && CanChoose);
        _confirm.GetComponentInChildren<Text>(true).text = Loc.T(_confirming ? "furheim_race_confirm_final" : "furheim_race_confirm");
        _notice!.text = !string.IsNullOrEmpty(_error) ? _error : Loc.T(
            !CanChoose ? "furheim_race_locked" : IsNew ? "furheim_race_creation_notice" :
            _confirming ? "furheim_race_confirm_notice" : "furheim_race_legacy_notice");
        RefreshAppearanceControls(refreshLayout: true);
    }

    private static void Tick(FejdStartup fs)
    {
        bool visible = fs.m_characterSelectScreen.activeInHierarchy && _preview != null &&
            !fs.m_removeCharacterDialog.activeInHierarchy &&
            ReferenceEquals(fs.GetPreviewPlayer(), _preview) &&
            (fs.m_newCharacterPanel.activeInHierarchy || fs.m_selectCharacterPanel.activeInHierarchy);
        if (visible) Build();
        if (_panel != null) _panel.SetActive(visible);
        if (visible && _panel != null && _iconModelIndex != PreviewModelIndex) Refresh();
        if (_panel != null && WantsSkinRow(fs) != _skinRowRequested) RefreshCoatControls();
        if (visible) RefreshAppearanceControls();
    }

    [HarmonyPatch(typeof(FejdStartup), "SetupCharacterPreview")]
    private static class PreviewPatch
    {
        private static void Prefix()
        {
            _successfullyLoadedPlayer = null;
            _successfullyLoadedProfile = null;
        }
        private static void Postfix(FejdStartup __instance, PlayerProfile profile) => Setup(__instance, profile);
    }

    [HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.LoadPlayerData))]
    private static class LoadedPatch
    {
        private static void Postfix(PlayerProfile __instance, Player player)
        {
            _successfullyLoadedPlayer = player;
            _successfullyLoadedProfile = __instance;
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Update")]
    private static class UpdatePatch
    {
        private static void Postfix(FejdStartup __instance) => Tick(__instance);
    }

    [HarmonyPatch(typeof(FejdStartup), nameof(FejdStartup.OnCharacterStart))]
    private static class StartPatch
    {
        private static bool Prefix(FejdStartup __instance)
        {
            var player = __instance.GetPreviewPlayer();
            if (player != null && ReferenceEquals(player, _preview) && _loadSucceeded &&
                CharacterRace.TryGet(player, out _)) return true;
            _error = Loc.T(_loadSucceeded ? "furheim_race_choose_first" : "furheim_race_load_failed");
            Tick(__instance);
            Refresh();
            if (_confirm != null && _confirm.gameObject.activeInHierarchy) _confirm.Select();
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.SavePlayerData))]
    private static class CreationSavePatch
    {
        private static void Prefix(Player player, out SpeciesSelection.PreviewSave? __state)
        {
            __state = null;
            var fs = FejdStartup.instance;
            bool creating = fs != null && IsNew && _loadSucceeded &&
                fs.m_newCharacterPanel.activeInHierarchy && ReferenceEquals(player, _preview) &&
                ReferenceEquals(fs.GetPreviewPlayer(), player);
            if (!creating) return;
            CheckDraftHair();
            __state = new SpeciesSelection.PreviewSave(player.m_customData, _draft, _bodyDraft);
            if (_draft != RaceIdentity.Human)
            {
                if (TryGetHairSelection(out var key, out var value, out _)) _hairDraft.Set(key, value);
                __state.Hair = _hairDraft.Inject(player.m_customData, _draft);
            }
        }

        private static void Finalizer(SpeciesSelection.PreviewSave? __state) => __state?.Dispose();
    }

    [HarmonyPatch(typeof(FejdStartup), "UpdateGamepad")]
    private static class GamepadPatch
    {
        private static bool Prefix()
        {
            var selected = EventSystem.current?.currentSelectedGameObject;
            return _panel == null || !_panel.activeInHierarchy || selected == null ||
                !selected.transform.IsChildOf(_panel.transform);
        }
    }
}
