using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>One run of <see cref="Planner.Build"/>.</summary>
    internal sealed partial class Planning
    {
        private const string BasisAvatar = "Basis.Scripts.BasisSdk.BasisAvatar";

        public readonly ConversionPlan Plan;
        public readonly PlanIds Ids = new PlanIds();
        public readonly ITypeFinder Types;
        public readonly AnimationIndex Animations;
        public ConversionRequest Request => Plan.Request;

        private readonly IReadOnlyList<ISystemAdapter> _adapters;
        private readonly ScanResult _scan;
        private readonly List<SessionDraft> _sessions = new List<SessionDraft>();
        private readonly Dictionary<SystemId, Issue> _cannotWrite = new Dictionary<SystemId, Issue>();
        private List<Helper> _helpers = new List<Helper>();
        private readonly Dictionary<SourceItem, HashSet<Transform>> _simulated = new Dictionary<SourceItem, HashSet<Transform>>();

        public Planning(IReadOnlyList<ISystemAdapter> adapters, ITypeFinder types, ScanResult scan, ConversionRequest request)
        {
            _adapters = adapters;
            Types = types;
            _scan = scan;
            Animations = scan.Animations ?? AnimationIndex.Build(Array.Empty<SourceRoot>());
            Plan = new ConversionPlan { Request = request };
        }

        public ConversionPlan Build()
        {
            Group();
            foreach (var session in _sessions)
            {
                CheckFile(session);
                foreach (var draft in session.Drafts) Check(draft);
                foreach (var draft in session.Converted) CheckExisting(draft);
                session.UpdateItems();
                WarnOfOverlaps(session);

                PlanItems(session);
                FinishTogether(session);
                Describe(session);
                NameCopies(session);
            }
            Collect();
            WarnOfBasis();
            return Plan;
        }

        private ISystemAdapter AdapterOf(SystemId system) => _adapters.FirstOrDefault(a => a.Id == system);

        // ── Sessions and items ──

        private void Group()
        {
            var order = new Dictionary<SourceItem, int>();
            foreach (var item in _scan.Items) order.Add(item, order.Count);
            foreach (var item in Request.Selected)
                if (!order.ContainsKey(item)) throw new ArgumentException("An item is not from this scan.");

            var of = new Dictionary<SourceRoot, SessionDraft>();
            foreach (var root in _scan.Roots)
            {
                bool asset = IsFile(root);
                var session = _sessions.Find(s => s.Plan.IsAsset == asset && (!asset || s.Roots[0].Kind == root.Kind && s.Roots[0].AssetPath == root.AssetPath));
                if (session == null) _sessions.Add(session = new SessionDraft(new PlanSession { IsAsset = asset, Copies = asset || Request.Originals == OriginalMode.ConvertCopy }));
                session.Roots.Add(root);
                of.Add(root, session);
            }
            foreach (var item in _scan.Items.Concat(_scan.Unlisted)) of[item.Root].Items.Add(item);

            foreach (var item in Request.Selected.Distinct().OrderBy(i => order[i]))
            {
                var adapter = AdapterOf(item.System);
                var target = adapter == null ? null : adapter.Category == Category.Physics ? Request.PhysicsTarget : Request.ConstraintTarget;
                if (target != null) of[item.Root].Drafts.Add(new Draft(item, target.Value, of[item.Root], item.Root, item.System));
            }
            _sessions.RemoveAll(s => s.Drafts.Count == 0);
            foreach (var session in _sessions) Sort(session);
        }

        // A prefab that is open for editing can't hold a second root, so its copy is a file as well.
        private bool IsFile(SourceRoot root) => root.Kind == SourceKind.PrefabAsset || root.Kind == SourceKind.PrefabStage && Request.Originals == OriginalMode.ConvertCopy;

        /// <summary>Physics as it is in the hierarchy, then constraints by what they move and in the order they run.</summary>
        private static void Sort(SessionDraft session)
        {
            var place = new Dictionary<Transform, int>();
            foreach (var root in session.Roots)
                foreach (var t in root.Root.GetComponentsInChildren<Transform>(true)) place[t] = place.Count;
            int Place(Draft draft) => !(draft.Source.Model is ConstraintSpec constraint) ? -1 : constraint.Target && place.TryGetValue(constraint.Target, out int at) ? at : int.MaxValue;

            var sorted = session.Drafts.OrderBy(Place).ThenBy(d => (d.Source.Model as ConstraintSpec)?.Order ?? 0).ToList();
            session.Drafts.Clear();
            session.Drafts.AddRange(sorted);
        }

        // ── Reasons not to convert ──

        private void CheckFile(SessionDraft session)
        {
            if (!session.Plan.IsAsset) return;
            var root = session.Roots[0];
            void Block(Issue issue) { foreach (var draft in session.Drafts) draft.Tell(issue); }

            if (!IsPrefabFile(root))
            {
                Block(new Issue(IssueLevel.Error, "ypcModelFile", "This is a model file. Drag a prefab or an object in a scene"));
                return;
            }

            if (FolderOf(session) == null) Block(new Issue(IssueLevel.Error, "ypcNeedFolder", "Choose a folder for the copy"));

            if (HasUnsavedChanges(root)) Block(new Issue(IssueLevel.Error, "ypcUnsaved", "{0} has unsaved changes. Save it first", Path.GetFileName(root.AssetPath)));

            // Unity refuses to save a file that has any, also when they are in a nested prefab.
            var file = AssetDatabase.LoadMainAssetAtPath(root.AssetPath) as GameObject;
            var objects = new List<UnityEngine.Object>();
            int missing = file ? Scanner.MissingScripts(file, objects) : 0;
            if (missing == 0) return;
            var issue = new Issue(IssueLevel.Error, "ypcMissingScripts", "Missing scripts: {0}", missing);
            issue.Objects.AddRange(objects);
            Block(issue);
        }

        // Others have an object in them as well, but it is made by their importer, so it can't be saved with changes.
        private static bool IsPrefabFile(SourceRoot root) => root.AssetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);

        private static string FolderOf(SessionDraft session) => session.Roots.Select(r => r.OutputFolder).FirstOrDefault(f => !string.IsNullOrEmpty(f));

        private string FreePath(string path)
        {
            for (int number = 0; ; number++)
            {
                string candidate = path + (number > 0 ? " " + number : string.Empty) + ".prefab";
                if (!File.Exists(candidate) && !_sessions.Exists(s => s.Plan.OutputPath == candidate)) return candidate;
            }
        }

        // The copy is made from the file, but what is read is what is in memory.
        private static bool HasUnsavedChanges(SourceRoot root)
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.assetPath == root.AssetPath && stage.scene.isDirty) return true;
            return root.Kind == SourceKind.PrefabAsset
                && root.Root.GetComponentsInChildren<Component>(true).Any(c => c && (EditorUtility.IsDirty(c) || c is Transform && EditorUtility.IsDirty(c.gameObject)));
        }

        private void Check(Draft draft)
        {
            var target = draft.Item.Target;
            if (draft.Source.System == target)
            {
                draft.Tell(new Issue(IssueLevel.Error, "ypcSameSystem", "This is already {0}", target));
                return;
            }
            foreach (var issue in draft.Source.Issues) draft.Tell(issue);
            if (!draft.Source.Component) draft.Tell(new Issue(IssueLevel.Error, "ypcUnexpected", "{0}", "The component is gone"));
            else if (draft.Source.Model == null && !draft.Blocked) draft.Tell(new Issue(IssueLevel.Error, "ypcUnexpected", "{0}", "The component could not be read"));
            var reason = WhyNotWrite(target);
            if (reason != null) draft.Tell(reason);
        }

        /// <summary>Also lists once what the target's version lacks and so leaves out.</summary>
        private Issue WhyNotWrite(SystemId target)
        {
            if (_cannotWrite.TryGetValue(target, out var reason)) return reason;
            try
            {
                var adapter = AdapterOf(target);
                var status = adapter?.Check(Types);
                if (status == null || !status.CanWrite)
                    // What is only a warning about a source is the reason why it can't be a target.
                    reason = status?.Reason != null ? new Issue(IssueLevel.Error, status.Reason.Key, status.Reason.Fallback, status.Reason.Args)
                        : new Issue(IssueLevel.Error, "ypcNotInstalled", "{0} is not installed", target);
                else
                    foreach (var skipped in status.Warnings)
                    {
                        var issue = skipped.Copy();
                        issue.Category = adapter.Category;
                        TypeCheck.AddSkipped(Plan.Issues, issue);
                    }
            }
            catch (Exception e) when (!(e is OperationCanceledException)) { reason = Scanner.Unexpected(e); }
            _cannotWrite.Add(target, reason);
            return reason;
        }

        public Type TypeOf(SystemId system, string fullName)
        {
            var spec = AdapterOf(system)?.Types.FirstOrDefault(t => t.FullName == fullName) ?? new TypeSpec(fullName);
            return TypeCheck.ToCreate(Types, spec) ?? throw new InvalidOperationException("There is no " + fullName + " to add");
        }

        private HashSet<Transform> Simulated(SourceItem item)
        {
            if (!_simulated.TryGetValue(item, out var bones))
                _simulated.Add(item, bones = item.Model is ChainSet set ? new HashSet<Transform>(ChainWalk.Simulated(set)) : new HashSet<Transform>());
            return bones;
        }

        private static Issue About(Issue issue, UnityEngine.Object o)
        {
            issue.Objects.Add(o);
            return issue;
        }

        /// <summary>Two of the same system on the same bones or the same object would fight each other.</summary>
        private void CheckExisting(Draft draft)
        {
            var existing = draft.Session.Of(draft.Item.Target);
            if (draft.Source.Model is ChainSet set)
            {
                var own = Simulated(draft.Source);
                var there = existing.Where(e => Simulated(e).Overlaps(own)).OrderBy(e => !e.Model.Enabled).FirstOrDefault();
                if (there != null) draft.Tell(AlreadyThere(ChainWalk.Simulated(set).First(Simulated(there).Contains), draft.Item.Target, there));
            }
            else if (draft.Source.Model is ConstraintSpec constraint)
            {
                var same = existing.Where(e => IsOn(e, constraint.Target, constraint.Kind)).ToList();
                if (same.Count == 0) return;
                if (TakesOnlyOne(draft.Item.Target))
                {
                    draft.Tell(Taken(constraint.Target, constraint.Kind, same[0]));
                    return;
                }
                var sources = SourcesOf(constraint);
                var equal = same.Where(e => SourcesOf((ConstraintSpec)e.Model).SetEquals(sources)).OrderBy(e => !e.Model.Enabled).FirstOrDefault();
                draft.Tell(equal != null ? AlreadyThere(constraint.Target, constraint.Kind, equal)
                    : About(new Issue(IssueLevel.Warning, "ypcSecondOfKind", "{0} already has another {1}. Animations cannot tell them apart", constraint.Target, constraint.Kind), same[0].Component));
            }
        }

        private static bool IsOn(SourceItem item, Transform target, ConstraintKind kind) => item.Model is ConstraintSpec constraint && constraint.Target == target && constraint.Kind == kind;

        private static HashSet<Transform> SourcesOf(ConstraintSpec constraint) => new HashSet<Transform>(constraint.Sources.Select(s => s.Transform).Where(t => t));

        private bool TakesOnlyOne(SystemId system) => AdapterOf(system) is IConstraintAdapter adapter && adapter.MaxPerTarget == 1;

        private static Issue AlreadyThere(Transform on, object what, SourceItem existing) => About(existing.Model.Enabled
            ? new Issue(IssueLevel.Error, "ypcAlreadyThere", "{0} already has {1}", on, what)
            : new Issue(IssueLevel.Error, "ypcAlreadyThereOff", "{0} already has a disabled {1}", on, what), existing.Component);

        private static Issue Taken(Transform target, ConstraintKind kind, SourceItem existing) =>
            About(new Issue(IssueLevel.Error, "ypcTargetTaken", "{0} already has {1}", target, kind), existing.Component);

        private void WarnOfOverlaps(SessionDraft session)
        {
            var on = new Dictionary<Transform, List<Draft>>();
            var pairs = new HashSet<(Draft, Draft)>();
            foreach (var draft in session.Converted)
                foreach (var bone in Simulated(draft.Source))
                {
                    if (!on.TryGetValue(bone, out var others)) on.Add(bone, others = new List<Draft>());
                    foreach (var other in others)
                    {
                        if (!pairs.Add((other, draft))) continue;
                        other.Tell(Overlaps(draft.Source));
                        draft.Tell(Overlaps(other.Source));
                    }
                    others.Add(draft);
                }
        }

        private static Issue Overlaps(SourceItem other) =>
            About(new Issue(IssueLevel.Warning, "ypcSharedChain", "{0} moves some of the same bones", other.Model.Host ? other.Model.Host : other.Component.gameObject), other.Component);

        // ── Planning ──

        private void PlanItem(Draft draft)
        {
            Try(draft, () => AdapterOf(draft.Item.Target).Plan(draft.Source, new PlanContext(this, draft, Phase.Components)));

            // The adapter may have chosen another kind than the source is.
            if (draft.Source.Model is ConstraintSpec model && TakesOnlyOne(draft.Item.Target))
                foreach (var (_, target, kind) in draft.Constraints.Where(c => c.kind != model.Kind).ToArray())
                {
                    var there = draft.Session.Of(draft.Item.Target).FirstOrDefault(e => IsOn(e, target, kind));
                    if (there != null) draft.Tell(Taken(target, kind, there));
                }

            draft.Absorb();
            if (!draft.Blocked) return;
            draft.Drop();
            draft.Session.UpdateItems();
        }

        internal static void Try(Draft draft, Action action)
        {
            try { action(); }
            catch (Exception e) when (!(e is OperationCanceledException)) { draft.Tell(Scanner.Unexpected(e)); }
        }

        public IReadOnlyList<ObjectRef> Colliders(Draft asker, ColliderSpec collider) =>
            Shared(asker, (typeof(ColliderSpec), collider), collider, context => ((IPhysicsAdapter)AdapterOf(asker.Item.Target)).PlanCollider(collider, context) ?? Array.Empty<ObjectRef>());

        public T Shared<T>(Draft asker, object key, ColliderSpec collider, Func<PlanContext, T> create)
        {
            var at = (asker.Item.Target, key);
            if (!asker.Session.Shared.TryGetValue(at, out var known))
            {
                var draft = new Draft(null, asker.Item.Target, asker.Session, asker.Root, collider?.System ?? asker.From);
                known = (create(new PlanContext(this, draft, collider != null ? Phase.Colliders : Phase.Components)), draft);
                if (collider != null)
                {
                    // What reading the collider had to say went to the items that use it.
                    var told = draft.Told.Concat(asker.Source?.Issues ?? Enumerable.Empty<Issue>()).ToList();
                    foreach (var issue in collider.Used.Leftover(draft.Item.Target, draft.Handled, told)) draft.Tell(issue);
                }
                asker.Session.Shared.Add(at, known);
            }
            if (known.draft != asker && !asker.Needs.Contains(known.draft)) asker.Needs.Add(known.draft);
            return (T)known.value;
        }

        /// <summary>One object for all chains that end in the same place on a bone. Like a collider it is there as long as anything needs it.</summary>
        public ObjectRef End(Draft asker, Transform bone, Vector3 localOffset)
        {
            var there = ChainWalk.EndAt(bone, localOffset);
            if (there) return ObjectRef.To(there.gameObject);
            var place = (HelperKind.EndBone, bone, localOffset);
            foreach (var (target, key) in asker.Session.Shared.Keys)
                if (target == asker.Item.Target && key is ValueTuple<HelperKind, Transform, Vector3> known && known.Item2 == bone && ChainWalk.IsSameEnd(bone, known.Item3, localOffset)) place = known;
            return Shared(asker, place, null, context => context.Ops.AddObject(ObjectRef.To(bone), ChainWalk.EndName, localOffset, Quaternion.identity, Vector3.one, HelperKind.EndBone));
        }

        /// <summary>From the local space of an object, new or not, to the world.</summary>
        public Matrix4x4 MatrixOf(ObjectRef reference)
        {
            if (reference.NewId == 0)
            {
                var existing = TransformOf(reference.Existing);
                return existing ? existing.localToWorldMatrix : throw new ArgumentException(reference + " is not in a hierarchy.", nameof(reference));
            }
            switch (Ids.MadeBy(reference.NewId))
            {
                case AddObject added: return MatrixOf(added.Parent) * Matrix4x4.TRS(added.LocalPosition, added.LocalRotation, added.LocalScale);
                case AddComponent added: return MatrixOf(added.GameObject);
                default: throw new ArgumentException(reference + " is not an object in the plan.", nameof(reference));
            }
        }

        private static Transform TransformOf(UnityEngine.Object o) =>
            o is GameObject gameObject && gameObject ? gameObject.transform : o is Component component && component ? component.transform : null;

        /// <summary>The object that was there before and that something is on or under; null for an asset.</summary>
        private Transform AnchorOf(ObjectRef reference)
        {
            while (reference.NewId != 0)
                switch (Ids.MadeBy(reference.NewId))
                {
                    case AddObject added: reference = added.Parent; break;
                    case AddComponent added: reference = added.GameObject; break;
                    default: return null;
                }
            return TransformOf(reference.Existing);
        }

        // ── What takes all items together ──

        /// <summary>
        /// Exclusions and originals. Both depend on which items are converted, so when one turns out to be impossible here, all
        /// of this is done again without it.
        /// </summary>
        private void FinishTogether(SessionDraft session)
        {
            while (true)
            {
                var converted = session.Converted;
                var shared = session.Shared;
                session.Shared = new Dictionary<(SystemId target, object key), (object value, Draft draft)>(shared);
                var undo = Draft.WithNeeds(converted).ConvertAll(d => d.Remember());
                session.Steps.Clear();
                session.Decided.Clear();

                Exclude(session, converted);
                KeepTouchedRoots(session, converted);
                Retire(session, converted);
                foreach (var draft in converted) draft.Absorb();
                var blocked = converted.FindAll(d => d.Blocked);
                if (blocked.Count == 0) return;

                // What only a common component is in the way of can still be converted without it.
                var apart = _merges.FindAll(m => WhyNot(m) != null).ConvertAll(m => (merge: m, reason: WhyNot(m)));
                blocked.RemoveAll(d => apart.Exists(a => a.merge.Drafts.Contains(d)) && !IsBlockedAlone(d));
                var issues = blocked.ConvertAll(d => d.Item.Issues.ToArray());
                foreach (var action in undo) action();
                session.Shared = shared;
                for (int i = 0; i < blocked.Count; i++)
                {
                    blocked[i].Item.Issues.Clear();
                    blocked[i].Item.Issues.AddRange(issues[i]);
                    blocked[i].Drop();
                }
                session.UpdateItems();
                foreach (var (merge, reason) in apart) PlanApart(merge, reason);
                foreach (var merge in _merges.FindAll(m => m.Drafts.Exists(blocked.Contains))) PlanWithout(merge, blocked);
            }
        }

        private sealed class Helper
        {
            public ObjectRef Object;
            public AddObject Added;
            public Draft Owner;
            public Transform Anchor;
        }

        /// <summary>An added object would count as one more branch of every chain it is in, so they all have to leave it out.</summary>
        private void Exclude(SessionDraft session, List<Draft> converted)
        {
            var drafts = Draft.WithNeeds(converted);
            var helpers = (from draft in drafts
                           from added in draft.Item.Operations.OfType<AddObject>()
                           where added.Helper != HelperKind.None
                           select new Helper { Object = ObjectRef.New(added.NewId).AsTransform, Added = added, Owner = draft, Anchor = AnchorOf(added.Parent) }).ToList();

            _helpers = helpers;

            if (helpers.Count > 0)
            {
                var sources = new HashSet<SourceItem>(converted.Select(d => d.Source));
                foreach (var item in session.Items)
                    if (!sources.Contains(item) && item.Model is ChainSet && AdapterOf(item.System) is IPhysicsAdapter adapter) ExcludeFromExisting(session, item, adapter, helpers);
            }

            foreach (var draft in drafts)
                foreach (var chains in draft.Chains.ToArray())
                {
                    // The end of a chain belongs to it, and to every other one that ends there.
                    bool IsEndOf(Draft one, Helper h) => h.Owner == one || one.Needs.Contains(h.Owner);
                    bool IsOwnEnd(Helper h) => h.Added.Helper == HelperKind.EndBone && (IsEndOf(draft, h) || draft.Merged.Any(m => IsEndOf(m, h)) || drafts.Exists(d => d.Merged.Contains(draft) && IsEndOf(d, h)));
                    var inside = Inside(chains.Chains, helpers).FindAll(h => !IsOwnEnd(h));
                    Try(draft, () => ((IPhysicsAdapter)AdapterOf(draft.Item.Target)).PlanExclusions(chains, inside.ConvertAll(h => h.Object), new PlanContext(this, draft, Phase.Components)));
                }
        }

        private void ExcludeFromExisting(SessionDraft session, SourceItem item, IPhysicsAdapter adapter, List<Helper> helpers)
        {
            var set = (ChainSet)item.Model;
            var inside = Inside(set.Chains, helpers);
            if (inside.Count == 0) return;

            var draft = new Draft(null, item.System, session, item.Root, item.System);
            var chains = new PlannedChains { Component = ObjectRef.To(item.Component), Model = set, Chains = set.Chains };
            Try(draft, () => adapter.PlanExclusions(chains, inside.ConvertAll(h => h.Object), new PlanContext(this, draft, Phase.Components)));
            // Some systems list their bones one by one and have nothing to leave out.
            if (draft.Item.Operations.Count == 0 && draft.Item.Issues.Count == 0) return;

            if (draft.Item.Operations.Count > 0)
                foreach (var helper in inside)
                    draft.Tell(About(new Issue(IssueLevel.Note, "ypcExcludedFrom", "Adds {0} to the ignore list of {1}", helper.Added.Name, item.Component), item.Component));
            foreach (var helper in inside)
                if (!helper.Owner.Needs.Contains(draft)) helper.Owner.Needs.Add(draft);
        }

        public IEnumerable<ObjectRef> HelpersOn(Transform bone) => _helpers.Where(h => h.Anchor == bone).Select(h => h.Object);

        private static List<Helper> Inside(IEnumerable<Chain> chains, List<Helper> helpers)
        {
            if (helpers.Count == 0) return helpers;
            var bones = SessionDraft.BonesOf(chains);
            return helpers.FindAll(h => h.Anchor && bones.Contains(h.Anchor));
        }

        // ── Originals ──

        private void Retire(SessionDraft session, List<Draft> converted)
        {
            // An original that is turned off has no use in a copy: the real one is still there.
            var mode = session.Plan.Copies || Request.Originals == OriginalMode.Delete ? OriginalMode.Delete : OriginalMode.KeepDisabled;
            foreach (var draft in converted)
            {
                var (step, users) = session.StepOf(draft.Source.Component, draft.Source.Element);
                users.Add(draft);
                Try(draft, () => AdapterOf(draft.Source.System).Retire(draft.Source, mode, new PlanContext(this, draft, Phase.Retire, step.Operations)));
            }

            foreach (var collider in converted.Select(d => d.Source.Model).OfType<ChainSet>().SelectMany(s => s.Colliders).Where(c => c.Source).ToList())
            {
                // Chains can hit a global collider without listing it, so it is in use as long as there are any.
                bool Uses(SourceItem item) => item.Model is ChainSet set && set.Colliders.Exists(c => c.Source == collider.Source) || collider.Global != null && item.System == collider.System;
                RetireShared(session, collider.Source, null, Uses, ops =>
                {
                    if (mode == OriginalMode.Delete) ops.Remove(ObjectRef.To(collider.Source));
                    else ops.SetEnabled(ObjectRef.To(collider.Source), false);
                });
            }
            session.Steps.RemoveAll(s => s.step.Operations.Count == 0);
        }

        /// <param name="system">Whose items are asked; null = all of them.</param>
        public void RetireShared(SessionDraft session, Component component, SystemId? system, Func<SourceItem, bool> usedBy, Action<OpWriter> write)
        {
            if (!component || !session.Decided.Add(component) || !session.CanWrite(component.transform)) return;
            // There is no copy to take it from.
            if (session.Plan.Copies && !session.IsCopied(component.transform)) return;
            if (IsUsedElsewhere(session, component)) return;
            var users = new List<Draft>();
            foreach (var item in session.Items)
            {
                if (system != null && item.System != system) continue;
                bool uses = true;
                // Better to keep it than to take it away from something that can't be asked.
                try { uses = usedBy(item); }
                catch (Exception e) when (item.Model == null && !(e is OperationCanceledException)) { }
                if (!uses) continue;
                var user = session.Drafts.Find(d => d.Source == item && !d.Blocked);
                if (user == null) return;
                users.Add(user);
            }
            if (users.Count == 0) return;
            var (step, own) = session.StepOf(component, -1);
            own.AddRange(users.Except(own).ToArray());
            write(new OpWriter(step.Operations, Ids, Phase.Retire));
        }

        /// <summary>
        /// Whether something that stays as it is refers to it: a chain outside of what was dropped, or another tool. When only a
        /// copy is changed, what is not part of it goes on using the original.
        /// </summary>
        private bool IsUsedElsewhere(SessionDraft session, Component component) =>
            _scan.ReferencedBy.TryGetValue(component, out var others) && others.Exists(other =>
                other && (!session.Plan.Copies || session.IsCopied(other.transform))
                && !session.Steps.Exists(s => s.step.Component == other && s.step.Element == -1 && s.step.Operations.Count > 0));

        // ── Telling what it comes to ──

        private void Describe(SessionDraft session)
        {
            var converted = session.Converted;
            var drafts = Draft.WithNeeds(converted);

            foreach (var draft in converted)
            {
                ICollection<Feature> handled = draft.Handled;
                IReadOnlyList<Issue> told = draft.Told;
                foreach (var merged in draft.Merged) (handled, told) = (handled.Concat(merged.Handled).ToList(), told.Concat(merged.Told).ToList());
                foreach (var issue in draft.Source.Model.Used.Leftover(draft.Item.Target, handled, told)) draft.Tell(issue);
            }
            foreach (var draft in drafts) DescribeOperations(draft);
            DescribeRetirement(session);
            foreach (var draft in converted)
            {
                draft.Absorb();
                FindAnimations(draft);
            }
        }

        /// <summary>Only those that something is written to are copied.</summary>
        private void KeepTouchedRoots(SessionDraft session, List<Draft> converted)
        {
            var touched = new HashSet<SourceRoot>();
            foreach (var draft in converted.Count > 0 ? Draft.WithNeeds(converted) : session.Drafts)
            {
                if (draft.Source != null) touched.Add(draft.Root);
                foreach (var operation in draft.Item.Operations)
                {
                    var anchor = AnchorOf(TargetOf(operation));
                    var root = anchor ? session.Roots.Find(r => r.Covers(anchor)) : null;
                    if (root != null) touched.Add(root);
                }
            }
            session.Plan.Roots.Clear();
            session.Plan.Roots.AddRange(session.Roots.Where(touched.Contains));
        }

        private static ObjectRef TargetOf(Operation operation)
        {
            switch (operation)
            {
                case AddObject o: return o.Parent;
                case AddComponent o: return o.GameObject;
                case AppendElement o: return o.Component;
                case SetField o: return o.Component;
                case SetEnabled o: return o.Component;
                case CallMethod o: return o.Component;
                default: return ObjectRef.Null;
            }
        }

        private void DescribeOperations(Draft draft)
        {
            void Adds(string key, string name, Transform on)
            {
                // The adapter may have said it already.
                if (draft.Item.Issues.Exists(i => i.Key == key && i.Args.Length > 0 && Equals(i.Args[0], name))) return;
                var issue = new Issue(IssueLevel.Note, key, "Adds {0}", name);
                if (on) issue.Objects.Add(on.gameObject);
                draft.Tell(issue);
            }
            foreach (var operation in draft.Item.Operations)
            {
                if (operation is AddObject added) Adds("ypcAddsObject", added.Name, AnchorOf(added.Parent));
                else if (operation is CreateAsset asset) Adds("ypcAddsAsset", asset.FileName, null);
                else if (operation is SetField set && draft.Session.Plan.Copies && set.Value.Kind == ValueKind.Reference)
                {
                    var to = TransformOf(set.Value.Reference.Existing);
                    if (to && !draft.Session.IsCopied(to))
                        draft.Tell(About(new Issue(IssueLevel.Warning, "ypcOutside", "Points to {0}, which is outside the converted object", to.gameObject), to.gameObject));
                }
            }
        }

        private void DescribeRetirement(SessionDraft session)
        {
            var removed = new HashSet<Component>(session.Steps.SelectMany(s => s.step.Operations).OfType<RemoveComponent>().Select(o => o.Component.Existing as Component));
            foreach (var (step, users) in session.Steps)
            {
                // When only an element goes, the component is still there for everyone else.
                if (step.Element != -1) continue;
                var component = step.Component;

                if (removed.Contains(component) && _scan.ReferencedBy.TryGetValue(component, out var others))
                    foreach (var other in others)
                    {
                        if (!other || removed.Contains(other) || session.Plan.Copies && !session.IsCopied(other.transform)) continue;
                        foreach (var user in users) user.Tell(About(new Issue(IssueLevel.Warning, "ypcReferenced", "{0} uses this component and will lose it", other), other));
                    }

                bool turnedOn = step.Operations.Exists(o => o is SetEnabled set && !set.Enabled && set.Component.Existing == component)
                    && Animations.Has(component.gameObject, component.GetType(), "m_Enabled");
                foreach (var user in users)
                {
                    // What the item adds takes the place of its own component, not of one that it shares with others.
                    var movedTo = user.Source.Component == component ? ObjectRef.Null : ObjectRef.To(component.gameObject);
                    if (turnedOn)
                    {
                        user.Tell(About(new Issue(IssueLevel.Warning, "ypcReEnables", "An animation turns the original component back on"), component));
                        user.Item.Bindings.Add(new BrokenBinding { Object = component.gameObject, Type = component.GetType(), Property = "m_Enabled", Reason = BindingReason.ReEnablesOriginal, MovedTo = movedTo });
                    }
                    user.Item.Bindings.Add(new BrokenBinding { Object = component.gameObject, Type = component.GetType(), Reason = BindingReason.ComponentReplaced, MovedTo = movedTo });
                }
            }
        }

        private void FindAnimations(Draft draft)
        {
            foreach (var binding in draft.Item.Bindings)
            {
                var moved = ObjectOf(binding.MovedTo.IsNull ? draft.Added : binding.MovedTo);
                binding.MovedTo = moved.Existing && moved.Existing == binding.Object ? ObjectRef.Null : moved;
            }
            // Several can be about the same curve. The one that says more counts.
            var seen = new HashSet<(AnimationClip, string, string, Type)>();
            foreach (var binding in draft.Item.Bindings.OrderBy(b => b.Property == null))
                foreach (var hit in Animations.Match(binding, draft.Source))
                {
                    if (!seen.Add((hit.Clip, hit.Path, hit.Property, hit.Type))) continue;
                    if (binding.MovedTo.NewId != 0) hit.MovedTo = (Ids.MadeBy(binding.MovedTo.NewId) as AddObject)?.Name;
                    draft.Item.Animations.Add(hit);
                }
        }

        /// <summary>The object that a component, new or not, is on.</summary>
        private ObjectRef ObjectOf(ObjectRef reference)
        {
            if (reference.NewId != 0 && Ids.MadeBy(reference.NewId) is AddComponent added) reference = added.GameObject;
            if (reference.NewId != 0) return reference.AsGameObject;
            var t = TransformOf(reference.Existing);
            return t ? ObjectRef.To(t.gameObject) : ObjectRef.Null;
        }

        // ── Names of copies ──

        /// <summary>
        /// After everything else, when it is known which items are converted. A copy is named after the physics it gets, or after
        /// the constraints when it gets only those.
        /// </summary>
        private void NameCopies(SessionDraft session)
        {
            if (!session.Plan.Copies) return;
            var converted = session.Converted;
            // Nothing is made then, but the name is still there to be shown.
            if (converted.Count == 0) converted = session.Drafts;
            SystemId NamedAfter(List<Draft> drafts) => drafts.Exists(d => d.Item.Target == Request.PhysicsTarget) ? Request.PhysicsTarget.Value : drafts[0].Item.Target;

            if (session.Plan.IsAsset)
            {
                var root = session.Roots[0];
                string folder = FolderOf(session);
                if (folder != null && IsPrefabFile(root))
                    session.Plan.OutputPath = FreePath(folder.TrimEnd('/') + "/" + Copier.NameOf(Path.GetFileNameWithoutExtension(root.AssetPath), NamedAfter(converted)));
                return;
            }
            foreach (var root in session.Plan.Roots)
            {
                // One that is only written to by others is named after all of them.
                var own = converted.FindAll(d => d.Root == root);
                session.Plan.CopyNames.Add(root, Copier.NameOf(root.Root.name, NamedAfter(own.Count > 0 ? own : converted)));
            }
        }

        /// <summary>Its loader only leaves the components it knows on an avatar, and turns Unity's constraints into its own.</summary>
        private void WarnOfBasis()
        {
            foreach (var type in Types.Find(BasisAvatar))
                foreach (var item in Plan.Items)
                    if (item.Source != null && !item.Blocked && item.Target != SystemId.JigglePhysics && item.Target != SystemId.UnityConstraint && item.Source.Root.Root.GetComponent(type))
                        Issue.Add(Plan.Issues, new Issue(IssueLevel.Warning, "ypcNotOnBasis", "Basis removes {0} from avatars", item.Target));
        }

        /// <summary>Numbers the items so that within every phase what others need comes first.</summary>
        private void Collect()
        {
            foreach (var session in _sessions)
            {
                int index = Plan.Sessions.Count;
                Plan.Sessions.Add(session.Plan);
                var drafts = Draft.WithNeeds(session.Drafts);
                foreach (var draft in drafts)
                {
                    Plan.Items.Add(draft.Item);
                    draft.Item.Id = Plan.Items.Count;
                    draft.Item.Session = index;
                    draft.Item.Needs.AddRange(draft.Needs.Select(n => n.Item.Id));
                }
                foreach (var (step, users) in session.Steps)
                {
                    step.Session = index;
                    step.Items.AddRange(users.Select(u => u.Item.Id));
                    Plan.Retire.Add(step);
                }
            }
        }
    }
}
