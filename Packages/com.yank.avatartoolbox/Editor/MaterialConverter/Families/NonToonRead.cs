using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.NonToon;

namespace YanK.MaterialConverter
{
    /// <summary>NonToon → model. A module that does nothing with its values leaves nothing in the model.</summary>
    internal sealed class NonToonReader
    {
        /// <summary>The part of the light that an emission of strength 0 stands for (q1 §2.9).</summary>
        public const float EmissionFloor = 0.125f;

        readonly IMaterialAccess _source;
        readonly MaterialModel m;
        readonly ReadResult _result;
        readonly UnityReader _r;                                   // reads a property and notes it for the report
        readonly bool _fur;
        TextureWrapMode _wrapU, _wrapV;                            // the sampler of the main texture is used for nearly everything
        Texture _ramps;

        public NonToonReader(IMaterialAccess source, ReadResult result, bool fur) { _source = source; _result = result; m = result.model; _fur = fur; _r = new UnityReader(source, result); }

        public void Read()
        {
            Surface();
            Base();
            Normals();
            Details();
            Light();
            Shade();
            RimShade();
            Matcaps();
            Rim();
            Specular();
            Hair();
            Backlight();
            DistanceFade();
            if (_fur) Fur(); else Outline();
            ShadowBias();
            Modules();
        }

        /// <summary>The shadow pass moves every point this far away from the light (half of it in URP, less when the camera looks toward the light): the object hardly shadows itself, nor what lies close behind it.
        /// Most other shaders cast at the surface, so new shadows can fall on it (HANDOFF task 6). Default .1.</summary>
        void ShadowBias()
        {
            float bias = _source.GetFloat("_NTShadowBias", 0.1f);
            if (!_source.Has("_NTShadowBias") || bias == 0f || !_source.PassEnabled("ShadowCaster")) return;
            Note(ModelField.None, nameof(SurfaceBlock.casterBias), "_NTShadowBias");
            m.surface.casterBias = bias * ShadowBiasMetres;
        }

        // ── Values ──

        void Note(ModelField field, string member, string property, int index = -1, string code = null) => _r.Note(field, member, property, index, code);
        /// <summary>The shader is like this whatever the material says, so losing it is not worth a line.</summary>
        void Always(ModelField field, string member) => _result.report.Add(new ReportEntry { field = field, member = member, isDefault = true });
        void Unsupported(string id, string property) => m.extra.unsupported.Add(new FeatureNote { id = id, property = property });

        float Number(string property, float fallback, ModelField field, string member, int index = -1) { Note(field, member, property, index); return _source.GetFloat(property, fallback); }

        TexInput Texture(string property, TexRole role, bool tiled = false)
        {
            var t = _source.GetTexture(property, role, UvBase.Raw, tiled);
            if (t != null && !tiled) { t.wrapU = _wrapU; t.wrapV = _wrapV; }
            return t;
        }

        /// <summary>The mask of a module. null = everywhere. Without a texture the shared mask is white.</summary>
        ScalarInput Mask(string module, string effect, ModelField field, int index = -1)
        {
            string channel = Of(module, effect + "MaskChannel"), remap = Of(module, effect + "MaskRemap");
            var r = _source.GetVector(remap, new Vector4(1f, 0f, 0f, 0f));
            var shared = Texture("_SharedMask", TexRole.Data);
            var mask = shared?.texture == null ? ScalarInput.Const(Mathf.Clamp01(r.x + r.y)) : ShaderCoreAssets.MaskOf(shared, _source.GetInt(channel, 3), r.x, r.y);
            if (mask.scale == 0f) mask = ScalarInput.Const(Mathf.Clamp01(mask.offset));
            if (mask.IsConstant && mask.Constant == 1f) return null;
            mask.sourceProperty = remap;
            Note(field, "mask", mask.tex == null ? remap : channel, index);
            return mask;
        }

        static bool IsOff(ScalarInput mask) => mask != null && mask.IsConstant && mask.Constant == 0f;
        static bool IsWhite(ScalarInput mask) => mask.tex == null ? mask.Constant == 1f : mask.SingleChannel is int c && c >= 0 && mask.scale > 0f && BakeDecision.Look.At(mask.tex.texture).Constant(c) > 0.998f;

        // ── The surface ──

        void Surface()
        {
            var s = m.surface;
            int mode = _fur ? 1 : _source.GetInt("_RenderingMode", 0);
            BlendMode Factor(string property, BlendMode fallback) => _fur ? fallback : (BlendMode)_source.GetInt(property, (int)fallback);
            s.srcColor = Factor("_SrcBlend", BlendMode.One); s.dstColor = Factor("_DstBlend", BlendMode.Zero);
            s.srcAlpha = Factor("_SrcBlendAlpha", BlendMode.One); s.dstAlpha = Factor("_DstBlendAlpha", BlendMode.OneMinusSrcAlpha);
            s.mode = ModeOf(s.srcColor, s.dstColor, mode != 0);
            Blending.Mark(s, false);
            // In mode 0 alpha is always 1, so blending it shows nothing of what is behind.
            if (mode == 0 && s.mode == SurfaceMode.Transparent) s.mode = SurfaceMode.Opaque;
            if (s.mode != SurfaceMode.Opaque) Note(s.mode == SurfaceMode.Cutout ? ModelField.SurfaceCutout : s.mode == SurfaceMode.Additive ? ModelField.SurfaceAdditive : s.mode == SurfaceMode.Multiply ? ModelField.SurfaceMultiply : ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), _fur ? null : "_RenderingMode");

            if (_fur) s.cutoff = 0.5f;
            else if (mode != 0)
            {
                // Dithering does not look at the threshold: half of the pixels are gone at .5.
                s.dither = mode == 1 && Dithers();
                float cutoff = s.dither ? 0.5f : Number("_Cutoff", 0.5f, ModelField.SurfaceCutout, nameof(SurfaceBlock.cutoff));
                s.cutoff = cutoff > 0f || mode == 1 ? Mathf.Clamp01(cutoff) : (float?)null;
                if (s.dither) Note(ModelField.SurfaceDither, nameof(SurfaceBlock.dither), "_NTDitherTex");
            }
            // Fur has no setting: its shells always have it on.
            Blending.Coverage(s, _source, known: !_fur);
            s.cull = _fur ? CullMode.Off : (CullMode)_source.GetInt("_Cull", 2);
            if (!_fur) Note(ModelField.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            s.zWrite = _fur || _source.GetFloat("_ZWrite", 1f) != 0f;
            _r.Queue(_source.RenderQueue < 0 ? 0 : _source.RenderQueue - StandardQueue(s.mode, _fur));

            var stencil = new StencilBlock { reference = _source.GetInt("_StencilRef", 0), compare = (CompareFunction)_source.GetInt("_StencilComp", 8), pass = (StencilOp)_source.GetInt("_StencilPass", 0) };
            if (stencil.IsDefault) return;
            s.stencil = stencil;
            Note(ModelField.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef");
        }

        /// <summary>The shader looks at the alpha of the first pixel.</summary>
        bool Dithers()
        {
            var t = _source.GetTexture("_NTDitherTex", TexRole.Data, UvBase.Raw, false)?.texture;
            if (t == null) return false;
            var pixels = TextureStats.Small(t);
            return pixels == null || pixels[0].a != 0f;
        }

        static SurfaceMode ModeOf(BlendMode src, BlendMode dst, bool clips)
        {
            if (src == BlendMode.One && dst == BlendMode.Zero) return clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
            if (src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Transparent;
            if (src == BlendMode.One && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.PremultipliedTexture;
            if ((src == BlendMode.SrcAlpha || src == BlendMode.One) && dst == BlendMode.One) return SurfaceMode.Additive;
            if (src == BlendMode.OneMinusDstColor && dst == BlendMode.One || src == BlendMode.One && dst == BlendMode.OneMinusSrcColor) return SurfaceMode.SoftAdditive;
            if (src == BlendMode.DstColor && dst == BlendMode.SrcColor) return SurfaceMode.Multiply2x;
            if (src == BlendMode.DstColor && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha) || src == BlendMode.Zero && dst == BlendMode.SrcColor) return SurfaceMode.Multiply;
            return SurfaceMode.Custom;
        }

        void Base()
        {
            var map = m.baseColor.map = _source.GetTexture("_BaseTexture", TexRole.Color, UvBase.Main, false);
            // One, One adds the color whatever its alpha is.
            m.baseColor.ignoreMapAlpha = _fur || _source.GetInt("_RenderingMode", 0) == 0 || m.surface.srcColor == BlendMode.One && m.surface.dstColor == BlendMode.One;
            if (map == null) return;
            _wrapU = map.wrapU; _wrapV = map.wrapV;
            Note(ModelField.BaseMap, nameof(BaseBlock.map), "_BaseTexture");
        }

        void Normals()
        {
            var map = Texture("_NormalMap", TexRole.Normal);
            if (map == null) return;
            // With roughness in R and B the normal is in A and G, where no other shader looks for it.
            if (_source.GetInt("_NormalMapWithRoughness", 0) != 0) { Unsupported("normalWithRoughness", "_NormalMapWithRoughness"); return; }
            Note(ModelField.NormalMap, nameof(NormalLayer.map), "_NormalMap");
            _r.Normals().first = new NormalLayer { map = map, scale = Number("_NormalScale", 1f, ModelField.NormalMap, nameof(NormalLayer.scale)) };
        }

        /// <summary>Four textures that multiply the color, each with its channel of a mask, its own tiling and UV set. A normal map goes with each.</summary>
        void Details()
        {
            if (_source.GetInt(Of("details", "Enable"), 0) == 0) return;
            CheckSwitch("details");
            var shared = Texture(Of("details", "DetailMask"), TexRole.Data);
            for (int i = 0; i < 4; i++)
            {
                string D(string name) => Of("details", "Detail" + i + name);
                var color = Texture(D("Texture"), TexRole.Color, true); var bumps = Texture(D("NormalMap"), TexRole.Normal, true);
                float boost = _source.GetFloat(D("Boost"), 1f);
                if (color == null && bumps == null && boost == 1f) continue;
                var mask = shared?.texture == null ? null : ShaderCoreAssets.MaskOf(shared, i, 1f, 0f);
                if (mask != null && mask.IsConstant && mask.Constant == 1f) mask = null;
                if (IsOff(mask)) continue;

                // The tiling of the color texture counts for both, also when its slot is empty.
                var transform = new UvTransform();
                _r.St(D("Texture"), out transform.tiling, out transform.offset);
                var uv = (UvSource)Mathf.Clamp(_source.GetInt(D("UV"), 0), 0, 3);
                foreach (var t in new[] { color, bumps }) if (t != null) { t.uv = uv; t.transform = transform.Clone(); t.wrapU = t.wrapV = TextureWrapMode.Repeat; }

                if (color != null || boost != 1f)
                {
                    int at = m.layers.Count;
                    Note(ModelField.Layers, nameof(LayerBlock.map), D("Texture"), at);
                    if (boost != 1f) Note(ModelField.Layers, nameof(LayerBlock.color), D("Boost"), at);
                    if (mask != null) Note(ModelField.Layers, nameof(LayerBlock.mask), Of("details", "DetailMask"), at);
                    Uv(D, transform, uv, at);
                    // Its alpha multiplies the opacity and is not how strong the layer is. In the model that only goes without a mask.
                    bool holes = HasHoles(color);
                    if (holes && mask != null) Note(ModelField.Layers, nameof(LayerBlock.alphaCombine), D("Texture"), at, "average");
                    m.layers.Add(new LayerBlock { map = color, color = ColorValue.Gray(boost), mask = mask, blend = BlendKind.Multiply, alphaCombine = holes && mask == null ? AlphaCombine.Multiply : (AlphaCombine?)null });
                }
                if (bumps == null || bumps.IsMissing) continue;
                if (m.normal?.second != null) { Unsupported("moreDetailNormals", D("NormalMap")); continue; }
                Note(ModelField.NormalSecond, nameof(NormalLayer.map), D("NormalMap"));
                _r.Normals().second = new NormalLayer { map = bumps, scale = Number(D("NormalScale"), 1f, ModelField.NormalSecond, nameof(NormalLayer.scale)), mask = mask };
                if (mask != null) Note(ModelField.NormalSecond, nameof(NormalLayer.mask), Of("details", "DetailMask"));
                if (color == null) Uv(D, transform, uv, -1);
            }
        }

        void Uv(Func<string, string> name, UvTransform transform, UvSource uv, int index)
        {
            if (!transform.IsIdentity) Note(ModelField.TexOwnTiling, null, name("Texture") + "_ST", index);
            if (uv != UvSource.Uv0) Note(ModelField.TexUvSet, null, name("UV"), index);
        }

        /// <summary>The shader goes by the keywords and not by the number. The inspector sets both, so it is read as it will be after the next edit.</summary>
        void CheckSwitch(string module)
        {
            string keyword = Of(module, "Enable").ToUpperInvariant() + "_1";
            if (!_source.Keyword(keyword)) _r.Warn("keywordMismatch", Of(module, "Enable"), keyword);
        }

        // ── Light and shadow ──

        void Light()
        {
            var l = m.lighting;
            // Ambient light comes from the direction of the viewer and not from that of the surface.
            l.model = LightingModel.Flat; l.indirectFlatten = 1f;
            Always(ModelField.LightingFlat, nameof(LightingBlock.indirectFlatten));
            if (ActivePipeline.Current == PipelineMask.BuiltIn) { l.max = 1f; Always(ModelField.LightingMinMax, nameof(LightingBlock.max)); }

            string boostName = Of("lighten", "LightBoost"), switchName = Of("lighten", "LightBoostAsEmission");
            float boost = _source.GetFloat(boostName, 1f);
            bool glows = _source.GetInt(switchName, 0) != 0;
            if (glows ? boost <= 0f : boost <= 1f) return;
            if (!glows) { Unsupported("lightBoost", boostName); return; }

            // The light is never below the boost. 1 = as bright as without any light.
            var mask = Mask("lighten", "LightBoost", boost == 1f ? ModelField.LightingUnlit : ModelField.EmissionMask, boost == 1f ? -1 : 0);
            if (IsOff(mask)) return;
            if (boost == 1f && (mask == null || mask.IsConstant))
            {
                l.unlit = mask?.Constant ?? 1f;
                if (l.unlit == 1f) l.model = LightingModel.Unlit;
                Note(ModelField.LightingUnlit, nameof(LightingBlock.unlit), boostName);
            }
            else if (boost > EmissionFloor + 0.01f)
            {
                Note(ModelField.Emission, nameof(EmissionBlock.strength), boostName, 0);
                m.emissions.Add(new EmissionBlock { color = ColorValue.White, strength = boost - EmissionFloor, albedoTint = 1f, mask = mask, fadeWithAlpha = true });
            }
            else if (mask == null) l.min = Number(boostName, 1f, ModelField.LightingMinMax, nameof(LightingBlock.min));
        }

        Texture Ramps => _ramps ??= _source.GetTexture("_SharedGradients", TexRole.Color, UvBase.Raw, false)?.texture;

        /// <summary>One layer of the gradients as a function of the place in it. Null when there is nothing to read; the shader then has plain white.</summary>
        Func<float, Vector3> Ramp(int index)
        {
            var row = index < 0 ? null : ShaderCoreAssets.Row(Ramps, index);
            return row == null ? null : ShaderCoreAssets.Sampled(row);
        }

        static Color[] Samples(Func<float, Vector3> at) => Enumerable.Range(0, RampMath.Width).Select(i => { var c = at((i + 0.5f) / RampMath.Width); return new Color(c.x, c.y, c.z, 1f); }).ToArray();

        void Shade()
        {
            string name = Of("shade", "ShadeGradientIndex");
            int index = _source.GetInt(name, -1);
            var ramp = Ramp(index);
            // Without a layer the whole module is skipped, also the texture for the face.
            if (ramp == null) return;
            var range = _source.GetVector(Of("shade", "ShadeGradientRange"), new Vector4(0f, 1f, 0f, 0f));
            m.lighting.model = LightingModel.Toon;
            // The lower end of the range only says where rim and hair light stop; the ramp itself ends at the upper one.
            float top = range.y > 0f ? range.y : 1f;
            Note(ModelField.ShadeRamp, null, name);
            if (range.x != 0f || range.y != 1f) Note(ModelField.ShadeRamp, nameof(RampInput.range), Of("shade", "ShadeGradientRange"));
            var map = _source.GetTexture("_SharedGradients", TexRole.Color, UvBase.Raw, false);
            map.slice = Ramps is Texture2DArray layers ? Mathf.Min(index, layers.depth - 1) : -1; map.wrapU = map.wrapV = TextureWrapMode.Clamp;
            m.shade = new ToonShadeBlock { ramp = new RampInput { samples = Samples(u => ramp(Mathf.Min(u, top))), map = map }, receiveMode = ShadowReceiveMode.DarkenLight };

            int type = _source.GetInt(Of("shade", "SDFType"), 0);
            var face = type == 0 ? null : Texture(Of("shade", "SDFMap"), TexRole.Data);
            if (face == null) return;
            if (type != 1) { Unsupported("shadeOffset", Of("shade", "SDFType")); return; }
            Note(ModelField.ShadeSdf, nameof(SdfShadeBlock.map), Of("shade", "SDFMap"));
            m.shade.sdf = new SdfShadeBlock { map = face, vertical = Number(Of("shade", "SDFBlendVertical"), 0f, ModelField.ShadeSdf, nameof(SdfShadeBlock.vertical)) };
        }

        /// <summary>The place in the gradient is N·V: one border says where the edge gets dark.</summary>
        void RimShade()
        {
            string name = Of("rimshade", "RimShadeGradientIndex");
            var ramp = Ramp(_source.GetInt(name, -1));
            if (ramp == null) return;
            int at = m.rims.Count;
            var mask = Mask("rimshade", "RimShade", ModelField.RimShade, at);
            var fit = RampMath.FindSteps(Samples(ramp), 1);
            if (fit.steps.Count == 0 || IsOff(mask)) return;
            Note(ModelField.RimShade, null, name, at, fit.worst > 0.03f || !Near(fit.lit, ColorValue.White) ? "average" : null);
            m.rims.Add(new RimBlock { color = fit.steps[0].color, mask = mask, blend = BlendKind.Multiply, order = LightOrder.BeforeLighting, min = 1f - fit.steps[0].max, max = 1f - fit.steps[0].min, normalStrength = 0f });
        }

        static bool Near(ColorValue a, ColorValue b) => Mathf.Abs(a.r - b.r) < 0.02f && Mathf.Abs(a.g - b.g) < 0.02f && Mathf.Abs(a.b - b.b) < 0.02f;

        // ── What lies on top ──

        void Matcaps()
        {
            if (_source.GetInt(Of("matcaps", "Enable"), 0) == 0) return;
            CheckSwitch("matcaps");
            foreach (string slot in new[] { "MatCapMultiply", "MatCapAdd" })
            {
                bool multiply = slot == "MatCapMultiply";
                string name = Of("matcaps", slot);
                var map = _source.GetTexture(name, TexRole.Color, UvBase.Raw, false);
                var color = _source.GetColor(name + "Color", ColorValue.White, out _);
                int at = m.matcaps.Count;
                if (map == null)
                {
                    // An empty slot is white: the whole surface gets the color.
                    if (!multiply || color.Equals(ColorValue.White)) continue;
                    var where = Mask("matcaps", slot, ModelField.BaseColor);
                    if (where != null && !where.IsConstant) { Unsupported("maskedColor", name + "Color"); continue; }
                    m.baseColor.color = ColorValue.Lerp(ColorValue.White, color, where?.Constant ?? 1f);
                    Note(ModelField.BaseColor, nameof(BaseBlock.color), name + "Color");
                    continue;
                }
                if (!multiply && color.IsBlack) continue;
                var mask = Mask("matcaps", slot, ModelField.MatcapMask, at);
                if (IsOff(mask)) continue;
                map.uv = UvSource.MatCap; map.wrapU = map.wrapV = TextureWrapMode.Clamp;
                Note(ModelField.Matcap, nameof(MatcapBlock.map), name, at);
                Note(ModelField.Matcap, nameof(MatcapBlock.color), name + "Color", at);
                if (m.normal?.second != null && _source.GetFloat(name + "Detail", 1f) != 1f) Unsupported("matcapWithoutDetail", name + "Detail");
                m.matcaps.Add(new MatcapBlock
                {
                    // The multiplied one is lit only because the color below it is.
                    map = map, color = color, useMapAlpha = false, mask = mask, blend = multiply ? BlendKind.Multiply : BlendKind.Add, lit = multiply ? 0f : 1f, up = MatcapUp.World, perspective = true
                });
            }
        }

        void Rim()
        {
            string name = Of("rimlight", "RimLightColor");
            var color = _source.GetColor(name, ColorValue.Black, out _);
            int at = m.rims.Count;
            if (color.IsBlack) return;
            var mask = Mask("rimlight", "RimLight", ModelField.RimMask, at);
            if (IsOff(mask)) return;
            var range = _source.GetVector(Of("rimlight", "RimLightRange"), new Vector4(0.6f, 0.9f, 0f, 0f));
            Note(ModelField.Rim, nameof(RimBlock.color), name, at);
            Note(ModelField.RimEdge, null, Of("rimlight", "RimLightRange"), at, "softCurve");
            float power = 1f, min = range.x, max = range.y;
            if (max > min && max > 0f) NonToonRim.ToRamp(range.x, range.y, out power, out min, out max);
            m.rims.Add(new RimBlock { color = color, mask = mask, power = power, min = min, max = max, shadowMask = 1f, albedoTint = Number(Of("rimlight", "RimLightMultiplyAlbedo"), 0f, ModelField.Rim, nameof(RimBlock.albedoTint), at) });
        }

        /// <summary>A GGX highlight that always reflects 4 %.</summary>
        void Specular()
        {
            string name = Of("specular", "SpecularColor");
            var color = _source.GetColor(name, ColorValue.Black, out _);
            if (color.IsBlack) return;
            var mask = Mask("specular", "Specular", ModelField.PbrHighlight);
            if (IsOff(mask)) return;
            Note(ModelField.PbrHighlight, nameof(PbrBlock.tint), name);
            Note(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), "_Roughness");
            var pbr = m.pbr = new PbrBlock { tint = color, environment = 0f, smoothness = ScalarInput.Const(1f - Mathf.Sqrt(Mathf.Clamp01(_source.GetFloat("_Roughness", 0.5f)))) };
            float tinted = _source.GetFloat(Of("specular", "SpecularMultiplyAlbedo"), 0f);
            if (tinted > 0f)
            {
                var albedo = TextureStats.Average(m.baseColor);
                pbr.tint *= ColorValue.Lerp(ColorValue.White, albedo, tinted);
                Note(ModelField.PbrHighlight, nameof(PbrBlock.tint), Of("specular", "SpecularMultiplyAlbedo"), -1, "average");
            }
            if (mask == null) return;
            if (mask.IsConstant) pbr.tint *= mask.Constant;
            // The model has a color texture here and no mask: the same for a grey one that counts as it is.
            else if (mask.scale == 1f && mask.offset == 0f && mask.SingleChannel is int channel && channel >= 0 && channel < 3 && BakeDecision.Look.At(mask.tex.texture).IsGray) pbr.tintMap = mask.tex;
            else Unsupported("highlightMask", Of("specular", "SpecularMaskChannel"));
        }

        /// <summary>The gradient lies across the hair: x = 2u − 1 is how far the light is from standing square on it.</summary>
        void Hair()
        {
            string name = Of("hairspecular", "HairSpecularGradientIndex");
            var ramp = Ramp(_source.GetInt(name, -1));
            if (ramp == null) return;
            var mask = Mask("hairspecular", "HairSpecular", ModelField.HairSpec);
            if (IsOff(mask)) return;
            var row = Samples(ramp);
            int top = 0;
            float Luma(int i) => new ColorValue(row[i].r, row[i].g, row[i].b).Luma;
            for (int i = 1; i < row.Length; i++) if (Luma(i) > Luma(top)) top = i;
            if (Luma(top) < 1e-3f) return;
            int low = top, high = top;
            while (low > 0 && Luma(low) > Luma(top) * 0.5f) low--;
            while (high < row.Length - 1 && Luma(high) > Luma(top) * 0.5f) high++;
            float half = Mathf.Clamp((high - low) / (float)row.Length, 0.01f, 0.99f);
            var color = new ColorValue(row[top].r, row[top].g, row[top].b);
            float tinted = _source.GetFloat(Of("hairspecular", "HairSpecularMultiplyAlbedo"), 0f);
            if (tinted > 0f) color *= ColorValue.Lerp(ColorValue.White, TextureStats.Average(m.baseColor), tinted);
            Note(ModelField.HairSpec, null, name, -1, "average");
            m.hairSpec = new HairSpecBlock { color = color, mask = mask, exponent = Exponent(half), shift = (low + high) / (float)row.Length - 1f };
        }

        /// <summary>(1 − x²)^(e / 2) is one half at x.</summary>
        public static float Exponent(float half) => 2f * Mathf.Log(0.5f) / Mathf.Log(1f - half * half);

        /// <summary>Not a light of its own here, but how much of a light from behind is left at the edge. Other shaders just show such a light, so at its defaults it is nothing to tell them about.</summary>
        void Backlight()
        {
            float steep = _source.GetFloat("_BacklightSharpness", 1.5f), range = _source.GetFloat("_BacklightRange", 0.75f);
            if (steep == 1.5f && range == 0.75f || steep <= 0f) return;
            Note(ModelField.Backlight, null, "_BacklightRange");
            m.backlight = new BacklightBlock { min = 0.5f - (range + 0.25f / steep) * 0.25f, max = 0.5f - (range - 0.75f / steep) * 0.25f, albedoTint = 1f };
            var shared = Texture("_SharedMask", TexRole.Data);
            if (shared?.texture != null && !IsWhite(ShaderCoreAssets.MaskOf(shared, _source.GetInt("_BacklightMaskChannel", 3), 1f, 0f))) Unsupported("backlightMask", "_BacklightMaskChannel");
        }

        void DistanceFade()
        {
            string name = Of("distancefade", "DistanceFade");
            float strength = _source.GetFloat(name + "Strength", 0f);
            if (strength <= 0f) return;
            var range = _source.GetVector(name, new Vector4(0.01f, 0.1f, 0f, 0f));
            Note(ModelField.DistanceFade, nameof(DistanceFadeBlock.strength), name + "Strength");
            Note(ModelField.DistanceFade, nameof(DistanceFadeBlock.start), name);
            m.distanceFade = new DistanceFadeBlock { start = range.y, end = range.x, strength = strength };
        }

        void Outline()
        {
            float width = _source.GetFloat("_OutlineWidth", 0.1f);
            if (width == 0f) return;
            // On the screen the width is divided by the scale of the object (NonToonScale). In object space it is right on the objects that use it now.
            var (scale, mixed) = NonToonScale.Of(m);
            Note(ModelField.Outline, nameof(OutlineBlock.width), "_OutlineWidth", code: mixed ? "objectScales" : null);
            Note(ModelField.OutlineAlbedoTint, nameof(OutlineBlock.color), "_OutlineColor");
            m.outline = new OutlineBlock
            {
                width = width * 0.01f / Mathf.Max(scale * scale, 1e-8f), space = OutlineSpace.Object, color = _source.GetColor("_OutlineColor", ColorValue.White, out _), albedoTint = 1f,
                depthOffset = Number("_OutlineZOffset", 0f, ModelField.OutlineDepthOffset, nameof(OutlineBlock.depthOffset)), vertexNormal = _source.GetInt("_OutlineFromVertexColor", 0) != 0
            };
            if (m.outline.vertexNormal) Note(ModelField.OutlineVertexColor, nameof(OutlineBlock.vertexNormal), "_OutlineFromVertexColor");
        }

        void Fur()
        {
            var vector = (Vector3)_source.GetVector("_FurVector", new Vector4(0f, 0f, 0.01f, 0f));
            var fur = m.fur = new FurBlock { length = vector.magnitude, direction = vector.sqrMagnitude > 0f ? vector.normalized : Vector3.forward, density = Mathf.Clamp(_source.GetInt("_FurSubdivision", 2), 1, 3) };
            Note(ModelField.Fur, nameof(FurBlock.length), "_FurVector");
            Note(ModelField.Fur, nameof(FurBlock.density), "_FurSubdivision");
            var noise = _source.GetTexture("_FurNoiseMask", TexRole.Data, UvBase.Raw, false);
            if (noise != null)
            {
                noise.transform.tiling = Vector2.one * _source.GetFloat("_FurNoiseTiling", 64f); noise.wrapU = noise.wrapV = TextureWrapMode.Repeat;
                fur.noise = ScalarInput.From(noise, 0);
                Note(ModelField.Fur, nameof(FurBlock.noise), "_FurNoiseMask");
            }
            if (!_source.GetColor("_FurRimColor", ColorValue.Black, out _).IsBlack) Unsupported("furRim", "_FurRimColor");
        }

        /// <summary>Anybody can add modules to NonToon. Their properties start with the name of their module.</summary>
        void Modules()
        {
            var other = m.native?.props.FirstOrDefault(p => p.name.StartsWith("_jp_", StringComparison.Ordinal) && !p.name.StartsWith(Prefix, StringComparison.Ordinal) && !p.isDefault);
            if (other != null) Unsupported("otherModule", other.name);
        }
    }
}
