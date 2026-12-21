using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Both kinds of collider have the same shapes: centered at a position, along the Y axis of a rotation, with a height that
    // includes the half spheres. They differ in how the rotation is stored and in how uneven scales count.
    public abstract partial class PhysBoneFamily
    {
        /// <summary>The fields of the shape, which only go together, and only while the scale is the same on all axes.</summary>
        private static readonly HashSet<string> kGeometry = new HashSet<string> { "shapeType", "radius", "height", "position", "rotation" };

        #region What differs

        protected abstract string SpheresOnlyName { get; }
        protected abstract Quaternion ReadRotation(Fields fields);
        protected abstract FieldValue RotationField(Quaternion rotation);
        /// <summary>The direction of a capsule in the world or the normal of a plane, and what its height and its radius are multiplied with.</summary>
        protected abstract void Measure(Transform bone, Quaternion rotation, ColliderShape shape, out Vector3 axis, out float along, out float around);
        /// <summary>The rotation that gives this axis.</summary>
        protected abstract Quaternion Aim(Transform bone, ColliderShape shape, Vector3 axis);
        protected abstract GlobalCollision ReadGlobal(Fields fields, FeatureLog log);
        protected abstract void WriteGlobal(ColliderSpec collider, ObjectRef component, PlanContext context);

        #endregion

        public IReadOnlyList<ColliderSpec> ReadCollider(Component collider, ReadContext context)
        {
            var unsupported = TypeCheck.Unsupported(collider.GetType(), ColliderType);
            if (unsupported != null)
            {
                context.Report(unsupported);
                return Array.Empty<ColliderSpec>();
            }
            var spec = new ColliderSpec { System = Id, Source = collider, Enabled = ((Behaviour)collider).enabled, Mirror = new Mirror(Mirror.PhysBone) };
            using (var fields = context.Open(collider, spec.Used))
            {
                var root = fields.Reference<Transform>(ColliderNames.Path("rootTransform"), Feature.None);
                spec.Bone = root ? root : collider.transform;
                spec.Shape = (ColliderShape)fields.Int(ColliderNames.Path("shapeType"), Feature.None);
                ReadShape(fields, spec);
                spec.SpheresOnly = fields.Bool(SpheresOnlyName, Feature.ColliderSpheresOnly, false);
                spec.Global = ReadGlobal(fields, spec.Used);

                bool even = Shapes.IsUniform(spec.Bone.lossyScale);
                spec.Mirror.Fill(fields, even ? ColliderRules : ColliderRules.Where(rule => !kGeometry.Contains(rule.Key)).ToList());
            }
            return new[] { spec };
        }

        private void ReadShape(Fields fields, ColliderSpec spec)
        {
            spec.A = spec.B = spec.Bone.TransformPoint(fields.Vector(ColliderNames.Path("position"), Feature.None));
            var rotation = Quaternion.identity;
            if (spec.Shape == ColliderShape.Sphere) fields.Inactive(ColliderNames.Path("height"), ColliderNames.Path("rotation"));
            else rotation = ReadRotation(fields);
            Measure(spec.Bone, rotation, spec.Shape, out var axis, out float along, out float around);

            if (spec.Shape == ColliderShape.Plane)
            {
                fields.Inactive(ColliderNames.Path("radius"), ColliderNames.Path("height"), ColliderNames.Path("insideBounds"));
                spec.Normal = axis;
                return;
            }
            spec.Inside = fields.Bool(ColliderNames.Path("insideBounds"), Feature.ColliderInside, false);
            spec.RadiusA = spec.RadiusB = Mathf.Max(fields.Float(ColliderNames.Path("radius"), Feature.None), 0f) * around;
            if (spec.Shape != ColliderShape.Capsule) return;
            Shapes.Ends(spec.A, axis, fields.Float(ColliderNames.Path("height"), Feature.None) * along, spec.RadiusA, spec.RadiusB, out spec.A, out spec.B);
            if (spec.A == spec.B) spec.Shape = ColliderShape.Sphere;
        }

        public IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, PlanContext context)
        {
            var bone = collider.Bone;
            if (!context.CanWrite(bone))
            {
                context.Report(new Issue(IssueLevel.Lost, "ypcColliderOutside", "The collider on {0} is outside the converted object", bone));
                return Array.Empty<ObjectRef>();
            }

            var shape = collider.Shape;
            float most = Mathf.Max(collider.RadiusA, collider.RadiusB), radius = most, length = 0f;
            Vector3 axis = Vector3.up, center = collider.A;
            if (shape == ColliderShape.Plane) axis = collider.Normal;
            else if (shape == ColliderShape.Capsule)
            {
                var between = collider.A - collider.B;
                length = between.magnitude;
                if (length < 1e-6f) shape = ColliderShape.Sphere;
                else
                {
                    // Keeps both ends of it where they are.
                    axis = between / length;
                    radius = (collider.RadiusA + collider.RadiusB) * 0.5f;
                    center = (collider.A + collider.B) * 0.5f + axis * ((collider.RadiusA - collider.RadiusB) * 0.5f);
                    if (Mathf.Abs(collider.RadiusA - collider.RadiusB) > 0.01f * most)
                        context.Report(new Issue(IssueLevel.Approximate, "ypcTaper", "The two ends of the capsule get the same radius") { Feature = Feature.ColliderTaper });
                }
            }

            var rotation = shape == ColliderShape.Sphere ? Quaternion.identity : Aim(bone, shape, axis);
            Measure(bone, rotation, shape, out _, out float along, out float around);
            var position = bone.InverseTransformPoint(center);
            if (along < 1e-5f || around < 1e-5f || !IsFinite(position))
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNoScale", "{0} has a scale of 0", bone));
                return Array.Empty<ObjectRef>();
            }

            var ops = context.Ops;
            var component = ops.AddComponent(ObjectRef.To(bone.gameObject), context.TypeOf(ColliderType.FullName));
            ops.SetEnabled(component, collider.Enabled);
            var copied = Mirror.Copy(collider.Mirror, Mirror.PhysBone, ColliderRules, component, ops, ColliderNames.NoCurve);
            ops.Set(component, ColliderNames.Path("rootTransform"), FieldValue.Of(ObjectRef.To(bone)));
            Write("shapeType", FieldValue.OfEnum((int)shape));
            Write("position", FieldValue.Of(position));
            Write("rotation", RotationField(rotation));
            // What does nothing gets the default.
            Write("radius", FieldValue.Of(shape == ColliderShape.Plane ? 0.5f : radius / around));
            Write("height", FieldValue.Of(shape == ColliderShape.Capsule ? (length + collider.RadiusA + collider.RadiusB) / along : 2f));
            Write("insideBounds", FieldValue.Of(collider.Inside && shape != ColliderShape.Plane));
            // Only a collider of this family keeps its own choice. Others test whole bones, also where the source only tests the joints:
            // a collider thinner than a bone is long would pass between them, and passing through the body is worse than being held off it.
            if (!copied.Contains("bonesAsSpheres")) ops.Set(component, SpheresOnlyName, FieldValue.Of(collider.SpheresOnly && collider.Mirror?.Family == Mirror.PhysBone));
            WriteGlobal(collider, component, context);
            context.Handled(Feature.ColliderInside, Feature.ColliderSpheresOnly);
            return new[] { component };

            // By the name of PhysBone, which is also the key in the table.
            void Write(string name, FieldValue value)
            {
                string path = ColliderNames.Path(name);
                if (path != null && !copied.Contains(name)) ops.Set(component, path, value);
            }
        }

        private static bool IsFinite(Vector3 v)
        {
            float sum = v.x + v.y + v.z;
            return !float.IsNaN(sum) && !float.IsInfinity(sum);
        }
    }
}
