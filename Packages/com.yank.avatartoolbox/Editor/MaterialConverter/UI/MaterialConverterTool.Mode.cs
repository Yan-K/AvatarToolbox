using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>Copy or Replace with the settings of that mode only, how much goes over, and the big button that becomes the bar while it works.</summary>
    internal sealed partial class MaterialConverterTool
    {
        /// <summary>What replacing the ticked ones means, worked out in the background.</summary>
        sealed class ReplaceFacts
        {
            public int inModels, readOnly, variants;
        }

        [NonSerialized] VisualElement _how, _amount, _copyRows, _replaceRows, _modelsRow, _readOnlyRow, _goBlock, _busyLine;
        [NonSerialized] Button _copyButton, _replaceButton, _go, _cancel;
        [NonSerialized] Label _says, _amountSays, _folderProblem, _variantsLine, _warn, _modelsLabel, _readOnlyLabel;
        [NonSerialized] DropdownField _saveTo, _models, _readOnly, _accuracy;
        [NonSerialized] TextField _ending;
        [NonSerialized] Toggle _assign, _backup;
        [NonSerialized] ProgressLine _progress;
        [NonSerialized] ReplaceFacts _shownFacts;                  // null = nothing known yet
        [NonSerialized] IEnumerator<bool> _facts;                  // under way
        [NonSerialized] bool _factsDue;

        // ── Building ──

        /// <param name="long">The label of the row is wider: "In FBX or Package (2)".</param>
        static VisualElement Row(Label label, VisualElement control, bool @long = false)
        {
            label.AddToClassList("ymc-row__label");
            label.EnableInClassList("ymc-row__label--long", @long);
            control.AddToClassList("ymc-row__control");
            return YanKUI.Box("ymc-setting", label, control);
        }

        static VisualElement Row(string text, VisualElement control, bool @long = false) => Row(YanKUI.Text(text), control, @long);

        static DropdownField Choice(IEnumerable<string> names, int index, Action<int> picked)
        {
            var field = new DropdownField(names.ToList(), Mathf.Max(0, index));
            field.RegisterValueChangedCallback(_ => { if (field.index >= 0) picked(field.index); });
            return field;
        }

        VisualElement BuildMode()
        {
            _copyButton = YanKUI.Button(null, T("ymcCopy"), () => PickReplace(false));
            _replaceButton = YanKUI.Button(null, T("ymcReplace"), () => PickReplace(true));
            var segment = YanKUI.Segment(_copyButton, _replaceButton);
            segment.AddToClassList("yk-segment--wide");
            segment.AddToClassList("ymc-mode");
            segment.RegisterCallback<GeometryChangedEvent>(_ => WholeHalves(segment));
            _says = YanKUI.Text(null, "ymc-says");

            _saveTo = new DropdownField();
            _saveTo.RegisterValueChangedCallback(_ => PickSaveTo(_saveTo.index));
            _folderProblem = YanKUI.Text(T("ymcBadFolder"), "ymc-problem");
            _ending = new TextField { isDelayed = true };
            _ending.RegisterValueChangedCallback(e => SetEnding(e.newValue));
            _assign = YanKUI.Check(T("ymcAssignCopies"), true, on => { _settings.AssignCopies.Value = on; RefreshGo(); });
            _copyRows = YanKUI.Box("ymc-rows", Row(T("ymcSaveTo"), _saveTo), _folderProblem, Row(T("ymcNameEnding"), _ending), _assign);

            _modelsLabel = YanKUI.Text(null);
            _models = Choice(new[] { T("ymcMakeCopies"), T("ymcSkip") }, _settings.CannotReplace.Value, i => _settings.CannotReplace.Value = i);
            _modelsRow = Row(_modelsLabel, _models, true);
            _readOnlyLabel = YanKUI.Text(null);
            _readOnly = Choice(new[] { T("ymcUnlock"), T("ymcSkip") }, _settings.ReadOnlyFiles.Value, i => _settings.ReadOnlyFiles.Value = i);
            _readOnlyRow = Row(_readOnlyLabel, _readOnly, true);
            _variantsLine = YanKUI.Text(null, "ymc-warn");
            _backup = YanKUI.Check(T("ymcBackup"), true, on => { _settings.Backup.Value = on; });
            _replaceRows = YanKUI.Box("ymc-rows", _modelsRow, _readOnlyRow, _variantsLine, _backup);

            return _how = YanKUI.Box("ymc-how", segment, _says, _copyRows, _replaceRows);
        }

        /// <summary>Copy gets a width of whole pixels, Replace the rest. UITK cuts a background with rounded corners into quarters; at a width between two pixels
        /// their diagonals leave hairline gaps, the dotted wedge right of "Copy" in a narrow window (shots b2–b4, 8-320 and 8-narrow).</summary>
        void WholeHalves(VisualElement segment)
        {
            float width = segment.contentRect.width, pixels = EditorGUIUtility.pixelsPerPoint;
            if (!(width > 0f) || !(pixels > 0f)) return;
            // Replace overlaps Copy by a pixel (yk-segment). When the switch itself is not whole, less than a pixel stays empty at its end.
            float copy = Mathf.Floor((width + 1f) / 2f * pixels) / pixels, replace = Mathf.Floor((width + 1f - copy) * pixels) / pixels;
            if (Same(_copyButton, copy) && Same(_replaceButton, replace)) return;
            foreach (var (button, basis) in new[] { (_copyButton, copy), (_replaceButton, replace) }) { button.style.flexGrow = 0f; button.style.flexBasis = basis; }
        }

        static bool Same(VisualElement e, float basis) => e.style.flexBasis.keyword == StyleKeyword.Undefined && Mathf.Abs(e.style.flexBasis.value.value - basis) < 0.001f;

        /// <summary>How much of a material goes over, the same for Copy and Replace.</summary>
        VisualElement BuildAmount()
        {
            _accuracy = Choice(new[] { T("ymcAccurate"), T("ymcMapOnly") }, 0, i => { _settings.MapOnly.Value = i == 1; RefreshMode(); });
            _amountSays = YanKUI.Text(null, "ymc-says");
            return _amount = YanKUI.Box("ymc-amount", Row(T("ymcMode"), _accuracy), _amountSays);
        }

        VisualElement BuildGo()
        {
            _warn = YanKUI.Text(null, "ymc-warn");
            _go = YanKUI.Primary(null, T("ymcConvert"), PressConvert);
            _go.AddToClassList("ymc-go__button");
            _progress = new ProgressLine();
            _cancel = YanKUI.Button(null, T("ymcCancel"), CancelWork);
            _cancel.AddToClassList("ymc-go__cancel");
            _busyLine = YanKUI.Box("ymc-busy", _progress, _cancel);
            return _goBlock = YanKUI.Box("ymc-go", _warn, _go, _busyLine);
        }

        // ── Copy ──

        bool FolderIsUsable(string folder) => OutputFolder.IsUsable(folder);

        /// <summary>Next to Original, the folder chosen last, Choose Folder…</summary>
        List<string> SaveToNames()
        {
            var names = new List<string> { T("ymcNextToOriginal") };
            string folder = _settings.OutputFolder.Value;
            if (!string.IsNullOrEmpty(folder)) names.Add(folder);
            names.Add(T("ymcChooseFolder"));
            return names;
        }

        void PickSaveTo(int index)
        {
            var names = SaveToNames();
            if (index == names.Count - 1)
            {
                // The dialog waits for the user, so not in the middle of the field's own event.
                _saveTo.schedule.Execute(() =>
                {
                    string picked = PickFolder(T("ymcSaveTo"));
                    if (picked != null) { _settings.OutputFolder.Value = picked; _settings.CustomFolder.Value = true; }
                    RefreshMode();
                    RefreshGo();
                });
                return;
            }
            if (index >= 0) _settings.CustomFolder.Value = index == 1;
            RefreshMode();
            RefreshGo();
        }

        /// <summary>The user's own, or the one of the target.</summary>
        string Ending
        {
            get
            {
                string own = _settings.NameEnding.Value;
                return !string.IsNullOrEmpty(own) ? own : Target?.Ending ?? "_Shader";
            }
        }

        /// <summary>Emptied, or the same as the target's: then it follows the target again.</summary>
        void SetEnding(string text)
        {
            text = (text ?? string.Empty).Trim();
            _settings.NameEnding.Value = text.Length == 0 || text == (Target?.Ending ?? "_Shader") ? string.Empty : text;
            // 2022.3 takes a delayed field's text only after the focus left: written back once it did.
            _ending.schedule.Execute(() => _ending.SetValueWithoutNotify(Ending));
        }

        // ── Replace ──

        internal void PickReplace(bool replace)
        {
            if (IsBusy || _settings.Replace.Value == replace) return;
            _settings.Replace.Value = replace;
            _factsDue = replace;
            RefreshMode();
            RefreshGo();
        }

        /// <summary>The counts beside the rows of Replace. Every so many rows it lets the window draw.</summary>
        void TickFacts() => WorkFacts(EditorApplication.timeSinceStartup + kTickTime);

        /// <summary>All at once, as the conversion starts.</summary>
        void FinishFacts() => WorkFacts(double.PositiveInfinity);

        void WorkFacts(double end)
        {
            if (_factsDue)
            {
                _factsDue = false;
                _facts = _settings.Replace.Value && Entries.Count > 0 ? WorkOutFacts(Entries.Where(e => e.Ticked).ToList()) : null;
                if (_facts == null) { _shownFacts = null; RefreshMode(); }
            }
            if (_facts == null) return;
            try
            {
                while (_facts.MoveNext()) if (EditorApplication.timeSinceStartup > end) return;
            }
            catch (Exception e) { Debug.LogException(e); }
            _facts = null;
            RefreshMode();
        }

        IEnumerator<bool> WorkOutFacts(List<Entry> ticked)
        {
            var index = new VariantIndex();
            while (index.Step(kTickTime / 2)) yield return true;
            var facts = new ReplaceFacts();
            var own = new HashSet<string>(ticked.Where(e => e.Found.Guid != null).Select(e => e.Found.Guid));
            var along = new HashSet<string>();
            foreach (var entry in ticked)
            {
                var found = entry.Found;
                if (!ReplaceScope.IsOwnFile(found.Guid, found.FileId)) facts.inModels++;
                else
                {
                    if (FileLock.IsReadOnly(found.Path)) facts.readOnly++;
                    foreach (string guid in index.Tree(found.Guid)) if (!own.Contains(guid)) along.Add(guid);
                }
                yield return true;
            }
            facts.variants = along.Count;
            _shownFacts = facts;
        }

        // ── Showing it ──

        void RefreshMode()
        {
            if (!IsShown) return;
            bool replace = _settings.Replace.Value;
            YanKUI.SetOn(_copyButton, !replace);
            YanKUI.SetOn(_replaceButton, replace);
            _says.text = T(replace ? "ymcReplaceSays" : "ymcCopySays");
            YanKUI.Show(_copyRows, !replace);
            YanKUI.Show(_replaceRows, replace);
            bool mapOnly = _settings.MapOnly.Value;
            _accuracy.SetValueWithoutNotify(_accuracy.choices[mapOnly ? 1 : 0]);
            _amountSays.text = T(mapOnly ? "ymcMapOnlySays" : "ymcAccurateSays");

            var names = SaveToNames();
            _saveTo.choices = names;
            bool custom = _settings.CustomFolder.Value && names.Count > 2;
            _saveTo.SetValueWithoutNotify(names[custom ? 1 : 0]);
            YanKUI.Show(_folderProblem, custom && !FolderIsUsable(_settings.OutputFolder.Value));
            if (_ending.focusController?.focusedElement != _ending) _ending.SetValueWithoutNotify(Ending);
            _assign.SetValueWithoutNotify(_settings.AssignCopies.Value);

            var facts = replace ? _shownFacts : null;
            _modelsLabel.text = T("ymcInModels", facts?.inModels ?? 0);
            YanKUI.Show(_modelsRow, facts != null && facts.inModels > 0);
            _models.SetValueWithoutNotify(_models.choices[Mathf.Clamp(_settings.CannotReplace.Value, 0, 1)]);
            _readOnlyLabel.text = T("ymcReadOnlyFiles", facts?.readOnly ?? 0);
            YanKUI.Show(_readOnlyRow, facts != null && facts.readOnly > 0);
            _readOnly.SetValueWithoutNotify(_readOnly.choices[Mathf.Clamp(_settings.ReadOnlyFiles.Value, 0, 1)]);
            _variantsLine.text = facts == null ? string.Empty : Count("ymcVariantsToo", facts.variants);
            YanKUI.Show(_variantsLine, facts != null && facts.variants > 0);
            _backup.SetValueWithoutNotify(_settings.Backup.Value);
        }

        /// <summary>Why the button can't be pressed in Play Mode; null when it can.</summary>
        string PlayModeWarning => !IsPlaying ? null : _settings.Replace.Value ? T("ymcPlayMode") : _settings.AssignCopies.Value ? T("ymcPlayModeCopies") : null;

        bool CanConvert => !IsBusy && Target != null && PlayModeWarning == null && Entries.Any(e => e.Ticked)
            && (_settings.Replace.Value || !_settings.CustomFolder.Value || FolderIsUsable(_settings.OutputFolder.Value));

        void RefreshGo()
        {
            if (!IsShown) return;
            bool replace = _settings.Replace.Value;
            int ticked = Entries.Count(e => e.Ticked);
            YanKUI.SetText(_go, ticked == 0 ? T(replace ? "ymcReplace" : "ymcConvert") : Count(replace ? "ymcReplaceCount" : "ymcConvertCount", ticked));
            _go.SetEnabled(CanConvert);
            string warning = IsBusy ? null : PlayModeWarning;
            _warn.text = warning ?? string.Empty;
            YanKUI.Show(_warn, warning != null);
            YanKUI.Show(_go, !IsBusy);
            YanKUI.Show(_busyLine, IsBusy);
            _cancel.SetEnabled(_job?.Run?.Stage != ConversionStage.Saving);
            if (_finder != null) _progress.Set(_finder.Total == 0 ? 0f : (float)_finder.Done / _finder.Total, T("ymcOf", _finder.Done, _finder.Total));
            else if (_job != null) ShowProgress();
        }
    }
}
