using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>The references in a material's own file. Once the asset behind one is gone Unity only says null, but the file still has its guid.</summary>
    internal sealed class MaterialFile
    {
        internal readonly struct Ref
        {
            public readonly string guid;
            public readonly long fileId;
            public Ref(string guid, long fileId) { this.guid = guid; this.fileId = fileId; }
        }

        public Ref shader, parent;                                 // guid null = none
        public readonly Dictionary<string, Ref> textures = new Dictionary<string, Ref>();   // without the empty ones
        readonly Material _parentMaterial;
        MaterialFile _parentFile;

        /// <summary>The file of the parent of a material variant.</summary>
        public MaterialFile Parent => _parentFile ??= _parentMaterial != null ? Read(_parentMaterial) : null;

        /// <summary>The shader of the topmost parent. The one in a variant's own file is as old as the last time that variant was saved.</summary>
        public Ref RootShader => Parent?.RootShader is Ref root && root.guid != null ? root : shader;

        MaterialFile(Material material) { _parentMaterial = material.parent; }

        /// <summary>Null for a material that is only in memory, and when the file can't be read.</summary>
        public static MaterialFile Read(Material material)
        {
            string path = AssetDatabase.GetAssetPath(material);
            if (string.IsNullOrEmpty(path)) return null;
            string text = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string _, out long id) ? Block(ReadYaml(FileUtil.GetPhysicalPath(path)), id.ToString()) : null;
            // Force Binary projects and models: Unity's JSON writes the same references, also those to what is gone.
            return text != null ? Parse(text, material, kYamlTexture) : Parse(EditorJsonUtility.ToJson(material), material, kJsonTexture);
        }

        /// <summary>Null when the file is binary.</summary>
        static string ReadYaml(string path)
        {
            if (!File.Exists(path)) return null;
            using (var stream = File.OpenRead(path))
            {
                var head = new byte[5];
                if (stream.Read(head, 0, 5) < 5 || Encoding.ASCII.GetString(head) != "%YAML") return null;
            }
            return File.ReadAllText(path);
        }

        /// <summary>One material's part of a file that can hold more: variants of it, the version note of URP, a whole prefab.</summary>
        internal static string Block(string yaml, string id)
        {
            if (yaml == null) return null;
            var start = Regex.Match(yaml, @"(?m)^--- !u!21 &" + Regex.Escape(id) + @"\b[^\n]*\n");
            if (!start.Success) return null;
            int from = start.Index + start.Length, to = yaml.IndexOf("\n--- ", from, System.StringComparison.Ordinal);
            return to < 0 ? yaml.Substring(from) : yaml.Substring(from, to - from);
        }

        // A reference in YAML can go on in the next line.
        const string kYamlTexture = @"(?m)^ +- ([^\s:]+):\s*\n\s*m_Texture:\s*(\{[^}]*\})", kJsonTexture = @"""first"":""([^""]+)"",""second"":\{""m_Texture"":(\{[^}]*\})";

        static MaterialFile Parse(string block, Material material, string texture)
        {
            var file = new MaterialFile(material) { shader = Reference(block, "m_Shader"), parent = Reference(block, "m_Parent") };
            foreach (Match m in Regex.Matches(block, texture))
            {
                var reference = Reference(m.Groups[2].Value);
                if (reference.guid != null) file.textures[m.Groups[1].Value] = reference;
            }
            return file;
        }

        static Ref Reference(string block, string name)
        {
            var m = Regex.Match(block, @"\b" + name + @"""?:\s*(\{[^}]*\})");
            return m.Success ? Reference(m.Groups[1].Value) : default;
        }

        static Ref Reference(string braces)
        {
            var guid = Regex.Match(braces, @"guid""?:\s*""?([0-9a-fA-F]{32})");
            var id = Regex.Match(braces, @"fileID""?:\s*(-?\d+)");
            return guid.Success && id.Success && long.TryParse(id.Groups[1].Value, out long fileId) ? new Ref(guid.Groups[1].Value, fileId) : default;
        }
    }
}
