using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → lilToon. The material is new: everything is at lilToon's defaults and every feature is off. Textures go in as they are whenever the slot can show them that way; otherwise a new one is asked for,
    /// and until it is there the material has what comes closest without it. This file has the render states, the color, alpha and the normals.</summary>
    internal sealed partial class LilWriter
    {
        /// <summary>lilToon's own pattern for dithering; the default of the property is plain white, which does nothing.</summary>
        public const string DitherPattern = "7beb7d447aa213a44bbb0146e0604f76";
        /// <summary>The default of _LightDirectionOverride: only there for scenes without any light.</summary>
        public static readonly Vector4 NoDirection = new Vector4(0.001f, 0.002f, 0.001f, 0f);

        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly LilShape shape;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly UvTransform uv;                                   // the main UV the way lilToon does it
        ColorValue _tint = ColorValue.White;                       // what else the main color is multiplied by
        ScalarInput _dark;                                         // occlusion that has to go into the main texture
        bool _flow;                                                // the main texture comes out of a change from Specular to Metallic
        float _seen = 1f;                                          // what is left of alpha that changes with the view angle

        public LilWriter(MaterialModel model, IMaterialAccess target, LilShape shape, WriteOptions options, WriteResult result)
        {
            m = model; t = target; this.shape = shape; _options = options; _result = result;
            uv = LilUv.As(m.mainUv, UvOrder.TileThenRotate);
            if (uv == null) { uv = LilUv.St(m.mainUv); Near(F.MainUvMotion, null, "_MainTex_ScrollRotate", "uvMotion"); }
        }

        bool SeesAlpha => shape.body != LilBody.Opaque && !shape.gem;
        /// <summary>The shader multiplies the color by alpha before it blends.</summary>
        bool Blends => shape.body == LilBody.Transparent && !shape.refraction;
        bool Can(BakeKinds kind) => _options.CanBake(kind);

        static readonly string[] s_switches =
        {
            "_Invisible", "_AsUnlit", "_ShiftBackfaceUV", "_BackfaceForceShadow", "_MonochromeLighting", "_UseDither", "_UseClippingCanceller", "_MainGradationStrength", "_AlphaMaskMode", "_UseMain2ndTex", "_UseMain3rdTex",
            "_UseBumpMap", "_UseBump2ndMap", "_UseAnisotropy", "_UseBacklight", "_UseShadow", "_ShadowMaskType", "_UseRimShade", "_UseReflection", "_GSAAStrength", "_UseMatCap", "_UseMatCap2nd", "_MatCapCustomNormal",
            "_MatCap2ndCustomNormal", "_UseRim", "_RimDirStrength", "_UseGlitter", "_UseEmission", "_EmissionUseGrad", "_UseEmission2nd", "_Emission2ndUseGrad", "_UseParallax", "_UsePOM", "_UseAudioLink", "_IDMaskCompile",
            "_UDIMDiscardCompile", "_VertexColor2FurVector", "_UseOutline"
        };

        /// <summary>What is not in the model is off, whatever the shader starts with.</summary>
        void SwitchOff()
        {
            foreach (string name in s_switches) if (t.Has(name)) t.SetFloat(name, 0f);
            if (t.Has("_BackfaceColor")) t.SetColor("_BackfaceColor", ColorValue.Black, 0f);
            if (t.Has("_DissolveParams")) t.SetVector("_DissolveParams", new Vector4(0f, 0f, 0.5f, 0.1f));
            if (t.Has("_DistanceFade")) t.SetVector("_DistanceFade", new Vector4(0.1f, 0.01f, 0f, 0f));
        }

        public void Write()
        {
            if (Blends) Blending.Settle(m);
            SwitchOff();
            MainUv();
            States();
            if (shape.fakeShadow) FakeShadow();
            else
            {
                Lighting();
                if (shape.lite) WriteLite(); else WriteNormal();
                Outline();
            }
            LostIf(m.baseColor.vertexColor > 0f || m.baseColor.vertexAlpha > 0f, F.BaseVertexColor);
            _result.finish = Finish;
        }

        void WriteNormal()
        {
            if (shape.gem) LoseOnGems();
            else { Shade(); Reflection(); Dissolve(); DistanceFade(); Backlight(); Height(); }
            if (shape.gem) Gem();
            BaseColor();
            Normals();
            Matcaps(); Rims(); Glitter(); Emissions(); Udim();
            if (shape.refraction) Refraction(); else LostIf(m.refraction != null && !shape.gem, F.Refraction);
            if (shape.fur) Fur(); else LostIf(m.fur != null, F.Fur);
            LostIf(m.extra.ltcgi == true, F.None, nameof(ExtraBlock.ltcgi));
        }

        // ── Report ──

        ReportEntry Add(Grade grade, F field, string member, string property, string code, int index, params string[] args)
        {
            var entry = new ReportEntry { grade = grade, field = field, member = member, property = property, code = code, index = index, args = args };
            _result.report.Add(entry);
            return entry;
        }

        ReportEntry Kept(F field, string member, string property, int index = -1) => Add(Grade.Exact, field, member, property, null, index);
        ReportEntry Near(F field, string member, string property, string code, int index = -1, params string[] args) => Add(Grade.Approx, field, member, property, code, index, args);
        ReportEntry Lost(F field, string member = null, int index = -1, string code = "notInTarget") => Add(Grade.Dropped, field, member, null, code, index);
        void LostIf(bool on, F field, string member = null, int index = -1) { if (on) Lost(field, member, index); }
        void Warn(string code, string property) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, property = property });
        /// <summary>The user does not want textures of this kind.</summary>
        ReportEntry Off(BakeKinds kind, Grade grade, F field, string member, string property, int index = -1) => Add(grade, field, member, property, "bakeOff", index, kind.ToString());

        /// <summary>Writes a number and says where it went.</summary>
        void Number(string property, float value, F field, string member, int index = -1) { t.SetFloat(property, value); Kept(field, member, property, index); }
        void Flag(string property, bool on) => t.SetFloat(property, on ? 1f : 0f);

        // ── Texture slots ──

        /// <summary>Where a texture goes, and what the report calls it.</summary>
        readonly struct At
        {
            public readonly string property, member; public readonly LilSlot slot; public readonly F field; public readonly int index;
            public readonly int sets;                              // how many UV sets the slot can choose from
            public At(string property, LilSlot slot, F field, string member, int index = -1, int sets = 1) { this.property = property; this.slot = slot; this.field = field; this.member = member; this.index = index; this.sets = sets; }
        }

        static TexInput Live(TexInput tex) => tex?.texture != null ? tex : null;

        static ScalarInput Live(ScalarInput v)
        {
            if (v == null || Live(v.tex) == v.tex && Live(v.times) == v.times) return v;
            return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
        }

        static bool HasAlpha(TexInput tex) => tex?.texture != null && ImportedAs.HasAlpha(tex.texture);
        /// <summary>Whether two inputs read the same spot of the same texture.</summary>
        static bool Same(TexInput a, TexInput b) => a != null && b != null && a.texture == b.texture && a.slice == b.slice && a.uv == b.uv && a.uvBase == b.uvBase && BakeJobs.Matrix(a.transform) == BakeJobs.Matrix(b.transform)
            && a.transform.scroll == b.transform.scroll && a.transform.rotationSpeed == b.transform.rotationSpeed;

        public static string GuidOf(Texture texture) => AssetDatabase.TryGetGUIDAndLocalFileIdentifier(texture, out string guid, out long _) ? guid : null;

        /// <summary>What the original UV goes through before the tiling of the slot itself.</summary>
        Matrix4x4 Before(LilSlot slot) => slot == LilSlot.Main || slot == LilSlot.MainSt ? BakeJobs.Matrix(uv) : slot == LilSlot.MainStill ? BakeJobs.Matrix(LilUv.St(uv)) : Matrix4x4.identity;
        static bool OwnSt(LilSlot slot) => slot != LilSlot.Main && slot != LilSlot.MainStill;

        static bool OnSet(in At at, TexInput tex) => tex.uv < (UvSource)at.sets || at.slot == LilSlot.Layer && tex.uv == UvSource.MatCap;
        static bool OnSet(in At at, ScalarInput v) { for (; v != null; v = v.times) if (v.tex != null && !OnSet(at, v.tex)) return false; return true; }

        bool Moves(TexInput tex, LilSlot slot) => tex.transform.HasMotion || tex.uvBase == UvBase.Main && (slot == LilSlot.RawSt || slot == LilSlot.RawMotion || slot == LilSlot.Layer) && uv.HasMotion;

        void Set(in At at, TexInput tex, UvTransform own)
        {
            t.SetTexture(at.property, tex);
            if (at.sets > 1) t.SetFloat(at.property + "_UVMode", (int)tex.uv);
            if (!OwnSt(at.slot)) return;
            t.SetTiling(at.property, own.tiling, own.offset);
            if (!own.IsIdentity) Kept(F.TexOwnTiling, null, at.property + "_ST", at.index);
            if (at.slot == LilSlot.Layer)
            {
                t.SetFloat(at.property + "Angle", own.rotation * Mathf.Deg2Rad);
                t.SetVector(at.property + "_ScrollRotate", new Vector4(own.scroll.x, own.scroll.y, 0f, own.rotationSpeed * Mathf.Deg2Rad));
            }
            else if (at.slot == LilSlot.RawMotion) t.SetVector(at.property + "_ScrollRotate", new Vector4(own.scroll.x, own.scroll.y, own.rotation * Mathf.Deg2Rad, own.rotationSpeed * Mathf.Deg2Rad));
        }

        BakeRequest Bake(in At at, BakeJob job, BakeKinds kind, ColorWriteMask reads = ColorWriteMask.All, Action<IMaterialAccess, BakeHandle> apply = null)
        {
            var request = new BakeRequest { job = job, targetProperty = at.property, kind = kind, field = at.field, index = at.index, apply = apply, slot = new TargetSlot { ReadsChannels = reads, HasOwnSt = OwnSt(at.slot) } };
            _result.bakes.Add(request);
            return request;
        }

        /// <summary>Puts a texture into its slot: as it is when that shows the same, otherwise laid out anew by job. False = the slot stays empty, and the report has the reason.</summary>
        /// <param name="plain">Only the uv can be in the way.</param>
        bool Place(in At at, TexInput tex, bool plain, BakeKinds kind, Func<Matrix4x4, BakeJob> job, ColorWriteMask reads = ColorWriteMask.All)
        {
            if (!OnSet(at, tex)) { Lost(at.field, at.member, at.index, "uvSet"); return false; }
            var own = LilUv.Own(tex, at.slot, uv, out bool exact, out bool still);
            bool flat = tex.slice < 0;
            if (plain && flat && still)
            {
                Set(at, tex, own);
                if (exact) Kept(at.field, at.member, at.property, at.index); else Near(at.field, at.member, at.property, "uvMotion", at.index);
                return true;
            }
            if (!Can(kind))
            {
                Off(kind, flat ? Grade.Approx : Grade.Dropped, at.field, at.member, at.property, at.index);
                if (flat) Set(at, tex, own);
                return flat;
            }
            // Stays there when the new one can't be made.
            if (flat) Set(at, tex, new UvTransform()); else if (at.sets > 1) t.SetFloat(at.property + "_UVMode", (int)tex.uv);
            Bake(at, job(Before(at.slot)), kind, reads);
            if (Moves(tex, at.slot)) Near(at.field, at.member, at.property, "uvMotion", at.index);
            return true;
        }

        /// <summary>A texture of which all four channels count, or only the color.</summary>
        bool Picture(in At at, TexInput tex, BakeKinds kind, bool ignoreAlpha = false, AdjustBlock adjust = null)
        {
            bool fill = ignoreAlpha && HasAlpha(tex);
            return Place(at, tex, !fill && adjust == null, kind, outUv => BakeJobs.BaseStack(new BaseStackInput { baseColor = new BaseBlock { map = tex, ignoreMapAlpha = fill, adjust = adjust }, includeColor = false }, uv, outUv));
        }

        /// <summary>The same next to a color, which takes the average where the texture can't be used.</summary>
        void Colored(in At at, TexInput tex, BakeKinds kind, ref ColorValue color, bool ignoreAlpha = false, AdjustBlock adjust = null)
        {
            if (Picture(at, tex, kind, ignoreAlpha, adjust)) return;
            color *= Average(tex);
            var entry = _result.report[_result.report.Count - 1];
            entry.grade = Grade.Approx; entry.code = "average";
        }

        /// <summary>v = raw × scale + offset, so that the last two can go into properties. raw = null: it is the number offset.</summary>
        static void Split(ScalarInput v, out ScalarInput raw, out float scale, out float offset)
        {
            raw = null; scale = 0f; offset = 1f;
            if (v == null) return;
            if (v.IsConstant) { offset = v.Constant; return; }
            raw = v; scale = 1f; offset = 0f;
            if (v.tex == null || v.times != null && !v.times.IsConstant) return;
            float k = v.times?.Constant ?? 1f, low = v.offset, high = v.offset;
            for (int i = 0; i < 4; i++) { float part = v.mode == MaskMode.Weighted ? v.weights[i] * v.scale : 0f; low += Mathf.Min(0f, part); high += Mathf.Max(0f, part); }
            if (v.mode != MaskMode.Weighted && (v.scale != 1f || v.offset != 0f)) return;
            // Clamped first and multiplied then is only the same when there is nothing to clamp.
            if (k != 1f && v.clamp01 && (low < -1e-4f || high > 1.0001f)) return;
            raw = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights };
            scale = v.scale * k; offset = v.offset * k;
            if (scale == 0f && offset != 0f) { raw = null; offset = Mathf.Clamp01(offset); }
        }

        /// <summary>The number to take when its texture can't be used: the middle of what it can give.</summary>
        static float Middle(ScalarInput v)
        {
            if (v == null) return 1f;
            if (v.IsConstant) return v.Constant;
            var c = v.tex == null ? Color.white : TextureStats.HasGpu ? TextureStats.Average(v.tex.texture) : Color.gray;
            float x = v.mode == MaskMode.Weighted ? Vector4.Dot(v.weights, c) : new ColorValue(c.r, c.g, c.b).Luma;
            return Mathf.Clamp01(x * v.scale + v.offset) * Middle(v.times);
        }

        static bool ReadsOnly(ScalarInput v, int channel) => v.tex != null && v.SingleChannel == channel && v.scale == 1f && v.offset == 0f && v.times == null;

        static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        /// <summary>Puts a number into one channel of a slot. Returns what is left for a property to multiply by, 1 when nothing is.</summary>
        float Mask(in At at, ScalarInput v, int channel = 0, BakeKinds kind = BakeKinds.Masks)
        {
            v = Live(v);
            if (v == null) return 1f;
            Split(v, out var raw, out float scale, out float offset);
            if (raw == null) return offset;
            if (offset != 0f || scale < 0f || scale > 1f) { raw = v; scale = 1f; }
            return Channel(at, raw, channel, kind) ? scale : Middle(v);
        }

        /// <summary>The same without anything left over.</summary>
        bool Channel(in At at, ScalarInput v, int channel, BakeKinds kind = BakeKinds.Masks)
        {
            if (!OnSet(at, v)) { Near(at.field, at.member, null, "average", at.index); return false; }
            // The other channels of an alpha slot are a color.
            if (channel != 3 && ReadsOnly(v, channel) && v.tex.slice < 0)
            {
                var own = LilUv.Own(v.tex, at.slot, uv, out bool exact, out bool still);
                if (still) { Set(at, v.tex, own); if (exact) Kept(at.field, at.member, at.property, at.index); else Near(at.field, at.member, at.property, "uvMotion", at.index); return true; }
            }
            if (!Can(kind)) { Off(kind, Grade.Approx, at.field, at.member, at.property, at.index); return false; }
            // The same in all three colors: then a gray texture does not have to be made again.
            var rgb = channel == 3 ? null : v;
            Bake(at, BakeJobs.Pack(rgb, rgb, rgb, channel == 3 ? v : null, uv, Before(at.slot)), kind, channel == 3 ? ColorWriteMask.All : Only(channel));
            for (var x = v; x != null; x = x.times) if (x.tex != null && Moves(x.tex, at.slot)) { Near(at.field, at.member, at.property, "uvMotion", at.index); break; }
            return true;
        }

        /// <summary>A number property and the red channel of a texture that multiplies it.</summary>
        void Scaled(string number, in At at, ScalarInput v)
        {
            v = Live(v);
            Split(v, out var raw, out float scale, out float offset);
            if (raw != null && (offset != 0f || scale < 0f)) { raw = v; scale = 1f; }
            float value = raw == null ? offset : Channel(at, raw, 0) ? scale : Middle(v);
            t.SetFloat(number, value);
            Kept(at.field, at.member, number, at.index);
        }

        /// <summary>A slot whose color is a color and whose alpha is a strength. Returns what the strength still has to be multiplied by.</summary>
        float Tinted(in At at, TexInput map, ScalarInput mask, BakeKinds kind, ref ColorValue color, bool ignoreAlpha = true)
        {
            map = Live(map); mask = Live(mask);
            if (map == null) return Mask(at, mask, 3);
            Split(mask, out var raw, out float scale, out float offset);
            if (raw == null) { Colored(at, map, kind, ref color, ignoreAlpha); return offset; }
            if (offset != 0f || scale < 0f || scale > 1f) { raw = mask; scale = 1f; }
            if (Same(raw.tex, map) && ReadsOnly(raw, 3)) { Colored(at, map, kind, ref color); return scale; }
            for (var x = raw; x != null; x = x.times) if (x.tex != null && x.tex.uv != map.uv) { Colored(at, map, kind, ref color, true); Near(at.field, "mask", null, "average", at.index); return Middle(mask); }
            var both = new BaseStackInput { baseColor = new BaseBlock { map = map, ignoreMapAlpha = true }, includeColor = false, alpha = new AlphaBlock { mask = raw, combine = AlphaCombine.Replace } };
            if (!Can(kind) || !OnSet(at, map)) { Colored(at, map, kind, ref color, true); return Middle(mask); }
            Place(at, map, false, kind, outUv => BakeJobs.BaseStack(both, uv, outUv));
            return scale;
        }

        // ── Blending ──

        /// <summary>The four blend modes lilToon has; for the others the closest one.</summary>
        static BlendKind Blend(BlendKind kind, out bool exact)
        {
            exact = kind <= BlendKind.Multiply;
            return exact ? kind : kind == BlendKind.Lighten ? BlendKind.Screen : kind == BlendKind.Subtract ? BlendKind.Normal : BlendKind.Multiply;
        }

        void SetBlend(string property, BlendKind kind, F field, string member, int index)
        {
            t.SetFloat(property, (float)Blend(kind, out bool exact));
            if (exact) Kept(field, member, property, index); else Near(field, member, property, "blendClose", index);
        }

        // ── Render states ──

        void MainUv()
        {
            t.SetTiling("_MainTex", uv.tiling, uv.offset);
            if (uv.tiling != Vector2.one || uv.offset != Vector2.zero) Kept(F.MainUvTiling, null, "_MainTex_ST");
            if (shape.fakeShadow) { LostIf(uv.HasMotion || uv.rotation != 0f, F.MainUvMotion); return; }
            if (uv.HasMotion || uv.rotation != 0f)
            {
                t.SetVector("_MainTex_ScrollRotate", new Vector4(uv.scroll.x, uv.scroll.y, uv.rotation * Mathf.Deg2Rad, uv.rotationSpeed * Mathf.Deg2Rad));
                Kept(F.MainUvMotion, null, "_MainTex_ScrollRotate");
            }
            LostIf(m.uvMotionMask != null, F.MainUvMotion, nameof(MaterialModel.uvMotionMask));
            if (m.shiftBackfaceUv) Number("_ShiftBackfaceUV", 1f, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
        }

        void States()
        {
            var s = m.surface;
            BlendFactors(s, out var src, out var dst);
            var (srcAlpha, dstAlpha) = s.mode == SurfaceMode.Custom ? (s.srcAlpha, s.dstAlpha) : shape.fakeShadow ? (BlendMode.Zero, BlendMode.One) : (BlendMode.One, BlendMode.OneMinusSrcAlpha);
            t.SetFloat("_SrcBlend", (float)src); t.SetFloat("_DstBlend", (float)dst);
            t.SetFloat("_SrcBlendAlpha", (float)srcAlpha); t.SetFloat("_DstBlendAlpha", (float)dstAlpha);
            bool custom = s.mode == SurfaceMode.Custom;
            t.SetFloat("_BlendOp", (float)(custom ? s.colorOp : BlendOp.Add)); t.SetFloat("_BlendOpAlpha", (float)(custom ? s.alphaOp : BlendOp.Add));

            Flag("_AlphaToMask", s.alphaToMask);
            if (!shape.fakeShadow) Clipping(s);
            t.SetFloat("_Cull", (float)s.cull);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            if (!shape.fakeShadow) { Flag("_FlipNormal", s.flipBackNormal); if (s.flipBackNormal) Kept(F.SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_FlipNormal"); }
            // lilToon's own standard is to write depth also where it is transparent.
            Flag("_ZWrite", s.zWrite ?? !shape.gem);
            t.SetFloat("_ZTest", (float)s.zTest);
            t.SetFloat("_OffsetFactor", s.offsetFactor); t.SetFloat("_OffsetUnits", s.offsetUnits);
            t.SetFloat("_ColorMask", (float)s.colorMask);
            // Metres away from the light, like the model; lilToon's is the same from every view and does not move the received shadow.
            if (s.casterBias != 0f) { t.SetFloat("_lilShadowCasterBias", s.casterBias); Near(F.None, nameof(SurfaceBlock.casterBias), "_lilShadowCasterBias", "shadowBiasView"); }
            if (s.stencil != null) { Stencil("_Stencil", s.stencil); if (shape.twoPass && !shape.fur) Stencil("_PreStencil", s.stencil); Kept(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef"); }
            // Its own standard: it only darkens where the face wrote 51. With the usual stencil it would darken everything behind it.
            else if (shape.fakeShadow) Stencil("_Stencil", new StencilBlock { reference = 51, compare = CompareFunction.Equal });
            LostIf(!s.fog, F.None, nameof(SurfaceBlock.fog));
            LostIf(s.depthPrepass && !shape.twoPass, F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            if (shape.twoPass && !shape.fur)
            {
                // lilToon and Mochie's glass draw their back faces first; the others (UTS, Poiyomi's EarlyZ, HDRP's prepass) only the depth of the faces they show.
                bool backFirst = m.source.familyId == LilToonFamily.FamilyId || m.source.familyId == "mochie.standard";
                t.SetFloat("_PreCutoff", 0.001f); t.SetFloat("_PreCull", (float)(backFirst ? CullMode.Front : s.cull));
                if (!backFirst) t.SetFloat("_PreColorMask", 0f);
            }

            var back = s.backFace;
            if (back == null || shape.fakeShadow) return;
            if (shape.lite || shape.gem) { LostIf(s.cull != CullMode.Back, F.SurfaceBackFace); return; }
            t.SetColor("_BackfaceColor", back.color, back.strength);
            if (back.order == LightOrder.AfterLighting) Kept(F.SurfaceBackFace, null, "_BackfaceColor"); else Near(F.SurfaceBackFace, null, "_BackfaceColor", "afterLight");
        }

        void BlendFactors(SurfaceBlock s, out BlendMode src, out BlendMode dst)
        {
            src = BlendMode.One; dst = BlendMode.Zero;
            if (shape.gem) { dst = BlendMode.One; return; }
            if (!Blends && !shape.fakeShadow) return;
            dst = BlendMode.OneMinusSrcAlpha;
            // Here alpha always fades them; a doubled product turns black with it.
            bool close = Blends && (Blending.IgnoresAlpha(s) || s.mode == SurfaceMode.Multiply2x) && Blending.AlphaVaries(m);
            void Says(F field) { if (close) Near(field, nameof(SurfaceBlock.mode), "_DstBlend", "blendClose"); else Kept(field, nameof(SurfaceBlock.mode), "_DstBlend"); }
            switch (s.mode)
            {
                case SurfaceMode.Additive: dst = BlendMode.One; Says(F.SurfaceAdditive); break;
                case SurfaceMode.SoftAdditive: src = BlendMode.OneMinusDstColor; dst = BlendMode.One; Says(F.SurfaceAdditive); break;
                case SurfaceMode.Multiply: src = BlendMode.DstColor; if (shape.fakeShadow) dst = BlendMode.Zero; Says(F.SurfaceMultiply); break;
                case SurfaceMode.Multiply2x: src = BlendMode.DstColor; dst = BlendMode.SrcColor; Says(F.SurfaceMultiply); break;
                case SurfaceMode.Custom:
                    // The shader has already multiplied by alpha; without that it can't do it.
                    src = Blends && s.srcColor == BlendMode.SrcAlpha ? BlendMode.One : s.srcColor; dst = s.dstColor;
                    if (Blends && s.srcColor == BlendMode.One) Near(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SrcBlend", "blendClose"); else Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SrcBlend");
                    break;
                default: if (shape.fakeShadow) src = s.mode == SurfaceMode.Transparent ? BlendMode.SrcAlpha : BlendMode.One; else if (shape.fur) src = BlendMode.SrcAlpha; Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_DstBlend"); break;
            }
        }

        void Clipping(SurfaceBlock s)
        {
            if (shape.gem) return;
            bool cutout = shape.body == LilBody.Cutout;
            if (cutout || Blends)
            {
                // Also what is transparent is clipped, and the default would be in the middle.
                t.SetFloat("_Cutoff", s.cutoff ?? (cutout ? 0.5f : 0.001f));
                if (s.cutoff != null) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff");
            }
            if (Blends) { t.SetFloat("_SubpassCutoff", s.shadowCutoff ?? s.cutoff ?? 0.5f); if (s.shadowCutoff != null) Kept(F.SurfaceCutout, nameof(SurfaceBlock.shadowCutoff), "_SubpassCutoff"); }
            if (!s.dither) return;
            var pattern = cutout && !shape.lite ? AssetDatabase.LoadAssetAtPath<Texture>(AssetDatabase.GUIDToAssetPath(DitherPattern)) : null;
            if (pattern == null) { Lost(F.SurfaceDither); return; }
            t.SetFloat("_UseDither", 1f); t.SetBaked("_DitherTex", pattern); t.SetFloat("_DitherMaxValue", 255f);
            Near(F.SurfaceDither, nameof(SurfaceBlock.dither), "_UseDither", "ditherPattern");
        }

        void Stencil(string prefix, StencilBlock s)
        {
            t.SetFloat(prefix + "Ref", s.reference); t.SetFloat(prefix + "ReadMask", s.readMask); t.SetFloat(prefix + "WriteMask", s.writeMask);
            t.SetFloat(prefix + "Comp", (float)s.compare); t.SetFloat(prefix + "Pass", (float)s.pass); t.SetFloat(prefix + "Fail", (float)s.fail); t.SetFloat(prefix + "ZFail", (float)s.zFail);
        }

        void FakeShadow()
        {
            var b = m.baseColor;
            t.SetTexture("_MainTex", Live(b.map));
            t.SetColor("_Color", b.color, b.opacity);
            if (Live(b.map) != null) Kept(F.BaseMap, nameof(BaseBlock.map), "_MainTex");
            Kept(F.BaseColor, nameof(BaseBlock.color), "_Color");
        }

        void Finish(IMaterialAccess target)
        {
            // Other tools look for the color under these names; lilToon's inspector copies them on every edit as well.
            var own = target.Material;
            var map = own.GetTexture("_MainTex"); Vector2 tiling = own.GetTextureScale("_MainTex"), offset = own.GetTextureOffset("_MainTex");
            var color = target.GetColor("_Color", ColorValue.White, out float alpha);
            target.SetColor("_BaseColor", color, alpha);
            foreach (string name in new[] { "_BaseMap", "_BaseColorMap" }) { target.SetBaked(name, map); target.SetTiling(name, tiling, offset); }

            if (!m.surface.castShadow && !shape.overlay && !shape.fakeShadow) target.SetPass("ShadowCaster", false);
            if (!string.IsNullOrEmpty(m.extra.vrcFallback)) { target.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, nameof(ExtraBlock.vrcFallback), null); }
            if (m.emissions.Count > 0) own.globalIlluminationFlags = m.emissions[0].gi;
            target.SetQueue(m.surface.queueOffset == 0 ? -1 : LilToonFamily.StandardQueue(shape) + m.surface.queueOffset);
            if (m.surface.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
        }

        // ── Color ──

        /// <summary>Something that lies on the main color: a layer, or what can be written as one.</summary>
        sealed class Cover
        {
            public LayerBlock layer;                               // null = it can only go into the main texture
            public DetailBlock detail;
            public F field;
            public int index = -1;
            public bool ignoreAlpha, isBase;
            public bool Fits => layer != null && (isBase || layer.blend <= BlendKind.Multiply);
        }

        void BaseColor()
        {
            var b = m.baseColor;
            var map = Live(b.map);
            var covers = new List<Cover>();
            if (map != null && map.uv != UvSource.Uv0)
            {
                // The main texture has only the first UV set, a layer can use every one.
                covers.Add(new Cover { isBase = true, ignoreAlpha = !SeesAlpha || b.ignoreMapAlpha, field = F.BaseMap, layer = new LayerBlock { map = map, blend = BlendKind.Multiply, adjust = b.adjust, alphaCombine = SeesAlpha && !b.ignoreMapAlpha ? AlphaCombine.Multiply : (AlphaCombine?)null } });
                map = null;
            }
            if (Live(m.detail?.albedo) != null) covers.Add(DetailCover(m.detail));
            for (int i = 0; i < m.layers.Count; i++) covers.Add(new Cover { layer = m.layers[i], field = F.Layers, index = i });

            bool paint = Can(BakeKinds.MainColor) && !(_flow && map != null);
            int free = shape.gem || shape.lite ? 0 : 2, from = Math.Max(0, covers.Count - free);
            if (paint) from = Math.Max(from, covers.FindLastIndex(c => !c.Fits) + 1);
            var merged = new List<Cover>(); var entries = new List<ReportEntry>();
            foreach (var c in covers.Take(from).ToList())
            {
                string reason = Unmergeable(c);
                if (reason != null) Lost(c.field, null, c.index, reason);
                else if (!Can(BakeKinds.MainColor)) Off(BakeKinds.MainColor, Grade.Dropped, c.field, null, null, c.index);
                else if (!paint) Lost(c.field, null, c.index, "tooMany");
                else { merged.Add(c); entries.Add(Add(Grade.Baked, c.field, null, null, "merged", c.index)); }
            }
            var own = covers.Skip(from).Where(c => { if (c.layer == null) Off(BakeKinds.MainColor, Grade.Dropped, c.field, null, null, c.index); return c.layer != null; }).ToList();

            WriteColor(map, b, merged, entries, own.Any(c => c.layer.alphaCombine != null));
            for (int i = 0; i < own.Count; i++) WriteLayer(own[i], i == 0 ? "2nd" : "3rd");
        }

        Cover DetailCover(DetailBlock d)
        {
            var c = new Cover { detail = d, field = F.DetailAlbedo, ignoreAlpha = d.mode != DetailMode.AlphaBlend };
            var layer = new LayerBlock { map = d.albedo, strength = d.strength, mask = d.mask, blend = BlendKind.Multiply };
            switch (d.mode)
            {
                case DetailMode.X2Srgb: layer.color = ColorValue.Gray(PropertyEncoding.IsGammaProject ? 2f : 4.5947938f); break;
                case DetailMode.X2Linear: layer.color = ColorValue.Gray(2f); break;
                case DetailMode.Multiply: break;
                case DetailMode.Add: layer.blend = BlendKind.Add; break;
                case DetailMode.Screen: layer.blend = BlendKind.Screen; break;
                case DetailMode.AlphaBlend: layer.blend = BlendKind.Normal; break;
                default: return c;
            }
            c.layer = layer;
            return c;
        }

        /// <summary>Why it can't be painted into the main texture; null = it can.</summary>
        string Unmergeable(Cover c)
        {
            if (c.isBase) return "uvSet";
            bool Flat(TexInput tex) => tex == null || tex.uv == UvSource.Uv0 && !Moves(tex, LilSlot.Main);
            for (var v = c.detail?.mask ?? c.layer?.mask; v != null; v = v.times) if (v.tex != null && v.tex.uv != UvSource.Uv0) return "uvSet";
            if (c.detail != null) return c.detail.albedo.uv != UvSource.Uv0 ? "uvSet" : Flat(c.detail.albedo) ? null : "layerNotFlat";
            var l = c.layer;
            if (l.map != null && l.map.uv != UvSource.Uv0) return "uvSet";
            return l.lit < 1f || l.flipbook != null || l.faces != FaceSide.Both || l.side != LayerSide.Both || l.mirror != LayerMirror.None || !Flat(l.map) ? "layerNotFlat" : null;
        }

        /// <summary>The main texture with its color, adjustment and alpha. What these properties can't do goes into a new texture, all of it at once.</summary>
        void WriteColor(TexInput map, BaseBlock b, List<Cover> merged, List<ReportEntry> entries, bool layersChangeAlpha)
        {
            var at = new At("_MainTex", LilSlot.Main, F.BaseMap, nameof(BaseBlock.map));
            bool paint = Can(BakeKinds.MainColor);
            bool hasAlpha = SeesAlpha && HasAlpha(map), fill = hasAlpha && b.ignoreMapAlpha && layersChangeAlpha;
            var adjust = b.adjust;
            bool adjusts = adjust != null && adjust.ops.Count > 0, fits = !adjusts || !shape.lite && FitsAdjust(adjust);
            bool laidOut = map == null || map.slice < 0 && LilUv.Own(map, LilSlot.Main, uv, out _, out bool still) != null && still;
            bool divides = m.surface.mode == SurfaceMode.PremultipliedTexture && map != null && hasAlpha;

            var color = b.color; float opacity = b.opacity;

            bool alphaFits = AlphaFits(!(hasAlpha && b.ignoreMapAlpha), layersChangeAlpha, ref opacity, out var mode, out var raw, out float scale, out float offset);
            bool bakeAlpha = SeesAlpha && !alphaFits;

            // What is there without a new texture.
            t.SetTexture("_MainTex", map);
            t.SetColor("_Color", color * _tint, SeesAlpha ? opacity : b.opacity);
            Kept(F.BaseColor, nameof(BaseBlock.color), "_Color");
            if (adjusts && fits) WriteAdjust(adjust);

            bool needs = merged.Count > 0 || _dark != null || !fits || !laidOut || divides || fill || _flow && map != null;
            if (needs && !paint)
            {
                if (!fits) Off(BakeKinds.MainColor, Grade.Dropped, F.BaseAdjust, nameof(BaseBlock.adjust), null);
                if (!laidOut) Off(BakeKinds.MainColor, Grade.Approx, F.BaseMap, nameof(BaseBlock.map), "_MainTex");
                if (divides) Off(BakeKinds.MainColor, Grade.Approx, F.SurfacePremultipliedTexture, null, "_MainTex");
                if (fill) Off(BakeKinds.MainColor, Grade.Approx, F.BaseMap, nameof(BaseBlock.ignoreMapAlpha), "_MainTex");
                if (_dark != null) Off(BakeKinds.MainColor, Grade.Dropped, F.Occlusion, null, null);
                needs = false;
            }
            if (bakeAlpha && !Can(BakeKinds.Masks)) { Off(BakeKinds.Masks, Grade.Dropped, F.AlphaMask, null, null); bakeAlpha = false; }
            if (!bakeAlpha) WriteAlpha(mode, raw, scale, offset);
            if (!needs && !bakeAlpha)
            {
                if (map != null && laidOut) Kept(F.BaseMap, nameof(BaseBlock.map), "_MainTex");
                return;
            }

            if (!fits) entries.Add(Add(Grade.Baked, F.BaseAdjust, null, null, "merged", -1));
            if (divides) entries.Add(Add(Grade.Baked, F.SurfacePremultipliedTexture, null, null, "merged", -1));
            if (_dark != null) entries.Add(Near(F.Occlusion, null, "_MainTex", "aoInColor"));
            if (bakeAlpha) entries.Add(Add(Grade.Baked, F.AlphaMask, null, null, "merged", -1));
            // Layers lie on the finished color, and a mask that does more than multiply works on the finished alpha.
            bool include = merged.Any(c => c.detail == null) || bakeAlpha || _flow;
            var block = new BaseBlock { map = map, color = b.color, opacity = b.opacity, ignoreMapAlpha = b.ignoreMapAlpha || !SeesAlpha, adjust = b.adjust };
            var before = Before(LilSlot.Main);
            var job = _flow ? BakeJobs.Workflow(block, m.pbr, FlowOut.Base, uv, before) : BakeJobs.BaseStack(new BaseStackInput
            {
                baseColor = block, includeColor = include, detail = merged.FirstOrDefault(c => c.detail != null)?.detail, layers = merged.Where(c => c.detail == null).Select(c => c.layer).ToList(),
                occlusion = _dark, alpha = bakeAlpha && m.alpha != null ? new AlphaBlock { mask = Live(m.alpha.mask), combine = m.alpha.combine, scale = m.alpha.scale * _seen, offset = m.alpha.offset * _seen } : null, unpremultiply = divides
            }, uv, before);
            var tint = _tint; bool seen = SeesAlpha; float stays = !alphaFits ? 1f : include ? opacity / Mathf.Max(b.opacity, 1e-4f) : opacity; var rest = include ? ColorValue.White : b.color;
            Bake(at, job, needs ? BakeKinds.MainColor : BakeKinds.Masks, seen ? ColorWriteMask.All : ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue, (x, h) =>
            {
                if (h.Error != null) { foreach (var entry in entries) { entry.grade = Grade.Dropped; entry.code = "bakeFailed"; entry.args = new[] { h.Error }; } return; }
                var k = h.IsConstant ? h.Constant : Vector4.one;
                x.SetBaked("_MainTex", h.IsConstant ? null : h.Texture);
                x.SetColor("_Color", rest * tint * new ColorValue(k.x * h.HdrScale.x, k.y * h.HdrScale.y, k.z * h.HdrScale.z), seen ? stays * k.w : b.opacity);
                if (adjusts && fits) ResetAdjust(x);
            });
        }

        static bool FitsAdjust(AdjustBlock a)
        {
            var plain = new AdjustBlock { ops = a.ops.Where(o => o.kind != ColorOpKind.GradientMap).ToList() };
            int gradients = a.ops.Count - plain.ops.Count;
            if (!plain.TryGetHsvg(out _, out _, out _, out _) || gradients > 1) return false;
            if (gradients == 1) { var last = a.ops[a.ops.Count - 1]; if (last.kind != ColorOpKind.GradientMap || last.mask != null || Live(last.gradient) == null) return false; }
            var mask = Live(a.mask);
            if (mask == null) return true;
            return !mask.IsConstant && OnSet(new At(null, LilSlot.Main, F.None, null), mask);
        }

        void WriteAdjust(AdjustBlock a)
        {
            var plain = new AdjustBlock { ops = a.ops.Where(o => o.kind != ColorOpKind.GradientMap).ToList() };
            plain.TryGetHsvg(out float hue, out float saturation, out float value, out float gamma);
            t.SetVector("_MainTexHSVG", new Vector4(hue, saturation, value, gamma));
            Kept(F.BaseAdjust, nameof(BaseBlock.adjust), "_MainTexHSVG");
            if (a.ops[a.ops.Count - 1] is ColorOp last && last.kind == ColorOpKind.GradientMap)
            {
                t.SetTexture("_MainGradationTex", last.gradient); t.SetFloat("_MainGradationStrength", last.amount);
                Kept(F.BaseAdjust, nameof(ColorOp.gradient), "_MainGradationTex");
            }
            if (Live(a.mask) is ScalarInput mask) Channel(new At("_MainColorAdjustMask", LilSlot.Main, F.BaseAdjust, nameof(AdjustBlock.mask)), mask, 0);
        }

        static void ResetAdjust(IMaterialAccess x)
        {
            x.SetVector("_MainTexHSVG", new Vector4(0f, 1f, 1f, 1f)); x.SetFloat("_MainGradationStrength", 0f);
            x.SetBaked("_MainGradationTex", null); x.SetBaked("_MainColorAdjustMask", null);
        }

        // ── Alpha ──

        /// <summary>The model's alpha the way lilToon has it: (texture alpha × _Color.a) op sat(raw × scale + offset). False = it can't be put like that.</summary>
        /// <param name="layers">The layers change alpha before the mask does.</param>
        /// <param name="mode">Null = it needs no mask.</param>
        bool AlphaFits(bool textureCounts, bool layers, ref float opacity, out AlphaCombine? mode, out ScalarInput raw, out float scale, out float offset)
        {
            mode = null; raw = null; scale = 0f; offset = 0f;
            if (!SeesAlpha) return true;
            var a = m.alpha;
            var v = Live(a?.mask);
            float k = a?.scale ?? 1f, o = a?.offset ?? 0f;
            if (a?.fresnel != null) { _seen = Seen(a.fresnel); k *= _seen; o *= _seen; Near(F.AlphaFresnel, null, "_Color", "fresnelAverage"); }
            var combine = a?.combine ?? AlphaCombine.Multiply;
            Split(v, out raw, out float s, out float p);
            if (v == null) combine = AlphaCombine.Multiply;
            if (shape.lite) return LiteAlpha(textureCounts, raw, combine, p, k, o, ref opacity);
            // Without a texture both numbers stay what they were.
            if (raw == null && v != null && v.times == null) { s = v.scale; p = v.offset; }

            if (combine == AlphaCombine.Replace) { mode = AlphaCombine.Replace; scale = s * k; offset = p * k + o; }
            else if (!textureCounts && !layers)
            {
                // Then the mask has all of it.
                float side = combine == AlphaCombine.Subtract ? -1f : 1f;
                mode = AlphaCombine.Replace;
                if (combine == AlphaCombine.Multiply) { scale = s * opacity * k; offset = p * opacity * k + o; } else { scale = side * s * k; offset = (opacity + side * p) * k + o; }
            }
            else if (combine == AlphaCombine.Multiply)
            {
                if (v == null)
                {
                    if (opacity * p * k > 1.0001f || opacity * p * k < 0f) return false;
                    opacity *= p * k;
                    if (o != 0f) { mode = o > 0f ? AlphaCombine.Add : AlphaCombine.Subtract; offset = Mathf.Abs(o); }
                }
                else
                {
                    if (o != 0f || k < 0f || k > 1f) return false;
                    mode = combine; scale = s * k; offset = p * k;
                }
            }
            else
            {
                if (k < 0f || opacity * k > 1.0001f) return false;
                opacity *= k;
                mode = combine; scale = s * k; offset = p * k + (combine == AlphaCombine.Add ? o : -o);
            }
            return true;
        }

        /// <summary>Lite only has the alpha of its color, so there it has to be a plain number.</summary>
        static bool LiteAlpha(bool textureCounts, ScalarInput raw, AlphaCombine combine, float p, float k, float o, ref float opacity)
        {
            if (raw != null || !textureCounts || combine != AlphaCombine.Multiply || o != 0f || opacity * p * k > 1.0001f || opacity * p * k < 0f) return false;
            opacity *= p * k;
            return true;
        }

        /// <summary>How much of it is seen on average on something round.</summary>
        static float Seen(FresnelAlphaBlock f)
        {
            float sum = 0f, total = 0f;
            for (int i = 0; i < 64; i++)
            {
                float nv = (i + 0.5f) / 64f, low = Mathf.Min(f.sharpness, f.width), x = f.width > low ? Mathf.Clamp01((nv - low) / (f.width - low)) : nv >= low ? 1f : 0f;
                float a = Mathf.Abs(Mathf.Lerp(1f, 1f - x * x * (3f - 2f * x), f.strength));
                sum += (f.invert ? 1f - a : a) * nv; total += nv;
            }
            return Mathf.Clamp01(sum / total);
        }

        void WriteAlpha(AlphaCombine? mode, ScalarInput raw, float scale, float offset)
        {
            if (!(mode is AlphaCombine how)) return;
            if (raw != null)
            {
                var at = new At("_AlphaMask", LilSlot.MainSt, F.AlphaMask, nameof(AlphaBlock.mask));
                if (!Channel(at, raw, 0)) { offset += scale * Middle(raw); scale = 0f; }
            }
            t.SetFloat("_AlphaMaskMode", (float)how + 1f);
            t.SetFloat("_AlphaMaskScale", scale); t.SetFloat("_AlphaMaskValue", offset);
            if (m.alpha == null) return;
            Kept(F.AlphaMask, nameof(AlphaBlock.combine), "_AlphaMaskMode"); Kept(F.AlphaMask, nameof(ScalarInput.scale), "_AlphaMaskScale"); Kept(F.AlphaMask, nameof(ScalarInput.offset), "_AlphaMaskValue");
        }

        // ── Layers ──

        void WriteLayer(Cover c, string which)
        {
            var l = c.layer; int i = c.index;
            string n = "_Main" + which, name = n + "Tex";
            t.SetFloat("_UseMain" + which + "Tex", 1f);
            var blend = l.blend; var color = l.color;
            // Below one half an overlay is the same as twice the product.
            if (blend == BlendKind.Overlay) color *= 2f;
            var map = Live(l.map); float strength = l.strength;
            bool adjusts = l.adjust != null && l.adjust.ops.Count > 0;
            if (map != null && !Picture(new At(name, LilSlot.Layer, c.field, c.isBase ? nameof(BaseBlock.map) : nameof(LayerBlock.map), i, 4), map, BakeKinds.MainColor, c.ignoreAlpha, adjusts ? l.adjust : null)) strength = 0f;
            if (map != null && map.uv != UvSource.Uv0) Kept(F.TexUvSet, null, name + "_UVMode", i);
            strength *= Mask(new At(n + "BlendMask", LilSlot.Main, c.field, nameof(LayerBlock.mask), i), l.mask);
            t.SetColor("_Color" + which, color, strength);
            if (!c.isBase) Kept(c.field, nameof(LayerBlock.color), "_Color" + which, i);
            SetBlend(name + "BlendMode", blend, c.field == F.Layers ? F.LayerBlend : c.field, nameof(LayerBlock.blend), i);
            if (l.alphaCombine is AlphaCombine alpha) { t.SetFloat(name + "AlphaMode", (float)alpha + 1f); if (!c.isBase) Kept(F.Layers, nameof(LayerBlock.alphaCombine), name + "AlphaMode", i); }
            t.SetFloat(n + "EnableLighting", l.lit);
            if (c.field != F.Layers) return;

            Kept(F.LayerUnlit, nameof(LayerBlock.lit), n + "EnableLighting", i);
            t.SetFloat(name + "_Cull", l.faces == FaceSide.Back ? 1f : l.faces == FaceSide.Front ? 2f : 0f);
            Flag(name + "IsDecal", l.clipToRect);
            if (l.clipToRect) Kept(F.LayerDecal, nameof(LayerBlock.clipToRect), name + "IsDecal", i);
            // Only a decal can be on one side.
            if (l.side != LayerSide.Both && !l.clipToRect) Lost(F.LayerDecal, nameof(LayerBlock.side), i);
            else { Flag(name + "IsLeftOnly", l.side == LayerSide.LeftOnly); Flag(name + "IsRightOnly", l.side == LayerSide.RightOnly); }
            Flag(name + "ShouldCopy", (l.mirror & LayerMirror.Copy) != 0); Flag(name + "ShouldFlipCopy", (l.mirror & LayerMirror.FlipCopy) != 0); Flag(name + "ShouldFlipMirror", (l.mirror & LayerMirror.FlipMirrored) != 0);
            if (l.flipbook == null) return;
            t.SetVector(name + "DecalAnimation", new Vector4(l.flipbook.columns, l.flipbook.rows, l.flipbook.frames, l.flipbook.fps));
            t.SetVector(name + "DecalSubParam", new Vector4(l.flipbook.frameScale.x, l.flipbook.frameScale.y, 0f, 1f));
            Kept(F.LayerFlipbook, null, name + "DecalAnimation", i);
        }

        // ── Normals and parallax ──

        void Normals()
        {
            var n = m.normal;
            var first = Live(n?.first?.map) == null ? null : n.first; var second = Live(n?.second?.map) == null ? null : n.second;
            if (shape.lite) { LostIf(first != null, F.NormalMap); LostIf(second != null, F.NormalSecond); return; }
            // Only the second one can use another UV set.
            bool moved = first != null && second == null && first.map.uv != UvSource.Uv0;
            if (moved) { second = first; first = null; }
            if (first != null && Bumps(new At("_BumpMap", LilSlot.MainSt, F.NormalMap, nameof(NormalLayer.map)), "_BumpScale", first, n.srpScale, out float scale))
            {
                t.SetFloat("_UseBumpMap", 1f); t.SetFloat("_BumpScale", scale);
                Kept(F.NormalMap, nameof(NormalLayer.scale), "_BumpScale");
            }
            if (second == null) return;
            var field = moved ? F.NormalMap : F.NormalSecond;
            var mask = Live(second.mask); bool masks = mask != null && !mask.IsConstant;
            var plain = new NormalLayer { map = second.map, scale = second.scale * (mask == null || masks ? 1f : mask.Constant) };
            if (!Bumps(new At("_Bump2ndMap", LilSlot.RawSt, field, nameof(NormalLayer.map), sets: 4), "_Bump2ndScale", plain, n.srpScale, out scale)) return;
            if (masks) scale *= Mask(new At("_Bump2ndScaleMask", LilSlot.MainSt, field, nameof(NormalLayer.mask)), mask);
            t.SetFloat("_UseBump2ndMap", 1f); t.SetFloat("_Bump2ndScale", scale);
            Kept(field, nameof(NormalLayer.scale), "_Bump2ndScale");
            if (first != null && (n.secondBlend == NormalBlend.Rnm || n.secondMaskLerp && masks)) Near(F.NormalSecond, nameof(NormalBlock.secondBlend), "_Bump2ndMap", "normalBlend");
        }

        bool Bumps(in At at, string number, NormalLayer layer, bool srpScale, out float scale)
        {
            // A mask has no slot of its own on the first one.
            var mask = Live(layer.mask);
            bool masks = mask != null && !mask.IsConstant, placed;
            scale = layer.scale * (mask == null || masks ? 1f : mask.Constant);
            int before = _result.bakes.Count;
            var one = new NormalLayer { map = layer.map, mask = masks ? mask : null, scale = layer.scale };
            placed = Place(at, layer.map, !masks, BakeKinds.Normal, outUv => BakeJobs.Normal(new NormalBlock { first = one, srpScale = srpScale }, uv, outUv));
            // A new one has the strength in it.
            if (_result.bakes.Count == before) return placed;
            float k = scale;
            var request = _result.bakes[before];
            request.apply = (x, h) =>
            {
                if (h.Error != null) return;
                x.SetBaked(request.targetProperty, h.Texture);
                if (h.St is Vector4 st) x.SetTiling(request.targetProperty, new Vector2(st.x, st.y), new Vector2(st.z, st.w));
                // The mask of the second one is still in its own slot.
                x.SetFloat(number, k == 0f ? 0f : x.GetFloat(number, 1f) / k);
            };
            return placed;
        }

        void Height()
        {
            var h = m.height;
            if (h == null || Live(h.map)?.IsConstant != false) return;
            Split(Live(h.map), out var raw, out float scale, out float offset);
            if (scale == 0f) return;
            if (!OnSet(new At("_ParallaxMap", LilSlot.Main, F.Height, null), raw)) { Lost(F.Height, code: "uvSet"); return; }
            if (!Channel(new At("_ParallaxMap", LilSlot.Main, F.Height, nameof(HeightBlock.map)), raw, 0)) return;
            t.SetFloat("_UseParallax", 1f); Flag("_UsePOM", h.steepParallax);
            t.SetFloat("_Parallax", h.amplitude * scale); t.SetFloat("_ParallaxOffset", (h.center - offset) / scale);
            Near(F.Height, nameof(HeightBlock.amplitude), "_Parallax", "heightClose"); Kept(F.Height, nameof(HeightBlock.center), "_ParallaxOffset");
        }
    }
}
