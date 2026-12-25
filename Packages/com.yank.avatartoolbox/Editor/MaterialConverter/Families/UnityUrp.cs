using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>URP's blending and depth, which Lit, Simple Lit and Unlit have under the same names. URP works most of it out from a few properties; it is written here too, so that it does not depend on URP's editor code.</summary>
    internal static class UrpSurface
    {
        enum Blend { Alpha, Premultiply, Additive, Multiply }

        /// <summary>Returns whether highlights and emission fade out together with the color.</summary>
        public static bool Read(UnityReader r, bool lit)
        {
            var s = r.source; var surface = r.model.surface;
            bool transparent = s.GetFloat("_Surface", 0f) != 0f, clips = s.GetFloat("_AlphaClip", 0f) != 0f, keep = lit && s.GetFloat("_BlendModePreserveSpecular", 1f) != 0f;
            var blend = (Blend)s.GetInt("_Blend", 0);
            surface.mode = !transparent ? clips ? SurfaceMode.Cutout : SurfaceMode.Opaque
                : blend == Blend.Premultiply ? SurfaceMode.PremultipliedTexture : blend == Blend.Additive ? SurfaceMode.Additive : blend == Blend.Multiply ? SurfaceMode.Multiply : SurfaceMode.Transparent;
            surface.srcColor = (BlendMode)s.GetInt("_SrcBlend", 1); surface.dstColor = (BlendMode)s.GetInt("_DstBlend", 0);
            surface.srcAlpha = (BlendMode)s.GetInt("_SrcBlendAlpha", 1); surface.dstAlpha = (BlendMode)s.GetInt("_DstBlendAlpha", 0);
            // Additive and Multiply take alpha into the color in the shader, or the blend factor does.
            Blending.Mark(surface, true);
            if (clips) r.Cutoff();
            if (transparent) r.Note(FieldOf(surface.mode), nameof(SurfaceBlock.mode), "_Surface");
            Blending.Coverage(surface, s);
            surface.zWrite = s.GetFloat("_ZWrite", 1f) != 0f;
            surface.cull = (CullMode)s.GetInt("_Cull", 2);
            if (surface.cull != CullMode.Back) r.Note(SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            surface.flipBackNormal = !lit;
            // URP switches this pass off for everything transparent, that is not a choice of the user.
            surface.castShadow = transparent || s.PassEnabled("ShadowCaster");
            int standard = !transparent ? clips ? 2450 : 2000 : 3000;
            r.Queue(s.RenderQueue < 0 ? 0 : s.RenderQueue - standard, "_QueueOffset");
            bool fades = !(transparent && keep && (blend == Blend.Alpha || blend == Blend.Additive));
            if (r.model.pbr != null) r.model.pbr.fadeWithAlpha = fades;
            return fades;
        }

        static ModelField FieldOf(SurfaceMode mode) => mode == SurfaceMode.PremultipliedTexture ? SurfacePremultipliedTexture : mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive ? SurfaceAdditive
            : mode == SurfaceMode.Multiply || mode == SurfaceMode.Multiply2x ? SurfaceMultiply : SurfaceTransparent;

        /// <summary>Highlights stay when the surface fades: URP then multiplies by alpha in the shader.</summary>
        static bool KeepsSpecular(MaterialModel model) => UnityWriter.ModeOf(model) == SurfaceMode.Transparent && !UnityWriter.Fades(model);

        /// <param name="lit">It has highlights that can stay when the surface fades.</param>
        public static void Write(UnityWriter w, bool lit)
        {
            var t = w.target; var s = w.model.surface; var mode = w.mode;
            bool solid = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout;
            var blend = mode == SurfaceMode.PremultipliedTexture ? Blend.Premultiply : mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive ? Blend.Additive
                : mode == SurfaceMode.Multiply || mode == SurfaceMode.Multiply2x ? Blend.Multiply : Blend.Alpha;
            t.SetFloat("_Surface", solid ? 0f : 1f);
            t.SetFloat("_Blend", solid ? 0f : (float)blend);
            var clip = s.cutoff ?? (mode == SurfaceMode.Cutout ? 0.5f : (float?)null);
            t.SetFloat("_AlphaClip", clip != null ? 1f : 0f);
            if (clip is float cutoff) { t.SetFloat("_Cutoff", cutoff); w.Kept(SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            if (lit) t.SetFloat("_BlendModePreserveSpecular", KeepsSpecular(w.model) || solid ? 1f : 0f);
            t.SetFloat("_QueueOffset", s.queueOffset);
            if (s.queueOffset != 0) w.Kept(SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_QueueOffset");
            if (!solid)
            {
                bool close = mode == SurfaceMode.SoftAdditive || mode == SurfaceMode.Multiply2x || mode == SurfaceMode.Custom || Blending.IgnoresAlpha(s) && Blending.AlphaVaries(w.model);
                if (close) w.Near(FieldOf(mode), nameof(SurfaceBlock.mode), "_Surface", "blendClose"); else w.Kept(FieldOf(mode), nameof(SurfaceBlock.mode), "_Surface");
            }
            w.Surface("_Cull");
            if (lit) w.LostIf(s.cull != CullMode.Back && s.flipBackNormal, SurfaceFlipBackNormal);
            if ((s.zWrite ?? solid) != solid) w.Near(SurfaceTransparent, nameof(SurfaceBlock.zWrite), "_ZWrite", "urpResets");
        }

        /// <summary>What URP derives from the properties above.</summary>
        public static void Derive(IMaterialAccess t)
        {
            bool transparent = t.GetFloat("_Surface", 0f) != 0f, clips = t.GetFloat("_AlphaClip", 0f) != 0f;
            var blend = (Blend)t.GetInt("_Blend", 0);
            bool keep = transparent && (blend == Blend.Alpha || blend == Blend.Additive) && t.GetFloat("_BlendModePreserveSpecular", 0f) != 0f;
            var (src, dst, srcAlpha, dstAlpha) = !transparent ? (BlendMode.One, BlendMode.Zero, BlendMode.One, BlendMode.Zero)
                : blend == Blend.Premultiply ? (BlendMode.One, BlendMode.OneMinusSrcAlpha, BlendMode.One, BlendMode.OneMinusSrcAlpha)
                : blend == Blend.Additive ? (BlendMode.SrcAlpha, BlendMode.One, BlendMode.One, BlendMode.One)
                : blend == Blend.Multiply ? (BlendMode.DstColor, BlendMode.Zero, BlendMode.Zero, BlendMode.One)
                : (BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, BlendMode.One, BlendMode.OneMinusSrcAlpha);
            t.SetFloat("_SrcBlend", (float)(keep ? BlendMode.One : src));
            t.SetFloat("_DstBlend", (float)dst);
            t.SetFloat("_SrcBlendAlpha", (float)srcAlpha);
            t.SetFloat("_DstBlendAlpha", (float)dstAlpha);
            t.SetFloat("_ZWrite", transparent ? 0f : 1f);
            t.SetFloat("_AlphaToMask", !transparent && clips ? 1f : 0f);
            t.SetTag("RenderType", transparent ? "Transparent" : clips ? "TransparentCutout" : "Opaque");
            t.SetKeyword("_ALPHATEST_ON", clips);
            t.SetKeyword("_SURFACE_TYPE_TRANSPARENT", transparent);
            t.SetKeyword("_ALPHAPREMULTIPLY_ON", keep);
            t.SetKeyword("_ALPHAMODULATE_ON", transparent && blend == Blend.Multiply);
            t.SetPass("DepthOnly", !transparent);
            t.SetPass("ShadowCaster", !transparent);
        }

        /// <summary>What the model wants otherwise than URP would have it, and the queue. URP knows only −50 to 50 in its own window, but takes any offset.</summary>
        public static void Insist(MaterialModel model, Material m)
        {
            bool solid = m.GetFloat("_Surface") == 0f, zWrite = model.surface.zWrite ?? solid;
            if (zWrite != solid) { m.SetFloat("_ZWrite", zWrite ? 1f : 0f); m.SetShaderPassEnabled("DepthOnly", zWrite); }
            if (solid) m.SetShaderPassEnabled("ShadowCaster", model.surface.castShadow);
            m.doubleSidedGI = model.surface.doubleSidedGI;
            m.renderQueue = Mathf.Clamp((!solid ? 3000 : m.GetFloat("_AlphaClip") != 0f ? 2450 : 2000) + model.surface.queueOffset, 0, 5000);
        }
    }

    /// <summary>URP's Lit, Complex Lit and Simple Lit.</summary>
    internal sealed class UnityUrp : UnityFamily
    {
        const string Lit = "lit", ComplexLit = "complexlit", SimpleLit = "simplelit", EditorAssembly = ", Unity.RenderPipelines.Universal.Editor";

        public override string Id => "urp";
        public override string DisplayName => "URP";
        public override int Order => 2;

        static readonly VariantInfo[] s_variants =
        {
            new VariantInfo { id = Lit, displayName = "Lit", isMain = true, shaderGuid = "933532a4fcc9baf4fa0491de14d08ed7", shaderName = "Universal Render Pipeline/Lit", compatKey = "urp.lit", pipelines = PipelineMask.Urp },
            new VariantInfo { id = ComplexLit, displayName = "Complex Lit", shaderGuid = "ee7e4c9a5f6364b688a332c67fc32cca", shaderName = "Universal Render Pipeline/Complex Lit", compatKey = "urp.complexlit", pipelines = PipelineMask.Urp },
            new VariantInfo { id = SimpleLit, displayName = "Simple Lit", shaderGuid = "8d2bb70cbf9db8d4da26e15b26e74248", shaderName = "Universal Render Pipeline/Simple Lit", compatKey = "urp.simplelit", pipelines = PipelineMask.Urp }
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_EmissionColor" ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        static readonly ModelField[] s_surface = { MainUvTiling, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceQueue, BaseMap, BaseColor,
            NormalMap, LightingLambert, LightingReceiveShadow, ModelField.Emission };
        static readonly ModelField[] s_lit = { TexOwnTiling, ModelField.Height, ModelField.Occlusion, PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrFadeSplit };
        static readonly ModelField[] s_baked = { DetailAlbedo, BaseAdjust, AlphaMask, ModelField.Layers, ModelField.LayerBlend, LayerDecal, EmissionMask, EmissionOwnUv };

        static readonly TargetCaps s_litCaps = Can(1, Join(s_surface, s_lit), new[] { NormalSecond, PbrHighlight, PbrEnvironment, BlinnPhong }, Join(s_baked, PbrReflectance));
        static readonly TargetCaps s_complexCaps = Can(1, Join(Join(s_surface, s_lit), PbrClearCoat), new[] { NormalSecond, PbrHighlight, PbrEnvironment, BlinnPhong }, Join(s_baked, PbrReflectance));
        static readonly TargetCaps s_simpleCaps = Can(1, Join(s_surface, BlinnPhong), new[] { PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrHighlight }, s_baked);

        static ModelField[] Join(ModelField[] a, params ModelField[] b) { var all = new ModelField[a.Length + b.Length]; a.CopyTo(all, 0); b.CopyTo(all, a.Length); return all; }

        public override bool AfterSave(MaterialModel model, string variant, Material saved) => AfterSave(model, saved);
        public override TargetCaps Caps(string variant) => variant == SimpleLit ? s_simpleCaps : variant == ComplexLit ? s_complexCaps : s_litCaps;

        // ── Reading ──

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var r = new UnityReader(source, result); var m = r.model;
            // _MainTex, _Color and _Glossiness are there as well, but only for baking light.
            r.Base("_BaseMap", "_BaseColor");
            bool solid = source.GetFloat("_Surface", 0f) == 0f;
            if (detected.variant == SimpleLit) ReadSimple(r, solid);
            else
            {
                r.Pbr(PbrNames.Urp, source.GetFloat("_WorkflowMode", 1f) == 0f, solid && source.GetFloat("_SmoothnessTextureChannel", 0f) != 0f);
                r.Occlusion();
                r.Height(0.005f);
                if (detected.variant == ComplexLit) ReadCoat(r);
            }
            r.NormalMap();
            // Simple Lit has the property and does nothing with it.
            if (detected.variant == SimpleLit) { if (m.normal != null) m.normal.first.scale = 1f; } else r.Detail(true);
            if (m.normal != null) m.normal.srpScale = true;
            bool fades = UrpSurface.Read(r, true);
            r.Emission(fades, source.Keyword("_EMISSION"));
            m.lighting.receiveShadow = r.Number("_ReceiveShadows", 1f, LightingReceiveShadow, nameof(LightingBlock.receiveShadow)) != 0f ? 1f : 0f;

            r.ExpectKeyword("_ALPHATEST_ON", m.surface.cutoff != null, "_AlphaClip");
            r.ExpectKeyword("_SURFACE_TYPE_TRANSPARENT", !solid, "_Surface");
            r.ExpectKeyword("_NORMALMAP", m.normal?.first != null, "_BumpMap");
        }

        static void ReadCoat(UnityReader r)
        {
            var s = r.source;
            if (s.GetFloat("_ClearCoat", 0f) == 0f) return;
            float strength = r.Number("_ClearCoatMask", 0f, PbrClearCoat, nameof(ClearCoatBlock.strength)), smoothness = r.Number("_ClearCoatSmoothness", 1f, PbrClearCoat, nameof(ClearCoatBlock.smoothness));
            var map = r.MapOrNumber("_ClearCoatMap", TexRole.Data, PbrClearCoat, "map");
            if (strength > 0f) r.model.pbr.clearCoat = new ClearCoatBlock
            {
                strength = map != null ? ScalarInput.From(map, 0, strength) : ScalarInput.Const(strength), smoothness = map != null ? ScalarInput.From(map, 1, smoothness) : ScalarInput.Const(smoothness)
            };
        }

        /// <summary>Highlight = texture · _SpecColor, as wide as the alpha of that, or of the base color, says.</summary>
        static void ReadSimple(UnityReader r, bool solid)
        {
            var s = r.source; var m = r.model;
            bool inAlpha = solid && s.GetFloat("_SmoothnessSource", 0f) != 0f;
            m.baseColor.ignoreMapAlpha = inAlpha;
            if (s.GetFloat("_SpecularHighlights", 1f) == 0f) return;
            var map = r.MapOrNumber("_SpecGlossMap", TexRole.Color, BlinnPhong, nameof(BlinnPhongBlock.gloss));
            var color = s.GetColor("_SpecColor", ColorValue.Gray(Mathf.GammaToLinearSpace(0.5f)), out float smoothness);
            r.Note(BlinnPhong, nameof(BlinnPhongBlock.color), "_SpecColor");
            if (inAlpha) smoothness = m.baseColor.opacity;
            r.Note(BlinnPhong, nameof(BlinnPhongBlock.exponent), "_Smoothness", code: map != null || inAlpha && m.baseColor.map != null ? "exponentMap" : null);
            m.blinnPhong = new BlinnPhongBlock { color = color, exponent = Mathf.Pow(2f, 10f * smoothness + 1f) };
            // The model has one strength, not three.
            if (map != null) m.blinnPhong.gloss = new ScalarInput { tex = map, weights = new Vector4(0.2126729f, 0.7151522f, 0.0721750f, 0f) };
        }

        // ── Writing ──

        /// <summary>The family's row: Simple Lit for a plain highlight, Complex Lit for a clear coat. A shader that was chosen stays the one chosen; what it can't show is in the report.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            if (options.variant != null)
            {
                variant = options.variant;
                return Variant(variant)?.Load();
            }
            bool plainLight = model.pbr == null && (model.blinnPhong != null || model.lighting.model == LightingModel.Lambert);
            variant = plainLight ? SimpleLit : model.pbr?.clearCoat != null ? ComplexLit : Lit;
            // URP before 12 has no Complex Lit.
            var shader = Variant(variant).Load();
            if (shader != null || variant != ComplexLit) return shader;
            variant = Lit;
            return Variant(Lit).Load();
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            Blending.Settle(model);
            var mode = UnityWriter.ModeOf(model);
            var w = new UnityWriter(model, target, mode, options, result);
            bool solid = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout, simple = variant == SimpleLit, fades = UnityWriter.Fades(model);
            var plan = w.PlanBase(simple, false, false);
            if (mode == SurfaceMode.Multiply2x) plan.color *= 2f;
            bool smoothInAlpha = false;
            if (simple) w.WriteBlinnPhong(plan);
            else
            {
                bool specular = UnityWriter.NeedsSpecular(model);
                target.SetFloat("_WorkflowMode", specular ? 0f : 1f);
                smoothInAlpha = w.WriteShine(w.Shines(specular, plan), PbrNames.Urp, plan, solid);
                w.Detail(true);
                w.Height();
                w.Occlusion();
                if (variant == ComplexLit) w.ClearCoat(); else w.LostIf(model.pbr?.clearCoat != null, PbrClearCoat);
            }
            w.WriteBase(plan, "_BaseMap", "_BaseColor", smoothInAlpha);
            w.Normal(!simple);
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
                t.Material.globalIlluminationFlags = EmissionFlags(w.emitted, true);
                SetKeywords(t, variant, solid, w.emitted != null);
                Validate(t.Material);
                UrpSurface.Insist(model, t.Material);
            };
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => DarkEmission(dark, target, "_BaseMap", true);

        static void SetKeywords(IMaterialAccess t, string variant, bool solid, bool emission)
        {
            bool On(string property, float fallback = 0f) => t.GetFloat(property, fallback) != 0f;
            t.SetKeyword("_EMISSION", emission);
            t.SetKeyword("_NORMALMAP", HasTexture(t, "_BumpMap"));
            t.SetKeyword("_RECEIVE_SHADOWS_OFF", !On("_ReceiveShadows", 1f));
            if (variant == SimpleLit)
            {
                bool shines = On("_SpecularHighlights", 1f), map = HasTexture(t, "_SpecGlossMap");
                t.SetKeyword("_SPECGLOSSMAP", shines && map);
                t.SetKeyword("_SPECULAR_COLOR", shines && !map);
                t.SetKeyword("_GLOSSINESS_FROM_BASE_ALPHA", solid && On("_SmoothnessSource"));
                return;
            }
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
            if (variant != ComplexLit) return;
            bool coat = On("_ClearCoat"), coatMap = HasTexture(t, "_ClearCoatMap");
            t.SetKeyword("_CLEARCOAT", coat && !coatMap);
            t.SetKeyword("_CLEARCOATMAP", coat && coatMap);
        }

        // ── The file ──

        /// <summary>URP runs its validation over every new file once more, which takes back what the model wants otherwise. To be called after the file was saved; true = it has to be saved again.</summary>
        public static bool AfterSave(MaterialModel model, Material saved)
        {
            if (saved == null || !saved.HasProperty("_Surface") || !saved.HasProperty("_ZWrite")) return false;
            int queue = saved.renderQueue; float zWrite = saved.GetFloat("_ZWrite"); bool gi = saved.doubleSidedGI, shadow = saved.GetShaderPassEnabled("ShadowCaster");
            // The first value set after saving makes Unity validate, so the first round may be lost.
            UrpSurface.Insist(model, saved);
            UrpSurface.Insist(model, saved);
            bool changed = queue != saved.renderQueue || zWrite != saved.GetFloat("_ZWrite") || gi != saved.doubleSidedGI || shadow != saved.GetShaderPassEnabled("ShadowCaster");
            if (changed) EditorUtility.SetDirty(saved);
            return changed;
        }

        /// <summary>Marks a material file as made by the installed URP. Without the mark URP takes a file that was there before for an old one, and upgrades it on import: emission gets darker, Preserve Specular goes off (v1 §12.3).
        /// Needed where a file is written over, not for new ones. False = there is no URP, the shader is not one of its, or this version keeps the mark in another way.</summary>
        public static bool StampVersion(Material savedAsset)
        {
            string path = savedAsset == null || savedAsset.shader == null || !savedAsset.shader.name.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal) ? null : AssetDatabase.GetAssetPath(savedAsset);
            if (string.IsNullOrEmpty(path) || !AssetDatabase.IsMainAsset(savedAsset)) return false;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            var mark = Type.GetType("UnityEditor.Rendering.Universal.AssetVersion" + EditorAssembly); var version = mark?.GetField("version", any);
            var steps = Type.GetType("UnityEditor.Rendering.Universal.MaterialPostprocessor" + EditorAssembly)?.GetField("k_Upgraders", any)?.GetValue(null) as Array;
            if (version == null || steps == null || !typeof(ScriptableObject).IsAssignableFrom(mark)) return false;

            ScriptableObject own = null;
            foreach (var part in AssetDatabase.LoadAllAssetsAtPath(path)) if (part != null && mark.IsInstanceOfType(part)) own = (ScriptableObject)part;
            bool add = own == null;
            if (add)
            {
                own = ScriptableObject.CreateInstance(mark);
                own.hideFlags = HideFlags.HideInHierarchy | HideFlags.HideInInspector | HideFlags.NotEditable;
            }
            version.SetValue(own, steps.Length);
            if (add) AssetDatabase.AddObjectToAsset(own, savedAsset);
            EditorUtility.SetDirty(own);
            EditorUtility.SetDirty(savedAsset);
            return true;
        }
    }

    internal sealed partial class UnityWriter
    {
        /// <summary>Simple Lit: highlight = texture · color, and one width for all of it.</summary>
        public void WriteBlinnPhong(BasePlan plan)
        {
            var b = model.blinnPhong; var pbr = model.pbr;
            float exponent = b?.exponent ?? 2f; var color = b?.color ?? ColorValue.Black; var gloss = b == null ? null : Live(b.gloss);
            if (pbr != null)
            {
                // The other way round from FromBlinnPhong.
                float rough = Mathf.Max(1f - Middle(Live(pbr.smoothness)), 0.05f), m = pbr.workflow == PbrWorkflow.Metallic && pbr.metallic.IsConstant ? pbr.metallic.Constant : 0f;
                exponent = 2f / Mathf.Pow(rough, 4f) - 2f;
                var f0 = pbr.workflow == PbrWorkflow.Specular ? pbr.specular : ColorValue.Lerp(ColorValue.Gray(pbr.reflectance), plan.color, m);
                color = f0 * ((exponent + 2f) / 8f);
                color = new ColorValue(Mathf.Min(color.r, 1f), Mathf.Min(color.g, 1f), Mathf.Min(color.b, 1f));
                if (pbr.workflow == PbrWorkflow.Metallic) { plan.color *= 1f - m; Near(PbrMetallic, nameof(PbrBlock.metallic), "_SpecColor", "simpleLight"); }
                else Near(PbrSpecularWorkflow, nameof(PbrBlock.specular), "_SpecColor", "simpleLight");
                Near(PbrSmoothness, nameof(PbrBlock.smoothness), "_Smoothness", "simpleLight");
                LostIf(pbr.environment > 0f, PbrEnvironment);
                LoseShine(pbr, true);
                if (pbr.highlight <= 0f) color = ColorValue.Black;
            }
            LostIf(model.height != null, ModelField.Height);
            LostIf(model.occlusion != null, ModelField.Occlusion);
            LostIf(model.normal?.second != null, NormalSecond);
            // URP keeps it in the alpha of the color too, and that one counts.
            float smoothness = Mathf.Clamp01((Mathf.Log(Mathf.Max(exponent, 2f), 2f) - 1f) / 10f);
            target.SetFloat("_Smoothness", smoothness);
            target.SetFloat("_SmoothnessSource", 0f);
            target.SetFloat("_SpecularHighlights", color.IsBlack ? 0f : 1f);
            target.SetColor("_SpecColor", color, smoothness);
            if (b == null) return;
            if (exponent < 2f || exponent > 2048f) Near(BlinnPhong, nameof(BlinnPhongBlock.exponent), "_Smoothness", "clamped"); else Kept(BlinnPhong, nameof(BlinnPhongBlock.exponent), "_Smoothness");
            Kept(BlinnPhong, nameof(BlinnPhongBlock.color), "_SpecColor");
            if (gloss.IsConstant) { if (gloss.Constant != 1f) target.SetColor("_SpecColor", color * gloss.Constant, smoothness); return; }
            if (!OnUv0(gloss) || !_options.CanBake(BakeKinds.Masks))
            {
                target.SetColor("_SpecColor", color * Middle(gloss), smoothness);
                if (OnUv0(gloss)) Off(BakeKinds.Masks, BlinnPhong, nameof(BlinnPhongBlock.gloss), "_SpecColor", grade: Grade.Approx); else Near(BlinnPhong, nameof(BlinnPhongBlock.gloss), "_SpecColor", "uvSet");
                return;
            }
            target.SetColor("_SpecColor", color * Middle(gloss), smoothness);
            Bake(BakeJobs.Pack(gloss, gloss, gloss, null, uv, _uvMatrix, OutKind.ColorAlpha), "_SpecGlossMap", BakeKinds.Masks, BlinnPhong, ColorWriteMask.All, (t, h) =>
            {
                if (h.Error != null) return;
                t.SetBaked("_SpecGlossMap", Baked(h));
                t.SetColor("_SpecColor", h.IsConstant ? color * h.Constant.x : color, smoothness);
            });
        }

        /// <summary>Strength in R and smoothness in G of one texture, each with a multiplier.</summary>
        public void ClearCoat()
        {
            var coat = model.pbr?.clearCoat;
            if (coat == null) return;
            var strength = Live(coat.strength); var smooth = Live(coat.smoothness);
            if (!OnUv0(strength) || !OnUv0(smooth)) { Near(PbrClearCoat, null, null, "uvSet"); strength = ScalarInput.Const(Middle(strength)); smooth = ScalarInput.Const(Middle(smooth)); }
            float k = Pull(ref strength), s = Pull(ref smooth);
            target.SetFloat("_ClearCoat", 1f);
            target.SetFloat("_ClearCoatMask", k * Middle(strength));
            target.SetFloat("_ClearCoatSmoothness", s * Middle(smooth));
            Kept(PbrClearCoat, nameof(ClearCoatBlock.strength), "_ClearCoatMask");
            Kept(PbrClearCoat, nameof(ClearCoatBlock.smoothness), "_ClearCoatSmoothness");
            if (strength == null && smooth == null) return;
            if (ReadsHere(strength, 0) && ReadsHere(smooth, 1) && strength.tex.texture == smooth.tex.texture)
            {
                target.SetTexture("_ClearCoatMap", strength.tex); target.SetFloat("_ClearCoatMask", k); target.SetFloat("_ClearCoatSmoothness", s);
                Kept(PbrClearCoat, "map", "_ClearCoatMap");
            }
            else if (!_options.CanBake(BakeKinds.Masks)) Off(BakeKinds.Masks, PbrClearCoat, "map", grade: Grade.Approx);
            else Bake(BakeJobs.Pack(strength, smooth, null, null, uv, _uvMatrix), "_ClearCoatMap", BakeKinds.Masks, PbrClearCoat, Only(0) | Only(1), (t, h) =>
            {
                if (h.Error != null) return;
                t.SetBaked("_ClearCoatMap", Baked(h));
                t.SetFloat("_ClearCoatMask", h.IsConstant ? k * h.Constant.x : k);
                t.SetFloat("_ClearCoatSmoothness", h.IsConstant ? s * h.Constant.y : s);
            });
        }
    }
}
