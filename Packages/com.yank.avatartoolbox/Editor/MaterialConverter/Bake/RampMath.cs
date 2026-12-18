using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.MaterialConverter.Bake
{
    /// <summary>Between shadow borders and a ramp, both ways. A ramp is what the base color is multiplied by; from left to right h goes from 0 to 1 (half Lambert, dark to bright).</summary>
    internal static class RampMath
    {
        public const int Width = 256;

        // ── Borders → ramp ──

        /// <summary>The formula of model.md §2.2 without what differs from place to place: maps count with their average color, masks not at all.</summary>
        public static Func<float, Vector3> Eval(ToonShadeBlock shade, ColorValue averageAlbedo)
        {
            var steps = shade.steps;
            if (steps.Count == 0) return _ => Vector3.one;
            Vector3[] colors = null;
            float strength = (shade.strength == null ? 1f : shade.strength.Constant) * steps[0].strength;
            return h =>
            {
                colors = colors ?? steps.Select(s => Ratio(s, averageAlbedo)).ToArray();   // only now: it may have to look at a texture
                var c = colors[0];
                for (int i = 1; i < steps.Count; i++) c = Vector3.LerpUnclamped(c, colors[i], steps[i].strength * (1f - Border(h, steps[i].min, steps[i].max, steps[i].curve)));
                c = Vector3.Scale(c, Vector3.LerpUnclamped(Vector3.one, Vec(averageAlbedo), shade.selfTint));
                c = Vector3.Min(c, Vector3.one);
                if (shade.border != null)
                {
                    float edge = Border(h, Mathf.Clamp01(steps[0].min - shade.border.range), steps[0].max, steps[0].curve);
                    c += Vector3.Scale(Vector3.one - c, Vec(shade.border.color) * edge);
                }
                return Vector3.LerpUnclamped(Vector3.one, c, strength * (1f - Border(h, steps[0].min, steps[0].max, steps[0].curve)));
            };
        }

        /// <summary>A ramp the source gave as 256 colors.</summary>
        public static Func<float, Vector3> Eval(RampInput ramp)
        {
            var samples = ramp.samples;
            float width = Mathf.Max(ramp.range.y - ramp.range.x, 1f / Width);
            return h =>
            {
                float x = Mathf.Clamp((h - ramp.range.x) / width * samples.Length - 0.5f, 0f, samples.Length - 1);
                int i = (int)x, j = Mathf.Min(i + 1, samples.Length - 1);
                Vector4 a = samples[i], b = samples[j];
                return Vector4.LerpUnclamped(a, b, x - i);
            };
        }

        /// <summary>1 = lit. A hard edge is as wide as one pixel of the ramp.</summary>
        static float Border(float h, float min, float max, EdgeCurve curve)
        {
            float t = Mathf.Clamp01((h - min) / Mathf.Max(max - min, 1f / Width));
            return curve == EdgeCurve.Smoothstep ? t * t * (3f - 2f * t) : t;
        }

        static Vector3 Ratio(ShadeStep s, ColorValue albedo)
        {
            var color = Vec(s.color);
            if (s.source == ShadeSource.Albedo || s.map == null && s.source == ShadeSource.AlbedoTimesMap) return color;
            var map = s.map?.texture == null ? Color.white : TextureStats.Average(s.map.texture);
            float weight = s.mapAlphaIsWeight && s.map != null ? map.a : 1f;
            var seen = new Vector3(map.r, map.g, map.b);
            // A table can't be averaged; what it was made from is the base color itself.
            if (s.source == ShadeSource.Lut) return color;
            if (s.source == ShadeSource.Map) seen = new Vector3(seen.x / Mathf.Max(albedo.r, 1e-3f), seen.y / Mathf.Max(albedo.g, 1e-3f), seen.z / Mathf.Max(albedo.b, 1e-3f));
            return Vector3.Scale(color, Vector3.LerpUnclamped(Vector3.one, seen, weight));
        }

        static Vector3 Vec(ColorValue c) => new Vector3(c.r, c.g, c.b);

        // ── Ramp → borders (q12 §8.3) ──

        internal sealed class Fit
        {
            /// <summary>From light to dark, as ToonShadeBlock wants them; source = Albedo, color relative to the lit side. Empty = the ramp darkens nothing.</summary>
            public List<ShadeStep> steps = new List<ShadeStep>();
            /// <summary>The lit side of the ramp. When it is not white, it belongs into the base color or the light.</summary>
            public ColorValue lit = ColorValue.White;
            /// <summary>How far the steps are from the ramp, over all three channels. Up to .002 is exact, above .03 it looks different.</summary>
            public float rms, worst;
            /// <summary>The ramp gets darker again on its way to the lit side.</summary>
            public bool uneven;
        }

        const int Coarse = 64;

        /// <param name="ramp">Linear colors, any number of them.</param>
        public static Fit FindSteps(Color[] ramp, int maxSteps = 3)
        {
            var eval = Eval(new RampInput { samples = ramp });
            var r = new Vector3[Width]; var y = new float[Width];
            for (int i = 0; i < Width; i++) { r[i] = eval((i + 0.5f) / Width); y[i] = new ColorValue(r[i].x, r[i].y, r[i].z).Luma; }

            var result = new Fit();
            float top = 0f;
            foreach (float v in y) { if (v < top - 0.02f) result.uneven = true; top = Mathf.Max(top, v); }
            if (r.All(c => (c - r[0]).sqrMagnitude < 1e-7f)) { result.lit = new ColorValue(r[0].x, r[0].y, r[0].z); return result; }

            Candidate best = null;
            for (int count = 1; count <= Mathf.Max(1, maxSteps); count++)
            {
                var next = Search(r, y, count);
                // One more step has to be worth it.
                if (best == null || next.rms < best.rms * 0.7f) best = next;
                if (next.rms <= 0.01f) break;
            }

            var lit = best.colors[best.bands.Length];
            result.lit = new ColorValue(lit.x, lit.y, lit.z);
            result.rms = best.rms;
            for (int i = 0; i < Width; i++) { var d = At(best.bands, best.colors, (i + 0.5f) / Width) - r[i]; result.worst = Mathf.Max(result.worst, Mathf.Abs(d.x), Mathf.Abs(d.y), Mathf.Abs(d.z)); }
            float Part(float v, float whole) => whole > 1e-4f ? v / whole : 1f;
            for (int i = best.bands.Length - 1; i >= 0; i--)
            {
                var c = best.colors[i];
                result.steps.Add(new ShadeStep { min = best.bands[i].x, max = best.bands[i].y, color = new ColorValue(Part(c.x, lit.x), Part(c.y, lit.y), Part(c.z, lit.z)) });
            }
            return result;
        }

        sealed class Candidate { public float rms; public Vector2[] bands; public Vector3[] colors; }

        /// <summary>Moves the borders around until the error gets no smaller; for given borders the best colors can be computed directly.</summary>
        static Candidate Search(Vector3[] r, float[] y, int count)
        {
            Candidate best = null;
            var centers = Split(y, count);
            foreach (float width in new[] { 0.02f, 0.15f, 0.5f })
            {
                var x = new float[count * 2]; var step = new float[count * 2];
                for (int i = 0; i < count; i++) { x[i * 2] = centers[i]; x[i * 2 + 1] = width; step[i * 2] = step[i * 2 + 1] = 0.1f; }
                var now = Solve(r, Bands(x));
                while (step[0] > 5e-4f)
                {
                    bool better = false;
                    for (int i = 0; i < x.Length; i++)
                        for (int sign = 1; sign >= -1; sign -= 2)
                        {
                            float old = x[i], moved = old + sign * step[i];
                            if (moved < 0f || moved > 1f) continue;
                            x[i] = moved;
                            var next = Solve(r, Bands(x));
                            if (next.rms < now.rms - 1e-7f) { now = next; better = true; break; }
                            x[i] = old;
                        }
                    if (!better) for (int i = 0; i < step.Length; i++) step[i] *= 0.5f;
                }
                if (best == null || now.rms < best.rms) best = now;
            }
            return best;
        }

        /// <summary>Where to start: cuts the brightness into count + 1 pieces that are as even as possible.</summary>
        static float[] Split(float[] y, int count)
        {
            var sum = new double[Coarse + 1]; var squares = new double[Coarse + 1];
            for (int i = 0; i < Coarse; i++) { double v = y[i * y.Length / Coarse]; sum[i + 1] = sum[i] + v; squares[i + 1] = squares[i] + v * v; }
            double Cost(int from, int to) { double s = sum[to] - sum[from]; return squares[to] - squares[from] - s * s / (to - from); }
            int pieces = count + 1;
            var cost = new double[pieces + 1, Coarse + 1]; var cut = new int[pieces + 1, Coarse + 1];
            for (int k = 0; k <= pieces; k++) for (int to = 0; to <= Coarse; to++) cost[k, to] = k == 0 && to == 0 ? 0 : 1e9;
            for (int k = 1; k <= pieces; k++)
                for (int to = k; to <= Coarse; to++)
                    for (int from = k - 1; from < to; from++)
                    {
                        double c = cost[k - 1, from] + Cost(from, to);
                        if (c < cost[k, to]) { cost[k, to] = c; cut[k, to] = from; }
                    }
            var centers = new float[count];
            for (int k = pieces, at = Coarse; k > 1; k--) { at = cut[k, at]; centers[k - 2] = at / (float)Coarse; }
            return centers;
        }

        /// <summary>Center and width of each border → its range, from dark to bright and without overlap.</summary>
        static Vector2[] Bands(float[] x)
        {
            var bands = new Vector2[x.Length / 2];
            float low = 0f;
            for (int i = 0; i < bands.Length; i++)
            {
                float min = Mathf.Max(x[i * 2] - x[i * 2 + 1] * 0.5f, low), max = Mathf.Min(Mathf.Max(x[i * 2] + x[i * 2 + 1] * 0.5f, min + 1f / Width), 1f);
                bands[i] = new Vector2(Mathf.Min(min, 1f - 1f / Width), max);
                low = max;
            }
            return bands;
        }

        /// <summary>How much of each color there is at h. Adds up to 1.</summary>
        static void Weights(Vector2[] bands, float h, double[] w)
        {
            double above = 1;
            for (int i = 0; i < bands.Length; i++)
            {
                double t = Mathf.Clamp01((h - bands[i].x) / Mathf.Max(bands[i].y - bands[i].x, 1e-4f));
                w[i] = above * (1 - t);
                above = t;
            }
            w[bands.Length] = above;
        }

        static Vector3 At(Vector2[] bands, Vector3[] colors, float h)
        {
            var w = new double[colors.Length];
            Weights(bands, h, w);
            var c = Vector3.zero;
            for (int i = 0; i < w.Length; i++) c += colors[i] * (float)w[i];
            return c;
        }

        /// <summary>Least squares, every channel on its own.</summary>
        static Candidate Solve(Vector3[] r, Vector2[] bands)
        {
            int n = bands.Length + 1;
            var a = new double[n, n + 3]; var w = new double[n];
            for (int i = 0; i < r.Length; i++)
            {
                Weights(bands, (i + 0.5f) / r.Length, w);
                for (int row = 0; row < n; row++)
                {
                    if (w[row] == 0) continue;
                    for (int col = 0; col < n; col++) a[row, col] += w[row] * w[col];
                    for (int ch = 0; ch < 3; ch++) a[row, n + ch] += w[row] * r[i][ch];
                }
            }
            for (int i = 0; i < n; i++) a[i, i] += 1e-9;   // a color that is seen nowhere
            for (int p = 0; p < n; p++)
            {
                int pivot = p;
                for (int row = p + 1; row < n; row++) if (Math.Abs(a[row, p]) > Math.Abs(a[pivot, p])) pivot = row;
                for (int col = 0; col < n + 3; col++) { double swap = a[p, col]; a[p, col] = a[pivot, col]; a[pivot, col] = swap; }
                for (int row = 0; row < n; row++)
                {
                    if (row == p) continue;
                    double f = a[row, p] / a[p, p];
                    for (int col = p; col < n + 3; col++) a[row, col] -= f * a[p, col];
                }
            }
            var colors = new Vector3[n];
            for (int i = 0; i < n; i++) for (int ch = 0; ch < 3; ch++) colors[i][ch] = Mathf.Max(0f, (float)(a[i, n + ch] / a[i, i]));

            double error = 0;
            for (int i = 0; i < r.Length; i++)
            {
                Weights(bands, (i + 0.5f) / r.Length, w);
                var c = Vector3.zero;
                for (int k = 0; k < n; k++) c += colors[k] * (float)w[k];
                error += (c - r[i]).sqrMagnitude;
            }
            return new Candidate { bands = bands, colors = colors, rms = (float)Math.Sqrt(error / (r.Length * 3)) };
        }
    }
}
