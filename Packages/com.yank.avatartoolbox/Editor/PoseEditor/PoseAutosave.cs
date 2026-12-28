using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Writes unsaved poses to a file in the project's Library once no one has touched them for a moment, so that a crash
    /// doesn't take them along. Poses that were saved or given up leave no file; one that is there when the editor starts anew
    /// is what a crash left (<see cref="Left"/>), and stays until the user took it or another crash left newer ones.
    /// </summary>
    internal sealed class PoseAutosave
    {
        /// <summary>Seconds without a change before it writes, and the longest it waits while one change follows the other.</summary>
        internal const double Quiet = 2, Longest = 30;
        private const string kKey = "YanK.PoseEditor.Autosave", kSession = kKey + ".Session", kOwner = kKey + ".Owner";
        /// <summary>This session's; what a crash left and the user is asked about; the same after they closed the question. Never more than one of the last two.</summary>
        private const string kNow = "Autosave.json", kLeft = "Left.json", kClosed = "LeftClosed.json";

        /// <summary>Where a character's avatar is, to find it again in another session.</summary>
        [Serializable]
        private struct Place
        {
            /// <summary>GlobalObjectIds. An avatar that was never saved with its scene has none that lasts; then its path and its Avatar tell.</summary>
            public string animator, eyeObject;
            public string name, path, avatar;
        }

        [Serializable]
        private sealed class Content
        {
            public int version = 1;
            public int active;
            public List<Place> places = new List<Place>();
            public List<PoseActorData> actors = new List<PoseActorData>();
        }

        /// <summary>What a crash left.</summary>
        internal readonly struct LeftOver
        {
            public readonly DateTime Saved;
            /// <summary>The characters, by their avatars' names.</summary>
            public readonly IReadOnlyList<string> Names;
            /// <summary>Those of them whose avatar isn't in an open scene.</summary>
            public readonly IReadOnlyList<string> Missing;

            public LeftOver(DateTime saved, IReadOnlyList<string> names, IReadOnlyList<string> missing)
            {
                Saved = saved;
                Names = names;
                Missing = missing;
            }
        }

        /// <summary>Another place for tests; null: in the project's Library.</summary>
        internal static string Folder = null;
        /// <summary>How often a file was written, for tests.</summary>
        internal static int Writes { get; private set; }

        private readonly PoseStageDocument _doc;
        private readonly string _name;
        private bool _waiting, _warned, _wasOn;
        private double _first, _last;
        private string _written;

        public PoseAutosave(PoseStageDocument doc)
        {
            _doc = doc;
            _name = doc.name;
            _wasOn = On;
        }

        /// <summary>The file has this document's poses, not those of another window's, which may only be away for a while (<see cref="PoseKeeper"/>).</summary>
        private bool IsOwn => SessionState.GetString(kOwner + Folder, _name) == _name;

        /// <summary>The user's switch. Off, nothing is written.</summary>
        public static bool On
        {
            get => EditorPrefs.GetBool(kKey, true);
            set
            {
                EditorPrefs.SetBool(kKey, value);
                if (value) return;
                Begin();
                Delete(kNow);
            }
        }

        // ── While editing ──

        /// <summary>
        /// Whether there is a pose to lose: one that is unsaved, or kept for Bring Back. One that was only reset to is made again
        /// with a click: by itself it isn't written, so it never takes the place of what a crash left.
        /// </summary>
        private bool HasWork => _doc.actors.Exists(d => d.edited && !d.reset || d.lost.on);

        /// <summary>The poses changed, or were saved. For <see cref="PoseStage.Changed"/>.</summary>
        public void Touch() => Touch(EditorApplication.timeSinceStartup);

        internal void Touch(double now)
        {
            if (!HasWork)
            {
                // Saved, or undone to where it was: nothing is left to lose.
                _waiting = false;
                Forget();
                return;
            }
            if (!_waiting) _first = now;
            _waiting = true;
            _last = now;
        }

        /// <summary>Once per editor update.</summary>
        public void Tick() => Tick(EditorApplication.timeSinceStartup);

        internal void Tick(double now)
        {
            bool on = On;
            // The file went when it was switched off, and what is unsaved may not change again before a crash.
            if (on && !_wasOn) Keep();
            _wasOn = on;
            if (_waiting && GUIUtility.hotControl == 0 && (now - _last >= Quiet || now - _first >= Longest)) Flush();
        }

        /// <summary>Writes what is waiting right away: before scripts reload, when the window is taken down.</summary>
        public void Flush()
        {
            if (!_waiting) return;
            _waiting = false;
            if (!HasWork) Forget();
            if (!On || !HasWork) return;
            string text = EditorJsonUtility.ToJson(Describe(_doc));
            if (text == _written && IsOwn && File.Exists(PathOf(kNow))) return;
            try
            {
                Begin();
                Directory.CreateDirectory(Root);
                // In one go: a crash in the middle of it must not cost the last good one.
                string next = PathOf(kNow + ".new");
                File.WriteAllText(next, text);
                if (File.Exists(PathOf(kNow))) File.Replace(next, PathOf(kNow), null);
                else File.Move(next, PathOf(kNow));
                SessionState.SetString(kOwner + Folder, _name);
                _written = text;
                Writes++;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Posing goes on without it.
                if (!_warned) Debug.LogWarning("Pose Editor: the poses could not be autosaved. " + e.Message);
                _warned = true;
            }
        }

        /// <summary>The window goes, but its poses come back: they are in the file meanwhile, whether they changed since it was written or not.</summary>
        public void Keep()
        {
            _waiting = true;
            Flush();
        }

        /// <summary>The poses were given up: the window was closed or its changes discarded.</summary>
        public void Discard()
        {
            _waiting = false;
            Forget();
        }

        private void Forget()
        {
            Begin();
            if (IsOwn) Delete(kNow);
            _written = null;
        }

        // ── After a crash ──

        /// <summary>The poses a session before this one left and the user is still to be asked about, or null.</summary>
        public static LeftOver? Left => Look(kLeft);

        /// <summary>The same, also after the user closed the question (<see cref="Decline"/>).</summary>
        public static LeftOver? Kept => Look(kLeft) ?? Look(kClosed);

        /// <summary>Whether there is a file for <see cref="Kept"/>, without reading it.</summary>
        public static bool HasKept
        {
            get
            {
                Begin();
                return File.Exists(PathOf(kLeft)) || File.Exists(PathOf(kClosed));
            }
        }

        private static LeftOver? Look(string file)
        {
            var content = Load(file);
            if (content == null) return null;
            var names = new List<string>();
            var missing = new List<string>();
            var avatars = Find(content.places);
            for (int i = 0; i < avatars.Count; i++)
            {
                names.Add(content.places[i].name);
                if (avatars[i] == null) missing.Add(content.places[i].name);
            }
            return new LeftOver(File.GetLastWriteTime(PathOf(file)), names, missing);
        }

        /// <summary>
        /// Puts the poses that were left into a document, in place of all characters it has, and then forgets them. Those
        /// without an avatar stay in the document without one. False when there are none. Undo and the stage are the caller's.
        /// </summary>
        public static bool Restore(PoseStageDocument doc)
        {
            string file = kLeft;
            var content = Load(file) ?? Load(file = kClosed);
            if (content == null) return false;
            var avatars = Find(content.places);
            for (int i = 0; i < content.actors.Count; i++)
            {
                // What the file says of objects in a scene is only good for the session it was written in.
                var data = content.actors[i];
                data.animator = avatars[i];
                data.eyeObject = ObjectOf(content.places[i].eyeObject) as Transform;
                data.mix.on = false;
                if (!data.edited) data.saved.CopyFrom(data.pose);
                data.edited = true;
            }
            doc.Put(content.actors, content.active);
            Delete(file);
            return true;
        }

        /// <summary>The user closed the question: they aren't asked about these poses again, but can still restore them (<see cref="Kept"/>).</summary>
        public static void Decline()
        {
            Begin();
            if (!File.Exists(PathOf(kLeft))) return;
            Delete(kClosed);
            Move(kLeft, kClosed);
        }

        /// <summary>First thing in a session of the editor: what is there from the last one is moved aside, out of the way of this one's.</summary>
        private static void Begin()
        {
            if (SessionState.GetBool(kSession + Folder, false)) return;
            SessionState.SetBool(kSession + Folder, true);
            if (!File.Exists(PathOf(kNow))) return;
            Delete(kLeft);
            Delete(kClosed);
            Move(kNow, kLeft);
        }

        private static Content Load(string file)
        {
            Begin();
            if (!File.Exists(PathOf(file))) return null;
            var content = new Content();
            try { EditorJsonUtility.FromJsonOverwrite(File.ReadAllText(PathOf(file)), content); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { return null; }
            return content.version == 1 && content.actors.Count > 0 && content.actors.Count == content.places.Count ? content : null;
        }

        // ── The file ──

        private static string Root => Folder ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), "Library", "YanK.PoseEditor");
        private static string PathOf(string file) => Path.Combine(Root, file);

        private static void Delete(string file)
        {
            try { if (File.Exists(PathOf(file))) File.Delete(PathOf(file)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning("Pose Editor: " + e.Message); }
        }

        /// <summary>It keeps the time it was written.</summary>
        private static void Move(string file, string to)
        {
            try { File.Move(PathOf(file), PathOf(to)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning("Pose Editor: " + e.Message); }
        }

        private static Content Describe(PoseStageDocument doc)
        {
            var content = new Content { active = doc.active, actors = doc.actors };
            foreach (var data in doc.actors)
            {
                var place = new Place { eyeObject = data.eyeObject != null ? IdOf(data.eyeObject) : string.Empty };
                if (data.animator != null)
                    place = new Place { animator = IdOf(data.animator), eyeObject = place.eyeObject, name = data.animator.name, path = PathOf(data.animator.transform), avatar = IdOf(data.animator.avatar) };
                content.places.Add(place);
            }
            return content;
        }

        private static string IdOf(Object o) => GlobalObjectId.GetGlobalObjectIdSlow(o).ToString();

        private static Object ObjectOf(string id) =>
            !string.IsNullOrEmpty(id) && GlobalObjectId.TryParse(id, out var global) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(global) : null;

        private static string PathOf(Transform transform)
        {
            string path = transform.name;
            while ((transform = transform.parent) != null) path = transform.name + "/" + path;
            return path;
        }

        /// <summary>
        /// By their ids; one that wasn't saved with its scene by its place there, if it is the only one like that. An avatar is only
        /// found once: two characters on it would each take the other's pose for how it stands in the scene.
        /// </summary>
        private static List<Animator> Find(List<Place> places)
        {
            var found = places.ConvertAll(p => ObjectOf(p.animator) as Animator);
            for (int i = 0; i < found.Count; i++)
                if (found[i] == null) found[i] = At(places[i], found);
            return found;
        }

        private static Animator At(Place place, List<Animator> taken)
        {
            if (string.IsNullOrEmpty(place.path)) return null;
            Animator found = null;
            foreach (var each in Resources.FindObjectsOfTypeAll<Animator>())
            {
                if (EditorUtility.IsPersistent(each) || (each.hideFlags & HideFlags.HideAndDontSave) != 0 || !each.gameObject.scene.isLoaded || PathOf(each.transform) != place.path || taken.Contains(each)) continue;
                if (each.avatar == null || IdOf(each.avatar) != place.avatar) continue;
                if (found != null) return null;
                found = each;
            }
            return found;
        }
    }
}
