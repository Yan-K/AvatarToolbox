using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → Mochie Uber and Uber (Outline) (q9 §4.4–4.9). Shadows by a border on N·L or a ramp texture sampled at N·L/2 + 1/2; a border on the dark side only fits the ramp.
    /// The masks of the masking section are R of their texture on the main UV. Base color and the normal map go through UnityWriter, as Uber names them the way Standard does.</summary>
    internal sealed class MochieUberWriter : MochieWriting
    {
        readonly bool _outline;
        int _blend;                                                // 0 Opaque, 1 Cutout, 2 Dithered, 4 Fade, 5 Transparent
        bool _masks, _lit;

        public MochieUberWriter(MaterialModel model, IMaterialAccess target, bool outline, WriteOptions options, WriteResult result) : base(model, target, options, result) { _outline = outline; }

        public void Write()
        {
            Surface();
            Uv();
            _lit = Light();
            var plan = Base();
            if (_lit)
            {
                _base.Normal(true);
                Detail();
                Pbr(plan);
                Shade();
                Matcaps();
                Rim();
            }
            else Unlit();
            Emission();
            Outline();
            Rest();
            t.SetInt("_MaskingToggle", _masks ? 1 : 0);
            t.SetInt("_MaskingMode", 0);
            t.SetInt("_EnableMaskTransform", 0);
            _result.finish = Finish;
        }

        void Finish(IMaterialAccess target)
        {
            int queue = MochieState.UberSetup(target);
            target.SetPass("ShadowCaster", m.surface.castShadow);
            // A fallback that is none of Uber's names stays as it was.
            if (m.extra.vrcFallback != null && MochieState.FallbackKind(m.extra.vrcFallback) < 0) target.SetTag("VRCFallback", m.extra.vrcFallback);
            MochieState.StampVersion(target.Material);
            target.SetQueue(queue);
        }

        // ── Render state ──

        void Surface()
        {
            var s = m.surface;
            _base.LoseBlend();
            bool fades = m.pbr?.fadeWithAlpha ?? UnityWriter.Fades(m);
            _blend = _mode == SurfaceMode.Opaque ? 0 : _mode == SurfaceMode.Cutout ? s.dither ? 2 : 1 : s.dither ? 2 : fades ? 4 : 5;
            t.SetInt("_BlendMode", _blend);
            if (_blend == 2) { Kept(F.SurfaceDither, nameof(SurfaceBlock.dither), "_BlendMode"); if (_mode == SurfaceMode.Transparent) Near(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode", "ditherPattern"); }
            else if (_blend >= 4) Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode");
            if (_blend >= 4 && m.pbr != null) Kept(F.PbrFadeSplit, nameof(PbrBlock.fadeWithAlpha), "_BlendMode");
            if (s.cutoff is float cutoff)
            {
                t.SetFloat("_Cutoff", cutoff);
                if (_blend >= 1 && _blend <= 3) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); else Lost(F.SurfaceCutout, nameof(SurfaceBlock.cutoff));
            }
            // Cutout always smooths its edge with alpha to coverage.
            if (_blend == 1 && !s.alphaToMask) Near(F.SurfaceCutout, nameof(SurfaceBlock.alphaToMask), "_ATM", "softEdge");
            // Fade keeps the depth writing it has.
            bool zWrite = s.zWrite ?? _blend < 4;
            t.SetInt("_ZWrite", _blend < 4 || _blend == 4 && zWrite ? 1 : 0);
            if (_blend == 5 && zWrite) Lost(F.SurfaceTransparent, nameof(SurfaceBlock.zWrite));
            t.SetInt("_ZTest", (int)s.zTest);
            t.SetInt("_CullingMode", (int)s.cull);
            t.SetInt("_FlipBackfaceNormals", s.flipBackNormal ? 1 : 0);
            if (s.cull != CullMode.Back) { Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_CullingMode"); Kept(F.SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_FlipBackfaceNormals"); }
            t.SetInt("_QueueOffset", s.queueOffset);
            if (s.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_QueueOffset");
            var st = s.stencil;
            if (st != null && !st.IsDefault)
            {
                t.SetInt("_StencilRef", Mathf.Clamp(st.reference, 1, 255)); t.SetInt("_StencilCompare", (int)st.compare);
                t.SetInt("_StencilPass", (int)st.pass); t.SetInt("_StencilFail", (int)st.fail); t.SetInt("_StencilZFail", (int)st.zFail);
                if (st.readMask != 255 || st.writeMask != 255 || st.reference < 1) Near(F.SurfaceStencil, null, "_StencilRef", "stencilSimple"); else Kept(F.SurfaceStencil, null, "_StencilRef");
            }
            LostIf(s.backFace != null && s.cull != CullMode.Back, F.SurfaceBackFace);
            LostIf(s.depthPrepass, F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, F.None, nameof(SurfaceBlock.offsetUnits));
            LostIf(s.colorMask != ColorWriteMask.All, F.None, nameof(SurfaceBlock.colorMask));
            LostIf(!s.fog, F.None, nameof(SurfaceBlock.fog));
            _base.LoseCasterBias();
        }

        /// <summary>ST, then the scroll, then Rotate2D: the other way round, about the corner.</summary>
        void Uv()
        {
            var u = m.mainUv;
            t.SetVector("_MainTexScroll", new Vector4(u.scroll.x, u.scroll.y, 0f, 0f));
            if (u.scroll != Vector2.zero) Kept(F.MainUvMotion, nameof(UvTransform.scroll), "_MainTexScroll");
            t.SetFloat("_MainTexRot", -u.rotation);
            if (u.rotation != 0f)
            {
                if (u.order == UvOrder.TileThenRotate && u.pivot == Vector2.zero && u.scroll == Vector2.zero) Kept(F.MainUvTiling, nameof(UvTransform.rotation), "_MainTexRot");
                else Near(F.MainUvTiling, nameof(UvTransform.rotation), "_MainTexRot", "uvChain");
            }
            LostIf(u.rotationSpeed != 0f, F.MainUvMotion, nameof(UvTransform.rotationSpeed));
            LostIf(m.uvMotionMask != null, F.MainUvMotion, nameof(MaterialModel.uvMotionMask));
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
        }

        /// <summary>A mask of the masking section: R of its texture on the main UV. A constant comes back as a multiplier and leaves the slot empty.</summary>
        float Mask(ScalarInput v, string property, F field, string member, int index = -1)
        {
            v = Live(v);
            t.SetTexture(property, null);
            if (v == null) return 1f;
            if (v.IsConstant) return v.Constant;
            _masks = true;
            float k = 1f;
            Channel(v, property, 0, field, member, x => k = x, index);
            return k;
        }

        // ── Light ──

        /// <summary>Shading off is unlit. Otherwise Mochie's own lighting, or OpenLit where the source has a lower limit of light.</summary>
        bool Light()
        {
            var l = m.lighting;
            bool unlit = l.model == LightingModel.Unlit || l.unlit >= 1f;
            t.SetInt("_RenderMode", unlit ? 0 : 1);
            if (unlit) { Kept(F.LightingUnlit, null, "_RenderMode"); return false; }
            if (l.unlit > 0f) Near(F.LightingUnlit, nameof(LightingBlock.unlit), null, "partUnlit");
            bool openLit = l.min != null;
            t.SetInt("_LightingModel", openLit ? 1 : 0);
            if (openLit)
            {
                t.SetFloat("_MinBrightness", Mathf.Clamp01(l.min.Value));
                t.SetFloat("_MaxBrightness", Mathf.Clamp(l.max ?? 10f, 0f, 10f));
                if (l.min > 1f || l.max > 10f) Near(F.LightingMinMax, nameof(LightingBlock.min), "_MinBrightness", "clamped"); else Kept(F.LightingMinMax, nameof(LightingBlock.min), "_MinBrightness");
                if (l.indirectFlatten < 1f) Near(F.LightingFlat, nameof(LightingBlock.indirectFlatten), "_LightingModel", "shadingClose");
            }
            else
            {
                t.SetFloat("_SHStr", Mathf.Clamp01(1f - l.indirectFlatten));
                if (l.indirectFlatten > 0f) Kept(F.LightingFlat, nameof(LightingBlock.indirectFlatten), "_SHStr");
            }
            // Never brighter than the base color.
            t.SetInt("_ColorPreservation", l.max != null && l.max <= 1f ? 1 : 0);
            if (!openLit && l.max != null) { if (Mathf.Abs(l.max.Value - 1f) < 1e-3f) Kept(F.LightingMinMax, nameof(LightingBlock.max), "_ColorPreservation"); else Near(F.LightingMinMax, nameof(LightingBlock.max), "_ColorPreservation", "clamped"); }
            t.SetFloat("_LightSaturation", 1f - Mathf.Clamp01(l.monochrome));
            if (l.monochrome > 0f) Near(F.LightingMonochrome, nameof(LightingBlock.monochrome), "_LightSaturation", "grayFormula");
            t.SetInt("_StaticLightDirToggle", l.direction != null ? 1 : 0);
            if (l.direction != null)
            {
                var d = l.direction.direction;
                t.SetVector("_StaticLightDir", new Vector4(d.x, d.y, d.z, 0f));
                if (l.direction.replace && !l.direction.objectSpace) Kept(F.LightingDirection, null, "_StaticLightDir"); else Near(F.LightingDirection, null, "_StaticLightDir", "shadingClose");
            }
            LostIf(l.vertexLights != 1f, F.None, nameof(LightingBlock.vertexLights));
            return true;
        }

        /// <summary>What needs light is gone when shading is off.</summary>
        void Unlit()
        {
            LostIf(m.normal?.first != null, F.NormalMap);
            LostIf(m.normal?.second != null, F.NormalSecond);
            LostIf(m.height != null, F.Height);
            LostIf(m.occlusion != null && !(m.occlusion.IsConstant && m.occlusion.Constant >= 0.999f), F.Occlusion);
            if (m.pbr != null) { Lost(m.pbr.workflow == PbrWorkflow.Metallic ? F.PbrMetallic : F.PbrSpecularWorkflow); Lost(F.PbrSmoothness); }
            LostIf(m.blinnPhong != null, F.BlinnPhong);
            LostIf(m.shade != null, F.ShadeStep1);
            LostIf(m.toonSpec != null, F.ToonSpec);
            for (int i = 0; i < m.matcaps.Count; i++) Lost(F.Matcap, null, i);
            for (int i = 0; i < m.rims.Count; i++) Lost(F.Rim, null, i);
            LostIf(m.refraction != null, F.Refraction);
        }

        // ── Base color ──

        /// <summary>An alpha mask that is one channel of a texture on the first UV set, with an ST of its own.</summary>
        bool OwnAlpha(out TexInput tex, out int channel, out float k, out Placed place)
        {
            tex = null; channel = -1; k = 1f; place = default;
            var a = m.alpha;
            return _mode != SurfaceMode.Opaque && a != null && a.combine == AlphaCombine.Replace && a.fresnel == null && Mathf.Abs(a.scale + a.offset - 1f) < 1e-4f && a.scale >= 0f && a.scale <= 1f
                && Single(Live(a.mask), out tex, out channel, out k) && k >= 0f && k <= 1f && Place(tex, 0, false, false, UvOrder.TileThenRotate, Vector2.zero, out place) && place.scroll == Vector2.zero && !place.moves;
        }

        BasePlan Base()
        {
            bool alpha = OwnAlpha(out var mask, out int channel, out float k, out var place);
            bool filters = Filters(m.baseColor.adjust);
            bool mergeDetail = m.detail != null && (!_lit || !DetailFits(out _, out _));
            var adjust = m.baseColor.adjust; var oldAlpha = m.alpha;
            if (filters) m.baseColor.adjust = null;
            if (alpha) m.alpha = null;
            BasePlan plan;
            try { plan = _base.PlanBase(mergeDetail, false, m.surface.mode == SurfaceMode.PremultipliedTexture); }
            finally { m.baseColor.adjust = adjust; m.alpha = oldAlpha; }
            if (alpha) { plan.opacity = k; plan.ignoreMapAlpha = false; }
            _base.WriteBase(plan, "_MainTex", "_Color");

            t.SetInt("_UseAlphaMask", alpha ? 1 : 0);
            t.SetFloat("_AlphaStrength", alpha ? m.alpha.scale : 1f);
            if (alpha)
            {
                t.SetTexture("_AlphaMask", mask);
                t.SetTiling("_AlphaMask", place.tiling, place.offset);
                t.SetInt("_AlphaMaskChannel", channel);
                Kept(F.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMask");
            }
            var b = m.baseColor;
            t.SetFloat("_VertexColor", Mathf.Clamp01(Mathf.Max(b.vertexColor, b.vertexAlpha)));
            if (b.vertexColor > 0f || b.vertexAlpha > 0f)
            {
                if (Mathf.Abs(b.vertexColor - b.vertexAlpha) > 1e-3f && (_mode != SurfaceMode.Opaque || b.vertexColor == 0f)) Near(F.BaseVertexColor, nameof(BaseBlock.vertexAlpha), "_VertexColor", "vertexStrength");
                else Kept(F.BaseVertexColor, nameof(BaseBlock.vertexColor), "_VertexColor");
            }
            return plan;
        }

        /// <summary>Hue, saturation, contrast and brightness, in Uber's order; a mask over all of them is the filter mask.</summary>
        bool Filters(AdjustBlock a)
        {
            t.SetInt("_Filtering", 0);
            t.SetInt("_PostFiltering", 0);
            if (a == null || a.ops.Count == 0) return false;
            var order = new[] { ColorOpKind.HueHsv, ColorOpKind.HueOklab, ColorOpKind.SaturationLuma, ColorOpKind.Contrast, ColorOpKind.Brightness };
            int last = -1;
            foreach (var op in a.ops)
            {
                int at = Array.IndexOf(order, op.kind);
                if (at <= last || op.mask != null || op.kind == ColorOpKind.HueOklab && last == 0) return false;
                last = at;
            }
            var mask = Live(a.mask);
            if (mask != null && !mask.IsConstant && !OnUv0(mask)) return false;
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
            if (mask != null && mask.IsConstant && mask.Constant < 0.999f) Near(F.BaseAdjust, nameof(AdjustBlock.mask), null, "average");
            else if (mask != null) Mask(mask, "_FilterMask", F.BaseAdjust, nameof(AdjustBlock.mask));
            return true;
        }

        // ── Detail ──

        bool DetailFits(out Placed place, out int blend)
        {
            place = default; blend = 3;
            var d = m.detail; var albedo = Live(d?.albedo);
            if (albedo == null) return true;
            if (d.mode == DetailMode.X2Linear || d.mode == DetailMode.HdrpOverlay) return false;
            blend = MochieRead.DetailNumber(d.mode);
            return Place(albedo, 2, false, true, UvOrder.TileThenRotate, Vector2.zero, out place) && !place.moves;
        }

        /// <summary>The detail color and normal share the ST of _DetailAlbedoMap, _UVSec, _DetailScroll and _DetailRot, and the detail mask.</summary>
        void Detail()
        {
            var d = m.detail; var second = m.normal?.second;
            var albedo = Live(d?.albedo); var bumps = Live(second?.map);
            t.SetTexture("_DetailAlbedoMap", null); t.SetTexture("_DetailNormalMap", null);
            bool fits = DetailFits(out var place, out int blend);
            if (albedo != null && !fits) albedo = null;   // went into the main texture
            if (albedo == null && bumps == null) return;
            if (albedo == null && !(Place(bumps, 2, false, true, UvOrder.TileThenRotate, Vector2.zero, out place) && !place.moves)) { Lost(F.NormalSecond, nameof(NormalLayer.map), -1, "uvSet"); return; }

            t.SetTiling("_DetailAlbedoMap", place.tiling, place.offset);
            t.SetInt("_UVSec", place.set);
            t.SetVector("_DetailScroll", new Vector4(place.scroll.x, place.scroll.y, 0f, 0f));
            t.SetFloat("_DetailRot", -place.rotation);
            if (place.set != 0) Kept(F.TexUvSet, null, "_UVSec");
            if (place.tiling != Vector2.one || place.offset != Vector2.zero) Kept(F.TexOwnTiling, null, "_DetailAlbedoMap_ST");
            var mask = albedo != null ? d.mask : second.mask;
            float k = Mask(mask, "_DetailMask", albedo != null ? F.DetailAlbedo : F.NormalSecond, nameof(DetailBlock.mask));

            if (albedo != null)
            {
                t.SetTexture("_DetailAlbedoMap", albedo);
                t.SetInt("_DetailAlbedoBlending", blend);
                t.SetFloat("_DetailAlbedoStrength", d.strength * k);
                Kept(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap");
            }
            if (bumps == null) return;
            bool samePlace = albedo == null || Place(bumps, 2, false, true, UvOrder.TileThenRotate, Vector2.zero, out var bp) && bp.set == place.set && bp.tiling == place.tiling && bp.offset == place.offset && bp.rotation == place.rotation && bp.scroll == place.scroll;
            if (!samePlace) { Lost(F.NormalSecond, nameof(NormalLayer.map), -1, "uvSet"); return; }
            t.SetTexture("_DetailNormalMap", bumps);
            t.SetFloat("_DetailNormalMapScale", second.scale * (albedo == null ? k : 1f));
            Kept(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
            bool sameMask = albedo == null || Live(second.mask) == null && Live(d.mask) == null || second.mask?.tex?.texture == d.mask?.tex?.texture && second.mask?.SingleChannel == d.mask?.SingleChannel;
            if (!sameMask) Near(F.NormalSecond, nameof(NormalLayer.mask), "_DetailMask", "sharedMask");
            if (m.normal.secondBlend != NormalBlend.Whiteout) Near(F.NormalSecond, nameof(NormalBlock.secondBlend), null, "normalBlend");
        }

        // ── Metallic, roughness, highlights ──

        static ScalarInput Invert(ScalarInput v) => v.IsConstant ? ScalarInput.Const(1f - v.Constant)
            : new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = -v.scale, offset = 1f - v.offset, clamp01 = v.clamp01, times = v.times, sourceProperty = v.sourceProperty };

        /// <summary>v × scale + offset by the filtering remap of that value: Remap(v, 0, 1, min, max).</summary>
        void Remap(string filtering, string min, string max, float scale, float offset)
        {
            bool on = Mathf.Abs(scale - 1f) > 1e-5f || Mathf.Abs(offset) > 1e-5f;
            t.SetInt(filtering, on ? 1 : 0);
            t.SetFloat(min, on ? offset : 0f);
            t.SetFloat(max, on ? offset + scale : 1f);
        }

        /// <summary>One number into R of a slot that replaces a constant, with the filter's remap for its multiplier.</summary>
        void Slot(ScalarInput v, string slot, string constName, string filtering, string min, string max, F field, string member)
        {
            Remap(filtering, min, max, 1f, 0f);
            t.SetTexture(slot, null);
            if (v.IsConstant) { t.SetFloat(constName, v.Constant); Kept(field, member, constName); return; }
            if (!OnUv0(v)) { t.SetFloat(constName, Middle(v)); Near(field, member, constName, "uvSet"); return; }
            if (v.times == null && v.SingleChannel == 0 && Fits(v.tex))
            {
                t.SetTexture(slot, v.tex);
                Remap(filtering, min, max, v.scale, v.offset);
                Kept(field, member, slot);
                return;
            }
            if (!_options.CanBake(BakeKinds.Masks)) { t.SetFloat(constName, Middle(v)); Off(BakeKinds.Masks, field, member, constName, -1, Grade.Approx); return; }
            Bake(BakeJobs.Pack(v, null, null, null, _uv, _uvMatrix), slot, BakeKinds.Masks, field, -1, Only(0), null);
        }

        void Pbr(BasePlan plan)
        {
            var p = m.pbr;
            bool specular = UnityWriter.NeedsSpecular(m);
            bool toon = m.toonSpec != null;
            var s = _base.Shines(specular, plan, true);
            // Off is the toggle; the strength then stays as a new material has it.
            t.SetInt("_ReflectionsToggle", s.environment > 0f ? 1 : 0);
            if (s.environment > 0f) t.SetFloat("_ReflectionStr", s.environment);
            t.SetInt("_SpecularToggle", s.highlight > 0f || toon ? 1 : 0);
            if (s.highlight > 0f) t.SetFloat("_SpecStr", s.highlight);
            t.SetInt("_Specular", toon ? 3 : p != null && p.anisotropy != 0f ? 1 : 0);
            t.SetInt("_GSAA", p != null && p.specularAA ? 1 : 0);
            t.SetInt("_Reflections", 0);
            if (p != null)
            {
                Kept(F.PbrEnvironment, nameof(PbrBlock.environment), "_ReflectionStr");
                if (toon && s.highlight > 0f) Lost(F.PbrHighlight, nameof(PbrBlock.highlight), -1, "tooMany");
                else Kept(F.PbrHighlight, nameof(PbrBlock.highlight), "_SpecStr");
                if (p.anisotropy != 0f && !toon) Near(F.PbrAnisotropy, nameof(PbrBlock.anisotropy), "_Specular", "anisotropyClose");
                if (p.specularAA) Kept(F.PbrHighlight, nameof(PbrBlock.specularAA), "_GSAA");
                t.SetColor("_SpecCol", p.tint, 1f);
                t.SetColor("_ReflCol", p.tint, 1f);
                if (p.cubemap?.cubemap != null)
                {
                    t.SetInt("_Reflections", 1);
                    t.SetBaked("_ReflCube", p.cubemap.cubemap);
                    t.SetColor("_ReflCol", p.tint * p.cubemap.color, 1f);
                    if (p.cubemap.overrideProbe) Kept(F.PbrCubemap, null, "_ReflCube"); else Near(F.PbrCubemap, nameof(CubemapBlock.overrideProbe), "_ReflCube", "reflectionCube");
                }
            }
            if (specular) { Specular(s); }
            else if (!Packed(Live(s.metallic) ?? ScalarInput.Const(0f), Invert(Live(s.smoothness) ?? ScalarInput.Const(0.5f))))
            {
                t.SetInt("_PBRWorkflow", 0);
                Slot(Live(s.metallic) ?? ScalarInput.Const(0f), "_MetallicGlossMap", "_Metallic", "_MetallicFiltering", "_MetallicRemapMin", "_MetallicRemapMax", F.PbrMetallic, nameof(PbrBlock.metallic));
                Slot(Invert(Live(s.smoothness) ?? ScalarInput.Const(0.5f)), "_SpecGlossMap", "_Glossiness", "_RoughnessFiltering", "_RoughRemapMin", "_RoughRemapMax", F.PbrSmoothness, nameof(PbrBlock.smoothness));
                Occlusion();
                _base.Height();
            }
            if (toon) ToonSpec();
        }

        /// <summary>The model darkens only the light from the surroundings with occlusion.</summary>
        void Occlusion()
        {
            var ao = Live(m.occlusion);
            if (ao == null || ao.IsConstant && ao.Constant >= 0.999f) return;
            t.SetInt("_DirectAO", 0);
            t.SetInt("_IndirectAO", 1);
            _base.Occlusion();
        }

        /// <summary>Metallic, roughness and occlusion already channels of one texture on the main UV: the packed workflow with the remaps takes it as it is.</summary>
        bool Packed(ScalarInput metal, ScalarInput rough)
        {
            TexInput packed = null;
            bool Of(ScalarInput v)
            {
                if (v.IsConstant) return true;
                if (v.tex == null || v.times != null || v.SingleChannel < 0 || !Fits(v.tex)) return false;
                if (packed == null) packed = v.tex;
                return packed.texture == v.tex.texture && packed.transform.tiling == v.tex.transform.tiling && packed.transform.offset == v.tex.transform.offset;
            }
            var ao = Live(m.occlusion);
            bool aoIn = ao != null && !ao.IsConstant && ao.times == null && Mathf.Abs(ao.scale + ao.offset - 1f) < 1e-4f && ao.tex != null && ao.SingleChannel >= 0;
            if (!Of(metal) || !Of(rough) || packed == null || metal.IsConstant && rough.IsConstant) return false;
            if (aoIn && !Of(ao) || ao != null && !aoIn && !(ao.IsConstant && ao.Constant >= 0.999f)) return false;
            t.SetInt("_PBRWorkflow", 3);
            t.SetTexture("_PackedMap", packed);
            // A constant takes any channel and gets its value from the remap.
            t.SetInt("_MetallicChannel", metal.IsConstant ? 0 : metal.SingleChannel);
            Remap("_MetallicFiltering", "_MetallicRemapMin", "_MetallicRemapMax", metal.IsConstant ? 0f : metal.scale, metal.IsConstant ? metal.Constant : metal.offset);
            t.SetInt("_RoughnessChannel", rough.IsConstant ? 1 : rough.SingleChannel);
            Remap("_RoughnessFiltering", "_RoughRemapMin", "_RoughRemapMax", rough.IsConstant ? 0f : rough.scale, rough.IsConstant ? rough.Constant : rough.offset);
            t.SetInt("_OcclusionChannel", aoIn ? ao.SingleChannel : 2);
            t.SetFloat("_OcclusionStrength", aoIn ? ao.scale : 0f);
            if (aoIn) { t.SetInt("_DirectAO", 0); t.SetInt("_IndirectAO", 1); }
            Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_PackedMap");
            Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_PackedMap");
            if (aoIn) Kept(F.Occlusion, null, "_PackedMap");
            // Height comes from the same texture's alpha here, or not at all.
            var h = m.height; var hm = Live(h?.map);
            bool heightIn = hm != null && !hm.IsConstant && hm.tex?.texture == packed.texture && hm.SingleChannel == 3 && hm.scale == 1f && hm.offset == 0f;
            t.SetInt("_EnablePackedHeight", heightIn ? 1 : 0);
            if (heightIn) { t.SetFloat("_Parallax", h.amplitude); Near(F.Height, nameof(HeightBlock.amplitude), "_Parallax", "heightClose"); }
            else LostIf(hm != null && !hm.IsConstant && h.amplitude != 0f, F.Height);
            return true;
        }

        /// <summary>The specular color as the RGB of _SpecGlossMap and smoothness in its alpha, or _SpecCol and _GlossMapScale.</summary>
        void Specular(Shine s)
        {
            t.SetInt("_PBRWorkflow", 2);
            var smooth = Live(s.smoothness) ?? ScalarInput.Const(0.5f);
            var map = Live(m.pbr?.specularMap);
            bool flat = s.f0 != null && s.f0.All(c => c.IsConstant);
            t.SetTexture("_SpecGlossMap", null);
            Remap("_SmoothnessFiltering", "_SmoothRemapMin", "_SmoothRemapMax", 1f, 0f);
            if (flat && smooth.IsConstant)
            {
                t.SetColor("_SpecCol", new ColorValue(s.f0[0].Constant, s.f0[1].Constant, s.f0[2].Constant), 1f);
                t.SetFloat("_GlossMapScale", smooth.Constant);
                Kept(F.PbrSpecularWorkflow, nameof(PbrBlock.specular), "_SpecCol");
                Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_GlossMapScale");
            }
            else if (map != null && Fits(map) && s.f0Map == map && Single(smooth, out var st, out int sc, out float sk) && st.texture == map.texture && sc == 3)
            {
                t.SetTexture("_SpecGlossMap", map);
                t.SetFloat("_GlossMapScale", sk);
                Kept(F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), "_SpecGlossMap");
                Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_SpecGlossMap");
            }
            else if (s.f0 != null && _options.CanBake(BakeKinds.Masks) && OnUv0(smooth) && s.f0.All(OnUv0))
            {
                t.SetFloat("_GlossMapScale", 1f);
                var entry = Add(Grade.Baked, F.PbrSpecularWorkflow, nameof(PbrBlock.specular), "_SpecGlossMap", null, -1);
                Bake(BakeJobs.Pack(s.f0[0], s.f0[1], s.f0[2], smooth, _uv, _uvMatrix, OutKind.ColorAlpha), "_SpecGlossMap", BakeKinds.Masks, F.PbrSpecularWorkflow, -1, ColorWriteMask.All, (target, h) =>
                {
                    if (h.Error != null) { Failed(entry, h, Grade.Approx); return; }
                    target.SetBaked("_SpecGlossMap", h.Texture);
                });
                t.SetColor("_SpecCol", new ColorValue(Middle(s.f0[0]), Middle(s.f0[1]), Middle(s.f0[2])), 1f);
            }
            else
            {
                var c = s.f0 == null ? ColorValue.Gray(0.04f) : new ColorValue(Middle(s.f0[0]), Middle(s.f0[1]), Middle(s.f0[2]));
                t.SetColor("_SpecCol", c, 1f);
                t.SetFloat("_GlossMapScale", Middle(smooth));
                Off(BakeKinds.Masks, F.PbrSpecularWorkflow, nameof(PbrBlock.specular), "_SpecCol", -1, Grade.Approx);
            }
            Occlusion();
            _base.Height();
        }

        /// <summary>pow(N·H, 1/roughness) through a border at _SpecBorder, _SpecBlur wide (the lilToon formula).</summary>
        void ToonSpec()
        {
            var sp = m.toonSpec;
            float smooth = Middle(Live(sp.smoothness));
            t.SetFloat("_SpecBorder", Mathf.Clamp01((sp.min + sp.max) * 0.5f));
            t.SetFloat("_SpecBlur", Mathf.Clamp01(sp.max - sp.min));
            t.SetInt("_SpecUseRough", 1);
            t.SetFloat("_SpecRough", Mathf.Clamp((1f - smooth) * (1f - smooth), 0f, 2f));
            var color = sp.color;
            if (Live(sp.map) != null) { color *= Average(sp.map); Near(F.ToonSpec, nameof(ToonSpecBlock.map), "_SpecCol", "average"); }
            t.SetColor("_SpecCol", color, 1f);
            t.SetFloat("_SpecStr", Mathf.Clamp01(sp.strength) * Mask(sp.mask, "_SpecularMask", F.ToonSpec, nameof(ToonSpecBlock.mask)));
            Near(F.ToonSpec, null, "_Specular", "highlightClose");
            LostIf(sp.shadowMask > 0f, F.ToonSpec, nameof(ToonSpecBlock.shadowMask));
            if (sp.blend != BlendKind.Add) Near(F.ToonSpec, nameof(ToonSpecBlock.blend), null, "blendClose");
        }

        // ── Toon shadows ──

        /// <summary>A border at N·L ≥ 0 is the manual ramp: linearstep(0, width, N·L − pos); in h = N·L/2 + 1/2 that is pos = 2·min − 1, width = 2·(max − min). Everything else is drawn into _ShadowRamp.</summary>
        void Shade()
        {
            var l = m.lighting; var shade = m.shade;
            bool toon = l.model == LightingModel.Toon && shade != null && (shade.ramp != null || shade.steps.Count > 0);
            bool flat = l.model == LightingModel.Flat;
            t.SetInt("_ShadowToggle", flat ? 0 : 1);
            t.SetInt("_ToonRampToggle", 1);
            t.SetInt("_RampWeight", 0);
            // _ShadowRamp keeps Mochie's own ramp unless one is written: only _ShadowMode 1 reads it.
            t.SetTexture("_ShadowMask", null);
            float receive = toon ? shade.ramp?.receiveShadow ?? shade.steps[0].receiveShadow : l.receiveShadow;
            t.SetInt("_RealtimeShadowToggle", receive > 0f ? 1 : 0);
            t.SetFloat("_DirShadowStr", Mathf.Clamp01(receive));
            if (receive < 1f) Kept(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_DirShadowStr");
            if (flat) { Kept(F.LightingFlat, null, "_ShadowToggle"); return; }
            if (!toon)
            {
                // Lambert: from N·L = 0 up over the whole width.
                Manual(0f, 1f, ColorValue.Black, 1f);
                if (l.model == LightingModel.Lambert) Kept(F.LightingLambert, null, "_RampWidth0"); else Near(F.LightingLambert, null, "_RampWidth0", "shadingClose");
                return;
            }

            LostIf(shade.border != null, F.ShadeBorderTint);
            LostIf(shade.sdf != null, F.ShadeSdf);
            LostIf(shade.flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            LostIf(shade.backfaceShadow > 0f, F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            LostIf(shade.environmentStrength > 0f, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            LostIf(shade.selfTint > 0f, F.ShadeColorAlbedo, nameof(ToonShadeBlock.selfTint));
            int toonReceive = shade.receiveMode == ShadowReceiveMode.DarkenLight ? 0 : 1;
            foreach (var n in new[] { "_DirShadowToon", "_PointShadowToon", "_SpotShadowToon" }) t.SetInt(n, toonReceive);
            if (shade.receiveMode == ShadowReceiveMode.AfterBorder && receive > 0f) Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), null, "shadowReceive");
            float strength = Mask(shade.strength, "_ShadowMask", F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));

            var step = shade.ramp == null ? shade.steps[0] : null;
            bool manual = step != null && shade.steps.Count == 1 && step.min >= 0.5f - 1e-4f && step.max - step.min <= 0.5f + 1e-4f && step.source == ShadeSource.Albedo && Live(step.map) == null
                && Live(step.blurMap) == null && step.normalStrength == 1f && (Live(step.borderMap) == null || BorderFits(step.borderMap));
            if (manual) { Steps(step, strength); return; }
            // A ramp texture over the whole of N·L/2 + 1/2 goes in as it is; Uber reads it along the diagonal, which is the same for a ramp that only changes from left to right.
            var given = shade.ramp;
            if (given != null && (given.samples == null || given.samples.Length == 0) && Live(given.map) != null && given.range == new Vector2(0f, 1f) && given.map.slice < 0)
            {
                t.SetInt("_ShadowMode", 1);
                t.SetTexture("_ShadowRamp", given.map);
                t.SetFloat("_ShadowStr", Mathf.Clamp01(strength));
                Kept(F.ShadeRamp, null, "_ShadowRamp");
                return;
            }
            if (_options.CanBake(BakeKinds.Shadow))
            {
                t.SetInt("_ShadowMode", 1);
                t.SetFloat("_ShadowStr", Mathf.Clamp01(strength));
                var entry = Add(Grade.Baked, F.ShadeRamp, null, "_ShadowRamp", null, -1);
                if (shade.ramp == null) for (int i = 0; i < shade.steps.Count; i++) Add(Grade.Baked, (F)((int)F.ShadeStep1 + Mathf.Min(i, 2)), null, "_ShadowRamp", "merged", -1);
                var albedo = m.baseColor.color * Average(m.baseColor.map);
                Bake(BakeJobs.Ramp(shade, albedo, true), "_ShadowRamp", BakeKinds.Shadow, F.ShadeRamp, -1, Rgb, (target, h) =>
                {
                    if (h.Error != null) { Failed(entry, h); return; }
                    target.SetBaked("_ShadowRamp", h.IsConstant ? null : h.Texture);
                    if (h.IsConstant) target.SetInt("_ShadowMode", 0);
                });
                LostIf(step != null && Live(step.borderMap) != null, F.ShadeBorderMap);
                return;
            }
            // The user wants no ramp: the closest border the manual ramp has.
            var first = step ?? new ShadeStep { min = 0.5f, max = 0.55f, color = ColorValue.Gray(0.5f) };
            var close = new ShadeStep { min = Mathf.Clamp(first.min, 0.5f, 1f), max = Mathf.Clamp(first.max, 0.5f, 1f), curve = first.curve, color = first.source == ShadeSource.Albedo ? first.color : first.color * Average(first.map), strength = first.strength, receiveShadow = first.receiveShadow };
            if (close.max - close.min > 0.5f) close.max = close.min + 0.5f;
            Manual(2f * close.min - 1f, 2f * (close.max - close.min), close.color, first.strength * strength);
            Off(BakeKinds.Shadow, shade.ramp != null ? F.ShadeRamp : F.ShadeStep1, null, "_RampPos", -1, Grade.Approx);
            for (int i = 1; i < shade.steps.Count; i++) Lost(i == 1 ? F.ShadeStep2 : F.ShadeStep3, null, -1, "tooMany");
        }

        void Manual(float pos, float width, ColorValue tint, float strength)
        {
            t.SetInt("_ShadowMode", 0);
            t.SetFloat("_RampPos", Mathf.Clamp(pos, -1f, 1f));
            t.SetFloat("_RampWidth0", Mathf.Clamp(width, 0.005f, 1f));
            t.SetColor("_ShadowTint", tint, 1f);
            t.SetFloat("_ShadowStr", Mathf.Clamp01(strength));
        }

        void Steps(ShadeStep step, float strength)
        {
            float min = step.min, max = step.max;
            if (step.curve == EdgeCurve.Smoothstep)
            {
                // The same middle; a line 1.266 times as narrow comes closest (q6 §10.2).
                float middle = (min + max) / 2f, half = (max - min) / 1.266f / 2f;
                min = Mathf.Max(0.5f, middle - half); max = middle + half;
                Near(F.ShadeStep1, nameof(ShadeStep.curve), null, "softCurve");
            }
            Manual(2f * min - 1f, 2f * (max - min), step.color, step.strength * strength);
            if (2f * (max - min) < 0.005f) Near(F.ShadeStep1, nameof(ShadeStep.max), "_RampWidth0", "clamped"); else Kept(F.ShadeStep1, nameof(ShadeStep.min), "_RampPos");
            // The shadow side gets the light from the surroundings, not black.
            Near(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_ShadowTint", "shadingClose");
            var border = Live(step.borderMap);
            t.SetTexture("_DetailShadowMap", null);
            if (border != null) { t.SetTexture("_DetailShadowMap", border.tex); Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_DetailShadowMap", "borderMapClose"); }
        }

        /// <summary>_DetailShadowMap: R on the first UV set as it is, multiplied into N·L.</summary>
        static bool BorderFits(ScalarInput v) => v.tex != null && v.times == null && v.SingleChannel == 0 && v.scale == 1f && v.offset == 0f && v.tex.uv == UvSource.Uv0 && v.tex.transform.IsIdentity && v.tex.uvBase == UvBase.Raw && v.tex.slice < 0;

        // ── MatCap and rim ──

        void Matcaps()
        {
            t.SetInt("_MatcapToggle", m.matcaps.Count > 0 ? 1 : 0);
            t.SetTexture("_Matcap", null); t.SetTexture("_Matcap1", null);
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                if (i < 2) Matcap(m.matcaps[i], i);
                else Lost(F.Matcap, null, i, "tooMany");
            }
        }

        /// <summary>0 adds, 1 adds what the alpha leaves, 2 multiplies by lerp(1, rgb, strength × alpha); blurred by _MatcapRough mip levels / 6.</summary>
        void Matcap(MatcapBlock c, int i)
        {
            string k = i == 0 ? "" : "1";
            var map = Live(c.map);
            if (map == null) { Lost(F.Matcap, nameof(MatcapBlock.map), i); return; }
            t.SetTexture("_Matcap" + k, map);
            bool alpha = c.useMapAlpha && map.texture != null && ImportedAs.HasAlpha(map.texture);
            int blend = c.blend == BlendKind.Multiply ? 2 : alpha ? 1 : 0;
            t.SetInt("_MatcapBlending" + k, blend);
            if (c.blend != BlendKind.Add && c.blend != BlendKind.Multiply) Near(F.MatcapBlend, nameof(MatcapBlock.blend), "_MatcapBlending" + k, "blendClose", i);
            else if (c.blend == BlendKind.Multiply) Kept(F.MatcapBlend, nameof(MatcapBlock.blend), "_MatcapBlending" + k, i);
            t.SetColor("_MatcapColor" + k, c.color, 1f);
            float mask = Mask(c.mask, i == 0 ? "_MatcapMask" : "_MatcapBlendMask", F.MatcapMask, nameof(MatcapBlock.mask), i);
            t.SetFloat("_MatcapStr" + k, c.strength * mask);
            t.SetFloat("_UnlitMatcap" + k, 1f - Mathf.Clamp01(c.lit));
            t.SetInt("_MatcapUseRough" + k, 1);
            t.SetFloat("_MatcapRough" + k, Mathf.Clamp(c.blurMip / 6f, 0f, 2f));
            Kept(F.Matcap, nameof(MatcapBlock.map), "_Matcap" + k, i);
            if (c.lit < 1f) Kept(F.MatcapUnlit, nameof(MatcapBlock.lit), "_UnlitMatcap" + k, i);
            if (!map.transform.IsIdentity) Near(F.Matcap, nameof(TexInput.transform), "_Matcap" + k, "matcapView", i);
            if (c.up != MatcapUp.World || !c.perspective) Near(F.Matcap, nameof(MatcapBlock.up), null, "matcapView", i);
            if (c.order == LightOrder.BeforeLighting) Near(F.MatcapBefore, nameof(MatcapBlock.order), null, "afterLight", i);
            LostIf(c.albedoTint > 0f, F.Matcap, nameof(MatcapBlock.albedoTint), i);
            LostIf(c.shadowMask > 0f, F.Matcap, nameof(MatcapBlock.shadowMask), i);
            LostIf(c.customNormal != null, F.MatcapCustomNormal, null, i);
            LostIf(c.normalStrength != 1f, F.Matcap, nameof(MatcapBlock.normalStrength), i);
            LostIf(c.uv1Blend != Vector2.zero, F.Matcap, nameof(MatcapBlock.uv1Blend), i);
            LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), i);
        }

        /// <summary>smoothstep(edge, 1 − edge, pow(1 − N·V, (1 − width)·10)), blended into the lit color.</summary>
        void Rim()
        {
            t.SetInt("_RimLighting", m.rims.Count > 0 ? 1 : 0);
            t.SetTexture("_RimTex", null);
            for (int i = 1; i < m.rims.Count; i++) Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i, "tooMany");
            if (m.rims.Count == 0) return;
            var r = m.rims[0];
            var field = r.blend == BlendKind.Multiply ? F.RimShade : F.Rim;
            var color = r.color;
            var map = Live(r.map);
            if (map != null && Place(map, 0, false, false, UvOrder.TileThenRotate, Vector2.zero, out var place) && !place.moves && map.uvBase == UvBase.Raw)
            {
                t.SetTexture("_RimTex", map);
                t.SetTiling("_RimTex", place.tiling, place.offset);
                t.SetVector("_RimScroll", new Vector4(place.scroll.x, place.scroll.y, 0f, 0f));
                Kept(F.Rim, nameof(RimBlock.map), "_RimTex");
            }
            else if (map != null) { color *= Average(map); Near(F.Rim, nameof(RimBlock.map), "_RimCol", "average"); }
            t.SetColor("_RimCol", color, 1f);
            float mask = Mask(r.mask, "_RimMask", F.RimMask, nameof(RimBlock.mask));
            t.SetFloat("_RimStr", Mathf.Clamp01(r.strength * mask));
            int blend = MochieUberRead.BlendNumber(r.blend);
            t.SetInt("_RimBlending", blend);
            if (r.blend == BlendKind.Darken || r.blend == BlendKind.Lighten) Near(field, nameof(RimBlock.blend), "_RimBlending", "blendClose");
            float width = 1f - r.power / 10f;
            t.SetFloat("_RimWidth", Mathf.Clamp01(width));
            if (width < 0f || width > 1f) Near(F.Rim, nameof(RimBlock.power), "_RimWidth", "clamped"); else Kept(F.Rim, nameof(RimBlock.power), "_RimWidth");
            bool symmetric = r.curve == EdgeCurve.Smoothstep && Mathf.Abs(r.min + r.max - 1f) < 1e-3f && r.min <= 0.499f;
            t.SetFloat("_RimEdge", Mathf.Clamp(symmetric ? r.min : (r.min + 1f - r.max) * 0.5f, 0f, 0.499f));
            if (symmetric) Kept(F.RimEdge, nameof(RimBlock.min), "_RimEdge"); else Near(F.RimEdge, nameof(RimBlock.curve), "_RimEdge", "rimCurve");
            if (r.lift != 0f) Near(F.Rim, nameof(RimBlock.lift), null, "rimLift");
            t.SetFloat("_UnlitRim", 1f - Mathf.Clamp01(r.lit));
            if (r.lit < 1f) Kept(F.RimUnlit, nameof(RimBlock.lit), "_UnlitRim");
            if (r.order == LightOrder.BeforeLighting) Near(field, nameof(RimBlock.order), null, "afterLight");
            LostIf(r.albedoTint > 0f, field, nameof(RimBlock.albedoTint));
            LostIf(r.shadowMask > 0f, F.RimShade, nameof(RimBlock.shadowMask));
            LostIf(r.normalStrength != 1f, field, nameof(RimBlock.normalStrength));
            LostIf(r.faces != FaceSide.Both, field, nameof(RimBlock.faces));
            LostIf(r.direction != null, F.RimDirection);
        }

        // ── Emission ──

        /// <summary>Two emissions on UVs of their own, sharing the mask and the pulse. More than two are baked into the first.</summary>
        void Emission()
        {
            var list = new List<(EmissionBlock e, int i)>();
            for (int i = 0; i < m.emissions.Count; i++) if (!m.emissions[i].color.IsBlack && m.emissions[i].strength > 0f) list.Add((m.emissions[i], i));
            t.SetInt("_EmissionToggle", list.Count > 0 ? 1 : 0);
            t.SetInt("_PulseToggle", 0);
            t.SetTexture("_EmissMask", null);
            for (int n = 0; n < 2; n++) { string k = n == 0 ? "" : "2"; t.SetColor("_EmissionColor" + k, ColorValue.Black, 1f); t.SetTexture("_EmissionMap" + k, null); }
            t.Material.globalIlluminationFlags = MochieState.EmissionFlags(list.Count > 0 ? list[0].e : null);
            if (list.Count == 0) return;
            bool fades = _blend != 5;
            foreach (var (e, i) in list)
            {
                if (_blend >= 4 && e.fadeWithAlpha != fades) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", i);
                LostIf(e.colorOverTime != null, F.Emission, nameof(EmissionBlock.colorOverTime), i);
                LostIf(e.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), i);
                LostIf(e.albedoTint > 0f, F.Emission, nameof(EmissionBlock.albedoTint), i);
            }
            if (list.Count > 2 && _options.CanBake(BakeKinds.Emission)) { Merge(list); return; }
            for (int n = 0; n < list.Count; n++)
            {
                if (n >= 2) { Lost(F.Emission, null, list[n].i, "tooMany"); continue; }
                One(list[n].e, list[n].i, n);
            }
            // The mask and the pulse are those of the first; the second shares them.
            var first = list[0].e;
            var mask = Live(first.mask);
            float k0 = Mask(mask, "_EmissMask", F.EmissionMask, nameof(EmissionBlock.mask), list[0].i);
            if (k0 != 1f) t.SetFloat("_EmissIntensity", t.GetFloat("_EmissIntensity", 1f) * k0);
            if (list.Count > 1 && !SameMask(first.mask, list[1].e.mask)) Near(F.EmissionMask, nameof(EmissionBlock.mask), "_EmissMask", "sharedMask", list[1].i);
            var blink = list.Take(2).Select(x => x.e.blink).FirstOrDefault(b => b != null);
            if (blink != null) Pulse(blink, list);
        }

        /// <summary>WriteDarkEmission: the first emission, with the mask in R on the main UV. False = its texture or its mask can't go there as it is.</summary>
        public bool Dark(EmissionBlock dark)
        {
            var map = Live(dark.map);
            Placed place = default; TexInput mask = null; int channel = 0; float k = DarkReader.Part(dark);
            bool masked = DarkReader.IsMasked(dark);
            if (!DarkReader.SameAlpha(dark, false) || map != null && (!Place(map, 2, false, false, UvOrder.TileThenRotate, new Vector2(0.5f, 0.5f), out place) || place.moves)) return false;
            if (masked && (!Single(Live(dark.mask), out mask, out channel, out k) || channel != 0 || !Fits(mask))) return false;
            if (map != null)
            {
                t.SetTexture("_EmissionMap", map);
                t.SetTiling("_EmissionMap", place.tiling, place.offset);
                t.SetInt("_EmissUVSet", place.set);
                t.SetVector("_EmissScroll", new Vector4(place.scroll.x, place.scroll.y, 0f, 0f));
            }
            if (masked) { t.SetTexture("_EmissMask", mask); t.SetInt("_MaskingToggle", 1); t.SetKeyword("_SEPARATE_MASKING_ON", true); }
            var color = dark.color * (dark.strength * k); float strength = Mathf.Max(1f, color.Max);
            t.SetColor("_EmissionColor", color * (1f / strength), 1f);
            t.SetFloat("_EmissIntensity", strength);
            t.SetInt("_EmissionToggle", dark.off ? 0 : 1);
            t.SetKeyword("_EMISSION_ON", !dark.off);
            t.Material.globalIlluminationFlags = UnityFamily.DarkFlags(dark, false);
            return true;
        }

        static bool SameMask(ScalarInput a, ScalarInput b) => Live(a) == null && Live(b) == null
            || a != null && b != null && a.tex?.texture == b.tex?.texture && a.SingleChannel == b.SingleChannel && a.scale == b.scale && a.offset == b.offset;

        /// <summary>One emission into the first or second slot: color, intensity, texture with its UV set, ST, scroll and turning.</summary>
        void One(EmissionBlock e, int at, int n)
        {
            string k = n == 0 ? "" : "2";
            var color = e.color * e.strength * (e.blink?.max ?? 1f);
            int blend = e.blend switch { BlendKind.Add => 0, BlendKind.Normal => e.useMapAlpha ? 1 : 6, BlendKind.Multiply => 2, BlendKind.Overlay => 4, BlendKind.Screen => 5, _ => 0 };
            t.SetInt("_EmissBlending" + k, blend);
            if (e.blend != BlendKind.Add && blend == 0) Near(F.Emission, nameof(EmissionBlock.blend), "_EmissBlending" + k, "emissionAdded", at);
            else if (e.blend != BlendKind.Add) Kept(F.Emission, nameof(EmissionBlock.blend), "_EmissBlending" + k, at);
            var map = Live(e.map);
            if (map != null)
            {
                var own = map.transform;
                // Only a turn that goes on by itself, about the middle, after the ST.
                bool spins = own.rotationSpeed != 0f && own.rotation == 0f && own.pivot == new Vector2(0.5f, 0.5f) && own.order == UvOrder.TileThenRotate && (map.uvBase == UvBase.Raw || m.mainUv.IsIdentity);
                if (Place(map, 2, false, false, UvOrder.TileThenRotate, new Vector2(0.5f, 0.5f), out var place) && (!place.moves || spins))
                {
                    t.SetTexture("_EmissionMap" + k, map);
                    t.SetInt("_EmissUVSet" + k, place.set);
                    t.SetFloat("_EmissRotSpeed" + k, spins ? -own.rotationSpeed : 0f);
                    if (n == 0)
                    {
                        t.SetTiling("_EmissionMap", place.tiling, place.offset);
                        t.SetVector("_EmissScroll", new Vector4(place.scroll.x, place.scroll.y, 0f, 0f));
                    }
                    else
                    {
                        // (uv + offset) × tiling, and the scroll is frac(t · scroll · .1) × tiling.
                        var tiling = place.tiling;
                        var safe = new Vector2(tiling.x == 0f ? 1f : tiling.x, tiling.y == 0f ? 1f : tiling.y);
                        t.SetTiling("_EmissionMap2", tiling, new Vector2(place.offset.x / safe.x, place.offset.y / safe.y));
                        t.SetVector("_EmissScroll2", new Vector4(place.scroll.x * 10f / safe.x, place.scroll.y * 10f / safe.y, 0f, 0f));
                    }
                    Kept(F.Emission, nameof(EmissionBlock.map), "_EmissionMap" + k, at);
                    if (place.set != 0) Kept(F.EmissionOwnUv, null, "_EmissUVSet" + k, at);
                }
                else if (_options.CanBake(BakeKinds.Emission))
                {
                    var entry = Add(Grade.Baked, F.Emission, nameof(EmissionBlock.map), "_EmissionMap" + k, null, at);
                    t.SetInt("_EmissUVSet" + k, 0);
                    var part = new EmissionBlock { color = ColorValue.White, map = map, useMapAlpha = false, gi = e.gi };
                    Bake(BakeJobs.EmissionStack(new[] { part }, m.baseColor, _uv, _uvMatrix), "_EmissionMap" + k, BakeKinds.Emission, F.Emission, at, Rgb, (target, h) =>
                    {
                        if (h.Error != null) { Failed(entry, h); return; }
                        target.SetBaked("_EmissionMap" + k, Baked(h));
                        target.SetTiling("_EmissionMap" + k, _uv.tiling, n == 0 ? _uv.offset : new Vector2(_uv.offset.x / (_uv.tiling.x == 0f ? 1f : _uv.tiling.x), _uv.offset.y / (_uv.tiling.y == 0f ? 1f : _uv.tiling.y)));
                        var r = Rest(h); var c = color * new ColorValue(r.x, r.y, r.z);
                        float top = Mathf.Max(1f, c.Max);
                        target.SetColor("_EmissionColor" + k, c * (1f / top), 1f);
                        target.SetFloat("_EmissIntensity" + k, top);
                    }, true);
                }
                else { Off(BakeKinds.Emission, F.Emission, nameof(EmissionBlock.map), "_EmissionMap" + k, at, Grade.Approx); color *= Average(map); }
            }
            float strength = Mathf.Max(1f, color.Max);
            t.SetColor("_EmissionColor" + k, color * (1f / strength), 1f);
            t.SetFloat("_EmissIntensity" + k, strength);
            Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor" + k, at);
        }

        /// <summary>lerp(1, pulse, _PulseStr): Sine is .5(cos(2π·t) + 1), a sine with a quarter turn ahead; Square is on in the first half of each turn.</summary>
        void Pulse(BlinkBlock blink, List<(EmissionBlock e, int i)> list)
        {
            t.SetInt("_PulseToggle", 1);
            t.SetInt("_PulseWaveform", blink.wave == BlinkWave.Square ? 1 : 0);
            t.SetFloat("_PulseSpeed", blink.frequency);
            t.SetFloat("_PulseStr", blink.max > 0f ? Mathf.Clamp01(1f - blink.min / blink.max) : 1f);
            float phase = blink.wave == BlinkWave.Square ? 0f : 0.25f;
            foreach (var (e, i) in list.Take(2))
            {
                if (e.blink == null) { Near(F.EmissionBlink, null, "_PulseToggle", "sharedMask", i); continue; }
                bool same = e.blink.wave == blink.wave && e.blink.frequency == blink.frequency && e.blink.min * blink.max == blink.min * e.blink.max && Mathf.Abs(Mathf.Repeat(e.blink.phase - phase, 1f)) < 1e-3f;
                if (same) Kept(F.EmissionBlink, null, "_PulseWaveform", i); else Near(F.EmissionBlink, null, "_PulseWaveform", "blinkSoft", i);
            }
        }

        /// <summary>More than two: all in one texture on the main UV, in the first slot.</summary>
        void Merge(List<(EmissionBlock e, int i)> list)
        {
            var parts = list.Select(x => new EmissionBlock { color = x.e.color * x.e.strength * (x.e.blink?.max ?? 1f), map = Live(x.e.map), useMapAlpha = x.e.useMapAlpha, mask = Live(x.e.mask), albedoTint = x.e.albedoTint, gi = x.e.gi }).ToList();
            foreach (var (e, i) in list) LostIf(e.blink != null, F.EmissionBlink, null, i);
            var notes = list.Select(x => Add(Grade.Baked, F.Emission, null, "_EmissionMap", "merged", x.i)).ToList();
            t.SetInt("_EmissUVSet", 0); t.SetVector("_EmissScroll", Vector4.zero); t.SetFloat("_EmissRotSpeed", 0f); t.SetInt("_EmissBlending", 0);
            Bake(BakeJobs.EmissionStack(parts, m.baseColor, _uv, _uvMatrix), "_EmissionMap", BakeKinds.Emission, F.Emission, -1, Rgb, (target, h) =>
            {
                if (h.Error != null) { foreach (var entry in notes) Failed(entry, h); return; }
                var k = Rest(h); float top = Mathf.Max(1f, Mathf.Max(k.x, Mathf.Max(k.y, k.z)));
                target.SetBaked("_EmissionMap", Baked(h));
                target.SetTiling("_EmissionMap", _uv.tiling, _uv.offset);
                target.SetColor("_EmissionColor", new ColorValue(k.x, k.y, k.z) * (1f / top), 1f);
                target.SetFloat("_EmissIntensity", top);
            }, true);
        }

        // ── Outline ──

        /// <summary>The normal pushed out by _OutlineThicc × .01 × _OutlineMult × mask in object space; _OutlineCol × _OutlineTex, with or without base color and light.</summary>
        void Outline()
        {
            var o = m.outline;
            if (!_outline) { LostIf(o != null && o.width > 0f, F.Outline); return; }
            t.SetTexture("_OutlineTex", null);
            t.SetTexture("_OutlineMask", null);
            if (o == null || o.width <= 0f) { t.SetFloat("_OutlineThicc", 0f); return; }
            if (_blend >= 4) Warn("outlineHidden", "_BlendMode");
            float width = o.width;
            var mask = Live(o.mask);
            if (mask != null && mask.IsConstant) { width *= mask.Constant; mask = null; }
            if (mask != null)
            {
                // Read in the vertex shader at the raw first UV set, with the masking section on.
                _masks = true;
                if (Single(mask, out var mt, out int mc, out float mk) && mc == 0 && mt.uv == UvSource.Uv0 && (mt.uvBase == UvBase.Raw || m.mainUv.IsIdentity) && mt.transform.IsIdentity && mt.slice < 0)
                {
                    width *= mk;
                    t.SetTexture("_OutlineMask", mt);
                    Kept(F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineMask");
                }
                else if (_options.CanBake(BakeKinds.Masks) && OnUv0(mask))
                {
                    var entry = Add(Grade.Baked, F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineMask", null, -1);
                    Bake(BakeJobs.Pack(mask, null, null, null, _uv, Matrix4x4.identity), "_OutlineMask", BakeKinds.Masks, F.OutlineMask, -1, Only(0), (target, h) =>
                    {
                        if (h.Error != null) { Failed(entry, h); return; }
                        target.SetBaked("_OutlineMask", Baked(h));
                    });
                }
                else Off(BakeKinds.Masks, F.OutlineMask, nameof(OutlineBlock.mask));
            }
            t.SetFloat("_OutlineThicc", width / 0.01f);
            t.SetFloat("_OutlineMult", 1f);
            if (o.space == OutlineSpace.Object) Kept(F.Outline, nameof(OutlineBlock.width), "_OutlineThicc");
            else if (o.space == OutlineSpace.World) Near(F.Outline, nameof(OutlineBlock.space), "_OutlineThicc", "outlineScale");
            else Near(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineThicc", "outlineScreen");
            t.SetInt("_UseVertexColor", o.vertexWidth != VertexChannel.None ? 1 : 0);
            if (o.vertexWidth != VertexChannel.None) Near(F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_UseVertexColor", "vertexStrength");
            LostIf(o.vertexNormal, F.OutlineVertexColor, nameof(OutlineBlock.vertexNormal));

            t.SetColor("_OutlineCol", o.color, 1f);
            Kept(F.Outline, nameof(OutlineBlock.color), "_OutlineCol");
            var map = Live(o.map);
            if (map != null && Place(map, 0, false, false, UvOrder.TileThenRotate, Vector2.zero, out var place) && !place.moves && map.uvBase == UvBase.Raw)
            {
                t.SetTexture("_OutlineTex", map);
                t.SetTiling("_OutlineTex", place.tiling, place.offset);
                t.SetVector("_OutlineScroll", new Vector4(place.scroll.x, place.scroll.y, 0f, 0f));
                Kept(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTex");
            }
            else if (map != null) { t.SetColor("_OutlineCol", o.color * Average(map), 1f); Near(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineCol", "average"); }
            LostIf(o.adjust != null && map != null, F.OutlineMap, nameof(OutlineBlock.adjust));
            t.SetInt("_ApplyAlbedoTint", o.albedoTint >= 0.5f ? 1 : 0);
            t.SetInt("_ApplyOutlineLighting", o.lit >= 0.5f ? 1 : 0);
            if (o.albedoTint > 0f && o.albedoTint < 1f || o.lit > 0f && o.lit < 1f) Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_ApplyAlbedoTint", "outlineTint");
            else { Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_ApplyAlbedoTint"); Kept(F.OutlineUnlit, nameof(OutlineBlock.lit), "_ApplyOutlineLighting"); }
            if (o.nearFade > 0f) Lost(F.Outline, nameof(OutlineBlock.nearFade));
            LostIf(o.depthOffset != 0f, F.OutlineDepthOffset);
            LostIf(o.highlight != null, F.Outline, nameof(OutlineBlock.highlight));
            LostIf(o.stencil != null && !o.stencil.IsDefault, F.SurfaceStencil, nameof(OutlineBlock.stencil));
        }

        // ── The rest ──

        void Rest()
        {
            var r = m.refraction;
            t.SetInt("_Refraction", r != null && _lit ? 1 : 0);
            if (r != null && _lit)
            {
                t.SetColor("_RefractionTint", r.color, 1f);
                t.SetFloat("_RefractionIOR", r.ior);
                Near(F.Refraction, null, "_Refraction", "refractionClose");
            }
            if (_lit)
            {
                LostIf(m.pbr?.subsurface != null, F.PbrSubsurface);
                LostIf(m.pbr?.sheen != null, F.PbrSheen);
                LostIf(m.pbr?.clearCoat != null, F.PbrClearCoat);
                LostIf(m.pbr != null && m.pbr.normalStrength != 1f, F.PbrHighlight, nameof(PbrBlock.normalStrength));
            }
            LostIf(m.hairSpec != null, F.HairSpec);
            LostIf(m.backlight != null, F.Backlight);
            LostIf(m.glitter != null, F.Glitter);
            LostIf(m.dissolve != null, F.Dissolve);
            LostIf(m.distanceFade != null, F.DistanceFade);
            LostIf(m.gem != null, F.Gem);
            LostIf(m.fur != null, F.Fur);
            LostIf(m.udim != null, F.Udim);
            LostIf(m.extra.depthRim != null, F.DepthRim);
            if (m.extra.lightVolumes is bool volumes) { t.SetInt("_LightVolumesToggle", volumes ? 1 : 0); Kept(F.None, nameof(ExtraBlock.lightVolumes), "_LightVolumesToggle"); }
            LostIf(m.extra.ltcgi == true, F.None, nameof(ExtraBlock.ltcgi));
            if (m.extra.vrcFallback != null)
            {
                int kind = MochieState.FallbackKind(m.extra.vrcFallback);
                if (kind >= 0) t.SetInt("_VRCFallback", kind);
                Kept(F.VrcFallback, null, "_VRCFallback");
            }
        }
    }
}
