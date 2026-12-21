using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    internal enum HistoryKind { Copies, Replaced, Restored }

    /// <summary>A material by its guid, so that it is found again in another session.</summary>
    [Serializable]
    internal sealed class MaterialRef
    {
        public const long kMain = 2100000;

        public string guid;                                        // empty = none, or one without a file
        public long id;
        public bool loose;                                         // it has no file, so only this session knows it
        [NonSerialized] Material _live;

        public static MaterialRef Of(Material material)
        {
            var made = new MaterialRef { _live = material };
            if (material == null) return made;
            if (EditorUtility.IsPersistent(material) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string guid, out long id)) { made.guid = guid; made.id = id; }
            else made.loose = true;
            return made;
        }

        /// <summary>An empty slot. Not the same as a material that can't be found.</summary>
        public bool IsNone => string.IsNullOrEmpty(guid) && !loose;

        /// <summary>Null when it is gone.</summary>
        public Material Load()
        {
            if (_live != null) return _live;
            string path = string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path)) return null;
            return _live = id == kMain ? AssetDatabase.LoadAssetAtPath<Material>(path) : AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().FirstOrDefault(IsFile);
        }

        public bool Is(Material material) => material == null ? IsNone : _live == material || IsFile(material);
        public bool Same(MaterialRef other) => IsNone ? other.IsNone : loose ? other.loose && _live != null && _live == other._live : guid == other.guid && id == other.id;
        bool IsFile(Material material) => !string.IsNullOrEmpty(guid) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string other, out long own) && other == guid && own == id;
    }

    /// <summary>One file a conversion has made, changed or deleted.</summary>
    [Serializable]
    internal sealed class FileChange
    {
        public string guid, path;                                  // the path of that time; the guid finds the file wherever it is now
        public bool existed;                                       // there was one before, and it is in the backup. Otherwise the conversion made it
        public bool gone;                                          // there was none afterwards
        public string left;                                        // BackupStore.Hash of what was there afterwards; empty = not known, as Unity ended in the middle
        public bool metaOnly;                                      // a model: only its import settings
        public bool readOnly;                                      // until the user unlocked it
        public int tree;                                           // the same number = material variants that only go together; 0 = on its own
    }

    /// <summary>The folder of a locked Poiyomi shader. More than one material can use it.</summary>
    [Serializable]
    internal sealed class FolderChange
    {
        public string guid, path;
        public bool existed;                                       // as in FileChange
    }

    /// <summary>The materials of one component before and after.</summary>
    [Serializable]
    internal sealed class SlotChange
    {
        public string scene;                                       // guid; empty = in an asset, or in a scene that was never saved
        public string owner;                                       // GlobalObjectId
        public string place;                                       // where it is in its scene, for what was not saved with one yet
        public string property;                                    // empty = the slots of a renderer
        public MaterialRef[] before, after;
        public bool ofPrefab;                                      // the component is part of a prefab instance
        public string[] own;                                       // then: which of its materials were its own before, and not those of the prefab
        [NonSerialized] public Component live;                     // as long as the scripts are not loaded again

        public SlotChange Reversed() => new SlotChange { live = live, scene = scene, owner = owner, place = place, property = property, before = after, after = before };
    }

    [Serializable]
    internal sealed class MaterialNote
    {
        public string name, from, to;                              // from, to: shaders, as the list names them
        public MaterialRef source, result;

        public MaterialNote Reversed() => new MaterialNote { name = name, from = to, to = from, source = result, result = source };

        /// <summary>To be asked for while the source is still there. The result comes later.</summary>
        /// <param name="target">What the run converted to; the family and variant the run chose for this one say it more exactly.</param>
        public static MaterialNote Of(ConversionItem item, string target)
        {
            var found = item.detected; var family = found?.familyId == null ? null : ShaderFamilies.Find(found.familyId);
            string shader = item.model?.source?.shaderName;
            return new MaterialNote
            {
                name = item.source.name, source = MaterialRef.Of(item.source),
                to = item.family == null || item.family is GenericFamily ? target : TargetChoice.NameOf(item.family, item.family.Variant(item.variant)),
                from = family != null ? TargetChoice.NameOf(family, found.variant == null ? null : family.Variant(found.variant)) : shader?.Substring(shader.LastIndexOf('/') + 1)
            };
        }
    }

    /// <summary>One conversion, with everything that is needed to take it back. Restoring is one too, so it can be taken back as well.</summary>
    [Serializable]
    internal sealed class HistoryRecord
    {
        public const int kVersion = 1;

        public int version = kVersion;
        public long time;                                          // UTC ticks, of its start
        public HistoryKind kind;
        public string to, from;                                    // shaders, as the list names them; empty = the originals
        public int textures;                                       // new ones
        public bool restored;
        public bool noBackup;                                      // replaced without a backup, as the user chose: nothing to go back to
        public List<MaterialNote> materials = new List<MaterialNote>();
        public List<FileChange> files = new List<FileChange>();    // parents before their variants
        public List<SlotChange> slots = new List<SlotChange>();
        public List<FolderChange> shaders = new List<FolderChange>();
        public List<string> folders = new List<string>();          // made for the new files; they go once they are empty

        [NonSerialized] public string folder;
        [NonSerialized] public long size;                          // of the backup

        public DateTime Time => new DateTime(time, DateTimeKind.Utc).ToLocalTime();
    }

    /// <summary>Keeps the files of materials that get replaced, and what else a conversion did. In Library: that is not imported, not in version control and not in a build.</summary>
    internal static class BackupStore
    {
        const string kRecord = "record.json", kFiles = "files";

        /// <summary>Tests use another one.</summary>
        internal static string Root { get => s_root; set { s_root = value; s_records = null; } }
        static string s_root = "Library/YanK.MaterialConverter/History";
        static List<HistoryRecord> s_records;

        public static event Action Changed;

        /// <summary>The newest first.</summary>
        public static IReadOnlyList<HistoryRecord> Records => s_records ??= Load();

        // ── Records ──

        static List<HistoryRecord> Load()
        {
            var found = new List<HistoryRecord>();
            if (!Directory.Exists(Root)) return found;
            foreach (string folder in Directory.GetDirectories(Root))
            {
                var record = Read(folder + "/" + kRecord) ?? Read(folder + "/" + kRecord + ".new");
                if (record == null) continue;
                record.folder = folder.Replace('\\', '/');
                record.size = SizeOf(record);
                found.Add(record);
            }
            found.Sort(Newest);
            return found;
        }

        static int Newest(HistoryRecord a, HistoryRecord b) => a.time != b.time ? b.time.CompareTo(a.time) : string.CompareOrdinal(b.folder, a.folder);

        /// <summary>Null when there is none, or only half of it, or when a newer version of the tool made it: that one stays as it is, as nobody here knows what is in it.</summary>
        static HistoryRecord Read(string file)
        {
            if (!File.Exists(file)) return null;
            try { var record = JsonUtility.FromJson<HistoryRecord>(File.ReadAllText(file)); return record != null && record.time > 0 && record.version <= HistoryRecord.kVersion ? record : null; }
            catch (Exception e) when (e is ArgumentException || e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"{file}: {e.Message}"); return null; }
        }

        /// <summary>A new one, with a folder of its own. It is listed once it is saved.</summary>
        public static HistoryRecord Begin(HistoryKind kind, string to, string from = null, DateTime? start = null)
        {
            var time = start ?? DateTime.UtcNow;
            string folder = $"{Root}/{time.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Guid.NewGuid().ToString("N").Substring(0, 6)}";
            Directory.CreateDirectory(folder + "/" + kFiles);
            return new HistoryRecord { kind = kind, to = to, from = from, time = time.Ticks, folder = folder };
        }

        /// <summary>The old text stays until the new one is complete.</summary>
        public static void Save(HistoryRecord record)
        {
            string file = record.folder + "/" + kRecord, fresh = file + ".new";
            File.WriteAllText(fresh, JsonUtility.ToJson(record, true));
            if (File.Exists(file)) File.Delete(file);
            File.Move(fresh, file);
            record.size = SizeOf(record);
            var all = s_records ??= Load();
            // Read from the disk a moment ago? This one is the object the others have.
            if (!all.Contains(record)) { all.RemoveAll(r => r.folder == record.folder); all.Add(record); all.Sort(Newest); }
            Changed?.Invoke();
        }

        public static void Delete(HistoryRecord record)
        {
            if (Directory.Exists(record.folder)) Directory.Delete(record.folder, true);
            s_records?.Remove(record);
            Changed?.Invoke();
        }

        /// <summary>Removes the oldest, after a conversion. Restoring removes nothing and does not count: what it made goes with the conversions of its time, so going back and forth can't push out a backup. The newest conversion always stays.</summary>
        /// <param name="keep">So many conversions; 0 = all.</param>
        public static void Prune(int keep)
        {
            var last = keep <= 0 ? null : Records.Where(r => r.kind != HistoryKind.Restored).Skip(keep - 1).FirstOrDefault();
            if (last == null) return;
            foreach (var record in Records.Where(r => Newest(last, r) < 0).ToList())
                try { Delete(record); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"{record.folder}: {e.Message}"); }
        }

        static long SizeOf(HistoryRecord record)
        {
            var files = new DirectoryInfo(record.folder + "/" + kFiles);
            return files.Exists ? files.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0L;
        }

        // ── Files ──

        /// <summary>Where the file is now: the user can move it while a conversion runs.</summary>
        public static string PathOf(FileChange file)
        {
            string now = AssetDatabase.GUIDToAssetPath(file.guid);
            if (!string.IsNullOrEmpty(now) && File.Exists(FileUtil.GetPhysicalPath(now))) file.path = now;
            return file.path;
        }

        public static string FileOf(HistoryRecord record, FileChange file) => $"{record.folder}/{kFiles}/{file.guid}{Path.GetExtension(file.path)}";

        /// <summary>Copies a file as it is now, with its .meta, and looks whether the copy is right. Throws when it is not: then the file must not be touched.</summary>
        public static void Keep(HistoryRecord record, FileChange file)
        {
            string from = FileUtil.GetPhysicalPath(file.path), to = FileOf(record, file);
            if (!file.metaOnly) Copy(from, to);
            Copy(from + ".meta", to + ".meta");
            file.existed = true;
        }

        static void Copy(string from, string to)
        {
            byte[] bytes = File.ReadAllBytes(from);
            File.WriteAllBytes(to, bytes);
            if (!IsSame(to, bytes)) throw new IOException($"{from} could not be copied.");
        }

        static bool IsSame(string file, byte[] bytes) => File.Exists(file) && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(file));

        /// <summary>These files were not changed after all. The record is saved without them before their backups go, so it never names one that is missing.</summary>
        public static void Drop(HistoryRecord record, IReadOnlyCollection<FileChange> files)
        {
            if (files.Count == 0) return;
            record.files.RemoveAll(files.Contains);
            try
            {
                Save(record);
                foreach (var file in files) { string kept = FileOf(record, file); File.Delete(kept); File.Delete(kept + ".meta"); }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"{record.folder}: {e.Message}"); }
        }

        /// <summary>Writes the kept file over the one at this path. What is the same already is not touched.</summary>
        public static void PutBack(HistoryRecord record, FileChange file, string path)
        {
            string kept = FileOf(record, file);
            // Both are read before the first is written.
            byte[] own = file.metaOnly ? null : File.ReadAllBytes(kept), meta = File.ReadAllBytes(kept + ".meta");
            Write(path, own, meta);
        }

        /// <summary>The same with what was kept in memory. Own null = only the .meta.</summary>
        public static void Write(string path, byte[] own, byte[] meta)
        {
            string to = FileUtil.GetPhysicalPath(path);
            Write(to + ".meta", meta);
            if (own != null) Write(to, own);
        }

        static void Write(string file, byte[] bytes)
        {
            if (IsSame(file, bytes)) return;
            File.WriteAllBytes(file, bytes);
            if (!IsSame(file, bytes)) throw new IOException($"{file} could not be written.");
        }

        /// <summary>Whether the file at this path is the one in the backup, byte by byte.</summary>
        public static bool IsAsKept(HistoryRecord record, FileChange file, string path)
        {
            string end = file.metaOnly ? ".meta" : string.Empty, kept = FileOf(record, file) + end;
            return File.Exists(kept) && IsSame(FileUtil.GetPhysicalPath(path) + end, File.ReadAllBytes(kept));
        }

        static readonly Regex s_sharing = new Regex(@"(?m)^ +AllLockedGUIDS:[^\n]*\n");

        /// <summary>To see whether a file was changed. Without the list of materials that share a locked Poiyomi shader: ThryEditor writes it into all of them whenever another one is locked.</summary>
        public static string Hash(string path, bool metaOnly = false)
        {
            string file = FileUtil.GetPhysicalPath(path) + (metaOnly ? ".meta" : string.Empty);
            if (!File.Exists(file)) return string.Empty;
            byte[] bytes = File.ReadAllBytes(file);
            if (!metaOnly && path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
            {
                // Every byte becomes one letter, so nothing else changes.
                var plain = Encoding.GetEncoding(28591); string text = plain.GetString(bytes);
                if (text.Contains("AllLockedGUIDS:")) bytes = plain.GetBytes(s_sharing.Replace(text, string.Empty));
            }
            return BakeKey.Hex(bytes);
        }

        // ── Folders of locked shaders ──

        static string FolderOf(HistoryRecord record, FolderChange folder) => $"{record.folder}/{kFiles}/{folder.guid}";

        public static void Keep(HistoryRecord record, FolderChange folder)
        {
            string from = FileUtil.GetPhysicalPath(folder.path), to = FolderOf(record, folder);
            Directory.CreateDirectory(to);
            CopyAll(from, to);
            Copy(from + ".meta", to + ".meta");
            folder.existed = true;
        }

        /// <summary>Only when it is not there: what is in it belongs to more than this material.</summary>
        public static void PutBack(HistoryRecord record, FolderChange folder)
        {
            string from = FolderOf(record, folder), to = FileUtil.GetPhysicalPath(folder.path);
            if (Directory.Exists(to) || !Directory.Exists(from)) return;
            Directory.CreateDirectory(to);
            CopyAll(from, to);
            Copy(from + ".meta", to + ".meta");
            AssetDatabase.ImportAsset(folder.path, ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceSynchronousImport);
        }

        static void CopyAll(string from, string to)
        {
            foreach (string file in Directory.GetFiles(from)) Copy(file, to + "/" + Path.GetFileName(file));
            foreach (string folder in Directory.GetDirectories(from)) { string next = to + "/" + Path.GetFileName(folder); Directory.CreateDirectory(next); CopyAll(folder, next); }
        }

        /// <summary>The files where they were, below a folder of the user's choice. Returns the one that was made there.</summary>
        public static string Export(HistoryRecord record, string into)
        {
            string name = "Material Backup " + record.Time.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture), folder = into + "/" + name;
            for (int i = 1; Directory.Exists(folder); i++) folder = $"{into}/{name} ({i})";
            foreach (var file in record.files.Where(f => f.existed))
            {
                string kept = FileOf(record, file), to = folder + "/" + file.path;
                // Somebody cleaned up in Library. The others are still worth having.
                if (!File.Exists(kept + ".meta") || !file.metaOnly && !File.Exists(kept)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                if (!file.metaOnly) Copy(kept, to);
                Copy(kept + ".meta", to + ".meta");
            }
            return folder;
        }

        // ── What a conversion did ──

        /// <summary>Writes down what came out of a run, and removes what is too old. To be called when nothing writes to the files any more. Null when nothing was saved.</summary>
        /// <param name="record">The one with the backups; null = only copies were made.</param>
        /// <param name="noteOf">For sources that are gone by now, as those inside models. Null = ask them.</param>
        public static HistoryRecord Complete(HistoryRecord record, DateTime start, string target, IReadOnlyList<ConversionItem> items, IEnumerable<SlotChange> slots, Func<ConversionItem, MaterialNote> noteOf, int keep)
        {
            var saved = items.Where(i => i.state == ConversionState.Saved && i.result != null).ToList();
            if (saved.Count == 0) return null;
            record ??= Begin(HistoryKind.Copies, target, null, start);
            foreach (var item in saved)
            {
                var note = noteOf?.Invoke(item) ?? MaterialNote.Of(item, target);
                note.result = MaterialRef.Of(item.result);
                record.materials.Add(note);
                Made(record, AssetDatabase.GetAssetPath(item.result));
                MadeShader(record, item.result, start);
            }
            // Those of an item that failed count too: another one may have asked for the same.
            foreach (var handle in items.SelectMany(i => i.bakes).Select(b => b.handle))
                if (handle.Key != null && !handle.Reused && handle.Texture != null && Made(record, AssetDatabase.GetAssetPath(handle.Texture))) record.textures++;
            foreach (string path in record.files.Where(f => !f.existed).Select(f => f.path).Concat(record.shaders.Where(f => !f.existed).Select(f => f.path)))
                for (string folder = Parent(path); folder.Contains('/') && !record.folders.Contains(folder) && IsNew(folder, start); folder = Parent(folder)) record.folders.Add(folder);
            foreach (var file in record.files) file.left = Hash(PathOf(file), file.metaOnly);
            if (slots != null) record.slots.AddRange(slots);
            Save(record);
            Prune(keep);
            return record;
        }

        static string Parent(string path) => path.Contains('/') ? path.Substring(0, path.LastIndexOf('/')) : string.Empty;
        static bool IsNew(string folder, DateTime start) { string on = FileUtil.GetPhysicalPath(folder); return Directory.Exists(on) && Directory.GetCreationTimeUtc(on) >= start; }

        static bool Made(HistoryRecord record, string path)
        {
            string guid = string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid) || record.files.Any(f => f.guid == guid)) return false;
            record.files.Add(new FileChange { guid = guid, path = path });
            return true;
        }

        /// <summary>A folder that was there before holds the shader of other materials as well.</summary>
        static void MadeShader(HistoryRecord record, Material result, DateTime start)
        {
            string folder = LockedFolder(result);
            if (folder != null && IsNew(folder, start) && record.shaders.All(f => f.path != folder)) record.shaders.Add(new FolderChange { guid = AssetDatabase.AssetPathToGUID(folder), path = folder });
        }

        /// <summary>Where ThryEditor put the shader of a locked material; null for any other.</summary>
        public static string LockedFolder(Material material)
        {
            var shader = material.shader;
            if (shader == null || !shader.name.StartsWith("Hidden/", StringComparison.Ordinal) || string.IsNullOrEmpty(material.GetTag("OriginalShader", false, string.Empty))) return null;
            string path = AssetDatabase.GetAssetPath(shader);
            return path.StartsWith("Assets/", StringComparison.Ordinal) && (path.Contains("/_LockedShaderCache/") || path.Contains("/OptimizedShaders/")) ? Parent(path) : null;
        }
    }
}
