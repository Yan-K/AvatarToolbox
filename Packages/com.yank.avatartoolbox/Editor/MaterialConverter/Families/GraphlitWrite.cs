using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → Graphlit's bundled graphs: Lit, Standard Compatible, Unlit, and Toon (GraphlitWrite.Toon.cs). Base color, normal map and the parts named as in Standard go through UnityWriter.
    /// Lit puts occlusion, roughness, metallic and the detail mask into one texture (ARM + detail mask); render state and keywords are set the way Graphlit's inspector sets them, in WriteResult.finish.</summary>
    internal sealed partial class GraphlitWriter
    {
        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;

        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly SurfaceMode _mode;
        readonly UnityWriter _base;
        readonly UvTransform _uv;                                  // the ST of _MainTex
        readonly Matrix4x4 _uvMatrix;
        int _queue = -1;
        bool? _zWrite, _alphaToMask;                               // what the source has and Graphlit's inspector would set otherwise
        EmissionBlock _emitted;

        public GraphlitWriter(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _options = options; _result = result;
            var mode = UnityWriter.ModeOf(model);
            // Blending that ignores alpha keeps the look with an opaque alpha, which Graphlit's blending then also ignores.
            if (mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive || mode == SurfaceMode.Multiply || mode == SurfaceMode.Multiply2x) Blending.Settle(model);
            _mode = mode;
            _uv = new UvTransform { tiling = model.mainUv.tiling, offset = model.mainUv.offset };
            _uvMatrix = BakeJobs.Matrix(_uv);
            _base = new UnityWriter(model, target, mode == SurfaceMode.Custom ? SurfaceMode.Transparent : mode, options, result);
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
        void Warn(string code, string property) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, property = property });
        static void Failed(ReportEntry entry, BakeHandle handle, Grade grade = Grade.Dropped) { entry.grade = grade; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }

        // ── Textures ──

        static TexInput Live(TexInput tex) => tex?.texture != null ? tex : null;

        static ScalarInput Live(ScalarInput v)
        {
            if (v == null || Live(v.tex) == v.tex && Live(v.times) == v.times) return v;
            return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
        }

        /// <summary>Constant and at least this: as good as none.</summary>
        static ScalarInput Unless(ScalarInput v, float atLeast) => v != null && v.IsConstant && v.Constant >= atLeast ? null : v;

        static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        /// <summary>Sampled the way the slot samples it: first UV set, and the given matrix (the main ST, or none for the slots on the raw UV).</summary>
        static bool Fits(TexInput tex, UvTransform mainUv, Matrix4x4 at) => tex != null && tex.uv == UvSource.Uv0 && tex.slice < 0 && !tex.transform.HasMotion && Same(BakeJobs.UvMatrix(tex, mainUv), at);
        bool Fits(TexInput tex) => Fits(tex, _uv, _uvMatrix);

        /// <summary>Has something in its alpha channel.</summary>
        static bool Holes(TexInput tex) => tex?.texture != null && ImportedAs.HasAlpha(tex.texture) && !(BakeDecision.Look.At(tex.texture).Constant(3) is float a && a > 0.998f);

        static ColorValue Average(TexInput tex)
        {
            if (tex?.texture == null) return ColorValue.White;
            var c = TextureStats.Average(tex.texture);
            return new ColorValue(c.r, c.g, c.b);
        }

        static float Middle(ScalarInput v) => v == null ? 1f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset) * Middle(v.times);

        static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        /// <summary>What a color property still has to multiply a finished texture by.</summary>
        static Vector4 Rest(BakeHandle h)
        {
            var k = h.IsConstant ? h.Constant : Vector4.one;
            for (int i = 0; i < 4; i++)
            {
                if (h.Remaining?[i] != null) k[i] *= h.Remaining[i].Scale * h.Remaining[i].Scale2;
                if (i < 3) k[i] *= h.HdrScale[i];
            }
            return k;
        }

        /// <param name="apply">Null = only the texture; a result that is one value then becomes a small texture of that color.</param>
        void Bake(BakeJob job, string property, BakeKinds kind, F field, int index, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply, bool canScale = false) =>
            _result.bakes.Add(new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads, CanScale = canScale } });

        /// <summary>A number into one channel of a slot that reads only that channel, sampled with the matrix at. scale gets the multiplier the slot's own property has to take; null = it has none.</summary>
        bool Channel(ScalarInput v, string property, int channel, Matrix4x4 at, F field, string member, Action<float> scale, int index = -1)
        {
            if (!OnUv0(v)) { Lost(field, member, index, "uvSet"); return false; }
            bool single = v.SingleChannel >= 0 && v.offset == 0f && (v.times == null || v.times.IsConstant);
            float k = single ? v.scale * (v.times?.Constant ?? 1f) : 1f;
            // Any of r, g and b will do when they are all the same.
            if (single && (scale != null && k >= 0f || k == 1f) && Fits(v.tex, _uv, at) && (v.SingleChannel == channel || v.SingleChannel < 3 && channel < 3 && BakeDecision.Look.At(v.tex.texture).IsGray))
            {
                t.SetTexture(property, v.tex); scale?.Invoke(k);
                Kept(field, member, property, index);
                return true;
            }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, field, member, index: index); return false; }
            var packed = single && scale != null && k >= 0f ? ScalarInput.From(v.tex, v.SingleChannel) : v;
            if (single && scale != null && k >= 0f) scale(k);
            var c = new ScalarInput[4]; c[channel] = packed;
            Bake(BakeJobs.Pack(c[0], c[1], c[2], c[3], _uv, at), property, BakeKinds.Masks, field, index, Only(channel), null);
            Add(Grade.Baked, field, member, property, null, index);
            return true;
        }

        // ── Render state (q9 §2.4) ──

        bool Transparent => _mode != SurfaceMode.Opaque && _mode != SurfaceMode.Cutout;

        /// <param name="fades">Highlights and emission fade with alpha; false = the shader multiplies the color by alpha itself (Preserve Specular).</param>
        /// <param name="lit">Lit by Graphlit. Unlit multiplies nothing by alpha: Preserve Specular there is premultiplied blending, the shader's default.</param>
        void Surface(bool fades, bool lit = true)
        {
            var s = m.surface;
            bool clips = _mode == SurfaceMode.Cutout || Transparent && s.cutoff > 0.004f;
            int blend = 0;
            switch (_mode)
            {
                case SurfaceMode.PremultipliedTexture: blend = lit ? 1 : 0; break;
                case SurfaceMode.Additive: blend = 2; break;
                case SurfaceMode.SoftAdditive: blend = 2; Near(F.SurfaceAdditive, nameof(SurfaceBlock.mode), "_Blend", "blendClose"); break;
                case SurfaceMode.Multiply: blend = 3; break;
                case SurfaceMode.Multiply2x: blend = 3; Near(F.SurfaceMultiply, nameof(SurfaceBlock.mode), "_Blend", "blendClose"); break;
                case SurfaceMode.Custom: Near(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Blend", "blendClose"); break;
            }
            t.SetFloat("_Surface", Transparent ? 1f : 0f);
            t.SetFloat("_Blend", blend);
            // It only counts with Alpha blending; otherwise the shader's default.
            bool preserve = !Transparent || blend != 0 || (lit ? !fades : _mode != SurfaceMode.Transparent);
            t.SetFloat("_BlendModePreserveSpecular", preserve ? 1f : 0f);
            t.SetFloat("_AlphaClip", clips ? 1f : 0f);
            t.SetFloat("_TransClipping", 0f);
            if (Transparent && _mode != SurfaceMode.SoftAdditive && _mode != SurfaceMode.Multiply2x && _mode != SurfaceMode.Custom) Kept(_mode == SurfaceMode.Additive ? F.SurfaceAdditive : _mode == SurfaceMode.Multiply ? F.SurfaceMultiply : _mode == SurfaceMode.PremultipliedTexture ? F.SurfacePremultipliedTexture : F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Blend");
            if (clips)
            {
                t.SetFloat("_Cutoff", s.cutoff ?? 0.5f);
                if (s.cutoff != null) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff");
            }
            t.SetFloat("_Cull", (float)s.cull);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            if (t.Has("_ZTest")) { t.SetFloat("_ZTest", (float)s.zTest); if (s.zTest != CompareFunction.LessEqual) Kept(F.None, nameof(SurfaceBlock.zTest), "_ZTest"); }

            // The inspector writes depth only when opaque, and turns Alpha to Coverage on with clipping. The source's own choice stays until the next edit; a source without one takes the inspector's.
            if (s.zWrite is bool z && z != !Transparent) { _zWrite = z; Near(F.SurfaceTransparent, nameof(SurfaceBlock.zWrite), "_ZWrite", "inspectorResets"); }
            if (s.alphaToMask != clips && !(clips && s.alphaToMaskUnset)) { _alphaToMask = s.alphaToMask; Near(F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask), "_AlphaToMask", "inspectorResets"); }

            _queue = Graphlit.Queue(Transparent, clips, false) + s.queueOffset;
            if (s.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);

            LostIf(s.stencil != null && !s.stencil.IsDefault, F.SurfaceStencil);
            LostIf(s.dither, F.SurfaceDither);
            LostIf(s.backFace != null && s.cull != CullMode.Back, F.SurfaceBackFace);
            LostIf(s.depthPrepass, F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, F.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, F.None, nameof(SurfaceBlock.colorMask));
            LostIf(!s.fog, F.None, nameof(SurfaceBlock.fog));
            _base.LoseCasterBias();
        }

        bool Premultiplied => m.surface.mode == SurfaceMode.PremultipliedTexture && _mode != SurfaceMode.PremultipliedTexture;

        /// <summary>Graphlit's inspector after an edit, then what the source keeps against it, keywords, passes, and the queue last.</summary>
        void Finish(IMaterialAccess target)
        {
            Graphlit.Setup(target);
            if (_zWrite is bool z) target.SetInt("_ZWrite", z ? 1 : 0);
            if (_alphaToMask is bool a) target.SetFloat("_AlphaToMask", a ? 1f : 0f);
            if (target.Has("_Toggle_EMISSION"))
            {
                bool on = _emitted != null && !target.GetColor("_EmissionColor", ColorValue.Black, out _).IsBlack;
                target.SetFloat("_Toggle_EMISSION", on ? 1f : 0f);
                target.Material.globalIlluminationFlags = on ? Flags(_emitted.gi) : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            }
            Graphlit.Keywords(target);
            target.SetPass("ShadowCaster", m.surface.castShadow);
            target.SetQueue(_queue);
        }

        /// <summary>Realtime, baked (2) or none, as the source has it; baked when all it says is that nothing glows.</summary>
        static MaterialGlobalIlluminationFlags Flags(MaterialGlobalIlluminationFlags gi) =>
            gi == MaterialGlobalIlluminationFlags.EmissiveIsBlack ? (MaterialGlobalIlluminationFlags)2 : gi & ~MaterialGlobalIlluminationFlags.EmissiveIsBlack;

        // ── Lit (q9 §2.5) ──

        public void Lit()
        {
            Surface(UnityWriter.Fades(m));
            // A plain saturation of the main color is a property here.
            var adjust = m.baseColor.adjust;
            float saturation = 1f;
            if (adjust != null && adjust.mask == null && adjust.ops.Count == 1 && adjust.ops[0].kind == ColorOpKind.SaturationLuma && adjust.ops[0].mask == null && adjust.ops[0].amount >= 0f && adjust.ops[0].amount <= 2f && m.layers.Count == 0)
                saturation = adjust.ops[0].amount;
            BasePlan plan;
            if (saturation != 1f) m.baseColor.adjust = null;
            try { plan = _base.PlanBase(false, false, Premultiplied); }
            finally { m.baseColor.adjust = adjust; }
            t.SetFloat("_AlbedoSaturation", saturation);
            if (saturation != 1f) Kept(F.BaseAdjust, nameof(BaseBlock.adjust), "_AlbedoSaturation");

            var shine = Shine(plan);
            _base.WriteBase(plan, "_MainTex", "_Color");
            Scroll(m.mainUv, "_MainUVScoll");
            MaskMap(shine);
            Pbr(shine);
            _base.Normal(true);
            Detail();
            Height();
            Emission(true, true);
            LostIf(m.lighting.receiveShadow < 1f, F.LightingReceiveShadow);
            Rest(true);
            _result.finish = Finish;
        }

        /// <summary>Metallic workflow; Graphlit has its own reflectance, anisotropy and specular anti-aliasing. A specular source becomes one metallic number here, not a texture.</summary>
        Shine Shine(BasePlan plan)
        {
            int before = _result.report.Count;
            var shine = _base.Shines(false, plan, true);
            for (int i = _result.report.Count - 1; i >= before; i--) if (_result.report[i].code == "reflectanceFixed") _result.report.RemoveAt(i);
            if (shine.flow != null)
            {
                shine.flow = null; plan.flow = null;
                var p = m.pbr;
                shine.metallic = ScalarInput.Const(UnityWriter.MetallicOf(ref plan.color, p.specular * Average(Live(p.specularMap))));
            }
            return shine;
        }

        void Scroll(UvTransform uv, string property)
        {
            LostIf(uv.rotation != 0f || uv.rotationSpeed != 0f, F.MainUvMotion, nameof(UvTransform.rotationSpeed));
            LostIf(m.uvMotionMask != null, F.MainUvMotion, nameof(MaterialModel.uvMotionMask));
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            // Graphlit scrolls before its ST.
            var speed = new Vector2(uv.tiling.x != 0f ? uv.scroll.x / uv.tiling.x : 0f, uv.tiling.y != 0f ? uv.scroll.y / uv.tiling.y : 0f);
            t.SetVector(property, new Vector4(speed.x, speed.y, 0f, 0f));
            if (uv.scroll == Vector2.zero) return;
            if (uv.tiling.x == 0f && uv.scroll.x != 0f || uv.tiling.y == 0f && uv.scroll.y != 0f) Lost(F.MainUvMotion, nameof(UvTransform.scroll));
            else Kept(F.MainUvMotion, nameof(UvTransform.scroll), property);
        }

        /// <summary>The detail mask: of the detail color, or of the detail normal. Graphlit multiplies in the alpha of the detail texture itself, so that part is taken out.</summary>
        ScalarInput DetailMask()
        {
            var color = Live(m.detail?.albedo);
            var mask = Live(color != null ? m.detail.mask : m.normal?.second != null && Live(m.normal.second.map) != null ? m.normal.second.mask : null);
            if (color != null && mask != null)
            {
                if (mask.tex?.texture == color.texture && mask.SingleChannel == 3 && mask.scale == 1f && mask.offset == 0f) mask = mask.times;
                else if (mask.times?.tex?.texture == color.texture && mask.times.SingleChannel == 3) mask = new ScalarInput { tex = mask.tex, mode = mask.mode, weights = mask.weights, scale = mask.scale, offset = mask.offset, sourceProperty = mask.sourceProperty };
            }
            return Unless(mask, 0.999f);
        }

        /// <summary>The model already is a texture in Graphlit's layout (R occlusion, G roughness, B metallic, A detail mask), sampled with the main UV: that texture, and the three multipliers.</summary>
        static TexInput Packed(ScalarInput ao, ScalarInput smooth, ScalarInput metal, ScalarInput detail, bool hasDetail, UvTransform uv, out float aoK, out float roughK, out float metalK)
        {
            aoK = 0f; roughK = 1f; metalK = 0f;
            var tex = smooth?.tex;
            if (tex == null || smooth.SingleChannel != 1 || smooth.times != null || Mathf.Abs(smooth.offset - 1f) > 1e-4f || smooth.scale > 0f || smooth.scale < -1f) return null;
            if (!Fits(tex, uv, BakeJobs.Matrix(new UvTransform { tiling = uv.tiling, offset = uv.offset }))) return null;
            bool Same(ScalarInput v, int channel) => v.tex?.texture == tex.texture && v.SingleChannel == channel && v.times == null && Fits(v.tex, uv, BakeJobs.Matrix(new UvTransform { tiling = uv.tiling, offset = uv.offset }));
            if (ao != null && !(Same(ao, 0) && ao.scale > 0f && ao.scale <= 1f && Mathf.Abs(ao.scale + ao.offset - 1f) < 1e-4f)) return null;
            if (!metal.IsConstant && !(Same(metal, 2) && metal.offset == 0f && metal.scale >= 0f && metal.scale <= 1f) || metal.IsConstant && metal.Constant != 0f) return null;
            if (detail != null ? !(Same(detail, 3) && detail.scale == 1f && detail.offset == 0f) : hasDetail) return null;
            aoK = ao?.scale ?? 0f; roughK = -smooth.scale; metalK = metal.IsConstant ? 0f : metal.scale;
            return tex;
        }

        /// <summary>Lit would need a new mask texture: metallic, smoothness, occlusion or the detail mask is a texture that is not already one in Graphlit's layout.</summary>
        public static bool NeedsMask(MaterialModel model)
        {
            var p = model.pbr;
            if (p == null || model.lighting.model == LightingModel.Unlit) return false;
            var ao = Unless(Live(model.occlusion), 0.999f); var smooth = Live(p.smoothness) ?? ScalarInput.Const(0.5f); var metal = Live(p.metallic) ?? ScalarInput.Const(0f);
            var detail = Live(model.detail?.albedo) != null ? Unless(Live(model.detail.mask), 0.999f) : null;
            if (ao == null && detail == null && smooth.IsConstant && (metal.IsConstant || p.workflow == PbrWorkflow.Specular)) return false;
            return Packed(ao, smooth, metal, detail, Live(model.detail?.albedo) != null, model.mainUv, out _, out _, out _) == null;
        }

        /// <summary>Occlusion, roughness, metallic and the detail mask: numbers when all are numbers, else one texture.</summary>
        void MaskMap(Shine shine)
        {
            var ao = Unless(Live(m.occlusion), 0.999f);
            var smooth = Live(shine.smoothness) ?? ScalarInput.Const(0.5f); var metal = Live(shine.metallic) ?? ScalarInput.Const(0f);
            bool hasDetail = Live(m.detail?.albedo) != null || Live(m.normal?.second?.map) != null;
            var detail = hasDetail ? DetailMask() : null;
            if (!OnUv0(ao)) { Lost(F.Occlusion, null, -1, "uvSet"); ao = null; }
            if (!OnUv0(detail)) { Lost(F.DetailAlbedo, nameof(DetailBlock.mask), -1, "uvSet"); detail = null; }
            bool pbr = m.pbr != null;

            // The numbers, which are also what is left when the texture can't be made. The multipliers of the texture stay as they are without one.
            void Numbers() { t.SetFloat("_Metallic", Middle(metal)); t.SetFloat("_Roughness", 1f - Middle(smooth)); }
            if (ao == null && detail == null && smooth.IsConstant && metal.IsConstant)
            {
                Numbers();
                if (pbr) { Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_Metallic"); Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness"); }
                return;
            }
            var same = Packed(ao, smooth, metal, detail, hasDetail, _uv, out float aoK, out float roughK, out float metalK);
            if (same == null) { Numbers(); t.SetFloat("_OcclusionStrength", 1f); t.SetFloat("_RoughnessScale", 1f); t.SetFloat("_MetallicScale", 1f); }
            else
            {
                t.SetTexture("_MaskMap", same);
                t.SetFloat("_OcclusionStrength", aoK); t.SetFloat("_RoughnessScale", roughK); t.SetFloat("_MetallicScale", metalK);
                Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_MaskMap");
                if (!metal.IsConstant) Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_MaskMap");
                if (ao != null) Kept(F.Occlusion, null, "_MaskMap");
                if (detail != null) Kept(F.DetailAlbedo, nameof(DetailBlock.mask), "_MaskMap");
                return;
            }
            if (!_options.CanBake(BakeKinds.Masks))
            {
                if (!metal.IsConstant) Off(BakeKinds.Masks, F.PbrMetallic, nameof(PbrBlock.metallic), "_Metallic", grade: Grade.Approx);
                else if (pbr) Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_Metallic");
                if (!smooth.IsConstant) Off(BakeKinds.Masks, F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness", grade: Grade.Approx);
                else if (pbr) Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness");
                if (ao != null) Off(BakeKinds.Masks, F.Occlusion);
                if (detail != null) Off(BakeKinds.Masks, F.DetailAlbedo, nameof(DetailBlock.mask));
                return;
            }
            // 1 − (c · scale + offset) is one channel again; with a texture multiplied in it is its middle.
            var times = smooth.times;
            float k = times == null ? 1f : times.IsConstant ? times.Constant : Middle(times);
            if (times != null && !times.IsConstant) Near(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_MaskMap", "average");
            var rough = smooth.IsConstant ? ScalarInput.Const(1f - smooth.Constant) : new ScalarInput { tex = smooth.tex, mode = smooth.mode, weights = smooth.weights, scale = -smooth.scale * k, offset = 1f - smooth.offset * k, clamp01 = smooth.clamp01 };
            // lerp(1, one channel, strength) is what the shader does itself: the strength stays a property that can still be edited.
            if (ao?.tex != null && ao.SingleChannel >= 0 && ao.times == null && ao.scale >= 0f && ao.scale <= 1f && Mathf.Abs(ao.scale + ao.offset - 1f) < 1e-4f)
            {
                t.SetFloat("_OcclusionStrength", ao.scale);
                Kept(F.Occlusion, nameof(ScalarInput.scale), "_OcclusionStrength");
                ao = ScalarInput.From(ao.tex, ao.SingleChannel);
            }
            Bake(BakeJobs.Pack(ao, rough, metal, detail, _uv, _uvMatrix), "_MaskMap", BakeKinds.Masks, F.PbrSmoothness, -1, ColorWriteMask.All, null);
            if (!smooth.IsConstant || pbr) Add(Grade.Baked, F.PbrSmoothness, nameof(PbrBlock.smoothness), "_MaskMap", null, -1);
            if (!metal.IsConstant || pbr) Add(Grade.Baked, F.PbrMetallic, nameof(PbrBlock.metallic), "_MaskMap", null, -1);
            if (ao != null) Add(Grade.Baked, F.Occlusion, null, "_MaskMap", null, -1);
            if (detail != null) Add(Grade.Baked, F.DetailAlbedo, nameof(DetailBlock.mask), "_MaskMap", null, -1);
        }

        /// <summary>Reflectance (F0 = .16 · r²), switches, anisotropy, specular anti-aliasing, clear coat.</summary>
        void Pbr(Shine shine)
        {
            var p = m.pbr;
            _base.Switch("_SpecularHighlights", shine.highlight, F.PbrHighlight, nameof(PbrBlock.highlight));
            _base.Switch("_GlossyReflections", shine.environment, F.PbrEnvironment, nameof(PbrBlock.environment));
            float f0 = p?.workflow == PbrWorkflow.Metallic ? p.reflectance : 0.04f, r = Mathf.Sqrt(Mathf.Max(f0, 0f) / 0.16f);
            t.SetFloat("_Reflectance", Mathf.Clamp01(r));
            t.SetFloat("_Toggle_GSAA", p?.specularAA == true ? 1f : 0f);
            t.SetFloat("_Toggle_ANISOTROPY", p != null && p.anisotropy != 0f ? 1f : 0f);
            t.SetFloat("_Anisotropy", Mathf.Clamp(p?.anisotropy ?? 0f, -1f, 1f));
            t.SetFloat("_Toggle_COAT", 0f);
            if (p == null) return;
            if (r > 1f) Near(F.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance", "clamped"); else if (p.workflow == PbrWorkflow.Metallic) Kept(F.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance");
            if (p.specularAA) Kept(F.PbrHighlight, nameof(PbrBlock.specularAA), "_Toggle_GSAA");
            if (p.anisotropy != 0f) Near(F.PbrAnisotropy, nameof(PbrBlock.anisotropy), "_Anisotropy", "anisotropyClose");
            var coat = p.clearCoat;
            if (coat == null) return;
            t.SetFloat("_Toggle_COAT", 1f);
            t.SetColor("_CoatColor", ColorValue.White, 1f);
            var strength = Live(coat.strength) ?? ScalarInput.Const(1f);
            if (strength.IsConstant) { t.SetFloat("_CoatWeight", Mathf.Clamp01(strength.Constant)); Kept(F.PbrClearCoat, nameof(ClearCoatBlock.strength), "_CoatWeight"); }
            else Channel(strength, "_CoatMaskMap", 0, _uvMatrix, F.PbrClearCoat, nameof(ClearCoatBlock.strength), k => t.SetFloat("_CoatWeight", Mathf.Clamp01(k)));
            var smooth = Live(coat.smoothness) ?? ScalarInput.Const(1f);
            t.SetFloat("_CoatRoughness", 1f - Mathf.Clamp01(Middle(smooth)));
            if (smooth.IsConstant) Kept(F.PbrClearCoat, nameof(ClearCoatBlock.smoothness), "_CoatRoughness"); else Near(F.PbrClearCoat, nameof(ClearCoatBlock.smoothness), "_CoatRoughness", "average");
        }

        /// <summary>Raw UV (UV0 or UV1), scroll, its own ST; the blend modes MultiplyX2, Overlay and Screen. The normal goes with the same UV.</summary>
        void Detail()
        {
            var d = m.detail; var n = m.normal?.second;
            var color = Live(d?.albedo); var bumps = Live(n?.map);
            bool Sees(UvSource set) => set == UvSource.Uv0 || set == UvSource.Uv1;
            if (color != null && !Sees(color.uv)) { Lost(F.DetailAlbedo, null, -1, "uvSet"); color = null; }
            if (bumps != null && (!Sees(bumps.uv) || color != null && color.uv != bumps.uv)) { Lost(F.NormalSecond, null, -1, "uvSet"); bumps = null; }
            var lead = color ?? bumps;
            t.SetBaked("_DetailAlbedoMap", null); t.SetBaked("_DetailNormalMap", null);
            if (lead == null) return;

            RawSt(lead, out var tiling, out var offset);
            t.SetTiling("_DetailAlbedoMap", tiling, offset);
            Kept(F.TexOwnTiling, null, "_DetailAlbedoMap_ST");
            t.SetFloat("_UVSec", lead.uv == UvSource.Uv1 ? 1f : 0f);
            if (lead.uv == UvSource.Uv1) Kept(F.TexUvSet, null, "_UVSec");
            var scroll = lead.transform.scroll;
            t.SetVector("_DetailUVScoll", new Vector4(tiling.x != 0f ? scroll.x / tiling.x : 0f, tiling.y != 0f ? scroll.y / tiling.y : 0f, 0f, 0f));
            if (scroll != Vector2.zero) Kept(F.TexOwnTiling, nameof(UvTransform.scroll), "_DetailUVScoll");
            if (lead.transform.rotation != 0f || lead.transform.rotationSpeed != 0f) Near(color != null ? F.DetailAlbedo : F.NormalSecond, nameof(TexInput.transform), null, "uvMotion");
            var at = UvMath.St(new Vector4(tiling.x, tiling.y, offset.x, offset.y));

            if (color != null)
            {
                int mode = d.mode == DetailMode.Overlay ? 1 : d.mode == DetailMode.Screen ? 3 : 0;
                t.SetFloat("_DetailAlbedoBlendMode", mode);
                bool fits = color.slice < 0 && d.strength == 1f && (d.mode == DetailMode.X2Srgb || d.mode == DetailMode.Overlay || d.mode == DetailMode.Screen);
                if (fits) { t.SetTexture("_DetailAlbedoMap", color); Kept(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap"); }
                else if (!_options.CanBake(BakeKinds.MainColor)) { t.SetTexture("_DetailAlbedoMap", color); Off(BakeKinds.MainColor, F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap", grade: Grade.Approx); }
                else
                {
                    t.SetFloat("_DetailAlbedoBlendMode", 0f);
                    Bake(BakeJobs.Detail(new DetailBlock { albedo = Still(color), mode = d.mode, strength = d.strength }, null, DetailMode.X2Srgb, 1f, m.baseColor.color, _uv, at), "_DetailAlbedoMap", BakeKinds.MainColor, F.DetailAlbedo, -1, Rgb, null);
                    Add(Grade.Baked, F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap", null, -1);
                }
                // Graphlit's detail fades with the alpha of its texture; that of the source didn't.
                var mask = Live(d.mask);
                bool usesAlpha = mask != null && (mask.tex?.texture == color.texture && mask.SingleChannel == 3 || mask.times?.tex?.texture == color.texture);
                if (fits && !usesAlpha && Holes(color)) Near(F.DetailAlbedo, nameof(DetailBlock.mask), "_DetailAlbedoMap", "detailAlpha");
            }
            if (bumps == null) return;
            t.SetFloat("_DetailNormalMapScale", n.scale);
            Kept(F.NormalSecond, nameof(NormalLayer.scale), "_DetailNormalMapScale");
            RawSt(bumps, out var ownTiling, out var ownOffset);
            bool same = bumps.slice < 0 && (ownTiling - tiling).sqrMagnitude < 1e-8f && (ownOffset - offset).sqrMagnitude < 1e-8f;
            if (!same && _options.CanBake(BakeKinds.Normal))
            {
                Bake(BakeJobs.Normal(new NormalBlock { first = new NormalLayer { map = Still(bumps) } }, _uv, at), "_DetailNormalMap", BakeKinds.Normal, F.NormalSecond, -1, ColorWriteMask.All, null);
                Add(Grade.Baked, F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap", null, -1);
                return;
            }
            t.SetTexture("_DetailNormalMap", bumps);
            if (!same) { Off(BakeKinds.Normal, F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap", grade: Grade.Approx); return; }
            bool blends = m.normal.secondBlend == NormalBlend.Whiteout && (n.mask == null || !m.normal.secondMaskLerp);
            if (blends) Kept(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap"); else Near(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap", "normalBlend");
        }

        static TexInput Still(TexInput t)
        {
            if (!t.transform.HasMotion && t.transform.rotation == 0f) return t;
            t = t.Clone();
            t.transform = new UvTransform { tiling = t.transform.tiling, offset = t.transform.offset };
            return t;
        }

        /// <summary>The ST on the raw UV: one that comes on top of the main one is multiplied out.</summary>
        void RawSt(TexInput t, out Vector2 tiling, out Vector2 offset) => RawSt(t, _uv, out tiling, out offset);

        static void RawSt(TexInput t, UvTransform mainUv, out Vector2 tiling, out Vector2 offset)
        {
            tiling = t.transform.tiling; offset = t.transform.offset;
            if (t.uvBase != UvBase.Main) return;
            offset += Vector2.Scale(mainUv.offset, tiling);
            tiling = Vector2.Scale(mainUv.tiling, tiling);
        }

        /// <summary>Lit and Standard Compatible: R of _ParallaxMap plus _ParallaxOffset, traced in steps from height 1 down; the surface is where R = 1 − offset.</summary>
        void Height()
        {
            var h = m.height; var map = Live(h?.map);
            t.SetBaked("_ParallaxMap", null);
            if (map == null || map.IsConstant || h.amplitude == 0f) return;
            float amplitude = h.amplitude, center = h.center;
            if (map.times == null && map.scale > 0f && map.offset >= 0f && map.scale + map.offset <= 1f)
            {
                amplitude *= map.scale; center = (center - map.offset) / map.scale;
                map = new ScalarInput { tex = map.tex, mode = map.mode, weights = map.weights, sourceProperty = map.sourceProperty };
            }
            if (!Channel(map, "_ParallaxMap", 0, _uvMatrix, F.Height, nameof(HeightBlock.map), null)) return;
            float depth = Mathf.Clamp(amplitude, 0f, 0.2f), offset = Mathf.Clamp(1f - center, -1f, 1f);
            t.SetFloat("_Parallax", depth); t.SetFloat("_ParallaxOffset", offset);
            if (depth != amplitude) Near(F.Height, nameof(HeightBlock.amplitude), "_Parallax", "clamped"); else Kept(F.Height, nameof(HeightBlock.amplitude), "_Parallax");
            if (Mathf.Abs(offset - (1f - center)) > 1e-4f) Near(F.Height, nameof(HeightBlock.center), "_ParallaxOffset", "clamped"); else Kept(F.Height, nameof(HeightBlock.center), "_ParallaxOffset");
            if (!h.steepParallax) Near(F.Height, nameof(HeightBlock.steepParallax), null, "heightSteps");
        }

        // ── Emission ──

        /// <summary>One emission: color × texture × lerp(1, main color, tint). More than one, a mask or the texture's alpha go into a new texture.</summary>
        /// <param name="mainUv">The texture is sampled with the main UV; false = with its own ST on the raw UV (Toon).</param>
        /// <param name="tint">The target has _EmissionMultiplyBase.</param>
        void Emission(bool mainUv, bool tint)
        {
            // Without emission the switch is off and the color stays the shader's white.
            t.SetBaked("_EmissionMap", null);
            if (tint) t.SetFloat("_EmissionMultiplyBase", 0f);
            var list = new List<(EmissionBlock e, int i)>();
            for (int i = 0; i < m.emissions.Count; i++)
            {
                var e = m.emissions[i]; var mask = Live(e.mask); var map = Live(e.map);
                float strength = e.strength * (e.blink?.max ?? 1f);
                if (mask != null && mask.IsConstant) { strength *= mask.Constant; mask = null; }
                if (e.color.IsBlack || strength <= 0f) continue;
                if (map != null && map.uv != UvSource.Uv0 || !OnUv0(mask)) { Lost(F.Emission, null, i, "uvSet"); continue; }
                LostIf(e.blink != null, F.EmissionBlink, null, i);
                LostIf(e.colorOverTime != null, F.Emission, nameof(EmissionBlock.colorOverTime), i);
                LostIf(e.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), i);
                if (e.blend != BlendKind.Add) Near(F.Emission, nameof(EmissionBlock.blend), null, "emissionAdded", i);
                if (Transparent && e.fadeWithAlpha != UnityWriter.Fades(m)) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", i);
                list.Add((new EmissionBlock { color = e.color * strength, map = map, useMapAlpha = e.useMapAlpha && map != null, mask = mask, albedoTint = e.albedoTint, gi = e.gi }, i));
            }
            if (list.Count == 0) return;
            var (first, at) = list[0];
            var own = mainUv ? _uvMatrix : Matrix4x4.identity;
            bool alone = list.Count == 1, plain = first.mask == null && !(first.useMapAlpha && Holes(first.map)) && (tint || first.albedoTint == 0f);
            bool fits = first.map == null || FitsEmission(first.map, _uv, mainUv);
            if (alone && plain && fits)
            {
                Emit(t, first, first.color, first.map?.texture);
                if (!mainUv && first.map != null) { RawSt(first.map, out var tiling, out var offset); t.SetTiling("_EmissionMap", tiling, offset); }
                if (tint) t.SetFloat("_EmissionMultiplyBase", Mathf.Clamp01(first.albedoTint));
                Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", at);
                if (first.map != null) Kept(mainUv ? F.Emission : F.EmissionOwnUv, nameof(EmissionBlock.map), "_EmissionMap", at);
                if (first.albedoTint > 0f) Kept(F.Emission, nameof(EmissionBlock.albedoTint), "_EmissionMultiplyBase", at);
                return;
            }
            if (!_options.CanBake(BakeKinds.Emission))
            {
                // A mask must not be left out: what is dark would light up.
                if (first.mask == null && fits) { Emit(t, first, first.color, first.map?.texture); Off(BakeKinds.Emission, F.Emission, index: at, grade: Grade.Approx); }
                else Off(BakeKinds.Emission, F.Emission, index: at);
                for (int i = 1; i < list.Count; i++) Off(BakeKinds.Emission, F.Emission, index: list[i].i);
                return;
            }
            // With one, its color and tint stay properties that can still be edited.
            bool keepTint = alone && tint;
            var color = alone ? first.color : ColorValue.White;
            var parts = list.Select(x => x.e).ToList();
            if (alone) parts[0] = new EmissionBlock { color = ColorValue.White, map = first.map, useMapAlpha = first.useMapAlpha, mask = first.mask, albedoTint = keepTint ? 0f : first.albedoTint, gi = first.gi };
            if (!mainUv) t.SetTiling("_EmissionMap", Vector2.one, Vector2.zero);
            // Black until the texture is there: a failed one leaves the switch off.
            t.SetColor("_EmissionColor", ColorValue.Black, 1f);
            var notes = list.Select(x => Add(Grade.Baked, F.Emission, null, "_EmissionMap", alone ? null : "merged", x.i)).ToList();
            Bake(BakeJobs.EmissionStack(parts, m.baseColor, _uv, own), "_EmissionMap", BakeKinds.Emission, F.Emission, alone ? at : -1, Rgb, (target, h) =>
            {
                if (h.Error != null) { foreach (var entry in notes) Failed(entry, h); return; }
                var k = Rest(h);
                Emit(target, first, new ColorValue(color.r * k.x, color.g * k.y, color.b * k.z), h.IsConstant ? null : h.Texture);
                if (keepTint) target.SetFloat("_EmissionMultiplyBase", Mathf.Clamp01(first.albedoTint));
            }, true);
            _emitted = first;
        }

        void Emit(IMaterialAccess target, EmissionBlock e, ColorValue color, Texture map)
        {
            if (color.IsBlack) return;
            target.SetColor("_EmissionColor", color, 1f);
            target.SetBaked("_EmissionMap", map);
            _emitted = e;
        }

        /// <summary>The texture lies where the slot of the target samples it.</summary>
        static bool FitsEmission(TexInput map, UvTransform uv, bool mainUv) =>
            mainUv ? Fits(map, uv, BakeJobs.Matrix(uv)) : map.uv == UvSource.Uv0 && map.slice < 0 && !map.transform.HasMotion && map.transform.rotation == 0f;

        /// <summary>An emission that gives no light now, written after <see cref="Finish"/>, which has switched emission off: color, texture, and the switch as the source has it.</summary>
        /// <param name="mainUv">As in <see cref="Emission"/>.</param>
        /// <returns>False = nothing is written: without its texture or mask, what is dark would light up later as well.</returns>
        public static bool DarkEmission(EmissionBlock dark, IMaterialAccess target, bool mainUv)
        {
            target.GetTiling("_MainTex", out var tiling, out var offset);
            var uv = new UvTransform { tiling = tiling, offset = offset };
            var map = Live(dark.map); var mask = Live(dark.mask);
            if (map != null && !FitsEmission(map, uv, mainUv) || mask != null && !mask.IsConstant || dark.useMapAlpha && Holes(map)) return false;
            target.SetColor("_EmissionColor", dark.color * (dark.strength * (mask?.Constant ?? 1f)), 1f);
            if (map != null)
            {
                target.SetTexture("_EmissionMap", map);
                if (!mainUv) { RawSt(map, uv, out tiling, out offset); target.SetTiling("_EmissionMap", tiling, offset); }
            }
            if (target.Has("_EmissionMultiplyBase")) target.SetFloat("_EmissionMultiplyBase", Mathf.Clamp01(dark.albedoTint));
            target.SetFloat("_Toggle_EMISSION", dark.off ? 0f : 1f);
            target.Material.globalIlluminationFlags = dark.off ? MaterialGlobalIlluminationFlags.EmissiveIsBlack : Flags(dark.gi);
            Graphlit.Keywords(target);
            return true;
        }

        // ── Standard Compatible (q9 §2.6) ──

        /// <summary>Named as Standard, so most of it is UnityWriter's. Smoothness in the main texture's alpha is read there while that alpha stays the opacity.</summary>
        public void Standard()
        {
            var fades = UnityWriter.Fades(m);
            Surface(fades);
            var plan = _base.PlanBase(false, false, Premultiplied);
            var shine = _base.Shines(false, plan);
            // The alpha of the main texture stays the opacity here, also when it is the smoothness.
            bool inAlpha = _base.WriteShine(shine, PbrNames.Standard, plan, _mode == SurfaceMode.Opaque);
            _base.WriteBase(plan, "_MainTex", "_Color", inAlpha);
            _base.Normal(true);
            _base.Occlusion();
            _base.Detail(false);
            Height();
            Emission(true, false);
            LostIf(m.pbr?.clearCoat != null, F.PbrClearCoat);
            LostIf(m.lighting.receiveShadow < 1f, F.LightingReceiveShadow);
            _base.LoseRest(true);
            Extras(false);
            _result.finish = Finish;
        }

        // ── Unlit ──

        /// <summary>Color × texture. Detail and emission go into the texture.</summary>
        public void Unlit()
        {
            Surface(true, false);
            var plan = _base.PlanBase(true, true, Premultiplied);
            _base.WriteBase(plan, "_MainTex", "_Color");
            _base.LoseRest(false);
            LostIf(m.baseColor.vertexColor > 0f || m.baseColor.vertexAlpha > 0f, F.BaseVertexColor);
            Extras(false);
            _result.finish = Finish;
        }

        // ── What none of them has ──

        /// <param name="lose">Say what is lost; false = UnityWriter.LoseRest has said it.</param>
        void Extras(bool lose = true)
        {
            LostIf(lose && m.extra.lightVolumes == true && !t.Has("_VRC_LightVolumes"), F.None, nameof(ExtraBlock.lightVolumes));
            if (m.extra.lightVolumes is bool volumes && t.Has("_VRC_LightVolumes")) t.SetFloat("_VRC_LightVolumes", volumes ? 1f : 0f);
            LostIf(lose && m.extra.ltcgi == true && !t.Has("_LTCGI"), F.None, nameof(ExtraBlock.ltcgi));
            if (m.extra.ltcgi is bool ltcgi && t.Has("_LTCGI")) t.SetFloat("_LTCGI", ltcgi ? 1f : 0f);
            if (m.extra.vrcFallback != null) { t.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, null, "VRCFallback"); }
        }

        /// <summary>Lit: what UnityWriter.LoseRest says, but Lit scrolls its UV itself.</summary>
        void Rest(bool lit)
        {
            var l = m.lighting;
            LostIf(m.baseColor.vertexColor > 0f || m.baseColor.vertexAlpha > 0f, F.BaseVertexColor);
            if (lit)
            {
                LostIf(l.model == LightingModel.Unlit || l.unlit > 0f, F.LightingUnlit);
                LostIf(l.model == LightingModel.Flat, F.LightingFlat);
                if (l.model == LightingModel.Lambert) Kept(F.LightingLambert, null, null);
                LostIf(l.min != null || l.max != null, F.LightingMinMax);
                LostIf(l.monochrome > 0f, F.LightingMonochrome);
                LostIf(l.direction != null, F.LightingDirection);
                LostIf(l.indirectFlatten > 0f, F.LightingFlat, nameof(LightingBlock.indirectFlatten));
                if (m.shade != null)
                {
                    for (int i = 0; i < m.shade.steps.Count; i++) Lost(F.ShadeStep1 + Mathf.Min(i, 2));
                    LostIf(m.shade.ramp != null, F.ShadeRamp);
                    LostIf(m.shade.sdf != null, F.ShadeSdf);
                    LostIf(m.shade.border != null, F.ShadeBorderTint);
                }
                for (int i = 0; i < m.matcaps.Count; i++) Lost(F.Matcap, null, i);
                for (int i = 0; i < m.rims.Count; i++) Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i);
                LostIf(m.outline != null, F.Outline);
                LostIf(m.blinnPhong != null && m.pbr != null, F.BlinnPhong);
            }
            LostIf(m.toonSpec != null, F.ToonSpec);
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
            Extras();
        }
    }
}
