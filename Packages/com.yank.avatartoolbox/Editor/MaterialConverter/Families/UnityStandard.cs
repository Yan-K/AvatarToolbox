using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>The Built-in pipeline's lit shaders: Standard in its two workflows, Autodesk Interactive, and as sources only the Legacy and Mobile ones.</summary>
    internal sealed class UnityStandard : UnityFamily
    {
        const string Metallic = "metallic", Specular = "specular", Autodesk = "autodesk", Legacy = "legacy.";

        public override string Id => "standard";
        public override string DisplayName => "Standard";
        public override int Order => 0;

        static readonly VariantInfo[] s_variants = new[]
        {
            new VariantInfo { id = Metallic, displayName = "Standard", isMain = true, shaderFileId = 46, shaderName = "Standard", compatKey = "standard.metallic" },
            new VariantInfo { id = Specular, displayName = "Standard (Specular setup)", listName = "Standard (Specular)", shaderFileId = 45, shaderName = "Standard (Specular setup)", compatKey = "standard.specular" },
            new VariantInfo { id = Autodesk, displayName = "Autodesk Interactive", shaderFileId = 47, shaderName = "Autodesk Interactive", compatKey = "standard.roughness" }
        }
        .Concat(Old("Legacy Shaders/", 1, "Diffuse Fast", "Bumped Diffuse", "Specular", "Bumped Specular", "Diffuse Detail", "VertexLit", "Diffuse", "Parallax Diffuse", "Parallax Specular"))
        .Concat(Old("Legacy Shaders/Self-Illumin/", 10, "Diffuse", "Bumped Diffuse", "Specular", "Bumped Specular", "VertexLit", "Parallax Diffuse", "Parallax Specular"))
        .Concat(Old("Legacy Shaders/Reflective/", 20, "Diffuse", "Bumped Diffuse", "Specular", "Bumped Specular", "VertexLit", "Bumped Unlit", "Bumped VertexLit", "Parallax Diffuse", "Parallax Specular"))
        .Concat(Old("Legacy Shaders/Transparent/", 30, "Diffuse", "Bumped Diffuse", "Specular", "Bumped Specular", "VertexLit", "Parallax Diffuse", "Parallax Specular"))
        .Concat(Old("Legacy Shaders/Lightmapped/", 40, "VertexLit", "Diffuse", "Bumped Diffuse", "Specular", "Bumped Specular"))
        .Concat(Old("Legacy Shaders/Transparent/Cutout/", 50, "VertexLit", "Diffuse", "Bumped Diffuse", "Specular", "Bumped Specular"))
        .Concat(Old("Legacy Shaders/", 100, "Decal"))
        .Concat(Old("Legacy Shaders/Transparent/Cutout/", 10512, "Soft Edge Unlit"))
        .Concat(Old("Mobile/", 10701, "VertexLit"))
        .Concat(Old("Mobile/", 10703, "Diffuse", "Bumped Diffuse", "Bumped Specular", "Bumped Specular (1 Directional Realtime Light)", "VertexLit (Only Directional Lights)"))
        .Select(v => { v.shaderGuid = BuiltInGuid; return v; }).ToArray();

        static IEnumerable<VariantInfo> Old(string folder, long firstId, params string[] names) =>
            names.Select((name, i) => new VariantInfo { id = Legacy + (firstId + i), shaderFileId = firstId + i, shaderName = folder + name, canWrite = false });

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;

        /// <summary>Autodesk Interactive has no flag here, but the built-in shaders never go missing.</summary>
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_Metallic" ? ShaderPropertyFlags.Gamma : ShaderPropertyFlags.None;

        static readonly TargetCaps s_caps = Can(1,
            new[] { MainUvTiling, TexOwnTiling, TexUvSet, SurfaceCutout, SurfaceTransparent, SurfaceQueue, BaseMap, BaseColor, NormalMap, NormalSecond, DetailAlbedo, Height, Occlusion,
                PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrFadeSplit, LightingLambert, ModelField.Emission, VrcFallback },
            new[] { PbrHighlight, PbrEnvironment, BlinnPhong },
            new[] { SurfacePremultipliedTexture, BaseAdjust, AlphaMask, ModelField.Layers, LayerBlend, LayerDecal, PbrReflectance, EmissionMask, EmissionOwnUv });

        public override TargetCaps Caps(string variant) => Variant(variant)?.canWrite == false ? new TargetCaps() : s_caps;

        // ── Reading ──

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var r = new UnityReader(source, result);
            if (detected.variant != null && detected.variant.StartsWith(Legacy)) ReadLegacy(r, Variant(detected.variant).shaderName);
            else ReadStandard(r, detected.variant);
        }

        void ReadStandard(UnityReader r, string variant)
        {
            var s = r.source; var m = r.model;
            r.Base("_MainTex", "_Color");
            bool fades = ReadMode(r);
            if (variant == Autodesk) ReadRoughness(r);
            else r.Pbr(PbrNames.Standard, variant == Specular, s.GetFloat("_SmoothnessTextureChannel", 0f) == 1f);
            m.pbr.fadeWithAlpha = fades;
            r.NormalMap();
            r.Occlusion();
            r.Height(0.02f);
            r.Detail(false);
            // Not the flags, which only say what the next edit will make of it.
            r.Emission(fades, s.Keyword("_EMISSION"));

            r.ExpectKeyword("_NORMALMAP", m.normal != null, "_BumpMap");
            if (variant != Specular) r.ExpectKeyword("_METALLICGLOSSMAP", !m.pbr.metallic.IsConstant, "_MetallicGlossMap");
            if (variant == Specular) r.ExpectKeyword("_SPECGLOSSMAP", m.pbr.specularMap != null, "_SpecGlossMap");
            r.ExpectKeyword("_PARALLAXMAP", m.height != null, "_ParallaxMap");
            r.ExpectKeyword("_DETAIL_MULX2", m.detail != null || m.normal?.second != null, "_DetailAlbedoMap");
            if (variant != Autodesk) r.ExpectKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", m.baseColor.ignoreMapAlpha, "_SmoothnessTextureChannel");
        }

        /// <summary>What is drawn counts, not what the menu says: scripts often change only one of them. Returns whether highlights and emission fade out together with the color.</summary>
        static bool ReadMode(UnityReader r)
        {
            var s = r.source; var surface = r.model.surface;
            bool clips = s.Keyword("_ALPHATEST_ON"), fade = s.Keyword("_ALPHABLEND_ON"), premultiply = s.Keyword("_ALPHAPREMULTIPLY_ON");
            var src = (BlendMode)s.GetInt("_SrcBlend", 1); var dst = (BlendMode)s.GetInt("_DstBlend", 0);
            // Without one of the two keywords the shader returns an alpha of 1.
            bool solid = !fade && !premultiply && (src == BlendMode.One || src == BlendMode.SrcAlpha) && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha);
            var mode = solid ? clips ? SurfaceMode.Cutout : SurfaceMode.Opaque : ModeOf(src, dst, clips, premultiply);
            ReadBlend(surface, mode, src, dst, src, dst);
            Blending.Mark(surface, premultiply);
            surface.zWrite = s.GetFloat("_ZWrite", 1f) >= 0.5f;
            surface.castShadow = s.PassEnabled("ShadowCaster");
            Blending.Coverage(surface, s, known: false);
            if (clips) r.Cutoff();
            r.Queue(QueueOffset(s, mode));

            int menu = s.GetInt("_Mode", 0), drawn = mode == SurfaceMode.Opaque ? 0 : mode == SurfaceMode.Cutout ? 1 : premultiply ? 3 : 2;
            if (mode != SurfaceMode.Opaque) r.Note(mode == SurfaceMode.Cutout ? SurfaceCutout : SurfaceTransparent, nameof(SurfaceBlock.mode), "_Mode");
            if (menu != drawn) r.Warn("modeMismatch", "_Mode");
            return !premultiply;
        }

        static void ReadRoughness(UnityReader r)
        {
            var pbr = r.model.pbr = new PbrBlock();
            var map = r.MapOrNumber("_MetallicGlossMap", TexRole.Data, PbrMetallic, nameof(PbrBlock.metallic));
            pbr.metallic = map != null ? ScalarInput.From(map, 0) : ScalarInput.Const(r.Number("_Metallic", 0f, PbrMetallic, nameof(PbrBlock.metallic)));
            var rough = r.MapOrNumber("_SpecGlossMap", TexRole.Data, PbrSmoothness, nameof(PbrBlock.smoothness));
            pbr.smoothness = rough != null ? ScalarInput.From(rough, 0, -1f, 1f) : ScalarInput.Const(1f - r.Number("_Glossiness", 0.5f, PbrSmoothness, nameof(PbrBlock.smoothness)));
            r.Switches("_GlossyReflections");
        }

        /// <summary>These differ in which properties they have, so those decide. Only how they blend is in the name.</summary>
        static void ReadLegacy(UnityReader r, string name)
        {
            var s = r.source; var m = r.model;
            bool vertexLit = name.Contains("VertexLit"), mobile = name.StartsWith("Mobile/"), soft = name.EndsWith("Soft Edge Unlit"), unlit = name.EndsWith("Unlit");
            bool cutout = name.Contains("/Cutout/"), transparent = !cutout && name.Contains("/Transparent/");
            r.Base("_MainTex", s.Has("_Color") ? "_Color" : null);
            var map = m.baseColor.map;

            var mode = cutout ? SurfaceMode.Cutout : transparent ? SurfaceMode.Transparent : SurfaceMode.Opaque;
            ReadBlend(m.surface, mode, transparent ? BlendMode.SrcAlpha : BlendMode.One, transparent ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero, BlendMode.One, transparent ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero);
            m.surface.zWrite = !transparent;
            m.surface.castShadow = s.PassEnabled("ShadowCaster");
            m.surface.alphaToMask = cutout && vertexLit;
            m.surface.alphaToMaskUnset = !m.surface.alphaToMask;
            if (cutout) r.Cutoff();
            if (soft) { m.surface.cull = CullMode.Off; r.Note(SurfaceCutout, nameof(SurfaceBlock.mode), null, code: "softEdge"); }
            r.Queue(QueueOffset(s, mode));
            if (unlit) { m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f; }

            if (s.Has("_Shininess"))
            {
                // The exponent is that of the shader: _Shininess · 128.
                m.blinnPhong = new BlinnPhongBlock { color = ColorValue.White, exponent = r.Number("_Shininess", 0.078125f, BlinnPhong, nameof(BlinnPhongBlock.exponent)) * 128f };
                if (s.Has("_SpecColor")) m.blinnPhong.color = r.Color("_SpecColor", ColorValue.Gray(Mathf.GammaToLinearSpace(0.5f)), BlinnPhong, nameof(BlinnPhongBlock.color));
                if (!vertexLit && map != null) m.blinnPhong.gloss = ScalarInput.From(map, 3);
            }

            // Normal and height go with the ST of the normal texture; the Mobile ones with the main one.
            var bumps = s.Has("_BumpMap") ? s.GetTexture("_BumpMap", TexRole.Normal, mobile ? UvBase.Main : UvBase.Raw, !mobile) : null;
            if (bumps != null)
            {
                r.Note(ModelField.NormalMap, nameof(NormalLayer.map), "_BumpMap");
                r.Normals().first = new NormalLayer { map = bumps };
            }
            var height = s.Has("_ParallaxMap") ? s.GetTexture("_ParallaxMap", TexRole.Data, UvBase.Raw, false) : null;
            if (height != null && !height.IsMissing)
            {
                r.St("_BumpMap", out height.transform.tiling, out height.transform.offset);
                r.Note(ModelField.Height, nameof(HeightBlock.map), "_ParallaxMap");
                m.height = new HeightBlock { map = ScalarInput.From(height, 3), amplitude = r.Number("_Parallax", 0.02f, ModelField.Height, nameof(HeightBlock.amplitude)) };
            }

            if (s.Has("_Detail") && s.GetTexture("_Detail", TexRole.Color, UvBase.Raw) is TexInput detail && !detail.IsMissing)
            {
                r.Note(DetailAlbedo, nameof(DetailBlock.albedo), "_Detail");
                m.detail = new DetailBlock { albedo = detail };
            }
            if (s.Has("_DecalTex") && s.GetTexture("_DecalTex", TexRole.Color, UvBase.Raw) is TexInput decal)
            {
                // The shader tints the two of them together.
                r.Note(ModelField.Layers, nameof(LayerBlock.map), "_DecalTex", 0);
                m.layers.Add(new LayerBlock { map = decal, color = m.baseColor.color });
            }
            if (s.Has("_LightMap") && s.GetTexture("_LightMap", TexRole.Color, UvBase.Raw) != null) m.extra.unsupported.Add(new FeatureNote { id = "lightmapTexture", property = "_LightMap" });
            ReadGlow(r);
            ReadReflection(r);
        }

        static void ReadGlow(UnityReader r)
        {
            var s = r.source; var m = r.model;
            if (s.Has("_Illum"))
            {
                // The base color again, where the alpha of this texture says so. _Emission only counts for baked light.
                var mask = s.GetTexture("_Illum", TexRole.Data, UvBase.Raw);
                r.Note(ModelField.Emission, nameof(EmissionBlock.mask), "_Illum", 0);
                m.emissions.Add(new EmissionBlock { color = ColorValue.White, albedoTint = 1f, mask = mask == null ? null : ScalarInput.From(mask, 3), fadeWithAlpha = true, gi = s.GlobalIllumination });
            }
            else if (s.Has("_Emission"))
            {
                var color = s.GetColor("_Emission", ColorValue.Black, out _);
                if (color.IsBlack) return;
                r.Note(ModelField.Emission, nameof(EmissionBlock.color), "_Emission", 0);
                m.emissions.Add(new EmissionBlock { color = color, fadeWithAlpha = true, gi = s.GlobalIllumination });
            }
        }

        /// <summary>_Cube · _ReflectColor · alpha of the main texture, added on top. There is no roughness and no fresnel, so it only comes close to what a PBR shader does with a cubemap.</summary>
        static void ReadReflection(UnityReader r)
        {
            var s = r.source; var m = r.model;
            if (!s.Has("_Cube") || !(s.GetTexture("_Cube", TexRole.Color, UvBase.Raw)?.texture is Texture cube)) return;
            if (m.blinnPhong != null) { m.extra.unsupported.Add(new FeatureNote { id = "reflectionCube", property = "_Cube" }); return; }
            r.Note(PbrCubemap, null, "_Cube", code: "legacyReflection");
            m.pbr = new PbrBlock
            {
                smoothness = ScalarInput.Const(1f), highlight = 0f, environment = 1f,
                cubemap = new CubemapBlock { cubemap = cube, color = s.GetColor("_ReflectColor", ColorValue.White, out _), overrideProbe = true }
            };
        }

        // ── Writing ──

        /// <summary>The family's row stands for the workflow the source has. A shader that was chosen stays the one chosen; the other workflow is converted (Approximate where it is).</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            // The legacy shaders are only read.
            var chosen = options.variant != null ? Variant(options.variant) : null;
            variant = chosen != null && chosen.canWrite ? options.variant : UnityWriter.NeedsSpecular(model) ? Specular : Metallic;
            return Variant(variant).Load();
        }

        // Filamented's main shaders have Standard's keys, so their own keywords would come along on the fast path.
        static readonly string[] s_filamented = { "_LIGHTMAPSPECULAR", "_NORMALMAP_SHADOW", "_BAKERY_SH", "_BAKERY_RNM", "_BAKERY_MONOSH", "_BAKERY_VERTEXLM", "_LTCGI", "_VRCLV" };

        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            // Filamented's Transparent draws a premultiplied texture, which Standard's would multiply once more: through the model, which divides it.
            if (native.keywords.Contains("_ALPHAPREMULTIPLY_ON") && FilamentedShaders.IsOwn(native)) return false;
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            foreach (string k in s_filamented) target.SetKeyword(k, false);
            return true;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            var from = UnityWriter.ModeOf(model);
            var mode = from == SurfaceMode.Opaque || from == SurfaceMode.Cutout ? from : SurfaceMode.Transparent;
            var w = new UnityWriter(model, target, mode, options, result);
            bool blends = mode == SurfaceMode.Transparent, fades = UnityWriter.Fades(model);

            var plan = w.PlanBase(false, false, from == SurfaceMode.PremultipliedTexture);
            var shine = w.Shines(variant == Specular, plan);
            bool smoothInAlpha = false;
            if (variant == Autodesk) w.WriteRoughness(shine, plan);
            else smoothInAlpha = w.WriteShine(shine, PbrNames.Standard, plan, true);
            w.WriteBase(plan, "_MainTex", "_Color", smoothInAlpha);
            w.Normal(true);
            w.Detail(false);
            w.Height();
            w.Occlusion();
            w.Emission(!blends || fades);
            w.LostIf(model.pbr?.clearCoat != null, PbrClearCoat);

            w.Surface(null);
            w.LoseBlend();
            w.LoseRest(true);
            w.LostIf(model.lighting.receiveShadow < 1f, LightingReceiveShadow);
            if (model.extra.vrcFallback != null) { target.SetTag("VRCFallback", model.extra.vrcFallback); w.Kept(VrcFallback, null, null); }

            int menu = mode == SurfaceMode.Opaque ? 0 : mode == SurfaceMode.Cutout ? 1 : fades ? 2 : 3, queue = StandardQueue(mode) + model.surface.queueOffset;
            target.SetFloat("_Mode", menu);
            if (from == mode && menu > 0) w.Kept(blends ? SurfaceTransparent : SurfaceCutout, nameof(SurfaceBlock.mode), "_Mode");
            if (mode == SurfaceMode.Cutout) { target.SetFloat("_Cutoff", model.surface.cutoff ?? 0.5f); w.Kept(SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            else w.LostIf(model.surface.cutoff > 0.01f, SurfaceCutout, nameof(SurfaceBlock.cutoff));
            if (model.surface.queueOffset != 0) w.Kept(SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);

            bool zWrite = model.surface.zWrite ?? !blends;
            // Both stay until the next edit: Standard's inspector has a fixed value for the one and a range for the other.
            if (zWrite == blends) w.Warn("inspectorResets", "_ZWrite");
            if (queue < (blends ? 2501 : menu == 1 ? 2450 : 0) || queue > (blends ? 3999 : menu == 1 ? 2500 : 2449)) w.Warn("inspectorResets", "m_CustomRenderQueue");

            result.finish = t =>
            {
                t.SetTag("RenderType", blends ? "Transparent" : menu == 1 ? "TransparentCutout" : "");
                t.SetFloat("_SrcBlend", (float)(menu == 2 ? BlendMode.SrcAlpha : BlendMode.One));
                t.SetFloat("_DstBlend", (float)(blends ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
                t.SetFloat("_ZWrite", blends ? 0f : 1f);
                t.Material.globalIlluminationFlags = EmissionFlags(w.emitted, false);
                SetKeywords(t, variant, menu, w.emitted != null);
                t.SetQueue(menu == 0 ? -1 : StandardQueue(mode));
                Validate(t.Material);
                t.SetFloat("_ZWrite", zWrite ? 1f : 0f);
                t.SetPass("ShadowCaster", model.surface.castShadow);
                t.SetQueue(queue == 2000 ? -1 : Mathf.Clamp(queue, 0, 5000));
            };
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => DarkEmission(dark, target, "_MainTex", false);

        static void SetKeywords(IMaterialAccess t, string variant, int menu, bool emission)
        {
            t.SetKeyword("_ALPHATEST_ON", menu == 1);
            t.SetKeyword("_ALPHABLEND_ON", menu == 2);
            t.SetKeyword("_ALPHAPREMULTIPLY_ON", menu == 3);
            t.SetKeyword("_NORMALMAP", HasTexture(t, "_BumpMap") || HasTexture(t, "_DetailNormalMap"));
            if (variant != Specular) t.SetKeyword("_METALLICGLOSSMAP", HasTexture(t, "_MetallicGlossMap"));
            if (variant != Metallic) t.SetKeyword("_SPECGLOSSMAP", HasTexture(t, "_SpecGlossMap"));
            t.SetKeyword("_PARALLAXMAP", HasTexture(t, "_ParallaxMap"));
            t.SetKeyword("_DETAIL_MULX2", HasTexture(t, "_DetailAlbedoMap") || HasTexture(t, "_DetailNormalMap"));
            t.SetKeyword("_EMISSION", emission);
            if (variant != Autodesk) t.SetKeyword("_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A", t.GetFloat("_SmoothnessTextureChannel", 0f) == 1f);
            // These two belong to the drawers of their properties, Validate leaves them alone.
            t.SetKeyword("_SPECULARHIGHLIGHTS_OFF", t.GetFloat("_SpecularHighlights", 1f) == 0f);
            t.SetKeyword("_GLOSSYREFLECTIONS_OFF", t.GetFloat("_GlossyReflections", 1f) == 0f);
        }
    }
}
