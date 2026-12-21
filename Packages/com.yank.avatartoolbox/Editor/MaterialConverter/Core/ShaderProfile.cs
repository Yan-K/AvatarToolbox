using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>The places of the model a property of an unknown shader can stand for (q11 §3.2). Textures that hold numbers are in <see cref="PackedMap"/>s.</summary>
    internal enum Slot { BaseMap, BaseColor, NormalMap, NormalScale, Metallic, Smoothness, Roughness, Specular, OcclusionStrength, EmissionMap, EmissionColor, EmissionStrength, HeightMap, Height, Cutoff, AlphaMask, Cull }

    /// <summary>What a channel of a texture holds.</summary>
    internal enum Part { None, Metallic, Smoothness, Roughness, Occlusion, Specular }

    /// <summary>One property as the shader declares it; for a shader that is gone, as the material saved it.</summary>
    internal sealed class ShaderProperty
    {
        public string name, display;
        public NativeType type;
        public ShaderPropertyFlags flags;
        public string[] attributes = Array.Empty<string>();
        public Vector4 value;                                      // the default; Float and Integer in x
        public string texture;                                     // the default of a texture: white, black, gray, bump…

        public bool IsTexture => type == NativeType.Texture;
        public bool IsNumber => type == NativeType.Float || type == NativeType.Integer;
        public bool IsColor => type == NativeType.Color || type == NativeType.Vector;
        public bool IsHidden => (flags & ShaderPropertyFlags.HideInInspector) != 0;
    }

    /// <summary>A texture of numbers, and which of them is in which channel (q11 §3.4).</summary>
    internal sealed class PackedMap
    {
        public string property;
        public readonly Part[] channels = new Part[4];
        public FieldConfidence confidence = FieldConfidence.Sure;

        public bool Holds(Part part) => Array.IndexOf(channels, part) >= 0;
        /// <summary>The channel to read it from; −1 = not in here. Of a gray texture G, as Unity's own shaders read occlusion.</summary>
        public int ChannelOf(Part part) => part == Part.Occlusion && channels[1] == part ? 1 : Array.IndexOf(channels, part);
    }

    /// <summary>Which property of a shader is which field of the model. The generic family reads and writes only through this.
    /// Order of the sources (feedback §3): the user's saved mapping, then scoring, then the exact names of the dictionary. Only the names are here yet; mapping and scoring go into <see cref="Match"/>, before them.</summary>
    internal sealed class ShaderProfile
    {
        public readonly string shaderName;                         // null = the shader is gone
        public readonly IReadOnlyList<ShaderProperty> properties;
        public readonly Dictionary<Slot, string> slots = new Dictionary<Slot, string>();
        public readonly List<PackedMap> maps = new List<PackedMap>();
        public readonly Dictionary<string, FieldConfidence> confidence = new Dictionary<string, FieldConfidence>();
        public string renderType;                                  // the tag of the first SubShader; null = none
        public int queue = 2000;                                   // the shader's own
        readonly Dictionary<string, ShaderProperty> _byName = new Dictionary<string, ShaderProperty>();

        ShaderProfile(string shaderName, List<ShaderProperty> properties)
        {
            this.shaderName = shaderName; this.properties = properties;
            foreach (var p in properties) _byName[p.name] = p;
            Match();
        }

        public string this[Slot slot] => slots.TryGetValue(slot, out string p) ? p : null;
        public ShaderProperty Property(string name) => name != null && _byName.TryGetValue(name, out var p) ? p : null;
        public bool Has(string name) => name != null && _byName.ContainsKey(name);
        public FieldConfidence ConfidenceOf(string property) => property != null && confidence.TryGetValue(property, out var c) ? c : FieldConfidence.Sure;
        /// <summary>The first map that holds it; null = none.</summary>
        public PackedMap MapOf(Part part) => maps.FirstOrDefault(m => m.Holds(part));

        /// <summary>A property the model takes care of: a slot, a map, or the render state.</summary>
        public bool Owns(string property) => slots.ContainsValue(property) || maps.Any(m => m.property == property) || s_renderState.Contains(property);

        // ── Making one ──

        static readonly Dictionary<Shader, ShaderProfile> s_cache = new Dictionary<Shader, ShaderProfile>();
        static int s_cacheVersion = -1;

        public static ShaderProfile Of(Shader shader)
        {
            if (shader == null) return new ShaderProfile(null, new List<ShaderProperty>());
            if (s_cacheVersion != ShaderIndex.Version) { s_cache.Clear(); s_cacheVersion = ShaderIndex.Version; }
            if (s_cache.TryGetValue(shader, out var known)) return known;
            var list = new List<ShaderProperty>();
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                var type = shader.GetPropertyType(i);
                var p = new ShaderProperty
                {
                    name = shader.GetPropertyName(i), display = shader.GetPropertyDescription(i), flags = shader.GetPropertyFlags(i), attributes = shader.GetPropertyAttributes(i),
                    type = type == ShaderPropertyType.Texture ? NativeType.Texture : type == ShaderPropertyType.Color ? NativeType.Color : type == ShaderPropertyType.Vector ? NativeType.Vector
                        : type == ShaderPropertyType.Int ? NativeType.Integer : NativeType.Float
                };
                if (type == ShaderPropertyType.Texture) p.texture = shader.GetPropertyTextureDefaultName(i);
                else if (type == ShaderPropertyType.Color || type == ShaderPropertyType.Vector) p.value = shader.GetPropertyDefaultVectorValue(i);
                else if (type == ShaderPropertyType.Int) p.value.x = shader.GetPropertyDefaultIntValue(i);
                else p.value.x = shader.GetPropertyDefaultFloatValue(i);
                list.Add(p);
            }
            return s_cache[shader] = new ShaderProfile(shader.name, list) { queue = shader.renderQueue, renderType = Tag(shader, "RenderType") };
        }

        /// <summary>A shader that is gone: the names the material saved.</summary>
        public static ShaderProfile Of(NativeBag saved) => new ShaderProfile(null, saved == null ? new List<ShaderProperty>() : saved.props.Select(p => new ShaderProperty
        {
            name = p.name, display = p.name, type = p.type, flags = (p.hdr ? ShaderPropertyFlags.HDR : 0) | (p.gamma ? ShaderPropertyFlags.Gamma : 0)
        }).ToList());

        static readonly ShaderTagId s_tag = new ShaderTagId("RenderType");

        static string Tag(Shader shader, string tag)
        {
            var data = ShaderUtil.GetShaderData(shader);
            if (data == null || data.SerializedSubshaderCount == 0) return null;
            string value = data.GetSerializedSubshader(0).FindTagValue(tag == "RenderType" ? s_tag : new ShaderTagId(tag)).name;
            return string.IsNullOrEmpty(value) ? null : value;
        }

        // ── The exact names (q11 §3.2) ──

        static readonly (Slot slot, NativeType kind, string names)[] s_slots =
        {
            (Slot.BaseMap, NativeType.Texture, "_MainTex _BaseMap _BaseColorMap _BaseColorTexture _Albedo _AlbedoMap _AlbedoTex _Diffuse _DiffuseMap _DiffuseTex _DiffuseTexture _ColorMap _ColorTexture _MainTexture _BASE_COLOR_MAP _UnlitColorMap _Tex _Texture"),
            (Slot.BaseColor, NativeType.Color, "_Color _BaseColor _MainColor _AlbedoColor _DiffuseColor _TintColor _Tint _LitColor _UnlitColor _BASE_COLOR"),
            (Slot.NormalMap, NativeType.Texture, "_BumpMap _NormalMap _NormalTex _NormalTexture _Normal _NormalMapTex _NORMAL_MAP"),
            (Slot.NormalScale, NativeType.Float, "_BumpScale _NormalScale _NormalStrength _NormalMapScale _NormalIntensity _NormalPower"),
            (Slot.Metallic, NativeType.Float, "_Metallic _MetallicStrength _MetallicScale _Metalness _METALNESS"),
            (Slot.Smoothness, NativeType.Float, "_Smoothness _Glossiness _GlossMapScale _SmoothnessScale _Gloss"),
            (Slot.Roughness, NativeType.Float, "_Roughness _RoughnessStrength _PerceptualRoughness _RoughnessScale"),
            (Slot.Specular, NativeType.Color, "_SpecColor _SpecularColor _SPECULAR_COLOR"),
            (Slot.OcclusionStrength, NativeType.Float, "_OcclusionStrength _AOStrength _AOIntensity _OcclusionScale _OcclusionIntensity"),
            (Slot.EmissionMap, NativeType.Texture, "_EmissionMap _EmissiveColorMap _EmissionTex _EmissiveMap _EmissionTexture _EmissiveTex _Illum _EMISSION_COLOR_MAP"),
            (Slot.EmissionColor, NativeType.Color, "_EmissionColor _EmissiveColor _EmissionTint _EMISSION_COLOR"),
            (Slot.EmissionStrength, NativeType.Float, "_EmissionStrength _EmissionIntensity _EmissivePower _EmissionPower _EmissiveIntensity"),
            (Slot.HeightMap, NativeType.Texture, "_ParallaxMap _HeightMap _HeightTex _DisplacementMap"),
            (Slot.Height, NativeType.Float, "_Parallax _HeightScale _ParallaxStrength _HeightAmplitude"),
            (Slot.Cutoff, NativeType.Float, "_Cutoff _AlphaCutoff _AlphaClipThreshold _CutOff _Cutout"),
            (Slot.AlphaMask, NativeType.Texture, "_AlphaMask _AlphaMap _OpacityMap _AlphaTex _TransparencyMap _OPACITY_MAP"),
            (Slot.Cull, NativeType.Float, "_Cull _CullMode _Culling _CullingMode _M_CullMode")
        };

        // M metallic, S smoothness, R roughness, O occlusion, C specular color, - nothing; one letter = the same in R, G and B.
        static readonly (string layout, string names)[] s_maps =
        {
            ("M--S", "_MetallicGlossMap"), ("CCCS", "_SpecGlossMap"),
            ("M", "_MetallicMap _MetallicTex _MetallicTexture _MetalMap _MetalnessMap _METALNESS_MAP"), ("S", "_SmoothnessMap _SmoothnessTex _GlossMap"),
            ("R", "_RoughnessMap _RoughnessTex _RoughnessTexture _SpecularRoughnessMap _SPECULAR_ROUGHNESS_MAP"), ("O", "_OcclusionMap _AOMap _AOTex _AmbientOcclusion _OcclusionTex _OcclusionTexture _AO"),
            ("CCC-", "_SpecularMap _SpecularTex _SpecularColorMap _SPECULAR_COLOR_MAP"),
            ("MO-S", "_MaskMap _MADS"), ("ORM-", "_ORMMap _ORM _OcclusionRoughnessMetallic"), ("MRO-", "_MRA"), ("-RM-", "_MetallicRoughnessMap _MetallicRoughnessTexture")
            // _PackedMap, _PackedTex: their name says nothing of the channels; left to the user's mapping.
        };

        static readonly HashSet<string> s_renderState = new HashSet<string>
        {
            "_SrcBlend", "_DstBlend", "_SrcBlendAlpha", "_DstBlendAlpha", "_BlendOp", "_BlendOpAlpha", "_ZWrite", "_ZTest", "_ColorMask", "_AlphaToMask", "_StencilRef", "_StencilComp", "_StencilPass", "_StencilFail",
            "_StencilZFail", "_StencilReadMask", "_StencilWriteMask", "_Mode", "_Surface", "_Blend", "_AlphaClip", "_SmoothnessTextureChannel", "_WorkflowMode", "_SpecularHighlights", "_EnvironmentReflections", "_GlossyReflections"
        };
        /// <summary>Moved by the render state of the model, not by name.</summary>
        public static bool IsRenderState(string name) => s_renderState.Contains(name);

        static string Plain(string name) => name.Replace("_", "").ToLowerInvariant();
        static bool Fits(ShaderProperty p, NativeType kind) => kind == NativeType.Texture ? p.IsTexture : kind == NativeType.Color ? p.IsColor : p.IsNumber;

        /// <summary>The first name that fits; the main texture and color as the shader marks them come before any name.</summary>
        void Match()
        {
            var byPlain = new Dictionary<string, ShaderProperty>();
            foreach (var p in properties) if (!byPlain.ContainsKey(Plain(p.name))) byPlain[Plain(p.name)] = p;
            var taken = new HashSet<string>();
            foreach (var (slot, kind, names) in s_slots)
            {
                var list = names.Split(' ');
                var flagged = slot == Slot.BaseMap ? properties.FirstOrDefault(p => p.IsTexture && (p.flags & ShaderPropertyFlags.MainTexture) != 0)
                    : slot == Slot.BaseColor ? properties.FirstOrDefault(p => p.IsColor && (p.flags & ShaderPropertyFlags.MainColor) != 0) : null;
                var named = list.Select(n => byPlain.TryGetValue(Plain(n), out var p) && Fits(p, kind) && !taken.Contains(p.name) ? p : null).Where(p => p != null).ToList();
                // A hidden one is mostly kept for baking light; the one beside it is what the user sees.
                var found = flagged ?? named.FirstOrDefault(p => !p.IsHidden) ?? named.FirstOrDefault();
                if (found == null) continue;
                slots[slot] = found.name; taken.Add(found.name);
                if (flagged != null && !list.Any(n => Plain(n) == Plain(flagged.name))) confidence[found.name] = FieldConfidence.Likely;
            }
            foreach (var (layout, names) in s_maps)
                foreach (string n in names.Split(' '))
                {
                    if (!byPlain.TryGetValue(Plain(n), out var p) || !p.IsTexture || taken.Contains(p.name)) continue;
                    var map = new PackedMap { property = p.name };
                    for (int i = 0; i < 4; i++) map.channels[i] = PartOf(layout.Length == 1 ? (i < 3 ? layout[0] : '-') : layout[i]);
                    // One whose display name only speaks of AO is no mask of HDRP (q11 §3.5).
                    if (layout == "MO-S" && Regex.IsMatch(p.display ?? "", @"\b(ao|occlusion)\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(p.display, "metal|mask|mads", RegexOptions.IgnoreCase))
                    {
                        for (int i = 0; i < 4; i++) map.channels[i] = i < 3 ? Part.Occlusion : Part.None;
                        map.confidence = FieldConfidence.Likely;
                    }
                    maps.Add(map); taken.Add(p.name);
                    if (map.confidence != FieldConfidence.Sure) confidence[p.name] = map.confidence;
                }
        }

        static Part PartOf(char c) => c == 'M' ? Part.Metallic : c == 'S' ? Part.Smoothness : c == 'R' ? Part.Roughness : c == 'O' ? Part.Occlusion : c == 'C' ? Part.Specular : Part.None;

        // ── Properties of tools, not of the look ──

        static readonly HashSet<string> s_internal = new HashSet<string> { "_texcoord", "_texcoord2", "__dirty", "unity_Lightmaps", "unity_LightmapsInd", "unity_ShadowMasks", "_QueueOffset", "_QueueControl", "_lilToonVersion" };
        static readonly Regex s_tools = new Regex("^(_BUILTIN_|_Dummy|shader_|footer_|m_start|m_end|s_start|s_end|g_start|g_end)");

        /// <summary>Never copied by name, never reported as lost: helpers of Shader Graph, Amplify, Thry and lilToon (q11 §3.6).</summary>
        public static bool IsInternal(string name) => s_internal.Contains(name) || s_tools.IsMatch(name);

        // ── Keywords of the drawers ──

        static readonly Regex s_toggle = new Regex(@"^(?:Material)?Toggle(Off)?(?:\(\s*(\w+)\s*\))?$"), s_enum = new Regex(@"^KeywordEnum\((.*)\)$");

        /// <summary>What [Toggle], [ToggleOff] and [KeywordEnum] switch for the values the target has now (q11 §3.8). Without a name, Toggle uses the property's name in capitals with _ON.</summary>
        public void ApplyDrawers(IMaterialAccess target)
        {
            foreach (var p in properties)
            {
                if (!p.IsNumber) continue;
                foreach (string attribute in p.attributes)
                {
                    float value = p.type == NativeType.Integer ? target.GetInt(p.name, (int)p.value.x) : target.GetFloat(p.name, p.value.x);
                    var toggle = s_toggle.Match(attribute);
                    if (toggle.Success)
                    {
                        bool off = toggle.Groups[1].Success;
                        string keyword = toggle.Groups[2].Success ? toggle.Groups[2].Value : p.name.ToUpperInvariant() + (off ? "_OFF" : "_ON");
                        target.SetKeyword(keyword, off ? value == 0f : value != 0f);
                        continue;
                    }
                    var choice = s_enum.Match(attribute);
                    if (!choice.Success) continue;
                    var names = choice.Groups[1].Value.Split(',').Select(n => n.Trim()).ToArray();
                    for (int i = 0; i < names.Length; i++) target.SetKeyword((p.name + "_" + names[i]).Replace(' ', '_').ToUpperInvariant(), Mathf.RoundToInt(value) == i);
                }
            }
        }

        // ── Shared with the families ──

        /// <summary>The display name of a property, for <see cref="ShaderFamily.Recognize"/>; null when the shader does not declare it.</summary>
        public static string Mark(Shader shader, string property)
        {
            int i = shader == null ? -1 : shader.FindPropertyIndex(property);
            return i < 0 ? null : shader.GetPropertyDescription(i) ?? "";
        }

        /// <summary>What a shader declares that the one it was made from does not. Empty when that one is not there to compare.</summary>
        public static IEnumerable<string> Added(Shader shader, Shader original)
        {
            for (int i = 0; shader != null && original != null && i < shader.GetPropertyCount(); i++)
                if (original.FindPropertyIndex(shader.GetPropertyName(i)) < 0) yield return shader.GetPropertyName(i);
        }

        static readonly string[] s_switchWords = { "Enable", "Use", "IsOn", "Active" };

        /// <summary>Switches a variant adds that are on from the start: a number that is not 0 by default, drawn as a Toggle or named like a switch.</summary>
        public static List<string> OnByDefault(Shader shader, Shader original)
        {
            var found = new List<string>();
            if (shader == null || original == null) return found;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                var type = shader.GetPropertyType(i);
                bool number = type == ShaderPropertyType.Float || type == ShaderPropertyType.Range, whole = type == ShaderPropertyType.Int;
                if (!number && !whole || original.FindPropertyIndex(name) >= 0 || (number ? shader.GetPropertyDefaultFloatValue(i) : shader.GetPropertyDefaultIntValue(i)) == 0f) continue;
                bool toggle = shader.GetPropertyAttributes(i).Any(a => a.IndexOf("Toggle", StringComparison.OrdinalIgnoreCase) >= 0);
                if (toggle || s_switchWords.Any(word => name.Contains(word))) found.Add(name);
            }
            return found;
        }

        /// <summary>Whether a shader draws in a pipeline (the rule of MaterialHealth).</summary>
        public static bool Fits(Shader shader, PipelineMask pipeline) => shader != null && MaterialHealth.FitsPipeline(shader, pipeline);
    }
}

namespace YanK.MaterialConverter
{
    internal static class NativePropExtensions
    {
        /// <summary>A texture slot with nothing in it.</summary>
        public static bool IsEmptyTexture(this NativeProp p) => p.type == NativeType.Texture && p.texture == null && p.textureGuid == null;
    }
}
