using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>The window: what is converted above, the list, history and settings on pages, what to convert to below. Every part has a file of its own.</summary>
    internal sealed partial class MaterialConverterTool : YanKWindow
    {
        /// <summary>MaterialConverter.uss.</summary>
        const string kSheet = "0c1f0ff885214c7b95438ac757239ebe";
        /// <summary>From kWide on the details stand beside the list; below kTight icons and small words go.</summary>
        const float kWide = 620f, kShortHint = 460f, kTight = 340f;

        enum Page { Materials, History, Settings }

        protected override string ToolTitle => T("ymcTitle");
        protected override string TabIcon => "Material Icon";

        [MenuItem("Tools/Yan-K/Material Converter")]
        static void ShowWindow() => GetWindow<MaterialConverterTool>();

        [SerializeField] List<MaterialSource> _sources = new List<MaterialSource>();
        [SerializeField] ScanMemory _memory;                       // only over a script reload
        readonly ConverterSettings _settings = new ConverterSettings();

        [NonSerialized] Page _page;
        [NonSerialized] bool _wide, _tight;
        [NonSerialized] VisualElement _root, _head, _chips, _chipScroll, _hint, _settingsPage, _foot, _busyFoot;
        [NonSerialized] YanKTabs _tabs;
        [NonSerialized] Mark _clock;
        [NonSerialized] Button _add, _rescan, _clear, _target, _replace, _copy, _convert, _cancel;
        [NonSerialized] Label _hintText;
        [NonSerialized] StageBar _progress;
        [NonSerialized] string _shownSources;

        // ── The window's life ──

        protected override void OnEnable()
        {
            base.OnEnable();
            minSize = new Vector2(320f, 420f);
            EditorApplication.update += Tick;
            EditorApplication.hierarchyChanged += OnOutsideChange;
            EditorApplication.projectChanged += OnProjectEdited;
            Undo.undoRedoPerformed += OnOutsideChange;
            RenderPipelineManager.activeRenderPipelineTypeChanged += OnProjectEdited;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            BackupStore.Changed += RefreshHistory;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            EditorApplication.update -= Tick;
            EditorApplication.hierarchyChanged -= OnOutsideChange;
            EditorApplication.projectChanged -= OnProjectEdited;
            Undo.undoRedoPerformed -= OnOutsideChange;
            RenderPipelineManager.activeRenderPipelineTypeChanged -= OnProjectEdited;
            AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
            BackupStore.Changed -= RefreshHistory;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            StopWork();
        }

        /// <summary>One piece of whatever is under way: a conversion, a scan, or looking at the materials of the list.</summary>
        internal void Tick()
        {
            if (!IsBuilt) return;
            ScanIfDue();
            if (IsConverting) TickJob();
            else if (_finder != null) TickScan();
            else { TickList(); TickDetails(); TickHistory(); }
        }

        void StopWork()
        {
            try { AbortJob(); }
            finally
            {
                StopDetails();
                RememberTicks();
                LiveMaterialAccess.DropCopy();
                if (_finder != null)
                {
                    // Only a part of them, so the next scan has to find the rest.
                    _learned = _finder.Memory();
                    _entries = null;
                    _finder = null;
                }
            }
        }

        internal void BeforeReload()
        {
            StopWork();
            // Nothing new when nobody saw the window since the last one: then what it was given still counts.
            if (_learned != null) _memory = _learned;
        }

        static bool IsPlaying => PlayMode.IsOn;

        /// <summary>A conversion ends before Play Mode, with what is saved by then.</summary>
        void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode) AbortJob(true);
            if (!IsShown) return;
            RefreshTicks();
            RefreshDetail();
            RefreshHistory();
        }

        /// <summary>Nothing may be changed until this is over.</summary>
        internal bool IsBusy => IsConverting || _finder != null;
        /// <summary>Some materials of the list are still to be looked at.</summary>
        internal bool IsLooking => _lookMore;

        // ── Building ──

        protected override void Build(VisualElement root)
        {
            _root = root;
            YanKUI.AddSheet(root, kSheet);
            root.Add(_head = BuildHead());

            _tabs = new YanKTabs(("material", T("ymcMaterials")), ("history", T("ymcHistory")), ("options", T("ymcSettings")));
            var history = _tabs.At((int)Page.History);
            _clock = AddClock(history.Q<YanKIcon>(), 15f);
            history.RegisterCallback<PointerEnterEvent>(_ => _clock.MarkDirtyRepaint());
            history.RegisterCallback<PointerLeaveEvent>(_ => _clock.MarkDirtyRepaint());
            _tabs.Picked += page => ShowPage((Page)page);
            root.Add(_tabs);
            root.Add(Pages(_materialsPage = BuildMaterials(), _historyPage = BuildHistory(), _settingsPage = BuildSettings()));

            root.Add(_foot = BuildFoot());
            root.Add(_busyFoot = YanKUI.Foot(_progress = new StageBar(), _cancel = YanKUI.Button(null, T("ymcCancel"), CancelWork)));

            root.RegisterCallback<GeometryChangedEvent>(e => SetWidth(e.newRect.width));
            root.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            YanKUI.OnDrop(root, () => !IsBusy && Dragged().Any(), () => AddSources(Dragged()));
        }

        protected override void Built()
        {
            // Left over if Unity was closed in the middle of a conversion.
            Bake.BakeTemp.Clear();
            // In another language now.
            foreach (var entry in Entries) entry.Lines = LinesOf(entry);
            // The found materials don't outlive a script reload, the sources do.
            _scanDue = _entries == null && _sources.Count > 0;
            SetWidth(position.width);
            ShowPage(_page);
            RefreshAll();
            ScanIfDue();
        }

        VisualElement BuildHead()
        {
            _chips = YanKUI.Box("ymc-sources");
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.AddToClassList("ymc-sources__scroll");
            scroll.Add(_chips);
            _chipScroll = scroll;
            _hint = YanKUI.Box("ymc-hint", _hintText = YanKUI.Text(null, "yk-name"));
            var line = YanKUI.Line(_chipScroll, _hint, _add = YanKUI.Opener(null, T("ymcAdd"), AddMenu),
                _rescan = YanKUI.Flat("refresh", Rescan, T("ymcRescan")), _clear = YanKUI.Flat("trash", ClearSources, T("ymcClear")));
            line.AddToClassList("ymc-sources__line");
            return YanKUI.Head(line);
        }

        VisualElement BuildFoot()
        {
            var to = YanKUI.Text(T("ymcTo"));
            to.AddToClassList("ymc-to");
            _target = YanKUI.Opener(null, string.Empty, TargetMenu);
            _target.AddToClassList("ymc-target");
            _replace = YanKUI.Button(null, T("ymcReplace"), () => PickReplace(true), T("ymcReplaceTip"));
            _copy = YanKUI.Button(null, T("ymcCopy"), () => PickReplace(false));
            _convert = YanKUI.Primary(null, T("ymcConvert"), () => Convert(Entries.Where(IsTicked)));
            return YanKUI.Foot(to, _target, YanKUI.Space(), YanKUI.Segment(_replace, _copy), _convert);
        }

        void SetWidth(float width)
        {
            if (float.IsNaN(width) || width <= 0f) return;
            bool wide = width >= kWide, changed = wide != _wide;
            _wide = wide; _tight = width < kTight;
            _root.EnableInClassList("ymc-wide", _wide);
            _root.EnableInClassList("ymc-tight", _tight);
            _hintText.text = T(width < kShortHint ? "ymcDropHintShort" : "ymcDropHint");
            // Opened rows only exist where the details have no place of their own.
            if (changed && IsBuilt) _root.schedule.Execute(() => { RefreshRows(); RefreshHistory(); });
        }

        void ShowPage(Page page)
        {
            _page = page;
            _tabs.Set((int)page);
            YanKUI.Show(_materialsPage, page == Page.Materials);
            YanKUI.Show(_historyPage, page == Page.History);
            YanKUI.Show(_settingsPage, page == Page.Settings);
            _clock.MarkDirtyRepaint();
        }

        // ── Sources ──

        static IEnumerable<MaterialSource> Dragged()
        {
            foreach (var o in DragAndDrop.objectReferences)
            {
                var source = MaterialSource.Of(o);
                if (source != null) yield return source;
            }
        }

        bool HasSource(MaterialSource source) => _sources.Any(s => s.Same(source));

        internal void AddSources(IEnumerable<MaterialSource> sources)
        {
            bool any = false;
            foreach (var source in sources.ToList())
            {
                if (HasSource(source)) continue;
                _sources.Add(source);
                any = true;
            }
            if (!any) return;
            ShowPage(Page.Materials);
            Rescan();
        }

        void RemoveSources(IEnumerable<MaterialSource> sources)
        {
            foreach (var source in sources.ToList()) _sources.RemoveAll(s => s.Same(source));
            if (_sources.Count == 0) ClearSources();
            else Rescan();
        }

        void ClearSources()
        {
            _sources.Clear();
            _finder = null;
            _entries = null;
            _learned = _memory = null;
            _scanDue = false;
            _untickedFiles.Clear();
            _untickedLoose.Clear();
            _filter = Filter.All;
            Say(null);
            RefreshAll();
        }

        GenericMenu AddMenu()
        {
            var menu = new GenericMenu();
            void Item(string key, List<MaterialSource> sources)
            {
                bool on = sources.Count > 0 && sources.All(HasSource);
                if (sources.Count == 0) menu.AddDisabledItem(new GUIContent(T(key)));
                else menu.AddItem(new GUIContent(T(key)), on, () => { if (on) RemoveSources(sources); else AddSources(sources); });
            }
            Item("ymcAddSelection", Selection.objects.Select(MaterialSource.Of).Where(s => s != null).ToList());
            Item("ymcAddScenes", new List<MaterialSource> { MaterialSource.OpenScenes });
            Item("ymcAddProject", new List<MaterialSource> { MaterialSource.Project });
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(T("ymcAddFolder")), false, PickFolder);
            return menu;
        }

        void PickFolder()
        {
            string picked = EditorUtility.OpenFolderPanel(T("ymcAddFolder"), "Assets", string.Empty);
            if (string.IsNullOrEmpty(picked)) return;
            var source = MaterialSource.Of(AssetDatabase.LoadAssetAtPath<DefaultAsset>(FileUtil.GetProjectRelativePath(picked.Replace('\\', '/'))));
            if (source != null) AddSources(new[] { source });
            else Say(T("ymcBadFolder"), true);
        }

        // ── Showing what is true now ──

        bool IsShown => IsBuilt && _list != null;

        void RefreshAll()
        {
            RefreshSources();
            RefreshRows();
            RefreshHistory();
            RefreshSettings();
            RefreshTarget();
            RefreshBusy();
        }

        /// <summary>Objects and files were renamed, deleted or brought back. What became of the materials themselves is only looked at by a new scan.</summary>
        void OnOutsideChange()
        {
            if (!IsShown || IsConverting) return;
            if (_shownSources != SourceNames()) RefreshSources();
            if (_entries != null && _entries.RemoveAll(e => e.Found.IsLoaded && e.Found.IsGone) > 0) RefreshRows();
        }

        /// <summary>A shader can have come or gone, or another pipeline is in use.</summary>
        void OnProjectEdited()
        {
            _index = null;
            if (!IsShown || IsConverting) return;
            _targets = null;
            RefreshTarget();
            if (_entries != null && _entries.RemoveAll(e => e.Found.IsGone) > 0) RefreshRows();
            OnOutsideChange();
        }

        string SourceNames() => string.Join("\n", _sources.Select(s => s.kind != SourceKind.Asset ? s.kind.ToString() : s.asset != null ? s.asset.name : string.Empty));

        void RefreshSources()
        {
            _shownSources = SourceNames();
            _chips.Clear();
            foreach (var source in _sources)
            {
                var shown = source.kind == SourceKind.Asset ? new YanKObject(source.asset)
                    : YanKUI.Box("yk-object", new YanKIcon(source.kind == SourceKind.Project ? "folder" : "layers", 13f), YanKUI.Text(T(source.kind == SourceKind.Project ? "ymcAddProject" : "ymcAddScenes"), "yk-name"));
                var close = YanKUI.Flat("close", () => RemoveSources(new[] { source }), null, 9f);
                close.SetEnabled(!IsBusy);
                _chips.Add(YanKUI.Box("ymc-source", shown, close));
            }
            YanKUI.Show(_chipScroll, _sources.Count > 0);
            YanKUI.Show(_hint, _sources.Count == 0);
        }

        /// <summary>While something is under way the foot shows how far it is, and everything that would change it waits.</summary>
        void RefreshBusy()
        {
            YanKUI.Show(_foot, !IsBusy);
            YanKUI.Show(_busyFoot, IsBusy);
            _add.SetEnabled(!IsBusy);
            _rescan.SetEnabled(!IsBusy && _sources.Count > 0);
            _clear.SetEnabled(!IsBusy && _sources.Count > 0);
            foreach (var close in _chips.Query<Button>().ToList()) close.SetEnabled(!IsBusy);
            _settingsPage.SetEnabled(!IsConverting);
            _historyPage.SetEnabled(!IsBusy);
            RefreshTicks();
        }

        // ── Keys ──

        static bool IsText(VisualElement at)
        {
            for (; at != null; at = at.parent) if (at is TextField || at is ToolbarSearchField) return true;
            return false;
        }

        void OnKey(KeyDownEvent e)
        {
            if (_page != Page.Materials || _entries == null) return;
            var at = e.target as VisualElement;
            if (e.actionKey && e.keyCode == KeyCode.F) FocusSearch();
            else if (IsText(at))
            {
                if (e.keyCode != KeyCode.Escape) return;
                LeaveSearch();
            }
            else if (e.actionKey && e.keyCode == KeyCode.A) TickShown(true);
            else if (e.modifiers != EventModifiers.None && e.modifiers != EventModifiers.FunctionKey || !ListKey(e.keyCode, at)) return;
            e.StopPropagation();
        }
    }
}
