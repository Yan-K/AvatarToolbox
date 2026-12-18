using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// FK and IK on the rig's copy, in the avatar's space. Every call starts from the copy standing in the pose given and
    /// leaves it standing in the result, with the hips where they were (but <see cref="MoveHips"/>).
    /// </summary>
    internal sealed class PoseSolver
    {
        private readonly PoseRig _rig;
        /// <summary>Keeps what is edited within the avatar's muscle limits.</summary>
        public bool Limits;
        /// <summary>The pose the edit started from: a muscle that was already past its limit may stay there.</summary>
        public PoseData From;

        private static readonly int[] s_eyes = Humanoid.Join(Humanoid.MusclesOf(HumanBodyBones.LeftEye), Humanoid.MusclesOf(HumanBodyBones.RightEye));
        private static readonly HumanBodyBones[] kTorso = { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck };

        public PoseSolver(PoseRig rig) => _rig = rig;

        private Func<int, float, float> Limit => Limits ? Within : (Func<int, float, float>)null;

        private float Within(int muscle, float value)
        {
            float was = From != null ? From.muscles[muscle] : 0f;
            return Mathf.Clamp(value, Mathf.Min(-1f, was), Mathf.Max(1f, was));
        }

        // ── FK ──

        /// <summary>The muscles turning a bone can change: its own, with a limb's twist shared along it, and those of bones the avatar lacks right next to it (Unity folds them in).</summary>
        public int[] MusclesFor(HumanBodyBones bone)
        {
            int limb = Humanoid.LimbOf(bone);
            if (limb >= 0)
            {
                var l = Humanoid.Limbs[limb];
                if (bone == l.End) return l.Tip;
                if (bone == l.Upper || bone == l.Lower) return l.Reach;
            }
            var muscles = Humanoid.MusclesOf(bone);
            foreach (var next in kTorso)
                if (next != bone && _rig[next] == null && (Array.IndexOf(kTorso, bone) >= 0 || bone == HumanBodyBones.Head))
                    muscles = Humanoid.Join(muscles, Humanoid.MusclesOf(next));
            return muscles;
        }

        public void Rotate(PoseData pose, HumanBodyBones bone, Quaternion rotation)
        {
            if (bone == HumanBodyBones.Hips)
            {
                MoveHips(pose, _rig.Hips.position, rotation);
                return;
            }
            _rig[bone].rotation = rotation;
            _rig.Commit(pose, MusclesFor(bone), Limit);
        }

        public void SetMuscle(PoseData pose, int muscle, float value)
        {
            pose.muscles[muscle] = value;
            _rig.Settle(pose, _rig.Hips.position, _rig.Hips.rotation);
        }

        // ── Hips ──

        public void MoveHips(PoseData pose, Vector3 position, Quaternion rotation) => _rig.Settle(pose, position, rotation);

        // ── Arms and legs ──

        /// <summary>
        /// Two-bone IK: the elbow or knee bends on its own hinge until the hand or foot is as far off as the target, then the
        /// whole limb swings there, the elbow or knee pointing as before (<see cref="PoseRig.Across"/>).
        /// <paramref name="rotation"/>: the hand's or foot's, or null to let it follow the limb. <paramref name="toward"/>: the
        /// point the elbow or knee turns to instead. <paramref name="pointing"/>: the angle it turns to instead
        /// (<see cref="Pointing"/>); unlike a point, that also works on a straight limb.
        /// </summary>
        public void Reach(PoseData pose, Limb limb, Vector3 target, Quaternion? rotation, Vector3? toward = null, float? pointing = null)
        {
            Transform upper = _rig[limb.Upper], lower = _rig[limb.Lower], end = _rig[limb.End];
            if (upper == null || lower == null || end == null) return;
            bool There() => (end.position - target).sqrMagnitude < 1e-10f && (!rotation.HasValue || Quaternion.Angle(end.rotation, rotation.Value) < 0.05f);
            if (!toward.HasValue && !pointing.HasValue && There()) return;

            Vector3 hinge = Hinge(pose, limb), way = end.position - upper.position;
            if (hinge == Vector3.zero) return;
            float angle = pointing ?? AngleAround(_rig.Across(limb, way), hinge, way);

            for (int pass = 0; pass < 6; pass++)
            {
                if (pass > 0) hinge = Hinge(pose, limb);
                Vector3 u = lower.position - upper.position, l = end.position - lower.position, aim = target - upper.position;
                if (aim.sqrMagnitude < 1e-8f) return;
                // On the hinge only the parts of both bones across it turn against each other.
                float uAlong = Vector3.Dot(u, hinge), lAlong = Vector3.Dot(l, hinge);
                Vector3 uAcross = u - hinge * uAlong, lAcross = l - hinge * lAlong;
                float bend = Mathf.Acos(Mathf.Clamp((aim.sqrMagnitude - u.sqrMagnitude - l.sqrMagnitude - 2f * uAlong * lAlong) / (2f * uAcross.magnitude * lAcross.magnitude), -1f, 1f)) * Mathf.Rad2Deg;
                lower.rotation = Quaternion.AngleAxis(bend - AngleAround(u, l, hinge), hinge) * lower.rotation;

                var swing = Quaternion.FromToRotation(end.position - upper.position, aim);
                upper.rotation = swing * upper.rotation;
                float roll = toward.HasValue ? AngleAround(lower.position - upper.position, toward.Value - upper.position, aim)
                    : AngleAround(swing * hinge, Quaternion.AngleAxis(angle, aim) * _rig.Across(limb, aim), aim);
                upper.rotation = Quaternion.AngleAxis(roll, aim) * upper.rotation;

                if (rotation.HasValue) end.rotation = rotation.Value;
                _rig.Commit(pose, limb.All, Limit);
                if (There()) break;
            }
        }

        /// <summary>
        /// Which way an elbow or knee points: degrees around <paramref name="way"/> (from the limb's root to its end) from
        /// <see cref="PoseRig.Across"/>. <paramref name="side"/>: that way as a direction, across the limb, also when it is
        /// straight. False when the limb has no hinge.
        /// </summary>
        public bool Pointing(PoseData pose, Limb limb, out float angle, out Vector3 way, out Vector3 side)
        {
            angle = 0f;
            way = side = Vector3.zero;
            if (_rig[limb.Upper] == null || _rig[limb.Lower] == null || _rig[limb.End] == null) return false;
            Vector3 hinge = Hinge(pose, limb);
            way = (_rig[limb.End].position - _rig[limb.Upper].position).normalized;
            side = Vector3.Cross(way, hinge).normalized;
            angle = AngleAround(_rig.Across(limb, way), hinge, way);
            return side != Vector3.zero;
        }

        /// <summary>The angle for <see cref="Reach"/> at which an elbow or knee points to <paramref name="direction"/>, or as near to it as it can.</summary>
        public float PointingTo(Limb limb, Vector3 direction)
        {
            Vector3 way = _rig[limb.End].position - _rig[limb.Upper].position;
            return AngleAround(_rig.Across(limb, way), Vector3.Cross(direction, way), way);
        }

        /// <summary>The axis an elbow or knee bends on, found by bending it: a straight limb doesn't show it, and it is seldom quite square to the two bones.</summary>
        private Vector3 Hinge(PoseData pose, Limb limb)
        {
            Transform upper = _rig[limb.Upper], lower = _rig[limb.Lower];
            Quaternion Bend() => Quaternion.Inverse(upper.rotation) * lower.rotation;
            var now = Bend();
            float was = pose.muscles[limb.Stretch];
            pose.muscles[limb.Stretch] = was - 0.25f;
            _rig.Try(pose);
            var bent = Bend();
            pose.muscles[limb.Stretch] = was;
            _rig.Try(pose);
            (bent * Quaternion.Inverse(now)).ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) axis = -axis;
            return Mathf.Abs(Mathf.DeltaAngle(0f, angle)) > 0.1f ? upper.rotation * axis : Vector3.zero;
        }

        /// <summary>How far <paramref name="from"/> has to turn around an axis to point the way of <paramref name="to"/>.</summary>
        private static float AngleAround(Vector3 from, Vector3 to, Vector3 axis)
        {
            from = Vector3.ProjectOnPlane(from, axis);
            to = Vector3.ProjectOnPlane(to, axis);
            return from.sqrMagnitude > 1e-9f && to.sqrMagnitude > 1e-9f ? Vector3.SignedAngle(from, to, axis) : 0f;
        }

        // ── Torso, shoulders, fingers: bending muscles toward a target ──

        /// <summary>Bends the spine up to <paramref name="bone"/> so it goes to the target; the head keeps its direction when it is the one moved.</summary>
        public void BendTorso(PoseData pose, HumanBodyBones bone, Vector3 target)
        {
            Quaternion facing = _rig[bone].rotation;
            var muscles = new List<int[]>();
            foreach (var part in kTorso)
            {
                if (part == bone) break;
                if (_rig[part] == null) continue;
                var own = Humanoid.MusclesOf(part);
                // The twist (dof 0) moves nothing above it to speak of.
                foreach (int m in own)
                    if (m != HumanTrait.MuscleFromBone((int)part, 0)) muscles.Add(new[] { m });
            }
            Bend(pose, muscles.ToArray(), _rig.Hips, () => _rig[bone].position, target, 1f);
            if (bone != HumanBodyBones.Head) return;
            _rig[bone].rotation = facing;
            _rig.Commit(pose, MusclesFor(bone), Limit);
        }

        /// <summary>Lifts or pulls the collarbone so the upper arm's joint goes to the target.</summary>
        public void MoveShoulder(PoseData pose, int side, Vector3 target)
        {
            var shoulder = side == 0 ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder;
            var arm = Humanoid.Limbs[side].Upper;
            if (_rig[shoulder] == null) return;
            Bend(pose, Array.ConvertAll(Humanoid.MusclesOf(shoulder), m => new[] { m }), _rig[shoulder].parent, () => _rig[arm].position, target, Limits ? 1f : 2f);
        }

        /// <summary>Curls and spreads a finger so its tip goes to the target.</summary>
        public void MoveFingertip(PoseData pose, int side, int finger, Vector3 target)
        {
            int Part(int part) => Humanoid.FingerMuscle(side, finger, part);
            // The two outer joints bend together, as on a real finger: with the third way to move, that leaves one answer.
            var muscles = new[] { new[] { Part(0) }, new[] { Part(1), Part(2) }, new[] { Part(3) } };
            Transform hand = _rig[Humanoid.Limbs[side].End];
            Vector3 Miss() => Fingertip(side, finger) - target;
            var before = pose.Clone();
            Bend(pose, muscles, hand, () => Fingertip(side, finger), target, 1f);
            float miss = Miss().magnitude;
            if (miss < 0.002f) return;
            // Stuck, or out of reach: once more from a half bent finger, and the better of the two.
            var first = pose.Clone();
            pose.CopyFrom(before);
            for (int part = 0; part < 3; part++) pose.muscles[Part(part)] = -0.1f;
            _rig.Settle(pose, _rig.Hips.position, _rig.Hips.rotation);
            Bend(pose, muscles, hand, () => Fingertip(side, finger), target, 1f);
            if (Miss().magnitude < miss - 0.001f) return;
            pose.CopyFrom(first);
            _rig.Set(pose);
        }

        /// <summary>The tip of a finger: the end bone when the avatar has one, else as far past the last joint as makes sense.</summary>
        public Vector3 Fingertip(int side, int finger)
        {
            Transform last = _rig[Humanoid.Finger(side, finger, 2)], middle = _rig[Humanoid.Finger(side, finger, 1)];
            if (last == null) return Vector3.zero;
            if (last.childCount > 0) return last.GetChild(0).position;
            return middle != null ? last.position + (last.position - middle.position) * 0.8f : last.position;
        }

        /// <summary>
        /// Damped least squares over a few muscles, or groups of them that change alike: the smallest change that brings
        /// <paramref name="tip"/> to the target, or as near as they get. Measured from <paramref name="frame"/>, which none of
        /// them moves.
        /// </summary>
        private void Bend(PoseData pose, int[][] groups, Transform frame, Func<Vector3> tip, Vector3 target, float range)
        {
            Vector3 hipsPosition = _rig.Hips.position;
            Quaternion hipsRotation = _rig.Hips.rotation;
            Vector3 FromFrame(Vector3 p) => Quaternion.Inverse(frame.rotation) * (p - frame.position);
            Vector3 goal = FromFrame(target);
            const float kStep = 0.01f;
            int n = groups.Length;
            var columns = new Vector3[n];
            var held = new bool[n];
            // A group changes by one amount; its low and high are how far its first muscle to reach an end lets it.
            var change = new float[n];
            var low = new float[n];
            var high = new float[n];
            var start = (float[])pose.muscles.Clone();
            for (int i = 0; i < n; i++)
            {
                low[i] = float.PositiveInfinity;
                high[i] = float.NegativeInfinity;
                foreach (int m in groups[i])
                {
                    low[i] = Mathf.Min(low[i], Mathf.Min(-range, start[m]) - start[m]);
                    high[i] = Mathf.Max(high[i], Mathf.Max(range, start[m]) - start[m]);
                }
            }
            void Apply(int i, float by)
            {
                foreach (int m in groups[i])
                    pose.muscles[m] = Mathf.Clamp(start[m] + by, Mathf.Min(-range, start[m]), Mathf.Max(range, start[m]));
            }
            float damping = 0.01f;
            Vector3 error = goal - FromFrame(tip());

            for (int pass = 0; pass < 24 && error.sqrMagnitude > 1e-9f; pass++)
            {
                Vector3 at = goal - error;
                float size = 0f;
                for (int i = 0; i < n; i++)
                {
                    float step = change[i] + kStep > high[i] ? -kStep : kStep;
                    Apply(i, change[i] + step);
                    _rig.Try(pose);
                    columns[i] = (FromFrame(tip()) - at) / step;
                    Apply(i, change[i]);
                    size += columns[i].sqrMagnitude;
                    held[i] = false;
                }
                if (size < 1e-10f) break;

                var before = (float[])change.Clone();
                bool better = false;
                for (int attempt = 0; attempt < 5 && !better; attempt++)
                {
                    // Muscles at their end that would go past it sit this one out.
                    Vector3 x = Vector3.zero;
                    for (int round = 0; round < 3; round++)
                    {
                        x = SolveDamped(columns, held, size * damping, error);
                        bool more = false;
                        for (int i = 0; i < n; i++)
                        {
                            float d = Vector3.Dot(columns[i], x);
                            if (held[i] || !(before[i] <= low[i] && d < 0f || before[i] >= high[i] && d > 0f)) continue;
                            held[i] = more = true;
                        }
                        if (!more) break;
                    }
                    for (int i = 0; i < n; i++)
                    {
                        change[i] = held[i] ? before[i] : Mathf.Clamp(before[i] + Mathf.Clamp(Vector3.Dot(columns[i], x), -0.6f, 0.6f), low[i], high[i]);
                        Apply(i, change[i]);
                    }
                    _rig.Try(pose);
                    Vector3 left = goal - FromFrame(tip());
                    if (left.sqrMagnitude < error.sqrMagnitude - 1e-10f)
                    {
                        better = true;
                        error = left;
                        damping = Mathf.Max(1e-4f, damping * 0.3f);
                    }
                    else damping *= 6f;
                }
                if (better) continue;
                for (int i = 0; i < n; i++) Apply(i, change[i] = before[i]);
                break;
            }
            _rig.Settle(pose, hipsPosition, hipsRotation);
        }

        /// <summary>(J Jᵀ + d I)⁻¹ e, for the columns of J not held.</summary>
        private static Vector3 SolveDamped(Vector3[] j, bool[] held, float d, Vector3 e)
        {
            Vector3 r0 = new Vector3(d, 0f, 0f), r1 = new Vector3(0f, d, 0f), r2 = new Vector3(0f, 0f, d);
            for (int i = 0; i < j.Length; i++)
            {
                if (held[i]) continue;
                r0 += j[i] * j[i].x;
                r1 += j[i] * j[i].y;
                r2 += j[i] * j[i].z;
            }
            Vector3 c0 = Vector3.Cross(r1, r2), c1 = Vector3.Cross(r2, r0), c2 = Vector3.Cross(r0, r1);
            float det = Vector3.Dot(r0, c0);
            return Mathf.Abs(det) > 1e-20f ? (c0 * e.x + c1 * e.y + c2 * e.z) / det : Vector3.zero;
        }

        // ── Eyes ──

        /// <summary>Turns both eyes to a point, within their limits.</summary>
        public void Aim(PoseData pose, Vector3 target)
        {
            if (!_rig.HasEyes) return;
            foreach (int m in s_eyes) pose.muscles[m] = 0f;
            _rig.Settle(pose, _rig.Hips.position, _rig.Hips.rotation);
            for (int side = 0; side < 2; side++)
            {
                var eye = _rig[side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye];
                if (eye != null) eye.rotation = Quaternion.FromToRotation(_rig.EyeForward(side), target - eye.position) * eye.rotation;
            }
            _rig.Commit(pose, s_eyes, (m, value) => Mathf.Clamp(value, -1f, 1f));
        }

        /// <summary>Both eyes the same way: x −1 … 1 to the avatar's right, y up.</summary>
        public static void Gaze(PoseData pose, Vector2 way)
        {
            for (int side = 0; side < 2; side++)
            {
                var eye = side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye;
                foreach (int m in Humanoid.MusclesOf(eye))
                    pose.muscles[m] = Humanoid.ShortName(m) == "Down-Up" ? way.y : side == 0 ? -way.x : way.x;
            }
        }

        public static Vector2 GazeOf(PoseData pose)
        {
            var way = Vector2.zero;
            for (int side = 0; side < 2; side++)
                foreach (int m in Humanoid.MusclesOf(side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye))
                    if (Humanoid.ShortName(m) == "Down-Up") way.y += pose.muscles[m] / 2f;
                    else way.x += (side == 0 ? -1f : 1f) * pose.muscles[m] / 2f;
            return way;
        }

        /// <summary>The middle between the eyes and the way they look.</summary>
        public Ray Look()
        {
            Vector3 point = Vector3.zero, way = Vector3.zero;
            int count = 0;
            for (int side = 0; side < 2; side++)
            {
                var eye = _rig[side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye];
                if (eye == null) continue;
                point += eye.position;
                way += _rig.EyeForward(side);
                count++;
            }
            return count > 0 ? new Ray(point / count, way) : new Ray(_rig[HumanBodyBones.Head].position, Vector3.forward);
        }
    }
}
