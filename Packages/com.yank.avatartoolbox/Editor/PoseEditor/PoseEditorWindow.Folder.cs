using System;
using UnityEditor;

namespace YanK.PoseEditor
{
    // STAND-IN, to be deleted when the groups are merged, with its .meta: group W has the real DefaultFolder and ChooseDefaultFolder,
    // and the saving that goes by them. Here they only let the line in PoseViewPanel compile.
    public sealed partial class PoseEditorWindow
    {
        private const string kDefaultFolderKey = "YanK.PoseEditor.DefaultFolder";

        /// <summary>Where poses are saved, from the project's folder on ("Assets/Poses"). Empty: where the last one was. Each project has its own.</summary>
        internal static string DefaultFolder
        {
            get => EditorUserSettings.GetConfigValue(kDefaultFolderKey) ?? string.Empty;
            set => EditorUserSettings.SetConfigValue(kDefaultFolderKey, value ?? string.Empty);
        }

        /// <summary>Asks for <see cref="DefaultFolder"/>. Returns whether it changed.</summary>
        internal static bool ChooseDefaultFolder()
        {
            string path = FileUtil.GetProjectRelativePath(EditorUtility.OpenFolderPanel(PoseText.T("ypeSaveFolder", "Save Poses In"), DefaultFolder, string.Empty).Replace('\\', '/'));
            if (!AssetDatabase.IsValidFolder(path) || string.Equals(path, DefaultFolder, StringComparison.Ordinal)) return false;
            DefaultFolder = path;
            return true;
        }
    }
}
