using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Complex = System.Numerics.Complex;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Small swings are linear, so the way the direction of every segment answers a turn and a step of what the root is fixed to
    /// can be worked out for each frequency, without simulating. A chain whose bending adds up is matched segment by segment,
    /// from the root on, by one where it does not: each segment gets the numbers whose answer, on top of the segments before it
    /// as they came out, is closest to the source's. A weaker way back at the end alone, as a correction by the number of the
    /// segment does it, leaves the end of the chain far too damped, so that it hardly swings and takes long to settle.
    /// </summary>
    public static class AnswerFit
    {
        /// <summary>One segment of the source, at 60 steps per second.</summary>
        public struct Segment
        {
            public float Return, Keep, Length;
            /// <summary>t of the stiffness kind of following (see <see cref="ChainFit.HoldOf"/>); 0 = none.</summary>
            public float Hold;
            /// <summary>0–1: the shares of the turning and of the movement of what the root is fixed to that the segment goes along with besides <see cref="Hold"/>.</summary>
            public float TurnFollow, MoveFollow;
            /// <summary>
            /// A force that is added in every step pulls a hanging segment back as well, like a stronger <see cref="Return"/>: the
            /// movement per step it adds, times the cosine of the angle between it and the segment as it hangs, divided by the length.
            /// 0 where gravity only bends the rest direction. <see cref="TargetGravity"/> is the same for the target's force.
            /// </summary>
            public float Gravity, TargetGravity;
            /// <summary>The largest angle the source's limit lets the segment turn from its parent, in degrees; 0 = none.</summary>
            public float Limit;
        }

        /// <summary>Where bending does not add up and a following that only takes the movement (m_Inert), at 60 steps per second.</summary>
        public struct Answer { public float Return, Keep, Inert; }

        /// <summary>The fitted chain must not swing on by itself more than this, unless the source's segment does.</summary>
        public const float LeastDampingRatio = 0.7f;

        // The looked-at frequencies go from slow walking to quick shaking. Each counts as much as it is in a move that takes
        // kMoveTime: the swings that are seen most. A step of 15 cm counts as much as a turn of 35°.
        private const int kFrequencies = 40;
        private const double kLowHz = 0.08, kHighHz = 8.0, kMoveTime = 0.15, kSteps = 60.0;
        private const double kTurnWeight = 1.0;
        private static readonly double kStepWeight = Math.Pow(0.15 / (35.0 * Math.PI / 180.0), 2.0);
        // Where the source has a narrow limit, a segment that keeps much more of its speed than the source's goes on after what
        // moves it has stopped and is thrown against the limit on the other side; the small swings do not show that. There it
        // keeps no more than kMostSpeed times as much as the source's.
        private const double kMostSpeed = 2.0, kNarrowLimit = 30.0;
        // The small swings alone let a segment after the first go loose, with little elasticity and little damping: on a quick
        // turn, between its limit and its freeze axis, it swings far and the other way than the source. From the second segment
        // on, the fitted one keeps at least kTailReturn of the source's elasticity, swings on by itself no more than
        // kTailRatio allows (none where the source's limit is narrow), and keeps at least as much elasticity as the target's
        // force pulls back, up to the source's: a force that pulls down does not turn a chain back after a turn about the up axis.
        private const double kTailReturn = 0.5, kTailRatio = 0.85, kNarrowTailRatio = 1.0;
        // Where the answer hardly depends on a number (a segment that nearly does not pull back), the source's own wins.
        private const double kNear = 1e-4;
        // Dynamic Bone cannot take out the turning. Where the source does most of that, swinging too far on a turn matters
        // more than settling as slowly as the source: the error of the turn is weighed by 1 / (1 − TurnFollow)², up to this.
        private const double kMostTurnWeight = 4.0;

        private const double kLeastReturn = 1e-4;
        private const int kCoarseReturns = 25, kCoarseDampings = 11, kFinerRounds = 2, kFinerSide = 3;

        /// <summary>The frequencies in Hz and how much each counts.</summary>
        public static readonly double[] Hz = new double[kFrequencies], Weight = new double[kFrequencies];
        // The delay of one step at each frequency, and the coarse grid with 1 / the denominator of Dynamic Bone's step.
        private static readonly Complex[] s_delay = new Complex[kFrequencies];
        private static readonly List<(double ret, double damping, Complex[] inverse)> s_coarse = new List<(double, double, Complex[])>();

        // Plans are made again on every change in the window, with the same chains.
        private const int kMostKept = 4096;
        private static readonly Dictionary<string, Answer[]> s_kept = new Dictionary<string, Answer[]>();

        static AnswerFit()
        {
            var omega = new double[kFrequencies];
            for (int k = 0; k < kFrequencies; k++)
            {
                Hz[k] = kLowHz * Math.Pow(kHighHz / kLowHz, k / (kFrequencies - 1.0));
                omega[k] = 2.0 * Math.PI * Hz[k];
                s_delay[k] = Complex.FromPolarCoordinates(1.0, -omega[k] / kSteps);
            }
            for (int k = 0; k < kFrequencies; k++)
            {
                double width = k == 0 ? omega[1] - omega[0] : k == kFrequencies - 1 ? omega[k] - omega[k - 1] : (omega[k + 1] - omega[k - 1]) / 2.0;
                double x = Math.PI * Hz[k] * kMoveTime, share = Math.Sin(x) / x;
                Weight[k] = share * share / (omega[k] * omega[k]) * width;
            }
            foreach (var (ret, damping) in CoarseGrid()) s_coarse.Add((ret, damping, Inverse(ret, Speed(ret, damping))));
        }

        #region The source

        /// <summary>
        /// How the direction of every segment of a chain whose bending adds up answers a turn of what the root is fixed to (in
        /// radians per radian) and a step of it to the side (in radians per meter), at each of <see cref="Hz"/>. Small angles.
        /// </summary>
        public static void SourceAnswer(IReadOnlyList<Segment> chain, out Complex[][] turn, out Complex[][] step)
        {
            turn = Answers(chain, 0.0, 1.0, true);
            step = Answers(chain, 1.0, 0.0, false);
        }

        private static Complex[][] Answers(IReadOnlyList<Segment> chain, double move, double angle, bool turning)
        {
            int count = chain.Count;
            var answers = new Complex[count][];
            var reach = new double[count + 1];
            for (int i = 0; i < count; i++) reach[i + 1] = reach[i] + chain[i].Length;

            var place = new Complex[kFrequencies];
            var direction = new Complex[kFrequencies];
            for (int k = 0; k < kFrequencies; k++) (place[k], direction[k]) = (move, angle);
            for (int i = 0; i < count; i++)
            {
                var segment = chain[i];
                double ret = Clamp01(segment.Return), kept = Clamp01(segment.Keep) * (1.0 - ret), hold = Clamp01(segment.Hold) * (1.0 - ret);
                // Gravity does not bend along with the parent: it pulls to where the whole chain hangs, turned with the root.
                double gravity = Math.Min(Math.Max(segment.Gravity, 0f), 1.0 - ret), pull = ret + gravity;
                double follow = Clamp01(turning ? segment.TurnFollow : segment.MoveFollow), length = segment.Length;
                answers[i] = new Complex[kFrequencies];
                for (int k = 0; k < kFrequencies; k++)
                {
                    var z = s_delay[k];
                    // How far a point at this length goes in a step when everything moves along with the root.
                    Complex Carried(int joint) => (1.0 - z) * (move + reach[joint] * angle);
                    var goal = place[k] + length * direction[k];
                    // What is carried is taken out of the speed as well.
                    var tip = (follow * ((1.0 - pull) - kept * z) * Carried(i + 1) + ret * goal + gravity * (place[k] + length * angle)
                               + hold * (place[k] * (1.0 - z) - follow * Carried(i)))
                              / (1.0 - z * (1.0 - pull) - kept * (z - z * z));
                    direction[k] = (tip - place[k]) / length;
                    place[k] = tip;
                    answers[i][k] = direction[k];
                }
            }
            return answers;
        }

        #endregion

        #region Dynamic Bone

        /// <summary>
        /// The numbers for every segment. <paramref name="inert"/> false: the target has no following at all, and the source's
        /// following is left out as well.
        /// </summary>
        public static Answer[] ToDynamicBone(IReadOnlyList<Segment> chain, bool inert)
        {
            string key = KeyOf(chain, inert);
            lock (s_kept)
                if (s_kept.TryGetValue(key, out var kept)) return (Answer[])kept.Clone();

            var answers = Fit(chain, inert);
            lock (s_kept)
            {
                if (s_kept.Count >= kMostKept) s_kept.Clear();
                s_kept[key] = answers;
            }
            return (Answer[])answers.Clone();
        }

        private static Answer[] Fit(IReadOnlyList<Segment> chain, bool inert)
        {
            var segments = new Segment[chain.Count];
            for (int i = 0; i < segments.Length; i++)
            {
                segments[i] = chain[i];
                if (!inert) segments[i].Hold = segments[i].TurnFollow = segments[i].MoveFollow = 0f;
            }
            SourceAnswer(segments, out var turn, out var step);

            double size = 0.0;
            for (int i = 0; i < segments.Length; i++)
                for (int k = 0; k < kFrequencies; k++) size += Weight[k] * (kTurnWeight * Norm(turn[i][k]) + kStepWeight * Norm(step[i][k]));
            size /= Math.Max(segments.Length, 1);

            var answers = new Answer[segments.Length];
            var turned = new Complex[kFrequencies];
            var moved = new Complex[kFrequencies];
            for (int k = 0; k < kFrequencies; k++) moved[k] = 1.0;
            for (int i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                double ret = Clamp01(segment.Return), damping = 1.0 - Clamp01(segment.Keep);
                var error = new Error(turned, moved, segment.Length, turn[i], step[i], kTurnWeight * Math.Min(1.0 / Square(1.0 - Clamp01(segment.TurnFollow)), kMostTurnWeight), inert)
                {
                    Near = kNear * size, Own = (ret, damping), Gravity = Clamp01(segment.TargetGravity),
                };
                bool narrow = segment.Limit > 0f && segment.Limit < kNarrowLimit;
                double least = Math.Min(LeastDampingRatio, Ratio(Math.Min(ret + Math.Max(segment.Gravity, 0f), 1.0), Speed(ret, damping))), lowest = 0.0;
                if (i > 0)
                {
                    least = Math.Max(least, narrow ? kNarrowTailRatio : kTailRatio);
                    lowest = Math.Max(kTailReturn * ret, Math.Min(ret, error.Gravity));
                }
                if (ret < 1.0) (ret, damping) = Search(error, least, narrow ? kMostSpeed * Speed(ret, damping) : 1.0, lowest, ret, damping);

                var inverse = Inverse(error.Pull(ret), Speed(ret, damping));
                error.Of(ret, damping, inverse, out double share);
                answers[i] = new Answer { Return = (float)ret, Keep = (float)(1.0 - damping), Inert = (float)share };
                error.Next(ret, damping, inverse, share, turned, moved);
            }
            return answers;
        }

        /// <summary>
        /// The damping ratio of one segment by itself, with <paramref name="ret"/> and <paramref name="damping"/> as in Dynamic Bone
        /// at 60 steps per second (for others: damping = 1 − Keep). 1 when it does not swing past rest.
        /// </summary>
        public static double DampingRatio(double ret, double damping) => Ratio(ret, Speed(ret, damping));

        // Of a step that keeps 1 − pull of the place and speed of the speed: p' = p + speed·(p − p_before) + pull·(goal − p).
        private static double Ratio(double pull, double speed)
        {
            double sum = 1.0 - pull + speed, product = speed;
            if (product <= 0.0 || sum * sum >= 4.0 * product) return 1.0;
            double size = Math.Sqrt(product), angle = Math.Acos(Math.Max(-1.0, Math.Min(1.0, sum / (2.0 * size)))), shrink = Math.Log(size);
            return -shrink / Math.Sqrt(shrink * shrink + angle * angle);
        }

        // The least error over the coarse grid and the source's own numbers, then over two finer grids around the best. Only
        // numbers with at least the damping ratio least, at most the kept speed most and at least the elasticity leastReturn count.
        private static (double ret, double damping) Search(Error error, double least, double most, double leastReturn, double ret, double damping)
        {
            (double value, double ret, double damping) best = (double.MaxValue, ret, damping);
            void Try(double r, double d, Complex[] inverse)
            {
                double pull = error.Pull(r), speed = Speed(r, d);
                if (r < leastReturn - 1e-12 || Ratio(pull, speed) < least || speed > most + 1e-9) return;
                double value = error.Of(r, d, inverse != null && error.Gravity == 0.0 ? inverse : Inverse(pull, speed), out _);
                if (value < best.value) best = (value, r, d);
            }

            foreach (var (r, d, inverse) in s_coarse) Try(r, d, inverse);
            Try(ret, damping, null);

            double lowest = Math.Log(kLeastReturn), across = -lowest / (kCoarseReturns - 1), down = 1.0 / (kCoarseDampings - 1);
            for (int round = 0; round < kFinerRounds; round++)
            {
                across /= kFinerSide;
                down /= kFinerSide;
                var (_, r0, d0) = best;
                if (r0 <= 0.0)
                {
                    foreach (double r in new[] { 0.0, kLeastReturn })
                        for (int j = -kFinerSide; j <= kFinerSide; j++) Try(r, Clamp01(d0 + j * down), null);
                    continue;
                }
                for (int i = -kFinerSide; i <= kFinerSide; i++)
                    for (int j = -kFinerSide; j <= kFinerSide; j++) Try(Math.Exp(Math.Max(lowest, Math.Min(0.0, Math.Log(r0) + i * across))), Clamp01(d0 + j * down), null);
            }
            return (best.ret, best.damping);
        }

        private static IEnumerable<(double, double)> CoarseGrid()
        {
            double lowest = Math.Log(kLeastReturn);
            for (int j = 0; j < kCoarseDampings; j++) yield return (0.0, j / (kCoarseDampings - 1.0));
            for (int i = 0; i < kCoarseReturns; i++)
                for (int j = 0; j < kCoarseDampings; j++) yield return (Math.Exp(lowest * (1.0 - i / (kCoarseReturns - 1.0))), j / (kCoarseDampings - 1.0));
        }

        // The speed a Dynamic Bone step keeps: the damping takes its share, and the elasticity its share of the rest.
        private static double Speed(double ret, double damping) => (1.0 - ret) * (1.0 - damping);

        // 1 / the denominator of a step as in Ratio.
        private static Complex[] Inverse(double pull, double speed)
        {
            var inverse = new Complex[kFrequencies];
            for (int k = 0; k < kFrequencies; k++)
            {
                var z = s_delay[k];
                inverse[k] = 1.0 / (1.0 - (1.0 - pull) * z - speed * (z - z * z));
            }
            return inverse;
        }

        /// <summary>How far the answer of one segment is from the source's, given the segments before it as they came out.</summary>
        private sealed class Error
        {
            private readonly Complex[] _turned, _moved, _turn, _step;
            private readonly double _length, _turnWeight;
            private readonly bool _inert;
            /// <summary>The weight of the distance from <see cref="Own"/>, the source's numbers.</summary>
            public double Near;
            public (double ret, double damping) Own;
            /// <summary>How much the target's force pulls back, see <see cref="Segment.Gravity"/>.</summary>
            public double Gravity;

            /// <summary>All that pulls back in a step: the force acts before the elasticity, which takes its share of it.</summary>
            public double Pull(double ret) => Math.Min(ret + (1.0 - ret) * Gravity, 1.0);

            public Error(Complex[] turned, Complex[] moved, double length, Complex[] turn, Complex[] step, double turnWeight, bool inert) =>
                (_turned, _moved, _length, _turn, _step, _turnWeight, _inert) = (turned, moved, length, turn, step, turnWeight, inert);

            /// <param name="inverse">Of <see cref="Pull"/> and <see cref="Speed"/>.</param>
            /// <param name="share">The inertia that fits best with these numbers, 0–1.</param>
            public double Of(double ret, double damping, Complex[] inverse, out double share)
            {
                double apart = Math.Log((ret + 1e-3) / (Own.ret + 1e-3)), speed = Speed(ret, damping);
                ret = Pull(ret);
                double turnOff = 0.0, alone = 0.0, together = 0.0, own = 0.0;
                for (int k = 0; k < kFrequencies; k++)
                {
                    var z = s_delay[k];
                    double weight = Weight[k];
                    var tip = ret * (_turned[k] + _length) * inverse[k];
                    var turnError = (tip - _turned[k]) / _length - _turn[k];
                    var stepError = (ret * _moved[k] * inverse[k] - _moved[k]) / _length - _step[k];
                    // What an inertia of 1 adds to the direction; what it moves is taken out of the speed as well.
                    var added = (1.0 - ret - speed * z) * (1.0 - z) * inverse[k] / _length;
                    turnOff += weight * Norm(turnError);
                    alone += weight * Norm(stepError);
                    together += weight * (added.Real * stepError.Real + added.Imaginary * stepError.Imaginary);
                    own += weight * Norm(added);
                }
                share = _inert && own > 1e-30 ? Clamp01(-together / own) : 0.0;
                return _turnWeight * turnOff + kStepWeight * (alone + 2.0 * share * together + share * share * own) + Near * (Square(damping - Own.damping) + 0.1 * apart * apart);
            }

            /// <summary>The answer of this segment's tip, which the next segment hangs on.</summary>
            public void Next(double ret, double damping, Complex[] inverse, double share, Complex[] turned, Complex[] moved)
            {
                double speed = Speed(ret, damping);
                ret = Pull(ret);
                for (int k = 0; k < kFrequencies; k++)
                {
                    var z = s_delay[k];
                    turned[k] = ret * (_turned[k] + _length) * inverse[k];
                    moved[k] = (ret * _moved[k] + (1.0 - ret - speed * z) * share * (1.0 - z)) * inverse[k];
                }
            }
        }

        #endregion

        private static double Norm(Complex value) => value.Real * value.Real + value.Imaginary * value.Imaginary;
        private static double Square(double value) => value * value;
        private static double Clamp01(double value) => value > 0.0 ? value < 1.0 ? value : 1.0 : 0.0;

        private static string KeyOf(IReadOnlyList<Segment> chain, bool inert)
        {
            var key = new StringBuilder(inert ? "i" : "n");
            foreach (var s in chain)
                foreach (float value in new[] { s.Return, s.Keep, s.Length, s.Hold, s.TurnFollow, s.MoveFollow, s.Gravity, s.TargetGravity, s.Limit })
                    key.Append(' ').Append(value.ToString("R", CultureInfo.InvariantCulture));
            return key.ToString();
        }
    }
}
