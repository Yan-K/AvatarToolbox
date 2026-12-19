using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// FK and IK on the rig's copy, in the avatar's space. Every call starts from the copy standing in the pose given and
    /// leaves it standing in the result, with the hips where they were (but <see cref="MoveHips"/>).
    /// </summary>
    internal sealed partial class PoseSolver
    {
        private readonly PoseRig _rig;
        /// <summary>Keeps what is edited within the avatar's muscle limits.</summary>
        public bool Limits;
        /// <summary>The pose the edit started from: a muscle that was already past its limit may stay there.</summary>
        public PoseData From;

        private static readonly int[] s_eyes = Humanoid.Join(Humanoid.MusclesOf(HumanBodyBones.LeftEye), Humanoid.MusclesOf(HumanBodyBones.RightEye));
        private static readonly HumanBodyBones[] kTorso = { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck };

        public PoseSolver(PoseRig rig) => _rig = rig;

        private MuscleAngles _angles;
        /// <summary>How far the avatar's muscles turn its bones.</summary>
        public MuscleAngles Angles => _angles ?? (_angles = MuscleAngles.Of(_rig.Avatar));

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
            pose.muscles[muscle] = Limits ? Within(muscle, value) : value;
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

        /// <summary>
        /// Draws the elbow or knee of a free hand or foot to a point: the upper bone points there, and the hand or foot goes along
        /// only as far as the lower one needs, keeping its direction. Works on a straight limb too, which then bends.
        /// </summary>
        public void Draw(PoseData pose, Limb limb, Vector3 target)
        {
            Transform upper = _rig[limb.Upper], lower = _rig[limb.Lower], end = _rig[limb.End];
            if (upper == null || lower == null || end == null) return;
            Vector3 way = target - upper.position;
            if (way.sqrMagnitude < 1e-8f) return;
            Vector3 joint = upper.position + way.normalized * (lower.position - upper.position).magnitude, on = end.position - joint;
            // Where it is already: a straight limb would only roll to a way of no meaning.
            if ((joint - lower.position).sqrMagnitude < 1e-10f) return;
            if (on.sqrMagnitude < 1e-8f) on = end.position - lower.position;
            Reach(pose, limb, joint + on.normalized * (end.position - lower.position).magnitude, end.rotation, joint);
        }

        /// <summary>
        /// Draws the knee of a foot that stays to a point: the shin points there from the foot, and the hips go as little as the
        /// thigh needs to reach it. <paramref name="level"/>: the hips stay in the body's middle, for both legs doing the same.
        /// </summary>
        public void Crouch(PoseData pose, Limb limb, Vector3 target, bool level)
        {
            Transform upper = _rig[limb.Upper], lower = _rig[limb.Lower], end = _rig[limb.End];
            if (upper == null || lower == null || end == null) return;
            Vector3 foot = end.position, way = target - foot;
            if (way.sqrMagnitude < 1e-8f) return;
            float thigh = (lower.position - upper.position).magnitude;
            Vector3 joint = foot + way.normalized * (lower.position - foot).magnitude, root = upper.position - joint;
            Vector3 aside = level ? Vector3.Project(root, pose.bodyRotation * Vector3.right) : Vector3.zero, ahead = root - aside;
            float left = thigh * thigh - aside.sqrMagnitude;
            // Too far aside for the middle: then they leave it.
            root = left > 0f && ahead.sqrMagnitude > 1e-8f ? aside + ahead.normalized * Mathf.Sqrt(left) : root.normalized * thigh;
            MoveHips(pose, _rig.Hips.position + joint + root - upper.position, _rig.Hips.rotation);
            Reach(pose, limb, foot, end.rotation, joint);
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

        // ── Torso and shoulders: bending muscles toward a target ──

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

        private static readonly HumanBodyBones[] kShoulders = { HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder };
        private static readonly int[][][] s_shoulders = Array.ConvertAll(kShoulders, b => Array.ConvertAll(Humanoid.MusclesOf(b), m => new[] { m }));

        /// <summary>Lifts or pulls the collarbone so the upper arm's joint goes to the target.</summary>
        public void MoveShoulder(PoseData pose, int side, Vector3 target)
        {
            Transform shoulder = _rig[kShoulders[side]], arm = _rig[Humanoid.Limbs[side].Upper];
            if (shoulder != null && arm != null) Bend(pose, s_shoulders[side], shoulder.parent, () => arm.position, target, Limits ? 1f : 2f);
        }

        /// <summary>How far, at the most, a hand takes its collarbone along each way: the tangent of the angle.</summary>
        private const float kLean = 0.35f;

        /// <summary>
        /// How a hand that is at a point turns its collarbone, in the chest's space. It depends on nothing but that point:
        /// whichever way and in however many drags the hand gets there, the shoulder ends up the same.
        /// </summary>
        public Quaternion Lean(int side, Vector3 hand, float strength)
        {
            var limb = Humanoid.Limbs[side];
            Transform shoulder = _rig[kShoulders[side]], upper = _rig[limb.Upper], lower = _rig[limb.Lower], end = _rig[limb.End];
            if (shoulder == null || upper == null || lower == null || end == null) return Quaternion.identity;
            float reach = (upper.position - shoulder.position).magnitude + (lower.position - upper.position).magnitude + (end.position - lower.position).magnitude;
            Vector3 way = Vector3.ClampMagnitude(Quaternion.Inverse(shoulder.parent.rotation) * (hand - shoulder.position) / reach, 1f), rest = _rig.ShoulderWay(side);
            return Quaternion.FromToRotation(rest, rest + way * (kLean * strength));
        }

        /// <summary>Takes the collarbone along with a hand going to a point, before the arm reaches for it. <paramref name="from"/>: its <see cref="Lean"/> before.</summary>
        public void Follow(PoseData pose, int side, Vector3 hand, Quaternion from, float strength)
        {
            Transform shoulder = _rig[kShoulders[side]];
            if (shoulder == null) return;
            Quaternion chest = shoulder.parent.rotation, turn = chest * Lean(side, hand, strength) * Quaternion.Inverse(chest * from);
            Vector3 was = _rig[Humanoid.Limbs[side].Upper].position, to = shoulder.position + turn * (was - shoulder.position);
            if ((to - was).sqrMagnitude > 1e-12f) MoveShoulder(pose, side, to);
        }

        // ── Feet on the ground ──

        /// <summary>
        /// How far a foot (side 0 left, 1 right) tips from standing flat: degrees, up on its toes above 0, back on its heel below.
        /// <paramref name="across"/>: the level axis it tips around.
        /// </summary>
        public float FootRoll(int side, out Vector3 across)
        {
            Quaternion turn = _rig[Humanoid.Limbs[side + 2].End].rotation * Quaternion.Inverse(_rig.FootFlat(side));
            Vector3 way = turn * _rig.FootWay(side);
            across = Vector3.Cross(Vector3.up, way);
            // Straight up or down, only its side tells.
            if (across.sqrMagnitude < 1e-6f) across = turn * Vector3.Cross(Vector3.up, _rig.FootWay(side));
            across.Normalize();
            return Mathf.Asin(Mathf.Clamp(-way.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// Tips a foot to that many degrees on the point it stands on: the ball, where its toes then stay flat, or the heel. The
        /// leg follows.
        /// </summary>
        public void RollFoot(PoseData pose, int side, float degrees)
        {
            var limb = Humanoid.Limbs[side + 2];
            if (_rig[limb.End] == null) return;
            Transform foot = _rig[limb.End], toes = _rig[ToesOf(side)];
            float was = FootRoll(side, out Vector3 across);
            Vector3 ankle = foot.position;
            Quaternion rotation = foot.rotation, toesWere = toes != null ? Quaternion.Inverse(foot.rotation) * toes.rotation : Quaternion.identity;
            void Tip(float by, float on)
            {
                Vector3 point = on > 0f ? _rig.BallOf(side) : _rig.HeelOf(side), stays = ankle + rotation * point;
                rotation = Quaternion.AngleAxis(by, across) * rotation;
                ankle = stays - rotation * point;
            }
            // Over from the toes to the heel it stands flat in between.
            if (was > 0f != degrees > 0f)
            {
                Tip(-was, was);
                Tip(degrees, degrees);
            }
            else Tip(degrees - was, degrees);
            Reach(pose, limb, ankle, rotation);
            if (toes == null) return;

            // Up on them the toes bend back as far as the foot tips; on the way down no further than they were bent.
            Vector3 hinge = Quaternion.Inverse(_rig.FootFlat(side)) * Vector3.Cross(Vector3.up, _rig.FootWay(side));
            float more = Mathf.Max(degrees, 0f) - Mathf.Max(was, 0f);
            if (more < 0f) more = -Mathf.Min(-more, Mathf.Max(0f, -Twist(toesWere * Quaternion.Inverse(_rig.ToesFlat(side)), hinge)));
            if (Mathf.Abs(more) > 1e-3f) Rotate(pose, ToesOf(side), rotation * Quaternion.AngleAxis(-more, hinge) * toesWere);
        }

        /// <summary>Lays a foot and its toes flat, facing as it does, on the lowest point of its sole.</summary>
        public void FlattenFoot(PoseData pose, int side)
        {
            var limb = Humanoid.Limbs[side + 2];
            Transform foot = _rig[limb.End], toes = _rig[ToesOf(side)];
            if (foot == null) return;
            FootRoll(side, out Vector3 across);
            Quaternion rotation = Quaternion.AngleAxis(AngleAround(Vector3.Cross(Vector3.up, _rig.FootWay(side)), across, Vector3.up), Vector3.up) * _rig.FootFlat(side);
            Vector3 heel = foot.rotation * _rig.HeelOf(side), ball = foot.rotation * _rig.BallOf(side);
            bool onHeel = heel.y < ball.y;
            Reach(pose, limb, foot.position + (onHeel ? heel : ball) - rotation * (onHeel ? _rig.HeelOf(side) : _rig.BallOf(side)), rotation);
            if (toes != null) Rotate(pose, ToesOf(side), rotation * _rig.ToesFlat(side));
        }

        private static HumanBodyBones ToesOf(int side) => side == 0 ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes;

        /// <summary>The part of a turn that goes around an axis, in degrees.</summary>
        private static float Twist(Quaternion turn, Vector3 axis) =>
            Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(Vector3.Dot(new Vector3(turn.x, turn.y, turn.z), axis), turn.w) * Mathf.Rad2Deg);

        // ── Fingers ──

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

        private Func<int, float, float> _withinEyes;

        private static HumanBodyBones EyeOf(int side) => side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye;

        /// <summary>The muscles' own limits where those are kept, else some way past them (<see cref="MuscleAngles.RangeOfEye"/>).</summary>
        private (float low, float high) RangeOfEye(int muscle) => Limits ? (-1f, 1f) : Angles.RangeOfEye(muscle);

        private float WithinEyes(int muscle, float value)
        {
            var (low, high) = RangeOfEye(muscle);
            return Mathf.Clamp(value, low, high);
        }

        /// <summary>How far an eye can be turned, 0 left or 1 right, as <see cref="Gaze(PoseData, int, Vector2)"/> takes it.</summary>
        public (Vector2 low, Vector2 high) GazeRange(int side)
        {
            Vector2 least = new Vector2(-1f, -1f), most = new Vector2(1f, 1f);
            foreach (int m in Humanoid.MusclesOf(EyeOf(side)))
            {
                var (low, high) = RangeOfEye(m);
                if (Humanoid.ShortName(m) == "Down-Up") (least.y, most.y) = (low, high);
                else (least.x, most.x) = side == 0 ? (-high, -low) : (low, high);
            }
            return (least, most);
        }

        /// <summary>Turns both eyes to a point, as far as they go.</summary>
        public void Aim(PoseData pose, Vector3 target)
        {
            if (!_rig.HasEyes) return;
            foreach (int m in s_eyes) pose.muscles[m] = 0f;
            _rig.Settle(pose, _rig.Hips.position, _rig.Hips.rotation);
            // What is behind them they look for at their side, as high up as it is: each by itself the two could go opposite ways.
            Quaternion face = WayOf(pose, _rig[HumanBodyBones.Head]);
            Vector3 way = Quaternion.Inverse(face) * (target - Look().origin);
            bool behind = way.z < 0f;
            if (behind)
            {
                float aside = Mathf.Sqrt(way.x * way.x + way.z * way.z);
                way = face * new Vector3(way.x < 0f ? -aside : aside, way.y, 0f);
            }
            for (int side = 0; side < 2; side++)
            {
                var eye = _rig[EyeOf(side)];
                if (eye != null) eye.rotation = Quaternion.FromToRotation(_rig.EyeForward(side), behind ? way : target - eye.position) * eye.rotation;
            }
            _withinEyes = _withinEyes ?? WithinEyes;
            _rig.Commit(pose, s_eyes, _withinEyes);
        }

        /// <summary>Both eyes the same way: x to the avatar's right, y up; −1 and 1 are the avatar's own limits.</summary>
        public static void Gaze(PoseData pose, Vector2 way)
        {
            for (int side = 0; side < 2; side++) Gaze(pose, side, way);
        }

        /// <summary>One eye, 0 left or 1 right.</summary>
        public static void Gaze(PoseData pose, int side, Vector2 way)
        {
            foreach (int m in Humanoid.MusclesOf(side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye))
                pose.muscles[m] = Humanoid.ShortName(m) == "Down-Up" ? way.y : side == 0 ? -way.x : way.x;
        }

        public static Vector2 GazeOf(PoseData pose) => (GazeOf(pose, 0) + GazeOf(pose, 1)) / 2f;

        public static Vector2 GazeOf(PoseData pose, int side)
        {
            var way = Vector2.zero;
            foreach (int m in Humanoid.MusclesOf(side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye))
                if (Humanoid.ShortName(m) == "Down-Up") way.y = pose.muscles[m];
                else way.x = side == 0 ? -pose.muscles[m] : pose.muscles[m];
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
