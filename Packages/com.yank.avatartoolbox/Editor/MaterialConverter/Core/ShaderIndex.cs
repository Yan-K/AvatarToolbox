using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>One shader of the project, as far as it is known without loading it.</summary>
    internal sealed class ShaderEntry
    {
        public string name;                                        // as in the shader menu
        public string path, guid;                                  // null = not known: a built-in shader, an imported kind of file (Shader Graph, lilToon's containers), or a file not read yet
        public long fileId;
        internal Dictionary<string, string> marks;                 // property of ShaderFamily.Marks → its display name; null = the file was not read (yet)

        public bool IsHidden => name.StartsWith("Hidden/", StringComparison.Ordinal);
        public bool IsRead => marks != null;
        /// <summary>The display name of one of <see cref="ShaderFamily.Marks"/>; null when the shader does not declare it, or its file was not read yet.</summary>
        public string Mark(string property) => marks != null && marks.TryGetValue(property, out string text) ? text : null;
    }

    /// <summary>The shaders of the project without loading them (detection.md §1.3). The names are there at once; the text of the .shader files is read in the background, a little on each editor update,
    /// and kept in Library/YanK.MaterialConverter/shaders.json by path, time and size. An import only has the files it changed read again. What the background finds can only add to the lists.</summary>
    internal sealed class ShaderIndex
    {
        /// <summary>Changes whenever something here does: whoever keeps a result made from the index compares this.</summary>
        public static int Version { get; private set; }

        /// <summary>Asked for the first time, the background reading starts.</summary>
        public static ShaderIndex Current => s_current ??= Build();

        public IReadOnlyList<ShaderEntry> Shaders => _shaders;
        /// <summary>Every .shader file has been read.</summary>
        public static bool IsComplete => s_pending != null && s_pending.Count == 0;

        readonly List<ShaderEntry> _shaders;
        readonly Dictionary<string, ShaderEntry> _byName = new Dictionary<string, ShaderEntry>(StringComparer.Ordinal);
        readonly Dictionary<string, ShaderEntry> _byGuid = new Dictionary<string, ShaderEntry>();

        ShaderIndex(List<ShaderEntry> shaders)
        {
            _shaders = shaders;
            foreach (var s in shaders)
            {
                if (!_byName.ContainsKey(s.name)) _byName[s.name] = s;
                if (s.guid != null) _byGuid[s.guid + ":" + s.fileId] = s;
            }
        }

        public ShaderEntry Find(string name) => name != null && _byName.TryGetValue(name, out var s) ? s : null;
        public ShaderEntry Find(string guid, long fileId) => guid != null && _byGuid.TryGetValue(guid + ":" + fileId, out var s) ? s : null;

        /// <summary>Whether a shader of a table is in the project, without loading it: by its GUID, or by its name when the table has no GUID.</summary>
        public bool Has(VariantInfo v)
        {
            if (string.IsNullOrEmpty(v.shaderGuid) || v.shaderGuid == VariantInfo.BuiltInGuid) return v.shaderName != null && _byName.ContainsKey(v.shaderName);
            string path = AssetDatabase.GUIDToAssetPath(v.shaderGuid);
            return !string.IsNullOrEmpty(path) && AssetDatabase.GetMainAssetTypeAtPath(path) != null;
        }

        /// <summary>Reads what is left now. For tests, and for whoever needs the whole list at once.</summary>
        public static void Finish()
        {
            _ = Current;
            while (!IsComplete) Read(long.MaxValue);
        }

        // ── Building ──

        static ShaderIndex s_current;
        static Queue<string> s_pending;                            // files still to read; null = not listed yet
        static CacheFile s_cache;
        static Dictionary<string, CachedShader> s_files;
        static bool s_listening, s_dirty, s_raising, s_found;
        static double s_touched;

        static string CachePath => Path.Combine("Library", "YanK.MaterialConverter", "shaders.json");

        static ShaderIndex Build()
        {
            Load();
            // Unity's own list of names loads no shader. A name can belong to more than one file.
            var names = ShaderUtil.GetAllShaderInfo().Select(i => i.name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
            var byName = s_files.Values.Where(f => f.name != null).ToLookup(f => f.name);
            var shaders = new List<ShaderEntry>();
            foreach (string name in names)
            {
                if (byName.Contains(name)) shaders.AddRange(byName[name].Select(f => f.Entry()));
                else shaders.Add(new ShaderEntry { name = name });
            }
            if (!IsComplete) Listen();
            return new ShaderIndex(shaders);
        }

        static void Listen()
        {
            if (s_listening) return;
            s_listening = true;
            EditorApplication.update += Tick;
        }

        static void Tick() => Read(8);

        /// <param name="milliseconds">How long it may take now.</param>
        static void Read(long milliseconds)
        {
            var watch = Stopwatch.StartNew();
            if (s_pending == null) List();
            while (s_pending.Count > 0 && watch.ElapsedMilliseconds < milliseconds) s_found |= Look(s_pending.Dequeue());
            // What it finds goes to the lists now and then, not after every file: each time they are made anew.
            if (s_found && (s_pending.Count == 0 || EditorApplication.timeSinceStartup - s_touched > 1.0)) { s_found = false; Touch(); }
            if (s_pending.Count > 0) return;
            if (s_listening) { s_listening = false; EditorApplication.update -= Tick; }
            if (s_dirty) Save();
        }

        /// <summary>Every .shader file. What is in the cache and gone is forgotten.</summary>
        static void List()
        {
            Load();
            var paths = AssetDatabase.FindAssets("t:Shader").Select(AssetDatabase.GUIDToAssetPath).Where(IsText).Distinct().ToList();
            foreach (string gone in s_files.Keys.Except(paths).ToList()) { s_files.Remove(gone); s_dirty = true; }
            s_pending = new Queue<string>(paths);
        }

        static bool IsText(string path) => path != null && path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase);

        /// <summary>Reads one file when it changed. Returns whether that changes the index: what the families find, or the name and guid of a file (the id of All Shaders is made of the guid).</summary>
        static bool Look(string path)
        {
            string file;
            try { file = FileUtil.GetPhysicalPath(path); } catch (ArgumentException) { return false; }
            var info = new FileInfo(file);
            if (!info.Exists) { if (s_files.Remove(path)) s_dirty = true; return false; }
            long ticks = info.LastWriteTimeUtc.Ticks, size = info.Length;
            if (s_files.TryGetValue(path, out var known) && known.ticks == ticks && known.size == size) return false;
            string head;
            try { head = Head(file); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
            var read = Parse(head);
            read.path = path; read.guid = AssetDatabase.AssetPathToGUID(path); read.ticks = ticks; read.size = size;
            s_files[path] = read;
            s_dirty = true;
            return known == null || known.name != read.name || known.guid != read.guid || read.marks.Count > 0 || known.marks.Count > 0;
        }

        /// <summary>The text before the first SubShader: the name and the properties. The rest can be megabytes.</summary>
        static string Head(string file)
        {
            var text = new StringBuilder();
            var buffer = new char[1 << 16];
            using (var reader = new StreamReader(file, Encoding.UTF8, true))
            {
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    int from = Math.Max(0, text.Length - 8);
                    text.Append(buffer, 0, read);
                    int at = text.ToString(from, text.Length - from).IndexOf("SubShader", StringComparison.Ordinal);
                    if (at >= 0) { text.Length = from + at; break; }
                }
            }
            return text.ToString();
        }

        static readonly Regex s_comment = new Regex(@"^[ \t]*//[^\n]*", RegexOptions.Multiline);
        static readonly Regex s_name = new Regex(@"\bShader\s*""([^""]+)""");
        static readonly Regex s_property = new Regex(@"([A-Za-z_][A-Za-z0-9_]*)\s*\(\s*""((?:[^""\\]|\\.)*)""\s*,");

        static CachedShader Parse(string head)
        {
            head = s_comment.Replace(head, "");
            var read = new CachedShader();
            var name = s_name.Match(head);
            if (name.Success) read.name = name.Groups[1].Value;
            var wanted = new HashSet<string>(Marks);
            foreach (Match m in s_property.Matches(name.Success ? head.Substring(name.Index + name.Length) : head))
            {
                string property = m.Groups[1].Value;
                if (!wanted.Remove(property)) continue;
                read.marks.Add(property); read.texts.Add(m.Groups[2].Value);
            }
            return read;
        }

        /// <summary>What the families look for. Another set makes every file be read again.</summary>
        static IEnumerable<string> Marks => ShaderFamilies.All.SelectMany(f => f.Marks).Distinct().OrderBy(m => m, StringComparer.Ordinal);

        // ── The cache ──

        [Serializable] sealed class CacheFile { public int version = 1; public string marks = ""; public List<CachedShader> shaders = new List<CachedShader>(); }

        [Serializable] sealed class CachedShader
        {
            public string path, guid, name;
            public long ticks, size;
            public List<string> marks = new List<string>(), texts = new List<string>();

            public ShaderEntry Entry()
            {
                var e = new ShaderEntry { name = name, path = path, guid = string.IsNullOrEmpty(guid) ? null : guid, fileId = 4800000, marks = new Dictionary<string, string>() };
                for (int i = 0; i < marks.Count; i++) e.marks[marks[i]] = i < texts.Count ? texts[i] : "";
                return e;
            }
        }

        static void Load()
        {
            if (s_files != null) return;
            string key = string.Join(",", Marks);
            try { s_cache = File.Exists(CachePath) ? JsonUtility.FromJson<CacheFile>(File.ReadAllText(CachePath)) : null; }
            catch (Exception) { s_cache = null; }
            if (s_cache == null || s_cache.version != 1 || s_cache.marks != key) s_cache = new CacheFile { marks = key };
            s_files = new Dictionary<string, CachedShader>();
            foreach (var s in s_cache.shaders) if (!string.IsNullOrEmpty(s.path)) s_files[s.path] = s;
        }

        static void Save()
        {
            s_dirty = false;
            s_cache.shaders = s_files.Values.OrderBy(s => s.path, StringComparer.Ordinal).ToList();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                File.WriteAllText(CachePath, JsonUtility.ToJson(s_cache));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ── Changes ──

        /// <summary>The next one who asks gets a new index; the target list hears of it once the editor is idle.</summary>
        static void Touch()
        {
            s_current = null;
            Version++;
            s_touched = EditorApplication.timeSinceStartup;
            if (s_raising) return;
            s_raising = true;
            EditorApplication.delayCall += () => { s_raising = false; TargetList.RaiseChanged(); };
        }

        static readonly string[] s_kinds = { ".shader", ".lilcontainer", ".lilblock", ".shadergraph", ".shadersubgraph", ".graphlit", ".graphlitvariant", ".zsg" };
        static bool IsShader(string path) => s_kinds.Any(kind => path.EndsWith(kind, StringComparison.OrdinalIgnoreCase));

        /// <summary>Only what changed is looked at again; names come from Unity's list the next time anyone asks.</summary>
        internal static void Changed(IEnumerable<string> imported, IEnumerable<string> gone)
        {
            var now = imported.Where(IsShader).ToList(); var old = gone.Where(IsShader).ToList();
            if (now.Count == 0 && old.Count == 0) return;
            if (s_files != null)
                foreach (string path in old) if (s_files.Remove(path)) s_dirty = true;
            if (s_pending != null)
            {
                foreach (string path in now.Where(IsText)) s_pending.Enqueue(path);
                if (s_pending.Count > 0) Listen();
            }
            Touch();
        }

        sealed class Watcher : AssetPostprocessor
        {
            static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom) => Changed(imported.Concat(moved), deleted.Concat(movedFrom));
        }
    }
}
