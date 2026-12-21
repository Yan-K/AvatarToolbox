using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Complex = System.Numerics.Complex;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// MagicaCloth2 for a chain whose bending adds up. Its stiffness and damping are curves along the chain, its attenuation and
    /// inertia one value each. A formula that takes one segment at a time from the root on gives a start, but it leaves out that
    /// a segment turning back also turns its parent, and the chain then settles far too slowly. So the whole chain is worked out
    /// together (<see cref="MagicaFitChain"/>) and the shape of both curves, the attenuation and the inertia are searched until it
    /// answers a turn and a step of the root like the source, and swings as far, settles as fast and swings back as little after
    /// a quick turn and a quick step.
    /// </summary>
    public static class MagicaFit
    {
        public sealed class Result
        {
            /// <summary>The fields of every segment, 0–1.</summary>
            public float[] Stiffness, Damping;
            public float Attenuation;
            /// <summary>0–1: the share of the root's movement and turning that is given to the whole chain, 1 − localInertia × worldInertia.</summary>
            public float Inertia;
            /// <summary>All of the root's movement is given to the chain as well, by a limit of no speed, and only the turning by <see cref="Inertia"/>.</summary>
            public bool Carried;
            /// <summary>How far it is from the source, 0 = the same.</summary>
            public float Error;
            public bool Searched;
            /// <summary>How many settings were tried, and how long it took the first time.</summary>
            public int Tries;
            public double Milliseconds;

            public Result Copy()
            {
                var copy = (Result)MemberwiseClone();
                copy.Stiffness = (float[])Stiffness.Clone();
                copy.Damping = (float[])Damping.Clone();
                return copy;
            }
        }

        /// <summary>Every fit that was not known already, for measuring how long searching takes. The newest last; at most <see cref="kMostLogged"/>.</summary>
        public static readonly List<(string name, int segments, bool searched, int tries, double milliseconds)> Log = new List<(string, int, bool, int, double)>();
        private const int kMostLogged = 4096;

        // How much a step of 15 cm counts against a turn of 35°, as in AnswerFit.
        private static readonly double kStepWeight = Math.Pow(0.15 / (35.0 * Math.PI / 180.0), 2.0);
        // Below this damping ratio a segment alone would swing on, which the start does not take.
        private const double kLeastStartRatio = 0.65;
        // A move that takes this long, and how long after it is looked at.
        private const double kMoveStart = 0.2, kMoveTime = 0.15, kLooked = 3.0, kTurn = 35.0 * Math.PI / 180.0, kStep = 0.15;
        // More swinging back than the source is allowed for free up to this share of the peak.
        private const double kFreeSwingBack = 0.05;
        private const double kSourceRate = 60.0;

        // The search: the stiffness of the start times e^(a(1 − t) + b·t), its damping plus c(1 − t) + d·t, the attenuation and the inertia.
        private static readonly double[] s_firstMoves = { 0.5, 0.5, 0.3, 0.3, 0.2, 0.2 };
        private static readonly double[] s_lowest = { -6.0, -6.0, -1.0, -1.0, 0.0, 0.0 }, s_highest = { 3.0, 3.0, 1.0, 1.0, 1.0, 1.0 };
        private static readonly double[] s_signs = { 1.0, -1.0 };
        private const double kFinest = 0.02;
        /// <summary>Less than this between following the movement and following the turning is the same.</summary>
        private const float kNoticed = 0.05f;
        /// <summary>Following this much of the root is following all of it.</summary>
        private const float kAll = 0.99f;
        private const int kMostTries = 400;

        private const int kMostKept = 4096;
        private static readonly Dictionary<string, Result> s_kept = new Dictionary<string, Result>();

        /// <param name="source">The source's segments from the root on, at 60 steps per second.</param>
        /// <param name="gravity">For every segment, how much the target's gravity pulls it back in a step of 90 Hz, see <see cref="MagicaFitChain.Load"/>. Null = none.</param>
        /// <param name="search">False: the start alone, which is quick.</param>
        /// <param name="name">For <see cref="Log"/>.</param>
        public static Result Fit(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, bool search, string name = null)
        {
            string key = KeyOf(source, gravity, search);
            lock (s_kept)
                if (s_kept.TryGetValue(key, out var known)) return known.Copy();

            var clock = Stopwatch.StartNew();
            var problem = new Problem(source, gravity, false);
            Result result;
            if (problem.Still || source.All(s => s.TurnFollow >= kAll && s.MoveFollow >= kAll))
            {
                // What does not swing at all goes along with the root, and swings as it would without that at what moves it
                // otherwise, such as the bones between the root and the component.
                var free = source.Select(s => new AnswerFit.Segment { Return = s.Return, Keep = s.Keep, Length = s.Length, Hold = s.Hold }).ToArray();
                result = Solve(new Problem(free, gravity, false), search);
                result.Inertia = 1f;
            }
            else
            {
                result = Solve(problem, search);
                // What follows the movement more than the turning: the component can give it all of the movement and only some of
                // the turning instead.
                if (source.Any(s => s.MoveFollow > s.TurnFollow + kNoticed))
                {
                    var carried = Solve(new Problem(source, gravity, true), search);
                    if (carried.Error < result.Error) result = carried;
                }
            }
            result.Milliseconds = clock.Elapsed.TotalMilliseconds;
            lock (s_kept)
            {
                if (s_kept.Count >= kMostKept) s_kept.Clear();
                s_kept[key] = result;
                if (Log.Count >= kMostLogged) Log.RemoveAt(0);
                Log.Add((name, source.Count, result.Searched, result.Tries, result.Milliseconds));
            }
            return result.Copy();
        }

        private static Result Solve(Problem problem, bool search)
        {
            var result = problem.Start();
            if (search && !problem.Still) result = problem.Search(result);
            result.Carried = problem.Carried;
            return result;
        }

        /// <summary>The inertia that fits best with these fields, for a chain that is not fitted as a whole.</summary>
        public static float InertiaFor(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, float attenuation) =>
            InertiaFor(source, gravity, stiffness, damping, attenuation, false, out _);

        /// <param name="mayCarry">Also try giving the chain all of the movement, see <see cref="Result.Carried"/>.</param>
        public static float InertiaFor(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, float attenuation,
            bool mayCarry, out bool carried)
        {
            carried = false;
            float alone = InertiaFor(new Problem(source, gravity, false), stiffness, damping, attenuation, out double error);
            if (!mayCarry || error <= 0.0) return alone;
            float with = InertiaFor(new Problem(source, gravity, true), stiffness, damping, attenuation, out double carriedError);
            if (carriedError >= error) return alone;
            carried = true;
            return with;
        }

        private static float InertiaFor(Problem problem, IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, float attenuation, out double error)
        {
            error = 0.0;
            if (problem.Still) return 1f;
            double low = 0.0, high = 1.0;
            const double kGolden = 0.6180339887498949;
            double a = high - kGolden * (high - low), b = low + kGolden * (high - low);
            double fa = problem.ErrorOf(stiffness, damping, attenuation, a), fb = problem.ErrorOf(stiffness, damping, attenuation, b);
            for (int i = 0; i < 24; i++)
            {
                if (fa < fb)
                {
                    (high, b, fb) = (b, a, fa);
                    a = high - kGolden * (high - low);
                    fa = problem.ErrorOf(stiffness, damping, attenuation, a);
                }
                else
                {
                    (low, a, fa) = (a, b, fb);
                    b = low + kGolden * (high - low);
                    fb = problem.ErrorOf(stiffness, damping, attenuation, b);
                }
            }
            double best = (low + high) * 0.5, ends0 = problem.ErrorOf(stiffness, damping, attenuation, 0.0), ends1 = problem.ErrorOf(stiffness, damping, attenuation, 1.0);
            double inside = problem.ErrorOf(stiffness, damping, attenuation, best);
            error = Math.Min(inside, Math.Min(ends0, ends1));
            return (float)(ends0 <= inside && ends0 <= ends1 ? 0.0 : ends1 < inside ? 1.0 : best);
        }

        /// <summary>How the target swings after a quick turn and a quick step compared with the source, while the swings are small.</summary>
        public readonly struct Comparison
        {
            /// <summary>Target ÷ source: the largest swing, and the time until it stays below a tenth of that.</summary>
            public readonly double PeakTurn, PeakStep, SettleTurn, SettleStep;
            /// <summary>How far it swings past rest after the peak as a share of it, target − source, the larger of the turn and the step.</summary>
            public readonly double SwingBack;

            internal Comparison(double peakTurn, double peakStep, double settleTurn, double settleStep, double swingBack) =>
                (PeakTurn, PeakStep, SettleTurn, SettleStep, SwingBack) = (peakTurn, peakStep, settleTurn, settleStep, swingBack);

            public override string ToString() => string.Format(CultureInfo.InvariantCulture, "peak {0:F2}/{1:F2} settle {2:F2}/{3:F2} back {4:+0.00;-0.00}", PeakTurn, PeakStep, SettleTurn, SettleStep, SwingBack);
        }

        public static Comparison Compare(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, Result fit) => new Problem(source, gravity, fit.Carried).Compare(fit);

        /// <summary>One chain to fit: the source's answer and how it settles, and the target to try settings on.</summary>
        private sealed class Problem
        {
            private readonly IReadOnlyList<AnswerFit.Segment> _source;
            private readonly double[] _gravity, _length, _depth;
            private readonly int _count;
            private readonly Complex[][] _turn, _step, _turnTried, _stepTried;
            private readonly double _size;
            private readonly Feel _turnFeel, _stepFeel;
            private readonly MagicaFitChain _chain;
            private readonly double[] _place90, _turn90, _tip90;
            private readonly double[] _stiffness, _damping;

            /// <summary>The source does not swing at all.</summary>
            public bool Still => _size < 1e-18;
            /// <summary>The target is given all of the root's movement, see <see cref="Result.Carried"/>.</summary>
            public bool Carried { get; }

            public Problem(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, bool carried)
            {
                _source = source;
                Carried = carried;
                _count = source.Count;
                _length = new double[_count];
                _depth = new double[_count];
                _gravity = new double[_count];
                double whole = 0.0, reach = 0.0;
                for (int i = 0; i < _count; i++) whole += _length[i] = Math.Max(source[i].Length, 1e-6f);
                for (int i = 0; i < _count; i++)
                {
                    _depth[i] = (reach += _length[i]) / whole;
                    _gravity[i] = gravity != null ? gravity[i] : 0.0;
                }

                AnswerFit.SourceAnswer(source, out _turn, out _step);
                int frequencies = AnswerFit.Hz.Length;
                for (int i = 0; i < _count; i++)
                    for (int k = 0; k < frequencies; k++) _size += AnswerFit.Weight[k] * (Norm(_turn[i][k]) + kStepWeight * Norm(_step[i][k]));
                _turnTried = Jagged(_count, frequencies);
                _stepTried = Jagged(_count, frequencies);

                var (turnTip, stepTip) = SourceKick(source);
                _turnFeel = Feel.Of(turnTip, kSourceRate);
                _stepFeel = Feel.Of(stepTip, kSourceRate);

                _chain = new MagicaFitChain(_length);
                int steps = (int)(kLooked * MagicaFitChain.StepRate);
                _place90 = new double[steps];
                _turn90 = new double[steps];
                _tip90 = new double[steps];
                _stiffness = new double[_count];
                _damping = new double[_count];
            }

            #region The start

            /// <summary>
            /// Segment by segment from the root, each the stiffness and damping whose answer on the segments before it is nearest to
            /// the source's, for every attenuation and inertia of a coarse grid; the best of those.
            /// </summary>
            public Result Start()
            {
                const int kReturns = 17, kKeeps = 7, kSteps = 5;
                int frequencies = AnswerFit.Hz.Length;
                double mostReturn = MagicaMath.ReturnOfField(1.0);
                var z = new Complex[frequencies];
                for (int k = 0; k < frequencies; k++) z[k] = Complex.FromPolarCoordinates(1.0, -2.0 * Math.PI * AnswerFit.Hz[k] / MagicaFitChain.StepRate);
                var returns = new double[kReturns];
                var keeps = new double[kKeeps];
                for (int a = 0; a < kReturns; a++) returns[a] = 0.004 * Math.Pow(mostReturn / 0.004, a / (kReturns - 1.0));
                for (int b = 0; b < kKeeps; b++) keeps[b] = 0.8 + 0.2 * b / (kKeeps - 1.0);
                var reach = new double[_count + 1];
                for (int i = 0; i < _count; i++) reach[i + 1] = reach[i] + _length[i];

                int cells = kReturns * kKeeps;
                var gain = new Complex[cells, frequencies];
                var carry = new Complex[cells, frequencies];
                var below = new Complex[cells, frequencies];
                var allowed = new bool[cells];
                var turnPlace = new Complex[frequencies];
                var stepPlace = new Complex[frequencies];
                var turnShown = new Complex[frequencies];
                var stepShown = new Complex[frequencies];
                var picks = new int[_count];
                double bestError = double.MaxValue, bestAttenuation = 0.0, bestInertia = 0.0;
                var bestPicks = new int[_count];

                for (int ai = 0; ai <= kSteps; ai++)
                {
                    double attenuation = (double)ai / kSteps;
                    for (int a = 0; a < kReturns; a++)
                        for (int b = 0; b < kKeeps; b++)
                        {
                            double s = returns[a], d = keeps[b];
                            int cell = a * kKeeps + b;
                            double product = (1.0 - s) * d, pull = s * (1.0 - attenuation * d), sum = 1.0 + product - pull;
                            var root = (sum + Complex.Sqrt(sum * sum - 4.0 * product)) / 2.0;
                            var log = Complex.Log(root + 1e-12);
                            allowed[cell] = -log.Real / Math.Max(log.Magnitude, 1e-9) >= kLeastStartRatio && pull > 1e-5;
                            for (int k = 0; k < frequencies; k++)
                            {
                                var zk = z[k];
                                var denominator = 1.0 - d * zk * attenuation * s;
                                var x = 1.0 - (1.0 - s) * (zk + d * zk * (1.0 - zk)) / denominator;
                                gain[cell, k] = (s - (1.0 - s) * d * zk * attenuation * s / denominator) / x;
                                carry[cell, k] = (1.0 - s) * (1.0 - d * zk) / denominator / x;
                                below[cell, k] = x;
                            }
                        }

                    for (int mi = 0; mi <= kSteps; mi++)
                    {
                        double inertia = (double)mi / kSteps, total = 0.0;
                        for (int k = 0; k < frequencies; k++) (turnPlace[k], stepPlace[k], turnShown[k], stepShown[k]) = (0.0, 1.0, 0.0, 1.0);
                        for (int i = 0; i < _count && total < bestError; i++)
                        {
                            double least = double.MaxValue;
                            int pick = -1;
                            for (int cell = 0; cell < cells; cell++)
                            {
                                if (!allowed[cell]) continue;
                                double error = 0.0;
                                for (int k = 0; k < frequencies && error < least; k++)
                                {
                                    var zk = z[k];
                                    Complex turnCarried = inertia * (1.0 - zk) * reach[i + 1], stepCarried = (Carried ? 1.0 : inertia) * (1.0 - zk);
                                    var turnTip = gain[cell, k] * (turnPlace[k] + _length[i]) + carry[cell, k] * turnCarried;
                                    var stepTip = gain[cell, k] * stepPlace[k] + carry[cell, k] * stepCarried;
                                    // What the component shows is a step ahead.
                                    var turnDirection = (turnTip * (2.0 - zk) - turnCarried - turnShown[k]) / _length[i];
                                    var stepDirection = (stepTip * (2.0 - zk) - stepCarried - stepShown[k]) / _length[i];
                                    error += AnswerFit.Weight[k] * (Norm(turnDirection - _turn[i][k]) + kStepWeight * Norm(stepDirection - _step[i][k]));
                                }
                                if (error < least) (least, pick) = (error, cell);
                            }
                            if (pick < 0) { total = double.MaxValue; break; }
                            total += least;
                            picks[i] = pick;
                            for (int k = 0; k < frequencies; k++)
                            {
                                var zk = z[k];
                                Complex turnCarried = inertia * (1.0 - zk) * reach[i + 1], stepCarried = (Carried ? 1.0 : inertia) * (1.0 - zk);
                                turnPlace[k] = gain[pick, k] * (turnPlace[k] + _length[i]) + carry[pick, k] * turnCarried;
                                stepPlace[k] = gain[pick, k] * stepPlace[k] + carry[pick, k] * stepCarried;
                                turnShown[k] = turnPlace[k] * (2.0 - zk) - turnCarried;
                                stepShown[k] = stepPlace[k] * (2.0 - zk) - stepCarried;
                            }
                        }
                        if (total >= bestError) continue;
                        (bestError, bestAttenuation, bestInertia) = (total, attenuation, inertia);
                        Array.Copy(picks, bestPicks, _count);
                    }
                }

                var result = new Result { Stiffness = new float[_count], Damping = new float[_count], Attenuation = (float)bestAttenuation, Inertia = (float)bestInertia };
                for (int i = 0; i < _count; i++)
                {
                    int pick = bestPicks[i];
                    result.Stiffness[i] = (float)Math.Min(MagicaMath.FieldOfReturn(returns[pick / kKeeps]), 1.0);
                    result.Damping[i] = (float)Clamp01((1.0 - keeps[pick % kKeeps]) / 0.2);
                }
                if (!Still) result.Error = (float)ErrorOf(result.Stiffness, result.Damping, result.Attenuation, result.Inertia);
                return result;
            }

            #endregion

            #region Searching

            public Result Search(Result start)
            {
                var stiffness0 = new double[_count];
                var damping0 = new double[_count];
                for (int i = 0; i < _count; i++)
                {
                    stiffness0[i] = Math.Max(start.Stiffness[i], 1e-4);
                    damping0[i] = start.Damping[i];
                }
                var stiffness = new float[_count];
                var damping = new float[_count];

                double ErrorAt(double[] x)
                {
                    Settings(x, stiffness0, damping0, stiffness, damping);
                    return ErrorOf(stiffness, damping, x[4], x[5]);
                }

                var best = new[] { 0.0, 0.0, 0.0, 0.0, start.Attenuation, start.Inertia };
                double bestError = ErrorAt(best);
                var moves = (double[])s_firstMoves.Clone();
                var tried = new double[6];
                int tries = 1;
                while (tries < kMostTries)
                {
                    bool moved = false;
                    for (int j = 0; j < 6 && !moved; j++)
                        foreach (double sign in s_signs)
                        {
                            Array.Copy(best, tried, 6);
                            tried[j] = Math.Min(Math.Max(tried[j] + sign * moves[j], s_lowest[j]), s_highest[j]);
                            if (tried[j] == best[j]) continue;
                            double error = ErrorAt(tried);
                            tries++;
                            if (error >= bestError) continue;
                            (bestError, moved) = (error, true);
                            Array.Copy(tried, best, 6);
                            break;
                        }
                    if (moved) continue;
                    double most = 0.0;
                    for (int j = 0; j < 6; j++) most = Math.Max(most, moves[j] *= 0.5);
                    if (most < kFinest) break;
                }

                var result = new Result { Stiffness = new float[_count], Damping = new float[_count], Searched = true, Tries = tries };
                Settings(best, stiffness0, damping0, result.Stiffness, result.Damping);
                result.Attenuation = (float)best[4];
                result.Inertia = (float)best[5];
                result.Error = (float)bestError;
                return result;
            }

            private void Settings(double[] x, double[] stiffness0, double[] damping0, float[] stiffness, float[] damping)
            {
                for (int i = 0; i < _count; i++)
                {
                    double t = _depth[i];
                    stiffness[i] = (float)Math.Min(stiffness0[i] * Math.Exp(x[0] * (1.0 - t) + x[1] * t), 1.0);
                    damping[i] = (float)Clamp01(damping0[i] + x[2] * (1.0 - t) + x[3] * t);
                }
            }

            /// <summary>How far the answer of the target with these fields is from the source's, and how differently it swings after a quick move.</summary>
            public double ErrorOf(IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, double attenuation, double inertia)
            {
                for (int i = 0; i < _count; i++)
                {
                    _stiffness[i] = stiffness[i];
                    _damping[i] = damping[i];
                }
                _chain.Load(_stiffness, _damping, attenuation, inertia, _gravity, Carried ? 1.0 : double.NaN);
                _chain.Answer(AnswerFit.Hz, _turnTried, _stepTried);
                double answer = 0.0;
                for (int i = 0; i < _count; i++)
                    for (int k = 0; k < AnswerFit.Hz.Length; k++)
                        answer += AnswerFit.Weight[k] * (Norm(_turnTried[i][k] - _turn[i][k]) + kStepWeight * Norm(_stepTried[i][k] - _step[i][k]));
                return answer / _size + FeelOff(true) + FeelOff(false);
            }

            public Comparison Compare(Result fit)
            {
                for (int i = 0; i < _count; i++)
                {
                    _stiffness[i] = fit.Stiffness[i];
                    _damping[i] = fit.Damping[i];
                }
                _chain.Load(_stiffness, _damping, fit.Attenuation, fit.Inertia, _gravity, Carried ? 1.0 : double.NaN);
                Feel turn = Kick(true), step = Kick(false);
                double Ratio(double a, double b) => b > 1e-9 ? a / b : 1.0;
                return new Comparison(Ratio(turn.Peak, _turnFeel.Peak), Ratio(step.Peak, _stepFeel.Peak), Ratio(turn.Settle, _turnFeel.Settle), Ratio(step.Settle, _stepFeel.Settle),
                    Math.Max(turn.SwingBack - _turnFeel.SwingBack, step.SwingBack - _stepFeel.SwingBack));
            }

            private Feel Kick(bool turning)
            {
                for (int t = 0; t < _tip90.Length; t++)
                {
                    double move = Ease(t / MagicaFitChain.StepRate);
                    (_place90[t], _turn90[t]) = turning ? (0.0, kTurn * move) : (kStep * move, 0.0);
                }
                _chain.Run(_place90, _turn90, _tip90);
                return Feel.Of(_tip90, MagicaFitChain.StepRate);
            }

            private double FeelOff(bool turning)
            {
                var wanted = turning ? _turnFeel : _stepFeel;
                // Against a tenth of the larger swing, so that one which hardly swings in the source has to stay still as well.
                double least = 0.1 * Math.Max(_turnFeel.Peak, _stepFeel.Peak);
                if (least < 1e-5) return 0.0;
                var got = Kick(turning);
                double peak = Math.Log((got.Peak + least) / (wanted.Peak + least));
                if (wanted.Peak < least) return 0.5 * peak * peak;
                double settle = Math.Log(Math.Max(got.Settle, 1e-3) / Math.Max(wanted.Settle, 1e-3));
                double back = Math.Max(got.SwingBack - wanted.SwingBack - kFreeSwingBack, 0.0);
                return 0.5 * peak * peak + 0.5 * settle * settle + 4.0 * back * back;
            }

            #endregion

            #region The source after a quick move

            /// <summary>The angle of the line from the root to the end away from the root's own direction, after a quick turn and after a quick step, every step at 60 Hz.</summary>
            private static (double[] turn, double[] step) SourceKick(IReadOnlyList<AnswerFit.Segment> chain)
            {
                int steps = (int)(kLooked * kSourceRate), count = chain.Count;
                var reach = new double[count + 1];
                for (int i = 0; i < count; i++) reach[i + 1] = reach[i] + Math.Max(chain[i].Length, 1e-6f);
                var results = new double[2][];
                for (int input = 0; input < 2; input++)
                {
                    bool turning = input == 0;
                    var move = new double[steps];
                    var angle = new double[steps];
                    for (int t = 0; t < steps; t++)
                    {
                        double share = Ease(t / kSourceRate);
                        (move[t], angle[t]) = turning ? (0.0, kTurn * share) : (kStep * share, 0.0);
                    }
                    var place = (double[])move.Clone();
                    var direction = (double[])angle.Clone();
                    var tip = new double[steps];
                    for (int i = 0; i < count; i++)
                    {
                        var segment = chain[i];
                        double ret = Clamp01(segment.Return), kept = Clamp01(segment.Keep) * (1.0 - ret), hold = Clamp01(segment.Hold) * (1.0 - ret);
                        double gravity = Math.Min(Math.Max(segment.Gravity, 0f), 1.0 - ret), pull = ret + gravity;
                        double follow = Clamp01(turning ? segment.TurnFollow : segment.MoveFollow), length = Math.Max(segment.Length, 1e-6f);
                        // How far a point at this length goes in a step when everything moves along with the root.
                        double Carried(int t, int joint) => t > 0 ? move[t] - move[t - 1] + reach[joint] * (angle[t] - angle[t - 1]) : 0.0;
                        for (int t = 0; t < steps; t++)
                        {
                            double last = t > 0 ? tip[t - 1] : 0.0, before = t > 1 ? tip[t - 2] : 0.0, moved = t > 0 ? place[t] - place[t - 1] : 0.0;
                            tip[t] = (1.0 - pull) * last + kept * (last - before) + follow * ((1.0 - pull) * Carried(t, i + 1) - kept * Carried(t - 1, i + 1))
                                     + ret * (place[t] + length * direction[t]) + gravity * (place[t] + length * angle[t]) + hold * (moved - follow * Carried(t, i));
                        }
                        for (int t = 0; t < steps; t++)
                        {
                            direction[t] = (tip[t] - place[t]) / length;
                            place[t] = tip[t];
                        }
                        tip = new double[steps];
                    }
                    var result = new double[steps];
                    for (int t = 0; t < steps; t++) result[t] = (place[t] - move[t]) / reach[count] - angle[t];
                    results[input] = result;
                }
                return (results[0], results[1]);
            }

            #endregion
        }

        /// <summary>How a chain swings after a quick move: the largest swing, the seconds until it stays below a tenth of that, and how far it then swings past rest as a share of it.</summary>
        private readonly struct Feel
        {
            public readonly double Peak, Settle, SwingBack;

            private Feel(double peak, double settle, double swingBack) => (Peak, Settle, SwingBack) = (peak, settle, swingBack);

            public static Feel Of(double[] tip, double rate)
            {
                int from = (int)Math.Round(kMoveStart * rate), last = tip.Length - 1, most = from;
                double peak = 0.0;
                for (int t = from; t <= last; t++)
                {
                    double size = Math.Abs(tip[t] - tip[last]);
                    if (size > peak) (peak, most) = (size, t);
                }
                if (peak < 1e-9) return new Feel(0.0, 0.0, 0.0);
                int settled = from;
                for (int t = from; t <= last; t++)
                    if (Math.Abs(tip[t] - tip[last]) > 0.1 * peak) settled = t;
                double sign = Math.Sign(tip[most] - tip[last]), past = 0.0;
                for (int t = most; t <= last; t++) past = Math.Max(past, -(tip[t] - tip[last]) * sign);
                return new Feel(peak, (settled - from) / rate, past / peak);
            }
        }

        private static double Ease(double seconds)
        {
            double share = Math.Min(Math.Max((seconds - kMoveStart) / kMoveTime, 0.0), 1.0);
            return share * share * (3.0 - 2.0 * share);
        }

        private static Complex[][] Jagged(int count, int frequencies)
        {
            var arrays = new Complex[count][];
            for (int i = 0; i < count; i++) arrays[i] = new Complex[frequencies];
            return arrays;
        }

        private static double Norm(Complex value) => value.Real * value.Real + value.Imaginary * value.Imaginary;
        private static double Clamp01(double value) => value > 0.0 ? value < 1.0 ? value : 1.0 : 0.0;

        private static string KeyOf(IReadOnlyList<AnswerFit.Segment> chain, IReadOnlyList<double> gravity, bool search)
        {
            var key = new StringBuilder(search ? "s" : "-");
            for (int i = 0; i < chain.Count; i++)
            {
                var s = chain[i];
                foreach (float value in new[] { s.Return, s.Keep, s.Length, s.Hold, s.TurnFollow, s.MoveFollow, s.Gravity, s.Limit })
                    key.Append(' ').Append(value.ToString("R", CultureInfo.InvariantCulture));
                key.Append(' ').Append((gravity != null ? gravity[i] : 0.0).ToString("R", CultureInfo.InvariantCulture));
            }
            return key.ToString();
        }
    }
}
