using System;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Model → Toon Lit and Standard Lite. Both use the ST of _MainTex for every texture.</summary>
    internal sealed class VRChatMobileWriter : VRChatWriter
    {
        public VRChatMobileWriter(MaterialModel model, IMaterialAccess target, WriteOptions options, WriteResult result) : base(model, target, options, result) { }

        // ── Toon Lit ──

        /// <summary>texture · vertex color · (light · attenuation + ambient L0): no N·L, no color property. The rest goes into the texture or is gone.</summary>
        public void ToonLit()
        {
            Opaque();
            _base.Surface(null);
            int from = _result.report.Count;
            var plan = _base.PlanBase(true, true, m.surface.mode == SurfaceMode.PremultipliedTexture);
            // Emission lies under the light here.
            for (int i = from, count = _result.report.Count; i < count; i++)
            {
                var e = _result.report[i];
                if (e.field != F.Emission) continue;
                if (e.grade == Grade.Exact) { e.grade = Grade.Approx; e.code = "beforeLight"; }
                else if (e.grade == Grade.Baked) Near(F.Emission, null, null, "beforeLight", e.index);
            }
            var ao = PaintedOcclusion();
            var shade = PaintedShade();
            if (ao == null && shade == null) _base.WriteBase(plan, "_MainTex", null);
            else Paint(plan, ao, shade);

            var l = m.lighting;
            switch (l.model)
            {
                case LightingModel.Flat: Kept(F.LightingFlat, null, null); break;
                case LightingModel.Lambert: Near(F.LightingLambert, null, null, "shadingClose"); break;
                case LightingModel.Unlit: Near(F.LightingUnlit, null, null, "shadingClose"); break;
            }
            if (l.model != LightingModel.Unlit && l.receiveShadow > 0f) Kept(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), null);
            LoseLight(true);
            VertexColor();

            LostIf(m.normal?.first != null && shade == null, F.NormalMap);
            LostIf(m.normal?.second != null, F.NormalSecond);
            LostIf(m.blinnPhong != null, F.BlinnPhong);
            if (m.pbr != null) { Lost(m.pbr.workflow == PbrWorkflow.Metallic ? F.PbrMetallic : F.PbrSpecularWorkflow); Lost(F.PbrSmoothness); }
            LostIf(m.toonSpec != null, F.ToonSpec);
            for (int i = 0; i < m.matcaps.Count; i++) Lost(F.Matcap, null, i);
            for (int i = 0; i < m.rims.Count; i++) Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i);
            LostIf(m.outline != null, F.Outline);
            LoseCommon();
            Fallback();
            VRChatShared.Limit(_result, _options);
            int queue = Queue;
            _result.finish = target =>
            {
                target.SetPass("ShadowCaster", m.surface.castShadow);
                target.SetQueue(queue);
            };
        }

        /// <summary>Toon Lit always multiplies by the vertex colors.</summary>
        void VertexColor()
        {
            float v = m.baseColor.vertexColor;
            if (v == 1f) Kept(F.BaseVertexColor, nameof(BaseBlock.vertexColor), null);
            else
            {
                if (v > 0f) Near(F.BaseVertexColor, nameof(BaseBlock.vertexColor), null, "vertexStrength");
                Warn("vertexColorMultiplied");
            }
        }

        /// <summary>Occlusion goes into the color; null = there is none, or it can't.</summary>
        ScalarInput PaintedOcclusion()
        {
            var ao = Live(m.occlusion);
            if (ao == null || ao.IsConstant && ao.Constant >= 0.999f) return null;
            if (!OnUv0(ao)) { Lost(F.Occlusion, code: "uvSet"); return null; }
            if (!_options.CanBake(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, F.Occlusion); return null; }
            Near(F.Occlusion, null, "_MainTex", "aoInColor");
            return ao;
        }

        /// <summary>With the switch on, the shadow is painted into the texture, lit from above and in front; that needs a normal map. Otherwise it is gone.</summary>
        ToonShadeBlock PaintedShade()
        {
            var shade = m.shade;
            if (m.lighting.model != LightingModel.Toon || shade == null || shade.ramp == null && shade.steps.Count == 0) return null;
            bool ramp = shade.ramp != null;
            void Each(Action<F> report) { if (ramp) report(F.ShadeRamp); else for (int i = 0; i < shade.steps.Count; i++) report(Step(i)); }
            bool bumps = Live(m.normal?.first?.map) != null || Live(m.normal?.second?.map) != null;
            if (!_options.Toggle(ConverterSettings.MobileShadowsToggle) || !bumps) { Each(f => Lost(f)); return null; }
            if (!_options.CanBake(BakeKinds.MainColor)) { Each(f => Off(BakeKinds.MainColor, f)); return null; }
            var steps = ramp ? VRChatShared.Steps(shade.ramp, 3) : shade.steps;
            if (steps == null || steps.Count == 0) { Each(f => Lost(f, code: ramp ? "rampUnread" : "notInTarget")); return null; }
            var painted = new ToonShadeBlock { strength = shade.strength, selfTint = shade.selfTint };
            painted.steps.AddRange(steps);
            Each(f => Add(Grade.Baked, f, null, "_MainTex", "merged", -1));
            if (ramp) Near(F.ShadeRamp, null, null, "rampSteps", -1).args = new[] { steps.Count.ToString() };
            LostIf(shade.sdf != null, F.ShadeSdf);
            LostIf(shade.border != null, F.ShadeBorderTint);
            return painted;
        }

        static F Step(int i) => i == 0 ? F.ShadeStep1 : i == 1 ? F.ShadeStep2 : F.ShadeStep3;

        void Paint(BasePlan plan, ScalarInput ao, ToonShadeBlock shade)
        {
            t.SetTiling("_MainTex", _uv.tiling, _uv.offset);
            if (!_uv.IsIdentity) Kept(F.MainUvTiling, null, "_MainTex_ST");
            // What stays when the texture can't be made.
            t.SetTexture("_MainTex", plan.map);
            var job = BakeJobs.BaseStack(new BaseStackInput
            {
                baseColor = plan.Block, includeColor = true, detail = plan.detail, layers = plan.layers, emissions = plan.emissions, occlusion = ao, shade = shade,
                normal = shade != null ? m.normal : null, unpremultiply = plan.unpremultiply
            }, _uv, _uvMatrix);
            Bake(job, "_MainTex", BakeKinds.MainColor, F.BaseMap, -1, Rgb, null);
            if (plan.map != null) Kept(F.BaseMap, nameof(BaseBlock.map), "_MainTex");
        }

        // ── Standard Lite ──

        /// <summary>Standard's inputs on the ST of _MainTex: metallic = R · _Metallic, smoothness = A · _Glossiness, one texture for both. No transparency, only the front, no other lights than the main one.</summary>
        public void StandardLite()
        {
            Opaque();
            _base.Surface(null);
            var plan = _base.PlanBase(false, false, m.surface.mode == SurfaceMode.PremultipliedTexture);
            var shines = Shines(plan);
            _base.WriteBase(plan, "_MainTex", "_Color");
            LiteShine(shines);
            _base.Normal(true);
            _base.Detail(false);
            _base.Occlusion();
            _base.Emission(false);
            if (m.emissions.Count > 0 && m.emissions[0].color.Max > 1f) Warn("inspectorResets", "_EmissionColor");

            float v = m.baseColor.vertexColor;
            if (v == 1f) Kept(F.BaseVertexColor, nameof(BaseBlock.vertexColor), null);
            else if (v > 0f) Near(F.BaseVertexColor, nameof(BaseBlock.vertexColor), null, "vertexStrength");
            bool vertex = v >= 0.5f;

            var l = m.lighting;
            switch (l.model)
            {
                case LightingModel.Lambert: Kept(F.LightingLambert, null, null); break;
                case LightingModel.Flat: Lost(F.LightingFlat); break;
                case LightingModel.Unlit: Lost(F.LightingUnlit); break;
                default:
                    if (m.shade == null) break;
                    for (int i = 0; i < m.shade.steps.Count; i++) Lost(Step(i));
                    LostIf(m.shade.ramp != null, F.ShadeRamp);
                    LostIf(m.shade.sdf != null, F.ShadeSdf);
                    LostIf(m.shade.border != null, F.ShadeBorderTint);
                    break;
            }
            LoseLight(true);
            LostIf(l.indirectFlatten > 0f, F.LightingFlat, nameof(LightingBlock.indirectFlatten));
            LostIf(m.toonSpec != null, F.ToonSpec);
            for (int i = 0; i < m.matcaps.Count; i++) Lost(F.Matcap, null, i);
            for (int i = 0; i < m.rims.Count; i++) Lost(m.rims[i].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i);
            LostIf(m.outline != null, F.Outline);
            LoseCommon();
            Fallback();
            VRChatShared.Limit(_result, _options);

            var w = _base; int queue = Queue;
            bool aa = _options.mapOnly || (m.pbr?.specularAA ?? true);
            t.SetFloat("_EnableGeometricSpecularAA", aa ? 1f : 0f);
            _result.finish = target =>
            {
                var emits = w.emitted;
                target.Material.globalIlluminationFlags = VRChatShared.EmissionFlags(emits);
                // As the inspector sets them (StandardLiteShaderGUI.SetMaterialKeywords).
                target.SetKeyword("_NORMALMAP", HasTexture(target, "_BumpMap") || HasTexture(target, "_DetailNormalMap"));
                target.SetKeyword("_METALLICGLOSSMAP", HasTexture(target, "_MetallicGlossMap"));
                target.SetKeyword("_DETAIL", HasTexture(target, "_DetailAlbedoMap") || HasTexture(target, "_DetailNormalMap"));
                target.SetKeyword("_EMISSION", emits != null);
                target.SetKeyword("_SPECULARHIGHLIGHTS_OFF", target.GetFloat("_SpecularHighlights", 0f) == 0f);
                target.SetKeyword("_GLOSSYREFLECTIONS_OFF", target.GetFloat("_GlossyReflections", 0f) == 0f);
                target.SetKeyword("_ENABLE_GEOMETRIC_SPECULAR_AA", aa);
                target.SetKeyword("DISABLE_VERTEX_COLORING", !vertex);
                target.SetPass("ShadowCaster", m.surface.castShadow);
                target.SetQueue(queue);
            };
        }

        static bool HasTexture(IMaterialAccess target, string property) => target.Has(property) && target.Material.GetTexture(property) != null;

        /// <summary>The texture is the original when metallic is its R and smoothness its A (or a number); otherwise a new one. Both numbers multiply.</summary>
        void LiteShine((ScalarInput metallic, ScalarInput smoothness, float highlight, float environment)? shines)
        {
            t.SetBaked("_MetallicGlossMap", null);
            if (shines == null)
            {
                // Plain diffuse: neither metal nor highlights nor reflections.
                t.SetFloat("_Metallic", 0f); t.SetFloat("_Glossiness", 0f);
                t.SetFloat("_SpecularHighlights", 0f); t.SetFloat("_GlossyReflections", 0f);
                return;
            }
            var (metallic, smooth, highlight, environment) = shines.Value;
            Switch("_SpecularHighlights", highlight, F.PbrHighlight, nameof(PbrBlock.highlight));
            Switch("_GlossyReflections", environment, F.PbrEnvironment, nameof(PbrBlock.environment));
            if (m.pbr != null && Mathf.Abs(m.pbr.reflectance - 0.04f) > 0.002f) Near(F.PbrReflectance, nameof(PbrBlock.reflectance), null, "reflectanceFixed");
            float km = Pull(ref metallic), ks = Pull(ref smooth);
            t.SetFloat("_Metallic", km); t.SetFloat("_Glossiness", ks);
            bool metallicWorkflow = m.pbr?.workflow == PbrWorkflow.Metallic;
            if (metallic == null && smooth == null)
            {
                if (metallicWorkflow) Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_Metallic");
                if (m.pbr != null) Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Glossiness");
                return;
            }
            // The original when everything is where the shader looks for it.
            var map = metallic?.tex ?? smooth.tex;
            bool fits = map != null && map.uv == UvSource.Uv0 && map.slice < 0 && Same(BakeJobs.UvMatrix(map, _uv), _uvMatrix)
                && (metallic == null || Reads(metallic, 0, map)) && (smooth == null || Reads(smooth, 3, map));
            if (fits && metallic == null && km != 0f) fits = false;
            if (fits && smooth == null && ks != 0f) fits = false;
            if (fits)
            {
                t.SetTexture("_MetallicGlossMap", map);
                if (metallicWorkflow) Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_MetallicGlossMap");
                Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_MetallicGlossMap");
                return;
            }
            if (!OnUv0(metallic) || !OnUv0(smooth))
            {
                Lost(OnUv0(metallic) ? F.PbrSmoothness : F.PbrMetallic, code: "uvSet");
                if (!OnUv0(metallic)) { t.SetFloat("_Metallic", km * Middle(metallic)); metallic = null; km = 1f; }
                if (!OnUv0(smooth)) { t.SetFloat("_Glossiness", ks * Middle(smooth)); smooth = null; ks = 1f; }
                if (metallic == null && smooth == null) return;
            }
            if (!_options.CanBake(BakeKinds.Masks))
            {
                if (metallic != null) { t.SetFloat("_Metallic", km * Middle(metallic)); Off(BakeKinds.Masks, F.PbrMetallic, nameof(PbrBlock.metallic), grade: Grade.Approx); }
                if (smooth != null) { t.SetFloat("_Glossiness", ks * Middle(smooth)); Off(BakeKinds.Masks, F.PbrSmoothness, nameof(PbrBlock.smoothness), grade: Grade.Approx); }
                return;
            }
            // A number goes into the texture as 1, the property keeps it.
            Bake(BakeJobs.Pack(metallic ?? ScalarInput.Const(1f), null, null, smooth ?? ScalarInput.Const(1f), _uv, _uvMatrix), "_MetallicGlossMap", BakeKinds.Masks, metallicWorkflow || metallic != null ? F.PbrMetallic : F.PbrSmoothness, -1,
                ColorWriteMask.Red | ColorWriteMask.Alpha, null);
            if (metallicWorkflow) Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_MetallicGlossMap");
            if (m.pbr != null) Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_MetallicGlossMap");
        }

        static bool Reads(ScalarInput v, int channel, TexInput map) => v.tex == map && v.SingleChannel == channel && v.scale == 1f && v.offset == 0f && v.times == null;

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(a[row, col] - b[row, col]) > 1e-4f) return false;
            return true;
        }

        /// <summary>Highlights and reflections can only be on or off.</summary>
        void Switch(string property, float amount, F field, string member)
        {
            t.SetFloat(property, amount > 0f ? 1f : 0f);
            if (m.pbr == null) return;
            if (amount == 0f || amount == 1f) Kept(field, member, property); else Near(field, member, property, "onOff");
        }
    }
}
