using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Graphlit of z3y, the PBR side (q9 §2): Lit, Standard Compatible and Unlit are read and written. The samples and the graphs people make are only read, through their wiring (GraphlitGraph);
    /// what can't be followed goes to the generic family. Only names, GUIDs and the formulas of the graphs are used, never Graphlit's code; shaders are loaded by the GUID of their file, never by a fixed fileID.</summary>
    internal sealed class GraphlitLit : ShaderFamily
    {
        public const string Lit = "lit", Standard = "standardcompatible", Unlit = "unlit";
        public const string KeyLit = "graphlit.lit", KeyStandard = "graphlit.standard", KeyUnlit = "graphlit.unlit";

        static readonly VariantInfo[] s_variants =
        {
            Graphlit.V(Lit, "Lit", "2918c08764a2abb41887082aebb996a1", "Graphlit/Lit", KeyLit, main: true),
            Graphlit.V(Standard, "Standard Compatible", "670c5101911e40b4a86f134562962c22", "Graphlit/Standard Compatible", KeyStandard),
            Graphlit.V(Unlit, "Unlit", "0066d2c6a2a3a074ca765f76afd7f2e4", "Graphlit/Unlit", KeyUnlit),
            // Samples: graphs like any other, read through their wiring.
            Graphlit.V("litsimple", null, "fcb6919e09a6f8f4c91d36305da420dd", "Graphlit/Samples/Lit Simple", null, write: false),
            Graphlit.V("litold", null, "06647fe1f1938a0428b0ed9ad8b28ab2", "Hidden/Graphlit/Samples/Lit (Old Sample)", null, write: false),
            Graphlit.V("custompbr", null, "0a5b7f0f0be072444992ef3accdb730a", "Graphlit/Samples/CustomPBR", null, write: false),
            Graphlit.V("custom", null, "71789b39d274eec489e761e0d5c1cb6b", "Graphlit/Samples/Custom", null, write: false)
        };

        public override string Id => "graphlit.lit";
        public override string DisplayName => "Graphlit";
        public override FamilyGroup Group => FamilyGroup.General;
        public override int Order => 5;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { Graphlit.Mark };
        public override VariantInfo Recognize(string shader, Func<string, string> mark) => Graphlit.Recognize(shader, mark, false);
        public override DetectResult Detect(IMaterialAccess source) => Graphlit.Traceable(this, base.Detect(source), source);

        /// <summary>Lit's emission is HDR. Standard Compatible's is HDR and Gamma, and its _Metallic Gamma: without the shader that can't be told apart, and Lit is taken.</summary>
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_EmissionColor" ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            string key = Variant(detected.variant)?.compatKey ?? detected.compatKey;
            var reader = new GraphlitReader(source, result);
            switch (key)
            {
                case KeyLit: reader.Lit(); break;
                case KeyStandard: reader.Standard(); break;
                case KeyUnlit: reader.Unlit(); break;
                default: reader.Graph(GraphlitGraphs.Of(source)); break;
            }
        }

        /// <summary>The one asked for; without a choice: unlit sources → Unlit; the rest → Lit, or Standard Compatible when Lit would need a new mask texture that may not be made. Then whatever is there.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            if (asked != null && !asked.canWrite) asked = null;
            string first = asked?.id ?? (model.lighting.model == LightingModel.Unlit ? Unlit : GraphlitWriter.NeedsMask(model) && !options.CanBake(BakeKinds.Masks) ? Standard : Lit);
            foreach (string id in new[] { first, Lit, Standard, Unlit }.Distinct())
            {
                var shader = Variant(id)?.Load();
                if (shader != null) { variant = id; return shader; }
            }
            variant = null;
            return null;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            var w = new GraphlitWriter(model, target, options, result);
            switch (Variant(variant)?.compatKey)
            {
                case KeyStandard: w.Standard(); break;
                case KeyUnlit: w.Unlit(); break;
                default: w.Lit(); break;
            }
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => Variant(variant)?.compatKey != KeyUnlit && GraphlitWriter.DarkEmission(dark, target, true);

        /// <summary>Same shader: the values go over as they are, then render state and keywords are set from them, as the inspector would. The queue stays.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) => Graphlit.WriteNative(base.WriteNative(native, target, variant, options, result), native, result);

        public override TargetCaps Caps(string variant)
        {
            string key = Variant(variant ?? Lit)?.compatKey;
            var caps = new TargetCaps { emissions = key == KeyUnlit ? 0 : 1 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceQueue, BaseMap, BaseColor, VrcFallback);
            Add(WriteCap.Bake, AlphaMask, Layers, LayerBlend, LayerDecal);
            if (key == KeyUnlit)
            {
                Add(WriteCap.Exact, LightingUnlit);
                Add(WriteCap.Bake, BaseAdjust, DetailAlbedo, EmissionMask);
                return caps;
            }
            Add(WriteCap.Exact, TexOwnTiling, TexUvSet, NormalMap, NormalSecond, DetailAlbedo, Occlusion, PbrMetallic, PbrSmoothness, PbrFadeSplit, ModelField.Emission, LightingLambert);
            Add(WriteCap.Approx, Height, PbrHighlight, PbrEnvironment, BlinnPhong);
            Add(WriteCap.Bake, PbrSpecularWorkflow, EmissionMask, EmissionOwnUv);
            if (key == KeyStandard)
            {
                Add(WriteCap.Approx, PbrReflectance);
                Add(WriteCap.Bake, BaseAdjust);
                return caps;
            }
            Add(WriteCap.Exact, MainUvMotion, PbrReflectance, PbrClearCoat);
            Add(WriteCap.Approx, BaseAdjust, PbrAnisotropy);
            return caps;
        }
    }

    /// <summary>Graphlit's Toon and Toon Outline (q9 §2.7): a toon graph of its own, two shadow steps, one MatCap that adds before the light, one rim, an outline in object space.
    /// Toon graphs people make are read through their wiring and by the names Graphlit/Toon uses.</summary>
    internal sealed class GraphlitToon : ShaderFamily
    {
        public const string Toon = "toon", Outline = "toonoutline", Key = "graphlit.toon";

        static readonly VariantInfo[] s_variants =
        {
            Graphlit.V(Toon, "Toon", "b9546e45d1fb4e240a13e05f848fa124", "Graphlit/Toon", Key, group: "toon"),
            Graphlit.V(Outline, "Toon Outline", "136f046c9694c9246a2d865113f77b72", "Graphlit/Toon Outline", Key, "Toon", "toon")
        };

        public override string Id => "graphlit.toon";
        public override string DisplayName => "Graphlit Toon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 70;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { Graphlit.Mark };
        public override VariantInfo Recognize(string shader, Func<string, string> mark) => Graphlit.Recognize(shader, mark, true);
        public override DetectResult Detect(IMaterialAccess source) => Graphlit.Traceable(this, base.Detect(source), source);
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_EmissionColor" || property == "_MatCapColor" || property == "_RimColor" ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var reader = new GraphlitReader(source, result);
            if ((Variant(detected.variant)?.compatKey ?? detected.compatKey) == Key) reader.Toon(detected.variant == Outline || source.ShaderName == "Graphlit/Toon Outline"); else reader.Graph(GraphlitGraphs.Of(source));
        }

        /// <summary>The outline decides between the two, also when one of them was asked for: they share one line of the list.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            string first = model.outline != null && model.outline.width > 0f ? Outline : Toon;
            foreach (string id in new[] { first, first == Toon ? Outline : Toon })
            {
                var shader = Variant(id)?.Load();
                if (shader != null) { variant = id; return shader; }
            }
            variant = null;
            return null;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) =>
            new GraphlitWriter(model, target, options, result).Toon(variant == Outline);

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => GraphlitWriter.DarkEmission(dark, target, false);

        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) => Graphlit.WriteNative(base.WriteNative(native, target, variant, options, result), native, result);

        public override TargetCaps Caps(string variant)
        {
            var caps = new TargetCaps { layers = 0, matcaps = 1, rims = 1, emissions = 1, shadeSteps = 2 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, TexOwnTiling, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceQueue, BaseMap, BaseColor, AlphaMask, NormalMap,
                ShadeStep1, ShadeStep2, ShadeColorAlbedo, ShadeBorderTint, ModelField.Matcap, MatcapBefore, MatcapMask, Rim, RimEdge, RimMask, RimShade, ModelField.Emission, EmissionOwnUv,
                ModelField.Outline, OutlineMask, OutlineMap, VrcFallback);
            Add(WriteCap.Approx, LightingFlat, LightingLambert, ShadeStep3, ShadeColorMap, ShadeRamp, MatcapAfter, MatcapUnlit, OutlineAlbedoTint);
            Add(WriteCap.Bake, BaseAdjust, Layers, LayerBlend, LayerDecal, NormalSecond, DetailAlbedo, Occlusion, EmissionMask);
            return caps;
        }
    }

    /// <summary>What both families share: the table, how a graph is recognized, and the render state Graphlit's inspector sets (ShaderInspector.SetupSurfaceType, done again here).</summary>
    internal static class Graphlit
    {
        public const string Mark = "_GraphlitMaterial";
        public const PipelineMask Pipelines = PipelineMask.BuiltIn | PipelineMask.Urp;   // HDRP gets URP's passes, which it can't draw (q9 §2.2)
        public const string Tag = "RenderType";

        /// <param name="list">Its line in the target list; null = displayName.</param>
        public static VariantInfo V(string id, string name, string guid, string shader, string compat, string list = null, string group = null, bool main = false, bool write = true) => new VariantInfo
        {
            id = id, displayName = write ? name : null, listName = write ? list : null, shaderGuid = guid, shaderName = shader, pipelines = Pipelines, compatKey = compat, group = group, isMain = main, canWrite = write
        };

        // ── Recognizing ──

        /// <summary>A graph of either family: by its hidden property, its name, or its file. Toon graphs go to the toon family, the rest to the other one. Never a target.</summary>
        public static VariantInfo Recognize(string shader, Func<string, string> mark, bool toon)
        {
            var graph = GraphlitGraphs.Find(shader);
            if (graph == null && mark(Mark) == null && !shader.StartsWith("Graphlit/", StringComparison.Ordinal)) return null;
            bool isToon = graph != null ? graph.kind == GraphKind.Toon : shader.IndexOf("Toon", StringComparison.OrdinalIgnoreCase) >= 0;
            return isToon == toon ? new VariantInfo { pipelines = Pipelines, canWrite = false } : null;
        }

        /// <summary>A graph that is not in the table only counts as long as its wiring can be followed; otherwise the generic family and the mapping wizard take it.</summary>
        public static DetectResult Traceable(ShaderFamily family, DetectResult found, IMaterialAccess source)
        {
            if (found == null || found.compatKey != null) return found;
            var graph = GraphlitGraphs.Of(source);
            if (graph == null || !graph.Traceable) return null;
            found.evidence = "graph";
            if (found.confidence > 0.9f) found.confidence = 0.9f;
            return found;
        }

        // ── Render state ──

        /// <summary>The fast path: the values as they were, then the inspector's own setup, and the queue of the source.</summary>
        public static bool WriteNative(bool copied, NativeBag native, WriteResult result)
        {
            if (!copied) return false;
            int queue = native.renderQueue;
            result.finish = t =>
            {
                Setup(t);
                Keywords(t);
                if (queue >= 0) t.SetQueue(queue);
            };
            return true;
        }

        /// <summary>Queue of a mode in Graphlit; with the queue offset of the model added, it is the queue of a material.</summary>
        public static int Queue(bool transparent, bool clips, bool transClipping) => transparent ? transClipping ? 2460 : 3000 : clips ? 2450 : 2000;

        /// <summary>ShaderInspector.SetupSurfaceType of Graphlit, written anew: render type, queue, depth writing, blending and the two keywords from _Surface, _Blend, _AlphaClip and _TransClipping. Returns the queue.</summary>
        public static int Setup(IMaterialAccess t)
        {
            if (!t.Has("_Surface")) return -1;
            bool transparent = t.GetFloat("_Surface", 0f) > 0f, clips = t.GetFloat("_AlphaClip", 0f) > 0f, trans = t.GetFloat("_TransClipping", 0f) > 0f;
            int blend = t.GetInt("_Blend", 0);
            if (trans) t.SetFloat("_BlendModePreserveSpecular", 1f);
            bool preserve = t.GetFloat("_BlendModePreserveSpecular", 0f) > 0f;
            t.SetKeyword("_SURFACE_TYPE_TRANSPARENT", transparent);
            t.SetKeyword("_ALPHATEST_ON", clips);
            t.SetFloat("_AlphaToMask", clips ? 1f : 0f);
            int queue;
            if (transparent)
            {
                var (src, dst) = blend == 1 ? (BlendMode.One, BlendMode.OneMinusSrcAlpha) : blend == 2 ? (BlendMode.SrcAlpha, BlendMode.One) : blend == 3 ? (BlendMode.DstColor, BlendMode.Zero)
                    : (preserve ? BlendMode.One : BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha);
                t.SetTag(Tag, trans ? "TransparentCutout" : "Transparent");
                t.SetInt("_SrcBlend", (int)src); t.SetInt("_DstBlend", (int)dst);
                t.SetInt("_ZWrite", trans ? 1 : 0);
                queue = Queue(true, clips, trans);
            }
            else
            {
                t.SetTag(Tag, clips ? "TransparentCutout" : "Opaque");
                t.SetInt("_SrcBlend", (int)BlendMode.One); t.SetInt("_DstBlend", (int)BlendMode.Zero);
                t.SetInt("_ZWrite", 1);
                queue = Queue(false, clips, false);
            }
            t.SetQueue(queue);
            return queue;
        }

        /// <summary>The keywords Graphlit's inspector sets from the textures, and those of the switches. Only what the shader declares.</summary>
        public static void Keywords(IMaterialAccess t)
        {
            foreach (var (texture, keyword) in s_textureKeywords)
                if (t.Has(texture) && Declares(t, keyword)) t.SetKeyword(keyword, t.GetTexture(texture, TexRole.Data, UvBase.Raw, false)?.texture != null);
            // Toon's _Toggle_EMISSION is a plain switch without a keyword.
            foreach (string keyword in s_switches)
                if (t.Has("_Toggle" + keyword) && Declares(t, keyword)) t.SetKeyword(keyword, t.GetFloat("_Toggle" + keyword, 0f) != 0f);
            if (t.Has("_SpecularHighlights")) t.SetKeyword("_SPECULARHIGHLIGHTS_OFF", t.GetFloat("_SpecularHighlights", 1f) == 0f);
            if (t.Has("_GlossyReflections")) t.SetKeyword("_GLOSSYREFLECTIONS_OFF", t.GetFloat("_GlossyReflections", 1f) == 0f);
        }

        static bool Declares(IMaterialAccess t, string keyword) => t.Material != null && t.Material.shader != null && t.Material.shader.keywordSpace.FindKeyword(keyword).isValid;

        static readonly (string texture, string keyword)[] s_textureKeywords =
        {
            ("_MaskMap", "_MASKMAP"), ("_BumpMap", "_NORMALMAP"), ("_ParallaxMap", "_PARALLAXMAP"), ("_DetailAlbedoMap", "_DETAIL_ALBEDO"), ("_DetailNormalMap", "_DETAIL_NORMAL"),
            ("_TangentMap", "_TANGENTMAP"), ("_MetallicGlossMap", "_METALLICGLOSSMAP"), ("_OcclusionMap", "_OCCLUSION"), ("_DetailMask", "_DETAIL_MASK")
        };

        static readonly string[] s_switches = { "_EMISSION", "_GSAA", "_AUDIOLINK_EMISSION", "_WIND", "_PIXELUV", "_ANISOTROPY", "_COAT", "_THINFILM" };
    }
}
