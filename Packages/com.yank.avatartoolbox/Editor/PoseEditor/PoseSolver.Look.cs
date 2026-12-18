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
        /// <summary>The way the face points, in the head's space; zero until it is asked for.</summary>
        private Vector3 _face;

        /// <summary>
        /// Turns the neck and the head toward what the eyes look at, as far as that is further aside than the eyes go by
        /// themselves, times <paramref name="strength"/>. Always worked out from how the head was posed, which the pose
        /// remembers (<see cref="PoseData.ledNeck"/>): however often it is done, and wherever the target was in between, the
        /// same comes out. With a strength of 0 the head is as it was posed.
        /// </summary>
        public void Lead(PoseData pose, Vector3 target, float strength)
        {
            Transform head = _rig[HumanBodyBones.Head], neck = _rig[HumanBodyBones.Neck];
            if (head == null) return;
            FindFace(pose, head);
            if (pose.IsLed)
            {
                for (int i = 0; i < LedMuscles.Length; i++)
                    if (LedMuscles[i] >= 0) pose.muscles[LedMuscles[i]] -= pose.Led(i);
                pose.LetGo();
                _rig.Settle(pose, _rig.Hips.position, _rig.Hips.rotation);
            }
            if (strength <= 0f) return;

            Vector3 way = head.rotation * _face, to = target - (_rig.HasEyes ? Look().origin : head.position);
            if (to.sqrMagnitude < 1e-8f) return;
            float angle = Vector3.Angle(way, to);
            float turn = angle <= kFurthest ? angle - EyesAlone : (kFurthest - EyesAlone) * (180f - angle) / (180f - kFurthest);
            turn *= Mathf.Clamp01(strength);
            Vector3 axis = Vector3.Cross(way, to).normalized;
            if (turn < 1e-3f || axis == Vector3.zero) return;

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

        /// <summary>With all muscles at 0 a head looks straight ahead.</summary>
        private void FindFace(PoseData pose, Transform head)
        {
            if (_face != Vector3.zero) return;
            _rig.Set(new PoseData());
            _face = Quaternion.Inverse(head.rotation) * Vector3.forward;
            _rig.Set(pose);
        }
    }
}
