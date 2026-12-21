using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>The folder new materials go to: in Assets, or in a package on the disk (embedded or local) when the user chooses one.</summary>
    internal static class OutputFolder
    {
        /// <summary>"Assets/…" and "Packages/(name)/…" also from a whole path, or from one typed with the wrong slashes.</summary>
        public static string Normalize(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return string.Empty;
            string path = folder.Trim().Replace('\\', '/');
            while (path.Contains("//")) path = path.Replace("//", "/");
            path = path.TrimEnd('/');
            string assets = Application.dataPath.Replace('\\', '/').TrimEnd('/');
            if (IsIn(path, assets)) path = "Assets" + path.Substring(assets.Length);
            else if (Path.IsPathRooted(path))
                foreach (var package in PackagesOnDisk())
                {
                    string root = package.resolvedPath.Replace('\\', '/').TrimEnd('/');
                    if (IsIn(path, root)) { path = package.assetPath + path.Substring(root.Length); break; }
                }
            return IsIn(path, "Assets") ? "Assets" + path.Substring("Assets".Length) : path;
        }

        /// <summary>Whether materials can be saved there. The folder need not exist yet.</summary>
        public static bool IsValid(string folder)
        {
            string path = Normalize(folder);
            // Unity makes no assets of what is in StreamingAssets, nor of what is in folders with such names.
            bool place = IsIn(path, "Assets") ? !IsIn(path, "Assets/StreamingAssets") : RootOf(path) != null;
            return place && path.Split('/').All(part => part.Trim() == part && part.Length > 0 && part[0] != '.' && !part.EndsWith(".", StringComparison.Ordinal) && !part.EndsWith("~", StringComparison.Ordinal) && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !CopyOutput.IsReserved(part));
        }

        /// <summary><see cref="IsValid"/>, or a folder Unity already has whose name the rules above would not allow (made on another system).</summary>
        public static bool IsUsable(string folder)
        {
            string path = Normalize(folder);
            return IsValid(path) || AssetDatabase.IsValidFolder(path) && IsOnDisk(path) && !IsIn(path, "Assets/StreamingAssets");
        }

        /// <summary>Makes the folder, with those above it. False when it can't be used.</summary>
        public static bool Ensure(string folder)
        {
            if (!IsValid(folder)) return false;
            string full = Normalize(folder), path = IsIn(full, "Assets") ? "Assets" : RootOf(full);
            foreach (string part in full.Substring(path.Length).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string next = path + "/" + part, on = FileUtil.GetPhysicalPath(next);
                if (!AssetDatabase.IsValidFolder(next) && Directory.Exists(on)) AssetDatabase.Refresh();
                if (!AssetDatabase.IsValidFolder(next) && (File.Exists(on) || string.IsNullOrEmpty(AssetDatabase.CreateFolder(path, part)) || !AssetDatabase.IsValidFolder(next))) return false;
                path = next;
            }
            return true;
        }

        /// <summary>"Packages/(name)" of a package whose files are on the disk; null for any other path.</summary>
        static string RootOf(string path)
        {
            if (!IsIn(path, "Packages")) return null;
            string[] parts = path.Split('/');
            if (parts.Length < 2 || parts[1].Length == 0) return null;
            string root = "Packages/" + parts[1];
            return IsOnDisk(root) && Directory.Exists(FileUtil.GetPhysicalPath(root)) ? root : null;
        }

        static IEnumerable<UnityEditor.PackageManager.PackageInfo> PackagesOnDisk() =>
            UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages().Where(p => p.source == UnityEditor.PackageManager.PackageSource.Embedded || p.source == UnityEditor.PackageManager.PackageSource.Local);

        /// <summary>Beside an asset. Assets when it is not in Assets: in a package, or when there is no file at all.</summary>
        public static string Beside(string assetPath) => CanWrite(assetPath) ? Path.GetDirectoryName(assetPath).Replace('\\', '/') : "Assets";

        /// <summary>Whether the tool may change or add files there by itself: only in Assets. Every package is somebody's, also one VCC or ALCOM put into Packages, whose next update would wipe what was written; only a folder the user chooses can be in one.</summary>
        public static bool CanWrite(string assetPath) => !string.IsNullOrEmpty(assetPath) && IsIn(assetPath, "Assets");

        /// <summary>In Assets, or in a package whose files are on the disk (embedded or local): files there can be written, whoever they belong to.</summary>
        public static bool IsOnDisk(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return false;
            if (IsIn(assetPath, "Assets")) return true;
            var source = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath)?.source;
            return source == UnityEditor.PackageManager.PackageSource.Embedded || source == UnityEditor.PackageManager.PackageSource.Local;
        }

        static bool IsIn(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || path[folder.Length] == '/');
    }

    /// <summary>Saves every result as a new file, named after its source and the target. Nothing that is there already is touched.</summary>
    internal sealed class CopyOutput : IBatchOutput
    {
        readonly string _folder, _ending;
        readonly HashSet<string> _taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<(ConversionItem item, string path)> _made = new List<(ConversionItem, string)>();
        bool _batch;
        Exception _noFolder;

        /// <param name="folder">Null = beside the source.</param>
        /// <param name="ending">What the names get at the end, as it is, e.g. "_Poiyomi". Empty = the name of the source.</param>
        public CopyOutput(string folder, string ending) { _folder = folder == null ? null : OutputFolder.Normalize(folder); _ending = Clean(ending ?? string.Empty); }

        /// <summary>The folder is made now: inside asset editing Unity would not know it yet.</summary>
        public void Begin(IReadOnlyList<ConversionItem> items)
        {
            _batch = true;
            _noFolder = _folder != null && !OutputFolder.Ensure(_folder) ? new IOException($"{_folder} could not be created.") : null;
        }

        public Material Save(ConversionItem item)
        {
            if (!_batch && _folder != null && !OutputFolder.Ensure(_folder)) throw new IOException($"{_folder} could not be created.");
            if (_batch && _noFolder != null) throw _noFolder;
            string path = NewPath(item.source);
            _taken.Add(path);
            try
            {
                AssetDatabase.CreateAsset(item.result, path);
                if (!_batch && AssetDatabase.GetAssetPath(item.result) != path) throw new IOException($"{path} could not be created.");
                AssetDatabase.SaveAssetIfDirty(item.result);
                if (_batch) _made.Add((item, path));
                return item.result;
            }
            catch
            {
                if (File.Exists(FileUtil.GetPhysicalPath(path))) AssetDatabase.DeleteAsset(path);
                throw;
            }
        }

        /// <summary>Looks whether each file is the asset now, which can only be told once it is imported.</summary>
        public void End()
        {
            _batch = false;
            foreach (var (item, path) in _made)
            {
                if (item.state != ConversionState.Saved || item.result != null && AssetDatabase.GetAssetPath(item.result) == path) continue;
                if (File.Exists(FileUtil.GetPhysicalPath(path))) AssetDatabase.DeleteAsset(path);
                if (item.result != null && !EditorUtility.IsPersistent(item.result)) Object.DestroyImmediate(item.result);
                item.state = ConversionState.Failed; item.error = new IOException($"{path} could not be created."); item.result = null;
            }
            _made.Clear();
        }

        internal string NewPath(Material source)
        {
            string from = AssetDatabase.GetAssetPath(source);
            string name = FileName(AssetDatabase.IsMainAsset(source) ? Path.GetFileNameWithoutExtension(from) : source.name);
            string start = $"{_folder ?? OutputFolder.Beside(from)}/{FileName(name + _ending)}";
            // Also not over a file Unity has not seen yet, nor over one made in this batch: inside asset editing neither Unity nor the disk knows those.
            for (int i = 0; ; i++)
            {
                string path = i == 0 ? start + ".mat" : $"{start} {i}.mat";
                if (!_taken.Contains(path) && !File.Exists(FileUtil.GetPhysicalPath(path)) && string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets))) return path;
            }
        }

        static string Clean(string text)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) text = text.Replace(c, '_');
            return text;
        }

        /// <summary>Materials inside models can be called anything.</summary>
        static string FileName(string name)
        {
            name = Clean(name).Trim().TrimStart('.');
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

        /// <summary>A model can't be changed, nor a prefab in a package: objects in scenes that use it still get the new material.</summary>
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
