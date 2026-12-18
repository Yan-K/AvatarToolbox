using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The parts of a body that can be mixed, copied and reset by themselves. Put together with |; the last ones are such sets.</summary>
    [Flags]
    internal enum BodyPart : uint
    {
        None = 0,
        Neck = 1u << 0,
        Head = 1u << 1,
        Eyes = 1u << 2,
        Jaw = 1u << 3,
        Spine = 1u << 4,
        Chest = 1u << 5,
        UpperChest = 1u << 6,
        HipsPosition = 1u << 7,
        HipsRotation = 1u << 8,
        LeftShoulder = 1u << 9,
        LeftArm = 1u << 10,
        LeftHand = 1u << 11,
        RightShoulder = 1u << 12,
        RightArm = 1u << 13,
        RightHand = 1u << 14,
        LeftThumb = 1u << 15,
        LeftIndex = 1u << 16,
        LeftMiddle = 1u << 17,
        LeftRing = 1u << 18,
        LeftLittle = 1u << 19,
        RightThumb = 1u << 20,
        RightIndex = 1u << 21,
        RightMiddle = 1u << 22,
        RightRing = 1u << 23,
        RightLittle = 1u << 24,
        LeftLeg = 1u << 25,
        LeftFoot = 1u << 26,
        LeftToes = 1u << 27,
        RightLeg = 1u << 28,
        RightFoot = 1u << 29,
        RightToes = 1u << 30,
        /// <summary>All bones that are no humanoid ones: hair, ears, tail. A single one goes by its path.</summary>
        Extras = 1u << 31,

        WholeHead = Neck | Head | Eyes | Jaw,
        Torso = Spine | Chest | UpperChest,
        Hips = HipsPosition | HipsRotation,
        WholeLeftArm = LeftShoulder | LeftArm | LeftHand,
        WholeRightArm = RightShoulder | RightArm | RightHand,
        LeftFingers = LeftThumb | LeftIndex | LeftMiddle | LeftRing | LeftLittle,
        RightFingers = RightThumb | RightIndex | RightMiddle | RightRing | RightLittle,
        WholeLeftLeg = LeftLeg | LeftFoot | LeftToes,
        WholeRightLeg = RightLeg | RightFoot | RightToes,
        All = uint.MaxValue,
    }

    /// <summary>
    /// How much of a pose something is about, per part: 0 not at all, 1 wholly. Kept per muscle, so it can also stand for
    /// single bones, for a slider of the hands, or for what a clip has curves of.
    /// </summary>
    [Serializable]
    internal sealed class PoseMask
    {
        [Serializable]
        private struct Own
        {
            public string path;
            public float strength;
        }

        // Nothing here may ask Unity about muscles: it is also made while Unity loads the document.
        [SerializeField] private float[] _muscles = new float[Humanoid.MuscleCount];
        [SerializeField] private float _hipsPosition, _hipsRotation, _extras;
        /// <summary>Extra bones with a strength of their own; the others have <see cref="_extras"/>.</summary>
        [SerializeField] private List<Own> _own = new List<Own>();

        // ── Making one ──

        public static PoseMask Of(BodyPart parts)
        {
            var mask = new PoseMask();
            mask.Set(parts, 1f);
            return mask;
        }

        public static PoseMask All => Of(BodyPart.All);

        /// <summary>Joints of a character by their links' indices, as the selection has them; <see cref="PoseStage.EyeTarget"/> stands for the eyes.</summary>
        public static PoseMask Of(PoseActor actor, IReadOnlyList<int> links)
        {
            var mask = new PoseMask();
            for (int i = 0; i < links.Count; i++)
            {
                if (links[i] == PoseStage.EyeTarget) mask.Set(BodyPart.Eyes, 1f);
                else if (links[i] >= 0 && links[i] < actor.Rig.Links.Count) mask.Set(actor.Rig.Links[links[i]], 1f);
            }
            return mask;
        }

        /// <summary>What some of the hands' sliders move.</summary>
        public static PoseMask Of(HandPart part)
        {
            var mask = new PoseMask();
            for (int side = 0; side < 2; side++)
            {
                if (side != part.Side && !part.Both) continue;
                foreach (var slider in part.Sliders)
                {
                    if (slider == HandSlider.ThumbSpread) mask._muscles[Humanoid.FingerMuscle(side, 0, 3)] = 1f;
                    else if (slider == HandSlider.Spread)
                        for (int finger = 1; finger < 5; finger++) mask._muscles[Humanoid.FingerMuscle(side, finger, 3)] = 1f;
                    else
                        for (int joint = 0; joint < 3; joint++) mask._muscles[Humanoid.FingerMuscle(side, (int)slider, joint)] = 1f;
                }
            }
            return mask;
        }

        /// <summary>The coarse parts of the first window.</summary>
        public static PoseMask Of(Region region)
        {
            switch (region)
            {
                case Region.Torso: return Of(BodyPart.Torso | BodyPart.Neck | BodyPart.Head | BodyPart.Jaw);
                case Region.Arms: return Of(BodyPart.WholeLeftArm | BodyPart.WholeRightArm);
                case Region.Hands: return Of(BodyPart.LeftFingers | BodyPart.RightFingers);
                case Region.Legs: return Of(BodyPart.WholeLeftLeg | BodyPart.WholeRightLeg);
                case Region.Eyes: return Of(BodyPart.Eyes);
            }
            return All;
        }

        // ── Reading ──

        public float this[int muscle]
        {
            get => _muscles[muscle];
            set => _muscles[muscle] = value;
        }

        public float HipsPosition { get => _hipsPosition; set => _hipsPosition = value; }
        public float HipsRotation { get => _hipsRotation; set => _hipsRotation = value; }
        /// <summary>Of all extra bones that have none of their own.</summary>
        public float Extras => _extras;

        /// <summary>Of the bone that is no humanoid one, at a path under the avatar.</summary>
        public float Extra(string path)
        {
            int at = IndexOf(path);
            return at >= 0 ? _own[at].strength : _extras;
        }

        /// <summary>The strength of one or more parts; where they differ the highest.</summary>
        public float Get(BodyPart parts)
        {
            float most = 0f;
            for (int m = 0; m < _muscles.Length; m++)
                if ((Parts.OfMuscle[m] & parts) != 0) most = Mathf.Max(most, _muscles[m]);
            if ((parts & BodyPart.HipsPosition) != 0) most = Mathf.Max(most, _hipsPosition);
            if ((parts & BodyPart.HipsRotation) != 0) most = Mathf.Max(most, _hipsRotation);
            if ((parts & BodyPart.Extras) == 0) return most;
            foreach (var own in _own) most = Mathf.Max(most, own.strength);
            return Mathf.Max(most, _extras);
        }

        public float Get(HumanBodyBones bone)
        {
            if (bone == HumanBodyBones.Hips) return Mathf.Max(_hipsPosition, _hipsRotation);
            float most = 0f;
            for (int m = 0; m < _muscles.Length; m++)
                if (Parts.BoneOf[m] == bone) most = Mathf.Max(most, _muscles[m]);
            return most;
        }

        /// <summary>The strength of every bone it is about, the way the body map takes them.</summary>
        public void Amounts(Dictionary<HumanBodyBones, float> into)
        {
            into.Clear();
            for (int b = 0; b < Humanoid.BoneCount; b++)
            {
                float strength = Get((HumanBodyBones)b);
                if (strength != 0f) into[(HumanBodyBones)b] = strength;
            }
        }

        public bool IsEmpty
        {
            get
            {
                foreach (float strength in _muscles)
                    if (strength != 0f) return false;
                foreach (var own in _own)
                    if (own.strength != 0f) return false;
                return _hipsPosition == 0f && _hipsRotation == 0f && _extras == 0f;
            }
        }

        /// <summary>It is about all of the body, whatever the strength. The extra bones don't count.</summary>
        public bool IsWhole => _hipsPosition != 0f && _hipsRotation != 0f && Array.IndexOf(_muscles, 0f) < 0;

        /// <summary>The arms and legs it is about, as bits (limb 0 … 3). Fingers, collarbones and toes count for theirs.</summary>
        public int Limbs
        {
            get
            {
                int limbs = 0;
                for (int m = 0; m < _muscles.Length; m++)
                    if (_muscles[m] != 0f) limbs |= Parts.AllLimbs[m];
                return limbs;
            }
        }

        /// <summary>The side all of it is on: 0 left, 1 right; −1 on both or in the middle.</summary>
        public int Side
        {
            get
            {
                int sides = 0;
                for (int m = 0; m < _muscles.Length; m++)
                    if (_muscles[m] != 0f && Humanoid.SideOf(m) >= 0) sides |= 1 << Humanoid.SideOf(m);
                return sides == 1 ? 0 : sides == 2 ? 1 : -1;
            }
        }

        public bool Overlaps(PoseMask other)
        {
            for (int m = 0; m < _muscles.Length; m++)
                if (_muscles[m] != 0f && other._muscles[m] != 0f) return true;
            if (_hipsPosition != 0f && other._hipsPosition != 0f || _hipsRotation != 0f && other._hipsRotation != 0f || _extras != 0f && other._extras != 0f) return true;
            foreach (var own in _own)
                if (own.strength != 0f && other.Extra(own.path) != 0f) return true;
            foreach (var own in other._own)
                if (own.strength != 0f && Extra(own.path) != 0f) return true;
            return false;
        }

        // ── Changing ──

        public void Set(BodyPart parts, float strength)
        {
            for (int m = 0; m < _muscles.Length; m++)
                if ((Parts.OfMuscle[m] & parts) != 0) _muscles[m] = strength;
            if ((parts & BodyPart.HipsPosition) != 0) _hipsPosition = strength;
            if ((parts & BodyPart.HipsRotation) != 0) _hipsRotation = strength;
            if ((parts & BodyPart.Extras) == 0) return;
            _own.Clear();
            _extras = strength;
        }

        public void Set(HumanBodyBones bone, float strength)
        {
            if (bone == HumanBodyBones.Hips) _hipsPosition = _hipsRotation = strength;
            for (int m = 0; m < _muscles.Length; m++)
                if (Parts.BoneOf[m] == bone) _muscles[m] = strength;
        }

        public void Set(Link link, float strength)
        {
            if (link.IsHuman) Set(link.Bone, strength);
            else SetExtra(link.Path, strength);
        }

        /// <summary>A bone that is no humanoid one, by its path under the avatar.</summary>
        public void SetExtra(string path, float strength)
        {
            var own = new Own { path = path, strength = strength };
            int at = IndexOf(path);
            if (at >= 0) _own[at] = own;
            else _own.Add(own);
        }

        /// <summary>Gives all that another mask is about this strength, and leaves the rest.</summary>
        public void Set(PoseMask parts, float strength)
        {
            for (int m = 0; m < _muscles.Length; m++)
                if (parts._muscles[m] != 0f) _muscles[m] = strength;
            if (parts._hipsPosition != 0f) _hipsPosition = strength;
            if (parts._hipsRotation != 0f) _hipsRotation = strength;
            if (parts._extras != 0f)
            {
                _own.Clear();
                _extras = strength;
            }
            foreach (var own in parts._own)
                if (own.strength != 0f) SetExtra(own.path, strength);
        }

        public void Clear() => Set(BodyPart.All, 0f);

        public void CopyFrom(PoseMask other)
        {
            Array.Copy(other._muscles, _muscles, _muscles.Length);
            _hipsPosition = other._hipsPosition;
            _hipsRotation = other._hipsRotation;
            _extras = other._extras;
            _own.Clear();
            _own.AddRange(other._own);
        }

        public PoseMask Clone()
        {
            var copy = new PoseMask();
            copy.CopyFrom(this);
            return copy;
        }

        /// <summary>Left ↔ right, as <see cref="PoseData.Mirror"/> does with the pose; the extra bones by the rig's pairs.</summary>
        public void Mirror(PoseRig rig)
        {
            for (int m = 0; m < _muscles.Length; m++)
            {
                int partner = Humanoid.Partner(m);
                if (partner > m) (_muscles[m], _muscles[partner]) = (_muscles[partner], _muscles[m]);
            }
            var from = _own.ToArray();
            _own.Clear();
            foreach (var own in from) SetExtra(rig.Find(own.path) is Link link && rig.PartnerOf(link) is Link partner ? partner.Path : own.path, own.strength);
        }

        /// <summary>Whether it came whole out of a text (the clipboard).</summary>
        public bool IsValid
        {
            get
            {
                if (_muscles == null || _muscles.Length != Humanoid.MuscleCount || _own == null || !Is(_hipsPosition) || !Is(_hipsRotation) || !Is(_extras)) return false;
                foreach (float strength in _muscles)
                    if (!Is(strength)) return false;
                foreach (var own in _own)
                    if (string.IsNullOrEmpty(own.path) || !Is(own.strength)) return false;
                return true;
            }
        }

        private static bool Is(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private int IndexOf(string path)
        {
            for (int i = 0; i < _own.Count; i++)
                if (_own[i].path == path) return i;
            return -1;
        }

        // ── What belongs to what ──

        public static BodyPart PartOf(HumanBodyBones bone)
        {
            switch (bone)
            {
                case HumanBodyBones.Hips: return BodyPart.Hips;
                case HumanBodyBones.Spine: return BodyPart.Spine;
                case HumanBodyBones.Chest: return BodyPart.Chest;
                case HumanBodyBones.UpperChest: return BodyPart.UpperChest;
                case HumanBodyBones.Neck: return BodyPart.Neck;
                case HumanBodyBones.Head: return BodyPart.Head;
                case HumanBodyBones.Jaw: return BodyPart.Jaw;
                case HumanBodyBones.LeftEye:
                case HumanBodyBones.RightEye: return BodyPart.Eyes;
                case HumanBodyBones.LeftShoulder: return BodyPart.LeftShoulder;
                case HumanBodyBones.RightShoulder: return BodyPart.RightShoulder;
                case HumanBodyBones.LeftHand: return BodyPart.LeftHand;
                case HumanBodyBones.RightHand: return BodyPart.RightHand;
                case HumanBodyBones.LeftFoot: return BodyPart.LeftFoot;
                case HumanBodyBones.RightFoot: return BodyPart.RightFoot;
                case HumanBodyBones.LeftToes: return BodyPart.LeftToes;
                case HumanBodyBones.RightToes: return BodyPart.RightToes;
                case HumanBodyBones.LastBone: return BodyPart.Extras;
            }
            if (Humanoid.IsFinger(bone)) return (BodyPart)((uint)BodyPart.LeftThumb << ((int)bone - (int)HumanBodyBones.LeftThumbProximal) / 3);
            int limb = Humanoid.LimbOf(bone);
            return limb == 0 ? BodyPart.LeftArm : limb == 1 ? BodyPart.RightArm : limb == 2 ? BodyPart.LeftLeg : BodyPart.RightLeg;
        }

        /// <summary>A single part's name, for the user to read. The names of the sets are the window's.</summary>
        public static string Label(BodyPart part) => PoseText.T("ypePart" + part, ObjectNames.NicifyVariableName(part.ToString()));

        /// <summary>Looked up once, and not before something asks (see the fields above).</summary>
        internal static class Parts
        {
            public static readonly BodyPart[] OfMuscle = new BodyPart[Humanoid.MuscleCount];
            public static readonly HumanBodyBones[] BoneOf = new HumanBodyBones[Humanoid.MuscleCount];
            /// <summary>Limbs as bits: the one a muscle bends, on which its hand or foot hangs; with its fingers, collarbone and toes; and those it only carries along.</summary>
            public static readonly int[] Bends = new int[Humanoid.MuscleCount], AllLimbs = new int[Humanoid.MuscleCount], Carries = new int[Humanoid.MuscleCount];

            static Parts()
            {
                for (int m = 0; m < Humanoid.MuscleCount; m++)
                {
                    var bone = BoneOf[m] = Humanoid.BoneOf(m);
                    OfMuscle[m] = PartOf(bone);
                    int limb = Humanoid.LimbOf(bone);
                    bool toes = bone == HumanBodyBones.LeftToes || bone == HumanBodyBones.RightToes;
                    bool shoulder = bone == HumanBodyBones.LeftShoulder || bone == HumanBodyBones.RightShoulder;
                    if (limb >= 0 && !toes) Bends[m] = 1 << limb;
                    AllLimbs[m] = limb >= 0 ? 1 << limb : shoulder || Humanoid.IsFinger(bone) ? 1 << Humanoid.SideOf(bone) : 0;
                    Carries[m] = shoulder ? 1 << Humanoid.SideOf(bone) : (OfMuscle[m] & BodyPart.Torso) != 0 ? 3 : 0;
                }
            }
        }
    }
}
