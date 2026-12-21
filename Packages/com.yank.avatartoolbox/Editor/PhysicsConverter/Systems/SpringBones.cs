using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// What moves a segment in both versions of VRM, as their fields have it. Every second adds <see cref="Stiffness"/> towards
    /// rest and <see cref="Power"/> × <see cref="Direction"/>, both in meters; the bone is then put back to its length. So the same
    /// numbers do more to a shorter bone.
    /// </summary>
    internal struct SpringForce
    {
        public const string StiffnessPath = "m_stiffnessForce", PowerPath = "m_gravityPower", DirectionPath = "m_gravityDir", DragPath = "m_dragForce";
        // The names in Mirror.
        private const string StiffnessKey = "stiffnessForce", PowerKey = "gravityPower", DirectionKey = "gravityDir", DragKey = "dragForce";

        public float Stiffness, Power, Drag;
        /// <summary>Its length counts as well: neither version makes it 1.</summary>
        public Vector3 Direction;

        public Vector3 Gravity => Direction * Power;

        public static SpringForce Read(Fields fields, FeatureLog used)
        {
            var force = new SpringForce
            {
                Stiffness = fields.Float(StiffnessPath, Feature.Return, 0f),
                Power = fields.Float(PowerPath, Feature.Gravity, 0f),
                Direction = fields.Vector(DirectionPath, Feature.None),
                Drag = fields.Float(DragPath, Feature.Keep, 1f),
            };
            if (force.Gravity.x != 0f || force.Gravity.z != 0f) used.Add(Feature.GravityDirection, DirectionPath);
            return force;
        }

        /// <param name="length">Of the segment, see <see cref="SpringBones.LengthOf"/>.</param>
        /// <param name="rate">Steps per second.</param>
        public void Apply(BoneSample tip, float length, float rate)
        {
            float stiffness = Mathf.Max(Stiffness, 0f), perStep = rate * length;
            var response = new Response(stiffness > 0f ? stiffness / (stiffness + perStep) : 0f, 1f - Drag).AtRate(rate, 60f);
            tip.Return = response.Return;
            tip.Keep = response.Keep;

            float gravity = Gravity.magnitude;
            if (gravity == 0f) return;
            tip.Gravity.Add(new GravityPull
            {
                Direction = Gravity / gravity,
                SagDegrees = Mathf.Atan2(gravity, stiffness) * Mathf.Rad2Deg,
                Acceleration = rate * gravity,
            });
        }

        public Dictionary<string, FieldValue> ToMirror() => new Dictionary<string, FieldValue>
        {
            { StiffnessKey, FieldValue.Of(Stiffness) }, { PowerKey, FieldValue.Of(Power) }, { DirectionKey, FieldValue.Of(Direction) }, { DragKey, FieldValue.Of(Drag) },
        };

        public static SpringForce FromMirror(Dictionary<string, FieldValue> mirror) => new SpringForce
        {
            Stiffness = mirror[StiffnessKey].Float, Power = mirror[PowerKey].Float, Direction = mirror[DirectionKey].Vector3, Drag = mirror[DragKey].Float,
        };

        public void Write(ObjectRef component, OpWriter ops)
        {
            ops.Set(component, StiffnessPath, FieldValue.Of(Stiffness));
            ops.Set(component, PowerPath, FieldValue.Of(Power));
            ops.Set(component, DirectionPath, FieldValue.Of(Direction));
            ops.Set(component, DragPath, FieldValue.Of(Drag));
        }

        public bool Equals(SpringForce other) => Stiffness == other.Stiffness && Power == other.Power && Drag == other.Drag && Direction.Equals(other.Direction);
    }

    /// <summary>What the adapters of both versions of VRM share.</summary>
    internal static class SpringBones
    {
        /// <summary>How far a bone without children goes on in VRM 0.x, in meters before scaling.</summary>
        public const float TailLength = 0.07f;
        public const string JointType = "UniVRM10.VRM10SpringBoneJoint";

        /// <summary>A bone with the radius 0 still collides in these, and nowhere else.</summary>
        public static bool IsVrm(SystemId system) => system == SystemId.SpringBone0 || system == SystemId.SpringBone10;

        /// <summary>From a bone to its child as UniVRM measures it, in the bone's space but for the scale.</summary>
        public static Vector3 AxisOf(Transform child) => Vector3.Scale(child.localPosition, child.lossyScale);
        /// <summary>The same for a child that is only planned.</summary>
        public static Vector3 AxisOf(Transform bone, Vector3 localOffset) => Vector3.Scale(localOffset, bone.lossyScale);

        /// <summary>The length UniVRM simulates with. Not always the distance: it counts the child's own scale.</summary>
        public static float LengthOf(BoneSample head, BoneSample tip) =>
            !tip.Bone ? AxisOf(head.Bone, tip.LocalOffset).magnitude : tip.Bone.parent == head.Bone ? AxisOf(tip.Bone).magnitude : tip.Length;

        /// <summary>An end that this tool added in an earlier conversion. In VRM 1.0 it has a joint, like every bone of a spring.</summary>
        public static bool IsAddedEnd(Transform t) =>
            t.name.StartsWith(ChainWalk.EndName, StringComparison.Ordinal) && IsBare(t);
        /// <summary>Nothing is on it or under it, joints aside.</summary>
        public static bool IsBare(Transform t) => t.childCount == 0 && t.GetComponents<Component>().All(c => c is Transform || c && c.GetType().FullName == JointType);

        public static bool HasNoScale(Transform t)
        {
            var scale = t.lossyScale;
            return Mathf.Min(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)) < 1e-5f;
        }

        public static IEnumerable<MonoBehaviour> Components(Transform on, string fullName) => on.GetComponents<MonoBehaviour>().Where(c => c && c.GetType().FullName == fullName);

        public static Issue About(Issue issue, params Object[] objects)
        {
            issue.Objects.AddRange(objects);
            return issue;
        }

        public static Issue Outside(Transform t) => About(new Issue(IssueLevel.Error, "ypcTargetOutside", "{0} is outside the converted object", t.gameObject), t.gameObject);
        public static Issue NothingMoves(SystemId system) => new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", system);
        public static Issue Lost(Feature feature, SystemId system) => new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", feature, system) { Feature = feature };
        public static Issue Fork(SystemId system, Transform bone) =>
            About(new Issue(IssueLevel.Approximate, "ypcFork", "{1} turns differently in {0}, because it has several children", system, bone) { Feature = Feature.MultiChild }, bone.gameObject);

        /// <summary>
        /// The objects that turn the original off but not what is added to <paramref name="to"/>: from its own object up to where
        /// both meet. Those further up turn off both.
        /// </summary>
        public static List<GameObject> ObjectsAbove(GameObject host, Transform to)
        {
            var above = new List<GameObject>();
            for (var t = host.transform; t && !to.IsChildOf(t); t = t.parent) above.Add(t.gameObject);
            return above;
        }

        public static void ReportHostSwitches(IEnumerable<GameObject> above, ObjectRef movedTo, PlanContext context)
        {
            foreach (var o in above)
                context.Breaks(new BrokenBinding { Object = o, Type = typeof(GameObject), Property = "m_IsActive", Reason = BindingReason.HostNoLongerMatters, MovedTo = movedTo });
        }

        public static void WarnOfVrchat(SystemId target, PlanContext context)
        {
            if (context.Root.Root.GetComponentsInParent<MonoBehaviour>(true).Any(c => c && c.GetType().Name == "VRCAvatarDescriptor"))
                context.ReportOnce(new Issue(IssueLevel.Warning, "ypcNotOnVrchat", "VRChat removes {0} from avatars", target));
        }

        /// <summary>Both versions take the rest pose once, when they start.</summary>
        public static void ReportAnimatedRest(ChainSet set, SystemId target, PlanContext context)
        {
            var animated = !set.FollowsAnimation ? null : set.Chains.SelectMany(c => c.Bones).Where(b => b.Bone).Select(b => b.Bone.gameObject).FirstOrDefault(o => context.Animations.Has(o, typeof(Transform)));
            if (animated) context.Report(About(Lost(Feature.AnimatedRest, target), animated));
            else context.Handled(Feature.AnimatedRest);
        }

        /// <summary>Bones are spheres in both versions.</summary>
        public static void ReportCapsules(ChainSet set, SystemId target, PlanContext context)
        {
            if (!set.BonesAsSpheres) context.Report(new Issue(IssueLevel.Approximate, "ypcJointsOnly", "Only joints collide in {0}, not the length of the bones", target));
        }

        public static Issue Range(string path, float needed, float used) =>
            new Issue(IssueLevel.Approximate, "ypcForceRange", "{0} would need {1}. Uses {2}", ObjectNames.NicifyVariableName(path), needed, used);
        /// <summary>Nobody would notice less.</summary>
        public static bool IsOutOfRange(float needed, float used) => Mathf.Abs(needed - used) > 0.005f;

        /// <summary>A collider that can't be written at all; the reason has been reported.</summary>
        public static bool CanAddCollider(ColliderSpec collider, SystemId target, PlanContext context)
        {
            var bone = collider.Bone;
            if (!collider.Enabled)
            {
                context.Report(About(new Issue(IssueLevel.Warning, "ypcColliderOff", "The collider on {0} is off and was left out, because {1} has no switch for it", bone, target), bone.gameObject));
                return false;
            }
            if (!context.CanWrite(bone))
            {
                context.Report(About(new Issue(IssueLevel.Lost, "ypcColliderOutside", "The collider on {0} is outside the converted object", bone), bone.gameObject));
                return false;
            }
            if (!HasNoScale(bone)) return true;
            context.Report(About(new Issue(IssueLevel.Error, "ypcNoScale", "{0} has a scale of 0", bone), bone.gameObject));
            return false;
        }
    }
}
