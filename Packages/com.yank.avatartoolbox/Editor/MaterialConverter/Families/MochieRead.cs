using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Mochie Standard (and Standard Mobile, the old Standard) → model (q9 §4.1–4.3; StandardInput.cginc).
    /// Not in the model: the colour filters of detail, emission and the whole image, detail metallic, roughness and occlusion, the parallax mask, triplanar and stochastic sampling, rain, puddles and wetness,
    /// vertex wind, SSR, mirror reflections, area lights, specular occlusion and the Filament shading model.</summary>
    internal sealed class MochieStandardReader
    {
        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly UnityReader r;
        readonly bool _mobile;
        UvSource _main = UvSource.Uv0;
        bool _premultiplied;

        public MochieStandardReader(IMaterialAccess source, ReadResult result, bool mobile) { s = source; m = result.model; r = new UnityReader(source, result); _mobile = mobile; }

        public void Read()
        {
            Surface();
            Uv();
            Base();
            Filters();
            Normal();
            Detail();
            Pbr();
            Height();
            Emission();
            Rest();
        }

        int Int(string property, int fallback = 0) => s.GetInt(property, fallback);
        float Float(string property, float fallback) => s.GetFloat(property, fallback);

        /// <summary>A texture on the main UV, with the UV set of it.</summary>
        TexInput Main(string property, TexRole role, F field, string member, int index = -1)
        {
            var t = r.Map(property, role, field, member, index);
            if (t != null) t.uv = _main;
            return t;
        }

        // ── Surface ──

        void Surface()
        {
            var sf = m.surface;
            bool clips = s.Keyword("_ALPHATEST_ON"), fade = s.Keyword("_ALPHABLEND_ON");
            _premultiplied = s.Keyword("_ALPHAPREMULTIPLY_ON");
            var src = (BlendMode)Int("_SrcBlend", 1); var dst = (BlendMode)Int("_DstBlend", 0);
            // Without one of the two keywords the shader gives out an alpha of 1.
            bool solid = !fade && !_premultiplied && (src == BlendMode.One || src == BlendMode.SrcAlpha) && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha);
            sf.mode = solid ? clips ? SurfaceMode.Cutout : SurfaceMode.Opaque : MochieRead.ModeOf(src, dst, clips, _premultiplied);
            sf.srcColor = sf.srcAlpha = src; sf.dstColor = sf.dstAlpha = dst;
            Blending.Mark(sf, _premultiplied);
            if (clips) r.Cutoff();
            if (sf.mode != SurfaceMode.Opaque) r.Note(sf.mode == SurfaceMode.Cutout ? F.SurfaceCutout : F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode");
            sf.zWrite = Float("_ZWrite", 1f) >= 0.5f;
            Blending.Coverage(sf, s);
            sf.cull = (CullMode)Int("_Culling", 2);
            if (sf.cull != CullMode.Back) r.Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Culling");
            sf.castShadow = s.PassEnabled("ShadowCaster");
            sf.fog = Int("_UnityFogToggle", 1) != 0;
            // Mochie leaves the normal of back faces as it is unless told otherwise.
            sf.flipBackNormal = Int("_FlipBackfaceNormals") != 0;
            if (sf.cull != CullMode.Back) r.Note(F.SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_FlipBackfaceNormals");

            int menu = Mathf.Clamp(Int("_BlendMode"), 0, 3), drawn = sf.mode == SurfaceMode.Opaque ? 0 : sf.mode == SurfaceMode.Cutout ? 1 : _premultiplied ? 3 : 2;
            if (menu != drawn) r.Warn("modeMismatch", "_BlendMode");
            int standard = sf.mode == SurfaceMode.Opaque ? 2000 : sf.mode == SurfaceMode.Cutout ? 2450 : 3000;
            if (Int("_SSRToggle") == 1 && standard < 3000) standard = 2501;
            r.Queue(s.RenderQueue < 0 ? 0 : s.RenderQueue - standard, "_QueueOffset");
        }

        // ── Main UV and color ──

        void Uv()
        {
            var uv = m.mainUv;
            r.St("_MainTex", out uv.tiling, out uv.offset);
            if (uv.tiling != Vector2.one || uv.offset != Vector2.zero) r.Note(F.MainUvTiling, null, "_MainTex_ST");
            _main = MochieRead.UvSet(Int("_UVMainSet"));
            if (_main != UvSource.Uv0) r.Note(F.TexUvSet, null, "_UVMainSet");
            var scroll = s.GetVector("_UVMainScroll", Vector4.zero);
            uv.scroll = new Vector2(scroll.x, scroll.y);
            if (uv.scroll != Vector2.zero) r.Note(F.MainUvMotion, nameof(UvTransform.scroll), "_UVMainScroll");
            float turn = Float("_UVMainRotation", 0f);
            if (turn == 0f) return;
            // Rotate2DCentered turns the other way round, about the middle, before the ST.
            uv.rotation = -turn; uv.pivot = new Vector2(0.5f, 0.5f); uv.order = UvOrder.RotateThenTile;
            r.Note(F.MainUvTiling, nameof(UvTransform.rotation), "_UVMainRotation");
        }

        void Base()
        {
            var b = m.baseColor;
            r.Base(null, "_Color");
            b.map = Main("_MainTex", TexRole.Color, F.BaseMap, nameof(BaseBlock.map));
            b.ignoreMapAlpha = m.surface.mode == SurfaceMode.Opaque;
            if (Int("_VertexBaseColor") != 0) { b.vertexColor = 1f; r.Note(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_VertexBaseColor"); }
            if (_mobile) return;
            switch (Int("_AlphaSource"))
            {
                case 1:
                    var mask = MochieRead.Own(s, r, "_AlphaMask", TexRole.Data, "_UVAlphaMask");
                    if (mask == null) break;
                    m.alpha = new AlphaBlock { mask = ScalarInput.From(mask, Mathf.Clamp(Int("_AlphaMaskChannel"), 0, 3), Float("_AlphaMaskOpacity", 1f)), combine = AlphaCombine.Replace };
                    m.alpha.mask.sourceProperty = "_AlphaMaskOpacity";
                    r.Note(F.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMask");
                    break;
                case 2:
                    b.vertexAlpha = 1f; b.ignoreMapAlpha = true; b.opacity = 1f;
                    r.Note(F.BaseVertexColor, nameof(BaseBlock.vertexAlpha), "_AlphaSource");
                    break;
            }
        }

        /// <summary>Hue, saturation, contrast and brightness of the main color, in that order.</summary>
        void Filters()
        {
            if (Int("_Filtering") == 0) return;
            var ops = new List<ColorOp>();
            float hue = Float("_Hue", 0f);
            if (hue > 0f && hue < 1f) { ops.Add(new ColorOp { kind = Int("_HueMode") == 1 ? ColorOpKind.HueOklab : ColorOpKind.HueHsv, amount = hue * 360f }); r.Note(F.BaseAdjust, null, "_Hue"); }
            if (Int("_MonoTint") != 0) m.extra.unsupported.Add(new FeatureNote { id = "colorFilter", property = "_MonoTint" });
            float saturation = Float("_Saturation", 1f), contrast = Float("_Contrast", 1f), brightness = Float("_Brightness", 1f);
            if (saturation != 1f) { ops.Add(new ColorOp { kind = ColorOpKind.SaturationLuma, amount = saturation }); r.Note(F.BaseAdjust, null, "_Saturation"); }
            if (contrast != 1f) { ops.Add(new ColorOp { kind = ColorOpKind.Contrast, amount = contrast }); r.Note(F.BaseAdjust, null, "_Contrast", code: "contrastCurve"); }
            if (brightness != 1f) { ops.Add(new ColorOp { kind = ColorOpKind.Brightness, amount = brightness }); r.Note(F.BaseAdjust, null, "_Brightness"); }
            if (ops.Count > 0) m.baseColor.adjust = new AdjustBlock { ops = ops };
            foreach (string part in new[] { "Det", "Emiss", "Post" })
                if (Float("_Hue" + part, 0f) != 0f || Float("_Saturation" + part, 1f) != 1f || Float("_Contrast" + part, 1f) != 1f || Float("_Brightness" + part, 1f) != 1f)
                    m.extra.unsupported.Add(new FeatureNote { id = "colorFilter", property = "_Hue" + part });
        }

        void Normal()
        {
            var map = Main("_NormalMap", TexRole.Normal, F.NormalMap, nameof(NormalLayer.map));
            if (map == null) return;
            r.Normals().first = new NormalLayer { map = map, scale = r.Number("_NormalStrength", 1f, F.NormalMap, nameof(NormalLayer.scale)) };
        }

        /// <summary>All detail textures are sampled with the ST, UV set and motion of _DetailMainTex; the mask has its own.</summary>
        void Detail()
        {
            var color = s.GetTexture("_DetailMainTex", TexRole.Color, UvBase.Raw, true);
            var bumps = s.GetTexture("_DetailNormalMap", TexRole.Normal, UvBase.Raw, true);
            if (color == null && bumps == null) return;
            var place = MochieRead.Own(s, r, "_DetailMainTex", TexRole.Color, "_UVDetail");
            foreach (var t in new[] { color, bumps }) if (t != null && place != null) { t.uv = place.uv; t.transform = place.transform.Clone(); }
            if (place == null && bumps != null) { r.St("_DetailMainTex", out bumps.transform.tiling, out bumps.transform.offset); bumps.uv = MochieRead.UvSet(Int("_UVDetailSet")); }
            var maskTex = MochieRead.Own(s, r, "_DetailMask", TexRole.Data, "_UVDetailMask");
            var mask = maskTex == null ? null : ScalarInput.From(maskTex, Mathf.Clamp(Int("_DetailMaskChannel"), 0, 3));

            if (color != null && !color.IsMissing)
            {
                int blend = Int("_DetailMainTexBlend", 2);
                // _DetailMaskMode 1 puts the detail in place of the color.
                bool replace = Float("_DetailMaskMode", 0f) != 0f;
                m.detail = new DetailBlock { albedo = color, mode = replace ? DetailMode.AlphaBlend : MochieRead.DetailOf(blend), strength = r.Number("_DetailMainTexStrength", 1f, F.DetailAlbedo, nameof(DetailBlock.strength)), mask = mask };
                r.Note(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailMainTex", code: blend == 6 || replace ? "blendClose" : null);
                if (mask != null) r.Note(F.DetailAlbedo, nameof(DetailBlock.mask), "_DetailMask");
                var tint = s.GetColor("_DetailColor", ColorValue.White, out float alpha);
                if (!tint.Equals(ColorValue.White) || alpha != 1f) m.extra.unsupported.Add(new FeatureNote { id = "detailTint", property = "_DetailColor" });
            }
            if (bumps != null && !bumps.IsMissing)
            {
                var block = r.Normals();
                // UnpackScaleNormal(map, strength × mask): the mask scales the strength.
                block.second = new NormalLayer { map = bumps, scale = r.Number("_DetailNormalStrength", 1f, F.NormalSecond, nameof(NormalLayer.scale)), mask = mask };
                block.secondBlend = NormalBlend.Whiteout;
                block.secondMaskLerp = false;
                r.Note(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
            }
            foreach (string p in new[] { "_DetailMetallicMap", "_DetailRoughnessMap", "_DetailOcclusionMap", "_DetailPackedMap" })
                if (s.GetTexture(p, TexRole.Data, UvBase.Raw, false)?.texture != null) m.extra.unsupported.Add(new FeatureNote { id = "detailPbr", property = p });
        }

        // ── Metallic, roughness, occlusion ──

        /// <summary>roughness = |_SmoothnessToggle − value|: with the switch on the textures hold smoothness.</summary>
        ScalarInput Smooth(ScalarInput value, string property)
        {
            bool smooth = Int("_SmoothnessToggle") != 0;
            var v = smooth ? value : new ScalarInput { tex = value.tex, mode = value.mode, weights = value.weights, scale = -value.scale, offset = 1f - value.offset, times = value.times };
            v.sourceProperty = property;
            return v;
        }

        static bool Has(TexInput t) => t != null && !t.IsMissing;

        void Pbr()
        {
            int workflow = Int("_PrimaryWorkflow");
            var pbr = m.pbr = new PbrBlock { fadeWithAlpha = !_premultiplied, reflectance = 0.04f };
            r.Note(F.PbrFadeSplit, nameof(PbrBlock.fadeWithAlpha), "_BlendMode");
            if (workflow == 1)
            {
                var packed = Main("_PackedMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic));
                if (Has(packed))
                {
                    int mc = Mathf.Clamp(Int("_MetallicChannel", 2), 0, 3), rc = Mathf.Clamp(Int("_RoughnessChannel", 1), 0, 3), oc = Mathf.Clamp(Int("_OcclusionChannel"), 0, 3);
                    pbr.metallic = ScalarInput.From(packed, mc, Float("_PackedMetallicStrength", 1f));
                    pbr.metallic.sourceProperty = "_PackedMetallicStrength";
                    pbr.smoothness = Smooth(ScalarInput.From(packed, rc, Float("_PackedRoughnessStrength", 1f)), "_PackedRoughnessStrength");
                    float ao = Float("_PackedOcclusionStrength", 1f);
                    if (ao != 0f) { m.occlusion = ScalarInput.From(packed, oc, ao, 1f - ao); m.occlusion.sourceProperty = "_PackedOcclusionStrength"; r.Note(F.Occlusion, nameof(ScalarInput.scale), "_PackedOcclusionStrength"); }
                    r.Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_PackedRoughnessStrength");
                }
                else { pbr.metallic = ScalarInput.Const(0f); pbr.smoothness = Smooth(ScalarInput.Const(0f), "_PackedRoughnessStrength"); }
            }
            else if (workflow == 2)
            {
                pbr.workflow = PbrWorkflow.Specular;
                var map = Main("_SpecGlossMap", TexRole.Color, F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap));
                if (Has(map)) { pbr.specularMap = map; pbr.specular = r.Color("_SpecTint", ColorValue.White, F.PbrSpecularWorkflow, nameof(PbrBlock.specular)); }
                else pbr.specular = r.Color("_SpecCol", ColorValue.Gray(Mathf.GammaToLinearSpace(0.2f)), F.PbrSpecularWorkflow, nameof(PbrBlock.specular));
                float k = r.Number("_RoughnessStrength", 1f, F.PbrSmoothness, nameof(PbrBlock.smoothness));
                if (Int("_SmoothnessSource") != 0) pbr.smoothness = Smooth(Has(map) ? ScalarInput.From(map, 3, k) : ScalarInput.Const(k), "_RoughnessStrength");
                else pbr.smoothness = Smooth(Rough(k), "_RoughnessStrength");
                Occlusion();
            }
            else
            {
                var metal = Main("_MetallicMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic));
                float km = r.Number("_MetallicStrength", 0f, F.PbrMetallic, nameof(PbrBlock.metallic));
                pbr.metallic = Has(metal) ? ScalarInput.From(metal, 1, km) : ScalarInput.Const(km);
                pbr.metallic.sourceProperty = "_MetallicStrength";
                pbr.smoothness = Smooth(Rough(r.Number("_RoughnessStrength", 1f, F.PbrSmoothness, nameof(PbrBlock.smoothness))), "_RoughnessStrength");
                Occlusion();
            }
            pbr.highlight = Int("_SpecularHighlightsToggle", 1) != 0 ? r.Number("_SpecularHighlightStrength", 1f, F.PbrHighlight, nameof(PbrBlock.highlight)) : 0f;
            pbr.environment = Int("_ReflectionsToggle", 1) != 0 ? r.Number("_ReflectionStrength", 1f, F.PbrEnvironment, nameof(PbrBlock.environment)) : 0f;
            pbr.specularAA = Int("_GSAAToggle") != 0;
            if (Int("_Subsurface") != 0)
            {
                var thickness = Main("_ThicknessMap", TexRole.Data, F.PbrSubsurface, nameof(SubsurfaceBlock.thickness));
                pbr.subsurface = new SubsurfaceBlock { color = s.GetColor("_ScatterCol", ColorValue.White, out _), strength = ScalarInput.Const(Mathf.Clamp01(Float("_ScatterIntensity", 1f))), thickness = Has(thickness) ? ScalarInput.From(thickness, 0) : null };
                r.Note(F.PbrSubsurface, null, "_Subsurface", code: "subsurfaceClose");
            }
        }

        ScalarInput Rough(float k)
        {
            var map = Main("_RoughnessMap", TexRole.Data, F.PbrSmoothness, nameof(PbrBlock.smoothness));
            return Has(map) ? ScalarInput.From(map, 1, k) : ScalarInput.Const(k);
        }

        void Occlusion()
        {
            var map = Main("_OcclusionMap", TexRole.Data, F.Occlusion, null);
            if (!Has(map)) return;
            float k = r.Number("_OcclusionStrength", 1f, F.Occlusion, nameof(ScalarInput.scale));
            m.occlusion = ScalarInput.From(map, 1, k, 1f - k);
            m.occlusion.sourceProperty = "_OcclusionStrength";
        }

        /// <summary>Traced in steps, from a surface whose middle only comes close (POM with an offset).</summary>
        void Height()
        {
            ScalarInput map = null;
            if (Int("_PrimaryWorkflow") == 1)
            {
                if (Int("_PackedHeight") != 0 && Main("_PackedMap", TexRole.Data, F.Height, nameof(HeightBlock.map)) is TexInput p && Has(p)) map = ScalarInput.From(p, Mathf.Clamp(Int("_HeightChannel", 3), 0, 3));
            }
            else if (Main("_HeightMap", TexRole.Data, F.Height, nameof(HeightBlock.map)) is TexInput h && Has(h)) map = ScalarInput.From(h, 1);
            if (map == null) return;
            m.height = new HeightBlock { map = map, amplitude = Float("_HeightStrength", 0.02f), steepParallax = true };
            r.Note(F.Height, nameof(HeightBlock.amplitude), "_HeightStrength", code: "heightClose");
            if (s.GetTexture("_HeightMask", TexRole.Data, UvBase.Raw, false)?.texture != null) m.extra.unsupported.Add(new FeatureNote { id = "heightMask", property = "_HeightMask" });
        }

        // ── Emission ──

        /// <summary>texture × pow(_EmissionColor, 2.2) × _EmissionStrength × mask × pulse, on its own UV. It is on by the GI flags, as the next edit sets the keyword.</summary>
        void Emission()
        {
            var color = s.GetColor("_EmissionColor", ColorValue.Black, out _, ValueEncoding.Pow22);
            float strength = Mathf.Max(0f, Float("_EmissionStrength", 1f));
            bool on = MochieRead.Emits(s, color), drawn = s.Keyword("_EMISSION_ON");
            if (drawn != on) r.Warn("keywordMismatch", "_EmissionColor", "_EMISSION_ON");
            if (on && !(color * strength).IsBlack) Emission(color * strength, 1f);
            // A black one can be lit as long as it is drawn, whatever the next edit does.
            else r.Dark(!on && !(drawn && color.IsBlack), "_EmissionColor", () => Emission(color, strength));
        }

        void Emission(ColorValue color, float strength)
        {
            var e = new EmissionBlock { color = color, strength = strength, fadeWithAlpha = !_premultiplied, gi = s.GlobalIllumination };
            r.Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", 0);
            r.Note(F.Emission, nameof(EmissionBlock.strength), "_EmissionStrength", 0);
            e.map = MochieRead.Own(s, r, "_EmissionMap", TexRole.Color, "_UVEmission");
            if (e.map != null) r.Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap", 0);
            if (!_mobile)
            {
                var mask = MochieRead.Own(s, r, "_EmissionMask", TexRole.Data, "_UVEmissionMask");
                if (mask != null) { e.mask = ScalarInput.From(mask, Mathf.Clamp(Int("_EmissionMaskChannel"), 0, 3)); r.Note(F.EmissionMask, nameof(EmissionBlock.mask), "_EmissionMask", 0); }
                e.blink = MochieRead.Pulse(Int("_EmissionPulseWave"), Float("_EmissionPulseSpeed", 1f), Float("_EmissionPulseStrength", 1f), out bool close);
                if (e.blink != null) r.Note(F.EmissionBlink, null, "_EmissionPulseWave", 0, close ? "pulseWave" : null);
                if (Int("_AudioLinkEmission") > 0) m.extra.unsupported.Add(new FeatureNote { id = "audioLink", property = "_AudioLinkEmission" });
            }
            m.emissions.Add(e);
        }

        // ── The rest ──

        void Rest()
        {
            m.lighting.model = LightingModel.Lambert;
            if (s.Has("_LightVolumesToggle")) m.extra.lightVolumes = Int("_LightVolumesToggle") != 0;
            if (s.Has("_LTCGI")) m.extra.ltcgi = Int("_LTCGI") != 0;
            m.extra.vrcFallback = s.GetTag("VRCFallback");
            void Feature(string id, string property, bool on) { if (on && s.Has(property)) m.extra.unsupported.Add(new FeatureNote { id = id, property = property }); }
            int sampling = Int("_PrimarySampleMode");
            Feature("sampling", "_PrimarySampleMode", sampling != 0);
            Feature("weather", "_RainToggle", Int("_RainToggle") != 0);
            Feature("weather", "_PuddleToggle", Int("_PuddleToggle") != 0);
            Feature("weather", "_WetnessToggle", Int("_WetnessToggle") != 0);
            Feature("vertexMotion", "_VertexManipulationToggle", Int("_VertexManipulationToggle") != 0);
            Feature("ssr", "_SSRToggle", Int("_SSRToggle") != 0);
            Feature("mirror", "_MirrorReflectionsToggle", Int("_MirrorReflectionsToggle") != 0);
            Feature("areaLit", "_AreaLitToggle", Int("_AreaLitToggle") != 0);
            Feature("specularOcclusion", "_SpecularOcclusionToggle", Int("_SpecularOcclusionToggle") != 0);
            Feature("filament", "_ShadingModel", Int("_ShadingModel") != 0);
        }
    }

    /// <summary>What the Mochie readers share.</summary>
    internal static class MochieRead
    {
        /// <summary>_UV…Set: 0–4 are UV sets, 5 world and 6 local planar.</summary>
        public static UvSource UvSet(int set) => set switch { 0 => UvSource.Uv0, 1 => UvSource.Uv1, 2 => UvSource.Uv2, 3 => UvSource.Uv3, 5 => UvSource.World, 6 => UvSource.Object, _ => UvSource.Other };

        /// <summary>Whether Mochie's inspector keeps _EMISSION_ON: by the GI flags, and off for a black one that is baked (MaterialEditor.FixupEmissiveFlag).</summary>
        public static bool Emits(IMaterialAccess s, ColorValue color)
        {
            var flags = s.GlobalIllumination;
            return flags != MaterialGlobalIlluminationFlags.EmissiveIsBlack && !((flags & MochieState.BakedEmission) != 0 && color.IsBlack);
        }

        /// <summary>A texture of Mochie Standard with its own ST, UV set, scroll and rotation (prefix _UVEmission and the like).</summary>
        public static TexInput Own(IMaterialAccess s, UnityReader r, string property, TexRole role, string prefix)
        {
            var t = s.GetTexture(property, role, UvBase.Raw, true);
            if (t == null) return null;
            int set = s.GetInt(prefix + "Set", 0);
            t.uv = UvSet(set);
            if (set != 0) r.Note(ModelField.TexUvSet, null, prefix + "Set");
            if (t.transform.tiling != Vector2.one || t.transform.offset != Vector2.zero) r.Note(ModelField.TexOwnTiling, null, property + "_ST");
            var scroll = s.GetVector(prefix + "Scroll", Vector4.zero);
            t.transform.scroll = new Vector2(scroll.x, scroll.y);
            float turn = s.GetFloat(prefix + "Rotation", 0f);
            if (turn != 0f) { t.transform.rotation = -turn; t.transform.pivot = new Vector2(0.5f, 0.5f); t.transform.order = UvOrder.RotateThenTile; }
            return t;
        }

        /// <summary>BlendColorsAlpha of Mochie: 0 Add, 1 Alpha, 2 Mul, 3 Mul ×2, 4 Overlay, 5 Screen, 6 Lerp.</summary>
        public static DetailMode DetailOf(int blend) => blend switch
        {
            0 => DetailMode.Add, 2 => DetailMode.Multiply, 3 => DetailMode.X2Srgb, 4 => DetailMode.Overlay, 5 => DetailMode.Screen, _ => DetailMode.AlphaBlend
        };

        public static int DetailNumber(DetailMode mode) => mode switch
        {
            DetailMode.Add => 0, DetailMode.AlphaBlend => 1, DetailMode.Multiply => 2, DetailMode.Overlay => 4, DetailMode.Screen => 5, _ => 3
        };

        /// <param name="multiplied">The shader itself multiplies the color by alpha.</param>
        public static SurfaceMode ModeOf(BlendMode src, BlendMode dst, bool clips, bool multiplied)
        {
            if (src == BlendMode.One && dst == BlendMode.Zero) return clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
            if (src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Transparent;
            if (src == BlendMode.One && dst == BlendMode.OneMinusSrcAlpha) return multiplied ? SurfaceMode.Transparent : SurfaceMode.PremultipliedTexture;
            if ((src == BlendMode.SrcAlpha || src == BlendMode.One) && dst == BlendMode.One) return SurfaceMode.Additive;
            return SurfaceMode.Custom;
        }

        /// <summary>GetWave of Mochie Standard: lerp(1, wave, amount). Sine is .5(sin(t·speed) + 1), Square its rounding; triangle and saw become a sine (close = true).</summary>
        public static BlinkBlock Pulse(int wave, float speed, float amount, out bool close)
        {
            close = wave >= 3;
            if (wave <= 0 || amount == 0f || speed == 0f) { close = false; return null; }
            return new BlinkBlock { wave = wave == 2 ? BlinkWave.Square : BlinkWave.Sine, min = Mathf.Max(0f, 1f - amount), max = 1f, frequency = Mathf.Abs(speed) / (2f * Mathf.PI) };
        }
    }

    /// <summary>The Mochie shaders that are only read: Glass, Particles, LED Screen and Water (q9 §4.10). Only what the model can hold; the rest is listed.</summary>
    internal sealed class MochieOtherReader
    {
        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly UnityReader r;

        public MochieOtherReader(IMaterialAccess source, ReadResult result) { s = source; m = result.model; r = new UnityReader(source, result); }

        int Int(string property, int fallback = 0) => s.GetInt(property, fallback);
        float Float(string property, float fallback) => s.GetFloat(property, fallback);

        void Queue(int standard) => r.Queue(s.RenderQueue < 0 ? 0 : s.RenderQueue - standard, "_QueueOffset");

        void Cull()
        {
            m.surface.cull = (CullMode)Int("_Culling", 2);
            if (m.surface.cull != CullMode.Back) r.Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Culling");
            m.surface.castShadow = s.PassEnabled("ShadowCaster");
            Blending.Coverage(m.surface, s, known: false);
        }

        /// <summary>Base color × tint over the background × grab tint: transparent, refracting. Roughness and metallic each a texture times a number.</summary>
        public void Glass(bool twoPass)
        {
            var sf = m.surface;
            int blend = Mathf.Clamp(Int("_BlendMode"), 0, 2);
            sf.mode = blend == 2 ? SurfaceMode.Opaque : SurfaceMode.Transparent;
            sf.srcColor = sf.srcAlpha = blend == 2 ? BlendMode.One : BlendMode.SrcAlpha; sf.dstColor = sf.dstAlpha = blend == 2 ? BlendMode.Zero : BlendMode.OneMinusSrcAlpha;
            sf.zWrite = blend == 2;
            if (twoPass) sf.depthPrepass = true;
            if (blend != 2) r.Note(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode", code: "blendClose");
            Cull();
            Queue(blend == 2 ? 2000 : 3000);

            var b = m.baseColor;
            r.Base("_MainTex", "_BaseColorTint");
            b.ignoreMapAlpha = false;
            var normal = r.Map("_NormalMap", TexRole.Normal, F.NormalMap, nameof(NormalLayer.map));
            if (normal != null) r.Normals().first = new NormalLayer { map = normal, scale = r.Number("_NormalStrength", 1f, F.NormalMap, nameof(NormalLayer.scale)) };

            var pbr = m.pbr = new PbrBlock();
            if (Int("_Workflow") == 1 && r.Map("_PackedMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic)) is TexInput p)
            {
                pbr.metallic = ScalarInput.From(p, Mathf.Clamp(Int("_MetallicChannel", 2), 0, 3), Float("_PackedMetallicStrength", 1f));
                pbr.smoothness = ScalarInput.From(p, Mathf.Clamp(Int("_RoughnessChannel", 1), 0, 3), -Float("_PackedRoughnessStrength", 1f), 1f);
                float ao = Float("_PackedOcclusionStrength", 1f);
                if (ao != 0f) m.occlusion = ScalarInput.From(p, Mathf.Clamp(Int("_OcclusionChannel"), 0, 3), ao, 1f - ao);
            }
            else
            {
                var metal = r.Map("_MetallicMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic));
                float km = r.Number("_Metallic", 0f, F.PbrMetallic, nameof(PbrBlock.metallic)), kr = r.Number("_Roughness", 0f, F.PbrSmoothness, nameof(PbrBlock.smoothness));
                pbr.metallic = metal != null ? ScalarInput.From(metal, 0, km) : ScalarInput.Const(km);
                var rough = r.Map("_RoughnessMap", TexRole.Data, F.PbrSmoothness, nameof(PbrBlock.smoothness));
                pbr.smoothness = rough != null ? ScalarInput.From(rough, 0, -kr, 1f) : ScalarInput.Const(1f - kr);
                var occlusion = r.Map("_OcclusionMap", TexRole.Data, F.Occlusion, null);
                float ko = Float("_Occlusion", 1f);
                if (occlusion != null && ko != 0f) m.occlusion = ScalarInput.From(occlusion, 1, ko, 1f - ko);
            }
            pbr.highlight = Int("_SpecularToggle", 1) != 0 ? r.Number("_SpecularStrength", 1f, F.PbrHighlight, nameof(PbrBlock.highlight)) : 0f;
            pbr.environment = Int("_ReflectionsToggle", 1) != 0 ? r.Number("_ReflectionStrength", 1f, F.PbrEnvironment, nameof(PbrBlock.environment)) : 0f;
            pbr.specularAA = Int("_GSAAToggle") != 0;
            pbr.fadeWithAlpha = false;
            var tint = s.GetColor("_SpecularityTint", ColorValue.White, out _);
            if (!tint.Equals(ColorValue.White)) { pbr.tint = tint; r.Note(F.PbrHighlight, nameof(PbrBlock.tint), "_SpecularityTint"); }

            if (blend == 0)
            {
                // _Refraction × 0.01 of the normal map, in screen UV.
                m.refraction = new RefractionBlock { strength = Float("_Refraction", 5f) * 0.01f, color = s.GetColor("_GrabpassTint", ColorValue.White, out _), ior = Float("_RefractionIOR", 1.2f), blur = Mathf.Clamp01(Float("_Blur", 1f) * 0.1f) };
                r.Note(F.Refraction, nameof(RefractionBlock.strength), "_Refraction", code: "refractionClose");
                r.Note(F.Refraction, nameof(RefractionBlock.color), "_GrabpassTint");
            }
            m.lighting.model = Int("_LitBaseColor", 1) != 0 ? LightingModel.Lambert : LightingModel.Unlit;
            if (m.lighting.model == LightingModel.Unlit) m.lighting.unlit = 1f;
            Emission(MochieRead.Emits(s, s.GetColor("_EmissionColor", ColorValue.Black, out _)), Float("_EmissionStrength", 1f), true);
            if (Int("_RainToggle") != 0) m.extra.unsupported.Add(new FeatureNote { id = "weather", property = "_RainToggle" });
            m.extra.vrcFallback = s.GetTag("VRCFallback");
        }

        /// <summary>_MainTex × _Color (HDR) × vertex color × _Brightness, unlit unless _LightingToggle says otherwise.</summary>
        public void Particles()
        {
            var sf = m.surface;
            int blend = Mathf.Clamp(Int("_BlendMode", 1), 0, 6);
            sf.mode = blend switch { 0 => SurfaceMode.Transparent, 1 => SurfaceMode.PremultipliedTexture, 2 => SurfaceMode.Additive, 3 => SurfaceMode.SoftAdditive, 4 => SurfaceMode.Multiply, 5 => SurfaceMode.Multiply2x, _ => SurfaceMode.Opaque };
            sf.srcColor = sf.srcAlpha = (BlendMode)Int("_SrcBlend", 1); sf.dstColor = sf.dstAlpha = (BlendMode)Int("_DstBlend", 10);
            if (blend == 6) { sf.srcColor = sf.srcAlpha = BlendMode.One; sf.dstColor = sf.dstAlpha = BlendMode.Zero; }
            Blending.Mark(sf, true);
            if (sf.mode != SurfaceMode.Opaque) r.Note(sf.mode == SurfaceMode.Transparent || sf.mode == SurfaceMode.PremultipliedTexture ? F.SurfaceTransparent : sf.mode == SurfaceMode.Additive || sf.mode == SurfaceMode.SoftAdditive ? F.SurfaceAdditive : F.SurfaceMultiply, nameof(SurfaceBlock.mode), "_BlendMode");
            if (Int("_IsCutout") != 0) { r.Cutoff(); if (sf.mode == SurfaceMode.Opaque) sf.mode = SurfaceMode.Cutout; }
            sf.zWrite = Int("_ZWrite") != 0;
            Cull();
            Queue(sf.mode == SurfaceMode.Opaque ? 2000 : sf.mode == SurfaceMode.Cutout ? 2450 : 3000);

            r.Base("_MainTex", "_Color");
            var b = m.baseColor;
            b.vertexColor = 1f; b.vertexAlpha = 1f;
            r.Note(F.BaseVertexColor, nameof(BaseBlock.vertexColor), null);
            float brightness = Float("_Brightness", 1f), opacity = Float("_Opacity", 1f);
            b.color *= brightness; b.opacity *= opacity;
            var speed = s.GetVector("_MainTexSpeed", Vector4.zero);
            m.mainUv.scroll = new Vector2(speed.x, speed.y);
            if (m.mainUv.scroll != Vector2.zero) r.Note(F.MainUvMotion, nameof(UvTransform.scroll), "_MainTexSpeed");
            int lighting = Int("_LightingToggle");
            m.lighting.model = lighting == 0 ? LightingModel.Unlit : LightingModel.Lambert;
            m.lighting.unlit = lighting == 0 ? 1f : 0f;
            Emission(Int("_Emission") != 0, 1f, true, "_Emission");
            if (s.GetTexture("_SecondTex", TexRole.Color, UvBase.Raw, false)?.texture != null) m.extra.unsupported.Add(new FeatureNote { id = "secondTexture", property = "_SecondTex" });
            foreach (var (id, p) in new[] { ("softParticles", "_Softening"), ("alphaDistance", "_Falloff"), ("colorFilter", "_Filtering"), ("flipbookBlending", "_FlipbookBlending") })
                if (Int(p) != 0) m.extra.unsupported.Add(new FeatureNote { id = id, property = p });
        }

        /// <summary>Only light of its own: _MainTex × _Color × _EmissionIntensity on a black, smooth surface.</summary>
        public void Led()
        {
            var sf = m.surface;
            bool blends = Int("_BlendMode") == 1;
            sf.mode = blends ? SurfaceMode.Transparent : SurfaceMode.Opaque;
            sf.srcColor = sf.srcAlpha = (BlendMode)Int("_SrcBlend", 1); sf.dstColor = sf.dstAlpha = (BlendMode)Int("_DstBlend", 0);
            sf.zWrite = Int("_ZWrite", 1) != 0;
            Cull();
            Queue(blends ? 3000 : 2000);
            m.baseColor.color = ColorValue.Black;
            r.Note(F.BaseColor, nameof(BaseBlock.color), null, code: "emissionGlow");
            var map = s.GetTexture("_MainTex", TexRole.Color, UvBase.Main, false);
            r.St("_MainTex", out m.mainUv.tiling, out m.mainUv.offset);
            var color = s.GetColor("_Color", ColorValue.White, out _);
            float intensity = Mathf.Max(0f, Float("_EmissionIntensity", 1f));
            if ((color * intensity).IsBlack) r.Dark(null, "_Color", () => Glow(color, intensity)); else Glow(color * intensity, 1f);
            void Glow(ColorValue c, float strength)
            {
                m.emissions.Add(new EmissionBlock { color = c, map = map, strength = strength, fadeWithAlpha = true, gi = s.GlobalIllumination });
                r.Note(F.Emission, nameof(EmissionBlock.color), "_Color", 0);
                if (map != null) r.Note(F.Emission, nameof(EmissionBlock.map), "_MainTex", 0);
            }
            var scroll = s.GetVector("_UVScroll", Vector4.zero);
            m.mainUv.scroll = new Vector2(scroll.x, scroll.y);
            var metal = s.GetTexture("_MetallicGlossMap", TexRole.Data, UvBase.Main, false); var rough = s.GetTexture("_SpecGlossMap", TexRole.Data, UvBase.Main, false);
            float km = Float("_Metallic", 0f), kr = Float("_Glossiness", 1f);
            m.pbr = new PbrBlock
            {
                metallic = metal != null ? ScalarInput.From(metal, 0, km) : ScalarInput.Const(km),
                smoothness = rough != null ? ScalarInput.From(rough, 0, -kr, 1f) : ScalarInput.Const(1f - kr),
                highlight = Int("_SpecularHighlightsToggle", 1) != 0 ? Float("_SpecularHighlightStrength", 1f) : 0f,
                environment = Int("_ReflectionsToggle", 1) != 0 ? Float("_ReflectionStrength", 1f) : 0f
            };
            r.Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Glossiness");
            m.extra.unsupported.Add(new FeatureNote { id = "ledPixels", property = "_RGBSubPixelTex" });
            if (Int("_FlipbookMode") != 0) m.extra.unsupported.Add(new FeatureNote { id = "flipbook", property = "_FlipbookMode" });
        }

        /// <summary>Only the surface: base color, the first normal map, roughness, metallic and emission. The waves, flow, foam, depth and the rest are listed.</summary>
        public void Water()
        {
            var sf = m.surface;
            sf.mode = SurfaceMode.Transparent; sf.srcColor = sf.srcAlpha = BlendMode.SrcAlpha; sf.dstColor = sf.dstAlpha = BlendMode.OneMinusSrcAlpha; sf.zWrite = false;
            r.Note(F.SurfaceTransparent, nameof(SurfaceBlock.mode), null, code: "blendClose");
            Cull();
            Queue(3000);
            r.Base("_MainTex", "_Color");
            m.baseColor.opacity *= Float("_Opacity", 1f);
            var normal = s.GetTexture("_NormalMap0", TexRole.Normal, UvBase.Main, false);
            if (normal != null) { r.Normals().first = new NormalLayer { map = normal, scale = Float("_NormalStr0", 0.3f) }; r.Note(F.NormalMap, nameof(NormalLayer.map), "_NormalMap0"); }
            var metal = s.GetTexture("_MetallicMap", TexRole.Data, UvBase.Main, false);
            float km = Float("_Metallic", 0f);
            m.pbr = new PbrBlock { metallic = metal != null ? ScalarInput.From(metal, 0, km) : ScalarInput.Const(km), smoothness = ScalarInput.Const(1f - Float("_Roughness", 0f)), fadeWithAlpha = false };
            r.Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness");
            Emission(Int("_EmissionToggle") != 0, 1f, false, "_EmissionToggle");
            m.extra.unsupported.Add(new FeatureNote { id = "water", property = null });
        }

        /// <param name="toggle">The property that says whether it is on; null = the GI flags do.</param>
        void Emission(bool on, float strength, bool fades, string toggle = null)
        {
            var color = s.GetColor("_EmissionColor", ColorValue.Black, out _, s.Has("_EmissionStrength") && s.Has("_GrabpassTint") ? ValueEncoding.Pow22 : ValueEncoding.Auto);
            if (on && !(color * strength).IsBlack) Add(color * strength, 1f); else r.Dark(!on, "_EmissionColor", () => Add(color, Mathf.Max(0f, strength)), toggle);

            void Add(ColorValue c, float k)
            {
                var map = s.GetTexture("_EmissionMap", TexRole.Color, UvBase.Main, false);
                m.emissions.Add(new EmissionBlock { color = c, map = map, strength = k, fadeWithAlpha = fades, gi = s.GlobalIllumination });
                r.Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", 0);
                if (map != null) r.Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap", 0);
            }
        }
    }
}
