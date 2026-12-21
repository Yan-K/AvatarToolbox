using System;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>The fields of JigglePhysics that make a segment move, with their curves applied.</summary>
    public struct JiggleForce
    {
        /// <summary>Its square is the share of the way back to rest in each step.</summary>
        public float Stiffness;
        /// <summary>The share of the speed lost in each step: of the speed relative to the joint before it, and of the speed of that joint.</summary>
        public float Drag, AirDrag;
        /// <summary>Times 9.81 m/s² downwards, whatever the project's gravity is.</summary>
        public float Gravity;
    }

    /// <summary>What such fields do, in the terms of <see cref="BoneSample"/>.</summary>
    public struct JiggleMotion
    {
        public float Return, Keep;
        /// <summary>Without a sign: which way gravity goes is up to the field.</summary>
        public float SagDegrees, Acceleration;
        /// <summary>0–1: the share of the root's movement that all bones make at once.</summary>
        public float Follow;
    }

    /// <summary>
    /// Between the two. JigglePhysics adds gravity to the movement and then goes back to rest by a share of the way, the same step
    /// as in <see cref="Response"/>. But it takes one in every physics step of the project and not 60 per second.
    /// </summary>
    public static class JiggleMath
    {
        private const float kGravity = 9.81f;
        // Less than this can't be told from no way back at all.
        private const float kLeastReturn = 1e-4f;
        // With all of it there would be no way left for gravity to act.
        private const float kMostReturn = 0.95f;
        // Where the fading strength of soften is taken at the least: how far the tip is from rest at 10°, in lengths.
        private const float kLeastBend = 0.1743115f;

        /// <param name="soften">0–1: how much weaker the way back is near the rest pose.</param>
        /// <param name="before">The length from the fixed joint to this segment, in meters.</param>
        /// <param name="rate">Steps per second.</param>
        public static JiggleMotion MotionOf(JiggleForce force, float soften, float ignoreRootMotion, float before, float length, float rate)
        {
            float step = Mathf.Abs(force.Gravity) * kGravity / (rate * rate);
            // The speed of the tip is that of the joint before it and its own on top. How they mix depends on where along the chain it is.
            float whole = before + length;
            float drag = whole > 0f ? (force.AirDrag * before + force.Drag * length) / whole : force.Drag;
            var native = new Response(ReturnOf(force.Stiffness, soften, step, length), 1f - drag);
            var response = native.AtRate(rate, 60f);
            return new JiggleMotion
            {
                Return = response.Return,
                Keep = response.Keep,
                SagDegrees = step == 0f || native.Return >= 1f ? 0f : native.Return < 1e-6f ? 90f : native.SagDegrees(step, length),
                Acceleration = 3600f * StepAt(native, response, step, rate, 60f),
                // With less drag on the movement of the joint before it, a segment falls behind less when everything moves.
                Follow = 1f - (1f - ignoreRootMotion) * (drag > 0f ? Mathf.Min(1f, force.AirDrag / drag) : 1f),
            };
        }

        private static float ReturnOf(float stiffness, float soften, float step, float length)
        {
            float most = stiffness * stiffness, power = soften * soften;
            if (power == 0f) return most;
            // How strong it is depends on how far it hangs down, and that on how strong it is.
            float low = 0f, high = 1f;
            for (int i = 0; i < 40; i++)
            {
                float middle = (low + high) * 0.5f, ret = most * Mathf.Pow(middle, power);
                float sag = Mathf.Atan(step * (1f - ret) / Mathf.Max(ret * length, 1e-9f));
                if (2f * Mathf.Sin(sag * 0.5f) > middle) low = middle;
                else high = middle;
            }
            return most * Mathf.Pow(Mathf.Max(low, kLeastBend), power);
        }

        /// <summary>The fields for a segment, all within their ranges.</summary>
        /// <param name="motion">At 60 steps per second.</param>
        /// <param name="step">Gravity in meters per step of 1/60 s, positive = down.</param>
        /// <param name="needed">What they would have to be.</param>
        public static JiggleForce ForceOf(Response motion, float step, float rate, out JiggleForce needed)
        {
            var own = motion.AtRate(60f, rate);
            float ret = step != 0f && motion.Return < 1f ? Mathf.Min(own.Return, kMostReturn) : own.Return;
            var force = new JiggleForce { Stiffness = Mathf.Sqrt(ret), Drag = 1f - own.Keep, AirDrag = 1f - own.Keep };
            force.Gravity = StepAt(motion, new Response(ret, own.Keep), step, 60f, rate) * rate * rate / kGravity;

            needed = force;
            needed.Stiffness = Mathf.Sqrt(own.Return);
            // Fewer steps per second may have to keep more than all of the speed.
            if (own.Return < 1f) needed.Drag = needed.AirDrag = 1f - (float)(Math.Pow((1.0 - motion.Return) * motion.Keep, 60.0 / rate) / (1.0 - own.Return));
            return force;
        }

        /// <summary>
        /// What a steady force has to move the tip by in each step so that it hangs the same at another rate. Without any way back
        /// there is no sag to go by, and it is the speed it falls at in the end that is kept.
        /// </summary>
        private static float StepAt(Response from, Response to, float step, float fromHz, float toHz)
        {
            if (from.Return >= 1f) return 0f;
            if (from.Return >= kLeastReturn) return step * to.Return * (1f - from.Return) / (from.Return * Mathf.Max(1f - to.Return, 1e-4f));
            float longer = fromHz / toHz;
            return step * longer * (from.Keep < 1f ? (1f - to.Keep) / (1f - from.Keep) : longer);
        }
    }
}
