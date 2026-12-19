using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.NonToon;

namespace YanK.MaterialConverter
{
    /// <summary>Model → NonToon. The main texture has no tiling and no color, so both end up in a new texture; what only multiplies goes into the four detail slots, which have a tiling and a UV set of their own.
    /// While a texture is being asked for, the material already has what comes closest without it. This file has the render states, the colors and the normals.</summary>
    internal sealed partial class NonToonWriter
    {
        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;
        static readonly Vector4 LumaWeights = new Vector4(0.2126729f, 0.7151522f, 0.0721750f, 0f);

        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly bool _fur;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly SurfaceMode _mode;
        readonly List<DetailSlot> _details = new List<DetailSlot>();
        bool _premultiplied;                                       // the main texture stays multiplied by its alpha
        ColorValue _tint = ColorValue.White;                       // what the main texture could not take
        ColorValue? _albedo;

        public NonToonWriter(MaterialModel model, IMaterialAccess target, bool fur, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _fur = fur; _options = options; _result = result;
            _mode = fur ? SurfaceMode.Opaque : UnityWriter.ModeOf(model);
        }

        bool SeesAlpha => _mode != SurfaceMode.Opaque;
        bool Blends => _mode != SurfaceMode.Opaque && _mode != SurfaceMode.Cutout;
        /// <summary>The average color of the surface, for what can only be a number.</summary>
        ColorValue Albedo => _albedo ??= TextureStats.Average(m.baseColor);

        public void Write()
        {
            if (_mode == SurfaceMode.Additive) Blending.Settle(m);
            Base();
            Surface();
            Normals();
            Details();
            Light();
            Shade();
            Matcaps();
            Rims();
            Highlight();
            Hair();
            Masks();
            Gradients();
            Backlight();
            DistanceFade();
            if (_fur) Fur(); else Outline();
            Rest();
            _result.finish = Finish;
        }

        void Finish(IMaterialAccess target)
        {
            // The shader goes by the keywords, the inspector by the number.
            foreach (string module in new[] { "details", "matcaps" })
            {
                string property = Of(module, "Enable"), keyword = property.ToUpperInvariant();
                if (!target.Has(property)) continue;
                bool on = target.GetInt(property, 0) != 0;
                target.SetKeyword(keyword + "_0", !on);
                target.SetKeyword(keyword + "_1", on);
            }
            int offset = m.surface.queueOffset;
            target.SetQueue(offset == 0 && (_fur || _mode == SurfaceMode.Opaque) ? -1 : StandardQueue(_mode, _fur) + offset);
        }

        // ── Report ──

        ReportEntry Add(Grade grade, ModelField field, string member, string property, string code, int index, params string[] args)
        {
            var entry = new ReportEntry { grade = grade, field = field, member = member, property = property, code = code, index = index, args = args };
            _result.report.Add(entry);
            return entry;
        }

        ReportEntry Kept(ModelField field, string member, string property, int index = -1) => Add(Grade.Exact, field, member, property, null, index);
        ReportEntry Near(ModelField field, string member, string property, string code, int index = -1) => Add(Grade.Approx, field, member, property, code, index);
        ReportEntry Lost(ModelField field, string member = null, int index = -1, string code = "notInTarget") => Add(Grade.Dropped, field, member, null, code, index);
        void LostIf(bool on, ModelField field, string member = null, int index = -1) { if (on) Lost(field, member, index); }
        /// <summary>The user does not want textures of this kind.</summary>
        ReportEntry Off(BakeKinds kind, ModelField field, string member = null, string property = null, int index = -1, Grade grade = Grade.Dropped) => Add(grade, field, member, property, "bakeOff", index, kind.ToString());
        ReportEntry Merged(ModelField field, int index = -1) => Add(Grade.Baked, field, null, null, "merged", index);

        /// <summary>An entry about something that went into a texture which then could not be made.</summary>
        static void Failed(ReportEntry entry, BakeHandle handle, Grade grade = Grade.Dropped)
        {
            if (entry == null) return;
            entry.grade = grade; entry.code = "bakeFailed"; entry.args = new[] { handle.Error };
        }

        bool Can(BakeKinds kind) => _options.CanBake(kind);

        /// <summary>Whether the project has this module of NonToon switched on.</summary>
        bool Module(string property, ModelField field, int index = -1)
        {
            if (t.Has(property)) return true;
            Lost(field, null, index, "moduleOff");
            return false;
        }

        // ── Textures ──

        /// <summary>Null when there is none or its file is gone: the shader then takes white, or flat.</summary>
        static TexInput Live(TexInput tex) => tex?.texture != null ? tex : null;
        static NormalLayer Live(NormalLayer n) => Live(n?.map) == null ? null : n;

        static ScalarInput Live(ScalarInput v)
        {
            if (v == null || Live(v.tex) == v.tex && Live(v.times) == v.times) return v;
            return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
        }

        static ScalarInput Scaled(ScalarInput v, float k)
        {
            if (k == 1f) return v;
            if (v == null || v.IsConstant) return ScalarInput.Const((v?.Constant ?? 1f) * k);
            // One channel as it is can simply be read weaker.
            return v.SingleChannel >= 0 && v.times == null && v.scale == 1f && v.offset == 0f ? new ScalarInput { tex = v.tex, weights = v.weights, scale = k } : new ScalarInput { scale = k, times = v };
        }

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        static bool OnUv0(ScalarInput v) => v == null || (v.tex == null || v.tex.uv == UvSource.Uv0) && OnUv0(v.times);

        /// <summary>A slot without tiling shows it as the source does.</summary>
        bool Plain(TexInput tex) => tex.uv == UvSource.Uv0 && tex.slice < 0 && ShaderCoreAssets.IsStill(BakeJobs.UvMatrix(tex, m.mainUv));

        /// <summary>The tiling and the UV set of a detail slot are enough for it.</summary>
        bool Fits(TexInput tex)
        {
            if (tex.uv > UvSource.Uv3 || tex.slice >= 0) return false;
            var uv = BakeJobs.UvMatrix(tex, m.mainUv);
            return Mathf.Abs(uv.m01) < 1e-4f && Mathf.Abs(uv.m10) < 1e-4f;
        }

        bool Moves(TexInput tex) => tex.transform.HasMotion || tex.uvBase == UvBase.Main && m.mainUv.HasMotion;

        // Every look at a texture costs a trip to the graphics card and back.
        readonly Dictionary<Texture, BakeDecision.Look> _looks = new Dictionary<Texture, BakeDecision.Look>();
        readonly Dictionary<Texture, Color> _averages = new Dictionary<Texture, Color>();

        BakeDecision.Look Look(TexInput tex) => Look(tex.texture);
        BakeDecision.Look Look(Texture tex) => _looks.TryGetValue(tex, out var look) ? look : _looks[tex] = BakeDecision.Look.At(tex);
        /// <summary>Has something in its alpha channel.</summary>
        bool Holes(TexInput tex) => tex?.texture != null && !(Look(tex).Constant(3) is float a && a > 0.998f);

        Color Average(TexInput tex) => tex == null ? Color.white : _averages.TryGetValue(tex.texture, out var c) ? c : _averages[tex.texture] = TextureStats.Average(tex.texture);
        ColorValue AverageColor(TexInput tex) { var c = Average(tex); return new ColorValue(c.r, c.g, c.b); }

        /// <summary>The number to take when its texture can't be used.</summary>
        float Middle(ScalarInput v)
        {
            if (v == null) return 1f;
            if (v.IsConstant) return v.Constant;
            float c = 1f;
            if (v.tex != null) { Vector4 a = Average(v.tex); c = Vector4.Dot(a, v.mode == MaskMode.Weighted ? v.weights : LumaWeights) * (v.mode == MaskMode.Rgba ? a.w : 1f); }
            return Mathf.Clamp01(c * v.scale + v.offset) * Middle(v.times);
        }

        static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        void Bake(BakeJob job, string property, BakeKinds kind, ModelField field, int index, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> apply, bool ownSt = false) =>
            _result.bakes.Add(new BakeRequest { job = job, targetProperty = property, kind = kind, field = field, index = index, apply = apply, slot = new TargetSlot { ReadsChannels = reads, HasOwnSt = ownSt } });

        // ── Render states ──

        void Surface()
        {
            var s = m.surface;
            if (_fur)
            {
                // Everything else is fixed: both sides, clipped by the pattern of the fur.
                var mode = UnityWriter.ModeOf(m);
                if (mode != SurfaceMode.Opaque && mode != SurfaceMode.Cutout) Near(ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), null, "blendClose");
                LostIf(s.cull != CullMode.Off, ModelField.SurfaceCull, nameof(SurfaceBlock.cull));
            }
            else
            {
                t.SetInt("_RenderingMode", Blends ? 2 : _mode == SurfaceMode.Cutout ? 1 : 0);
                // Below 0 nothing is ever clipped.
                if (SeesAlpha) t.SetFloat("_Cutoff", s.cutoff ?? (Blends ? -0.001f : 0.5f));
                if (s.cutoff != null && SeesAlpha) Kept(ModelField.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff");
                var pattern = s.dither && _mode == SurfaceMode.Cutout ? AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(DitherPattern)) : null;
                if (pattern != null) { t.SetBaked("_NTDitherTex", pattern); Near(ModelField.SurfaceDither, nameof(SurfaceBlock.dither), "_NTDitherTex", "ditherPattern"); }
                else LostIf(s.dither, ModelField.SurfaceDither);
                Blend(pattern != null);
                t.SetInt("_Cull", (int)s.cull);
                if (s.cull != CullMode.Back) Kept(ModelField.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
                t.SetInt("_ZWrite", s.zWrite ?? true ? 1 : 0);
            }
            var stencil = s.stencil ?? new StencilBlock();
            t.SetInt("_StencilRef", stencil.reference); t.SetInt("_StencilComp", (int)stencil.compare); t.SetInt("_StencilPass", (int)stencil.pass);
            if (!stencil.IsDefault)
            {
                if (stencil.readMask != 255 || stencil.writeMask != 255 || stencil.fail != StencilOp.Keep || stencil.zFail != StencilOp.Keep) Near(ModelField.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef", "stencilSimple");
                else Kept(ModelField.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef");
            }
            // There are properties for it, but the outline goes by those of the surface.
            LostIf(m.outline?.stencil != null && !_fur, ModelField.SurfaceStencil, nameof(OutlineBlock.stencil));
            LostIf(s.backFace != null && s.cull != CullMode.Back, ModelField.SurfaceBackFace);
            LostIf(s.depthPrepass, ModelField.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.colorOp != BlendOp.Add, ModelField.SurfaceTransparent, nameof(SurfaceBlock.colorOp));
            LostIf(s.zTest != CompareFunction.LessEqual, ModelField.None, nameof(SurfaceBlock.zTest));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, ModelField.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, ModelField.None, nameof(SurfaceBlock.colorMask));
            LostIf(!s.fog, ModelField.None, nameof(SurfaceBlock.fog));
            LostIf(!s.castShadow, ModelField.None, nameof(SurfaceBlock.castShadow));
            if (s.queueOffset != 0) Kept(ModelField.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
        }

        /// <summary>The shader does not multiply the color by alpha, so a source that did it itself is plain transparency here.</summary>
        void Blend(bool dithers)
        {
            var s = m.surface;
            BlendMode src = BlendMode.One, dst = BlendMode.Zero, srcAlpha = BlendMode.One, dstAlpha = BlendMode.OneMinusSrcAlpha;
            switch (_mode)
            {
                case SurfaceMode.Transparent: src = BlendMode.SrcAlpha; dst = BlendMode.OneMinusSrcAlpha; Kept(ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), "_RenderingMode"); break;
                case SurfaceMode.PremultipliedTexture:
                    src = _premultiplied ? BlendMode.One : BlendMode.SrcAlpha; dst = BlendMode.OneMinusSrcAlpha;
                    if (_premultiplied) Kept(ModelField.SurfacePremultipliedTexture, null, "_SrcBlend");
                    break;
                // Further lights are always added by alpha.
                case SurfaceMode.Additive: src = BlendMode.SrcAlpha; dst = BlendMode.One; Near(ModelField.SurfaceAdditive, nameof(SurfaceBlock.mode), "_DstBlend", "blendClose"); break;
                case SurfaceMode.SoftAdditive: src = BlendMode.OneMinusDstColor; dst = BlendMode.One; Near(ModelField.SurfaceAdditive, nameof(SurfaceBlock.mode), "_SrcBlend", "blendClose"); break;
                case SurfaceMode.Multiply: src = BlendMode.DstColor; dst = BlendMode.Zero; Near(ModelField.SurfaceMultiply, nameof(SurfaceBlock.mode), "_SrcBlend", "blendClose"); break;
                case SurfaceMode.Multiply2x: src = BlendMode.DstColor; dst = BlendMode.SrcColor; Near(ModelField.SurfaceMultiply, nameof(SurfaceBlock.mode), "_SrcBlend", "blendClose"); break;
                case SurfaceMode.Custom: src = s.srcColor; dst = s.dstColor; srcAlpha = s.srcAlpha; dstAlpha = s.dstAlpha; Near(ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SrcBlend", "blendClose"); break;
            }
            t.SetInt("_SrcBlend", (int)src); t.SetInt("_DstBlend", (int)dst); t.SetInt("_SrcBlendAlpha", (int)srcAlpha); t.SetInt("_DstBlendAlpha", (int)dstAlpha);
            // The clipped edge is made for Alpha To Coverage: without it, it is half a pixel too wide.
            t.SetInt("_AlphaToMask", _mode == SurfaceMode.Cutout && !dithers ? 1 : 0);
        }

        // ── The main texture ──

        void Base()
        {
            var b = m.baseColor;
            bool paint = Can(BakeKinds.MainColor);
            var map = Live(b.map);
            if (map != null && map.uv != UvSource.Uv0) { Lost(ModelField.BaseMap, nameof(BaseBlock.map), code: "uvSet"); map = null; }
            t.SetTexture("_BaseTexture", map);
            var block = new BaseBlock { map = map, color = b.color, opacity = SeesAlpha ? b.opacity : 1f, ignoreMapAlpha = !SeesAlpha || b.ignoreMapAlpha };
            var merged = new List<ModelField>();

            // What changes the color
            if (b.adjust != null && b.adjust.ops.Count > 0)
            {
                if (b.adjust.mask == null && b.adjust.ops.All(o => o.kind == ColorOpKind.Brightness && o.mask == null)) foreach (var op in b.adjust.ops) block.color *= op.amount;
                else if (paint) { block.adjust = b.adjust; merged.Add(ModelField.BaseAdjust); }
                else Off(BakeKinds.MainColor, ModelField.BaseAdjust);
            }
            var layers = Layers(paint);
            var detail = Detail(paint, layers.Count > 0);
            if (detail != null) merged.Add(ModelField.DetailAlbedo);
            var glow = PaintedGlow(paint);

            if (!paint) { _tint = block.color; block.color = ColorValue.White; }
            else if (block.color.Max > 1f && layers.Count == 0 && glow.Count == 0)
            {
                // No picture holds more than white: the rest goes where the color goes when nothing can be painted, into the slot of a matcap.
                _tint = ColorValue.Gray(block.color.Max);
                block.color *= 1f / block.color.Max;
            }
            else if (block.color.Max > 1f) Near(ModelField.BaseColor, nameof(BaseBlock.color), "_BaseTexture", "clamped");
            if (!block.color.Equals(ColorValue.White)) merged.Add(ModelField.BaseColor);

            bool tiled = map != null && !Plain(map), fill = SeesAlpha && map != null && b.ignoreMapAlpha && Holes(map);
            if (tiled && paint) merged.Add(ModelField.MainUvTiling); else if (tiled) Off(BakeKinds.MainColor, ModelField.MainUvTiling, grade: Grade.Approx);
            if (fill && !paint) { Off(BakeKinds.MainColor, ModelField.BaseMap, nameof(BaseBlock.ignoreMapAlpha), grade: Grade.Approx); fill = false; }
            bool colors = merged.Count > 0 || layers.Count > 0 || glow.Count > 0 || fill;

            // What changes alpha, and what darkens
            var alpha = m.alpha != null && SeesAlpha ? Alpha(block, m.alpha) : null;
            if (alpha != null) merged.Add(ModelField.AlphaMask);
            bool faded = block.opacity != 1f;
            if (faded && !paint && alpha == null) { Off(BakeKinds.MainColor, ModelField.BaseColor, nameof(BaseBlock.opacity)); faded = false; block.opacity = 1f; }
            var occlusion = Live(m.occlusion);
            if (occlusion != null)
            {
                // It only darkens ambient light, and there is no such light on an unlit surface.
                if (Unlit >= 1f) { Lost(ModelField.Occlusion); occlusion = null; }
                else if (!OnUv0(occlusion)) { Lost(ModelField.Occlusion, code: "uvSet"); occlusion = null; }
                else if (occlusion.IsConstant && occlusion.Constant == 1f) occlusion = null;
                else if (!Can(BakeKinds.Masks)) { Off(BakeKinds.Masks, ModelField.Occlusion); occlusion = null; }
                else Near(ModelField.Occlusion, null, "_BaseTexture", "aoInColor");
            }

            bool bakes = colors || faded || alpha != null || occlusion != null;
            if (_mode == SurfaceMode.PremultipliedTexture)
            {
                // As it is, it only needs another blend factor.
                _premultiplied = !bakes;
                if (bakes && map != null) merged.Add(ModelField.SurfacePremultipliedTexture);
            }
            foreach (var field in merged) Merged(field);
            if (!bakes) { if (map != null) Kept(ModelField.BaseMap, nameof(BaseBlock.map), "_BaseTexture"); return; }

            var job = BakeJobs.BaseStack(new BaseStackInput
            {
                baseColor = block, detail = detail, layers = layers, occlusion = occlusion, emissions = glow, alpha = alpha, unpremultiply = _mode == SurfaceMode.PremultipliedTexture && map != null
            }, m.mainUv, Matrix4x4.identity);
            // There is no property for a color, so a plain one has to be a texture too; the conversion sees to that when there is no apply.
            Bake(job, "_BaseTexture", colors || faded ? BakeKinds.MainColor : BakeKinds.Masks, ModelField.BaseMap, -1, SeesAlpha ? ColorWriteMask.All : Rgb, null);
        }

        /// <summary>Puts what it can into the opacity, and returns what is left for a texture.</summary>
        AlphaBlock Alpha(BaseBlock block, AlphaBlock a)
        {
            LostIf(a.fresnel != null, ModelField.AlphaFresnel);
            var mask = Live(a.mask);
            if (mask == null || mask.IsConstant)
            {
                float k = mask?.Constant ?? 1f;
                if (mask != null && a.combine == AlphaCombine.Replace) { block.opacity = Mathf.Clamp01(k * a.scale + a.offset); block.ignoreMapAlpha = true; return null; }
                if (block.map == null || block.ignoreMapAlpha)
                {
                    float o = block.opacity;
                    if (mask != null) o = Mathf.Clamp01(a.combine == AlphaCombine.Multiply ? o * k : a.combine == AlphaCombine.Add ? o + k : o - k);
                    block.opacity = Mathf.Clamp01(o * a.scale + a.offset);
                    return null;
                }
                k *= block.opacity * a.scale;
                if ((mask == null || a.combine == AlphaCombine.Multiply) && a.offset == 0f && k >= 0f && k <= 1f) { block.opacity = k; return null; }
            }
            if (!OnUv0(mask)) Lost(ModelField.AlphaMask, code: "uvSet");
            else if (!Can(BakeKinds.Masks)) Off(BakeKinds.Masks, ModelField.AlphaMask);
            else return new AlphaBlock { mask = mask, combine = a.combine, scale = a.scale, offset = a.offset };
            return null;
        }

        // ── Layers and details ──

        /// <summary>One of the four textures that multiply the main color, and the normal map that goes with it.</summary>
        sealed class DetailSlot
        {
            public TexInput color, bump;                           // null = white, flat
            public BakeJob job;                                    // makes color
            public float boost = 1f, scale = 1f;
            public ScalarInput mask;
            public ModelField field = ModelField.Layers, bumpField = ModelField.NormalSecond;
            public string bumpCode;                                // why the normal map only comes close; null = it does not
            public int index = -1;
            public TexInput Uv => color ?? bump;
        }

        bool HasDetailSlot => _details.Count < 4 && t.Has(Of("details", "Enable"));

        /// <summary>What has to be painted into the main texture, from bottom to top. Found from the top down: what multiplies can have a slot of its own as long as nothing painted lies over it.</summary>
        List<LayerBlock> Layers(bool paint)
        {
            var painted = new List<LayerBlock>();
            for (int i = m.layers.Count - 1; i >= 0; i--)
            {
                var layer = m.layers[i];
                var map = Live(layer.map);
                if (layer.lit < 1f) Lost(ModelField.LayerUnlit, null, i);
                else if (layer.flipbook != null) Lost(ModelField.LayerFlipbook, null, i);
                else if (layer.faces != FaceSide.Both || layer.side != LayerSide.Both || layer.mirror != LayerMirror.None || map != null && map.transform.HasMotion) Lost(ModelField.Layers, null, i, "layerNotFlat");
                else if (painted.Count == 0 && map != null && AsDetail(layer, map, i, paint)) continue;
                else if (map != null && map.uv != UvSource.Uv0 || !OnUv0(layer.mask)) Lost(ModelField.Layers, null, i, "uvSet");
                else if (!paint) Off(BakeKinds.MainColor, ModelField.Layers, index: i);
                else { painted.Insert(0, layer); Merged(ModelField.Layers, i); }
            }
            return painted;
        }

        bool AsDetail(LayerBlock layer, TexInput map, int i, bool paint)
        {
            if (layer.blend != BlendKind.Multiply || !HasDetailSlot || !Fits(map) || !OnUv0(layer.mask) || layer.clipToRect || layer.alphaCombine != null && layer.alphaCombine != AlphaCombine.Multiply) return false;
            // The alpha of the texture multiplies the opacity there, all of it.
            if (layer.alphaCombine != null && SeesAlpha && (layer.strength != 1f || layer.mask != null)) return false;
            var c = layer.color;
            // One brightness from 1 to 2 is all the slot can do to the color.
            bool direct = c.r == c.g && c.g == c.b && c.r >= 1f && c.r <= 2f && layer.adjust == null && (layer.alphaCombine != null || !Holes(map));
            if (!direct && (map.uv == UvSource.Uv0 || !paint || c.Max > 1f || layer.alphaCombine != null)) return false;
            var slot = new DetailSlot { color = map, index = i };
            if (direct) { slot.boost = c.r; slot.mask = layer.alphaCombine != null ? null : Scaled(Live(layer.mask), layer.strength); }
            else
            {
                // On another UV set it can't be painted into the main texture, but into one of its own.
                slot.mask = Live(layer.mask);
                slot.job = BakeJobs.BaseStack(new BaseStackInput { layers = new[] { new LayerBlock { map = map, color = c, strength = layer.strength, blend = layer.blend, adjust = layer.adjust } } }, m.mainUv, Matrix4x4.identity);
            }
            _details.Insert(0, slot);
            return true;
        }

        /// <summary>Returns the detail when it has to go into the main texture.</summary>
        /// <param name="covered">Something painted lies over it.</param>
        DetailBlock Detail(bool paint, bool covered)
        {
            var d = m.detail;
            var map = Live(d?.albedo);
            if (map == null) return null;
            if (!covered && d.mode <= DetailMode.Multiply && HasDetailSlot && Fits(map) && OnUv0(d.mask))
            {
                var slot = new DetailSlot { color = map, mask = Live(d.mask), field = ModelField.DetailAlbedo, boost = d.mode == DetailMode.Multiply ? 1f : 2f };
                bool twice = d.mode == DetailMode.X2Linear || d.mode == DetailMode.X2Srgb && PropertyEncoding.IsGammaProject;
                if ((twice || d.mode == DetailMode.Multiply) && d.strength <= 1f && !(SeesAlpha && Holes(map))) slot.mask = Scaled(slot.mask, d.strength);
                else if (paint) { slot.boost = 2f; slot.job = BakeJobs.Detail(d, null, DetailMode.X2Linear, 1f, Albedo, m.mainUv, Matrix4x4.identity); }
                else if (d.mode == DetailMode.HdrpOverlay) { Off(BakeKinds.MainColor, ModelField.DetailAlbedo); return null; }
                else Off(BakeKinds.MainColor, ModelField.DetailAlbedo, grade: Grade.Approx);
                _details.Add(slot);
                return null;
            }
            if (map.uv != UvSource.Uv0 || !OnUv0(d.mask)) Lost(ModelField.DetailAlbedo, code: "uvSet");
            else if (!paint) Off(BakeKinds.MainColor, ModelField.DetailAlbedo);
            else return d;
            return null;
        }

        /// <summary>Writes the slots, and their masks: one channel for each.</summary>
        void Details()
        {
            if (_details.Count == 0) return;
            t.SetInt(Of("details", "Enable"), 1);
            var places = new DetailSlot[4];
            foreach (var slot in _details)
            {
                int own = slot.mask?.tex == null || slot.mask.times != null ? -1 : slot.mask.SingleChannel;
                if (own >= 0 && places[own] == null) places[own] = slot;
            }
            foreach (var slot in _details) if (!places.Contains(slot)) places[Array.IndexOf(places, null)] = slot;

            for (int i = 0; i < 4; i++)
            {
                var slot = places[i];
                if (slot == null) continue;
                string D(string name) => Of("details", "Detail" + i + name);
                var uv = BakeJobs.UvMatrix(slot.Uv, m.mainUv);
                var field = slot.color != null ? slot.field : slot.bumpField;
                t.SetInt(D("UV"), (int)slot.Uv.uv);
                t.SetTiling(D("Texture"), new Vector2(uv.m00, uv.m11), new Vector2(uv.m02, uv.m12));
                if (!ShaderCoreAssets.IsStill(uv)) Kept(ModelField.TexOwnTiling, null, D("Texture") + "_ST", slot.index);
                if (slot.Uv.uv != UvSource.Uv0) Kept(ModelField.TexUvSet, null, D("UV"), slot.index);
                if (Moves(slot.Uv)) Near(field, nameof(UvTransform.scroll), null, "uvMotion", slot.index);
                if (slot.bump != null)
                {
                    t.SetTexture(D("NormalMap"), slot.bump); t.SetFloat(D("NormalScale"), slot.scale);
                    if (slot.bumpCode == null) Kept(slot.bumpField, nameof(NormalLayer.map), D("NormalMap")); else Near(slot.bumpField, nameof(NormalLayer.map), D("NormalMap"), slot.bumpCode);
                }
                if (slot.color == null) continue;
                t.SetFloat(D("Boost"), slot.boost);
                if (slot.job == null) { t.SetTexture(D("Texture"), slot.color); Kept(slot.field, slot.field == ModelField.Layers ? nameof(LayerBlock.map) : nameof(DetailBlock.albedo), D("Texture"), slot.index); continue; }
                // The tiling comes back with the texture.
                if (slot.bump == null) t.SetTiling(D("Texture"), Vector2.one, Vector2.zero);
                Bake(slot.job, D("Texture"), BakeKinds.MainColor, slot.field, slot.index, ColorWriteMask.All, null, true);
            }
            DetailMask(places);
        }

        void DetailMask(DetailSlot[] places)
        {
            var first = places.FirstOrDefault(p => p?.mask != null);
            if (first == null) return;
            string property = Of("details", "DetailMask");
            var field = first.color != null ? first.field : first.bumpField;
            if (!Can(BakeKinds.Masks))
            {
                // With one slot the other channels do not matter.
                var mask = first.mask;
                if (_details.Count == 1 && mask.tex != null && mask.SingleChannel == Array.IndexOf(places, first) && mask.scale == 1f && mask.offset == 0f && mask.times == null && Plain(mask.tex)) { t.SetTexture(property, mask.tex); Kept(field, nameof(LayerBlock.mask), property, first.index); }
                else Off(BakeKinds.Masks, field, nameof(LayerBlock.mask), property, first.index, Grade.Approx);
                return;
            }
            var channels = places.Select(p => p?.mask).ToArray();
            var reads = (ColorWriteMask)0;
            for (int i = 0; i < 4; i++) if (places[i] != null) reads |= Only(i);
            var job = BakeJobs.Pack(channels[0], channels[1], channels[2], channels[3], m.mainUv, Matrix4x4.identity);
            ShaderCoreAssets.Editable(job, channels, m.mainUv);
            Bake(job, property, BakeKinds.Masks, field, first.index, reads, null);
        }

        // ── Normals ──

        void Normals()
        {
            var first = Live(m.normal?.first); var second = Live(m.normal?.second);
            bool can = Can(BakeKinds.Normal), merge = false, onUv0 = first == null || first.map.uv == UvSource.Uv0 && OnUv0(first.mask);
            if (second != null && !AsDetail(second, ModelField.NormalSecond, m.normal.secondBlend != NormalBlend.Whiteout && first != null || second.mask != null && m.normal.secondMaskLerp ? "normalBlend" : null))
            {
                merge = can && onUv0 && second.map.uv == UvSource.Uv0 && OnUv0(second.mask);
                if (merge) Near(ModelField.NormalSecond, null, "_NormalMap", "normalMerged");
                else if (second.map.uv != UvSource.Uv0 || !OnUv0(second.mask)) Lost(ModelField.NormalSecond, code: "uvSet");
                else Off(BakeKinds.Normal, ModelField.NormalSecond);
            }
            if (first == null && !merge) return;

            if (!merge && first.mask == null && Plain(first.map))
            {
                t.SetTexture("_NormalMap", first.map); t.SetFloat("_NormalScale", first.scale);
                Kept(ModelField.NormalMap, nameof(NormalLayer.map), "_NormalMap");
                if (Moves(first.map)) Near(ModelField.NormalMap, nameof(UvTransform.scroll), "_NormalMap", "uvMotion");
            }
            else if (can && onUv0)
                Bake(BakeJobs.Normal(new NormalBlock { first = first, second = merge ? second : null, secondBlend = m.normal.secondBlend, secondMaskLerp = m.normal.secondMaskLerp, srpScale = m.normal.srpScale }, m.mainUv, Matrix4x4.identity),
                    "_NormalMap", BakeKinds.Normal, ModelField.NormalMap, -1, ColorWriteMask.All, null);
            // A detail slot has the tiling and the UV set the main one lacks.
            else if (AsDetail(first, ModelField.NormalMap, "normalInDetail")) { }
            else if (onUv0) Off(BakeKinds.Normal, ModelField.NormalMap);
            else Lost(ModelField.NormalMap, code: "uvSet");
        }

        /// <summary>Shadow, matcaps and highlights use the normals of the slots, only the outer edge of the rim light does not.</summary>
        bool AsDetail(NormalLayer n, ModelField field, string code)
        {
            if (!Fits(n.map) || !OnUv0(n.mask) || !t.Has(Of("details", "Enable"))) return false;
            var mask = Live(n.mask);
            var slot = _details.FirstOrDefault(s => s.bump == null && s.color.uv == n.map.uv && Same(BakeJobs.UvMatrix(s.color, m.mainUv), BakeJobs.UvMatrix(n.map, m.mainUv)) && SameMask(s.mask, mask));
            if (slot == null)
            {
                if (!HasDetailSlot) return false;
                _details.Add(slot = new DetailSlot { mask = mask });
            }
            slot.bump = n.map; slot.scale = n.scale; slot.bumpField = field; slot.bumpCode = code;
            return true;
        }
    }
}
