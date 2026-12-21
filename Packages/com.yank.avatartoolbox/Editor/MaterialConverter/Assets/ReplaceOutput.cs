using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using static YanK.MaterialConverter.Texts;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>Which material file is a variant of which, in the whole project. Only the beginning of each file is read: loading them all, with their textures, would take minutes.</summary>
    internal sealed class VariantIndex
    {
        static readonly Dictionary<string, (long time, string parent)> s_read = new Dictionary<string, (long, string)>();   // by path, until the file changes

        readonly Queue<string> _todo;
        readonly Dictionary<string, string> _parents = new Dictionary<string, string>();
        readonly Dictionary<string, List<string>> _variants = new Dictionary<string, List<string>>();

        public VariantIndex() { _todo = new Queue<string>(AssetDatabase.FindAssets("t:Material").Distinct()); }

        /// <summary>Returns false when all files were looked into.</summary>
        public bool Step(double seconds)
        {
            double end = EditorApplication.timeSinceStartup + seconds;
            while (_todo.Count > 0 && EditorApplication.timeSinceStartup < end) Add(_todo.Dequeue());
            return _todo.Count > 0;
        }

        public VariantIndex Complete() { while (Step(1d)) { } return this; }

        void Add(string guid)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid), parent = path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) ? ParentOf(path) : null;
            if (parent == null) return;
            _parents[guid] = parent;
            if (!_variants.TryGetValue(parent, out var all)) _variants[parent] = all = new List<string>();
            all.Add(guid);
        }

        static string ParentOf(string path)
        {
            string file = FileUtil.GetPhysicalPath(path);
            if (!File.Exists(file)) return null;
            long time = File.GetLastWriteTimeUtc(file).Ticks;
            if (s_read.TryGetValue(path, out var known) && known.time == time) return known.parent;
            string parent = null;
            using (var reader = new StreamReader(file))
            {
                string line = reader.ReadLine();
                if (line == null || !line.StartsWith("%YAML", StringComparison.Ordinal))
                {
                    var above = AssetDatabase.LoadAssetAtPath<Material>(path)?.parent;
                    parent = above == null ? null : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(above));
                }
                else for (bool main = false; (line = reader.ReadLine()) != null;)
                {
                    if (line.StartsWith("--- ", StringComparison.Ordinal)) main = line.StartsWith("--- !u!21 &" + MaterialRef.kMain, StringComparison.Ordinal);
                    else if (main && line.StartsWith("  m_SavedProperties:", StringComparison.Ordinal)) break;
                    else if (main && line.StartsWith("  m_Parent:", StringComparison.Ordinal))
                    {
                        var m = Regex.Match(line.Contains("}") ? line : line + reader.ReadLine(), "guid: ([0-9a-f]{32})");
                        if (m.Success) parent = m.Groups[1].Value;
                        break;
                    }
                }
            }
            s_read[path] = (time, parent);
            return parent;
        }

        /// <summary>The topmost parent that may be changed and everything below it, parents before their variants. Only itself for a material that stands alone.</summary>
        public List<string> Tree(string guid)
        {
            var seen = new HashSet<string> { guid };
            while (_parents.TryGetValue(guid, out string parent) && ReplaceScope.IsOwnFile(parent, MaterialRef.kMain) && seen.Add(parent)) guid = parent;
            var tree = new List<string> { guid };
            for (int i = 0; i < tree.Count; i++) if (_variants.TryGetValue(tree[i], out var below)) tree.AddRange(below.Where(v => !tree.Contains(v)));
            return tree;
        }
    }

    /// <summary>Which files replacing some materials changes. Worked out before the user is asked, and the conversion keeps to it. What is not in it becomes a copy.</summary>
    internal sealed class ReplaceScope
    {
        static readonly HashSet<string> s_holders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mat", ".prefab", ".unity", ".asset", ".controller", ".overrideController", ".anim", ".playable", ".preset" };

        /// <summary>Guids of material files, parents before their variants. Variants come along, whether anybody asked for them or not: they change with their parent.</summary>
        public readonly List<string> files = new List<string>();
        /// <summary>Materials inside models: the model gets the new one in their place.</summary>
        public readonly HashSet<(string guid, long id)> inModels = new HashSet<(string, long)>();
        readonly Dictionary<string, int> _trees = new Dictionary<string, int>();

        public ReplaceScope(IEnumerable<(string guid, long id, IEnumerable<MaterialUser> users)> materials, VariantIndex variants)
        {
            var models = new List<(string guid, long id, string path)>();
            foreach (var (guid, id, users) in materials)
            {
                if (string.IsNullOrEmpty(guid) || _trees.ContainsKey(guid)) continue;
                if (IsOwnFile(guid, id))
                {
                    var tree = variants.Tree(guid);
                    // A variant that can't be written would still change with its parent.
                    if (!tree.All(g => IsOwnFile(g, MaterialRef.kMain))) continue;
                    int number = tree.Count > 1 ? files.Count + 1 : 0;
                    foreach (string g in tree) { _trees[g] = number; files.Add(g); }
                    continue;
                }
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (OutputFolder.CanWrite(path) && AssetImporter.GetAtPath(path) is ModelImporter && (users ?? Array.Empty<MaterialUser>()).All(u => Follows(u, path))) models.Add((guid, id, path));
            }
            if (models.Count == 0) return;
            var paths = models.GroupBy(m => m.path).ToDictionary(g => g.Key, g => g.First().guid);
            var direct = UsedDirectly(paths);
            direct.UnionWith(UsedInOpenScenes(paths));
            foreach (var (guid, id, _) in models) if (!direct.Contains((guid, id)) && !direct.Contains((guid, 0))) inModels.Add((guid, id));
        }

        public static ReplaceScope Of(IEnumerable<Material> materials) => new ReplaceScope(materials.Select(MaterialRef.Of).Select(r => (r.guid, r.id, (IEnumerable<MaterialUser>)null)), new VariantIndex().Complete());

        public int Count => files.Count + inModels.Count;
        /// <summary>0 = it stands alone.</summary>
        public int TreeOf(string guid) => _trees[guid];

        /// <summary>The files that get written.</summary>
        public List<(string path, bool metaOnly)> Paths =>
            files.Select(g => (AssetDatabase.GUIDToAssetPath(g), false)).Concat(inModels.Select(m => m.guid).Distinct().Select(g => (AssetDatabase.GUIDToAssetPath(g), true))).ToList();

        /// <summary>A material with a file of its own, in a place where files can be changed.</summary>
        public static bool IsOwnFile(string guid, long id)
        {
            string path = id == MaterialRef.kMain && !string.IsNullOrEmpty(guid) ? AssetDatabase.GUIDToAssetPath(guid) : null;
            return path != null && path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && OutputFolder.CanWrite(path) && File.Exists(FileUtil.GetPhysicalPath(path));
        }

        /// <summary>Whether a component gets its material from the model, and so will get the new one as well.</summary>
        static bool Follows(MaterialUser user, string model)
        {
            if (user.owner == null) return true;
            if (!(user.owner is Renderer renderer)) return false;
            if (AssetDatabase.GetAssetPath(renderer) == model) return true;
            var origin = PrefabUtility.GetCorrespondingObjectFromOriginalSource(renderer);
            if (origin == null || AssetDatabase.GetAssetPath(origin) != model) return false;
            using (var saved = new SerializedObject(renderer))
            {
                var slots = saved.FindProperty("m_Materials");
                return !slots.prefabOverride && Enumerable.Range(0, slots.arraySize).All(i => !slots.GetArrayElementAtIndex(i).prefabOverride);
            }
        }

        /// <summary>Materials inside models that a file refers to itself, not only by using the model. They are gone once the model has another one, so these files would lose them. Id 0 = the file can't be read as text: all of that model.</summary>
        static HashSet<(string, long)> UsedDirectly(IReadOnlyDictionary<string, string> models)
        {
            var found = new HashSet<(string, long)>();
            var guids = new HashSet<string>(models.Values);
            foreach (string path in AssetDatabase.GetAllAssetPaths())
            {
                if (!s_holders.Contains(Path.GetExtension(path)) || !OutputFolder.IsOnDisk(path)) continue;
                var used = AssetDatabase.GetDependencies(path, false).Where(models.ContainsKey).ToList();
                if (used.Count == 0) continue;
                string text = File.ReadAllText(FileUtil.GetPhysicalPath(path));
                if (!text.StartsWith("%YAML", StringComparison.Ordinal)) { foreach (string model in used) found.Add((models[model], 0)); continue; }
                foreach (Match m in Regex.Matches(text, @"fileID:\s*(-?\d+),\s*guid:\s*([0-9a-f]{32})"))
                    if (guids.Contains(m.Groups[2].Value) && long.TryParse(m.Groups[1].Value, out long id)) found.Add((m.Groups[2].Value, id));
            }
            return found;
        }

        /// <summary>The same for what is open and perhaps not saved: scenes, their skies, and the prefab that is being edited.</summary>
        static IEnumerable<(string, long)> UsedInOpenScenes(IReadOnlyDictionary<string, string> models)
        {
            var open = new MaterialFinder(new[] { MaterialSource.OpenScenes });
            open.RunToEnd();
            return open.Found.Where(f => f.Guid != null && models.ContainsKey(f.Path) && f.Users.Any(u => !Follows(u, f.Path))).Select(f => (f.Guid, f.FileId))
                .Concat(SceneSky.All().Where(EditorUtility.IsPersistent).Select(MaterialRef.Of).Select(r => (r.guid, r.id))).ToList();
        }
    }

    /// <summary>Writes every result over its original, which keeps its guid, so everything that uses it stays as it is. Before the first file changes all of them are in the backup; then all are written in one asset editing and imported together.
    /// Material variants of one tree are all replaced or not at all: the parent takes its variants along to the new shader. What the user chose for the files that can't be replaced, for read-only files and for the backup is taken from the settings.</summary>
    internal sealed class ReplaceOutput : IBatchOutput, IDisposable
    {
        sealed class Part { public ConversionItem item; public FileChange file; public Tree tree; public Before before; public Unsaved unsaved; public bool touched, done, stuck; }
        sealed class Tree { public readonly List<Part> parts = new List<Part>(); public Exception error; }
        sealed class Model { public FileChange file; public Before before; public bool done; public Exception error; public readonly List<(ConversionItem item, AssetImporter.SourceAssetIdentifier inside)> items = new List<(ConversionItem, AssetImporter.SourceAssetIdentifier)>(); }

        /// <summary>A file as it was, kept in memory when there is no backup: what goes wrong in the middle of a run is still put back.</summary>
        sealed class Before
        {
            public byte[] own, meta;
            public static Before Of(FileChange file)
            {
                string on = FileUtil.GetPhysicalPath(file.path);
                return new Before { own = file.metaOnly ? null : File.ReadAllBytes(on), meta = File.ReadAllBytes(on + ".meta") };
            }
        }

        readonly IReadOnlyList<ConversionItem> _items;
        readonly ReplaceScope _scope;
        readonly CopyOutput _copies;
        readonly string _target;
        readonly DateTime _start;
        readonly bool _backup;
        readonly List<Tree> _trees = new List<Tree>();
        readonly Dictionary<ConversionItem, Part> _parts = new Dictionary<ConversionItem, Part>();
        readonly Dictionary<ConversionItem, Model> _models = new Dictionary<ConversionItem, Model>();
        readonly Dictionary<ConversionItem, MaterialNote> _notes = new Dictionary<ConversionItem, MaterialNote>();
        readonly Dictionary<string, bool> _locked = new Dictionary<string, bool>();                    // guid → only its .meta: read-only files the user lets us unlock
        readonly List<(string guid, bool metaOnly)> _unlocked = new List<(string, bool)>();            // by this run, without version control
        bool _begun, _ended, _closed, _held;

        /// <param name="items">All of the run, in its order: parents before their variants. Those the settings leave alone get their <see cref="ConversionItem.skip"/> here.</param>
        /// <param name="copies">For what can't be replaced.</param>
        /// <param name="target">The name of the shader, for the history.</param>
        /// <param name="settings">Null = those of the user.</param>
        public ReplaceOutput(IReadOnlyList<ConversionItem> items, ReplaceScope scope, CopyOutput copies, string target, DateTime start, ConverterSettings settings = null)
        {
            _items = items; _scope = scope; _copies = copies; _target = target; _start = start;
            settings ??= new ConverterSettings();
            _backup = settings.Backup.Value;
            var files = new HashSet<string>(scope.files);
            if (settings.CannotReplace.Value == (int)CannotReplaceChoice.Skip)
                foreach (var item in items) if (item.skip == SkipReason.None && !(Key(item, out string guid, out long id) && id == MaterialRef.kMain && files.Contains(guid))) item.skip = SkipReason.InModelOrPackage;
            var locked = scope.Paths.Where(p => FileLock.IsReadOnly(p.path, p.metaOnly)).ToList();
            if (locked.Count == 0) return;
            if (settings.ReadOnlyFiles.Value == (int)ReadOnlyChoice.Skip) LeaveLocked(new HashSet<string>(locked.Select(p => AssetDatabase.AssetPathToGUID(p.path))));
            // Unlocked in Begin, right before they are written: cancelled before that, they stay as they are.
            else foreach (var (path, metaOnly) in locked) _locked[AssetDatabase.AssetPathToGUID(path)] = metaOnly;
        }

        /// <summary>The read-only files among these. With version control a checkout, which also tells the others.</summary>
        void Unlock(IEnumerable<string> guids)
        {
            var files = guids.Distinct().Where(_locked.ContainsKey).Select(g => (guid: g, path: AssetDatabase.GUIDToAssetPath(g), metaOnly: _locked[g])).Where(f => FileLock.IsReadOnly(f.path, f.metaOnly)).ToList();
            if (files.Count == 0) return;
            if (UnityEditor.VersionControl.Provider.isActive) { AssetDatabase.MakeEditable(files.Select(f => f.metaOnly ? f.path + ".meta" : f.path).ToArray()); return; }
            foreach (var (guid, path, metaOnly) in files)
                try { FileLock.Unlock(new[] { (path, metaOnly) }); _unlocked.Add((guid, metaOnly)); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogException(e); }
        }

        bool WasLocked(string guid) => _unlocked.Any(u => u.guid == guid);

        /// <summary>What was unlocked and is not changed after all is read-only again. A checkout stays.</summary>
        void LockAgain(HashSet<string> changed)
        {
            foreach (var (guid, metaOnly) in _unlocked.Where(u => !changed.Contains(u.guid)))
                try { FileLock.Set(AssetDatabase.GUIDToAssetPath(guid), metaOnly, true); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); }
            _unlocked.Clear();
        }

        static bool Key(ConversionItem item, out string guid, out long id)
        {
            guid = null; id = 0;
            return item.source != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(item.source, out guid, out id);
        }

        /// <summary>A locked file keeps its whole tree of variants as it is, and a locked model all of its materials.</summary>
        void LeaveLocked(HashSet<string> locked)
        {
            var left = new HashSet<string>();
            foreach (var tree in _scope.files.GroupBy(g => _scope.TreeOf(g) is int n && n > 0 ? (object)n : g)) if (tree.Any(locked.Contains)) left.UnionWith(tree);
            foreach (var item in _items)
                if (item.skip == SkipReason.None && Key(item, out string guid, out long id) && (left.Contains(guid) || locked.Contains(guid) && _scope.inModels.Contains((guid, id)))) item.skip = SkipReason.ReadOnlyFile;
        }

        /// <summary>The backup. Null as long as nothing was replaced, and after <see cref="Close"/> if nothing was. Without a backup it is made in Close, and says so.</summary>
        public HistoryRecord Record { get; private set; }
        /// <summary>Some that were saved are as they were again, so textures made for them may have no user.</summary>
        public bool TookBack { get; private set; }
        public MaterialNote NoteOf(ConversionItem item) => _notes.TryGetValue(item, out var note) ? note : null;
        /// <summary>Its model has the new material now, and so has everything that takes it from there.</summary>
        public bool IsRemapped(ConversionItem item) => _models.TryGetValue(item, out var model) && model.done && model.items.Any(i => i.item == item);
        /// <summary>Files that could not be put back after a failure. They are in the history.</summary>
        public int Stuck => _parts.Values.Count(p => p.stuck);
        public bool IsInTree(ConversionItem item) => _parts.TryGetValue(item, out var part) && part.tree.parts.Count > 1;

        /// <summary>At least one tick before the first file is written.</summary>
        public void Hold() { _held = true; SelectionHold.Begin(); }

        // ── Before the first file changes ──

        /// <summary>All backups, before any file is written. One that can't be made leaves its tree as it is; the others go on (ui.md §6).</summary>
        public void Begin(IReadOnlyList<ConversionItem> items)
        {
            if (_begun) return;
            _begun = true;
            Hold();
            _copies.Begin(items);
            Exception noRecord = null;
            if (_backup)
                try { Record = BackupStore.Begin(HistoryKind.Replaced, _target, null, _start); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { noRecord = new IOException(T("ymcNoBackup"), e); }
            var byFile = new Dictionary<(string, long), ConversionItem>();
            foreach (var item in _items) if (Key(item, out string guid, out long id)) byFile[(guid, id)] = item;

            foreach (var group in _scope.files.GroupBy(g => _scope.TreeOf(g) is int n && n > 0 ? (object)n : g))
            {
                var tree = new Tree();
                _trees.Add(tree);
                foreach (string guid in group)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!byFile.TryGetValue((guid, MaterialRef.kMain), out var item)) { tree.error ??= Together(Path.GetFileNameWithoutExtension(path)); continue; }
                    if (item.state != ConversionState.Ready) tree.error ??= Together(item.source.name);
                    tree.parts.Add(_parts[item] = new Part { item = item, tree = tree, file = new FileChange { guid = guid, path = path, tree = _scope.TreeOf(guid) } });
                }
                tree.error ??= noRecord;
            }
            // Without a backup the models stay as they are, and their materials become copies.
            var models = noRecord != null ? new List<IGrouping<string, (string guid, long id)>>() : _scope.inModels.GroupBy(m => m.guid).ToList();
            Unlock(_trees.Where(t => t.error == null).SelectMany(t => t.parts).Select(p => p.file.guid).Concat(models.Select(m => m.Key)));

            foreach (var tree in _trees.Where(t => t.error == null))
            {
                // Only what this run unlocked: Unity gives a file made again at the same place the guid it had, so what the session remembers can be of another file.
                foreach (var part in tree.parts) part.file.readOnly = WasLocked(part.file.guid);
                var locked = tree.parts.FirstOrDefault(p => FileLock.IsReadOnly(p.file.path));
                if (locked != null) { tree.error = new UnauthorizedAccessException($"{locked.file.path} is read-only."); continue; }
                try { foreach (var part in tree.parts) part.before = Keep(part.item.source, part.file); }
                catch (Exception e) { tree.error = new IOException(T("ymcNoBackup"), e); }
            }
            foreach (var group in models)
            {
                var model = new Model { file = new FileChange { guid = group.Key, path = AssetDatabase.GUIDToAssetPath(group.Key), metaOnly = true, readOnly = WasLocked(group.Key) } };
                try
                {
                    if (FileLock.IsReadOnly(model.file.path, true)) throw new UnauthorizedAccessException($"{model.file.path}.meta is read-only.");
                    model.before = Keep(null, model.file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); continue; }
                foreach (var inside in group) if (byFile.TryGetValue(inside, out var item)) _models[item] = model;
            }
            if (Record != null) BackupStore.Save(Record);
        }

        /// <summary>The file as it is on the disk: into the backup, which is read back and compared, or only into memory when the user keeps none. What the user changed and did not save is taken when the file is written (<see cref="Overwrite"/>).</summary>
        Before Keep(Material source, FileChange file)
        {
            if (!_backup) { file.existed = true; return Before.Of(file); }
            BackupStore.Keep(Record, file);
            Record.files.Add(file);
            string locked = source == null ? null : BackupStore.LockedFolder(source);
            if (locked == null || Record.shaders.Any(s => s.path == locked)) return null;
            // Once nobody uses it any more ThryEditor may clean it up.
            var folder = new FolderChange { guid = AssetDatabase.AssetPathToGUID(locked), path = locked };
            BackupStore.Keep(Record, folder);
            Record.shaders.Add(folder);
            return null;
        }

        static InvalidOperationException Together(string name) => new InvalidOperationException(T("ymcTreeFailed", name));
        internal static void Note(ConversionItem item, string code, params string[] args) => item.report?.rows.Add(new ReportRow { kind = ReportKind.Warning, code = code, args = args });

        // ── One file, inside the asset editing of the run ──

        public Material Save(ConversionItem item)
        {
            if (!_begun) Begin(_items.Where(i => i.state == ConversionState.Ready).ToList());
            Hold();
            _notes[item] = MaterialNote.Of(item, _target);
            if (_parts.TryGetValue(item, out var part))
            {
                if (part.tree.error != null) throw part.tree.error;
                try { Overwrite(part); part.done = true; return item.source; }
                catch
                {
                    // Put back once everything is imported.
                    part.tree.error = Together(item.source.name);
                    throw;
                }
            }
            var inside = _models.TryGetValue(item, out var model) ? new AssetImporter.SourceAssetIdentifier(item.source) : default;
            var copy = _copies.Save(item);
            if (model != null) model.items.Add((item, inside)); else Note(item, "savedAsCopy");
            return copy;
        }

        void Overwrite(Part part)
        {
            Material original = part.item.source, fresh = part.item.result, parent = original.parent, variant = null;
            fresh.name = original.name;
            using (var saved = new SerializedObject(original))
            {
                var locks = saved.FindProperty("m_LockedProperties");
                if (locks != null && locks.propertyType == SerializedPropertyType.String && !string.IsNullOrEmpty(locks.stringValue)) Note(part.item, "locksDropped");
            }
            if (original.isVariant)
            {
                // Parents come first, so this one has its new values in memory by now.
                if (parent != null && part.tree.parts.Any(p => p.done && p.item.source == parent)) variant = VariantOf(parent, fresh);
                if (variant == null) Note(part.item, "variantSplit");
            }
            var made = variant != null ? variant : fresh;
            part.touched = true;
            try
            {
                // What the user changed and did not save is part of the original: saved now, as this file is written anyway, and so into the backup (Close).
                part.unsaved = Unsaved.Of(original);
                var flags = original.hideFlags;
                EditorUtility.CopySerialized(made, original);
                if (original.hideFlags != flags) original.hideFlags = flags;
                // Before the import, or URP or HDRP takes it for an old file and changes it.
                UnityUrp.StampVersion(original);
                UnityHdrp.StampVersion(original);
                MochieState.StampVersion(original);
                MaterialState.Save(original);
                // Steps from before belong to the old shader.
                Undo.ClearUndo(original);
            }
            finally { if (variant != null) Object.DestroyImmediate(variant); }
        }

        /// <summary>A variant of the parent that has all the values of the other one; only where they differ it has values of its own. Null when that can't be: the shader of a variant is always that of its parent.</summary>
        internal static Material VariantOf(Material parent, Material full)
        {
            if (parent.shader != full.shader) return null;
            // Made from the parent itself. Made from the shader, every value would count as changed (v1 §11.3).
            var made = new Material(parent) { name = full.name, hideFlags = HideFlags.HideAndDontSave };
            made.parent = parent;
            var wanted = new LiveMaterialAccess(full, false).CaptureNative(null);
            var to = new LiveMaterialAccess(made, true);
            var has = ByName(new LiveMaterialAccess(parent, false).CaptureNative(null).props);
            foreach (var prop in wanted.props) if (!has.TryGetValue(prop.name, out var own) || !Same(prop, own)) to.SetNative(prop);
            // What the parent has as well stays the parent's: a variant of a variant can count such values as its own.
            foreach (var prop in wanted.props) if (has.TryGetValue(prop.name, out var own) && Same(prop, own) && made.IsPropertyOverriden(prop.name)) made.RevertPropertyOverride(prop.name);

            SavedMaterial above = new SavedMaterial(parent), below = new SavedMaterial(full);
            foreach (string tag in above.tags.Keys.Where(t => !below.tags.ContainsKey(t)).ToList()) made.SetOverrideTag(tag, string.Empty);
            foreach (var tag in below.tags) if (!above.tags.TryGetValue(tag.Key, out string value) || value != tag.Value) made.SetOverrideTag(tag.Key, tag.Value);
            foreach (string pass in above.disabledPasses.Union(below.disabledPasses).ToList()) made.SetShaderPassEnabled(pass, !below.disabledPasses.Contains(pass));
            if (made.enableInstancing != full.enableInstancing) made.enableInstancing = full.enableInstancing;
            if (made.doubleSidedGI != full.doubleSidedGI) made.doubleSidedGI = full.doubleSidedGI;
            if (made.globalIlluminationFlags != full.globalIlluminationFlags) made.globalIlluminationFlags = full.globalIlluminationFlags;
            made.shaderKeywords = full.shaderKeywords;
            // −1 would mean the one of the parent.
            if (made.renderQueue != full.renderQueue) made.renderQueue = full.renderQueue;

            var result = ByName(new LiveMaterialAccess(made, false).CaptureNative(null).props);
            if (made.renderQueue == full.renderQueue && wanted.props.All(p => result.TryGetValue(p.name, out var own) && Same(p, own))) { made.hideFlags = HideFlags.None; return made; }
            Object.DestroyImmediate(made);
            return null;
        }

        /// <summary>A shader can declare a property twice (Poiyomi has _RimBlur two times); a material has one value for it.</summary>
        static Dictionary<string, NativeProp> ByName(IEnumerable<NativeProp> props)
        {
            var all = new Dictionary<string, NativeProp>();
            foreach (var prop in props) if (!all.ContainsKey(prop.name)) all.Add(prop.name, prop);
            return all;
        }

        static bool Same(NativeProp a, NativeProp b)
        {
            if (a.type == NativeType.Texture) return a.texture == b.texture && a.tiling == b.tiling && a.offset == b.offset;
            for (int i = 0; i < 4; i++) if (Mathf.Abs(a.value[i] - b.value[i]) > 1e-5f * Mathf.Max(1f, Mathf.Abs(a.value[i]))) return false;
            return true;
        }

        // ── After the import ──

        /// <summary>Puts back the trees where one part failed, and gives models their new materials, all of them in one import. The files that were written are not read again (FB §1.5 P8).</summary>
        public void End()
        {
            if (_ended) return;
            _ended = true;
            // Copies that go wrong must not keep the trees from being put back.
            try { _copies.End(); }
            finally
            {
                foreach (var tree in _trees.Where(t => t.parts.Any(p => p.touched)))
                {
                    var left = tree.parts.FirstOrDefault(p => !p.done);
                    if (left == null) continue;
                    // Without an error only when the run stopped in the middle.
                    tree.error ??= Together(left.item.source.name);
                    PutBack(tree, tree.parts.Any(p => p.item.state == ConversionState.Failed) ? ConversionState.Failed : ConversionState.Cancelled);
                }
                RemapAll();
            }
        }

        /// <summary>A whole tree as it was. What can't be put back stays in the history, with its backup.</summary>
        void PutBack(Tree tree, ConversionState state)
        {
            TookBack = true;
            var touched = tree.parts.Where(p => p.touched).ToList();
            foreach (var part in touched)
                try { Restore(part.file, part.before, BackupStore.PathOf(part.file)); }
                catch (Exception e) { part.stuck = true; Debug.LogException(new IOException(Record != null ? $"{part.file.path} could not be put back. Its backup is in {Record.folder}." : $"{part.file.path} could not be put back.", e), part.item.source); }
            foreach (var part in touched.Where(p => !p.stuck))
                try
                {
                    if (part.item.source != null) EditorUtility.ClearDirty(part.item.source);
                    MaterialState.Import(part.file.path);
                    MaterialState.MatchFile(part.file.path);
                    // The file is as it was on the disk; what the user had not saved is in memory again, still unsaved.
                    part.unsaved?.Again();
                }
                catch (Exception e) { Debug.LogException(e, part.item.source); }
            foreach (var part in tree.parts.Where(p => p.done)) { part.done = false; Fail(part.item, state, tree.error); }
        }

        void Restore(FileChange file, Before before, string path)
        {
            if (before != null) BackupStore.Write(path, before.own, before.meta);
            else BackupStore.PutBack(Record, file, path);
        }

        static void Fail(ConversionItem item, ConversionState state, Exception error) { item.state = state; item.error = state == ConversionState.Failed ? error : null; item.result = null; }

        /// <summary>Models are imported once, together, each with all its new materials. What was inside them is gone afterwards.</summary>
        void RemapAll()
        {
            var models = _models.Values.Distinct().ToList();
            foreach (var model in models) model.items.RemoveAll(i => i.item.state != ConversionState.Saved || i.item.result == null);
            models.RemoveAll(m => m.items.Count == 0);
            if (models.Count == 0) return;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var model in models)
                    try
                    {
                        string path = BackupStore.PathOf(model.file);
                        var importer = AssetImporter.GetAtPath(path);
                        foreach (var (item, inside) in model.items) importer.AddRemap(inside, item.result);
                        EditorUtility.SetDirty(importer);
                        AssetDatabase.WriteImportSettingsIfDirty(path);
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                    }
                    catch (Exception e) { model.error = e; }
            }
            finally { AssetDatabase.StopAssetEditing(); }
            foreach (var model in models) Took(model);
        }

        void Took(Model model)
        {
            string path = BackupStore.PathOf(model.file);
            if (model.error == null)
            {
                var map = AssetImporter.GetAtPath(path)?.GetExternalObjectMap();
                if (map != null && model.items.All(i => map.TryGetValue(i.inside, out var now) && now == i.item.result)) { model.done = true; return; }
                model.error = new IOException($"{path} did not take the new materials.");
            }
            Debug.LogException(model.error);
            TookBack = true;
            try { Restore(model.file, model.before, path); MaterialState.Import(path); }
            // It stays in the history then.
            catch (Exception again) { model.done = true; Debug.LogException(again); return; }
            foreach (var (item, _) in model.items)
            {
                AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(item.result));
                Fail(item, ConversionState.Failed, model.error);
            }
        }

        // ── The end ──

        /// <summary>After the last material, or where the user stopped. Backups of files that are as they were go; without a backup the record only says what was done. Files unlocked for nothing are locked again.</summary>
        public void Close()
        {
            if (_closed) return;
            _closed = true;
            var changed = new HashSet<FileChange>();
            try
            {
                if (_begun) End();
            }
            finally
            {
                try { Settle(changed); }
                finally
                {
                    LockAgain(new HashSet<string>(changed.Select(f => f.guid)));
                    foreach (var part in _parts.Values) part.unsaved?.Dispose();
                }
            }
        }

        void Settle(HashSet<FileChange> changed)
        {
            changed.UnionWith(_parts.Values.Where(p => p.done || p.stuck).Select(p => p.file).Concat(_models.Values.Where(m => m.done).Select(m => m.file)));
            if (!_backup)
            {
                if (changed.Count == 0) return;
                try
                {
                    Record = BackupStore.Begin(HistoryKind.Replaced, _target, null, _start);
                    Record.noBackup = true;
                    Record.files.AddRange(changed);
                    // At once: when no material was saved, nothing else writes it down (BackupStore.Complete).
                    BackupStore.Save(Record);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); }
                return;
            }
            if (Record == null) return;
            // What the user had not saved belongs to the original (Overwrite).
            foreach (var part in _parts.Values.Where(p => (p.done || p.stuck) && p.unsaved != null))
                try { BackupStore.Keep(Record, part.file, part.unsaved.saved); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); }
            // A backup goes only once its file is as in it: one that was written and not put back, as something stopped half way, keeps it.
            changed.UnionWith(Record.files.Where(f => !changed.Contains(f) && !IsAsKept(f)));
            BackupStore.Drop(Record, Record.files.Where(f => !changed.Contains(f)).ToList());
            if (Record.files.Count > 0) return;
            try { BackupStore.Delete(Record); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); }
            Record = null;
        }

        bool IsAsKept(FileChange file)
        {
            try { return BackupStore.IsAsKept(Record, file, BackupStore.PathOf(file)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
        }

        /// <summary>Gives the selection back.</summary>
        public void Dispose()
        {
            Close();
            if (!_held) return;
            _held = false;
            SelectionHold.End();
        }
    }

    /// <summary>Changes the user made to an asset and did not save, in a file that is about to be written over. They are saved first, so a backup can have them;
    /// put back, the file is as it was on the disk and the changes are in memory again, still unsaved.</summary>
    internal sealed class Unsaved : IDisposable
    {
        readonly Object _asset, _copy;
        readonly string _path;
        /// <summary>The file with them.</summary>
        public readonly byte[] saved;

        Unsaved(Object asset, Object copy, string path, byte[] saved) { _asset = asset; _copy = copy; _path = path; this.saved = saved; }

        /// <summary>Null when nothing is unsaved.</summary>
        public static Unsaved Of(Object asset)
        {
            if (asset == null || !EditorUtility.IsDirty(asset)) return null;
            string path = AssetDatabase.GetAssetPath(asset);
            // Only a material can be kept in memory as a whole; anything else has them in the saved file only.
            Object copy = null;
            if (asset is Material material) { copy = Object.Instantiate(material); copy.name = material.name; copy.hideFlags = HideFlags.HideAndDontSave; }
            try
            {
                AssetDatabase.SaveAssetIfDirty(asset);
                return new Unsaved(asset, copy, path, File.ReadAllBytes(FileUtil.GetPhysicalPath(path)));
            }
            catch { if (copy != null) Object.DestroyImmediate(copy); throw; }
        }

        /// <summary>Once the file was put back and read again.</summary>
        public void Again()
        {
            if (_asset == null) return;
            if (_copy == null)
            {
                File.WriteAllBytes(FileUtil.GetPhysicalPath(_path), saved);
                MaterialState.Import(_path);
                return;
            }
            var flags = _asset.hideFlags;
            EditorUtility.CopySerialized(_copy, _asset);
            if (_asset.hideFlags != flags) _asset.hideFlags = flags;
            EditorUtility.SetDirty(_asset);
        }

        public void Dispose() { if (_copy != null) Object.DestroyImmediate(_copy); }
    }
}
