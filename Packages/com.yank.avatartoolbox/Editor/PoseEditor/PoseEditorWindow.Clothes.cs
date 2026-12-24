using UnityEditor;
using UnityEditor.ShortcutManagement;
using UnityEngine;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The key to hold for looking at the extra bones of clothes clicked in the Scene view.</summary>
    public sealed partial class PoseEditorWindow
    {
        private const string kClothesKey = "Pose Editor/Show Only the Bones of Clicked Clothes";

        /// <summary>How it goes in the Scene view, on a line of its own; nothing when the user has taken the key away.</summary>
        internal static string ClothesTip => KeyOf(kClothesKey) is string key && key.Length > 0 ? "\n" + T("ypeExtraOnlyKeyTip", "In the Scene view: click the clothes while holding the key") + key : string.Empty;

        private static void HoldClothes(ShortcutStage stage)
        {
            if (Editing?._handles is PoseHandles handles) handles.PicksClothes = stage == ShortcutStage.Begin && Editing.HasScene && !Editing.Comparing;
        }

        // O (only) is free in the Scene view of 2022.3 to 6000.7.
        [ClutchShortcut(kClothesKey, typeof(SceneView), KeyCode.O)] private static void ClothesKey(ShortcutArguments arguments) => HoldClothes(arguments.stage);
        [ClutchShortcut(kClothesKey + " (Pose Editor Window)", typeof(PoseEditorWindow), KeyCode.O)] private static void ClothesWindowKey(ShortcutArguments arguments) => HoldClothes(arguments.stage);
    }
}
