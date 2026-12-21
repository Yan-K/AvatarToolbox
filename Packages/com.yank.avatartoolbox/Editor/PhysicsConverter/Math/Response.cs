using System;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// How a single segment moves in one step: y' = (1 − Return)·(y + Keep·Δy + f). y is how far the tip is from rest, Δy how far
    /// it moved in the step before, and f what a steady force adds. 60 steps per second unless it was made by <see cref="AtRate"/>.
    /// </summary>
    public readonly struct Response
    {
        public readonly float Return, Keep;

        public Response(float ret, float keep)
        {
            Return = Share(ret);
            Keep = Share(keep);
        }

        /// <summary>From the other way to write it, a step of <paramref name="keepVelocity"/>·v − <paramref name="pull"/>·y.</summary>
        public static Response FromVelocityForm(float keepVelocity, float pull) =>
            pull >= 1f ? new Response(1f, 0f) : new Response(pull, keepVelocity / (1f - pull));

        /// <summary>
        /// The same movement over time with another number of steps per second. Keeps both eigenvalues of the step: taking the root
        /// of each number by itself changes how fast it swings. Fewer steps may not be able to do it, and then going back does not
        /// give the old values.
        /// </summary>
        public Response AtRate(float fromHz, float toHz)
        {
            if (fromHz == toHz || !(fromHz > 0f) || !(toHz > 0f)) return this;
            if (Return >= 1f) return new Response(1f, 0f);

            double sum = (1.0 - Return) * (1.0 + Keep), product = (1.0 - Return) * Keep, power = (double)fromHz / toHz;
            double newSum, newProduct, root = sum * sum - 4.0 * product;
            if (root < 0.0)
            {
                newProduct = Math.Pow(product, power);
                newSum = 2.0 * Math.Sqrt(newProduct) * Math.Cos(power * Math.Acos(sum / (2.0 * Math.Sqrt(product))));
            }
            else
            {
                root = Math.Sqrt(root);
                double large = (sum + root) / 2.0, small = Math.Max((sum - root) / 2.0, 0.0);
                newSum = Math.Pow(large, power) + Math.Pow(small, power);
                newProduct = Math.Pow(large * small, power);
            }
            double ret = Math.Min(Math.Max(1.0 - newSum + newProduct, 0.0), 1.0);
            return ret >= 1.0 ? new Response(1f, 0f) : new Response((float)ret, (float)(newProduct / (1.0 - ret)));
        }

        /// <summary>As a spring and a damper: the rate at which speed is lost in 1/s, and the strength of the spring in 1/s².</summary>
        public void Continuous(out float gamma, out float omegaSquared)
        {
            gamma = (float)(-60.0 * Math.Log(Math.Max((1.0 - Return) * Keep, 1e-9)));
            omegaSquared = 3600f * Return;
        }

        /// <summary><see cref="GravityPull.SagDegrees"/> of a force that moves the tip by <paramref name="step"/> meters in each step.</summary>
        public float SagDegrees(float step, float length) =>
            Return <= 0f || length <= 0f ? 90f : (float)Math.Atan(step * (1.0 - Return) / ((double)Return * length)) * Mathf.Rad2Deg;

        /// <summary>The reverse. Only up to 89.9°: from there on the angle says nothing about the force.</summary>
        public float Step(float sagDegrees, float length) =>
            (float)(Math.Tan(Math.Min(Math.Max(sagDegrees, 0.0), 89.9) * (Math.PI / 180.0)) * Return * length / Math.Max(1.0 - Return, 1e-4));

        // Not a number counts as 0.
        private static float Share(float value) => value > 0f ? Mathf.Min(value, 1f) : 0f;
    }
}
