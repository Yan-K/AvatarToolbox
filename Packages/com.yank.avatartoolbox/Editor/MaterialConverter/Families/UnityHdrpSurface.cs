using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>What HDRP's Lit and Unlit share: blending, depth, sides, the queue, emission, and HDRP's own functions.
    /// HDRP is only known by names and reflection: without it installed none of this is called, and nothing here fails.</summary>
    internal static class HdrpSurface
    {
        const string Runtime = ", Unity.RenderPipelines.HighDefinition.Runtime", Editor = ", Unity.RenderPipelines.HighDefinition.Editor";
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        const int Alpha = 0, Additive = 1, Premultiply = 4;            // BlendingMode
        const int Mirror = 1, NoFlip = 2;                              // DoubleSidedNormalMode; 0 = Flip
        const int Priorities = 50;                                     // what HDRP's inspector allows around the middle of a range

        static readonly MethodInfo s_validate = Type.GetType("UnityEngine.Rendering.HighDefinition.HDMaterial" + Runtime)?
            .GetMethod("ValidateMaterial", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Material) }, null);

        /// <summary>The middles of HDRP's transparent queues (HDRenderQueue): before refraction, normal, low resolution, after post-processing. Each reaches 100 to both sides.</summary>
        static readonly int[] s_ranges = { 2750, 3000, 3400, 3700 };

        public static Vector4 OneHot(int set) { var v = Vector4.zero; v[Mathf.Clamp(set, 0, 3)] = 1f; return v; }

        // ── Reading ──

        /// <summary>Returns whether highlights fade out together with the color. Emission always does: HDRP adds it to the diffuse light.</summary>
        /// <param name="lit">HDRP Lit, with its own switches for normals on back faces, depth prepass and shadow cutoff.</param>
        public static bool Read(UnityReader r, bool lit)
        {
            var s = r.source; var surface = r.model.surface;
            bool transparent = s.GetFloat("_SurfaceType", 0f) != 0f, clips = s.GetFloat("_AlphaCutoffEnable", 0f) != 0f;
            int blend = s.GetInt("_BlendMode", Alpha);
            surface.mode = !transparent ? clips ? SurfaceMode.Cutout : SurfaceMode.Opaque
                : blend == Additive ? SurfaceMode.Additive : blend == Premultiply ? SurfaceMode.PremultipliedTexture : SurfaceMode.Transparent;
            surface.srcColor = (BlendMode)s.GetInt("_SrcBlend", 1); surface.dstColor = (BlendMode)s.GetInt("_DstBlend", 0);
            surface.srcAlpha = (BlendMode)s.GetInt("_AlphaSrcBlend", 1); surface.dstAlpha = (BlendMode)s.GetInt("_AlphaDstBlend", 0);
            // The shader multiplies the color by alpha for Alpha and Additive.
            Blending.Mark(surface, true);
            if (transparent) r.Note(FieldOf(surface.mode), nameof(SurfaceBlock.mode), "_SurfaceType");
            if (clips)
            {
                surface.cutoff = r.Number("_AlphaCutoff", 0.5f, SurfaceCutout, nameof(SurfaceBlock.cutoff));
                if (lit && s.GetFloat("_UseShadowThreshold", 0f) != 0f) surface.shadowCutoff = r.Number("_AlphaCutoffShadow", 0.5f, SurfaceCutout, nameof(SurfaceBlock.shadowCutoff));
            }
            surface.zWrite = !transparent || s.GetFloat("_TransparentZWrite", 0f) != 0f;
            if (transparent && surface.zWrite == true) r.Note(SurfaceTransparent, nameof(SurfaceBlock.zWrite), "_TransparentZWrite");
            if (transparent)
            {
                var test = (CompareFunction)s.GetInt("_ZTestTransparent", (int)CompareFunction.LessEqual);
                surface.zTest = test == CompareFunction.Disabled ? CompareFunction.LessEqual : test;
                surface.fog = s.GetFloat("_EnableFogOnTransparent", 0f) != 0f;
                if (lit) surface.depthPrepass = r.Number("_TransparentDepthPrepassEnable", 0f, SurfaceTransparent, nameof(SurfaceBlock.depthPrepass)) != 0f;
                if (lit && s.GetFloat("_TransparentBackfaceEnable", 0f) != 0f) r.model.extra.unsupported.Add(new FeatureNote { id = "twoPass", property = "_TransparentBackfaceEnable" });
            }

            bool twoSided = s.GetFloat("_DoubleSidedEnable", 0f) != 0f;
            surface.cull = twoSided ? CullMode.Off : (CullMode)s.GetInt(transparent ? "_TransparentCullMode" : "_OpaqueCullMode", (int)CullMode.Back);
            if (surface.cull != CullMode.Back) r.Note(SurfaceCull, nameof(SurfaceBlock.cull), twoSided ? "_DoubleSidedEnable" : transparent ? "_TransparentCullMode" : "_OpaqueCullMode");
            // Flip and Mirror both turn the normal around on back faces; they only differ in what a normal map does there.
            if (lit) surface.flipBackNormal = s.GetInt("_DoubleSidedNormalMode", Mirror) != NoFlip;
            if (lit && twoSided) r.Note(SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_DoubleSidedNormalMode");
            surface.castShadow = s.PassEnabled("ShadowCaster");
            surface.alphaToMaskUnset = !s.Has("_AlphaToMask");

            int queue = s.RenderQueue;
            if (transparent) r.Queue(queue < 0 ? 0 : queue - 3000, "_TransparentSortPriority");
            else r.Queue(queue < 0 ? 0 : queue - OpaqueQueue(clips, lit && s.GetFloat("_SupportDecals", 1f) != 0f));

            bool keep = lit && s.GetFloat("_EnableBlendModePreserveSpecularLighting", 1f) != 0f;
            bool fades = !(transparent && keep && (blend == Alpha || blend == Additive));
            if (r.model.pbr != null) r.model.pbr.fadeWithAlpha = fades;
            return fades;
        }

        /// <param name="lit">Lit: the texture has its own UV set or the mapping of the base, and the base color tints it. Unlit: an ST on the first UV set.</param>
        /// <param name="set">The UV set of the base.</param>
        public static void ReadEmission(UnityReader r, bool lit, UvSource set)
        {
            var s = r.source;
            var color = s.GetColor("_EmissiveColor", ColorValue.Black, out _);
            if (color.IsBlack) r.Dark(null, "_EmissiveColor", Add); else Add();

            void Add()
            {
                int i = r.model.emissions.Count;
                r.Note(ModelField.Emission, nameof(EmissionBlock.color), "_EmissiveColor", i);
                TexInput map;
                int uv = lit ? s.GetInt("_UVEmissive", 0) : 0;
                if (uv == 6) { map = s.GetTexture("_EmissiveColorMap", TexRole.Color, UvBase.Main, false); if (map != null) map.uv = set; }
                else
                {
                    map = s.GetTexture("_EmissiveColorMap", TexRole.Color, UvBase.Raw);
                    if (map != null) map.uv = uv <= 3 ? (UvSource)uv : UvSource.World;
                    if (map != null && !map.transform.IsIdentity) r.Note(EmissionOwnUv, nameof(TexInput.transform), "_EmissiveColorMap_ST", i);
                    if (map != null && uv != 0) r.Note(TexUvSet, null, "_UVEmissive", i);
                }
                if (map != null) r.Note(ModelField.Emission, nameof(EmissionBlock.map), "_EmissiveColorMap", i);
                float tint = lit ? s.GetFloat("_AlbedoAffectEmissive", 0f) : 0f;
                if (tint != 0f) r.Note(ModelField.Emission, nameof(EmissionBlock.albedoTint), "_AlbedoAffectEmissive", i);
                // 1 = physical light, which the camera's exposure darkens; 0 = as bright on screen as the color says, as everywhere else.
                if (s.GetFloat("_EmissiveExposureWeight", 1f) != 0f) r.Note(ModelField.Emission, nameof(EmissionBlock.strength), "_EmissiveExposureWeight", i, "hdrpExposure");
                r.model.emissions.Add(new EmissionBlock { color = color, map = map, albedoTint = tint, fadeWithAlpha = true, gi = s.GlobalIllumination });
            }
        }

        /// <summary>Lit: alpha = lerp(min, max, map.a · color.a). Unlit: lerp(min, max, map.a) · color.a.</summary>
        public static void ReadRemap(UnityReader r, string suffix, bool lit)
        {
            float min = r.source.GetFloat("_AlphaRemapMin" + suffix, 0f), max = r.source.GetFloat("_AlphaRemapMax" + suffix, 1f);
            if (min == 0f && max == 1f) return;
            r.model.alpha = new AlphaBlock { scale = max - min, offset = lit ? min : min * r.model.baseColor.opacity };
            r.Note(AlphaMask, nameof(AlphaBlock.scale), "_AlphaRemapMax" + suffix);
            if (min != 0f) r.Note(AlphaMask, nameof(AlphaBlock.offset), "_AlphaRemapMin" + suffix);
        }

        static ModelField FieldOf(SurfaceMode mode) => mode == SurfaceMode.PremultipliedTexture ? SurfacePremultipliedTexture
            : mode == SurfaceMode.Additive || mode == SurfaceMode.SoftAdditive ? SurfaceAdditive : mode == SurfaceMode.Multiply || mode == SurfaceMode.Multiply2x ? SurfaceMultiply : SurfaceTransparent;

        static int OpaqueQueue(bool clips, bool decals) => clips ? decals ? 2475 : 2450 : decals ? 2225 : 2000;

        static int OpaqueQueue(Material m) => OpaqueQueue(m.HasProperty("_AlphaCutoffEnable") && m.GetFloat("_AlphaCutoffEnable") != 0f, m.HasProperty("_SupportDecals") && m.GetFloat("_SupportDecals") != 0f);

        // ── Writing ──

        /// <summary>What HDRP has for the mode of the model: no multiplying, and only one kind of adding.</summary>
        public static SurfaceMode ModeIn(SurfaceMode mode) => mode == SurfaceMode.SoftAdditive ? SurfaceMode.Additive
            : mode == SurfaceMode.Multiply || mode == SurfaceMode.Multiply2x || mode == SurfaceMode.Custom ? SurfaceMode.Transparent : mode;

        /// <summary>A last scale and offset of alpha goes into HDRP's remap, which the base texture then keeps. Null = there is none, or it does not fit; PlanBase then takes it.</summary>
        public static Vector2? TakeRemap(MaterialModel model, bool lit)
        {
            var a = model.alpha;
            if (a == null || a.mask != null || a.fresnel != null) return null;
            float o = model.baseColor.opacity, min = a.offset, max = a.scale + a.offset;
            if (!lit) { if (o <= 0f) return null; min = a.offset / o; max = a.scale + min; }
            if (min < 0f || min > 1f || max < 0f || max > 1f) return null;
            model.alpha = null;
            return new Vector2(min, max);
        }

        /// <param name="lit">HDRP Lit, with normals on back faces, depth prepass, shadow cutoff and highlights that may stay.</param>
        public static void Write(UnityWriter w, bool lit)
        {
            var t = w.target; var s = w.model.surface; var mode = w.mode;
            bool solid = mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout;
            t.SetFloat("_SurfaceType", solid ? 0f : 1f);
            t.SetFloat("_BlendMode", mode == SurfaceMode.PremultipliedTexture ? Premultiply : mode == SurfaceMode.Additive ? Additive : Alpha);
            switch (s.mode)
            {
                case SurfaceMode.SoftAdditive: w.Near(SurfaceAdditive, nameof(SurfaceBlock.mode), "_BlendMode", "blendClose"); break;
                case SurfaceMode.Multiply: case SurfaceMode.Multiply2x: w.Lost(SurfaceMultiply, nameof(SurfaceBlock.mode)); break;
                case SurfaceMode.Custom: w.Near(SurfaceTransparent, nameof(SurfaceBlock.mode), "_BlendMode", "blendClose"); break;
                default:
                    if (solid) break;
                    if (Blending.IgnoresAlpha(s) && Blending.AlphaVaries(w.model)) w.Near(FieldOf(mode), nameof(SurfaceBlock.mode), "_SurfaceType", "blendClose");
                    else w.Kept(FieldOf(mode), nameof(SurfaceBlock.mode), "_SurfaceType");
                    break;
            }

            var clip = s.cutoff ?? (mode == SurfaceMode.Cutout ? 0.5f : (float?)null);
            t.SetFloat("_AlphaCutoffEnable", clip != null ? 1f : 0f);
            if (clip is float cutoff)
            {
                t.SetFloat("_AlphaCutoff", cutoff);
                w.Kept(SurfaceCutout, nameof(SurfaceBlock.cutoff), "_AlphaCutoff");
                if (s.shadowCutoff is float shadow && shadow != cutoff)
                {
                    if (lit) { t.SetFloat("_UseShadowThreshold", 1f); t.SetFloat("_AlphaCutoffShadow", shadow); w.Kept(SurfaceCutout, nameof(SurfaceBlock.shadowCutoff), "_AlphaCutoffShadow"); }
                    else w.Lost(SurfaceCutout, nameof(SurfaceBlock.shadowCutoff));
                }
            }
            if (lit) t.SetFloat("_EnableBlendModePreserveSpecularLighting", solid || !UnityWriter.Fades(w.model) ? 1f : 0f);
            if (lit && !solid && w.model.pbr != null) w.Kept(PbrFadeSplit, nameof(PbrBlock.fadeWithAlpha), "_EnableBlendModePreserveSpecularLighting");

            // Depth: always written when opaque.
            bool zWrite = s.zWrite ?? solid;
            if (!solid) { t.SetFloat("_TransparentZWrite", zWrite ? 1f : 0f); if (zWrite) w.Kept(SurfaceTransparent, nameof(SurfaceBlock.zWrite), "_TransparentZWrite"); }
            else w.LostIf(!zWrite, ModelField.None, nameof(SurfaceBlock.zWrite));
            if (!solid && s.zTest != CompareFunction.LessEqual) { t.SetFloat("_ZTestTransparent", (float)s.zTest); w.Kept(ModelField.None, nameof(SurfaceBlock.zTest), "_ZTestTransparent"); }
            else w.LostIf(s.zTest != CompareFunction.LessEqual, ModelField.None, nameof(SurfaceBlock.zTest));
            if (lit && !solid) { t.SetFloat("_TransparentDepthPrepassEnable", s.depthPrepass ? 1f : 0f); if (s.depthPrepass) w.Kept(SurfaceTransparent, nameof(SurfaceBlock.depthPrepass), "_TransparentDepthPrepassEnable"); }
            else w.LostIf(s.depthPrepass, SurfaceTransparent, nameof(SurfaceBlock.depthPrepass));
            if (!solid) { t.SetFloat("_EnableFogOnTransparent", s.fog ? 1f : 0f); if (!s.fog) w.Kept(ModelField.None, nameof(SurfaceBlock.fog), "_EnableFogOnTransparent"); }
            else w.LostIf(!s.fog, ModelField.None, nameof(SurfaceBlock.fog));

            // Sides
            bool twoSided = s.cull == CullMode.Off;
            t.SetFloat("_DoubleSidedEnable", twoSided ? 1f : 0f);
            if (!twoSided) t.SetFloat(solid ? "_OpaqueCullMode" : "_TransparentCullMode", (float)s.cull);
            if (s.cull != CullMode.Back) w.Kept(SurfaceCull, nameof(SurfaceBlock.cull), twoSided ? "_DoubleSidedEnable" : solid ? "_OpaqueCullMode" : "_TransparentCullMode");
            if (lit) { t.SetFloat("_DoubleSidedNormalMode", s.flipBackNormal ? Mirror : NoFlip); if (twoSided) w.Kept(SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_DoubleSidedNormalMode"); }
            // Auto follows the sides; the flag itself is set by HDRP's validation from this.
            t.SetFloat("_DoubleSidedGIMode", s.doubleSidedGI == twoSided ? 0f : s.doubleSidedGI ? 1f : 2f);

            w.LostIf(s.alphaToMask, SurfaceCutout, nameof(SurfaceBlock.alphaToMask));
            w.LostIf(s.stencil != null && !s.stencil.IsDefault, SurfaceStencil);
            w.LostIf(s.dither, SurfaceDither);
            w.LostIf(s.backFace != null && s.cull != CullMode.Back, SurfaceBackFace);
            w.LostIf(s.offsetFactor != 0f || s.offsetUnits != 0f, ModelField.None, nameof(SurfaceBlock.offsetUnits));
            w.LostIf(s.colorMask != ColorWriteMask.All, ModelField.None, nameof(SurfaceBlock.colorMask));
            w.LoseCasterBias();

            // The queue: transparent ones go by a range and a priority in it; opaque ones only by the type, which HDRP's inspector sets again on every edit.
            if (s.queueOffset == 0) return;
            if (!solid)
            {
                var (middle, priority) = TransparentQueue(s.queueOffset);
                int kept = Mathf.Clamp(priority, -Priorities, Priorities);
                t.SetFloat("_TransparentSortPriority", kept);
                if (kept == priority && middle + priority == 3000 + s.queueOffset) w.Kept(SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_TransparentSortPriority");
                else w.Near(SurfaceQueue, nameof(SurfaceBlock.queueOffset), "_TransparentSortPriority", "clamped");
            }
            else w.Near(SurfaceQueue, nameof(SurfaceBlock.queueOffset), null, "inspectorResets");
        }

        /// <summary>The transparent range the model's queue falls in, and its place there; outside of all of them the normal one.</summary>
        static (int middle, int priority) TransparentQueue(int offset)
        {
            int queue = 3000 + offset;
            foreach (int middle in s_ranges) if (Mathf.Abs(queue - middle) <= 100) return (middle, queue - middle);
            return (3000, offset);
        }

        /// <summary>What HDRP's inspector works out and its validation does not: the UV masks, the tiling for parallax, the size of its primitive. Then a queue of the right type: the validation keeps the type and works out the rest.</summary>
        public static void Derive(IMaterialAccess t, MaterialModel model, bool lit)
        {
            if (lit)
            {
                t.GetTiling("_BaseColorMap", out var tiling, out _);
                float sum = Mathf.Abs(tiling.x) + Mathf.Abs(tiling.y);
                t.SetFloat("_InvTilingScale", sum > 0f ? 2f / sum : 1f);
                t.SetVector("_UVMappingMask", OneHot(0));
                float length = t.GetFloat("_PPDPrimitiveLength", 1f), width = t.GetFloat("_PPDPrimitiveWidth", 1f);
                t.SetVector("_InvPrimScale", new Vector4(length > 0f ? 1f / length : 1f, width > 0f ? 1f / width : 1f, 0f, 0f));
            }
            bool solid = t.GetFloat("_SurfaceType", 0f) == 0f;
            t.SetQueue(solid ? 2000 : TransparentQueue(model.surface.queueOffset).middle);
        }

        /// <summary>HDRP's own function for keywords, passes, blending and the queue, as after every edit in its inspector.</summary>
        public static void Validate(Material material)
        {
            try { s_validate?.Invoke(null, new object[] { material }); }
            catch (TargetInvocationException) { }
        }

        /// <summary>What the model wants otherwise than HDRP's validation has it.</summary>
        public static void Insist(MaterialModel model, Material m)
        {
            var s = model.surface;
            if (m.HasProperty("_SurfaceType") && m.GetFloat("_SurfaceType") == 0f && s.queueOffset != 0) m.renderQueue = Mathf.Clamp(OpaqueQueue(m) + s.queueOffset, 1001, 2500);
            m.SetShaderPassEnabled("ShadowCaster", s.castShadow);
        }

        // ── The file ──

        /// <summary>The import of a new file validates it once more, which takes back the queue of an opaque one. To be called after the file was saved; true = it has to be saved again.</summary>
        public static bool AfterSave(MaterialModel model, Material saved)
        {
            if (saved == null || !saved.HasProperty("_SurfaceType")) return false;
            int queue = saved.renderQueue; bool shadow = saved.GetShaderPassEnabled("ShadowCaster");
            // The first value set after saving makes Unity validate, so the first round may be lost.
            Insist(model, saved);
            Insist(model, saved);
            bool changed = queue != saved.renderQueue || shadow != saved.GetShaderPassEnabled("ShadowCaster");
            if (changed) EditorUtility.SetDirty(saved);
            return changed;
        }

        /// <summary>Marks a material file as made by the installed HDRP. Without the mark HDRP takes a file that was there before for an old one and runs every upgrade on its import (q2 §9).
        /// Needed where a file is written over, not for new ones. False = there is no HDRP, or the shader is not one of its.</summary>
        public static bool StampVersion(Material savedAsset)
        {
            var shader = savedAsset == null ? null : savedAsset.shader;
            string path = shader == null || shader.FindSubshaderTagValue(0, new ShaderTagId("RenderPipeline")).name != "HDRenderPipeline" ? null : AssetDatabase.GetAssetPath(savedAsset);
            if (string.IsNullOrEmpty(path) || !AssetDatabase.IsMainAsset(savedAsset)) return false;
            var mark = Type.GetType("UnityEditor.Rendering.HighDefinition.AssetVersion" + Editor); var version = mark?.GetField("version", Any);
            var steps = Type.GetType("UnityEditor.Rendering.HighDefinition.MaterialPostprocessor" + Editor)?.GetField("k_Migrations", Any)?.GetValue(null) as Array;
            if (version == null || steps == null || !typeof(ScriptableObject).IsAssignableFrom(mark)) return false;

            ScriptableObject own = null;
            foreach (var part in AssetDatabase.LoadAllAssetsAtPath(path)) if (part != null && part.GetType() == mark) own = (ScriptableObject)part;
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
}
