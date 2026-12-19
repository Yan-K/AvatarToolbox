using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>One line of the target menu: a shader, and whether this project can use it.</summary>
    internal sealed class TargetChoice
    {
        public readonly ShaderFamily Family;
        public readonly VariantInfo Variant;
        public readonly VariantStatus Status;

        public TargetChoice(ShaderFamily family, VariantInfo variant) { Family = family; Variant = variant; Status = variant.Status; }

        public string Id => Family.Id + "/" + Variant.id;
        public string Menu => Variant.menuName ?? Family.MenuName;
        public string Name => NameOf(Family, Variant);

        /// <summary>The family's first shader goes by the family's name, so "Poiyomi" stays short and "URP Unlit" is not taken for "URP".</summary>
        public static string NameOf(ShaderFamily family, VariantInfo variant) =>
            variant?.displayName == null ? variant?.ownName ?? family.DisplayName : family.Variants().FirstOrDefault(v => v.canWrite && v.displayName != null)?.id == variant.id ? family.DisplayName : variant.displayName;

        /// <summary>The name, and why it can't be used.</summary>
        public string Reason => ReasonFor(Variant.displayName);

        public string ReasonFor(string name)
        {
            switch (Status)
            {
                case VariantStatus.NotInstalled: return T("ymcNotInstalled", name);
                case VariantStatus.UrpTooOld: return T("ymcNeedsNewerUrp", name);
                case VariantStatus.WrongPipeline: return T(Family.Id == "urp" || Family.Id == "hdrp" ? "ymcNotActive" : Variant.pipelines == PipelineMask.BuiltIn ? "ymcNeedsBuiltIn" : "ymcNeedsUrp", name);
                default: return name;
            }
        }
    }

    /// <summary>What to convert to, the prediction for the list, and the conversion itself.</summary>
    internal sealed partial class MaterialConverterTool
    {
        /// <summary>A conversion from the press of the button to the message at its end.</summary>
        sealed class Job
        {
            public List<Entry> Waiting;                            // their materials are not loaded yet
            public readonly List<Entry> Entries = new List<Entry>();      // the same order as Run.Items
            public readonly List<ConversionItem> Items = new List<ConversionItem>();
            public int Total;
            public TargetChoice Target;
            public WriteOptions Options;
            public IBakePlan Plan;
            public ConversionRun Run;                              // once everything is loaded
            public bool Cancelled, ProgressBar;
            public DateTime Start;
            public ReplaceScope Scope;                             // null = only copies
            public ReplaceOutput Output;                           // the same
            public bool Locks, Held;                               // Poiyomi; held = the selection, for copies that get locked
        }

        [NonSerialized] List<TargetChoice> _targets;               // null = look again: a shader or the pipeline changed
        [NonSerialized] TargetChoice _chosen;
        [NonSerialized] Job _job;

        bool IsConverting => _job != null;

        // ── The target ──

        TargetChoice Target
        {
            get
            {
                if (_targets != null) return _chosen;
                var before = _chosen;
                _targets = ShaderFamilies.Targets().Select(t => new TargetChoice(t.family, t.variant)).ToList();
                string id = _settings.Target.Value;
                _chosen = _targets.FirstOrDefault(t => t.Id == id) ?? _targets.FirstOrDefault(t => t.Status == VariantStatus.Ready) ?? _targets.FirstOrDefault();
                if (before?.Id != _chosen?.Id || before?.Status != _chosen?.Status) Forget(false);
                return _chosen;
            }
        }

        /// <summary>Whether something can be converted to the target at all.</summary>
        bool CanEstimate => Target?.Status == VariantStatus.Ready;

        internal void PickTarget(TargetChoice target)
        {
            if (IsBusy || target.Id == Target?.Id) return;
            _settings.Target.Value = target.Id;
            _chosen = target;
            Forget(true);
            RefreshAll();
        }

        internal GenericMenu TargetMenu()
        {
            var menu = new GenericMenu();
            _targets = null;
            var now = Target;
            FamilyGroup? group = null;
            foreach (var name in _targets.GroupBy(t => t.Menu))
            {
                var shaders = name.ToList();
                if (group != null && group != shaders[0].Family.Group) menu.AddSeparator(string.Empty);
                group = shaders[0].Family.Group;
                string title = YanKUI.Item(name.Key).text;
                // One line is enough where there is nothing to pick from.
                if (shaders.Count == 1 || shaders[0].Status != VariantStatus.Ready && shaders.All(t => t.Status == shaders[0].Status)) Line(title, shaders[0], title);
                else foreach (var shader in shaders) { string own = YanKUI.Item(shader.Variant.displayName).text; Line(title + "/" + own, shader, title + "/" + own); }
            }
            return menu;

            void Line(string text, TargetChoice target, string named)
            {
                bool on = target.Id == now?.Id;
                if (target.Status == VariantStatus.Ready) menu.AddItem(new GUIContent(text), on, () => PickTarget(target));
                else menu.AddDisabledItem(new GUIContent(target.ReasonFor(named)), on);
            }
        }

        void RefreshTarget()
        {
            if (!IsShown) return;
            var target = Target;
            YanKUI.SetText(_target, target?.Name ?? "—");
            _target.tooltip = target == null ? null : target.Status == VariantStatus.Ready ? target.Variant.displayName : target.Reason;
            _target.SetEnabled(target != null);
            RefreshTicks();
        }

        // ── The prediction ──

        /// <summary>The only place where a plan for textures is made. New textures go where the copies go; one made of nothing in Assets goes beside the first material.</summary>
        IBakePlan NewPlan(Material first) =>
            new BakePlan(_settings.CustomFolder.Value ? _settings.OutputFolder.Value : null, OutputFolder.Beside(AssetDatabase.GetAssetPath(first)));

        void LookAt(Entry entry)
        {
            if (entry.Edited) Renew(entry);
            entry.Edited = false;
            entry.Looked = entry.Seen = VersionOf(entry.Found, 0);
            entry.Known = true;
            entry.State = ConversionState.Waiting;
            entry.Error = null;
            entry.Report = null;
            entry.Variant = null;
            entry.Lines = new List<ReportLine>();
            entry.Variants = 0;
            entry.AsCopy = false;
            if (!IsSupported(entry) || IsKeptShadow(entry)) return;
            var material = entry.Found.Load();
            if (material == null) return;
            if (!entry.Found.IsLoaded) CountLoads(1);

            var item = new ConversionItem(material);
            var plan = NewPlan(material);
            try
            {
                using (var run = new ConversionRun(new[] { item }, Target.Family, _settings.ToOptions(Target.Variant.id), plan, null, _settings.MaxSize.Value))
                {
                    run.Estimate();
                    Take(entry, item);
                }
            }
            finally { (plan as IDisposable)?.Dispose(); }
            if (IsSame(entry)) { entry.Report = null; entry.Error = null; }
            else if (_settings.Replace.Value && entry.State == ConversionState.Ready) LookAround(entry);
            entry.Lines = LinesOf(entry);
        }

        /// <summary>What else replacing this one means. Whether a material in a model can be replaced only turns out when all files were looked at, so nothing is said about those.</summary>
        void LookAround(Entry entry)
        {
            var found = entry.Found;
            if (ReplaceScope.IsOwnFile(found.Guid, found.FileId)) entry.Variants = (_index ??= new VariantIndex()).Complete().Tree(found.Guid).Count - 1;
            else entry.AsCopy = found.Path == null || !(AssetImporter.GetAtPath(found.Path) is ModelImporter) || !OutputFolder.CanWrite(found.Path);
        }

        /// <summary>Everything there is to say about a row, in the language of now.</summary>
        static List<ReportLine> LinesOf(Entry entry)
        {
            var lines = ReportLine.Of(entry.Report, entry.Error);
            string more = entry.Variants > 0 ? Count("ymcVariants", entry.Variants) : entry.AsCopy ? T("ymcCode_savedAsCopy") : null;
            if (more != null) lines.Add(new ReportLine { Icon = "info", Look = "yk-dim", Text = more });
            return lines;
        }

        void Take(Entry entry, ConversionItem item)
        {
            AddAnimations(entry, item);
            entry.Known = true;
            entry.State = item.state;
            entry.Error = item.error;
            entry.Variant = item.variant;
            entry.Report = item.state == ConversionState.Failed ? null : item.report;
            entry.Variants = 0;
            entry.AsCopy = false;
            entry.Lines = LinesOf(entry);
            // The whole material tells more than the guid of its shader.
            if (item.detected != null) entry.Detect(item.detected);
        }

        // ── Replacing ──

        internal void PickReplace(bool replace)
        {
            if (IsBusy || _settings.Replace.Value == replace) return;
            _settings.Replace.Value = replace;
            _index = null;
            Changed(true);
        }

        /// <summary>Asked every time. False = not now.</summary>
        bool MayReplace(ReplaceScope scope)
        {
            if (scope.Count == 0) return true;
            // Version control keeps files read-only until they are checked out, and does that itself.
            bool checksOut = UnityEditor.VersionControl.Provider.isActive;
            if (!checksOut && !AreWritable(scope)) return false;
            if (Ask(T("ymcReplaceTitle"), Count("ymcReplaceAsk", scope.Count), T("ymcReplace")) != 0) return false;
            if (!checksOut) return true;
            CheckOut(scope.Paths);
            return AreWritable(scope);
        }

        bool AreWritable(ReplaceScope scope)
        {
            var locked = scope.Paths.Where(p => FileLock.IsReadOnly(p.path, p.metaOnly)).ToList();
            if (locked.Count > 0) SayReadOnly(locked);
            return locked.Count == 0;
        }

        /// <summary>In the order they are saved: parents first, with the variants that are not in the list, then what becomes a copy.</summary>
        List<Entry> InOrder(List<Entry> asked, ReplaceScope scope)
        {
            var known = Entries.Concat(asked).Where(e => e.Found.Guid != null && e.Found.FileId == MaterialRef.kMain).GroupBy(e => e.Found.Guid).ToDictionary(g => g.Key, g => g.First());
            var all = scope.files.Select(guid => known.TryGetValue(guid, out var entry) ? entry : NewEntry(AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid)), guid)).Where(e => e != null).ToList();
            all.AddRange(asked.Where(e => !all.Contains(e)));
            return all;
        }

        static Entry NewEntry(Material material, string guid)
        {
            if (material == null) return null;
            var found = new FoundMaterial(null, guid, MaterialRef.kMain) { Name = material.name };
            Look(found, material);
            return new Entry(found);
        }

        static void Look(FoundMaterial found, Material material)
        {
            found.Broken = MaterialHealth.Check(material);
            found.ShaderName = MaterialHealth.IsMissing(material.shader) ? null : material.shader.name;
            found.Detected = ShaderFamilies.Detect(MaterialAccess.Open(material));
        }

        /// <summary>The material is another one than when it was found.</summary>
        static void Renew(Entry entry)
        {
            var material = entry.Found.Load();
            if (material == null) return;
            Look(entry.Found, material);
            entry.Detect(entry.Found.Detected);
            entry.Thumb = null;
            entry.ThumbTries = 0;
        }

        /// <summary>A model gave up its own material for the new one, so the row is about that now.</summary>
        void SwapEntry(Entry old, Material now)
        {
            int at = _entries?.IndexOf(old) ?? -1;
            var fresh = at < 0 ? null : NewEntry(now, MaterialRef.Of(now).guid);
            if (fresh == null) return;
            fresh.Found.Users.AddRange(old.Found.Users);
            fresh.Ticked = false; fresh.Outcome = old.Outcome; fresh.Report = old.Report; fresh.Lines = old.Lines; fresh.Variant = old.Variant; fresh.State = old.State; fresh.Known = true;
            _entries[at] = fresh;
            if (_shown == old) _shown = fresh;
        }

        // ── The conversion ──

        /// <summary>Why nothing at all can be converted now, for the buttons. Null when something can.</summary>
        string WhyNot => IsPlaying ? T("ymcPlayMode") : Target != null && Target.Status != VariantStatus.Ready ? Target.Reason : null;

        bool CanConvertThis(Entry entry) => !IsBusy && !IsPlaying && CanEstimate && entry.Outcome != Outcome.Saved && CanTick(entry);

        void ConvertThis(Entry entry)
        {
            if (entry != null && CanConvertThis(entry)) Convert(new[] { entry });
        }

        internal void Convert(IEnumerable<Entry> entries)
        {
            var waiting = entries.ToList();
            if (IsBusy || IsPlaying || !CanEstimate || waiting.Count == 0) return;
            Say(null);
            if (_settings.CustomFolder.Value && !OutputFolder.IsValid(_settings.OutputFolder.Value))
            {
                if (_page == Page.Settings) Say(T("ymcBadFolder"), true);
                else Say(T("ymcBadFolder"), true, T("ymcSettings"), () => ShowPage(Page.Settings));
                return;
            }
            ReplaceScope scope = null;
            if (_settings.Replace.Value)
            {
                // Read again: a file can have changed without the window being told.
                scope = new ReplaceScope(waiting.Select(e => (e.Found.Guid, e.Found.FileId, (IEnumerable<MaterialUser>)e.Found.Users)), new VariantIndex().Complete());
                if (!MayReplace(scope)) return;
                waiting = InOrder(waiting, scope);
            }
            _job = new Job
            {
                Waiting = waiting, Total = waiting.Count, Target = Target, Options = _settings.ToOptions(Target.Variant.id),
                Start = DateTime.UtcNow, Scope = scope, Locks = _settings.PoiLock.Value && Target.Family is PoiyomiFamily
            };
            ShowProgress();
            RefreshBusy();
            _list.RefreshItems();
            RefreshDetail();
        }

        void TickJob()
        {
            double end = EditorApplication.timeSinceStartup + kTickTime * 2;
            var stage = _job.Run?.Stage;
            do
            {
                bool more;
                try { using (ImportWatcher.Ignore()) more = StepJob(); }
                // Single materials fail on their own. Whatever else goes wrong must not come back at every tick.
                catch (Exception e) { Debug.LogException(e); _job.Cancelled = true; more = false; }
                if (!more) { EndJob(true); return; }
                // Before the long step with the textures the bar has to say so.
                if (_job.Run?.Stage == stage) continue;
                _nextShow = 0d;
                break;
            }
            while (EditorApplication.timeSinceStartup < end);
            if (EditorApplication.timeSinceStartup < _nextShow) return;
            _nextShow = EditorApplication.timeSinceStartup + 0.1;
            ShowProgress();
        }

        /// <summary>Loads one material, or goes one step on with the conversion. False = it is over.</summary>
        bool StepJob()
        {
            if (_job.Cancelled && _job.Run == null) return false;
            if (_job.Waiting.Count > 0)
            {
                var entry = _job.Waiting[0];
                _job.Waiting.RemoveAt(0);
                var material = entry.Found.Load();
                if (material == null) return true;
                _job.Entries.Add(entry);
                _job.Items.Add(new ConversionItem(material));
                return true;
            }
            // Afterwards it can no longer be told what they were meant for.
            if (_job.Run == null && StepAnimations(kTickTime)) return true;
            if (_job.Run == null)
            {
                _job.Plan = NewPlan(_job.Items.FirstOrDefault()?.source);
                var copies = new CopyOutput(_settings.CustomFolder.Value ? _settings.OutputFolder.Value : null, _job.Target.Name);
                if (_job.Scope != null) _job.Output = new ReplaceOutput(_job.Items, _job.Scope, copies, _job.Target.Name, _job.Start);
                _job.Run = new ConversionRun(_job.Items, _job.Target.Family, _job.Options, _job.Plan, _job.Output ?? (IConversionOutput)copies, _settings.MaxSize.Value);
                double since = EditorApplication.timeSinceStartup, next = 0d;
                _job.Run.OnTextureProgress = run =>
                {
                    // All of this is one step, in which the window can't draw.
                    double now = EditorApplication.timeSinceStartup;
                    if (now < since + 0.5 || now < next) return true;
                    next = now + 0.1;
                    _job.ProgressBar = true;
                    return !EditorUtility.DisplayCancelableProgressBar(ToolTitle, T("ymcBaking", Mathf.RoundToInt(run.TextureProgress * 100f)), run.TextureProgress);
                };
            }
            try
            {
                bool more = _job.Run.Step();
                // The next step comes in another tick, as the stage is a new one.
                if (_job.Run.Stage == ConversionStage.Saving)
                {
                    if (_job.Output != null) _job.Output.Hold();
                    else if (_job.Locks) { _job.Held = true; SelectionHold.Begin(); }
                }
                ShowSaved();
                return more;
            }
            finally
            {
                if (_job.ProgressBar) EditorUtility.ClearProgressBar();
                _job.ProgressBar = false;
            }
        }

        /// <summary>A row gets its tick as soon as its file is there.</summary>
        void ShowSaved()
        {
            for (int i = 0; i < _job.Items.Count; i++)
            {
                if (_job.Items[i].state != ConversionState.Saved || _job.Entries[i].Outcome == Outcome.Saved) continue;
                Take(_job.Entries[i], _job.Items[i]);
                _job.Entries[i].Outcome = Outcome.Saved;
                if (IsShown) ShowAgain(_job.Entries[i]);
            }
        }

        void ShowProgress()
        {
            var run = _job.Run;
            int loaded = _job.Total - _job.Waiting.Count;
            if (run == null || run.Stage == ConversionStage.Preparing)
            {
                // Loading is half of it.
                int both = loaded + (run?.Done ?? 0);
                _progress.Set(3, 0, both / (2f * _job.Total), T("ymcPreparing", both / 2, _job.Total));
            }
            else if (run.Stage == ConversionStage.Textures) _progress.Set(3, 1, run.TextureProgress, T("ymcBaking", Mathf.RoundToInt(run.TextureProgress * 100f)));
            else _progress.Set(3, 2, (float)run.Done / run.Total, T("ymcSaving", run.Done, run.Total));
            _cancel.tooltip = T(run != null && run.Stage == ConversionStage.Saving ? "ymcCancelSavingTip" : "ymcCancelTip");
        }

        void CancelWork()
        {
            if (_job != null)
            {
                _job.Cancelled = true;
                _job.Run?.Cancel();
            }
            else if (_finder != null)
            {
                EndScan();
                RefreshAll();
            }
        }

        /// <summary>The window closes or the scripts are loaded again: as if cancelled, but nobody is there to be told.</summary>
        void AbortJob(bool tell = false)
        {
            if (_job == null) return;
            try
            {
                _job.Run?.Cancel();
                _job.Run?.Step();
            }
            catch (Exception e) { Debug.LogException(e); }
            finally { EndJob(tell); }
        }

        void EndJob(bool tell)
        {
            var job = _job;
            using var quiet = ImportWatcher.Ignore();
            int textures = 0;
            HistoryRecord record = null;
            Exception wrong = null;
            // What goes wrong in one step must not keep the others from being done, least of all the history.
            void Try(Action step) { try { step(); } catch (Exception e) { Debug.LogException(e); wrong ??= e; } }
            try
            {
                Try(ShowSaved);
                if (job.Output != null)
                {
                    Try(job.Output.Close);
                    if (job.Output.TookBack) Try(() => job.Plan?.Discard(job.Items.Where(i => i.state == ConversionState.Saved).SelectMany(i => i.bakes).Select(b => b.handle).ToList()));
                }
                Try(() => ShowOutcomes(job));
                if (job.Items.Any(i => i.state == ConversionState.Saved))
                {
                    textures = job.Plan?.NewCount ?? 0;
                    var slots = new List<SlotChange>();
                    Try(() => AssignCopies(job, slots));
                    // Before the selection comes back, and before anybody looks at what the files are now.
                    if (job.Locks) Try(() => LockStep.Lock(job.Items, i => job.Output != null && job.Output.IsInTree(i)));
                    Try(() => record = BackupStore.Complete(job.Output?.Record, job.Start, job.Target.Name, job.Items, slots, i => job.Output?.NoteOf(i), _settings.KeepHistory.Value));
                    if (record != null) textures = record.textures;
                    Try(() => ShowResults(job));
                }
            }
            finally
            {
                Try(() => job.Run?.Dispose());
                Try(() => (job.Plan as IDisposable)?.Dispose());
                Try(() => job.Output?.Dispose());
                if (job.Held)
                {
                    var locked = job.Items.Where(i => i.state == ConversionState.Saved && i.result != null).Select(i => MaterialRef.Of(i.result).guid).ToList();
                    Try(() => SelectionHold.End(() => MaterialState.MatchFiles(locked)));
                }
                _job = null;
                _index = null;
                Try(RememberTicks);
            }
            if (job.Items.Count > kLoads) Resources.UnloadUnusedAssets();
            if (!tell) return;

            var done = job.Items.Zip(job.Entries, (item, entry) => (item.state, entry)).ToList();
            int saved = done.Count(d => d.state == ConversionState.Saved), failed = done.Count(d => d.state == ConversionState.Failed), look = done.Count(d => d.state == ConversionState.Saved && NeedsLook(d.entry));
            bool cancelled = job.Cancelled || job.Run != null && job.Run.Cancelled;
            if (job.Output != null && job.Output.Stuck > 0) Say(Count("ymcNotPutBack", job.Output.Stuck), true, T("ymcHistory"), () => ShowPage(Page.History));
            else if (wrong != null && saved + failed == 0) Say(wrong.Message, true);
            else if (cancelled && saved == 0) Say(T("ymcCancelledNothing"));
            else if (saved + failed == 0) Say(null);
            else Say(string.Join(" · ", new[]
            {
                saved > 0 ? T("ymcDoneConverted", saved) : null, textures > 0 ? Count("ymcDoneTextures", textures) : null, look > 0 ? Count("ymcDoneLook", look) : null,
                failed > 0 ? T("ymcDoneFailed", failed) : null, cancelled ? T("ymcDoneCancelled") : null, wrong?.Message
            }.Where(s => s != null)), failed > 0 || wrong != null, record == null ? null : T("ymcUndo"), () => AskRestore(record));
            _targets = null;
            RefreshAll();
        }

        /// <summary>What the rows say about those that were not saved.</summary>
        void ShowOutcomes(Job job)
        {
            for (int i = 0; i < job.Items.Count; i++)
            {
                var item = job.Items[i]; var entry = job.Entries[i];
                if (item.state == ConversionState.Failed) { Take(entry, item); entry.Outcome = Outcome.Failed; Debug.LogException(item.error, item.source); }
                else if (item.state == ConversionState.Saved) entry.Ticked = false;
                // Not looked at before, and only now it turns out that nothing can be done with it.
                else if (item.state == ConversionState.Unsupported || item.state == ConversionState.Skipped) Take(entry, item);
                // It was saved, but the others of its tree were not.
                else if (entry.Outcome == Outcome.Saved) { entry.Outcome = Outcome.None; entry.Known = false; }
            }
        }

        /// <summary>The same for the others. Their reports are complete now, and an original is another material than before.</summary>
        void ShowResults(Job job)
        {
            for (int i = 0; i < job.Items.Count; i++)
            {
                var item = job.Items[i]; var entry = job.Entries[i];
                if (item.state != ConversionState.Saved) continue;
                Take(entry, item);
                if (job.Output == null) continue;
                if (job.Output.IsRemapped(item)) SwapEntry(entry, item.result);
                else if (item.result == item.source) Renew(entry);
            }
        }

        /// <summary>Only what is saved has a file to point to, so this comes last, for whatever is there.</summary>
        void AssignCopies(Job job, List<SlotChange> log)
        {
            if (!_settings.AssignCopies.Value) return;
            var copies = new Dictionary<Material, Material>();
            var users = new List<MaterialUser>();
            var about = new List<(ConversionItem item, List<MaterialUser> users)>();
            for (int i = 0; i < job.Items.Count; i++)
            {
                var item = job.Items[i];
                if (item.state != ConversionState.Saved || item.source == null || item.result == item.source || job.Output != null && job.Output.IsRemapped(item)) continue;
                copies[item.source] = item.result;
                users.AddRange(job.Entries[i].Found.Users);
                about.Add((item, job.Entries[i].Found.Users));
            }
            if (users.Count == 0) return;
            var shadows = !job.Options.removeFakeShadowSlots ? null : Entries.Where(IsKeptShadow).Select(e => e.Found.Load()).Where(m => m != null).ToList();
            var closed = MaterialAssigner.ReadOnlyPrefabs(users);
            if (closed.Count > 0 && UnityEditor.VersionControl.Provider.isActive)
            {
                CheckOut(closed.Select(p => (p, false)));
                closed = MaterialAssigner.ReadOnlyPrefabs(users);
            }
            var kept = new HashSet<Renderer>();
            MaterialAssigner.Assign(copies, users, shadows, T("ymcUndoAssign"), log, kept);
            foreach (var (item, own) in about)
            {
                foreach (string path in own.Where(u => u.owner != null).Select(u => AssetDatabase.GetAssetPath(u.owner)).Distinct().Where(closed.Contains)) ReplaceOutput.Note(item, "prefabReadOnly", Path.GetFileNameWithoutExtension(path));
                if (own.Any(u => u.owner is Renderer renderer && kept.Contains(renderer))) ReplaceOutput.Note(item, "shadowKept");
            }
        }
    }
}
