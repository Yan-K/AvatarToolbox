using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Capsules go from one point to another, so any collider fits on its bone as it is. A spring takes groups of them; here every
    // collider gets a group of its own.
    public sealed partial class SpringBone10Adapter
    {
        private const int kSphere = 0, kCapsule = 1, kPlane = 2, kSphereInside = 3, kCapsuleInside = 4;

        public IReadOnlyList<ColliderSpec> ReadCollider(Component collider, ReadContext context)
        {
            var unsupported = TypeCheck.Unsupported(collider.GetType(), _collider);
            if (unsupported != null)
            {
                context.Report(unsupported);
                return Array.Empty<ColliderSpec>();
            }
            var bone = collider.transform;
            var spec = new ColliderSpec { System = Id, Source = collider, Bone = bone };
            using (var fields = context.Open(collider, spec.Used))
            {
                int type = fields.Int("ColliderType", Feature.None);
                spec.A = spec.B = bone.TransformPoint(fields.Vector("Offset", Feature.None));
                if (type == kPlane)
                {
                    fields.Inactive("Radius", "Tail");
                    var normal = bone.TransformVector(fields.Vector("Normal", Feature.None));
                    spec.Shape = ColliderShape.Plane;
                    spec.Normal = normal.magnitude > 1e-9f ? normal / normal.magnitude : bone.up;
                    return new[] { spec };
                }

                fields.Inactive("Normal");
                spec.Inside = type == kSphereInside || type == kCapsuleInside;
                if (spec.Inside) spec.Used.Add(Feature.ColliderInside, "ColliderType");
                if (type == kCapsule || type == kCapsuleInside) spec.B = bone.TransformPoint(fields.Vector("Tail", Feature.None));
                else fields.Inactive("Tail");
                spec.Shape = spec.A == spec.B ? ColliderShape.Sphere : ColliderShape.Capsule;
                spec.RadiusA = spec.RadiusB = Mathf.Max(fields.Float("Radius", Feature.None), 0f) * RadiusScale(bone, spec.Inside);
            }
            return new[] { spec };
        }

        /// <summary>UniVRM does not scale the radius of the ones that keep bones inside.</summary>
        private static float RadiusScale(Transform bone, bool inside) => inside ? 1f : Shapes.MaxScale(bone);

        public IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, PlanContext context)
        {
            if (!SpringBones.CanAddCollider(collider, Id, context)) return Array.Empty<ObjectRef>();

            var bone = collider.Bone;
            bool plane = collider.Shape == ColliderShape.Plane, capsule = collider.Shape == ColliderShape.Capsule && collider.A != collider.B;
            float most = Mathf.Max(collider.RadiusA, collider.RadiusB), radius = capsule ? (collider.RadiusA + collider.RadiusB) * 0.5f : most;
            if (capsule && Mathf.Abs(collider.RadiusA - collider.RadiusB) > 0.01f * most)
                context.Report(new Issue(IssueLevel.Approximate, "ypcTaper", "The two ends of the capsule get the same radius") { Feature = Feature.ColliderTaper });

            var ops = context.Ops;
            var host = ObjectRef.To(bone.gameObject);
            var component = ops.AddComponent(host, context.TypeOf(_collider.FullName));
            int type = capsule ? collider.Inside ? kCapsuleInside : kCapsule : collider.Inside ? kSphereInside : kSphere;
            ops.Set(component, "ColliderType", FieldValue.OfEnum(plane ? kPlane : type));
            ops.Set(component, "Offset", FieldValue.Of(bone.InverseTransformPoint(collider.A)));
            ops.Set(component, "Tail", FieldValue.Of(capsule ? bone.InverseTransformPoint(collider.B) : Vector3.zero));
            ops.Set(component, "Radius", FieldValue.Of(plane ? 0f : radius / RadiusScale(bone, collider.Inside)));
            // The component makes its length 1 by itself, so it has to be written like that.
            ops.Set(component, "Normal", FieldValue.Of(plane ? bone.InverseTransformVector(collider.Normal).normalized : Vector3.up));

            var group = ops.AddComponent(host, context.TypeOf(_group.FullName));
            ops.Set(group, "Name", FieldValue.Of(bone.name));
            ops.SetArray(group, "Colliders", new[] { FieldValue.Of(component) });
            context.Handled(Feature.ColliderInside, Feature.ColliderTaper, Feature.ColliderSpheresOnly);
            return new[] { group };
        }

        /// <summary>The groups for the springs of a model. Each has to be in the instance's own list as well, or it is missing in a .vrm file.</summary>
        private List<FieldValue> GroupsFor(ChainSet set, Place place, PlanContext context)
        {
            var groups = new List<FieldValue>();
            if (!context.Options.ConvertColliders) return groups;
            context.Handled(Feature.Colliders);
            foreach (var collider in set.Colliders)
                foreach (var group in context.Colliders(collider))
                {
                    groups.Add(FieldValue.Of(group));
                    context.Shared((Id, "listed", group, place.Instance), shared =>
                    {
                        // There is nothing to list, or no list, if one of these fails.
                        shared.Colliders(collider);
                        if (!place.Existing) shared.Shared(InstanceKey(place.On), _ => place.Instance);
                        shared.Ops.Set(place.Instance, shared.Ops.Append(place.Instance, kGroups).At(), FieldValue.Of(group));
                        return true;
                    });
                }
            if (groups.Count > 0) SpringBones.ReportCapsules(set, Id, context);
            return groups;
        }
    }
}
