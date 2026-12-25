using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>HDRP's Lit and Lit Tessellation; LayeredLit only as a source, by its main layer. HDRP Unlit is in the Unlit family. Without HDRP installed every variant is Not Installed.</summary>
    internal sealed class UnityHdrp : UnityFamily
    {
        const string Lit = "lit", Tessellation = "littessellation", Layered = "layeredlit", LayeredTessellation = "layeredlittessellation";
        const PipelineMask H = PipelineMask.Hdrp;

        public override string Id => "hdrp";
        public override string DisplayName => "HDRP";
        public override int Order => 3;

        static readonly VariantInfo[] s_variants =
        {
            new VariantInfo { id = Lit, displayName = "Lit", isMain = true, shaderGuid = "6e4ae4064600d784cac1e41a9e6f2e59", shaderName = "HDRP/Lit", compatKey = "hdrp.lit", pipelines = H },
            new VariantInfo { id = Tessellation, displayName = "Lit Tessellation", shaderGuid = "756bac9090102564582875f4c7e30202", shaderName = "HDRP/LitTessellation", compatKey = "hdrp.lit", pipelines = H },
            Source(Layered, "81d02e8644315b742b154842a3a2f98c", "HDRP/LayeredLit", "hdrp.layeredlit"),
            Source(LayeredTessellation, "eab0538d9d5746246806a9611c04ac4d", "HDRP/LayeredLitTessellation", "hdrp.layeredlit"),
            Source("decal", "1d64af84bdc970c4fae0c1e06dd95b73", "HDRP/Decal"),
            Source("axf", "6510c57cccce5674092bdc0dd1ae98c1", "HDRP/AxF"),
            Source("terrainlit", "eb607f5e8fc16e140b732f33d26c8c31", "HDRP/TerrainLit"),
            Source("eye", "bcebc9ce27c38914ab465c3189313b56", null), Source("hair", "384d88ff5b296a44b89f1fb2d4442c01", null), Source("water", "3fda5e465882bec4d8e64161b681806c", null)
        };

        static VariantInfo Source(string id, string guid, string shader, string compat = null) => new VariantInfo { id = id, shaderGuid = guid, shaderName = shader, compatKey = compat, pipelines = H, canWrite = false };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override ShaderPropertyFlags SavedFlags(string property) => property == "_EmissiveColor" ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        static readonly TargetCaps s_caps = Can(1,
            new[] { MainUvTiling, TexOwnTiling, TexUvSet, SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceCull, SurfaceFlipBackNormal, BaseMap, BaseColor,
                NormalMap, ModelField.Occlusion, PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrFadeSplit, LightingLambert, ModelField.Emission, EmissionOwnUv },
            new[] { SurfaceQueue, ModelField.Height, PbrClearCoat, PbrAnisotropy, BlinnPhong },
            new[] { BaseAdjust, AlphaMask, ModelField.Layers, ModelField.LayerBlend, LayerDecal, NormalSecond, DetailAlbedo, PbrReflectance, EmissionMask });

        public override TargetCaps Caps(string variant) => Variant(variant)?.canWrite == false ? new TargetCaps() : s_caps;
        public override bool AfterSave(MaterialModel model, string variant, Material saved) => HdrpSurface.AfterSave(model, saved);

        /// <summary>Marks a file that was written over as made by the installed HDRP, so that its import does not upgrade it as an old one. See <see cref="HdrpSurface.StampVersion"/>.</summary>
        public static bool StampVersion(Material savedAsset) => HdrpSurface.StampVersion(savedAsset);

        // ── Reading ──

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            string variant = detected.variant ?? Lit;
            bool layered = variant == Layered || variant == LayeredTessellation;
            if (variant != Lit && variant != Tessellation && !layered) { ShaderFamilies.Generic.Read(source, detected, result); return; }
            var r = new UnityReader(source, result); var m = r.model;
            // LayeredLit: the names of the main layer end in 0.
            string n = layered ? "0" : "";
            if (layered && source.GetInt("_LayerCount", 2) > 1) r.Warn("hdrpMainLayer", "_LayerCount");

            int uvBase = source.GetInt("_UVBase" + n, 0);
            var set = uvBase <= 3 ? (UvSource)uvBase : UvSource.World;
            TexInput OnBase(TexInput t) { if (t != null) t.uv = set; return t; }
            r.Base("_BaseColorMap" + n, "_BaseColor" + n);
            OnBase(m.baseColor.map);
            if (uvBase != 0) r.Note(TexUvSet, null, "_UVBase" + n);
            HdrpSurface.ReadRemap(r, n, true);

            ReadShine(r, n, OnBase);
            if (source.GetInt("_NormalMapSpace" + n, 0) != 0) m.extra.unsupported.Add(new FeatureNote { id = "objectSpaceNormal", property = "_NormalMapSpace" + n });
            else
            {
                var map = OnBase(r.Map("_NormalMap" + n, TexRole.Normal, NormalMap, nameof(NormalLayer.map)));
                if (map != null) r.Normals().first = new NormalLayer { map = map, scale = r.Number("_NormalScale" + n, 1f, NormalMap, nameof(NormalLayer.scale)) };
                if (source.GetTexture("_BentNormalMap" + n, TexRole.Normal, UvBase.Main, false) != null) m.extra.unsupported.Add(new FeatureNote { id = "bentNormal", property = "_BentNormalMap" + n });
            }
            ReadDetail(r, n, OnBase);
            ReadHeight(r, n, OnBase);
            if (m.normal != null) m.normal.srpScale = true;

            HdrpSurface.Read(r, true);
            HdrpSurface.ReadEmission(r, true, set);
            // HDRP turns the normal map on for a detail texture too.
            r.ExpectKeyword("_NORMALMAP" + n, m.normal?.first != null || m.detail != null, "_NormalMap" + n);
            r.ExpectKeyword("_ALPHATEST_ON", m.surface.cutoff != null, "_AlphaCutoffEnable");
        }

        /// <summary>Metallic or specular color, smoothness and occlusion: the numbers, or the remapped channels of the mask map.</summary>
        static void ReadShine(UnityReader r, string n, System.Func<TexInput, TexInput> onBase)
        {
            var s = r.source; var m = r.model;
            int id = s.GetInt("_MaterialID", 1);
            var pbr = m.pbr = new PbrBlock { workflow = id == 4 && n == "" ? PbrWorkflow.Specular : PbrWorkflow.Metallic };
            var mask = onBase(r.MapOrNumber("_MaskMap" + n, TexRole.Data, PbrSmoothness, nameof(PbrBlock.smoothness)));
            ScalarInput Channel(int channel, string remap, string number, float fallback, ModelField field, string member)
            {
                if (mask == null) { var c = ScalarInput.Const(r.Number(number + n, fallback, field, member)); c.sourceProperty = number + n; return c; }
                float min = r.Number(remap + "Min" + n, 0f, field, member), max = r.Number(remap + "Max" + n, 1f, field, member);
                return new ScalarInput { tex = mask, weights = Weights(channel), scale = max - min, offset = min, sourceProperty = remap + "Max" + n };
            }
            pbr.smoothness = Channel(3, "_SmoothnessRemap", "_Smoothness", 0.5f, PbrSmoothness, nameof(PbrBlock.smoothness));
            if (pbr.workflow == PbrWorkflow.Metallic) pbr.metallic = Channel(0, "_MetallicRemap", "_Metallic", 0f, PbrMetallic, nameof(PbrBlock.metallic));
            else
            {
                pbr.specularMap = onBase(r.MapOrNumber("_SpecularColorMap", TexRole.Color, PbrSpecularWorkflow, nameof(PbrBlock.specularMap)));
                pbr.specular = r.Color("_SpecularColor", ColorValue.White, PbrSpecularWorkflow, nameof(PbrBlock.specular));
                if (s.GetFloat("_EnergyConservingSpecularColor", 1f) == 0f) m.extra.unsupported.Add(new FeatureNote { id = "specularNoConservation", property = "_EnergyConservingSpecularColor" });
            }
            if (mask != null)
            {
                float min = s.GetFloat("_AORemapMin" + n, 0f), max = s.GetFloat("_AORemapMax" + n, 1f);
                if (min < 1f || max < 1f) { m.occlusion = new ScalarInput { tex = mask, weights = Weights(1), scale = max - min, offset = min, sourceProperty = "_AORemapMin" + n }; r.Note(ModelField.Occlusion, null, "_AORemapMin" + n); }
            }
            r.ExpectKeyword("_MASKMAP" + n, mask != null, "_MaskMap" + n);
            if (s.GetFloat("_EnableGeometricSpecularAA", 0f) != 0f) { pbr.specularAA = true; r.Note(PbrHighlight, nameof(PbrBlock.specularAA), "_EnableGeometricSpecularAA"); }
            if (n != "") return;

            switch (id)
            {
                case 2:
                    pbr.anisotropy = r.Number("_Anisotropy", 0f, PbrAnisotropy, nameof(PbrBlock.anisotropy));
                    if (s.GetTexture("_AnisotropyMap", TexRole.Data, UvBase.Main, false) != null) m.extra.unsupported.Add(new FeatureNote { id = "anisotropyMap", property = "_AnisotropyMap" });
                    break;
                case 3: m.extra.unsupported.Add(new FeatureNote { id = "iridescence", property = "_MaterialID" }); break;
                case 0: case 5:
                    // How far light goes and its color are in a diffusion profile, an asset of HDRP.
                    var amount = onBase(r.MapOrNumber("_SubsurfaceMaskMap", TexRole.Data, PbrSubsurface, nameof(SubsurfaceBlock.strength)));
                    float k = r.Number("_SubsurfaceMask", 1f, PbrSubsurface, nameof(SubsurfaceBlock.strength));
                    pbr.subsurface = new SubsurfaceBlock { strength = amount != null ? ScalarInput.From(amount, 0, k) : ScalarInput.Const(k) };
                    var thick = onBase(r.MapOrNumber("_ThicknessMap", TexRole.Data, PbrSubsurface, nameof(SubsurfaceBlock.thickness)));
                    if (thick != null) pbr.subsurface.thickness = ScalarInput.From(thick, 0);
                    m.extra.unsupported.Add(new FeatureNote { id = "subsurface", property = "_DiffusionProfileHash" });
                    break;
            }
            float coat = s.GetFloat("_CoatMask", 0f);
            var coatMap = onBase(s.GetTexture("_CoatMaskMap", TexRole.Data, UvBase.Main, false));
            if (coat > 0f)
            {
                r.Note(PbrClearCoat, nameof(ClearCoatBlock.strength), "_CoatMask");
                if (coatMap != null && !coatMap.IsMissing) r.Note(PbrClearCoat, "map", "_CoatMaskMap"); else coatMap = null;
                pbr.clearCoat = new ClearCoatBlock { strength = coatMap != null ? ScalarInput.From(coatMap, 0, coat) : ScalarInput.Const(coat) };
            }
        }

        static Vector4 Weights(int channel) { var w = Vector4.zero; w[channel] = 1f; return w; }

        /// <summary>R = albedo around .5, G and A = the normal, B = smoothness. The mask is the blue of the mask map, on the UV of the base.</summary>
        static void ReadDetail(UnityReader r, string n, System.Func<TexInput, TexInput> onBase)
        {
            var s = r.source; var m = r.model;
            var map = s.GetTexture("_DetailMap" + n, TexRole.Data, UvBase.Raw);
            if (map == null || map.IsMissing) return;
            int uv = s.GetInt("_UVDetail" + n, 0);
            map.uv = uv <= 3 ? (UvSource)uv : UvSource.World;
            if (uv != 0) r.Note(TexUvSet, null, "_UVDetail" + n);
            if (s.GetFloat("_LinkDetailsWithBase" + n, 1f) != 0f)
            {
                // HDRP: (uv · D + d) · B + b. The model: (uv · B + b) · D + d', so d' = d · B + b − b · D.
                var t = map.transform; Vector2 tiling = r.model.mainUv.tiling, offset = r.model.mainUv.offset;
                map.uvBase = UvBase.Main;
                t.offset = Vector2.Scale(t.offset, tiling) + offset - Vector2.Scale(offset, t.tiling);
            }
            if (!map.transform.IsIdentity) r.Note(TexOwnTiling, null, "_DetailMap" + n + "_ST");
            var maskMap = onBase(s.GetTexture("_MaskMap" + n, TexRole.Data, UvBase.Main, false));
            var mask = maskMap == null || maskMap.IsMissing ? null : ScalarInput.From(maskMap, 2);

            m.detail = new DetailBlock { albedo = map, mode = DetailMode.HdrpOverlay, mask = mask, strength = r.Number("_DetailAlbedoScale" + n, 1f, DetailAlbedo, nameof(DetailBlock.strength)) };
            r.Note(DetailAlbedo, nameof(DetailBlock.albedo), "_DetailMap" + n);
            if (mask != null) r.Note(DetailAlbedo, nameof(DetailBlock.mask), "_MaskMap" + n);
            if (s.GetFloat("_DetailSmoothnessScale" + n, 1f) != 0f) m.extra.unsupported.Add(new FeatureNote { id = "detailSmoothness", property = "_DetailSmoothnessScale" + n });
            float scale = s.GetFloat("_DetailNormalScale" + n, 1f);
            if (scale == 0f) return;
            var bumps = map.Clone(); bumps.role = TexRole.Normal; bumps.normalAG = true;
            var block = r.Normals();
            block.second = new NormalLayer { map = bumps, scale = r.Number("_DetailNormalScale" + n, 1f, NormalSecond, nameof(NormalLayer.scale)), mask = mask };
            block.secondBlend = NormalBlend.Rnm;
            block.secondMaskLerp = true;
            r.Note(NormalSecond, nameof(NormalLayer.map), "_DetailMap" + n);
        }

        /// <summary>Parallax occlusion: the top of the texture is the surface, and the depth is in centimeters (model.md §2.1). Moving vertices is not in the model.</summary>
        static void ReadHeight(UnityReader r, string n, System.Func<TexInput, TexInput> onBase)
        {
            var s = r.source;
            int mode = s.GetInt("_DisplacementMode", 0);
            var probe = mode == 0 ? null : s.GetTexture("_HeightMap" + n, TexRole.Data, UvBase.Main, false);
            if (probe == null || probe.IsMissing) return;
            if (mode != 2) { r.model.extra.unsupported.Add(new FeatureNote { id = mode == 3 ? "tessellation" : "heightVertex", property = "_DisplacementMode" }); return; }
            var map = onBase(r.Map("_HeightMap" + n, TexRole.Data, ModelField.Height, nameof(HeightBlock.map)));
            float cm = s.GetFloat("_HeightPoMAmplitude" + n, 2f);
            r.Note(ModelField.Height, nameof(HeightBlock.amplitude), "_HeightPoMAmplitude" + n, code: "heightClose");
            r.model.height = new HeightBlock { map = ScalarInput.From(map, 0), amplitude = cm / 100f, center = 1f, steepParallax = true };
        }

        // ── Writing ──

        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            variant = options.variant;
            // Keeps what the model does not show: a source of HDRP that moves vertices stays one.
            if (variant == null) variant = model.source.familyId == Id && model.source.variant != null && model.source.variant.EndsWith("tessellation") ? Tessellation : Lit;
            if (Variant(variant)?.canWrite != true) variant = Lit;
            return Variant(variant).Load();
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            Blending.Settle(model);
            var mode = HdrpSurface.ModeIn(UnityWriter.ModeOf(model));
            var remap = HdrpSurface.TakeRemap(model, true);
            var w = new UnityWriter(model, target, mode, options, result);
            var plan = w.PlanBase(false, false, false);
            var shine = w.Shines(UnityWriter.NeedsSpecular(model), plan, true);
            bool detail = Live(model.detail?.albedo) || Live(model.normal?.second?.map);
            w.WriteHdrpShine(shine, detail, model.detail?.mask ?? model.normal?.second?.mask);
            w.WriteHdrpCoat();
            w.WriteHdrpDetail();
            w.WriteHdrpHeight(variant == Tessellation);
            w.WriteBase(plan, "_BaseColorMap", "_BaseColor");
            if (remap is Vector2 range)
            {
                target.SetFloat("_AlphaRemapMin", range.x);
                target.SetFloat("_AlphaRemapMax", range.y);
                w.Kept(AlphaMask, nameof(AlphaBlock.scale), "_AlphaRemapMax");
            }
            w.Normal(true, "_NormalMap", "_NormalScale");
            w.WriteHdrpEmission(true);
            HdrpSurface.Write(w, true);
            w.LoseRest(true);
            w.LostIf(model.lighting.receiveShadow < 1f, LightingReceiveShadow);
            w.LostIf(model.extra.vrcFallback != null, VrcFallback);

            result.finish = t =>
            {
                HdrpSurface.Derive(t, model, true);
                t.Material.globalIlluminationFlags = EmissionFlags(w.emitted, false);
                HdrpSurface.Validate(t.Material);
                HdrpSurface.Insist(model, t.Material);
            };
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => UnityWriter.DarkHdrp(dark, target, true);

        static bool Live(TexInput t) => t != null && t.texture != null;

        /// <summary>The copy of an HDRP material is validated once more, as HDRP itself does with a new file.</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            int queue = native.renderQueue;
            result.finish = t =>
            {
                HdrpSurface.Validate(t.Material);
                if (queue >= 0) t.SetQueue(queue);
            };
            return true;
        }
    }
}
