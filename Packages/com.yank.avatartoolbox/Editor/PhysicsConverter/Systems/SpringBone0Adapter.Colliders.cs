using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // There are only spheres, as many as needed in one group. A .vrm file keeps only the first group of an object, so colliders on
    // the same bone go into one where that does not let chains hit what they did not hit before.
    public sealed partial class SpringBone0Adapter
    {
        private const int kMostSpheres = 32;
        private const float kPlaneRadius = 1000f;

        public IReadOnlyList<ColliderSpec> ReadCollider(Component collider, ReadContext context)
        {
            var unsupported = TypeCheck.Unsupported(collider.GetType(), _group);
            if (unsupported != null)
            {
                context.Report(unsupported);
                return Array.Empty<ColliderSpec>();
            }
            var bone = collider.transform;
            float scale = SignedScale(bone);
            if (scale < Shapes.MaxScale(bone) * 0.99f)
                context.Report(SpringBones.About(new Issue(IssueLevel.Warning, "ypcMirrored", "{0} has a negative scale. The result may be mirrored", bone), bone.gameObject));

            // One log for the component: what it has to say is about all of them.
            var specs = new List<ColliderSpec>();
            var used = new FeatureLog();
            using (var fields = context.Open(collider, used))
            {
                int count = fields.Size("Colliders");
                for (int i = 0; i < count; i++)
                {
                    string sphere = SphereAt(i);
                    var spec = new ColliderSpec { System = Id, Source = collider, Part = i, Bone = bone, Shape = ColliderShape.Sphere };
                    spec.A = spec.B = bone.TransformPoint(fields.Vector(sphere + "Offset", Feature.None));
                    spec.RadiusA = spec.RadiusB = Mathf.Max(fields.Float(sphere + "Radius", Feature.None), 0f) * Mathf.Max(scale, 0f);
                    specs.Add(spec);
                }
                fields.Ignore("m_gizmoColor");
            }
            if (specs.Count > 0) specs[0].Used.Unread.AddRange(used.Unread);
            return specs;
        }

        private static string SphereAt(int index) => "Colliders.Array.data[" + index + "].";

        /// <summary>The largest of the three with their signs, which is what UniVRM multiplies the radius with.</summary>
        private static float SignedScale(Transform t)
        {
            var scale = t.lossyScale;
            return Mathf.Max(scale.x, scale.y, scale.z);
        }

        #region Writing

        /// <summary>A group to add, and what is in it.</summary>
        private sealed class Group
        {
            public ObjectRef Component;
            public List<ColliderSpec> Colliders;
        }

        public IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, PlanContext context)
        {
            if (!SpringBones.CanAddCollider(collider, Id, context)) return Array.Empty<ObjectRef>();
            if (collider.Inside)
            {
                // As one that keeps bones out it would do the opposite.
                context.Report(SpringBones.Lost(Feature.ColliderInside, Id));
                return Array.Empty<ObjectRef>();
            }
            int count = SpheresOf(collider).Count;
            if (collider.Shape == ColliderShape.Plane) context.Report(new Issue(IssueLevel.Approximate, "ypcPlaneAsSphere", "A plane becomes a very large sphere"));
            else if (count > 1) context.Report(new Issue(IssueLevel.Approximate, "ypcSphereRow", "A capsule becomes {0} spheres", count));
            context.Handled(Feature.ColliderTaper, Feature.ColliderSpheresOnly);

            var together = Together(collider, context, out bool isSecond);
            var group = GroupOf(together[0], together);
            // The users may have become fewer since that one was planned.
            if (!group.Colliders.Contains(collider)) group = GroupOf(collider, new List<ColliderSpec> { collider });
            if (isSecond || collider.Bone.GetComponents<MonoBehaviour>().Any(IsCollider))
                context.Report(SpringBones.About(new Issue(IssueLevel.Warning, "ypcSecondGroup", "{0} has two collider groups. A .vrm file keeps only the first", collider.Bone), collider.Bone.gameObject));
            return new[] { group.Component };

            Group GroupOf(ColliderSpec first, List<ColliderSpec> all) => context.Shared((Id, "group", first), shared => new Group { Component = AddGroup(all, shared), Colliders = all });
        }

        /// <summary>The colliders on the same bone that the same items use.</summary>
        /// <param name="isSecond">Others on this bone come before them.</param>
        private static List<ColliderSpec> Together(ColliderSpec collider, PlanContext context, out bool isSecond)
        {
            var sets = context.Items.Select(i => i.Model).OfType<ChainSet>().ToList();
            var users = new HashSet<ChainSet>(sets.Where(s => s.Colliders.Contains(collider)));
            var onBone = sets.SelectMany(s => s.Colliders).Distinct().Where(c => c == collider || c.Bone == collider.Bone && c.Enabled && !c.Inside).ToList();
            var together = onBone.FindAll(c => c == collider || users.SetEquals(sets.Where(s => s.Colliders.Contains(c))));
            if (together.Count == 0) together.Add(collider);
            isSecond = onBone.Count > 0 && onBone[0] != together[0];
            return together;
        }

        private ObjectRef AddGroup(List<ColliderSpec> colliders, PlanContext context)
        {
            var ops = context.Ops;
            var bone = colliders[0].Bone;
            var group = ops.AddComponent(ObjectRef.To(bone.gameObject), context.TypeOf(_group.FullName));
            var spheres = colliders.SelectMany(SpheresOf).ToList();
            float scale = SignedScale(bone);
            ops.Set(group, "Colliders", FieldValue.Size(spheres.Count));
            for (int i = 0; i < spheres.Count; i++)
            {
                ops.Set(group, SphereAt(i) + "Offset", FieldValue.Of(bone.InverseTransformPoint(spheres[i].center)));
                ops.Set(group, SphereAt(i) + "Radius", FieldValue.Of(spheres[i].radius / scale));
            }
            return group;
        }

        /// <summary>In the world.</summary>
        private static List<(Vector3 center, float radius)> SpheresOf(ColliderSpec collider)
        {
            var spheres = new List<(Vector3 center, float radius)>();
            float length = Vector3.Distance(collider.A, collider.B), least = Mathf.Min(collider.RadiusA, collider.RadiusB);
            if (collider.Shape == ColliderShape.Plane) spheres.Add((collider.A - collider.Normal * kPlaneRadius, kPlaneRadius));
            else if (collider.Shape == ColliderShape.Sphere || length < 1e-6f) spheres.Add((collider.A, Mathf.Max(collider.RadiusA, collider.RadiusB)));
            else
            {
                // No further apart than the smaller radius. A length that is just a multiple of it must not give one more.
                int steps = least * (kMostSpheres - 1) <= length ? kMostSpheres - 1 : Mathf.Max(Mathf.CeilToInt(length / least - 1e-4f), 1);
                for (int i = 0; i <= steps; i++)
                    spheres.Add((Vector3.Lerp(collider.A, collider.B, (float)i / steps), Mathf.Lerp(collider.RadiusA, collider.RadiusB, (float)i / steps)));
            }
            return spheres;
        }

        private List<FieldValue> GroupsFor(ChainSet set, PlanContext context)
        {
            if (!context.Options.ConvertColliders) return new List<FieldValue>();
            context.Handled(Feature.Colliders);
            var groups = set.Colliders.SelectMany(context.Colliders).Distinct().Select(FieldValue.Of).ToList();
            if (groups.Count > 0) SpringBones.ReportCapsules(set, Id, context);
            return groups;
        }

        #endregion
    }
}
