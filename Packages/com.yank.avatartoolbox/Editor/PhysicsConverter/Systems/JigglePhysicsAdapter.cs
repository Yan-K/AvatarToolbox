using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// JigglePhysics from version 15.0.9, and the copy of it that comes with Basis: the same type with a few fields more. This part
    /// reads; writing is in JigglePhysicsAdapter.Plan.cs and JigglePhysicsAdapter.Nesting.cs, the colliders are in
    /// JigglePhysicsAdapter.Colliders.cs.
    /// </summary>
    public sealed partial class JigglePhysicsAdapter : IPhysicsAdapter, ISceneCheck
    {
        private const string kData = "jiggleRigData.", kInput = kData + "jiggleTreeInputParameters.", kColliders = kData + "jiggleColliders", kExcluded = kData + "excludedTransforms";
        private static readonly string[] kCurves = { "stiffness", "angleLimit", "stretch", "drag", "airDrag", "gravity", "collisionRadius" };
        private const string kGrabLock = kData + "lockFromGrabbing", kGrabStretch = kData + "maxGrabStretch";
        private const string kVersion = "v0.0.2";
        /// <summary>The steps per second that the values were most likely made for: Unity's default, and that of Basis.</summary>
        private const float kUsualRate = 50f;
        /// <summary>Bones nearer than this to the one before them become one point with it, in meters.</summary>
        private const float kMerged = 0.001f;

        private static readonly string[] kCurved = { "stiffness", "angleLimit", "stretch", "drag", "airDrag", "gravity", "collisionRadius" };

        private static readonly TypeSpec RigType = new TypeSpec("GatorDragonGames.JigglePhysics.JiggleRig")
        {
            Essential = new[] { kData + "rootBone" },
            Expected = new[] { "animatedParameters" }
                .Concat(new[]
                {
                    "hasSerializedData", "serializedVersion", "excludeRoot", "excludedTransforms", "transformCachedData.[].restLocalPosition",
                    "jiggleColliders.[].transform", "jiggleColliders.[].collider.type", "jiggleColliders.[].collider.radius",
                    "jiggleColliders.[].collider.height", "jiggleColliders.[].collider.capsuleAxis",
                }.Select(name => kData + name))
                .Concat(new[] { "advancedToggle", "collisionToggle", "angleLimitToggle", "soften", "angleLimitSoften", "rootStretch", "ignoreRootMotion" }.Select(name => kInput + name))
                .Concat(kCurved.SelectMany(name => new[] { kInput + name + ".value", kInput + name + ".curveEnabled", kInput + name + ".curve" }))
                .ToArray(),
            // The first two are missing in Basis, and the others are only there.
            Optional = new[] { kInput + "blend", kInput + "useBlend", kGrabLock, kGrabStretch, kColliders + ".[].collider.localOffset" },
            NotSettings = new[] { kData + "rootBone", kData + "hasSerializedData", kData + "transformCachedData", "animatedParameters" },
        };
        /// <summary>A collider that hits every chain in the scene. Only for reading: Basis takes it off avatars.</summary>
        private static readonly TypeSpec SceneColliderType = new TypeSpec("GatorDragonGames.JigglePhysics.JiggleColliderExample")
        {
            Expected = new[] { "jiggleCollider.transform", "jiggleCollider.collider.type", "jiggleCollider.collider.radius", "jiggleCollider.collider.height", "jiggleCollider.collider.capsuleAxis" },
            Optional = new[] { "jiggleCollider.collider.localOffset" },
        };

        public SystemId Id => SystemId.JigglePhysics;
        public Category Category => Category.Physics;
        public string DisplayName => "JigglePhysics";
        public IReadOnlyList<TypeSpec> Types { get; } = new[] { RigType, SceneColliderType };

        public SystemStatus Check(ITypeFinder types) => TypeCheck.Status(types, Id, Types, spec => spec == RigType);

        public void Find(Component component, ScanContext context)
        {
            if (component.GetType().FullName == RigType.FullName) context.Add(component);
        }

        public bool IsCollider(Component component) => component && component.GetType().FullName == SceneColliderType.FullName;

        private const string kPackage = "com.gator-dragon-games.jigglephysics";
        private static readonly Dictionary<Type, bool> s_worldRadii = new Dictionary<Type, bool>();

        /// <summary>
        /// Whether the radii of this type are in world units, as before version 15; since then they are multiplied with the mean
        /// scale of the bone. Only a copy from the package manager tells its version.
        /// </summary>
        private static bool WorldRadii(Type type)
        {
            if (type == null) return false;
            if (!s_worldRadii.TryGetValue(type, out bool world))
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(type.Assembly);
                world = package != null && package.name == kPackage && int.TryParse(package.version.Split('.')[0], out int major) && major < 15;
                s_worldRadii.Add(type, world);
            }
            return world;
        }

        private static float RadiusScale(Transform bone, bool world) => world ? 1f : MeanScale(bone);

        public void Retire(SourceItem item, OriginalMode mode, PlanContext context)
        {
            if (mode == OriginalMode.Delete) context.Ops.Remove(ObjectRef.To(item.Component));
            else context.Ops.SetEnabled(ObjectRef.To(item.Component), false);
        }

        public SourceModel Read(SourceItem item, ReadContext context)
        {
            var component = item.Component;
            var set = new ChainSet
            {
                System = Id, Host = component.gameObject, Enabled = ((Behaviour)component).enabled, Fork = ForkMode.Average, Accumulates = true, FollowsAnimation = true,
                ResetOnDisable = true, NativeRate = kUsualRate, Step = SourceStep.Force,
            };
            using (var fields = context.Open(component, set.Used))
            {
                var rigs = RigsIn(context);
                var own = rigs.First(r => r.Component == component);
                set.RootField = fields.Reference<Transform>(kData + "rootBone", Feature.None);
                if (!set.RootField)
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcNoRoot", "No root is set, so it does nothing"));
                    return null;
                }
                if (own.IsOn && rigs.TakeWhile(r => r != own).Any(r => r.IsOn && r.Root == own.Root))
                {
                    context.Report(About(own.Root, new Issue(IssueLevel.Error, "ypcRootTaken", "Only one JigglePhysics works on {0}", own.Root)));
                    return null;
                }
                if (!ReadChains(fields, set, rigs, context))
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                    return null;
                }

                fields.Ignore(kData + "hasSerializedData", kData + "transformCachedData", "animatedParameters");
                // Before version 15 there was nothing to update.
                if (fields.Text(kData + "serializedVersion", Feature.None) != kVersion && !WorldRadii(component.GetType()))
                    context.Report(new Issue(IssueLevel.Warning, "ypcOldData", "Saved by an older version. Select it once to update it, then rescan"));
                var outermost = OutermostOf(own, rigs, out bool moves);
                if (!moves)
                {
                    outermost = own;
                    set.Enabled = false;
                    context.Report(About(own.Root, new Issue(IssueLevel.Warning, "ypcUnderIgnored", "{0} is under a bone that another chain ignores, so it does not move", own.Root)));
                }
                ReadParameters(fields, set, own, outermost, context);
                ReadBlend(fields, set, context);
                ReadGrab(fields, set);
            }
            return set;
        }

        private static Issue About(UnityEngine.Object o, Issue issue)
        {
            issue.Objects.Add(o);
            return issue;
        }

        #region The other components

        /// <summary>What matters of a component for those above and below it.</summary>
        private sealed class ReadRig
        {
            public Component Component;
            public Transform Root;
            public HashSet<Transform> Excluded;
            public bool IsOn;
        }

        /// <summary>All under the source that have a root, in the order of the hierarchy.</summary>
        private IReadOnlyList<ReadRig> RigsIn(ReadContext context) => context.Shared((Id, "rigs", context.Root.Root), () =>
        {
            var rigs = new List<ReadRig>();
            foreach (var component in context.Components(RigType.FullName))
                using (var fields = new SerializedObject(component))
                {
                    var rig = new ReadRig { Component = component, Root = fields.FindProperty(kData + "rootBone")?.objectReferenceValue as Transform, Excluded = new HashSet<Transform>() };
                    rig.IsOn = rig.Root && ((Behaviour)component).enabled && IsActive(component.transform, context.Root);
                    var excluded = fields.FindProperty(kExcluded);
                    for (int i = 0; excluded != null && i < excluded.arraySize; i++)
                        if (excluded.GetArrayElementAtIndex(i).objectReferenceValue is Transform t && t) rig.Excluded.Add(t);
                    rigs.Add(rig);
                }
            return rigs;
        });

        // Not activeInHierarchy: nothing in a file is, nor in an avatar that is turned off as a whole.
        private static bool IsActive(Transform t, SourceRoot root)
        {
            for (; t && t != root.Root.transform; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        /// <summary>
        /// A component whose root is a bone of another one is simulated as a part of that. Gives the one at the top, which is the
        /// component itself when there is none above it. When one of them leaves out the bones that the next one is on, nothing
        /// moves from there on, and it gives that one.
        /// </summary>
        private static ReadRig OutermostOf(ReadRig rig, IReadOnlyList<ReadRig> rigs, out bool moves)
        {
            moves = true;
            var passed = new List<Transform> { rig.Root };
            for (var t = rig.Root.parent; t && moves; t = t.parent)
            {
                var above = rigs.FirstOrDefault(r => r.IsOn && r.Root == t);
                if (above != null)
                {
                    rig = above;
                    moves = !passed.Exists(above.Excluded.Contains);
                    passed.Clear();
                }
                passed.Add(t);
            }
            return rig;
        }

        #endregion

        #region The chains

        private bool ReadChains(Fields fields, ChainSet set, IReadOnlyList<ReadRig> rigs, ReadContext context)
        {
            var root = set.RootField;
            set.Exclusions.AddRange(fields.References<Transform>(kExcluded, Feature.Exclusions).Where(t => t).Distinct());
            var others = new HashSet<Transform>(rigs.Where(r => r.Root && r.Root != root).Select(r => r.Root));
            var skinned = SkinnedIn(context);
            var rules = new WalkRules
            {
                Fork = ForkMode.Average,
                Exclusions = set.Exclusions,
                Skip = others.Contains,
                End = (bone, _) => IsVisible(bone, skinned) ? bone.InverseTransformPoint(bone.position + OwnEnd(bone, root)) : (Vector3?)null,
            };

            if (fields.Bool(kData + "excludeRoot", Feature.MultiChild, false))
            {
                // The root stands still and its children are fixed to it, so each of them is a chain of its own.
                foreach (Transform child in root)
                {
                    if (set.Exclusions.Contains(child)) continue;
                    if (ChainWalk.HelperOf(child) == HelperKind.Collider || others.Contains(child)) set.ImpliedExclusions.Add(child);
                    else set.Chains.Add(ChainWalk.Build(child, rules, set.ImpliedExclusions));
                }
                set.Chains.RemoveAll(c => c.Bones.TrueForAll(b => b.Anchored));
            }
            else
            {
                var chain = ChainWalk.Build(root, rules, set.ImpliedExclusions);
                if (chain.Bones.Count > 1) set.Chains.Add(chain);
                if (chain.Bones.Count == 2 && !chain.Bones[1].Bone)
                    context.Report(About(root, new Issue(IssueLevel.Approximate, "ypcUprightBone", "A single bone always swung around the upright direction")));
            }
            ChainWalk.FillAxes(set);
            return set.Chains.Count > 0;
        }

        /// <summary>Where the end is that the component adds to every last bone, seen from that bone: as far as it is from the one before it.</summary>
        private static Vector3 OwnEnd(Transform bone, Transform root)
        {
            if (bone == root) return Vector3.up * 0.25f;
            for (var t = bone; t != root && t.parent; t = t.parent)
            {
                var along = t.position - t.parent.position;
                if (along.magnitude >= kMerged) return along;
            }
            return bone.up * 0.1f;
        }

        /// <summary>The bones of all skinned meshes under the source.</summary>
        private HashSet<Transform> SkinnedIn(ReadContext context) => context.Shared((Id, "skinned", context.Root.Root), () =>
            BonesOf(context.Components(typeof(SkinnedMeshRenderer).FullName).Cast<SkinnedMeshRenderer>()));

        private static HashSet<Transform> BonesOf(IEnumerable<SkinnedMeshRenderer> meshes) => new HashSet<Transform>(meshes.SelectMany(m => m.bones).Where(b => b));

        /// <summary>Whether anyone can tell that it turns. An object that only marks the end of a chain has nothing on or under it.</summary>
        private static bool IsVisible(Transform bone, HashSet<Transform> skinned) => bone.childCount > 0 || bone.GetComponents<Component>().Length > 1 || skinned.Contains(bone);

        /// <summary>
        /// The longest way from the root to an end, in meters. What the component excludes doesn't count, but what belongs to other
        /// components below it does. <paramref name="ends"/>: places under a bone that are not in the hierarchy yet.
        /// </summary>
        private static float LengthFrom(Transform root, HashSet<Transform> excluded, ILookup<Transform, Vector3> ends = null)
        {
            float Longest(Transform t)
            {
                float longest = 0f;
                foreach (Transform child in t)
                    if (!excluded.Contains(child)) longest = Mathf.Max(longest, Vector3.Distance(t.position, child.position) + Longest(child));
                if (ends != null)
                    foreach (var end in ends[t]) longest = Mathf.Max(longest, Vector3.Distance(t.position, end));
                return longest;
            }
            return Mathf.Max(Longest(root), 0.001f);
        }

        #endregion

        #region The parameters

        /// <summary>One of the fields with a curve, which multiplies it along the length.</summary>
        private static CurveParam Param(Fields fields, string name, Feature feature, float? none = null)
        {
            string path = kInput + name;
            bool curved = fields.Bool(path + ".curveEnabled", Feature.None);
            if (!curved) fields.Inactive(path + ".curve");
            return fields.Param(path + ".value", curved ? path + ".curve" : null, CurveAxis.Length, feature, none);
        }

        private static void Inactive(Fields fields, params string[] names)
        {
            foreach (string name in names) fields.Inactive(kInput + name);
        }

        /// <summary>A joint and the one before it, with how far along the whole component they are, 0–1.</summary>
        private struct Segment
        {
            public BoneSample Bone, Parent;
            public float At, ParentAt;
            /// <summary>The length from the fixed joint to the parent, in meters.</summary>
            public float Before;
        }

        private static List<Segment> SegmentsOf(ChainSet set)
        {
            float longest = LengthFrom(set.RootField, new HashSet<Transform>(set.Exclusions));
            var segments = new List<Segment>();
            foreach (var chain in set.Chains)
            {
                float start = Vector3.Distance(set.RootField.position, chain.Root.position);
                var reach = new float[chain.Bones.Count];
                for (int i = 1; i < reach.Length; i++)
                {
                    var bone = chain.Bones[i];
                    float before = reach[bone.Parent];
                    reach[i] = before + bone.Length;
                    segments.Add(new Segment { Bone = bone, Parent = chain.Bones[bone.Parent], Before = before, At = Place(reach[i]), ParentAt = Place(before) });
                }
                float Place(float length) => Mathf.Clamp01((start + length) / longest);
            }
            return segments;
        }

        private void ReadParameters(Fields fields, ChainSet set, ReadRig own, ReadRig outermost, ReadContext context)
        {
            bool advanced = fields.Bool(kInput + "advancedToggle", Feature.None);
            if (!advanced) Inactive(fields, "stretch", "soften", "rootStretch", "ignoreRootMotion");
            else
            {
                Param(fields, "stretch", Feature.Stretch, 0f);
                // Only the joint at the root can move that way, and not when it is fixed.
                if (set.Chains[0].Root != set.RootField) Inactive(fields, "rootStretch");
                else if (fields.Float(kInput + "rootStretch", Feature.RootMotion, 0f) > 0f)
                    context.Report(new Issue(IssueLevel.Lost, "ypcRootSpring", "The root could also move. Only the turning is converted") { Feature = Feature.RootMotion });
            }
            // The values of a segment are those at its parent joint, but for the radius.
            var segments = SegmentsOf(set);
            ReadForces(fields, set, segments, advanced, context);
            ReadLimits(fields, segments);
            ReadCollision(fields, set, segments, advanced, own, outermost, context);
        }

        private static void ReadForces(Fields fields, ChainSet set, List<Segment> segments, bool advanced, ReadContext context)
        {
            float soften = advanced ? Mathf.Clamp01(fields.Float(kInput + "soften", Feature.Soften, 0f)) : 0f;
            float ignore = advanced ? Mathf.Clamp01(fields.Float(kInput + "ignoreRootMotion", Feature.Inertia, 0f)) : 0f;
            var stiffness = Param(fields, "stiffness", Feature.Return);
            var drag = Param(fields, "drag", Feature.Keep);
            var airDrag = Param(fields, "airDrag", Feature.None);
            var gravity = Param(fields, "gravity", Feature.None);

            bool falls = false, differ = false, follows = false;
            foreach (var segment in segments)
            {
                var bone = segment.Bone;
                var force = new JiggleForce
                {
                    Stiffness = Mathf.Clamp01(stiffness.At(segment.ParentAt)),
                    Drag = Mathf.Clamp01(drag.At(segment.ParentAt)),
                    AirDrag = Mathf.Clamp01(airDrag.At(segment.ParentAt)),
                    Gravity = gravity.At(segment.ParentAt),
                };
                var motion = JiggleMath.MotionOf(force, soften, ignore, segment.Before, bone.Length, kUsualRate);
                bone.Return = motion.Return;
                bone.Keep = motion.Keep;
                // Following the root is written down the way stiffness works, whatever the system.
                bone.Follow = new[] { motion.Follow * Mathf.Max(1f - motion.Keep, 1e-4f) };
                follows |= motion.Follow > 0f;
                differ |= Mathf.Abs(force.AirDrag - force.Drag) > 1e-4f;
                if (motion.Acceleration == 0f) continue;
                falls = true;
                bone.Gravity.Add(new GravityPull { Direction = force.Gravity < 0f ? Vector3.up : Vector3.down, SagDegrees = motion.SagDegrees, Acceleration = motion.Acceleration });
            }
            if (falls) set.Used.Add(Feature.Gravity, kInput + "gravity.value");
            if (follows) set.Inertias.Add(new InertiaFollow { Reference = ChainFit.AnchorOf(set.Chains[0].Root), Rotation = false });
            else foreach (var segment in segments) segment.Bone.Follow = Array.Empty<float>();

            if (soften > 0f) context.Report(new Issue(IssueLevel.Approximate, "ypcSoften", "The pull was weaker near the rest pose. Uses one strength") { Feature = Feature.Soften });
            if (!differ) return;
            set.Used.Add(Feature.AirDrag, kInput + "airDrag.value");
            context.Report(new Issue(IssueLevel.Approximate, "ypcAirDrag", "Drag and Air Drag are different. Uses values in between") { Feature = Feature.AirDrag });
        }

        private static void ReadLimits(Fields fields, List<Segment> segments)
        {
            if (!fields.Bool(kInput + "angleLimitToggle", Feature.LimitCone, false))
            {
                Inactive(fields, "angleLimit", "angleLimitSoften");
                return;
            }
            var angle = Param(fields, "angleLimit", Feature.None);
            float hardness = 1f - 0.5f * Mathf.Clamp01(fields.Float(kInput + "angleLimitSoften", Feature.SoftLimit, 0f));
            foreach (var segment in segments)
                segment.Bone.Limit = new AngleLimit
                {
                    Shape = LimitShape.Cone,
                    MaxDegrees = Mathf.Clamp01(angle.At(segment.ParentAt)) * 90f,
                    Frame = Shapes.Turn(Vector3.up, DirectionOf(segment.Parent, segment.Bone)),
                    Hardness = hardness,
                };
        }

        /// <summary>Where a joint is, seen from the bone before it.</summary>
        private static Vector3 DirectionOf(BoneSample parent, BoneSample bone)
        {
            var direction = Quaternion.Inverse(parent.Bone.rotation) * (bone.Position - parent.Position);
            return direction.magnitude >= 1e-6f ? direction / direction.magnitude : Vector3.up;
        }

        private void ReadCollision(Fields fields, ChainSet set, List<Segment> segments, bool advanced, ReadRig own, ReadRig outermost, ReadContext context)
        {
            if (outermost != own) context.Report(About(outermost.Root, new Issue(IssueLevel.Approximate, "ypcSeparated", "It was simulated together with the chain on {0}", outermost.Root)));

            bool collides = false, world = WorldRadii(own.Component.GetType());
            if (!advanced || !fields.Bool(kInput + "collisionToggle", Feature.None))
            {
                fields.Inactive(kInput + "collisionToggle");
                Inactive(fields, "collisionRadius");
            }
            else
            {
                var radius = Param(fields, "collisionRadius", Feature.Radius, 0f);
                void Read(BoneSample bone, float at)
                {
                    if (!bone.Bone) return;
                    bone.Radius = Mathf.Max(radius.At(at), 0f) * RadiusScale(bone.Bone, world);
                    collides |= bone.Radius > 0f;
                }
                foreach (var segment in segments)
                {
                    if (segment.Parent.Parent < 0) Read(segment.Parent, segment.ParentAt);
                    Read(segment.Bone, segment.At);
                }
            }

            if (!collides)
            {
                fields.Inactive(kColliders);
                return;
            }
            if (outermost == own) set.Colliders.AddRange(ReadList(fields, world, context));
            else
            {
                // Only the list of the one at the top does anything.
                fields.Inactive(kColliders);
                using (var others = context.Open(outermost.Component, new FeatureLog())) set.Colliders.AddRange(ReadList(others, WorldRadii(outermost.Component.GetType()), context));
            }
            foreach (var collider in context.Components(SceneColliderType.FullName)) set.Colliders.AddRange(context.Colliders(collider));
            if (set.Colliders.Count > 0) set.Used.Add(Feature.Colliders, kColliders);
            // In Basis the hands and feet of players hit every chain, and there is no switch for it.
            if (fields.Has(kGrabLock)) set.GlobalCollision = new GlobalCollision();
        }

        private static void ReadBlend(Fields fields, ChainSet set, ReadContext context)
        {
            if (!fields.Has(kInput + "useBlend") || !fields.Bool(kInput + "useBlend", Feature.None)) Inactive(fields, "blend");
            else if (fields.Float(kInput + "blend", Feature.BlendWeight, 1f) <= 0f)
            {
                set.Enabled = false;
                context.Report(new Issue(IssueLevel.Warning, "ypcBlendZero", "The blend weight is 0, so it is off. Converted as disabled") { Feature = Feature.BlendWeight });
            }
        }

        private static void ReadGrab(Fields fields, ChainSet set)
        {
            if (!fields.Has(kGrabLock)) return;
            bool locked = fields.Bool(kGrabLock, Feature.None);
            if (!locked) set.Used.Add(Feature.Grab, kGrabLock);
            if (!fields.Has(kGrabStretch)) return;
            float stretch = fields.Float(kGrabStretch, Feature.None);
            // 0 counts as 1 there.
            if (!locked && stretch != 0f && stretch != 1f) set.Used.Add(Feature.GrabTuning, kGrabStretch);
        }

        #endregion
    }
}
