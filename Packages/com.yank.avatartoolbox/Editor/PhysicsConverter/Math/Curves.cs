using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Turns values of single bones into a field with a curve that multiplies it.</summary>
    public static class Curves
    {
        /// <summary>
        /// The field is the largest of the values, sign aside, so the curve stays between −1 and 1. No curve when they are all the
        /// same, and no keys where a straight line does it.
        /// </summary>
        /// <param name="within">How far a line may be off, as a share of the field.</param>
        public static CurveParam Fit(IReadOnlyList<(float t, float value)> samples, CurveAxis axis, float within = 1e-3f)
        {
            var points = Merge(samples);
            float value = 0f;
            foreach (var point in points)
                if (Mathf.Abs(point.value) > Mathf.Abs(value)) value = point.value;
            if (points.TrueForAll(p => Mathf.Abs(p.value - value) <= 1e-4f * Mathf.Abs(value))) return new CurveParam { Value = value };

            for (int i = 0; i < points.Count; i++) points[i] = (points[i].t, points[i].value / value);
            return new CurveParam { Value = value, Curve = Lines(Thin(points, within)), Axis = axis };
        }

        // Branches of the same depth are in the same place.
        private static List<(float t, float value)> Merge(IEnumerable<(float t, float value)> samples)
        {
            var points = new List<(float t, float value)>();
            int count = 0;
            foreach (var sample in samples.OrderBy(s => s.t))
            {
                if (points.Count > 0 && sample.t - points[points.Count - 1].t < 1e-3f)
                {
                    var last = points[points.Count - 1];
                    points[points.Count - 1] = (last.t, last.value + (sample.value - last.value) / ++count);
                    continue;
                }
                points.Add(sample);
                count = 1;
            }
            return points;
        }

        private static List<(float t, float value)> Thin(List<(float t, float value)> points, float within)
        {
            var kept = new List<(float t, float value)> { points[0] };
            for (int from = 0; from < points.Count - 1;)
            {
                int to = points.Count - 1;
                while (to > from + 1 && !IsStraight(points, from, to, within)) to--;
                kept.Add(points[to]);
                from = to;
            }
            return kept;
        }

        private static bool IsStraight(List<(float t, float value)> points, int from, int to, float within)
        {
            for (int i = from + 1; i < to; i++)
            {
                float line = Mathf.Lerp(points[from].value, points[to].value, (points[i].t - points[from].t) / (points[to].t - points[from].t));
                if (Mathf.Abs(line - points[i].value) > within) return false;
            }
            return true;
        }

        private static AnimationCurve Lines(List<(float t, float value)> points)
        {
            var keys = new Keyframe[points.Count];
            for (int i = 0; i < keys.Length; i++)
            {
                float before = Slope(Mathf.Max(i - 1, 0)), after = Slope(Mathf.Min(i, keys.Length - 2));
                keys[i] = new Keyframe(points[i].t, points[i].value, before, after);
            }
            return new AnimationCurve(keys) { preWrapMode = WrapMode.ClampForever, postWrapMode = WrapMode.ClampForever };

            float Slope(int i) => (points[i + 1].value - points[i].value) / (points[i + 1].t - points[i].t);
        }

        /// <summary>
        /// A field of a component that takes care of all of <paramref name="set"/>. The source's own curve is kept when it runs along
        /// the same axis and only has to be multiplied; otherwise the values of the bones are taken anew.
        /// </summary>
        /// <param name="value">What the field should be at a bone.</param>
        /// <param name="scale">The field over the value in <see cref="BoneSample"/>; NaN when it is not proportional.</param>
        public static CurveParam For(ChainSet set, ParamId id, CurveAxis targetAxis, Func<BoneSample, float> value, float scale)
        {
            var samples = new List<(float t, float value)>();
            foreach (var chain in set.Chains)
                foreach (var bone in chain.Bones)
                    // Only the radius belongs to the joint and not to the segment before it.
                    if (!bone.Anchored || id == ParamId.Radius) samples.Add((bone.Axis.At(targetAxis), value(bone)));

            if (set.Params.TryGetValue(id, out var source) && !float.IsNaN(source.Factor) && !float.IsNaN(scale) && (source.Curve == null || source.Axis == targetAxis))
            {
                var own = new CurveParam
                {
                    Value = source.Value * source.Factor * scale,
                    Curve = source.Curve != null ? CurveParam.Clone(source.Curve) : null,
                    Axis = source.Curve != null ? targetAxis : CurveAxis.None,
                };
                // It is not the same once something was clamped or combined.
                float most = samples.Count > 0 ? samples.Max(s => Mathf.Abs(s.value)) : 0f;
                if (samples.TrueForAll(s => Mathf.Abs(own.At(s.t) - s.value) <= 1e-3f * most)) return own;
            }
            return Fit(samples, targetAxis);
        }

        /// <summary>The same curve in a part of the range: what was at 0 and at 1 is at these places.</summary>
        public static AnimationCurve Squeeze(AnimationCurve curve, float from, float to)
        {
            var squeezed = CurveParam.Clone(curve);
            var keys = squeezed.keys;
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i].time = from + keys[i].time * (to - from);
                keys[i].inTangent /= to - from;
                keys[i].outTangent /= to - from;
            }
            squeezed.keys = keys;
            return squeezed;
        }
    }
}
