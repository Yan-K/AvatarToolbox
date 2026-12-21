using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Systems that move bones by the rules of PhysBone itself, whatever they call the fields: how the forces work, along what the
    /// curves run, how a limit is turned and how colliders scale.
    /// </summary>
    public abstract class PhysBoneRules : PhysBoneFamily
    {
        /// <summary>The rows of <see cref="PhysBoneFamily.ChainRules"/> with all that makes the forces, which only mean the same together.</summary>
        public const string ForceGroup = "forces";

        protected PhysBoneRules(TypeSpec chain, TypeSpec collider, PhysBoneNames chainNames = null, PhysBoneNames colliderNames = null)
            : base(chain, collider, chainNames, colliderNames) { }

        protected override CurveAxis SegmentAxis => CurveAxis.BoneIndex;
        protected override CurveAxis ImmobileAxis => CurveAxis.BoneIndex;
        protected override FalloffBasis Basis => FalloffBasis.BoneTotal;

        #region Forces

        public override PhysBoneMotion MotionOf(PhysBoneForce force, bool simplified, bool old, float length)
        {
            float stiffness = simplified ? 0f : old ? force.Stiffness / (1f + force.Stiffness) : force.Stiffness;
            // In Simplified mode spring is the share of the speed that is kept, whatever the pull is.
            float kept = simplified ? Mathf.Min(0.99f * force.Spring, 1f) : (1f - stiffness) * force.Spring * (1f - force.Pull);
            float pulled = simplified ? (1f - kept) * force.Pull : (1f - stiffness) * force.Pull;
            var response = Response.FromVelocityForm(kept, pulled);

            var motion = new PhysBoneMotion { Return = response.Return, Keep = response.Keep, Hold = pulled < 1f ? Mathf.Clamp01(stiffness / (1f - pulled)) : 0f };
            if (force.Gravity == 0f) return motion;
            if (old)
            {
                float moved = MovementOf(force.Gravity);
                motion.Gravity = moved / force.Pull;
                motion.Falloff = force.Falloff;
                motion.Acceleration = 3600f * moved * length * (simplified ? 1f - kept : 1f - stiffness) / Mathf.Max(1f - response.Return, 1e-4f);
            }
            else
            {
                motion.Gravity = TangentOf(force.Gravity);
                motion.Falloff = FalloffOf(force.Gravity, force.Falloff);
                motion.Return = ChainFit.FromFixedLength(pulled, motion.Gravity, motion.Falloff);
                motion.Acceleration = AccelerationOf(motion.Gravity, motion.Return, length);
            }
            return motion;
        }

        public override PhysBoneForce ForceOf(PhysBoneMotion motion)
        {
            float ret = ChainFit.ToFixedLength(motion.Return, motion.Gravity, motion.Falloff), stiffness = motion.Hold * (1f - ret), left = 1f - ret - stiffness;
            var force = new PhysBoneForce
            {
                Stiffness = stiffness,
                Pull = stiffness < 1f ? ret / (1f - stiffness) : 0f,
                // Stiffness takes speed away as well.
                Spring = left > 1e-6f ? motion.Keep * (1f - ret) / left : 0f,
            };
            SetGravity(ref force, motion);
            return force;
        }

        protected override float MostSpring => 1f;

        protected override SourceStep StepOf(bool simplified, bool old, IEnumerable<PhysBoneForce> forces)
        {
            var step = old ? SourceStep.Force : SourceStep.FixedLength;
            if (simplified) step |= SourceStep.RawMotion;
            // What falloff does there while the chain moves is not known.
            if (simplified && old && forces.Any(f => f.Gravity != 0f && f.Falloff != 0f)) step |= SourceStep.Unknown;
            return step;
        }

        #endregion

        #region Limits

        protected override Quaternion LimitBase(Vector3 direction) => Shapes.Turn(Vector3.up, direction);
        protected override Quaternion FromLimitRotation(Vector3 degrees) => Shapes.FromZyx(degrees);

        protected override Vector3 ToLimitRotation(Quaternion rotation, bool cone)
        {
            if (!cone) return Shapes.ToZyx(rotation);
            var middle = rotation * Vector3.up;
            return new Vector3(Mathf.Asin(Mathf.Clamp(middle.z, -1f, 1f)), 0f, Mathf.Atan2(-middle.x, middle.y)) * Mathf.Rad2Deg;
        }

        #endregion

        #region Colliders

        protected override void Measure(Transform bone, Quaternion rotation, ColliderShape shape, out Vector3 axis, out float along, out float around)
        {
            axis = bone.rotation * rotation * Vector3.up;
            along = around = Shapes.MaxScale(bone);
        }

        protected override Quaternion Aim(Transform bone, ColliderShape shape, Vector3 axis) => Quaternion.Inverse(bone.rotation) * Shapes.Turn(Vector3.up, axis);

        #endregion
    }
}
