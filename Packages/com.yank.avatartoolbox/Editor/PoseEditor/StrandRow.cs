using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The strands that hang side by side with one that is pulled: how far each goes along, the less the farther away it is, and
    /// what is outward for it. Told by where they are rooted in the T-pose, so a pose or an earlier pull doesn't change it.
    /// <para>
    /// How far away is measured from strand to strand, around a skirt and not through it. Where the next one is much farther off
    /// than they usually are, as from one pigtail to the other, the row ends.
    /// </para>
    /// </summary>
    internal sealed class StrandRow
    {
        /// <summary>So many times as far from each other as the strands beside them, two are no neighbours.</summary>
        private const float kGap = 2.2f;
        /// <summary>How far the reach goes at its most, as a part of the way from one end of the row to the other: those there still go along a little.</summary>
        private const float kMost = 1.5f;
        /// <summary>Degrees of the way around the body that a row of strands has to cover to count as a ring: none of it, and all of it.</summary>
        private const float kRow = 100f, kRing = 160f;

        private readonly int _count;
        private readonly IReadOnlyList<Vector3> _at;
        /// <summary>By two strands: how far they are from each other where they are neighbours, else negative.</summary>
        private readonly float[] _steps;

        /// <summary>By strand: 0 not at all … 1 as far as the one that is pulled. Of that one itself 0.</summary>
        public readonly float[] Weight;
        /// <summary>The way outward where the pulled one hangs; zero where there is no telling.</summary>
        public readonly Vector3 Outward;
        /// <summary>By strand: what makes its own way outward of <see cref="Outward"/>. Zero where all go the same way: they hang in a row, not in a ring.</summary>
        public readonly Vector3[] Fan;

        /// <param name="at">Where the strands are rooted.</param>
        /// <param name="pulled">Which of them is pulled.</param>
        /// <param name="reach">0 only that one … 1 all of them, also across a gap.</param>
        /// <param name="sides">Whether two are the left and the right one of a pair.</param>
        /// <param name="centre">A point on the line they hang around, and the way it goes. Zero: around nothing.</param>
        public StrandRow(IReadOnlyList<Vector3> at, int pulled, float reach, Func<int, int, bool> sides, Vector3 centre, Vector3 axis)
        {
            _count = at.Count;
            _at = at;
            _steps = new float[_count * _count];
            Weight = new float[_count];
            Fan = new Vector3[_count];
            Join();
            if (reach < 1f) Part(sides);

            var way = From(pulled);
            float most = kMost * Mathf.Clamp01(reach) * Last(From(Last(way, out _)));
            for (int i = 0; i < _count; i++)
                if (i != pulled && reach > 0f) Weight[i] = way[i] <= 1e-6f ? 1f : way[i] < most ? 0.5f + 0.5f * Mathf.Cos(Mathf.PI * way[i] / most) : 0f;

            var off = new Vector3[_count];
            float middle = 0f;
            int near = 0;
            for (int i = 0; i < _count; i++)
            {
                if (way[i] == float.MaxValue) continue;
                off[i] = at[i] - centre;
                off[i] = axis == Vector3.zero ? Vector3.zero : off[i] - axis * Vector3.Dot(off[i], axis);
                middle += off[i].magnitude;
                near++;
            }
            middle /= near;
            Vector3 mine = off[pulled];
            if (mine.magnitude < 1e-5f) return;
            Outward = mine.normalized;
            var turns = new List<float>();
            float Turn(int i) => Mathf.Atan2(Vector3.Dot(Vector3.Cross(mine, off[i]), axis), Vector3.Dot(mine, off[i])) * Mathf.Rad2Deg;
            // Right at the middle there is no outward.
            float Aside(int i) => Mathf.Clamp01(off[i].magnitude / (0.3f * middle));
            for (int i = 0; i < _count; i++)
                if (Aside(i) >= 1f) turns.Add(Turn(i));
            float ring = Mathf.Clamp01((Around(turns) - kRow) / (kRing - kRow));
            ring *= ring * (3f - 2f * ring) * Aside(pulled);
            for (int i = 0; i < _count; i++) Fan[i] = (Quaternion.AngleAxis(Turn(i) * ring, axis) * Outward - Outward) * Aside(i);
        }

        /// <summary>Two strands are neighbours when no other one is nearer to both of them than they are to each other: the next ones in a row or a ring, whatever its shape.</summary>
        private void Join()
        {
            for (int i = 0; i < _count; i++)
                for (int j = i; j < _count; j++)
                {
                    float apart = (_at[i] - _at[j]).magnitude, less = apart * 0.9999f;
                    bool next = i != j;
                    for (int k = 0; k < _count && next; k++) next = k == i || k == j || (_at[i] - _at[k]).magnitude >= less || (_at[j] - _at[k]).magnitude >= less;
                    _steps[i * _count + j] = _steps[j * _count + i] = next ? apart : -1f;
                }
        }

        /// <summary>Takes the gaps out of the row.</summary>
        private void Part(Func<int, int, bool> sides)
        {
            var all = new List<float>();
            for (int i = 0; i < _count; i++)
                for (int j = i + 1; j < _count; j++)
                    if (_steps[i * _count + j] >= 0f) all.Add(_steps[i * _count + j]);
            if (all.Count == 0) return;
            all.Sort();
            // Beside a strand of its own the next one is the only one, so that says nothing.
            float Beside(int i, int but)
            {
                float least = float.MaxValue;
                for (int k = 0; k < _count; k++)
                    if (k != but && _steps[i * _count + k] >= 0f) least = Mathf.Min(least, _steps[i * _count + k]);
                return least == float.MaxValue ? 0f : least;
            }
            var gaps = new List<int>();
            for (int i = 0; i < _count; i++)
                for (int j = i + 1; j < _count; j++)
                {
                    float apart = _steps[i * _count + j];
                    if (apart < 0f) continue;
                    if (_count == 2 ? sides(i, j) : apart > kGap * Mathf.Max(all[(all.Count - 1) / 2], Mathf.Max(Beside(i, j), Beside(j, i)))) gaps.Add(i * _count + j);
                }
            var apartFrom = (float[])_steps.Clone();
            foreach (int gap in gaps) _steps[gap] = _steps[gap % _count * _count + gap / _count] = -1f;
            // Twos and threes all along are the layers of a skirt, not so many bundles.
            if (gaps.Count > 0 && InBunches()) Array.Copy(apartFrom, _steps, _steps.Length);
        }

        /// <summary>Whether what is left hangs together in four or more bunches, none of more than three.</summary>
        private bool InBunches()
        {
            var seen = new bool[_count];
            int bunches = 0;
            for (int i = 0; i < _count; i++)
            {
                if (seen[i]) continue;
                var way = From(i);
                int size = 0;
                for (int j = 0; j < _count; j++)
                {
                    if (way[j] == float.MaxValue) continue;
                    seen[j] = true;
                    size++;
                }
                if (size > 3) return false;
                bunches++;
            }
            return bunches >= 4;
        }

        /// <summary>How far all are from one, from neighbour to neighbour; the largest number there is where no way leads.</summary>
        private float[] From(int one)
        {
            var way = new float[_count];
            var done = new bool[_count];
            for (int i = 0; i < _count; i++) way[i] = i == one ? 0f : float.MaxValue;
            while (true)
            {
                int next = -1;
                for (int i = 0; i < _count; i++)
                    if (!done[i] && way[i] < float.MaxValue && (next < 0 || way[i] < way[next])) next = i;
                if (next < 0) return way;
                done[next] = true;
                for (int i = 0; i < _count; i++)
                    if (_steps[next * _count + i] >= 0f) way[i] = Mathf.Min(way[i], way[next] + _steps[next * _count + i]);
            }
        }

        private static int Last(float[] way, out float far)
        {
            int last = 0;
            far = -1f;
            for (int i = 0; i < way.Length; i++)
            {
                if (way[i] == float.MaxValue || way[i] <= far) continue;
                far = way[i];
                last = i;
            }
            return last;
        }

        private static float Last(float[] way)
        {
            Last(way, out float far);
            return far;
        }

        /// <summary>How much of a circle directions cover (degrees): all but the widest space between two of them.</summary>
        private static float Around(List<float> turns)
        {
            if (turns.Count < 2) return 0f;
            turns.Sort();
            float widest = turns[0] + 360f - turns[turns.Count - 1];
            for (int i = 1; i < turns.Count; i++) widest = Mathf.Max(widest, turns[i] - turns[i - 1]);
            return 360f - widest;
        }
    }

    /// <summary>
    /// How a hand swings a strand around its root from where it took hold of it. Others are to go a part of that way, and half of
    /// a turn to the far side could be one to the left or to the right: there it goes around with the hand instead of over to the
    /// other side at once. Back nearer to where it started the way alone tells it all again.
    /// </summary>
    internal struct StrandSwing
    {
        /// <summary>So many radians the way to the hand turns at most near the root, and the side it swings to at the far side, while the hand goes as far as the strand is long.</summary>
        private const float kPast = 3f, kOver = 1.5f;
        /// <summary>Near the root: as a part of the length.</summary>
        private const float kNear = 0.7f;

        /// <summary>Which way it swings off from where it started: square to that, 1 long.</summary>
        public Vector3 Toward { get; private set; }
        /// <summary>And how far, radians.</summary>
        public float By { get; private set; }

        private bool _held;
        private Vector3 _hand, _way;

        /// <param name="from">The way from the root to where the hand took hold, 1 long.</param>
        /// <param name="hand">From the root to the hand now.</param>
        public void Go(Vector3 from, Vector3 hand, float length)
        {
            float far = hand.magnitude / length, gone = _held ? (hand - _hand).magnitude / length : 0f;
            Vector3 way = far < 1e-5f ? _held ? _way : from : hand.normalized;
            if (_held && far < kNear)
            {
                // Past the root the way to the hand turns around in no time. What is rolled up there needn't.
                float apart = Vector3.Angle(_way, way) * Mathf.Deg2Rad, behind = Mathf.Min(Mathf.PI * (1f - far / kNear), apart - kPast * gone);
                if (behind > 0f)
                {
                    Vector3 axis = Vector3.Cross(way, _way);
                    if (axis.sqrMagnitude < 1e-8f) axis = Square(way);
                    way = Quaternion.AngleAxis(behind * Mathf.Rad2Deg, axis) * way;
                }
            }
            // Not by Vector3.Angle: that one goes in steps where there is little.
            By = Mathf.Atan2(Vector3.Cross(from, way).magnitude, Vector3.Dot(from, way));
            Vector3 toward = way - from * Vector3.Dot(way, from);
            toward = toward.sqrMagnitude > 1e-12f ? toward.normalized : _held ? Toward : Square(from);
            float across = Mathf.Clamp01((By * Mathf.Rad2Deg - 50f) / 110f);
            if (_held && across > 0f) toward = PoseChain.Around(toward, PoseChain.Around(Toward, toward, from, kOver * gone), from, Mathf.PI * across);
            Toward = toward;
            _held = true;
            _hand = hand;
            _way = way;
        }

        private static Vector3 Square(Vector3 to) => Vector3.Cross(to, Mathf.Abs(to.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
    }
}
