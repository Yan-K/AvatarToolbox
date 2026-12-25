using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>VRChat's shaders → model. Toon Standard samples every texture with its own ST on the raw UV and switches its parts on with keywords; the mobile shaders use the ST of _MainTex for everything.
    /// All of them multiply by the vertex color, Toon Standard only with its switch.</summary>
    internal sealed class VRChatReader
    {
        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly UnityReader r;
        readonly ReadResult _result;

        public VRChatReader(IMaterialAccess source, ReadResult result) { s = source; m = result.model; _result = result; r = new UnityReader(source, result); }

        void Note(F field, string member, string property, int index = -1, string code = null) => r.Note(field, member, property, index, code);
        void Feature(string id, string property) => m.extra.unsupported.Add(new FeatureNote { id = id, property = property });

        /// <summary>A texture with its own ST on the raw UV; null when the slot is empty.</summary>
        TexInput Own(string property, TexRole role, UvSource uv = UvSource.Uv0)
        {
            var tex = s.GetTexture(property, role, UvBase.Raw, true);
            if (tex == null) return null;
            tex.uv = uv;
            if (!tex.transform.IsIdentity) Note(F.TexOwnTiling, null, property + "_ST");
            if (uv != UvSource.Uv0) Note(F.TexUvSet, null, property);
            return tex;
        }

        /// <summary>One channel of a slot that picks it, times scale; white where the slot is empty or its file is gone.</summary>
        ScalarInput Channel(string texture, string channel, int fallback, float scale = 1f, float offset = 0f)
        {
            var tex = Own(texture, TexRole.Data);
            if (tex == null || tex.IsMissing) return ScalarInput.Const(scale + offset);
            return ScalarInput.From(tex, Mathf.Clamp(s.GetInt(channel, fallback), 0, 3), scale, offset);
        }

        /// <summary>A mask that is white everywhere is none.</summary>
        static ScalarInput Mask(ScalarInput v) => v.IsConstant && v.Constant >= 1f ? null : v;

        void Surface(string cull, int standard)
        {
            var sf = m.surface;
            sf.mode = SurfaceMode.Opaque; sf.zWrite = true;
            if (cull != null)
            {
                sf.cull = (CullMode)Mathf.Clamp(s.GetInt(cull, 2), 0, 2);
                if (sf.cull != CullMode.Back) Note(F.SurfaceCull, nameof(SurfaceBlock.cull), cull);
            }
            sf.castShadow = s.PassEnabled("ShadowCaster");
            Blending.Coverage(sf, s, known: false);
            r.Queue(s.RenderQueue < 0 ? 0 : s.RenderQueue - standard);
        }

        void VertexColor(bool on, string property)
        {
            if (!on) return;
            m.baseColor.vertexColor = 1f;
            Note(F.BaseVertexColor, nameof(BaseBlock.vertexColor), property);
        }

        // ── Toon Standard ──

        public void ToonStandard()
        {
            bool specular = s.Keyword("USE_SPECULAR"), matcap = s.Keyword("USE_MATCAP"), detail = s.Keyword("USE_DETAIL_MAPS"), normals = s.Keyword("USE_NORMAL_MAPS"),
                occlusion = s.Keyword("USE_OCCLUSION_MAP"), audioLink = s.Keyword("USE_AUDIOLINK"), rim = s.Keyword("USE_RIMLIGHT"), hue = s.Keyword("USE_HUE_SHIFT"), colorMask = s.Keyword("USE_COLOR_MASK");
            Surface("_Culling", 2000);
            m.surface.alphaToMaskUnset = false;                    // its passes have it switched off
            r.Base("_MainTex", "_Color");
            VertexColor(s.GetFloat("_VertexColor", 0f) != 0f, "_VertexColor");
            if (hue) Hue(detail);
            if (colorMask && s.GetTexture("_ColorMask", TexRole.Data, UvBase.Raw, false)?.texture != null) Feature("colorMask", "_ColorMask");
            Light();
            if (normals) Normals(detail);
            if (specular) Specular();
            if (occlusion) Occlusion();
            if (detail) Detail();
            if (matcap) Matcap();
            if (rim) Rim();
            Emission();
            if (s.Has("_OutlineThickness")) Outline();
            if (audioLink) Feature("audioLink", null);
        }

        /// <summary>A turn around the gray axis, in radians, after the color is multiplied in (q6 §6.4).</summary>
        void Hue(bool detail)
        {
            float angle = s.GetFloat("_HueShift", 0f);
            if (Mathf.Abs(angle) > 1e-5f)
            {
                var b = m.baseColor;
                b.adjust = new AdjustBlock { mask = Mask(Channel("_HueShiftMask", "_HueShiftMaskChannel", 1)) };
                b.adjust.ops.Add(new ColorOp { kind = ColorOpKind.HueGrayAxis, amount = angle * Mathf.Rad2Deg });
                // The model turns the texture before the color is multiplied in; only a gray color gives the same.
                var c = b.color;
                Note(F.BaseAdjust, nameof(BaseBlock.adjust), "_HueShift", -1, c.r == c.g && c.g == c.b ? null : "adjustTint");
            }
            if (detail && s.GetFloat("_DetailHueShift", 0f) != 0f) Feature("effectHue", "_DetailHueShift");
            if (s.GetFloat("_EmissionHueShift", 0f) != 0f) Feature("effectHue", "_EmissionHueShift");
        }

        /// <summary>diffuse = albedo · ((lerp(albedo · tint, 1, b) · light) + ambient L0), b = min(1, ramp(h) + boost); no shadows are received (q6 §6.3).</summary>
        void Light()
        {
            var l = m.lighting;
            l.model = LightingModel.Toon;
            l.indirectFlatten = 1f;
            l.receiveShadow = 0f;
            Note(F.LightingFlat, nameof(LightingBlock.indirectFlatten), null);
            if (s.GetFloat("_LimitBrightness", 1f) != 0f) { l.max = 1f; Note(F.LightingMinMax, nameof(LightingBlock.max), "_LimitBrightness"); }
            float min = s.GetFloat("_MinBrightness", 0f);
            // Added as albedo × min, not a lower limit.
            if (min > 0f) { l.min = min; Note(F.LightingMinMax, nameof(LightingBlock.min), "_MinBrightness", -1, "minLight"); }
            Ramp();
        }

        void Ramp()
        {
            float boost = Mathf.Clamp01(s.GetFloat("_ShadowBoost", 0f)), tint = Mathf.Clamp01(s.GetFloat("_ShadowAlbedo", 0.5f));
            var map = s.GetTexture("_Ramp", TexRole.Color, UvBase.Raw, true);
            var row = map == null || map.IsMissing ? Enumerable.Repeat(Color.white, RampMath.Width).ToArray() : VRChatShared.Row(map.texture, map.transform.tiling, map.transform.offset);
            var shade = new ToonShadeBlock();
            if (row == null)
            {
                shade.steps.Add(new ShadeStep { min = 0.45f, max = 0.55f, color = ColorValue.Gray(tint), receiveShadow = 0f });
                shade.selfTint = 1f;
                m.shade = shade;
                Note(F.ShadeRamp, nameof(ToonShadeBlock.ramp), "_Ramp", -1, "rampUnread");
                return;
            }
            for (int i = 0; i < row.Length; i++) row[i] = new Color(Mathf.Min(1f, row[i].r + boost), Mathf.Min(1f, row[i].g + boost), Mathf.Min(1f, row[i].b + boost), 1f);
            // Nothing darker than the lit side: the light is all there is.
            if (row.All(c => c.r > 0.999f && c.g > 0.999f && c.b > 0.999f))
            {
                m.lighting.model = LightingModel.Flat;
                Note(F.LightingFlat, null, "_Ramp");
                return;
            }
            m.shade = shade;
            if (tint <= 1e-4f)
            {
                shade.ramp = new RampInput { samples = row, map = map, receiveShadow = 0f };
                Note(F.ShadeRamp, nameof(ToonShadeBlock.ramp), "_Ramp");
                return;
            }
            // lerp(albedo · tint, 1, b) = lerp(1, albedo · tint, 1 − b): a shadow of the base color times the tint, as deep as the ramp is dark.
            var fit = RampMath.FindSteps(row, 1);
            var step = fit.steps.Count > 0 ? fit.steps[0] : new ShadeStep { min = 2f, max = 2f, color = fit.lit };
            float dark = fit.steps.Count > 0 ? step.color.Luma * fit.lit.Luma : fit.lit.Luma;
            shade.steps.Add(new ShadeStep { min = step.min, max = step.max, color = ColorValue.Gray(tint), strength = Mathf.Clamp01(1f - dark), receiveShadow = 0f });
            shade.selfTint = 1f;
            _result.report.Add(new ReportEntry { field = F.ShadeRamp, member = nameof(ToonShadeBlock.ramp), property = "_Ramp", index = -1, grade = Grade.Approx, code = "rampSteps", args = new[] { "1" } });
            Note(F.ShadeColorAlbedo, nameof(ShadeStep.color), "_ShadowAlbedo");
        }

        void Normals(bool detail)
        {
            var map = Own("_BumpMap", TexRole.Normal);
            if (map != null && !map.IsMissing)
            {
                r.Normals().first = new NormalLayer { map = map, scale = s.GetFloat("_BumpScale", 1f) };
                Note(F.NormalMap, nameof(NormalLayer.map), "_BumpMap");
                Note(F.NormalMap, nameof(NormalLayer.scale), "_BumpScale");
            }
            if (!detail) return;
            var second = Own("_DetailNormalMap", TexRole.Normal, DetailUv());
            if (second == null || second.IsMissing) return;
            // The mask multiplies the strength; blended like BlendNormals.
            var block = r.Normals();
            block.second = new NormalLayer { map = second, scale = s.GetFloat("_DetailNormalMapScale", 1f), mask = Mask(DetailMask()) };
            block.secondBlend = NormalBlend.Whiteout;
            block.secondMaskLerp = false;
            Note(F.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
            Note(F.NormalSecond, nameof(NormalLayer.scale), "_DetailNormalMapScale");
        }

        UvSource DetailUv() => s.GetInt("_DetailUV", 0) == 1 ? UvSource.Uv1 : UvSource.Uv0;

        /// <summary>Always on the first UV set.</summary>
        ScalarInput DetailMask() => Channel("_DetailMask", "_DetailMaskChannel", 3);

        /// <summary>metallic = map · strength; smoothness = gloss · strength; F0 of non-metals = .16 · (gloss · reflectance)².</summary>
        void Specular()
        {
            var p = m.pbr = new PbrBlock { workflow = PbrWorkflow.Metallic, specularAA = true };
            p.metallic = Channel("_MetallicMap", "_MetallicMapChannel", 0, s.GetFloat("_MetallicStrength", 0f));
            p.metallic.sourceProperty = "_MetallicStrength";
            p.smoothness = Channel("_GlossMap", "_GlossMapChannel", 3, s.GetFloat("_GlossStrength", 0.5f));
            p.smoothness.sourceProperty = "_GlossStrength";
            float reflectance = Mathf.Clamp01(s.GetFloat("_Reflectance", 0.5f));
            p.reflectance = 0.16f * reflectance * reflectance;
            Note(F.PbrMetallic, nameof(PbrBlock.metallic), "_MetallicStrength");
            Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_GlossStrength");
            Note(F.PbrReflectance, nameof(PbrBlock.reflectance), "_Reflectance", -1, p.smoothness.IsConstant ? null : "glossReflectance");
            // The sharpness makes a hard highlight of it.
            if (s.GetFloat("_SpecularSharpness", 0f) > 0f) Note(F.PbrHighlight, nameof(PbrBlock.highlight), "_SpecularSharpness", -1, "highlightClose");
        }

        void Occlusion()
        {
            float strength = Mathf.Clamp01(s.GetFloat("_OcclusionStrength", 1f));
            var ao = Channel("_OcclusionMap", "_OcclusionMapChannel", 1, strength, 1f - strength);
            if (ao.IsConstant) return;
            m.occlusion = ao;
            ao.sourceProperty = "_OcclusionStrength";
            // The ramp is multiplied by it as well: it darkens direct light too.
            Note(F.Occlusion, null, "_OcclusionMap", -1, "aoAsShadow");
        }

        void Detail()
        {
            var tex = Own("_DetailAlbedoMap", TexRole.Color, DetailUv());
            if (tex == null || tex.IsMissing) return;
            int mode = s.GetInt("_DetailMode", 0);
            m.detail = new DetailBlock
            {
                albedo = tex, mask = Mask(DetailMask()),
                mode = mode == 1 ? DetailMode.Add : mode == 2 ? DetailMode.Multiply : mode == 3 ? DetailMode.X2Srgb : DetailMode.AlphaBlend
            };
            Note(F.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap");
            Note(F.DetailAlbedo, nameof(DetailBlock.mode), "_DetailMode");
        }

        /// <summary>Added to or multiplied into the base color before light, with the world's up (q6 §6.3).</summary>
        void Matcap()
        {
            var map = s.GetTexture("_Matcap", TexRole.Color, UvBase.Raw, false);
            float strength = s.GetFloat("_MatcapStrength", 1f);
            if (map == null || map.IsMissing) { if (strength > 0f) Feature("matcapNoTexture", "_Matcap"); return; }
            map.uv = UvSource.MatCap;
            bool multiply = s.GetInt("_MatcapType", 0) == 1;
            m.matcaps.Add(new MatcapBlock
            {
                map = map, strength = strength, useMapAlpha = false, mask = Mask(Channel("_MatcapMask", "_MatcapMaskChannel", 0)),
                blend = multiply ? BlendKind.Multiply : BlendKind.Add, order = LightOrder.BeforeLighting, lit = 1f, up = MatcapUp.World
            });
            Note(F.Matcap, nameof(MatcapBlock.map), "_Matcap", 0);
            Note(F.Matcap, nameof(MatcapBlock.strength), "_MatcapStrength", 0);
            Note(F.MatcapBefore, nameof(MatcapBlock.order), "_MatcapType", 0);
        }

        /// <summary>smoothstep(1 − R − K, 1 − R + K, 1 − |N·V|) · intensity · color · (environmental ? light + ambient : 1) · lerp(1, albedo, tint).</summary>
        void Rim()
        {
            float range = s.GetFloat("_RimRange", 0.3f), soft = s.GetFloat("_RimSharpness", 0.1f);
            var rim = new RimBlock
            {
                color = s.GetColor("_RimColor", ColorValue.White, out _), strength = s.GetFloat("_RimIntensity", 0.5f), power = 1f, min = 1f - range - soft, max = 1f - range + soft,
                curve = EdgeCurve.Smoothstep, lit = s.GetFloat("_RimEnvironmental", 0f) != 0f ? 1f : 0f, albedoTint = Mathf.Clamp01(s.GetFloat("_RimAlbedoTint", 0f))
            };
            if (rim.color.IsBlack || rim.strength <= 0f) return;
            m.rims.Add(rim);
            Note(F.Rim, nameof(RimBlock.color), "_RimColor", 0);
            Note(F.Rim, nameof(RimBlock.strength), "_RimIntensity", 0);
            Note(F.RimEdge, nameof(RimBlock.min), "_RimRange", 0);
            if (rim.lit == 0f) Note(F.RimUnlit, nameof(RimBlock.lit), "_RimEnvironmental", 0);
        }

        void Emission()
        {
            var color = s.GetColor("_EmissionColor", ColorValue.Black, out _);
            float strength = Mathf.Max(0f, s.GetFloat("_EmissionStrength", 1f));
            if ((color * strength).IsBlack) r.Dark(null, "_EmissionColor", () => Add(color, strength)); else Add(color * strength, 1f);

            void Add(ColorValue c, float k)
            {
                var map = Own("_EmissionMap", TexRole.Color, s.GetInt("_EmissionUV", 0) == 1 ? UvSource.Uv1 : UvSource.Uv0);
                m.emissions.Add(new EmissionBlock { color = c, map = map, strength = k, gi = s.GlobalIllumination });
                Note(F.Emission, nameof(EmissionBlock.color), "_EmissionColor", 0);
                if (map != null) Note(F.Emission, nameof(EmissionBlock.map), "_EmissionMap", 0);
            }
        }

        /// <summary>Thickness in cm along the normal, in world space; color = lerp(color, albedo, from albedo), without light. The mask is read at the raw UV: its ST does nothing.</summary>
        void Outline()
        {
            float thickness = s.GetFloat("_OutlineThickness", 0.05f);
            if (thickness <= 0f) return;
            var o = m.outline = new OutlineBlock { width = thickness * 0.01f, space = OutlineSpace.World, color = s.GetColor("_OutlineColor", ColorValue.Black, out _), albedoTint = Mathf.Clamp01(s.GetFloat("_OutlineFromAlbedo", 0f)), lit = 0f };
            var tex = s.GetTexture("_OutlineMask", TexRole.Data, UvBase.Raw, false);
            if (tex != null && !tex.IsMissing) { o.mask = ScalarInput.From(tex, Mathf.Clamp(s.GetInt("_OutlineMaskChannel", 0), 0, 3)); Note(F.OutlineMask, nameof(OutlineBlock.mask), "_OutlineMask"); }
            Note(F.Outline, nameof(OutlineBlock.width), "_OutlineThickness");
            Note(F.OutlineUnlit, nameof(OutlineBlock.lit), null);
            var c = o.color;
            bool white = c.r >= 0.999f && c.g >= 0.999f && c.b >= 0.999f;
            // All from the albedo: the model's color times the albedo, so white.
            if (o.albedoTint >= 1f) o.color = ColorValue.White;
            if (o.albedoTint > 0f) Note(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_OutlineFromAlbedo", -1, o.albedoTint < 1f && !white ? "outlineTint" : null);
            else Note(F.Outline, nameof(OutlineBlock.color), "_OutlineColor");
        }

        // ── The mobile shaders ──

        public void Mobile(string variant)
        {
            switch (variant)
            {
                case VRChatToonLit.StandardLite: StandardLite(); return;
                case VRChatToonLit.Additive: case VRChatToonLit.Multiply: case VRChatToonLit.AlphaBlended: Particle(variant); return;
                case VRChatToonLit.SpritesDefault: case VRChatToonLit.SpritesDiffuse: Sprite(variant == VRChatToonLit.SpritesDiffuse); return;
            }
            // Toon Lit, MatCap Lit, Lightmapped, Diffuse and the bumped ones: the main texture times the vertex color.
            Surface(null, 2000);
            r.Base("_MainTex", s.Has("_Color") ? "_Color" : null);
            var l = m.lighting;
            switch (variant)
            {
                case VRChatToonLit.Lightmapped:
                    // Without a lightmap it is drawn without light, and without vertex color.
                    l.model = LightingModel.Unlit; l.unlit = 1f;
                    return;
                case VRChatToonLit.ToonLit: case VRChatToonLit.MatcapLit:
                    // light · attenuation + ambient L0, without N·L.
                    l.model = LightingModel.Flat; l.indirectFlatten = 1f;
                    Note(F.LightingFlat, null, null);
                    break;
                default:
                    l.model = LightingModel.Lambert;
                    break;
            }
            VertexColor(true, null);
            if (variant == VRChatToonLit.MatcapLit) MatcapLit();
            if (s.Has("_BumpMap"))
            {
                var map = r.Map("_BumpMap", TexRole.Normal, F.NormalMap, nameof(NormalLayer.map));
                if (map != null && !map.IsMissing) r.Normals().first = new NormalLayer { map = map };
            }
            if (s.Has("_Shininess")) BlinnPhong();
        }

        /// <summary>Multiplied in before light, sampled at the vertices, with the world's up.</summary>
        void MatcapLit()
        {
            var map = s.GetTexture("_MatCap", TexRole.Color, UvBase.Raw, false);
            if (map == null || map.IsMissing) return;
            map.uv = UvSource.MatCap;
            m.matcaps.Add(new MatcapBlock { map = map, useMapAlpha = false, blend = BlendKind.Multiply, order = LightOrder.BeforeLighting, lit = 1f, up = MatcapUp.World, normalStrength = 0f });
            Note(F.Matcap, nameof(MatcapBlock.map), "_MatCap", 0);
        }

        /// <summary>pow(N·H, shininess · 128) · gloss (the main texture's alpha) · specular color, white in the copy without one. That copy finds H at the vertices.</summary>
        void BlinnPhong()
        {
            var b = m.baseColor;
            b.ignoreMapAlpha = true;
            bool colored = s.Has("_SpecColor");
            m.blinnPhong = new BlinnPhongBlock
            {
                color = colored ? s.GetColor("_SpecColor", ColorValue.White, out _) : ColorValue.White,
                exponent = Mathf.Max(s.GetFloat("_Shininess", 0.078125f), 0.03f) * 128f,
                gloss = b.map != null && !b.map.IsMissing ? ScalarInput.From(b.map, 3) : ScalarInput.Const(1f)
            };
            Note(F.BlinnPhong, nameof(BlinnPhongBlock.exponent), "_Shininess", -1, colored ? null : "highlightClose");
            if (colored) Note(F.BlinnPhong, nameof(BlinnPhongBlock.color), "_SpecColor");
        }

        void Particle(string kind)
        {
            r.Base("_MainTex", null);
            var b = m.baseColor;
            b.vertexColor = b.vertexAlpha = 1f;
            Note(F.BaseVertexColor, nameof(BaseBlock.vertexColor), null);
            m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f;
            var sf = m.surface;
            var (mode, src, dst) = kind == VRChatToonLit.Additive ? (SurfaceMode.Additive, BlendMode.SrcAlpha, BlendMode.One)
                : kind == VRChatToonLit.Multiply ? (SurfaceMode.Multiply, BlendMode.Zero, BlendMode.SrcColor) : (SurfaceMode.Transparent, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha);
            sf.mode = mode; sf.srcColor = sf.srcAlpha = src; sf.dstColor = sf.dstAlpha = dst;
            // Multiply blends toward white by alpha first: it fades.
            if (mode == SurfaceMode.Multiply) Blending.Mark(sf, true);
            Transparent(sf);
        }

        /// <summary>Premultiplied by the shader itself, which blends like plain transparency.</summary>
        void Sprite(bool lit)
        {
            r.Base("_MainTex", "_Color");
            var b = m.baseColor;
            b.vertexColor = b.vertexAlpha = 1f;
            Note(F.BaseVertexColor, nameof(BaseBlock.vertexColor), null);
            if (lit) m.lighting.model = LightingModel.Lambert; else { m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f; }
            var sf = m.surface;
            sf.mode = SurfaceMode.Transparent; sf.srcColor = BlendMode.SrcAlpha; sf.dstColor = sf.dstAlpha = BlendMode.OneMinusSrcAlpha; sf.srcAlpha = BlendMode.One;
            Transparent(sf);
        }

        void Transparent(SurfaceBlock sf)
        {
            sf.zWrite = false; sf.cull = CullMode.Off; sf.castShadow = false;
            Blending.Coverage(sf, s, known: false);
            Note(F.SurfaceCull, nameof(SurfaceBlock.cull), null);
            Note(sf.mode == SurfaceMode.Additive ? F.SurfaceAdditive : sf.mode == SurfaceMode.Multiply ? F.SurfaceMultiply : F.SurfaceTransparent, nameof(SurfaceBlock.mode), null);
            r.Queue(s.RenderQueue < 0 ? 0 : s.RenderQueue - 3000);
        }

        /// <summary>Standard's inputs, with the texture of metallic and smoothness times both numbers, and the parts switched on by keywords as the inspector sets them (StandardLiteShaderGUI).</summary>
        void StandardLite()
        {
            bool vertex = !s.Keyword("DISABLE_VERTEX_COLORING"), highlights = !s.Keyword("_SPECULARHIGHLIGHTS_OFF"), reflections = !s.Keyword("_GLOSSYREFLECTIONS_OFF"), aa = s.Keyword("_ENABLE_GEOMETRIC_SPECULAR_AA");
            Surface(null, 2000);
            r.Base("_MainTex", "_Color");
            VertexColor(vertex, null);
            var p = m.pbr = new PbrBlock { workflow = PbrWorkflow.Metallic, specularAA = aa, highlight = highlights ? 1f : 0f, environment = reflections ? 1f : 0f };
            var map = r.MapOrNumber("_MetallicGlossMap", TexRole.Data, F.PbrMetallic, nameof(PbrBlock.metallic));
            float metallic = s.GetFloat("_Metallic", 1f), smoothness = s.GetFloat("_Glossiness", 1f);
            p.metallic = map != null ? ScalarInput.From(map, 0, metallic) : ScalarInput.Const(metallic);
            p.smoothness = map != null ? ScalarInput.From(map, 3, smoothness) : ScalarInput.Const(smoothness);
            p.metallic.sourceProperty = "_Metallic"; p.smoothness.sourceProperty = "_Glossiness";
            Note(F.PbrMetallic, nameof(PbrBlock.metallic), "_Metallic");
            Note(F.PbrSmoothness, nameof(PbrBlock.smoothness), "_Glossiness");
            Note(F.PbrHighlight, nameof(PbrBlock.highlight), "_SpecularHighlights");
            Note(F.PbrEnvironment, nameof(PbrBlock.environment), "_GlossyReflections");
            r.NormalMap();
            r.Occlusion();
            // As in Standard: the shader goes by the keyword, whatever the color is.
            r.Emission(false, s.Keyword("_EMISSION"));
            bool details = s.GetTexture("_DetailAlbedoMap", TexRole.Color, UvBase.Raw, false)?.texture != null || s.GetTexture("_DetailNormalMap", TexRole.Normal, UvBase.Raw, false)?.texture != null;
            r.ExpectKeyword("_DETAIL", details, "_DetailAlbedoMap");
            if (details) r.Detail(false);
        }
    }
}
