using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Graphlit/Toon and Toon Outline (q9 §2.7): lilToon's two shadow layers, one MatCap and one rim before the light, emission after it, an outline in object space.</summary>
    internal sealed partial class GraphlitWriter
    {
        /// <summary>A line this many times as narrow comes closest to a smoothstep (q6 §10.2).</summary>
        const float SmoothWidth = 1.266f;

        /// <param name="outline">Toon Outline: it has the outline pass.</param>
        public void Toon(bool outline)
        {
            Surface(UnityWriter.Fades(m));
            // Its own alpha mask; the base plan then leaves it alone.
            var alpha = m.alpha;
            bool own = AlphaMask(alpha);
            BasePlan plan;
            if (own) m.alpha = null;
            try { plan = _base.PlanBase(true, false, Premultiplied); }
            finally { m.alpha = alpha; }
            _base.WriteBase(plan, "_MainTex", "_Color");
            _base.Normal(true);
            ToonLight();
            ToonShade();
            ToonMatcap();
            ToonRim();
            Emission(false, true);
            if (_emitted != null && ActivePipeline.Current == PipelineMask.Urp) Warn("graphlitToonEmissionUrp", "_Toggle_EMISSION");
            ToonOutline(outline);
            ToonRest();
            _result.finish = Finish;
        }

        /// <summary>R of _AlphaMask on the raw UV, multiplied into the alpha.</summary>
        bool AlphaMask(AlphaBlock a)
        {
            t.SetBaked("_AlphaMask", null);
            var mask = Live(a?.mask);
            if (mask == null || mask.IsConstant || _mode == SurfaceMode.Opaque || a.combine != AlphaCombine.Multiply || a.scale != 1f || a.offset != 0f || a.fresnel != null || !OnUv0(mask)) return false;
            bool direct = mask.SingleChannel == 0 && mask.scale == 1f && mask.offset == 0f && mask.times == null && Fits(mask.tex, _uv, Matrix4x4.identity);
            if (!direct && !_options.CanBake(BakeKinds.Masks)) return false;
            return Channel(mask, "_AlphaMask", 0, Matrix4x4.identity, F.AlphaMask, nameof(AlphaBlock.mask), null);
        }

        /// <summary>OpenLit's flat light: the brightest ambient light plus the main light, at most 1.</summary>
        void ToonLight()
        {
            var l = m.lighting;
            if (l.model == LightingModel.Unlit || l.unlit > 0f) Near(F.LightingUnlit, null, null, "shadingClose");
            else if (l.model == LightingModel.Flat) Kept(F.LightingFlat, null, null);
            // The main light only counts by √½ there (Toon Light.hlsl), other toon shaders add it whole.
            if (l.model != LightingModel.Unlit && l.unlit < 1f) Near(F.LightingMinMax, null, null, "graphlitSun");
            if (l.max is float max && Mathf.Abs(max - 1f) > 1e-3f || l.min is float min && min > 1e-3f) Near(F.LightingMinMax, nameof(LightingBlock.max), null, "shadingClose");
            if (l.model != LightingModel.Unlit && l.indirectFlatten < 1f) Near(F.LightingFlat, nameof(LightingBlock.indirectFlatten), null, "ambientFlat");
            LostIf(l.monochrome > 0f, F.LightingMonochrome);
            LostIf(l.direction != null, F.LightingDirection);
        }

        // ── Shadows ──

        void ToonShade()
        {
            var l = m.lighting; var b = m.shade;
            if (l.model == LightingModel.Lambert) { ToonLambert(); return; }
            var steps = l.model != LightingModel.Toon || b == null ? new List<ShadeStep>() : b.ramp != null ? FromRamp(b.ramp) : b.steps.Where(s => s.strength > 0f).ToList();
            for (int i = 2; i < steps.Count; i++) Lost(F.ShadeStep1 + Mathf.Min(i, 2), null, -1, "tooMany");
            if (steps.Count == 0) { t.SetFloat("_ShadowStrength", 0f); return; }

            var strength = Live(b.strength);
            float total = strength == null ? 1f : strength.IsConstant ? strength.Constant : Middle(strength);
            if (strength != null && !strength.IsConstant) Near(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_ShadowStrength", "average");
            else if (total != 1f) Kept(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_ShadowStrength");
            t.SetFloat("_ShadowStrength", Mathf.Clamp01(total));
            t.SetFloat("_ShadowMainStrength", Mathf.Clamp01(b.selfTint));
            if (b.selfTint > 0f) Kept(F.ShadeStep1, nameof(ToonShadeBlock.selfTint), "_ShadowMainStrength");
            Step(steps[0], "_Shadow", 0);
            if (steps.Count > 1) Step(steps[1], "_Shadow2nd", 1);
            else { var c = t.GetColor("_Shadow2ndColor", ColorValue.Black, out _); t.SetColor("_Shadow2ndColor", c, 0f); }

            if (steps.Any(s => s.receiveShadow > 0f) && b.receiveMode != ShadowReceiveMode.BeforeBorder) Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), null, "shadowReceive");
            if (steps.Take(2).Any(s => s.receiveShadow < 1f)) Add(Grade.Dropped, F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), null, "alwaysReceives", -1);
            t.SetColor("_ShadowBorderColor", b.border?.color ?? ColorValue.Black, 1f);
            t.SetFloat("_ShadowBorderRange", Mathf.Clamp01(b.border?.range ?? 0f));
            if (b.border != null) { Kept(F.ShadeBorderTint, nameof(BorderTintBlock.color), "_ShadowBorderColor"); Kept(F.ShadeBorderTint, nameof(BorderTintBlock.range), "_ShadowBorderRange"); }
            LostIf(b.sdf != null, F.ShadeSdf);
            LostIf(b.flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            LostIf(b.backfaceShadow > 0f, F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            LostIf(b.environmentStrength > 0f, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            LostIf(steps.Take(2).Any(s => Live(s.borderMap) != null), F.ShadeBorderMap);
            LostIf(steps.Take(2).Any(s => Live(s.blurMap) != null), F.ShadeBorderMap, nameof(ShadeStep.blurMap));
            LostIf(steps.Take(2).Any(s => s.normalStrength != 1f), F.ShadeStep1, nameof(ShadeStep.normalStrength));
        }

        /// <summary>saturate(N · L) on half Lambert is the part from .5 to 1; a dark gray stands for the ambient light, which Graphlit shades too.</summary>
        void ToonLambert()
        {
            t.SetFloat("_ShadowStrength", 1f); t.SetFloat("_ShadowMainStrength", 0f);
            t.SetFloat("_ShadowBorder", 0.75f); t.SetFloat("_ShadowBlur", 0.5f);
            t.SetColor("_ShadowColor", ColorValue.Gray(0.25f), 1f);
            var c = t.GetColor("_Shadow2ndColor", ColorValue.Black, out _); t.SetColor("_Shadow2ndColor", c, 0f);
            t.SetColor("_ShadowBorderColor", ColorValue.Black, 1f); t.SetFloat("_ShadowBorderRange", 0f);
            Near(F.LightingLambert, null, "_ShadowStrength", "lambert");
            if (m.lighting.receiveShadow < 1f) Add(Grade.Dropped, F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), null, "alwaysReceives", -1);
        }

        List<ShadeStep> FromRamp(RampInput r)
        {
            var colors = r.samples != null && r.samples.Length > 0 ? r.samples : PoiyomiReader.Row(Live(r.map)?.texture, r.row);
            if (colors == null) { Lost(F.ShadeRamp); return new List<ShadeStep>(); }
            var fit = RampMath.FindSteps(colors, 2);
            float width = r.range.y - r.range.x;
            foreach (var s in fit.steps) { s.min = r.range.x + s.min * width; s.max = r.range.x + s.max * width; s.receiveShadow = r.receiveShadow; }
            Near(F.ShadeRamp, null, "_ShadowBorder", "rampSteps", -1).args = new[] { fit.steps.Count.ToString() };
            return fit.steps;
        }

        /// <summary>border ± blur / 2, cut at 0 and 1; color × the light, then × the main color; its alpha is the strength of the layer.</summary>
        void Step(ShadeStep s, string n, int index)
        {
            var field = F.ShadeStep1 + index;
            float min = s.min, max = s.max;
            string code = null;
            if (s.curve == EdgeCurve.Smoothstep && max > min) { float c = 0.5f * (min + max), half = 0.5f * (max - min) / SmoothWidth; min = c - half; max = c + half; code = "softCurve"; }
            if (min < -1e-4f || max > 1.0001f) code = "clamped";
            min = Mathf.Clamp01(min); max = Mathf.Clamp01(max);
            t.SetFloat(n + "Border", 0.5f * (min + max)); t.SetFloat(n + "Blur", max - min);
            if (code == null) { Kept(field, nameof(ShadeStep.min), n + "Border"); Kept(field, nameof(ShadeStep.max), n + "Blur"); }
            else { Near(field, nameof(ShadeStep.min), n + "Border", code); Near(field, nameof(ShadeStep.max), n + "Blur", code); }

            // Graphlit multiplies the main color in afterwards: a color of its own comes close as its ratio to the main color.
            var color = s.color; var map = Live(s.map);
            switch (s.source)
            {
                case ShadeSource.Albedo:
                case ShadeSource.AlbedoTimesMap when map == null:
                    Kept(s.source == ShadeSource.Albedo ? F.ShadeColorAlbedo : F.ShadeColorMap, nameof(ShadeStep.color), n + "Color");
                    break;
                case ShadeSource.AlbedoTimesMap:
                    color *= Average(map);
                    Near(F.ShadeColorMap, nameof(ShadeStep.map), n + "Color", "average");
                    break;
                default:
                    var own = color * Average(map);
                    var main = m.baseColor.color * Average(Live(m.baseColor.map));
                    color = new ColorValue(Ratio(own.r, main.r), Ratio(own.g, main.g), Ratio(own.b, main.b));
                    Near(F.ShadeColorMap, nameof(ShadeStep.map), n + "Color", "average");
                    break;
            }
            t.SetColor(n + "Color", color, Mathf.Clamp01(s.strength));
            if (s.strength < 1f) Kept(field, nameof(ShadeStep.strength), n + "Color");
        }

        static float Ratio(float a, float b) => b > 1e-3f ? Mathf.Clamp01(a / b) : 1f;

        // ── MatCap and rim, before the light ──

        /// <summary>Added to the main color: color × texture × RGB of the mask, which goes with the main UV.</summary>
        void ToonMatcap()
        {
            t.SetBaked("_MatCapBlendMask", null);
            t.SetFloat("_UseMatCap", 0f);
            int at = -1;
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                var c = m.matcaps[i];
                if (Live(c.map) == null) continue;
                if (c.blend != BlendKind.Add) Lost(F.MatcapBlend, nameof(MatcapBlock.blend), i);
                else if (at >= 0) Lost(F.Matcap, null, i, "tooMany");
                else at = i;
            }
            if (at < 0) return;
            var x = m.matcaps[at]; var map = Live(x.map);
            t.SetFloat("_UseMatCap", 1f);
            var color = x.color * x.strength;
            var mask = Live(x.mask);
            if (mask != null && mask.IsConstant) { color *= mask.Constant; mask = null; }
            bool alpha = x.useMapAlpha && Holes(map), plain = !alpha && x.map.transform.IsIdentity && x.blurMip <= 0f;
            t.SetColor("_MatCapColor", color, 1f);
            if (plain) { t.SetTexture("_MatCapTex", map); Kept(F.Matcap, nameof(MatcapBlock.map), "_MatCapTex", at); }
            else if (_options.CanBake(BakeKinds.MatCap))
            {
                var entry = Add(Grade.Baked, F.Matcap, nameof(MatcapBlock.map), "_MatCapTex", null, at);
                var mode = alpha ? MatcapBake.AlphaIntoRgb : MatcapBake.Plain;
                Bake(BakeJobs.Matcap(x, mode, false, Matrix4x4.identity), "_MatCapTex", BakeKinds.MatCap, F.Matcap, at, Rgb, (target, h) =>
                {
                    if (h.Error != null) { Failed(entry, h); return; }
                    target.SetBaked("_MatCapTex", h.IsConstant ? null : h.Texture);
                    var k = Rest(h);
                    target.SetColor("_MatCapColor", (alpha ? x.color * x.strength : color) * new ColorValue(k.x, k.y, k.z), 1f);
                });
            }
            else { t.SetTexture("_MatCapTex", map); Off(BakeKinds.MatCap, F.Matcap, nameof(MatcapBlock.map), "_MatCapTex", at, Grade.Approx); }
            Kept(F.Matcap, nameof(MatcapBlock.color), "_MatCapColor", at);

            if (mask != null)
            {
                if (mask.mode == MaskMode.Rgb && mask.scale == 1f && mask.offset == 0f && mask.times == null && Fits(mask.tex)) { t.SetTexture("_MatCapBlendMask", mask.tex); Kept(F.MatcapMask, nameof(MatcapBlock.mask), "_MatCapBlendMask", at); }
                else if (OnUv0(mask) && _options.CanBake(BakeKinds.Masks))
                {
                    // Each channel is the strength of its own color channel.
                    var c = mask.mode == MaskMode.Rgb ? Enumerable.Range(0, 3).Select(i => ScalarInput.From(mask.tex, i, mask.scale, mask.offset)).ToArray() : new[] { mask, mask, mask };
                    if (mask.mode == MaskMode.Rgb && mask.times != null) foreach (var v in c) v.times = mask.times;
                    Bake(BakeJobs.Pack(c[0], c[1], c[2], null, _uv, _uvMatrix), "_MatCapBlendMask", BakeKinds.Masks, F.MatcapMask, at, Rgb, null);
                    Add(Grade.Baked, F.MatcapMask, nameof(MatcapBlock.mask), "_MatCapBlendMask", null, at);
                }
                else if (!OnUv0(mask)) Lost(F.MatcapMask, nameof(MatcapBlock.mask), at, "uvSet");
                else Off(BakeKinds.Masks, F.MatcapMask, nameof(MatcapBlock.mask), "_MatCapBlendMask", at);
            }
            if (x.order == LightOrder.AfterLighting) Near(F.MatcapAfter, nameof(MatcapBlock.order), "_UseMatCap", "beforeLight", at);
            else Kept(F.MatcapBefore, nameof(MatcapBlock.order), "_UseMatCap", at);
            if (x.lit < 1f) Lost(F.MatcapUnlit, nameof(MatcapBlock.lit), at);
            if (x.up != MatcapUp.Camera || x.perspective) Near(F.Matcap, nameof(MatcapBlock.up), null, "matcapView", at);
            LostIf(x.albedoTint > 0f, F.Matcap, nameof(MatcapBlock.albedoTint), at);
            LostIf(x.shadowMask > 0f, F.Matcap, nameof(MatcapBlock.shadowMask), at);
            LostIf(x.customNormal != null, F.MatcapCustomNormal, null, at);
            LostIf(x.normalStrength != 1f, F.Matcap, nameof(MatcapBlock.normalStrength), at);
            LostIf(x.uv1Blend != Vector2.zero, F.Matcap, nameof(MatcapBlock.uv1Blend), at);
            LostIf(x.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), at);
        }

        /// <summary>smoothstep(min, max, pow(1 − N·V, power)) × R of the mask on the raw UV; added to the main color, or multiplying it.</summary>
        void ToonRim()
        {
            t.SetBaked(GraphlitReader.RimMask, null);
            t.SetFloat("_UseRim", 0f);
            int at = -1;
            for (int i = 0; i < m.rims.Count; i++)
            {
                var r = m.rims[i];
                bool fits = r.blend == BlendKind.Add || r.blend == BlendKind.Multiply;
                if (!fits) Lost(F.Rim, nameof(RimBlock.blend), i);
                else if (at >= 0) Lost(r.blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i, "tooMany");
                else at = i;
            }
            if (at < 0) return;
            var x = m.rims[at];
            var field = x.blend == BlendKind.Multiply ? F.RimShade : F.Rim;
            t.SetFloat("_UseRim", 1f);
            t.SetFloat("_RimBlendMode", x.blend == BlendKind.Multiply ? 1f : 0f);
            var color = x.color * x.strength;
            var mask = Live(x.mask);
            if (mask != null && mask.IsConstant) { color *= mask.Constant; mask = null; }
            t.SetColor("_RimColor", color, 1f);
            Kept(field, nameof(RimBlock.color), "_RimColor", at);

            // pow(v + lift, p) reaches a value t where pow(v, p) reaches (t^(1/p) − lift)^p: the same border, a little other shape in between.
            float p = Mathf.Max(x.power, 1e-4f);
            float Shift(float edge) => x.lift > 0f ? Mathf.Pow(Mathf.Clamp01(Mathf.Pow(Mathf.Clamp01(edge), 1f / p) - x.lift), p) : edge;
            float min = Shift(x.min), max = Shift(x.max);
            t.SetFloat("_RimFresnelPower", p); t.SetFloat("_RimMin", min); t.SetFloat("_RimMax", max);
            Kept(field, nameof(RimBlock.power), "_RimFresnelPower", at);
            string code = x.lift > 0f ? "rimLift" : x.curve != EdgeCurve.Smoothstep && x.max > x.min ? "rimCurve" : null;
            if (code == null) { Kept(F.RimEdge, nameof(RimBlock.min), "_RimMin", at); Kept(F.RimEdge, nameof(RimBlock.max), "_RimMax", at); }
            else Near(F.RimEdge, x.lift > 0f ? nameof(RimBlock.lift) : nameof(RimBlock.curve), "_RimMin", code, at);

            if (mask != null) Channel(mask, GraphlitReader.RimMask, 0, Matrix4x4.identity, F.RimMask, nameof(RimBlock.mask), null, at);
            if (x.order == LightOrder.AfterLighting) Near(field, nameof(RimBlock.order), "_UseRim", "beforeLight", at);
            if (x.lit < 1f) Lost(F.RimUnlit, nameof(RimBlock.lit), at);
            LostIf(x.shadowMask > 0f, field, nameof(RimBlock.shadowMask), at);
            LostIf(x.albedoTint > 0f, field, nameof(RimBlock.albedoTint), at);
            LostIf(x.normalStrength != 1f, field, nameof(RimBlock.normalStrength), at);
            LostIf(x.faces != FaceSide.Both, field, nameof(RimBlock.faces), at);
            LostIf(x.direction != null, F.RimDirection, null, at);
        }

        // ── Outline ──

        /// <summary>Object space: normal × width × .01 × lerp(1, saturate(distance), .3) × R of the mask on the raw UV; color × its texture with its own ST, lit like the surface.</summary>
        void ToonOutline(bool outline)
        {
            var o = m.outline;
            bool any = o != null && o.width > 0f;
            // Without the outline pass the values do nothing and stay as they are.
            if (!outline) { if (any) Lost(F.Outline); return; }
            t.SetBaked("_OutlineWidthMask", null);
            if (!any) { t.SetFloat("_OutlineWidth", 0f); return; }
            var mask = Live(o.mask);
            float k = 1f;
            if (mask != null && mask.IsConstant) { k = mask.Constant; mask = null; }
            float width = o.width * k / 0.01f;
            t.SetFloat("_OutlineWidth", width);
            Kept(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            if (o.space != OutlineSpace.Object) Near(o.space == OutlineSpace.Screen ? F.OutlineScreen : F.Outline, nameof(OutlineBlock.space), "_OutlineWidth", "outlineScale");
            if (Mathf.Abs(o.nearFade - 0.3f) > 1e-3f || o.nearFade > 0f && Mathf.Abs(o.nearFadeDistance - 1f) > 1e-3f) Near(F.Outline, nameof(OutlineBlock.nearFade), "_OutlineWidth", "outlineNear");
            if (mask != null) Channel(mask, "_OutlineWidthMask", 0, Matrix4x4.identity, F.OutlineMask, nameof(OutlineBlock.mask), null);

            t.SetColor("_OutlineColor", o.color, 1f);
            Kept(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");
            var map = Live(o.map);
            t.SetBaked("_OutlineTex", null);
            if (map != null)
            {
                if (map.uv == UvSource.Uv0 && map.slice < 0 && !map.transform.HasMotion && map.transform.rotation == 0f)
                {
                    t.SetTexture("_OutlineTex", map);
                    RawSt(map, out var tiling, out var offset);
                    t.SetTiling("_OutlineTex", tiling, offset);
                    Kept(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTex");
                }
                else { t.SetColor("_OutlineColor", o.color * Average(map), 1f); Near(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineColor", "average"); }
            }
            LostIf(o.adjust != null && map != null, F.OutlineMap, nameof(OutlineBlock.adjust));
            if (o.lit < 1f) Lost(F.OutlineUnlit, nameof(OutlineBlock.lit));
            LostIf(o.albedoTint > 0f, F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint));
            LostIf(o.vertexWidth != VertexChannel.None || o.vertexNormal, F.OutlineVertexColor);
            LostIf(o.depthOffset != 0f, F.OutlineDepthOffset);
            LostIf(o.highlight != null, F.Outline, nameof(OutlineBlock.highlight));
            LostIf(o.stencil != null && !o.stencil.IsDefault, F.SurfaceStencil, nameof(OutlineBlock.stencil));
        }

        // ── What Toon does not have ──

        void ToonRest()
        {
            var p = m.pbr;
            LostIf(m.mainUv.HasMotion || m.mainUv.rotation != 0f || m.uvMotionMask != null, F.MainUvMotion);
            LostIf(m.shiftBackfaceUv, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
            LostIf(m.baseColor.vertexColor > 0f || m.baseColor.vertexAlpha > 0f, F.BaseVertexColor);
            LostIf(m.normal?.second != null, F.NormalSecond);
            LostIf(m.height != null, F.Height);
            var ao = Live(m.occlusion);
            LostIf(ao != null && !(ao.IsConstant && ao.Constant >= 0.999f), F.Occlusion);
            if (p != null)
            {
                bool shines = p.highlight > 0f || p.environment > 0f;
                LostIf(p.workflow == PbrWorkflow.Specular, F.PbrSpecularWorkflow);
                LostIf(p.workflow == PbrWorkflow.Metallic && !(p.metallic.IsConstant && p.metallic.Constant == 0f), F.PbrMetallic);
                LostIf(shines && !(p.smoothness.IsConstant && p.smoothness.Constant == 0f), F.PbrSmoothness);
                LostIf(p.clearCoat != null, F.PbrClearCoat);
                LostIf(p.sheen != null, F.PbrSheen);
                LostIf(p.anisotropy != 0f, F.PbrAnisotropy);
            }
            LostIf(m.blinnPhong != null, F.BlinnPhong);
            LostIf(m.toonSpec != null, F.ToonSpec);
            LostIf(m.hairSpec != null, F.HairSpec);
            LostIf(m.backlight != null, F.Backlight);
            LostIf(m.glitter != null, F.Glitter);
            LostIf(m.dissolve != null, F.Dissolve);
            LostIf(m.distanceFade != null, F.DistanceFade);
            LostIf(m.refraction != null, F.Refraction);
            LostIf(m.gem != null, F.Gem);
            LostIf(m.fur != null, F.Fur);
            LostIf(m.udim != null, F.Udim);
            LostIf(m.extra.depthRim != null, F.DepthRim);
            Extras();
        }
    }
}
