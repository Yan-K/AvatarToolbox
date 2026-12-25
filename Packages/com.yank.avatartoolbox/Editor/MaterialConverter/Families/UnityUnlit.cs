using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Shaders without light: the Built-in ones, URP's, HDRP's and UniUnlit. Only as sources: the old Unlit shaders of VRM 0.x and the old particle shaders.</summary>
    internal sealed class UnityUnlit : UnityFamily
    {
        const string Textured = "texture", Plain = "color", Transparent = "transparent", Cutout = "cutout", Urp = "urp", Hdrp = "hdrp", UniUnlit = "uniunlit", Vrm = "vrm.", Particle = "particle.";

        public override string Id => "unlit";
        public override string DisplayName => "Unlit";
        public override int Order => 1;

        static readonly VariantInfo[] s_variants =
        {
            // One entry for the four: which of them it is follows from the model.
            BuiltIn(Textured, 10752, "Unlit/Texture", "Unlit"), BuiltIn(Plain, 10755, "Unlit/Color"), BuiltIn(Transparent, 10750, "Unlit/Transparent"), BuiltIn(Cutout, 10751, "Unlit/Transparent Cutout"),
            new VariantInfo { id = Urp, displayName = "URP Unlit", isMain = true, shaderGuid = "650dd9526735d5b46b79224bc6e94025", shaderName = "Universal Render Pipeline/Unlit", compatKey = "unlit.urp", pipelines = PipelineMask.Urp },
            new VariantInfo { id = Hdrp, displayName = "HDRP Unlit", isMain = true, shaderGuid = "c4edd00ff2db5b24391a4fcb1762e459", shaderName = "HDRP/Unlit", compatKey = "unlit.hdrp", pipelines = PipelineMask.Hdrp },
            new VariantInfo { id = UniUnlit, displayName = "UniUnlit", shaderGuid = "8c17b56f4bf084c47872edcb95237e4a", shaderName = "UniGLTF/UniUnlit", compatKey = "unlit.uniunlit", pipelines = PipelineMask.BuiltIn | PipelineMask.Urp },
            Source("lightmapped", BuiltInGuid, 10708, "Mobile/Unlit (Supports Lightmap)"),
            Source(Vrm + "texture", "1a70c9898704e1a4691843883f5101af", 0, "VRM/UnlitTexture"), Source(Vrm + "cutout", "4c9ce97af40038f45811fc4b0975a483", 0, "VRM/UnlitCutout"),
            Source(Vrm + "transparent", "df359ad0838642d4fa0339514fcbbb2d", 0, "VRM/UnlitTransparent"), Source(Vrm + "zwrite", "429a3203ab2959741aab76fa2856b450", 0, "VRM/UnlitTransparentZWrite"),
            Source(Particle + "additive", BuiltInGuid, 200, "Legacy Shaders/Particles/Additive"), Source(Particle + "addmultiply", BuiltInGuid, 201, "Legacy Shaders/Particles/~Additive-Multiply"),
            Source(Particle + "softadditive", BuiltInGuid, 202, "Legacy Shaders/Particles/Additive (Soft)"), Source(Particle + "blended", BuiltInGuid, 203, "Legacy Shaders/Particles/Alpha Blended"),
            Source(Particle + "multiply", BuiltInGuid, 205, "Legacy Shaders/Particles/Multiply"), Source(Particle + "multiply2x", BuiltInGuid, 206, "Legacy Shaders/Particles/Multiply (Double)"),
            Source(Particle + "premultiplied", BuiltInGuid, 207, "Legacy Shaders/Particles/Alpha Blended Premultiply"), Source(Particle + "animblended", BuiltInGuid, 209, "Legacy Shaders/Particles/Anim Alpha Blended"),
            Source(Particle + "mobile.additive", BuiltInGuid, 10720, "Mobile/Particles/Additive"), Source(Particle + "mobile.blended", BuiltInGuid, 10721, "Mobile/Particles/Alpha Blended"),
            Source(Particle + "mobile.multiply", BuiltInGuid, 10723, "Mobile/Particles/Multiply")
        };

        // The row stands for these, URP Unlit and HDRP Unlit: which one follows from the material and the pipeline.
        static VariantInfo BuiltIn(string id, long fileId, string shader, string menu = null) => new VariantInfo { id = id, displayName = menu, shaderGuid = BuiltInGuid, shaderFileId = fileId, shaderName = shader, compatKey = "unlit." + id, group = "builtin", isMain = true };
        static VariantInfo Source(string id, string guid, long fileId, string shader) => new VariantInfo { id = id, shaderGuid = guid, shaderFileId = fileId, shaderName = shader, canWrite = false };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;

        static readonly ModelField[] s_baked = { DetailAlbedo, BaseAdjust, AlphaMask, ModelField.Layers, LayerBlend, LayerDecal, ModelField.Emission, EmissionMask, EmissionOwnUv };
        static readonly TargetCaps s_builtInCaps = Can(0, new[] { MainUvTiling, SurfaceCutout, SurfaceTransparent, SurfaceQueue, BaseMap, LightingUnlit, VrcFallback }, new ModelField[0], With(s_baked, BaseColor, SurfacePremultipliedTexture));
        static readonly TargetCaps s_uniUnlitCaps = Can(0, new[] { MainUvTiling, SurfaceCutout, SurfaceTransparent, SurfaceCull, SurfaceQueue, BaseMap, BaseColor, BaseVertexColor, LightingUnlit, VrcFallback }, new ModelField[0], With(s_baked, SurfacePremultipliedTexture));
        static readonly TargetCaps s_urpCaps = Can(0, new[] { MainUvTiling, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceQueue, BaseMap, BaseColor, LightingUnlit }, new ModelField[0], s_baked);
        static readonly TargetCaps s_hdrpCaps = Can(1, new[] { MainUvTiling, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceCull, BaseMap, BaseColor, LightingUnlit, ModelField.Emission, EmissionOwnUv },
            new[] { SurfaceQueue }, new[] { DetailAlbedo, BaseAdjust, AlphaMask, ModelField.Layers, LayerBlend, LayerDecal, EmissionMask });

        static ModelField[] With(ModelField[] list, params ModelField[] more) { var all = new List<ModelField>(list); all.AddRange(more); return all.ToArray(); }

        public override bool AfterSave(MaterialModel model, string variant, Material saved) => variant == Urp ? UnityUrp.AfterSave(model, saved) : variant == Hdrp && HdrpSurface.AfterSave(model, saved);
        public override TargetCaps Caps(string variant) => variant == Urp ? s_urpCaps : variant == Hdrp ? s_hdrpCaps : variant == UniUnlit ? s_uniUnlitCaps : Variant(variant)?.canWrite == false ? new TargetCaps() : s_builtInCaps;

        // ── Reading ──

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var r = new UnityReader(source, result); var m = r.model; string variant = detected.variant ?? "";
            m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f;
            if (variant == Urp) { r.Base("_BaseMap", "_BaseColor"); UrpSurface.Read(r, false); return; }
            if (variant == Hdrp) { ReadHdrp(r); return; }
            if (variant.StartsWith(Particle)) { ReadParticle(r, variant.Substring(Particle.Length)); return; }
            r.Base(source.Has("_MainTex") ? "_MainTex" : null, source.Has("_Color") ? "_Color" : null);
            if (variant == UniUnlit) { ReadUniUnlit(r); return; }

            bool zWrite = variant == Vrm + "zwrite", blends = zWrite || variant.EndsWith("transparent"), clips = variant.EndsWith("cutout");
            SetMode(r, clips ? SurfaceMode.Cutout : blends ? SurfaceMode.Transparent : SurfaceMode.Opaque, blends ? BlendMode.SrcAlpha : BlendMode.One, blends ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero);
            if (zWrite) m.surface.zWrite = true;
            if (clips) r.Cutoff();
        }

        /// <summary>color = map · color; alpha = lerp(min, max, map.a) · color.a; emission = its own texture with its own ST · color.</summary>
        static void ReadHdrp(UnityReader r)
        {
            r.Base("_UnlitColorMap", "_UnlitColor");
            HdrpSurface.ReadRemap(r, "", false);
            HdrpSurface.Read(r, false);
            HdrpSurface.ReadEmission(r, false, UvSource.Uv0);
            r.ExpectKeyword("_ALPHATEST_ON", r.model.surface.cutoff != null, "_AlphaCutoffEnable");
        }

        static void SetMode(UnityReader r, SurfaceMode mode, BlendMode src, BlendMode dst)
        {
            ReadBlend(r.model.surface, mode, src, dst, src, dst);
            r.model.surface.zWrite = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout;
            Blending.Coverage(r.model.surface, r.source, known: false);
            r.Queue(QueueOffset(r.source, mode));
        }

        static void ReadUniUnlit(UnityReader r)
        {
            var s = r.source; var m = r.model; int menu = s.GetInt("_BlendMode", 0);
            if (menu != 0) r.Note(menu == 1 ? SurfaceCutout : SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode");
            SetMode(r, menu == 1 ? SurfaceMode.Cutout : menu == 2 ? SurfaceMode.Transparent : SurfaceMode.Opaque, (BlendMode)s.GetInt("_SrcBlend", 1), (BlendMode)s.GetInt("_DstBlend", 0));
            if (menu == 1) r.Cutoff();
            m.surface.zWrite = s.GetFloat("_ZWrite", 1f) != 0f;
            m.surface.cull = (CullMode)s.GetInt("_CullMode", 2);
            if (m.surface.cull != CullMode.Back) r.Note(SurfaceCull, nameof(SurfaceBlock.cull), "_CullMode");
            if (s.GetFloat("_VColBlendMode", 0f) == 0f) return;
            m.baseColor.vertexColor = m.baseColor.vertexAlpha = 1f;
            r.Note(BaseVertexColor, nameof(BaseBlock.vertexColor), "_VColBlendMode");
        }

        /// <summary>2 · vertex color · _TintColor · texture; the Mobile ones, the soft and the multiplying ones have neither tint nor factor (q2 §4.3).</summary>
        static void ReadParticle(UnityReader r, string kind)
        {
            var s = r.source; var m = r.model; var b = m.baseColor;
            r.Base("_MainTex", null);
            if (s.Has("_TintColor"))
            {
                b.color = s.GetColor("_TintColor", ColorValue.Gray(Mathf.GammaToLinearSpace(0.5f)), out b.opacity) * 2f;
                b.opacity = Mathf.Min(b.opacity * 2f, 1f);
                r.Note(BaseColor, nameof(BaseBlock.color), "_TintColor");
            }
            b.vertexColor = b.vertexAlpha = 1f;
            r.Note(BaseVertexColor, nameof(BaseBlock.vertexColor), null);
            kind = kind.Substring(kind.LastIndexOf('.') + 1);
            var (mode, src, dst) = kind == "additive" ? (SurfaceMode.Additive, BlendMode.SrcAlpha, BlendMode.One)
                : kind == "softadditive" ? (SurfaceMode.SoftAdditive, BlendMode.One, BlendMode.OneMinusSrcColor)
                : kind == "addmultiply" || kind == "premultiplied" ? (SurfaceMode.PremultipliedTexture, BlendMode.One, BlendMode.OneMinusSrcAlpha)
                : kind == "multiply" ? (SurfaceMode.Multiply, BlendMode.Zero, BlendMode.SrcColor)
                : kind == "multiply2x" ? (SurfaceMode.Multiply2x, BlendMode.DstColor, BlendMode.SrcColor)
                : (SurfaceMode.Transparent, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha);
            SetMode(r, mode, src, dst);
            m.surface.cull = CullMode.Off;
            if (kind == "addmultiply") r.Note(SurfacePremultipliedTexture, nameof(SurfaceBlock.mode), null, code: "blendClose");
            if (kind == "animblended") m.extra.unsupported.Add(new FeatureNote { id = "flipbookBlending" });
        }

        // ── Writing ──

        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var now = ActivePipeline.Current;
            variant = options.variant ?? (now == PipelineMask.Urp ? Urp : now == PipelineMask.Hdrp ? Hdrp : Textured);
            if (variant != Urp && variant != Hdrp && variant != UniUnlit)
            {
                var mode = UnityWriter.ModeOf(model);
                // Only without a texture, and with nothing that will be put into one, the color is all there is.
                bool paints = options.CanBake(BakeKinds.MainColor) && (model.layers.Count > 0 || model.detail != null || model.baseColor.adjust?.ops.Count > 0);
                bool glows = options.CanBake(BakeKinds.Emission) && model.emissions.Any(e => e.map != null || e.mask != null || e.albedoTint != 0f);
                bool plain = model.baseColor.map?.texture == null && !paints && !glows;
                variant = mode == SurfaceMode.Cutout ? Cutout : mode != SurfaceMode.Opaque ? Transparent : plain ? Plain : Textured;
            }
            return Variant(variant).Load();
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            // The others only have plain transparency, where alpha is better than none.
            bool hdrp = variant == Hdrp;
            if (variant == Urp || hdrp) Blending.Settle(model);
            var from = UnityWriter.ModeOf(model);
            var mode = variant == Urp || from == SurfaceMode.Opaque || from == SurfaceMode.Cutout ? from : hdrp ? HdrpSurface.ModeIn(from) : SurfaceMode.Transparent;
            var remap = hdrp ? HdrpSurface.TakeRemap(model, false) : null;
            var w = new UnityWriter(model, target, mode, options, result);
            // HDRP Unlit has a slot of its own for emission.
            var plan = w.PlanBase(true, !hdrp, variant != Urp && !hdrp && from == SurfaceMode.PremultipliedTexture);
            w.LoseRest(false);
            if (hdrp) WriteHdrp(w, plan, remap, result);
            else if (variant == Urp) WriteUrp(w, plan, result);
            else if (variant == UniUnlit) WriteUniUnlit(w, plan, result);
            else WriteBuiltIn(w, plan, variant, result);
        }

        /// <summary>Only HDRP Unlit has a slot for it.</summary>
        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => variant == Hdrp && UnityWriter.DarkHdrp(dark, target, false);

        static void LoseVertexColor(UnityWriter w) => w.LostIf(w.model.baseColor.vertexColor > 0f || w.model.baseColor.vertexAlpha > 0f, BaseVertexColor);

        static void KeepFallback(UnityWriter w)
        {
            if (w.model.extra.vrcFallback == null) return;
            w.target.SetTag("VRCFallback", w.model.extra.vrcFallback);
            w.Kept(VrcFallback, null, null);
        }

        static void WriteUrp(UnityWriter w, BasePlan plan, WriteResult result)
        {
            if (w.mode == SurfaceMode.Multiply2x) plan.color *= 2f;
            w.WriteBase(plan, "_BaseMap", "_BaseColor");
            UrpSurface.Write(w, false);
            LoseVertexColor(w);
            w.LostIf(w.model.extra.vrcFallback != null, VrcFallback);
            result.finish = t =>
            {
                UrpSurface.Derive(t);
                Validate(t.Material);
                UrpSurface.Insist(w.model, t.Material);
            };
        }

        static void WriteHdrp(UnityWriter w, BasePlan plan, Vector2? remap, WriteResult result)
        {
            w.WriteBase(plan, "_UnlitColorMap", "_UnlitColor");
            if (remap is Vector2 range)
            {
                w.target.SetFloat("_AlphaRemapMin", range.x);
                w.target.SetFloat("_AlphaRemapMax", range.y);
                w.Kept(AlphaMask, nameof(AlphaBlock.scale), "_AlphaRemapMax");
            }
            HdrpSurface.Write(w, false);
            w.WriteHdrpEmission(false);
            LoseVertexColor(w);
            w.LostIf(w.model.extra.vrcFallback != null, VrcFallback);
            result.finish = t =>
            {
                HdrpSurface.Derive(t, w.model, false);
                t.Material.globalIlluminationFlags = EmissionFlags(w.emitted, false);
                HdrpSurface.Validate(t.Material);
                HdrpSurface.Insist(w.model, t.Material);
            };
        }

        /// <summary>A copy of an HDRP Unlit material is validated once more, as HDRP itself does with a new file.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            if (variant != Hdrp) return true;
            int queue = native.renderQueue;
            result.finish = t =>
            {
                HdrpSurface.Validate(t.Material);
                if (queue >= 0) t.SetQueue(queue);
            };
            return true;
        }

        /// <summary>Everything about these but the cutoff is fixed in the shader.</summary>
        static void WriteBuiltIn(UnityWriter w, BasePlan plan, string variant, WriteResult result)
        {
            var s = w.model.surface;
            if (variant == Plain) { w.target.SetColor("_Color", plan.color, 1f); w.Kept(BaseColor, nameof(BaseBlock.color), "_Color"); }
            else w.WriteBase(plan, "_MainTex", null);
            if (variant == Cutout) { w.target.SetFloat("_Cutoff", s.cutoff ?? 0.5f); w.Kept(SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            w.Surface(null);
            w.LoseBlend();
            w.LostIf((s.zWrite ?? variant != Transparent) != (variant != Transparent), variant == Transparent ? SurfaceTransparent : ModelField.None, nameof(SurfaceBlock.zWrite));
            LoseVertexColor(w);
            KeepFallback(w);
            if (s.queueOffset == 0) return;
            w.Kept(SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
            result.finish = t => t.SetQueue(Mathf.Clamp(StandardQueue(w.mode) + s.queueOffset, 0, 5000));
        }

        static void WriteUniUnlit(UnityWriter w, BasePlan plan, WriteResult result)
        {
            var b = w.model.baseColor; var s = w.model.surface;
            bool blends = w.mode == SurfaceMode.Transparent, clips = w.mode == SurfaceMode.Cutout, vertex = b.vertexColor > 0f, zWrite = s.zWrite ?? !blends;
            w.WriteBase(plan, "_MainTex", "_Color");
            w.Surface("_CullMode");
            w.LoseBlend();
            KeepFallback(w);
            w.target.SetFloat("_BlendMode", clips ? 1f : blends ? 2f : 0f);
            if (blends && s.mode == SurfaceMode.Transparent) w.Kept(SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode");
            if (clips) { w.target.SetFloat("_Cutoff", s.cutoff ?? 0.5f); w.Kept(SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            w.target.SetFloat("_VColBlendMode", vertex ? 1f : 0f);
            if (vertex && b.vertexColor == 1f && b.vertexAlpha == 1f) w.Kept(BaseVertexColor, nameof(BaseBlock.vertexColor), "_VColBlendMode");
            else if (vertex) w.Near(BaseVertexColor, nameof(BaseBlock.vertexColor), "_VColBlendMode", "onOff");
            else w.LostIf(b.vertexAlpha > 0f, BaseVertexColor, nameof(BaseBlock.vertexAlpha));
            if (zWrite == blends) w.Warn("inspectorResets", "_ZWrite");
            if (s.queueOffset != 0) w.Kept(SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);

            // The same as UniGLTF's own function, which may not be there to call.
            result.finish = t =>
            {
                t.SetTag("RenderType", blends ? "Transparent" : clips ? "TransparentCutout" : "Opaque");
                t.SetFloat("_SrcBlend", (float)(blends ? BlendMode.SrcAlpha : BlendMode.One));
                t.SetFloat("_DstBlend", (float)(blends ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
                t.SetFloat("_ZWrite", zWrite ? 1f : 0f);
                t.SetKeyword("_ALPHATEST_ON", clips);
                t.SetKeyword("_ALPHABLEND_ON", blends);
                t.SetKeyword("_VERTEXCOL_MUL", vertex);
                int queue = StandardQueue(w.mode) + s.queueOffset;
                t.SetQueue(queue == 2000 ? -1 : Mathf.Clamp(queue, 0, 5000));
            };
        }
    }
}
