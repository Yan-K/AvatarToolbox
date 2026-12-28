using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Yan-K Physics Converter: converts the physics and constraints of avatars from one system to another.</summary>
    public sealed partial class PhysicsConverterWindow : YanKWindow
    {
        protected override string ToolTitle => L("ypcTitle", "Yan-K Physics Converter");
        protected override string TabIcon => "Cloth Icon";

        [MenuItem("Tools/Yan-K/Physics Converter")]
        public static void ShowWindow() => GetWindow<PhysicsConverterWindow>();

        [Serializable]
        private sealed class Source
        {
            public GameObject Object;
            /// <summary>Picked by the user; empty = beside the file.</summary>
            public string Folder;
            [NonSerialized] private SourceRoot _root;

            public SourceRoot Root
            {
                get
                {
                    _root ??= SourceRoot.From(Object);
                    if (!string.IsNullOrEmpty(Folder)) _root.OutputFolder = Folder;
                    return _root;
                }
            }

            /// <summary>The file may have another name or be in another folder by now.</summary>
            public bool IsMoved => _root != null && _root.Kind == SourceKind.PrefabAsset && _root.AssetPath != AssetDatabase.GetAssetPath(Object);

            public void Renew() => _root = null;
        }

        [SerializeField] private List<Source> _sources = new List<Source>();
        [SerializeField] private ItemSet _takenOut = new ItemSet(), _opened = new ItemSet();
        [SerializeField] private ItemGroups _merged = new ItemGroups();
        [SerializeField] private int _physicsTarget = kNoTarget, _constraintTarget = kNoTarget;
        private const int kNoTarget = -1;

        [NonSerialized] private ConversionChoice _choice;
        [NonSerialized] private ScanResult _scan;
        [NonSerialized] private List<UnityEngine.Object> _made = new List<UnityEngine.Object>();
        [NonSerialized] private int _alive;
        /// <summary>What the open scenes lack for the targets, asked again at every change of a scene.</summary>
        [NonSerialized] private List<Issue> _sceneNotes = new List<Issue>();
        [NonSerialized] private bool _scenesChanged;
        private static readonly TypeFinder s_types = new TypeFinder();

        protected override void OnEnable()
        {
            base.OnEnable();
            minSize = new Vector2(320f, 420f);
            _choice = new ConversionChoice((scan, request) => NewPlanner().Build(scan, request), _takenOut, _merged);
            Undo.undoRedoPerformed += RefreshOutside;
            EditorApplication.hierarchyChanged += RefreshOutside;
            EditorApplication.projectChanged += RefreshOutside;
            EditorApplication.playModeStateChanged += PlayModeChanged;
            ObjectChangeEvents.changesPublished += ScenesChanged;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            Undo.undoRedoPerformed -= RefreshOutside;
            EditorApplication.hierarchyChanged -= RefreshOutside;
            EditorApplication.projectChanged -= RefreshOutside;
            EditorApplication.playModeStateChanged -= PlayModeChanged;
            ObjectChangeEvents.changesPublished -= ScenesChanged;
            EditorApplication.update -= LookAtScenes;
            _scenesChanged = false;
        }

        private static Planner NewPlanner() => new Planner(Registry.Adapters, s_types);

        // ── Sources ──

        /// <summary>Without those that are gone, which an Undo may bring back.</summary>
        private IEnumerable<Source> Alive => _sources.Where(s => s.Object);

        private void AddSources(IEnumerable<GameObject> dropped)
        {
            bool changed = false;
            foreach (var one in dropped)
            {
                var root = SourceRoot.From(one);
                if (root == null || Alive.Any(s => s.Root.Covers(root.Root.transform))) continue;
                // What is inside of the new one comes with it.
                _sources.RemoveAll(s => !s.Object || root.Covers(s.Root.Root.transform));
                _sources.Add(new Source { Object = root.Root });
                changed = true;
            }
            if (!changed) return;
            Say(null);
            Rescan();
        }

        private void RemoveSource(Source source)
        {
            _sources.Remove(source);
            Rescan();
        }

        private void ClearSources()
        {
            _sources.Clear();
            _takenOut.Clear();
            _opened.Clear();
            _merged.Clear();
            Say(null);
            Rescan();
        }

        /// <summary>Whether it becomes a new file, whatever the foot says.</summary>
        private bool MakesFile(Source source) =>
            source.Root.Kind == SourceKind.PrefabAsset || source.Root.Kind == SourceKind.PrefabStage && Originals == OriginalMode.ConvertCopy;

        private void PickFolder(Source source)
        {
            string picked = EditorUtility.OpenFolderPanel(L("ypcFolder", "Folder for the Copy"), source.Root.OutputFolder ?? "Assets", string.Empty);
            if (string.IsNullOrEmpty(picked)) return;
            string folder = FileUtil.GetProjectRelativePath(picked);
            if (folder != "Assets" && !folder.StartsWith("Assets/", StringComparison.Ordinal))
            {
                Say(L("ypeFolderOutside", "Choose a folder inside this project"), true);
                return;
            }
            // It may have been made in the dialog.
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.Refresh();
            source.Folder = folder;
            Say(null);
            Rescan();
        }

        // ── Scanning and planning ──

        private void Rescan()
        {
            if (!IsShown) return;
            _scan = null;
            foreach (var source in _sources) source.Renew();
            var roots = Alive.Select(s => s.Root).ToList();
            if (roots.Count > 0) Try(() => _scan = new Scanner(Registry.Adapters, s_types, ComponentDefaults.Shared).Scan(roots, ReadOptions().IncludeInactive));
            if (_scan != null)
            {
                _takenOut.Follow(_scan);
                _opened.Follow(_scan);
                _merged.Follow(_scan);
            }
            _alive = CountAlive();
            Replan();
        }

        private void Replan()
        {
            if (!IsShown) return;
            Try(() => _choice.Show(_scan, PreviewRequest));
            RefreshAll();
        }

        private ConversionRequest NewRequest(ConvertOptions options) => new ConversionRequest
        {
            PhysicsTarget = _physicsTarget == kNoTarget ? (SystemId?)null : (SystemId)_physicsTarget,
            ConstraintTarget = _constraintTarget == kNoTarget ? (SystemId?)null : (SystemId)_constraintTarget,
            Originals = Originals,
            Options = options,
        };

        /// <summary>Fitting takes long and changes only numbers that the preview doesn't show.</summary>
        private ConversionRequest PreviewRequest()
        {
            var options = ReadOptions();
            options.ExactFit = false;
            options.Preview = true;
            return NewRequest(options);
        }

        /// <summary>Runs what reads other people's components. False when it went wrong or the user stopped it.</summary>
        private bool Try(Action work)
        {
            try
            {
                work();
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception e)
            {
                Debug.LogException(e);
                Say(e.Message, true);
                return false;
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        // ── Converting ──

        private void Convert()
        {
            Say(null);
            var shown = new ItemSet();
            shown.Set(_choice.Items.Where(_choice.IsTicked), true);
            // The scene may have changed since the preview.
            Rescan();
            // Stopped by the user while reading the animations: then the list says so, and nothing is converted.
            if (_scan == null || _scan.Animations?.IsComplete == false || CountTicked() == 0) return;
            if (_choice.Items.Any(i => _choice.IsTicked(i) && !shown.Contains(i)))
            {
                Say(L("ypcListChanged", "The list has changed. Check it and convert again"), true);
                return;
            }

            var scan = _scan;
            var around = _sceneNotes.ToList();
            var options = ReadOptions();
            var request = _choice.Request(NewRequest(options));
            Report report = null;
            Try(() =>
            {
                var planner = NewPlanner();
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                report = new Applier().Apply(planner.Build(scan, request), left => planner.Build(scan, left));
                foreach (var issue in scan.Issues.Concat(around)) Issue.Add(report.Issues, issue);
                if (options.AddWhatItNeeds) Applier.AddToScenes(report, Registry.Adapters, s_types, group);
            });
            if (report != null) _made = report.Items.SelectMany(i => i.Created).ToList();
            Rescan();
            if (report != null) Tell(report);
        }

        private void Tell(Report report)
        {
            var refused = report.Issues.Find(i => i.Level == IssueLevel.Error);
            if (report.Items.Count == 0 && refused != null)
            {
                Say(PhysicsConverterText.Of(refused), true);
                return;
            }
            int converted = report.Count(ItemResult.Converted), failed = report.Count(ItemResult.Failed);
            Say(PhysicsConverterText.Format("ypcDone", "Converted: {0}. Failed: {1}", converted, failed), failed > 0 || converted == 0,
                L("ypcOpenReport", "Report"), () => PhysicsConverterReportWindow.Show(report));
        }

        // ── Changes from outside ──

        /// <summary>
        /// Something changed outside the window. Scanning reads every animation, so it is done again only when components are
        /// gone or back, as after an Undo, or when a file was moved.
        /// </summary>
        private void RefreshOutside()
        {
            if (!IsShown) return;
            if (_alive != CountAlive() || Alive.Any(s => s.IsMoved)) Rescan();
            else
            {
                RefreshNames();
                if (CheckScenes()) RefreshNotices();
            }
        }

        /// <summary>Also a component that is turned on or off, which tells nobody else. Many come at once, so it waits for the next update.</summary>
        private void ScenesChanged(ref ObjectChangeEventStream stream)
        {
            if (!IsShown || _scenesChanged) return;
            _scenesChanged = true;
            EditorApplication.update += LookAtScenes;
        }

        private void LookAtScenes()
        {
            EditorApplication.update -= LookAtScenes;
            _scenesChanged = false;
            if (IsShown && CheckScenes()) RefreshNotices();
        }

        /// <summary>
        /// Asks each target that needs something in the scenes, for the sources of what is ticked. True when the answer changed.
        /// Nothing when converting adds it anyway.
        /// </summary>
        private bool CheckScenes()
        {
            var notes = new List<Issue>();
            var targets = ReadOptions().AddWhatItNeeds ? Array.Empty<(Category, int)>() : new[] { (Category.Physics, _physicsTarget), (Category.Constraint, _constraintTarget) };
            foreach (var (category, target) in targets)
            {
                if (target == kNoTarget || !(Registry.Of((SystemId)target) is ISceneCheck check)) continue;
                var roots = _choice.Of(category).Where(_choice.IsTicked).Select(i => i.Root).Distinct().ToList();
                if (roots.Count == 0) continue;
                try { notes.AddRange(check.CheckScenes(roots, s_types)); }
                catch (Exception e) { Debug.LogException(e); }
            }
            string Said(IEnumerable<Issue> issues) => string.Join("\n", issues.Select(i => i.Level + " " + PhysicsConverterText.Of(i)));
            bool changed = Said(notes) != Said(_sceneNotes);
            _sceneNotes = notes;
            return changed;
        }

        private int CountAlive()
        {
            int count = Alive.Count() + _made.Count(o => o);
            return _scan == null ? count : count + _scan.Items.Count(i => i.Component) + _scan.Unlisted.Count(i => i.Component);
        }

        private void PlayModeChanged(PlayModeStateChange change)
        {
            if (IsShown) RefreshFoot();
        }
    }
}
