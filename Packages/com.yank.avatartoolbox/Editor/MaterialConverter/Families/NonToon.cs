using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>NonToon by lilxyzw, 0.3.0, and its fur shader. One shader does opaque, cutout and transparent; the outline is always there and only its width hides it.</summary>
    internal sealed class NonToon : ShaderFamily
    {
        public const string FamilyId = "nontoon", Plain = "nontoon", Fur = "nontoonfur";
        /// <summary>4×4 Bayer matrix that comes with NonToon. Any texture in the slot switches from clipping to dithering.</summary>
        public const string DitherPattern = "ca63d6526dd0e384cb73ad4140614dfd", FurNoise = "f624dd241e3c8b64194efa9380e19c3c";

        public const string Prefix = "_jp_lilxyzw_nontoon_";

        static readonly VariantInfo[] s_variants =
        {
            new VariantInfo { id = Plain, displayName = "NonToon", isMain = true, shaderGuid = "78361b0b760724141a2d2c09100cf00f", shaderName = "NonToon", compatKey = "nontoon", pipelines = PipelineMask.BuiltIn | PipelineMask.Urp, minUrpMajor = 17 },
            // Not in the menu: the model decides.
            new VariantInfo { id = Fur, shaderGuid = "ecae2da2bee224d439be859858777d00", shaderName = "NonToonFur", compatKey = "nontoon.fur", pipelines = PipelineMask.BuiltIn | PipelineMask.Urp, minUrpMajor = 17 }
        };

        public override string Id => FamilyId;
        public override string DisplayName => "NonToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 20;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;

        /// <summary>Modules can be switched off in the project settings of Shader Core; the shader then does not have their properties.</summary>
        public static string Of(string module, string property) => Prefix + module + "_" + property;

        /// <summary>Metres the shadow caster moves for 1 of _NTShadowBias: URP halves it (sc_common.hlsl).</summary>
        public static float ShadowBiasMetres => ActivePipeline.Current == PipelineMask.Urp ? 0.5f : 1f;

        /// <summary>The standard queue of a mode; the inspector sets the same.</summary>
        public static int StandardQueue(SurfaceMode mode, bool fur) =>
            fur ? 2450 : mode == SurfaceMode.Opaque ? 2000 : mode == SurfaceMode.Cutout ? 2450 : ActivePipeline.Current == PipelineMask.BuiltIn ? 2460 : 3000;

        /// <summary>Has an alpha channel, and something in it.</summary>
        public static bool HasHoles(TexInput tex) =>
            tex?.texture != null && Bake.ImportedAs.HasAlpha(tex.texture) && !(Bake.BakeDecision.Look.At(tex.texture).Constant(3) is float a && a > 0.998f);

        public override DetectResult Detect(IMaterialAccess source)
        {
            var found = base.Detect(source);
            if (found != null || source.ShaderName == null) return found;
            // A material that only exists in memory has no guid.
            var v = s_variants.FirstOrDefault(x => x.shaderName == source.ShaderName);
            return v == null ? null : new DetectResult { variant = v.id, compatKey = v.compatKey, evidence = "name" };
        }

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result) => new NonToonReader(source, result, detected.variant == Fur).Read();

        /// <summary>The family's row: fur where the material has fur. A shader that was chosen stays the one chosen.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            if (options.variant != null)
            {
                var chosen = Variant(options.variant)?.Load();
                variant = chosen != null ? options.variant : null;
                return chosen;
            }
            var fur = model.fur != null ? Variant(Fur).Load() : null;
            variant = fur != null ? Fur : Plain;
            return fur != null ? fur : Variant(Plain).Load();
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) =>
            new NonToonWriter(model, target, variant == Fur, options, result).Write();

        /// <summary>The channel of the shared mask that an effect reads; most of them read alpha by default.</summary>
        public override bool? KeepsInMapOnly(string property) => property.EndsWith("MaskChannel", System.StringComparison.Ordinal) ? true : (bool?)null;

        public override TargetCaps Caps(string variant)
        {
            var caps = new TargetCaps { layers = 4, matcaps = 2, rims = 1, emissions = 1, shadeSteps = 3 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, TexUvSet, SurfaceCutout, SurfaceTransparent, SurfaceCull, SurfaceQueue, BaseMap, NormalMap, ShadeRamp, ShadeSdf, Matcap, MatcapAfter, RimShade,
                ModelField.Outline, OutlineAlbedoTint, OutlineDepthOffset, VrcFallback);
            Add(WriteCap.Approx, SurfaceAdditive, SurfaceMultiply, SurfaceStencil, SurfaceDither, Layers, LayerBlend, NormalSecond, DetailAlbedo, PbrSmoothness, PbrHighlight, BlinnPhong, LightingFlat, LightingLambert, LightingUnlit, LightingMinMax, LightingReceiveShadow,
                ShadeStep1, ShadeStep2, ShadeStep3, ShadeColorAlbedo, ShadeColorMap, ShadeStrengthMask, ShadeBorderTint, ToonSpec, HairSpec, MatcapBlend, MatcapBefore, MatcapUnlit, MatcapMask, Rim, RimEdge, RimMask, Backlight,
                Emission, EmissionMask, OutlineMap, OutlineScreen, OutlineVertexColor, DistanceFade, ModelField.Fur);
            Add(WriteCap.Bake, MainUvTiling, TexOwnTiling, SurfacePremultipliedTexture, BaseColor, BaseAdjust, AlphaMask, LayerDecal, Occlusion, EmissionOwnUv);
            if (variant != Fur) return caps;
            // Its render states are fixed, and it has no outline.
            foreach (var f in new[] { SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceDither, AlphaMask, ModelField.Outline, OutlineMap, OutlineAlbedoTint, OutlineScreen, OutlineVertexColor, OutlineDepthOffset }) caps.fields.Remove(f);
            return caps;
        }
    }

    /// <summary>NonToon pushes its outline along a normal that is not normalized (sc_common.hlsl): on the screen its width is divided by the scale of the object, where that of other shaders is multiplied.
    /// Measured by the lead on spheres scaled .4, 1 and 2 (HANDOFF task 6).</summary>
    internal static class NonToonScale
    {
        /// <summary>The scale of the objects that use the material, and whether they differ.</summary>
        internal static readonly Func<MaterialModel, (float scale, bool mixed)> FromSource = m => (m.source.objectScale, m.source.objectScaleMixed);
        /// <summary>Tests put a fake one here, and FromSource back.</summary>
        internal static Func<MaterialModel, (float scale, bool mixed)> Of = FromSource;

        /// <summary>For the conversion item: of the renderers among the users, the middle one. A SkinnedMeshRenderer counts as 1, and so do all but MeshRenderer.
        /// mixed = they differ by more than 1 %, or one is stretched (its width then depends on the direction). 1 when no renderer uses it.</summary>
        public static float FromUsers(IEnumerable<MaterialUser> users, out bool mixed)
        {
            mixed = false;
            var scales = new List<float>();
            foreach (var user in users)
            {
                if (!(user.owner is Renderer renderer) || renderer == null) continue;
                if (!(renderer is MeshRenderer)) { scales.Add(1f); continue; }
                var s = renderer.transform.lossyScale;
                float x = Mathf.Abs(s.x), y = Mathf.Abs(s.y), z = Mathf.Abs(s.z), low = Mathf.Min(x, Mathf.Min(y, z)), high = Mathf.Max(x, Mathf.Max(y, z));
                if (!(low > 0f)) continue;
                mixed |= high > low * 1.01f;
                scales.Add(Mathf.Pow(x * y * z, 1f / 3f));
            }
            if (scales.Count == 0) return 1f;
            scales.Sort();
            float middle = scales[(scales.Count - 1) / 2];
            mixed |= scales.Any(v => Mathf.Abs(v - middle) > middle * 0.01f);
            return middle;
        }
    }

    /// <summary>The rim light is more than a ramp between two borders. With f = fresnel and r = how far f is from low to top it is r · sat(f + sat(10r − 9)), and in a linear project the square of that.
    /// The light stays weak for long: between .6 and .9 it is at one half only at .85. Other shaders have an exponent for that.</summary>
    internal static class NonToonRim
    {
        /// <summary>The fresnel at which the light is at one half.</summary>
        public static float Half(float low, float top) => Where(low, top, f => Light(f, low, top) > 0.5f);

        static float Light(float f, float low, float top)
        {
            float r = Mathf.Clamp01((f - low) / Mathf.Max(top - low, 1e-5f)), v = r * Mathf.Clamp01(f + Mathf.Clamp01(10f * r - 9f));
            return PropertyEncoding.IsGammaProject ? v : v * v;
        }

        /// <summary>The same as a ramp from min to max over f^power: start, middle and end are where they were, or at least the last two.</summary>
        public static void ToRamp(float low, float top, out float power, out float min, out float max)
        {
            float half = Half(low, top), start = Mathf.Max(low, 0f);
            // Above that the numbers get too small for the sliders of other shaders.
            float most = top >= 1f ? 16f : Mathf.Clamp(Mathf.Log(0.05f) / Mathf.Log(Mathf.Max(top, 1e-3f)), 1f, 16f);
            power = Where(1f, most, p => 2f * Mathf.Pow(half, p) < Mathf.Pow(start, p) + Mathf.Pow(top, p));
            max = Mathf.Pow(top, power); min = 2f * Mathf.Pow(half, power) - max;
        }

        /// <summary>The other way round, from the fresnel at the middle and at the end.</summary>
        public static void FromRamp(float half, ref float top, out float low)
        {
            float end = top = Mathf.Max(top, half);
            low = 0f;
            if (Half(0f, end) < half) low = Where(0f, end, x => Half(x, end) > half);
            // So early it can't be one half with this end.
            else top = Where(half, end, x => Half(0f, x) > half);
            // A hard edge would divide by 0.
            low = Mathf.Min(low, top - 0.01f);
        }

        /// <summary>From where on it is so; it changes once from low to high.</summary>
        static float Where(float low, float high, System.Func<float, bool> yes)
        {
            for (int i = 0; i < 30; i++) { float middle = (low + high) / 2f; if (yes(middle)) high = middle; else low = middle; }
            return high;
        }
    }
}
