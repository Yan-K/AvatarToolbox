using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → PotaToon (q8 §B9). Every texture starts from the raw UV: some have an ST and a UV set of their own, the others have neither and are baked when the source moves them.
    /// What PotaToon has on by default and the source does not (midtone, outline, the bump strength) is written off. The render state is set in finish, the way the inspector would (PotaToonState).</summary>
    internal sealed partial class PotaToonWriter
    {
        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;

        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly PotaKind _kind;
        readonly bool _face;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly SurfaceMode _mode;                                // Opaque, Cutout or a blend
        readonly UvTransform _uv;                                  // the ST of _MainTex
        readonly Matrix4x4 _uvMatrix;
        readonly Dictionary<string, UvSource> _uvSets = new Dictionary<string, UvSource>();   // what each UV property was set to
        UvSource _baseUv = UvSource.Uv0;                           // _BaseMapUV: also that of the shadow textures
        int _surface;                                              // _SurfaceType
        int _queue = -1;                                           // the queue to keep; −1 = automatic
        bool _unlit;                                               // the main texture also goes into the emission (q8 §B9, Unlit)
        bool _outlineLost;                                         // a transparent outline only shows with OIT

        public PotaToonWriter(MaterialModel model, IMaterialAccess target, PotaKind kind, bool face, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _kind = kind; _face = face; _options = options; _result = result;
            _mode = UnityWriter.ModeOf(model);
            _uv = new UvTransform { tiling = model.mainUv.tiling, offset = model.mainUv.offset };
            _uvMatrix = BakeJobs.Matrix(_uv);
        }

        bool Simple => _kind == PotaKind.Simple;
        bool Toon => _kind == PotaKind.Toon || _kind == PotaKind.Simple;
        bool Blends => _surface >= (Simple || _kind == PotaKind.Fur ? 3 : 2);

        public void Write()
        {
            switch (_kind)
            {
                case PotaKind.Toon: t.SetInt("_ToonType", _face ? 1 : 0); t.SetInt("_PotaToonShaderMode", 0); break;
                case PotaKind.Simple: t.SetInt("_ToonType", 0); t.SetInt("_PotaToonShaderMode", 1); break;
                case PotaKind.Eye: t.SetInt("_ToonType", 2); break;
                case PotaKind.Gem: t.SetInt("_ToonType", 3); break;
            }
            _unlit = Toon && (m.lighting.model == LightingModel.Unlit || m.lighting.unlit >= 0.999f);
            if (_kind == PotaKind.Fur) FurSurface(); else Surface();
            Base();
            switch (_kind)
            {
                case PotaKind.Eye: Alpha(); EyeLight(); break;
                case PotaKind.Gem: Alpha(); Normal(); GemBody(); Rim(); Matcaps(4); Glitter(); break;
                case PotaKind.Fur: Shade(); Rim(); FurBody(); break;
                default:
                    Alpha(); Normal(); Shade(); Specular(); Rim(); Matcaps(Simple ? 2 : 8); Emission(); Outline();
                    if (!Simple) { Glitter(); Hair(); }
                    break;
            }
            Rest();
            // The component the conversion adds itself is no reminder.
            if (_options.Toggle(ConverterSettings.PotaRemindersToggle))
                _result.report.AddRange(PotaToonScene.Reminders(_kind, _outlineLost, Blends).Where(e => e.code != "potaCharacter" || !_options.Toggle(ConverterSettings.PotaComponentToggle)));
            _result.finish = Finish;
        }

        void Finish(IMaterialAccess target)
        {
            if (_unlit) Unlit(target);
            if (_opaqueBase) target.SetColor("_BaseColor", target.GetColor("_BaseColor", ColorValue.White, out _), 1f);
            PotaToonState.Apply(target, _kind, _queue);
            if (Toon)
            {
                // The passes the user switches: a surface that casts no shadow casts no character shadow either.
                target.SetPass("ShadowCaster", m.surface.castShadow);
                target.SetPass("CharacterDepth", m.surface.castShadow);
            }
            if (_kind == PotaKind.Fur) foreach (string pass in new[] { "ShadowCaster", "DepthOnly", "DepthNormals", "CharacterDepth", "PotaToonCharacterMask" }) target.SetPass(pass, true);
            if (target.Material != null && (Toon || _kind == PotaKind.Gem))
            {
                bool emits = Toon && !target.GetColor("_EmissionColor", ColorValue.Black, out _).IsBlack;
                // 1 is realtime emission, which has another name in each version.
                var gi = emits ? (m.emissions.Count > 0 ? m.emissions[0].gi : (MaterialGlobalIlluminationFlags)1) & ~MaterialGlobalIlluminationFlags.EmissiveIsBlack : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                target.Material.globalIlluminationFlags = gi;
            }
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

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        static bool Axis(Matrix4x4 a) => Mathf.Abs(a.m01) < 1e-5f && Mathf.Abs(a.m10) < 1e-5f;

        static ColorValue Average(TexInput tex)
        {
            if (tex?.texture == null) return ColorValue.White;
            var c = TextureStats.Average(tex.texture);
            return new ColorValue(c.r, c.g, c.b);
        }

        /// <summary>Has something in its alpha channel.</summary>
        static bool Holes(TexInput tex) => tex?.texture != null && ImportedAs.HasAlpha(tex.texture) && !(BakeDecision.Look.At(tex.texture).Constant(3) is float a && a > 0.998f);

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

        /// <summary>The UV set of one of uv0–3 can be read through this property (null = that of the main texture). Several slots can share one property: then they have to agree.</summary>
        bool UvFits(UvSource uv, string property)
        {
            if (uv > UvSource.Uv3) return false;
            if (Simple || property == null) return uv == (Simple ? UvSource.Uv0 : _baseUv);
            return !_uvSets.TryGetValue(property, out var set) || set == uv;
        }

        void UseUv(UvSource uv, string property)
        {
            if (property == null || Simple || !t.Has(property)) return;
            _uvSets[property] = uv;
            t.SetInt(property, (int)uv);
        }

        static UvSource UvOf(ScalarInput v) => v?.tex != null ? v.tex.uv : v?.times != null ? UvOf(v.times) : UvSource.Uv0;

        static bool OneUv(ScalarInput v, UvSource uv) => v == null || (v.tex == null || v.tex.uv == uv) && OneUv(v.times, uv);

        /// <summary>Puts a texture into a slot as it is, with its UV set and its ST when the slot has one. False = it has to be baked first.</summary>
        bool Put(TexInput tex, string property, bool st, string uvProperty)
        {
            if (tex?.texture == null || tex.slice >= 0 || tex.transform.HasMotion || !UvFits(tex.uv, uvProperty)) return false;
            var matrix = BakeJobs.UvMatrix(tex, _uv);
            if (st ? !Axis(matrix) : !Same(matrix, Matrix4x4.identity)) return false;
            if (st) t.SetTiling(property, new Vector2(matrix.m00, matrix.m11), new Vector2(matrix.m02, matrix.m12));
            t.SetTexture(property, tex);
            UseUv(tex.uv, uvProperty);
            return true;
        }

        /// <summary>The space a baked texture is made in: that of the main texture where the slot has an ST, the raw UV where it has none.</summary>
        Matrix4x4 OutUv(string property, bool st, UvSource uv, string uvProperty)
        {
            UseUv(uv, uvProperty);
            if (!st) return Matrix4x4.identity;
            t.SetTiling(property, _uv.tiling, _uv.offset);
            return _uvMatrix;
        }

        void Bake(BakeJob job, string property, BakeKinds kind, F field, int index, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply) =>
            _result.bakes.Add(new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads } });

        /// <summary>A number into a mask slot. scale gets the multiplier the slot's own property has to take; null = it has none. False = nothing was written, the report says why.</summary>
        /// <param name="channel">The property that picks the channel; null = the slot reads only <paramref name="fixedChannel"/>.</param>
        bool Mask(ScalarInput v, string property, bool st, string uvProperty, string channel, int fixedChannel, F field, string member, int index = -1, Action<float> scale = null)
        {
            v = Live(v);
            if (v == null) return false;
            bool single = v.SingleChannel >= 0 && v.offset == 0f && (v.times == null || v.times.IsConstant) && v.tex != null;
            float k = single ? v.scale * (v.times?.Constant ?? 1f) : 1f;
            if (single && (k == 1f || scale != null) && (channel != null || v.SingleChannel == fixedChannel) && Put(v.tex, property, st, uvProperty))
            {
                if (channel != null) t.SetInt(channel, v.SingleChannel);
                scale?.Invoke(k);
                Kept(field, member, property, index);
                return true;
            }
            var uv = UvOf(v);
            if (!OneUv(v, uv) || !UvFits(uv, uvProperty)) { Lost(field, member, index, "uvSet"); return false; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, field, member, property, index); return false; }
            int to = channel != null ? 0 : fixedChannel;
            var packed = single && scale != null ? ScalarInput.From(v.tex, v.SingleChannel) : v;
            if (single && scale != null) scale(k);
            if (channel != null) t.SetInt(channel, to);
            var c = new ScalarInput[4]; c[to] = packed;
            Bake(BakeJobs.Pack(c[0], c[1], c[2], c[3], _uv, OutUv(property, st, uv, uvProperty)), property, BakeKinds.Masks, field, index, Only(to), null);
            return true;
        }

        /// <summary>A color texture into a slot; baked with its color left out when it can't go as it is. False = nothing was written.</summary>
        bool ColorMap(TexInput tex, string property, bool st, string uvProperty, F field, string member, int index = -1)
        {
            tex = Live(tex);
            if (tex == null) return false;
            if (Put(tex, property, st, uvProperty)) { Kept(field, member, property, index); return true; }
            if (!UvFits(tex.uv, uvProperty)) { Lost(field, member, index, "uvSet"); return false; }
            if (!_options.CanBake(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, field, member, property, index); return false; }
            var job = BakeJobs.BaseStack(new BaseStackInput { baseColor = new BaseBlock { map = tex, ignoreMapAlpha = true }, includeColor = false }, _uv, OutUv(property, st, tex.uv, uvProperty));
            Bake(job, property, BakeKinds.MainColor, field, index, Rgb, null);
            Add(Grade.Baked, field, member, property, null, index);
            return true;
        }

        // ── Surface ──

        /// <summary>_SurfaceType 0 Opaque, 1 Cutout, 2 Refraction, 3 Transparent; _Blend 0 Alpha, 1 Premultiply, 2 Additive, 3 Multiply, 4 Custom (q8 §B2). Refraction mixes the background itself.</summary>
        void Surface()
        {
            var s = m.surface;
            bool refraction = m.refraction != null && (_kind == PotaKind.Toon || _kind == PotaKind.Gem);
            int blend = 0;
            switch (_mode)
            {
                case SurfaceMode.Opaque: _surface = 0; break;
                case SurfaceMode.Cutout: _surface = 1; break;
                case SurfaceMode.PremultipliedTexture: _surface = 3; blend = 1; break;
                case SurfaceMode.Additive:
                case SurfaceMode.SoftAdditive:
                    _surface = 3; blend = 2;
                    if (_mode == SurfaceMode.SoftAdditive) Near(F.SurfaceAdditive, nameof(SurfaceBlock.mode), "_Blend", "blendClose");
                    else if (Blending.IgnoresAlpha(s)) Blending.Settle(m);
                    break;
                case SurfaceMode.Multiply:
                case SurfaceMode.Multiply2x:
                    _surface = 3; blend = 3;
                    if (_mode == SurfaceMode.Multiply2x || !Blending.IgnoresAlpha(s)) Near(F.SurfaceMultiply, nameof(SurfaceBlock.mode), "_Blend", "blendClose");
                    break;
                case SurfaceMode.Custom: _surface = 3; blend = 4; break;
                default: _surface = 3; break;
            }
            if (_kind == PotaKind.Gem || refraction) { _surface = 2; blend = 4; }
            t.SetInt("_SurfaceType", _surface);
            t.SetInt("_Blend", blend);
            if (_surface == 2 && blend == 4)
            {
                // The shader mixes the background in by alpha; blending again would add it twice (q8 §B0 13).
                t.SetInt("_SrcBlend", (int)BlendMode.One); t.SetInt("_DstBlend", (int)BlendMode.Zero); t.SetInt("_SrcBlendAlpha", (int)BlendMode.One); t.SetInt("_DstBlendAlpha", (int)BlendMode.OneMinusSrcAlpha);
                t.SetInt("_DisableOIT", 1);
            }
            else if (blend == 4)
            {
                t.SetInt("_SrcBlend", (int)s.srcColor); t.SetInt("_DstBlend", (int)s.dstColor); t.SetInt("_SrcBlendAlpha", (int)s.srcAlpha); t.SetInt("_DstBlendAlpha", (int)s.dstAlpha);
                Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Blend");
            }
            if (_mode != SurfaceMode.Opaque && _mode != SurfaceMode.Cutout) Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SurfaceType");
            if (s.colorOp != BlendOp.Add || s.alphaOp != BlendOp.Add) Lost(F.SurfaceTransparent, nameof(SurfaceBlock.colorOp));
            if (m.refraction != null && !refraction) Lost(F.Refraction);
            if (refraction && _kind == PotaKind.Toon) Refraction();

            // From Refraction on, the cutoff of the surface counts as 0; the shadow still takes it.
            if (_surface == 1) { t.SetFloat("_Cutoff", s.cutoff ?? 0.5f); if (s.cutoff != null) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); Kept(F.SurfaceCutout, nameof(SurfaceBlock.mode), "_SurfaceType"); }
            else if (Blends)
            {
                t.SetFloat("_Cutoff", Mathf.Clamp01(s.shadowCutoff ?? s.cutoff ?? 0.5f));
                if (s.cutoff > 0.004f) Lost(F.SurfaceCutout, nameof(SurfaceBlock.cutoff));
            }
            int zWrite = _surface < 2 ? 1 : s.zWrite == true ? 1 : 0;
            t.SetInt("_ZWriteMode", zWrite);
            if (_surface >= 2 && zWrite == 1) Kept(F.SurfaceTransparent, nameof(SurfaceBlock.zWrite), "_ZWriteMode");
            t.SetInt("_Cull", (int)s.cull);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            // PotaToon does not turn the normal of back faces; Gem does.
            if (s.cull != CullMode.Back && s.flipBackNormal != (_kind == PotaKind.Gem)) Near(F.SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), null, "normalBlend");
            t.SetInt("_ZTest", (int)s.zTest);
            if (s.zTest != CompareFunction.LessEqual) Kept(F.None, nameof(SurfaceBlock.zTest), "_ZTest");
            Stencil(s.stencil);
            Queue(s.queueOffset, PotaToonState.Range(_surface), PotaToonState.AutoQueue(_surface));
            CommonLoss(s);
        }

        /// <summary>The screen UV moves by the view direction along the object's axes, at most 0.01 (q8 §B3); not by the normal.</summary>
        void Refraction()
        {
            var r = m.refraction;
            float weight = r.strength / 0.01f;
            t.SetFloat("_RefractionWeight", Mathf.Clamp(weight, -1f, 1f));
            t.SetFloat("_RefractionBlurStep", Mathf.Clamp(r.blur * 10f, 0f, 10f));
            Near(F.Refraction, nameof(RefractionBlock.strength), "_RefractionWeight", weight < -1f || weight > 1f ? "clamped" : "refractionClose");
            LostIf(!r.color.Equals(ColorValue.White), F.Refraction, nameof(RefractionBlock.color));
        }

        void Stencil(StencilBlock st)
        {
            if (st == null || st.IsDefault) return;
            t.SetFloat("_StencilRef", st.reference); t.SetFloat("_StencilComp", (float)st.compare);
            t.SetFloat("_StencilPass", (float)st.pass); t.SetFloat("_StencilFail", (float)st.fail); t.SetFloat("_StencilZFail", (float)st.zFail);
            if (st.readMask != 255 || st.writeMask != 255) Near(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilComp", "stencilSimple");
            else Kept(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilComp");
        }

        /// <summary>The automatic queue, or the source's within the range the inspector keeps.</summary>
        void Queue(int offset, Vector2Int range, int standard)
        {
            if (t.Has("_AutoRenderQueue")) t.SetInt("_AutoRenderQueue", offset == 0 ? 1 : 0);
            if (offset == 0) { _queue = -1; return; }
            int want = standard + offset;
            _queue = Mathf.Clamp(want, range.x, range.y);
            if (_queue != want) Near(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_AutoRenderQueue", "clamped");
            else Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_AutoRenderQueue");
        }

        void CommonLoss(SurfaceBlock s)
        {
            LostIf(s.dither, F.SurfaceDither);
            LostIf(s.alphaToMask, F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask));
            LostIf(s.backFace != null && s.cull != CullMode.Back, F.SurfaceBackFace);
            LostIf(s.depthPrepass, F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, F.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, F.None, nameof(SurfaceBlock.colorMask));
            LostIf(!s.fog, F.None, nameof(SurfaceBlock.fog));
            if (s.casterBias != 0f) Add(Grade.Dropped, F.None, nameof(SurfaceBlock.casterBias), null, "unsupported", -1, "shadowBias");
            // Eye and Gem have no shadow pass.
            LostIf(s.castShadow && (_kind == PotaKind.Eye || _kind == PotaKind.Gem), F.None, nameof(SurfaceBlock.castShadow));
        }

        // ── Base color ──

        void Base()
        {
            var b = m.baseColor;
            // The main texture can be on any UV set; the shadow textures follow it.
            var map = Live(b.map);
            bool picks = _kind == PotaKind.Toon || _kind == PotaKind.Gem;
            if (map != null && picks && map.uv >= UvSource.Uv1 && map.uv <= UvSource.Uv3)
            {
                _baseUv = map.uv;
                t.SetInt("_BaseMapUV", (int)map.uv);
                Kept(F.TexUvSet, nameof(TexInput.uv), "_BaseMapUV");
            }
            var adjust = b.adjust != null && b.adjust.ops.Count > 0 ? b.adjust : null;
            bool hsc = adjust != null && !_unlit && _kind != PotaKind.Fur && Hsc(adjust, out _, out _, out _, out _) && (adjust.mask == null || _kind == PotaKind.Toon);
            var view = new MaterialModel
            {
                mainUv = m.mainUv, surface = m.surface, layers = m.layers, detail = m.detail,
                baseColor = new BaseBlock
                {
                    map = map != null && _baseUv != UvSource.Uv0 ? Uv0(map) : b.map, color = b.color, opacity = b.opacity, ignoreMapAlpha = b.ignoreMapAlpha || _kind == PotaKind.Fur && m.surface.cutoff == null,
                    vertexColor = b.vertexColor, vertexAlpha = b.vertexAlpha, adjust = hsc ? null : adjust
                }
            };
            var seen = _kind == PotaKind.Fur ? (m.surface.cutoff != null ? SurfaceMode.Cutout : SurfaceMode.Opaque) : _surface == 0 ? SurfaceMode.Opaque : _surface == 1 ? SurfaceMode.Cutout : SurfaceMode.Transparent;
            var writer = new UnityWriter(view, t, seen, _options, _result);
            var plan = writer.PlanBase(true, false, false);
            writer.WriteBase(plan, "_MainTex", "_BaseColor");
            if (hsc) WriteHsc(adjust);
            else if (_kind != PotaKind.Fur) { t.SetFloat("_BaseMapHue", 0f); t.SetFloat("_BaseMapSaturation", 0f); t.SetFloat("_BaseMapContrast", 0f); }

            if (b.vertexColor > 0f || b.vertexAlpha > 0f)
            {
                if (Toon)
                {
                    t.SetInt("_UseVertexColor", 1);
                    // Both color and alpha, all or nothing.
                    bool exact = b.vertexColor == 1f && (b.vertexAlpha == 1f || _surface == 0);
                    if (exact) Kept(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_UseVertexColor"); else Near(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_UseVertexColor", "vertexStrength");
                }
                else Lost(F.BaseVertexColor);
            }
            else if (Toon) t.SetInt("_UseVertexColor", 0);
        }

        static TexInput Uv0(TexInput map) { var c = map.Clone(); c.uv = UvSource.Uv0; return c; }

        /// <summary>Hue → saturation → contrast, each once and in that order, without masks of their own. close = only comes close (q8 §B3: saturation around luma, contrast in LogC).</summary>
        static bool Hsc(AdjustBlock a, out float hue, out float saturation, out float contrast, out bool close)
        {
            hue = 0f; saturation = 1f; contrast = 1f; close = false;
            int last = -1;
            foreach (var op in a.ops)
            {
                int rank = op.kind switch
                {
                    ColorOpKind.HueHsv or ColorOpKind.HueOklab => 0,
                    ColorOpKind.SaturationLuma or ColorOpKind.SaturationHsv => 1,
                    ColorOpKind.Contrast => 2,
                    _ => -1
                };
                if (rank <= last || op.mask != null) return false;
                last = rank;
                if (rank == 0) hue = op.amount; else if (rank == 1) saturation = op.amount; else contrast = op.amount;
                if (op.kind == ColorOpKind.HueOklab || op.kind == ColorOpKind.SaturationHsv || op.kind == ColorOpKind.Contrast) close = true;
            }
            return saturation >= 0f && saturation <= 2f && contrast >= 0f && contrast <= 2f;
        }

        void WriteHsc(AdjustBlock a)
        {
            Hsc(a, out float hue, out float saturation, out float contrast, out bool close);
            // ±1 is ±180°, and turning by 360° does nothing.
            float turns = Mathf.Repeat(hue + 180f, 360f) - 180f;
            t.SetFloat("_BaseMapHue", turns / 180f); t.SetFloat("_BaseMapSaturation", saturation - 1f); t.SetFloat("_BaseMapContrast", contrast - 1f);
            if (close) Near(F.BaseAdjust, nameof(AdjustBlock.ops), "_BaseMapContrast", "contrastCurve"); else Kept(F.BaseAdjust, nameof(AdjustBlock.ops), "_BaseMapHue");
            _shadeAdjust = (turns / 180f, saturation - 1f, contrast - 1f);
            var mask = Live(a.mask);
            if (mask == null) return;
            if (mask.IsConstant)
            {
                // A part of the change is the same as all of it at a smaller amount only for hue; the rest comes close.
                Near(F.BaseAdjust, nameof(AdjustBlock.mask), "_ColorGradingMask", "average");
                return;
            }
            bool reversed = mask.SingleChannel >= 0 && mask.scale == -1f && mask.offset == 1f && mask.times == null;
            if (reversed) mask = ScalarInput.From(mask.tex, mask.SingleChannel);
            t.SetInt("_ColorGradingMaskReversed", reversed ? 1 : 0);
            Mask(mask, "_ColorGradingMask", true, "_ColorGradingMaskUV", null, 0, F.BaseAdjust, nameof(AdjustBlock.mask));
        }

        (float hue, float saturation, float contrast)? _shadeAdjust;

        // ── Alpha ──

        /// <summary>Alpha Mask: m = saturate(mask × scale + value), then Replace 2, Multiply 3, Add 4, Subtract 5. Without one the mode is 0, not the default Clipping. Opaque does not look at alpha.</summary>
        void Alpha()
        {
            var a = m.alpha;
            var mask = Live(a?.mask);
            if (a == null || _surface == 0 || mask == null && a.scale == 1f && a.offset == 0f) { t.SetInt("_AlphaMaskMode", 0); return; }
            if (a.fresnel != null) Lost(F.AlphaFresnel);
            string uv = _kind == PotaKind.Eye ? null : "_ClippingMaskUV";
            int mode; float scale = 1f, value = 0f;
            if (mask == null)
            {
                // Only the last adjustment: a multiplier or an offset of the opacity.
                if (a.offset == 0f) { mode = 3; scale = 0f; value = Mathf.Clamp01(a.scale); }
                else if (a.scale == 1f) { mode = a.offset > 0f ? 4 : 5; scale = 0f; value = Mathf.Abs(a.offset); }
                else { mode = 3; scale = 0f; value = Mathf.Clamp01(a.scale + a.offset); Near(F.AlphaMask, nameof(AlphaBlock.scale), "_AlphaMaskValue", "alphaOrder"); }
                t.SetInt("_AlphaMaskMode", mode); t.SetFloat("_AlphaMaskScale", scale); t.SetFloat("_AlphaMaskValue", value);
                Kept(F.AlphaMask, nameof(AlphaBlock.scale), "_AlphaMaskValue");
                return;
            }
            mode = a.combine switch { AlphaCombine.Replace => 2, AlphaCombine.Multiply => 3, AlphaCombine.Add => 4, _ => 5 };
            if (mask.IsConstant) { scale = 0f; value = mask.Constant; }
            else
            {
                // The slot clamps after its multiplier, as the model does.
                var plain = mask.SingleChannel >= 0 && mask.times == null ? ScalarInput.From(mask.tex, mask.SingleChannel) : null;
                if (plain != null) { if (Mask(plain, "_ClippingMask", true, uv, "_ClippingMaskCH", 1, F.AlphaMask, nameof(AlphaBlock.mask))) { scale = mask.scale; value = mask.offset; } }
                else Mask(mask, "_ClippingMask", true, uv, "_ClippingMaskCH", 1, F.AlphaMask, nameof(AlphaBlock.mask));
            }
            // The model's last adjustment comes after the combine; PotaToon has none there.
            if (a.scale != 1f || a.offset != 0f)
            {
                if (a.combine == AlphaCombine.Replace) { scale *= a.scale; value = value * a.scale + a.offset; Kept(F.AlphaMask, nameof(AlphaBlock.scale), "_AlphaMaskScale"); }
                else Near(F.AlphaMask, nameof(AlphaBlock.scale), "_AlphaMaskScale", "alphaOrder");
            }
            t.SetInt("_AlphaMaskMode", mode); t.SetFloat("_AlphaMaskScale", scale); t.SetFloat("_AlphaMaskValue", value);
            Kept(F.AlphaMask, nameof(AlphaBlock.combine), "_AlphaMaskMode");
        }

        // ── Normal ──

        /// <summary>Two normal maps become one baked texture with the strengths in it. False = it could not, the second is lost.</summary>
        bool Both(NormalBlock n)
        {
            var second = Live(n.second.map);
            var uv = Live(n.first?.map)?.uv ?? second.uv;
            if (second.uv != uv || !UvFits(uv, "_NormalMapUV")) return false;
            if (!_options.CanBake(BakeKinds.Normal)) { Off(BakeKinds.Normal, F.NormalSecond, nameof(NormalBlock.second)); return false; }
            var entry = Add(Grade.Baked, F.NormalSecond, nameof(NormalBlock.second), "_NormalMap", null, -1);
            if (n.first != null) Add(Grade.Baked, F.NormalMap, nameof(NormalLayer.map), "_NormalMap", null, -1);
            t.SetInt("_UseNormalMap", 1); t.SetFloat("_BumpScale", 1f);
            Bake(BakeJobs.Normal(n, _uv, OutUv("_NormalMap", true, uv, "_NormalMapUV")), "_NormalMap", BakeKinds.Normal, F.NormalSecond, -1, ColorWriteMask.All, (target, h) =>
            {
                if (h.Error == null) return;
                Failed(entry, h);
                target.SetInt("_UseNormalMap", 0); target.SetFloat("_BumpScale", 0f);
            });
            return true;
        }

        void Normal()
        {
            var n = m.normal;
            var first = n?.first;
            var map = Live(first?.map);
            t.SetInt("_UseNormalMap", 0); t.SetFloat("_BumpScale", 0f);
            if (Live(n?.second?.map) != null && Both(n)) return;
            if (n?.second != null) Lost(F.NormalSecond);
            if (map == null) return;
            if (!Put(map, "_NormalMap", true, "_NormalMapUV"))
            {
                if (!UvFits(map.uv, "_NormalMapUV")) { Lost(F.NormalMap, code: "uvSet"); return; }
                if (!_options.CanBake(BakeKinds.Normal)) { Off(BakeKinds.Normal, F.NormalMap, nameof(NormalLayer.map)); return; }
                Bake(BakeJobs.Normal(new NormalBlock { first = new NormalLayer { map = map, scale = 1f }, srpScale = n.srpScale }, _uv, OutUv("_NormalMap", true, map.uv, "_NormalMapUV")), "_NormalMap", BakeKinds.Normal, F.NormalMap, -1, ColorWriteMask.All, null);
                Add(Grade.Baked, F.NormalMap, nameof(NormalLayer.map), "_NormalMap", null, -1);
            }
            else Kept(F.NormalMap, nameof(NormalLayer.map), "_NormalMap");
            float scale = first.scale;
            var mask = Live(first.mask);
            if (mask != null) { scale *= Middle(mask); Near(F.NormalMap, nameof(NormalLayer.mask), "_BumpScale", "average"); }
            t.SetInt("_UseNormalMap", 1);
            t.SetFloat("_BumpScale", Mathf.Clamp01(scale));
            if (scale < 0f || scale > 1f) Near(F.NormalMap, nameof(NormalLayer.scale), "_BumpScale", "clamped"); else Kept(F.NormalMap, nameof(NormalLayer.scale), "_BumpScale");
        }

        // ── What PotaToon does not have ──

        void Rest()
        {
            var l = m.lighting;
            LostIf(m.mainUv.HasMotion || m.mainUv.rotation != 0f || m.uvMotionMask != null, F.MainUvMotion);
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            LostIf(l.min != null && _kind != PotaKind.Eye || l.max != null, F.LightingMinMax);
            LostIf(l.monochrome > 0f, F.LightingMonochrome);
            LostIf(l.direction != null, F.LightingDirection);
            LostIf(l.indirectFlatten > 0f, F.LightingFlat, nameof(LightingBlock.indirectFlatten));
            LostIf(m.height != null, F.Height);
            var ao = Live(m.occlusion);
            LostIf(ao != null && !(ao.IsConstant && ao.Constant >= 0.999f), F.Occlusion);
            var p = m.pbr;
            if (p != null && _kind != PotaKind.Gem)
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
            LostIf(m.backlight != null, F.Backlight);
            LostIf(m.dissolve != null, F.Dissolve);
            LostIf(m.distanceFade != null, F.DistanceFade);
            LostIf(m.udim != null, F.Udim);
            LostIf(m.extra.depthRim != null, F.DepthRim);
            LostIf(m.extra.lightVolumes == true, F.None, nameof(ExtraBlock.lightVolumes));
            LostIf(m.extra.ltcgi == true, F.None, nameof(ExtraBlock.ltcgi));
            LostIf(m.gem != null && _kind != PotaKind.Gem, F.Gem);
            LostIf(m.fur != null && _kind != PotaKind.Fur, F.Fur);
            if (_kind == PotaKind.Eye || _kind == PotaKind.Gem || _kind == PotaKind.Fur)
            {
                LostIf(m.toonSpec != null, F.ToonSpec);
                LostIf(m.hairSpec != null, F.HairSpec);
                for (int i = 0; i < m.emissions.Count; i++) Lost(F.Emission, null, i);
                LostIf(m.outline != null, F.Outline);
                LostIf(m.glitter != null && _kind != PotaKind.Gem, F.Glitter);
            }
            if (Simple) { LostIf(m.glitter != null, F.Glitter); LostIf(m.hairSpec != null, F.HairSpec); }
            if (m.extra.vrcFallback != null) { t.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, null, "VRCFallback"); }
        }
    }
}
