using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>Loading and saving clips, and the line at the bottom. A new pose is named right there, without a file dialog.</summary>
    public sealed partial class PoseEditorWindow
    {
        private const string kFolderKey = "YanK.PoseEditor.Folder", kDistancesKey = "YanK.PoseEditor.Distances";

        [NonSerialized] private Button _saveButton, _saveMore, _allButton, _folderButton;
        [NonSerialized] private VisualElement _saveDot, _saves, _footMain, _footName;
        [NonSerialized] private TextField _nameField;
        /// <summary>What to do with the name being typed.</summary>
        [NonSerialized] private Action<string> _named;
        [NonSerialized] private string _unsaved;

        private VisualElement BuildFoot()
        {
            _saveButton = MakeButton(null, null, () => Save(Data), T("ypeSaveTip", "Saves over the pose's clip, a new pose beside the last one."));
            _saveButton.Add(_saveDot = Box("pe-dot"));
            _saveButton.Add(Text(T("ypeSave", "Save"), "pe-button__text"));
            _allButton = MakeButton(null, T("ypeSaveAll", "All"), () => Save(_doc.actors.Where(d => d.edited).ToArray()), T("ypeSaveAllTip", "Saves every character that has changes."));
            _saveMore = MakeButton(null, T("ypeSaveAsShort", "As…"), () => Drop(SaveMenu(), _saveMore));
            _saves = Segment(_saveButton, _saveMore, _allButton);
            _footMain = Box("pe-foot__line", _saves, Space(), BuildSend());

            _folderButton = MakeButton(null, string.Empty, ChooseFolder);
            _folderButton.AddToClassList("pe-foot__folder");
            _nameField = new TextField();
            _nameField.AddToClassList("pe-foot__name");
            _nameField.RegisterCallback<KeyDownEvent>(e =>
            {
                bool enter = e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter;
                if (!enter && e.keyCode != KeyCode.Escape) return;
                e.StopPropagation();
                if (enter) CommitName();
                else AskName(null, null);
            }, TrickleDown.TrickleDown);
            var save = MakeButton(null, T("ypeSave", "Save"), CommitName);
            save.AddToClassList("pe-primary");
            var cancel = Flat("plus", () => AskName(null, null), T("ypeCancel", "Cancel"), 11f);
            cancel.AddToClassList("pe-notice__close");
            _footName = Box("pe-foot__line", _folderButton, _nameField, save, cancel);
            _named = null;
            Show(_footName, false);
            return Box("pe-foot", _footMain, _footName);
        }

        private bool HasPose => Data != null && Data.loaded && Avatar != null && !Playing;

        private void RefreshFoot()
        {
            bool several = _doc != null && _doc.actors.Count > 1;
            _saves.SetEnabled(HasPose);
            Show(_allButton, several);
            Show(_saveDot, several);
            _saves[1].EnableInClassList("pe-segment__last", !several);
            RefreshUnsaved();
            RefreshSend();
            if (_named != null && !HasPose) AskName(null, null);
        }

        private void RefreshUnsaved()
        {
            if (_doc == null) return;
            if (Data != null) _saveDot.style.backgroundColor = PoseView.ActorColor(Data.id);
            string unsaved = string.Empty;
            foreach (var data in _doc.actors)
                if (data.edited) unsaved += data.id + ",";
            if (unsaved == _unsaved) return;
            _unsaved = unsaved;
            _allButton.SetEnabled(unsaved.Length > 0);
            if (unsaved.Length > 0) saveChangesMessage = T("ypeUnsaved", "Poses that are not saved to a clip:") + "\n" + string.Join("\n", _doc.actors.Where(d => d.edited).Select(NameOf));
        }

        // ── Loading ──

        /// <summary>It says something about a humanoid's joints.</summary>
        private static bool IsPose(AnimationClip clip)
        {
            if (clip.humanMotion) return true;
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                if (binding.type == typeof(Animator) && Humanoid.FromProperty(binding.propertyName) >= 0) return true;
            return false;
        }

        private void LoadClip(AnimationClip clip)
        {
            Say(null);
            if (clip != null && !IsPose(clip)) Say(string.Format(T("ypeNoPoseInClip", "\"{0}\" isn't a Humanoid animation."), clip.name));
            else if (Actor != null && clip != null)
            {
                _leftTwice = default;
                Actor.LoadClip(clip, 0);
                return;
            }
            else if (Data != null && clip == null)
            {
                Undo.RegisterCompleteObjectUndo(_doc, "Pose Clip");
                Data.clip = null;
                Data.frame = 0;
                Data.own = false;
            }
            _clipField.SetValueWithoutNotify(Data?.clip);
            Refresh();
        }

        private void LoadFrame(int frame)
        {
            if (Actor != null && Data.clip != null) Actor.LoadClip(Data.clip, frame, "Pose Frame");
        }

        // ── Saving ──

        /// <summary>The window is being closed: no time to type a name there, so a new pose asks with a file dialog.</summary>
        public override void SaveChanges()
        {
            var edited = _doc.actors.Where(d => d.edited).ToList();
            var over = OwnFiles(edited, out var fresh);
            if (!MayReplace(over) || over.Count > 0 && !Write(over, Distances)) return;
            foreach (var data in fresh)
                if (!SaveAs(data)) return;
            if (!_doc.Edited) base.SaveChanges();
        }

        public override void DiscardChanges()
        {
            _autosave.Discard();
            base.DiscardChanges();
        }

        /// <summary>
        /// Saves characters' poses, each over its own still clip; those without one get a name first. <paramref name="then"/>
        /// comes once all are saved, not when the user changed their mind.
        /// </summary>
        private void Save(params PoseActorData[] characters) => Save(characters, Distances, null);

        private void Save(IReadOnlyList<PoseActorData> characters, bool distances, Action then)
        {
            Say(null);
            var over = OwnFiles(characters, out var fresh, then != null);
            if (!MayReplace(over)) return;
            if (fresh.Count == 0)
            {
                if (Write(over, distances)) then?.Invoke();
                return;
            }
            // Undo puts other objects in their places while the name is typed.
            var ids = fresh.Select(d => d.id).ToArray();
            AskName(Suggest(fresh), name =>
            {
                string folder = Folder;
                var files = new List<(int id, string path)>();
                for (int i = 0; i < ids.Length; i++) files.Add((ids[i], folder + "/" + (ids.Length == 1 ? name : name + " " + Letter(i)) + ".anim"));
                if (!MayReplace(files.Where(f => AssetDatabase.LoadAssetAtPath<AnimationClip>(f.path) != null).ToList(), true) || !Write(over.Concat(files).ToList(), distances)) return false;
                then?.Invoke();
                return true;
            });
        }

        private static string Letter(int i) => i < 26 ? ((char)('A' + i)).ToString() : (i + 1).ToString();

        /// <summary>The clips that can be saved over, one for each character; the others need a new one. <paramref name="send"/>: to be sent, so one with the distances in it stays as it is.</summary>
        private static List<(int id, string path)> OwnFiles(IReadOnlyList<PoseActorData> characters, out List<PoseActorData> fresh, bool send = false)
        {
            var over = new List<(int id, string path)>();
            fresh = new List<PoseActorData>();
            foreach (var data in characters)
            {
                if (data == null || !data.loaded) continue;
                string path = PoseClip.CanOverwrite(data.clip) && !(send && data.apart) ? AssetDatabase.GetAssetPath(data.clip) : null;
                // Two that started from the same clip can't both have it.
                if (path == null || over.Exists(o => o.path == path)) fresh.Add(data);
                else over.Add((data.id, path));
            }
            return over;
        }

        /// <summary>Asks once about all clips that weren't saved from here.</summary>
        private bool MayReplace(IReadOnlyList<(int id, string path)> files, bool all = false)
        {
            var clips = files.Where(f => all || !_doc.Find(f.id).own).Select(f => AssetDatabase.LoadAssetAtPath<AnimationClip>(f.path)).ToList();
            if (clips.Count == 0) return true;
            string question = clips.Count > 1 ? T("ypeReplacePoses", "Replace these clips?") + "\n\n" + string.Join("\n", clips.Select(c => c.name))
                : string.Format(PoseClip.Frames(clips[0]) > 0 ? T("ypeReplaceAnimation", "Replace the animation \"{0}\" with this pose?") : T("ypeReplacePose", "Replace the pose \"{0}\" with this pose?"), clips[0].name);
            return EditorUtility.DisplayDialog(kName, question, T("ypeReplace", "Replace"), T("ypeCancel", "Cancel"));
        }

        private bool SaveAs(PoseActorData data) => AskFile(data, null, out var file) && Write(new List<(int id, string path)> { file }, Distances);

        /// <summary>Asks for a file with a dialog. <paramref name="parts"/>: what of the pose it is for, or null.</summary>
        private bool AskFile(PoseActorData data, string parts, out (int id, string path) file)
        {
            file = default;
            if (data == null || !data.loaded) return false;
            string from = data.clip != null ? AssetDatabase.GetAssetPath(data.clip) : string.Empty;
            string folder = from.StartsWith("Assets/", StringComparison.Ordinal) ? FolderOf(from) : Folder;
            file = (data.id, EditorUtility.SaveFilePanelInProject(T("ypeSavePose", "Save Pose"), Suggest(new[] { data }, folder, parts), "anim", string.Empty, folder));
            // The file dialog asked before replacing a file, but not whether an animation may go.
            return !string.IsNullOrEmpty(file.path) && (PoseClip.Frames(AssetDatabase.LoadAssetAtPath<AnimationClip>(file.path)) == 0 || MayReplace(new[] { file }, true));
        }

        private static string FolderOf(string path) => Path.GetDirectoryName(path).Replace('\\', '/');

        /// <summary>Where a pose was saved last.</summary>
        private static string Folder
        {
            get
            {
                string folder = EditorPrefs.GetString(kFolderKey, "Assets");
                return AssetDatabase.IsValidFolder(folder) ? folder : "Assets";
            }
            set => EditorPrefs.SetString(kFolderKey, value);
        }

        private bool Write(List<(int id, string path)> files, bool distances)
        {
            Say(null);
            // The bones are needed, which are only there while Edit is on.
            bool borrowed = _stage == null;
            if (borrowed) StartStage();
            var missing = files.Where(f => _stage?.Find(f.id) == null).Select(f => NameOf(_doc.Find(f.id))).ToList();
            foreach (var (id, path) in files)
            {
                if (!(_stage?.Find(id) is PoseActor actor)) continue;
                var clip = _stage.Save(actor, path, distances);
                Folder = FolderOf(path);
                if (files.Count == 1) EditorGUIUtility.PingObject(clip);
            }
            _stage?.Refresh();
            if (borrowed)
            {
                EndStage();
                RefreshState();
                _autosave.Touch();
            }
            if (missing.Count > 0) Say(string.Format(T("ypeNotSaved", "Not saved: {0}"), string.Join(", ", missing)));
            return missing.Count == 0;
        }

        // ── A name for a new pose ──

        /// <summary>A name that is free in the folder: the clip's, or the avatar's.</summary>
        private string Suggest(IReadOnlyList<PoseActorData> characters, string folder = null, string parts = null)
        {
            folder = folder ?? Folder;
            string name = characters.Count > 1 ? "Pose" : characters[0].clip != null ? characters[0].clip.name : characters[0].animator != null ? characters[0].animator.name + " Pose" : "Pose";
            name = Clean(parts == null ? name : name + " " + parts);
            string last = characters.Count > 1 ? " " + Letter(0) : string.Empty, free = name;
            for (int i = 1; File.Exists(folder + "/" + free + last + ".anim"); i++) free = name + " " + i;
            return free;
        }

        private static string Clean(string name) => string.Join("_", (name ?? string.Empty).Split(Path.GetInvalidFileNameChars())).Trim();

        /// <summary>Turns the line at the bottom into a field for a name; null closes it again. <paramref name="named"/> tells whether it took the name.</summary>
        private void AskName(string suggested, Func<string, bool> named)
        {
            _named = named == null ? (Action<string>)null : name =>
            {
                if (named(name)) AskName(null, null);
            };
            Show(_footMain, named == null);
            Show(_footName, named != null);
            if (named == null) return;
            ShowFolder();
            _nameField.SetValueWithoutNotify(suggested);
            // Once it is laid out.
            _nameField.schedule.Execute(() =>
            {
                _nameField.Focus();
                _nameField.SelectAll();
            });
        }

        private void CommitName()
        {
            string name = Clean(_nameField.value);
            if (name.Length > 0) _named?.Invoke(name);
        }

        private void ShowFolder()
        {
            _folderButton.Q<Label>().text = Path.GetFileName(Folder) + "/";
            _folderButton.tooltip = Folder;
        }

        private void ChooseFolder()
        {
            string path = EditorUtility.OpenFolderPanel(T("ypeSaveFolder", "Save Poses In"), Folder, string.Empty);
            if (string.IsNullOrEmpty(path)) return;
            path = FileUtil.GetProjectRelativePath(path.Replace('\\', '/'));
            if (AssetDatabase.IsValidFolder(path)) Folder = path;
            else Say(T("ypeFolderOutside", "Choose a folder inside this project."));
            ShowFolder();
        }
    }
}
