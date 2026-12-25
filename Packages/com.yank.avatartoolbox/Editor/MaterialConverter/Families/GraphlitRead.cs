using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Graphlit → model (q9 §2.4–§2.7). Render state as it is drawn; textures as the inspector's next edit would switch their keywords.
    /// Not in the model: Lit's edge tint of metals (_SpecularColor), thin film, coat color and IOR, the number of parallax steps, _EmissionGIMultiplier, the lightmap options, wind, pixel UV, AudioLink;
    /// Toon's _DiscardShadowAlpha. Graphs of their own are read through their wiring (GraphWiring); what it can't follow is looked up by name and marked as guessed.</summary>
    internal sealed class GraphlitReader
    {
        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly ReadResult _result;
        readonly UnityReader _unity;
        bool _premultiplies;                                       // Alpha with Preserve Specular: the shader multiplies the lit color by alpha, highlights and emission do not fade
        string _mainSt;                                            // the texture whose ST is the main UV of a graph of its own

        public GraphlitReader(IMaterialAccess source, ReadResult result) { s = source; _result = result; m = result.model; _unity = new UnityReader(source, result); }

        // ── Report ──

        void Note(F field, string member, string property, int index = -1, string code = null) => _result.report.Add(new ReportEntry
        {
            field = field, index = index, member = member, property = property, isDefault = property != null && s.IsDefault(property), grade = code == null ? Grade.Exact : Grade.Approx, code = code
        });

        void Warn(string code, string property, params string[] args) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, property = property, code = code, args = args });

        /// <summary>A graph of its own may not have it: then the fallback, and no note.</summary>
        float Number(string property, float fallback, F field, string member, int index = -1) { if (s.Has(property)) Note(field, member, property, index); return s.GetFloat(property, fallback); }
        bool On(string property) => s.Has(property) && s.GetFloat(property, 0f) != 0f;
        void Feature(string id, string property) => m.extra.unsupported.Add(new FeatureNote { id = id, property = property });
        TexInput Main(string property, TexRole role) => s.GetTexture(property, role, UvBase.Main, false);
        static bool Live(TexInput t) => t != null && !t.IsMissing;
        static ColorValue Srgb(float r, float g, float b) => new ColorValue(Mathf.GammaToLinearSpace(r), Mathf.GammaToLinearSpace(g), Mathf.GammaToLinearSpace(b));

        /// <summary>The inspector switches the keyword of a texture by whether it has one.</summary>
        void Expect(string keyword, TexInput texture, string property)
        {
            var shader = s.Material != null ? s.Material.shader : null;
            if (s.Has(property) && shader != null && shader.keywordSpace.FindKeyword(keyword).isValid) _unity.ExpectKeyword(keyword, texture?.texture != null, property);
        }

        // ── Surface (q9 §2.4) ──

        /// <param name="lit">The graph is lit by Graphlit (PBR or Blend Final Color): only then does the shader itself multiply by alpha (Preserve Specular, Multiply). An unlit graph leaves its color as it is.</param>
        void Surface(bool lit = true)
        {
            var sf = m.surface;
            bool transparent = s.Keyword("_SURFACE_TYPE_TRANSPARENT"), clips = s.Keyword("_ALPHATEST_ON"), trans = On("_TransClipping");
            int blend = s.GetInt("_Blend", 0);
            _premultiplies = lit && transparent && blend == 0 && s.GetFloat("_BlendModePreserveSpecular", 1f) != 0f;
            sf.srcColor = sf.srcAlpha = (BlendMode)s.GetInt("_SrcBlend", 1);
            sf.dstColor = sf.dstAlpha = (BlendMode)s.GetInt("_DstBlend", 0);
            // Without the keyword the shader gives out alpha 1.
            sf.mode = !transparent ? clips ? SurfaceMode.Cutout : SurfaceMode.Opaque : Mode(sf.srcColor, sf.dstColor, clips, _premultiplies);
            Blending.Mark(sf, lit && transparent && blend == 3);
            if (clips) sf.cutoff = Mathf.Clamp01(Number("_Cutoff", 0.5f, F.SurfaceCutout, nameof(SurfaceBlock.cutoff)));
            if (sf.mode != SurfaceMode.Opaque) Note(sf.mode == SurfaceMode.Cutout ? F.SurfaceCutout : F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Surface");
            Blending.Coverage(sf, s);
            sf.zWrite = s.GetFloat("_ZWrite", 1f) != 0f;
            sf.zTest = (CompareFunction)s.GetInt("_ZTest", (int)CompareFunction.LessEqual);
            sf.cull = (CullMode)s.GetInt("_Cull", (int)CullMode.Back);
            if (sf.cull != CullMode.Back) Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            sf.castShadow = s.PassEnabled("ShadowCaster");

            int said = On("_Surface") ? 2 : On("_AlphaClip") ? 1 : 0, drawn = transparent ? 2 : clips ? 1 : 0;
            if (s.Has("_Surface") && said != drawn) Warn("modeMismatch", "_Surface");
            int queue = s.RenderQueue;
            sf.queueOffset = queue < 0 ? 0 : queue - Graphlit.Queue(transparent, clips, trans);
            if (sf.queueOffset != 0) Note(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
            string fallback = s.GetTag("VRCFallback");
            m.extra.vrcFallback = string.IsNullOrEmpty(fallback) ? null : fallback;
            if (s.Has("_LTCGI")) m.extra.ltcgi = On("_LTCGI");
            if (s.Has("_VRC_LightVolumes")) m.extra.lightVolumes = On("_VRC_LightVolumes");
        }

        /// <param name="multiplied">The shader itself multiplies the color by alpha.</param>
        static SurfaceMode Mode(BlendMode src, BlendMode dst, bool clips, bool multiplied)
        {
            if (src == BlendMode.One && dst == BlendMode.Zero) return clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
            if (src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Transparent;
            if (src == BlendMode.One && dst == BlendMode.OneMinusSrcAlpha) return multiplied ? SurfaceMode.Transparent : SurfaceMode.PremultipliedTexture;
            if ((src == BlendMode.SrcAlpha || src == BlendMode.One) && dst == BlendMode.One) return SurfaceMode.Additive;
            if (src == BlendMode.OneMinusDstColor && dst == BlendMode.One || src == BlendMode.One && dst == BlendMode.OneMinusSrcColor) return SurfaceMode.SoftAdditive;
            if (src == BlendMode.DstColor && dst == BlendMode.SrcColor) return SurfaceMode.Multiply2x;
            if (src == BlendMode.DstColor && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha) || src == BlendMode.Zero && dst == BlendMode.SrcColor) return SurfaceMode.Multiply;
            return SurfaceMode.Custom;
        }

        // ── Lit (q9 §2.5) ──

        public void Lit()
        {
            Surface();
            _unity.Base("_MainTex", "_Color");
            Scroll(s.GetVector("_MainUVScoll", Vector4.zero), m.mainUv, "_MainUVScoll");
            float saturation = s.GetFloat("_AlbedoSaturation", 1f);
            if (saturation != 1f)
            {
                m.baseColor.adjust = new AdjustBlock { ops = { new ColorOp { kind = ColorOpKind.SaturationLuma, amount = saturation } } };
                Note(F.BaseAdjust, nameof(BaseBlock.adjust), "_AlbedoSaturation");
            }
            m.lighting.model = LightingModel.Lambert;

            var pbr = m.pbr = new PbrBlock { workflow = PbrWorkflow.Metallic, fadeWithAlpha = !_premultiplies };
            var mask = Main("_MaskMap", TexRole.Data);
            Expect("_MASKMAP", mask, "_MaskMap");
            if (Live(mask))
            {
                // ARM: R occlusion, G roughness, B metallic, A detail mask.
                float ao = Number("_OcclusionStrength", 1f, F.Occlusion, nameof(ScalarInput.scale)), rough = Number("_RoughnessScale", 1f, F.PbrSmoothness, nameof(PbrBlock.smoothness)), metal = Number("_MetallicScale", 1f, F.PbrMetallic, nameof(PbrBlock.metallic));
                m.occlusion = ScalarInput.From(mask, 0, ao, 1f - ao); m.occlusion.sourceProperty = "_OcclusionStrength";
                pbr.smoothness = ScalarInput.From(mask, 1, -rough, 1f); pbr.smoothness.sourceProperty = "_RoughnessScale";
                pbr.metallic = ScalarInput.From(mask, 2, metal); pbr.metallic.sourceProperty = "_MetallicScale";
                Note(F.Occlusion, null, "_MaskMap");
            }
            else
            {
                pbr.metallic = ScalarInput.Const(Number("_Metallic", 0f, F.PbrMetallic, nameof(PbrBlock.metallic))); pbr.metallic.sourceProperty = "_Metallic";
                pbr.smoothness = ScalarInput.Const(1f - Number("_Roughness", 0.5f, F.PbrSmoothness, nameof(PbrBlock.smoothness))); pbr.smoothness.sourceProperty = "_Roughness";
            }
            // F0 = .16 · reflectance² (q9 §2.5).
            float r = Mathf.Clamp01(Number("_Reflectance", 0.5f, F.PbrReflectance, nameof(PbrBlock.reflectance)));
            pbr.reflectance = 0.16f * r * r;
            Switches(pbr);
            pbr.specularAA = On("_Toggle_GSAA");
            if (pbr.specularAA) Note(F.PbrHighlight, nameof(PbrBlock.specularAA), "_Toggle_GSAA");
            if (On("_Toggle_ANISOTROPY"))
            {
                pbr.anisotropy = Mathf.Clamp(Number("_Anisotropy", 0f, F.PbrAnisotropy, nameof(PbrBlock.anisotropy)), -1f, 1f);
                if (Live(Main("_TangentMap", TexRole.Data))) Feature("anisotropyMap", "_TangentMap");
            }
            Coat(pbr);
            if (On("_Toggle_THINFILM")) Feature("thinFilm", "_Toggle_THINFILM");
            if (s.Has("_SpecularColor") && !s.IsDefault("_SpecularColor")) Feature("edgeTint", "_SpecularColor");

            _unity.NormalMap();
            Expect("_NORMALMAP", Main("_BumpMap", TexRole.Normal), "_BumpMap");
            LitDetail(Live(mask) ? mask : null);
            Parallax();
            Emission(true, "_EmissionMultiplyBase");
            if (s.Has("_EmissionGIMultiplier") && !s.IsDefault("_EmissionGIMultiplier") && m.emissions.Count > 0) Feature("emissionGi", "_EmissionGIMultiplier");
            Extras();
        }

        void Switches(PbrBlock pbr)
        {
            pbr.highlight = Number("_SpecularHighlights", 1f, F.PbrHighlight, nameof(PbrBlock.highlight)) != 0f ? 1f : 0f;
            pbr.environment = Number("_GlossyReflections", 1f, F.PbrEnvironment, nameof(PbrBlock.environment)) != 0f ? 1f : 0f;
        }

        /// <summary>Coat weight × R of its mask, roughness as a number.</summary>
        void Coat(PbrBlock pbr)
        {
            if (!On("_Toggle_COAT")) return;
            float weight = Number("_CoatWeight", 1f, F.PbrClearCoat, nameof(ClearCoatBlock.strength));
            var map = Main("_CoatMaskMap", TexRole.Data);
            pbr.clearCoat = new ClearCoatBlock
            {
                strength = Live(map) ? ScalarInput.From(map, 0, weight) : ScalarInput.Const(weight),
                smoothness = ScalarInput.Const(1f - Mathf.Clamp01(Number("_CoatRoughness", 0f, F.PbrClearCoat, nameof(ClearCoatBlock.smoothness))))
            };
            pbr.clearCoat.strength.sourceProperty = "_CoatWeight";
            if (new[] { "_CoatColor", "_CoatIOR", "_CoatAnisotropy", "_CoatDarkening" }.Any(p => s.Has(p) && !s.IsDefault(p))) Feature("coatDetails", "_CoatColor");
        }

        /// <summary>The scroll comes before the ST, so in the model it is the scroll times the tiling.</summary>
        void Scroll(Vector4 speed, UvTransform uv, string property)
        {
            if (speed.x == 0f && speed.y == 0f) return;
            uv.scroll = new Vector2(speed.x * uv.tiling.x, speed.y * uv.tiling.y);
            Note(F.MainUvMotion, nameof(UvTransform.scroll), property);
        }

        /// <summary>Raw UV (UV0 or UV1), scroll, then its own ST. The strength is the detail texture's alpha times the mask's alpha.</summary>
        void LitDetail(TexInput mask)
        {
            var color = s.GetTexture("_DetailAlbedoMap", TexRole.Color, UvBase.Raw); var bumps = s.GetTexture("_DetailNormalMap", TexRole.Normal, UvBase.Raw, false);
            Expect("_DETAIL_ALBEDO", color, "_DetailAlbedoMap"); Expect("_DETAIL_NORMAL", bumps, "_DetailNormalMap");
            if (!Live(color)) color = null;
            if (!Live(bumps)) bumps = null;
            if (color == null && bumps == null) return;
            var uv = s.GetFloat("_UVSec", 0f) != 0f ? UvSource.Uv1 : UvSource.Uv0;
            _unity.St("_DetailAlbedoMap", out var tiling, out var offset);
            var speed = s.GetVector("_DetailUVScoll", Vector4.zero);
            foreach (var t in new[] { color, bumps })
                if (t != null) { t.uv = uv; t.transform.tiling = tiling; t.transform.offset = offset; t.transform.scroll = new Vector2(speed.x * tiling.x, speed.y * tiling.y); }
            if (tiling != Vector2.one || offset != Vector2.zero) Note(F.TexOwnTiling, null, "_DetailAlbedoMap_ST");
            if (uv != UvSource.Uv0) Note(F.TexUvSet, null, "_UVSec");
            if (speed.x != 0f || speed.y != 0f) Note(F.TexOwnTiling, nameof(UvTransform.scroll), "_DetailUVScoll");

            ScalarInput Strength()
            {
                var a = color == null ? null : ScalarInput.From(AsData(color), 3);
                var b = mask == null ? null : ScalarInput.From(mask, 3);
                if (a == null || b == null) return a ?? b;
                a.times = b;
                return a;
            }
            if (color != null)
            {
                int mode = s.GetInt("_DetailAlbedoBlendMode", 0);
                m.detail = new DetailBlock { albedo = color, mode = mode == 1 ? DetailMode.Overlay : mode == 3 ? DetailMode.Screen : DetailMode.X2Srgb, mask = Strength() };
                Note(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap");
                Note(F.DetailAlbedo, nameof(DetailBlock.mode), "_DetailAlbedoBlendMode");
            }
            if (bumps == null) return;
            var block = _unity.Normals();
            block.second = new NormalLayer { map = bumps, scale = Number("_DetailNormalMapScale", 1f, F.NormalSecond, nameof(NormalLayer.scale)), mask = Strength() };
            block.secondBlend = NormalBlend.Whiteout;
            Note(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
        }

        static TexInput AsData(TexInput t) { var c = t.Clone(); c.role = TexRole.Data; return c; }

        /// <summary>Traced in steps (POM) from height 1 down; R of the texture plus the offset, so the surface is where R = 1 − offset.</summary>
        void Parallax()
        {
            var map = Main("_ParallaxMap", TexRole.Data);
            Expect("_PARALLAXMAP", map, "_ParallaxMap");
            if (!Live(map)) return;
            float amplitude = Number("_Parallax", 0.02f, F.Height, nameof(HeightBlock.amplitude)), offset = Number("_ParallaxOffset", 0f, F.Height, nameof(HeightBlock.center));
            m.height = new HeightBlock { map = ScalarInput.From(map, 0), amplitude = amplitude, center = 1f - offset, steepParallax = true };
            Note(F.Height, nameof(HeightBlock.map), "_ParallaxMap");
        }

        /// <param name="mainUv">Sampled with the main UV; otherwise its own ST on the raw UV (Toon).</param>
        /// <param name="tint">The property of lerp(1, albedo, it); null = none.</param>
        void Emission(bool mainUv, string tint)
        {
            bool on = On("_Toggle_EMISSION");
            if (s.Has("_Toggle_EMISSION") && s.Has("_EmissionMap") && mainUv && s.Keyword("_EMISSION") != on) Warn("keywordMismatch", "_Toggle_EMISSION", "_EMISSION");
            var color = s.GetColor("_EmissionColor", ColorValue.White, out _);
            var map = mainUv ? Main("_EmissionMap", TexRole.Color) : s.GetTexture("_EmissionMap", TexRole.Color, UvBase.Raw);
            if (!on || color.IsBlack)
            {
                if (s.Has("_Toggle_EMISSION") && s.Has("_EmissionColor")) DarkEmission("_EmissionColor", color, map, !on, tint);
                return;
            }
            var e = new EmissionBlock { color = color, map = map, fadeWithAlpha = !_premultiplies, gi = s.GlobalIllumination };
            if (tint != null) e.albedoTint = Mathf.Clamp01(s.GetFloat(tint, 0f));
            int i = m.emissions.Count;
            Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", i);
            if (map != null) Note(mainUv ? F.Emission : F.EmissionOwnUv, nameof(EmissionBlock.map), "_EmissionMap", i);
            if (e.albedoTint > 0f) Note(F.Emission, nameof(EmissionBlock.albedoTint), tint, i);
            if (On("_Toggle_AUDIOLINK_EMISSION")) Feature("audioLink", "_Toggle_AUDIOLINK_EMISSION");
            m.emissions.Add(e);
        }

        /// <summary>An emission that gives no light now, for what lights it later. One that is switched off only counts when someone has given it a texture or a color.</summary>
        void DarkEmission(string property, ColorValue color, TexInput map, bool off, string tint = null)
        {
            // Nothing of it is seen, so a file that is gone is not worth a warning.
            if (!Live(map)) { if (map != null) (s as MaterialAccess)?.MissingTextures.Remove(map.sourceProperty); map = null; }
            // Without the shader nothing says what the default is; in Graphlit's own graphs it is white.
            if (off && map == null && (color.IsBlack || (s.ShaderName == null ? color.Equals(ColorValue.White) : s.IsDefault(property)))) return;
            m.darkEmission = new EmissionBlock { color = color, map = map, albedoTint = tint == null ? 0f : Mathf.Clamp01(s.GetFloat(tint, 0f)), fadeWithAlpha = !_premultiplies, gi = s.GlobalIllumination, off = off };
            Note(F.Emission, nameof(EmissionBlock.color), property, 0);
            if (map != null) Note(F.Emission, nameof(EmissionBlock.map), map.sourceProperty, 0);
        }

        void Extras()
        {
            if (On("_Toggle_WIND")) Feature("vertexMotion", "_Toggle_WIND");
            if (On("_Toggle_PIXELUV")) Feature("pixelUv", "_Toggle_PIXELUV");
        }

        // ── Standard Compatible (q9 §2.6) ──

        public void Standard()
        {
            Surface();
            _unity.Base("_MainTex", "_Color");
            m.lighting.model = LightingModel.Lambert;
            // Its smoothness: _Glossiness, or _GlossMapScale with the texture, times the alpha of the one _SmoothnessTextureChannel picks. The main texture's alpha stays its opacity.
            bool inAlpha = s.GetFloat("_SmoothnessTextureChannel", 0f) != 0f;
            var map = Main("_MetallicGlossMap", TexRole.Data);
            Expect("_METALLICGLOSSMAP", map, "_MetallicGlossMap");
            if (!Live(map)) map = null;
            var pbr = m.pbr = new PbrBlock { workflow = PbrWorkflow.Metallic, fadeWithAlpha = !_premultiplies };
            pbr.metallic = map != null ? ScalarInput.From(map, 0) : ScalarInput.Const(Number("_Metallic", 0f, F.PbrMetallic, nameof(PbrBlock.metallic)));
            if (map != null) Note(F.PbrMetallic, nameof(PbrBlock.metallic), "_MetallicGlossMap"); else pbr.metallic.sourceProperty = "_Metallic";
            string property = map != null ? "_GlossMapScale" : "_Glossiness";
            float k = Number(property, map != null ? 1f : 0.5f, F.PbrSmoothness, nameof(PbrBlock.smoothness));
            var from = inAlpha ? m.baseColor.map : map;
            pbr.smoothness = from != null ? ScalarInput.From(from, 3, k) : ScalarInput.Const(k);
            pbr.smoothness.sourceProperty = property;
            if (inAlpha) Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_SmoothnessTextureChannel");
            Switches(pbr);

            _unity.NormalMap();
            Expect("_NORMALMAP", Main("_BumpMap", TexRole.Normal), "_BumpMap");
            Expect("_OCCLUSION", Main("_OcclusionMap", TexRole.Data), "_OcclusionMap");
            _unity.Occlusion();
            Expect("_DETAIL_ALBEDO", s.GetTexture("_DetailAlbedoMap", TexRole.Color, UvBase.Raw), "_DetailAlbedoMap");
            Expect("_DETAIL_NORMAL", s.GetTexture("_DetailNormalMap", TexRole.Normal, UvBase.Raw), "_DetailNormalMap");
            Expect("_DETAIL_MASK", Main("_DetailMask", TexRole.Data), "_DetailMask");
            _unity.Detail(false);
            Parallax();
            Emission(true, null);
        }

        // ── Unlit ──

        public void Unlit()
        {
            Surface(false);
            _unity.Base("_MainTex", "_Color");
            m.lighting.model = LightingModel.Unlit;
            m.lighting.unlit = 1f;
        }

        // ── Toon (q9 §2.7) ──

        public void Toon(bool outline)
        {
            Surface();
            _unity.Base("_MainTex", "_Color");
            ToonRest(outline);
        }

        void ToonRest(bool outline)
        {
            // OpenLit's flat light: the brightest ambient light plus the main light, at most 1.
            var l = m.lighting;
            l.model = LightingModel.Toon; l.max = 1f; l.indirectFlatten = 1f;
            _result.report.Add(new ReportEntry { field = F.LightingMinMax, member = nameof(LightingBlock.max), isDefault = true });
            // The main light only counts by √½ there (Toon Light.hlsl), other toon shaders add it whole.
            Note(F.LightingMinMax, null, null, code: "graphlitSun");
            var mask = s.GetTexture("_AlphaMask", TexRole.Data, UvBase.Raw, false);
            if (Live(mask))
            {
                m.alpha = new AlphaBlock { mask = ScalarInput.From(mask, 0), combine = AlphaCombine.Multiply };
                Note(F.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMask");
            }
            if (m.normal?.first == null && s.Has("_BumpMap"))
            {
                _unity.NormalMap();
                Expect("_NORMALMAP", Main("_BumpMap", TexRole.Normal), "_BumpMap");
            }
            ToonShade();
            ToonMatcap();
            ToonRim();
            if (m.emissions.Count == 0) Emission(false, "_EmissionMultiplyBase");
            if (m.emissions.Count > 0 && ActivePipeline.Current == PipelineMask.Urp) Warn("graphlitToonEmissionUrp", "_Toggle_EMISSION");
            ToonOutline(outline);
            if (On("_DiscardShadowAlpha")) Feature("transparentShadow", "_DiscardShadowAlpha");
        }

        /// <summary>Two layers like lilToon's: border ± blur/2 cut at 0 and 1, a color times the main color, its alpha times _ShadowStrength (0 = no shadow).</summary>
        void ToonShade()
        {
            var b = m.shade = new ToonShadeBlock { receiveMode = ShadowReceiveMode.BeforeBorder };
            if (!s.Has("_ShadowStrength")) return;
            float strength = Mathf.Clamp01(Number("_ShadowStrength", 0f, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength)));
            if (strength <= 0f) return;
            if (strength < 1f) { b.strength = ScalarInput.Const(strength); b.strength.sourceProperty = "_ShadowStrength"; }
            b.selfTint = Mathf.Clamp01(Number("_ShadowMainStrength", 0f, F.ShadeStep1, nameof(ToonShadeBlock.selfTint)));
            Step(b, "_Shadow", 0.5f, 0.1f, Srgb(0.82f, 0.76f, 0.85f));
            Step(b, "_Shadow2nd", 0.15f, 0.4f, Srgb(0.68f, 0.66f, 0.79f));
            var color = s.GetColor("_ShadowBorderColor", Srgb(1f, 0.1f, 0f), out _);
            if (b.steps.Count > 0 && !color.IsBlack)
            {
                b.border = new BorderTintBlock { color = color, range = Mathf.Clamp01(Number("_ShadowBorderRange", 0.08f, F.ShadeBorderTint, nameof(BorderTintBlock.range))) };
                Note(F.ShadeBorderTint, nameof(BorderTintBlock.color), "_ShadowBorderColor");
            }
        }

        void Step(ToonShadeBlock b, string n, float border, float blur, ColorValue fallback)
        {
            var color = s.GetColor(n + "Color", fallback, out float alpha);
            if (alpha <= 0f || !s.Has(n + "Border")) return;
            var field = F.ShadeStep1 + b.steps.Count;
            float c = Number(n + "Border", border, field, nameof(ShadeStep.min)), w = Number(n + "Blur", blur, field, nameof(ShadeStep.max));
            Note(field, nameof(ShadeStep.color), n + "Color");
            b.steps.Add(new ShadeStep
            {
                min = Mathf.Clamp01(c - 0.5f * w), max = Mathf.Clamp01(c + 0.5f * w), curve = EdgeCurve.Linear, source = ShadeSource.Albedo, color = color, strength = Mathf.Clamp01(alpha), receiveShadow = 1f, normalStrength = 1f
            });
        }

        /// <summary>Added to the main color before the light: color × texture × the mask's RGB, sampled with the main UV. Alphas are not used.</summary>
        void ToonMatcap()
        {
            if (!On("_UseMatCap")) return;
            var map = s.GetTexture("_MatCapTex", TexRole.Color, UvBase.Raw, false);
            if (!Live(map)) return;
            map.uv = UvSource.MatCap; map.transform = new UvTransform();
            var c = new MatcapBlock { map = map, color = s.GetColor("_MatCapColor", ColorValue.White, out _), useMapAlpha = false, blend = BlendKind.Add, order = LightOrder.BeforeLighting, lit = 1f, up = MatcapUp.Camera };
            Note(F.Matcap, nameof(MatcapBlock.map), "_MatCapTex");
            Note(F.MatcapBefore, nameof(MatcapBlock.order), "_UseMatCap");
            var mask = Main("_MatCapBlendMask", TexRole.Data);
            if (Live(mask)) { c.mask = new ScalarInput { tex = mask, mode = MaskMode.Rgb, sourceProperty = "_MatCapBlendMask" }; Note(F.MatcapMask, nameof(MatcapBlock.mask), "_MatCapBlendMask"); }
            m.matcaps.Add(c);
        }

        /// <summary>Rim mask: Graphlit/Toon's property without a reference name, sampled on the raw UV.</summary>
        public const string RimMask = "_886efa4d_c026_4349_84b7_34e4a4d40028";

        /// <summary>smoothstep(min, max, pow(1 − N·V, power)) × R of the mask, added to the main color or multiplying it, before the light.</summary>
        void ToonRim()
        {
            if (!On("_UseRim")) return;
            var r = new RimBlock
            {
                color = s.GetColor("_RimColor", ColorValue.White, out _), blend = s.GetInt("_RimBlendMode", 0) == 1 ? BlendKind.Multiply : BlendKind.Add, order = LightOrder.BeforeLighting,
                power = Mathf.Max(Number("_RimFresnelPower", 1f, F.Rim, nameof(RimBlock.power)), 1e-4f), min = Number("_RimMin", 0f, F.RimEdge, nameof(RimBlock.min)), max = Number("_RimMax", 1f, F.RimEdge, nameof(RimBlock.max)),
                curve = EdgeCurve.Smoothstep, lit = 1f
            };
            Note(r.blend == BlendKind.Multiply ? F.RimShade : F.Rim, nameof(RimBlock.color), "_RimColor");
            var mask = s.GetTexture(RimMask, TexRole.Data, UvBase.Raw, false);
            if (Live(mask)) { r.mask = ScalarInput.From(mask, 0); Note(F.RimMask, nameof(RimBlock.mask), RimMask); }
            m.rims.Add(r);
        }

        /// <summary>Object space: normal × width × .01 × lerp(1, saturate(distance), .3) × R of the mask; color × its texture, lit like the surface.</summary>
        void ToonOutline(bool outline)
        {
            float width = s.GetFloat("_OutlineWidth", 1f);
            if (!outline || width <= 0f) return;
            var o = m.outline = new OutlineBlock { width = width * 0.01f, space = OutlineSpace.Object, nearFade = 0.3f, nearFadeDistance = 1f, lit = 1f, albedoTint = 0f };
            Note(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            var mask = s.GetTexture("_OutlineWidthMask", TexRole.Data, UvBase.Raw, false);
            if (Live(mask)) { o.mask = ScalarInput.From(mask, 0); Note(F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineWidthMask"); }
            o.color = s.GetColor("_OutlineColor", Srgb(0.6f, 0.56f, 0.73f), out _);
            Note(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");
            o.map = s.GetTexture("_OutlineTex", TexRole.Color, UvBase.Raw);
            if (!Live(o.map)) o.map = null; else Note(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTex");
        }

        // ── Graphs of their own (q9 §2.3) ──

        /// <summary>Follows the wiring from the template back; what it can't follow is looked up by name and marked as guessed. Toon graphs read their shading by Graphlit/Toon's names.</summary>
        public void Graph(GraphInfo graph)
        {
            Warn("graphlitTraced", null, s.ShaderName ?? graph?.shaderName ?? "");
            var w = graph?.Wiring;
            Surface(w == null || w.IsLit || w.OwnLighting);
            if (w == null) { GuessBase(); m.lighting.model = LightingModel.Lambert; return; }
            bool KeywordOn(string keyword) => s.Has("_Toggle" + keyword) ? s.GetFloat("_Toggle" + keyword, 0f) != 0f : s.Keyword(keyword);

            var color = w.Port(GraphWiring.Color, "rgb", KeywordOn);
            if (color == null) GuessBase(); else TracedBase(color, w.Port(GraphWiring.Alpha, "r", KeywordOn));
            if (graph.kind == GraphKind.Toon) { ToonRest(graph.outline); return; }
            if (graph.kind == GraphKind.Unlit) { m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f; return; }

            // The template's own defaults: metallic 0, roughness .5, occlusion 1.
            m.lighting.model = LightingModel.Lambert;
            var pbr = m.pbr = new PbrBlock { workflow = PbrWorkflow.Metallic, fadeWithAlpha = !_premultiplies };
            pbr.metallic = Traced(w, GraphWiring.Metallic, KeywordOn, F.PbrMetallic, nameof(PbrBlock.metallic), out bool guess)
                ?? (guess ? Guess(F.PbrMetallic, nameof(PbrBlock.metallic), false, "_Metallic") : null) ?? ScalarInput.Const(0f);
            var rough = Traced(w, GraphWiring.Roughness, KeywordOn, F.PbrSmoothness, nameof(PbrBlock.smoothness), out guess);
            pbr.smoothness = rough != null ? Invert(rough)
                : (guess ? Guess(F.PbrSmoothness, nameof(PbrBlock.smoothness), false, "_Smoothness", "_Glossiness") ?? Guess(F.PbrSmoothness, nameof(PbrBlock.smoothness), true, "_Roughness") : null) ?? ScalarInput.Const(0.5f);
            if (s.Has("_SpecularHighlights")) Switches(pbr);
            if (w.IsLit && !w.OwnLighting)
            {
                var ao = Traced(w, GraphWiring.Occlusion, KeywordOn, F.Occlusion, null, out _);
                if (ao != null && !(ao.IsConstant && ao.Constant >= 0.999f)) m.occlusion = ao;
            }
            GuessNormal(w);
            TracedEmission(w, KeywordOn);
        }

        static ScalarInput Invert(ScalarInput v) => new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = -v.scale, offset = 1f - v.offset, sourceProperty = v.sourceProperty };

        void Guessed(F field, string member, string property, int index = -1) { if (property == null || s.Has(property)) _result.report.Add(new ReportEntry { field = field, member = member, property = property, index = index, grade = Grade.Approx, code = "graphlitGuessed" }); }

        static string First(IMaterialAccess s, params string[] names) => names.FirstOrDefault(s.Has);

        void GuessBase()
        {
            string map = First(s, "_MainTex", "_BaseMap", "_Albedo", "_BaseColorMap"), color = First(s, "_Color", "_BaseColor", "_Tint");
            _unity.Base(map, color);
            _mainSt = map;
            Guessed(F.BaseMap, nameof(BaseBlock.map), map);
        }

        /// <summary>Main texture × properties × numbers; its alpha, or that of another texture, or of the properties.</summary>
        void TracedBase(GraphValue color, GraphValue alpha)
        {
            var b = m.baseColor;
            if (color.texture != null)
            {
                _mainSt = color.uv.st;
                b.map = Main(color.texture, TexRole.Color);
                if (_mainSt != null) { _unity.St(_mainSt, out m.mainUv.tiling, out m.mainUv.offset); if (!m.mainUv.IsIdentity) Note(F.MainUvTiling, null, _mainSt + "_ST"); }
                if (b.map != null) { if (color.channels == "rgb" && color.op == 0 && color.uv.known) Note(F.BaseMap, nameof(BaseBlock.map), color.texture); else Guessed(F.BaseMap, nameof(BaseBlock.map), color.texture); }
            }
            b.color = ColorOf(color, out _);
            Note(F.BaseColor, nameof(BaseBlock.color), color.factors.Select(f => f.property).FirstOrDefault());
            if (alpha == null) { b.ignoreMapAlpha = true; return; }
            float k = Scale(alpha, 0);
            if (alpha.texture == null) { b.ignoreMapAlpha = true; b.opacity = Mathf.Clamp01(k); return; }
            if (alpha.texture == color.texture && alpha.channels == "a" && alpha.op == 0) { b.opacity = Mathf.Clamp01(k); return; }
            // Another texture: it is the whole alpha.
            var tex = Texture(alpha.texture, TexRole.Data, alpha.uv);
            if (tex == null) { b.ignoreMapAlpha = true; b.opacity = Mathf.Clamp01(k); return; }
            m.alpha = new AlphaBlock { mask = Scalar(alpha, tex), combine = AlphaCombine.Replace };
            Note(F.AlphaMask, nameof(AlphaBlock.mask), alpha.texture);
        }

        /// <summary>The colors and numbers multiplied together; alpha is that of the colors.</summary>
        ColorValue ColorOf(GraphValue v, out float alpha)
        {
            var c = new Vector3(v.constant.x, v.constant.y, v.constant.z);
            alpha = 1f;
            foreach (var (property, channels, type) in v.factors)
            {
                if (type == 5)
                {
                    var color = s.GetColor(property, ColorValue.White, out float a);
                    var all = new Vector4(color.r, color.g, color.b, a);
                    c = Vector3.Scale(c, new Vector3(Pick(all, channels, 0), Pick(all, channels, 1), Pick(all, channels, 2)));
                    alpha *= a;
                }
                else { var all = Raw(property, type); c = Vector3.Scale(c, new Vector3(Pick(all, channels, 0), Pick(all, channels, 1), Pick(all, channels, 2))); }
            }
            return new ColorValue(Mathf.Max(c.x, 0f), Mathf.Max(c.y, 0f), Mathf.Max(c.z, 0f));
        }

        /// <summary>The multiplier of one component.</summary>
        float Scale(GraphValue v, int component)
        {
            float k = v.constant[component];
            foreach (var (property, channels, type) in v.factors)
            {
                Vector4 all;
                if (type == 5) { var color = s.GetColor(property, ColorValue.White, out float a); all = new Vector4(color.r, color.g, color.b, a); }
                else all = Raw(property, type);
                k *= Pick(all, channels, component);
            }
            return k;
        }

        Vector4 Raw(string property, int type) => type == 2 || type == 3 || type == 4 ? s.GetVector(property, Vector4.one) : Vector4.one * s.GetFloat(property, 1f);

        static float Pick(Vector4 all, string channels, int component)
        {
            if (string.IsNullOrEmpty(channels)) return all.x;
            int i = "rgba".IndexOf(channels[Mathf.Min(component, channels.Length - 1)]);
            return all[i < 0 ? 0 : i];
        }

        /// <summary>A texture other than the main one, with the UV its graph gives it.</summary>
        TexInput Texture(string property, TexRole role, GraphUv uv)
        {
            if (uv.st != null && uv.st == _mainSt) return Main(property, role);
            var t = s.GetTexture(property, role, UvBase.Raw, false);
            if (t != null && uv.st != null) _unity.St(uv.st, out t.transform.tiling, out t.transform.offset);
            return Live(t) ? t : null;
        }

        ScalarInput Scalar(GraphValue v, TexInput tex)
        {
            float k = Scale(v, 0), inner = 1f, add = 0f;
            if (v.op == 1) { inner = -1f; add = 1f; }
            else if (v.op == 2) { float t = s.GetFloat(v.lerpBy, 1f); inner = t; add = 1f - t; }
            if (tex == null) return ScalarInput.Const(k * (inner + add));
            int channel = Mathf.Max(0, "rgba".IndexOf(v.channels[0]));
            return ScalarInput.From(tex, channel, k * inner, k * add);
        }

        /// <summary>A number at an input of the template. Null = not wired, the template's default counts; or not followed, and guess is true.</summary>
        ScalarInput Traced(GraphWiring w, int port, System.Func<string, bool> on, F field, string member, out bool guess)
        {
            var v = w.Port(port, "r", on);
            guess = v == null && w.Wired(port);
            if (v == null) return null;
            var tex = v.texture == null ? null : Texture(v.texture, TexRole.Data, v.uv);
            Note(field, member, v.texture ?? v.factors.Select(f => f.property).FirstOrDefault());
            return v.texture != null && tex == null ? ScalarInput.Const(Scale(v, 0)) : Scalar(v, tex);
        }

        /// <summary>The first of these properties the shader has, as a number. invert = it holds 1 − the value.</summary>
        ScalarInput Guess(F field, string member, bool invert, params string[] names)
        {
            string name = First(s, names);
            if (name == null) return null;
            Guessed(field, member, name);
            float v = s.GetFloat(name, 0f);
            return ScalarInput.Const(invert ? 1f - v : v);
        }

        void GuessNormal(GraphWiring w)
        {
            string name = w.NormalMaps().FirstOrDefault(p => p != null && Live(Main(p, TexRole.Normal)));
            if (name == null) return;
            string scale = First(s, "_BumpScale", "_NormalScale", "_NormalStrength");
            _unity.Normals().first = new NormalLayer { map = Main(name, TexRole.Normal), scale = scale == null ? 1f : s.GetFloat(scale, 1f) };
            Guessed(F.NormalMap, nameof(NormalLayer.map), name);
        }

        void TracedEmission(GraphWiring w, System.Func<string, bool> on)
        {
            var v = w.Port(GraphWiring.Emission, "rgb", on);
            if (v != null)
            {
                var color = ColorOf(v, out _);
                var map = v.texture == null ? null : Texture(v.texture, TexRole.Color, v.uv);
                if (!color.IsBlack)
                {
                    m.emissions.Add(new EmissionBlock { color = color, map = map, fadeWithAlpha = !_premultiplies, gi = s.GlobalIllumination });
                    Note(F.Emission, nameof(EmissionBlock.color), v.factors.Select(f => f.property).FirstOrDefault());
                    return;
                }
                // A graph may do without a switch and be black by default: that is not one someone has set up.
                string own = v.factors.Where(f => f.type == 5).Select(f => f.property).FirstOrDefault();
                if (own != null)
                {
                    if (map != null || On("_Toggle_EMISSION") || v.factors.Any(f => !s.IsDefault(f.property))) DarkEmission(own, color, map, false);
                    return;
                }
            }
            string name = First(s, "_EmissionColor");
            if (name == null) return;
            var guess = s.GetColor(name, ColorValue.Black, out _);
            var tex = Main("_EmissionMap", TexRole.Color);
            // The wiring of an emission that is switched off ends in a plain 0, or was not followed: its own names are all there is.
            bool known = s.Has("_Toggle_EMISSION"), off = known && !On("_Toggle_EMISSION");
            if (off || guess.IsBlack) { if (known) DarkEmission(name, guess, tex, off); return; }
            if (v != null) return;
            m.emissions.Add(new EmissionBlock { color = guess, map = Live(tex) ? tex : null, fadeWithAlpha = !_premultiplies });
            Guessed(F.Emission, nameof(EmissionBlock.color), name, m.emissions.Count - 1);
        }
    }
}
