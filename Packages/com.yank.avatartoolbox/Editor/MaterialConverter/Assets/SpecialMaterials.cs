using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>Materials that are not the surface of an object, so converting them breaks something (detection.md §2.2). In the order in which they are asked.</summary>
    internal enum SpecialKind { None, Font, Particle, Ui, Sprite, Screen, Sky, TerrainAndTrees, Decal, Water, ScreenEffect, LensFlare, Fog, Helper, Data, Deforming, Hidden, EditorOnly }

    internal static class SpecialMaterials
    {
        /// <summary>How many there are of each kind, without those that are None.</summary>
        public static SortedDictionary<SpecialKind, int> Count(IEnumerable<FoundMaterial> found) =>
            new SortedDictionary<SpecialKind, int>(found.Where(f => f.Special != SpecialKind.None).GroupBy(f => f.Special).ToDictionary(g => g.Key, g => g.Count()));

        // ── The decision ──

        /// <summary>The only place that decides, from what the finder knows of the material so far.</summary>
        public static SpecialKind Of(FoundMaterial material)
        {
            if (material.IsPicked) return SpecialKind.None;
            bool normal = (material.Uses & kNormal) != 0, special = (material.Uses & ~(kNormal | kOther)) != 0;
            if (normal && special) return SpecialKind.None;
            var kind = material.IsSurface ? SpecialKind.None : First(material.ByShader, ByUse(material.Uses));
            if (material.IsScreen) kind = First(kind, SpecialKind.Screen);
            return kind == SpecialKind.None && material.Uses == 0 && IsForEditor(material.Path) ? SpecialKind.EditorOnly : kind;
        }

        static SpecialKind First(SpecialKind a, SpecialKind b) => a == SpecialKind.None || b != SpecialKind.None && b < a ? b : a;

        /// <summary>Icons and handles of editor tools.</summary>
        internal static bool IsForEditor(string path) => path != null && (path.Contains("/Editor/") || path.Contains("/Gizmos/"));

        /// <summary>The material inside a font asset of TextMesh Pro or UI Toolkit.</summary>
        internal static bool IsInFont(string path) => !string.IsNullOrEmpty(path) && !MaterialFinder.IsMaterialFile(path) && AssetDatabase.GetMainAssetTypeAtPath(path)?.Name.EndsWith("FontAsset", StringComparison.Ordinal) == true;

        // ── By the shader ──

        // One row for each kind: the numbers of Unity's built-in shaders, the name of the shader, what a Shader Graph was made for (the tag ShaderGraphTargetId) or the tag PreviewType.
        static readonly (SpecialKind kind, string builtIn, string name, string tags)[] s_rules =
        {
            (SpecialKind.Font, "", @"^tmpro/|textmeshpro|^gui/text|default font|msdf|3d ?text|/sdf ?(text|font)", null),
            (SpecialKind.Particle, "200-211 10720-10723", @"particle|^vfx/|/vfx[ /_]|\btrail\b", null),
            (SpecialKind.Ui, "10760-10768 10770 10782 10783", @"^ui/|/ui/|\bui$|supersampled ui", @"CanvasSubTarget\b"),
            (SpecialKind.Sprite, "10753 10757 10800", @"^sprites/|/sprites?/|2d/sprite", @"Sprite\w*SubTarget\b"),
            (SpecialKind.Screen, "", @"^video/|mirrorreflection|\bmirror\b|led screen|phonescreen|video ?screen|customrendertexture|^crt/", null),
            (SpecialKind.Sky, "103 104 106 108 10700", @"skybox|^sky/|panosphere", @"\bSkybox\b|SkySubTarget\b"),
            (SpecialKind.TerrainAndTrees, "10505 10509 10511 10600 10601 10606 10620 10623 14000-14003", @"terrain|speedtree|^nature/|tree (creator|soft)|\bgrass\b", null),
            (SpecialKind.Decal, "100", @"decal|^projector/", @"DecalSubTarget\b"),
            (SpecialKind.Water, "", @"\bwater\b|\bocean\b", @"\bWaterSubTarget\b"),
            (SpecialKind.ScreenEffect, "", @"screen ?fx|uberpost|\bbloom\b|\bblit\b|fullscreen|screen ?space|post-?process|underwater", @"FullscreenSubTarget\b"),
            (SpecialKind.LensFlare, "101", @"flare", null),
            (SpecialKind.Fog, "", @"\bfog\b|volumetric|light ?shaft|god ?ray", @"FogVolumeSubTarget\b"),
            (SpecialKind.Helper, "15300 15301", @"stencilinvis|genericstencil|depth ?only|occlu(der|sion)\b|shadow ?caster|light ?(level)? ?sensor|billboard ?icon|impostor", null),
            (SpecialKind.Data, "", @"audiolink/internal|audiolink(amplify|peakhold)|ltcgi.*(blur|blit)|light ?volumes?.*(debug|detector)", null),
            (SpecialKind.Deforming, "", @"penetrator|orifice|^raliv|\bsps\b|\bvat\b|vertex ?animation ?texture", null)
        };

        // Listed even on a particle or in a canvas. That a family knows a shader is not enough: the plain ones know particles and decals too.
        const string kSurface = @"liltoon|^_lil/|lilssao|lilssrt|pcss4lil|^macaron|cucumberworks|\.poiyomi/|poiyomi|nontoon|mtoon|nilotoon_(character|environment)$|^potatoon/(toon|simpletoon|eye|gem|fur)$|toon standard|toon lit|^silent/filamented|^mochie/(standard|uber|glass)|^standard|^universal render pipeline/(lit|complex lit|simple lit|unlit|baked lit)$|^hdrp/(lit|unlit|layeredlit|littessellation)|^unitychantoonshader|^unity toon shader$|^toon/toon( \(tessellation\))?$|^toon(\(tessellation\))?$|^toon(tessellation)? \(built-in\)$|^universal render pipeline/toon$|^hdrp/toon";

        const string kBuiltInGuid = "0000000000000000f000000000000000", kHidden = "Hidden/";

        static readonly Regex s_surface = Rule(kSurface);
        static readonly (SpecialKind kind, Regex name, Regex tags)[] s_byName = s_rules.Select(r => (r.kind, Rule(r.name), r.tags == null ? null : Rule(r.tags))).ToArray();
        static readonly Dictionary<long, SpecialKind> s_byNumber = s_rules.SelectMany(r => Numbers(r.builtIn).Select(n => (n, r.kind))).ToDictionary(p => p.n, p => p.kind);

        static Regex Rule(string pattern) => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static IEnumerable<long> Numbers(string ranges)
        {
            foreach (string range in ranges.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var ends = range.Split('-');
                for (long n = long.Parse(ends[0]); n <= long.Parse(ends[ends.Length - 1]); n++) yield return n;
            }
        }

        /// <summary>What a material with this shader is, whatever uses it.</summary>
        /// <param name="shaderName">Null when nobody knows it.</param>
        /// <param name="tags"><see cref="TagsOf"/>, or null.</param>
        /// <param name="known">A family knows the shader. Only counts for one that is hidden.</param>
        public static SpecialKind Of(string shaderGuid, long shaderFileId, string shaderName, string tags = null, bool known = false)
        {
            if (shaderGuid == kBuiltInGuid && s_byNumber.TryGetValue(shaderFileId, out var kind)) return kind;
            if (IsSurface(shaderName)) return SpecialKind.None;
            foreach (var rule in s_byName)
                if (shaderName != null && rule.name.IsMatch(shaderName) || !string.IsNullOrEmpty(tags) && rule.tags != null && rule.tags.IsMatch(tags)) return rule.kind;
            return !known && IsHidden(shaderName) ? SpecialKind.Hidden : SpecialKind.None;
        }

        /// <summary>The same for a material of the finder. What its family says also counts: lilToon and Poiyomi are recognized under any name, and for a shader that is gone only the family has a name.</summary>
        internal static (SpecialKind kind, bool surface) Of(string shaderGuid, long shaderFileId, string shaderName, string tags, DetectResult detected)
        {
            var family = detected.familyId == null ? null : ShaderFamilies.Find(detected.familyId);
            string name = shaderName ?? detected.originalShader ?? (detected.variant == null ? null : family?.Variant(detected.variant)?.shaderName);
            if (IsSurface(name) || family?.Group == FamilyGroup.Toon && IsSurface(family.DisplayName)) return (SpecialKind.None, true);
            return (Of(shaderGuid, shaderFileId, name, tags, detected.support != SourceSupport.Unknown && detected.confidence >= 0.6f), false);
        }

        public static bool IsSurface(string shaderName) => shaderName != null && s_surface.IsMatch(shaderName);
        public static bool IsHidden(string shaderName) => shaderName != null && shaderName.StartsWith(kHidden, StringComparison.Ordinal);

        static class Tags { public static readonly ShaderTagId target = new ShaderTagId("ShaderGraphTargetId"), preview = new ShaderTagId("PreviewType"); }

        /// <summary>The two tags that tell what a shader is for, of all its SubShaders.</summary>
        public static string TagsOf(Shader shader)
        {
            var data = ShaderUtil.GetShaderData(shader);
            return string.Join(" ", Enumerable.Range(0, data.SerializedSubshaderCount).Select(data.GetSerializedSubshader)
                .SelectMany(sub => new[] { sub.FindTagValue(Tags.target).name, sub.FindTagValue(Tags.preview).name }).Where(t => !string.IsNullOrEmpty(t)).Distinct());
        }

        // ── By what uses it ──

        // A bit for each kind, and one each for a renderer of meshes and for anything else.
        const int kOther = 1 << (int)SpecialKind.None, kNormal = 1 << 30;

        static readonly Dictionary<string, SpecialKind> s_components = new Dictionary<string, SpecialKind>
        {
            ["UnityEngine.TextMesh"] = SpecialKind.Font,
            ["UnityEngine.ParticleSystemRenderer"] = SpecialKind.Particle, ["UnityEngine.TrailRenderer"] = SpecialKind.Particle, ["UnityEngine.LineRenderer"] = SpecialKind.Particle, ["UnityEngine.VFX.VFXRenderer"] = SpecialKind.Particle,
            ["UnityEngine.UI.Graphic"] = SpecialKind.Ui, ["UnityEngine.CanvasRenderer"] = SpecialKind.Ui,
            ["UnityEngine.SpriteRenderer"] = SpecialKind.Sprite, ["UnityEngine.SpriteMask"] = SpecialKind.Sprite, ["UnityEngine.Tilemaps.TilemapRenderer"] = SpecialKind.Sprite, ["UnityEngine.U2D.SpriteShapeRenderer"] = SpecialKind.Sprite,
            ["UnityEngine.Skybox"] = SpecialKind.Sky,
            ["UnityEngine.Terrain"] = SpecialKind.TerrainAndTrees, ["UnityEngine.Tree"] = SpecialKind.TerrainAndTrees, ["UnityEngine.BillboardRenderer"] = SpecialKind.TerrainAndTrees,
            ["UnityEngine.Projector"] = SpecialKind.Decal, ["UnityEngine.Rendering.Universal.DecalProjector"] = SpecialKind.Decal, ["UnityEngine.Rendering.HighDefinition.DecalProjector"] = SpecialKind.Decal,
            ["UnityEngine.Rendering.Volume"] = SpecialKind.ScreenEffect, ["UnityEngine.Rendering.HighDefinition.CustomPassVolume"] = SpecialKind.ScreenEffect,
            ["UnityEngine.LensFlare"] = SpecialKind.LensFlare, ["UnityEngine.FlareLayer"] = SpecialKind.LensFlare
        };
        static readonly Dictionary<Type, SpecialKind> s_types = new Dictionary<Type, SpecialKind>();

        /// <summary>By name: the modules and packages they are in need not be there.</summary>
        static SpecialKind KindOf(Type component)
        {
            if (s_types.TryGetValue(component, out var kind)) return kind;
            for (var type = component; type != null && kind == SpecialKind.None; type = type.BaseType)
                if (type.Namespace == "TMPro") kind = SpecialKind.Font; else s_components.TryGetValue(type.FullName ?? "", out kind);
            return s_types[component] = kind;
        }

        /// <summary>One bit, to be put together with those of the other components.</summary>
        internal static int UseOf(Component component)
        {
            var kind = KindOf(component.GetType());
            if (kind != SpecialKind.None) return 1 << (int)kind;
            if (!(component is Renderer)) return kOther;
            // Texts in 3D and trees are drawn by a normal renderer beside them.
            foreach (var beside in component.GetComponents<Component>())
                if (beside != null && IsDrawnBeside(beside.GetType())) return 1 << (int)KindOf(beside.GetType());
            return kNormal;
        }

        static bool IsDrawnBeside(Type type)
        {
            if (KindOf(type) != SpecialKind.Font && KindOf(type) != SpecialKind.TerrainAndTrees) return false;
            for (; type != null; type = type.BaseType) if (type.Name == "TextMesh" || type.Name == "TMP_Text" || type.Name == "TMP_SubMesh" || type.Name == "Tree") return true;
            return false;
        }

        internal static readonly int SkyUse = 1 << (int)SpecialKind.Sky;

        /// <summary>None as soon as one of them is nothing special. Of several kinds the first.</summary>
        static SpecialKind ByUse(int uses)
        {
            if (uses == 0 || (uses & (kOther | kNormal)) != 0) return SpecialKind.None;
            int kind = 0;
            while ((uses & 1 << kind) == 0) kind++;
            return (SpecialKind)kind;
        }

        public static SpecialKind Of(IEnumerable<Component> users) => ByUse(users.Aggregate(0, (uses, c) => uses | UseOf(c)));

        // ── By its main texture: the picture of a camera ──

        /// <summary>The main colour in all the shaders there are. Not just any texture: many clothes have a render texture in a slot that does nothing.</summary>
        static readonly string[] s_main = { "_MainTex", "_BaseMap", "_BaseColorMap", "_BaseTexture", "_RenderTexture", "_Albedo" };
        internal const int AllMain = (1 << 6) - 1;
        const string kEmpty = "0";
        static readonly Regex s_guid = new Regex(@"\bguid:\s*([0-9a-fA-F]{32})");

        /// <summary>Which of the main slots a shader has, a bit for each. The file of a material also keeps those of shaders it had before.</summary>
        internal static int MainOf(Shader shader)
        {
            int slots = 0;
            for (int i = 0; i < s_main.Length; i++) if (shader.FindPropertyIndex(s_main[i]) >= 0) slots |= 1 << i;
            return slots;
        }

        /// <summary>What the main slots hold, from the text of a .mat: a guid, 0 for an empty slot, null for one that is not in the file. The file of a variant only has those it changed.</summary>
        internal static string[] MainTextures(string block)
        {
            const string entry = "\n    - ";
            var textures = new string[s_main.Length];
            int from = block.IndexOf("m_TexEnvs:", StringComparison.Ordinal);
            if (from < 0) return textures;
            int end = block.IndexOf("\n    m_", from, StringComparison.Ordinal);
            if (end < 0) end = block.Length;
            for (int at = Next(from); at >= 0;)
            {
                int name = at + entry.Length, next = Next(name);
                int slot = Array.FindIndex(s_main, s => string.CompareOrdinal(block, name, s, 0, s.Length) == 0 && name + s.Length < end && block[name + s.Length] == ':');
                if (slot >= 0)
                {
                    int texture = block.IndexOf("m_Texture:", name, StringComparison.Ordinal), close = texture < 0 ? -1 : block.IndexOf('}', texture);
                    var guid = close < 0 ? Match.Empty : s_guid.Match(block, texture, close - texture);
                    textures[slot] = guid.Success ? guid.Groups[1].Value : kEmpty;
                }
                at = next;
            }
            return textures;

            int Next(int start) => start < end ? block.IndexOf(entry, start, end - start, StringComparison.Ordinal) : -1;
        }

        /// <param name="files"><see cref="MainTextures"/> of the material, then of its parents from the nearest on.</param>
        /// <param name="slots"><see cref="MainOf"/> its shader, or all when that is gone.</param>
        internal static bool IsScreen(IReadOnlyList<string[]> files, int slots = AllMain)
        {
            for (int i = 0; i < s_main.Length; i++)
                if ((slots & 1 << i) != 0 && IsRenderTexture(files.Select(f => i < f.Length ? f[i] : null).FirstOrDefault(t => !string.IsNullOrEmpty(t)))) return true;
            return false;
        }

        /// <summary>From the text of the material in a .mat.</summary>
        public static bool IsScreen(string block) => IsScreen(new[] { MainTextures(block) });

        /// <summary>For one whose file can't be read, or has not been saved.</summary>
        public static bool IsScreen(IMaterialAccess material) => s_main.Any(slot => material.GetTexture(slot, TexRole.Color, UvBase.Main)?.texture is RenderTexture);

        static bool IsRenderTexture(string guid)
        {
            string path = guid == null || guid == kEmpty ? null : AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path)) return false;
            return path.EndsWith(".renderTexture", StringComparison.OrdinalIgnoreCase)
                // A custom render texture.
                || path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && typeof(RenderTexture).IsAssignableFrom(AssetDatabase.GetMainAssetTypeAtPath(path));
        }
    }
}
