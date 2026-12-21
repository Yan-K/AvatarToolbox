using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>The eight textures the wizard asks for (ui.md §8), in its order.</summary>
    internal enum MapField { Color, Normal, Metallic, Smoothness, Occlusion, Height, Transparency, Emission }

    /// <summary>What the user said about the textures of one shader (q11 §3.7): one file per shader in the project, for the shader as a source and as a target.
    /// Which channel a number is in, and whether white means rough, are only ever decided here; scoring only gives what the wizard starts with.</summary>
    [Serializable]
    internal sealed class ShaderMapping
    {
        [Serializable]
        internal sealed class Key
        {
            public string guid;
            public long fileID;
            public string name;
            public string propertyHash;
        }

        [Serializable]
        internal sealed class Entry
        {
            public string field;                                   // base.map, pbr.smoothness…
            public string property;                                // empty = None
            public string channel;                                 // R, G, B, A; empty where a field takes all of the texture
            public bool invert;                                    // pbr.smoothness: white is rough
        }

        public int version = 1;
        public Key shader = new Key();
        public List<Entry> map = new List<Entry>();
        [NonSerialized] public string path;                        // null = not saved

        static readonly string[] s_fields = { "base.map", "normal.map", "pbr.metallic", "pbr.smoothness", "pbr.occlusion", "pbr.height", "alpha.mask", "emission.map" };
        const string kChannels = "RGBA";

        /// <summary>The rows that read one number from one channel.</summary>
        public static bool HasChannel(MapField field) => field >= MapField.Metallic && field <= MapField.Transparency;

        public static int ChannelIndex(string letter) => string.IsNullOrEmpty(letter) ? -1 : kChannels.IndexOf(letter[0]);
        public static string ChannelLetter(int channel) => channel >= 0 && channel < 4 ? kChannels[channel].ToString() : string.Empty;

        /// <summary>Null = the mapping says nothing of it.</summary>
        public Entry this[MapField field] => map.FirstOrDefault(e => e.field == s_fields[(int)field]);

        public void Set(MapField field, string property, int channel = -1, bool invert = false)
        {
            var entry = this[field];
            if (entry == null) map.Add(entry = new Entry { field = s_fields[(int)field] });
            entry.property = property ?? string.Empty;
            entry.channel = HasChannel(field) && !string.IsNullOrEmpty(property) ? ChannelLetter(Math.Max(0, channel)) : string.Empty;
            entry.invert = field == MapField.Smoothness && !string.IsNullOrEmpty(property) && invert;
        }

        public ShaderMapping Copy()
        {
            var copy = JsonUtility.FromJson<ShaderMapping>(JsonUtility.ToJson(this));
            copy.path = path;
            return copy;
        }

        /// <summary>The same rows, the same answers.</summary>
        public bool SameAs(ShaderMapping other) => other != null && Enumerable.Range(0, s_fields.Length).All(i =>
        {
            Entry a = this[(MapField)i], b = other[(MapField)i];
            return (a?.property ?? "") == (b?.property ?? "") && (a?.channel ?? "") == (b?.channel ?? "") && (a?.invert ?? false) == (b?.invert ?? false);
        });

        /// <summary>What a shader declares, so that a mapping can tell the shader was changed.</summary>
        public static string HashOf(IEnumerable<ShaderProperty> properties) => Hash128.Compute(string.Join(";", properties.Select(p => p.name + ":" + p.type))).ToString();

        // ── The files ──

        public const string Extension = ".yankshadermap";
        /// <summary>Where new ones go. Tests put their own folder here.</summary>
        internal static string Folder = "Assets/YanK/MaterialConverter/Mappings";

        /// <summary>Goes up when a mapping is saved, forgotten or given for one conversion, so that what was worked out from them is worked out again.</summary>
        public static int Version { get; private set; }

        static List<ShaderMapping> s_saved;                        // null = read the files again
        static readonly List<ShaderMapping> s_once = new List<ShaderMapping>();

        internal static void Changed() { s_saved = null; Version++; }

        /// <summary>Every mapping file in the project and in the packages, by shader name.</summary>
        public static IReadOnlyList<ShaderMapping> Saved()
        {
            if (s_saved != null) return s_saved;
            s_saved = new List<ShaderMapping>();
            foreach (string path in AssetDatabase.GetAllAssetPaths().Where(p => p.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var mapping = JsonUtility.FromJson<ShaderMapping>(File.ReadAllText(Path.GetFullPath(path)));
                    if (mapping?.shader == null) continue;
                    mapping.map ??= new List<Entry>();
                    mapping.path = path;
                    s_saved.Add(mapping);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { Debug.LogWarning(path + ": " + e.Message); }
            }
            s_saved.Sort((a, b) => string.Compare(a.shader.name, b.shader.name, StringComparison.OrdinalIgnoreCase));
            return s_saved;
        }

        /// <summary>For a shader: what was given for this conversion only, else its file, by GUID and file id; a file of another project by the shader's name.</summary>
        public static ShaderMapping Find(string guid, long fileId, string name)
        {
            bool Same(ShaderMapping m) => !string.IsNullOrEmpty(guid) && m.shader.guid == guid && m.shader.fileID == fileId;
            bool Named(ShaderMapping m) => !string.IsNullOrEmpty(name) && m.shader.name == name && (string.IsNullOrEmpty(m.shader.guid) || string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(m.shader.guid)));
            return s_once.LastOrDefault(Same) ?? s_once.LastOrDefault(Named) ?? Saved().FirstOrDefault(Same) ?? Saved().FirstOrDefault(Named);
        }

        /// <summary>Used by the next conversion only (Remember for This Shader is off).</summary>
        public static void UseOnce(ShaderMapping mapping) { s_once.Add(mapping); Version++; }

        public static void EndOnce()
        {
            if (s_once.Count == 0) return;
            s_once.Clear();
            Version++;
        }

        /// <summary>Writes it into its file, or a new one in <see cref="Folder"/>.</summary>
        public static void Save(ShaderMapping mapping)
        {
            if (mapping.path == null || !mapping.path.StartsWith("Assets/", StringComparison.Ordinal)) mapping.path = NewPath(mapping.shader.name);
            Ensure(Path.GetDirectoryName(mapping.path).Replace('\\', '/'));
            File.WriteAllText(mapping.path, JsonUtility.ToJson(mapping, true) + "\n");
            AssetDatabase.ImportAsset(mapping.path);
            Changed();
        }

        /// <summary>Only a file of the project can be forgotten. It goes to the trash, so it can still be brought back.</summary>
        public static bool CanForget(ShaderMapping mapping) => mapping?.path != null && mapping.path.StartsWith("Assets/", StringComparison.Ordinal);

        public static void Forget(ShaderMapping mapping)
        {
            if (!CanForget(mapping)) return;
            if (!AssetDatabase.MoveAssetToTrash(mapping.path)) AssetDatabase.DeleteAsset(mapping.path);
            Changed();
        }

        static readonly char[] s_bad = Path.GetInvalidFileNameChars();

        static string NewPath(string shaderName)
        {
            string name = new string((string.IsNullOrEmpty(shaderName) ? "Shader" : shaderName).Select(c => c == '/' || Array.IndexOf(s_bad, c) >= 0 ? '_' : c).ToArray()).Trim();
            string path = Folder + "/" + name + Extension;
            for (int i = 2; File.Exists(path); i++) path = Folder + "/" + name + " " + i + Extension;
            return path;
        }

        static void Ensure(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            string parent = (Path.GetDirectoryName(folder) ?? "").Replace('\\', '/');
            Ensure(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }

    /// <summary>A mapping file came, went or was changed outside the window.</summary>
    internal sealed class ShaderMappingFiles : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Concat(deleted).Concat(moved).Concat(movedFrom).Any(p => p.EndsWith(ShaderMapping.Extension, StringComparison.OrdinalIgnoreCase))) ShaderMapping.Changed();
        }
    }
}
