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
        /// <summary>Degrees the eyes can be turned to the sides and up and down, past the avatar's own limits where those are narrower; and as far as a typed number takes them.</summary>
        public const float EyesAside = 40f, EyesUpright = 30f, EyesTyped = 60f;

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

        /// <summary>What a value of a muscle is in degrees.</summary>
        public float DegreesOf(int muscle, float value) => value * (value < 0f ? _down[muscle] : _up[muscle]);

        /// <summary>The values at which a muscle has turned its bone by so many degrees one way and the other, but not less than −1 and 1.</summary>
        public (float low, float high) RangeOf(int muscle, float degrees) => (-At(_down[muscle], degrees), At(_up[muscle], degrees));

        /// <summary>How far an eye's muscle goes when the limits don't count.</summary>
        public (float low, float high) RangeOfEye(int muscle) => RangeOf(muscle, Humanoid.ShortName(muscle) == "Down-Up" ? EyesUpright : EyesAside);

        /// <summary>A bone that hardly turns at 1 isn't meant to turn that way.</summary>
        private static float At(float limit, float degrees) => limit > 0.5f ? Mathf.Max(1f, degrees / limit) : 1f;

        /// <summary>For a slider that shows <paramref name="sign"/> times the muscle: positive towards its right end.</summary>
        public NumberStyle StyleOf(int muscle, int sign) => NumberStyle.Angle(sign < 0 ? _up[muscle] : _down[muscle], sign < 0 ? _down[muscle] : _up[muscle]);
    }
}
