using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>The base color as the target can take it, and what has to be merged into its texture for that.</summary>
    internal sealed class BasePlan
    {
        public TexInput map;
        public ColorValue color = ColorValue.White;
        public float opacity = 1f;
        public bool ignoreMapAlpha, unpremultiply, resample;
        public AdjustBlock adjust;
        public AlphaBlock alpha;
        public DetailBlock detail;
        public FlowOut? flow;                                      // comes out of a change of workflow
        public readonly List<LayerBlock> layers = new List<LayerBlock>();
        public readonly List<EmissionBlock> emissions = new List<EmissionBlock>();
        public readonly List<ReportEntry> merged = new List<ReportEntry>();

        public bool ChangesColor => adjust != null || layers.Count > 0 || detail != null || unpremultiply || resample;
        public bool Bakes => ChangesColor || alpha != null || emissions.Count > 0;
        public BaseBlock Block => new BaseBlock { map = map, color = color, opacity = opacity, ignoreMapAlpha = ignoreMapAlpha, adjust = adjust };
    }

    /// <summary>Writes the model into a shader of Unity. Every texture is tried in this order: the original, a baked one, numbers that come close, nothing. What the last two cost goes into the report.
    /// While a texture is being asked for, the material already has the numbers that count if it can't be made.</summary>
    internal sealed partial class UnityWriter
    {
        enum Fit { Nothing, Direct, Resample, OtherUv }

        public readonly MaterialModel model;
        public readonly IMaterialAccess target;
        public readonly SurfaceMode mode;                          // what the target will be
        public readonly UvTransform uv;                            // the main UV without rotation and motion

        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly Matrix4x4 _uvMatrix;

        public UnityWriter(MaterialModel model, IMaterialAccess target, SurfaceMode mode, WriteOptions options, WriteResult result)
        {
            this.model = model; this.target = target; this.mode = mode; _options = options; _result = result;
            uv = new UvTransform { tiling = model.mainUv.tiling, offset = model.mainUv.offset };
            _uvMatrix = BakeJobs.Matrix(uv);
        }

        /// <summary>The mode of the source; "opaque, but it clips" is Cutout.</summary>
        public static SurfaceMode ModeOf(MaterialModel model) => model.surface.mode == SurfaceMode.Opaque && model.surface.cutoff != null ? SurfaceMode.Cutout : model.surface.mode;

        bool SeesAlpha => mode != SurfaceMode.Opaque;
        bool Blends => mode != SurfaceMode.Opaque && mode != SurfaceMode.Cutout;

        // ── Report ──

        ReportEntry Add(Grade grade, ModelField field, string member, string property, string code, int index, params string[] args)
        {
            var entry = new ReportEntry { grade = grade, field = field, member = member, property = property, code = code, index = index, args = args };
            _result.report.Add(entry);
            return entry;
        }

        public ReportEntry Kept(ModelField field, string member, string property, int index = -1) => Add(Grade.Exact, field, member, property, null, index);
        public ReportEntry Near(ModelField field, string member, string property, string code, int index = -1) => Add(Grade.Approx, field, member, property, code, index);
        public ReportEntry Lost(ModelField field, string member = null, int index = -1, string code = "notInTarget") => Add(Grade.Dropped, field, member, null, code, index);
        public void LostIf(bool on, ModelField field, string member = null, int index = -1) { if (on) Lost(field, member, index); }
        /// <summary>The shadow is cast away from the light (SurfaceBlock.casterBias); these targets cast at the surface.</summary>
        public void LoseCasterBias() { if (model.surface.casterBias != 0f) Add(Grade.Dropped, ModelField.None, nameof(SurfaceBlock.casterBias), null, "unsupported", -1, "shadowBias"); }
        public void Warn(string code, string property) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, property = property });

        /// <summary>The user does not want textures of this kind.</summary>
        ReportEntry Off(BakeKinds kind, ModelField field, string member = null, string property = null, int index = -1, Grade grade = Grade.Dropped) => Add(grade, field, member, property, "bakeOff", index, kind.ToString());

        ReportEntry Merged(ModelField field, int index = -1) => Add(Grade.Baked, field, null, null, "merged", index);

        /// <summary>An entry about something that went into a texture which then could not be made.</summary>
        static void Failed(ReportEntry entry, BakeHandle handle, Grade grade = Grade.Dropped) { entry.grade = grade; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }

        // ── Textures ──

        /// <summary>Null when there is none or its file is gone: the shader then takes white, or flat.</summary>
        static TexInput Live(TexInput t) => t != null && t.texture != null ? t : null;

        static ScalarInput Live(ScalarInput v)
        {
            if (v == null) return null;
            var times = Live(v.times);
            if (v.tex == Live(v.tex) && v.times == times) return v;
            var c = Copy(v); c.tex = Live(v.tex); c.times = times;
            return c;
        }

        static ScalarInput Copy(ScalarInput v) => new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = v.times, sourceProperty = v.sourceProperty };

        static ScalarInput Scaled(ScalarInput v, float k) { if (k == 1f) return v; var c = Copy(v); c.scale *= k; c.offset *= k; return c; }

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        Fit FitOf(TexInput t) =>
            t == null ? Fit.Nothing : t.uv != UvSource.Uv0 ? Fit.OtherUv : t.slice < 0 && Same(BakeJobs.UvMatrix(t, uv), _uvMatrix) ? Fit.Direct : Fit.Resample;

        /// <summary>For a material that is written already: a slot that goes with this main UV samples the texture as the source does. None always fits.</summary>
        public static bool Fits(TexInput t, UvTransform mainUv) =>
            t == null || t.uv == UvSource.Uv0 && t.slice < 0 && !t.transform.HasMotion && Same(BakeJobs.UvMatrix(t, mainUv), BakeJobs.Matrix(mainUv));

        static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        /// <summary>It is this channel of its texture and nothing else.</summary>
        static bool Reads(ScalarInput v, int channel) => v?.tex != null && v.SingleChannel == channel && v.scale == 1f && v.offset == 0f && v.times == null;

        bool ReadsHere(ScalarInput v, int channel) => Reads(v, channel) && FitOf(v.tex) == Fit.Direct;

        /// <summary>Takes out the multiplier, for a property to do it, so that the texture can stay as it is. A constant leaves null behind: 1 everywhere.</summary>
        static float Pull(ref ScalarInput v)
        {
            if (v.IsConstant) { float c = v.Constant; v = null; return c; }
            if (v.tex == null || v.offset != 0f || v.times != null && !v.times.IsConstant) return 1f;
            float k = v.scale * (v.times?.Constant ?? 1f);
            if (v.scale <= 0f || v.scale > 1f || k <= 0f || k > 1f) return 1f;
            v = Copy(v); v.scale = 1f; v.times = null;
            return k;
        }

        /// <summary>The number to take when its texture can't be used: the middle of what it can give.</summary>
        static float Middle(ScalarInput v) => v == null ? 1f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset) * Middle(v.times);

        static Texture Baked(BakeHandle h) => h.IsConstant ? null : h.Texture;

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

        BakeRequest Bake(BakeJob job, string property, BakeKinds kind, ModelField field, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply, bool canScale = false)
        {
            var request = new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, apply = apply, slot = new TargetSlot { ReadsChannels = reads, CanScale = canScale } };
            _result.bakes.Add(request);
            return request;
        }

        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;
        static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        /// <summary>One number into one channel of a texture slot. False = the slot stays empty, and the report has the reason.</summary>
        bool Channel(ScalarInput v, int channel, string property, ModelField field, string member)
        {
            if (!OnUv0(v)) { Lost(field, member, code: "uvSet"); return false; }
            if (ReadsHere(v, channel)) { target.SetTexture(property, v.tex); Kept(field, member, property); return true; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, field, member); return false; }
            var c = new ScalarInput[4]; c[channel] = v;
            Bake(BakeJobs.Pack(c[0], c[1], c[2], c[3], uv, _uvMatrix), property, BakeKinds.Masks, field, Only(channel), null);
            return true;
        }

        // ── Base color ──

        /// <param name="detail">The target has no detail texture: it goes into this one.</param>
        /// <param name="emission">The same for emission.</param>
        public BasePlan PlanBase(bool detail, bool emission, bool unpremultiply)
        {
            var b = model.baseColor;
            var plan = new BasePlan { map = Live(b.map), color = b.color, opacity = b.opacity, ignoreMapAlpha = b.ignoreMapAlpha };
            bool paint = _options.CanBake(BakeKinds.MainColor);
            var fit = FitOf(plan.map);
            if (fit == Fit.OtherUv) { Lost(ModelField.BaseMap, nameof(BaseBlock.map), code: "uvSet"); plan.map = null; }
            else if (fit == Fit.Resample) { if (paint) plan.resample = true; else Off(BakeKinds.MainColor, ModelField.BaseMap, nameof(BaseBlock.map), grade: Grade.Approx); }

            if (unpremultiply && plan.map != null) { if (paint) { plan.unpremultiply = true; plan.merged.Add(Merged(ModelField.SurfacePremultipliedTexture)); } else Off(BakeKinds.MainColor, ModelField.SurfacePremultipliedTexture, grade: Grade.Approx); }
            if (b.adjust != null && b.adjust.ops.Count > 0)
            {
                if (b.adjust.mask == null && b.adjust.ops.All(o => o.kind == ColorOpKind.Brightness && o.mask == null)) foreach (var op in b.adjust.ops) plan.color *= op.amount;
                else if (paint) { plan.adjust = b.adjust; plan.merged.Add(Merged(ModelField.BaseAdjust)); }
                else Off(BakeKinds.MainColor, ModelField.BaseAdjust);
            }
            if (detail && Live(model.detail?.albedo) != null)
            {
                if (model.detail.albedo.uv != UvSource.Uv0) Lost(ModelField.DetailAlbedo, code: "uvSet");
                else if (paint) { plan.detail = model.detail; plan.merged.Add(Merged(ModelField.DetailAlbedo)); }
                else Off(BakeKinds.MainColor, ModelField.DetailAlbedo);
            }
            for (int i = 0; i < model.layers.Count; i++) PlanLayer(plan, model.layers[i], i, paint);
            if (model.alpha != null && SeesAlpha) PlanAlpha(plan, model.alpha);
            if (emission) PlanEmission(plan);
            return plan;
        }

        void PlanLayer(BasePlan plan, LayerBlock layer, int i, bool paint)
        {
            if (layer.lit < 1f) Lost(ModelField.LayerUnlit, null, i);
            else if (layer.flipbook != null) Lost(ModelField.LayerFlipbook, null, i);
            else if (layer.map != null && layer.map.uv != UvSource.Uv0 || !OnUv0(layer.mask)) Lost(ModelField.Layers, null, i, "uvSet");
            else if (layer.map != null && layer.map.transform.HasMotion || layer.faces != FaceSide.Both || layer.side != LayerSide.Both || layer.mirror != LayerMirror.None) Lost(ModelField.Layers, null, i, "layerNotFlat");
            else if (!paint) Off(BakeKinds.MainColor, ModelField.Layers, index: i);
            else { plan.layers.Add(layer); plan.merged.Add(Merged(ModelField.Layers, i)); }
        }

        void PlanAlpha(BasePlan plan, AlphaBlock a)
        {
            LostIf(a.fresnel != null, ModelField.AlphaFresnel);
            var mask = Live(a.mask);
            if (mask == null || mask.IsConstant)
            {
                float m = mask?.Constant ?? 1f;
                if (mask != null && a.combine == AlphaCombine.Replace) { plan.opacity = Mathf.Clamp01(m * a.scale + a.offset); plan.ignoreMapAlpha = true; return; }
                if (plan.map == null || plan.ignoreMapAlpha)
                {
                    float o = plan.opacity;
                    if (mask != null) o = Mathf.Clamp01(a.combine == AlphaCombine.Multiply ? o * m : a.combine == AlphaCombine.Add ? o + m : o - m);
                    plan.opacity = Mathf.Clamp01(o * a.scale + a.offset);
                    return;
                }
                float k = plan.opacity * m * a.scale;
                if ((mask == null || a.combine == AlphaCombine.Multiply) && a.offset == 0f && k >= 0f && k <= 1f) { plan.opacity = k; return; }
            }
            if (!OnUv0(mask)) Lost(ModelField.AlphaMask, code: "uvSet");
            else if (!_options.CanBake(BakeKinds.Masks)) Off(BakeKinds.Masks, ModelField.AlphaMask);
            else
            {
                plan.alpha = new AlphaBlock { mask = mask, combine = a.combine, scale = a.scale, offset = a.offset };
                plan.merged.Add(Merged(ModelField.AlphaMask));
            }
        }

        void PlanEmission(BasePlan plan)
        {
            foreach (var (e, i) in Emissions())
            {
                if (plan.map == null && !plan.Bakes && e.map == null && e.mask == null && e.albedoTint == 0f)
                {
                    plan.color = new ColorValue(plan.color.r + e.color.r, plan.color.g + e.color.g, plan.color.b + e.color.b);
                    Kept(ModelField.Emission, null, null, i);
                }
                else if (!_options.CanBake(BakeKinds.Emission)) Off(BakeKinds.Emission, ModelField.Emission, index: i);
                else { plan.emissions.Add(e); plan.merged.Add(Merged(ModelField.Emission, i)); }
            }
        }

        /// <param name="colorName">Null = the shader has a texture but no color.</param>
        /// <param name="alphaIsSmoothness">The target takes the alpha of the texture for smoothness, so it does not count as opacity.</param>
        public void WriteBase(BasePlan plan, string mapName, string colorName, bool alphaIsSmoothness = false)
        {
            target.SetTiling(mapName, uv.tiling, uv.offset);
            if (!uv.IsIdentity) Kept(ModelField.MainUvTiling, null, mapName + "_ST");
            target.SetTexture(mapName, plan.map);
            if (colorName != null) target.SetColor(colorName, plan.color, plan.opacity);

            bool may = _options.CanBake(BakeKinds.MainColor);
            bool fill = SeesAlpha && plan.map != null && plan.ignoreMapAlpha && !alphaIsSmoothness;
            bool paint = colorName == null && (!plan.color.Equals(ColorValue.White) || SeesAlpha && plan.opacity != 1f);
            if (fill && !may) { Off(BakeKinds.MainColor, ModelField.BaseMap, nameof(BaseBlock.ignoreMapAlpha), grade: Grade.Approx); fill = false; }
            if (paint && !may) { Off(BakeKinds.MainColor, ModelField.BaseColor, nameof(BaseBlock.color)); paint = false; }
            else if (colorName != null) Kept(ModelField.BaseColor, nameof(BaseBlock.color), colorName);
            if (!plan.Bakes && !fill && !paint && plan.flow == null)
            {
                if (plan.map != null) Kept(ModelField.BaseMap, nameof(BaseBlock.map), mapName);
                return;
            }

            // Layers and emission lie on the tinted color, and a mask that is not just multiplied works on the final opacity: then the color has to go into the texture as well.
            bool include = colorName == null || plan.flow != null || plan.layers.Count > 0 || plan.emissions.Count > 0
                || plan.alpha != null && (plan.alpha.mask != null && plan.alpha.combine != AlphaCombine.Multiply || plan.alpha.offset != 0f || plan.alpha.scale > 1f);
            var job = plan.flow is FlowOut flow ? BakeJobs.Workflow(plan.Block, model.pbr, flow, uv, _uvMatrix) : BakeJobs.BaseStack(new BaseStackInput
            {
                baseColor = plan.Block, includeColor = include, detail = plan.detail, layers = plan.layers, emissions = plan.emissions, alpha = plan.alpha, unpremultiply = plan.unpremultiply
            }, uv, _uvMatrix);
            var kind = plan.ChangesColor || fill || paint || plan.flow != null ? BakeKinds.MainColor : plan.alpha != null ? BakeKinds.Masks : BakeKinds.Emission;

            // Without a color property a plain color has to be a texture too, which the conversion makes when there is no apply.
            Action<IMaterialAccess, BakeHandle> apply = null;
            if (colorName != null) apply = (t, h) =>
            {
                if (h.Error != null) { foreach (var entry in plan.merged) Failed(entry, h); return; }
                var k = Rest(h);
                var color = include ? ColorValue.White : plan.color;
                t.SetBaked(mapName, Baked(h));
                t.SetColor(colorName, new ColorValue(color.r * k.x, color.g * k.y, color.b * k.z), SeesAlpha ? (include ? 1f : plan.opacity) * k.w : plan.opacity);
            };
            Bake(job, mapName, kind, ModelField.BaseMap, SeesAlpha && !alphaIsSmoothness ? ColorWriteMask.All : Rgb, apply, colorName != null);
        }

        // ── What no shader of Unity has ──

        /// <param name="cull">The property for it; null = always only the front.</param>
        public void Surface(string cull)
        {
            var s = model.surface;
            if (cull != null) target.SetFloat(cull, (float)s.cull);
            if (s.cull != CullMode.Back) { if (cull != null) Kept(ModelField.SurfaceCull, nameof(SurfaceBlock.cull), cull); else Lost(ModelField.SurfaceCull, nameof(SurfaceBlock.cull)); }
            LostIf(s.stencil != null && !s.stencil.IsDefault, ModelField.SurfaceStencil);
            LostIf(s.dither, ModelField.SurfaceDither);
            LostIf(s.backFace != null && s.cull != CullMode.Back, ModelField.SurfaceBackFace);
            LostIf(s.depthPrepass, ModelField.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.zTest != CompareFunction.LessEqual, ModelField.None, nameof(SurfaceBlock.zTest));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, ModelField.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, ModelField.None, nameof(SurfaceBlock.colorMask));
            LostIf(!s.fog, ModelField.None, nameof(SurfaceBlock.fog));
            LoseCasterBias();
        }

        /// <summary>A kind of blending the target does not have becomes plain transparency.</summary>
        public void LoseBlend()
        {
            switch (model.surface.mode)
            {
                case SurfaceMode.Additive: case SurfaceMode.SoftAdditive: Lost(ModelField.SurfaceAdditive, nameof(SurfaceBlock.mode)); break;
                case SurfaceMode.Multiply: case SurfaceMode.Multiply2x: Lost(ModelField.SurfaceMultiply, nameof(SurfaceBlock.mode)); break;
                case SurfaceMode.Custom: Near(ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), null, "blendClose"); break;
            }
        }

        /// <param name="lit">The target takes light: toon shadows then become plain ones. Without light everything that needs it is gone.</param>
        public void LoseRest(bool lit)
        {
            var m = model; var l = m.lighting;
            LostIf(m.mainUv.HasMotion || m.mainUv.rotation != 0f || m.uvMotionMask != null, ModelField.MainUvMotion);
            LostIf(m.shiftBackfaceUv, ModelField.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            LostIf(l.model == LightingModel.Flat, ModelField.LightingFlat);
            if (lit)
            {
                LostIf(m.baseColor.vertexColor > 0f || m.baseColor.vertexAlpha > 0f, ModelField.BaseVertexColor);
                LostIf(l.model == LightingModel.Unlit || l.unlit > 0f, ModelField.LightingUnlit);
                if (l.model == LightingModel.Lambert) Kept(ModelField.LightingLambert, null, null);
                LostIf(l.min != null || l.max != null, ModelField.LightingMinMax);
                LostIf(l.monochrome > 0f, ModelField.LightingMonochrome);
                LostIf(l.direction != null, ModelField.LightingDirection);
                LostIf(l.indirectFlatten > 0f, ModelField.LightingFlat, nameof(LightingBlock.indirectFlatten));
            }
            else
            {
                LostIf(l.model == LightingModel.Lambert, ModelField.LightingLambert);
                LostIf(m.normal?.first != null, ModelField.NormalMap);
                LostIf(m.normal?.second != null, ModelField.NormalSecond);
                LostIf(m.height != null, ModelField.Height);
                LostIf(m.occlusion != null, ModelField.Occlusion);
                LostIf(m.blinnPhong != null, ModelField.BlinnPhong);
                if (m.pbr != null)
                {
                    Lost(m.pbr.workflow == PbrWorkflow.Metallic ? ModelField.PbrMetallic : ModelField.PbrSpecularWorkflow);
                    Lost(ModelField.PbrSmoothness);
                    LoseShine(m.pbr, true);
                }
            }
            if (m.shade != null)
            {
                for (int i = 0; i < m.shade.steps.Count; i++) Lost((ModelField)((int)ModelField.ShadeStep1 + Mathf.Min(i, 2)));
                LostIf(m.shade.ramp != null, ModelField.ShadeRamp);
                LostIf(m.shade.sdf != null, ModelField.ShadeSdf);
                LostIf(m.shade.border != null, ModelField.ShadeBorderTint);
            }
            LostIf(m.toonSpec != null, ModelField.ToonSpec);
            LostIf(m.hairSpec != null, ModelField.HairSpec);
            for (int i = 0; i < m.matcaps.Count; i++) Lost(ModelField.Matcap, null, i);
            for (int i = 0; i < m.rims.Count; i++) Lost(m.rims[i].blend == BlendKind.Multiply ? ModelField.RimShade : ModelField.Rim, null, i);
            LostIf(m.backlight != null, ModelField.Backlight);
            LostIf(m.outline != null, ModelField.Outline);
            LostIf(m.glitter != null, ModelField.Glitter);
            LostIf(m.dissolve != null, ModelField.Dissolve);
            LostIf(m.distanceFade != null, ModelField.DistanceFade);
            LostIf(m.refraction != null, ModelField.Refraction);
            LostIf(m.gem != null, ModelField.Gem);
            LostIf(m.fur != null, ModelField.Fur);
            LostIf(m.udim != null, ModelField.Udim);
            LostIf(m.extra.depthRim != null, ModelField.DepthRim);
            LostIf(m.extra.lightVolumes == true, ModelField.None, nameof(ExtraBlock.lightVolumes));
            LostIf(m.extra.ltcgi == true, ModelField.None, nameof(ExtraBlock.ltcgi));
        }
    }
}
