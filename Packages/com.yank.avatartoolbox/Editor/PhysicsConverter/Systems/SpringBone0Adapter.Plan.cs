using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Writing. All that can be chosen is where a root is, so a chain is first cut down to the roots that turn. Each then gets the
    // average of its segments, and those that come out the same share a component.
    public sealed partial class SpringBone0Adapter
    {
        private const string kHolder = "secondary";
        private const int kMostListed = 20;

        /// <summary>A root to write, with all that is under it.</summary>
        private sealed class Tree
        {
            public Chain Chain;
            /// <summary>The first is the root.</summary>
            public readonly List<BoneSample> Bones = new List<BoneSample>();
            public Transform Root => Bones[0].Bone;

            /// <summary>The ends that need an object.</summary>
            public readonly HashSet<BoneSample> Added = new HashSet<BoneSample>();

            public SpringForce Force;
            public float Radius;
            public Transform Center;

            public BoneSample HeadOf(BoneSample bone) => Chain.Bones[bone.Parent];
            /// <summary>The bone's parts of the chain, whether or not they are simulated.</summary>
            public IEnumerable<BoneSample> Below(BoneSample bone) => Bones.Where(b => b != Bones[0] && HeadOf(b) == bone);
            public bool Moves => Bones.Skip(1).Any(b => !b.Anchored);
        }

        /// <summary>What one source needs one component for.</summary>
        private sealed class Part
        {
            public SourceItem Item;
            public PlanContext Context;
            public ChainSet Set;
            /// <summary>All with the values of the first.</summary>
            public List<Tree> Trees;
            public ObjectRef Place;
            public bool Enabled;
        }

        public void Plan(SourceItem item, PlanContext context)
        {
            var parts = PartsOf(item, context);
            if (parts.Count == 0) return;
            var colliders = GroupsFor(parts[0].Set, context);
            foreach (var part in parts) AddComponent(part, colliders);
            if (parts.Count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", parts.Count));
            ReportRest(parts[0].Set, context);
        }

        /// <summary>One for each component that the model needs on its own; empty when it can't be converted, and then the reason has been reported.</summary>
        private List<Part> PartsOf(SourceItem item, PlanContext context)
        {
            var parts = new List<Part>();
            var set = (ChainSet)item.Model;
            var trees = TreesOf(set, context);
            if (trees.Count == 0)
            {
                context.Report(SpringBones.NothingMoves(Id));
                return parts;
            }
            foreach (var tree in trees) CheckOthers(tree, item, context);
            if (!FindPlace(set, context, out var place, out var above)) return parts;
            foreach (var tree in trees) FindEnds(tree, context);

            var fit = new SpringBoneFit(set, trees.ConvertAll(t => (t.Chain, t.Root)), Id, DisplayName, context);
            foreach (var tree in trees) Merge(tree, set, fit, context);
            fit.Report();

            bool enabled = set.Enabled && above.TrueForAll(o => o.activeSelf);
            foreach (var tree in trees)
            {
                var same = parts.Find(p => AreSame(p.Trees[0], tree));
                if (same != null) same.Trees.Add(tree);
                else parts.Add(new Part { Item = item, Context = context, Set = set, Trees = new List<Tree> { tree }, Place = place, Enabled = enabled });
            }
            return parts;
        }

        private void ReportRest(ChainSet set, PlanContext context)
        {
            SpringBones.ReportAnimatedRest(set, Id, context);
            SpringBones.WarnOfVrchat(Id, context);
            context.Handled(Feature.EndBone, Feature.Exclusions, Feature.IgnoreOthers, Feature.MultiChild, Feature.Radius);
        }

        #region Roots

        private List<Tree> TreesOf(ChainSet set, PlanContext context)
        {
            var trees = new List<Tree>();
            foreach (var chain in set.Chains)
            {
                var of = new Dictionary<BoneSample, Tree>();
                foreach (var bone in chain.Bones)
                {
                    // What is above the first bone that turns stays as it is, and what is beside it is not under any root.
                    if (bone.Parent < 0 || !of.TryGetValue(chain.Bones[bone.Parent], out var tree))
                    {
                        if (!bone.Rotates) continue;
                        trees.Add(tree = new Tree { Chain = chain });
                    }
                    tree.Bones.Add(bone);
                    of.Add(bone, tree);
                }
                if (set.Fork == ForkMode.Shift)
                    foreach (var bone in chain.Bones)
                        if (!of.ContainsKey(bone) && chain.Bones.Count(b => b.Parent >= 0 && chain.Bones[b.Parent] == bone) > 1) context.Report(SpringBones.Fork(Id, bone.Bone));
            }
            // One without a parent and without anything below it is not possible, see ReadChains.
            trees.RemoveAll(t => !t.Moves || t.Bones.TrueForAll(b => b == t.Bones[0] || !b.Bone) && !t.Root.parent && !context.Options.AddEndBones);
            foreach (var tree in trees) ReportForks(tree, set, context);
            return trees;
        }

        private void ReportForks(Tree tree, ChainSet set, PlanContext context)
        {
            foreach (var bone in tree.Bones)
            {
                var below = tree.Below(bone).ToList();
                if (below.Count == 0 || !bone.Bone || bone.Bone.childCount == 0) continue;
                // It turns to the first object under it, whatever that is.
                bool same = (below.Count == 1 || set.Fork == ForkMode.First) && below.Find(b => !b.Anchored)?.Bone == bone.Bone.GetChild(0);
                if (!same) context.Report(SpringBones.Fork(Id, bone.Bone));
            }
        }

        /// <summary>Finds what will move although it should not, or is moved by another component.</summary>
        private void CheckOthers(Tree tree, SourceItem item, PlanContext context)
        {
            // An end from an earlier conversion moves as it should, also where the source leaves it out.
            var own = new HashSet<Transform>(tree.Bones.Select(b => b.Bone ? b.Bone : ChainWalk.EndAt(tree.HeadOf(b).Bone, b.LocalOffset)).Where(t => t));
            var extra = new List<Transform>();
            Collect(tree.Root);
            if (extra.Count == 0) return;

            var lost = new Issue(IssueLevel.Lost, "ypcExclusionMoves", "{0} cannot ignore bones. These will move too", Id) { Feature = Feature.Exclusions };
            lost.Objects.AddRange(extra.Take(kMostListed).Select(t => t.gameObject));
            context.Report(lost);

            foreach (var other in context.Items.Concat(context.Existing))
            {
                if (!(other.Model is ChainSet set)) continue;
                var moved = set.Chains.Where(c => c != tree.Chain).SelectMany(c => c.Bones).Where(b => b.Bone && (b.Rotates || !b.Anchored)).FirstOrDefault(b => extra.Exists(t => b.Bone.IsChildOf(t)));
                if (moved == null) continue;
                var host = other == item || !set.Host ? moved.Bone.gameObject : set.Host;
                context.Report(SpringBones.About(new Issue(IssueLevel.Error, "ypcSharedChain", "{0} moves some of the same bones", host), moved.Bone.gameObject));
            }

            // Only the tops: that the rest goes along is clear. An object added for a collider went along before as well.
            void Collect(Transform bone)
            {
                foreach (Transform child in bone)
                    if (own.Contains(child)) Collect(child);
                    else if (ChainWalk.HelperOf(child) != HelperKind.Collider) extra.Add(child);
            }
        }

        #endregion

        #region Ends

        /// <summary>Which ends need an object. It is added together with the component, whose end it is.</summary>
        private void FindEnds(Tree tree, PlanContext context)
        {
            foreach (var bone in tree.Bones)
            {
                if (!bone.Bone)
                {
                    var head = tree.HeadOf(bone).Bone;
                    if (IsTail(head, bone.LocalOffset) || head.childCount > 0) continue;
                    if (!context.Options.AddEndBones)
                        context.Report(SpringBones.About(new Issue(IssueLevel.Approximate, "ypcEndLength", "The last bone of a chain is always 7 cm long in {0}", Id) { Feature = Feature.EndBone }, head.gameObject));
                    else if (!context.CanWrite(head)) context.Report(SpringBones.Outside(head));
                    else tree.Added.Add(bone);
                }
                // Nobody sees it turn when there is nothing on it.
                else if (!bone.Rotates && !tree.Below(bone).Any() && !SpringBones.IsAddedEnd(bone.Bone))
                    context.Report(SpringBones.About(new Issue(IssueLevel.Approximate, "ypcLastBoneTurns", "The last bone also turns in {0}", Id), bone.Bone.gameObject));
            }
        }

        /// <summary>Whether a bone goes on there anyway, or nearly.</summary>
        private static bool IsTail(Transform bone, Vector3 localOffset)
        {
            if (bone.childCount > 0 || !(TailOf(bone) is Vector3 offset)) return false;
            Vector3 tail = SpringBones.AxisOf(bone, offset), end = SpringBones.AxisOf(bone, localOffset);
            return Mathf.Abs(end.magnitude - tail.magnitude) <= 0.1f * tail.magnitude && Vector3.Angle(end, tail) <= 10f;
        }

        /// <summary>The length that will be simulated.</summary>
        private static float LengthOf(Tree tree, BoneSample bone)
        {
            var head = tree.HeadOf(bone);
            if (!bone.Bone && !tree.Added.Contains(bone) && head.Bone.childCount == 0 && TailOf(head.Bone) is Vector3 tail) return SpringBones.AxisOf(head.Bone, tail).magnitude;
            return SpringBones.LengthOf(head, bone);
        }

        #endregion

        #region One value for all

        /// <summary>What a bone does moves all that comes after it, so it counts with the whole length from there on.</summary>
        private void Merge(Tree tree, ChainSet set, SpringBoneFit fit, PlanContext context)
        {
            tree.Center = fit.CenterOf(tree.Chain, tree.Root);

            var reach = new Dictionary<BoneSample, float>();
            for (int i = tree.Bones.Count - 1; i > 0; i--)
                reach[tree.Bones[i]] = LengthOf(tree, tree.Bones[i]) + tree.Below(tree.Bones[i]).Sum(b => reach[b]);
            var segments = tree.Bones.Skip(1).Where(b => !b.Anchored).ToList();
            // One without a length has no part in it, unless there is nothing else.
            if (segments.Exists(b => LengthOf(tree, b) > 1e-5f)) segments.RemoveAll(b => LengthOf(tree, b) <= 1e-5f);

            float whole = segments.Sum(b => reach[b]);
            var weights = segments.ConvertAll(b => whole > 0f ? reach[b] / whole : 1f / segments.Count);
            var forces = segments.ConvertAll(b => fit.ForceOf(b, LengthOf(tree, b)));
            var radii = segments.ConvertAll(b => b.Radius / Mathf.Max(Shapes.MaxScale(tree.HeadOf(b).Bone), 1e-6f));
            float Average(Func<int, float> of) => Enumerable.Range(0, segments.Count).Sum(i => weights[i] * of(i));

            tree.Radius = AreEqual(radii) ? radii[0] : Average(i => radii[i]);
            ReportSpread(radii, 1e-4f, Feature.Radius, context);
            if (forces.TrueForAll(f => f.Equals(forces[0])))
            {
                tree.Force = forces[0];
                return;
            }

            var gravities = forces.ConvertAll(f => f.Gravity.magnitude);
            // Strengths are shares of each other, so their logarithms are what can be averaged. One that is 0 has none.
            bool any = forces.TrueForAll(f => f.Stiffness >= 1e-4f);
            float stiffness = any ? Mathf.Exp(Average(i => Mathf.Log(forces[i].Stiffness))) : Average(i => forces[i].Stiffness);
            var pulls = any ? gravities.Select((g, i) => g / forces[i].Stiffness).ToList() : gravities;
            float pull = Average(i => pulls[i]);
            var down = Vector3.zero;
            for (int i = 0; i < segments.Count; i++) down += weights[i] * forces[i].Gravity;
            tree.Force = new SpringForce
            {
                Stiffness = stiffness,
                Power = any ? stiffness * pull : pull,
                Direction = down.magnitude > 1e-9f ? down / down.magnitude : Vector3.down,
                Drag = Average(i => forces[i].Drag),
            };
            ReportSpread(forces.ConvertAll(f => f.Stiffness), 1e-4f, Feature.Return, context);
            // Less than a third of a degree.
            ReportSpread(pulls, 0.005f, Feature.Gravity, context);
            ReportSpread(forces.ConvertAll(f => f.Drag), 0.005f, Feature.Keep, context);
        }

        private static bool AreEqual(List<float> values) => values.TrueForAll(v => v == values[0]);

        /// <param name="unseen">A difference that nobody would notice.</param>
        private void ReportSpread(List<float> values, float unseen, Feature feature, PlanContext context)
        {
            float most = values.Max(), spread = most - values.Min();
            if (spread > 0.05f * most && spread > unseen)
                context.Report(new Issue(IssueLevel.Approximate, "ypcOneValue", "{0} has only one value of {1} for the whole chain", Id, feature) { Feature = feature });
        }

        private static bool AreSame(Tree a, Tree b) =>
            IsNear(a.Force.Stiffness, b.Force.Stiffness) && IsNear(a.Force.Gravity.magnitude, b.Force.Gravity.magnitude) && IsNear(a.Force.Drag, b.Force.Drag) && IsNear(a.Radius, b.Radius)
            && (a.Force.Gravity == Vector3.zero || Vector3.Angle(a.Force.Gravity, b.Force.Gravity) <= 1f)
            && a.Center == b.Center && (a.Radius > 0f) == (b.Radius > 0f);

        private static bool IsNear(float a, float b) => Mathf.Abs(a - b) <= 0.02f * Mathf.Max(Mathf.Abs(a), Mathf.Abs(b)) + 1e-6f;

        #endregion

        #region The component

        /// <summary>UniVRM itself puts them all on one object under the avatar.</summary>
        /// <param name="above">The objects that turned the original off but not what is there.</param>
        private bool FindPlace(ChainSet set, PlanContext context, out ObjectRef place, out List<GameObject> above)
        {
            var root = context.Root.Root.transform;
            var holder = root.Find(kHolder);
            // A new object under a root would be one more bone of it.
            var existing = context.IsSimulated(root) ? set.Host.transform : holder && holder.gameObject.activeSelf ? holder : null;
            above = SpringBones.ObjectsAbove(set.Host, existing ? existing : root);
            place = default;
            if (!context.CanWrite(existing ? existing : root))
            {
                context.Report(SpringBones.Outside(existing ? existing : root));
                return false;
            }
            place = existing ? ObjectRef.To(existing.gameObject)
                : context.Shared((Id, kHolder, root), shared => shared.Ops.AddObject(ObjectRef.To(root), kHolder, Vector3.zero, Quaternion.identity, Vector3.one, HelperKind.Holder));
            if (existing == set.Host.transform) return true;

            if (context.Animations.TurnsOnOrOff(above))
            {
                var moved = new Issue(IssueLevel.Note, "ypcMovedTo", "Added to {0}. Turning {1} off no longer stops it", existing ? (object)existing.gameObject : kHolder, set.Host);
                context.Report(existing ? SpringBones.About(moved, existing.gameObject) : moved);
            }
            SpringBones.ReportHostSwitches(above, place, context);
            return true;
        }

        private void AddComponent(Part part, List<FieldValue> colliders) => AddComponent(part.Trees, part, colliders, part.Context);

        /// <param name="like">Whose values it gets.</param>
        private ObjectRef AddComponent(List<Tree> trees, Part like, List<FieldValue> colliders, PlanContext context)
        {
            var ops = context.Ops;
            var first = like.Trees[0];
            foreach (var tree in trees)
                foreach (var end in tree.Bones.Where(tree.Added.Contains))
                    context.End(tree.HeadOf(end).Bone, end.LocalOffset);
            var component = ops.AddComponent(like.Place, context.TypeOf(_spring.FullName));
            ops.SetEnabled(component, like.Enabled);
            ops.Set(component, kComment, FieldValue.Of(first.Root.name));
            first.Force.Write(component, ops);
            ops.Set(component, kCenter, FieldValue.Of(ObjectRef.To(first.Center)));
            ops.SetArray(component, kRoots, trees.ConvertAll(t => FieldValue.Of(ObjectRef.To(t.Root))));
            ops.Set(component, kHitRadius, FieldValue.Of(first.Radius));
            // Exporting a .vrm file fails without a list, also when there is nothing to put in it.
            ops.SetArray(component, kGroups, SpringBones.IsVrm(like.Set.System) || first.Radius > 0f ? colliders : new List<FieldValue>());
            ops.Set(component, kUpdate, FieldValue.OfEnum(kLateUpdate));
            context.Chains(component, trees.Select(t => t.Chain).Distinct().ToList());
            return component;
        }

        /// <summary>It moves all that is under its roots, and there is no list to leave anything out.</summary>
        public void PlanExclusions(PlannedChains chains, IReadOnlyList<ObjectRef> helpers, PlanContext context)
        {
            if (helpers.Count == 0) return;
            var issue = new Issue(IssueLevel.Warning, "ypcHelperMoves", "{0} cannot ignore the new object, so it may turn the last bone", Id);
            if (chains.Component.Existing) issue.Objects.Add(chains.Component.Existing);
            context.Report(issue);
        }

        #endregion
    }
}
