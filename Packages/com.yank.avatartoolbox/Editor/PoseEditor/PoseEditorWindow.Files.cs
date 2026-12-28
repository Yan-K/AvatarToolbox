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
        private const string kFolderKey = "YanK.PoseEditor.Folder", kDefaultFolderKey = "YanK.PoseEditor.DefaultFolder", kDistancesKey = "YanK.PoseEditor.Distances";

        [NonSerialized] private Button _saveButton, _allButton, _saveAs, _saveMore, _applyButton, _folderButton;
        [NonSerialized] private VisualElement _saveDot, _footMain, _footName;
        [NonSerialized] private TextField _nameField;
        /// <summary>What to do with the name being typed.</summary>
        [NonSerialized] private Action<string> _named;
        /// <summary>Where it goes: only for this one, whatever the folder it started in.</summary>
        [NonSerialized] private string _nameFolder;
        [NonSerialized] private string _unsaved;

        private VisualElement BuildFoot()
        {
            _saveButton = MakeButton(null, null, () => Save(Data), T("ypeSaveTip", "Saves over the pose's clip. A new pose goes to the default save location."));
            _saveButton.Add(_saveDot = Box("pe-dot"));
            _saveButton.Add(Text(T("ypeSave", "Save"), "pe-button__text"));
            _allButton = MakeButton(null, T("ypeSaveAll", "All"), () => Save(_doc.actors.Where(d => d.edited).ToArray()), T("ypeSaveAllTip", "Saves every character that has changes"));
            _saveAs = MakeButton(null, T("ypeSaveAs", "Save As…"), () => SaveAs(Data));
            _saveMore = MakeButton("down", null, () => Drop(SaveMenu(), _saveMore), T("ypeSaveMoreTip", "Other ways to save"), 9f);
            _saveMore.AddToClassList("pe-segment__arrow");
            _applyButton = MakeButton(null, string.Empty, () => ApplyToScene(Actor));
            OnRight(_applyButton, () =>
            {
                if (_doc.actors.Count > 1) Drop(ApplyMenu(), _applyButton);
            });
            _footMain = Box("pe-foot__line", Segment(_saveButton, _allButton, _saveAs, _saveMore), _applyButton, Space(), BuildSend());
            // The buttons are new ones, so they are told anew.
            _unsaved = null;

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

        /// <summary>There is one to save or send, and the window shows it.</summary>
        private bool HasPose => !_adding && Data != null && Data.loaded && Avatar != null && !Playing;

        private void RefreshFoot()
        {
            if (!IsBuilt) return;
            bool several = _doc != null && _doc.actors.Count > 1;
            _saveButton.SetEnabled(HasPose);
            _allButton.SetEnabled(HasPose && _doc.Edited);
            _saveAs.SetEnabled(HasPose);
            // The poses a crash left can be restored without one here.
            _saveMore.SetEnabled(HasPose || PoseAutosave.HasKept);
            _applyButton.SetEnabled(HasPose && Actor != null && !Comparing);
            _applyButton.tooltip = T("ypeApplySceneTip", "Puts the pose on the avatar in the scene, where it stays when Edit is off") + (several ? "\n" + T("ypeApplyAllTip", "Right-click: all characters") : string.Empty);
            Show(_saveDot, several);
            FitFoot();
            RefreshUnsaved();
            RefreshSend();
            if (_named != null && !HasPose) AskName(null, null);
        }

        /// <summary>In a narrow window the buttons say less, so that all of them fit down to its smallest width.</summary>
        private void FitFoot()
        {
            if (!IsBuilt) return;
            bool several = _doc != null && _doc.actors.Count > 1;
            float width = rootVisualElement.layout.width;
            bool narrow = width < (several ? 480f : 424f), tight = width < (several ? 388f : 376f);
            // Then it is in the menu.
            Show(_allButton, several && !narrow);
            _footMain.EnableInClassList("pe-foot--tight", tight);
            _applyButton.Q<Label>().text = tight ? T("ypeToScene", "To Scene") : T("ypeApplySceneShort", "Apply to Scene");
            if (!IdleMasterLink.IsHere) return;
            _sendButton.Q<Label>().text = narrow ? T("ypeSendShort", "Idle Master") : T("ypeSend", "Send to Idle Master");
            Show(_sendButton.Q<PoseIcon>(), !tight);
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
            _allButton.SetEnabled(HasPose && unsaved.Length > 0);
            if (unsaved.Length > 0) saveChangesMessage = T("ypeUnsaved", "Poses that are not saved to a clip:") + "\n" + string.Join("\n", _doc.actors.Where(d => d.edited).Select(NameOf));
        }

        // ── Loading ──

        /// <summary>The clip chosen in the field, and the character it is for, while the picker is waited for.</summary>
        [NonSerialized] private bool _picks;
        [NonSerialized] private AnimationClip _picked;
        [NonSerialized] private int _pickedFor;

        /// <summary>
        /// The field has another clip. The picker tells every one that is only looked at: that is good to see them, but on the frame of a
        /// clip that is animated each would be a change of its own, with Auto Key even keys. So there it is the one the picker is closed on;
        /// also of the clips with only some of the body, which are changes anywhere.
        /// </summary>
        private void PickClip(AnimationClip clip)
        {
            if (!IsPicking || !FollowsClip && PartIn(clip) == null)
            {
                _picks = false;
                LoadClip(clip);
                return;
            }
            (_picked, _pickedFor) = (clip, Data.id);
            if (_picks) return;
            _picks = true;
            _clipField.schedule.Execute(TakePickedClip).StartingIn(100);
        }

        private void TakePickedClip()
        {
            if (!_picks) return;
            if (IsPicking)
            {
                _clipField.schedule.Execute(TakePickedClip).StartingIn(100);
                return;
            }
            _picks = false;
            // Back at the one that is animated: as if none was chosen.
            if (_picked != null && Data?.id == _pickedFor && _picked != Actor?.Target?.Clip) LoadClip(_picked);
            else Refresh();
        }

        /// <summary>The picker was closed without choosing: nothing was put on the frame yet.</summary>
        private void DropPickedClip()
        {
            if (!_picks) return;
            _picks = false;
            Refresh();
        }

        private void LoadClip(AnimationClip clip)
        {
            Say(null);
            var part = PartIn(clip);
            if (clip != null && part == null && !PoseClip.HasPose(clip)) Say(string.Format(T("ypeNoPoseInClip", "\"{0}\" isn't a Humanoid animation"), clip.name));
            else if (part != null || FollowsClip)
            {
                // The clip stays the one that the Animation window or the Timeline is at; the pose of the other goes on its frame, as an edit.
                // So it does with only some of the body: what is saved then is all of it, which doesn't belong in a hand's file.
                if (clip != null && (part ?? PoseSource.Of(Actor, clip)) is PoseSource source) Actor.Take(source, PoseMask.All, false, "Load Pose");
                Refresh();
                return;
            }
            else if (Actor != null && clip != null)
            {
                _leftTwice = default;
                Actor.LoadClip(clip, 0);
                return;
            }
            else if (Data != null && clip == null)
            {
                Undo.RegisterCompleteObjectUndo(_doc, "Pose Clip");
                // Like a new pose: what the last one was saved to isn't its clip any more.
                Data.source = _doc.NextNumber();
                Data.writing = 0;
                Data.clip = null;
                Data.frame = 0;
                Data.own = false;
            }
            _clipField.SetValueWithoutNotify(Data?.clip);
            Refresh();
        }

        /// <summary>What every avatar has. Clips of the whole body may do without fingers, eyes and what their avatar lacks.</summary>
        private static readonly BodyPart[] s_body =
        {
            BodyPart.HipsPosition, BodyPart.HipsRotation, BodyPart.Spine, BodyPart.Head, BodyPart.LeftArm, BodyPart.LeftHand, BodyPart.RightArm, BodyPart.RightHand,
            BodyPart.LeftLeg, BodyPart.LeftFoot, BodyPart.RightLeg, BodyPart.RightFoot,
        };

        /// <summary>What a still clip has when it isn't of the whole body, such as one of a hand or of a tail (<see cref="PoseStage.SaveParts"/>); null for any other.</summary>
        private PoseSource PartIn(AnimationClip clip)
        {
            if (Actor == null || PoseClip.Frames(clip) > 0 || !(PoseSource.Of(Actor, clip) is PoseSource source)) return null;
            bool human = source.Has.Get(BodyPart.All & ~BodyPart.Extras) > 0f;
            if (human && (!PoseClip.HasPose(clip) && !PoseClip.HasHips(clip) || Array.TrueForAll(s_body, part => source.Has.Get(part) > 0f))) return null;
            // Where the hips are is told from the body's middle, which every muscle moves: those it has nothing of are as they are here.
            for (int m = 0; m < Humanoid.MuscleCount; m++)
                if (source.Has[m] == 0f) source.Pose.muscles[m] = Actor.Pose.muscles[m];
            return source;
        }

        private void LoadFrame(int frame)
        {
            if (FollowsClip) _stage.GoTo(Actor, frame);
            else if (Actor != null) Actor.LoadFrame(frame);
        }

        // ── Saving ──

        /// <summary>The window is being closed: no time to type a name there, so a new pose asks with a file dialog.</summary>
        public override void SaveChanges()
        {
            var edited = _doc.actors.Where(d => d.edited).ToList();
            var ids = edited.Select(d => d.id).ToArray();
            var over = OwnFiles(edited, out var fresh);
            if (!MayReplace(over) || over.Count > 0 && !Write(over, Distances)) return;
            foreach (var data in fresh)
                if (!AskFile(data, out var file) || !Write(new List<(int id, string path)> { file }, Distances)) return;
            // Not the others: one with a clip that was just written over only counts as unsaved since then.
            if (_doc.IsEdited(ids)) return;
            _autosave.Discard();
            base.SaveChanges();
            // Unity looks at that right away. Where something else kept the window open, it shows again what isn't saved.
            EditorApplication.delayCall += () =>
            {
                if (this == null) return;
                Refresh();
                _autosave.Touch();
            };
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
            var ends = EndingsOf(fresh);
            AskName(Suggest(fresh), name =>
            {
                // Another clip may have been loaded for one of them meanwhile: that isn't to go over the one it had.
                var same = over.Where(o => !(_doc.Find(o.id) is PoseActorData data) || data.clip == AssetDatabase.LoadAssetAtPath<AnimationClip>(o.path));
                var files = new List<(int id, string path)>();
                for (int i = 0; i < ids.Length; i++) files.Add((ids[i], PathOf(name + ends[i])));
                if (!MayTake(files) || !Write(same.Concat(files).ToList(), distances)) return false;
                then?.Invoke();
                return true;
            });
        }

        /// <summary>Into another clip than the pose has, which is the pose's from then on. Named like a new pose.</summary>
        private void SaveAs(PoseActorData data)
        {
            if (data == null || !data.loaded) return;
            Say(null);
            int id = data.id;
            string folder = FolderFor(data);
            AskName(Suggest(new[] { data }, folder), name =>
            {
                var file = new List<(int id, string path)> { (id, PathOf(name)) };
                return MayTake(file) && Write(file, Distances);
            }, folder);
        }

        /// <summary>The file for the name being typed.</summary>
        private string PathOf(string name) => _nameFolder + "/" + name + ".anim";

        /// <summary>What comes after the name in the files of several new poses: whose each one is. No two are alike, also where capitals don't count. Nothing for a single one.</summary>
        private string[] EndingsOf(IReadOnlyList<PoseActorData> characters)
        {
            var ends = new List<string>();
            foreach (var data in characters)
            {
                string end = characters.Count > 1 ? (" " + Clean(NameOf(data))).TrimEnd() : string.Empty, free = end;
                for (int i = 2; ends.Contains(free, StringComparer.OrdinalIgnoreCase); i++) free = end + " (" + i + ")";
                ends.Add(free);
            }
            return ends.ToArray();
        }

        /// <summary>The clips that can be saved over, one for each character; the others need a new one. <paramref name="send"/>: to be sent, so one with the distances in it stays as it is.</summary>
        private static List<(int id, string path)> OwnFiles(IReadOnlyList<PoseActorData> characters, out List<PoseActorData> fresh, bool send = false)
        {
            var over = new List<(int id, string path)>();
            fresh = new List<PoseActorData>();
            foreach (var data in characters)
            {
                if (data == null || !data.loaded) continue;
                // One that is being animated in the Animation window or the Timeline, so far with a single pose, isn't cut off to that.
                bool kept = data.keyed && PoseClip.IsLong(data.clip);
                string path = PoseClip.CanOverwrite(data.clip) && !kept && !(send && data.apart) ? AssetDatabase.GetAssetPath(data.clip) : null;
                // Two that started from the same clip can't both have it.
                if (path == null || over.Exists(o => o.path == path)) fresh.Add(data);
                else over.Add((data.id, path));
            }
            return over;
        }

        /// <summary>The clips that were written while the field showed another one, each with the character's id: the user has agreed to it, or given the name.</summary>
        [NonSerialized] private readonly HashSet<(int id, AnimationClip clip)> _agreed = new HashSet<(int id, AnimationClip clip)>();

        /// <summary>
        /// Asks once about all clips that weren't saved from here. While the field shows another one, that of the Animation window or
        /// the Timeline, also about those that were, until the user has agreed to it.
        /// </summary>
        private bool MayReplace(IReadOnlyList<(int id, string path)> files, bool all = false)
        {
            var clips = files.Where(f => all || Asks(f.id)).Select(f => AssetDatabase.LoadAssetAtPath<AnimationClip>(f.path)).ToList();
            if (clips.Count == 0) return true;
            string question = clips.Count > 1 ? T("ypeReplacePoses", "Replace these clips?") + "\n\n" + string.Join("\n", clips.Select(c => c.name))
                : string.Format(PoseClip.Frames(clips[0]) > 0 ? T("ypeReplaceAnimation", "Replace the animation \"{0}\" with this pose?") : T("ypeReplacePose", "Replace the pose \"{0}\" with this pose?"), clips[0].name);
            return EditorUtility.DisplayDialog(kName, question, T("ypeReplace", "Replace"), T("ypeCancel", "Cancel"));

            bool Asks(int id)
            {
                var data = _doc.Find(id);
                return !data.own || ShowsOther(id, data.clip) && !_agreed.Contains((id, data.clip));
            }
        }

        /// <summary>The field shows the clip of the Animation window or the Timeline, and it isn't this one.</summary>
        private bool ShowsOther(int id, AnimationClip clip) => _stage?.Find(id)?.Target?.Clip is AnimationClip shown && shown != null && shown != clip;

        /// <summary>Asks about those of the new files that are there already.</summary>
        private bool MayTake(IReadOnlyList<(int id, string path)> files) => MayReplace(files.Where(f => AssetDatabase.LoadAssetAtPath<AnimationClip>(f.path) != null).ToList(), true);

        /// <summary>Asks for a file with a dialog.</summary>
        private bool AskFile(PoseActorData data, out (int id, string path) file)
        {
            file = default;
            if (data == null || !data.loaded) return false;
            string folder = FolderFor(data);
            file = (data.id, EditorUtility.SaveFilePanelInProject(T("ypeSavePose", "Save Pose"), Suggest(new[] { data }, folder), "anim", string.Empty, folder));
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

        /// <summary>The user's folder for new poses in this project, such as "Assets/Poses"; empty: where one was saved last. One that is gone counts as none.</summary>
        internal static string DefaultFolder
        {
            get => EditorUserSettings.GetConfigValue(kDefaultFolderKey) is string folder && folder.Length > 0 && AssetDatabase.IsValidFolder(folder) ? folder : string.Empty;
            set => EditorUserSettings.SetConfigValue(kDefaultFolderKey, value ?? string.Empty);
        }

        /// <summary>Where a new pose goes unless the user says otherwise.</summary>
        private static string NewFolder => DefaultFolder is string folder && folder.Length > 0 ? folder : Folder;

        /// <summary>The same for another clip of a pose that has one: without a folder of the user's beside that.</summary>
        private static string FolderFor(PoseActorData data)
        {
            string from = data.clip != null && DefaultFolder.Length == 0 ? AssetDatabase.GetAssetPath(data.clip) : string.Empty;
            return from.StartsWith("Assets/", StringComparison.Ordinal) ? FolderOf(from) : NewFolder;
        }

        /// <summary>Asks for <see cref="DefaultFolder"/> with a dialog. Returns whether it is another one now.</summary>
        internal static bool ChooseDefaultFolder()
        {
            string last = DefaultFolder;
            if (!PickFolder(T("ypeDefaultFolder", "Default Save Location"), NewFolder, out string folder, out string problem))
            {
                if (problem != null) EditorUtility.DisplayDialog(kName, problem, T("ypeOk", "OK"));
                return false;
            }
            DefaultFolder = folder;
            return folder != last;
        }

        /// <summary>A folder of this project. False when the user chose none, or with a <paramref name="problem"/> one outside.</summary>
        private static bool PickFolder(string title, string from, out string folder, out string problem)
        {
            problem = null;
            folder = EditorUtility.OpenFolderPanel(title, from, string.Empty);
            if (string.IsNullOrEmpty(folder)) return false;
            folder = FileUtil.GetProjectRelativePath(folder.Replace('\\', '/'));
            if (AssetDatabase.IsValidFolder(folder)) return true;
            problem = T("ypeFolderOutside", "Choose a folder inside this project");
            return false;
        }

        private bool Write(List<(int id, string path)> files, bool distances)
        {
            Say(null);
            // The bones are needed, which are only there while Edit is on.
            bool borrowed = _stage == null;
            var missing = new List<string>();
            try
            {
                if (borrowed) StartStage();
                foreach (var (id, path) in files)
                {
                    AnimationClip clip = null;
                    // One that fails doesn't keep the others from being saved.
                    try { if (_stage?.Find(id) is PoseActor actor) clip = _stage.Save(actor, path, distances); }
                    catch (Exception e) { Debug.LogException(e); }
                    if (clip == null)
                    {
                        missing.Add(_doc.Find(id) is PoseActorData data ? NameOf(data) : T("ypeMissingAvatar", "Missing Avatar"));
                        continue;
                    }
                    if (ShowsOther(id, clip)) _agreed.Add((id, clip));
                    Folder = FolderOf(path);
                    if (files.Count == 1) EditorGUIUtility.PingObject(clip);
                }
                _stage?.Refresh();
            }
            finally
            {
                if (borrowed)
                {
                    EndStage();
                    RefreshState();
                    _autosave.Touch();
                }
            }
            if (missing.Count > 0) Say(string.Format(T("ypeNotSaved", "Not saved: {0}"), string.Join(", ", missing)));
            return missing.Count == 0;
        }

        // ── A name for a new pose ──

        /// <summary>A name that is free in the folder: the clip's, or the avatar's; for several one that is free for each of them (<see cref="EndingsOf"/>).</summary>
        private string Suggest(IReadOnlyList<PoseActorData> characters, string folder = null, string parts = null)
        {
            folder = folder ?? NewFolder;
            string name = characters.Count > 1 ? "Pose" : characters[0].clip != null ? characters[0].clip.name : characters[0].animator != null ? characters[0].animator.name + " Pose" : "Pose";
            name = Clean(parts == null ? name : name + " " + parts);
            string free = name;
            var ends = EndingsOf(characters);
            for (int i = 1; Array.Exists(ends, end => File.Exists(folder + "/" + free + end + ".anim")); i++) free = name + " " + i;
            return free;
        }

        private static string Clean(string name) => string.Join("_", (name ?? string.Empty).Split(Path.GetInvalidFileNameChars())).Trim();

        /// <summary>
        /// Turns the line at the bottom into a field for a name; null closes it again. <paramref name="named"/> tells whether it took
        /// the name, for <see cref="PathOf"/>. <paramref name="folder"/>: where it starts, if not where new poses go.
        /// </summary>
        private void AskName(string suggested, Func<string, bool> named, string folder = null)
        {
            _nameFolder = folder ?? NewFolder;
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
            _folderButton.Q<Label>().text = Path.GetFileName(_nameFolder) + "/";
            _folderButton.tooltip = _nameFolder;
        }

        private void ChooseFolder()
        {
            if (PickFolder(T("ypeSaveFolder", "Save Poses In"), _nameFolder, out string folder, out string problem)) _nameFolder = folder;
            else if (problem != null) Say(problem);
            ShowFolder();
        }
    }
}
