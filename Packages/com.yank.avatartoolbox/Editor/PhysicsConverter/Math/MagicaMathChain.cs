using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Simulates a straight line of bones in MagicaCloth2 until it hangs still. Only what matters for that is there: no inertia, no
    /// colliders and no limits. Goes on from where it was when it is asked again for the same rest directions, so looking for the
    /// right gravity costs little more than a single run.
    /// </summary>
    internal sealed class MagicaChain
    {
        private const double kStep = 1.0 / MagicaMath.StepRate;
        private const int kMostSteps = 3000;
        // In lengths of the segment, per step.
        private const double kStill = 1e-8;
        // What a joint weighs: more near the root, and most at the fixed point.
        private const double kRootWeight = 50.0, kExtraWeight = 5.0;
        // How much of what keeps the length does not become speed.
        private const double kLengthAttenuation = 0.3;

        private struct Point
        {
            public double X, Y, Z;
            public Point(double x, double y, double z) { X = x; Y = y; Z = z; }
            public Point(Vector3 v) { X = v.x; Y = v.y; Z = v.z; }
            public double Size => Math.Sqrt(X * X + Y * Y + Z * Z);
            public static Point operator +(Point a, Point b) => new Point(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            public static Point operator -(Point a, Point b) => new Point(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            public static Point operator *(Point a, double s) => new Point(a.X * s, a.Y * s, a.Z * s);
            public static double Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        }

        private readonly int _count;
        private readonly double[] _length, _share, _slow, _light;
        private readonly double _attenuation;
        // The joints with the fixed one first. The speed base is where a joint would have to come from to have its speed.
        private readonly Point[] _now, _next, _base, _speed, _rest;
        private bool _started;

        /// <param name="stiffness">As in the fields, one for each segment; so is <paramref name="damping"/>.</param>
        public MagicaChain(IReadOnlyList<float> lengths, IReadOnlyList<float> stiffness, IReadOnlyList<float> damping, float attenuation)
        {
            _count = lengths.Count;
            _attenuation = attenuation;
            _length = new double[_count];
            _share = new double[_count];
            _slow = new double[_count];
            _light = new double[_count + 1];
            _now = new Point[_count + 1];
            _next = new Point[_count + 1];
            _base = new Point[_count + 1];
            _speed = new Point[_count + 1];
            _rest = new Point[_count];

            double whole = 0.0, depth = 0.0;
            for (int i = 0; i < _count; i++) whole += _length[i] = Math.Max(lengths[i], 1e-6);
            _light[0] = 1.0 / kRootWeight;
            for (int i = 0; i < _count; i++)
            {
                depth += _length[i] / whole;
                _light[i + 1] = 1.0 / (1.0 + kExtraWeight * (1.0 - depth) * (1.0 - depth));
                _share[i] = Mathf.Clamp01(0.2f * stiffness[i]);
                _slow[i] = 1.0 - 0.2 * Mathf.Clamp01(damping[i]);
            }
        }

        /// <summary>The directions of the segments, of length 1.</summary>
        public Vector3[] Hang(IReadOnlyList<Vector3> rest, Vector3 down, float gravity)
        {
            StartAt(rest);
            var fall = new Point(down) * (gravity * kStep);
            for (int step = 0; step < kMostSteps; step++)
            {
                Step(fall);
                bool still = true;
                for (int i = 1; still && i <= _count; i++) still = ((_next[i] - _next[i - 1]) - (_now[i] - _now[i - 1])).Size < kStill * _length[i - 1];
                Array.Copy(_next, _now, _now.Length);
                if (still) break;
            }

            var directions = new Vector3[_count];
            for (int i = 0; i < _count; i++)
            {
                var along = _now[i + 1] - _now[i];
                double size = along.Size;
                directions[i] = size > 0.0 ? new Vector3((float)(along.X / size), (float)(along.Y / size), (float)(along.Z / size)) : rest[i];
            }
            return directions;
        }

        /// <summary>Whether <see cref="Hang"/> for <paramref name="rest"/> goes on from where one for <paramref name="before"/> left the chain, rather than from rest.</summary>
        public static bool GoesOn(IReadOnlyList<Vector3> before, IReadOnlyList<Vector3> rest)
        {
            for (int i = 0; i < rest.Count; i++)
                if (!IsSame(DirectionOf(rest[i]), DirectionOf(before[i]))) return false;
            return true;
        }

        private static Point DirectionOf(Vector3 rest)
        {
            var direction = new Point(rest);
            direction *= 1.0 / Math.Max(direction.Size, 1e-9);
            return direction;
        }

        private static bool IsSame(Point direction, Point before) => (direction - before).Size < 1e-7;

        private void StartAt(IReadOnlyList<Vector3> rest)
        {
            bool same = _started;
            for (int i = 0; i < _count; i++)
            {
                var direction = DirectionOf(rest[i]);
                same &= IsSame(direction, _rest[i]);
                _rest[i] = direction;
            }
            if (same) return;
            _started = true;
            for (int i = 0; i < _count; i++)
            {
                _now[i + 1] = _now[i] + _rest[i] * _length[i];
                _speed[i + 1] = default;
            }
        }

        private void Step(Point fall)
        {
            for (int i = 1; i <= _count; i++)
            {
                _next[i] = _now[i] + (_speed[i] * _slow[i - 1] + fall) * kStep;
                _base[i] = _now[i];
            }
            KeepLengths();
            for (int pass = 0; pass < 3; pass++) TurnBack(0.1 + 0.2 * pass);
            KeepLengths();
            for (int i = 1; i <= _count; i++) _speed[i] = (_next[i] - _base[i]) * (1.0 / kStep);
        }

        private void KeepLengths()
        {
            for (int i = 1; i <= _count; i++)
            {
                var move = Toward(i, i - 1, _length[i - 1]);
                if (i < _count) move = (move + Toward(i, i + 1, _length[i])) * 0.5;
                _next[i] += move;
                _base[i] += move * kLengthAttenuation;
            }
        }

        private Point Toward(int joint, int other, double length)
        {
            var between = _next[other] - _next[joint];
            double size = between.Size;
            return size > 1e-12 ? between * ((size - length) / size * _light[joint] / (_light[joint] + _light[other])) : default;
        }

        /// <summary>Turns every segment toward its rest direction, around a point this far along it.</summary>
        private void TurnBack(double pivot)
        {
            for (int i = 1; i <= _count; i++)
            {
                var along = _next[i] - _next[i - 1];
                var turned = Turn(along, _rest[i - 1], _share[i - 1]);
                var center = _next[i - 1] + along * pivot;
                Move(i, center + turned * (1.0 - pivot));
                if (i > 1) Move(i - 1, center - turned * pivot);
            }
        }

        private void Move(int joint, Point to)
        {
            _base[joint] += (to - _next[joint]) * _attenuation;
            _next[joint] = to;
        }

        private static Point Turn(Point along, Point toward, double share)
        {
            double size = along.Size;
            if (size < 1e-12) return along;
            along *= 1.0 / size;
            double cosine = Math.Min(Math.Max(Point.Dot(along, toward), -1.0), 1.0), angle = Math.Acos(cosine), sine = Math.Sin(angle);
            // The same direction needs no turn, and the opposite one has no way to go.
            if (sine < 1e-7) return along * size;
            return (along * Math.Sin((1.0 - share) * angle) + toward * Math.Sin(share * angle)) * (size / sine);
        }
    }
}
