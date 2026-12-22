using Jotunn.Managers;
using UnityEngine;
using UnityEngine.UI;

namespace ValheimFurryProject;

internal static partial class CharacterCreationRace
{
    private static bool CanEditAppearance => IsNew && _loadSucceeded && _preview != null &&
        FejdStartup.instance != null && FejdStartup.instance.m_newCharacterPanel.activeInHierarchy &&
        ReferenceEquals(FejdStartup.instance.GetPreviewPlayer(), _preview) &&
        SpeciesManager.IsBeast(_draft);

    internal static HairPosition GetHairDraft(Player player, string species, int model, string hair, HairPosition fallback) =>
        ReferenceEquals(player, _preview) && IsNew && _loadSucceeded && !string.IsNullOrEmpty(hair)
            ? _hairDraft.Get(HairPositionData.Key(species, model, hair), fallback) : fallback;

    private static bool TryGetHairSelection(out string key, out HairPosition value, out HairPosition baseline)
    {
        key = "";
        value = baseline = default;
        if (!CanEditAppearance) return false;
        var vis = _preview!.m_visEquipment;
        if (vis == null) return false;
        string hair = VisItem.Name(vis.m_hairItem);
        if (string.IsNullOrEmpty(hair) || hair == "HairNone" || vis.m_hairItemInstance == null ||
            vis.m_currentHairItemHash != vis.m_hairItem) return false;
        key = HairPositionData.Key(_draft, vis.GetModelIndex(), hair);
        baseline = HairAndHelmetFix.ReadHairDefault(_draft, hair);
        value = _hairDraft.Get(key, baseline);
        return true;
    }

    private static void BuildHairControls()
    {
        _descriptionTab = AddButton(Loc.T("furheim_species_description"), -90, 78, 174, () => { _showHair = false; Refresh(); });
        _hairTab = AddButton(Loc.T("furheim_hair_tab_appearance"), 90, 78, 174, () => { _showHair = true; Refresh(); });
        _hairPanel = new GameObject("HairPosition", typeof(RectTransform));
        _hairPanel.transform.SetParent(_panel!.transform, false);
        var root = (RectTransform)_hairPanel.transform;
        root.sizeDelta = new Vector2(356, 320);

        string[] labels = { "furheim_hair_forward", "furheim_hair_up", "furheim_hair_right" };
        for (int axis = 0; axis < 3; axis++)
        {
            int captured = axis;
            float y = 8 - axis * 80;
            var label = AddText(Loc.T(labels[axis]), y + 31, 30, 18, TextAnchor.MiddleCenter);
            label.transform.SetParent(root, false);
            var minus = AddButton("−", -152, y, 44, () => StepHair(captured, -1));
            var plus = AddButton("+", 152, y, 44, () => StepHair(captured, 1));
            minus.transform.SetParent(root, false);
            plus.transform.SetParent(root, false);
            _hairSteps[axis * 2] = minus;
            _hairSteps[axis * 2 + 1] = plus;

            var sliderObject = DefaultControls.CreateSlider(new DefaultControls.Resources());
            sliderObject.name = "HairAxis" + axis;
            sliderObject.transform.SetParent(root, false);
            var rect = (RectTransform)sliderObject.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.anchoredPosition = new Vector2(0, y);
            rect.sizeDelta = new Vector2(236, 28);
            var slider = sliderObject.GetComponent<Slider>();
            slider.minValue = -10;
            slider.maxValue = 10;
            slider.wholeNumbers = false;
            GUIManager.Instance.ApplySliderStyle(slider);
            slider.onValueChanged.AddListener(v => SetHairAxis(captured, v));
            _hairSliders[axis] = slider;
        }
        _hairReset = AddButton(Loc.T("furheim_hair_reset"), 0, -207, 280, ResetHair);
        _hairReset.transform.SetParent(root, false);
        _hairStatus = AddText("", -276, 76, 17, TextAnchor.MiddleCenter);
        _hairStatus.transform.SetParent(root, false);
        ConfigureHairNavigation();
    }

    private static void ConfigureHairNavigation()
    {
        for (int i = 0; i < 3; i++)
        {
            var slider = _hairSliders[i];
            slider.navigation = new Navigation { mode = Navigation.Mode.Explicit,
                selectOnUp = i == 0 ? _hairTab : _hairSliders[i - 1],
                selectOnDown = i == 2 ? _hairReset : _hairSliders[i + 1] };
            for (int side = 0; side < 2; side++)
                _hairSteps[i * 2 + side].navigation = new Navigation { mode = Navigation.Mode.Explicit,
                    selectOnLeft = side == 1 ? _hairSteps[i * 2] : null,
                    selectOnRight = side == 0 ? _hairSteps[i * 2 + 1] : null,
                    selectOnUp = i == 0 ? _hairTab : _hairSteps[(i - 1) * 2 + side],
                    selectOnDown = i == 2 ? _hairReset : _hairSteps[(i + 1) * 2 + side] };
        }
        _hairReset!.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = _hairSliders[2], selectOnDown = _hairTab };
        _hairTab!.navigation = new Navigation { mode = Navigation.Mode.Explicit,
            selectOnLeft = _descriptionTab, selectOnDown = _hairSteps[0], selectOnUp = _next };
        _descriptionTab!.navigation = new Navigation { mode = Navigation.Mode.Explicit,
            selectOnRight = _hairTab, selectOnUp = _previous, selectOnDown = _bodyControls!.Height };
    }

    private static void RefreshAppearanceControls(bool refreshLayout = false)
    {
        if (_hairPanel == null) return;
        bool available = CanEditAppearance;
        if (!available) _showHair = false;
        if (refreshLayout || _descriptionTab!.gameObject.activeSelf != available)
        {
            _hairPanel.SetActive(_showHair);
            _hairTab!.gameObject.SetActive(available);
            _descriptionTab!.gameObject.SetActive(available);
            _descriptionHeading!.gameObject.SetActive(!available);
            _description!.gameObject.SetActive(!_showHair);
            _notice!.gameObject.SetActive(!_showHair);
            _bodyControls!.Show(available && !_showHair, _bodyDraft);
            _notice.rectTransform.anchoredPosition = new Vector2(0, available ? -253 : -185);
            _notice.rectTransform.sizeDelta = new Vector2(356, available ? 112 : 134);
        }
        if (!_showHair) return;
        bool selected = TryGetHairSelection(out string key, out var value, out var baseline);
        _hairStatus!.text = Loc.T(selected ? "furheim_hair_draft_notice" : "furheim_hair_no_hair");
        foreach (var slider in _hairSliders) slider.interactable = selected;
        foreach (var button in _hairSteps) button.interactable = selected;
        _hairReset!.interactable = selected;
        if (key == _hairUIKey) return;
        _hairUIKey = key;
        UpdateHairSliders(value, baseline);
    }

    private static void UpdateHairSliders(HairPosition value, HairPosition baseline)
    {
        _updatingHairUI = true;
        try
        {
            float[] values = { value.X, value.Y, value.Z };
            float[] defaults = { baseline.X, baseline.Y, baseline.Z };
            for (int i = 0; i < 3; i++)
            {
                _hairSliders[i].minValue = Mathf.Max(-HairPosition.Limit, defaults[i] - 10);
                _hairSliders[i].maxValue = Mathf.Min(HairPosition.Limit, defaults[i] + 10);
                _hairSliders[i].value = values[i];
            }
        }
        finally { _updatingHairUI = false; }
    }

    private static void StepHair(int axis, float step)
    {
        if (!TryGetHairSelection(out string key, out var value, out _) || key != _hairUIKey) return;
        SetHairAxis(axis, (axis == 0 ? value.X : axis == 1 ? value.Y : value.Z) + step);
    }

    private static void SetHairAxis(int axis, float value)
    {
        if (_updatingHairUI || !_showHair || !TryGetHairSelection(out string key, out var old, out _) || key != _hairUIKey) return;
        value = Mathf.Clamp(value, _hairSliders[axis].minValue, _hairSliders[axis].maxValue);
        var next = new HairPosition(axis == 0 ? value : old.X, axis == 1 ? value : old.Y, axis == 2 ? value : old.Z);
        _hairDraft.Set(key, next);
        _updatingHairUI = true;
        try
        {
            _hairSliders[axis].value = value;
        }
        finally { _updatingHairUI = false; }
        RefreshHairPreview();
    }

    private static void ResetHair()
    {
        if (!TryGetHairSelection(out string key, out _, out var baseline)) return;
        _hairDraft.Set(key, baseline);
        UpdateHairSliders(baseline, baseline);
        RefreshHairPreview();
    }

    private static void RefreshHairPreview()
    {
        _preview?.GetComponent<SpeciesController>()?.SpeciesMenuPreview();
    }
}
