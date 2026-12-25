using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class FilamentedShaders
    {
        static readonly string[] s_own =
        {
            "_ExposureOcclusion", "_LightmapSpecular", "_LightmapSpecularMaxSmoothness", "_NormalMapShadows", "_BumpShadowHeightScale", "_BumpShadowHardness",
            "_specularAntiAliasingVariance", "_specularAntiAliasingThreshold", "_Bakery", "_BakeryVertexLM", "_RNM0", "_RNM1", "_RNM2", "_VRCLVSurfaceBias"
        };

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            string variant = Variant(detected.variant) is VariantInfo v && !v.isUnknown ? v.id : Guess(source);
            if (IsMain(variant)) ReadMain(source, variant, result);
            else ReadExtra(source, variant, result);
            Shared(new UnityReader(source, result));
        }

        /// <summary>A shader that is in no table, by the properties it has.</summary>
        static string Guess(IMaterialAccess s) =>
            s.Has("_MOESMap") || !s.Has("_MetallicGlossMap") && !s.Has("_SpecGlossMap") ? Template
            : s.Has("_ShaderType_Cloth") ? Cloth
            : s.Has("_MetallicGlossMap") && s.Has("_SpecGlossMap") && !s.Has("_GlossMapScale") ? Roughness
            : s.Has("_SpecGlossMap") && !s.Has("_Metallic") ? Specular : Metallic;

        // ── The main four ──

        /// <summary>Standard's reader does what they share; here only what Filamented has on top.</summary>
        static void ReadMain(IMaterialAccess s, string variant, ReadResult result)
        {
            string standard = variant == Metallic ? "metallic" : variant == Roughness ? "autodesk" : "specular";
            new UnityStandard().Read(s, new DetectResult { variant = standard }, result);
            var r = new UnityReader(s, result); var m = result.model;

            // Unlike Standard's, Filamented's Transparent does not multiply the color by alpha: what it draws is a premultiplied texture.
            if (m.surface.mode == SurfaceMode.Transparent && m.surface.srcColor == BlendMode.One && s.Keyword("_ALPHAPREMULTIPLY_ON"))
            {
                m.surface.mode = SurfaceMode.PremultipliedTexture;
                foreach (var e in result.report.Where(e => e.field == F.SurfaceTransparent && e.member == nameof(SurfaceBlock.mode))) e.field = F.SurfacePremultipliedTexture;
            }
            Cull(r);
            Blending.Coverage(m.surface, s, "_AlphaToMaskMode");
            if (m.surface.alphaToMask) r.Note(F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask), "_AlphaToMaskMode");
            // Traced in steps into the surface: the top is where it stays.
            if (m.height != null) { m.height.center = 1f; m.height.steepParallax = true; }
            if (variant == Roughness) r.ExpectKeyword("_SPECGLOSSMAP", m.pbr.smoothness.tex != null, "_SpecGlossMap");
            // Specular anti-aliasing is always on.
            m.pbr.specularAA = true;
            r.Note(F.PbrHighlight, nameof(PbrBlock.specularAA), "_specularAntiAliasingVariance");
            if (variant == Cloth) ReadCloth(r, result);
        }

        /// <summary>Only a double-sided surface turns the normal round on its back faces.</summary>
        static void Cull(UnityReader r)
        {
            var surface = r.model.surface;
            surface.cull = (CullMode)r.source.GetInt("_CullMode", (int)CullMode.Back);
            surface.flipBackNormal = surface.cull != CullMode.Front;
            if (surface.cull != CullMode.Back) r.Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_CullMode");
        }

        /// <summary>The specular color is the sheen here, multiplied by the RGB of its texture; there is no metal.</summary>
        static void ReadCloth(UnityReader r, ReadResult result)
        {
            var s = r.source; var pbr = r.model.pbr;
            foreach (var e in result.report.Where(e => e.field == F.PbrSpecularWorkflow)) { e.field = F.PbrSheen; e.member = nameof(PbrBlock.sheen); }
            pbr.sheen = s.GetColor("_SpecColor", ColorValue.Gray(Mathf.GammaToLinearSpace(0.2f)), out _);
            r.Note(F.PbrSheen, nameof(PbrBlock.sheen), "_SpecColor");
            if (pbr.specularMap != null) r.model.extra.unsupported.Add(new FeatureNote { id = "sheenMap", property = "_SpecGlossMap" });
            pbr.workflow = PbrWorkflow.Metallic; pbr.metallic = ScalarInput.Const(0f); pbr.specularMap = null; pbr.specular = ColorValue.Gray(0.04f);
        }

        // ── Light, and settings only Filamented has ──

        static void Shared(UnityReader r)
        {
            var s = r.source; var m = r.model;
            m.extra.lightVolumes = s.Keyword("_VRCLV");
            if (m.extra.lightVolumes == true) r.Note(F.None, nameof(ExtraBlock.lightVolumes), "_VRCLV");
            m.extra.ltcgi = s.Keyword("_LTCGI");
            if (m.extra.ltcgi == true) r.Note(F.None, nameof(ExtraBlock.ltcgi), "_LTCGI");

            var own = new FilamentedOwn();
            if (m.native != null) own.props.AddRange(m.native.props.Where(p => s_own.Contains(p.name)));
            void Note(string id, params string[] names)
            {
                string changed = names.FirstOrDefault(n => s.Has(n) && !s.IsDefault(n));
                if (changed == null) return;
                var note = new FeatureNote { id = id, property = changed };
                m.extra.unsupported.Add(note); own.notes.Add(note);
            }
            Note("lightmapSettings", "_LightmapSpecular", "_LightmapSpecularMaxSmoothness", "_ExposureOcclusion");
            Note("normalMapShadows", "_NormalMapShadows");
            Note("bakery", "_Bakery", "_BakeryVertexLM");
            if (m.native != null && m.native.familyData == null) m.native.familyData = own;
        }

        // ── The Extras ──

        /// <summary>Main texture, normal and the MOES texture (metal R, occlusion G, emission B, smoothness A); what each one has on top is noted.</summary>
        static void ReadExtra(IMaterialAccess s, string variant, ReadResult result)
        {
            var r = new UnityReader(s, result); var m = result.model;
            void Unsupported(string id, string property) => m.extra.unsupported.Add(new FeatureNote { id = id, property = property });

            if (variant == TextureBlending)
            {
                // The first layer stands for the four.
                r.Base("_MainTexA", "_ColorA");
                Unsupported("splatMap", "_MainTex");
                if (s.Keyword("_STOCHASTIC")) Unsupported("stochastic", "_UseStochastic");
                if (s.Keyword("_TRIPLANAR")) Unsupported("triplanar", "_UseTriplanar");
            }
            else r.Base("_MainTex", s.Has("_Color") ? "_Color" : null);
            ExtraMode(r);
            Cull(r);

            if (variant == TextureBlending)
            {
                var bumps = r.Map("_BumpMapA", TexRole.Normal, F.NormalMap, nameof(NormalLayer.map));
                if (bumps != null) r.Normals().first = new NormalLayer { map = bumps, scale = r.Number("_BumpScaleA", 1f, F.NormalMap, nameof(NormalLayer.scale)) };
            }
            else if (s.Has("_BumpMap")) r.NormalMap();
            if (s.Has("_MOESMap")) Moes(r);
            else m.pbr = new PbrBlock { smoothness = ScalarInput.Const(0f), metallic = ScalarInput.Const(0f) };
            m.pbr.highlight = s.Keyword("_SPECULARHIGHLIGHTS_OFF") ? 0f : 1f;
            m.pbr.environment = s.Keyword("_GLOSSYREFLECTIONS_OFF") ? 0f : 1f;
            if (s.Has("_MainTexDetail")) ExtraDetail(r);
            if (s.Has("_EmissionMap"))
            {
                bool adds = s.Keyword("_ADD_EMISSION"), lights = adds && s.GetFloat("_EmissionMapPower", 1f) > 0f;
                // Without a texture there is nothing to it, on or off.
                if (!lights) r.Dark(adds ? (bool?)null : true, "_EmissionMap", Glow);
                else if (s.GetTexture("_EmissionMap", TexRole.Color, UvBase.Main, false) != null) Glow();

                void Glow()
                {
                    var map = s.GetTexture("_EmissionMap", TexRole.Color, UvBase.Main, false);
                    int i = m.emissions.Count;
                    r.Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap", i);
                    r.Note(F.Emission, nameof(EmissionBlock.strength), "_EmissionMapPower", i);
                    m.emissions.Add(new EmissionBlock { color = lights || map?.texture != null ? ColorValue.White : ColorValue.Black, map = map, strength = Mathf.Max(0f, s.GetFloat("_EmissionMapPower", 1f)), gi = s.GlobalIllumination });
                }
            }
            if (s.Has("_EmissionFluro") && s.GetFloat("_EmissionFluro", 0f) > 0f) Unsupported("emissionEdgeFade", "_EmissionFluro");
            if (s.Keyword("_SHADING_CLOTH")) Unsupported("clothShading", "_Shading");

            switch (variant)
            {
                case VertexColorTemplate:
                    m.baseColor.vertexColor = r.Number("_VertexColourScale", 1f, F.BaseVertexColor, nameof(BaseBlock.vertexColor));
                    break;
                case RefractionTemplate:
                    m.refraction = new RefractionBlock { ior = r.Number("_IOR", 1.5f, F.Refraction, nameof(RefractionBlock.ior)) };
                    r.Note(F.Refraction, nameof(RefractionBlock.strength), "_Transmission", code: "refractionClose");
                    break;
                case TriplanarTemplate: Unsupported("triplanar", null); break;
                case PixelArt:
                    if (s.Keyword("_ANIMATED")) Unsupported("flipbook", "_Animated");
                    if (s.GetFloat("_QuakeWater", 0f) != 0f) Unsupported("distortion", "_QuakeWater");
                    break;
                case Rotate:
                    if (s.GetFloat("_RotateSpeed", 0f) != 0f) Unsupported("vertexMotion", "_RotateSpeed");
                    break;
                case Fractal: Unsupported("fractalSampling", null); break;
                case Canvas: Unsupported("canvasPattern", null); break;
            }
        }

        /// <summary>What is drawn counts. The Extras' menu puts Fade and Transparent the other way round from Standard, and the templates without one only clip, at the threshold of an undeclared _Cutoff, which is 0.</summary>
        static void ExtraMode(UnityReader r)
        {
            var s = r.source; var surface = r.model.surface;
            bool clips = s.Keyword("_ALPHATEST_ON"), fade = s.Keyword("_ALPHABLEND_ON"), premultiply = s.Keyword("_ALPHAPREMULTIPLY_ON");
            var src = (BlendMode)s.GetInt("_SrcBlend", 1); var dst = (BlendMode)s.GetInt("_DstBlend", 0);
            bool solid = !fade && !premultiply && (src == BlendMode.One || src == BlendMode.SrcAlpha) && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha);
            // Only Fade multiplies the color by alpha; Transparent draws a premultiplied texture.
            var mode = solid ? clips ? SurfaceMode.Cutout : SurfaceMode.Opaque : ModeOf(src, dst, clips, fade);
            ReadBlend(surface, mode, src, dst, src, dst);
            Blending.Mark(surface, fade || premultiply);
            surface.zWrite = s.GetFloat("_ZWrite", 1f) >= 0.5f;
            surface.castShadow = s.PassEnabled("ShadowCaster");
            Blending.Coverage(surface, s, "_AtoCmode");
            if (surface.alphaToMask) r.Note(F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask), "_AtoCmode");
            if (clips) { if (s.Has("_Cutoff")) r.Cutoff(); else surface.cutoff = 0f; }
            if (mode != SurfaceMode.Opaque) r.Note(mode == SurfaceMode.Cutout ? F.SurfaceCutout : mode == SurfaceMode.PremultipliedTexture ? F.SurfacePremultipliedTexture : F.SurfaceTransparent, nameof(SurfaceBlock.mode), s.Has("_Mode") ? "_Mode" : "_AtoCmode");
            r.Queue(QueueOffset(s, mode));
        }

        /// <summary>Without a texture the white default is read, so each channel counts as 1.</summary>
        static void Moes(UnityReader r)
        {
            var s = r.source; var m = r.model;
            var moes = r.Map("_MOESMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic));
            if (moes != null && moes.IsMissing) moes = null;
            int Channel(string property, int fallback) => s.Has(property) ? Mathf.Clamp(s.GetInt(property, fallback), 0, 3) : fallback;
            int metal = Channel("_MetallicSelect", 0), occlusion = Channel("_OcclusionSelect", 1), glow = Channel("_EmissionSelect", 2), smooth = Channel("_SmoothnessSelect", 3);
            ScalarInput Of(int channel, float scale, float offset = 0f) => moes != null ? ScalarInput.From(moes, channel, scale, offset) : ScalarInput.Const(scale + offset);

            float metalScale = r.Number("_MetallicScale", 0f, F.PbrMetallic, nameof(PbrBlock.metallic));
            float smoothScale = r.Number("_SmoothnessScale", 0f, F.PbrSmoothness, nameof(PbrBlock.smoothness));
            // Roughness mode: the channel times the scale is the roughness itself.
            bool rough = s.GetFloat("_SmoothnessMode", 0f) == 1f;
            m.pbr = new PbrBlock
            {
                metallic = s.Keyword("_SHADING_CLOTH") ? ScalarInput.Const(0f) : Of(metal, metalScale),
                smoothness = rough ? Of(smooth, -smoothScale, 1f) : Of(smooth, smoothScale)
            };
            if (rough) r.Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_SmoothnessMode");

            float occlusionScale = r.Number("_OcclusionScale", 0f, F.Occlusion, nameof(ScalarInput.scale));
            if (moes != null && occlusionScale > 0f) { m.occlusion = ScalarInput.From(moes, occlusion, occlusionScale, 1f - occlusionScale); r.Note(F.Occlusion, null, "_MOESMap"); }

            // The base color × the mask channel × _Emission × _EmissionColor.
            float power = s.GetFloat("_Emission", 0f);
            var color = s.GetColor("_EmissionColor", ColorValue.White, out _);
            if (power > 0f && !color.IsBlack)
            {
                int i = m.emissions.Count;
                r.Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", i);
                r.Note(F.Emission, nameof(EmissionBlock.strength), "_Emission", i);
                if (moes != null) r.Note(F.EmissionMask, nameof(EmissionBlock.mask), "_MOESMap", i);
                m.emissions.Add(new EmissionBlock { color = color, strength = power, albedoTint = 1f, mask = moes != null ? ScalarInput.From(moes, glow) : null, gi = s.GlobalIllumination });
            }
        }

        /// <summary>The detail texture is laid over the main UV with its own ST; its normal is blended by RNM; both by the weight.</summary>
        static void ExtraDetail(UnityReader r)
        {
            var s = r.source; var m = r.model;
            void Unsupported(string id, string property) => m.extra.unsupported.Add(new FeatureNote { id = id, property = property });
            if (s.Keyword("_DTRIPLANAR")) { Unsupported("triplanar", "_UseDTriplanar"); return; }
            float weight = Mathf.Clamp01(s.GetFloat("_DetailBlendWeight", 1f));
            if (weight <= 0f) return;
            r.St("_MainTexDetail", out var tiling, out var offset);
            void Place(TexInput t) { t.uvBase = UvBase.Main; t.transform.tiling = tiling; t.transform.offset = offset; }

            var color = s.GetTexture("_MainTexDetail", TexRole.Color, UvBase.Main, false);
            if (color != null && !color.IsMissing)
            {
                Place(color);
                int blend = s.GetInt("_DetailBlendMode", 0);
                m.detail = new DetailBlock { albedo = color, mode = blend == 1 ? DetailMode.Multiply : blend == 2 ? DetailMode.Add : blend == 3 ? DetailMode.AlphaBlend : DetailMode.X2Srgb, strength = weight };
                r.Note(F.DetailAlbedo, nameof(DetailBlock.albedo), "_MainTexDetail");
                r.Note(F.DetailAlbedo, nameof(DetailBlock.strength), "_DetailBlendWeight");
                if (tiling != Vector2.one || offset != Vector2.zero) r.Note(F.TexOwnTiling, null, "_MainTexDetail_ST");
            }
            var bumps = s.GetTexture("_BumpMapDetail", TexRole.Normal, UvBase.Main, false);
            if (bumps != null && !bumps.IsMissing)
            {
                Place(bumps);
                var block = r.Normals();
                block.second = new NormalLayer { map = bumps, scale = r.Number("_BumpScaleDetail", 1f, F.NormalSecond, nameof(NormalLayer.scale)), mask = weight < 1f ? ScalarInput.Const(weight) : null };
                block.secondBlend = NormalBlend.Rnm;
                block.secondMaskLerp = true;
                r.Note(F.NormalSecond, nameof(NormalLayer.map), "_BumpMapDetail");
            }
            if (s.GetTexture("_MOESMapDetail", TexRole.Data, UvBase.Main, false) != null) Unsupported("detailMoes", "_MOESMapDetail");
        }
    }
}
