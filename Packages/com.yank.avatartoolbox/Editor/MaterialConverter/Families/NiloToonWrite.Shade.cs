using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class NiloToonWriter
    {
        /// <summary>How much wider a smoothstep has to be than a straight edge that looks the same (q3 §2.1).</summary>
        const float SmoothWidth = 1.266f;

        /// <summary>Default mode where it is the same: one soft border, the main color times a tint. Everything else in lilToon's mode, which has lilToon's formulas (q7 §5.7).</summary>
        void Shade()
        {
            var l = m.lighting; var b = m.shade;
            var steps = l.model == LightingModel.Toon && b != null && b.ramp == null ? b.steps.Where(s => s.strength > 0f).Take(3).ToList() : new List<ShadeStep>();
            LostIf(l.model == LightingModel.Toon && b != null && b.steps.Count(s => s.strength > 0f) > 3, F.ShadeStep3, null, -1);
            if (b != null) t.SetFloat("_BackFaceForceShadow", Mathf.Clamp01(b.backfaceShadow));
            if (b != null && b.backfaceShadow > 0f) Kept(F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow), "_BackFaceForceShadow");
            switch (l.model)
            {
                case LightingModel.Unlit:
                    Receive(0f);
                    LostIf(Live(m.occlusion) != null, F.Occlusion);
                    return;
                case LightingModel.Flat:
                    t.SetFloat("_EnableShadowColor", 0f);
                    Receive(l.receiveShadow);
                    Kept(F.LightingFlat, null, "_EnableShadowColor");
                    Occlusion();
                    return;
                case LightingModel.Lambert:
                    Lambert();
                    Occlusion();
                    return;
            }
            if (b == null) { Receive(l.receiveShadow); Occlusion(); return; }
            if (b.ramp != null) { Ramp(b); Occlusion(); return; }
            if (steps.Count == 0) { t.SetFloat("_EnableShadowColor", 0f); Receive(l.receiveShadow); Occlusion(); return; }
            if (DefaultFits(b, steps)) { DefaultMode(b, steps[0]); return; }
            LilMode(b, steps);
        }

        void Receive(float amount)
        {
            t.SetFloat("_ReceiveURPShadowMapping", amount > 0f ? 1f : 0f);
            t.SetFloat("_ReceiveURPShadowMappingAmount", Mathf.Clamp01(amount));
            if (amount > 0f) Kept(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_ReceiveURPShadowMapping");
        }

        /// <summary>saturate(N · L) and black shadows that ambient light shines into, as near as the default mode comes.</summary>
        void Lambert()
        {
            t.SetFloat("_CelShadeMidPoint", 0.5f); t.SetFloat("_CelShadeSoftness", 0.5f);
            Plain(ColorValue.Black);
            Receive(m.lighting.receiveShadow);
            Near(F.LightingLambert, null, "_CelShadeMidPoint", "lambert");
        }

        /// <summary>The shadow color is the main color times this, nothing else changes it.</summary>
        void Plain(ColorValue tint)
        {
            t.SetFloat("_EnableShadowColor", 1f);
            t.SetColor("_SelfShadowTintColor", tint, 1f);
            t.SetFloat("_SelfShadowAreaHSVStrength", 0f);
            t.SetFloat("_LitToShadowTransitionAreaIntensity", 0f);
            t.SetFloat("_OverrideBySkinShadowTintColor", 0f);
            t.SetFloat("_OverrideByFaceShadowTintColor", 0f);
        }

        bool DefaultFits(ToonShadeBlock b, List<ShadeStep> steps)
        {
            if (steps.Count != 1 || b.border != null || b.flat != null || b.environmentStrength > 0f) return false;
            var s = steps[0];
            if (s.curve != EdgeCurve.Smoothstep || Live(s.blurMap) != null || s.strength < 1f) return false;
            if (b.strength != null && !b.strength.IsConstant) return false;
            if (Live(s.borderMap) != null && (b.borderMapMode != BorderMapMode.MultiplyResult || Live(m.occlusion) != null)) return false;
            if (b.sdf != null && !(b.sdf.layout == SdfLayout.Mirrored && m.source.isFace && OnMain(Live(b.sdf.map)))) return false;
            var map = Live(s.map);
            if (s.source == ShadeSource.Lut) return false;
            if (s.source != ShadeSource.Albedo && map != null && !OnMain(map)) return false;
            return s.source != ShadeSource.Map || map != null;
        }

        /// <summary>smoothstep(mid − soft, mid + soft, N · L): mid = min + max − 1, soft = max − min, in h = N·L/2 + 1/2.</summary>
        void DefaultMode(ToonShadeBlock b, ShadeStep s)
        {
            float mid = s.min + s.max - 1f, soft = s.max - s.min;
            float clamped = Mathf.Clamp(soft, 0.001f, 1f);
            foreach (string suffix in new[] { "", "ForFaceArea" })
            {
                t.SetFloat("_CelShadeMidPoint" + suffix, mid); t.SetFloat("_CelShadeSoftness" + suffix, clamped);
            }
            if (clamped == soft) { Kept(F.ShadeStep1, nameof(ShadeStep.min), "_CelShadeMidPoint"); Kept(F.ShadeStep1, nameof(ShadeStep.max), "_CelShadeSoftness"); }
            else Near(F.ShadeStep1, nameof(ShadeStep.max), "_CelShadeSoftness", "clamped");
            t.SetFloat("_MainLightNonSkinDiffuseNormalMapStrength", s.normalStrength);
            Kept(F.ShadeStep1, nameof(ShadeStep.normalStrength), "_MainLightNonSkinDiffuseNormalMapStrength");
            float strength = b.strength?.Constant ?? 1f;
            t.SetFloat("_MainLightIgnoreCelShade", 1f - strength); t.SetFloat("_MainLightIgnoreCelShadeForFaceArea", 1f - strength);
            if (strength < 1f) Kept(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_MainLightIgnoreCelShade");
            t.SetFloat("_SelfShadowAlbedoMulStrength", Mathf.Clamp01(b.selfTint));
            if (b.selfTint > 0f) Kept(F.ShadeStep1, nameof(ToonShadeBlock.selfTint), "_SelfShadowAlbedoMulStrength");

            var map = Live(s.map);
            if (s.source == ShadeSource.Albedo || map == null) Plain(s.color);
            else
            {
                // Replace: texture × tint × the main color without its texture. Multiply: texture × tint × the main color.
                bool replace = s.source == ShadeSource.Map;
                Plain(ColorValue.White);
                t.SetTexture("_OverrideShadowColorTex", map);
                t.SetColor("_OverrideShadowColorTexTintColor", replace ? Ratio(s.color, m.baseColor.color) : s.color, 1f);
                t.SetFloat("_OverrideShadowColorByTexMode", replace ? 0f : 1f);
                t.SetFloat("_OverrideShadowColorTexIgnoreAlphaChannel", s.mapAlphaIsWeight ? 0f : 1f);
                Need("_UseOverrideShadowColorByTexture", "_OverrideShadowColorTex");
                Kept(F.ShadeColorMap, nameof(ShadeStep.map), "_OverrideShadowColorTex");
            }
            Kept(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_SelfShadowTintColor");
            Receive(s.receiveShadow);
            if (b.receiveMode == ShadowReceiveMode.BeforeBorder && s.receiveShadow > 0f) Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), "_ReceiveURPShadowMapping", "shadowReceive");

            if (b.sdf is SdfShadeBlock sdf)
            {
                var w = Vector4.zero; w[Mathf.Clamp(sdf.channel, 0, 3)] = 1f;
                t.SetTexture("_FaceShadowGradientMap", sdf.map);
                t.SetVector("_FaceShadowGradientMapChannel", w);
                t.SetFloat("_FaceShadowGradientMapUVxInvert", sdf.reverse ? 0f : 1f);
                bool flip = sdf.scale < 0f;
                t.SetFloat("_FaceShadowGradientMapInvertColor", flip ? 1f : 0f);
                t.SetFloat("_FaceShadowGradientOffset", sdf.offset - (flip ? 1f : 0f));
                t.SetFloat("_FaceShadowGradientResultSoftness", sdf.softness);
                Need("_UseFaceShadowGradientMap", "_FaceShadowGradientMap");
                if (Mathf.Abs(Mathf.Abs(sdf.scale) - 1f) > 1e-4f) Near(F.ShadeSdf, nameof(SdfShadeBlock.scale), "_FaceShadowGradientMap", "sdfFormat"); else Kept(F.ShadeSdf, null, "_FaceShadowGradientMap");
            }
            // The default mode's occlusion is what pushed the border, after it.
            if (Live(s.borderMap) is ScalarInput ao) NativeOcclusion(ao, F.ShadeBorderMap, nameof(ShadeStep.borderMap), false);
            else Occlusion();
        }

        static ColorValue Ratio(ColorValue color, ColorValue of)
        {
            float Part(float a, float c) => c > 1e-3f ? a / c : 1f;
            return new ColorValue(Part(color.r, of.r), Part(color.g, of.g), Part(color.b, of.b));
        }

        /// <summary>The model's occlusion, as NiloToon's occlusion, which darkens like shadow.</summary>
        void Occlusion()
        {
            var v = Live(m.occlusion);
            if (v == null || v.IsConstant && v.Constant >= 0.999f) return;
            NativeOcclusion(v, F.Occlusion, null, true);
        }

        void NativeOcclusion(ScalarInput v, F field, string member, bool approx)
        {
            // lerp(1, mask, strength) is a mask scaled by the strength with 1 − strength added.
            float strength = 1f;
            if (v.tex != null && v.times == null && v.scale > 0f && v.scale <= 1f && Mathf.Abs(v.scale + v.offset - 1f) < 1e-4f) { strength = v.scale; v = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights }; }
            else if (v.tex != null && v.times == null && v.scale < 0f && v.scale >= -1f && Mathf.Abs(v.offset - 1f) < 1e-4f) { strength = -v.scale; v = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = -1f, offset = 1f }; }
            if (v.IsConstant) { strength = 1f - v.Constant; v = null; }
            if (v != null && Mask(v, new MaskSlot("_OcclusionMap", "_OcclusionMapChannelMask", "_OcclusionMapInvertColor", "_OcclusionRemapStart", "_OcclusionRemapEnd"), BakeKinds.Masks, field, member) < 0f) return;
            if (v == null) { Lost(field, member, -1, "average"); return; }
            t.SetFloat("_OcclusionStrength", strength);
            Need("_UseOcclusion", "_OcclusionMap");
            if (approx) Near(field, member, "_OcclusionStrength", "aoAsShadow"); else Kept(field, member, "_OcclusionStrength");
        }

        // ── Ramp ──

        void Ramp(ToonShadeBlock b)
        {
            var r = b.ramp;
            var map = Live(r.map);
            t.SetFloat("_RampLightTexMode", 1f);
            if ((r.samples == null || r.samples.Length == 0) && map != null)
            {
                t.SetTexture("_RampLightingTex", map);
                t.SetFloat("_RampLightingTexSampleUvY", r.row);
                t.SetFloat("_RampLightingNdotLRemapStart", r.range.x); t.SetFloat("_RampLightingNdotLRemapEnd", r.range.y);
                Need("_UseRampLightingTex", "_RampLightingTex");
                Kept(F.ShadeRamp, nameof(ToonShadeBlock.ramp), "_RampLightingTex");
            }
            else if (_options.CanBake(BakeKinds.Shadow))
            {
                Bake(BakeJobs.Ramp(b, TextureStats.Average(m.baseColor), true), "_RampLightingTex", BakeKinds.Shadow, F.ShadeRamp, Rgb, null);
                t.SetFloat("_RampLightingTexSampleUvY", 0.5f);
                Need("_UseRampLightingTex", "_RampLightingTex");
                Add(Grade.Baked, F.ShadeRamp, nameof(ToonShadeBlock.ramp), "_RampLightingTex", "shadeRamp", -1);
            }
            else Off(BakeKinds.Shadow, F.ShadeRamp, nameof(ToonShadeBlock.ramp));
            Receive(r.receiveShadow);
            if (b.strength != null) Lost(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
            LostIf(b.sdf != null, F.ShadeSdf);
        }

        // ── lilToon's mode ──

        void LilMode(ToonShadeBlock b, List<ShadeStep> steps)
        {
            t.SetFloat("_ShadowColorMode", 1f);
            t.SetFloat("_EnableShadowColor", 1f);
            Density(b, steps);
            bool third = steps.Count == 2 && (steps[1].borderMap?.SingleChannel == 2 || steps[1].blurMap?.SingleChannel == 2);
            var slots = new ShadeStep[3];
            for (int i = 0; i < steps.Count; i++) slots[i == 1 && third ? 2 : i] = steps[i];
            _table = steps.Any(s => s.source == ShadeSource.Lut && Live(s.map) != null) && steps.All(s => Live(s.map) == null ? s.source != ShadeSource.Map : s.source == ShadeSource.Lut);
            t.SetFloat("_lilShadowColorType", _table ? 1f : 0f);

            var widen = new float[] { 1f, 1f, 1f };
            bool widens = slots.Any(s => Live(s?.blurMap) != null);
            if (widens && !Channels("_lilShadowBlurMask", F.ShadeBorderMap, nameof(ShadeStep.blurMap), slots.Select(s => Live(s?.blurMap)).ToArray(), BakeKinds.Shadow))
                for (int i = 0; i < 3; i++) widen[i] = Middle(Live(slots[i]?.blurMap));
            float receive = 0f;
            for (int i = 0; i < 3; i++)
            {
                string n = i == 0 ? "_lilShadow" : i == 1 ? "_lilShadow2nd" : "_lilShadow3rd";
                if (slots[i] == null) { Without(n); continue; }
                WriteStep(slots[i], n, steps.IndexOf(slots[i]), i, widen[i], widens);
                receive = Mathf.Max(receive, slots[i].receiveShadow);
            }
            // The shader multiplies each step's share by the material's amount; the steps get theirs divided by it.
            float amount = Mathf.Clamp01(Mathf.Max(receive, m.lighting.receiveShadow));
            t.SetFloat("_ReceiveURPShadowMapping", amount > 0f ? 1f : 0f);
            t.SetFloat("_ReceiveURPShadowMappingAmount", amount > 0f ? amount : 1f);
            for (int i = 0; i < 3; i++)
                if (slots[i] != null && amount > 0f) t.SetFloat((i == 0 ? "_lilShadow" : i == 1 ? "_lilShadow2nd" : "_lilShadow3rd") + "Receive", Mathf.Clamp01(slots[i].receiveShadow / amount));
            if (b.receiveMode != ShadowReceiveMode.BeforeBorder && receive > 0f) Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), "_lilShadowReceive", "shadowReceive");

            bool pushes = slots.Any(s => Live(s?.borderMap) != null);
            if (pushes) Pushes(slots, b.borderMapMode);
            Tint(b.border);
            t.SetFloat("_lilShadowMainStrength", Mathf.Clamp01(b.selfTint)); t.SetFloat("_lilShadowEnvStrength", Mathf.Clamp01(b.environmentStrength));
            if (b.selfTint > 0f) Kept(F.ShadeStep1, nameof(ToonShadeBlock.selfTint), "_lilShadowMainStrength");
            if (b.environmentStrength > 0f) Kept(F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength), "_lilShadowEnvStrength");
            if (!pushes) LilOcclusion();
            else LostIf(Live(m.occlusion) is ScalarInput ao && !(ao.IsConstant && ao.Constant >= 0.999f), F.Occlusion);
        }

        bool _table;                                               // the shadow color textures are tables (LUT)

        void Without(string n) { t.SetColor(n + "Color", t.GetColor(n + "Color", ColorValue.Black, out _), 0f); }

        /// <summary>A band of color is on by default, and only black switches it off.</summary>
        void Tint(BorderTintBlock border)
        {
            t.SetColor("_lilShadowBorderColor", border?.color ?? ColorValue.Black, 1f); t.SetFloat("_lilShadowBorderRange", border?.range ?? 0f);
            if (border == null) return;
            Kept(F.ShadeBorderTint, nameof(BorderTintBlock.color), "_lilShadowBorderColor"); Kept(F.ShadeBorderTint, nameof(BorderTintBlock.range), "_lilShadowBorderRange");
        }

        void WriteStep(ShadeStep s, string n, int index, int slot, float widen, bool masked)
        {
            var field = F.ShadeStep1 + index;
            float middle = 0.5f * (s.min + s.max), half = 0.5f * (s.max - s.min) * widen;
            Edge(n + "Border", n + "Blur", middle - half, middle + half, s.curve, !masked, field, nameof(ShadeStep.min), nameof(ShadeStep.max));
            t.SetFloat(n + "NormalStrength", s.normalStrength); t.SetFloat(n + "Receive", Mathf.Clamp01(s.receiveShadow));
            Kept(field, nameof(ShadeStep.normalStrength), n + "NormalStrength");
            if (s.receiveShadow > 0f) Kept(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), n + "Receive", index);
            ShadeColor(s, n, index, slot == 0 ? 1f : s.strength);
            Kept(field, nameof(ShadeStep.color), n + "Color");
        }

        /// <param name="cut">lilToon cuts both ends off at 0 and 1. With a mask on the width it depends on the mask, so they have to stay.</param>
        void Edge(string border, string blur, float min, float max, EdgeCurve curve, bool cut, F field, string low, string high)
        {
            string code = null;
            if (curve == EdgeCurve.Smoothstep && max > min) { float c = 0.5f * (min + max), half = 0.5f * (max - min) / SmoothWidth; min = c - half; max = c + half; code = "softCurve"; }
            if (cut)
            {
                if (min < -1e-4f || max > 1.0001f) code = "clamped";
                min = Mathf.Clamp01(min); max = Mathf.Clamp01(max);
            }
            t.SetFloat(border, 0.5f * (min + max)); t.SetFloat(blur, max - min);
            if (code == null) { Kept(field, low, border); Kept(field, high, blur); } else { Near(field, low, border, code); Near(field, high, blur, code); }
        }

        /// <summary>lilToon's shadow color: lerp(main color, texture, its alpha) × color.</summary>
        void ShadeColor(ShadeStep s, string n, int index, float alpha)
        {
            string texture = n + "ColorTex", name = n + "Color";
            var b = m.baseColor;
            var map = Live(s.map); var under = Live(b.map);
            var color = s.color;
            bool plain = under == null && b.adjust == null;
            if (s.source == ShadeSource.Albedo || map == null && s.source != ShadeSource.Map) { }
            else if (_table && OnMain(map) || _table && s.source == ShadeSource.Lut) { t.SetTexture(texture, map); Kept(F.ShadeColorMap, nameof(ShadeStep.map), texture, index); }
            else if (map == null)
            {
                // A color that does not depend on the texture: white takes the place of the texture.
                if (plain) color = Ratio(color, b.color);
                else if (_options.CanBake(BakeKinds.Shadow))
                {
                    var rough = Ratio(color, TextureStats.Average(b)); float a = alpha;
                    Bake(BakeJobs.Solid(ColorValue.White), texture, BakeKinds.Shadow, F.ShadeColorMap, ColorWriteMask.All, (x, h) => { if (h.Error != null) x.SetColor(name, rough, a); else x.SetBaked(texture, h.Texture); }, index);
                }
                else { Off(BakeKinds.Shadow, F.ShadeColorMap, nameof(ShadeStep.map), name, index, Grade.Approx); color = Ratio(color, TextureStats.Average(b)); }
            }
            else if (s.source == ShadeSource.Map && OnMain(map) && s.mapAlphaIsWeight == ImportedAs.HasAlpha(map.texture))
            {
                t.SetTexture(texture, map);
                Kept(F.ShadeColorMap, nameof(ShadeStep.map), texture, index);
            }
            else if (s.source == ShadeSource.AlbedoTimesMap && plain && !s.mapAlphaIsWeight && OnMain(map) && !ImportedAs.HasAlpha(map.texture))
            {
                t.SetTexture(texture, map);
                color *= b.color;
                Kept(F.ShadeColorMap, nameof(ShadeStep.map), texture, index);
            }
            else
            {
                var close = s.source == ShadeSource.Lut ? color : color * Average(map);
                bool onSet = map.uv == UvSource.Uv0 && (under == null || under.uv == UvSource.Uv0);
                if (onSet && _options.CanBake(BakeKinds.Shadow))
                {
                    float a = alpha;
                    Bake(BakeJobs.ShadeColor(b, new[] { s }, null, 0f, ShadeSource.Map, m.mainUv, _uvMatrix), texture, BakeKinds.Shadow, F.ShadeColorMap, Rgb, (x, h) =>
                    {
                        if (h.Error != null) return;
                        if (h.IsConstant) { x.SetColor(name, Ratio(new ColorValue(h.Constant.x, h.Constant.y, h.Constant.z), TextureStats.Average(b)), a); return; }
                        x.SetBaked(texture, h.Texture);
                        x.SetColor(name, new ColorValue(h.HdrScale.x, h.HdrScale.y, h.HdrScale.z), a);
                    }, index);
                    Add(Grade.Baked, F.ShadeColorMap, nameof(ShadeStep.map), texture, null, index);
                }
                else if (!onSet) Near(F.ShadeColorMap, nameof(ShadeStep.map), name, "average", index);
                else Off(BakeKinds.Shadow, F.ShadeColorMap, nameof(ShadeStep.map), name, index, Grade.Approx);
                color = close;
            }
            t.SetColor(name, color, alpha);
        }

        /// <summary>The number to take when its texture can't be used: the middle of what it can give.</summary>
        static float Middle(ScalarInput v) => v == null ? 1f : v.IsConstant ? v.Constant : Mathf.Clamp01((v.tex == null ? v.scale : v.scale * 0.5f) + v.offset) * Middle(v.times);

        static bool ReadsOnly(ScalarInput v, int channel) => v?.tex != null && v.SingleChannel == channel && v.scale == 1f && v.offset == 0f && v.times == null;

        /// <summary>Three numbers into the red, green and blue of one texture of lilToon's mode; null = 1. False = it stays empty.</summary>
        bool Channels(string property, F field, string member, ScalarInput[] v, BakeKinds kind)
        {
            TexInput first = null; bool direct = true; var reads = (ColorWriteMask)0;
            for (int i = 0; i < 3; i++)
            {
                if (v[i] == null) continue;
                if (!OnUv0(v[i])) { Lost(field, member, -1, "uvSet"); return false; }
                reads |= Only(i);
                if (!ReadsOnly(v[i], i) || first != null && first.texture != v[i].tex.texture || !OnMain(v[i].tex)) direct = false;
                first = first ?? v[i].tex;
            }
            if (reads == 0) return false;
            if (direct) { t.SetTexture(property, first); Kept(field, member, property); return true; }
            if (!_options.CanBake(kind)) { Off(kind, field, member, property, -1, Grade.Approx); return false; }
            Bake(BakeJobs.Pack(v[0], v[1], v[2], null, m.mainUv, _uvMatrix), property, kind, field, reads, null);
            Add(Grade.Baked, field, member, property, null, -1);
            return true;
        }

        /// <summary>One number into the red channel, or all four when wanted; the multiplier comes back.</summary>
        static void Split(ScalarInput v, out ScalarInput raw, out float scale, out float offset)
        {
            raw = null; scale = 1f; offset = 0f;
            if (v == null) return;
            if (v.IsConstant) { scale = 0f; offset = v.Constant; return; }
            if (v.times == null && v.mode == MaskMode.Weighted && v.SingleChannel >= 0) { raw = new ScalarInput { tex = v.tex, weights = v.weights }; scale = v.scale; offset = v.offset; return; }
            raw = v;
        }

        void Shift(float[] scale, float[] offset)
        {
            // lilToon's AO remap: (c − min) / (max − min) = c × scale + offset.
            for (int i = 0; i < 3; i++)
            {
                float k = Mathf.Abs(scale[i]) < 1e-4f ? 1e4f * Mathf.Sign(scale[i] == 0f ? 1f : scale[i]) : scale[i];
                float lo = -offset[i] / k, hi = (1f - offset[i]) / k;
                if (scale[i] == 0f) { lo = offset[i] >= 1f ? -1.01f : 1.01f; hi = lo + 1e-3f; }
                t.SetFloat($"_lilShadowAO{i + 1}Min", Mathf.Clamp(lo, -0.01f, 1.01f)); t.SetFloat($"_lilShadowAO{i + 1}Max", Mathf.Clamp(hi, -0.01f, 1.01f));
            }
        }

        /// <summary>Textures that push the borders: lilToon multiplies the light by them, or the result.</summary>
        void Pushes(ShadeStep[] slots, BorderMapMode mode)
        {
            t.SetFloat("_lilShadowPostAO", mode == BorderMapMode.MultiplyResult ? 1f : 0f);
            float[] scale = { 1f, 1f, 1f }, offset = new float[3];
            if (mode == BorderMapMode.AddToNdotL)
            {
                // What is added can only be turned into what is multiplied around one border, so the first one decides.
                var first = slots.First(s => Live(s?.borderMap) != null);
                if (!OnUv0(Live(first.borderMap))) { Lost(F.ShadeBorderMap, nameof(ShadeStep.borderMap), -1, "uvSet"); return; }
                if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, F.ShadeBorderMap, nameof(ShadeStep.borderMap)); return; }
                for (int i = 0; i < 3; i++) if (slots[i] != null && Live(slots[i].borderMap) == null) { scale[i] = 0f; offset[i] = 1f; }
                Shift(scale, offset);
                Bake(BakeJobs.BorderMap(first, mode, BorderMapMode.MultiplyInput, m.mainUv, _uvMatrix), "_lilShadowBorderMask", BakeKinds.Shadow, F.ShadeBorderMap, Rgb, null);
                Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_lilShadowBorderMask", "borderMapClose");
                return;
            }
            var raw = new ScalarInput[3];
            for (int i = 0; i < 3; i++) if (slots[i] != null) Split(Live(slots[i].borderMap), out raw[i], out scale[i], out offset[i]);
            if (raw.Any(v => v != null) && !Channels("_lilShadowBorderMask", F.ShadeBorderMap, nameof(ShadeStep.borderMap), raw, BakeKinds.Shadow))
                for (int i = 0; i < 3; i++) if (raw[i] != null) { offset[i] += scale[i] * Middle(raw[i]); scale[i] = 0f; }
            Shift(scale, offset);
        }

        /// <summary>lilToon's mode has no occlusion of its own: the border texture acts on the finished border, so what is occluded lies in shadow.</summary>
        void LilOcclusion()
        {
            var v = Live(m.occlusion);
            if (v == null) return;
            Split(v, out var raw, out float scale, out float offset);
            if (raw == null && offset >= 1f) return;
            if (raw != null && !Channels("_lilShadowBorderMask", F.Occlusion, null, new[] { raw, raw, raw }, BakeKinds.Masks)) return;
            t.SetFloat("_lilShadowPostAO", 1f);
            Shift(new[] { scale, scale, scale }, new[] { offset, offset, offset });
            Near(F.Occlusion, null, "_lilShadowBorderMask", "aoAsShadow");
        }

        /// <summary>One texture does three things: how dense the shadow is, where it is flat, or the shadow of a face.</summary>
        void Density(ToonShadeBlock b, List<ShadeStep> steps)
        {
            float strength = steps[0].strength;
            var density = Live(b.strength);
            var sdf = Live(b.sdf?.map) == null ? null : b.sdf; var flat = b.flat;
            if (sdf != null && Face(sdf, density, steps, ref strength)) LostIf(flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            else if (flat != null)
            {
                t.SetFloat("_lilShadowMaskType", 1f); t.SetFloat("_lilShadowFlatBorder", flat.border); t.SetFloat("_lilShadowFlatBlur", flat.blur);
                Kept(F.ShadeStrengthMask, nameof(ToonShadeBlock.flat), "_lilShadowMaskType");
                if (Live(flat.mask) != null) Mask(flat.mask, new MaskSlot("_lilShadowStrengthMask", null, fixedChannel: 0), BakeKinds.Shadow, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
                strength *= Middle(density);
                if (density != null && !density.IsConstant) Near(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_lilShadowStrength", "average");
            }
            else if (density != null && !density.IsConstant)
            {
                Split(density, out var raw, out float scale, out float offset);
                if (raw != null && raw.SingleChannel >= 0 && raw.times == null && offset == 0f && scale > 0f && scale <= 1f)
                {
                    float k = Mask(raw, new MaskSlot("_lilShadowStrengthMask", null, fixedChannel: 0), BakeKinds.Shadow, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
                    strength *= k < 0f ? Middle(density) : scale * k;
                }
                else
                {
                    float k = Mask(density, new MaskSlot("_lilShadowStrengthMask", null, fixedChannel: 0), BakeKinds.Shadow, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
                    strength *= k < 0f ? Middle(density) : k;
                }
            }
            else strength *= density?.Constant ?? 1f;
            t.SetFloat("_lilShadowStrength", strength);
            if (strength != 1f) Kept(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_lilShadowStrength");
        }

        bool Face(SdfShadeBlock sdf, ScalarInput density, List<ShadeStep> steps, ref float strength)
        {
            if (sdf.map.uv != UvSource.Uv0) { Lost(F.ShadeSdf, null, -1, "uvSet"); return false; }
            if (sdf.layout == SdfLayout.Mirrored)
            {
                if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, F.ShadeSdf); return false; }
                Bake(BakeJobs.Sdf(sdf, SdfLayout.RightLeftRG, m.mainUv, _uvMatrix), "_lilShadowStrengthMask", BakeKinds.Shadow, F.ShadeSdf, ColorWriteMask.All, null);
                Near(F.ShadeSdf, null, "_lilShadowStrengthMask", "sdfFormat");
                strength *= Middle(density);
                // g × scale + offset > 1 − cos θ is the same as cos θ / 2 + g / 2 + 1/4 > 3/4 − offset / 2. The other borders keep their distance to the first.
                float border = 0.75f - 0.5f * sdf.offset, move = border - 0.5f * (steps[0].min + steps[0].max);
                for (int i = 0; i < steps.Count; i++)
                {
                    var s = steps[i] = Copy(steps[i]);
                    s.min += move; s.max += move;
                    if (i == 0) { s.min = border - 0.5f * sdf.softness; s.max = border + 0.5f * sdf.softness; s.curve = EdgeCurve.Linear; }
                }
            }
            else
            {
                // Its alpha is the density.
                Split(density, out var raw, out float scale, out float offset);
                bool plain = raw == null ? !ImportedAs.HasAlpha(sdf.map.texture) : raw.tex.texture == sdf.map.texture && ReadsOnly(raw, 3);
                if (plain && OnMain(sdf.map)) { t.SetTexture("_lilShadowStrengthMask", sdf.map); Kept(F.ShadeSdf, null, "_lilShadowStrengthMask"); strength *= raw == null ? offset == 0f && scale == 1f ? 1f : offset : scale; }
                else if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, F.ShadeSdf); return false; }
                else
                {
                    Bake(BakeJobs.Pack(ScalarInput.From(sdf.map, 0), ScalarInput.From(sdf.map, 1), ScalarInput.From(sdf.map, 2), density, m.mainUv, _uvMatrix), "_lilShadowStrengthMask", BakeKinds.Shadow, F.ShadeSdf, ColorWriteMask.All, null);
                    Add(Grade.Baked, F.ShadeSdf, null, "_lilShadowStrengthMask", null, -1);
                }
            }
            t.SetFloat("_lilShadowMaskType", 2f); t.SetFloat("_lilShadowFlatBlur", sdf.vertical);
            return true;
        }

        static ShadeStep Copy(ShadeStep s) => new ShadeStep
        {
            min = s.min, max = s.max, curve = s.curve, source = s.source, color = s.color, map = s.map, mapAlphaIsWeight = s.mapAlphaIsWeight, strength = s.strength,
            normalStrength = s.normalStrength, receiveShadow = s.receiveShadow, borderMap = s.borderMap, blurMap = s.blurMap
        };
    }
}
