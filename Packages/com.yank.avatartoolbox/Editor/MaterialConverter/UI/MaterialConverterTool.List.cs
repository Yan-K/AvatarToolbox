using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>The materials on the left: a row each, ticked from the start, and once converted what became of it. Nothing in the list changes by itself.</summary>
    internal sealed partial class MaterialConverterTool
    {
        const float kRowHeight = 25f;
        /// <summary>Materials come with their textures: after as many were loaded the memory is cleaned.</summary>
        const int kLoads = 100;
        const double kTickTime = 0.01;

        /// <summary>What became of a material in the last conversion. None = it was not converted since it was listed.</summary>
        internal enum RowState { None, Done, DoneLook, Removed, Skipped, Failed }

        internal sealed class Entry
        {
            public readonly FoundMaterial Found;
            public bool Ticked = true, Open;

            public RowState State;
            public SkipReason Skip;
            public Exception Error;
            public ConversionReport Report;
            public List<ReportLine> Lines = new List<ReportLine>();    // what the notes say, in the language of now

            public Texture2D Thumb;
            public int ThumbTries;

            /// <summary>The name of the shader it has now: of the family or variant where one knows it, otherwise the shader's own. Null when it is gone.</summary>
            public string Source { get; private set; }
            public bool Missing => Found.ShaderName == null;

            public Entry(FoundMaterial found) { Found = found; Detect(found.Detected); }

            /// <summary>Materials of one shader share their DetectResult: it is replaced, never changed.</summary>
            public void Detect(DetectResult detected)
            {
                Found.Detected = detected;
                var family = detected?.familyId == null ? null : ShaderFamilies.Find(detected.familyId);
                var variant = detected?.variant == null ? null : family?.Variant(detected.variant);
                Source = Missing ? null : family != null ? TargetChoice.NameOf(family, variant) : Found.ShaderName;
            }
        }

        enum RowKind { Material, Note }

        readonly struct ListRow
        {
            public readonly RowKind Kind;
            public readonly Entry Entry;
            public readonly ReportLine Line;
            public ListRow(RowKind kind, Entry entry, ReportLine line = null) { Kind = kind; Entry = entry; Line = line; }
        }

        /// <summary>One row on screen, a material or one of its notes. It is used for one item after another.</summary>
        sealed class RowView : VisualElement
        {
            public int Index = -1;
            public Toggle Check;
            public VisualElement Main, Note;
            public readonly VisualElement Thumb = new VisualElement { pickingMode = PickingMode.Ignore }, Open = new VisualElement { pickingMode = PickingMode.Ignore };
            public readonly YanKIcon Right = new YanKIcon("right", 10f), Down = new YanKIcon("down", 10f);
            public readonly Label Name = YanKUI.Text(null, "ymc-mat__name"), From = YanKUI.Text(null, "ymc-mat__from"),
                NoteText = YanKUI.Text(null, "ymc-note__text"), NoteKind = YanKUI.Text(null, "ymc-note__kind");
        }

        static readonly string[] s_looks = { "ymc-bad", "ymc-ok", "ymc-lossy" };

        [NonSerialized] List<Entry> _all;                          // everything that was found; null = nothing was looked for yet
        [NonSerialized] List<Entry> _entries;                      // what is listed: the special ones only when the user wants them
        [NonSerialized] MaterialFinder _finder;
        [NonSerialized] int _taken, _loads;                        // of the finder's materials
        [NonSerialized] double _nextShow, _nextThumbs;
        [NonSerialized] string _searchText = string.Empty;
        [NonSerialized] Entry _current, _lastTicked;
        [NonSerialized] bool _shift;                               // held when the last box was clicked
        [SerializeField] List<string> _untickedFiles = new List<string>();
        [SerializeField] List<Material> _untickedLoose = new List<Material>();   // those in no file
        [NonSerialized] HashSet<object> _unticked;                 // both, for the scan
        [NonSerialized] ScanMemory _learned;
        [NonSerialized] bool _scanDue;                             // as soon as somebody can see the window

        readonly List<ListRow> _rows = new List<ListRow>();
        readonly List<RowView> _views = new List<RowView>();
        [NonSerialized] VisualElement _find, _listArea, _message, _dropBox;
        [NonSerialized] Label _count, _messageText;
        [NonSerialized] Button _listThem, _addSelection;
        [NonSerialized] ListView _list;
        [NonSerialized] Toggle _allCheck;
        [NonSerialized] ToolbarSearchField _search;

        internal IReadOnlyList<Entry> Entries => _entries ?? (IReadOnlyList<Entry>)Array.Empty<Entry>();

        // ── Building ──

        VisualElement BuildList()
        {
            _views.Clear();
            _allCheck = YanKUI.Check(null, false, TickShown);
            _search = YanKUI.Search(_searchText, text => { _searchText = text; RefreshRows(); });
            _count = YanKUI.Text(null, "ymc-count");
            _find = YanKUI.Box("ymc-find", _allCheck, _search, _count);

            _list = YanKUI.List(_rows, kRowHeight, MakeRow, (element, index) => ShowRow((RowView)element, index));
            _list.unbindItem = (element, _) => ((RowView)element).Index = -1;
            _list.AddToClassList("ymc-materials");
            // The arrows move through the rows, not through the boxes in them.
            _list.RegisterCallback<NavigationMoveEvent>(e => e.StopPropagation(), TrickleDown.TrickleDown);

            _messageText = YanKUI.Text(null, "ymc-message__text");
            _listThem = YanKUI.Button(null, T("ymcListThem"), ListSpecial);
            _message = YanKUI.Box("ymc-message", _messageText, _listThem);
            _listArea = YanKUI.Box("ymc-list", _find, _list, _message, BuildDone());

            _dropBox = new DashedBox();
            _dropBox.Add(YanKUI.Text(T("ymcDropHere"), "ymc-drop__text"));
            _dropBox.Add(YanKUI.Box("ymc-drop__buttons",
                _addSelection = YanKUI.Button(null, T("ymcAddSelectionButton"), () => AddSources(Selected())),
                YanKUI.Button(null, T("ymcAddScenes"), () => AddSources(new[] { MaterialSource.OpenScenes })),
                YanKUI.Button(null, T("ymcAddProject"), () => AddSources(new[] { MaterialSource.Project })),
                YanKUI.Button(null, T("ymcAddFolder"), AddFolder)));
            return YanKUI.Box("ymc-left", _listArea, _dropBox);
        }

        VisualElement MakeRow()
        {
            var view = new RowView();
            view.AddToClassList("ymc-row");
            view.Check = YanKUI.Check(null, false, on => TickRow(view.Index, on));
            view.Check.RegisterCallback<PointerDownEvent>(e => _shift = e.shiftKey, TrickleDown.TrickleDown);
            view.Thumb.AddToClassList("ymc-thumb");
            view.Open.AddToClassList("ymc-open");
            view.Open.Add(view.Right);
            view.Open.Add(view.Down);
            view.Main = YanKUI.Box("ymc-mat", view.Check, view.Thumb, view.Name, view.From, view.Open);
            view.Note = YanKUI.Box("ymc-note", view.NoteText, view.NoteKind);
            view.Add(view.Main);
            view.Add(view.Note);
            view.RegisterCallback<ClickEvent>(e => Click(view, e));
            view.RegisterCallback<ContextClickEvent>(e =>
            {
                var entry = EntryAt(view.Index);
                if (entry == null || IsBusy) return;
                SetCurrent(entry);
                YanKUI.Drop(RowMenu(entry), new Rect(e.mousePosition, Vector2.zero));
                e.StopPropagation();
            });
            _views.Add(view);
            return view;
        }

        Entry EntryAt(int index) => index >= 0 && index < _rows.Count ? _rows[index].Entry : null;

        // ── Scanning ──

        internal void Rescan() => Scan(null);

        /// <summary>After a script reload. Behind another tab nobody waits for it.</summary>
        void ScanIfDue()
        {
            if (!_scanDue || IsBusy || _root.panel == null) return;
            Scan(_memory);
        }

        /// <summary>What the user unticked stays unticked, also over a script reload and the next scan.</summary>
        void RememberTicks()
        {
            if (_all == null || _all.Count == 0) return;
            var files = new HashSet<string>(_untickedFiles);
            var loose = new HashSet<Material>(_untickedLoose.Where(m => m != null));
            foreach (var entry in _all)
            {
                if (entry.Found.Key is string key) { if (entry.Ticked) files.Remove(key); else files.Add(key); }
                else if (entry.Found.Key is Material material && material != null) { if (entry.Ticked) loose.Remove(material); else loose.Add(material); }
            }
            _untickedFiles = files.ToList();
            _untickedLoose = loose.ToList();
        }

        void Scan(ScanMemory memory)
        {
            if (IsConverting) return;
            // The materials the wizard was opened for are gone with the list.
            CloseAsk();
            RememberTicks();
            _unticked = new HashSet<object>(_untickedFiles.Concat<object>(_untickedLoose));
            _scanDue = false;
            _memory = null;
            _all = new List<Entry>();
            _entries = new List<Entry>();
            _finder = _sources.Count > 0 ? new MaterialFinder(_sources, memory) : null;
            _taken = 0;
            _current = _lastTicked = null;
            ClearResults();
            Say(null);
            // Most sources are done before anybody sees a bar.
            StepScan(0.1);
            RefreshAll();
            RefreshBusy();
        }

        void TickScan()
        {
            StepScan(kTickTime * 2);
            if (_finder != null && EditorApplication.timeSinceStartup < _nextShow) return;
            _nextShow = EditorApplication.timeSinceStartup + 0.25;
            if (_finder != null) { Refilter(); RefreshGo(); }
            else { RefreshAll(); RefreshBusy(); }
        }

        void StepScan(double seconds)
        {
            double end = EditorApplication.timeSinceStartup + seconds;
            bool more = _finder != null;
            while (more && EditorApplication.timeSinceStartup < end)
            {
                int before = _finder.Loaded;
                try { more = _finder.Step(); }
                catch (Exception e) { Debug.LogException(e); more = false; }
                CountLoads(_finder.Loaded - before);
            }
            if (_finder == null) return;
            for (; _taken < _finder.Found.Count; _taken++) _all.Add(new Entry(_finder.Found[_taken]) { Ticked = !_unticked.Contains(_finder.Found[_taken].Key) });
            if (!more) EndScan();
        }

        /// <summary>For tests: how often the memory was cleaned.</summary>
        internal static int Cleanings;

        void CountLoads(int more)
        {
            if (more <= 0 || (_loads += more) <= kLoads) return;
            _loads = 0;
            Cleanings++;
            Resources.UnloadUnusedAssets();
        }

        /// <summary>All is found, or the user has seen enough.</summary>
        void EndScan()
        {
            if (_finder.Loaded > kLoads && _loads > 0) CountLoads(kLoads + 1);
            _learned = _finder.Memory();
            _finder = null;
            Refilter();
            _factsDue = _settings.Replace.Value;
        }

        /// <summary>Only the list is made again: Settings decides whether the special materials are in it.</summary>
        void Refilter()
        {
            if (_all == null) { _entries = null; RefreshRows(); return; }
            bool special = _settings.ListSpecial.Value;
            _entries = _all.Where(e => special || e.Found.Special == SpecialKind.None).ToList();
            _entries.Sort((a, b) => EditorUtility.NaturalCompare(a.Found.Name, b.Found.Name));
            RefreshRows();
        }

        void ListSpecial()
        {
            _settings.ListSpecial.Value = true;
            Refilter();
            RefreshSettings();
        }

        /// <summary>"3 particle, 1 UI".</summary>
        string SpecialText() => _all == null ? string.Empty
            : string.Join(", ", SpecialMaterials.Count(_all.Where(e => e.Found.Special != SpecialKind.None).Select(e => e.Found)).Select(p => p.Value + " " + T("ymcSpecial_" + p.Key)));

        // ── Small pictures, of what is on screen only ──

        void TickThumbs()
        {
            double now = EditorApplication.timeSinceStartup;
            if (_page != Page.Convert || now < _nextThumbs || _root.panel == null) return;
            _nextThumbs = now + 0.2;
            foreach (var view in _views)
            {
                if (view.panel == null || view.Index < 0 || view.Index >= _rows.Count || _rows[view.Index].Kind != RowKind.Material) continue;
                var entry = _rows[view.Index].Entry;
                if (entry.Thumb != null || entry.ThumbTries > 100 || entry.Found.Broken != BrokenKind.None) continue;
                if (EditorApplication.timeSinceStartup > now + kTickTime) break;
                bool loaded = entry.Found.IsLoaded;
                var material = entry.Found.Load();
                entry.ThumbTries = material == null ? int.MaxValue : entry.ThumbTries + 1;
                if (material == null) continue;
                if (!loaded) CountLoads(1);
                entry.Thumb = AssetPreview.GetAssetPreview(material);
                if (entry.Thumb == null) continue;
                entry.ThumbTries = 0;
                view.Thumb.style.backgroundImage = new StyleBackground(entry.Thumb);
            }
        }

        /// <summary>Material rows on screen that can have a small picture, and how many have it. WindowShots waits for them.</summary>
        internal (int shown, int loaded) Thumbs
        {
            get
            {
                int shown = 0, loaded = 0;
                if (_page != Page.Convert || _root?.panel == null) return (0, 0);
                foreach (var view in _views)
                {
                    if (view.panel == null || view.Index < 0 || view.Index >= _rows.Count || _rows[view.Index].Kind != RowKind.Material) continue;
                    var entry = _rows[view.Index].Entry;
                    if (entry.Found.Broken != BrokenKind.None || entry.ThumbTries > 100) continue;
                    shown++;
                    if (entry.Thumb != null) loaded++;
                }
                return (shown, loaded);
            }
        }

        // ── What a row says ──

        static bool HasNotes(Entry e) => (e.State == RowState.DoneLook || e.State == RowState.Failed) && e.Lines.Count > 0;

        internal RowState StateOf(Entry e) => e.State;
        internal bool IsTicked(Entry e) => e.Ticked;
        /// <summary>Every row can be ticked; only while something is under way none can.</summary>
        internal bool CanTick(Entry e) => !IsBusy;

        string SkipText(Entry e)
        {
            switch (e.Skip)
            {
                case SkipReason.SameShader: return T("ymcAlready", _doneTarget ?? string.Empty);
                case SkipReason.KeptFakeShadow: return T("ymcKeptFakeShadow");
                case SkipReason.InModelOrPackage: return T("ymcSkippedModel");
                case SkipReason.ReadOnlyFile: return T("ymcSkippedReadOnly");
                default: return T("ymcSkipped");
            }
        }

        /// <summary>The text at the right and its colour: the shader it has, or what became of it.</summary>
        (string text, string look) FromOf(Entry e)
        {
            switch (e.State)
            {
                case RowState.Done: return (T("ymcConverted"), "ymc-ok");
                case RowState.DoneLook: return (Count("ymcConvertedNotes", e.Lines.Count), "ymc-lossy");
                case RowState.Removed: return (T("ymcRemovedFakeShadow"), "ymc-ok");
                case RowState.Failed: return (T("ymcFailed"), "ymc-bad");
                case RowState.Skipped: return (SkipText(e), null);
            }
            return e.Missing ? (T("ymcMissingShader"), "ymc-bad") : (e.Source ?? string.Empty, null);
        }

        static string ShaderOf(Entry e) => e.Missing ? T("ymcMissingShader") : e.Source ?? string.Empty;

        void ShowRow(RowView view, int index)
        {
            view.Index = index;
            if (index < 0 || index >= _rows.Count) return;
            var row = _rows[index];
            var e = row.Entry;
            bool material = row.Kind == RowKind.Material;
            YanKUI.Show(view.Main, material);
            YanKUI.Show(view.Note, !material);
            view.EnableInClassList("ymc-row--child", !material);
            if (!material)
            {
                view.NoteText.text = row.Line.Text;
                view.NoteKind.text = row.Line.Kind ?? string.Empty;
                view.Note.tooltip = row.Line.Tip;
                view.EnableInClassList("ymc-row--out", false);
                view.EnableInClassList("ymc-row--current", false);
                return;
            }
            view.EnableInClassList("ymc-row--out", !e.Ticked);
            view.EnableInClassList("ymc-row--current", e == _current);
            view.Check.SetValueWithoutNotify(e.Ticked);
            view.Check.SetEnabled(!IsBusy);
            view.Name.text = e.Found.Name;
            view.Name.tooltip = e.Found.Path;
            view.Thumb.style.backgroundImage = e.Thumb != null ? new StyleBackground(e.Thumb) : new StyleBackground(StyleKeyword.None);
            var (text, look) = FromOf(e);
            view.From.text = text;
            view.From.tooltip = e.Missing || e.Found.ShaderName == text ? null : e.Found.ShaderName;
            foreach (string c in s_looks) view.From.EnableInClassList(c, c == look);
            YanKUI.Show(view.Open, _results);
            bool more = HasNotes(e);
            YanKUI.Show(view.Right, more && !e.Open);
            YanKUI.Show(view.Down, more && e.Open);
        }

        // ── The list as a whole ──

        bool Passes(Entry e) => string.IsNullOrEmpty(_searchText) || Has(e.Found.Name) || Has(e.Found.ShaderName) || Has(e.Source);
        bool Has(string text) => text != null && text.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0;

        void RefreshRows()
        {
            if (!IsShown) return;
            _rows.Clear();
            foreach (var entry in Entries)
            {
                if (!Passes(entry)) continue;
                _rows.Add(new ListRow(RowKind.Material, entry));
                if (entry.Open && HasNotes(entry)) foreach (var line in entry.Lines) _rows.Add(new ListRow(RowKind.Note, entry, line));
            }
            bool sources = _sources.Count > 0, found = _all != null && _finder == null && !_scanDue;
            YanKUI.Show(_dropBox, !sources);
            YanKUI.Show(_listArea, sources);
            string message = null;
            if (found && _all.Count == 0) message = T("ymcNoMaterials");
            else if (found && Entries.Count == 0) message = T("ymcOnlySpecial", SpecialText());
            else if (Entries.Count > 0 && _rows.Count == 0) message = T("ymcNoMatch");
            _messageText.text = message ?? string.Empty;
            YanKUI.Show(_message, message != null);
            YanKUI.Show(_listThem, found && _all.Count > 0 && Entries.Count == 0);
            YanKUI.Show(_list, _rows.Count > 0);
            _list.RefreshItems();
            RefreshTicks();
            RefreshDone();
        }

        IEnumerable<Entry> ShownRows() => _rows.Where(r => r.Kind == RowKind.Material).Select(r => r.Entry);

        /// <summary>The box for all of them, how many are ticked, and the button that counts them.</summary>
        void RefreshTicks()
        {
            if (!IsShown) return;
            var shown = ShownRows().ToList();
            int on = shown.Count(e => e.Ticked), ticked = Entries.Count(e => e.Ticked);
            _allCheck.SetValueWithoutNotify(shown.Count > 0 && on == shown.Count);
            _allCheck.showMixedValue = on > 0 && on < shown.Count;
            _allCheck.SetEnabled(!IsBusy && shown.Count > 0);
            _count.text = T("ymcOf", ticked, Entries.Count);
            int hidden = _settings.ListSpecial.Value || _all == null ? 0 : _all.Count - Entries.Count;
            _count.tooltip = hidden > 0 ? T(hidden == 1 ? "ymcSpecialHiddenOne" : "ymcSpecialHidden", hidden, SpecialText()) : null;
            RefreshGo();
        }

        void RefreshDropBox()
        {
            if (_addSelection != null) _addSelection.SetEnabled(Selection.objects.Any(o => MaterialSource.Of(o) != null));
        }

        // ── What the user does ──

        void Click(RowView view, ClickEvent e)
        {
            var entry = EntryAt(view.Index);
            if (entry == null || _rows[view.Index].Kind != RowKind.Material) return;
            var at = e.target as VisualElement;
            if (IsIn(at, view.Check)) return;
            SetCurrent(entry);
            if (HasNotes(entry) && e.clickCount == 1) Open(entry);
            if (!IsIn(at, view.Name)) return;
            var material = entry.Found.Load();
            if (material == null) return;
            if (e.clickCount == 2) Selection.activeObject = material;
            else EditorGUIUtility.PingObject(material);
        }

        void SetCurrent(Entry entry)
        {
            if (_current == entry) return;
            _current = entry;
            foreach (var view in _views)
                if (view.Index >= 0 && view.Index < _rows.Count && view.panel != null) view.EnableInClassList("ymc-row--current", _rows[view.Index].Kind == RowKind.Material && _rows[view.Index].Entry == entry);
        }

        void Open(Entry entry)
        {
            entry.Open = !entry.Open;
            RefreshRows();
        }

        /// <summary>With Shift all rows from the last one that was ticked.</summary>
        void TickRow(int index, bool on)
        {
            var entry = EntryAt(index);
            if (entry == null || IsBusy) return;
            var shown = ShownRows().ToList();
            int from = shown.IndexOf(_lastTicked), to = shown.IndexOf(entry);
            if (_shift && from >= 0 && to >= 0) for (int i = Mathf.Min(from, to); i <= Mathf.Max(from, to); i++) shown[i].Ticked = on;
            else entry.Ticked = on;
            _shift = false;
            _lastTicked = entry;
            SetCurrent(entry);
            AfterTicks();
        }

        /// <summary>Only those the search left on screen.</summary>
        void TickShown(bool on)
        {
            if (IsBusy) return;
            foreach (var entry in ShownRows()) entry.Ticked = on;
            AfterTicks();
        }

        void AfterTicks()
        {
            RememberTicks();
            _list.RefreshItems();
            RefreshTicks();
            _factsDue = _settings.Replace.Value;
        }

        void FocusSearch() => (_search.Q<TextField>() ?? (VisualElement)_search).Focus();

        void LeaveSearch()
        {
            _search.value = string.Empty;
            _list.Focus();
        }

        /// <summary>False = not a key of the list.</summary>
        bool ListKey(KeyCode key, VisualElement at)
        {
            var shown = ShownRows().ToList();
            if (shown.Count == 0) return false;
            switch (key)
            {
                case KeyCode.UpArrow: case KeyCode.DownArrow:
                    int now = shown.IndexOf(_current), next = now < 0 ? 0 : Mathf.Clamp(now + (key == KeyCode.UpArrow ? -1 : 1), 0, shown.Count - 1);
                    SetCurrent(shown[next]);
                    _list.ScrollToItem(_rows.FindIndex(r => r.Kind == RowKind.Material && r.Entry == shown[next]));
                    // 2022.3 moves the focus all the same, and Space would then press whatever has it.
                    _list.schedule.Execute(() => _list.Focus());
                    return true;
                case KeyCode.Space:
                    // A box with the focus ticks itself.
                    for (; at != null; at = at.parent) if (at is Toggle || at is Button) return false;
                    if (_current == null || IsBusy) return false;
                    _current.Ticked = !_current.Ticked;
                    _lastTicked = _current;
                    AfterTicks();
                    return true;
                default: return false;
            }
        }

        GenericMenu RowMenu(Entry entry)
        {
            var menu = new GenericMenu();
            void Item(string text, bool can, GenericMenu.MenuFunction go) { if (can) menu.AddItem(YanKUI.Item(text), false, go); else menu.AddDisabledItem(YanKUI.Item(text)); }
            Item(T("ymcShowInProject"), !string.IsNullOrEmpty(entry.Found.Path), () => EditorGUIUtility.PingObject(entry.Found.Load()));
            var users = entry.Found.Users.Where(u => u.owner != null).Select(u => (Object)u.owner.gameObject).Distinct().ToArray();
            Item(T("ymcSelectUsers"), users.Length > 0, () => Selection.objects = users);
            menu.AddSeparator(string.Empty);
            string shader = ShaderOf(entry);
            void TickAll(bool on)
            {
                foreach (var e in Entries) if (ShaderOf(e) == shader) e.Ticked = on;
                AfterTicks();
            }
            Item(T("ymcTickAll", shader), true, () => TickAll(true));
            Item(T("ymcUntickAll", shader), true, () => TickAll(false));
            menu.AddSeparator(string.Empty);
            // The next scan finds it again, and then it must not be converted with the others.
            Item(T("ymcRemove"), true, () =>
            {
                entry.Ticked = false;
                RememberTicks();
                _all.Remove(entry);
                Refilter();
            });
            return menu;
        }
    }
}
