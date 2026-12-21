using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // A collider is on the object it moves with and takes over its rotation, so one that points elsewhere needs an object of its own.
    public sealed partial class MagicaCloth2Adapter
    {
        private const int kNoMirror = 0, kMirrorByBody = 1, kMirrorByTarget = 2, kMirrorX = 100, kMirrorY = 101, kMirrorZ = 102, kMirrorAll = 200;
        // The marks on bones go by position, so an added object must not be where a bone is.
        private const float kAside = 0.002f;

        private static Vector3 Signs(Vector3 v) => new Vector3(v.x < 0f ? -1f : 1f, v.y < 0f ? -1f : 1f, v.z < 0f ? -1f : 1f);
        private static Vector3 Absolute(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        // The scale acts after the rotation, along the axes of the world. It makes a difference only where the scale is uneven.
        private static Vector3 OffsetOf(Vector3 center, Quaternion rotation, Vector3 scale) => Vector3.Scale(rotation * Vector3.Scale(center, Signs(scale)), Absolute(scale));

        /// <summary>The reverse. No scale may be 0.</summary>
        private static Vector3 CenterOf(Vector3 offset, Quaternion rotation, Vector3 scale)
        {
            var size = Absolute(scale);
            return Vector3.Scale(Quaternion.Inverse(rotation) * new Vector3(offset.x / size.x, offset.y / size.y, offset.z / size.z), Signs(scale));
        }

        private static Vector3 AxisOf(int axis) => axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;

        #region Reading

        /// <summary>Where a collider, or its mirrored side, is.</summary>
        private struct Pose
        {
            public Transform Bone;
            public Vector3 Position, Scale, Center;
            public Quaternion Rotation;
            /// <summary>The direction of a capsule and the normal of a plane point the other way.</summary>
            public bool Turned;
        }

        public IReadOnlyList<ColliderSpec> ReadCollider(Component collider, ReadContext context)
        {
            var type = SpecOf(collider);
            var unsupported = TypeCheck.Unsupported(collider.GetType(), type);
            if (unsupported != null)
            {
                context.Report(unsupported);
                return Array.Empty<ColliderSpec>();
            }

            var specs = new List<ColliderSpec> { new ColliderSpec() };
            using (var fields = context.Open(collider, specs[0].Used))
            {
                var t = collider.transform;
                var center = fields.Vector("center", Feature.None);
                var size = fields.Vector("size", Feature.None);
                int axis = 1;
                bool reversed = false, centered = true;
                if (type == CapsuleType)
                {
                    axis = Mathf.Clamp(fields.Int("direction", Feature.None), 0, 2);
                    reversed = fields.Has("reverseDirection") && fields.Bool("reverseDirection", Feature.None);
                    centered = fields.Bool("alignedOnCenter", Feature.None);
                    if (!fields.Bool("radiusSeparation", Feature.None)) size.y = size.x;
                }

                Fill(specs[0], new Pose { Bone = t, Position = t.position, Rotation = t.rotation, Scale = t.lossyScale, Center = center });
                if (HasMirror(fields, collider, axis, center, context, out var mirrored))
                {
                    specs.Add(new ColliderSpec { Part = 1 });
                    Fill(specs[1], mirrored);
                }

                void Fill(ColliderSpec spec, Pose pose)
                {
                    spec.System = Id;
                    spec.Source = collider;
                    spec.Bone = pose.Bone;
                    spec.Enabled = ((Behaviour)collider).enabled;
                    spec.A = spec.B = pose.Position + OffsetOf(pose.Center, pose.Rotation, pose.Scale);
                    var along = pose.Rotation * AxisOf(axis) * (pose.Scale[axis] < 0f != (reversed != pose.Turned) ? -1f : 1f);
                    if (type == SphereType) spec.RadiusA = spec.RadiusB = size.x * Mathf.Abs(pose.Scale.x);
                    else if (type == PlaneType) (spec.Shape, spec.Normal) = (ColliderShape.Plane, along);
                    else FillCapsule(spec, along, size * Mathf.Abs(pose.Scale[axis]), centered);
                }
            }
            if (specs[0].RadiusA != specs[0].RadiusB) specs[0].Used.Add(Feature.ColliderTaper, "size");
            return specs;
        }

        /// <param name="size">The radius at either end and the length with both, in the world.</param>
        private static void FillCapsule(ColliderSpec spec, Vector3 along, Vector3 size, bool centered)
        {
            float toA = centered ? Mathf.Max(size.z * 0.5f - size.x, 0f) : 0f;
            float toB = Mathf.Max(centered ? size.z * 0.5f - size.y : size.z - size.x - size.y, 0f);
            spec.RadiusA = size.x;
            spec.RadiusB = size.y;
            spec.A += along * toA;
            spec.B -= along * toB;
            if (toA + toB > 0f) spec.Shape = ColliderShape.Capsule;
            else spec.RadiusA = spec.RadiusB = Mathf.Max(size.x, size.y);
        }

        /// <summary>In Play Mode there can be a second one on the other side of the body, which is on no object.</summary>
        private static bool HasMirror(Fields fields, Component collider, int axis, Vector3 center, ReadContext context, out Pose pose)
        {
            pose = default;
            int mode = fields.Has("symmetryMode") ? fields.Int("symmetryMode", Feature.None) : kNoMirror;
            var target = fields.Has("symmetryTarget") ? fields.Reference<Transform>("symmetryTarget", Feature.None) : null;
            var t = collider.transform;
            if (mode == kNoMirror || !t.parent) return false;
            if (mode == kMirrorByBody || mode == kMirrorByTarget)
            {
                var arguments = new object[] { null };
                if (!context.TryCompute(collider, "CalcSymmetryMode", arguments, out var found))
                {
                    context.Report(On(collider.gameObject, new Issue(IssueLevel.Warning, "ypcSymmetry", "Could not read the mirrored side of {0}", collider.gameObject) { Feature = Feature.ColliderSymmetry }));
                    return false;
                }
                mode = Convert.ToInt32(found);
                target = arguments[0] as Transform;
                if (mode == kNoMirror) return false;
            }
            if (!target) target = t.parent;

            bool all = mode == kMirrorAll;
            var sides = new Vector3(mode == kMirrorX || all ? -1f : 1f, mode == kMirrorY || all ? -1f : 1f, mode == kMirrorZ || all ? -1f : 1f);
            // A mirrored rotation turns the other way around the two axes that lie in the mirror.
            var turns = all ? Vector3.one : -sides;
            var scale = target.lossyScale;
            if (scale.x < 0f || scale.y < 0f || scale.z < 0f) turns = Vector3.Scale(turns, -Signs(scale));

            pose.Bone = target;
            pose.Rotation = target.rotation * Quaternion.Euler(Vector3.Scale(t.localEulerAngles, turns));
            pose.Position = target.position + target.rotation * Vector3.Scale(Vector3.Scale(t.localPosition, sides), scale);
            pose.Scale = Vector3.Scale(scale, t.localScale);
            pose.Center = Vector3.Scale(center, sides);
            pose.Turned = sides[axis] < 0f;
            return true;
        }

        #endregion

        #region Writing

        /// <summary>A collider as a component: where that goes, and its fields.</summary>
        private sealed class Fitted
        {
            public TypeSpec Type;
            /// <summary>Whether it gets an object of its own under the bone, and then the local pose of that.</summary>
            public bool OwnObject;
            public Vector3 LocalPosition;
            public Quaternion LocalRotation = Quaternion.identity;
            public float LocalScale = 1f;
            /// <summary>The place of the object, in the world.</summary>
            public Vector3 Position;

            public Vector3 Center, Size;
            public int Axis = 1;
            public bool Reversed;
        }

        public IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, PlanContext context)
        {
            // As a collider that pushes out it would do the opposite.
            if (collider.Inside) return Array.Empty<ObjectRef>();
            var bone = collider.Bone;
            if (!context.CanWrite(bone))
            {
                context.Report(On(bone.gameObject, new Issue(IssueLevel.Lost, "ypcColliderOutside", "The collider on {0} is outside the converted object", bone)));
                return Array.Empty<ObjectRef>();
            }
            var fitted = Fit(collider, context);
            if (fitted == null)
            {
                context.Report(On(bone.gameObject, new Issue(IssueLevel.Error, "ypcNoScale", "{0} has a scale of 0", bone)));
                return Array.Empty<ObjectRef>();
            }
            if (fitted.OwnObject && !Shapes.IsUniform(bone.lossyScale))
                context.Report(On(bone.gameObject, new Issue(IssueLevel.Approximate, "ypcUnevenCollider", "{0} is scaled unevenly, so the collider has another shape", bone)));

            var ops = context.Ops;
            var host = ObjectRef.To(bone.gameObject);
            if (fitted.OwnObject) host = ops.AddObject(ObjectRef.To(bone), ChainWalk.ColliderName, fitted.LocalPosition, fitted.LocalRotation, Vector3.one * fitted.LocalScale, HelperKind.Collider);
            var component = ops.AddComponent(host.AsGameObject, context.TypeOf(fitted.Type.FullName));
            ops.Set(component, "center", FieldValue.Of(fitted.Center));
            ops.Set(component, "size", FieldValue.Of(fitted.Size));
            ops.Set(component, "symmetryMode", FieldValue.OfEnum(kNoMirror), optional: true);
            ops.Set(component, "symmetryTarget", FieldValue.Of(ObjectRef.Null), optional: true);
            if (fitted.Type == CapsuleType)
            {
                ops.Set(component, "direction", FieldValue.OfEnum(fitted.Axis));
                ops.Set(component, "reverseDirection", FieldValue.Of(fitted.Reversed), optional: true);
                ops.Set(component, "radiusSeparation", FieldValue.Of(fitted.Size.x != fitted.Size.y));
                ops.Set(component, "alignedOnCenter", FieldValue.Of(true));
            }
            ops.SetEnabled(component, collider.Enabled);
            // Whether bones count as spheres is up to the cloth.
            context.Handled(Feature.ColliderTaper, Feature.ColliderSpheresOnly);
            return new[] { component };
        }

        /// <summary>Null when the scale leaves no way to place it.</summary>
        private static Fitted Fit(ColliderSpec collider, PlanContext context)
        {
            var bone = collider.Bone;
            var scale = bone.lossyScale;
            var size = Absolute(scale);
            if (Mathf.Min(size.x, size.y, size.z) < 1e-6f) return null;

            Vector3 a = collider.A, b = collider.B;
            float radiusA = collider.RadiusA, radiusB = collider.RadiusB, length = Vector3.Distance(a, b);
            if (collider.Shape == ColliderShape.Plane) return FitPlane(collider, context);
            if (collider.Shape == ColliderShape.Sphere || length < 1e-6f)
            {
                var sphere = new Fitted { Type = SphereType, OwnObject = IsTooSmall(Mathf.Max(radiusA, radiusB), size.x) };
                var where = Place(sphere, bone, a, Vector3.up, Mathf.Max(radiusA, radiusB), context);
                sphere.Size = new Vector3(Least(Mathf.Max(radiusA, radiusB), where.x), 0f, 0f);
                return sphere;
            }

            var along = (a - b) / length;
            length += radiusA + radiusB;
            var capsule = new Fitted { Type = CapsuleType };
            bool isAxis = Shapes.IsLocalAxis(bone, along, out int axis, out bool negative);
            if (!isAxis || IsTooSmall(Mathf.Min(radiusA, radiusB), size[axis])) capsule.OwnObject = true;
            else
            {
                capsule.Axis = axis;
                // The component turns the axis around with the scale.
                capsule.Reversed = negative != scale[axis] < 0f && radiusA != radiusB;
                if (capsule.Reversed && !Has(context.TypeOf(CapsuleType.FullName), "reverseDirection"))
                {
                    capsule.Reversed = false;
                    (a, b, radiusA, radiusB, along) = (b, a, radiusB, radiusA, -along);
                }
            }
            var final = Place(capsule, bone, a - along * (length * 0.5f - radiusA), along, Mathf.Min(radiusA, radiusB), context);
            float share = final[capsule.Axis];
            capsule.Size = new Vector3(Least(radiusA, share), Least(radiusB, share), Least(length, share));
            return capsule;
        }

        private static Fitted FitPlane(ColliderSpec collider, PlanContext context)
        {
            var bone = collider.Bone;
            // The normal is always +Y.
            bool isUp = Shapes.IsLocalAxis(bone, collider.Normal, out int axis, out bool negative) && axis == 1 && negative == bone.lossyScale.y < 0f;
            var plane = new Fitted { Type = PlaneType, OwnObject = !isUp };
            Place(plane, bone, collider.A, collider.Normal, float.MaxValue, context);
            return plane;
        }

        // The component makes sizes below this larger, which is a lot where the scale is 100, as in many exported models.
        private static bool IsTooSmall(float size, float scale) => scale > 1.001f && size / scale < kLeastRadius;
        private static float Least(float size, float scale) => Mathf.Max(size / Mathf.Abs(scale), kLeastRadius);

        /// <summary>Sets the pose of the object, if it gets one, and the center. Returns the scale there.</summary>
        /// <param name="up">Where the Y axis of a new object points.</param>
        /// <param name="least">The smallest size it has to be able to have.</param>
        private static Vector3 Place(Fitted fitted, Transform bone, Vector3 center, Vector3 up, float least, PlanContext context)
        {
            if (!fitted.OwnObject)
            {
                fitted.Position = bone.position;
                fitted.Center = CenterOf(center - bone.position, bone.rotation, bone.lossyScale);
                return bone.lossyScale;
            }

            var signs = Signs(bone.lossyScale);
            var rotation = Shapes.Turn(Vector3.up, up * signs.y);
            // Under a mirrored parent a rotation turns the other way around the axes that lie in the mirror.
            var local = Quaternion.Inverse(bone.rotation) * rotation;
            fitted.LocalRotation = new Quaternion(local.x * signs.y * signs.z, local.y * signs.x * signs.z, local.z * signs.x * signs.y, local.w);
            float largest = Shapes.MaxScale(bone);
            if (IsTooSmall(least, largest)) fitted.LocalScale = 1f / largest;
            fitted.Position = context.IsSimulated(bone) ? center + up * kAside : center;
            fitted.LocalPosition = bone.InverseTransformPoint(fitted.Position);

            var scale = ScaleOf(bone.localToWorldMatrix * Matrix4x4.TRS(Vector3.zero, fitted.LocalRotation, Vector3.one * fitted.LocalScale), rotation);
            fitted.Center = CenterOf(center - fitted.Position, rotation, scale);
            return scale;
        }

        /// <summary>What lossyScale will be for an object that isn't there yet.</summary>
        private static Vector3 ScaleOf(Matrix4x4 toWorld, Quaternion rotation)
        {
            var scale = Matrix4x4.Rotate(Quaternion.Inverse(rotation)) * toWorld;
            return new Vector3(scale.m00, scale.m11, scale.m22);
        }

        #endregion
    }
}
