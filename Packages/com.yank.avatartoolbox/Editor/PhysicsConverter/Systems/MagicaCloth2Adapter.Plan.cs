using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // A component has fixed roots and moves everything under them, and a bone with several children always turns to the middle of
    // them. So the chains are cut into what a root can do. Most fields are there once for all roots of a component, and its curves
    // run along the longest of them, so roots that would need something else get a component of their own.
    public sealed partial class MagicaCloth2Adapter
    {
        // Return 0.98. With all of it there would be no way left for gravity to act.
        private const float kMostStrength = 50f;
        private const float kLeastReturn = 1e-4f;
        // Differences in shares and values that are worth a word.
        private const float kNoticed = 0.05f, kApart = 0.25f;
        private const float kNoLimit = 180f;

        /// <summary>A root with everything that moves with it.</summary>
        private sealed class Tree
        {
            /// <summary>The chain of the model it is from.</summary>
            public Chain From;
            /// <summary>Copies of its bones, numbered anew: the root first and the only fixed one, and an end without an object only where one will be added.</summary>
            public Chain Chain;
            /// <summary>False for a root that stays as it is while its children move away from their places.</summary>
            public bool Turns = true;
            /// <summary>The length from the root to each bone.</summary>
            public readonly Dictionary<BoneSample, float> Reach = new Dictionary<BoneSample, float>();
            public float Length;
            /// <summary>In the longest branch.</summary>
            public int Segments;
            public IEnumerable<BoneSample> First => Chain.Bones.Where(b => b.Parent == 0);
        }

        /// <summary>What the roots of one component have in common.</summary>
        private sealed class Group
        {
            public List<Tree> Trees;
            public float Length;
            public MagicaMath.Setting Setting;
            public readonly Dictionary<BoneSample, float> Stiffness = new Dictionary<BoneSample, float>();
            /// <summary>Along <see cref="Down"/>, in m/s².</summary>
            public float Gravity;
            public float Falloff;
            public Vector3 Down = Vector3.down;
            /// <summary>The gravity each tree would have alone.</summary>
            public readonly Dictionary<Tree, float> Own = new Dictionary<Tree, float>();
            /// <summary>Branches of one tree that would need different gravity.</summary>
            public bool Differs;

            public bool Restores => Setting.Stiffness > 0f;
            public IEnumerable<Chain> Chains => Trees.Select(t => t.Chain);
            /// <summary>All but the roots, with their place on the curves.</summary>
            public IEnumerable<(BoneSample bone, float t)> Bones => Trees.SelectMany(tree => tree.Chain.Bones.Where(b => !b.Anchored).Select(b => (b, Length > 0f ? tree.Reach[b] / Length : 0f)));
        }

        public void Plan(SourceItem item, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            var trees = new Cutter(set, context).Cut();
            if (trees.Count == 0)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                return;
            }

            var groups = Divide(set, trees, context.Options.FitLongChains);
            bool springs = context.Options.MagicaBoneSpring && trees.TrueForAll(t => t.Segments <= 2) && Has(context.TypeOf(ClothType.FullName), Data + Spring + "useSpring");
            foreach (var group in groups)
                if (!AddCloth(set, group, springs, context)) return;
            if (groups.Count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", groups.Count));
            ReportDifferences(set, groups, springs, context);
        }

        #region Roots

        /// <summary>Cuts the chains of a model into trees.</summary>
        private sealed class Cutter
        {
            private readonly ChainSet _set;
            private readonly PlanContext _context;
            private readonly HashSet<Transform> _roots = new HashSet<Transform>();

            public Cutter(ChainSet set, PlanContext context)
            {
                _set = set;
                _context = context;
            }

            public List<Tree> Cut()
            {
                var starts = new List<(Chain chain, int root)>();
                foreach (var chain in _set.Chains) FindRoots(chain, 0, starts);

                var trees = new List<Tree>();
                foreach (var (chain, root) in starts)
                {
                    var tree = new Tree { From = chain, Chain = new Chain { Root = chain.Bones[root].Bone } };
                    Grow(tree, chain, root, -1, null);
                    tree.Length = tree.Reach.Values.Max();
                    if (tree.Segments > 0) trees.Add(tree);
                }
                return trees;
            }

            private List<int> ChildrenOf(Chain chain, int bone)
            {
                var children = new List<int>();
                for (int i = bone + 1; i < chain.Bones.Count; i++)
                    if (chain.Bones[i].Parent == bone && (chain.Bones[i].Bone || CanEnd(chain.Bones[bone].Bone))) children.Add(i);
                return children;
            }

            // There is no field for a last segment without an object.
            private bool CanEnd(Transform last) => _context.Options.AddEndBones && _context.CanWrite(last);

            /// <summary>Whether anything moves from here on, the bone itself included.</summary>
            private bool Moves(Chain chain, int bone) => !chain.Bones[bone].Anchored || ChildrenOf(chain, bone).Exists(c => Moves(chain, c));

            private void FindRoots(Chain chain, int bone, List<(Chain chain, int root)> starts)
            {
                var children = ChildrenOf(chain, bone).FindAll(c => Moves(chain, c));
                if (children.Count == 0) return;
                // A root that does not turn is of no use: each of its children can be one instead.
                if (children.TrueForAll(c => chain.Bones[c].Anchored)) children.ForEach(c => FindRoots(chain, c, starts));
                else if (_roots.Add(chain.Bones[bone].Bone)) starts.Add((chain, bone));
            }

            /// <param name="parent">Its parent in the tree; −1 for the root.</param>
            /// <param name="nearest">The last bone above it that has parameters.</param>
            private void Grow(Tree tree, Chain chain, int bone, int parent, BoneSample nearest)
            {
                var own = chain.Bones[bone];
                if (!own.Anchored) nearest = own;
                int index = tree.Chain.Bones.Count;
                var copy = Copy(own, parent, parent < 0 ? own : nearest ?? FirstMoving(chain, bone));
                copy.Depth = parent < 0 ? 0 : tree.Chain.Bones[parent].Depth + 1;
                tree.Chain.Bones.Add(copy);
                tree.Reach.Add(copy, parent < 0 ? 0f : tree.Reach[tree.Chain.Bones[parent]] + copy.Length);
                tree.Segments = Mathf.Max(tree.Segments, copy.Depth);
                if (!own.Bone) return;

                // One that is fixed to its parent and has nothing to move under it can be left out, and then it does not count for its turn.
                var children = ChildrenOf(chain, bone).FindAll(c => Moves(chain, c) && !(chain.Bones[c].Bone && _roots.Contains(chain.Bones[c].Bone)));
                if (children.Count > 1 && _set.Fork != ForkMode.Average)
                {
                    if (_set.Fork == ForkMode.Shift && parent < 0) tree.Turns = false;
                    else _context.Report(On(own.Bone, new Issue(IssueLevel.Approximate, "ypcFork", "{1} turns differently in {0}, because it has several children", SystemId.MagicaCloth2, own.Bone) { Feature = Feature.MultiChild }));
                }
                foreach (int child in children) Grow(tree, chain, child, index, nearest);
            }

            private BoneSample FirstMoving(Chain chain, int bone)
            {
                if (!chain.Bones[bone].Anchored) return chain.Bones[bone];
                return FirstMoving(chain, ChildrenOf(chain, bone).Find(c => Moves(chain, c)));
            }

            // The model is planned for other targets as well and must stay as it is.
            private static BoneSample Copy(BoneSample bone, int parent, BoneSample from)
            {
                var copy = new BoneSample
                {
                    Bone = bone.Bone,
                    Parent = parent,
                    Position = bone.Position,
                    LocalOffset = bone.LocalOffset,
                    Length = parent < 0 ? 0f : bone.Length,
                    Anchored = parent < 0,
                    Rotates = true,
                    Return = from.Return,
                    Keep = from.Keep,
                    Follow = from.Follow,
                    Limit = from.Limit,
                    Radius = bone.Radius,
                };
                copy.Gravity.AddRange(from.Gravity);
                return copy;
            }
        }

        #endregion

        #region Groups and forces

        private static List<Group> Divide(ChainSet set, List<Tree> trees, bool fitLongChains)
        {
            // A curve means something else on a shorter chain. Without any, the lengths don't matter.
            bool curves = fitLongChains && set.Accumulates || Varies(trees.SelectMany(t => t.Chain.Bones).Where(b => !b.Anchored).ToList());
            var groups = new List<Group>();
            foreach (var alike in Together(trees, (a, b) => a.Turns == b.Turns && !IsNested(a, b) && (!curves || a.Segments == b.Segments && !Differ(a.Length, b.Length, 0.1f))))
            {
                var group = Solve(set, alike, fitLongChains);
                var parts = Together(alike, (a, b) => !Differ(group.Own[a], group.Own[b], kApart));
                if (parts.Count == 1) groups.Add(group);
                else groups.AddRange(parts.ConvertAll(part => Solve(set, part, fitLongChains)));
            }
            return groups;
        }

        /// <summary>Puts each into the first group with nothing that it can't be with, so that the same trees always end up the same.</summary>
        private static List<List<Tree>> Together(List<Tree> trees, Func<Tree, Tree, bool> canShare)
        {
            var groups = new List<List<Tree>>();
            foreach (var tree in trees)
            {
                var group = groups.Find(g => g.TrueForAll(other => canShare(other, tree)));
                if (group != null) group.Add(tree);
                else groups.Add(new List<Tree> { tree });
            }
            return groups;
        }

        private static bool IsNested(Tree a, Tree b) => a.Chain.Root.IsChildOf(b.Chain.Root) || b.Chain.Root.IsChildOf(a.Chain.Root);

        /// <summary>By more than a share of the larger one.</summary>
        private static bool Differ(float a, float b, float share) => Mathf.Abs(a - b) > share * Mathf.Max(Mathf.Abs(a), Mathf.Abs(b));

        private static bool Varies(List<BoneSample> bones) =>
            bones.Exists(b => Differ(b.Return, bones[0].Return, 1e-3f) || Differ(b.Radius, bones[0].Radius, 1e-3f) || Differ(WidestOf(b.Limit), WidestOf(bones[0].Limit), 1e-3f));

        private static float StrengthOf(float ret) => Mathf.Min(ret / Mathf.Max(1f - ret, 1e-6f), kMostStrength);

        private static Group Solve(ChainSet set, List<Tree> trees, bool fitLongChains)
        {
            var group = new Group { Trees = trees, Length = trees.Max(t => t.Length) };
            var bones = group.Bones.ToList();
            var first = (from tree in trees from bone in tree.First select (bone, hold: HoldOf(set, tree, bone))).ToList();
            var strongest = bones.OrderByDescending(b => b.bone.Return).First().bone;
            if (strongest.Return < kLeastReturn)
            {
                group.Setting = MagicaMath.Loose(first.Average(f => f.bone.Keep));
                foreach (var (bone, _) in bones) group.Stiffness[bone] = 0f;
            }
            else
            {
                // Damping and attenuation are there only once, so the first segments, which carry the others, decide about them.
                if (first.Average(f => f.bone.Return) < kLeastReturn) first = new List<(BoneSample bone, float hold)> { (strongest, 0f) };
                float strength = StrengthOf(first.Average(f => f.bone.Return));
                var response = new Response(strength / (1f + strength), first.Average(f => f.bone.Keep));
                group.Setting = MagicaMath.Solve(response, MagicaMath.LagOf(response, first.Average(f => f.hold)));

                // Where bending adds up in the source, the end has to be looser to swing as far.
                float end = set.Accumulates && fitLongChains ? 1f / trees.Max(t => t.Segments) : 1f;
                foreach (var (bone, t) in bones) group.Stiffness[bone] = Mathf.Min(1f, group.Setting.Stiffness * StrengthOf(bone.Return) / strength * Mathf.Lerp(1f, end, t));
            }
            SolveGravity(set, group, fitLongChains);
            return group;
        }

        /// <summary>How much a bone goes along with what the root is fixed to, by the kind of inertia that is part of how far it stays behind.</summary>
        private static float HoldOf(ChainSet set, Tree tree, BoneSample bone)
        {
            // m_Inert of Dynamic Bone has a field of its own, wherever the component was.
            int hold = set.System == SystemId.DynamicBone ? -1 : ChainFit.HoldOf(set, tree.From);
            return hold >= 0 && hold < bone.Follow.Length ? bone.Follow[hold] : 0f;
        }

        private static void SolveGravity(ChainSet set, Group group, bool fitLongChains)
        {
            var solved = new List<(ForceRun run, float[] stiffness, float gravity, float falloff)>();
            var owners = group.Trees.SelectMany(tree => tree.Chain.Bones.Select(bone => (tree, bone))).ToDictionary(o => o.bone, o => o.tree);
            var lengths = group.Trees.ToDictionary(t => t, t => 0f);
            foreach (var tree in group.Trees) group.Own[tree] = 0f;
            float all = 0f;
            foreach (var run in ChainFit.Runs(SetOf(set, group.Chains)))
            {
                var stiffness = Array.ConvertAll(run.Bones, b => group.Stiffness[b]);
                int known = solved.FindIndex(s => IsAlike(s.run, s.stiffness, run, stiffness));
                var (gravity, falloff) = known >= 0 ? (solved[known].gravity, solved[known].falloff) : MagicaMath.Gravity(run, stiffness, group.Setting, fitLongChains);
                solved.Add((run, stiffness, gravity, falloff));

                var tree = owners[run.Bones[0]];
                float length = run.Length.Sum();
                group.Down = run.Down;
                group.Gravity += gravity * length;
                group.Falloff += falloff * length;
                group.Own[tree] += gravity * length;
                lengths[tree] += length;
                all += length;
            }
            if (all <= 0f) return;

            group.Gravity /= all;
            group.Falloff /= all;
            foreach (var tree in group.Trees)
                if (lengths[tree] > 0f) group.Own[tree] /= lengths[tree];
            group.Differs = Differ(solved.Max(s => s.gravity), solved.Min(s => s.gravity), kApart);
            if (group.Gravity >= 0f) return;
            group.Gravity = -group.Gravity;
            group.Down = -group.Down;
        }

        /// <summary>The same model with other chains.</summary>
        private static ChainSet SetOf(ChainSet set, IEnumerable<Chain> chains)
        {
            var other = new ChainSet { System = set.System, Host = set.Host, Accumulates = set.Accumulates, Step = set.Step };
            other.Inertias.AddRange(set.Inertias);
            other.Chains.AddRange(chains);
            return other;
        }

        /// <summary>Near enough to hang the same: around a skirt only the directions differ a little.</summary>
        private static bool IsAlike(ForceRun a, float[] stiffnessA, ForceRun b, float[] stiffnessB)
        {
            if (a.Length.Length != b.Length.Length) return false;
            for (int i = 0; i < a.Length.Length; i++)
                if (Differ(a.Length[i], b.Length[i], 0.01f) || Differ(stiffnessA[i], stiffnessB[i], 0.01f) || Differ(a.Pull[i], b.Pull[i], 0.01f) || Differ(a.Falloff[i], b.Falloff[i], 0.01f)
                    || Mathf.Abs(Shapes.Angle(a.Rest[i], a.Down) - Shapes.Angle(b.Rest[i], b.Down)) > 5f) return false;
            return true;
        }

        #endregion
    }
}
