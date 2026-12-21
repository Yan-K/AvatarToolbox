using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>What lights a graph: Graphlit's PBR (Lit template), nothing (Unlit template), or its own lighting through Blend Final Color, which is toon when it looks like Graphlit/Toon.</summary>
    internal enum GraphKind { Lit, Unlit, CustomLit, Toon }

    /// <summary>One graph of the project, known from its file without loading the shader (q9 §2.2, §2.3).</summary>
    internal sealed class GraphInfo
    {
        public string path, guid, shaderName;
        public string graphPath;                                   // the file with the wiring: the graph itself, or the one a variant file points at
        public GraphKind kind;
        public bool outline;                                       // a variant file that adds the outline pass
        GraphWiring _wiring;
        bool _read;

        /// <summary>Null when the file can't be read.</summary>
        public GraphWiring Wiring { get { if (!_read) { _read = true; _wiring = GraphWiring.Load(graphPath); } return _wiring; } }

        /// <summary>The color of the surface can be followed to a texture, a property or a number.</summary>
        public bool Traceable => Wiring != null && Wiring.Traceable;
    }

    /// <summary>The graph files of the project by shader name and GUID. Read again whenever ShaderIndex sees shaders change; a file that did not change is not read again.</summary>
    internal static class GraphlitGraphs
    {
        static int s_version = int.MinValue;
        static Dictionary<string, GraphInfo> s_byName, s_byGuid;
        static readonly Dictionary<string, (long ticks, GraphInfo info)> s_files = new Dictionary<string, (long, GraphInfo)>();

        static readonly Regex s_name = new Regex("\"shaderName\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        static readonly Regex s_template = new Regex("\"type\"\\s*:\\s*\"Graphlit\\.(Lit|Unlit)Template\"");
        static readonly Regex s_toonMark = new Regex("\"referenceName\"\\s*:\\s*\"_ShadowBorder\"");
        static readonly Regex s_meta = new Regex("^\\s*(graphPath|outlinePass|nameSuffix):[ \\t]*(.*?)\\s*$", RegexOptions.Multiline);

        public static GraphInfo Find(string shaderName) { Check(); return shaderName != null && s_byName.TryGetValue(shaderName, out var g) ? g : null; }
        public static GraphInfo FindGuid(string guid) { Check(); return guid != null && s_byGuid.TryGetValue(guid, out var g) ? g : null; }

        /// <summary>The graph of a material's shader: by the GUID the material stores, by the shader asset, then by name.</summary>
        public static GraphInfo Of(IMaterialAccess source)
        {
            var found = FindGuid(source.ShaderGuid);
            if (found != null) return found;
            var shader = source.ShaderName != null ? source.Material.shader : null;
            if (shader != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long _) && (found = FindGuid(guid)) != null) return found;
            return Find(source.ShaderName);
        }

        static bool IsGraph(string path) => path.EndsWith(".graphlit", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".zsg", StringComparison.OrdinalIgnoreCase);
        static bool IsVariant(string path) => path.EndsWith(".graphlitvariant", StringComparison.OrdinalIgnoreCase);

        static void Check()
        {
            if (s_byName != null && s_version == ShaderIndex.Version) return;
            s_version = ShaderIndex.Version;
            s_byName = new Dictionary<string, GraphInfo>(StringComparer.Ordinal);
            s_byGuid = new Dictionary<string, GraphInfo>();
            var paths = AssetDatabase.GetAllAssetPaths();
            var seen = new HashSet<string>();
            // Variants take name and kind from their graph, so the graphs come first.
            foreach (string path in paths.Where(IsGraph).Concat(paths.Where(IsVariant)))
            {
                seen.Add(path);
                var info = Info(path);
                if (info == null) continue;
                if (!s_byName.ContainsKey(info.shaderName)) s_byName[info.shaderName] = info;
                if (info.guid != null) s_byGuid[info.guid] = info;
            }
            foreach (string gone in s_files.Keys.Where(p => !seen.Contains(p)).ToList()) s_files.Remove(gone);
        }

        static string Physical(string path) { try { return FileUtil.GetPhysicalPath(path); } catch (ArgumentException) { return null; } }

        static GraphInfo Info(string path)
        {
            string file = Physical(path), meta = file + ".meta";
            if (file == null || !File.Exists(file)) return null;
            bool variant = IsVariant(path);
            long ticks = File.GetLastWriteTimeUtc(file).Ticks;
            // A variant is cheap and follows its graph: read every time.
            if (!variant && s_files.TryGetValue(path, out var known) && known.ticks == ticks) return known.info;
            GraphInfo info;
            try { info = variant ? FromVariant(path, meta) : FromGraph(path, File.ReadAllText(file)); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            if (info != null) info.guid = AssetDatabase.AssetPathToGUID(path);
            s_files[path] = (ticks, info);
            return info;
        }

        static GraphInfo FromGraph(string path, string text)
        {
            var name = s_name.Match(text);
            string shader = name.Success ? Regex.Unescape(name.Groups[1].Value) : "";
            if (string.IsNullOrWhiteSpace(shader) || shader == "Default Shader") shader = "Graphlit/" + Path.GetFileNameWithoutExtension(path);
            var template = s_template.Match(text);
            var kind = !template.Success || template.Groups[1].Value == "Lit" ? GraphKind.Lit
                : text.IndexOf("_customLighting\\\":true", StringComparison.Ordinal) < 0 ? GraphKind.Unlit
                : shader.IndexOf("Toon", StringComparison.OrdinalIgnoreCase) >= 0 || s_toonMark.IsMatch(text) ? GraphKind.Toon : GraphKind.CustomLit;
            return new GraphInfo { path = path, graphPath = path, shaderName = shader, kind = kind };
        }

        /// <summary>A .graphlitvariant: its settings are in its .meta (VariantImporter); the name is the graph's with the suffix.</summary>
        static GraphInfo FromVariant(string path, string meta)
        {
            if (!File.Exists(meta)) return null;
            var values = s_meta.Matches(File.ReadAllText(meta)).Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
            if (!values.TryGetValue("graphPath", out string graph) || string.IsNullOrEmpty(graph)) return null;
            string target = graph.StartsWith("Assets/", StringComparison.Ordinal) || graph.StartsWith("Packages/", StringComparison.Ordinal) ? graph
                : (Path.GetDirectoryName(path) ?? "").Replace('\\', '/') + "/" + graph + ".graphlit";
            if (!target.EndsWith(".graphlit", StringComparison.OrdinalIgnoreCase) && !target.EndsWith(".zsg", StringComparison.OrdinalIgnoreCase)) target += ".graphlit";
            var main = Info(target);
            if (main == null) return null;
            values.TryGetValue("nameSuffix", out string suffix);
            values.TryGetValue("outlinePass", out string outline);
            return new GraphInfo
            {
                path = path, graphPath = main.graphPath, kind = main.kind, outline = outline != null && outline != "0",
                shaderName = string.IsNullOrEmpty(suffix) ? main.shaderName : main.shaderName + " " + suffix
            };
        }
    }

    /// <summary>How a texture of a graph is sampled. st = the texture whose ST is applied; null = none, the UV as it is.</summary>
    internal sealed class GraphUv
    {
        public string st;
        public bool known = true;                                  // false = the UV comes from something that can't be followed
    }

    /// <summary>A value at an output of a graph, as far as it could be followed: f(texture channel) × properties × a number, with f = 1, 1 − c or lerp(1, c, property).
    /// Channels are given per component of what was asked for; one channel or one component = the same in all.</summary>
    internal sealed class GraphValue
    {
        public string texture;                                     // material property of the texture; null = none
        public string channels;                                    // "rgba" letters into the texture
        public GraphUv uv;
        public readonly List<(string property, string channels, int type)> factors = new List<(string, string, int)>();
        public Vector4 constant = Vector4.one;                     // per component asked for
        public int op;                                             // 0 = c, 1 = 1 − c, 2 = lerp(1, c, lerpBy)
        public string lerpBy;

        public bool IsOne => texture == null && factors.Count == 0 && constant == Vector4.one;
        public bool IsBare => texture != null && factors.Count == 0 && constant == Vector4.one && op == 0;
    }

    /// <summary>The wiring of one graph file, read with JsonUtility. Follows the inputs of the template node back through the nodes it knows (q9 §2.3); a custom function or a subgraph stops it.</summary>
    internal sealed class GraphWiring
    {
#pragma warning disable 0649   // filled in by JsonUtility
        [Serializable] sealed class FileJson { public DataJson data; public List<NodeJson> nodes; }
        [Serializable] sealed class DataJson { public string shaderName; public List<PropertyJson> properties; }
        [Serializable] internal sealed class PropertyJson { public string guid, referenceName, displayName, customAttributes; public int type, defaultAttributes, declaration; }
        [Serializable] sealed class NodeJson { public string type, guid, data; public List<LinkJson> connections; }
        [Serializable] sealed class LinkJson { public int a, b; public string node; }
#pragma warning restore 0649

        public const int Color = 3, Alpha = 4, Cutoff = 5, Roughness = 6, Metallic = 7, Occlusion = 8, Emission = 9, Normal = 10;   // inputs of the templates
        const int FinalAlbedo = 5, FinalAlpha = 8, FinalRoughness = 6, FinalMetallic = 7, FinalEmission = 4;                         // inputs of Blend Final Color

        readonly Dictionary<string, NodeJson> _nodes = new Dictionary<string, NodeJson>();
        readonly Dictionary<string, PropertyJson> _properties = new Dictionary<string, PropertyJson>();
        readonly Dictionary<string, string> _registers = new Dictionary<string, string>();   // variable name → node that registers it
        NodeJson _template;

        public bool IsLit { get; private set; }
        /// <summary>The template takes its color from Blend Final Color: the graph lights itself.</summary>
        public bool OwnLighting { get; private set; }
        public IEnumerable<PropertyJson> Properties => _properties.Values;

        static readonly Regex s_ref = new Regex("\"_ref\"\\s*:\\s*\"([^\"]+)\""), s_varName = new Regex("\"_name\"\\s*:\\s*\"([^\"]*)\""), s_swizzle = new Regex("\"swizzle\"\\s*:\\s*\"([^\"]*)\"");
        static readonly Regex s_number = new Regex("\"_value\"\\s*:\\s*(-?[0-9][0-9.eE+-]*)"), s_vector = new Regex("\"_value\"\\s*:\\s*\\{\\s*\"x\"\\s*:\\s*([^,]+),\\s*\"y\"\\s*:\\s*([^,]+),\\s*\"z\"\\s*:\\s*([^,]+),\\s*\"w\"\\s*:\\s*([^}]+)\\}");

        public static GraphWiring Load(string path)
        {
            string file;
            try { file = FileUtil.GetPhysicalPath(path); } catch (ArgumentException) { return null; }
            try { return File.Exists(file) ? new GraphWiring(File.ReadAllText(file)) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }

        public GraphWiring(string json)
        {
            var parsed = JsonUtility.FromJson<FileJson>(json);
            if (parsed?.nodes == null) return;
            foreach (var p in parsed.data?.properties ?? new List<PropertyJson>()) if (!string.IsNullOrEmpty(p.guid)) _properties[p.guid] = p;
            foreach (var n in parsed.nodes)
            {
                if (string.IsNullOrEmpty(n.guid)) continue;
                _nodes[n.guid] = n;
                string kind = Kind(n);
                if (kind == "RegisterVariableNode") { var m = s_varName.Match(n.data ?? ""); if (m.Success) _registers[m.Groups[1].Value] = n.guid; }
                if (kind == "LitTemplate" || kind == "UnlitTemplate") { _template ??= n; }
            }
            if (_template == null) return;
            IsLit = Kind(_template) == "LitTemplate";
            var color = Input(_template, Color);
            OwnLighting = color != null && _nodes.TryGetValue(color.node, out var from) && Kind(from) == "BlendFinalColorNode";
        }

        public bool Traceable => _template != null && Port(Color, "rgb", _ => false) != null;

        /// <summary>Something is plugged into this input of the template (or of Blend Final Color).</summary>
        public bool Wired(int port)
        {
            if (_template == null) return false;
            if (!OwnLighting || port == Cutoff) return Input(_template, port) != null;
            int inner = port == Color ? FinalAlbedo : port == Alpha ? FinalAlpha : port == Roughness ? FinalRoughness : port == Metallic ? FinalMetallic : port == Emission ? FinalEmission : -1;
            return inner >= 0 && _nodes.TryGetValue(Input(_template, Color).node, out var final) && Input(final, inner) != null;
        }

        static string Kind(NodeJson n) { string t = n.type ?? ""; int dot = t.LastIndexOf('.'); return dot < 0 ? t : t.Substring(dot + 1); }

        static LinkJson Input(NodeJson n, int port) => n.connections?.FirstOrDefault(c => c.b == port);

        // ── Names ──

        /// <summary>The name of a property in the material (PropertyDescriptor.GetReferenceName): a keyword switch is _Toggle + its keyword, a global one is not in the material at all.</summary>
        public static string MaterialName(PropertyJson p)
        {
            if (p.type == 13) return p.declaration == 1 ? null : "_Toggle" + KeywordOf(p);
            string r = p.referenceName?.Trim() ?? "";
            if (r == "_") return "_" + new string((p.displayName ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
            if (r.Length == 0) return "_" + (p.guid ?? "").Replace('-', '_');
            return r;
        }

        /// <summary>The keyword of a keyword switch: the last word of its reference name.</summary>
        public static string KeywordOf(PropertyJson p)
        {
            var words = (p.referenceName ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? "" : words[words.Length - 1];
        }

        PropertyJson PropertyOf(NodeJson n)
        {
            var m = s_ref.Match(n.data ?? "");
            return m.Success && _properties.TryGetValue(m.Groups[1].Value, out var p) ? p : null;
        }

        /// <summary>Textures the graph reads as normal maps.</summary>
        public IEnumerable<string> NormalMaps() => _properties.Values.Where(p => p.type == 7 && (p.defaultAttributes & 64) != 0).Select(MaterialName);

        // ── Following the wiring ──

        /// <param name="port">An input of the template, or of Blend Final Color when the graph lights itself.</param>
        /// <param name="want">The components wanted, as "rgba" letters.</param>
        /// <param name="keywordOn">Whether a keyword is on in the material.</param>
        public GraphValue Port(int port, string want, Func<string, bool> keywordOn)
        {
            if (_template == null) return null;
            var at = _template;
            if (OwnLighting && port != Cutoff)
            {
                int inner = port == Color ? FinalAlbedo : port == Alpha ? FinalAlpha : port == Roughness ? FinalRoughness : port == Metallic ? FinalMetallic : port == Emission ? FinalEmission : -1;
                if (inner < 0 || !_nodes.TryGetValue(Input(_template, Color).node, out at)) return null;
                port = inner;
            }
            var link = Input(at, port);
            return link == null ? null : Trace(link.node, link.a, want, keywordOn, 0);
        }

        static int Index(char c) => c == 'r' || c == 'x' ? 0 : c == 'g' || c == 'y' ? 1 : c == 'b' || c == 'z' ? 2 : c == 'a' || c == 'w' ? 3 : -1;

        /// <summary>The letter of one component in a list of them; otherwise.</summary>
        static char At(string letters, char component, char otherwise) { int i = Index(component); return i >= 0 && i < letters.Length ? letters[i] : otherwise; }

        GraphValue Trace(string guid, int port, string want, Func<string, bool> keywordOn, int depth)
        {
            if (depth > 64 || !_nodes.TryGetValue(guid, out var n)) return null;
            GraphValue Next(int input, string w) { var l = Input(n, input); return l == null ? null : Trace(l.node, l.a, w, keywordOn, depth + 1); }
            string kind = Kind(n);
            switch (kind)
            {
                case "SampleTexture2DNode": case "SampleTexture2DLodNode": case "SampleTexture2DBiasNode":
                {
                    var texLink = Input(n, 1);
                    var p = texLink != null && _nodes.TryGetValue(texLink.node, out var texNode) ? PropertyOf(texNode) : null;
                    string all = port == 2 ? "rgb" : port == 3 ? "rgba" : port >= 4 && port <= 7 ? "rgba".Substring(port - 4, 1) : null;
                    if (p == null || all == null) return null;
                    string channels = all.Length == 1 ? all : new string(want.Select(c => At(all, c, 'r')).ToArray());
                    return new GraphValue { texture = MaterialName(p), channels = channels, uv = Uv(n) };
                }
                case "FloatNode":
                {
                    var m = s_number.Match(n.data ?? "");
                    float v = m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 0f;
                    return new GraphValue { constant = new Vector4(v, v, v, v) };
                }
                case "ColorNode":
                {
                    var m = s_vector.Match(n.data ?? "");
                    if (!m.Success) return null;
                    var c = new Vector4();
                    for (int i = 0; i < 4; i++) c[i] = float.TryParse(m.Groups[i + 1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 0f;
                    var value = new GraphValue();
                    for (int i = 0; i < 4; i++) value.constant[i] = i < want.Length && Index(want[i]) >= 0 ? c[Index(want[i])] : 1f;
                    return value;
                }
                case "KeywordPropertyNode":
                {
                    var p = PropertyOf(n);
                    return p == null ? null : Next(keywordOn(KeywordOf(p)) ? 1 : 2, want);
                }
                case "MultiplyNode": return Product(Next(0, want), Next(1, want));
                case "SwizzleNode":
                {
                    var m = s_swizzle.Match(n.data ?? "");
                    string s = m.Success ? m.Groups[1].Value : "";
                    var inner = new string(want.Select(c => At(s, c, '?')).ToArray());
                    return inner.IndexOf('?') >= 0 || s.Length == 0 ? null : Next(0, inner);
                }
                case "SplitNode": return port >= 0 && port < 4 ? Next(4, "rgba".Substring(port, 1)) : null;
                case "AppendNode":
                {
                    // Each input is one component.
                    var parts = want.Select(Index).Distinct().ToList();
                    return parts.Count == 1 && parts[0] >= 0 ? Next(parts[0], "r") : null;
                }
                case "LerpNode":
                {
                    GraphValue a = Next(0, want), b = Next(1, want), t = Next(2, "r");
                    if (a == null || b == null || t == null || !a.IsOne || !b.IsBare || t.texture != null || t.factors.Count != 1 || t.constant != Vector4.one) return null;
                    b.op = 2; b.lerpBy = t.factors[0].property;
                    return b;
                }
                case "OneMinusNode":
                {
                    var v = Next(0, want);
                    if (v == null || !v.IsBare) return null;
                    v.op = 1;
                    return v;
                }
                case "RegisterVariableNode": case "PreviewNode": return Next(0, want);
                case "FetchVariableNode":
                {
                    var m = s_varName.Match(n.data ?? "");
                    return m.Success && _registers.TryGetValue(m.Groups[1].Value, out string from) ? Trace(from, 1, want, keywordOn, depth + 1) : null;
                }
                case "BlendFinalColorNode": return port == 0 ? Next(FinalAlbedo, want) : port == 1 ? Next(FinalAlpha, want) : null;
            }
            if (!kind.EndsWith("PropertyNode", StringComparison.Ordinal) || kind == "Texture2DPropertyNode") return null;
            var prop = PropertyOf(n);
            if (prop == null || MaterialName(prop) == null) return null;
            var factor = new GraphValue();
            // Numbers are one component; colors and vectors have theirs.
            string own = prop.type == 1 || prop.type == 6 || prop.type == 12 ? "r" : new string(want.Select(c => At("rgba", c, 'r')).ToArray());
            factor.factors.Add((MaterialName(prop), own, prop.type));
            return factor;
        }

        static GraphValue Product(GraphValue a, GraphValue b)
        {
            if (a == null || b == null || a.texture != null && b.texture != null) return null;
            var (tex, other) = a.texture != null ? (a, b) : (b, a);
            if (other.op != 0) return null;
            tex.factors.AddRange(other.factors);
            tex.constant = Vector4.Scale(tex.constant, other.constant);
            return tex;
        }

        /// <summary>No UV input: the UV as it is. Otherwise the ST of the texture whose ST port is wired somewhere before.</summary>
        GraphUv Uv(NodeJson sample)
        {
            var link = Input(sample, 0);
            if (link == null) return new GraphUv();
            var seen = new HashSet<string>();
            var open = new Queue<(string node, int depth)>();
            open.Enqueue((link.node, 0));
            while (open.Count > 0)
            {
                var (guid, d) = open.Dequeue();
                if (!seen.Add(guid) || d > 8 || !_nodes.TryGetValue(guid, out var n)) continue;
                if (Kind(n) == "FetchVariableNode" && s_varName.Match(n.data ?? "") is Match m && m.Success && _registers.TryGetValue(m.Groups[1].Value, out string from)) { open.Enqueue((from, d + 1)); continue; }
                foreach (var c in n.connections ?? new List<LinkJson>())
                {
                    if (c.a == 2 && _nodes.TryGetValue(c.node, out var p) && Kind(p) == "Texture2DPropertyNode" && PropertyOf(p) is PropertyJson prop) return new GraphUv { st = MaterialName(prop) };
                    open.Enqueue((c.node, d + 1));
                }
            }
            return new GraphUv { known = false };
        }
    }
}
