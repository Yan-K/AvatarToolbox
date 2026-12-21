using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>How what a chain is fixed to moves, one place for every step of 1/60 s. Without a turn it is in the pose of the editor.</summary>
    public sealed class ChainMotion
    {
        internal readonly Double3[] Places;
        internal readonly DoubleTurn[] Turns;

        public int Steps => Places.Length;

        private ChainMotion(int steps)
        {
            Places = new Double3[steps];
            Turns = new DoubleTurn[steps];
        }

        public ChainMotion(IReadOnlyList<Vector3> places, IReadOnlyList<Quaternion> turns) : this(places.Count)
        {
            for (int i = 0; i < Steps; i++)
            {
                Places[i] = places[i];
                Turns[i] = turns[i];
            }
        }

        private static ChainMotion s_training;

        /// <summary>Five seconds with a bit of all that shows how a chain swings: hanging still, a quick turn, a step to the side, and leaning forward.</summary>
        public static ChainMotion Training => s_training ??= MakeTraining();

        private static ChainMotion MakeTraining()
        {
            var motion = new ChainMotion(300);
            for (int i = 0; i < motion.Steps; i++)
            {
                double t = i / 60.0, step = Ease(t, 1.9, 2.05);
                motion.Places[i] = new Double3(0.15 * step, 0.0, 0.1 * step);
                motion.Turns[i] = DoubleTurn.Around(Vector3.right, -60.0 * Ease(t, 3.0, 3.25)) * DoubleTurn.Around(Vector3.up, 35.0 * Ease(t, 0.7, 0.85));
            }
            return motion;
        }

        private static double Ease(double t, double from, double to)
        {
            double share = Math.Min(Math.Max((t - from) / (to - from), 0.0), 1.0);
            return share * share * (3.0 - 2.0 * share);
        }
    }

    /// <summary>Where a chain pointed in every step of a motion.</summary>
    public sealed class ChainTrack
    {
        internal readonly Double3[] Directions, Tips;
        public readonly int Segments;

        public int Steps => Tips.Length;

        internal ChainTrack(int steps, int segments)
        {
            Directions = new Double3[steps * segments];
            Tips = new Double3[steps];
            Segments = segments;
        }

        /// <summary>Of length 1, in the world.</summary>
        public Vector3 Direction(int step, int segment) => (Vector3)Directions[step * Segments + segment];
        /// <summary>The direction from the fixed joint to the end.</summary>
        public Vector3 Tip(int step) => (Vector3)Tips[step];
    }
}
