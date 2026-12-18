using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// SpringBone of VRM 1.0. Every joint is a component on its bone, but which joints make up a spring is in a list of the
    /// Vrm10Instance, and only that moves anything. So the list is what is read and written, and a source item is one entry of it.
    /// A joint has the settings for the segment to the next joint; the last one is only an end.
    /// This part reads; writing is in SpringBone10Adapter.Plan.cs, the instance in SpringBone10Adapter.Instance.cs and the colliders
    /// in SpringBone10Adapter.Colliders.cs.
    /// </summary>
    public sealed partial class SpringBone10Adapter : IPhysicsAdapter
    {
        private const string kSprings = "SpringBone.Springs", kGroups = "SpringBone.ColliderGroups";
        private const string kJoints = "Joints", kSpringGroups = "ColliderGroups", kCenter = "Center", kName = "Name";
        private const string kRadius = "m_jointRadius", kLimit = "m_anglelimitType", kLimitOffset = "m_limitSpaceOffset", kPitch = "m_pitch", kYaw = "m_yaw";

        // Another package carries a copy of UniVRM under its own assembly names. What is made of it is read, but nothing is added.
        private static readonly string[] kOfficial = { "VRM10" };

        private readonly TypeSpec _instance = new TypeSpec("UniVRM10.Vrm10Instance")
        {
            CreateIn = kOfficial,
            Required = new[]
            {
                "Vrm", "UpdateType", kGroups, kSprings + ".[]." + kName, kSprings + ".[]." + kSpringGroups, kSprings + ".[]." + kJoints, kSprings + ".[]." + kCenter,
            },
        };
        private readonly TypeSpec _joint = new TypeSpec(SpringBones.JointType)
        {
            CreateIn = kOfficial,
            Required = new[] { SpringForce.StiffnessPath, SpringForce.PowerPath, SpringForce.DirectionPath, SpringForce.DragPath, kRadius },
            Optional = new[] { kLimit, kLimitOffset, kPitch, kYaw },
        };
        private readonly TypeSpec _collider = new TypeSpec("UniVRM10.VRM10SpringBoneCollider") { CreateIn = kOfficial, Required = new[] { "ColliderType", "Offset", "Radius", "Tail", "Normal" } };
        private readonly TypeSpec _group = new TypeSpec("UniVRM10.VRM10SpringBoneColliderGroup") { CreateIn = kOfficial, Required = new[] { "Name", "Colliders" } };
        private readonly TypeSpec _object = new TypeSpec("UniVRM10.VRM10Object") { CreateIn = kOfficial, Required = new[] { kLookAtType } };
        private readonly TypeSpec _humanoid = new TypeSpec("UniHumanoid.Humanoid") { Required = new[] { "m_Head", "m_Hips" } };

        public SpringBone10Adapter() { Types = new[] { _instance, _joint, _collider, _group, _object, _humanoid }; }

        public SystemId Id => SystemId.SpringBone10;
        public Category Category => Category.Physics;
        public string DisplayName => "SpringBone (VRM 1.0)";
        public IReadOnlyList<TypeSpec> Types { get; }

        public SystemStatus Check(ITypeFinder types) => TypeCheck.Status(types, Id, Types);

        private static bool IsA(Component component, TypeSpec type) => component && component.GetType().FullName == type.FullName;
        private static string At(int spring) => kSprings + ".Array.data[" + spring + "]";

        #region Finding

        /// <summary>The components an entry of the list refers to, each once and without the empty places.</summary>
        private sealed class Spring
        {
            public Component Instance;
            public int Index;
            public List<Component> Joints, Groups;

            /// <summary>One joint is an end without a beginning.</summary>
            public bool Moves => Joints.Count > 1;
        }

        private static List<Spring> SpringsOf(Component instance)
        {
            var springs = new List<Spring>();
            using (var fields = new SerializedObject(instance))
            {
                var list = fields.FindProperty(kSprings);
                for (int i = 0; list != null && i < list.arraySize; i++)
                {
                    var spring = list.GetArrayElementAtIndex(i);
                    springs.Add(new Spring { Instance = instance, Index = i, Joints = ListOf(spring.FindPropertyRelative(kJoints)), Groups = ListOf(spring.FindPropertyRelative(kSpringGroups)) });
                }
            }
            return springs;
        }

        private static List<Component> ListOf(SerializedProperty list)
        {
            var components = new List<Component>();
            for (int i = 0; list != null && i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue is Component component && component && !components.Contains(component)) components.Add(component);
            return components;
        }

        private IEnumerable<Component> InstancesIn(SourceRoot root) => root.Root.GetComponentsInChildren<MonoBehaviour>(true).Where(c => IsA(c, _instance));

        public void Find(Component component, ScanContext context)
        {
            if (!IsA(component, _instance)) return;
            var unsupported = TypeCheck.Unsupported(component.GetType(), _instance);
            if (unsupported != null)
            {
                context.Report(unsupported);
                return;
            }
            var springs = SpringsOf(component);
            foreach (var spring in springs)
                if (spring.Moves) context.Add(component, spring.Index);

            var used = new HashSet<Component>(springs.SelectMany(s => s.Joints));
            var loose = component.GetComponentsInChildren<MonoBehaviour>(true)
                .Where(c => IsA(c, _joint) && !used.Contains(c) && c.GetComponentsInParent<MonoBehaviour>(true).First(i => IsA(i, _instance)) == component).ToArray();
            if (loose.Length > 0) context.Report(SpringBones.About(new Issue(IssueLevel.Note, "ypcLooseJoints", "Joints that no spring uses: {0}", loose.Length), loose));
        }

        public bool IsCollider(Component component) => IsA(component, _collider);

        #endregion

        #region Reading

        public SourceModel Read(SourceItem item, ReadContext context)
        {
            var set = new ChainSet
            {
                System = Id,
                Enabled = ((Behaviour)item.Component).enabled,
                Fork = ForkMode.First,
                Accumulates = true,
                NativeRate = 0f,
                BonesAsSpheres = true,
                Mirror = new Mirror(Mirror.Vrm),
            };
            List<Component> joints, groups;
            using (var fields = context.Open(item.Component, set.Used))
            {
                string spring = At(item.Element) + ".";
                joints = fields.References<Component>(spring + kJoints, Feature.None).Where(j => j).Distinct().ToList();
                groups = fields.References<Component>(spring + kSpringGroups, Feature.None).Where(g => g).Distinct().ToList();
                var center = fields.Reference<Transform>(spring + kCenter, Feature.Inertia);
                if (center) set.Inertias.Add(new InertiaFollow { Reference = center });

                if (!fields.Reference<UnityEngine.Object>("Vrm", Feature.None)) context.Report(NoObject(item.Component));
                if (fields.Int("UpdateType", Feature.None) == 0) context.Report(NoUpdate(item.Component));
                // The other springs are items of their own.
                fields.Size(kSprings);
                fields.Ignore(kGroups, "DrawLookAtGizmo", "LookAtTarget", "LookAtTargetType");
            }
            var problem = joints.Count < 2 ? SpringBones.NothingMoves(Id) : TypeCheck.Unsupported(joints[0].GetType(), _joint);
            if (problem != null)
            {
                context.Report(problem);
                return null;
            }

            set.Host = joints[0].gameObject;
            ReadChain(joints, set, context);
            ReadSurroundings(joints, set, context);
            foreach (var group in groups) ReadGroup(group, set, context);
            return set;
        }

        private static Issue NoObject(Component instance) =>
            SpringBones.About(new Issue(IssueLevel.Warning, "ypcVrmNoObject", "The VRM instance has no VRM object, so nothing moves"), instance);
        private static Issue NoUpdate(Component instance) =>
            SpringBones.About(new Issue(IssueLevel.Warning, "ypcVrmNoUpdate", "The VRM instance does not update by itself"), instance);

        private static void ReadChain(List<Component> joints, ChainSet set, ReadContext context)
        {
            var chain = new Chain { Root = joints[0].transform };
            for (int i = 0; i < joints.Count; i++)
            {
                var bone = joints[i].transform;
                var sample = new BoneSample { Bone = bone, Parent = i - 1, Depth = i, Position = bone.position, Anchored = i == 0, Rotates = i < joints.Count - 1 };
                chain.Bones.Add(sample);
                if (i == 0) continue;
                var head = chain.Bones[i - 1];
                sample.Length = Vector3.Distance(head.Position, sample.Position);
                if (set.Inertias.Count > 0) sample.Follow = new[] { 1f };
                ReadJoint(joints[i - 1], head, sample, set, context);
            }
            // The head does not collide here, but where bones are capsules the first one starts with it.
            chain.Bones[0].Radius = chain.Bones[1].Radius;
            set.Chains.Add(chain);
            ChainWalk.FillAxes(set);
        }

        private static void ReadJoint(Component joint, BoneSample head, BoneSample tip, ChainSet set, ReadContext context)
        {
            using (var fields = context.Open(joint, set.Used))
            {
                var force = SpringForce.Read(fields, set.Used);
                force.Apply(tip, SpringBones.AxisOf(tip.Bone).magnitude, 60f);
                tip.Mirror = force.ToMirror();
                tip.Radius = Mathf.Max(fields.Float(kRadius, Feature.Radius, 0f), 0f);
                if (fields.Has(kLimit)) tip.Limit = ReadLimit(fields, LimitBase(head, tip), set.Used);
            }
        }

        /// <summary>The frame of an angle limit that is not turned: the shortest way from +Y to the next joint.</summary>
        private static Quaternion LimitBase(BoneSample head, BoneSample tip)
        {
            var axis = tip.Bone ? SpringBones.AxisOf(tip.Bone) : SpringBones.AxisOf(head.Bone, tip.LocalOffset);
            return axis.magnitude > 1e-6f ? Shapes.Turn(Vector3.up, axis / axis.magnitude) : Quaternion.identity;
        }

        private static AngleLimit ReadLimit(Fields fields, Quaternion frame, FeatureLog used)
        {
            int kind = fields.Int(kLimit, Feature.None);
            float pitch = fields.Float(kPitch, Feature.None);
            // A cone this wide is no limit.
            if (kind < 1 || kind > 3 || kind == (int)LimitShape.Cone && pitch >= Mathf.PI - 1e-5f)
            {
                fields.Inactive(kLimitOffset, kYaw);
                return null;
            }
            used.Add(kind == (int)LimitShape.Cone ? Feature.LimitCone : kind == (int)LimitShape.Hinge ? Feature.LimitHinge : Feature.LimitPolar, kLimit);
            var limit = new AngleLimit
            {
                Shape = (LimitShape)kind,
                MaxDegrees = Mathf.Clamp(pitch * Mathf.Rad2Deg, 0f, 180f),
                Frame = frame * fields.Rotation(kLimitOffset, Feature.LimitRotation),
            };
            if (limit.Shape == LimitShape.Polar) limit.MaxYawDegrees = Mathf.Clamp(fields.Float(kYaw, Feature.None) * Mathf.Rad2Deg, 0f, 180f);
            else fields.Inactive(kYaw);
            return limit;
        }

        /// <summary>What hangs on the joints without being one, and what is wrong with them.</summary>
        private void ReadSurroundings(List<Component> joints, ChainSet set, ReadContext context)
        {
            var bones = joints.ConvertAll(j => j.transform);
            var skipped = new List<Transform>();
            for (int i = 0; i < bones.Count; i++)
            {
                var next = i + 1 < bones.Count ? bones[i + 1] : null;
                // The way down to the next joint.
                var way = new List<Transform>();
                if (next && next.IsChildOf(bones[i]))
                    for (var t = next.parent; t != bones[i]; t = t.parent) way.Add(t);
                else if (next) skipped.Add(next);
                skipped.AddRange(way);
                foreach (var bone in way.Append(bones[i]))
                    foreach (Transform child in bone)
                        if (child != next && !way.Contains(child) && !set.Exclusions.Contains(child)) set.Exclusions.Add(child);
            }
            if (skipped.Count > 0)
                context.Report(SpringBones.About(new Issue(IssueLevel.Warning, "ypcSkippedBones", "The joints skip {0}", string.Join(", ", skipped.Select(t => t.name))), skipped.ToArray<UnityEngine.Object>()));

            var times = context.Shared((Id, "joints", context.Root.Root), () =>
                context.Components(_instance.FullName).SelectMany(SpringsOf).SelectMany(s => s.Joints).GroupBy(j => j).ToDictionary(g => g.Key, g => g.Count()));
            var twice = joints.Find(j => times.TryGetValue(j, out int count) && count > 1);
            if (twice) context.Report(Twice(IssueLevel.Warning, twice.transform));
        }

        private static Issue Twice(IssueLevel level, Transform bone) =>
            SpringBones.About(new Issue(level, "ypcJointTwice", "{0} would be in two springs, which stops every spring in the scene", bone), bone.gameObject);

        private static void ReadGroup(Component group, ChainSet set, ReadContext context)
        {
            List<Component> colliders;
            using (var fields = context.Open(group, set.Used))
            {
                colliders = fields.References<Component>("Colliders", Feature.Colliders);
                fields.Ignore("Name");
            }
            foreach (var collider in colliders)
                foreach (var spec in context.Colliders(collider))
                    if (!set.Colliders.Contains(spec)) set.Colliders.Add(spec);
        }

        #endregion

        #region Originals

        /// <summary>A joint can't be turned off, and the instance does more than springs. So the spring leaves the list.</summary>
        public void Retire(SourceItem item, OriginalMode mode, PlanContext context)
        {
            context.Ops.RemoveElement(ObjectRef.To(item.Component), kSprings, item.Element);
            if (mode == OriginalMode.KeepDisabled)
                context.Report(SpringBones.About(new Issue(IssueLevel.Warning, "ypcSpringRemoved", "A spring has no switch, so it is removed from the list"), item.Component));

            var instances = InstancesIn(context.Root).ToList();
            var springs = instances.SelectMany(SpringsOf).ToList();
            var own = springs.Find(s => s.Instance == item.Component && s.Index == item.Element);
            var converted = new HashSet<(Component, int)>(context.Items.Select(i => (i.Component, i.Element)));
            foreach (var joint in own.Joints)
                if (!springs.Exists(s => s.Joints.Contains(joint) && !converted.Contains((s.Instance, s.Index))))
                    context.Breaks(new BrokenBinding { Object = joint.gameObject, Type = joint.GetType(), Reason = BindingReason.ComponentReplaced });

            if (mode != OriginalMode.Delete) return;
            foreach (var joint in own.Joints) RetireShared(joint, s => s.Joints.Contains(joint), ops => ops.Remove(ObjectRef.To(joint)));
            foreach (var group in own.Groups)
                RetireShared(group, s => s.Groups.Contains(group), ops =>
                {
                    foreach (var listing in instances)
                        foreach (int index in PlacesOf(group, listing)) ops.RemoveElement(ObjectRef.To(listing), kGroups, index);
                    ops.Remove(ObjectRef.To(group));
                });

            void RetireShared(Component shared, Predicate<Spring> uses, Action<OpWriter> write)
            {
                var users = springs.FindAll(uses);
                // An empty place in any spring stops all of them, also in one that does not move anything itself.
                if (users.Exists(s => !s.Moves)) return;
                context.RetireShared(shared, other => users.Exists(s => s.Instance == other.Component && s.Index == other.Element), write);
            }
        }

        private static List<int> PlacesOf(Component group, Component instance)
        {
            var places = new List<int>();
            using (var fields = new SerializedObject(instance))
            {
                var list = fields.FindProperty(kGroups);
                for (int i = 0; list != null && i < list.arraySize; i++)
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == group) places.Add(i);
            }
            return places;
        }

        #endregion
    }
}
