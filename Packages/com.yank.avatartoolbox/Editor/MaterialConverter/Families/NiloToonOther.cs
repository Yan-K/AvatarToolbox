using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>NiloToon_Environment: URP's Complex Lit with a splat map and a screen-space outline added, under the same names, with an inspector of URP's kind (q7 §0).</summary>
    internal static class NiloToonEnvironment
    {
        public static readonly TargetCaps Caps = MakeCaps();

        static TargetCaps MakeCaps()
        {
            var caps = new TargetCaps { emissions = 1 };
            foreach (var f in new[] { MainUvTiling, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceQueue, BaseMap, BaseColor, NormalMap,
                LightingLambert, LightingReceiveShadow, ModelField.Emission, TexOwnTiling, ModelField.Height, ModelField.Occlusion, PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrFadeSplit, PbrClearCoat }) caps.fields[f] = WriteCap.Exact;
            foreach (var f in new[] { NormalSecond, PbrHighlight, PbrEnvironment, BlinnPhong }) caps.fields[f] = WriteCap.Approx;
            foreach (var f in new[] { DetailAlbedo, BaseAdjust, AlphaMask, ModelField.Layers, LayerBlend, LayerDecal, EmissionMask, EmissionOwnUv, PbrReflectance }) caps.fields[f] = WriteCap.Bake;
            return caps;
        }

        public static void Read(IMaterialAccess source, ReadResult result)
        {
            bool emission = source.Keyword("_EMISSION");
            var r = new UnityReader(source, result); var m = r.model;
            r.Base("_BaseMap", "_BaseColor");
            bool solid = source.GetFloat("_Surface", 0f) == 0f;
            r.Pbr(PbrNames.Urp, source.GetFloat("_WorkflowMode", 1f) == 0f, solid && source.GetFloat("_SmoothnessTextureChannel", 0f) != 0f);
            r.Occlusion();
            r.Height(0.005f);
            Coat(r);
            r.NormalMap();
            r.Detail(true);
            if (m.normal != null) m.normal.srpScale = true;
            bool fades = UrpSurface.Read(r, true);
            r.Emission(fades, emission);
            m.lighting.receiveShadow = r.Number("_ReceiveShadows", 1f, LightingReceiveShadow, nameof(LightingBlock.receiveShadow)) != 0f ? 1f : 0f;
            if (source.GetFloat("_SplatMapFeatureOnOff", 0f) != 0f) m.extra.unsupported.Add(new FeatureNote { id = "splatMap", property = "_SplatMapFeatureOnOff" });
            if (source.GetFloat("_ScreenSpaceOutlineIntensity", 0f) > 0f) m.extra.unsupported.Add(new FeatureNote { id = "screenOutline", property = "_ScreenSpaceOutlineIntensity" });
        }

        static void Coat(UnityReader r)
        {
            var s = r.source;
            if (s.GetFloat("_ClearCoat", 0f) == 0f || r.model.pbr == null) return;
            float strength = r.Number("_ClearCoatMask", 0f, PbrClearCoat, nameof(ClearCoatBlock.strength)), smoothness = r.Number("_ClearCoatSmoothness", 1f, PbrClearCoat, nameof(ClearCoatBlock.smoothness));
            var map = r.MapOrNumber("_ClearCoatMap", TexRole.Data, PbrClearCoat, "map");
            if (strength > 0f) r.model.pbr.clearCoat = new ClearCoatBlock
            {
                strength = map != null ? ScalarInput.From(map, 0, strength) : ScalarInput.Const(strength), smoothness = map != null ? ScalarInput.From(map, 1, smoothness) : ScalarInput.Const(smoothness)
            };
        }

        public static void Write(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result)
        {
            Blending.Settle(model);
            var mode = UnityWriter.ModeOf(model);
            var w = new UnityWriter(model, target, mode, options, result);
            bool solid = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout, fades = UnityWriter.Fades(model);
            var plan = w.PlanBase(false, false, false);
            if (mode == SurfaceMode.Multiply2x) plan.color *= 2f;
            bool specular = UnityWriter.NeedsSpecular(model);
            target.SetFloat("_WorkflowMode", specular ? 0f : 1f);
            bool smoothInAlpha = w.WriteShine(w.Shines(specular, plan), PbrNames.Urp, plan, solid);
            w.Detail(true);
            w.Height();
            w.Occlusion();
            w.ClearCoat();
            w.WriteBase(plan, "_BaseMap", "_BaseColor", smoothInAlpha);
            w.Normal(true);
            w.Emission(solid || fades);
            float shadows = model.lighting.receiveShadow;
            target.SetFloat("_ReceiveShadows", shadows > 0f ? 1f : 0f);
            if (shadows == 0f || shadows == 1f) w.Kept(LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_ReceiveShadows"); else w.Near(LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_ReceiveShadows", "onOff");
            UrpSurface.Write(w, true);
            w.LoseRest(true);
            w.LostIf(model.extra.vrcFallback != null, VrcFallback);
            result.finish = t =>
            {
                UrpSurface.Derive(t);
                t.Material.globalIlluminationFlags = NiloToonState.EmissionFlags(w.emitted);
                Keywords(t);
                UrpSurface.Insist(model, t.Material);
            };
        }

        static bool HasTexture(IMaterialAccess t, string property) => t.Has(property) && t.Material.GetTexture(property) != null;

        /// <summary>What its inspector sets from the values: URP's Complex Lit keywords, and the two NiloToon added.</summary>
        public static void Keywords(IMaterialAccess t)
        {
            bool On(string property, float fallback = 0f) => t.GetFloat(property, fallback) != 0f;
            bool solid = !On("_Surface");
            t.SetKeyword("_EMISSION", t.Material.globalIlluminationFlags != MaterialGlobalIlluminationFlags.EmissiveIsBlack && (t.GetColor("_EmissionColor", ColorValue.Black, out _).Max > 0f || HasTexture(t, "_EmissionMap")));
            t.SetKeyword("_NORMALMAP", HasTexture(t, "_BumpMap") || HasTexture(t, "_DetailNormalMap"));
            t.SetKeyword("_RECEIVE_SHADOWS_OFF", !On("_ReceiveShadows", 1f));
            bool specular = !On("_WorkflowMode", 1f), detail = HasTexture(t, "_DetailAlbedoMap") || HasTexture(t, "_DetailNormalMap"), plain = t.GetFloat("_DetailAlbedoMapScale", 1f) == 1f;
            t.SetKeyword("_SPECULAR_SETUP", specular);
            t.SetKeyword("_METALLICSPECGLOSSMAP", HasTexture(t, specular ? "_SpecGlossMap" : "_MetallicGlossMap"));
            t.SetKeyword("_OCCLUSIONMAP", HasTexture(t, "_OcclusionMap"));
            t.SetKeyword("_PARALLAXMAP", HasTexture(t, "_ParallaxMap"));
            t.SetKeyword("_SPECULARHIGHLIGHTS_OFF", !On("_SpecularHighlights", 1f));
            t.SetKeyword("_ENVIRONMENTREFLECTIONS_OFF", !On("_EnvironmentReflections", 1f));
            t.SetKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", solid && On("_SmoothnessTextureChannel"));
            t.SetKeyword("_DETAIL_MULX2", detail && plain);
            t.SetKeyword("_DETAIL_SCALED", detail && !plain);
            bool coat = On("_ClearCoat"), coatMap = HasTexture(t, "_ClearCoatMap");
            t.SetKeyword("_CLEARCOAT", coat && !coatMap);
            t.SetKeyword("_CLEARCOATMAP", coat && coatMap);
            t.SetKeyword("_SPLATMAP", On("_SplatMapFeatureOnOff"));
        }
    }

    /// <summary>The two stickers: unlit decals that add or multiply, drawn right after the opaque things; and GenericStencilUnlit, which is only read.</summary>
    internal static class NiloToonSticker
    {
        public static readonly TargetCaps Caps = MakeCaps();

        static TargetCaps MakeCaps()
        {
            var caps = new TargetCaps();
            foreach (var f in new[] { MainUvTiling, BaseMap, BaseColor, SurfaceCull, SurfaceAdditive, SurfaceMultiply, LightingUnlit }) caps.fields[f] = WriteCap.Exact;
            caps.fields[AlphaMask] = WriteCap.Approx;
            foreach (var f in new[] { BaseAdjust, DetailAlbedo, ModelField.Layers, LayerBlend }) caps.fields[f] = WriteCap.Bake;
            return caps;
        }

        public static void Read(IMaterialAccess source, ReadResult result, string kind)
        {
            bool overrides = source.Keyword("OVERRIDE_ALPHA");
            var r = new UnityReader(source, result); var m = r.model;
            r.Base("_BaseMap", "_BaseColor");
            m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f;
            m.lighting.receiveShadow = 0f;
            var s = m.surface;
            s.cull = (CullMode)source.GetInt("_Cull", kind == NiloToon.StencilUnlit ? 2 : 0);
            if (s.cull != CullMode.Back) r.Note(SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            s.castShadow = false; s.zWrite = false;
            Blending.Coverage(s, source, known: false);
            if (kind == NiloToon.StencilUnlit) { Stencil(r); return; }
            s.mode = kind == NiloToon.StickerAdd ? SurfaceMode.Additive : SurfaceMode.Multiply;
            (s.srcColor, s.dstColor) = kind == NiloToon.StickerAdd ? (BlendMode.One, BlendMode.One) : (BlendMode.DstColor, BlendMode.Zero);
            // The shader multiplies the color by alpha itself, or blends towards white by it.
            Blending.Mark(s, true);
            r.Note(kind == NiloToon.StickerAdd ? SurfaceAdditive : SurfaceMultiply, nameof(SurfaceBlock.mode), null);
            m.baseColor.ignoreMapAlpha = false;
            int queue = source.RenderQueue;
            // Its own queue is AlphaTest+1.
            s.queueOffset = queue < 0 ? 0 : queue - 2451;
            if (overrides && r.Map("_OverrideAlphaMap", TexRole.Data, AlphaMask, nameof(AlphaBlock.mask)) is TexInput mask)
                m.alpha = new AlphaBlock { mask = ScalarInput.From(mask, 0), combine = AlphaCombine.Replace };
            m.extra.unsupported.Add(new FeatureNote { id = "zOffset", property = "_ZOffset" });
        }

        static void Stencil(UnityReader r)
        {
            var src = r.source; var s = r.model.surface;
            s.srcColor = (BlendMode)src.GetInt("_SrcBlend", 5); s.dstColor = (BlendMode)src.GetInt("_DstBlend", 10);
            s.mode = s.srcColor == BlendMode.SrcAlpha && s.dstColor == BlendMode.OneMinusSrcAlpha ? SurfaceMode.Transparent : s.srcColor == BlendMode.One && s.dstColor == BlendMode.Zero ? SurfaceMode.Opaque : SurfaceMode.Custom;
            s.zWrite = src.GetFloat("_ZWrite", 0f) != 0f;
            s.zTest = (CompareFunction)src.GetInt("_ZTest", 4);
            s.colorMask = (ColorWriteMask)src.GetInt("_ColorMask", 14);
            s.stencil = new StencilBlock { reference = src.GetInt("_StencilRef", 199), compare = (CompareFunction)src.GetInt("_StencilComp", 3) };
            r.Note(SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef");
            var scroll = src.GetVector("_UvAnimSpeed", Vector4.zero);
            r.model.mainUv.scroll = new Vector2(scroll.x, scroll.y);
            if (r.model.mainUv.HasMotion) r.Note(MainUvMotion, nameof(UvTransform.scroll), "_UvAnimSpeed");
            int queue = src.RenderQueue;
            s.queueOffset = queue < 0 ? 0 : queue - (s.mode == SurfaceMode.Opaque ? 2000 : 3000);
        }

        public static void Write(MaterialModel model, IMaterialAccess target, bool adds, WriteOptions options, WriteResult result)
        {
            var mode = UnityWriter.ModeOf(model);
            var w = new UnityWriter(model, target, mode, options, result);
            var alpha = model.alpha;
            // Its own alpha texture replaces the main texture's alpha, read from red.
            bool own = alpha?.mask != null && alpha.combine == AlphaCombine.Replace && alpha.fresnel == null && alpha.scale == 1f && alpha.offset == 0f
                && alpha.mask.tex != null && alpha.mask.SingleChannel == 0 && alpha.mask.scale == 1f && alpha.mask.offset == 0f && alpha.mask.times == null;
            if (own) model.alpha = null;
            BasePlan plan;
            try { plan = w.PlanBase(true, false, false); }
            finally { model.alpha = alpha; }
            w.WriteBase(plan, "_BaseMap", "_BaseColor");
            if (own)
            {
                target.SetTexture("_OverrideAlphaMap", alpha.mask.tex);
                target.SetFloat("_OverrideAlpha", 1f);
                w.Kept(AlphaMask, nameof(AlphaBlock.mask), "_OverrideAlphaMap");
            }
            var wanted = adds ? SurfaceMode.Additive : SurfaceMode.Multiply;
            bool same = mode == wanted || adds && mode == SurfaceMode.SoftAdditive;
            if (same && !Blending.IgnoresAlpha(model.surface)) w.Kept(adds ? SurfaceAdditive : SurfaceMultiply, nameof(SurfaceBlock.mode), null);
            else w.Near(adds ? SurfaceAdditive : SurfaceMultiply, nameof(SurfaceBlock.mode), null, "shaderAsChosen");
            w.Surface("_Cull");
            w.LoseRest(false);
            w.LostIf(model.surface.queueOffset != 0, SurfaceQueue, nameof(SurfaceBlock.queueOffset));
            w.LostIf(model.emissions.Any(e => !e.color.IsBlack), ModelField.Emission);
            w.LostIf(model.outline != null, ModelField.Outline);
            result.finish = t =>
            {
                t.SetKeyword("OVERRIDE_ALPHA", t.GetFloat("_OverrideAlpha", 0f) != 0f && t.Material.GetTexture("_OverrideAlphaMap") != null);
                t.SetQueue(-1);
            };
        }
    }

    /// <summary>NiloToon's stacking layers (q7 §5.2): up to ten, drawn on the main color in order.</summary>
    internal static class NiloToonLayers
    {
        public static void Read(IMaterialAccess s, MaterialModel m, ReadResult result, int i)
        {
            string n = $"_BaseMapStackingLayer{i}";
            int blend = s.GetInt(n + "ColorBlendMode", 0);
            if (blend == 5) return;
            int index = m.layers.Count;
            void Note(ModelField field, string member, string property, string code = null) => result.report.Add(new ReportEntry
            {
                field = field, index = index, member = member, property = property, isDefault = s.IsDefault(property), grade = code == null ? Grade.Exact : Grade.Approx, code = code
            });
            var layer = new LayerBlock { color = s.GetColor(n + "TintColor", ColorValue.White, out float alpha) };
            layer.strength = alpha * Mathf.Clamp01(s.GetFloat(n + "MasterStrength", 1f));
            layer.blend = blend == 2 ? BlendKind.Add : blend == 3 ? BlendKind.Screen : blend == 4 ? BlendKind.Multiply : BlendKind.Normal;
            Note(ModelField.Layers, nameof(LayerBlock.color), n + "TintColor");
            if (blend >= 2) Note(LayerBlend, nameof(LayerBlock.blend), n + "ColorBlendMode");
            // Normal RGBA blends the alpha too, where the surface is not opaque.
            if (blend == 0 && m.surface.mode != SurfaceMode.Opaque && m.surface.mode != SurfaceMode.Cutout) { layer.alphaCombine = AlphaCombine.Replace; Note(ModelField.Layers, nameof(LayerBlock.alphaCombine), n + "ColorBlendMode", "layerAlpha"); }

            var map = s.GetTexture(n + "Tex", TexRole.Color, UvBase.Main, false);
            if (map != null)
            {
                int set = s.GetInt(n + "TexUVIndex", 0);
                map.uv = set == 1 ? UvSource.Uv1 : set == 2 ? UvSource.Uv2 : set == 3 ? UvSource.Uv3 : set == 4 ? UvSource.MatCap : set == 5 ? UvSource.Other : set == 6 ? UvSource.Screen : UvSource.Uv0;
                var so = s.GetVector(n + "TexUVScaleOffset", new Vector4(1f, 1f, 0f, 0f));
                var speed = s.GetVector(n + "TexUVAnimSpeed", Vector4.zero);
                map.transform = new UvTransform { tiling = new Vector2(so.x, so.y), offset = new Vector2(so.z, so.w), scroll = new Vector2(speed.x, speed.y), rotation = s.GetFloat(n + "TexUVRotatedAngle", 0f), rotationSpeed = s.GetFloat(n + "TexUVRotateSpeed", 0f) };
                layer.map = map;
                Note(ModelField.Layers, nameof(LayerBlock.map), n + "Tex");
                if (map.uv != UvSource.Uv0) Note(TexUvSet, null, n + "TexUVIndex", map.uv == UvSource.Other ? "uvSet" : null);
                if (s.GetVector(n + "TexUVCenterPivotScalePos", new Vector4(1f, 1f, 0f, 0f)) != new Vector4(1f, 1f, 0f, 0f)) Note(ModelField.Layers, nameof(TexInput.transform), n + "TexUVCenterPivotScalePos", "uvChain");
                if (s.GetFloat(n + "TexIgnoreAlpha", 0f) != 0f) Note(ModelField.Layers, nameof(LayerBlock.strength), n + "TexIgnoreAlpha", "layerAlpha");
                layer.clipToRect = s.GetFloat(n + "UVClampTo01", 0f) != 0f;
                if (layer.clipToRect) Note(LayerDecal, nameof(LayerBlock.clipToRect), n + "UVClampTo01");
                if (i <= 4)
                {
                    int columns = Mathf.Max(1, s.GetInt(n + "FlipbookColumnCount", 1)), rows = Mathf.Max(1, s.GetInt(n + "FlipbookRowCount", 1));
                    if (columns * rows > 1)
                    {
                        layer.flipbook = new FlipbookBlock { columns = columns, rows = rows, frames = Mathf.Max(1, s.GetInt(n + "FlipbookFrameCount", 1)), fps = s.GetFloat(n + "FlipbookFPS", 30f),
                            frameScale = new Vector2(s.GetFloat(n + "FlipbookFrameScaleX", 1f), s.GetFloat(n + "FlipbookFrameScaleY", 1f)) };
                        Note(LayerFlipbook, nameof(LayerBlock.flipbook), n + "FlipbookColumnCount");
                    }
                }
            }
            var mask = s.GetTexture(n + "MaskTex", TexRole.Data, UvBase.Main, false);
            if (mask != null)
            {
                int set = s.GetInt(n + "MaskUVIndex", 0);
                mask.uv = set == 1 ? UvSource.Uv1 : set == 2 ? UvSource.Uv2 : set == 3 ? UvSource.Uv3 : UvSource.Uv0;
                float lo = s.GetFloat(n + "MaskRemapStart", 0f), hi = s.GetFloat(n + "MaskRemapEnd", 1f);
                float k = Mathf.Abs(hi - lo) < 1e-4f ? 1e4f : 1f / (hi - lo);
                bool flip = s.GetFloat(n + "MaskInvertColor", 0f) != 0f;
                layer.mask = new ScalarInput { tex = mask, weights = s.GetVector(n + "MaskTexChannel", new Vector4(0f, 1f, 0f, 0f)), scale = flip ? -k : k, offset = flip ? (1f - lo) * k : -lo * k };
                Note(ModelField.Layers, nameof(LayerBlock.mask), n + "MaskTex");
                if (s.GetFloat(n + "MaskTexAsIDMap", 0f) != 0f && !m.extra.unsupported.Any(u => u.id == "idMask")) m.extra.unsupported.Add(new FeatureNote { id = "idMask", property = n + "MaskTexAsIDMap" });
            }
            int faces = s.GetInt(n + "ApplytoFaces", 0);
            layer.faces = faces == 2 ? FaceSide.Front : faces == 1 ? FaceSide.Back : FaceSide.Both;
            m.layers.Add(layer);
        }
    }
}
