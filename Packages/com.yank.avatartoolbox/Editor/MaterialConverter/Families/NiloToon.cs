using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>NiloToonURP (q7): the character shader as the main target, Environment as a variant, the two stickers, and the stencil tool as a source only. URP only.
    /// Only names and GUIDs of NiloToon are used; render state, keywords and pass switches are set here, as its inspector would (q7 §3, §6).</summary>
    internal sealed class NiloToon : ShaderFamily
    {
        public const string Character = "character", Environment = "environment", StickerAdd = "stickeradditive", StickerMultiply = "stickermultiply", StencilUnlit = "stencilunlit";
        public const string KeyCharacter = "nilotoon.character", KeyEnvironment = "nilotoon.environment", KeySticker = "nilotoon.sticker";
        const string Prefix = "Universal Render Pipeline/NiloToon/";
        const PipelineMask U = PipelineMask.Urp;

        static VariantInfo V(string id, string name, string guid, string shader, string compat, string list = null, string group = null, bool main = false, bool write = true) => new VariantInfo
        {
            id = id, displayName = write ? name : null, listName = write ? list : null, shaderGuid = guid, shaderName = Prefix + shader, pipelines = U, compatKey = compat, group = group, isMain = main, canWrite = write
        };

        static readonly VariantInfo[] s_variants =
        {
            V(Character, "Character", "b4f674f383806e5419ee221e39445de0", "NiloToon_Character", KeyCharacter, main: true),
            V(Environment, "Environment", "50e19b7c9fbe3324e978246ad9789e96", "NiloToon_Environment", KeyEnvironment),
            V(StickerAdd, "Sticker (Additive)", "124d1fd0a91c2bf47a43e16982d983ab", "NiloToon_Character Sticker(Additive)", KeySticker, "Sticker", "sticker"),
            V(StickerMultiply, "Sticker (Multiply)", "857b2dee4074d6641a1e2afeb7c02f16", "NiloToon_Character Sticker(Multiply)", KeySticker, "Sticker", "sticker"),
            V(StencilUnlit, null, "da682a72c08f9bc47aebcd4528d5df2a", "GenericStencilUnlit", null, write: false)
        };

        public override string Id => "nilotoon";
        public override string DisplayName => "NiloToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 30;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_CelShadeMidPoint" };

        /// <summary>A copy of the character shader has its properties; other shaders of the folder are only known by the name.</summary>
        public override VariantInfo Recognize(string shader, Func<string, string> mark)
        {
            bool named = shader.StartsWith(Prefix, StringComparison.Ordinal), character = mark("_CelShadeMidPoint") != null;
            if (!named && !character) return null;
            return new VariantInfo { displayName = named ? shader.Substring(Prefix.Length) : shader, pipelines = U, canWrite = character };
        }

        /// <summary>What a material of this variant is read as.</summary>
        internal string Kind(string variant, IMaterialAccess source)
        {
            if (variant == Environment || variant == StickerAdd || variant == StickerMultiply || variant == StencilUnlit) return variant;
            var v = Variant(variant);
            if (v != null && v.isUnknown) return source.Has("_CelShadeMidPoint") ? Character : source.Has("_SplatMapFeatureOnOff") ? Environment : source.Has("_OverrideAlphaMap") ? StickerAdd : Character;
            return Character;
        }

        // Only those with [HDR]; _BaseColor of Environment has none, but a material whose shader is gone is most likely a character.
        static readonly HashSet<string> s_hdr = new HashSet<string>
        {
            "_BaseColor", "_BaseColor2", "_BackFaceTintColor", "_OutlineTintColor", "_OutlineTintColorSkinAreaOverride", "_OutlineOcclusionAreaTintColor", "_OutlinePreLightingReplaceColor",
            "_OutlineReplaceColor", "_DepthTexRimLightTintColor", "_DepthTexShadowTintColor", "_DepthTexShadowTintColorForFace", "_GenericRimLight3DColor", "_GenericRimLight3DIndirColor",
            "_SelfShadowTintColor", "_LitToShadowTransitionAreaTintColor", "_LowSaturationFallbackColor", "_OverrideShadowColorTexTintColor", "_GenericMatCap1Color", "_GenericMatCap2Color",
            "_MatCapAlphaBlendTintColor", "_Face3DRimLightAndShadow_CheekRimLightTintColor", "_Face3DRimLightAndShadow_NoseRimLightTintColor", "_URPShadowMappingTintColor", "_MatCapAdditiveColor",
            "_SpecularColor", "_NiloGlitterTintColor", "_NiloGlitterSelfGlowColor", "_EnvironmentReflectionColor", "_GenericReflectionCubeColor", "_GenericReflectionColor", "_HairStrandSpecularMainColor",
            "_HairStrandSpecularSecondColor", "_EmissionColor", "_ScreenSpaceOutlineTintColor", "_ScreenSpaceOutlineOcclusionAreaTintColor", "_ScreenSpaceOutlineReplaceColor",
            "_OverrideOutlineColorTexTintColor", "_PerMaterialDissolveEdgeColor"
        };

        public override ShaderPropertyFlags SavedFlags(string property) =>
            s_hdr.Contains(property) || property.StartsWith("_BaseMapStackingLayer", StringComparison.Ordinal) && property.EndsWith("TintColor", StringComparison.Ordinal)
            || property.StartsWith("_NiloAudioLink", StringComparison.Ordinal) && property.EndsWith("Color", StringComparison.Ordinal) ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            switch (Kind(detected.variant, source))
            {
                case Environment: NiloToonEnvironment.Read(source, result); break;
                case StickerAdd: case StickerMultiply: case StencilUnlit: NiloToonSticker.Read(source, result, Kind(detected.variant, source)); break;
                default: new NiloToonReader(source, result).Read(); break;
            }
        }

        /// <summary>The one asked for, or of its group the first that is there. Without a choice: the character shader. The others are only used when the user picks them.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            if (asked != null && !asked.canWrite) asked = null;
            var all = Variants().Concat(ShaderFamilies.Installed(this)).Where(v => v.canWrite).Distinct().ToList();
            var order = (asked != null ? new[] { asked }.Concat(all.Where(v => v != asked && v.Group == asked.Group)) : new[] { Variant(Character) }.Concat(all)).Where(v => v != null).ToList();
            foreach (var v in order)
            {
                var shader = v.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            switch (Kind(variant, target))
            {
                case Environment: NiloToonEnvironment.Write(model, target, options, result); break;
                case StickerAdd: case StickerMultiply: NiloToonSticker.Write(model, target, Kind(variant, target) == StickerAdd, options, result); break;
                default: new NiloToonWriter(model, target, options, result).Write(); break;
            }
            NiloToonScene.Notes(model, Kind(variant, target), options, result);
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant)
        {
            switch (Kind(variant, target))
            {
                case Environment: return UnityFamily.DarkEmission(dark, target, "_BaseMap", true);
                case StickerAdd: case StickerMultiply: return false;
                default: return new NiloToonWriter(new MaterialModel { mainUv = LilUv.Of(target, "_BaseMap") }, target, new WriteOptions { allowBake = false }, new WriteResult()).DarkEmission(dark);
            }
        }

        /// <summary>The values go over as they are; then keywords and passes follow the switches, as the inspector would set them. The queue stays.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            int queue = native.renderQueue;
            string kind = Kind(variant, target);
            result.finish = t =>
            {
                if (kind == Character) NiloToonState.Derive(t);
                else if (kind == Environment) NiloToonEnvironment.Keywords(t);
                if (queue >= 0) t.SetQueue(queue);
            };
            return true;
        }

        /// <summary>The inspector of Environment is URP's kind, which validates every new file once more.</summary>
        public override bool AfterSave(MaterialModel model, string variant, Material saved) => variant == Environment && UnityUrp.AfterSave(model, saved);

        public override void AfterAssign(IReadOnlyList<Renderer> renderers, WriteOptions options)
        {
            if (options.Toggle(ConverterSettings.NiloComponentToggle)) NiloToonScene.AddCharacters(renderers, out _);
        }

        public override TargetCaps Caps(string variant)
        {
            if (variant == Environment) return NiloToonEnvironment.Caps;
            if (variant == StickerAdd || variant == StickerMultiply) return NiloToonSticker.Caps;
            var caps = new TargetCaps { layers = 0, matcaps = 4, rims = 1, emissions = 1, shadeSteps = 3 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, MainUvMotion, TexOwnTiling, TexUvSet, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull,
                SurfaceFlipBackNormal, SurfaceQueue, SurfaceBackFace, BaseMap, BaseColor, BaseAdjust, AlphaMask, NormalMap, DetailAlbedo, ModelField.Height, PbrReflectance, PbrHighlight, PbrEnvironment, PbrCubemap,
                LightingUnlit, LightingReceiveShadow, ShadeStep1, ShadeStep2, ShadeStep3, ShadeColorAlbedo, ShadeColorMap, ShadeStrengthMask, ShadeBorderTint, ShadeBorderMap, ShadeRamp, ShadeSdf,
                ModelField.Matcap, MatcapBlend, MatcapBefore, MatcapAfter, MatcapUnlit, MatcapMask, MatcapCustomNormal, ModelField.Rim, RimEdge, RimUnlit, RimDirection,
                ModelField.Emission, EmissionMask, EmissionOwnUv, ModelField.Outline, OutlineMask, OutlineMap, OutlineUnlit, OutlineVertexColor, OutlineDepthOffset);
            Add(WriteCap.Approx, SurfaceStencil, NormalSecond, ModelField.Occlusion, PbrMetallic, PbrSmoothness, LightingFlat, LightingLambert, ToonSpec, RimShade, OutlineAlbedoTint, OutlineScreen, DepthRim);
            Add(WriteCap.Bake, ModelField.Layers, LayerBlend, LayerDecal, RimMask);
            return caps;
        }
    }

    /// <summary>What the inspector of the character shader sets from the values a material has: the 14 surface presets (q7 §3.1), the keywords of the switches and the pass switches.</summary>
    internal static class NiloToonState
    {
        /// <summary>One line of q7 §3.1.</summary>
        internal readonly struct Preset
        {
            public readonly BlendMode src, dst; public readonly bool zWrite, outline, clip, castShadow; public readonly int colorPreset, queue;
            public Preset(int src, int dst, bool zWrite, bool outline, bool clip, int colorPreset, bool castShadow, int queue)
            { this.src = (BlendMode)src; this.dst = (BlendMode)dst; this.zWrite = zWrite; this.outline = outline; this.clip = clip; this.colorPreset = colorPreset; this.castShadow = castShadow; this.queue = queue; }
            public bool Blends => dst != BlendMode.Zero;
        }

        internal static readonly Preset[] Presets =
        {
            new Preset(1, 0, true, true, false, 0, true, 2000), new Preset(1, 0, true, false, false, 0, true, 2000),
            new Preset(5, 10, true, true, false, 1, true, 2499), new Preset(5, 10, false, false, false, 1, false, 3000), new Preset(5, 10, true, false, false, 1, true, 2499),
            new Preset(1, 0, true, true, true, 0, true, 2450), new Preset(1, 0, true, false, true, 0, true, 2450),
            new Preset(5, 10, true, true, true, 1, true, 2499), new Preset(5, 10, false, false, true, 1, false, 3000), new Preset(5, 10, true, false, true, 1, true, 2499),
            new Preset(5, 10, true, true, false, 1, false, 3000), new Preset(5, 10, true, false, false, 1, false, 3000), new Preset(5, 10, true, true, true, 1, false, 3000), new Preset(5, 10, true, false, true, 1, false, 3000)
        };

        /// <summary>The preset for a surface. Transparent without depth writing has no outline: then outline is false.</summary>
        public static int PresetOf(bool blends, bool zWrite, int queue, bool clip, ref bool outline)
        {
            if (!blends) return clip ? outline ? 5 : 6 : outline ? 0 : 1;
            if (!zWrite) { outline = false; return clip ? 8 : 3; }
            if (queue <= 2500) return clip ? outline ? 7 : 9 : outline ? 2 : 4;
            return clip ? outline ? 12 : 13 : outline ? 10 : 11;
        }

        /// <summary>The standard queue of a mode; renderQueue − this is the offset. Every transparent one counts from 3000, also those the presets put at 2499.</summary>
        public static int Queue(SurfaceMode mode) => mode == SurfaceMode.Opaque ? 2000 : mode == SurfaceMode.Cutout ? 2450 : 3000;

        public static void Write(IMaterialAccess t, int index)
        {
            var p = Presets[index];
            t.SetFloat("_SurfaceTypePreset", index);
            t.SetInt("_SrcBlend", (int)p.src); t.SetInt("_DstBlend", (int)p.dst);
            t.SetInt("_SrcBlendAlpha", (int)BlendMode.One); t.SetInt("_DstBlendAlpha", (int)BlendMode.OneMinusSrcAlpha); t.SetInt("_BlendOp", (int)BlendOp.Add);
            t.SetFloat("_PreMultiplyAlphaIntoRGBOutput", 0f);
            t.SetFloat("_ZWrite", p.zWrite ? 1f : 0f);
            t.SetFloat("_RenderOutline", p.outline ? 1f : 0f);
            t.SetFloat("_AlphaClip", p.clip ? 1f : 0f);
            t.SetFloat("_ColorRenderStatesGroupPreset", p.colorPreset);
            t.SetFloat("_AllowRenderURPShadowCasterPass", p.castShadow ? 1f : 0f);
        }

        /// <summary>Float switch → keyword. Both have to be there for a feature to work (q7 §1 #5).</summary>
        static readonly (string property, string keyword)[] s_switches = BuildSwitches();

        static (string, string)[] BuildSwitches()
        {
            var list = new List<(string, string)>
            {
                ("_UseNormalMap", "_NORMALMAP"), ("_UseDetailMap", "_DETAIL"), ("_UseEmission", "_EMISSION"), ("_UseGenericMatCap1", "_GENERIC_MATCAP1"), ("_UseGenericMatCap2", "_GENERIC_MATCAP2"),
                ("_UseGenericRimLight3D", "_GENERIC_RIMLIGHT3D"), ("_UseOcclusion", "_OCCLUSIONMAP"), ("_UseSpecular", "_SPECULARHIGHLIGHTS"), ("_UseGenericReflection", "_GENERIC_REFLECTION"),
                ("_UseAlphaOverrideTex", "_ALPHAOVERRIDEMAP"), ("_AlphaClip", "_ALPHATEST_ON"), ("_ParallaxMapEnable", "_PARALLAXMAP"), ("_UseMatCapAdditive", "_MATCAP_ADD"), ("_UseMatCapAlphaBlend", "_MATCAP_BLEND"),
                ("_ReceiveURPShadowMapping", "_RECEIVE_URP_SHADOW"), ("_IsFace", "_ISFACE"), ("_UseRampLightingTex", "_RAMP_LIGHTING"), ("_UseShadingGradeMap", "_SHADING_GRADEMAP"),
                ("_ReceiveEnvironmentReflection", "_ENVIRONMENTREFLECTIONS"), ("_UseSmoothnessMap", "_SMOOTHNESSMAP"), ("_UseFaceShadowGradientMap", "_FACE_SHADOW_GRADIENTMAP"), ("_EnableFur", "_NILOTOON_FUR"),
                ("_UseNiloGlitter", "_NILOGLITTER"), ("_UseKajiyaKaySpecular", "_KAJIYAKAY_SPECULAR"), ("_EnablePerMaterialDissolve", "_PER_MAT_DISSOLVE_ON"), ("_UseNiloAudioLink", "_NILOTOON_AUDIOLINK"),
                ("_EnableDynamicEyeFeature", "_DYNAMIC_EYE"), ("_EnableFace3DRimLightAndShadow", "_FACE_3D_RIMLIGHT_AND_SHADOW"), ("_UseOverrideOutlineColorByTexture", "_OVERRIDE_OUTLINECOLOR_BY_TEXTURE"),
                ("_UseOverrideShadowColorByTexture", "_OVERRIDE_SHADOWCOLOR_BY_TEXTURE"), ("_UseBaseMapHSVGMask", "_BASEMAP_HSVG_MASK"), ("_UseSkinMaskMap", "_SKIN_MASK_ON"), ("_UseFaceMaskMap", "_FACE_MASK_ON"),
                ("_UseOutlineWidthTex", "_OUTLINEWIDTHMAP"), ("_UseOutlineTintColorMap", "_OUTLINETINTCOLORMAP"), ("_UseOutlineZOffsetTex", "_OUTLINEZOFFSETMAP"), ("_UseZOffsetMaskTex", "_ZOFFSETMAP"),
                ("_UseSpecularColorTintMap", "_SPECULARHIGHLIGHTS_TEX_TINT"), ("_UseSpecularNormalMap", "_SPECULAR_NORMALMAP"), ("_EnableEmissionAnimTintRampMap", "_EMISSION_ANIM_TINT_RAMPMAP"),
                ("_UseGenericMatCap1CustomNormal", "_GENERIC_MATCAP1_CUSTOM_NORMAL"), ("_UseGenericMatCap2CustomNormal", "_GENERIC_MATCAP2_CUSTOM_NORMAL"), ("_UseMatCapAdditiveNormalMap", "_MATCAP_ADD_NORMALMAP"),
                ("_UseRampLightingSampleUvYTex", "_RAMP_LIGHTING_SAMPLE_UVY_TEX"), ("_UseMatCapOcclusion", "_MATCAP_OCCLUSION"), ("_EnvironmentReflectionOverrideCubemapOn", "_ENVIRONMENTREFLECTIONS_OVERRIDE_CUBEMAP"),
                ("_UseHairStrandSpecularTintMap", "_KAJIYAKAY_SPECULAR_TEX_TINT"), ("_RenderScreenSpaceOutline", "_SCREENSPACE_OUTLINE"), ("_RenderScreenSpaceOutlineV2", "_SCREENSPACE_OUTLINE_V2")
            };
            for (int i = 1; i <= 10; i++) list.Add(($"_BaseMapStackingLayer{i}Enable", $"_BASEMAP_STACKING_LAYER{i}"));
            return list.ToArray();
        }

        public static IEnumerable<(string property, string keyword)> Switches => s_switches;

        static readonly int s_directEmission = Enum.GetNames(typeof(MaterialGlobalIlluminationFlags)).Contains("RealtimeDirectEmission") ? 8 : 0;

        /// <summary>As URP wants them: realtime or baked, and from 6000.7 on the direct one too (UnityFamily.EmissionFlags).</summary>
        public static MaterialGlobalIlluminationFlags EmissionFlags(EmissionBlock emission)
        {
            if (emission == null) return MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            int flags = (int)emission.gi & ~(int)MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            flags |= ((flags & 3) == 0 ? 2 : 0) | s_directEmission;
            return (MaterialGlobalIlluminationFlags)flags;
        }

        /// <summary>Keywords and passes from the values, as the inspector sets them after an edit.</summary>
        public static void Derive(IMaterialAccess t)
        {
            foreach (var (property, keyword) in s_switches) if (t.Has(property)) t.SetKeyword(keyword, t.GetFloat(property, 0f) != 0f);
            if (t.Has("_ShadowColorMode")) t.SetKeyword("_SHADOW_MODE_LILTOON", t.GetInt("_ShadowColorMode", 0) == 1);
            Passes(t);
        }

        /// <summary>The shader marks which property switches which passes ([PassSwitch(…)], q7 §3.5). Read from the shader, so a newer version with more of them still works.</summary>
        public static void Passes(IMaterialAccess t)
        {
            var shader = t.Material.shader;
            if (shader == null) return;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                foreach (string a in shader.GetPropertyAttributes(i))
                {
                    const string head = "PassSwitch(";
                    if (!a.StartsWith(head, StringComparison.Ordinal) || !a.EndsWith(")", StringComparison.Ordinal)) continue;
                    bool on = t.GetFloat(shader.GetPropertyName(i), 1f) != 0f;
                    foreach (string mode in a.Substring(head.Length, a.Length - head.Length - 1).Split(',')) if (mode.Trim().Length > 0) t.SetPass(mode.Trim(), on);
                }
            }
        }
    }
}
