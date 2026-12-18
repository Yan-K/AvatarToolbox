using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// What shows in the Scene view, and how: everything <see cref="PoseView"/> has, by itself. It lies inside the window and stays
    /// open while the user looks at the Scene view or chooses a colour; a click beside it closes it.
    /// </summary>
    internal sealed class PoseViewPanel : VisualElement
    {
        private readonly VisualElement _card, _under;
        private readonly Button[] _presets;
        /// <summary>Brings the controls up to date.</summary>
        private Action _refresh;

        public event Action Closed;

        /// <param name="under">The button it hangs below.</param>
        /// <param name="switches">What is on or off for now, not kept as an option.</param>
        public PoseViewPanel(VisualElement under, params PoseSwitch[] switches)
        {
            _under = under;
            AddToClassList("pe-panel");
            _card = new VisualElement();
            _card.AddToClassList("pe-panel__card");
            Add(_card);

            var top = new VisualElement();
            top.AddToClassList("pe-segment");
            top.AddToClassList("pe-segment--wide");
            _presets = PoseView.Presets.Select(preset =>
            {
                var button = new Button(preset.Apply) { text = preset.Name };
                button.AddToClassList("pe-button");
                top.Add(button);
                return button;
            }).ToArray();
            _presets[0].AddToClassList("pe-segment__first");
            _presets[_presets.Length - 1].AddToClassList("pe-segment__last");
            _card.Add(top);

            var list = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            list.AddToClassList("pe-panel__list");
            _card.Add(list);
            PoseSettingGroup? last = null;
            foreach (var setting in PoseView.All)
            {
                if (last != setting.Group) list.Add(Heading(NameOf(setting.Group)));
                last = setting.Group;
                list.Add(Line(setting));
            }
            // Neither of these nor of the posing: what is above and below leaves them alone.
            list.Add(Heading(T("ypeGroupScene", "Scene View")));
            list.Add(Line(PoseToolbar.Shown));
            foreach (var each in switches)
            {
                var box = new Toggle { tooltip = each.Tip };
                box.RegisterValueChangedCallback(e =>
                {
                    each.Set(e.newValue);
                    Refresh();
                });
                _refresh += () =>
                {
                    box.SetValueWithoutNotify(each.IsOn);
                    box.SetEnabled(each.CanSet);
                };
                list.Add(Line(each.Label, box, null));
            }
            // Not of the view, and left alone by what is above and below.
            list.Add(Heading(T("ypeGroupPosing", "Posing")));
            foreach (var setting in PoseView.Posing)
                if (!PoseView.HasControl(setting)) list.Add(Line(setting));
            list.Add(Line(PoseView.MuscleNumbers));
            var autosave = new Toggle();
            autosave.RegisterValueChangedCallback(e => PoseAutosave.On = e.newValue);
            _refresh += () => autosave.SetValueWithoutNotify(PoseAutosave.On);
            list.Add(Line(T("ypeAutosave", "Keep Unsaved Poses After a Crash"), autosave, null));

            var reset = new Button(PoseView.ResetAll) { text = T("ypeResetView", "Reset the View") };
            reset.AddToClassList("pe-button");
            _card.Add(reset);
            _refresh += () => reset.SetEnabled(PoseView.All.Any(s => !s.IsDefault));

            RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.target == this) Closed?.Invoke();
            });
            RegisterCallback<GeometryChangedEvent>(_ => Place());
            Refresh();
        }

        public void Refresh() => _refresh?.Invoke();

        private void Place()
        {
            float below = this.WorldToLocal(_under.worldBound).yMax + 3f;
            _card.style.top = below;
            _card.style.maxHeight = Mathf.Max(160f, layout.height - below - 8f);
        }

        private static string NameOf(PoseSettingGroup group)
        {
            switch (group)
            {
                case PoseSettingGroup.Style: return T("ypeGroupStyle", "Look");
                case PoseSettingGroup.Show: return T("ypeGroupShow", "Show");
                case PoseSettingGroup.Distance: return T("ypeGroupDistance", "Distance");
                case PoseSettingGroup.Handles: return T("ypeGroupHandles", "Arrows and Rings");
                default: return T("ypeGroupColors", "Colors");
            }
        }

        private static Label Heading(string text)
        {
            var label = new Label(text);
            label.AddToClassList("pe-panel__heading");
            return label;
        }

        private VisualElement Line(PoseSetting setting)
        {
            VisualElement control;
            switch (setting)
            {
                case PoseToggle toggle:
                    var box = new Toggle();
                    box.RegisterValueChangedCallback(e => toggle.Value = e.newValue);
                    _refresh += () => box.SetValueWithoutNotify(toggle.Value);
                    control = box;
                    break;
                case PoseChoice choice:
                    var names = new List<string>(choice.Names);
                    var drop = new DropdownField(names, choice.Value);
                    drop.RegisterValueChangedCallback(_ => choice.Value = drop.index);
                    _refresh += () => drop.SetValueWithoutNotify(names[choice.Value]);
                    control = drop;
                    break;
                case PoseSlider slider:
                    var style = new NumberStyle(1f, 0f, slider.Max - slider.Min < 10f ? 1 : 0, slider.Unit == "%" || slider.Unit == "×" ? slider.Unit : " " + slider.Unit);
                    var row = new PoseRow(new VisualElement(), null, slider.Min, slider.Max, slider.Min, style);
                    row.AddToClassList("pe-panel__slide");
                    row.Changed += value => slider.Value = (float)Math.Round(value, style.Digits);
                    row.ResetRequested += slider.Reset;
                    _refresh += () => row.Set(slider.Value);
                    control = row;
                    break;
                default:
                    var swatch = (PoseSwatch)setting;
                    var field = new ColorField { showAlpha = false };
                    field.RegisterValueChangedCallback(e => swatch.Value = e.newValue);
                    _refresh += () => field.SetValueWithoutNotify(swatch.Value);
                    control = field;
                    break;
            }
            return Line(setting.Label, control, setting);
        }

        private VisualElement Line(string text, VisualElement control, PoseSetting setting)
        {
            var line = new VisualElement();
            line.AddToClassList("pe-panel__line");
            var label = new Label(text) { tooltip = text };
            label.AddToClassList("pe-panel__label");
            // A long name may go as far as the box.
            control.AddToClassList(control is Toggle ? "pe-panel__toggle" : "pe-panel__control");
            line.Add(label);
            line.Add(control);
            // Keeps its place when there is nothing to reset.
            var reset = new Button(() => setting?.Reset()) { tooltip = T("ypeReset", "Reset") };
            reset.AddToClassList("pe-button");
            reset.AddToClassList("pe-button--flat");
            reset.Add(new PoseIcon("reset", 11f));
            _refresh += () => reset.style.visibility = setting != null && !setting.IsDefault ? Visibility.Visible : Visibility.Hidden;
            line.Add(reset);
            return line;
        }
    }
}
