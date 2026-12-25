using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>The report and the textures, for the writers of VRChat's shaders.</summary>
    internal abstract class VRChatWriter
    {
        protected const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;

        protected readonly MaterialModel m;
        protected readonly IMaterialAccess t;
        protected readonly WriteOptions _options;
        protected readonly WriteResult _result;
        protected readonly UnityWriter _base;                      // these shaders are always opaque
        protected readonly UvTransform _uv;                        // the ST of _MainTex
        protected readonly Matrix4x4 _uvMatrix;

        protected VRChatWriter(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _options = options; _result = result;
            _base = new UnityWriter(model, target, SurfaceMode.Opaque, options, result);
            _uv = _base.uv;
            _uvMatrix = BakeJobs.Matrix(_uv);
        }

        // ── Report ──

        protected ReportEntry Add(Grade grade, F field, string member, string property, string code, int index, params string[] args)
        {
            var entry = new ReportEntry { grade = grade, field = field, member = member, property = property, code = code, index = index, args = args };
            _result.report.Add(entry);
            return entry;
        }

        protected ReportEntry Kept(F field, string member, string property, int index = -1) => Add(Grade.Exact, field, member, property, null, index);
        protected ReportEntry Near(F field, string member, string property, string code, int index = -1) => Add(Grade.Approx, field, member, property, code, index);
        protected ReportEntry Lost(F field, string member = null, int index = -1, string code = "notInTarget") => Add(Grade.Dropped, field, member, null, code, index);
        protected void LostIf(bool on, F field, string member = null, int index = -1) { if (on) Lost(field, member, index); }
        protected ReportEntry Off(BakeKinds kind, F field, string member = null, string property = null, int index = -1, Grade grade = Grade.Dropped) => Add(grade, field, member, property, "bakeOff", index, kind.ToString());
        protected void Warn(string code, string property = null) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, property = property });
        protected static void Failed(ReportEntry entry, BakeHandle handle, Grade grade = Grade.Dropped) { entry.grade = grade; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }

        // ── Values ──

        protected static TexInput Live(TexInput tex) => tex?.texture != null ? tex : null;

        protected static ScalarInput Live(ScalarInput v)
        {
            if (v == null || Live(v.tex) == v.tex && Live(v.times) == v.times) return v;
            return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
        }

        protected static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        /// <summary>Takes out the multiplier, for a property to do it: a constant leaves null behind, a channel times k leaves the channel. Returns what the property gets.</summary>
        protected static float Pull(ref ScalarInput v)
        {
            if (v.IsConstant) { float c = v.Constant; v = null; return c; }
            if (v.tex == null || v.offset != 0f || v.times != null && !v.times.IsConstant) return 1f;
            float k = v.scale * (v.times?.Constant ?? 1f);
            if (v.scale <= 0f || v.scale > 1f || k <= 0f || k > 1f) return 1f;
            v = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, clamp01 = v.clamp01, sourceProperty = v.sourceProperty };
            return k;
        }

        /// <summary>The number to take when its texture can't be used: the middle of what it can give.</summary>
        protected static float Middle(ScalarInput v) => v == null ? 1f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset) * Middle(v.times);

        protected static ColorValue Average(TexInput tex)
        {
            if (tex?.texture == null) return ColorValue.White;
            var c = TextureStats.Average(tex.texture);
            return new ColorValue(c.r, c.g, c.b);
        }

        /// <summary>Has something in its alpha channel.</summary>
        protected static bool Holes(TexInput tex) => tex?.texture != null && ImportedAs.HasAlpha(tex.texture) && !(BakeDecision.Look.At(tex.texture).Constant(3) is float a && a > 0.998f);

        protected static bool IsWhite(ColorValue c) => Mathf.Abs(c.r - 1f) < 1e-3f && Mathf.Abs(c.g - 1f) < 1e-3f && Mathf.Abs(c.b - 1f) < 1e-3f;

        /// <summary>What a color property still has to multiply a finished texture by.</summary>
        protected static Vector4 Rest(BakeHandle h)
        {
            var k = h.IsConstant ? h.Constant : Vector4.one;
            for (int i = 0; i < 4; i++)
            {
                if (h.Remaining?[i] != null) k[i] *= h.Remaining[i].Scale * h.Remaining[i].Scale2;
                if (i < 3) k[i] *= h.HdrScale[i];
            }
            return k;
        }

        /// <param name="st">The ST the slot gets for the new texture; null = it has none.</param>
        protected BakeRequest Bake(BakeJob job, string property, BakeKinds kind, F field, int index, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply, UvTransform st = null)
        {
            if (st != null) t.SetTiling(property, st.tiling, st.offset);
            var request = new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads } };
            _result.bakes.Add(request);
            return request;
        }

        protected void Fallback()
        {
            if (VRChatShared.KeepFallback(m, t)) Kept(F.VrcFallback, null, "VRCFallback");
        }

        protected void LoseCommon() => VRChatShared.LoseCommon(m, (field, member) => Lost(field, member));

        /// <summary>Only opaque, only one side for the mobile shaders: what else the source is gets lost.</summary>
        protected void Opaque()
        {
            switch (UnityWriter.ModeOf(m))
            {
                case SurfaceMode.Opaque: break;
                case SurfaceMode.Cutout: Lost(F.SurfaceCutout, nameof(SurfaceBlock.cutoff)); break;
                case SurfaceMode.Additive: case SurfaceMode.SoftAdditive: Lost(F.SurfaceAdditive, nameof(SurfaceBlock.mode)); break;
                case SurfaceMode.Multiply: case SurfaceMode.Multiply2x: Lost(F.SurfaceMultiply, nameof(SurfaceBlock.mode)); break;
                default: Lost(F.SurfaceTransparent, nameof(SurfaceBlock.mode)); break;
            }
            if (m.surface.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
        }

        /// <summary>The queue of an opaque shader with the source's offset; −1 = the shader's own.</summary>
        protected int Queue => m.surface.queueOffset == 0 ? -1 : Mathf.Clamp(2000 + m.surface.queueOffset, 0, 5000);

        /// <summary>Lighting the source has and these shaders do not.</summary>
        protected void LoseLight(bool limits)
        {
            var l = m.lighting;
            LostIf(limits && (l.min != null || l.max != null), F.LightingMinMax);
            LostIf(l.monochrome > 0f, F.LightingMonochrome);
            LostIf(l.direction != null, F.LightingDirection);
            LostIf(l.unlit > 0f && l.model != LightingModel.Unlit, F.LightingUnlit);
        }

        /// <summary>Metallic and smoothness of the metallic workflow, from whatever the source has. Null = no PBR and no highlight at all.</summary>
        protected (ScalarInput metallic, ScalarInput smoothness, float highlight, float environment)? Shines(BasePlan plan)
        {
            var p = m.pbr; var bp = m.blinnPhong;
            if (p == null && bp == null) return null;
            if (p == null)
            {
                // The same width of the highlight and the same brightness in its middle; such materials have no reflections (q2 §4.1).
                float n = Mathf.Max(bp.exponent, 0f);
                Near(F.BlinnPhong, null, null, "blinnPhong");
                return (ScalarInput.Const(0f), ScalarInput.Const(1f - Mathf.Pow(2f / (n + 2f), 0.25f)), 1f, 0f);
            }
            var smooth = Live(p.smoothness) ?? ScalarInput.Const(0f);
            if (!OnUv0(smooth)) { Near(F.PbrSmoothness, nameof(PbrBlock.smoothness), null, "uvSet"); smooth = ScalarInput.Const(Middle(smooth)); }
            ScalarInput metallic;
            if (p.workflow == PbrWorkflow.Specular)
            {
                var f0 = p.specular;
                var map = Live(p.specularMap);
                if (map != null) f0 *= Average(map);
                metallic = ScalarInput.Const(UnityWriter.MetallicOf(ref plan.color, f0));
                Near(F.PbrSpecularWorkflow, nameof(PbrBlock.specular), null, map != null ? "average" : "workflow");
            }
            else
            {
                metallic = Live(p.metallic) ?? ScalarInput.Const(0f);
                if (!OnUv0(metallic)) { Lost(F.PbrMetallic, nameof(PbrBlock.metallic), code: "uvSet"); metallic = ScalarInput.Const(0f); }
            }
            LostIf(!p.tint.Equals(ColorValue.White) || p.tintMap != null, F.PbrHighlight, nameof(PbrBlock.tint));
            LostIf(p.normalStrength != 1f, F.PbrHighlight, nameof(PbrBlock.normalStrength));
            LostIf(p.anisotropy != 0f, F.PbrAnisotropy);
            LostIf(p.sheen != null, F.PbrSheen);
            LostIf(p.clearCoat != null, F.PbrClearCoat);
            LostIf(p.subsurface != null, F.PbrSubsurface);
            LostIf(p.cubemap != null, F.PbrCubemap);
            return (metallic, smooth, p.highlight, p.environment);
        }
    }

    /// <summary>Model → Toon Standard. Every texture has its own ST on the raw UV: an original fits unless it turns, is a slice or is on another UV set. A new texture is laid out like the main one.
    /// The shadow is always a new ramp of our own, with Shadow Tint and Shadow Boost at 0: the ramp then is exactly what the light is multiplied by (q6 §6.5).</summary>
    internal sealed class VRChatToonStandardWriter : VRChatWriter
    {
        static readonly string[] s_keywords = { "USE_SPECULAR", "USE_MATCAP", "USE_DETAIL_MAPS", "USE_NORMAL_MAPS", "USE_OCCLUSION_MAP", "USE_AUDIOLINK", "USE_RIMLIGHT", "USE_HUE_SHIFT", "USE_COLOR_MASK" };
        const string Normals = "USE_NORMAL_MAPS";

        readonly bool _outline;
        readonly HashSet<string> _on = new HashSet<string>();      // the keywords that are switched on

        public VRChatToonStandardWriter(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result) : base(model, target, options, result)
        {
            _outline = target.Has("_OutlineThickness");
        }

        public void Write()
        {
            Surface();
            var plan = Plan(out bool hue);
            Shine(plan);
            _base.WriteBase(plan, "_MainTex", "_Color");
            VertexColor();
            if (hue) Kept(F.BaseAdjust, nameof(BaseBlock.adjust), "_HueShift");
            Light();
            NormalMap();
            Occlusion();
            Detail();
            Matcap();
            Rim();
            Emission();
            Outline();
            LoseCommon();
            LostIf(m.toonSpec != null, F.ToonSpec);
            Fallback();
            VRChatShared.Limit(_result, _options);
            int queue = Queue;
            _result.finish = target =>
            {
                foreach (string k in s_keywords) target.SetKeyword(k, _on.Contains(k));
                target.SetPass("ShadowCaster", m.surface.castShadow);
                target.SetQueue(queue);
            };
        }

        // ── Textures ──

        /// <summary>uv0 → where the slot samples this texture.</summary>
        Matrix4x4 At(TexInput tex) => BakeJobs.UvMatrix(tex, _uv);

        static bool Straight(Matrix4x4 a) => Mathf.Abs(a.m01) < 1e-6f && Mathf.Abs(a.m10) < 1e-6f;

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        /// <summary>A slot with its own ST can sample it as it is.</summary>
        bool Fits(TexInput tex, bool secondUv = false) => tex.slice < 0 && (tex.uv == UvSource.Uv0 || secondUv && tex.uv == UvSource.Uv1) && Straight(At(tex));

        /// <summary>The original, with its ST.</summary>
        void Put(string property, TexInput tex, F field, string member, int index = -1)
        {
            t.SetTexture(property, tex);
            var a = At(tex);
            t.SetTiling(property, new Vector2(a.m00, a.m11), new Vector2(a.m02, a.m12));
            if (!Same(a, _uvMatrix)) Kept(field == F.Emission ? F.EmissionOwnUv : F.TexOwnTiling, null, property + "_ST", index);
            if (tex.transform.HasMotion) Near(field, member, property, "uvMotion", index);
        }

        /// <summary>One number into a slot that picks its channel: the original when it is one channel of it, otherwise baked into R. False = the slot stays empty, which is white.</summary>
        bool Channel(ScalarInput v, string texture, string channel, F field, string member, int index = -1)
        {
            if (v.tex != null && v.SingleChannel >= 0 && v.scale == 1f && v.offset == 0f && v.times == null && Fits(v.tex))
            {
                Put(texture, v.tex, field, member, index);
                t.SetInt(channel, v.SingleChannel);
                Kept(field, member, texture, index);
                return true;
            }
            if (!OnUv0(v)) { Lost(field, member, index, "uvSet"); return false; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, field, member, texture, index); return false; }
            t.SetInt(channel, 0);
            Bake(BakeJobs.Pack(v, null, null, null, _uv, _uvMatrix), texture, BakeKinds.Masks, field, index, ColorWriteMask.Red, null, _uv);
            return true;
        }

        // ── Render state ──

        void Surface()
        {
            Opaque();
            _base.Surface("_Culling");
        }

        // ── Base color ──

        /// <summary>A turn of the hue around the gray axis alone, with at most a mask that fits, is the shader's own Hue Shift; anything else goes into the main texture.</summary>
        BasePlan Plan(out bool hue)
        {
            var b = m.baseColor; var adjust = b.adjust;
            t.SetFloat("_HueShift", 0f); t.SetFloat("_DetailHueShift", 0f); t.SetFloat("_EmissionHueShift", 0f);
            hue = false;
            if (adjust != null && adjust.ops.Count == 1 && adjust.ops[0].kind == ColorOpKind.HueGrayAxis && adjust.ops[0].mask == null)
            {
                var mask = Live(adjust.mask);
                bool white = mask == null || mask.IsConstant && mask.Constant >= 1f;
                if (white || mask.tex != null && mask.SingleChannel >= 0 && mask.scale == 1f && mask.offset == 0f && mask.times == null && Fits(mask.tex))
                {
                    if (!white) Channel(mask, "_HueShiftMask", "_HueShiftMaskChannel", F.BaseAdjust, nameof(AdjustBlock.mask));
                    t.SetFloat("_HueShift", Mathf.Repeat(adjust.ops[0].amount, 360f) * Mathf.Deg2Rad);
                    _on.Add("USE_HUE_SHIFT");
                    hue = true;
                    // The shader turns the color after the tint; the model before it.
                    var c = b.color;
                    if (c.r != c.g || c.g != c.b) Near(F.BaseAdjust, nameof(BaseBlock.adjust), "_HueShift", "adjustTint");
                    b.adjust = null;
                }
            }
            try { return _base.PlanBase(false, false, m.surface.mode == SurfaceMode.PremultipliedTexture); }
            finally { b.adjust = adjust; }
        }

        void VertexColor()
        {
            float v = m.baseColor.vertexColor;
            t.SetFloat("_VertexColor", v > 0f ? 1f : 0f);
            if (v == 1f) Kept(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_VertexColor");
            else if (v > 0f) Near(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_VertexColor", "vertexStrength");
        }

        // ── Light and shadow ──

        void Light()
        {
            var l = m.lighting;
            t.SetFloat("_ShadowAlbedo", 0f);
            t.SetFloat("_ShadowBoost", 0f);
            // Brightness limits; avatar-safe fills in the shader's own when the source has none.
            bool safe = _options.avatarSafeLight && l.min == null && l.max == null;
            t.SetFloat("_LimitBrightness", l.max != null || safe ? 1f : 0f);
            if (l.max == 1f) Kept(F.LightingMinMax, nameof(LightingBlock.max), "_LimitBrightness");
            else if (l.max != null) Near(F.LightingMinMax, nameof(LightingBlock.max), "_LimitBrightness", "clamped");
            float min = Mathf.Clamp(l.min ?? 0f, 0f, 0.1f);
            t.SetFloat("_MinBrightness", min);
            if (l.min > 0f) Near(F.LightingMinMax, nameof(LightingBlock.min), "_MinBrightness", l.min > 0.1f ? "clamped" : "minLight");
            // Ambient light is only its average here.
            if (l.indirectFlatten < 1f) Near(F.LightingFlat, nameof(LightingBlock.indirectFlatten), null, "ambientFlat");
            LoseLight(false);
            Shade();
        }

        /// <summary>The ramp: always written, and only from what the model says (q6 §6.5).</summary>
        void Shade()
        {
            var l = m.lighting; var shade = m.shade;
            t.SetBaked("_Ramp", null);
            t.SetTiling("_Ramp", Vector2.one, Vector2.zero);
            ToonShadeBlock ramp = null;
            float receive = l.receiveShadow;
            switch (l.model)
            {
                case LightingModel.Unlit: Near(F.LightingUnlit, null, null, "shadingClose"); break;
                // A white ramp: the light without N·L.
                case LightingModel.Flat: Kept(F.LightingFlat, null, null); break;
                case LightingModel.Lambert:
                    // saturate(N·L) = saturate(2h − 1): black up to h = .5, white at 1 (q6 §10.1).
                    ramp = new ToonShadeBlock();
                    ramp.steps.Add(new ShadeStep { min = 0.5f, max = 1f, color = ColorValue.Black });
                    Kept(F.LightingLambert, null, null);
                    break;
                default:
                    if (shade == null || shade.ramp == null && shade.steps.Count == 0) break;
                    ramp = shade;
                    receive = shade.ramp?.receiveShadow ?? shade.steps[0].receiveShadow;
                    Toon(shade);
                    break;
            }
            // Toon Standard receives no shadows of other objects.
            LostIf(receive > 0f && l.model != LightingModel.Unlit, F.LightingReceiveShadow);
            if (ramp == null) return;
            if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, F.ShadeRamp, null, "_Ramp"); return; }
            Bake(BakeJobs.Ramp(ramp, TextureStats.Average(m.baseColor), false), "_Ramp", BakeKinds.Shadow, F.ShadeRamp, -1, Rgb, null);
        }

        void Toon(ToonShadeBlock shade)
        {
            if (shade.ramp != null) Kept(F.ShadeRamp, nameof(ToonShadeBlock.ramp), null);
            for (int i = 0; i < shade.steps.Count; i++)
            {
                var s = shade.steps[i];
                var field = i == 0 ? F.ShadeStep1 : i == 1 ? F.ShadeStep2 : F.ShadeStep3;
                Kept(field, nameof(ShadeStep.min), null);
                // The ramp multiplies the base color: a color of its own, or a texture, becomes one relative to its average.
                if (s.source == ShadeSource.Map || s.source == ShadeSource.AlbedoTimesMap && Live(s.map) != null) Near(Live(s.map) != null ? F.ShadeColorMap : F.ShadeColorAlbedo, nameof(ShadeStep.source), null, "average", i);
                else if (s.source == ShadeSource.Lut) Near(F.ShadeColorAlbedo, nameof(ShadeStep.source), null, "shadingClose", i);
                LostIf(Live(s.borderMap) != null, F.ShadeBorderMap, nameof(ShadeStep.borderMap));
                LostIf(Live(s.blurMap) != null, F.ShadeBorderMap, nameof(ShadeStep.blurMap));
                LostIf(s.normalStrength != 1f, field, nameof(ShadeStep.normalStrength));
            }
            var strength = Live(shade.strength);
            if (strength != null && !strength.IsConstant) Near(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), null, "average");
            if (shade.selfTint > 0f) Near(F.ShadeStep1, nameof(ToonShadeBlock.selfTint), null, "average");
            if (shade.border != null) Kept(F.ShadeBorderTint, null, null);
            LostIf(shade.sdf != null, F.ShadeSdf);
            LostIf(shade.flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            LostIf(shade.backfaceShadow > 0f, F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            LostIf(shade.environmentStrength > 0f, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
        }

        // ── Normals ──

        void NormalMap()
        {
            t.SetBaked("_BumpMap", null);
            var first = m.normal?.first; var map = Live(first?.map);
            if (map == null) return;
            var mask = Live(first.mask);
            float scale = first.scale;
            if (mask != null && mask.IsConstant) { scale *= mask.Constant; mask = null; }
            t.SetFloat("_BumpScale", scale);
            Kept(F.NormalMap, nameof(NormalLayer.scale), "_BumpScale");
            if (mask == null && Fits(map)) { Put("_BumpMap", map, F.NormalMap, nameof(NormalLayer.map)); Kept(F.NormalMap, nameof(NormalLayer.map), "_BumpMap"); _on.Add(Normals); return; }
            if (map.uv != UvSource.Uv0 || !OnUv0(mask)) { Lost(F.NormalMap, nameof(NormalLayer.map), code: "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Normal)) { Off(BakeKinds.Normal, F.NormalMap, nameof(NormalLayer.map), "_BumpMap"); return; }
            // A mask changes the strength from place to place: then it goes into the texture.
            bool inside = mask != null;
            if (inside) t.SetFloat("_BumpScale", 1f);
            var block = new NormalBlock { first = new NormalLayer { map = map, scale = inside ? scale : 1f, mask = mask }, srpScale = m.normal.srpScale };
            Bake(BakeJobs.Normal(block, _uv, _uvMatrix), "_BumpMap", BakeKinds.Normal, F.NormalMap, -1, ColorWriteMask.All, null, _uv);
            _on.Add(Normals);
        }

        // ── Metallic, gloss, reflectance ──

        /// <summary>metallic = map · strength; smoothness = gloss · strength; F0 of non-metals = .16 · (gloss · reflectance)². Highlights and reflections are on or off together.</summary>
        void Shine(BasePlan plan)
        {
            t.SetFloat("_SpecularSharpness", 0f);
            var shines = Shines(plan);
            if (shines == null) return;
            var (metallic, smooth, highlight, environment) = shines.Value;
            if (highlight <= 0f && environment <= 0f)
            {
                // Off: neither highlights nor reflections, and no metal.
                LostIf(!(metallic.IsConstant && metallic.Constant == 0f), F.PbrMetallic, nameof(PbrBlock.metallic));
                if (m.pbr != null) Kept(F.PbrHighlight, nameof(PbrBlock.highlight), null);
                return;
            }
            _on.Add("USE_SPECULAR");
            if (m.pbr != null)
            {
                if (highlight != environment || highlight < 1f) Near(highlight < 1f ? F.PbrHighlight : F.PbrEnvironment, highlight < 1f ? nameof(PbrBlock.highlight) : nameof(PbrBlock.environment), null, "onOff");
                else Kept(F.PbrHighlight, nameof(PbrBlock.highlight), null);
            }

            float km = Pull(ref metallic);
            t.SetBaked("_MetallicMap", null);
            t.SetFloat("_MetallicStrength", km);
            if (metallic == null) { if (m.pbr?.workflow == PbrWorkflow.Metallic) Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_MetallicStrength"); }
            else if (!Channel(metallic, "_MetallicMap", "_MetallicMapChannel", F.PbrMetallic, nameof(PbrBlock.metallic))) t.SetFloat("_MetallicStrength", km * Middle(metallic));

            float ks = Pull(ref smooth);
            t.SetBaked("_GlossMap", null);
            t.SetFloat("_GlossStrength", ks);
            if (smooth == null) { if (m.pbr != null) Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_GlossStrength"); }
            else if (!Channel(smooth, "_GlossMap", "_GlossMapChannel", F.PbrSmoothness, nameof(PbrBlock.smoothness))) t.SetFloat("_GlossStrength", ks * Middle(smooth));

            float f0 = m.pbr?.reflectance ?? 0.04f, r = Mathf.Sqrt(Mathf.Max(f0, 0f) / 0.16f);
            t.SetFloat("_Reflectance", Mathf.Min(r, 1f));
            if (r > 1f) Near(F.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance", "clamped");
            else if (smooth != null) Near(F.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance", "glossReflectance");
            else if (m.pbr != null) Kept(F.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance");
        }

        // ── Occlusion ──

        /// <summary>lerp(1, channel, strength). The ramp is multiplied by it as well, so it also darkens direct light.</summary>
        void Occlusion()
        {
            t.SetBaked("_OcclusionMap", null);
            var ao = Live(m.occlusion);
            if (ao == null || ao.IsConstant && ao.Constant >= 0.999f) return;
            float strength = 1f;
            if (ao.tex != null && ao.times == null && ao.scale > 0f && ao.scale <= 1f && Mathf.Abs(ao.scale + ao.offset - 1f) < 1e-4f)
            {
                strength = ao.scale;
                ao = new ScalarInput { tex = ao.tex, mode = ao.mode, weights = ao.weights };
            }
            if (!Channel(ao, "_OcclusionMap", "_OcclusionMapChannel", F.Occlusion, null)) return;
            t.SetFloat("_OcclusionStrength", strength);
            _on.Add("USE_OCCLUSION_MAP");
            Near(F.Occlusion, nameof(ScalarInput.scale), "_OcclusionStrength", "aoAsShadow");
        }

        // ── Detail ──

        /// <summary>Color and normal share the UV set and the mask; each has its own ST. The mask is always on the first UV set.</summary>
        void Detail()
        {
            var d = m.detail; var n = m.normal?.second;
            var color = Live(d?.albedo); var bumps = Live(n?.map);
            t.SetBaked("_DetailAlbedoMap", null); t.SetBaked("_DetailNormalMap", null); t.SetBaked("_DetailMask", null);
            t.SetInt("_DetailMode", 0); t.SetInt("_DetailUV", 0);
            bool Sees(UvSource set) => set == UvSource.Uv0 || set == UvSource.Uv1;
            if (color != null && !Sees(color.uv)) { Lost(F.DetailAlbedo, code: "uvSet"); color = null; }
            if (color != null && (d.mode == DetailMode.Overlay || d.mode == DetailMode.Screen)) { Lost(F.DetailAlbedo, nameof(DetailBlock.mode)); color = null; }
            if (bumps != null && (!Sees(bumps.uv) || color != null && color.uv != bumps.uv)) { Lost(F.NormalSecond, code: "uvSet"); bumps = null; }
            if (color == null && bumps == null) return;
            var set = (color ?? bumps).uv;
            t.SetInt("_DetailUV", set == UvSource.Uv1 ? 1 : 0);
            if (set == UvSource.Uv1) Kept(F.TexUvSet, null, "_DetailUV");
            _on.Add("USE_DETAIL_MAPS");

            var mask = color != null ? Live(d.mask) : Live(n.mask);
            // The strength of the four own formulas is how much of them is laid on: it goes into the mask.
            float strength = color != null && d.mode != DetailMode.X2Linear && d.mode != DetailMode.HdrpOverlay ? d.strength : 1f;
            if (strength != 1f) mask = mask == null ? ScalarInput.Const(strength) : new ScalarInput { scale = strength, times = mask };
            if (color != null) DetailColor(d, color);
            // The mask also weakens the normal: its own strength makes up for that.
            if (bumps != null) DetailNormal(n, bumps, strength > 0f ? 1f / strength : 1f);
            if (mask != null && !(mask.IsConstant && mask.Constant >= 1f)) Channel(mask, "_DetailMask", "_DetailMaskChannel", color != null ? F.DetailAlbedo : F.NormalSecond, nameof(DetailBlock.mask));
            if (color != null && bumps != null && !SameMask(d.mask, n.mask)) Near(F.NormalSecond, nameof(NormalLayer.mask), "_DetailMask", "sharedMask");
        }

        static bool SameMask(ScalarInput a, ScalarInput b) =>
            a == b || a != null && b != null && a.tex?.texture == b.tex?.texture && a.mode == b.mode && a.weights == b.weights && a.scale == b.scale && a.offset == b.offset && a.times == null && b.times == null;

        void DetailColor(DetailBlock d, TexInput color)
        {
            int mode = d.mode == DetailMode.AlphaBlend ? 0 : d.mode == DetailMode.Add ? 1 : d.mode == DetailMode.Multiply ? 2 : 3;
            t.SetInt("_DetailMode", mode);
            bool own = d.mode == DetailMode.AlphaBlend || d.mode == DetailMode.Add || d.mode == DetailMode.Multiply || d.mode == DetailMode.X2Srgb;
            if (own && Fits(color, true)) { Put("_DetailAlbedoMap", color, F.DetailAlbedo, nameof(DetailBlock.albedo)); Kept(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap"); return; }
            if (color.uv != UvSource.Uv0) { Lost(F.DetailAlbedo, nameof(DetailBlock.albedo), code: "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap"); return; }
            // Another formula (q12 §1.5), or a turn: a new texture laid out like the main one.
            var still = color.Clone(); still.transform.scroll = Vector2.zero; still.transform.rotationSpeed = 0f;
            var job = own ? BakeJobs.Detail(new DetailBlock { albedo = still, mode = d.mode, strength = 1f }, null, d.mode, 1f, m.baseColor.color, _uv, _uvMatrix)
                : BakeJobs.Detail(new DetailBlock { albedo = still, mode = d.mode, strength = d.strength }, null, DetailMode.X2Srgb, 1f, TextureStats.Average(m.baseColor), _uv, _uvMatrix);
            Bake(job, "_DetailAlbedoMap", BakeKinds.MainColor, F.DetailAlbedo, -1, d.mode == DetailMode.AlphaBlend ? ColorWriteMask.All : Rgb, null, _uv);
        }

        /// <summary>BlendNormals of the normal map and this one, its strength times the mask.</summary>
        void DetailNormal(NormalLayer n, TexInput bumps, float back)
        {
            t.SetFloat("_DetailNormalMapScale", n.scale * back);
            _on.Add(Normals);
            bool blends = m.normal.secondBlend == NormalBlend.Whiteout && (n.mask == null || !m.normal.secondMaskLerp);
            if (Fits(bumps, true))
            {
                Put("_DetailNormalMap", bumps, F.NormalSecond, nameof(NormalLayer.map));
                if (blends) Kept(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap"); else Near(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap", "normalBlend");
                return;
            }
            if (bumps.uv != UvSource.Uv0) { Lost(F.NormalSecond, nameof(NormalLayer.map), code: "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Normal)) { Off(BakeKinds.Normal, F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap"); return; }
            var still = bumps.Clone(); still.transform.scroll = Vector2.zero; still.transform.rotationSpeed = 0f;
            Bake(BakeJobs.Normal(new NormalBlock { first = new NormalLayer { map = still } }, _uv, _uvMatrix), "_DetailNormalMap", BakeKinds.Normal, F.NormalSecond, -1, ColorWriteMask.All, null, _uv);
            if (!blends) Near(F.NormalSecond, nameof(NormalLayer.map), null, "normalBlend");
        }

        // ── MatCap ──

        /// <summary>One, added to or multiplied into the base color before light, with the world's up. It has no color: that goes into the texture.</summary>
        void Matcap()
        {
            t.SetBaked("_Matcap", null); t.SetBaked("_MatcapMask", null);
            MatcapBlock c = null; int ci = -1;
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                if (Live(m.matcaps[i].map) == null) continue;
                if (c != null) { Lost(F.Matcap, null, i, "tooMany"); continue; }
                c = m.matcaps[i]; ci = i;
            }
            if (c == null) return;
            _on.Add("USE_MATCAP");
            bool multiply = c.blend == BlendKind.Multiply;
            t.SetInt("_MatcapType", multiply ? 1 : 0);
            if (!multiply && c.blend != BlendKind.Add) Near(F.MatcapBlend, nameof(MatcapBlock.blend), "_MatcapType", "blendClose", ci);
            var mask = Live(c.mask);
            float strength = c.strength;
            if (mask != null && mask.IsConstant) { strength *= mask.Constant; mask = null; }
            bool alpha = c.useMapAlpha && Holes(c.map);
            if (!alpha && c.map.transform.IsIdentity && c.blurMip <= 0f && IsWhite(c.color) && strength <= 1f)
            {
                t.SetTexture("_Matcap", c.map);
                t.SetFloat("_MatcapStrength", Mathf.Max(strength, 0f));
                Kept(F.Matcap, nameof(MatcapBlock.map), "_Matcap", ci);
            }
            else if (_options.CanBake(BakeKinds.MatCap))
            {
                // Color, alpha and strength go into the texture; it can't be brighter than 1.
                t.SetFloat("_MatcapStrength", 1f);
                var part = new MatcapBlock { map = c.map, color = c.color, strength = strength, useMapAlpha = c.useMapAlpha, blurMip = c.blurMip };
                var job = BakeJobs.Matcap(part, multiply ? MatcapBake.Multiplier : MatcapBake.AlphaIntoRgb, true, Matrix4x4.identity);
                job.SplitHdr = false;
                Bake(job, "_Matcap", BakeKinds.MatCap, F.Matcap, ci, Rgb, null);
                if (c.color.Max * strength > 1.001f) Near(F.Matcap, nameof(MatcapBlock.color), "_Matcap", "clamped", ci);
            }
            else
            {
                t.SetTexture("_Matcap", c.map);
                t.SetFloat("_MatcapStrength", Mathf.Clamp01(strength));
                Off(BakeKinds.MatCap, F.Matcap, nameof(MatcapBlock.map), "_Matcap", ci, Grade.Approx);
            }
            if (mask != null) Channel(mask, "_MatcapMask", "_MatcapMaskChannel", F.MatcapMask, nameof(MatcapBlock.mask), ci);
            if (c.order == LightOrder.AfterLighting) Near(F.MatcapAfter, nameof(MatcapBlock.order), null, "beforeLight", ci);
            else Kept(F.MatcapBefore, nameof(MatcapBlock.order), "_MatcapType", ci);
            if (c.lit < 1f) Near(F.MatcapUnlit, nameof(MatcapBlock.lit), null, "matcapLit", ci);
            if (c.up != MatcapUp.World || c.perspective) Near(F.Matcap, nameof(MatcapBlock.up), null, "matcapView", ci);
            LostIf(c.albedoTint > 0f, F.Matcap, nameof(MatcapBlock.albedoTint), ci);
            LostIf(c.shadowMask > 0f, F.Matcap, nameof(MatcapBlock.shadowMask), ci);
            LostIf(c.customNormal != null, F.MatcapCustomNormal, null, ci);
            LostIf(c.normalStrength != 1f, F.Matcap, nameof(MatcapBlock.normalStrength), ci);
            LostIf(c.uv1Blend != Vector2.zero, F.Matcap, nameof(MatcapBlock.uv1Blend), ci);
            LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), ci);
        }

        // ── Rim ──

        /// <summary>One rim that adds; color without HDR, intensity 0–1, no texture and no mask.</summary>
        void Rim()
        {
            RimBlock r = null; int ri = -1;
            for (int i = 0; i < m.rims.Count; i++)
            {
                var x = m.rims[i];
                if (x.blend == BlendKind.Multiply) Lost(F.RimShade, null, i);
                else if (r != null) Lost(F.Rim, null, i, "tooMany");
                else { r = x; ri = i; }
            }
            if (r == null) return;
            _on.Add("USE_RIMLIGHT");
            if (r.blend != BlendKind.Add) Near(F.Rim, nameof(RimBlock.blend), null, "blendClose", ri);
            var mask = Live(r.mask);
            float strength = r.strength;
            if (mask != null && mask.IsConstant) { strength *= mask.Constant; mask = null; }
            LostIf(mask != null, F.RimMask, nameof(RimBlock.mask), ri);
            var color = r.color;
            if (Live(r.map) != null) { color *= Average(r.map); Near(F.Rim, nameof(RimBlock.map), "_RimColor", "average", ri); }
            float over = Mathf.Max(1f, color.Max);
            color *= 1f / over; strength *= over;
            t.SetColor("_RimColor", color, 1f);
            t.SetFloat("_RimIntensity", Mathf.Clamp01(strength));
            if (strength > 1.001f) Near(F.Rim, nameof(RimBlock.strength), "_RimIntensity", "clamped", ri);
            else Kept(F.Rim, nameof(RimBlock.color), "_RimColor", ri);

            bool exact = VRChatShared.FitRim(r, out float range, out float soft);
            t.SetFloat("_RimRange", range); t.SetFloat("_RimSharpness", soft);
            if (exact) Kept(F.RimEdge, nameof(RimBlock.min), "_RimRange", ri);
            else Near(F.RimEdge, nameof(RimBlock.power), "_RimRange", Mathf.Abs(r.power - 1f) < 1e-4f && r.lift == 0f && r.curve == EdgeCurve.Linear ? "softCurve" : "rimCurve", ri);

            // Environmental: times light and ambient light.
            t.SetFloat("_RimEnvironmental", r.lit >= 0.5f ? 1f : 0f);
            if (r.lit > 0f && r.lit < 1f) Near(F.RimUnlit, nameof(RimBlock.lit), "_RimEnvironmental", "onOff", ri);
            else if (r.lit == 0f) Kept(F.RimUnlit, nameof(RimBlock.lit), "_RimEnvironmental", ri);
            t.SetFloat("_RimAlbedoTint", Mathf.Clamp01(r.albedoTint));
            if (r.albedoTint > 0f) Kept(F.Rim, nameof(RimBlock.albedoTint), "_RimAlbedoTint", ri);
            if (r.order == LightOrder.BeforeLighting) Near(F.Rim, nameof(RimBlock.order), null, "afterLight", ri);
            LostIf(r.shadowMask > 0f, F.Rim, nameof(RimBlock.shadowMask), ri);
            LostIf(r.normalStrength != 1f, F.Rim, nameof(RimBlock.normalStrength), ri);
            LostIf(r.faces != FaceSide.Both, F.Rim, nameof(RimBlock.faces), ri);
            LostIf(r.direction != null, F.RimDirection, null, ri);
        }

        // ── Emission ──

        /// <summary>map · color · strength, strength up to 2 and the color without HDR (q6 §6.5).</summary>
        void Emission()
        {
            t.SetColor("_EmissionColor", ColorValue.Black, 1f); t.SetFloat("_EmissionStrength", 1f); t.SetBaked("_EmissionMap", null); t.SetInt("_EmissionUV", 0);
            var list = Emissions();
            if (list.Count == 0) return;
            var (first, at) = list[0];
            bool alone = list.Count == 1, plain = first.mask == null && !(first.useMapAlpha && Holes(first.map)) && first.albedoTint == 0f;
            if (alone && plain && (first.map == null || Fits(first.map, true)))
            {
                if (first.map != null)
                {
                    Put("_EmissionMap", first.map, F.Emission, nameof(EmissionBlock.map), at);
                    t.SetInt("_EmissionUV", first.map.uv == UvSource.Uv1 ? 1 : 0);
                    if (first.map.uv == UvSource.Uv1) Kept(F.TexUvSet, null, "_EmissionUV", at);
                    Kept(F.Emission, nameof(EmissionBlock.map), "_EmissionMap", at);
                }
                Strength(t, first.color, Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", at));
                return;
            }
            var parts = new List<EmissionBlock>();
            foreach (var (e, i) in list)
                if (e.map != null && e.map.uv != UvSource.Uv0) Lost(F.Emission, nameof(EmissionBlock.map), i, "uvSet"); else parts.Add(e);
            if (parts.Count == 0) return;
            if (!_options.CanBake(BakeKinds.Emission))
            {
                foreach (var (e, i) in list) Off(BakeKinds.Emission, F.Emission, null, null, i);
                return;
            }
            alone = parts.Count == 1;
            var color = alone ? parts[0].color : ColorValue.White;
            if (alone) parts[0] = new EmissionBlock { color = ColorValue.White, map = parts[0].map, useMapAlpha = parts[0].useMapAlpha, mask = parts[0].mask, albedoTint = parts[0].albedoTint, gi = parts[0].gi };
            var note = Add(Grade.Baked, F.Emission, nameof(EmissionBlock.map), "_EmissionMap", alone ? null : "emissionMerged", alone ? at : -1);
            Bake(BakeJobs.EmissionStack(parts, m.baseColor, _uv, _uvMatrix), "_EmissionMap", BakeKinds.Emission, F.Emission, alone ? at : -1, Rgb, (x, h) =>
            {
                if (h.Error != null) { Failed(note, h); return; }
                var k = Rest(h);
                // One plain color leaves the slot white.
                x.SetBaked("_EmissionMap", h.IsConstant ? null : h.Texture);
                Strength(x, new ColorValue(color.r * k.x, color.g * k.y, color.b * k.z), note);
            }, _uv);
        }

        /// <summary>WriteDarkEmission. There is no switch: the color is what keeps it dark, and that is black already.</summary>
        public bool Dark(EmissionBlock dark)
        {
            if (!UnityWriter.Dark(dark, out var map, out _) || map != null && (map.transform.HasMotion || !Fits(map, true))) return false;
            if (map == null) return true;
            Put("_EmissionMap", map, F.Emission, nameof(EmissionBlock.map), 0);
            t.SetInt("_EmissionUV", map.uv == UvSource.Uv1 ? 1 : 0);
            return true;
        }

        /// <summary>Up to 1 it is all color; above, the strength takes the rest up to 2.</summary>
        static void Strength(IMaterialAccess x, ColorValue e, ReportEntry entry)
        {
            float max = e.Max, s = Mathf.Clamp(max, 1f, 2f);
            x.SetColor("_EmissionColor", max > 1f ? e * (1f / max) : e, 1f);
            x.SetFloat("_EmissionStrength", s);
            if (max > 2.001f && entry != null) { entry.grade = Grade.Approx; entry.code = "clamped"; }
        }

        /// <summary>The emissions as still pictures: everything constant multiplied into the color.</summary>
        List<(EmissionBlock e, int i)> Emissions()
        {
            var list = new List<(EmissionBlock, int)>();
            for (int i = 0; i < m.emissions.Count; i++)
            {
                var e = m.emissions[i]; var mask = Live(e.mask); var map = Live(e.map);
                float strength = e.strength * (e.blink?.max ?? 1f);
                if (mask != null && mask.IsConstant) { strength *= mask.Constant; mask = null; }
                if (e.color.IsBlack || strength <= 0f) continue;
                if (map != null && map.uv != UvSource.Uv0 && map.uv != UvSource.Uv1 || !OnUv0(mask)) { Lost(F.Emission, null, i, "uvSet"); continue; }
                LostIf(e.blink != null, F.EmissionBlink, null, i);
                LostIf(e.colorOverTime != null, F.Emission, nameof(EmissionBlock.colorOverTime), i);
                LostIf(e.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), i);
                if (e.blend != BlendKind.Add) Near(F.Emission, nameof(EmissionBlock.blend), null, "emissionAdded", i);
                list.Add((new EmissionBlock { color = e.color * strength, map = map, useMapAlpha = e.useMapAlpha && map != null, mask = mask, albedoTint = e.albedoTint, gi = e.gi }, i));
            }
            return list;
        }

        // ── Outline ──

        /// <summary>Thickness in cm along the normal in world space, up to .5; color = lerp(color, albedo, from albedo), without light. Its mask is read at the raw UV, without ST.</summary>
        void Outline()
        {
            var o = m.outline;
            bool wants = o != null && o.width > 0f;
            if (!_outline) { LostIf(wants, F.Outline); return; }
            t.SetBaked("_OutlineMask", null); t.SetInt("_OutlineMaskChannel", 0);
            if (!wants) { t.SetFloat("_OutlineThickness", 0f); return; }
            Warn("outlinePcOnly");
            var mask = Live(o.mask);
            float k = 1f;
            if (mask != null) k = Pull(ref mask);
            float thickness = o.width * k * 100f, written = Mathf.Clamp(thickness, 0f, 0.5f);
            t.SetFloat("_OutlineThickness", written);
            if (written < thickness) Near(F.Outline, nameof(OutlineBlock.width), "_OutlineThickness", "clamped"); else Kept(F.Outline, nameof(OutlineBlock.width), "_OutlineThickness");
            if (o.space == OutlineSpace.Screen) Near(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineThickness", "outlineScreen");
            else if (o.space == OutlineSpace.Object) Near(F.Outline, nameof(OutlineBlock.space), "_OutlineThickness", "outlineNoScale");
            if (mask != null) OutlineMask(mask);

            var color = o.color;
            if (Live(o.map) != null) { color *= Average(o.map); Near(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineColor", "average"); }
            LostIf(o.adjust != null && Live(o.map) != null, F.OutlineMap, nameof(OutlineBlock.adjust));
            float tint = Mathf.Clamp01(o.albedoTint);
            t.SetColor("_OutlineColor", color, 1f);
            t.SetFloat("_OutlineFromAlbedo", tint);
            Kept(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");
            // The model multiplies the color by the albedo, the shader blends toward it: the same only for white or none.
            if (tint > 0f && !IsWhite(color)) Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineFromAlbedo", "outlineTint");
            else if (tint > 0f) Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineFromAlbedo");
            if (o.lit > 0f) Near(F.Outline, nameof(OutlineBlock.lit), null, "shadingClose"); else Kept(F.OutlineUnlit, nameof(OutlineBlock.lit), null);
            LostIf(o.vertexWidth != VertexChannel.None || o.vertexNormal, F.OutlineVertexColor);
            if (o.nearFade > 0f) Near(F.Outline, nameof(OutlineBlock.nearFade), null, "outlineNear");
            LostIf(o.depthOffset != 0f, F.OutlineDepthOffset);
            LostIf(o.highlight != null, F.Outline, nameof(OutlineBlock.highlight));
            LostIf(o.stencil != null && !o.stencil.IsDefault, F.SurfaceStencil, nameof(OutlineBlock.stencil));
        }

        void OutlineMask(ScalarInput mask)
        {
            if (mask.tex != null && mask.SingleChannel >= 0 && mask.scale == 1f && mask.offset == 0f && mask.times == null && mask.tex.uv == UvSource.Uv0 && mask.tex.slice < 0 && Same(At(mask.tex), Matrix4x4.identity))
            {
                t.SetTexture("_OutlineMask", mask.tex);
                t.SetInt("_OutlineMaskChannel", mask.SingleChannel);
                Kept(F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineMask");
                return;
            }
            if (!OnUv0(mask)) { Lost(F.OutlineMask, nameof(OutlineBlock.mask), code: "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineMask"); return; }
            Bake(BakeJobs.Pack(mask, null, null, null, _uv, Matrix4x4.identity), "_OutlineMask", BakeKinds.Masks, F.OutlineMask, -1, ColorWriteMask.Red, null);
        }
    }
}
