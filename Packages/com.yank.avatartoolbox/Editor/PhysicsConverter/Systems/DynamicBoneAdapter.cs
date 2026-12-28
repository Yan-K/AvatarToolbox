using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>How the Dynamic Bone components that are written take their steps.</summary>
    public enum DynamicBoneSteps
    {
        /// <summary>One step in every frame (its Default mode): smooth, but the movement changes a little with the frame rate.</summary>
        EveryFrame,
        /// <summary>A fixed number of steps per second (its Normal mode): the same at any frame rate, but frames without a step stand still.</summary>
        FixedRate,
    }

    /// <summary>
    /// Dynamic Bone. It has no assembly definition, so nothing here can refer to its types. This part reads; writing is in
    /// DynamicBoneAdapter.Plan.cs and the colliders are in DynamicBoneAdapter.Colliders.cs.
    /// </summary>
    public sealed partial class DynamicBoneAdapter : IMergingAdapter
    {
        private const string CurveSuffix = "Distrib";
        private const int kFixedStep = 0, kAnimatePhysics = 1, kUnscaledTime = 2, kEveryFrame = 3;
        // No gravity bends a bone this far, so a wider limit is none. The default is 128°.
        private const float kNoLimit = 120f;
        // Shorter segments have no direction.
        private const float kShortest = 1e-5f;

        private static readonly TypeSpec ChainType = new TypeSpec("DynamicBone")
        {
            Essential = new[] { "m_Root" },
            Expected = new[]
            {
                "m_UpdateRate", "m_Damping", "m_DampingDistrib", "m_Elasticity", "m_ElasticityDistrib", "m_Stiffness", "m_StiffnessDistrib",
                "m_Inert", "m_InertDistrib", "m_Radius", "m_RadiusDistrib", "m_EndLength", "m_EndOffset", "m_Gravity", "m_Force", "m_Colliders", "m_Exclusions",
            },
            Optional = new[]
            {
                "m_FreezeAxis", "m_DistantDisable", "m_ReferenceObject", "m_DistanceToObject", "m_UpdateMode", "m_Friction", "m_FrictionDistrib",
                "m_Roots", "m_BlendWeight", "m_Multithread",
            },
            NotSettings = new[] { "m_Root", "m_Roots" },
        };
        private static readonly TypeSpec ColliderType = new TypeSpec("DynamicBoneCollider")
        {
            Expected = new[] { "m_Direction", "m_Center", "m_Bound", "m_Radius", "m_Height" },
            Optional = new[] { "m_Radius2" },
        };
        private static readonly TypeSpec PlaneType = new TypeSpec("DynamicBonePlaneCollider") { Expected = new[] { "m_Direction", "m_Center", "m_Bound" } };

        public SystemId Id => SystemId.DynamicBone;
        public Category Category => Category.Physics;
        public string DisplayName => "Dynamic Bone";
        public IReadOnlyList<TypeSpec> Types { get; } = new[] { ChainType, ColliderType, PlaneType };

        // Planes came later than the rest, and everything else can be converted without them.
        public SystemStatus Check(ITypeFinder types) => TypeCheck.Status(types, Id, Types, spec => spec != PlaneType);

        public void Find(Component component, ScanContext context)
        {
            if (component.GetType().FullName == ChainType.FullName) context.Add(component);
        }

        public bool IsCollider(Component component) => component && (component.GetType().FullName == ColliderType.FullName || IsPlane(component));

        public void Retire(SourceItem item, OriginalMode mode, PlanContext context)
        {
            if (mode == OriginalMode.Delete) context.Ops.Remove(ObjectRef.To(item.Component));
            else context.Ops.SetEnabled(ObjectRef.To(item.Component), false);
        }

        public SourceModel Read(SourceItem item, ReadContext context)
        {
            var component = item.Component;
            var set = new ChainSet { System = Id, Host = component.gameObject, Enabled = ((Behaviour)component).enabled, FollowsAnimation = true, ResetOnDisable = true, BonesAsSpheres = true, Fork = ForkMode.Shift };
            using (var fields = context.Open(component, set.Used))
            {
                if (!ReadChains(fields, component.transform, set))
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcNoRoot", "No root is set, so it does nothing"));
                    return null;
                }
                if (set.Chains.Count == 0)
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                    return null;
                }
                foreach (var bone in set.Chains.SelectMany(chain => StoppedByEnds(chain, set.Exclusions.Select(e => e.parent)))) context.Report(ExcludedEnd(bone));

                ReadForces(fields, component.transform, set);
                ReadInertia(fields, component.transform, set);
                ReadRadius(fields, component.transform, set);
                ReadFriction(fields, set);
                ReadLimits(fields, set, ReadBlend(fields, set, context), context);
                foreach (var collider in fields.References<Component>("m_Colliders", Feature.Colliders).Distinct()) set.Colliders.AddRange(context.Colliders(collider));
                ReadDistance(fields, set);
                fields.Ignore("m_Multithread");
            }
            return set;
        }

        #region Fields

        /// <summary>A number or a switch. The free replacements of Dynamic Bone have floats where the real one has enums.</summary>
        private static int Whole(Fields fields, string path, int missing)
        {
            if (!fields.Has(path)) return missing;
            var value = fields.Raw(path);
            return value.Kind == ValueKind.Float ? Mathf.RoundToInt(value.Float) : value.Int;
        }

        /// <summary>The same the other way around: the value in the type that the field has.</summary>
        private static FieldValue Whole(Type type, string path, int value)
        {
            var field = type.GetField(path, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.FieldType;
            return field == typeof(float) ? FieldValue.Of((float)value) : field == typeof(bool) ? FieldValue.Of(value != 0) : FieldValue.OfEnum(value);
        }

        private static bool Has(Type type, string path) => TypeCheck.Missing(type, new[] { path }).Count == 0;

        private static CurveParam Param(Fields fields, string name, Feature feature, float? none = null, float factor = float.NaN) =>
            fields.Param(name, name + CurveSuffix, CurveAxis.Length, feature, none, factor);

        /// <summary>What counts at a bone. The curve comes first and then the range.</summary>
        private static float At(CurveParam param, BoneSample bone, float most = 1f) => Mathf.Clamp(param.At(bone.Axis.Length), 0f, most);

        private static IEnumerable<BoneSample> Segments(ChainSet set) => set.Chains.SelectMany(c => c.Bones).Where(b => !b.Anchored);

        /// <summary>Only the X axis counts for anything that has a size.</summary>
        private static float ScaleOf(Transform t) => Mathf.Abs(t.lossyScale.x);

        #endregion

        #region The chains

        /// <summary>False when no root is set. Unlike other systems it does not take its own object then.</summary>
        private static bool ReadChains(Fields fields, Transform own, ChainSet set)
        {
            set.RootField = fields.Reference<Transform>("m_Root", Feature.None);
            var roots = new List<Transform> { set.RootField };
            if (fields.Has("m_Roots")) roots.AddRange(fields.References<Transform>("m_Roots", Feature.None));
            set.Exclusions.AddRange(fields.References<Transform>("m_Exclusions", Feature.Exclusions).Where(e => e).Distinct());

            float length = fields.Float("m_EndLength", Feature.None);
            var offset = Vector3.zero;
            if (length > 0f) fields.Inactive("m_EndOffset");
            else offset = own.TransformDirection(fields.Vector("m_EndOffset", Feature.None));
            var rules = new WalkRules { Fork = ForkMode.Shift, Exclusions = set.Exclusions };
            if (length > 0f || offset != Vector3.zero) rules.End = (bone, parent) => EndOf(bone, parent, length, offset);

            bool any = false;
            foreach (var root in roots.Where(r => r).Distinct())
            {
                any = true;
                var chain = ChainWalk.Build(root, rules, set.ImpliedExclusions);
                if (chain.Bones.Exists(b => !b.Anchored)) set.Chains.Add(chain);
            }
            ChainWalk.FillAxes(set);
            if (set.Chains.Exists(c => c.Bones.Exists(b => !b.Bone))) set.Used.Add(Feature.EndBone, length > 0f ? "m_EndLength" : "m_EndOffset");
            return any;
        }

        /// <summary>In the bone's local space. The length goes on from the segment before in multiples of it; the offset is in world meters, whatever the scales are.</summary>
        private static Vector3? EndOf(Transform bone, Transform parent, float length, Vector3 offset)
        {
            var local = length > 0f && !parent ? new Vector3(length, 0f, 0f)
                : bone.InverseTransformVector(length > 0f ? (bone.position - parent.position) * length : offset);
            return bone.TransformVector(local).magnitude >= kShortest ? local : (Vector3?)null;
        }

        /// <summary>
        /// Bones that would turn, but don't in Dynamic Bone when an end is set: every excluded child adds an end to its parent as
        /// well, and a bone that leads to more than one point stands still.
        /// </summary>
        /// <param name="above">The parent of each thing that is excluded.</param>
        private static IEnumerable<Transform> StoppedByEnds(Chain chain, IEnumerable<Transform> above)
        {
            if (!chain.Bones.Exists(b => !b.Bone)) yield break;
            var excluded = above.Where(t => t).ToLookup(t => t);
            for (int i = 0; i < chain.Bones.Count; i++)
            {
                var bone = chain.Bones[i];
                if (!bone.Bone || !bone.Rotates) continue;
                int left = excluded[bone.Bone].Count();
                if (left > 0 && left + chain.Bones.Count(b => b.Parent == i && b.Bone) > 1) yield return bone.Bone;
            }
        }

        private static Issue ExcludedEnd(Transform bone) =>
            On(bone, new Issue(IssueLevel.Warning, "ypcExcludedEnd", "{0} has an ignored child and an end offset, which stops it from turning in Dynamic Bone", bone));

        private static Issue On(UnityEngine.Object o, Issue issue)
        {
            issue.Objects.Add(o);
            return issue;
        }

        #endregion

        #region Forces

        private static void ReadForces(Fields fields, Transform own, ChainSet set)
        {
            float rate = fields.Float("m_UpdateRate", Feature.None);
            int mode = Whole(fields, "m_UpdateMode", kFixedStep);
            if (mode == kAnimatePhysics || mode == kUnscaledTime) set.Used.Add(Feature.UpdateMode, "m_UpdateMode");
            bool fixedStep = rate > 0f && mode != kEveryFrame;
            set.NativeRate = fixedStep ? rate : 0f;
            // One step per frame follows the frame rate, so it has to be read for one.
            float hz = fixedStep ? rate : 60f, time = rate > 0f && !fixedStep ? rate / 60f : 1f;

            var elasticity = Param(fields, "m_Elasticity", Feature.Return, factor: hz == 60f ? time : float.NaN);
            var damping = Param(fields, "m_Damping", Feature.Keep);
            set.Params[ParamId.Return] = elasticity;
            set.Params[ParamId.Keep] = damping;

            var gravity = ReadForce(fields, "m_Gravity", set);
            var force = ReadForce(fields, "m_Force", set);
            if (gravity != Vector3.zero) set.Used.Add(Feature.GravityFalloff, "m_Gravity");
            if (gravity != Vector3.zero && force != Vector3.zero)
            {
                set.Used.Add(Feature.SecondGravity, "m_Gravity");
                set.Used.Add(Feature.SecondGravity, "m_Force");
            }

            float size = ScaleOf(own) * time;
            foreach (var bone in Segments(set))
            {
                var native = new Response(At(elasticity, bone) * time, 1f - At(damping, bone));
                var response = native.AtRate(hz, 60f);
                bone.Return = response.Return;
                bone.Keep = response.Keep;
                float share = StepShare(native, response, hz);
                if (gravity != Vector3.zero) bone.Gravity.Add(Pull(gravity, size, share, native, bone.Length, 1f, FalloffBasis.RootRotation));
                if (force != Vector3.zero) bone.Gravity.Add(Pull(force, size, share, native, bone.Length, 0f, FalloffBasis.None));
            }
        }

        private static Vector3 ReadForce(Fields fields, string name, ChainSet set)
        {
            var force = fields.Vector(name, Feature.Gravity, Vector3.zero);
            if (Mathf.Abs(force.x) + Mathf.Abs(force.z) > 1e-3f * Mathf.Abs(force.y)) set.Used.Add(Feature.GravityDirection, name);
            return force;
        }

        private static GravityPull Pull(Vector3 force, float size, float share, Response native, float length, float falloff, FalloffBasis basis)
        {
            float strength = force.magnitude, step = strength * size;
            return new GravityPull
            {
                Direction = strength > 0f ? force / strength : Vector3.down,
                SagDegrees = native.SagDegrees(step, length),
                Acceleration = 3600f * step * share,
                Falloff = falloff,
                Basis = basis,
            };
        }

        /// <summary>
        /// The movement that a steady force adds in a step of 1/60 s, over that in one of the source's own steps, so that it hangs
        /// the same. Without any way back there is no sag to go by, and it is the speed it falls at in the end that is kept.
        /// </summary>
        private static float StepShare(Response native, Response response, float hz)
        {
            if (hz == 60f) return 1f;
            if (native.Return >= 1e-4f) return response.Return * (1f - native.Return) / (native.Return * Mathf.Max(1f - response.Return, 1e-4f));
            return hz / 60f * (native.Keep < 1f ? (1f - response.Keep) / (1f - native.Keep) : hz / 60f);
        }

        private static void ReadInertia(Fields fields, Transform own, ChainSet set)
        {
            var inert = Param(fields, "m_Inert", Feature.Inertia, 0f, 1f);
            set.Params[ParamId.Follow] = inert;
            if (inert.Value == 0f) return;

            set.Inertias.Add(new InertiaFollow { Reference = own, Rotation = false });
            foreach (var chain in set.Chains)
            {
                // Following what the root is fixed to is written down the way stiffness works, whatever the system.
                bool holds = ChainFit.HoldOf(set, chain) >= 0;
                if (holds) inert.Factor = float.NaN;
                foreach (var bone in chain.Bones)
                    if (!bone.Anchored) bone.Follow = new[] { At(inert, bone) * (holds ? Mathf.Max(1f - bone.Keep, 1e-4f) : 1f) };
            }
        }

        #endregion

        #region Everything else

        private static void ReadRadius(Fields fields, Transform own, ChainSet set)
        {
            float scale = ScaleOf(own);
            var radius = Param(fields, "m_Radius", Feature.Radius, 0f, scale);
            set.Params[ParamId.Radius] = radius;
            foreach (var bone in set.Chains.SelectMany(c => c.Bones)) bone.Radius = At(radius, bone, float.MaxValue) * scale;
        }

        private static void ReadFriction(Fields fields, ChainSet set)
        {
            if (!fields.Has("m_Friction")) return;
            var friction = Param(fields, "m_Friction", Feature.Friction, 0f, 1f);
            set.Params[ParamId.Friction] = friction;
            set.Friction = Segments(set).Max(b => At(friction, b));
        }

        /// <summary>How much of the limits counts. At 0 it does not run at all.</summary>
        private static float ReadBlend(Fields fields, ChainSet set, ReadContext context)
        {
            if (!fields.Has("m_BlendWeight")) return 1f;
            float weight = Mathf.Clamp01(fields.Float("m_BlendWeight", Feature.BlendWeight, 1f));
            if (weight == 0f)
            {
                set.Enabled = false;
                context.Report(new Issue(IssueLevel.Warning, "ypcBlendZero", "The blend weight is 0, so it is off. Converted as disabled") { Feature = Feature.BlendWeight });
                return 1f;
            }
            if (weight < 1f) context.Report(new Issue(IssueLevel.Approximate, "ypcBlend", "The blend weight is baked into the angle limit") { Feature = Feature.BlendWeight });
            return weight;
        }

        private static void ReadLimits(Fields fields, ChainSet set, float blend, ReadContext context)
        {
            var stiffness = Param(fields, "m_Stiffness", Feature.None);
            int axis = Whole(fields, "m_FreezeAxis", 0);
            bool frozen = axis >= 1 && axis <= 3;
            foreach (var chain in set.Chains)
                foreach (var bone in chain.Bones)
                {
                    if (bone.Anchored) continue;
                    float angle = Shapes.StiffnessToAngle(Mathf.Lerp(1f, At(stiffness, bone), blend));
                    if (angle >= kNoLimit && !frozen) continue;

                    var parent = chain.Bones[bone.Parent];
                    var direction = DirectionOf(parent, bone);
                    bone.Limit = new AngleLimit
                    {
                        Shape = frozen ? LimitShape.Hinge : LimitShape.Cone,
                        MaxDegrees = angle < kNoLimit ? angle : 180f,
                        Frame = frozen ? HingeFrame(axis - 1, direction, out float tilt) : ConeFrame(direction, out tilt),
                        FollowsParent = false,
                    };
                    if (tilt > 3f) context.Report(On(parent.Bone, new Issue(IssueLevel.Approximate, "ypcHingeTilt", "{0} does not lie in the plane it is locked to", parent.Bone)));
                }
            if (Segments(set).All(b => b.Limit == null)) return;
            set.Used.Add(frozen ? Feature.LimitHinge : Feature.LimitCone, frozen ? "m_FreezeAxis" : "m_Stiffness");
        }

        /// <summary>Where a joint is, seen from its parent bone.</summary>
        private static Vector3 DirectionOf(BoneSample parent, BoneSample bone)
        {
            var direction = Quaternion.Inverse(parent.Bone.rotation) * (bone.Position - parent.Position);
            return bone.Length >= kShortest ? direction / direction.magnitude : Vector3.up;
        }

        private static Quaternion ConeFrame(Vector3 direction, out float tilt)
        {
            tilt = 0f;
            return Shapes.Turn(Vector3.up, direction);
        }

        /// <param name="tilt">How far the bone is out of the plane, in degrees.</param>
        private static Quaternion HingeFrame(int axis, Vector3 direction, out float tilt)
        {
            var x = Vector3.zero;
            x[axis] = 1f;
            float along = direction[axis];
            tilt = Mathf.Asin(Mathf.Clamp01(Mathf.Abs(along))) * Mathf.Rad2Deg;
            var y = direction - x * along;
            // Pointing along the axis it can't move at all, and any direction in the plane will do.
            if (y.magnitude < 1e-4f) y[(axis + 1) % 3] = 1f;
            y = (y - x * Vector3.Dot(x, y)).normalized;
            return Quaternion.LookRotation(Vector3.Cross(x, y), y);
        }

        private static void ReadDistance(Fields fields, ChainSet set)
        {
            if (Whole(fields, "m_DistantDisable", 0) == 0)
            {
                fields.Inactive("m_ReferenceObject", "m_DistanceToObject");
                return;
            }
            set.Used.Add(Feature.DistanceDisable, "m_DistantDisable");
            if (fields.Has("m_ReferenceObject")) fields.Reference<UnityEngine.Object>("m_ReferenceObject", Feature.DistanceDisable);
            if (fields.Has("m_DistanceToObject")) fields.Float("m_DistanceToObject", Feature.DistanceDisable);
        }

        #endregion
    }
}
