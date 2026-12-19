using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>The folder new materials go to.</summary>
    internal static class OutputFolder
    {
        /// <summary>"Assets/…" also from a whole path, or from one typed with the wrong slashes.</summary>
        public static string Normalize(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return string.Empty;
            string path = folder.Trim().Replace('\\', '/');
            while (path.Contains("//")) path = path.Replace("//", "/");
            path = path.TrimEnd('/');
            string assets = Application.dataPath.Replace('\\', '/').TrimEnd('/');
            if (IsIn(path, assets)) path = "Assets" + path.Substring(assets.Length);
            return IsIn(path, "Assets") ? "Assets" + path.Substring("Assets".Length) : path;
        }

        /// <summary>Whether materials can be saved there. The folder need not exist yet.</summary>
        public static bool IsValid(string folder)
        {
            string path = Normalize(folder);
            // Unity makes no assets of what is in StreamingAssets, nor of what is in folders with such names.
            return IsIn(path, "Assets") && !IsIn(path, "Assets/StreamingAssets")
                && path.Split('/').All(part => part.Trim() == part && part.Length > 0 && part[0] != '.' && !part.EndsWith(".", StringComparison.Ordinal) && !part.EndsWith("~", StringComparison.Ordinal) && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !CopyOutput.IsReserved(part));
        }

        /// <summary>Makes the folder, with those above it. False when it can't be used.</summary>
        public static bool Ensure(string folder)
        {
            if (!IsValid(folder)) return false;
            string path = "Assets";
            foreach (string part in Normalize(folder).Split('/').Skip(1))
            {
                string next = path + "/" + part;
                if (!AssetDatabase.IsValidFolder(next) && Directory.Exists(next)) AssetDatabase.Refresh();
                if (!AssetDatabase.IsValidFolder(next) && (File.Exists(next) || string.IsNullOrEmpty(AssetDatabase.CreateFolder(path, part)) || !AssetDatabase.IsValidFolder(next))) return false;
                path = next;
            }
            return true;
        }

        /// <summary>Beside an asset. Assets when nothing can be written there: in an installed package, or when there is no file at all.</summary>
        public static string Beside(string assetPath) => CanWrite(assetPath) ? Path.GetDirectoryName(assetPath).Replace('\\', '/') : "Assets";

        public static bool CanWrite(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return false;
            if (IsIn(assetPath, "Assets")) return true;
            var source = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath)?.source;
            return source == UnityEditor.PackageManager.PackageSource.Embedded || source == UnityEditor.PackageManager.PackageSource.Local;
        }

        static bool IsIn(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '/');
    }

    /// <summary>Saves every result as a new file, named after its source and the target. Nothing that is there already is touched.</summary>
    internal sealed class CopyOutput : IConversionOutput
    {
        readonly string _folder, _suffix;

        /// <param name="folder">Null = beside the source.</param>
        /// <param name="suffix">What the names get at the end, e.g. "Poiyomi".</param>
        public CopyOutput(string folder, string suffix) { _folder = folder == null ? null : OutputFolder.Normalize(folder); _suffix = FileName(suffix.Replace(" ", string.Empty)); }

        public Material Save(ConversionItem item)
        {
            if (_folder != null && !OutputFolder.Ensure(_folder)) throw new IOException($"{_folder} could not be created.");
            string path = NewPath(item.source);
            try
            {
                AssetDatabase.CreateAsset(item.result, path);
                if (AssetDatabase.GetAssetPath(item.result) != path) throw new IOException($"{path} could not be created.");
                AssetDatabase.SaveAssetIfDirty(item.result);
                return item.result;
            }
            catch
            {
                if (File.Exists(FileUtil.GetPhysicalPath(path))) AssetDatabase.DeleteAsset(path);
                throw;
            }
        }

        internal string NewPath(Material source)
        {
            string from = AssetDatabase.GetAssetPath(source);
            string name = FileName(AssetDatabase.IsMainAsset(source) ? Path.GetFileNameWithoutExtension(from) : source.name);
            string start = $"{_folder ?? OutputFolder.Beside(from)}/{name}_{_suffix}";
            // Also not over a file Unity has not seen yet.
            for (int i = 0; ; i++)
            {
                string path = i == 0 ? start + ".mat" : $"{start} {i}.mat";
                if (!File.Exists(FileUtil.GetPhysicalPath(path)) && string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets))) return path;
            }
        }

        /// <summary>Materials inside models can be called anything.</summary>
        static string FileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimStart('.');
            if (IsReserved(name)) name = "_" + name;
            return name.Length > 0 ? name : "Material";
        }

        /// <summary>Windows keeps these names for devices, whatever comes after the first dot.</summary>
        internal static bool IsReserved(string name)
        {
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            return stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] >= '0' && stem[3] <= '9';
        }
    }

    /// <summary>Puts new materials in the places of the old ones.</summary>
    internal static class MaterialAssigner
    {
        /// <summary>One step of undo for everything. Returns how many components were changed.</summary>
        /// <param name="copies">Old → new.</param>
        /// <param name="remove">Materials whose slots go away, in renderers that got a new material: only slots the mesh has no part for.</param>
        /// <param name="log">Gets what was changed, for the history.</param>
        /// <param name="kept">Gets the renderers that keep such a slot.</param>
        public static int Assign(IReadOnlyDictionary<Material, Material> copies, IEnumerable<MaterialUser> users, ICollection<Material> remove, string undoName, List<SlotChange> log = null, ICollection<Renderer> kept = null)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            int group = Undo.GetCurrentGroup(), changed = 0;
            try
            {
                foreach (var places in users.Where(u => u.owner != null && CanChange(u.owner)).GroupBy(u => u.owner))
                {
                    bool done = places.Key is Renderer renderer ? Slots(renderer, copies, remove, undoName, log, kept) : Properties(places.Key, places.Select(u => u.path), copies, log);
                    if (!done) continue;
                    changed++;
                    if (EditorUtility.IsPersistent(places.Key)) AssetDatabase.SaveAssetIfDirty(places.Key);
                }
            }
            finally { Undo.CollapseUndoOperations(group); }
            return changed;
        }

        /// <summary>A model can't be changed, nor a prefab in an installed package.</summary>
        static bool CanChange(Object owner) => !EditorUtility.IsPersistent(owner) || PrefabOf(owner) is string path && !FileLock.IsReadOnly(path);
        static string PrefabOf(Object owner) { string path = AssetDatabase.GetAssetPath(owner); return path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && OutputFolder.CanWrite(path) ? path : null; }

        /// <summary>The prefabs that would get new materials if their files were not read-only.</summary>
        public static List<string> ReadOnlyPrefabs(IEnumerable<MaterialUser> users) =>
            users.Where(u => u.owner != null && EditorUtility.IsPersistent(u.owner)).Select(u => PrefabOf(u.owner)).Where(p => p != null).Distinct().Where(p => FileLock.IsReadOnly(p)).ToList();

        /// <summary>More slots than this draw the last part of the mesh once more. Without a mesh nobody knows, so every slot counts.</summary>
        static int PartsOf(Renderer renderer)
        {
            var mesh = renderer is SkinnedMeshRenderer skinned ? skinned.sharedMesh : renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
            return mesh != null ? mesh.subMeshCount : int.MaxValue;
        }

        /// <summary>Whether a part of some mesh is drawn with it, so that its slot can't go away.</summary>
        public static bool IsOnAPart(Material material, IEnumerable<MaterialUser> users) =>
            material != null && users.Any(u => u.owner is Renderer renderer && renderer != null && Array.IndexOf(renderer.sharedMaterials, material) is int at && at >= 0 && at < PartsOf(renderer));

        static bool Slots(Renderer renderer, IReadOnlyDictionary<Material, Material> copies, ICollection<Material> remove, string undoName, List<SlotChange> log, ICollection<Renderer> kept)
        {
            var before = renderer.sharedMaterials;
            var slots = before.ToList();
            bool any = false;
            for (int i = 0; i < slots.Count; i++)
                if (slots[i] != null && copies.TryGetValue(slots[i], out var copy)) { slots[i] = copy; any = true; }
            if (!any) return false;
            // From the back, so that the numbers of the others stay right. A slot that belongs to a part of the mesh stays: without it that part would get the material of the next one.
            int parts = remove == null ? 0 : PartsOf(renderer);
            for (int i = slots.Count - 1; i >= 0 && remove != null; i--)
            {
                if (slots[i] == null || !remove.Contains(slots[i])) continue;
                if (i >= parts) slots.RemoveAt(i);
                else if (kept != null && !kept.Contains(renderer)) kept.Add(renderer);
            }

            var own = log == null ? null : SlotFinder.OwnOf(renderer, null);
            Undo.RecordObject(renderer, undoName);
            renderer.sharedMaterials = slots.ToArray();
            EditorUtility.SetDirty(renderer);
            if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            log?.Add(SlotFinder.Of(renderer, null, before, slots, own));
            return true;
        }

        static bool Properties(Component owner, IEnumerable<string> paths, IReadOnlyDictionary<Material, Material> copies, List<SlotChange> log)
        {
            using (var saved = new SerializedObject(owner))
            {
                var changes = new List<SlotChange>();
                foreach (string path in paths)
                {
                    var at = saved.FindProperty(path);
                    if (at != null && at.propertyType == SerializedPropertyType.ObjectReference && at.objectReferenceValue is Material old && copies.TryGetValue(old, out var copy))
                    {
                        changes.Add(SlotFinder.Of(owner, path, new[] { old }, new[] { copy }, SlotFinder.OwnOf(owner, path)));
                        at.objectReferenceValue = copy;
                    }
                }
                if (!saved.ApplyModifiedProperties()) return false;
                log?.AddRange(changes);
                return true;
            }
        }
    }
}
