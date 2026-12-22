using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>
    /// What avatars that were deleted while they were posed stood like before the preview: undoing that may bring them back in
    /// the pose they were deleted in. Then they are put as they stood, whether there is a preview, a stage or a window by then or
    /// not. A hidden asset, so it also outlives script reloads and Play Mode; there only while there are such avatars.
    /// </summary>
    internal sealed class PoseDeleted : ScriptableObject
    {
        [Serializable]
        internal struct Turned
        {
            public Transform at;
            public Vector3 position;
            public Quaternion rotation;
        }

        [Serializable]
        internal struct Shaped
        {
            public SkinnedMeshRenderer on;
            public int index;
            /// <summary>Before the preview, what the avatar has without it, and what was shown last (<see cref="PosePreview"/>).</summary>
            public float first, own, shown;
        }

        [Serializable]
        internal sealed class Stood
        {
            public Animator animator;
            public List<Turned> links = new List<Turned>();
            public List<Shaped> shapes = new List<Shaped>();
        }

        private static PoseDeleted s_all;
        [SerializeField] private List<Stood> _avatars = new List<Stood>();

        private void OnEnable()
        {
            s_all = this;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable() => Undo.undoRedoPerformed -= OnUndoRedo;

        /// <summary>An avatar was found to be deleted.</summary>
        public static void Keep(Stood stood)
        {
            if (s_all == null)
            {
                s_all = CreateInstance<PoseDeleted>();
                s_all.hideFlags = HideFlags.HideAndDontSave;
            }
            s_all._avatars.RemoveAll(a => a.animator == stood.animator);
            s_all._avatars.Add(stood);
        }

        /// <summary>
        /// A preview has ended, and AnimationMode gave back all that is still there. Of an avatar that only lost its Animator that is
        /// its bones: they stand as before, and what becomes of them now is the user's.
        /// </summary>
        public static void Settle()
        {
            if (s_all == null) return;
            foreach (var stood in s_all._avatars)
            {
                if (stood.animator != null) continue;
                stood.links.RemoveAll(l => l.at != null);
                stood.shapes.RemoveAll(s => s.on != null);
            }
            s_all._avatars.RemoveAll(a => a.links.Count == 0 && a.shapes.Count == 0);
            s_all.Leave();
        }

        /// <summary>The avatar is here again: it stands as before the preview. Does nothing for one that wasn't deleted.</summary>
        public static void GiveBack(Animator animator)
        {
            if (s_all == null) return;
            int at = s_all._avatars.FindIndex(a => a.animator == animator);
            if (at < 0) return;
            var stood = s_all._avatars[at];
            s_all._avatars.RemoveAt(at);
            PutBack(stood);
            s_all.Leave();
        }

        private void OnUndoRedo()
        {
            for (int i = _avatars.Count - 1; i >= 0; i--)
            {
                if (_avatars[i].animator == null) continue;
                PutBack(_avatars[i]);
                _avatars.RemoveAt(i);
            }
            Leave();
        }

        private void Leave()
        {
            if (_avatars.Count == 0) DestroyImmediate(this);
        }

        private static void PutBack(Stood stood)
        {
            // While a preview runs Unity itself keeps apart what is only shown.
            bool alone = !AnimationMode.InAnimationMode();
            foreach (var link in stood.links)
            {
                if (link.at == null || link.at.localPosition.Equals(link.position) && link.at.localRotation.Equals(link.rotation)) continue;
                link.at.localPosition = link.position;
                link.at.localRotation = link.rotation;
                if (alone) Tell(link.at);
            }
            foreach (var shape in stood.shapes)
            {
                if (!PosePreview.Has(shape.on, shape.index)) continue;
                float now = shape.on.GetBlendShapeWeight(shape.index);
                // Any other value than those two the user has given it.
                if (now == shape.own || now != shape.shown && now != shape.first) continue;
                shape.on.SetBlendShapeWeight(shape.index, shape.own);
                if (alone || shape.own != shape.first) Tell(shape.on);
            }
        }

        private static void Tell(Object changed)
        {
            EditorUtility.SetDirty(changed);
            if (PrefabUtility.IsPartOfPrefabInstance(changed)) PrefabUtility.RecordPrefabInstancePropertyModifications(changed);
        }
    }
}
