using System;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The poses as they were loaded, to look at. Only the avatars in the scene show them: the document, what is saved or
    /// autosaved, Undo and the rigs' copies keep the edited poses all the while, so there is nothing to bring back.
    /// </summary>
    internal sealed partial class PoseStage
    {
        /// <summary>The avatars stand in their starting poses. Any change of a pose ends it (<see cref="Repaint"/>).</summary>
        public bool ShowsStart { get; private set; }

        /// <summary><see cref="ShowsStart"/> changed.</summary>
        public event Action Compared;

        /// <summary>Shows all characters as they were loaded. False while a handle is being dragged, or without a preview.</summary>
        public bool ShowStart()
        {
            if (ShowsStart) return true;
            // Not IsDragging, which goes by the Undo group: Unity starts another one for every shortcut, before it runs.
            if (!IsValid || !Preview.IsActive || _act != null && GUIUtility.hotControl != 0) return false;
            ShowsStart = true;
            foreach (var actor in _actors) InStart(actor, rig => Preview.Show(rig, actor.Data.start));
            Redraw();
            return true;
        }

        /// <summary>Back to the poses being edited.</summary>
        public void ShowPose()
        {
            if (!ShowsStart) return;
            ShowsStart = false;
            foreach (var actor in _actors) Preview.Show(actor.Rig, actor.Pose);
            Redraw();
        }

        /// <summary>Does something while a character's copy stands in its starting pose. Not during a drag, which counts on the copy.</summary>
        internal static void InStart(PoseActor actor, Action<PoseRig> look)
        {
            actor.Rig.Set(actor.Data.start);
            try
            {
                look(actor.Rig);
            }
            finally
            {
                actor.Rig.Set(actor.Pose);
            }
        }

        /// <summary>Not <see cref="Repaint"/>: no pose has changed, so nothing is to be saved or refreshed.</summary>
        private void Redraw()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
            Compared?.Invoke();
        }
    }
}
