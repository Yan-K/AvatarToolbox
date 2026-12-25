using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>What a PotaToon shader is: General and Face share PotaToon/Toon, Simple is its performance mode, and Eye, Gem and Fur each have their own.</summary>
    internal enum PotaKind { Toon, Simple, Eye, Gem, Fur }

    /// <summary>PotaToon (URP only). Only names, GUIDs and the formulas of its shaders are used, never its assemblies (q8).
    /// Its own inspector sets render state, keywords and passes; that is done here the same way (q8 §B2), as those functions are internal.</summary>
    internal sealed class PotaToon : ShaderFamily
    {
        public const string General = "toon", Face = "face", Simple = "simple", Eye = "eye", Gem = "gem", Fur = "fur";
        public const string KeyToon = "potatoon", KeySimple = "potatoon.simple", KeyEye = "potatoon.eye", KeyGem = "potatoon.gem", KeyFur = "potatoon.fur";
        const string ToonGuid = "cc5c1aecf31d1844db2e888dbfff02a9";
        const PipelineMask U = PipelineMask.Urp;

        static VariantInfo V(string id, string name, string guid, string shader, string compat, bool main = false) => new VariantInfo
        {
            id = id, displayName = name, shaderGuid = guid, shaderName = shader, pipelines = U, compatKey = compat, isMain = main
        };

        // General and Face are one shader; _ToonType tells them apart.
        static readonly VariantInfo[] s_variants =
        {
            V(General, "General", ToonGuid, "PotaToon/Toon", KeyToon, true),
            V(Face, "Face", ToonGuid, "PotaToon/Toon", KeyToon),
            V(Simple, "Simple", "c99244a4f1ef447ba4e5dd695e5d68da", "PotaToon/SimpleToon", KeySimple),
            V(Eye, "Eye", "cf585d0d717caed4fabcb3c580b2c2b8", "PotaToon/Eye", KeyEye),
            V(Gem, "Gem", "e811219858b10de4e8fec78ca91fc944", "PotaToon/Gem", KeyGem),
            V(Fur, "Fur", "ae325356cace0d342a7a8ec5acde9a98", "PotaToon/Fur", KeyFur)
        };

        static readonly HashSet<string> s_hdr = new HashSet<string>(new[]
        {
            "_BaseColor", "_MidColor", "_SpecularColor", "_RimColor", "_ScreenRimTint", "_EmissionColor", "_GlitterColor", "_HiLightColor", "_AbsorptionColor", "_ParticleColor", "_FurTipColor"
        }.Concat(Enumerable.Range(1, 8).Select(MatcapName)));

        /// <summary>_MatCapColor, _MatCapColor2 … _MatCapColor8.</summary>
        static string MatcapName(int layer) => layer == 1 ? "_MatCapColor" : "_MatCapColor" + layer;

        public override string Id => "potatoon";
        public override string DisplayName => "PotaToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 40;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_ToonType", "_PotaToonShaderMode" };

        // Its post effects and hidden passes share the prefix; only the two properties tell a material shader.
        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            mark("_ToonType") != null && mark("_PotaToonShaderMode") != null
                ? new VariantInfo { displayName = shader.StartsWith("PotaToon/", StringComparison.Ordinal) ? shader.Substring(9) : shader, pipelines = U } : null;

        /// <summary>A Face material is the Toon shader with _ToonType 1.</summary>
        public override DetectResult Detect(IMaterialAccess source)
        {
            var found = base.Detect(source);
            if (found != null && found.variant == General && source.GetInt("_ToonType", 0) == 1) found.variant = Face;
            return found;
        }

        public override ShaderPropertyFlags SavedFlags(string property) => s_hdr.Contains(property) ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        /// <summary>Of a variant of the table; of any other shader by its properties.</summary>
        public PotaKind KindOf(string variant, IMaterialAccess shader = null)
        {
            switch (Variant(variant)?.compatKey)
            {
                case KeyToon: return PotaKind.Toon;
                case KeySimple: return PotaKind.Simple;
                case KeyEye: return PotaKind.Eye;
                case KeyGem: return PotaKind.Gem;
                case KeyFur: return PotaKind.Fur;
            }
            if (shader == null) return PotaKind.Toon;
            if (shader.Has("_FurLength")) return PotaKind.Fur;
            if (shader.GetInt("_PotaToonShaderMode", 0) == 1) return PotaKind.Simple;
            int type = shader.GetInt("_ToonType", 0);
            return type == 2 ? PotaKind.Eye : type == 3 ? PotaKind.Gem : PotaKind.Toon;
        }

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var kind = KindOf(detected.variant ?? result.model.source.variant, source);
            new PotaToonReader(source, result, kind).Read();
        }

        /// <summary>The variant the user chose. Without a choice (§A1): the source's own variant when it is PotaToon; Gem for gems, Fur for fur, Simple for unlit, otherwise General.
        /// Eye and Face are never guessed: a wrong guess costs too much.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            if (asked != null && asked.canWrite && asked.Load() is Shader chosen) { variant = asked.id; return chosen; }
            foreach (string id in new[] { Auto(model), General })
            {
                var shader = Variant(id)?.Load();
                if (shader != null) { variant = id; return shader; }
            }
            variant = null;
            return null;
        }

        public string Auto(MaterialModel model)
        {
            string own = model.source.familyId == Id ? model.source.variant : null;
            if (own != null && s_variants.Any(v => v.id == own)) return own;
            if (model.gem != null) return Gem;
            if (model.fur != null) return Fur;
            return model.lighting.model == LightingModel.Unlit ? Simple : General;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) =>
            new PotaToonWriter(model, target, KindOf(variant), variant == Face, options, result).Write();

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) =>
            new PotaToonWriter(new MaterialModel { mainUv = LilUv.Of(target, "_MainTex") }, target, KindOf(variant), variant == Face, new WriteOptions { allowBake = false }, new WriteResult()).DarkEmission(dark);

        /// <summary>Same shader: the values go over as they are, then render state, keywords and passes are set from them, as the inspector would. General and Face only go over to themselves.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            var kind = KindOf(variant);
            if (kind == PotaKind.Toon && (native.props.FirstOrDefault(p => p.name == "_ToonType")?.value.x == 1f) != (variant == Face)) return false;
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            int queue = native.renderQueue;
            result.finish = t => PotaToonState.Apply(t, kind, queue);
            return true;
        }

        public override void AfterAssign(IReadOnlyList<Renderer> renderers, WriteOptions options)
        {
            if (options.Toggle(ConverterSettings.PotaComponentToggle)) PotaToonScene.AddCharacter(renderers);
        }

        public override TargetCaps Caps(string variant)
        {
            var kind = KindOf(variant ?? General);
            var caps = new TargetCaps { layers = 0, matcaps = 8, rims = 1, emissions = 1, shadeSteps = 1 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            void Drop(params ModelField[] fields) { foreach (var f in fields) caps.fields.Remove(f); }
            Add(WriteCap.Exact, MainUvTiling, TexOwnTiling, TexUvSet, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceQueue,
                BaseMap, BaseColor, BaseVertexColor, AlphaMask, NormalMap, LightingLambert, LightingReceiveShadow,
                ShadeStep1, ShadeColorAlbedo, ShadeColorMap, ShadeStrengthMask, ShadeSdf, ModelField.Matcap, MatcapBlend, MatcapAfter, MatcapUnlit, MatcapMask, RimMask,
                ModelField.Emission, EmissionMask, ModelField.Outline, OutlineMask, OutlineAlbedoTint, OutlineUnlit);
            Add(WriteCap.Approx, SurfaceStencil, BaseAdjust, LightingUnlit,
                ShadeStep2, ShadeStep3, ShadeBorderTint, ShadeBorderMap, ShadeRamp, ToonSpec, HairSpec, MatcapBefore, ModelField.Rim, RimEdge, RimShade,
                OutlineMap, OutlineDepthOffset, ModelField.Glitter, ModelField.Refraction);
            Add(WriteCap.Bake, Layers, LayerBlend, LayerDecal, NormalSecond, DetailAlbedo, EmissionOwnUv);
            switch (kind)
            {
                case PotaKind.Simple:
                    // Performance mode: one UV set, two MatCaps, no face or hair shadow, no glitter, no refraction (q8 §B7).
                    caps.matcaps = 2;
                    Add(WriteCap.Exact, LightingUnlit, EmissionOwnUv);
                    Add(WriteCap.Approx, ShadeSdf, ShadeStrengthMask, EmissionMask);
                    Drop(TexUvSet, ModelField.Glitter, ModelField.Refraction, HairSpec);
                    break;
                case PotaKind.Eye:
                    caps.matcaps = caps.rims = caps.emissions = caps.shadeSteps = 0;
                    Drop(NormalMap, NormalSecond, LightingLambert, LightingReceiveShadow, ShadeStep1, ShadeStep2, ShadeStep3, ShadeColorAlbedo, ShadeColorMap, ShadeStrengthMask, ShadeSdf, ShadeBorderTint, ShadeBorderMap, ShadeRamp,
                        ToonSpec, HairSpec, ModelField.Matcap, MatcapBlend, MatcapAfter, MatcapUnlit, MatcapMask, MatcapBefore, ModelField.Rim, RimEdge, RimMask, RimShade,
                        ModelField.Emission, EmissionMask, EmissionOwnUv, ModelField.Outline, OutlineMask, OutlineAlbedoTint, OutlineUnlit, OutlineMap, OutlineDepthOffset,
                        ModelField.Glitter, ModelField.Refraction, BaseVertexColor);
                    Add(WriteCap.Approx, LightingUnlit);
                    break;
                case PotaKind.Gem:
                    caps.matcaps = 4; caps.emissions = 0; caps.shadeSteps = 0;
                    Drop(ShadeStep1, ShadeStep2, ShadeStep3, ShadeColorAlbedo, ShadeColorMap, ShadeStrengthMask, ShadeSdf, ShadeBorderTint, ShadeBorderMap, ShadeRamp, ToonSpec, HairSpec,
                        ModelField.Emission, EmissionMask, EmissionOwnUv, ModelField.Outline, OutlineMask, OutlineAlbedoTint, OutlineUnlit, OutlineMap, OutlineDepthOffset, BaseVertexColor);
                    Add(WriteCap.Exact, PbrSmoothness);
                    Add(WriteCap.Approx, PbrReflectance, PbrClearCoat, ModelField.Gem);
                    break;
                case PotaKind.Fur:
                    caps.matcaps = 0; caps.emissions = 0;
                    Drop(SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceStencil, AlphaMask, NormalMap, NormalSecond, BaseAdjust, BaseVertexColor, ShadeSdf, ToonSpec, HairSpec,
                        ModelField.Matcap, MatcapBlend, MatcapAfter, MatcapUnlit, MatcapMask, MatcapBefore, RimMask, ModelField.Emission, EmissionMask, EmissionOwnUv,
                        ModelField.Outline, OutlineMask, OutlineAlbedoTint, OutlineUnlit, OutlineMap, OutlineDepthOffset, ModelField.Glitter, ModelField.Refraction);
                    Add(WriteCap.Approx, ModelField.Fur);
                    break;
            }
            return caps;
        }
    }

    /// <summary>What the inspector of PotaToon sets from the values a material has (q8 §B2; PotaToonShaderGUIBase.SyncMaterialStateAfterPresetApply, PotaToonGUIUtility.SyncFurMaterial).
    /// The keywords of Toon, Eye and Gem follow the queue, so the queue is set first, then the keywords, and then it is checked once more.</summary>
    internal static class PotaToonState
    {
        public const string Tag = "RenderType";
        static readonly int[] s_autoQueues = { 2000, 2450, 2900, 3000 };

        /// <summary>The queue of a surface type with _AutoRenderQueue on.</summary>
        public static int AutoQueue(int surface) => s_autoQueues[Mathf.Clamp(surface, 0, 3)];

        /// <summary>The queues the inspector keeps for a surface type; others are moved to the nearest one on the next edit.</summary>
        public static Vector2Int Range(int surface, bool fur = false) => fur
            ? surface == 3 ? new Vector2Int(2501, 5000) : new Vector2Int(2450, 2500)
            : surface switch { 0 => new Vector2Int(0, 2400), 1 => new Vector2Int(2450, 2500), 2 => new Vector2Int(2501, 2900), _ => new Vector2Int(2901, 5000) };

        /// <summary>_SrcBlend, _DstBlend, _SrcBlendAlpha, _DstBlendAlpha of a _Blend; null = Custom, which the inspector leaves alone.</summary>
        public static (BlendMode, BlendMode, BlendMode, BlendMode)? Quad(int blend) => blend switch
        {
            0 => (BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, BlendMode.One, BlendMode.OneMinusSrcAlpha),
            1 => (BlendMode.One, BlendMode.OneMinusSrcAlpha, BlendMode.One, BlendMode.OneMinusSrcAlpha),
            2 => (BlendMode.SrcAlpha, BlendMode.One, BlendMode.One, BlendMode.One),
            3 => (BlendMode.DstColor, BlendMode.Zero, BlendMode.Zero, BlendMode.One),
            _ => null
        };

        static void SetQuad(IMaterialAccess t, (BlendMode src, BlendMode dst, BlendMode srcA, BlendMode dstA) q)
        {
            t.SetInt("_SrcBlend", (int)q.src); t.SetInt("_DstBlend", (int)q.dst); t.SetInt("_SrcBlendAlpha", (int)q.srcA); t.SetInt("_DstBlendAlpha", (int)q.dstA);
        }

        /// <param name="queue">The queue to keep when _AutoRenderQueue is off; −1 = the automatic one.</param>
        public static void Apply(IMaterialAccess t, PotaKind kind, int queue)
        {
            if (kind == PotaKind.Fur) { Fur(t, queue); return; }
            bool simple = kind == PotaKind.Simple;
            int surface = Mathf.Clamp(t.GetInt("_SurfaceType", 0), 0, 3);
            if (simple && surface == 2) { surface = 3; t.SetInt("_SurfaceType", 3); }
            bool auto = t.GetInt("_AutoRenderQueue", 1) > 0 || queue < 0;
            var range = Range(surface);
            int final = auto ? AutoQueue(surface) : Mathf.Clamp(queue, range.x, range.y);
            t.SetInt("_AutoRenderQueue", auto ? 1 : 0);
            t.SetQueue(final);

            int blend = t.GetInt("_Blend", 0);
            bool blends = simple ? surface == 3 : surface >= 2;
            if (!blends) SetQuad(t, (BlendMode.One, BlendMode.Zero, BlendMode.One, BlendMode.Zero));
            else if (Quad(blend) is var q && q != null) SetQuad(t, q.Value);
            else if (simple) SetQuad(t, Quad(0).Value);

            // Toon, Eye and Gem read them from the queue, Simple from the surface type.
            t.SetKeyword("_ALPHATEST_ON", simple ? surface != 0 : final >= 2450);
            t.SetKeyword("_SURFACE_TYPE_TRANSPARENT", simple ? surface == 3 : final > 2500);
            switch (kind)
            {
                case PotaKind.Toon:
                    t.SetKeyword("_USE_FACE_SDF", t.GetInt("_UseFaceSDFShadow", 0) > 0);
                    t.SetKeyword("_USE_GLITTER", t.GetInt("_UseGlitter", 0) > 0);
                    t.SetKeyword("_USE_2D_FACE_SHADOW", t.GetInt("_CharShadowType", 0) > 0);
                    break;
                case PotaKind.Simple: t.SetKeyword("_USE_2D_FACE_SHADOW", t.GetInt("_CharShadowType", 0) > 0); break;
                case PotaKind.Eye: t.SetKeyword("_USE_EYE_HI_LIGHT", t.GetInt("_UseHiLight", 0) > 0); break;
                case PotaKind.Gem: t.SetKeyword("_USE_GLITTER", t.GetInt("_UseGlitter", 0) > 0); break;
            }

            // The passes the inspector and the character component switch; the others belong to the user.
            if (kind == PotaKind.Toon || kind == PotaKind.Gem) t.SetPass("OITDepth", surface >= 2 && t.GetInt("_DisableOIT", 0) == 0);
            if (kind == PotaKind.Toon || simple)
            {
                bool outline = t.GetFloat("_OutlineWidth", 0.1f) > 0f, transparent = simple && surface == 3;
                t.SetPass("SRPDefaultUnlit", outline && final <= 2500 && !transparent);
                if (!simple) t.SetPass("TransparentOutline", outline);
                t.SetPass("OpaqueDitherFadeOutline", false);
                if (simple) { t.SetPass("DepthOnly", !transparent); t.SetPass("DepthNormals", !transparent); }
            }
            if (kind != PotaKind.Gem) t.SetPass("OpaqueDitherFade", false);
            if (t.Material != null && t.Material.renderQueue != final) t.SetQueue(final);
        }

        /// <summary>Fur: the body is always opaque; Transparent only fades the tips. No automatic queue (q8 §B6).</summary>
        static void Fur(IMaterialAccess t, int queue)
        {
            bool transparent = t.GetInt("_SurfaceType", 1) == 3;
            t.SetInt("_SurfaceType", transparent ? 3 : 1);
            float clip = t.GetFloat("_AlphaClip", -1f);
            bool alphaClip = clip < 0f || clip > 0f;
            t.SetFloat("_AlphaClip", alphaClip ? 1f : 0f);
            var range = Range(transparent ? 3 : 1, true);
            int final = queue < 0 ? (transparent ? 3000 : 2450) : Mathf.Clamp(queue, range.x, range.y);
            t.SetQueue(final);
            if (transparent && Quad(t.GetInt("_Blend", 0)) is var q && q != null) SetQuad(t, q.Value);
            t.SetTag(Tag, transparent ? "Transparent" : alphaClip ? "TransparentCutout" : "Opaque");
            t.SetPass("SRPDefaultUnlit", true); t.SetPass("UniversalForward", true); t.SetPass("UniversalForwardOnly", transparent);
            t.SetKeyword("_ALPHATEST_ON", alphaClip);
            t.SetKeyword("_FUR_HAIRS", t.GetFloat("_FurHairCount", 4f) >= 1.5f);
            t.SetInt("_FurQuality", FurQuality(t.GetFloat("_FurDensity", 1f), t.GetFloat("_FurThickness", 0.2f), t.GetFloat("_FurHairCount", 4f), t.GetInt("_FurQuality", 3)));
            bool Has(string p) => t.GetTexture(p, TexRole.Data, UvBase.Raw, false)?.texture != null;
            if (!Has("_FurDirectionMap")) t.SetFloat("_FurDirectionStrength", 0f);
            t.SetInt("_UseShadeMap", Has("_ShadeMap") ? 1 : 0);
            t.SetInt("_UseAOMap", Has("_ShadowBorderMask") ? 1 : 0);
            t.SetInt("_UseShadowExclusionMask", Has("_ShadowExclusionMask") ? 1 : 0);
        }

        static readonly (float density, float thickness, float hairs)[] s_furQualities = { (0.65f, 0.2f, 1f), (1f, 0.12f, 1f), (1f, 0.2f, 4f) };

        /// <summary>1–3 when the three values are those of that preset, otherwise 4 (Custom).</summary>
        public static int FurQuality(float density, float thickness, float hairs, int asked)
        {
            if (asked < 1 || asked > 3) return 4;
            var q = s_furQualities[asked - 1];
            return Mathf.Approximately(density, q.density) && Mathf.Approximately(thickness, q.thickness) && Mathf.Approximately(hairs, q.hairs) ? asked : 4;
        }

        public static (float density, float thickness, float hairs) FurPreset(int quality) => s_furQualities[Mathf.Clamp(quality, 1, 3) - 1];
    }

    /// <summary>What a scene needs for PotaToon to draw (q8 §A5, V1 §9.6). Found by type names only.</summary>
    internal static class PotaToonScene
    {
        const string FeatureType = "PotaToon.PotaToonFeature", VolumeType = "PotaToon.PotaToon", CharacterType = "PotaToon.PotaToonCharacter, PotaToon.Runtime";

        /// <summary>Things to set up, as Requirement entries; only those that apply to this material.</summary>
        /// <param name="transparent">The material blends: on the bench such a material drew nothing under the character component.</param>
        public static IEnumerable<ReportEntry> Reminders(PotaKind kind, bool outlineLost, bool transparent = false)
        {
            if (ActivePipeline.Current != PipelineMask.Urp) yield return Need("potaNeedsUrp");
            else
            {
                if (HasFeature() == false) yield return Need("potaFeature");
                if (!HasVolume()) yield return Need("potaVolume");
            }
            if ((kind == PotaKind.Toon || kind == PotaKind.Simple) && !HasCharacter()) yield return Need("potaCharacter");
            if (QualitySettings.activeColorSpace == ColorSpace.Gamma) yield return Need("potaGamma");
            if (outlineLost) yield return Need("outlineOit", ModelField.Outline);
            if (transparent) yield return Need("potaTransparentCharacter", ModelField.SurfaceTransparent);
            if (kind == PotaKind.Fur && NoFur(EditorUserBuildSettings.activeBuildTarget)) yield return Need("potaFurPlatform", ModelField.Fur);
        }

        static ReportEntry Need(string code, ModelField field = ModelField.None) => new ReportEntry { kind = ReportKind.Requirement, field = field, code = code };

        /// <summary>Fur needs geometry shaders: not on Metal or the web.</summary>
        static bool NoFur(BuildTarget target) => target == BuildTarget.iOS || target == BuildTarget.StandaloneOSX || target == BuildTarget.tvOS || target == BuildTarget.WebGL;

        /// <summary>Every renderer of the URP asset in use has the feature; null when that can't be read.</summary>
        public static bool? HasFeature()
        {
            var asset = GraphicsSettings.currentRenderPipeline;
            if (asset == null) return null;
            var list = new SerializedObject(asset).FindProperty("m_RendererDataList");
            if (list == null || !list.isArray) return null;
            bool any = false;
            for (int i = 0; i < list.arraySize; i++)
            {
                var data = list.GetArrayElementAtIndex(i).objectReferenceValue;
                if (data == null) continue;
                any = true;
                var features = new SerializedObject(data).FindProperty("m_RendererFeatures");
                if (features == null || !features.isArray) return null;
                bool found = false;
                for (int f = 0; f < features.arraySize && !found; f++) found = features.GetArrayElementAtIndex(f).objectReferenceValue?.GetType().FullName == FeatureType;
                if (!found) return false;
            }
            return any ? true : (bool?)null;
        }

        /// <summary>A loaded scene has a global Volume whose profile has the PotaToon override.</summary>
        public static bool HasVolume()
        {
            foreach (var volume in InScenes("UnityEngine.Rendering.Volume, Unity.RenderPipelines.Core.Runtime"))
            {
                var type = volume.GetType();
                if (type.GetField("isGlobal")?.GetValue(volume) is bool global && !global) continue;
                var profile = type.GetField("sharedProfile")?.GetValue(volume) as ScriptableObject;
                if (profile != null && profile.GetType().GetField("components")?.GetValue(profile) is System.Collections.IEnumerable parts)
                    foreach (var part in parts) if (part != null && part.GetType().FullName == VolumeType) return true;
            }
            return false;
        }

        public static bool HasCharacter() => InScenes(CharacterType).Any();

        /// <summary>The components of a type in the loaded scenes, without assets and prefabs.</summary>
        static IEnumerable<Component> InScenes(string typeName)
        {
            var type = Type.GetType(typeName);
            if (type == null) return Enumerable.Empty<Component>();
            return Resources.FindObjectsOfTypeAll(type).OfType<Component>().Where(c => c != null && !EditorUtility.IsPersistent(c) && c.gameObject.scene.IsValid());
        }

        /// <summary>Adds the character component to the root of each renderer's object, where no parent has one yet (setting "Add the Character Component"). Returns how many were added.</summary>
        public static int AddCharacter(IEnumerable<Renderer> renderers)
        {
            var type = Type.GetType(CharacterType);
            if (type == null || renderers == null) return 0;
            int added = 0;
            foreach (var root in renderers.Where(r => r != null && r.gameObject.scene.IsValid()).Select(r => r.transform.root).Distinct())
            {
                if (root.GetComponentInChildren(type, true) != null) continue;
                // For the history, which takes it away again.
                ComponentLog.Added(Undo.AddComponent(root.gameObject, type));
                added++;
            }
            return added;
        }
    }
}
