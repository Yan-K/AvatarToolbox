using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → NiloToon_Character (q7 §6). Every texture is used as it is where NiloToon samples it the same way, otherwise baked when allowed; what is left is in the report.
    /// A feature is switched on by its Float here; the keywords and passes follow in finish, from the Floats, as the inspector sets them.</summary>
    internal sealed partial class NiloToonWriter
    {
        public const float OutlineUnit = 0.003f;      // 1 of _OutlineWidth is 3 mm (q7 §5.4)
        public const float OutlineZDefault = 0.0001f; // the shader's own _OutlineZOffset

        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;

        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly UnityWriter u;
        readonly SurfaceMode mode;
        readonly UvTransform uv;
        readonly Matrix4x4 _uvMatrix;
        readonly List<(string flag, string[] textures)> _needs = new List<(string, string[])>();
        int _queue = -1;
        bool _outline;

        public NiloToonWriter(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _options = options; _result = result;
            mode = UnityWriter.ModeOf(model);
            u = new UnityWriter(model, target, mode, options, result);
            uv = u.uv;
            _uvMatrix = BakeJobs.Matrix(uv);
        }

        public void Write()
        {
            Surface();
            Base();
            Normal();
            Detail();
            Height();
            Light();
            Shade();
            Shine();
            Matcaps();
            Rims();
            Emission();
            Outline();
            Rest();
            var emitted = m.emissions.FirstOrDefault(e => !e.color.IsBlack);
            _result.finish = x =>
            {
                // A bake that failed leaves a switch without its texture.
                foreach (var (flag, textures) in _needs) if (!textures.Any(p => x.Has(p) && x.Material.GetTexture(p) != null)) x.SetFloat(flag, 0f);
                NiloToonState.Derive(x);
                x.Material.globalIlluminationFlags = x.GetFloat("_UseEmission", 0f) != 0f ? NiloToonState.EmissionFlags(emitted) : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                x.Material.enableInstancing = m.surface.instancing;
                x.Material.doubleSidedGI = m.surface.doubleSidedGI;
                x.SetQueue(_queue);
            };
        }

        // ── Report ──

        ReportEntry Add(Grade grade, F field, string member, string property, string code, int index, params string[] args)
        {
            var entry = new ReportEntry { grade = grade, field = field, member = member, property = property, code = code, index = index, args = args };
            _result.report.Add(entry);
            return entry;
        }

        ReportEntry Kept(F field, string member, string property, int index = -1) => Add(Grade.Exact, field, member, property, null, index);
        ReportEntry Near(F field, string member, string property, string code, int index = -1) => Add(Grade.Approx, field, member, property, code, index);
        ReportEntry Lost(F field, string member = null, int index = -1, string code = "notInTarget") => Add(Grade.Dropped, field, member, null, code, index);
        void LostIf(bool on, F field, string member = null, int index = -1) { if (on) Lost(field, member, index); }
        ReportEntry Off(BakeKinds kind, F field, string member = null, string property = null, int index = -1, Grade grade = Grade.Dropped) => Add(grade, field, member, property, "bakeOff", index, kind.ToString());
        void Warn(string code, string property, params string[] args) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, property = property, args = args });

        /// <summary>The switch is on now; finish turns it off again when none of the textures got there.</summary>
        void Need(string flag, params string[] textures) { t.SetFloat(flag, 1f); _needs.Add((flag, textures)); }

        // ── Textures ──

        static TexInput Live(TexInput x) => x != null && x.texture != null ? x : null;

        static ScalarInput Live(ScalarInput v)
        {
            if (v == null) return null;
            if (v.tex != null && v.tex.texture == null) return v.times == null ? null : Live(v.times);
            return v;
        }

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        /// <summary>Sampled where NiloToon samples its textures: UV0 after _BaseMap_ST, nothing of its own.</summary>
        bool OnMain(TexInput x) => x != null && x.uv == UvSource.Uv0 && x.slice < 0 && Same(BakeJobs.UvMatrix(x, uv), _uvMatrix);

        /// <summary>The ST a texture needs on top of _BaseMap_ST. False when that is not a plain ST.</summary>
        bool OwnSt(TexInput x, out Vector4 st)
        {
            st = new Vector4(1f, 1f, 0f, 0f);
            if (x == null || x.slice >= 0 || x.transform.rotation != 0f) return false;
            var tiling = x.transform.tiling; var offset = x.transform.offset;
            if (x.uvBase == UvBase.Raw)
            {
                if (uv.tiling.x == 0f || uv.tiling.y == 0f) return false;
                tiling = new Vector2(tiling.x / uv.tiling.x, tiling.y / uv.tiling.y);
                offset -= Vector2.Scale(uv.offset, tiling);
            }
            st = new Vector4(tiling.x, tiling.y, offset.x, offset.y);
            return true;
        }

        /// <summary>The ST for a texture that NiloToon samples on the raw UV0 with an ST of its own.</summary>
        bool RawSt(TexInput x, out Vector4 st)
        {
            st = new Vector4(1f, 1f, 0f, 0f);
            if (x == null || x.slice >= 0 || x.uv != UvSource.Uv0 || x.transform.rotation != 0f) return false;
            var tiling = x.transform.tiling; var offset = x.transform.offset;
            if (x.uvBase == UvBase.Main) { offset = Vector2.Scale(uv.offset, tiling) + offset; tiling = Vector2.Scale(uv.tiling, tiling); }
            st = new Vector4(tiling.x, tiling.y, offset.x, offset.y);
            return true;
        }

        BakeRequest Bake(BakeJob job, string property, BakeKinds kind, F field, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply, int index = -1, bool canScale = false)
        {
            var request = new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads, CanScale = canScale } };
            _result.bakes.Add(request);
            return request;
        }

        static Texture Baked(BakeHandle h) => h.IsConstant ? null : h.Texture;

        static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        static ColorValue Average(TexInput map) { if (map == null) return ColorValue.White; var c = TextureStats.Average(map.texture); return new ColorValue(c.r, c.g, c.b); }

        /// <summary>NiloToon's mask group: a texture, which channels by a vector, inverted, remapped (q7 §5). Null names = the slot does not have that.</summary>
        internal readonly struct MaskSlot
        {
            public readonly string texture, channel, invert, start, end;
            public readonly int fixedChannel;                      // when there is no channel vector
            public MaskSlot(string texture, string channel, string invert = null, string start = null, string end = null, int fixedChannel = 1)
            { this.texture = texture; this.channel = channel; this.invert = invert; this.start = start; this.end = end; this.fixedChannel = fixedChannel; }
        }

        /// <summary>Writes a number into a mask slot. Returns the multiplier the property beside it has to take (the constant itself when there is no texture), or −1 when nothing could be written.</summary>
        float Mask(ScalarInput v, in MaskSlot slot, BakeKinds kind, F field, string member, int index = -1)
        {
            v = Live(v);
            if (v == null) return 1f;
            if (v.IsConstant) return v.Constant;
            float k = 1f;
            var raw = v;
            // A multiplier that is the same everywhere goes beside the texture.
            if (v.times != null && v.times.IsConstant && v.times.tex == null) { k = v.times.Constant; raw = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01 }; }
            if (raw.times == null && raw.mode == MaskMode.Weighted && OnMain(raw.tex) && Fits(raw, slot, out var weights, out bool invert, out float lo, out float hi))
            {
                t.SetTexture(slot.texture, raw.tex);
                if (slot.channel != null) t.SetVector(slot.channel, weights);
                if (slot.invert != null) t.SetFloat(slot.invert, invert ? 1f : 0f);
                if (slot.start != null) { t.SetFloat(slot.start, lo); t.SetFloat(slot.end, hi); }
                Kept(field, member, slot.texture, index);
                return k;
            }
            if (!OnUv0(v)) { Lost(field, member, index, "uvSet"); return -1f; }
            if (!_options.CanBake(kind)) { Off(kind, field, member, null, index); return -1f; }
            int c = slot.channel != null ? 1 : slot.fixedChannel;
            var parts = new ScalarInput[4]; parts[c] = v;
            Bake(BakeJobs.Pack(parts[0], parts[1], parts[2], parts[3], m.mainUv, _uvMatrix), slot.texture, kind, field, Only(c), null, index);
            if (slot.channel != null) { var w = Vector4.zero; w[c] = 1f; t.SetVector(slot.channel, w); }
            if (slot.invert != null) t.SetFloat(slot.invert, 0f);
            if (slot.start != null) { t.SetFloat(slot.start, 0f); t.SetFloat(slot.end, 1f); }
            Add(Grade.Baked, field, member, slot.texture, null, index);
            return 1f;
        }

        static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        /// <summary>v = c × scale + offset as channel, invert and remap: (c' − lo) / (hi − lo), c' = 1 − c when inverted.</summary>
        static bool Fits(ScalarInput v, in MaskSlot slot, out Vector4 weights, out bool invert, out float lo, out float hi)
        {
            weights = v.weights; invert = false; lo = 0f; hi = 1f;
            if (slot.channel == null && v.SingleChannel != slot.fixedChannel) return false;
            if (v.scale == 1f && v.offset == 0f) return true;
            if (slot.invert != null && v.scale == -1f && v.offset == 1f) { invert = true; return true; }
            if (slot.start == null || v.scale == 0f) return false;
            float width = 1f / Mathf.Abs(v.scale);
            invert = v.scale < 0f;
            lo = invert ? 1f - v.offset * width : -v.offset * width;
            hi = lo + width;
            return (!invert || slot.invert != null) && lo >= -1e-4f && hi <= 1.0001f;
        }

        // ── Surface (q7 §3) ──

        void Surface()
        {
            var s = m.surface;
            bool blends = mode != SurfaceMode.Opaque && mode != SurfaceMode.Cutout;
            var cutoff = s.cutoff ?? (mode == SurfaceMode.Cutout ? 0.5f : (float?)null);
            int queue = Mathf.Clamp(NiloToonState.Queue(blends ? SurfaceMode.Transparent : mode) + s.queueOffset, 0, 5000);
            // Not carried over: the target's own standard, which keeps the outline.
            bool zWrite = s.zWrite ?? (!blends || m.outline != null);
            // In Map Only the shader's own outline stays, and the preset has to be one that has it.
            _outline = m.outline != null || _options.mapOnly;
            int preset = NiloToonState.PresetOf(blends, zWrite, queue, cutoff != null, ref _outline);
            NiloToonState.Write(t, preset);
            if (m.outline != null && !_outline) Lost(F.Outline, null, -1, "niloNoOutline");
            if (cutoff is float c) { t.SetFloat("_Cutoff", c); Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            if (!blends && !zWrite) { t.SetFloat("_ZWrite", 0f); Kept(F.SurfaceTransparent, nameof(SurfaceBlock.zWrite), "_ZWrite"); }
            Blend(s, blends);
            _queue = queue;
            if (s.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_SurfaceTypePreset");
            if (!s.castShadow) { t.SetFloat("_AllowRenderURPShadowCasterPass", 0f); Kept(F.None, nameof(SurfaceBlock.castShadow), "_AllowRenderURPShadowCasterPass"); }

            int face = s.cull == CullMode.Front ? 1 : s.cull == CullMode.Off ? 2 : 0;
            t.SetFloat("_RenderFacePreset", face);
            t.SetFloat("_Cull", (float)s.cull);
            t.SetFloat("_CullOutline", s.cull == CullMode.Front ? 2f : 1f);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            LostIf(s.cull == CullMode.Off && !s.flipBackNormal, F.SurfaceFlipBackNormal);

            t.SetFloat("_ZTest", (float)s.zTest);
            if (s.zTest != CompareFunction.LessEqual) Kept(F.None, nameof(SurfaceBlock.zTest), "_ZTest");
            t.SetFloat("_ColorMask", (float)s.colorMask);
            if (s.colorMask != ColorWriteMask.All) Kept(F.None, nameof(SurfaceBlock.colorMask), "_ColorMask");
            Stencil(s.stencil, m.outline?.stencil);
            LostIf(s.dither, F.SurfaceDither);
            LostIf(s.alphaToMask, F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask));
            LostIf(s.depthPrepass, F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, F.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(!s.fog, F.None, nameof(SurfaceBlock.fog));
            LostIf(s.shadowCutoff != null && s.shadowCutoff != s.cutoff, F.SurfaceCutout, nameof(SurfaceBlock.shadowCutoff));
            u.LoseCasterBias();

            if (s.backFace is BackFaceBlock back)
            {
                t.SetColor("_BackFaceBaseMapReplaceColor", back.color, Mathf.Clamp01(back.strength));
                if (back.order == LightOrder.BeforeLighting) Kept(F.SurfaceBackFace, nameof(SurfaceBlock.backFace), "_BackFaceBaseMapReplaceColor");
                else Near(F.SurfaceBackFace, nameof(BackFaceBlock.order), "_BackFaceBaseMapReplaceColor", "beforeLight");
            }
        }

        /// <summary>The menu of q7 §3.2 where one fits; otherwise the factors themselves, which NiloToon takes as they are.</summary>
        void Blend(SurfaceBlock s, bool blends)
        {
            if (!blends) return;
            var field = s.mode == SurfaceMode.PremultipliedTexture ? F.SurfacePremultipliedTexture : s.mode == SurfaceMode.Additive || s.mode == SurfaceMode.SoftAdditive ? F.SurfaceAdditive
                : s.mode == SurfaceMode.Multiply || s.mode == SurfaceMode.Multiply2x ? F.SurfaceMultiply : F.SurfaceTransparent;
            bool ignores = Blending.IgnoresAlpha(s);
            (int preset, BlendMode src, BlendMode dst, bool premul) state;
            switch (mode)
            {
                case SurfaceMode.PremultipliedTexture: state = (4, BlendMode.One, BlendMode.OneMinusSrcAlpha, false); break;
                case SurfaceMode.Additive: state = ignores ? (2, BlendMode.One, BlendMode.One, false) : (5, BlendMode.SrcAlpha, BlendMode.One, false); break;
                case SurfaceMode.SoftAdditive: state = ignores ? (-1, BlendMode.OneMinusDstColor, BlendMode.One, false) : (-1, BlendMode.One, BlendMode.OneMinusSrcColor, true); break;
                case SurfaceMode.Multiply: state = ignores ? (3, BlendMode.DstColor, BlendMode.Zero, false) : (6, BlendMode.DstColor, BlendMode.OneMinusSrcAlpha, true); break;
                case SurfaceMode.Multiply2x: state = (-1, BlendMode.DstColor, BlendMode.SrcColor, false); break;
                case SurfaceMode.Custom: state = (-1, s.srcColor, s.dstColor, false); break;
                default: state = (1, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, false); break;
            }
            if (state.preset >= 0) t.SetFloat("_ColorRenderStatesGroupPreset", state.preset);
            t.SetInt("_SrcBlend", (int)state.src); t.SetInt("_DstBlend", (int)state.dst);
            t.SetFloat("_PreMultiplyAlphaIntoRGBOutput", state.premul ? 1f : 0f);
            if (mode == SurfaceMode.Custom)
            {
                t.SetInt("_SrcBlendAlpha", (int)s.srcAlpha); t.SetInt("_DstBlendAlpha", (int)s.dstAlpha); t.SetInt("_BlendOp", (int)s.colorOp);
                if (s.alphaOp != s.colorOp) Near(field, nameof(SurfaceBlock.alphaOp), "_BlendOp", "blendClose");
            }
            Kept(field, nameof(SurfaceBlock.mode), state.preset >= 0 ? "_ColorRenderStatesGroupPreset" : "_SrcBlend");
            if (s.zWrite == true && mode != SurfaceMode.Opaque) Kept(F.SurfaceTransparent, nameof(SurfaceBlock.zWrite), "_ZWrite");
        }

        static readonly (CompareFunction compare, StencilOp pass)[] s_stencilPresets =
            { ((CompareFunction)0, StencilOp.Keep), (CompareFunction.Always, StencilOp.Replace), (CompareFunction.NotEqual, StencilOp.Keep), (CompareFunction.Equal, StencilOp.Keep), (CompareFunction.NotEqual, StencilOp.Replace) };

        /// <summary>One reference for both; read and write masks are 127, fail and depth fail keep (q7 §3.4).</summary>
        void Stencil(StencilBlock main, StencilBlock outline)
        {
            if (main == null && outline == null) return;
            var s = main ?? new StencilBlock { compare = 0 };
            int reference = (main ?? outline).reference;
            if (reference > 127) Warn("clamped", "_StencilRef");
            t.SetFloat("_StencilRef", reference & 127);
            t.SetFloat("_StencilComp", (float)s.compare); t.SetFloat("_StencilPass", (float)s.pass);
            var o = outline ?? s;
            t.SetFloat("_StencilCompOutline", (float)o.compare); t.SetFloat("_StencilPassOutline", (float)o.pass);
            int preset = Array.IndexOf(s_stencilPresets, (s.compare, s.pass));
            t.SetFloat("_StencilPreset", preset < 0 ? 0 : preset);
            bool simple = (main ?? outline).readMask is int r && (r == 255 || r == 127) && (main ?? outline).writeMask is int w && (w == 255 || w == 127)
                && s.fail == StencilOp.Keep && s.zFail == StencilOp.Keep && (outline == null || main == null || outline.reference == main.reference);
            if (simple && reference <= 127) Kept(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilComp"); else Near(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilComp", "stencilSimple");
        }

        // ── Base color ──

        void Base()
        {
            var b = m.baseColor;
            var adjust = b.adjust; var alpha = m.alpha;
            // Native HSVG comes before the color and the layers, as in the model; layers are baked, so only without them.
            bool hsvg = adjust != null && adjust.ops.Count > 0 && m.layers.Count == 0 && adjust.TryGetHsvg(out _, out _, out _, out _) && (Live(adjust.mask) == null || HsvgMask(adjust.mask));
            bool nativeAlpha = alpha != null && mode != SurfaceMode.Opaque && NativeAlpha(alpha);
            if (hsvg) b.adjust = null;
            if (nativeAlpha) m.alpha = null;
            BasePlan plan;
            try { plan = u.PlanBase(false, false, false); }
            finally { b.adjust = adjust; m.alpha = alpha; }
            if (nativeAlpha && alpha.combine == AlphaCombine.Replace) plan.opacity = 1f;
            if (m.pbr is PbrBlock pbr && pbr.workflow == PbrWorkflow.Specular) ToMetallic(pbr, plan);
            u.WriteBase(plan, "_BaseMap", "_BaseColor");
            LostIf(b.vertexColor > 0f || b.vertexAlpha > 0f, F.BaseVertexColor);
            if (hsvg) Hsvg(adjust);
            if (nativeAlpha) WriteAlpha(alpha, b.opacity);
        }

        // ── Specular workflow ──

        float _metallic;
        BaseBlock _flow;

        /// <summary>NiloToon's reflection has only the Metallic workflow: the specular color says how metallic it is, and the base color changes with it (as UnityWriter.ToMetallic).
        /// With textures both are baked; otherwise numbers, from the average of the specular texture when it can't be baked.</summary>
        void ToMetallic(PbrBlock p, BasePlan plan)
        {
            var map = Live(p.specularMap);
            if (map != null && (map.uv != UvSource.Uv0 || map.slice >= 0)) { Lost(F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), -1, "uvSet"); map = null; }
            if ((plan.map != null || map != null) && !plan.Bakes && _options.CanBake(BakeKinds.MainColor) && _options.CanBake(BakeKinds.Masks)) { plan.flow = FlowOut.Base; _flow = plan.Block; return; }
            if (map != null) Near(F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), "_GenericReflectionMetallic", "average");
            _metallic = UnityWriter.MetallicOf(ref plan.color, map == null ? p.specular : p.specular * Average(map));
        }

        bool HsvgMask(ScalarInput mask) => mask.times == null && mask.SingleChannel == 0 && mask.scale == 1f && mask.offset == 0f && OnMain(mask.tex);

        void Hsvg(AdjustBlock a)
        {
            a.TryGetHsvg(out float hue, out float saturation, out float value, out float gamma);
            t.SetFloat("_BaseMapHue", Mathf.Repeat(hue + 0.5f, 1f) - 0.5f); t.SetFloat("_BaseMapSaturation", saturation); t.SetFloat("_BaseMapValue", value); t.SetFloat("_BaseMapGamma", gamma);
            bool clamped = saturation > 2f || value > 2f || gamma < 0.01f || gamma > 2f;
            if (clamped) Near(F.BaseAdjust, nameof(BaseBlock.adjust), "_BaseMapHue", "clamped"); else Kept(F.BaseAdjust, nameof(BaseBlock.adjust), "_BaseMapHue");
            if (Live(a.mask) is ScalarInput mask)
            {
                t.SetTexture("_BaseMapHSVGMaskTex", mask.tex);
                Need("_UseBaseMapHSVGMask", "_BaseMapHSVGMaskTex");
                Kept(F.BaseAdjust, nameof(AdjustBlock.mask), "_BaseMapHSVGMaskTex");
            }
        }

        /// <summary>NiloToon's alpha override: combine(texture alpha, saturate(dot(texture, channels) × scale + offset)), then times the color's alpha.</summary>
        bool NativeAlpha(AlphaBlock a)
        {
            var mask = Live(a.mask);
            if (mask == null || mask.IsConstant || a.fresnel != null || a.scale != 1f || a.offset != 0f) return false;
            if (mask.times != null || mask.mode != MaskMode.Weighted || mask.tex.slice >= 0) return false;
            return OnMain(mask.tex) || UvIndex(mask.tex) > 0 && mask.tex.transform.IsIdentity && mask.tex.uvBase == UvBase.Main;
        }

        static int UvIndex(TexInput x) => x.uv == UvSource.Uv1 ? 1 : x.uv == UvSource.Uv2 ? 2 : x.uv == UvSource.Uv3 ? 3 : 0;

        void WriteAlpha(AlphaBlock a, float opacity)
        {
            var mask = a.mask;
            t.SetTexture("_AlphaOverrideTex", mask.tex);
            t.SetVector("_AlphaOverrideTexChannelMask", mask.weights);
            t.SetFloat("_AlphaOverrideTexInvertColor", 0f);
            t.SetFloat("_AlphaOverrideTexValueScale", mask.scale); t.SetFloat("_AlphaOverrideTexValueOffset", mask.offset);
            t.SetFloat("_AlphaOverrideTexUVIndex", UvIndex(mask.tex));
            t.SetFloat("_AlphaOverrideMode", (float)a.combine);
            t.SetFloat("_AlphaOverrideStrength", 1f);
            Need("_UseAlphaOverrideTex", "_AlphaOverrideTex");
            // Added or taken away before the color's alpha multiplies, not after.
            if ((a.combine == AlphaCombine.Add || a.combine == AlphaCombine.Subtract) && opacity != 1f) Near(F.AlphaMask, nameof(AlphaBlock.combine), "_AlphaOverrideMode", "layerAlpha");
            else Kept(F.AlphaMask, nameof(AlphaBlock.mask), "_AlphaOverrideTex");
        }

        // ── Normals, detail, parallax ──

        void Normal()
        {
            var first = m.normal?.first; var map = Live(first?.map);
            if (map == null) return;
            u.Normal(true, "_BumpMap", "_BumpScale");
            if (map.uv == UvSource.Uv0) Need("_UseNormalMap", "_BumpMap");
        }

        /// <summary>Detail as URP has it, after _BaseMap_ST, with _DetailMapsScaleTiling of its own and the first or second UV.</summary>
        void Detail()
        {
            var d = m.detail; var n = m.normal?.second;
            var color = Live(d?.albedo); var bumps = Live(n?.map);
            bool Sees(TexInput x) => x.uv == UvSource.Uv0 || x.uv == UvSource.Uv1;
            if (color != null && !Sees(color)) { Lost(F.DetailAlbedo, code: "uvSet"); color = null; }
            if (bumps != null && !Sees(bumps)) { Lost(F.NormalSecond, code: "uvSet"); bumps = null; }
            var lead = color ?? bumps;
            if (lead == null) return;
            if (!OwnSt(lead, out var st)) { Lost(color != null ? F.DetailAlbedo : F.NormalSecond, nameof(TexInput.transform), -1, "uvChain"); return; }
            if (bumps != null && color != null && (bumps.uv != color.uv || !OwnSt(bumps, out var other) || (other - st).sqrMagnitude > 1e-8f)) { Lost(F.NormalSecond, nameof(NormalLayer.map), -1, "sharedStrength"); bumps = null; }
            t.SetVector("_DetailMapsScaleTiling", st);
            if (st != new Vector4(1f, 1f, 0f, 0f)) Kept(F.TexOwnTiling, null, "_DetailMapsScaleTiling");
            t.SetFloat("_DetailUseSecondUv", lead.uv == UvSource.Uv1 ? 1f : 0f);
            if (lead.uv == UvSource.Uv1) Kept(F.TexUvSet, null, "_DetailUseSecondUv");
            if (lead.transform.HasMotion) Near(color != null ? F.DetailAlbedo : F.NormalSecond, nameof(TexInput.transform), null, "uvMotion");
            var at = BakeJobs.Then(_uvMatrix, UvMath.St(st));

            if (color != null)
            {
                if (d.mode == DetailMode.X2Linear && color.slice < 0)
                {
                    t.SetTexture("_DetailAlbedoMap", color);
                    t.SetFloat("_DetailAlbedoMapScale", Mathf.Clamp(d.strength, 0f, 20f));
                    Kept(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap");
                    if (d.strength <= 20f) Kept(F.DetailAlbedo, nameof(DetailBlock.strength), "_DetailAlbedoMapScale"); else Near(F.DetailAlbedo, nameof(DetailBlock.strength), "_DetailAlbedoMapScale", "clamped");
                }
                else if (!_options.CanBake(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, F.DetailAlbedo, nameof(DetailBlock.albedo)); color = null; }
                else
                {
                    var still = color.Clone(); still.transform = new UvTransform { tiling = color.transform.tiling, offset = color.transform.offset };
                    Bake(BakeJobs.Detail(new DetailBlock { albedo = still, mode = d.mode, strength = d.strength }, null, DetailMode.X2Linear, 1f, m.baseColor.color, m.mainUv, at), "_DetailAlbedoMap", BakeKinds.MainColor, F.DetailAlbedo, Rgb, null);
                    t.SetFloat("_DetailAlbedoMapScale", 1f);
                }
            }
            if (bumps != null)
            {
                t.SetTexture("_DetailNormalMap", bumps);
                t.SetFloat("_DetailNormalMapScale", n.scale);
                Kept(F.NormalSecond, nameof(NormalLayer.scale), "_DetailNormalMapScale");
                bool blends = m.normal.secondBlend == NormalBlend.Rnm && (n.mask == null || m.normal.secondMaskLerp);
                if (blends) Kept(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap"); else Near(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap", "normalBlend");
            }
            if (color == null && bumps == null) return;
            Need("_UseDetailMap", "_DetailAlbedoMap", "_DetailNormalMap");
            var mask = color != null ? Live(d.mask) : Live(n.mask);
            if (mask != null && !(mask.IsConstant && mask.Constant >= 1f))
            {
                float k = Mask(mask, new MaskSlot("_DetailMask", "_DetailMaskChannelMask", "_DetailMaskInvertColor"), BakeKinds.Masks, color != null ? F.DetailAlbedo : F.NormalSecond, nameof(DetailBlock.mask));
                if (k >= 0f && k < 1f && color != null) t.SetFloat("_DetailAlbedoMapScale", t.GetFloat("_DetailAlbedoMapScale", 1f) * k);
            }
        }

        void Height()
        {
            var h = m.height; var map = Live(h?.map);
            if (map == null || map.IsConstant || h.amplitude == 0f) return;
            float amplitude = h.amplitude, center = h.center;
            if (map.times == null && map.scale > 0f && map.offset >= 0f && map.scale + map.offset <= 1f)
            {
                amplitude *= map.scale; center = (center - map.offset) / map.scale;
                map = new ScalarInput { tex = map.tex, mode = map.mode, weights = map.weights };
            }
            if (Mask(map, new MaskSlot("_ParallaxMap", "_ParallaxMapChannelMask"), BakeKinds.Masks, F.Height, nameof(HeightBlock.map)) < 0f) return;
            Need("_ParallaxMapEnable", "_ParallaxMap");
            float depth = Mathf.Clamp(amplitude, -0.5f, 0.5f);
            t.SetFloat("_Parallax", depth);
            if (depth == amplitude) Kept(F.Height, nameof(HeightBlock.amplitude), "_Parallax"); else Near(F.Height, nameof(HeightBlock.amplitude), "_Parallax", "clamped");
            if (Mathf.Abs(center - 0.5f) > 1e-3f) Near(F.Height, nameof(HeightBlock.center), null, "heightCenter");
            if (h.steepParallax) Near(F.Height, nameof(HeightBlock.steepParallax), null, "heightOneStep");
        }

        // ── Light ──

        void Light()
        {
            var l = m.lighting;
            bool unlit = l.model == LightingModel.Unlit;
            t.SetFloat("_AsUnlit", unlit ? 1f : Mathf.Clamp01(l.unlit));
            if (unlit || l.unlit > 0f) Kept(F.LightingUnlit, nameof(LightingBlock.unlit), "_AsUnlit");
            t.SetFloat("_IndirectLightFlatten", Mathf.Clamp01(l.indirectFlatten));
            if (l.indirectFlatten > 0f) Kept(F.LightingFlat, nameof(LightingBlock.indirectFlatten), "_IndirectLightFlatten");
            // NiloToon takes the brighter of the sun and the ambient light, other shaders add them.
            if (!unlit && l.unlit < 1f) Near(F.LightingMinMax, null, null, "niloAmbient");
            // Limits of the brightness are set for the whole scene, in NiloToon's Volume.
            LostIf(l.min != null || l.max != null, F.LightingMinMax);
            LostIf(l.monochrome > 0f, F.LightingMonochrome);
            LostIf(l.direction != null, F.LightingDirection);
        }

        // ── Emission ──

        void Emission()
        {
            var list = new List<(EmissionBlock e, int i)>();
            for (int i = 0; i < m.emissions.Count; i++)
            {
                var e = m.emissions[i];
                if (e.color.IsBlack || e.strength <= 0f) continue;
                var map = Live(e.map);
                if (map != null && map.uv != UvSource.Uv0 || !OnUv0(Live(e.mask))) { Lost(F.Emission, null, i, "uvSet"); continue; }
                LostIf(e.blink != null, F.EmissionBlink, null, i);
                LostIf(e.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), i);
                if (e.blend != BlendKind.Add) Near(F.Emission, nameof(EmissionBlock.blend), null, "emissionAdded", i);
                list.Add((e, i));
            }
            if (list.Count == 0) return;
            var (first, at) = list[0];
            float strength = first.strength * (first.blink?.max ?? 1f);
            if (mode != SurfaceMode.Opaque && mode != SurfaceMode.Cutout) foreach (var (e, i) in list) if (!e.fadeWithAlpha) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", i);
            t.SetFloat("_UseEmission", 1f);
            t.SetFloat("_EmissionIntensity", 1f);
            t.SetFloat("_MultiplyBaseColorToEmissionColor", Mathf.Clamp01(first.albedoTint));
            if (first.albedoTint > 0f) Kept(F.Emission, nameof(EmissionBlock.albedoTint), "_MultiplyBaseColorToEmissionColor", at);

            var map0 = Live(first.map);
            bool own = map0 == null || OwnSt(map0, out _);
            bool alphaFree = !first.useMapAlpha || map0 == null || !ImportedAs.HasAlpha(map0.texture);
            if (list.Count == 1 && own && alphaFree)
            {
                t.SetColor("_EmissionColor", first.color * strength, 1f);
                Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", at);
                if (map0 != null)
                {
                    OwnSt(map0, out var st);
                    t.SetTexture("_EmissionMap", map0);
                    t.SetVector("_EmissionMapTilingXyOffsetZw", st);
                    t.SetVector("_EmissionMapUVScrollSpeed", new Vector4(map0.transform.scroll.x, map0.transform.scroll.y, 0f, 0f));
                    Kept(F.Emission, nameof(EmissionBlock.map), "_EmissionMap", at);
                    if (st != new Vector4(1f, 1f, 0f, 0f) || map0.transform.HasMotion) Kept(F.EmissionOwnUv, null, "_EmissionMapTilingXyOffsetZw", at);
                    LostIf(map0.transform.rotationSpeed != 0f, F.EmissionOwnUv, nameof(UvTransform.rotationSpeed), at);
                }
                var mask = Live(first.mask);
                if (mask != null)
                {
                    float k = Mask(mask, new MaskSlot("_EmissionMaskMap", "_EmissionMaskMapChannelMask", "_EmissionMaskMapInvertColor", "_EmissionMaskMapRemapStart", "_EmissionMaskMapRemapEnd"), BakeKinds.Masks, F.EmissionMask, nameof(EmissionBlock.mask), at);
                    if (k > 0f && k != 1f) t.SetColor("_EmissionColor", first.color * strength * k, 1f);
                }
                ColorOverTime(first, at);
                return;
            }
            if (!_options.CanBake(BakeKinds.Emission))
            {
                foreach (var (e, i) in list) Off(BakeKinds.Emission, F.Emission, null, null, i);
                t.SetFloat("_UseEmission", 0f);
                return;
            }
            // Everything in one texture, the color of a single one stays a property.
            bool alone = list.Count == 1;
            var parts = list.Select(x => x.e).ToList();
            if (alone) parts[0] = new EmissionBlock { color = ColorValue.White, map = first.map, useMapAlpha = first.useMapAlpha, mask = first.mask, albedoTint = 0f, gi = first.gi };
            var color = alone ? first.color * strength : ColorValue.White;
            t.SetFloat("_MultiplyBaseColorToEmissionColor", alone ? Mathf.Clamp01(first.albedoTint) : 0f);
            var notes = list.Select(x => Add(Grade.Baked, F.Emission, null, "_EmissionMap", "merged", x.i)).ToList();
            Bake(BakeJobs.EmissionStack(parts, m.baseColor, m.mainUv, _uvMatrix), "_EmissionMap", BakeKinds.Emission, F.Emission, Rgb, (x, h) =>
            {
                if (h.Error != null) { foreach (var n in notes) { n.grade = Grade.Dropped; n.code = "bakeFailed"; n.args = new[] { h.Error }; } x.SetFloat("_UseEmission", 0f); return; }
                var k = h.IsConstant ? h.Constant : Vector4.one;
                var c = new ColorValue(color.r * k.x * h.HdrScale.x, color.g * k.y * h.HdrScale.y, color.b * k.z * h.HdrScale.z);
                x.SetBaked("_EmissionMap", Baked(h));
                x.SetColor("_EmissionColor", c, 1f);
            }, alone ? at : -1, true);
            if (alone) ColorOverTime(first, at);
        }

        void ColorOverTime(EmissionBlock e, int index)
        {
            if (Live(e.colorOverTime) is not TexInput ramp) return;
            t.SetTexture("_EmissionAnimTintRampMap", ramp);
            t.SetFloat("_EmissionAnimTintRampMapSpeed", e.colorOverTimeSpeed);
            Need("_EnableEmissionAnimTintRampMap", "_EmissionAnimTintRampMap");
            Kept(F.Emission, nameof(EmissionBlock.colorOverTime), "_EmissionAnimTintRampMap", index);
        }

        /// <summary>One that gives no light now, with the switch as it was. False = its texture or its mask can't go there as it is; then nothing is written.</summary>
        public bool DarkEmission(EmissionBlock e)
        {
            var map = Live(e.map); var st = Vector4.zero;
            if (map != null && (map.uv != UvSource.Uv0 || map.transform.rotationSpeed != 0f || !OwnSt(map, out st)) || !DarkReader.SameAlpha(e, false)) return false;
            float part = Mask(e.mask, new MaskSlot("_EmissionMaskMap", "_EmissionMaskMapChannelMask", "_EmissionMaskMapInvertColor", "_EmissionMaskMapRemapStart", "_EmissionMaskMapRemapEnd"), BakeKinds.Masks, F.EmissionMask, nameof(EmissionBlock.mask), 0);
            if (_result.report.Any(r => r.grade != Grade.Exact)) return false;
            if (map != null)
            {
                t.SetTexture("_EmissionMap", map);
                t.SetVector("_EmissionMapTilingXyOffsetZw", st);
                t.SetVector("_EmissionMapUVScrollSpeed", new Vector4(map.transform.scroll.x, map.transform.scroll.y, 0f, 0f));
            }
            t.SetColor("_EmissionColor", e.color, 1f);
            t.SetFloat("_EmissionIntensity", Mathf.Clamp(e.strength * part, 0f, 100f));
            t.SetFloat("_MultiplyBaseColorToEmissionColor", Mathf.Clamp01(e.albedoTint));
            t.SetFloat("_UseEmission", e.off ? 0f : 1f);
            t.SetKeyword("_EMISSION", !e.off);
            t.Material.globalIlluminationFlags = NiloToonState.EmissionFlags(e.off ? null : e);
            return true;
        }

        // ── Outline (q7 §5.4) ──

        void Outline()
        {
            var o = m.outline;
            if (o == null || !_outline) return;
            float meters = o.width;
            if (o.space == OutlineSpace.Screen)
            {
                // A share of the screen height, at one metre with a 60° view.
                meters = o.width * 1.1547f;
                t.SetFloat("_OutlineUniformLengthInViewSpace", 1f);
                Near(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineUniformLengthInViewSpace", "outlineScreen");
            }
            else if (o.space == OutlineSpace.Object) Near(F.Outline, nameof(OutlineBlock.space), "_OutlineWidth", "outlineNoScale");
            float w = meters / OutlineUnit;
            if (w <= 32f) { t.SetFloat("_OutlineWidth", w); t.SetFloat("_OutlineWidthExtraMultiplier", 1f); }
            else { t.SetFloat("_OutlineWidth", 1f); t.SetFloat("_OutlineWidthExtraMultiplier", Mathf.Min(w, 2048f)); }
            if (w <= 2048f) Kept(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth"); else Near(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth", "clamped");
            t.SetFloat("_OutlineApplyAutoWidthAdjustment", o.nearFade > 0f ? 1f : 0f);
            if (o.nearFade > 0f) Near(F.Outline, nameof(OutlineBlock.nearFade), "_OutlineApplyAutoWidthAdjustment", "outlineNear");

            if (Live(o.mask) is ScalarInput mask) OutlineMask(mask);
            if (o.vertexWidth != VertexChannel.None)
            {
                var v = Vector4.zero; v[(int)o.vertexWidth - 1] = 1f;
                t.SetFloat("_UseOutlineWidthMaskFromVertexColor", 1f);
                t.SetVector("_OutlineWidthMaskFromVertexColor", v);
                Kept(F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_OutlineWidthMaskFromVertexColor");
            }
            LostIf(o.vertexNormal, F.Outline, nameof(OutlineBlock.vertexNormal));
            LostIf(o.highlight != null, F.Outline, nameof(OutlineBlock.highlight));

            // Multiplied by the main color; a fixed color that takes light; or one that does not (q7 §5.4).
            t.SetColor("_OutlineTintColorSkinAreaOverride", new ColorValue(0.4f, 0.2f, 0.2f), 0f);
            if (o.albedoTint >= 0.5f)
            {
                t.SetColor("_OutlineTintColor", o.color, 1f);
                if (o.albedoTint < 1f) Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineTintColor", "outlineTint"); else Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineTintColor");
                if (o.lit < 1f) Near(F.OutlineUnlit, nameof(OutlineBlock.lit), null, "shadingClose");
            }
            else if (o.lit >= 0.5f)
            {
                t.SetColor("_OutlineTintColor", ColorValue.White, 1f);
                t.SetFloat("_OutlineUsePreLightingReplaceColor", 1f);
                t.SetColor("_OutlinePreLightingReplaceColor", o.color, 1f);
                Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlinePreLightingReplaceColor", "outlineTint");
            }
            else
            {
                t.SetFloat("_OutlineUseReplaceColor", 1f);
                t.SetColor("_OutlineReplaceColor", o.color, 1f);
                if (o.albedoTint > 0f || o.lit > 0f) Near(F.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineReplaceColor", "outlineTint"); else Kept(F.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineReplaceColor");
            }
            Kept(F.Outline, nameof(OutlineBlock.color), "_OutlineTintColor");
            OutlineMap(o);
            t.SetFloat("_OutlineZOffset", Mathf.Max(o.depthOffset, OutlineZDefault));
            if (o.depthOffset > 0f) Kept(F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_OutlineZOffset");
        }

        /// <summary>The width texture is read in the vertex shader on the raw UV0, with an ST of its own.</summary>
        void OutlineMask(ScalarInput mask)
        {
            if (mask.IsConstant) { t.SetFloat("_OutlineWidth", t.GetFloat("_OutlineWidth", 0.5f) * mask.Constant); return; }
            if (mask.times == null && mask.mode == MaskMode.Weighted && mask.scale == 1f && mask.offset == 0f && RawSt(mask.tex, out var st) && !mask.tex.transform.HasMotion)
            {
                t.SetTexture("_OutlineWidthTex", mask.tex);
                t.SetVector("_OutlineWidthTexTilingXyOffsetZw", st);
                t.SetVector("_OutlineWidthTexChannelMask", mask.weights);
                Need("_UseOutlineWidthTex", "_OutlineWidthTex");
                Kept(F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineWidthTex");
                return;
            }
            if (!OnUv0(mask)) { Lost(F.OutlineMask, nameof(OutlineBlock.mask), -1, "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, F.OutlineMask, nameof(OutlineBlock.mask)); return; }
            Bake(BakeJobs.Pack(null, mask, null, null, m.mainUv, Matrix4x4.identity), "_OutlineWidthTex", BakeKinds.Masks, F.OutlineMask, Only(1), null);
            t.SetVector("_OutlineWidthTexChannelMask", new Vector4(0f, 1f, 0f, 0f));
            Need("_UseOutlineWidthTex", "_OutlineWidthTex");
            Add(Grade.Baked, F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineWidthTex", null, -1);
        }

        void OutlineMap(OutlineBlock o)
        {
            var map = Live(o.map);
            if (map == null) { LostIf(o.adjust != null, F.OutlineMap, nameof(OutlineBlock.adjust)); return; }
            if (o.adjust == null && OnMain(map))
            {
                t.SetTexture("_OutlineTintColorMap", map);
                Need("_UseOutlineTintColorMap", "_OutlineTintColorMap");
                Kept(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTintColorMap");
                return;
            }
            if (map.uv != UvSource.Uv0) { Lost(F.OutlineMap, nameof(OutlineBlock.map), -1, "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, F.OutlineMap, nameof(OutlineBlock.map)); return; }
            Bake(BakeJobs.OutlineMap(o, false, m.mainUv, _uvMatrix), "_OutlineTintColorMap", BakeKinds.MainColor, F.OutlineMap, Rgb, null);
            Need("_UseOutlineTintColorMap", "_OutlineTintColorMap");
            Add(Grade.Baked, F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTintColorMap", null, -1);
        }

        // ── What NiloToon does not have, or has in its own way ──

        void Rest()
        {
            var x = m.extra;
            t.SetFloat("_IsFace", m.source.isFace ? 1f : 0f);
            t.SetFloat("_IsSkin", 0f);
            if (x.depthRim is DepthRimBlock rim)
            {
                // Six times as bright as a rim of the same strength (q7 §5.17).
                t.SetFloat("_DepthTexRimLightUsage", 1f);
                t.SetColor("_DepthTexRimLightTintColor", rim.color, 1f);
                t.SetFloat("_DepthTexRimLightIntensity", Mathf.Clamp(rim.strength * 6f, 0f, 32f));
                Near(F.DepthRim, null, "_DepthTexRimLightUsage", "needsDepth");
            }
            else t.SetFloat("_DepthTexRimLightUsage", 0f);
            // The shadow that goes with it is not in the model: off, as in the shaders it comes from.
            t.SetFloat("_DepthTexShadowUsage", 0f);

            if (m.dissolve is DissolveBlock d) Dissolve(d);
            MainUvMotion();
            LostIf(m.uvMotionMask != null, F.MainUvMotion, nameof(MaterialModel.uvMotionMask));
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            LostIf(m.backlight != null, F.Backlight);
            LostIf(m.glitter != null, F.Glitter);
            LostIf(m.distanceFade != null, F.DistanceFade);
            LostIf(m.refraction != null, F.Refraction);
            LostIf(m.gem != null, F.Gem);
            LostIf(m.fur != null, F.Fur);
            LostIf(m.udim != null, F.Udim);
            LostIf(x.vrcFallback != null, F.VrcFallback);
            LostIf(x.ltcgi == true, F.None, nameof(ExtraBlock.ltcgi));
            LostIf(x.lightVolumes == true, F.None, nameof(ExtraBlock.lightVolumes));
        }

        /// <summary>Scroll and turning of UV0, NiloToon's UV edit (q7 §5.1).</summary>
        void MainUvMotion()
        {
            var main = m.mainUv;
            if (!main.HasMotion && main.rotation == 0f) return;
            t.SetFloat("_EnableUVEditGroup", 1f);
            t.SetVector("_UV0ScrollSpeed", new Vector4(main.scroll.x, main.scroll.y, 0f, 0f));
            t.SetFloat("_UV0RotatedAngle", main.rotation);
            t.SetFloat("_UV0RotateSpeed", main.rotationSpeed);
            bool same = main.pivot == new Vector2(0.5f, 0.5f) && main.order == UvOrder.TileThenRotate;
            if (main.HasMotion) { if (same) Kept(F.MainUvMotion, nameof(UvTransform.scroll), "_UV0ScrollSpeed"); else Near(F.MainUvMotion, nameof(UvTransform.scroll), "_UV0ScrollSpeed", "uvChain"); }
            if (main.rotation != 0f) { if (same) Kept(F.MainUvTiling, nameof(UvTransform.rotation), "_UV0RotatedAngle"); else Near(F.MainUvTiling, nameof(UvTransform.rotation), "_UV0RotatedAngle", "uvChain"); }
        }

        void Dissolve(DissolveBlock d)
        {
            var map = Live(d.map);
            if (map == null) return;
            if (map.tex == null) { Lost(F.Dissolve); return; }
            float k = Mask(map, new MaskSlot("_PerMaterialDissolveThresholdMap", "_PerMaterialDissolveThresholdMapChannelMask", "_PerMaterialDissolveThresholdMapInvertColor"), BakeKinds.Masks, F.Dissolve, nameof(DissolveBlock.map));
            if (k < 0f) return;
            t.SetFloat("_PerMaterialDissolveCutoff", d.amount);
            t.SetFloat("_PerMaterialDissolveEdgeWidth", d.edgeWidth);
            t.SetColor("_PerMaterialDissolveEdgeColor", d.edgeColor, 1f);
            Need("_EnablePerMaterialDissolve", "_PerMaterialDissolveThresholdMap");
            Near(F.Dissolve, null, "_EnablePerMaterialDissolve", "dissolveEdge");
        }
    }
}
