using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace YanK.PhysicsConverter
{
    // Writing, up to everything that does not depend on the other components. The fields with curves, the exclusions and the lists
    // of colliders do, and are in JigglePhysicsAdapter.Nesting.cs.
    public sealed partial class JigglePhysicsAdapter
    {
        // The newest version has room for this many. Older ones and Basis take a few more.
        private const int kMostChildren = 30, kMostPoints = 2048;
        private const string kUpdater = "GatorDragonGames.JigglePhysics.JiggleUpdateExample", kUpdaterObject = "JigglePhysicsUpdater";

        private static readonly FitTarget kTarget = new FitTarget { Accumulates = true };
        private static readonly HashSet<SystemId> kWithoutGrab = new HashSet<SystemId> { SystemId.DynamicBone, SystemId.SpringBone10, SystemId.SpringBone0, SystemId.MagicaCloth2 };

        /// <summary>A joint of a new component. What holds for a segment is written at the joint before it.</summary>
        private sealed class Joint
        {
            public BoneSample Sample;
            public Joint Parent;
            public readonly List<Joint> Children = new List<Joint>();
            /// <summary>From the root along the bones, in meters.</summary>
            public float Reach;
            /// <summary>Has to stay as it is on the bone before it. Every last bone would turn with the end that is added to it.</summary>
            public bool IsFixed;
            /// <summary>The end that the component adds by itself. It is not one of its joints.</summary>
            public bool IsOwnEnd;

            public Transform Bone => Sample.Bone;
            /// <summary>The segments that get their values here.</summary>
            public IEnumerable<BoneSample> Segments => Children.Select(c => c.Sample).Where(s => !s.Anchored);
        }

        /// <summary>A new component, or one that was there before. Those have no joints, but for the ones that lead to a root further up.</summary>
        private sealed class Rig
        {
            public SourceItem Item;
            public ChainSet Set;
            /// <summary>Null for one that was there before.</summary>
            public Chain Chain;
            public ObjectRef Component;
            public Transform Root;
            /// <summary>The root stands still, and its children are fixed to it.</summary>
            public bool ExcludesRoot;
            /// <summary>Parents come first.</summary>
            public readonly List<Joint> Joints = new List<Joint>();
            /// <summary>The bones that its root had to be moved up by. They stand still, and its own joints come after them.</summary>
            public readonly List<Transform> Before = new List<Transform>();
            /// <summary>What is left out because it is next to <see cref="Before"/>.</summary>
            public readonly List<Transform> Beside = new List<Transform>();
            /// <summary>What it leaves out, before the others are considered.</summary>
            public readonly List<Transform> Excluded = new List<Transform>();
            public Dictionary<BoneSample, JiggleForce> Forces;
            /// <summary>1 = 90°. Null without limits.</summary>
            public Dictionary<BoneSample, float> Limits;
            public float LimitSoften;

            public bool IsNew => Component.NewId != 0;
            /// <summary>Where the bones begin that it is there for.</summary>
            public Transform OwnRoot => Before.Count > 0 ? Joints[Before.Count].Bone : Root;
            public IEnumerable<BoneSample> Segments => Joints.SelectMany(j => j.Segments);
            public bool HasRadius => Chain != null ? Joints.Exists(j => !j.IsOwnEnd && j.Sample.Radius > 0f) : Set.Chains.Exists(c => c.Bones.Exists(b => b.Radius > 0f));
        }

        /// <summary>What all items of a conversion know of each other.</summary>
        private sealed class Planned
        {
            public readonly List<Rig> Rigs = new List<Rig>();
            /// <summary>Whose surroundings have been looked at.</summary>
            public readonly HashSet<SourceRoot> Checked = new HashSet<SourceRoot>();
            private readonly Dictionary<GameObject, HashSet<Transform>> _skinned = new Dictionary<GameObject, HashSet<Transform>>();

            public HashSet<Transform> SkinnedIn(GameObject root)
            {
                if (!_skinned.TryGetValue(root, out var bones)) _skinned.Add(root, bones = BonesOf(root.GetComponentsInChildren<SkinnedMeshRenderer>(true)));
                return bones;
            }
        }

        private Planned PlannedIn(PlanContext context) => context.Shared((Id, nameof(Planned)), _ => new Planned());

        private static bool IsBasis(Type type) => TypeCheck.Missing(type, new[] { kGrabLock }).Count == 0;

        private static float RateOf(ConvertOptions options) => Mathf.Clamp(options.JiggleStepRate, 30f, 240f);

        public void Plan(SourceItem item, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            if (!context.CanWrite(set.Host.transform))
            {
                context.Report(About(set.Host, new Issue(IssueLevel.Error, "ypcTargetOutside", "{0} is outside the converted object", set.Host)));
                return;
            }
            var type = context.TypeOf(RigType.FullName);
            bool isBasis = IsBasis(type), hasColliders = context.Options.ConvertColliders && set.Colliders.SelectMany(context.Colliders).Any();
            bool hits = hasColliders || set.GlobalCollision != null;

            var planned = PlannedIn(context);
            var roots = RootsIn(context);
            var rigs = new List<Rig>();
            foreach (var chain in set.Chains)
            {
                var made = RigsOf(chain, roots);
                if (made.Count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", made.Count));
                foreach (var rig in made)
                {
                    rig.Item = item;
                    rig.Set = set;
                    rig.Excluded.AddRange(set.Exclusions.Concat(set.ImpliedExclusions));
                    FixJoints(rig, planned.SkinnedIn(context.Root.Root), context);
                    if (PlanEnds(rig, hits && rig.HasRadius, context)) rigs.Add(rig);
                }
            }
            if (rigs.Count == 0)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                return;
            }
            if (!rigs.TrueForAll(rig => CanHold(rig, context))) return;

            var fit = ChainFit.Fit(set, kTarget, context.Options.FitLongChains, DisplayName);
            if (context.Options.ExactFit && !set.Accumulates) fit = ExactFit.Apply(set, kTarget, fit);
            foreach (var issue in fit.Issues) context.Report(issue);
            CalculateForces(rigs, fit, context);
            CalculateLimits(rigs, context);

            foreach (var rig in rigs) AddRig(rig, type, hits && rig.HasRadius, context);
            planned.Rigs.AddRange(rigs);

            if (hasColliders && rigs.Exists(r => r.HasRadius))
            {
                if (rigs.Exists(r => r.Forces.Values.Any(f => f.Stiffness >= 0.5f)))
                    context.Report(new Issue(IssueLevel.Approximate, "ypcSinks", "Stiff bones sink into colliders in {0}", Id));
                if (isBasis && set.GlobalCollision == null) context.Report(new Issue(IssueLevel.Approximate, "ypcPlayersPush", "Hands of players also push these bones in Basis"));
            }
            if (!set.FollowsAnimation && ChainWalk.Simulated(set).Any(b => context.Animations.Has(b.gameObject, typeof(Transform))))
                context.Report(new Issue(IssueLevel.Approximate, "ypcFollowsAnimation", "The bones are animated, and {0} always follows the animation", Id) { Feature = Feature.AnimatedRest });
            context.Handled(Feature.Return, Feature.Keep, Feature.Gravity, Feature.GravityFalloff, Feature.SecondGravity, Feature.LimitCone, Feature.EndBone, Feature.MultiChild,
                Feature.Exclusions, Feature.IgnoreOthers, Feature.Radius, Feature.AnimatedRest, Feature.ResetOnDisable);
            if (context.Options.ConvertColliders) context.Handled(Feature.Colliders);
            if (isBasis) context.Handled(Feature.GlobalCollision, Feature.Grab);
            if (planned.Checked.Add(context.Root)) WarnOfProject(context);
        }

        #region The joints

        /// <summary>The roots of all that is or will be a JigglePhysics component.</summary>
        private static List<Transform> RootsIn(PlanContext context) =>
            context.Items.Select(i => i.Model).OfType<ChainSet>().SelectMany(s => s.Chains).Select(c => c.Root)
                .Concat(context.Existing.Select(i => i.Model).OfType<ChainSet>().Select(s => s.RootField)).Where(r => r).Distinct().ToList();

        /// <summary>The components for a chain: one, or one for each child of a root that has too many. None when nothing in it moves.</summary>
        private static List<Rig> RigsOf(Chain chain, List<Transform> roots)
        {
            var bones = chain.Bones;
            var moves = new bool[bones.Count];
            for (int i = bones.Count - 1; i > 0; i--)
                if (moves[i] || !bones[i].Anchored) moves[bones[i].Parent] = true;
            if (!moves[0]) return new List<Rig>();

            var rig = RigFrom(chain, 0, moves, roots);
            var children = rig.Joints[0].Children;
            // What leads to the root of another one is not left out in the end, so it is one more child.
            bool HasRoom() => children.Count + rig.Root.Cast<Transform>().Count(t => !children.Exists(c => c.Bone == t) && roots.Exists(r => r.IsChildOf(t))) <= kMostChildren;
            if (!rig.ExcludesRoot || HasRoom()) return new List<Rig> { rig };
            return children.Select(c => bones.IndexOf(c.Sample)).Where(i => moves[i]).Select(i => RigFrom(chain, i, moves, roots)).ToList();
        }

        /// <param name="moves">For each bone, whether anything below it is simulated.</param>
        private static Rig RigFrom(Chain chain, int root, bool[] moves, List<Transform> roots)
        {
            var rig = new Rig { Chain = chain, Root = chain.Bones[root].Bone };
            var joints = new Joint[chain.Bones.Count];
            for (int i = root; i < joints.Length; i++)
            {
                var sample = chain.Bones[i];
                var parent = i > root ? joints[sample.Parent] : null;
                if (i > root)
                {
                    if (parent == null) continue;
                    // Left out it stays where it is, as it should. But then nothing else can move below it.
                    if (sample.Anchored && !moves[i] && !roots.Exists(r => r != sample.Bone && r.IsChildOf(sample.Bone)))
                    {
                        rig.Excluded.Add(sample.Bone);
                        continue;
                    }
                }
                joints[i] = new Joint { Sample = sample, Parent = parent, Reach = parent != null ? parent.Reach + sample.Length : 0f };
                parent?.Children.Add(joints[i]);
                rig.Joints.Add(joints[i]);
            }
            var first = rig.Joints[0];
            rig.ExcludesRoot = !first.Sample.Rotates && first.Children.Count > 0 && first.Children.TrueForAll(c => c.Sample.Anchored);
            return rig;
        }

        private void FixJoints(Rig rig, HashSet<Transform> skinned, PlanContext context)
        {
            foreach (var joint in rig.Joints)
            {
                if (!joint.Bone || rig.ExcludesRoot && joint.Parent == null) continue;
                if (joint.Children.Count == 0)
                {
                    joint.IsFixed = IsVisible(joint.Bone, skinned);
                    continue;
                }
                joint.IsFixed = !joint.Sample.Rotates && joint.Children.TrueForAll(c => c.Sample.Anchored);
                if (joint.IsFixed || joint.Children.Count > 1 && (rig.Set.Fork == ForkMode.First || rig.Set.Fork == ForkMode.Shift)) ReportFork(joint.Bone, context);
            }
        }

        private void ReportFork(Transform bone, PlanContext context) =>
            context.Report(About(bone, new Issue(IssueLevel.Approximate, "ypcFork", "{1} turns differently in {0}, because it has several children", Id, bone) { Feature = Feature.MultiChild }));

        /// <summary>Adds objects for the ends that the component does not come to by itself. False when nothing would move.</summary>
        private bool PlanEnds(Rig rig, bool collides, PlanContext context)
        {
            foreach (var joint in rig.Joints.ToArray())
            {
                var end = joint.Children.Find(c => !c.Bone);
                if (end == null) continue;
                // An end without an object never collides.
                if (joint.Parent != null && !(collides && end.Sample.Radius > 0f) && IsOwnEnd(joint, end)) end.IsOwnEnd = true;
                else if (context.Options.AddEndBones && context.CanWrite(joint.Bone))
                {
                    // One that the source left out and that is used again.
                    if (context.End(joint.Bone, end.Sample.LocalOffset).Existing is GameObject there) rig.Excluded.RemoveAll(t => t == there.transform);
                }
                else if (joint.Parent != null)
                {
                    end.IsOwnEnd = true;
                    context.Report(new Issue(IssueLevel.Approximate, "ypcEndCopied", "{0} gives the last bone the length and direction of the one before it", Id) { Feature = Feature.EndBone });
                }
                // A single bone would swing around the direction upwards, however it is turned.
                else return false;
            }
            return true;
        }

        private static bool IsOwnEnd(Joint joint, Joint end)
        {
            Vector3 own = joint.Sample.Position - joint.Parent.Sample.Position, wanted = end.Sample.Position - joint.Sample.Position;
            return own.magnitude >= kMerged && Mathf.Abs(own.magnitude - wanted.magnitude) <= 0.05f * wanted.magnitude && Shapes.Angle(own, wanted) <= 2f;
        }

        /// <summary>False when the component has no room for it, or a size can't be written. The reason has been reported.</summary>
        private bool CanHold(Rig rig, PlanContext context)
        {
            bool can = true;
            void Refuse(Transform bone, string key, string fallback, params object[] args)
            {
                can = false;
                context.Report(About(bone, new Issue(IssueLevel.Error, key, fallback, args)));
            }

            var joints = rig.Joints.FindAll(j => !j.IsOwnEnd);
            foreach (var joint in joints)
            {
                var bone = joint.Bone ? joint.Bone : joint.Parent.Bone;
                if (joint.Bone && joint.Parent != null && joint.Sample.Length < kMerged)
                    context.Report(About(bone, new Issue(IssueLevel.Approximate, "ypcShortBone", "{0} is less than 1 mm from the bone before it, so it does not turn by itself", bone)));
                if (joint.Sample.Radius > 0f && ScaleAt(joint) < 1e-5f) Refuse(bone, "ypcNoScale", "{0} has a scale of 0", bone);
                if (joint.Children.Count > kMostChildren) Refuse(bone, "ypcTooManyChildren", "{0} has {1} child bones. The limit is 30", bone, joint.Children.Count);
            }
            // There is one point before the root, and one after every last bone.
            int points = 1 + joints.Count + joints.Count(j => j.Children.TrueForAll(c => c.IsOwnEnd));
            if (points > kMostPoints) Refuse(rig.Root, "ypcTooManyPoints", "{0} bones in one chain. The limit is 2048", points);
            return can;
        }

        // An added end has a scale of 1 below its bone.
        private static float ScaleAt(Joint joint) => MeanScale(joint.Bone ? joint.Bone : joint.Parent.Bone);

        #endregion

        #region Forces

        private void CalculateForces(List<Rig> rigs, FitResult fit, PlanContext context)
        {
            // Gravity can only go up and down.
            float vertical = Mathf.Abs(fit.Down.y);
            if (vertical < 0.05f) vertical = 0f;
            bool falls = rigs.Exists(r => r.Segments.Any(b => fit.Segments[b].Acceleration != 0f));
            // Cosine of 1°.
            if (!falls || vertical > 0.99985f) context.Handled(Feature.GravityDirection);
            else if (vertical > 0f)
                context.Report(new Issue(IssueLevel.Approximate, "ypcGravitySide", "{0} has no sideways gravity. Uses the vertical part", Id) { Feature = Feature.GravityDirection });

            float down = fit.Down.y > 0f ? -vertical : vertical, rate = RateOf(context.Options);
            (float needed, float used) stiffness = default, drag = default;
            foreach (var rig in rigs)
            {
                rig.Forces = new Dictionary<BoneSample, JiggleForce>();
                foreach (var bone in rig.Segments)
                {
                    var segment = fit.Segments[bone];
                    var force = JiggleMath.ForceOf(new Response(segment.Return, segment.Keep), segment.Acceleration / 3600f * down, rate, out var needed);
                    rig.Forces.Add(bone, force);
                    if (Mathf.Abs(needed.Stiffness - force.Stiffness) > Mathf.Abs(stiffness.needed - stiffness.used)) stiffness = (needed.Stiffness, force.Stiffness);
                    if (Mathf.Abs(needed.Drag - force.Drag) > Mathf.Abs(drag.needed - drag.used)) drag = (needed.Drag, force.Drag);
                }
            }
            ReportRange("stiffness", stiffness.needed, stiffness.used, Feature.None, context);
            ReportRange("drag", drag.needed, drag.used, Feature.None, context);
        }

        /// <summary>Nothing for differences nobody would notice.</summary>
        private static void ReportRange(string field, float needed, float used, Feature feature, PlanContext context)
        {
            if (Mathf.Abs(needed - used) > 0.005f)
                context.Report(new Issue(IssueLevel.Approximate, "ypcForceRange", "{0} would need {1}. Uses {2}", ObjectNames.NicifyVariableName(field), needed, used) { Feature = feature });
        }

        #endregion

        #region Limits

        /// <summary>As a cone. 180° is no limit.</summary>
        private static float DegreesOf(BoneSample bone) => bone.Limit == null ? 180f : Mathf.Max(bone.Limit.MaxDegrees, bone.Limit.Shape == LimitShape.Polar ? bone.Limit.MaxYawDegrees : 0f);

        private void CalculateLimits(List<Rig> rigs, PlanContext context)
        {
            var segments = rigs.SelectMany(r => r.Segments).ToList();
            foreach (var shape in segments.Where(b => b.Limit != null && b.Limit.Shape != LimitShape.Cone).Select(b => b.Limit.Shape).Distinct())
                context.Report(new Issue(IssueLevel.Approximate, "ypcLimitCone", "{0} only has round limits. Uses one that is no wider than the widest angle", Id) { Feature = shape == LimitShape.Hinge ? Feature.LimitHinge : Feature.LimitPolar });

            var limited = segments.FindAll(b => DegreesOf(b) < 180f);
            float soften = limited.Count > 0 ? 2f * (1f - limited.Average(b => b.Limit.Hardness)) : 0f;
            ReportRange("angleLimitSoften", soften, Mathf.Min(soften, 1f), Feature.SoftLimit, context);
            if (soften <= 1f) context.Handled(Feature.SoftLimit);
            // The middle of a limit is always the rest direction.
            if (rigs.SelectMany(r => r.Joints).All(j => j.Segments.All(b => DegreesOf(b) >= 180f || Shapes.Angle(b.Limit.Frame * Vector3.up, DirectionOf(j.Sample, b)) < 1f)))
                context.Handled(Feature.LimitRotation);
            if (limited.Count == 0) return;

            if (limited.Count < segments.Count) context.Report(new Issue(IssueLevel.Approximate, "ypcLimitMixed", "Bones have different kinds of limits. {0} has one setting", Id));
            if (limited.Exists(b => !b.Limit.FollowsParent))
                context.Report(new Issue(IssueLevel.Approximate, "ypcLimitParent", "Angle limits are measured from {0} instead of {1}", "ypcFromParent", "ypcFromAnimation"));
            float widest = limited.Max(DegreesOf) / 90f;
            ReportRange("angleLimit", widest, Mathf.Min(widest, 1f), Feature.None, context);
            foreach (var rig in rigs)
            {
                rig.Limits = rig.Segments.ToDictionary(b => b, b => Mathf.Min(DegreesOf(b) / 90f, 1f));
                rig.LimitSoften = Mathf.Min(soften, 1f);
            }
        }

        #endregion

        #region Inertia

        /// <summary>One number for the whole component: how much of the root's movement all bones make at once.</summary>
        private float FollowOf(Rig rig, PlanContext context)
        {
            var set = rig.Set;
            var segments = rig.Segments.ToList();
            int hold = ChainFit.HoldOf(set, rig.Chain);
            var left = segments.ConvertAll(_ => 1f);
            bool all = true;
            for (int i = 0; i < set.Inertias.Count; i++)
            {
                var inertia = set.Inertias[i];
                var follow = segments.ConvertAll(b => Mathf.Clamp01(i >= b.Follow.Length ? 0f : i == hold ? b.Follow[i] / Mathf.Max(1f - b.Keep, 1e-4f) : b.Follow[i]));
                if (!inertia.Position || follow.Max() <= 1e-3f) continue;
                if (i != hold && !context.Options.ApproximateImmobile)
                {
                    all = false;
                    continue;
                }
                if (inertia.Rotation) context.Report(new Issue(IssueLevel.Approximate, "ypcNoTurnInertia", "{0} damps movement only, not turning", Id) { Feature = Feature.Inertia });
                else if (i != hold)
                    context.Report(new Issue(IssueLevel.Approximate, "ypcInertiaWorld", "Movement damping follows {0} instead of {1}", rig.Root, inertia.Reference ? (object)inertia.Reference : "ypcWorld") { Feature = Feature.InertiaReference });
                for (int b = 0; b < left.Count; b++) left[b] *= 1f - follow[b];
            }
            context.Handled(Feature.Stiffness);
            if (all) context.Handled(Feature.Inertia, Feature.InertiaReference);

            float length = segments.Sum(b => b.Length), average = length > 0f ? segments.Select((b, i) => (1f - left[i]) * b.Length).Sum() / length : 1f - left[0];
            if (left.Max() - left.Min() > 0.05f)
                context.Report(new Issue(IssueLevel.Approximate, "ypcOneValue", "{0} has only one value of {1} for the whole chain", Id, set.Used.InUse.ContainsKey(Feature.Inertia) ? Feature.Inertia : Feature.Stiffness));
            return average;
        }

        #endregion

        #region The component

        /// <summary>The fields that stay the same whatever else is converted. Everything else is written by <see cref="PlanExclusions"/>.</summary>
        private void AddRig(Rig rig, Type type, bool collides, PlanContext context)
        {
            var set = rig.Set;
            rig.Component = context.Ops.AddComponent(ObjectRef.To(set.Host), type);
            context.Chains(rig.Component, new[] { rig.Chain });

            void Write(string path, FieldValue value, bool optional = false) => context.Ops.Set(rig.Component, path, value, optional);
            // Without these two the component takes the rest for old data and changes it.
            Write(kData + "hasSerializedData", FieldValue.Of(true));
            Write(kData + "serializedVersion", FieldValue.Of(kVersion));
            Write("animatedParameters", FieldValue.Of(false));
            Write(kInput + "advancedToggle", FieldValue.Of(true));
            Write(kInput + "collisionToggle", FieldValue.Of(collides));
            Write(kInput + "angleLimitToggle", FieldValue.Of(rig.Limits != null));
            Write(kInput + "angleLimitSoften", FieldValue.Of(rig.LimitSoften));
            Write(kInput + "ignoreRootMotion", FieldValue.Of(FollowOf(rig, context)));
            // No other system has a spring that stretches without end, or one like these.
            Write(kInput + "soften", FieldValue.Of(0f));
            Write(kInput + "rootStretch", FieldValue.Of(0f));
            WriteCurve(rig.Component, "stretch", new CurveParam(), context);
            Write(kInput + "blend", FieldValue.Of(1f), true);
            Write(kInput + "useBlend", FieldValue.Of(false), true);
            bool grabs = set.Used.InUse.ContainsKey(Feature.Grab) || context.Options.PhysBoneInteraction && kWithoutGrab.Contains(set.System);
            Write(kGrabLock, FieldValue.Of(!grabs), true);
            Write(kGrabStretch, FieldValue.Of(1f), true);
            context.Ops.SetEnabled(rig.Component, set.Enabled);
        }

        private static void WriteCurve(ObjectRef component, string name, CurveParam param, PlanContext context)
        {
            // It replaces a curve without keys by this one.
            var curve = param.Curve ?? AnimationCurve.Linear(0f, 1f, 1f, 1f);
            context.Ops.Set(component, kInput + name + ".value", FieldValue.Of(param.Value));
            context.Ops.Set(component, kInput + name + ".curveEnabled", FieldValue.Of(param.Curve != null));
            context.Ops.Set(component, kInput + name + ".curve", FieldValue.Of(curve));
        }

        /// <summary>What has to be right in the project and around the avatar for the result to work. The updater is <see cref="CheckScenes"/>.</summary>
        private void WarnOfProject(PlanContext context)
        {
            var root = context.Root;
            if (root.Root.GetComponentsInParent<MonoBehaviour>(true).Any(c => c && c.GetType().Name == "VRCAvatarDescriptor"))
                context.ReportOnce(new Issue(IssueLevel.Warning, "ypcNotOnVrchat", "VRChat removes {0} from avatars", Id));

            float rate = RateOf(context.Options), step = Time.fixedDeltaTime;
            if (Mathf.Abs(step * rate - 1f) > 0.01f)
                context.ReportOnce(new Issue(IssueLevel.Warning, "ypcStepRate", "Made for {0} steps per second, but this project uses {1}", rate, Mathf.Round(100f / Mathf.Max(step, 1e-4f)) / 100f) { Category = Category.Physics });
        }

        /// <summary>The updater, which the scene may get or lose at any time; a plan would keep what was true when it was made.</summary>
        public IReadOnlyList<Issue> CheckScenes(IEnumerable<SourceRoot> roots, ITypeFinder types)
        {
            // Basis does it by itself, and a file is not in any scene yet.
            var rig = TypeCheck.ToCreate(types, RigType);
            if (rig == null || IsBasis(rig) || !roots.Any(r => r != null && r.Kind != SourceKind.PrefabAsset)) return Array.Empty<Issue>();
            var updaters = types.Find(kUpdater);
            if (updaters.Count == 0 || updaters.Any(IsInScene)) return Array.Empty<Issue>();
            return new[] { new Issue(IssueLevel.Warning, "ypcNoUpdater", "Nothing in the scene updates {0}, so the bones will not move", Id) };
        }

        public IReadOnlyList<Component> AddToScenes(IEnumerable<SourceRoot> roots, ITypeFinder types)
        {
            var list = roots.ToList();
            if (CheckScenes(list, types).Count == 0) return Array.Empty<Component>();
            var scene = SceneTarget.SceneFor(list);
            if (!scene.IsValid() || !scene.isLoaded) return Array.Empty<Component>();
            // The package's own prefab, so that it is what its documents tell users to put in.
            var updater = types.Find(kUpdater)[0];
            GameObject prefab = null;
            foreach (string guid in AssetDatabase.FindAssets(kUpdaterObject + " t:Prefab"))
            {
                var found = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (found && found.GetComponentInChildren(updater, true)) prefab = found;
                if (prefab) break;
            }
            return new[] { SceneTarget.AddToScene(scene, kUpdaterObject, updater, prefab) };
        }

        /// <summary>A turned off updater does nothing, so it does not count.</summary>
        private static bool IsInScene(Type type)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                // Unity gives the components of a root that is turned off as well.
                if (scene.isLoaded && scene.GetRootGameObjects().Any(o => o.GetComponentsInChildren(type).Any(c => c && c.gameObject.activeInHierarchy && (!(c is Behaviour b) || b.enabled)))) return true;
            }
            return false;
        }

        #endregion
    }
}
