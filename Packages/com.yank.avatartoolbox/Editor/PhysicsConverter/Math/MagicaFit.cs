using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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
            /// <summary>The round limit of every segment as a share of <see cref="Room.Widest"/>.</summary>
            public float LimitScale = 1f;
            /// <summary>How far it is from the source, 0 = the same.</summary>
            public float Error;
            public bool Searched;
            /// <summary>
            /// The values of the formula that takes one segment at a time, which a component got before whole chains were fitted:
            /// the fit would miss more of what is looked for (<see cref="Formula"/>).
            /// </summary>
            public bool FromFormula;
            /// <summary>
            /// The start, because what the search found was not nearer the source once gravity is found again for it
            /// (<see cref="Hanging"/>).
            /// </summary>
            public bool FromStart;
            /// <summary>How many settings were tried, and how long it took the first time.</summary>
            public int Tries;
            public double Milliseconds;

            public override string ToString()
            {
                string Of(float[] values) => string.Join(" ", values.Select(v => v.ToString("R", CultureInfo.InvariantCulture)));
                return string.Format(CultureInfo.InvariantCulture, "stiffness {0} damping {1} attenuation {2:R} inertia {3:R} carried {4} error {5:R} limit {6:R}{7}", Of(Stiffness), Of(Damping), Attenuation, Inertia, Carried, Error, LimitScale,
                    FromFormula ? " formula" : FromStart ? " start" : "");
            }

            public Result Copy()
            {
                var copy = (Result)MemberwiseClone();
                copy.Stiffness = (float[])Stiffness.Clone();
                copy.Damping = (float[])Damping.Clone();
                return copy;
            }
        }

        /// <summary>
        /// How far the angle limit of the source lets a segment turn away from its parent, in radians, from where the limit lets it
        /// rest: along the way it can turn most (towards the middle of a round limit, in the plane of a hinge, the pitch of a polar
        /// one) and at a right angle to that. A hinge leaves nothing across, and a limit whose edge is where the segment rests
        /// leaves nothing to one side. A round limit can only be the same all around.
        /// </summary>
        public struct Room
        {
            public float AlongLow, AlongHigh, AcrossLow, AcrossHigh;
            /// <summary>The widest angle of the limit, which the round limit of the target starts from; π = none.</summary>
            public float Widest;

            public static Room Free => new Room { AlongLow = -kOpen, AlongHigh = kOpen, AcrossLow = -kOpen, AcrossHigh = kOpen, Widest = (float)Math.PI };
            public bool IsFree => Widest >= Math.PI - 1e-3 && AlongLow <= -kOpen + 1e-3 && AlongHigh >= kOpen - 1e-3 && AcrossLow <= -kOpen + 1e-3 && AcrossHigh >= kOpen - 1e-3;
            internal bool Round => Math.Abs(AlongLow + AlongHigh) < 1e-3 && Math.Abs(AcrossLow + AcrossHigh) < 1e-3 && Math.Abs(AlongHigh - AcrossHigh) < 1e-3;

            public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0:R} {1:R} {2:R} {3:R} {4:R}", AlongLow, AlongHigh, AcrossLow, AcrossHigh, Widest);
        }

        /// <summary>
        /// The target's gravity as it was found for some fields: as strong as it takes for the chain to hang as far as the source's.
        /// Other fields let the same gravity bend the chain more or less, and gravity is found again for the fields that are chosen,
        /// so it pulls back as much weaker or stronger. A fit that took it as it is would make up for looser fields with a pull that
        /// is then gone, and end with a chain that does not come back to where it hangs.
        /// </summary>
        public sealed class Hanging
        {
            /// <summary>The fields it was found for, one for each segment.</summary>
            public float[] Stiffness, Damping;
            public float Attenuation;
            /// <summary>For every segment, how far that gravity moves its end to the side in a step at 90 Hz.</summary>
            public double[] Push;
            /// <summary>
            /// How many times as strong the component lets gravity get; below 1 = it is held weaker already, and the gravity a fit is
            /// given is that much of it.
            /// </summary>
            public double Most = double.PositiveInfinity;

            public override string ToString()
            {
                string Of<T>(IEnumerable<T> values) => string.Join(" ", values.Select(v => Convert.ToDouble(v).ToString("R", CultureInfo.InvariantCulture)));
                return string.Format(CultureInfo.InvariantCulture, "{0} | {1} | {2:R} | {3} | {4:R}", Of(Stiffness), Of(Damping), Attenuation, Of(Push), Most);
            }
        }

        /// <summary>More than a quick move turns a segment from its parent.</summary>
        private const float kOpen = (float)(Math.PI / 2.0);

        /// <summary>
        /// Every fit that was not known already, for measuring how long searching takes, with what it was given and what came out
        /// so that it can be looked at again. The newest last; at most <see cref="kMostLogged"/>.
        /// </summary>
        public static readonly List<(string name, int segments, bool searched, int tries, double milliseconds, string given, string found)> Log = new List<(string, int, bool, int, double, string, string)>();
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

        // The search: the stiffness of the start times e^(a(1 − t) + b·t), its damping plus c(1 − t) + d·t, the attenuation, the
        // inertia, and where the source has a limit, the size of the round one as a share of the widest angle.
        private static readonly double[] s_firstMoves = { 0.5, 0.5, 0.3, 0.3, 0.2, 0.2, 0.25 };
        private static readonly double[] s_lowest = { -6.0, -6.0, -1.0, -1.0, 0.0, 0.0, 0.1 }, s_highest = { 3.0, 3.0, 1.0, 1.0, 1.0, 1.0, 1.0 };
        // A room this wide or wider is not held at all in the small swings; a narrower one as much as it is narrower.
        private const double kWideRoom = 30.0 * Math.PI / 180.0;
        // Which way a chain is moved most depends on where it is on the avatar and how it moves, so the swings along and across
        // the source's limit count the same.
        private const double kAcross = 0.5;
        // A round limit smaller than this would hold the segment still.
        private const double kLeastCone = 1.0 * Math.PI / 180.0;

        // MagicaCloth2's limit keeps most of the speed it takes away, so a segment that is thrown against it comes back hard
        // and swings past rest. Only much damping takes that speed out in time: all of it below the narrower angle, none above
        // the wider one.
        private const double kNarrowCone = 10.0 * Math.PI / 180.0, kWideCone = 60.0 * Math.PI / 180.0;
        private static readonly double[] s_signs = { 1.0, -1.0 };
        private const double kFinest = 0.02;
        /// <summary>Less than this between following the movement and following the turning is the same.</summary>
        private const float kNoticed = 0.05f;
        /// <summary>Following this much of the root is following all of it.</summary>
        private const float kAll = 0.99f;
        private const int kMostTries = 400;

        private const int kMostKept = 4096;
        private static readonly Dictionary<string, Result> s_kept = new Dictionary<string, Result>();

        // What a converted chain is held to against the source: settling at most this much slower, swinging at least this far
        // (a longer chain less), and swinging back past rest at most this share more. The model's numbers miss the real ones by
        // about kModelSlack, so it has to stay that far inside them.
        private const double kMostSettle = 1.5, kLeastPeak = 0.6, kLeastLongPeak = 0.4, kMostSwingBack = 0.15, kModelSlack = 0.1, kSwingBackWeight = 4.0;
        private const int kShortChain = 5;
        // A chain that the most gravity of the component cannot bend as far as the source counts as much as a swing that much
        // too small.
        private const double kHangWeight = 0.5;
        // Nearer than the start by less than this share is not nearer.
        private const double kNoNearer = 1e-3;
        // As the formula had them: a segment with less way back than this has none, and so strong a one is as strong as any.
        private const float kLeastReturn = 1e-4f, kMostStrength = 50f;

        /// <param name="source">The source's segments from the root on, at 60 steps per second.</param>
        /// <param name="gravity">For every segment, how much the target's gravity pulls it back in a step of 90 Hz, see <see cref="MagicaFitChain.Load"/>. Null = none.</param>
        /// <param name="search">False: the start alone, which is quick.</param>
        /// <param name="name">For <see cref="Log"/>.</param>
        /// <param name="rooms">What the source's angle limit leaves every segment. Null = none.</param>
        /// <param name="rawMotion">The source keeps the movement it would have made without its limit (PhysBone Simplified).</param>
        /// <param name="hanging">
        /// How <paramref name="gravity"/> was found. It is found again for the fields that come out, so what the search finds is
        /// kept only where it is still nearer the source than the start with that gravity. Null = it stays as it is.
        /// </param>
        public static Result Fit(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, bool search, string name = null, IReadOnlyList<Room> rooms = null, bool rawMotion = false,
            Hanging hanging = null)
        {
            if (rooms != null && rooms.All(r => r.IsFree)) rooms = null;
            string key = KeyOf(source, gravity, search, rooms, rawMotion, hanging);
            lock (s_kept)
                if (s_kept.TryGetValue(key, out var known)) return known.Copy();

            var clock = Stopwatch.StartNew();
            var problem = new Problem(source, gravity, false, rooms, rawMotion);
            Result result;
            if (GoesAlong(problem, source))
            {
                // What does not swing at all goes along with the root, and swings as it would without that at what moves it
                // otherwise, such as the bones between the root and the component.
                var free = Free(source);
                var alone = new Problem(free, gravity, false);
                var (start, found) = Solve(alone, search);
                result = Rehung(found, start, new Problem(free, gravity, false, null, false, hanging));
                // The start is what the component gets without searching, and so stays as it is.
                if (search && !result.FromStart) result = Insure(alone, result, alone, Formula(free));
                result.Inertia = 1f;
            }
            else
            {
                var chosen = problem;
                // What follows the movement more than the turning: the component can give it all of the movement and only some of
                // the turning instead. Fitted at the same time as the other.
                var withCarried = source.Any(s => s.MoveFollow > s.TurnFollow + kNoticed)
                    ? Task.Run(() =>
                    {
                        var other = new Problem(source, gravity, true, rooms, rawMotion);
                        var (otherStart, otherFound) = Solve(other, search);
                        return (problem: other, start: otherStart, found: otherFound);
                    })
                    : null;
                var (start, found) = Solve(problem, search);
                if (withCarried != null)
                {
                    var (carriedProblem, carriedStart, carried) = withCarried.GetAwaiter().GetResult();
                    if (carried.Error < found.Error) (found, start, chosen) = (carried, carriedStart, carriedProblem);
                }
                result = Rehung(found, start, new Problem(source, gravity, chosen.Carried, rooms, rawMotion, hanging));
                if (search && !problem.Still && !result.FromStart) result = Insure(chosen, result, problem, Formula(source));
            }
            result.Milliseconds = clock.Elapsed.TotalMilliseconds;
            lock (s_kept)
            {
                if (s_kept.Count >= kMostKept) s_kept.Clear();
                s_kept[key] = result;
                if (Log.Count >= kMostLogged) Log.RemoveAt(0);
                Log.Add((name, source.Count, result.Searched, result.Tries, result.Milliseconds, key, result.ToString()));
            }
            return result.Copy();
        }

        private static bool GoesAlong(Problem problem, IReadOnlyList<AnswerFit.Segment> source) => problem.Still || source.All(s => s.TurnFollow >= kAll && s.MoveFollow >= kAll);

        private static AnswerFit.Segment[] Free(IReadOnlyList<AnswerFit.Segment> source) =>
            source.Select(s => new AnswerFit.Segment { Return = s.Return, Keep = s.Keep, Length = s.Length, Hold = s.Hold }).ToArray();

        /// <returns>The start, and what the search found from it (the start itself without searching).</returns>
        private static (Result start, Result found) Solve(Problem problem, bool search)
        {
            var start = problem.Start();
            start.Carried = problem.Carried;
            if (!search || problem.Still) return (start, start);
            var found = problem.Search(start);
            found.Carried = problem.Carried;
            return (start, found);
        }

        /// <summary>
        /// What the search found, unless it is no nearer the source than the start once gravity is found again for the fields,
        /// as the adapter does after the fit. The search takes the gravity it is given as it is, and where that pulls back as
        /// much as the fields, it can loosen them until gravity does all of it; with those fields so little gravity hangs the
        /// chain as far that nothing is left to bring it back.
        /// </summary>
        /// <param name="rehung">The same problem with the gravity found again for every setting.</param>
        private static Result Rehung(Result found, Result start, Problem rehung)
        {
            if (!found.Searched || !rehung.Rehangs) return found;
            double nearer = rehung.ErrorOf(found.Stiffness, found.Damping, found.Attenuation, found.Inertia, found.LimitScale);
            if (nearer <= rehung.ErrorOf(start.Stiffness, start.Damping, start.Attenuation, start.Inertia, start.LimitScale) * (1.0 - kNoNearer)) return found;
            var kept = start.Copy();
            (kept.Searched, kept.Tries, kept.FromStart) = (true, found.Tries, true);
            return kept;
        }

        /// <summary>
        /// The values a component got before whole chains were fitted: the first segment alone decides the damping and the
        /// attenuation, every segment's stiffness goes with its own way back and gets looser towards the end, and the inertia is
        /// what the source follows of the movement.
        /// </summary>
        public static Result Formula(IReadOnlyList<AnswerFit.Segment> source)
        {
            int count = source.Count;
            var first = source[0];
            if (first.Return < kLeastReturn)
            {
                var strongest = source.OrderByDescending(s => s.Return).First();
                first = new AnswerFit.Segment { Return = strongest.Return, Keep = strongest.Keep };
            }
            float strength = StrengthOf(first.Return);
            var response = new Response(strength / (1f + strength), first.Keep);
            var setting = MagicaMath.Solve(response, MagicaMath.LagOf(response, first.Hold));
            double whole = source.Sum(s => Math.Max(s.Length, 1e-6f)), reach = 0.0, moved = 0.0;
            var result = new Result { Stiffness = new float[count], Damping = new float[count], Attenuation = setting.Attenuation, FromFormula = true };
            for (int i = 0; i < count; i++)
            {
                double length = Math.Max(source[i].Length, 1e-6f), t = (reach += length) / whole;
                result.Stiffness[i] = (float)Math.Min(1.0, setting.Stiffness * StrengthOf(source[i].Return) / strength * (1.0 + (1.0 / count - 1.0) * t));
                result.Damping[i] = setting.Damping;
                moved += Clamp01(source[i].MoveFollow) * length;
            }
            result.Inertia = (float)(moved / whole);
            return result;
        }

        private static float StrengthOf(float ret) => Math.Min(ret / Math.Max(1f - ret, 1e-6f), kMostStrength);

        /// <summary>
        /// The fit, unless the model says that it misses more of what a converted chain is held to than the formula does: the
        /// search only comes as near the source as it can, and where that is not near enough, what components got before may be
        /// nearer to what is looked for.
        /// </summary>
        /// <param name="fitted">The problem <paramref name="fit"/> was found for; <paramref name="plain"/> without anything carried, for <paramref name="formula"/>.</param>
        private static Result Insure(Problem fitted, Result fit, Problem plain, Result formula)
        {
            if (fitted.Still || plain.Still) return fit;
            int count = fit.Stiffness.Length;
            double missed = fitted.Compare(fit).Missed(count);
            if (missed <= 0.0 || plain.Compare(formula).Missed(count) >= missed) return fit;
            formula.Error = (float)plain.ErrorOf(formula.Stiffness, formula.Damping, formula.Attenuation, formula.Inertia);
            formula.Searched = fit.Searched;
            formula.Tries = fit.Tries;
            return formula;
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

            /// <summary>
            /// How far it is outside what a converted chain is held to, 0 = inside: settling at most 1.5 times as long, swinging at
            /// least 0.6 times as far (0.4 for more than five segments) and swinging back at most 0.15 more. The model's numbers miss
            /// the real ones by about 0.1, so it has to stay that far inside them.
            /// </summary>
            public double Missed(int segments)
            {
                double slowest = kMostSettle - kModelSlack, least = (segments > kShortChain ? kLeastLongPeak : kLeastPeak) + kModelSlack;
                static double Over(double value, double line) => value > line ? Math.Log(value / line) : 0.0;
                return Over(SettleTurn, slowest) + Over(SettleStep, slowest) + Over(least, Math.Max(PeakTurn, 1e-3)) + Over(least, Math.Max(PeakStep, 1e-3))
                       + kSwingBackWeight * Math.Max(SwingBack - (kMostSwingBack - kModelSlack), 0.0);
            }

            public override string ToString() => string.Format(CultureInfo.InvariantCulture, "peak {0:F2}/{1:F2} settle {2:F2}/{3:F2} back {4:+0.00;-0.00}", PeakTurn, PeakStep, SettleTurn, SettleStep, SwingBack);
        }

        /// <param name="rooms">Against the source as its limit keeps it, all ways together; null = no limit. The target has its round limit.</param>
        public static Comparison Compare(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, Result fit, IReadOnlyList<Room> rooms = null, bool rawMotion = false,
            Hanging hanging = null) =>
            new Problem(source, gravity, fit.Carried, rooms, rawMotion, hanging).Compare(fit);

        /// <summary>
        /// How far a fit is from the source with the gravity it gets, as <see cref="Result.Error"/>, and as much more as that gravity
        /// falls short of what it would need to hang as far as the source.
        /// </summary>
        /// <param name="held">The share of the gravity it needs that it gets, 1 = all.</param>
        public static double ErrorOf(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, Result fit, double held, IReadOnlyList<Room> rooms = null, bool rawMotion = false)
        {
            if (rooms != null && rooms.All(r => r.IsFree)) rooms = null;
            var problem = new Problem(source, gravity, fit.Carried, rooms, rawMotion);
            // As it was fitted.
            if (GoesAlong(problem, source)) problem = new Problem(Free(source), gravity, false);
            double error = problem.Still ? 0.0 : problem.ErrorOf(fit.Stiffness, fit.Damping, fit.Attenuation, fit.Inertia, fit.LimitScale);
            if (!(held < 1.0)) return error;
            double off = Math.Log(Math.Max(held, 1e-6));
            return error + kHangWeight * off * off;
        }

        /// <summary>For looking at a fit: the peak, the seconds until settled and the swing back after a quick turn and a quick step, of the source and of the target.</summary>
        internal static string Describe(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, Result fit, IReadOnlyList<Room> rooms = null, bool rawMotion = false,
            Hanging hanging = null) =>
            new Problem(source, gravity, fit.Carried, rooms, rawMotion, hanging).Describe(fit);

        /// <summary>
        /// The share of the gravity that <paramref name="hanging"/> was found with that a fit's fields need to hang as far, and the
        /// share of that the component lets it have.
        /// </summary>
        public static (double needed, double used) GravityFor(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, Result fit, Hanging hanging) =>
            new Problem(source, gravity, fit.Carried, null, false, hanging).GravityFor(fit);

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
            // Where the source has a limit: the answer of the source held as much as its room is narrow, along and across; how it
            // swings after a quick move along and across, both ways, and all of them together; the target's round limit at a
            // scale of 1 and as tried.
            private readonly bool _limited;
            private readonly Complex[][] _turnAlong, _stepAlong, _turnAcross, _stepAcross;
            private readonly List<(Feel turn, Feel step)> _ways;
            private readonly Feel _turnWays, _stepWays;
            private readonly double _least;
            private readonly double[] _cone, _limit;
            // Where gravity is found again for the fields: how far it moves every segment in a step, how far the chain hangs with
            // the fields it was found for, how much stronger it may get, and the gravity as tried.
            private readonly double[] _push, _pulled;
            private readonly double _hung, _most;

            /// <summary>The source does not swing at all.</summary>
            public bool Still => _size < 1e-18;
            /// <summary>The target is given all of the root's movement, see <see cref="Result.Carried"/>.</summary>
            public bool Carried { get; }
            /// <summary>Gravity is found again for every setting, see <see cref="Hanging"/>.</summary>
            public bool Rehangs => _push != null;

            public Problem(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<double> gravity, bool carried, IReadOnlyList<Room> rooms = null, bool rawMotion = false, Hanging hanging = null)
            {
                _source = source;
                Carried = carried;
                _count = source.Count;
                _length = new double[_count];
                _depth = new double[_count];
                _gravity = new double[_count];
                _pulled = new double[_count];
                double whole = 0.0, reach = 0.0;
                for (int i = 0; i < _count; i++) whole += _length[i] = Math.Max(source[i].Length, 1e-6f);
                for (int i = 0; i < _count; i++)
                {
                    _depth[i] = (reach += _length[i]) / whole;
                    _pulled[i] = _gravity[i] = gravity != null ? gravity[i] : 0.0;
                }
                _chain = new MagicaFitChain(_length);
                if (hanging?.Push != null && gravity != null && _gravity.Any(g => g > 0.0) && hanging.Push.Any(p => p > 0.0) && hanging.Most > 0.0)
                {
                    _push = hanging.Push.ToArray();
                    _most = hanging.Most;
                    _hung = _chain.Sag(hanging.Stiffness.Select(s => (double)s).ToArray(), hanging.Damping.Select(d => (double)d).ToArray(), hanging.Attenuation, _push);
                    if (!(_hung > 0.0 && _hung < double.PositiveInfinity)) _push = null;
                    // What it was given is what the component takes of what was found.
                    else if (_most < 1.0)
                        for (int i = 0; i < _count; i++) _gravity[i] /= _most;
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

                int steps = (int)(kLooked * MagicaFitChain.StepRate);
                _place90 = new double[steps];
                _turn90 = new double[steps];
                _tip90 = new double[steps];
                _stiffness = new double[_count];
                _damping = new double[_count];

                if (rooms == null || rooms.All(r => r.IsFree)) return;
                _limited = true;
                _cone = new double[_count];
                _limit = new double[_count];
                for (int i = 0; i < _count; i++) _cone[i] = Math.Min(rooms[i].Widest, Math.PI);
                AnswerFit.SourceAnswer(Held(source, rooms, true), out _turnAlong, out _stepAlong);
                AnswerFit.SourceAnswer(Held(source, rooms, false), out _turnAcross, out _stepAcross);
                // The target is the same all around; the source's room is not, and not to both sides.
                bool round = rooms.All(r => r.Round);
                _ways = new List<(Feel, Feel)>();
                var weights = new List<double>();
                foreach (bool along in round ? new[] { true } : new[] { true, false })
                    foreach (double sign in round ? new[] { 1.0 } : new[] { 1.0, -1.0 })
                    {
                        var (turnWay, stepWay) = SourceKick(source, rooms, along, sign, rawMotion);
                        _ways.Add((Feel.Of(turnWay, kSourceRate), Feel.Of(stepWay, kSourceRate)));
                        weights.Add(along ? 1.0 - kAcross : kAcross);
                    }
                foreach (var (turn, step) in _ways) _least = Math.Max(_least, 0.1 * Math.Max(turn.Peak, step.Peak));
                // The target swings as far whichever way it is moved, so it is held to how far the source swings on the whole: not
                // to each way, where a way the source cannot swing at all would hold it nearly still.
                _turnWays = Feel.Mix(_ways.Select((w, i) => (w.turn, weights[i])).ToList());
                _stepWays = Feel.Mix(_ways.Select((w, i) => (w.step, weights[i])).ToList());
            }

            /// <summary>The same problem with room of its own to try settings in, so that both can be used at the same time.</summary>
            private Problem(Problem other)
            {
                Carried = other.Carried;
                (_source, _count, _length, _depth, _gravity) = (other._source, other._count, other._length, other._depth, other._gravity);
                (_turn, _step, _size, _turnFeel, _stepFeel) = (other._turn, other._step, other._size, other._turnFeel, other._stepFeel);
                (_limited, _turnAlong, _stepAlong, _turnAcross, _stepAcross) = (other._limited, other._turnAlong, other._stepAlong, other._turnAcross, other._stepAcross);
                (_ways, _turnWays, _stepWays, _least, _cone) = (other._ways, other._turnWays, other._stepWays, other._least, other._cone);
                (_push, _hung, _most) = (other._push, other._hung, other._most);
                _pulled = (double[])other._pulled.Clone();
                _chain = new MagicaFitChain(_length);
                int frequencies = AnswerFit.Hz.Length;
                _turnTried = Jagged(_count, frequencies);
                _stepTried = Jagged(_count, frequencies);
                _place90 = new double[other._place90.Length];
                _turn90 = new double[other._turn90.Length];
                _tip90 = new double[other._tip90.Length];
                _stiffness = new double[_count];
                _damping = new double[_count];
                if (_limited) _limit = new double[_count];
            }

            /// <summary>The source with every segment going along with its parent as much as its room is narrow, which is what a limit does to the small swings.</summary>
            private static AnswerFit.Segment[] Held(IReadOnlyList<AnswerFit.Segment> source, IReadOnlyList<Room> rooms, bool along)
            {
                var held = source.ToArray();
                for (int i = 0; i < held.Length; i++)
                {
                    var room = rooms[i];
                    double width = along ? room.AlongHigh - room.AlongLow : room.AcrossHigh - room.AcrossLow, share = Clamp01(1.0 - width / kWideRoom);
                    held[i].TurnFollow += (float)(share * (1.0 - held[i].TurnFollow));
                    held[i].MoveFollow += (float)(share * (1.0 - held[i].MoveFollow));
                }
                return held;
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
                // Every attenuation on its own, at the same time; each keeps the inertias that came nearer than the ones before it.
                // Of all of those, the first that is nearer than all before it in the same order is taken, as one at a time would.
                var nearer = new List<(double total, int[] picks)>[kSteps + 1];
                Parallel.For(0, kSteps + 1, MagicaMath.Threads, ai =>
                {
                    var gain = new Complex[cells, frequencies];
                    var carry = new Complex[cells, frequencies];
                    var allowed = new bool[cells];
                    var turnPlace = new Complex[frequencies];
                    var stepPlace = new Complex[frequencies];
                    var turnShown = new Complex[frequencies];
                    var stepShown = new Complex[frequencies];
                    var picks = new int[_count];
                    double bestError = double.MaxValue;
                    var kept = nearer[ai] = new List<(double total, int[] picks)>();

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
                        if (total >= bestError) kept.Add((double.MaxValue, null));
                        else
                        {
                            bestError = total;
                            kept.Add((total, (int[])picks.Clone()));
                        }
                    }
                });

                double bestAttenuation = 0.0, bestInertia = 0.0, nearest = double.MaxValue;
                var bestPicks = new int[_count];
                for (int ai = 0; ai <= kSteps; ai++)
                    for (int mi = 0; mi <= kSteps; mi++)
                    {
                        var (total, picks) = nearer[ai][mi];
                        if (total >= nearest) continue;
                        (nearest, bestAttenuation, bestInertia) = (total, (double)ai / kSteps, (double)mi / kSteps);
                        Array.Copy(picks, bestPicks, _count);
                    }

                var result = new Result { Stiffness = new float[_count], Damping = new float[_count], Attenuation = (float)bestAttenuation, Inertia = (float)bestInertia };
                for (int i = 0; i < _count; i++)
                {
                    int pick = bestPicks[i];
                    result.Stiffness[i] = (float)Math.Min(MagicaMath.FieldOfReturn(returns[pick / kKeeps]), 1.0);
                    result.Damping[i] = (float)Math.Max(Clamp01((1.0 - keeps[pick % kKeeps]) / 0.2), LeastDamping(i, 1.0));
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
                int count = _limited ? 7 : 6;
                // The ways from the best so far are tried in turn and the first one that is nearer is taken. A few of them are
                // tried at the same time, each on a copy of the problem, and the first nearer one in the same order is taken, so the
                // search goes the same way and counts the same tries as one at a time.
                var copies = new Problem[Math.Max(1, Math.Min(MagicaMath.Threads.MaxDegreeOfParallelism, 2 * count))];
                var stiffness = new float[copies.Length][];
                var damping = new float[copies.Length][];
                for (int c = 0; c < copies.Length; c++)
                {
                    copies[c] = c == 0 ? this : new Problem(this);
                    stiffness[c] = new float[_count];
                    damping[c] = new float[_count];
                }

                double ErrorAt(int copy, double[] x)
                {
                    Settings(x, stiffness0, damping0, stiffness[copy], damping[copy]);
                    return copies[copy].ErrorOf(stiffness[copy], damping[copy], x[4], x[5], x[6]);
                }

                var best = new[] { 0.0, 0.0, 0.0, 0.0, start.Attenuation, start.Inertia, 1.0 };
                double bestError = ErrorAt(0, best);
                var moves = (double[])s_firstMoves.Clone();
                var tried = new double[2 * count][];
                for (int i = 0; i < tried.Length; i++) tried[i] = new double[7];
                var errors = new double[tried.Length];
                int tries = 1;
                while (tries < kMostTries)
                {
                    int ways = 0;
                    for (int j = 0; j < count; j++)
                        foreach (double sign in s_signs)
                        {
                            var way = tried[ways];
                            Array.Copy(best, way, 7);
                            way[j] = Math.Min(Math.Max(way[j] + sign * moves[j], s_lowest[j]), s_highest[j]);
                            if (way[j] != best[j]) ways++;
                        }
                    int taken = -1;
                    for (int from = 0; from < ways && taken < 0; from += copies.Length)
                    {
                        int to = Math.Min(from + copies.Length, ways), first = from;
                        if (to - from == 1) errors[from] = ErrorAt(0, tried[from]);
                        else Parallel.For(from, to, MagicaMath.Threads, i => errors[i] = ErrorAt(i - first, tried[i]));
                        for (int i = from; i < to && taken < 0; i++)
                            if (!(errors[i] >= bestError)) taken = i;
                    }
                    if (taken >= 0)
                    {
                        tries += taken + 1;
                        bestError = errors[taken];
                        Array.Copy(tried[taken], best, 7);
                        continue;
                    }
                    tries += ways;
                    double most = 0.0;
                    for (int j = 0; j < count; j++) most = Math.Max(most, moves[j] *= 0.5);
                    if (most < kFinest) break;
                }

                var result = new Result { Stiffness = new float[_count], Damping = new float[_count], Searched = true, Tries = tries };
                Settings(best, stiffness0, damping0, result.Stiffness, result.Damping);
                result.Attenuation = (float)best[4];
                result.Inertia = (float)best[5];
                result.LimitScale = (float)best[6];
                result.Error = (float)bestError;
                return result;
            }

            private void Settings(double[] x, double[] stiffness0, double[] damping0, float[] stiffness, float[] damping)
            {
                for (int i = 0; i < _count; i++)
                {
                    double t = _depth[i];
                    stiffness[i] = (float)Math.Min(stiffness0[i] * Math.Exp(x[0] * (1.0 - t) + x[1] * t), 1.0);
                    damping[i] = (float)Math.Max(Clamp01(damping0[i] + x[2] * (1.0 - t) + x[3] * t), LeastDamping(i, x[6]));
                }
            }

            /// <summary>The damping a segment needs not to be thrown back by the target's round limit of this scale.</summary>
            public double LeastDamping(int segment, double scale)
            {
                if (!_limited || _cone[segment] >= Math.PI) return 0.0;
                return Clamp01((kWideCone - _cone[segment] * scale) / (kWideCone - kNarrowCone));
            }

            /// <summary>
            /// Puts the gravity for the fields in <see cref="_stiffness"/> and <see cref="_damping"/> into <see cref="_pulled"/>: the
            /// share of the one it was found with that hangs the chain as far, as much of it as the component takes.
            /// </summary>
            /// <returns>The share needed, and the share used.</returns>
            private (double needed, double used) Rehang(double attenuation)
            {
                if (_push == null) return (1.0, 1.0);
                double sag = _chain.Sag(_stiffness, _damping, attenuation, _push);
                double needed = sag < double.PositiveInfinity ? _hung / sag : 0.0, used = Math.Min(needed, _most);
                for (int i = 0; i < _count; i++) _pulled[i] = _gravity[i] * used;
                return (needed, used);
            }

            /// <summary>How much it counts that the gravity can't get strong enough to hang the chain as far as the source.</summary>
            private static double Unhung((double needed, double used) share)
            {
                if (share.used >= share.needed || share.needed <= 0.0) return 0.0;
                double held = Math.Log(share.used / share.needed);
                return kHangWeight * held * held;
            }

            public (double needed, double used) GravityFor(Result fit)
            {
                for (int i = 0; i < _count; i++)
                {
                    _stiffness[i] = fit.Stiffness[i];
                    _damping[i] = fit.Damping[i];
                }
                return Rehang(fit.Attenuation);
            }

            /// <summary>How far the answer of the target with these fields is from the source's, and how differently it swings after a quick move.</summary>
            /// <param name="scale">The target's round limit as a share of the widest angle of the source's.</param>
            public double ErrorOf(IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, double attenuation, double inertia, double scale = 1.0)
            {
                for (int i = 0; i < _count; i++)
                {
                    _stiffness[i] = stiffness[i];
                    _damping[i] = damping[i];
                }
                double unhung = Unhung(Rehang(attenuation));
                _chain.Load(_stiffness, _damping, attenuation, inertia, _pulled, Carried ? 1.0 : double.NaN);
                _chain.Answer(AnswerFit.Hz, _turnTried, _stepTried);
                double answer = 0.0;
                if (!_limited)
                {
                    for (int i = 0; i < _count; i++)
                        for (int k = 0; k < AnswerFit.Hz.Length; k++)
                            answer += AnswerFit.Weight[k] * (Norm(_turnTried[i][k] - _turn[i][k]) + kStepWeight * Norm(_stepTried[i][k] - _step[i][k]));
                    return answer / _size + FeelOff(true) + FeelOff(false) + unhung;
                }

                // Against the source as it swings along and across its limit: the target swings the same all around.
                for (int i = 0; i < _count; i++)
                    for (int k = 0; k < AnswerFit.Hz.Length; k++)
                        answer += AnswerFit.Weight[k] * ((1.0 - kAcross) * (Norm(_turnTried[i][k] - _turnAlong[i][k]) + kStepWeight * Norm(_stepTried[i][k] - _stepAlong[i][k]))
                                                         + kAcross * (Norm(_turnTried[i][k] - _turnAcross[i][k]) + kStepWeight * Norm(_stepTried[i][k] - _stepAcross[i][k])));
                for (int i = 0; i < _count; i++) _limit[i] = _cone[i] >= Math.PI ? Math.PI : Math.Max(_cone[i] * scale, kLeastCone);
                Feel turned = KickLimited(true), stepped = KickLimited(false);
                return answer / _size + Off(_turnWays, turned, _least) + Off(_stepWays, stepped, _least) + unhung;
            }

            private Feel KickLimited(bool turning)
            {
                for (int t = 0; t < _tip90.Length; t++)
                {
                    double move = Ease(t / MagicaFitChain.StepRate);
                    (_place90[t], _turn90[t]) = turning ? (0.0, kTurn * move) : (kStep * move, 0.0);
                }
                _chain.RunLimited(_place90, _turn90, _limit, _tip90);
                return Feel.Of(_tip90, MagicaFitChain.StepRate);
            }

            /// <summary>For looking at a fit: how the source swings each way, and the target without and with its limit.</summary>
            public string Describe(Result fit)
            {
                for (int i = 0; i < _count; i++)
                {
                    _stiffness[i] = fit.Stiffness[i];
                    _damping[i] = fit.Damping[i];
                }
                var (needed, used) = Rehang(fit.Attenuation);
                _chain.Load(_stiffness, _damping, fit.Attenuation, fit.Inertia, _pulled, Carried ? 1.0 : double.NaN);
                var text = new StringBuilder();
                if (_push != null) text.Append(string.Format(CultureInfo.InvariantCulture, "gravity ×{0:F3} (needs ×{1:F3}) | ", used, needed));
                text.Append("source ").Append(_turnFeel).Append(" / ").Append(_stepFeel);
                if (_ways != null)
                {
                    foreach (var (turn, step) in _ways) text.Append(" | way ").Append(turn).Append(" / ").Append(step);
                    text.Append(" | ways ").Append(_turnWays).Append(" / ").Append(_stepWays);
                }
                text.Append(" | target ").Append(Kick(true)).Append(" / ").Append(Kick(false));
                if (_limited)
                {
                    for (int i = 0; i < _count; i++) _limit[i] = _cone[i] >= Math.PI ? Math.PI : Math.Max(_cone[i] * fit.LimitScale, kLeastCone);
                    text.Append(" | limited ").Append(KickLimited(true)).Append(" / ").Append(KickLimited(false));
                }
                return text.ToString();
            }

            public Comparison Compare(Result fit)
            {
                for (int i = 0; i < _count; i++)
                {
                    _stiffness[i] = fit.Stiffness[i];
                    _damping[i] = fit.Damping[i];
                }
                Rehang(fit.Attenuation);
                _chain.Load(_stiffness, _damping, fit.Attenuation, fit.Inertia, _pulled, Carried ? 1.0 : double.NaN);
                Feel turn, step, turnFeel = _limited ? _turnWays : _turnFeel, stepFeel = _limited ? _stepWays : _stepFeel;
                if (_limited)
                {
                    for (int i = 0; i < _count; i++) _limit[i] = _cone[i] >= Math.PI ? Math.PI : Math.Max(_cone[i] * fit.LimitScale, kLeastCone);
                    (turn, step) = (KickLimited(true), KickLimited(false));
                }
                else (turn, step) = (Kick(true), Kick(false));
                double Ratio(double a, double b) => b > 1e-9 ? a / b : 1.0;
                return new Comparison(Ratio(turn.Peak, turnFeel.Peak), Ratio(step.Peak, stepFeel.Peak), Ratio(turn.Settle, turnFeel.Settle), Ratio(step.Settle, stepFeel.Settle),
                    Math.Max(turn.SwingBack - turnFeel.SwingBack, step.SwingBack - stepFeel.SwingBack));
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

            private double FeelOff(bool turning) => Off(turning ? _turnFeel : _stepFeel, Kick(turning), 0.1 * Math.Max(_turnFeel.Peak, _stepFeel.Peak));

            /// <param name="least">
            /// Against a tenth of the larger swing, so that one which hardly swings in the source has to stay still as well.
            /// </param>
            private static double Off(Feel wanted, Feel got, double least)
            {
                if (least < 1e-5) return 0.0;
                double peak = Math.Log((got.Peak + least) / (wanted.Peak + least));
                if (wanted.Peak < least) return 0.5 * peak * peak;
                double settle = Math.Log(Math.Max(got.Settle, 1e-3) / Math.Max(wanted.Settle, 1e-3));
                double back = Math.Max(got.SwingBack - wanted.SwingBack - kFreeSwingBack, 0.0);
                return 0.5 * peak * peak + 0.5 * settle * settle + 4.0 * back * back;
            }

            #endregion

            #region The source after a quick move

            /// <summary>The angle of the line from the root to the end away from the root's own direction, after a quick turn and after a quick step, every step at 60 Hz.</summary>
            /// <param name="rooms">Null = no limit; otherwise each segment is kept in its room <paramref name="along"/> it or across, the room turned around for a <paramref name="sign"/> of −1.</param>
            /// <param name="rawMotion">The speed is what the segment would have moved without the limit, which a limit then does not take away.</param>
            private static (double[] turn, double[] step) SourceKick(IReadOnlyList<AnswerFit.Segment> chain, IReadOnlyList<Room> rooms = null, bool along = true, double sign = 1.0, bool rawMotion = false)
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
                    var free = new double[steps];
                    for (int i = 0; i < count; i++)
                    {
                        var segment = chain[i];
                        double low = -kOpen, high = kOpen;
                        if (rooms != null) (low, high) = along ? (rooms[i].AlongLow, rooms[i].AlongHigh) : (rooms[i].AcrossLow, rooms[i].AcrossHigh);
                        if (sign < 0.0) (low, high) = (-high, -low);
                        bool held = low > -kOpen || high < kOpen;
                        double ret = Clamp01(segment.Return), kept = Clamp01(segment.Keep) * (1.0 - ret), hold = Clamp01(segment.Hold) * (1.0 - ret);
                        double gravity = Math.Min(Math.Max(segment.Gravity, 0f), 1.0 - ret), pull = ret + gravity;
                        double follow = Clamp01(turning ? segment.TurnFollow : segment.MoveFollow), length = Math.Max(segment.Length, 1e-6f);
                        // How far a point at this length goes in a step when everything moves along with the root.
                        double Carried(int t, int joint) => t > 0 ? move[t] - move[t - 1] + reach[joint] * (angle[t] - angle[t - 1]) : 0.0;
                        for (int t = 0; t < steps; t++)
                        {
                            double last = t > 0 ? tip[t - 1] : 0.0, before = t > 1 ? tip[t - 2] : 0.0, moved = t > 0 ? place[t] - place[t - 1] : 0.0;
                            double speed = (rawMotion && t > 0 ? free[t - 1] : last) - before;
                            tip[t] = free[t] = (1.0 - pull) * last + kept * speed + follow * ((1.0 - pull) * Carried(t, i + 1) - kept * Carried(t - 1, i + 1))
                                     + ret * (place[t] + length * direction[t]) + gravity * (place[t] + length * angle[t]) + hold * (moved - follow * Carried(t, i));
                            if (!held) continue;
                            // The limit puts it back where it may be, and what it took away is gone from the speed as well.
                            double own = (tip[t] - place[t]) / length - direction[t];
                            if (own < low) tip[t] = place[t] + length * (direction[t] + low);
                            else if (own > high) tip[t] = place[t] + length * (direction[t] + high);
                        }
                        for (int t = 0; t < steps; t++)
                        {
                            direction[t] = (tip[t] - place[t]) / length;
                            place[t] = tip[t];
                        }
                        tip = new double[steps];
                        free = new double[steps];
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

            /// <summary>
            /// How the source swings on the whole when what moves it comes from every way in turn: the root mean square of the
            /// peaks, and the settling and swinging back of the ways that swing most.
            /// </summary>
            public static Feel Mix(IReadOnlyList<(Feel feel, double weight)> ways)
            {
                double energy = 0.0, weights = 0.0, settle = 0.0, back = 0.0;
                foreach (var (feel, weight) in ways)
                {
                    energy += weight * feel.Peak * feel.Peak;
                    weights += weight;
                }
                if (energy <= 0.0 || weights <= 0.0) return ways[0].feel;
                foreach (var (feel, weight) in ways)
                {
                    double share = weight * feel.Peak * feel.Peak / energy;
                    settle += share * Math.Log(Math.Max(feel.Settle, 1e-3));
                    back += share * feel.SwingBack;
                }
                return new Feel(Math.Sqrt(energy / weights), Math.Exp(settle), back);
            }

            public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0:F1}° {1:F2} s {2:F2}", Peak * 180.0 / Math.PI, Settle, SwingBack);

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

        private static string KeyOf(IReadOnlyList<AnswerFit.Segment> chain, IReadOnlyList<double> gravity, bool search, IReadOnlyList<Room> rooms, bool rawMotion, Hanging hanging)
        {
            var key = new StringBuilder(search ? "s" : "-");
            if (rooms != null)
            {
                key.Append(rawMotion ? " raw" : " rooms");
                foreach (var room in rooms) key.Append(' ').Append(room);
                key.Append(" |");
            }
            if (hanging?.Push != null) key.Append(" hung ").Append(hanging).Append(" |");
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
