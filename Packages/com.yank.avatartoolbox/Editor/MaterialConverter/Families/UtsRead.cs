using UnityEngine;
using UnityEngine.Rendering;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>UTS2, its URP shader and Unity Toon Shader → model (q13 §3, §5.1). All textures are on the first UV set, each with its own ST; Unity Toon Shader gives the shadow and clipping textures that of the main one.
    /// What the model has no place for is noted; between these shaders it goes over by name (<see cref="UtsNative"/>).</summary>
    internal sealed class UtsReader
    {
        static readonly ColorValue s_half = ColorValue.Gray(Mathf.GammaToLinearSpace(0.5f));

        readonly IMaterialAccess s;
        readonly MaterialModel m;
        readonly ReadResult _result;
        readonly UtsShape _shape;
        readonly bool _three;

        public UtsReader(IMaterialAccess source, ReadResult result, UtsShape shape) { s = source; _result = result; m = result.model; _shape = shape; _three = shape.kind == UtsKind.Uts3; }

        public void Read()
        {
            Base();
            Clip();
            State();
            Light();
            Shade();
            Highlight();
            Rim();
            Matcap();
            Normal();
            AngelRing();
            Emission();
            Outline();
            Others();
        }

        // ── Values ──

        void Note(F field, string member, string property, int index = -1, string code = null) => _result.report.Add(new ReportEntry
        {
            field = field, index = index, member = member, property = property, isDefault = property != null && s.IsDefault(property),
            grade = code == null ? Grade.Exact : Grade.Approx, code = code
        });

        void Own(string id, string property) => m.extra.unsupported.Add(new FeatureNote { id = id, property = property });

        float Number(string property, float fallback, F field, string member, int index = -1) { Note(field, member, property, index); return s.GetFloat(property, fallback); }
        bool On(string property, bool fallback = false) => s.GetFloat(property, fallback ? 1f : 0f) >= 0.5f;
        float Lit(string part) => On("_Is_LightColor_" + part, true) ? 1f : 0f;

        TexInput Tex(string property, TexRole role) => s.GetTexture(property, role, UvBase.Raw);
        TexInput Main(string property) => s.GetTexture(property, TexRole.Color, UvBase.Main, false);

        /// <summary>A texture Unity Toon Shader samples with the ST of the main one.</summary>
        TexInput Shared(string property, TexRole role) => _three ? s.GetTexture(property, role, UvBase.Main, false) : Tex(property, role);

        /// <summary>saturate(green + tweak), without a texture 1. Null = everywhere.</summary>
        ScalarInput Mask(string property, string tweak, F field, string member, int index = -1, bool invert = false)
        {
            var tex = Tex(property, TexRole.Data);
            float add = s.GetFloat(tweak, 0f);
            if (tex != null) Note(field, member, property, index);
            else if (add != 0f || invert) Note(field, member, tweak, index);
            if (tex == null) { float v = Mathf.Clamp01((invert ? 0f : 1f) + add); return v >= 1f ? null : ScalarInput.Const(v); }
            var mask = ScalarInput.From(tex, 1, invert ? -1f : 1f, (invert ? 1f : 0f) + add);
            mask.sourceProperty = tweak;
            return mask;
        }

        static bool Gone(ScalarInput mask) => mask != null && mask.IsConstant && mask.Constant <= 0f;

        // ── Base color and surface ──

        void Base()
        {
            var b = m.baseColor;
            string name = "_MainTex";
            b.map = Main(name);
            // Before 2.09 the main texture was in _BaseMap; the inspector moves it on the next edit.
            if (b.map == null && _shape.kind == UtsKind.Files && s.GetFloat("_utsVersion", 0f) < 2.09f && Main("_BaseMap") is TexInput old) { b.map = old; name = "_BaseMap"; }
            s.GetTiling(name, out m.mainUv.tiling, out m.mainUv.offset);
            if (!m.mainUv.IsIdentity) Note(F.MainUvTiling, null, name + "_ST");
            if (b.map != null) Note(F.BaseMap, nameof(BaseBlock.map), name);
            b.color = s.GetColor("_BaseColor", ColorValue.White, out _);
            Note(F.BaseColor, nameof(BaseBlock.color), "_BaseColor");
        }

        /// <summary>v = the red of the Clipping Mask or the alpha of the main texture. Drawn where v + level > 0.5, as opaque as v + tweak (q13 §3.8).</summary>
        void Clip()
        {
            var sf = m.surface; var b = m.baseColor;
            if (_shape.clip == UtsClip.None) { b.ignoreMapAlpha = true; return; }
            bool ofMain = _shape.clip != UtsClip.Mask && On("_IsBaseMapAlphaAsClippingMask"), inverse = On("_Inverse_Clipping");
            float level = s.GetFloat("_Clipping_Level", 0f), tweak = _shape.clip == UtsClip.Mask ? 1f : s.GetFloat("_Tweak_transparency", 0f), cut = 0.5f - level;

            AlphaBlock a = null;
            float plain = inverse ? 0f : 1f;                       // v where there is no texture
            var tex = ofMain ? null : Shared("_ClippingMask", TexRole.Data);
            if (tex != null) { a = new AlphaBlock { mask = ScalarInput.From(tex, 0, inverse ? -1f : 1f, plain == 0f ? 1f : 0f), combine = AlphaCombine.Replace }; Note(F.AlphaMask, nameof(AlphaBlock.mask), "_ClippingMask"); }
            else if (ofMain && b.map != null) { if (inverse) a = new AlphaBlock { scale = -1f, offset = 1f }; }
            else { b.ignoreMapAlpha = true; if (inverse) b.opacity = 0f; }
            if (inverse) Note(F.AlphaMask, nameof(AlphaBlock.scale), "_Inverse_Clipping");

            // Wherever something is left it is opaque.
            if (tweak >= Mathf.Min(0.5f + level, 1f))
            {
                if (cut <= 0f) { b.ignoreMapAlpha = true; b.opacity = 1f; return; }
                m.alpha = a;
                sf.mode = SurfaceMode.Cutout; sf.cutoff = Mathf.Min(cut, 1f);
                Note(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Clipping_Level");
                return;
            }
            sf.mode = SurfaceMode.Transparent;
            (sf.srcColor, sf.dstColor) = (sf.srcAlpha, sf.dstAlpha) = (BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha);
            Note(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Tweak_transparency");
            if (tweak != 0f)
            {
                if (b.ignoreMapAlpha && a == null) b.opacity = Mathf.Clamp01(b.opacity + tweak);
                else { a ??= new AlphaBlock(); a.offset += tweak; }
            }
            m.alpha = a;
            if (cut + tweak > 0f && cut > 0f) { sf.cutoff = Mathf.Min(cut + tweak, 1f); Note(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Clipping_Level"); }
        }

        void State()
        {
            var sf = m.surface;
            bool transparent = _shape.clip == UtsClip.Transparent;
            sf.cull = (CullMode)s.GetInt("_CullMode", 2);
            if (sf.cull != CullMode.Back) Note(F.SurfaceCull, nameof(SurfaceBlock.cull), "_CullMode");
            sf.flipBackNormal = false;
            sf.zWrite = _shape.kind == UtsKind.Files || (transparent ? s.GetInt("_ZWriteMode", 0) : s.GetInt("_ZWriteMode", 1)) != 0;
            sf.depthPrepass = transparent && (_shape.kind == UtsKind.Files || s.PassEnabled("SRPDefaultUnlit"));
            sf.castShadow = s.PassEnabled("ShadowCaster");
            Blending.Coverage(sf, s, known: false);

            var st = new StencilBlock { reference = s.GetInt("_StencilNo", 1) };
            if (_shape.ownStencil) { st.compare = (CompareFunction)s.GetInt("_StencilComp", 8); st.pass = (StencilOp)s.GetInt("_StencilOpPass", 0); st.fail = (StencilOp)s.GetInt("_StencilOpFail", 0); }
            else if (_shape.stencil == UtsStencil.Mask) { st.compare = CompareFunction.Always; st.pass = st.fail = StencilOp.Replace; }
            else if (_shape.stencil == UtsStencil.Out) st.compare = CompareFunction.NotEqual;
            else st = null;
            if (st != null) { sf.stencil = st; Note(F.SurfaceStencil, null, "_StencilNo"); }

            // One that masks has to come before one that is masked, so the model gets the queue as it is.
            int queue = s.RenderQueue;
            if (queue >= 0) sf.queueOffset = Mathf.Abs(queue - _shape.Queue) <= Mathf.Abs(queue - _shape.OwnQueue) ? queue - _shape.Queue : queue - _shape.OwnQueue;
            sf.queueOffset += _shape.Queue - _shape.PlainQueue;
            if (sf.queueOffset != 0) Note(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);

            if (_shape.kind == UtsKind.Files) return;
            var said = UtsShape.Of(s, _shape.kind, null, false);
            if (said.grade != _shape.grade || said.clip != _shape.clip) _result.report.Add(new ReportEntry { kind = ReportKind.Warning, property = "_ClippingMode", code = "modeMismatch" });
        }

        // ── Light and shadow ──

        void Light()
        {
            var l = m.lighting;
            l.model = LightingModel.Toon; l.vertexLights = 0f; l.indirectFlatten = 1f;
            float ambient = Number("_Unlit_Intensity", _three ? 0f : 1f, F.LightingMinMax, nameof(LightingBlock.min));
            if (ambient > 0f) l.min = 0.05f * ambient;
            if (ambient != 1f && !s.IsDefault("_Unlit_Intensity")) Own("indirectDimmer", "_Unlit_Intensity");
            if (On("_Is_Filter_LightColor", _three)) l.max = 1f;
            Note(F.LightingMinMax, nameof(LightingBlock.max), "_Is_Filter_LightColor");
            float lit = Lit("Base");
            l.unlit = 1f - lit;
            bool mixed = Lit("1st_Shade") != lit || Lit("2nd_Shade") != lit;
            if (l.unlit > 0f || mixed) Note(F.LightingUnlit, nameof(LightingBlock.unlit), "_Is_LightColor_Base", code: mixed ? "shadingClose" : null);
            if (!On("_Is_BLD")) return;
            var way = new Vector3(10f * s.GetFloat("_Offset_X_Axis_BLD", -0.05f), 10f * s.GetFloat("_Offset_Y_Axis_BLD", 0.09f), On("_Inverse_Z_Axis_BLD", true) ? -1f : 1f);
            l.direction = new LightDirectionBlock { direction = way.normalized, objectSpace = true, replace = true };
            Note(F.LightingDirection, null, "_Is_BLD");
        }

        /// <summary>A border is lit from Step on and dark from Step − Feather on. Received shadows make h smaller: h × saturate(shadow / 2 + 1/2 + tweak).</summary>
        void Shade()
        {
            var b = m.shade = new ToonShadeBlock { borderMapMode = _shape.grade ? BorderMapMode.MultiplyInput : BorderMapMode.MultiplyResult };
            float tweak = s.GetFloat("_Tweak_SystemShadowsLevel", 0f), wide = 1f, receive = 0f;
            if (On("_Set_SystemShadowsToBase", true))
            {
                // Below 0 even a lit surface has a smaller h, so the border is further up.
                wide = tweak < 0f ? 1f / Mathf.Max(1f + tweak, 0.01f) : 1f;
                receive = Mathf.Clamp01(tweak < 0f ? 0.5f * wide : 0.5f - tweak);
            }
            Note(F.LightingReceiveShadow, nameof(ShadeStep.receiveShadow), "_Tweak_SystemShadowsLevel");

            var grade = _shape.grade ? Tex("_ShadingGradeMap", TexRole.Data) : null;
            float gradeTweak = s.GetFloat("_Tweak_ShadingGradeMapLevel", 0f);
            if (grade != null) Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), "_ShadingGradeMap", code: gradeTweak != 0f ? "borderMapClose" : null);
            if (grade != null && s.GetFloat("_BlurLevelSGM", 0f) > 0f) Own("maskBlur", "_BlurLevelSGM");

            bool Step(int i, string step, string feather, string position, float received, float scale)
            {
                float top = s.GetFloat(step, i == 0 ? 0.5f : 0f), width = Mathf.Max(s.GetFloat(feather, 0.0001f), 0.0001f);
                var map = _shape.grade ? null : Tex(position, TexRole.Data);
                // Never dark, unless its texture says so.
                if (top <= 0f && map == null) return false;
                var x = new ShadeStep { min = (top - width) * scale, max = top * scale, curve = EdgeCurve.Linear, receiveShadow = received, normalStrength = On("_Is_NormalMapToBase") ? 1f : 0f };
                Note(i == 0 ? F.ShadeStep1 : F.ShadeStep2, nameof(ShadeStep.max), step);
                if (map != null) { x.borderMap = ScalarInput.From(map, 0); Note(F.ShadeBorderMap, nameof(ShadeStep.borderMap), position, i); }
                else if (grade != null) { x.borderMap = ScalarInput.From(grade, 0, 1f, gradeTweak); x.borderMap.sourceProperty = "_Tweak_ShadingGradeMapLevel"; }
                ShadeColor(x, i);
                b.steps.Add(x);
                return true;
            }
            // Only the Shading Grade Map workflow gives the second step shadows as well.
            if (_shape.grade ? Step(0, "_1st_ShadeColor_Step", "_1st_ShadeColor_Feather", null, receive, wide) : Step(0, "_BaseColor_Step", "_BaseShade_Feather", "_Set_1st_ShadePosition", receive, wide))
            {
                if (_shape.grade) Step(1, "_2nd_ShadeColor_Step", "_2nd_ShadeColor_Feather", null, receive, wide);
                else Step(1, "_ShadeColor_Step", "_1st2nd_Shades_Feather", "_Set_2nd_ShadePosition", 0f, 1f);
            }
        }

        /// <summary>Each step has a texture and a color of its own, or takes the texture of the one before it. With the main texture that is the main color times a ratio, which more targets can do.</summary>
        void ShadeColor(ShadeStep step, int i)
        {
            string color = i == 0 ? "_1st_ShadeColor" : "_2nd_ShadeColor";
            var main = m.baseColor;
            var value = s.GetColor(color, !_three || s.Has("_utsVersionX") ? ColorValue.White : i == 0 ? s_half : ColorValue.Black, out _);
            bool first = i == 0 || On("_Use_1stAs2nd"), ofMain = first && On("_Use_BaseAs1st");
            string property = first ? "_1st_ShadeMap" : "_2nd_ShadeMap";
            var map = ofMain ? main.map?.Clone() : Shared(property, TexRole.Color);
            if (!ofMain && map?.texture != null && map.texture == main.map?.texture)
                ofMain = map.uvBase == UvBase.Main || map.transform.tiling == m.mainUv.tiling && map.transform.offset == m.mainUv.offset;
            if (ofMain && main.color.r > 1e-4f && main.color.g > 1e-4f && main.color.b > 1e-4f)
            {
                step.source = ShadeSource.Albedo;
                step.color = new ColorValue(value.r / main.color.r, value.g / main.color.g, value.b / main.color.b);
                Note(F.ShadeColorAlbedo, nameof(ShadeStep.color), color, i);
                return;
            }
            step.source = ShadeSource.Map; step.color = value; step.map = map;
            Note(F.ShadeColorMap, nameof(ShadeStep.color), color, i);
            if (map != null && !ofMain) Note(F.ShadeColorMap, nameof(ShadeStep.map), property, i);
        }

        void Normal()
        {
            var map = Tex("_NormalMap", TexRole.Normal);
            bool used = On("_Is_NormalMapToBase") || m.toonSpec != null && On("_Is_NormalMapToHighColor") || m.rims.Count > 0 && On("_Is_NormalMapToRimLight") || m.matcaps.Count > 0 && m.matcaps[0].normalStrength > 0f;
            if (map != null && used)
            {
                m.normal = new NormalBlock { first = new NormalLayer { map = map, scale = Number("_BumpScale", 1f, F.NormalMap, nameof(NormalLayer.scale)) } };
                Note(F.NormalMap, nameof(NormalLayer.map), "_NormalMap");
                return;
            }
            // No part uses it: then there is nothing a strength could be about.
            foreach (var step in m.shade.steps) step.normalStrength = 1f;
            if (m.toonSpec != null) m.toonSpec.normalStrength = 1f;
            foreach (var rim in m.rims) rim.normalStrength = 1f;
            foreach (var cap in m.matcaps) if (cap.customNormal == null) cap.normalStrength = 1f;
        }

        // ── Highlight, rim, MatCap ──

        /// <summary>x = N·H / 2 + 1/2. Hard: x above 1 − power⁵. Soft: x to the power of 2^(11 − 10 × power).</summary>
        void Highlight()
        {
            bool soft = On("_Is_SpecularToHighColor"), add = soft || On("_Is_BlendAddToHiColor");
            float power = Mathf.Clamp01(s.GetFloat("_HighColor_Power", 0f));
            var color = s.GetColor("_HighColor", ColorValue.Black, out _);
            if (color.IsBlack && add || !soft && power <= 0f) return;
            var mask = Mask("_Set_HighColorMask", "_Tweak_HighColorMaskLevel", F.ToonSpec, nameof(ToonSpecBlock.mask));
            if (Gone(mask)) return;
            var h = m.toonSpec = new ToonSpecBlock { color = color, map = Tex("_HighColor_Tex", TexRole.Color), mask = mask, blend = add ? BlendKind.Add : BlendKind.Normal, normalStrength = On("_Is_NormalMapToHighColor") ? 1f : 0f };
            Note(F.ToonSpec, nameof(ToonSpecBlock.color), "_HighColor", code: Lit("HighColor") < 1f ? "matcapLit" : null);
            if (h.map != null) Note(F.ToonSpec, nameof(ToonSpecBlock.map), "_HighColor_Tex");
            float edge = soft ? 2f * Mathf.Pow(0.5f, 1f / Mathf.Pow(2f, 11f - 10f * power)) - 1f : 1f - 2f * Mathf.Pow(power, 5f);
            // The model's border is where N·H to the power of n is a half.
            float n = edge <= 0f ? 1f : Mathf.Max(Mathf.Log(0.5f) / Mathf.Log(Mathf.Min(edge, 0.99999f)), 1f);
            h.smoothness = ScalarInput.Const(1f - 1f / Mathf.Sqrt(n));
            h.min = 0f; h.max = 1f;
            if (!soft) h.min = h.max = edge >= 0.5f ? 0.5f : Mathf.Max(edge, 0f);
            Note(F.ToonSpec, nameof(ToonSpecBlock.smoothness), "_HighColor_Power", code: soft ? "highlightClose" : null);
            h.shadowMask = On("_Is_UseTweakHighColorOnShadow") ? 1f - Mathf.Clamp01(s.GetFloat("_TweakHighColorOnShadow", 0f)) : 0f;
            if (h.shadowMask > 0f) Note(F.ToonSpec, nameof(ToonSpecBlock.shadowMask), "_TweakHighColorOnShadow");
        }

        /// <summary>(1 − N·V) to the power of 2^(3 − 3 × power), then from the inside mask to 1, or hard at the inside mask.</summary>
        void Rim()
        {
            if (!On("_RimLight")) return;
            var mask = Mask("_Set_RimLightMask", "_Tweak_RimLightMaskLevel", F.RimMask, nameof(RimBlock.mask), 0);
            if (Gone(mask)) return;
            float inside = s.GetFloat("_RimLight_InsideMask", 0.0001f);
            if (inside <= 0.0002f) inside = 0f;
            var r = new RimBlock
            {
                color = s.GetColor("_RimLightColor", ColorValue.White, out _), mask = mask, lit = Lit("RimLight"), normalStrength = On("_Is_NormalMapToRimLight") ? 1f : 0f,
                power = Mathf.Pow(2f, 3f - 3f * Number("_RimLight_Power", 0.1f, F.Rim, nameof(RimBlock.power), 0)), min = inside, max = On("_RimLight_FeatherOff") ? inside : 1f
            };
            Note(F.Rim, nameof(RimBlock.color), "_RimLightColor", 0);
            Note(F.RimEdge, nameof(RimBlock.min), "_RimLight_InsideMask", 0);
            if (r.lit < 1f) Note(F.RimUnlit, nameof(RimBlock.lit), "_Is_LightColor_RimLight", 0);
            if (On("_LightDirection_MaskOn"))
            {
                float range = -s.GetFloat("_Tweak_LightDirection_MaskLevel", 0f);
                bool other = On("_Add_Antipodean_RimLight");
                r.direction = new RimDirectionBlock
                {
                    strength = 1f, range = range, indirectRange = range, indirectMin = inside, indirectMax = On("_Ap_RimLight_FeatherOff") ? inside : 1f,
                    indirectColor = other ? s.GetColor("_Ap_RimLightColor", ColorValue.White, out _) : ColorValue.Black, indirectStrength = other ? 1f : 0f
                };
                Note(F.RimDirection, null, "_LightDirection_MaskOn", 0, "rimSide");
            }
            if (!r.color.IsBlack || r.direction?.indirectStrength > 0f) m.rims.Add(r);
        }

        void Matcap()
        {
            var map = On("_MatCap") ? Tex("_MatCap_Sampler", TexRole.Color) : null;
            if (map == null) return;
            var mask = Mask("_Set_MatcapMask", "_Tweak_MatcapMaskLevel", F.MatcapMask, nameof(MatcapBlock.mask), 0, On("_Inverse_MatcapMask"));
            var c = new MatcapBlock { map = map, useMapAlpha = false, mask = mask, blend = On("_Is_BlendAddToMatCap", true) ? BlendKind.Add : BlendKind.Multiply, lit = Lit("MatCap") };
            c.color = s.GetColor("_MatCapColor", ColorValue.White, out _);
            if (Gone(mask) || c.color.IsBlack && c.blend == BlendKind.Add) return;
            Note(F.Matcap, nameof(MatcapBlock.map), "_MatCap_Sampler", 0);
            Note(F.Matcap, nameof(MatcapBlock.color), "_MatCapColor", 0);
            if (c.blend != BlendKind.Add) Note(F.MatcapBlend, nameof(MatcapBlock.blend), "_Is_BlendAddToMatCap", 0);
            if (c.lit < 1f) Note(F.MatcapUnlit, nameof(MatcapBlock.lit), "_Is_LightColor_MatCap", 0);

            // (uv − zoom) / (1 − 2 × zoom), a turn around the middle, then the ST.
            float room = 1f - 2f * s.GetFloat("_Tweak_MatCapUV", 0f), zoom = 1f / (Mathf.Abs(room) < 1e-3f ? 1e-3f : room);
            var u = map.transform;
            map.uv = UvSource.MatCap;
            u.offset += 0.5f * (1f - zoom) * u.tiling; u.tiling *= zoom;
            u.rotation = -180f * s.GetFloat("_Rotate_MatCapUV", 0f); u.order = UvOrder.RotateThenTile;
            if (!u.IsIdentity) Note(F.Matcap, nameof(TexInput.transform), "_Tweak_MatCapUV", 0);

            c.normalStrength = 0f;
            var bump = On("_Is_NormalMapForMatCap") ? Tex("_NormalMapForMatCap", TexRole.Normal) : null;
            if (bump != null)
            {
                float scale = s.GetFloat("_BumpScaleMatcap", 1f), turn = -180f * s.GetFloat("_Rotate_NormalMapForMatCapUV", 0f);
                var main = Tex("_NormalMap", TexRole.Normal);
                Note(F.MatcapCustomNormal, null, "_NormalMapForMatCap", 0);
                // It has no switch for the main one, which therefore is assigned twice.
                if (turn == 0f && main?.texture != null && main.texture == bump.texture && main.transform.tiling == bump.transform.tiling && main.transform.offset == bump.transform.offset && Mathf.Abs(scale - s.GetFloat("_BumpScale", 1f)) < 1e-3f)
                    c.normalStrength = 1f;
                else { bump.transform.rotation = turn; bump.transform.order = UvOrder.RotateThenTile; c.normalStrength = 1f; c.customNormal = new NormalLayer { map = bump, scale = scale }; }
            }
            c.blurMip = Mathf.Max(s.GetFloat("_BlurLevelMatcap", 0f), 0f);
            if (c.blurMip > 0f) Note(F.Matcap, nameof(MatcapBlock.blurMip), "_BlurLevelMatcap", 0);
            c.up = On("_CameraRolling_Stabilizer") ? MatcapUp.World : MatcapUp.Camera;
            c.perspective = !On("_Is_Ortho");
            Note(F.Matcap, nameof(MatcapBlock.up), "_CameraRolling_Stabilizer", 0);
            c.shadowMask = On("_Is_UseTweakMatCapOnShadow") ? 1f - Mathf.Clamp01(s.GetFloat("_TweakMatCapOnShadow", 0f)) : 0f;
            if (c.shadowMask > 0f) Note(F.Matcap, nameof(MatcapBlock.shadowMask), "_TweakMatCapOnShadow", 0);
            m.matcaps.Add(c);
        }

        /// <summary>The texture lies on a UV made for it, partly from the view: only the color can go anywhere else.</summary>
        void AngelRing()
        {
            if (!_shape.angelRing || !On("_AngelRing") || Tex("_AngelRing_Sampler", TexRole.Color) == null) return;
            var color = s.GetColor("_AngelRing_Color", ColorValue.White, out _);
            if (color.IsBlack) return;
            m.hairSpec = new HairSpecBlock { color = color };
            Note(F.HairSpec, nameof(HairSpecBlock.color), "_AngelRing_Color", code: "hairBand");
        }

        // ── Emission and outline ──

        void Emission(bool dark = false)
        {
            var color = s.GetColor("_Emissive_Color", ColorValue.Black, out _);
            float speed = _shape.animated ? s.GetFloat("_Base_Speed", 0f) : 0f;
            string more = null;
            if (_shape.animated)
            {
                // Between the color and twice the way to the other one, which on average is the other one.
                if (On("_Is_ColorShift") && s.GetFloat("_ColorShift_Speed", 0f) != 0f) { color = s.GetColor("_ColorShift", ColorValue.Black, out _); more = "_Is_ColorShift"; }
                if (On("_Is_ViewShift")) more = "_Is_ViewShift";
                if (speed != 0f && On("_Is_ViewCoord_Scroll")) { more = "_Is_ViewCoord_Scroll"; speed = 0f; }
                if (speed != 0f && On("_Is_PingPong_Base")) { more = "_Is_PingPong_Base"; speed = 0f; }
            }
            if (more != null) Own("emissionUts", more);
            if (color.IsBlack && !dark)
            {
                // There is no switch, and black is also what a new material has.
                DarkReader.Read(s, m, _result.report, false, x => DarkReader.IsSetUp(x, s, "_Emissive_Color", ColorValue.Black), () => Emission(true));
                return;
            }

            var e = new EmissionBlock { color = color, map = Tex("_Emissive_Tex", TexRole.Color), fadeWithAlpha = true };
            Note(F.Emission, nameof(EmissionBlock.color), "_Emissive_Color", 0);
            m.emissions.Add(e);
            if (e.map == null) return;
            e.useMapAlpha = true;
            Note(F.Emission, nameof(EmissionBlock.map), "_Emissive_Tex", 0);
            if (speed == 0f) return;

            // The alpha stays where it is, only the color moves.
            var still = e.map.Clone();
            var u = e.map.transform;
            bool forward = _shape.grade || ActivePipeline.Current == PipelineMask.Hdrp;
            u.scroll = new Vector2(s.GetFloat("_Scroll_EmissiveU", 0f) * u.tiling.x, s.GetFloat("_Scroll_EmissiveV", 0f) * u.tiling.y) * (forward ? speed : -speed);
            u.rotationSpeed = -180f * s.GetFloat("_Rotate_EmissiveUV", 0f) * speed; u.order = UvOrder.RotateThenTile;
            if (!u.HasMotion) return;
            Note(F.EmissionOwnUv, nameof(UvTransform.scroll), "_Base_Speed", 0, u.scroll != Vector2.zero && u.rotationSpeed != 0f ? "uvChain" : null);
            e.useMapAlpha = false;
            if (NonToon.HasHoles(still)) e.mask = ScalarInput.From(still, 3);
        }

        void Outline()
        {
            if (!_shape.outline) return;
            var o = m.outline = new OutlineBlock { width = s.GetFloat("_Outline_Width", 0f) * 0.001f * (_shape.fromPosition ? 2f : 1f), space = OutlineSpace.Object };
            Note(F.Outline, nameof(OutlineBlock.width), "_Outline_Width");
            if (_shape.fromPosition) Own("outlineMode", "_OUTLINE");
            var mask = Tex("_Outline_Sampler", TexRole.Data);
            if (mask != null) { o.mask = ScalarInput.From(mask, 0); Note(F.OutlineMask, nameof(OutlineBlock.mask), "_Outline_Sampler"); }
            o.color = s.GetColor("_Outline_Color", s_half, out _);
            Note(F.Outline, nameof(OutlineBlock.color), "_Outline_Color");
            if (On("_Is_OutlineTex"))
            {
                o.map = Tex("_OutlineTex", TexRole.Color);
                if (o.map != null) Note(F.OutlineMap, nameof(OutlineBlock.map), "_OutlineTex");
            }
            else if (On("_Is_BlendBaseColor"))
            {
                // Times the main color twice.
                o.map = m.baseColor.map?.Clone(); o.color *= m.baseColor.color; o.albedoTint = 1f;
                Note(F.OutlineAlbedoTint, nameof(OutlineBlock.albedoTint), "_Is_BlendBaseColor");
            }
            o.lit = Lit("Outline");
            if (o.lit < 1f) Note(F.OutlineUnlit, nameof(OutlineBlock.lit), "_Is_LightColor_Outline");
            o.depthOffset = 0.01f * s.GetFloat("_Offset_Z", 0f);
            if (o.depthOffset != 0f) Note(F.OutlineDepthOffset, nameof(OutlineBlock.depthOffset), "_Offset_Z", code: "depthUnit");
            // As wide as it says up close, and gone at the far distance; the default of 100 m takes 40 m to be seen.
            if (s.GetFloat("_Farthest_Distance", 100f) < 20f) Own("outlineFade", "_Farthest_Distance");
            if (On("_Is_BakedNormal")) Own("outlineVector", "_Is_BakedNormal");
        }

        void Others()
        {
            if (_shape.onlyOutline) Own("outlineOnly", null);
            if (_shape.tessellation) Own("tessellation", null);
            if (s.GetFloat("_GI_Intensity", 0f) > 0f) Own("indirectDimmer", "_GI_Intensity");
            if (s.GetFloat("_StepOffset", 0f) != 0f) Own("additionalLights", "_StepOffset");
            else if (!On("_Is_Filter_HiCutPointLightColor", true)) Own("additionalLights", "_Is_Filter_HiCutPointLightColor");
            if (_three && ActivePipeline.Current == PipelineMask.Urp && s.GetFloat("_SystemShadowsToLightColor", 0f) > 0f) Own("variantOwn", "_SystemShadowsToLightColor");
            if (ActivePipeline.Current != PipelineMask.Hdrp) return;
            foreach (string part in new[] { "BaseColor", "FirstShade", "SecondShade", "Highlight", "AngelRing", "RimLight", "Outline" })
                if (!On("_" + part + "Visible", true) || On("_" + part + "Overridden")) { Own("variantOwn", "_" + part + "Visible"); return; }
        }
    }
}
