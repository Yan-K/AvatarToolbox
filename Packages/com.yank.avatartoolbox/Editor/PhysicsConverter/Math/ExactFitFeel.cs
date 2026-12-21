using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// How differently a chain moves from the one it is converted from, in what is seen: where its segments point, and after a
    /// quick turn and a quick step how far its end swings, how long it takes to settle, how far it swings back past rest and how
    /// fast it moves. 0 = the same. The angles alone let a chain that settles twice as slowly look nearly as good as one that
    /// swings the same, as both are close to rest most of the time.
    /// </summary>
    internal sealed class ExactFitFeel
    {
        // The motion: 35° about the up axis in 0.15 s at 0.2 s, 15 cm to the side in 0.15 s at 3.2 s, then leaning forward 60°.
        // The parts with the turn and the step are where the swing is looked at, from the step where they begin.
        private const int kSteps = 444, kTurnEnd = 190, kStepEnd = 372, kTurnFrom = 12, kStepFrom = 2;
        // A swing smaller than this, in radians, says nothing about how it swings (2°).
        private const double kSmall = 0.035;
        // Where the source hardly moves, the segments are still to point the same way within about 2°.
        private const double kLeastMovement = kSmall * kSmall;
        // How much the swing back past rest may be more than the source's before it counts.
        private const double kFreeOver = 0.05;
        private const double kPeakWeight = 0.5, kSettleWeight = 0.5, kOverWeight = 4.0, kSpeedWeight = 0.5;

        private static ChainMotion s_motion;

        /// <summary>The motion that both chains go through.</summary>
        public static ChainMotion Motion => s_motion ??= MakeMotion();

        private static ChainMotion MakeMotion()
        {
            var places = new List<Vector3>(kSteps);
            var turns = new List<Quaternion>(kSteps);
            for (int i = 0; i < kSteps; i++)
            {
                float t = i / 60f;
                places.Add(new Vector3(0.15f * Ease(t, 3.2f, 3.35f), 0f, 0f));
                turns.Add(Quaternion.AngleAxis(-60f * Ease(t, 6.2f, 6.45f), Vector3.right) * Quaternion.AngleAxis(35f * Ease(t, 0.2f, 0.35f), Vector3.up));
            }
            return new ChainMotion(places, turns);
        }

        private static float Ease(float t, float from, float to)
        {
            float share = Mathf.Clamp01((t - from) / (to - from));
            return share * share * (3f - 2f * share);
        }

        /// <summary>What is looked at in one part of the motion.</summary>
        private struct Swing
        {
            /// <summary>In radians; the steps until it stays below a tenth of that; the share of it that it swings back past rest.</summary>
            public double Peak, Settle, Over;
        }

        private readonly ChainTrack _source;
        private readonly double _movement, _speed;
        private readonly Swing _turn, _step;
        // Where it points in the space of the root, which the motion turns: for every step, the end and then the segments.
        private readonly Double3[] _ends = new Double3[kSteps];

        public ExactFitFeel(ChainTrack source)
        {
            _source = source;
            var turns = Motion.Turns;
            int count = source.Segments;
            double moved = 0.0;
            for (int step = 0; step < kSteps; step++)
            {
                var back = turns[step].Inverse;
                for (int i = 0; i < count; i++)
                {
                    var away = back * source.Directions[step * count + i] - turns[0].Inverse * source.Directions[i];
                    moved += Double3.Dot(away, away);
                }
            }
            _movement = Math.Max(moved / (kSteps * count), kLeastMovement);
            Ends(source, _ends);
            _turn = SwingOf(_ends, 0, kTurnEnd, kTurnFrom);
            _step = SwingOf(_ends, kTurnEnd, kStepEnd, kStepFrom);
            _speed = SpeedOf(_ends);
        }

        /// <summary>The motion has to be <see cref="Motion"/>, the chain that of the source.</summary>
        /// <param name="ends">Space for the directions of the end; only so that it does not allocate.</param>
        public double ErrorOf(ChainTrack track, Double3[] ends)
        {
            // Turning both the same way changes nothing of the difference.
            double apart = 0.0;
            for (int at = 0; at < track.Directions.Length; at++)
            {
                var off = track.Directions[at] - _source.Directions[at];
                apart += Double3.Dot(off, off);
            }
            double error = apart / track.Directions.Length / _movement;

            Ends(track, ends);
            var turn = SwingOf(ends, 0, kTurnEnd, kTurnFrom);
            var step = SwingOf(ends, kTurnEnd, kStepEnd, kStepFrom);
            error += Compare(turn, _turn, _step) + Compare(step, _step, _turn);
            if (_turn.Peak >= kSmall || _step.Peak >= kSmall) error += kSpeedWeight * SquaredLog(SpeedOf(ends), _speed, 1e-6);
            return error;
        }

        public static Double3[] NewEnds() => new Double3[kSteps];

        /// <summary>
        /// The least share of the source's swing that the chain swings after the quick turn and after the quick step, of those where
        /// the source swings at all. Infinity where it hardly swings after either.
        /// </summary>
        public double LeastSwing(ChainTrack track, Double3[] ends)
        {
            Ends(track, ends);
            double least = double.PositiveInfinity;
            if (_turn.Peak >= kSmall) least = Math.Min(least, SwingOf(ends, 0, kTurnEnd, kTurnFrom).Peak / _turn.Peak);
            if (_step.Peak >= kSmall) least = Math.Min(least, SwingOf(ends, kTurnEnd, kStepEnd, kStepFrom).Peak / _step.Peak);
            return least;
        }

        /// <param name="other">Of the source in the other part. Where the source hardly swings here but does there, the chain has to stay as still.</param>
        private static double Compare(Swing swing, Swing source, Swing other)
        {
            if (source.Peak < kSmall)
            {
                if (other.Peak < kSmall) return 0.0;
                double least = 0.1 * other.Peak;
                return kPeakWeight * SquaredLog(swing.Peak + least, source.Peak + least, 1e-4);
            }
            return kPeakWeight * SquaredLog(swing.Peak, source.Peak, 1e-4)
                   + kSettleWeight * SquaredLog(swing.Settle, source.Settle, 1.0)
                   + kOverWeight * Square(Math.Max(swing.Over - source.Over - kFreeOver, 0.0));
        }

        /// <summary>The direction from the root to the end, as the root sees it.</summary>
        private static void Ends(ChainTrack track, Double3[] ends)
        {
            var turns = Motion.Turns;
            for (int step = 0; step < kSteps; step++) ends[step] = turns[step].Inverse * track.Tips[step];
        }

        /// <summary>The swing of the end in the steps from <paramref name="from"/> to <paramref name="to"/>, around where it is at the last of them.</summary>
        private static Swing SwingOf(Double3[] ends, int from, int to, int begins)
        {
            var rest = ends[to - 1];
            double peak = 0.0;
            int top = from + begins;
            for (int step = from + begins; step < to; step++)
            {
                var off = ends[step] - rest;
                double size = Math.Sqrt(Double3.Dot(off, off));
                if (size > peak) (peak, top) = (size, step);
            }
            if (peak < 1e-9) return default;

            // The last step above a tenth of the peak, and the share of the next one before it is below.
            double below = 0.1 * Math.Max(peak, 1e-3), settle = 0.0;
            for (int step = to - 1; step >= from + begins; step--)
            {
                var off = ends[step] - rest;
                double size = Math.Sqrt(Double3.Dot(off, off));
                if (size <= below) continue;
                settle = step - from - begins + 1;
                if (step + 1 < to)
                {
                    var next = ends[step + 1] - rest;
                    double after = Math.Sqrt(Double3.Dot(next, next));
                    settle += Math.Min(Math.Max((size - below) / Math.Max(size - after, 1e-12), 0.0), 1.0);
                }
                break;
            }

            var way = (ends[top] - rest) * (1.0 / peak);
            double least = 0.0;
            for (int step = top; step < to; step++) least = Math.Min(least, Double3.Dot(ends[step] - rest, way) / peak);
            return new Swing { Peak = peak, Settle = settle, Over = -least };
        }

        /// <summary>The root of the mean square of how far the end moves in a step, during the turn and the step.</summary>
        private static double SpeedOf(Double3[] ends)
        {
            double sum = 0.0;
            for (int step = 1; step < kStepEnd; step++)
            {
                var moved = ends[step] - ends[step - 1];
                sum += Double3.Dot(moved, moved);
            }
            return Math.Sqrt(sum / (kStepEnd - 1));
        }

        private static double SquaredLog(double value, double wanted, double least) => Square(Math.Log(Math.Max(value, least) / Math.Max(wanted, least)));
        private static double Square(double value) => value * value;
    }
}
