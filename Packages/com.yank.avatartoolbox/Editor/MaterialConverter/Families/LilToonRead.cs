using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Any lilToon material → model. What a shader does not have is not declared there and reads as off, so the same code reads them all; only Lite mixes its effects differently.
    /// The fallbacks are lilToon's own defaults: they count when the shader is gone and the file does not have the value.</summary>
    internal sealed class LilReader
    {
        readonly IMaterialAccess s;
        readonly LilShape shape;
        readonly MaterialModel m;
        readonly List<ReportEntry> _report;

        public LilReader(IMaterialAccess source, LilShape shape, ReadResult result) { s = source; this.shape = shape; m = result.model; _report = result.report; }

        /// <summary>The shader multiplies the color by alpha before it blends.</summary>
        bool Blends => shape.body == LilBody.Transparent && !shape.refraction;
        bool SeesAlpha => shape.body != LilBody.Opaque && !shape.gem;

        public void Read()
        {
            BaseColor();
            Surface();
            if (shape.fakeShadow)
            {
                m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f; m.lighting.vertexLights = 0f;
                Unsupported("fakeShadow", "_FakeShadowVector");
            }
            else
            {
                Lighting();
                if (shape.lite) Lite(); else Effects();
                if (shape.outline) Outline();
            }
            int queue = s.RenderQueue;
            m.surface.queueOffset = queue < 0 ? 0 : queue - LilToonFamily.StandardQueue(shape.fakeShadow ? shape : LilShape.For(m, shape.lite));
            if (m.surface.queueOffset != 0) Note(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
        }

        // ── Values ──

        void Note(F field, string member, string property, int index = -1, string code = null) => _report.Add(new ReportEntry
        {
            field = field, index = index, member = member, property = property, isDefault = property != null && s.IsDefault(property),
            grade = code == null ? Grade.Exact : Grade.Approx, code = code
        });

        void Unsupported(string id, string property) { if (!m.extra.unsupported.Any(u => u.id == id)) m.extra.unsupported.Add(new FeatureNote { id = id, property = property }); }

        /// <summary>Settings of something that is on, but that the model has no field for: they count as lost when they are not what the writer leaves them at.</summary>
        void Details(string id, params (string property, float usual)[] settings)
        {
            foreach (var (property, usual) in settings) if (s.GetFloat(property, usual) != usual) { Unsupported(id, property); return; }
        }

        bool On(string property) => s.GetFloat(property, 0f) != 0f;
        float Number(string property, float fallback, F field, string member, int index = -1) { Note(field, member, property, index); return s.GetFloat(property, fallback); }
        bool Flag(string property, bool fallback, F field, string member, int index = -1) => Number(property, fallback ? 1f : 0f, field, member, index) != 0f;

        ColorValue Color(string property, ColorValue fallback, float fallbackAlpha, out float alpha, F field, string member, int index = -1)
        {
            Note(field, member, property, index);
            var c = s.GetColor(property, fallback, out alpha);
            if (!s.Has(property)) alpha = fallbackAlpha;
            return c;
        }

        static ColorValue Stored(float r, float g, float b) => new ColorValue(Lin(r), Lin(g), Lin(b));
        static float Lin(float v) => PropertyEncoding.IsGammaProject ? v : Mathf.GammaToLinearSpace(v);

        // ── Textures ──

        // These have a sampler of their own; the next ones always repeat. The rest is read the way the main texture is set up.
        static readonly HashSet<string> s_ownSampler = new HashSet<string> { "_MainTex", "_Main2ndTex", "_Main3rdTex", "_EmissionMap", "_Emission2ndMap", "_OutlineTex" };
        static readonly HashSet<string> s_repeats = new HashSet<string>
        {
            "_Bump2ndMap", "_MatCapTex", "_MatCap2ndTex", "_ShadowStrengthMask", "_ShadowBorderMask", "_ShadowBlurMask", "_FurLengthMask", "_FurVectorTex", "_OutlineWidthMask", "_EmissionGradTex", "_Emission2ndGradTex"
        };

        /// <param name="uv">The _UVMode of the texture.</param>
        TexInput Tex(string property, TexRole role, LilSlot slot, F field, string member, int index = -1, int uv = 0)
        {
            bool onMain = slot == LilSlot.Main || slot == LilSlot.MainSt || slot == LilSlot.MainStill;
            var t = s.GetTexture(property, role, onMain ? UvBase.Main : UvBase.Raw, slot != LilSlot.Main && slot != LilSlot.MainStill);
            if (t == null) return null;
            Note(field, member, property, index);
            // The vertex stage does not move with the main texture.
            if (slot == LilSlot.MainStill && (m.mainUv.HasMotion || m.mainUv.rotation != 0f)) { t.uvBase = UvBase.Raw; t.transform = LilUv.St(m.mainUv); }
            if (!onMain) t.uv = uv == 4 ? UvSource.MatCap : (UvSource)Mathf.Clamp(uv, 0, 3);
            if (slot == LilSlot.RawMotion || slot == LilSlot.Layer) Motion(t.transform, property + "_ScrollRotate", slot);
            if (!t.transform.IsIdentity) Note(F.TexOwnTiling, null, property + "_ST", index);
            if (!s_ownSampler.Contains(property))
            {
                var main = s_repeats.Contains(property) ? null : m.baseColor.map?.texture;
                t.wrapU = main != null ? main.wrapModeU : TextureWrapMode.Repeat; t.wrapV = main != null ? main.wrapModeV : TextureWrapMode.Repeat;
                t.filter = main != null ? main.filterMode : FilterMode.Bilinear;
            }
            return t;
        }

        void Motion(UvTransform t, string property, LilSlot slot = LilSlot.RawMotion)
        {
            var v = s.GetVector(property, Vector4.zero);
            t.scroll = new Vector2(v.x, v.y);
            t.rotationSpeed = v.w * Mathf.Rad2Deg;
            // The layers have an angle of their own and don't look at this one.
            if (slot == LilSlot.Layer) t.order = UvOrder.RotateThenTile; else t.rotation = v.z * Mathf.Rad2Deg;
        }

        /// <summary>The alpha of a color texture is a strength in lilToon. Null when it has none.</summary>
        static ScalarInput AlphaOf(TexInput t) => t?.texture != null && ImportedAs.HasAlpha(t.texture) ? ScalarInput.From(t, 3) : null;

        /// <summary>A number times one channel of a texture.</summary>
        ScalarInput Value(string number, float fallback, string map, LilSlot slot, F field, string member, int channel = 0)
        {
            float k = Number(number, fallback, field, member);
            var t = Tex(map, TexRole.Data, slot, field, member);
            var v = t == null ? ScalarInput.Const(k) : ScalarInput.From(t, channel, k);
            v.sourceProperty = number;
            return v;
        }

        ScalarInput Mask(string map, LilSlot slot, F field, string member, int index = -1, int channel = 0) => Tex(map, TexRole.Data, slot, field, member, index) is TexInput t ? ScalarInput.From(t, channel) : null;

        // ── Color ──

        void BaseColor()
        {
            m.baseColor.map = Tex("_MainTex", TexRole.Color, LilSlot.Main, F.BaseMap, nameof(BaseBlock.map));
            var uv = m.mainUv;
            var saved = m.native?.props.FirstOrDefault(p => p.name == "_MainTex" && p.type == NativeType.Texture);
            if (saved != null) { uv.tiling = saved.tiling; uv.offset = saved.offset; }
            else if (s.ShaderName != null) s.GetTiling("_MainTex", out uv.tiling, out uv.offset);
            if (uv.tiling != Vector2.one || uv.offset != Vector2.zero) Note(F.MainUvTiling, null, "_MainTex_ST");
            m.baseColor.color = Color("_Color", shape.fakeShadow ? Stored(0.925f, 0.7f, 0.74f) : ColorValue.White, 1f, out m.baseColor.opacity, F.BaseColor, nameof(BaseBlock.color));
            if (shape.fakeShadow) return;
            Motion(uv, "_MainTex_ScrollRotate");
            if (uv.HasMotion || uv.rotation != 0f) Note(F.MainUvMotion, null, "_MainTex_ScrollRotate");
            if (On("_ShiftBackfaceUV")) m.shiftBackfaceUv = Flag("_ShiftBackfaceUV", false, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            if (shape.lite) return;
            m.baseColor.adjust = Adjust("_MainTexHSVG", "_MainGradationTex", F.BaseAdjust, nameof(BaseBlock.adjust));
            if (m.baseColor.adjust != null) m.baseColor.adjust.mask = Mask("_MainColorAdjustMask", LilSlot.Main, F.BaseAdjust, nameof(AdjustBlock.mask));
        }

        AdjustBlock Adjust(string hsvg, string gradation, F field, string member)
        {
            var v = s.GetVector(hsvg, new Vector4(0f, 1f, 1f, 1f));
            var a = new AdjustBlock();
            void Op(ColorOpKind kind, float amount, float nothing) { if (amount != nothing) a.ops.Add(new ColorOp { kind = kind, amount = amount }); }
            Op(ColorOpKind.Gamma, v.w, 1f); Op(ColorOpKind.HueHsv, v.x * 360f, 0f); Op(ColorOpKind.SaturationHsv, v.y, 1f); Op(ColorOpKind.Brightness, v.z, 1f);
            if (a.ops.Count > 0) Note(field, member, hsvg);
            float strength = gradation == null ? 0f : s.GetFloat("_MainGradationStrength", 0f);
            var map = strength == 0f ? null : s.GetTexture(gradation, TexRole.Data, UvBase.Raw, false);
            if (map != null && !map.IsMissing)
            {
                Note(field, nameof(ColorOp.gradient), gradation); Note(field, nameof(ColorOp.gradient), "_MainGradationStrength");
                a.ops.Add(new ColorOp { kind = ColorOpKind.GradientMap, amount = strength, gradient = map });
            }
            return a.ops.Count > 0 ? a : null;
        }

        // ── Render states ──

        void Surface()
        {
            var x = m.surface;
            BlendMode Factor(string property, BlendMode fallback) => (BlendMode)s.GetInt(property, (int)fallback);
            x.srcColor = Factor("_SrcBlend", shape.fakeShadow ? BlendMode.DstColor : BlendMode.One);
            x.dstColor = Factor("_DstBlend", shape.gem ? BlendMode.One : Blends ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero);
            x.srcAlpha = Factor("_SrcBlendAlpha", BlendMode.One); x.dstAlpha = Factor("_DstBlendAlpha", BlendMode.OneMinusSrcAlpha);
            x.colorOp = (BlendOp)s.GetInt("_BlendOp", 0); x.alphaOp = (BlendOp)s.GetInt("_BlendOpAlpha", 0);
            x.mode = Mode(x, out bool close);
            if (Blends) Blending.Mark(x, true);
            if (x.mode == SurfaceMode.Custom && Blends && x.srcColor == BlendMode.One) x.srcColor = BlendMode.SrcAlpha;
            bool solid = x.mode == SurfaceMode.Opaque || x.mode == SurfaceMode.Cutout;
            if (!solid) Note(x.mode == SurfaceMode.Additive || x.mode == SurfaceMode.SoftAdditive ? F.SurfaceAdditive : x.mode == SurfaceMode.Multiply || x.mode == SurfaceMode.Multiply2x ? F.SurfaceMultiply : F.SurfaceTransparent,
                nameof(SurfaceBlock.mode), "_DstBlend", code: close ? "blendClose" : null);
            // It blends, but with an alpha that is always 1.
            if (!solid && shape.body == LilBody.Opaque && !shape.gem && !shape.fakeShadow) { m.baseColor.ignoreMapAlpha = true; m.baseColor.opacity = 1f; }

            float cutoff = s.GetFloat("_Cutoff", 0.5f);
            if (SeesAlpha && !shape.refraction && (shape.body == LilBody.Cutout || cutoff > 0.0015f)) { x.cutoff = cutoff; Note(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            if (Blends) x.shadowCutoff = Number("_SubpassCutoff", 0.5f, F.SurfaceCutout, nameof(SurfaceBlock.shadowCutoff));
            Blending.Coverage(x, s, usual: shape.body == LilBody.Cutout);
            if (shape.body == LilBody.Cutout && On("_UseDither"))
            {
                x.dither = Flag("_UseDither", false, F.SurfaceDither, nameof(SurfaceBlock.dither));
                var pattern = s.GetTexture("_DitherTex", TexRole.Data, UvBase.Raw, false);
                if (pattern?.texture == null || LilWriter.GuidOf(pattern.texture) != LilWriter.DitherPattern) Unsupported("ditherPattern", "_DitherTex");
                Details("ditherPattern", ("_DitherMaxValue", 255f));
            }

            x.cull = (CullMode)s.GetInt("_Cull", shape.gem ? 0 : 2);
            if (x.cull != CullMode.Back) Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            x.flipBackNormal = On("_FlipNormal");
            if (x.flipBackNormal) Note(F.SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_FlipNormal");
            x.zWrite = s.GetFloat("_ZWrite", shape.gem ? 0f : 1f) != 0f;
            x.zTest = (CompareFunction)s.GetInt("_ZTest", 4);
            x.offsetFactor = s.GetFloat("_OffsetFactor", 0f); x.offsetUnits = s.GetFloat("_OffsetUnits", 0f);
            x.colorMask = (ColorWriteMask)s.GetInt("_ColorMask", 15);
            x.castShadow = !shape.overlay && !shape.fakeShadow && s.PassEnabled("ShadowCaster");
            x.depthPrepass = shape.twoPass;
            x.stencil = Stencil("_Stencil");
            if (x.stencil.IsDefault) x.stencil = null; else Note(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef");
            var back = s.GetColor("_BackfaceColor", ColorValue.Black, out float amount);
            if (s.Has("_BackfaceColor") && amount != 0f && !shape.gem) { x.backFace = new BackFaceBlock { color = back, strength = amount, order = LightOrder.AfterLighting }; Note(F.SurfaceBackFace, null, "_BackfaceColor"); }

            if (On("_Invisible")) Unsupported("invisible", "_Invisible");
            if (On("_UseClippingCanceller")) Unsupported("clippingCanceller", "_UseClippingCanceller");
            Details("renderState", ("_ZClip", 1f), ("_lilShadowCasterBias", 0f));
            if (!shape.fakeShadow) Details("renderState", ("_SrcBlendAlpha", 1f), ("_DstBlendAlpha", 10f), ("_BlendOpAlpha", 0f));
            if (shape.refraction || shape.gem) Details("renderState", ("_SrcBlend", 1f), ("_DstBlend", shape.gem ? 1f : 0f), ("_BlendOp", 0f));
            if (shape.twoPass && !shape.fur)
            {
                var color = s.GetColor("_PreColor", ColorValue.White, out float alpha);
                if (s.Has("_PreColor") && (!color.Equals(ColorValue.White) || alpha != 1f)) Unsupported("twoPassPre", "_PreColor");
                Details("twoPassPre", ("_PreOutType", 0f), ("_PreCutoff", 0.001f), ("_PreCull", 1f), ("_PreSrcBlend", 1f), ("_PreDstBlend", 10f), ("_PreZWrite", 1f), ("_PreZTest", 4f), ("_PreColorMask", 15f), ("_PreAlphaToMask", 0f),
                    ("_PreBlendOpFA", s.GetFloat("_BlendOpFA", 4f)), ("_PreOffsetFactor", 0f), ("_PreOffsetUnits", 0f));
                if (!Same(Stencil("_PreStencil"), x.stencil)) Unsupported("twoPassPre", "_PreStencilRef");
            }
        }

        SurfaceMode Mode(SurfaceBlock x, out bool close)
        {
            close = false;
            if (shape.gem) return SurfaceMode.Additive;
            if (shape.refraction) return SurfaceMode.Transparent;
            if (x.colorOp != BlendOp.Add) return SurfaceMode.Custom;
            var (src, dst) = (x.srcColor, x.dstColor);
            if (!Blends && !shape.fakeShadow)
            {
                // The alpha it blends with is 1.
                if (src == BlendMode.SrcAlpha) src = BlendMode.One;
                if (dst == BlendMode.OneMinusSrcAlpha) dst = BlendMode.Zero;
                if (src == BlendMode.One && dst == BlendMode.Zero) return shape.body == LilBody.Cutout ? SurfaceMode.Cutout : SurfaceMode.Opaque;
            }
            if (dst == BlendMode.OneMinusSrcAlpha && src == BlendMode.One) return Blends ? SurfaceMode.Transparent : SurfaceMode.PremultipliedTexture;
            // Multiplied by alpha twice. With fur that is what lilToon itself sets.
            if (dst == BlendMode.OneMinusSrcAlpha && src == BlendMode.SrcAlpha) { close = Blends && !shape.fur; return SurfaceMode.Transparent; }
            if (dst == BlendMode.One && (src == BlendMode.One || src == BlendMode.SrcAlpha)) { close = Blends && src == BlendMode.SrcAlpha; return SurfaceMode.Additive; }
            if (src == BlendMode.OneMinusDstColor && dst == BlendMode.One || src == BlendMode.One && dst == BlendMode.OneMinusSrcColor) return SurfaceMode.SoftAdditive;
            if (src == BlendMode.DstColor && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Multiply;
            // Darkens where it is transparent.
            if (src == BlendMode.DstColor && dst == BlendMode.Zero || src == BlendMode.Zero && dst == BlendMode.SrcColor) { close = Blends; return SurfaceMode.Multiply; }
            if (src == BlendMode.DstColor && dst == BlendMode.SrcColor) return SurfaceMode.Multiply2x;
            close = Blends && src == BlendMode.SrcAlpha;
            return SurfaceMode.Custom;
        }

        StencilBlock Stencil(string prefix) => new StencilBlock
        {
            reference = s.GetInt(prefix + "Ref", shape.fakeShadow ? 51 : 0), readMask = s.GetInt(prefix + "ReadMask", 255), writeMask = s.GetInt(prefix + "WriteMask", 255),
            compare = (CompareFunction)s.GetInt(prefix + "Comp", shape.fakeShadow ? 3 : 8),
            pass = (StencilOp)s.GetInt(prefix + "Pass", 0), fail = (StencilOp)s.GetInt(prefix + "Fail", 0), zFail = (StencilOp)s.GetInt(prefix + "ZFail", 0)
        };

        void Lighting()
        {
            var l = m.lighting;
            l.unlit = Number("_AsUnlit", 0f, F.LightingUnlit, nameof(LightingBlock.unlit));
            l.model = On("_UseShadow") && !shape.gem ? LightingModel.Toon : l.unlit >= 1f ? LightingModel.Unlit : LightingModel.Flat;
            // Without its shadows it takes none from others either, and ambient light is the same all around.
            l.receiveShadow = 0f; l.indirectFlatten = 1f;
            float min = Number("_LightMinLimit", 0.05f, F.LightingMinMax, nameof(LightingBlock.min)), max = Number("_LightMaxLimit", 1f, F.LightingMinMax, nameof(LightingBlock.max));
            l.min = min > 0f ? min : (float?)null; l.max = max < 10f ? max : (float?)null;
            l.monochrome = Number("_MonochromeLighting", 0f, F.LightingMonochrome, nameof(LightingBlock.monochrome));
            l.vertexLights = s.GetFloat("_VertexLightStrength", 0f);
            l.additiveMax = s.GetInt("_BlendOpFA", 4) == (int)BlendOp.Max;
            var d = s.GetVector("_LightDirectionOverride", LilWriter.NoDirection);
            if (d != LilWriter.NoDirection)
            {
                l.direction = new LightDirectionBlock { direction = d, objectSpace = d.w != 0f, replace = false };
                Note(F.LightingDirection, nameof(LightingBlock.direction), "_LightDirectionOverride");
            }
            Details("exposureLimit", ("_BeforeExposureLimit", 10000f), ("_lilDirectionalLightStrength", 1f));
            Details("antialiasing", ("_AAStrength", 1f));
            Details("lightVolumesRim", ("_EnvRimBorder", 3f), ("_EnvRimBlur", 0.35f));
            Details("additionalLights", ("_SrcBlendFA", 1f), ("_DstBlendFA", 1f), ("_SrcBlendAlphaFA", 0f), ("_DstBlendAlphaFA", 1f), ("_AlphaBoostFA", 10f));
        }

        // ── Normal shaders ──

        void Effects()
        {
            if (!shape.gem)
            {
                if (SeesAlpha) AlphaMask();
                Layer("2nd"); Layer("3rd");
                if (On("_UseParallax")) Height();
                if (On("_UseShadow")) Shade();
                if (On("_UseRimShade")) RimShade();
                if (On("_UseBacklight")) Backlight();
                if (On("_UseReflection")) Reflection();
                if (SeesAlpha) Dissolve();
                DistanceFade();
            }
            else { Gem(); Smoothness(m.pbr); }
            Normals();
            if (On("_UseMatCap")) Matcap("_MatCap");
            if (On("_UseMatCap2nd")) Matcap("_MatCap2nd");
            if (On("_UseRim")) Rim();
            if (On("_UseGlitter")) Glitter();
            Emissions("_Emission", "_Emission2nd");
            if (shape.refraction || shape.gem) Refraction();
            if (shape.fur) Fur();
            Udim();

            if (On("_UseAudioLink")) Unsupported("audioLink", "_UseAudioLink");
            if (On("_IDMaskCompile")) Unsupported("idMask", "_IDMaskCompile");
            if (shape.tess) Unsupported("tessellation", "_TessEdge");
            if (On("_UseAnisotropy") && (On("_Anisotropy2MatCap") && On("_UseMatCap") || On("_Anisotropy2MatCap2nd") && On("_UseMatCap2nd"))) Unsupported("anisotropyMatcap", "_UseAnisotropy");
        }

        void AlphaMask()
        {
            int mode = s.GetInt("_AlphaMaskMode", 0);
            if (mode < 1 || mode > 4) return;
            Note(F.AlphaMask, nameof(AlphaBlock.combine), "_AlphaMaskMode");
            var mask = Mask("_AlphaMask", LilSlot.MainSt, F.AlphaMask, nameof(AlphaBlock.mask)) ?? new ScalarInput();
            mask.scale = Number("_AlphaMaskScale", 1f, F.AlphaMask, nameof(ScalarInput.scale));
            mask.offset = Number("_AlphaMaskValue", 0f, F.AlphaMask, nameof(ScalarInput.offset));
            m.alpha = new AlphaBlock { mask = mask, combine = (AlphaCombine)(mode - 1) };
        }

        void Layer(string which)
        {
            string n = "_Main" + which, t = n + "Tex";
            if (!On("_UseMain" + which + "Tex")) return;
            int i = m.layers.Count;
            var layer = new LayerBlock();
            layer.color = Color("_Color" + which, ColorValue.White, 1f, out layer.strength, F.Layers, nameof(LayerBlock.color), i);
            layer.map = Tex(t, TexRole.Color, LilSlot.Layer, F.Layers, nameof(LayerBlock.map), i, s.GetInt(t + "_UVMode", 0));
            if (layer.map != null)
            {
                layer.map.transform.rotation = s.GetFloat(t + "Angle", 0f) * Mathf.Rad2Deg;
                if (layer.map.uv != UvSource.Uv0) Note(F.TexUvSet, null, t + "_UVMode", i);
            }
            layer.mask = Mask(n + "BlendMask", LilSlot.Main, F.Layers, nameof(LayerBlock.mask), i);
            layer.blend = (BlendKind)Number(t + "BlendMode", 0f, F.LayerBlend, nameof(LayerBlock.blend), i);
            int alpha = SeesAlpha ? s.GetInt(t + "AlphaMode", 0) : 0;
            if (alpha > 0) { layer.alphaCombine = (AlphaCombine)(alpha - 1); Note(F.Layers, nameof(LayerBlock.alphaCombine), t + "AlphaMode", i); }
            layer.lit = Number(n + "EnableLighting", 1f, F.LayerUnlit, nameof(LayerBlock.lit), i);
            int hides = s.GetInt(t + "_Cull", 0);
            layer.faces = hides == 1 ? FaceSide.Back : hides == 2 ? FaceSide.Front : FaceSide.Both;

            layer.clipToRect = Flag(t + "IsDecal", false, F.LayerDecal, nameof(LayerBlock.clipToRect), i);
            if (!layer.clipToRect && (On(t + "IsLeftOnly") || On(t + "IsRightOnly"))) Unsupported("decalEdge", t + (On(t + "IsLeftOnly") ? "IsLeftOnly" : "IsRightOnly"));
            if (layer.clipToRect) layer.side = On(t + "IsLeftOnly") ? LayerSide.LeftOnly : On(t + "IsRightOnly") ? LayerSide.RightOnly : LayerSide.Both;
            layer.mirror = (On(t + "ShouldCopy") ? LayerMirror.Copy : 0) | (On(t + "ShouldFlipCopy") ? LayerMirror.FlipCopy : 0) | (On(t + "ShouldFlipMirror") ? LayerMirror.FlipMirrored : 0);
            var grid = s.GetVector(t + "DecalAnimation", new Vector4(1f, 1f, 1f, 30f)); var part = s.GetVector(t + "DecalSubParam", new Vector4(1f, 1f, 0f, 1f));
            if (grid.x != 1f || grid.y != 1f || grid.z != 1f || part.x != 1f || part.y != 1f)
            {
                Note(F.LayerFlipbook, null, t + "DecalAnimation", i);
                layer.flipbook = new FlipbookBlock { columns = Mathf.RoundToInt(grid.x), rows = Mathf.RoundToInt(grid.y), frames = Mathf.RoundToInt(grid.z), fps = grid.w, frameScale = part };
            }
            if (part.z != 0f) Unsupported("decalEdge", t + "DecalSubParam");
            if (On(t + "IsMSDF")) Unsupported("msdf", t + "IsMSDF");
            if (s.GetVector(n + "DissolveParams", Vector4.zero).x != 0f) Unsupported("layerDissolve", n + "DissolveParams");
            if (s.GetVector(n + "DistanceFade", Vector4.zero).z != 0f) Unsupported("layerDistanceFade", n + "DistanceFade");
            m.layers.Add(layer);
        }

        void Normals()
        {
            NormalLayer Map(string property, string scale, LilSlot slot, F field, int uv = 0)
            {
                var t = Tex(property, TexRole.Normal, slot, field, nameof(NormalLayer.map), uv: uv);
                return t == null ? null : new NormalLayer { map = t, scale = Number(scale, 1f, field, nameof(NormalLayer.scale)) };
            }
            var first = On("_UseBumpMap") ? Map("_BumpMap", "_BumpScale", LilSlot.MainSt, F.NormalMap) : null;
            var second = On("_UseBump2ndMap") ? Map("_Bump2ndMap", "_Bump2ndScale", LilSlot.RawSt, F.NormalSecond, s.GetInt("_Bump2ndMap_UVMode", 0)) : null;
            if (second != null) second.mask = Mask("_Bump2ndScaleMask", LilSlot.MainSt, F.NormalSecond, nameof(NormalLayer.mask));
            if (first != null || second != null) m.normal = new NormalBlock { first = first, second = second };
        }

        void Height()
        {
            var map = Mask("_ParallaxMap", LilSlot.Main, F.Height, nameof(HeightBlock.map));
            if (map == null) return;
            m.height = new HeightBlock
            {
                map = map, amplitude = Number("_Parallax", 0.02f, F.Height, nameof(HeightBlock.amplitude)), center = Number("_ParallaxOffset", 0.5f, F.Height, nameof(HeightBlock.center)),
                steepParallax = Flag("_UsePOM", false, F.Height, nameof(HeightBlock.steepParallax))
            };
        }

        // ── Shadows ──

        /// <summary>lilToon cuts both ends of a border off at 0 and 1, which changes how steep it is.</summary>
        void Border(string border, string blur, float usualBorder, float usualBlur, F field, int index, bool cut, out float min, out float max)
        {
            float c = Number(border, usualBorder, field, nameof(ShadeStep.min), index), w = Number(blur, usualBlur, field, nameof(ShadeStep.max), index);
            min = c - 0.5f * w; max = c + 0.5f * w;
            if (cut) { min = Mathf.Clamp01(min); max = Mathf.Clamp01(max); }
        }

        static F StepField(int i) => F.ShadeStep1 + i;

        void Shade()
        {
            var b = m.shade = new ToonShadeBlock { receiveMode = ShadowReceiveMode.BeforeBorder };
            var push = Tex("_ShadowBorderMask", TexRole.Data, LilSlot.Main, F.ShadeBorderMap, nameof(ShadeStep.borderMap));
            var widen = Tex("_ShadowBlurMask", TexRole.Data, LilSlot.Main, F.ShadeBorderMap, nameof(ShadeStep.blurMap));
            var shift = s.GetVector("_ShadowAOShift", new Vector4(1f, 0f, 1f, 0f)); var shift3 = s.GetVector("_ShadowAOShift2", new Vector4(1f, 0f, 1f, 0f));
            if (push != null) { Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadowAOShift"); if (On("_ShadowPostAO")) b.borderMapMode = BorderMapMode.MultiplyResult; }
            for (int i = 0; i < 3; i++)
            {
                string n = i == 0 ? "_Shadow" : i == 1 ? "_Shadow2nd" : "_Shadow3rd";
                var field = StepField(b.steps.Count);
                var color = s.GetColor(n + "Color", i == 0 ? Stored(0.82f, 0.76f, 0.85f) : i == 1 ? Stored(0.68f, 0.66f, 0.79f) : ColorValue.Black, out float amount);
                if (i == 2 && !s.Has("_Shadow3rdColor")) amount = 0f;
                if (i > 0 && amount <= 0f) continue;
                Note(field, nameof(ShadeStep.color), n + "Color");
                var step = new ShadeStep { color = color, strength = i == 0 ? 1f : amount };
                Border(n + "Border", n + "Blur", i == 0 ? 0.5f : i == 1 ? 0.15f : 0.25f, 0.1f, field, -1, widen == null, out step.min, out step.max);
                step.map = Tex(n + "ColorTex", TexRole.Color, LilSlot.Main, F.ShadeColorMap, nameof(ShadeStep.map), b.steps.Count);
                step.mapAlphaIsWeight = step.map != null;
                step.source = step.map == null ? ShadeSource.Albedo : s.GetInt("_ShadowColorType", 0) == 1 ? ShadeSource.Lut : ShadeSource.Map;
                step.normalStrength = Number(n + "NormalStrength", 1f, field, nameof(ShadeStep.normalStrength));
                step.receiveShadow = Number(n + "Receive", 0f, F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), b.steps.Count);
                if (push != null) step.borderMap = ScalarInput.From(push, i, i == 0 ? shift.x : i == 1 ? shift.z : shift3.x, i == 0 ? shift.y : i == 1 ? shift.w : shift3.y);
                if (widen != null) step.blurMap = ScalarInput.From(widen, i);
                b.steps.Add(step);
            }
            Density(b);
            BorderTint(b);
            b.selfTint = Number("_ShadowMainStrength", 0f, F.ShadeStep1, nameof(ToonShadeBlock.selfTint));
            if (s.GetTexture("_ShadowStrengthMask", TexRole.Data, UvBase.Main, false) != null) Details("maskBlur", ("_ShadowStrengthMaskLOD", 0f));
            if (push != null) Details("maskBlur", ("_ShadowBorderMaskLOD", 0f));
            if (widen != null) Details("maskBlur", ("_ShadowBlurMaskLOD", 0f));
        }

        /// <summary>The same texture has three meanings.</summary>
        void Density(ToonShadeBlock b)
        {
            int type = s.GetInt("_ShadowMaskType", 0);
            float strength = Number("_ShadowStrength", 1f, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
            var map = Tex("_ShadowStrengthMask", TexRole.Data, LilSlot.Main, type == 2 ? F.ShadeSdf : F.ShadeStrengthMask, type == 0 ? nameof(ToonShadeBlock.strength) : null);
            int channel = type == 2 ? 3 : 0;
            b.strength = map != null && type != 1 ? ScalarInput.From(map, channel, strength) : strength == 1f ? null : ScalarInput.Const(strength);
            if (b.strength != null) b.strength.sourceProperty = "_ShadowStrength";
            if (map == null || type == 0) return;
            float border = s.GetFloat("_ShadowFlatBorder", 1f), blur = s.GetFloat("_ShadowFlatBlur", 1f);
            if (type == 1) b.flat = new FlatShadeBlock { border = border, blur = blur, mask = ScalarInput.From(map, 0) };
            else b.sdf = new SdfShadeBlock { map = map, layout = SdfLayout.RightLeftRG, vertical = blur };
        }

        void BorderTint(ToonShadeBlock b)
        {
            b.environmentStrength = s.GetFloat("_ShadowEnvStrength", 0f);
            b.backfaceShadow = s.GetFloat("_BackfaceForceShadow", 0f);
            var color = Color("_ShadowBorderColor", new ColorValue(1f, shape.lite ? 0f : Lin(0.1f), 0f), 1f, out _, F.ShadeBorderTint, nameof(BorderTintBlock.color));
            if (!color.IsBlack) b.border = new BorderTintBlock { color = color, range = Number("_ShadowBorderRange", shape.lite ? 0f : 0.08f, F.ShadeBorderTint, nameof(BorderTintBlock.range)) };
        }

        // ── Reflection ──

        void Reflection()
        {
            bool shines = On("_ApplySpecular") || !s.Has("_ApplySpecular"), reflects = On("_ApplyReflection"), toon = s.GetFloat("_SpecularToon", 1f) != 0f;
            bool anisotropic = On("_UseAnisotropy") && On("_Anisotropy2Reflection");
            var color = s.GetColor("_ReflectionColor", ColorValue.White, out float strength);
            var map = s.GetTexture("_ReflectionColorTex", TexRole.Color, UvBase.Main);
            bool fades = s.GetFloat("_ReflectionApplyTransparency", 1f) != 0f;
            var blend = (BlendKind)s.GetInt("_ReflectionBlendMode", 1);
            var metallic = Value("_Metallic", 0f, "_MetallicGlossMap", LilSlot.MainSt, F.PbrMetallic, nameof(PbrBlock.metallic));
            bool metal = metallic.scale > 0f;

            if (shines && toon && !anisotropic)
            {
                Note(F.ToonSpec, nameof(ToonSpecBlock.color), "_ReflectionColor");
                map = Tex("_ReflectionColorTex", TexRole.Color, LilSlot.MainSt, F.ToonSpec, nameof(ToonSpecBlock.map)) ?? map;
                var t = m.toonSpec = new ToonSpecBlock { color = color, strength = strength, map = map, mask = AlphaOf(map), blend = blend, fadeWithAlpha = fades };
                t.smoothness = Value("_Smoothness", 1f, "_SmoothnessTex", LilSlot.MainSt, F.ToonSpec, nameof(ToonSpecBlock.smoothness));
                Border("_SpecularBorder", "_SpecularBlur", 0.5f, 0f, F.ToonSpec, -1, true, out t.min, out t.max);
                t.normalStrength = Number("_SpecularNormalStrength", 1f, F.ToonSpec, nameof(ToonSpecBlock.normalStrength));
            }
            if (anisotropic && shines && toon) Hair(color, strength, map);
            if (shines) Details("specularLights", ("_ApplySpecularFA", 1f));

            if (!reflects && !metal && (!shines || toon)) return;
            var p = m.pbr = new PbrBlock { metallic = metallic, blend = blend, fadeWithAlpha = fades, tint = color, highlight = shines && !toon ? strength : 0f, environment = reflects ? strength : 0f };
            Note(F.PbrHighlight, nameof(PbrBlock.highlight), "_ApplySpecular"); Note(F.PbrEnvironment, nameof(PbrBlock.environment), "_ApplyReflection");
            if (blend != BlendKind.Add) Note(F.PbrEnvironment, nameof(PbrBlock.blend), "_ReflectionBlendMode");
            Note(F.PbrFadeSplit, nameof(PbrBlock.fadeWithAlpha), "_ReflectionApplyTransparency");
            p.tintMap = Tex("_ReflectionColorTex", TexRole.Color, LilSlot.MainSt, F.PbrEnvironment, nameof(PbrBlock.tintMap));
            Smoothness(p);
            p.normalStrength = s.GetFloat(reflects ? "_ReflectionNormalStrength" : "_SpecularNormalStrength", 1f);
            if (reflects && shines && !toon && s.GetFloat("_SpecularNormalStrength", 1f) != p.normalStrength) Unsupported("specularNormal", "_SpecularNormalStrength");
            if (anisotropic && !toon)
            {
                p.anisotropy = Number("_AnisotropyScale", 1f, F.PbrAnisotropy, nameof(PbrBlock.anisotropy));
                foreach (string texture in new[] { "_AnisotropyTangentMap", "_AnisotropyScaleMask", "_AnisotropyShiftNoiseMask" }) if (s.GetTexture(texture, TexRole.Data, UvBase.Main) != null) Unsupported("anisotropyDetails", texture);
                Details("anisotropyDetails", ("_AnisotropyTangentWidth", 1f), ("_AnisotropyBitangentWidth", 1f), ("_AnisotropyShift", 0f), ("_AnisotropySpecularStrength", 1f), ("_Anisotropy2ndSpecularStrength", 0f));
            }
        }

        void Smoothness(PbrBlock p)
        {
            p.smoothness = Value("_Smoothness", 1f, "_SmoothnessTex", LilSlot.MainSt, F.PbrSmoothness, nameof(PbrBlock.smoothness));
            p.reflectance = Number("_Reflectance", Lin(0.04f), F.PbrReflectance, nameof(PbrBlock.reflectance));
            if (On("_GSAAStrength")) { p.specularAA = true; Note(F.PbrHighlight, nameof(PbrBlock.specularAA), "_GSAAStrength", code: s.GetFloat("_GSAAStrength", 0f) == 1f ? null : "onOff"); }
            if (p.environment <= 0f) return;
            var cube = s.GetTexture("_ReflectionCubeTex", TexRole.Color, UvBase.Raw, false);
            if (cube?.texture == null) return;
            Note(F.PbrCubemap, nameof(CubemapBlock.cubemap), "_ReflectionCubeTex");
            p.cubemap = new CubemapBlock
            {
                cubemap = cube.texture, color = Color("_ReflectionCubeColor", ColorValue.Black, 1f, out _, F.PbrCubemap, nameof(CubemapBlock.color)),
                overrideProbe = Flag("_ReflectionCubeOverride", false, F.PbrCubemap, nameof(CubemapBlock.overrideProbe)), lit = Number("_ReflectionCubeEnableLighting", 1f, F.PbrCubemap, nameof(CubemapBlock.lit))
            };
        }

        /// <summary>lilToon's ring is an anisotropic highlight with a hard edge. Along its narrow side it falls off like (1 + x² / r²)^−2, a strand highlight like exp(−n · x² / 2).</summary>
        void Hair(ColorValue color, float strength, TexInput map)
        {
            float a = s.GetFloat("_AnisotropyScale", 1f), rough = Mathf.Clamp01(1.2f - Mathf.Abs(a)) * (1f - s.GetFloat("_Smoothness", 1f));
            rough *= rough;
            float narrow = Mathf.Min(Mathf.Max(rough * (1f + a), 0.002f) * s.GetFloat("_AnisotropyTangentWidth", 1f), Mathf.Max(rough * (1f - a), 0.002f) * s.GetFloat("_AnisotropyBitangentWidth", 1f));
            m.hairSpec = new HairSpecBlock { color = color, strength = strength, mask = AlphaOf(map), exponent = Mathf.Clamp(4f / Mathf.Max(narrow * narrow, 1e-6f), 1f, 10000f), shift = s.GetFloat("_AnisotropyShift", 0f) };
            Note(F.HairSpec, null, "_Anisotropy2Reflection", code: "anisotropyClose");
            if (map != null && !map.IsMissing) Unsupported("anisotropyDetails", "_ReflectionColorTex");
        }

        // ── Effects on top ──

        static FaceSide Faces(bool onlyFront) => onlyFront ? FaceSide.Front : FaceSide.Both;

        void Matcap(string n)
        {
            int i = m.matcaps.Count;
            bool first = n == "_MatCap";
            var map = s.GetTexture(n + "Tex", TexRole.Color, UvBase.Raw);
            if (map == null) { Unsupported("matcapNoTexture", first ? "_UseMatCap" : "_UseMatCap2nd"); return; }
            var c = new MatcapBlock { map = Tex(n + "Tex", TexRole.Color, LilSlot.RawSt, F.Matcap, nameof(MatcapBlock.map), i, 4) };
            // Its tiling works from the middle of the picture.
            var t = c.map.transform;
            t.offset = 0.5f * (Vector2.one - t.tiling + t.offset);
            c.color = Color(n + "Color", ColorValue.White, 1f, out float alpha, F.Matcap, nameof(MatcapBlock.color), i);
            c.strength = alpha * Number(n + "Blend", 1f, F.Matcap, nameof(MatcapBlock.strength), i);
            if (Tex(n + "BlendMask", TexRole.Data, LilSlot.MainSt, F.MatcapMask, nameof(MatcapBlock.mask), i) is TexInput mask) c.mask = new ScalarInput { tex = mask, mode = MaskMode.Rgb };
            c.blend = (BlendKind)Number(n + "BlendMode", 1f, F.MatcapBlend, nameof(MatcapBlock.blend), i);
            c.lit = Number(n + "EnableLighting", 1f, F.MatcapUnlit, nameof(MatcapBlock.lit), i);
            c.shadowMask = Number(n + "ShadowMask", 0f, F.Matcap, nameof(MatcapBlock.shadowMask), i);
            c.albedoTint = Number(n + "MainStrength", 0f, F.Matcap, nameof(MatcapBlock.albedoTint), i);
            c.normalStrength = Number(n + "NormalStrength", 1f, F.Matcap, nameof(MatcapBlock.normalStrength), i);
            c.blurMip = Number(n + "Lod", 0f, F.Matcap, nameof(MatcapBlock.blurMip), i);
            c.fadeWithAlpha = Flag(n + "ApplyTransparency", true, F.Matcap, nameof(MatcapBlock.fadeWithAlpha), i);
            c.faces = Faces(Flag(n + "BackfaceMask", false, F.Matcap, nameof(MatcapBlock.faces), i));
            if (On(n + "CustomNormal") && Tex(n + "BumpMap", TexRole.Normal, LilSlot.MainSt, F.MatcapCustomNormal, nameof(MatcapBlock.customNormal), i) is TexInput bumps)
                c.customNormal = new NormalLayer { map = bumps, scale = Number(n + "BumpScale", 1f, F.MatcapCustomNormal, nameof(NormalLayer.scale), i) };
            MatcapView(c, n, i);
            m.matcaps.Add(c);
        }

        void MatcapView(MatcapBlock c, string n, int i)
        {
            c.up = Flag(n + "ZRotCancel", true, F.Matcap, nameof(MatcapBlock.up), i) ? MatcapUp.World : MatcapUp.Camera;
            c.perspective = Flag(n + "Perspective", true, F.Matcap, nameof(MatcapBlock.perspective), i);
            c.uv1Blend = s.GetVector(n + "BlendUV1", Vector4.zero);
            if (c.perspective) Details("vrParallax", (n + "VRParallaxStrength", 1f));
        }

        void Rim()
        {
            int i = m.rims.Count;
            var r = new RimBlock();
            r.color = Color("_RimColor", Stored(0.66f, 0.5f, 0.48f), 1f, out r.strength, F.Rim, nameof(RimBlock.color), i);
            r.map = Tex("_RimColorTex", TexRole.Color, LilSlot.MainSt, F.Rim, nameof(RimBlock.map), i);
            r.mask = AlphaOf(r.map);
            r.blend = (BlendKind)Number("_RimBlendMode", 1f, F.Rim, nameof(RimBlock.blend), i);
            r.power = Number("_RimFresnelPower", 3.5f, F.Rim, nameof(RimBlock.power), i);
            Border("_RimBorder", "_RimBlur", 0.5f, 0.65f, F.RimEdge, i, true, out r.min, out r.max);
            r.lit = Number("_RimEnableLighting", 1f, F.RimUnlit, nameof(RimBlock.lit), i);
            r.shadowMask = Number("_RimShadowMask", 0.5f, F.Rim, nameof(RimBlock.shadowMask), i);
            r.albedoTint = Number("_RimMainStrength", 0f, F.Rim, nameof(RimBlock.albedoTint), i);
            r.normalStrength = Number("_RimNormalStrength", 1f, F.Rim, nameof(RimBlock.normalStrength), i);
            r.faces = Faces(Flag("_RimBackfaceMask", true, F.Rim, nameof(RimBlock.faces), i));
            r.fadeWithAlpha = Flag("_RimApplyTransparency", true, F.Rim, nameof(RimBlock.fadeWithAlpha), i);
            if (On("_RimDirStrength"))
            {
                var d = r.direction = new RimDirectionBlock { strength = Number("_RimDirStrength", 0f, F.RimDirection, nameof(RimDirectionBlock.strength), i) };
                d.range = Number("_RimDirRange", 0f, F.RimDirection, nameof(RimDirectionBlock.range), i);
                d.indirectRange = Number("_RimIndirRange", 0f, F.RimDirection, nameof(RimDirectionBlock.indirectRange), i);
                d.indirectColor = Color("_RimIndirColor", ColorValue.White, 1f, out d.indirectStrength, F.RimDirection, nameof(RimDirectionBlock.indirectColor), i);
                Border("_RimIndirBorder", "_RimIndirBlur", 0.5f, 0.1f, F.RimDirection, i, true, out d.indirectMin, out d.indirectMax);
            }
            Details("vrParallax", ("_RimVRParallaxStrength", 1f));
            m.rims.Add(r);
        }

        void RimShade()
        {
            int i = m.rims.Count;
            var r = new RimBlock { blend = BlendKind.Multiply, lit = 0f };
            r.color = Color("_RimShadeColor", ColorValue.Gray(Lin(0.5f)), 1f, out r.strength, F.RimShade, nameof(RimBlock.color), i);
            r.mask = Mask("_RimShadeMask", LilSlot.Main, F.RimShade, nameof(RimBlock.mask), i);
            r.power = Number("_RimShadeFresnelPower", 1f, F.RimShade, nameof(RimBlock.power), i);
            Border("_RimShadeBorder", "_RimShadeBlur", 0.5f, 1f, F.RimShade, i, true, out r.min, out r.max);
            r.normalStrength = Number("_RimShadeNormalStrength", 1f, F.RimShade, nameof(RimBlock.normalStrength), i);
            m.rims.Add(r);
        }

        void Backlight()
        {
            var b = m.backlight = new BacklightBlock();
            b.color = Color("_BacklightColor", Stored(0.85f, 0.8f, 0.7f), 1f, out b.strength, F.Backlight, nameof(BacklightBlock.color));
            b.map = Tex("_BacklightColorTex", TexRole.Color, LilSlot.MainSt, F.Backlight, nameof(BacklightBlock.map));
            Border("_BacklightBorder", "_BacklightBlur", 0.35f, 0.05f, F.Backlight, -1, true, out b.min, out b.max);
            b.directivity = Number("_BacklightDirectivity", 5f, F.Backlight, nameof(BacklightBlock.directivity));
            b.viewStrength = Number("_BacklightViewStrength", 1f, F.Backlight, nameof(BacklightBlock.viewStrength));
            b.normalStrength = Number("_BacklightNormalStrength", 1f, F.Backlight, nameof(BacklightBlock.normalStrength));
            b.albedoTint = Number("_BacklightMainStrength", 0f, F.Backlight, nameof(BacklightBlock.albedoTint));
            b.receiveShadow = Flag("_BacklightReceiveShadow", true, F.Backlight, nameof(BacklightBlock.receiveShadow));
            b.faces = Faces(Flag("_BacklightBackfaceMask", true, F.Backlight, nameof(BacklightBlock.faces)));
        }

        /// <summary>Those that are on. When none of them gives light, only the first of these, or else the first that is off and has been set up (MaterialModel.darkEmission). One that multiplies never gives any.</summary>
        void Emissions(params string[] names)
        {
            if (names.Any(Lights)) { foreach (string n in names) if (On("_Use" + n.Substring(1))) Emission(n); return; }
            foreach (bool off in new[] { false, true })
                foreach (string n in names)
                    if (m.darkEmission == null && On("_Use" + n.Substring(1)) != off && s.GetInt(n + "BlendMode", 1) != (int)BlendKind.Multiply)
                        DarkReader.Read(s, m, _report, off, off ? e => DarkReader.IsSetUp(e, s, n + "Color", ColorValue.White) : (System.Func<EmissionBlock, bool>)null, () => Emission(n, true), "_Use" + n.Substring(1));
        }

        /// <summary>It is on and changes something.</summary>
        bool Lights(string n)
        {
            var color = s.GetColor(n + "Color", ColorValue.White, out float alpha); var blend = (BlendKind)s.GetInt(n + "BlendMode", 1);
            return On("_Use" + n.Substring(1)) && !(color.IsBlack && (blend == BlendKind.Add || blend == BlendKind.Screen)) && (shape.lite || alpha * s.GetFloat(n + "Blend", 1f) > 0f);
        }

        void Emission(string n, bool dark = false)
        {
            int i = m.emissions.Count;
            var color = s.GetColor(n + "Color", ColorValue.White, out float alpha);
            var blend = (BlendKind)s.GetInt(n + "BlendMode", 1);
            // Adding black does nothing.
            if (!dark && color.IsBlack && (blend == BlendKind.Add || blend == BlendKind.Screen)) return;
            Note(F.Emission, nameof(EmissionBlock.color), n + "Color", i);
            int uv = s.GetInt(n + "Map_UVMode", 0);
            var e = new EmissionBlock { color = color, blend = blend, fadeWithAlpha = true, useMapAlpha = !shape.lite, gi = s.GlobalIllumination };
            e.map = Tex(n + "Map", TexRole.Color, LilSlot.RawMotion, F.Emission, nameof(EmissionBlock.map), i, Mathf.Min(uv, 3));
            if (uv > 3 && e.map != null) { e.map.uv = UvSource.Other; Unsupported("emissionRimUv", n + "Map_UVMode"); }
            var b = s.GetVector(n + "Blink", new Vector4(0f, 0f, Mathf.PI, 0f));
            if (b.x != 0f)
            {
                Note(F.EmissionBlink, nameof(EmissionBlock.blink), n + "Blink", i);
                e.blink = new BlinkBlock { wave = b.y > 0.5f ? BlinkWave.Square : BlinkWave.Sine, min = 1f - b.x, frequency = b.z / (2f * Mathf.PI), phase = b.w / (2f * Mathf.PI) };
            }
            m.emissions.Add(e);
            if (shape.lite) { e.mask = Mask("_TriMask", LilSlot.Main, F.EmissionMask, nameof(EmissionBlock.mask), i, 2); return; }

            e.strength = alpha * Number(n + "Blend", 1f, F.Emission, nameof(EmissionBlock.strength), i);
            if (Tex(n + "BlendMask", TexRole.Color, LilSlot.RawMotion, F.EmissionMask, nameof(EmissionBlock.mask), i) is TexInput mask) e.mask = new ScalarInput { tex = mask, mode = MaskMode.Rgba };
            e.albedoTint = Number(n + "MainStrength", 0f, F.Emission, nameof(EmissionBlock.albedoTint), i);
            e.fluorescence = Number(n + "Fluorescence", 0f, F.Emission, nameof(EmissionBlock.fluorescence), i);
            if (On(n + "UseGrad"))
            {
                e.colorOverTime = s.GetTexture(n + "GradTex", TexRole.Color, UvBase.Raw, false);
                if (e.colorOverTime != null) { Note(F.Emission, nameof(EmissionBlock.colorOverTime), n + "GradTex", i); e.colorOverTimeSpeed = Number(n + "GradSpeed", 1f, F.Emission, nameof(EmissionBlock.colorOverTimeSpeed), i); }
            }
            Details("emissionParallax", (n + "ParallaxDepth", 0f));
        }

        void Glitter()
        {
            var g = m.glitter = new GlitterBlock();
            g.color = Color("_GlitterColor", ColorValue.White, 1f, out g.strength, F.Glitter, nameof(GlitterBlock.color));
            int uv = s.GetInt("_GlitterColorTex_UVMode", 0);
            g.map = Tex("_GlitterColorTex", TexRole.Color, uv == 0 ? LilSlot.MainSt : LilSlot.RawSt, F.Glitter, nameof(GlitterBlock.map), uv: Mathf.Min(uv, 3));
            g.uv = On("_GlitterUVMode") ? UvSource.Uv1 : UvSource.Uv0;
            var a = s.GetVector("_GlitterParams1", new Vector4(256f, 256f, 0.16f, 50f)); var b = s.GetVector("_GlitterParams2", new Vector4(0.25f, 0f, 0f, 0f));
            Note(F.Glitter, nameof(GlitterBlock.density), "_GlitterParams1"); Note(F.Glitter, nameof(GlitterBlock.blinkSpeed), "_GlitterParams2");
            g.density = a; g.size = Mathf.Sqrt(Mathf.Max(0f, a.z)); g.contrast = a.w; g.blinkSpeed = b.x; g.colorRandomness = b.w;
            g.lit = Number("_GlitterEnableLighting", 1f, F.Glitter, nameof(GlitterBlock.lit));
            g.shadowMask = Number("_GlitterShadowMask", 0f, F.Glitter, nameof(GlitterBlock.shadowMask));
            g.albedoTint = Number("_GlitterMainStrength", 0f, F.Glitter, nameof(GlitterBlock.albedoTint));
            g.fadeWithAlpha = Flag("_GlitterApplyTransparency", true, F.Glitter, nameof(GlitterBlock.fadeWithAlpha));
            if (b.y != 0f || b.z != 0f) Unsupported("glitterDetails", "_GlitterParams2");
            Details("glitterDetails", ("_GlitterApplyShape", 0f), ("_GlitterSensitivity", 0.25f), ("_GlitterPostContrast", 1f), ("_GlitterScaleRandomize", 0f), ("_GlitterNormalStrength", 1f), ("_GlitterBackfaceMask", 0f), ("_GlitterVRParallaxStrength", 0f));
        }

        void Dissolve()
        {
            var p = s.GetVector("_DissolveParams", new Vector4(0f, 0f, 0.5f, 0.1f));
            int mode = Mathf.RoundToInt(p.x);
            if (mode == 0) return;
            var map = mode == 1 ? Mask("_DissolveMask", LilSlot.RawSt, F.Dissolve, nameof(DissolveBlock.map)) : null;
            if (map == null) { if (mode != 1) Unsupported("dissolveShape", "_DissolveParams"); return; }
            Note(F.Dissolve, nameof(DissolveBlock.amount), "_DissolveParams");
            m.dissolve = new DissolveBlock { map = map, amount = p.z, edgeWidth = p.w, edgeColor = Color("_DissolveColor", ColorValue.White, 1f, out _, F.Dissolve, nameof(DissolveBlock.edgeColor)) };
            if (s.GetTexture("_DissolveNoiseMask", TexRole.Data, UvBase.Raw) != null && s.GetFloat("_DissolveNoiseStrength", 0.1f) != 0f) Unsupported("dissolveNoise", "_DissolveNoiseMask");
        }

        void DistanceFade()
        {
            var v = s.GetVector("_DistanceFade", Vector4.zero);
            if (v.z == 0f) return;
            Note(F.DistanceFade, null, "_DistanceFade");
            m.distanceFade = new DistanceFadeBlock { start = v.x, end = v.y, strength = v.z };
            m.distanceFade.color = Color("_DistanceFadeColor", ColorValue.Black, 1f, out m.distanceFade.alphaAtEnd, F.DistanceFade, nameof(DistanceFadeBlock.color));
            s.GetColor("_DistanceFadeRimColor", ColorValue.Black, out float rim);
            if (v.w != 0f || s.Has("_DistanceFadeRimColor") && rim != 0f) Unsupported("distanceFadeDetails", v.w != 0f ? "_DistanceFade" : "_DistanceFadeRimColor");
            Details("distanceFadeDetails", ("_DistanceFadeMode", 0f));
        }

        void Udim()
        {
            if (!On("_UDIMDiscardCompile")) return;
            var u = new UdimDiscardBlock { uv = (UvSource)Mathf.Clamp(s.GetInt("_UDIMDiscardUV", 0), 0, 3), perPixel = On("_UDIMDiscardMode") };
            for (int i = 0; i < 16; i++) u.hidden[i] = s.GetFloat($"_UDIMDiscardRow{i / 4}_{i % 4}", 0f) > 0.001f;
            if (!u.hidden.Contains(true)) return;
            m.udim = u;
            Note(F.Udim, null, "_UDIMDiscardCompile");
        }

        // ── Shaders of their own ──

        void Refraction()
        {
            var r = m.refraction = new RefractionBlock
            {
                strength = Number("_RefractionStrength", shape.gem ? 0.5f : 0.1f, F.Refraction, nameof(RefractionBlock.strength)),
                fresnelPower = Number("_RefractionFresnelPower", shape.gem ? 1f : 0.5f, F.Refraction, nameof(RefractionBlock.fresnelPower))
            };
            if (shape.gem) return;
            r.color = Color("_RefractionColor", ColorValue.White, 1f, out _, F.Refraction, nameof(RefractionBlock.color));
            if (shape.blur) r.blur = Mathf.Clamp01(1f - Number("_Smoothness", 1f, F.Refraction, nameof(RefractionBlock.blur)));
            Details("refractionTint", ("_RefractionColorFromMain", 0f));
        }

        void Gem()
        {
            var g = m.gem = new GemBlock { chromaticAberration = Number("_GemChromaticAberration", 0.02f, F.Gem, nameof(GemBlock.chromaticAberration)), particleLoop = Number("_GemParticleLoop", 8f, F.Gem, nameof(GemBlock.particleLoop)) };
            g.particleColor = Color("_GemParticleColor", ColorValue.Gray(Lin(4f)), 1f, out float amount, F.Gem, nameof(GemBlock.particleColor));
            if (amount != 1f) Unsupported("gemDetails", "_GemParticleColor");
            m.pbr = new PbrBlock { highlight = 0f, environment = 1f, tint = Color("_GemEnvColor", ColorValue.White, 1f, out _, F.PbrEnvironment, nameof(PbrBlock.tint)) };
            Details("gemDetails", ("_GemEnvContrast", 2f), ("_GemVRParallaxStrength", 1f));
        }

        void Fur()
        {
            var v = s.GetVector("_FurVector", new Vector4(0f, 0f, 1f, 0.02f));
            Note(F.Fur, nameof(FurBlock.length), "_FurVector");
            Vector3 direction = v;
            var f = m.fur = new FurBlock
            {
                length = v.w, direction = direction == Vector3.zero ? Vector3.forward : direction.normalized,
                directionMap = Tex("_FurVectorTex", TexRole.Normal, LilSlot.MainStill, F.Fur, nameof(FurBlock.directionMap)), directionStrength = Number("_FurVectorScale", 1f, F.Fur, nameof(FurBlock.directionStrength)),
                lengthMask = Mask("_FurLengthMask", LilSlot.MainStill, F.Fur, nameof(FurBlock.lengthMask)), mask = Mask("_FurMask", LilSlot.Main, F.Fur, nameof(FurBlock.mask)), noise = Mask("_FurNoiseMask", LilSlot.RawSt, F.Fur, nameof(FurBlock.noise)) ?? ScalarInput.Const(1f),
                gravity = Number("_FurGravity", 0.25f, F.Fur, nameof(FurBlock.gravity)), randomize = Number("_FurRandomize", 0f, F.Fur, nameof(FurBlock.randomize)), occlusion = Number("_FurAO", 0f, F.Fur, nameof(FurBlock.occlusion)),
                density = Mathf.RoundToInt(Number("_FurLayerNum", 2f, F.Fur, nameof(FurBlock.density)))
            };
            bool cutout = shape.body == LilBody.Cutout;
            var rim = s.GetColor("_FurRimColor", ColorValue.Black, out _);
            if (!rim.IsBlack) Unsupported("furDetails", "_FurRimColor");
            Details("furDetails", ("_VertexColor2FurVector", 0f), ("_FurRootOffset", 0f), ("_FurTouchStrength", 0f), ("_FurCutoutLength", 0.8f), ("_FurCull", 0f), ("_FurSrcBlend", cutout ? 1f : 5f), ("_FurDstBlend", cutout ? 0f : 10f),
                ("_FurZWrite", cutout ? 1f : 0f), ("_FurZTest", 4f), ("_FurColorMask", 15f), ("_FurAlphaToMask", cutout ? 1f : 0f), ("_FurZClip", 1f), ("_FurBlendOp", 0f), ("_FurBlendOpFA", s.GetFloat("_BlendOpFA", 4f)), ("_FurOffsetFactor", 0f), ("_FurOffsetUnits", 0f));
            var stencil = Stencil("_FurStencil");
            if (!Same(stencil, m.surface.stencil)) Unsupported("furDetails", "_FurStencilRef");
        }

        static bool Same(StencilBlock a, StencilBlock b)
        {
            a = a ?? new StencilBlock(); b = b ?? new StencilBlock();
            return a.reference == b.reference && a.readMask == b.readMask && a.writeMask == b.writeMask && a.compare == b.compare && a.pass == b.pass && a.fail == b.fail && a.zFail == b.zFail;
        }

        // ── Outline ──

        void Outline()
        {
            float width = s.GetFloat("_OutlineWidth", shape.lite ? 0.05f : 0.08f);
            if (shape.outlineOnly) Unsupported("outlineOnly", "_OutlineWidth");
            if (width <= 0f) return;
            Note(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            var o = m.outline = new OutlineBlock { width = width * 0.01f, nearFade = Number("_OutlineFixWidth", shape.lite ? 1f : 0.5f, F.Outline, nameof(OutlineBlock.nearFade)) };
            o.mask = Mask("_OutlineWidthMask", LilSlot.MainStill, F.OutlineMask, nameof(OutlineBlock.mask));
            int vertex = s.GetInt("_OutlineVertexR2Width", 0);
            if (vertex > 0) { o.vertexWidth = vertex == 1 ? VertexChannel.R : VertexChannel.A; o.vertexNormal = vertex == 2; Note(F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_OutlineVertexR2Width"); }
            o.color = Color("_OutlineColor", shape.lite ? Stored(0.8f, 0.85f, 0.9f) : Stored(0.6f, 0.56f, 0.73f), 1f, out float alpha, F.Outline, nameof(OutlineBlock.color));
            if (alpha != 1f && SeesAlpha) Unsupported("outlineAlpha", "_OutlineColor");
            o.map = Tex("_OutlineTex", TexRole.Color, LilSlot.RawMotion, F.OutlineMap, nameof(OutlineBlock.map));
            o.adjust = Adjust("_OutlineTexHSVG", null, F.OutlineMap, nameof(OutlineBlock.adjust));
            o.lit = Number("_OutlineEnableLighting", 1f, F.OutlineUnlit, nameof(OutlineBlock.lit));
            o.depthOffset = Number("_OutlineZBias", 0f, F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset));
            o.hideZeroWidth = Flag("_OutlineDeleteMesh", false, F.Outline, nameof(OutlineBlock.hideZeroWidth));
            var stencil = Stencil("_OutlineStencil");
            if (!Same(stencil, m.surface.stencil)) { o.stencil = stencil; Note(F.SurfaceStencil, nameof(OutlineBlock.stencil), "_OutlineStencilRef"); }

            var lit = s.GetColor("_OutlineLitColor", ColorValue.White, out float amount);
            float steep = s.GetFloat("_OutlineLitScale", 10f), from = s.GetFloat("_OutlineLitOffset", -8f);
            if (s.Has("_OutlineLitColor") && amount != 0f && steep > 0f)
            {
                Note(F.Outline, nameof(OutlineBlock.highlight), "_OutlineLitColor");
                o.highlight = new OutlineHighlightBlock { color = lit, strength = amount, min = -from / steep, max = (1f - from) / steep, multiplyMap = On("_OutlineLitApplyTex"), receiveShadow = On("_OutlineLitShadowReceive") };
            }
            if (s.GetTexture("_OutlineVectorTex", TexRole.Normal, UvBase.Raw) != null) Unsupported("outlineVector", "_OutlineVectorTex");
            Details("outlineInVr", ("_OutlineDisableInVR", 0f));
            bool blends = shape.body == LilBody.Transparent;
            Details("outlineState", ("_OutlineCull", 1f), ("_OutlineSrcBlend", blends ? 5f : 1f), ("_OutlineDstBlend", blends ? 10f : 0f), ("_OutlineBlendOp", 0f), ("_OutlineZWrite", 1f), ("_OutlineZTest", 2f), ("_OutlineZClip", 1f),
                ("_OutlineOffsetFactor", 0f), ("_OutlineOffsetUnits", 0f), ("_OutlineColorMask", 15f), ("_OutlineAlphaToMask", m.surface.alphaToMask ? 1f : 0f), ("_OutlineBlendOpFA", s.GetFloat("_BlendOpFA", 4f)));
        }

        // ── Lite ──

        /// <summary>Two shadow borders whose colors are textures, one matcap before lighting, a rim and an emission. One texture has the masks of all three.</summary>
        void Lite()
        {
            if (On("_UseShadow"))
            {
                var b = m.shade = new ToonShadeBlock();
                for (int i = 0; i < 2; i++)
                {
                    string n = i == 0 ? "_Shadow" : "_Shadow2nd";
                    var map = Tex(n + "ColorTex", TexRole.Color, LilSlot.Main, F.ShadeColorMap, nameof(ShadeStep.map), i);
                    // Without its texture the second one does nothing.
                    if (i == 1 && map == null) break;
                    var step = new ShadeStep { color = ColorValue.White, map = map, mapAlphaIsWeight = map != null, source = map == null ? ShadeSource.Albedo : ShadeSource.Map, receiveShadow = 0f };
                    Border(n + "Border", n + "Blur", 0.5f, i == 0 ? 0.1f : 0.3f, StepField(i), -1, true, out step.min, out step.max);
                    b.steps.Add(step);
                }
                BorderTint(b);
            }
            if (On("_UseMatCap"))
            {
                // It is sampled without its tiling, and only its color counts.
                var map = s.GetTexture("_MatCapTex", TexRole.Color, UvBase.Raw, false);
                if (map == null) Unsupported("matcapNoTexture", "_UseMatCap");
                else
                {
                    map.uv = UvSource.MatCap;
                    Note(F.Matcap, nameof(MatcapBlock.map), "_MatCapTex", 0);
                    var c = new MatcapBlock { map = map, useMapAlpha = false, order = LightOrder.BeforeLighting, blend = On("_MatCapMul") ? BlendKind.Multiply : BlendKind.Add };
                    Note(F.MatcapBlend, nameof(MatcapBlock.blend), "_MatCapMul", 0);
                    c.mask = Mask("_TriMask", LilSlot.Main, F.MatcapMask, nameof(MatcapBlock.mask), 0);
                    MatcapView(c, "_MatCap", 0);
                    m.matcaps.Add(c);
                }
            }
            if (On("_UseRim"))
            {
                var r = new RimBlock { color = Color("_RimColor", ColorValue.White, 1f, out _, F.Rim, nameof(RimBlock.color), 0), mask = Mask("_TriMask", LilSlot.Main, F.RimMask, nameof(RimBlock.mask), 0, 1) };
                r.power = Number("_RimFresnelPower", 3f, F.Rim, nameof(RimBlock.power), 0);
                Border("_RimBorder", "_RimBlur", 0.5f, 0.1f, F.RimEdge, 0, true, out r.min, out r.max);
                r.shadowMask = Number("_RimShadowMask", 0f, F.Rim, nameof(RimBlock.shadowMask), 0);
                m.rims.Add(r);
            }
            Emissions("_Emission");
        }
    }
}
