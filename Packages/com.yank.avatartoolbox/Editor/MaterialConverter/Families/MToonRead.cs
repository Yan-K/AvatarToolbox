using UnityEngine;
using UnityEngine.Rendering;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>MToon → model (q6 §2, §3; model.md §2.2). Render state as it is drawn; textures as the next edit would switch their keywords.
    /// Not in the model: 0.x _OutlineScaledMaxDistance, the softer received shadow of 0.x, _MToonVersion, the debug modes, and that 1.0 shares _RimTex and _RimLightingMix between rim and MatCap.</summary>
    internal sealed class MToonReader
    {
        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly ReadResult _result;
        readonly bool _one;

        public MToonReader(IMaterialAccess source, ReadResult result, bool one) { s = source; _result = result; m = result.model; _one = one; }

        public void Read()
        {
            Keywords();
            Surface();
            Uv();
            Base();
            Normal();
            Light();
            Shade();
            Matcap();
            Rim();
            Emission();
            Outline();
            int debug = s.GetInt(_one ? "_M_DebugMode" : "_DebugMode", 0);
            if (debug != 0) m.extra.unsupported.Add(new FeatureNote { id = "debugMode", property = _one ? "_M_DebugMode" : "_DebugMode" });
        }

        // ── Values ──

        void Note(F field, string member, string property, int index = -1, string code = null) => _result.report.Add(new ReportEntry
        {
            field = field, index = index, member = member, property = property, isDefault = property != null && s.IsDefault(property),
            grade = code == null ? Grade.Exact : Grade.Approx, code = code
        });

        void Warn(string code, string property, params string[] args) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, property = property, code = code, args = args });

        float Number(string property, float fallback, F field, string member, int index = -1) { Note(field, member, property, index); return s.GetFloat(property, fallback); }

        TexInput Tex(string property, TexRole role) => s.GetTexture(property, role, UvBase.Main, false);

        bool Has(string property) => Tex(property, TexRole.Data) != null;

        /// <summary>Textures that only count with their keyword are read as the next edit will set it: by the textures.</summary>
        void Keywords()
        {
            void Expect(string keyword, bool expected, string property) { if (s.Keyword(keyword) != expected) Warn("keywordMismatch", property, keyword); }
            Expect("_NORMALMAP", Has("_BumpMap"), "_BumpMap");
            if (!_one) return;
            Expect("_MTOON_EMISSIVEMAP", Has("_EmissionMap"), "_EmissionMap");
            Expect("_MTOON_RIMMAP", Has("_MatcapTex") || Has("_RimTex"), Has("_MatcapTex") ? "_MatcapTex" : "_RimTex");
            Expect("_MTOON_PARAMETERMAP", Has("_ShadingShiftTex") || Has("_OutlineWidthTex") || Has("_UvAnimMaskTex"), "_ShadingShiftTex");
        }

        /// <summary>_RimColor is HDR in 0.x and not in 1.0, which only the shader can tell; without it the version decides.</summary>
        ValueEncoding RimEncoding => s.ShaderName != null ? ValueEncoding.Auto : _one ? ValueEncoding.Srgb : ValueEncoding.Linear;

        // ── Surface ──

        void Surface()
        {
            var sf = m.surface;
            string p = _one ? "_M_" : "_";
            sf.srcColor = (BlendMode)s.GetInt(p + "SrcBlend", 1); sf.dstColor = (BlendMode)s.GetInt(p + "DstBlend", 0);
            sf.srcAlpha = sf.srcColor; sf.dstAlpha = sf.dstColor;
            bool test = s.Keyword("_ALPHATEST_ON"), blend = s.Keyword("_ALPHABLEND_ON");
            // Without _ALPHABLEND_ON the shader gives out alpha 1.
            sf.mode = ModeOf(sf.srcColor, sf.dstColor, test, blend);
            Blending.Mark(sf, false);
            if (test) sf.cutoff = Mathf.Clamp01(Number("_Cutoff", 0.5f, F.SurfaceCutout, nameof(SurfaceBlock.cutoff)));
            if (sf.mode != SurfaceMode.Opaque) Note(sf.mode == SurfaceMode.Cutout ? F.SurfaceCutout : F.SurfaceTransparent, nameof(SurfaceBlock.mode), _one ? "_AlphaMode" : "_BlendMode");
            sf.zWrite = s.GetFloat(p + "ZWrite", 1f) != 0f;
            Blending.Coverage(sf, s, p + "AlphaToMask");
            sf.cull = (CullMode)s.GetInt(p + "CullMode", 2);
            if (sf.cull != CullMode.Back) Note(F.SurfaceCull, nameof(SurfaceBlock.cull), _one ? "_DoubleSided" : "_CullMode");
            sf.castShadow = s.PassEnabled("ShadowCaster");

            int said = _one ? s.GetInt("_AlphaMode", 0) : s.GetInt("_BlendMode", 0);
            var drawn = sf.mode == SurfaceMode.Opaque ? 0 : sf.mode == SurfaceMode.Cutout ? 1 : 2;
            if (!_one && said == 3) said = 2;
            if (said != drawn) Warn("modeMismatch", _one ? "_AlphaMode" : "_BlendMode");

            int queue = s.RenderQueue;
            bool blends = sf.mode != SurfaceMode.Opaque && sf.mode != SurfaceMode.Cutout;
            int offset = queue < 0 ? 0 : queue - MToonState.Queue(blends ? SurfaceMode.Transparent : sf.mode, blends && sf.zWrite == true);
            sf.queueOffset = offset;
            if (offset != 0) Note(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), _one ? "_RenderQueueOffset" : null);
        }

        static SurfaceMode ModeOf(BlendMode src, BlendMode dst, bool clips, bool alpha)
        {
            if (src == BlendMode.One && dst == BlendMode.Zero || !alpha && src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
            if (src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Transparent;
            if (src == BlendMode.One && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.PremultipliedTexture;
            if ((src == BlendMode.SrcAlpha || src == BlendMode.One) && dst == BlendMode.One) return SurfaceMode.Additive;
            if (src == BlendMode.OneMinusDstColor && dst == BlendMode.One || src == BlendMode.One && dst == BlendMode.OneMinusSrcColor) return SurfaceMode.SoftAdditive;
            if (src == BlendMode.DstColor && dst == BlendMode.SrcColor) return SurfaceMode.Multiply2x;
            if (src == BlendMode.DstColor && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha) || src == BlendMode.Zero && dst == BlendMode.SrcColor) return SurfaceMode.Multiply;
            return SurfaceMode.Custom;
        }

        // ── UV and base color ──

        void Uv()
        {
            var uv = m.mainUv;
            s.GetTiling("_MainTex", out uv.tiling, out uv.offset);
            if (uv.tiling != Vector2.one || uv.offset != Vector2.zero) Note(F.MainUvTiling, null, "_MainTex_ST");
            string x = _one ? "_UvAnimScrollXSpeed" : "_UvAnimScrollX", y = _one ? "_UvAnimScrollYSpeed" : "_UvAnimScrollY", turn = _one ? "_UvAnimRotationSpeed" : "_UvAnimRotation";
            uv.scroll = new Vector2(s.GetFloat(x, 0f), s.GetFloat(y, 0f));
            uv.rotationSpeed = s.GetFloat(turn, 0f) * 360f;
            if (!uv.HasMotion) return;
            Note(F.MainUvMotion, nameof(UvTransform.scroll), x);
            if (uv.rotationSpeed != 0f) Note(F.MainUvMotion, nameof(UvTransform.rotationSpeed), turn);
            // 1.0 reads its mask only with _MTOON_PARAMETERMAP; 0.x always, white without a texture.
            var mask = Tex(_one ? "_UvAnimMaskTex" : "_UvAnimMaskTexture", TexRole.Data);
            if (mask?.texture == null) return;
            m.uvMotionMask = ScalarInput.From(mask, _one ? 2 : 0);
            Note(F.MainUvMotion, nameof(MaterialModel.uvMotionMask), mask.sourceProperty);
        }

        void Base()
        {
            var b = m.baseColor;
            b.map = Tex("_MainTex", TexRole.Color);
            if (b.map != null) Note(F.BaseMap, nameof(BaseBlock.map), "_MainTex");
            b.color = s.GetColor("_Color", ColorValue.White, out b.opacity);
            Note(F.BaseColor, nameof(BaseBlock.color), "_Color");
            b.ignoreMapAlpha = m.surface.mode == SurfaceMode.Opaque;
        }

        void Normal()
        {
            var map = Tex("_BumpMap", TexRole.Normal);
            if (map == null) return;
            m.normal = new NormalBlock { first = new NormalLayer { map = map, scale = Number("_BumpScale", 1f, F.NormalMap, nameof(NormalLayer.scale)) } };
            Note(F.NormalMap, nameof(NormalLayer.map), "_BumpMap");
        }

        // ── Light and shadow ──

        void Light()
        {
            var l = m.lighting;
            l.model = LightingModel.Toon;
            if (_one) l.indirectFlatten = Mathf.Clamp01(Number("_GiEqualization", 0.9f, F.LightingFlat, nameof(LightingBlock.indirectFlatten)));
            else
            {
                l.indirectFlatten = 1f - Mathf.Clamp01(Number("_IndirectLightIntensity", 0.1f, F.LightingFlat, nameof(LightingBlock.indirectFlatten)));
                // Gray is the brightest channel here.
                l.monochrome = Mathf.Clamp01(s.GetFloat("_LightColorAttenuation", 0f));
                Note(F.LightingMonochrome, nameof(LightingBlock.monochrome), "_LightColorAttenuation", code: l.monochrome > 0f ? "grayFormula" : null);
                // The color never gets brighter than the lit color: min(col, lit).
                l.max = 1f;
                _result.report.Add(new ReportEntry { field = F.LightingMinMax, member = nameof(LightingBlock.max), isDefault = true });
            }
        }

        void Shade()
        {
            var b = m.shade = new ToonShadeBlock
            {
                receiveMode = _one ? ShadowReceiveMode.AfterBorder : ShadowReceiveMode.BeforeBorder,
                borderMapMode = _one ? BorderMapMode.AddToNdotL : BorderMapMode.MultiplyInput
            };
            var step = new ShadeStep { curve = EdgeCurve.Linear, strength = 1f, receiveShadow = 1f, normalStrength = 1f };
            if (_one)
            {
                float t = Number("_ShadingToonyFactor", 0.95f, F.ShadeStep1, nameof(ShadeStep.min)), shift = Number("_ShadingShiftFactor", -0.05f, F.ShadeStep1, nameof(ShadeStep.max));
                step.min = (t - shift) / 2f; step.max = 1f - (t + shift) / 2f;
            }
            else
            {
                float shift = Number("_ShadeShift", 0f, F.ShadeStep1, nameof(ShadeStep.min)), toony = Number("_ShadeToony", 0.9f, F.ShadeStep1, nameof(ShadeStep.max));
                step.min = (shift + 1f) / 2f; step.max = 1f - toony * (1f - shift) / 2f;
                // atten × lerp(1, atten, rate × tex): only the soft edge of a received shadow is darker.
                if (s.GetFloat("_ReceiveShadowRate", 1f) > 0f && !s.IsDefault("_ReceiveShadowRate") || Tex("_ReceiveShadowTexture", TexRole.Data) != null)
                    Note(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), "_ReceiveShadowRate", code: "shadowReceive");
            }

            // shade = _ShadeTex × _ShadeColor, a color of its own. The same texture as the main one is the main color times a ratio.
            string texName = _one ? "_ShadeTex" : "_ShadeTexture";
            var color = s.GetColor("_ShadeColor", _one ? ColorValue.White : new ColorValue(0.93f, 0.62f, 0.71f), out _);
            var map = Tex(texName, TexRole.Color);
            var main = m.baseColor;
            Note(F.ShadeColorMap, nameof(ShadeStep.color), "_ShadeColor");
            if (map?.texture != null && map.texture == main.map?.texture && main.color.r > 1e-4f && main.color.g > 1e-4f && main.color.b > 1e-4f)
            {
                step.source = ShadeSource.Albedo;
                step.color = new ColorValue(color.r / main.color.r, color.g / main.color.g, color.b / main.color.b);
                Note(F.ShadeColorAlbedo, nameof(ShadeStep.map), texName);
            }
            else
            {
                step.source = ShadeSource.Map; step.color = color; step.map = map;
                if (map != null) Note(F.ShadeColorMap, nameof(ShadeStep.map), texName);
            }

            if (_one)
            {
                var push = Tex("_ShadingShiftTex", TexRole.Data);
                if (push != null)
                {
                    step.borderMap = new ScalarInput { tex = push, weights = new Vector4(1f, 0f, 0f, 0f), scale = s.GetFloat("_ShadingShiftTexScale", 1f), clamp01 = false, sourceProperty = "_ShadingShiftTexScale" };
                    Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadingShiftTex");
                }
            }
            else
            {
                var grade = Tex("_ShadingGradeTexture", TexRole.Data);
                float rate = s.GetFloat("_ShadingGradeRate", 1f);
                if (grade != null && rate != 0f)
                {
                    step.borderMap = ScalarInput.From(grade, 0, rate, 1f - rate);
                    step.borderMap.sourceProperty = "_ShadingGradeRate";
                    Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadingGradeTexture");
                }
            }
            b.steps.Add(step);
        }

        // ── Effects ──

        void Matcap()
        {
            if (_one)
            {
                var rimTex = Tex("_RimTex", TexRole.Color);
                var map = Tex("_MatcapTex", TexRole.Color);
                var color = s.GetColor("_MatcapColor", ColorValue.Black, out _);
                if (map?.texture == null || color.IsBlack) return;
                var c = Block(map);
                c.color = color; c.up = MatcapUp.World;
                // Inside the rim: lit like it and masked by _RimTex.
                c.lit = Mathf.Clamp01(Number("_RimLightingMix", 1f, F.MatcapUnlit, nameof(MatcapBlock.lit)));
                if (rimTex != null) { c.mask = new ScalarInput { tex = rimTex, mode = MaskMode.Rgb, sourceProperty = "_RimTex" }; Note(F.MatcapMask, nameof(MatcapBlock.mask), "_RimTex"); }
                Note(F.Matcap, nameof(MatcapBlock.color), "_MatcapColor");
                m.matcaps.Add(c);
            }
            else
            {
                var map = Tex("_SphereAdd", TexRole.Color);
                if (map?.texture == null) return;
                var c = Block(map);
                c.lit = 0f; c.up = MatcapUp.Camera;
                Note(F.Matcap, nameof(MatcapBlock.map), "_SphereAdd");
                m.matcaps.Add(c);
            }
        }

        MatcapBlock Block(TexInput map)
        {
            map.uv = UvSource.MatCap; map.uvBase = UvBase.Raw; map.transform = new UvTransform();
            return new MatcapBlock { map = map, useMapAlpha = false, blend = BlendKind.Add, order = LightOrder.AfterLighting, fadeWithAlpha = true };
        }

        void Rim()
        {
            var color = s.GetColor("_RimColor", ColorValue.Black, out _, RimEncoding);
            if (color.IsBlack) return;
            var r = new RimBlock { color = color, blend = BlendKind.Add, order = LightOrder.AfterLighting, min = 0f, max = 1f, curve = EdgeCurve.Linear };
            Note(F.Rim, nameof(RimBlock.color), "_RimColor");
            r.power = Mathf.Max(Number("_RimFresnelPower", _one ? 5f : 1f, F.Rim, nameof(RimBlock.power)), 1e-4f);
            r.lift = Mathf.Clamp01(Number("_RimLift", 0f, F.RimEdge, nameof(RimBlock.lift)));
            r.lit = Mathf.Clamp01(Number("_RimLightingMix", _one ? 1f : 0f, F.RimUnlit, nameof(RimBlock.lit)));
            var map = _one ? Tex("_RimTex", TexRole.Color) : Tex("_RimTexture", TexRole.Color);
            if (map != null) { r.map = map; Note(F.RimMask, nameof(RimBlock.map), map.sourceProperty); }
            m.rims.Add(r);
        }

        void Emission(bool dark = false)
        {
            var color = s.GetColor("_EmissionColor", ColorValue.Black, out _);
            if (color.IsBlack && !dark)
            {
                // Black is the only way to switch it off, and also what a new material has.
                DarkReader.Read(s, m, _result.report, false, x => DarkReader.IsSetUp(x, s, "_EmissionColor", ColorValue.Black), () => Emission(true));
                return;
            }
            var e = new EmissionBlock { color = color, fadeWithAlpha = true };
            Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor");
            e.map = Tex("_EmissionMap", TexRole.Color);
            if (e.map != null) Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap");
            m.emissions.Add(e);
        }

        void Outline()
        {
            int mode = s.GetInt("_OutlineWidthMode", 0);
            if (_one)
            {
                if (s.Keyword("_MTOON_OUTLINE_WORLD") != (mode == 1) || s.Keyword("_MTOON_OUTLINE_SCREEN") != (mode == 2)) Warn("keywordMismatch", "_OutlineWidthMode", mode == 2 ? "_MTOON_OUTLINE_SCREEN" : "_MTOON_OUTLINE_WORLD");
            }
            else if (s.Keyword("MTOON_OUTLINE_WIDTH_WORLD") != (mode == 1) || s.Keyword("MTOON_OUTLINE_WIDTH_SCREEN") != (mode == 2)) Warn("keywordMismatch", "_OutlineWidthMode", mode == 2 ? "MTOON_OUTLINE_WIDTH_SCREEN" : "MTOON_OUTLINE_WIDTH_WORLD");
            float width = s.GetFloat("_OutlineWidth", _one ? 0f : 0.5f);
            if (mode != 1 && mode != 2 || width <= 0f) return;

            var o = m.outline = new OutlineBlock { space = mode == 1 ? OutlineSpace.World : OutlineSpace.Screen };
            // 1.0: meters, and a share of the screen height. 0.x: centimeters, and 1/200 of the screen height.
            o.width = _one ? width : mode == 1 ? width * 0.01f : width * 0.005f;
            Note(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            if (mode == 2) Note(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineWidthMode");
            if (!_one && mode == 2 && !s.IsDefault("_OutlineScaledMaxDistance")) Note(F.OutlineScreen, nameof(OutlineBlock.width), "_OutlineScaledMaxDistance", code: "outlineNear");
            var mask = Tex(_one ? "_OutlineWidthTex" : "_OutlineWidthTexture", TexRole.Data);
            if (mask != null) { o.mask = ScalarInput.From(mask, _one ? 1 : 0); Note(F.OutlineMask, nameof(OutlineBlock.mask), mask.sourceProperty); }
            o.color = s.GetColor("_OutlineColor", ColorValue.Black, out _);
            Note(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");

            // color × lerp(1, lit surface, mix): the lit surface is the main color times the light.
            float mix = _one || s.GetInt("_OutlineColorMode", 0) == 1 ? Mathf.Clamp01(s.GetFloat("_OutlineLightingMix", 1f)) : 0f;
            o.albedoTint = o.lit = mix;
            Note(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), _one ? "_OutlineLightingMix" : "_OutlineColorMode", code: mix > 0f && mix < 1f ? "outlineTint" : null);
            if (mix < 1f) Note(F.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineLightingMix");
        }
    }
}
