using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.NonToon;

namespace YanK.MaterialConverter
{
    /// <summary>Light, shadow, and everything that lies on top. Formulas in q1 §2.</summary>
    internal sealed partial class NonToonWriter
    {
        /// <summary>0–1, how much of the surface does not react to light.</summary>
        float Unlit => m.lighting.model == LightingModel.Unlit ? 1f : Mathf.Clamp01(m.lighting.unlit);

        // ── Light and emission ──

        const string Boost = "LightBoost";

        /// <summary>There is one number for all of it: the light is never below it. 1 looks as without light, more than that glows.</summary>
        void Light()
        {
            var l = m.lighting;
            if (Unlit < 1f)
            {
                LostIf(l.monochrome > 0f, ModelField.LightingMonochrome);
                LostIf(l.direction != null, ModelField.LightingDirection);
                // In Built-in the light always ends at 1, in URP nowhere.
                LostIf(l.max is float max && (max != 1f || ActivePipeline.Current != PipelineMask.BuiltIn), ModelField.LightingMinMax, nameof(LightingBlock.max));
                if (l.model == LightingModel.Toon && l.indirectFlatten < 1f) Near(ModelField.LightingFlat, nameof(LightingBlock.indirectFlatten), null, "ambientFlat");
                if (l.model != LightingModel.Toon) LostIf(l.receiveShadow < 1f, ModelField.LightingReceiveShadow);
            }
            // What glows on an unlit surface is painted into its texture.
            bool glows = Unlit < 1f && Glow();
            float min = l.min ?? (_options.avatarSafeLight && Unlit <= 0f ? 0.05f : 0f);
            if (glows)
            {
                LostIf(l.min > 0f, ModelField.LightingMinMax, nameof(LightingBlock.min));
                LostIf(Unlit > 0f, ModelField.LightingUnlit);
                return;
            }
            if (Unlit > 0f)
            {
                if (!Module(Of("lighten", Boost), ModelField.LightingUnlit)) return;
                Lighten(1f, ModelField.LightingUnlit, -1, ScalarInput.Const(Unlit));
                Near(ModelField.LightingUnlit, nameof(LightingBlock.unlit), Of("lighten", Boost), "unlitBoost");
            }
            else if (min > 0f && (l.min == null ? t.Has(Of("lighten", Boost)) : Module(Of("lighten", Boost), ModelField.LightingMinMax)))
            {
                Lighten(min, ModelField.LightingMinMax, -1, null);
                if (l.min != null) Kept(ModelField.LightingMinMax, nameof(LightingBlock.min), Of("lighten", Boost));
            }
        }

        MaskUse Lighten(float boost, ModelField field, int index, ScalarInput mask)
        {
            t.SetFloat(Of("lighten", Boost), boost);
            t.SetInt(Of("lighten", Boost + "AsEmission"), 1);
            return Mask("lighten", Boost, field, index, mask, 1f, () => { t.SetFloat(Of("lighten", Boost), 1f); t.SetInt(Of("lighten", Boost + "AsEmission"), 0); });
        }

        /// <summary>The glow has no color of its own. All emissions add up to one brightness, and where each of them is goes into the mask.</summary>
        bool Glow()
        {
            var live = new List<int>();
            float Energy(int i) => m.emissions[i].color.Luma * m.emissions[i].strength;
            for (int i = 0; i < m.emissions.Count; i++)
            {
                var e = m.emissions[i];
                if (Energy(i) <= 0.01f) { Near(ModelField.Emission, nameof(EmissionBlock.strength), null, "clamped", i); continue; }
                live.Add(i);
            }
            if (live.Count == 0 || !Module(Of("lighten", Boost), ModelField.Emission, live[0])) return false;
            if (live.Count > 1)
                foreach (int i in live.ToList())
                    if (Live(m.emissions[i].map) is TexInput map && map.uv != UvSource.Uv0 || !OnUv0(m.emissions[i].mask)) { Lost(ModelField.Emission, null, i, "uvSet"); live.Remove(i); }
            if (live.Count == 0) return false;

            float total = live.Sum(Energy);
            foreach (int i in live) Glow(m.emissions[i], i);
            ScalarInput value = null;
            bool simple = live.Count == 1 ? OneMask(m.emissions[live[0]], out value) : live.All(i => Live(m.emissions[i].map) == null && m.emissions[i].mask == null);
            var use = Lighten(Mathf.Min(65500f, NonToonReader.EmissionFloor + total), ModelField.Emission, live[0], value);
            if (simple) return true;
            use.picture = BakeJobs.EmissionStack(live.Select(i => Uncolored(m.emissions[i])).ToList(), null, m.mainUv, Matrix4x4.identity);
            use.scale = 1f / total;
            use.middle = live.Sum(i => Energy(i) * Middle(Brightness(m.emissions[i])) * Middle(Live(m.emissions[i].mask))) / total;
            return true;
        }

        void Glow(EmissionBlock e, int i)
        {
            string property = Of("lighten", Boost);
            bool same = e.albedoTint == 1f && e.color.r == e.color.g && e.color.g == e.color.b && (Live(e.map) == null || Look(e.map).IsGray);
            if (same) Kept(ModelField.Emission, nameof(EmissionBlock.strength), property, i); else Near(ModelField.Emission, nameof(EmissionBlock.color), property, "emissionGlow", i);
            if (e.blend != BlendKind.Add) Near(ModelField.Emission, nameof(EmissionBlock.blend), property, "emissionAdded", i);
            if (Blends && !e.fadeWithAlpha) Near(ModelField.Emission, nameof(EmissionBlock.fadeWithAlpha), property, "fadeTogether", i);
            Still(e, i);
        }

        /// <summary>What changes by itself.</summary>
        void Still(EmissionBlock e, int i)
        {
            if (Live(e.map) is TexInput map && Moves(map)) Near(ModelField.Emission, nameof(UvTransform.scroll), null, "uvMotion", i);
            LostIf(e.blink != null, ModelField.EmissionBlink, null, i);
            LostIf(e.fluorescence > 0f, ModelField.Emission, nameof(EmissionBlock.fluorescence), i);
            LostIf(Live(e.colorOverTime) != null, ModelField.Emission, nameof(EmissionBlock.colorOverTime), i);
        }

        static EmissionBlock Uncolored(EmissionBlock e) => new EmissionBlock { color = e.color, map = Live(e.map), useMapAlpha = e.useMapAlpha, strength = e.strength, mask = Live(e.mask) };

        /// <summary>How bright the texture is under the color, 1 = the color itself.</summary>
        ScalarInput Brightness(EmissionBlock e)
        {
            var map = Live(e.map);
            if (map == null) return null;
            if (Look(map).IsGray) return ScalarInput.From(map, 0);
            float y = e.color.Luma;
            return new ScalarInput { tex = map, weights = new Vector4(LumaWeights.x * e.color.r / y, LumaWeights.y * e.color.g / y, LumaWeights.z * e.color.b / y, 0f) };
        }

        /// <summary>False when it takes more than one texture and one mask to say where it glows.</summary>
        bool OneMask(EmissionBlock e, out ScalarInput value)
        {
            var mask = Live(e.mask);
            value = Brightness(e);
            if (value == null) { value = mask; return true; }
            bool holes = e.useMapAlpha && Holes(e.map);
            if (mask != null && (holes || mask.mode != MaskMode.Weighted || mask.times != null)) return false;
            value.times = holes ? ScalarInput.From(value.tex, 3) : mask;
            return true;
        }

        /// <summary>The emissions of an unlit surface are added to its color, so they can be painted on top of it.</summary>
        List<EmissionBlock> PaintedGlow(bool paint)
        {
            var painted = new List<EmissionBlock>();
            if (Unlit < 1f) return painted;
            for (int i = 0; i < m.emissions.Count; i++)
            {
                var e = m.emissions[i];
                if (Live(e.map) is TexInput map && map.uv != UvSource.Uv0 || !OnUv0(e.mask)) { Lost(ModelField.Emission, null, i, "uvSet"); continue; }
                if (!paint) { Off(BakeKinds.MainColor, ModelField.Emission, index: i); continue; }
                painted.Add(e);
                if (e.color.Max * e.strength > 1f) Near(ModelField.Emission, nameof(EmissionBlock.strength), "_BaseTexture", "clamped", i); else Merged(ModelField.Emission, i);
                if (e.blend != BlendKind.Add) Near(ModelField.Emission, nameof(EmissionBlock.blend), "_BaseTexture", "emissionAdded", i);
                Still(e, i);
            }
            return painted;
        }

        // ── Gradients ──

        sealed class RampUse
        {
            public string property;                                // takes the index of the layer
            public Func<float, Vector3> at;
            public TexInput original;                              // already has it
            public ReportEntry entry;
        }

        readonly List<RampUse> _ramps = new List<RampUse>();

        RampUse Ramp(string module, string effect, Func<float, Vector3> at, ReportEntry entry, TexInput original = null)
        {
            var use = new RampUse { property = Of(module, effect + "GradientIndex"), at = at, entry = entry, original = original };
            _ramps.Add(use);
            return use;
        }

        /// <summary>All of them are layers of one texture. Until it is there the indices stay at −1 = off.</summary>
        void Gradients()
        {
            if (_ramps.Count == 0) return;
            var first = _ramps[0];
            if (_ramps.Count == 1 && first.original != null)
            {
                t.SetBaked("_SharedGradients", first.original.texture);
                t.SetInt(first.property, Mathf.Max(0, first.original.slice));
                return;
            }
            if (!Can(BakeKinds.Shadow)) { foreach (var r in _ramps) { r.entry.grade = Grade.Dropped; r.entry.code = "bakeOff"; r.entry.args = new[] { BakeKinds.Shadow.ToString() }; } return; }
            var job = ShaderCoreAssets.Gradients(_ramps.Select(r => r.at).ToList(), out var worst);
            if (job == null) { foreach (var r in _ramps) { r.entry.grade = Grade.Dropped; r.entry.code = "bakeFailed"; r.entry.args = new[] { "This version can't save .scgradients." }; } return; }
            for (int i = 0; i < _ramps.Count; i++) if (worst[i] > 0.03f) { _ramps[i].entry.grade = Grade.Approx; _ramps[i].entry.code = "rampKeys"; }
            Bake(job, "_SharedGradients", BakeKinds.Shadow, first.entry.field, first.entry.index, Rgb, (target, h) =>
            {
                if (h.Error != null || !(h.Texture is Texture2DArray)) { foreach (var r in _ramps) Failed(r.entry, h); return; }
                target.SetBaked("_SharedGradients", h.Texture);
                for (int i = 0; i < _ramps.Count; i++) target.SetInt(_ramps[i].property, i);
            });
        }

        /// <summary>0–1 between two borders.</summary>
        static float Border(float x, float min, float max, EdgeCurve curve = EdgeCurve.Linear)
        {
            float k = Mathf.Clamp01((x - min) / Mathf.Max(max - min, 1f / RampMath.Width));
            return curve == EdgeCurve.Smoothstep ? k * k * (3f - 2f * k) : k;
        }

        // ── Shadow ──

        const string ShadeIndex = "ShadeGradientIndex";

        void Shade()
        {
            if (Unlit >= 1f) return;
            var b = m.shade;
            string property = Of("shade", ShadeIndex);
            if (m.lighting.model == LightingModel.Lambert)
            {
                // N·L, and where it is dark about as much as ambient light leaves.
                if (Module(property, ModelField.LightingLambert)) Ramp("shade", "Shade", h => Vector3.one * Mathf.Lerp(0.3f, 1f, Border(h, 0.5f, 1f)), Near(ModelField.LightingLambert, null, property, "lambert"));
                return;
            }
            if (m.lighting.model == LightingModel.Flat) Kept(ModelField.LightingFlat, null, null);
            if (b == null || !Module(property, b.ramp != null ? ModelField.ShadeRamp : ModelField.ShadeStep1)) return;

            if (b.ramp != null) FromRamp(b.ramp, property);
            else if (b.steps.Count > 0) FromSteps(b, property);
            // Shadows that fall on it make the light darker instead of moving the border.
            bool receives = b.ramp != null ? b.ramp.receiveShadow > 0f : b.steps.Any(s => s.receiveShadow > 0f);
            if (!receives) Lost(ModelField.LightingReceiveShadow);
            else if (b.receiveMode != ShadowReceiveMode.DarkenLight) Near(ModelField.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), null, "shadowReceive");

            LostIf(b.environmentStrength > 0f, ModelField.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            LostIf(b.backfaceShadow > 0f, ModelField.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            LostIf(b.flat != null, ModelField.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            if (Live(b.sdf?.map) != null) Face(b.sdf);
        }

        void FromRamp(RampInput ramp, string property)
        {
            var map = Live(ramp.map);
            if (ramp.samples == null)
            {
                var row = map == null ? null : ShaderCoreAssets.Row(map.texture, Mathf.Max(0, map.slice), ramp.row);
                if (row == null) { if (map != null) Lost(ModelField.ShadeRamp); return; }
                ramp = new RampInput { samples = row, map = map, range = ramp.range };
            }
            bool same = map?.texture is Texture2DArray && ramp.range == new Vector2(0f, 1f) && SameRow(ShaderCoreAssets.Row(map.texture, Mathf.Max(0, map.slice)), ramp.samples);
            Ramp("shade", "Shade", RampMath.Eval(ramp), Kept(ModelField.ShadeRamp, null, property), same ? map : null);
        }

        static bool SameRow(Color[] a, Color[] b)
        {
            if (a == null) return false;
            var x = ShaderCoreAssets.Sampled(a); var y = ShaderCoreAssets.Sampled(b);
            for (int i = 0; i < RampMath.Width; i++) { float h = (i + 0.5f) / RampMath.Width; if ((x(h) - y(h)).sqrMagnitude > 1e-5f) return false; }
            return true;
        }

        void FromSteps(ToonShadeBlock b, string property)
        {
            var steps = b.steps;
            if (b.sdf != null && b.sdf.layout == SdfLayout.Mirrored && Live(b.sdf.map) != null)
            {
                // g × scale + offset > 1 − cos θ is the same as cos θ / 2 + g / 2 + 1/4 > 3/4 − offset / 2. The other borders keep their distance to the first.
                float border = 0.75f - 0.5f * b.sdf.offset, move = border - 0.5f * (steps[0].min + steps[0].max);
                steps = steps.Select((s, i) => new ShadeStep
                {
                    min = i == 0 ? border - 0.5f * b.sdf.softness : s.min + move, max = i == 0 ? border + 0.5f * b.sdf.softness : s.max + move, curve = i == 0 ? EdgeCurve.Linear : s.curve,
                    source = s.source, color = s.color, map = s.map, mapAlphaIsWeight = s.mapAlphaIsWeight, strength = s.strength
                }).ToList();
            }
            var strength = Live(b.strength);
            var whole = new ToonShadeBlock { steps = steps, strength = ScalarInput.Const(Middle(strength)), selfTint = b.selfTint, border = b.border };
            Ramp("shade", "Shade", RampMath.Eval(whole, Albedo), Near(ModelField.ShadeStep1, null, property, "shadeRamp"));
            for (int i = 0; i < b.steps.Count; i++)
            {
                var s = b.steps[i]; var field = ModelField.ShadeStep1 + Mathf.Min(i, 2);
                if (i > 0) Near(field, null, property, "shadeRamp");
                if (Live(s.map) != null) Near(ModelField.ShadeColorMap, nameof(ShadeStep.map), property, "average", i); else Kept(ModelField.ShadeColorAlbedo, nameof(ShadeStep.color), property, i);
                LostIf(Live(s.borderMap) != null || Live(s.blurMap) != null, ModelField.ShadeBorderMap, null, i);
                LostIf(s.normalStrength < 1f && m.normal != null, field, nameof(ShadeStep.normalStrength));
            }
            if (strength != null && !strength.IsConstant) Near(ModelField.ShadeStrengthMask, nameof(ToonShadeBlock.strength), property, "average");
            if (b.selfTint > 0f) Near(ModelField.ShadeStep1, nameof(ToonShadeBlock.selfTint), property, "average");
            if (b.border != null) Near(ModelField.ShadeBorderTint, null, property, "shadeRamp");
        }

        /// <summary>The same texture and formula as in lilToon, only that alpha does not count.</summary>
        void Face(SdfShadeBlock sdf)
        {
            string map = Of("shade", "SDFMap"), type = Of("shade", "SDFType");
            void On(IMaterialAccess to) { to.SetInt(type, 1); to.SetFloat(Of("shade", "SDFBlendVertical"), sdf.vertical); }
            if (sdf.map.uv != UvSource.Uv0) { Lost(ModelField.ShadeSdf, code: "uvSet"); return; }
            if (sdf.layout == SdfLayout.RightLeftRG && Plain(sdf.map)) { t.SetTexture(map, sdf.map); On(t); Kept(ModelField.ShadeSdf, nameof(SdfShadeBlock.map), map); return; }
            if (!Can(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, ModelField.ShadeSdf); return; }
            // Without a property, so that the new texture still gets its own line.
            if (sdf.layout != SdfLayout.RightLeftRG) Near(ModelField.ShadeSdf, nameof(SdfShadeBlock.layout), null, "sdfFormat");
            Bake(BakeJobs.Sdf(sdf, SdfLayout.RightLeftRG, m.mainUv, Matrix4x4.identity), map, BakeKinds.Shadow, ModelField.ShadeSdf, -1, Rgb, (target, h) =>
            {
                if (h.Error != null || h.Texture == null) return;
                target.SetBaked(map, h.Texture);
                On(target);
            });
        }

        // ── MatCap ──

        /// <summary>One multiplies, one adds. What lies over the color takes both: the first removes as much as the second brings.</summary>
        void Matcaps()
        {
            bool times = false, plus = false;
            bool painted = _tint.Equals(ColorValue.White);         // the color has found its place
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                var c = m.matcaps[i];
                var map = Live(c.map);
                if (map == null || !Module(Of("matcaps", "Enable"), ModelField.Matcap, i)) continue;
                bool multiplies = c.blend == BlendKind.Multiply;
                if (multiplies ? times : plus) { Lost(ModelField.Matcap, null, i, "tooMany"); continue; }
                bool alpha = c.useMapAlpha && Holes(map);
                var mask = Live(c.mask);
                var field = ModelField.Matcap;
                var color = c.color;
                if (c.albedoTint > 0f) { color *= ColorValue.Lerp(ColorValue.White, Albedo, c.albedoTint); Near(field, nameof(MatcapBlock.albedoTint), null, "average", i); }

                if (multiplies)
                {
                    times = true;
                    // Without a mask the color of the surface can go here as well.
                    var tint = ColorValue.White;
                    if (!painted && mask == null && c.strength == 1f) { tint = _tint; painted = true; Kept(ModelField.BaseColor, nameof(BaseBlock.color), Of("matcaps", "MatCapMultiplyColor")); }
                    // How far a texture with alpha multiplies depends on the color, so that has to go in with it.
                    MatcapSlot("MatCapMultiply", c, i, alpha ? MatcapBake.Multiplier : MatcapBake.Plain, alpha ? ColorValue.White : color * tint, alpha ? color : (ColorValue?)null, mask, alpha ? 1f : c.strength, tint);
                    if (c.lit > 0f && c.order == LightOrder.AfterLighting) Near(ModelField.MatcapUnlit, nameof(MatcapBlock.lit), Of("matcaps", "MatCapMultiply"), "matcapLit", i);
                }
                else
                {
                    plus = true;
                    MatcapSlot("MatCapAdd", c, i, alpha ? MatcapBake.AlphaIntoRgb : MatcapBake.Plain, color, null, mask, c.strength, ColorValue.White);
                    // The other slot has to be free, also of the matcaps that come after this one.
                    bool free = !times && painted && !m.matcaps.Skip(i + 1).Any(x => x.blend == BlendKind.Multiply && Live(x.map) != null), both = false;
                    if (free && c.blend == BlendKind.Normal && !alpha)
                    {
                        both = true;
                        t.SetColor(Of("matcaps", "MatCapMultiplyColor"), ColorValue.Black, 1f);
                        Mask("matcaps", "MatCapMultiply", ModelField.MatcapMask, i, mask, c.strength, () => t.SetColor(Of("matcaps", "MatCapMultiplyColor"), ColorValue.White, 1f));
                    }
                    else if (free && Can(BakeKinds.MatCap) && (c.blend == BlendKind.Normal || c.blend == BlendKind.Screen && !alpha))
                    {
                        both = true;
                        if (alpha) MatcapSlot("MatCapMultiply", c, i, MatcapBake.Multiplier, ColorValue.White, ColorValue.Black, mask, 1f, ColorValue.White);
                        else MatcapSlot("MatCapMultiply", c, i, MatcapBake.Invert, ColorValue.White, color, mask, c.strength, ColorValue.White);
                    }
                    times |= both;
                    if (both) Kept(ModelField.MatcapBlend, nameof(MatcapBlock.blend), Of("matcaps", "MatCapMultiply"), i);
                    else if (c.blend != BlendKind.Add) Near(ModelField.MatcapBlend, nameof(MatcapBlock.blend), Of("matcaps", "MatCapAdd"), "blendClose", i);
                    if (c.lit < 1f && c.order == LightOrder.AfterLighting) Near(ModelField.MatcapUnlit, nameof(MatcapBlock.lit), Of("matcaps", "MatCapAdd"), "matcapLit", i);
                }
                Kept(c.order == LightOrder.BeforeLighting ? ModelField.MatcapBefore : ModelField.MatcapAfter, nameof(MatcapBlock.order), null, i);
                MatcapRest(c, i);
            }

            if (!painted)
            {
                bool room = !times && t.Has(Of("matcaps", "Enable"));
                if (room)
                {
                    t.SetColor(Of("matcaps", "MatCapMultiplyColor"), _tint, 1f);
                    Mask("matcaps", "MatCapMultiply", ModelField.BaseColor, -1, null, 1f, () => t.SetColor(Of("matcaps", "MatCapMultiplyColor"), ColorValue.White, 1f));
                    Kept(ModelField.BaseColor, nameof(BaseBlock.color), Of("matcaps", "MatCapMultiplyColor"));
                    times = true;
                }
                else if (Can(BakeKinds.MainColor)) Near(ModelField.BaseColor, nameof(BaseBlock.color), "_BaseTexture", "clamped");
                else Off(BakeKinds.MainColor, ModelField.BaseColor, nameof(BaseBlock.color));
            }
            if (times || plus) t.SetInt(Of("matcaps", "Enable"), 1);
        }

        /// <param name="color">Goes into the property.</param>
        /// <param name="baked">Goes into the texture instead; null = nothing.</param>
        /// <param name="strength">Goes into the mask.</param>
        /// <param name="tint">Part of color that has nothing to do with the matcap.</param>
        void MatcapSlot(string slot, MatcapBlock c, int i, MatcapBake mode, ColorValue color, ColorValue? baked, ScalarInput mask, float strength, ColorValue tint)
        {
            string name = Of("matcaps", slot);
            bool first = slot == "MatCapMultiply" == (c.blend == BlendKind.Multiply), takesStrength = mode == MatcapBake.AlphaIntoRgb || mode == MatcapBake.Multiplier;
            bool still = ShaderCoreAssets.IsStill(BakeJobs.Matrix(c.map.transform));
            var entry = first ? Kept(ModelField.Matcap, nameof(MatcapBlock.map), name, i) : null;
            var use = Mask("matcaps", slot, ModelField.MatcapMask, i, mask, strength, () => { t.SetTexture(name, null); t.SetColor(name + "Color", slot == "MatCapAdd" ? ColorValue.Black : ColorValue.White, 1f); });

            bool bakes = mode != MatcapBake.Plain || !still || c.blurMip > 0f;
            if (!bakes || !Can(BakeKinds.MatCap))
            {
                t.SetTexture(name, c.map); t.SetColor(name + "Color", mode == MatcapBake.Multiplier ? baked.Value * tint : color, 1f);
                if (bakes) { entry.grade = Grade.Approx; entry.code = "bakeOff"; entry.args = new[] { BakeKinds.MatCap.ToString() }; if (takesStrength) use.strength = c.strength; }
                else if (c.map.transform.HasMotion) { entry.grade = Grade.Approx; entry.code = "uvMotion"; }
                return;
            }
            // Until there is one the slot does nothing.
            t.SetColor(name + "Color", slot == "MatCapAdd" ? ColorValue.Black : tint, 1f);
            var made = new MatcapBlock { map = c.map, color = baked ?? ColorValue.White, strength = takesStrength && slot == "MatCapMultiply" ? c.strength : 1f, useMapAlpha = mode == MatcapBake.Plain || mode == MatcapBake.Invert ? false : c.useMapAlpha, blurMip = c.blurMip };
            Bake(BakeJobs.Matcap(made, mode, baked != null, Matrix4x4.identity), name, BakeKinds.MatCap, ModelField.Matcap, i, Rgb, (target, h) =>
            {
                if (h.Error != null) { Failed(entry, h); return; }
                var whole = color * new ColorValue(h.HdrScale.x, h.HdrScale.y, h.HdrScale.z) * (mode == MatcapBake.Multiplier ? tint : ColorValue.White);
                if (h.IsConstant) whole *= new ColorValue(h.Constant.x, h.Constant.y, h.Constant.z); else target.SetBaked(name, h.Texture);
                target.SetColor(name + "Color", whole, 1f);
                if (entry != null && !h.IsConstant && h.Remaining == null) { entry.grade = Grade.Baked; entry.code = h.Reused ? "textureReused" : "textureNew"; }
            });
        }

        void MatcapRest(MatcapBlock c, int i)
        {
            if (c.up != MatcapUp.World || !c.perspective) Near(ModelField.Matcap, nameof(MatcapBlock.up), null, "matcapView", i);
            LostIf(c.shadowMask > 0f, ModelField.Matcap, nameof(MatcapBlock.shadowMask), i);
            LostIf(Live(c.customNormal) != null, ModelField.MatcapCustomNormal, null, i);
            LostIf(c.normalStrength < 1f && m.normal != null, ModelField.Matcap, nameof(MatcapBlock.normalStrength), i);
            LostIf(c.uv1Blend != Vector2.zero, ModelField.Matcap, nameof(MatcapBlock.uv1Blend), i);
            LostIf(c.faces != FaceSide.Both, ModelField.Matcap, nameof(MatcapBlock.faces), i);
            LostIf(!c.fadeWithAlpha && Blends, ModelField.Matcap, nameof(MatcapBlock.fadeWithAlpha), i);
        }

        // ── Rim ──

        void Rims()
        {
            bool light = false, dark = false;
            for (int i = 0; i < m.rims.Count; i++)
            {
                bool darkens = m.rims[i].blend == BlendKind.Multiply;
                if (darkens ? dark : light) { Lost(darkens ? ModelField.RimShade : ModelField.Rim, null, i, "tooMany"); continue; }
                if (darkens) dark |= RimShade(m.rims[i], i); else light |= RimLight(m.rims[i], i);
            }
            LostIf(m.extra.depthRim != null, ModelField.DepthRim);
        }

        bool RimLight(RimBlock r, int i)
        {
            string name = Of("rimlight", "RimLightColor"), range = Of("rimlight", "RimLightRange");
            if (!Module(name, ModelField.Rim, i)) return false;
            var mask = Live(r.mask); var map = Live(r.map);
            // Without a mask the strength can go into the color.
            t.SetColor(name, r.color * AverageColor(map) * (mask == null ? r.strength : 1f), 1f);
            Mask("rimlight", "RimLight", ModelField.RimMask, i, mask, mask == null ? 1f : r.strength, () => t.SetColor(name, ColorValue.Black, 1f));
            if (map != null) Near(ModelField.Rim, nameof(RimBlock.map), name, "average", i); else Kept(ModelField.Rim, nameof(RimBlock.color), name, i);

            // There is no exponent and no shift, and the curve is one of its own: the borders move so that its middle and its end are where they were.
            float Edge(float v) => Mathf.Pow(Mathf.Clamp01(v), 1f / Mathf.Max(r.power, 1e-3f)) - r.lift;
            float top = Edge(r.max);
            NonToonRim.FromRamp(Mathf.Clamp01(Edge((r.min + r.max) / 2f)), ref top, out float low);
            t.SetVector(range, new Vector4(low, top, 0f, 0f));
            Near(ModelField.RimEdge, null, range, "softCurve", i);
            t.SetFloat(Of("rimlight", "RimLightMultiplyAlbedo"), r.albedoTint);
            if (r.albedoTint > 0f) Kept(ModelField.Rim, nameof(RimBlock.albedoTint), Of("rimlight", "RimLightMultiplyAlbedo"), i);

            if (r.blend != BlendKind.Add) Near(ModelField.Rim, nameof(RimBlock.blend), name, "blendClose", i);
            LostIf(r.lit < 1f && r.order == LightOrder.AfterLighting, ModelField.RimUnlit, null, i);
            LostIf(r.shadowMask < 1f, ModelField.Rim, nameof(RimBlock.shadowMask), i);
            LostIf(r.direction != null, ModelField.RimDirection, null, i);
            LostIf(r.faces != FaceSide.Both, ModelField.Rim, nameof(RimBlock.faces), i);
            LostIf(!r.fadeWithAlpha && Blends, ModelField.Rim, nameof(RimBlock.fadeWithAlpha), i);
            return true;
        }

        /// <summary>The gradient is read at N·V. A mask pushes the place toward the lit end instead of fading the color.</summary>
        bool RimShade(RimBlock r, int i)
        {
            string property = Of("rimshade", "RimShadeGradientIndex");
            if (!Module(property, ModelField.RimShade, i)) return false;
            var mask = Live(r.mask); var map = Live(r.map);
            var color = r.color * AverageColor(map);
            float strength = r.strength * (mask != null && mask.IsConstant ? mask.Constant : 1f);
            if (mask != null && mask.IsConstant) mask = null;
            var dark = Vector3.Min(new Vector3(color.r, color.g, color.b), Vector3.one);
            var entry = map != null ? Near(ModelField.RimShade, null, property, "average", i) : mask != null ? Near(ModelField.RimShade, null, property, "rimShadeMask", i) : Kept(ModelField.RimShade, null, property, i);
            var ramp = Ramp("rimshade", "RimShade", u => Vector3.Lerp(Vector3.one, dark, strength * Border(Mathf.Pow(Mathf.Clamp01(1f - u + r.lift), r.power), r.min, r.max, r.curve)), entry);
            Mask("rimshade", "RimShade", ModelField.RimShade, i, mask, 1f, () => _ramps.Remove(ramp));
            LostIf(r.normalStrength > 0f && m.normal != null, ModelField.RimShade, nameof(RimBlock.normalStrength), i);
            LostIf(r.shadowMask > 0f, ModelField.RimShade, nameof(RimBlock.shadowMask), i);
            LostIf(r.direction != null, ModelField.RimDirection, null, i);
            LostIf(r.faces != FaceSide.Both, ModelField.RimShade, nameof(RimBlock.faces), i);
            return true;
        }

        // ── Highlights ──

        /// <summary>One highlight, always as of a surface that reflects 4 %; its color makes up for any other reflectance.</summary>
        void Highlight()
        {
            string name = Of("specular", "SpecularColor");
            var p = m.pbr;
            if (p != null)
            {
                float metal = p.workflow == PbrWorkflow.Metallic ? Middle(Live(p.metallic)) : 0f;
                LostIf(metal > 0f, ModelField.PbrMetallic);
                LostIf(p.environment > 0f, ModelField.PbrEnvironment);
                LostIf(p.clearCoat != null, ModelField.PbrClearCoat);
                LostIf(p.anisotropy != 0f, ModelField.PbrAnisotropy);
                LostIf(p.sheen != null, ModelField.PbrSheen);
                LostIf(p.subsurface != null, ModelField.PbrSubsurface);
                LostIf(p.cubemap != null, ModelField.PbrCubemap);
                if (p.highlight > 0f && !p.tint.IsBlack)
                {
                    if (m.toonSpec != null) Lost(ModelField.PbrHighlight, code: "tooMany");
                    else if (Module(name, ModelField.PbrHighlight)) Reflects(p, metal);
                }
            }
            if (m.toonSpec is ToonSpecBlock s && Module(name, ModelField.ToonSpec))
            {
                var map = Live(s.map); var mask = Live(s.mask);
                Roughness(s.smoothness, ModelField.ToonSpec, nameof(ToonSpecBlock.smoothness));
                Shines(s.color * AverageColor(map) * (mask == null ? s.strength : 1f), 0f, ModelField.ToonSpec, mask, mask == null ? 1f : s.strength);
                Near(ModelField.ToonSpec, null, name, "simpleLight");
                if (map != null) Near(ModelField.ToonSpec, nameof(ToonSpecBlock.map), name, "average");
                if (s.blend != BlendKind.Add) Near(ModelField.ToonSpec, nameof(ToonSpecBlock.blend), name, "blendClose");
                LostIf(s.normalStrength < 1f && m.normal != null, ModelField.ToonSpec, nameof(ToonSpecBlock.normalStrength));
                LostIf(!s.fadeWithAlpha && Blends, ModelField.ToonSpec, nameof(ToonSpecBlock.fadeWithAlpha));
            }
            else if (m.toonSpec == null && m.blinnPhong is BlinnPhongBlock b && !b.color.IsBlack && Module(name, ModelField.BlinnPhong))
            {
                // Where both are at their brightest they are the same.
                float a = Mathf.Sqrt(2f / (b.exponent + 2f));
                t.SetFloat("_Roughness", Mathf.Clamp(a, 0.002f, 1f));
                Shines(b.color * (100f * a * a), 0f, ModelField.BlinnPhong, Live(b.gloss), 1f);
                Near(ModelField.BlinnPhong, null, name, "blinnPhong");
            }
        }

        void Reflects(PbrBlock p, float metal)
        {
            const float F0 = 0.04f;
            string name = Of("specular", "SpecularColor");
            Roughness(p.smoothness, ModelField.PbrSmoothness, nameof(PbrBlock.smoothness));
            var map = Live(p.tintMap); var table = p.workflow == PbrWorkflow.Specular ? Live(p.specularMap) : null;
            var color = p.tint * p.highlight;
            float tinted = 0f;
            if (p.workflow == PbrWorkflow.Specular) color *= p.specular * (1f / F0);
            else
            {
                // lerp(reflectance, albedo, metallic) / .04, as the one color and the one amount of albedo there are.
                float own = p.reflectance / F0 * (1f - metal), all = own + metal / F0;
                color *= all;
                tinted = all > 0f ? metal / F0 / all : 0f;
            }
            // Only one of the two textures can be the mask.
            var where = table ?? map;
            if (table != null && map != null) { color *= AverageColor(map); Near(ModelField.PbrHighlight, nameof(PbrBlock.tintMap), name, "average"); }
            Shines(color, tinted, ModelField.PbrHighlight, where == null ? null : new ScalarInput { tex = where, mode = MaskMode.Rgb }, 1f);
            if (metal > 0f && !Live(p.metallic).IsConstant) Near(ModelField.PbrHighlight, nameof(PbrBlock.metallic), name, "average"); else Kept(ModelField.PbrHighlight, nameof(PbrBlock.tint), name);
            LostIf(p.normalStrength < 1f && m.normal != null, ModelField.PbrHighlight, nameof(PbrBlock.normalStrength));
            LostIf(!p.fadeWithAlpha && Blends, ModelField.PbrFadeSplit);
        }

        void Shines(ColorValue color, float tinted, ModelField field, ScalarInput mask, float strength)
        {
            string name = Of("specular", "SpecularColor");
            t.SetColor(name, color, 1f);
            t.SetFloat(Of("specular", "SpecularMultiplyAlbedo"), tinted);
            Mask("specular", "Specular", field, -1, mask, strength, () => t.SetColor(name, ColorValue.Black, 1f));
        }

        /// <summary>The number is the α of GGX and not its root, as in other shaders.</summary>
        void Roughness(ScalarInput smoothness, ModelField field, string member)
        {
            var v = Live(smoothness);
            float rough = 1f - Middle(v);
            t.SetFloat("_Roughness", Mathf.Clamp(rough * rough, 0.002f, 1f));
            if (v == null || v.IsConstant) Kept(field, member, "_Roughness"); else Near(field, member, "_Roughness", "average");
        }

        /// <summary>A band of light across the hair; how wide it is and where it lies is in the gradient.</summary>
        void Hair()
        {
            var h = m.hairSpec;
            string property = Of("hairspecular", "HairSpecularGradientIndex");
            if (h == null || !Module(property, ModelField.HairSpec)) return;
            var map = Live(h.map);
            var color = h.color * h.strength * AverageColor(map);
            var ramp = Ramp("hairspecular", "HairSpecular", u =>
            {
                float x = 2f * u - 1f - h.shift, k = Mathf.Pow(Mathf.Max(0f, 1f - x * x), h.exponent * 0.5f);
                return Vector3.Min(new Vector3(color.r, color.g, color.b) * k, Vector3.one);
            }, Near(ModelField.HairSpec, null, property, color.Max > 1f ? "clamped" : "hairBand"));
            Mask("hairspecular", "HairSpecular", ModelField.HairSpec, -1, Live(h.mask), 1f, () => _ramps.Remove(ramp));
        }

        /// <summary>It is always there and only says how much of a light from behind is left at the edge. Without one in the source it keeps its defaults.</summary>
        void Backlight()
        {
            var b = m.backlight;
            if (b == null) return;
            float steep = 0.25f / Mathf.Max(b.max - b.min, 0.01f);
            t.SetFloat("_BacklightSharpness", steep); t.SetFloat("_BacklightRange", 2f - 3f * b.min - b.max);
            if (b.albedoTint == 1f && b.map == null && b.color.Equals(ColorValue.White)) Kept(ModelField.Backlight, null, "_BacklightRange"); else Near(ModelField.Backlight, null, "_BacklightRange", "backlightEdge");
        }

        void DistanceFade()
        {
            var d = m.distanceFade;
            string name = Of("distancefade", "DistanceFade");
            if (d == null || !Module(name + "Strength", ModelField.DistanceFade)) return;
            t.SetVector(name, new Vector4(d.end, d.start, 0f, 0f)); t.SetFloat(name + "Strength", d.strength);
            if (d.color.IsBlack) Kept(ModelField.DistanceFade, null, name); else Near(ModelField.DistanceFade, nameof(DistanceFadeBlock.color), name, "fadeBlack");
            LostIf(d.alphaAtEnd < 1f && SeesAlpha, ModelField.DistanceFade, nameof(DistanceFadeBlock.alphaAtEnd));
        }

        // ── Outline and fur ──

        void Outline()
        {
            var o = m.outline;
            // It is on by default.
            if (o == null) { t.SetFloat("_OutlineWidth", 0f); return; }
            var mask = Live(o.mask);
            float width = o.width * (mask != null && mask.IsConstant ? mask.Constant : 1f);
            LostIf(mask != null && !mask.IsConstant, ModelField.OutlineMask);
            // NonToon divides by the scale of the object what others multiply by it, or leave as it is.
            var (scale, mixed) = NonToonScale.Of(m);
            float k = o.space == OutlineSpace.Object ? scale * scale : scale;
            // As wide as it would be two meters away with a view of 60 degrees.
            if (o.space == OutlineSpace.Screen) { width *= 4f * Mathf.Tan(30f * Mathf.Deg2Rad); Near(ModelField.OutlineScreen, nameof(OutlineBlock.width), "_OutlineWidth", "outlineScreen"); }
            else if (mixed) Near(ModelField.Outline, nameof(OutlineBlock.width), "_OutlineWidth", "objectScales");
            else Kept(ModelField.Outline, nameof(OutlineBlock.width), "_OutlineWidth");
            t.SetFloat("_OutlineWidth", width * k * 100f);
            if (o.nearFade > 0f && o.space != OutlineSpace.Screen) Near(ModelField.Outline, nameof(OutlineBlock.nearFade), "_OutlineWidth", "outlineNear");

            // It always multiplies the main color, so that has to come out of the color first.
            var albedo = Albedo;
            float Over(float c, float under) => Mathf.Clamp01(Mathf.Lerp(c / Mathf.Max(under, 0.01f), c, o.albedoTint));
            var color = o.color * AverageColor(Live(o.map));
            t.SetColor("_OutlineColor", o.albedoTint >= 1f ? color : new ColorValue(Over(color.r, albedo.r), Over(color.g, albedo.g), Over(color.b, albedo.b)), 1f);
            if (o.albedoTint >= 1f) Kept(ModelField.OutlineAlbedoTint, nameof(OutlineBlock.color), "_OutlineColor"); else Near(ModelField.Outline, nameof(OutlineBlock.color), "_OutlineColor", "outlineTint");
            if (Live(o.map) != null) Near(ModelField.OutlineMap, nameof(OutlineBlock.map), "_OutlineColor", "average");
            LostIf(o.adjust != null && o.adjust.ops.Count > 0, ModelField.OutlineMap, nameof(OutlineBlock.adjust));
            LostIf(o.lit < 1f, ModelField.OutlineUnlit);
            LostIf(o.highlight != null, ModelField.Outline, nameof(OutlineBlock.highlight));

            // The vertex color has the direction, and its length is the width.
            if (o.vertexNormal) { t.SetInt("_OutlineFromVertexColor", 1); Kept(ModelField.OutlineVertexColor, nameof(OutlineBlock.vertexNormal), "_OutlineFromVertexColor"); }
            LostIf(o.vertexWidth != VertexChannel.None, ModelField.OutlineVertexColor, nameof(OutlineBlock.vertexWidth));

            // One of another shader needs a millimeter, or it shows through where the surface is nearly flat to the view.
            bool own = m.source.familyId == NonToon.FamilyId && o.albedoTint >= 1f && o.lit >= 1f;
            t.SetFloat("_OutlineZOffset", o.depthOffset != 0f || own ? o.depthOffset : 0.001f);
            if (o.depthOffset != 0f) Kept(ModelField.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_OutlineZOffset");
        }

        void Fur()
        {
            LostIf(m.outline != null, ModelField.Outline);
            var f = m.fur;
            if (f == null) return;
            var vector = f.direction.normalized * f.length;
            // Gravity pulls along the texture here and not down.
            vector.y -= f.gravity * f.length;
            t.SetVector("_FurVector", vector);
            t.SetInt("_FurSubdivision", Mathf.Clamp(f.density, 1, 3));
            Near(ModelField.Fur, null, "_FurVector", "furShape");
            var noise = Live(f.noise)?.tex;
            if (noise != null && noise.slice < 0)
            {
                var uv = BakeJobs.UvMatrix(noise, m.mainUv);
                t.SetTexture("_FurNoiseMask", noise); t.SetFloat("_FurNoiseTiling", uv.m00);
                Kept(ModelField.Fur, nameof(FurBlock.noise), "_FurNoiseMask");
            }
            else if (AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(FurNoise)) is Texture2D own) t.SetBaked("_FurNoiseMask", own);
            LostIf(Live(f.directionMap) != null, ModelField.Fur, nameof(FurBlock.directionMap));
            LostIf(Live(f.lengthMask) != null, ModelField.Fur, nameof(FurBlock.lengthMask));
            LostIf(Live(f.mask) != null, ModelField.Fur, nameof(FurBlock.mask));
            LostIf(f.randomize > 0f, ModelField.Fur, nameof(FurBlock.randomize));
            LostIf(f.occlusion > 0f, ModelField.Fur, nameof(FurBlock.occlusion));
        }

        // ── The rest ──

        void Rest()
        {
            LostIf(!_fur && m.fur != null, ModelField.Fur);
            LostIf(m.baseColor.vertexColor > 0f || m.baseColor.vertexAlpha > 0f && SeesAlpha, ModelField.BaseVertexColor);
            if (m.mainUv.HasMotion) Near(ModelField.MainUvMotion, null, null, "uvMotion");
            LostIf(m.height != null, ModelField.Height);
            LostIf(m.glitter != null, ModelField.Glitter);
            LostIf(m.dissolve != null, ModelField.Dissolve);
            LostIf(m.refraction != null, ModelField.Refraction);
            LostIf(m.gem != null, ModelField.Gem);
            LostIf(m.udim != null, ModelField.Udim);
            LostIf(m.extra.lightVolumes == true, ModelField.None, nameof(ExtraBlock.lightVolumes));
            LostIf(m.extra.ltcgi == true, ModelField.None, nameof(ExtraBlock.ltcgi));
            ShadowBias();
            if (string.IsNullOrEmpty(m.extra.vrcFallback)) return;
            t.SetTag("VRCFallback", m.extra.vrcFallback);
            Kept(ModelField.VrcFallback, nameof(ExtraBlock.vrcFallback), null);
        }

        /// <summary>NonToon's Shadow Bias (NonToonReader.ShadowBias): from NonToon it comes as it was; from anything else that casts away from the light it is converted, otherwise it stays at NonToon's default.</summary>
        void ShadowBias()
        {
            float bias = m.surface.casterBias;
            var value = m.source.familyId == NonToon.FamilyId ? m.native?.props.Find(p => p.name == "_NTShadowBias") : null;
            if (value != null) { t.SetFloat("_NTShadowBias", value.value.x); if (bias != 0f) Kept(ModelField.None, nameof(SurfaceBlock.casterBias), "_NTShadowBias"); return; }
            if (bias == 0f) return;
            t.SetFloat("_NTShadowBias", bias / ShadowBiasMetres);
            Near(ModelField.None, nameof(SurfaceBlock.casterBias), "_NTShadowBias", "shadowBiasView");
        }
    }
}
