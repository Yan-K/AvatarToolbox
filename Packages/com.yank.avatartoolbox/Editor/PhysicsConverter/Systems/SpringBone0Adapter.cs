using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// SpringBone of VRM 0.x. A component has one set of forces for all that is under its roots: nothing can be left out, and
    /// every bone without children turns as if it went on for 7 cm.
    /// This part reads; writing is in SpringBone0Adapter.Plan.cs and the colliders in SpringBone0Adapter.Colliders.cs.
    /// </summary>
    public sealed partial class SpringBone0Adapter : IMergingAdapter
    {
        private const string kRoots = "RootBones", kCenter = "m_center", kHitRadius = "m_hitRadius", kGroups = "ColliderGroups", kUpdate = "m_updateType", kComment = "m_comment";
        private const int kLateUpdate = 0, kFixedUpdate = 1, kManual = 2;

        // Another package carries a copy of UniVRM under its own assembly names. What is made of it is read, but nothing is added.
        private static readonly string[] kOfficial = { "VRM" };

        private readonly TypeSpec _spring = new TypeSpec("VRM.VRMSpringBone")
        {
            CreateIn = kOfficial,
            Essential = new[] { kRoots },
            Expected = new[]
            {
                kComment, SpringForce.StiffnessPath, SpringForce.PowerPath, SpringForce.DirectionPath, SpringForce.DragPath, kCenter, kHitRadius, kGroups, kUpdate,
            },
            NotSettings = new[] { kRoots, kComment, "m_gizmoColor", "m_drawGizmo" },
        };
        private readonly TypeSpec _group = new TypeSpec("VRM.VRMSpringBoneColliderGroup") { CreateIn = kOfficial, Expected = new[] { "Colliders.[].Offset", "Colliders.[].Radius" } };

        public SpringBone0Adapter() { Types = new[] { _spring, _group }; }

        public SystemId Id => SystemId.SpringBone0;
        public Category Category => Category.Physics;
        public string DisplayName => "SpringBone (VRM 0.x)";
        public IReadOnlyList<TypeSpec> Types { get; }

        public SystemStatus Check(ITypeFinder types) => TypeCheck.Status(types, Id, Types);

        public void Find(Component component, ScanContext context)
        {
            if (component.GetType().FullName != _spring.FullName) return;
            var unsupported = TypeCheck.Unsupported(component.GetType(), _spring);
            if (unsupported != null) context.Report(unsupported);
            else context.Add(component);
        }

        public bool IsCollider(Component component) => component && component.GetType().FullName == _group.FullName;

        public void Retire(SourceItem item, OriginalMode mode, PlanContext context)
        {
            if (mode == OriginalMode.Delete) context.Ops.Remove(ObjectRef.To(item.Component));
            else context.Ops.SetEnabled(ObjectRef.To(item.Component), false);
        }

        #region Reading

        public SourceModel Read(SourceItem item, ReadContext context)
        {
            var component = item.Component;
            var set = new ChainSet
            {
                System = Id,
                Host = component.gameObject,
                Enabled = ((Behaviour)component).enabled,
                Fork = ForkMode.First,
                Accumulates = true,
                NativeRate = 0f,
                BonesAsSpheres = true,
            };
            using (var fields = context.Open(component, set.Used))
            {
                if (!ReadChains(fields, set, context)) return null;
                ReadForces(fields, set, context);

                var center = fields.Reference<Transform>(kCenter, Feature.Inertia);
                if (center)
                {
                    set.Inertias.Add(new InertiaFollow { Reference = center });
                    foreach (var bone in set.Chains.SelectMany(c => c.Bones))
                        if (!bone.Anchored) bone.Follow = new[] { 1f };
                }
                foreach (var group in fields.References<Component>(kGroups, Feature.Colliders))
                    foreach (var spec in context.Colliders(group))
                        if (!set.Colliders.Contains(spec)) set.Colliders.Add(spec);
                fields.Ignore(kComment, "m_gizmoColor");
            }
            return set;
        }

        private bool ReadChains(Fields fields, ChainSet set, ReadContext context)
        {
            var roots = fields.References<Transform>(kRoots, Feature.None).Where(r => r).Distinct().ToList();
            if (roots.Count == 0)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNoRoot", "No root is set, so it does nothing"));
                return false;
            }
            // The direction of the 7 cm is taken from the parent. Without one the whole component stops with an exception.
            if (roots.Exists(r => !r.parent && r.childCount == 0))
            {
                context.Report(SpringBones.NothingMoves(Id));
                return false;
            }
            if (roots.Count == 1) set.RootField = roots[0];

            var rules = new WalkRules { Fork = ForkMode.First, End = (bone, _) => TailOf(bone) };
            foreach (var root in roots)
            {
                if (roots.Exists(r => r != root && root.IsChildOf(r)))
                    context.Report(SpringBones.About(new Issue(IssueLevel.Warning, "ypcSharedChain", "{0} moves some of the same bones", root.gameObject), root.gameObject));
                var chain = ChainWalk.Build(root, rules, set.ImpliedExclusions);
                if (chain.Bones.Count > 1) set.Chains.Add(chain);
            }
            if (set.Chains.Count == 0)
            {
                context.Report(SpringBones.NothingMoves(Id));
                return false;
            }
            ChainWalk.FillAxes(set);
            if (set.Chains.Exists(c => c.Bones.Exists(b => !b.Bone))) set.Used.Add(Feature.EndBone, kRoots);
            return true;
        }

        /// <summary>Where a bone without children goes on to, in its own space. Null when it has no direction to go by, and then it does not turn.</summary>
        private static Vector3? TailOf(Transform bone)
        {
            if (!bone.parent) return null;
            var direction = (bone.position - bone.parent.position).normalized;
            return direction == Vector3.zero ? (Vector3?)null : bone.InverseTransformPoint(bone.position + direction * (SpringBones.TailLength * Shapes.MaxScale(bone)));
        }

        private void ReadForces(Fields fields, ChainSet set, ReadContext context)
        {
            var force = SpringForce.Read(fields, set.Used);
            float radius = Mathf.Max(fields.Float(kHitRadius, Feature.Radius, 0f), 0f), rate = 60f;
            int update = fields.Int(kUpdate, Feature.None, kLateUpdate);
            // What the numbers do depends on the length of a step, so with another one than everywhere else they can't be copied.
            bool mirrors = update != kFixedUpdate;
            if (mirrors) set.Mirror = new Mirror(Mirror.Vrm);
            else set.NativeRate = rate = 1f / Time.fixedDeltaTime;
            if (update == kManual) context.Report(new Issue(IssueLevel.Warning, "ypcManualUpdate", "Another script updates this spring bone"));

            foreach (var chain in set.Chains)
                foreach (var bone in chain.Bones)
                {
                    var head = bone.Parent >= 0 ? chain.Bones[bone.Parent] : bone;
                    bone.Radius = radius * Shapes.MaxScale(head.Bone);
                    if (bone.Anchored) continue;
                    force.Apply(bone, SpringBones.LengthOf(head, bone), rate);
                    if (mirrors) bone.Mirror = force.ToMirror();
                }
        }

        #endregion
    }
}
