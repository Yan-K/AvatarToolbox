using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The poses sent to Idle Master without being saved, all in this one file of the project: only a clip that is in the project
    /// is still there after Unity was closed, and can be what a component in a scene plays. There is one for each avatar that got
    /// one, which its next pose goes over. The file is known by its type, so it can be moved and renamed.
    /// </summary>
    internal sealed class PoseSent : ScriptableObject
    {
        private const string kFolder = "Assets/Yan-K/Pose Editor", kFile = "Sent Poses.asset";
        private const string kSessionKey = "YanK.PoseEditor.Sent.Session";

        [Serializable]
        private sealed class Entry
        {
            /// <summary>The avatar's GlobalObjectId; empty while it isn't saved with its scene.</summary>
            public string avatar = string.Empty;
            /// <summary>The same avatar in the session of the editor that sent it last: all there is to tell one that isn't saved.</summary>
            public string here = string.Empty;
            public AnimationClip clip = null;
        }

        [SerializeField] private List<Entry> _entries = new List<Entry>();

        /// <summary>Another place for tests, and then the only one looked in; null: anywhere in the project.</summary>
        internal static string Folder = null;

        /// <summary>The clip is in such a file.</summary>
        public static bool Holds(AnimationClip clip) => clip != null && AssetDatabase.GetMainAssetTypeAtPath(AssetDatabase.GetAssetPath(clip)) == typeof(PoseSent);

        /// <summary>The project's file, made when there is none that can be written to. Null when that can't be done either; <paramref name="path"/> then is where it was tried.</summary>
        public static PoseSent Open(out string path)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:" + nameof(PoseSent), Folder != null ? new[] { Folder } : null))
            {
                path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.StartsWith("Assets/", StringComparison.Ordinal) && AssetDatabase.LoadAssetAtPath<PoseSent>(path) is PoseSent there && there != null && CanWrite(path)) return there;
            }
            string folder = Folder ?? kFolder;
            path = folder + "/" + kFile;
            if (!MakeFolder(folder)) return null;
            if (File.Exists(path)) path = AssetDatabase.GenerateUniqueAssetPath(path);
            var made = CreateInstance<PoseSent>();
            try { AssetDatabase.CreateAsset(made, path); }
            catch (UnityException e) { Debug.LogWarning("Pose Editor: " + e.Message); }
            if (AssetDatabase.Contains(made)) return made;
            DestroyImmediate(made);
            return null;
        }

        /// <summary>
        /// Takes a clip that is in no file as the avatar's, and gives back the one in this file. It goes over the avatar's last one,
        /// but not while a component plays that: what is set up there keeps its pose, and the avatar gets another.
        /// </summary>
        public AnimationClip Keep(Animator avatar, AnimationClip clip)
        {
            string id = IdOf(avatar), here = HereOf(avatar);
            var entry = _entries.Find(e => (id.Length > 0 && e.avatar.Length > 0 ? e.avatar == id : e.here == here) && !IdleMasterLink.IsPlayed(e.clip));
            if (entry == null) _entries.Add(entry = new Entry());
            entry.avatar = id;
            entry.here = here;
            if (entry.clip == null)
            {
                AssetDatabase.AddObjectToAsset(clip, this);
                entry.clip = clip;
            }
            else
            {
                EditorUtility.CopySerialized(clip, entry.clip);
                DestroyImmediate(clip);
            }
            EditorUtility.SetDirty(entry.clip);
            EditorUtility.SetDirty(this);
            return entry.clip;
        }

        /// <summary>Writes the file.</summary>
        public void Save() => AssetDatabase.SaveAssetIfDirty(this);

        // ── Whose it is ──

        /// <summary>Empty for an avatar that isn't saved with its scene. Its path and name don't do instead: another scene's can have the same.</summary>
        private static string IdOf(Object avatar)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(avatar);
            return id.identifierType != 0 && id.targetObjectId != 0 && !id.assetGUID.Empty() ? id.ToString() : string.Empty;
        }

        /// <summary>An object's hash code is its id, the same until the editor is closed.</summary>
        private static string HereOf(Object avatar)
        {
            string session = SessionState.GetString(kSessionKey, string.Empty);
            if (session.Length == 0) SessionState.SetString(kSessionKey, session = Guid.NewGuid().ToString("N"));
            return session + " " + avatar.GetHashCode();
        }

        // ── The file ──

        private static bool CanWrite(string path) =>
            File.Exists(path) && (AssetDatabase.IsOpenForEdit(path) || AssetDatabase.MakeEditable(path)) && (File.GetAttributes(path) & FileAttributes.ReadOnly) == 0;

        private static bool MakeFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return true;
            int slash = folder.LastIndexOf('/');
            if (slash < 0 || !MakeFolder(folder.Substring(0, slash))) return false;
            AssetDatabase.CreateFolder(folder.Substring(0, slash), folder.Substring(slash + 1));
            return AssetDatabase.IsValidFolder(folder);
        }
    }
}
