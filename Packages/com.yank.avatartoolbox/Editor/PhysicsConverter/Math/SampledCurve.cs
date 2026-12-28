using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// A field with a curve as MagicaCloth2 uses it: it only keeps the values at 16 places and draws straight lines between them.
    /// So chains of different lengths can each have their own values in one component, as steps, as long as no two segments that
    /// need something else are between the same two places.
    /// </summary>
    public sealed class SampledCurve
    {
        public const int Count = 16;
        // Only decides about places that no bone is near.
        private const double kHold = 1e-5;
        private const int kMostRounds = 4000;

        private readonly float[] _values;

        private SampledCurve(float[] values) { _values = values; }

        /// <summary>What the component makes of a field.</summary>
        public static SampledCurve Of(CurveParam param)
        {
            var values = new float[Count];
            for (int i = 0; i < Count; i++) values[i] = param.At(i / (Count - 1f));
            return new SampledCurve(values);
        }

        public float At(float t)
        {
            var (place, share) = PlaceOf(t);
            return Mathf.Lerp(_values[place], _values[place + 1], share);
        }

        private static (int place, float share) PlaceOf(float t)
        {
            float x = Mathf.Clamp01(t) * (Count - 1);
            int place = Mathf.Min((int)x, Count - 2);
            return (place, x - place);
        }

        /// <summary>
        /// The values that come nearest to what every bone is to have, by least squares and between the least and the most of them.
        /// Where no bone is near it is that of the next segment, which makes the steps.
        /// </summary>
        /// <param name="wanted">For every bone where it is on the curve, how many segments it is from the root, and its value.</param>
        public static SampledCurve Steps(IReadOnlyList<(float t, int segment, float value)> wanted)
        {
            if (wanted.Count == 0) throw new ArgumentException("There are no bones.", nameof(wanted));
            float least = wanted.Min(w => w.value), most = wanted.Max(w => w.value);
            var start = new double[Count];
            for (int i = 0; i < Count; i++)
            {
                float t = i / (Count - 1f);
                int segment = wanted.OrderBy(w => Mathf.Abs(w.t - t)).First().segment;
                start[i] = wanted.Where(w => w.segment == segment).Average(w => (double)w.value);
            }

            // Every bone only has to do with the two places it is between, so this is all there is to the equations.
            var own = new double[Count];
            var next = new double[Count];
            var sum = new double[Count];
            for (int i = 0; i < Count; i++) (own[i], sum[i]) = (kHold, kHold * start[i]);
            foreach (var (t, _, value) in wanted)
            {
                var (place, share) = PlaceOf(t);
                double after = share, before = 1.0 - after;
                own[place] += before * before;
                own[place + 1] += after * after;
                next[place] += before * after;
                sum[place] += before * value;
                sum[place + 1] += after * value;
            }

            var values = (double[])start.Clone();
            double enough = 1e-7 * Math.Max(Math.Abs(least), Math.Abs(most));
            for (int round = 0; round < kMostRounds; round++)
            {
                double moved = 0.0;
                for (int i = 0; i < Count; i++)
                {
                    double rest = sum[i] - (i > 0 ? next[i - 1] * values[i - 1] : 0.0) - (i < Count - 1 ? next[i] * values[i + 1] : 0.0);
                    double value = Math.Min(Math.Max(rest / own[i], least), most);
                    moved = Math.Max(moved, Math.Abs(value - values[i]));
                    values[i] = value;
                }
                if (moved <= enough) break;
            }
            return new SampledCurve(Array.ConvertAll(values, v => (float)v));
        }

        /// <summary>A field with which the component gets exactly these values. No curve when they are all the same.</summary>
        public CurveParam ToParam(CurveAxis axis) => Curves.Fit(_values.Select((v, i) => (i / (Count - 1f), v)).ToList(), axis, 1e-6f);
    }
}
