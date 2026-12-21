using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using Complex = System.Numerics.Complex;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// How a segment of MagicaCloth2 moves. In each of its 90 steps per second it loses some speed, then turns a share of the way back
    /// to rest, and keeps only a part of that turn as speed. So stiffness, damping and attenuation all count for how it swings, how it
    /// slows down and how far it stays behind a moving parent, and can only be converted together. Other step rates are possible in
    /// MagicaSettings; they are not looked at.
    /// </summary>
    public static class MagicaMath
    {
        public const float StepRate = 90f;
        /// <summary>The component itself cuts off what is above it, in m/s².</summary>
        public const float MostGravity = 20f;

        // The fields go from 0 to 1 and count for this much of a step.
        private const double kFieldShare = 0.2;
        private const double kRateRatio = StepRate / 60.0;

        /// <summary>For what is worked out side by side. On a busy computer more of them would mostly wait for the slowest.</summary>
        internal static readonly ParallelOptions Threads = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount / 2, 6)) };

        public readonly struct Setting
        {
            public readonly float Stiffness, Damping, Attenuation;
            /// <summary>False: the fields can't reach it, and this is the closest they get.</summary>
            public readonly bool Exact;

            public Setting(float stiffness, float damping, float attenuation, bool exact)
            {
                Stiffness = stiffness;
                Damping = damping;
                Attenuation = attenuation;
                Exact = exact;
            }
        }

        #region Single segments

        /// <summary>The share of the angle taken back in one step by its three passes, which turn around different points of the bone.</summary>
        private static double ReturnOf(double share) => 1.0 - (1.0 - 0.9 * share) * (1.0 - 0.7 * share) * (1.0 - 0.5 * share);

        private static readonly double s_mostReturn = ReturnOf(kFieldShare);

        /// <summary>The share of the angle a stiffness field takes back in a step.</summary>
        internal static double ReturnOfField(double stiffness) => ReturnOf(Math.Min(Math.Max(stiffness, 0.0), 1.0) * kFieldShare);

        /// <summary>The reverse, up to the most a field can do.</summary>
        internal static double FieldOfReturn(double ret) => ShareFor(Math.Min(ret, s_mostReturn)) / kFieldShare;

        private static double ShareFor(double ret)
        {
            double low = 0.0, high = kFieldShare;
            for (int i = 0; i < 50; i++)
            {
                double middle = (low + high) * 0.5;
                if (ReturnOf(middle) < ret) low = middle;
                else high = middle;
            }
            return low;
        }

        /// <summary>The larger one of the two eigenvalues of a step with this sum and product, or the one with a positive angle.</summary>
        private static Complex LargeRoot(double sum, double product)
        {
            double inside = sum * sum - 4.0 * product;
            return inside >= 0.0 ? new Complex((sum + Math.Sqrt(inside)) * 0.5, 0.0) : new Complex(sum * 0.5, Math.Sqrt(-inside) * 0.5);
        }

        private static Complex SmallRoot(double sum, double product, Complex large) => large.Imaginary != 0.0 ? Complex.Conjugate(large) : new Complex(sum - large.Real, 0.0);

        /// <summary>From the fields to the numbers at 60 steps per second.</summary>
        /// <param name="lag">How many of those steps a tip stays behind when its parent moves at a steady speed. 0 when nothing pulls back.</param>
        public static Response Read(float stiffness, float damping, float attenuation, out float lag)
        {
            double ret = ReturnOf(Math.Min(1.0, kFieldShare * Mathf.Max(stiffness, 0f))), left = 1.0 - kFieldShare * Mathf.Clamp01(damping);
            double product = (1.0 - ret) * left, pull = ret * (1.0 - Mathf.Clamp01(attenuation) * left);
            lag = 0f;
            if (pull < 1e-9) return new Response(0f, (float)Math.Pow(product, kRateRatio));

            double sum = 1.0 + product - pull;
            Complex large = LargeRoot(sum, product), small = SmallRoot(sum, product, large);
            double keep = Math.Pow(product, kRateRatio), back = 1.0 + keep - (Complex.Pow(large, kRateRatio) + Complex.Pow(small, kRateRatio)).Real;
            lag = (float)((1.0 - left) / left * product / pull / kRateRatio);
            return Response.FromVelocityForm((float)keep, (float)back);
        }

        /// <summary>The lag of a system that steps as <see cref="Response"/> does. <paramref name="hold"/>: <see cref="BoneSample.Follow"/> of the inertia that <see cref="ChainFit.HoldOf"/> finds.</summary>
        public static float LagOf(Response at60, float hold)
        {
            double back = Math.Max(at60.Return, 1e-9), keep = (1.0 - back) * at60.Keep;
            return (float)Math.Max((1.0 - keep) / back - 1.0 - hold * (1.0 - back) / back, 0.0);
        }

        /// <summary>The reverse: the hold with which a system that steps as <see cref="Response"/> does has this lag.</summary>
        public static float HoldFor(Response at60, float lag)
        {
            if (at60.Return <= 0f || at60.Return >= 1f) return 0f;
            double back = at60.Return, keep = (1.0 - back) * at60.Keep;
            return (float)Math.Min(Math.Max((1.0 - keep - back - back * lag) / (1.0 - back), 0.0), 1.0);
        }

        private static readonly Dictionary<(double, double, double), Setting> s_solved = new Dictionary<(double, double, double), Setting>();

        /// <summary>The fields for a segment that moves like this and stays behind by this many steps.</summary>
        public static Setting Solve(Response at60, float lag)
        {
            // Going through all settings takes a while, and the same few numbers come again and again.
            var key = (Math.Round(at60.Return, 6), Math.Round(at60.Keep, 6), Math.Round(lag, 4));
            if (s_solved.TryGetValue(key, out var known)) return known;
            if (s_solved.Count > 4096) s_solved.Clear();
            return s_solved[key] = SolveAnew(at60.Return, at60.Keep, lag);
        }

        private static Setting SolveAnew(double back, double keep, double lag)
        {
            back = Math.Min(Math.Max(back, 1e-6), 1.0);
            keep = Math.Max((1.0 - back) * keep, 1e-4);
            lag = Math.Max(lag, 0.0) * kRateRatio;

            double sum = 1.0 - back + keep;
            var large = LargeRoot(sum, keep);
            var small = SmallRoot(sum, keep, large);
            large = Complex.Pow(large, 1.0 / kRateRatio);
            small = Complex.Pow(small, 1.0 / kRateRatio);
            double product = (large * small).Real, pull = ((1.0 - large) * (1.0 - small)).Real;

            double left = 1.0 / (1.0 + lag * pull / product), ret = 1.0 - product / left;
            double attenuation = ret > 0.0 ? (1.0 - pull / ret) / left : -1.0;
            if (left >= 1.0 - kFieldShare && ret > 0.0 && ret <= s_mostReturn && attenuation >= 0.0 && attenuation <= 1.0)
                return new Setting((float)(ShareFor(ret) / kFieldShare), (float)((1.0 - left) / kFieldShare), (float)attenuation, true);
            return Closest(large, product, lag);
        }

        /// <summary>
        /// The best of about 100,000 settings. The slow part of the movement and the lag are what can be seen; the fast part and the
        /// speed of the swing count for less.
        /// </summary>
        private static Setting Closest(Complex large, double product, double lag)
        {
            const int kSteps = 40, kReturns = 60;
            double slow = LogRate(large.Magnitude), fast = LogRate(product), turn = Math.Abs(large.Phase), behind = Math.Log(Math.Max(lag, 0.05));
            double least = double.MaxValue, bestDamping = 0.0, bestReturn = 0.0, bestAttenuation = 0.0;
            for (int i = 0; i <= kSteps; i++)
            {
                double damping = (double)i / kSteps, left = 1.0 - kFieldShare * damping;
                for (int j = 0; j < kReturns; j++)
                {
                    double ret = 0.005 + (s_mostReturn - 0.005) * j / (kReturns - 1), own = (1.0 - ret) * left;
                    double fastOff = LogRate(own) - fast, size = Math.Sqrt(own), slowOfPair = LogRate(size) - slow;
                    for (int k = 0; k <= kSteps; k++)
                    {
                        double attenuation = (double)k / kSteps, pull = Math.Max(ret * (1.0 - attenuation * left), 1e-6);
                        double sum = 1.0 - pull + own, inside = sum * sum - 4.0 * own;
                        double slowOff = inside >= 0.0 ? LogRate((sum + Math.Sqrt(inside)) * 0.5) - slow : slowOfPair;
                        double turnOff = (inside >= 0.0 ? 0.0 : Math.Atan2(Math.Sqrt(-inside), sum)) - turn;
                        double lagOff = Math.Log(Math.Max((1.0 - left) / left * own / pull, 0.05)) - behind;
                        double off = slowOff * slowOff + lagOff * lagOff + 0.15 * fastOff * fastOff + 4.0 * turnOff * turnOff;
                        if (off >= least) continue;
                        (least, bestDamping, bestReturn, bestAttenuation) = (off, damping, ret, attenuation);
                    }
                }
            }
            return new Setting((float)(ShareFor(bestReturn) / kFieldShare), (float)bestDamping, (float)bestAttenuation, false);
        }

        private static double LogRate(double perStep) => Math.Log(-Math.Log(Math.Min(Math.Max(perStep, 1e-6), 1.0 - 1e-6)));

        /// <summary>For a segment that nothing pulls back: the damping that keeps this much speed.</summary>
        public static Setting Loose(float keepAt60)
        {
            double damping = (1.0 - Math.Pow(Math.Max(keepAt60, 0f), 1.0 / kRateRatio)) / kFieldShare;
            return new Setting(0f, Mathf.Clamp01((float)damping), 0f, damping <= 1.0 + 1e-4);
        }

        /// <summary>The gravity in m/s² that turns a single segment this far, given the angle between the direction it ends up in and down.</summary>
        public static float SingleGravity(Setting setting, float length, float sagDegrees, float toDownDegrees)
        {
            if (sagDegrees < 0.005f) return 0f;
            double ret = ReturnOf(kFieldShare * setting.Stiffness), left = 1.0 - kFieldShare * setting.Damping, pull = ret * (1.0 - setting.Attenuation * left);
            return (float)(StepRate * StepRate * pull / (1.0 - ret) * sagDegrees * Mathf.Deg2Rad * length / Math.Max(Math.Sin(toDownDegrees * Mathf.Deg2Rad), 0.02));
        }

        #endregion

        #region Gravity

        // Far more than the component takes, so that it can be said what would be needed.
        private const float kSearchGravity = 60f;

        private static readonly Dictionary<string, (float gravity, float falloff)> s_weights = new Dictionary<string, (float gravity, float falloff)>();
        private const int kMostWeights = 4096;

        /// <summary>
        /// For every run, the gravity in m/s², positive along <see cref="ForceRun.Down"/>, and the falloff with which the chain
        /// hangs as far as in the source.
        /// </summary>
        /// <param name="stiffness">One for each segment of each run; the one in <paramref name="setting"/> only says whether there is any.</param>
        /// <param name="damping">The same; null = the one in <paramref name="setting"/> for all.</param>
        /// <param name="whole">Looks at the end of the chain; otherwise at the first segment as if it were alone.</param>
        public static (float gravity, float falloff)[] Gravity(IReadOnlyList<ForceRun> runs, IReadOnlyList<IReadOnlyList<float>> stiffness, IReadOnlyList<IReadOnlyList<float>> damping, Setting setting,
            bool whole)
        {
            // Bisecting simulates thousands of steps, and the same chain is planned again whenever an option changes. Runs that
            // aren't known are found side by side; what is known, and what is shared, is taken as it would be one run at a time
            // in the same order, with the same forgetting when there are too many, since a key only rounds what it was found for.
            int count = runs.Count, kept = s_weights.Count;
            var answers = new (float gravity, float falloff)[count];
            var anew = new List<(int run, string key)>();
            var shared = new Dictionary<string, int>();
            var from = new int[count];
            bool forgotten = false;
            for (int i = 0; i < count; i++)
            {
                from[i] = -1;
                if (Array.TrueForAll(runs[i].Pull, w => w == 0f)) continue;
                string key = KeyOf(runs[i], stiffness[i], damping?[i], setting, whole);
                if (!forgotten && s_weights.TryGetValue(key, out answers[i])) continue;
                if (shared.TryGetValue(key, out from[i])) continue;
                if (kept > kMostWeights)
                {
                    (forgotten, kept) = (true, 0);
                    shared.Clear();
                }
                shared[key] = from[i] = anew.Count;
                anew.Add((i, key));
                kept++;
            }

            var found = new (float gravity, float falloff)[anew.Count];
            if (found.Length == 1) found[0] = GravityAnew(runs[anew[0].run], stiffness[anew[0].run], damping?[anew[0].run], setting, whole);
            else if (found.Length > 1) Parallel.For(0, found.Length, Threads, j => found[j] = GravityAnew(runs[anew[j].run], stiffness[anew[j].run], damping?[anew[j].run], setting, whole));
            for (int j = 0; j < found.Length; j++)
            {
                if (s_weights.Count > kMostWeights) s_weights.Clear();
                s_weights[anew[j].key] = found[j];
            }
            for (int i = 0; i < count; i++)
                if (from[i] >= 0) answers[i] = found[from[i]];
            return answers;
        }

        private static (float gravity, float falloff) GravityAnew(ForceRun run, IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, Setting setting, bool whole)
        {
            float sign = run.Pull.Sum() < 0f ? -1f : 1f, falloff = run.Basis == FalloffBasis.RootRotation ? run.Falloff[0] : run.Falloff.Max();
            Quaternion still = ChainFit.PoseTurn(run), level = ChainFit.LevelTurn(run);
            bool both = falloff > 0f && run.Basis != FalloffBasis.RootRotation;
            Func<Quaternion, float> solve, apart = null;
            if (setting.Stiffness <= 0f)
            {
                // Nothing to hang against: it falls, and only how fast matters.
                float fall = run.Acceleration != null ? Mathf.Abs(run.Acceleration[0]) : 0f;
                solve = _ => fall;
            }
            else if (whole)
            {
                var each = new float[run.Length.Length];
                for (int i = 0; i < each.Length; i++) each[i] = damping != null ? damping[i] : setting.Damping;
                Vector3[] Turned(Quaternion turn) => Array.ConvertAll(run.Rest, r => turn * r);
                Func<Quaternion, float> On(MagicaChain chain) => turn => ChainFit.MatchTip(run, true, kSearchGravity, (x, turned) => chain.Hang(Turned(turned), run.Down * sign, x), turn);
                solve = On(new MagicaChain(run.Length, stiffness, each, setting.Attenuation));
                // The second pose starts the chain from rest again, so it can be found on a chain of its own at the same time.
                if (both && !MagicaChain.GoesOn(Turned(level), Turned(still))) apart = On(new MagicaChain(run.Length, stiffness, each, setting.Attenuation));
            }
            else
            {
                var first = new Setting(stiffness[0], damping != null ? damping[0] : setting.Damping, setting.Attenuation, setting.Exact);
                solve = turn =>
                {
                    var hang = ChainFit.Hang(run, true, turn)[0];
                    return SingleGravity(first, run.Length[0], Shapes.Angle(turn * run.Rest[0], hang), Shapes.Angle(hang, run.Down * sign));
                };
            }

            // A falloff that looks at the root only is known already, so one pose is enough.
            float a, b;
            if (apart != null)
            {
                var first = Task.Run(() => solve(level));
                a = apart(still);
                b = first.GetAwaiter().GetResult();
            }
            else
            {
                b = falloff > 0f ? solve(level) : 0f;
                a = falloff > 0f && run.Basis == FalloffBasis.RootRotation ? b : solve(still);
            }
            if (a < 0.001f && b < 0.001f) return (0f, 0f);
            var (gravity, share) = WithFalloff(run.Basis, falloff, a, b, Vector3.Dot(still * run.Down, run.Down));
            return (gravity * sign, share);
        }

        private static string KeyOf(ForceRun run, IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, Setting setting, bool whole)
        {
            var key = new StringBuilder();
            void Put(float value) => key.Append(Math.Round(value, 5).ToString(CultureInfo.InvariantCulture)).Append(';');
            key.Append((int)run.Basis).Append(run.Accumulates ? 'a' : '-').Append(whole ? 'w' : '-');
            if (damping == null) Put(setting.Damping);
            else
            {
                key.Append('d');
                foreach (float d in damping) Put(d);
            }
            Put(setting.Attenuation);
            for (int i = 0; i < run.Length.Length; i++)
            {
                Put(run.Length[i]);
                // Turning everything around the vertical changes nothing.
                Put(Vector3.Dot(run.Rest[i], run.Down));
                Put(Vector3.Dot(run.Rest[i], run.Rest[Math.Max(i - 1, 0)]));
                Put(stiffness[i]);
                Put(run.Pull[i]);
                Put(run.Falloff[i]);
                if (run.Acceleration != null) Put(run.Acceleration[i]);
            }
            return key.ToString();
        }

        /// <summary>
        /// Gravity and its falloff for a whole component. MagicaCloth2 takes off falloff × (0.5·cos + 0.5), the cosine being the one of
        /// the root's turn from the first pose.
        /// </summary>
        /// <param name="still">The gravity that is right in the first pose, with the source's falloff.</param>
        /// <param name="level">The one that is right where the source's falloff does nothing.</param>
        /// <param name="facing">The cosine of the turn at which <paramref name="still"/> was found.</param>
        public static (float gravity, float falloff) WithFalloff(FalloffBasis basis, float falloff, float still, float level, float facing)
        {
            if (falloff <= 0f || basis == FalloffBasis.None) return (still, 0f);
            // It looks at the root as well, so this is the same from 0° to 90°.
            if (basis == FalloffBasis.RootRotation) return (level * (1f + falloff), 2f * falloff / (1f + falloff));
            if (still >= level) return (still, 0f);
            float gravity = level + (level - still) / facing, share = 2f * (level - still) / (facing * gravity);
            return share <= 1f ? (gravity, share) : (2f * level, 1f);
        }

        /// <summary>
        /// The directions of the segments at rest under gravity. Every segment carries some of the weight of those after it, so there is
        /// no formula for more than one.
        /// </summary>
        /// <param name="rest">World directions of length 1 without gravity.</param>
        /// <param name="stiffness">One for each segment.</param>
        public static Vector3[] Hang(IReadOnlyList<float> lengths, IReadOnlyList<Vector3> rest, Vector3 down, IReadOnlyList<float> stiffness, float damping, float attenuation, float gravity)
        {
            var same = new float[lengths.Count];
            for (int i = 0; i < same.Length; i++) same[i] = damping;
            return new MagicaChain(lengths, stiffness, same, attenuation).Hang(rest, down, gravity);
        }

        #endregion
    }
}
