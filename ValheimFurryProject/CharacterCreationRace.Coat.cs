using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ValheimFurryProject;

internal static partial class CharacterCreationRace
{
    private static bool _skinRowRequested;
    private static SkinRow? _skinRow;

    private static bool WantsSkinRow(FejdStartup fs) =>
        _panel != null && _panel.activeInHierarchy && IsNew && CanChoose &&
        fs != null && fs.m_newCharacterPanel.activeInHierarchy &&
        ReferenceEquals(fs.GetPreviewPlayer(), _preview) && SpeciesManager.IsBeast(_draft);

    private static void RefreshCoatControls()
    {
        var fs = FejdStartup.instance;
        bool requested = WantsSkinRow(fs);
        if (_skinRow != null && !_skinRow.IsValid) _skinRow = null;
        if (requested && !_skinRowRequested && _skinRow == null)
        {
            var panel = fs.m_newCharacterPanel;
            var ui = panel.GetComponent<PlayerCustomizaton>();
            var slider = ui != null ? ui.m_skinHue : null;
            var label = slider != null && slider.transform.parent != null ? slider.transform.parent.Find("SkinTone") : null;
            if (slider != null && label != null && slider.gameObject.activeInHierarchy && label.gameObject.activeInHierarchy)
                _skinRow = new SkinRow(panel, slider, label);
            else
                Plugin.Log.LogWarning("[CharacterRace] SkinTone unavailable. Showing coat selection in the species panel.");
        }
        _skinRowRequested = requested;
        _skinRow?.Refresh(requested);
        // Для существующих персонажей нет панели создания с ползунком оттенка кожи.
        bool inPanel = SpeciesManager.IsBeast(_draft) && (!requested || _skinRow == null);
        _coat!.Refresh(_draft, CanChoose, inPanel);
        _raceName!.rectTransform.anchoredPosition = new Vector2(0, inPanel ? 175 : 145);
        _icon!.rectTransform.anchoredPosition = new Vector2(0, inPanel ? 235 : 221);
        _icon.rectTransform.sizeDelta = inPanel ? new Vector2(76, 76) : new Vector2(92, 92);
        var arrow = (RectTransform)_previous!.transform;
        arrow.anchoredPosition = new Vector2(-149, _icon.rectTransform.anchoredPosition.y);
        ((RectTransform)_next!.transform).anchoredPosition = new Vector2(149, _icon.rectTransform.anchoredPosition.y);
    }

    private sealed class SkinRow
    {
        private readonly GameObject _panel, _title;
        private readonly Slider _skin;
        private readonly SpeciesPanel.CoatRow _row;
        private readonly List<(Selectable Control, bool Up)> _links = new();
        private bool _visible, _editable;

        internal bool IsValid => _panel != null && _title != null && _skin != null && _row.Previous != null;

        internal SkinRow(GameObject panel, Slider skin, Transform label)
        {
            _panel = panel;
            _skin = skin;
            _title = label.gameObject;
            float y = (skin.transform.localPosition.y + label.localPosition.y) * .5f;
            _row = new SpeciesPanel.CoatRow(skin.transform.parent.gameObject, y, dir => Cycle(dir, true), true);
            var navigation = skin.navigation;
            navigation.mode = Navigation.Mode.Explicit;
            navigation.selectOnLeft = null;
            navigation.selectOnRight = _row.Next;
            _row.Previous.navigation = navigation;
            navigation.selectOnLeft = _row.Previous;
            navigation.selectOnRight = null;
            _row.Next.navigation = navigation;
            foreach (var control in panel.GetComponentsInChildren<Selectable>(true))
            {
                if (control.navigation.selectOnUp == skin) _links.Add((control, true));
                if (control.navigation.selectOnDown == skin) _links.Add((control, false));
            }
        }

        internal void Refresh(bool show)
        {
            _row.Refresh(_draft, true, show);
            bool editable = _row.Previous.gameObject.activeSelf;
            if (_visible == show && _editable == editable) return;
            _visible = show;
            _editable = editable;
            // Игра продолжает читать m_skinHue.value. Оставляем цвет викинга без изменений.
            _skin.gameObject.SetActive(!show);
            _title.SetActive(!show);
            // Единственный окрас виден без стрелок. При переходе с геймпада пропускаем эту строку.
            foreach (var (control, up) in _links)
            {
                if (control == null) continue;
                var nav = control.navigation;
                Selectable target = !show ? _skin : editable ? _row.Previous :
                    up ? _skin.navigation.selectOnUp : _skin.navigation.selectOnDown;
                if (up) nav.selectOnUp = target;
                else nav.selectOnDown = target;
                control.navigation = nav;
            }
        }
    }
}
