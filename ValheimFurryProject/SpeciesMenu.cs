using BepInEx.Configuration;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ValheimFurryProject;

internal static partial class SpeciesMenu
{
    private static ConfigEntry<KeyboardShortcut>? _openKeybind;
    private static GameObject? _editor;
    private static Toggle? _chkHideArmor;
    private static Button? _noon, _apply;
    private static Text? _targetText, _raceText, _details, _status;
    private static SpeciesPanel.CoatRow? _coat;
    private static AppearanceControls? _appearance;
    private static SpeciesPanel.BodyControls? _bodyControls;
    private static SpeciesPanel.ChoiceRow? _turning;
    private static TurningMode? _shownMode;

    // В выключенном режиме переключатель остаётся доступен. Выбор не входит в черновик внешности.
    private static ITurningOptionsV1? TurningOptions =>
        BeastBodyPatch.TurningProvider is { Ready: true } and ITurningOptionsV1 options ? options : null;

    public static void Init(ConfigFile config)
    {
        _openKeybind = config.Bind("Controls", "MenuShortcut",
            new KeyboardShortcut(KeyCode.B), Loc.T("furheim_cfg_open_menu"));
        Plugin.Instance.gameObject.AddComponent<MenuPoller>();
    }

    private static Toggle BuildArmorToggle(float y)
    {
        var go = GUIManager.Instance.CreateToggle(_editor!.transform, 24, 24);
        go.SetActive(true);
        var rect = go.GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
        rect.anchoredPosition = new Vector2(-158, y);
        rect.localScale = Vector3.one;
        var label = go.GetComponentInChildren<Text>(true);
        GUIManager.Instance.ApplyTextStyle(label, GUIManager.Instance.AveriaSerifBold,
            GUIManager.Instance.ValheimOrange, 18);
        label.text = Loc.T("furheim_ui_hide_armor");
        label.alignment = TextAnchor.MiddleLeft;
        label.rectTransform.anchorMin = label.rectTransform.anchorMax = new Vector2(.5f, .5f);
        label.rectTransform.pivot = new Vector2(0, .5f);
        label.rectTransform.anchoredPosition = new Vector2(20, 0);
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 13;
        label.resizeTextMaxSize = 18;
        return go.GetComponent<Toggle>();
    }

    private static void RefreshOptions()
    {
        RefreshTurning();
        string name = SpeciesEquip.GetHumanoidPlayerName(_owner!);
        _targetText!.text = Loc.F("furheim_race_character", name);
        _chkHideArmor!.SetIsOnWithoutNotify(SpeciesConfig.IsArmorHidden(name));
        _chkHideArmor.interactable = name.Length > 0 && SpeciesManager.IsBeast(_draft);
        bool available = DevNoon.Available;
        _chkHideArmor.GetComponentInChildren<Text>(true).rectTransform.sizeDelta =
            new Vector2(available ? 158 : 306, 44);
        if (_noon != null)
        {
            _noon.gameObject.SetActive(available);
            _noon.GetComponentInChildren<Text>(true).text = Loc.T(DevNoon.Held ? "furheim_dev_resume" : "furheim_dev_noon");
        }
    }

    private static void RefreshTurning()
    {
        if (_turning == null) return;
        var mode = TurningOptions?.Mode;
        if (_shownMode == mode) return;
        _shownMode = mode;
        string key = mode switch
        {
            TurningMode.Disabled => "furheim_turning_disabled",
            TurningMode.Visual => "furheim_turning_visual",
            TurningMode.Balanced => "furheim_turning_balanced",
            TurningMode.Realistic => "furheim_turning_realistic",
            _ => ""
        };
        _turning.Show(key.Length > 0 ? Loc.T(key) : "", true, key.Length > 0);
    }

    private static void CycleTurning(int direction)
    {
        if (!CanEdit || TurningOptions is not { } options) return;
        options.CycleMode(direction);
        RefreshTurning();
    }

    private static void ToggleNoon()
    {
        if (!CanEdit) return;
        DevNoon.Toggle();
        RefreshIfOpen();
    }

    private static void OnHideArmorChanged(bool value)
    {
        if (CanEdit && _chkHideArmor!.interactable)
            SpeciesConfig.SetArmorHidden(SpeciesEquip.GetHumanoidPlayerName(_owner!), value);
    }

    private static void BuildEditor()
    {
        if (_editor != null || GUIManager.Instance == null || GUIManager.CustomGUIFront == null ||
            !GUIManager.CustomGUIFront.activeInHierarchy) return;
        bool dev = SpeciesConfig.EnableDevMenu;
        var anchor = new Vector2(1, .5f);
        _editor = GUIManager.Instance.CreateWoodpanel(GUIManager.CustomGUIFront.transform,
            anchor, anchor, new Vector2(-230, 0), 420, dev ? 720 : 564, true);
        _editor.name = "Furheim_SpeciesEditor";
        var title = SpeciesPanel.AddText(_editor, Loc.T("furheim_ui_appearance"),
            dev ? 320 : 239, 40, 26, TextAnchor.MiddleCenter);
        title.color = GUIManager.Instance.ValheimOrange;
        _targetText = SpeciesPanel.AddText(_editor, "", dev ? 283 : 189, dev ? 32 : 42, 19, TextAnchor.MiddleCenter);
        _targetText.supportRichText = false;
        float speciesY = dev ? 240 : 132;
        _raceText = SpeciesPanel.AddText(_editor, "", speciesY, 44, 23, TextAnchor.MiddleCenter, 260);
        _raceText.supportRichText = false;
        SpeciesPanel.AddButton(_editor, "<", -149, speciesY, 42, () => Cycle(-1));
        SpeciesPanel.AddButton(_editor, ">", 149, speciesY, 42, () => Cycle(1));
        _coat = new SpeciesPanel.CoatRow(_editor, dev ? 185 : 69, direction => Cycle(direction, true));
        float bodyY = dev ? 114 : -11;
        _details = SpeciesPanel.AddText(_editor, "", bodyY, dev ? 86 : 96, 20, TextAnchor.MiddleCenter);
        _bodyControls = new SpeciesPanel.BodyControls(_editor, bodyY, value =>
        {
            if (!CanEdit || !SpeciesManager.IsBeast(_draft)) return;
            _bodyDraft = value;
            _owner!.GetComponent<BeastBodyRig>()?.SetProportions(value);
            RefreshActions();
        });
        bool turning = TurningOptions != null;
        if (dev) _appearance = new AppearanceControls(_editor, turning);
        float optionsY = dev ? (turning ? -182 : -202) : -86;
        _chkHideArmor = BuildArmorToggle(optionsY);
        _chkHideArmor.onValueChanged.AddListener(OnHideArmorChanged);
        if (dev) _noon = SpeciesPanel.AddButton(_editor, "", 102, optionsY, 148, ToggleNoon, 40);
        _shownMode = null;
        _turning = turning ? new SpeciesPanel.ChoiceRow(_editor, Loc.T("furheim_turning_type"),
            optionsY - 48, CycleTurning) : null;
        float statusY = turning ? optionsY - 96 : (dev ? -258 : -159);
        _status = SpeciesPanel.AddText(_editor, "", statusY, turning ? 44 : (dev ? 66 : 98), 18, TextAnchor.MiddleCenter);
        float buttonsY = turning ? statusY - 46 : (dev ? -318 : -238);
        _apply = SpeciesPanel.AddButton(_editor, Loc.T("furheim_ui_apply"),
            -92, buttonsY, 174, Apply);
        SpeciesPanel.AddButton(_editor, Loc.T("furheim_ui_close"), 92, buttonsY, 174, Close);
    }

    private static void RefreshEditor(string? status = null)
    {
        _raceText!.text = SpeciesManager.GetDisplayName(SpeciesManager.SpeciesFor(_draft));
        _coat!.Refresh(_draft, CanEdit);
        _details!.text = SpeciesManager.GetDescription(_draft);
        bool beast = SpeciesManager.IsBeast(_draft);
        _details.gameObject.SetActive(!beast);
        _bodyControls!.Show(beast, _bodyDraft);
        _appearance?.Refresh();
        RefreshOptions();
        RefreshActions(status);
    }

    private static void RefreshActions(string? status = null)
    {
        string notice = _appearance?.RemovesBeard == true ? "furheim_dev_beard_notice" :
            _adminGrant ? "furheim_admin_notice" : "furheim_ui_notice";
        _status!.text = status ?? Loc.T(notice);
        _apply!.interactable = CanApply;
    }

    private sealed class MenuPoller : MonoBehaviour
    {
        private bool _consoleWasVisible;

        private void Update()
        {
            // Консоль может обработать Escape раньше редактора в том же кадре.
            bool console = Console.IsVisible();
            bool dismiss = IsOpen && !console && !_consoleWasVisible && Input.GetKeyDown(KeyCode.Escape);
            _consoleWasVisible = console;
            if (IsOpen && (!CanEdit || dismiss))
            {
                Close();
                return;
            }
            if (IsOpen) RefreshTurning();

            if (Game.instance == null || Player.m_localPlayer == null || _openKeybind == null) return;
            var shortcut = _openKeybind.Value;
            if (shortcut.MainKey == KeyCode.None || !Input.GetKeyDown(shortcut.MainKey)) return;
            foreach (var modifier in shortcut.Modifiers)
                if (!Input.GetKey(modifier)) return;
            if ((Chat.instance != null && Chat.instance.HasFocus()) || console || TextInput.IsVisible()) return;
            var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selected != null && selected.GetComponent<InputField>() != null) return;
            Toggle();
        }
    }
}
