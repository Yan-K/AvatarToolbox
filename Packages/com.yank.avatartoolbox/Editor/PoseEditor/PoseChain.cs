using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Points that keep their distances, from one that stays to one that is pulled to a target: FABRIK. Where they end up depends
    /// on nothing but the points given and the target. One is kept and filled anew for each drag event, so nothing is allocated.
    /// </summary>
    internal sealed class PoseChain
    {
        private const int kRounds = 160;
        /// <summary>A strand straighter than this, as a part of its length, is taken as if it were bent that much: pulled straight at its root it has to give way to some side, and always to the same one.</summary>
        private const float kBow = 0.01f;

        private readonly List<Vector3> _points = new List<Vector3>();
        private readonly List<float> _lengths = new List<float>();
        /// <summary>The points, as they lie along the line from the first to the last one and aside of it.</summary>
        private readonly List<float> _along = new List<float>();
        private readonly List<Vector3> _aside = new List<Vector3>();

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
        /// Brings the last point to the target. Too far away: the chain points there, straight. Too near for one with a long bone
        /// in it: as near as it gets.
        /// </summary>
        public void Reach(Vector3 target)
        {
            int last = _points.Count - 1;
            if (last < 1) return;
            float length = Length;
            Vector3 root = _points[0], way = target - root;
            if (length < 1e-6f) return;
            // Right at the root there is no way to it: then it stays the one it was.
            if (way.sqrMagnitude < 1e-12f * length * length) way = _points[last] - root;
            if (way.sqrMagnitude < 1e-12f * length * length) return;
            float far = (target - root).magnitude, longest = 0f;
            foreach (float each in _lengths) longest = Mathf.Max(longest, each);
            float near = Mathf.Max(0f, 2f * longest - length);
            way = way.normalized;
            if (far >= length * 0.99999f || last == 1 || near > 0f && far <= near)
            {
                Straight(root, way, far > near || last == 1 ? -1 : _lengths.IndexOf(longest));
                return;
            }
            Shape(root, way, far, length);
            float close = length * 1e-6f;
            for (int round = 0; round < kRounds; round++)
            {
                _points[last] = target;
                for (int i = last - 1; i > 0; i--) _points[i] = _points[i + 1] + Way(i, i + 1, way) * _lengths[i];
                for (int i = 1; i <= last; i++) _points[i] = _points[i - 1] + Way(i, i - 1, way) * _lengths[i - 1];
                if ((_points[last] - target).sqrMagnitude < close * close) return;
            }
        }

        /// <summary>From a point to another one, length 1.</summary>
        private Vector3 Way(int to, int from, Vector3 otherwise)
        {
            Vector3 way = _points[to] - _points[from];
            float length = way.magnitude;
            return length > 1e-9f ? way / length : otherwise;
        }

        /// <summary>All on one line; <paramref name="back"/>: the one bone the others can't make up for, which they go back along.</summary>
        private void Straight(Vector3 root, Vector3 way, int back)
        {
            Vector3 at = root;
            for (int i = 1; i < _points.Count; i++) _points[i] = at += way * (back < 0 || i - 1 == back ? _lengths[i - 1] : -_lengths[i - 1]);
        }

        /// <summary>
        /// Where the search starts: the strand turned toward the target and pressed together or drawn out along that line, bent so
        /// much more or less to the side it is bent to already that it is as long as before. So it neither folds back nor jumps.
        /// </summary>
        private void Shape(Vector3 root, Vector3 way, float far, float length)
        {
            int last = _points.Count - 1;
            Vector3 line = _points[last] - root, side = Vector3.zero;
            float was = line.magnitude, most = 0f;
            line = was > 1e-6f * length ? line / was : way;
            _along.Clear();
            _aside.Clear();
            for (int i = 0; i <= last; i++)
            {
                float along = Vector3.Dot(_points[i] - root, line);
                Vector3 aside = _points[i] - root - line * along;
                _along.Add(along);
                _aside.Add(aside);
                if (aside.magnitude <= most) continue;
                most = aside.magnitude;
                side = aside;
            }
            if (most < kBow * length)
            {
                // A straight one sags, or if it hangs or stands goes to the back.
                if (most < 1e-4f * length)
                {
                    side = Vector3.ProjectOnPlane(Vector3.down, line);
                    if (side.sqrMagnitude < 0.01f) side = Vector3.ProjectOnPlane(Vector3.back, line);
                }
                side = side.normalized * (kBow * length - most);
                float along = 0f;
                for (int i = 1; i < last; i++) _aside[i] += side * Mathf.Sin(Mathf.PI * (along += _lengths[i - 1]) / length);
            }
            // Pressed together along the line, or drawn out toward the straight one: no bone is longer along it than it is.
            float own = far <= was ? far / was : (length - far) / (length - was), rest = far <= was ? 0f : 1f - own, at = 0f;
            for (int i = 1; i <= last; i++) _along[i] = _along[i] * own + (at += _lengths[i - 1]) * rest;
            float low = 0f, high = 1f;
            while (high < 10000f && Spread(high) < length) high *= 2f;
            for (int i = 0; i < 30; i++)
            {
                float middle = (low + high) * 0.5f;
                if (Spread(middle) < length) low = middle;
                else high = middle;
            }
            var turn = Quaternion.FromToRotation(line, way);
            for (int i = 1; i <= last; i++) _points[i] = root + way * _along[i] + turn * _aside[i] * high;
        }

        /// <summary>How long the strand is with what goes aside of the line taken so many times.</summary>
        private float Spread(float aside)
        {
            float length = 0f;
            for (int i = 1; i < _along.Count; i++)
            {
                float on = _along[i] - _along[i - 1];
                length += Mathf.Sqrt(on * on + (_aside[i] - _aside[i - 1]).sqrMagnitude * aside * aside);
            }
            return length;
        }
    }
}
