using System;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// How far each muscle of an avatar turns its bone, in degrees, from 0 to −1 and from 0 to 1: the limits set up in the avatar
    /// asset, or Unity's own where none are.
    /// </summary>
    internal sealed class MuscleAngles
    {
        private readonly float[] _down = new float[Humanoid.MuscleCount], _up = new float[Humanoid.MuscleCount];

        /// <param name="limits">The lowest and the highest angle of a muscle, as Unity has them: not above and not below 0.</param>
        public MuscleAngles(Func<int, (float min, float max)> limits)
        {
            for (int m = 0; m < Humanoid.MuscleCount; m++)
            {
                var (min, max) = limits(m);
                _down[m] = Mathf.Max(0f, -min);
                _up[m] = Mathf.Max(0f, max);
            }
        }

        public static MuscleAngles Of(Avatar avatar)
        {
            var limits = new HumanLimit?[Humanoid.BoneCount];
            string[] names = HumanTrait.BoneName;
            foreach (var bone in avatar.humanDescription.human ?? Array.Empty<HumanBone>())
            {
                int at = Array.IndexOf(names, bone.humanName);
                if (at >= 0 && at < limits.Length && !bone.limit.useDefaultValues) limits[at] = bone.limit;
            }
            var angles = new (float, float)[Humanoid.MuscleCount];
            for (int m = 0; m < angles.Length; m++) angles[m] = (HumanTrait.GetMuscleDefaultMin(m), HumanTrait.GetMuscleDefaultMax(m));
            for (int b = 0; b < limits.Length; b++)
                for (int way = 0; way < 3 && limits[b] is HumanLimit limit; way++)
                    if (HumanTrait.MuscleFromBone(b, way) is int muscle && muscle >= 0) angles[muscle] = (limit.min[way], limit.max[way]);
            return new MuscleAngles(m => angles[m]);
        }

        /// <summary>For a slider that shows <paramref name="sign"/> times the muscle: positive towards its right end.</summary>
        public NumberStyle StyleOf(int muscle, int sign) => NumberStyle.Angle(sign < 0 ? _up[muscle] : _down[muscle], sign < 0 ? _down[muscle] : _up[muscle]);
    }
}
