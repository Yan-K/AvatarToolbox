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
        // Gravity is found again after each loosening, and only looked for up to a limit, so one loosening can fall short.
        private const int kMostLoosening = 4;
        // Up to this many times the most gravity, a searched chain only hangs a little higher than the source, and how it swings
        // counts for more: taking the start there made some hair go deeper into the body.
        private const float kFarTooHeavy = 2f;

        /// <summary>A root with everything that moves with it.</summary>
        private sealed class Tree
        {
            /// <summary>The chain of the model it is from.</summary>
            public Chain From;
            /// <summary>Copies of its bones, numbered anew: the root first and the only fixed one, and an end without an object only where there will be one.</summary>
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
            public readonly Dictionary<BoneSample, float> Damping = new Dictionary<BoneSample, float>();
            /// <summary>
            /// The share of the root's movement and turning that the whole chain is given, found together with the rest, which the
            /// inertia fields have to make; NaN = they take the source's inertias as they are.
            /// </summary>
            public float Inertia = float.NaN;
            /// <summary>All of the movement of the component's object is given to the chain by a limit of no speed, and only the turning by <see cref="Inertia"/>.</summary>
            public bool Carried;
            /// <summary>Stiffness and damping were fitted for the whole chain.</summary>
            public bool Fitted;
            /// <summary>The fit is what the search found, not the start.</summary>
            public bool Searched;
            /// <summary>The round limits as a share of the widest angle of the source's, found with the rest.</summary>
            public float LimitScale = 1f;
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
            var groups = GroupsOf(set, context, out bool springs);
            foreach (var group in groups)
                if (!AddCloth(set, group, springs, context)) return;
            if (groups.Count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", groups.Count));
            if (groups.Count > 0) ReportDifferences(set, groups, springs, context);
        }

        /// <summary>One for each component that the model needs on its own; empty when nothing would move, which has been reported.</summary>
        private List<Group> GroupsOf(ChainSet set, PlanContext context, out bool springs)
        {
            springs = false;
            var trees = new Cutter(set, context).Cut();
            if (trees.Count == 0)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                return new List<Group>();
            }
            springs = context.Options.MagicaBoneSpring && trees.TrueForAll(t => t.Segments <= 2) && Has(context.TypeOf(ClothType.FullName), Data + Spring + "useSpring");
            return Divide(set, trees, context.Options.FitLongChains, SearchOf(context.Options), context.Options.Preview);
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
                if (!own.Bone)
                {
                    // Then it is a bone like the others, also where the source leaves it out.
                    copy.Bone = ChainWalk.EndAt(chain.Bones[own.Parent].Bone, own.LocalOffset);
                    return;
                }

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

        /// <summary>Whether the curves of a chain whose bending adds up are searched for, which takes longer.</summary>
        private static bool SearchOf(ConvertOptions options) => options.ExactFit;

        /// <param name="quick">For a preview: the formula instead of fitting and simulating, which only changes numbers.</param>
        private static List<Group> Divide(ChainSet set, List<Tree> trees, bool fitLongChains, bool search, bool quick)
        {
            // A curve means something else on a shorter chain. Without any, the lengths don't matter.
            bool curves = fitLongChains && set.Accumulates || Varies(trees.SelectMany(t => t.Chain.Bones).Where(b => !b.Anchored).ToList());
            var groups = new List<Group>();
            foreach (var alike in Together(trees, (a, b) => a.Turns == b.Turns && !IsNested(a, b) && (!curves || a.Segments == b.Segments && !Differ(a.Length, b.Length, 0.1f))))
            {
                var group = Solve(set, alike, fitLongChains, search, quick);
                var parts = Together(alike, (a, b) => !Differ(group.Own[a], group.Own[b], kApart));
                if (parts.Count == 1) groups.Add(group);
                else groups.AddRange(parts.ConvertAll(part => Solve(set, part, fitLongChains, search, quick)));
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

        private static Group Solve(ChainSet set, List<Tree> trees, bool fitLongChains, bool search, bool quick)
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
            else if (set.Accumulates && fitLongChains && LongestRun(set, group) is ForceRun run)
            {
                // Gravity pulls back as well, and how strong it has to be depends on the rest: first the start without it, then the
                // whole fit with the gravity that came out.
                if (quick) Take(group, run, MagicaFit.Formula(SegmentsOf(run)));
                else
                {
                    Fit(group, run, null, false);
                    SolveGravity(set, group, fitLongChains);
                    var hung = search ? Copy(group) : null;
                    Fit(group, run, group, search);
                    if (hung != null && group.Searched) group = Steadier(set, group, hung, run, fitLongChains);
                }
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
            if (!group.Fitted)
                foreach (var (bone, _) in bones) group.Damping[bone] = group.Setting.Damping;
            // Gravity that is simulated along the whole chain takes long as well.
            bool whole = fitLongChains && !quick;
            SolveGravity(set, group, whole);
            if (group.Fitted && !group.Searched) Loosen(set, group, whole);
            if (!quick && !group.Fitted && set.Accumulates && strongest.Return >= kLeastReturn && FollowsMovementOnly(set, group) && LongestRun(set, group) is ForceRun only)
            {
                group.Inertia = MagicaFit.InertiaFor(SegmentsOf(only), Pulls(only, group), Array.ConvertAll(only.Bones, b => group.Stiffness[b]), Array.ConvertAll(only.Bones, b => group.Damping[b]),
                    group.Setting.Attenuation, true, out bool carried);
                group.Carried = carried;
            }
            return group;
        }

        #endregion

        #region Fitting the whole chain

        /// <summary>
        /// The stiffness and damping of every bone, the attenuation and the inertia, fitted on the longest way from a root to an end:
        /// the curves run along the longest one, and the others of a component are of about the same length.
        /// </summary>
        /// <param name="hung">The group with the gravity it came to, null = none yet.</param>
        private static void Fit(Group group, ForceRun run, Group hung, bool search) =>
            Take(group, run, MagicaFit.Fit(SegmentsOf(run), hung != null ? Pulls(run, hung) : null, search, group.Trees[0].Chain.Root ? group.Trees[0].Chain.Root.name : null,
                RoomsOf(run, group), (run.Step & SourceStep.RawMotion) != 0, hung != null ? HangingOf(run, hung) : null));

        /// <summary>Gives the group what was fitted on the run.</summary>
        private static void Take(Group group, ForceRun run, MagicaFit.Result fit)
        {
            var along = Along(run, group.Length);
            foreach (var (bone, t) in group.Bones)
            {
                group.Stiffness[bone] = At(along, fit.Stiffness, t);
                group.Damping[bone] = At(along, fit.Damping, t);
            }
            group.Setting = new MagicaMath.Setting(fit.Stiffness[0], fit.Damping[0], fit.Attenuation, true);
            group.Inertia = fit.Inertia;
            group.Carried = fit.Carried;
            group.LimitScale = fit.LimitScale;
            group.Fitted = true;
            group.Searched = fit.Searched && !fit.FromStart;
        }

        /// <summary>What the source's limits leave every segment of the run, see <see cref="MagicaFit.Room"/>.</summary>
        private static MagicaFit.Room[] RoomsOf(ForceRun run, Group group)
        {
            var rooms = new MagicaFit.Room[run.Length.Length];
            for (int i = 0; i < rooms.Length; i++)
            {
                var tip = run.Bones?[i];
                var chain = tip?.Limit != null && WidestOf(tip.Limit) < kNoLimit ? group.Chains.FirstOrDefault(c => c.Bones.Contains(tip)) : null;
                rooms[i] = chain != null ? RoomOf(tip.Limit, DirectionOf(chain, tip)) : MagicaFit.Room.Free;
            }
            return rooms;
        }

        /// <param name="direction">The segment at rest, in the space of its parent bone.</param>
        private static MagicaFit.Room RoomOf(AngleLimit limit, Vector3 direction)
        {
            const float kOpen = 90f;
            var v = (Quaternion.Inverse(limit.Frame) * direction).normalized;
            float most = Mathf.Clamp(limit.MaxDegrees, 0f, kNoLimit), alongLow, alongHigh, acrossLow, acrossHigh;
            if (limit.Shape == LimitShape.Cone)
            {
                // It rests where it is, or on the edge nearest to that, and can go towards the middle and to the sides.
                float off = Mathf.Min(Vector3.Angle(v, Vector3.up), most);
                (alongLow, alongHigh, acrossLow, acrossHigh) = (off - most, off + most, -most, most);
            }
            else
            {
                float rest = Mathf.Clamp(Mathf.Atan2(v.z, v.y) * Mathf.Rad2Deg, -most, most);
                (alongLow, alongHigh, acrossLow, acrossHigh) = (-most - rest, most - rest, 0f, 0f);
                if (limit.Shape == LimitShape.Polar)
                {
                    float yawMost = Mathf.Clamp(limit.MaxYawDegrees, 0f, kNoLimit), yaw = Mathf.Clamp(Mathf.Asin(Mathf.Clamp(v.x, -1f, 1f)) * Mathf.Rad2Deg, -yawMost, yawMost);
                    (acrossLow, acrossHigh) = (-yawMost - yaw, yawMost - yaw);
                }
            }
            float Radians(float degrees) => Mathf.Clamp(degrees, -kOpen, kOpen) * Mathf.Deg2Rad;
            return new MagicaFit.Room { AlongLow = Radians(alongLow), AlongHigh = Radians(alongHigh), AcrossLow = Radians(acrossLow), AcrossHigh = Radians(acrossHigh), Widest = WidestOf(limit) * Mathf.Deg2Rad };
        }

        /// <summary>
        /// Some bones follow the movement but not the turning of something other than the parent of the root, which MagicaCloth2
        /// cannot do: it takes out the turning as well.
        /// </summary>
        private static bool FollowsMovementOnly(ChainSet set, Group group)
        {
            for (int i = 0; i < set.Inertias.Count; i++)
            {
                var inertia = set.Inertias[i];
                if (inertia.Rotation || !inertia.Position) continue;
                foreach (var tree in group.Trees)
                    if (i != ChainFit.HoldOf(set, tree.From) && tree.Chain.Bones.Exists(b => !b.Anchored && i < b.Follow.Length && b.Follow[i] > 0f)) return true;
            }
            return false;
        }

        private static ForceRun LongestRun(ChainSet set, Group group)
        {
            ForceRun longest = null;
            foreach (var run in ChainFit.Runs(SetOf(set, group.Chains)))
                if (longest == null || run.Length.Sum() > longest.Length.Sum() + 1e-6f || Mathf.Abs(run.Length.Sum() - longest.Length.Sum()) <= 1e-6f && run.Length.Length > longest.Length.Length) longest = run;
            return longest;
        }

        /// <summary>The source as <see cref="AnswerFit"/> takes it.</summary>
        private static AnswerFit.Segment[] SegmentsOf(ForceRun run)
        {
            int count = run.Length.Length;
            var segments = new AnswerFit.Segment[count];
            // A force added in every step pulls back as well; one that only bends the rest direction does not.
            bool force = (run.Step & (SourceStep.FixedLength | SourceStep.Unknown)) == 0;
            var hang = force ? ChainFit.Hang(run, true, Quaternion.identity) : null;
            for (int i = 0; i < count; i++)
            {
                float step = !force ? 0f : run.Acceleration != null ? run.Acceleration[i] / 3600f : run.Pull[i] * Mathf.Max(StrengthOf(run.Return[i]), 1e-9f) * run.Length[i];
                segments[i] = new AnswerFit.Segment
                {
                    Return = run.Return[i],
                    Keep = run.Keep[i],
                    Length = run.Length[i],
                    Hold = run.Hold != null ? run.Hold[i] : 0f,
                    TurnFollow = run.TurnFollow != null ? run.TurnFollow[i] : 0f,
                    MoveFollow = run.MoveFollow != null ? run.MoveFollow[i] : 0f,
                    Gravity = force ? Mathf.Max(step * (1f - run.Falloff[i]) * Vector3.Dot(hang[i], run.Down), 0f) / Mathf.Max(run.Length[i], 1e-6f) : 0f,
                    Limit = LimitOf(run.Bones[i].Limit),
                };
            }
            return segments;
        }

        private static float LimitOf(AngleLimit limit) => WidestOf(limit) >= kNoLimit ? 0f : Mathf.Max(WidestOf(limit), 1e-3f);

        /// <summary>How much the gravity of the group pulls every segment back in a step, as it hangs in the first pose.</summary>
        private static double[] Pulls(ForceRun run, Group group)
        {
            var pulls = new double[run.Length.Length];
            float gravity = Mathf.Min(group.Gravity, MagicaMath.MostGravity) * (1f - Mathf.Clamp01(group.Falloff));
            if (gravity <= 0f) return pulls;
            var hang = ChainFit.Hang(run, true, Quaternion.identity);
            for (int i = 0; i < pulls.Length; i++)
                pulls[i] = gravity / (MagicaMath.StepRate * MagicaMath.StepRate) * Mathf.Max(Vector3.Dot(hang[i], group.Down), 0f) / Mathf.Max(run.Length[i], 1e-6f);
            return pulls;
        }

        /// <summary>The fields the gravity of the group was found for and how far it moves every segment to the side in a step, as it hangs in the first pose.</summary>
        private static MagicaFit.Hanging HangingOf(ForceRun run, Group group)
        {
            float gravity = group.Gravity * (1f - Mathf.Clamp01(group.Falloff));
            if (gravity <= 0f) return null;
            var hang = ChainFit.Hang(run, true, Quaternion.identity);
            var push = new double[run.Length.Length];
            for (int i = 0; i < push.Length; i++) push[i] = gravity / (MagicaMath.StepRate * MagicaMath.StepRate) * Vector3.Cross(hang[i], group.Down).magnitude;
            return new MagicaFit.Hanging
            {
                Stiffness = Array.ConvertAll(run.Bones, b => group.Stiffness[b]),
                Damping = Array.ConvertAll(run.Bones, b => group.Damping[b]),
                Attenuation = group.Setting.Attenuation,
                Push = push,
                Most = MagicaMath.MostGravity / group.Gravity,
            };
        }

        /// <summary>
        /// A chain that would need more gravity than the component takes to hang as far as the source is made looser instead: the
        /// stiffness of every segment takes back as much less as the gravity is too strong, which lets the gravity there is bend it
        /// about that much further, until it is enough. Not after the search, which weighs how it swings against how far it hangs
        /// and is measured by how it swings; looser fields settle more slowly. Where what it found needs far too much gravity, the
        /// start is taken instead when it is nearer (<see cref="Steadier"/>).
        /// </summary>
        private static void Loosen(ChainSet set, Group group, bool fitLongChains)
        {
            for (int i = 0; i < kMostLoosening && group.Restores && group.Gravity > MagicaMath.MostGravity * (1f + kNoticed); i++)
            {
                double share = MagicaMath.MostGravity / group.Gravity;
                float Looser(float stiffness) => (float)MagicaMath.FieldOfReturn(MagicaMath.ReturnOfField(stiffness) * share);
                foreach (var bone in group.Stiffness.Keys.ToList()) group.Stiffness[bone] = Looser(group.Stiffness[bone]);
                group.Setting = new MagicaMath.Setting(Looser(group.Setting.Stiffness), group.Setting.Damping, group.Setting.Attenuation, group.Setting.Exact);
                SolveGravity(set, group, fitLongChains);
            }
        }

        /// <summary>
        /// What the search found, or the start made looser where that is nearer the source with the gravity each of them gets. The
        /// search weighs how far a chain hangs with a model that only holds for small angles, and for a chain that stands up in its
        /// first pose and falls over in the source (an upright ear) it can need far more gravity than the component takes, and then
        /// stays standing.
        /// </summary>
        /// <param name="hung">The group with the gravity the search was given.</param>
        private static Group Steadier(ChainSet set, Group found, Group hung, ForceRun run, bool fitLongChains)
        {
            SolveGravity(set, found, fitLongChains);
            if (found.Gravity <= MagicaMath.MostGravity * kFarTooHeavy) return found;
            // The same start as without searching, so that it is made looser later on in the same way.
            var start = Copy(hung);
            Fit(start, run, hung, false);
            SolveGravity(set, start, fitLongChains);
            var loose = Copy(start);
            Loosen(set, loose, fitLongChains);
            return ErrorOf(loose, run) < ErrorOf(found, run) ? start : found;
        }

        /// <summary>How far the group is from the source on the run with the gravity the component takes, and as much more as that falls short.</summary>
        private static double ErrorOf(Group group, ForceRun run)
        {
            var fit = new MagicaFit.Result
            {
                Stiffness = Array.ConvertAll(run.Bones, b => group.Stiffness[b]),
                Damping = Array.ConvertAll(run.Bones, b => group.Damping[b]),
                Attenuation = group.Setting.Attenuation,
                Inertia = group.Inertia,
                Carried = group.Carried,
                LimitScale = group.LimitScale,
            };
            double held = group.Gravity > MagicaMath.MostGravity ? MagicaMath.MostGravity / group.Gravity : 1.0;
            return MagicaFit.ErrorOf(SegmentsOf(run), Pulls(run, group), fit, held, RoomsOf(run, group), (run.Step & SourceStep.RawMotion) != 0);
        }

        private static Group Copy(Group group)
        {
            var copy = new Group
            {
                Trees = group.Trees, Length = group.Length, Setting = group.Setting, Inertia = group.Inertia, Carried = group.Carried, Fitted = group.Fitted, Searched = group.Searched,
                LimitScale = group.LimitScale, Gravity = group.Gravity, Falloff = group.Falloff, Down = group.Down, Differs = group.Differs,
            };
            foreach (var pair in group.Stiffness) copy.Stiffness[pair.Key] = pair.Value;
            foreach (var pair in group.Damping) copy.Damping[pair.Key] = pair.Value;
            foreach (var pair in group.Own) copy.Own[pair.Key] = pair.Value;
            return copy;
        }

        /// <summary>Where the end of every segment of the run is on the curves.</summary>
        private static float[] Along(ForceRun run, float length)
        {
            var along = new float[run.Length.Length];
            float reach = 0f;
            for (int i = 0; i < along.Length; i++) along[i] = length > 0f ? (reach += run.Length[i]) / length : 0f;
            return along;
        }

        private static float At(float[] along, float[] values, float t)
        {
            if (t <= along[0]) return values[0];
            for (int i = 1; i < along.Length; i++)
                if (t <= along[i]) return Mathf.Lerp(values[i - 1], values[i], (t - along[i - 1]) / Mathf.Max(along[i] - along[i - 1], 1e-6f));
            return values[values.Length - 1];
        }

        #endregion

        #region Gravity

        /// <summary>How much a bone goes along with what the root is fixed to, by the kind of inertia that is part of how far it stays behind.</summary>
        private static float HoldOf(ChainSet set, Tree tree, BoneSample bone)
        {
            // m_Inert of Dynamic Bone has a field of its own, wherever the component was.
            int hold = set.System == SystemId.DynamicBone ? -1 : ChainFit.HoldOf(set, tree.From);
            return hold >= 0 && hold < bone.Follow.Length ? bone.Follow[hold] : 0f;
        }

        private static void SolveGravity(ChainSet set, Group group, bool fitLongChains)
        {
            var owners = group.Trees.SelectMany(tree => tree.Chain.Bones.Select(bone => (tree, bone))).ToDictionary(o => o.bone, o => o.tree);
            var lengths = group.Trees.ToDictionary(t => t, t => 0f);
            foreach (var tree in group.Trees) group.Own[tree] = 0f;
            // Solved again after the fit.
            (group.Gravity, group.Falloff, group.Down) = (0f, 0f, Vector3.down);
            float all = 0f;
            var runs = ChainFit.Runs(SetOf(set, group.Chains));
            var stiffness = runs.ConvertAll(run => Array.ConvertAll(run.Bones, b => group.Stiffness[b]));
            var damping = runs.ConvertAll(run => Array.ConvertAll(run.Bones, b => group.Damping[b]));
            // A run that hangs like one before it takes its gravity; the others are found together.
            var like = new int[runs.Count];
            var asked = new List<int>();
            for (int r = 0; r < runs.Count; r++)
            {
                like[r] = -1;
                for (int s = 0; s < r && like[r] < 0; s++)
                    if (IsAlike(runs[s], stiffness[s], damping[s], runs[r], stiffness[r], damping[r])) like[r] = s;
                if (like[r] < 0) asked.Add(r);
            }
            var found = MagicaMath.Gravity(asked.ConvertAll(r => runs[r]), asked.ConvertAll(r => (IReadOnlyList<float>)stiffness[r]), asked.ConvertAll(r => (IReadOnlyList<float>)damping[r]),
                group.Setting, fitLongChains);
            var solved = new (float gravity, float falloff)[runs.Count];
            for (int a = 0; a < asked.Count; a++) solved[asked[a]] = found[a];

            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                if (like[r] >= 0) solved[r] = solved[like[r]];
                var (gravity, falloff) = solved[r];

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
        private static bool IsAlike(ForceRun a, float[] stiffnessA, float[] dampingA, ForceRun b, float[] stiffnessB, float[] dampingB)
        {
            if (a.Length.Length != b.Length.Length) return false;
            for (int i = 0; i < a.Length.Length; i++)
                if (Differ(a.Length[i], b.Length[i], 0.01f) || Differ(stiffnessA[i], stiffnessB[i], 0.01f) || Differ(dampingA[i], dampingB[i], 0.01f) || Differ(a.Pull[i], b.Pull[i], 0.01f) || Differ(a.Falloff[i], b.Falloff[i], 0.01f)
                    || Mathf.Abs(Shapes.Angle(a.Rest[i], a.Down) - Shapes.Angle(b.Rest[i], b.Down)) > 5f) return false;
            return true;
        }

        #endregion
    }
}
