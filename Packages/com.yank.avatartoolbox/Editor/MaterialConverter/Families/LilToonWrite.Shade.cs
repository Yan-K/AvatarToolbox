using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class LilWriter
    {
        /// <summary>How much wider a smoothstep has to be than a straight edge that looks the same (q3 §2.1).</summary>
        const float SmoothWidth = 1.266f;

        // ── Light ──

        void Lighting()
        {
            var l = m.lighting;
            bool unlit = l.model == LightingModel.Unlit, safe = _options.avatarSafeLight;
            t.SetFloat("_AsUnlit", unlit ? 1f : l.unlit);
            if (unlit || l.unlit > 0f) Kept(F.LightingUnlit, nameof(LightingBlock.unlit), "_AsUnlit");
            // lilToon's own defaults are the safe values.
            t.SetFloat("_LightMinLimit", l.min ?? (safe ? 0.05f : 0f)); t.SetFloat("_LightMaxLimit", l.max ?? (safe ? 1f : 10f));
            if (l.min != null) Kept(F.LightingMinMax, nameof(LightingBlock.min), "_LightMinLimit");
            if (l.max != null) Kept(F.LightingMinMax, nameof(LightingBlock.max), "_LightMaxLimit");
            t.SetFloat("_MonochromeLighting", l.monochrome);
            if (l.monochrome > 0f) Kept(F.LightingMonochrome, nameof(LightingBlock.monochrome), "_MonochromeLighting");
            t.SetFloat("_VertexLightStrength", safe && l.min == null && l.max == null ? 0f : l.vertexLights);
            if (l.direction is LightDirectionBlock d)
            {
                // It is added to the direction of the light, so one that is long enough replaces it.
                var v = d.replace ? d.direction.normalized * 1000f : d.direction;
                t.SetVector("_LightDirectionOverride", new Vector4(v.x, v.y, v.z, d.objectSpace ? 1f : 0f));
                Kept(F.LightingDirection, nameof(LightingBlock.direction), "_LightDirectionOverride");
            }
            if (l.model == LightingModel.Flat) { Kept(F.LightingFlat, null, null); LostIf(l.receiveShadow > 0f, F.LightingReceiveShadow); }
            if (!unlit && l.indirectFlatten > 0f && l.indirectFlatten < 1f) Near(F.LightingFlat, nameof(LightingBlock.indirectFlatten), null, "ambientFlat");

            // The brightest additional light instead of the sum of them is lilToon's habit, against avatars that get too bright.
            bool max = l.additiveMax || safe;
            foreach (string pass in new[] { "", shape.outline ? "_Outline" : null, shape.fur ? "_Fur" : null, shape.twoPass && !shape.fur ? "_Pre" : null })
            {
                if (pass == null) continue;
                string n = pass == "" ? "_" : pass;
                t.SetFloat(n + "BlendOpFA", (float)(max ? BlendOp.Max : BlendOp.Add)); t.SetFloat(n + "BlendOpAlphaFA", (float)(max ? BlendOp.Max : BlendOp.Add));
            }
            if (max && !l.additiveMax && !unlit && ActivePipeline.Current == PipelineMask.BuiltIn) Warn("lightsMax", "_BlendOpFA");
        }

        // ── Shadows ──

        void Shade()
        {
            var b = m.shade;
            if (m.lighting.model == LightingModel.Lambert) { Lambert(); return; }
            var steps = m.lighting.model != LightingModel.Toon || b == null ? new List<ShadeStep>() : b.ramp != null ? FromRamp(b.ramp) : b.steps.Where(s => s.strength > 0f).Take(3).ToList();
            if (steps.Count == 0) { if (m.lighting.model == LightingModel.Unlit) LostIf(m.occlusion != null, F.Occlusion); else Darken(); return; }

            t.SetFloat("_UseShadow", 1f);
            Density(b, steps);
            // A step whose masks are in the blue channel was a third one.
            bool third = steps.Count == 2 && (steps[1].borderMap?.SingleChannel == 2 || steps[1].blurMap?.SingleChannel == 2);
            var slots = new ShadeStep[3];
            for (int i = 0; i < steps.Count; i++) slots[i == 1 && third ? 2 : i] = steps[i];
            _table = steps.Any(s => s.source == ShadeSource.Lut && Live(s.map) != null) && steps.All(s => Live(s.map) == null ? s.source != ShadeSource.Map : s.source == ShadeSource.Lut);
            if (_table) t.SetFloat("_ShadowColorType", 1f);

            var widen = new float[] { 1f, 1f, 1f };
            bool widens = slots.Any(s => Live(s?.blurMap) != null);
            if (widens && !Channels(new At("_ShadowBlurMask", LilSlot.Main, F.ShadeBorderMap, nameof(ShadeStep.blurMap)), slots.Select(s => Live(s?.blurMap)).ToArray(), BakeKinds.Shadow))
                for (int i = 0; i < 3; i++) widen[i] = Middle(Live(slots[i]?.blurMap));
            for (int i = 0; i < 3; i++)
            {
                string n = i == 0 ? "_Shadow" : i == 1 ? "_Shadow2nd" : "_Shadow3rd";
                if (slots[i] == null) { Without(n); continue; }
                WriteStep(slots[i], n, steps.IndexOf(slots[i]), i, widen[i], widens);
            }
            if (b.receiveMode != ShadowReceiveMode.BeforeBorder && steps.Any(s => s.receiveShadow > 0f)) Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), "_ShadowReceive", "shadowReceive");

            bool pushes = slots.Any(s => Live(s?.borderMap) != null);
            if (pushes) Pushes(slots, b.borderMapMode);
            Tint(b.border);
            t.SetFloat("_ShadowMainStrength", b.selfTint); t.SetFloat("_ShadowEnvStrength", b.environmentStrength); t.SetFloat("_BackfaceForceShadow", b.backfaceShadow);
            if (b.selfTint > 0f) Kept(F.ShadeStep1, nameof(ToonShadeBlock.selfTint), "_ShadowMainStrength");
            if (pushes) Darken(); else Occlusion();
        }

        bool _table;                                               // the shadow color textures are tables (LUT)

        /// <summary>saturate(N · L) and black shadows that ambient light shines into: what Unity's own shaders do (q3 §7.1).</summary>
        void Lambert()
        {
            t.SetFloat("_UseShadow", 1f);
            t.SetFloat("_ShadowBorder", 0.75f); t.SetFloat("_ShadowBlur", 0.5f);
            // In URP lilToon does not know the ambient light apart from the rest, so the shadow has to have some brightness of its own.
            t.SetColor("_ShadowColor", ActivePipeline.Current == PipelineMask.Urp ? ColorValue.Gray(0.25f) : ColorValue.Black, 1f);
            t.SetFloat("_ShadowEnvStrength", 1f);
            t.SetFloat("_ShadowReceive", m.lighting.receiveShadow);
            if (m.lighting.receiveShadow > 0f) Kept(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_ShadowReceive");
            Without("_Shadow2nd"); Without("_Shadow3rd");
            Tint(null);
            Near(F.LightingLambert, null, "_UseShadow", "lambert");
            Occlusion();
        }

        void Without(string n) { var color = t.GetColor(n + "Color", ColorValue.Black, out _); t.SetColor(n + "Color", color, 0f); }

        /// <summary>A band of color is on by default, and only black switches it off.</summary>
        void Tint(BorderTintBlock border)
        {
            t.SetColor("_ShadowBorderColor", border?.color ?? ColorValue.Black, 1f); t.SetFloat("_ShadowBorderRange", border?.range ?? 0f);
            if (border == null) return;
            Kept(F.ShadeBorderTint, nameof(BorderTintBlock.color), "_ShadowBorderColor"); Kept(F.ShadeBorderTint, nameof(BorderTintBlock.range), "_ShadowBorderRange");
        }

        void WriteStep(ShadeStep s, string n, int index, int slot, float widen, bool masked)
        {
            var field = F.ShadeStep1 + index;
            float middle = 0.5f * (s.min + s.max), half = 0.5f * (s.max - s.min) * widen;
            Edge(n + "Border", n + "Blur", middle - half, middle + half, s.curve, !masked, field, nameof(ShadeStep.min), nameof(ShadeStep.max));
            t.SetFloat(n + "NormalStrength", s.normalStrength); t.SetFloat(n + "Receive", s.receiveShadow);
            Kept(field, nameof(ShadeStep.normalStrength), n + "NormalStrength");
            if (s.receiveShadow > 0f) Kept(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), n + "Receive", index);
            ShadeColor(s, n, index, slot == 0 ? 1f : s.strength);
            Kept(field, nameof(ShadeStep.color), n + "Color");
        }

        /// <param name="cut">lilToon cuts both ends off at 0 and 1. With a mask on the width it depends on the mask, so they have to stay.</param>
        void Edge(string border, string blur, float min, float max, EdgeCurve curve, bool cut, F field, string low, string high, int index = -1)
        {
            string code = null;
            if (curve == EdgeCurve.Smoothstep && max > min) { float c = 0.5f * (min + max), half = 0.5f * (max - min) / SmoothWidth; min = c - half; max = c + half; code = "softCurve"; }
            if (cut)
            {
                if (min < -1e-4f || max > 1.0001f) code = "clamped";
                min = Mathf.Clamp01(min); max = Mathf.Clamp01(max);
            }
            t.SetFloat(border, 0.5f * (min + max)); t.SetFloat(blur, max - min);
            if (code == null) { Kept(field, low, border, index); Kept(field, high, blur, index); } else { Near(field, low, border, code, index); Near(field, high, blur, code, index); }
        }

        static ColorValue Ratio(ColorValue color, ColorValue of)
        {
            float Part(float a, float b) => b > 1e-3f ? a / b : 1f;
            return new ColorValue(Part(color.r, of.r), Part(color.g, of.g), Part(color.b, of.b));
        }

        static ColorValue Average(TexInput map) { if (map == null) return ColorValue.White; var c = TextureStats.Average(map.texture); return new ColorValue(c.r, c.g, c.b); }

        /// <summary>lilToon's shadow color: lerp(main color, texture, its alpha) × color.</summary>
        void ShadeColor(ShadeStep s, string n, int index, float alpha)
        {
            var at = new At(n + "ColorTex", LilSlot.Main, F.ShadeColorMap, nameof(ShadeStep.map), index);
            var b = m.baseColor;
            var map = Live(s.map); var under = Live(b.map);
            var color = s.color;
            bool plain = under == null && b.adjust == null;        // the main color is one color
            string name = n + "Color";
            if (s.source == ShadeSource.Albedo || map == null && s.source != ShadeSource.Map) { }
            else if (_table) { t.SetTexture(at.property, map); Kept(at.field, at.member, at.property, index); }
            else if (map == null)
            {
                // A color that does not depend on the texture: white takes the place of the texture.
                if (plain) color = Ratio(color, b.color);
                else if (Can(BakeKinds.Shadow))
                {
                    float a = alpha; var request = Bake(at, BakeJobs.Solid(ColorValue.White), BakeKinds.Shadow);
                    var rough = Ratio(color, TextureStats.Average(b));
                    request.apply = (x, h) => { if (h.Error != null) x.SetColor(name, rough, a); else x.SetBaked(request.targetProperty, h.Texture); };
                }
                else { Off(BakeKinds.Shadow, Grade.Approx, at.field, at.member, name, index); color = Ratio(color, TextureStats.Average(b)); }
            }
            else if (s.source == ShadeSource.Map) { if (!Picture(at, map, BakeKinds.Shadow, !s.mapAlphaIsWeight)) color = Ratio(color * Average(map), TextureStats.Average(b)); }
            else if (s.source == ShadeSource.AlbedoTimesMap && plain && !s.mapAlphaIsWeight) { color *= Picture(at, map, BakeKinds.Shadow, true) ? b.color : Average(map); }
            else
            {
                var close = s.source == ShadeSource.Lut ? color : color * Average(map);
                bool onSet = OnSet(at, map) && (under == null || OnSet(at, under));
                if (onSet && Can(BakeKinds.Shadow))
                {
                    float a = alpha; var request = Bake(at, BakeJobs.ShadeColor(b, new[] { s }, null, 0f, ShadeSource.Map, uv, Before(LilSlot.Main)), BakeKinds.Shadow, ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue);
                    request.apply = (x, h) =>
                    {
                        if (h.Error != null) return;
                        if (h.IsConstant) { x.SetColor(name, Ratio(new ColorValue(h.Constant.x, h.Constant.y, h.Constant.z), TextureStats.Average(b)), a); return; }
                        x.SetBaked(request.targetProperty, h.Texture);
                        x.SetColor(name, ColorValue.White, a);
                    };
                }
                else if (!onSet) Near(at.field, at.member, name, "average", index);
                else Off(BakeKinds.Shadow, Grade.Approx, at.field, at.member, name, index);
                color = close;
            }
            t.SetColor(name, color, alpha);
        }

        /// <summary>Three numbers into the red, green and blue of one slot; null = 1. False = it stays empty, and the report has the reason.</summary>
        bool Channels(in At at, ScalarInput[] v, BakeKinds kind)
        {
            TexInput first = null; bool direct = true; var reads = (ColorWriteMask)0;
            for (int i = 0; i < 3; i++)
            {
                if (v[i] == null) continue;
                if (!OnSet(at, v[i])) { Lost(at.field, at.member, at.index, "uvSet"); return false; }
                reads |= Only(i);
                if (!ReadsOnly(v[i], i) || first != null && !Same(first, v[i].tex)) direct = false;
                first = first ?? v[i].tex;
            }
            if (reads == 0) return false;
            if (direct && first.slice < 0)
            {
                var own = LilUv.Own(first, at.slot, uv, out bool exact, out bool still);
                if (still) { Set(at, first, own); if (exact) Kept(at.field, at.member, at.property, at.index); else Near(at.field, at.member, at.property, "uvMotion", at.index); return true; }
            }
            if (!Can(kind)) { Off(kind, Grade.Approx, at.field, at.member, at.property, at.index); return false; }
            Bake(at, BakeJobs.Pack(v[0], v[1], v[2], null, uv, Before(at.slot)), kind, reads);
            return true;
        }

        void Shift(float[] scale, float[] offset) { t.SetVector("_ShadowAOShift", new Vector4(scale[0], offset[0], scale[1], offset[1])); t.SetVector("_ShadowAOShift2", new Vector4(scale[2], offset[2], 1f, 0f)); }

        /// <summary>Textures that push the borders. lilToon multiplies the light by them, or the result.</summary>
        void Pushes(ShadeStep[] slots, BorderMapMode mode)
        {
            var at = new At("_ShadowBorderMask", LilSlot.Main, F.ShadeBorderMap, nameof(ShadeStep.borderMap));
            Flag("_ShadowPostAO", mode == BorderMapMode.MultiplyResult);
            float[] scale = { 1f, 1f, 1f }, offset = new float[3];
            if (mode == BorderMapMode.AddToNdotL)
            {
                // What is added can only be turned into what is multiplied around one border, so the first one decides.
                var first = slots.First(s => Live(s?.borderMap) != null);
                if (!OnSet(at, Live(first.borderMap))) { Lost(at.field, at.member, code: "uvSet"); return; }
                if (!Can(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, Grade.Dropped, at.field, at.member, null); return; }
                for (int i = 0; i < 3; i++) if (slots[i] != null && Live(slots[i].borderMap) == null) { scale[i] = 0f; offset[i] = 1f; }
                Shift(scale, offset);
                Bake(at, BakeJobs.BorderMap(first, mode, BorderMapMode.MultiplyInput, uv, Before(LilSlot.Main)), BakeKinds.Shadow, ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue);
                Near(at.field, at.member, at.property, "borderMapClose");
                return;
            }
            var raw = new ScalarInput[3];
            for (int i = 0; i < 3; i++) if (slots[i] != null) Split(Live(slots[i].borderMap), out raw[i], out scale[i], out offset[i]);
            if (raw.Any(v => v != null) && !Channels(at, raw, BakeKinds.Shadow)) for (int i = 0; i < 3; i++) if (raw[i] != null) { offset[i] += scale[i] * Middle(raw[i]); scale[i] = 0f; }
            Shift(scale, offset);
        }

        /// <summary>lilToon has no occlusion. Where the shadow texture is free it goes there and acts on the finished border: what is occluded lies in shadow.</summary>
        void Occlusion()
        {
            var v = Live(m.occlusion);
            if (v == null) return;
            Split(v, out var raw, out float scale, out float offset);
            if (raw == null && offset >= 1f) return;
            if (raw != null && !Channels(new At("_ShadowBorderMask", LilSlot.Main, F.Occlusion, null), new[] { raw, raw, raw }, BakeKinds.Masks)) return;
            t.SetFloat("_ShadowPostAO", 1f);
            Shift(new[] { scale, scale, scale }, new[] { offset, offset, offset });
            Near(F.Occlusion, null, "_ShadowBorderMask", "aoAsShadow");
        }

        /// <summary>The other place for it: the main color.</summary>
        void Darken()
        {
            var v = Live(m.occlusion);
            if (v == null) return;
            if (v.IsConstant) _tint *= v.Constant;
            else if (!OnSet(new At(null, LilSlot.Main, F.Occlusion, null), v) || Live(m.baseColor.map) is TexInput map && map.uv != UvSource.Uv0) Lost(F.Occlusion, code: "uvSet");
            else _dark = v;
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
                t.SetFloat("_ShadowMaskType", 1f); t.SetFloat("_ShadowFlatBorder", flat.border); t.SetFloat("_ShadowFlatBlur", flat.blur);
                if (Live(flat.mask) != null) Channel(new At("_ShadowStrengthMask", LilSlot.Main, F.ShadeStrengthMask, null), flat.mask, 0, BakeKinds.Shadow);
                strength *= Middle(density);
                if (density != null && !density.IsConstant) Near(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_ShadowStrength", "average");
            }
            else strength *= Mask(new At("_ShadowStrengthMask", LilSlot.Main, F.ShadeStrengthMask, nameof(ToonShadeBlock.strength)), density, 0, BakeKinds.Shadow);
            t.SetFloat("_ShadowStrength", strength);
            if (strength != 1f) Kept(F.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_ShadowStrength");
        }

        bool Face(SdfShadeBlock sdf, ScalarInput density, List<ShadeStep> steps, ref float strength)
        {
            var at = new At("_ShadowStrengthMask", LilSlot.Main, F.ShadeSdf, null);
            if (!OnSet(at, sdf.map)) { Lost(F.ShadeSdf, code: "uvSet"); return false; }
            if (sdf.layout == SdfLayout.Mirrored)
            {
                if (!Can(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, Grade.Dropped, F.ShadeSdf, null, null); return false; }
                Bake(at, BakeJobs.Sdf(sdf, SdfLayout.RightLeftRG, uv, Before(LilSlot.Main)), BakeKinds.Shadow);
                Near(F.ShadeSdf, null, "_ShadowStrengthMask", "sdfFormat");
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
                if (raw != null && (offset != 0f || scale < 0f || scale > 1f || !OnSet(at, raw))) { offset = OnSet(at, raw) ? 1f : Middle(density); scale = 1f; raw = OnSet(at, raw) ? density : null; }
                bool plain = raw == null ? !HasAlpha(sdf.map) : Same(raw.tex, sdf.map) && ReadsOnly(raw, 3);
                if (!Place(at, sdf.map, plain, BakeKinds.Shadow, outUv => BakeJobs.Pack(ScalarInput.From(sdf.map, 0), ScalarInput.From(sdf.map, 1), ScalarInput.From(sdf.map, 2), raw, uv, outUv))) return false;
                strength *= raw == null ? offset : scale;
            }
            t.SetFloat("_ShadowMaskType", 2f); t.SetFloat("_ShadowFlatBlur", sdf.vertical);
            return true;
        }

        static ShadeStep Copy(ShadeStep s) => new ShadeStep
        {
            min = s.min, max = s.max, curve = s.curve, source = s.source, color = s.color, map = s.map, mapAlphaIsWeight = s.mapAlphaIsWeight, strength = s.strength,
            normalStrength = s.normalStrength, receiveShadow = s.receiveShadow, borderMap = s.borderMap, blurMap = s.blurMap
        };

        // ── Ramps ──

        List<ShadeStep> FromRamp(RampInput r)
        {
            var colors = r.samples != null && r.samples.Length > 0 ? r.samples : Row(Live(r.map)?.texture, r.row);
            if (colors == null) { Lost(F.ShadeRamp); return new List<ShadeStep>(); }
            var fit = RampMath.FindSteps(colors, shape.lite ? 2 : 3);
            _tint *= fit.lit;
            float width = r.range.y - r.range.x;
            foreach (var s in fit.steps) { s.min = r.range.x + s.min * width; s.max = r.range.x + s.max * width; s.receiveShadow = r.receiveShadow; }
            Near(F.ShadeRamp, null, "_ShadowBorder", "rampSteps", -1, fit.steps.Count.ToString());
            return fit.steps;
        }

        /// <summary>One line of a texture as the shader sees it; null when it can't be read.</summary>
        static Color[] Row(Texture map, float v)
        {
            if (map == null || !TextureStats.HasGpu) return null;
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, 0));
            var read = new Texture2D(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                using (GpuState.Keep())
                {
                    Graphics.Blit(map, rt, new Vector2(1f, 0f), new Vector2(0f, v));
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, RampMath.Width, 1), 0, 0, false);
                }
                return read.GetPixels();
            }
            finally { RenderTexture.ReleaseTemporary(rt); UnityEngine.Object.DestroyImmediate(read); }
        }

        // ── Highlights and reflections ──

        /// <summary>lilToon has one highlight, hard or soft, and shares its color, strength and smoothness with the reflection.</summary>
        void Reflection()
        {
            var p = m.pbr; var toon = m.toonSpec; var hair = m.hairSpec; ScalarInput gloss = null;
            if (p != null)
            {
                LostIf(p.clearCoat != null, F.PbrClearCoat); LostIf(p.sheen != null, F.PbrSheen); LostIf(p.subsurface != null, F.PbrSubsurface);
                if (p.workflow == PbrWorkflow.Specular) p = ToMetallic(p);
            }
            else if (m.blinnPhong is BlinnPhongBlock old)
            {
                var f0 = old.color * (8f / (old.exponent + 2f));
                p = new PbrBlock { smoothness = ScalarInput.Const(1f - Mathf.Pow(2f / (old.exponent + 2f), 0.25f)), reflectance = Mathf.Min(1f, f0.Max), tint = f0.IsBlack ? ColorValue.White : f0 * (1f / f0.Max), highlight = f0.IsBlack ? 0f : 1f, environment = 0f };
                gloss = old.gloss;
                Near(F.BlinnPhong, null, "_ReflectionColor", "blinnPhong");
            }
            if (p == null && toon == null && hair == null) return;

            bool shines = p != null && p.highlight > 0f, reflects = p != null && p.environment > 0f;
            if (shines && toon != null) { Lost(F.PbrHighlight, nameof(PbrBlock.highlight)); shines = false; }
            if (hair != null && (shines || toon != null)) { Lost(F.HairSpec); hair = null; }
            bool metal = p != null && !(Live(p.metallic) is ScalarInput v && v.IsConstant && v.Constant <= 0f);
            if (!shines && !reflects && !metal && toon == null && hair == null) return;
            t.SetFloat("_UseReflection", 1f);
            Flag("_ApplySpecular", shines || toon != null || hair != null); Flag("_SpecularToon", toon != null || hair != null); Flag("_ApplyReflection", reflects);

            // Whose color it is.
            var color = toon?.color ?? hair?.color ?? p.tint; var map = toon != null ? toon.map : hair != null && !reflects ? null : p.tintMap; var mask = toon?.mask ?? hair?.mask ?? gloss;
            float strength = toon?.strength ?? hair?.strength ?? Mathf.Max(p.highlight, p.environment);
            if (!shines && !reflects && toon == null && hair == null) strength = 1f;
            var field = toon != null ? F.ToonSpec : hair != null ? F.HairSpec : shines ? F.PbrHighlight : F.PbrEnvironment;
            strength *= Tinted(new At("_ReflectionColorTex", LilSlot.MainSt, field, toon != null ? nameof(ToonSpecBlock.map) : nameof(PbrBlock.tintMap)), map, mask, BakeKinds.Masks, ref color, toon != null);
            t.SetColor("_ReflectionColor", color, strength);
            Kept(field, toon != null ? nameof(ToonSpecBlock.color) : nameof(PbrBlock.tint), "_ReflectionColor");
            bool shared = reflects && (toon != null || hair != null) ? !p.tint.Equals(color) || p.environment != (toon?.strength ?? hair.strength) || !Same(Live(p.tintMap), Live(map)) && (Live(p.tintMap) ?? Live(map)) != null : shines && reflects && p.highlight != p.environment;
            if (shared) Near(F.PbrEnvironment, nameof(PbrBlock.environment), "_ReflectionColor", "sharedStrength");
            SetBlend("_ReflectionBlendMode", toon?.blend ?? p?.blend ?? BlendKind.Add, field, "blend", -1);
            bool fades = toon?.fadeWithAlpha ?? p?.fadeWithAlpha ?? true;
            Flag("_ReflectionApplyTransparency", fades);
            if (p != null && Blends) Kept(F.PbrFadeSplit, nameof(PbrBlock.fadeWithAlpha), "_ReflectionApplyTransparency");

            if (p != null)
            {
                if (!_flow) Scaled("_Metallic", new At("_MetallicGlossMap", LilSlot.MainSt, F.PbrMetallic, nameof(PbrBlock.metallic)), p.metallic);
                Number("_Reflectance", p.reflectance, F.PbrReflectance, nameof(PbrBlock.reflectance));
                t.SetFloat("_ReflectionNormalStrength", p.normalStrength);
                Extras(p);
            }
            t.SetFloat("_SpecularNormalStrength", toon?.normalStrength ?? p?.normalStrength ?? 1f);
            if (toon != null) ToonEdge(toon, reflects ? p : null);
            else if (hair != null) Hair(hair, reflects ? p : null);
            else Scaled("_Smoothness", new At("_SmoothnessTex", LilSlot.MainSt, F.PbrSmoothness, nameof(PbrBlock.smoothness)), p.smoothness);
        }

        void Extras(PbrBlock p)
        {
            if (p.specularAA) Number("_GSAAStrength", 1f, F.PbrHighlight, nameof(PbrBlock.specularAA));
            if (p.anisotropy != 0f)
            {
                // With it a hard highlight would turn into a ring.
                if (m.toonSpec != null || m.hairSpec != null) Lost(F.PbrAnisotropy);
                else
                {
                    t.SetFloat("_UseAnisotropy", 1f); t.SetFloat("_Anisotropy2Reflection", 1f); t.SetFloat("_AnisotropyScale", p.anisotropy);
                    Near(F.PbrAnisotropy, nameof(PbrBlock.anisotropy), "_AnisotropyScale", "anisotropyClose");
                }
            }
            if (p.cubemap?.cubemap == null) return;
            t.SetBaked("_ReflectionCubeTex", p.cubemap.cubemap); t.SetColor("_ReflectionCubeColor", p.cubemap.color, 1f);
            Flag("_ReflectionCubeOverride", p.cubemap.overrideProbe); t.SetFloat("_ReflectionCubeEnableLighting", p.cubemap.lit);
            Kept(F.PbrCubemap, nameof(CubemapBlock.cubemap), "_ReflectionCubeTex"); Kept(F.PbrCubemap, nameof(CubemapBlock.color), "_ReflectionCubeColor");
        }

        /// <param name="shared">The reflection that has to have the same smoothness; null = there is none.</param>
        void ToonEdge(ToonSpecBlock s, PbrBlock shared)
        {
            float min = s.min, max = s.max;
            var smoothness = s.smoothness;
            if (shared != null)
            {
                var a = Live(s.smoothness); var b = Live(shared.smoothness);
                bool same = a.IsConstant && b.IsConstant ? Mathf.Approximately(a.Constant, b.Constant) : Same(a.tex, b.tex) && a.weights == b.weights && a.scale == b.scale && a.offset == b.offset;
                if (!same)
                {
                    smoothness = shared.smoothness;
                    // The highlight gets its size from smoothness. Another one is made up for by moving its edge.
                    if (a.IsConstant && b.IsConstant)
                    {
                        float k = Mathf.Pow((1f - Mathf.Min(a.Constant, 0.999f)) / (1f - Mathf.Min(b.Constant, 0.999f)), 2f);
                        min = Mathf.Pow(Mathf.Clamp01(min), k); max = Mathf.Pow(Mathf.Clamp01(max), k);
                    }
                    Near(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_Smoothness", "sharedStrength");
                }
            }
            Scaled("_Smoothness", new At("_SmoothnessTex", LilSlot.MainSt, shared != null ? F.PbrSmoothness : F.ToonSpec, nameof(ToonSpecBlock.smoothness)), smoothness);
            Edge("_SpecularBorder", "_SpecularBlur", min, max, EdgeCurve.Linear, true, F.ToonSpec, nameof(ToonSpecBlock.min), nameof(ToonSpecBlock.max));
            Kept(F.ToonSpec, nameof(ToonSpecBlock.normalStrength), "_SpecularNormalStrength");
            // It is only hidden by shadows from something else.
            LostIf(s.shadowMask < 1f, F.ToonSpec, nameof(ToonSpecBlock.shadowMask));
        }

        /// <summary>The ring lilToon makes of a hard highlight with anisotropy: thin along the strands, wide across. See LilReader.Hair for how the widths compare.</summary>
        /// <param name="shared">The reflection that has to have the same smoothness; null = there is none.</param>
        void Hair(HairSpecBlock h, PbrBlock shared)
        {
            const float spread = 0.2f, across = 10f;
            float narrow = 2f / Mathf.Sqrt(Mathf.Max(1f, h.exponent)), rough = Mathf.Min(1f, narrow / (1f - spread));
            if (shared != null) rough = Mathf.Max(0.0025f, Mathf.Pow(1f - Middle(Live(shared.smoothness)), 2f));
            t.SetFloat("_UseAnisotropy", 1f); t.SetFloat("_Anisotropy2Reflection", 1f); t.SetFloat("_AnisotropyScale", spread);
            if (shared == null) t.SetFloat("_Smoothness", 1f - Mathf.Sqrt(rough)); else Scaled("_Smoothness", new At("_SmoothnessTex", LilSlot.MainSt, F.PbrSmoothness, nameof(PbrBlock.smoothness)), shared.smoothness);
            t.SetFloat("_AnisotropyTangentWidth", across); t.SetFloat("_AnisotropyBitangentWidth", Mathf.Min(10f, narrow / (rough * (1f - spread))));
            t.SetFloat("_AnisotropyShift", h.shift);
            // Its peak is 1 / (both widths) / 4, and what is above one half is seen.
            t.SetFloat("_AnisotropySpecularStrength", Mathf.Min(10f, 4f * rough * (1f + spread) * across * narrow));
            Near(F.HairSpec, null, "_Anisotropy2Reflection", "anisotropyClose");
            LostIf(Live(h.map) != null, F.HairSpec, nameof(HairSpecBlock.map));
        }

        /// <summary>The same surface for the Metallic workflow. A single color needs no texture: a non-metal may have that reflectance and that tint.</summary>
        PbrBlock ToMetallic(PbrBlock p)
        {
            var map = Live(p.specularMap);
            var under = Live(m.baseColor.map);
            bool bakes = map != null && map.uv == UvSource.Uv0 && (under == null || under.uv == UvSource.Uv0) && Can(BakeKinds.MainColor) && Can(BakeKinds.Masks);
            var r = new PbrBlock
            {
                smoothness = p.smoothness, highlight = p.highlight, environment = p.environment, blend = p.blend, normalStrength = p.normalStrength, fadeWithAlpha = p.fadeWithAlpha,
                specularAA = p.specularAA, anisotropy = p.anisotropy, cubemap = p.cubemap, tint = p.tint, tintMap = p.tintMap
            };
            Near(F.PbrSpecularWorkflow, null, bakes ? "_MetallicGlossMap" : "_Reflectance", "workflow");
            if (!bakes)
            {
                var f0 = p.specular * Average(map);
                float most = Mathf.Min(1f, f0.Max);
                r.reflectance = most;
                if (f0.Max > 0f) r.tint = p.tint * (f0 * (1f / f0.Max));
                // What is reflected is missing in the color.
                _tint *= Mathf.Min(1f, (1f - most) / 0.96f);
                return r;
            }
            _flow = true;
            r.metallic = ScalarInput.Const(1f);
            t.SetFloat("_Metallic", 0f);
            Bake(new At("_MetallicGlossMap", LilSlot.MainSt, F.PbrMetallic, nameof(PbrBlock.metallic)), BakeJobs.Workflow(m.baseColor, p, FlowOut.Metallic, uv, Before(LilSlot.MainSt)), BakeKinds.Masks, ColorWriteMask.Red, (x, h) =>
            {
                if (h.Error != null) return;
                x.SetFloat("_Metallic", h.IsConstant ? h.Constant.x : 1f);
                x.SetBaked("_MetallicGlossMap", h.IsConstant ? null : h.Texture);
                if (h.St is Vector4 st) x.SetTiling("_MetallicGlossMap", new Vector2(st.x, st.y), new Vector2(st.z, st.w));
            });
            return r;
        }
    }
}
