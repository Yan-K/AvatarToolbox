using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>An arm or a leg: the three bones two-bone IK bends and the muscles that turn them.</summary>
    internal sealed class Limb
    {
        public readonly int Index;
        public readonly bool Leg;
        public readonly HumanBodyBones Upper, Lower, End;
        /// <summary>The elbow's or knee's hinge: 1 straight, lower bends it.</summary>
        public readonly int Stretch;
        /// <summary>Upper and lower bone: what the hand or foot hangs on.</summary>
        public readonly int[] Reach;
        /// <summary><see cref="Reach"/> and the hand or foot.</summary>
        public readonly int[] All;
        /// <summary>The hand or foot with the lower bone's twist, which carries its roll.</summary>
        public readonly int[] Tip;

        public Limb(int index, HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones end)
        {
            Index = index;
            Leg = index >= 2;
            Upper = upper;
            Lower = lower;
            End = end;
            Stretch = HumanTrait.MuscleFromBone((int)lower, 2);
            Reach = Humanoid.Join(Humanoid.MusclesOf(upper), Humanoid.MusclesOf(lower));
            Tip = Humanoid.Join(Humanoid.MusclesOf(lower), Humanoid.MusclesOf(end));
            All = Humanoid.Join(Reach, Humanoid.MusclesOf(end));
        }
    }

    /// <summary>Muscles, bones and how the two belong together.</summary>
    internal static class Humanoid
    {
        public const int BoneCount = (int)HumanBodyBones.LastBone;
        /// <summary>HumanTrait.MuscleCount, which Unity does not answer while it makes a PoseDocument.</summary>
        public const int MuscleCount = 95;
        public static readonly string[] Fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
        public static readonly string[] RootProperties = { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
        /// <summary>The IK goals, each with T.x … T.z and Q.x … Q.w.</summary>
        public static readonly string[] Goals = { "LeftFoot", "RightFoot", "LeftHand", "RightHand" };

        private static readonly string[] s_names = HumanTrait.MuscleName;
        private static readonly string[] s_properties = new string[MuscleCount];
        private static readonly int[] s_partners = new int[MuscleCount], s_fingers = new int[40];
        private static readonly Dictionary<string, int> s_byProperty = new Dictionary<string, int>(StringComparer.Ordinal);

        static Humanoid()
        {
            for (int m = 0; m < MuscleCount; m++)
            {
                s_properties[m] = ToProperty(s_names[m]);
                s_byProperty[s_properties[m]] = m;
                s_partners[m] = Array.IndexOf(s_names, Swap(s_names[m]));
                if (s_partners[m] == m) s_partners[m] = -1;
            }
            for (int side = 0; side < 2; side++)
                for (int finger = 0; finger < 5; finger++)
                    for (int part = 0; part < 4; part++)
                        s_fingers[(side * 5 + finger) * 4 + part] = FromProperty((side == 0 ? "LeftHand." : "RightHand.") + Fingers[finger] + (part < 3 ? "." + (part + 1) + " Stretched" : ".Spread"));
        }

        public static readonly Limb[] Limbs =
        {
            new Limb(0, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            new Limb(1, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
            new Limb(2, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot),
            new Limb(3, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot),
        };

        // ── Muscles ──

        /// <summary>"Left Index 1 Stretched" is stored in clips as "LeftHand.Index.1 Stretched".</summary>
        private static string ToProperty(string muscle)
        {
            foreach (string finger in Fingers)
                foreach (string side in new[] { "Left", "Right" })
                {
                    string start = side + " " + finger + " ";
                    if (muscle.StartsWith(start, StringComparison.Ordinal)) return side + "Hand." + finger + "." + muscle.Substring(start.Length);
                }
            return muscle;
        }

        public static string Property(int muscle) => s_properties[muscle];
        public static int FromProperty(string property) => s_byProperty.TryGetValue(property, out int m) ? m : -1;

        /// <summary>The same muscle on the other side, or −1 (spine, neck, head, jaw).</summary>
        public static int Partner(int muscle) => s_partners[muscle];

        /// <summary>0 left, 1 right, −1 in the middle.</summary>
        public static int SideOf(int muscle) =>
            s_names[muscle].StartsWith("Left ", StringComparison.Ordinal) ? 0 : s_names[muscle].StartsWith("Right ", StringComparison.Ordinal) ? 1 : -1;

        /// <summary>A middle muscle that turns or leans to a side: mirrored, it changes sign.</summary>
        public static bool IsSideways(int muscle) => s_partners[muscle] < 0 && s_names[muscle].EndsWith("Left-Right", StringComparison.Ordinal);

        public static HumanBodyBones BoneOf(int muscle) => (HumanBodyBones)HumanTrait.BoneFromMuscle(muscle);

        public static int[] MusclesOf(HumanBodyBones bone)
        {
            var list = new List<int>(3);
            for (int dof = 0; dof < 3; dof++)
            {
                int m = HumanTrait.MuscleFromBone((int)bone, dof);
                if (m >= 0) list.Add(m);
            }
            return list.ToArray();
        }

        /// <summary>What a muscle does, without the bone's name: "Down-Up", "Twist", "Nod".</summary>
        public static string ShortName(int muscle)
        {
            string name = s_names[muscle];
            foreach (string word in new[] { "Twist", "Stretch", "Spread", "Nod", "Tilt", "Turn" })
                if (name.Contains(word)) return word;
            return name.Substring(name.LastIndexOf(' ') + 1);
        }

        public static int[] Join(params int[][] parts)
        {
            var list = new List<int>();
            foreach (var part in parts)
                foreach (int m in part)
                    if (!list.Contains(m)) list.Add(m);
            return list.ToArray();
        }

        // ── Bones ──

        public static string Swap(string name) =>
            name.StartsWith("Left", StringComparison.Ordinal) ? "Right" + name.Substring(4)
            : name.StartsWith("Right", StringComparison.Ordinal) ? "Left" + name.Substring(5) : name;

        public static int SideOf(HumanBodyBones bone)
        {
            string name = bone.ToString();
            return name.StartsWith("Left", StringComparison.Ordinal) ? 0 : name.StartsWith("Right", StringComparison.Ordinal) ? 1 : -1;
        }

        public static bool IsFinger(HumanBodyBones bone) => bone >= HumanBodyBones.LeftThumbProximal && bone <= HumanBodyBones.RightLittleDistal;
        public static bool IsEye(HumanBodyBones bone) => bone == HumanBodyBones.LeftEye || bone == HumanBodyBones.RightEye;

        /// <summary>Joint 0 … 2 of finger 0 … 4 (thumb first) of a hand.</summary>
        public static HumanBodyBones Finger(int side, int finger, int joint) =>
            (side == 0 ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal) + finger * 3 + joint;

        /// <summary>Muscle of a finger: part 0 … 2 bend its joints, 3 spreads it.</summary>
        public static int FingerMuscle(int side, int finger, int part) => s_fingers[(side * 5 + finger) * 4 + part];

        /// <summary>The limb a bone bends in, or −1. The toes go with their leg.</summary>
        public static int LimbOf(HumanBodyBones bone)
        {
            if (bone == HumanBodyBones.LeftToes) return 2;
            if (bone == HumanBodyBones.RightToes) return 3;
            foreach (var limb in Limbs)
                if (bone == limb.Upper || bone == limb.Lower || bone == limb.End) return limb.Index;
            return -1;
        }

        public static string Label(HumanBodyBones bone)
        {
            string name = bone.ToString();
            if (IsFinger(bone)) name = name.Replace("Proximal", "1").Replace("Intermediate", "2").Replace("Distal", "3");
            return ObjectNames.NicifyVariableName(name);
        }
    }
}
