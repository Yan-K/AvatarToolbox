using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PhysicsConverter
{
    public sealed partial class PhysicsConverterWindow
    {
        /// <summary>PhysicsConverter.uss.</summary>
        internal const string StyleSheetGuid = "cccc9834a4efbc04fbe1a406d2eff11a";
        private const int kPhysicsPage = 0, kConstraintsPage = 1, kSettingsPage = 2;
        /// <summary>From the first on the settings stand in two columns, from the second on the targets beside the list.</summary>
        private const float kColumns = 460f, kSide = 600f;

        [SerializeField] private int _page;

        [NonSerialized] private VisualElement _head, _chips;
        [NonSerialized] private VisualElement[] _pages;
        [NonSerialized] private ListPage[] _lists;
        [NonSerialized] private YanKTabs _tabs;
        [NonSerialized] private YanKChoice _originals;
        [NonSerialized] private Button _convert;
        [NonSerialized] private string _shownSources;
        [NonSerialized] private bool _side;

        // ── Building ──

        protected override void Build(VisualElement root)
        {
            YanKUI.AddSheet(root, StyleSheetGuid);
            root.Add(_head = BuildSources());

            _tabs = new YanKTabs(
                ("jointsAll", L("ypcPhysics", "Physics")),
                ("link", L("ypcConstraints", "Constraints")),
                ("options", L("ypcSettings", "Settings")));
            _tabs.AddToClassList("ypc-tabs");
            _tabs.Picked += ShowPage;
            root.Add(_tabs);

            _lists = new[] { new ListPage(this, Category.Physics), new ListPage(this, Category.Constraint) };
            _pages = new VisualElement[kSettingsPage + 1];
            _pages[kPhysicsPage] = _lists[0].Root;
            _pages[kConstraintsPage] = _lists[1].Root;
            _pages[kSettingsPage] = BuildSettings();
            root.Add(Pages(_pages));
            root.Add(BuildFoot());

            root.RegisterCallback<GeometryChangedEvent>(e =>
            {
                root.EnableInClassList("ypc-columns", e.newRect.width >= kColumns);
                bool side = e.newRect.width >= kSide;
                root.EnableInClassList("ypc-side", side);
                if (side == _side) return;
                _side = side;
                foreach (var list in _lists) list.FitPane();
            });
            YanKUI.OnDrop(root, () => DragAndDrop.objectReferences.Any(o => o is GameObject), () => AddSources(DragAndDrop.objectReferences.OfType<GameObject>()));
        }

        protected override void Built()
        {
            ShowPage(_page);
            Rescan();
        }

        private VisualElement BuildSources()
        {
            _chips = YanKUI.Box("ypc-sources");
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.AddToClassList("ypc-sources__scroll");
            scroll.Add(_chips);
            var line = YanKUI.Line(
                scroll,
                YanKUI.Flat("refresh", Rescan, L("ypcRescan", "Rescan")),
                YanKUI.Flat("trash", ClearSources, L("ypcClearAll", "Clear All")));
            line.AddToClassList("ypc-sources__line");
            return YanKUI.Head(line);
        }

        private VisualElement BuildFoot()
        {
            _originals = new YanKChoice(L("ypcKeepDisabled", "Keep Disabled"), L("ypcConvertCopy", "Duplicate"), L("ypcDelete", "Delete"));
            _originals.AddToClassList("ypc-originals");
            _originals.At((int)OriginalMode.KeepDisabled).tooltip = L("ypcKeepDisabledTooltip", "Turns the original components off. Turned back on later, they also move the objects added here");
            _originals.At((int)OriginalMode.ConvertCopy).tooltip = L("ypcConvertCopyTooltip", "Duplicates the object and converts the copy. The original is not changed");
            _originals.At((int)OriginalMode.Delete).tooltip = L("ypcDeleteTooltip", "Removes the original components");
            _originals.Picked += index =>
            {
                Originals = (OriginalMode)index;
                Replan();
            };
            _convert = YanKUI.Primary(null, string.Empty, Convert);
            var foot = YanKUI.Foot(_originals, _convert);
            foot.AddToClassList("ypc-foot");
            return foot;
        }

        private void ShowPage(int page)
        {
            _page = page;
            _tabs.Set(page);
            for (int i = 0; i < _pages.Length; i++) YanKUI.Show(_pages[i], i == page);
        }

        // ── Showing what is true now ──

        // After a script reload the window can be told of changes before it is built again.
        private bool IsShown => IsBuilt && _lists != null;

        private void RefreshAll()
        {
            if (!IsShown) return;
            CheckScenes();
            RefreshSources();
            foreach (var list in _lists) list.Refresh();
            RefreshFoot();
        }

        private void RefreshNames()
        {
            if (_shownSources != SourceNames()) RefreshSources();
            foreach (var list in _lists) list.RefreshNames();
        }

        private void RefreshNotices()
        {
            foreach (var list in _lists) list.RefreshNotices();
        }

        private string SourceNames() => string.Join("\n", Alive.Select(s => s.Object.name));

        private void RefreshSources()
        {
            _shownSources = SourceNames();
            _chips.Clear();
            foreach (var source in Alive) _chips.Add(BuildChip(source));
            YanKUI.Show(_head, _chips.childCount > 0);
        }

        private VisualElement BuildChip(Source source)
        {
            var chip = YanKUI.Box("ypc-source", new YanKObject(source.Object));
            if (MakesFile(source))
            {
                var badge = YanKUI.Text(L("ypcCopyBadge", "Copy"), "ypc-source__badge");
                badge.tooltip = L("ypcCopyBadgeTooltip", "Prefab files are converted to a new file. The original is not changed");
                chip.Add(badge);

                string where = source.Root.OutputFolder, title = L("ypcFolder", "Folder for the Copy");
                var folder = YanKUI.Flat("folder", () => PickFolder(source), string.IsNullOrEmpty(where) ? title : title + ": " + where, 11f);
                folder.EnableInClassList("ypc-source__missing", string.IsNullOrEmpty(where));
                chip.Add(folder);
            }
            chip.Add(YanKUI.Flat("close", () => RemoveSource(source), null, 9f));
            return chip;
        }

        private int CountTicked() => _choice.Ticked(Category.Physics) + _choice.Ticked(Category.Constraint);

        private void RefreshFoot()
        {
            _originals.Set((int)Originals);
            // Files are always converted as a copy.
            _originals.SetEnabled(!Alive.Any() || Alive.Any(s => s.Root.Kind != SourceKind.PrefabAsset));

            int count = CountTicked();
            bool playing = EditorApplication.isPlayingOrWillChangePlaymode;
            YanKUI.SetText(_convert, L("ypcConvert", "Convert") + (count > 0 ? " " + count : string.Empty));
            _convert.SetEnabled(count > 0 && !playing);
            _convert.tooltip = playing ? L("ypcPlaying", "Leave Play Mode") : string.Join("\n", _lists.Select(l => l.Summary).Where(s => s != null));
        }
    }
}
