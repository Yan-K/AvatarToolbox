using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>The history page, and taking a conversion back.</summary>
    internal sealed partial class MaterialConverterTool
    {
        const float kHistoryRow = 26f;

        enum HistoryRowKind { Day, Record, Material }

        readonly struct HistoryRow
        {
            public readonly HistoryRowKind Kind;
            public readonly HistoryRecord Record;
            public readonly MaterialNote Note;
            public HistoryRow(HistoryRowKind kind, HistoryRecord record, MaterialNote note = null) { Kind = kind; Record = record; Note = note; }
        }

        /// <summary>One row on screen, with the parts of all kinds, as in the list of materials.</summary>
        sealed class HistoryView : VisualElement
        {
            public int Index = -1;
            public VisualElement Main, Child;
            public Button Opener, Restore;
            public readonly Label Day = YanKUI.Text(null, "ymc-day"), Time = YanKUI.Text(null, "ymc-time"), What = YanKUI.Text(null, "yk-name"),
                Kind = YanKUI.Text(null, "ymc-fact"), Textures = YanKUI.Text(null, "ymc-fact"), Size = YanKUI.Text(null, "ymc-fact"),
                Name = YanKUI.Text(null, "yk-name"), From = YanKUI.Text(null, "ymc-from");
            public readonly VisualElement Thumb = new VisualElement { pickingMode = PickingMode.Ignore };
        }

        readonly List<HistoryRow> _historyRows = new List<HistoryRow>();
        readonly List<HistoryView> _historyViews = new List<HistoryView>();
        [NonSerialized] VisualElement _historyPage, _noHistory;
        [NonSerialized] Label _historySize;
        [NonSerialized] ListView _historyList;
        [NonSerialized] string _openRecord;                        // folder of the one that is opened
        [NonSerialized] bool _historyThumbs;                       // some are still to come
        [NonSerialized] double _nextHistoryThumbs;

        // ── Asking ──

        /// <summary>Answers in place of the user, for tests: gets title and message, returns 0 for the first button, 1 for Cancel, 2 for the one between.</summary>
        internal static Func<string, string, int> Asker;

        static int Ask(string title, string message, string ok, string other = null) => Asker != null ? Asker(title, message)
            : other == null ? EditorUtility.DisplayDialog(title, message, ok, T("ymcCancel")) ? 0 : 1
            : EditorUtility.DisplayDialogComplex(title, message, ok, T("ymcCancel"), other);

        // ── The page ──

        VisualElement BuildHistory()
        {
            _historyViews.Clear();
            _historyList = YanKUI.List(_historyRows, kHistoryRow, MakeHistoryRow, (element, index) => ShowHistoryRow((HistoryView)element, index));
            _historyList.unbindItem = (element, _) => ((HistoryView)element).Index = -1;
            _noHistory = YanKUI.Empty("history", T("ymcNoHistory"));
            AddClock(_noHistory.Q<YanKIcon>(), 56f);
            _historySize = YanKUI.Text(null, "ymc-history__size");
            return YanKUI.Box("ymc-history", _historyList, _noHistory, YanKUI.Box("ymc-history__foot", YanKUI.Space(), _historySize));
        }

        /// <summary>The shared icons have no clock yet, so it is drawn into the empty one.</summary>
        static Mark AddClock(YanKIcon into, float size)
        {
            var clock = new Mark(size, 0.088f) { pickingMode = PickingMode.Ignore };
            clock.Set("history");
            into.Add(clock);
            return clock;
        }

        VisualElement MakeHistoryRow()
        {
            var view = new HistoryView();
            view.AddToClassList("yk-item");
            view.AddToClassList("ymc-item");
            view.Thumb.AddToClassList("ymc-thumb");
            view.Opener = YanKUI.Flat("right", () => OpenRecord(view.Index), null, 8f);
            view.Opener.AddToClassList("ymc-opener");
            view.Restore = YanKUI.Button(null, T("ymcRestore"), () => { if (RecordAt(view.Index) is HistoryRecord record) AskRestore(record); });
            view.Restore.AddToClassList("ymc-restore");
            view.Main = YanKUI.Box("ymc-main", view.Opener, view.Time, view.What, view.Kind, view.Textures, view.Size, view.Restore,
                YanKUI.Flat("trash", () => { if (RecordAt(view.Index) is HistoryRecord record) AskDelete(record); }, T("ymcDelete")));
            view.Child = YanKUI.Box("ymc-main", view.Thumb, view.Name, view.From);
            view.Add(view.Day);
            view.Add(view.Main);
            view.Add(view.Child);
            view.RegisterCallback<ClickEvent>(e =>
            {
                if (RecordAt(view.Index) == null) return;
                for (var at = e.target as VisualElement; at != null && at != view; at = at.parent) if (at is Button) return;
                var row = _historyRows[view.Index];
                if (row.Kind == HistoryRowKind.Record) OpenRecord(view.Index);
                else if (row.Kind == HistoryRowKind.Material && Shown(row.Note) is Material material) EditorGUIUtility.PingObject(material);
            });
            view.RegisterCallback<ContextClickEvent>(e =>
            {
                if (!(RecordAt(view.Index) is HistoryRecord record)) return;
                YanKUI.Drop(RecordMenu(record), new Rect(e.mousePosition, Vector2.zero));
                e.StopPropagation();
            });
            _historyViews.Add(view);
            return view;
        }

        /// <summary>Null for a day.</summary>
        HistoryRecord RecordAt(int index) => index >= 0 && index < _historyRows.Count && _historyRows[index].Kind != HistoryRowKind.Day ? _historyRows[index].Record : null;

        static Material Shown(MaterialNote note) => note.result.Load() ?? note.source.Load();
        /// <summary>A conversion that Unity ended in the middle has no materials written down, only the files it was going to change.</summary>
        static int CountOf(HistoryRecord record) => record.materials.Count > 0 ? record.materials.Count : record.files.Count(f => f.existed);
        static string KindOf(HistoryRecord record) => T(record.kind == HistoryKind.Copies ? "ymcCopies" : record.kind == HistoryKind.Replaced ? "ymcReplaced" : "ymcRestored");

        static string DayOf(DateTime day) => day.Date == DateTime.Today ? T("ymcToday") : day.Date == DateTime.Today.AddDays(-1) ? T("ymcYesterday") : day.ToString("d", CultureInfo.CurrentCulture);

        void RefreshHistory()
        {
            if (!IsShown || _historyList == null) return;
            _historyRows.Clear();
            DateTime? day = null;
            foreach (var record in BackupStore.Records)
            {
                if (day != record.Time.Date) { day = record.Time.Date; _historyRows.Add(new HistoryRow(HistoryRowKind.Day, record)); }
                _historyRows.Add(new HistoryRow(HistoryRowKind.Record, record));
                if (record.folder == _openRecord) _historyRows.AddRange(record.materials.Select(m => new HistoryRow(HistoryRowKind.Material, record, m)));
            }
            YanKUI.Show(_historyList, _historyRows.Count > 0);
            YanKUI.Show(_noHistory, _historyRows.Count == 0);
            _historySize.text = T("ymcBackupSize", EditorUtility.FormatBytes(BackupStore.Records.Sum(r => r.size)));
            YanKUI.Show(_historySize.parent, _historyRows.Count > 0);
            _historyList.RefreshItems();
            RefreshDone();
        }

        void ShowHistoryRow(HistoryView view, int index)
        {
            view.Index = index;
            if (index < 0 || index >= _historyRows.Count) return;
            var row = _historyRows[index];
            var record = row.Record;
            YanKUI.Show(view.Day, row.Kind == HistoryRowKind.Day);
            YanKUI.Show(view.Main, row.Kind == HistoryRowKind.Record);
            YanKUI.Show(view.Child, row.Kind == HistoryRowKind.Material);
            view.EnableInClassList("ymc-item--child", row.Kind == HistoryRowKind.Material);
            view.EnableInClassList("ymc-item--day", row.Kind == HistoryRowKind.Day);
            if (row.Kind == HistoryRowKind.Day) { view.Day.text = DayOf(record.Time); return; }
            if (row.Kind == HistoryRowKind.Material)
            {
                view.Name.text = row.Note.name;
                view.From.text = row.Note.from;
                var material = Shown(row.Note);
                var thumb = material == null ? null : AssetPreview.GetAssetPreview(material);
                if (thumb == null && material != null) _historyThumbs = true;
                view.Thumb.style.backgroundImage = new StyleBackground(thumb != null ? thumb : AssetPreview.GetMiniTypeThumbnail(typeof(Material)));
                return;
            }
            string textures = record.textures > 0 ? Count("ymcDoneTextures", record.textures) : string.Empty, size = record.size > 0 ? EditorUtility.FormatBytes(record.size) : string.Empty;
            view.Time.text = record.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
            view.What.text = $"{CountOf(record)} → {(string.IsNullOrEmpty(record.to) ? T("ymcOriginals") : record.to)}";
            view.Kind.text = KindOf(record);
            view.Textures.text = textures;
            view.Size.text = size;
            foreach (var fact in new[] { view.Kind, view.Textures, view.Size }) YanKUI.Show(fact, _wide);
            view.Main.tooltip = _wide ? null : string.Join("\n", new[] { KindOf(record), textures, size }.Where(s => s.Length > 0));
            view.Opener.EnableInClassList("ymc-opener--none", record.materials.Count == 0);
            view.Opener.EnableInClassList("ymc-opener--open", record.folder == _openRecord);
            YanKUI.SetText(view.Restore, T(record.restored ? "ymcRestored" : "ymcRestore"));
            view.Restore.SetEnabled(!record.restored && !IsPlaying);
            // Replaced without a backup: what was replaced is listed, there is nothing to go back to.
            YanKUI.Show(view.Restore, !record.noBackup);
            view.Restore.tooltip = IsPlaying ? T("ymcPlayMode") : null;
        }

        void OpenRecord(int index)
        {
            var record = RecordAt(index);
            if (record == null || record.materials.Count == 0) return;
            _openRecord = _openRecord == record.folder ? null : record.folder;
            RefreshHistory();
        }

        /// <summary>Unity makes the small pictures when it has time.</summary>
        void TickHistory()
        {
            if (_page != Page.History || !_historyThumbs || EditorApplication.timeSinceStartup < _nextHistoryThumbs) return;
            _nextHistoryThumbs = EditorApplication.timeSinceStartup + 0.2;
            _historyThumbs = false;
            foreach (var view in _historyViews) if (view.panel != null && RecordAt(view.Index) != null && _historyRows[view.Index].Kind == HistoryRowKind.Material) ShowHistoryRow(view, view.Index);
        }

        GenericMenu RecordMenu(HistoryRecord record)
        {
            var menu = new GenericMenu();
            menu.AddItem(YanKUI.Item(T("ymcShowBackup")), false, () => EditorUtility.RevealInFinder(Path.GetFullPath(record.folder)));
            if (record.files.Any(f => f.existed)) menu.AddItem(YanKUI.Item(T("ymcExportBackup")), false, () => Export(record));
            else menu.AddDisabledItem(YanKUI.Item(T("ymcExportBackup")));
            return menu;
        }

        void Export(HistoryRecord record)
        {
            string into = EditorUtility.OpenFolderPanel(T("ymcExportBackup"), string.Empty, string.Empty);
            if (string.IsNullOrEmpty(into)) return;
            string project = Path.GetDirectoryName(Application.dataPath).Replace('\\', '/');
            // The files have the guids of the ones in use. Unity would take the wrong one for the original.
            if ((into.Replace('\\', '/') + "/").StartsWith(project + "/", StringComparison.OrdinalIgnoreCase)) { Say(T("ymcExportOutside"), true); return; }
            try { EditorUtility.RevealInFinder(BackupStore.Export(record, into)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Say(e.Message, true); }
        }

        internal void AskDelete(HistoryRecord record)
        {
            if (IsBusy || Ask(T("ymcDelete"), T("ymcDeleteBackup"), T("ymcDelete")) != 0) return;
            try { BackupStore.Delete(record); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Say(e.Message, true); }
        }

        // ── Restoring ──

        /// <summary>Asks where the user has to decide something, then restores.</summary>
        internal void AskRestore(HistoryRecord record)
        {
            if (IsBusy || record.restored) return;
            if (IsPlaying) { Say(T("ymcPlayMode"), true); return; }
            Say(null);
            var check = Restorer.Check(record);
            bool checksOut = UnityEditor.VersionControl.Provider.isActive;
            if (check.readOnly.Count > 0 && !checksOut) { SayReadOnly(check.readOnly); return; }
            if (check.scenes.Count > 0)
            {
                string scene = check.scenes[0];
                // Beside the open ones, so none of them has to be closed.
                Say(T("ymcOpenScene", Path.GetFileNameWithoutExtension(scene)), false, T("ymcOpen"), () => EditorSceneManager.OpenScene(scene, OpenSceneMode.Additive));
                return;
            }
            bool skip = false;
            if (check.changed.Count > 0)
            {
                string key = check.changed.All(f => !f.metaOnly && f.path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)) ? "ymcChangedSince" : "ymcChangedFiles";
                int answer = Ask(T("ymcRestore"), Count(key, check.changed.Count), T("ymcRestoreAll"), T("ymcSkipChanged"));
                if (answer == 1) return;
                skip = answer == 2;
            }
            if (check.readOnly.Count > 0)
            {
                CheckOut(check.readOnly);
                var still = check.readOnly.Where(f => FileLock.IsReadOnly(f.path, f.metaOnly)).ToList();
                if (still.Count > 0) { SayReadOnly(still); return; }
            }
            Restore(record, skip);
        }

        void Restore(HistoryRecord record, bool skipChanged)
        {
            RestoreResult result;
            double since = EditorApplication.timeSinceStartup;
            bool bar = false;
            try
            {
                using var quiet = ImportWatcher.Ignore();
                result = Restorer.Restore(record, skipChanged, (done, all) =>
                {
                    if (EditorApplication.timeSinceStartup < since + 0.5) return;
                    bar = true;
                    EditorUtility.DisplayProgressBar(ToolTitle, T("ymcRestoring", done, all), all == 0 ? 1f : (float)done / all);
                });
            }
            finally { if (bar) EditorUtility.ClearProgressBar(); }

            // Materials in a model are others now than those of the list.
            if (record.files.Any(f => f.metaOnly) && _sources.Count > 0) Rescan();
            else RenewRestored(record);
            var back = result.record;
            string text = string.Join(" · ", new[]
            {
                back != null || result.error == null ? T("ymcDoneRestored", result.done) : null, result.failed > 0 ? T("ymcDoneFailed", result.failed) : null,
                result.gone > 0 ? Count("ymcGoneModels", result.gone) : null, result.used > 0 ? Count("ymcKeptFiles", result.used) : null, result.error?.Message
            }.Where(s => s != null));
            Say(text, result.failed > 0 || result.error != null, back == null ? null : T("ymcUndo"), () => AskRestore(back));
        }

        /// <summary>The rows say again what the files are. After Undo the results are gone: that conversion no longer is.</summary>
        void RenewRestored(HistoryRecord record)
        {
            if (_all == null) return;
            var guids = new HashSet<string>(record.files.Select(f => f.guid).Concat(record.materials.SelectMany(m => new[] { m.source.guid, m.result.guid })).Where(g => !string.IsNullOrEmpty(g)));
            _all.RemoveAll(e => e.Found.IsGone);
            foreach (var entry in _all) if (entry.Found.Guid != null && guids.Contains(entry.Found.Guid)) Renew(entry);
            if (record == _done?.Record) ClearResults();
            _factsDue = _settings.Replace.Value;
            Refilter();
            RefreshAll();
        }

        /// <summary>Only for version control that keeps files read-only until then.</summary>
        static void CheckOut(IEnumerable<(string path, bool metaOnly)> files) => AssetDatabase.MakeEditable(files.Select(f => f.metaOnly ? f.path + ".meta" : f.path).ToArray());

        /// <summary>A file under version control is not unlocked here: without a checkout nobody else would hear of the change.</summary>
        void SayReadOnly(List<(string path, bool metaOnly)> files) => Say(Count("ymcReadOnly", files.Count), true, UnityEditor.VersionControl.Provider.isActive ? null : T("ymcUnlock"), () =>
        {
            try { FileLock.Unlock(files); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Say(e.Message, true); }
        });
    }
}
