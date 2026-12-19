using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>Light, shadows, PBR and highlights.</summary>
    internal sealed partial class PoiyomiWriter
    {
        /// <summary>How much wider a smoothstep has to be than a straight edge that looks the same (q3 §2.1).</summary>
        const float SmoothWidth = 1.266f;

        // ── Light ──

        void Lighting()
        {
            var l = m.lighting;
            if (l.model == LightingModel.Unlit)
            {
                Flag("_ShadingEnabled", false); Flag("_LightingAdditiveEnable", false);
                Kept(F.LightingUnlit, nameof(LightingBlock.unlit), "_ShadingEnabled");
                return;
            }
            bool lambert = l.model == LightingModel.Lambert, safe = _options.avatarSafeLight && l.min == null && l.max == null;
            Limits(l, safe);

            // 3 = the ambient light counts with its strongest side, like lilToon. 1 = as in Unity's shaders, by the normal. 0 = something between the two.
            float flat = l.indirectFlatten;
            int colors = flat >= 1f ? 3 : flat <= 0f ? 1 : 0;
            Set("_LightingColorMode", colors);
            if (colors == 0) Number("_LightingIndirectUsesNormals", 1f - flat, F.LightingFlat, nameof(LightingBlock.indirectFlatten));
            Set("_LightingDirectionMode", colors == 3 ? 4f : 0f);
            Direction(l.direction);
            if (l.monochrome > 0f) { Set("_LightingMonochromatic", l.monochrome); Near(F.LightingMonochrome, nameof(LightingBlock.monochrome), "_LightingMonochromatic", "grayFormula"); }
            Switch("_LightingVertexLightingEnabled", safe ? 0f : l.vertexLights, F.None, nameof(LightingBlock.vertexLights));

            // The brightest additional light instead of the sum of them is the habit of toon shaders, against avatars that get too bright.
            bool maxed = l.additiveMax || _options.avatarSafeLight;
            Set("_AddBlendOp", maxed ? (float)BlendOp.Max : (float)BlendOp.Add);
            if (maxed && !l.additiveMax && !_urp) Warn("lightsMax", "_AddBlendOp");
            Set("_LightingMapMode", 3f);
            if (lambert)
            {
                Set("_LightingMode", 6f); Set("_LightingAdditiveType", 0f); t.SetColor("_LightingShadowColor", ColorValue.White, 1f);
                Kept(F.LightingLambert, nameof(LightingBlock.model), "_LightingMode");
            }
            if (l.model == LightingModel.Toon && Shade()) return;
            if (!lambert) { Set("_LightingMode", 5f); Kept(F.LightingFlat, nameof(LightingBlock.model), "_LightingMode"); }
            Set("_LightingCastedShadows", l.receiveShadow);
            if (l.receiveShadow > 0f) Kept(F.LightingReceiveShadow, nameof(LightingBlock.receiveShadow), "_LightingCastedShadows");
        }

        void Limits(LightingBlock l, bool safe)
        {
            float low = l.min ?? (safe ? .05f : 0f), x = l.unlit; float? high = l.max ?? (safe ? 1f : (float?)null);
            if (x > 0f)
            {
                // With the light between narrower limits less of it is left.
                low = Mathf.Lerp(low, 1f, x); if (high != null) high = Mathf.Lerp(high.Value, 1f, x);
                Near(F.LightingUnlit, nameof(LightingBlock.unlit), "_LightingMinLightBrightness", "partUnlit");
            }
            Set("_LightingMinLightBrightness", low);
            Flag("_LightingCapEnabled", high != null); Flag("_LightingAdditiveLimited", high != null);
            if (high != null) { Set("_LightingCap", high.Value); Set("_LightingAdditiveLimit", high.Value); }
            // What is missing to the lower limit is also added to the ambient light, so darkness gets a little brighter (v1 §7.4).
            if (l.min > 0f) Near(F.LightingMinMax, nameof(LightingBlock.min), "_LightingMinLightBrightness", "minLight"); else if (l.min != null) Kept(F.LightingMinMax, nameof(LightingBlock.min), "_LightingMinLightBrightness");
            if (l.max != null) Kept(F.LightingMinMax, nameof(LightingBlock.max), "_LightingCap");
        }

        void Direction(LightDirectionBlock d)
        {
            if (d == null) return;
            // Added to the direction of the light, only a long one decides where it comes from.
            if (!d.replace && d.direction.magnitude < 5f) { Lost(F.LightingDirection); return; }
            var v = d.direction.normalized;
            Set("_LightingDirectionMode", d.objectSpace ? 1f : 2f); t.SetVector("_LightngForcedDirection", new Vector4(v.x, v.y, v.z, 0f));   // spelled like this in the shader
            if (d.replace) Kept(F.LightingDirection, nameof(LightDirectionBlock.direction), "_LightngForcedDirection"); else Near(F.LightingDirection, nameof(LightDirectionBlock.direction), "_LightngForcedDirection", "clamped");
        }

        // ── Toon shadows ──

        SdfShadeBlock _face;                                       // the texture that decides the shadow of a face, if there is one

        /// <summary>False = nothing gets dark.</summary>
        bool Shade()
        {
            var b = m.shade;
            if (b == null) return false;
            Set("_LightingIgnoreAmbientColor", 1f);
            LostIf(b.backfaceShadow > 0f, F.ShadeStep1, nameof(ToonShadeBlock.backfaceShadow));
            var steps = b.steps.Where(s => s.strength > 0f).Take(3).ToList();
            if (b.ramp != null && !Ramp(b, out steps)) return true;
            if (b.receiveMode != ShadowReceiveMode.BeforeBorder && steps.Any(s => s.receiveShadow > 0f)) Near(F.LightingReceiveShadow, nameof(ToonShadeBlock.receiveMode), null, "shadowReceive");
            _face = Live(b.sdf?.map) == null ? null : b.sdf;
            if (_face != null && _face.layout == SdfLayout.Mirrored) { if (FaceShadow(b, steps)) return true; _face = null; }
            if (steps.Count == 0) return false;
            if (FitsShadeMap(b, steps)) ShadeMap(b, steps); else Multilayer(b, steps);
            return true;
        }

        /// <summary>The strength of the whole shadow.</summary>
        /// <param name="layered">Multilayer has a mask of its own, which only reads red.</param>
        void Density(ToonShadeBlock b, float times, bool layered)
        {
            var v = Live(b.strength);
            Split(v, out var raw, out float k, out float o);
            float left = raw == null ? o : 1f;
            if (raw != null)
            {
                var own = new At("_ShadowStrengthMask", F.ShadeStrengthMask, nameof(ToonShadeBlock.strength)); var all = new At("_LightingShadowMasks", F.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
                int c = ChannelOf(raw);
                if (layered && b.flat == null && (c <= 0 || Mathf.Abs(k + o - 1f) > 1e-4f)) left = Mask(own, v);
                else if (Shares(all, "_LightingShadowMaskStrength", v, raw, k, o, BakeKinds.Masks)) Kept(all.field, all.member, all.property); else left = Middle(v);
            }
            Set("_ShadowStrength", left * times);
            if (left * times != 1f) Kept(F.ShadeStep1, nameof(ToonShadeBlock.strength), "_ShadowStrength");
        }

        void Edge(ShadeStep s, bool straight, int i, string border, string blur)
        {
            float min = s.min, max = s.max; string code = null;
            if (straight && s.curve == EdgeCurve.Smoothstep && max > min) { float c = .5f * (min + max), half = .5f * (max - min) / SmoothWidth; min = c - half; max = c + half; code = "softCurve"; }
            if (min < -1e-4f || max > 1.0001f) { code = "clamped"; min = Mathf.Clamp01(min); max = Mathf.Clamp01(max); }
            Set(border, .5f * (min + max)); Set(blur, max - min);
            if (code == null) { Kept(F.ShadeStep1 + i, nameof(ShadeStep.min), border, i); Kept(F.ShadeStep1 + i, nameof(ShadeStep.max), blur, i); } else Near(F.ShadeStep1 + i, nameof(ShadeStep.min), border, code, i);
        }

        void Multilayer(ToonShadeBlock b, List<ShadeStep> steps)
        {
            Set("_LightingMode", 1f);
            // Each step has its own strength of received shadows. This one is for everything else.
            Set("_LightingCastedShadows", 0f);
            bool round = steps.All(s => s.curve == EdgeCurve.Smoothstep);
            Flag("_LightingMulitlayerNonLinear", round);
            string[] names = { "_Shadow", "_Shadow2nd", "_Shadow3rd" };
            for (int i = 0; i < 3; i++)
            {
                string p = names[i];
                if (i >= steps.Count) { t.SetColor(p + "Color", ColorValue.White, 0f); continue; }
                var s = steps[i];
                Edge(s, !round, i, p + "Border", p + "Blur");
                Number(p + "Receive", s.receiveShadow, F.ShadeStep1 + i, nameof(ShadeStep.receiveShadow), i); Number(p + "NormalStrength", s.normalStrength, F.ShadeStep1 + i, nameof(ShadeStep.normalStrength), i);
                // The alpha of the first one is only a switch.
                StepColor(s, i, p, i == 0 ? 1f : s.strength);
            }
            Pushes(b, steps);
            Packed(new At("_MultilayerMathBlurMap", F.ShadeBorderMap, nameof(ShadeStep.blurMap)), Enumerable.Range(0, 4).Select(i => i < steps.Count ? Live(steps[i].blurMap) : null).ToArray(), BakeKinds.Shadow, 3);

            Density(b, steps[0].strength, true);
            if (b.flat != null)
            {
                Set("_ShadowMaskType", 1f); Set("_ShadowFlatBorder", b.flat.border); Set("_ShadowFlatBlur", b.flat.blur);
                Mask(new At("_ShadowStrengthMask", F.ShadeStrengthMask, nameof(ToonShadeBlock.flat)), b.flat.mask);
            }
            if (b.selfTint > 0f) Number("_ShadowMainStrength", b.selfTint, F.ShadeStep1, nameof(ToonShadeBlock.selfTint));
            if (b.environmentStrength > 0f) Number("_ShadowEnvStrength", b.environmentStrength, F.ShadeStep1, nameof(ToonShadeBlock.environmentStrength));
            // Orange is the default.
            t.SetColor("_ShadowBorderColor", b.border?.color ?? ColorValue.Black, b.border == null ? 0f : 1f); Set("_ShadowBorderRange", b.border?.range ?? 0f);
            if (b.border != null) { Kept(F.ShadeBorderTint, nameof(BorderTintBlock.color), "_ShadowBorderColor"); Kept(F.ShadeBorderTint, nameof(BorderTintBlock.range), "_ShadowBorderRange"); }
            if (_face == null) return;
            Set("_LightingMapMode", 4f); Set("_LightDataSDFBlendY", _face.vertical);
            Place(new At("_LightDataSDFMap", F.ShadeSdf, nameof(SdfShadeBlock.map)), _face.map, true, BakeKinds.Shadow, outUv => BakeJobs.Sdf(_face, SdfLayout.RightLeftRG, m.mainUv, outUv));
        }

        static float Part(float v, float whole, float most) => whole > 1e-4f ? Mathf.Min(v / whole, most) : 1f;
        /// <param name="most">Of averages more than this is only noise.</param>
        static ColorValue Ratio(ColorValue c, ColorValue of, float most = 4f) => new ColorValue(Part(c.r, of.r, most), Part(c.g, of.g, most), Part(c.b, of.b, most));
        static ColorValue Average(TexInput tex) { var c = tex == null || !TextureStats.HasGpu ? Color.white : TextureStats.Average(tex.texture); return new ColorValue(c.r, c.g, c.b); }

        /// <summary>The shadow color multiplies the base color here. One that takes its place has to be divided by it.</summary>
        void StepColor(ShadeStep s, int i, string p, float alpha)
        {
            var at = new At(p + "ColorTex", F.ShadeColorMap, nameof(ShadeStep.map), i); string name = p + "Color";
            var map = Live(s.map); var under = Live(m.baseColor.map);
            bool replaces = s.source == ShadeSource.Map || s.source == ShadeSource.Lut && map != null;
            if (!replaces || map == null && under == null)
            {
                t.SetColor(name, replaces ? Ratio(s.color, m.baseColor.color, 1000f) : s.color, alpha);
                Kept(replaces ? F.ShadeColorMap : F.ShadeColorAlbedo, nameof(ShadeStep.color), name, i);
                if (map != null && s.source == ShadeSource.AlbedoTimesMap) Picture(at, map, BakeKinds.Shadow, !s.mapAlphaIsWeight);
                return;
            }
            // Until the new texture is there, and for good if there can't be one: the ratio of the averages.
            t.SetColor(name, s.source == ShadeSource.Lut ? s.color : Ratio(s.color * Average(map), m.baseColor.color * Average(under)), alpha);
            var set = (map ?? under).uv;
            if (under != null && under.uv != set) { Near(at.field, at.member, name, "average", i); return; }
            if (!Can(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, Grade.Approx, at.field, at.member, name, i); return; }
            Add(Grade.Baked, at.field, at.member, at.property, null, i);
            Lay(at, set, new UvTransform { scroll = Own(map ?? under, out _, out _).scroll });
            Bake(at, BakeJobs.ShadeColor(m.baseColor, new[] { s }, null, 0f, ShadeSource.AlbedoTimesMap, m.mainUv, Before(set)), BakeKinds.Shadow, ColorWriteMask.All, (x, h) =>
            {
                var k = Rest(h);
                x.SetColor(name, new ColorValue(k.x, k.y, k.z), alpha);
            });
        }

        /// <summary>Textures that push the borders. Each step reads its own channel, and between which two values it does something.</summary>
        void Pushes(ToonShadeBlock b, List<ShadeStep> steps)
        {
            var maps = steps.Select(s => Live(s.borderMap)).ToList();
            var first = maps.Select(First).FirstOrDefault(x => x != null);
            if (first == null) return;
            var at = new At("_ShadowBorderMask", F.ShadeBorderMap, nameof(ShadeStep.borderMap));
            // min −1 and max 0 = never below 1.
            var range = Enumerable.Repeat(new Vector2(-1f, 0f), 3).ToArray();
            if (b.borderMapMode == BorderMapMode.AddToNdotL)
            {
                if (!Can(BakeKinds.Shadow)) { Off(BakeKinds.Shadow, Grade.Dropped, at.field, at.member, null); return; }
                int i = maps.FindIndex(x => First(x) != null);
                Lay(at, first.uv, new UvTransform { scroll = Own(first, out _, out _).scroll });
                Bake(at, BakeJobs.BorderMap(steps[i], BorderMapMode.AddToNdotL, BorderMapMode.MultiplyInput, m.mainUv, Before(first.uv)), BakeKinds.Shadow, Rgb);
                for (int k = 0; k < steps.Count; k++) if (maps[k] != null) range[k] = new Vector2(0f, 1f);
                Near(at.field, at.member, at.property, "borderMapClose");
            }
            else
            {
                var raw = new ScalarInput[steps.Count]; var scale = new float[steps.Count]; var offset = new float[steps.Count];
                for (int i = 0; i < steps.Count; i++) Split(maps[i], out raw[i], out scale[i], out offset[i]);
                bool direct = Fits(first) && Enumerable.Range(0, steps.Count).All(i => maps[i] == null || ChannelOf(raw[i]) >= 0 && scale[i] > 0f && Same(raw[i].tex, first));
                int one = direct ? ChannelOf(raw.First(r => r != null)) : -1;
                bool own = direct && Enumerable.Range(0, steps.Count).All(i => maps[i] == null || ChannelOf(raw[i]) == i), shared = direct && !own && _ten && raw.All(r => r == null || ChannelOf(r) == one);
                if (own || shared)
                {
                    Put(at, first, Own(first, out _, out _)); Kept(at.field, at.member, at.property);
                    if (shared) { Set("_ShadowBorderMaskMode", 1f); for (int c = 0; c < 4; c++) Set("_ShadowBorderMaskStrength" + "RGBA"[c], c == one ? 1f : 0f); }
                    for (int i = 0; i < steps.Count; i++) if (maps[i] != null) range[i] = new Vector2(-offset[i] / scale[i], (1f - offset[i]) / scale[i]);
                }
                else
                {
                    if (!Packed(at, Enumerable.Range(0, 4).Select(i => i < maps.Count ? maps[i] : null).ToArray(), BakeKinds.Shadow, 3)) return;
                    for (int i = 0; i < steps.Count; i++) if (maps[i] != null) range[i] = new Vector2(0f, 1f);
                }
            }
            Set("_ShadowBorderMapToggle", 1f); Flag("_ShadowPostAO", b.borderMapMode == BorderMapMode.MultiplyResult);
            t.SetVector("_ShadowAOShift", new Vector4(range[0].x, range[0].y, range[1].x, range[1].y)); t.SetVector("_ShadowAOShift2", new Vector4(range[2].x, range[2].y, 0f, 1f));
        }

        /// <summary>The way of UnityChan Toon Shader takes another texture below each border. That is exact for shadow colors that take the place of the base color, but it has nothing else.</summary>
        bool FitsShadeMap(ToonShadeBlock b, List<ShadeStep> steps)
        {
            var first = steps[0];
            if (steps.Count > 2 || steps.Count == 2 && steps[1].strength < 1f || b.border != null || _face != null || b.flat != null || b.selfTint > 0f || b.environmentStrength > 0f) return false;
            if (first.source != ShadeSource.Map && first.source != ShadeSource.Albedo || steps.Last().source != ShadeSource.Map || Live(m.baseColor.map) == null && steps.All(s => Live(s.map) == null)) return false;
            if (steps.Any(s => s.normalStrength != 1f || s.receiveShadow != first.receiveShadow || Live(s.blurMap) != null || Live(s.borderMap) != null)) return false;
            return steps.All(s => Live(s.map) == null || s.map.slice < 0 && Fits(s.map) && !(s.mapAlphaIsWeight && AlphaMatters(s.map)));
        }

        void ShadeMap(ToonShadeBlock b, List<ShadeStep> steps)
        {
            Set("_LightingMode", 4f); Set("_LightingMapMode", 1f); Set("_ShadingShadeMapBlendType", 0f);
            Number("_LightingCastedShadows", steps[0].receiveShadow, F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow));
            // Both borders are straight, and end at the step.
            for (int i = 0; i < 2; i++)
            {
                string p = i == 0 ? "_1st_Shade" : "_2nd_Shade", edge = i == 0 ? "_BaseColor_Step" : "_ShadeColor_Step", soft = i == 0 ? "_BaseShade_Feather" : "_1st2nd_Shades_Feather";
                if (i >= steps.Count) { Set("_Use_1stAs2nd", 1f); Set(edge, 0f); Set(soft, .0001f); t.SetColor(p + "Color", steps[0].color, 1f); continue; }
                var s = steps[i];
                float min = s.min, max = s.max; string code = null;
                if (s.curve == EdgeCurve.Smoothstep && max > min) { float c = .5f * (min + max), half = .5f * (max - min) / SmoothWidth; min = c - half; max = c + half; code = "softCurve"; }
                Set(edge, Mathf.Clamp01(max)); Set(soft, Mathf.Max(max - min, .0001f));
                if (max > 1.0001f) code = "clamped";
                if (code == null) { Kept(F.ShadeStep1 + i, nameof(ShadeStep.max), edge, i); Kept(F.ShadeStep1 + i, nameof(ShadeStep.min), soft, i); } else Near(F.ShadeStep1 + i, nameof(ShadeStep.max), edge, code, i);
                if (i == 0) Flag("_Use_BaseAs1st", s.source == ShadeSource.Albedo); else Set("_Use_1stAs2nd", 0f);
                t.SetColor(p + "Color", s.color, 1f); Kept(s.source == ShadeSource.Albedo ? F.ShadeColorAlbedo : F.ShadeColorMap, nameof(ShadeStep.color), p + "Color", i);
                if (Live(s.map) != null && s.source == ShadeSource.Map) Picture(new At(p + "Map", F.ShadeColorMap, nameof(ShadeStep.map), i), s.map, BakeKinds.Shadow);
            }
            Density(b, steps[0].strength, false);
        }

        /// <summary>One channel, mirrored for the other side; lit where twice the texture is above 1 − cosθ. False = the texture can't be used, so the shadow has to come from the light alone.</summary>
        bool FaceShadow(ToonShadeBlock b, List<ShadeStep> steps)
        {
            var d = b.sdf;
            var at = new At("_SDFShadingTexture", F.ShadeSdf, nameof(SdfShadeBlock.map));
            var v = ScalarInput.From(d.map, d.channel, d.scale / 2f, d.offset / 2f);
            if (d.channel == 0 && Mathf.Abs(d.scale - 2f) < 1e-4f && d.offset == 0f && Fits(d.map) && d.map.slice < 0) { Put(at, d.map, Own(d.map, out _, out _)); Kept(at.field, at.member, at.property); }
            else if (!Channel(at, v, null, 0, BakeKinds.Shadow)) { _result.report[_result.report.Count - 1].grade = Grade.Dropped; return false; }
            Set("_LightingMode", 8f);
            Number("_SDFBlur", Mathf.Clamp01(d.softness / .2f), F.ShadeSdf, nameof(SdfShadeBlock.softness));
            t.SetVector("_SDFLeft", new Vector4(d.reverse ? 1f : -1f, 0f, 0f, 0f));
            var s = steps.Count > 0 ? steps[0] : new ShadeStep();
            for (int i = 1; i < steps.Count; i++) Lost(F.ShadeStep1 + i, null, i, "tooMany");
            bool replaces = s.source == ShadeSource.Map; var map = Live(s.map);
            t.SetColor("_LightingShadowColor", replaces ? Ratio(s.color * Average(map), m.baseColor.color * Average(Live(m.baseColor.map))) : map != null && s.source == ShadeSource.AlbedoTimesMap ? s.color * Average(map) : s.color, 1f);
            if (map != null || replaces) Near(F.ShadeColorMap, nameof(ShadeStep.map), "_LightingShadowColor", "average", 0); else Kept(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_LightingShadowColor", 0);
            Number("_LightingCastedShadows", s.receiveShadow, F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow));
            Density(b, s.strength, false);
            return true;
        }

        // ── Ramps ──

        /// <summary>light × ramp. False = written; otherwise steps has what comes closest to it.</summary>
        bool Ramp(ToonShadeBlock b, out List<ShadeStep> steps)
        {
            var r = b.ramp; var map = Live(r.map);
            steps = new List<ShadeStep>();
            float width = r.range.y - r.range.x; bool half = Mathf.Abs(width - 1f) < 1e-3f, cosine = Mathf.Abs(width - .5f) < 1e-3f;
            bool direct = r.samples == null && map != null && map.slice < 0 && r.row == .5f && (half || cosine && (r.range.x >= .499f || !Can(BakeKinds.Shadow)));
            if (!direct && !Can(BakeKinds.Shadow))
            {
                var colors = r.samples != null && r.samples.Length > 0 ? r.samples : PoiyomiReader.Row(map?.texture, r.row);
                if (colors == null) { Lost(F.ShadeRamp); return true; }
                var fit = RampMath.FindSteps(colors);
                _tint *= fit.lit;
                foreach (var s in fit.steps) { s.min = r.range.x + s.min * width; s.max = r.range.x + s.max * width; s.receiveShadow = r.receiveShadow; }
                Near(F.ShadeRamp, null, "_ShadowBorder", "rampSteps", -1, fit.steps.Count.ToString());
                steps = fit.steps;
                return true;
            }
            Set("_LightingMode", 0f); Number("_LightingCastedShadows", r.receiveShadow, F.LightingReceiveShadow, nameof(RampInput.receiveShadow));
            // Its default, white, would brighten the dark side.
            t.SetColor("_LightingShadowColor", ColorValue.Black, 1f);
            var at = new At("_ToonRamp", F.ShadeRamp, nameof(RampInput.map));
            // 1 = half Lambert, 2 = N·L above 0.
            Set("_LightingMapMode", direct && cosine ? 2f : 1f); Set("_ShadowOffset", !direct ? 0f : cosine ? 1f - 2f * r.range.x : -r.range.x);
            // The dark side has one color with the second one, also where the ramp would go on.
            if (direct) { t.SetTexture(at.property, map); if (cosine && r.range.x < .499f) Near(at.field, at.member, at.property, "clamped"); else Kept(at.field, at.member, at.property); }
            else { Add(Grade.Baked, at.field, at.member, at.property, null, -1); Bake(at, BakeJobs.Ramp(b, ColorValue.White, false), BakeKinds.Shadow); }
            Density(b, 1f, false);
            return false;
        }

        // ── PBR and highlights ──

        void Shine()
        {
            var p = m.pbr; var s = m.toonSpec;
            // lilToon's way of reflecting exists here too, under the same names. It is in one place with the toon highlight, so both have to fit together.
            bool lil = p != null && m.lighting.model != LightingModel.Lambert && p.workflow == PbrWorkflow.Metallic && !p.specularAA && p.anisotropy == 0f && (p.highlight == 0f || p.environment == 0f || Mathf.Abs(p.highlight - p.environment) < 1e-3f) && (s == null || p.highlight == 0f && Together(s, p));
            if (s != null || lil) Reflection(s, lil ? p : null);
            if (p != null && !lil) Physical(p, null);
            if (p != null) { ClearCoat(p.clearCoat); Subsurface(p.subsurface); }
            if (m.blinnPhong != null) BlinnPhong(m.blinnPhong);
            if (m.hairSpec != null) Hair(m.hairSpec);
        }

        static bool Alike(ScalarInput a, ScalarInput b)
        {
            a = Live(a); b = Live(b);
            if (a == null || b == null) return a == b;
            return a.tex == null ? b.tex == null && a.IsConstant && b.IsConstant && a.Constant == b.Constant : Same(a.tex, b.tex) && a.mode == b.mode && a.weights == b.weights && a.scale == b.scale && a.offset == b.offset && Alike(a.times, b.times);
        }

        static bool Together(ToonSpecBlock s, PbrBlock p) => (p.environment == 0f || s.color.Equals(p.tint) && Mathf.Abs(p.environment - s.strength) < 1e-3f && s.blend == p.blend && Live(s.map)?.texture == Live(p.tintMap)?.texture) && Alike(s.smoothness, p.smoothness);

        /// <summary>A number property and one channel of a texture that multiplies it.</summary>
        void Scaled(string number, in At at, ScalarInput v, ValueEncoding encoding = ValueEncoding.Auto)
        {
            t.SetFloat(number, Mask(at, v), encoding);
            Kept(at.field, at.member, number, at.index);
        }

        void Reflection(ToonSpecBlock s, PbrBlock p)
        {
            Set("_StylizedSpecular", 1f); Set("_StylizedReflectionMode", 1f); Set("_UseReflection", 1f);
            bool shines = s != null || p.highlight > 0f, reflects = p != null && p.environment > 0f;
            Flag("_ApplySpecular", shines); Flag("_SpecularToon", s != null); Flag("_ApplyReflection", reflects);
            var field = s != null ? F.ToonSpec : F.PbrHighlight;
            float strength = s?.strength ?? Mathf.Max(p.highlight, p.environment);
            if (s != null) LostIf(s.shadowMask < 1f, F.ToonSpec, nameof(ToonSpecBlock.shadowMask));

            strength *= Tinted(new At("_ReflectionColorTex", field, s != null ? nameof(ToonSpecBlock.map) : nameof(PbrBlock.tintMap)), s != null ? s.map : p.tintMap, s?.mask);
            // Without [HDR] before 10.0.
            t.SetColor("_ReflectionColor", s?.color ?? p.tint, strength, _ten ? ValueEncoding.Auto : ValueEncoding.Srgb); Kept(field, s != null ? nameof(ToonSpecBlock.color) : nameof(PbrBlock.tint), "_ReflectionColor");
            Scaled("_Smoothness", new At("_SmoothnessTex", s != null ? F.ToonSpec : F.PbrSmoothness, nameof(PbrBlock.smoothness)), s != null ? s.smoothness : p.smoothness);
            var kind = Closest(s?.blend ?? p.blend, out bool same);
            Set("_ReflectionBlendMode", PoiyomiBlend.LilNumber(kind));
            if (!same) Near(field, nameof(PbrBlock.blend), "_ReflectionBlendMode", "blendClose");
            Flag("_ReflectionApplyTransparency", s?.fadeWithAlpha ?? p.fadeWithAlpha);
            if (s != null)
            {
                float min = Mathf.Clamp01(s.min), max = Mathf.Clamp01(s.max);
                Number("_SpecularBorder", .5f * (min + max), F.ToonSpec, nameof(ToonSpecBlock.min)); Number("_SpecularBlur", max - min, F.ToonSpec, nameof(ToonSpecBlock.max));
            }
            Set("_SpecularNormalStrength", s?.normalStrength ?? p.normalStrength);
            if (p == null) return;
            Set("_ReflectionNormalStrength", p.normalStrength);
            Scaled("_Metallic", new At("_MetallicGlossMap", F.PbrMetallic, nameof(PbrBlock.metallic)), p.metallic, ValueEncoding.Srgb);
            t.SetFloat("_Reflectance", p.reflectance, ValueEncoding.Srgb); Kept(F.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance");
            if (reflects) Kept(F.PbrEnvironment, nameof(PbrBlock.environment), "_ApplyReflection");
            LostIf(p.sheen != null, F.PbrSheen);
            if (p.cubemap == null) return;
            t.SetBaked("_ReflectionCubeTex", p.cubemap.cubemap); t.SetColor("_ReflectionCubeColor", p.cubemap.color, 1f); Flag("_ReflectionCubeOverride", p.cubemap.overrideProbe); Set("_ReflectionCubeEnableLighting", p.cubemap.lit);
            Kept(F.PbrCubemap, nameof(CubemapBlock.cubemap), "_ReflectionCubeTex");
        }

        /// <summary>Of the four ways to blend that lilToon's parts have, the closest.</summary>
        static BlendKind Closest(BlendKind kind, out bool exact)
        {
            exact = kind <= BlendKind.Multiply;
            return exact ? kind : kind == BlendKind.Lighten ? BlendKind.Screen : kind == BlendKind.Subtract ? BlendKind.Normal : BlendKind.Multiply;
        }

        /// <summary>One value of a packed map, as its properties have it: value × channel, or 1 − that. Channel 4 is white.</summary>
        bool AsPacked(ScalarInput v, out TexInput tex, out int channel, out float value, out bool inverted)
        {
            tex = null; channel = 4; inverted = false;
            Split(v, out var raw, out float k, out value);
            if (raw == null) return true;
            channel = ChannelOf(raw); tex = raw.tex; inverted = k < 0f;
            float o = value; value = Mathf.Abs(k);
            return channel >= 0 && Fits(tex) && value <= 1.0001f && Mathf.Abs(o - (inverted ? 1f : 0f)) < 1e-4f;
        }

        readonly struct Part2 { public readonly string value, channel, invert; public Part2(string value, string channel, string invert) { this.value = value; this.channel = channel; this.invert = invert; } }

        /// <summary>Two numbers that share a texture. The original serves when it has both; otherwise they go into the first two channels of a new one, and until then each is a number.</summary>
        void Pair(in At at, ScalarInput a, in Part2 pa, ScalarInput b, in Part2 pb)
        {
            a = Live(a) ?? ScalarInput.Const(1f); b = Live(b) ?? ScalarInput.Const(1f);
            bool fits = AsPacked(a, out var ta, out int ca, out float va, out bool ia) & AsPacked(b, out var tb, out int cb, out float vb, out bool ib);
            string x1 = pa.value, x2 = pa.channel, y1 = pb.value, y2 = pb.channel;
            void Numbers(float first, int c1, bool i1, float second, int c2, bool i2, string n1, string n2) { Set(x1, first); Set(x2, c1); Flag(n1, i1); Set(y1, second); Set(y2, c2); Flag(n2, i2); }
            if (fits && (ta == null || tb == null || Same(ta, tb)))
            {
                var tex = ta ?? tb;
                if (tex != null) { Put(at, tex, Own(tex, out bool exact, out _)); if (exact) Kept(at.field, at.member, at.property); else Near(at.field, at.member, at.property, "uvMotion"); }
                Numbers(va, ca, ia, vb, cb, ib, pa.invert, pb.invert);
                return;
            }
            Numbers(Middle(a), 4, false, Middle(b), 4, false, pa.invert, pb.invert);
            var like = First(a) ?? First(b);
            if (!OnSet(a, like.uv) || !OnSet(b, like.uv)) { Near(at.field, at.member, null, "average"); return; }
            if (!Can(BakeKinds.Masks)) { Off(BakeKinds.Masks, Grade.Approx, at.field, at.member, at.property); return; }
            Pack(at, like, BakeKinds.Masks, new[] { a, b, null, null }, Only(0) | Only(1), (x, h) => { x.SetFloat(x1, 1f); x.SetFloat(x2, 0f); x.SetFloat(y1, 1f); x.SetFloat(y2, 1f); });
        }

        static readonly Part2 s_metallic = new Part2("_MochieMetallicMultiplier", "_MochieMetallicMapsMetallicChannel", "_MochieMetallicMapInvert"),
            s_smoothness = new Part2("_MochieRoughnessMultiplier", "_MochieMetallicMapsRoughnessChannel", "_MochieRoughnessMapInvert");   // its name says roughness, but 1 is smooth

        /// <summary>Metallic, smoothness and reflections as in Unity's Standard (q5 §6.2).</summary>
        /// <param name="gloss">Says how strong highlights are, with one channel of a texture. Null = the same everywhere.</param>
        void Physical(PbrBlock p, ScalarInput gloss)
        {
            if (p.sheen is ColorValue sheen && m.lighting.model == LightingModel.Lambert) { Cloth(p, sheen); return; }
            LostIf(p.sheen != null, F.PbrSheen);
            Set("_MochieBRDF", 1f);
            var maps = new At("_MochieMetallicMaps", F.PbrMetallic, nameof(PbrBlock.metallic));
            // The other two channels would be masks: occlusion and smoothness of other shaders.
            Set("_MochieMetallicMapsReflectionMaskChannel", 4f); Set("_MochieMetallicMapsSpecularMaskChannel", 4f);
            if (p.workflow == PbrWorkflow.Specular) Flow(p, maps);
            else
            {
                Pair(maps, p.metallic, s_metallic, p.smoothness, s_smoothness);
                Kept(F.PbrMetallic, nameof(PbrBlock.metallic), "_MochieMetallicMultiplier"); Kept(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_MochieRoughnessMultiplier");
            }
            float highlight = p.highlight, environment = p.environment;
            if (p.workflow == PbrWorkflow.Metallic && Mathf.Abs(p.reflectance - .04f) > 1e-3f)
            {
                // Always the number of Unity here. What is not metal at all can have more or less of it all instead.
                if (p.metallic.IsConstant && p.metallic.Constant == 0f) { float k = p.reflectance / UnityWriter.Dielectric; highlight = Mathf.Min(highlight * k, 5f); environment = Mathf.Min(environment * k, 1f); }
                Near(F.PbrReflectance, nameof(PbrBlock.reflectance), "_MochieSpecularStrength", "reflectanceFixed");
            }
            if (gloss != null)
            {
                Split(gloss, out var raw, out float k, out float o);
                int c = ChannelOf(raw);
                if (c >= 0 && o == 0f && k > 0f && Fits(raw.tex)) { Put(maps, raw.tex, Own(raw.tex, out _, out _)); Set("_MochieMetallicMapsSpecularMaskChannel", c); highlight *= k; } else highlight *= Middle(gloss);
            }
            Number("_MochieSpecularStrength", highlight, F.PbrHighlight, nameof(PbrBlock.highlight)); Number("_MochieReflectionStrength", environment, F.PbrEnvironment, nameof(PbrBlock.environment));
            var tint = p.tint;
            if (Live(p.tintMap) != null) { tint *= Average(Live(p.tintMap)); Near(F.PbrHighlight, nameof(PbrBlock.tintMap), "_MochieSpecularTint", "average"); }
            t.SetColor("_MochieSpecularTint", tint, 1f); t.SetColor("_MochieReflectionTint", tint, 1f);
            if (p.blend != BlendKind.Add) Near(F.PbrHighlight, nameof(PbrBlock.blend), null, "blendClose");
            // How bright the edge gets: F0 + lerp(F0, 1, x) · x against Unity's smoothness + F0.
            Set("_RefSpecFresnelStrength", Mathf.Sqrt(Middle(Live(p.smoothness))));
            Set("_PBRNormalSelect", p.normalStrength); Flag("_MochieGSAAEnabled", p.specularAA);
            if (p.anisotropy != 0f) { Set("_GGXAnisotropics", 1f); Set("_Anisotropy", p.anisotropy); Near(F.PbrAnisotropy, nameof(PbrBlock.anisotropy), "_Anisotropy", "anisotropyClose"); }
            if (p.cubemap == null) return;
            t.SetBaked("_MochieReflCube", p.cubemap.cubemap); Flag("_MochieForceFallback", p.cubemap.overrideProbe); Flag("_MochieLitFallback", p.cubemap.lit >= .5f);
            if (p.cubemap.color.Equals(ColorValue.White)) Kept(F.PbrCubemap, nameof(CubemapBlock.cubemap), "_MochieReflCube"); else Near(F.PbrCubemap, nameof(CubemapBlock.color), "_MochieReflCube", "reflectionCube");
        }

        /// <summary>A specular color becomes metal of that color, with another main color to go with it.</summary>
        void Flow(PbrBlock p, in At maps)
        {
            var map = Live(m.baseColor.map); var shine = Live(p.specularMap);
            var diffuse = m.baseColor.color * Average(map); var whole = diffuse;
            float metallic = UnityWriter.MetallicOf(ref diffuse, p.specular * Average(shine));
            Near(F.PbrSpecularWorkflow, nameof(PbrBlock.specular), "_MochieMetallicMultiplier", "workflow");
            var like = shine ?? map;
            bool paints = like != null && Can(BakeKinds.MainColor) && Can(BakeKinds.Masks) && (map == null || map.uv == like.uv) && OnSet(Live(p.smoothness), like.uv);
            if (!paints)
            {
                // With numbers this is all there is to do; a texture as a whole gets brighter or darker.
                _tint *= Ratio(diffuse, whole);
                Pair(maps, ScalarInput.Const(metallic), s_metallic, p.smoothness, s_smoothness);
                if (like != null) Off(BakeKinds.MainColor, Grade.Approx, F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), "_MochieMetallicMultiplier");
                return;
            }
            _flow = true;
            Pair(maps, ScalarInput.Const(metallic), s_metallic, ScalarInput.Const(Middle(Live(p.smoothness))), s_smoothness);
            Lay(maps, like.uv, new UvTransform { scroll = Own(like, out _, out _).scroll });
            Add(Grade.Baked, F.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), maps.property, null, -1);
            Bake(maps, BakeJobs.Workflow(m.baseColor, p, FlowOut.Metallic, m.mainUv, Before(like.uv)), BakeKinds.Masks, Only(0) | Only(3), (x, h) =>
            {
                x.SetFloat(s_metallic.value, 1f); x.SetFloat(s_metallic.channel, 0f); x.SetFloat(s_smoothness.value, 1f); x.SetFloat(s_smoothness.channel, 3f);
            });
        }

        /// <summary>Its maps are metallic, how much is cloth, reflectance and smoothness, in this order and always all four.</summary>
        void Cloth(PbrBlock p, ColorValue sheen)
        {
            Set("_LightingMode", 7f);
            Near(F.PbrSheen, nameof(PbrBlock.sheen), "_ClothReflectance", "shadingClose");
            Set("_ClothReflectance", Mathf.Clamp(Mathf.Sqrt(Mathf.Max(sheen.Luma, 0f) / .16f), .35f, 1f));
            ScalarInput metallic = Live(p.metallic), smooth = Live(p.smoothness);
            // The shader squares it. Before 10.0 cloth has no metal.
            if (_ten) Set("_ClothMetallic", Mathf.Sqrt(Middle(metallic))); else LostIf(metallic == null || !metallic.IsConstant || metallic.Constant > 0f, F.PbrMetallic, nameof(PbrBlock.metallic));
            Set("_ClothSmoothness", Middle(smooth));
            var like = First(metallic) ?? First(smooth);
            if (like == null) return;
            var at = new At("_ClothMetallicSmoothnessMap", F.PbrSmoothness, nameof(PbrBlock.smoothness));
            if (!OnSet(metallic, like.uv) || !OnSet(smooth, like.uv)) { Near(at.field, at.member, null, "average"); return; }
            if (!Can(BakeKinds.Masks)) { Off(BakeKinds.Masks, Grade.Approx, at.field, at.member, "_ClothSmoothness"); return; }
            Pack(at, like, BakeKinds.Masks, new[] { metallic, null, null, smooth }, ColorWriteMask.All, (x, h) => { if (_ten) x.SetFloat("_ClothMetallic", 1f); x.SetFloat("_ClothSmoothness", 1f); });
        }

        void ClearCoat(ClearCoatBlock c)
        {
            if (c == null) return;
            const string maps = "_ClearCoatMaps";
            Set("_ClearCoatBRDF", 1f); Set(maps + "ReflectionMaskChannel", 4f); Set(maps + "SpecularMaskChannel", 4f);
            Pair(new At(maps, F.PbrClearCoat, nameof(ClearCoatBlock.strength)), c.strength, new Part2("_ClearCoatStrength", maps + "ClearCoatMaskChannel", "_ClearCoatMaskInvert"),
                c.smoothness, new Part2("_ClearCoatSmoothness", maps + "RoughnessChannel", "_ClearCoatSmoothnessMapInvert"));
            Kept(F.PbrClearCoat, nameof(ClearCoatBlock.strength), "_ClearCoatStrength");
        }

        void Subsurface(SubsurfaceBlock s)
        {
            if (s == null) return;
            Set("_SubsurfaceScattering", 1f); t.SetColor("_SSSColor", s.color, 1f);
            var strength = Live(s.strength);
            Set("_SSSStrength", Middle(strength));
            if (strength != null && !strength.IsConstant) Near(F.PbrSubsurface, nameof(SubsurfaceBlock.strength), "_SSSStrength", "average");
            Near(F.PbrSubsurface, nameof(SubsurfaceBlock.color), "_SSSColor", "subsurfaceClose");
            // White plus −1: no thickness at all, which is the default.
            Split(Live(s.thickness), out var raw, out float k, out float o);
            if (s.thickness == null) return;
            if (raw == null) { Set("_SSSThicknessMod", o - 1f); return; }
            var at = new At("_SSSThicknessMap", F.PbrSubsurface, nameof(SubsurfaceBlock.thickness));
            int c = ChannelOf(raw);
            if (c >= 0 && Mathf.Abs(k - 1f) < 1e-4f && Fits(raw.tex)) { Put(at, raw.tex, Own(raw.tex, out _, out _)); Kept(at.field, at.member, at.property); Set("_SSSThicknessMod", o); }
            else { Set("_SSSThicknessMod", 0f); if (!Channel(at, Live(s.thickness), null, 0, BakeKinds.Masks)) { Set("_SSSThicknessMod", Middle(Live(s.thickness)) - 1f); return; } c = 0; }
            // From 10.0 on 0 is alpha and 1 red.
            Set("_SSSThicknessMapChannel", _ten ? (c + 1) % 4 : c);
        }

        /// <summary>A highlight as wide as pow(N·H, n), as bright in its middle (q2 §4.1). Such materials have no reflections.</summary>
        void BlinnPhong(BlinnPhongBlock b)
        {
            float n = Mathf.Max(b.exponent, 0f), f0 = Mathf.Min(b.color.Max * 8f / (n + 2f), 1f);
            if (f0 <= 0f) return;
            Physical(new PbrBlock
            {
                smoothness = ScalarInput.Const(1f - Mathf.Pow(2f / (n + 2f), .25f)), highlight = Mathf.Min(f0 / UnityWriter.Dielectric, 5f), environment = 0f, tint = b.color * (1f / b.color.Max)
            }, Live(b.gloss));
            Near(F.BlinnPhong, null, "_MochieSpecularStrength", "blinnPhong");
        }

        void Hair(HairSpecBlock h)
        {
            float strength = h.strength * Middle(Live(h.mask));
            if (Live(h.mask) != null && !Live(h.mask).IsConstant) Near(F.HairSpec, nameof(HairSpecBlock.mask), "_Aniso0Strength", "average");
            Set("_EnableAniso", 1f); Set("_AnisoAdd", 1f); Set("_AnisoReplace", 0f); Set("_Aniso1Strength", 0f);
            Set("_Aniso0Power", Mathf.Clamp01(h.exponent / 1000f)); Set("_Aniso0Strength", Mathf.Min(strength, 1f)); Set("_Aniso0Offset", h.shift);
            t.SetColor("_Aniso0Tint", h.color * Mathf.Max(strength, 1f), 1f);
            if (Live(h.map) != null) Picture(new At("_AnisoColorMap", F.HairSpec, nameof(HairSpecBlock.map)), h.map, BakeKinds.Masks);
            Near(F.HairSpec, null, "_Aniso0Tint", "highlightClose");
        }
    }
}
