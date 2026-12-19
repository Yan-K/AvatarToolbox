using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>Keeps the selection empty while material files are written over. Poiyomi's editor looks at the selected materials at every tick, also at those of selected objects. One that has become a Poiyomi material since it last looked is converted once more, over what was just written (v1 §4).
    /// It only forgets what it saw in a tick with nothing selected, so the selection comes back after a whole one. Counted in update: delayCall does not come in batch mode.</summary>
    internal static class SelectionHold
    {
        static Object[] s_kept;                                    // null = nothing is held
        static bool s_open;
        static int s_ticks;
        static Action s_then;

        public static bool IsHeld => s_kept != null;

        /// <summary>Before a file is touched; again before each one, as the user can select something in between.</summary>
        public static void Begin()
        {
            s_open = true;
            if (s_kept == null)
            {
                s_kept = Array.Empty<Object>();
                EditorApplication.update += Tick;
                AssemblyReloadEvents.beforeAssemblyReload += GiveBackNow;
            }
            Clear();
        }

        static bool Clear()
        {
            var now = Selection.objects;
            if (now.Length == 0) return false;
            var active = Selection.activeObject;
            s_kept = now.OrderBy(o => o == active ? 0 : 1).ToArray();
            Selection.objects = Array.Empty<Object>();
            return true;
        }

        /// <summary>After the last file is saved, also after an error.</summary>
        /// <param name="then">One more tick after the selection is back: to look whether it really changed nothing.</param>
        public static void End(Action then = null)
        {
            if (s_kept == null) { then?.Invoke(); return; }
            s_open = false;
            s_ticks = 0;
            s_then += then;
        }

        static void Tick()
        {
            if (s_open) return;
            // The first call can still be in the tick of End, and only after that one a whole tick has gone by.
            switch (++s_ticks)
            {
                case 1: if (Clear()) s_ticks = 0; break;
                case 2: GiveBack(); break;
                case 3: Finish(); break;
            }
        }

        static void GiveBack()
        {
            // What the user selected in the meantime is what they want.
            if (Selection.objects.Length == 0 && s_kept.Any(o => o != null)) Selection.objects = s_kept.Where(o => o != null).ToArray();
        }

        static void Finish()
        {
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= GiveBackNow;
            var then = s_then;
            s_then = null; s_kept = null; s_open = false;
            then?.Invoke();
        }

        /// <summary>After a reload Poiyomi has forgotten everything as well.</summary>
        static void GiveBackNow() { GiveBack(); Finish(); }
    }

    /// <summary>Makes sure that a material in memory is what it was meant to be. Comparing files is not enough: Unity validates some materials when they are first read after an import, and editor code of shaders changes them, both only in memory. The next save would then write it into the file (v1 §4.2, §12.3).</summary>
    internal static class MaterialState
    {
        /// <summary>Saves this one material. Throws when the file does not have it afterwards.</summary>
        public static void Save(Material asset)
        {
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssetIfDirty(asset);
            string path = AssetDatabase.GetAssetPath(asset);
            if (EditorUtility.IsDirty(asset)) throw new IOException($"{path} could not be saved.");
            // The file of a variant may name an older shader, as that of its parent counts.
            if (asset.isVariant || MaterialHealth.IsMissing(asset.shader) || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset.shader, out string guid, out long id)) return;
            var file = MaterialFile.Read(asset);
            if (file == null || file.shader.guid != guid || file.shader.fileId != id) throw new IOException($"{path} could not be saved.");
        }

        public static void Import(string path) => AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

        /// <summary>Gives the asset everything the other one has, until it stays. False = something takes it back every time.</summary>
        /// <param name="changed">It was not so at once.</param>
        public static bool Insist(Material asset, Material wanted, out bool changed)
        {
            changed = false;
            for (int round = 0; ; round++)
            {
                // What happens at the first reading has to happen now.
                Wake(asset);
                if (Same(asset, wanted)) return true;
                if (round == 3) return false;
                changed = true;
                var flags = asset.hideFlags;
                EditorUtility.CopySerialized(wanted, asset);
                if (asset.hideFlags != flags) asset.hideFlags = flags;
            }
        }

        /// <summary>The loaded material gets what its file says, and is not dirty. False = it can't be made so.</summary>
        public static bool MatchFile(string path)
        {
            var asset = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (asset == null || !File.Exists(FileUtil.GetPhysicalPath(path))) return false;
            var parts = Array.Empty<Object>();
            // From a copy: the file itself belongs to the asset that is loaded.
            string copy = FileUtil.GetUniqueTempPathInProject() + ".mat";
            try
            {
                File.Copy(FileUtil.GetPhysicalPath(path), copy);
                parts = InternalEditorUtility.LoadSerializedFileAndForget(copy) ?? parts;
                var inFile = parts.OfType<Material>().ToList();
                // With more than one nobody can tell which is which.
                bool same = inFile.Count != 1 || Insist(asset, inFile[0], out _);
                EditorUtility.ClearDirty(asset);
                return same;
            }
            finally
            {
                foreach (var part in parts) if (part != null) Object.DestroyImmediate(part);
                if (File.Exists(copy)) File.Delete(copy);
            }
        }

        /// <summary>By guid, as this comes some ticks later and the files can have moved.</summary>
        public static void MatchFiles(IEnumerable<string> guids)
        {
            foreach (string guid in guids)
                try { MatchFile(AssetDatabase.GUIDToAssetPath(guid)); }
                catch (Exception e) { Debug.LogException(e); }
        }

        static void Wake(Material material)
        {
            var shader = material.shader;
            if (shader == null || shader.GetPropertyCount() == 0) return;
            int i = Enumerable.Range(0, shader.GetPropertyCount()).FirstOrDefault(n => shader.GetPropertyType(n) == ShaderPropertyType.Float || shader.GetPropertyType(n) == ShaderPropertyType.Range);
            string name = shader.GetPropertyName(i);
            switch (shader.GetPropertyType(i))
            {
                case ShaderPropertyType.Texture: material.GetTexture(name); break;
                case ShaderPropertyType.Int: material.GetInteger(name); break;
                case ShaderPropertyType.Color: case ShaderPropertyType.Vector: material.GetVector(name); break;
                default: material.GetFloat(name); break;
            }
        }

        static string Json(Material material) => Regex.Replace(EditorJsonUtility.ToJson(material), @"""m_ObjectHideFlags"":\d+", string.Empty);

        public static bool Same(Material a, Material b)
        {
            if (Json(a) == Json(b)) return true;
            // The text can differ in what makes no difference, for example in the order of keywords.
            if (a.shader != b.shader || a.parent != b.parent || a.isVariant != b.isVariant || a.enableInstancing != b.enableInstancing || a.doubleSidedGI != b.doubleSidedGI || a.globalIlluminationFlags != b.globalIlluminationFlags) return false;
            SavedMaterial x = new SavedMaterial(a), y = new SavedMaterial(b);
            return x.queue == y.queue && Same(x.numbers, y.numbers) && Same(x.vectors, y.vectors) && Same(x.textures, y.textures) && Same(x.tags, y.tags)
                && x.integers.SetEquals(y.integers) && new HashSet<string>(x.keywords).SetEquals(y.keywords) && new HashSet<string>(x.disabledPasses).SetEquals(y.disabledPasses);
        }

        static bool Same<T>(Dictionary<string, T> a, Dictionary<string, T> b) => a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out T other) && EqualityComparer<T>.Default.Equals(p.Value, other));
    }

    /// <summary>Unity lets nobody change a scene then, so nothing is converted or restored.</summary>
    internal static class PlayMode
    {
        internal static bool? Instead;                             // for tests
        public static bool IsOn => Instead ?? EditorApplication.isPlayingOrWillChangePlaymode;
    }

    /// <summary>Files with the read-only attribute. Unity says they can be edited all the same, and in batch mode it writes over them without a word (v1 §11.5).</summary>
    internal static class FileLock
    {
        const string kUnlocked = "YMC_Unlocked";

        /// <param name="metaOnly">Only the .meta will be written.</param>
        public static bool IsReadOnly(string path, bool metaOnly = false)
        {
            string file = FileUtil.GetPhysicalPath(path) + (metaOnly ? ".meta" : string.Empty);
            return File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0;
        }

        /// <summary>Remembered for this session, so that restoring can lock them again.</summary>
        public static void Unlock(IEnumerable<(string path, bool metaOnly)> files)
        {
            var known = new HashSet<string>(SessionState.GetString(kUnlocked, string.Empty).Split(';'));
            foreach (var (path, metaOnly) in files)
            {
                Set(path, metaOnly, false);
                known.Add(AssetDatabase.AssetPathToGUID(path));
            }
            SessionState.SetString(kUnlocked, string.Join(";", known));
        }

        public static bool WasUnlocked(string guid) => SessionState.GetString(kUnlocked, string.Empty).Split(';').Contains(guid);

        public static void Set(string path, bool metaOnly, bool readOnly)
        {
            string file = FileUtil.GetPhysicalPath(path) + (metaOnly ? ".meta" : string.Empty);
            if (!File.Exists(file)) return;
            var now = File.GetAttributes(file);
            File.SetAttributes(file, readOnly ? now | FileAttributes.ReadOnly : now & ~FileAttributes.ReadOnly);
        }
    }

    /// <summary>Locks saved Poiyomi materials. ThryEditor changes them in memory only and saves later, together with everything else that is unsaved, so each is saved here at once.</summary>
    internal static class LockStep
    {
        /// <param name="inTree">Parts of a tree of variants stay unlocked: a locked parent has its values in the shader, and those of its variants would no longer count.</param>
        public static void Lock(IReadOnlyList<ConversionItem> items, Func<ConversionItem, bool> inTree)
        {
            var alone = new List<ConversionItem>();
            foreach (var item in items.Where(i => i.state == ConversionState.Saved && i.result != null)) if (inTree(item)) ReplaceOutput.Note(item, "notLocked"); else alone.Add(item);
            if (alone.Count == 0) return;
            PoiyomiLock.Lock(alone.Select(i => i.result));
            foreach (var item in alone)
            {
                try
                {
                    if (IsLocked(item.result)) { MaterialState.Save(item.result); continue; }
                }
                catch (Exception e) { Debug.LogException(e, item.result); }
                // It may have stopped in the middle: back to what was saved.
                EditorUtility.ClearDirty(item.result);
                MaterialState.MatchFile(AssetDatabase.GetAssetPath(item.result));
                ReplaceOutput.Note(item, "lockFailed");
            }
        }

        public static bool IsLocked(Material material) => material.shader != null && material.shader.name.StartsWith("Hidden/Locked/", StringComparison.Ordinal) && material.GetTag("OriginalShader", false, string.Empty).Length > 0;
    }
}
