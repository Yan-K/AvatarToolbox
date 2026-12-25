using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → UTS2, its URP shader or Unity Toon Shader (q13 §3, §5.2). Two shadow steps, one MatCap that adds or multiplies, one rim, one emission. Every texture has its own ST; Unity Toon Shader gives the shadow and clipping textures that of the main one.
    /// Which file of UTS2 it is, or which keywords, is in the shape. While a texture is being asked for, the material already has what comes closest without it.</summary>
    internal sealed class UtsWriter
    {
        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;
        const float Sharp = 0.0001f;                               // the smallest feather
        const float Ambient = 0.3f;                                // how bright the dark side is in ordinary light: ambient light / sun

        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly UtsShape _shape;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly SurfaceMode _mode;                                // Opaque, Cutout or Transparent
        readonly bool _blends;
        readonly UvTransform _uv;                                  // the ST of _MainTex
        readonly Matrix4x4 _uvMatrix;

        // What depends on textures that are baked first.
        readonly ColorValue?[] _ofMain = new ColorValue?[2];       // a shadow color that is the main texture × the main color × this
        ColorValue? _outlineOfMain;                                // the same for the outline
        bool _oneShade, _matcapNormal, _alphaInMain;
        int _queue;

        public UtsWriter(MaterialModel model, IMaterialAccess target, UtsShape shape, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _shape = shape; _options = options; _result = result;
            var mode = UnityWriter.ModeOf(model);
            if (mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive || mode == SurfaceMode.Multiply) Blending.Settle(model);
            _mode = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout ? mode : SurfaceMode.Transparent;
            _blends = _mode == SurfaceMode.Transparent;
            _uv = new UvTransform { tiling = model.mainUv.tiling, offset = model.mainUv.offset };
            _uvMatrix = BakeJobs.Matrix(_uv);
        }

        public void Write()
        {
            Surface();
            Base();
            Normal();
            Light();
            Shade();
            Highlight();
            Rim();
            Matcap();
            Emission();
            Outline();
            Rest();
            UtsState.Notes(t, _shape, _result);
            _result.finish = Finish;
        }

        void Finish(IMaterialAccess target)
        {
            if (_options.mapOnly)
            {
                if (_matcapNormal) Copy(target, "_NormalMap", "_NormalMapForMatCap");
                UtsState.Show(target, _shape.kind);
                if (_shape.kind != UtsKind.Files)
                {
                    _shape.grade = target.GetInt("_utsTechnique", 0) == 1;
                    _shape.angelRing = _shape.grade && target.GetFloat("_AngelRing", 0f) >= 0.5f;
                }
                State(target);
                return;
            }
            var color = target.GetColor("_BaseColor", ColorValue.White, out float alpha);
            // The shader does not read this alpha: what a bake left to it goes on top of the texture.
            if (_alphaInMain && _blends && alpha < 0.999f && target.Has("_Tweak_transparency")) target.SetFloat("_Tweak_transparency", alpha - 1f);

            bool first = _ofMain[0] != null, second = _ofMain[1] != null;
            target.SetFloat("_Use_BaseAs1st", first ? 1f : 0f);
            if (first) target.SetColor("_1st_ShadeColor", _ofMain[0].Value * color, 1f);
            target.SetFloat("_Use_1stAs2nd", _oneShade || first && second ? 1f : 0f);
            if (_oneShade) target.SetColor("_2nd_ShadeColor", target.GetColor("_1st_ShadeColor", ColorValue.White, out _), 1f);
            else if (second)
            {
                target.SetColor("_2nd_ShadeColor", _ofMain[1].Value * color, 1f);
                if (!first) Copy(target, "_MainTex", "_2nd_ShadeMap");
            }
            if (_outlineOfMain is ColorValue ratio) { Copy(target, "_MainTex", "_OutlineTex"); target.SetColor("_Outline_Color", ratio * color, 1f); }
            if (_matcapNormal) { Copy(target, "_NormalMap", "_NormalMapForMatCap"); target.SetFloat("_BumpScaleMatcap", target.GetFloat("_BumpScale", 1f)); }
            State(target);
        }

        static void Copy(IMaterialAccess target, string from, string to)
        {
            target.SetBaked(to, target.GetTexture(from, TexRole.Data, UvBase.Raw, false)?.texture);
            target.GetTiling(from, out var tiling, out var offset);
            target.SetTiling(to, tiling, offset);
        }

        void State(IMaterialAccess target)
        {
            UtsState.Apply(target, _shape.kind, _shape, _queue);
            if (_shape.ownStencil && _shape.kind != UtsKind.Files)
            {
                var s = m.surface.stencil;
                target.SetInt("_StencilComp", (int)s.compare); target.SetInt("_StencilOpPass", (int)s.pass); target.SetInt("_StencilOpFail", (int)s.fail);
            }
            target.SetPass("ShadowCaster", m.surface.castShadow);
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
        static void Failed(ReportEntry entry, BakeHandle handle, Grade grade = Grade.Dropped) { entry.grade = grade; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }

        /// <summary>Within what its slider allows, or the inspector moves it.</summary>
        void Within(float value, float min, float max, F field, string member, string property, int index = -1)
        {
            if (value < min - 1e-4f || value > max + 1e-4f) Near(field, member, property, "inspectorResets", index); else Kept(field, member, property, index);
        }

        void On(string property, bool on = true) => t.SetFloat(property, on ? 1f : 0f);

        // ── Textures ──

        static TexInput Live(TexInput tex) => tex?.texture != null ? tex : null;

        static ScalarInput Live(ScalarInput v)
        {
            if (v == null || Live(v.tex) == v.tex && Live(v.times) == v.times) return v;
            return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
        }

        static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        static ColorValue Average(TexInput tex)
        {
            if (tex?.texture == null) return ColorValue.White;
            var c = TextureStats.Average(tex.texture);
            return new ColorValue(c.r, c.g, c.b);
        }

        static float Middle(ScalarInput v) => v == null ? 1f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset) * Middle(v.times);

        static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        /// <summary>What a color property still has to multiply a finished texture by.</summary>
        static ColorValue Rest(BakeHandle h)
        {
            var k = h.IsConstant ? (Vector3)h.Constant : Vector3.one;
            for (int i = 0; i < 3; i++) k[i] *= (h.Remaining?[i] == null ? 1f : h.Remaining[i].Scale * h.Remaining[i].Scale2) * h.HdrScale[i];
            return new ColorValue(k.x, k.y, k.z);
        }

        static Texture Made(BakeHandle h) => h.IsConstant ? null : h.Texture;

        bool SharesSt(string property) => _shape.kind == UtsKind.Uts3 && (property == "_1st_ShadeMap" || property == "_2nd_ShadeMap" || property == "_ClippingMask");

        /// <summary>Puts a texture into a slot as it is. False = it has to be baked first.</summary>
        bool Put(TexInput tex, string property)
        {
            if (tex.uv != UvSource.Uv0 || tex.slice >= 0 || tex.normalAG || tex.transform.HasMotion) return false;
            var u = BakeJobs.UvMatrix(tex, _uv);
            if (Mathf.Abs(u.m01) > 1e-4f || Mathf.Abs(u.m10) > 1e-4f) return false;
            Vector2 tiling = new Vector2(u.m00, u.m11), offset = new Vector2(u.m02, u.m12);
            if (SharesSt(property) && ((tiling - _uv.tiling).sqrMagnitude > 1e-8f || (offset - _uv.offset).sqrMagnitude > 1e-8f)) return false;
            t.SetTiling(property, tiling, offset);
            t.SetTexture(property, tex);
            return true;
        }

        /// <summary>The space a baked texture is made in: that of the main texture.</summary>
        Matrix4x4 Slot(string property)
        {
            t.SetTiling(property, _uv.tiling, _uv.offset);
            return _uvMatrix;
        }

        /// <param name="apply">Null = only the texture; a result that is one value then becomes a small texture of that color.</param>
        void Bake(BakeJob job, string property, BakeKinds kind, F field, int index, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply = null) =>
            _result.bakes.Add(new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads } });

        /// <summary>A number into a slot that is read as saturate(channel + tweak), or saturate(1 − channel + tweak).</summary>
        /// <param name="tweak">Null = the slot has none; the same for invert.</param>
        void Mask(ScalarInput v, string property, int channel, string tweak, string invert, F field, string member, int index = -1, BakeKinds kind = BakeKinds.Masks)
        {
            v = Live(v);
            if (v == null) return;
            if (v.IsConstant)
            {
                if (tweak != null) { t.SetFloat(tweak, v.Constant - 1f); Kept(field, member, tweak, index); }
                return;
            }
            if (!OnUv0(v)) { Lost(field, member, index, "uvSet"); return; }
            bool one = v.SingleChannel >= 0 && v.times == null, turned = one && v.scale == -1f && invert != null, plain = turned || one && v.scale == 1f && (v.offset == 0f || tweak != null);
            bool direct = plain && v.SingleChannel == channel && Put(v.tex, property);
            if (!direct && !_options.CanBake(kind)) { Off(kind, field, member, property, index); return; }
            if (turned) On(invert);
            if (plain && tweak != null) t.SetFloat(tweak, turned ? v.offset - 1f : v.offset);
            if (direct) { Kept(field, member, property, index); return; }
            if (v.mode != MaskMode.Weighted) Near(field, member, property, "maskGray", index);
            var c = new ScalarInput[4]; c[channel] = plain ? ScalarInput.From(v.tex, v.SingleChannel) : v;
            Bake(BakeJobs.Pack(c[0], c[1], c[2], c[3], _uv, Slot(property)), property, kind, field, index, Only(channel));
        }

        /// <summary>A color texture whose alpha does not count. False = nothing was written, the report says why.</summary>
        bool ColorMap(TexInput tex, string property, F field, string member, int index = -1)
        {
            if (Put(tex, property)) { Kept(field, member, property, index); return true; }
            if (tex.uv != UvSource.Uv0) { Lost(field, member, index, "uvSet"); return false; }
            if (!_options.CanBake(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, field, member, property, index); return false; }
            Bake(BakeJobs.BaseStack(new BaseStackInput { baseColor = new BaseBlock { map = tex, ignoreMapAlpha = true }, includeColor = false }, _uv, Slot(property)), property, BakeKinds.MainColor, field, index, Rgb);
            return true;
        }

        // ── Render state ──

        void Surface()
        {
            var s = m.surface;
            new UnityWriter(m, t, _mode, _options, _result).LoseBlend();
            t.SetInt("_CullMode", (int)s.cull);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_CullMode");
            LostIf(s.flipBackNormal && s.cull != CullMode.Back, F.SurfaceFlipBackNormal);
            // All of them write depth: the transparent kind in a pass before.
            if (_blends && _shape.clip != UtsClip.None) LostIf(s.zWrite == false, F.SurfaceTransparent, nameof(SurfaceBlock.zWrite));

            // An offset of the model counts from the plain queue; UTS has queues of its own for its stencils.
            if (s.queueOffset != 0)
            {
                _queue = s.queueOffset + _shape.PlainQueue - _shape.Queue;
                Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
            }

            var st = s.stencil;
            if (st != null && !st.IsDefault)
            {
                bool hdrp = _shape.kind != UtsKind.Files && ActivePipeline.Current == PipelineMask.Hdrp, named = _shape.stencil != UtsStencil.Off && UtsShape.StencilOf(st) == _shape.stencil;
                if (t.Has("_StencilNo")) t.SetInt("_StencilNo", st.reference);
                if (named)
                {
                    bool simple = st.readMask != 255 || st.writeMask != 255 || st.zFail != StencilOp.Keep || _shape.stencil == UtsStencil.Out && st.fail != StencilOp.Keep;
                    if (simple) Near(F.SurfaceStencil, nameof(StencilBlock.compare), "_StencilNo", "stencilSimple"); else if (!hdrp) Kept(F.SurfaceStencil, nameof(StencilBlock.reference), "_StencilNo");
                }
                else if (_shape.kind == UtsKind.Files) Lost(F.SurfaceStencil);
                else if (!hdrp) Near(F.SurfaceStencil, nameof(StencilBlock.compare), "_StencilComp", "inspectorResets");
            }

            LostIf(s.dither, F.SurfaceDither);
            LostIf(s.alphaToMask, F.None, nameof(SurfaceBlock.alphaToMask));
            LostIf(s.backFace != null && s.cull != CullMode.Back, F.SurfaceBackFace);
            LostIf(s.zTest != CompareFunction.LessEqual, F.None, nameof(SurfaceBlock.zTest));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, F.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, F.None, nameof(SurfaceBlock.colorMask));
            LostIf(!s.fog, F.None, nameof(SurfaceBlock.fog));
            if (s.casterBias != 0f) Add(Grade.Dropped, F.None, nameof(SurfaceBlock.casterBias), null, "unsupported", -1, "shadowBias");
        }

        // ── Base color and opacity ──

        /// <summary>The shader has v, the alpha of the main texture or the red of the Clipping Mask, and draws where v + level > 0.5, as opaque as v + tweak. So the opacity of the model has to become v × k + o.</summary>
        void Base()
        {
            var b = m.baseColor; var a = m.alpha;
            bool wants = _mode != SurfaceMode.Opaque, can = _shape.clip != UtsClip.None;
            if (wants && (!can || _blends && _shape.clip == UtsClip.Mask)) Lost(_blends ? F.SurfaceTransparent : F.SurfaceCutout, nameof(SurfaceBlock.mode), -1, "shaderAsChosen");
            if (!wants || !can)
            {
                Paint(SurfaceMode.Opaque, null, 1f);
                if (can) { t.SetFloat("_Clipping_Level", 0.5f); if (t.Has("_Tweak_transparency")) t.SetFloat("_Tweak_transparency", 1f); }
                return;
            }

            LostIf(a?.fresnel != null, F.AlphaFresnel);
            var map = Live(b.map); var mask = Live(a?.mask); var how = a?.combine ?? AlphaCombine.Multiply;
            if (!OnUv0(mask)) { Lost(F.AlphaMask, code: "uvSet"); mask = null; how = AlphaCombine.Multiply; }
            bool holes = map != null && !b.ignoreMapAlpha && NonToon.HasHoles(map), still = mask == null || mask.IsConstant;
            float scale = a?.scale ?? 1f, k = b.opacity * scale, o = a?.offset ?? 0f;

            // More than the main texture times one mask goes into the alpha of the main texture.
            if (m.layers.Exists(x => x.alphaCombine != null) || !still && (how == AlphaCombine.Add || how == AlphaCombine.Subtract || how == AlphaCombine.Multiply && holes && scale > 1f))
            {
                // A color takes what only multiplies out of the bake, and nobody reads its alpha here.
                bool times = a != null && how == AlphaCombine.Multiply;
                Paint(_mode, a == null ? null : new AlphaBlock { mask = mask, combine = how, scale = times ? k : scale, offset = o }, times ? 1f : b.opacity);
                _alphaInMain = true;
                if (t.Has("_IsBaseMapAlphaAsClippingMask")) On("_IsBaseMapAlphaAsClippingMask");
                Cut(1f, 0f, m.surface.cutoff);
                return;
            }

            ScalarInput red = null;                                // what goes into the Clipping Mask; null = the alpha of the main texture
            if (!still) red = how == AlphaCombine.Replace || !holes ? mask : new ScalarInput { tex = map, weights = new Vector4(0f, 0f, 0f, 1f), times = mask };
            else if (mask != null)
            {
                float c = mask.Constant;
                if (how == AlphaCombine.Replace) { k = 0f; o += c * scale; } else if (how == AlphaCombine.Multiply) k *= c; else o += (how == AlphaCombine.Add ? c : -c) * scale;
            }
            if (!still && how == AlphaCombine.Replace) k = scale;
            if (k == 0f || red == null && !holes) { o = Mathf.Clamp01(k + o); k = 0f; red = null; }
            if (red == null && k != 0f && _shape.clip == UtsClip.Mask) red = ScalarInput.From(map, 3);
            if (red != null && red.SingleChannel >= 0 && (red.times == null || red.times.IsConstant))
            {
                float f = k * (red.times?.Constant ?? 1f);
                o += f * red.offset; k = f * red.scale;
                red = ScalarInput.From(red.tex, red.SingleChannel);
            }
            bool turned = k < 0f;
            if (turned) { o += k; k = -k; }                        // 1 − v

            // Blending has no multiplier: it has to be in the texture.
            if (_blends && k != 0f && Mathf.Abs(k - 1f) > 1e-3f)
            {
                var v = red ?? ScalarInput.From(map, 3);
                if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, F.AlphaMask, nameof(AlphaBlock.scale), "_Tweak_transparency", grade: Grade.Approx); o += k - 1f; }
                else if (v.times == null) { red = ScalarInput.From(v.tex, v.SingleChannel, turned ? -k : k, (turned ? k : 0f) + o); o = 0f; turned = false; }
                else red = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = v.scale * k, offset = v.offset * k, clamp01 = v.clamp01, times = v.times };
                k = 1f;
            }

            bool ofMain = k != 0f && red == null;
            Paint(ofMain ? _mode : SurfaceMode.Opaque, null, 1f);
            if (t.Has("_IsBaseMapAlphaAsClippingMask")) On("_IsBaseMapAlphaAsClippingMask", ofMain);
            On("_Inverse_Clipping", turned);
            if (red != null) Mask(red, "_ClippingMask", 0, null, null, F.AlphaMask, nameof(AlphaBlock.mask));
            Cut(k, o, m.surface.cutoff);
        }

        /// <param name="k">0 = no texture, it is as opaque as o everywhere.</param>
        void Cut(float k, float o, float? cutoff)
        {
            float cut = cutoff ?? (_blends ? 0f : 0.5f), level = 0.5f;
            if (k == 0f) { if (o < cut) level = -1f; }
            else if (cut > 0.004f) level = Mathf.Min(0.5f - (cut - o) / k, 0.5f);
            float tweak = !_blends ? 1f : k == 0f ? o - 1f : o;
            t.SetFloat("_Clipping_Level", level);
            if (t.Has("_Tweak_transparency")) t.SetFloat("_Tweak_transparency", tweak);
            if (_blends) Within(tweak, -1f, 1f, F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Tweak_transparency");
            if (cut > 0.004f) Within(level, 0f, 1f, F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Clipping_Level");
        }

        /// <summary>The main texture, with all that lies on it. Opaque = its alpha does not matter.</summary>
        void Paint(SurfaceMode mode, AlphaBlock alpha, float opacity)
        {
            var b = m.baseColor; var (oldAlpha, oldOpacity) = (m.alpha, b.opacity);
            m.alpha = alpha; b.opacity = opacity;
            try
            {
                var writer = new UnityWriter(m, t, mode, _options, _result);
                writer.WriteBase(writer.PlanBase(true, false, m.surface.mode == SurfaceMode.PremultipliedTexture), "_MainTex", "_BaseColor");
            }
            finally { m.alpha = oldAlpha; b.opacity = oldOpacity; }
        }

        // ── Normal ──

        void Normal()
        {
            var first = Live(m.normal?.first?.map) != null ? m.normal.first : null; var second = Live(m.normal?.second?.map) != null ? m.normal.second : null;
            var one = first ?? second;
            if (one == null) return;
            bool two = first != null && second != null;
            var mask = Live(one.mask);
            float scale = one.scale;
            if (mask != null && mask.IsConstant) { scale *= mask.Constant; mask = null; }
            if (two && (!_options.CanBake(BakeKinds.Normal) || one.map.uv != UvSource.Uv0 || second.map.uv != UvSource.Uv0 || !OnUv0(mask) || !OnUv0(second.mask))) { Lost(F.NormalSecond, code: _options.CanBake(BakeKinds.Normal) ? "uvSet" : "bakeOff").args = new[] { BakeKinds.Normal.ToString() }; two = false; }
            if (one.map.uv != UvSource.Uv0) { Lost(F.NormalMap, code: "uvSet"); return; }
            if (!OnUv0(mask)) { Near(F.NormalMap, nameof(NormalLayer.mask), null, "uvSet"); mask = null; }

            bool put = Put(one.map, "_NormalMap");
            t.SetFloat("_BumpScale", scale);
            if (put && !two && mask == null) Kept(F.NormalMap, nameof(NormalLayer.map), "_NormalMap");
            else if (!_options.CanBake(BakeKinds.Normal)) { Off(BakeKinds.Normal, F.NormalMap, nameof(NormalLayer.map), put ? "_NormalMap" : null, grade: put ? Grade.Approx : Grade.Dropped); if (!put) return; }
            else
            {
                bool inside = two || mask != null;                 // the strength goes into the texture
                var block = two ? m.normal : new NormalBlock { first = new NormalLayer { map = one.map, scale = inside ? scale : 1f, mask = mask }, srpScale = m.normal.srpScale };
                Bake(BakeJobs.Normal(block, _uv, Slot("_NormalMap")), "_NormalMap", BakeKinds.Normal, two ? F.NormalSecond : F.NormalMap, -1, ColorWriteMask.All, (target, h) =>
                {
                    if (h.Error != null) return;
                    target.SetBaked("_NormalMap", Made(h));
                    if (inside) target.SetFloat("_BumpScale", 1f);
                });
            }
            Within(scale, 0f, 1f, F.NormalMap, nameof(NormalLayer.scale), "_BumpScale");
            // Each part has to ask for it.
            On("_Is_NormalMapToBase", m.shade == null || m.shade.steps.Count == 0 || m.shade.steps[0].normalStrength >= 0.5f);
            On("_Is_NormalMapToHighColor", m.toonSpec == null || m.toonSpec.normalStrength >= 0.5f);
            On("_Is_NormalMapToRimLight", m.rims.Count == 0 || m.rims[0].normalStrength >= 0.5f);
        }

        // ── Light ──

        void Light()
        {
            var l = m.lighting;
            // Ambient light only counts through this, and Unity Toon Shader has it at 0.
            t.SetFloat("_Unlit_Intensity", 1f);
            if (l.min > 0.051f) Near(F.LightingMinMax, nameof(LightingBlock.min), "_Unlit_Intensity", "clamped");
            else if (_shape.kind == UtsKind.Uts3) Add(Grade.Exact, F.LightingMinMax, nameof(LightingBlock.min), "_Unlit_Intensity", "utsAmbient", -1);   // the same for every material: noted, but no line in the report
            On("_Is_Filter_LightColor", l.max <= 1f || l.max == null && _options.avatarSafeLight);
            if (l.max != null) { if (l.max == 1f) Kept(F.LightingMinMax, nameof(LightingBlock.max), "_Is_Filter_LightColor"); else Near(F.LightingMinMax, nameof(LightingBlock.max), "_Is_Filter_LightColor", "clamped"); }

            bool unlit = l.model == LightingModel.Unlit || l.unlit >= 0.5f;
            foreach (string part in new[] { "_Is_LightColor_Base", "_Is_LightColor_1st_Shade", "_Is_LightColor_2nd_Shade" }) On(part, !unlit);
            if (l.model != LightingModel.Unlit && l.unlit > 0f && l.unlit < 1f) Near(F.LightingUnlit, nameof(LightingBlock.unlit), "_Is_LightColor_Base", "clamped");
            else if (unlit) Kept(F.LightingUnlit, nameof(LightingBlock.unlit), "_Is_LightColor_Base");
            LostIf(l.monochrome > 0f, F.LightingMonochrome);
            if (l.indirectFlatten >= 1f) Kept(F.LightingFlat, nameof(LightingBlock.indirectFlatten), null);

            var d = l.direction;
            if (d == null) return;
            float z = 10f * Mathf.Abs(d.direction.z);
            if (!d.objectSpace || !d.replace || z < 1e-3f) { Lost(F.LightingDirection); return; }
            Vector2 way = new Vector2(d.direction.x, d.direction.y) / z;
            On("_Is_BLD"); On("_Inverse_Z_Axis_BLD", d.direction.z < 0f);
            t.SetFloat("_Offset_X_Axis_BLD", Mathf.Clamp(way.x, -1f, 1f)); t.SetFloat("_Offset_Y_Axis_BLD", Mathf.Clamp(way.y, -1f, 1f));
            if (Mathf.Abs(way.x) > 1f || Mathf.Abs(way.y) > 1f) Near(F.LightingDirection, null, "_Is_BLD", "clamped"); else Kept(F.LightingDirection, null, "_Is_BLD");
        }

        // ── Shadow ──

        void Shade()
        {
            var shade = m.lighting.model == LightingModel.Toon ? m.shade : null;
            var steps = Steps(shade);
            string Step(int i) => _shape.grade ? i == 0 ? "_1st_ShadeColor_Step" : "_2nd_ShadeColor_Step" : i == 0 ? "_BaseColor_Step" : "_ShadeColor_Step";
            string Feather(int i) => _shape.grade ? i == 0 ? "_1st_ShadeColor_Feather" : "_2nd_ShadeColor_Feather" : i == 0 ? "_BaseShade_Feather" : "_1st2nd_Shades_Feather";
            for (int i = 0; i < 2; i++) { t.SetFloat(Step(i), 0f); t.SetFloat(Feather(i), Sharp); }

            // The shadow colors are never left as they are: white in UTS2, gray and black in Unity Toon Shader.
            _oneShade = steps.Count < 2;
            if (steps.Count == 0) { _ofMain[0] = ColorValue.White; On("_Set_SystemShadowsToBase", false); return; }

            float wide = Receive(steps, shade);
            var mode = shade?.borderMapMode ?? BorderMapMode.MultiplyInput;
            for (int i = 0; i < steps.Count; i++)
            {
                var step = steps[i]; var field = i == 0 ? F.ShadeStep1 : F.ShadeStep2;
                float min = step.min, max = step.max;
                if (step.curve == EdgeCurve.Smoothstep && max > min)
                {
                    // The same middle; a line 0.752 times as wide comes closest.
                    float middle = (min + max) / 2f, half = 0.376f * (max - min);
                    min = middle - half; max = middle + half;
                    Near(field, nameof(ShadeStep.curve), Feather(i), "softCurve");
                }
                if (Live(step.borderMap) is ScalarInput fixedMap && fixedMap.IsConstant)
                {
                    float c = fixedMap.Constant;
                    if (mode == BorderMapMode.AddToNdotL) { min -= c / 2f; max -= c / 2f; } else if (c > 1e-4f) { min /= c; max /= c; }
                }
                if (_shape.grade || i == 0) { min *= wide; max *= wide; }
                bool never = max <= 0f;
                t.SetFloat(Step(i), never ? 0f : max); t.SetFloat(Feather(i), never ? Sharp : Mathf.Clamp(max - min, Sharp, 1f));
                if (!never && max - min > 1.001f) Near(field, nameof(ShadeStep.min), Feather(i), "clamped"); else Within(max, never ? max : 0f, 1f, field, nameof(ShadeStep.max), Step(i));
                ShadeColor(i, steps, shade);
            }
            BorderMaps(steps, mode);

            if (shade == null) return;
            LostIf(shade.border != null, F.ShadeBorderTint);
            LostIf(shade.sdf != null, F.ShadeSdf);
            LostIf(shade.flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            LostIf(shade.backfaceShadow > 0f, F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            LostIf(shade.environmentStrength > 0f, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            LostIf(steps.Exists(x => Live(x.blurMap) != null), F.ShadeBorderMap, nameof(ShadeStep.blurMap));
            LostIf(steps.Count > 1 && steps[0].normalStrength >= 0.5f != steps[1].normalStrength >= 0.5f, F.ShadeStep2, nameof(ShadeStep.normalStrength));
        }

        List<ShadeStep> Steps(ToonShadeBlock shade)
        {
            var l = m.lighting;
            if (l.model == LightingModel.Unlit) return new List<ShadeStep>();
            if (l.model == LightingModel.Flat) { Kept(F.LightingFlat, null, "_Use_BaseAs1st"); return new List<ShadeStep>(); }
            if (shade == null)
            {
                // N·L from 0 to 1. The source adds the ambient light; here it only counts where it is brighter than the sun, times the shadow color, so black would stay black. Instead about as much as ambient light leaves, as for NonToon.
                Near(F.LightingLambert, null, null, "shadingClose");
                return new List<ShadeStep> { new ShadeStep { min = 0.5f, max = 1f, color = ColorValue.Gray(Ambient), receiveShadow = l.receiveShadow } };
            }
            if (shade.ramp != null)
            {
                var fit = VRChatShared.Steps(shade.ramp, 2);
                if (fit == null) { Lost(F.ShadeRamp, code: "rampUnread"); return new List<ShadeStep>(); }
                Near(F.ShadeRamp, null, null, "rampSteps").args = new[] { fit.Count.ToString() };
                return fit;
            }
            if (shade.steps.Count > 2) Lost(F.ShadeStep3, code: "tooMany");
            return shade.steps.GetRange(0, Mathf.Min(shade.steps.Count, 2));
        }

        /// <summary>h is multiplied by saturate(shadow / 2 + 1/2 + tweak). Without a tweak that is half of a shadow; more needs a tweak below 0, which darkens the lit side as well, so the borders move along by what this returns.</summary>
        float Receive(List<ShadeStep> steps, ToonShadeBlock shade)
        {
            float r = steps[0].receiveShadow, second = steps.Count > 1 ? steps[1].receiveShadow : _shape.grade ? r : 0f;
            if (_shape.grade) { if (Mathf.Abs(r - second) > 1e-3f) Near(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), null, "shadowReceive", 1); r = Mathf.Max(r, second); }
            else if (second > 0f) Near(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), null, "shadowReceive", 1);
            r = Mathf.Clamp01(r);
            float tweak = r <= 0f ? 0f : r <= 0.5f ? 0.5f - r : 0.5f / r - 1f;
            On("_Set_SystemShadowsToBase", r > 0f);
            t.SetFloat("_Tweak_SystemShadowsLevel", tweak);
            if (r > 0f && shade != null && shade.receiveMode != ShadowReceiveMode.BeforeBorder) Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), "_Tweak_SystemShadowsLevel", "shadowReceive");
            else Kept(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), "_Tweak_SystemShadowsLevel");
            return r > 0.5f ? 1f + tweak : 1f;
        }

        /// <summary>A color of its own with a texture, or the main texture times a ratio of the main color. Anything else is baked, or comes close with numbers.</summary>
        void ShadeColor(int i, List<ShadeStep> steps, ToonShadeBlock shade)
        {
            string property = i == 0 ? "_1st_ShadeMap" : "_2nd_ShadeMap", colorName = i == 0 ? "_1st_ShadeColor" : "_2nd_ShadeColor";
            var step = steps[i]; var map = Live(step.map); var strength = Live(shade?.strength);
            var total = steps[0].strength == 1f ? strength : new ScalarInput { scale = steps[0].strength, times = strength };
            bool constant = total == null || total.IsConstant, covers = i == 0 || step.strength >= 1f, weighted = step.mapAlphaIsWeight && NonToon.HasHoles(map);
            float k = Middle(total), tint = shade?.selfTint ?? 0f;
            var field = step.source == ShadeSource.Map ? F.ShadeColorMap : F.ShadeColorAlbedo;

            bool Ratio(ShadeStep x) => x.source == ShadeSource.Albedo || x.source == ShadeSource.AlbedoTimesMap && Live(x.map) == null;
            ColorValue Plain(ShadeStep x) => x.source == ShadeSource.Albedo ? x.color : x.color * Average(Live(x.map));
            bool exact;
            if (step.source != ShadeSource.Map)
            {
                var value = covers ? Plain(step) : ColorValue.Lerp(Plain(steps[0]), Plain(step), step.strength);
                _ofMain[i] = ColorValue.Lerp(ColorValue.White, value, k);
                exact = constant && tint == 0f && Ratio(step) && (covers || Ratio(steps[0]));
            }
            else
            {
                bool put = map != null && Put(map, property);
                t.SetColor(colorName, map == null || put ? step.color : step.color * Average(map), 1f);
                exact = constant && k >= 1f && tint == 0f && covers && (map == null || put && !weighted);
            }
            if (exact) { Kept(field, nameof(ShadeStep.color), colorName, i); return; }

            if (total != null && !constant) field = F.ShadeStrengthMask;
            if (!OnUv0(total) || map != null && map.uv != UvSource.Uv0) { Near(field, nameof(ShadeStep.map), property, "uvSet", i); return; }
            if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, field, nameof(ShadeStep.map), property, i, Grade.Approx); return; }
            var entry = Add(Grade.Baked, field, nameof(ShadeStep.map), property, null, i);
            var job = BakeJobs.ShadeColor(m.baseColor, covers ? new List<ShadeStep> { step } : steps.GetRange(0, i + 1), total, tint, ShadeSource.Map, _uv, Slot(property));
            Bake(job, property, BakeKinds.Shadow, field, i, Rgb, (target, h) =>
            {
                if (h.Error != null) { Failed(entry, h, Grade.Approx); return; }
                _ofMain[i] = null;
                target.SetBaked(property, Made(h));
                target.SetColor(colorName, Rest(h), 1f);
            });
        }

        /// <summary>Shading Grade Map: one red that multiplies h for both steps. Double Shade With Feather: a red for each step that multiplies the lit side.</summary>
        void BorderMaps(List<ShadeStep> steps, BorderMapMode mode)
        {
            bool Has(int i) => i < steps.Count && Live(steps[i].borderMap) is ScalarInput v && !v.IsConstant;
            void To(int i, string property, string tweak, BorderMapMode to)
            {
                var step = steps[i];
                if (mode == to) { Mask(step.borderMap, property, 0, tweak, null, F.ShadeBorderMap, nameof(ShadeStep.borderMap), i, BakeKinds.Shadow); return; }
                if (!OnUv0(step.borderMap)) { Lost(F.ShadeBorderMap, nameof(ShadeStep.borderMap), i, "uvSet"); return; }
                if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, F.ShadeBorderMap, nameof(ShadeStep.borderMap), property, i); return; }
                Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), property, "borderMapClose", i);
                Bake(BakeJobs.BorderMap(step, mode, to, _uv, Slot(property)), property, BakeKinds.Shadow, F.ShadeBorderMap, i, ColorWriteMask.Red);
            }
            if (!_shape.grade)
            {
                if (Has(0)) To(0, "_Set_1st_ShadePosition", null, BorderMapMode.MultiplyResult);
                if (Has(1)) To(1, "_Set_2nd_ShadePosition", null, BorderMapMode.MultiplyResult);
                return;
            }
            int at = Has(0) ? 0 : Has(1) ? 1 : -1;
            if (at < 0) return;
            To(at, "_ShadingGradeMap", "_Tweak_ShadingGradeMapLevel", BorderMapMode.MultiplyInput);
            if (steps.Count > 1 && Live(steps[1 - at].borderMap)?.tex?.texture != steps[at].borderMap.tex?.texture) Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadingGradeMap", "borderMapClose", 1 - at);
        }

        // ── Highlight, rim, MatCap ──

        void Highlight()
        {
            t.SetColor("_HighColor", ColorValue.Black, 1f);
            var h = m.toonSpec;
            if (h == null) return;
            // The middle of the border is where N·H to the power of 1 / (1 − s)² is c.
            float s = Mathf.Clamp(Middle(Live(h.smoothness)), 0f, 0.999f), c = Mathf.Clamp((h.min + h.max) / 2f, 1e-4f, 0.9999f), edge = Mathf.Pow(c, (1f - s) * (1f - s));
            bool soft = h.max - h.min >= 0.5f;
            float power = soft ? (11f - Mathf.Log(Mathf.Log(0.5f) / Mathf.Log((1f + edge) / 2f), 2f)) / 10f : Mathf.Pow((1f - edge) / 2f, 0.2f);
            t.SetFloat("_HighColor_Power", Mathf.Clamp01(power));
            On("_Is_SpecularToHighColor", soft); On("_Is_BlendAddToHiColor", soft || h.blend != BlendKind.Normal);
            t.SetColor("_HighColor", h.color * h.strength, 1f);
            Kept(F.ToonSpec, nameof(ToonSpecBlock.color), "_HighColor");
            if (!h.smoothness.IsConstant) Near(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_HighColor_Power", "average");
            else if (soft || h.max > h.min || power > 1f) Near(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_HighColor_Power", "highlightClose");
            else Kept(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_HighColor_Power");
            if (h.blend != BlendKind.Add && (soft || h.blend != BlendKind.Normal)) Near(F.ToonSpec, nameof(ToonSpecBlock.blend), "_Is_BlendAddToHiColor", "blendClose");
            if (Live(h.map) is TexInput map) ColorMap(map, "_HighColor_Tex", F.ToonSpec, nameof(ToonSpecBlock.map));
            Mask(h.mask, "_Set_HighColorMask", 1, "_Tweak_HighColorMaskLevel", null, F.ToonSpec, nameof(ToonSpecBlock.mask));
            if (h.shadowMask <= 0f) return;
            On("_Is_UseTweakHighColorOnShadow"); t.SetFloat("_TweakHighColorOnShadow", Mathf.Clamp01(1f - h.shadowMask));
            Kept(F.ToonSpec, nameof(ToonSpecBlock.shadowMask), "_TweakHighColorOnShadow");
        }

        void Rim()
        {
            On("_RimLight", false);
            int at = m.rims.FindIndex(x => x.blend == BlendKind.Add);
            if (at < 0) at = m.rims.FindIndex(x => x.blend == BlendKind.Screen || x.blend == BlendKind.Lighten || x.blend == BlendKind.Normal);
            for (int i = 0; i < m.rims.Count; i++) if (i != at) Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i, m.rims[i].blend == BlendKind.Add ? "tooMany" : "notInTarget");
            if (at < 0) return;

            var r = m.rims[at];
            var color = r.color * r.strength;
            if (Live(r.map) is TexInput map) { color *= Average(map); Near(F.Rim, nameof(RimBlock.map), "_RimLightColor", "average", at); }
            On("_RimLight"); t.SetColor("_RimLightColor", color, 1f); Kept(F.Rim, nameof(RimBlock.color), "_RimLightColor", at);
            On("_Is_LightColor_RimLight", r.lit >= 0.5f);
            if (r.lit > 0f && r.lit < 1f) Near(F.RimUnlit, nameof(RimBlock.lit), "_Is_LightColor_RimLight", "clamped", at); else if (r.lit < 1f) Kept(F.RimUnlit, nameof(RimBlock.lit), "_Is_LightColor_RimLight", at);

            bool exact = RimEdge(r, out float power, out float inside, out bool hard);
            float value = Mathf.Clamp01((3f - Mathf.Log(power, 2f)) / 3f);
            inside = Mathf.Clamp(inside, Sharp, 1f);
            t.SetFloat("_RimLight_Power", value); t.SetFloat("_RimLight_InsideMask", inside); On("_RimLight_FeatherOff", hard);
            if (exact) Kept(F.Rim, nameof(RimBlock.power), "_RimLight_Power", at); else Near(F.RimEdge, nameof(RimBlock.min), "_RimLight_InsideMask", r.lift != 0f ? "rimLift" : "rimCurve", at);
            Mask(r.mask, "_Set_RimLightMask", 1, "_Tweak_RimLightMaskLevel", null, F.RimMask, nameof(RimBlock.mask), at);

            var d = r.direction;
            if (d != null && d.strength > 0f)
            {
                On("_LightDirection_MaskOn"); t.SetFloat("_Tweak_LightDirection_MaskLevel", Mathf.Clamp(-d.range, 0f, 0.5f));
                Near(F.RimDirection, null, "_LightDirection_MaskOn", "rimSide", at);
                if (d.indirectStrength > 0f && !d.indirectColor.IsBlack)
                {
                    On("_Add_Antipodean_RimLight"); t.SetColor("_Ap_RimLightColor", d.indirectColor * d.indirectStrength, 1f);
                    t.SetFloat("_Ap_RimLight_Power", value); On("_Ap_RimLight_FeatherOff", d.indirectMax - d.indirectMin < 0.2f); On("_Is_LightColor_Ap_RimLight", r.lit >= 0.5f);
                }
            }
            if (r.blend != BlendKind.Add) Near(F.Rim, nameof(RimBlock.blend), null, "blendClose", at);
            if (r.order == LightOrder.BeforeLighting) Near(F.Rim, nameof(RimBlock.order), null, "afterLight", at);
            LostIf(r.shadowMask > 0f, F.Rim, nameof(RimBlock.shadowMask), at);
            LostIf(r.albedoTint > 0f, F.Rim, nameof(RimBlock.albedoTint), at);
            LostIf(r.faces != FaceSide.Both, F.Rim, nameof(RimBlock.faces), at);
        }

        /// <summary>v = (1 − N·V) to a power from 1 to 8, then (v − inside) / (1 − inside), or hard at inside. True = the same as the model has.</summary>
        internal static bool RimEdge(RimBlock r, out float power, out float inside, out bool hard)
        {
            power = Mathf.Clamp(r.power, 1f, 8f); inside = 0f; hard = r.max <= r.min;
            // A hard edge only has to be in the same place, whatever the power.
            if (hard) { inside = Mathf.Pow(Mathf.Clamp01(Mathf.Pow(Mathf.Clamp01(r.min), 1f / Mathf.Max(r.power, 1e-3f)) - r.lift), power); return true; }
            if (r.lift == 0f && r.max == 1f && r.min >= 0f && r.power == power && r.curve == EdgeCurve.Linear) { inside = r.min; return true; }

            // No formula does the rest, so it is tried out.
            const int count = 64;
            var want = new float[count];
            for (int i = 0; i < count; i++)
            {
                float x = Mathf.Clamp01((Mathf.Pow(Mathf.Clamp01((i + 0.5f) / count + r.lift), r.power) - r.min) / (r.max - r.min));
                want[i] = r.curve == EdgeCurve.Smoothstep ? x * x * (3f - 2f * x) : x;
            }
            float least = float.MaxValue, logs = 0f;
            for (int p = 0; p <= 30; p++)
                for (int n = 0; n < 50; n++)
                    for (int kind = 0; kind < 2; kind++)
                    {
                        float k = Mathf.Pow(2f, p * 0.1f), low = n * 0.02f, sum = 0f;
                        for (int i = 0; i < count && sum < least; i++)
                        {
                            float v = Mathf.Pow((i + 0.5f) / count, k), d = (kind == 0 ? Mathf.Clamp01((v - low) / (1f - low)) : v >= low ? 1f : 0f) - want[i];
                            sum += d * d;
                        }
                        if (sum < least) { least = sum; logs = p * 0.1f; inside = low; hard = kind == 1; }
                    }
            power = Mathf.Pow(2f, logs);
            return false;
        }

        void Matcap()
        {
            On("_MatCap", false);
            bool Usable(MatcapBlock x) => Live(x.map) != null && x.blend != BlendKind.Subtract;
            int at = m.matcaps.FindIndex(x => Usable(x) && (x.blend == BlendKind.Add || x.blend == BlendKind.Multiply));
            if (at < 0) at = m.matcaps.FindIndex(Usable);
            for (int i = 0; i < m.matcaps.Count; i++) if (i != at && Live(m.matcaps[i].map) != null) Lost(F.Matcap, null, i, Usable(m.matcaps[i]) ? "tooMany" : "notInTarget");
            if (at < 0) return;

            var c = m.matcaps[at]; var map = Live(c.map); var mask = Live(c.mask);
            const string slot = "_MatCap_Sampler";
            bool add = c.blend == BlendKind.Add || c.blend == BlendKind.Screen || c.blend == BlendKind.Lighten, alpha = c.useMapAlpha && NonToon.HasHoles(map);
            On("_MatCap"); On("_Is_BlendAddToMatCap", add);
            if (c.blend != BlendKind.Add && c.blend != BlendKind.Multiply) Near(F.MatcapBlend, nameof(MatcapBlock.blend), "_Is_BlendAddToMatCap", "blendClose", at);

            // What adds can be weaker by its color; what multiplies needs the mask for it.
            float strength = c.strength;
            var color = c.color;
            if (add) { if (!alpha) color *= strength; }
            else if (!alpha && strength != 1f) mask = mask == null ? ScalarInput.Const(strength) : mask.IsConstant ? ScalarInput.Const(strength * mask.Constant) : new ScalarInput { scale = strength, times = mask };
            t.SetColor("_MatCapColor", color, 1f);

            bool turns = MatcapUv(map.transform, out var tiling, out var offset);
            if (map.transform.HasMotion) Near(F.Matcap, nameof(TexInput.transform), slot, "uvMotion", at);
            t.SetTexture(slot, map); t.SetTiling(slot, tiling, offset); t.SetFloat("_Rotate_MatCapUV", Turn(map.transform.rotation));
            if (!alpha && turns)
            {
                t.SetFloat("_BlurLevelMatcap", Mathf.Clamp(c.blurMip, 0f, 10f));
                Kept(F.Matcap, nameof(MatcapBlock.map), slot, at);
            }
            else if (!_options.CanBake(BakeKinds.MatCap)) Off(BakeKinds.MatCap, F.Matcap, nameof(MatcapBlock.map), slot, at, Grade.Approx);
            else
            {
                var entry = Add(Grade.Baked, F.Matcap, nameof(MatcapBlock.map), slot, null, at);
                Bake(BakeJobs.Matcap(c, !alpha ? MatcapBake.Plain : add ? MatcapBake.AlphaIntoRgb : MatcapBake.Multiplier, alpha && !add, Matrix4x4.identity), slot, BakeKinds.MatCap, F.Matcap, at, Rgb, (target, h) =>
                {
                    if (h.Error != null) { Failed(entry, h, Grade.Approx); return; }
                    target.SetBaked(slot, h.IsConstant ? Texture2D.whiteTexture : h.Texture); target.SetTiling(slot, Vector2.one, Vector2.zero); target.SetFloat("_Rotate_MatCapUV", 0f);
                    target.SetColor("_MatCapColor", (alpha && !add ? ColorValue.White : color) * Rest(h), 1f);
                });
            }

            On("_Is_LightColor_MatCap", c.lit >= 0.5f);
            if (c.lit > 0f && c.lit < 1f) Near(F.MatcapUnlit, nameof(MatcapBlock.lit), "_Is_LightColor_MatCap", "clamped", at); else if (c.lit < 1f) Kept(F.MatcapUnlit, nameof(MatcapBlock.lit), "_Is_LightColor_MatCap", at);
            Mask(mask, "_Set_MatcapMask", 1, "_Tweak_MatcapMaskLevel", "_Inverse_MatcapMask", F.MatcapMask, nameof(MatcapBlock.mask), at);
            On("_CameraRolling_Stabilizer", c.up == MatcapUp.World); On("_Is_Ortho", !c.perspective);
            Kept(F.Matcap, nameof(MatcapBlock.up), "_CameraRolling_Stabilizer", at);
            if (c.shadowMask > 0f)
            {
                On("_Is_UseTweakMatCapOnShadow"); t.SetFloat("_TweakMatCapOnShadow", Mathf.Clamp01(1f - c.shadowMask));
                Kept(F.Matcap, nameof(MatcapBlock.shadowMask), "_TweakMatCapOnShadow", at);
            }
            MatcapNormal(c, at);

            if (c.order == LightOrder.BeforeLighting) Near(F.MatcapBefore, nameof(MatcapBlock.order), null, "afterLight", at);
            LostIf(c.albedoTint > 0f, F.Matcap, nameof(MatcapBlock.albedoTint), at);
            LostIf(c.uv1Blend != Vector2.zero, F.Matcap, nameof(MatcapBlock.uv1Blend), at);
            LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), at);
        }

        static float Turn(float degrees) => -Mathf.Repeat(degrees + 180f, 360f) / 180f + 1f;

        /// <summary>The shader turns around the middle and then applies the ST. False = the other way round and uneven, which it can't do.</summary>
        static bool MatcapUv(UvTransform u, out Vector2 tiling, out Vector2 offset)
        {
            tiling = u.tiling; offset = u.offset;
            if (u.rotation == 0f) return true;
            var middle = new Vector2(0.5f, 0.5f);
            if (u.order == UvOrder.RotateThenTile) return (u.pivot - middle).sqrMagnitude < 1e-8f;
            // Where the middle ends up says what the offset has to be.
            var all = BakeJobs.Matrix(u);
            offset = new Vector2(all.m00 * 0.5f + all.m01 * 0.5f + all.m02, all.m10 * 0.5f + all.m11 * 0.5f + all.m12) - 0.5f * tiling;
            return Mathf.Abs(tiling.x - tiling.y) < 1e-4f;
        }

        void MatcapNormal(MatcapBlock c, int at)
        {
            var own = Live(c.customNormal?.map);
            if (own == null)
            {
                LostIf(c.customNormal != null, F.MatcapCustomNormal, null, at);
                // It has no switch for the normal of the material, so that one is assigned again.
                if (c.normalStrength < 0.5f || Live(m.normal?.first?.map ?? m.normal?.second?.map) == null) return;
                _matcapNormal = true;
                On("_Is_NormalMapForMatCap");
                Kept(F.Matcap, nameof(MatcapBlock.normalStrength), "_NormalMapForMatCap", at);
                return;
            }
            const string slot = "_NormalMapForMatCap";
            On("_Is_NormalMapForMatCap"); t.SetFloat("_BumpScaleMatcap", c.customNormal.scale);
            var plain = own.Clone();
            bool turned = own.uvBase == UvBase.Raw && own.transform.rotation != 0f && MatcapUv(own.transform, out plain.transform.tiling, out plain.transform.offset);
            if (turned) plain.transform.rotation = 0f;
            if (Put(plain, slot)) { if (turned) t.SetFloat("_Rotate_NormalMapForMatCapUV", Turn(own.transform.rotation)); Kept(F.MatcapCustomNormal, null, slot, at); }
            else if (own.uv != UvSource.Uv0 || !_options.CanBake(BakeKinds.Normal)) { On("_Is_NormalMapForMatCap", false); if (own.uv != UvSource.Uv0) Lost(F.MatcapCustomNormal, null, at, "uvSet"); else Off(BakeKinds.Normal, F.MatcapCustomNormal, index: at); }
            else Bake(BakeJobs.Normal(new NormalBlock { first = new NormalLayer { map = own } }, _uv, Slot(slot)), slot, BakeKinds.Normal, F.MatcapCustomNormal, at, ColorWriteMask.All);
            LostIf(Live(c.customNormal.mask) != null, F.MatcapCustomNormal, nameof(NormalLayer.mask), at);
        }

        // ── Emission ──

        /// <summary>The color times the texture, whose alpha is a mask. Animated, the color moves and the mask does not.</summary>
        void Emission()
        {
            const string slot = "_Emissive_Tex";
            t.SetColor("_Emissive_Color", ColorValue.Black, 1f);
            var all = new List<(EmissionBlock e, int i)>();
            for (int i = 0; i < m.emissions.Count; i++)
            {
                var x = m.emissions[i];
                if (x.color.IsBlack || x.strength <= 0f) continue;
                LostIf(x.blink != null, F.EmissionBlink, null, i);
                LostIf(x.colorOverTime != null, F.Emission, nameof(EmissionBlock.colorOverTime), i);
                LostIf(x.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), i);
                if (x.map != null && x.map.uv != UvSource.Uv0 || !OnUv0(Live(x.mask))) { Lost(F.Emission, null, i, "uvSet"); continue; }
                if (_blends && !x.fadeWithAlpha) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", i);
                all.Add((x, i));
            }
            if (all.Count == 0) return;

            var (e, at) = all[0];
            var map = Live(e.map); var mask = Live(e.mask);
            var color = e.color * e.strength;
            if (mask != null && mask.IsConstant) { color *= mask.Constant; mask = null; }
            bool alone = all.Count == 1, holes = NonToon.HasHoles(map), moves = map != null && map.transform.HasMotion;
            // The mask is the alpha of the same texture that does not move.
            bool ownMask = moves && mask?.tex?.texture == map.texture && mask.SingleChannel == 3 && mask.scale == 1f && mask.offset == 0f && mask.times == null;
            if (ownMask) mask = null;
            var still = map?.Clone();
            if (moves) { still.transform.scroll = Vector2.zero; still.transform.rotationSpeed = 0f; }

            if (alone && mask == null && e.albedoTint == 0f)
            {
                bool opaque = !holes || e.useMapAlpha || ownMask;
                if (map == null || Put(still, slot) && (opaque || !_options.CanBake(BakeKinds.Emission)))
                {
                    t.SetColor("_Emissive_Color", color, 1f);
                    Kept(F.Emission, nameof(EmissionBlock.color), "_Emissive_Color", at);
                    if (map != null) { if (opaque) Kept(F.Emission, nameof(EmissionBlock.map), slot, at); else Off(BakeKinds.Emission, F.Emission, nameof(EmissionBlock.map), slot, at, Grade.Approx); }
                    if (moves) Motion(map.transform, at, holes && e.useMapAlpha);
                    return;
                }
            }
            else if (moves) Lost(F.EmissionOwnUv, null, at, "uvMotion");

            if (!_options.CanBake(BakeKinds.Emission))
            {
                // Without its mask it would shine where it must not.
                foreach (var (_, i) in all) Off(BakeKinds.Emission, F.Emission, index: i);
                return;
            }
            // Alone, the color stays a property that can still be edited. A moving one is baked in its own UV, and only loses its alpha.
            bool keeps = alone && moves && mask == null && e.albedoTint == 0f;
            var parts = all.Select(x => new EmissionBlock { color = alone ? ColorValue.White : x.e.color, strength = alone ? 1f : x.e.strength, map = Live(x.e.map), useMapAlpha = x.e.useMapAlpha, mask = alone ? mask : Live(x.e.mask), albedoTint = x.e.albedoTint }).ToList();
            var outUv = Slot(slot);
            if (keeps && Put(still, slot)) { parts[0].map = still.Clone(); parts[0].map.uvBase = UvBase.Raw; parts[0].map.transform = new UvTransform(); outUv = Matrix4x4.identity; }
            else if (keeps) { keeps = false; Lost(F.EmissionOwnUv, null, at, "uvChain"); }
            var notes = all.Select(x => Add(Grade.Baked, F.Emission, null, slot, alone ? null : "emissionMerged", x.i)).ToList();
            Bake(BakeJobs.EmissionStack(parts, m.baseColor, _uv, outUv), slot, BakeKinds.Emission, F.Emission, alone ? at : -1, ColorWriteMask.All, (target, h) =>
            {
                if (h.Error != null) { foreach (var note in notes) Failed(note, h); target.SetBaked(slot, null); return; }
                target.SetBaked(slot, Made(h));
                target.SetColor("_Emissive_Color", (alone ? color : ColorValue.White) * Rest(h), 1f);
            });
            if (keeps) Motion(map.transform, at, false);
        }

        /// <summary>One that gives no light now. There is no switch, so it is off by its color. False = it has a mask, or its texture can't go there as it is; then nothing is written.</summary>
        public bool DarkEmission(EmissionBlock e)
        {
            if (!t.Has("_Emissive_Color") || DarkReader.IsMasked(e) || !DarkReader.SameAlpha(e, true) || Live(e.map) != null && !Put(e.map, "_Emissive_Tex")) return false;
            t.SetColor("_Emissive_Color", ColorValue.Black, 1f);
            return true;
        }

        /// <summary>Before the ST the UV moves by speed × (U, V), backwards in Double Shade With Feather, and turns by half a turn × speed × rotation.</summary>
        void Motion(UvTransform u, int at, bool maskMoves)
        {
            float sign = _shape.grade || ActivePipeline.Current == PipelineMask.Hdrp ? 1f : -1f;
            var way = new Vector2(u.tiling.x != 0f ? u.scroll.x / u.tiling.x : 0f, u.tiling.y != 0f ? u.scroll.y / u.tiling.y : 0f) * sign;
            float speed = Mathf.Max(1f, Mathf.Max(Mathf.Abs(way.x), Mathf.Abs(way.y)));
            t.SetInt("_EMISSIVE", 1);
            t.SetFloat("_Base_Speed", speed); t.SetFloat("_Scroll_EmissiveU", way.x / speed); t.SetFloat("_Scroll_EmissiveV", way.y / speed);
            t.SetFloat("_Rotate_EmissiveUV", -u.rotationSpeed / 180f / speed);
            bool chain = u.rotationSpeed != 0f && (u.scroll != Vector2.zero || u.order == UvOrder.TileThenRotate && (u.tiling != Vector2.one || u.offset != Vector2.zero) || u.pivot != new Vector2(0.5f, 0.5f));
            if (chain || maskMoves) Near(F.EmissionOwnUv, nameof(UvTransform.scroll), "_Base_Speed", chain ? "uvChain" : "uvMotion", at); else Kept(F.EmissionOwnUv, nameof(UvTransform.scroll), "_Base_Speed", at);
        }

        // ── Outline ──

        void Outline()
        {
            var o = m.outline;
            bool wants = o != null && o.width > 0f;
            if (!t.Has("_Outline_Width")) { LostIf(wants, F.Outline); return; }
            t.SetFloat("_Outline_Width", 0f);
            if (!wants) return;
            // A transparent material uses this pass for its depth.
            if (_shape.clip == UtsClip.Transparent) { Lost(F.Outline); return; }

            var mask = Live(o.mask);
            float width = o.width * 1000f * (mask != null && mask.IsConstant ? mask.Constant : 1f);
            if (o.space == OutlineSpace.World)
            {
                var (scale, mixed) = NonToonScale.Of(m);
                width /= Mathf.Max(scale, 1e-6f);
                Near(F.Outline, nameof(OutlineBlock.width), "_Outline_Width", mixed ? "objectScales" : "outlineScale");
            }
            // As wide as it would be two meters away with a view of 60 degrees.
            else if (o.space == OutlineSpace.Screen) { width *= 4f * Mathf.Tan(30f * Mathf.Deg2Rad); Near(F.OutlineScreen, nameof(OutlineBlock.width), "_Outline_Width", "outlineScreen"); }
            else Kept(F.Outline, nameof(OutlineBlock.width), "_Outline_Width");
            t.SetFloat("_Outline_Width", width);
            Mask(mask, "_Outline_Sampler", 0, null, null, F.OutlineMask, nameof(OutlineBlock.mask));
            OutlineColor(o);

            On("_Is_LightColor_Outline", o.lit >= 0.5f);
            if (o.lit > 0f && o.lit < 1f) Near(F.OutlineUnlit, nameof(OutlineBlock.lit), "_Is_LightColor_Outline", "clamped"); else if (o.lit < 1f) Kept(F.OutlineUnlit, nameof(OutlineBlock.lit), "_Is_LightColor_Outline");
            if (o.depthOffset != 0f) { t.SetFloat("_Offset_Z", o.depthOffset / 0.01f); Near(F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_Offset_Z", "depthUnit"); }
            if (o.nearFade > 0f) Near(F.Outline, nameof(OutlineBlock.nearFade), null, "outlineNear");
            LostIf(o.vertexWidth != VertexChannel.None || o.vertexNormal, F.OutlineVertexColor);
            LostIf(o.highlight != null, F.Outline, nameof(OutlineBlock.highlight));
            LostIf(o.stencil != null && !o.stencil.IsDefault, F.SurfaceStencil, nameof(OutlineBlock.stencil));
        }

        /// <summary>A color, with a texture of its own, or times the main color twice.</summary>
        void OutlineColor(OutlineBlock o)
        {
            var b = m.baseColor; var map = Live(o.map); var under = Live(b.map);
            float tint = Mathf.Clamp01(o.albedoTint);
            t.SetColor("_Outline_Color", o.color, 1f);
            if (map != null && tint >= 1f && map.texture == under?.texture && map.uvBase == UvBase.Main && map.transform.IsIdentity && Mathf.Min(b.color.r, Mathf.Min(b.color.g, b.color.b)) > 1e-4f)
            {
                On("_Is_BlendBaseColor");
                t.SetColor("_Outline_Color", new ColorValue(o.color.r / b.color.r, o.color.g / b.color.g, o.color.b / b.color.b), 1f);
                Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_Is_BlendBaseColor");
                return;
            }
            if (tint >= 1f && map == null && under != null)
            {
                _outlineOfMain = o.color;
                On("_Is_OutlineTex");
                Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineTex");
                return;
            }
            if (tint > 0f)
            {
                t.SetColor("_Outline_Color", o.color * ColorValue.Lerp(ColorValue.White, b.color * Average(under), tint), 1f);
                if (under == null) Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_Outline_Color"); else Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_Outline_Color", "outlineTint");
            }
            else Kept(F.Outline, nameof(OutlineBlock.color), "_Outline_Color");
            if (map == null) return;
            bool adjusts = o.adjust != null && o.adjust.ops.Count > 0;
            if (adjusts && map.uv == UvSource.Uv0 && _options.CanBake(BakeKinds.MainColor))
            {
                On("_Is_OutlineTex");
                Bake(BakeJobs.OutlineMap(o, false, _uv, Slot("_OutlineTex")), "_OutlineTex", BakeKinds.MainColor, F.OutlineMap, -1, Rgb);
                return;
            }
            if (adjusts) Off(BakeKinds.MainColor, F.OutlineMap, nameof(OutlineBlock.adjust));
            if (ColorMap(map, "_OutlineTex", F.OutlineMap, nameof(OutlineBlock.map))) On("_Is_OutlineTex");
        }

        // ── What UTS does not have ──

        void Rest()
        {
            var b = m.baseColor;
            LostIf(m.mainUv.HasMotion || m.uvMotionMask != null, F.MainUvMotion);
            LostIf(m.mainUv.rotation != 0f, F.MainUvTiling, nameof(UvTransform.rotation));
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            LostIf(b.vertexColor > 0f || b.vertexAlpha > 0f, F.BaseVertexColor);
            LostIf(m.height != null, F.Height);
            var ao = Live(m.occlusion);
            LostIf(ao != null && !(ao.IsConstant && ao.Constant >= 0.999f), F.Occlusion);
            var p = m.pbr;
            if (p != null)
            {
                bool shines = p.highlight > 0f || p.environment > 0f;
                LostIf(p.workflow == PbrWorkflow.Specular, F.PbrSpecularWorkflow);
                LostIf(p.workflow == PbrWorkflow.Metallic && !(p.metallic.IsConstant && p.metallic.Constant == 0f), F.PbrMetallic);
                LostIf(shines && !(p.smoothness.IsConstant && p.smoothness.Constant == 0f), F.PbrSmoothness);
                LostIf(p.clearCoat != null, F.PbrClearCoat);
                LostIf(p.sheen != null, F.PbrSheen);
                LostIf(p.subsurface != null, F.PbrSubsurface);
                LostIf(p.cubemap != null, F.PbrCubemap);
                LostIf(p.anisotropy != 0f, F.PbrAnisotropy);
            }
            LostIf(m.blinnPhong != null, F.BlinnPhong);
            LostIf(m.hairSpec != null, F.HairSpec);
            LostIf(m.backlight != null, F.Backlight);
            LostIf(m.glitter != null, F.Glitter);
            LostIf(m.dissolve != null, F.Dissolve);
            LostIf(m.distanceFade != null, F.DistanceFade);
            LostIf(m.refraction != null, F.Refraction);
            LostIf(m.gem != null, F.Gem);
            LostIf(m.fur != null, F.Fur);
            LostIf(m.udim != null, F.Udim);
            LostIf(m.extra.depthRim != null, F.DepthRim);
            LostIf(m.extra.lightVolumes == true, F.None, nameof(ExtraBlock.lightVolumes));
            LostIf(m.extra.ltcgi == true, F.None, nameof(ExtraBlock.ltcgi));
            if (m.extra.vrcFallback != null) { t.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, null, "VRCFallback"); }
        }
    }

    /// <summary>From one of the UTS shaders to another: by name, then the render state in the way of the target. The changes in value are those of the converter Unity Toon Shader comes with (q13 §6), and the ones it forgets.</summary>
    internal sealed class UtsNative
    {
        // Set by UtsState, or only a note of their inspectors.
        static readonly HashSet<string> s_own = new HashSet<string>
        {
            "_utsVersion", "_utsVersionX", "_utsVersionY", "_utsVersionZ", "_utsTechnique", "_simpleUI", "_isUnityToonshader", "_ToonMaterialVersion", "_Color", "_OUTLINE", "_EMISSIVE", "_AngelRing", "_BaseMap",
            "_ClippingMode", "_TransparentEnabled", "_StencilMode", "_StencilComp", "_StencilOpPass", "_StencilOpFail", "_AutoRenderQueue", "_ZWriteMode", "_ZOverDrawMode", "_SPRDefaultUnlitColorMask", "_SRPDefaultUnlitColMode"
        };
        static readonly string[] s_shared = { "_1st_ShadeMap", "_2nd_ShadeMap", "_ClippingMask" };

        readonly NativeBag _native;
        readonly IMaterialAccess t;
        readonly UtsShape _from, _to;
        readonly WriteOptions _options;
        readonly WriteResult _result;

        public UtsNative(NativeBag native, IMaterialAccess target, UtsShape from, UtsShape to, WriteOptions options, WriteResult result) { _native = native; t = target; _from = from; _to = to; _options = options; _result = result; }

        void Say(Grade grade, string property, string code, params string[] args) => _result.report.Add(new ReportEntry { grade = grade, property = property, code = code, args = args });

        public void Write()
        {
            Defaults();
            foreach (var p in _native.props)
            {
                if (s_own.Contains(p.name)) continue;
                bool ok = t.Has(p.name) && t.SetNative(p);
                if (!p.isDefault) _result.report.Add(new ReportEntry { property = p.name, grade = ok ? Grade.Exact : Grade.Dropped, code = ok ? "nativeCopied" : "nativeDropped" });
            }
            var main = Find("_MainTex");
            // Before 2.09 it was called that.
            if (_from.kind == UtsKind.Files && main?.texture == null && Find("_BaseMap") is NativeProp old && old.texture != null && !(Find("_utsVersion")?.value.x >= 2.09f))
            {
                t.SetBaked("_MainTex", old.texture); t.SetTiling("_MainTex", old.tiling, old.offset);
                main = old;
            }
            Tilings(main);
            // A file of UTS2 starts this at 0.001.
            if (_to.kind == UtsKind.Files && t.GetFloat("_Unlit_Intensity", 1f) < 0.001f) t.SetFloat("_Unlit_Intensity", 0.001f);
            if (t.Has("_OUTLINE")) t.SetInt("_OUTLINE", _from.fromPosition ? 1 : 0);
            if (t.Has("_EMISSIVE")) t.SetInt("_EMISSIVE", _from.animated ? 1 : 0);
            if (t.Has("_AngelRing")) t.SetFloat("_AngelRing", _from.angelRing && Find("_AngelRing") is NativeProp ring ? ring.value.x : 0f);
            // Off by its pass or keyword; a file has neither.
            if (!_from.outline && t.Has("_Outline_Width")) t.SetFloat("_Outline_Width", 0f);
            // "Clipping" is opaque where it is not cut out. A file for that exists only in one workflow, and the other way blends.
            if (_from.clip == UtsClip.Mask && _to.clip == UtsClip.Alpha) { t.SetFloat("_IsBaseMapAlphaAsClippingMask", 0f); t.SetFloat("_Tweak_transparency", 1f); }
            Losses();

            int queue = _native.renderQueue < 0 ? 0 : Mathf.Abs(_native.renderQueue - _from.Queue) <= Mathf.Abs(_native.renderQueue - _from.OwnQueue) ? _native.renderQueue - _from.Queue : _native.renderQueue - _from.OwnQueue;
            _result.finish = target => Finish(target, queue);
        }

        NativeProp Find(string name) => _native.props.Find(p => p.name == name);

        /// <summary>What the file of a gone shader does not say is the default of that shader, not of this one.</summary>
        void Defaults()
        {
            // White up to 0.12.
            bool three = _from.kind == UtsKind.Uts3, dark = three && Find("_utsVersionX") == null;
            t.SetColor("_1st_ShadeColor", dark ? ColorValue.Gray(Mathf.GammaToLinearSpace(0.5f)) : ColorValue.White, 1f);
            t.SetColor("_2nd_ShadeColor", dark ? ColorValue.Black : ColorValue.White, 1f);
            t.SetFloat("_Unlit_Intensity", three ? 0f : 1f);
            t.SetFloat("_Is_Filter_LightColor", three ? 1f : 0f);
        }

        /// <summary>Unity Toon Shader gives three textures the ST of the main one.</summary>
        void Tilings(NativeProp main)
        {
            Vector2 tiling = main?.tiling ?? Vector2.one, offset = main?.offset ?? Vector2.zero;
            bool from = _from.kind == UtsKind.Uts3, to = _to.kind == UtsKind.Uts3;
            if (from == to) return;
            var uv = new UvTransform { tiling = tiling, offset = offset };
            foreach (string name in s_shared)
            {
                if (!t.Has(name)) continue;
                if (from) { t.SetTiling(name, tiling, offset); continue; }
                var p = Find(name);
                if (p?.texture == null || p.tiling == tiling && p.offset == offset || !Used(name)) continue;
                var kind = name == "_ClippingMask" ? BakeKinds.Masks : BakeKinds.Shadow;
                if (!_options.CanBake(kind)) { Say(Grade.Approx, name, "bakeOff", kind.ToString()); continue; }
                var map = new TexInput { texture = p.texture, sourceProperty = name, role = kind == BakeKinds.Masks ? TexRole.Data : TexRole.Color, wrapU = p.texture.wrapModeU, wrapV = p.texture.wrapModeV, filter = p.texture.filterMode };
                map.transform.tiling = p.tiling; map.transform.offset = p.offset;
                var job = kind == BakeKinds.Masks ? BakeJobs.Pack(ScalarInput.From(map, 0), null, null, null, uv, BakeJobs.Matrix(uv))
                    : BakeJobs.BaseStack(new BaseStackInput { baseColor = new BaseBlock { map = map, ignoreMapAlpha = true }, includeColor = false }, uv, BakeJobs.Matrix(uv));
                _result.bakes.Add(new BakeRequest { job = job, targetProperty = name, kind = kind, slot = new TargetSlot { ReadsChannels = kind == BakeKinds.Masks ? ColorWriteMask.Red : ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue } });
            }
        }

        bool Used(string name)
        {
            bool On(string p) => Find(p)?.value.x >= 0.5f;
            return name == "_1st_ShadeMap" ? !On("_Use_BaseAs1st") : name == "_2nd_ShadeMap" ? !On("_Use_1stAs2nd") : _from.clip != UtsClip.None && (_from.clip == UtsClip.Mask || !On("_IsBaseMapAlphaAsClippingMask"));
        }

        /// <summary>What a file of UTS2 can't have together, or the chosen one does not have.</summary>
        void Losses()
        {
            void Lost(ModelField field, string code = "notInTarget") => _result.report.Add(new ReportEntry { grade = Grade.Dropped, field = field, code = code });
            if (_to.kind == UtsKind.Files)
            {
                if (_from.stencil != _to.stencil || _from.ownStencil) Lost(ModelField.SurfaceStencil);
                if (_from.angelRing && !_to.angelRing) Lost(ModelField.HairSpec);
                if (_from.outline && !_to.outline) Lost(ModelField.Outline);
                if (_from.grade != _to.grade || (_from.clip == UtsClip.None) != (_to.clip == UtsClip.None)) Lost(ModelField.None, "shaderAsChosen");
            }
            else if (_to.ownStencil && ActivePipeline.Current != PipelineMask.Hdrp) _result.report.Add(new ReportEntry { grade = Grade.Approx, field = ModelField.SurfaceStencil, property = "_StencilComp", code = "inspectorResets" });
            if (_from.onlyOutline && !_to.onlyOutline) Say(Grade.Dropped, null, "unsupported", "outlineOnly");
            if (_from.tessellation && !_to.tessellation) Say(Grade.Dropped, null, "unsupported", "tessellation");
            UtsState.Notes(t, _to, _result);
        }

        void Finish(IMaterialAccess target, int queue)
        {
            UtsState.Apply(target, _to.kind, _to, queue);
            if (_to.ownStencil && _to.kind != UtsKind.Files) foreach (string name in new[] { "_StencilComp", "_StencilOpPass", "_StencilOpFail" }) if (Find(name) is NativeProp p) target.SetInt(name, Mathf.RoundToInt(p.value.x));
            foreach (string pass in _native.disabledPasses) if (pass != "SRPDefaultUnlit" && pass != "SRPDEFAULTUNLIT") target.SetPass(pass, false);
            foreach (var tag in _native.overrideTags) if (tag.Key != "RenderType" && tag.Key != "IgnoreProjection") target.SetTag(tag.Key, tag.Value);
        }
    }
}
