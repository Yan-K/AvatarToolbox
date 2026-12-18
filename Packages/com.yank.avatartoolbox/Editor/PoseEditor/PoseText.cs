using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Every text the tool shows goes through here to the toolbox's language files (Resources/YATLocalization/PoseEditor),
    /// with keys that start with "ype". Undo names stay English, as in the other tools.
    /// </summary>
    internal static class PoseText
    {
        public static string T(string key, string english) => YanKLocalization.L(key, english);

        public static string Bone(HumanBodyBones bone) => T("ypeBone" + bone, Humanoid.Label(bone));
        public static string Finger(int finger) => Named("ypeFinger", Humanoid.Fingers[finger]);
        public static string Hand(int shape) => Named("ypeHand", HandShapes.Names[shape]);

        /// <summary>A name from a table: its key is the name without spaces and dashes.</summary>
        private static string Named(string prefix, string english) => T(prefix + english.Replace(" ", string.Empty).Replace("-", string.Empty), english);

        /// <summary>The two ends of a muscle's slider, and which way round it lies: −1 = the muscle's highest value is on the left.</summary>
        public static (string left, string right, int sign) EndsOf(int muscle)
        {
            string name = HumanTrait.MuscleName[muscle];
            bool Is(string end) => name.EndsWith(end, StringComparison.Ordinal);
            // As you face the avatar, like the pictures: its right is on the left.
            if (name.Contains("Twist") || name.Contains("Tilt")) return (null, null, Is("Left-Right") ? -1 : 1);
            if (Is("Left-Right")) return (T("ypeRight", "Right"), T("ypeLeft", "Left"), -1);
            if (Is("Down-Up")) return (T("ypeDown", "Down"), T("ypeUp", "Up"), 1);
            if (Is("Up-Down")) return (T("ypeDown", "Down"), T("ypeUp", "Up"), -1);
            if (Is("Front-Back")) return (T("ypeFront", "Front"), T("ypeBack", "Back"), 1);
            if (Is("In-Out")) return (T("ypeIn", "In"), T("ypeOut", "Out"), 1);
            if (Is("Close")) return (T("ypeClosed", "Closed"), T("ypeOpened", "Open"), -1);
            return (T("ypeBend", "Bend"), T("ypeExtend", "Extend"), 1);
        }

        private static Dictionary<string, Func<string>> s_pictures;

        /// <summary>The drawn controls ask in English: what they say about bones, pins and hands, in the user's language.</summary>
        public static string Picture(string english)
        {
            if (s_pictures == null)
            {
                s_pictures = new Dictionary<string, Func<string>>(StringComparer.Ordinal);
                for (int side = 0; side < 2; side++)
                    for (int finger = 0; finger < 5; finger++)
                    {
                        var part = PoseMask.PartOf(Humanoid.Finger(side, finger, 0));
                        s_pictures[(side == 0 ? "Left " : "Right ") + Humanoid.Fingers[finger]] = () => PoseMask.Label(part);
                    }
                for (int i = 0; i < HandShapes.Names.Length; i++)
                {
                    int shape = i;
                    s_pictures[HandShapes.Names[i]] = () => Hand(shape);
                }
                for (int b = 0; b < Humanoid.BoneCount; b++)
                {
                    var bone = (HumanBodyBones)b;
                    s_pictures[Humanoid.Label(bone)] = () => Bone(bone);
                }
                s_pictures["L"] = () => T("ypeL", "L");
                s_pictures["R"] = () => T("ypeR", "R");
                s_pictures["Pin Left Hand"] = () => T("ypePinLeftHand", "Pin Left Hand");
                s_pictures["Pin Right Hand"] = () => T("ypePinRightHand", "Pin Right Hand");
                s_pictures["Pin Left Foot"] = () => T("ypePinLeftFoot", "Pin Left Foot");
                s_pictures["Pin Right Foot"] = () => T("ypePinRightFoot", "Pin Right Foot");
                s_pictures["Spread"] = () => T("ypeSpread", "Spread");
                s_pictures["Thumb Spread"] = () => T("ypeThumbSpread", "Thumb Spread");
                s_pictures["Left to Right"] = () => T("ypeLeftToRight", "Left to Right");
                s_pictures["Right to Left"] = () => T("ypeRightToLeft", "Right to Left");
                s_pictures["Link Hands"] = () => T("ypeLinkHands", "Link Hands");
                s_pictures["Reset Left Hand"] = () => T("ypeResetLeftHand", "Reset Left Hand");
                s_pictures["Reset Right Hand"] = () => T("ypeResetRightHand", "Reset Right Hand");
                s_pictures["Both Eyes"] = () => T("ypeBothEyes", "Both Eyes");
            }
            return s_pictures.TryGetValue(english, out var text) ? text() : english;
        }
    }
}
