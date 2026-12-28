using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Colliders are not components: every chain has a list with the object a collider is on and its size. The place and the
    // direction are those of the object, so one that is somewhere else needs an object of its own. Only Basis has an offset.
    public sealed partial class JigglePhysicsAdapter
    {
        private const string kOffset = "collider.localOffset";
        private const int kMostColliders = 32, kUp = 1;

        #region Reading

        public IReadOnlyList<ColliderSpec> ReadCollider(Component collider, ReadContext context)
        {
            var used = new FeatureLog();
            using (var fields = context.Open(collider, used))
            {
                var (bone, shape, radius, height, axis, offset) = ReadEntry(fields, "jiggleCollider.");
                if (!bone) return Array.Empty<ColliderSpec>();
                var spec = SpecOf(bone, shape, radius, height, axis, offset, WorldRadii(collider.GetType()));
                spec.Source = collider;
                spec.Enabled = ((Behaviour)collider).enabled;
                return new[] { spec };
            }
        }

        /// <summary>The list of a chain, without empty places and repeats.</summary>
        private List<ColliderSpec> ReadList(Fields fields, bool world, ReadContext context)
        {
            var specs = new List<ColliderSpec>();
            int count = fields.Size(kColliders);
            for (int i = 0; i < count; i++)
            {
                var entry = ReadEntry(fields, kColliders + ".Array.data[" + i + "].");
                if (!entry.bone) continue;
                // Several chains usually list the same one.
                var spec = context.Shared((Id, entry), () => SpecOf(entry.bone, entry.shape, entry.radius, entry.height, entry.axis, entry.offset, world));
                if (!specs.Contains(spec)) specs.Add(spec);
            }
            return specs;
        }

        /// <summary>What does nothing for the shape is the same for all.</summary>
        private static (Transform bone, ColliderShape shape, float radius, float height, int axis, Vector3 offset) ReadEntry(Fields fields, string path)
        {
            var bone = fields.Reference<Transform>(path + "transform", Feature.None);
            var shape = (ColliderShape)fields.Int(path + "collider.type", Feature.None);
            var offset = fields.Has(path + kOffset) ? fields.Vector(path + kOffset, Feature.None) : Vector3.zero;
            float radius = 0f, height = 0f;
            int axis = kUp;
            if (shape == ColliderShape.Plane) fields.Inactive(path + "collider.radius");
            else radius = Mathf.Max(fields.Float(path + "collider.radius", Feature.None), 0f);
            if (shape != ColliderShape.Capsule) fields.Inactive(path + "collider.height", path + "collider.capsuleAxis");
            else
            {
                height = Mathf.Max(fields.Float(path + "collider.height", Feature.None), 0f);
                axis = Mathf.Clamp(fields.Int(path + "collider.capsuleAxis", Feature.None), 0, 2);
            }
            return (bone, shape, radius, height, axis, offset);
        }

        private ColliderSpec SpecOf(Transform bone, ColliderShape shape, float radius, float height, int axis, Vector3 offset, bool world)
        {
            var matrix = bone.localToWorldMatrix;
            float size = MeanScale(matrix);
            var spec = new ColliderSpec { System = Id, Bone = bone, Shape = shape };
            spec.A = spec.B = matrix.MultiplyPoint3x4(offset);
            spec.RadiusA = spec.RadiusB = radius * (world ? 1f : size);
            if (shape == ColliderShape.Plane) spec.Normal = AxisOf(matrix, kUp);
            else if (shape == ColliderShape.Capsule)
            {
                // The height is the distance between the centers of the two half spheres.
                var half = AxisOf(matrix, axis) * (height * size * 0.5f);
                spec.A += half;
                spec.B -= half;
                if (half == Vector3.zero) spec.Shape = ColliderShape.Sphere;
            }
            return spec;
        }

        #endregion

        #region Sizes

        /// <summary>What the radius of a bone is multiplied with.</summary>
        private static float MeanScale(Transform bone)
        {
            var scale = bone.lossyScale;
            return (Mathf.Abs(scale.x) + Mathf.Abs(scale.y) + Mathf.Abs(scale.z)) / 3f;
        }

        /// <summary>What the sizes of a collider are multiplied with.</summary>
        private static float MeanScale(Matrix4x4 matrix) => (ColumnOf(matrix, 0).magnitude + ColumnOf(matrix, 1).magnitude + ColumnOf(matrix, 2).magnitude) / 3f;

        private static Vector3 ColumnOf(Matrix4x4 matrix, int axis) => matrix.GetColumn(axis);

        /// <summary>Where an axis of an object points in the world. Not by its rotation: scales above it can be uneven or negative.</summary>
        private static Vector3 AxisOf(Matrix4x4 matrix, int axis)
        {
            var column = ColumnOf(matrix, axis);
            float length = column.magnitude;
            return length > 1e-12f ? column / length : Vector3.up;
        }

        #endregion

        #region Writing

        /// <summary>The fields of a collider, and whether it can be on its bone.</summary>
        private struct ColliderFields
        {
            public ColliderShape Shape;
            public float Radius, Height;
            public int Axis;
            /// <summary>The place seen from the bone. Goes into a field if the object is the bone and there is such a field.</summary>
            public Vector3 Offset;
            public bool NeedsObject;
            /// <summary>Of the added object, below the bone.</summary>
            public Quaternion Turn;
            public bool HasScale, IsTapered;
        }

        private static ColliderFields FieldsOf(ColliderSpec collider, Type rig)
        {
            bool hasOffset = HasOffset(rig);
            var matrix = collider.Bone.localToWorldMatrix;
            var fields = new ColliderFields { Shape = collider.Shape, Axis = kUp, Turn = Quaternion.identity };
            float most = Mathf.Max(collider.RadiusA, collider.RadiusB), radius = fields.Shape == ColliderShape.Plane ? 0f : most, height = 0f;
            Vector3 center = collider.A, axis = collider.Normal;
            if (fields.Shape == ColliderShape.Capsule)
            {
                var between = collider.A - collider.B;
                height = between.magnitude;
                if (height < 1e-6f)
                {
                    fields.Shape = ColliderShape.Sphere;
                    height = 0f;
                }
                else
                {
                    // Keeps both ends of it where they are.
                    axis = between / height;
                    radius = (collider.RadiusA + collider.RadiusB) * 0.5f;
                    center = (collider.A + collider.B) * 0.5f + axis * ((collider.RadiusA - collider.RadiusB) * 0.5f);
                    fields.IsTapered = Mathf.Abs(collider.RadiusA - collider.RadiusB) > 0.01f * most;
                }
            }

            fields.HasScale = MeanScale(matrix) >= 1e-5f && Mathf.Abs(matrix.determinant) > 1e-18f;
            if (!fields.HasScale) return fields;

            bool fits = fields.Shape == ColliderShape.Sphere;
            for (int i = 0; i < 3 && !fits; i++)
            {
                float angle = Shapes.Angle(AxisOf(matrix, i), axis);
                // A capsule has no front, while a plane only looks up.
                fits = fields.Shape == ColliderShape.Capsule ? Mathf.Min(angle, 180f - angle) <= 0.1f : i == kUp && angle <= 0.1f;
                if (fits) fields.Axis = i;
            }
            bool isThere = Vector3.Distance(center, collider.Bone.position) <= 1e-4f;
            fields.Offset = isThere ? Vector3.zero : matrix.inverse.MultiplyPoint3x4(center);
            fields.NeedsObject = !fits || !isThere && !hasOffset;
            if (fields.NeedsObject)
            {
                if (fields.Shape != ColliderShape.Sphere) fields.Turn = Shapes.Turn(Vector3.up, matrix.inverse.MultiplyVector(axis).normalized);
                fields.Axis = kUp;
                matrix *= Matrix4x4.Rotate(fields.Turn);
            }
            float size = MeanScale(matrix);
            fields.Radius = WorldRadii(rig) ? radius : radius / size;
            fields.Height = height / size;
            return fields;
        }

        /// <summary>Gives the Transform to put in the lists. The sizes are calculated again for every list.</summary>
        public IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, PlanContext context)
        {
            // As a normal one it would push the bones out. The feature is listed as lost.
            if (collider.Inside) return Array.Empty<ObjectRef>();
            var bone = collider.Bone;
            if (!collider.Enabled)
            {
                context.Report(About(bone, new Issue(IssueLevel.Warning, "ypcColliderOff", "The collider on {0} is off and was left out, because {1} has no switch for it", bone, Id)));
                return Array.Empty<ObjectRef>();
            }
            var fields = FieldsOf(collider, context.TypeOf(RigType.FullName));
            if (!fields.HasScale)
            {
                context.Report(About(bone, new Issue(IssueLevel.Error, "ypcNoScale", "{0} has a scale of 0", bone)));
                return Array.Empty<ObjectRef>();
            }
            if (fields.NeedsObject && !context.CanWrite(bone))
            {
                context.Report(About(bone, new Issue(IssueLevel.Lost, "ypcColliderOutside", "The collider on {0} is outside the converted object", bone)));
                return Array.Empty<ObjectRef>();
            }

            if (fields.IsTapered) context.Report(new Issue(IssueLevel.Approximate, "ypcTaper", "The two ends of the capsule get the same radius") { Feature = Feature.ColliderTaper });
            else context.Handled(Feature.ColliderTaper);
            if (!fields.NeedsObject) return new[] { ObjectRef.To(bone) };
            return new[] { context.Ops.AddObject(ObjectRef.To(bone), ChainWalk.ColliderName, fields.Offset, fields.Turn, Vector3.one, HelperKind.Collider).AsTransform };
        }

        private static bool HasOffset(Type type) => TypeCheck.Missing(type, new[] { kColliders + ".[]." + kOffset }).Count == 0;

        /// <summary>
        /// All of the list at once: new places in it start as copies of the one before. To the list of a component that was there
        /// before they are added. Gives how many there are.
        /// </summary>
        /// <param name="taken">Places in the list that are not free.</param>
        private static int WriteList(ObjectRef component, IEnumerable<ColliderSpec> colliders, PlanContext context, int taken = 0)
        {
            var rig = context.TypeOf(RigType.FullName);
            bool hasOffset = HasOffset(rig);
            var entries = colliders.Distinct().SelectMany(c => context.Colliders(c), (collider, on) => (collider, on)).ToList();
            int room = Mathf.Max(kMostColliders - taken, 0);
            if (entries.Count > room)
            {
                context.Report(new Issue(IssueLevel.Warning, "ypcTooManyColliders", "Only the first 32 colliders work"));
                entries.RemoveRange(room, entries.Count - room);
            }

            var ops = context.Ops;
            if (component.NewId != 0) ops.Set(component, kColliders, FieldValue.Size(entries.Count));
            for (int i = 0; i < entries.Count; i++)
            {
                var fields = FieldsOf(entries[i].collider, rig);
                string path = (component.NewId != 0 ? kColliders + ".Array.data[" + i + "]" : ops.Append(component, kColliders).At()) + ".";
                ops.Set(component, path + "transform", FieldValue.Of(entries[i].on));
                ops.Set(component, path + "collider.type", FieldValue.OfEnum((int)fields.Shape));
                ops.Set(component, path + "collider.radius", FieldValue.Of(fields.Radius));
                ops.Set(component, path + "collider.height", FieldValue.Of(fields.Height));
                ops.Set(component, path + "collider.capsuleAxis", FieldValue.OfEnum(fields.Axis));
                if (hasOffset) ops.Set(component, path + kOffset, FieldValue.Of(fields.NeedsObject ? Vector3.zero : fields.Offset));
            }
            return entries.Count;
        }

        #endregion
    }
}
