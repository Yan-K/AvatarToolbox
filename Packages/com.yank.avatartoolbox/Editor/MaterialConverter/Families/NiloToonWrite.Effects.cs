using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class NiloToonWriter
    {
        // ── Highlights and reflections ──

        /// <summary>A highlight without reflections goes to NiloToon's own highlight; everything else to the Generic Reflection, which has lilToon's formula (q7 §7.1).</summary>
        void Shine()
        {
            var p = m.pbr;
            bool ownHighlight = p != null && p.environment <= 0f && p.highlight > 0f && p.metallic.IsConstant && p.metallic.Constant == 0f && p.cubemap == null && p.workflow == PbrWorkflow.Metallic;
            if (p != null && !ownHighlight) Generic(p);
            else if (ownHighlight) GgxHighlight(p);
            if (m.toonSpec != null && !_toonInGeneric) ToonHighlight(m.toonSpec, ownHighlight);
            if (m.blinnPhong is BlinnPhongBlock bp)
            {
                if (p != null || m.toonSpec != null) Lost(F.BlinnPhong);
                else
                {
                    t.SetFloat("_UseGGXDirectSpecular", 1f);
                    t.SetFloat("_Smoothness", Mathf.Clamp01((Mathf.Log(Mathf.Max(bp.exponent, 2f), 2f) - 1f) / 10f));
                    t.SetColor("_SpecularColor", bp.color, 1f);
                    t.SetFloat("_SpecularIntensity", bp.gloss.IsConstant ? bp.gloss.Constant : 1f);
                    t.SetFloat("_UseSpecular", 1f);
                    Near(F.BlinnPhong, null, "_UseSpecular", "simpleLight");
                }
            }
            if (m.hairSpec is HairSpecBlock hair)
            {
                t.SetColor("_HairStrandSpecularMainColor", hair.color, 1f);
                t.SetFloat("_HairStrandSpecularOverallIntensity", 1f);
                t.SetFloat("_HairStrandSpecularMainIntensity", hair.strength);
                t.SetFloat("_HairStrandSpecularMainExponent", Mathf.Clamp(hair.exponent, 0f, 1000f));
                t.SetFloat("_HairStrandSpecularShapeShift", Mathf.Clamp(hair.shift, 0f, 0.1f));
                t.SetFloat("_UseKajiyaKaySpecular", 1f);
                Near(F.HairSpec, null, "_UseKajiyaKaySpecular", "hairBand");
            }
        }

        bool _toonInGeneric;

        void Generic(PbrBlock p)
        {
            const string n = "_GenericReflection";
            t.SetFloat("_UseGenericReflection", 1f);
            if (p.workflow == PbrWorkflow.Specular)
            {
                // The base color was changed with it in Base (ToMetallic). Non-metals reflect 4 %.
                t.SetFloat(n + "Metallic", _flow != null ? 0f : _metallic);
                t.SetFloat(n + "Reflectance", 0.04f);
                Near(F.PbrSpecularWorkflow, nameof(PbrBlock.specular), n + "Metallic", "workflow");
                if (_flow != null)
                    Bake(BakeJobs.Workflow(_flow, p, FlowOut.Metallic, uv, _uvMatrix), n + "MetallicMap", BakeKinds.Masks, F.PbrSpecularWorkflow, Only(0), (x, h) =>
                    {
                        if (h.Error != null) return;
                        x.SetBaked(n + "MetallicMap", Baked(h));
                        x.SetTiling(n + "MetallicMap", Vector2.one, Vector2.zero);
                        x.SetFloat(n + "Metallic", h.IsConstant ? h.Constant.x : 1f);
                    });
            }
            else
            {
                Number(p.metallic, n + "Metallic", n + "MetallicMap", F.PbrMetallic, nameof(PbrBlock.metallic));
                t.SetFloat(n + "Reflectance", p.reflectance);
                Kept(F.PbrReflectance, nameof(PbrBlock.reflectance), n + "Reflectance");
            }
            Number(p.smoothness, n + "Smoothness", n + "SmoothnessMap", F.PbrSmoothness, nameof(PbrBlock.smoothness));
            t.SetFloat(n + "ApplySpecular", p.highlight > 0f ? 1f : 0f);
            t.SetFloat(n + "ApplyReflection", p.environment > 0f ? 1f : 0f);
            if (p.highlight > 0f && p.highlight < 1f) Near(F.PbrHighlight, nameof(PbrBlock.highlight), n + "ApplySpecular", "onOff"); else Kept(F.PbrHighlight, nameof(PbrBlock.highlight), n + "ApplySpecular");
            if (p.environment > 0f && p.environment < 1f) Near(F.PbrEnvironment, nameof(PbrBlock.environment), n + "ApplyReflection", "onOff"); else Kept(F.PbrEnvironment, nameof(PbrBlock.environment), n + "ApplyReflection");
            t.SetColor(n + "Color", p.tint, 1f); t.SetFloat(n + "Blend", 1f);
            if (Live(p.tintMap) is TexInput tint)
            {
                if (OwnSt(tint, out var st) && tint.uv == UvSource.Uv0) { t.SetTexture(n + "ColorMaskMap", tint); t.SetTiling(n + "ColorMaskMap", new Vector2(st.x, st.y), new Vector2(st.z, st.w)); Kept(F.PbrHighlight, nameof(PbrBlock.tintMap), n + "ColorMaskMap"); }
                else Lost(F.PbrHighlight, nameof(PbrBlock.tintMap), -1, "uvSet");
            }
            t.SetFloat(n + "BlendMode", (float)Mathf.Clamp((int)p.blend, 0, 3));
            if ((int)p.blend > 3) Near(F.PbrEnvironment, nameof(PbrBlock.blend), n + "BlendMode", "blendClose");
            t.SetFloat(n + "NormalStrength", p.normalStrength);
            t.SetFloat(n + "ApplyTransparency", p.fadeWithAlpha ? 1f : 0f);
            t.SetFloat(n + "GSAAStrength", p.specularAA ? 1f : 0f);
            if (p.cubemap is CubemapBlock cube)
            {
                t.SetTexture(n + "Cubemap", new TexInput { texture = cube.cubemap });
                t.SetColor(n + "CubeColor", cube.color, 1f);
                t.SetFloat(n + "CubeOverride", cube.overrideProbe ? 1f : 0f);
                t.SetFloat(n + "CubeEnableLighting", cube.lit);
                Kept(F.PbrCubemap, nameof(PbrBlock.cubemap), n + "Cubemap");
            }
            LostIf(p.anisotropy != 0f, F.PbrAnisotropy);
            LostIf(p.sheen != null, F.PbrSheen);
            LostIf(p.clearCoat != null, F.PbrClearCoat);
            LostIf(p.subsurface != null, F.PbrSubsurface);

            // A toon highlight with the same size is the reflection's own toon edge.
            var ts = m.toonSpec;
            bool toon = ts != null && p.highlight <= 0f && ts.blend == BlendKind.Add && Live(ts.map) == null && ts.mask == null && ts.strength == 1f && Equal(ts.smoothness, p.smoothness);
            t.SetFloat(n + "SpecularToon", toon ? 1f : 0f);
            if (!toon) return;
            _toonInGeneric = true;
            t.SetFloat(n + "ApplySpecular", 1f);
            t.SetFloat(n + "SpecularBorder", 0.5f * (ts.min + ts.max)); t.SetFloat(n + "SpecularBlur", ts.max - ts.min);
            t.SetFloat(n + "SpecularNormalStrength", ts.normalStrength);
            if (!ts.color.Equals(p.tint)) Near(F.ToonSpec, nameof(ToonSpecBlock.color), n + "Color", "sharedTint"); else Kept(F.ToonSpec, null, n + "SpecularToon");
        }

        static bool Equal(ScalarInput a, ScalarInput b) =>
            a == b || a != null && b != null && a.tex?.texture == b.tex?.texture && a.weights == b.weights && a.scale == b.scale && a.offset == b.offset && a.times == null && b.times == null;

        /// <summary>A number with a texture of its own ST: texture × number. Read from red.</summary>
        void Number(ScalarInput v, string number, string texture, F field, string member)
        {
            v = Live(v);
            if (v == null || v.IsConstant) { t.SetFloat(number, v?.Constant ?? 1f); Kept(field, member, number); return; }
            float k = v.times != null && v.times.IsConstant ? v.times.Constant : 1f;
            if ((v.times == null || v.times.IsConstant) && v.SingleChannel == 0 && v.offset == 0f && v.scale * k >= 0f && v.scale * k <= 1f && OwnSt(v.tex, out var st) && v.tex.uv == UvSource.Uv0)
            {
                t.SetTexture(texture, v.tex); t.SetTiling(texture, new Vector2(st.x, st.y), new Vector2(st.z, st.w));
                t.SetFloat(number, v.scale * k);
                Kept(field, member, texture);
                return;
            }
            if (!OnUv0(v) || !_options.CanBake(BakeKinds.Masks))
            {
                t.SetFloat(number, Middle(v));
                if (!OnUv0(v)) Lost(field, member, -1, "uvSet"); else Off(BakeKinds.Masks, field, member, number, -1, Grade.Approx);
                return;
            }
            Bake(BakeJobs.Pack(v, null, null, null, m.mainUv, _uvMatrix), texture, BakeKinds.Masks, field, Only(0), null);
            t.SetFloat(number, 1f);
            Add(Grade.Baked, field, member, texture, null, -1);
        }

        /// <summary>NiloToon's GGX highlight: fixed F0, smoothness and a color (q7 §5.12).</summary>
        void GgxHighlight(PbrBlock p)
        {
            t.SetFloat("_UseSpecular", 1f);
            t.SetFloat("_UseGGXDirectSpecular", 1f);
            var smooth = Live(p.smoothness);
            if (smooth != null && !smooth.IsConstant)
            {
                Split(smooth, out var raw, out float scale, out float offset);
                t.SetFloat("_Smoothness", 1f);
                float k = raw != null && offset == 0f && scale > 0f && scale <= 1f ? Mask(raw, new MaskSlot("_SmoothnessMap", "_SmoothnessMapChannelMask", "_SmoothnessMapInputIsRoughnessMap", "_SmoothnessMapRemapStart", "_SmoothnessMapRemapEnd"), BakeKinds.Masks, F.PbrSmoothness, nameof(PbrBlock.smoothness)) * scale
                    : Mask(smooth, new MaskSlot("_SmoothnessMap", "_SmoothnessMapChannelMask", "_SmoothnessMapInputIsRoughnessMap", "_SmoothnessMapRemapStart", "_SmoothnessMapRemapEnd"), BakeKinds.Masks, F.PbrSmoothness, nameof(PbrBlock.smoothness));
                if (k < 0f) t.SetFloat("_Smoothness", Middle(smooth)); else { t.SetFloat("_Smoothness", k); Need("_UseSmoothnessMap", "_SmoothnessMap"); }
            }
            else { t.SetFloat("_Smoothness", smooth?.Constant ?? 0.5f); Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Smoothness"); }
            t.SetColor("_SpecularColor", p.tint, 1f);
            t.SetFloat("_SpecularIntensity", p.highlight);
            if (Live(p.tintMap) is TexInput map)
            {
                if (OnMain(map)) { t.SetTexture("_SpecularMap", map); t.SetVector("_SpecularMapChannelMask", new Vector4(0f, 0f, 1f, 0f)); Near(F.PbrHighlight, nameof(PbrBlock.tintMap), "_SpecularMap", "maskGray"); }
                else Lost(F.PbrHighlight, nameof(PbrBlock.tintMap), -1, "uvSet");
            }
            Near(F.PbrHighlight, nameof(PbrBlock.highlight), "_UseSpecular", "highlightClose");
            LostIf(p.reflectance != 0.04f, F.PbrReflectance);
        }

        /// <summary>NiloToon's own highlight as a band on N·H (q7 §5.12).</summary>
        void ToonHighlight(ToonSpecBlock ts, bool taken)
        {
            if (taken) { Lost(F.ToonSpec); return; }
            t.SetFloat("_UseSpecular", 1f);
            t.SetFloat("_UseGGXDirectSpecular", 0f);
            t.SetFloat("_SpecularAreaRemapUsage", 1f);
            t.SetFloat("_SpecularAreaRemapMidPoint", 0.5f * (ts.min + ts.max)); t.SetFloat("_SpecularAreaRemapRange", 0.5f * (ts.max - ts.min));
            t.SetColor("_SpecularColor", ts.color, 1f);
            t.SetFloat("_SpecularIntensity", ts.strength);
            t.SetFloat("_SpecularShowInShadowArea", 1f - Mathf.Clamp01(ts.shadowMask));
            t.SetFloat("_Smoothness", Middle(ts.smoothness));
            if (Live(ts.mask) is ScalarInput mask) Mask(mask, new MaskSlot("_SpecularMap", "_SpecularMapChannelMask", "_SpecularMapInvertColor", "_SpecularMapRemapStart", "_SpecularMapRemapEnd"), BakeKinds.Masks, F.ToonSpec, nameof(ToonSpecBlock.mask));
            LostIf(Live(ts.map) != null, F.ToonSpec, nameof(ToonSpecBlock.map));
            if (ts.blend != BlendKind.Add) Near(F.ToonSpec, nameof(ToonSpecBlock.blend), null, "blendClose");
            Near(F.ToonSpec, null, "_UseSpecular", "highlightClose");
        }

        // ── MatCaps ──

        /// <summary>After lighting: the two Generic MatCaps, which work like lilToon's. Before lighting: NiloToon's additive one and its alpha blend one.</summary>
        void Matcaps()
        {
            int generic = 0; bool add = false, blend = false;
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                var c = m.matcaps[i];
                if (Live(c.map) == null) continue;
                if (c.order == LightOrder.BeforeLighting && c.blend == BlendKind.Add && !add) { add = true; NativeAdd(c, i); }
                else if (c.order == LightOrder.BeforeLighting && c.blend == BlendKind.Normal && !blend) { blend = true; NativeBlend(c, i); }
                else if (generic < 2) GenericMatcap(c, i, ++generic);
                else Lost(F.Matcap, null, i, "tooMany");
            }
        }

        /// <summary>uv × scale around the middle: a uniform tiling whose offset keeps the middle.</summary>
        bool Centered(TexInput map, out float scale)
        {
            var x = map.transform; scale = x.tiling.x;
            return Mathf.Abs(x.tiling.x - x.tiling.y) < 1e-4f && (x.offset - new Vector2(0.5f - 0.5f * scale, 0.5f - 0.5f * scale)).sqrMagnitude < 1e-8f && x.rotation == 0f;
        }

        void NativeAdd(MatcapBlock c, int i)
        {
            if (!Centered(c.map, out float scale)) Near(F.MatcapBefore, nameof(TexInput.transform), "_MatCapAdditiveUvScale", "matcapView", i);
            t.SetTexture("_MatCapAdditiveMap", c.map);
            t.SetFloat("_MatCapAdditiveUvScale", scale);
            t.SetColor("_MatCapAdditiveColor", c.color, Mathf.Clamp01(c.strength));
            t.SetFloat("_MatCapAdditiveIntensity", c.strength > 1f ? c.strength : 1f);
            t.SetFloat("_MatCapAdditiveMixWithBaseMapColor", Mathf.Clamp01(c.albedoTint));
            t.SetFloat("_MatCapAdditiveMapAlphaAsMask", c.useMapAlpha ? 1f : 0f);
            t.SetFloat("_MatCapAdditiveApplytoFaces", c.faces == FaceSide.Front ? 2f : c.faces == FaceSide.Back ? 1f : 0f);
            if (Live(c.mask) is ScalarInput mask) Mask(Gray(mask), new MaskSlot("_MatCapAdditiveMaskMap", "_MatCapAdditiveMaskMapChannelMask", "_MatCapAdditiveMaskMapInvertColor", "_MatCapAdditiveMaskMapRemapStart", "_MatCapAdditiveMaskMapRemapEnd"), BakeKinds.Masks, F.MatcapMask, nameof(MatcapBlock.mask), i);
            Need("_UseMatCapAdditive", "_MatCapAdditiveMap");
            Kept(F.MatcapBefore, nameof(MatcapBlock.order), "_MatCapAdditiveMap", i);
            MatcapRest(c, i);
        }

        void NativeBlend(MatcapBlock c, int i)
        {
            if (!Centered(c.map, out float scale)) Near(F.MatcapBefore, nameof(TexInput.transform), "_MatCapAlphaBlendUvScale", "matcapView", i);
            t.SetTexture("_MatCapAlphaBlendMap", c.map);
            t.SetFloat("_MatCapAlphaBlendUvScale", scale);
            t.SetColor("_MatCapAlphaBlendTintColor", c.color, 1f);
            t.SetFloat("_MatCapAlphaBlendUsage", Mathf.Clamp01(c.strength));
            t.SetFloat("_MatCapAlphaBlendMapAlphaAsMask", c.useMapAlpha ? 1f : 0f);
            if (Live(c.mask) is ScalarInput mask) Mask(Gray(mask), new MaskSlot("_MatCapAlphaBlendMaskMap", "_MatCapAlphaBlendMaskMapChannelMask", "_MatCapAlphaBlendMaskMapInvertColor", "_MatCapAlphaBlendMaskMapRemapStart", "_MatCapAlphaBlendMaskMapRemapEnd"), BakeKinds.Masks, F.MatcapMask, nameof(MatcapBlock.mask), i);
            Need("_UseMatCapAlphaBlend", "_MatCapAlphaBlendMap");
            Kept(F.MatcapBefore, nameof(MatcapBlock.order), "_MatCapAlphaBlendMap", i);
            LostIf(c.albedoTint > 0f, F.Matcap, nameof(MatcapBlock.albedoTint), i);
            LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), i);
            MatcapRest(c, i);
        }

        /// <summary>What NiloToon's own MatCaps do not have.</summary>
        void MatcapRest(MatcapBlock c, int i)
        {
            LostIf(c.customNormal != null, F.MatcapCustomNormal, null, i);
            LostIf(c.blurMip > 0f, F.Matcap, nameof(MatcapBlock.blurMip), i);
            LostIf(c.shadowMask > 0f, F.Matcap, nameof(MatcapBlock.shadowMask), i);
            if (c.up == MatcapUp.World || c.perspective || c.uv1Blend != Vector2.zero) Near(F.Matcap, nameof(MatcapBlock.up), null, "matcapView", i);
        }

        /// <summary>A mask NiloToon reads one channel of; an RGB mask becomes its average.</summary>
        ScalarInput Gray(ScalarInput mask)
        {
            if (mask.mode == MaskMode.Weighted) return mask;
            return new ScalarInput { tex = mask.tex, weights = new Vector4(1f / 3f, 1f / 3f, 1f / 3f, 0f), scale = mask.scale, offset = mask.offset, times = mask.times };
        }

        /// <summary>One for one with lilToon's MatCap (q7 §5.16).</summary>
        void GenericMatcap(MatcapBlock c, int i, int k)
        {
            string n = $"_GenericMatCap{k}";
            var x = c.map.transform;
            // The model's transform comes after the MatCap's own .5 + .5 m; lilToon's ST scales around the middle.
            t.SetTexture(n + "Map", c.map);
            t.SetTiling(n + "Map", x.tiling, 2f * x.offset - Vector2.one + x.tiling);
            t.SetColor(n + "Color", c.color, 1f);
            t.SetFloat(n + "Blend", Mathf.Max(c.strength, 0f));
            t.SetFloat(n + "BlendMode", Mathf.Clamp((int)c.blend, 0, 3));
            if ((int)c.blend > 3) Near(F.MatcapBlend, nameof(MatcapBlock.blend), n + "BlendMode", "blendClose", i); else Kept(F.MatcapBlend, nameof(MatcapBlock.blend), n + "BlendMode", i);
            t.SetFloat(n + "EnableLighting", c.lit); t.SetFloat(n + "ShadowMask", c.shadowMask); t.SetFloat(n + "MainStrength", c.albedoTint);
            t.SetFloat(n + "NormalStrength", c.normalStrength); t.SetFloat(n + "Lod", c.blurMip);
            t.SetFloat(n + "ApplyTransparency", c.fadeWithAlpha ? 1f : 0f);
            t.SetFloat(n + "BackfaceMask", c.faces == FaceSide.Front ? 1f : 0f);
            LostIf(c.faces == FaceSide.Back, F.Matcap, nameof(MatcapBlock.faces), i);
            t.SetFloat(n + "ZRotCancel", c.up == MatcapUp.World ? 1f : 0f);
            t.SetFloat(n + "Perspective", c.perspective ? 1f : 0f);
            t.SetVector(n + "BlendUV1", new Vector4(c.uv1Blend.x, c.uv1Blend.y, 0f, 0f));
            Kept(F.Matcap, nameof(MatcapBlock.map), n + "Map", i);
            if (c.order == LightOrder.BeforeLighting) Near(F.MatcapAfter, nameof(MatcapBlock.order), n + "Map", "afterLight", i);
            if (c.lit < 1f) Kept(F.MatcapUnlit, nameof(MatcapBlock.lit), n + "EnableLighting", i);
            if (!c.useMapAlpha && ImportedAs.HasAlpha(c.map.texture)) Near(F.Matcap, nameof(MatcapBlock.useMapAlpha), n + "Map", "maskGray", i);
            if (Live(c.mask) is ScalarInput mask) MatcapMask(mask, n + "Mask", i);
            if (c.customNormal is NormalLayer bumps && Live(bumps.map) is TexInput nm)
            {
                if (OwnSt(nm, out var st) && nm.uv == UvSource.Uv0)
                {
                    t.SetTexture(n + "BumpMap", nm); t.SetTiling(n + "BumpMap", new Vector2(st.x, st.y), new Vector2(st.z, st.w));
                    t.SetFloat(n + "BumpScale", bumps.scale);
                    Need($"_UseGenericMatCap{k}CustomNormal", n + "BumpMap");
                    Kept(F.MatcapCustomNormal, nameof(MatcapBlock.customNormal), n + "BumpMap", i);
                }
                else Lost(F.MatcapCustomNormal, null, i, "uvSet");
            }
            Need($"_UseGenericMatCap{k}", n + "Map");
        }

        /// <summary>lilToon's MatCap mask multiplies by RGB, with an ST of its own.</summary>
        void MatcapMask(ScalarInput mask, string property, int i)
        {
            if (mask.IsConstant) return;
            var tex = mask.tex;
            bool rgb = mask.mode == MaskMode.Rgb && mask.scale == 1f && mask.offset == 0f && mask.times == null;
            if (rgb && tex.uv == UvSource.Uv0 && OwnSt(tex, out var st))
            {
                t.SetTexture(property, tex); t.SetTiling(property, new Vector2(st.x, st.y), new Vector2(st.z, st.w));
                Kept(F.MatcapMask, nameof(MatcapBlock.mask), property, i);
                return;
            }
            if (!OnUv0(mask)) { Lost(F.MatcapMask, nameof(MatcapBlock.mask), i, "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, F.MatcapMask, nameof(MatcapBlock.mask), null, i); return; }
            Bake(BakeJobs.Pack(mask, mask, mask, null, m.mainUv, _uvMatrix), property, BakeKinds.Masks, F.MatcapMask, Rgb, null, i);
            Add(Grade.Baked, F.MatcapMask, nameof(MatcapBlock.mask), property, null, i);
        }

        // ── Rim ──

        void Rims()
        {
            for (int i = 0; i < m.rims.Count; i++)
            {
                if (i == 0) Rim(m.rims[0], 0);
                else Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i, "tooMany");
            }
        }

        /// <summary>The 3D rim has lilToon's formula: border and blur instead of min and max (q7 §5.15).</summary>
        void Rim(RimBlock r, int i)
        {
            const string n = "_GenericRimLight3D";
            t.SetFloat("_UseGenericRimLight3D", 1f);
            t.SetColor(n + "Color", r.color, 1f);
            t.SetFloat(n + "Alpha", Mathf.Clamp01(r.strength));
            if (r.strength > 1f) t.SetColor(n + "Color", r.color * r.strength, 1f);
            t.SetFloat(n + "BlendMode", Mathf.Clamp((int)r.blend, 0, 3));
            if ((int)r.blend > 3) Near(F.Rim, nameof(RimBlock.blend), n + "BlendMode", "blendClose", i);
            var field = r.blend == BlendKind.Multiply ? F.RimShade : F.Rim;
            if (r.blend == BlendKind.Multiply) Near(F.RimShade, nameof(RimBlock.blend), n + "BlendMode", "rimShadeMask", i);
            t.SetFloat(n + "FresnelPower", Mathf.Clamp(r.power, 0.01f, 50f));
            float min = r.min, max = r.max; string code = null;
            if (r.curve == EdgeCurve.Smoothstep && max > min) { float c = 0.5f * (min + max), half = 0.5f * (max - min) / SmoothWidth; min = c - half; max = c + half; code = "rimCurve"; }
            t.SetFloat(n + "Border", 0.5f * (min + max)); t.SetFloat(n + "Blur", max - min);
            if (r.lift > 0f) code = "rimLift";
            if (code == null) Kept(F.RimEdge, nameof(RimBlock.min), n + "Border", i); else Near(F.RimEdge, nameof(RimBlock.min), n + "Border", code, i);
            t.SetFloat(n + "EnableLighting", r.lit); t.SetFloat(n + "ShadowMask", r.shadowMask); t.SetFloat(n + "MainStrength", r.albedoTint);
            t.SetFloat(n + "NormalStrength", r.normalStrength);
            t.SetFloat(n + "BackfaceMask", r.faces == FaceSide.Front ? 1f : 0f);
            LostIf(r.faces == FaceSide.Back, field, nameof(RimBlock.faces), i);
            if (r.lit < 1f) Kept(F.RimUnlit, nameof(RimBlock.lit), n + "EnableLighting", i);
            if (r.order == LightOrder.BeforeLighting) Near(field, nameof(RimBlock.order), null, "afterLight", i);
            if (!r.fadeWithAlpha && mode != SurfaceMode.Opaque && mode != SurfaceMode.Cutout) Near(field, nameof(RimBlock.fadeWithAlpha), null, "fadeTogether", i);
            Kept(field, nameof(RimBlock.color), n + "Color", i);

            if (r.direction is RimDirectionBlock d)
            {
                t.SetFloat(n + "DirStrength", d.strength); t.SetFloat(n + "DirRange", d.range); t.SetFloat(n + "IndirRange", d.indirectRange);
                t.SetColor(n + "IndirColor", d.indirectColor, d.indirectStrength);
                t.SetFloat(n + "IndirBorder", 0.5f * (d.indirectMin + d.indirectMax)); t.SetFloat(n + "IndirBlur", d.indirectMax - d.indirectMin);
                Kept(F.RimDirection, nameof(RimBlock.direction), n + "DirStrength", i);
            }
            RimMap(r, n + "ColorTex", i);
        }

        /// <summary>The color texture's alpha is the mask: a mask that is not that goes into a new texture with it.</summary>
        void RimMap(RimBlock r, string property, int i)
        {
            var map = Live(r.map); var mask = Live(r.mask);
            if (mask != null && mask.IsConstant) { t.SetFloat("_GenericRimLight3DAlpha", Mathf.Clamp01(r.strength * mask.Constant)); mask = null; }
            bool alphaIsMask = mask != null && map != null && mask.tex.texture == map.texture && ReadsOnly(mask, 3) && mask.tex.transform.tiling == map.transform.tiling && mask.tex.transform.offset == map.transform.offset;
            bool alphaFree = map == null || !ImportedAs.HasAlpha(map.texture);
            if ((mask == null && alphaFree || alphaIsMask) && (map == null || map.uv == UvSource.Uv0 && OwnSt(map, out _)))
            {
                if (map == null) return;
                OwnSt(map, out var st);
                t.SetTexture(property, map); t.SetTiling(property, new Vector2(st.x, st.y), new Vector2(st.z, st.w));
                Kept(F.Rim, nameof(RimBlock.map), property, i);
                if (alphaIsMask) Kept(F.RimMask, nameof(RimBlock.mask), property, i);
                return;
            }
            if (map != null && map.uv != UvSource.Uv0 || !OnUv0(mask)) { Lost(F.RimMask, nameof(RimBlock.mask), i, "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Masks)) { Off(BakeKinds.Masks, F.RimMask, nameof(RimBlock.mask), null, i); return; }
            var r0 = map == null ? null : ScalarInput.From(map, 0); var g0 = map == null ? null : ScalarInput.From(map, 1); var b0 = map == null ? null : ScalarInput.From(map, 2);
            Bake(BakeJobs.Pack(r0, g0, b0, mask, m.mainUv, _uvMatrix, OutKind.ColorAlpha), property, BakeKinds.Masks, F.RimMask, ColorWriteMask.All, null, i);
            Add(Grade.Baked, F.RimMask, nameof(RimBlock.mask), property, null, i);
        }
    }
}
