using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>MToon of VRM: 1.0 (Built-in and URP) and 0.x. Only names, GUIDs and the formulas of their shaders are used, never UniVRM itself.
    /// Every texture goes with the ST of _MainTex; the render state and the keywords are set the way the validators of UniVRM do it (q6 §2.4, §2.5, §3.4).</summary>
    internal sealed class MToon : ShaderFamily
    {
        public const string One = "1.0", OneUrp = "1.0 URP", Zero = "0.x", SoulZero = "soulflame 0.x", SoulOne = "soulflame 1.0", SoulOneUrp = "soulflame 1.0 URP";
        public const string KeyOne = "mtoon1", KeyZero = "mtoon0";

        static VariantInfo V(string id, string name, string guid, string shader, PipelineMask pipelines, string compat, string group = null, bool main = false, bool write = true) => new VariantInfo
        {
            id = id, displayName = write ? name : null, shaderGuid = guid, shaderName = shader, pipelines = pipelines, compatKey = compat, group = group, isMain = main, canWrite = write
        };

        static readonly VariantInfo[] s_variants =
        {
            V(One, "MToon 1.0", "e0edbf68d81d1f340ae8b110086b7063", "VRM10/MToon10", PipelineMask.BuiltIn, KeyOne, "1.0", true),
            V(OneUrp, "MToon 1.0", "0781c64b7f2a1604ea6aa7e252080372", "VRM10/Universal Render Pipeline/MToon10", PipelineMask.Urp, KeyOne, "1.0", true),
            V(Zero, "MToon 0.x", "1a97144e4ad27a04aafd70f7b915cedb", "VRM/MToon", PipelineMask.BuiltIn, KeyZero),
            // Copies inside the VRM exporter of SoulFlame: read, never written.
            V(SoulZero, null, "c1f3a1091c958cd6939763f2e7187652", "Hidden/SoulFlame/UniVRM/VRM/MToon", PipelineMask.BuiltIn, KeyZero, write: false),
            V(SoulOne, null, "9a0b232793bcb1018b8e1925fc9f1085", "Hidden/SoulFlame/UniVRM/VRM10/MToon10", PipelineMask.BuiltIn, KeyOne, write: false),
            V(SoulOneUrp, null, "b27b01898be60bc13f98651c5f542d03", "Hidden/SoulFlame/UniVRM/VRM10/Universal Render Pipeline/MToon10", PipelineMask.Urp, KeyOne, write: false)
        };

        public override string Id => "mtoon";
        public override string DisplayName => "MToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 50;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_ShadingToonyFactor", "_ShadeToony" };

        public override VariantInfo Recognize(string shader, Func<string, string> mark)
        {
            bool one = mark("_ShadingToonyFactor") != null;
            if (!one && mark("_ShadeToony") == null) return null;
            bool urp = shader.IndexOf("Universal Render Pipeline", StringComparison.Ordinal) >= 0;
            return new VariantInfo { displayName = shader, compatKey = one ? KeyOne : KeyZero, pipelines = urp ? PipelineMask.Urp : PipelineMask.BuiltIn };
        }

        /// <summary>1.0 and 0.x have other names and other formulas.</summary>
        public bool IsOne(string variant) => Variant(variant)?.compatKey != KeyZero;
        public bool IsUrp(string variant) => (Variant(variant)?.pipelines & PipelineMask.Urp) != 0;

        /// <summary>Only _EmissionColor is HDR in both. _RimColor is HDR in 0.x only: the reader says that itself when the shader is gone.</summary>
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_EmissionColor" ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            string key = Variant(detected.variant)?.compatKey ?? detected.compatKey;
            bool one = key == KeyOne || key == null && source.Has("_ShadingToonyFactor");
            new MToonReader(source, result, one).Read();
        }

        /// <summary>The one asked for, or of its group the one for the pipeline. Without a choice: URP → 1.0 URP; Built-in → 1.0, then 0.x. Then whatever is there.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var all = Variants().Concat(ShaderFamilies.Installed(this)).Where(v => v.canWrite).Distinct().ToList();
            var asked = Variant(options.variant);
            if (asked != null && !asked.canWrite) asked = null;
            var now = ActivePipeline.Current;
            var first = asked != null ? new[] { asked }.Concat(all.Where(v => v != asked && v.Group == asked.Group))
                : (now == PipelineMask.Urp ? new[] { OneUrp } : new[] { One, Zero }).Select(id => Variant(id));
            var order = first.Concat(asked == null ? all : Enumerable.Empty<VariantInfo>()).Where(v => v != null).ToList();
            foreach (var v in order.Where(v => now == PipelineMask.None || (v.pipelines & now) != 0).Concat(order))
            {
                var shader = v.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) =>
            new MToonWriter(model, target, IsOne(variant), IsUrp(variant), options, result).Write();

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) =>
            new MToonWriter(new MaterialModel { mainUv = LilUv.Of(target, "_MainTex") }, target, IsOne(variant), IsUrp(variant), new WriteOptions { allowBake = false }, new WriteResult()).DarkEmission(dark);

        /// <summary>Same version: the values go over as they are, then the render state and the keywords are set from them, as the inspector would. The queue stays.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            bool one = IsOne(variant);
            int queue = native.renderQueue;
            result.finish = t =>
            {
                if (one) MToonState.One(t); else MToonState.Zero(t);
                if (queue >= 0) t.SetQueue(queue);
            };
            if (IsUrp(variant) && target.GetInt("_OutlineWidthMode", 0) != 0) result.report.Add(MToonState.OutlineFeature());
            return true;
        }

        public override TargetCaps Caps(string variant)
        {
            bool one = IsOne(variant ?? One);
            var caps = new TargetCaps { layers = 0, matcaps = 1, rims = 1, emissions = 1, shadeSteps = 1 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, MainUvMotion, SurfaceCutout, SurfaceTransparent, SurfaceCull, BaseMap, BaseColor, NormalMap, ShadeStep1, ShadeColorAlbedo, ShadeColorMap, ShadeBorderMap,
                MatcapAfter, MatcapUnlit, ModelField.Rim, RimUnlit, RimMask, ModelField.Emission, ModelField.Outline, OutlineMask, OutlineUnlit, VrcFallback);
            Add(WriteCap.Approx, SurfaceQueue, LightingUnlit, LightingFlat, ShadeStep2, ShadeStep3, ShadeRamp, MatcapBefore, RimEdge, OutlineMap, OutlineAlbedoTint);
            Add(WriteCap.Bake, TexOwnTiling, SurfacePremultipliedTexture, BaseAdjust, AlphaMask, Layers, LayerBlend, LayerDecal, DetailAlbedo, ShadeStrengthMask, EmissionMask, EmissionOwnUv);
            if (one)
            {
                Add(WriteCap.Exact, LightingLambert, ModelField.Matcap, MatcapMask, OutlineScreen);
                return caps;
            }
            // 0.x: the light can be gray, the MatCap has no color, mask or light, and the color never gets brighter than the texture.
            Add(WriteCap.Exact, LightingMonochrome);
            Add(WriteCap.Approx, LightingLambert, OutlineScreen);
            Add(WriteCap.Bake, ModelField.Matcap);
            return caps;
        }
    }

    /// <summary>What the validators of UniVRM set from the values a material has (MToon10 MToonValidator; MToon 0.x UtilsSetter.ValidateProperties): render state and keywords.
    /// They return the queue of the mode; the writer sets the queue itself, last.</summary>
    internal static class MToonState
    {
        public const string Tag = "RenderType";

        static bool Has(IMaterialAccess t, string property) => t.GetTexture(property, TexRole.Data, UvBase.Raw, false)?.texture != null;

        /// <summary>The standard queue of a mode; renderQueue − this is the offset. Transparent with ZWrite starts at 2501.</summary>
        public static int Queue(SurfaceMode mode, bool zWrite) => mode == SurfaceMode.Opaque ? 2000 : mode == SurfaceMode.Cutout ? 2450 : zWrite ? 2501 : 3000;

        /// <summary>The offsets the inspector keeps: 1.0 has 10 levels, 0.x 50.</summary>
        public static Vector2Int Offsets(SurfaceMode mode, bool zWrite, bool one)
        {
            int span = one ? 9 : 49;
            return mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout ? Vector2Int.zero : zWrite ? new Vector2Int(0, span) : new Vector2Int(-span, 0);
        }

        static void Blend(IMaterialAccess t, string prefix, int mode, bool zWrite)
        {
            bool blends = mode >= 2;
            t.SetTag(Tag, mode == 0 ? "Opaque" : mode == 1 ? "TransparentCutout" : "Transparent");
            t.SetInt(prefix + "SrcBlend", (int)(blends ? BlendMode.SrcAlpha : BlendMode.One));
            t.SetInt(prefix + "DstBlend", (int)(blends ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
            t.SetInt(prefix + "ZWrite", !blends || zWrite ? 1 : 0);
            t.SetInt(prefix + "AlphaToMask", mode == 1 ? 1 : 0);
            t.SetKeyword("_ALPHATEST_ON", mode == 1);
            t.SetKeyword("_ALPHABLEND_ON", blends);
            t.SetKeyword("_ALPHAPREMULTIPLY_ON", false);
        }

        public static int One(IMaterialAccess t)
        {
            int alpha = Mathf.Clamp(t.GetInt("_AlphaMode", 0), 0, 2);
            bool zWrite = t.GetInt("_TransparentWithZWrite", 0) != 0;
            Blend(t, "_M_", alpha, zWrite);
            t.SetInt("_M_CullMode", t.GetInt("_DoubleSided", 0) != 0 ? (int)CullMode.Off : (int)CullMode.Back);
            var mode = alpha == 0 ? SurfaceMode.Opaque : alpha == 1 ? SurfaceMode.Cutout : SurfaceMode.Transparent;
            var range = Offsets(mode, zWrite, true);
            int offset = Mathf.Clamp(t.GetInt("_RenderQueueOffset", 0), range.x, range.y);
            t.SetInt("_RenderQueueOffset", offset);
            t.SetKeyword("_NORMALMAP", Has(t, "_BumpMap"));
            t.SetKeyword("_MTOON_EMISSIVEMAP", Has(t, "_EmissionMap"));
            t.SetKeyword("_MTOON_RIMMAP", Has(t, "_MatcapTex") || Has(t, "_RimTex"));
            t.SetKeyword("_MTOON_PARAMETERMAP", Has(t, "_ShadingShiftTex") || Has(t, "_OutlineWidthTex") || Has(t, "_UvAnimMaskTex"));
            int outline = t.GetInt("_OutlineWidthMode", 0);
            t.SetKeyword("_MTOON_OUTLINE_WORLD", outline == 1);
            t.SetKeyword("_MTOON_OUTLINE_SCREEN", outline == 2);
            return Queue(mode, zWrite) + offset;
        }

        public static int Zero(IMaterialAccess t)
        {
            int blend = Mathf.Clamp(t.GetInt("_BlendMode", 0), 0, 3);
            Blend(t, "_", Mathf.Min(blend, 2), blend == 3);
            t.SetKeyword("_NORMALMAP", Has(t, "_BumpMap"));
            int width = t.GetInt("_OutlineWidthMode", 0), color = t.GetInt("_OutlineColorMode", 0);
            t.SetKeyword("MTOON_OUTLINE_WIDTH_WORLD", width == 1);
            t.SetKeyword("MTOON_OUTLINE_WIDTH_SCREEN", width == 2);
            t.SetKeyword("MTOON_OUTLINE_COLOR_FIXED", width != 0 && color == 0);
            t.SetKeyword("MTOON_OUTLINE_COLOR_MIXED", width != 0 && color == 1);
            int debug = t.GetInt("_DebugMode", 0);
            t.SetKeyword("MTOON_DEBUG_NORMAL", debug == 1);
            t.SetKeyword("MTOON_DEBUG_LITSHADERATE", debug == 2);
            var cull = (CullMode)t.GetInt("_CullMode", 2);
            t.SetInt("_OutlineCullMode", (int)(cull == CullMode.Front ? CullMode.Back : CullMode.Front));
            var mode = blend == 0 ? SurfaceMode.Opaque : blend == 1 ? SurfaceMode.Cutout : SurfaceMode.Transparent;
            return Queue(mode, blend == 3);
        }

        /// <summary>URP draws the outline of MToon 1.0 only through its renderer feature.</summary>
        public static ReportEntry OutlineFeature() => new ReportEntry { kind = ReportKind.Requirement, field = ModelField.Outline, code = "mtoonOutlineFeature" };
    }
}
