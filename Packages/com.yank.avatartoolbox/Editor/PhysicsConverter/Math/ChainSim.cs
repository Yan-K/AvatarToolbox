using System;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Moves one path of a chain the way the components do, 60 steps per second, without them and without Play Mode. It knows no
    /// colliders, limits and stretching. Checked against the real PhysBone, Dynamic Bone, VRM 1.0 and ImitatedPhysics.
    /// </summary>
    public sealed class ChainSim
    {
        private const int kMostSettling = 400;
        // In meters per step.
        private const double kStill = 1e-11;
        // The cosine of the angle below which a bone jumps to where it is pulled, about 0.08°.
        private const double kSnap = 1.0 - 1e-6;
        // What ImitatedPhysics always takes from the movement of the root.
        private const double kImitatedFollow = 0.02;

        // What the chain is like.
        private int _count;
        private bool _accumulates, _pullsToPoint, _keepsRawMotion, _imitated;
        private FalloffBasis _basis;
        private Double3 _down;
        private readonly Double3[] _rest;
        private readonly double[] _length, _kept, _pulled, _held, _gravity, _falloff, _carried;

        // Where the joints are, the fixed one first; the arrays change places after every step.
        private Double3[] _now, _before, _next;
        // For every segment: where it points, its movement before the length was restored, and what was down in the first pose as the parent joint sees it.
        private readonly Double3[] _direction, _raw, _ownDown;
        private Double3 _root, _firstDown;
        private DoubleTurn _rootTurn;

        /// <param name="segments">The most it will have to take.</param>
        public ChainSim(int segments)
        {
            _rest = new Double3[segments];
            _direction = new Double3[segments];
            _raw = new Double3[segments];
            _ownDown = new Double3[segments];
            _length = new double[segments];
            _kept = new double[segments];
            _pulled = new double[segments];
            _held = new double[segments];
            _gravity = new double[segments];
            _falloff = new double[segments];
            _carried = new double[segments];
            _now = new Double3[segments + 1];
            _before = new Double3[segments + 1];
            _next = new Double3[segments + 1];
        }

        /// <summary>Takes over the numbers of a chain. Does not allocate.</summary>
        /// <param name="imitated">It is one of ImitatedPhysics, which goes along with a little of every movement of the root.</param>
        /// <param name="carried">For Dynamic Bone: m_Inert of every segment, the share of the root's movement that moves the bone with all its speed. Null = none.</param>
        public void Load(ForceRun run, bool imitated = false, float[] carried = null)
        {
            _count = run.Length.Length;
            _accumulates = run.Accumulates;
            _pullsToPoint = (run.Step & SourceStep.FixedLength) != 0;
            _keepsRawMotion = (run.Step & SourceStep.RawMotion) != 0;
            _imitated = imitated;
            _basis = run.Basis;
            _down = run.Down;
            for (int i = 0; i < _count; i++)
            {
                _rest[i] = run.Rest[i];
                _length[i] = run.Length[i];
                float pull = run.Pull[i], falloff = run.Falloff[i], ret = _pullsToPoint ? ChainFit.ToFixedLength(run.Return[i], pull, falloff) : run.Return[i];
                double left = 1.0 - ret;
                _pulled[i] = ret;
                _kept[i] = left * run.Keep[i];
                _held[i] = run.Hold != null ? left * run.Hold[i] : 0.0;
                _carried[i] = carried != null ? carried[i] : 0.0;
                if (_pullsToPoint)
                {
                    // The same as fields: the share of the way from the rest direction to down, and what falloff takes off that.
                    double size = Math.Abs((double)pull);
                    _gravity[i] = pull / (1.0 + size);
                    _falloff[i] = falloff / (1.0 + size * (1.0 - falloff));
                }
                else
                {
                    double step = run.Acceleration != null ? run.Acceleration[i] / 3600.0 : pull * Math.Max(ret / Math.Max(left, 1e-6), 1e-9) * run.Length[i];
                    _gravity[i] = left * step;
                    _falloff[i] = falloff;
                }
            }
        }

        /// <summary>The loaded chain through a whole motion.</summary>
        public ChainTrack Record(ChainMotion motion)
        {
            var track = new ChainTrack(motion.Steps, _count);
            Settle(motion);
            for (int step = 0; step < track.Steps; step++)
            {
                Step(motion.Places[step], motion.Turns[step]);
                Array.Copy(_direction, 0, track.Directions, step * _count, _count);
                track.Tips[step] = (_now[_count] - _now[0]).Direction;
            }
            return track;
        }

        /// <summary>How far in degrees the loaded chain is from another one over a whole motion, the end and the average of the segments together. Does not allocate.</summary>
        public double Compare(ChainMotion motion, ChainTrack other)
        {
            Settle(motion);
            double ends = 0.0, segments = 0.0;
            for (int step = 0, at = 0; step < other.Steps; step++)
            {
                Step(motion.Places[step], motion.Turns[step]);
                ends += SquaredAngle((_now[_count] - _now[0]).Direction, other.Tips[step]);
                for (int i = 0; i < _count; i++) segments += SquaredAngle(_direction[i], other.Directions[at++]);
            }
            return Math.Sqrt((ends + 0.5 * segments / _count) / other.Steps) * (180.0 / Math.PI);
        }

        private static double SquaredAngle(Double3 a, Double3 b)
        {
            double angle = Math.Acos(Math.Min(Math.Max(Double3.Dot(a, b), -1.0), 1.0));
            return angle * angle;
        }

        /// <summary>Lets it hang in the first pose of the motion until nothing moves. Put where it comes to rest at once, as swinging there would take longer than the motion itself.</summary>
        private void Settle(ChainMotion motion)
        {
            _root = _now[0] = motion.Places[0];
            _rootTurn = motion.Turns[0];
            _firstDown = _rootTurn.Inverse * _down;
            var bent = _rootTurn;
            for (int i = 0; i < _count; i++)
            {
                Double3 rest = (_accumulates ? bent : _rootTurn) * _rest[i], direction = rest, pull = default;
                for (int round = 0; round < kMostSettling; round++)
                {
                    _ownDown[i] = bent.Inverse * (DoubleTurn.Between(rest, direction) * (bent * _firstDown));
                    double gravity = Gravity(i, rest, direction, bent, 1.0);
                    pull = (Target(rest, gravity) * _length[i]) * _pulled[i];
                    if (!_pullsToPoint) pull += _down * gravity;
                    // Nothing that pulls, so it stays.
                    var next = pull.Size > 0.0 ? pull.Direction : rest;
                    // Falloff depends on the direction. Going all the way would jump back and forth.
                    if (_falloff[i] != 0.0) next = (direction + next).Direction;
                    double change = (next - direction).Size;
                    direction = next;
                    if (change < 1e-13) break;
                }
                // What the length takes away again in every step.
                _raw[i] = (pull - direction * (_length[i] * _pulled[i])) * (1.0 / Math.Max(1.0 - _kept[i], 1e-6));
                _direction[i] = direction;
                _now[i + 1] = _now[i] + direction * _length[i];
                if (_accumulates) bent = DoubleTurn.Between(rest, direction) * bent;
            }
            Array.Copy(_now, _before, _count + 1);
            // At the end of a swing a bone stands still for a step as well, but not for two.
            for (int step = 0, still = 0; step < kMostSettling && still < 2; step++) still = Step(_root, _rootTurn) < kStill ? still + 1 : 0;
        }

        /// <summary>Returns how far the joints moved at the most, along any of the axes.</summary>
        private double Step(Double3 root, DoubleTurn turn)
        {
            Carry(root, turn);
            _root = root;
            _rootTurn = turn;
            _next[0] = root;
            double rootFacing = _basis == FalloffBasis.RootRotation ? Facing(turn * _firstDown, _down) : 0.0, most = 0.0;
            var bent = turn;
            for (int i = 0; i < _count; i++)
            {
                Double3 from = _next[i], now = _now[i + 1], rest = (_accumulates ? bent : turn) * _rest[i];

                // Only ImitatedPhysics looks at where the segment points.
                var along = _imitated ? (now - _now[i]).Direction : default;
                double gravity = Gravity(i, rest, along, bent, rootFacing);

                var motion = _keepsRawMotion ? _raw[i] : now - _before[i + 1];
                if (_imitated) motion -= along * Double3.Dot(motion, along);
                motion = motion * _kept[i] + (from + Target(rest, gravity) * _length[i] - now) * _pulled[i];
                if (_held[i] != 0.0) motion += (from - _now[i]) * _held[i];
                if (!_pullsToPoint) motion += _down * gravity;
                _raw[i] = motion;

                var direction = (now + motion - from).Direction;
                if (_accumulates)
                {
                    if (!_imitated && Double3.Dot(direction, rest) > kSnap) direction = rest;
                    var before = bent;
                    bent = DoubleTurn.Between(rest, direction) * bent;
                    if (_basis == FalloffBasis.BoneTotal) _ownDown[i] = before.Inverse * (bent * _firstDown);
                }
                _direction[i] = direction;
                _next[i + 1] = from + direction * _length[i];
                most = Math.Max(most, (_next[i + 1] - now).Size);
            }
            (_before, _now, _next) = (_now, _next, _before);
            return most;
        }

        /// <summary>What falloff leaves of the gravity of a segment.</summary>
        /// <param name="along">Where it points.</param>
        /// <param name="bent">The rotation of the parent joint.</param>
        private double Gravity(int i, Double3 rest, Double3 along, DoubleTurn bent, double rootFacing)
        {
            double gravity = _gravity[i];
            if (gravity == 0.0 || _falloff[i] == 0.0) return gravity;
            double facing = rootFacing;
            if (_basis == FalloffBasis.Bone) facing = Facing(rest, along);
            // PhysBone goes by how the segment itself was bent in the last step, ImitatedPhysics 1.0 only by those before it.
            else if (_basis == FalloffBasis.BoneTotal) facing = Facing(bent * (_imitated ? _firstDown : _ownDown[i]), _down);
            return gravity * (1.0 - _falloff[i] * facing);
        }

        /// <summary>The direction that a segment is pulled to.</summary>
        private Double3 Target(Double3 rest, double gravity) => _pullsToPoint && gravity != 0.0 ? (rest * (1.0 - Math.Abs(gravity)) + _down * gravity).Direction : rest;

        /// <summary>Moves the joints together with their last places, so that it adds no speed.</summary>
        private void Carry(Double3 root, DoubleTurn turn)
        {
            if (_imitated)
            {
                var turned = turn * _rootTurn.Inverse;
                // The loop changes it.
                var last = _now[0];
                for (int i = 0; i <= _count; i++) Shift(i, (root + turned * (_now[i] - last) - _now[i]) * kImitatedFollow);
                return;
            }
            var moved = root - _root;
            for (int i = 0; i < _count; i++)
                if (_carried[i] != 0.0) Shift(i + 1, moved * _carried[i]);
        }

        private void Shift(int joint, Double3 by)
        {
            _now[joint] += by;
            _before[joint] += by;
        }

        private static double Facing(Double3 a, Double3 b) => Math.Min(Math.Max(Double3.Dot(a, b), 0.0), 1.0);
    }
}
