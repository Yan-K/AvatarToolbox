using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;
using G = YanK.PoseEditor.PoseSettingGroup;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The tool's settings: the few that are used often, and under Advanced everything else <see cref="PoseView"/> has. It lies inside
    /// the window and stays open while the user looks at the Scene view or chooses a colour; a click beside it closes it.
    /// </summary>
    internal sealed class PoseViewPanel : VisualElement
    {
        private const string kAdvancedKey = "YanK.PoseEditor.ViewAdvanced";

        private readonly VisualElement _card, _under;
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

            var list = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            list.AddToClassList("pe-panel__list");
            _card.Add(list);
            var options = PoseView.All.Concat(PoseView.Posing).Append(PoseView.MuscleNumbers).Where(s => !PoseView.HasControl(s)).ToArray();

            list.Add(Heading(NameOf(G.Files)));
            list[0].AddToClassList("pe-panel__heading--first");
            list.Add(FolderLine());
            foreach (var each in PoseView.Files) list.Add(Line(each));
            var autosave = new Toggle();
            autosave.RegisterValueChangedCallback(e =>
            {
                PoseAutosave.On = e.newValue;
                Refresh();
            });
            _refresh += () => autosave.SetValueWithoutNotify(PoseAutosave.On);
            list.Add(Line(T("ypeAutosave", "Keep Unsaved Poses After a Crash"), autosave, () => !PoseAutosave.On, _ => autosave.value = true));

            Section(list, G.View, options);
            foreach (var each in switches) list.Add(Line(each));
            list.Add(Line(PoseToolbar.Shown));
            Section(list, G.Look, options);
            Section(list, G.Posing, options);

            var advanced = new VisualElement();
            foreach (var group in options.Where(s => s.Advanced).Select(s => s.Group).Distinct()) Section(advanced, group, options);
            list.Add(Opener(T("ypeAdvanced", "Advanced"), advanced));
            list.Add(advanced);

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

        // ── Its parts ──

        private static string NameOf(G group)
        {
            switch (group)
            {
                case G.Files: return T("ypeGroupFiles", "Files");
                case G.View: return T("ypeGroupView", "View");
                case G.Look: return T("ypeGroupStyle", "Look");
                case G.Posing: return T("ypeGroupPosing", "Posing");
                case G.Show: return T("ypeGroupShow", "Show");
                case G.Several: return T("ypeGroupSeveral", "Several Characters");
                case G.Dragging: return T("ypeGroupDragging", "Dragging");
                default: return T("ypeGroupColors", "Colors");
            }
        }

        private static Label Heading(string text)
        {
            var label = new Label(text);
            label.AddToClassList("pe-panel__heading");
            return label;
        }

        /// <summary>The options of a group below its name; colours that belong together share a line.</summary>
        private void Section(VisualElement parent, G group, IEnumerable<PoseSetting> options)
        {
            parent.Add(Heading(NameOf(group)));
            foreach (var line in options.Where(s => s.Group == group).GroupBy(s => (s as PoseSwatch)?.Line ?? s.Key))
                parent.Add(line.First() is PoseSwatch swatch ? Line(swatch.Line ?? swatch.Label, line.Cast<PoseSwatch>().ToArray()) : Line(line.First()));
        }

        /// <summary>A title that opens and closes what is below it, and stays as the user leaves it.</summary>
        private static VisualElement Opener(string text, VisualElement part)
        {
            PoseIcon down = new PoseIcon("down", 11f), right = new PoseIcon("right", 11f);
            void Open(bool open)
            {
                part.EnableInClassList("pe-hidden", !open);
                down.EnableInClassList("pe-hidden", !open);
                right.EnableInClassList("pe-hidden", open);
            }
            var button = new Button(() =>
            {
                bool open = !EditorPrefs.GetBool(kAdvancedKey, false);
                EditorPrefs.SetBool(kAdvancedKey, open);
                Open(open);
            });
            button.AddToClassList("pe-panel__opener");
            button.Add(down);
            button.Add(right);
            button.Add(Heading(text));
            Open(EditorPrefs.GetBool(kAdvancedKey, false));
            return button;
        }

        // ── Its lines ──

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
                default:
                    var slider = (PoseSlider)setting;
                    var style = new NumberStyle(1f, 0f, slider.Max - slider.Min < 10f ? 1 : 0, slider.Unit == "%" || slider.Unit == "×" ? slider.Unit : " " + slider.Unit, PoseView.WordForZero(slider));
                    var row = new PoseRow(new VisualElement(), null, slider.Min, slider.Max, slider.Min, style);
                    row.AddToClassList("pe-panel__slide");
                    row.Changed += value => slider.Value = (float)Math.Round(value, style.Digits);
                    row.ResetRequested += slider.Reset;
                    _refresh += () => row.Set(slider.Value);
                    control = row;
                    break;
            }
            var line = Line(setting.Label, control, () => !setting.IsDefault, _ => setting.Reset());
            _refresh += () => line.EnableInClassList("pe-hidden", PoseView.IsIdle(setting));
            return line;
        }

        private VisualElement Line(PoseSwitch each)
        {
            // While the loaded poses show, the window says so.
            var box = new Toggle { tooltip = each == PoseEditorWindow.StartSwitch ? null : each.Tip };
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
            return Line(each.Label, box);
        }

        /// <summary>Colours next to each other, each named by its tooltip.</summary>
        private VisualElement Line(string text, PoseSwatch[] swatches)
        {
            var row = new VisualElement();
            row.AddToClassList("pe-panel__colors");
            foreach (var swatch in swatches)
            {
                // Several have no room for the dropper: the picker they open has one.
                var field = new ColorField { showAlpha = false, showEyeDropper = swatches.Length == 1, tooltip = swatch.Label };
                field.AddToClassList("pe-panel__color");
                field.EnableInClassList("pe-panel__color--next", row.childCount > 0);
                field.RegisterValueChangedCallback(e => swatch.Value = e.newValue);
                _refresh += () => field.SetValueWithoutNotify(swatch.Value);
                row.Add(field);
            }
            return Line(text, row, () => swatches.Any(s => !s.IsDefault), button => Reset(button, swatches.Where(s => !s.IsDefault).ToArray()));
        }

        /// <summary>One changed colour goes back at once; of several the user says which.</summary>
        private static void Reset(VisualElement under, PoseSwatch[] changed)
        {
            if (changed.Length == 1)
            {
                changed[0].Reset();
                return;
            }
            var menu = new GenericMenu();
            foreach (var swatch in changed) menu.AddItem(new GUIContent(swatch.Label), false, swatch.Reset);
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(T("ypeResetAll", "All")), false, () => PoseView.Together(() =>
            {
                foreach (var swatch in changed) swatch.Reset();
            }));
            PoseEditorWindow.Drop(menu, under);
        }

        /// <summary>Where poses are saved: always the same folder, or the one used last.</summary>
        private VisualElement FolderLine()
        {
            var name = new Label();
            name.AddToClassList("pe-button__text");
            var button = new Button(() =>
            {
                if (PoseEditorWindow.ChooseDefaultFolder()) Refresh();
            });
            button.AddToClassList("pe-button");
            button.AddToClassList("pe-panel__folder");
            button.Add(name);
            bool IsSet() => !string.IsNullOrEmpty(PoseEditorWindow.DefaultFolder);
            _refresh += () =>
            {
                name.text = IsSet() ? Path.GetFileName(PoseEditorWindow.DefaultFolder) + "/" : T("ypeLastUsedFolder", "Last Used");
                button.tooltip = PoseEditorWindow.DefaultFolder;
            };
            return Line(T("ypeDefaultFolder", "Default Save Location"), button, IsSet, _ =>
            {
                PoseEditorWindow.DefaultFolder = string.Empty;
                Refresh();
            });
        }

        /// <param name="changed">Whether there is something to reset. null: there never is.</param>
        /// <param name="reset">Gets the button that was clicked.</param>
        private VisualElement Line(string text, VisualElement control, Func<bool> changed = null, Action<VisualElement> reset = null)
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
            Button back = null;
            back = new Button(() => reset?.Invoke(back)) { tooltip = T("ypeReset", "Reset") };
            back.AddToClassList("pe-button");
            back.AddToClassList("pe-button--flat");
            back.Add(new PoseIcon("reset", 11f));
            _refresh += () => back.style.visibility = changed != null && changed() ? Visibility.Visible : Visibility.Hidden;
            line.Add(back);
            return line;
        }
    }
}
