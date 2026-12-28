using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // One component has one set of parameters for any number of roots, with curves that run along the length of each root's tree.
    // So a chain is cut into trees first, at every bone that is fixed to its parent, and trees that come out the same share one.
    public sealed partial class DynamicBoneAdapter
    {
        // With all of it there would be no way left for gravity to act.
        private const float kMostReturn = 0.95f;
        private const float kLeastFollow = 0.01f;

        private static readonly FitTarget kTarget = new FitTarget { Accumulates = false, OneForce = true, Falloff = FalloffBasis.RootRotation };
        private static readonly FitTarget kTargetWithInert = new FitTarget { Accumulates = false, OneForce = true, Falloff = FalloffBasis.RootRotation, Inert = true };

        /// <summary>A root with everything that moves with it, and the fields as they would be for it alone.</summary>
        private sealed class Tree
        {
            /// <summary>The chain of the model it is cut from.</summary>
            public Chain From;
            /// <summary>Copies of the bones of <see cref="From"/>, numbered anew. The root comes first and is the only fixed one.</summary>
            public Chain Chain;
            /// <summary>Roots of the trees below, which this one has to leave out.</summary>
            public readonly List<Transform> Cut = new List<Transform>();
            /// <summary>The length from the root to each bone, and its share of the longest one.</summary>
            public float[] Reach, Place;

            /// <summary>By bone; the root only has a radius, which is in the world.</summary>
            public float[] Elasticity, Damping, Stiffness, Inert, Radius;
            /// <summary>For a component of scale 1.</summary>
            public Vector3 Gravity, Force;
            public int FreezeAxis;
            /// <summary>The fields with curves, to compare trees by.</summary>
            public CurveParam[] Params;

            public int Count => Chain.Bones.Count;
            public BoneSample ParentOf(int bone) => Chain.Bones[Chain.Bones[bone].Parent];
            public IEnumerable<(float t, float value)> Samples(float[] values, int from) => Enumerable.Range(from, Count - from).Select(i => (Place[i], values[i]));
            public float[] ForEach(Func<int, float> value) => Enumerable.Range(0, Count).Select(value).ToArray();
        }

        public void Plan(SourceItem item, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            var type = context.TypeOf(ChainType.FullName);
            var groups = GroupsOf(set, type, context);
            if (groups.Count == 0) return;
            foreach (var group in groups) AddComponent(set, group, type, context);
            if (groups.Count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", groups.Count));
            ReportDifferences(set, type, context);
        }

        /// <summary>The trees for each component that the model needs on its own; empty when nothing would move, which has been reported.</summary>
        private List<List<Tree>> GroupsOf(ChainSet set, Type type, PlanContext context)
        {
            var trees = set.Chains.SelectMany(TreesOf).Where(tree => tree.Count > 1).ToList();
            if (trees.Count == 0)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                return new List<List<Tree>>();
            }

            CalculateForces(set, trees, type, context);
            foreach (var tree in trees)
            {
                CalculateLimits(tree, type, context);
                tree.Inert ??= tree.ForEach(i => InertOf(set, tree, i, context.Options));
                tree.Radius = tree.ForEach(i => tree.Chain.Bones[i].Radius);
                var alone = new List<Tree> { tree };
                tree.Params = new[] { FieldOf(alone, t => t.Elasticity), FieldOf(alone, t => t.Damping), FieldOf(alone, t => t.Stiffness), FieldOf(alone, t => t.Inert), FieldOf(alone, t => t.Radius, 0) };
            }

            return Group(trees, Has(type, "m_Roots"));
        }

        #region Trees and groups

        private static List<Tree> TreesOf(Chain chain)
        {
            var trees = new List<Tree>();
            var places = new (Tree tree, int index)[chain.Bones.Count];
            for (int i = 0; i < places.Length; i++)
            {
                var bone = chain.Bones[i];
                var above = bone.Parent >= 0 ? places[bone.Parent] : default;
                var tree = above.tree;
                if (bone.Anchored)
                {
                    tree?.Cut.Add(bone.Bone);
                    trees.Add(tree = new Tree { From = chain, Chain = new Chain { Root = bone.Bone } });
                }
                places[i] = (tree, tree.Count);
                tree.Chain.Bones.Add(Copy(bone, bone.Anchored ? -1 : above.index));
            }
            foreach (var tree in trees)
            {
                tree.Reach = new float[tree.Count];
                for (int i = 1; i < tree.Count; i++) tree.Reach[i] = tree.Reach[tree.Chain.Bones[i].Parent] + tree.Chain.Bones[i].Length;
                float longest = tree.Reach.Max();
                tree.Place = tree.ForEach(i => longest > 0f ? tree.Reach[i] / longest : 0f);
            }
            return trees;
        }

        // The model is planned for other targets as well and must stay as it is.
        private static BoneSample Copy(BoneSample bone, int parent)
        {
            var copy = new BoneSample
            {
                Bone = bone.Bone,
                Parent = parent,
                Depth = bone.Depth,
                Position = bone.Position,
                LocalOffset = bone.LocalOffset,
                Length = bone.Length,
                Anchored = bone.Anchored,
                Rotates = bone.Rotates,
                Axis = bone.Axis,
                Return = bone.Return,
                Keep = bone.Keep,
                Follow = bone.Follow,
                Limit = bone.Limit,
                Stretch = bone.Stretch,
                Radius = bone.Radius,
            };
            copy.Gravity.AddRange(bone.Gravity);
            return copy;
        }

        /// <summary>Trees that can share a component, in the order of the hierarchy.</summary>
        private static List<List<Tree>> Group(List<Tree> trees, bool severalRoots)
        {
            var groups = new List<List<Tree>>();
            foreach (var tree in trees)
            {
                var group = severalRoots ? groups.Find(g => g.TrueForAll(other => CanShare(tree, other))) : null;
                if (group != null) group.Add(tree);
                else groups.Add(new List<Tree> { tree });
            }
            return groups;
        }

        /// <param name="least">What any two may differ, however small they are.</param>
        private static bool CanShare(Tree a, Tree b, float least = 0f)
        {
            if (a.Cut.Contains(b.Chain.Root) || b.Cut.Contains(a.Chain.Root) || a.FreezeAxis != b.FreezeAxis) return false;
            for (int i = 0; i < a.Params.Length; i++)
                if (!IsSame(a.Params[i], b.Params[i], least)) return false;
            return IsSame(a.Force, b.Force, least) && IsSame(a.Gravity, b.Gravity, least);
        }

        private static bool IsSame(CurveParam a, CurveParam b, float least = 0f)
        {
            float most = Mathf.Max(0.02f * Mathf.Max(Mathf.Abs(a.Value), Mathf.Abs(b.Value)), least);
            var places = new[] { a, b }.Where(p => p.Curve != null).SelectMany(p => p.Curve.keys).Select(k => k.time).DefaultIfEmpty(0f);
            return places.All(t => Mathf.Abs(a.At(t) - b.At(t)) <= most);
        }

        private static bool IsSame(Vector3 a, Vector3 b, float least = 0f) => (a - b).magnitude <= Mathf.Max(0.05f * Mathf.Max(a.magnitude, b.magnitude), least);

        /// <summary>One field for all trees of a component: the average where they are not quite the same.</summary>
        /// <param name="from">The first bone with a value.</param>
        private static CurveParam FieldOf(List<Tree> group, Func<Tree, float[]> values, int from = 1) =>
            Curves.Fit(group.SelectMany(t => t.Samples(values(t), from)).ToList(), CurveAxis.Length);

        private static Vector3 Average(List<Tree> group, Func<Tree, Vector3> value) => group.Aggregate(Vector3.zero, (sum, t) => sum + value(t)) / group.Count;

        #endregion

        #region Forces

        private static DynamicBoneSteps StepsOf(ConvertOptions options) => options.DynamicBoneSteps;

        /// <summary>
        /// The steps per second that the fields are for, and what they are multiplied with in a step. Without a choice of mode
        /// there are always 60 steps of their own.
        /// </summary>
        private static (float fps, float time) RateOf(Type type, ConvertOptions options)
        {
            if (!Has(type, "m_UpdateMode")) return (60f, 1f);
            float fps = Mathf.Clamp(options.DynamicBoneFps, 30f, 240f);
            return (fps, StepsOf(options) == DynamicBoneSteps.EveryFrame ? 60f / fps : 1f);
        }

        private void CalculateForces(ChainSet set, List<Tree> trees, Type type, PlanContext context)
        {
            var (fps, time) = RateOf(type, context.Options);
            var issues = new List<Issue>();
            (float needed, float used) worst = default;
            foreach (var tree in trees)
            {
                // What has to act besides the way back needs some of it left.
                var wanted = tree.ForEach(i => tree.Chain.Bones[i].Return);
                bool pulled = tree.Chain.Bones.Exists(b => b.Gravity.Exists(g => g.Acceleration != 0f || g.SagDegrees != 0f));
                if (pulled) tree.Chain.Bones.ForEach(Loosen);

                var (fit, formula) = Fit(set, tree, context.Options);
                issues.AddRange(fit.Issues);
                Response At60(int i) => new Response(fit.Segments[tree.Chain.Bones[i]].Return, fit.Segments[tree.Chain.Bones[i]].Keep);
                // The answer fit finds it together with the rest. An exact fit keeps it.
                if (Answers(set, context.Options) && context.Options.ApproximateImmobile)
                    tree.Inert = tree.ForEach(i => i == 0 ? 0f : formula.Segments[tree.Chain.Bones[i]].Inert);

                tree.Elasticity = new float[tree.Count];
                tree.Damping = new float[tree.Count];
                for (int i = 1; i < tree.Count; i++)
                {
                    var now = At60(i).AtRate(60f, fps);
                    float needed = (pulled && wanted[i] > kMostReturn ? wanted[i] : now.Return) / time;
                    tree.Elasticity[i] = Mathf.Clamp01((pulled ? Mathf.Min(now.Return, kMostReturn) : now.Return) / time);
                    tree.Damping[i] = 1f - now.Keep;
                    if (needed - tree.Elasticity[i] > worst.needed - worst.used) worst = (needed, tree.Elasticity[i]);
                }

                if (fit.AlwaysStep == 0f && fit.FalloffStep == 0f) continue;
                float share = ForceShare(At60(1), new Response(tree.Elasticity[1] * time, 1f - tree.Damping[1]), fps) / time;
                tree.Force = fit.Down * (fit.AlwaysStep * share);
                tree.Gravity = fit.Down * (fit.FalloffStep * share);
            }

            // The same for every tree, but for the number of segments.
            foreach (var same in issues.GroupBy(i => i.Key)) context.Report(same.OrderByDescending(i => i.Args.Length > 0 && i.Args[0] is int count ? count : 0).First());
            if (worst.needed - worst.used > 0.005f)
                context.Report(new Issue(IssueLevel.Approximate, "ypcForceRange", "{0} would need {1}. Uses {2}", ObjectNames.NicifyVariableName("m_Elasticity"), worst.needed, worst.used));
        }

        /// <summary>Whether the elasticity, damping and inert of every segment come from <see cref="AnswerFit"/>.</summary>
        private static bool Answers(ChainSet set, ConvertOptions options) => options.FitLongChains && set.Accumulates;

        /// <returns>What is used, and what the formula gave before an exact fit.</returns>
        private (FitResult fit, FitResult formula) Fit(ChainSet set, Tree tree, ConvertOptions options)
        {
            var alone = new ChainSet { System = set.System, Host = set.Host, Accumulates = set.Accumulates, Step = set.Step };
            alone.Inertias.AddRange(set.Inertias);
            // With the root of the whole chain its stiffness is still found.
            var chain = new Chain { Root = tree.From.Root };
            chain.Bones.AddRange(tree.Chain.Bones);
            alone.Chains.Add(chain);
            var target = options.ApproximateImmobile ? kTargetWithInert : kTarget;
            var fit = ChainFit.Fit(alone, target, options.FitLongChains, DisplayName);
            return (options.ExactFit && set.Accumulates != target.Accumulates ? ExactFit.Apply(alone, target, fit) : fit, fit);
        }

        /// <summary>For a bone that goes nearly all the way back in every step: less of that, and the gravity that makes it hang as far as before.</summary>
        private static void Loosen(BoneSample bone)
        {
            if (bone.Anchored || bone.Return <= kMostReturn) return;
            bone.Return = kMostReturn;
            for (int i = 0; i < bone.Gravity.Count; i++)
            {
                var pull = bone.Gravity[i];
                if (pull.SagDegrees > 89f) continue;
                pull.Acceleration = 3600f * new Response(bone.Return, bone.Keep).Step(pull.SagDegrees, bone.Length);
                bone.Gravity[i] = pull;
            }
        }

        /// <summary>
        /// From a movement per step of 1/60 s to one per step of 1/<paramref name="fps"/> s, with which the chain hangs the same.
        /// Without any way back it is to fall as fast.
        /// </summary>
        /// <param name="now">What really acts in a step of 1/<paramref name="fps"/> s.</param>
        private static float ForceShare(Response at60, Response now, float fps)
        {
            if (at60.Return < 1e-4f) return 60f / fps * (at60.Keep < 1f ? (1f - now.Keep) / (1f - at60.Keep) : 60f / fps);
            return now.Return * (1f - at60.Return) / (at60.Return * Mathf.Max(1f - now.Return, 1e-4f));
        }

        #endregion

        #region Limits

        private void CalculateLimits(Tree tree, Type type, PlanContext context)
        {
            tree.Stiffness = new float[tree.Count];
            var bones = tree.Chain.Bones;
            if (bones.TrueForAll(b => b.Limit == null)) return;
            context.Report(new Issue(IssueLevel.Approximate, "ypcSoftLimit", "Angle limits are soft in {0} and can be passed for a moment", Id));

            var axes = new int[tree.Count];
            bool widened = false, centered = true;
            for (int i = 1; i < tree.Count; i++)
            {
                var limit = bones[i].Limit;
                if (limit == null) continue;
                axes[i] = limit.Shape == LimitShape.Hinge && Has(type, "m_FreezeAxis") ? AxisOf(limit) : 0;
                widened |= limit.Shape != LimitShape.Cone && axes[i] == 0;
                centered &= Shapes.Angle(limit.Frame * Vector3.up, DirectionOf(tree.ParentOf(i), bones[i])) <= 1f;
            }
            if (widened) context.Report(new Issue(IssueLevel.Approximate, "ypcLimitCone", "{0} only has round limits. Uses one that is no wider than the widest angle", Id));
            tree.FreezeAxis = axes.Skip(1).GroupBy(a => a).OrderByDescending(same => same.Count()).First().Key;
            if (axes.Skip(1).Any(a => a != tree.FreezeAxis)) context.Report(new Issue(IssueLevel.Approximate, "ypcLimitMixed", "Bones have different kinds of limits. {0} has one setting", Id));
            // The middle of a limit is always the bone at rest here.
            if (!centered) context.Report(new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", Feature.LimitRotation, Id) { Feature = Feature.LimitRotation });

            // They start at the animated pose. Where they start at the parent bone, the end of a chain can go as far as all of them together.
            bool fromParent = false;
            var angles = new float[tree.Count];
            for (int i = 1; i < tree.Count; i++)
            {
                var limit = bones[i].Limit;
                angles[i] = limit == null ? 180f : limit.Shape == LimitShape.Polar ? Mathf.Max(limit.MaxDegrees, limit.MaxYawDegrees) : limit.MaxDegrees;
                if (limit != null && limit.FollowsParent && bones[i].Parent > 0)
                {
                    fromParent = true;
                    if (context.Options.FitLongChains) angles[i] = Mathf.Min(angles[i] + angles[bones[i].Parent], 180f);
                }
                tree.Stiffness[i] = Shapes.AngleToStiffness(angles[i]);
            }
            if (fromParent) context.Report(new Issue(IssueLevel.Approximate, "ypcLimitParent", "Angle limits are measured from {0} instead of {1}", "ypcFromAnimation", "ypcFromParent"));
        }

        /// <summary>The value of m_FreezeAxis for a hinge: the axis of the parent bone that it turns around; 0 when it is more than 10° away from all of them.</summary>
        private static int AxisOf(AngleLimit hinge)
        {
            var around = hinge.Frame * Vector3.right;
            for (int axis = 0; axis < 3; axis++)
                if (Mathf.Abs(around[axis]) >= Mathf.Cos(10f * Mathf.Deg2Rad)) return axis + 1;
            return 0;
        }

        #endregion

        #region Inertia and the object for the component

        /// <summary>How much of the movement of what an inertia refers to the bone goes along with, 0–1.</summary>
        private static float FollowOf(ChainSet set, Chain chain, BoneSample bone, int inertia)
        {
            if (inertia >= bone.Follow.Length || !set.Inertias[inertia].Position) return 0f;
            float follow = bone.Follow[inertia];
            if (inertia == ChainFit.HoldOf(set, chain)) follow /= Mathf.Max(1f - bone.Keep, 1e-4f);
            return Mathf.Clamp01(follow);
        }

        private static float InertOf(ChainSet set, Tree tree, int bone, ConvertOptions options)
        {
            if (!options.ApproximateImmobile || bone == 0) return 0f;
            float left = 1f;
            for (int i = 0; i < set.Inertias.Count; i++) left *= 1f - FollowOf(set, tree.From, tree.Chain.Bones[bone], i);
            return 1f - left;
        }

        /// <summary>m_Inert goes by the object that the component is on, so that has to be one that moves like what the source follows.</summary>
        /// <param name="tell">Gets what there is to say about it; null = nobody wants to know.</param>
        private Transform PlaceOf(ChainSet set, Tree tree, PlanContext context, Action<Issue> tell)
        {
            var host = set.Host.transform;
            if (!context.Options.ApproximateImmobile || set.Inertias.Count == 0) return host;
            var strengths = set.Inertias.Select((_, i) => tree.Chain.Bones.Skip(1).Max(b => FollowOf(set, tree.From, b, i))).ToArray();
            float most = strengths.Max();
            if (most <= 0f) return host;

            var source = context.Root.Root.transform;
            var strongest = set.Inertias[Array.IndexOf(strengths, most)].Reference;
            var place = !strongest || strongest == source ? source : tree.Chain.Root;
            if (!context.CanWrite(place)) place = host;

            for (int i = 0; i < strengths.Length; i++)
            {
                if (strengths[i] <= kLeastFollow) continue;
                var followed = set.Inertias[i].Reference;
                if (set.Inertias[i].Rotation)
                    tell?.Invoke(new Issue(IssueLevel.Approximate, "ypcNoTurnInertia", "{0} damps movement only, not turning", Id) { Feature = Feature.Inertia });
                // The root of a tree goes wherever the object above it goes.
                bool same = !followed ? place == source : place == followed || place == tree.Chain.Root && followed == ChainFit.AnchorOf(tree.From.Root);
                if (!same)
                    tell?.Invoke(new Issue(IssueLevel.Approximate, "ypcInertiaWorld", "Movement damping follows {0} instead of {1}", place, followed ? followed : (object)"ypcWorld") { Feature = Feature.Inertia });
            }
            return place;
        }

        /// <summary>The objects that turn the original off but not the new one: from its own object up to where both meet. Those further up turn off both.</summary>
        private static List<GameObject> ObjectsAbove(GameObject host, Transform place)
        {
            var above = new List<GameObject>();
            for (var t = host.transform; t && !place.IsChildOf(t); t = t.parent) above.Add(t.gameObject);
            return above;
        }

        #endregion

        #region Writing

        private void AddComponent(ChainSet set, List<Tree> group, Type type, PlanContext context)
        {
            var place = PlaceOf(set, group[0], context, context.Report);
            if (!CanHold(place, context)) return;
            var component = context.Ops.AddComponent(ObjectRef.To(place.gameObject), type);
            context.Chains(component, group.ConvertAll(t => t.Chain));
            LeaveHost(set, place, component, context);
            Write(component, group, group, set.Friction, place, IsOnAt(place, set), type, () => CollidersOf(set, group, context), context);
        }

        /// <summary>Whether a component works on an object at all; if not, the reason has been reported.</summary>
        private static bool CanHold(Transform place, PlanContext context)
        {
            if (!context.CanWrite(place))
            {
                context.Report(On(place.gameObject, new Issue(IssueLevel.Error, "ypcTargetOutside", "{0} is outside the converted object", place.gameObject)));
                return false;
            }
            if (ScaleOf(place) >= 1e-5f) return true;
            context.Report(On(place.gameObject, new Issue(IssueLevel.Error, "ypcNoScale", "{0} has a scale of 0", place.gameObject)));
            return false;
        }

        /// <summary>Whether what is added there runs from the start, as the original does.</summary>
        private static bool IsOnAt(Transform place, ChainSet set) => set.Enabled && ObjectsAbove(set.Host, place).TrueForAll(o => o.activeSelf);

        /// <summary>Tells what turning the object of the original off does no longer, when the component is somewhere else.</summary>
        private static void LeaveHost(ChainSet set, Transform place, ObjectRef component, PlanContext context)
        {
            if (place == set.Host.transform) return;
            var above = ObjectsAbove(set.Host, place);
            if (context.Animations.TurnsOnOrOff(above))
                context.Report(On(place.gameObject, new Issue(IssueLevel.Note, "ypcMovedTo", "Added to {0}. Turning {1} off no longer stops it", place.gameObject, set.Host)));
            foreach (var o in above)
                context.Breaks(new BrokenBinding { Object = o, Type = typeof(GameObject), Property = "m_IsActive", Reason = BindingReason.HostNoLongerMatters, MovedTo = component.AsGameObject });
        }

        /// <summary>All fields of a new component.</summary>
        /// <param name="like">The trees whose values it gets.</param>
        private static void Write(ObjectRef component, List<Tree> group, List<Tree> like, float friction, Transform place, bool enabled, Type type, Func<List<ObjectRef>> colliders, PlanContext context)
        {
            var ops = context.Ops;
            float scale = ScaleOf(place);
            ops.SetEnabled(component, enabled);
            var roots = group.ConvertAll(t => FieldValue.Of(ObjectRef.To(t.Chain.Root)));
            ops.Set(component, "m_Root", roots[0]);
            ops.SetArray(component, "m_Roots", roots.GetRange(1, roots.Count - 1), optional: true);

            var (fps, _) = RateOf(type, context.Options);
            bool fixedRate = Has(type, "m_UpdateMode") && StepsOf(context.Options) == DynamicBoneSteps.FixedRate;
            ops.Set(component, "m_UpdateMode", Whole(type, "m_UpdateMode", fixedRate ? kFixedStep : kEveryFrame), optional: true);
            ops.Set(component, "m_UpdateRate", FieldValue.Of(fixedRate ? fps : 60f));
            SetParam(ops, component, "m_Damping", FieldOf(like, t => t.Damping));
            SetParam(ops, component, "m_Elasticity", FieldOf(like, t => t.Elasticity));
            SetParam(ops, component, "m_Stiffness", FieldOf(like, t => t.Stiffness));
            SetParam(ops, component, "m_Inert", FieldOf(like, t => t.Inert));
            SetParam(ops, component, "m_Friction", new CurveParam { Value = Mathf.Clamp01(friction) }, optional: true);
            var radius = FieldOf(like, t => t.Radius, 0);
            radius.Value /= scale;
            SetParam(ops, component, "m_Radius", radius);

            ops.Set(component, "m_EndLength", FieldValue.Of(0f));
            ops.Set(component, "m_EndOffset", FieldValue.Of(PlanEnds(group, place, context)));
            ops.Set(component, "m_Gravity", FieldValue.Of(Average(like, t => t.Gravity) / scale));
            ops.Set(component, "m_Force", FieldValue.Of(Average(like, t => t.Force) / scale));
            ops.SetArray(component, "m_Colliders", colliders().ConvertAll(c => FieldValue.Of(c)));

            ops.Set(component, "m_FreezeAxis", Whole(type, "m_FreezeAxis", like[0].FreezeAxis), optional: true);
            ops.Set(component, "m_BlendWeight", FieldValue.Of(1f), optional: true);
            ops.Set(component, "m_DistantDisable", Whole(type, "m_DistantDisable", 0), optional: true);
            ops.Set(component, "m_ReferenceObject", FieldValue.Of(ObjectRef.Null), optional: true);
            ops.Set(component, "m_DistanceToObject", FieldValue.Of(20f), optional: true);
            ops.Set(component, "m_Multithread", FieldValue.Of(true), optional: true);
        }

        private static void SetParam(OpWriter ops, ObjectRef component, string name, CurveParam param, bool optional = false)
        {
            ops.Set(component, name, FieldValue.Of(param.Value), optional);
            ops.Set(component, name + CurveSuffix, FieldValue.Of(param.Curve), optional);
        }

        /// <summary>Whether the ends get objects of their own. Otherwise they are an offset, which all ends share and which exclusions get in the way of.</summary>
        private static bool AddsEndBones(IEnumerable<Chain> chains, PlanContext context) =>
            context.Options.AddEndBones && chains.All(c => c.Bones.TrueForAll(b => b.Bone || context.CanWrite(c.Bones[b.Parent].Bone)));

        /// <summary>Returns m_EndOffset: 0 when objects are added instead.</summary>
        private static Vector3 PlanEnds(List<Tree> group, Transform place, PlanContext context)
        {
            if (AddsEndBones(group.Select(t => t.Chain), context))
            {
                foreach (var tree in group)
                    for (int i = 1; i < tree.Count; i++)
                        if (!tree.Chain.Bones[i].Bone) context.End(tree.ParentOf(i).Bone, tree.Chain.Bones[i].LocalOffset);
                return Vector3.zero;
            }
            if (!HaveOneEnd(group, out var offset)) context.Report(new Issue(IssueLevel.Approximate, "ypcOneEnd", "All ends get the same offset") { Feature = Feature.EndBone });
            return offset == Vector3.zero ? offset : place.InverseTransformDirection(offset);
        }

        /// <summary>Whether one offset does for all ends without an object.</summary>
        /// <param name="offset">In the world, that of the longest branch; 0 when there are no such ends.</param>
        private static bool HaveOneEnd(List<Tree> group, out Vector3 offset)
        {
            var ends = new List<(float reach, Vector3 offset)>();
            foreach (var tree in group)
                for (int i = 1; i < tree.Count; i++)
                    if (!tree.Chain.Bones[i].Bone) ends.Add((tree.Reach[i], tree.Chain.Bones[i].Position - tree.ParentOf(i).Position));
            offset = Vector3.zero;
            if (ends.Count == 0) return true;

            var longest = offset = ends.OrderByDescending(e => e.reach).First().offset;
            // The last bone of every branch gets it, also one that had no end.
            bool some = group.Exists(t => Enumerable.Range(1, t.Count - 1).Any(i => t.Chain.Bones[i].Bone && !t.Chain.Bones.Exists(b => b.Parent == i)));
            return !some && ends.TrueForAll(e => (e.offset - longest).magnitude <= 0.01f * Mathf.Max(e.offset.magnitude, longest.magnitude));
        }

        /// <summary>What goes into the list of a component.</summary>
        private List<ObjectRef> CollidersOf(ChainSet set, List<Tree> group, PlanContext context)
        {
            var all = new List<ObjectRef>();
            if (!context.Options.ConvertColliders) return all;

            var segments = group.SelectMany(t => t.Chain.Bones.Skip(1)).ToList();
            float length = segments.Sum(b => b.Length), least = segments.Min(b => b.Radius), most = segments.Max(b => b.Radius);
            int radius = Mathf.RoundToInt(1e4f * (length > 0f ? segments.Sum(b => b.Radius * b.Length) / length : most));
            foreach (var collider in set.Colliders)
            {
                if (collider.Shape != ColliderShape.Plane) all.AddRange(context.Colliders(collider));
                else
                {
                    // Planes are moved by the radius of the bones that hit them, so bones of another size need a plane of their own.
                    all.AddRange(context.Shared((collider, radius), shared => PlanCollider(collider, radius * 1e-4f, shared)));
                    if (most - least > kSameRadius) context.Report(PlaneRadius());
                }
            }
            return all;
        }

        private void ReportDifferences(ChainSet set, Type type, PlanContext context)
        {
            if (set.Fork == ForkMode.Average)
                foreach (var chain in set.Chains)
                    foreach (var children in chain.Bones.Where(b => b.Parent >= 0).GroupBy(b => b.Parent).Where(c => c.Count() > 1))
                    {
                        var bone = chain.Bones[children.Key].Bone;
                        context.Report(On(bone, new Issue(IssueLevel.Approximate, "ypcFork", "{1} turns differently in {0}, because it has several children", Id, bone) { Feature = Feature.MultiChild }));
                    }

            if (!set.BonesAsSpheres && context.Options.ConvertColliders && set.Colliders.Exists(c => !c.SpheresOnly) && set.Chains.Exists(c => c.Bones.Exists(b => b.Radius > 0f)))
                context.Report(new Issue(IssueLevel.Approximate, "ypcJointsOnly", "Only joints collide in {0}, not the length of the bones", Id));
            if (!set.FollowsAnimation && ChainWalk.Simulated(set).Any(b => context.Animations.Has(b.gameObject, typeof(Transform))))
                context.Report(new Issue(IssueLevel.Approximate, "ypcFollowsAnimation", "The bones are animated, and {0} always follows the animation", Id) { Feature = Feature.AnimatedRest });

            context.Handled(Feature.Return, Feature.Keep, Feature.Gravity, Feature.GravityFalloff, Feature.SecondGravity, Feature.GravityDirection,
                Feature.LimitCone, Feature.LimitHinge, Feature.LimitPolar, Feature.LimitRotation, Feature.EndBone, Feature.Exclusions, Feature.IgnoreOthers,
                Feature.MultiChild, Feature.Radius, Feature.AnimatedRest, Feature.ResetOnDisable);
            if (context.Options.ApproximateImmobile) context.Handled(Feature.Stiffness, Feature.Inertia, Feature.InertiaReference);
            if (context.Options.ConvertColliders) context.Handled(Feature.Colliders);
            if (Has(type, "m_Friction")) context.Handled(Feature.Friction);
        }

        public void PlanExclusions(PlannedChains chains, IReadOnlyList<ObjectRef> helpers, PlanContext context)
        {
            bool isNew = chains.Component.NewId != 0, addsEnds = isNew && AddsEndBones(chains.Chains, context);
            var excluded = isNew ? ExclusionsOf(chains) : new List<Transform>();
            if (addsEnds)
            {
                // Those that the source left out and that are used again.
                var ends = chains.Chains.SelectMany(c => c.Bones.Where(b => !b.Bone).Select(b => ChainWalk.EndAt(c.Bones[b.Parent].Bone, b.LocalOffset))).ToList();
                excluded.RemoveAll(ends.Contains);
            }
            var items = excluded.Select(t => ObjectRef.To(t)).Concat(helpers).Select(o => FieldValue.Of(o)).ToList();
            if (isNew) context.Ops.SetArray(chains.Component, "m_Exclusions", items);
            else
                foreach (var item in items) context.Ops.Set(chains.Component, context.Ops.Append(chains.Component, "m_Exclusions").At(), item);

            if (addsEnds) return;
            var above = excluded.Select(t => t.parent).ToList();
            if (helpers.Count > 0)
                above.AddRange(context.Items.Select(i => i.Model).OfType<ChainSet>().SelectMany(s => s.Colliders).Distinct().Where(c => NeedsObject(c, out _, out _)).Select(c => c.Bone));
            foreach (var bone in chains.Chains.SelectMany(c => StoppedByEnds(c, above))) context.Report(ExcludedEnd(bone));
        }

        /// <summary>What is under the roots of a new component and does not belong to it: the exclusions of the source, and the trees that were cut off.</summary>
        private static List<Transform> ExclusionsOf(PlannedChains chains)
        {
            var roots = new HashSet<Transform>(chains.Chains.Select(c => c.Root));
            var bones = new HashSet<Transform>(chains.Chains.SelectMany(c => c.Bones).Select(b => b.Bone).Where(b => b));
            var cut = from chain in chains.Model.Chains
                      from bone in chain.Bones
                      where bone.Anchored && bone.Parent >= 0 && bones.Contains(chain.Bones[bone.Parent].Bone)
                      select bone.Bone;
            return chains.Model.Exclusions.Concat(chains.Model.ImpliedExclusions).Concat(cut).Distinct()
                .Where(t => t && !roots.Contains(t) && roots.Any(r => t.IsChildOf(r))).ToList();
        }

        #endregion
    }
}
