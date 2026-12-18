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
        public static string Muscle(int muscle) => Named("ypeMuscle", Humanoid.ShortName(muscle));
        public static string Finger(int finger) => Named("ypeFinger", Humanoid.Fingers[finger]);
        public static string Hand(int shape) => Named("ypeHand", HandShapes.Names[shape]);
        public static string Of(Region region) => Named("ypeRegion", region.ToString());

        /// <summary>A name from a table: its key is the name without spaces and dashes.</summary>
        private static string Named(string prefix, string english) => T(prefix + english.Replace(" ", string.Empty).Replace("-", string.Empty), english);
    }
}
