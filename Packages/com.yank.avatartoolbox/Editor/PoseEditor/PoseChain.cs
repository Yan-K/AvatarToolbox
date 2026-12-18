using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// A strand of hair, of a skirt or a tail, held at its root and pulled at its tip: it bends like something elastic. Its bones
    /// keep their lengths and, as far as there is room, its curls; what it has to bend besides goes over all of its joints, the
    /// root stiffer than the tip. Which way it gives depends on how it is pulled.
    /// <para>
    /// A bone's direction is kept as how far it leans off the line from the root to the tip, and to which side. The least bent of
    /// all shapes with the tip at a given distance is a sum of the strand's own waves (<see cref="Waves"/>), all of them made
    /// stronger or weaker by one number, and that one is searched for (<see cref="Find"/>). So nothing creeps, and a small pull
    /// changes little.
    /// </para>
    /// One is kept for each strand and filled anew for each drag event; nothing is allocated then.
    /// </summary>
    internal sealed class PoseChain
    {
        /// <summary>
        /// How much a strand keeps off the body: pushed at its root it bulges out, also when the pull goes outward by less than this
        /// (a sine). Further out it swings out instead, its tip first.
        /// </summary>
        private const float kOutward = 0.85f;
        /// <summary>And how much it sags, the same way.</summary>
        private const float kSag = 0.2f;
        /// <summary>Where a strand has to give way to another side all at once, its middle goes at most so many times as fast as the hand.</summary>
        private const float kTurnover = 3f;
        /// <summary>Pushed together by this part of how far its ends were apart, a strand that hung bowed toward the body is bowed away from it.</summary>
        private const float kOver = 0.2f;
        /// <summary>With its tip this near to its root, as a part of its length, a strand is rolled up.</summary>
        private const float kRolled = 0.25f;
        private const double kTiny = 1e-9;

        private readonly List<Vector3> _points = new List<Vector3>();
        private readonly List<float> _lengths = new List<float>();

        // By bone. Lengths are parts of the whole one.
        private double[] _part = new double[0], _mass, _restX, _restY, _leanX, _leanY;
        /// <summary>By joint, the root first: how easily it bends.</summary>
        private double[] _give;
        // By wave.
        private double[] _waves, _matrix, _stiff, _pullX, _pullY, _ownX, _ownY, _nowX, _nowY;
        private int[] _order;
        private int _bones;
        /// <summary>What the waves were worked out for.</summary>
        private double[] _waveParts;
        private int _waveBones;
        private double _waveSoftness;

        // What it did since it was taken hold of. All of it can be told from the target alone but where that turns around in no time:
        // there the strand takes its time.
        private bool _held;
        private Vector3 _target, _way, _side;
        private Turning _swing, _first;
        private double _sideX, _sideY;

        public int Count => _points.Count;
        public Vector3 this[int i] => _points[i];

        public void Clear()
        {
            _points.Clear();
            _lengths.Clear();
        }

        public void Add(Vector3 point)
        {
            if (_points.Count > 0) _lengths.Add((point - _points[_points.Count - 1]).magnitude);
            _points.Add(point);
        }

        /// <summary>It is taken hold of anew.</summary>
        public void Release() => _held = false;

        /// <summary>How the first bone turned. The others turn the shortest way from how the one before takes them along.</summary>
        public Quaternion First => _first.Turn;

        /// <summary>All of the chain, stretched out.</summary>
        public float Length
        {
            get
            {
                float length = 0f;
                foreach (float each in _lengths) length += each;
                return length;
            }
        }

        /// <summary>
        /// Brings the last point to the target, or as near to it as the strand gets. The points have to be those it was taken hold
        /// of with. <paramref name="body"/>: the middle of what it hangs on, which it keeps away from. <paramref name="softness"/>:
        /// 0 … 1; from 0 on the root gets stiffer and the tip softer, and swung far around the strand hangs back a little.
        /// </summary>
        public void Reach(Vector3 target, Vector3 body, float softness)
        {
            int last = _points.Count - 1;
            float length = Length;
            if (!_held) _first = new Turning { Turn = Quaternion.identity };
            if (last < 1 || length < 1e-6f) return;
            Vector3 root = _points[0], tip = _points[last], line = tip - root, way = target - root;
            float was = line.magnitude, far = way.magnitude;
            // Right at the root there is no way to it: then it stays the one it was.
            if (far < 1e-6f * length) way = line;
            if (way.magnitude < 1e-6f * length) return;
            way = way.normalized;
            line = was < 1e-6f * length ? way : line / was;
            if (last == 1)
            {
                _first.Go(line, way, _held ? kTurnover * (target - _target).magnitude / (0.3f * length) : -1f);
                _points[1] = root + way * length;
                Hold(target, way);
                return;
            }
            Vector3 before = (_points[1] - root).normalized;
            float gone = _held ? (target - _target).magnitude / (0.3f * length) : 0f;
            _bones = last;
            Grow();
            float longest = 0f;
            for (int i = 0; i < last; i++)
            {
                _part[i] = _lengths[i] / length;
                longest = Mathf.Max(longest, _lengths[i]);
            }
            Waves(softness);

            // The strand as it was, swung around its root as a whole.
            Vector3 exact = way;
            // Two bones folded up can't be brought any further: they go with the hand as they are.
            if (_held && last > 2) way = Trail(way, far / length, kTurnover * gone);
            _swing.Go(line, way, _held ? kTurnover * gone : -1f);
            var swing = _swing.Turn;
            Vector3 right = Vector3.Cross(line, Mathf.Abs(line.y) < 0.9f ? Vector3.up : Vector3.right).normalized, up = Vector3.Cross(right, line);
            Lean(line, right, up, length);
            float swung = Vector3.Angle(line, way) * Mathf.Deg2Rad;
            double stretch = 1.0 - 0.5 * softness * Math.Pow(Math.Sin(swung * 0.5), 2.0) - Math.Pow(0.6 * softness, 2.0) * Math.Max(0.0, 1.0 - was / length) * Math.Pow(Math.Cos(swung * 0.5), 2.0);
            double near = Math.Max(0.0, 2.0 * longest / length - 1.0), reach = Math.Min(stretch, Math.Max(near, far / length));

            // What bends it: the root would rather stay where it was, and a push wants it out of the way.
            Vector3 toward = way - line * Vector3.Dot(way, line), aside = Aside(body, line, length);
            toward = toward.normalized * (swung * (float)(1.0 - Math.Pow(swung / Math.PI, 4.0)));
            double pushed = Math.Atan2((target - tip).magnitude, Math.Max(far, 0.05f * length));
            double pullX = -Vector3.Dot(toward, right), pullY = -Vector3.Dot(toward, up);
            TurnOver(Vector3.Dot(aside, right), Vector3.Dot(aside, up), pullX, pullY, pushed, 1.0 - far / was, out double bowX, out double bowY);
            for (int k = 0; k < last - 1; k++)
            {
                double root0 = _waves[k * last] / _give[0];
                _pullX[k] = _stiff[k] * (k == 0 ? bowX : _ownX[k]) + root0 * (pullX + (k == 0 ? pushed * Vector3.Dot(aside, right) : 0.0));
                _pullY[k] = _stiff[k] * (k == 0 ? bowY : _ownY[k]) + root0 * (pullY + (k == 0 ? pushed * Vector3.Dot(aside, up) : 0.0));
            }
            right = swing * right;
            up = swing * up;
            Give(target, tip, way, (swing * aside).normalized, right, up, reach, length);

            double at = Search(reach, was / length);
            Distance(at, out Vector3 to);
            var straight = Quaternion.FromToRotation(right * to.x + up * to.y + way * to.z, way);
            Vector3 point = root;
            for (int i = 0; i < last; i++)
            {
                Along(i, out double x, out double y, out double z);
                Vector3 bone = straight * (right * (float)x + up * (float)y + way * (float)z);
                _points[i + 1] = point += bone.normalized * _lengths[i];
            }
            Close(root + exact * (float)(reach * length), length);
            _first.Go(before, (_points[1] - root).normalized, _held ? kTurnover * gone : -1f);
            Hold(target, way);
        }

        private void Hold(Vector3 target, Vector3 way)
        {
            _held = true;
            _target = target;
            _way = way;
        }

        /// <summary>Where it goes when the pull doesn't tell: away from the body, and a bit down. The length is how much that counts.</summary>
        private Vector3 Aside(Vector3 body, Vector3 line, float length)
        {
            Vector3 off = (_points[0] + _points[_points.Count - 1]) * 0.5f - body, down = Vector3.down - line * Vector3.Dot(Vector3.down, line);
            off -= line * Vector3.Dot(off, line);
            // Right above the middle of the body there is no side to it.
            Vector3 aside = off.normalized * (kOutward * Mathf.Min(1f, off.magnitude / (0.1f * length))) + down * kSag;
            if (aside.magnitude < 0.02f) aside = Vector3.back - line * Vector3.Dot(Vector3.back, line);
            if (aside.magnitude < 0.02f) aside = Vector3.right;
            return aside;
        }

        /// <summary>
        /// Hair whose tips curl outward hangs bowed toward the neck. Pushed together it would go on that way, into the body: instead
        /// its bow goes around to the outside, by the side it is nearer to, the further the more it is <paramref name="shorter"/>.
        /// Not when it is pulled outward: then the tip leads and the middle stays behind.
        /// </summary>
        private void TurnOver(double outX, double outY, double pullX, double pullY, double pushed, double shorter, out double bowX, out double bowY)
        {
            bowX = _ownX[0];
            bowY = _ownY[0];
            double own = Math.Sqrt(_ownX[0] * _ownX[0] + _ownY[0] * _ownY[0]), size = Math.Sqrt(outX * outX + outY * outY);
            double allX = pullX + pushed * outX, allY = pullY + pushed * outY, all = Math.Sqrt(allX * allX + allY * allY);
            if (shorter <= 0.0 || own < kTiny || size < kTiny || all < kTiny) return;
            double apart = Math.Atan2(_ownX[0] * outY - _ownY[0] * outX, _ownX[0] * outX + _ownY[0] * outY);
            double inward = 2.0 * (Math.Abs(apart) - Math.PI / 2.0), by = Math.Min(1.0, shorter / kOver);
            if (inward <= 0.0) return;
            by *= Math.Max(0.0, (allX * outX + allY * outY) / (all * size)) * Math.Min(1.0, size / kOutward);
            double turn = Math.Sign(apart) * inward * by, cos = Math.Cos(turn), sin = Math.Sin(turn);
            bowX = _ownX[0] * cos - _ownY[0] * sin;
            bowY = _ownX[0] * sin + _ownY[0] * cos;
        }

        private void Grow()
        {
            if (_part.Length >= _bones) return;
            int n = Mathf.Max(_bones, 16);
            _part = new double[n];
            _mass = new double[n];
            _restX = new double[n];
            _restY = new double[n];
            _leanX = new double[n];
            _leanY = new double[n];
            _give = new double[n + 1];
            _waves = new double[n * n];
            _matrix = new double[n * n];
            _stiff = new double[n];
            _pullX = new double[n];
            _pullY = new double[n];
            _ownX = new double[n];
            _ownY = new double[n];
            _nowX = new double[n];
            _nowY = new double[n];
            _order = new int[n];
            _waveParts = new double[n];
            _waveBones = 0;
        }

        // ── The waves ──

        /// <summary>
        /// The shapes a strand of such bones takes by itself when it is pushed together, the one that takes the least force first:
        /// how far each bone leans off the line. They leave the tip on the line, and don't get into each other's way.
        /// </summary>
        private void Waves(double softness)
        {
            int n = _bones;
            bool same = _waveBones == n && _waveSoftness == softness;
            for (int i = 0; i < n && same; i++) same = Math.Abs(_waveParts[i] - _part[i]) < 1e-7;
            if (same) return;
            _waveBones = n;
            _waveSoftness = softness;
            double all = 0.0, along = 0.0, most = 0.0;
            for (int i = 0; i < n; i++)
            {
                _waveParts[i] = _part[i];
                // Two joints in one place still are two.
                _mass[i] = Math.Max(_part[i], 0.02 / n);
                all += _mass[i];
            }
            // An even strand bends by the same angle for the same length. The root: from a hinge to one clamped tight; not with a few
            // bones, where all that it doesn't turn would fold the next joint.
            double few = 0.0;
            for (int i = 0; i < n; i++) few += _part[i] * _part[i];
            _give[0] = Math.Pow(0.5, 1.0 - softness) * Math.Pow(Math.Max(0.5 * _mass[0], 4.5 * few * few), softness);
            for (int i = 1; i < n; i++)
            {
                along += _part[i - 1];
                _give[i] = 0.5 * (_mass[i - 1] + _mass[i]) * (1.0 + softness * along);
            }
            double Entry(int i, int j) => i == j ? (1.0 / _give[i] + (i + 1 < n ? 1.0 / _give[i + 1] : 0.0)) / _mass[i] : Math.Abs(i - j) == 1 ? -1.0 / (_give[Math.Max(i, j)] * Math.Sqrt(_mass[i] * _mass[j])) : 0.0;
            // All leaning the same way is no wave but another line: that one goes out of the reckoning, to the stiff end.
            double even = 0.0;
            for (int i = 0; i < n; i++)
            {
                double row = 0.0;
                for (int j = Math.Max(0, i - 1); j < Math.Min(n, i + 2); j++) row += Entry(i, j) * Math.Sqrt(_mass[j] / all);
                _nowX[i] = row;
                even += row * Math.Sqrt(_mass[i] / all);
                most = Math.Max(most, Entry(i, i));
            }
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    double a = Math.Sqrt(_mass[i] / all), b = Math.Sqrt(_mass[j] / all);
                    _matrix[i * n + j] = Entry(i, j) - a * _nowX[j] - _nowX[i] * b + (even + 4.0 * most) * a * b;
                }
            Split(n);
            for (int k = 0; k < n; k++) _order[k] = k;
            for (int k = 1; k < n; k++)
                for (int j = k; j > 0 && _matrix[_order[j] * (n + 1)] < _matrix[_order[j - 1] * (n + 1)]; j--) (_order[j], _order[j - 1]) = (_order[j - 1], _order[j]);
            // Split left them in the columns of _waves; by row from here on, the first bone never leaning back.
            for (int k = 0; k < n; k++) _stiff[k] = _matrix[_order[k] * (n + 1)];
            Array.Copy(_waves, _matrix, n * n);
            for (int k = 0; k < n; k++)
            {
                double sign = _matrix[_order[k]] < 0.0 ? -1.0 : 1.0;
                for (int i = 0; i < n; i++) _waves[k * n + i] = sign * _matrix[i * n + _order[k]] / Math.Sqrt(_mass[i]);
            }
        }

        /// <summary>The eigenvectors of <see cref="_matrix"/> (symmetric, n × n) into the columns of <see cref="_waves"/>, its eigenvalues on its diagonal: Jacobi's way.</summary>
        private void Split(int n)
        {
            for (int i = 0; i < n * n; i++) _waves[i] = i % (n + 1) == 0 ? 1.0 : 0.0;
            for (int sweep = 0; sweep < 40; sweep++)
            {
                double off = 0.0, on = 0.0;
                for (int i = 0; i < n; i++)
                    for (int j = 0; j < n; j++)
                        if (i == j) on += _matrix[i * n + j] * _matrix[i * n + j];
                        else off += _matrix[i * n + j] * _matrix[i * n + j];
                if (off < 1e-26 * on) return;
                for (int p = 0; p < n; p++)
                    for (int q = p + 1; q < n; q++)
                    {
                        double between = _matrix[p * n + q];
                        if (between == 0.0) continue;
                        double half = (_matrix[q * n + q] - _matrix[p * n + p]) / (2.0 * between), tan = (half < 0.0 ? -1.0 : 1.0) / (Math.Abs(half) + Math.Sqrt(half * half + 1.0));
                        double cos = 1.0 / Math.Sqrt(tan * tan + 1.0), sin = tan * cos;
                        for (int i = 0; i < n; i++) Turn(_matrix, i * n + p, i * n + q, cos, sin);
                        for (int i = 0; i < n; i++) Turn(_matrix, p * n + i, q * n + i, cos, sin);
                        for (int i = 0; i < n; i++) Turn(_waves, i * n + p, i * n + q, cos, sin);
                    }
            }
        }

        private static void Turn(double[] of, int a, int b, double cos, double sin)
        {
            double was = of[a];
            of[a] = cos * was - sin * of[b];
            of[b] = sin * was + cos * of[b];
        }

        // ── The shape ──

        /// <summary>How far the bones lean off the line as they are, and how much of each wave that is.</summary>
        private void Lean(Vector3 line, Vector3 right, Vector3 up, float length)
        {
            int n = _bones;
            for (int i = 0; i < n; i++)
            {
                Vector3 bone = _points[i + 1] - _points[i];
                if (_lengths[i] < 1e-6f * length)
                {
                    _restX[i] = i > 0 ? _restX[i - 1] : 0.0;
                    _restY[i] = i > 0 ? _restY[i - 1] : 0.0;
                    continue;
                }
                double x = Vector3.Dot(bone, right), y = Vector3.Dot(bone, up), off = Math.Sqrt(x * x + y * y), by = Math.Atan2(off, Vector3.Dot(bone, line));
                if (off < kTiny * _lengths[i])
                {
                    x = 1.0;
                    off = 1.0;
                }
                // Curled further than right back: on from the bone before, not the other way around.
                if (i > 0 && Math.Pow(x / off * by - _restX[i - 1], 2.0) + Math.Pow(y / off * by - _restY[i - 1], 2.0) > Math.Pow(x / off * (by - 2.0 * Math.PI) - _restX[i - 1], 2.0) + Math.Pow(y / off * (by - 2.0 * Math.PI) - _restY[i - 1], 2.0)) by -= 2.0 * Math.PI;
                _restX[i] = x / off * by;
                _restY[i] = y / off * by;
            }
            for (int k = 0; k < n - 1; k++)
            {
                _ownX[k] = _ownY[k] = 0.0;
                for (int i = 0; i < n; i++)
                {
                    double wave = _waves[k * n + i] * _mass[i];
                    _ownX[k] += wave * _restX[i];
                    _ownY[k] += wave * _restY[i];
                }
            }
        }

        /// <summary>
        /// How strong the waves are, all told; <paramref name="at"/>: how much stiffer than now the strand would have to be for the
        /// first one to grow without end, as a logarithm. Large: drawn straight; as large as the first wave's own: at rest.
        /// </summary>
        private double Strength(double at)
        {
            double left = Math.Exp(at), all = 0.0;
            for (int k = 0; k < _bones - 1; k++)
            {
                double by = 1.0 / (_stiff[k] - _stiff[0] + left);
                _nowX[k] = _pullX[k] * by;
                _nowY[k] = _pullY[k] * by;
                all += _nowX[k] * _nowX[k] + _nowY[k] * _nowY[k];
            }
            return all;
        }

        /// <summary>How far the tip is from the root then, and where to: across the line, and along it.</summary>
        private double Distance(double at, out Vector3 to)
        {
            int n = _bones;
            Strength(at);
            double first = Math.Sqrt(_nowX[0] * _nowX[0] + _nowY[0] * _nowY[0]);
            _nowX[0] = first * _sideX;
            _nowY[0] = first * _sideY;
            for (int i = 0; i < n; i++)
            {
                _leanX[i] = _restX[i];
                _leanY[i] = _restY[i];
            }
            for (int k = 0; k < n - 1; k++)
            {
                double x = _nowX[k] - _ownX[k], y = _nowY[k] - _ownY[k];
                for (int i = 0; i < n; i++)
                {
                    double wave = _waves[k * n + i];
                    _leanX[i] += wave * x;
                    _leanY[i] += wave * y;
                }
            }
            double toX = 0.0, toY = 0.0, toZ = 0.0;
            for (int i = 0; i < n; i++)
            {
                Along(i, out double x, out double y, out double z);
                toX += x * _part[i];
                toY += y * _part[i];
                toZ += z * _part[i];
            }
            to = new Vector3((float)toX, (float)toY, (float)toZ);
            return Math.Sqrt(toX * toX + toY * toY + toZ * toZ);
        }

        /// <summary>A bone's direction from how it leans.</summary>
        private void Along(int bone, out double x, out double y, out double z)
        {
            double by = Math.Sqrt(_leanX[bone] * _leanX[bone] + _leanY[bone] * _leanY[bone]), part = by < 1e-7 ? 1.0 : Math.Sin(by) / by;
            x = _leanX[bone] * part;
            y = _leanY[bone] * part;
            z = Math.Cos(by);
        }

        /// <summary>The strength at which the tip is as far from the root as asked for. <paramref name="was"/>: how far it was.</summary>
        private double Search(double reach, double was)
        {
            // Rolled up further than this the tip can go past the root. From here on the strand bends on as an arc of a circle would,
            // and Close does the rest.
            double open = _bones == 2 ? 0.0 : Math.Min(0.5, was);
            if (reach >= open) return Find(reach);
            double at = Find(open);
            return AsStrong(Strength(at) * Math.Pow(Arc(reach) / Arc(open), 2.0), at);
        }

        /// <summary>Half the angle of an arc of length 1 whose ends are so far from each other.</summary>
        private static double Arc(double apart)
        {
            double low = 0.0, high = Math.PI;
            for (int i = 0; i < 40; i++)
            {
                double middle = (low + high) * 0.5;
                if (Math.Sin(middle) > apart * middle) low = middle;
                else high = middle;
            }
            return high;
        }

        /// <summary>Where the waves are all told so strong, not stiffer than at <paramref name="most"/>.</summary>
        private double AsStrong(double strength, double most)
        {
            double low = most - 60.0, high = most;
            if (Strength(high) >= strength) return high;
            for (int i = 0; i < 44; i++)
            {
                double middle = (low + high) * 0.5;
                if (Strength(middle) > strength) low = middle;
                else high = middle;
            }
            return high;
        }

        /// <summary>The same for a strand that isn't rolled up.</summary>
        private double Find(double reach)
        {
            double rest = Math.Log(_stiff[0]), low = rest, high = rest;
            if (Distance(rest, out _) < reach) high = rest + 30.0;
            else
            {
                // It bends by at least so much to be that short.
                high = AsStrong(1.6 * (1.0 - reach), rest);
                double nearest = double.MaxValue, best = high;
                for (int i = 0; ; i++)
                {
                    low = high - 0.06;
                    double far = Distance(low, out _);
                    if (far < reach) break;
                    if (far < nearest)
                    {
                        nearest = far;
                        best = low;
                    }
                    if (i > 60 || far > nearest + 0.02)
                    {
                        // It doesn't get that near: the nearest.
                        low = best - 0.06;
                        high = best + 0.06;
                        for (int j = 0; j < 40; j++)
                        {
                            double a = low + (high - low) * 0.382, b = low + (high - low) * 0.618;
                            if (Distance(a, out _) < Distance(b, out _)) high = b;
                            else low = a;
                        }
                        return (low + high) * 0.5;
                    }
                    high = low;
                }
            }
            for (int i = 0; i < 46; i++)
            {
                double middle = (low + high) * 0.5;
                if (Distance(middle, out _) < reach) low = middle;
                else high = middle;
            }
            return (low + high) * 0.5;
        }

        // ── Where things turn around in no time ──

        /// <summary>
        /// The strand gives way to the side its first wave is pulled to. When the hand crosses the line where that turns over, the
        /// strand goes around with it, as fast as the hand goes on.
        /// </summary>
        private void Give(Vector3 target, Vector3 tip, Vector3 way, Vector3 otherwise, Vector3 right, Vector3 up, double reach, float length)
        {
            double force = Math.Sqrt(_pullX[0] * _pullX[0] + _pullY[0] * _pullY[0]);
            Vector3 side = force < kTiny ? otherwise : right * (float)(_pullX[0] / force) + up * (float)(_pullY[0] / force);
            if (force < kTiny) _pullX[0] = kTiny;
            if (_held)
            {
                Vector3 last = Quaternion.FromToRotation(_way, way) * _side, to = side;
                side = Around(last, to, way, kTurnover * (target - _target).magnitude / (Bulge(reach) * length + 1e-6f));
                // Back where it was taken hold of it has to be as it was: near there, the more it was bent the less it may differ.
                float bent = Bulge((tip - _points[0]).magnitude / length), soon = Mathf.Min(0.5f * bent + 0.03f, 4f * bent);
                if ((target - tip).magnitude < soon * length) side = Around(to, side, way, Mathf.PI * (target - tip).magnitude / (soon * length));
            }
            _side = side;
            _sideX = Vector3.Dot(side, right);
            _sideY = Vector3.Dot(side, up);
        }

        /// <summary>About how far the middle of a strand goes aside whose ends are so far from each other; parts of its length.</summary>
        private static float Bulge(double apart) => 0.64f * (float)Math.Sqrt(Math.Max(0.0, 1.0 - apart));

        /// <summary>From one side of a line toward another one, by no more than an angle (radians).</summary>
        internal static Vector3 Around(Vector3 from, Vector3 to, Vector3 line, float most)
        {
            float angle = Mathf.Atan2(Vector3.Dot(Vector3.Cross(from, to), line), Vector3.Dot(from, to));
            return (Quaternion.AngleAxis(Mathf.Clamp(angle, -most, most) * Mathf.Rad2Deg, line) * from).normalized;
        }

        /// <summary>
        /// When the hand goes past the root the way to it turns around. The strand, rolled up by then, needn't as fast:
        /// <see cref="Close"/> brings the tip to the target all the same.
        /// </summary>
        private Vector3 Trail(Vector3 way, float far, float most)
        {
            float apart = Vector3.Angle(_way, way) * Mathf.Deg2Rad, behind = Mathf.Min(Mathf.PI * Mathf.Clamp01(1f - far / kRolled), apart - most);
            if (behind <= 0f || apart < 1e-4f) return way;
            Vector3 axis = Vector3.Cross(way, _way);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(way, _side);
            return Quaternion.AngleAxis(behind * Mathf.Rad2Deg, axis) * way;
        }

        /// <summary>
        /// The shortest turn from one direction to another one. Right across from where it started that is any way round: past
        /// there what turns would spin on the spot, so it keeps how it is turned and comes around on the way on.
        /// </summary>
        private struct Turning
        {
            public Quaternion Turn;
            private Vector3 _to;

            /// <param name="most">How far it may spin (radians); negative: it starts here.</param>
            public void Go(Vector3 from, Vector3 to, float most)
            {
                var turn = Quaternion.FromToRotation(from, to);
                float across = Mathf.Clamp01((Vector3.Angle(from, to) - 70f) / 90f);
                if (most >= 0f && across > 0f)
                {
                    // Any direction square to it tells how far the two are spun against each other.
                    Vector3 square = Vector3.Cross(from, Mathf.Abs(from.y) < 0.9f ? Vector3.up : Vector3.right).normalized, kept = Quaternion.FromToRotation(_to, to) * (Turn * square);
                    Vector3 now = turn * square, next = Around(now, Around(kept, now, to, most), to, Mathf.PI * across);
                    turn = Quaternion.AngleAxis(Mathf.Atan2(Vector3.Dot(Vector3.Cross(now, next), to), Vector3.Dot(now, next)) * Mathf.Rad2Deg, to) * turn;
                }
                Turn = turn;
                _to = to;
            }
        }

        // ── The last bit ──

        /// <summary>The tip the last bit to the target: every bone turns a little, all of them together as little as can be.</summary>
        private void Close(Vector3 target, float length)
        {
            int last = _points.Count - 1;
            for (int round = 0; round < 16; round++)
            {
                Vector3 off = (target - _points[last]) / length;
                if (off.magnitude < 2e-7f) return;
                // How far the tip goes when the bones turn toward a direction: the sum of what of it lies across each of them.
                double xx = 1e-6, yy = 1e-6, zz = 1e-6, xy = 0.0, xz = 0.0, yz = 0.0;
                for (int i = 0; i < last; i++)
                {
                    if (_lengths[i] <= 0f) continue;
                    Vector3 bone = (_points[i + 1] - _points[i]) / _lengths[i];
                    double part = _part[i];
                    xx += part * (1.0 - bone.x * bone.x);
                    yy += part * (1.0 - bone.y * bone.y);
                    zz += part * (1.0 - bone.z * bone.z);
                    xy -= part * bone.x * bone.y;
                    xz -= part * bone.x * bone.z;
                    yz -= part * bone.y * bone.z;
                }
                double a = yy * zz - yz * yz, b = xz * yz - xy * zz, c = xy * yz - xz * yy, all = xx * a + xy * b + xz * c;
                if (Math.Abs(all) < 1e-15) return;
                var pull = new Vector3(
                    (float)((a * off.x + b * off.y + c * off.z) / all),
                    (float)((b * off.x + (xx * zz - xz * xz) * off.y + (xy * xz - xx * yz) * off.z) / all),
                    (float)((c * off.x + (xy * xz - xx * yz) * off.y + (xx * yy - xy * xy) * off.z) / all));
                if (pull.magnitude > 0.5f) pull = pull.normalized * 0.5f;
                Vector3 was = _points[0], at = was;
                for (int i = 0; i < last; i++)
                {
                    Vector3 next = _points[i + 1], bone = _lengths[i] > 0f ? (next - was) / _lengths[i] : Vector3.zero;
                    was = next;
                    _points[i + 1] = at += (bone + pull - bone * Vector3.Dot(pull, bone)).normalized * _lengths[i];
                }
            }
        }
    }
}
