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
    /// <summary>The window: on the Convert page the materials on the left and what they become on the right, then History and Settings. Every part has a file of its own.</summary>
    internal sealed partial class MaterialConverterTool : YanKWindow
    {
        /// <summary>MaterialConverter.uss.</summary>
        const string kSheet = "0c1f0ff885214c7b95438ac757239ebe";
        /// <summary>From here on the targets stand beside the list and Settings has two columns.</summary>
        const float kWide = 600f;
        static readonly Vector2 s_size = new Vector2(780f, 830f);

        enum Page { Convert, History, Settings }

        protected override string ToolTitle => T("ymcTitle");
        protected override string TabIcon => "Material Icon";

        [MenuItem("Tools/Yan-K/Material Converter")]
        static void ShowWindow()
        {
            if (HasOpenInstances<MaterialConverterTool>()) { GetWindow<MaterialConverterTool>(); return; }
            var window = CreateInstance<MaterialConverterTool>();
            var main = EditorGUIUtility.GetMainWindowPosition();
            window.position = new Rect(main.center - s_size / 2f, s_size);
            window.Show();
        }

        [SerializeField] List<MaterialSource> _sources = new List<MaterialSource>();
        [SerializeField] ScanMemory _memory;                       // only over a script reload
        readonly ConverterSettings _settings = new ConverterSettings();

        [NonSerialized] Page _page;
        [NonSerialized] bool _wide = true;
        [NonSerialized] VisualElement _root, _convertPage, _settingsPage, _sourcesRow, _chips, _panes, _right;
        [NonSerialized] ScrollView _chipScroll;
        [NonSerialized] YanKTabs _tabs;
        [NonSerialized] Button _add, _rescan, _clear;
        [NonSerialized] string _shownSources;

        // ── The window's life ──

        protected override void OnEnable()
        {
            base.OnEnable();
            minSize = new Vector2(320f, 480f);
            EditorApplication.update += Tick;
            EditorApplication.hierarchyChanged += OnOutsideChange;
            EditorApplication.projectChanged += OnProjectEdited;
            Undo.undoRedoPerformed += OnOutsideChange;
            RenderPipelineManager.activeRenderPipelineTypeChanged += OnProjectEdited;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            BackupStore.Changed += RefreshHistory;
            EditorApplication.playModeStateChanged += OnPlayMode;
            Selection.selectionChanged += RefreshDropBox;
            TargetList.Changed += OnTargetsChanged;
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
            Selection.selectionChanged -= RefreshDropBox;
            TargetList.Changed -= OnTargetsChanged;
            StopWork();
        }

        /// <summary>One piece of whatever is under way: a conversion, a scan, or what is worked out in the background.</summary>
        internal void Tick()
        {
            if (!IsBuilt) return;
            ScanIfDue();
            if (IsConverting) TickJob();
            else if (_finder != null) TickScan();
            else { TickFacts(); TickAnimations(); TickThumbs(); TickHistory(); }
        }

        void StopWork()
        {
            try { AbortJob(); }
            finally
            {
                StopAnimations();
                RememberTicks();
                LiveMaterialAccess.DropCopy();
                if (_finder != null)
                {
                    // Only a part of them, so the next scan has to find the rest.
                    _learned = _finder.Memory();
                    _all = _entries = null;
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
            RefreshGo();
            RefreshHistory();
        }

        /// <summary>Nothing may be changed until this is over.</summary>
        internal bool IsBusy => IsConverting || _finder != null;
        /// <summary>Something is still worked out in the background: what replacing means, or which animations no longer fit.</summary>
        internal bool IsLooking => _factsDue || _facts != null || _animations != null;

        // ── Building ──

        protected override void Build(VisualElement root)
        {
            _root = root;
            YanKUI.AddSheet(root, kSheet);
            _tabs = new YanKTabs((null, T("ymcConvert")), (null, T("ymcHistory")), (null, T("ymcSettings")));
            _tabs.Picked += page => ShowPage((Page)page);
            root.Add(_tabs);
            root.Add(Pages(_convertPage = BuildConvert(), BuildAsk(), _historyPage = BuildHistory(), _settingsPage = BuildSettings()));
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
            _scanDue = _all == null && _sources.Count > 0;
            SetWidth(position.width);
            ShowPage(_page);
            RefreshAll();
            ScanIfDue();
        }

        VisualElement BuildConvert()
        {
            _right = YanKUI.Box("ymc-right", BuildTargets(), BuildMode(), BuildAmount(), BuildGo());
            _panes = YanKUI.Box("ymc-panes", BuildList(), _right);
            var page = YanKUI.Box("ymc-convert", _sourcesRow = BuildSources(), _panes);
            page.AddToClassList("yk-page");
            return page;
        }

        VisualElement BuildSources()
        {
            _chips = YanKUI.Box("ymc-chips");
            _chipScroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            _chipScroll.AddToClassList("ymc-chips__scroll");
            _chipScroll.Add(_chips);
            _add = YanKUI.Opener(null, T("ymcAdd"), AddMenu);
            _rescan = YanKUI.Button(null, T("ymcRescan"), Rescan);
            _clear = YanKUI.Button(null, T("ymcClear"), ClearSources);
            return YanKUI.Box("ymc-sources", _chipScroll, _add, _rescan, _clear);
        }

        void SetWidth(float width)
        {
            if (float.IsNaN(width) || width <= 0f) return;
            bool wide = width >= kWide, changed = wide != _wide;
            _wide = wide;
            _root.EnableInClassList("ymc-narrow", !_wide);
            // History shows more of a record where there is room.
            if (changed && IsBuilt) _root.schedule.Execute(RefreshHistory);
        }

        void ShowPage(Page page)
        {
            _page = page;
            _tabs.Set((int)page);
            // The wizard takes the whole Convert page while it is open.
            YanKUI.Show(_convertPage, page == Page.Convert && _pages == null);
            YanKUI.Show(_askView, page == Page.Convert && _pages != null);
            YanKUI.Show(_historyPage, page == Page.History);
            YanKUI.Show(_settingsPage, page == Page.Settings);
            if (page == Page.Settings) RefreshSettings();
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
                if (source == null || HasSource(source)) continue;
                _sources.Add(source);
                any = true;
            }
            if (!any) return;
            ShowPage(Page.Convert);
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
            if (IsBusy) return;
            _sources.Clear();
            _finder = null;
            _all = _entries = null;
            _learned = _memory = null;
            _scanDue = false;
            _untickedFiles.Clear();
            _untickedLoose.Clear();
            ClearResults();
            Say(null);
            RefreshAll();
        }

        static List<MaterialSource> Selected() => Selection.objects.Select(MaterialSource.Of).Where(s => s != null).ToList();

        GenericMenu AddMenu()
        {
            var menu = new GenericMenu();
            void Item(string key, List<MaterialSource> sources)
            {
                bool on = sources.Count > 0 && sources.All(HasSource);
                if (sources.Count == 0) menu.AddDisabledItem(new GUIContent(T(key)));
                else menu.AddItem(new GUIContent(T(key)), on, () => { if (on) RemoveSources(sources); else AddSources(sources); });
            }
            Item("ymcAddSelection", Selected());
            Item("ymcAddScenes", new List<MaterialSource> { MaterialSource.OpenScenes });
            Item("ymcAddProject", new List<MaterialSource> { MaterialSource.Project });
            Item("ymcAddPackages", new List<MaterialSource> { MaterialSource.ProjectAndPackages });
            menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent(T("ymcAddFolder")), false, AddFolder);
            return menu;
        }

        /// <summary>Answers in place of the folder dialog, for tests: gets the title, returns a path in the project or null.</summary>
        internal static Func<string, string> FolderPicker;

        static string PickFolder(string title)
        {
            if (FolderPicker != null) return FolderPicker(title);
            string picked = EditorUtility.OpenFolderPanel(title, "Assets", string.Empty);
            if (string.IsNullOrEmpty(picked)) return null;
            string own = FileUtil.GetProjectRelativePath(picked.Replace('\\', '/'));
            return OutputFolder.Normalize(own.Length > 0 ? own : picked);
        }

        void AddFolder()
        {
            string picked = PickFolder(T("ymcAddFolder"));
            if (picked == null) return;
            var source = MaterialSource.Of(AssetDatabase.LoadAssetAtPath<DefaultAsset>(picked));
            if (source != null) AddSources(new[] { source });
        }

        // ── Showing what is true now ──

        bool IsShown => IsBuilt && _list != null;

        void RefreshAll()
        {
            if (!IsShown) return;
            RefreshSources();
            RefreshRows();
            RefreshTargets();
            RefreshMode();
            RefreshGo();
            RefreshHistory();
            RefreshSettings();
        }

        /// <summary>Objects and files were renamed, deleted or brought back. What became of the materials themselves is only looked at by a new scan.</summary>
        void OnOutsideChange()
        {
            if (!IsShown || IsConverting) return;
            if (_shownSources != SourceNames()) RefreshSources();
            if (_all != null && _all.RemoveAll(e => e.Found.IsLoaded && e.Found.IsGone) > 0) Refilter();
        }

        /// <summary>A shader can have come or gone, or another pipeline is in use.</summary>
        void OnProjectEdited()
        {
            if (!IsShown || IsConverting) return;
            if (_all != null && _all.RemoveAll(e => e.Found.IsGone) > 0) Refilter();
            OnOutsideChange();
            _factsDue = _settings.Replace.Value;
        }

        string SourceNames() => string.Join("\n", _sources.Select(s => s.kind != SourceKind.Asset ? s.kind.ToString() : s.asset != null ? s.asset.name : string.Empty));

        static string SourceIcon(SourceKind kind) => kind == SourceKind.OpenScenes ? "layers" : kind == SourceKind.ProjectAndPackages ? "package" : "folder";
        static string SourceText(SourceKind kind) => T(kind == SourceKind.OpenScenes ? "ymcAddScenes" : kind == SourceKind.ProjectAndPackages ? "ymcAddPackages" : "ymcAddProject");

        void RefreshSources()
        {
            _shownSources = SourceNames();
            _chips.Clear();
            foreach (var source in _sources)
            {
                var shown = source.kind == SourceKind.Asset ? new YanKObject(source.asset)
                    : YanKUI.Box("yk-object", new YanKIcon(SourceIcon(source.kind), 13f), YanKUI.Text(SourceText(source.kind), "yk-name"));
                var close = YanKUI.Flat("close", () => { if (!IsBusy) RemoveSources(new[] { source }); }, null, 9f);
                _chips.Add(YanKUI.Box("ymc-chip", shown, close));
            }
            YanKUI.Show(_sourcesRow, _sources.Count > 0);
            RefreshDropBox();
        }

        /// <summary>While something is under way only the bar and the list's scrolling are left; everything that would change it waits.</summary>
        void RefreshBusy()
        {
            bool busy = IsBusy;
            foreach (var part in new[] { _sourcesRow, _find, _targetPane, _how, _amount }) { part.SetEnabled(!busy); part.EnableInClassList("ymc-dim", busy); }
            // Dimmed, but it still scrolls: its boxes are disabled row by row.
            _list.EnableInClassList("ymc-dim", busy);
            _historyPage.SetEnabled(!busy);
            _settingsPage.SetEnabled(!IsConverting);
            _list.RefreshItems();
            RefreshGo();
        }

        // ── Keys ──

        static bool IsText(VisualElement at)
        {
            for (; at != null; at = at.parent) if (at is TextField || at is ToolbarSearchField) return true;
            return false;
        }

        void OnKey(KeyDownEvent e)
        {
            if (_page != Page.Convert || _entries == null) return;
            var at = e.target as VisualElement;
            bool action = e.ctrlKey || e.commandKey;
            if (IsText(at))
            {
                // Only the list's own search lets go of its text.
                if (e.keyCode != KeyCode.Escape || !IsIn(at, _search)) return;
                LeaveSearch();
            }
            else if (action && e.keyCode == KeyCode.F) FocusSearch();
            else if (action && e.keyCode == KeyCode.A) TickShown(true);
            else if (e.keyCode == KeyCode.Escape && _searchText.Length > 0) LeaveSearch();
            else if (action || e.altKey || !ListKey(e.keyCode, at)) return;
            e.StopPropagation();
        }

        static bool IsIn(VisualElement at, VisualElement parent)
        {
            for (; at != null; at = at.parent) if (at == parent) return true;
            return false;
        }
    }
}
