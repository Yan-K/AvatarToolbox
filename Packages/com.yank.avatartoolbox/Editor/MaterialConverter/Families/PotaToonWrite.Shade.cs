using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class PotaToonWriter
    {
        // ── Light and shadow ──

        /// <summary>One border, linear in half Lambert: _BaseStep is its middle, _StepSmoothness half its width (q8 §B9). _ShadeColor takes the place of _BaseColor, it does not multiply it.</summary>
        void Shade()
        {
            var l = m.lighting;
            bool fur = _kind == PotaKind.Fur;
            if (!fur) { t.SetInt("_UseMidTone", 0); t.SetInt("_UseDarknessMode", 0); }
            if (_kind == PotaKind.Toon) t.SetInt("_UseFaceSDFShadow", 0);
            t.SetInt("_UseShadeMap", 0);
            Receive(l.receiveShadow);
            if (_unlit)
            {
                // Simple's recipe for unlit: color and shadow black, the main texture glows (finish), no midtone, no ambient light.
                Border(0.5f, 0.5f, F.LightingUnlit, false);
                t.SetFloat("_IndirectDimmer", 0f);
                t.SetFloat("_ScreenRimWidthMultiplier", 0f);
                Kept(F.LightingUnlit, null, "_EmissionMap");
                if (l.model != LightingModel.Unlit) Near(F.LightingUnlit, nameof(LightingBlock.unlit), null, "partUnlit");
                ShadeLoss(m.shade);
                return;
            }
            var shade = m.shade;
            var step = l.model == LightingModel.Toon && shade != null ? StepOf(shade) : null;
            if (l.model == LightingModel.Unlit || l.model == LightingModel.Flat || l.model == LightingModel.Toon && step == null)
            {
                // Lit everywhere, with the color of the light.
                Border(0.001f, 0.001f, F.LightingFlat, false);
                t.SetColor("_ShadeColor", m.baseColor.color, 1f);
                Near(l.model == LightingModel.Unlit ? F.LightingUnlit : F.LightingFlat, null, null, "shadingClose");
                ShadeLoss(shade);
                return;
            }
            if (l.model != LightingModel.Toon)
            {
                // saturate(N·L) is a border from 0.5 to 1 in half Lambert. The dark side is black for direct light only, the ambient light still takes _ShadeColor (q8 §B9).
                Border(0.75f, 0.75f, F.LightingLambert, false);
                t.SetFloat("_StepSmoothness", 0.25f);
                if (fur)
                {
                    t.SetColor("_ShadeColor", m.baseColor.color * 0.5f, 1f);
                    Near(F.LightingLambert, null, "_ShadeColor", "shadingClose");
                }
                else
                {
                    t.SetColor("_ShadeColor", m.baseColor.color, 1f);
                    t.SetInt("_UseDarknessMode", 1);
                    Kept(F.LightingLambert, null, "_UseDarknessMode");
                    if (Simple) Warn("inspectorResets", "_StepSmoothness");
                }
                if (l.receiveShadow > 0f && l.receiveShadow < 1f) Near(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_ReceiveLightShadow", "shadowReceive");
                if (Toon) ShadeAdjust(true);
                return;
            }

            if (shade.ramp == null) for (int i = 1; i < shade.steps.Count; i++) Lost(i == 1 ? F.ShadeStep2 : F.ShadeStep3, null, -1, "tooMany");
            Receive(step.receiveShadow);
            if (step.receiveShadow > 0f && step.receiveShadow < 1f) Near(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), "_ReceiveLightShadow", "shadowReceive");
            else if (step.receiveShadow < 1f) Kept(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), "_ReceiveLightShadow");
            float min = step.min, max = step.max;
            if (step.curve == EdgeCurve.Smoothstep)
            {
                // The same middle; a line 1.266 times as narrow comes closest.
                float middle = (min + max) / 2f, half = (max - min) / 1.266f / 2f;
                min = middle - half; max = middle + half;
                Near(F.ShadeStep1, nameof(ShadeStep.curve), "_StepSmoothness", "softCurve");
            }
            Border(min, max, F.ShadeStep1, true);
            ShadeColor(step, shade);
            BorderMap(step, shade.borderMapMode);
            if (_kind == PotaKind.Toon) Sdf(shade.sdf, (max - min) / 2f, (min + max) / 2f);
            else LostIf(shade.sdf != null, F.ShadeSdf);
            ShadeLoss(shade, step);
            if (_face)
            {
                // What the inspector sets for Face (q8 §B9): a 2D character shadow and no received one.
                t.SetInt("_CharShadowType", 1);
                t.SetInt("_ReceiveLightShadow", 0);
            }
        }

        /// <summary>The character's shadow on itself is a received shadow too: a source that receives none gets neither.</summary>
        void Receive(float amount)
        {
            int on = amount >= 0.5f ? 1 : 0;
            t.SetInt("_ReceiveLightShadow", on);
            if (t.Has("_DisableCharShadow")) t.SetInt("_DisableCharShadow", 1 - on);
        }

        void ShadeLoss(ToonShadeBlock shade, ShadeStep step = null)
        {
            if (shade == null) return;
            if (step == null)
            {
                for (int i = 0; i < shade.steps.Count; i++) Lost(i == 0 ? F.ShadeStep1 : i == 1 ? F.ShadeStep2 : F.ShadeStep3);
                LostIf(shade.ramp != null, F.ShadeRamp);
                LostIf(shade.sdf != null, F.ShadeSdf);
            }
            LostIf(shade.border != null, F.ShadeBorderTint);
            LostIf(shade.flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            LostIf(shade.backfaceShadow > 0f, F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            LostIf(shade.environmentStrength > 0f, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            if (step == null) return;
            LostIf(Live(step.blurMap) != null, F.ShadeBorderMap, nameof(ShadeStep.blurMap));
            LostIf(step.normalStrength != 1f, F.ShadeStep1, nameof(ShadeStep.normalStrength));
        }

        /// <summary>The step PotaToon gets: the first one, or the ramp as one step.</summary>
        ShadeStep StepOf(ToonShadeBlock shade)
        {
            var r = shade.ramp;
            if (r == null) return shade.steps.Count > 0 ? shade.steps[0] : null;
            var colors = r.samples != null && r.samples.Length > 0 ? r.samples : null;
            if (colors == null) { Lost(F.ShadeRamp, code: "rampUnread"); return null; }
            var fit = RampMath.FindSteps(colors, 1);
            if (fit.steps.Count == 0) return null;
            var s = fit.steps[0];
            float width = r.range.y - r.range.x;
            s.min = r.range.x + s.min * width; s.max = r.range.x + s.max * width; s.receiveShadow = r.receiveShadow; s.source = ShadeSource.Albedo;
            Near(F.ShadeRamp, null, null, "rampSteps").args = new[] { "1" };
            return s;
        }

        void Border(float min, float max, F field, bool report)
        {
            float middle = (min + max) / 2f, half = Mathf.Max((max - min) / 2f, 0.001f);
            float top = Simple ? 0.2f : 0.5f;
            t.SetFloat("_BaseStep", Mathf.Clamp01(middle));
            t.SetFloat("_StepSmoothness", Mathf.Min(half, 0.5f));
            if (!report) return;
            if (middle < 0f || middle > 1f || half > 0.5f) Near(field, nameof(ShadeStep.min), "_BaseStep", "clamped");
            else if (half > top) Near(field, nameof(ShadeStep.max), "_StepSmoothness", "inspectorResets");
            else Kept(field, nameof(ShadeStep.min), "_BaseStep");
        }

        /// <summary>Without a texture of its own the shadow takes the main texture before its color adjustment, and adjusts it with the _ShadeMap values: they have to be the same then.</summary>
        void ShadeAdjust(bool usesMain)
        {
            var a = usesMain ? _shadeAdjust : null;
            t.SetFloat("_ShadeMapHue", a?.hue ?? 0f); t.SetFloat("_ShadeMapSaturation", a?.saturation ?? 0f); t.SetFloat("_ShadeMapContrast", a?.contrast ?? 0f);
        }

        void ShadeColor(ShadeStep step, ToonShadeBlock shade)
        {
            var b = m.baseColor;
            var strength = Live(shade.strength);
            float k = step.strength;
            // A mask of the strength goes into the Shadow Mask; Simple has none that works.
            if (strength != null && strength.IsConstant) { k *= strength.Constant; strength = null; }
            if (strength != null && (Simple || !Exclusion(strength))) { k *= Middle(strength); if (Simple) Near(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), null, "average"); strength = null; }
            var map = Live(step.map);
            var field = step.source == ShadeSource.Map ? F.ShadeColorMap : F.ShadeColorAlbedo;
            var lerped = ColorValue.Lerp(ColorValue.White, step.color, k);
            bool tint = shade.selfTint > 0f;

            if (!tint && (step.source == ShadeSource.Albedo || step.source == ShadeSource.AlbedoTimesMap && map == null))
            {
                t.SetColor("_ShadeColor", b.color * lerped, 1f);
                if (Toon) ShadeAdjust(true);
                Kept(field, nameof(ShadeStep.color), "_ShadeColor");
                return;
            }
            if (Toon) ShadeAdjust(false);
            bool weighted = step.mapAlphaIsWeight && Holes(map);
            if (!tint && step.source == ShadeSource.Map && k >= 0.999f && map != null && !weighted && Put(map, "_ShadeMap", true, null))
            {
                t.SetInt("_UseShadeMap", 1);
                t.SetColor("_ShadeColor", step.color, 1f);
                Kept(field, nameof(ShadeStep.map), "_ShadeMap");
                return;
            }

            // What comes closest with numbers; it stays when there is nothing better.
            var close = step.source == ShadeSource.Map ? ColorValue.Lerp(b.color * Average(b.map), step.color * Average(map), k) : b.color * ColorValue.Lerp(ColorValue.White, step.color * Average(map), k);
            t.SetColor("_ShadeColor", close, 1f);
            if (Toon) ShadeAdjust(step.source != ShadeSource.Map);
            var uv = map?.uv ?? _baseUv;
            if (map != null && !UvFits(uv, null)) { Near(field, nameof(ShadeStep.map), "_ShadeColor", "uvSet"); return; }
            if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, field, nameof(ShadeStep.map), "_ShadeColor", grade: Grade.Approx); return; }
            var entry = Add(Grade.Baked, field, nameof(ShadeStep.map), "_ShadeMap", null, -1);
            var total = k >= 0.999f ? null : ScalarInput.Const(k);
            var job = BakeJobs.ShadeColor(b, new[] { step }, total, shade.selfTint, ShadeSource.Map, _uv, OutUv("_ShadeMap", true, _baseUv, null));
            t.SetInt("_UseShadeMap", 1);
            if (Toon) ShadeAdjust(false);
            Bake(job, "_ShadeMap", BakeKinds.Shadow, field, -1, Rgb, (target, h) =>
            {
                if (h.Error != null) { Failed(entry, h, Grade.Approx); target.SetInt("_UseShadeMap", 0); return; }
                var r = Rest(h);
                target.SetBaked("_ShadeMap", h.IsConstant ? null : h.Texture);
                target.SetInt("_UseShadeMap", h.IsConstant ? 0 : 1);
                target.SetColor("_ShadeColor", new ColorValue(r.x, r.y, r.z), 1f);
            });
        }

        /// <summary>Shadow Mask: black = no shadow, the same way round as the strength of the model. False = it could not go there.</summary>
        bool Exclusion(ScalarInput strength)
        {
            bool reversed = strength.SingleChannel >= 0 && strength.scale == -1f && strength.offset == 1f && strength.times == null;
            t.SetInt("_ShadowExclusionMaskReversed", reversed ? 1 : 0);
            return Mask(reversed ? ScalarInput.From(strength.tex, strength.SingleChannel) : strength, "_ShadowExclusionMask", true, null, null, 0, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
        }

        /// <summary>AO Map: it takes the border of the light and darkens on its own (q8 §B3), instead of moving that border.</summary>
        void BorderMap(ShadeStep step, BorderMapMode mode)
        {
            var map = Live(step.borderMap);
            if (map == null) return;
            if (map.IsConstant) { Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), null, "borderMapClose"); return; }
            if (Mask(map, "_ShadowBorderMask", false, null, "_AOMapCH", 1, F.ShadeBorderMap, nameof(ShadeStep.borderMap)))
                Near(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadowBorderMask", "borderMapClose");
        }

        /// <param name="soft">Half the width of the border, which the face shadow shares.</param>
        void Sdf(SdfShadeBlock sdf, float soft, float middle)
        {
            var map = Live(sdf?.map);
            t.SetInt("_UseFaceSDFShadow", 0);
            if (map == null) return;
            if (Simple) { Lost(F.ShadeSdf); return; }
            bool mirrored = sdf.layout == SdfLayout.Mirrored;
            if (mirrored && sdf.scale == 1f && Put(map, "_FaceSDFTex", true, "_FaceSDFUV"))
            {
                t.SetInt("_FaceSDFTexCH", sdf.channel);
                t.SetInt("_SDFReverse", sdf.reverse ? 1 : 0);
                Kept(F.ShadeSdf, nameof(SdfShadeBlock.map), "_FaceSDFTex");
            }
            else if (!mirrored && Put(map, "_FaceSDFTex", true, "_FaceSDFUV"))
            {
                // lilToon's: R is the same side; the border sets the offset (q8 §B9).
                t.SetInt("_FaceSDFTexCH", 0); t.SetInt("_SDFReverse", 0);
                Near(F.ShadeSdf, nameof(SdfShadeBlock.layout), "_FaceSDFTex", "sdfFormat");
            }
            else if (!UvFits(map.uv, "_FaceSDFUV")) { Lost(F.ShadeSdf, code: "uvSet"); return; }
            else if (!_options.CanBake(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, F.ShadeSdf, nameof(SdfShadeBlock.map)); return; }
            else
            {
                Bake(BakeJobs.Sdf(sdf, SdfLayout.Mirrored, _uv, OutUv("_FaceSDFTex", true, map.uv, "_FaceSDFUV")), "_FaceSDFTex", BakeKinds.Shadow, F.ShadeSdf, -1, ColorWriteMask.Red, null);
                t.SetInt("_FaceSDFTexCH", 0); t.SetInt("_SDFReverse", 0);
                Add(Grade.Baked, F.ShadeSdf, nameof(SdfShadeBlock.map), "_FaceSDFTex", null, -1);
            }
            t.SetInt("_UseFaceSDFShadow", 1);
            float offset = mirrored ? sdf.offset : 1.5f - 2f * middle;
            t.SetFloat("_SDFOffset", Mathf.Clamp(offset, -0.5f, 0.5f));
            if (offset < -0.5f || offset > 0.5f) Near(F.ShadeSdf, nameof(SdfShadeBlock.offset), "_SDFOffset", "clamped");
            if (mirrored && Mathf.Abs(sdf.softness - soft) > 1e-3f) Near(F.ShadeSdf, nameof(SdfShadeBlock.softness), "_StepSmoothness", "sharedStrength");
        }

        // ── Highlight, rim, MatCap ──

        /// <summary>LinearStep(.5 − s, .5 + s, pow(N·H, 2^(10p + 1))): the border of the model moved to .5 by a new exponent (q8 §B9).</summary>
        void Specular()
        {
            var sp = m.toonSpec;
            if (sp == null) { t.SetColor("_SpecularColor", ColorValue.Black, 1f); return; }
            var mask = Live(sp.mask);
            float strength = sp.strength;
            if (mask != null && mask.IsConstant) { strength *= mask.Constant; mask = null; }
            t.SetColor("_SpecularColor", sp.color, strength);
            float smooth = Mathf.Clamp(sp.smoothness.IsConstant ? sp.smoothness.Constant : Middle(sp.smoothness), 0f, 0.999f);
            if (!sp.smoothness.IsConstant) Near(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_SpecularPower", "average");
            float n = 1f / ((1f - smooth) * (1f - smooth));
            Exponent(n, sp.min, sp.max, out float p, out float soft);
            t.SetFloat("_SpecularPower", Mathf.Clamp01(p)); t.SetFloat("_SpecularSmoothness", Mathf.Clamp(soft, 0f, 0.5f));
            if (p < 0f || p > 1f) Near(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_SpecularPower", "clamped");
            // It is part of the direct light, which the main texture multiplies afterwards.
            Near(F.ToonSpec, nameof(ToonSpecBlock.color), "_SpecularColor", "specAlbedo");
            ColorMap(sp.map, "_SpecularMap", false, "_SpecularMapUV", F.ToonSpec, nameof(ToonSpecBlock.map));
            Mask(mask, "_SpecularMask", false, "_SpecularMapUV", "_SpecularMaskCH", 1, F.ToonSpec, nameof(ToonSpecBlock.mask));
            if (sp.blend != BlendKind.Add) Near(F.ToonSpec, nameof(ToonSpecBlock.blend), null, "blendClose");
            LostIf(sp.normalStrength != 1f, F.ToonSpec, nameof(ToonSpecBlock.normalStrength));
        }

        /// <summary>pow(x, n) bordered at min–max as LinearStep(.5 − s, .5 + s, pow(x, P)): P puts the middle of the border at .5, s keeps its width. p = (log2 P − 1)/10.</summary>
        static void Exponent(float n, float min, float max, out float p, out float soft)
        {
            float border = Mathf.Clamp((min + max) / 2f, 1e-3f, 0.999f);
            float power = n * Mathf.Log(0.5f) / Mathf.Log(border), r = power / n;
            p = (Mathf.Log(power, 2f) - 1f) / 10f;
            soft = (Mathf.Pow(Mathf.Clamp01(max), r) - Mathf.Pow(Mathf.Clamp01(min), r)) / 2f;
        }

        /// <summary>LinearStep(.5 − s, .5 + s, pow(1 − N·V, 8p)) × color × the light, which has the main color in it.</summary>
        void Rim()
        {
            RimBlock r = null; int ri = -1;
            for (int i = 0; i < m.rims.Count; i++)
            {
                var x = m.rims[i];
                if (x.blend == BlendKind.Multiply) Lost(F.RimShade, null, i);
                else if (x.blend != BlendKind.Add) Lost(F.Rim, nameof(RimBlock.blend), i);
                else if (r != null) Lost(F.Rim, null, i, "tooMany");
                else { r = x; ri = i; }
            }
            bool gem = _kind == PotaKind.Gem;
            if (gem) t.SetInt("_UseRim", r != null ? 1 : 0);
            if (r == null) { t.SetColor("_RimColor", ColorValue.Black, gem ? 0f : 1f); return; }

            var color = r.color;
            var mask = Live(r.mask);
            float strength = r.strength;
            if (mask != null && mask.IsConstant) { strength *= mask.Constant; mask = null; }
            if (Live(r.map) != null) { color *= Average(r.map); Near(F.Rim, nameof(RimBlock.map), "_RimColor", "average", ri); }
            if (mask != null && _kind == PotaKind.Fur) { strength *= Middle(mask); Near(F.RimMask, nameof(RimBlock.mask), "_RimColor", "average", ri); mask = null; }
            t.SetColor("_RimColor", color, strength);
            Kept(F.Rim, nameof(RimBlock.color), "_RimColor", ri);

            float power, soft;
            if (r.min <= 0f && r.max >= 1f) { power = r.power; soft = 0.5f; }
            else
            {
                Exponent(r.power, r.min, r.max, out float p, out soft);
                power = Mathf.Pow(2f, 10f * p + 1f);
            }
            float rimPower = power / 8f, top = gem ? 1f : 0.5f;
            t.SetFloat("_RimPower", Mathf.Clamp01(rimPower)); t.SetFloat("_RimSmoothness", Mathf.Clamp(soft, 0f, top));
            if (rimPower > 1f || soft > top) Near(F.RimEdge, nameof(RimBlock.power), "_RimPower", "clamped", ri); else Kept(F.RimEdge, nameof(RimBlock.min), "_RimSmoothness", ri);
            if (r.curve == EdgeCurve.Smoothstep) Near(F.RimEdge, nameof(RimBlock.curve), "_RimSmoothness", "softCurve", ri);
            if (r.lift > 0f) Near(F.RimEdge, nameof(RimBlock.lift), "_RimPower", "rimLift", ri);
            if (r.lit < 1f || r.albedoTint < 1f) Near(F.RimUnlit, nameof(RimBlock.lit), "_RimColor", "matcapLit", ri);
            if (mask != null) Mask(mask, "_RimMask", false, "_RimMaskUV", "_RimMaskCH", gem ? 0 : 1, F.RimMask, nameof(RimBlock.mask), ri);
            LostIf(r.direction != null, F.RimDirection, null, ri);
            LostIf(r.normalStrength != 1f, F.Rim, nameof(RimBlock.normalStrength), ri);
            LostIf(r.faces != FaceSide.Both, F.Rim, nameof(RimBlock.faces), ri);
            if (r.order == LightOrder.BeforeLighting) Near(F.Rim, nameof(RimBlock.order), null, "afterLight", ri);
        }

        enum Layer { Add, Multiply, Black, Invert }

        /// <summary>All layers that multiply come first, then those that add. Normal is a black layer that multiplies and the texture that adds, Screen the same with the texture inverted (q8 §B3).</summary>
        void Matcaps(int count)
        {
            var multiply = new List<(MatcapBlock c, int i, Layer how)>();
            var add = new List<(MatcapBlock c, int i, Layer how)>();
            bool reordered = false;
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                var c = m.matcaps[i];
                if (Live(c.map) == null) continue;
                switch (c.blend)
                {
                    case BlendKind.Add: add.Add((c, i, Layer.Add)); break;
                    case BlendKind.Multiply: if (add.Count > 0) reordered = true; multiply.Add((c, i, Layer.Multiply)); break;
                    case BlendKind.Normal: if (add.Count > 0) reordered = true; multiply.Add((c, i, Layer.Black)); add.Add((c, i, Layer.Add)); break;
                    case BlendKind.Screen when _options.CanBake(BakeKinds.MatCap): if (add.Count > 0) reordered = true; multiply.Add((c, i, Layer.Invert)); add.Add((c, i, Layer.Add)); break;
                    default: Lost(F.MatcapBlend, nameof(MatcapBlock.blend), i); break;
                }
            }
            if (reordered) Near(F.MatcapBlend, null, null, "matcapOrder");
            var all = new List<(MatcapBlock c, int i, Layer how)>(multiply);
            all.AddRange(add);
            for (int n = 1; n <= count; n++)
            {
                if (n > all.Count) { t.SetInt("_MatCapMode" + (n == 1 ? "" : n.ToString()), 0); continue; }
                Matcap(n, all[n - 1].c, all[n - 1].i, all[n - 1].how);
            }
            var cut = new HashSet<int>();
            for (int n = count; n < all.Count; n++) if (cut.Add(all[n].i)) Lost(F.Matcap, null, all[n].i, "tooMany");
        }

        void Matcap(int n, MatcapBlock c, int i, Layer how)
        {
            string s = n == 1 ? "" : n.ToString();
            string tex = "_MatCapTex" + s, channel = _kind == PotaKind.Gem && n == 1 ? "_MatCapMaskCH" : "_MatCapMaskCH" + n;
            var mask = Live(c.mask);
            float weight = c.strength;
            if (mask != null && mask.IsConstant) { weight *= mask.Constant; mask = null; }
            // Screen multiplies by 1 − color × texture first; that is in the baked texture.
            var color = how == Layer.Black ? ColorValue.Black : how == Layer.Invert ? ColorValue.White : c.color;
            if (how == Layer.Add && weight > 1f) { color *= weight; weight = 1f; }
            t.SetInt("_MatCapMode" + s, how == Layer.Add ? 1 : 2);
            t.SetColor("_MatCapColor" + s, color, 1f);
            t.SetFloat("_MatCapWeight" + s, Mathf.Clamp01(weight));
            // Only the layers that add use it.
            if (how == Layer.Add) t.SetFloat("_MatCapLightingDimmer" + s, Mathf.Clamp01(c.lit));

            var map = Live(c.map);
            bool white = map.texture == Texture2D.whiteTexture;
            bool alpha = c.useMapAlpha && Holes(map), plain = !alpha && map.transform.IsIdentity && c.blurMip <= 0f;
            if (how == Layer.Black) t.SetBaked(tex, null);
            else if (how != Layer.Invert && plain) { t.SetBaked(tex, white ? null : map.texture); Kept(F.Matcap, nameof(MatcapBlock.map), tex, i); }
            else if (_options.CanBake(BakeKinds.MatCap))
            {
                var mode = how == Layer.Invert ? MatcapBake.Invert : alpha ? MatcapBake.AlphaIntoRgb : MatcapBake.Plain;
                var entry = Add(Grade.Baked, F.Matcap, nameof(MatcapBlock.map), tex, null, i);
                Bake(BakeJobs.Matcap(c, mode, how == Layer.Invert, Matrix4x4.identity), tex, BakeKinds.MatCap, F.Matcap, i, Rgb, (target, h) =>
                {
                    if (h.Error != null) { Failed(entry, h); return; }
                    target.SetBaked(tex, h.IsConstant ? null : h.Texture);
                    var k = Rest(h);
                    target.SetColor("_MatCapColor" + s, color * new ColorValue(k.x, k.y, k.z), 1f);
                });
            }
            else { t.SetBaked(tex, white ? null : map.texture); Off(BakeKinds.MatCap, F.Matcap, nameof(MatcapBlock.map), tex, i, Grade.Approx); }

            if (mask != null) Mask(mask, "_MatCapMask" + s, false, "_MatCapUV" + n, channel, 0, F.MatcapMask, nameof(MatcapBlock.mask), i, k => t.SetFloat("_MatCapWeight" + s, Mathf.Clamp01(weight * k)));
            if (how != Layer.Add) return;
            // The light here has the main color in it.
            if (Mathf.Abs(c.albedoTint - c.lit) > 1e-3f) Near(F.MatcapUnlit, nameof(MatcapBlock.albedoTint), "_MatCapLightingDimmer" + s, "matcapLit", i);
            else if (c.lit < 1f) Kept(F.MatcapUnlit, nameof(MatcapBlock.lit), "_MatCapLightingDimmer" + s, i);
            if (c.order == LightOrder.BeforeLighting) Near(F.MatcapBefore, nameof(MatcapBlock.order), null, "afterLight", i);
            if (c.up != MatcapUp.Camera || c.perspective) Near(F.Matcap, nameof(MatcapBlock.up), null, "matcapView", i);
            LostIf(c.shadowMask > 0f, F.Matcap, nameof(MatcapBlock.shadowMask), i);
            LostIf(c.customNormal != null, F.MatcapCustomNormal, null, i);
            LostIf(c.normalStrength != 1f, F.Matcap, nameof(MatcapBlock.normalStrength), i);
            LostIf(c.uv1Blend != Vector2.zero, F.Matcap, nameof(MatcapBlock.uv1Blend), i);
            LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), i);
        }

        // ── Emission, outline ──

        /// <summary>color × a × map × mask, added, not lit. Toon's texture has no ST, Simple's has one and no mask.</summary>
        void Emission()
        {
            int first = -1;
            for (int i = 0; i < m.emissions.Count; i++)
            {
                if (_unlit || first >= 0) { Lost(F.Emission, null, i, "tooMany"); continue; }
                first = i;
            }
            if (first < 0) { if (!_unlit) t.SetColor("_EmissionColor", ColorValue.Black, 1f); return; }
            var e = m.emissions[first];
            var mask = Live(e.mask);
            float k = e.strength;
            if (mask != null && mask.IsConstant) { k *= mask.Constant; mask = null; }
            if (mask != null && Simple) { k *= Middle(mask); Near(F.EmissionMask, nameof(EmissionBlock.mask), "_EmissionColor", "average", first); mask = null; }
            t.SetColor("_EmissionColor", e.color * k, 1f);
            Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", first);
            ColorMap(e.map, "_EmissionMap", Simple, "_EmissionMapUV", F.Emission, nameof(EmissionBlock.map), first);
            if (mask != null) Mask(mask, "_EmissionMask", false, "_EmissionMapUV", "_EmissionMaskCH", 1, F.EmissionMask, nameof(EmissionBlock.mask), first);
            if (e.useMapAlpha && Holes(e.map)) Lost(F.Emission, nameof(EmissionBlock.useMapAlpha), first);
            if (e.blend != BlendKind.Add) Near(F.Emission, nameof(EmissionBlock.blend), null, "emissionAdded", first);
            if (!e.fadeWithAlpha && Blends) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), null, "fadeTogether", first);
            LostIf(e.albedoTint > 0f, F.Emission, nameof(EmissionBlock.albedoTint), first);
            LostIf(e.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), first);
            LostIf(e.blink != null, F.EmissionBlink, null, first);
            LostIf(Live(e.colorOverTime) != null, F.Emission, nameof(EmissionBlock.colorOverTime), first);
        }

        /// <summary>One that gives no light now. There is no switch, so it is off by its color. False = Eye, Gem and Fur have none, an unlit material glows with its main texture there, or its texture or its mask can't go there as it is; then nothing is written.</summary>
        public bool DarkEmission(EmissionBlock e)
        {
            if (!t.Has("_EmissionMap") || !t.GetColor("_EmissionColor", ColorValue.Black, out _).IsBlack || t.GetTexture("_EmissionMap", TexRole.Color, UvBase.Raw) != null) return false;
            bool masked = DarkReader.IsMasked(e);
            if (masked && Simple || !DarkReader.SameAlpha(e, false) || Live(e.map) != null && !Put(e.map, "_EmissionMap", Simple, "_EmissionMapUV")) return false;
            if (!masked || Mask(e.mask, "_EmissionMask", false, "_EmissionMapUV", "_EmissionMaskCH", 1, F.EmissionMask, nameof(EmissionBlock.mask), 0)) return true;
            t.SetTexture("_EmissionMap", null);
            return false;
        }

        /// <summary>Unlit: the base and the shadow are black and the main texture glows, so the color does not change with the light (q8 §B9). Done last, after the main texture was baked.</summary>
        void Unlit(IMaterialAccess target)
        {
            var color = target.GetColor("_BaseColor", ColorValue.White, out float alpha);
            target.GetTiling("_MainTex", out var tiling, out var offset);
            target.SetBaked("_EmissionMap", target.GetTexture("_MainTex", TexRole.Color, UvBase.Raw, false)?.texture);
            if (Simple) target.SetTiling("_EmissionMap", tiling, offset);
            else if (tiling != Vector2.one || offset != Vector2.zero) Near(F.LightingUnlit, null, "_EmissionMap", "unlitTiling");
            target.SetColor("_EmissionColor", color, 1f);
            target.SetColor("_BaseColor", ColorValue.Black, alpha);
            target.SetColor("_ShadeColor", ColorValue.Black, 1f);
        }

        /// <summary>Width: 0.001 m per unit, in object space. No outline is width 0: the default draws one.</summary>
        void Outline()
        {
            var o = m.outline;
            if (o == null || o.width <= 0f) { t.SetFloat("_OutlineWidth", 0f); return; }
            var mask = Live(o.mask);
            float k = 1f;
            if (mask != null && mask.IsConstant) { k = mask.Constant; mask = null; }
            float width = o.width * k * 1000f;
            t.SetFloat("_OutlineWidth", Mathf.Clamp(width, 0f, 10f));
            if (width > 10f) Near(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth", "clamped"); else Kept(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            if (o.space == OutlineSpace.World) Near(F.Outline, nameof(OutlineBlock.space), "_OutlineWidth", "outlineScale");
            else if (o.space == OutlineSpace.Screen) Near(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineWidth", "outlineScreen");
            if (mask != null) Mask(mask, "_OutlineWidthMask", true, "_OutlineMaskUV", "_OutlineMaskCH", 1, F.OutlineMask, nameof(OutlineBlock.mask));
            LostIf(o.vertexWidth != VertexChannel.None || o.vertexNormal, F.OutlineVertexColor);

            // _BlendOutlineMainTex multiplies the adjusted main texture, without _BaseColor.
            var b = m.baseColor;
            var map = Live(o.map);
            bool main = map != null && Live(b.map) is TexInput own && map.texture == own.texture && Same(BakeJobs.UvMatrix(map, _uv), BakeJobs.UvMatrix(own, _uv)) && o.adjust == b.adjust;
            var color = o.color;
            int blend = 0;
            if (main && o.albedoTint == 0f) { blend = 1; Kept(F.OutlineMap, nameof(OutlineBlock.map), "_BlendOutlineMainTex"); }
            else if (map == null && o.albedoTint > 0f && Live(b.map) != null)
            {
                blend = 1;
                color *= ColorValue.Lerp(ColorValue.White, b.color, o.albedoTint);
                if (o.albedoTint < 1f) Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_BlendOutlineMainTex", "outlineTint"); else Kept(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_BlendOutlineMainTex");
            }
            else
            {
                if (map != null) { color *= Average(map); Near(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineColor", "average"); }
                if (o.albedoTint > 0f) { color *= ColorValue.Lerp(ColorValue.White, b.color * Average(b.map), o.albedoTint); Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineColor", "outlineTint"); }
            }
            t.SetInt("_BlendOutlineMainTex", blend);
            t.SetColor("_OutlineColor", color, 1f);
            Kept(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");
            t.SetFloat("_OutlineLightingDimmer", Mathf.Clamp01(o.lit));
            if (o.lit > 0f) Near(F.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineLightingDimmer", "outlineLight"); else Kept(F.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineLightingDimmer");
            // About the distance to the camera times the value in percent; at 1 m.
            t.SetFloat("_OutlineOffsetZ", o.depthOffset * 100f);
            if (o.depthOffset != 0f) Near(F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_OutlineOffsetZ", "depthUnit");
            if (o.nearFade > 0f) Near(F.Outline, nameof(OutlineBlock.nearFade), null, "outlineNear");
            LostIf(o.highlight != null, F.Outline, nameof(OutlineBlock.highlight));
            LostIf(o.stencil != null && !o.stencil.IsDefault, F.SurfaceStencil, nameof(OutlineBlock.stencil));
            // Above 2500 only the outline pass of OIT draws it.
            if (Blends && Simple) Lost(F.Outline);
            else if (Blends) { _outlineLost = true; Near(F.Outline, null, "TransparentOutline", "outlineOit"); }
        }

        // ── Glitter, hair ──

        /// <summary>The same algorithm as lilToon's, with the result added twice: the color is halved (q8 §B0 12).</summary>
        void Glitter()
        {
            var g = m.glitter;
            t.SetInt("_UseGlitter", g != null ? 1 : 0);
            if (g == null) return;
            t.SetColor("_GlitterColor", g.color * 0.5f, g.strength);
            Kept(F.Glitter, nameof(GlitterBlock.color), "_GlitterColor");
            ColorMap(g.map, "_GlitterColorTex", false, "_GlitterMapUV", F.Glitter, nameof(GlitterBlock.map));
            if (UvFits(g.uv, "_GlitterMapUV")) UseUv(g.uv, "_GlitterMapUV"); else Near(F.Glitter, nameof(GlitterBlock.uv), "_GlitterMapUV", "uvSet");
            t.SetFloat("_GlitterParticleSize", g.size * g.size);
            t.SetFloat("_GlitterContrast", g.contrast);
            t.SetFloat("_GlitterBlinkSpeed", g.blinkSpeed);
            t.SetFloat("_GlitterColorRandomness", Mathf.Clamp01(g.colorRandomness));
            t.SetFloat("_GlitterEnableLighting", Mathf.Clamp01(g.lit));
            t.SetFloat("_GlitterShadowMask", Mathf.Clamp01(g.shadowMask));
            t.SetFloat("_GlitterMainStrength", Mathf.Clamp01(g.albedoTint));
            t.SetInt("_GlitterApplyTransparency", g.fadeWithAlpha ? 1 : 0);
            if (g.density != new Vector2(256f, 256f)) Near(F.Glitter, nameof(GlitterBlock.density), null, "glitterClose");
        }

        void Hair()
        {
            var h = m.hairSpec;
            t.SetInt("_UseHairHighLight", 0);
            if (h == null) return;
            var map = Live(h.map);
            if (map == null) { Lost(F.HairSpec, nameof(HairSpecBlock.map)); return; }
            if (!ColorMap(map, "_HairHighLightTex", true, "_HairHiMapUV", F.HairSpec, nameof(HairSpecBlock.map))) return;
            t.SetInt("_UseHairHighLight", 1);
            t.SetFloat("_HairHiStrength", Mathf.Clamp(h.strength * h.color.Max, 0f, 2f));
            Near(F.HairSpec, nameof(HairSpecBlock.exponent), "_HairHiStrength", "hairBand");
        }
    }
}
