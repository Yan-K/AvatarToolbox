using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>The name a shader goes by in the list and in History.</summary>
    internal static class TargetChoice
    {
        /// <summary>The family's first shader goes by the family's name, so "Poiyomi" stays short and "URP Unlit" is not taken for "URP".</summary>
        public static string NameOf(ShaderFamily family, VariantInfo variant) =>
            variant != null && variant.displayName == null && variant.ownName == null && family is LilToonFamily ? LilName(variant.id)
            : variant?.displayName == null ? variant?.ownName ?? family.DisplayName : family.Variants().FirstOrDefault(v => v.canWrite && v.displayName != null)?.id == variant.id ? family.DisplayName : variant.displayName;

        /// <summary>lilToon's shaders that draw something else are named for it (ui.md §4: lilToon Fur); cutout, transparent and outline are the same lilToon.</summary>
        static string LilName(string id)
        {
            var s = LilShape.Of(id);
            string kind = s.fakeShadow ? "Fake Shadow" : s.furOnly ? "Fur Only" : s.fur ? "Fur" : s.gem ? "Gem" : s.refraction ? (s.blur ? "Refraction Blur" : "Refraction")
                : s.overlay ? "Overlay" : s.outlineOnly ? "Outline Only" : s.tess ? "Tessellation" : null;
            string name = "lilToon" + (s.lite ? " Lite" : s.multi ? " Multi" : "");
            return kind == null ? name : name + " " + kind;
        }
    }

    /// <summary>What the materials become: the 14 rows with their variants, or every shader of the project.</summary>
    internal sealed partial class MaterialConverterTool
    {
        const float kTargetRow = 24f;

        readonly List<TargetShader> _shaders = new List<TargetShader>();
        [NonSerialized] VisualElement _targetPane, _targetRows, _allFind, _allArea;
        [NonSerialized] ScrollView _targetScroll;
        [NonSerialized] ListView _shaderList;
        [NonSerialized] Label _targetTitle;
        [NonSerialized] Button _back;
        [NonSerialized] ToolbarSearchField _shaderSearch;
        [NonSerialized] bool _allShaders, _targetKnown;
        [NonSerialized] string _shaderText = string.Empty, _openRow;
        [NonSerialized] ConversionTarget _target;

        /// <summary>What was picked; null when nothing was, or it is no longer there. Then nothing else takes its place.</summary>
        ConversionTarget Target
        {
            get
            {
                if (_targetKnown) return _target;
                string id = _settings.Target.Value;
                _target = string.IsNullOrEmpty(id) ? null : TargetList.Find(id);
                _targetKnown = true;
                return _target;
            }
        }

        VisualElement BuildTargets()
        {
            _targetTitle = YanKUI.Text(T("ymcConvertTo"), "ymc-title__text");
            _back = YanKUI.Button(null, T("ymcBack"), () => ShowAllShaders(false));
            var title = YanKUI.Box("ymc-title", _targetTitle, _back);

            _targetRows = YanKUI.Box("ymc-targets");
            _targetScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            _targetScroll.AddToClassList("ymc-target-list");
            _targetScroll.Add(_targetRows);

            _shaderSearch = YanKUI.Search(_shaderText, text => { _shaderText = text; RefreshShaders(); });
            _allFind = YanKUI.Box("ymc-find", _shaderSearch);
            _allFind.AddToClassList("ymc-find--shaders");
            _shaderList = YanKUI.List(_shaders, kTargetRow, MakeShaderRow, (element, index) => ShowShaderRow(element, index));
            _shaderList.AddToClassList("ymc-target-list");

            _allArea = YanKUI.Box("ymc-all", YanKUI.Button(null, T("ymcAllShaders"), () => ShowAllShaders(true)));
            return _targetPane = YanKUI.Box("ymc-target-pane", title, _targetScroll, _allFind, _shaderList, _allArea);
        }

        void OnTargetsChanged()
        {
            _targetKnown = false;
            if (!IsShown) return;
            RefreshTargets();
            RefreshMode();
            RefreshGo();
            RefreshSettings();
        }

        void ShowAllShaders(bool on)
        {
            _allShaders = on;
            if (!on) { _shaderText = string.Empty; _shaderSearch.SetValueWithoutNotify(string.Empty); }
            RefreshTargets();
            if (on) _shaderSearch.schedule.Execute(() => (_shaderSearch.Q<TextField>() ?? (VisualElement)_shaderSearch).Focus());
        }

        static string NoteOf(TargetEntry entry)
        {
            switch (entry.note)
            {
                case TargetNote.NeedsUrp: return T("ymcNeedsUrp");
                case TargetNote.NeedsHdrp: return T("ymcNeedsHdrp");
                case TargetNote.NeedsBuiltIn: return T("ymcNeedsBuiltIn");
                case TargetNote.NeedsNewerUrp: return T("ymcNeedsNewerUrp", entry.urpMajor);
                case TargetNote.NotInstalled: return T("ymcNotInstalled");
                default: return null;
            }
        }

        void RefreshTargets()
        {
            if (!IsShown) return;
            _targetTitle.text = T(_allShaders ? "ymcAllShadersTitle" : "ymcConvertTo");
            YanKUI.Show(_back, _allShaders);
            YanKUI.Show(_targetScroll, !_allShaders);
            YanKUI.Show(_allArea, !_allShaders);
            YanKUI.Show(_allFind, _allShaders);
            YanKUI.Show(_shaderList, _allShaders);
            if (_allShaders) { RefreshShaders(); return; }

            _targetRows.Clear();
            var rows = TargetList.Rows();
            var target = Target;
            string picked = target?.id;
            // A variant that was picked before is shown where it is, also when the background reading finds it only later.
            if (_openRow == null && target != null) _openRow = rows.FirstOrDefault(r => r.variants.Any(v => v.id == picked))?.id ?? string.Empty;
            if (target != null && !rows.Any(r => r.id == picked || r.variants.Any(v => v.id == picked)))
            {
                _targetRows.Add(Group(T("ymcOther")));
                _targetRows.Add(TargetLine(target.entry, picked, null, false));
            }
            FamilyGroup? group = null;
            foreach (var row in rows)
            {
                if (group != row.group) { group = row.group; _targetRows.Add(Group(T(row.group == FamilyGroup.Toon ? "ymcToon" : "ymcGeneral"))); }
                bool open = row.variants.Count > 0 && _openRow == row.id;
                _targetRows.Add(TargetLine(row, picked, row.variants.Count > 0 ? (bool?)open : null, false));
                if (open) foreach (var variant in row.variants) _targetRows.Add(TargetLine(variant, picked, null, true));
            }
        }

        static VisualElement Group(string text) => YanKUI.Box("ymc-group", YanKUI.Text(text, "ymc-group__text"));

        /// <param name="open">Null = it has no variants to show.</param>
        VisualElement TargetLine(TargetEntry entry, string picked, bool? open, bool variant)
        {
            var line = YanKUI.Box("ymc-to");
            line.EnableInClassList("ymc-to--variant", variant);
            line.EnableInClassList("ymc-to--on", entry.id == picked);
            line.EnableInClassList("ymc-to--gone", !entry.CanPick);
            if (!variant)
            {
                var arrow = YanKUI.Box("ymc-to__open");
                if (open != null)
                {
                    arrow.Add(new YanKIcon(open.Value ? "down" : "right", 10f));
                    // Only opens; picking is the rest of the line.
                    arrow.RegisterCallback<ClickEvent>(e =>
                    {
                        e.StopPropagation();
                        if (IsBusy) return;
                        _openRow = open.Value ? string.Empty : entry.id;
                        RefreshTargets();
                    });
                }
                line.Add(arrow);
            }
            line.Add(YanKUI.Text(entry.name, "ymc-to__name"));
            string note = NoteOf(entry);
            if (note != null) line.Add(YanKUI.Text(note, "ymc-to__note"));
            line.RegisterCallback<ClickEvent>(_ => PickTarget(entry));
            return line;
        }

        // ── All Shaders ──

        VisualElement MakeShaderRow()
        {
            var line = YanKUI.Box("ymc-to", YanKUI.Text(null, "ymc-to__name"), YanKUI.Text(null, "ymc-to__note"));
            line.AddToClassList("ymc-to--shader");
            line.RegisterCallback<ClickEvent>(_ =>
            {
                int index = line.userData is int i ? i : -1;
                if (index >= 0 && index < _shaders.Count) PickTarget(_shaders[index]);
            });
            return line;
        }

        void ShowShaderRow(VisualElement line, int index)
        {
            line.userData = index;
            if (index < 0 || index >= _shaders.Count) return;
            var shader = _shaders[index];
            var labels = line.Query<Label>().ToList();
            labels[0].text = shader.name;
            string note = NoteOf(shader);
            labels[1].text = note ?? string.Empty;
            YanKUI.Show(labels[1], note != null);
            line.EnableInClassList("ymc-to--on", shader.id == Target?.id);
            line.EnableInClassList("ymc-to--gone", !shader.CanPick);
        }

        /// <summary>Hidden ones only when they are searched for.</summary>
        void RefreshShaders()
        {
            if (!IsShown) return;
            _shaders.Clear();
            bool searching = _shaderText.Length > 0;
            foreach (var shader in TargetList.AllShaders())
                if (searching ? shader.name.IndexOf(_shaderText, StringComparison.OrdinalIgnoreCase) >= 0 : !shader.hidden) _shaders.Add(shader);
            _shaderList.RefreshItems();
        }

        // ── Picking ──

        /// <summary>The results of the last conversion go: they were of another target.</summary>
        internal void PickTarget(TargetEntry entry)
        {
            if (IsBusy || entry == null || !entry.CanPick) return;
            bool same = entry.id == Target?.id;
            _settings.Target.Value = entry.id;
            _targetKnown = false;
            if (!same) ClearResults();
            if (_allShaders) ShowAllShaders(false);
            else RefreshTargets();
            RefreshMode();
            RefreshGo();
        }

        /// <summary>For tests: by what YMC_Target keeps.</summary>
        internal void PickTarget(string id) => PickTarget(TargetList.Find(id)?.entry);
    }
}
