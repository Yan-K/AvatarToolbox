using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Holds on to a document whose window is gone until it is known what became of that. While one window is maximized Unity
    /// destroys all that are docked beside it, and builds them anew from a file afterwards; another layout comes out of a file
    /// too. A window built like that asks for its document (<see cref="Take"/>). One the user has closed never does: then the
    /// document goes with the next update. A hidden asset, so it outlives script reloads and Play Mode meanwhile.
    /// </summary>
    internal sealed class PoseKeeper : ScriptableObject
    {
        [SerializeField] private PoseStageDocument _doc;
        /// <summary>The window that was maximized over the document's.</summary>
        [SerializeField] private EditorWindow _over;
        /// <summary>There was one: the document's window isn't closed, only away.</summary>
        [SerializeField] private bool _away;

        private static bool s_quitting;

        /// <summary>The window that is maximized, or null. Asks all windows, so not for every update.</summary>
        public static EditorWindow Maximized(EditorWindow except)
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if (window != null && window != except && window.maximized) return window;
            return null;
        }

        /// <summary>The document's window is being destroyed. <paramref name="over"/>: because that one was maximized; null when it was closed, or goes with the whole layout.</summary>
        public static void Keep(PoseStageDocument doc, EditorWindow over)
        {
            if (s_quitting)
            {
                // There won't be another update.
                Drop(doc);
                return;
            }
            var keeper = CreateInstance<PoseKeeper>();
            keeper.hideFlags = HideFlags.HideAndDontSave;
            (keeper._doc, keeper._over, keeper._away) = (doc, over, over != null);
        }

        /// <summary>
        /// The document of a window that comes out of a file, by the name the window has kept; null when it is gone. A window that the
        /// user opens has kept none. <paramref name="only"/>: none but that one.
        /// </summary>
        public static PoseStageDocument Take(string name, bool only)
        {
            if (string.IsNullOrEmpty(name)) return null;
            PoseKeeper found = null;
            foreach (var keeper in Resources.FindObjectsOfTypeAll<PoseKeeper>())
            {
                if (keeper._doc == null) continue;
                bool same = keeper._doc.name == name;
                // Of a layout that was saved in another session the name says nothing: its window goes on with what the last layout's had.
                if (same || !only && !keeper.IsAway) found = keeper;
                if (same) break;
            }
            if (found == null) return null;
            var doc = found._doc;
            found._doc = null;
            return doc;
        }

        /// <summary>For <see cref="EditorApplication.quitting"/>, while there is a window.</summary>
        public static void Quit() => s_quitting = true;

        private bool IsAway => _away && _over != null && _over.maximized;

        private void OnEnable()
        {
            EditorApplication.update += Tick;
            EditorApplication.quitting += OnQuit;
        }

        private void OnDisable()
        {
            EditorApplication.update -= Tick;
            EditorApplication.quitting -= OnQuit;
        }

        private void Tick()
        {
            if (s_quitting || _doc != null && IsAway) return;
            if (_doc != null) Drop(_doc);
            DestroyImmediate(this);
        }

        private void OnQuit()
        {
            s_quitting = true;
            // The poses of a window that is only away stay in the file: no one was asked about them.
            if (_doc != null && !_away) Drop(_doc);
        }

        /// <summary>The window was closed by the user, who was asked about what isn't saved.</summary>
        private static void Drop(PoseStageDocument doc)
        {
            new PoseAutosave(doc).Discard();
            Undo.ClearUndo(doc);
            DestroyImmediate(doc);
        }
    }
}
