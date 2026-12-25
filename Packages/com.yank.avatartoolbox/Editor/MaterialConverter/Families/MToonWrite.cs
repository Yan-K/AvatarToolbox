using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → MToon 1.0 or 0.x. Every texture is sampled with the ST of _MainTex; one that is not has to be baked. One shadow step, one MatCap that adds, one rim.
    /// Base color, normal map and emission go through UnityWriter, as MToon names them the way Standard does. While a texture is being asked for, the material already has what comes closest without it.</summary>
    internal sealed class MToonWriter
    {
        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;

        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly bool _one, _urp;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly SurfaceMode _mode;                                // Opaque, Cutout or Transparent
        readonly UnityWriter _base;
        readonly UvTransform _uv;                                  // the ST of _MainTex, which every texture gets
        readonly Matrix4x4 _uvMatrix;
        readonly string _shadeTex;
        int _queue = -1;
        ColorValue? _shadeOfMain;                                  // _ShadeTex is the main texture and _ShadeColor this times _Color. Only known once the main texture is there

        public MToonWriter(MaterialModel model, IMaterialAccess target, bool one, bool urp, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _one = one; _urp = urp; _options = options; _result = result;
            var mode = UnityWriter.ModeOf(model);
            if (mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive || mode == SurfaceMode.Multiply) Blending.Settle(model);
            _mode = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout ? mode : SurfaceMode.Transparent;
            _uv = new UvTransform { tiling = model.mainUv.tiling, offset = model.mainUv.offset };
            _uvMatrix = BakeJobs.Matrix(_uv);
            _shadeTex = one ? "_ShadeTex" : "_ShadeTexture";
            _base = new UnityWriter(model, target, _mode, options, result);
        }

        public void Write()
        {
            Surface();
            var plan = _base.PlanBase(true, false, m.surface.mode == SurfaceMode.PremultipliedTexture);
            _base.WriteBase(plan, "_MainTex", "_Color");
            Motion();
            _base.Normal(true);
            Light();
            Shade();
            Effects();
            _base.Emission(true);
            Outline();
            Rest();
            _result.finish = Finish;
        }

        void Finish(IMaterialAccess target)
        {
            if (_shadeOfMain is ColorValue ratio)
            {
                target.SetBaked(_shadeTex, target.GetTexture("_MainTex", TexRole.Color, UvBase.Raw, false)?.texture);
                if (!_options.mapOnly) target.SetColor("_ShadeColor", ratio * target.GetColor("_Color", ColorValue.White, out _), 1f);
            }
            if (_one) MToonState.One(target); else MToonState.Zero(target);
            target.SetPass("ShadowCaster", m.surface.castShadow);
            // 0.x leaves an opaque queue to the shader.
            target.SetQueue(!_one && _mode == SurfaceMode.Opaque && _queue == 2000 ? -1 : _queue);
        }

        /// <summary>One that gives no light now. There is no switch, so it is off by its color. False = it has a mask, or its texture can't go there as it is; then nothing is written.</summary>
        public bool DarkEmission(EmissionBlock e)
        {
            var map = Live(e.map);
            if (map != null && (map.transform.HasMotion || !Fits(map)) || DarkReader.IsMasked(e) || !DarkReader.SameAlpha(e, false)) return false;
            t.SetColor("_EmissionColor", ColorValue.Black, 1f);
            if (map == null) return true;
            t.SetTexture("_EmissionMap", map);
            if (_one) t.SetKeyword("_MTOON_EMISSIVEMAP", true);
            return true;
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

        static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        /// <summary>Sampled the way MToon samples it: first UV set, the ST of the main texture and nothing else.</summary>
        bool Fits(TexInput tex) => tex.uv == UvSource.Uv0 && tex.slice < 0 && Same(BakeJobs.UvMatrix(tex, _uv), _uvMatrix);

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
        void Bake(BakeJob job, string property, BakeKinds kind, F field, int index, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply) =>
            _result.bakes.Add(new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads } });

        /// <summary>A number into one channel of a slot that reads only that channel. scale gets what the slot's own multiplier has to be; null = it has none.</summary>
        void Channel(ScalarInput v, string property, int channel, F field, string member, Action<float> scale)
        {
            if (!OnUv0(v)) { Lost(field, member, code: "uvSet"); return; }
            bool single = v.SingleChannel >= 0 && v.offset == 0f && (v.times == null || v.times.IsConstant);
            float k = single ? v.scale * (v.times?.Constant ?? 1f) : 1f;
            if (single && v.SingleChannel == channel && (scale != null || k == 1f) && Fits(v.tex))
            {
                t.SetTexture(property, v.tex); scale?.Invoke(k);
                Kept(field, member, property);
                return;
            }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, field, member); return; }
            // Only the channel is moved; the multiplier stays a number where there is one.
            var packed = single && scale != null ? ScalarInput.From(v.tex, v.SingleChannel) : v;
            if (single && scale != null) scale(k);
            var c = new ScalarInput[4]; c[channel] = packed;
            Bake(BakeJobs.Pack(c[0], c[1], c[2], c[3], _uv, _uvMatrix), property, BakeKinds.Masks, field, -1, Only(channel), null);
        }

        // ── Render state ──

        void Surface()
        {
            var s = m.surface;
            _base.LoseBlend();
            bool blends = _mode == SurfaceMode.Transparent, zWrite = blends && s.zWrite == true;
            if (_one)
            {
                t.SetInt("_AlphaMode", _mode == SurfaceMode.Opaque ? 0 : _mode == SurfaceMode.Cutout ? 1 : 2);
                t.SetInt("_TransparentWithZWrite", zWrite ? 1 : 0);
                // Only the back can't be drawn alone: both sides is what comes closest.
                t.SetInt("_DoubleSided", s.cull == CullMode.Back ? 0 : 1);
                if (s.cull == CullMode.Off) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_DoubleSided");
                else if (s.cull == CullMode.Front) Lost(F.SurfaceCull, nameof(SurfaceBlock.cull));
            }
            else
            {
                t.SetInt("_BlendMode", _mode == SurfaceMode.Opaque ? 0 : _mode == SurfaceMode.Cutout ? 1 : zWrite ? 3 : 2);
                t.SetInt("_CullMode", (int)s.cull);
                if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_CullMode");
            }
            if (zWrite) Kept(F.SurfaceTransparent, nameof(SurfaceBlock.zWrite), _one ? "_TransparentWithZWrite" : "_BlendMode");
            if (_mode == SurfaceMode.Cutout)
            {
                t.SetFloat("_Cutoff", s.cutoff ?? 0.5f);
                if (s.cutoff != null) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff");
            }
            else if (blends && s.cutoff > 0.004f) Lost(F.SurfaceCutout, nameof(SurfaceBlock.cutoff));

            // The queue the source has, even where the inspector would move it on the next edit.
            var range = MToonState.Offsets(_mode, zWrite, _one);
            int offset = s.queueOffset;
            _queue = MToonState.Queue(_mode, zWrite) + offset;
            if (_one) t.SetInt("_RenderQueueOffset", Mathf.Clamp(offset, range.x, range.y));
            if (offset < range.x || offset > range.y) Near(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), _one ? "_RenderQueueOffset" : null, "inspectorResets");
            else if (offset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), _one ? "_RenderQueueOffset" : null);

            LostIf(s.stencil != null && !s.stencil.IsDefault, F.SurfaceStencil);
            LostIf(s.dither, F.SurfaceDither);
            LostIf(s.backFace != null && s.cull != CullMode.Back, F.SurfaceBackFace);
            LostIf(!s.flipBackNormal && s.cull != CullMode.Back, F.SurfaceFlipBackNormal);
            LostIf(s.depthPrepass, F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.zTest != CompareFunction.LessEqual, F.None, nameof(SurfaceBlock.zTest));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, F.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, F.None, nameof(SurfaceBlock.colorMask));
            LostIf(!s.fog, F.None, nameof(SurfaceBlock.fog));
            if (s.casterBias != 0f) Add(Grade.Dropped, F.None, nameof(SurfaceBlock.casterBias), null, "unsupported", -1, "shadowBias");
        }

        // ── UV animation: scroll, then a turn around the middle, in turns per second ──

        void Motion()
        {
            var u = m.mainUv;
            LostIf(u.rotation != 0f, F.MainUvTiling, nameof(UvTransform.rotation));
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            string x = _one ? "_UvAnimScrollXSpeed" : "_UvAnimScrollX", y = _one ? "_UvAnimScrollYSpeed" : "_UvAnimScrollY", turn = _one ? "_UvAnimRotationSpeed" : "_UvAnimRotation";
            var mask = Live(m.uvMotionMask);
            float k = 1f;
            if (mask != null && mask.IsConstant) { k = mask.Constant; mask = null; }
            t.SetFloat(x, u.scroll.x * k); t.SetFloat(y, u.scroll.y * k); t.SetFloat(turn, u.rotationSpeed / 360f * k);
            if (!u.HasMotion) return;
            if (u.scroll != Vector2.zero) Kept(F.MainUvMotion, nameof(UvTransform.scroll), x);
            if (u.rotationSpeed != 0f)
            {
                bool still = u.tiling == Vector2.one && u.offset == Vector2.zero;
                if (u.pivot != new Vector2(0.5f, 0.5f) || u.order == UvOrder.RotateThenTile && !still) Near(F.MainUvMotion, nameof(UvTransform.rotationSpeed), turn, "uvChain");
                else Kept(F.MainUvMotion, nameof(UvTransform.rotationSpeed), turn);
            }
            if (mask != null) Channel(mask, _one ? "_UvAnimMaskTex" : "_UvAnimMaskTexture", _one ? 2 : 0, F.MainUvMotion, nameof(MaterialModel.uvMotionMask), null);
        }

        // ── Light ──

        void Light()
        {
            var l = m.lighting;
            if (_one)
            {
                t.SetFloat("_GiEqualization", Mathf.Clamp01(l.indirectFlatten));
                LostIf(l.monochrome > 0f, F.LightingMonochrome);
                LostIf(l.min != null || l.max != null, F.LightingMinMax);
            }
            else
            {
                t.SetFloat("_IndirectLightIntensity", 1f - Mathf.Clamp01(l.indirectFlatten));
                t.SetFloat("_LightColorAttenuation", Mathf.Clamp01(l.monochrome));
                if (l.monochrome > 0f) Near(F.LightingMonochrome, nameof(LightingBlock.monochrome), "_LightColorAttenuation", "grayFormula");
                LostIf(l.min != null, F.LightingMinMax, nameof(LightingBlock.min));
                // 0.x never gets brighter than the lit color.
                LostIf(l.max != null && l.max != 1f, F.LightingMinMax, nameof(LightingBlock.max));
            }
            if (l.indirectFlatten > 0f) Kept(F.LightingFlat, nameof(LightingBlock.indirectFlatten), _one ? "_GiEqualization" : "_IndirectLightIntensity");
            LostIf(l.direction != null, F.LightingDirection);
            LostIf(l.unlit > 0f && l.model != LightingModel.Unlit, F.LightingUnlit);
        }

        // ── Shadow ──

        void Shade()
        {
            var l = m.lighting; var shade = m.shade;
            // Shader defaults: 1.0 has a white shadow and 0.x a pink one.
            t.SetBaked(_shadeTex, null);
            t.SetColor("_ShadeColor", ColorValue.Black, 1f);
            if (!_one) { t.SetBaked("_ShadingGradeTexture", null); t.SetFloat("_ShadingGradeRate", 0f); t.SetFloat("_ReceiveShadowRate", 0f); t.SetBaked("_ReceiveShadowTexture", null); }

            bool toon = l.model == LightingModel.Toon && shade != null;
            var step = toon ? StepOf(shade) : null;
            float receive = toon ? step?.receiveShadow ?? 1f : l.receiveShadow;
            if (receive < 1f) Add(Grade.Dropped, F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), null, "alwaysReceives", -1);

            if (l.model == LightingModel.Unlit || l.model == LightingModel.Flat || toon && step == null)
            {
                // No border: the shadow side has the lit color.
                Border(0.5f, 0.55f, F.ShadeStep1, false);
                _shadeOfMain = ColorValue.White;
                if (l.model == LightingModel.Unlit) Near(F.LightingUnlit, null, null, "shadingClose");
                else if (l.model == LightingModel.Flat) Near(F.LightingFlat, null, null, "shadingClose");
                return;
            }
            if (!toon)
            {
                if (_options.Toggle(ConverterSettings.MToonShadowsToggle))
                {
                    Border(0.5f, 0.55f, F.LightingLambert, false);
                    _shadeOfMain = ColorValue.Gray(0.75f);
                    Near(F.LightingLambert, null, null, "shadingClose");
                }
                else
                {
                    // Keeps the look (q6 §10.1): Lambert from 0 to 1, a black shadow, the ambient light as it is.
                    Border(0.5f, 1f, F.LightingLambert, false);
                    if (_one) Kept(F.LightingLambert, null, "_ShadingToonyFactor"); else Near(F.LightingLambert, null, "_ShadeToony", "shadingClose");
                }
                return;
            }

            if (shade.ramp == null) for (int i = 1; i < shade.steps.Count; i++) Lost(i == 1 ? F.ShadeStep2 : F.ShadeStep3, null, -1, "tooMany");
            if (step.receiveShadow > 0f && shade.receiveMode != (_one ? ShadowReceiveMode.AfterBorder : ShadowReceiveMode.BeforeBorder))
                Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), null, "shadowReceive");
            LostIf(shade.border != null, F.ShadeBorderTint);
            LostIf(shade.sdf != null, F.ShadeSdf);
            LostIf(shade.flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            LostIf(shade.backfaceShadow > 0f, F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            LostIf(shade.environmentStrength > 0f, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            LostIf(Live(step.blurMap) != null, F.ShadeBorderMap, nameof(ShadeStep.blurMap));
            LostIf(step.normalStrength != 1f, F.ShadeStep1, nameof(ShadeStep.normalStrength));

            float min = step.min, max = step.max;
            if (step.curve == EdgeCurve.Smoothstep)
            {
                // The same middle; a line 1.266 times as narrow comes closest (q6 §10.2).
                float middle = (min + max) / 2f, half = (max - min) / 1.266f / 2f;
                min = middle - half; max = middle + half;
                Near(F.ShadeStep1, nameof(ShadeStep.curve), null, "softCurve");
            }
            float shift = BorderMap(step, shade.borderMapMode, ref min, ref max);
            Border(min, max, F.ShadeStep1, true, shift);
            ShadeColor(step, shade);
        }

        /// <summary>The step MToon gets: the first one, or the ramp as one step.</summary>
        ShadeStep StepOf(ToonShadeBlock shade)
        {
            var r = shade.ramp;
            if (r == null) return shade.steps.Count > 0 ? shade.steps[0] : null;
            var colors = r.samples != null && r.samples.Length > 0 ? r.samples : Row(Live(r.map)?.texture, r.row);
            if (colors == null) { Lost(F.ShadeRamp, code: "rampUnread"); return null; }
            var fit = RampMath.FindSteps(colors, 1);
            if (fit.steps.Count == 0) return null;
            var s = fit.steps[0];
            float width = r.range.y - r.range.x;
            s.min = r.range.x + s.min * width; s.max = r.range.x + s.max * width; s.receiveShadow = r.receiveShadow; s.source = ShadeSource.Albedo;
            Near(F.ShadeRamp, null, null, "rampSteps", -1).args = new[] { "1" };
            return s;
        }

        /// <summary>One line of a texture as the shader sees it; null when it can't be read.</summary>
        static Color[] Row(Texture map, float v)
        {
            if (map == null || !TextureStats.HasGpu) return null;
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, 0));
            var read = new Texture2D(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                using (GpuState.Keep())
                {
                    Graphics.Blit(map, rt, new Vector2(1f, 0f), new Vector2(0f, v));
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, RampMath.Width, 1), 0, 0, false);
                }
                return read.GetPixels();
            }
            finally { RenderTexture.ReleaseTemporary(rt); UnityEngine.Object.DestroyImmediate(read); }
        }

        /// <summary>The border in h (model.md §2.2). 1.0: T = 1 − (max − min), S = 1 − (min + max). 0.x: shift = 2·min − 1, toony = (1 − max)/(1 − min).
        /// Values outside the sliders stay, the shader takes them; only a toony of 1 would divide by 0.</summary>
        /// <param name="shift">Added to S of 1.0 by a texture that pushes the border.</param>
        void Border(float min, float max, F field, bool report, float shift = 0f)
        {
            bool clamped = false, outside;
            string property = _one ? "_ShadingToonyFactor" : "_ShadeToony";
            if (_one)
            {
                float toony = 1f - (max - min), s = 1f - (min + max) + shift;
                if (toony > 0.999f) { clamped = toony > 1.001f; toony = 0.999f; }
                t.SetFloat("_ShadingToonyFactor", toony); t.SetFloat("_ShadingShiftFactor", s);
                outside = toony < 0f || s < -1f || s > 1f;
            }
            else
            {
                float lo = 2f * min - 1f, hi = 2f * max - 1f;
                float toony = 1f - lo > 1e-4f ? (1f - hi) / (1f - lo) : 1f;
                t.SetFloat("_ShadeShift", lo); t.SetFloat("_ShadeToony", toony);
                outside = lo < -1f || lo > 1f || toony < 0f || toony > 1f;
            }
            if (!report) return;
            if (clamped) Near(field, nameof(ShadeStep.min), property, "clamped");
            else if (outside) Near(field, nameof(ShadeStep.min), property, "inspectorResets");
            else Kept(field, nameof(ShadeStep.min), property);
        }

        /// <summary>The texture that pushes the border. 1.0 adds it to N·L (_ShadingShiftTex.r × scale), 0.x multiplies h by lerp(1, _ShadingGradeTexture.r, rate). Returns what goes into S of 1.0.
        /// A number instead of a texture moves the border itself.</summary>
        float BorderMap(ShadeStep step, BorderMapMode from, ref float min, ref float max)
        {
            var map = Live(step.borderMap);
            if (map == null) return 0f;
            var to = _one ? BorderMapMode.AddToNdotL : BorderMapMode.MultiplyInput;
            string property = _one ? "_ShadingShiftTex" : "_ShadingGradeTexture";
            if (map.IsConstant)
            {
                float c = map.Constant;
                switch (from)
                {
                    case BorderMapMode.AddToNdotL: min -= c / 2f; max -= c / 2f; break;
                    case BorderMapMode.MultiplyInput when c > 1e-4f: min /= c; max /= c; break;
                    default: Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), null, "borderMapClose"); break;
                }
                return 0f;
            }
            if (!OnUv0(map)) { Lost(F.ShadeBorderMap, nameof(ShadeStep.borderMap), code: "uvSet"); return 0f; }
            bool single = map.SingleChannel >= 0 && map.times == null;
            if (from == to && single)
            {
                if (_one)
                {
                    // r × scale + offset: the offset only moves the border.
                    Channel(new ScalarInput { tex = map.tex, weights = map.weights, scale = map.scale }, property, 0, F.ShadeBorderMap, nameof(ShadeStep.borderMap), k => t.SetFloat("_ShadingShiftTexScale", k));
                    return map.offset;
                }
                if (map.scale >= 0f && map.scale <= 1f && Mathf.Abs(map.scale + map.offset - 1f) < 1e-4f)
                {
                    t.SetFloat("_ShadingGradeRate", map.scale);
                    Channel(ScalarInput.From(map.tex, map.SingleChannel), property, 0, F.ShadeBorderMap, nameof(ShadeStep.borderMap), null);
                    return 0f;
                }
            }
            if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, F.ShadeBorderMap, nameof(ShadeStep.borderMap)); return 0f; }
            // q12 B24: the recipe gives the value for a multiplier of −2 (1.0), or the multiplier itself (0.x).
            if (_one) t.SetFloat("_ShadingShiftTexScale", -2f); else t.SetFloat("_ShadingGradeRate", 1f);
            if (from != to) Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), property, "borderMapClose");
            Bake(BakeJobs.BorderMap(step, from, to, _uv, _uvMatrix), property, BakeKinds.Shadow, F.ShadeBorderMap, -1, ColorWriteMask.Red, null);
            return 0f;
        }

        /// <summary>_ShadeTex × _ShadeColor is a color of its own (Map). Albedo is the main texture again; anything else is baked, or comes close with numbers.</summary>
        void ShadeColor(ShadeStep step, ToonShadeBlock shade)
        {
            var strength = Live(shade.strength);
            var total = strength == null ? step.strength == 1f ? null : ScalarInput.Const(step.strength) : step.strength == 1f ? strength : new ScalarInput { scale = step.strength, times = strength };
            float a = total == null ? 1f : total.IsConstant ? total.Constant : Middle(total);
            bool constant = total == null || total.IsConstant;
            var map = Live(step.map);
            bool weighted = step.mapAlphaIsWeight && Holes(map);
            var field = step.source == ShadeSource.Map ? F.ShadeColorMap : F.ShadeColorAlbedo;

            // What comes closest with numbers; it stays when there is nothing better.
            var color = step.color;
            switch (step.source)
            {
                case ShadeSource.Map when map != null && Fits(map):
                    t.SetTexture(_shadeTex, map);
                    t.SetColor("_ShadeColor", color, 1f);
                    break;
                case ShadeSource.Map:
                    t.SetColor("_ShadeColor", color * Average(map), 1f);
                    break;
                default:
                    _shadeOfMain = ColorValue.Lerp(ColorValue.White, step.source == ShadeSource.AlbedoTimesMap ? color * Average(map) : color, a);
                    break;
            }

            bool exact = constant && shade.selfTint == 0f && (step.source == ShadeSource.Albedo
                || step.source == ShadeSource.AlbedoTimesMap && map == null
                || step.source == ShadeSource.Map && a == 1f && (map == null || !weighted && Fits(map)));
            if (exact) { Kept(field, nameof(ShadeStep.color), "_ShadeColor"); return; }
            LostIf(shade.selfTint > 0f && !_options.CanBake(BakeKinds.Shadow), F.ShadeStep1, nameof(ToonShadeBlock.selfTint));
            if (!OnUv0(total) || map != null && map.uv != UvSource.Uv0) { Near(field, nameof(ShadeStep.map), _shadeTex, "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, total != null && !constant ? F.ShadeStrengthMask : field, nameof(ShadeStep.map), _shadeTex, grade: Grade.Approx); return; }

            var entry = Add(Grade.Baked, total != null && !constant ? F.ShadeStrengthMask : field, nameof(ShadeStep.map), _shadeTex, null, -1);
            var fallback = _shadeOfMain;
            _shadeOfMain = null;
            Bake(BakeJobs.ShadeColor(m.baseColor, new[] { step }, total, shade.selfTint, ShadeSource.Map, _uv, _uvMatrix), _shadeTex, BakeKinds.Shadow, field, -1, Rgb, (target, h) =>
            {
                if (h.Error != null)
                {
                    Failed(entry, h, Grade.Approx);
                    if (fallback is ColorValue ratio) { target.SetBaked(_shadeTex, target.GetTexture("_MainTex", TexRole.Color, UvBase.Raw, false)?.texture); target.SetColor("_ShadeColor", ratio * target.GetColor("_Color", ColorValue.White, out _), 1f); }
                    return;
                }
                var k = Rest(h);
                target.SetBaked(_shadeTex, h.IsConstant ? null : h.Texture);
                target.SetColor("_ShadeColor", new ColorValue(k.x, k.y, k.z), 1f);
            });
        }

        // ── MatCap and rim ──

        void Effects()
        {
            MatcapBlock c = null; int ci = -1;
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                var x = m.matcaps[i];
                if (Live(x.map) == null) continue;
                if (x.blend != BlendKind.Add) Lost(F.MatcapBlend, nameof(MatcapBlock.blend), i);
                else if (c != null) Lost(F.Matcap, null, i, "tooMany");
                else { c = x; ci = i; }
            }
            RimBlock r = null; int ri = -1;
            for (int i = 0; i < m.rims.Count; i++)
            {
                var x = m.rims[i];
                if (x.blend == BlendKind.Multiply) Lost(F.RimShade, null, i);
                else if (x.blend != BlendKind.Add) Lost(F.Rim, nameof(RimBlock.blend), i);
                else if (r != null) Lost(F.Rim, null, i, "tooMany");
                else { r = x; ri = i; }
            }

            if (_one) { t.SetColor("_MatcapColor", ColorValue.Black, 1f); t.SetBaked("_MatcapTex", null); }
            else t.SetBaked("_SphereAdd", null);
            t.SetColor("_RimColor", ColorValue.Black, 1f);
            t.SetBaked(_one ? "_RimTex" : "_RimTexture", null);
            if (c != null) Matcap(c, ci);
            if (r != null) Rim(r, ri);

            // 1.0: the MatCap is part of the rim; both share _RimLightingMix and _RimTex.
            float mix = r?.lit ?? (_one ? c?.lit : null) ?? (_one ? 1f : 0f);
            t.SetFloat("_RimLightingMix", Mathf.Clamp01(mix));
            if (r != null && r.lit < 1f) Kept(F.RimUnlit, nameof(RimBlock.lit), "_RimLightingMix", ri);
            if (_one && c != null)
            {
                if (r != null && Mathf.Abs(r.lit - c.lit) > 1e-3f) Near(F.Matcap, nameof(MatcapBlock.lit), "_RimLightingMix", "sharedStrength", ci);
                else if (c.lit < 1f) Kept(F.MatcapUnlit, nameof(MatcapBlock.lit), "_RimLightingMix", ci);
            }
            Multipliers(r, ri, c, ci);
        }

        void Matcap(MatcapBlock c, int i)
        {
            var map = Live(c.map);
            bool alpha = c.useMapAlpha && Holes(map), plain = !alpha && c.map.transform.IsIdentity && c.blurMip <= 0f;
            string property = _one ? "_MatcapTex" : "_SphereAdd";
            var color = c.color * c.strength;
            var mask = Live(c.mask);
            if (_one && mask != null && mask.IsConstant) { color *= mask.Constant; mask = null; }
            bool white = Mathf.Abs(color.r - 1f) < 1e-3f && Mathf.Abs(color.g - 1f) < 1e-3f && Mathf.Abs(color.b - 1f) < 1e-3f;

            // 0.x has no color: it has to be in the texture.
            if (plain && (_one || white))
            {
                t.SetTexture(property, map);
                if (_one) t.SetColor("_MatcapColor", color, 1f);
                Kept(F.Matcap, nameof(MatcapBlock.map), property, i);
            }
            else if (_options.CanBake(BakeKinds.MatCap))
            {
                if (_one) t.SetColor("_MatcapColor", alpha ? c.color : color, 1f);
                var entry = Add(Grade.Baked, F.Matcap, nameof(MatcapBlock.map), property, null, i);
                var mode = alpha || !_one ? MatcapBake.AlphaIntoRgb : MatcapBake.Plain;
                Bake(BakeJobs.Matcap(c, mode, !_one, Matrix4x4.identity), property, BakeKinds.MatCap, F.Matcap, i, Rgb, (target, h) =>
                {
                    if (h.Error != null) { Failed(entry, h); return; }
                    target.SetBaked(property, h.IsConstant ? null : h.Texture);
                    var k = Rest(h);
                    if (_one) target.SetColor("_MatcapColor", (mode == MatcapBake.AlphaIntoRgb ? c.color : color) * new ColorValue(k.x, k.y, k.z), 1f);
                    else if (k.x > 1.001f || k.y > 1.001f || k.z > 1.001f) { entry.grade = Grade.Approx; entry.code = "clamped"; }
                });
            }
            else
            {
                t.SetTexture(property, map);
                if (_one) t.SetColor("_MatcapColor", color, 1f);
                Off(BakeKinds.MatCap, F.Matcap, nameof(MatcapBlock.map), property, i, Grade.Approx);
            }

            if (c.up != (_one ? MatcapUp.World : MatcapUp.Camera) || c.perspective) Near(F.Matcap, nameof(MatcapBlock.up), null, "matcapView", i);
            if (c.order == LightOrder.BeforeLighting) Near(F.MatcapBefore, nameof(MatcapBlock.order), null, "afterLight", i);
            if (!_one && c.lit > 0f) Lost(F.MatcapUnlit, nameof(MatcapBlock.lit), i);
            if (!_one && mask != null) Lost(F.MatcapMask, nameof(MatcapBlock.mask), i);
            LostIf(c.albedoTint > 0f, F.Matcap, nameof(MatcapBlock.albedoTint), i);
            LostIf(c.shadowMask > 0f, F.Matcap, nameof(MatcapBlock.shadowMask), i);
            LostIf(c.customNormal != null, F.MatcapCustomNormal, null, i);
            LostIf(c.normalStrength != 1f, F.Matcap, nameof(MatcapBlock.normalStrength), i);
            LostIf(c.uv1Blend != Vector2.zero, F.Matcap, nameof(MatcapBlock.uv1Blend), i);
            LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), i);
        }

        void Rim(RimBlock r, int i)
        {
            var color = r.color * r.strength;
            var mask = Live(r.mask);
            if (mask != null && mask.IsConstant) color *= mask.Constant;
            t.SetColor("_RimColor", color, 1f);
            Kept(F.Rim, nameof(RimBlock.color), "_RimColor", i);

            float power = r.power, lift = r.lift;
            if (r.min != 0f || r.max != 1f)
            {
                FitRim(r, out power, out lift);
                Near(F.RimEdge, nameof(RimBlock.min), "_RimLift", "rimLift", i);
            }
            else if (r.lift > 0f) Kept(F.RimEdge, nameof(RimBlock.lift), "_RimLift", i);
            float p = Mathf.Clamp(power, 0f, 100f);
            t.SetFloat("_RimFresnelPower", p); t.SetFloat("_RimLift", Mathf.Clamp01(lift));
            if (p != power) Near(F.Rim, nameof(RimBlock.power), "_RimFresnelPower", "clamped", i); else Kept(F.Rim, nameof(RimBlock.power), "_RimFresnelPower", i);

            if (r.order == LightOrder.BeforeLighting) Near(F.Rim, nameof(RimBlock.order), null, "afterLight", i);
            LostIf(r.shadowMask > 0f, F.Rim, nameof(RimBlock.shadowMask), i);
            LostIf(r.albedoTint > 0f, F.Rim, nameof(RimBlock.albedoTint), i);
            LostIf(r.normalStrength != 1f, F.Rim, nameof(RimBlock.normalStrength), i);
            LostIf(r.faces != FaceSide.Both, F.Rim, nameof(RimBlock.faces), i);
            LostIf(r.direction != null, F.RimDirection, null, i);
        }

        /// <summary>pow(sat(v + lift), power) that comes closest to the source's rim with its border (model.md §2.6, V1 §7.3). Tried out, as there is no formula.</summary>
        internal static void FitRim(RimBlock r, out float power, out float lift)
        {
            const int count = 64;
            bool smooth = r.curve == EdgeCurve.Smoothstep;
            float Edge(float v) { float x = r.max > r.min ? Mathf.Clamp01((v - r.min) / (r.max - r.min)) : v >= r.min ? 1f : 0f; return smooth ? x * x * (3f - 2f * x) : x; }
            var want = new float[count];
            for (int i = 0; i < count; i++) want[i] = Edge(Mathf.Pow(Mathf.Clamp01((i + 0.5f) / count + r.lift), r.power));
            float Error(float logPower, float l)
            {
                if (logPower < -6.9f || logPower > 4.6f || l < 0f || l > 1f) return float.MaxValue;
                float sum = 0f, k = Mathf.Exp(logPower);
                for (int i = 0; i < count; i++) { float d = Mathf.Pow(Mathf.Clamp01((i + 0.5f) / count + l), k) - want[i]; sum += d * d; }
                return sum;
            }
            float bestP = Mathf.Log(Mathf.Max(r.power, 1e-3f)), bestL = 0f, least = float.MaxValue;
            foreach (float scale in new[] { 1f, 2f, 0.5f, 4f })
                foreach (float start in new[] { 0f, 0.2f, 0.5f })
                {
                    float p = Mathf.Clamp(Mathf.Log(Mathf.Max(r.power * scale, 1e-3f)), -6.8f, 4.5f), l = start, now = Error(p, l);
                    float stepP = 0.5f, stepL = 0.1f;
                    while (stepP > 1e-3f)
                    {
                        bool better = false;
                        foreach (var (dp, dl) in new[] { (stepP, 0f), (-stepP, 0f), (0f, stepL), (0f, -stepL) })
                        {
                            float next = Error(p + dp, l + dl);
                            if (next < now) { now = next; p += dp; l += dl; better = true; break; }
                        }
                        if (!better) { stepP *= 0.5f; stepL *= 0.5f; }
                    }
                    if (now < least) { least = now; bestP = p; bestL = l; }
                }
            power = Mathf.Exp(bestP); lift = bestL;
        }

        /// <summary>The texture the rim is multiplied by: its color texture times its mask. In 1.0 the MatCap is masked by the same one.</summary>
        void Multipliers(RimBlock r, int ri, MatcapBlock c, int ci)
        {
            string property = _one ? "_RimTex" : "_RimTexture";
            var rimMap = Live(r?.map); var rimMask = Live(r?.mask); var capMask = _one ? Live(c?.mask) : null;
            if (rimMask != null && rimMask.IsConstant) rimMask = null;
            if (capMask != null && capMask.IsConstant) capMask = null;
            if (rimMap != null || rimMask != null)
            {
                Multiplier(rimMap, rimMask, property, rimMap != null ? F.Rim : F.RimMask, rimMap != null ? nameof(RimBlock.map) : nameof(RimBlock.mask), ri);
                // The MatCap read from MToon 1.0 has the same one.
                var alone = rimMask == null ? rimMap?.texture : rimMap == null && rimMask.mode == MaskMode.Rgb ? rimMask.tex?.texture : null;
                bool same = capMask != null && alone != null && capMask.tex?.texture == alone && capMask.mode == MaskMode.Rgb;
                if (_one && c != null && !same) Near(F.MatcapMask, nameof(MatcapBlock.mask), property, "sharedMask", ci);
            }
            else if (capMask != null)
            {
                Multiplier(null, capMask, property, F.MatcapMask, nameof(MatcapBlock.mask), ci);
                if (r != null) Near(F.Rim, nameof(RimBlock.mask), property, "sharedMask", ri);
            }
        }

        void Multiplier(TexInput map, ScalarInput mask, string property, F field, string member, int index)
        {
            if (mask == null && Fits(map)) { t.SetTexture(property, map); Kept(field, member, property, index); return; }
            if (map == null && mask.mode == MaskMode.Rgb && mask.scale == 1f && mask.offset == 0f && mask.times == null && Fits(mask.tex)) { t.SetTexture(property, mask.tex); Kept(field, member, property, index); return; }
            if (!OnUv0(mask) || map != null && map.uv != UvSource.Uv0) { Lost(field, member, index, "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Masks))
            {
                // Without the mask the texture is still the better half.
                if (map != null && Fits(map)) t.SetTexture(property, map);
                Off(BakeKinds.Masks, field, member, property, index, map != null && Fits(map) ? Grade.Approx : Grade.Dropped);
                return;
            }
            var job = map == null && mask.mode == MaskMode.Weighted ? BakeJobs.Pack(mask, mask, mask, null, _uv, _uvMatrix)
                : BakeJobs.BaseStack(new BaseStackInput { baseColor = new BaseBlock { map = map ?? mask.tex, ignoreMapAlpha = true }, includeColor = false, occlusion = map != null ? mask : null }, _uv, _uvMatrix);
            Bake(job, property, BakeKinds.Masks, field, index, Rgb, null);
        }

        // ── Outline ──

        void Outline()
        {
            var o = m.outline;
            if (o == null || o.width <= 0f) { t.SetInt("_OutlineWidthMode", 0); if (_one) t.SetFloat("_OutlineWidth", 0f); return; }
            bool screen = o.space == OutlineSpace.Screen;
            t.SetInt("_OutlineWidthMode", screen ? 2 : 1);
            var mask = Live(o.mask);
            float k = 1f;
            if (mask != null && mask.IsConstant) { k = mask.Constant; mask = null; }
            // 1.0: meters, and a share of the screen height. 0.x: centimeters, and 1/200 of the screen height.
            float width = _one ? o.width * k : screen ? o.width * k / 0.005f : o.width * k * 100f;
            t.SetFloat("_OutlineWidth", width);
            Kept(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            if (o.space == OutlineSpace.Object) Near(F.Outline, nameof(OutlineBlock.space), "_OutlineWidthMode", "outlineNoScale");
            else if (screen && _one) Kept(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineWidthMode");
            else if (screen) Near(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineScaledMaxDistance", "outlineNear");
            if (!_one) t.SetFloat("_OutlineScaledMaxDistance", 1f);
            if (mask != null) Channel(mask, _one ? "_OutlineWidthTex" : "_OutlineWidthTexture", _one ? 1 : 0, F.OutlineMask, nameof(OutlineBlock.mask), v => t.SetFloat("_OutlineWidth", width * v));

            var color = o.color;
            if (Live(o.map) != null) { color *= Average(o.map); Near(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineColor", "average"); }
            LostIf(o.adjust != null && Live(o.map) != null, F.OutlineMap, nameof(OutlineBlock.adjust));
            t.SetColor("_OutlineColor", color, 1f);
            Kept(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");

            // color × lerp(1, lit surface, mix): the main color and the light come in together. Without both, the fixed color is closer (V1 §7.3).
            float mix = Mathf.Clamp01(Mathf.Min(o.lit, o.albedoTint));
            t.SetFloat("_OutlineLightingMix", mix);
            if (!_one) t.SetInt("_OutlineColorMode", mix > 0f ? 1 : 0);
            string mixProperty = _one ? "_OutlineLightingMix" : "_OutlineColorMode";
            if (Mathf.Abs(o.lit - o.albedoTint) > 1e-3f) Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), mixProperty, "outlineTint");
            else if (mix < 1f) Kept(F.OutlineUnlit, nameof(OutlineBlock.lit), mixProperty);
            else Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), mixProperty);

            LostIf(o.vertexWidth != VertexChannel.None || o.vertexNormal, F.OutlineVertexColor);
            if (o.nearFade > 0f) Near(F.Outline, nameof(OutlineBlock.nearFade), null, "outlineNear");
            LostIf(o.depthOffset != 0f, F.OutlineDepthOffset);
            LostIf(o.highlight != null, F.Outline, nameof(OutlineBlock.highlight));
            LostIf(o.stencil != null && !o.stencil.IsDefault, F.SurfaceStencil, nameof(OutlineBlock.stencil));
            if (_urp) _result.report.Add(MToonState.OutlineFeature());
        }

        // ── What MToon does not have ──

        void Rest()
        {
            var b = m.baseColor;
            LostIf(b.vertexColor > 0f || b.vertexAlpha > 0f, F.BaseVertexColor);
            LostIf(m.normal?.second != null, F.NormalSecond);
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
            LostIf(m.extra.lightVolumes == true, F.None, nameof(ExtraBlock.lightVolumes));
            LostIf(m.extra.ltcgi == true, F.None, nameof(ExtraBlock.ltcgi));
            if (m.extra.vrcFallback != null) { t.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, null, "VRCFallback"); }
            // The inspector of 0.x puts the main texture into an empty shadow texture.
            if (!_one && _shadeOfMain == null && Live(m.baseColor.map) != null && t.GetTexture(_shadeTex, TexRole.Color, UvBase.Raw, false)?.texture == null
                && !t.GetColor("_ShadeColor", ColorValue.Black, out _).IsBlack && !_result.bakes.Exists(x => x.targetProperty == _shadeTex))
                Warn("inspectorResets", _shadeTex);
        }
    }
}
