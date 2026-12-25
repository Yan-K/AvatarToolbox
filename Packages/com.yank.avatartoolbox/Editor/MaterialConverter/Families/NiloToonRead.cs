using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>NiloToon_Character → model (q7 §5, §9). The mode is the one that is drawn; a feature is on when its keyword is (the Float only where there is none).
    /// Not in the model: back face tint, the Z offset, the shadow color of the light-to-shadow band, skin areas, the 2D hair shadow, light that tints emission, and what the character component and the Volume set.</summary>
    internal sealed class NiloToonReader
    {
        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly ReadResult _result;
        readonly Dictionary<string, bool> _on = new Dictionary<string, bool>();
        bool _face;
        float _receive = 1f;

        public NiloToonReader(IMaterialAccess source, ReadResult result) { s = source; _result = result; m = result.model; }

        public void Read()
        {
            Switches();
            Surface();
            Uv();
            Base();
            Alpha();
            Normal();
            Detail();
            Height();
            Light();
            Shade();
            Shine();
            Matcaps();
            Rim();
            Emission();
            Outline();
            Rest();
        }

        // ── Values ──

        void Note(F field, string member, string property, int index = -1, string code = null) => _result.report.Add(new ReportEntry
        {
            field = field, index = index, member = member, property = property, isDefault = property != null && s.IsDefault(property),
            grade = code == null ? Grade.Exact : Grade.Approx, code = code
        });

        void Warn(string code, string property, params string[] args) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, property = property, code = code, args = args });

        void Unsupported(string id, string property) { if (!m.extra.unsupported.Any(u => u.id == id)) m.extra.unsupported.Add(new FeatureNote { id = id, property = property }); }

        float Number(string property, float fallback, F field, string member, int index = -1) { Note(field, member, property, index); return s.GetFloat(property, fallback); }

        ColorValue Color(string property, ColorValue fallback, out float alpha, F field, string member, int index = -1) { Note(field, member, property, index); return s.GetColor(property, fallback, out alpha); }

        bool On(string property) => _on.TryGetValue(property, out bool on) ? on : s.GetFloat(property, 0f) != 0f;

        static UvSource UvOf(int index) => index == 1 ? UvSource.Uv1 : index == 2 ? UvSource.Uv2 : index == 3 ? UvSource.Uv3 : index == 4 ? UvSource.MatCap : index == 5 ? UvSource.Other : index == 6 ? UvSource.Screen : UvSource.Uv0;

        /// <summary>The ST of _BaseMap goes on every UV set first (q7 §1 #2); the texture's own does nothing.</summary>
        TexInput Tex(string property, TexRole role, int uvIndex = 0)
        {
            var t = s.GetTexture(property, role, UvBase.Main, false);
            if (t != null) t.uv = UvOf(uvIndex);
            return t;
        }

        /// <summary>A vector that is the texture's own ST, after the main one.</summary>
        void Own(TexInput t, string property)
        {
            var v = s.GetVector(property, new Vector4(1f, 1f, 0f, 0f));
            t.transform.tiling = new Vector2(v.x, v.y); t.transform.offset = new Vector2(v.z, v.w);
            if (!t.transform.IsIdentity) Note(F.TexOwnTiling, null, property);
        }

        /// <summary>The mask group of NiloToon: channel by a vector, then inverted, then remapped (q7 §5).</summary>
        ScalarInput Mask(string texture, string channel, Vector4 fallback, string invert = null, string start = null, string end = null, int uvIndex = 0)
        {
            var t = Tex(texture, TexRole.Data, uvIndex);
            if (t == null) return null;
            var w = channel == null ? fallback : s.GetVector(channel, fallback);
            float lo = start == null ? 0f : s.GetFloat(start, 0f), hi = end == null ? 1f : s.GetFloat(end, 1f);
            float k = Mathf.Abs(hi - lo) < 1e-4f ? 1e4f : 1f / (hi - lo);
            bool flip = invert != null && s.GetFloat(invert, 0f) != 0f;
            return new ScalarInput { tex = t, weights = w, scale = flip ? -k : k, offset = flip ? (1f - lo) * k : -lo * k };
        }

        // ── Switches ──

        /// <summary>Keywords first: reading a property can make Unity validate the material and drop keywords (V1 §11.6). The keyword wins, it is what is drawn.</summary>
        void Switches()
        {
            var keywords = NiloToonState.Switches.Where(x => s.Has(x.property)).Select(x => (x.property, x.keyword, on: s.Keyword(x.keyword))).ToList();
            bool lil = s.Keyword("_SHADOW_MODE_LILTOON");
            foreach (var (property, keyword, on) in keywords)
            {
                _on[property] = on;
                if ((s.GetFloat(property, 0f) != 0f) != on) Warn("keywordMismatch", property, keyword);
            }
            if (s.Has("_ShadowColorMode") && (s.GetInt("_ShadowColorMode", 0) == 1) != lil) Warn("keywordMismatch", "_ShadowColorMode", "_SHADOW_MODE_LILTOON");
            _face = On("_IsFace");
            m.source.isFace = _face;
        }

        // ── Surface ──

        void Surface()
        {
            var sf = m.surface;
            sf.srcColor = (BlendMode)s.GetInt("_SrcBlend", 1); sf.dstColor = (BlendMode)s.GetInt("_DstBlend", 0);
            sf.srcAlpha = (BlendMode)s.GetInt("_SrcBlendAlpha", 1); sf.dstAlpha = (BlendMode)s.GetInt("_DstBlendAlpha", 10);
            sf.colorOp = sf.alphaOp = (BlendOp)s.GetInt("_BlendOp", 0);
            bool premul = s.GetFloat("_PreMultiplyAlphaIntoRGBOutput", 0f) != 0f, clips = On("_AlphaClip");
            sf.mode = ModeOf(sf.srcColor, sf.dstColor, clips, premul);
            Blending.Mark(sf, premul);
            if (clips) sf.cutoff = Mathf.Clamp01(Number("_Cutoff", 0.5f, F.SurfaceCutout, nameof(SurfaceBlock.cutoff)));
            if (sf.mode != SurfaceMode.Opaque && sf.mode != SurfaceMode.Cutout) Note(FieldOf(sf.mode), nameof(SurfaceBlock.mode), "_SurfaceTypePreset");
            sf.zWrite = s.GetFloat("_ZWrite", 1f) != 0f;
            sf.zTest = (CompareFunction)s.GetInt("_ZTest", 4);
            sf.colorMask = (ColorWriteMask)s.GetInt("_ColorMask", 15);
            sf.cull = (CullMode)s.GetInt("_Cull", 2);
            if (sf.cull != CullMode.Back) Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            sf.flipBackNormal = true;
            Blending.Coverage(sf, s, known: false);
            sf.castShadow = s.GetFloat("_AllowRenderURPShadowCasterPass", 1f) != 0f && s.PassEnabled("ShadowCaster");

            int compare = s.GetInt("_StencilComp", 0), reference = s.GetInt("_StencilRef", 0);
            if (compare != 0)
            {
                sf.stencil = new StencilBlock { reference = reference, readMask = 127, writeMask = 127, compare = (CompareFunction)compare, pass = (StencilOp)s.GetInt("_StencilPass", 0) };
                Note(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilComp");
            }

            bool blends = sf.mode != SurfaceMode.Opaque && sf.mode != SurfaceMode.Cutout;
            int queue = s.RenderQueue;
            sf.queueOffset = queue < 0 ? 0 : queue - NiloToonState.Queue(blends ? SurfaceMode.Transparent : sf.mode);
            if (sf.queueOffset != 0) Note(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);

            var back = s.GetColor("_BackFaceBaseMapReplaceColor", ColorValue.Black, out float amount);
            if (amount > 0f)
            {
                sf.backFace = new BackFaceBlock { color = back, strength = Mathf.Clamp01(amount), order = LightOrder.BeforeLighting };
                Note(F.SurfaceBackFace, nameof(SurfaceBlock.backFace), "_BackFaceBaseMapReplaceColor");
            }
            if (!s.GetColor("_BackFaceTintColor", ColorValue.White, out _).Equals(ColorValue.White)) Unsupported("backFaceTint", "_BackFaceTintColor");
            if (s.GetFloat("_EnableRendering", 1f) == 0f) Unsupported("invisible", "_EnableRendering");
            if (s.GetFloat("_ZOffsetEnable", 0f) != 0f && s.GetFloat("_ZOffset", 0f) != 0f) Unsupported("zOffset", "_ZOffset");
            // Only the plain color presets follow the surface preset; the others change the blending on purpose.
            int preset = s.GetInt("_SurfaceTypePreset", 0), colors = s.GetInt("_ColorRenderStatesGroupPreset", 0);
            bool said = preset >= 0 && preset < NiloToonState.Presets.Length && NiloToonState.Presets[preset].Blends;
            if (colors <= 1 && said != (sf.dstColor != BlendMode.Zero)) Warn("modeMismatch", "_SurfaceTypePreset");
        }

        static SurfaceMode ModeOf(BlendMode src, BlendMode dst, bool clips, bool premul)
        {
            if (src == BlendMode.One && dst == BlendMode.Zero) return clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
            if (src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Transparent;
            if (src == BlendMode.One && dst == BlendMode.OneMinusSrcAlpha) return premul ? SurfaceMode.Transparent : SurfaceMode.PremultipliedTexture;
            if ((src == BlendMode.SrcAlpha || src == BlendMode.One) && dst == BlendMode.One) return SurfaceMode.Additive;
            if (src == BlendMode.OneMinusDstColor && dst == BlendMode.One) return SurfaceMode.SoftAdditive;
            if (src == BlendMode.DstColor && dst == BlendMode.SrcColor) return SurfaceMode.Multiply2x;
            if (src == BlendMode.DstColor && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha)) return SurfaceMode.Multiply;
            return SurfaceMode.Custom;
        }

        static F FieldOf(SurfaceMode mode) => mode == SurfaceMode.PremultipliedTexture ? F.SurfacePremultipliedTexture : mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive ? F.SurfaceAdditive
            : mode == SurfaceMode.Multiply || mode == SurfaceMode.Multiply2x ? F.SurfaceMultiply : F.SurfaceTransparent;

        // ── UV and base color ──

        /// <summary>_BaseMap_ST, then the UV edit of UV0: its scale and offset, a turn around the middle, the scroll (q7 §5.1).</summary>
        void Uv()
        {
            var uv = m.mainUv;
            s.GetTiling("_BaseMap", out uv.tiling, out uv.offset);
            if (uv.tiling != Vector2.one || uv.offset != Vector2.zero) Note(F.MainUvTiling, null, "_BaseMap_ST");
            if (s.GetFloat("_EnableUVEditGroup", 0f) == 0f) return;
            var so = s.GetVector("_UV0ScaleOffset", new Vector4(1f, 1f, 0f, 0f));
            uv.offset = Vector2.Scale(uv.offset, new Vector2(so.x, so.y)) + new Vector2(so.z, so.w);
            uv.tiling = Vector2.Scale(uv.tiling, new Vector2(so.x, so.y));
            var scroll = s.GetVector("_UV0ScrollSpeed", Vector4.zero);
            uv.scroll = new Vector2(scroll.x, scroll.y);
            uv.rotation = s.GetFloat("_UV0RotatedAngle", 0f);
            uv.rotationSpeed = s.GetFloat("_UV0RotateSpeed", 0f);
            if (so != new Vector4(1f, 1f, 0f, 0f)) Note(F.MainUvTiling, null, "_UV0ScaleOffset");
            if (uv.HasMotion) Note(F.MainUvMotion, nameof(UvTransform.scroll), "_UV0ScrollSpeed");
            if (uv.rotation != 0f) Note(F.MainUvTiling, nameof(UvTransform.rotation), "_UV0RotatedAngle");
            if (s.GetVector("_UV0CenterPivotScalePos", new Vector4(1f, 1f, 0f, 0f)) != new Vector4(1f, 1f, 0f, 0f)) Note(F.MainUvTiling, nameof(UvTransform.pivot), "_UV0CenterPivotScalePos", code: "uvChain");
            for (int i = 1; i <= 3; i++)
                if (s.GetVector($"_UV{i}ScaleOffset", new Vector4(1f, 1f, 0f, 0f)) != new Vector4(1f, 1f, 0f, 0f) || s.GetVector($"_UV{i}ScrollSpeed", Vector4.zero) != Vector4.zero
                    || s.GetFloat($"_UV{i}RotatedAngle", 0f) != 0f || s.GetFloat($"_UV{i}RotateSpeed", 0f) != 0f) Unsupported("uvEdit", "_EnableUVEditGroup");
        }

        void Base()
        {
            var b = m.baseColor;
            b.map = Tex("_BaseMap", TexRole.Color, s.GetInt("_BaseMapUVIndex", 0));
            if (b.map != null) Note(F.BaseMap, nameof(BaseBlock.map), "_BaseMap");
            if (b.map != null && b.map.uv != UvSource.Uv0) Note(F.TexUvSet, null, "_BaseMapUVIndex", code: b.map.uv == UvSource.Other ? "uvSet" : null);
            var color = Color("_BaseColor", ColorValue.White, out float a, F.BaseColor, nameof(BaseBlock.color)) * Color("_BaseColor2", ColorValue.White, out float a2, F.BaseColor, nameof(BaseBlock.color));
            float opacity = a * a2;
            if (s.GetFloat("_MultiplyBRPColor", 0f) != 0f) { color *= Color("_Color", ColorValue.White, out float a3, F.BaseColor, nameof(BaseBlock.color)); opacity *= a3; }
            color *= Number("_BaseMapBrightness", 1f, F.BaseColor, nameof(BaseBlock.color));
            b.color = color; b.opacity = Mathf.Clamp01(opacity);
            // An opaque surface gives out alpha 1.
            b.ignoreMapAlpha = m.surface.mode == SurfaceMode.Opaque;

            float gamma = s.GetFloat("_BaseMapGamma", 1f), hue = s.GetFloat("_BaseMapHue", 0f), saturation = s.GetFloat("_BaseMapSaturation", 1f), value = s.GetFloat("_BaseMapValue", 1f);
            var ops = new List<ColorOp>();
            if (gamma != 1f) ops.Add(new ColorOp { kind = ColorOpKind.Gamma, amount = gamma });
            if (hue != 0f) ops.Add(new ColorOp { kind = ColorOpKind.HueHsv, amount = hue * 360f });
            if (saturation != 1f) ops.Add(new ColorOp { kind = ColorOpKind.SaturationHsv, amount = saturation });
            if (value != 1f) ops.Add(new ColorOp { kind = ColorOpKind.Brightness, amount = value });
            if (ops.Count == 0) return;
            b.adjust = new AdjustBlock { ops = ops };
            Note(F.BaseAdjust, nameof(BaseBlock.adjust), "_BaseMapHue");
            if (On("_UseBaseMapHSVGMask") && Tex("_BaseMapHSVGMaskTex", TexRole.Data) is TexInput mask)
            {
                b.adjust.mask = ScalarInput.From(mask, 0);
                Note(F.BaseAdjust, nameof(AdjustBlock.mask), "_BaseMapHSVGMaskTex");
            }
        }

        void Alpha()
        {
            if (!On("_UseAlphaOverrideTex")) return;
            var mask = Mask("_AlphaOverrideTex", "_AlphaOverrideTexChannelMask", new Vector4(0f, 1f, 0f, 0f), "_AlphaOverrideTexInvertColor", null, null, s.GetInt("_AlphaOverrideTexUVIndex", 0));
            if (mask == null) return;
            float scale = s.GetFloat("_AlphaOverrideTexValueScale", 1f), offset = s.GetFloat("_AlphaOverrideTexValueOffset", 0f);
            mask.scale *= scale; mask.offset = mask.offset * scale + offset;
            int mode = Mathf.Clamp(s.GetInt("_AlphaOverrideMode", 0), 0, 3);
            // The color's alpha still multiplies what replaced the texture's alpha.
            float o = m.baseColor.opacity;
            if (mode == 0 && o != 1f) { mask.scale *= o; mask.offset *= o; }
            m.alpha = new AlphaBlock { mask = mask, combine = (AlphaCombine)mode };
            Note(F.AlphaMask, nameof(AlphaBlock.mask), "_AlphaOverrideTex");
            if (s.GetFloat("_AlphaOverrideStrength", 1f) < 1f) Unsupported("effectAlpha", "_AlphaOverrideStrength");
            if (s.GetFloat("_ApplyAlphaOverrideOnlyWhenFaceForwardIsPointingToCamera", 0f) > 0f) Unsupported("alphaFacing", "_ApplyAlphaOverrideOnlyWhenFaceForwardIsPointingToCamera");
        }

        // ── Normals, detail, parallax ──

        void Normal()
        {
            if (!On("_UseNormalMap")) return;
            var map = Tex("_BumpMap", TexRole.Normal, s.GetInt("_BumpMapUVIndex", 0));
            if (map == null) return;
            Own(map, "_BumpMapUVScaleOffset");
            var scroll = s.GetVector("_BumpMapUVScrollSpeed", Vector4.zero);
            map.transform.scroll = new Vector2(scroll.x, scroll.y);
            Note(F.NormalMap, nameof(NormalLayer.map), "_BumpMap");
            m.normal = new NormalBlock { first = new NormalLayer { map = map, scale = Number("_BumpScale", 1f, F.NormalMap, nameof(NormalLayer.scale)) }, srpScale = true };
            if (s.GetFloat("_BumpMapApplytoFaces", 0f) != 0f) Unsupported("backFaceMask", "_BumpMapApplytoFaces");
        }

        void Detail()
        {
            if (!On("_UseDetailMap")) return;
            int set = s.GetFloat("_DetailUseSecondUv", 0f) != 0f ? 1 : 0;
            var color = Tex("_DetailAlbedoMap", TexRole.Color, set); var bumps = Tex("_DetailNormalMap", TexRole.Normal, set);
            foreach (var t in new[] { color, bumps }) if (t != null) Own(t, "_DetailMapsScaleTiling");
            var mask = Mask("_DetailMask", "_DetailMaskChannelMask", new Vector4(1f, 0f, 0f, 0f), "_DetailMaskInvertColor");
            if (mask != null) Note(F.DetailAlbedo, nameof(DetailBlock.mask), "_DetailMask");
            if (color != null && !color.IsMissing)
            {
                Note(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap");
                m.detail = new DetailBlock { albedo = color, mode = DetailMode.X2Linear, strength = Number("_DetailAlbedoMapScale", 1f, F.DetailAlbedo, nameof(DetailBlock.strength)), mask = mask };
                if (Mathf.Abs(s.GetFloat("_DetailAlbedoWhitePoint", 0.5f) - 0.5f) > 1e-3f) Note(F.DetailAlbedo, nameof(DetailBlock.mode), "_DetailAlbedoWhitePoint", code: "detailWhite");
            }
            if (bumps == null || bumps.IsMissing) return;
            Note(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
            var block = m.normal ??= new NormalBlock { srpScale = true };
            block.second = new NormalLayer { map = bumps, scale = Number("_DetailNormalMapScale", 1f, F.NormalSecond, nameof(NormalLayer.scale)), mask = mask };
            block.secondBlend = NormalBlend.Rnm; block.secondMaskLerp = true;
        }

        void Height()
        {
            if (!On("_ParallaxMapEnable")) return;
            var map = Mask("_ParallaxMap", "_ParallaxMapChannelMask", new Vector4(0f, 1f, 0f, 0f), null, null, null, s.GetInt("_ParallaxSampleUVIndex", 0));
            if (map == null || map.tex.IsMissing) return;
            Note(F.Height, nameof(HeightBlock.map), "_ParallaxMap");
            m.height = new HeightBlock { map = map, amplitude = Number("_Parallax", 0.005f, F.Height, nameof(HeightBlock.amplitude)), center = 0.5f };
        }

        // ── Light and shadow ──

        void Light()
        {
            var l = m.lighting;
            l.model = LightingModel.Toon;
            l.unlit = Mathf.Clamp01(Number("_AsUnlit", 0f, F.LightingUnlit, nameof(LightingBlock.unlit)));
            l.indirectFlatten = Mathf.Clamp01(Number("_IndirectLightFlatten", 1f, F.LightingFlat, nameof(LightingBlock.indirectFlatten)));
            _receive = On("_ReceiveURPShadowMapping") ? Mathf.Clamp01(s.GetFloat("_ReceiveURPShadowMappingAmount", 1f)) : 0f;
            Note(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_ReceiveURPShadowMapping");
            l.receiveShadow = _receive;
            // max(sun, ambient clamped by the Volume), not their sum (NiloToonCharacter_Shared.hlsl); the model has no word for it.
            if (l.unlit < 1f) Note(F.LightingMinMax, null, null, code: "niloAmbient");
            if (!s.GetColor("_URPShadowMappingTintColor", ColorValue.White, out _).Equals(ColorValue.White)) Unsupported("shadowTint", "_URPShadowMappingTintColor");
        }

        void Shade()
        {
            var b = m.shade = new ToonShadeBlock();
            b.backfaceShadow = Mathf.Clamp01(s.GetFloat("_BackFaceForceShadow", 0f));
            if (b.backfaceShadow > 0f) Note(F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow), "_BackFaceForceShadow");
            if (s.Keyword("_SHADOW_MODE_LILTOON")) { LilShade(b); Occlusion(true); return; }

            b.receiveMode = ShadowReceiveMode.AfterBorder;
            string ignoreName = _face ? "_MainLightIgnoreCelShadeForFaceArea" : "_MainLightIgnoreCelShade";
            float ignore = Mathf.Clamp01(s.GetFloat(ignoreName, 0f));
            if (ignore > 0f) { b.strength = ScalarInput.Const(1f - ignore); Note(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), ignoreName); }
            if (On("_UseRampLightingTex")) { Ramp(b); Occlusion(true); return; }

            bool faceBorder = _face && s.GetFloat("_OverrideCelShadeParamForFaceArea", 1f) != 0f;
            string midName = faceBorder ? "_CelShadeMidPointForFaceArea" : "_CelShadeMidPoint", softName = faceBorder ? "_CelShadeSoftnessForFaceArea" : "_CelShadeSoftness";
            float mid = Number(midName, faceBorder ? -0.3f : 0f, F.ShadeStep1, nameof(ShadeStep.min)), soft = Number(softName, faceBorder ? 0.15f : 0.05f, F.ShadeStep1, nameof(ShadeStep.max));
            // smoothstep(mid − soft, mid + soft, N·L), in h = N·L/2 + 1/2.
            var step = new ShadeStep { min = (mid - soft + 1f) / 2f, max = (mid + soft + 1f) / 2f, curve = EdgeCurve.Smoothstep, receiveShadow = _receive, strength = 1f, normalStrength = s.GetFloat("_MainLightNonSkinDiffuseNormalMapStrength", 1f) };
            ShadeColor(step, b);
            b.steps.Add(step);
            if (Occlusion(false) is ScalarInput ao) { step.borderMap = ao; b.borderMapMode = BorderMapMode.MultiplyResult; }
            Sdf(b);
            if (On("_UseShadingGradeMap")) Unsupported("shadeOffset", "_UseShadingGradeMap");
        }

        /// <summary>Default mode: the shadow is the main color shifted in hue, saturation and value, times a tint. The model has a multiplier, worked out on the average of the main color.</summary>
        void ShadeColor(ShadeStep step, ToonShadeBlock b)
        {
            step.source = ShadeSource.Albedo;
            if (s.GetFloat("_EnableShadowColor", 1f) == 0f) { step.color = ColorValue.White; Note(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_EnableShadowColor"); return; }
            var tint = s.GetColor("_SelfShadowTintColor", ColorValue.White, out _);
            float strength = Mathf.Clamp01(s.GetFloat("_SelfShadowAreaHSVStrength", 1f));
            float hue = s.GetFloat("_SelfShadowAreaHueOffset", 0f) * strength, boost = s.GetFloat("_SelfShadowAreaSaturationBoost", 0.2f) * strength, value = Mathf.Lerp(1f, s.GetFloat("_SelfShadowAreaValueMul", 0.7f), strength);
            var color = tint;
            string code = null;
            if (hue != 0f || boost != 0f || value != 1f)
            {
                var average = TextureStats.Average(m.baseColor);
                color = Ratio(Shift(average, hue, boost, value), average) * tint;
                code = "niloShadowHsv";
            }
            foreach (var (on, area, over, c1, c2, bright) in new[]
            {
                (_face, "_OverrideByFaceShadowTintColor", 1f, "_FaceShadowTintColor", "_FaceShadowTintColor2", "_FaceShadowBrightness"),
                (s.GetFloat("_IsSkin", 0f) != 0f, "_OverrideBySkinShadowTintColor", 1f, "_SkinShadowTintColor", "_SkinShadowTintColor2", "_SkinShadowBrightness")
            })
            {
                if (!on) continue;
                float amount = Mathf.Clamp01(s.GetFloat(area, over));
                if (amount <= 0f) continue;
                var areaColor = s.GetColor(c1, ColorValue.White, out _) * s.GetColor(c2, ColorValue.White, out _) * s.GetFloat(bright, 1f);
                color = ColorValue.Lerp(color, areaColor, amount);
                if (amount >= 1f) code = null;
                break;
            }
            step.color = color;
            Note(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_SelfShadowTintColor", code: code);
            b.selfTint = Mathf.Clamp01(s.GetFloat("_SelfShadowAlbedoMulStrength", 0f));
            if (b.selfTint > 0f) Note(F.ShadeStep1, nameof(ToonShadeBlock.selfTint), "_SelfShadowAlbedoMulStrength");
            if (s.GetFloat("_LitToShadowTransitionAreaIntensity", 1f) > 0f && (s.GetFloat("_LitToShadowTransitionAreaHueOffset", 0.01f) != 0f || s.GetFloat("_LitToShadowTransitionAreaSaturationBoost", 0.5f) != 0f
                || s.GetFloat("_LitToShadowTransitionAreaValueMul", 1f) != 1f || !s.GetColor("_LitToShadowTransitionAreaTintColor", ColorValue.White, out _).Equals(ColorValue.White)))
                Unsupported("shadowTransition", "_LitToShadowTransitionAreaIntensity");

            if (!On("_UseOverrideShadowColorByTexture") || !(Tex("_OverrideShadowColorTex", TexRole.Color) is TexInput map)) return;
            // Replace: texture × tint × the main color (without its texture). Multiply: texture × tint × the main texture.
            var over2 = s.GetColor("_OverrideShadowColorTexTintColor", ColorValue.White, out _);
            bool replace = s.GetInt("_OverrideShadowColorByTexMode", 0) == 0;
            step.map = map;
            step.mapAlphaIsWeight = s.GetFloat("_OverrideShadowColorTexIgnoreAlphaChannel", 0f) == 0f;
            step.source = replace ? ShadeSource.Map : ShadeSource.AlbedoTimesMap;
            step.color = replace ? over2 * m.baseColor.color : over2;
            bool exact = s.GetFloat("_OverrideShadowColorByTexIntensity", 1f) >= 1f && Tex("_OverrideShadowColorMaskMap", TexRole.Data) == null;
            Note(F.ShadeColorMap, nameof(ShadeStep.map), "_OverrideShadowColorTex", code: exact ? null : "average");
        }

        static ColorValue Ratio(ColorValue color, ColorValue of)
        {
            float Part(float a, float b) => b > 1e-3f ? a / b : 1f;
            return new ColorValue(Part(color.r, of.r), Part(color.g, of.g), Part(color.b, of.b));
        }

        /// <summary>The HSV change of the default shadow: hue moved, saturation raised by a power (only where it is not low), value multiplied.</summary>
        internal static ColorValue Shift(ColorValue c, float hue, float boost, float value)
        {
            UnityEngine.Color.RGBToHSV(new UnityEngine.Color(c.r, c.g, c.b), out float h, out float sat, out float v);
            float k = Mathf.Clamp01(sat / 0.25f); k = k * k * (3f - 2f * k);
            sat = Mathf.Lerp(sat, Mathf.Pow(Mathf.Abs(sat), 1f / (1f + boost * 3f)), k);
            var rgb = UnityEngine.Color.HSVToRGB(Mathf.Repeat(h + hue, 1f), Mathf.Clamp01(sat), v * value, true);
            return new ColorValue(rgb.r, rgb.g, rgb.b);
        }

        void Ramp(ToonShadeBlock b)
        {
            int mode = s.GetInt("_RampLightTexMode", 1);
            string name = mode == 0 ? "_DynamicRampLightingTex" : "_RampLightingTex";
            var map = s.GetTexture(name, TexRole.Color, UvBase.Raw, false);
            b.ramp = new RampInput
            {
                map = map, row = s.GetFloat("_RampLightingTexSampleUvY", 0.5f), receiveShadow = _receive,
                range = new Vector2(s.GetFloat("_RampLightingNdotLRemapStart", 0f), s.GetFloat("_RampLightingNdotLRemapEnd", 1f))
            };
            if (map == null) b.ramp.samples = Enumerable.Repeat(UnityEngine.Color.white, RampMath.Width).ToArray();
            Note(F.ShadeRamp, nameof(ToonShadeBlock.ramp), name);
            if (On("_UseRampLightingSampleUvYTex")) Unsupported("rampRows", "_UseRampLightingSampleUvYTex");
        }

        /// <summary>NiloToon's occlusion makes shadow (q7 §5.11). In the default mode it is the border map of the step; otherwise the model's occlusion, which only comes close.</summary>
        ScalarInput Occlusion(bool asOcclusion)
        {
            if (!On("_UseOcclusion")) return null;
            var ao = Mask("_OcclusionMap", "_OcclusionMapChannelMask", new Vector4(0f, 1f, 0f, 0f), "_OcclusionMapInvertColor", "_OcclusionRemapStart", "_OcclusionRemapEnd", s.GetInt("_OcclusionMapUVIndex", 0));
            if (ao == null) return null;
            float strength = Mathf.Clamp01(s.GetFloat("_OcclusionStrength", 1f));
            ao.scale *= strength; ao.offset = ao.offset * strength + 1f - strength;
            ao.sourceProperty = "_OcclusionStrength";
            if (!asOcclusion) { Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_OcclusionMap"); return ao; }
            m.occlusion = ao;
            Note(F.Occlusion, null, "_OcclusionMap", code: "aoAsShadow");
            return null;
        }

        void Sdf(ToonShadeBlock b)
        {
            if (!_face || !On("_UseFaceShadowGradientMap") || !(Tex("_FaceShadowGradientMap", TexRole.Data) is TexInput map)) return;
            var w = s.GetVector("_FaceShadowGradientMapChannel", new Vector4(1f, 0f, 0f, 0f));
            int channel = 0;
            for (int i = 1; i < 4; i++) if (w[i] > w[channel]) channel = i;
            bool flip = s.GetFloat("_FaceShadowGradientMapInvertColor", 0f) != 0f;
            b.sdf = new SdfShadeBlock
            {
                map = map, layout = SdfLayout.Mirrored, channel = channel, reverse = s.GetFloat("_FaceShadowGradientMapUVxInvert", 1f) == 0f,
                scale = flip ? -1f : 1f, offset = s.GetFloat("_FaceShadowGradientOffset", 0.1f) + (flip ? 1f : 0f), softness = s.GetFloat("_FaceShadowGradientResultSoftness", 0.005f)
            };
            Note(F.ShadeSdf, nameof(ToonShadeBlock.sdf), "_FaceShadowGradientMap", code: "sdfFormat");
        }

        /// <summary>lilToon's shadow under the prefix _lil (q7 §5.7): the same formula, read as lilToon reads its own.</summary>
        void LilShade(ToonShadeBlock b)
        {
            b.receiveMode = ShadowReceiveMode.BeforeBorder;
            var push = Tex("_lilShadowBorderMask", TexRole.Data); var widen = Tex("_lilShadowBlurMask", TexRole.Data);
            if (push != null)
            {
                Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_lilShadowBorderMask");
                if (s.GetFloat("_lilShadowPostAO", 0f) != 0f) b.borderMapMode = BorderMapMode.MultiplyResult;
            }
            var defaults = new[] { new UnityEngine.Color(0.82f, 0.76f, 0.85f, 1f), new UnityEngine.Color(0.68f, 0.66f, 0.79f, 1f), new UnityEngine.Color(0f, 0f, 0f, 0f) };
            for (int i = 0; i < 3; i++)
            {
                string n = i == 0 ? "_lilShadow" : i == 1 ? "_lilShadow2nd" : "_lilShadow3rd";
                var field = F.ShadeStep1 + b.steps.Count;
                var fallback = Stored(defaults[i]);
                var color = s.GetColor(n + "Color", fallback, out float amount);
                if (i > 0 && amount <= 0f) continue;
                Note(field, nameof(ShadeStep.color), n + "Color");
                var step = new ShadeStep { color = color, strength = i == 0 ? 1f : amount, curve = EdgeCurve.Linear };
                float c = Number(n + "Border", i == 0 ? 0.5f : i == 1 ? 0.15f : 0.25f, field, nameof(ShadeStep.min)), width = Number(n + "Blur", 0.1f, field, nameof(ShadeStep.max));
                step.min = c - 0.5f * width; step.max = c + 0.5f * width;
                if (widen == null) { step.min = Mathf.Clamp01(step.min); step.max = Mathf.Clamp01(step.max); }
                step.map = Tex(n + "ColorTex", TexRole.Color);
                if (step.map != null) Note(F.ShadeColorMap, nameof(ShadeStep.map), n + "ColorTex", b.steps.Count);
                step.mapAlphaIsWeight = step.map != null;
                step.source = step.map == null ? ShadeSource.Albedo : s.GetInt("_lilShadowColorType", 0) == 1 ? ShadeSource.Lut : ShadeSource.Map;
                step.normalStrength = Number(n + "NormalStrength", 1f, field, nameof(ShadeStep.normalStrength));
                step.receiveShadow = Number(n + "Receive", 0f, F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), b.steps.Count) * _receive;
                if (push != null)
                {
                    float lo = s.GetFloat($"_lilShadowAO{i + 1}Min", 0f), hi = s.GetFloat($"_lilShadowAO{i + 1}Max", 1f);
                    float k = Mathf.Abs(hi - lo) < 1e-4f ? 1e4f : 1f / (hi - lo);
                    step.borderMap = ScalarInput.From(push, i, k, -lo * k);
                }
                if (widen != null) step.blurMap = ScalarInput.From(widen, i);
                b.steps.Add(step);
            }

            int type = s.GetInt("_lilShadowMaskType", 0);
            float strength = Number("_lilShadowStrength", 1f, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
            var map = Tex("_lilShadowStrengthMask", TexRole.Data);
            if (map != null) Note(type == 2 ? F.ShadeSdf : F.ShadeStrengthMask, type == 0 ? nameof(ToonShadeBlock.strength) : null, "_lilShadowStrengthMask");
            b.strength = map != null && type != 1 ? ScalarInput.From(map, type == 2 ? 3 : 0, strength) : strength == 1f ? null : ScalarInput.Const(strength);
            if (b.strength != null) b.strength.sourceProperty = "_lilShadowStrength";
            if (map != null && type == 1) b.flat = new FlatShadeBlock { border = s.GetFloat("_lilShadowFlatBorder", 1f), blur = s.GetFloat("_lilShadowFlatBlur", 1f), mask = ScalarInput.From(map, 0) };
            else if (map != null && type == 2) b.sdf = new SdfShadeBlock { map = map, layout = SdfLayout.RightLeftRG, vertical = s.GetFloat("_lilShadowFlatBlur", 1f) };

            b.environmentStrength = Number("_lilShadowEnvStrength", 0f, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            var border = Color("_lilShadowBorderColor", Stored(new UnityEngine.Color(1f, 0.1f, 0f, 1f)), out _, F.ShadeBorderTint, nameof(BorderTintBlock.color));
            if (!border.IsBlack) b.border = new BorderTintBlock { color = border, range = Number("_lilShadowBorderRange", 0.08f, F.ShadeBorderTint, nameof(BorderTintBlock.range)) };
            b.selfTint = Number("_lilShadowMainStrength", 0f, F.ShadeStep1, nameof(ToonShadeBlock.selfTint));
        }

        /// <summary>A default of a color without [HDR], as the model has it.</summary>
        static ColorValue Stored(UnityEngine.Color c) { var l = PropertyEncoding.IsGammaProject ? c : c.linear; return new ColorValue(l.r, l.g, l.b); }

        // ── Highlights and reflections ──

        void Shine()
        {
            if (On("_UseGenericReflection")) Generic();
            else if (On("_UseSpecular")) Specular();
            if (On("_ReceiveEnvironmentReflection"))
            {
                if (m.pbr != null) Unsupported("secondReflection", "_ReceiveEnvironmentReflection");
                else
                {
                    float usage = Mathf.Clamp01(s.GetFloat("_EnvironmentReflectionUsage", 1f)), replace = Mathf.Clamp01(s.GetFloat("_EnvironmentReflectionApplyReplaceBlending", 1f));
                    m.pbr = new PbrBlock { metallic = ScalarInput.Const(usage * replace), smoothness = ScalarInput.Const(Mathf.Clamp01(s.GetFloat("_Smoothness", 0.5f) * s.GetFloat("_EnvironmentReflectionSmoothnessMultiplier", 1f))),
                        highlight = 0f, environment = 1f, tint = s.GetColor("_EnvironmentReflectionColor", ColorValue.White, out _) * s.GetFloat("_EnvironmentReflectionBrightness", 1f) };
                    Note(F.PbrEnvironment, nameof(PbrBlock.environment), "_ReceiveEnvironmentReflection", code: "niloEnvReflection");
                }
            }
            if (On("_UseKajiyaKaySpecular"))
            {
                m.hairSpec = new HairSpecBlock
                {
                    color = s.GetColor("_HairStrandSpecularMainColor", ColorValue.White, out _), strength = s.GetFloat("_HairStrandSpecularOverallIntensity", 1f) * s.GetFloat("_HairStrandSpecularMainIntensity", 1f),
                    exponent = s.GetFloat("_HairStrandSpecularMainExponent", 256f), shift = s.GetFloat("_HairStrandSpecularShapeShift", 0.015f)
                };
                Note(F.HairSpec, null, "_UseKajiyaKaySpecular", code: "hairBand");
            }
        }

        /// <summary>The same formula as lilToon's reflection (q7 §5.14).</summary>
        void Generic()
        {
            const string n = "_GenericReflection";
            var p = m.pbr = new PbrBlock();
            float metal = Number(n + "Metallic", 0f, F.PbrMetallic, nameof(PbrBlock.metallic)), smooth = Number(n + "Smoothness", 1f, F.PbrSmoothness, nameof(PbrBlock.smoothness));
            var metalMap = s.GetTexture(n + "MetallicMap", TexRole.Data, UvBase.Main); var smoothMap = s.GetTexture(n + "SmoothnessMap", TexRole.Data, UvBase.Main);
            p.metallic = metalMap != null ? ScalarInput.From(metalMap, 0, metal) : ScalarInput.Const(metal);
            p.smoothness = smoothMap != null ? ScalarInput.From(smoothMap, 0, smooth) : ScalarInput.Const(smooth);
            p.metallic.sourceProperty = n + "Metallic"; p.smoothness.sourceProperty = n + "Smoothness";
            p.reflectance = Number(n + "Reflectance", 0.04f, F.PbrReflectance, nameof(PbrBlock.reflectance));
            p.highlight = Number(n + "ApplySpecular", 1f, F.PbrHighlight, nameof(PbrBlock.highlight)) != 0f ? 1f : 0f;
            p.environment = Number(n + "ApplyReflection", 0f, F.PbrEnvironment, nameof(PbrBlock.environment)) != 0f ? 1f : 0f;
            p.tint = s.GetColor(n + "Color", ColorValue.White, out float alpha) * (alpha * s.GetFloat(n + "Blend", 1f));
            p.tintMap = s.GetTexture(n + "ColorMaskMap", TexRole.Color, UvBase.Main);
            p.blend = (BlendKind)Mathf.Clamp(s.GetInt(n + "BlendMode", 1), 0, 3);
            p.normalStrength = s.GetFloat(n + "NormalStrength", 1f);
            p.fadeWithAlpha = s.GetFloat(n + "ApplyTransparency", 1f) != 0f;
            p.specularAA = s.GetFloat(n + "GSAAStrength", 0f) > 0f;
            if (s.GetTexture(n + "Cubemap", TexRole.Color, UvBase.Raw, false)?.texture is Texture cube && s.GetFloat(n + "CubeOverride", 0f) != 0f)
            {
                p.cubemap = new CubemapBlock { cubemap = cube, color = s.GetColor(n + "CubeColor", ColorValue.Black, out _), overrideProbe = true, lit = s.GetFloat(n + "CubeEnableLighting", 1f) };
                Note(F.PbrCubemap, nameof(PbrBlock.cubemap), n + "Cubemap");
            }
            if (p.highlight > 0f && s.GetFloat(n + "SpecularToon", 1f) != 0f)
            {
                // A toon edge on the highlight.
                float border = s.GetFloat(n + "SpecularBorder", 0.5f), blur = s.GetFloat(n + "SpecularBlur", 0f);
                m.toonSpec = new ToonSpecBlock { color = p.tint, smoothness = p.smoothness, min = Mathf.Clamp01(border - blur / 2f), max = Mathf.Clamp01(border + blur / 2f), blend = BlendKind.Add,
                    normalStrength = s.GetFloat(n + "SpecularNormalStrength", 1f), fadeWithAlpha = p.fadeWithAlpha, shadowMask = 1f };
                p.highlight = 0f;
                Note(F.ToonSpec, null, n + "SpecularToon");
            }
        }

        /// <summary>NiloToon's own highlight: GGX with a fixed F0 or a toon band on N·H (q7 §5.12).</summary>
        void Specular()
        {
            var map = On("_UseSmoothnessMap") ? Mask("_SmoothnessMap", "_SmoothnessMapChannelMask", new Vector4(0f, 0f, 0f, 1f), "_SmoothnessMapInputIsRoughnessMap", "_SmoothnessMapRemapStart", "_SmoothnessMapRemapEnd") : null;
            float smooth = s.GetFloat("_Smoothness", 0.5f);
            var smoothness = map != null ? new ScalarInput { tex = map.tex, weights = map.weights, scale = map.scale, offset = map.offset, times = ScalarInput.Const(smooth) } : ScalarInput.Const(smooth);
            var color = s.GetColor("_SpecularColor", ColorValue.White, out _) * s.GetFloat("_SpecularIntensity", 1f);
            var mask = Mask("_SpecularMap", "_SpecularMapChannelMask", new Vector4(0f, 0f, 1f, 0f), "_SpecularMapInvertColor", "_SpecularMapRemapStart", "_SpecularMapRemapEnd", s.GetInt("_SpecularMapUVIndex", 0));
            if (s.GetFloat("_UseGGXDirectSpecular", 1f) != 0f)
            {
                m.pbr = new PbrBlock { smoothness = smoothness, highlight = 1f, environment = 0f, tint = color, tintMap = mask?.tex };
                Note(F.PbrHighlight, nameof(PbrBlock.highlight), "_UseGGXDirectSpecular", code: "highlightClose");
                return;
            }
            float mid = s.GetFloat("_SpecularAreaRemapMidPoint", 0.1f), range = s.GetFloat("_SpecularAreaRemapRange", 0.05f);
            bool remap = s.GetFloat("_SpecularAreaRemapUsage", 0f) > 0f;
            m.toonSpec = new ToonSpecBlock { color = color, mask = mask, smoothness = ScalarInput.Const(0f), min = remap ? Mathf.Clamp01(mid - range) : 0f, max = remap ? Mathf.Clamp01(mid + range) : 1f,
                shadowMask = 1f - Mathf.Clamp01(s.GetFloat("_SpecularShowInShadowArea", 0f)) };
            Note(F.ToonSpec, null, "_UseSpecular", code: "highlightClose");
        }

        // ── MatCap and rim ──

        void Matcaps()
        {
            for (int k = 1; k <= 2; k++) if (On($"_UseGenericMatCap{k}")) Generic($"_GenericMatCap{k}");
            if (On("_UseMatCapAdditive") && Tex("_MatCapAdditiveMap", TexRole.Color) is TexInput add)
            {
                int i = m.matcaps.Count;
                var c = Native(add, "_MatCapAdditiveUvScale");
                c.blend = BlendKind.Add;
                c.color = Color("_MatCapAdditiveColor", ColorValue.White, out float alpha, F.MatcapBefore, nameof(MatcapBlock.color), i) * s.GetFloat("_MatCapAdditiveIntensity", 1f);
                c.strength = alpha;
                c.albedoTint = Mathf.Clamp01(s.GetFloat("_MatCapAdditiveMixWithBaseMapColor", 0.5f));
                c.useMapAlpha = s.GetFloat("_MatCapAdditiveMapAlphaAsMask", 0f) > 0.5f;
                c.mask = Mask("_MatCapAdditiveMaskMap", "_MatCapAdditiveMaskMapChannelMask", new Vector4(0f, 1f, 0f, 0f), "_MatCapAdditiveMaskMapInvertColor", "_MatCapAdditiveMaskMapRemapStart", "_MatCapAdditiveMaskMapRemapEnd");
                c.faces = Faces(s.GetInt("_MatCapAdditiveApplytoFaces", 0));
                if (s.GetFloat("_MatCapAdditiveExtractBrightArea", 0f) > 0f) Note(F.MatcapBefore, nameof(MatcapBlock.map), "_MatCapAdditiveExtractBrightArea", i, "highlightClose");
                m.matcaps.Add(c);
            }
            if (On("_UseMatCapAlphaBlend") && Tex("_MatCapAlphaBlendMap", TexRole.Color) is TexInput blend)
            {
                int i = m.matcaps.Count;
                var c = Native(blend, "_MatCapAlphaBlendUvScale");
                c.blend = BlendKind.Normal;
                c.color = Color("_MatCapAlphaBlendTintColor", ColorValue.White, out float alpha, F.MatcapBefore, nameof(MatcapBlock.color), i);
                c.strength = alpha * Mathf.Clamp01(s.GetFloat("_MatCapAlphaBlendUsage", 1f));
                c.useMapAlpha = s.GetFloat("_MatCapAlphaBlendMapAlphaAsMask", 0f) > 0.5f;
                c.mask = Mask("_MatCapAlphaBlendMaskMap", "_MatCapAlphaBlendMaskMapChannelMask", new Vector4(0f, 1f, 0f, 0f), "_MatCapAlphaBlendMaskMapInvertColor", "_MatCapAlphaBlendMaskMapRemapStart", "_MatCapAlphaBlendMaskMapRemapEnd");
                m.matcaps.Add(c);
            }
            if (On("_UseMatCapOcclusion")) Unsupported("matcapOcclusion", "_UseMatCapOcclusion");
        }

        static FaceSide Faces(int applyTo) => applyTo == 2 ? FaceSide.Front : applyTo == 1 ? FaceSide.Back : FaceSide.Both;

        /// <summary>NiloToon's own MatCaps act before lighting; their scale works from the middle of the picture.</summary>
        MatcapBlock Native(TexInput map, string scale)
        {
            map.uv = UvSource.MatCap; map.uvBase = UvBase.Raw;
            float k = s.GetFloat(scale, 1f);
            map.transform = new UvTransform { tiling = new Vector2(k, k), offset = new Vector2(0.5f - 0.5f * k, 0.5f - 0.5f * k) };
            Note(F.MatcapBefore, nameof(MatcapBlock.order), map.sourceProperty, m.matcaps.Count);
            return new MatcapBlock { map = map, order = LightOrder.BeforeLighting, lit = 1f, useMapAlpha = false, up = MatcapUp.Camera, perspective = false };
        }

        /// <summary>One for one like lilToon's MatCap (q7 §5.16).</summary>
        void Generic(string n)
        {
            int i = m.matcaps.Count;
            var map = s.GetTexture(n + "Map", TexRole.Color, UvBase.Raw);
            if (map == null) { Unsupported("matcapNoTexture", n.Replace("_Generic", "_UseGeneric")); return; }
            Note(F.Matcap, nameof(MatcapBlock.map), n + "Map", i);
            map.uv = UvSource.MatCap;
            var t = map.transform;
            t.offset = 0.5f * (Vector2.one - t.tiling + t.offset);
            var c = new MatcapBlock { map = map, order = LightOrder.AfterLighting };
            c.color = Color(n + "Color", ColorValue.White, out float alpha, F.Matcap, nameof(MatcapBlock.color), i);
            c.strength = alpha * Number(n + "Blend", 1f, F.Matcap, nameof(MatcapBlock.strength), i);
            if (s.GetTexture(n + "Mask", TexRole.Data, UvBase.Main) is TexInput mask) { c.mask = new ScalarInput { tex = mask, mode = MaskMode.Rgb }; Note(F.MatcapMask, nameof(MatcapBlock.mask), n + "Mask", i); }
            c.blend = (BlendKind)Mathf.Clamp(Mathf.RoundToInt(Number(n + "BlendMode", 1f, F.MatcapBlend, nameof(MatcapBlock.blend), i)), 0, 3);
            c.lit = Number(n + "EnableLighting", 1f, F.MatcapUnlit, nameof(MatcapBlock.lit), i);
            c.shadowMask = Number(n + "ShadowMask", 0f, F.Matcap, nameof(MatcapBlock.shadowMask), i);
            c.albedoTint = Number(n + "MainStrength", 0f, F.Matcap, nameof(MatcapBlock.albedoTint), i);
            c.normalStrength = Number(n + "NormalStrength", 1f, F.Matcap, nameof(MatcapBlock.normalStrength), i);
            c.blurMip = Number(n + "Lod", 0f, F.Matcap, nameof(MatcapBlock.blurMip), i);
            c.fadeWithAlpha = s.GetFloat(n + "ApplyTransparency", 1f) != 0f;
            c.faces = s.GetFloat(n + "BackfaceMask", 0f) != 0f ? FaceSide.Front : FaceSide.Both;
            c.up = s.GetFloat(n + "ZRotCancel", 1f) != 0f ? MatcapUp.World : MatcapUp.Camera;
            c.perspective = s.GetFloat(n + "Perspective", 1f) != 0f;
            var uv1 = s.GetVector(n + "BlendUV1", Vector4.zero);
            c.uv1Blend = new Vector2(uv1.x, uv1.y);
            if (On($"_Use{n.Substring(1)}CustomNormal") && s.GetTexture(n + "BumpMap", TexRole.Normal, UvBase.Main) is TexInput bumps)
            {
                c.customNormal = new NormalLayer { map = bumps, scale = Number(n + "BumpScale", 1f, F.MatcapCustomNormal, nameof(NormalLayer.scale), i) };
                Note(F.MatcapCustomNormal, nameof(MatcapBlock.customNormal), n + "BumpMap", i);
            }
            m.matcaps.Add(c);
        }

        void Rim()
        {
            if (On("_UseGenericRimLight3D"))
            {
                const string n = "_GenericRimLight3D";
                int i = m.rims.Count;
                var r = new RimBlock { curve = EdgeCurve.Linear };
                r.color = Color(n + "Color", new ColorValue(0.66f, 0.5f, 0.48f), out float alpha, F.Rim, nameof(RimBlock.color), i);
                r.strength = alpha * Number(n + "Alpha", 1f, F.Rim, nameof(RimBlock.strength), i);
                r.map = s.GetTexture(n + "ColorTex", TexRole.Color, UvBase.Main);
                if (r.map != null) { Note(F.Rim, nameof(RimBlock.map), n + "ColorTex", i); if (ImportedAs.HasAlpha(r.map.texture)) r.mask = ScalarInput.From(r.map, 3); }
                r.blend = (BlendKind)Mathf.Clamp(Mathf.RoundToInt(Number(n + "BlendMode", 1f, F.Rim, nameof(RimBlock.blend), i)), 0, 3);
                r.power = Number(n + "FresnelPower", 3.5f, F.Rim, nameof(RimBlock.power), i);
                float border = Number(n + "Border", 0.5f, F.RimEdge, nameof(RimBlock.min), i), blur = Number(n + "Blur", 0.65f, F.RimEdge, nameof(RimBlock.max), i);
                r.min = Mathf.Clamp01(border - blur / 2f); r.max = Mathf.Clamp01(border + blur / 2f);
                r.lit = Number(n + "EnableLighting", 1f, F.RimUnlit, nameof(RimBlock.lit), i);
                r.shadowMask = Number(n + "ShadowMask", 0.5f, F.Rim, nameof(RimBlock.shadowMask), i);
                r.albedoTint = Number(n + "MainStrength", 0f, F.Rim, nameof(RimBlock.albedoTint), i);
                r.normalStrength = Number(n + "NormalStrength", 1f, F.Rim, nameof(RimBlock.normalStrength), i);
                r.faces = s.GetFloat(n + "BackfaceMask", 1f) != 0f ? FaceSide.Front : FaceSide.Both;
                if (s.GetFloat(n + "DirStrength", 0f) > 0f)
                {
                    var d = r.direction = new RimDirectionBlock { strength = Number(n + "DirStrength", 0f, F.RimDirection, nameof(RimDirectionBlock.strength), i) };
                    d.range = s.GetFloat(n + "DirRange", 0f); d.indirectRange = s.GetFloat(n + "IndirRange", 0f);
                    d.indirectColor = s.GetColor(n + "IndirColor", ColorValue.White, out d.indirectStrength);
                    float ib = s.GetFloat(n + "IndirBorder", 0.5f), iw = s.GetFloat(n + "IndirBlur", 0.1f);
                    d.indirectMin = Mathf.Clamp01(ib - iw / 2f); d.indirectMax = Mathf.Clamp01(ib + iw / 2f);
                }
                m.rims.Add(r);
            }
            if (s.GetFloat("_PerMaterialEnableDepthTextureRimLightAndShadow", 1f) == 0f) return;
            float usage = s.GetFloat("_DepthTexRimLightUsage", 1f);
            if (usage > 0f)
            {
                // About as bright as a rim with this much: q7 §5.17.
                m.extra.depthRim = new DepthRimBlock { color = s.GetColor("_DepthTexRimLightTintColor", ColorValue.White, out _), strength = usage * s.GetFloat("_DepthTexRimLightIntensity", 1.5f) / 6f };
                Note(F.DepthRim, null, "_DepthTexRimLightUsage", code: "needsDepth");
            }
            if (s.GetFloat("_DepthTexShadowUsage", 1f) > 0f) Unsupported("depthShadow", "_DepthTexShadowUsage");
        }

        // ── Emission ──

        void Emission(bool dark = false)
        {
            var color = s.GetColor("_EmissionColor", ColorValue.Black, out _); float strength = s.GetFloat("_EmissionIntensity", 1f);
            if (!dark)
            {
                bool on = On("_UseEmission");
                color *= strength; strength = 1f;
                if (!on || color.IsBlack)
                {
                    DarkReader.Read(s, m, _result.report, !on, on ? (System.Func<EmissionBlock, bool>)null : x => DarkReader.IsSetUp(x, s, "_EmissionColor", ColorValue.Black), () => Emission(true), "_UseEmission");
                    return;
                }
            }
            Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor");
            var e = new EmissionBlock { color = color, strength = strength, fadeWithAlpha = true, gi = s.GlobalIllumination };
            e.map = Tex("_EmissionMap", TexRole.Color);
            if (e.map != null)
            {
                Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap");
                Own(e.map, "_EmissionMapTilingXyOffsetZw");
                var scroll = s.GetVector("_EmissionMapUVScrollSpeed", Vector4.zero);
                e.map.transform.scroll = new Vector2(scroll.x, scroll.y);
                if (s.GetFloat("_EmissionMapUseSingleChannelOnly", 0f) != 0f)
                {
                    e.mask = new ScalarInput { tex = e.map, weights = s.GetVector("_EmissionMapSingleChannelMask", new Vector4(0f, 1f, 0f, 0f)) };
                    e.map = null;
                }
            }
            e.albedoTint = Mathf.Clamp01(Number("_MultiplyBaseColorToEmissionColor", 0f, F.Emission, nameof(EmissionBlock.albedoTint)));
            var mask = Mask("_EmissionMaskMap", "_EmissionMaskMapChannelMask", new Vector4(0f, 1f, 0f, 0f), "_EmissionMaskMapInvertColor", "_EmissionMaskMapRemapStart", "_EmissionMaskMapRemapEnd");
            if (mask != null)
            {
                Note(F.EmissionMask, nameof(EmissionBlock.mask), "_EmissionMaskMap");
                if (e.mask == null) e.mask = mask; else e.mask.times = mask;
            }
            if (s.GetFloat("_MultiplyLightColorToEmissionColor", 0f) > 0f) Unsupported("emissionLight", "_MultiplyLightColorToEmissionColor");
            if (On("_EnableEmissionAnimTintRampMap") && Tex("_EmissionAnimTintRampMap", TexRole.Color) is TexInput ramp)
            {
                ramp.uvBase = UvBase.Raw;
                e.colorOverTime = ramp; e.colorOverTimeSpeed = s.GetFloat("_EmissionAnimTintRampMapSpeed", 1f);
                Note(F.Emission, nameof(EmissionBlock.colorOverTime), "_EmissionAnimTintRampMap");
            }
            m.emissions.Add(e);
        }

        // ── Outline ──

        void Outline()
        {
            if (s.GetFloat("_RenderOutline", 1f) == 0f || !s.PassEnabled("NiloToonOutline")) return;
            float width = s.GetFloat("_OutlineWidth", 0.5f) * s.GetFloat("_OutlineWidthExtraMultiplier", 1f) * NiloToonWriter.OutlineUnit;
            if (width <= 0f) return;
            var o = m.outline = new OutlineBlock { width = width, space = OutlineSpace.World };
            Note(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            if (s.GetFloat("_OutlineUniformLengthInViewSpace", 0f) != 0f)
            {
                // The same width on screen: as a share of the screen height, at one metre with a 60° view.
                o.space = OutlineSpace.Screen; o.width = width / 1.1547f;
                Note(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineUniformLengthInViewSpace", code: "outlineScreen");
            }
            o.nearFade = Mathf.Clamp01(s.GetFloat("_OutlineApplyAutoWidthAdjustment", 1f));
            o.nearFadeDistance = 1f;
            if (o.nearFade > 0f) Note(F.Outline, nameof(OutlineBlock.nearFade), "_OutlineApplyAutoWidthAdjustment", code: "outlineNear");
            if (On("_UseOutlineWidthTex") && s.GetTexture("_OutlineWidthTex", TexRole.Data, UvBase.Raw, false) is TexInput mask)
            {
                // The raw UV0, not after _BaseMap_ST.
                var st = s.GetVector("_OutlineWidthTexTilingXyOffsetZw", new Vector4(1f, 1f, 0f, 0f));
                mask.transform.tiling = new Vector2(st.x, st.y); mask.transform.offset = new Vector2(st.z, st.w);
                o.mask = new ScalarInput { tex = mask, weights = s.GetVector("_OutlineWidthTexChannelMask", new Vector4(0f, 1f, 0f, 0f)) };
                Note(F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineWidthTex");
            }
            if (s.GetFloat("_UseOutlineWidthMaskFromVertexColor", 0f) != 0f)
            {
                var v = s.GetVector("_OutlineWidthMaskFromVertexColor", new Vector4(0f, 1f, 0f, 0f));
                o.vertexWidth = v.x > 0.5f ? VertexChannel.R : v.y > 0.5f ? VertexChannel.G : v.z > 0.5f ? VertexChannel.B : v.w > 0.5f ? VertexChannel.A : VertexChannel.None;
                Note(F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_OutlineWidthMaskFromVertexColor");
            }

            float replace = s.GetFloat("_OutlineUseReplaceColor", 0f), before = s.GetFloat("_OutlinePreLightingReplaceColor", 0f) == 0f ? 0f : s.GetFloat("_OutlineUsePreLightingReplaceColor", 0f);
            var tint = s.GetColor("_OutlineTintColor", new ColorValue(0.25f, 0.25f, 0.25f), out _);
            if (replace >= 0.5f) { o.color = s.GetColor("_OutlineReplaceColor", ColorValue.White, out _); o.albedoTint = 0f; o.lit = 0f; Note(F.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineUseReplaceColor", code: replace < 1f ? "outlineTint" : null); }
            else if (before >= 0.5f) { o.color = s.GetColor("_OutlinePreLightingReplaceColor", ColorValue.White, out _) * tint; o.albedoTint = 0f; o.lit = 1f; Note(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineUsePreLightingReplaceColor", code: before < 1f ? "outlineTint" : null); }
            else { o.color = tint; o.albedoTint = 1f; o.lit = 1f; Note(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineTintColor", code: replace > 0f || before > 0f ? "outlineTint" : null); }
            Note(F.Outline, nameof(OutlineBlock.color), "_OutlineTintColor");
            if (On("_UseOutlineTintColorMap") && Tex("_OutlineTintColorMap", TexRole.Color) is TexInput map) { o.map = map; Note(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTintColorMap"); }
            // The shader's own default pushes a tenth of a millimetre: that counts as none.
            float z = s.GetFloat("_OutlineZOffset", 0.0001f);
            o.depthOffset = z <= NiloToonWriter.OutlineZDefault + 1e-6f ? 0f : z;
            if (o.depthOffset > 0f) Note(F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_OutlineZOffset");
            if (On("_UseOutlineZOffsetTex") || s.GetFloat("_OutlineBaseZOffset", 0f) != 0f) Unsupported("zOffset", "_OutlineBaseZOffset");
            int compare = s.GetInt("_StencilCompOutline", 0);
            if (compare != 0 && (compare != s.GetInt("_StencilComp", 0) || s.GetInt("_StencilPassOutline", 0) != s.GetInt("_StencilPass", 0)))
            {
                o.stencil = new StencilBlock { reference = s.GetInt("_StencilRef", 0), readMask = 127, writeMask = 127, compare = (CompareFunction)compare, pass = (StencilOp)s.GetInt("_StencilPassOutline", 0) };
                Note(F.SurfaceStencil, nameof(OutlineBlock.stencil), "_StencilCompOutline");
            }
        }

        // ── What the model does not have ──

        void Rest()
        {
            if (s.GetFloat("_IsSkin", 0f) != 0f) Unsupported("skin", "_IsSkin");
            if (On("_EnablePerMaterialDissolve") && Mask("_PerMaterialDissolveThresholdMap", "_PerMaterialDissolveThresholdMapChannelMask", new Vector4(0f, 1f, 0f, 0f), "_PerMaterialDissolveThresholdMapInvertColor") is ScalarInput map)
            {
                m.dissolve = new DissolveBlock { map = map, amount = Mathf.Clamp01(s.GetFloat("_PerMaterialDissolveCutoff", -1f)), edgeWidth = s.GetFloat("_PerMaterialDissolveEdgeWidth", 0.05f), edgeColor = s.GetColor("_PerMaterialDissolveEdgeColor", ColorValue.Black, out _) };
                Note(F.Dissolve, null, "_EnablePerMaterialDissolve", code: "dissolveEdge");
            }
            if (On("_EnableFur")) Unsupported("fur", "_EnableFur");
            if (On("_UseNiloGlitter")) Unsupported("glitter", "_UseNiloGlitter");
            if (On("_UseNiloAudioLink")) Unsupported("audioLink", "_UseNiloAudioLink");
            if (On("_EnableDynamicEyeFeature")) Unsupported("dynamicEye", "_EnableDynamicEyeFeature");
            if (On("_RenderScreenSpaceOutline") || On("_RenderScreenSpaceOutlineV2")) Unsupported("screenOutline", "_RenderScreenSpaceOutline");
            for (int i = 1; i <= 10; i++) if (On($"_BaseMapStackingLayer{i}Enable")) NiloToonLayers.Read(s, m, _result, i);
        }
    }
}
