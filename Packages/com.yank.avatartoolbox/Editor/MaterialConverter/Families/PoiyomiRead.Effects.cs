using System.Linq;
using UnityEngine;

namespace YanK.MaterialConverter
{
    /// <summary>What is laid over the surface, the outline, and everything the model has no place for.</summary>
    internal sealed partial class PoiyomiReader
    {
        // ── Matcaps ──

        /// <summary>Each kind of blending has its own amount and all of them can be used at once, so one matcap can become several.</summary>
        static readonly (string weight, BlendKind blend, bool before, bool tinted)[] s_matcapBlends =
        {
            ("Replace", BlendKind.Normal, true, false), ("Multiply", BlendKind.Multiply, true, false), ("Add", BlendKind.Add, true, false), ("Screen", BlendKind.Screen, true, false),
            ("AddToLight", BlendKind.Add, false, false), ("Mixed", BlendKind.Add, true, true), ("EmissionStrength", BlendKind.Add, false, false)
        };

        void Matcaps()
        {
            for (int n = 0; n < 4; n++) if (On(PoiyomiNames.Matcap(n) + "Enable")) Matcap(n);
        }

        void Matcap(int n)
        {
            string p = PoiyomiNames.Matcap(n), own = "_Matcap" + n, uv = PoiyomiNames.MatcapUv(n);
            int first = _model.matcaps.Count;
            var map = Plain(p, TexRole.Color, Sampler.Trilinear);
            if (map != null) { map.transform = MatcapUv(p, map.transform); map.uv = UvSource.MatCap; }
            var color = Col(p + "Color", Color.white, out float a) * Num(p + "Intensity", 1f);
            var mask = Mask(p + "Mask", ModelField.MatcapMask, nameof(MatcapBlock.mask), first, p + "MaskChannel", 0, p + "MaskInvert");
            float lit = Num(p + "LightColorMix", 0f);
            int view = Int(p + "UVMode", 1);

            foreach (var (weight, blend, before, tinted) in s_matcapBlends)
            {
                float amount = Num(p + weight, weight == "Replace" ? 1f : 0f);
                if (amount <= 0f || a <= 0f) continue;
                int i = _model.matcaps.Count;
                // Above 1 it is brightness, only emission goes there.
                float bright = Mathf.Max(amount, 1f), strength = a * Mathf.Min(amount, 1f);
                if (map == null)
                {
                    // Without a texture it is white: a plain color.
                    _model.layers.Add(new LayerBlock { color = color * bright, strength = strength, mask = mask, blend = blend, lit = before ? 1f : 0f });
                    Note(ModelField.Layers, nameof(LayerBlock.color), p + "Color", _model.layers.Count - 1);
                    continue;
                }
                var m = new MatcapBlock
                {
                    map = map, color = color * bright, strength = strength, mask = mask, blend = blend, order = before ? LightOrder.BeforeLighting : LightOrder.AfterLighting, lit = before ? 1f : lit,
                    shadowMask = Num(p + "LightMask", 0f), albedoTint = tinted ? 1f : Num(p + "BaseColorMix", 0f), normalStrength = Num(p + "Normal", 1f), up = view == 1 ? MatcapUp.World : MatcapUp.Camera, perspective = view < 2,
                    blurMip = map.texture == null ? 0f : (1f - Num(p + "Smoothness", 1f)) * Mathf.Floor(Mathf.Log(Mathf.Max(map.texture.width, 1), 2f)), fadeWithAlpha = before || _fades
                };
                if (Int(p + "UVToBlend", 1) == 1) m.uv1Blend = Vec(uv + "BlendUV1");
                if (On(own + "CustomNormal") && Map(own + "NormalMap", TexRole.Normal, ModelField.MatcapCustomNormal, nameof(MatcapBlock.customNormal), i) is TexInput bumps)
                    m.customNormal = new NormalLayer { map = bumps, scale = Num(own + "NormalMapScale", 1f) };
                _model.matcaps.Add(m);
                Note(ModelField.Matcap, nameof(MatcapBlock.map), p, i); Note(ModelField.Matcap, nameof(MatcapBlock.color), p + "Color", i);
                Note(ModelField.MatcapBlend, nameof(MatcapBlock.strength), p + weight, i);
                Note(before ? ModelField.MatcapBefore : ModelField.MatcapAfter, nameof(MatcapBlock.order), p + weight, i);
                if (!before) Note(ModelField.MatcapUnlit, nameof(MatcapBlock.lit), p + "LightColorMix", i);
                else if (lit > 0f) Note(ModelField.MatcapUnlit, nameof(MatcapBlock.lit), p + "LightColorMix", i, "litTwice");
                if (m.shadowMask > 0f) Note(ModelField.MatcapMask, nameof(MatcapBlock.shadowMask), p + "LightMask", i);
            }

            UnknownIf(Int(p + "UVMode", 1) > 1, "matcapUv", p + "UVMode");
            UnknownIf(Int(p + "UVToBlend", 1) != 1 && (Vector2)Vec(uv + "BlendUV1") != Vector2.zero, "matcapUv", p + "UVToBlend");
            UnknownIf(On("_Matcap" + (n == 0 ? 0 : n + 1) + "CircleMaskEnabled"), "matcapCircle", "_Matcap" + (n == 0 ? 0 : n + 1) + "CircleMaskEnabled");
            UnknownIf(On(p + "HueShiftEnabled") && (Num(p + "HueShift", 0f) != 0f || Num(p + "HueShiftSpeed", 0f) != 0f), "effectHue", p + "HueShiftEnabled");
            UnknownIf(On(p + "ApplyToAlphaEnabled") || Num(p + "AlphaOverride", 0f) > 0f, "effectAlpha", p + "ApplyToAlphaEnabled");
            UnknownIf(On(p + "MaskSmoothnessApply"), "matcapBlurMask", p + "MaskSmoothnessApply");
            Global(p + "MaskGlobalMask");
        }

        /// <summary>m × border + .5, moved, then turned around the middle, then tiling and offset of the texture. A border of .5 is the whole picture.</summary>
        UvTransform MatcapUv(string p, UvTransform own)
        {
            float border = Num(p + "Border", .5f), rotation = -Num(p + "Rotation", 0f) * 180f;
            Vector2 pan = Vec(p + "Pan") / 20f;
            // It moves before it turns, so the direction turns along.
            if (rotation != 0f && pan != Vector2.zero)
            {
                float sin = Mathf.Sin(rotation * Mathf.Deg2Rad), cos = Mathf.Cos(rotation * Mathf.Deg2Rad);
                pan = new Vector2(pan.x * cos - pan.y * sin, pan.x * sin + pan.y * cos);
            }
            return Chain(new UvTransform { tiling = Vector2.one * (2f * border), offset = Vector2.one * (.5f - border), scroll = pan, rotation = rotation }, own, p);
        }

        // ── Rims ──

        void Rims()
        {
            for (int n = 0; n < 2; n++)
            {
                if (!On(PoiyomiNames.Rim(n, "_EnableRimLighting"))) continue;
                int style = Int(PoiyomiNames.Rim(n, "_RimStyle"));
                if (style == 2) LilRim(n); else if (style == 1) UtsRim(n); else PoiRim(n);
                string hue = PoiyomiNames.Rim(n, "_RimHueShift"), alpha = PoiyomiNames.Rim(n, "_RimApplyAlpha");
                UnknownIf(On(hue + "Enabled") && (Num(hue, 0f) != 0f || Num(hue + "Speed", 0f) != 0f), "effectHue", hue + "Enabled");
                UnknownIf(Int(alpha) != 0, "effectAlpha", alpha);
                Global(PoiyomiNames.Rim(n, "_RimGlobalMask"));
            }
            if (!On("_EnableDepthRimLighting")) return;
            float strength = Mathf.Max(Num("_DepthRimReplace", 0f), Num("_DepthRimAdd", 0f), Num("_DepthRimMultiply", 0f), Num("_DepthRimEmission", 0f));
            if (!Before10) strength = Mathf.Max(strength, Num("_DepthRimScreen", 1f));
            if (strength <= 0f) return;
            _model.extra.depthRim = new DepthRimBlock { color = Col("_DepthRimColor", Color.white, out float a) * Num("_DepthRimBrightness", 1f), strength = a * strength, width = Num("_DepthRimWidth", .08f) * .1f };
            Note(ModelField.DepthRim, nameof(DepthRimBlock.color), "_DepthRimColor"); Note(ModelField.DepthRim, nameof(DepthRimBlock.width), "_DepthRimWidth");
        }

        /// <summary>1 where N·V is 0, gone from the width on. Blended into the base color, and what it glows on top of that is a second rim.</summary>
        void PoiRim(int n)
        {
            string N(string name) => PoiyomiNames.Rim(n, name);
            float width = Mathf.Lerp(-.05f, 1f, Num(N("_RimWidth"), .8f)), power = Mathf.Max(Num(N("_RimPower"), 1f), .01f);
            // 9.3 stored where it ends instead of how soft it is.
            bool sharp = Before10 && _from.Has(N("_RimSharpness"));
            float inner = sharp ? Mathf.Min(Num(N("_RimSharpness"), .25f), width) : Mathf.Clamp01(width - Num(N("_RimBlur"), .65f));
            var color = Col(N("_RimLightColor"), Color.white, out float a);
            if (width <= 0f || a <= 0f) return;
            if (On(N("_RimLightingInvert"))) { Unknown("rimInvert", N("_RimLightingInvert")); return; }

            int i = _model.rims.Count, number = Mathf.Clamp(Int(N("_RimPoiBlendMode")), 0, 4), shadow = Int(N("_RimShadowMaskRampType"));
            bool shadowed = On(N("_RimShadowToggle"));
            var rim = new RimBlock
            {
                color = color * Num(N("_RimBrightness"), 1f), map = Map(N("_RimTex"), TexRole.Color, ModelField.Rim, nameof(RimBlock.map), i),
                mask = Mask(N("_RimMask"), ModelField.RimMask, nameof(RimBlock.mask), i, N("_RimMaskChannel"), 0, N("_RimMaskInvert")),
                // The alpha counts twice in the shader.
                strength = a * a * Num(N("_RimBlendStrength"), 1f), blend = PoiyomiBlend.Rim[number], order = LightOrder.BeforeLighting, albedoTint = number == 3 ? 1f : Num(N("_RimBaseColorMix"), 0f),
                min = 1f - Mathf.Pow(width, 1f / power), max = 1f - Mathf.Pow(Mathf.Max(inner, 0f), 1f / power), curve = Before10 ? EdgeCurve.Smoothstep : EdgeCurve.Linear,
                normalStrength = Num(N("_Is_NormalMapToRimLight"), 1f), shadowMask = shadowed && shadow == 0 ? Num(N("_RimShadowMaskStrength"), 1f) : 0f
            };
            rim.mask = Times(rim.mask, AlphaOf(rim.map));
            UnknownIf(shadowed && (shadow != 0 || On(N("_RimShadowMaskInvert"))), "rimShadow", N("_RimShadowToggle"));
            UnknownIf(Num(N("_RimBiasIntensity"), 0f) > 0f, "rimBias", N("_RimBiasIntensity"));
            string curved = power != 1f || On(N("_RimLinear")) ? "rimCurve" : null;
            Note(ModelField.Rim, nameof(RimBlock.color), N("_RimLightColor"), i); Note(ModelField.Rim, nameof(RimBlock.strength), N("_RimBlendStrength"), i); Note(ModelField.Rim, nameof(RimBlock.blend), N("_RimPoiBlendMode"), i);
            Note(ModelField.RimEdge, nameof(RimBlock.min), N("_RimWidth"), i, curved); Note(ModelField.RimEdge, nameof(RimBlock.max), N(sharp ? "_RimSharpness" : "_RimBlur"), i, curved);
            float glow = Num(N("_RimStrength"), 0f);
            if (rim.strength > 0f) _model.rims.Add(rim);
            if (glow <= 0f) return;
            Note(ModelField.RimUnlit, nameof(RimBlock.lit), N("_RimStrength"), _model.rims.Count);
            _model.rims.Add(new RimBlock
            {
                color = rim.color * glow, map = rim.map, mask = rim.mask, strength = a * a, albedoTint = rim.albedoTint, min = rim.min, max = rim.max, curve = rim.curve, normalStrength = rim.normalStrength,
                shadowMask = rim.shadowMask, lit = 0f, fadeWithAlpha = _fades
            });
        }

        void UtsRim(int n)
        {
            string N(string name) => PoiyomiNames.Rim(n, name);
            int i = _model.rims.Count;
            var color = Col(N("_RimLightColor"), Color.white, out _);
            float inside = Num(N("_RimLight_InsideMask"), .0001f), tweak = Num(N("_Tweak_RimLightMaskLevel"), 0f);
            var mask = Mask(N("_Set_RimLightMask"), ModelField.RimMask, nameof(RimBlock.mask), i, N("_Set_RimLightMaskChannel"), 1);
            if (tweak != 0f) { mask ??= ScalarInput.Const(1f); mask.offset += tweak; }
            float Power(string p) => Mathf.Pow(2f, Mathf.Lerp(3f, 0f, Num(N(p), .1f)));
            var rim = new RimBlock
            {
                color = color, mask = mask, order = LightOrder.BeforeLighting, power = Power("_RimLight_Power"), min = inside, max = On(N("_RimLight_FeatherOff")) ? inside : 1f,
                normalStrength = Num(N("_Is_NormalMapToRimLight"), 1f)
            };
            Note(ModelField.Rim, nameof(RimBlock.color), N("_RimLightColor"), i); Note(ModelField.Rim, nameof(RimBlock.power), N("_RimLight_Power"), i); Note(ModelField.RimEdge, nameof(RimBlock.min), N("_RimLight_InsideMask"), i);
            if (On(N("_LightDirection_MaskOn")))
            {
                bool both = On(N("_Add_Antipodean_RimLight"));
                rim.direction = new RimDirectionBlock
                {
                    strength = 1f, range = -2f * Num(N("_Tweak_LightDirection_MaskLevel"), 0f), indirectStrength = both ? 1f : 0f, indirectMin = inside, indirectMax = 1f,
                    indirectColor = both ? Col(N("_Ap_RimLightColor"), Color.white, out _, N("_RimApColorThemeIndex")) : ColorValue.Black
                };
                Note(ModelField.RimDirection, nameof(RimDirectionBlock.strength), N("_LightDirection_MaskOn"), i, "rimSide");
            }
            if (!color.IsBlack || rim.direction != null && !rim.direction.indirectColor.IsBlack) _model.rims.Add(rim);
        }

        /// <summary>The same math as lilToon, so nothing has to be converted.</summary>
        void LilRim(int n)
        {
            string N(string name) => PoiyomiNames.Rim(n, name);
            int i = _model.rims.Count;
            var color = Col(N("_RimColor"), new Color(.66f, .5f, .48f, 1f), out float a, N("_RimLightColorThemeIndex"));
            if (a <= 0f) return;
            float border = Num(N("_RimBorder"), .5f), blur = Num(N("_RimBlur"), .65f);
            var tex = Map(N("_RimColorTex"), TexRole.Color, ModelField.Rim, nameof(RimBlock.map), i);
            var rim = new RimBlock
            {
                color = color, strength = a, blend = PoiyomiBlend.Lil[Mathf.Clamp(Int(N("_RimBlendMode"), 1), 0, 3)], power = Num(N("_RimFresnelPower"), 3.5f), min = Mathf.Clamp01(border - blur / 2f), max = Mathf.Clamp01(border + blur / 2f),
                lit = Num(N("_RimEnableLighting"), 1f), shadowMask = Num(N("_RimShadowMask"), .5f), albedoTint = Num(N("_RimMainStrength"), 0f), normalStrength = Num(N("_RimNormalStrength"), 1f),
                faces = On(N("_RimBackfaceMask"), true) ? FaceSide.Front : FaceSide.Both, fadeWithAlpha = _fades
            };
            if (tex != null && On(N("_RimMaskOnlyMask"))) rim.mask = ScalarInput.From(tex, 0); else { rim.map = tex; rim.mask = AlphaOf(tex); }
            var field = rim.blend == BlendKind.Multiply ? ModelField.RimShade : ModelField.Rim;
            Note(field, nameof(RimBlock.color), N("_RimColor"), i); Note(field, nameof(RimBlock.power), N("_RimFresnelPower"), i); Note(field, nameof(RimBlock.blend), N("_RimBlendMode"), i);
            Note(ModelField.RimEdge, nameof(RimBlock.min), N("_RimBorder"), i); Note(ModelField.RimEdge, nameof(RimBlock.max), N("_RimBlur"), i); Note(ModelField.RimUnlit, nameof(RimBlock.lit), N("_RimEnableLighting"), i);
            Note(field, nameof(RimBlock.shadowMask), N("_RimShadowMask"), i); Note(field, nameof(RimBlock.albedoTint), N("_RimMainStrength"), i);
            float direction = Num(N("_RimDirStrength"), 0f);
            if (direction > 0f)
            {
                float edge = Num(N("_RimIndirBorder"), .5f), soft = Num(N("_RimIndirBlur"), .1f);
                rim.direction = new RimDirectionBlock
                {
                    strength = direction, range = Num(N("_RimDirRange"), 0f), indirectRange = Num(N("_RimIndirRange"), 0f), indirectColor = Col(N("_RimIndirColor"), Color.white, out float other, ""), indirectStrength = other,
                    indirectMin = Mathf.Clamp01(edge - soft / 2f), indirectMax = Mathf.Clamp01(edge + soft / 2f)
                };
                Note(ModelField.RimDirection, nameof(RimDirectionBlock.strength), N("_RimDirStrength"), i); Note(ModelField.RimDirection, nameof(RimDirectionBlock.range), N("_RimDirRange"), i);
                Note(ModelField.RimDirection, nameof(RimDirectionBlock.indirectColor), N("_RimIndirColor"), i);
            }
            _model.rims.Add(rim);
        }

        // ── Emission ──

        void Emissions()
        {
            for (int n = 0; n < 4; n++) if (On("_EnableEmission" + PoiyomiNames.Suffix(n))) Emission(n);
            // When none gives light: the first that is on, but black or without strength; otherwise the first that is off and has been set up.
            foreach (bool off in new[] { false, true })
                for (int n = 0; n < 4; n++)
                {
                    if (_model.emissions.Count > 0 || _model.darkEmission != null) return;
                    int slot = n; string s = PoiyomiNames.Suffix(n);
                    if (On("_EnableEmission" + s) != off) DarkReader.Read(_from, _model, _report, off, off ? e => DarkReader.IsSetUp(e, _from, "_EmissionColor" + s, ColorValue.White) : (System.Func<EmissionBlock, bool>)null, () => Emission(slot, true), "_EnableEmission" + s);
                }
        }

        void Emission(int n, bool dark = false)
        {
            string s = PoiyomiNames.Suffix(n);
            int i = _model.emissions.Count;
            var color = Col("_EmissionColor" + s, Color.white, out float a);
            // Before 10.0 the alpha did nothing.
            float strength = Num("_EmissionStrength" + s, 0f) * (Before10 ? 1f : a);
            if (!dark && (strength <= 0f || color.IsBlack)) return;
            var e = new EmissionBlock
            {
                color = color, map = Map("_EmissionMap" + s, TexRole.Color, ModelField.Emission, nameof(EmissionBlock.map), i), useMapAlpha = true, strength = strength,
                mask = Mask("_EmissionMask" + s, ModelField.EmissionMask, nameof(EmissionBlock.mask), i, "_EmissionMask" + s + "Channel", 0, "_EmissionMaskInvert" + s),
                albedoTint = Num("_EmissionBaseColorAsMap" + s, 0f), fluorescence = Num("_EmissionFluorescence" + s, 0f), blend = On("_EmissionReplace" + n) ? BlendKind.Normal : BlendKind.Add, fadeWithAlpha = _fades
            };
            if (_detected.variant != null && _detected.variant.Contains("World")) e.gi = _source.GlobalIllumination;
            if (On("_EmissionBlinkingEnabled" + s))
            {
                float turns = Num("_EmissiveBlink_Velocity" + s, 4f) / (2f * Mathf.PI);
                e.blink = new BlinkBlock
                {
                    min = Num("_EmissiveBlink_Min" + s, 0f), max = Num("_EmissiveBlink_Max" + s, 1f), frequency = turns, phase = Num("_EmissionBlinkingOffset" + s, 0f) * turns,
                    wave = Int("_EmissiveBlink_Mode" + s) == 1 ? BlinkWave.Square : BlinkWave.Sine
                };
                Note(ModelField.EmissionBlink, nameof(BlinkBlock.frequency), "_EmissiveBlink_Velocity" + s, i);
            }
            Note(ModelField.Emission, nameof(EmissionBlock.color), "_EmissionColor" + s, i); Note(ModelField.Emission, nameof(EmissionBlock.strength), "_EmissionStrength" + s, i);
            _model.emissions.Add(e);

            UnknownIf(On("_ScrollingEmission" + s), "emissionScroll", "_ScrollingEmission" + s);
            UnknownIf(On("_EmissionCenterOutEnabled" + s), "emissionCenterOut", "_EmissionCenterOutEnabled" + s);
            UnknownIf(On("_EnableGITDEmission" + s), "emissionInDark", "_EnableGITDEmission" + s);
            UnknownIf(On("_EmissionHueShiftEnabled" + s) && (Num("_EmissionHueShift" + s, 0f) != 0f || Num("_EmissionHueShiftSpeed" + s, 0f) != 0f || Num("_EmissionSaturation" + s, 0f) != 0f), "effectHue", "_EmissionHueShiftEnabled" + s);
            Global("_EmissionMask" + n + "GlobalMask");
        }

        // ── Outline ──

        void Outline()
        {
            float width = Num("_LineWidth", 1f) * .01f;
            if (!On("_EnableOutlines") || width <= 0f) return;
            var o = _model.outline = new OutlineBlock
            {
                width = width, space = Int("_OutlineSpace") == 1 ? OutlineSpace.World : OutlineSpace.Object,
                mask = Mask("_OutlineMask", ModelField.OutlineMask, nameof(OutlineBlock.mask), channel: "_OutlineMaskChannel", sampler: Sampler.Repeat),
                vertexWidth = (VertexChannel)Mathf.Clamp(Int("_OutlineVertexColorMask"), 0, 4), vertexNormal = On("_OutlineUseVertexColorNormals"),
                color = Col("_LineColor", new Color(.79f, .77f, .87f, 1f), out _), map = Map("_OutlineTexture", TexRole.Color, ModelField.OutlineMap, nameof(OutlineBlock.map)), albedoTint = Num("_OutlineTintMix", 0f),
                lit = On("_OutlineLit", true) ? 1f : 0f, hideZeroWidth = On("_OutlineClipAtZeroWidth", true)
            };
            Note(ModelField.Outline, nameof(OutlineBlock.width), "_LineWidth"); Note(ModelField.Outline, nameof(OutlineBlock.color), "_LineColor"); Note(ModelField.OutlineUnlit, nameof(OutlineBlock.lit), "_OutlineLit");
            if (o.albedoTint > 0f) Note(ModelField.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineTintMix");
            if (o.vertexWidth != VertexChannel.None) Note(ModelField.OutlineVertexColor, nameof(OutlineBlock.vertexWidth), "_OutlineVertexColorMask", code: Num("_OutlineVertexColorMaskStrength", 1f) < 1f ? "vertexStrength" : null);
            if (o.vertexNormal) Note(ModelField.OutlineVertexColor, nameof(OutlineBlock.vertexNormal), "_OutlineUseVertexColorNormals");
            if (On("_OutlineFixedSize", true))
            {
                o.nearFade = Num("_OutlineFixWidth", .5f); o.nearFadeDistance = Num("_OutlinesMaxDistance", 1f);
                Note(ModelField.Outline, nameof(OutlineBlock.nearFade), "_OutlineFixWidth"); Note(ModelField.Outline, nameof(OutlineBlock.nearFadeDistance), "_OutlinesMaxDistance");
            }
            float push = Num("_Offset_Z", 0f);
            if (push != 0f)
            {
                // Here it is a depth. In meters that is another length at every distance; this is the one at 1 m with a near plane of 5 cm.
                o.depthOffset = push * .002f;
                Note(ModelField.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_Offset_Z", code: "depthUnit");
            }
            if (On("_OutlineHueShift")) OutlineAdjust(o);
            if (!Before10 && On("_OutlineHighlightEnabled"))
            {
                float border = Num("_OutlineHighlightBorder", .85f), blur = Num("_OutlineHighlightBlur", .1f);
                o.highlight = new OutlineHighlightBlock
                {
                    color = Col("_OutlineHighlightColor", new Color(1f, .48f, 0f, 1f), out float a), strength = a, min = Mathf.Clamp01(border - blur / 2f), max = Mathf.Clamp01(border + blur / 2f),
                    multiplyMap = On("_OutlineHighlightApplyTex"), receiveShadow = On("_OutlineHighlightReceiveShadow")
                };
                Note(ModelField.Outline, nameof(OutlineBlock.highlight), "_OutlineHighlightColor");
            }
            StencilBlock main = _model.surface.stencil, line = Stencil("_OutlineStencil");
            if (!PoiyomiModes.Same(main, line)) o.stencil = line ?? new StencilBlock();
            UnknownIf(Int("_OutlineExpansionMode", 1) > 1, "outlineMode", "_OutlineExpansionMode");
            UnknownIf(Num("_OutlineEmission", 0f) > 0f, "outlineEmission", "_OutlineEmission");
            UnknownIf(On("_OutlineAlphaDistanceFade"), "outlineFade", "_OutlineAlphaDistanceFade");
        }

        void OutlineAdjust(OutlineBlock o)
        {
            var adjust = new AdjustBlock();
            void Add(ColorOp op) { if (op != null) adjust.ops.Add(op); }
            float hue = Num("_OutlineHue", 0f);
            UnknownIf(Num("_OutlineHueOffsetSpeed", 0f) != 0f, "hueSpeed", "_OutlineHueOffsetSpeed");
            if (Int("_OutlineSaturationMethod", 1) == 0)
            {
                // As in lilToon, also in the order.
                Add(Step(ColorOpKind.Gamma, Num("_OutlineGamma", 1f)));
                if (hue != 0f) Add(new ColorOp { kind = ColorOpKind.HueHsv, amount = hue * 360f });
                Add(Step(ColorOpKind.SaturationHsv, Num("_OutlineSaturation", 1f))); Add(Step(ColorOpKind.Brightness, Num("_OutlineValue", 1f)));
            }
            else
            {
                if (hue != 0f) Add(new ColorOp { kind = Int("_OutlineHueShiftColorSpace") == 0 ? ColorOpKind.HueOklab : ColorOpKind.HueHsv, amount = hue * 360f });
                Add(Step(ColorOpKind.SaturationLuma, 1f + Num("_OutlineSaturation", 0f))); Add(Step(ColorOpKind.Brightness, 1f + Num("_OutlineBrightness", 0f))); Add(Step(ColorOpKind.Gamma, Num("_OutlineGamma", 1f)));
            }
            if (adjust.ops.Count == 0) return;
            o.adjust = adjust;
            Note(ModelField.OutlineMap, nameof(OutlineBlock.adjust), "_OutlineHueShift");
        }

        // ── Other effects ──

        void Effects()
        {
            if (On("_BacklightEnabled")) Backlight();
            if (On("_GlitterEnable")) Glitter();
            if (On("_EnableDissolve")) Dissolve();
            if (On("_FXProximityColor")) Proximity();
            if (_detected.variant != null && _detected.variant.Contains("Grab Pass")) Refraction();
            if (_detected.variant != null && _detected.variant.Contains("Lil Fur")) Fur();
            if (On("_EnableUDIMDiscardOptions")) Udim();
        }

        void Backlight()
        {
            var color = Col("_BacklightColor", new Color(.85f, .8f, .7f, 1f), out float a);
            float border = Num("_BacklightBorder", .65f), blur = Num("_BacklightBlur", .05f), strength = Before10 ? 1f : a;
            if (strength <= 0f || color.IsBlack) return;
            _model.backlight = new BacklightBlock
            {
                color = color, map = Map("_BacklightColorTex", TexRole.Color, ModelField.Backlight, nameof(BacklightBlock.map)), strength = strength, min = Mathf.Clamp01(border - blur / 2f), max = Mathf.Clamp01(border + blur / 2f),
                directivity = Num("_BacklightDirectivity", 5f), viewStrength = Num("_BacklightViewStrength", 1f), normalStrength = Num("_BacklightNormalStrength", 1f), albedoTint = Num("_BacklightMainStrength", 0f),
                receiveShadow = On("_BacklightReceiveShadow", true), faces = On("_BacklightBackfaceMask", true) ? FaceSide.Front : FaceSide.Both
            };
            Note(ModelField.Backlight, nameof(BacklightBlock.color), "_BacklightColor"); Note(ModelField.Backlight, nameof(BacklightBlock.min), "_BacklightBorder"); Note(ModelField.Backlight, nameof(BacklightBlock.max), "_BacklightBlur");
            Note(ModelField.Backlight, nameof(BacklightBlock.directivity), "_BacklightDirectivity");
        }

        /// <summary>From 10.0 on mode 1 is the glitter of lilToon. The others sparkle by another formula, so only size, density and color fit.</summary>
        void Glitter()
        {
            bool same = !Before10 && Int("_GlitterMode") == 1;
            float frequency = Num("_GlitterFrequency", 300f), size = Num("_GlitterSize", .3f);
            _model.glitter = new GlitterBlock
            {
                color = Col("_GlitterColor", Color.white, out _), map = Map("_GlitterColorMap", TexRole.Color, ModelField.Glitter, nameof(GlitterBlock.map)), strength = Num(same ? "_GlitterLinearBrightness" : "_GlitterBrightness", 3f),
                // In mode 1 the size is already a square, as in lilToon.
                uv = UvOf(Int("_GlitterUV")), density = new Vector2(frequency, frequency), size = same ? Mathf.Sqrt(Mathf.Max(size, 0f)) : size, contrast = same ? Num("_GlitterLinearContrast", 50f) : Num("_GlitterContrast", 300f) / 6f,
                blinkSpeed = same ? Num("_GlitterLinearSpeed", .25f) : Num("_GlitterSpeed", 10f) / 40f, colorRandomness = On("_GlitterRandomColors") ? 1f : 0f, lit = Num("_GlitterScaleWithLighting", 0f),
                shadowMask = Num("_GlitterHideInShadow", 0f), albedoTint = Num("_GlitterUseSurfaceColor", 0f), fadeWithAlpha = _fades
            };
            Note(ModelField.Glitter, nameof(GlitterBlock.color), "_GlitterColor", code: same ? null : "glitterClose"); Note(ModelField.Glitter, nameof(GlitterBlock.density), "_GlitterFrequency"); Note(ModelField.Glitter, nameof(GlitterBlock.size), "_GlitterSize");
            Note(ModelField.Glitter, nameof(GlitterBlock.strength), same ? "_GlitterLinearBrightness" : "_GlitterBrightness");
            UnknownIf(Tex("_GlitterMask", TexRole.Data) != null, "glitterMask", "_GlitterMask");
            UnknownIf(Tex("_GlitterTexture", TexRole.Color) != null, "glitterShape", "_GlitterTexture");
            Global("_GlitterMaskGlobalMask");
        }

        void Dissolve()
        {
            var map = Mask("_DissolveNoiseTexture", ModelField.Dissolve, nameof(DissolveBlock.map), invert: "_DissolveInvertNoise");
            if (Int("_DissolveType", 1) != 1 || map?.tex == null) { Unknown("dissolveShape", "_DissolveType"); return; }
            Col("_DissolveTextureColor", Color.white, out float a);
            bool edge = On("_DissolveEdgeEnabled");
            _model.dissolve = new DissolveBlock
            {
                map = map, amount = Num("_DissolveAlpha", 0f), edgeWidth = edge ? Num("_DissolveEdgeWidth", .1f) : 0f, edgeColor = edge ? Col("_DissolveEdgeColor", Color.white, out _) * Num("_DissolveEdgeEmission", 1f) : ColorValue.Black
            };
            Note(ModelField.Dissolve, nameof(DissolveBlock.amount), "_DissolveAlpha"); Note(ModelField.Dissolve, nameof(DissolveBlock.edgeColor), "_DissolveEdgeColor"); Note(ModelField.Dissolve, nameof(DissolveBlock.edgeWidth), "_DissolveEdgeWidth");
            // What is dissolved can turn into another look instead of disappearing.
            UnknownIf(a > 0f, "dissolveInto", "_DissolveTextureColor");
            UnknownIf(Tex("_DissolveMask", TexRole.Data) != null, "dissolveMask", "_DissolveMask");
            UnknownIf(Before10 ? Tex("_DissolveDetailNoise", TexRole.Data) != null : On("_DissolveDetailNoiseEnabled"), "dissolveDetail", "_DissolveDetailNoise");
            UnknownIf(Before10 ? Num("_ContinuousDissolve", 0f) != 0f : On("_ContinuousDissolveEnabled"), "dissolveMotion", "_ContinuousDissolve");
        }

        /// <summary>The color is multiplied by one of two colors, depending on the distance. The model fades to one color instead, which is the same for black.</summary>
        void Proximity()
        {
            ColorValue near = Col("_FXProximityColorMinColor", Color.black, out _), far = Col("_FXProximityColorMaxColor", Color.white, out _);
            float from = Num("_FXProximityColorMinDistance", 0f), to = Num("_FXProximityColorMaxDistance", 1f);
            bool nearIsDark = near.Luma <= far.Luma;
            var dark = nearIsDark ? near : far; var light = nearIsDark ? far : near;
            if (dark.Equals(light)) return;
            _model.distanceFade = new DistanceFadeBlock { start = nearIsDark ? to : from, end = nearIsDark ? from : to, color = dark };
            Note(ModelField.DistanceFade, nameof(DistanceFadeBlock.color), nearIsDark ? "_FXProximityColorMinColor" : "_FXProximityColorMaxColor", code: dark.IsBlack && light.Equals(ColorValue.White) ? null : "distanceTint");
            Note(ModelField.DistanceFade, nameof(DistanceFadeBlock.start), nearIsDark ? "_FXProximityColorMaxDistance" : "_FXProximityColorMinDistance");
            Note(ModelField.DistanceFade, nameof(DistanceFadeBlock.end), nearIsDark ? "_FXProximityColorMinDistance" : "_FXProximityColorMaxDistance");
        }

        void Refraction()
        {
            if (!On("_EnableGrabpass", true) || !On("_RefractionEnabled", true) && !On("_EnableBlur")) return;
            float ior = On("_RefractionEnabled", true) ? Num("_RefractionIndex", 1.333333f) : 1f;
            _model.refraction = new RefractionBlock
            {
                // (ior − 1) × (1 − N·V) × pow(1 − N·V, power) × normal, and less from far away.
                strength = ior - 1f, fresnelPower = 1f + Num("_RefractionFresnelPower", 0f), color = Col("_GrabpassColor", Color.white, out _) * Num("_GrabPassBrightness", 1f), blur = On("_EnableBlur") ? Num("_GrabBlurDistance", 0f) : 0f, ior = ior
            };
            Note(ModelField.Refraction, nameof(RefractionBlock.strength), "_RefractionIndex", code: "refractionClose"); Note(ModelField.Refraction, nameof(RefractionBlock.color), "_GrabpassColor");
            Note(ModelField.Refraction, nameof(RefractionBlock.blur), "_GrabBlurDistance", code: On("_EnableBlur") ? "refractionClose" : null);
            UnknownIf(On("_GrabPixelationEnabled") || On("_GrabRampEnabled"), "grabEffects", "_GrabPixelationEnabled");
        }

        void Fur()
        {
            Vector4 v = Vec("_FurVector", new Vector4(0f, 0f, 1f, .02f));
            var mask = Map("_FurMask", TexRole.Data, ModelField.Fur, nameof(FurBlock.mask), sampler: Sampler.Repeat);
            var oldLength = Before10 ? Map("_FurLengthMask", TexRole.Data, ModelField.Fur, nameof(FurBlock.lengthMask), sampler: Sampler.Repeat) : null;
            ScalarInput Channel(string property)
            {
                int c = Int(property, 4);
                return mask == null || c > 3 ? null : ScalarInput.From(mask, c);
            }
            var noise = Map("_FurNoiseMask", TexRole.Data, ModelField.Fur, nameof(FurBlock.noise), sampler: Sampler.Repeat);
            var fur = _model.fur = new FurBlock
            {
                length = v.w, direction = new Vector3(v.x, v.y, v.z + .001f).normalized, directionMap = Map("_FurVectorTex", TexRole.Normal, ModelField.Fur, nameof(FurBlock.directionMap), sampler: Sampler.Repeat), directionStrength = Num("_FurVectorScale", 1f),
                lengthMask = oldLength != null ? ScalarInput.From(oldLength, 0) : Before10 ? null : Channel("_FurLengthChannel"), mask = !Before10 ? Channel("_FurAlphaChannel") : mask == null ? null : ScalarInput.From(mask, 0),
                noise = noise == null ? null : ScalarInput.From(noise, 0), gravity = Num("_FurGravity", .25f), randomize = Mathf.Clamp01(Num("_FurRandomize", 0f)), occlusion = Num("_FurAO", 0f), density = Mathf.Clamp(Int("_FurLayerNum", 2), 1, 3)
            };
            // The direction is not normalized in the shader: a longer vector is longer fur.
            fur.length *= new Vector3(v.x, v.y, v.z + .001f).magnitude;
            Note(ModelField.Fur, nameof(FurBlock.length), "_FurVector"); Note(ModelField.Fur, nameof(FurBlock.gravity), "_FurGravity"); Note(ModelField.Fur, nameof(FurBlock.density), "_FurLayerNum");
            UnknownIf(On("_FurWindEnabled"), "furWind", "_FurWindEnabled");
        }

        void Udim()
        {
            var u = new UdimDiscardBlock { uv = UvOf(Mathf.Clamp(Int("_UDIMDiscardUV"), 0, 3)), perPixel = Int("_UDIMDiscardMode") == 1 };
            for (int row = 0; row < 4; row++) for (int column = 0; column < 4; column++) u.hidden[row * 4 + column] = On("_UDIMDiscardRow" + row + "_" + column);
            UnknownIf(On("_EnableUDIMFaceDiscardOptions"), "udimFaces", "_EnableUDIMFaceDiscardOptions");
            if (!u.hidden.Contains(true)) return;
            _model.udim = u;
            Note(ModelField.Udim, nameof(UdimDiscardBlock.hidden), "_EnableUDIMDiscardOptions");
        }

        // ── What nothing above looked at ──

        static readonly (string id, string property)[] s_unsupported =
        {
            ("audioLink", "_EnableAudioLink"), ("distortion", "_EnableDistortion"), ("cubemapOverlay", "_CubeMapEnabled"), ("environmentRim", "_EnableEnvironmentalRim"), ("flipbook", "_EnableFlipbook"), ("flipbook", "_EnableFlipbook1"),
            ("skin", "_PoiSkinEnabled"), ("pathing", "_EnablePathing"), ("mirror", "_EnableMirrorOptions"), ("textOverlay", "_TextEnabled"), ("internalParallax", "_PoiInternalParallax"), ("video", "_VideoEffectsEnable"),
            ("voronoi", "_VoronoiEnabled"), ("truchet", "_EnableTruchet"), ("audioLinkDecal", "_EnableALDecal"), ("audioLinkDecal", "_EnableVolumeColor"), ("vertexMotion", "_VertexManipulationsEnabled"),
            ("vertexMotion", "_VertexLookAtEnabled"), ("vertexMotion", "_VertexGlitchingEnabled"), ("blackLight", "_BlackLightMaskingEnabled"), ("postProcess", "_PostProcess"), ("beatSaber", "_BSSEnabled"),
            ("depthBulge", "_EnableDepthBulge"), ("touchGlow", "_EnableTouchGlow")
        };

        void Rest()
        {
            foreach (var (id, property) in s_unsupported) UnknownIf(On(property), id, property);
        }
    }
}
