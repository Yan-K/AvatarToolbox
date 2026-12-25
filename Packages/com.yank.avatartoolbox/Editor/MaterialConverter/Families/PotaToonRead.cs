using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>PotaToon → model (q8 §B3–§B7, §B10). Every texture starts from the raw UV; those with an ST of their own keep it in their transform, the others have none.
    /// Not in the model (q8 §B11): the midtone band, the darkness mode of the indirect light, the indirect light strength, the character shadow, the screen rim, the color adjustment of the shadow texture,
    /// the outline's position mode and normal map, the eye's exposure, highlight and refraction, and the gem's and fur's own shape settings. Those that are on go to extra.unsupported.</summary>
    internal sealed class PotaToonReader
    {
        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly ReadResult _result;
        readonly PotaKind _kind;
        TexInput _main;                                            // most textures are sampled with its sampler

        public PotaToonReader(IMaterialAccess source, ReadResult result, PotaKind kind) { s = source; _result = result; m = result.model; _kind = kind; }

        bool Simple => _kind == PotaKind.Simple;
        bool Toon => _kind == PotaKind.Toon || _kind == PotaKind.Simple;

        public void Read()
        {
            Surface();
            Base();
            switch (_kind)
            {
                case PotaKind.Eye: Alpha(); EyeLight(); break;
                case PotaKind.Gem: Normal(); Alpha(); GemBody(); Rim(); Matcaps(4); Glitter(); Shared(); break;
                case PotaKind.Fur: Shade(); Rim(); Fur(); Shared(); break;
                default:
                    Normal(); Alpha(); Shade(); Specular(); Rim(); Matcaps(Simple ? 2 : 8); Emission(); Outline(); Shared();
                    if (!Simple) { Glitter(); Hair(); Refraction(); }
                    break;
            }
            if (s.GetInt("_DebugFaceSDF", 0) != 0) Unsupported("debugMode", "_DebugFaceSDF");
        }

        // ── Values ──

        void Note(F field, string member, string property, int index = -1, string code = null) => _result.report.Add(new ReportEntry
        {
            field = field, index = index, member = member, property = property, isDefault = property != null && s.IsDefault(property),
            grade = code == null ? Grade.Exact : Grade.Approx, code = code
        });

        void Warn(string code, string property, params string[] args) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, property = property, code = code, args = args });

        void Unsupported(string id, string property) { if (!m.extra.unsupported.Any(u => u.id == id)) m.extra.unsupported.Add(new FeatureNote { id = id, property = property }); }

        /// <summary>Settings of something that is on, but that the model has no field for: they count as lost when they are not what the writer leaves them at.</summary>
        void Details(string id, params (string property, float usual)[] settings)
        {
            foreach (var (property, usual) in settings) if (s.Has(property) && Mathf.Abs(s.GetFloat(property, usual) - usual) > 1e-4f) { Unsupported(id, property); return; }
        }

        float Number(string property, float fallback, F field, string member, int index = -1) { Note(field, member, property, index); return s.GetFloat(property, fallback); }
        bool On(string property, int fallback = 0) => s.GetInt(property, fallback) > 0;

        /// <summary>The UV set a property picks; Simple always takes the first.</summary>
        UvSource UvOf(string selector) => Simple || selector == null ? UvSource.Uv0 : (UvSource)Mathf.Clamp(s.GetInt(selector, 0), 0, 3);

        /// <param name="st">The shader applies the texture's own ST.</param>
        /// <param name="uv">The property that picks its UV set; null = the first one.</param>
        TexInput Tex(string property, TexRole role, bool st, string uv)
        {
            var t = s.GetTexture(property, role, UvBase.Raw, st);
            if (t == null) return null;
            t.uv = UvOf(uv);
            if (_main?.texture != null && property != "_FaceSDFTex" && property != "_OutlineWidthMask") { t.wrapU = _main.wrapU; t.wrapV = _main.wrapV; t.filter = _main.filter; }
            return t;
        }

        ScalarInput Mask(string property, string channel, int usual, bool st, string uv)
        {
            var t = Tex(property, TexRole.Data, st, uv);
            return t == null ? null : ScalarInput.From(t, channel == null ? usual : Mathf.Clamp(s.GetInt(channel, usual), 0, 3));
        }

        static ColorValue Divide(ColorValue a, ColorValue b) => new ColorValue(b.r > 1e-4f ? a.r / b.r : 0f, b.g > 1e-4f ? a.g / b.g : 0f, b.b > 1e-4f ? a.b / b.b : 0f);

        // ── Surface ──

        void Surface()
        {
            var sf = m.surface;
            sf.cull = (CullMode)s.GetInt("_Cull", 2);
            if (sf.cull != CullMode.Back) Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            Blending.Coverage(sf, s, known: false);
            if (_kind == PotaKind.Fur)
            {
                // The body is always opaque; Transparent only fades the tips.
                float clip = s.GetFloat("_AlphaClip", -1f);
                if (clip != 0f) { sf.mode = SurfaceMode.Cutout; sf.cutoff = Mathf.Clamp01(Number("_Cutoff", 0.5f, F.SurfaceCutout, nameof(SurfaceBlock.cutoff))); }
                if (s.GetInt("_SurfaceType", 1) == 3) Unsupported("furDetails", "_SurfaceType");
                sf.castShadow = s.PassEnabled("ShadowCaster");
                return;
            }

            int type = Mathf.Clamp(s.GetInt("_SurfaceType", _kind == PotaKind.Gem ? 2 : 0), 0, 3);
            if (Simple && type == 2) type = 3;
            bool blends = Simple ? type == 3 : type >= 2;
            sf.srcColor = (BlendMode)s.GetInt("_SrcBlend", 1); sf.dstColor = (BlendMode)s.GetInt("_DstBlend", 0);
            sf.srcAlpha = (BlendMode)s.GetInt("_SrcBlendAlpha", 1); sf.dstAlpha = (BlendMode)s.GetInt("_DstBlendAlpha", 10);
            if (!blends)
            {
                sf.mode = type == 1 ? SurfaceMode.Cutout : SurfaceMode.Opaque;
                (sf.srcColor, sf.dstColor, sf.srcAlpha, sf.dstAlpha) = (BlendMode.One, BlendMode.Zero, BlendMode.One, BlendMode.Zero);
            }
            else sf.mode = ModeOf(sf.srcColor, sf.dstColor, type == 2 && !Simple);
            Blending.Mark(sf, false);

            // Toon, Eye and Gem clip by the queue (_ALPHATEST_ON); the cutoff counts as 0 from Refraction on, but the shadow still takes it.
            bool clips = Simple ? type != 0 : s.Keyword("_ALPHATEST_ON");
            float cutoff = Mathf.Clamp01(s.GetFloat("_Cutoff", 0.5f));
            if (clips && type == 1) { sf.cutoff = cutoff; Note(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            if (blends) { sf.shadowCutoff = cutoff; Note(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SurfaceType"); }
            if (clips && type == 1 && sf.mode == SurfaceMode.Cutout) Note(F.SurfaceCutout, nameof(SurfaceBlock.mode), "_SurfaceType");

            sf.zWrite = s.GetInt("_ZWriteMode", blends ? 0 : 1) != 0;
            sf.zTest = (CompareFunction)s.GetInt("_ZTest", 4);
            sf.castShadow = _kind == PotaKind.Toon || Simple ? s.PassEnabled("ShadowCaster") : _kind != PotaKind.Gem && _kind != PotaKind.Eye;
            var stencil = new StencilBlock
            {
                reference = s.GetInt("_StencilRef", 0), compare = (CompareFunction)s.GetInt("_StencilComp", 0),
                pass = (StencilOp)s.GetInt("_StencilPass", 0), fail = (StencilOp)s.GetInt("_StencilFail", 0), zFail = (StencilOp)s.GetInt("_StencilZFail", 0)
            };
            // Comp 0 (Disabled) is what the shader has when nobody set it: no stencil test.
            if (stencil.compare == CompareFunction.Disabled) stencil.compare = CompareFunction.Always;
            if (!stencil.IsDefault) { sf.stencil = stencil; Note(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef"); }

            // The queue as drawn; the standard one is that of the surface type.
            int queue = s.RenderQueue;
            sf.queueOffset = queue < 0 ? 0 : queue - PotaToonState.AutoQueue(type);
            if (sf.queueOffset != 0) Note(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_AutoRenderQueue");
            bool test = s.Keyword("_ALPHATEST_ON"), transparent = s.Keyword("_SURFACE_TYPE_TRANSPARENT");
            bool expectTest = Simple ? type != 0 : queue >= 2450, expectTransparent = Simple ? type == 3 : queue > 2500;
            if (test != expectTest || transparent != expectTransparent) Warn("keywordMismatch", "_SurfaceType", test != expectTest ? "_ALPHATEST_ON" : "_SURFACE_TYPE_TRANSPARENT");
        }

        /// <summary>The mode of the blend factors. One, Zero of Refraction: the shader mixes the background itself, by alpha.</summary>
        static SurfaceMode ModeOf(BlendMode src, BlendMode dst, bool refraction)
        {
            if (src == BlendMode.One && dst == BlendMode.Zero) return refraction ? SurfaceMode.Transparent : SurfaceMode.Opaque;
            if (src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Transparent;
            if (src == BlendMode.One && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.PremultipliedTexture;
            if ((src == BlendMode.SrcAlpha || src == BlendMode.One) && dst == BlendMode.One) return SurfaceMode.Additive;
            if (src == BlendMode.DstColor && dst == BlendMode.Zero) return SurfaceMode.Multiply;
            return SurfaceMode.Custom;
        }

        // ── Base color ──

        void Base()
        {
            var b = m.baseColor;
            s.GetTiling("_MainTex", out m.mainUv.tiling, out m.mainUv.offset);
            if (m.mainUv.tiling != Vector2.one || m.mainUv.offset != Vector2.zero) Note(F.MainUvTiling, null, "_MainTex_ST");
            b.map = s.GetTexture("_MainTex", TexRole.Color, UvBase.Main, false);
            if (b.map != null)
            {
                b.map.uv = UvOf(_kind == PotaKind.Eye || _kind == PotaKind.Fur ? null : "_BaseMapUV");
                Note(F.BaseMap, nameof(BaseBlock.map), "_MainTex");
                if (b.map.uv != UvSource.Uv0) Note(F.TexUvSet, nameof(TexInput.uv), "_BaseMapUV");
            }
            _main = b.map;
            b.color = s.GetColor("_BaseColor", ColorValue.White, out b.opacity);
            Note(F.BaseColor, nameof(BaseBlock.color), "_BaseColor");
            if (_kind == PotaKind.Fur) b.opacity = 1f;
            b.ignoreMapAlpha = m.surface.mode == SurfaceMode.Opaque && m.surface.cutoff == null;
            if (Toon && On("_UseVertexColor"))
            {
                b.vertexColor = b.vertexAlpha = 1f;
                Note(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_UseVertexColor");
            }
            if (_kind == PotaKind.Eye) b.color *= Mathf.Max(1f, s.GetFloat("_Exposure", 1f));
            if (_kind != PotaKind.Fur) Adjust(b);
        }

        /// <summary>Hue (±1 = ±180°) → saturation around Rec.709 luma → contrast in LogC (q8 §B3).</summary>
        void Adjust(BaseBlock b)
        {
            float hue = s.GetFloat("_BaseMapHue", 0f), saturation = s.GetFloat("_BaseMapSaturation", 0f), contrast = s.GetFloat("_BaseMapContrast", 0f);
            if (Mathf.Abs(hue) + Mathf.Abs(saturation) + Mathf.Abs(contrast) > 1e-6f)
            {
                var a = b.adjust = new AdjustBlock();
                if (hue != 0f) { a.ops.Add(new ColorOp { kind = ColorOpKind.HueHsv, amount = hue * 180f }); Note(F.BaseAdjust, nameof(AdjustBlock.ops), "_BaseMapHue"); }
                if (saturation != 0f) { a.ops.Add(new ColorOp { kind = ColorOpKind.SaturationLuma, amount = Mathf.Max(0f, 1f + saturation) }); Note(F.BaseAdjust, nameof(AdjustBlock.ops), "_BaseMapSaturation"); }
                if (contrast != 0f) { a.ops.Add(new ColorOp { kind = ColorOpKind.Contrast, amount = Mathf.Max(0f, 1f + contrast) }); Note(F.BaseAdjust, nameof(AdjustBlock.ops), "_BaseMapContrast", code: "contrastCurve"); }
                // The gem adjusts the tinted color.
                if (_kind == PotaKind.Gem && !b.color.Equals(ColorValue.White)) Note(F.BaseAdjust, nameof(AdjustBlock.ops), "_BaseColor", code: "adjustAfterTint");
                if (_kind == PotaKind.Toon)
                {
                    var mask = Mask("_ColorGradingMask", null, 0, true, "_ColorGradingMaskUV");
                    if (mask != null)
                    {
                        if (On("_ColorGradingMaskReversed")) { mask.scale = -1f; mask.offset = 1f; }
                        a.mask = mask;
                        Note(F.BaseAdjust, nameof(AdjustBlock.mask), "_ColorGradingMask");
                    }
                }
            }
            if (Toon && Mathf.Abs(s.GetFloat("_ShadeMapHue", 0f)) + Mathf.Abs(s.GetFloat("_ShadeMapSaturation", 0f)) + Mathf.Abs(s.GetFloat("_ShadeMapContrast", 0f)) > 1e-6f)
                Unsupported("shadeAdjust", "_ShadeMapHue");
        }

        /// <summary>Alpha Mask (from lilToon, q8 §C): Replace, Multiply, Add, Subtract of saturate(mask × scale + value); Clipping cuts where the mask is below its own cutoff.</summary>
        void Alpha()
        {
            int mode = s.GetInt("_AlphaMaskMode", 1);
            if (mode <= 0) return;
            var mask = Mask("_ClippingMask", "_ClippingMaskCH", 1, true, _kind == PotaKind.Eye ? null : "_ClippingMaskUV");
            if (mode == 1)
            {
                float cutoff = s.GetFloat("_ClippingMaskCutoff", 0.5f);
                if (mask == null ? cutoff <= 1f : cutoff <= 0f) return;
                var sf = m.surface;
                mask ??= ScalarInput.Const(1f);
                if (sf.mode == SurfaceMode.Opaque)
                {
                    sf.mode = SurfaceMode.Cutout; sf.cutoff = cutoff;
                    m.alpha = new AlphaBlock { mask = mask, combine = AlphaCombine.Replace };
                    Note(F.AlphaMask, nameof(AlphaBlock.mask), "_ClippingMask");
                }
                else
                {
                    m.alpha = new AlphaBlock { mask = mask, combine = AlphaCombine.Multiply };
                    Note(F.AlphaMask, nameof(AlphaBlock.mask), "_ClippingMaskCutoff", code: "clipTwice");
                }
                return;
            }
            float scale = s.GetFloat("_AlphaMaskScale", 1f), value = s.GetFloat("_AlphaMaskValue", 0f);
            var input = mask ?? ScalarInput.Const(1f);
            input.scale = scale; input.offset = value;
            m.alpha = new AlphaBlock { mask = input, combine = mode == 2 ? AlphaCombine.Replace : mode == 3 ? AlphaCombine.Multiply : mode == 4 ? AlphaCombine.Add : AlphaCombine.Subtract };
            Note(F.AlphaMask, nameof(AlphaBlock.combine), "_AlphaMaskMode");
            if (mask != null) Note(F.AlphaMask, nameof(AlphaBlock.mask), "_ClippingMask");
        }

        void Normal()
        {
            if (!On("_UseNormalMap")) return;
            var map = Tex("_NormalMap", TexRole.Normal, true, "_NormalMapUV");
            if (map == null) return;
            m.normal = new NormalBlock { srpScale = true, first = new NormalLayer { map = map, scale = Number("_BumpScale", 0f, F.NormalMap, nameof(NormalLayer.scale)) } };
            Note(F.NormalMap, nameof(NormalLayer.map), "_NormalMap");
        }

        // ── Light and shadow ──

        void Shade()
        {
            var l = m.lighting;
            l.model = LightingModel.Toon;
            float step = s.GetFloat("_BaseStep", _kind == PotaKind.Fur ? 0.65f : 0.5f), soft = s.GetFloat("_StepSmoothness", _kind == PotaKind.Fur ? 0.1f : 0.01f);
            bool mid = _kind != PotaKind.Fur && On("_UseMidTone", 1);
            if (mid)
            {
                // The band is not in the model; its width still moves the border.
                soft *= Mathf.Clamp01(s.GetFloat("_MidWidth", 1f));
                Unsupported("midTone", "_UseMidTone");
            }
            bool receive = Receives();
            var color = s.GetColor("_ShadeColor", ColorValue.Gray(0.75f), out _);
            bool dark = Toon && On("_UseDarknessMode");

            // Darkness mode with the border from 0.5 to 1 is plain Lambert lighting (q8 §B9).
            if (dark && Mathf.Abs(step - 0.75f) < 1e-3f && Mathf.Abs(soft - 0.25f) < 1e-3f)
            {
                l.model = LightingModel.Lambert;
                l.receiveShadow = receive ? 1f : 0f;
                Note(F.LightingLambert, null, "_UseDarknessMode");
                return;
            }

            var shade = m.shade = new ToonShadeBlock { receiveMode = ShadowReceiveMode.AfterBorder, borderMapMode = BorderMapMode.MultiplyInput };
            var s1 = new ShadeStep { min = step - soft, max = step + soft, curve = EdgeCurve.Linear, strength = 1f, normalStrength = 1f, receiveShadow = receive ? 1f : 0f };
            Note(F.ShadeStep1, nameof(ShadeStep.min), "_BaseStep");
            Note(F.ShadeStep1, nameof(ShadeStep.max), "_StepSmoothness");
            Note(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), "_ReceiveLightShadow");

            // _ShadeColor takes the place of _BaseColor; without its own texture the main one is used, before the color adjustment.
            var map = On("_UseShadeMap") ? Tex("_ShadeMap", TexRole.Color, true, null) : null;
            if (map != null)
            {
                s1.source = ShadeSource.Map; s1.map = map; s1.color = color;
                Note(F.ShadeColorMap, nameof(ShadeStep.map), "_ShadeMap");
            }
            else
            {
                s1.source = ShadeSource.Albedo;
                s1.color = Divide(color, m.baseColor.color);
                Note(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_ShadeColor");
            }
            if (dark)
            {
                // Black only for direct light; the ambient light keeps _ShadeColor.
                s1.color = ColorValue.Black;
                Note(F.ShadeStep1, nameof(ShadeStep.color), "_UseDarknessMode", code: "fadeBlack");
            }
            if (m.baseColor.adjust != null && map == null) Note(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_BaseMapHue", code: "adjustTint");

            var ao = Mask("_ShadowBorderMask", "_AOMapCH", 1, false, null);
            if (ao != null && (_kind != PotaKind.Fur || On("_UseAOMap")))
            {
                // It takes its own border and is multiplied in, instead of moving the one of the light.
                s1.borderMap = ao;
                Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadowBorderMask", code: "borderMapClose");
            }
            shade.steps.Add(s1);

            // Black = no shadow. It does nothing when neither shadow is received (q8 §B0 14), or in Simple.
            bool exclusion = (On("_UseFaceSDFShadow") && !Simple) || receive;
            var mask = !Simple && exclusion && (_kind != PotaKind.Fur || On("_UseShadowExclusionMask")) ? Mask("_ShadowExclusionMask", null, 0, true, null) : null;
            if (mask != null)
            {
                if (On("_ShadowExclusionMaskReversed")) { mask.scale = -1f; mask.offset = 1f; }
                shade.strength = mask;
                Note(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_ShadowExclusionMask");
            }
            if (_kind == PotaKind.Toon) Sdf(shade, soft);
        }

        /// <summary>Shadows of other objects or the character's own; the model has one switch for both.</summary>
        bool Receives()
        {
            bool others = On("_ReceiveLightShadow", 1), own = !On("_DisableCharShadow");
            // Face receives only its own: what the inspector sets for it, and what the writer sets for Face too.
            bool face = _kind == PotaKind.Toon && s.GetInt("_ToonType", 0) == 1 && own;
            if (others != own && !face) Unsupported("charShadow", others ? "_DisableCharShadow" : "_ReceiveLightShadow");
            return others || own;
        }

        void Sdf(ToonShadeBlock shade, float soft)
        {
            if (!On("_UseFaceSDFShadow") || !s.Keyword("_USE_FACE_SDF")) return;
            var map = Tex("_FaceSDFTex", TexRole.Data, true, "_FaceSDFUV");
            if (map == null) return;
            shade.sdf = new SdfShadeBlock
            {
                map = map, layout = SdfLayout.Mirrored, channel = Mathf.Clamp(s.GetInt("_FaceSDFTexCH", 0), 0, 3), reverse = On("_SDFReverse"),
                scale = 1f, offset = s.GetFloat("_SDFOffset", 0f), softness = Mathf.Max(soft, 1e-3f)
            };
            Note(F.ShadeSdf, nameof(SdfShadeBlock.map), "_FaceSDFTex");
            if (s.GetFloat("_SDFBlur", 0f) > 0f) Unsupported("maskBlur", "_SDFBlur");
        }

        /// <summary>The integers are on/off and the brightness of the indirect light; the rest is about the character shadow, the screen rim and the light of the volume.</summary>
        void Shared()
        {
            if (_kind != PotaKind.Eye) Details("indirectDimmer", ("_IndirectDimmer", 1f));
            Details("charShadow", ("_CharShadowType", 0f), ("_DepthBias", 0f), ("_NormalBias", 0f), ("_CharShadowSmoothnessOffset", 0f));
            if (On("_CharShadowType")) m.source.isFace = true;
            if (_kind == PotaKind.Toon && s.GetInt("_ToonType", 0) == 1) m.source.isFace = true;
        }

        void Specular()
        {
            var color = s.GetColor("_SpecularColor", ColorValue.Black, out float strength);
            if (strength <= 0f || color.Max <= 1e-5f) return;
            float p = s.GetFloat("_SpecularPower", 0.5f), soft = s.GetFloat("_SpecularSmoothness", 0.25f);
            // pow(N·H, 2^(10p + 1)) is pow(N·H, 1/(1 − smoothness)²).
            var t = m.toonSpec = new ToonSpecBlock
            {
                color = color, strength = strength, smoothness = ScalarInput.Const(1f - Mathf.Pow(2f, -(10f * p + 1f) / 2f)),
                min = Mathf.Clamp01(0.5f - soft), max = Mathf.Clamp01(0.5f + soft), shadowMask = 0f, fadeWithAlpha = true,
                map = Tex("_SpecularMap", TexRole.Color, false, "_SpecularMapUV"), mask = Mask("_SpecularMask", "_SpecularMaskCH", 1, false, "_SpecularMapUV")
            };
            Note(F.ToonSpec, nameof(ToonSpecBlock.color), "_SpecularColor");
            Note(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_SpecularPower");
            // It is part of the direct light, which the main texture multiplies afterwards.
            Note(F.ToonSpec, nameof(ToonSpecBlock.map), "_SpecularMap", code: "specAlbedo");
        }

        void Rim()
        {
            var color = s.GetColor("_RimColor", _kind == PotaKind.Fur ? new ColorValue(0.2f, 0.18f, 0.18f) : ColorValue.Black, out float strength);
            if (_kind == PotaKind.Gem && !On("_UseRim")) return;
            if (strength <= 0f || color.Max <= 1e-5f) return;
            float p = s.GetFloat("_RimPower", _kind == PotaKind.Fur ? 0.35f : _kind == PotaKind.Gem ? 0.25f : 0.5f), soft = s.GetFloat("_RimSmoothness", _kind == PotaKind.Fur ? 0.4f : _kind == PotaKind.Gem ? 0.05f : 0.25f);
            // It is multiplied by the light that already has the main color in it.
            var r = new RimBlock
            {
                color = color, strength = strength, blend = BlendKind.Add, order = LightOrder.AfterLighting, power = Mathf.Max(8f * p, 1e-4f),
                min = 0.5f - soft, max = 0.5f + soft, curve = EdgeCurve.Linear, lit = 1f, albedoTint = 1f, fadeWithAlpha = true
            };
            if (_kind != PotaKind.Fur) r.mask = Mask("_RimMask", "_RimMaskCH", _kind == PotaKind.Gem ? 0 : 1, false, "_RimMaskUV");
            Note(F.Rim, nameof(RimBlock.color), "_RimColor");
            Note(F.RimEdge, nameof(RimBlock.min), "_RimSmoothness");
            if (r.mask != null) Note(F.RimMask, nameof(RimBlock.mask), "_RimMask");
            m.rims.Add(r);
        }

        /// <summary>All the layers that multiply come first, then those that add (q8 §B3).</summary>
        void Matcaps(int count)
        {
            var add = new System.Collections.Generic.List<MatcapBlock>();
            for (int i = 1; i <= count; i++)
            {
                string n = i == 1 ? "" : i.ToString();
                int mode = s.GetInt("_MatCapMode" + n, 0);
                float weight = s.GetFloat("_MatCapWeight" + n, 1f);
                if (mode <= 0 || weight <= 1e-5f) continue;
                var map = s.GetTexture("_MatCapTex" + n, TexRole.Color, UvBase.Raw, false);
                var color = s.GetColor("_MatCapColor" + n, ColorValue.White, out float a);
                if (_kind == PotaKind.Gem && !s.Has("_MatCapColor" + n)) a = 0f;
                bool multiply = mode == 2;
                if (map == null && !multiply && (color.IsBlack || a <= 0f)) continue;
                // Without a texture it samples white.
                map ??= new TexInput { texture = Texture2D.whiteTexture, role = TexRole.Color };
                map.uv = UvSource.MatCap; map.uvBase = UvBase.Raw; map.transform = new UvTransform();
                string channel = _kind == PotaKind.Gem && i == 1 ? "_MatCapMaskCH" : "_MatCapMaskCH" + i;
                float dimmer = multiply ? 0f : Mathf.Clamp01(s.GetFloat("_MatCapLightingDimmer" + n, _kind == PotaKind.Gem ? 0f : 1f));
                var c = new MatcapBlock
                {
                    map = map, useMapAlpha = false, blend = multiply ? BlendKind.Multiply : BlendKind.Add, order = LightOrder.AfterLighting, up = MatcapUp.Camera,
                    color = multiply ? color * a : color, strength = multiply ? weight : weight * a, lit = dimmer, albedoTint = dimmer, fadeWithAlpha = true,
                    mask = Mask("_MatCapMask" + n, channel, 0, false, "_MatCapUV" + i)
                };
                int index = m.matcaps.Count + add.Count;
                Note(F.Matcap, nameof(MatcapBlock.map), "_MatCapTex" + n, index);
                if (multiply) m.matcaps.Add(c); else add.Add(c);
            }
            m.matcaps.AddRange(add);
        }

        void Emission(bool dark = false)
        {
            var color = s.GetColor("_EmissionColor", ColorValue.Black, out float strength);
            if (!dark && (strength <= 0f || color.Max <= 1e-5f))
            {
                // There is no switch, and black is also what a new material has.
                DarkReader.Read(s, m, _result.report, false, x => DarkReader.IsSetUp(x, s, "_EmissionColor", ColorValue.Black), () => Emission(true));
                return;
            }
            var e = new EmissionBlock { color = color, strength = strength, fadeWithAlpha = true, gi = s.GlobalIllumination };
            e.map = Tex("_EmissionMap", TexRole.Color, Simple, "_EmissionMapUV");
            if (!Simple) e.mask = Mask("_EmissionMask", "_EmissionMaskCH", 1, false, "_EmissionMapUV");
            Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor");
            if (e.map != null) Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap");
            if (e.mask != null) Note(F.EmissionMask, nameof(EmissionBlock.mask), "_EmissionMask");
            m.emissions.Add(e);
        }

        void Outline()
        {
            float width = s.GetFloat("_OutlineWidth", 0.1f);
            if (width <= 0f) return;
            var o = m.outline = new OutlineBlock { width = width * 0.001f, space = OutlineSpace.Object };
            Note(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            o.mask = Mask("_OutlineWidthMask", "_OutlineMaskCH", 1, true, "_OutlineMaskUV");
            if (o.mask != null) Note(F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineWidthMask");
            o.color = s.GetColor("_OutlineColor", ColorValue.Black, out _);
            Note(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");
            // The adjusted main texture, without _BaseColor.
            if (On("_BlendOutlineMainTex", 1) && m.baseColor.map != null)
            {
                o.map = m.baseColor.map.Clone(); o.adjust = m.baseColor.adjust;
                Note(F.OutlineMap, nameof(OutlineBlock.map), "_BlendOutlineMainTex");
            }
            o.lit = Mathf.Clamp01(s.GetFloat("_OutlineLightingDimmer", 1f));
            if (o.lit > 0f) Note(F.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineLightingDimmer", code: "outlineLight");
            // About the distance to the camera times the value in percent; at 1 m.
            o.depthOffset = s.GetFloat("_OutlineOffsetZ", 0f) * 0.01f;
            if (o.depthOffset != 0f) Note(F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_OutlineOffsetZ", code: "depthUnit");
            if (s.GetInt("_OutlineMode", 0) != 0) Unsupported("outlineMode", "_OutlineMode");
            if (On("_UseOutlineNormalMap")) Unsupported("outlineVector", "_UseOutlineNormalMap");
        }

        void Glitter()
        {
            if (!On("_UseGlitter") || !s.Keyword("_USE_GLITTER")) return;
            // Its result is added twice.
            var color = s.GetColor("_GlitterColor", ColorValue.White, out float strength) * 2f;
            var g = m.glitter = new GlitterBlock
            {
                color = color, strength = strength, map = Tex("_GlitterColorTex", TexRole.Color, false, "_GlitterMapUV"), uv = UvOf("_GlitterMapUV"),
                density = new Vector2(256f, 256f), size = Mathf.Sqrt(Mathf.Max(0f, s.GetFloat("_GlitterParticleSize", 0.16f))), contrast = s.GetFloat("_GlitterContrast", 50f),
                blinkSpeed = s.GetFloat("_GlitterBlinkSpeed", 0.1f), colorRandomness = s.GetFloat("_GlitterColorRandomness", 0f),
                lit = s.GetFloat("_GlitterEnableLighting", 1f), shadowMask = s.GetFloat("_GlitterShadowMask", 0f), albedoTint = s.GetFloat("_GlitterMainStrength", 0f),
                fadeWithAlpha = On("_GlitterApplyTransparency", 1)
            };
            Note(F.Glitter, nameof(GlitterBlock.color), "_GlitterColor");
            Details("glitterDetails", ("_GlitterAngleLimit", 0f), ("_GlitterLightDirection", 0f), ("_GlitterSensitivity", 100f), ("_GlitterPostContrast", 1f), ("_GlitterScaleRandomize", 0f), ("_GlitterNormalStrength", 1f), ("_GlitterBackfaceMask", 0f));
        }

        void Hair()
        {
            if (!On("_UseHairHighLight")) return;
            var map = Tex("_HairHighLightTex", TexRole.Color, true, "_HairHiMapUV");
            if (map == null) return;
            m.hairSpec = new HairSpecBlock { map = map, strength = s.GetFloat("_HairHiStrength", 1f), color = ColorValue.White };
            Note(F.HairSpec, nameof(HairSpecBlock.map), "_HairHighLightTex", code: "hairBand");
            Details("hairDetails", ("_ReverseHairHighLightTex", 0f), ("_HairHiUVOffset", 0f));
        }

        /// <summary>Only with _SurfaceType 2. The screen UV moves by the view direction along the object's axes, at most 0.01 (q8 §B3).</summary>
        void Refraction()
        {
            if (s.GetInt("_SurfaceType", 0) != 2) return;
            m.refraction = new RefractionBlock { strength = s.GetFloat("_RefractionWeight", 0f) * 0.01f, fresnelPower = 0f, blur = Mathf.Clamp01(s.GetFloat("_RefractionBlurStep", 0f) / 10f) };
            Note(F.Refraction, nameof(RefractionBlock.strength), "_RefractionWeight", code: "refractionClose");
        }

        // ── Eye, gem, fur ──

        /// <summary>(main color + highlight) × main light × exposure: no N·L and no shadow (q8 §B4).</summary>
        void EyeLight()
        {
            var l = m.lighting;
            l.model = LightingModel.Flat;
            l.min = Mathf.Clamp01(s.GetFloat("_MinIntensity", 0.1f));
            Note(F.LightingMinMax, nameof(LightingBlock.min), "_MinIntensity", code: "minLight");
            Note(F.LightingFlat, null, "_Exposure", code: "shadingClose");
            if (On("_UseHiLight") || On("_UseRefraction", 1) && s.GetFloat("_RefractionWeight", 0f) != 0f || s.GetFloat("_IndirectDimmer", 0f) != 0f) Unsupported("eyeDetails", "_UseHiLight");
        }

        /// <summary>Diffuse N·L × base strength, a clear coat, reflections and light through it, tinted by what it absorbs (q8 §B5).</summary>
        void GemBody()
        {
            m.lighting.model = LightingModel.Lambert;
            m.lighting.receiveShadow = Receives() ? 1f : 0f;
            float shine = Mathf.Clamp01(s.GetFloat("_GemShine", 0.5f)), ior = 1.02f + 1.4f * shine, f0 = Mathf.Pow((ior - 1f) / (ior + 1f), 2f);
            var p = m.pbr = new PbrBlock { metallic = ScalarInput.Const(0f), smoothness = ScalarInput.Const(1f - Mathf.Clamp01(s.GetFloat("_Roughness", 0.2f))), reflectance = f0 };
            Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness");
            // Light through it ≈ .9 × strength × lerp(.45, 1, 1 − F): that much less opaque, ignoring the tint (q8 §B10).
            float through = Mathf.Clamp01(s.GetFloat("_TransmissionStrength", 0.6f));
            m.baseColor.opacity *= Mathf.Clamp01(1f - 0.9f * through * (0.45f + 0.55f * (1f - f0)));
            Note(F.SurfaceTransparent, nameof(BaseBlock.opacity), "_TransmissionStrength", code: "refractionClose");
            Note(F.PbrReflectance, nameof(PbrBlock.reflectance), "_GemShine", code: "refractionClose");
            float coat = s.GetFloat("_ClearcoatIntensity", 0.4f);
            if (coat > 0f) { p.clearCoat = new ClearCoatBlock { strength = ScalarInput.Const(coat), smoothness = ScalarInput.Const(1f - Mathf.Clamp01(s.GetFloat("_ClearcoatRoughness", 0.05f))) }; Note(F.PbrClearCoat, nameof(PbrBlock.clearCoat), "_ClearcoatIntensity"); }

            var absorb = s.GetColor("_AbsorptionColor", new ColorValue(0.2f, 0.4f, 0.6f), out _);
            float thick = s.GetFloat("_Thickness", 1f);
            m.refraction = new RefractionBlock
            {
                strength = s.GetFloat("_RefractionStrength", 0.2f), fresnelPower = s.GetFloat("_RefractionFresnelPower", 1f), blur = Mathf.Clamp01(s.GetFloat("_RefractionBlurWeight", 0f)),
                color = new ColorValue(Mathf.Exp(-absorb.r * thick), Mathf.Exp(-absorb.g * thick), Mathf.Exp(-absorb.b * thick))
            };
            Note(F.Refraction, nameof(RefractionBlock.strength), "_RefractionStrength", code: "refractionClose");
            float particles = s.GetFloat("_ParticleIntensity", 0f);
            var particleColor = s.GetColor("_ParticleColor", ColorValue.White, out _);
            m.gem = new GemBlock { chromaticAberration = s.GetFloat("_ChromaticAberration", 0f), particleLoop = s.GetFloat("_ParticleLoop", 8f), particleColor = particleColor * particles };
            Note(F.Gem, nameof(GemBlock.chromaticAberration), "_ChromaticAberration");
            Unsupported("gemDetails", "_TransmissionStrength");
        }

        void Fur()
        {
            Vector3 direction = s.GetVector("_FurDirection", new Vector4(0f, 0f, 1f, 0f));
            int quality = s.GetInt("_FurQuality", 3);
            var f = m.fur = new FurBlock
            {
                length = s.GetFloat("_FurLength", 0.04f), direction = direction == Vector3.zero ? Vector3.forward : direction.normalized,
                directionMap = Tex("_FurDirectionMap", TexRole.Data, false, null), directionStrength = s.GetFloat("_FurDirectionStrength", 0f),
                lengthMask = Mask("_FurLengthMask", null, 0, true, null), mask = Mask("_FurMask", null, 0, false, null),
                gravity = s.GetFloat("_FurGravity", 0.55f), occlusion = s.GetFloat("_FurOcclusion", 0.55f), density = Mathf.Clamp(quality, 1, 3)
            };
            // The fur mask follows the main texture.
            if (f.mask != null) f.mask.tex.uvBase = UvBase.Main;
            if (f.directionMap != null) f.directionMap.uvBase = UvBase.Main;
            Note(F.Fur, nameof(FurBlock.length), "_FurLength", code: "furClose");
            Details("furDetails", ("_FurClump", 0.825f), ("_FurClumpTiling", 9f), ("_FurHairThickness", 0.8f), ("_FurCutoutLength", 0.5f));
            // A preset is the density; custom values are not in the model.
            if (quality < 1 || quality > 3 || PotaToonState.FurQuality(s.GetFloat("_FurDensity", 1f), s.GetFloat("_FurThickness", 0.2f), s.GetFloat("_FurHairCount", 4f), quality) != quality) Unsupported("furDetails", "_FurQuality");
            var tip = s.GetColor("_FurTipColor", new ColorValue(1.35f, 1.3f, 1.25f), out _);
            if (!s.IsDefault("_FurTipColor") && !tip.Equals(ColorValue.White)) Unsupported("furDetails", "_FurTipColor");
        }
    }
}
