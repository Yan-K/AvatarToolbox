using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>What a property of an unknown shader can stand for: the fields of q11 §3.2, in the order of the prototype.</summary>
    internal enum MatchSlot
    {
        BaseMap, BaseColor, NormalMap, NormalScale, MetallicMap, Metallic, SmoothnessMap, Smoothness, RoughnessMap, Roughness, OcclusionMap, OcclusionStrength,
        PackedMap, EmissionMap, EmissionColor, EmissionStrength, HeightMap, Height, Cutoff, AlphaMask, Cull, SpecularMap, Specular
    }

    /// <summary>The property a slot got, its score, how far ahead of the next one it was, and how sure that is.</summary>
    internal sealed class PropertyMatch
    {
        public string property;
        public int score, gap;
        public FieldConfidence confidence;
    }

    /// <summary>Scores every property of a shader for every slot by its name, display name and attributes, and gives each slot the best one (q11 §3.3).
    /// A port of research/q11-prototype~/automap_final.py: the same rules, the same numbers, the same result. Knows nothing of materials or files.</summary>
    internal static class PropertyMatcher
    {
        sealed class Rule
        {
            public readonly MatchSlot slot;
            public readonly string key;                            // the prototype's name: ties are broken by it
            public readonly char kind;                             // t texture, c color, n number
            public readonly string[] exact, phrases;
            public readonly HashSet<string> negatives;

            public Rule(MatchSlot slot, string key, char kind, string exact, string phrases, string negatives)
            {
                this.slot = slot; this.key = key; this.kind = kind;
                this.exact = exact.Split(' ');
                this.phrases = phrases.Split(' ');
                this.negatives = new HashSet<string>(negatives.Length == 0 ? Array.Empty<string>() : negatives.Split(' '));
            }
        }

        static readonly Rule[] s_rules =
        {
            new Rule(MatchSlot.BaseMap, "base.map", 't', "_MainTex _BaseMap _BaseColorMap _BaseColorTexture _Albedo _AlbedoMap _AlbedoTex _Diffuse _DiffuseMap _DiffuseTex _DiffuseTexture _ColorMap _ColorTexture _MainTexture _BASE_COLOR_MAP _UnlitColorMap _Tex _Texture",
                "basecolor albedo diffuse maintex basemap colormap basetex texturesample", "mask normal bump emission emissive metallic smoothness roughness occlusion ao adjust"),
            new Rule(MatchSlot.BaseColor, "base.color", 'c', "_Color _BaseColor _MainColor _AlbedoColor _DiffuseColor _TintColor _Tint _LitColor _BASE_COLOR _UnlitColor",
                "basecolor maincolor albedocolor diffusecolor tint", "emission emissive mask grid"),
            new Rule(MatchSlot.NormalMap, "normal.map", 't', "_BumpMap _NormalMap _NormalTex _NormalTexture _Normal _NormalMapTex _NORMAL_MAP", "normalmap bumpmap normaltex normal", "mask scale strength tangent bent height os"),
            new Rule(MatchSlot.NormalScale, "normal.scale", 'n', "_BumpScale _NormalScale _NormalStrength _NormalMapScale _NormalIntensity _NormalPower", "normalscale normalstrength bumpscale normalintensity normalpower", "mask"),
            new Rule(MatchSlot.MetallicMap, "metallic.map", 't', "_MetallicGlossMap _MetallicMap _MetallicTex _MetallicTexture _MetalMap _METALNESS_MAP _MetalnessMap", "metallicmap metalness metallicgloss metallictex metallic", ""),
            new Rule(MatchSlot.Metallic, "metallic.value", 'n', "_Metallic _MetallicStrength _Metalness _METALNESS _MetallicScale", "metallic metalness", "remap min max channel invert mask"),
            new Rule(MatchSlot.SmoothnessMap, "smoothness.map", 't', "_SmoothnessMap _SmoothnessTex _GlossMap _SpecGlossMap_", "smoothnessmap smoothnesstex glossmap glossiness", "metallic specular"),
            new Rule(MatchSlot.Smoothness, "smoothness.value", 'n', "_Smoothness _Glossiness _GlossMapScale _SmoothnessScale _Gloss", "smoothness glossiness gloss", "channel remap min max invert mask texture highlights reflections"),
            new Rule(MatchSlot.RoughnessMap, "roughness.map", 't', "_RoughnessMap _RoughnessTex _RoughnessTexture _SpecularRoughnessMap _SPECULAR_ROUGHNESS_MAP _SpecGlossMap__", "roughnessmap roughnesstex roughness", "metallic"),
            new Rule(MatchSlot.Roughness, "roughness.value", 'n', "_Roughness _RoughnessStrength _PerceptualRoughness _RoughnessScale _Glossiness", "roughness", "channel filtering remap min max invert mask"),
            new Rule(MatchSlot.OcclusionMap, "occlusion.map", 't', "_OcclusionMap _AOMap _AOTex _AmbientOcclusion _OcclusionTex _OcclusionTexture _AO", "occlusionmap aomap ambientocclusion occlusion", "bent"),
            new Rule(MatchSlot.OcclusionStrength, "occlusion.strength", 'n', "_OcclusionStrength _AOStrength _AOIntensity _OcclusionScale _OcclusionIntensity", "occlusionstrength aostrength occlusionintensity", ""),
            new Rule(MatchSlot.PackedMap, "packed.map", 't', "_MaskMap _PackedMap _PackedTex _ORMMap _ORM _MRA _MADS _MetallicRoughnessMap _MetallicRoughnessTexture _OcclusionRoughnessMetallic",
                "maskmap packedmap metallicroughness occlusionroughness ormmap metalaosmoothness", ""),
            new Rule(MatchSlot.EmissionMap, "emission.map", 't', "_EmissionMap _EmissiveColorMap _EmissionTex _EmissiveMap _EmissionTexture _EmissiveTex _Illum _EMISSION_COLOR_MAP",
                "emissionmap emissivemap emissivecolormap emissiontex emission emissive", "mask scroll"),
            new Rule(MatchSlot.EmissionColor, "emission.color", 'c', "_EmissionColor _EmissiveColor _EmissionTint _EMISSION_COLOR", "emissioncolor emissivecolor", "mask ldr"),
            new Rule(MatchSlot.EmissionStrength, "emission.strength", 'n', "_EmissionStrength _EmissionIntensity _EmissivePower _EmissionPower _EmissiveIntensity", "emissionstrength emissionintensity emissionpower emissiveintensity", "unit"),
            new Rule(MatchSlot.HeightMap, "height.map", 't', "_ParallaxMap _HeightMap _HeightTex _DisplacementMap", "heightmap parallaxmap displacementmap", "internal mask"),
            new Rule(MatchSlot.Height, "height.scale", 'n', "_Parallax _HeightScale _ParallaxStrength _HeightAmplitude", "parallaxstrength heightscale parallaxscale", "internal fog vr matcap water"),
            new Rule(MatchSlot.Cutoff, "alpha.cutoff", 'n', "_Cutoff _AlphaCutoff _AlphaClipThreshold _CutOff _AlphaClip _Cutout", "alphacutoff alphaclipthreshold cutoff", "enable shadow prepass postpass animation"),
            new Rule(MatchSlot.AlphaMask, "alpha.mask", 't', "_AlphaMask _AlphaMap _OpacityMap _AlphaTex _TransparencyMap _OPACITY_MAP", "alphamask alphamap opacitymap opacity", ""),
            new Rule(MatchSlot.Cull, "cull", 'n', "_Cull _CullMode _Culling _CullingMode _M_CullMode", "cullmode culling", "outline off shadow"),
            new Rule(MatchSlot.SpecularMap, "spec.map", 't', "_SpecGlossMap _SpecularMap _SpecularTex _SpecularColorMap _SPECULAR_COLOR_MAP", "specularmap specglossmap specularcolormap", "mask roughness"),
            new Rule(MatchSlot.Specular, "spec.color", 'c', "_SpecColor _SpecularColor _SPECULAR_COLOR", "specularcolor speccolor", "outline")
        };

        /// <summary>Words that point elsewhere, unless the slot's own names have them.</summary>
        static readonly HashSet<string> s_negatives = new HashSet<string>(("2nd 3rd 4th 2 3 4 second third detail outline decal noise dissolve fur glitter shadow shade rim audio link flipbook secondary layer backface back panosphere " +
            "parallax far video clear coat clearcoat sss subsurface water foam caustics ripple rain terrain splat vertex blend wet wetness reflection refraction lightmap matcap specular dummy sprite mirror " +
            "grad gradient gradation ramp fog anisotropy ltcgi vrsl tps sps dps grabpass distortion debug bakery old legacy").Split(' '));

        /// <summary>A display name that speaks of one of these is about something else, unless the slot starts with one of the prefixes.</summary>
        static readonly (string word, string[] slots)[] s_words =
        {
            ("normal", new[] { "normal" }), ("emission", new[] { "emission." }), ("emissive", new[] { "emission." }), ("roughness", new[] { "roughness." }),
            ("smoothness", new[] { "smoothness.", "packed.", "metallic.map", "base.map" }), ("metallic", new[] { "metallic.", "packed." }), ("occlusion", new[] { "occlusion.", "packed." }),
            ("height", new[] { "height." }), ("sheen", new string[0]), ("iridescence", new string[0]), ("thickness", new string[0]), ("shadow", new string[0]), ("fog", new string[0]),
            ("matcap", new string[0]), ("rim", new string[0]), ("outline", new string[0])
        };

        // Before s_ownWords, which needs them.
        static readonly Regex s_brace = new Regex(@"\{.*"), s_dashes = new Regex("--.*"), s_lowerUpper = new Regex("([a-z0-9])([A-Z])"), s_capitals = new Regex("([A-Z]+)([A-Z][a-z])"),
            s_letterDigit = new Regex(@"([A-Za-z])(\d)"), s_split = new Regex("[^a-z0-9]+"), s_notWord = new Regex("[^a-z0-9]");
        static readonly Dictionary<MatchSlot, Rule> s_bySlot = s_rules.ToDictionary(r => r.slot);
        static readonly Dictionary<Rule, HashSet<string>> s_ownWords = s_rules.ToDictionary(r => r, r => new HashSet<string>(r.exact.SelectMany(Tokens)));

        public static IEnumerable<MatchSlot> Slots => s_rules.Select(r => r.slot);
        public static bool IsTexture(MatchSlot slot) => s_bySlot[slot].kind == 't';

        // ── Words ──

        /// <summary>The words of a name: split at underscores, spaces, case changes and letters before digits; Poiyomi's {…} and --… go first.</summary>
        public static string[] Tokens(string s)
        {
            s = s_brace.Replace(s ?? "", ""); s = s_dashes.Replace(s, "");
            s = s_lowerUpper.Replace(s, "$1 $2"); s = s_capitals.Replace(s, "$1 $2"); s = s_letterDigit.Replace(s, "$1 $2");
            return s_split.Split(s.ToLowerInvariant()).Where(t => t.Length > 0).ToArray();
        }

        /// <summary>Lower case, letters and digits only.</summary>
        public static string Squash(string s) => s_notWord.Replace((s ?? "").ToLowerInvariant(), "");

        static char KindOf(ShaderProperty p) => p.type == NativeType.Texture ? (p.dimension == TextureDimension.Tex2D ? 't' : 'o') : p.type == NativeType.Color ? 'c' : p.type == NativeType.Vector ? 'v' : 'n';
        static bool Has(ShaderProperty p, ShaderPropertyFlags flag) => (p.flags & flag) != 0;

        // ── Scoring ──

        /// <summary>Null = no candidate at all. Contradictions of the display name are already taken off.</summary>
        public static int? Score(MatchSlot slot, ShaderProperty p)
        {
            var rule = s_bySlot[slot];
            var (score, _) = Raw(rule, p);
            if (score == null) return null;
            return Contradicts(rule, p) ? Math.Min(score.Value, 44) - (score < 60 ? 10 : 0) : score;
        }

        static (int? score, bool byName) Raw(Rule rule, ShaderProperty p)
        {
            if (KindOf(p) != rule.kind) return (null, false);
            string key = rule.key, n = p.name, sn = Squash(n), desc = p.display ?? "", sd = Squash(s_dashes.Replace(desc, ""));
            bool smooth = (sd.Contains("smooth") || sd.Contains("gloss")) && !sd.Contains("rough");
            if (key.StartsWith("smoothness", StringComparison.Ordinal) && sd.Contains("rough")) return (null, false);
            bool roughSlot = key.StartsWith("roughness", StringComparison.Ordinal);
            if (roughSlot && smooth) return (null, false);
            // The name says gloss, the display name says rough: then it is roughness, but never more than likely.
            bool conflict = roughSlot && sd.Contains("rough") && !sn.Contains("rough") && (sn.Contains("gloss") || sn.Contains("smooth"));
            if (roughSlot && !sn.Contains("rough") && !conflict) return (null, false);

            int score = 0;
            bool name = false, nearName = false;
            if (Array.IndexOf(rule.exact, n) >= 0) { score += 60; name = true; }
            else if (rule.exact.Any(e => e.ToLowerInvariant() == n.ToLowerInvariant() || Squash(e) == sn)) { score += 50; nearName = true; }
            else if (rule.phrases.Any(q => sn.EndsWith(q, StringComparison.Ordinal) || sn.StartsWith(q, StringComparison.Ordinal))) score += 30;
            else if (rule.phrases.Any(q => sn.Contains(q))) score += 20;
            if (rule.phrases.Any(q => sd == q || sd == q + "map" || sd == q + "texture")) score += 25;
            else if (rule.phrases.Any(q => sd.Contains(q))) score += 15;

            bool main = Has(p, ShaderPropertyFlags.MainTexture), mainColor = Has(p, ShaderPropertyFlags.MainColor);
            bool normal = Has(p, ShaderPropertyFlags.Normal) || p.texture == "bump";
            if (score == 0 && !(rule.slot == MatchSlot.BaseMap && main) && !(rule.slot == MatchSlot.BaseColor && mainColor) && !(rule.slot == MatchSlot.NormalMap && normal)) return (null, false);
            if (main) score += rule.slot == MatchSlot.BaseMap ? 50 : -40;
            if (mainColor) score += rule.slot == MatchSlot.BaseColor ? 50 : -40;
            if (normal) score += rule.slot == MatchSlot.NormalMap ? 20 : rule.kind == 't' ? -60 : 0;
            else if (rule.slot == MatchSlot.NormalMap && (p.texture == "white" || p.texture == "black")) score -= 30;
            if (rule.slot == MatchSlot.EmissionColor && Has(p, ShaderPropertyFlags.HDR)) score += 10;

            var negatives = new HashSet<string>(rule.negatives);
            if (rule.slot != MatchSlot.HeightMap && rule.slot != MatchSlot.Height) { negatives.UnionWith(s_negatives); negatives.ExceptWith(s_ownWords[rule]); }
            var hit = new HashSet<string>(Tokens(n));
            if (!name && !nearName) hit.UnionWith(Tokens(desc));
            hit.IntersectWith(negatives);
            if (hit.Count > 0 && !name) score -= 25 * Math.Min(2, hit.Count);
            if (Has(p, ShaderPropertyFlags.HideInInspector) && !name) score -= 15;
            if (conflict) score = Math.Min(Math.Max(score, 50), 59);
            return (score, name);
        }

        /// <summary>The display name speaks of another thing than the slot, and of nothing the slot itself is called.</summary>
        static bool Contradicts(Rule rule, ShaderProperty p)
        {
            string sd = Squash(s_dashes.Replace(p.display ?? "", ""));
            if (rule.phrases.Any(q => sd.Contains(q))) return false;
            var hit = s_words.Where(w => sd.Contains(w.word)).ToList();
            if (hit.Count == 0) return false;
            return !hit.Any(w => w.slots.Any(prefix => rule.key.StartsWith(prefix, StringComparison.Ordinal)));
        }

        // ── Pairing ──

        /// <summary>The best property for each slot: all pairs by score, each property and each slot used once. Slots without a candidate of 25 or more are not in it.</summary>
        public static Dictionary<MatchSlot, PropertyMatch> Match(IReadOnlyList<ShaderProperty> properties)
        {
            var candidates = new List<(int score, int index, Rule rule, string name)>();
            foreach (var rule in s_rules)
                for (int i = 0; i < properties.Count; i++)
                {
                    int? score = Score(rule.slot, properties[i]);
                    if (score >= 25) candidates.Add((score.Value, i, rule, properties[i].name));
                }
            // As the prototype sorts its tuples, highest first: score, then the earlier property, then the slot's key backwards.
            candidates.Sort((a, b) => a.score != b.score ? b.score.CompareTo(a.score) : a.index != b.index ? a.index.CompareTo(b.index) : string.CompareOrdinal(b.rule.key, a.rule.key));

            var bySlot = candidates.GroupBy(c => c.rule).ToDictionary(g => g.Key, g => g.ToList());
            var result = new Dictionary<MatchSlot, PropertyMatch>();
            var used = new HashSet<string>();
            foreach (var c in candidates)
            {
                if (result.ContainsKey(c.rule.slot) || used.Contains(c.name)) continue;
                var next = bySlot[c.rule].FirstOrDefault(x => x.name != c.name && !used.Contains(x.name));
                int gap = c.score - (next.name != null ? next.score : 0);
                var sure = c.score >= 60 && gap >= 20 ? FieldConfidence.Sure : c.score >= 45 && gap >= 10 ? FieldConfidence.Likely : FieldConfidence.Ask;
                result[c.rule.slot] = new PropertyMatch { property = c.name, score = c.score, gap = gap, confidence = sure };
                used.Add(c.name);
            }
            return result;
        }

        /// <summary>The prototype's name of a slot, as the comparison with it writes them.</summary>
        public static string KeyOf(MatchSlot slot) => s_bySlot[slot].key;
    }
}
