using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Silent's Filamented, Built-in only. The four main shaders are Standard's with Filament's lighting, under the same names: Standard, Standard (Specular setup) and
    /// Autodesk Interactive go over by swapping the shader and setting the keywords (q9 §3.2). The Extras are only read.</summary>
    internal sealed partial class FilamentedShaders : UnityFamily
    {
        public const string Metallic = "metallic", Roughness = "roughness", Specular = "specular", Cloth = "cloth";
        public const string Selector = "selector", Template = "template", DetailsTemplate = "detailstemplate", RefractionTemplate = "refraction", VertexColorTemplate = "vertexcolor",
            TextureBlending = "blending", TriplanarTemplate = "triplanar", PixelArt = "pixelart", Rotate = "rotate", Fractal = "fractal", Canvas = "canvas";
        const string Extras = "Silent/Filamented Extras/";
        const PipelineMask B = PipelineMask.BuiltIn;

        public override string Id => "filamented";
        public override string DisplayName => "Filamented";
        public override int Order => 6;

        static VariantInfo V(string id, string name, string guid, string shader, string compat = null, bool main = false) => new VariantInfo
        {
            id = id, displayName = name, shaderGuid = guid, shaderName = shader, pipelines = B, compatKey = compat, isMain = main, canWrite = name != null
        };

        // The keys of the main three are Standard's: model.md §2.8.
        static readonly VariantInfo[] s_variants =
        {
            V(Metallic, "Filamented", "9829e18681954944a8b25de9b080a0b6", "Silent/Filamented", "standard.metallic", true),
            V(Roughness, "Roughness Setup", "075dbc3edcecd8747919086245d79325", "Silent/Filamented (Roughness setup)", "standard.roughness"),
            V(Specular, "Specular Setup", "d1e71c1f97670b843a43924d87ceb04b", "Silent/Filamented (Specular setup)", "standard.specular"),
            V(Cloth, "Cloth Setup", "deca4036fd687004ca874acb20f3fd5f", "Silent/Filamented (Cloth setup)", "filamented.cloth"),
            V(Selector, null, "5835b3b76534b964c8b4b6f41edd479f", Extras + "Filamented Selector"),
            V(Template, null, "88e4dbdb6ade3b14da90a528eaec41f5", Extras + "Filamented Template"),
            V(DetailsTemplate, null, "fdde3e81293f3dd4f9d7c390d4b95a5a", Extras + "Filamented Details Template"),
            V(RefractionTemplate, null, "15d843c037dba3d44b1241383a0caf43", Extras + "Filamented Refraction"),
            V(VertexColorTemplate, null, "9d2eaba013d66c24a9b2e5e3bc2cb259", "Silent/Filamented Template (Vertex Color)"),
            V(TextureBlending, null, "bba5baa3e3ab1e1408b673307df0108e", Extras + "Texture Blending Filamented"),
            V(TriplanarTemplate, null, "044744ced35f660428c5b5f0477a6e1d", Extras + "Simple Triplanar Filamented"),
            V(PixelArt, null, "2dfcee83c1697d34db26ab4c73ff85d1", Extras + "Pixel Art Filamented"),
            V(Rotate, null, "bb6f3dbf7de087b41886f3805bfaf97b", Extras + "Simple Rotate Filamented"),
            V(Fractal, null, "9dabe5d8b925aff4a8ce5e93b20bd940", Extras + "Filamented Fractal Sampling"),
            V(Canvas, null, "a1fe9ddc772e6c846835192876484746", Extras + "Painting Canvas")
        };

        static readonly string[] s_marks = { "_ExposureOcclusion" };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => s_marks;

        /// <summary>Other shaders built on Filamented are only read.</summary>
        public override VariantInfo Recognize(string shader, Func<string, string> mark) => mark("_ExposureOcclusion") != null ? new VariantInfo { pipelines = B, canWrite = false } : null;

        /// <summary>Metallic and Roughness setup both have [Gamma] on it.</summary>
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_Metallic" ? ShaderPropertyFlags.Gamma : ShaderPropertyFlags.None;

        internal static bool IsMain(string variant) => variant == Metallic || variant == Roughness || variant == Specular || variant == Cloth;

        // ── What it can write ──

        static readonly F[] s_bakes = { F.BaseAdjust, F.AlphaMask, F.Layers, F.LayerBlend, F.LayerDecal, F.PbrReflectance, F.EmissionMask, F.EmissionOwnUv };
        static readonly F[] s_exact =
        {
            F.MainUvTiling, F.TexOwnTiling, F.TexUvSet, F.SurfaceCutout, F.SurfaceTransparent, F.SurfacePremultipliedTexture, F.SurfaceCull, F.SurfaceQueue, F.BaseMap, F.BaseColor, F.NormalMap, F.NormalSecond, F.DetailAlbedo,
            F.Occlusion, F.PbrSmoothness, F.PbrFadeSplit, F.LightingLambert, F.Emission, F.VrcFallback
        };
        static readonly TargetCaps s_caps = Can(1, s_exact.Concat(new[] { F.PbrMetallic, F.PbrSpecularWorkflow }).ToArray(), new[] { F.Height, F.PbrHighlight, F.PbrEnvironment, F.BlinnPhong }, s_bakes);
        static readonly TargetCaps s_clothCaps = Can(1, s_exact.Concat(new[] { F.PbrSheen }).ToArray(), new[] { F.Height, F.PbrHighlight, F.PbrEnvironment }, s_bakes);

        public override TargetCaps Caps(string variant) => !IsMain(variant ?? Metallic) ? new TargetCaps() : variant == Cloth ? s_clothCaps : s_caps;

        // ── Choosing the shader ──

        /// <summary>A shader that was chosen stays the one chosen. Otherwise the one Standard's shader goes over to as it is, then cloth for a sheen, then the workflow of the source.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var chosen = options.variant != null ? Variant(options.variant) : null;
            if (chosen != null && chosen.canWrite && IsMain(chosen.id)) variant = chosen.id;
            else
            {
                string key = model.native?.compatKey;
                var same = key == null ? null : s_variants.FirstOrDefault(v => v.canWrite && v.compatKey == key);
                variant = same?.id ?? (model.pbr?.sheen != null ? Cloth : UnityWriter.NeedsSpecular(model) ? Specular : Metallic);
            }
            return Variant(variant).Load();
        }

        // ── The fast path ──

        /// <summary>Standard's three keep every value; only Filamented's own keywords are set, as its inspector would. The blending stays as it was drawn.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            // Standard's Transparent multiplies the color by alpha, Filamented's takes it multiplied: through the model, which bakes it.
            if (native.keywords.Contains("_ALPHAPREMULTIPLY_ON") && !IsOwn(native)) return false;
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            int queue = native.renderQueue;
            int menu = target.GetInt("_Mode", 0);
            bool a2m = target.GetInt("_AlphaToMaskMode", 0) != 0, zWrite = target.GetFloat("_ZWrite", 1f) >= 0.5f;
            // The inspector sets these two from the menu when it is first opened.
            if (a2m != (menu == 1)) result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = "inspectorResets", property = "_AlphaToMaskMode" });
            if (zWrite != (menu < 2)) result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = "inspectorResets", property = "_ZWrite" });
            result.finish = t =>
            {
                SetKeywords(t, variant, null, null);
                if (queue >= 0) t.SetQueue(queue);
            };
            return true;
        }

        /// <summary>Saved by one of Filamented's shaders, not by Standard's.</summary>
        internal static bool IsOwn(NativeBag native) => native.props.Any(p => p.name == "_ExposureOcclusion");

        // ── Keywords (q9 §3.5; the inspector's class is internal) ──

        /// <param name="menu">0–3 as _Mode; null = the blending keywords stay as they are.</param>
        /// <param name="emission">null = _EMISSION stays as it is.</param>
        internal static void SetKeywords(IMaterialAccess t, string variant, int? menu, bool? emission)
        {
            if (menu is int m)
            {
                t.SetKeyword("_ALPHATEST_ON", m == 1);
                t.SetKeyword("_ALPHABLEND_ON", m == 2);
                t.SetKeyword("_ALPHAPREMULTIPLY_ON", m == 3);
            }
            if (emission is bool on) t.SetKeyword("_EMISSION", on);
            t.SetKeyword("_NORMALMAP", HasTexture(t, "_BumpMap") || HasTexture(t, "_DetailNormalMap"));
            if (variant == Metallic || variant == Roughness) t.SetKeyword("_METALLICGLOSSMAP", HasTexture(t, "_MetallicGlossMap"));
            if (variant != Metallic) t.SetKeyword("_SPECGLOSSMAP", HasTexture(t, "_SpecGlossMap"));
            t.SetKeyword("_PARALLAXMAP", HasTexture(t, "_ParallaxMap"));
            t.SetKeyword("_DETAIL_MULX2", HasTexture(t, "_DetailAlbedoMap") || HasTexture(t, "_DetailNormalMap"));
            if (t.Has("_SmoothnessTextureChannel")) t.SetKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", t.GetFloat("_SmoothnessTextureChannel", 0f) == 1f);
            t.SetKeyword("_SPECULARHIGHLIGHTS_OFF", t.GetFloat("_SpecularHighlights", 1f) == 0f);
            t.SetKeyword("_GLOSSYREFLECTIONS_OFF", t.GetFloat("_GlossyReflections", 1f) == 0f);
            t.SetKeyword("_LIGHTMAPSPECULAR", t.GetFloat("_LightmapSpecular", 1f) == 1f);
            t.SetKeyword("_NORMALMAP_SHADOW", t.GetFloat("_NormalMapShadows", 0f) == 1f);
            int bakery = t.GetInt("_Bakery", 0);
            t.SetKeyword("_BAKERY_SH", bakery == 1);
            t.SetKeyword("_BAKERY_RNM", bakery == 2);
            t.SetKeyword("_BAKERY_MONOSH", bakery == 3);
            t.SetKeyword("_BAKERY_VERTEXLM", t.GetFloat("_BakeryVertexLM", 0f) != 0f);
            t.SetKeyword("_VRCLV", t.GetInt("_VRCLV", 0) != 0);
            // Without the package the shader does not compile with it: its inspector switches it off then.
            t.SetKeyword("_LTCGI", t.GetInt("_LTCGI", 0) != 0 && HasLtcgi);
        }

        /// <summary>The file Filamented includes for _LTCGI.</summary>
        internal static bool HasLtcgi => !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID("Packages/at.pimaker.ltcgi/Shaders/LTCGI.cginc", AssetPathToGUIDOptions.OnlyExistingAssets));

        // ── Writing ──

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) =>
            new Writer(model, target, IsMain(variant) ? variant : Metallic, options, result).Write();

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => DarkEmission(dark, target, "_MainTex", false);
    }

    /// <summary>Filamented's own settings, which no other family has. They are only written again when the target is Filamented too; until then their notes stand in the model.</summary>
    internal sealed class FilamentedOwn
    {
        public readonly List<NativeProp> props = new List<NativeProp>();
        public readonly List<FeatureNote> notes = new List<FeatureNote>();
    }
}
