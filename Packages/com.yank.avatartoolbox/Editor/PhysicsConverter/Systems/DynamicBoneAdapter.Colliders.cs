using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // A collider is always on the object it moves with and has no rotation of its own, only one of the three axes.
    public sealed partial class DynamicBoneAdapter
    {
        // Ends whose radii differ by less, in the collider's own units, count as the same size.
        private const float kLeastTaper = 0.01f;
        // A plane can be off by this much for some of the bones without anyone noticing.
        private const float kSameRadius = 0.001f;

        private static readonly Vector3[] kAxes = { Vector3.right, Vector3.up, Vector3.forward };

        private static bool IsPlane(Component component) => component.GetType().FullName == PlaneType.FullName;

        #region Reading

        public IReadOnlyList<ColliderSpec> ReadCollider(Component collider, ReadContext context)
        {
            var t = collider.transform;
            var spec = new ColliderSpec { System = Id, Source = collider, Bone = t, Enabled = ((Behaviour)collider).enabled, SpheresOnly = true };
            var users = UsersOf(collider, context);
            using (var fields = context.Open(collider, spec.Used))
            {
                int axis = Mathf.Clamp(Whole(fields, "m_Direction", 1), 0, 2);
                var center = fields.Vector("m_Center", Feature.None);
                bool inside = Whole(fields, "m_Bound", 0) == 1;
                if (IsPlane(collider)) ReadPlane(spec, axis, center, inside, users, context);
                else
                {
                    spec.Inside = inside;
                    if (inside) spec.Used.Add(Feature.ColliderInside, "m_Bound");
                    ReadShape(fields, spec, kAxes[axis], center);
                }
            }
            if (spec.Enabled && IsOffFor(t, users.Select(u => u.transform), context.Root)) context.Report(Inactive(t));
            return new[] { spec };
        }

        private static void ReadShape(Fields fields, ColliderSpec spec, Vector3 axis, Vector3 center)
        {
            float radiusA = Mathf.Max(fields.Float("m_Radius", Feature.None), 0f), radiusB = fields.Has("m_Radius2") ? fields.Float("m_Radius2", Feature.None) : 0f;
            float half = Mathf.Max(fields.Float("m_Height", Feature.None), 0f) * 0.5f, scale = ScaleOf(spec.Bone);
            bool tapered = radiusB > 0f && Mathf.Abs(radiusA - radiusB) >= kLeastTaper;
            if (!tapered) radiusB = radiusA;

            if (half <= Mathf.Max(radiusA, radiusB))
            {
                spec.Shape = ColliderShape.Sphere;
                spec.A = spec.B = spec.Bone.TransformPoint(center);
                spec.RadiusA = spec.RadiusB = Mathf.Max(radiusA, radiusB) * scale;
                return;
            }
            // The height is scaled along its own axis and the radii are not, so the ends are found before the scale.
            spec.Shape = ColliderShape.Capsule;
            spec.A = spec.Bone.TransformPoint(center + axis * (half - radiusA));
            spec.B = spec.Bone.TransformPoint(center - axis * (half - radiusB));
            spec.RadiusA = radiusA * scale;
            spec.RadiusB = radiusB * scale;
            if (tapered) spec.Used.Add(Feature.ColliderTaper, "m_Radius2");
        }

        /// <summary>The center of a bone stops at the plane, while in the other systems its surface does. So the plane is moved back by the radius.</summary>
        private static void ReadPlane(ColliderSpec spec, int axis, Vector3 center, bool inside, IReadOnlyList<Component> users, ReadContext context)
        {
            float least = float.MaxValue, most = 0f;
            foreach (var user in users)
            {
                var (from, to) = RadiiOf(user, context);
                least = Mathf.Min(least, from);
                most = Mathf.Max(most, to);
            }
            if (most - least > kSameRadius) context.Report(PlaneRadius());

            spec.Shape = ColliderShape.Plane;
            spec.Normal = spec.Bone.rotation * kAxes[axis] * (inside ? -1f : 1f);
            spec.A = spec.B = spec.Bone.TransformPoint(center) - spec.Normal * most;
        }

        /// <summary>The components that list a collider, with those that are turned off.</summary>
        private static IReadOnlyList<Component> UsersOf(Component collider, ReadContext context)
        {
            var users = context.Shared((SystemId.DynamicBone, "users", context.Root.Root), () =>
            {
                var all = new Dictionary<UnityEngine.Object, List<Component>>();
                foreach (var chain in context.Components(ChainType.FullName))
                    using (var fields = new SerializedObject(chain))
                    {
                        var list = fields.FindProperty("m_Colliders");
                        for (int i = 0; list != null && i < list.arraySize; i++)
                        {
                            var listed = list.GetArrayElementAtIndex(i).objectReferenceValue;
                            if (!listed) continue;
                            if (!all.TryGetValue(listed, out var by)) all.Add(listed, by = new List<Component>());
                            if (!by.Contains(chain)) by.Add(chain);
                        }
                    }
                return all;
            });
            return users.TryGetValue(collider, out var found) ? found : (IReadOnlyList<Component>)Array.Empty<Component>();
        }

        /// <summary>The smallest and the largest radius of the joints that move, in the world.</summary>
        private static (float least, float most) RadiiOf(Component chain, ReadContext context) => context.Shared((SystemId.DynamicBone, "radii", chain), () =>
        {
            // Only looking: what there is to tell about the component is told when it is read itself.
            var set = new ChainSet();
            using (var fields = new Fields(chain, null, set.Used, _ => { }))
                if (ReadChains(fields, chain.transform, set)) ReadRadius(fields, chain.transform, set);
            var radii = Segments(set).Select(b => b.Radius).DefaultIfEmpty(0f).ToList();
            return (radii.Min(), radii.Max());
        });

        /// <summary>
        /// Dynamic Bone goes on colliding with what is on an inactive object, and only looks at the component's own switch. True
        /// when that can be seen: something turned off the collider and not the chain as well.
        /// </summary>
        private static bool IsOffFor(Transform collider, IEnumerable<Transform> users, SourceRoot root)
        {
            var all = users.ToList();
            for (var t = collider; t && t != root.Root.transform; t = t.parent)
                if (!t.gameObject.activeSelf && all.Exists(u => !u.IsChildOf(t))) return true;
            return false;
        }

        private static Issue Inactive(Transform t) => On(t.gameObject, new Issue(IssueLevel.Warning, "ypcColliderInactive", "{0} is inactive. Only Dynamic Bone still collides with it", t.gameObject));
        private static Issue PlaneRadius() => new Issue(IssueLevel.Approximate, "ypcPlaneRadius", "The plane fits one bone radius only");

        #endregion

        #region Writing

        /// <summary>Planes depend on the bones that hit them and are planned by <see cref="CollidersOf"/>; this one is for bones without a radius.</summary>
        public IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, PlanContext context) => PlanCollider(collider, 0f, context);

        /// <param name="boneRadius">Only for a plane.</param>
        private IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, float boneRadius, PlanContext context)
        {
            var bone = collider.Bone;
            bool plane = collider.Shape == ColliderShape.Plane;
            if (!context.CanWrite(bone))
            {
                context.Report(On(bone, new Issue(IssueLevel.Lost, "ypcColliderOutside", "The collider on {0} is outside the converted object", bone) { Feature = Feature.Colliders }));
                return Array.Empty<ObjectRef>();
            }
            if (plane && TypeCheck.ToCreate(context.Types, PlaneType) == null)
            {
                context.Report(new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", collider.Shape, Id) { Feature = Feature.Colliders });
                return Array.Empty<ObjectRef>();
            }

            var type = context.TypeOf(plane ? PlaneType.FullName : ColliderType.FullName);
            var placed = NeedsObject(collider, out int axis, out bool negative) ? AddObject(collider, boneRadius, type, context)
                : OnBone(collider, boneRadius, axis, negative, type, context);
            var ops = context.Ops;
            ops.SetEnabled(placed, collider.Enabled);
            if (collider.Enabled && IsOffFor(bone, UsersOf(collider, context), context.Root)) context.Report(Inactive(bone));
            context.Handled(Feature.ColliderInside, Feature.ColliderTaper, Feature.ColliderSpheresOnly);
            return new[] { placed };
        }

        private static Vector3 AxisOf(ColliderSpec collider)
        {
            var along = collider.Shape == ColliderShape.Plane ? collider.Normal : collider.A - collider.B;
            return along.magnitude > 1e-6f ? along / along.magnitude : Vector3.zero;
        }

        /// <summary>Whether its direction is none of the axes of its bone, so that it needs an object of its own.</summary>
        private static bool NeedsObject(ColliderSpec collider, out int axis, out bool negative)
        {
            axis = 1;
            negative = false;
            return AxisOf(collider) != Vector3.zero && collider.Shape != ColliderShape.Sphere && !Shapes.IsLocalAxis(collider.Bone, AxisOf(collider), out axis, out negative);
        }

        private static ObjectRef OnBone(ColliderSpec collider, float boneRadius, int axis, bool negative, Type type, PlanContext context)
        {
            var bone = collider.Bone;
            var component = context.Ops.AddComponent(ObjectRef.To(bone.gameObject), type);
            float scale = Mathf.Max(ScaleOf(bone), 1e-6f);
            if (collider.Shape == ColliderShape.Plane)
                WriteBase(component, type, axis, bone.InverseTransformPoint(collider.A + collider.Normal * boneRadius), negative, context);
            else WriteShape(component, type, collider, axis, bone.InverseTransformPoint(collider.A), bone.InverseTransformPoint(collider.B), scale, context);
            return component;
        }

        /// <summary>The new object has the collider's direction as its Y axis. It stays in the chain it is under, so that one has to leave it out.</summary>
        private static ObjectRef AddObject(ColliderSpec collider, float boneRadius, Type type, PlanContext context)
        {
            var bone = collider.Bone;
            var turn = Shapes.Turn(Vector3.up, AxisOf(collider));
            var rotation = Quaternion.Inverse(bone.rotation) * turn;
            if (!Shapes.IsUniform(bone.lossyScale))
                context.Report(On(bone, new Issue(IssueLevel.Approximate, "ypcUnevenCollider", "{0} is scaled unevenly, so the collider has another shape", bone)));

            // Its scale is not there to be asked yet. X is what counts for radii, and Y is what the length is measured along.
            var matrix = bone.localToWorldMatrix * Matrix4x4.Rotate(rotation);
            float width = Mathf.Max(Mathf.Abs((Quaternion.Inverse(turn) * matrix.GetColumn(0)).x), 1e-6f), height = Mathf.Max(matrix.GetColumn(1).magnitude, 1e-6f);

            bool plane = collider.Shape == ColliderShape.Plane;
            var size = Sizes(collider, collider.RadiusA / width, collider.RadiusB / width, type, context);
            var center = plane ? collider.A + collider.Normal * boneRadius
                : (collider.A + collider.B) * 0.5f + turn * Vector3.up * ((size.a - size.b) * 0.5f * height);
            var added = context.Ops.AddObject(ObjectRef.To(bone), ChainWalk.ColliderName, bone.InverseTransformPoint(center), rotation, Vector3.one, HelperKind.Collider);
            var component = context.Ops.AddComponent(added.AsGameObject, type);
            WriteBase(component, type, 1, Vector3.zero, !plane && collider.Inside, context);
            if (!plane) WriteSizes(component, size, Vector3.Distance(collider.A, collider.B) / height, context);
            return component;
        }

        /// <param name="a">With <paramref name="b"/>, the centers of the ends in the space of the object.</param>
        private static void WriteShape(ObjectRef component, Type type, ColliderSpec collider, int axis, Vector3 a, Vector3 b, float scale, PlanContext context)
        {
            float radiusA = collider.RadiusA / scale, radiusB = collider.RadiusB / scale;
            // m_Radius is the one at the positive end.
            if (a[axis] < b[axis]) (a, b, radiusA, radiusB) = (b, a, radiusB, radiusA);
            if (collider.Shape == ColliderShape.Sphere || a == b)
            {
                WriteBase(component, type, axis, (a + b) * 0.5f, collider.Inside, context);
                WriteSizes(component, (Mathf.Max(radiusA, radiusB), 0f, 0f), 0f, context, sphere: true);
                return;
            }
            var size = Sizes(collider, radiusA, radiusB, type, context);
            WriteBase(component, type, axis, (a + b) * 0.5f + kAxes[axis] * ((size.a - size.b) * 0.5f), collider.Inside, context);
            WriteSizes(component, size, Vector3.Distance(a, b), context);
        }

        /// <summary>The radii of both ends as Dynamic Bone can have them, and what goes into m_Radius2.</summary>
        private static (float a, float b, float second) Sizes(ColliderSpec collider, float a, float b, Type type, PlanContext context)
        {
            if (collider.Shape != ColliderShape.Capsule || Mathf.Abs(a - b) <= 1e-4f * Mathf.Max(a, b)) return (a, a, 0f);
            // 0 is not a radius there either but stands for the same one as at the other end.
            if (Has(type, "m_Radius2") && Mathf.Abs(a - b) >= kLeastTaper && b > 0f) return (a, b, b);
            context.Report(new Issue(IssueLevel.Approximate, "ypcTaper", "The two ends of the capsule get the same radius"));
            float middle = (a + b) * 0.5f;
            return (middle, middle, middle);
        }

        private static void WriteBase(ObjectRef component, Type type, int axis, Vector3 center, bool inside, PlanContext context)
        {
            context.Ops.Set(component, "m_Direction", Whole(type, "m_Direction", axis));
            context.Ops.Set(component, "m_Center", FieldValue.Of(center));
            context.Ops.Set(component, "m_Bound", Whole(type, "m_Bound", inside ? 1 : 0));
        }

        private static void WriteSizes(ObjectRef component, (float a, float b, float second) size, float distance, PlanContext context, bool sphere = false)
        {
            context.Ops.Set(component, "m_Radius", FieldValue.Of(size.a));
            context.Ops.Set(component, "m_Radius2", FieldValue.Of(size.second), optional: true);
            context.Ops.Set(component, "m_Height", FieldValue.Of(sphere ? 0f : distance + size.a + size.b));
        }

        /// <summary>The objects of the chains that are converted and list the collider.</summary>
        private static IEnumerable<Transform> UsersOf(ColliderSpec collider, PlanContext context) =>
            context.Items.Where(i => i.Model is ChainSet set && set.Colliders.Contains(collider)).Select(i => i.Component.transform);

        #endregion
    }
}
