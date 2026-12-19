using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>Light, shadow, PBR and highlights.</summary>
    internal sealed partial class PoiyomiReader
    {
        enum Shading { Ramp, Multilayer, Wrapped, Skin, ShadeMap, Flat, Realistic, Cloth, Sdf }

        Shading _shading;

        // ── Light ──

        void Lighting()
        {
            var l = _model.lighting;
            if (!On("_ShadingEnabled", true))
            {
                l.model = LightingModel.Unlit; l.unlit = 1f;
                Note(ModelField.LightingUnlit, nameof(LightingBlock.unlit), "_ShadingEnabled");
                return;
            }
            float min = Num("_LightingMinLightBrightness", 0f);
            if (min > 0f) { l.min = min; Note(ModelField.LightingMinMax, nameof(LightingBlock.min), "_LightingMinLightBrightness"); }
            if (On("_LightingCapEnabled", true)) { l.max = Num("_LightingCap", 1f); Note(ModelField.LightingMinMax, nameof(LightingBlock.max), "_LightingCap"); }
            l.monochrome = Num("_LightingMonochromatic", 0f);
            if (l.monochrome > 0f) Note(ModelField.LightingMonochrome, null, "_LightingMonochromatic");
            // Only "Standard" looks at the ambient light in the direction of the normal, and "Poi Custom" as far as it is told to.
            int colors = Int("_LightingColorMode");
            l.indirectFlatten = colors == 1 ? 0f : colors == 0 ? 1f - Num("_LightingIndirectUsesNormals", 0f) : 1f;
            l.vertexLights = On("_LightingVertexLightingEnabled", true) ? 1f : 0f;
            l.additiveMax = Int("_AddBlendOp", 4) == (int)BlendOp.Max;
            UnknownIf(On("_LightingForceColorEnabled"), "forcedLightColor", "_LightingForceColorEnabled");

            int directions = Int("_LightingDirectionMode");
            Vector3 forced = Vec("_LightngForcedDirection");                   // spelled like this in the shader
            if ((directions == 1 || directions == 2) && forced != Vector3.zero)
            {
                l.direction = new LightDirectionBlock { direction = forced.normalized, objectSpace = directions == 1 };
                Note(ModelField.LightingDirection, nameof(LightDirectionBlock.direction), "_LightngForcedDirection");
            }
            else UnknownIf(directions == 5, "viewLight", "_LightingDirectionMode");

            _shading = ShadingMode();
            switch (_shading)
            {
                case Shading.Ramp: Ramp(); break;
                case Shading.Multilayer: Multilayer(); break;
                case Shading.ShadeMap: ShadeMap(); break;
                case Shading.Sdf: SdfShading(); break;
                case Shading.Flat: Plain(LightingModel.Flat, ModelField.LightingFlat, null); break;
                case Shading.Realistic: Plain(LightingModel.Lambert, ModelField.LightingLambert, null); break;
                default: Plain(LightingModel.Lambert, ModelField.LightingLambert, "shadingClose"); break;
            }
            _model.extra.lightVolumes = On("_LightingEnableLightVolumes", true);
            _model.extra.ltcgi = On("_LTCGIEnabled");
        }

        Shading ShadingMode()
        {
            int mode = Int("_LightingMode", 5);
            if (_version != 73) return mode >= 0 && mode <= 8 ? (Shading)mode : Shading.Flat;
            switch (mode)
            {
                case 1: return Shading.Realistic;
                case 2: return Shading.Wrapped;
                case 3: return Shading.Skin;
                case 4: return Shading.Flat;
                default: int kind = Int("_LightingRampType"); return kind == 1 ? Shading.Multilayer : kind == 2 ? Shading.ShadeMap : Shading.Ramp;
            }
        }

        void Plain(LightingModel model, ModelField field, string code)
        {
            _model.lighting.model = model;
            Note(field, nameof(LightingBlock.model), "_LightingMode", code: code);
            _model.lighting.receiveShadow = Number("_LightingCastedShadows", 0f, ModelField.LightingReceiveShadow, nameof(LightingBlock.receiveShadow));
            DetailShadows(null);
        }

        // ── Toon shadows ──

        ToonShadeBlock Toon()
        {
            _model.lighting.model = LightingModel.Toon;
            return _model.shade = new ToonShadeBlock();
        }

        /// <summary>The shared strength, with up to four channels of a mask.</summary>
        ScalarInput ShadeStrength()
        {
            float strength = Num("_ShadowStrength", 1f);
            var tex = Tex("_LightingShadowMasks", TexRole.Data);
            var mask = tex == null ? null : Channels(tex, "_LightingShadowMaskStrength", out _);
            if (mask != null) Note(ModelField.ShadeStrengthMask, nameof(ToonShadeBlock.strength), "_LightingShadowMasks");
            Global("_LightDataShadowMaskGlobalMaskR");
            if (strength != 1f) Note(ModelField.ShadeStep1, nameof(ToonShadeBlock.strength), "_ShadowStrength");
            var v = strength == 1f ? mask : Times(mask, ScalarInput.Const(strength));
            if (v != null && strength != 1f) v.sourceProperty = "_ShadowStrength";
            return v;
        }

        static void Darken(ToonShadeBlock shade, ScalarInput mask) => shade.strength = Times(shade.strength, mask);

        /// <summary>Textures that are multiplied into the value that decides between light and dark. Null = this way of shading has no border to push.</summary>
        void DetailShadows(ToonShadeBlock shade)
        {
            var tex = Tex("_LightingDetailShadowMaps", TexRole.Data);
            var v = tex == null ? null : Channels(tex, "_LightingDetailShadowStrength", out _);
            if (v == null) return;
            if (shade == null || shade.steps.Count == 0) { Unknown("detailShadow", "_LightingDetailShadowMaps"); return; }
            foreach (var step in shade.steps) step.borderMap = Times(step.borderMap, v);
            Note(ModelField.ShadeBorderMap, nameof(ShadeStep.borderMap), "_LightingDetailShadowMaps");
        }

        /// <summary>From the value the shading looks at to half Lambert.</summary>
        float ToHalf(float v)
        {
            int map = Int("_LightingMapMode");
            return map == 2 ? (v + 1f) / 2f : v;
        }

        /// <summary>Whether light and dark come from the direction of the light at all.</summary>
        bool HasTerminator()
        {
            int map = Int("_LightingMapMode");
            // 0 also looks at how bright the surroundings are. Half Lambert is the closest fixed curve.
            if (map == 0) Note(ModelField.ShadeStep1, nameof(ShadeStep.min), "_LightingMapMode", 0, "lightMapMode");
            return map != 3;
        }

        void Multilayer()
        {
            var shade = Toon();
            var curve = On("_LightingMulitlayerNonLinear", true) ? EdgeCurve.Smoothstep : EdgeCurve.Linear;
            bool pushes = On("_ShadowBorderMapToggle");
            var pushMap = pushes ? Tex("_ShadowBorderMask", TexRole.Data, Sampler.Repeat) : null;
            var blurMap = Tex("_MultilayerMathBlurMap", TexRole.Data);
            Vector4 push12 = Vec("_ShadowAOShift", new Vector4(0f, 1f, 0f, 1f)), push3 = Vec("_ShadowAOShift2", new Vector4(0f, 1f, 0f, 1f));
            if (pushMap != null && On("_ShadowPostAO")) shade.borderMapMode = BorderMapMode.MultiplyResult;

            for (int i = 0; i < 3; i++)
            {
                string p = i == 0 ? "_Shadow" : i == 1 ? "_Shadow2nd" : "_Shadow3rd";
                var color = Col(p + "Color", i == 0 ? new Color(.82f, .76f, .85f) : i == 1 ? new Color(.68f, .66f, .79f) : Color.clear, out float a, "");
                // The alpha of the first one is only a switch, of the others how strong they are.
                if (a <= 0f) { if (i > 0) continue; color = ColorValue.White; }
                int index = shade.steps.Count;
                var field = index == 0 ? ModelField.ShadeStep1 : index == 1 ? ModelField.ShadeStep2 : ModelField.ShadeStep3;
                float border = Num(p + "Border", i == 0 ? .5f : i == 1 ? .15f : .25f), blur = Num(p + "Blur", .1f);
                var step = new ShadeStep
                {
                    min = Mathf.Clamp01(border - blur / 2f), max = Mathf.Clamp01(border + blur / 2f), curve = curve, color = color, strength = i == 0 ? 1f : a,
                    normalStrength = Num(p + "NormalStrength", 1f), receiveShadow = Num(p + "Receive", 0f),
                    map = i > 0 || a > 0f ? Map(p + "ColorTex", TexRole.Color, ModelField.ShadeColorMap, nameof(ShadeStep.map), index) : null
                };
                if (step.map != null) { step.source = ShadeSource.AlbedoTimesMap; step.mapAlphaIsWeight = true; }
                UnknownIf(step.map != null && Num(p + "ColorTexAddition", 0f) != 0f, "shadowTexAddition", p + "ColorTexAddition");
                Note(ModelField.ShadeColorAlbedo, nameof(ShadeStep.color), p + "Color", index);
                Note(field, nameof(ShadeStep.min), p + "Border", index); Note(field, nameof(ShadeStep.max), p + "Blur", index);
                Note(field, nameof(ShadeStep.receiveShadow), p + "Receive", index); Note(field, nameof(ShadeStep.normalStrength), p + "NormalStrength", index);

                if (pushMap != null)
                {
                    var range = i == 0 ? new Vector2(push12.x, push12.y) : i == 1 ? new Vector2(push12.z, push12.w) : new Vector2(push3.x, push3.y);
                    float k = 1f / (Mathf.Abs(range.y - range.x) < 1e-4f ? 1e-4f : range.y - range.x);
                    bool packed = On("_ShadowBorderMaskMode");
                    int channel = !packed ? i : Mathf.Max(0, new List<string> { "R", "G", "B", "A" }.FindIndex(c => Num("_ShadowBorderMaskStrength" + c, c == "R" ? 1f : 0f) > 0f));
                    step.borderMap = ScalarInput.From(pushMap, channel, k, -range.x * k);
                    Note(ModelField.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadowBorderMask", index);
                }
                if (blurMap != null) { step.blurMap = ScalarInput.From(blurMap, i); Note(field, nameof(ShadeStep.blurMap), "_MultilayerMathBlurMap", index); }
                shade.steps.Add(step);
            }
            Global("_ShadowBorderMaskGlobalMask");

            shade.strength = ShadeStrength();
            var mask = Mask("_ShadowStrengthMask", ModelField.ShadeStrengthMask, nameof(ToonShadeBlock.strength));
            if (Int("_ShadowMaskType") == 0) Darken(shade, mask);
            else if (mask != null) shade.flat = new FlatShadeBlock { border = Num("_ShadowFlatBorder", 1f), blur = Num("_ShadowFlatBlur", 1f), mask = mask };
            shade.selfTint = Num("_ShadowMainStrength", 0f);
            if (shade.selfTint > 0f) Note(ModelField.ShadeStep1, nameof(ToonShadeBlock.selfTint), "_ShadowMainStrength");
            shade.environmentStrength = Num("_ShadowEnvStrength", 0f);
            if (shade.environmentStrength > 0f) Note(ModelField.ShadeStep1, nameof(ToonShadeBlock.environmentStrength), "_ShadowEnvStrength");

            var edge = Col("_ShadowBorderColor", new Color(1f, .09999994f, 0f, 1f), out float edgeAlpha) * 1f;
            if (edgeAlpha > 0f && !edge.IsBlack)
            {
                shade.border = new BorderTintBlock { color = edge * edgeAlpha, range = Num("_ShadowBorderRange", .08f) };
                Note(ModelField.ShadeBorderTint, nameof(BorderTintBlock.color), "_ShadowBorderColor"); Note(ModelField.ShadeBorderTint, nameof(BorderTintBlock.range), "_ShadowBorderRange");
            }
            if (Int("_LightingMapMode") != 4 || !(Map("_LightDataSDFMap", TexRole.Data, ModelField.ShadeSdf, nameof(SdfShadeBlock.map), sampler: Sampler.Repeat) is TexInput sdf)) return;
            shade.sdf = new SdfShadeBlock { map = sdf, layout = SdfLayout.RightLeftRG, vertical = Mathf.Clamp01(Num("_LightDataSDFBlendY", 1f)) };
        }

        /// <summary>The way of UnityChan Toon Shader: below a border the base color is replaced by another one. Its borders are straight lines that end at the step.</summary>
        void ShadeMap()
        {
            if (!HasTerminator()) { Plain(LightingModel.Flat, ModelField.LightingFlat, "shadingClose"); return; }
            var shade = Toon();
            bool multiplies = Int("_ShadingShadeMapBlendType") == 1, baseAsFirst = On("_Use_BaseAs1st"), firstAsSecond = On("_Use_1stAs2nd");
            float receive = Num("_LightingCastedShadows", 0f);
            for (int i = 0; i < 2; i++)
            {
                string p = i == 0 ? "_1st_Shade" : "_2nd_Shade", edge = i == 0 ? "_BaseColor_Step" : "_ShadeColor_Step", soft = i == 0 ? "_BaseShade_Feather" : "_1st2nd_Shades_Feather";
                float top = Num(edge, i == 0 ? .5f : 0f), width = Num(soft, .0001f);
                // At 0 it is never reached.
                if (i == 1 && top <= 0f) break;
                bool reuse = i == 1 && firstAsSecond;
                bool fromBase = baseAsFirst && (i == 0 || reuse);
                var field = i == 0 ? ModelField.ShadeStep1 : ModelField.ShadeStep2;
                var step = new ShadeStep
                {
                    min = ToHalf(top - width), max = ToHalf(top), color = Col(p + "Color", Color.white, out _), receiveShadow = receive,
                    map = fromBase ? null : reuse ? shade.steps[0].map : Map(p + "Map", TexRole.Color, ModelField.ShadeColorMap, nameof(ShadeStep.map), i),
                    source = multiplies ? ShadeSource.AlbedoTimesMap : fromBase ? ShadeSource.Albedo : ShadeSource.Map
                };
                if (multiplies && step.map == null) step.source = ShadeSource.Albedo;
                Note(step.source == ShadeSource.Map ? ModelField.ShadeColorMap : ModelField.ShadeColorAlbedo, nameof(ShadeStep.color), p + "Color", i);
                Note(field, nameof(ShadeStep.max), edge, i); Note(field, nameof(ShadeStep.min), soft, i);
                UnknownIf(step.map != null && On("_Use_" + (i == 0 ? "1st" : "2nd") + "ShadeMapAlpha_As_ShadowMask"), "shadeMapAlpha", "_Use_" + (i == 0 ? "1st" : "2nd") + "ShadeMapAlpha_As_ShadowMask");
                shade.steps.Add(step);
            }
            Note(ModelField.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), "_LightingCastedShadows");
            shade.strength = ShadeStrength();
            DetailShadows(shade);
        }

        void Ramp()
        {
            var map = Plain("_ToonRamp", TexRole.Color, Sampler.Own);
            // Without a ramp it is white: light, and no dark side.
            if (map == null || !HasTerminator()) { Plain(LightingModel.Flat, ModelField.LightingFlat, map == null ? null : "shadingClose"); return; }
            map.wrapU = map.wrapV = TextureWrapMode.Clamp; map.filter = FilterMode.Bilinear; map.transform = new UvTransform();
            var shade = Toon();
            float offset = Num("_ShadowOffset", 0f);
            int rows = Int("_ToonRampCount", 1);
            shade.ramp = new RampInput { map = map, row = rows > 1 ? .5f / rows : .5f, range = new Vector2(ToHalf(-offset), ToHalf(1f - offset)), receiveShadow = Num("_LightingCastedShadows", 0f) };
            Note(ModelField.ShadeRamp, nameof(RampInput.map), "_ToonRamp"); Note(ModelField.ShadeRamp, nameof(RampInput.range), "_ShadowOffset");
            Note(ModelField.LightingReceiveShadow, nameof(RampInput.receiveShadow), "_LightingCastedShadows");
            UnknownIf(rows > 1, "rampRows", "_ToonRampCount");
            shade.strength = ShadeStrength();
            DetailShadows(null);

            // The shadow color shines through where the ramp is dark: r + C·r·(1 − r).
            var c = Col("_LightingShadowColor", Color.white, out _);
            if (c.IsBlack) return;
            Note(ModelField.ShadeRamp, nameof(RampInput.samples), "_LightingShadowColor");
            var samples = Row(map.texture, shade.ramp.row);
            if (samples == null) { Warn("rampUnread", "_ToonRamp"); return; }
            for (int i = 0; i < samples.Length; i++)
            {
                var r = samples[i];
                samples[i] = new Color(r.r + c.r * r.r * (1f - r.r), r.g + c.g * r.g * (1f - r.g), r.b + c.b * r.b * (1f - r.b), 1f);
            }
            shade.ramp.samples = samples;
        }

        /// <summary>256 linear colors from one row of a texture. Null when it can't be read.</summary>
        internal static Color[] Row(Texture texture, float v)
        {
            if (!(texture is Texture2D) || !TextureStats.HasGpu) return null;
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, 0));
            var read = new Texture2D(RampMath.Width, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                using (GpuState.Keep())
                {
                    Graphics.Blit(texture, rt, new Vector2(1f, 0f), new Vector2(0f, v));
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, RampMath.Width, 1), 0, 0, false);
                }
                return read.GetPixels();
            }
            finally { RenderTexture.ReleaseTemporary(rt); Object.DestroyImmediate(read); }
        }

        /// <summary>A face shadow from one channel, mirrored for the other side. Lit where the texture is above half of 1 − cosθ.</summary>
        void SdfShading()
        {
            var map = Map("_SDFShadingTexture", TexRole.Data, ModelField.ShadeSdf, nameof(SdfShadeBlock.map));
            if (map == null) { Plain(LightingModel.Flat, ModelField.LightingFlat, null); return; }
            var shade = Toon();
            Vector3 forward = Vec("_SDFForward", Vector3.forward), left = Vec("_SDFLeft", Vector3.left);
            shade.sdf = new SdfShadeBlock { map = map, layout = SdfLayout.Mirrored, channel = 0, scale = 2f, softness = Num("_SDFBlur", .1f) * .2f, reverse = left.x > 0f };
            Note(ModelField.ShadeSdf, nameof(SdfShadeBlock.softness), "_SDFBlur");
            UnknownIf(forward.normalized != Vector3.forward || Mathf.Abs(left.normalized.x) < .999f, "sdfAxes", "_SDFForward");
            shade.steps.Add(new ShadeStep { min = .5f, max = .5f, color = Col("_LightingShadowColor", Color.white, out _), receiveShadow = Num("_LightingCastedShadows", 0f) });
            Note(ModelField.ShadeColorAlbedo, nameof(ShadeStep.color), "_LightingShadowColor", 0);
            shade.strength = ShadeStrength();
            DetailShadows(null);
        }

        // ── PBR ──

        void Pbr()
        {
            if (On("_MochieBRDF")) Mochie();
            else if (_shading == Shading.Cloth && _model.lighting.model == LightingModel.Lambert) Cloth();
        }

        /// <summary>One value of a packed map: value × channel, and inverted 1 − that. Channel 4 is white.</summary>
        ScalarInput Packed(TexInput maps, string value, float fallback, string channel, int channelFallback, string invert)
        {
            float v = Num(value, fallback);
            int c = Int(channel, channelFallback);
            bool inverted = On(invert);
            var input = maps == null || c < 0 || c > 3 ? ScalarInput.Const(inverted ? 1f - v : v) : inverted ? ScalarInput.From(maps, c, -v, 1f) : ScalarInput.From(maps, c, v);
            input.sourceProperty = value;
            return input;
        }

        /// <summary>The model has no mask for the strength of highlights and reflections: a channel counts with its average.</summary>
        float PackedMean(TexInput maps, string channel, int channelFallback, string invert, ModelField field, string member)
        {
            int c = Int(channel, channelFallback);
            float mean = maps?.texture == null || c < 0 || c > 3 ? 1f : TextureStats.Average(maps.texture)[c];
            if (mean < .995f) Note(field, member, channel, code: "average"); else mean = 1f;
            return On(invert) ? 1f - mean : mean;
        }

        void Mochie()
        {
            const string m = "_MochieMetallicMaps";
            var maps = Map(m, TexRole.Data, ModelField.PbrMetallic, nameof(PbrBlock.metallic));
            ColorValue reflection = Col("_MochieReflectionTint", Color.white, out _), highlight = Col("_MochieSpecularTint", Color.white, out _);
            var p = _model.pbr = new PbrBlock
            {
                metallic = Packed(maps, "_MochieMetallicMultiplier", 0f, m + "MetallicChannel", 0, "_MochieMetallicMapInvert"),
                // Its name says roughness, but 1 is smooth.
                smoothness = Packed(maps, "_MochieRoughnessMultiplier", 1f, m + "RoughnessChannel", 1, "_MochieRoughnessMapInvert"),
                environment = Num("_MochieReflectionStrength", 1f) * PackedMean(maps, m + "ReflectionMaskChannel", 2, "_MochieReflectionMaskInvert", ModelField.PbrEnvironment, nameof(PbrBlock.environment)),
                highlight = Num("_MochieSpecularStrength", 1f) * PackedMean(maps, m + "SpecularMaskChannel", 3, "_MochieSpecularMaskInvert", ModelField.PbrHighlight, nameof(PbrBlock.highlight)),
                tint = reflection, normalStrength = Num("_PBRNormalSelect", 1f), specularAA = On("_MochieGSAAEnabled", true), fadeWithAlpha = _fades,
                anisotropy = On("_GGXAnisotropics") ? Num("_Anisotropy", 0f) : 0f
            };
            Note(ModelField.PbrMetallic, nameof(PbrBlock.metallic), "_MochieMetallicMultiplier"); Note(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), "_MochieRoughnessMultiplier");
            Note(ModelField.PbrEnvironment, nameof(PbrBlock.environment), "_MochieReflectionStrength"); Note(ModelField.PbrHighlight, nameof(PbrBlock.highlight), "_MochieSpecularStrength");
            // One color for both: the one of the reflections, unless there are none.
            if (p.environment <= 0f) p.tint = highlight;
            else if (p.highlight > 0f && !highlight.Equals(reflection)) Note(ModelField.PbrHighlight, nameof(PbrBlock.tint), "_MochieSpecularTint", code: "sharedTint");
            if (p.anisotropy != 0f) Note(ModelField.PbrAnisotropy, nameof(PbrBlock.anisotropy), "_Anisotropy");
            UnknownIf(On("_GGXAnisotropics") && Tex("_AnisotropyMap", TexRole.Data) != null, "anisotropyMap", "_AnisotropyMap");
            UnknownIf(On("_Specular2ndLayer"), "secondHighlight", "_Specular2ndLayer");
            Cube(p, "_MochieReflCube", ColorValue.White, On("_MochieForceFallback"), On("_MochieLitFallback", true) ? 1f : 0f);
            foreach (string part in new[] { "Metallic", "Smoothness", "ReflectionStrength", "SpecularStrength" }) Global("_Mochie" + part + "GlobalMask");
        }

        void Cube(PbrBlock p, string property, ColorValue color, bool overrides, float lit)
        {
            var t = _from.GetTexture(property, TexRole.Color, UvBase.Raw);
            if (t?.texture == null) return;
            p.cubemap = new CubemapBlock { cubemap = t.texture, color = color, overrideProbe = overrides, lit = lit };
            Note(ModelField.PbrCubemap, nameof(CubemapBlock.cubemap), property);
        }

        void Cloth()
        {
            var maps = Map("_ClothMetallicSmoothnessMap", TexRole.Data, ModelField.PbrMetallic, nameof(PbrBlock.metallic));
            float metallic = Mathf.Pow(Num("_ClothMetallic", 0f), 2f), smooth = Num("_ClothSmoothness", .5f), f0 = Num("_ClothReflectance", .5f);
            bool rough = On("_ClothMetallicSmoothnessMapInvert");
            _model.pbr = new PbrBlock
            {
                metallic = maps == null ? ScalarInput.Const(metallic) : ScalarInput.From(maps, 0, metallic),
                smoothness = maps == null ? ScalarInput.Const(smooth) : rough ? ScalarInput.From(maps, 3, -smooth, smooth) : ScalarInput.From(maps, 3, smooth),
                reflectance = .16f * f0 * f0, sheen = ColorValue.Gray(.16f * f0 * f0), fadeWithAlpha = _fades
            };
            Note(ModelField.PbrSheen, nameof(PbrBlock.sheen), "_ClothReflectance", code: "shadingClose");
        }

        void ClearCoat()
        {
            const string m = "_ClearCoatMaps";
            var maps = Map(m, TexRole.Data, ModelField.PbrClearCoat, nameof(ClearCoatBlock.strength));
            // The coat works without the rest. What is below it then neither shines nor reflects.
            _model.pbr ??= new PbrBlock { smoothness = ScalarInput.Const(0f), highlight = 0f, environment = 0f, fadeWithAlpha = _fades };
            _model.pbr.clearCoat = new ClearCoatBlock
            {
                strength = Packed(maps, "_ClearCoatStrength", 1f, m + "ClearCoatMaskChannel", 0, "_ClearCoatMaskInvert"),
                smoothness = Packed(maps, "_ClearCoatSmoothness", 1f, m + "RoughnessChannel", 1, "_ClearCoatSmoothnessMapInvert")
            };
            Note(ModelField.PbrClearCoat, nameof(ClearCoatBlock.strength), "_ClearCoatStrength"); Note(ModelField.PbrClearCoat, nameof(ClearCoatBlock.smoothness), "_ClearCoatSmoothness");
        }

        void Subsurface()
        {
            // It belongs to PBR in the model. Without PBR there is nothing to put it on.
            if (_model.pbr == null) { Unknown("subsurface", "_SubsurfaceScattering"); return; }
            var tex = Map("_SSSThicknessMap", TexRole.Data, ModelField.PbrSubsurface, nameof(SubsurfaceBlock.thickness));
            // From 10.0 on the numbers are shifted by one: 0 is alpha, 1 red.
            int channel = (Int("_SSSThicknessMapChannel") + (Before10 ? 0 : 3)) % 4;
            _model.pbr.subsurface = new SubsurfaceBlock
            {
                color = Col("_SSSColor", Color.red, out _), strength = ScalarInput.Const(Mathf.Clamp01(Num("_SSSStrength", .5f))),
                thickness = tex == null ? null : ScalarInput.From(tex, channel, 1f, Num("_SSSThicknessMod", -1f))
            };
            Note(ModelField.PbrSubsurface, nameof(SubsurfaceBlock.color), "_SSSColor", code: "subsurfaceClose");
        }

        // ── Highlights ──

        void Highlights()
        {
            if (On("_StylizedSpecular")) { if (Int("_StylizedReflectionMode") == 1) LilReflection(); else ToonHighlight(); }
            if (On("_EnableAniso")) HairHighlight();
        }

        /// <summary>The formula of UnityChan Toon Shader. It looks at N·H in half, like the shadows.</summary>
        void ToonHighlight()
        {
            float size = Num("_HighColor_Power", .2f), strength = Num("_StylizedSpecularStrength", 1f);
            var spec = new ToonSpecBlock
            {
                color = Col("_HighColor", Color.white, out _) * Mathf.Max(strength, 1f), strength = Mathf.Clamp01(Mathf.Min(strength, 1f) * Num("_Layer1Strength", 1f)), map = Map("_HighColor_Tex", TexRole.Color, ModelField.ToonSpec, nameof(ToonSpecBlock.map)),
                blend = PoiyomiBlend.Lil[Mathf.Clamp(Int("_Is_BlendAddToHiColor"), 0, 3)], normalStrength = On("_StylizedSpecularIgnoreNormal") ? 0f : Num("_StylizedSpecularNormalStrength", 1f),
                shadowMask = On("_StylizedSpecularIgnoreShadow") ? 0f : 1f, fadeWithAlpha = _fades
            };
            if (On("_Is_SpecularToHighColor"))
            {
                // pow(N·H/2 + .5, e) is close to pow(N·H, e/2).
                float e = Mathf.Pow(2f, Mathf.Lerp(11f, 1f, size)) / 2f;
                spec.smoothness = ScalarInput.Const(1f - 1f / Mathf.Sqrt(Mathf.Max(e, 1f))); spec.min = 0f; spec.max = 1f;
                Note(ModelField.ToonSpec, nameof(ToonSpecBlock.smoothness), "_HighColor_Power", code: "highlightClose");
            }
            else
            {
                float at = 1f - Mathf.Pow(size, 5f), half = Num("_StylizedSpecularFeather", 0f) / 2f;
                spec.smoothness = ScalarInput.Const(0f); spec.min = Mathf.Clamp01(2f * (at - half) - 1f); spec.max = Mathf.Clamp01(2f * (at + half) - 1f);
                Note(ModelField.ToonSpec, nameof(ToonSpecBlock.min), "_HighColor_Power");
            }
            spec.mask = Mask("_Set_HighColorMask", ModelField.ToonSpec, nameof(ToonSpecBlock.mask), channel: "_Set_HighColorMaskChannel", channelFallback: 1, invert: "_StylizedSpecularInvertMask");
            float level = Num("_Tweak_HighColorMaskLevel", 0f);
            if (level != 0f) { spec.mask ??= ScalarInput.Const(1f); spec.mask.offset += level; }
            Note(ModelField.ToonSpec, nameof(ToonSpecBlock.color), "_HighColor"); Note(ModelField.ToonSpec, nameof(ToonSpecBlock.strength), "_StylizedSpecularStrength");
            UnknownIf(Num("_Layer2Strength", 0f) > 0f, "secondHighlight", "_Layer2Strength");
            if (spec.strength > 0f) _model.toonSpec = spec;
        }

        /// <summary>The same properties and the same math as lilToon's Reflection.</summary>
        void LilReflection()
        {
            if (!On("_UseReflection", true)) return;
            bool highlight = On("_ApplySpecular", true), toon = Int("_SpecularToon", 1) == 1, reflects = On("_ApplyReflection");
            var metalMap = Map("_MetallicGlossMap", TexRole.Data, ModelField.PbrMetallic, nameof(PbrBlock.metallic), sampler: Sampler.Repeat);
            var smoothMap = Map("_SmoothnessTex", TexRole.Data, ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), sampler: Sampler.Repeat);
            float metallic = Num("_Metallic", 0f, ValueEncoding.Srgb), smoothness = Num("_Smoothness", 1f);
            ScalarInput Smooth() => Sourced(smoothMap == null ? ScalarInput.Const(smoothness) : ScalarInput.From(smoothMap, 0, smoothness), "_Smoothness");
            var color = Col("_ReflectionColor", Color.white, out float a);
            var map = Map("_ReflectionColorTex", TexRole.Color, ModelField.PbrHighlight, nameof(PbrBlock.tintMap), sampler: Sampler.Repeat);
            var blend = PoiyomiBlend.Lil[Mathf.Clamp(Int("_ReflectionBlendMode", 1), 0, 3)];
            bool fades = On("_ReflectionApplyTransparency", true);

            if (highlight && toon && a > 0f)
            {
                float border = Num("_SpecularBorder", .5f), blur = Num("_SpecularBlur", 0f);
                _model.toonSpec = new ToonSpecBlock
                {
                    color = color, strength = a, map = map, mask = AlphaOf(map), smoothness = Smooth(), min = Mathf.Clamp01(border - blur / 2f), max = Mathf.Clamp01(border + blur / 2f), blend = blend,
                    normalStrength = Num("_SpecularNormalStrength", 1f), fadeWithAlpha = fades
                };
                Note(ModelField.ToonSpec, nameof(ToonSpecBlock.color), "_ReflectionColor"); Note(ModelField.ToonSpec, nameof(ToonSpecBlock.smoothness), "_Smoothness");
                Note(ModelField.ToonSpec, nameof(ToonSpecBlock.min), "_SpecularBorder"); Note(ModelField.ToonSpec, nameof(ToonSpecBlock.max), "_SpecularBlur");
            }
            bool shines = highlight && !toon && a > 0f;
            if (!shines && !reflects && metallic <= 0f) return;
            if (_model.pbr != null) { Unknown("secondReflection", "_StylizedSpecular"); return; }
            var p = _model.pbr = new PbrBlock
            {
                metallic = Sourced(metalMap == null ? ScalarInput.Const(metallic) : ScalarInput.From(metalMap, 0, metallic), "_Metallic"), smoothness = Smooth(), reflectance = Num("_Reflectance", .04f, ValueEncoding.Srgb),
                highlight = shines ? a : 0f, environment = reflects ? a : 0f, tint = color, tintMap = map, blend = blend, fadeWithAlpha = fades,
                normalStrength = reflects ? Num("_ReflectionNormalStrength", 1f) : Num("_SpecularNormalStrength", 1f)
            };
            Note(ModelField.PbrMetallic, nameof(PbrBlock.metallic), "_Metallic"); Note(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), "_Smoothness"); Note(ModelField.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance");
            Note(ModelField.PbrHighlight, nameof(PbrBlock.tint), "_ReflectionColor"); Note(ModelField.PbrHighlight, nameof(PbrBlock.highlight), "_ApplySpecular"); Note(ModelField.PbrEnvironment, nameof(PbrBlock.environment), "_ApplyReflection");
            if (reflects) Cube(p, "_ReflectionCubeTex", Col("_ReflectionCubeColor", Color.black, out _), On("_ReflectionCubeOverride"), Num("_ReflectionCubeEnableLighting", 1f));
        }

        static ScalarInput Sourced(ScalarInput v, string property) { v.sourceProperty = property; return v; }

        /// <summary>Two layers of Kajiya-Kay. The model has one, so the first that is on counts.</summary>
        void HairHighlight()
        {
            float amount = Mathf.Max(Num("_AnisoAdd", 1f), Num("_AnisoReplace", 0f)), first = Num("_Aniso0Strength", 1f), second = Num("_Aniso1Strength", 1f);
            int n = first > 0f ? 0 : 1;
            string p = "_Aniso" + n;
            float strength = (n == 0 ? first : second) * amount;
            if (strength <= 0f) return;
            var map = Map("_AnisoColorMap", TexRole.Color, ModelField.HairSpec, nameof(HairSpecBlock.map));
            _model.hairSpec = new HairSpecBlock
            {
                color = Col(p + "Tint", Color.white, out _, p + "TintIndex"), strength = strength, map = map, exponent = Mathf.Max(1f, Num(p + "Power", n == 0 ? 0f : .1f) * 1000f), shift = Num(p + "Offset", 0f)
            };
            Note(ModelField.HairSpec, nameof(HairSpecBlock.color), p + "Tint"); Note(ModelField.HairSpec, nameof(HairSpecBlock.exponent), p + "Power"); Note(ModelField.HairSpec, nameof(HairSpecBlock.strength), p + "Strength");
            UnknownIf(n == 0 && second > 0f, "secondHair", "_Aniso1Strength");
            Global("_AnisoGlobalMask");
        }
    }
}
