using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>ImitatedPhysics, which takes the settings of PhysBone and moves nearly like it.</summary>
    public sealed class ImitatedPhysicsAdapter : PhysBoneFamily
    {
        private const string kLeftOver = "Imitated Physics Collider Bindings";
        // It eases into the pull, and more so in version 1.0 with Simplified.
        private const float kEase = 0.83f, kEaseOldSimplified = 1.48f;

        public ImitatedPhysicsAdapter() : base(
            new TypeSpec("ImitatedPhysics")
            {
                Required = new[]
                {
                    "version", "integrationType", "rootTransform", "ignoreTransforms", "ignoreOtherPhysBones", "endpointPosition", "multiChildType", "immobileType",
                    "limitType", "limitRotation", "limitRotationXCurve", "limitRotationYCurve", "limitRotationZCurve", "allowCollision", "colliders",
                    "collisionFilter", "avatarCollisionFilter", "allowGrabbing", "allowPosing", "grabMovement", "snapToHand", "pull", "pullCurve", "spring",
                    "springCurve", "momentum", "momentumCurve", "stiffness", "stiffnessCurve", "gravity", "gravityCurve", "gravityFalloff",
                    "gravityFalloffCurve", "immobile", "immobileCurve", "radius", "radiusCurve", "maxAngle", "maxAngleCurve", "maxPitch", "maxPitchCurve",
                    "maxYaw", "maxYawCurve", "maxStretch", "maxStretchCurve", "maxSquish", "maxSquishCurve", "stretchMotion", "stretchMotionCurve",
                },
            },
            new TypeSpec("ImitatedPhysicsCollider")
            {
                Required = new[] { "rootTransform", "shapeType", "radius", "height", "position", "rotation", "insideBounds", "bonesAsSphere", "isAvatar" },
            }) { }

        public override SystemId Id => SystemId.ImitatedPhysics;
        public override string DisplayName => "ImitatedPhysics";

        protected override CurveAxis SegmentAxis => CurveAxis.JointIndex;
        protected override CurveAxis ImmobileAxis => CurveAxis.ParentJoint;
        protected override FalloffBasis Basis => FalloffBasis.Bone;
        protected override FalloffBasis BasisOf(bool old) => old ? FalloffBasis.BoneTotal : FalloffBasis.Bone;
        protected override int MostColliders => int.MaxValue;

        private static readonly System.Func<System.Func<string, FieldValue>, bool> kPolar = other => other("limitType").Int == (int)LimitShape.Polar;
        // "Other" lets nobody grab there.
        private static FieldValue WithoutFilter(FieldValue permission) => FieldValue.OfEnum(permission.Int == 2 ? 1 : permission.Int);

        protected override IReadOnlyList<MirrorRule> ChainRules { get; } = new[]
        {
            new MirrorRule("endpointPosition", "endpointPosition"),
            new MirrorRule("multiChildType", "multiChildType"),
            new MirrorRule("ignoreOtherPhysBones", "ignoreOtherPhysBones"),
            new MirrorRule("immobileType", "immobileType"),
            new MirrorRule("immobile", "immobile", "immobileCurve"),
            new MirrorRule("limitType", "limitType"),
            new MirrorRule("maxAngleX", "maxPitch", "maxPitchCurve", readWhen: kPolar),
            new MirrorRule("maxAngleX", "maxAngle", "maxAngleCurve"),
            new MirrorRule("maxAngleZ", "maxYaw", "maxYawCurve"),
            // Version 1.0 never stretches.
            new MirrorRule("maxStretch", "maxStretch", "maxStretchCurve", readWhen: other => other("version").Int != 0),
            new MirrorRule("maxSquish", "maxSquish", "maxSquishCurve", readWhen: other => other("version").Int != 0),
            new MirrorRule("radius", "radius", "radiusCurve", true),
            new MirrorRule("allowCollision", "allowCollision"),
            new MirrorRule("allowGrabbing", "allowGrabbing", write: WithoutFilter),
            new MirrorRule("allowPosing", "allowPosing", write: WithoutFilter),
            new MirrorRule("grabMovement", "grabMovement"),
            new MirrorRule("snapToHand", "snapToHand"),
        };

        protected override IReadOnlyList<MirrorRule> ColliderRules { get; } = new[]
        {
            new MirrorRule("shapeType", "shapeType"),
            new MirrorRule("radius", "radius"),
            new MirrorRule("height", "height"),
            new MirrorRule("position", "position"),
            new MirrorRule("rotation", "rotation", read: v => FieldValue.Of(Quaternion.Euler(v.Vector3)), write: v => Degrees(v.Quaternion)),
            new MirrorRule("insideBounds", "insideBounds"),
            new MirrorRule("bonesAsSpheres", "bonesAsSphere"),
        };

        private static FieldValue Degrees(Quaternion rotation) => FieldValue.Of(Signed(rotation.eulerAngles));
        private static Vector3 Signed(Vector3 degrees) => new Vector3(Mathf.DeltaAngle(0f, degrees.x), Mathf.DeltaAngle(0f, degrees.y), Mathf.DeltaAngle(0f, degrees.z));

        #region Forces

        public override PhysBoneMotion MotionOf(PhysBoneForce force, bool simplified, bool old, float length)
        {
            float pull = force.Pull, spring = force.Spring, stiffness = simplified ? 0f : force.Stiffness, ease = old && simplified ? kEaseOldSimplified : kEase;
            // The springier, the slower it goes back.
            if (simplified && spring > 0.2f) pull *= Mathf.Lerp(Mathf.Max(0.04f, 1f - 1.43f * (spring * spring * spring - 0.008f)), 1f, force.Pull * force.Pull);
            if (old) stiffness *= 1f - 2f * Mathf.Max(0f, stiffness - 0.2f) * (1f - stiffness);

            float pulled = 1f - Mathf.Pow(1f - pull, ease);
            var motion = new PhysBoneMotion
            {
                Return = pulled,
                Keep = simplified ? Mathf.Min(spring * (0.8f + 0.25f * spring), MostSpring) : (1f - stiffness) * Mathf.Min(spring, MostSpring),
                Hold = stiffness,
            };
            if (force.Gravity == 0f) return motion;
            if (old)
            {
                float moved = MovementOf(force.Gravity);
                motion.Gravity = moved / pull;
                motion.Falloff = force.Falloff;
                motion.Acceleration = 3600f * moved * length * (pull < 1e-6f ? ease : pulled / pull) / Mathf.Max(1f - pulled, 1e-4f);
            }
            else
            {
                motion.Gravity = TangentOf(force.Gravity);
                motion.Falloff = FalloffOf(force.Gravity, force.Falloff);
                motion.Return = ChainFit.FromFixedLength(pulled, motion.Gravity, motion.Falloff);
                motion.Acceleration = AccelerationOf(motion.Gravity, motion.Return, length);
            }
            return motion;
        }

        public override PhysBoneForce ForceOf(PhysBoneMotion motion)
        {
            float ret = ChainFit.ToFixedLength(motion.Return, motion.Gravity, motion.Falloff);
            var force = new PhysBoneForce
            {
                Stiffness = motion.Hold,
                Pull = 1f - Mathf.Pow(1f - Mathf.Min(ret, 0.9999f), 1f / kEase),
                Spring = motion.Hold < 1f ? motion.Keep / (1f - motion.Hold) : 0f,
            };
            SetGravity(ref force, motion);
            return force;
        }

        protected override string ReadSpringName(Fields fields, bool simplified)
        {
            string idle = simplified ? "momentum" : "spring";
            fields.Inactive(idle, idle + "Curve");
            return simplified ? "spring" : "momentum";
        }

        protected override IReadOnlyList<string> SpringNames { get; } = new[] { "momentum", "spring" };
        protected override float MostSpring => 0.96f;
        protected override SourceStep StepOf(bool simplified, bool old, IEnumerable<PhysBoneForce> forces) => old ? SourceStep.Force : SourceStep.FixedLength;
        protected override bool CanStretch(Fields fields) => fields.Int("version", Feature.None) != 0;

        #endregion

        #region Limits

        /// <summary>Its Z axis is the one of the parent bone, as near as it gets, or the X axis for a bone along Z.</summary>
        protected override Quaternion LimitBase(Vector3 direction)
        {
            var forward = Vector3.forward - direction * direction.z;
            if (forward.magnitude < 1e-3f) forward = Vector3.right - direction * direction.x;
            return Quaternion.LookRotation(forward / forward.magnitude, direction);
        }

        protected override Quaternion FromLimitRotation(Vector3 degrees) => Quaternion.Euler(degrees);

        protected override Vector3 ToLimitRotation(Quaternion rotation, bool cone)
        {
            if (!cone) return Signed(rotation.eulerAngles);
            var middle = rotation * Vector3.up;
            return new Vector3(Mathf.Atan2(middle.z, middle.y), 0f, -Mathf.Asin(Mathf.Clamp(middle.x, -1f, 1f))) * Mathf.Rad2Deg;
        }

        protected override void ReadLimitNames(Fields fields, int kind, out string main, out string yaw)
        {
            bool polar = kind == (int)LimitShape.Polar;
            main = kind == 0 ? null : polar ? "maxPitch" : "maxAngle";
            yaw = polar ? "maxYaw" : null;
            foreach (string name in new[] { "maxAngle", "maxPitch", "maxYaw" })
                if (name != main && name != yaw) fields.Inactive(name, name + "Curve");
        }

        protected override void WriteLimitAngles(Sheet sheet, CurveParam main, CurveParam yaw)
        {
            sheet.Write("maxAngle", main, "maxAngleX");
            sheet.Write("maxPitch", main, "maxAngleX");
            sheet.Write("maxYaw", yaw, "maxAngleZ");
        }

        #endregion

        #region Collision and the rest

        protected override GlobalCollision ReadFilter(Fields fields, int allow, Transform root)
        {
            const string contents = "collisionFilter", players = "avatarCollisionFilter";
            if (allow != 2)
            {
                fields.Inactive(contents, players);
                return allow != 0 ? new GlobalCollision() : null;
            }
            // Only one of the two is looked at, and of the contents only whether avatars are among them.
            if (root.GetComponentInParent<Animator>(true))
            {
                fields.Inactive(contents);
                int who = fields.Int(players, Feature.CollisionFilter, 3);
                return new GlobalCollision { Filtered = true, Self = (who & 1) != 0, Others = (who & 2) != 0 };
            }
            fields.Inactive(players);
            return (fields.Int(contents, Feature.None) & 2) != 0 ? new GlobalCollision() : null;
        }

        protected override void ReadOwn(Fields fields, ChainSet set, bool collides) => set.FollowsAnimation = true;

        protected override void WriteFilter(Sheet sheet, GlobalCollision collision)
        {
            bool filtered = collision != null && collision.Filtered;
            sheet.Write("avatarCollisionFilter", FieldValue.OfEnum(filtered ? (collision.Self ? 1 : 0) + (collision.Others ? 2 : 0) : 3));
            sheet.Write("collisionFilter", FieldValue.OfEnum(7));
            // The kinds of content, and who may grab, can't be chosen.
            if (!sheet.Set.Used.InUse.TryGetValue(Feature.CollisionFilter, out var paths) || paths.TrueForAll(p => p == "collisionFilter.allowSelf" || p == "collisionFilter.allowOthers"))
                sheet.Context.Handled(Feature.CollisionFilter);
        }

        protected override void WriteOwn(Sheet sheet)
        {
            var context = sheet.Context;
            if (sheet.IsFamily && sheet.Collides && (IsFiltered("allowGrabbing") || IsFiltered("allowPosing")))
                sheet.Report(IssueLevel.Approximate, "ypcGrabOther", "Grabbing only for some players becomes grabbing for everyone", Feature.None);
            if (!sheet.Chain.Root.parent)
                sheet.Report(IssueLevel.Warning, "ypcNoParent", "{0} has no parent, so moving it does not swing the bones", Feature.None, sheet.Chain.Root);

            var animated = sheet.Chain.Bones.Where(b => b.Bone && b.Rotates && context.Animations.Has(b.Bone.gameObject, typeof(Transform))).Select(b => b.Bone).ToList();
            if (animated.Count > 0)
            {
                var issue = new Issue(IssueLevel.Warning, "ypcAnimatedBone", "{0} is animated. The animation can replace the result", animated[0]);
                issue.Objects.AddRange(animated);
                context.Report(issue);
                if (!sheet.Set.FollowsAnimation) sheet.Report(IssueLevel.Approximate, "ypcFollowsAnimation", "The bones are animated, and {0} always follows the animation", Feature.None, Id);
            }
            context.ReportOnce(new Issue(IssueLevel.Note, "ypcPlayModeOnly", "{0} works in Play Mode only", Id));

            bool IsFiltered(string permission) => sheet.Set.Mirror.Values.TryGetValue(permission, out var value) && value.Int == 2;
        }

        /// <summary>Branches that are fixed to a bone do not take over how far it has turned here, so what moves further down hangs differently.</summary>
        protected override IEnumerable<Transform> ForksThatDiffer(Chain chain, ForkMode fork)
        {
            if (fork != ForkMode.First) return base.ForksThatDiffer(chain, fork);
            var bones = chain.Bones;
            return bones.Where(b => !b.Anchored && bones[b.Parent].Anchored && bones[b.Parent].Parent >= 0).Select(b => bones[bones[b.Parent].Parent].Bone).Distinct();
        }

        // Only the first one on a root runs, whatever the others are set to.
        protected override bool CanAdd(SourceItem item, Chain chain, PlanContext context)
        {
            bool taken = context.Existing.Any(other => other.Component && RootsIn(other).Contains(chain.Root))
                || context.Items.TakeWhile(other => other != item).Any(other => RootsIn(other).Contains(chain.Root))
                || ((ChainSet)item.Model).Chains.TakeWhile(other => other != chain).Any(other => other.Root == chain.Root);
            if (taken) context.Report(SameRoot(chain.Root));
            return !taken;
        }

        private static IEnumerable<Transform> RootsIn(SourceItem item) => item.Model is ChainSet set ? set.Chains.Select(c => c.Root) : item.System == SystemId.ImitatedPhysics ? new[] { RootOf(item.Component) } : Enumerable.Empty<Transform>();

        protected override bool Runs(Component component, Transform root, ReadContext context)
        {
            var same = RootsOf(context).Where(r => r.Value == root).Select(r => r.Key).ToList();
            var first = same.Find(c => IsOn(c, context.Root.Root.transform));
            if (component == (first ? first : same[0])) return true;
            context.Report(SameRoot(root));
            return false;
        }

        // The source itself can be off, and in a prefab file nothing is active.
        private static bool IsOn(Component component, Transform top)
        {
            if (!((Behaviour)component).enabled) return false;
            for (var t = component.transform; t && t != top; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        private static Issue SameRoot(Transform root) => new Issue(IssueLevel.Error, "ypcSameRoot", "Only one ImitatedPhysics works on {0}", root);

        /// <summary>Copies that its own converter keeps of what it has replaced.</summary>
        protected override bool IsLeftOver(Component component)
        {
            for (var t = component.transform; t; t = t.parent)
                if (t.name == kLeftOver && !t.gameObject.activeSelf) return true;
            return false;
        }

        #endregion

        #region Colliders

        protected override string SpheresOnlyName => "bonesAsSphere";
        protected override Quaternion ReadRotation(Fields fields) => Quaternion.Euler(fields.Vector("rotation", Feature.None));
        protected override FieldValue RotationField(Quaternion rotation) => Degrees(rotation);

        protected override void Measure(Transform bone, Quaternion rotation, ColliderShape shape, out Vector3 axis, out float along, out float around)
        {
            var up = bone.TransformVector(rotation * Vector3.up);
            along = up.magnitude;
            around = Mathf.Max(bone.TransformVector(rotation * Vector3.right).magnitude, bone.TransformVector(rotation * Vector3.forward).magnitude);
            if (shape == ColliderShape.Sphere) around = Mathf.Max(around, along);
            axis = shape == ColliderShape.Plane ? bone.worldToLocalMatrix.transpose.MultiplyVector(rotation * Vector3.up).normalized : up.normalized;
        }

        protected override Quaternion Aim(Transform bone, ColliderShape shape, Vector3 axis)
        {
            var local = shape == ColliderShape.Plane ? bone.localToWorldMatrix.transpose.MultiplyVector(axis) : bone.InverseTransformVector(axis);
            return Shapes.Turn(Vector3.up, local.normalized);
        }

        protected override GlobalCollision ReadGlobal(Fields fields, FeatureLog log) => fields.Bool("isAvatar", Feature.GlobalCollision, false) ? new GlobalCollision() : null;

        protected override void WriteGlobal(ColliderSpec collider, ObjectRef component, PlanContext context)
        {
            context.Ops.Set(component, "isAvatar", FieldValue.Of(collider.Global != null));
            context.Handled(Feature.GlobalCollision);
        }

        #endregion
    }
}
