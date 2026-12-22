using System.Collections.Generic;
using System.Linq;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.UI;

namespace ValheimFurryProject;

internal static partial class SpeciesMenu
{
    private sealed class AppearanceControls
    {
        private readonly SpeciesPanel.ChoiceRow _gender, _hair;
        private readonly Slider[] _channels = new Slider[3];
        private readonly Text[] _values = new Text[3];
        private readonly Image _swatch;
        private readonly List<ItemDrop> _styles = new();
        private readonly List<string> _names = new();
        internal DevAppearance Draft { get; private set; } = null!;
        internal bool RemovesBeard => Draft.ClearsBeard && _owner!.GetPlayerModel() == 0;

        internal AppearanceControls(GameObject panel, bool compact)
        {
            _gender = new SpeciesPanel.ChoiceRow(panel, Loc.T("furheim_dev_gender"), 40, _ => ToggleGender());
            _hair = new SpeciesPanel.ChoiceRow(panel, Loc.T("furheim_dev_hair"), -16, CycleHair);
            var title = SpeciesPanel.AddText(panel, Loc.T("furheim_dev_color"), -64, 24, 18, TextAnchor.MiddleCenter, 242);
            title.color = GUIManager.Instance.ValheimOrange;
            var sample = new GameObject("HairColor", typeof(RectTransform), typeof(Image));
            sample.transform.SetParent(panel.transform, false);
            _swatch = sample.GetComponent<Image>();
            _swatch.raycastTarget = false;
            _swatch.rectTransform.anchoredPosition = new Vector2(149, -64);
            _swatch.rectTransform.sizeDelta = new Vector2(40, 22);

            Color[] tints = { new(1, .38f, .3f), new(.5f, .9f, .4f), new(.38f, .66f, 1) };
            for (int axis = 0; axis < 3; axis++)
            {
                int channel = axis;
                float y = compact ? -91 - axis * 28 : -96 - axis * 33;
                string name = "RGB"[axis].ToString();
                var label = SpeciesPanel.AddText(panel, name, y, 26, 18, TextAnchor.MiddleCenter, 32);
                label.rectTransform.anchoredPosition = new Vector2(-149, y);
                label.color = tints[axis];
                _values[axis] = SpeciesPanel.AddText(panel, "", y, 26, 17, TextAnchor.MiddleCenter, 44);
                _values[axis].rectTransform.anchoredPosition = new Vector2(149, y);

                var slider = SpeciesPanel.MakeSlider(panel, "HairColor" + name, 0, y, 236, 0, 255);
                slider.fillRect.GetComponent<Image>().color = tints[axis];
                slider.onValueChanged.AddListener(value => ChangeColor(channel, value));
                _channels[axis] = slider;
            }
        }

        internal void Begin(Player player)
        {
            Draft = new DevAppearance(player);
            _styles.Clear();
            var barber = PlayerCustomizaton.m_barberInstance;
            if (barber != null && barber.LoadHair())
            {
                // Список парикмахера остаётся привязанным к текущей модели, а не к черновику.
                _styles.AddRange(barber.m_hairs.Where(item => item != null &&
                    (item == barber.m_noHair || item.m_itemData.m_shared.m_toolTier <= barber.m_hairToolTier)));
            }
            else if (ObjectDB.instance != null)
            {
                _styles.AddRange(ObjectDB.instance.GetAllItems(ItemDrop.ItemData.ItemType.Customization, "Hair")
                    .Where(item => !item.name.Contains("_") && item.m_itemData.m_shared.m_toolTier == 0)
                    .OrderByDescending(item => item.name == "HairNone").ThenBy(Label));
            }
            if (_styles.Count == 0 || (_styles[0].name != "HairNone" && (barber == null || _styles[0] != barber.m_noHair)))
            {
                Plugin.Log.LogWarning("[SpeciesMenu] Hair catalog is unavailable. Keeping the current hairstyle.");
                _styles.Clear();
            }
            for (int i = 0; i < _channels.Length; i++)
                _channels[i].SetValueWithoutNotify(Draft.HairColor[i] * 255);
            RefreshColor();
        }

        private static string Label(ItemDrop item) => Localization.instance.Localize(item.m_itemData.m_shared.m_name);

        internal void Refresh()
        {
            _gender.Show(Loc.T(Draft.Model == 1 ? "furheim_dev_female" : "furheim_dev_male"), CanEdit);
            if (_styles.Count > 0) Haircuts.UpdatePicker(_styles, _draft, Draft.Model);
            _names.Clear();
            foreach (var item in _styles) _names.Add(item.name);

            // Скрытую сохранённую причёску не стираем при переборе видов и моделей.
            if (!Haircuts.Compatible(Draft.Hair, _draft, Draft.Model)) Draft.Hair = _owner!.GetHair();
            int index = _names.IndexOf(Draft.Hair);
            string hair = index >= 0 ? Label(_styles[index]) : Loc.T("furheim_dev_hidden_hair");
            _hair.Show(hair, CanEdit && _names.Count > 0 && (_names.Count > 1 || index < 0));
        }

        private void ToggleGender()
        {
            if (!CanEdit) return;
            Draft.Model = Draft.Model == 1 ? 0 : 1;
            RefreshEditor();
        }

        private void CycleHair(int direction)
        {
            if (!CanEdit) return;
            Draft.Hair = SpeciesSelection.Step(_names, Draft.Hair, direction);
            RefreshEditor();
        }

        private void ChangeColor(int channel, float value)
        {
            if (!CanEdit) return;
            Draft.HairColor[channel] = value / 255f;
            RefreshColor();
            RefreshActions();
        }

        private void RefreshColor()
        {
            _swatch.color = Utils.Vec3ToColor(Draft.HairColor);
            for (int i = 0; i < _values.Length; i++) _values[i].text = _channels[i].value.ToString("0");
        }
    }
}
