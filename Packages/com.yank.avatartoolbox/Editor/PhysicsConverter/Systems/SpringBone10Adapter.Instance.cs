using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // The Vrm10Instance, which holds the springs of the whole avatar. Without one nothing can be converted; adding one is up to the user.
    public sealed partial class SpringBone10Adapter
    {
        private const string kLookAtType = "LookAt.LookAtType";
        private const int kExpression = 1, kLateUpdate = 2;

        /// <summary>Where the springs go.</summary>
        private sealed class Place
        {
            public ObjectRef Instance;
            /// <summary>The object the instance is on or will be on.</summary>
            public Transform On;
            /// <summary>Null when the instance is planned.</summary>
            public Component Existing;
        }

        /// <summary>The nearest instance above all of the bones, or a new one. Null when there is neither; the reason has been reported.</summary>
        private Place PlaceFor(List<Transform> bones, PlanContext context)
        {
            for (var t = bones[0]; t; t = t.parent)
            {
                var instance = SpringBones.Components(t, _instance.FullName).FirstOrDefault();
                if (!instance || !bones.TrueForAll(b => b.IsChildOf(t))) continue;
                return CanUse(instance, context) ? new Place { Instance = ObjectRef.To(instance), On = t, Existing = instance } : null;
            }
            if (!context.Options.AddVrmInstance)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcVrmMissing", "Needs a VRM instance. Turn on \"{0}\" in Settings", "ypcAddVrmInstance"));
                return null;
            }

            var animator = HumanAbove(bones);
            if (!animator)
            {
                context.Report(NoHuman());
                return null;
            }
            if (!context.CanWrite(animator.transform))
            {
                context.Report(SpringBones.About(new Issue(IssueLevel.Error, "ypcVrmOutside", "The Animator {0} is outside the converted object", animator.gameObject), animator));
                return null;
            }
            var added = NewInstance(animator, context);
            return added.IsNull ? null : new Place { Instance = added, On = animator.transform };
        }

        private static Issue NoHuman() => new Issue(IssueLevel.Error, "ypcVrmHumanoid", "VRM 1.0 needs a humanoid Animator. Use {0} for this object", SystemId.SpringBone0);

        private bool CanUse(Component instance, PlanContext context)
        {
            if (!context.CanWrite(instance.transform))
            {
                context.Report(SpringBones.Outside(instance.transform));
                return false;
            }
            // Its list takes the joints of its own package only.
            if (instance.GetType() != context.TypeOf(_instance.FullName))
            {
                context.Report(SpringBones.About(new Issue(IssueLevel.Error, "ypcOtherVrm", "The VRM instance belongs to another package ({0})", instance.GetType().Assembly.GetName().Name), instance));
                return false;
            }
            using (var fields = new SerializedObject(instance))
            {
                if (fields.FindProperty("UpdateType").intValue == 0) context.ReportOnce(NoUpdate(instance));
                if (fields.FindProperty("Vrm").objectReferenceValue) return true;
            }
            if (!context.Options.AddVrmInstance) context.ReportOnce(NoObject(instance));
            else
                context.Shared((Id, "object", instance), shared =>
                {
                    var made = NewObject(instance.name, shared);
                    shared.Ops.Set(ObjectRef.To(instance), "Vrm", FieldValue.Of(made));
                    return made;
                });
            return true;
        }

        private ObjectRef NewObject(string name, PlanContext context)
        {
            var made = context.Ops.CreateAsset(context.TypeOf(_object.FullName), name + " VRM10Object");
            // With the default it would turn the eye bones in every frame.
            context.Ops.Set(made, kLookAtType, FieldValue.OfEnum(kExpression));
            return made;
        }

        private static Animator HumanAbove(List<Transform> bones)
        {
            for (var t = bones[0]; t; t = t.parent)
            {
                var animator = t.GetComponent<Animator>();
                if (animator && animator.avatar && animator.avatar.isValid && animator.avatar.isHuman && bones.TrueForAll(b => b.IsChildOf(t))) return animator;
            }
            return null;
        }

        private (SystemId, string, Transform) InstanceKey(Transform on) => (Id, "instance", on);

        /// <summary>Planned once for all springs of an avatar. Null when its head can't be found; that has been reported.</summary>
        private ObjectRef NewInstance(Animator animator, PlanContext context) => context.Shared(InstanceKey(animator.transform), shared =>
        {
            var bones = HumanBones(animator);
            if (!bones.ContainsKey("Head"))
            {
                shared.Report(NoHuman());
                return ObjectRef.Null;
            }
            var ops = shared.Ops;
            var on = ObjectRef.To(animator.gameObject);
            // Before the instance: that one needs it and would bring its own.
            if (!SpringBones.Components(animator.transform, _humanoid.FullName).Any())
            {
                var humanoid = ops.AddComponent(on, shared.TypeOf(_humanoid.FullName));
                foreach (string bone in HumanTrait.BoneName.Select(FieldOf))
                    ops.Set(humanoid, "m_" + bone, FieldValue.Of(bones.TryGetValue(bone, out var t) ? ObjectRef.To(t) : ObjectRef.Null), optional: true);
            }
            var made = NewObject(animator.name, shared);
            var instance = ops.AddComponent(on, shared.TypeOf(_instance.FullName));
            ops.Set(instance, "Vrm", FieldValue.Of(made));
            ops.Set(instance, "UpdateType", FieldValue.OfEnum(kLateUpdate));
            ops.Set(instance, kGroups, FieldValue.Size(0));
            ops.Set(instance, kSprings, FieldValue.Size(0));
            shared.ReportOnce(SpringBones.About(new Issue(IssueLevel.Warning, "ypcVrmExtras", "The new VRM instance also runs expressions and look-at in Play Mode"), animator.gameObject));
            return instance;
        });

        /// <summary>Unity writes some of the names with spaces.</summary>
        private static string FieldOf(string humanName) => humanName.Replace(" ", string.Empty);

        /// <summary>By name, as the avatar itself has them. Animator.GetBoneTransform knows nothing of an object that never ran, such as one in a prefab file.</summary>
        private static Dictionary<string, Transform> HumanBones(Animator animator)
        {
            var human = animator.avatar.humanDescription.human;
            var named = ByName(animator.transform);
            // Clothes often bring bones of the same names. Those of the body are all under its hips.
            string hips = human.Where(b => b.humanName == "Hips").Select(b => b.boneName).FirstOrDefault();
            var body = hips != null && named.TryGetValue(hips, out var top) ? ByName(top) : named;

            var bones = new Dictionary<string, Transform>();
            foreach (var bone in human)
                if (body.TryGetValue(bone.boneName, out var t) || named.TryGetValue(bone.boneName, out t)) bones[FieldOf(bone.humanName)] = t;
            return bones;
        }

        private static Dictionary<string, Transform> ByName(Transform under)
        {
            var named = new Dictionary<string, Transform>();
            foreach (var t in under.GetComponentsInChildren<Transform>(true))
                if (!named.ContainsKey(t.name)) named.Add(t.name, t);
            return named;
        }
    }
}
