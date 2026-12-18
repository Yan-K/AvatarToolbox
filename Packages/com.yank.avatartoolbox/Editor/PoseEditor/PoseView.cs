using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>What of the skeleton shows in the Scene view, and its colours; kept between sessions.</summary>
    internal static class PoseView
    {
        private const string kPrefix = "YanK.PoseEditor.";
        public static bool Skeleton { get => Get("Skeleton", true); set => Set("Skeleton", value); }
        public static bool Fingers { get => Get("Fingers", true); set => Set("Fingers", value); }
        public static bool Extras { get => Get("Extras", false); set => Set("Extras", value); }
        public static bool Limits { get => Get("Limits", false); set => Set("Limits", value); }
        public static bool Symmetry { get => Get("Symmetry", false); set => Set("Symmetry", value); }

        private static bool Get(string key, bool otherwise) => EditorPrefs.GetBool(kPrefix + key, otherwise);

        private static void Set(string key, bool value)
        {
            EditorPrefs.SetBool(kPrefix + key, value);
            SceneView.RepaintAll();
        }

        /// <summary>The character's left, right and middle, the same in the Scene view and the window.</summary>
        public static Color ColorOf(int side) =>
            side == 0 ? new Color(0.36f, 0.68f, 1f) : side == 1 ? new Color(1f, 0.47f, 0.42f) : new Color(1f, 0.83f, 0.4f);

        public static readonly Color Extra = new Color(0.55f, 0.88f, 0.58f);

        private static readonly Color[] kActors =
        {
            new Color(0.361f, 0.784f, 0.69f), new Color(0.714f, 0.565f, 0.941f), new Color(0.91f, 0.631f, 0.361f), new Color(0.898f, 0.545f, 0.706f),
        };

        /// <summary>A whole character's colour: its tab, and its handles while another one is worked on.</summary>
        public static Color ActorColor(int id) => kActors[id % kActors.Length];
    }
}
