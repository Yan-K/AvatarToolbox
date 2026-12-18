using System.Linq;
using UnityEditor;
using UnityEngine;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>The menu beside Save: other ways to keep a pose.</summary>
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
            bool posing = Actor != null && !Comparing;
            Add(menu, Item(T("ypeSaveAs", "Save As…")), () => SaveAs(Data));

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

            menu.AddSeparator(string.Empty);
            string apply = T("ypeApplyScene", "Apply Pose to Scene");
            if (_stage == null || _stage.Actors.Count < 2) Add(menu, Item(apply), () => ApplyToScene(Actor), posing);
            else
            {
                Add(menu, Item(apply + "/", NameOf(Data)), () => ApplyToScene(Actor), posing);
                Add(menu, Item(apply + "/", T("ypeSendAll", "All Characters")), () => ApplyToScene(_stage?.Actors.ToArray()), posing);
            }
            return menu;
        }

        /// <summary>Asks for a file for some parts of the pose. The character's own clip stays the one it was.</summary>
        private void SaveParts(PoseMask parts, string name)
        {
            if (parts == null || Actor == null || !AskFile(Data, name, out var file)) return;
            WriteParts(file.path, parts);
        }

        private void WriteParts(string path, PoseMask parts)
        {
            Say(null);
            var clip = Actor != null ? _stage.SaveParts(Actor, path, parts, Distances) : null;
            if (clip == null) return;
            Folder = FolderOf(path);
            EditorGUIUtility.PingObject(clip);
            // It may have gone over a clip that a character has.
            Refresh();
        }

        /// <summary>Only from the menu: this changes the user's scene. Nothing looks different after it, so it is said.</summary>
        private void ApplyToScene(params PoseActor[] actors)
        {
            if (_stage == null || actors == null || Comparing || Dragging) return;
            _stage.ApplyToScene(actors);
            ShowNotification(new GUIContent(T("ypeApplied", "Applied to the Scene")), 1d);
        }
    }
}
