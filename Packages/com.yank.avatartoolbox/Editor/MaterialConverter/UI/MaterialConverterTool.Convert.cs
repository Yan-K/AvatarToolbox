using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>The conversion, from the press of the button to the bar below the list.</summary>
    internal sealed partial class MaterialConverterTool
    {
        sealed class Job
        {
            public List<Entry> Waiting;                            // their materials are not loaded yet
            public readonly List<Entry> Entries = new List<Entry>();      // the same order as Items
            public readonly List<ConversionItem> Items = new List<ConversionItem>();
            public readonly List<(Entry entry, SkipReason why)> Left = new List<(Entry, SkipReason)>();   // left alone as the settings say, never handed over
            public int Total;
            public ConversionTarget Target;
            public WriteOptions Options;
            public IBakePlan Plan;
            public ConversionRun Run;                              // once everything is loaded
            public bool Cancelled, ProgressBar, Assign, Backup;
            public DateTime Start;
            public ReplaceScope Scope;                             // null = only copies
            public ReplaceOutput Output;                           // the same
        }

        /// <summary>What the bar below the list says after a conversion.</summary>
        sealed class Outcome
        {
            public string Text;
            public HistoryRecord Record;                           // what Undo restores; null = no Undo
        }

        [NonSerialized] Job _job;
        [NonSerialized] Outcome _done;
        [NonSerialized] bool _results;                             // the rows tell what became of them
        [NonSerialized] string _doneTarget;                        // the name of what they were converted to
        [NonSerialized] VisualElement _doneBar;
        [NonSerialized] Label _doneText, _doneMore;
        [NonSerialized] Button _undo;

        bool IsConverting => _job != null;

        // ── The bar below the list ──

        VisualElement BuildDone()
        {
            _doneText = YanKUI.Text(null, "ymc-done__text");
            _doneMore = YanKUI.Text(T("ymcCheckingAnimations"), "ymc-done__more");
            _undo = YanKUI.Button(null, T("ymcUndo"), () => { if (_done?.Record != null) AskRestore(_done.Record); });
            return _doneBar = YanKUI.Box("ymc-done", _doneText, _doneMore, YanKUI.Space(), _undo, YanKUI.Flat("close", ClearResults, null, 10f));
        }

        void RefreshDone()
        {
            if (_doneBar == null) return;
            YanKUI.Show(_doneBar, _done != null);
            if (_done == null) return;
            _doneText.text = _done.Text;
            YanKUI.Show(_doneMore, _animations != null);
            YanKUI.Show(_undo, _done.Record != null && !_done.Record.restored && !_done.Record.noBackup);
        }

        /// <summary>The rows say again which shader they have. Only ✕, Rescan, another target and the next conversion do this.</summary>
        void ClearResults()
        {
            StopAnimations();
            _done = null;
            _results = false;
            _doneTarget = null;
            if (_all != null)
                foreach (var e in _all)
                {
                    e.State = RowState.None; e.Skip = SkipReason.None; e.Error = null; e.Report = null; e.Open = false;
                    e.Lines = new List<ReportLine>();
                }
            if (IsShown) RefreshRows();
        }

        // ── Starting ──

        /// <summary>The only place where a plan for textures is made. One made of nothing in Assets goes beside the first material.</summary>
        IBakePlan NewPlan(Material first)
        {
            string folder = _settings.TextureFolder.Value;
            return new BakePlan(string.IsNullOrEmpty(folder) ? null : folder, OutputFolder.Beside(AssetDatabase.GetAssetPath(first)));
        }

        /// <summary>The only place where a run is made. One target for all of it; the family and the variant of each material are the run's to choose (item.family, item.variant).</summary>
        ConversionRun StartRun(List<ConversionItem> items, ConversionTarget target, WriteOptions options, IBakePlan plan, IConversionOutput output) =>
            new ConversionRun(items, target, options, plan, output, _settings.MaxSize.Value);

        static ReplaceScope ScopeOf(IEnumerable<Entry> entries, VariantIndex index) =>
            new ReplaceScope(entries.Select(e => (e.Found.Guid, e.Found.FileId, (IEnumerable<MaterialUser>)e.Found.Users)), index);

        /// <summary>Replace never asks: what can't be replaced is copied or left alone, read-only files are unlocked or left alone, as the rows above the button say.</summary>
        internal void Convert(IEnumerable<Entry> entries) => Convert(entries, null);

        /// <param name="skipped">What the user skipped in the wizard: shown as left alone, by the user.</param>
        internal void Convert(IEnumerable<Entry> entries, List<Entry> skipped)
        {
            var waiting = entries.ToList();
            var target = Target;
            if (IsBusy || target == null || PlayModeWarning != null || waiting.Count == 0) return;
            if (!_settings.Replace.Value && _settings.CustomFolder.Value && !FolderIsUsable(_settings.OutputFolder.Value)) return;
            ClearResults();
            Say(null);
            var job = new Job { Target = target, Options = _settings.ToOptions(), Start = DateTime.UtcNow, Assign = _settings.AssignCopies.Value, Backup = _settings.Backup.Value };
            if (skipped != null) foreach (var e in skipped.Except(waiting)) job.Left.Add((e, SkipReason.ByUser));
            if (_settings.Replace.Value)
            {
                void Leave(Func<Entry, bool> which, SkipReason why)
                {
                    foreach (var e in waiting.Where(which).ToList()) { job.Left.Add((e, why)); waiting.Remove(e); }
                }
                if (_settings.CannotReplace.Value == (int)CannotReplaceChoice.Skip) Leave(e => !ReplaceScope.IsOwnFile(e.Found.Guid, e.Found.FileId), SkipReason.InModelOrPackage);
                // Read again: a file can have changed without the window being told.
                var index = new VariantIndex().Complete();
                var scope = ScopeOf(waiting, index);
                var locked = scope.Paths.Where(p => FileLock.IsReadOnly(p.path, p.metaOnly)).ToList();
                if (locked.Count > 0 && _settings.ReadOnlyFiles.Value == (int)ReadOnlyChoice.Skip)
                {
                    // Variants are replaced with their parent, so a locked one keeps its whole tree as it is.
                    var guids = new HashSet<string>(locked.Select(p => AssetDatabase.AssetPathToGUID(p.path)));
                    Leave(e => e.Found.Guid != null && (guids.Contains(e.Found.Guid) || ReplaceScope.IsOwnFile(e.Found.Guid, e.Found.FileId) && index.Tree(e.Found.Guid).Any(guids.Contains)), SkipReason.ReadOnlyFile);
                    scope = ScopeOf(waiting, index);
                }
                else if (locked.Count > 0) Unlock(locked);
                job.Scope = scope;
                waiting = InOrder(waiting, scope);
            }
            job.Waiting = waiting;
            job.Total = waiting.Count + job.Left.Count;
            _job = job;
            ShowProgress();
            RefreshBusy();
        }

        /// <summary>With version control a checkout, which also tells the others.</summary>
        void Unlock(List<(string path, bool metaOnly)> files)
        {
            if (UnityEditor.VersionControl.Provider.isActive) { CheckOut(files); return; }
            try { FileLock.Unlock(files); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogException(e); }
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
        Entry SwapEntry(Entry old, Material now)
        {
            int at = _all?.IndexOf(old) ?? -1;
            var fresh = at < 0 ? null : NewEntry(now, MaterialRef.Of(now).guid);
            if (fresh == null) return old;
            fresh.Found.Users.AddRange(old.Found.Users);
            fresh.Ticked = old.Ticked; fresh.State = old.State; fresh.Report = old.Report; fresh.Lines = old.Lines; fresh.Error = old.Error; fresh.Skip = old.Skip;
            _all[at] = fresh;
            if (_current == old) _current = fresh;
            return fresh;
        }

        // ── Under way ──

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
                // Before the long step with the textures the bar has to be drawn.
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
                var item = new ConversionItem(material);
                item.objectScale = NonToonScale.FromUsers(entry.Found.Users, out item.objectScaleMixed);
                _job.Items.Add(item);
                return true;
            }
            if (_job.Items.Count == 0) return false;
            if (_job.Run == null)
            {
                _job.Plan = NewPlan(_job.Items[0].source);
                string folder = _settings.CustomFolder.Value && !string.IsNullOrEmpty(_settings.OutputFolder.Value) ? _settings.OutputFolder.Value : null;
                var copies = new CopyOutput(folder, Ending);
                if (_job.Scope != null) _job.Output = new ReplaceOutput(_job.Items, _job.Scope, copies, _job.Target.name, _job.Start);
                _job.Run = StartRun(_job.Items, _job.Target, _job.Options, _job.Plan, _job.Output ?? (IConversionOutput)copies);
                double since = EditorApplication.timeSinceStartup, next = 0d;
                _job.Run.OnTextureProgress = run =>
                {
                    // All of this is one step, in which the window can't draw: Unity's own bar says the same.
                    double now = EditorApplication.timeSinceStartup;
                    if (now < since + 0.5 || now < next) return true;
                    next = now + 0.1;
                    _job.ProgressBar = true;
                    var (amount, text) = ProgressNow();
                    // Saving can't be stopped half way.
                    if (run.Stage == ConversionStage.Saving) { EditorUtility.DisplayProgressBar(ToolTitle, text, amount); return true; }
                    return !EditorUtility.DisplayCancelableProgressBar(ToolTitle, text, amount);
                };
            }
            try
            {
                bool more = _job.Run.Step();
                if (_job.Run.Stage == ConversionStage.Saving) _job.Output?.Hold();
                return more;
            }
            finally
            {
                if (_job.ProgressBar) EditorUtility.ClearProgressBar();
                _job.ProgressBar = false;
            }
        }

        /// <summary>One number for all of it: loading the materials is the first tenth, the run the rest. It never goes back.</summary>
        (float amount, string text) ProgressNow()
        {
            var job = _job;
            int all = job.Total - job.Left.Count, loaded = all - job.Waiting.Count;
            float part = all == 0 ? 1f : 0.1f * loaded / all + 0.9f * (job.Run?.Progress ?? 0f);
            int shown = job.Left.Count + Mathf.FloorToInt(part * all);
            return (job.Total == 0 ? 1f : (float)shown / job.Total, T("ymcOf", shown, job.Total));
        }

        void ShowProgress()
        {
            if (_job == null || !IsShown) return;
            var (amount, text) = ProgressNow();
            _progress.Set(amount, text);
            _cancel.SetEnabled(_job.Run?.Stage != ConversionStage.Saving);
        }

        void CancelWork()
        {
            if (_job != null)
            {
                if (_job.Run?.Stage == ConversionStage.Saving) return;
                _job.Cancelled = true;
                _job.Run?.Cancel();
            }
            else if (_finder != null)
            {
                EndScan();
                RefreshAll();
                RefreshBusy();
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

        // ── The end ──

        void EndJob(bool tell)
        {
            var job = _job;
            using var quiet = ImportWatcher.Ignore();
            HistoryRecord record = null;
            Exception wrong = null;
            // What goes wrong in one step must not keep the others from being done, least of all the history.
            void Try(Action step) { try { step(); } catch (Exception e) { Debug.LogException(e); wrong ??= e; } }
            try
            {
                if (job.Output != null)
                {
                    Try(job.Output.Close);
                    if (job.Output.TookBack) Try(() => job.Plan?.Discard(job.Items.Where(i => i.state == ConversionState.Saved).SelectMany(i => i.bakes).Select(b => b.handle).ToList()));
                }
                if (job.Items.Any(i => i.state == ConversionState.Saved))
                {
                    var slots = new List<SlotChange>();
                    Try(() => AssignCopies(job, slots));
                    if (job.Scope != null || job.Assign) Try(() => AfterAssign(job.Items.Select((item, i) => (item, (IEnumerable<MaterialUser>)job.Entries[i].Found.Users)), job.Options, Try));
                    Try(() => record = BackupStore.Complete(job.Output?.Record, job.Start, job.Target.name, job.Items, slots, i => job.Output?.NoteOf(i), _settings.KeepHistory.Value));
                }
                Try(() => KeptShadows(job));
                Try(() => ShowResults(job));
            }
            finally
            {
                Try(() => job.Run?.Dispose());
                Try(() => (job.Plan as IDisposable)?.Dispose());
                Try(() => job.Output?.Dispose());
                // What the wizard was told for this conversion only.
                Try(ShaderMapping.EndOnce);
                _job = null;
                Try(RememberTicks);
            }
            if (job.Items.Count > kLoads) Resources.UnloadUnusedAssets();
            if (!tell) return;

            bool cancelled = job.Cancelled || job.Run != null && job.Run.Cancelled;
            int saved = job.Items.Count(i => i.state == ConversionState.Saved);
            var states = job.Entries.Concat(job.Left.Select(l => l.entry)).Select(e => e.State).ToList();
            int converted = states.Count(s => s == RowState.Done || s == RowState.DoneLook || s == RowState.Removed), skipped = states.Count(s => s == RowState.Skipped), failed = states.Count(s => s == RowState.Failed);
            _doneTarget = job.Target.name;
            _results = true;
            string text = cancelled && saved == 0 ? T("ymcCancelledNothing")
                : string.Join(", ", new[] { T("ymcDoneConverted", converted), skipped > 0 ? T("ymcDoneSkipped", skipped) : null, failed > 0 ? T("ymcDoneFailed", failed) : null }.Where(s => s != null));
            // Replacing without a backup leaves nothing to go back to.
            _done = new Outcome { Text = text, Record = job.Scope != null && !job.Backup ? null : record };
            if (job.Output != null && job.Output.Stuck > 0) Say(Count("ymcNotPutBack", job.Output.Stuck), true, T("ymcHistory"), () => ShowPage(Page.History));
            else if (wrong != null) Say(wrong.Message, true);
            if (!cancelled || saved > 0) StartAnimations(job.Items.Where(i => i.state == ConversionState.Saved).Select(i => (job.Entries[job.Items.IndexOf(i)], i)).ToList(), job.Scope != null);
            _targetKnown = false;
            RefreshAll();
            RefreshBusy();
        }

        /// <summary>What a row says once it is over.</summary>
        static void Take(Entry entry, ConversionItem item)
        {
            entry.Error = item.error;
            entry.Report = item.state == ConversionState.Failed ? null : item.report;
            entry.Skip = item.skip;
            switch (item.state)
            {
                case ConversionState.Saved: entry.State = RowState.Done; break;
                case ConversionState.Failed: entry.State = RowState.Failed; break;
                case ConversionState.Skipped: entry.State = item.skip == SkipReason.RemovedFakeShadow ? RowState.Removed : RowState.Skipped; break;
                default: entry.State = RowState.None; break;
            }
            entry.Lines = LinesOf(entry);
            if (entry.State == RowState.Done && entry.Lines.Count > 0) entry.State = RowState.DoneLook;
            if (entry.State == RowState.Failed) Debug.LogException(item.error ?? new Exception(item.source != null ? item.source.name : "?"), item.source);
        }

        void ShowResults(Job job)
        {
            foreach (var (entry, why) in job.Left) { entry.State = RowState.Skipped; entry.Skip = why; }
            for (int i = 0; i < job.Items.Count; i++)
            {
                var item = job.Items[i]; var entry = job.Entries[i];
                Take(entry, item);
                if (item.state != ConversionState.Saved || job.Output == null) continue;
                // An original is another material now.
                if (job.Output.IsRemapped(item)) job.Entries[i] = SwapEntry(entry, item.result);
                else if (item.result == item.source) Renew(entry);
            }
        }

        /// <summary>Only what is saved has a file to point to, so this comes last, for whatever is there. Replacing always puts the copies it had to make in place of the originals.</summary>
        void AssignCopies(Job job, List<SlotChange> log)
        {
            if (job.Scope == null && !job.Assign) return;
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
            var shadows = job.Options.removeFakeShadowSlots ? job.Items.Where(i => i.skip == SkipReason.RemovedFakeShadow && i.source != null).ToList() : new List<ConversionItem>();
            var closed = MaterialAssigner.ReadOnlyPrefabs(users);
            if (closed.Count > 0 && UnityEditor.VersionControl.Provider.isActive)
            {
                CheckOut(closed.Select(p => (p, false)));
                closed = MaterialAssigner.ReadOnlyPrefabs(users);
            }
            var kept = new HashSet<Renderer>();
            MaterialAssigner.Assign(copies, users, shadows.Select(i => i.source).ToList(), T("ymcUndoAssign"), log, kept);
            foreach (var (item, own) in about)
            {
                foreach (string path in own.Where(u => u.owner != null).Select(u => AssetDatabase.GetAssetPath(u.owner)).Distinct().Where(closed.Contains)) ReplaceOutput.Note(item, "prefabReadOnly", Path.GetFileNameWithoutExtension(path));
                if (own.Any(u => u.owner is Renderer renderer && kept.Contains(renderer))) ReplaceOutput.Note(item, "shadowKept");
            }
        }

        /// <summary>Each family of the saved materials gets the renderers that use them, once (<see cref="ShaderFamily.AfterAssign"/>). Only call it when the materials went onto the objects.</summary>
        /// <param name="attempt">Runs one family's step; what it throws must not keep the others from theirs.</param>
        internal static void AfterAssign(IEnumerable<(ConversionItem item, IEnumerable<MaterialUser> users)> items, WriteOptions options, Action<Action> attempt)
        {
            foreach (var family in items.Where(x => x.item.state == ConversionState.Saved && x.item.family != null).GroupBy(x => x.item.family))
            {
                var renderers = family.SelectMany(x => x.users).Select(u => u.owner as Renderer).Where(r => r != null).Distinct().ToList();
                if (renderers.Count > 0) attempt(() => family.Key.AfterAssign(renderers, options));
            }
        }

        /// <summary>A Fake Shadow is removed only where its slot went. One the mesh draws with stays, and so does every slot of an object that got nothing new.</summary>
        static void KeptShadows(Job job)
        {
            for (int i = 0; i < job.Items.Count; i++)
            {
                var item = job.Items[i];
                if (item.skip != SkipReason.RemovedFakeShadow || item.source == null) continue;
                if (!job.Entries[i].Found.Users.Any(u => u.owner is Renderer renderer && renderer != null && Array.IndexOf(renderer.sharedMaterials, item.source) < 0)) item.skip = SkipReason.KeptFakeShadow;
            }
        }
    }
}
