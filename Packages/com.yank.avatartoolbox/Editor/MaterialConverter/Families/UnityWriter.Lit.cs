using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>What light does on the surface, in the numbers of the target's workflow.</summary>
    internal sealed class Shine
    {
        public bool specular;
        public ScalarInput metallic = ScalarInput.Const(0f), smoothness = ScalarInput.Const(0f);
        public ScalarInput[] f0;                                   // Specular workflow: R, G and B
        public TexInput f0Map;                                     // the texture that is f0 as it stands
        public float highlight, environment;
        public FlowOut? flow;                                      // the texture comes out of a change of workflow, as the base color does
    }

    internal sealed partial class UnityWriter
    {
        public EmissionBlock emitted;                              // null = nothing lights up by itself. Only final in WriteResult.finish

        /// <summary>Highlights, reflections and emission fade together with the color.</summary>
        public static bool Fades(MaterialModel model) => model.pbr != null ? model.pbr.fadeWithAlpha : model.emissions.Count == 0 || model.emissions[0].fadeWithAlpha;

        // ── Metallic, smoothness, specular ──

        /// <summary>Not the 4 % every non-metal reflects in the Metallic workflow.</summary>
        static bool IsUnusual(float reflectance) => Mathf.Abs(reflectance - 0.04f) > 0.002f;

        /// <summary>The number Unity's own shaders have for these 4 %: unity_ColorSpaceDielectricSpec. Colors are not converted in a Gamma project, so there it is the gamma value.</summary>
        internal static float Dielectric => PropertyEncoding.IsGammaProject ? 0.2209163f : 0.04f;

        /// <summary>Only the Specular workflow can hold what is in the model.</summary>
        public static bool NeedsSpecular(MaterialModel model) => model.pbr == null ? model.blinnPhong != null
            : model.pbr.workflow == PbrWorkflow.Specular || IsUnusual(model.pbr.reflectance) && model.pbr.metallic.IsConstant && model.pbr.metallic.Constant == 0f;

        static ScalarInput[] Constant(ColorValue c) => new[] { ScalarInput.Const(c.r), ScalarInput.Const(c.g), ScalarInput.Const(c.b) };

        /// <summary>Puts what the source says about highlights and reflections into one workflow. May change the base color with it: in the Specular workflow it is darkened by the specular color, in the other one by how metallic it is.</summary>
        /// <param name="hdrp">The target has specular anti-aliasing and anisotropy (HDRP Lit) and says itself what becomes of them.</param>
        public Shine Shines(bool specular, BasePlan plan, bool hdrp = false)
        {
            var s = new Shine { specular = specular };
            var pbr = model.pbr;
            if (pbr == null)
            {
                if (model.blinnPhong != null) FromBlinnPhong(s, model.blinnPhong);
                else if (specular) s.f0 = Constant(ColorValue.Black);
                return s;
            }
            s.highlight = pbr.highlight; s.environment = pbr.environment;
            s.smoothness = Live(pbr.smoothness);
            if (!OnUv0(s.smoothness)) { Near(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), null, "uvSet"); s.smoothness = ScalarInput.Const(Middle(s.smoothness)); }
            if (pbr.workflow == PbrWorkflow.Specular)
            {
                var map = Live(pbr.specularMap); var c = pbr.specular;
                if (FitOf(map) == Fit.OtherUv) { Lost(ModelField.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), code: "uvSet"); map = null; }
                if (!specular) ToMetallic(s, plan, map, c);
                else
                {
                    s.f0 = map == null ? Constant(c) : new[] { ScalarInput.From(map, 0, c.r), ScalarInput.From(map, 1, c.g), ScalarInput.From(map, 2, c.b) };
                    s.f0Map = c.Equals(ColorValue.White) ? map : null;
                }
            }
            else
            {
                s.metallic = Live(pbr.metallic);
                if (!OnUv0(s.metallic)) { Lost(ModelField.PbrMetallic, nameof(PbrBlock.metallic), code: "uvSet"); s.metallic = ScalarInput.Const(0f); }
                if (specular) ToSpecular(s, plan, pbr.reflectance);
                else if (IsUnusual(pbr.reflectance)) Near(ModelField.PbrReflectance, nameof(PbrBlock.reflectance), null, "reflectanceFixed");
            }
            LoseShine(pbr, false, hdrp);
            return s;
        }

        /// <summary>The same width of the highlight, and the same brightness in its middle (q2 §4.1). Such materials have no reflections of their surroundings.</summary>
        void FromBlinnPhong(Shine s, BlinnPhongBlock b)
        {
            float n = Mathf.Max(b.exponent, 0f), k = 8f / (n + 2f);
            s.smoothness = ScalarInput.Const(1f - Mathf.Pow(2f / (n + 2f), 0.25f));
            s.highlight = 1f;
            var gloss = Live(b.gloss);
            if (!OnUv0(gloss)) gloss = ScalarInput.Const(Middle(gloss));
            if (s.specular) s.f0 = new[] { b.color.r, b.color.g, b.color.b }.Select(c => Scaled(gloss, Mathf.Clamp01(c * k))).ToArray();
            Near(ModelField.BlinnPhong, null, null, "blinnPhong");
        }

        /// <summary>f0 = lerp(reflectance, base, metallic); base' = base · (1 − metallic) · (1 − .04) / (1 − f0).</summary>
        void ToSpecular(Shine s, BasePlan plan, float reflectance)
        {
            float m = s.metallic.IsConstant ? s.metallic.Constant : -1f;
            if (m == 0f || m > 0f && plan.map == null && !plan.Bakes)
            {
                var f0 = ColorValue.Lerp(ColorValue.Gray(IsUnusual(reflectance) ? reflectance : Dielectric), plan.color, m);
                s.f0 = Constant(f0);
                if (m > 0f || IsUnusual(reflectance)) plan.color *= (1f - m) * (1f - Dielectric) / Mathf.Max(1f - f0.Max, 1e-4f);
                Kept(ModelField.PbrMetallic, nameof(PbrBlock.metallic), "_SpecColor");
                if (IsUnusual(reflectance)) Kept(ModelField.PbrReflectance, nameof(PbrBlock.reflectance), "_SpecColor");
            }
            else if (!plan.Bakes && _options.CanBake(BakeKinds.MainColor) && _options.CanBake(BakeKinds.Masks)) { plan.flow = FlowOut.Diffuse; s.flow = FlowOut.Specular; }
            else { s.f0 = Constant(ColorValue.Gray(Dielectric)); Lost(ModelField.PbrMetallic, nameof(PbrBlock.metallic), code: "workflow"); }
        }

        void ToMetallic(Shine s, BasePlan plan, TexInput map, ColorValue f0)
        {
            if ((plan.map != null || map != null) && !plan.Bakes && _options.CanBake(BakeKinds.MainColor) && _options.CanBake(BakeKinds.Masks)) { plan.flow = FlowOut.Base; s.flow = FlowOut.Metallic; }
            else if (map == null) s.metallic = ScalarInput.Const(MetallicOf(ref plan.color, f0));
            Near(ModelField.PbrSpecularWorkflow, nameof(PbrBlock.specular), null, "workflow");
        }

        static float Perceived(ColorValue c) => Mathf.Sqrt(0.299f * c.r * c.r + 0.587f * c.g * c.g + 0.114f * c.b * c.b);

        /// <summary>How metallic a pair of diffuse and specular color is, and the base color that goes with it. The formula Khronos published for glTF (specular-glossiness to metallic-roughness), written anew.</summary>
        internal static float MetallicOf(ref ColorValue diffuse, ColorValue f0)
        {
            float o = 1f - f0.Max, s = Perceived(f0), m = 0f, d = Dielectric;
            if (s >= d)
            {
                float b = Perceived(diffuse) * o / (1f - d) + s - 2f * d, c = d - s;
                m = Mathf.Clamp01((-b + Mathf.Sqrt(Mathf.Max(b * b - 4f * d * c, 0f))) / (2f * d));
            }
            float fromDiffuse = o / ((1f - d) * Mathf.Max(1f - m, 1e-4f)), dark = d * (1f - m), k = 1f / Mathf.Max(m, 1e-4f);
            var fromF0 = new ColorValue(Mathf.Max(f0.r - dark, 0f) * k, Mathf.Max(f0.g - dark, 0f) * k, Mathf.Max(f0.b - dark, 0f) * k);
            diffuse = ColorValue.Lerp(diffuse * fromDiffuse, fromF0, m * m);
            return m;
        }

        /// <param name="coat">The clear coat as well; a writer that has one says so itself.</param>
        /// <param name="hdrp">Not specular anti-aliasing and anisotropy; the writer says so itself.</param>
        void LoseShine(PbrBlock pbr, bool coat, bool hdrp = false)
        {
            LostIf(!pbr.tint.Equals(ColorValue.White) || pbr.tintMap != null, ModelField.PbrHighlight, nameof(PbrBlock.tint));
            LostIf(pbr.normalStrength != 1f, ModelField.PbrHighlight, nameof(PbrBlock.normalStrength));
            LostIf(!hdrp && pbr.specularAA, ModelField.PbrHighlight, nameof(PbrBlock.specularAA));
            LostIf(!hdrp && pbr.anisotropy != 0f, ModelField.PbrAnisotropy);
            LostIf(pbr.sheen != null, ModelField.PbrSheen);
            LostIf(pbr.subsurface != null, ModelField.PbrSubsurface);
            LostIf(pbr.cubemap != null, ModelField.PbrCubemap);
            LostIf(coat && pbr.clearCoat != null, ModelField.PbrClearCoat);
        }

        /// <summary>Highlights and reflections can only be on or off.</summary>
        public void Switch(string property, float amount, ModelField field, string member)
        {
            target.SetFloat(property, amount > 0f ? 1f : 0f);
            if (model.pbr == null) return;
            if (amount == 0f || amount == 1f) Kept(field, member, property); else Near(field, member, property, "onOff");
        }

        /// <summary>Metallic (R) or specular (RGB), and smoothness (A), in the one texture Standard and URP Lit have for both. Returns whether smoothness stayed in the alpha of the main texture.</summary>
        /// <param name="alphaAllowed">The target can take it from there.</param>
        public bool WriteShine(Shine s, PbrNames n, BasePlan plan, bool alphaAllowed)
        {
            string slot = s.specular ? "_SpecGlossMap" : "_MetallicGlossMap";
            var field = s.specular ? ModelField.PbrSpecularWorkflow : ModelField.PbrMetallic;
            string member = !s.specular ? nameof(PbrBlock.metallic) : Live(model.pbr?.specularMap) != null ? nameof(PbrBlock.specularMap) : nameof(PbrBlock.specular);

            Switch("_SpecularHighlights", s.highlight, ModelField.PbrHighlight, nameof(PbrBlock.highlight));
            Switch(n.reflections, s.environment, ModelField.PbrEnvironment, nameof(PbrBlock.environment));
            if (s.flow is FlowOut flow) { WriteFlow(s, n, plan, flow, slot, field); return false; }

            var smooth = s.smoothness;
            float k = Pull(ref smooth);
            bool inAlpha = alphaAllowed && !plan.Bakes && ReadsHere(smooth, 3) && plan.map != null && smooth.tex.texture == plan.map.texture && (plan.ignoreMapAlpha || !SeesAlpha);
            if (inAlpha) smooth = null;
            var inputs = s.specular ? s.f0 : new[] { s.metallic };
            bool plain = inputs.All(v => v.IsConstant);

            void Smoothness(IMaterialAccess t, float value) { t.SetFloat(n.smoothness, value); if (n.mapSmoothness != n.smoothness) t.SetFloat(n.mapSmoothness, value); }
            void Reflect(IMaterialAccess t, float r, float g, float b) { if (s.specular) t.SetColor("_SpecColor", new ColorValue(r, g, b), 1f); else t.SetFloat("_Metallic", r); }

            // The numbers, which also are what is left when the texture can't be made.
            Smoothness(target, k * Middle(smooth));
            if (s.specular) Reflect(target, Middle(inputs[0]), Middle(inputs[1]), Middle(inputs[2]));
            else if (plain) Reflect(target, s.metallic.Constant, 0f, 0f);
            target.SetFloat("_SmoothnessTextureChannel", inAlpha ? 1f : 0f);
            if (plain && smooth == null)
            {
                if (model.pbr == null) return inAlpha;
                Kept(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), inAlpha ? n.mapSmoothness : n.smoothness);
                if (s.specular == (model.pbr.workflow == PbrWorkflow.Specular)) Kept(field, member, s.specular ? "_SpecColor" : "_Metallic");
                return inAlpha;
            }

            // The original texture, when everything is where the target looks for it.
            var map = s.specular ? s.f0Map : Reads(s.metallic, 0) ? s.metallic.tex : null;
            if (FitOf(map) != Fit.Direct) map = null;
            if (map != null && (inAlpha || ReadsHere(smooth, 3) && smooth.tex.texture == map.texture))
            {
                target.SetTexture(slot, map);
                Smoothness(target, k);
                Kept(field, member, slot);
                Kept(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), n.mapSmoothness);
                return inAlpha;
            }
            if (_options.CanBake(BakeKinds.Masks))
            {
                var note = model.pbr == null ? null : Kept(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), n.mapSmoothness);
                var job = s.specular ? BakeJobs.Pack(inputs[0], inputs[1], inputs[2], smooth, uv, _uvMatrix, OutKind.ColorAlpha) : BakeJobs.Pack(inputs[0], null, null, smooth, uv, _uvMatrix);
                Bake(job, slot, BakeKinds.Masks, field, (s.specular ? Rgb : Only(0)) | (inAlpha ? 0 : Only(3)), (t, h) =>
                {
                    if (h.Error != null) { if (note != null && smooth != null) Failed(note, h, Grade.Approx); return; }
                    t.SetBaked(slot, Baked(h));
                    if (h.IsConstant) Reflect(t, h.Constant.x, h.Constant.y, h.Constant.z);
                    Smoothness(t, h.IsConstant && !inAlpha ? k * h.Constant.w : k);
                });
                return inAlpha;
            }
            // Its alpha then counts as smoothness, whatever is in it.
            if (map != null)
            {
                target.SetTexture(slot, map);
                Smoothness(target, k);
                Kept(field, member, slot);
                Off(BakeKinds.Masks, ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), n.mapSmoothness, grade: Grade.Approx);
                return inAlpha;
            }
            if (!plain) Off(BakeKinds.Masks, field, member, grade: s.specular ? Grade.Approx : Grade.Dropped);
            if (smooth != null) Off(BakeKinds.Masks, ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), n.smoothness, grade: Grade.Approx);
            return inAlpha;
        }

        /// <summary>The smoothness comes out of this one finished, in its alpha.</summary>
        void WriteFlow(Shine s, PbrNames n, BasePlan plan, FlowOut flow, string slot, ModelField field)
        {
            target.SetFloat(n.smoothness, Middle(s.smoothness));
            target.SetFloat("_SmoothnessTextureChannel", 0f);
            if (s.specular) target.SetColor("_SpecColor", ColorValue.Gray(Dielectric), 1f);
            Bake(BakeJobs.Workflow(plan.Block, model.pbr, flow, uv, _uvMatrix), slot, BakeKinds.Masks, field, (s.specular ? Rgb : Only(0)) | Only(3), (t, h) =>
            {
                if (h.Error != null) return;
                t.SetBaked(slot, Baked(h));
                if (h.IsConstant && s.specular) t.SetColor("_SpecColor", new ColorValue(h.Constant.x, h.Constant.y, h.Constant.z), 1f);
                else if (h.IsConstant) t.SetFloat("_Metallic", h.Constant.x);
                t.SetFloat(n.smoothness, h.IsConstant ? h.Constant.w : 1f);
                if (n.mapSmoothness != n.smoothness) t.SetFloat(n.mapSmoothness, 1f);
            });
        }

        /// <summary>Autodesk Interactive: metallic and roughness each have a texture, and roughness has no multiplier.</summary>
        public void WriteRoughness(Shine s, BasePlan plan)
        {
            Switch("_SpecularHighlights", s.highlight, ModelField.PbrHighlight, nameof(PbrBlock.highlight));
            Switch("_GlossyReflections", s.environment, ModelField.PbrEnvironment, nameof(PbrBlock.environment));
            if (s.flow is FlowOut flow) Bake(BakeJobs.Workflow(plan.Block, model.pbr, flow, uv, _uvMatrix), "_MetallicGlossMap", BakeKinds.Masks, ModelField.PbrMetallic, Only(0), (t, h) =>
            {
                if (h.Error != null) return;
                t.SetBaked("_MetallicGlossMap", Baked(h));
                if (h.IsConstant) t.SetFloat("_Metallic", h.Constant.x);
            });
            else if (!s.metallic.IsConstant) Channel(s.metallic, 0, "_MetallicGlossMap", ModelField.PbrMetallic, nameof(PbrBlock.metallic));
            else
            {
                target.SetFloat("_Metallic", s.metallic.Constant);
                if (model.pbr?.workflow == PbrWorkflow.Metallic) Kept(ModelField.PbrMetallic, nameof(PbrBlock.metallic), "_Metallic");
            }

            target.SetFloat("_Glossiness", 1f - Middle(s.smoothness));
            if (model.pbr == null) return;
            if (s.smoothness.IsConstant) { Kept(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), "_Glossiness"); return; }
            var rough = s.smoothness;
            if (rough.times != null && !rough.times.IsConstant) { Near(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), "_Glossiness", "average"); return; }
            // 1 − (c · scale + offset) · times is still one channel with a multiplier and an offset.
            float k = rough.times?.Constant ?? 1f;
            rough = Copy(rough); rough.times = null; rough.scale *= -k; rough.offset = 1f - rough.offset * k;
            Channel(rough, 0, "_SpecGlossMap", ModelField.PbrSmoothness, nameof(PbrBlock.smoothness));
        }

        // ── Normals, detail, height, occlusion ──

        /// <param name="hasScale">False = the shader takes the texture as it is.</param>
        /// <param name="slot">The names of the texture and its strength.</param>
        public void Normal(bool hasScale, string slot = "_BumpMap", string scaleName = "_BumpScale")
        {
            var first = model.normal?.first; var map = Live(first?.map);
            if (map == null) return;
            var mask = Live(first.mask);
            float scale = first.scale;
            if (mask != null && mask.IsConstant) { scale *= mask.Constant; mask = null; }
            var fit = FitOf(map);
            if (fit == Fit.OtherUv) { Lost(ModelField.NormalMap, code: "uvSet"); return; }
            if (!OnUv0(mask)) { Near(ModelField.NormalMap, nameof(NormalLayer.mask), null, "uvSet"); mask = null; }
            bool inside = mask != null || !hasScale && scale != 1f;  // the strength has to go into the texture
            if (fit == Fit.Direct) target.SetTexture(slot, map);
            if (hasScale) { target.SetFloat(scaleName, scale); Kept(ModelField.NormalMap, nameof(NormalLayer.scale), scaleName); }
            if (fit == Fit.Direct && !inside) Kept(ModelField.NormalMap, nameof(NormalLayer.map), slot);
            else if (!_options.CanBake(BakeKinds.Normal)) Off(BakeKinds.Normal, ModelField.NormalMap, nameof(NormalLayer.map), fit == Fit.Direct ? slot : null, grade: fit == Fit.Direct ? Grade.Approx : Grade.Dropped);
            else
            {
                var block = new NormalBlock { first = new NormalLayer { map = map, scale = inside ? scale : 1f, mask = mask }, srpScale = model.normal.srpScale };
                Bake(BakeJobs.Normal(block, uv, _uvMatrix), slot, BakeKinds.Normal, ModelField.NormalMap, ColorWriteMask.All, (t, h) =>
                {
                    if (h.Error != null) return;
                    t.SetBaked(slot, Baked(h));
                    if (inside && hasScale) t.SetFloat(scaleName, 1f);
                });
            }
        }

        /// <summary>The detail textures share an ST, a UV set and a mask.</summary>
        /// <param name="urp">The ST comes on top of the main one, there is only the first UV set, and the strengths go up to 2.</param>
        public void Detail(bool urp)
        {
            var d = model.detail; var n = model.normal?.second;
            var color = Live(d?.albedo); var bumps = Live(n?.map);
            bool Sees(UvSource set) => set == UvSource.Uv0 || !urp && set == UvSource.Uv1;
            if (color != null && !Sees(color.uv)) { Lost(ModelField.DetailAlbedo, code: "uvSet"); color = null; }
            if (bumps != null && (!Sees(bumps.uv) || color != null && color.uv != bumps.uv)) { Lost(ModelField.NormalSecond, code: "uvSet"); bumps = null; }
            var lead = color ?? bumps;
            if (lead == null) return;

            DetailSt(lead, urp, out var tiling, out var offset);
            target.SetTiling("_DetailAlbedoMap", tiling, offset);
            Kept(ModelField.TexOwnTiling, null, "_DetailAlbedoMap_ST");
            if (!urp) { target.SetFloat("_UVSec", lead.uv == UvSource.Uv1 ? 1f : 0f); if (lead.uv == UvSource.Uv1) Kept(ModelField.TexUvSet, null, "_UVSec"); }
            if (lead.transform.HasMotion || lead.transform.rotation != 0f) Near(color != null ? ModelField.DetailAlbedo : ModelField.NormalSecond, nameof(TexInput.transform), null, "uvMotion");
            var at = UvMath.St(new Vector4(tiling.x, tiling.y, offset.x, offset.y));
            if (urp) at = BakeJobs.Then(_uvMatrix, at);

            if (color != null) DetailColor(d, color, urp, at);
            if (bumps != null) DetailNormal(n, bumps, urp, tiling, offset, at);

            var mask = color != null ? Live(d.mask) : Live(n.mask);
            if (color != null && bumps != null && !Alike(mask, Live(n.mask))) Near(ModelField.NormalSecond, nameof(NormalLayer.mask), "_DetailMask", "sharedMask");
            if (mask != null && !(mask.IsConstant && mask.Constant >= 1f)) Channel(mask, 3, "_DetailMask", color != null ? ModelField.DetailAlbedo : ModelField.NormalSecond, nameof(DetailBlock.mask));
        }

        void DetailColor(DetailBlock d, TexInput color, bool urp, Matrix4x4 at)
        {
            bool fits = color.slice < 0 && (urp ? d.mode == DetailMode.X2Linear : d.mode == DetailMode.X2Srgb && d.strength == 1f);
            // URP brightens by at most 1 + strength. With 2 a new texture keeps what Standard's 4.59 makes of all but the brightest texels.
            float strength = fits ? Mathf.Clamp(d.strength, 0f, 2f) : 2f;
            if (urp) target.SetFloat("_DetailAlbedoMapScale", strength);
            if (fits)
            {
                target.SetTexture("_DetailAlbedoMap", color);
                Kept(ModelField.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap");
                if (!urp) return;
                if (strength == d.strength) Kept(ModelField.DetailAlbedo, nameof(DetailBlock.strength), "_DetailAlbedoMapScale"); else Near(ModelField.DetailAlbedo, nameof(DetailBlock.strength), "_DetailAlbedoMapScale", "clamped");
            }
            else if (!_options.CanBake(BakeKinds.MainColor)) Off(BakeKinds.MainColor, ModelField.DetailAlbedo, nameof(DetailBlock.albedo));
            else Bake(BakeJobs.Detail(new DetailBlock { albedo = Still(color), mode = d.mode, strength = d.strength }, null, urp ? DetailMode.X2Linear : DetailMode.X2Srgb, urp ? strength : 1f, model.baseColor.color, uv, at),
                "_DetailAlbedoMap", BakeKinds.MainColor, ModelField.DetailAlbedo, Rgb, null);
        }

        void DetailNormal(NormalLayer n, TexInput bumps, bool urp, Vector2 tiling, Vector2 offset, Matrix4x4 at)
        {
            float scale = urp ? Mathf.Clamp(n.scale, 0f, 2f) : n.scale;
            target.SetFloat("_DetailNormalMapScale", scale);
            if (scale == n.scale) Kept(ModelField.NormalSecond, nameof(NormalLayer.scale), "_DetailNormalMapScale"); else Near(ModelField.NormalSecond, nameof(NormalLayer.scale), "_DetailNormalMapScale", "clamped");
            DetailSt(bumps, urp, out var ownTiling, out var ownOffset);
            bool fits = bumps.slice < 0 && (ownTiling - tiling).sqrMagnitude < 1e-8f && (ownOffset - offset).sqrMagnitude < 1e-8f;
            if (!fits && _options.CanBake(BakeKinds.Normal))
            {
                Bake(BakeJobs.Normal(new NormalBlock { first = new NormalLayer { map = Still(bumps) } }, uv, at), "_DetailNormalMap", BakeKinds.Normal, ModelField.NormalSecond, ColorWriteMask.All, null);
                return;
            }
            target.SetTexture("_DetailNormalMap", bumps);
            if (!fits) { Off(BakeKinds.Normal, ModelField.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap", grade: Grade.Approx); return; }
            bool blends = model.normal.secondBlend == (urp ? NormalBlend.Rnm : NormalBlend.Whiteout) && (n.mask == null || model.normal.secondMaskLerp);
            if (blends) Kept(ModelField.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap"); else Near(ModelField.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap", "normalBlend");
        }

        static TexInput Still(TexInput t)
        {
            if (!t.transform.HasMotion && t.transform.rotation == 0f) return t;
            t = t.Clone();
            t.transform = new UvTransform { tiling = t.transform.tiling, offset = t.transform.offset };
            return t;
        }

        static bool Alike(ScalarInput a, ScalarInput b) =>
            a == b || a != null && b != null && a.tex?.texture == b.tex?.texture && a.mode == b.mode && a.weights == b.weights && a.scale == b.scale && a.offset == b.offset && Alike(a.times, b.times);

        /// <summary>The ST for a detail slot: in URP it comes on top of the main one, in Standard it stands alone.</summary>
        void DetailSt(TexInput t, bool urp, out Vector2 tiling, out Vector2 offset)
        {
            tiling = t.transform.tiling; offset = t.transform.offset;
            bool main = t.uvBase == UvBase.Main;
            if (main == urp) return;
            if (main) { offset += Vector2.Scale(uv.offset, tiling); tiling = Vector2.Scale(uv.tiling, tiling); return; }
            if (uv.tiling.x != 0f) tiling.x /= uv.tiling.x;
            if (uv.tiling.y != 0f) tiling.y /= uv.tiling.y;
            offset -= Vector2.Scale(uv.offset, tiling);
        }

        public void Height()
        {
            var h = model.height; var map = Live(h?.map);
            if (map == null || map.IsConstant || h.amplitude == 0f) return;
            float amplitude = h.amplitude, center = h.center;
            if (map.times == null && map.scale > 0f && map.offset >= 0f && map.scale + map.offset <= 1f)
            {
                amplitude *= map.scale; center = (center - map.offset) / map.scale;
                map = Copy(map); map.scale = 1f; map.offset = 0f;
            }
            if (!Channel(map, 1, "_ParallaxMap", ModelField.Height, nameof(HeightBlock.map))) return;
            float depth = Mathf.Clamp(amplitude, 0.005f, 0.08f);
            target.SetFloat("_Parallax", depth);
            if (depth == amplitude) Kept(ModelField.Height, nameof(HeightBlock.amplitude), "_Parallax"); else Near(ModelField.Height, nameof(HeightBlock.amplitude), "_Parallax", "clamped");
            if (Mathf.Abs(center - 0.5f) > 1e-3f) Near(ModelField.Height, nameof(HeightBlock.center), null, "heightCenter");
            if (h.steepParallax) Near(ModelField.Height, nameof(HeightBlock.steepParallax), null, "heightOneStep");
        }

        public void Occlusion()
        {
            var ao = Live(model.occlusion);
            if (ao == null || ao.IsConstant && ao.Constant >= 0.999f) return;
            // lerp(1, G, strength) is all the property can do.
            float strength = 1f;
            if (ao.tex != null && ao.times == null && ao.scale > 0f && ao.scale <= 1f && Mathf.Abs(ao.scale + ao.offset - 1f) < 1e-4f) { strength = ao.scale; ao = Copy(ao); ao.scale = 1f; ao.offset = 0f; }
            if (!Channel(ao, 1, "_OcclusionMap", ModelField.Occlusion, null)) return;
            target.SetFloat("_OcclusionStrength", strength);
            Kept(ModelField.Occlusion, nameof(ScalarInput.scale), "_OcclusionStrength");
        }

        // ── Emission ──

        /// <summary>The emissions as a still picture: color with everything constant multiplied in, texture, mask. What only moves or reacts to light is gone, and reported.</summary>
        List<(EmissionBlock e, int i)> Emissions()
        {
            var list = new List<(EmissionBlock, int)>();
            for (int i = 0; i < model.emissions.Count; i++)
            {
                var e = model.emissions[i]; var mask = Live(e.mask); var map = Live(e.map);
                float strength = e.strength * (e.blink?.max ?? 1f);
                if (mask != null && mask.IsConstant) { strength *= mask.Constant; mask = null; }
                if (e.color.IsBlack || strength <= 0f) continue;
                if (map != null && map.uv != UvSource.Uv0 || !OnUv0(mask)) { Lost(ModelField.Emission, null, i, "uvSet"); continue; }
                LostIf(e.blink != null, ModelField.EmissionBlink, null, i);
                LostIf(e.colorOverTime != null, ModelField.Emission, nameof(EmissionBlock.colorOverTime), i);
                LostIf(e.fluorescence > 0f, ModelField.Emission, nameof(EmissionBlock.fluorescence), i);
                if (e.blend != BlendKind.Add) Near(ModelField.Emission, nameof(EmissionBlock.blend), null, "emissionAdded", i);
                list.Add((new EmissionBlock { color = e.color * strength, map = map, useMapAlpha = e.useMapAlpha && map != null, mask = mask, albedoTint = e.albedoTint, fadeWithAlpha = e.fadeWithAlpha, gi = e.gi }, i));
            }
            return list;
        }

        /// <param name="fades">In the target, emission fades out together with the color.</param>
        public void Emission(bool fades)
        {
            target.SetColor("_EmissionColor", ColorValue.Black, 1f);
            var list = Emissions();
            if (list.Count == 0) return;
            var (first, at) = list[0];
            if (Blends) foreach (var (e, i) in list) if (e.fadeWithAlpha != fades) Near(ModelField.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", i);

            bool alone = list.Count == 1, plain = first.mask == null && !first.useMapAlpha && first.albedoTint == 0f;
            if (alone && plain && FitOf(first.map) != Fit.Resample)
            {
                Emit(target, first, first.color, first.map?.texture);
                Kept(ModelField.Emission, nameof(EmissionBlock.color), "_EmissionColor", at);
                if (first.map != null) Kept(ModelField.Emission, nameof(EmissionBlock.map), "_EmissionMap", at);
                return;
            }
            if (_options.CanBake(BakeKinds.Emission))
            {
                // With only one, its color stays a property that can still be edited.
                var color = alone ? first.color : ColorValue.White;
                var parts = list.Select(x => x.e).ToList();
                if (alone) parts[0] = new EmissionBlock { color = ColorValue.White, map = first.map, useMapAlpha = first.useMapAlpha, mask = first.mask, albedoTint = first.albedoTint, gi = first.gi };
                var notes = alone ? new List<ReportEntry> { Kept(ModelField.Emission, nameof(EmissionBlock.color), "_EmissionColor", at) } : list.Select(x => Merged(ModelField.Emission, x.i)).ToList();
                Bake(BakeJobs.EmissionStack(parts, model.baseColor, uv, _uvMatrix), "_EmissionMap", BakeKinds.Emission, ModelField.Emission, Rgb, (t, h) =>
                {
                    if (h.Error != null) { foreach (var entry in notes) Failed(entry, h); return; }
                    var k = Rest(h);
                    Emit(t, first, new ColorValue(color.r * k.x, color.g * k.y, color.b * k.z), Baked(h));
                }, true).index = alone ? at : -1;
                return;
            }
            // A mask must not be left out: what is dark would light up. Alone, it can stand in for the texture.
            foreach (var (e, i) in list)
            {
                var map = e.mask == null ? e.map : e.map == null ? e.mask.tex : null;
                bool shows = map != null ? FitOf(map) == Fit.Direct && (e.mask == null || e.mask.times == null && e.mask.scale == 1f && e.mask.offset == 0f && e.mask.SingleChannel != 3) : e.mask == null;
                if (shows && emitted == null) { Emit(target, e, e.color, map?.texture); Off(BakeKinds.Emission, ModelField.Emission, index: i, grade: Grade.Approx); }
                else Off(BakeKinds.Emission, ModelField.Emission, index: i);
            }
        }

        void Emit(IMaterialAccess t, EmissionBlock e, ColorValue color, Texture map)
        {
            if (color.IsBlack) return;
            t.SetColor("_EmissionColor", color, 1f);
            t.SetBaked("_EmissionMap", map);
            emitted = e;
        }

        /// <summary>For WriteDarkEmission: what a shader without a mask for it can take. False = write nothing: without its mask, what is dark would light up later as well.</summary>
        public static bool Dark(EmissionBlock dark, out TexInput map, out ColorValue color)
        {
            map = Live(dark.map);
            color = dark.color * (dark.strength * DarkReader.Part(dark));
            return !DarkReader.IsMasked(dark) && DarkReader.SameAlpha(dark, false);
        }
    }
}
