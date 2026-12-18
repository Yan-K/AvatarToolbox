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
    /// <summary>The found materials, and what would become of each. In a narrow window the details stand below an opened row, as rows of their own.</summary>
    internal sealed partial class MaterialConverterTool
    {
        const float kRowHeight = 22f;
        /// <summary>Materials come with their textures: of more files than this only those are looked at that were on screen, and after as many the memory is cleaned.</summary>
        const int kLoads = 100;
        const double kTickTime = 0.01;

        enum Filter { Broken, Review, All }

        /// <summary>The first that is true, from the top.</summary>
        internal enum RowState { Done, DoneLook, Failed, Broken, Unsupported, FakeShadow, Same, Waiting, Lossy, Ready }

        internal enum Outcome { None, Saved, Failed }

        internal sealed class Entry
        {
            public readonly FoundMaterial Found;
            public bool Ticked = true, Open;

            public bool Known;                                     // what follows was worked out for the present target and settings
            public ConversionState State;
            public Exception Error;
            public ConversionReport Report;
            public string Variant;                                 // VariantInfo.id of the shader it becomes

            public Outcome Outcome;                                // of the last conversion
            public List<ReportLine> Lines = new List<ReportLine>();
            public Texture2D Thumb;
            public int ThumbTries;

            // Of Found.Detected: asked for many times, and some families have hundreds of shaders.
            public VariantInfo From { get; private set; }
            public string Source { get; private set; }             // the short name; null when nobody knows

            public Entry(FoundMaterial found) { Found = found; Detect(found.Detected); }

            public void Detect(DetectResult detected)
            {
                Found.Detected = detected;
                var family = detected.familyId == null ? null : ShaderFamilies.Find(detected.familyId);
                From = detected.variant == null ? null : family?.Variant(detected.variant);
                string shader = Found.ShaderName;
                Source = family != null ? TargetChoice.NameOf(family, From) : shader?.Substring(shader.LastIndexOf('/') + 1);
            }
        }

        enum RowKind { Material, Line, End }

        readonly struct ListRow
        {
            public readonly RowKind Kind;
            public readonly Entry Entry;
            public readonly ReportLine Line;
            public ListRow(RowKind kind, Entry entry, ReportLine line = null) { Kind = kind; Entry = entry; Line = line; }
        }

        /// <summary>One row on screen, with the parts of all kinds. It is used for one item after another.</summary>
        sealed class RowView : VisualElement
        {
            public int Index = -1;
            public Toggle Check;
            public Button Opener, Convert;
            public VisualElement Main, End;
            public ReportView Report;
            public readonly VisualElement Thumb = new VisualElement { pickingMode = PickingMode.Ignore };
            public readonly Label Name = YanKUI.Text(null, "yk-name"), From = YanKUI.Text(null, "ymc-from"), Count = YanKUI.Text(null, "ymc-count");
            public readonly Mark State = new Mark(10f);
        }

        [NonSerialized] List<Entry> _entries;                      // null = nothing was looked for yet
        [NonSerialized] MaterialFinder _finder;
        [NonSerialized] int _taken;                                // of the finder's materials
        [NonSerialized] double _nextShow;

        [NonSerialized] string _searchText = string.Empty, _common;
        [NonSerialized] Filter _filter = Filter.All;
        [NonSerialized] Entry _shown, _lastTicked;
        [NonSerialized] bool _picked;                              // the user chose the shown one
        [NonSerialized] bool _lookMore, _thumbsMissing, _narrow;  // narrow: the list itself, beside the details or not
        [NonSerialized] int _loads;
        [NonSerialized] HashSet<object> _unticked = new HashSet<object>();
        [NonSerialized] double _nextThumbs;
        [NonSerialized] EventModifiers _tickKeys;

        readonly List<ListRow> _rows = new List<ListRow>();
        readonly List<RowView> _views = new List<RowView>();
        [NonSerialized] VisualElement _materialsPage, _bar, _empty, _noMatch, _listSide, _emptyButtons;
        [NonSerialized] Label _emptyText;
        [NonSerialized] ListView _list;
        [NonSerialized] Toggle _allCheck;
        [NonSerialized] ToolbarSearchField _search;
        [NonSerialized] Button _broken, _review, _all;

        internal IReadOnlyList<Entry> Entries => _entries ?? (IReadOnlyList<Entry>)Array.Empty<Entry>();

        // ── Building ──

        VisualElement BuildMaterials()
        {
            _views.Clear();
            _allCheck = YanKUI.Check(null, false, TickShown, T("ymcSelectAll"));
            _search = YanKUI.Search(_searchText, text => { _searchText = text; RefreshRows(); });
            Button Of(Filter filter) => YanKUI.Button(null, string.Empty, () => { _filter = filter; RefreshRows(); });
            _bar = YanKUI.Box("ymc-bar", YanKUI.Line(_allCheck, _search, YanKUI.Segment(_broken = Of(Filter.Broken), _review = Of(Filter.Review), _all = Of(Filter.All))));

            _list = YanKUI.List(_rows, kRowHeight, MakeRow, (element, index) => ShowRow((RowView)element, index));
            _list.unbindItem = (element, _) => ((RowView)element).Index = -1;
            // The arrows move through the rows, not through the buttons in them.
            _list.RegisterCallback<NavigationMoveEvent>(e =>
            {
                if (e.direction == NavigationMoveEvent.Direction.Up || e.direction == NavigationMoveEvent.Direction.Down || e.direction == NavigationMoveEvent.Direction.Left || e.direction == NavigationMoveEvent.Direction.Right) e.StopPropagation();
            }, TrickleDown.TrickleDown);
            _noMatch = YanKUI.Text(T("ymcNoMatch"), "ymc-none");
            _listSide = YanKUI.Box("ymc-list", _bar, _list, _noMatch);
            _narrow = false;
            _listSide.RegisterCallback<GeometryChangedEvent>(e =>
            {
                bool narrow = e.newRect.width < kTight;
                if (narrow == _narrow) return;
                _narrow = narrow;
                _list.schedule.Execute(() => _list.RefreshItems());
            });

            _emptyButtons = YanKUI.Box("ymc-empty__buttons",
                YanKUI.Button(null, T("ymcAddScenes"), () => AddSources(new[] { MaterialSource.OpenScenes })),
                YanKUI.Button(null, T("ymcAddProject"), () => AddSources(new[] { MaterialSource.Project })));
            _empty = YanKUI.Empty("material", T("ymcNoMaterials"), _emptyButtons);
            _emptyText = _empty.Q<Label>(className: "yk-empty__text");
            return YanKUI.Box("ymc-page", _listSide, _detail = BuildDetail(), _empty);
        }

        VisualElement MakeRow()
        {
            var view = new RowView();
            view.AddToClassList("yk-item");
            view.AddToClassList("ymc-item");
            view.Check = YanKUI.Check(null, false, on => TickRow(view.Index, on));
            view.Check.RegisterCallback<PointerDownEvent>(e => _tickKeys = e.modifiers, TrickleDown.TrickleDown);
            view.Thumb.AddToClassList("ymc-thumb");
            view.State.AddToClassList("ymc-state");
            view.Opener = YanKUI.Flat("right", () => Open(view.Index), null, 8f);
            view.Opener.AddToClassList("ymc-opener");
            view.Main = YanKUI.Box("ymc-main", view.Check, view.Thumb, view.Name, view.From, view.State, view.Count, view.Opener);
            view.Report = new ReportView();
            view.Convert = YanKUI.Button(null, T("ymcConvertThis"), () => ConvertThis(EntryAt(view.Index)));
            view.End = YanKUI.Box("ymc-end", YanKUI.Space(), view.Convert);
            view.Add(view.Main);
            view.Add(view.Report);
            view.Add(view.End);
            view.RegisterCallback<ClickEvent>(e => Click(view, e));
            view.RegisterCallback<ContextClickEvent>(e =>
            {
                var entry = EntryAt(view.Index);
                if (entry == null || IsBusy) return;
                Pick(entry);
                YanKUI.Drop(RowMenu(entry), new Rect(e.mousePosition, Vector2.zero));
                e.StopPropagation();
            });
            _views.Add(view);
            return view;
        }

        Entry EntryAt(int index) => index >= 0 && index < _rows.Count ? _rows[index].Entry : null;

        // ── Scanning ──

        internal void Rescan()
        {
            if (IsConverting) return;
            // What was not to be converted, or is converted already, stays unticked.
            foreach (var entry in Entries) if (!entry.Ticked) _unticked.Add(entry.Found.Key); else _unticked.Remove(entry.Found.Key);
            _entries = new List<Entry>();
            _finder = _sources.Count > 0 ? new MaterialFinder(_sources) : null;
            _taken = 0;
            _shown = _lastTicked = null;
            _picked = false;
            if (_filter == Filter.Review) _filter = Filter.All;
            Say(null);
            // Most sources are done before anybody sees a progress bar.
            StepScan(0.1);
            RefreshAll();
        }

        void TickScan()
        {
            StepScan(kTickTime * 2);
            if (_finder != null && EditorApplication.timeSinceStartup < _nextShow) return;
            _nextShow = EditorApplication.timeSinceStartup + 0.1;
            if (_finder != null) { _progress.Set(1, 0, _finder.Total == 0 ? 0f : (float)_finder.Done / _finder.Total, T("ymcScanning", _finder.Done, _finder.Total)); _cancel.tooltip = null; RefreshRows(); }
            else RefreshAll();
        }

        void StepScan(double seconds)
        {
            double end = EditorApplication.timeSinceStartup + seconds;
            bool more = _finder != null;
            while (more && EditorApplication.timeSinceStartup < end)
            {
                try { more = _finder.Step(); }
                catch (Exception e) { Debug.LogException(e); more = false; }
            }
            if (_finder == null) return;
            for (; _taken < _finder.Found.Count; _taken++) _entries.Add(new Entry(_finder.Found[_taken]) { Ticked = !_unticked.Contains(_finder.Found[_taken].Key) });
            if (!more) EndScan();
        }

        /// <summary>All is found, or the user has seen enough.</summary>
        void EndScan()
        {
            if (_finder.Loaded > kLoads) Resources.UnloadUnusedAssets();
            _finder = null;
            _entries.Sort((a, b) => EditorUtility.NaturalCompare(a.Found.Name, b.Found.Name));
            _lookMore = true;
        }

        // ── Looking at the materials, a few at a time ──

        void TickList()
        {
            if (_lookMore)
            {
                double end = EditorApplication.timeSinceStartup + kTickTime;
                Entry next;
                while ((next = NextUnknown()) != null)
                {
                    LookAt(next);
                    ShowAgain(next);
                    if (EditorApplication.timeSinceStartup > end) break;
                }
                if (next == null)
                {
                    _lookMore = false;
                    // Only now it is known which is the first to look at.
                    if (_picked) RefreshDetail(); else RefreshRows();
                }
                RefreshTicks();
            }
            else if (_thumbsMissing && EditorApplication.timeSinceStartup > _nextThumbs) LoadThumbs();
        }

        /// <summary>What is on screen comes first.</summary>
        Entry NextUnknown()
        {
            if (!CanEstimate) return null;
            foreach (var view in _views)
            {
                var entry = EntryAt(view.Index);
                if (entry != null && !entry.Known && view.panel != null) return entry;
            }
            bool few = Entries.Count(e => !e.Found.IsLoaded) <= kLoads;
            return Entries.FirstOrDefault(e => !e.Known && (few || e.Found.IsLoaded));
        }

        /// <summary>The target or a setting changed: what was worked out no longer counts. What was converted is told as it was until another target is picked.</summary>
        void Forget(bool outcomes)
        {
            foreach (var entry in Entries)
            {
                if (outcomes) entry.Outcome = Outcome.None;
                if (entry.Outcome != Outcome.None) continue;
                entry.Known = false;
            }
            if (outcomes && _filter == Filter.Review) _filter = Filter.All;
            _lookMore = true;
        }

        void LoadThumbs()
        {
            double now = EditorApplication.timeSinceStartup;
            _nextThumbs = now + 0.2;
            _thumbsMissing = false;
            foreach (var view in _views)
            {
                var entry = EntryAt(view.Index);
                if (entry == null || _rows[view.Index].Kind != RowKind.Material || entry.Thumb != null || entry.Found.Broken != BrokenKind.None || entry.ThumbTries > 30) continue;
                _thumbsMissing = true;
                if (EditorApplication.timeSinceStartup > now + kTickTime) break;
                var material = entry.Found.Load();
                entry.ThumbTries = material == null ? int.MaxValue : entry.ThumbTries + 1;
                if (material != null) entry.Thumb = AssetPreview.GetAssetPreview(material);
                if (entry.Thumb == null) continue;
                // Unity keeps only so many of them: this one may have to be asked for again.
                entry.ThumbTries = 0;
                view.Thumb.style.backgroundImage = new StyleBackground(entry.Thumb);
            }
        }

        // ── What a row says ──

        static bool IsSupported(Entry e) => e.Found.Detected.support == SourceSupport.Supported && e.Found.Detected.confidence >= 0.6f && !(e.Known && e.State == ConversionState.Unsupported);

        bool IsKeptShadow(Entry e) => Target != null && e.Found.Detected.familyId != Target.Family.Id && e.From?.isFakeShadow == true;

        bool IsSame(Entry e)
        {
            var from = e.Found.Detected;
            return Target != null && from.variant != null && from.familyId == Target.Family.Id && e.Found.Broken == BrokenKind.None && from.variant == (e.Known ? e.Variant : Target.Variant.id);
        }

        internal bool CanTick(Entry e) => IsSupported(e) && !IsKeptShadow(e) && !(e.Outcome == Outcome.None && IsSame(e));
        internal bool IsTicked(Entry e) => e.Ticked && CanTick(e);

        internal RowState StateOf(Entry e)
        {
            if (e.Outcome == Outcome.Saved) return NeedsLook(e) ? RowState.DoneLook : RowState.Done;
            if (e.Outcome == Outcome.Failed) return RowState.Failed;
            if (!IsSupported(e)) return e.Found.Broken != BrokenKind.None ? RowState.Broken : RowState.Unsupported;
            if (IsKeptShadow(e)) return RowState.FakeShadow;
            if (IsSame(e)) return RowState.Same;
            if (e.Found.Broken != BrokenKind.None) return RowState.Broken;
            if (!e.Known) return RowState.Waiting;
            if (e.State == ConversionState.Failed) return RowState.Failed;
            return e.Report != null && e.Report.HasLoss ? RowState.Lossy : RowState.Ready;
        }

        static bool NeedsLook(Entry e) => e.Report != null && (e.Report.HasLoss || e.Report.rows.Any(r => r.kind != ReportKind.Field));
        bool InReview(Entry e) => e.Outcome == Outcome.Failed || e.Outcome == Outcome.Saved && NeedsLook(e);

        static string BrokenText(BrokenKind kind) => T(kind == BrokenKind.ShaderMissing ? "ymcBrokenShader" : kind == BrokenKind.CompileError ? "ymcBrokenErrors"
            : kind == BrokenKind.WrongPipeline ? "ymcBrokenPipeline" : kind == BrokenKind.VariantBroken ? "ymcBrokenParent" : "ymcBrokenGpu");

        string StateText(Entry e, RowState state)
        {
            switch (state)
            {
                case RowState.Done: case RowState.DoneLook: return T("ymcStateDone");
                case RowState.Failed: return T("ymcStateFailed", e.Error?.Message);
                case RowState.Broken: return T("ymcStateBroken", BrokenText(e.Found.Broken));
                case RowState.Same: return T("ymcStateSame", Target.Name);
                case RowState.Lossy: return T("ymcStateLossy");
                case RowState.Ready: return T("ymcStateReady");
                default: return null;
            }
        }

        string FromText(Entry e)
        {
            if (IsKeptShadow(e)) return T("ymcFakeShadow") + " · " + T(_settings.RemovesFakeShadow ? "ymcRemoved" : "ymcKept");
            string name = e.Source;
            if (!IsSupported(e)) return string.IsNullOrEmpty(name) || _narrow ? T("ymcNotSupported") : name + " · " + T("ymcNotSupported");
            string other = OtherTarget(e);
            return other == null ? name : name + " → " + other;
        }

        /// <summary>The shader it becomes, where that is not the one in the foot.</summary>
        string OtherTarget(Entry e)
        {
            if (Target == null || !e.Known || e.Variant == null || e.Variant == Target.Variant.id || IsSame(e)) return null;
            string name = Target.Family.Variant(e.Variant)?.displayName;
            return name == null || name == Target.Variant.displayName ? null : name;
        }

        string RowTip(Entry e)
        {
            var target = e.Known && e.Variant != null ? Target?.Family.Variant(e.Variant) : null;
            string shader = target == null ? null : target.displayName ?? target.shaderName;
            return string.Join("\n", new[] { e.Found.ShaderName, e.Found.Path, shader == null ? null : "→ " + shader }.Where(s => !string.IsNullOrEmpty(s)));
        }

        void ShowRow(RowView view, int index)
        {
            view.Index = index;
            if (index < 0 || index >= _rows.Count) return;
            var row = _rows[index];
            var e = row.Entry;
            YanKUI.Show(view.Main, row.Kind == RowKind.Material);
            YanKUI.Show(view.Report, row.Kind == RowKind.Line);
            YanKUI.Show(view.End, row.Kind == RowKind.End);
            view.EnableInClassList("ymc-item--child", row.Kind != RowKind.Material);
            view.EnableInClassList("ymc-item--shown", row.Kind == RowKind.Material && e == _shown && (_wide || _picked));
            if (row.Kind == RowKind.Line) { view.Report.Show(row.Line); return; }
            if (row.Kind == RowKind.End) { view.Convert.SetEnabled(CanConvertThis(e)); return; }

            var state = StateOf(e);
            if (!e.Known && CanEstimate) _lookMore = true;
            view.EnableInClassList("ymc-item--rest", state == RowState.Same || state == RowState.Unsupported || state == RowState.FakeShadow || state == RowState.Done && !IsConverting);
            view.Check.SetValueWithoutNotify(IsTicked(e));
            view.Check.SetEnabled(!IsBusy && CanTick(e));
            view.Name.text = e.Found.Name;
            view.Main.tooltip = RowTip(e);

            bool broken = e.Found.Broken != BrokenKind.None;
            view.Thumb.EnableInClassList("ymc-thumb--broken", broken);
            view.Thumb.style.backgroundImage = broken ? new StyleBackground(StyleKeyword.None) : new StyleBackground(e.Thumb != null ? e.Thumb : AssetPreview.GetMiniTypeThumbnail(typeof(Material)));
            if (!broken && e.Thumb == null) _thumbsMissing = true;

            view.From.text = FromText(e);
            view.From.EnableInClassList("ymc-from--other", IsSupported(e) && !IsKeptShadow(e) && !IsSame(e) && (e.Source != _common || OtherTarget(e) != null));
            view.State.Set(state == RowState.Done ? "tick" : state == RowState.Ready ? "dot" : state == RowState.Lossy || state == RowState.DoneLook ? "diamond" : state == RowState.Broken || state == RowState.Failed ? "cross" : null);
            view.State.EnableInClassList("ymc-ready", state == RowState.Done || state == RowState.Ready);
            view.State.EnableInClassList("ymc-lossy", state == RowState.Lossy || state == RowState.DoneLook);
            view.State.EnableInClassList("ymc-broken", state == RowState.Broken || state == RowState.Failed);
            view.State.tooltip = StateText(e, state);

            view.Count.text = e.Lines.Count == 0 ? string.Empty : e.Lines.Count.ToString();
            view.Count.tooltip = e.Lines.Count == 0 ? null : string.Join("\n", e.Lines.Select(l => l.Kind == null ? l.Text : l.Text + " · " + l.Kind));
            YanKUI.Show(view.Opener, !_wide);
            view.Opener.EnableInClassList("ymc-opener--none", e.Lines.Count == 0);
            view.Opener.EnableInClassList("ymc-opener--open", e.Open);
        }

        /// <summary>One material, wherever it is on screen.</summary>
        void ShowAgain(Entry entry)
        {
            if (entry.Open && !_wide) { RefreshRows(); return; }
            foreach (var view in _views) if (EntryAt(view.Index) == entry && view.panel != null) ShowRow(view, view.Index);
            if (entry == _shown) RefreshDetail();
        }

        // ── The list as a whole ──

        bool Passes(Entry e) => (_filter == Filter.All || (_filter == Filter.Broken ? e.Found.Broken != BrokenKind.None : InReview(e)))
            && (string.IsNullOrEmpty(_searchText) || Has(e.Found.Name) || Has(e.Found.ShaderName) || Has(e.Source));
        bool Has(string text) => text != null && text.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0;

        void RefreshRows()
        {
            if (!IsShown) return;
            int total = Entries.Count, broken = Entries.Count(e => e.Found.Broken != BrokenKind.None), review = Entries.Count(InReview);
            if (_filter == Filter.Broken && broken == 0 || _filter == Filter.Review && review == 0) _filter = Filter.All;
            _common = Entries.Where(IsSupported).GroupBy(e => e.Source).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;

            _rows.Clear();
            foreach (var entry in Entries)
            {
                if (!Passes(entry)) continue;
                _rows.Add(new ListRow(RowKind.Material, entry));
                if (_wide || !entry.Open || entry.Lines.Count == 0) continue;
                foreach (var line in entry.Lines) _rows.Add(new ListRow(RowKind.Line, entry, line));
                _rows.Add(new ListRow(RowKind.End, entry));
            }

            YanKUI.Show(_listSide, total > 0);
            YanKUI.Show(_empty, total == 0);
            YanKUI.Show(_emptyText, _sources.Count > 0 && _finder == null);
            YanKUI.Show(_emptyButtons, _sources.Count == 0);
            YanKUI.Show(_list, _rows.Count > 0);
            YanKUI.Show(_noMatch, total > 0 && _rows.Count == 0);
            YanKUI.SetText(_broken, T("ymcBroken", broken));
            YanKUI.SetText(_review, T("ymcReview", review));
            YanKUI.SetText(_all, T("ymcAll", total));
            YanKUI.Show(_review, review > 0);
            _broken.SetEnabled(broken > 0);
            YanKUI.SetOn(_broken, _filter == Filter.Broken);
            YanKUI.SetOn(_review, _filter == Filter.Review);
            YanKUI.SetOn(_all, _filter == Filter.All);
            YanKUI.SetText(_tabs.At((int)Page.Materials), total > 0 ? T("ymcMaterials") + " " + total : T("ymcMaterials"));

            if (_shown != null && !Entries.Contains(_shown)) { _shown = null; _picked = false; }
            if (!_picked) _shown = ShownRows().FirstOrDefault(e => { var s = StateOf(e); return s == RowState.Failed || s == RowState.Broken && CanTick(e) || s == RowState.Lossy || s == RowState.DoneLook; }) ?? ShownRows().FirstOrDefault();
            _list.RefreshItems();
            RefreshTicks();
            RefreshDetail();
        }

        IEnumerable<Entry> ShownRows() => _rows.Where(r => r.Kind == RowKind.Material).Select(r => r.Entry);

        /// <summary>The box for all of them, and how many there are to convert.</summary>
        void RefreshTicks()
        {
            if (!IsShown) return;
            var can = ShownRows().Where(CanTick).ToList();
            int on = can.Count(e => e.Ticked), all = Entries.Count(IsTicked);
            _allCheck.SetValueWithoutNotify(can.Count > 0 && on == can.Count);
            _allCheck.showMixedValue = on > 0 && on < can.Count;
            _allCheck.SetEnabled(!IsBusy && can.Count > 0);
            YanKUI.SetText(_convert, all > 0 ? T("ymcConvertCount", all) : T("ymcConvert"));
            _convert.SetEnabled(!IsBusy && all > 0 && CanEstimate);
            string hidden = all > on ? "\n" + Count("ymcHiddenTip", all - on) : string.Empty;
            string where = !_settings.CustomFolder.Value ? T("ymcCopyTipNext") : T("ymcCopyTip", OutputFolder.IsValid(_settings.OutputFolder.Value) ? OutputFolder.Normalize(_settings.OutputFolder.Value) : T("ymcCustomFolder"));
            _convert.tooltip = Target != null && Target.Status != VariantStatus.Ready ? Target.Reason : where + hidden;
        }

        // ── What the user does ──

        void Click(RowView view, ClickEvent e)
        {
            var entry = EntryAt(view.Index);
            if (entry == null || _rows[view.Index].Kind != RowKind.Material) return;
            for (var at = e.target as VisualElement; at != null && at != view; at = at.parent) if (at == view.Check || at is Button) return;
            Pick(entry);
            if (e.target != view.Name) return;
            var material = entry.Found.Load();
            if (material == null) return;
            if (e.clickCount == 2) Selection.activeObject = material;
            else EditorGUIUtility.PingObject(material);
        }

        void Pick(Entry entry)
        {
            if (_shown == entry && _picked) return;
            _shown = entry;
            _picked = true;
            foreach (var view in _views) if (view.Index >= 0 && view.panel != null) ShowRow(view, view.Index);
            RefreshDetail();
        }

        void Open(int index)
        {
            var entry = EntryAt(index);
            if (entry == null) return;
            bool open = !entry.Open;
            foreach (var other in Entries) other.Open = false;
            entry.Open = open;
            RefreshRows();
        }

        /// <summary>With Shift all rows from the last one that was ticked, with Alt only this one.</summary>
        void TickRow(int index, bool on)
        {
            var entry = EntryAt(index);
            if (entry == null) return;
            var keys = _tickKeys;
            _tickKeys = EventModifiers.None;
            var shown = ShownRows().ToList();
            int from = shown.IndexOf(_lastTicked), to = shown.IndexOf(entry);
            if ((keys & EventModifiers.Alt) != 0) foreach (var e in Entries) e.Ticked = e == entry;
            else if ((keys & EventModifiers.Shift) != 0 && from >= 0) for (int i = Mathf.Min(from, to); i <= Mathf.Max(from, to); i++) shown[i].Ticked = on;
            else entry.Ticked = on;
            _lastTicked = entry;
            AfterTicks();
        }

        void TickShown(bool on)
        {
            if (IsBusy) return;
            foreach (var entry in ShownRows()) entry.Ticked = on;
            AfterTicks();
        }

        void AfterTicks()
        {
            _list.RefreshItems();
            RefreshTicks();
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
            if (_rows.Count == 0) return false;
            switch (key)
            {
                case KeyCode.UpArrow: case KeyCode.DownArrow:
                    var shown = ShownRows().ToList();
                    int now = shown.IndexOf(_shown), next = now < 0 ? 0 : !_wide && !_picked ? now : Mathf.Clamp(now + (key == KeyCode.UpArrow ? -1 : 1), 0, shown.Count - 1);
                    Pick(shown[next]);
                    _list.ScrollToItem(_rows.FindIndex(r => r.Entry == shown[next]));
                    // 2022.3 moves the focus all the same, and Space would then press whatever button has it.
                    _list.schedule.Execute(() => _list.Focus());
                    return true;
                case KeyCode.LeftArrow: case KeyCode.RightArrow:
                    int row = _rows.FindIndex(r => r.Entry == _shown);
                    if (_wide || row < 0 || _shown.Lines.Count == 0 || _shown.Open == (key == KeyCode.RightArrow)) return false;
                    Open(row);
                    return true;
                case KeyCode.Space:
                    // A box with the focus ticks itself.
                    for (; at != null; at = at.parent) if (at is Toggle || at is Button) return false;
                    if (_shown == null || IsBusy || !CanTick(_shown)) return false;
                    _shown.Ticked = !_shown.Ticked;
                    _lastTicked = _shown;
                    AfterTicks();
                    return true;
                default: return false;
            }
        }

        GenericMenu RowMenu(Entry entry)
        {
            var menu = new GenericMenu();
            void Item(string text, bool can, GenericMenu.MenuFunction go) { if (can) menu.AddItem(YanKUI.Item(text), false, go); else menu.AddDisabledItem(YanKUI.Item(text)); }
            Item(T("ymcConvertThis"), CanConvertThis(entry), () => ConvertThis(entry));
            menu.AddSeparator(string.Empty);
            string family = entry.Found.Detected.familyId;
            if (family != null) Item(T("ymcSelectFamily", ShaderFamilies.Find(family).DisplayName), IsSupported(entry), () =>
            {
                foreach (var e in Entries) e.Ticked = e.Found.Detected.familyId == family;
                AfterTicks();
            });
            var users = entry.Found.Users.Where(u => u.owner != null).Select(u => (Object)u.owner.gameObject).Distinct().ToArray();
            Item(T("ymcSelectUsers"), users.Length > 0, () => Selection.objects = users);
            menu.AddSeparator(string.Empty);
            Item(T("ymcShowInProject"), !string.IsNullOrEmpty(entry.Found.Path), () => EditorGUIUtility.PingObject(entry.Found.Load()));
            Item(T("ymcRemove"), true, () => { _entries.Remove(entry); RefreshRows(); });
            return menu;
        }
    }
}
