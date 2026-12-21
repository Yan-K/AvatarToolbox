using System;
using System.Collections.Generic;
using Complex = System.Numerics.Complex;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// A straight line of bones in MagicaCloth2 swinging a little to the side. For small swings every part of its step is linear:
    /// the inertia, the speed it keeps, gravity, and the three passes that turn each segment back around a point on it, which also
    /// move the parent's end. So one step is a matrix, and how every segment answers a turn or a step of the root follows for each
    /// frequency without simulating, all segments together. Only the angle limit, which does nothing while the swing is small, is
    /// left out.
    /// </summary>
    internal sealed class MagicaFitChain
    {
        public const double StepRate = MagicaMath.StepRate;
        private const double kStep = 1.0 / StepRate;
        private static readonly double[] s_pivots = { 0.1, 0.3, 0.5 };

        private readonly int _count, _size;
        private readonly double[] _length, _reach;
        // Per segment: the share of the angle taken back in a pass, the speed lost in a step, and the pull of gravity in a step.
        private readonly double[] _share, _lost, _gravity;
        private double _attenuation, _inertia, _movement;

        // The step as matrices: the state is the side places of the joints, then their speeds. Inputs: the root's place and turn
        // in this step and in the one before. Shown: the joints as the component shows them, the root first.
        private readonly double[,] _a, _shown;
        private readonly double[][] _now, _before, _shownNow, _shownBefore;

        // Work space.
        private readonly double[] _y, _v, _p, _next, _base, _out, _stateOut;
        private readonly Complex[,] _m;
        private readonly Complex[] _rhs;
        // Only while the sag is worked out: what a steady force moves every joint to the side in a step.
        private IReadOnlyList<double> _push;
        private readonly double[,] _still;
        private readonly double[] _zero;

        public int Count => _count;

        public MagicaFitChain(IReadOnlyList<double> lengths)
        {
            _count = lengths.Count;
            _size = 2 * _count;
            _length = new double[_count];
            _reach = new double[_count + 1];
            for (int i = 0; i < _count; i++)
            {
                _length[i] = Math.Max(lengths[i], 1e-6);
                _reach[i + 1] = _reach[i] + _length[i];
            }
            _share = new double[_count];
            _lost = new double[_count];
            _gravity = new double[_count];
            _a = new double[_size, _size];
            _shown = new double[_count + 1, _size];
            _now = new[] { new double[_size], new double[_size] };
            _before = new[] { new double[_size], new double[_size] };
            _shownNow = new[] { new double[_count + 1], new double[_count + 1] };
            _shownBefore = new[] { new double[_count + 1], new double[_count + 1] };
            _y = new double[_count + 1];
            _v = new double[_count + 1];
            _p = new double[_count + 1];
            _next = new double[_count + 1];
            _base = new double[_count + 1];
            _out = new double[_count + 1];
            _stateOut = new double[_size];
            _m = new Complex[_size, _size + 2];
            _rhs = new Complex[_size];
            _still = new double[_size, _size + 1];
            _zero = new double[_size];
        }

        public double Length => _reach[_count];

        /// <param name="stiffness">The fields of every segment, 0–1, as are <paramref name="damping"/> and <paramref name="attenuation"/>.</param>
        /// <param name="inertia">The share of the root's movement and turning that is given to the whole chain, 1 − localInertia × worldInertia.</param>
        /// <param name="gravity">How much gravity pulls every segment back in a step: the movement it adds, times the cosine of the angle between down and the segment as it hangs, divided by the length.</param>
        /// <param name="movement">The share of the root's movement alone that is given to the whole chain; NaN = <paramref name="inertia"/>.</param>
        public void Load(IReadOnlyList<double> stiffness, IReadOnlyList<double> damping, double attenuation, double inertia, IReadOnlyList<double> gravity, double movement = double.NaN)
        {
            for (int i = 0; i < _count; i++)
            {
                _share[i] = Math.Min(Math.Max(0.2 * stiffness[i], 0.0), 1.0);
                _lost[i] = Math.Min(Math.Max(0.2 * damping[i], 0.0), 1.0);
                _gravity[i] = gravity != null ? Math.Min(Math.Max(gravity[i], 0.0), 1.0) : 0.0;
            }
            _attenuation = Math.Min(Math.Max(attenuation, 0.0), 1.0);
            _inertia = Math.Min(Math.Max(inertia, 0.0), 1.0);
            _movement = double.IsNaN(movement) ? _inertia : Math.Min(Math.Max(movement, 0.0), 1.0);

            var state = new double[_size];
            for (int j = 0; j < _size; j++)
            {
                Array.Clear(state, 0, _size);
                state[j] = 1.0;
                Step(state, 0.0, 0.0, 0.0, 0.0, _stateOut, _out);
                for (int r = 0; r < _size; r++) _a[r, j] = _stateOut[r];
                for (int r = 0; r <= _count; r++) _shown[r, j] = _out[r];
            }
            Array.Clear(state, 0, _size);
            for (int input = 0; input < 2; input++)
            {
                double place = input == 0 ? 1.0 : 0.0, turn = 1.0 - place;
                Step(state, place, turn, 0.0, 0.0, _now[input], _shownNow[input]);
                Step(state, 0.0, 0.0, place, turn, _before[input], _shownBefore[input]);
            }
        }

        /// <summary>One step at 90 Hz from <paramref name="state"/>, with the root at <paramref name="place"/> and <paramref name="turn"/> now and at the other two before.</summary>
        private void Step(double[] state, double place, double turn, double placeBefore, double turnBefore, double[] next, double[] shown)
        {
            int n = _count;
            double moved = place - placeBefore, turned = turn - turnBefore;
            _p[0] = placeBefore;
            for (int j = 1; j <= n; j++)
            {
                _p[j] = state[j - 1] + _movement * moved + _inertia * turned * _reach[j];
                // A force adds speed, so it is not in the base.
                _next[j] = _p[j] + state[n + j - 1] * (1.0 - _lost[j - 1]) * kStep + (_push != null ? _push[j - 1] : 0.0);
                _base[j] = _p[j];
            }
            _next[0] = place;
            _base[0] = place;
            // Gravity adds speed, so it is not taken back from it.
            for (int j = 1; j <= n; j++) _next[j] -= _gravity[j - 1] * (_next[j] - _next[j - 1] - _length[j - 1] * turn);
            foreach (double pivot in s_pivots)
                for (int j = 1; j <= n; j++)
                {
                    double length = _length[j - 1], along = _next[j] - _next[j - 1], angle = along / length;
                    double turnedTo = angle + _share[j - 1] * (turn - angle), center = _next[j - 1] + along * pivot;
                    double child = center + length * turnedTo * (1.0 - pivot);
                    _base[j] += (child - _next[j]) * _attenuation;
                    _next[j] = child;
                    if (j == 1) continue;
                    double parent = center - length * turnedTo * pivot;
                    _base[j - 1] += (parent - _next[j - 1]) * _attenuation;
                    _next[j - 1] = parent;
                }
            for (int j = 1; j <= n; j++)
            {
                next[j - 1] = _next[j];
                next[n + j - 1] = (_next[j] - _base[j]) / kStep;
                // It shows where the joints will be a step later.
                shown[j] = 2.0 * _next[j] - _p[j];
            }
            shown[0] = place;
        }

        /// <summary>
        /// The direction of every segment, in radians away from rest, for a turn of the root of one radian (<paramref name="turn"/>)
        /// and a step of one meter to the side (<paramref name="step"/>), at each of <paramref name="hz"/>. What the component shows
        /// is a step behind.
        /// </summary>
        public void Answer(IReadOnlyList<double> hz, Complex[][] turn, Complex[][] step)
        {
            int n = _count, size = _size;
            for (int k = 0; k < hz.Count; k++)
            {
                var z = Complex.FromPolarCoordinates(1.0, -2.0 * Math.PI * hz[k] / StepRate);
                for (int r = 0; r < size; r++)
                {
                    for (int c = 0; c < size; c++) _m[r, c] = (r == c ? Complex.One : Complex.Zero) - z * _a[r, c];
                    _m[r, size] = _now[0][r] + z * _before[0][r];
                    _m[r, size + 1] = _now[1][r] + z * _before[1][r];
                }
                Solve(_m, size, 2);
                for (int input = 0; input < 2; input++)
                {
                    var answer = input == 0 ? step : turn;
                    Complex last = Shown(z, input, 0);
                    for (int j = 1; j <= n; j++)
                    {
                        var shown = Shown(z, input, j);
                        answer[j - 1][k] = (shown - last) / _length[j - 1] * z;
                        last = shown;
                    }
                }
            }
        }

        private Complex Shown(Complex z, int input, int joint)
        {
            Complex sum = Complex.Zero;
            for (int c = 0; c < _size; c++) sum += _shown[joint, c] * _m[c, _size + input];
            return z * sum + _shownNow[input][joint] + z * _shownBefore[input][joint];
        }

        /// <summary>
        /// How far the end turns away from rest, in radians, under a steady force that moves every joint to the side by
        /// <paramref name="push"/> in a step, with only these fields to hold it: how far gravity bends the chain for how strong it is.
        /// Infinite where nothing holds it. Leaves the chain loaded without gravity.
        /// </summary>
        public double Sag(IReadOnlyList<double> stiffness, IReadOnlyList<double> damping, double attenuation, IReadOnlyList<double> push)
        {
            Load(stiffness, damping, attenuation, 0.0, null);
            _push = push;
            Step(_zero, 0.0, 0.0, 0.0, 0.0, _stateOut, _out);
            _push = null;
            // It hangs where a step takes back all that the force adds: (1 − A)·x = what one step from rest adds.
            int size = _size;
            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++) _still[r, c] = (r == c ? 1.0 : 0.0) - _a[r, c];
                _still[r, size] = _stateOut[r];
            }
            for (int c = 0; c < size; c++)
            {
                int pivot = c;
                for (int r = c + 1; r < size; r++)
                    if (Math.Abs(_still[r, c]) > Math.Abs(_still[pivot, c])) pivot = r;
                if (Math.Abs(_still[pivot, c]) < 1e-15) return double.PositiveInfinity;
                if (pivot != c)
                    for (int k = c; k <= size; k++) (_still[c, k], _still[pivot, k]) = (_still[pivot, k], _still[c, k]);
                for (int r = c + 1; r < size; r++)
                {
                    double factor = _still[r, c] / _still[c, c];
                    if (factor == 0.0) continue;
                    for (int k = c; k <= size; k++) _still[r, k] -= factor * _still[c, k];
                }
            }
            for (int r = size - 1; r >= 0; r--)
            {
                double sum = _still[r, size];
                for (int k = r + 1; k < size; k++) sum -= _still[r, k] * _still[k, size];
                _still[r, size] = sum / _still[r, r];
            }
            double tip = Math.Abs(_still[_count - 1, size]) / _reach[_count];
            return double.IsNaN(tip) ? double.PositiveInfinity : tip;
        }

        /// <summary>Gaussian elimination with partial pivoting; the solutions replace the last columns.</summary>
        private static void Solve(Complex[,] m, int size, int columns)
        {
            int width = size + columns;
            for (int c = 0; c < size; c++)
            {
                int pivot = c;
                double best = m[c, c].Magnitude;
                for (int r = c + 1; r < size; r++)
                {
                    double size2 = m[r, c].Magnitude;
                    if (size2 > best) (best, pivot) = (size2, r);
                }
                if (pivot != c)
                    for (int k = c; k < width; k++) (m[c, k], m[pivot, k]) = (m[pivot, k], m[c, k]);
                var inverse = best > 1e-300 ? Complex.One / m[c, c] : Complex.Zero;
                for (int r = c + 1; r < size; r++)
                {
                    var factor = m[r, c] * inverse;
                    if (factor == Complex.Zero) continue;
                    for (int k = c; k < width; k++) m[r, k] -= factor * m[c, k];
                }
            }
            for (int s = size; s < width; s++)
                for (int r = size - 1; r >= 0; r--)
                {
                    var sum = m[r, s];
                    for (int k = r + 1; k < size; k++) sum -= m[r, k] * m[k, s];
                    m[r, s] = m[r, r].Magnitude > 1e-300 ? sum / m[r, r] : Complex.Zero;
                }
        }

        /// <summary>
        /// As <see cref="Run"/>, but every segment is kept within <paramref name="limit"/> radians of its parent, as the angle limit
        /// does in each pass. Most of what the limit moves back stays in the speed, so a segment that is held at its limit keeps
        /// pressing on and swings back late and hard. Not linear, so it is stepped.
        /// </summary>
        public void RunLimited(IReadOnlyList<double> place, IReadOnlyList<double> turn, IReadOnlyList<double> limit, double[] tip)
        {
            int n = _count;
            Array.Clear(_y, 0, n + 1);
            Array.Clear(_v, 0, n + 1);
            double shownBefore = 0.0;
            for (int t = 0; t < tip.Length; t++)
            {
                double p = place[t], q = turn[t], moved = t > 0 ? p - place[t - 1] : 0.0, turned = t > 0 ? q - turn[t - 1] : 0.0;
                for (int j = 1; j <= n; j++)
                {
                    _p[j] = _y[j] + _movement * moved + _inertia * turned * _reach[j];
                    _next[j] = _p[j] + _v[j] * (1.0 - _lost[j - 1]) * kStep;
                    _base[j] = _p[j];
                }
                _next[0] = p;
                _base[0] = p;
                for (int j = 1; j <= n; j++) _next[j] -= _gravity[j - 1] * (_next[j] - _next[j - 1] - _length[j - 1] * q);
                foreach (double pivot in s_pivots)
                    for (int j = 1; j <= n; j++)
                    {
                        double length = _length[j - 1], along = _next[j] - _next[j - 1], angle = along / length;
                        double turnedTo = angle + _share[j - 1] * (q - angle), center = _next[j - 1] + along * pivot;
                        double child = center + length * turnedTo * (1.0 - pivot);
                        _base[j] += (child - _next[j]) * _attenuation;
                        _next[j] = child;
                        if (j > 1)
                        {
                            double parent = center - length * turnedTo * pivot;
                            _base[j - 1] += (parent - _next[j - 1]) * _attenuation;
                            _next[j - 1] = parent;
                        }
                        double most = limit[j - 1];
                        if (most >= Math.PI) continue;
                        double from = j > 1 ? (_next[j - 1] - _next[j - 2]) / _length[j - 2] : q, own = (_next[j] - _next[j - 1]) / length - from;
                        if (Math.Abs(own) <= most) continue;
                        double held = _next[j - 1] + length * (from + Math.Sign(own) * most);
                        _base[j] += (held - _next[j]) * kLimitKeepsSpeed;
                        _next[j] = held;
                    }
                for (int j = 1; j <= n; j++)
                {
                    _v[j] = (_next[j] - _base[j]) / kStep;
                    _out[j] = 2.0 * _next[j] - _p[j];
                    _y[j] = _next[j];
                }
                double end = (_out[n] - p) / _reach[n] - q;
                tip[t] = t > 0 ? shownBefore : end;
                shownBefore = end;
            }
        }

        /// <summary>The share of what the angle limit moves a particle that does not change its speed (measured, one case).</summary>
        private const double kLimitKeepsSpeed = 0.95;

        /// <summary>
        /// The angle in radians of the line from the root to the end away from the root's own direction, every step, while the root
        /// follows <paramref name="place"/> (meters to the side) and <paramref name="turn"/> (radians) given every step.
        /// </summary>
        public void Run(IReadOnlyList<double> place, IReadOnlyList<double> turn, double[] tip)
        {
            int n = _count, size = _size;
            var state = new double[size];
            var next = new double[size];
            double shownBefore = 0.0;
            for (int t = 0; t < tip.Length; t++)
            {
                double p = place[t], q = turn[t], pb = t > 0 ? place[t - 1] : p, qb = t > 0 ? turn[t - 1] : q, end = 0.0;
                for (int r = 0; r < size; r++)
                {
                    double sum = _now[0][r] * p + _now[1][r] * q + _before[0][r] * pb + _before[1][r] * qb;
                    for (int c = 0; c < size; c++) sum += _a[r, c] * state[c];
                    next[r] = sum;
                }
                double sumEnd = _shownNow[0][n] * p + _shownNow[1][n] * q + _shownBefore[0][n] * pb + _shownBefore[1][n] * qb;
                for (int c = 0; c < size; c++) sumEnd += _shown[n, c] * state[c];
                end = (sumEnd - p) / _reach[n] - q;
                Array.Copy(next, state, size);
                // A step behind, as in the answer.
                tip[t] = t > 0 ? shownBefore : end;
                shownBefore = end;
            }
        }
    }
}
