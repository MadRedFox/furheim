using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace ValheimFurryProject;

internal static class SpeciesPanel
{
    internal sealed class BodyControls
    {
        private readonly GameObject _body;
        private readonly Slider _height, _mass;
        private readonly Text _heightValue, _massValue;
        private readonly System.Action<BodyProportions> _changed;

        internal Slider Height => _height;

        internal BodyControls(GameObject panel, float center, System.Action<BodyProportions> changed)
        {
            _changed = changed;
            _body = new GameObject("Proportions", typeof(RectTransform));
            _body.transform.SetParent(panel.transform, false);
            (_height, _heightValue) = BodyRow("furheim_ui_height", center + 19, BodyProportions.MinHeight, BodyProportions.MaxHeight, 100);
            (_mass, _massValue) = BodyRow("furheim_ui_mass", center - 19, BodyProportions.MinMass, BodyProportions.MaxMass, 0);
        }

        private (Slider, Text) BodyRow(string key, float y, int min, int max, int reset)
        {
            var label = AddText(_body, Loc.T(key), y, 31, 18, TextAnchor.MiddleLeft, 104);
            label.rectTransform.anchoredPosition = new Vector2(-124, y);
            label.color = GUIManager.Instance.ValheimOrange;
            var slider = MakeSlider(_body, key, 15, y, 165, min, max);
            slider.onValueChanged.AddListener(_ => ChangeBody());
            var button = AddButton(_body, "", 142, y, 76, () => slider.value = reset, 33);
            var value = button.GetComponentInChildren<Text>(true);
            value.resizeTextForBestFit = true;
            value.resizeTextMinSize = 13;
            value.resizeTextMaxSize = 18;
            return (slider, value);
        }

        private void ChangeBody()
        {
            if (!_body.activeInHierarchy) return;
            var value = new BodyProportions((int)_height.value, (int)_mass.value);
            ShowValues(value);
            _changed(value);
        }

        private void ShowValues(BodyProportions value)
        {
            _heightValue.text = value.Height + "%";
            _massValue.text = value.Mass.ToString("+0;-0;0");
        }

        internal void Show(bool visible, BodyProportions value)
        {
            _body.SetActive(visible);
            if (!visible) return;
            _height.SetValueWithoutNotify(value.Height);
            _mass.SetValueWithoutNotify(value.Mass);
            ShowValues(value);
        }
    }

    internal static Slider MakeSlider(GameObject panel, string name, float x, float y, float width, int min, int max)
    {
        var go = DefaultControls.CreateSlider(new DefaultControls.Resources());
        go.name = name;
        go.transform.SetParent(panel.transform, false);
        var rect = (RectTransform)go.transform;
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, 26);
        var slider = go.GetComponent<Slider>();
        slider.minValue = min;
        slider.maxValue = max;
        slider.wholeNumbers = true;
        GUIManager.Instance.ApplySliderStyle(slider);
        return slider;
    }

    internal class ChoiceRow
    {
        private readonly Text _title, _value;
        internal readonly Button Previous, Next;

        internal ChoiceRow(GameObject panel, string title, float y, System.Action<int> cycle, bool compact = false)
        {
            float x = compact ? 105 : 149;
            float width = compact ? 170 : 246;
            float buttonWidth = compact ? 34 : 40;
            _title = AddText(panel, title, y + 14, 22, 17, TextAnchor.MiddleCenter, width);
            _title.color = GUIManager.Instance.ValheimOrange;
            _value = AddText(panel, "", y - 11, 27, 20, TextAnchor.MiddleCenter, width);
            _value.resizeTextMinSize = 13;
            _value.supportRichText = false;
            Previous = AddButton(panel, "<", -x, y, buttonWidth, () => cycle(-1), 38);
            Next = AddButton(panel, ">", x, y, buttonWidth, () => cycle(1), 38);
        }

        internal void Show(string value, bool canCycle, bool visible = true)
        {
            _title.gameObject.SetActive(visible);
            _value.gameObject.SetActive(visible);
            _value.text = value;
            Previous.gameObject.SetActive(visible && canCycle);
            Next.gameObject.SetActive(visible && canCycle);
        }
    }

    internal sealed class CoatRow(GameObject panel, float y, System.Action<int> cycle, bool compact = false)
        : ChoiceRow(panel, Loc.T("furheim_coat"), y, cycle, compact)
    {
        internal void Refresh(string code, bool editable, bool show = true)
        {
            bool visible = show && SpeciesManager.IsBeast(code);
            Show(visible ? SpeciesManager.GetCoatName(code) : "", editable && SpeciesManager.HasCoats(code), visible);
        }
    }

    internal static Text AddText(GameObject panel, string text, float y, float height,
        int size, TextAnchor alignment, float width = 360)
    {
        var go = GUIManager.Instance.CreateText(text, panel.transform,
            new Vector2(.5f, .5f), new Vector2(.5f, .5f), new Vector2(0, y),
            GUIManager.Instance.AveriaSerifBold, size, Color.white, true, Color.black, width, height, false);
        var label = go.GetComponent<Text>();
        label.alignment = alignment;
        label.horizontalOverflow = HorizontalWrapMode.Wrap;
        label.verticalOverflow = VerticalWrapMode.Truncate;
        label.resizeTextForBestFit = true;
        label.resizeTextMinSize = 16;
        label.resizeTextMaxSize = size;
        label.raycastTarget = false;
        return label;
    }

    internal static Button AddButton(GameObject panel, string text, float x, float y, float width,
        UnityAction click, float height = 44)
    {
        var go = GUIManager.Instance.CreateButton(text, panel.transform,
            new Vector2(.5f, .5f), new Vector2(.5f, .5f), new Vector2(x, y), width, height);
        go.SetActive(true);
        var button = go.GetComponent<Button>();
        button.onClick.AddListener(click);
        return button;
    }
}
