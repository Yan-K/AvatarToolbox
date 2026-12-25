using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class LilWriter
    {
        /// <summary>The noise lilToon comes with for fur. The default of the property is white, which is no fur at all.</summary>
        const string FurNoise = "3d421fc7bc8924f4985df741bf8d70ed";

        /// <summary>A strength for a slot that stops at 1. What is added can have the rest in its color.</summary>
        float Strength(float strength, BlendKind blend, ref ColorValue color, F field, string member, int index = -1)
        {
            if (strength <= 1f) return strength;
            if (blend == BlendKind.Add) color *= strength; else Near(field, member, null, "clamped", index);
            return 1f;
        }

        /// <summary>The same for a side of the mesh: lilToon can only leave out the back.</summary>
        void Faces(string property, FaceSide faces, F field, string member, int index = -1)
        {
            Flag(property, faces == FaceSide.Front);
            if (faces == FaceSide.Back) Lost(field, member, index); else Kept(field, member, property, index);
        }

        /// <summary>What lies under the light in the model and over it here. Multiplied it is the same, otherwise it gets the light and the shadow that would have been on it.</summary>
        void Over(LightOrder order, BlendKind blend, ref float lit, ref float shadow, F field, string property, int index)
        {
            if (order == LightOrder.AfterLighting) return;
            if (blend == BlendKind.Multiply) lit = 0f; else { lit = 1f; shadow = 1f; }
            Near(field, null, property, "afterLight", index);
        }

        static UvTransform Plain => new UvTransform();

        // ── Matcap ──

        void Matcaps()
        {
            int used = 0;
            for (int i = 0; i < m.matcaps.Count; i++)
            {
                if (Live(m.matcaps[i].map) == null) continue;
                if (used == 2) { Lost(F.Matcap, null, i, "tooMany"); continue; }
                Matcap(m.matcaps[i], i, used++ == 0 ? "_MatCap" : "_MatCap2nd");
            }
        }

        void Matcap(MatcapBlock c, int i, string n)
        {
            t.SetFloat("_Use" + n.Substring(1), 1f);
            var color = c.color;
            float strength = Strength(c.strength, c.blend, ref color, F.Matcap, nameof(MatcapBlock.strength), i);
            strength *= Mask3(new At(n + "BlendMask", LilSlot.MainSt, F.MatcapMask, nameof(MatcapBlock.mask), i), c.mask);
            t.SetColor(n + "Color", color, 1f); t.SetFloat(n + "Blend", strength);
            Kept(F.Matcap, nameof(MatcapBlock.color), n + "Color", i); Kept(F.Matcap, nameof(MatcapBlock.strength), n + "Blend", i);
            MatcapMap(c, i, n, color);
            SetBlend(n + "BlendMode", c.blend, F.MatcapBlend, nameof(MatcapBlock.blend), i);

            float lit = c.lit, shadow = c.shadowMask;
            Over(c.order, c.blend, ref lit, ref shadow, F.MatcapBefore, n + "EnableLighting", i);
            Number(n + "EnableLighting", lit, F.MatcapUnlit, nameof(MatcapBlock.lit), i);
            Number(n + "ShadowMask", shadow, F.Matcap, nameof(MatcapBlock.shadowMask), i);
            Number(n + "MainStrength", c.albedoTint, F.Matcap, nameof(MatcapBlock.albedoTint), i);
            Number(n + "NormalStrength", c.normalStrength, F.Matcap, nameof(MatcapBlock.normalStrength), i);
            Number(n + "Lod", c.blurMip, F.Matcap, nameof(MatcapBlock.blurMip), i);
            Number(n + "ApplyTransparency", c.fadeWithAlpha ? 1f : 0f, F.Matcap, nameof(MatcapBlock.fadeWithAlpha), i);
            Faces(n + "BackfaceMask", c.faces, F.Matcap, nameof(MatcapBlock.faces), i);
            MatcapView(c, i, n);
            if (Live(c.customNormal?.map) == null || !Bumps(new At(n + "BumpMap", LilSlot.MainSt, F.MatcapCustomNormal, nameof(MatcapBlock.customNormal), i), n + "BumpScale", c.customNormal, m.normal?.srpScale == true, out float scale)) return;
            t.SetFloat(n + "CustomNormal", 1f); Number(n + "BumpScale", scale, F.MatcapCustomNormal, nameof(NormalLayer.scale), i);
        }

        void MatcapView(MatcapBlock c, int i, string n)
        {
            Number(n + "ZRotCancel", c.up == MatcapUp.World ? 1f : 0f, F.Matcap, nameof(MatcapBlock.up), i);
            Number(n + "Perspective", c.perspective ? 1f : 0f, F.Matcap, nameof(MatcapBlock.perspective), i);
            t.SetVector(n + "BlendUV1", c.uv1Blend);
        }

        void MatcapMap(MatcapBlock c, int i, string n, ColorValue color)
        {
            string name = n + "Tex";
            t.SetTexture(name, c.map);
            var own = LilUv.As(c.map.transform, UvOrder.TileThenRotate);
            // Its tiling works from the middle of the picture, and it can't be turned.
            void Tile(UvTransform u) => t.SetTiling(name, u.tiling, 2f * u.offset - Vector2.one + u.tiling);
            if (own != null && own.rotation == 0f && c.map.slice < 0 && (c.useMapAlpha || !HasAlpha(c.map)))
            {
                Tile(own);
                if (own.HasMotion) Near(F.Matcap, nameof(MatcapBlock.map), name, "uvMotion", i); else Kept(F.Matcap, nameof(MatcapBlock.map), name, i);
                return;
            }
            Tile(LilUv.St(c.map.transform));
            if (!Can(BakeKinds.MatCap)) { Off(BakeKinds.MatCap, Grade.Approx, F.Matcap, nameof(MatcapBlock.map), name, i); return; }
            // Laid out anew as a whole, so nothing is left for the tiling.
            Bake(new At(name, LilSlot.Main, F.Matcap, nameof(MatcapBlock.map), i), BakeJobs.Matcap(new MatcapBlock { map = c.map, useMapAlpha = c.useMapAlpha }, MatcapBake.Plain, false, Matrix4x4.identity), BakeKinds.MatCap, apply: (x, h) =>
            {
                if (h.Error != null) return;
                x.SetBaked(name, h.IsConstant ? null : h.Texture); x.SetTiling(name, Vector2.one, Vector2.zero);
                x.SetColor(n + "Color", color * Rest(h, out float alpha), alpha);
            });
        }

        /// <summary>What the texture could not hold, for the color next to it.</summary>
        static ColorValue Rest(BakeHandle h, out float alpha)
        {
            var k = h.IsConstant ? h.Constant : Vector4.one;
            alpha = k.w;
            return new ColorValue(k.x * h.HdrScale.x, k.y * h.HdrScale.y, k.z * h.HdrScale.z);
        }

        /// <summary>A slot that has a strength for each of the three colors. Returns what is left for a property.</summary>
        float Mask3(in At at, ScalarInput v)
        {
            v = Live(v);
            if (v == null) return 1f;
            Split(v, out var raw, out float scale, out float offset);
            if (raw == null) return offset;
            if (offset != 0f || scale < 0f || scale > 1f) { raw = v; scale = 1f; }
            if (!OnSet(at, raw)) { Near(at.field, at.member, null, "average", at.index); return Middle(v); }
            bool colors = raw.mode != MaskMode.Weighted;
            ScalarInput Part(int channel)
            {
                if (!colors) return raw;
                var w = Vector4.zero; w[channel] = 1f;
                return new ScalarInput { tex = raw.tex, weights = w, scale = raw.scale, offset = raw.offset, clamp01 = raw.clamp01, times = raw.times };
            }
            bool plain = colors && raw.scale == 1f && raw.offset == 0f && raw.times == null && raw.tex != null;
            if (raw.tex != null) return Place(at, raw.tex, plain, BakeKinds.Masks, outUv => BakeJobs.Pack(Part(0), Part(1), Part(2), null, uv, outUv), ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue) ? scale : Middle(v);
            return Channel(at, raw, 0) ? scale : Middle(v);
        }

        // ── Rim ──

        /// <summary>One that brightens and one that darkens.</summary>
        void Rims()
        {
            bool rim = false, shade = shape.gem;
            // RimShade has little more than a color. What needs the rest takes the other place, if that is free.
            bool Simple(RimBlock r) => Live(r.map) == null && r.lit == 0f && r.shadowMask == 0f && r.albedoTint == 0f && r.direction == null && r.faces == FaceSide.Both;
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < m.rims.Count; i++)
                {
                    var r = m.rims[i];
                    bool darkens = r.blend == BlendKind.Multiply, first = !darkens || Simple(r);
                    if (first != (pass == 0)) continue;
                    if (darkens && first && !shade) { shade = true; RimShade(r, i); }
                    else if (!rim) { rim = true; Rim(r, i); }
                    else if (darkens && !shade) { shade = true; RimShade(r, i); }
                    else Lost(darkens ? F.RimShade : F.Rim, null, i, "tooMany");
                }
            var depth = m.extra.depthRim;
            if (depth == null) return;
            if (rim) { Lost(F.DepthRim); return; }
            DepthRim(depth);
        }

        void Rim(RimBlock r, int i)
        {
            t.SetFloat("_UseRim", 1f);
            var color = r.color;
            float strength = Strength(r.strength, r.blend, ref color, F.Rim, nameof(RimBlock.strength), i);
            strength *= Tinted(new At("_RimColorTex", LilSlot.MainSt, Live(r.map) != null ? F.Rim : F.RimMask, Live(r.map) != null ? nameof(RimBlock.map) : nameof(RimBlock.mask), i), r.map, r.mask, BakeKinds.Masks, ref color);
            t.SetColor("_RimColor", color, strength);
            Kept(F.Rim, nameof(RimBlock.color), "_RimColor", i);
            SetBlend("_RimBlendMode", r.blend, F.Rim, nameof(RimBlock.blend), i);
            RimEdge(r, i, "_RimFresnelPower", "_RimBorder", "_RimBlur", F.Rim, F.RimEdge);
            float lit = r.lit, shadow = r.shadowMask;
            Over(r.order, r.blend, ref lit, ref shadow, F.Rim, "_RimEnableLighting", i);
            Number("_RimEnableLighting", lit, F.RimUnlit, nameof(RimBlock.lit), i);
            Number("_RimShadowMask", shadow, F.Rim, nameof(RimBlock.shadowMask), i);
            Number("_RimMainStrength", r.albedoTint, F.Rim, nameof(RimBlock.albedoTint), i);
            Number("_RimNormalStrength", r.normalStrength, F.Rim, nameof(RimBlock.normalStrength), i);
            Number("_RimApplyTransparency", r.fadeWithAlpha ? 1f : 0f, F.Rim, nameof(RimBlock.fadeWithAlpha), i);
            Faces("_RimBackfaceMask", r.faces, F.Rim, nameof(RimBlock.faces), i);
            if (!(r.direction is RimDirectionBlock d)) return;
            Number("_RimDirStrength", d.strength, F.RimDirection, nameof(RimDirectionBlock.strength), i);
            Number("_RimDirRange", d.range, F.RimDirection, nameof(RimDirectionBlock.range), i);
            Number("_RimIndirRange", d.indirectRange, F.RimDirection, nameof(RimDirectionBlock.indirectRange), i);
            t.SetColor("_RimIndirColor", d.indirectColor, d.indirectStrength);
            Kept(F.RimDirection, nameof(RimDirectionBlock.indirectColor), "_RimIndirColor", i);
            Edge("_RimIndirBorder", "_RimIndirBlur", d.indirectMin, d.indirectMax, EdgeCurve.Linear, true, F.RimDirection, nameof(RimDirectionBlock.indirectMin), nameof(RimDirectionBlock.indirectMax), i);
        }

        void RimShade(RimBlock r, int i)
        {
            t.SetFloat("_UseRimShade", 1f);
            var color = r.color;
            if (Live(r.map) != null) { color *= Average(Live(r.map)); Near(F.RimShade, nameof(RimBlock.map), "_RimShadeColor", "average", i); }
            float strength = Strength(r.strength, r.blend, ref color, F.RimShade, nameof(RimBlock.strength), i) * Mask(new At("_RimShadeMask", LilSlot.Main, F.RimShade, nameof(RimBlock.mask), i), r.mask);
            t.SetColor("_RimShadeColor", color, strength);
            Kept(F.RimShade, nameof(RimBlock.color), "_RimShadeColor", i);
            RimEdge(r, i, "_RimShadeFresnelPower", "_RimShadeBorder", "_RimShadeBlur", F.RimShade, F.RimShade);
            Number("_RimShadeNormalStrength", r.normalStrength, F.RimShade, nameof(RimBlock.normalStrength), i);
            LostIf(r.direction != null, F.RimDirection, null, i);
            LostIf(r.shadowMask > 0f, F.RimShade, nameof(RimBlock.shadowMask), i);
            LostIf(r.faces != FaceSide.Both, F.RimShade, nameof(RimBlock.faces), i);
        }

        void RimEdge(RimBlock r, int i, string powerName, string border, string blur, F field, F edge)
        {
            float power = r.power, min = r.min, max = r.max;
            if (r.lift != 0f)
            {
                // The curve goes into the search as well.
                FitLift(r, out power, out min, out max);
                Near(field, nameof(RimBlock.lift), powerName, "rimLift", i);
                Edge(border, blur, min, max, EdgeCurve.Linear, true, edge, nameof(RimBlock.min), nameof(RimBlock.max), i);
            }
            else Edge(border, blur, min, max, r.curve, true, edge, nameof(RimBlock.min), nameof(RimBlock.max), i);
            t.SetFloat(powerName, Mathf.Clamp(power, 0.01f, 50f));
            if (power < 0.01f || power > 50f) Near(field, nameof(RimBlock.power), powerName, "clamped", i); else Kept(field, nameof(RimBlock.power), powerName, i);
        }

        /// <summary>The power and the edge that come closest without the lift. There is no formula that does it well (model.md §2.6), so it is tried out.</summary>
        internal static void FitLift(RimBlock r, out float power, out float min, out float max)
        {
            const int count = 64;
            float At(float v, float a, float b, bool smooth) { float x = b > a ? Mathf.Clamp01((v - a) / (b - a)) : v >= a ? 1f : 0f; return smooth ? x * x * (3f - 2f * x) : x; }
            var want = new float[count];
            for (int i = 0; i < count; i++) want[i] = At(Mathf.Pow(Mathf.Clamp01((i + 0.5f) / count + r.lift), r.power), r.min, r.max, r.curve == EdgeCurve.Smoothstep);
            float Error(float[] p)
            {
                if (p[0] < -4.6f || p[0] > 3.9f || p[1] < 0f || p[2] > 1f || p[2] < p[1] + 1e-3f) return float.MaxValue;
                float sum = 0f, k = Mathf.Exp(p[0]);
                for (int i = 0; i < count; i++) { float d = At(Mathf.Pow((i + 0.5f) / count, k), p[1], p[2], false) - want[i]; sum += d * d; }
                return sum;
            }
            float[] best = null; float least = float.MaxValue;
            foreach (float start in new[] { 1f, 0.5f, 0.2f })
                foreach (float edge in new[] { 1f, 0.5f, 0.25f })
                {
                    var p = new[] { Mathf.Clamp(Mathf.Log(Mathf.Max(0.02f, r.power * start)), -3.9f, 3.9f), 0f, edge };
                    var step = new[] { 0.5f, 0.1f, 0.2f };
                    float now = Error(p);
                    while (step[0] > 1e-3f)
                    {
                        bool better = false;
                        for (int i = 0; i < 3; i++)
                            foreach (float sign in new[] { 1f, -1f })
                            {
                                float old = p[i]; p[i] = old + sign * step[i];
                                float next = Error(p);
                                if (next < now) { now = next; better = true; break; }
                                p[i] = old;
                            }
                        if (!better) for (int i = 0; i < 3; i++) step[i] *= 0.5f;
                    }
                    if (now < least) { least = now; best = p; }
                }
            power = Mathf.Exp(best[0]); min = best[1]; max = best[2];
        }

        /// <summary>A line of the same width everywhere needs the depth of the scene. The closest thing is a hard, thin rim.</summary>
        void DepthRim(DepthRimBlock r)
        {
            var color = r.color; float strength = Strength(r.strength, BlendKind.Add, ref color, F.DepthRim, null);
            t.SetFloat("_UseRim", 1f); t.SetColor("_RimColor", color, strength);
            t.SetFloat("_RimBlendMode", (float)BlendKind.Add); t.SetFloat("_RimFresnelPower", 3f); t.SetFloat("_RimBorder", 0.4f); t.SetFloat("_RimBlur", 0.1f);
            Near(F.DepthRim, null, "_UseRim", "depthRimAsRim");
        }

        void Backlight()
        {
            var b = m.backlight;
            if (b == null) return;
            t.SetFloat("_UseBacklight", 1f);
            var color = b.color; float strength = Strength(b.strength, BlendKind.Add, ref color, F.Backlight, nameof(BacklightBlock.strength));
            if (Live(b.map) != null) Colored(new At("_BacklightColorTex", LilSlot.MainSt, F.Backlight, nameof(BacklightBlock.map)), b.map, BakeKinds.Masks, ref color);
            t.SetColor("_BacklightColor", color, strength); Kept(F.Backlight, nameof(BacklightBlock.color), "_BacklightColor");
            Edge("_BacklightBorder", "_BacklightBlur", b.min, b.max, EdgeCurve.Linear, true, F.Backlight, nameof(BacklightBlock.min), nameof(BacklightBlock.max));
            Number("_BacklightDirectivity", b.directivity, F.Backlight, nameof(BacklightBlock.directivity));
            Number("_BacklightViewStrength", b.viewStrength, F.Backlight, nameof(BacklightBlock.viewStrength));
            Number("_BacklightNormalStrength", b.normalStrength, F.Backlight, nameof(BacklightBlock.normalStrength));
            Number("_BacklightMainStrength", b.albedoTint, F.Backlight, nameof(BacklightBlock.albedoTint));
            Number("_BacklightReceiveShadow", b.receiveShadow ? 1f : 0f, F.Backlight, nameof(BacklightBlock.receiveShadow));
            Faces("_BacklightBackfaceMask", b.faces, F.Backlight, nameof(BacklightBlock.faces));
        }

        // ── Emission ──

        void Emissions()
        {
            Emissions(2, (i, n) => Emission(m.emissions[i], i, n));
        }

        /// <summary>Those that are too many are added up in one texture.</summary>
        void Emissions(int slots, Action<int, string> write)
        {
            var list = Enumerable.Range(0, m.emissions.Count).ToList();
            var sum = new List<int>();
            if (list.Count > slots && Can(BakeKinds.Emission))
            {
                var plain = list.Where(i => Adds(m.emissions[i])).ToList();
                int wanted = list.Count - slots + 1;
                if (plain.Count >= wanted) { sum = plain.Skip(plain.Count - wanted).ToList(); list = list.Except(sum).ToList(); }
            }
            int used = 0;
            foreach (int i in list)
            {
                if (used == slots) { Lost(F.Emission, null, i, "tooMany"); continue; }
                write(i, used++ == 0 ? "_Emission" : "_Emission2nd");
            }
            if (sum.Count > 0) Sum(sum.Select(i => m.emissions[i]).ToList(), sum, used == 0 ? "_Emission" : "_Emission2nd");
        }

        /// <summary>It can be painted together with others.</summary>
        bool Adds(EmissionBlock e)
        {
            bool Flat(TexInput tex) => Live(tex) == null || tex.uv == UvSource.Uv0 && !Moves(tex, LilSlot.RawMotion);
            for (var v = e.mask; v != null; v = v.times) if (!Flat(v.tex)) return false;
            return e.blend == BlendKind.Add && e.blink == null && e.colorOverTime == null && e.fluorescence == 0f && Flat(e.map) && (e.albedoTint == 0f || Flat(m.baseColor.map));
        }

        void Sum(List<EmissionBlock> list, List<int> indices, string n)
        {
            t.SetFloat("_Use" + n.Substring(1), 1f);
            if (!shape.lite) { t.SetFloat(n + "BlendMode", (float)BlendKind.Add); t.SetFloat(n + "Blend", 1f); }
            foreach (int i in indices) if (m.emissions.Count > 1) Add(Grade.Baked, F.Emission, null, n + "Map", "emissionMerged", i);
            t.SetColor(n + "Color", ColorValue.Black, 1f);
            string name = n + "Map", color = n + "Color";
            Bake(new At(name, LilSlot.RawMotion, F.Emission, nameof(EmissionBlock.map), indices[0]), BakeJobs.EmissionStack(list, m.baseColor, uv, Matrix4x4.identity), BakeKinds.Emission, apply: (x, h) =>
            {
                if (h.Error != null) return;
                x.SetBaked(name, h.IsConstant ? null : h.Texture);
                if (h.St is Vector4 st) x.SetTiling(name, new Vector2(st.x, st.y), new Vector2(st.z, st.w));
                x.SetColor(color, Rest(h, out _), 1f);
            });
        }

        void Emission(EmissionBlock e, int i, string n)
        {
            t.SetFloat("_Use" + n.Substring(1), 1f);
            var color = e.color; float strength = e.strength;
            Blink(e, i, n, ref strength);
            strength = Strength(strength, e.blend, ref color, F.Emission, nameof(EmissionBlock.strength), i);
            if (Live(e.map) != null)
            {
                Colored(new At(n + "Map", LilSlot.RawMotion, F.Emission, nameof(EmissionBlock.map), i, 4), e.map, BakeKinds.Emission, ref color, !e.useMapAlpha);
                if (e.map.uv != UvSource.Uv0) Kept(F.EmissionOwnUv, null, n + "Map_UVMode", i);
            }
            strength *= EmissionMask(new At(n + "BlendMask", LilSlot.RawMotion, F.EmissionMask, nameof(EmissionBlock.mask), i), e);
            t.SetColor(n + "Color", color, 1f); Number(n + "Blend", strength, F.Emission, nameof(EmissionBlock.strength), i);
            Kept(F.Emission, nameof(EmissionBlock.color), n + "Color", i);
            SetBlend(n + "BlendMode", e.blend, F.Emission, nameof(EmissionBlock.blend), i);
            Number(n + "MainStrength", e.albedoTint, F.Emission, nameof(EmissionBlock.albedoTint), i);
            Number(n + "Fluorescence", e.fluorescence, F.Emission, nameof(EmissionBlock.fluorescence), i);
            if (Live(e.colorOverTime) != null)
            {
                t.SetFloat(n + "UseGrad", 1f); t.SetTexture(n + "GradTex", e.colorOverTime); Kept(F.Emission, nameof(EmissionBlock.colorOverTime), n + "GradTex", i);
                Number(n + "GradSpeed", e.colorOverTimeSpeed, F.Emission, nameof(EmissionBlock.colorOverTimeSpeed), i);
            }
            if (Blends && !e.fadeWithAlpha) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), n + "Color", "fadeTogether", i);
        }

        /// <summary>One that gives no light now: into the first slot, with the switch as it was. False = there is no such slot, or its texture or its mask can't go there as it is; then nothing is written.</summary>
        public bool Dark(EmissionBlock e)
        {
            const string n = "_Emission";
            var at = new At(n + "Map", LilSlot.RawMotion, F.Emission, nameof(EmissionBlock.map), 0, 4);
            var map = Live(e.map); bool exact = true;
            var own = map == null ? null : LilUv.Own(map, at.slot, uv, out exact, out _);
            if (!t.Has("_UseEmission") || map != null && (!exact || map.slice >= 0 || !OnSet(at, map)) || !DarkReader.SameAlpha(e, !shape.lite) || shape.lite && DarkReader.IsMasked(e)) return false;
            float strength = e.strength * DarkReader.Part(e);
            if (DarkReader.IsMasked(e))
            {
                var over = new At(n + "BlendMask", LilSlot.RawMotion, F.EmissionMask, nameof(EmissionBlock.mask), 0);
                var mask = Live(e.mask);
                // One channel of a gray texture is the same as its color.
                bool gray = mask.tex != null && mask.SingleChannel >= 0 && mask.SingleChannel < 3 && BakeDecision.Look.At(mask.tex.texture).IsGray && !NonToon.HasHoles(mask.tex);
                strength = e.strength * (gray ? Mask3(over, new ScalarInput { tex = mask.tex, mode = MaskMode.Rgb, scale = mask.scale, offset = mask.offset, clamp01 = mask.clamp01, times = mask.times }) : EmissionMask(over, e));
                if (_result.report.Any(r => r.grade != Grade.Exact)) { Set(over, null, new UvTransform()); return false; }
            }
            if (map != null) Set(at, map, own);
            t.SetColor(n + "Color", e.color * (shape.lite ? strength : Mathf.Max(strength, 1f)), 1f);
            if (!shape.lite) { t.SetFloat(n + "Blend", Mathf.Clamp01(strength)); t.SetFloat(n + "BlendMode", (float)BlendKind.Add); t.SetFloat(n + "MainStrength", Mathf.Clamp01(e.albedoTint)); }
            Flag("_UseEmission", !e.off);
            if (!e.off) t.Material.globalIlluminationFlags = e.gi;
            return true;
        }

        void Blink(EmissionBlock e, int i, string n, ref float strength)
        {
            if (!(e.blink is BlinkBlock b)) return;
            // Here it always goes up to 1, so the rest of it is in the strength.
            float low = Mathf.Min(b.min, b.max), high = Mathf.Max(b.min, b.max);
            if (high <= 0f) { strength = 0f; return; }
            strength *= high;
            t.SetVector(n + "Blink", new Vector4(1f - low / high, b.wave == BlinkWave.Square ? 1f : 0f, 2f * Mathf.PI * b.frequency, 2f * Mathf.PI * (b.phase + (b.min > b.max ? 0.5f : 0f))));
            Kept(F.EmissionBlink, nameof(EmissionBlock.blink), n + "Blink", i);
        }

        /// <summary>Its color multiplies the emission, its alpha the strength.</summary>
        float EmissionMask(in At at, EmissionBlock e)
        {
            var v = Live(e.mask);
            if (v == null) return 1f;
            if (v.mode != MaskMode.Rgba)
            {
                // What is added is the same with the mask in the color, and then a gray texture can stay as it is.
                if (v.mode == MaskMode.Rgb || e.blend == BlendKind.Add) return Mask3(at, v);
                return Mask(at, v, 3);
            }
            if (v.tex != null && v.scale == 1f && v.offset == 0f && v.times == null && OnSet(at, v.tex))
            {
                var tex = v.tex;
                return Place(at, tex, true, BakeKinds.Masks, outUv => BakeJobs.Pack(ScalarInput.From(tex, 0), ScalarInput.From(tex, 1), ScalarInput.From(tex, 2), ScalarInput.From(tex, 3), uv, outUv)) ? 1f : Middle(v);
            }
            Near(at.field, at.member, null, "average", at.index);
            return Middle(v);
        }

        // ── Glitter, dissolve, distance, tiles ──

        void Glitter()
        {
            var g = m.glitter;
            if (g == null) return;
            t.SetFloat("_UseGlitter", 1f);
            var color = g.color; float strength = Strength(g.strength, BlendKind.Add, ref color, F.Glitter, nameof(GlitterBlock.strength));
            if (Live(g.map) is TexInput map) Colored(new At("_GlitterColorTex", map.uv == UvSource.Uv0 ? LilSlot.MainSt : LilSlot.RawSt, F.Glitter, nameof(GlitterBlock.map), sets: 4), map, BakeKinds.Masks, ref color);
            t.SetColor("_GlitterColor", color, strength); Kept(F.Glitter, nameof(GlitterBlock.color), "_GlitterColor");
            Flag("_GlitterUVMode", g.uv == UvSource.Uv1);
            if (g.uv != UvSource.Uv0 && g.uv != UvSource.Uv1) Near(F.Glitter, nameof(GlitterBlock.uv), "_GlitterUVMode", "uvSet");
            t.SetVector("_GlitterParams1", new Vector4(g.density.x, g.density.y, g.size * g.size, g.contrast)); t.SetVector("_GlitterParams2", new Vector4(g.blinkSpeed, 0f, 0f, g.colorRandomness));
            Kept(F.Glitter, nameof(GlitterBlock.density), "_GlitterParams1"); Kept(F.Glitter, nameof(GlitterBlock.blinkSpeed), "_GlitterParams2");
            Number("_GlitterEnableLighting", g.lit, F.Glitter, nameof(GlitterBlock.lit));
            Number("_GlitterShadowMask", g.shadowMask, F.Glitter, nameof(GlitterBlock.shadowMask));
            Number("_GlitterMainStrength", g.albedoTint, F.Glitter, nameof(GlitterBlock.albedoTint));
            Number("_GlitterApplyTransparency", g.fadeWithAlpha ? 1f : 0f, F.Glitter, nameof(GlitterBlock.fadeWithAlpha));
        }

        void Dissolve()
        {
            var d = m.dissolve;
            if (d == null || Live(d.map)?.IsConstant != false) return;
            if (!SeesAlpha) { Lost(F.Dissolve); return; }
            // Its amount can't be put into the mask, so the mask has to be right as it is.
            if (!Channel(new At("_DissolveMask", LilSlot.RawSt, F.Dissolve, nameof(DissolveBlock.map)), Live(d.map), 0)) return;
            t.SetVector("_DissolveParams", new Vector4(1f, 0f, d.amount, d.edgeWidth));
            t.SetColor("_DissolveColor", d.edgeColor, 1f);
            Kept(F.Dissolve, nameof(DissolveBlock.amount), "_DissolveParams"); Kept(F.Dissolve, nameof(DissolveBlock.edgeColor), "_DissolveColor");
            if (d.edgeWidth > 0f && !d.edgeColor.IsBlack) Near(F.Dissolve, nameof(DissolveBlock.edgeWidth), "_DissolveParams", "dissolveEdge");
        }

        void DistanceFade()
        {
            var d = m.distanceFade;
            if (d == null) return;
            t.SetVector("_DistanceFade", new Vector4(d.start, d.end, d.strength, 0f));
            t.SetColor("_DistanceFadeColor", d.color, d.alphaAtEnd);
            Kept(F.DistanceFade, null, "_DistanceFade"); Kept(F.DistanceFade, nameof(DistanceFadeBlock.color), "_DistanceFadeColor");
        }

        void Udim()
        {
            var u = m.udim;
            if (u == null || !u.hidden.Contains(true)) return;
            t.SetFloat("_UDIMDiscardCompile", 1f); t.SetFloat("_UDIMDiscardUV", (float)u.uv); Flag("_UDIMDiscardMode", u.perPixel);
            for (int i = 0; i < 16; i++) Flag($"_UDIMDiscardRow{i / 4}_{i % 4}", u.hidden[i]);
            Kept(F.Udim, null, "_UDIMDiscardCompile");
        }

        // ── Shaders of their own ──

        void Refraction()
        {
            var r = m.refraction;
            if (r == null) return;
            Number("_RefractionStrength", r.strength, F.Refraction, nameof(RefractionBlock.strength));
            Number("_RefractionFresnelPower", r.fresnelPower, F.Refraction, nameof(RefractionBlock.fresnelPower));
            if (shape.gem) { LostIf(!r.color.Equals(ColorValue.White), F.Refraction, nameof(RefractionBlock.color)); return; }
            t.SetColor("_RefractionColor", r.color, 1f); Kept(F.Refraction, nameof(RefractionBlock.color), "_RefractionColor");
            if (!shape.blur) { LostIf(r.blur > 0f, F.Refraction, nameof(RefractionBlock.blur)); return; }
            // It shares the smoothness with the reflection.
            bool taken = t.GetFloat("_UseReflection", 0f) != 0f;
            if (!taken) t.SetFloat("_Smoothness", 1f - r.blur);
            if (taken && Mathf.Abs(t.GetFloat("_Smoothness", 1f) - (1f - r.blur)) > 1e-3f) Near(F.Refraction, nameof(RefractionBlock.blur), "_Smoothness", "sharedStrength");
            else Kept(F.Refraction, nameof(RefractionBlock.blur), "_Smoothness");
        }

        void Gem()
        {
            var g = m.gem;
            if (g != null)
            {
                Number("_GemChromaticAberration", g.chromaticAberration, F.Gem, nameof(GemBlock.chromaticAberration));
                Number("_GemParticleLoop", g.particleLoop, F.Gem, nameof(GemBlock.particleLoop));
                t.SetColor("_GemParticleColor", g.particleColor, 1f); Kept(F.Gem, nameof(GemBlock.particleColor), "_GemParticleColor");
            }
            Refraction();
            if (!(m.pbr is PbrBlock p)) return;
            t.SetColor("_GemEnvColor", p.tint * p.environment, 1f); Kept(F.PbrEnvironment, nameof(PbrBlock.tint), "_GemEnvColor");
            // The gem pass samples it on the main UV without its own tiling.
            Scaled("_Smoothness", new At("_SmoothnessTex", LilSlot.Main, F.PbrSmoothness, nameof(PbrBlock.smoothness)), p.smoothness);
            Number("_Reflectance", p.workflow == PbrWorkflow.Specular ? Mathf.Min(1f, p.specular.Max) : p.reflectance, F.PbrReflectance, nameof(PbrBlock.reflectance));
            Extras(p);
        }

        /// <summary>A gem has no shadows and no layers.</summary>
        void LoseOnGems()
        {
            var l = m.lighting.model;
            LostIf(l == LightingModel.Toon, F.ShadeStep1); LostIf(l == LightingModel.Lambert, F.LightingLambert);
            LostIf(m.occlusion != null, F.Occlusion); LostIf(m.height != null, F.Height); LostIf(m.alpha != null, F.AlphaMask);
            LostIf(m.toonSpec != null, F.ToonSpec); LostIf(m.hairSpec != null, F.HairSpec); LostIf(m.blinnPhong != null, F.BlinnPhong);
            LostIf(m.pbr != null && m.pbr.highlight > 0f, F.PbrHighlight); LostIf(m.backlight != null, F.Backlight); LostIf(m.dissolve != null, F.Dissolve); LostIf(m.distanceFade != null, F.DistanceFade);
        }

        void Fur()
        {
            var f = m.fur;
            // Fur without any settings of its own can only come from a choice of shader.
            if (f == null) { t.SetVector("_FurVector", new Vector4(0f, 0f, 1f, 0f)); return; }
            float length = f.length * Mask(new At("_FurLengthMask", LilSlot.MainStill, F.Fur, nameof(FurBlock.lengthMask)), f.lengthMask);
            t.SetVector("_FurVector", new Vector4(f.direction.x, f.direction.y, f.direction.z, length)); Kept(F.Fur, nameof(FurBlock.length), "_FurVector");
            float direction = f.directionStrength;
            if (Live(f.directionMap) != null)
            {
                var layer = new NormalLayer { map = f.directionMap, scale = f.directionStrength };
                if (!Bumps(new At("_FurVectorTex", LilSlot.MainStill, F.Fur, nameof(FurBlock.directionMap)), "_FurVectorScale", layer, false, out direction)) direction = f.directionStrength;
            }
            Number("_FurVectorScale", direction, F.Fur, nameof(FurBlock.directionStrength));
            Amount(new At("_FurMask", LilSlot.Main, F.Fur, nameof(FurBlock.mask)), f.mask);
            if (Live(f.noise) != null) { t.SetBaked("_FurNoiseMask", null); Amount(new At("_FurNoiseMask", LilSlot.RawSt, F.Fur, nameof(FurBlock.noise)), f.noise); }
            else t.SetBaked("_FurNoiseMask", AssetDatabase.LoadAssetAtPath<Texture>(AssetDatabase.GUIDToAssetPath(FurNoise)));
            Number("_FurGravity", f.gravity, F.Fur, nameof(FurBlock.gravity)); Number("_FurRandomize", f.randomize, F.Fur, nameof(FurBlock.randomize)); Number("_FurAO", f.occlusion, F.Fur, nameof(FurBlock.occlusion));
            Number("_FurLayerNum", Mathf.Clamp(f.density, 1, 3), F.Fur, nameof(FurBlock.density));
            if (m.surface.stencil != null) Stencil("_FurStencil", m.surface.stencil);
        }

        /// <summary>A mask without a number next to it.</summary>
        void Amount(in At at, ScalarInput v) { v = Live(v); if (v != null && !(v.IsConstant && v.Constant >= 1f)) Channel(at, v, 0); }

        // ── Outline ──

        void Outline()
        {
            var o = m.outline;
            if (!shape.outline) { LostIf(o != null, F.Outline); return; }
            if (o == null) { t.SetFloat("_OutlineWidth", 0f); return; }
            OutlineWidth(o);
            OutlineColor(o);
            Number("_OutlineEnableLighting", o.lit, F.OutlineUnlit, nameof(OutlineBlock.lit));
            Number("_OutlineZBias", o.depthOffset, F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset));
            Number("_OutlineDeleteMesh", o.hideZeroWidth ? 1f : 0f, F.Outline, nameof(OutlineBlock.hideZeroWidth));
            if ((o.stencil ?? m.surface.stencil) is StencilBlock stencil) { Stencil("_OutlineStencil", stencil); if (o.stencil != null) Kept(F.SurfaceStencil, nameof(OutlineBlock.stencil), "_OutlineStencilRef"); }
            Flag("_OutlineAlphaToMask", m.surface.alphaToMask);
            if (!(o.highlight is OutlineHighlightBlock h)) return;
            if (shape.lite) { Lost(F.Outline, nameof(OutlineBlock.highlight)); return; }
            float scale = 1f / Mathf.Max(h.max - h.min, 1e-3f);
            t.SetColor("_OutlineLitColor", h.color, h.strength); t.SetFloat("_OutlineLitScale", scale); t.SetFloat("_OutlineLitOffset", -h.min * scale);
            Flag("_OutlineLitApplyTex", h.multiplyMap); Flag("_OutlineLitShadowReceive", h.receiveShadow);
            Kept(F.Outline, nameof(OutlineBlock.highlight), "_OutlineLitColor");
        }

        void OutlineWidth(OutlineBlock o)
        {
            float width = o.width, near = o.nearFade; string code = null;
            if (o.space == OutlineSpace.World) code = "outlineScale";
            // As wide as it would be two meters away with a view of 60 degrees.
            else if (o.space == OutlineSpace.Screen) { width *= 2f * 2f * Mathf.Tan(30f * Mathf.Deg2Rad); near = 1f; code = "outlineScreen"; }
            width *= Mask(new At("_OutlineWidthMask", LilSlot.MainStill, F.OutlineMask, nameof(OutlineBlock.mask)), o.mask);
            t.SetFloat("_OutlineWidth", width * 100f); t.SetFloat("_OutlineFixWidth", near);
            if (code == null) Kept(F.Outline, nameof(OutlineBlock.width), "_OutlineWidth"); else Near(o.space == OutlineSpace.Screen ? F.OutlineScreen : F.Outline, nameof(OutlineBlock.width), "_OutlineWidth", code);
            if (near > 0f && o.space != OutlineSpace.Screen && o.nearFadeDistance != 1f) Near(F.Outline, nameof(OutlineBlock.nearFade), "_OutlineFixWidth", "outlineNear"); else Kept(F.Outline, nameof(OutlineBlock.nearFade), "_OutlineFixWidth");

            // Either red is the width, or alpha is and the color is the direction.
            int vertex = o.vertexNormal && (o.vertexWidth == VertexChannel.A || o.vertexWidth == VertexChannel.None) ? 2 : o.vertexWidth == VertexChannel.R && !o.vertexNormal ? 1 : 0;
            t.SetFloat("_OutlineVertexR2Width", vertex);
            bool asked = o.vertexNormal || o.vertexWidth != VertexChannel.None;
            if (vertex == 0) LostIf(asked, F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth));
            else Kept(F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_OutlineVertexR2Width");
        }

        void OutlineColor(OutlineBlock o)
        {
            var b = m.baseColor;
            var map = Live(o.map); var under = Live(b.map); var color = o.color; var adjust = o.adjust;
            var at = new At("_OutlineTex", LilSlot.RawMotion, F.OutlineMap, nameof(OutlineBlock.map));
            if (o.albedoTint > 0f)
            {
                // It has one texture and one color, so it is all of the main color or none.
                Near(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), under != null && map == null ? "_OutlineTex" : "_OutlineColor", "outlineTint");
                if (under != null && map == null)
                {
                    if (o.albedoTint >= 0.5f) { map = under; adjust = b.adjust; color *= b.color * _tint; } else color *= ColorValue.Lerp(ColorValue.White, TextureStats.Average(b), o.albedoTint);
                }
                else color *= ColorValue.Lerp(ColorValue.White, under == null ? b.color * _tint : TextureStats.Average(b), o.albedoTint);
            }
            // Where the main texture is transparent the outline would still be seen.
            if (map == null && SeesAlpha && under != null && HasAlpha(under) && !b.ignoreMapAlpha) Warn("outlineSolid", "_OutlineTex");

            float hue = 0f, saturation = 1f, value = 1f, gamma = 1f;
            bool adjusts = adjust != null && adjust.ops.Count > 0, fits = !adjusts || !shape.lite && adjust.mask == null && adjust.TryGetHsvg(out hue, out saturation, out value, out gamma);
            if (adjusts && fits) { t.SetVector("_OutlineTexHSVG", new Vector4(hue, saturation, value, gamma)); Kept(F.OutlineMap, nameof(OutlineBlock.adjust), "_OutlineTexHSVG"); }
            if (map != null) Colored(at, map, BakeKinds.MainColor, ref color, map == under && b.ignoreMapAlpha, fits ? null : adjust);
            t.SetColor("_OutlineColor", color, 1f);
            Kept(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");
        }

        // ── Lite ──

        /// <summary>The shadow colors are textures and there is one matcap, one rim and one emission, with their masks in one texture.</summary>
        void WriteLite()
        {
            ShadeLite();
            BaseColor();
            Normals();
            Masks(out float matcap, out float rim, out float emission);
            MatcapLite(matcap);
            RimLite(rim);
            Emissions(1, (i, n) => EmissionLite(i, emission));

            if (m.pbr is PbrBlock p) { LostIf(p.highlight > 0f, F.PbrHighlight); LostIf(p.environment > 0f, F.PbrEnvironment); LostIf(!(Live(p.metallic) is ScalarInput v && v.IsConstant && v.Constant <= 0f), F.PbrMetallic); }
            LostIf(m.blinnPhong != null, F.BlinnPhong); LostIf(m.toonSpec != null, F.ToonSpec); LostIf(m.hairSpec != null, F.HairSpec); LostIf(m.height != null, F.Height); LostIf(m.backlight != null, F.Backlight);
            LostIf(m.glitter != null, F.Glitter); LostIf(m.dissolve != null, F.Dissolve); LostIf(m.distanceFade != null, F.DistanceFade); LostIf(m.udim != null, F.Udim);
            LostIf(m.refraction != null, F.Refraction); LostIf(m.gem != null, F.Gem); LostIf(m.fur != null, F.Fur);
        }

        /// <summary>Red, green and blue of one texture. Gives what is left for each of the three where it can't be used.</summary>
        void Masks(out float matcap, out float rim, out float emission)
        {
            var v = new[] { Live(m.matcaps.FirstOrDefault(c => Live(c.map) != null)?.mask), Live(m.rims.FirstOrDefault(r => r.blend != BlendKind.Multiply)?.mask), m.emissions.Count == 1 ? Live(m.emissions[0].mask) : null };
            var left = new[] { 1f, 1f, 1f };
            for (int i = 0; i < 3; i++)
            {
                if (v[i] == null) continue;
                if (v[i].IsConstant) { left[i] = v[i].Constant; v[i] = null; }
                else if (v[i].mode != MaskMode.Weighted)
                {
                    // Only one number is left of the three.
                    var x = v[i]; v[i] = new ScalarInput { tex = x.tex, weights = new Vector4(0.2126729f, 0.7151522f, 0.0721750f, 0f), scale = x.scale, offset = x.offset, clamp01 = x.clamp01, times = x.times };
                    Near(i == 0 ? F.MatcapMask : i == 1 ? F.RimMask : F.EmissionMask, "mask", "_TriMask", "maskGray", 0);
                }
            }
            if (v.Any(x => x != null) && !Channels(new At("_TriMask", LilSlot.Main, v[0] != null ? F.MatcapMask : v[1] != null ? F.RimMask : F.EmissionMask, "mask", 0), v, BakeKinds.Masks))
                for (int i = 0; i < 3; i++) if (v[i] != null) left[i] = Middle(v[i]);
            matcap = left[0]; rim = left[1]; emission = left[2];
        }

        void ShadeLite()
        {
            var b = m.shade; var l = m.lighting;
            if (l.model == LightingModel.Lambert)
            {
                LostIf(l.receiveShadow > 0f, F.LightingReceiveShadow);
                if (!Can(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, Grade.Dropped, F.LightingLambert, null, null); return; }
                t.SetFloat("_UseShadow", 1f); t.SetFloat("_ShadowBorder", 0.75f); t.SetFloat("_ShadowBlur", 0.5f); t.SetFloat("_ShadowEnvStrength", 1f);
                Tint(null);
                Bake(new At("_ShadowColorTex", LilSlot.Main, F.LightingLambert, null), BakeJobs.Solid(ActivePipeline.Current == PipelineMask.Urp ? ColorValue.Gray(0.25f) : ColorValue.Black), BakeKinds.Shadow);
                Near(F.LightingLambert, null, "_UseShadow", "lambert");
                Darken();
                return;
            }
            var steps = l.model != LightingModel.Toon || b == null ? new List<ShadeStep>() : b.ramp != null ? FromRamp(b.ramp) : b.steps.Where(s => s.strength > 0f).ToList();
            if (steps.Count == 0) { if (l.model == LightingModel.Unlit) LostIf(m.occlusion != null, F.Occlusion); else Darken(); return; }

            t.SetFloat("_UseShadow", 1f);
            for (int i = 2; i < steps.Count; i++) Lost(F.ShadeStep1 + i, code: "tooMany");
            if (steps.Count > 2) steps = steps.Take(2).ToList();
            var density = Live(b.strength);
            if (density != null && steps[0].strength != 1f) density = new ScalarInput { tex = density.tex, mode = density.mode, weights = density.weights, scale = density.scale, offset = density.offset, clamp01 = density.clamp01, times = new ScalarInput { scale = steps[0].strength, times = density.times } };
            else if (density == null && steps[0].strength != 1f) density = ScalarInput.Const(steps[0].strength);
            for (int i = 0; i < steps.Count; i++)
            {
                string n = i == 0 ? "_Shadow" : "_Shadow2nd"; var s = steps[i];
                Edge(n + "Border", n + "Blur", s.min, s.max, s.curve, true, F.ShadeStep1 + i, nameof(ShadeStep.min), nameof(ShadeStep.max));
                LiteColor(steps, i, density, b.selfTint, new At(n + "ColorTex", LilSlot.Main, F.ShadeColorMap, nameof(ShadeStep.map), i));
            }
            LostIf(steps.Any(s => s.receiveShadow > 0f), F.LightingReceiveShadow); LostIf(steps.Any(s => Live(s.borderMap) != null || Live(s.blurMap) != null), F.ShadeBorderMap);
            LostIf(b.sdf != null, F.ShadeSdf); LostIf(b.flat != null, F.ShadeStrengthMask, nameof(ToonShadeBlock.flat));
            Tint(b.border);
            t.SetFloat("_ShadowEnvStrength", b.environmentStrength); t.SetFloat("_BackfaceForceShadow", b.backfaceShadow);
            Darken();
        }

        /// <summary>The finished color of a shadow: there is no color property to multiply it by.</summary>
        void LiteColor(List<ShadeStep> steps, int i, ScalarInput density, float selfTint, in At at)
        {
            var s = steps[i]; var map = Live(s.map);
            bool dense = density == null || density.IsConstant && density.Constant == 1f;
            if (map != null && s.source == ShadeSource.Map && s.color.Equals(ColorValue.White) && dense && selfTint == 0f && (i == 0 || s.strength == 1f)) { Picture(at, map, BakeKinds.Shadow, !s.mapAlphaIsWeight); return; }
            var b = m.baseColor;
            var under = new BaseBlock { map = Live(b.map), color = b.color * _tint, opacity = b.opacity, ignoreMapAlpha = b.ignoreMapAlpha, adjust = b.adjust };
            if (!Can(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, Grade.Dropped, at.field, at.member, at.property, at.index); return; }
            if (map != null && !OnSet(at, map) || under.map != null && !OnSet(at, under.map) || density != null && !OnSet(at, density)) { Lost(at.field, at.member, at.index, "uvSet"); return; }
            Bake(at, BakeJobs.ShadeColor(under, steps.Take(i + 1).ToList(), dense ? null : density, selfTint, ShadeSource.Map, uv, Before(LilSlot.Main)), BakeKinds.Shadow);
        }

        void MatcapLite(float left)
        {
            int i = m.matcaps.FindIndex(x => Live(x.map) != null);
            for (int k = 0; k < m.matcaps.Count; k++) if (k != i && Live(m.matcaps[k].map) != null) Lost(F.Matcap, null, k, "tooMany");
            if (i < 0) return;
            var c = m.matcaps[i];
            bool multiply = c.blend == BlendKind.Multiply, plain = c.color.Equals(ColorValue.White) && c.strength * left == 1f && (!c.useMapAlpha || !HasAlpha(c.map)) && c.map.transform.IsIdentity && c.map.slice < 0 && c.blurMip == 0f;
            if (!plain && !Can(BakeKinds.MatCap)) { Off(BakeKinds.MatCap, Grade.Dropped, F.Matcap, null, null, i); return; }
            t.SetFloat("_UseMatCap", 1f); t.SetTexture("_MatCapTex", c.map); Flag("_MatCapMul", multiply);
            if (multiply || c.blend == BlendKind.Add) Kept(F.MatcapBlend, nameof(MatcapBlock.blend), "_MatCapMul", i); else Near(F.MatcapBlend, nameof(MatcapBlock.blend), "_MatCapMul", "blendClose", i);
            if (plain) Kept(F.Matcap, nameof(MatcapBlock.map), "_MatCapTex", i);
            else
            {
                var all = new MatcapBlock { map = c.map, color = c.color, strength = c.strength * left, useMapAlpha = c.useMapAlpha, blurMip = c.blurMip };
                var job = BakeJobs.Matcap(all, multiply ? MatcapBake.Multiplier : MatcapBake.AlphaIntoRgb, true, Matrix4x4.identity);
                // There is nothing next to it that could be brighter than white.
                job.SplitHdr = false;
                Bake(new At("_MatCapTex", LilSlot.Main, F.Matcap, nameof(MatcapBlock.map), i), job, BakeKinds.MatCap, ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue);
            }
            MatcapView(c, i, "_MatCap");
            if (c.order == LightOrder.AfterLighting) Near(F.MatcapAfter, nameof(MatcapBlock.order), "_UseMatCap", "beforeLight", i);
            LostIf(Live(c.customNormal?.map) != null, F.MatcapCustomNormal, null, i); LostIf(c.albedoTint > 0f, F.Matcap, nameof(MatcapBlock.albedoTint), i); LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), i);
        }

        void RimLite(float left)
        {
            int i = m.rims.FindIndex(x => x.blend != BlendKind.Multiply);
            for (int k = 0; k < m.rims.Count; k++) if (k != i) Lost(m.rims[k].blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, k, m.rims[k].blend == BlendKind.Multiply ? "notInTarget" : "tooMany");
            if (i < 0) { if (m.extra.depthRim is DepthRimBlock depth) DepthRimLite(depth); return; }
            LostIf(m.extra.depthRim != null, F.DepthRim);
            var r = m.rims[i];
            t.SetFloat("_UseRim", 1f);
            var color = r.color * (r.strength * left);
            if (Live(r.map) != null) { color *= Average(Live(r.map)); Near(F.Rim, nameof(RimBlock.map), "_RimColor", "average", i); }
            t.SetColor("_RimColor", color, 1f); Kept(F.Rim, nameof(RimBlock.color), "_RimColor", i);
            if (r.blend != BlendKind.Add) Near(F.Rim, nameof(RimBlock.blend), "_RimColor", "blendClose", i);
            RimEdge(r, i, "_RimFresnelPower", "_RimBorder", "_RimBlur", F.Rim, F.RimEdge);
            Number("_RimShadowMask", r.shadowMask, F.Rim, nameof(RimBlock.shadowMask), i);
            LostIf(r.lit < 1f, F.RimUnlit, null, i); LostIf(r.direction != null, F.RimDirection, null, i); LostIf(r.albedoTint > 0f, F.Rim, nameof(RimBlock.albedoTint), i);
        }

        void DepthRimLite(DepthRimBlock r)
        {
            t.SetFloat("_UseRim", 1f); t.SetColor("_RimColor", r.color * r.strength, 1f); t.SetFloat("_RimFresnelPower", 3f); t.SetFloat("_RimBorder", 0.4f); t.SetFloat("_RimBlur", 0.1f);
            Near(F.DepthRim, null, "_UseRim", "depthRimAsRim");
        }

        void EmissionLite(int i, float left)
        {
            var e = m.emissions[i];
            const string n = "_Emission";
            float strength = e.strength * left;
            Blink(e, i, n, ref strength);
            if (e.blend != BlendKind.Add) Near(F.Emission, nameof(EmissionBlock.blend), "_UseEmission", "emissionAdded", i);
            LostIf(e.fluorescence > 0f, F.Emission, nameof(EmissionBlock.fluorescence), i); LostIf(Live(e.colorOverTime) != null, F.Emission, nameof(EmissionBlock.colorOverTime), i);
            if (Blends && !e.fadeWithAlpha) Near(F.Emission, nameof(EmissionBlock.fadeWithAlpha), "_EmissionColor", "fadeTogether", i);
            var map = Live(e.map);
            bool paints = e.albedoTint > 0f || e.useMapAlpha && HasAlpha(map), can = paints && Can(BakeKinds.Emission) && Adds(new EmissionBlock { map = map, albedoTint = e.albedoTint });
            if (can)
            {
                // Its mask and its blinking stay where they are.
                Sum(new List<EmissionBlock> { new EmissionBlock { color = e.color, map = map, useMapAlpha = e.useMapAlpha, strength = strength, albedoTint = e.albedoTint } }, new List<int> { i }, n);
                return;
            }
            t.SetFloat("_UseEmission", 1f);
            var color = e.color * strength;
            if (map != null) Colored(new At("_EmissionMap", LilSlot.RawMotion, F.Emission, nameof(EmissionBlock.map), i, 4), map, BakeKinds.Emission, ref color);
            t.SetColor("_EmissionColor", color, 1f); Kept(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", i);
            LostIf(e.albedoTint > 0f, F.Emission, nameof(EmissionBlock.albedoTint), i);
        }
    }
}
