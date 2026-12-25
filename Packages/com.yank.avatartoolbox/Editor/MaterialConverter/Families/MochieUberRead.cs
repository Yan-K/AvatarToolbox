using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Mochie Uber → model (q9 §4.4–4.9; UberFunctions, UberBRDF, UberLighting, UberPass). Render state as it is drawn; textures that the editor switches on by themselves are read as present.
    /// Not in the model: Uber Pro's effects (clones, glitch, shatter, wireframe, screenspace), the environment rim, iridescence, UV distortion, flipbooks, the cubemap base color, team colors, light reactivity,
    /// the second ramp width blend beyond what a ramp holds, Disney diffuse, the hidden preview switches and the detail metallic, roughness and occlusion.</summary>
    internal sealed class MochieUberReader
    {
        /// <summary>The colors Uber marks [HDR], for a material whose shader is gone.</summary>
        public static readonly HashSet<string> Hdr = new HashSet<string> { "_RimCol", "_ERimTint", "_BCRimCol", "_EmissionColor", "_EmissionColor2", "_OutlineCol", "_OscilloscopeCol" };

        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly UnityReader r;
        readonly bool _outline;
        int _render, _blend;

        public MochieUberReader(IMaterialAccess source, ReadResult result, bool outline) { s = source; m = result.model; r = new UnityReader(source, result); _outline = outline; }

        public void Read()
        {
            _render = Int("_RenderMode", 1);
            _blend = Int("_BlendMode");
            Surface();
            Uv();
            Base();
            Filters();
            Light();
            if (_render == 1)
            {
                Normal();
                Detail();
                Pbr();
                Shade();
                Matcaps();
                Rim();
            }
            Emission();
            if (_outline) Outline();
            Rest();
        }

        int Int(string property, int fallback = 0) => s.GetInt(property, fallback);
        float Float(string property, float fallback) => s.GetFloat(property, fallback);
        static bool Has(TexInput t) => t != null && !t.IsMissing;
        void Feature(string id, string property, bool on) { if (on && s.Has(property)) m.extra.unsupported.Add(new FeatureNote { id = id, property = property }); }

        /// <summary>A mask of the masking section (R), or a channel of a packed mask. Separate masks go with the main UV, or with their own ST when mask transforms are on. Null = everywhere.</summary>
        ScalarInput Mask(string property, int packed, int channel, F field, string member, int index = -1)
        {
            if (Int("_MaskingToggle") == 0) return null;
            bool separate = Int("_MaskingMode") == 0, own = separate && Int("_EnableMaskTransform") == 1;
            string name = separate ? property : "_PackedMask" + packed;
            var tex = own ? s.GetTexture(name, TexRole.Data, UvBase.Raw, true) : s.GetTexture(name, TexRole.Data, UvBase.Main, false);
            if (!Has(tex)) return null;
            if (own)
            {
                var scroll = s.GetVector(property + "Scroll", Vector4.zero);
                tex.transform.scroll = new Vector2(scroll.x, scroll.y);
            }
            r.Note(field, member, name, index);
            return ScalarInput.From(tex, separate ? 0 : channel);
        }

        // ── Surface ──

        void Surface()
        {
            var sf = m.surface;
            int blend = Mathf.Clamp(_blend, 0, 5);
            sf.srcColor = sf.srcAlpha = (BlendMode)Int("_SrcBlend", 1); sf.dstColor = sf.dstAlpha = (BlendMode)Int("_DstBlend", 0);
            switch (blend)
            {
                case 0: sf.mode = SurfaceMode.Opaque; break;
                case 4: sf.mode = SurfaceMode.Transparent; break;
                case 5: sf.mode = SurfaceMode.Transparent; break;
                default:
                    sf.mode = SurfaceMode.Cutout;
                    sf.dither = blend == 2;
                    Blending.Coverage(sf, s, "_ATM");
                    if (blend == 2) sf.alphaToMask = false;
                    sf.cutoff = r.Number("_Cutoff", 0.5f, F.SurfaceCutout, nameof(SurfaceBlock.cutoff));
                    break;
            }
            if (blend != 0) r.Note(sf.mode == SurfaceMode.Cutout ? F.SurfaceCutout : F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode");
            if (blend == 2) r.Note(F.SurfaceDither, nameof(SurfaceBlock.dither), "_BlendMode");
            if (sf.mode == SurfaceMode.Transparent) { sf.srcColor = sf.srcAlpha = BlendMode.SrcAlpha; sf.dstColor = sf.dstAlpha = BlendMode.OneMinusSrcAlpha; }
            sf.zWrite = Int("_ZWrite", 1) != 0;
            sf.zTest = (CompareFunction)Int("_ZTest", 4);
            sf.cull = (CullMode)Int("_CullingMode", 2);
            if (sf.cull != CullMode.Back) r.Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_CullingMode");
            sf.flipBackNormal = Int("_FlipBackfaceNormals", 1) != 0;
            sf.castShadow = s.PassEnabled("ShadowCaster");
            int standard = blend == 0 ? 2000 : blend < 4 ? 2450 : 3000;
            r.Queue(s.RenderQueue < 0 ? 0 : s.RenderQueue - standard, "_QueueOffset");
            var stencil = new StencilBlock
            {
                reference = Int("_StencilRef", 1), compare = (CompareFunction)Int("_StencilCompare", 8),
                pass = (StencilOp)Int("_StencilPass"), fail = (StencilOp)Int("_StencilFail"), zFail = (StencilOp)Int("_StencilZFail")
            };
            // Ref 1 with Always and Keep is Uber's way of no stencil.
            if (!(stencil.compare == CompareFunction.Always && stencil.pass == StencilOp.Keep && stencil.fail == StencilOp.Keep && stencil.zFail == StencilOp.Keep))
            {
                sf.stencil = stencil;
                r.Note(F.SurfaceStencil, null, "_StencilRef");
            }
        }

        void Uv()
        {
            var uv = m.mainUv;
            r.St("_MainTex", out uv.tiling, out uv.offset);
            if (uv.tiling != Vector2.one || uv.offset != Vector2.zero) r.Note(F.MainUvTiling, null, "_MainTex_ST");
            var scroll = s.GetVector("_MainTexScroll", Vector4.zero);
            uv.scroll = new Vector2(scroll.x, scroll.y);
            if (uv.scroll != Vector2.zero) r.Note(F.MainUvMotion, nameof(UvTransform.scroll), "_MainTexScroll");
            float turn = Float("_MainTexRot", 0f);
            if (turn == 0f) return;
            // Rotate2D turns the other way round, about the corner, after the ST and the scroll.
            uv.rotation = -turn; uv.pivot = Vector2.zero; uv.order = UvOrder.TileThenRotate;
            r.Note(F.MainUvTiling, nameof(UvTransform.rotation), "_MainTexRot", code: uv.scroll != Vector2.zero ? "uvChain" : null);
        }

        // ── Base color ──

        void Base()
        {
            var b = m.baseColor;
            b.map = r.Map("_MainTex", TexRole.Color, F.BaseMap, nameof(BaseBlock.map));
            b.color = s.GetColor("_Color", ColorValue.White, out b.opacity);
            r.Note(F.BaseColor, nameof(BaseBlock.color), "_Color");
            b.ignoreMapAlpha = m.surface.mode == SurfaceMode.Opaque;
            float vertex = Mathf.Clamp01(Float("_VertexColor", 0f));
            if (vertex > 0f) { b.vertexColor = b.vertexAlpha = vertex; r.Note(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_VertexColor"); }
            if (m.surface.mode == SurfaceMode.Opaque) return;

            // alpha = mask[channel] × _Color.a, then lerp(1, alpha, _AlphaStrength).
            AlphaBlock a = null;
            if (Int("_UseAlphaMask") == 1 && s.GetTexture("_AlphaMask", TexRole.Data, UvBase.Raw, true) is TexInput mask && Has(mask))
            {
                a = new AlphaBlock { mask = ScalarInput.From(mask, Mathf.Clamp(Int("_AlphaMaskChannel"), 0, 3), b.opacity), combine = AlphaCombine.Replace };
                r.Note(F.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMask");
                if (mask.transform.tiling != Vector2.one || mask.transform.offset != Vector2.zero) r.Note(F.TexOwnTiling, null, "_AlphaMask_ST");
            }
            float strength = Float("_AlphaStrength", 1f);
            if (strength != 1f)
            {
                a ??= new AlphaBlock();
                a.scale = strength; a.offset = 1f - strength;
                r.Note(F.AlphaMask, nameof(AlphaBlock.scale), "_AlphaStrength");
            }
            m.alpha = a;
        }

        /// <summary>Hue, the RGB tint, saturation, contrast and brightness, in that order; masked by the filter mask.</summary>
        void Filters()
        {
            if (Int("_Filtering") == 0) return;
            if (Int("_PostFiltering") != 0) { m.extra.unsupported.Add(new FeatureNote { id = "colorFilter", property = "_PostFiltering" }); return; }
            var ops = new List<ColorOp>();
            float hue = Float("_Hue", 0f);
            bool turns = hue % 1f != 0f;
            if (turns) { ops.Add(new ColorOp { kind = Int("_HueMode") == 1 ? ColorOpKind.HueOklab : ColorOpKind.HueHsv, amount = hue * 360f }); r.Note(F.BaseAdjust, null, "_Hue"); }
            var rgb = s.GetVector("_RGB", Vector4.one);
            bool tint = rgb.x != 1f || rgb.y != 1f || rgb.z != 1f;
            var mask = Mask("_FilterMask", 3, 2, F.BaseAdjust, null);
            if (tint && (turns || mask != null)) m.extra.unsupported.Add(new FeatureNote { id = "colorFilter", property = "_RGB" });
            else if (tint) { m.baseColor.color *= new ColorValue(rgb.x, rgb.y, rgb.z); r.Note(F.BaseColor, nameof(BaseBlock.color), "_RGB"); }
            float saturation = Float("_Saturation", 1f), contrast = Float("_Contrast", 1f), brightness = Float("_Brightness", 1f);
            if (saturation != 1f) { ops.Add(new ColorOp { kind = ColorOpKind.SaturationLuma, amount = saturation }); r.Note(F.BaseAdjust, null, "_Saturation"); }
            if (contrast != 1f) { ops.Add(new ColorOp { kind = ColorOpKind.Contrast, amount = contrast }); r.Note(F.BaseAdjust, null, "_Contrast", code: "contrastCurve"); }
            if (brightness != 1f) { ops.Add(new ColorOp { kind = ColorOpKind.Brightness, amount = brightness }); r.Note(F.BaseAdjust, null, "_Brightness"); }
            if (ops.Count > 0) m.baseColor.adjust = new AdjustBlock { ops = ops, mask = mask };
            Feature("colorFilter", "_HDR", Float("_HDR", 0f) != 0f);
            Feature("colorFilter", "_ACES", Float("_ACES", 0f) != 0f);
            Feature("colorFilter", "_Invert", Int("_Invert") != 0);
            Feature("colorFilter", "_AutoShift", Int("_AutoShift") != 0);
            Feature("teamColors", "_TeamFiltering", Int("_TeamFiltering") != 0);
        }

        // ── Normals and detail ──

        void Normal()
        {
            var map = r.Map("_BumpMap", TexRole.Normal, F.NormalMap, nameof(NormalLayer.map));
            if (Has(map)) r.Normals().first = new NormalLayer { map = map, scale = r.Number("_BumpScale", 1f, F.NormalMap, nameof(NormalLayer.scale)) };
        }

        /// <summary>The detail textures share the ST of _DetailAlbedoMap, _UVSec, _DetailScroll and _DetailRot (about the corner, after the ST).</summary>
        TexInput DetailTex(string property, TexRole role)
        {
            var t = s.GetTexture(property, role, UvBase.Raw, false);
            if (t == null) return null;
            r.St("_DetailAlbedoMap", out t.transform.tiling, out t.transform.offset);
            t.uv = MochieRead.UvSet(Mathf.Clamp(Int("_UVSec"), 0, 2));
            var scroll = s.GetVector("_DetailScroll", Vector4.zero);
            t.transform.scroll = new Vector2(scroll.x, scroll.y);
            float turn = Float("_DetailRot", 0f);
            if (turn != 0f) { t.transform.rotation = -turn; t.transform.pivot = Vector2.zero; t.transform.order = UvOrder.TileThenRotate; }
            return t;
        }

        void Detail()
        {
            var color = DetailTex("_DetailAlbedoMap", TexRole.Color);
            var bumps = DetailTex("_DetailNormalMap", TexRole.Normal);
            if (!Has(color) && !Has(bumps)) return;
            var lead = Has(color) ? color : bumps;
            if (lead.transform.tiling != Vector2.one || lead.transform.offset != Vector2.zero) r.Note(F.TexOwnTiling, null, "_DetailAlbedoMap_ST");
            if (lead.uv != UvSource.Uv0) r.Note(F.TexUvSet, null, "_UVSec");
            var mask = Mask("_DetailMask", 1, 3, Has(color) ? F.DetailAlbedo : F.NormalSecond, nameof(DetailBlock.mask));
            if (Has(color))
            {
                int blend = Int("_DetailAlbedoBlending", 3);
                m.detail = new DetailBlock { albedo = color, mode = MochieRead.DetailOf(blend), strength = r.Number("_DetailAlbedoStrength", 1f, F.DetailAlbedo, nameof(DetailBlock.strength)), mask = mask };
                r.Note(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap", code: blend == 6 ? "blendClose" : null);
            }
            if (Has(bumps))
            {
                var block = r.Normals();
                block.second = new NormalLayer { map = bumps, scale = r.Number("_DetailNormalMapScale", 1f, F.NormalSecond, nameof(NormalLayer.scale)), mask = mask };
                block.secondBlend = NormalBlend.Whiteout;
                block.secondMaskLerp = true;
                r.Note(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
            }
            foreach (string p in new[] { "_DetailRoughnessMap", "_DetailOcclusionMap", "_DetailMetallic" })
                if (s.GetTexture(p, TexRole.Data, UvBase.Raw, false)?.texture != null) m.extra.unsupported.Add(new FeatureNote { id = "detailPbr", property = p });
        }

        // ── Light ──

        void Light()
        {
            var l = m.lighting;
            if (_render == 0)
            {
                // Shading off: the base color as it is.
                l.model = LightingModel.Unlit; l.unlit = 1f;
                r.Note(F.LightingUnlit, null, "_RenderMode");
                return;
            }
            l.model = LightingModel.Lambert;
            bool openLit = Int("_LightingModel") == 1;
            if (openLit)
            {
                l.min = Float("_MinBrightness", 0.05f); l.max = Float("_MaxBrightness", 1f);
                r.Note(F.LightingMinMax, nameof(LightingBlock.min), "_MinBrightness");
                l.indirectFlatten = 1f;
            }
            else l.indirectFlatten = 1f - Mathf.Clamp01(Float("_SHStr", 0f));
            r.Note(F.LightingFlat, nameof(LightingBlock.indirectFlatten), openLit ? "_LightingModel" : "_SHStr");
            float saturation = Float("_LightSaturation", 1f);
            l.monochrome = Mathf.Clamp01(1f - saturation);
            if (saturation != 1f) r.Note(F.LightingMonochrome, nameof(LightingBlock.monochrome), "_LightSaturation", code: saturation > 1f ? "clamped" : "grayFormula");
            // Never brighter than the base color.
            if (Float("_ColorPreservation", 1f) >= 0.5f && l.max == null) { l.max = 1f; r.Note(F.LightingMinMax, nameof(LightingBlock.max), "_ColorPreservation"); }
            if (Int("_StaticLightDirToggle") != 0)
            {
                var d = s.GetVector("_StaticLightDir", new Vector4(0f, 0.75f, 1f, 0f));
                l.direction = new LightDirectionBlock { direction = new Vector3(d.x, d.y, d.z), replace = true };
                r.Note(F.LightingDirection, null, "_StaticLightDir");
            }
            l.receiveShadow = Int("_ShadowToggle") != 0 && Int("_RealtimeShadowToggle", 1) != 0 ? Mathf.Clamp01(Float("_DirShadowStr", 1f)) : 0f;
            if (l.receiveShadow < 1f) r.Note(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_RealtimeShadowToggle");
        }

        // ── Metallic, roughness ──

        /// <summary>lerp(v, remap(v, min, max), filtering), as ScalarInput: v × (max − min) + min. Contrast, intensity and lightness away from their defaults only come close.</summary>
        ScalarInput Remap(ScalarInput v, string filtering, string min, string max, string prefix, F field, string member)
        {
            if (Int(filtering) == 0) return v;
            float lo = Float(min, 0f), hi = Float(max, 1f);
            var o = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = v.scale * (hi - lo), offset = v.offset * (hi - lo) + lo, times = v.times };
            bool plain = Float(prefix + "Contrast", 1f) == 1f && Float(prefix + "Intensity", 0f) == 0f && Float(prefix + "Lightness", 0f) == 0f;
            r.Note(field, member, min, code: plain ? null : "clamped");
            return o;
        }

        static ScalarInput Invert(ScalarInput v) => new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = -v.scale, offset = 1f - v.offset, times = v.times };

        void Pbr()
        {
            int workflow = Int("_PBRWorkflow"), specMode = Int("_Specular");
            bool reflections = Int("_ReflectionsToggle") != 0, highlights = Int("_SpecularToggle") != 0 && specMode != 3;
            if (!reflections && !highlights) return;
            var pbr = m.pbr = new PbrBlock { fadeWithAlpha = _blend != 5, reflectance = 0.04f, specularAA = Int("_GSAA") != 0 };
            if (workflow == 3)
            {
                var packed = r.Map("_PackedMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic));
                if (Has(packed))
                {
                    pbr.metallic = Remap(ScalarInput.From(packed, Mathf.Clamp(Int("_MetallicChannel"), 0, 3)), "_MetallicFiltering", "_MetallicRemapMin", "_MetallicRemapMax", "_Metallic", F.PbrMetallic, nameof(PbrBlock.metallic));
                    pbr.smoothness = Invert(Remap(ScalarInput.From(packed, Mathf.Clamp(Int("_RoughnessChannel", 1), 0, 3)), "_RoughnessFiltering", "_RoughRemapMin", "_RoughRemapMax", "_Rough", F.PbrSmoothness, nameof(PbrBlock.smoothness)));
                    float k = Float("_OcclusionStrength", 1f);
                    if (k != 0f) { m.occlusion = ScalarInput.From(packed, Mathf.Clamp(Int("_OcclusionChannel", 2), 0, 3), k, 1f - k); r.Note(F.Occlusion, nameof(ScalarInput.scale), "_OcclusionStrength", code: Occluded()); }
                }
            }
            else if (workflow == 1 || workflow == 2)
            {
                pbr.workflow = PbrWorkflow.Specular;
                var map = r.Map("_SpecGlossMap", TexRole.Color, F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap));
                float k = r.Number("_GlossMapScale", 1f, F.PbrSmoothness, nameof(PbrBlock.smoothness));
                if (Has(map))
                {
                    pbr.specularMap = map; pbr.specular = ColorValue.White;
                    var smooth = workflow == 2 ? ScalarInput.From(map, 3, k) : r.Map("_SmoothnessMap", TexRole.Data, F.PbrSmoothness, nameof(PbrBlock.smoothness)) is TexInput sm && Has(sm) ? ScalarInput.From(sm, 0, k) : ScalarInput.Const(k);
                    pbr.smoothness = Remap(smooth, "_SmoothnessFiltering", "_SmoothRemapMin", "_SmoothRemapMax", "_Smooth", F.PbrSmoothness, nameof(PbrBlock.smoothness));
                }
                else { pbr.specular = r.Color("_SpecCol", ColorValue.White, F.PbrSpecularWorkflow, nameof(PbrBlock.specular)); pbr.smoothness = ScalarInput.Const(k); }
                Occlusion();
            }
            else
            {
                var metal = r.Map("_MetallicGlossMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic));
                var metallic = Has(metal) ? ScalarInput.From(metal, 0) : ScalarInput.Const(r.Number("_Metallic", 0f, F.PbrMetallic, nameof(PbrBlock.metallic)));
                pbr.metallic = Remap(metallic, "_MetallicFiltering", "_MetallicRemapMin", "_MetallicRemapMax", "_Metallic", F.PbrMetallic, nameof(PbrBlock.metallic));
                var rough = r.Map("_SpecGlossMap", TexRole.Data, F.PbrSmoothness, nameof(PbrBlock.smoothness));
                var roughness = Has(rough) ? ScalarInput.From(rough, 0) : ScalarInput.Const(r.Number("_Glossiness", 0.5f, F.PbrSmoothness, nameof(PbrBlock.smoothness)));
                pbr.smoothness = Invert(Remap(roughness, "_RoughnessFiltering", "_RoughRemapMin", "_RoughRemapMax", "_Rough", F.PbrSmoothness, nameof(PbrBlock.smoothness)));
                Occlusion();
            }
            pbr.highlight = highlights ? r.Number("_SpecStr", 1f, F.PbrHighlight, nameof(PbrBlock.highlight)) : 0f;
            if (highlights && specMode == 1) { pbr.anisotropy = 1f; r.Note(F.PbrAnisotropy, null, "_Specular", code: "anisotropyClose"); }
            pbr.environment = reflections ? r.Number("_ReflectionStr", 1f, F.PbrEnvironment, nameof(PbrBlock.environment)) : 0f;
            var tint = s.GetColor("_SpecCol", ColorValue.White, out _);
            if (highlights && pbr.workflow == PbrWorkflow.Metallic && !tint.Equals(ColorValue.White)) { pbr.tint = tint; r.Note(F.PbrHighlight, nameof(PbrBlock.tint), "_SpecCol"); }
            if (reflections && Int("_Reflections") == 1 && s.GetTexture("_ReflCube", TexRole.Color, UvBase.Raw, false)?.texture is Texture cube)
            {
                pbr.cubemap = new CubemapBlock { cubemap = cube, color = s.GetColor("_ReflCol", ColorValue.White, out _), overrideProbe = true };
                r.Note(F.PbrCubemap, null, "_ReflCube");
            }
            if (Int("_Subsurface") != 0) { pbr.subsurface = new SubsurfaceBlock { color = s.GetColor("_ScatterCol", ColorValue.White, out _) }; r.Note(F.PbrSubsurface, null, "_Subsurface", code: "subsurfaceClose"); }
            Feature("clearCoat", "_ClearCoat", Int("_ClearCoat") != 0);
            var height = r.Map("_ParallaxMap", TexRole.Data, F.Height, nameof(HeightBlock.map));
            if (workflow < 3 && Has(height)) { m.height = new HeightBlock { map = ScalarInput.From(height, 1), amplitude = Float("_Parallax", 0.01f), steepParallax = true }; r.Note(F.Height, nameof(HeightBlock.amplitude), "_Parallax", code: "heightClose"); }
        }

        /// <summary>Uber darkens the direct light by default, the model only the indirect one.</summary>
        string Occluded() => Int("_DirectAO", 1) != 0 || Int("_IndirectAO") == 0 ? "aoAsShadow" : null;

        void Occlusion()
        {
            var map = r.Map("_OcclusionMap", TexRole.Data, F.Occlusion, null);
            if (!Has(map)) return;
            float k = Float("_OcclusionStrength", 1f);
            m.occlusion = ScalarInput.From(map, 1, k, 1f - k);
            m.occlusion.sourceProperty = "_OcclusionStrength";
            r.Note(F.Occlusion, nameof(ScalarInput.scale), "_OcclusionStrength", code: Occluded());
        }

        // ── Toon shadows ──

        /// <summary>The border on N·L in −1–1: linearstep(0, width, N·L − pos), pos clamped to 0–1 under a realtime light; in h = N·L·.5 + .5 that is min = (pos + 1)/2, max = min + width/2.
        /// The second width, or a ramp texture sampled at h, becomes a ramp.</summary>
        void Shade()
        {
            // Without the ramp no N·L at all: the light reaches every side.
            if (Int("_ShadowToggle") == 0 || Int("_ToonRampToggle", 1) == 0) { m.lighting.model = LightingModel.Flat; r.Note(F.LightingFlat, null, "_ShadowToggle"); return; }
            m.lighting.model = LightingModel.Toon;
            var shade = m.shade = new ToonShadeBlock { receiveMode = Int("_DirShadowToon", 1) != 0 ? ShadowReceiveMode.BeforeBorder : ShadowReceiveMode.DarkenLight, borderMapMode = BorderMapMode.MultiplyInput };
            float strength = Mathf.Clamp01(r.Number("_ShadowStr", 1f, F.ShadeStep1, nameof(ShadeStep.strength)));
            shade.strength = Mask("_ShadowMask", 1, 0, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
            float receive = m.lighting.receiveShadow;
            var detail = s.GetTexture("_DetailShadowMap", TexRole.Data, UvBase.Raw, false);

            if (Int("_ShadowMode") == 1)
            {
                var map = s.GetTexture("_ShadowRamp", TexRole.Color, UvBase.Raw, false);
                if (Has(map))
                {
                    shade.ramp = new RampInput { map = map, row = 0.5f, receiveShadow = receive };
                    r.Note(F.ShadeRamp, null, "_ShadowRamp");
                    if (strength < 1f) shade.strength = shade.strength == null ? ScalarInput.Const(strength) : new ScalarInput { scale = strength, times = shade.strength };
                    return;
                }
            }
            float pos = Float("_RampPos", 0f), width = Mathf.Max(Float("_RampWidth0", 0.005f), 1e-4f), weight = Mathf.Clamp01(Float("_RampWeight", 0f));
            if (pos < 0f) r.Note(F.ShadeStep1, nameof(ShadeStep.min), "_RampPos", code: "shadingClose");
            pos = Mathf.Clamp01(pos);
            var tint = s.GetColor("_ShadowTint", ColorValue.Black, out _);
            var step = new ShadeStep { min = (pos + 1f) / 2f, max = (pos + 1f) / 2f + width / 2f, curve = EdgeCurve.Linear, source = ShadeSource.Albedo, color = tint, strength = strength, receiveShadow = receive };
            r.Note(F.ShadeStep1, nameof(ShadeStep.min), "_RampPos");
            r.Note(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_ShadowTint", code: "shadingClose");
            if (Has(detail)) { step.borderMap = ScalarInput.From(detail, 0); r.Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_DetailShadowMap", code: "borderMapClose"); }
            if (weight > 0f)
            {
                // Two widths blended: drawn as a ramp of colors.
                float width1 = Mathf.Max(Float("_RampWidth1", 0.5f), 1e-4f);
                var samples = new Color[256];
                for (int i = 0; i < samples.Length; i++)
                {
                    float nl = i / 255f * 2f - 1f;
                    float a = Mathf.Clamp01((nl - pos) / width), b = Mathf.Clamp01((nl - pos) / width1);
                    float lit = Mathf.Lerp(1f, Mathf.Lerp(a, b, weight), strength);
                    var c = ColorValue.Lerp(tint, ColorValue.White, lit);
                    samples[i] = new Color(c.r, c.g, c.b, 1f);
                }
                shade.ramp = new RampInput { samples = samples, receiveShadow = receive };
                r.Note(F.ShadeRamp, null, "_RampWeight");
                return;
            }
            shade.steps.Add(step);
            Feature("ditherPattern", "_DitheredShadows", Int("_DitheredShadows") != 0);
        }

        // ── Effects ──

        void Matcaps()
        {
            if (Int("_MatcapToggle") == 0) return;
            Matcap("_Matcap", "", "_MatcapMask", 0, 2, "_MatcapNormal0");
            Matcap("_Matcap1", "1", "_MatcapBlendMask", 0, 3, "_MatcapNormal1");
        }

        /// <summary>texture × color × strength × mask; 0 adds, 1 adds what the alpha leaves, 2 multiplies by lerp(1, rgb, strength × alpha). Blurred by the material's roughness unless told otherwise.</summary>
        void Matcap(string property, string suffix, string maskName, int packed, int channel, string normalName)
        {
            var map = s.GetTexture(property, TexRole.Color, UvBase.Raw, false);
            if (!Has(map)) return;
            int i = m.matcaps.Count;
            map.uv = UvSource.MatCap; map.transform = new UvTransform();
            int blend = Int("_MatcapBlending" + suffix);
            var color = s.GetColor("_MatcapColor" + suffix, ColorValue.White, out float alpha);
            var c = new MatcapBlock
            {
                map = map, color = color, strength = Float("_MatcapStr" + suffix, 1f) * (blend == 0 ? 1f : alpha), useMapAlpha = blend != 0,
                blend = blend == 2 ? BlendKind.Multiply : BlendKind.Add, order = LightOrder.AfterLighting, lit = 1f - Mathf.Clamp01(Float("_UnlitMatcap" + suffix, 1f)),
                up = MatcapUp.World, perspective = true
            };
            r.Note(F.Matcap, nameof(MatcapBlock.map), property, i);
            r.Note(F.Matcap, nameof(MatcapBlock.color), "_MatcapColor" + suffix, i);
            if (c.lit < 1f) r.Note(F.MatcapUnlit, nameof(MatcapBlock.lit), "_UnlitMatcap" + suffix, i);
            if (blend != 0) r.Note(F.MatcapBlend, nameof(MatcapBlock.blend), "_MatcapBlending" + suffix, i);
            c.mask = Mask(maskName, packed, channel, F.MatcapMask, nameof(MatcapBlock.mask), i);
            if (Int("_MatcapUseRough" + suffix) != 0) c.blurMip = Mathf.Clamp01(Float("_MatcapRough" + suffix, 0f)) * 6f;
            else { c.blurMip = (1f - Middle(m.pbr?.smoothness)) * 6f; r.Note(F.Matcap, nameof(MatcapBlock.blurMip), "_MatcapUseRough" + suffix, i, c.blurMip > 0f ? "average" : null); }
            var normal = s.GetTexture(normalName, TexRole.Normal, UvBase.Raw, true);
            if (Has(normal))
            {
                c.customNormal = new NormalLayer { map = normal, scale = Float(normalName + "Str", 1f) };
                r.Note(F.MatcapCustomNormal, null, normalName, i);
            }
            m.matcaps.Add(c);
        }

        static float Middle(ScalarInput v) => v == null ? 0.5f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset);

        /// <summary>smoothstep(edge, 1 − edge, pow(1 − N·V, (1 − width)·10)), blended by _RimBlending, lit by lerp(brightness, 1, _UnlitRim).</summary>
        void Rim()
        {
            if (Int("_RimLighting") == 0) return;
            var rim = new RimBlock
            {
                color = s.GetColor("_RimCol", ColorValue.White, out _), strength = Mathf.Clamp01(Float("_RimStr", 1f)),
                power = Mathf.Max((1f - Float("_RimWidth", 0.5f)) * 10f, 1e-4f), curve = EdgeCurve.Smoothstep, lit = 1f - Mathf.Clamp01(Float("_UnlitRim", 1f)), order = LightOrder.AfterLighting
            };
            float edge = Mathf.Clamp(Float("_RimEdge", 0f), 0f, 0.499f);
            rim.min = edge; rim.max = 1f - edge;
            int blend = Int("_RimBlending");
            rim.blend = MochieUberRead.BlendOf(blend);
            r.Note(F.Rim, nameof(RimBlock.color), "_RimCol");
            r.Note(F.Rim, nameof(RimBlock.power), "_RimWidth");
            r.Note(F.RimEdge, nameof(RimBlock.min), "_RimEdge");
            if (rim.lit < 1f) r.Note(F.RimUnlit, nameof(RimBlock.lit), "_UnlitRim");
            if (blend != 0) r.Note(rim.blend == BlendKind.Multiply ? F.RimShade : F.Rim, nameof(RimBlock.blend), "_RimBlending", code: blend == 3 || blend == 6 ? "blendClose" : null);
            var map = s.GetTexture("_RimTex", TexRole.Color, UvBase.Raw, true);
            if (Has(map))
            {
                var scroll = s.GetVector("_RimScroll", Vector4.zero);
                map.transform.scroll = new Vector2(scroll.x, scroll.y);
                rim.map = map;
                r.Note(F.Rim, nameof(RimBlock.map), "_RimTex");
            }
            rim.mask = Mask("_RimMask", 2, 0, F.RimMask, nameof(RimBlock.mask));
            m.rims.Add(rim);
            Feature("environmentRim", "_EnvironmentRim", Int("_EnvironmentRim") != 0);
        }

        /// <summary>Two emissions with their own UV, blended by _EmissBlending; the mask and the pulse go for both.</summary>
        void Emission()
        {
            bool on = Int("_EmissionToggle") != 0;
            if (on) Emissions();
            // When neither gives light: the first that somebody has set up, or just the first when it is on. One that multiplies never gives any.
            var slots = new[] { "", "2" }.Where(k => MochieUberRead.BlendOf(Int("_EmissBlending" + k)) != BlendKind.Multiply).ToList();
            foreach (string k in slots) r.Dark(on ? (bool?)null : true, "_EmissionColor" + k, () => One(k, true), "_EmissionToggle");
            if (on && slots.Count > 0) r.Dark(false, "_EmissionColor" + slots[0], () => One(slots[0], true), "_EmissionToggle");
        }

        void Emissions()
        {
            var mask = Mask("_EmissMask", 3, 0, F.EmissionMask, nameof(EmissionBlock.mask));
            BlinkBlock blink = null;
            if (Int("_PulseToggle") != 0)
            {
                int wave = Int("_PulseWaveform");
                float amount = Mathf.Clamp01(Float("_PulseStr", 0.5f)), speed = Float("_PulseSpeed", 1f);
                // Sine: .5(cos(2πt) + 1) = .5 sin(2π(t + ¼)) + .5. Square: on in the first half of each second.
                if (amount > 0f && speed != 0f) blink = new BlinkBlock { wave = wave == 1 ? BlinkWave.Square : BlinkWave.Sine, min = 1f - amount, max = 1f, frequency = Mathf.Abs(speed), phase = wave == 1 ? 0f : 0.25f };
                if (blink != null) r.Note(F.EmissionBlink, null, "_PulseWaveform", 0, wave >= 2 ? "pulseWave" : null);
                if (s.GetTexture("_PulseMask", TexRole.Data, UvBase.Raw, false)?.texture != null) m.extra.unsupported.Add(new FeatureNote { id = "pulseMask", property = "_PulseMask" });
            }
            foreach (string k in new[] { "", "2" }) One(k, false, mask, blink);
            Feature("lightReactive", "_ReactToggle", Int("_ReactToggle") != 0);
        }

        /// <param name="k">What its properties end with.</param>
        /// <param name="dark">Also when it gives no light. It then finds its mask itself.</param>
        void One(string k, bool dark, ScalarInput mask = null, BlinkBlock blink = null)
        {
            var color = s.GetColor("_EmissionColor" + k, ColorValue.Black, out _);
            float strength = Mathf.Max(0f, Float("_EmissIntensity" + k, 1f));
            if (dark) mask = Mask("_EmissMask", 3, 0, F.EmissionMask, nameof(EmissionBlock.mask));
            else
            {
                color *= strength; strength = 1f;
                if (color.IsBlack) return;
            }
            int i = m.emissions.Count, blend = Int("_EmissBlending" + k);
            var e = new EmissionBlock { color = color, strength = strength, mask = mask, blink = blink, fadeWithAlpha = _blend != 5, gi = s.GlobalIllumination, blend = blend == 1 ? BlendKind.Normal : MochieUberRead.BlendOf(blend), useMapAlpha = blend == 1 };
            r.Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor" + k, i);
            if (blend != 0) r.Note(F.Emission, nameof(EmissionBlock.blend), "_EmissBlending" + k, i, blend == 3 || blend == 6 ? "blendClose" : null);
            var map = s.GetTexture("_EmissionMap" + k, TexRole.Color, UvBase.Raw, true);
            if (Has(map))
            {
                map.uv = MochieRead.UvSet(Mathf.Clamp(Int("_EmissUVSet" + k), 0, 2));
                var scroll = s.GetVector("_EmissScroll" + k, Vector4.zero);
                float spin = Float("_EmissRotSpeed" + k, 0f);
                if (k == "2")
                {
                    // (uv + offset) × tiling, and the scroll is frac(t · scroll · .1) × tiling.
                    var t = map.transform;
                    t.offset = Vector2.Scale(t.offset, t.tiling);
                    map.transform.scroll = Vector2.Scale(new Vector2(scroll.x, scroll.y) * 0.1f, t.tiling);
                }
                else map.transform.scroll = new Vector2(scroll.x, scroll.y);
                if (spin != 0f) { map.transform.rotationSpeed = -spin; map.transform.pivot = new Vector2(0.5f, 0.5f); map.transform.order = UvOrder.TileThenRotate; }
                e.map = map;
                r.Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap" + k, i);
                if (map.uv != UvSource.Uv0) r.Note(F.TexUvSet, null, "_EmissUVSet" + k, i);
            }
            m.emissions.Add(e);
        }

        /// <summary>The normal pushed out by _OutlineThicc × .01 × _OutlineMult × mask in object space; drawn with _OutlineCol × _OutlineTex, the base color and the light switched on or off.</summary>
        void Outline()
        {
            float width = Float("_OutlineThicc", 0.1f) * 0.01f * Float("_OutlineMult", 1f);
            if (width <= 0f) return;
            var o = m.outline = new OutlineBlock { width = width, space = OutlineSpace.Object };
            r.Note(F.Outline, nameof(OutlineBlock.width), "_OutlineThicc");
            if (Int("_MaskingToggle") != 0)
            {
                bool separate = Int("_MaskingMode") == 0, own = separate && Int("_EnableMaskTransform") == 1;
                var tex = s.GetTexture(separate ? "_OutlineMask" : "_PackedMask3", TexRole.Data, UvBase.Raw, own);
                if (Has(tex)) { o.mask = ScalarInput.From(tex, separate ? 0 : 3); r.Note(F.OutlineMask, nameof(OutlineBlock.mask), tex.sourceProperty); }
            }
            if (Int("_UseVertexColor") != 0) { o.vertexWidth = VertexChannel.R; r.Note(F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_UseVertexColor", code: "vertexStrength"); }
            o.color = s.GetColor("_OutlineCol", new ColorValue(0.75f, 0.75f, 0.75f), out _);
            r.Note(F.Outline, nameof(OutlineBlock.color), "_OutlineCol");
            var map = s.GetTexture("_OutlineTex", TexRole.Color, UvBase.Raw, true);
            if (Has(map))
            {
                var scroll = s.GetVector("_OutlineScroll", Vector4.zero);
                map.transform.scroll = new Vector2(scroll.x, scroll.y);
                o.map = map;
                r.Note(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTex");
            }
            o.albedoTint = Int("_ApplyAlbedoTint") != 0 ? 1f : 0f;
            o.lit = Int("_ApplyOutlineLighting") != 0 ? 1f : 0f;
            r.Note(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_ApplyAlbedoTint");
            r.Note(F.OutlineUnlit, nameof(OutlineBlock.lit), "_ApplyOutlineLighting");
            Feature("outlineFade", "_OutlineRange", Float("_OutlineRange", 0f) > 0f);
            if (Int("_StencilToggle") != 0)
            {
                o.stencil = new StencilBlock { reference = Int("_OutlineStencilRef", 1), compare = (CompareFunction)Int("_OutlineStencilCompare", 8), pass = (StencilOp)Int("_OutlineStencilPass") };
                r.Note(F.SurfaceStencil, nameof(OutlineBlock.stencil), "_StencilToggle");
            }
            if (m.surface.mode == SurfaceMode.Transparent) r.Warn("outlineHidden", "_BlendMode");
        }

        // ── The rest ──

        void Rest()
        {
            if (s.Has("_LightVolumesToggle")) m.extra.lightVolumes = Int("_LightVolumesToggle", 1) != 0;
            m.extra.vrcFallback = s.GetTag("VRCFallback");
            if (m.extra.vrcFallback != null) r.Note(F.VrcFallback, null, "_VRCFallback");
            if (Int("_Refraction") != 0 && _render == 1)
            {
                m.refraction = new RefractionBlock { color = s.GetColor("_RefractionTint", ColorValue.White, out _), ior = Float("_RefractionIOR", 1.3f), blur = Int("_RefractionBlur") != 0 ? Mathf.Clamp01(Float("_RefractionBlurStrength", 0f)) : 0f };
                r.Note(F.Refraction, null, "_Refraction", code: "refractionClose");
            }
            if (_render == 1 && Int("_SpecularToggle") != 0 && Int("_Specular") == 3) ToonSpec();
            Feature("audioLink", "_AudioLinkToggle", Int("_AudioLinkToggle") != 0);
            Feature("dissolve", "_BCDissolveToggle", Int("_BCDissolveToggle") != 0);
            Feature("flipbook", "_EnableSpritesheet", Int("_EnableSpritesheet") != 0 || Int("_EnableSpritesheet1") != 0);
            Feature("distortion", "_DistortionToggle", Int("_DistortionToggle") != 0);
            Feature("vertexMotion", "_VertexManipulationToggle", Int("_VertexManipulationToggle") != 0);
            Feature("iridescence", "_Iridescence", Int("_Iridescence") != 0);
            Feature("nearCamera", "_NearClipToggle", Int("_NearClipToggle") != 0);
            Feature("cubemapOverlay", "_CubeMode", Int("_CubeMode") != 0);
            Feature("disneyDiffuse", "_DisneyDiffuse", Float("_DisneyDiffuse", 0f) > 0f);
        }

        /// <summary>pow(N·H, 1/roughness) through a border at _SpecBorder, _SpecBlur wide.</summary>
        void ToonSpec()
        {
            float border = Float("_SpecBorder", 0.5f), blur = Float("_SpecBlur", 0f);
            float rough = Int("_SpecUseRough") != 0 ? Float("_SpecRough", 0.5f) : 1f - Middle(m.pbr?.smoothness);
            m.toonSpec = new ToonSpecBlock
            {
                color = s.GetColor("_SpecCol", ColorValue.White, out _), strength = Mathf.Clamp01(Float("_SpecStr", 1f)), min = Mathf.Clamp01(border - blur * 0.5f), max = Mathf.Clamp01(border + blur * 0.5f),
                smoothness = ScalarInput.Const(Mathf.Clamp01(1f - Mathf.Sqrt(Mathf.Max(rough, 0f)))), mask = Mask("_SpecularMask", 0, 1, F.ToonSpec, nameof(ToonSpecBlock.mask))
            };
            r.Note(F.ToonSpec, null, "_Specular", code: "highlightClose");
        }
    }

    internal static class MochieUberRead
    {
        /// <summary>BlendColors of Mochie: 0 Add, 1 Subtract (Alpha for emission), 2 Multiply, 3 Multiply ×2, 4 Overlay, 5 Screen, 6 Lerp.</summary>
        public static BlendKind BlendOf(int blend) => blend switch
        {
            1 => BlendKind.Subtract, 2 => BlendKind.Multiply, 3 => BlendKind.Multiply, 4 => BlendKind.Overlay, 5 => BlendKind.Screen, 6 => BlendKind.Normal, _ => BlendKind.Add
        };

        public static int BlendNumber(BlendKind blend) => blend switch
        {
            BlendKind.Subtract => 1, BlendKind.Multiply => 2, BlendKind.Overlay => 4, BlendKind.Screen => 5, BlendKind.Normal => 6, _ => 0
        };
    }
}
