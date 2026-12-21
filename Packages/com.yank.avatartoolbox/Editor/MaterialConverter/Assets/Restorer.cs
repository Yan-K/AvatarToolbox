using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using static YanK.MaterialConverter.Texts;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>What stands in the way of restoring, and what the user has to decide.</summary>
    internal sealed class RestoreCheck
    {
        /// <summary>Files somebody has changed since then.</summary>
        public readonly List<FileChange> changed = new List<FileChange>();
        public readonly List<(string path, bool metaOnly)> readOnly = new List<(string, bool)>();
        /// <summary>Paths of closed scenes that use the new materials.</summary>
        public readonly List<string> scenes = new List<string>();
    }

    internal sealed class RestoreResult
    {
        public HistoryRecord record;                               // takes the restoring back; null = nothing was changed
        public int done;                                           // materials that are as they were
        public int failed;                                         // files and components
        public int used;                                           // new files that stay, as something still needs them
        public int gone;                                           // models the user has deleted since then
        public Exception error;                                    // why it stopped. With a record, some of it was done before
    }

    /// <summary>Takes a conversion back, whatever it was: files get the bytes they had, components their materials, and what the conversion made is removed unless something else uses it. Before that the present state is kept as a record of its own.</summary>
    internal static class Restorer
    {
        /// <summary>Where a file is now; null when it is gone.</summary>
        static string Now(string guid)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            return !string.IsNullOrEmpty(path) && File.Exists(FileUtil.GetPhysicalPath(path)) && AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) == guid ? path : null;
        }

        static bool IsMaterial(FileChange file) => !file.metaOnly && file.path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase);
        /// <summary>Has something that is not in its file. The inspector of a pipeline can set what a material has already: that only makes it dirty.</summary>
        static bool IsDirty(string path)
        {
            if (!AssetDatabase.IsMainAssetAtPathLoaded(path)) return false;
            var asset = AssetDatabase.LoadMainAssetAtPath(path);
            return EditorUtility.IsDirty(asset) && !(asset is Material material && AsInFile(material, path));
        }

        static bool AsInFile(Material material, string path)
        {
            var parts = Array.Empty<Object>();
            // From a copy: the file itself belongs to the asset that is loaded.
            string copy = FileUtil.GetUniqueTempPathInProject() + ".mat";
            try
            {
                File.Copy(FileUtil.GetPhysicalPath(path), copy);
                File.SetAttributes(copy, FileAttributes.Normal);
                parts = InternalEditorUtility.LoadSerializedFileAndForget(copy) ?? parts;
                var inFile = parts.OfType<Material>().ToList();
                return inFile.Count == 1 && MaterialState.Same(material, inFile[0]);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                foreach (var part in parts) if (part != null) Object.DestroyImmediate(part);
                try { if (File.Exists(copy)) File.Delete(copy); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // ── Looking ──

        public static RestoreCheck Check(HistoryRecord record)
        {
            var check = new RestoreCheck();
            foreach (var file in record.files)
            {
                string path = Now(file.guid);
                if (path == null || file.existed && BackupStore.IsAsKept(record, file, path) && !IsDirty(path)) continue;
                if (FileLock.IsReadOnly(path, file.metaOnly)) check.readOnly.Add((path, file.metaOnly));
                if (file.gone || string.IsNullOrEmpty(file.left) || file.left != BackupStore.Hash(path, file.metaOnly) || IsDirty(path)) check.changed.Add(file);
            }
            foreach (var slot in record.slots.Where(s => string.IsNullOrEmpty(s.scene)))
            {
                var owner = SlotFinder.Find(slot);
                string path = owner != null && EditorUtility.IsPersistent(owner) ? AssetDatabase.GetAssetPath(owner) : null;
                if (path != null && FileLock.IsReadOnly(path) && !check.readOnly.Contains((path, false))) check.readOnly.Add((path, false));
            }
            // A scene that was closed without saving still has the old materials.
            foreach (var group in record.slots.Where(s => !string.IsNullOrEmpty(s.scene)).GroupBy(s => s.scene))
            {
                string path = Now(group.Key);
                if (path == null || SceneManager.GetSceneByPath(path).isLoaded) continue;
                var uses = new HashSet<string>(AssetDatabase.GetDependencies(path, false).Select(AssetDatabase.AssetPathToGUID));
                if (group.SelectMany(s => s.after).Any(m => uses.Contains(m.guid))) check.scenes.Add(path);
            }
            return check;
        }

        /// <summary>The changed files, and the variants and parents that only go together with them.</summary>
        static HashSet<FileChange> WithTrees(HistoryRecord record, List<FileChange> changed)
        {
            var trees = new HashSet<int>(changed.Where(f => f.tree > 0).Select(f => f.tree));
            return new HashSet<FileChange>(changed.Concat(record.files.Where(f => trees.Contains(f.tree))));
        }

        // ── Restoring ──

        /// <param name="skipChanged">Files changed since then stay as they are, and what uses them goes on using them.</param>
        public static RestoreResult Restore(HistoryRecord record, bool skipChanged, Action<int, int> progress = null)
        {
            var result = new RestoreResult();
            if (PlayMode.IsOn) { result.error = new InvalidOperationException(T("ymcPlayMode")); return result; }
            // The originals are converted and nothing has them as they were; deleting only the rest would leave them without their textures.
            if (record.noBackup) { result.error = new InvalidOperationException(T("ymcNoBackupKept")); return result; }
            var guids = new List<string>();
            var locks = new List<(string path, bool metaOnly)>();
            SelectionHold.Begin();
            try { new Work(record, skipChanged, result, guids, locks, progress).Run(); }
            catch (Exception e) { result.error = e; Debug.LogException(e); }
            // Locked only after the last look at the files, which reads each through a copy that would be locked as well.
            finally { SelectionHold.End(() => { MaterialState.MatchFiles(guids); LockAgain(locks); }); }
            return result;
        }

        static void LockAgain(List<(string path, bool metaOnly)> files)
        {
            foreach (var (path, metaOnly) in files)
                try { FileLock.Set(path, metaOnly, true); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); }
        }

        sealed class Work
        {
            readonly HistoryRecord _record, _undo;
            readonly RestoreResult _result;
            readonly List<string> _written;                        // guids, and so in the two below
            readonly List<(string path, bool metaOnly)> _locks;    // to be read-only again, as the user had them
            readonly Action<int, int> _progress;
            readonly HashSet<FileChange> _skipped;
            readonly List<(FileChange then, FileChange now)> _files = new List<(FileChange, FileChange)>();
            readonly HashSet<string> _failed = new HashSet<string>(), _back = new HashSet<string>();

            public Work(HistoryRecord record, bool skipChanged, RestoreResult result, List<string> written, List<(string, bool)> locks, Action<int, int> progress)
            {
                _record = record; _result = result; _written = written; _locks = locks; _progress = progress;
                _skipped = skipChanged ? WithTrees(record, Check(record).changed) : new HashSet<FileChange>();
                _undo = BackupStore.Begin(HistoryKind.Restored, record.from, record.to);
            }

            public void Run()
            {
                try { KeepAll(); }
                catch { BackupStore.Delete(_undo); throw; }

                bool through = false;
                try { PutBackAll(); through = true; }
                // Whatever stopped it, what was done by then can be taken back.
                finally { Finish(through); }
            }

            void PutBackAll()
            {
                foreach (var shader in _record.shaders.Where(s => s.existed)) Guarded(() => BackupStore.PutBack(_record, shader));
                int count = 0, total = _files.Count(f => f.then.existed);
                // Variants go back with their parents or not at all.
                foreach (var group in _files.Where(f => f.then.existed).OrderBy(f => Turn(f.then)).GroupBy(f => f.then.tree > 0 ? (object)f.then.tree : f.then).ToList()) { _progress?.Invoke(count, total); PutBack(group.ToList()); count += group.Count(); }
                foreach (var slot in _record.slots) Guarded(() => PutBack(slot));
                foreach (var change in _record.components) Guarded(() => PutBack(change));
                RemoveMade();
            }

            /// <summary>One that can't be put back must not stop the others.</summary>
            void Guarded(Action go)
            {
                try { go(); }
                catch (Exception e) { Debug.LogException(e); _result.failed++; }
            }

            void Finish(bool through)
            {
                foreach (var file in _undo.files) if (!file.gone) file.left = BackupStore.Hash(file.path, file.metaOnly);

                // What was made and stays can go another time, once nothing needs it any more.
                bool all = through && _skipped.Count == 0 && _result.failed == 0 && _result.used == 0;
                var left = new HashSet<string>(_skipped.Where(IsMaterial).Select(f => f.guid).Concat(_failed));
                foreach (var note in _record.materials.Where(m => !left.Contains(m.source.guid) && !left.Contains(m.result.guid) && (through || _back.Contains(m.source.guid)))) _undo.materials.Add(note.Reversed());
                _result.done = _undo.materials.Count;
                if (all) { _record.restored = true; BackupStore.Save(_record); }
                if (_undo.files.Count == 0 && _undo.slots.Count == 0 && _undo.shaders.Count == 0 && _undo.components.Count == 0) { BackupStore.Delete(_undo); return; }
                _result.record = _undo;
                BackupStore.KeepLoose(_undo);
                BackupStore.Save(_undo);
            }

            /// <summary>Textures before the materials that use them, materials before the models that do.</summary>
            static int Turn(FileChange file) => file.metaOnly ? 2 : IsMaterial(file) ? 1 : 0;

            /// <summary>The present state of everything that will change goes into the backup before the first of it does.</summary>
            void KeepAll()
            {
                foreach (var model in _record.files.Where(f => f.metaOnly && f.existed && Now(f.guid) == null))
                {
                    // Only its settings are in the backup, and they are nothing without it. Should the model come back it still wants the new materials.
                    _result.gone++;
                    _skipped.Add(model);
                    var made = new HashSet<string>(_record.materials.Where(m => m.source.guid == model.guid).Select(m => m.result.guid));
                    _skipped.UnionWith(_record.files.Where(f => !f.existed && made.Contains(f.guid)));
                }
                foreach (var then in _record.files)
                {
                    if (_skipped.Contains(then)) continue;
                    string path = Now(then.guid);
                    if (path == null && !then.existed) continue;
                    if (path != null && then.existed && !IsDirty(path) && BackupStore.IsAsKept(_record, then, path)) continue;
                    var now = new FileChange { guid = then.guid, path = path ?? FreePath(then.path), tree = then.tree, metaOnly = then.metaOnly, readOnly = then.readOnly };
                    if (path != null)
                    {
                        if (FileLock.IsReadOnly(path, then.metaOnly)) throw new UnauthorizedAccessException($"{path} is read-only.");
                        // As it is on the disk. Edits that were not saved yet are taken when the file is written (PutBack).
                        BackupStore.Keep(_undo, now);
                    }
                    _undo.files.Add(now);
                    _files.Add((then, now));
                }
                BackupStore.Save(_undo);
            }

            /// <summary>The user has deleted the file, and something else can be in its place by now.</summary>
            static string FreePath(string path)
            {
                string start = path.Substring(0, path.Length - Path.GetExtension(path).Length), end = Path.GetExtension(path);
                for (int i = 1; File.Exists(FileUtil.GetPhysicalPath(path)) || File.Exists(FileUtil.GetPhysicalPath(path) + ".meta"); i++) path = $"{start} {i}{end}";
                return path;
            }

            void PutBack(List<(FileChange then, FileChange now)> files)
            {
                var unsaved = new List<(FileChange now, Unsaved edits)>();
                try
                {
                    foreach (var (then, now) in files)
                    {
                        string folder = Path.GetDirectoryName(now.path).Replace('\\', '/');
                        if (!now.existed && !AssetDatabase.IsValidFolder(folder) && !OutputFolder.Ensure(folder)) throw new IOException($"{folder} could not be created.");
                        if (AssetDatabase.IsMainAssetAtPathLoaded(now.path))
                        {
                            var asset = AssetDatabase.LoadMainAssetAtPath(now.path);
                            // Edits that were not saved yet belong to the present state; saved only now that this file is written.
                            if (now.existed && Unsaved.Of(asset) is Unsaved edits) unsaved.Add((now, edits));
                            EditorUtility.ClearDirty(asset);
                        }
                        BackupStore.PutBack(_record, then, now.path);
                    }
                    Read(files);
                    foreach (var (then, now) in files) if (then.readOnly) _locks.Add((now.path, then.metaOnly));
                    _back.UnionWith(files.Select(f => f.then.guid));
                    foreach (var (now, edits) in unsaved)
                        try { BackupStore.Keep(_undo, now, edits.saved); }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); }
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    _result.failed += files.Count;
                    _failed.UnionWith(files.Select(f => f.then.guid));
                    // All of them as they were before, rather than one half of each.
                    foreach (var (_, now) in files)
                        try { if (now.existed) BackupStore.PutBack(_undo, now, now.path); else AssetDatabase.DeleteAsset(now.path); }
                        catch (Exception again) { Debug.LogException(new IOException($"{now.path} could not be put back. Its backup is in {_undo.folder}.", again)); return; }
                    try { Read(files.Where(f => f.now.existed)); } catch (Exception again) { Debug.LogException(again); }
                    foreach (var (_, edits) in unsaved) try { edits.Again(); } catch (Exception again) { Debug.LogException(again); }
                    BackupStore.Drop(_undo, files.Select(f => f.now).ToList());
                }
                finally { foreach (var (_, edits) in unsaved) edits.Dispose(); }
            }

            /// <summary>Parents first: a variant only sees what its parent has once that was imported.</summary>
            void Read(IEnumerable<(FileChange then, FileChange now)> files)
            {
                foreach (var (_, now) in files.ToList())
                {
                    MaterialState.Import(now.path);
                    if (!IsMaterial(now)) continue;
                    if (AssetDatabase.AssetPathToGUID(now.path, AssetPathToGUIDOptions.OnlyExistingAssets) != now.guid) throw new IOException($"{now.path} could not be imported.");
                    MaterialState.MatchFile(now.path);
                    var asset = AssetDatabase.LoadAssetAtPath<Material>(now.path);
                    if (asset != null) Undo.ClearUndo(asset);
                    if (!_written.Contains(now.guid)) _written.Add(now.guid);
                }
            }

            // ── Components ──

            void PutBack(SlotChange slot)
            {
                // A copy that the user has worked on stays, also where it is in use.
                if (slot.after.Any(m => _skipped.Any(f => f.guid == m.guid))) return;
                var owner = SlotFinder.Find(slot);
                if (owner == null) return;
                var own = SlotFinder.OwnOf(owner, slot.property);
                Material[] now, to;
                if (string.IsNullOrEmpty(slot.property))
                {
                    if (!(owner is Renderer renderer)) return;
                    now = renderer.sharedMaterials;
                    to = now.Length == slot.after.Length && now.Select((m, i) => slot.after[i].Is(m)).All(same => same) ? Load(slot.before, now) : OneByOne(slot, now);
                    if (to == null || to.SequenceEqual(now)) return;
                    renderer.sharedMaterials = to;
                }
                else using (var saved = new SerializedObject(owner))
                {
                    var at = saved.FindProperty(slot.property);
                    if (at == null || at.propertyType != SerializedPropertyType.ObjectReference || !slot.after[0].Is(at.objectReferenceValue as Material)) return;
                    now = new[] { at.objectReferenceValue as Material };
                    to = Load(slot.before, now);
                    if (to == null) return;
                    at.objectReferenceValue = to[0];
                    // Not a step of undo: going back one more would bring a material that is gone by then.
                    saved.ApplyModifiedPropertiesWithoutUndo();
                }
                // Nor the steps from before: Ctrl+Z, Ctrl+Y would bring back the copies, which are deleted by then.
                Undo.ClearUndo(owner);
                // Before anything else, as that can go wrong.
                var back = slot.Reversed();
                back.before = now.Select(MaterialRef.Of).ToArray(); back.after = to.Select(MaterialRef.Of).ToArray();
                back.ofPrefab = own != null; back.own = own;
                _undo.slots.Add(back);

                EditorUtility.SetDirty(owner);
                if (EditorUtility.IsPersistent(owner))
                {
                    AssetDatabase.SaveAssetIfDirty(owner);
                    // So that Unity knows what the file uses now.
                    AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(owner));
                }
                else
                {
                    if (PrefabUtility.IsPartOfPrefabInstance(owner))
                    {
                        PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
                        SlotFinder.FollowPrefab(owner, slot);
                    }
                    EditorSceneManager.MarkSceneDirty(owner.gameObject.scene);
                }
            }

            /// <summary>Null when one of them is gone: an empty slot would be worse than the new material.</summary>
            static Material[] Load(MaterialRef[] refs, Material[] now)
            {
                var found = refs.Select(r => r.Load()).ToArray();
                return found.Where((m, i) => m == null && !refs[i].IsNone).Any() ? null : found;
            }

            /// <summary>The user has changed the slots since then: only those that still have what the conversion put there.</summary>
            Material[] OneByOne(SlotChange slot, Material[] now)
            {
                var to = now.ToArray();
                for (int i = 0; i < now.Length; i++)
                {
                    if (now[i] == null || !slot.after.Any(m => m.Is(now[i]))) continue;
                    var old = _record.materials.FirstOrDefault(m => m.result.Is(now[i]) && slot.before.Any(m.source.Same))?.source.Load();
                    if (old != null) to[i] = old;
                }
                return to;
            }

            // ── Components the families put on objects ──

            void PutBack(ComponentChange change)
            {
                if (!change.added) { PutOn(change); return; }
                var component = SlotFinder.Find(change.live, change.owner, change.scene, change.place);
                if (component == null || component.GetType().AssemblyQualifiedName != change.type || StillNeeds(component.gameObject)) return;
                var back = ComponentChange.Of(component);
                back.added = false; back.owner = back.place = string.Empty; back.live = null; back.values = EditorJsonUtility.ToJson(component);
                _undo.components.Add(back);
                var holder = component.gameObject;
                Undo.ClearUndo(component);
                Object.DestroyImmediate(component);
                EditorSceneManager.MarkSceneDirty(holder.scene);
            }

            /// <summary>Taking back a restore: the component comes again, with the values it had.</summary>
            void PutOn(ComponentChange change)
            {
                var holder = SlotFinder.Find(change.liveHolder, change.holder, change.scene, change.holderPlace);
                var type = string.IsNullOrEmpty(change.type) ? null : Type.GetType(change.type);
                if (holder == null || type == null) return;
                var component = holder.gameObject.AddComponent(type);
                if (component == null) return;
                if (!string.IsNullOrEmpty(change.values)) EditorJsonUtility.FromJsonOverwrite(change.values, component);
                _undo.components.Add(ComponentChange.Of(component));
                EditorSceneManager.MarkSceneDirty(holder.gameObject.scene);
            }

            /// <summary>An object below it still has a material of this conversion, one the user kept or that could not go back.</summary>
            bool StillNeeds(GameObject root) => root.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Any(m => m != null && _record.materials.Any(n => n.result != null && n.result.Is(m) && !_back.Contains(n.result.guid)));

            // ── What the conversion made ──

            void RemoveMade()
            {
                var made = _files.Where(f => !f.then.existed).Select(f => f.now).ToList();
                var shaders = _record.shaders.Where(s => !s.existed && Directory.Exists(FileUtil.GetPhysicalPath(s.path))).ToList();
                if (made.Count == 0 && shaders.Count == 0) return;
                var used = StillUsed(made.Select(f => f.path).ToList(), shaders.Select(s => s.path).ToList());
                foreach (var file in made) file.gone = !used.Contains(file.path) && AssetDatabase.DeleteAsset(file.path);
                var staying = made.Where(f => !f.gone).ToList();
                _result.used += staying.Count;
                BackupStore.Drop(_undo, staying);
                foreach (var shader in shaders)
                {
                    if (used.Contains(shader.path)) continue;
                    var now = new FolderChange { guid = shader.guid, path = shader.path };
                    try { BackupStore.Keep(_undo, now); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); continue; }
                    if (AssetDatabase.DeleteAsset(shader.path)) _undo.shaders.Add(now);
                }
                foreach (string folder in _record.folders.OrderByDescending(f => f.Length))
                    if (AssetDatabase.IsValidFolder(folder) && !Directory.EnumerateFileSystemEntries(FileUtil.GetPhysicalPath(folder)).Any()) AssetDatabase.DeleteAsset(folder);
            }

            /// <summary>Which of these files and folders something else needs: another file, as it is saved or as it is now, or an open scene.</summary>
            static HashSet<string> StillUsed(List<string> files, List<string> folders)
            {
                string Mine(string path) => files.Contains(path) ? path : folders.FirstOrDefault(f => path.StartsWith(f + "/", StringComparison.Ordinal));
                var used = new HashSet<string>();
                void Add(IEnumerable<string> paths) { foreach (string path in paths) if (Mine(path) is string mine) used.Add(mine); }

                // Unity has this in its database, nothing is loaded for it.
                Add(AssetDatabase.GetDependencies(AssetDatabase.GetAllAssetPaths().Where(p => (p.StartsWith("Assets/", StringComparison.Ordinal) || p.StartsWith("Packages/", StringComparison.Ordinal)) && !AssetDatabase.IsValidFolder(p) && Mine(p) == null).ToArray(), false));
                var roots = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded).SelectMany(s => s.GetRootGameObjects()).Cast<Object>().ToList();
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                if (stage != null) roots.Add(stage.prefabContentsRoot);
                roots.AddRange(SceneSky.All());
                // Other assets that were changed and not saved yet. Those in question are no reason to stay themselves.
                roots.AddRange(Resources.FindObjectsOfTypeAll<Object>().Where(o => o != null && EditorUtility.IsPersistent(o) && EditorUtility.IsDirty(o) && Mine(AssetDatabase.GetAssetPath(o)) == null));
                Add(EditorUtility.CollectDependencies(roots.ToArray()).Where(o => o != null).Select(AssetDatabase.GetAssetPath).Distinct());
                // A material that stays needs its textures.
                for (int before = -1; before != used.Count;)
                {
                    before = used.Count;
                    Add(AssetDatabase.GetDependencies(used.Where(files.Contains).ToArray(), false));
                }
                return used;
            }
        }
    }

    internal static class SceneSky
    {
        /// <summary>The sky materials of all open scenes. RenderSettings itself only tells that of the active one.</summary>
        public static List<Material> All()
        {
            var found = new HashSet<Material> { RenderSettings.skybox };
            foreach (var settings in Resources.FindObjectsOfTypeAll<RenderSettings>())
                using (var saved = new SerializedObject(settings)) found.Add(saved.FindProperty("m_SkyboxMaterial")?.objectReferenceValue as Material);
            return found.Where(m => m != null).ToList();
        }
    }

    /// <summary>Finds a component again, also after the scene was closed or the scripts were loaded anew.</summary>
    internal static class SlotFinder
    {
        /// <param name="own">From <see cref="OwnOf"/>, asked before the change.</param>
        public static SlotChange Of(Component owner, string property, IEnumerable<Material> before, IEnumerable<Material> after, string[] own)
        {
            bool inScene = !EditorUtility.IsPersistent(owner);
            return new SlotChange
            {
                live = owner, owner = GlobalObjectId.GetGlobalObjectIdSlow(owner).ToString(), property = property ?? string.Empty,
                scene = inScene ? AssetDatabase.AssetPathToGUID(owner.gameObject.scene.path) : string.Empty, place = inScene ? PlaceOf(owner) : string.Empty,
                before = before.Select(MaterialRef.Of).ToArray(), after = after.Select(MaterialRef.Of).ToArray(), ofPrefab = own != null, own = own
            };
        }

        // ── Prefab instances ──

        /// <summary>Where a component of a prefab instance has materials of its own: property paths. Null when it is no instance.</summary>
        public static string[] OwnOf(Component owner, string property)
        {
            if (EditorUtility.IsPersistent(owner) || !PrefabUtility.IsPartOfPrefabInstance(owner)) return null;
            using (var saved = new SerializedObject(owner)) return Places(saved, property).Where(p => p.prefabOverride).Select(p => p.propertyPath).ToArray();
        }

        static List<SerializedProperty> Places(SerializedObject saved, string property)
        {
            var slots = saved.FindProperty(string.IsNullOrEmpty(property) ? "m_Materials" : property);
            if (slots == null) return new List<SerializedProperty>();
            if (!slots.isArray) return new List<SerializedProperty> { slots };
            return Enumerable.Range(0, slots.arraySize).Select(slots.GetArrayElementAtIndex).Prepend(slots.FindPropertyRelative("Array.size")).ToList();
        }

        /// <summary>An instance that only had the materials of its prefab before has them from there again, and not as its own ones that happen to be the same. To be called once it has the right ones.</summary>
        public static void FollowPrefab(Component owner, SlotChange slot)
        {
            var prefab = slot.ofPrefab && !EditorUtility.IsPersistent(owner) ? PrefabUtility.GetCorrespondingObjectFromSource(owner) : null;
            if (prefab == null) return;
            List<string> same;
            using (var saved = new SerializedObject(owner))
            using (var from = new SerializedObject(prefab))
                same = Places(saved, slot.property).Where(p => p.prefabOverride && Array.IndexOf(slot.own ?? Array.Empty<string>(), p.propertyPath) < 0
                    && from.FindProperty(p.propertyPath) is SerializedProperty there && SerializedProperty.DataEquals(there, p)).Select(p => p.propertyPath).ToList();
            foreach (string path in same)
                using (var saved = new SerializedObject(owner)) PrefabUtility.RevertPropertyOverride(saved.FindProperty(path), InteractionMode.AutomatedAction);
        }

        // ── Finding it again ──

        /// <summary>Null when it is not there, or its scene is not open.</summary>
        public static Component Find(SlotChange slot) => Find(slot.live, slot.owner, slot.scene, slot.place);

        /// <param name="owner">GlobalObjectId.</param>
        /// <param name="scene">Guid; empty = any open one.</param>
        public static Component Find(Component live, string owner, string scene, string place)
        {
            if (live != null) return live;
            if (GlobalObjectId.TryParse(owner, out var id) && GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is Component found && found != null) return found;
            if (string.IsNullOrEmpty(place)) return null;
            var roots = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt).Where(s => s.isLoaded && (string.IsNullOrEmpty(scene) || AssetDatabase.AssetPathToGUID(s.path) == scene)).SelectMany(s => s.GetRootGameObjects());
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null) roots = roots.Append(stage.prefabContentsRoot);
            var all = roots.SelectMany(r => r.GetComponentsInChildren<Component>(true)).Where(c => c != null && PlaceOf(c) == place).Take(2).ToList();
            // Two at the same place: nobody can tell which one it was.
            return all.Count == 1 ? all[0] : null;
        }

        /// <summary>The names down to it, the type, and which one of that type.</summary>
        internal static string PlaceOf(Component c)
        {
            string way = c.GetType().FullName + " " + Array.IndexOf(c.GetComponents(c.GetType()), c);
            for (var at = c.transform; at != null; at = at.parent) way = (at.parent == null ? at.name : at.GetSiblingIndex() + " " + at.name) + "/" + way;
            return way;
        }
    }
}
