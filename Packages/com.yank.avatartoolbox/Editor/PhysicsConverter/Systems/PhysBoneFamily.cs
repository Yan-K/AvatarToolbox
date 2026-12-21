using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>The fields of PhysBone or ImitatedPhysics that make a segment move, with their curves applied. The numbers mean something else in each of the two.</summary>
    public struct PhysBoneForce
    {
        public float Pull;
        /// <summary>Momentum in Advanced mode.</summary>
        public float Spring;
        public float Stiffness;
        /// <summary>Positive = down.</summary>
        public float Gravity;
        public float Falloff;
    }

    /// <summary>What such fields do, in the terms of <see cref="BoneSample"/>.</summary>
    public struct PhysBoneMotion
    {
        public float Return, Keep;
        /// <summary>What stiffness adds: <see cref="BoneSample.Follow"/> of the inertia that <see cref="ChainFit.HoldOf"/> finds.</summary>
        public float Hold;
        /// <summary>The tangent of the sag, positive = down. Infinite where nothing pulls back.</summary>
        public float Gravity;
        public float Falloff;
        /// <summary>The same gravity in m/s².</summary>
        public float Acceleration;
    }

    /// <summary>
    /// What PhysBone and ImitatedPhysics have in common, which is nearly all: the fields, how a chain is walked, what the settings
    /// mean for other systems. This part reads; <see cref="Plan"/> is in PhysBoneFamily.Plan.cs and the colliders in
    /// PhysBoneFamily.Colliders.cs.
    /// </summary>
    public abstract partial class PhysBoneFamily : IPhysicsAdapter
    {
        // Gravity 1 would be infinitely strong. The real components stop here as well.
        private const float kMostGravity = 0.9982f;

        public abstract SystemId Id { get; }
        public Category Category => Category.Physics;
        public abstract string DisplayName { get; }
        public IReadOnlyList<TypeSpec> Types { get; }

        protected readonly TypeSpec ChainType, ColliderType;
        /// <summary>Where the fields are, by the names of PhysBone.</summary>
        protected readonly PhysBoneNames ChainNames, ColliderNames;

        protected PhysBoneFamily(TypeSpec chain, TypeSpec collider, PhysBoneNames chainNames = null, PhysBoneNames colliderNames = null)
        {
            ChainType = chain;
            ColliderType = collider;
            Types = new[] { chain, collider };
            ChainNames = chainNames ?? PhysBoneNames.PhysBone;
            ColliderNames = colliderNames ?? PhysBoneNames.PhysBone;
        }

        #region What differs

        /// <summary>The axis of the curves, but for the radius, which is the same in both.</summary>
        protected abstract CurveAxis SegmentAxis { get; }
        protected abstract CurveAxis ImmobileAxis { get; }
        protected abstract FalloffBasis Basis { get; }
        protected abstract IReadOnlyList<MirrorRule> ChainRules { get; }
        protected abstract IReadOnlyList<MirrorRule> ColliderRules { get; }

        /// <summary>What the fields do to a segment. <paramref name="simplified"/> and <paramref name="old"/>: the integration type, and version 1.0.</summary>
        public abstract PhysBoneMotion MotionOf(PhysBoneForce force, bool simplified, bool old, float length);
        /// <summary>The fields for version 1.1 in Advanced mode, which can do all of it. They can be out of their range.</summary>
        public abstract PhysBoneForce ForceOf(PhysBoneMotion motion);

        /// <summary>The frame of an angle limit that is not turned, for a bone in this direction: both in the local space of the parent bone.</summary>
        protected abstract Quaternion LimitBase(Vector3 direction);
        protected abstract Quaternion FromLimitRotation(Vector3 degrees);
        /// <summary>The reverse. Turning a cone around itself changes nothing, so it is left out for one.</summary>
        protected abstract Vector3 ToLimitRotation(Quaternion rotation, bool cone);

        /// <summary>The name of the field that counts as spring or momentum; the other one is marked as inactive.</summary>
        protected abstract string ReadSpringName(Fields fields, bool simplified);
        /// <summary>The names of the fields with the angles for this kind of limit, 0 for none; those without a use are marked as inactive. <paramref name="yaw"/> is null for a kind that has one angle.</summary>
        protected abstract void ReadLimitNames(Fields fields, int kind, out string main, out string yaw);
        protected abstract SourceStep StepOf(bool simplified, bool old, IEnumerable<PhysBoneForce> forces);
        protected abstract void ReadOwn(Fields fields, ChainSet set, bool collides);
        /// <summary>Collisions with other colliders than those in the list; <paramref name="allow"/> is 1 or 2.</summary>
        protected abstract GlobalCollision ReadFilter(Fields fields, int allow, Transform root);
        /// <summary>How many of the listed colliders work.</summary>
        protected abstract int MostColliders { get; }
        /// <summary>False when something else keeps the component from running at all; the reason has been reported.</summary>
        protected virtual bool Runs(Component component, Transform root, ReadContext context) => true;
        protected virtual bool IsLeftOver(Component component) => false;

        #endregion

        public SystemStatus Check(ITypeFinder types) => TypeCheck.Status(types, Id, Types);

        public void Find(Component component, ScanContext context)
        {
            if (component.GetType().FullName != ChainType.FullName || IsLeftOver(component)) return;
            var unsupported = TypeCheck.Unsupported(component.GetType(), ChainType);
            if (unsupported != null) context.Report(unsupported);
            else context.Add(component);
        }

        public bool IsCollider(Component component) => component && component.GetType().FullName == ColliderType.FullName && !IsLeftOver(component);

        public virtual void Retire(SourceItem item, OriginalMode mode, PlanContext context)
        {
            if (mode == OriginalMode.Delete) context.Ops.Remove(ObjectRef.To(item.Component));
            else context.Ops.SetEnabled(ObjectRef.To(item.Component), false);
        }

        public SourceModel Read(SourceItem item, ReadContext context)
        {
            var component = item.Component;
            var set = new ChainSet { System = Id, Host = component.gameObject, Enabled = ((Behaviour)component).enabled, Accumulates = true, Mirror = new Mirror(Mirror.PhysBone) };
            using (var fields = context.Open(component, set.Used))
            {
                set.RootField = fields.Reference<Transform>(ChainNames.Path("rootTransform"), Feature.None);
                var root = set.RootField ? set.RootField : component.transform;
                if (!Runs(component, root, context) || !ReadChain(fields, component, root, set, context)) return null;

                ReadForces(fields, set, root);
                ReadImmobile(fields, set, root);
                ReadLimits(fields, set);
                ReadStretch(fields, set);
                bool collides = ReadRadius(fields, set, root);
                ReadCollision(fields, set, root, collides, context);
                ReadGrab(fields, collides);
                ReadOwn(fields, set, collides);
                fields.Ignore("showGizmos", "boneOpacity", "limitOpacity");
                set.Mirror.Fill(fields, ChainRules);
            }
            return set;
        }

        #region The chain

        private bool ReadChain(Fields fields, Component component, Transform root, ChainSet set, ReadContext context)
        {
            foreach (var excluded in fields.References<Transform>(ChainNames.Path("ignoreTransforms"), Feature.Exclusions))
                if (excluded && !set.Exclusions.Contains(excluded)) set.Exclusions.Add(excluded);
            bool ignoresOthers = Has(fields, "ignoreOtherPhysBones") && fields.Bool(ChainNames.Path("ignoreOtherPhysBones"), Feature.IgnoreOthers, false);
            var end = fields.Vector(ChainNames.Path("endpointPosition"), Feature.EndBone, Vector3.zero);
            int fork = fields.Int(ChainNames.Path("multiChildType"), Feature.None);

            var others = ignoresOthers ? RootsOf(context).Where(r => r.Key != component).Select(r => r.Value).ToList() : null;
            set.Fork = fork == 1 ? ForkMode.First : fork == 2 ? ForkMode.Average : ForkMode.Ignore;
            var chain = ChainWalk.Build(root, new WalkRules
            {
                Fork = set.Fork,
                Exclusions = set.Exclusions,
                Skip = others != null ? others.Contains : (Func<Transform, bool>)null,
                End = end != Vector3.zero ? (bone, parent) => end : (Func<Transform, Transform, Vector3?>)null,
            }, set.ImpliedExclusions);
            set.Chains.Add(chain);
            ChainWalk.FillAxes(set);

            if (fork != 0 && Forks(chain).Any()) set.Used.Add(Feature.MultiChild, ChainNames.Path("multiChildType"));
            if (chain.Bones.Exists(b => !b.Anchored)) return true;
            context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
            return false;
        }

        /// <summary>The bones with several children in the chain.</summary>
        private static IEnumerable<Transform> Forks(Chain chain) =>
            chain.Bones.Where(b => b.Parent >= 0).GroupBy(b => b.Parent).Where(children => children.Count() > 1).Select(children => chain.Bones[children.Key].Bone);

        /// <summary>The root of every component of this system under the source, with those that are turned off.</summary>
        protected IReadOnlyDictionary<Component, Transform> RootsOf(ReadContext context) => context.Shared((Id, "roots", context.Root.Root), () =>
        {
            var roots = new Dictionary<Component, Transform>();
            foreach (var component in context.Components(ChainType.FullName))
                if (!IsLeftOver(component)) roots.Add(component, RootOf(component));
            return roots;
        });

        protected Transform RootOf(Component component)
        {
            using (var fields = new SerializedObject(component))
            {
                var root = fields.FindProperty(ChainNames.Path("rootTransform"))?.objectReferenceValue as Transform;
                return root ? root : component.transform;
            }
        }

        #endregion

        #region Forces

        /// <summary>Whether the system has the field, by the name of PhysBone.</summary>
        protected bool Has(Fields fields, string name)
        {
            string path = ChainNames.Path(name);
            return path != null && fields.Has(path);
        }

        /// <summary>A number with its curve, by the name of PhysBone or one of the system's own. A curve that is switched off counts as none.</summary>
        private CurveParam Param(Fields fields, string name, CurveAxis axis, Feature feature, float? none = null, float factor = float.NaN) =>
            Param(fields, ChainNames.Curve(name), axis, feature, none, factor);

        private static CurveParam Param(Fields fields, CurveSlot slot, CurveAxis axis, Feature feature, float? none = null, float factor = float.NaN)
        {
            if (slot.Use == null || fields.Bool(slot.Use, Feature.None)) return fields.Param(slot.Value, slot.Curve, axis, feature, none, factor);
            fields.Inactive(slot.Curve);
            return fields.Param(slot.Value, null, axis, feature, none, factor);
        }

        /// <summary>Numbers with their curves that do nothing in the mode the component is in.</summary>
        protected void InactiveNumbers(Fields fields, params string[] names)
        {
            foreach (string name in names) InactiveSlot(fields, ChainNames.Curve(name));
        }

        private static void InactiveSlot(Fields fields, CurveSlot slot)
        {
            if (slot.Value != null) fields.Inactive(slot.Value);
            fields.Inactive(slot.Curve);
            if (slot.Use != null) fields.Inactive(slot.Use);
        }

        /// <summary>Plain fields that do nothing in the mode the component is in, by the names of PhysBone.</summary>
        protected void InactiveFields(Fields fields, params string[] names) =>
            fields.Inactive(names.Select(ChainNames.Path).Where(path => path != null).ToArray());

        /// <summary>A field that is a choice of 0 (off), 1 (on) and 2 (only for some) in PhysBone; 0 when the system has none.</summary>
        protected int Choice(Fields fields, string name, Feature feature)
        {
            string path = ChainNames.Path(name);
            if (path == null) return 0;
            return ChainNames.IsSwitch(name) ? fields.Bool(path, feature, false) ? 1 : 0 : fields.Int(path, feature, 0);
        }

        /// <summary>What counts at a bone.</summary>
        private static float At(CurveParam param, BoneSample bone, float least, float most) => Mathf.Clamp(param.At(bone.Axis.At(param.Axis)), least, most);

        private static IEnumerable<BoneSample> Segments(ChainSet set) => set.Chains[0].Bones.Where(b => !b.Anchored);

        private void ReadForces(Fields fields, ChainSet set, Transform root)
        {
            bool old = IsOld(fields), simplified = fields.Int(ChainNames.Path("integrationType"), Feature.None) == 0;
            var pull = Param(fields, "pull", SegmentAxis, Feature.Return);
            var spring = Param(fields, ReadSpringName(fields, simplified), SegmentAxis, Feature.Keep);
            var gravity = Param(fields, "gravity", SegmentAxis, Feature.Gravity, 0f);
            CurveParam stiffness = null, falloff = null;
            // Still stored with its default of 0.2.
            if (simplified) InactiveNumbers(fields, "stiffness");
            else stiffness = Param(fields, "stiffness", SegmentAxis, Feature.Stiffness, 0f);
            if (gravity.Value == 0f) InactiveNumbers(fields, "gravityFalloff");
            else falloff = Param(fields, "gravityFalloff", SegmentAxis, Feature.GravityFalloff, 0f);

            set.Params[ParamId.Return] = pull;
            set.Params[ParamId.Keep] = spring;
            set.Params[ParamId.Gravity] = gravity;
            if (stiffness != null) set.Params[ParamId.Stiffness] = stiffness;
            if (falloff != null) set.Params[ParamId.GravityFalloff] = falloff;

            var forces = new List<PhysBoneForce>();
            bool holds = stiffness != null && stiffness.Value != 0f;
            if (holds) set.Inertias.Add(new InertiaFollow { Reference = ChainFit.AnchorOf(root), Rotation = false });
            foreach (var bone in Segments(set))
            {
                var force = new PhysBoneForce
                {
                    Pull = At(pull, bone, 0f, 1f),
                    Spring = At(spring, bone, 0f, 1f),
                    Stiffness = stiffness != null ? At(stiffness, bone, 0f, 1f) : 0f,
                    Gravity = At(gravity, bone, -1f, 1f),
                    Falloff = falloff != null ? At(falloff, bone, 0f, 1f) : 0f,
                };
                forces.Add(force);
                var motion = MotionOf(force, simplified, old, bone.Length);
                bone.Return = motion.Return;
                bone.Keep = motion.Keep;
                if (holds) bone.Follow = new[] { motion.Hold };
                if (force.Gravity != 0f)
                    bone.Gravity.Add(new GravityPull
                    {
                        Direction = force.Gravity > 0f ? Vector3.down : Vector3.up,
                        SagDegrees = Mathf.Min(Mathf.Atan(Mathf.Abs(motion.Gravity)) * Mathf.Rad2Deg, 90f),
                        Acceleration = Mathf.Abs(motion.Acceleration),
                        Falloff = motion.Falloff,
                        Basis = BasisOf(old),
                    });
            }
            set.Step = StepOf(simplified, old, forces);
        }

        protected virtual FalloffBasis BasisOf(bool old) => Basis;

        /// <summary>Version 1.0, whose gravity is a movement and which can't stretch.</summary>
        private bool IsOld(Fields fields) => fields.Int(ChainNames.Path("version"), Feature.None) == 0;

        /// <summary>w of gravity in version 1.1, where it turns the rest direction this much of the way down.</summary>
        protected static float TangentOf(float gravity)
        {
            float size = Mathf.Min(Mathf.Abs(gravity), kMostGravity);
            return Mathf.Sign(gravity) * size / (1f - size);
        }

        /// <summary>Gravity in version 1.0, where it is a movement.</summary>
        protected static float MovementOf(float gravity) => Mathf.Clamp(gravity, -kMostGravity, kMostGravity);

        /// <summary>The falloff of 1.1 is a share of the gravity field, the one of the model a share of w.</summary>
        protected static float FalloffOf(float gravity, float falloff)
        {
            float size = Mathf.Min(Mathf.Abs(gravity), kMostGravity);
            return falloff / (1f - size + size * falloff);
        }

        /// <summary>Gravity and falloff of 1.1 for w and the falloff of the model.</summary>
        protected static void SetGravity(ref PhysBoneForce force, PhysBoneMotion motion)
        {
            float size = Mathf.Abs(motion.Gravity);
            force.Gravity = motion.Gravity / (1f + size);
            force.Falloff = motion.Falloff / (1f + size * (1f - motion.Falloff));
        }

        /// <summary>In m/s², for a w that is measured against <paramref name="ret"/>.</summary>
        protected static float AccelerationOf(float gravity, float ret, float length) => 3600f * gravity * ret * length / Mathf.Max(1f - ret, 1e-4f);

        private void ReadImmobile(Fields fields, ChainSet set, Transform root)
        {
            var immobile = Param(fields, "immobile", ImmobileAxis, Feature.Inertia, 0f, 1f);
            if (immobile.Value == 0f)
            {
                InactiveFields(fields, "immobileType");
                return;
            }
            bool world = fields.Int(ChainNames.Path("immobileType"), Feature.None) == 1;
            set.Params[ParamId.Follow] = immobile;
            set.Inertias.Add(new InertiaFollow { Reference = world ? null : ChainFit.AnchorOf(root), Rotation = !world });
            foreach (var bone in Segments(set)) bone.Follow = bone.Follow.Append(At(immobile, bone, 0f, 1f)).ToArray();
        }

        #endregion

        #region Limits

        private void ReadLimits(Fields fields, ChainSet set)
        {
            int kind = fields.Int(ChainNames.Path("limitType"), Feature.None);
            ReadLimitNames(fields, kind, out string mainName, out string yawName);
            string vector = ChainNames.LimitRotation;
            if (mainName == null)
            {
                if (vector != null) fields.Inactive(vector);
                for (int i = 0; i < 3; i++) InactiveSlot(fields, ChainNames.LimitAngle(i));
                return;
            }

            var main = Param(fields, mainName, SegmentAxis, Feature.None, null, 1f);
            var yaw = yawName != null ? Param(fields, yawName, SegmentAxis, Feature.None, null, 1f) : null;
            set.Params[ParamId.LimitMain] = main;
            if (yaw != null) set.Params[ParamId.LimitYaw] = yaw;
            var degrees = vector != null ? fields.Vector(vector, Feature.None, Vector3.zero) : Vector3.zero;
            var rotation = new CurveParam[3];
            for (int i = 0; i < 3; i++)
            {
                var slot = ChainNames.LimitAngle(i);
                if (vector == null)
                {
                    rotation[i] = Param(fields, slot, SegmentAxis, Feature.None);
                    degrees[i] = rotation[i].Value;
                }
                else
                {
                    var curve = fields.Curve(slot.Curve, Feature.None);
                    rotation[i] = new CurveParam { Value = degrees[i], Curve = curve, Axis = curve != null ? SegmentAxis : CurveAxis.None };
                }
                set.Params[ParamId.LimitRotationX + i] = rotation[i];
            }

            var shape = (LimitShape)kind;
            foreach (var bone in Segments(set))
            {
                float most = At(main, bone, 0f, 180f);
                // A cone this wide is no limit.
                if (shape == LimitShape.Cone && most >= 180f) continue;
                var turn = new Vector3(At(rotation[0], bone, -360f, 360f), At(rotation[1], bone, -360f, 360f), At(rotation[2], bone, -360f, 360f));
                bone.Limit = new AngleLimit
                {
                    Shape = shape,
                    MaxDegrees = most,
                    MaxYawDegrees = yaw != null ? At(yaw, bone, 0f, 180f) : 0f,
                    Frame = LimitBase(RestDirection(set, set.Chains[0], bone)) * FromLimitRotation(turn),
                };
            }
            if (Segments(set).All(b => b.Limit == null)) return;
            set.Used.Add(shape == LimitShape.Cone ? Feature.LimitCone : shape == LimitShape.Hinge ? Feature.LimitHinge : Feature.LimitPolar, ChainNames.Curve(mainName).Value);
            for (int i = 0; i < 3; i++)
                if (degrees[i] != 0f) set.Used.Add(Feature.LimitRotation, vector ?? ChainNames.LimitAngle(i).Value);
        }

        /// <summary>Where a joint is, seen from its parent bone. A bone that turns to the average of its children has one direction for all of them.</summary>
        private static Vector3 RestDirection(ChainSet set, Chain chain, BoneSample bone)
        {
            var parent = chain.Bones[bone.Parent];
            var target = bone.Position;
            if (set.Fork == ForkMode.Average)
            {
                var sum = Vector3.zero;
                int count = 0;
                foreach (var child in chain.Bones)
                {
                    if (child.Parent != bone.Parent) continue;
                    sum += child.Position;
                    count++;
                }
                target = sum / count;
            }
            var direction = Quaternion.Inverse(parent.Bone.rotation) * (target - parent.Position);
            return direction.magnitude > 1e-6f ? direction / direction.magnitude : Vector3.up;
        }

        #endregion

        #region Everything else

        private void ReadStretch(Fields fields, ChainSet set)
        {
            if (!CanStretch(fields))
            {
                InactiveNumbers(fields, "maxStretch", "maxSquish", "stretchMotion");
                return;
            }
            var stretch = Param(fields, "maxStretch", SegmentAxis, Feature.Stretch, 0f, 1f);
            var squish = Param(fields, "maxSquish", SegmentAxis, Feature.Squish, 0f, 1f);
            CurveParam motion = null;
            // It did not exist in 1.0.
            if (IsOld(fields)) InactiveNumbers(fields, "stretchMotion");
            else
            {
                // Without any room to stretch it says nothing, but it is kept for the way back.
                bool used = stretch.Value != 0f || squish.Value != 0f;
                motion = Param(fields, "stretchMotion", SegmentAxis, used ? Feature.StretchMotion : Feature.None, 0f, 1f);
                set.Params[ParamId.StretchMotion] = motion;
            }
            set.Params[ParamId.MaxStretch] = stretch;
            set.Params[ParamId.MaxSquish] = squish;
            if (stretch.Value == 0f && squish.Value == 0f && (motion == null || motion.Value == 0f)) return;
            foreach (var bone in Segments(set))
                bone.Stretch = new Stretch
                {
                    MaxStretch = At(stretch, bone, 0f, float.MaxValue),
                    MaxSquish = At(squish, bone, 0f, 1f),
                    Motion = motion != null ? At(motion, bone, 0f, 1f) : 0f,
                };
        }

        protected virtual bool CanStretch(Fields fields) => true;

        /// <summary>False when no bone has a radius. Then nothing collides and nothing can be grabbed, whatever the other settings say.</summary>
        private bool ReadRadius(Fields fields, ChainSet set, Transform root)
        {
            float scale = Shapes.MaxScale(root);
            var radius = Param(fields, "radius", CurveAxis.JointIndex, Feature.Radius, 0f, scale);
            set.Params[ParamId.Radius] = radius;
            foreach (var bone in set.Chains[0].Bones) bone.Radius = At(radius, bone, 0f, float.MaxValue) * scale;
            return set.Chains[0].Bones.Exists(b => b.Radius > 0f);
        }

        private void ReadCollision(Fields fields, ChainSet set, Transform root, bool collides, ReadContext context)
        {
            if (!collides)
            {
                InactiveFields(fields, "allowCollision", "colliders");
                ReadFilter(fields, 0, root);
                return;
            }
            set.GlobalCollision = ReadFilter(fields, Choice(fields, "allowCollision", Feature.GlobalCollision), root);

            int listed = 0;
            foreach (var collider in fields.References<Component>(ChainNames.Path("colliders"), Feature.Colliders))
            {
                if (!collider) continue;
                if (++listed > MostColliders)
                {
                    context.Report(new Issue(IssueLevel.Warning, "ypcTooManyColliders", "Only the first 32 colliders work"));
                    break;
                }
                set.Colliders.AddRange(context.Colliders(collider));
            }
        }

        private void ReadGrab(Fields fields, bool collides)
        {
            bool grabs = collides && Choice(fields, "allowGrabbing", Feature.Grab) != 0 | Choice(fields, "allowPosing", Feature.Pose) != 0;
            if (!collides) InactiveFields(fields, "allowGrabbing", "allowPosing");
            if (grabs)
            {
                fields.Float(ChainNames.Path("grabMovement"), Feature.GrabTuning);
                if (Has(fields, "snapToHand")) fields.Bool(ChainNames.Path("snapToHand"), Feature.GrabTuning, false);
            }
            else InactiveFields(fields, "grabMovement", "snapToHand");
        }

        #endregion
    }
}
