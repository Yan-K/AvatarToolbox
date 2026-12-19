using System;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The neck and the head going along with the eyes.</summary>
    internal sealed partial class PoseSolver
    {
        /// <summary>Degrees the eyes look aside by themselves, before the head goes along.</summary>
        internal const float EyesAlone = 15f;
        /// <summary>Beyond this many degrees the head goes back little by little: right behind, where left and right meet, it is as it was posed.</summary>
        private const float kFurthest = 120f;
        /// <summary>The neck's part of the way.</summary>
        private const float kNeck = 0.4f;

        /// <summary>The neck's and the head's muscles, in the order of <see cref="PoseData.ledNeck"/> and <see cref="PoseData.ledHead"/>.</summary>
        internal static readonly int[] LedMuscles = Array.ConvertAll(new[] { 0, 1, 2, 3, 4, 5 },
            i => HumanTrait.MuscleFromBone((int)(i < 3 ? HumanBodyBones.Neck : HumanBodyBones.Head), i % 3));

        private readonly float[] _posed = new float[LedMuscles.Length];
        private Func<int, float, float> _withinPosed;
        /// <summary>Turns from the avatar's space to the head's with all muscles at 0, where it looks straight ahead; null until it is asked for.</summary>
        private Quaternion? _upright;

        /// <summary>
        /// Turns the neck and the head toward what the eyes look at, as far as that is further aside than the eyes go by
        /// themselves, times <paramref name="strength"/>. Always worked out from how the head was posed, which the pose
        /// remembers (<see cref="PoseData.ledNeck"/>): however often it is done, and wherever the target was in between, the
        /// same comes out. With a strength of 0 the head is as it was posed.
        /// </summary>
        public void Lead(PoseData pose, Vector3 target, float strength)
        {
            Transform head = _rig[HumanBodyBones.Head];
            if (head == null) return;
            Unlead(pose);
            if (strength <= 0f) return;

            Vector3 way = WayOf(pose, head) * Vector3.forward, to = target - (_rig.HasEyes ? Look().origin : head.position);
            if (to.sqrMagnitude < 1e-8f) return;
            float angle = Vector3.Angle(way, to);
            float turn = angle <= kFurthest ? angle - EyesAlone : (kFurthest - EyesAlone) * (180f - angle) / (180f - kFurthest);
            TurnHead(pose, head, Vector3.Cross(way, to).normalized, turn * Mathf.Clamp01(strength));
        }

        /// <summary>
        /// The same for eyes that look at nothing but were turned in the head by hand: the head goes the way they do, by
        /// <paramref name="strength"/> times as much, and takes them along. Right ahead it is as it was posed.
        /// </summary>
        public void LeadFree(PoseData pose, float strength)
        {
            Transform head = _rig[HumanBodyBones.Head];
            if (head == null) return;
            Unlead(pose);
            Vector2 eyes = EyesIn(pose);
            TurnHead(pose, head, WayOf(pose, head) * new Vector3(-eyes.y, eyes.x, 0f).normalized, eyes.magnitude * Mathf.Clamp01(strength));
        }

        /// <summary>
        /// Turns both eyes to a point as <see cref="Aim"/> does, for a head that goes along as <see cref="LeadFree"/> has it: with both
        /// turned they end on the point. Worked out from how the head was posed, so the same comes out however often it is done.
        /// </summary>
        public void AimFree(PoseData pose, Vector3 target, float strength)
        {
            if (!_rig.HasEyes) return;
            Unlead(pose);
            foreach (int m in s_eyes) pose.muscles[m] = 0f;
            strength = Mathf.Clamp01(strength);
            var was = new float[s_eyes.Length];
            // Each time the eyes take their share of what is left and the head the rest. That is all of it at once, but for the limits
            // and for a head that takes the eyes nearer or farther as it turns.
            for (int round = 0; round < 40; round++)
            {
                for (int i = 0; i < was.Length; i++) was[i] = pose.muscles[s_eyes[i]];
                Aim(pose, target);
                float more = 0f;
                for (int i = 0; i < was.Length; i++)
                {
                    float by = (pose.muscles[s_eyes[i]] - was[i]) / (1f + strength);
                    pose.muscles[s_eyes[i]] = was[i] + by;
                    more = Mathf.Max(more, Mathf.Abs(by));
                }
                LeadFree(pose, strength);
                if (more < 1e-5f) break;
            }
        }

        /// <summary>The head as it was posed, without what the eyes turn it.</summary>
        public void Unlead(PoseData pose)
        {
            if (!pose.IsLed) return;
            for (int i = 0; i < LedMuscles.Length; i++)
                if (LedMuscles[i] >= 0) pose.muscles[LedMuscles[i]] -= pose.Led(i);
            pose.LetGo();
            _rig.Settle(pose, _rig.Hips.position, _rig.Hips.rotation);
        }

        /// <summary>Degrees the eyes are turned in the head, the middle of both: to the avatar's right, and up.</summary>
        private Vector2 EyesIn(PoseData pose)
        {
            var sum = Vector2.zero;
            int count = 0;
            for (int side = 0; side < 2; side++)
            {
                if (_rig[EyeOf(side)] == null) continue;
                count++;
                foreach (int m in Humanoid.MusclesOf(EyeOf(side)))
                {
                    float angle = Angles.DegreesOf(m, pose.muscles[m]);
                    if (Humanoid.ShortName(m) == "Down-Up") sum.y += angle;
                    else sum.x += side == 0 ? -angle : angle;
                }
            }
            return count > 0 ? sum / count : sum;
        }

        /// <summary>Turns the neck and the head around an axis, the neck its part of the way, and remembers how much of them that is.</summary>
        private void TurnHead(PoseData pose, Transform head, Vector3 axis, float turn)
        {
            if (turn < 1e-3f || axis == Vector3.zero) return;
            var neck = _rig[HumanBodyBones.Neck];
            for (int i = 0; i < LedMuscles.Length; i++) _posed[i] = LedMuscles[i] >= 0 ? pose.muscles[LedMuscles[i]] : 0f;
            float share = neck != null ? kNeck : 0f;
            if (neck != null) neck.rotation = Quaternion.AngleAxis(turn * share, axis) * neck.rotation;
            head.rotation = Quaternion.AngleAxis(turn * (1f - share), axis) * head.rotation;
            _withinPosed = _withinPosed ?? WithinPosed;
            _rig.Commit(pose, s_lead, _withinPosed);
            for (int i = 0; i < LedMuscles.Length; i++)
                if (LedMuscles[i] >= 0) pose.SetLed(i, pose.muscles[LedMuscles[i]] - _posed[i]);
        }

        private static readonly int[] s_lead = Array.FindAll(LedMuscles, m => m >= 0);

        /// <summary>What turns by itself stays within the limits, also when Keep Within Muscle Limits is off; but it leaves a head that was posed past them there.</summary>
        private float WithinPosed(int muscle, float value)
        {
            float was = _posed[Array.IndexOf(LedMuscles, muscle)];
            return Mathf.Clamp(value, Mathf.Min(-1f, was), Mathf.Max(1f, was));
        }

        /// <summary>How the head is turned: what is forward, right and up for the face, whichever way the bone lies.</summary>
        private Quaternion WayOf(PoseData pose, Transform head)
        {
            if (_upright == null)
            {
                _rig.Set(new PoseData());
                _upright = Quaternion.Inverse(head.rotation);
                _rig.Set(pose);
            }
            return head.rotation * _upright.Value;
        }
    }
}
