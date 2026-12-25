using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Mochie Standard and Glass (Built-in), and the Mochie shaders that are only read: Standard Mobile, Glass Two Pass, Particles, LED Screen, Water and the old Standard.
    /// Only names, GUIDs and the formulas of the shaders are used (q9 §4); Mochie's own editor code is only called by reflection, after the same was done here.</summary>
    internal sealed class MochieStandard : ShaderFamily
    {
        public const string Standard = "standard", Glass = "glass", Mobile = "mobile", GlassTwoPass = "glasstwopass", Particles = "particles", Led = "led", Water = "water", WaterMobile = "watermobile";
        public const string KeyStandard = "mochie.standard", KeyGlass = "mochie.glass";

        static VariantInfo V(string id, string name, string guid, string shader, string compat, bool main = false, bool write = true) => new VariantInfo
        {
            id = id, displayName = write ? name : null, shaderGuid = guid, shaderName = shader, pipelines = PipelineMask.BuiltIn, compatKey = compat, isMain = main, canWrite = write
        };

        static readonly VariantInfo[] s_variants =
        {
            V(Standard, "Standard", "61dfaeeda7ef44742b40324ecd77f87c", "Mochie/Standard", KeyStandard, main: true),
            V(Glass, "Glass", "1109e9bdc6f65cb44abfa6b4981829dc", "Mochie/Glass", KeyGlass),
            // Read, never written.
            V(Mobile, null, "7c21c744999237049b529bcf3b0f272a", "Mochie/Standard Mobile", null, write: false),
            V(GlassTwoPass, null, "1090f65e4e7307941b7844c00b91320a", "Mochie/Glass (Two Pass)", null, write: false),
            V(Particles, null, "74e814afd5b766447b0de37c532cc8f9", "Mochie/Particles", null, write: false),
            V(Led, null, "396751a2316820640b493caee7f0c916", "Mochie/LED Screen", null, write: false),
            V(Water, null, "7e018b47cc1d059439656129107b3445", "Mochie/Water", null, write: false),
            V(WaterMobile, null, "47adf98dc4fc439f9739cd11fcb32517", "Mochie/Water Mobile", null, write: false),
            // Standard before 1.0, which Mochie's upgrader moves to the new one.
            V("old1", null, "cddaa3a02eb956746b502b80b76e92bc", null, KeyStandard, write: false),
            V("old2", null, "f927f4173320600459911ac97d99d0a2", null, KeyStandard, write: false),
            V("old3", null, "cc6f91d2b31e3e4408db75c7c6a5f034", null, KeyStandard, write: false)
        };

        public override string Id => "mochie.standard";
        public override string DisplayName => "Mochie Standard";
        public override FamilyGroup Group => FamilyGroup.General;
        public override int Order => 7;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { MochieState.Mark };

        /// <summary>A Mochie shader of no table: Glass and Standard-like ones can be written, Particles, LED and Water only read.</summary>
        public override VariantInfo Recognize(string shader, Func<string, string> mark)
        {
            if (mark(MochieState.Mark) == null || shader.IndexOf("Uber", StringComparison.Ordinal) >= 0) return null;
            var kind = KindOf(shader);
            bool write = kind == Standard || kind == Glass;
            return new VariantInfo { pipelines = PipelineMask.BuiltIn, canWrite = write, compatKey = kind == Glass ? KeyGlass : kind == Standard ? KeyStandard : null };
        }

        /// <summary>What a Mochie shader is by its name.</summary>
        internal static string KindOf(string shader)
        {
            if (string.IsNullOrEmpty(shader)) return Standard;
            bool Has(string part) => shader.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
            if (Has("Glass")) return Has("Two Pass") ? GlassTwoPass : Glass;
            if (Has("Particle")) return Particles;
            if (Has("LED")) return Led;
            if (Has("Water")) return Has("Mobile") ? WaterMobile : Water;
            return Has("Mobile") ? Mobile : Standard;
        }

        string Kind(IMaterialAccess source, DetectResult detected)
        {
            var v = Variant(detected?.variant);
            if (v != null && s_variants.Contains(v)) return v.id.StartsWith("old", StringComparison.Ordinal) ? Standard : v.id;
            if (source.ShaderName != null) return KindOf(source.ShaderName);
            // Shader gone: what it was, by its properties.
            if (source.Has("_GrabpassTint")) return Glass;
            if (source.Has("_EmissionIntensity") && source.Has("_RGBSubPixelTex")) return Led;
            if (source.Has("_NormalMap0")) return Water;
            if (source.Has("_IsCutout") && source.Has("_SecondTex")) return Particles;
            return Standard;
        }

        public override ShaderPropertyFlags SavedFlags(string property) => property == "_EmissionColor" ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            string kind = Kind(source, detected);
            switch (kind)
            {
                case Glass: case GlassTwoPass: new MochieOtherReader(source, result).Glass(kind == GlassTwoPass); break;
                case Particles: new MochieOtherReader(source, result).Particles(); break;
                case Led: new MochieOtherReader(source, result).Led(); break;
                case Water: case WaterMobile: new MochieOtherReader(source, result).Water(); break;
                default: new MochieStandardReader(source, result, kind == Mobile).Read(); break;
            }
        }

        /// <summary>The one asked for; without a choice Glass for what refracts, Standard for the rest. Then whatever is there.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            if (asked != null && !asked.canWrite) asked = null;
            var first = asked ?? Variant(model.refraction != null ? Glass : Standard);
            foreach (var v in new[] { first }.Concat(Variants().Concat(ShaderFamilies.Installed(this)).Where(v => v.canWrite && v != first)))
            {
                var shader = v?.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }

        bool IsGlass(string variant) => Variant(variant)?.compatKey == KeyGlass;

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (IsGlass(variant)) new MochieGlassWriter(model, target, options, result).Write();
            else new MochieStandardWriter(model, target, options, result).Write();
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant)
        {
            var model = new MaterialModel { mainUv = LilUv.Of(target, "_MainTex") };
            if (IsGlass(variant)) return new MochieGlassWriter(model, target, new WriteOptions(), new WriteResult()).Dark(dark);
            model.mainUv.scroll = target.GetVector("_UVMainScroll", Vector4.zero);
            model.mainUv.rotation = -target.GetFloat("_UVMainRotation", 0f); model.mainUv.order = UvOrder.RotateThenTile;
            return new MochieStandardWriter(model, target, new WriteOptions(), new WriteResult()).Dark(dark);
        }

        /// <summary>Same shader: the values go over as they are, then Mochie's own setup sets keywords and render state from them. The queue and the version mark stay those of the source.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            bool glass = IsGlass(variant);
            int queue = native.renderQueue;
            result.finish = t =>
            {
                int standard = glass ? MochieState.GlassSetup(t) : MochieState.StandardSetup(t);
                MochieState.StampVersion(t.Material);
                t.SetQueue(queue >= 0 ? queue : standard);
            };
            return true;
        }

        public override bool AfterSave(MaterialModel model, string variant, Material saved) => MochieState.AfterSave(saved);

        public override TargetCaps Caps(string variant)
        {
            var caps = new TargetCaps { emissions = 1 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            if (IsGlass(variant))
            {
                Add(WriteCap.Exact, MainUvTiling, SurfaceCull, SurfaceQueue, BaseMap, NormalMap, Occlusion, PbrMetallic, PbrSmoothness, PbrHighlight, PbrEnvironment, ModelField.Refraction, ModelField.Emission, VrcFallback);
                Add(WriteCap.Approx, SurfaceTransparent, BaseColor, LightingLambert);
                Add(WriteCap.Bake, TexOwnTiling, BaseAdjust, AlphaMask, Layers, LayerBlend, LayerDecal, DetailAlbedo, EmissionMask, EmissionOwnUv);
                return caps;
            }
            // model.md §3, column MSt.
            Add(WriteCap.Exact, MainUvTiling, MainUvMotion, TexOwnTiling, TexUvSet, SurfaceCutout, SurfaceTransparent, SurfaceCull, SurfaceFlipBackNormal, SurfaceQueue,
                BaseMap, BaseColor, BaseVertexColor, AlphaMask, NormalMap, NormalSecond, DetailAlbedo, Occlusion, PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrHighlight, PbrEnvironment, PbrFadeSplit,
                LightingLambert, ModelField.Emission, EmissionMask, EmissionOwnUv, VrcFallback);
            Add(WriteCap.Approx, BaseAdjust, Height, BlinnPhong, EmissionBlink);
            Add(WriteCap.Bake, SurfacePremultipliedTexture, Layers, LayerBlend, LayerDecal, PbrReflectance);
            return caps;
        }
    }

    /// <summary>Mochie Uber and Uber (Outline), Built-in. Toon shading by a border or a ramp, two MatCaps, one rim, two emissions, PBR (q9 §4.4–4.9).</summary>
    internal sealed class MochieUber : ShaderFamily
    {
        public const string Uber = "uber", UberOutline = "uberoutline", Key = "mochie.uber";

        static readonly VariantInfo[] s_variants =
        {
            new VariantInfo { id = Uber, displayName = "Uber", shaderGuid = "5398f14cd241f2649988529db4480d1c", shaderName = "Mochie/Uber", pipelines = PipelineMask.BuiltIn, compatKey = Key, group = "uber" },
            new VariantInfo { id = UberOutline, displayName = "Uber (Outline)", listName = "Uber", shaderGuid = "b252ff402bce931488cf8ff5152bf2dc", shaderName = "Mochie/Uber (Outline)", pipelines = PipelineMask.BuiltIn, compatKey = Key, group = "uber" }
        };

        public override string Id => "mochie.uber";
        public override string DisplayName => "Mochie Uber";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 71;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { MochieState.Mark };

        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            mark(MochieState.Mark) != null && shader.IndexOf("Uber", StringComparison.Ordinal) >= 0
                ? new VariantInfo { pipelines = PipelineMask.BuiltIn, compatKey = Key, group = "uber" } : null;

        /// <summary>The outline version: by the table, by the name, or by its pass.</summary>
        public bool HasOutline(string variant)
        {
            var v = Variant(variant);
            if (v == null) return false;
            if (v.id == UberOutline) return true;
            return v.id != Uber && (v.shaderName ?? v.id).IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public override ShaderPropertyFlags SavedFlags(string property) => MochieUberReader.Hdr.Contains(property) ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            bool outline = HasOutline(detected?.variant) || detected?.variant == null && (source.ShaderName ?? "").IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0;
            new MochieUberReader(source, result, outline).Read();
        }

        /// <summary>The one asked for, or of its group the one with or without outline, as the model says. Then whatever is there.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            if (asked != null && !asked.canWrite) asked = null;
            var all = Variants().Concat(ShaderFamilies.Installed(this)).Where(v => v.canWrite).Distinct().ToList();
            bool outline = model.outline != null && model.outline.width > 0f;
            var wanted = asked == null || asked.Group == "uber" ? Variant(outline ? UberOutline : Uber) : asked;
            var order = new[] { wanted, asked }.Concat(all).Where(v => v != null).Distinct();
            foreach (var v in order)
            {
                var shader = v.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) =>
            new MochieUberWriter(model, target, HasOutline(variant), options, result).Write();

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant)
        {
            var model = new MaterialModel { mainUv = LilUv.Of(target, "_MainTex") };
            model.mainUv.scroll = target.GetVector("_MainTexScroll", Vector4.zero);
            model.mainUv.rotation = -target.GetFloat("_MainTexRot", 0f); model.mainUv.pivot = Vector2.zero;
            return new MochieUberWriter(model, target, false, new WriteOptions(), new WriteResult()).Dark(dark);
        }

        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            int queue = native.renderQueue;
            result.finish = t =>
            {
                int standard = MochieState.UberSetup(t);
                MochieState.StampVersion(t.Material);
                t.SetQueue(queue >= 0 ? queue : standard);
            };
            return true;
        }

        public override bool AfterSave(MaterialModel model, string variant, Material saved) => MochieState.AfterSave(saved);

        /// <summary>model.md §3, column MUb.</summary>
        public override TargetCaps Caps(string variant)
        {
            var caps = new TargetCaps { layers = 0, matcaps = 2, rims = 1, emissions = 2, shadeSteps = 1 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, MainUvMotion, TexOwnTiling, TexUvSet, SurfaceCutout, SurfaceTransparent, SurfaceCull, SurfaceFlipBackNormal, SurfaceQueue,
                BaseMap, BaseColor, BaseVertexColor, AlphaMask, NormalMap, NormalSecond, DetailAlbedo, PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrHighlight, PbrEnvironment, PbrFadeSplit,
                LightingUnlit, LightingFlat, LightingLambert, LightingMinMax, LightingReceiveShadow, ShadeColorAlbedo, ShadeStrengthMask, ShadeRamp, ModelField.Matcap, MatcapAfter, MatcapUnlit, MatcapMask,
                RimUnlit, RimMask, ModelField.Emission, EmissionMask, EmissionOwnUv, EmissionBlink, Occlusion, PbrCubemap, SurfaceDither, SurfaceStencil, VrcFallback);
            Add(WriteCap.Approx, BaseAdjust, Height, PbrAnisotropy, BlinnPhong, LightingMonochrome, LightingDirection, ToonSpec,
                ShadeStep1, ShadeColorMap, ShadeBorderMap, MatcapBlend, MatcapBefore, ModelField.Rim, RimEdge, RimShade, OutlineVertexColor, OutlineScreen, ModelField.Refraction);
            Add(WriteCap.Bake, SurfacePremultipliedTexture, Layers, LayerBlend, LayerDecal, ShadeStep2, ShadeStep3, ShadeBorderTint, PbrReflectance);
            if (HasOutline(variant ?? UberOutline)) Add(WriteCap.Exact, ModelField.Outline, OutlineMask, OutlineMap, OutlineAlbedoTint, OutlineUnlit);
            return caps;
        }
    }

    /// <summary>What Mochie's editor does to a material: the version mark its save hook looks for, and the setup of keywords and render state.
    /// Each setup first does the same itself, then lets Mochie's own code run by reflection when it is there; both give the queue of the mode, which the writer sets itself, last.</summary>
    internal static class MochieState
    {
        public const string Mark = "_MochieMaterialVersion";
        /// <summary>BakedEmissive, which Unity 6.7 renames.</summary>
        public const MaterialGlobalIlluminationFlags BakedEmission = (MaterialGlobalIlluminationFlags)2;
        const string Assembly = ", Mochie.Editor";
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        // ── The version mark (v1 §5, q9 §4.2) ──

        /// <summary>Mochie upgrades a material file on saving when the file on disk has no version mark, which changes the values of one that was just written (Uber's environment rim, for one).
        /// Marks the material with the version it has, or the shader's, through Mochie's own MaterialVersionStamp: for a file that is written over it also tells the save hook that this is no old file.
        /// To be called on the material that is about to be saved. False = not a Mochie shader, or a Mochie without that hook.</summary>
        public static bool StampVersion(Material material)
        {
            if (material == null || material.shader == null) return false;
            int index = material.shader.FindPropertyIndex(Mark);
            if (index < 0) return false;
            // Read once first: Unity can lose the first set of a property the file does not have yet (Mochie does the same).
            int version = Mathf.RoundToInt(material.GetFloat(Mark));
            if (version <= 0) version = Mathf.RoundToInt(material.shader.GetPropertyDefaultFloatValue(index));
            var set = Type.GetType("Mochie.ShaderUpgrader.MaterialVersionStamp" + Assembly)?.GetMethod("SetVersion", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Material), typeof(int) }, null);
            if (set == null) { material.SetFloat(Mark, version); return false; }
            try { set.Invoke(null, new object[] { material, version }); return true; }
            catch (TargetInvocationException e) { Debug.LogException(e.InnerException ?? e, material); material.SetFloat(Mark, version); return false; }
        }

        /// <summary>After the file was saved: when the save hook still got to it, the mark is set again and it is saved once more.</summary>
        public static bool AfterSave(Material saved)
        {
            if (saved == null || saved.shader == null) return false;
            int index = saved.shader.FindPropertyIndex(Mark);
            if (index < 0) return false;
            int current = Mathf.RoundToInt(saved.shader.GetPropertyDefaultFloatValue(index)), now = Mathf.RoundToInt(saved.GetFloat(Mark));
            if (now >= current) return false;
            StampVersion(saved);
            EditorUtility.SetDirty(saved);
            return true;
        }

        // ── Calling Mochie ──

        static bool Call(string type, string method, Material material, bool instance)
        {
            var t = Type.GetType("Mochie." + type + Assembly);
            var m = t?.GetMethod(method, Any, null, new[] { typeof(Material) }, null);
            if (m == null) return false;
            try
            {
                object target = null;
                if (!m.IsStatic) target = Activator.CreateInstance(t, true);
                m.Invoke(target, new object[] { material });
                return true;
            }
            catch (Exception e) when (e is TargetInvocationException || e is MissingMethodException || e is MemberAccessException)
            {
                Debug.LogException(e.InnerException ?? e, material);
                return false;
            }
        }

        static bool HasTexture(IMaterialAccess t, string property) => t.Has(property) && t.Material.GetTexture(property) != null;
        static int Int(IMaterialAccess t, string property, int fallback = 0) => t.GetInt(property, fallback);

        static void Blend(IMaterialAccess t, string type, BlendMode src, BlendMode dst, bool zWrite)
        {
            t.SetTag("RenderType", type);
            t.SetInt("_SrcBlend", (int)src); t.SetInt("_DstBlend", (int)dst);
            if (zWrite) t.SetInt("_ZWrite", 1);
        }

        /// <summary>Mochie Standard: StandardEditor.OnAfterMaterialUpgraded (the _Sample switches, the keywords, SetBlendMode). Emission is on by the GI flags, so the writer sets those first.</summary>
        public static int StandardSetup(IMaterialAccess t)
        {
            foreach (var (sample, map) in new[] { ("_SampleNormal", "_NormalMap"), ("_SampleMetallic", "_MetallicMap"), ("_SampleSpecular", "_SpecGlossMap"), ("_SampleRoughness", "_RoughnessMap"), ("_SampleOcclusion", "_OcclusionMap") })
                if (t.Has(sample)) t.SetInt(sample, HasTexture(t, map) ? 1 : 0);
            var flags = t.Material.globalIlluminationFlags;
            bool emits = (flags & MaterialGlobalIlluminationFlags.EmissiveIsBlack) == 0 || flags == MaterialGlobalIlluminationFlags.None && !t.GetColor("_EmissionColor", ColorValue.Black, out _).IsBlack;
            int workflow = Int(t, "_PrimaryWorkflow");
            t.SetKeyword("_EMISSION_ON", emits);
            t.SetKeyword("_PARALLAX_ON", workflow != 1 ? HasTexture(t, "_HeightMap") : Int(t, "_PackedHeight") == 1);
            t.SetKeyword("_WORKFLOW_PACKED_ON", workflow == 1);
            t.SetKeyword("_WORKFLOW_SPECULAR_ON", workflow == 2);
            t.SetKeyword("_DETAIL_MAINTEX_ON", HasTexture(t, "_DetailMainTex"));
            t.SetKeyword("_DETAIL_NORMAL_ON", HasTexture(t, "_DetailNormalMap"));
            t.SetKeyword("_SUBSURFACE_ON", Int(t, "_Subsurface") == 1);
            t.SetKeyword("_BICUBIC_SAMPLING_ON", Int(t, "_BicubicSampling") == 1);
            t.SetKeyword("_LIGHTVOLUMES_ON", Int(t, "_LightVolumesToggle") == 1);
            t.SetKeyword("LTCGI", Int(t, "_LTCGI") == 1);
            t.SetKeyword("_REFLECTIONS_ON", Int(t, "_ReflectionsToggle") == 1 || Int(t, "_MirrorReflectionsToggle") == 1);
            t.SetKeyword("_SPECULAR_HIGHLIGHTS_ON", Int(t, "_SpecularHighlightsToggle") == 1);
            t.SetKeyword("_NORMALMAP_ON", HasTexture(t, "_NormalMap"));
            t.SetKeyword("_FILTERING_ON", Int(t, "_Filtering") == 1);
            t.SetKeyword("_GSAA_ON", Int(t, "_GSAAToggle") == 1);

            int blend = Mathf.Clamp(Int(t, "_BlendMode"), 0, 3), offset = Int(t, "_QueueOffset");
            if (t.Has("_AlphaToMask")) t.SetInt("_AlphaToMask", blend == 1 ? 1 : 0);
            switch (blend)
            {
                case 0: Blend(t, "Opaque", BlendMode.One, BlendMode.Zero, true); break;
                case 1: Blend(t, "TransparentCutout", BlendMode.One, BlendMode.Zero, true); break;
                case 2: Blend(t, "Transparent", BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, false); t.SetInt("_ZWrite", 0); break;
                default: Blend(t, "Transparent", BlendMode.One, BlendMode.OneMinusSrcAlpha, false); t.SetInt("_ZWrite", 0); break;
            }
            t.SetKeyword("_ALPHATEST_ON", blend == 1);
            t.SetKeyword("_ALPHABLEND_ON", blend == 2);
            t.SetKeyword("_ALPHAPREMULTIPLY_ON", blend == 3);
            t.SetPass("GrabPass", false);
            Call("StandardEditor", "OnAfterMaterialUpgraded", t.Material, true);
            return (blend == 0 ? 2000 : blend == 1 ? 2450 : 3000) + offset;
        }

        /// <summary>Mochie Glass: its blend modes (GlassEditor.SetBlendMode), then GlassEditor.OnAfterMaterialUpgraded for the keywords.</summary>
        public static int GlassSetup(IMaterialAccess t)
        {
            int blend = Mathf.Clamp(Int(t, "_BlendMode"), 0, 2), offset = Int(t, "_QueueOffset");
            switch (blend)
            {
                case 0: Blend(t, "Transparent", BlendMode.One, BlendMode.OneMinusSrcAlpha, false); t.SetInt("_ZWrite", 0); break;
                case 1: Blend(t, "Transparent", BlendMode.One, BlendMode.OneMinusSrcAlpha, false); t.SetInt("_ZWrite", 0); break;
                default: Blend(t, "Opaque", BlendMode.One, BlendMode.Zero, true); break;
            }
            t.SetPass("GrabPass", blend == 0);
            t.SetKeyword("_GRABPASS_ON", blend == 0);
            t.SetKeyword("_PREMULTIPLIED_ON", blend == 1);
            var flags = t.Material.globalIlluminationFlags;
            t.SetKeyword("_EMISSION_ON", (flags & MaterialGlobalIlluminationFlags.EmissiveIsBlack) == 0);
            t.SetKeyword("_WORKFLOW_PACKED_ON", Int(t, "_Workflow") == 1);
            t.SetKeyword("_NORMALMAP_ON", HasTexture(t, "_NormalMap"));
            t.SetKeyword("_REFLECTIONS_ON", Int(t, "_ReflectionsToggle") == 1);
            t.SetKeyword("_SPECULAR_HIGHLIGHTS_ON", Int(t, "_SpecularToggle") == 1);
            t.SetKeyword("_BICUBIC_SAMPLING_ON", Int(t, "_BicubicSampling") == 1);
            t.SetKeyword("_LIT_BASECOLOR_ON", Int(t, "_LitBaseColor") == 1);
            Call("GlassEditor", "OnAfterMaterialUpgraded", t.Material, true);
            return (blend == 2 ? 2000 : 3000) + offset;
        }

        /// <summary>Mochie Uber: UberEditor.ApplyMaterialSettings and SetBlendMode, which are private; Fade keeps the ZWrite it has, so the writer sets it.</summary>
        public static int UberSetup(IMaterialAccess t)
        {
            int render = Int(t, "_RenderMode", 1), workflow = Int(t, "_PBRWorkflow"), blend = Int(t, "_BlendMode");
            bool masking = Int(t, "_MaskingToggle") == 1;
            t.SetInt("_UseSmoothMap", HasTexture(t, "_SmoothnessMap") && workflow == 1 ? 1 : 0);
            t.SetInt("_UseMatcap1", HasTexture(t, "_Matcap1") ? 1 : 0);
            t.SetInt("_ATM", blend == 1 ? 1 : 0);
            t.SetInt("_OutlineCulling", Int(t, "_StencilToggle") == 1 ? 0 : 1);
            t.SetInt("_UseMetallicMap", workflow >= 3 || HasTexture(t, "_MetallicGlossMap") ? 1 : 0);
            t.SetInt("_UseSpecMap", workflow >= 3 || HasTexture(t, "_SpecGlossMap") ? 1 : 0);
            t.SetInt("_UseOcclusionMap", HasTexture(t, "_OcclusionMap") ? 1 : 0);
            t.SetInt("_UsingDetailAlbedo", HasTexture(t, "_DetailAlbedoMap") ? 1 : 0);
            t.SetInt("_UsingDetailRough", HasTexture(t, "_DetailRoughnessMap") ? 1 : 0);
            t.SetInt("_UsingDetailOcclusion", HasTexture(t, "_DetailOcclusionMap") ? 1 : 0);
            t.SetInt("_UsingDetailMetallic", HasTexture(t, "_DetailMetallic") ? 1 : 0);
            t.SetInt("_MatcapNormal0Toggle", HasTexture(t, "_MatcapNormal0") ? 1 : 0);
            t.SetInt("_MatcapNormal1Toggle", HasTexture(t, "_MatcapNormal1") ? 1 : 0);
            if (!HasTexture(t, workflow >= 3 ? "_PackedMap" : "_OcclusionMap")) t.SetInt("_AOFiltering", 0);
            bool lit = render > 0;
            int spec = Int(t, "_SpecularToggle"), specMode = Int(t, "_Specular");
            t.SetKeyword("_PACKED_WORKFLOW_ON", workflow >= 3 && lit);
            t.SetKeyword("_SPECULAR_WORKFLOW_ON", (workflow == 1 || workflow == 2) && lit);
            t.SetKeyword("_REFLECTIONS_ON", Int(t, "_ReflectionsToggle") == 1 && lit);
            t.SetKeyword("_SPECULAR_ON", spec == 1 && lit);
            t.SetKeyword("_SPECULAR_ANISO_ON", spec == 1 && specMode == 1 && lit);
            t.SetKeyword("_SPECULAR_COMBINED_ON", spec == 1 && specMode == 2 && lit);
            t.SetKeyword("_SPECULAR_TOON_ON", spec == 1 && specMode == 3 && lit);
            t.SetKeyword("_PACKED_MASKING_ON", masking && Int(t, "_MaskingMode") == 1);
            t.SetKeyword("_SEPARATE_MASKING_ON", masking && Int(t, "_MaskingMode") == 0);
            t.SetKeyword("_MASK_TRANSFORMS_ON", masking && Int(t, "_MaskingMode") == 0 && Int(t, "_EnableMaskTransform") == 1);
            t.SetKeyword("_SHADING_ON", render == 1);
            t.SetKeyword("_FILTERING_ON", Int(t, "_Filtering") == 1);
            t.SetKeyword("_POST_FILTERING_ON", Int(t, "_Filtering") == 1 && Int(t, "_PostFiltering") == 1);
            t.SetKeyword("_DETAIL_NORMALMAP_ON", HasTexture(t, "_DetailNormalMap") && lit);
            t.SetKeyword("_PARALLAXMAP_ON", (workflow < 3 ? HasTexture(t, "_ParallaxMap") : HasTexture(t, "_PackedMap") && Int(t, "_EnablePackedHeight") == 1) && lit);
            t.SetKeyword("_NORMALMAP_ON", HasTexture(t, "_BumpMap") && lit);
            t.SetKeyword("_EMISSION_ON", Int(t, "_EmissionToggle") == 1);
            t.SetKeyword("_PULSE_ON", Int(t, "_EmissionToggle") == 1 && Int(t, "_PulseToggle") == 1);
            t.SetKeyword("_ALPHATEST_ON", blend > 0 && blend < 4);
            t.SetKeyword("_ALPHABLEND_ON", blend == 4);
            t.SetKeyword("_ALPHAPREMULTIPLY_ON", blend == 5);
            t.SetKeyword("_MATCAP_ON", Int(t, "_MatcapToggle") == 1 && lit);
            t.SetKeyword("_RIM_ON", Int(t, "_RimLighting") == 1 && lit);
            t.SetKeyword("_ENVIRONMENT_RIM_ON", Int(t, "_EnvironmentRim") == 1 && lit);
            t.SetKeyword("_SUBSURFACE_ON", Int(t, "_Subsurface") == 1 && lit);
            t.SetKeyword("_LIGHTVOLUMES_PERLIGHT_ON", Int(t, "_LightVolumesToggle") == 1 && Int(t, "_LightVolumeSpecularity") == 2);
            switch (blend)
            {
                case 0: Blend(t, "Opaque", BlendMode.One, BlendMode.Zero, true); break;
                case 1: case 2: case 3: Blend(t, "TransparentCutout", BlendMode.One, BlendMode.Zero, true); break;
                case 4: Blend(t, "Transparent", BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, false); break;
                default: Blend(t, "Transparent", BlendMode.One, BlendMode.OneMinusSrcAlpha, false); t.SetInt("_ZWrite", 0); break;
            }
            t.SetTag("VRCFallback", Fallback(Int(t, "_VRCFallback", 1), blend));
            bool grab = Int(t, "_Refraction") == 1 && lit;
            t.SetPass("Always", grab);

            var type = Type.GetType("Mochie.UberEditor" + Assembly);
            if (type != null)
            {
                Call("UberEditor", "ApplyMaterialSettings", t.Material, true);
                Call("UberEditor", "SetBlendMode", t.Material, true);
            }
            return (blend == 0 ? 2000 : blend < 4 ? 2450 : 3000) + Int(t, "_QueueOffset");
        }

        /// <summary>The VRCFallback tag Uber gives: the kind, and the blend after it.</summary>
        public static string Fallback(int kind, int blend)
        {
            string[] names = { "Unlit", "Toon", "Particle", "Matcap", "Standard", "DoubleSided", "Hidden" };
            string tag = kind >= 0 && kind < names.Length ? names[kind] : "";
            if (kind == 6) return tag;
            return tag + (blend >= 1 && blend <= 3 ? "Cutout" : blend == 4 ? "Fade" : blend == 5 ? "Transparent" : "");
        }

        /// <summary>The kind of a VRCFallback tag, for _VRCFallback; −1 = none of them.</summary>
        public static int FallbackKind(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return -1;
            string[] names = { "Unlit", "Toon", "Particle", "Matcap", "Standard", "DoubleSided", "Hidden" };
            for (int i = names.Length - 1; i >= 0; i--) if (tag.StartsWith(names[i], StringComparison.Ordinal)) return i;
            return -1;
        }

        /// <summary>The GI flags a new material gets: without emission EmissiveIsBlack, which switches _EMISSION_ON off in StandardEditor.</summary>
        public static MaterialGlobalIlluminationFlags EmissionFlags(EmissionBlock emission)
        {
            if (emission == null) return MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            var flags = emission.gi & ~MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            return flags == MaterialGlobalIlluminationFlags.None ? BakedEmission : flags;
        }
    }
}
