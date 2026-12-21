using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class PotaToonWriter
    {
        // ── Eye ──

        /// <summary>(main color + highlight) × main light × exposure: no N·L, no shadow, no normal and no effects (q8 §B4).</summary>
        void EyeLight()
        {
            var l = m.lighting;
            t.SetFloat("_Exposure", 1f);
            t.SetFloat("_MinIntensity", Mathf.Clamp01(l.min ?? 0f));
            t.SetInt("_UseHiLight", 0);
            if (l.model == LightingModel.Flat) Kept(F.LightingFlat, null, "_MinIntensity");
            else Near(l.model == LightingModel.Unlit ? F.LightingUnlit : l.model == LightingModel.Toon ? F.ShadeStep1 : F.LightingLambert, null, null, "shadingClose");
            if (l.min != null) Near(F.LightingMinMax, nameof(LightingBlock.min), "_MinIntensity", "minLight");
            LostIf(m.normal?.first != null, F.NormalMap);
            LostIf(m.normal?.second != null, F.NormalSecond);
            if (m.shade != null && l.model == LightingModel.Toon) ShadeLoss(m.shade);
            for (int i = 0; i < m.matcaps.Count; i++) Lost(F.Matcap, null, i);
            for (int i = 0; i < m.rims.Count; i++) Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i);
        }

        // ── Gem ──

        /// <summary>Glass that shows its refraction (q8 §B9): base strength 1, the light through it from the opacity, the color of the refraction as what it absorbs, the custom gem type.</summary>
        void GemBody()
        {
            var p = m.pbr; var r = m.refraction; var b = m.baseColor;
            t.SetInt("_GemType", 7);
            Receive(m.lighting.receiveShadow);
            float smooth = p == null ? 0.8f : p.smoothness.IsConstant ? p.smoothness.Constant : Middle(p.smoothness);
            t.SetFloat("_Roughness", Mathf.Clamp01(1f - smooth));
            if (p == null) Near(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness", "shadingClose");
            else if (p.smoothness.IsConstant) Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness");
            else Near(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness", "average");

            // Shine is a refractive index from 1.02 to 2.42; F0 = ((n − 1)/(n + 1))².
            float f0 = Mathf.Clamp(p?.reflectance ?? 0.04f, 0f, 0.95f), root = Mathf.Sqrt(f0), ior = (1f + root) / (1f - root);
            float shine = (ior - 1.02f) / 1.4f;
            t.SetFloat("_GemShine", Mathf.Clamp01(shine));
            if (p != null) { if (shine < 0f || shine > 1f) Near(F.PbrReflectance, nameof(PbrBlock.reflectance), "_GemShine", "clamped"); else Kept(F.PbrReflectance, nameof(PbrBlock.reflectance), "_GemShine"); }
            var coat = p?.clearCoat;
            t.SetFloat("_ClearcoatIntensity", coat == null ? 0f : Mathf.Clamp01(Middle(coat.strength)));
            if (coat != null)
            {
                t.SetFloat("_ClearcoatRoughness", Mathf.Clamp01(1f - Middle(coat.smoothness)));
                if (coat.strength.IsConstant && coat.smoothness.IsConstant) Kept(F.PbrClearCoat, nameof(PbrBlock.clearCoat), "_ClearcoatIntensity"); else Near(F.PbrClearCoat, nameof(PbrBlock.clearCoat), "_ClearcoatIntensity", "average");
            }
            if (p != null)
            {
                LostIf(p.workflow == PbrWorkflow.Metallic && !(p.metallic.IsConstant && p.metallic.Constant == 0f), F.PbrMetallic);
                LostIf(p.sheen != null, F.PbrSheen);
                LostIf(p.subsurface != null, F.PbrSubsurface);
                LostIf(p.anisotropy != 0f, F.PbrAnisotropy);
                LostIf(p.cubemap != null, F.PbrCubemap);
            }

            // The opacity becomes the light that goes through; alpha itself stays 1.
            t.SetFloat("_BaseStrength", 1f);
            float transmission = (1f - b.opacity) / (0.9f * (0.45f + 0.55f * (1f - f0)));
            t.SetFloat("_TransmissionStrength", Mathf.Clamp01(transmission));
            _opaqueBase = true;
            if (b.opacity < 1f) Near(F.SurfaceTransparent, nameof(BaseBlock.opacity), "_TransmissionStrength", "refractionClose");
            var color = r?.color ?? ColorValue.White;
            t.SetFloat("_Thickness", 1f);
            t.SetColor("_AbsorptionColor", new ColorValue(-Mathf.Log(Mathf.Max(color.r, 1e-3f)), -Mathf.Log(Mathf.Max(color.g, 1e-3f)), -Mathf.Log(Mathf.Max(color.b, 1e-3f))), 1f);
            t.SetFloat("_RefractionStrength", r == null ? 0f : Mathf.Clamp(r.strength, -1f, 1f));
            t.SetFloat("_RefractionFresnelPower", r == null ? 1f : Mathf.Clamp(r.fresnelPower, 0.01f, 10f));
            t.SetFloat("_RefractionBlurWeight", r == null ? 0f : Mathf.Clamp01(r.blur));
            if (r != null) Near(F.Refraction, nameof(RefractionBlock.strength), "_RefractionStrength", "refractionClose");
            var g = m.gem;
            if (g != null)
            {
                t.SetFloat("_ChromaticAberration", Mathf.Clamp01(g.chromaticAberration));
                t.SetFloat("_ParticleLoop", Mathf.Clamp(g.particleLoop, 1f, 32f));
                float intensity = Mathf.Min(1f, g.particleColor.Max);
                t.SetFloat("_ParticleIntensity", intensity);
                t.SetColor("_ParticleColor", intensity > 0f ? g.particleColor * (1f / intensity) : ColorValue.White, 1f);
                Near(F.Gem, nameof(GemBlock.particleColor), "_ParticleColor", "refractionClose");
            }
            // Diffuse is N·L times the base strength, not a toon border.
            if (m.lighting.model == LightingModel.Toon) Near(F.ShadeStep1, null, null, "shadingClose");
            ShadeLoss(m.shade, null);
        }

        bool _opaqueBase;                                          // Gem: the opacity went into the light through it

        // ── Fur ──

        /// <summary>Only Cutout (1) and Transparent (3), and the body is always opaque: Transparent only fades the tips (q8 §B6).</summary>
        void FurSurface()
        {
            var s = m.surface;
            bool transparent = _mode != SurfaceMode.Opaque && _mode != SurfaceMode.Cutout;
            _surface = transparent ? 3 : 1;
            t.SetInt("_SurfaceType", _surface);
            t.SetFloat("_AlphaClip", s.cutoff != null ? 1f : 0f);
            t.SetFloat("_Cutoff", Mathf.Clamp01(s.cutoff ?? 0.5f));
            if (s.cutoff != null) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff");
            t.SetInt("_Blend", 0);
            if (transparent) Near(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SurfaceType", "furClose");
            t.SetInt("_Cull", (int)s.cull);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            LostIf(s.stencil != null && !s.stencil.IsDefault, F.SurfaceStencil);
            Queue(s.queueOffset, PotaToonState.Range(_surface, true), transparent ? 3000 : 2450);
            CommonLoss(s);
        }

        void FurBody()
        {
            var f = m.fur;
            t.SetColor("_FurTipColor", ColorValue.White, 1f);
            LostIf(m.alpha != null, F.AlphaMask);
            LostIf(m.normal?.first != null, F.NormalMap);
            LostIf(m.normal?.second != null, F.NormalSecond);
            for (int i = 0; i < m.matcaps.Count; i++) Lost(F.Matcap, null, i);
            if (f == null) return;
            t.SetFloat("_FurLength", f.length);
            var direction = f.direction == Vector3.zero ? Vector3.forward : f.direction.normalized;
            t.SetVector("_FurDirection", new Vector4(direction.x, direction.y, direction.z, 0f));
            Near(F.Fur, nameof(FurBlock.length), "_FurLength", "furClose");
            t.SetFloat("_FurGravity", Mathf.Clamp01(f.gravity));
            t.SetFloat("_FurOcclusion", Mathf.Clamp01(f.occlusion));
            int quality = Mathf.Clamp(f.density, 1, 3);
            var preset = PotaToonState.FurPreset(quality);
            t.SetInt("_FurQuality", quality);
            t.SetFloat("_FurDensity", preset.density); t.SetFloat("_FurThickness", preset.thickness); t.SetFloat("_FurHairCount", preset.hairs);

            // RG = direction × 2 − 1 on the main texture's ST; lilToon's is a normal map.
            var dir = Live(f.directionMap);
            t.SetFloat("_FurDirectionStrength", 0f);
            if (dir != null)
            {
                if (dir.role == TexRole.Data && OnMain(dir)) { t.SetTexture("_FurDirectionMap", dir); t.SetFloat("_FurDirectionStrength", Mathf.Clamp(f.directionStrength, 0f, 2f)); Kept(F.Fur, nameof(FurBlock.directionMap), "_FurDirectionMap"); }
                else Lost(F.Fur, nameof(FurBlock.directionMap));
            }
            var length = Live(f.lengthMask);
            if (length != null && !length.IsConstant) Mask(length, "_FurLengthMask", true, null, null, 0, F.Fur, nameof(FurBlock.lengthMask));
            else if (length != null) t.SetFloat("_FurLength", f.length * length.Constant);
            FurMask(Live(f.mask));
            LostIf(Live(f.noise) != null && !f.noise.IsConstant, F.Fur, nameof(FurBlock.noise));
            LostIf(f.randomize > 0f, F.Fur, nameof(FurBlock.randomize));
        }

        /// <summary>Sampled on the first UV set with the main texture's ST.</summary>
        bool OnMain(TexInput tex) => tex.uv == UvSource.Uv0 && tex.slice < 0 && Same(BakeJobs.UvMatrix(tex, _uv), _uvMatrix);

        /// <summary>Where there is fur: R, on the main texture's ST.</summary>
        void FurMask(ScalarInput mask)
        {
            if (mask == null || mask.IsConstant) return;
            if (mask.SingleChannel == 0 && mask.scale == 1f && mask.offset == 0f && mask.times == null && OnMain(mask.tex)) { t.SetTexture("_FurMask", mask.tex); Kept(F.Fur, nameof(FurBlock.mask), "_FurMask"); return; }
            if (!OneUv(mask, UvSource.Uv0)) { Lost(F.Fur, nameof(FurBlock.mask), code: "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, F.Fur, nameof(FurBlock.mask), "_FurMask"); return; }
            Bake(BakeJobs.Pack(mask, null, null, null, _uv, _uvMatrix), "_FurMask", BakeKinds.Masks, F.Fur, -1, ColorWriteMask.Red, null);
            Add(Grade.Baked, F.Fur, nameof(FurBlock.mask), "_FurMask", null, -1);
        }
    }
}
