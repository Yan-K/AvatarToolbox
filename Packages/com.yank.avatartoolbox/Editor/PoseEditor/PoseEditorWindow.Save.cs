using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>Other ways to keep a pose: the menu beside Save, and onto the avatar in the scene.</summary>
    public sealed partial class PoseEditorWindow
    {
        /// <summary>The user's choice: clips get the distance between characters whose avatars stand apart.</summary>
        private static bool Distances
        {
            get => EditorPrefs.GetBool(kDistancesKey, false);
            set => EditorPrefs.SetBool(kDistancesKey, value);
        }

        private GenericMenu SaveMenu()
        {
            var menu = new GenericMenu();
            // It also opens without a pose, for those a crash left.
            bool posing = HasPose && Actor != null && !Comparing;
            if (_allButton.ClassListContains("pe-hidden") && _doc.actors.Count > 1)
            {
                Add(menu, Item(T("ypeSaveAllItem", "Save All")), () => Save(_doc.actors.Where(d => d.edited).ToArray()), HasPose && _doc.Edited);
                menu.AddSeparator(string.Empty);
            }

            string only = T("ypeSaveParts", "Save Only") + "/", chosen = T("ypeSelectedBones", "Selected");
            Add(menu, Item(only, chosen), () => SaveParts(_stage?.SelectedParts, chosen), posing && _stage.Primary != PoseStage.Nothing && !_stage.SelectedParts.IsEmpty);
            menu.AddSeparator(only);
            foreach (var (name, parts) in Parts)
                Add(menu, Item(only, name), () => SaveParts(PoseMask.Of(parts), name), posing && (parts != BodyPart.Extras || Actor.Pose.extras.Count > 0));

            if (_doc.actors.Count > 1)
            {
                menu.AddSeparator(string.Empty);
                // Without Edit nobody knows yet whether the avatars stand apart.
                Add(menu, Item(T("ypeSaveDistances", "Include Distance Between Characters")), () => Distances = !Distances, _stage == null || _stage.HasDistances, Distances);
            }
            if (PoseAutosave.Kept is PoseAutosave.LeftOver left)
            {
                menu.AddSeparator(string.Empty);
                Add(menu, Item(string.Empty, string.Format(T("ypeRestoreLeft", "Restore Unsaved Poses ({0})"), TimeOf(left))), RestoreLeft);
            }
            return menu;
        }

        /// <summary>Asks for a name for some parts of the pose, <paramref name="name"/> being what they are called. The character's own clip stays the one it was.</summary>
        private void SaveParts(PoseMask parts, string name)
        {
            if (parts == null || Actor == null) return;
            Say(null);
            int id = Data.id;
            string folder = FolderFor(Data);
            AskName(Suggest(new[] { Data }, folder, name), typed => MayTake(new[] { (id, PathOf(typed)) }) && WriteParts(PathOf(typed), parts, id), folder);
        }

        /// <summary>Of the character with an id; without one of that worked on.</summary>
        private bool WriteParts(string path, PoseMask parts, int id = -1)
        {
            Say(null);
            // Edit may have been switched off while the name was typed.
            bool borrowed = _stage == null;
            if (borrowed) StartStage();
            var actor = id < 0 ? Actor : _stage?.Find(id);
            var clip = actor != null ? _stage.SaveParts(actor, path, parts, Distances) : null;
            if (borrowed)
            {
                EndStage();
                RefreshState();
            }
            if (clip == null)
            {
                Say(string.Format(T("ypeNotSaved", "Not saved: {0}"), Path.GetFileNameWithoutExtension(path)));
                return false;
            }
            Folder = FolderOf(path);
            EditorGUIUtility.PingObject(clip);
            // It may have gone over a clip that a character has.
            Refresh();
            return true;
        }

        // ── Onto the avatar ──

        /// <summary>For whom, with several.</summary>
        private GenericMenu ApplyMenu()
        {
            var menu = new GenericMenu();
            bool posing = Actor != null && !Comparing;
            Add(menu, Item(string.Empty, NameOf(Data)), () => ApplyToScene(Actor), posing);
            Add(menu, Item(T("ypeSendAll", "All Characters")), () => ApplyToScene(_stage?.Actors.ToArray()), posing);
            return menu;
        }

        /// <summary>Only when the user asks for it: this changes their scene. Nothing looks different after it, so it is said.</summary>
        private void ApplyToScene(params PoseActor[] actors)
        {
            if (_stage == null || actors == null || Comparing || Dragging) return;
            _stage.ApplyToScene(actors);
            ShowNotification(new GUIContent(T("ypeApplied", "Applied to the Scene")), 1d);
        }
    }
}
