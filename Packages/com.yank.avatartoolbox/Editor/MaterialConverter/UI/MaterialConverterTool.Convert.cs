using System;
using System.Collections.Generic;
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
            variant?.displayName == null || family.Variants().FirstOrDefault(v => v.canWrite && v.displayName != null)?.id == variant.id ? family.DisplayName : variant.displayName;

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
            entry.Known = true;
            entry.State = ConversionState.Waiting;
            entry.Error = null;
            entry.Report = null;
            entry.Variant = null;
            entry.Lines = new List<ReportLine>();
            if (!IsSupported(entry) || IsKeptShadow(entry)) return;
            var material = entry.Found.Load();
            if (material == null) return;
            if (!entry.Found.IsLoaded && ++_loads > kLoads) { _loads = 0; Resources.UnloadUnusedAssets(); }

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
            if (!IsSame(entry)) return;
            entry.Report = null;
            entry.Lines.Clear();
        }

        static void Take(Entry entry, ConversionItem item)
        {
            entry.Known = true;
            entry.State = item.state;
            entry.Error = item.error;
            entry.Variant = item.variant;
            entry.Report = item.state == ConversionState.Failed ? null : item.report;
            entry.Lines = ReportLine.Of(entry.Report, entry.Error);
            // The whole material tells more than the guid of its shader.
            if (item.detected != null) entry.Detect(item.detected);
        }

        // ── The conversion ──

        bool CanConvertThis(Entry entry) => !IsBusy && CanEstimate && entry.Outcome != Outcome.Saved && CanTick(entry);

        void ConvertThis(Entry entry)
        {
            if (entry != null && CanConvertThis(entry)) Convert(new[] { entry });
        }

        internal void Convert(IEnumerable<Entry> entries)
        {
            var waiting = entries.ToList();
            if (IsBusy || !CanEstimate || waiting.Count == 0) return;
            Say(null);
            if (_settings.CustomFolder.Value && !OutputFolder.IsValid(_settings.OutputFolder.Value))
            {
                if (_page == Page.Settings) Say(T("ymcBadFolder"), true);
                else Say(T("ymcBadFolder"), true, T("ymcSettings"), () => ShowPage(Page.Settings));
                return;
            }
            _job = new Job { Waiting = waiting, Total = waiting.Count, Target = Target, Options = _settings.ToOptions(Target.Variant.id) };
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
                try { more = StepJob(); }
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
            if (_job.Run == null)
            {
                _job.Plan = NewPlan(_job.Items.FirstOrDefault()?.source);
                var output = new CopyOutput(_settings.CustomFolder.Value ? _settings.OutputFolder.Value : null, _job.Target.Name);
                _job.Run = new ConversionRun(_job.Items, _job.Target.Family, _job.Options, _job.Plan, output, _settings.MaxSize.Value);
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
        void AbortJob()
        {
            if (_job == null) return;
            _job.Run?.Cancel();
            _job.Run?.Step();
            EndJob(false);
        }

        void EndJob(bool tell)
        {
            var job = _job;
            int textures = 0;
            try
            {
                ShowSaved();
                for (int i = 0; i < job.Items.Count; i++)
                {
                    if (job.Items[i].state == ConversionState.Failed) { Take(job.Entries[i], job.Items[i]); job.Entries[i].Outcome = Outcome.Failed; Debug.LogException(job.Items[i].error, job.Items[i].source); }
                    else if (job.Items[i].state == ConversionState.Saved) job.Entries[i].Ticked = false;
                    // Not looked at before, and only now it turns out that nothing can be done with it.
                    else if (job.Items[i].state == ConversionState.Unsupported || job.Items[i].state == ConversionState.Skipped) Take(job.Entries[i], job.Items[i]);
                }
                if (job.Items.Any(i => i.state == ConversionState.Saved)) { textures = job.Plan?.NewCount ?? 0; AssignCopies(job); }
            }
            finally
            {
                job.Run?.Dispose();
                (job.Plan as IDisposable)?.Dispose();
                _job = null;
            }
            if (job.Items.Count > kLoads) Resources.UnloadUnusedAssets();
            if (!tell) return;

            var done = job.Items.Zip(job.Entries, (item, entry) => (item.state, entry)).ToList();
            int saved = done.Count(d => d.state == ConversionState.Saved), failed = done.Count(d => d.state == ConversionState.Failed), look = done.Count(d => d.state == ConversionState.Saved && NeedsLook(d.entry));
            bool cancelled = job.Cancelled || job.Run != null && job.Run.Cancelled;
            if (cancelled && saved == 0) Say(T("ymcCancelledNothing"));
            else if (saved + failed == 0) Say(null);
            else Say(string.Join(" · ", new[]
            {
                saved > 0 ? T("ymcDoneConverted", saved) : null, textures > 0 ? Count("ymcDoneTextures", textures) : null, look > 0 ? Count("ymcDoneLook", look) : null,
                failed > 0 ? T("ymcDoneFailed", failed) : null, cancelled ? T("ymcDoneCancelled") : null
            }.Where(s => s != null)), failed > 0);
            _targets = null;
            RefreshAll();
        }

        /// <summary>Only what is saved has a file to point to, so this comes last, for whatever is there.</summary>
        void AssignCopies(Job job)
        {
            if (!_settings.AssignCopies.Value) return;
            var copies = new Dictionary<Material, Material>();
            var users = new List<MaterialUser>();
            for (int i = 0; i < job.Items.Count; i++)
            {
                if (job.Items[i].state != ConversionState.Saved) continue;
                copies[job.Items[i].source] = job.Items[i].result;
                users.AddRange(job.Entries[i].Found.Users);
            }
            if (users.Count == 0) return;
            var shadows = !job.Options.removeFakeShadowSlots ? null : Entries.Where(IsKeptShadow).Select(e => e.Found.Load()).Where(m => m != null).ToList();
            MaterialAssigner.Assign(copies, users, shadows, T("ymcUndoAssign"));
        }
    }
}
