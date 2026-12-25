using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>What is laid over the surface, and the outline.</summary>
    internal sealed partial class PoiyomiWriter
    {
        // ── Matcaps ──

        /// <summary>Four matcaps. One that covers the lit color needs two: one adds its own color to the light, the next one blackens the surface below it.</summary>
        void Matcaps()
        {
            var all = m.matcaps.Select((c, index) => (c, index)).Where(x => Live(x.c.map) != null && x.c.strength > 0f).ToList();
            foreach (var (_, index) in all.Skip(4)) Lost(F.Matcap, null, index, "tooMany");
            all = all.Take(4).ToList();
            int n = 0, spare = 4 - all.Count;
            foreach (var (c, i) in all)
            {
                bool covers = c.order == LightOrder.AfterLighting && c.blend == BlendKind.Normal;
                if (!covers) { Matcap(n++, c, i, c.color, null); continue; }
                if (spare == 0) { Matcap(n++, c, i, c.color, "Replace"); Near(F.MatcapAfter, nameof(MatcapBlock.order), null, "beforeLight", i); continue; }
                spare--;
                Matcap(n++, c, i, c.color, "AddToLight"); Matcap(n++, c, i, ColorValue.Black, "Replace");
            }
        }

        /// <param name="weight">Which of the amounts it uses; null = the one that goes with its blending.</param>
        void Matcap(int n, MatcapBlock c, int i, ColorValue color, string weight)
        {
            string p = PoiyomiNames.Matcap(n), own = "_Matcap" + n;
            bool after = c.order == LightOrder.AfterLighting;
            if (weight == null)
            {
                var kind = Closest(c.blend, out bool exact);
                weight = kind == BlendKind.Normal ? "Replace" : kind == BlendKind.Multiply ? "Multiply" : kind == BlendKind.Screen ? "Screen" : after ? "AddToLight" : "Add";
                if (!exact) Near(F.MatcapBlend, nameof(MatcapBlock.blend), p + weight, "blendClose", i); else if (after && kind == BlendKind.Screen) Near(F.MatcapAfter, nameof(MatcapBlock.order), p + weight, "beforeLight", i);
                else Kept(F.MatcapBlend, nameof(MatcapBlock.blend), p + weight, i);
            }
            Set(p + "Enable", 1f); Set(p + "Replace", 0f); Set(p + "Intensity", 1f);
            float left = Mask(new At(p + "Mask", F.MatcapMask, nameof(MatcapBlock.mask), i), c.mask, p + "MaskChannel", p + "MaskInvert"), amount = c.strength * left;
            t.SetColor(p + "Color", color * Mathf.Max(amount, 1f), 1f); Kept(F.Matcap, nameof(MatcapBlock.color), p + "Color", i);
            Number(p + weight, Mathf.Min(amount, 1f), F.Matcap, nameof(MatcapBlock.strength), i);
            Set(p + "LightColorMix", after ? c.lit : 0f);
            if (after) Kept(F.MatcapUnlit, nameof(MatcapBlock.lit), p + "LightColorMix", i);
            Set(p + "LightMask", c.shadowMask); Set(p + "BaseColorMix", c.albedoTint); Set(p + "Normal", c.normalStrength);
            if (c.shadowMask > 0f) Kept(F.MatcapMask, nameof(MatcapBlock.shadowMask), p + "LightMask", i);
            LostIf(c.faces != FaceSide.Both, F.Matcap, nameof(MatcapBlock.faces), i);

            // Both ways to look at it correct the edges with the view direction.
            Set(p + "UVMode", c.up == MatcapUp.World ? 1f : 0f);
            if (!c.perspective) Near(F.Matcap, nameof(MatcapBlock.perspective), p + "UVMode", "matcapView", i);
            if (c.uv1Blend != Vector2.zero) { Set(p + "UVToBlend", 1f); t.SetVector(PoiyomiNames.MatcapUv(n) + "BlendUV1", c.uv1Blend); }
            if (c.blurMip > 0f) Number(p + "Smoothness", Mathf.Clamp01(1f - c.blurMip / Mathf.Max(Mathf.Floor(Mathf.Log(Mathf.Max(c.map.texture.width, 2), 2f)), 1f)), F.Matcap, nameof(MatcapBlock.blurMip), i);
            MatcapPicture(p, c, i);
            if (Live(c.customNormal?.map) == null) return;
            Set(own + "CustomNormal", 1f);
            Bump(new At(own + "NormalMap", F.MatcapCustomNormal, nameof(MatcapBlock.customNormal), i), own + "NormalMapScale", c.customNormal, c.customNormal.scale, Live(c.customNormal.mask), false);
        }

        /// <summary>m · border + .5, moved, turned around the middle, then tiling and offset of the texture. A border of .5 is the whole picture.</summary>
        void MatcapPicture(string p, MatcapBlock c, int i)
        {
            var at = new At(p, F.Matcap, nameof(MatcapBlock.map), i);
            var o = c.map.transform; var tiling = o.tiling; var offset = o.offset; var scroll = o.scroll;
            Set(p + "Border", .5f);
            string code = null;
            if (o.rotation != 0f || o.rotationSpeed != 0f)
            {
                if (o.rotationSpeed != 0f || o.order == UvOrder.TileThenRotate && Mathf.Abs(o.tiling.x - o.tiling.y) > 1e-4f) code = "uvMotion";
                // Turned around another point it is the same with one more step to the side.
                var pivot = o.order == UvOrder.RotateThenTile ? o.pivot : new Vector2((o.pivot.x - o.offset.x) / Nonzero(o.tiling.x), (o.pivot.y - o.offset.y) / Nonzero(o.tiling.y));
                Vector2 away = pivot - Vector2.one * .5f;
                if (o.order == UvOrder.TileThenRotate) offset = o.pivot - pivot * tiling;
                offset += (away - Turn(away, o.rotation)) * tiling;
                Set(p + "Rotation", -o.rotation / 180f);
            }
            scroll = Turn(new Vector2(scroll.x / Nonzero(tiling.x), scroll.y / Nonzero(tiling.y)), -o.rotation);
            t.SetVector(p + "Pan", scroll * 20f);
            t.SetTexture(p, c.map); t.SetTiling(p, tiling, offset);
            if (code == null) Kept(at.field, at.member, p, i); else Near(at.field, at.member, p, code, i);
            if (c.map.slice < 0 && (c.useMapAlpha || !AlphaMatters(c.map))) return;
            if (!Can(BakeKinds.MatCap)) { Off(BakeKinds.MatCap, Grade.Approx, at.field, at.member, p, i); return; }
            // Only the picture itself is new, so it stays where it is.
            var bare = c.map.Clone(); bare.transform = new UvTransform();
            string color = p + "Color";
            var request = Bake(at, BakeJobs.Matcap(new MatcapBlock { map = bare, useMapAlpha = c.useMapAlpha }, MatcapBake.Plain, false, Matrix4x4.identity), BakeKinds.MatCap, then: (x, h) =>
            {
                x.SetTiling(p, tiling, offset);
                var k = Rest(h); var now = x.GetColor(color, ColorValue.White, out float alpha);
                x.SetColor(color, now * new ColorValue(k.x, k.y, k.z), alpha);
            });
            request.slot.HasOwnSt = false;
        }

        static float Nonzero(float v) => Mathf.Abs(v) < 1e-5f ? 1e-5f : v;

        // ── Rims ──

        void Rims()
        {
            int n = 0;
            for (int i = 0; i < m.rims.Count; i++)
            {
                var r = m.rims[i];
                if (r.strength <= 0f) continue;
                if (n == 2) { Lost(r.blend == BlendKind.Multiply ? F.RimShade : F.Rim, null, i, "tooMany"); continue; }
                Set(PoiyomiNames.Rim(n, "_EnableRimLighting"), 1f);
                if (r.order == LightOrder.BeforeLighting && r.direction == null && r.lift == 0f) PoiRim(n++, r, i); else LilRim(n++, r, i);
            }
            if (!(m.extra.depthRim is DepthRimBlock d)) return;
            Set("_EnableDepthRimLighting", 1f); t.SetColor("_DepthRimColor", d.color, 1f); Set("_DepthRimBrightness", Mathf.Max(d.strength, 1f));
            if (d.width > 0f) Set("_DepthRimWidth", Mathf.Clamp01(d.width / .1f));
            Set("_DepthRimReplace", 0f); Set("_DepthRimMultiply", 0f); Set("_DepthRimEmission", 0f); if (_ten) Set("_DepthRimScreen", 0f);
            Set("_DepthRimAdd", Mathf.Min(d.strength, 1f));
            Near(F.DepthRim, nameof(DepthRimBlock.color), "_DepthRimColor", "needsDepth");
        }

        /// <summary>The own style: from the edge, where it is 1, to where it ends. It is blended into the base color.</summary>
        void PoiRim(int n, RimBlock r, int i)
        {
            string N(string name) => PoiyomiNames.Rim(n, name);
            Set(N("_RimStyle"), 0f); Set(N("_RimLightingInvert"), 0f);
            // An exponent only moves where it starts and ends.
            float p = 1f / Mathf.Max(r.power, .01f), end = 1f - Mathf.Pow(Mathf.Clamp01(r.min), p), full = 1f - Mathf.Pow(Mathf.Clamp01(r.max), p);
            string code = r.power != 1f ? "rimCurve" : r.curve == (_ten ? EdgeCurve.Linear : EdgeCurve.Smoothstep) ? null : "softCurve";
            Set(N("_RimWidth"), Mathf.Clamp01((end + .05f) / 1.05f)); Set(N("_RimPower"), 1f);
            string soft = N(_ten ? "_RimBlur" : "_RimSharpness");
            Set(soft, _ten ? Mathf.Max(end - full, 0f) : full);
            if (code == null) { Kept(F.RimEdge, nameof(RimBlock.min), N("_RimWidth"), i); Kept(F.RimEdge, nameof(RimBlock.max), soft, i); } else Near(F.RimEdge, nameof(RimBlock.min), N("_RimWidth"), code, i);

            // The alpha of the texture counts here as well.
            bool sees = false; var map = Live(r.map); var mask = WithoutAlpha(Live(r.mask), map, ref sees);
            float left = Mask(new At(N("_RimMask"), F.RimMask, nameof(RimBlock.mask), i), mask, N("_RimMaskChannel"), N("_RimMaskInvert")), strength = r.strength * left;
            t.SetColor(N("_RimLightColor"), r.color, 1f); Kept(F.Rim, nameof(RimBlock.color), N("_RimLightColor"), i);
            Set(N("_RimBrightness"), Mathf.Max(strength, 1f)); Number(N("_RimBlendStrength"), Mathf.Min(strength, 1f), F.Rim, nameof(RimBlock.strength), i); Set(N("_RimStrength"), 0f);
            if (map != null) Picture(new At(N("_RimTex"), F.Rim, nameof(RimBlock.map), i), map, BakeKinds.Masks, !sees);
            int number = System.Array.IndexOf(PoiyomiBlend.Rim, Closest(r.blend, out bool exact));
            Set(N("_RimPoiBlendMode"), number);
            if (exact) Kept(F.Rim, nameof(RimBlock.blend), N("_RimPoiBlendMode"), i); else Near(F.Rim, nameof(RimBlock.blend), N("_RimPoiBlendMode"), "blendClose", i);
            Set(N("_RimBaseColorMix"), r.albedoTint); Set(N("_Is_NormalMapToRimLight"), r.normalStrength);
            if (r.shadowMask > 0f) { Set(N("_RimShadowToggle"), 1f); Set(N("_RimShadowMaskRampType"), 0f); Set(N("_RimShadowMaskStrength"), r.shadowMask); }
            LostIf(r.faces != FaceSide.Both, F.Rim, nameof(RimBlock.faces), i);
        }

        /// <summary>The style of lilToon, with the same names and the same math. It is laid over the lit color.</summary>
        void LilRim(int n, RimBlock r, int i)
        {
            string N(string name) => PoiyomiNames.Rim(n, name);
            var field = r.blend == BlendKind.Multiply ? F.RimShade : F.Rim;
            Set(N("_RimStyle"), 2f);
            if (r.order == LightOrder.BeforeLighting) Near(field, nameof(RimBlock.order), N("_RimStyle"), "afterLight", i);

            float left;
            var at = new At(N("_RimColorTex"), F.RimMask, nameof(RimBlock.mask), i);
            if (Live(r.map) == null && Live(r.mask) != null && !Live(r.mask).IsConstant) { Set(N("_RimMaskOnlyMask"), 1f); left = Mask(at, r.mask); }
            else { Set(N("_RimMaskOnlyMask"), 0f); left = Tinted(new At(N("_RimColorTex"), F.Rim, nameof(RimBlock.map), i), r.map, r.mask); }
            float strength = r.strength * left;
            t.SetColor(N("_RimColor"), r.blend == BlendKind.Add ? r.color * Mathf.Max(strength, 1f) : r.color, Mathf.Min(strength, 1f)); Kept(field, nameof(RimBlock.color), N("_RimColor"), i);

            float min = r.min, max = r.max; string code = null;
            if (r.curve == EdgeCurve.Smoothstep && max > min) { float c = .5f * (min + max), half = .5f * (max - min) / SmoothWidth; min = c - half; max = c + half; code = "softCurve"; }
            if (min < -1e-4f || max > 1.0001f) { min = Mathf.Clamp01(min); max = Mathf.Clamp01(max); code = "clamped"; }
            Set(N("_RimBorder"), .5f * (min + max)); Set(N("_RimBlur"), max - min);
            if (code == null) { Kept(F.RimEdge, nameof(RimBlock.min), N("_RimBorder"), i); Kept(F.RimEdge, nameof(RimBlock.max), N("_RimBlur"), i); } else Near(F.RimEdge, nameof(RimBlock.min), N("_RimBorder"), code, i);

            float power = Mathf.Max(r.power, .01f);
            if (r.lift > 0f)
            {
                // pow(1 − N·V + lift, p) has no place for lift; the exponent that is half as bright at the same angle.
                float x = Mathf.Pow(.5f, 1f / power) - r.lift;
                power = x > .01f && x < .99f ? Mathf.Log(.5f) / Mathf.Log(x) : .15f;
                Near(field, nameof(RimBlock.lift), N("_RimFresnelPower"), "rimLift", i);
            }
            Number(N("_RimFresnelPower"), power, field, nameof(RimBlock.power), i);
            var kind = Closest(r.blend, out bool exact);
            Set(N("_RimBlendMode"), PoiyomiBlend.LilNumber(kind));
            if (exact) Kept(field, nameof(RimBlock.blend), N("_RimBlendMode"), i); else Near(field, nameof(RimBlock.blend), N("_RimBlendMode"), "blendClose", i);
            Number(N("_RimEnableLighting"), r.lit, F.RimUnlit, nameof(RimBlock.lit), i);
            Number(N("_RimShadowMask"), r.shadowMask, field, nameof(RimBlock.shadowMask), i); Number(N("_RimMainStrength"), r.albedoTint, field, nameof(RimBlock.albedoTint), i);
            Set(N("_RimNormalStrength"), r.normalStrength); Flag(N("_RimBackfaceMask"), r.faces == FaceSide.Front);
            LostIf(r.faces == FaceSide.Back, field, nameof(RimBlock.faces), i);

            var d = r.direction;
            Set(N("_RimDirStrength"), d?.strength ?? 0f);
            if (d == null) return;
            Set(N("_RimDirRange"), d.range); Set(N("_RimIndirRange"), d.indirectRange); t.SetColor(N("_RimIndirColor"), d.indirectColor, d.indirectStrength);
            Set(N("_RimIndirBorder"), .5f * (d.indirectMin + d.indirectMax)); Set(N("_RimIndirBlur"), d.indirectMax - d.indirectMin);
            Kept(F.RimDirection, nameof(RimDirectionBlock.strength), N("_RimDirStrength"), i); Kept(F.RimDirection, nameof(RimDirectionBlock.range), N("_RimDirRange"), i); Kept(F.RimDirection, nameof(RimDirectionBlock.indirectColor), N("_RimIndirColor"), i);
        }

        // ── Emission ──

        void Emissions()
        {
            var list = new List<(EmissionBlock e, int index)>();
            for (int i = 0; i < m.emissions.Count; i++)
            {
                // It can be added or take the place of what is there, nothing else.
                if (m.emissions[i].blend == BlendKind.Multiply || m.emissions[i].blend == BlendKind.Darken || m.emissions[i].blend == BlendKind.Subtract) Lost(F.Emission, nameof(EmissionBlock.blend), i, "blendClose"); else list.Add((m.emissions[i], i));
            }
            if (list.Count > 4) Together(list);
            int n = 0, spare = 4 - list.Count;
            foreach (var (e, i) in list)
            {
                // Tinted is on or off; half of it is two emissions, one of each.
                if (e.albedoTint > 0f && e.albedoTint < 1f && spare > 0) { spare--; Emission(n++, e, i, 1f - e.albedoTint, 0f); Emission(n++, e, i, e.albedoTint, 1f); }
                else Emission(n++, e, i, 1f, e.albedoTint);
            }
        }

        /// <summary>The texture and the mask of an emission that gives no light now, or neither when one of them can't go there as it is. The rest is WriteDarkEmission's.</summary>
        public void DarkTextures(EmissionBlock e)
        {
            var map = Live(e.map); bool exact = true;
            var own = map == null ? null : Own(map, out exact, out _);
            if (map != null && (!exact || map.slice >= 0 || map.uv == UvSource.Other) || !DarkReader.SameAlpha(e, true)) return;
            if (DarkReader.IsMasked(e))
            {
                float left = Mask(new At("_EmissionMask", F.EmissionMask, nameof(EmissionBlock.mask), 0), e.mask, "_EmissionMaskChannel", "_EmissionMaskInvert");
                if (Mathf.Abs(left - 1f) > 1e-4f || _result.report.Any(r => r.grade != Grade.Exact)) { t.SetTexture("_EmissionMask", null); return; }
            }
            if (map != null) Put(new At("_EmissionMap", F.Emission, nameof(EmissionBlock.map), 0), map, own);
        }

        /// <summary>More than four: the last ones become one texture.</summary>
        void Together(List<(EmissionBlock e, int index)> list)
        {
            var rest = list.Skip(3).ToList();
            var like = rest.Select(x => Live(x.e.map) ?? First(Live(x.e.mask))).FirstOrDefault(x => x != null);
            bool Plain(EmissionBlock e) => e.blend == BlendKind.Add && e.blink == null && e.colorOverTime == null && e.fluorescence == 0f && (Live(e.map) == null || e.map.uv == like.uv && !e.map.transform.HasMotion) && OnSet(Live(e.mask), like.uv)
                && (e.albedoTint == 0f || Live(m.baseColor.map) == null || m.baseColor.map.uv == like.uv);
            if (like == null || !Can(BakeKinds.Emission) || !rest.All(x => Plain(x.e)))
            {
                foreach (var (_, i) in list.Skip(4)) Lost(F.Emission, null, i, "tooMany");
                list.RemoveRange(4, list.Count - 4);
                return;
            }
            list.RemoveRange(3, rest.Count);
            _emissionTogether = rest.Select(x => x.e).ToList();
            foreach (var (_, i) in rest) Add(Grade.Baked, F.Emission, null, "_EmissionMap3", "emissionMerged", i);
            list.Add((new EmissionBlock { map = like, color = ColorValue.White, useMapAlpha = true }, rest[0].index));
        }

        List<EmissionBlock> _emissionTogether;

        void Emission(int n, EmissionBlock e, int i, float part, float tinted)
        {
            string s = PoiyomiNames.Suffix(n), color = "_EmissionColor" + s;
            Set("_EnableEmission" + s, 1f);
            var at = new At("_EmissionMap" + s, F.Emission, nameof(EmissionBlock.map), i);
            if (n == 3 && _emissionTogether != null)
            {
                // Black until it is there.
                t.SetColor(color, ColorValue.Black, 1f); Set("_EmissionStrength" + s, 1f); Lay(at, e.map.uv, new UvTransform());
                Glow(at, BakeJobs.EmissionStack(_emissionTogether, m.baseColor, m.mainUv, Before(e.map.uv)), color);
                return;
            }
            var mask = Live(e.mask); float left = 1f, strength = e.strength * part;
            bool colored = mask != null && mask.mode != MaskMode.Weighted;
            var map = Live(e.map);
            bool paints = colored || map != null && (map.slice >= 0 || !e.useMapAlpha && AlphaMatters(map));
            if (paints && Can(BakeKinds.Emission) && (map == null || OnSet(mask, map.uv)))
            {
                var like = map ?? First(mask);
                t.SetColor(color, map == null ? e.color * Middle(mask) : e.color, 1f);
                if (map != null && map.slice < 0) Put(at, map, Own(map, out _, out _)); else Lay(at, like.uv, new UvTransform());
                Add(Grade.Baked, at.field, at.member, at.property, null, i);
                Glow(at, BakeJobs.EmissionStack(new[] { new EmissionBlock { color = e.color, map = map, useMapAlpha = e.useMapAlpha, mask = mask } }, null, m.mainUv, Before(like.uv)), color);
            }
            else
            {
                if (map != null) Picture(at, map, BakeKinds.Emission);
                left = colored ? Middle(mask) : Mask(new At("_EmissionMask" + s, F.EmissionMask, nameof(EmissionBlock.mask), i), mask, "_EmissionMask" + s + "Channel", "_EmissionMaskInvert" + s);
                if (colored) Off(BakeKinds.Emission, Grade.Approx, F.EmissionMask, nameof(EmissionBlock.mask), "_EmissionStrength" + s, i);
                strength *= left;
                // Up to 20 here, the rest goes into the color.
                t.SetColor(color, e.color * Mathf.Max(strength / 20f, 1f), 1f);
                if (map != null && map.uv != UvSource.Uv0) Kept(F.EmissionOwnUv, null, at.property + "UV", i);
            }
            Number("_EmissionStrength" + s, Mathf.Min(strength, 20f), F.Emission, nameof(EmissionBlock.strength), i);
            Kept(F.Emission, nameof(EmissionBlock.color), color, i);
            Set("_EmissionBaseColorAsMap" + s, tinted); Set("_EmissionFluorescence" + s, e.fluorescence);
            if (e.blend == BlendKind.Normal) { Set("_EmissionReplace" + n, 1f); Kept(F.Emission, nameof(EmissionBlock.blend), "_EmissionReplace" + n, i); }
            else if (e.blend != BlendKind.Add) Near(F.Emission, nameof(EmissionBlock.blend), null, "blendClose", i);
            LostIf(Live(e.colorOverTime) != null, F.Emission, nameof(EmissionBlock.colorOverTime), i);
            if (e.blink is BlinkBlock b) Blink(b, s, i);
        }

        void Glow(in At at, BakeJob job, string color) => Bake(at, job, BakeKinds.Emission, Rgb, (x, h) => { var k = Rest(h); x.SetColor(color, new ColorValue(k.x, k.y, k.z), 1f); });

        /// <summary>sin((time + offset) · velocity).</summary>
        void Blink(BlinkBlock b, string s, int i)
        {
            // Standing still it has one value.
            if (b.frequency == 0f)
            {
                float now = b.wave == BlinkWave.Square ? (Mathf.Sin(2f * Mathf.PI * b.phase) > 0f ? b.max : b.min) : Mathf.Lerp(b.min, b.max, Mathf.Sin(2f * Mathf.PI * b.phase) * .5f + .5f);
                Set("_EmissionStrength" + s, t.GetFloat("_EmissionStrength" + s, 1f) * now);
                return;
            }
            Set("_EmissionBlinkingEnabled" + s, 1f); Set("_EmissiveBlink_Min" + s, b.min); Set("_EmissiveBlink_Max" + s, b.max);
            Set("_EmissiveBlink_Velocity" + s, 2f * Mathf.PI * b.frequency); Set("_EmissionBlinkingOffset" + s, b.phase / b.frequency);
            bool square = b.wave == BlinkWave.Square;
            if (_ten) { Flag("_EmissiveBlink_Mode" + s, square); if (square) Set("_EmissiveBlink_Duty" + s, .5f); }
            if (square && !_ten) Near(F.EmissionBlink, nameof(BlinkBlock.wave), "_EmissiveBlink_Velocity" + s, "blinkSoft", i); else Kept(F.EmissionBlink, nameof(BlinkBlock.frequency), "_EmissiveBlink_Velocity" + s, i);
        }

        // ── Outline ──

        void Outline()
        {
            var o = m.outline;
            if (o == null || o.width <= 0f) return;
            Set("_EnableOutlines", 1f);
            float width = o.width;
            bool screen = o.space == OutlineSpace.Screen;
            if (screen)
            {
                // Up to 10 m it gets wider with the distance. A share of the height of the screen is that many meters at a field of view of 60 degrees.
                width *= 10f * 2f * Mathf.Tan(30f * Mathf.Deg2Rad);
                Set("_OutlineFixedSize", 1f); Set("_OutlineFixWidth", 1f); Set("_OutlinesMaxDistance", 10f);
                Near(F.OutlineScreen, nameof(OutlineBlock.space), "_OutlineFixedSize", "outlineScreen");
            }
            else
            {
                Flag("_OutlineFixedSize", o.nearFade > 0f); Set("_OutlineFixWidth", o.nearFade); Set("_OutlinesMaxDistance", o.nearFadeDistance);
                if (o.nearFade > 0f) Kept(F.Outline, nameof(OutlineBlock.nearFade), "_OutlineFixWidth");
            }
            Set("_OutlineSpace", o.space == OutlineSpace.Object ? 0f : 1f); if (!screen) Kept(F.Outline, nameof(OutlineBlock.space), "_OutlineSpace");
            width *= Mask(new At("_OutlineMask", F.OutlineMask, nameof(OutlineBlock.mask)), o.mask, "_OutlineMaskChannel");
            Number("_LineWidth", width * 100f, F.Outline, nameof(OutlineBlock.width));
            Set("_OutlineVertexColorMask", (float)o.vertexWidth); Flag("_OutlineUseVertexColorNormals", o.vertexNormal);
            if (o.vertexWidth != VertexChannel.None) { Set("_OutlineVertexColorMaskStrength", 1f); Kept(F.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_OutlineVertexColorMask"); }
            if (o.vertexNormal) Kept(F.OutlineVertexColor, nameof(OutlineBlock.vertexNormal), "_OutlineUseVertexColorNormals");
            t.SetColor("_LineColor", o.color, 1f); Kept(F.Outline, nameof(OutlineBlock.color), "_LineColor");
            Number("_OutlineTintMix", o.albedoTint, F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint)); Switch("_OutlineLit", o.lit, F.OutlineUnlit, nameof(OutlineBlock.lit));
            Flag("_OutlineClipAtZeroWidth", o.hideZeroWidth);
            if (o.depthOffset != 0f) { Set("_Offset_Z", o.depthOffset / .002f); Near(F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_Offset_Z", "depthUnit"); }
            if (Live(o.map) != null || o.adjust != null) OutlineMap(o);
            if ((o.stencil ?? m.surface.stencil) is YanK.MaterialConverter.StencilBlock s) Stencil("_OutlineStencil", s);

            var h = o.highlight;
            if (h == null) return;
            if (!_ten) { Lost(F.Outline, nameof(OutlineBlock.highlight)); return; }
            Set("_OutlineHighlightEnabled", 1f); t.SetColor("_OutlineHighlightColor", h.color, h.strength); Set("_OutlineHighlightBorder", .5f * (h.min + h.max)); Set("_OutlineHighlightBlur", h.max - h.min);
            Flag("_OutlineHighlightApplyTex", h.multiplyMap); Flag("_OutlineHighlightReceiveShadow", h.receiveShadow);
            Kept(F.Outline, nameof(OutlineBlock.highlight), "_OutlineHighlightColor");
        }

        void OutlineMap(OutlineBlock o)
        {
            var at = new At("_OutlineTexture", F.OutlineMap, nameof(OutlineBlock.map));
            var adjust = o.adjust != null && o.adjust.ops.Count > 0 ? o.adjust : null;
            // The old way to adjust it is the one of lilToon.
            if (adjust != null && adjust.mask == null && adjust.TryGetHsvg(out float hue, out float saturation, out float value, out float gamma))
            {
                Set("_OutlineHueShift", 1f); if (_ten) Set("_OutlineSaturationMethod", 0f);
                Set("_OutlineHue", Mathf.Repeat(hue, 1f)); Set("_OutlineSaturation", saturation); Set("_OutlineValue", value); Set("_OutlineGamma", gamma);
                Kept(F.OutlineMap, nameof(OutlineBlock.adjust), "_OutlineHueShift"); adjust = null;
            }
            else if (adjust != null && !Can(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, Grade.Dropped, F.OutlineMap, nameof(OutlineBlock.adjust), null); adjust = null; }
            if (Live(o.map) != null) Picture(at, o.map, BakeKinds.MainColor, false, adjust); else if (adjust != null) Near(F.OutlineMap, nameof(OutlineBlock.adjust), null, "average");
        }

        // ── Other effects ──

        void Effects()
        {
            if (m.backlight != null) Backlight(m.backlight);
            if (m.glitter != null) Glitter(m.glitter);
            if (m.dissolve != null) Dissolve(m.dissolve);
            if (m.distanceFade != null) DistanceFade(m.distanceFade);
            if (m.refraction != null) { if (_grab) Refraction(m.refraction); else LostIf(m.gem == null, F.Refraction); }
            // Both are on in a new material.
            else if (_grab) { Set("_EnableGrabpass", 0f); Set("_RefractionEnabled", 0f); }
            LostIf(m.gem != null, F.Gem);
            if (m.fur != null) { if (_fur) Fur(m.fur); else Lost(F.Fur); }
            if (m.udim != null) Udim(m.udim);
            if (m.extra.lightVolumes != null) Flag("_LightingEnableLightVolumes", m.extra.lightVolumes == true);
            if (m.extra.ltcgi == true) Set("_LTCGIEnabled", 1f);
        }

        void Backlight(BacklightBlock b)
        {
            Set("_BacklightEnabled", 1f);
            float strength = b.strength;
            if (Live(b.map) != null) Picture(new At("_BacklightColorTex", F.Backlight, nameof(BacklightBlock.map)), b.map, BakeKinds.Masks, true);
            // Before 10.0 the alpha does nothing.
            t.SetColor("_BacklightColor", _ten ? b.color * Mathf.Max(strength, 1f) : b.color * strength, _ten ? Mathf.Min(strength, 1f) : 1f); Kept(F.Backlight, nameof(BacklightBlock.color), "_BacklightColor");
            Number("_BacklightBorder", .5f * (b.min + b.max), F.Backlight, nameof(BacklightBlock.min)); Number("_BacklightBlur", b.max - b.min, F.Backlight, nameof(BacklightBlock.max));
            Number("_BacklightDirectivity", b.directivity, F.Backlight, nameof(BacklightBlock.directivity)); Set("_BacklightViewStrength", b.viewStrength); Set("_BacklightNormalStrength", b.normalStrength); Set("_BacklightMainStrength", b.albedoTint);
            Flag("_BacklightReceiveShadow", b.receiveShadow); Flag("_BacklightBackfaceMask", b.faces == FaceSide.Front);
        }

        void Glitter(GlitterBlock g)
        {
            Set("_GlitterEnable", 1f); Set("_GlitterUV", SetNumber(g.uv));
            t.SetColor("_GlitterColor", g.color * Mathf.Max(g.strength / 40f, 1f), 1f);
            Set("_GlitterFrequency", g.density.x);
            float strength = Mathf.Min(g.strength, 40f);
            // Mode 1 of 10.0 is the glitter of lilToon. 9.3 has another one under that number.
            if (_ten) { Set("_GlitterMode", 1f); Set("_GlitterSize", g.size * g.size); Set("_GlitterLinearBrightness", strength); Set("_GlitterLinearContrast", g.contrast); Set("_GlitterLinearSpeed", g.blinkSpeed); }
            else { Set("_GlitterMode", 0f); Set("_GlitterSize", Mathf.Clamp01(g.size)); Set("_GlitterBrightness", strength); Set("_GlitterContrast", Mathf.Clamp(g.contrast * 6f, 1f, 1000f)); Set("_GlitterSpeed", g.blinkSpeed * 40f); }
            Flag("_GlitterRandomColors", g.colorRandomness >= .5f); Set("_GlitterScaleWithLighting", g.lit); Set("_GlitterHideInShadow", g.shadowMask); Set("_GlitterUseSurfaceColor", g.albedoTint);
            if (Live(g.map) != null) Picture(new At("_GlitterColorMap", F.Glitter, nameof(GlitterBlock.map)), g.map, BakeKinds.Masks);
            Near(F.Glitter, nameof(GlitterBlock.color), "_GlitterColor", "glitterClose");
        }

        void Dissolve(DissolveBlock d)
        {
            var at = new At("_DissolveNoiseTexture", F.Dissolve, nameof(DissolveBlock.map));
            float left = Mask(at, d.map, invert: "_DissolveInvertNoise");
            // Without its noise all of it would go at once.
            if (!Filled(at.property)) { Lost(F.Dissolve, nameof(DissolveBlock.map)); return; }
            Set("_EnableDissolve", 1f); Set("_DissolveType", 1f); Number("_DissolveAlpha", Mathf.Clamp01(d.amount / Mathf.Max(left, .01f)), F.Dissolve, nameof(DissolveBlock.amount));
            // The alpha of what it turns into: nothing.
            t.SetColor("_DissolveTextureColor", ColorValue.White, 0f);
            bool edge = d.edgeWidth > 0f && !d.edgeColor.IsBlack; float bright = Mathf.Max(d.edgeColor.Max, 1f);
            if (_ten) Flag("_DissolveEdgeEnabled", edge);
            Set("_DissolveEdgeWidth", edge ? d.edgeWidth : 0f); t.SetColor("_DissolveEdgeColor", d.edgeColor * (1f / bright), 1f); Set("_DissolveEdgeEmission", edge ? bright : 0f);
            if (edge) Near(F.Dissolve, nameof(DissolveBlock.edgeColor), "_DissolveEdgeColor", "dissolveEdge");
        }

        /// <summary>The color is multiplied by one of two, depending on the distance. Fading to black is the same.</summary>
        void DistanceFade(DistanceFadeBlock d)
        {
            bool near = d.start > d.end; float from = Mathf.Min(d.start, d.end), to = Mathf.Max(d.start, d.end);
            var tint = ColorValue.Lerp(ColorValue.White, d.color, d.strength);
            if (!tint.Equals(ColorValue.White))
            {
                Set("_FXProximityColor", 1f); Set("_FXProximityColorMinDistance", from); Set("_FXProximityColorMaxDistance", to);
                t.SetColor("_FXProximityColorMinColor", near ? tint : ColorValue.White, 1f); t.SetColor("_FXProximityColorMaxColor", near ? ColorValue.White : tint, 1f);
                string name = near ? "_FXProximityColorMinColor" : "_FXProximityColorMaxColor";
                if (d.color.IsBlack) Kept(F.DistanceFade, nameof(DistanceFadeBlock.color), name); else Near(F.DistanceFade, nameof(DistanceFadeBlock.color), name, "distanceTint");
            }
            if (d.alphaAtEnd >= 1f || !SeesAlpha) return;
            float gone = Mathf.Lerp(1f, d.alphaAtEnd, d.strength);
            Set("_AlphaDistanceFade", 1f); Set("_AlphaDistanceFadeType", 1f); Set("_AlphaDistanceFadeMin", from); Set("_AlphaDistanceFadeMax", to);
            Set("_AlphaDistanceFadeMinAlpha", near ? gone : 1f); Set("_AlphaDistanceFadeMaxAlpha", near ? 1f : gone);
            Near(F.DistanceFade, nameof(DistanceFadeBlock.alphaAtEnd), "_AlphaDistanceFade", "softCurve");
        }

        /// <summary>(ior − 1) · (1 − N·V) · pow(1 − N·V, power) · normal.</summary>
        void Refraction(RefractionBlock r)
        {
            Set("_EnableGrabpass", 1f); Set("_RefractionEnabled", 1f); Set("_RefractionIndex", 1f + r.strength); Set("_RefractionFresnelPower", Mathf.Max(r.fresnelPower - 1f, 0f));
            t.SetColor("_GrabpassColor", r.color, 1f); Flag("_EnableBlur", r.blur > 0f); Set("_GrabBlurDistance", r.blur);
            Near(F.Refraction, nameof(RefractionBlock.strength), "_RefractionIndex", "refractionClose"); Kept(F.Refraction, nameof(RefractionBlock.color), "_GrabpassColor");
        }

        void Fur(FurBlock f)
        {
            var d = f.direction.sqrMagnitude > 0f ? f.direction.normalized : Vector3.forward;
            // The shader adds .001 to z.
            t.SetVector("_FurVector", new Vector4(d.x, d.y, d.z - .001f, f.length)); Kept(F.Fur, nameof(FurBlock.length), "_FurVector");
            Set("_FurVectorScale", f.directionStrength);
            if (Live(f.directionMap) != null) Place(new At("_FurVectorTex", F.Fur, nameof(FurBlock.directionMap)), f.directionMap, true, BakeKinds.Normal, outUv => BakeJobs.Normal(new NormalBlock { first = new NormalLayer { map = f.directionMap } }, m.mainUv, outUv));
            var place = new At("_FurMask", F.Fur, nameof(FurBlock.mask)); ScalarInput length = Live(f.lengthMask), mask = Live(f.mask);
            if (!_ten) { Mask(new At("_FurLengthMask", F.Fur, nameof(FurBlock.lengthMask)), length); Mask(place, mask); }
            else
            {
                // One texture for both, and 4 is white.
                var first = First(length) ?? First(mask);
                int Own(ScalarInput v) => v == null ? 4 : ChannelOf(v);
                if (first != null && Fits(first) && Own(length) >= 0 && Own(mask) >= 0 && (length == null || mask == null || Same(length.tex, mask.tex)))
                {
                    Put(place, first, this.Own(first, out _, out _)); Kept(place.field, place.member, place.property);
                    Set("_FurLengthChannel", Own(length)); Set("_FurAlphaChannel", Own(mask));
                }
                else if (first != null && Packed(place, new[] { length, mask, null, null }, count: 2)) { Set("_FurLengthChannel", 0f); Set("_FurAlphaChannel", 1f); }
            }
            Mask(new At("_FurNoiseMask", F.Fur, nameof(FurBlock.noise)), f.noise);
            Set("_FurGravity", f.gravity); Set("_FurRandomize", f.randomize); Set("_FurAO", f.occlusion); Set("_FurLayerNum", Mathf.Clamp(f.density, 1, 3));
            Near(F.Fur, nameof(FurBlock.density), "_FurLayerNum", "furClose");
        }

        void Udim(UdimDiscardBlock u)
        {
            Set("_EnableUDIMDiscardOptions", 1f); Set("_UDIMDiscardUV", Mathf.Min((int)u.uv, 3)); Flag("_UDIMDiscardMode", u.perPixel);
            for (int row = 0; row < 4; row++) for (int column = 0; column < 4; column++) Flag("_UDIMDiscardRow" + row + "_" + column, u.hidden[row * 4 + column]);
            Kept(F.Udim, nameof(UdimDiscardBlock.hidden), "_EnableUDIMDiscardOptions");
        }
    }
}
