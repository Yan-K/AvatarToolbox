using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>Loading and saving clips, and the row at the bottom.</summary>
    public sealed partial class PoseEditorWindow
    {
        private const string kFolderKey = "YanK.PoseEditor.Folder";

        [NonSerialized] private Button _saveButton;
        [NonSerialized] private VisualElement _edits, _saves;

        private void BuildFooter(VisualElement root)
        {
            Button mirror = null, reset = null;
            mirror = TextButton(T("ypeMirror", "Mirror") + " ▾", () => ShowMirrorMenu(mirror));
            reset = TextButton(T("ypeReset", "Reset") + " ▾", () => ShowResetMenu(reset));
            _edits = Box("pe-footer__edits", mirror, reset, TextButton(T("ypeGround", "Ground"), () => Actor?.Ground(), T("ypeGroundTip", "Puts the lower foot on the ground.")));
            _saveButton = TextButton(T("ypeSave", "Save"), () => Save(), T("ypeSaveTip", "Saves over the pose's clip."));
            _saveButton.AddToClassList("pe-save");
            var saveAs = new Button(() => SaveAs()) { text = T("ypeSaveAs", "Save As…") };
            saveAs.AddToClassList("pe-primary");
            _saves = Box("pe-footer__save", _saveButton, saveAs);
            root.Add(Box("pe-footer", _edits, _saves));
        }

        private void LoadClip(AnimationClip clip)
        {
            if (Actor != null && clip != null)
            {
                Actor.LoadClip(clip, 0);
                return;
            }
            if (Data != null && clip == null)
            {
                Undo.RegisterCompleteObjectUndo(_doc, "Pose Clip");
                Data.clip = null;
                Data.frame = 0;
            }
            Refresh();
        }

        private void LoadFrame(int frame)
        {
            if (Actor != null && Data.clip != null) Actor.LoadClip(Data.clip, frame, "Pose Frame");
        }

        public override void SaveChanges()
        {
            if (Save()) base.SaveChanges();
        }

        private bool HasPose => Data != null && Data.loaded;

        /// <summary>Over the pose's own clip when it is a still one, else as a new one.</summary>
        private bool Save()
        {
            if (!HasPose) return false;
            if (!PoseClip.CanOverwrite(Data.clip)) return SaveAs();
            return (Data.own || Replaces(Data.clip)) && Write(AssetDatabase.GetAssetPath(Data.clip));
        }

        private bool SaveAs()
        {
            if (!HasPose) return false;
            string from = Data.clip != null ? AssetDatabase.GetAssetPath(Data.clip) : string.Empty;
            string folder = from.StartsWith("Assets/", StringComparison.Ordinal) ? FolderOf(from) : EditorPrefs.GetString(kFolderKey, "Assets");
            if (!AssetDatabase.IsValidFolder(folder)) folder = "Assets";
            string name = Data.clip != null ? Data.clip.name : Avatar != null ? Avatar.name + " Pose" : "Pose";
            name = string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
            name = Path.GetFileNameWithoutExtension(AssetDatabase.GenerateUniqueAssetPath(folder + "/" + name + ".anim"));
            string path = EditorUtility.SaveFilePanelInProject(T("ypeSavePose", "Save Pose"), name, "anim", string.Empty, folder);
            if (string.IsNullOrEmpty(path)) return false;
            // The file dialog asked before replacing a file, but not whether an animation may go.
            var there = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            return (PoseClip.Frames(there) == 0 || Replaces(there)) && Write(path);
        }

        private static bool Replaces(AnimationClip clip)
        {
            string question = PoseClip.Frames(clip) > 0 ? T("ypeReplaceAnimation", "Replace the animation \"{0}\" with this pose?") : T("ypeReplacePose", "Replace the pose \"{0}\" with this pose?");
            return EditorUtility.DisplayDialog(kName, string.Format(question, clip.name), T("ypeReplace", "Replace"), T("ypeCancel", "Cancel"));
        }

        private static string FolderOf(string path) => Path.GetDirectoryName(path).Replace('\\', '/');

        internal bool Write(string path)
        {
            if (Actor == null) SetEditing(true);
            if (Actor == null) return false;
            var clip = PoseClip.Save(PoseClip.Write(Data.pose, Data.kept, Actor.Rig), path);
            EditorPrefs.SetString(kFolderKey, FolderOf(path));
            Data.clip = clip;
            Data.frame = 0;
            Data.own = true;
            Data.edited = false;
            _stage.Refresh();
            EditorGUIUtility.PingObject(clip);
            return true;
        }
    }
}
