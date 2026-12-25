using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>What the Mochie writers share: the report, textures on the main UV, and textures with a UV of their own.</summary>
    internal abstract class MochieWriting
    {
        protected const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;

        protected readonly MaterialModel m;
        protected readonly IMaterialAccess t;
        protected readonly WriteOptions _options;
        protected readonly WriteResult _result;
        protected readonly SurfaceMode _mode;                      // Opaque, Cutout or Transparent
        protected readonly UnityWriter _base;
        protected readonly UvTransform _uv;                        // the ST of _MainTex
        protected readonly Matrix4x4 _uvMatrix;

        protected MochieWriting(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _options = options; _result = result;
            var mode = UnityWriter.ModeOf(model);
            if (mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive || mode == SurfaceMode.Multiply) Blending.Settle(model);
            _mode = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout ? mode : SurfaceMode.Transparent;
            _uv = new UvTransform { tiling = model.mainUv.tiling, offset = model.mainUv.offset };
            _uvMatrix = BakeJobs.Matrix(_uv);
            _base = new UnityWriter(model, target, _mode, options, result);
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
        protected void Warn(string code, string property) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, property = property });
        protected static void Failed(ReportEntry entry, BakeHandle handle, Grade grade = Grade.Dropped) { entry.grade = grade; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }

        // ── Textures ──

        protected static TexInput Live(TexInput tex) => tex?.texture != null ? tex : null;

        protected static ScalarInput Live(ScalarInput v)
        {
            if (v == null || Live(v.tex) == v.tex && Live(v.times) == v.times) return v;
            return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
        }

        protected static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        /// <summary>Sampled the way the textures of the main UV are: first UV set, the ST of the main texture, no motion of its own.</summary>
        protected bool Fits(TexInput tex) => tex != null && tex.uv == UvSource.Uv0 && tex.slice < 0 && !tex.transform.HasMotion && Same(BakeJobs.UvMatrix(tex, _uv), _uvMatrix);

        protected static float Middle(ScalarInput v) => v == null ? 1f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset) * Middle(v.times);

        protected static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        protected static ColorValue Average(TexInput tex)
        {
            if (tex?.texture == null) return ColorValue.White;
            var c = TextureStats.Average(tex.texture);
            return new ColorValue(c.r, c.g, c.b);
        }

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

        protected static Texture Baked(BakeHandle h) => h.IsConstant ? null : h.Texture;

        protected BakeRequest Bake(BakeJob job, string property, BakeKinds kind, F field, int index, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply, bool canScale = false)
        {
            var request = new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads, CanScale = canScale } };
            _result.bakes.Add(request);
            return request;
        }

        /// <summary>One channel of a texture times a number, and nothing else.</summary>
        protected static bool Single(ScalarInput v, out TexInput tex, out int channel, out float k)
        {
            tex = null; channel = -1; k = 1f;
            if (v?.tex == null || v.offset != 0f || v.times != null && !v.times.IsConstant) return false;
            channel = v.SingleChannel;
            if (channel < 0) return false;
            tex = v.tex; k = v.scale * (v.times?.Constant ?? 1f);
            return true;
        }

        /// <summary>A number into one channel of a slot on the main UV. scale gets what the slot's own multiplier has to be; null = it has none. A constant goes to scale alone and the slot stays empty.</summary>
        protected void Channel(ScalarInput v, string property, int channel, F field, string member, Action<float> scale, int index = -1)
        {
            if (v.IsConstant)
            {
                t.SetTexture(property, null);
                if (scale != null) { scale(v.Constant); Kept(field, member, property, index); }
                else if (v.Constant < 0.999f) Lost(field, member, index);
                return;
            }
            if (!OnUv0(v)) { Near(field, member, null, "uvSet", index); scale?.Invoke(Middle(v)); return; }
            bool single = Single(v, out var tex, out int from, out float k);
            if (single && from == channel && (scale != null || k == 1f) && Fits(tex))
            {
                t.SetTexture(property, tex); scale?.Invoke(k);
                Kept(field, member, property, index);
                return;
            }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, field, member, null, index, Grade.Approx); scale?.Invoke(Middle(v)); return; }
            // Only the channel is moved; the multiplier stays a number where there is one.
            var packed = single && scale != null ? ScalarInput.From(tex, from) : v;
            scale?.Invoke(single ? k : 1f);
            var c = new ScalarInput[4]; c[channel] = packed;
            Bake(BakeJobs.Pack(c[0], c[1], c[2], c[3], _uv, _uvMatrix), property, BakeKinds.Masks, field, index, Only(channel), null);
        }

        /// <summary>The color and the switch of an emission that gives no light now, in Standard and Glass: the color up to 1, what is above in _EmissionStrength; on by the GI flags, which the keyword follows.</summary>
        protected void DarkColor(EmissionBlock dark, ColorValue color)
        {
            float strength = Mathf.Max(1f, color.Max);
            t.SetColor("_EmissionColor", color * (1f / strength), 1f, ValueEncoding.Pow22);
            t.SetFloat("_EmissionStrength", strength);
            t.SetKeyword("_EMISSION_ON", !dark.off);
            t.Material.globalIlluminationFlags = UnityFamily.DarkFlags(dark, false);
        }

        // ── Textures with a UV of their own ──

        /// <summary>Where a texture with its own ST is sampled. rotation in degrees as the model counts it.</summary>
        protected struct Placed
        {
            public Vector2 tiling, offset, scroll;
            public float rotation;
            public int set;
            public bool moves;                                     // turns by itself: can't be written
        }

        /// <summary>The ST of its own that samples a texture as the model says, on a UV set below maxSet; with the main UV folded in when it is sampled on that.
        /// A turn is only kept in the target's own form (order and pivot); the rest has to be a plain ST. False = not like this.</summary>
        /// <param name="rotates">The slot has a turn of its own that stands still.</param>
        protected bool Place(TexInput tex, int maxSet, bool world, bool rotates, UvOrder order, Vector2 pivot, out Placed p)
        {
            p = default;
            p.set = tex.uv switch { UvSource.Uv0 => 0, UvSource.Uv1 => 1, UvSource.Uv2 => 2, UvSource.Uv3 => 3, UvSource.World when world => 5, UvSource.Object when world => 6, _ => -1 };
            if (p.set < 0 || p.set > maxSet && p.set < 5 || tex.slice >= 0) return false;
            var own = tex.transform; var main = m.mainUv;
            bool onMain = tex.uvBase == UvBase.Main && !main.IsIdentity;
            p.scroll = own.scroll + (onMain ? Vector2.Scale(main.scroll, own.tiling) : Vector2.zero);
            p.moves = own.rotationSpeed != 0f || onMain && main.rotationSpeed != 0f;
            if (rotates && !onMain && own.rotation != 0f && own.order == order && own.pivot == pivot)
            {
                p.tiling = own.tiling; p.offset = own.offset; p.rotation = own.rotation;
                return true;
            }
            var full = new UvTransform { tiling = main.tiling, offset = main.offset, rotation = main.rotation, pivot = main.pivot, order = main.order };
            var whole = tex.uvBase == UvBase.Main ? BakeJobs.Then(BakeJobs.Matrix(full), BakeJobs.Matrix(own)) : BakeJobs.Matrix(own);
            if (Mathf.Abs(whole.m01) > 1e-5f || Mathf.Abs(whole.m10) > 1e-5f) return false;
            p.tiling = new Vector2(whole.m00, whole.m11); p.offset = new Vector2(whole.m02, whole.m12);
            return true;
        }
    }

    /// <summary>Model → Mochie Standard (q9 §4.1–4.3). Base color, the normal map and occlusion go through UnityWriter, as Mochie names them the way Standard does or close to it.
    /// Metallic and roughness each in G of their own texture, or the channels of one packed texture; detail, emission, its mask and the alpha mask each on a UV of their own.</summary>
    internal sealed class MochieStandardWriter : MochieWriting
    {
        int _blend;                                                // _BlendMode: 0 Opaque, 1 Cutout, 2 Fade, 3 Transparent
        bool _filters;

        public MochieStandardWriter(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result) : base(model, target, options, result) { }

        public void Write()
        {
            Surface();
            Uv();
            var plan = Base();
            Pbr(plan);
            _base.Normal(true, "_NormalMap", "_NormalStrength");
            Detail();
            Height();
            Emission();
            Rest();
            _result.finish = Finish;
        }

        void Finish(IMaterialAccess target)
        {
            int queue = MochieState.StandardSetup(target);
            target.SetPass("ShadowCaster", m.surface.castShadow);
            MochieState.StampVersion(target.Material);
            target.SetQueue(queue);
        }

        // ── Render state ──

        void Surface()
        {
            var s = m.surface;
            _base.LoseBlend();
            bool fades = m.pbr?.fadeWithAlpha ?? UnityWriter.Fades(m);
            _blend = _mode == SurfaceMode.Opaque ? 0 : _mode == SurfaceMode.Cutout ? 1 : fades ? 2 : 3;
            t.SetInt("_BlendMode", _blend);
            if (_blend >= 2) Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode");
            if (_blend >= 2 && m.pbr != null) Kept(F.PbrFadeSplit, nameof(PbrBlock.fadeWithAlpha), "_BlendMode");
            if (s.cutoff is float cutoff)
            {
                t.SetFloat("_Cutoff", cutoff);
                if (_blend == 1) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); else Lost(F.SurfaceCutout, nameof(SurfaceBlock.cutoff));
            }
            // Cutout always smooths its edge with alpha to coverage.
            if (_blend == 1 && !s.alphaToMask) Near(F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask), "_AlphaToMask", "softEdge");
            t.SetInt("_Culling", (int)s.cull);
            t.SetInt("_FlipBackfaceNormals", s.flipBackNormal ? 1 : 0);
            if (s.cull != CullMode.Back) { Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Culling"); Kept(F.SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_FlipBackfaceNormals"); }
            t.SetInt("_UnityFogToggle", s.fog ? 1 : 0);
            t.SetInt("_QueueOffset", s.queueOffset);
            if (s.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_QueueOffset");
            if (s.zWrite == (_blend >= 2)) Lost(F.SurfaceTransparent, nameof(SurfaceBlock.zWrite));
            LostIf(s.stencil != null && !s.stencil.IsDefault, F.SurfaceStencil);
            LostIf(s.dither, F.SurfaceDither);
            LostIf(s.backFace != null && s.cull != CullMode.Back, F.SurfaceBackFace);
            LostIf(s.depthPrepass, F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.zTest != CompareFunction.LessEqual, F.None, nameof(SurfaceBlock.zTest));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, F.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, F.None, nameof(SurfaceBlock.colorMask));
            _base.LoseCasterBias();
        }

        /// <summary>The main textures scroll and turn together: Rotate2DCentered turns the other way round, about the middle, before the ST.</summary>
        void Uv()
        {
            var u = m.mainUv;
            t.SetVector("_UVMainScroll", new Vector4(u.scroll.x, u.scroll.y, 0f, 0f));
            if (u.scroll != Vector2.zero) Kept(F.MainUvMotion, nameof(UvTransform.scroll), "_UVMainScroll");
            t.SetFloat("_UVMainRotation", -u.rotation);
            if (u.rotation != 0f)
            {
                if (u.order == UvOrder.RotateThenTile && u.pivot == new Vector2(0.5f, 0.5f) || u.tiling.x == u.tiling.y && u.offset == Vector2.zero) Kept(F.MainUvTiling, nameof(UvTransform.rotation), "_UVMainRotation");
                else Near(F.MainUvTiling, nameof(UvTransform.rotation), "_UVMainRotation", "uvChain");
            }
            LostIf(u.rotationSpeed != 0f, F.MainUvMotion, nameof(UvTransform.rotationSpeed));
            LostIf(m.uvMotionMask != null, F.MainUvMotion, nameof(MaterialModel.uvMotionMask));
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
        }

        // ── Base color ──

        /// <summary>An alpha mask that is one channel of a texture replaces the alpha in the shader itself.</summary>
        bool OwnAlpha(out TexInput tex, out int channel, out float k, out Placed place)
        {
            tex = null; channel = -1; k = 1f; place = default;
            var a = m.alpha;
            return _mode != SurfaceMode.Opaque && a != null && a.combine == AlphaCombine.Replace && a.fresnel == null && a.scale == 1f && a.offset == 0f
                && Single(Live(a.mask), out tex, out channel, out k) && k >= 0f && k <= 1f && Place(tex, 4, true, true, UvOrder.RotateThenTile, new Vector2(0.5f, 0.5f), out place) && !place.moves;
        }

        BasePlan Base()
        {
            bool alpha = OwnAlpha(out var mask, out int channel, out float k, out var place);
            _filters = Filters(m.baseColor.adjust);
            bool mergeDetail = m.detail != null && !DetailFits(out _, out _);
            var adjust = m.baseColor.adjust; var oldAlpha = m.alpha;
            if (_filters) m.baseColor.adjust = null;
            if (alpha) m.alpha = null;
            BasePlan plan;
            try { plan = _base.PlanBase(mergeDetail, false, m.surface.mode == SurfaceMode.PremultipliedTexture); }
            finally { m.baseColor.adjust = adjust; m.alpha = oldAlpha; }
            var b = m.baseColor;
            // The shader takes alpha from elsewhere then: the main texture's needs no filling.
            if (alpha || _mode != SurfaceMode.Opaque && b.vertexAlpha >= 1f && b.ignoreMapAlpha && b.opacity == 1f && m.alpha == null) plan.ignoreMapAlpha = false;
            _base.WriteBase(plan, "_MainTex", "_Color");

            if (alpha)
            {
                t.SetInt("_AlphaSource", 1);
                Own("_AlphaMask", "_UVAlphaMask", mask, place);
                t.SetInt("_AlphaMaskChannel", channel);
                t.SetFloat("_AlphaMaskOpacity", k);
                Kept(F.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMask");
            }
            else if (_mode != SurfaceMode.Opaque && b.vertexAlpha >= 1f && b.ignoreMapAlpha && b.opacity == 1f && m.alpha == null)
            {
                t.SetInt("_AlphaSource", 2);
                Kept(F.BaseVertexColor, nameof(BaseBlock.vertexAlpha), "_AlphaSource");
            }
            else
            {
                t.SetInt("_AlphaSource", 0);
                LostIf(_mode != SurfaceMode.Opaque && b.vertexAlpha > 0f, F.BaseVertexColor, nameof(BaseBlock.vertexAlpha));
            }
            t.SetInt("_VertexBaseColor", b.vertexColor > 0f ? 1 : 0);
            if (b.vertexColor > 0f && b.vertexColor < 1f) Near(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_VertexBaseColor", "vertexStrength");
            else if (b.vertexColor > 0f) Kept(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_VertexBaseColor");
            return plan;
        }

        /// <summary>Writes a slot with its own ST, UV set, scroll and rotation (prefix _UVEmission and the like).</summary>
        void Own(string property, string prefix, TexInput tex, Placed p)
        {
            t.SetTexture(property, tex);
            t.SetTiling(property, p.tiling, p.offset);
            t.SetInt(prefix + "Set", p.set);
            t.SetVector(prefix + "Scroll", new Vector4(p.scroll.x, p.scroll.y, 0f, 0f));
            t.SetFloat(prefix + "Rotation", -p.rotation);
        }

        /// <summary>Hue, saturation, contrast and brightness, in Mochie's order, without masks: the shader's own color filter.</summary>
        bool Filters(AdjustBlock a)
        {
            t.SetInt("_Filtering", 0);
            if (a == null || a.ops.Count == 0 || a.mask != null) return false;
            var order = new[] { ColorOpKind.HueHsv, ColorOpKind.HueOklab, ColorOpKind.SaturationLuma, ColorOpKind.Contrast, ColorOpKind.Brightness };
            int last = -1;
            foreach (var op in a.ops)
            {
                int at = Array.IndexOf(order, op.kind);
                if (at <= last || op.mask != null || op.kind == ColorOpKind.HueOklab && last == 0) return false;
                last = at;
            }
            t.SetInt("_Filtering", 1);
            foreach (var op in a.ops)
                switch (op.kind)
                {
                    case ColorOpKind.HueHsv: case ColorOpKind.HueOklab:
                        t.SetInt("_HueMode", op.kind == ColorOpKind.HueOklab ? 1 : 0);
                        t.SetFloat("_Hue", Mathf.Repeat(op.amount / 360f, 1f));
                        break;
                    case ColorOpKind.SaturationLuma: t.SetFloat("_Saturation", op.amount); break;
                    case ColorOpKind.Contrast: t.SetFloat("_Contrast", op.amount); break;
                    case ColorOpKind.Brightness: t.SetFloat("_Brightness", op.amount); break;
                }
            Kept(F.BaseAdjust, null, "_Filtering");
            return true;
        }

        // ── Metallic, roughness, occlusion ──

        /// <summary>roughness = |_SmoothnessToggle − value|. A texture that holds roughness stays as it is with the switch off; everything else is written as smoothness.</summary>
        static ScalarInput AsStored(ScalarInput smooth, out bool rough)
        {
            rough = smooth.IsConstant || smooth.scale < 0f && Mathf.Abs(smooth.offset - 1f) < 1e-4f;
            if (!rough) return smooth;
            if (smooth.IsConstant) return ScalarInput.Const(1f - smooth.Constant);
            return new ScalarInput { tex = smooth.tex, mode = smooth.mode, weights = smooth.weights, scale = -smooth.scale, offset = 0f, times = smooth.times, sourceProperty = smooth.sourceProperty };
        }

        void Pbr(BasePlan plan)
        {
            var p = m.pbr;
            bool specular = UnityWriter.NeedsSpecular(m);
            var s = _base.Shines(specular, plan, true);
            LostIf(p?.anisotropy != 0f && p != null, F.PbrAnisotropy);
            // Off is the toggle; the strength then stays as a new material has it.
            t.SetInt("_SpecularHighlightsToggle", s.highlight > 0f ? 1 : 0);
            if (s.highlight > 0f) t.SetFloat("_SpecularHighlightStrength", s.highlight);
            t.SetInt("_ReflectionsToggle", s.environment > 0f ? 1 : 0);
            if (s.environment > 0f) t.SetFloat("_ReflectionStrength", s.environment);
            if (p != null) { Kept(F.PbrHighlight, nameof(PbrBlock.highlight), "_SpecularHighlightStrength"); Kept(F.PbrEnvironment, nameof(PbrBlock.environment), "_ReflectionStrength"); }
            t.SetInt("_GSAAToggle", p != null && p.specularAA ? 1 : 0);
            if (p != null && p.specularAA) Kept(F.PbrHighlight, nameof(PbrBlock.specularAA), "_GSAAToggle");

            var smooth = AsStored(Live(s.smoothness) ?? ScalarInput.Const(0f), out bool rough);
            t.SetInt("_SmoothnessToggle", rough ? 0 : 1);
            if (specular) { Specular(s, smooth); return; }
            if (Packed(Live(s.metallic) ?? ScalarInput.Const(0f), smooth)) return;
            t.SetInt("_PrimaryWorkflow", 0);
            Channel(Live(s.metallic) ?? ScalarInput.Const(0f), "_MetallicMap", 1, F.PbrMetallic, nameof(PbrBlock.metallic), k => t.SetFloat("_MetallicStrength", k));
            Channel(smooth, "_RoughnessMap", 1, F.PbrSmoothness, nameof(PbrBlock.smoothness), k => t.SetFloat("_RoughnessStrength", k));
            _base.Occlusion();
        }

        /// <summary>Metallic, roughness and occlusion already channels of one texture on the main UV: the packed workflow takes it as it is.</summary>
        bool Packed(ScalarInput metal, ScalarInput smooth)
        {
            var ao = Live(m.occlusion);
            TexInput packed = null;
            bool Of(ScalarInput v, out int channel, out float k)
            {
                channel = 0; k = v?.IsConstant == true ? v.Constant : 1f;
                if (v == null || v.IsConstant) return true;
                if (!Single(v, out var tex, out channel, out k) || !Fits(tex)) return false;
                if (packed == null) packed = tex;
                return packed.texture == tex.texture && packed.transform.tiling == tex.transform.tiling && packed.transform.offset == tex.transform.offset;
            }
            // lerp(1, channel, strength) is scale k and offset 1 − k.
            ScalarInput aoChannel = ao == null || ao.IsConstant ? null : ao.times == null && Mathf.Abs(ao.scale + ao.offset - 1f) < 1e-4f ? new ScalarInput { tex = ao.tex, mode = ao.mode, weights = ao.weights, scale = ao.scale } : ao;
            if (!Of(metal, out int mc, out float mk) || !Of(smooth, out int rc, out float rk) || !Of(aoChannel, out int oc, out float ok) || packed == null) return false;
            if (metal.IsConstant && metal.Constant != 0f || smooth.IsConstant && smooth.Constant != 0f || ao != null && ao.IsConstant && ao.Constant < 0.999f) return false;
            t.SetInt("_PrimaryWorkflow", 1);
            t.SetTexture("_PackedMap", packed);
            t.SetInt("_MetallicChannel", mc); t.SetFloat("_PackedMetallicStrength", metal.IsConstant ? 0f : mk);
            t.SetInt("_RoughnessChannel", rc); t.SetFloat("_PackedRoughnessStrength", smooth.IsConstant ? 0f : rk);
            t.SetInt("_OcclusionChannel", oc); t.SetFloat("_PackedOcclusionStrength", aoChannel == null ? 0f : aoChannel.scale);
            Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_PackedMap");
            Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_PackedMap");
            if (aoChannel != null) Kept(F.Occlusion, null, "_PackedMap");
            return true;
        }

        /// <summary>The specular color as a texture times _SpecTint, or _SpecCol; smoothness from the texture's alpha, or the roughness texture.</summary>
        void Specular(Shine s, ScalarInput smooth)
        {
            t.SetInt("_PrimaryWorkflow", 2);
            var p = m.pbr;
            var map = Live(p?.specularMap);
            // The texture as it is, with the tint as _SpecTint.
            bool direct = map != null && Fits(map) && p != null && (s.f0Map == map || s.f0 != null && s.f0.Select((c, i) => Single(c, out var tex, out int ch, out _) && tex == map && ch == i).All(x => x));
            bool flat = s.f0 != null && s.f0.All(c => c.IsConstant);
            if (direct)
            {
                t.SetTexture("_SpecGlossMap", map);
                t.SetColor("_SpecTint", p.specular, 1f);
                Kept(F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), "_SpecGlossMap");
            }
            else if (flat)
            {
                t.SetTexture("_SpecGlossMap", null);
                t.SetColor("_SpecCol", new ColorValue(s.f0[0].Constant, s.f0[1].Constant, s.f0[2].Constant), 1f);
                Kept(F.PbrSpecularWorkflow, nameof(PbrBlock.specular), "_SpecCol");
            }
            else if (s.f0 != null && _options.CanBake(BakeKinds.Masks))
            {
                t.SetColor("_SpecTint", ColorValue.White, 1f);
                var entry = Add(Grade.Baked, F.PbrSpecularWorkflow, nameof(PbrBlock.specular), "_SpecGlossMap", null, -1);
                Bake(BakeJobs.Pack(s.f0[0], s.f0[1], s.f0[2], null, _uv, _uvMatrix, OutKind.Color), "_SpecGlossMap", BakeKinds.Masks, F.PbrSpecularWorkflow, -1, Rgb, (target, h) =>
                {
                    if (h.Error != null) { Failed(entry, h, Grade.Approx); return; }
                    var k = Rest(h);
                    target.SetBaked("_SpecGlossMap", Baked(h));
                    target.SetColor("_SpecTint", new ColorValue(k.x, k.y, k.z), 1f);
                }, true);
            }
            else
            {
                var c = s.f0 == null ? ColorValue.Gray(0.04f) : new ColorValue(Middle(s.f0[0]), Middle(s.f0[1]), Middle(s.f0[2]));
                t.SetColor("_SpecCol", c, 1f);
                Off(BakeKinds.Masks, F.PbrSpecularWorkflow, nameof(PbrBlock.specular), "_SpecCol", -1, Grade.Approx);
            }
            // Smoothness in the alpha of that same texture.
            if (direct && Single(smooth, out var st, out int sc, out float sk) && st == map && sc == 3)
            {
                t.SetInt("_SmoothnessSource", 1); t.SetFloat("_RoughnessStrength", sk);
                Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_SpecGlossMap");
            }
            else
            {
                t.SetInt("_SmoothnessSource", 0);
                Channel(smooth, "_RoughnessMap", 1, F.PbrSmoothness, nameof(PbrBlock.smoothness), k => t.SetFloat("_RoughnessStrength", k));
            }
            _base.Occlusion();
        }

        // ── Detail ──

        bool DetailFits(out Placed place, out int blend)
        {
            place = default; blend = 2;
            var d = m.detail; var albedo = Live(d?.albedo);
            if (albedo == null) return true;
            if (d.mode == DetailMode.X2Linear || d.mode == DetailMode.HdrpOverlay) return false;
            blend = MochieRead.DetailNumber(d.mode);
            return Place(albedo, 4, true, true, UvOrder.RotateThenTile, new Vector2(0.5f, 0.5f), out place);
        }

        /// <summary>Detail color, its normal and the mask they share. The normal is sampled where the color is.</summary>
        void Detail()
        {
            var d = m.detail; var second = m.normal?.second;
            var albedo = Live(d?.albedo); var bumps = Live(second?.map);
            t.SetTexture("_DetailMainTex", null); t.SetTexture("_DetailNormalMap", null);
            bool fits = DetailFits(out var place, out int blend);
            if (albedo != null && !fits) albedo = null;   // went into the main texture
            ScalarInput mask = albedo != null ? Live(d.mask) : Live(second?.mask);
            float strength = albedo != null ? d.strength : 1f;
            if (albedo == null && bumps != null && !Place(bumps, 4, true, true, UvOrder.RotateThenTile, new Vector2(0.5f, 0.5f), out place)) { Lost(F.NormalSecond, nameof(NormalLayer.map), -1, "uvSet"); return; }
            if (albedo == null && bumps == null) return;
            if (place.moves) Lost(albedo != null ? F.DetailAlbedo : F.NormalSecond, nameof(UvTransform.rotationSpeed), -1, "uvMotion");

            var lead = albedo ?? bumps;
            t.SetTiling("_DetailMainTex", place.tiling, place.offset);
            t.SetInt("_UVDetailSet", place.set);
            t.SetVector("_UVDetailScroll", new Vector4(place.scroll.x, place.scroll.y, 0f, 0f));
            t.SetFloat("_UVDetailRotation", -place.rotation);
            if (place.set != 0) Kept(F.TexUvSet, null, "_UVDetailSet");
            if (place.tiling != Vector2.one || place.offset != Vector2.zero) Kept(F.TexOwnTiling, null, "_DetailMainTex_ST");

            float maskScale = 1f;
            if (mask != null && mask.IsConstant) { maskScale = mask.Constant; mask = null; }
            if (mask != null)
            {
                if (Single(mask, out var mt, out int mc, out float mk) && Place(mt, 4, true, true, UvOrder.RotateThenTile, new Vector2(0.5f, 0.5f), out var mp))
                {
                    maskScale = mk;
                    t.SetTexture("_DetailMask", mt); t.SetTiling("_DetailMask", mp.tiling, mp.offset); t.SetInt("_DetailMaskChannel", mc);
                    t.SetInt("_UVDetailMaskSet", mp.set); t.SetVector("_UVDetailMaskScroll", new Vector4(mp.scroll.x, mp.scroll.y, 0f, 0f)); t.SetFloat("_UVDetailMaskRotation", -mp.rotation);
                    Kept(albedo != null ? F.DetailAlbedo : F.NormalSecond, nameof(DetailBlock.mask), "_DetailMask");
                }
                else if (_options.CanBake(BakeKinds.Masks) && OnUv0(mask))
                {
                    t.SetInt("_DetailMaskChannel", 0); t.SetInt("_UVDetailMaskSet", 0);
                    Bake(BakeJobs.Pack(mask, null, null, null, _uv, _uvMatrix), "_DetailMask", BakeKinds.Masks, F.DetailAlbedo, -1, Only(0), (target, h) =>
                    {
                        if (h.Error != null) return;
                        target.SetBaked("_DetailMask", Baked(h));
                        target.SetTiling("_DetailMask", _uv.tiling, _uv.offset);
                    });
                }
                else Off(BakeKinds.Masks, F.DetailAlbedo, nameof(DetailBlock.mask));
            }

            if (albedo != null)
            {
                Own("_DetailMainTex", "_UVDetail", albedo, place);
                t.SetColor("_DetailColor", ColorValue.White, 1f);
                t.SetInt("_DetailMainTexBlend", blend);
                t.SetFloat("_DetailMainTexStrength", strength * maskScale);
                t.SetInt("_DetailMaskMode", 0);
                Kept(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailMainTex");
                Kept(F.DetailAlbedo, nameof(DetailBlock.strength), "_DetailMainTexStrength");
            }
            if (bumps == null) return;
            // The detail normal goes with the color's UV and mask.
            bool samePlace = albedo == null || Place(bumps, 4, true, true, UvOrder.RotateThenTile, new Vector2(0.5f, 0.5f), out var bp) && bp.set == place.set && bp.tiling == place.tiling && bp.offset == place.offset && bp.rotation == place.rotation;
            bool sameMask = albedo == null || Live(second.mask) == null && d.mask == null || second.mask != null && d.mask != null && second.mask.tex?.texture == d.mask.tex?.texture && second.mask.SingleChannel == d.mask.SingleChannel;
            if (!samePlace) { Lost(F.NormalSecond, nameof(NormalLayer.map), -1, "uvSet"); return; }
            t.SetTexture("_DetailNormalMap", bumps);
            t.SetFloat("_DetailNormalStrength", second.scale * (albedo == null ? maskScale : 1f));
            Kept(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
            if (!sameMask) Near(F.NormalSecond, nameof(NormalLayer.mask), "_DetailMask", "sharedMask");
            if (m.normal.secondBlend != NormalBlend.Whiteout || m.normal.secondMaskLerp && Live(second.mask) != null) Near(F.NormalSecond, nameof(NormalBlock.secondBlend), null, "normalBlend");
        }

        /// <summary>Parallax occlusion in steps: the height in G of _HeightMap, up to 0.2 deep.</summary>
        void Height()
        {
            var h = m.height; var map = Live(h?.map);
            t.SetTexture("_HeightMap", null);
            if (map == null || map.IsConstant || h.amplitude == 0f) return;
            float amplitude = h.amplitude;
            Channel(map, "_HeightMap", 1, F.Height, nameof(HeightBlock.map), k => amplitude *= k);
            float depth = Mathf.Clamp(amplitude, 0f, 0.2f);
            t.SetFloat("_HeightStrength", depth);
            Near(F.Height, nameof(HeightBlock.amplitude), "_HeightStrength", depth == amplitude ? "heightClose" : "clamped");
            if (Mathf.Abs(h.center - 0.5f) > 1e-3f) Near(F.Height, nameof(HeightBlock.center), null, "heightCenter");
        }

        // ── Emission ──

        /// <summary>texture × pow(_EmissionColor, 2.2) × _EmissionStrength × mask × pulse, on UVs of their own. One emission; more are baked into one texture.</summary>
        void Emission()
        {
            var list = new List<(EmissionBlock e, int i)>();
            for (int i = 0; i < m.emissions.Count; i++) if (!m.emissions[i].color.IsBlack && m.emissions[i].strength > 0f) list.Add((m.emissions[i], i));
            t.SetColor("_EmissionColor", ColorValue.Black, 1f, ValueEncoding.Pow22);
            t.SetInt("_EmissionPulseWave", 0);
            t.Material.globalIlluminationFlags = MochieState.EmissionFlags(list.Count > 0 ? list[0].e : null);
            if (list.Count == 0) return;
            bool fades = _blend == 2;
            foreach (var (e, i) in list)
            {
                if (_blend >= 2 && e.fadeWithAlpha != fades) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", i);
                LostIf(e.colorOverTime != null, F.Emission, nameof(EmissionBlock.colorOverTime), i);
                LostIf(e.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), i);
                LostIf(e.albedoTint > 0f, F.Emission, nameof(EmissionBlock.albedoTint), i);
                if (e.blend != BlendKind.Add) Near(F.Emission, nameof(EmissionBlock.blend), null, "emissionAdded", i);
            }
            if (list.Count > 1) { Several(list); return; }

            var (one, at) = list[0];
            var color = one.color * one.strength;
            var map = Live(one.map);
            Placed place = default;
            if (map != null && (!Place(map, 4, true, true, UvOrder.RotateThenTile, new Vector2(0.5f, 0.5f), out place) || one.useMapAlpha))
            {
                if (_options.CanBake(BakeKinds.Emission)) { Several(list); return; }
                Off(BakeKinds.Emission, F.Emission, nameof(EmissionBlock.map), "_EmissionMap", at, Grade.Approx);
                map = Fits(map) ? map : null;
                place = new Placed { tiling = _uv.tiling, offset = _uv.offset };
            }
            if (map != null)
            {
                Own("_EmissionMap", "_UVEmission", map, place);
                Kept(F.Emission, nameof(EmissionBlock.map), "_EmissionMap", at);
                if (place.set != 0) Kept(F.EmissionOwnUv, null, "_UVEmissionSet", at);
                if (place.moves) Lost(F.EmissionOwnUv, nameof(UvTransform.rotationSpeed), at, "uvMotion");
            }
            else t.SetTexture("_EmissionMap", null);

            var mask = Live(one.mask);
            if (mask != null && mask.IsConstant) { color *= mask.Constant; mask = null; }
            t.SetTexture("_EmissionMask", null);
            if (mask != null)
            {
                if (Single(mask, out var mt, out int mc, out float mk) && Place(mt, 4, true, true, UvOrder.RotateThenTile, new Vector2(0.5f, 0.5f), out var mp))
                {
                    color *= mk;
                    Own("_EmissionMask", "_UVEmissionMask", mt, mp);
                    t.SetInt("_EmissionMaskChannel", mc);
                    Kept(F.EmissionMask, nameof(EmissionBlock.mask), "_EmissionMask", at);
                }
                else if (_options.CanBake(BakeKinds.Masks) && OnUv0(mask))
                {
                    t.SetInt("_EmissionMaskChannel", 0); t.SetInt("_UVEmissionMaskSet", 0);
                    var entry = Add(Grade.Baked, F.EmissionMask, nameof(EmissionBlock.mask), "_EmissionMask", null, at);
                    Bake(BakeJobs.Pack(mask, null, null, null, _uv, _uvMatrix), "_EmissionMask", BakeKinds.Masks, F.EmissionMask, at, Only(0), (target, h) =>
                    {
                        if (h.Error != null) { Failed(entry, h); return; }
                        target.SetBaked("_EmissionMask", Baked(h));
                        target.SetTiling("_EmissionMask", _uv.tiling, _uv.offset);
                    });
                }
                else Off(BakeKinds.Masks, F.EmissionMask, nameof(EmissionBlock.mask), null, at);
            }
            Blink(one.blink, ref color, at);
            Color(color);
            Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", at);
        }

        /// <summary>WriteDarkEmission: texture and mask on UVs of their own. False = one of them can't go there as it is.</summary>
        public bool Dark(EmissionBlock dark)
        {
            var map = Live(dark.map); var middle = new Vector2(0.5f, 0.5f);
            Placed place = default, over = default; TexInput mask = null; int channel = 0; float k = DarkReader.Part(dark);
            bool masked = DarkReader.IsMasked(dark);
            if (!DarkReader.SameAlpha(dark, false) || map != null && (!Place(map, 4, true, true, UvOrder.RotateThenTile, middle, out place) || place.moves)) return false;
            if (masked && (!Single(Live(dark.mask), out mask, out channel, out k) || !Place(mask, 4, true, true, UvOrder.RotateThenTile, middle, out over) || over.moves)) return false;
            if (map != null) Own("_EmissionMap", "_UVEmission", map, place);
            if (masked) { Own("_EmissionMask", "_UVEmissionMask", mask, over); t.SetInt("_EmissionMaskChannel", channel); }
            DarkColor(dark, dark.color * (dark.strength * k));
            return true;
        }

        /// <summary>_EmissionColor stays a color of up to 1; what is above goes into _EmissionStrength.</summary>
        void Color(ColorValue color)
        {
            float strength = Mathf.Max(1f, color.Max);
            t.SetColor("_EmissionColor", color * (1f / strength), 1f, ValueEncoding.Pow22);
            t.SetFloat("_EmissionStrength", strength);
        }

        /// <summary>lerp(1, .5(sin(t·speed) + 1), amount): a sine from 1 − amount to 1, speed in radians per second.</summary>
        void Blink(BlinkBlock blink, ref ColorValue color, int at)
        {
            if (blink == null) return;
            if (blink.max <= 0f) { color = ColorValue.Black; Near(F.EmissionBlink, null, "_EmissionPulseWave", "blinkSoft", at); return; }
            color *= blink.max;
            t.SetInt("_EmissionPulseWave", blink.wave == BlinkWave.Square ? 2 : 1);
            t.SetFloat("_EmissionPulseSpeed", blink.frequency * 2f * Mathf.PI);
            t.SetFloat("_EmissionPulseStrength", Mathf.Clamp01(1f - blink.min / blink.max));
            if (Mathf.Abs(Mathf.Repeat(blink.phase, 1f)) > 1e-3f || blink.min < 0f) Near(F.EmissionBlink, null, "_EmissionPulseWave", "blinkSoft", at);
            else Kept(F.EmissionBlink, null, "_EmissionPulseWave", at);
        }

        /// <summary>More than one emission, or one that can't be sampled like this: all of it in one texture on the main UV.</summary>
        void Several(List<(EmissionBlock e, int i)> list)
        {
            if (!_options.CanBake(BakeKinds.Emission))
            {
                foreach (var (_, i) in list.Skip(1)) Lost(F.Emission, null, i, "tooMany");
                var first = list[0].e;
                t.SetTexture("_EmissionMap", Live(first.map) != null && Fits(first.map) ? first.map : null);
                t.SetTiling("_EmissionMap", _uv.tiling, _uv.offset);
                Color(first.color * first.strength);
                Off(BakeKinds.Emission, F.Emission, null, "_EmissionMap", list[0].i, Grade.Approx);
                return;
            }
            var parts = list.Select(x => new EmissionBlock { color = x.e.color * x.e.strength * (x.e.blink?.max ?? 1f), map = Live(x.e.map), useMapAlpha = x.e.useMapAlpha, mask = Live(x.e.mask), albedoTint = x.e.albedoTint, gi = x.e.gi }).ToList();
            foreach (var (e, i) in list) LostIf(e.blink != null, F.EmissionBlink, null, i);
            var notes = list.Select(x => Add(Grade.Baked, F.Emission, null, "_EmissionMap", "merged", x.i)).ToList();
            t.SetInt("_UVEmissionSet", 0); t.SetVector("_UVEmissionScroll", Vector4.zero); t.SetFloat("_UVEmissionRotation", 0f);
            t.SetTexture("_EmissionMask", null);
            Bake(BakeJobs.EmissionStack(parts, m.baseColor, _uv, _uvMatrix), "_EmissionMap", BakeKinds.Emission, F.Emission, -1, Rgb, (target, h) =>
            {
                if (h.Error != null) { foreach (var entry in notes) Failed(entry, h); return; }
                var k = Rest(h);
                target.SetBaked("_EmissionMap", Baked(h));
                target.SetTiling("_EmissionMap", _uv.tiling, _uv.offset);
                float strength = Mathf.Max(1f, Mathf.Max(k.x, Mathf.Max(k.y, k.z)));
                target.SetColor("_EmissionColor", new ColorValue(k.x, k.y, k.z) * (1f / strength), 1f, ValueEncoding.Pow22);
                target.SetFloat("_EmissionStrength", strength);
            }, true);
        }

        // ── The rest ──

        void Rest()
        {
            var l = m.lighting;
            if (l.model == LightingModel.Lambert) Kept(F.LightingLambert, null, null);
            else if (l.model == LightingModel.Toon) Near(F.LightingLambert, null, null, "shadingClose");
            LostIf(l.model == LightingModel.Flat, F.LightingFlat);
            LostIf(l.model == LightingModel.Unlit || l.unlit > 0f, F.LightingUnlit);
            LostIf(l.min != null || l.max != null, F.LightingMinMax);
            LostIf(l.monochrome > 0f, F.LightingMonochrome);
            LostIf(l.direction != null, F.LightingDirection);
            LostIf(l.indirectFlatten > 0f, F.LightingFlat, nameof(LightingBlock.indirectFlatten));
            if (l.receiveShadow < 1f) Add(Grade.Dropped, F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), null, "alwaysReceives", -1);
            if (m.shade != null)
            {
                for (int i = 0; i < m.shade.steps.Count; i++) Lost((F)((int)F.ShadeStep1 + Mathf.Min(i, 2)));
                LostIf(m.shade.ramp != null, F.ShadeRamp);
                LostIf(m.shade.sdf != null, F.ShadeSdf);
                LostIf(m.shade.border != null, F.ShadeBorderTint);
            }
            LostIf(m.toonSpec != null, F.ToonSpec);
            LostIf(m.hairSpec != null, F.HairSpec);
            for (int i = 0; i < m.matcaps.Count; i++) Lost(F.Matcap, null, i);
            for (int i = 0; i < m.rims.Count; i++) Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i);
            LostIf(m.backlight != null, F.Backlight);
            LostIf(m.outline != null, F.Outline);
            LostIf(m.glitter != null, F.Glitter);
            LostIf(m.dissolve != null, F.Dissolve);
            LostIf(m.distanceFade != null, F.DistanceFade);
            LostIf(m.refraction != null, F.Refraction);
            LostIf(m.gem != null, F.Gem);
            LostIf(m.fur != null, F.Fur);
            LostIf(m.udim != null, F.Udim);
            LostIf(m.extra.depthRim != null, F.DepthRim);
            if (m.extra.lightVolumes is bool volumes) { t.SetInt("_LightVolumesToggle", volumes ? 1 : 0); Kept(F.None, nameof(ExtraBlock.lightVolumes), "_LightVolumesToggle"); }
            if (m.extra.ltcgi is bool ltcgi) { t.SetInt("_LTCGI", ltcgi ? 1 : 0); Kept(F.None, nameof(ExtraBlock.ltcgi), "_LTCGI"); }
            if (m.extra.vrcFallback != null) { t.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, null, "VRCFallback"); }
        }
    }

    /// <summary>Model → Mochie Glass: the background through the surface, tinted, refracted by the normal map; the base color lies on top by its alpha (q9 §4.10).</summary>
    internal sealed class MochieGlassWriter : MochieWriting
    {
        int _blend;                                                // 0 Grabpass, 1 Premultiplied, 2 Opaque

        public MochieGlassWriter(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result) : base(model, target, options, result) { }

        public void Write()
        {
            var s = m.surface;
            _blend = m.refraction != null ? 0 : _mode == SurfaceMode.Opaque || _mode == SurfaceMode.Cutout ? 2 : 1;
            t.SetInt("_BlendMode", _blend);
            if (_blend != 2) Near(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode", "blendClose");
            LostIf(s.cutoff != null, F.SurfaceCutout, nameof(SurfaceBlock.cutoff));
            t.SetInt("_Culling", (int)s.cull);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Culling");
            t.SetInt("_QueueOffset", s.queueOffset);
            if (s.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_QueueOffset");
            _base.LoseBlend();

            var plan = _base.PlanBase(true, false, m.surface.mode == SurfaceMode.PremultipliedTexture);
            _base.WriteBase(plan, "_MainTex", "_BaseColorTint");
            t.SetInt("_LitBaseColor", m.lighting.model == LightingModel.Unlit || m.lighting.unlit >= 1f ? 0 : 1);
            _base.Normal(true, "_NormalMap", "_NormalStrength");
            foreach (var name in new[] { "_NormalMap", "_RoughnessMap", "_MetallicMap", "_OcclusionMap" }) t.SetTiling(name, _uv.tiling, _uv.offset);
            Pbr(plan);
            Refraction();
            Emission();
            if (m.extra.vrcFallback != null) { t.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, null, "VRCFallback"); }
            if (m.extra.lightVolumes is bool volumes) t.SetInt("_LightVolumesToggle", volumes ? 1 : 0);
            if (m.extra.ltcgi is bool ltcgi) t.SetInt("_LTCGI", ltcgi ? 1 : 0);
            LostIf(m.shade != null, F.ShadeStep1);
            LostIf(m.matcaps.Count > 0, F.Matcap);
            LostIf(m.rims.Count > 0, F.Rim);
            LostIf(m.outline != null, F.Outline);
            LostIf(m.height != null, F.Height);
            LostIf(m.normal?.second != null, F.NormalSecond);
            _result.finish = target =>
            {
                int queue = MochieState.GlassSetup(target);
                target.SetPass("ShadowCaster", m.surface.castShadow);
                MochieState.StampVersion(target.Material);
                target.SetQueue(queue);
            };
        }

        /// <summary>Metallic and roughness each in R of their texture times a number; occlusion lerp(1, texture, _Occlusion).</summary>
        void Pbr(BasePlan plan)
        {
            var p = m.pbr;
            var s = _base.Shines(false, plan, true);
            t.SetInt("_Workflow", 0);
            Channel(Live(s.metallic) ?? ScalarInput.Const(0f), "_MetallicMap", 0, F.PbrMetallic, nameof(PbrBlock.metallic), k => t.SetFloat("_Metallic", k));
            var smooth = Live(s.smoothness) ?? ScalarInput.Const(1f);
            var rough = smooth.IsConstant ? ScalarInput.Const(1f - smooth.Constant) : new ScalarInput { tex = smooth.tex, mode = smooth.mode, weights = smooth.weights, scale = -smooth.scale, offset = 1f - smooth.offset, times = smooth.times };
            Channel(rough, "_RoughnessMap", 0, F.PbrSmoothness, nameof(PbrBlock.smoothness), k => t.SetFloat("_Roughness", k));
            var ao = Live(m.occlusion);
            if (ao != null && !(ao.IsConstant && ao.Constant >= 0.999f))
            {
                float strength = 1f;
                if (ao.tex != null && ao.times == null && ao.scale > 0f && ao.scale <= 1f && Mathf.Abs(ao.scale + ao.offset - 1f) < 1e-4f) { strength = ao.scale; ao = new ScalarInput { tex = ao.tex, mode = ao.mode, weights = ao.weights }; }
                t.SetFloat("_Occlusion", strength);
                Channel(ao, "_OcclusionMap", 1, F.Occlusion, null, null);
            }
            else t.SetFloat("_Occlusion", 0f);
            t.SetInt("_SpecularToggle", s.highlight > 0f ? 1 : 0); if (s.highlight > 0f) t.SetFloat("_SpecularStrength", s.highlight);
            t.SetInt("_ReflectionsToggle", s.environment > 0f ? 1 : 0); if (s.environment > 0f) t.SetFloat("_ReflectionStrength", s.environment);
            t.SetInt("_GSAAToggle", p != null && p.specularAA ? 1 : 0);
            if (p != null)
            {
                Kept(F.PbrHighlight, nameof(PbrBlock.highlight), "_SpecularStrength");
                Kept(F.PbrEnvironment, nameof(PbrBlock.environment), "_ReflectionStrength");
                t.SetColor("_SpecularityTint", p.tint, 1f);
                LostIf(p.anisotropy != 0f, F.PbrAnisotropy);
            }
        }

        void Refraction()
        {
            var r = m.refraction;
            if (r == null) return;
            t.SetFloat("_Refraction", r.strength / 0.01f);
            t.SetColor("_GrabpassTint", r.color, 1f);
            t.SetFloat("_RefractionIOR", r.ior);
            t.SetFloat("_Blur", r.blur / 0.1f);
            Near(F.Refraction, nameof(RefractionBlock.strength), "_Refraction", "refractionClose");
            Kept(F.Refraction, nameof(RefractionBlock.color), "_GrabpassTint");
        }

        /// <summary>WriteDarkEmission. False = it has a mask, or its texture is not on the main UV.</summary>
        public bool Dark(EmissionBlock dark)
        {
            if (!UnityWriter.Dark(dark, out var map, out var color) || map != null && !Fits(map)) return false;
            if (map != null) { t.SetTexture("_EmissionMap", map); t.SetTiling("_EmissionMap", _uv.tiling, _uv.offset); }
            DarkColor(dark, color);
            return true;
        }

        /// <summary>_EmissionMap × pow(_EmissionColor, 2.2) × _EmissionStrength on the main UV; anything more is baked into it.</summary>
        void Emission()
        {
            t.SetColor("_EmissionColor", ColorValue.Black, 1f, ValueEncoding.Pow22);
            var list = Enumerable.Range(0, m.emissions.Count).Where(i => !m.emissions[i].color.IsBlack && m.emissions[i].strength > 0f).ToList();
            t.Material.globalIlluminationFlags = MochieState.EmissionFlags(list.Count > 0 ? m.emissions[list[0]] : null);
            if (list.Count == 0) return;
            var first = m.emissions[list[0]];
            t.SetTiling("_EmissionMap", _uv.tiling, _uv.offset);
            bool plain = list.Count == 1 && Live(first.mask) == null && !first.useMapAlpha && (Live(first.map) == null || Fits(first.map));
            foreach (int i in list) LostIf(m.emissions[i].blink != null, F.EmissionBlink, null, i);
            if (plain || !_options.CanBake(BakeKinds.Emission))
            {
                var c = first.color * first.strength; float k = Mathf.Max(1f, c.Max);
                t.SetTexture("_EmissionMap", Live(first.map) != null && Fits(first.map) ? first.map : null);
                t.SetColor("_EmissionColor", c * (1f / k), 1f, ValueEncoding.Pow22); t.SetFloat("_EmissionStrength", k);
                if (plain) Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", list[0]);
                else { Off(BakeKinds.Emission, F.Emission, null, "_EmissionMap", list[0], Grade.Approx); foreach (int i in list.Skip(1)) Lost(F.Emission, null, i, "tooMany"); }
                return;
            }
            var parts = list.Select(i => m.emissions[i]).Select(e => new EmissionBlock { color = e.color * e.strength, map = Live(e.map), useMapAlpha = e.useMapAlpha, mask = Live(e.mask), albedoTint = e.albedoTint, gi = e.gi }).ToList();
            var notes = list.Select(i => Add(Grade.Baked, F.Emission, null, "_EmissionMap", "merged", i)).ToList();
            Bake(BakeJobs.EmissionStack(parts, m.baseColor, _uv, _uvMatrix), "_EmissionMap", BakeKinds.Emission, F.Emission, -1, Rgb, (target, h) =>
            {
                if (h.Error != null) { foreach (var entry in notes) Failed(entry, h); return; }
                var k = Rest(h); float top = Mathf.Max(1f, Mathf.Max(k.x, Mathf.Max(k.y, k.z)));
                target.SetBaked("_EmissionMap", Baked(h));
                target.SetColor("_EmissionColor", new ColorValue(k.x, k.y, k.z) * (1f / top), 1f, ValueEncoding.Pow22);
                target.SetFloat("_EmissionStrength", top);
            }, true);
        }
    }
}
