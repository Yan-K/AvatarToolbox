using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>The PhysBones of VRChat.</summary>
    public sealed class PhysBoneAdapter : PhysBoneRules
    {
        private const string kChain = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone", kCollider = "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider";
        private const int kMostBones = 256;

        public PhysBoneAdapter() : base(
            new TypeSpec(kChain)
            {
                Essential = new[] { "rootTransform" },
                Expected = new[]
                {
                    "version", "integrationType", "ignoreTransforms", "endpointPosition", "multiChildType", "immobileType", "limitType",
                    "limitRotation", "limitRotationXCurve", "limitRotationYCurve", "limitRotationZCurve", "allowCollision", "colliders", "allowGrabbing",
                    "allowPosing", "grabMovement", "isAnimated", "parameter", "pull", "pullCurve", "spring", "springCurve", "stiffness", "stiffnessCurve",
                    "gravity", "gravityCurve", "gravityFalloff", "gravityFalloffCurve", "immobile", "immobileCurve", "radius", "radiusCurve",
                    "maxAngleX", "maxAngleXCurve", "maxAngleZ", "maxAngleZCurve", "maxStretch", "maxStretchCurve", "maxSquish", "maxSquishCurve",
                    "stretchMotion", "stretchMotionCurve",
                },
                Optional = new[]
                {
                    "collisionFilter.allowSelf", "collisionFilter.allowOthers", "grabFilter.allowSelf", "grabFilter.allowOthers", "poseFilter.allowSelf",
                    "poseFilter.allowOthers", "snapToHand", "resetWhenDisabled", "ignoreOtherPhysBones", "collisionFilter.contentTypes",
                    "grabFilter.contentTypes", "poseFilter.contentTypes",
                },
                NotSettings = new[]
                {
                    "rootTransform", "showGizmos", "boneOpacity", "limitOpacity", "foldout_transforms", "foldout_forces", "foldout_collision", "foldout_stretchsquish",
                    "foldout_limits", "foldout_grabpose", "foldout_options", "foldout_gizmos",
                },
            },
            new TypeSpec(kCollider)
            {
                Expected = new[] { "rootTransform", "shapeType", "insideBounds", "radius", "height", "position", "rotation", "bonesAsSpheres" },
                Optional = new[] { "globalCollisionFlags", "globalCollision", "globalCollisionAllowSelf", "globalCollisionAllowOthers", "globalIgnoredPhysBones" },
            }) { }

        public override SystemId Id => SystemId.PhysBone;
        public override string DisplayName => "PhysBone";

        protected override int MostColliders => 32;

        protected override IReadOnlyList<MirrorRule> ChainRules { get; } = new[]
        {
            new MirrorRule("endpointPosition", "endpointPosition"),
            new MirrorRule("multiChildType", "multiChildType"),
            new MirrorRule("ignoreOtherPhysBones", "ignoreOtherPhysBones"),
            new MirrorRule("immobileType", "immobileType"),
            new MirrorRule("immobile", "immobile", "immobileCurve", axis: CurveAxis.BoneIndex),
            new MirrorRule("limitType", "limitType"),
            new MirrorRule("maxAngleX", "maxAngleX", "maxAngleXCurve", axis: CurveAxis.BoneIndex),
            // The range of the field ends at 90.
            new MirrorRule("maxAngleZ", "maxAngleZ", "maxAngleZCurve", write: v => FieldValue.Of(Mathf.Min(v.Float, 90f)), axis: CurveAxis.BoneIndex),
            new MirrorRule("maxStretch", "maxStretch", "maxStretchCurve", axis: CurveAxis.BoneIndex),
            new MirrorRule("maxSquish", "maxSquish", "maxSquishCurve", axis: CurveAxis.BoneIndex),
            new MirrorRule("radius", "radius", "radiusCurve", true),
            new MirrorRule("allowCollision", "allowCollision"),
            new MirrorRule("allowGrabbing", "allowGrabbing"),
            new MirrorRule("allowPosing", "allowPosing"),
            new MirrorRule("grabMovement", "grabMovement"),
            new MirrorRule("snapToHand", "snapToHand"),
            new MirrorRule("version", "version", group: ForceGroup),
            new MirrorRule("integrationType", "integrationType", group: ForceGroup),
            new MirrorRule("pull", "pull", "pullCurve", axis: CurveAxis.BoneIndex, group: ForceGroup),
            new MirrorRule("spring", "spring", "springCurve", axis: CurveAxis.BoneIndex, group: ForceGroup),
            new MirrorRule("stiffness", "stiffness", "stiffnessCurve", axis: CurveAxis.BoneIndex, group: ForceGroup),
            new MirrorRule("gravity", "gravity", "gravityCurve", axis: CurveAxis.BoneIndex, group: ForceGroup),
            new MirrorRule("gravityFalloff", "gravityFalloff", "gravityFalloffCurve", axis: CurveAxis.BoneIndex, group: ForceGroup),
        };

        protected override IReadOnlyList<MirrorRule> ColliderRules { get; } = new[]
        {
            new MirrorRule("shapeType", "shapeType"),
            new MirrorRule("radius", "radius"),
            new MirrorRule("height", "height"),
            new MirrorRule("position", "position"),
            new MirrorRule("rotation", "rotation"),
            new MirrorRule("insideBounds", "insideBounds"),
            new MirrorRule("bonesAsSpheres", "bonesAsSpheres"),
        };

        #region Forces

        protected override string ReadSpringName(Fields fields, bool simplified) => "spring";
        protected override IReadOnlyList<string> SpringNames { get; } = new[] { "spring" };

        #endregion

        #region Limits

        protected override void ReadLimitNames(Fields fields, int kind, out string main, out string yaw)
        {
            main = kind != 0 ? "maxAngleX" : null;
            yaw = kind == (int)LimitShape.Polar ? "maxAngleZ" : null;
            if (main == null) InactiveNumbers(fields, "maxAngleX");
            if (yaw == null) InactiveNumbers(fields, "maxAngleZ");
        }

        protected override float MostYaw(AngleLimit limit) => Mathf.Min(base.MostYaw(limit), 90f);

        protected override void WriteLimitAngles(Sheet sheet, CurveParam main, CurveParam yaw)
        {
            sheet.Write("maxAngleX", main);
            sheet.Write("maxAngleZ", yaw);
            float widest = sheet.Segments.Where(b => b.Limit != null).Select(b => base.MostYaw(b.Limit)).DefaultIfEmpty().Max();
            sheet.ReportRange("maxAngleZ", widest, Mathf.Min(widest, 90f));
        }

        #endregion

        #region Collision and the rest

        protected override GlobalCollision ReadFilter(Fields fields, int allow, Transform root)
        {
            const string self = "collisionFilter.allowSelf", others = "collisionFilter.allowOthers", contents = "collisionFilter.contentTypes";
            if (allow != 2 || !fields.Has(self))
            {
                fields.Inactive(self, others, contents);
                return allow != 0 ? new GlobalCollision() : null;
            }
            if (fields.Has(contents)) fields.Int(contents, Feature.CollisionFilter, -1);
            return new GlobalCollision { Filtered = true, Self = fields.Bool(self, Feature.CollisionFilter, true), Others = fields.Bool(others, Feature.CollisionFilter, true) };
        }

        protected override void ReadOwn(Fields fields, ChainSet set, bool collides)
        {
            set.FollowsAnimation = fields.Bool("isAnimated", Feature.AnimatedRest, false);
            if (fields.Has("resetWhenDisabled")) set.ResetOnDisable = fields.Bool("resetWhenDisabled", Feature.ResetOnDisable, false);
            string parameter = fields.Text("parameter", Feature.Parameters);
            if (parameter.Length > 0) set.Parameter = parameter;
            ReadPermission(fields, "allowGrabbing", "grabFilter", collides);
            ReadPermission(fields, "allowPosing", "poseFilter", collides);
            fields.Ignore("foldout_transforms", "foldout_forces", "foldout_collision", "foldout_stretchsquish", "foldout_limits", "foldout_grabpose", "foldout_options", "foldout_gizmos");
        }

        /// <summary>Who may grab or pose, which only counts for "Other".</summary>
        private static void ReadPermission(Fields fields, string permission, string filter, bool collides)
        {
            string self = filter + ".allowSelf", others = filter + ".allowOthers", contents = filter + ".contentTypes";
            if (!collides || fields.Int(permission, Feature.None) != 2 || !fields.Has(self))
            {
                fields.Inactive(self, others, contents);
                return;
            }
            fields.Bool(self, Feature.CollisionFilter, true);
            fields.Bool(others, Feature.CollisionFilter, true);
            if (fields.Has(contents)) fields.Int(contents, Feature.CollisionFilter, -1);
        }

        protected override void WriteFilter(Sheet sheet, GlobalCollision collision)
        {
            bool filtered = collision != null && collision.Filtered;
            WriteFilter(sheet, "collisionFilter", !filtered || collision.Self, !filtered || collision.Others);
            sheet.Context.Handled(Feature.CollisionFilter);
        }

        private static void WriteFilter(Sheet sheet, string filter, bool self, bool others)
        {
            sheet.Write(filter + ".allowSelf", FieldValue.Of(self), true);
            sheet.Write(filter + ".allowOthers", FieldValue.Of(others), true);
            sheet.Write(filter + ".contentTypes", FieldValue.OfEnum(-1), true);
        }

        protected override void WriteOwn(Sheet sheet)
        {
            sheet.Write("isAnimated", FieldValue.Of(sheet.Set.FollowsAnimation));
            sheet.Write("resetWhenDisabled", FieldValue.Of(sheet.Set.ResetOnDisable), true);
            sheet.Context.Handled(Feature.ResetOnDisable);
            bool writes = WritesParameters(sheet);
            sheet.Write("parameter", FieldValue.Of(writes ? sheet.Set.Parameter : string.Empty));
            if (writes) sheet.Context.Handled(Feature.Parameters);
            WriteFilter(sheet, "grabFilter", true, true);
            WriteFilter(sheet, "poseFilter", true, true);
        }

        protected override bool AddsInteraction(SystemId source, ConvertOptions options) => options.PhysBoneInteraction && source != SystemId.ImitatedPhysics;

        // YASP moves by the same rules.
        protected override ICollection<string> CopiedGroups(ChainSet set) => set.System == YaspAdapter.Yasp ? new[] { ForceGroup } : null;

        protected override bool CanAdd(SourceItem item, Chain chain, PlanContext context)
        {
            int bones = chain.Bones.Count(b => b.Bone);
            if (bones > kMostBones)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcTooManyBones", "{0} bones in one PhysBone. The limit is 256", bones));
                return false;
            }
            if (IsHumanoid(chain.Root)) context.Report(new Issue(IssueLevel.Warning, "ypcHumanoidRoot", "{0} is a humanoid bone. VRChat advises against a PhysBone here", chain.Root));
            return true;
        }

        private static bool IsHumanoid(Transform bone)
        {
            var animator = bone.GetComponentInParent<Animator>(true);
            if (!animator || !animator.isHuman) return false;
            for (var id = HumanBodyBones.Hips; id < HumanBodyBones.LastBone; id++)
                if (animator.GetBoneTransform(id) == bone) return true;
            return false;
        }

        #endregion

        #region Colliders

        protected override string SpheresOnlyName => "bonesAsSpheres";
        protected override Quaternion ReadRotation(Fields fields) => fields.Rotation("rotation", Feature.None);
        protected override FieldValue RotationField(Quaternion rotation) => FieldValue.Of(rotation);

        protected override GlobalCollision ReadGlobal(Fields fields, FeatureLog log)
        {
            const string self = "globalCollisionAllowSelf", others = "globalCollisionAllowOthers", flags = "globalCollisionFlags", ignored = "globalIgnoredPhysBones";
            // The SDK keeps track of its own changes to the fields here.
            fields.Ignore("_globalCollisionSerializationVersion");
            int allow = fields.Has("globalCollision") ? fields.Int("globalCollision", Feature.GlobalCollision, 0) : 0;
            if (allow == 0)
            {
                fields.Inactive(self, others, flags, ignored);
                return null;
            }
            if (fields.Has(flags))
            {
                int contents = fields.Int(flags, Feature.None);
                if (contents != -1 && contents != 0) log.Add(Feature.CollisionFilter, flags);
            }
            if (fields.Has(ignored)) fields.References<Component>(ignored, Feature.Other);
            if (allow == 2) return new GlobalCollision { Filtered = true, Self = fields.Bool(self, Feature.CollisionFilter, true), Others = fields.Bool(others, Feature.CollisionFilter, true) };
            fields.Inactive(self, others);
            return new GlobalCollision();
        }

        protected override void WriteGlobal(ColliderSpec collider, ObjectRef component, PlanContext context)
        {
            var global = collider.Global;
            bool known = TypeCheck.Missing(context.TypeOf(kCollider), new[] { "globalCollision" }).Count == 0;
            if (global != null && (!known || collider.Shape == ColliderShape.Plane)) global = null;
            else context.Handled(Feature.GlobalCollision, Feature.CollisionFilter);

            bool filtered = global != null && global.Filtered;
            context.Ops.Set(component, "globalCollision", FieldValue.OfEnum(global == null ? 0 : filtered ? 2 : 1), true);
            context.Ops.Set(component, "globalCollisionAllowSelf", FieldValue.Of(!filtered || global.Self), true);
            context.Ops.Set(component, "globalCollisionAllowOthers", FieldValue.Of(!filtered || global.Others), true);
            context.Ops.Set(component, "globalCollisionFlags", FieldValue.OfEnum(global == null ? 0 : -1), true);
            context.Ops.Set(component, "globalIgnoredPhysBones", FieldValue.Size(0), true);
        }

        #endregion
    }
}
