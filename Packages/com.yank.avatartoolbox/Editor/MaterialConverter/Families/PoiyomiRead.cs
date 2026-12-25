using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    internal sealed partial class PoiyomiFamily
    {
        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            if (detected.variant == FakeShadowId) ReadFakeShadow(source, result.model);
            else new PoiyomiReader(this, source, detected, result).Run();
        }

        /// <summary>It only goes to itself, property by property. This much is for the options about render states.</summary>
        static void ReadFakeShadow(IMaterialAccess source, MaterialModel m)
        {
            m.lighting = new LightingBlock { model = LightingModel.Unlit, unlit = 1f };
            m.baseColor.map = source.GetTexture("_MainTex", TexRole.Color, UvBase.Main, false);
            m.baseColor.color = source.GetColor("_Color", ColorValue.White, out m.baseColor.opacity);
            m.surface.cull = (CullMode)source.GetInt("_Cull", 2);
            m.surface.zWrite = source.GetInt("_ZWrite", 1) != 0;
        }
    }

    /// <summary>Reads Poiyomi into the model. Everything goes through the names of 10.0; what older versions called or meant differently is translated here.
    /// Switches are read from their numbers, never from keywords: a locked material has none left.</summary>
    internal sealed partial class PoiyomiReader
    {
        readonly ShaderFamily _family;
        readonly IMaterialAccess _source, _from;                   // _from sees the saved values when the material is locked
        readonly DetectResult _detected;
        readonly MaterialModel _model;
        readonly List<ReportEntry> _report;
        readonly int _version;                                     // 100 = 10.0, and what is newer
        readonly bool _locked;
        readonly Shader _original;                                 // of a locked material, for what it did not store; null = not there
        TexInput _main;
        bool _fades;                                               // everything fades with alpha, not only the base color

        public PoiyomiReader(ShaderFamily family, IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            _family = family; _source = source; _detected = detected; _model = result.model; _report = result.report;
            _locked = detected.originalShader != null || source.ShaderName == null;
            _from = _locked ? source.Saved : source;
            var variant = detected.variant == null ? null : family.Variant(detected.variant);
            if (_locked) _original = variant?.Load();
            _version = VersionOf(variant);
        }

        // ── Which version ──

        /// <summary>Properties that only one of two versions has. An upgrade leaves the old ones behind, so the new ones are asked first.</summary>
        static readonly string[] s_only10 = { "_AlphaMaskChannelBlendMode", "_AlphaMaskGamma", "_AlphaMaskMinMax", "_ALDecalPosition", "_AudioLinkDebugEnabled" };
        static readonly string[] s_only9 = { "_ALUVPosition", "_ALUVScale", "_ALUVRotation", "_FlipbookScaleOffset", "_RimSharpness", "_Rim2Sharpness", "_ContinuousDissolve" };

        int VersionOf(VariantInfo variant)
        {
            string text = variant?.id.Split(' ')[0] ?? PoiyomiFamily.Label(_source);
            if (text != null && Version.TryParse(text, out var v)) return Mathf.Min(v.Major * 10 + Mathf.Min(v.Minor, 9), 100);
            if (s_only10.Any(_from.Has)) return 100;
            if (_from.Has("_LightingRampType") && !_from.Has("_LightingColorMode")) return 73;
            if (_from.Has("_ClippingMask")) return 81;
            return s_only9.Any(_from.Has) ? 93 : 100;
        }

        bool Before10 => _version < 100;
        bool IsUrp => _detected.variant != null && _detected.variant.Contains("URP");

        /// <summary>Names of 8 and 7.3 that were changed later, without a change of meaning.</summary>
        static readonly Dictionary<string, string> s_renamed = new Dictionary<string, string>
        {
            ["_AlphaMask"] = "_ClippingMask", ["_AlphaMaskPan"] = "_ClippingMaskPan", ["_AlphaMaskUV"] = "_ClippingMaskUV", ["_AlphaMaskInvert"] = "_Inverse_Clipping",
            ["_LightingColorMode"] = "_LightingDirectColorMode", ["_LightingIndirectUsesNormals"] = "_LightingIndirectColorMode",
            ["_LightingAOMaps"] = "_LightingAOTex", ["_LightingAOMapsPan"] = "_LightingAOTexPan", ["_LightingAOMapsUV"] = "_LightingAOTexUV", ["_LightDataAOStrengthR"] = "_LightingEnableAO",
            ["_LightingShadowMasks"] = "_LightingShadowMask", ["_LightingShadowMasksPan"] = "_LightingShadowMaskPan", ["_LightingShadowMasksUV"] = "_LightingShadowMaskUV",
            ["_LightingDetailShadowMaps"] = "_LightingDetailShadows", ["_LightingDetailShadowMapsPan"] = "_LightingDetailShadowsPan", ["_LightingDetailShadowMapsUV"] = "_LightingDetailShadowsUV",
            ["_LightingDetailShadowStrengthR"] = "_LightingDetailStrength"
        };

        string Name(string property) => _version < 93 && !_from.Has(property) && s_renamed.TryGetValue(property, out string old) && _from.Has(old) ? old : property;

        /// <summary>Defaults that were different before 10.0. They only count where neither the material nor its shader can say.</summary>
        static readonly Dictionary<string, float> s_old = new Dictionary<string, float>
        {
            ["_Shadow2ndBorder"] = 0.5f, ["_Shadow2ndBlur"] = 0.3f, ["_ShadowBorderRange"] = 0f, ["_Matcap2Replace"] = 0f, ["_Matcap3Replace"] = 0f, ["_Matcap4Replace"] = 0f,
            ["_DepthRimWidth"] = 0.2f, ["_SSSStrength"] = 0.25f, ["_SSSSpread"] = 5f, ["_UseReflection"] = 0f, ["_BacklightBorder"] = 0.35f, ["_DissolveEdgeWidth"] = 0.025f, ["_DissolveEdgeEmission"] = 0f,
            // These two did not exist: the outline was adjusted in HSV, and the edge was always there.
            ["_OutlineSaturation"] = 1f, ["_OutlineSaturationMethod"] = 0f, ["_DissolveEdgeEnabled"] = 1f
        };
        static readonly Dictionary<string, Color> s_oldColors = new Dictionary<string, Color>
        {
            ["_ShadowColor"] = new Color(0.7f, 0.75f, 0.85f, 1f), ["_Shadow2ndColor"] = new Color(0f, 0f, 0f, 0f), ["_ShadowBorderColor"] = new Color(1f, 0f, 0f, 1f), ["_LineColor"] = Color.white
        };

        // ── Values ──

        int DefaultOf(string property) => _original != null ? _original.FindPropertyIndex(property) : -1;

        float Num(string property, float fallback, ValueEncoding encoding = ValueEncoding.Auto)
        {
            string name = Name(property);
            if (_from.Has(name)) return _from.GetFloat(name, fallback, encoding);
            int i = DefaultOf(name);
            if (i >= 0) fallback = _original.GetPropertyType(i) == ShaderPropertyType.Int ? _original.GetPropertyDefaultIntValue(i) : _original.GetPropertyDefaultFloatValue(i);
            else if (Before10 && s_old.TryGetValue(property, out float old)) fallback = old;
            return PropertyEncoding.ToLinear(fallback, encoding, false);
        }

        int Int(string property, int fallback = 0) => Mathf.RoundToInt(Num(property, fallback));
        bool On(string property, bool fallback = false) => Num(property, fallback ? 1f : 0f) >= 0.5f;

        Vector4 Vec(string property, Vector4 fallback = default)
        {
            string name = Name(property);
            if (_from.Has(name)) return _from.GetVector(name, fallback);
            int i = DefaultOf(name);
            return i >= 0 ? _original.GetPropertyDefaultVectorValue(i) : fallback;
        }

        /// <param name="stored">The default as it stands in the shader.</param>
        /// <param name="theme">The property that puts a theme color in its place; null = named after the color, "" = there is none.</param>
        ColorValue Col(string property, Color stored, out float alpha, string theme = null)
        {
            // These two were not [HDR] before 10.0.
            var encoding = Before10 && (property == "_ReflectionColor" || property == "_ReflectionCubeColor") ? ValueEncoding.Srgb : ValueEncoding.Auto;
            ColorValue color;
            if (_from.Has(property)) color = _from.GetColor(property, ColorValue.White, out alpha, encoding);
            else
            {
                Vector4 value = stored;
                int i = DefaultOf(property);
                if (i >= 0) value = _original.GetPropertyDefaultVectorValue(i);
                else if (Before10 && s_oldColors.TryGetValue(property, out var old)) value = old;
                value = PropertyEncoding.ToLinear(value, encoding, PropertyEncoding.Converts(ShaderPropertyType.Color, _family.SavedFlags(property)));
                color = new ColorValue(value.x, value.y, value.z); alpha = value.w;
            }
            if (theme == "") return color;
            theme ??= property + "ThemeIndex";
            int index = Int(theme);
            if (index <= 0) return color;
            // Above 4 the colors come from sound.
            if (index > 4) { Unknown("audioLinkColor", theme); return color; }
            string n = (index - 1).ToString();
            if (Num("_GlobalThemeHue" + n, 0f) != 0f || Num("_GlobalThemeSaturation" + n, 0f) != 0f || Num("_GlobalThemeValue" + n, 0f) != 0f || Num("_GlobalThemeBrightness" + n, 0f) != 0f) Unknown("themeAdjust", "_GlobalThemeColor" + n);
            return Col("_GlobalThemeColor" + n, Color.white, out _, "");
        }

        // ── Report ──

        void Note(ModelField field, string member, string property, int index = -1, string code = null)
        {
            string name = property == null ? null : Name(property);
            _report.Add(new ReportEntry
            {
                field = field, index = index, member = member, property = name, isDefault = name != null && _from.IsDefault(name), grade = code == null ? Grade.Exact : Grade.Approx, code = code
            });
        }

        void Warn(string code, string property, params string[] args)
        {
            if (!_report.Any(e => e.kind == ReportKind.Warning && e.code == code && e.property == property)) _report.Add(new ReportEntry { kind = ReportKind.Warning, property = property, code = code, args = args });
        }

        /// <summary>It is on, and the model has no place for it.</summary>
        void Unknown(string id, string property)
        {
            if (!_model.extra.unsupported.Any(u => u.id == id && u.property == property)) _model.extra.unsupported.Add(new FeatureNote { id = id, property = property });
        }

        void UnknownIf(bool on, string id, string property) { if (on) Unknown(id, property); }

        /// <summary>A second mask, out of the textures that all features share.</summary>
        void Global(string property) => UnknownIf(Int(property) > 0, "globalMask", property);

        float Number(string property, float fallback, ModelField field, string member, int index = -1) { Note(field, member, property, index); return Num(property, fallback); }

        // ── Textures ──

        /// <summary>Null when there is none.</summary>
        TexInput Tex(string property, TexRole role, Sampler sampler = Sampler.Main)
        {
            var t = Plain(property, role, sampler);
            if (t == null) return null;
            int set = Int(property + "UV");
            t.uv = UvOf(set);
            var pan = Vec(property + "Pan");
            t.transform.scroll = new Vector2(pan.x, pan.y) / 20f;
            if (set >= 0 && set < 4 && UvSettings(set) is UvTransform whole) t.transform = Chain(whole, t.transform, property);
            return t;
        }

        /// <summary>How the shader samples a texture, whatever the settings of the texture itself are. Nearly all repeat and filter like the main texture.</summary>
        enum Sampler { Main, Own, Repeat, Trilinear }

        /// <summary>Without UV set and movement.</summary>
        TexInput Plain(string property, TexRole role, Sampler sampler)
        {
            string name = Name(property);
            var t = _from.GetTexture(name, role, UvBase.Raw) ?? Stripped(name, role);
            if (t == null || sampler == Sampler.Own) return t;
            if (sampler == Sampler.Main && _main?.texture != null) { t.wrapU = _main.wrapU; t.wrapV = _main.wrapV; t.filter = _main.filter; }
            else { t.wrapU = t.wrapV = TextureWrapMode.Repeat; t.filter = sampler == Sampler.Trilinear ? FilterMode.Trilinear : FilterMode.Bilinear; }
            return t;
        }

        static UvSource UvOf(int set)
        {
            switch (set)
            {
                case 0: return UvSource.Uv0;
                case 1: return UvSource.Uv1;
                case 2: return UvSource.Uv2;
                case 3: return UvSource.Uv3;
                case 5: return UvSource.World;
                case 8: return UvSource.Object;
                case 9: return UvSource.MatCap;
                case 10: return UvSource.Screen;
                default: return UvSource.Other;
            }
        }

        /// <summary>What locking took out of the material because it was not in use. A tag has its guid; its tiling and offset are gone.</summary>
        TexInput Stripped(string property, TexRole role)
        {
            string guid = _locked ? _source.GetTag("_stripped_tex_" + property) : null;
            if (string.IsNullOrEmpty(guid)) return null;
            var texture = AssetDatabase.LoadAssetAtPath<Texture>(AssetDatabase.GUIDToAssetPath(guid));
            var t = new TexInput { texture = texture, missingGuid = texture == null ? guid : null, sourceProperty = property, role = role };
            if (texture == null) { Warn("textureMissing", property, guid); return t; }
            Warn("strippedTexture", property);
            t.wrapU = texture.wrapModeU; t.wrapV = texture.wrapModeV; t.filter = texture.filterMode;
            return t;
        }

        /// <summary>The transform of a whole UV set (10.0). Null when it does nothing.</summary>
        UvTransform UvSettings(int set)
        {
            if (Before10) return null;
            string n = set.ToString();
            Vector4 tiling = Vec("_UVSettingsTiling" + n, Vector4.one), offset = Vec("_UVSettingsOffset" + n), pan = Vec("_UVSettingsPan" + n);
            var t = new UvTransform { tiling = tiling, offset = offset, scroll = pan, rotation = Num("_UVSettingsAngle" + n, 0f), rotationSpeed = Num("_UVSettingsRotate" + n, 0f) };
            return t.IsIdentity ? null : t;
        }

        /// <summary>First one transform (tiled, then rotated), then tiling, offset and movement of another. Where no single one does the same, the closest, with a warning.</summary>
        UvTransform Chain(UvTransform first, UvTransform then, string property)
        {
            var k = then.tiling;
            var t = new UvTransform { tiling = first.tiling * k, offset = first.offset * k + then.offset, scroll = first.scroll * k + then.scroll, rotation = first.rotation, rotationSpeed = first.rotationSpeed };
            if (first.rotation == 0f && first.rotationSpeed == 0f) return t;
            if (first.tiling == Vector2.one && first.offset == Vector2.zero) { t.order = UvOrder.RotateThenTile; t.pivot = first.pivot; return t; }
            t.pivot = first.pivot * k + then.offset;
            if (k.x != k.y) Warn("uvChain", property);
            return t;
        }

        TexInput Map(string property, TexRole role, ModelField field, string member, int index = -1, Sampler sampler = Sampler.Main)
        {
            var t = Tex(property, role, sampler);
            if (t == null) return null;
            Note(field, member, property, index);
            if (t.uv != UvSource.Uv0) Note(ModelField.TexUvSet, null, property + "UV");
            return t;
        }

        /// <summary>One channel of a mask. Null when there is none: everywhere.</summary>
        ScalarInput Mask(string property, ModelField field, string member, int index = -1, string channel = null, int channelFallback = 0, string invert = null, Sampler sampler = Sampler.Main)
        {
            var t = Map(property, TexRole.Data, field, member, index, sampler);
            bool inverted = invert != null && On(invert);
            // No texture is white, so the other way round it is nothing.
            if (t == null) return inverted ? ScalarInput.Const(0f) : null;
            int c = Mathf.Clamp(channel == null ? channelFallback : Int(channel, channelFallback), 0, 3);
            return inverted ? ScalarInput.From(t, c, -1f, 1f) : ScalarInput.From(t, c);
        }

        /// <summary>The alpha of a color texture where it counts as a mask too. Null when it has none.</summary>
        static ScalarInput AlphaOf(TexInput t) => t?.texture != null && Bake.ImportedAs.HasAlpha(t.texture) ? ScalarInput.From(t, 3) : null;

        static ScalarInput Copy(ScalarInput v) => new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = v.times, sourceProperty = v.sourceProperty };

        /// <summary>Both multiplied. Null is 1.</summary>
        static ScalarInput Times(ScalarInput a, ScalarInput b)
        {
            if (a == null || b == null) return a ?? b;
            if (a.IsConstant && a.Constant == 1f) return b;
            if (b.IsConstant && b.Constant == 1f) return a;
            if (a.IsConstant) (a, b) = (b, a);
            a = Copy(a); a.times = Times(a.times, b);
            return a;
        }

        /// <summary>lerp(1, channel, strength) of each channel, multiplied. Null when all are off.</summary>
        ScalarInput Channels(TexInput tex, string strength, out int count)
        {
            ScalarInput all = null; count = 0;
            for (int c = 0; c < 4; c++)
            {
                float s = Num(strength + "RGBA"[c], c == 0 ? 1f : 0f);
                if (s <= 0f) continue;
                all = Times(all, ScalarInput.From(tex, c, s, 1f - s)); count++;
            }
            return all;
        }

        // ── Everything ──

        public void Run()
        {
            Animated();
            MainUv();
            Surface();
            Base();
            Alpha();
            Layers();
            Normals();
            Detail();
            Height();
            Occlusion();
            Lighting();
            Matcaps();
            Rims();
            Pbr();
            Highlights();
            // Highlights can be what makes the PBR block they belong to.
            if (On("_ClearCoatBRDF")) ClearCoat();
            if (On("_SubsurfaceScattering")) Subsurface();
            Emissions();
            Outline();
            Effects();
            Rest();
        }

        /// <summary>The tag "(property)Animated" keeps a property changeable when the material is locked; with 2 it gets another name then.</summary>
        void Animated()
        {
            const string mark = "Animated";
            if (_model.native == null) return;
            foreach (var tag in _model.native.overrideTags)
                if (tag.Key.Length > mark.Length && tag.Key.EndsWith(mark, StringComparison.Ordinal) && (tag.Value == "1" || tag.Value == "2"))
                    _model.source.animatedProperties.Add(tag.Key.Substring(0, tag.Key.Length - mark.Length));
        }

        void MainUv()
        {
            _main = Map("_MainTex", TexRole.Color, ModelField.BaseMap, nameof(BaseBlock.map), sampler: Sampler.Own);
            if (_main != null)
            {
                _model.mainUv = _main.transform;
                _main.transform = new UvTransform(); _main.uvBase = UvBase.Main;
                if (_model.mainUv.tiling != Vector2.one || _model.mainUv.offset != Vector2.zero) Note(ModelField.MainUvTiling, null, "_MainTex");
                if (_model.mainUv.HasMotion) Note(ModelField.MainUvMotion, nameof(UvTransform.scroll), "_MainTexPan");
            }
            _model.shiftBackfaceUv = !Before10 && On("_UVSettingsShiftBackfaceUV");
        }

        // ── Surface ──

        void Surface()
        {
            var s = _model.surface;
            s.srcColor = (BlendMode)Int("_SrcBlend", 1); s.dstColor = (BlendMode)Int("_DstBlend");
            s.srcAlpha = (BlendMode)Int("_SrcBlendAlpha", 1); s.dstAlpha = (BlendMode)Int("_DstBlendAlpha", 10);
            s.colorOp = (BlendOp)Int("_BlendOp"); s.alphaOp = (BlendOp)Int("_BlendOpAlpha");
            bool opaque = On("_AlphaForceOpaque", Int("_Mode") == 0), multiplied = On("_AlphaPremultiply");
            float cutoff = Num("_Cutoff", 0.5f);
            bool clips = !opaque && cutoff > 0f;
            s.mode = PoiyomiModes.Of(s.srcColor, s.dstColor, clips, multiplied);
            Blending.Mark(s, multiplied);
            if (clips && (s.mode == SurfaceMode.Cutout || cutoff > PoiyomiModes.FadeCutoff + 1e-4f)) { s.cutoff = cutoff; Note(ModelField.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff"); }
            _fades = !multiplied;

            s.zWrite = On("_ZWrite", true);
            s.zTest = (CompareFunction)Int("_ZTest", 4);
            s.cull = (CullMode)Int("_Cull", 2); Note(ModelField.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            s.flipBackNormal = On("_FlipBackfaceNormals", true);
            if (!s.flipBackNormal) Note(ModelField.SurfaceFlipBackNormal, null, "_FlipBackfaceNormals");
            s.alphaToMask = On("_AlphaToCoverage");
            s.alphaToMaskUnset = !_from.Has(Name("_AlphaToCoverage")) && DefaultOf(Name("_AlphaToCoverage")) < 0;
            // Without sharpening the edge is as soft as the texture. Other shaders always sharpen it.
            if (s.alphaToMask && s.mode == SurfaceMode.Cutout && !On("_AlphaSharpenedA2C")) Note(ModelField.SurfaceCutout, nameof(SurfaceBlock.alphaToMask), "_AlphaToCoverage", code: "softEdge");
            s.dither = On("_AlphaDithering");
            if (s.dither) Note(ModelField.SurfaceDither, null, "_AlphaDithering");
            s.depthPrepass = On("_RenderingEarlyZEnabled");
            s.offsetFactor = Num("_OffsetFactor", 0f); s.offsetUnits = Num("_OffsetUnits", 0f);
            s.colorMask = (ColorWriteMask)Int("_ColorMask", 15);
            s.fog = !On("_IgnoreFog");
            s.castShadow = _source.PassEnabled("ShadowCaster");
            s.stencil = Stencil("_Stencil");
            if (s.stencil != null) Note(ModelField.SurfaceStencil, null, "_StencilRef");
            if (_source.RenderQueue >= 0) s.queueOffset = _source.RenderQueue - PoiyomiModes.Queue(s, IsUrp);
            if (s.queueOffset != 0) Note(ModelField.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
            UnknownIf(_detected.variant != null && _detected.variant.Contains("Two Pass"), "twoPass", "_Cull2");

            if (!On("_BackFaceEnabled")) return;
            var color = Col("_BackFaceColor", Color.white, out float a);
            s.backFace = new BackFaceBlock { color = color, strength = On("_BackFaceReplaceAlpha") ? 1f : a };
            Note(ModelField.SurfaceBackFace, nameof(BackFaceBlock.color), "_BackFaceColor");
            UnknownIf(Tex("_BackFaceTexture", TexRole.Color) != null, "backFaceTexture", "_BackFaceTexture");
            UnknownIf(Tex("_BackFaceMask", TexRole.Data) != null, "backFaceMask", "_BackFaceMask");
            UnknownIf(Num("_BackFaceEmissionStrength", 0f) > 0f, "backFaceEmission", "_BackFaceEmissionStrength");
        }

        StencilBlock Stencil(string prefix)
        {
            // With settings for each side, those of the front count.
            string side = Int(prefix + "Type") == 1 ? "Front" : "";
            var s = new StencilBlock
            {
                reference = Int(prefix + "Ref"), readMask = Int(prefix + "ReadMask", 255), writeMask = Int(prefix + "WriteMask", 255), compare = (CompareFunction)Int(prefix + side + "CompareFunction", 8),
                pass = (StencilOp)Int(prefix + side + "PassOp"), fail = (StencilOp)Int(prefix + side + "FailOp"), zFail = (StencilOp)Int(prefix + side + "ZFailOp")
            };
            if (side.Length > 0 && (Int(prefix + "BackCompareFunction", 8) != (int)s.compare || Int(prefix + "BackPassOp") != (int)s.pass || Int(prefix + "BackFailOp") != (int)s.fail || Int(prefix + "BackZFailOp") != (int)s.zFail))
                Unknown("stencilSides", prefix + "Type");
            return s.IsDefault ? null : s;
        }

        // ── Base color ──

        void Base()
        {
            var b = _model.baseColor;
            b.map = _main;
            b.color = Col("_Color", Color.white, out b.opacity);
            Note(ModelField.BaseColor, nameof(BaseBlock.color), "_Color");
            b.ignoreMapAlpha = On("_MainIgnoreTexAlpha");
            if (On("_MainVertexColoringEnabled"))
            {
                b.vertexColor = Num("_MainVertexColoring", 0f); b.vertexAlpha = Num("_MainUseVertexColorAlpha", 0f); b.vertexColorIsSrgb = On("_MainVertexColoringLinearSpace", true);
                if (b.vertexColor > 0f) Note(ModelField.BaseVertexColor, nameof(BaseBlock.vertexColor), "_MainVertexColoring");
                if (b.vertexAlpha > 0f) Note(ModelField.BaseVertexColor, nameof(BaseBlock.vertexAlpha), "_MainUseVertexColorAlpha");
            }
            if (On("_MainColorAdjustToggle")) BaseAdjust(b);
        }

        /// <summary>Each step has its own channel of one mask.</summary>
        void BaseAdjust(BaseBlock b)
        {
            var adjust = new AdjustBlock();
            var mask = Map("_MainColorAdjustTexture", TexRole.Data, ModelField.BaseAdjust, nameof(AdjustBlock.mask));
            void Add(ColorOp op, string property, int channel)
            {
                if (op == null) return;
                if (mask != null && channel >= 0) op.mask = ScalarInput.From(mask, channel);
                adjust.ops.Add(op);
                Note(ModelField.BaseAdjust, op.kind.ToString(), property);
            }

            if (On("_MainHueShiftToggle"))
            {
                Add(Hue("_MainHueShift", "_MainHueShiftColorSpace", "_MainHueShiftSelectOrShift", "_MainHueShiftSpeed"), "_MainHueShift", 0);
                UnknownIf(mask != null && !On("_MainHueShiftReplace", true), "hueMask", "_MainHueShiftReplace");
            }
            float gradation = Num("_MainGradationStrength", 0f);
            if (On("_ColorGradingToggle") && gradation > 0f && Plain("_MainGradationTex", TexRole.Color, Sampler.Own) is TexInput gradient)
            {
                // Looked up by brightness, its tiling does nothing.
                gradient.transform = new UvTransform();
                Add(new ColorOp { kind = ColorOpKind.GradientMap, amount = gradation, gradient = gradient }, "_MainGradationTex", Int("_MainGradationMaskChannel") - 1);
            }
            Add(Step(ColorOpKind.Gamma, Num("_MainGamma", 1f)), "_MainGamma", 3);
            Add(Step(ColorOpKind.SaturationLuma, 1f + Num("_Saturation", 0f)), "_Saturation", 2);
            Add(Step(ColorOpKind.Brightness, 1f + Num("_MainBrightness", 0f)), "_MainBrightness", 1);
            if (!Before10)
            {
                UnknownIf(Num("_MainChromatize", 0f) != 0f, "chromatize", "_MainChromatize");
                Col("_MainTintColor", new Color(1f, 1f, 1f, 0f), out float tint, "");
                UnknownIf(tint > 0f, "oklabTint", "_MainTintColor");
            }
            foreach (string part in new[] { "Hue", "Saturation", "Brightness", "Gamma" }) Global("_Main" + part + "GlobalMask");
            if (adjust.ops.Count == 0) return;
            b.adjust = adjust;
            // The color is already in what gets adjusted here; in the model it comes afterwards. For brightness that is the same, and hue and saturation do nothing to a gray one.
            var c = b.color; bool gray = Mathf.Abs(c.r - c.g) < 1e-3f && Mathf.Abs(c.g - c.b) < 1e-3f, white = gray && Mathf.Abs(c.r - 1f) < 1e-3f;
            if (!white && !adjust.ops.All(o => o.kind == ColorOpKind.Brightness || gray && o.kind != ColorOpKind.Gamma && o.kind != ColorOpKind.GradientMap)) Note(ModelField.BaseAdjust, nameof(BaseBlock.adjust), "_Color", -1, "adjustTint");
        }

        static ColorOp Step(ColorOpKind kind, float amount) => amount == 1f ? null : new ColorOp { kind = kind, amount = amount };

        ColorOp Hue(string shift, string space, string select, string speed)
        {
            UnknownIf(Num(speed, 0f) != 0f, "hueSpeed", speed);
            // A fixed hue for everything instead of a shift.
            if (Int(select, 1) == 0) { Unknown("hueSelect", select); return null; }
            float turns = Num(shift, 0f);
            return turns == 0f ? null : new ColorOp { kind = Int(space) == 0 ? ColorOpKind.HueOklab : ColorOpKind.HueHsv, amount = turns * 360f };
        }

        // ── Alpha ──

        void Alpha()
        {
            var alpha = new AlphaBlock { mask = AlphaMask(out var combine), offset = Num("_AlphaMod", 0f) };
            alpha.combine = combine;
            if (alpha.offset != 0f) Note(ModelField.AlphaMask, nameof(AlphaBlock.offset), "_AlphaMod");
            if (On("_AlphaFresnel"))
            {
                alpha.fresnel = new FresnelAlphaBlock { strength = Num("_AlphaFresnelAlpha", 0f), sharpness = Num("_AlphaFresnelSharpness", 0.5f), width = Num("_AlphaFresnelWidth", 0.5f), invert = On("_AlphaFresnelInvert") };
                Note(ModelField.AlphaFresnel, nameof(FresnelAlphaBlock.strength), "_AlphaFresnelAlpha");
                Global("_AlphaFresnelGlobalMask");
            }
            UnknownIf(On("_AlphaDistanceFade"), "alphaDistance", "_AlphaDistanceFade");
            UnknownIf(On("_AlphaAngular"), "alphaAngular", "_AlphaAngular");
            if (alpha.mask != null || alpha.offset != 0f || alpha.fresnel != null) _model.alpha = alpha;
        }

        /// <summary>The channels are blended one after the other; then range, gamma, strength and offset, and at last it is inverted. Null when it changes nothing.</summary>
        ScalarInput AlphaMask(out AlphaCombine combine)
        {
            combine = AlphaCombine.Multiply;
            int mode = Int("_MainAlphaMaskMode", 2);
            if (mode < 1 || mode > 4) return null;
            combine = mode == 1 ? AlphaCombine.Replace : mode == 3 ? AlphaCombine.Add : mode == 4 ? AlphaCombine.Subtract : AlphaCombine.Multiply;
            float strength = Num("_AlphaMaskBlendStrength", 1f), value = Num("_AlphaMaskValue", 0f);
            bool invert = On("_AlphaMaskInvert");
            // Before 10.0 inverting also turned the sign of the offset.
            float scale = invert ? -strength : strength, offset = !invert ? value : Before10 ? 1f + value : 1f - value;

            var tex = Map("_AlphaMask", TexRole.Data, ModelField.AlphaMask, nameof(AlphaBlock.mask));
            if (tex == null)
            {
                float plain = Mathf.Clamp01(scale + offset);
                bool nothing = combine == AlphaCombine.Multiply ? plain == 1f : combine != AlphaCombine.Replace && plain == 0f;
                return nothing ? null : ScalarInput.Const(plain);
            }
            Global("_AlphaGlobalMask");
            if (strength != 1f) Note(ModelField.AlphaMask, nameof(ScalarInput.scale), "_AlphaMaskBlendStrength");
            if (value != 0f) Note(ModelField.AlphaMask, nameof(AlphaBlock.offset), "_AlphaMaskValue");
            var m = Before10 ? ScalarInput.From(tex, 0) : AlphaChannels(tex);
            if (!Before10)
            {
                if (Num("_AlphaMaskGamma", 1f) != 1f) Note(ModelField.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMaskGamma", code: "maskGamma");
                var range = Vec("_AlphaMaskMinMax", new Vector4(0f, 1f, 0f, 1f));
                if (range.x != 0f || range.y != 1f)
                {
                    // Exact as long as strength and offset do not bring back what the range cut off.
                    if (strength != 1f || value != 0f) Note(ModelField.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMaskMinMax", code: "clamped");
                    float k = 1f / Mathf.Max(range.y - range.x, 1e-4f);
                    offset -= scale * range.x * k; scale *= k;
                }
            }
            if (m.times != null && (offset != 0f || scale < 0f)) Note(ModelField.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMaskValue", code: "maskChannels");
            m.offset = m.offset * scale + offset; m.scale *= scale;
            return m;
        }

        ScalarInput AlphaChannels(TexInput tex)
        {
            var use = new Vector4(Num("_AlphaMaskR", 1f), Num("_AlphaMaskG", 0f), Num("_AlphaMaskB", 0f), Num("_AlphaMaskA", 0f));
            int blend = Int("_AlphaMaskChannelBlendMode", 2), first = 0, count = 0;
            for (int c = 3; c >= 0; c--) if (use[c] > 0f) { first = c; count++; }
            if (count == 1 && use[first] == 1f && (first == 0 || blend == 0 || blend == 5)) return ScalarInput.From(tex, first);
            if (blend == 7) return new ScalarInput { tex = tex, weights = use };
            if (blend == 2)
            {
                // r·R, then times lerp(1, c, C) for each of the others. Without R that is nothing at all.
                var m = ScalarInput.From(tex, 0, use.x);
                for (int c = 1; c < 4; c++) if (use[c] > 0f) m = Times(m, ScalarInput.From(tex, c, use[c], 1f - use[c]));
                return m;
            }
            Note(ModelField.AlphaMask, nameof(AlphaBlock.mask), "_AlphaMaskChannelBlendMode", code: "maskChannels");
            return ScalarInput.From(tex, first);
        }

        // ── Layers: RGBA color masking first, then the decals ──

        void Layers()
        {
            if (On("_RGBMaskEnabled")) ColorMasking();
            for (int n = 0; n < 4; n++) if (On("_DecalEnabled" + PoiyomiNames.Suffix(n))) Decal(n);
        }

        void ColorMasking()
        {
            if (Int("_RGBMaskType") == 1) { Unknown("vertexColorMask", "_RGBMaskType"); return; }
            var mask = Tex("_RGBMask", TexRole.Data);
            string[] names = { "Red", "Green", "Blue", "Alpha" };
            for (int c = 0; c < 4; c++)
            {
                string name = names[c], rgba = "_RGBA" + name;
                if (!On(rgba + "Enable")) continue;
                int i = _model.layers.Count;
                var color = Col("_" + name + "Color", Color.white, out float a);
                var layer = new LayerBlock { color = color, strength = a, map = Map("_" + name + "Texture", TexRole.Color, ModelField.Layers, nameof(LayerBlock.map), i), mask = mask == null ? null : ScalarInput.From(mask, c) };
                if (a > 0f) _model.layers.Add(layer);
                Note(ModelField.Layers, nameof(LayerBlock.color), "_" + name + "Color", i);
                if (mask != null) Note(ModelField.Layers, nameof(LayerBlock.mask), "_RGBMask", i);
                Blend(layer, rgba + "BlendType", i);
                UnknownIf(Num("_" + name + "AlphaAdd", 0f) != 0f, "alphaAdd", "_" + name + "AlphaAdd");
                UnknownIf(Num(rgba + "EmissionStrength", 0f) > 0f, "maskEmission", rgba + "EmissionStrength");
            }
        }

        void Blend(LayerBlock layer, string property, int index)
        {
            int number = Int(property);
            var kind = PoiyomiBlend.Layer(number);
            // Mixed brightens the base color by itself; of what the model has, Overlay is the closest.
            layer.blend = kind ?? (number == PoiyomiBlend.LayerMixed ? BlendKind.Overlay : BlendKind.Normal);
            Note(ModelField.LayerBlend, nameof(LayerBlock.blend), property, index, kind == null ? "blendClose" : null);
        }

        void Decal(int n)
        {
            string s = PoiyomiNames.Suffix(n), own = "_Decal" + n;
            int i = _model.layers.Count;
            var color = Col("_DecalColor" + s, Color.white, out float a);
            var map = Map("_DecalTexture" + s, TexRole.Color, ModelField.Layers, nameof(LayerBlock.map), i, Sampler.Repeat);
            if (map != null && !Place(map, s, own)) return;
            // Without a texture there is nothing in the model to hold its place.
            UnknownIf(map == null && !On("_DecalTiled" + s) && !CoversAll(s), "decalEdge", "_DecalScale" + s);

            int faces = Int(own + "FaceMask"), mirrored = Int("_DecalMirroredUVMode" + s), symmetry = Int("_DecalSymmetryMode" + s);
            var layer = new LayerBlock
            {
                map = map, color = color, strength = a * Mathf.Clamp01(Num("_DecalBlendAlpha" + s, 1f)) * Num("_DecalAlphaIntensity" + s, 1f),
                mask = Int(own + "MaskChannel", n) > 3 ? null : Mask("_DecalMask", ModelField.Layers, nameof(LayerBlock.mask), i, own + "MaskChannel", n),
                clipToRect = !On("_DecalTiled" + s),
                faces = faces == 1 ? FaceSide.Front : faces == 2 ? FaceSide.Back : FaceSide.Both,
                side = mirrored == 2 ? LayerSide.LeftOnly : mirrored == 3 || mirrored == 4 ? LayerSide.RightOnly : LayerSide.Both,
                mirror = (mirrored == 1 || mirrored == 4 ? LayerMirror.FlipMirrored : LayerMirror.None) | (symmetry == 1 ? LayerMirror.Copy : symmetry == 2 ? LayerMirror.Copy | LayerMirror.FlipCopy : LayerMirror.None),
                adjust = DecalAdjust(s)
            };
            Note(ModelField.Layers, nameof(LayerBlock.color), "_DecalColor" + s, i);
            Note(ModelField.Layers, nameof(LayerBlock.strength), "_DecalBlendAlpha" + s, i);
            if (layer.clipToRect) Note(ModelField.LayerDecal, nameof(LayerBlock.clipToRect), "_DecalPosition" + s, i);
            Blend(layer, "_DecalBlendType" + s, i);
            // The alpha of the material can be changed on its own here. In the model that would also lay the color over the whole surface.
            UnknownIf(Num("_DecalOverrideAlpha" + s, 0f) > 0f, "decalAlpha", "_DecalOverrideAlpha" + s);
            UnknownIf(Num(own + "Depth", 0f) != 0f, "decalDepth", own + "Depth");
            UnknownIf(On(own + "VideoEnabled"), "decalVideo", own + "VideoEnabled");
            UnknownIf(On(own + "ChannelSeparationEnable"), "channelSeparation", own + "ChannelSeparationEnable");
            Global(own + "GlobalMask");
            if (layer.strength > 0f) _model.layers.Add(layer);

            float glow = Num("_DecalEmissionStrength" + s, 0f) * a;
            if (glow <= 0f) return;
            // Its emission has a strength of its own and is added after lighting: one more layer.
            Note(ModelField.LayerUnlit, nameof(LayerBlock.lit), "_DecalEmissionStrength" + s, _model.layers.Count);
            _model.layers.Add(new LayerBlock
            {
                map = map, color = color * Mathf.Max(glow, 1f), strength = Mathf.Min(glow, 1f), mask = layer.mask, blend = BlendKind.Add, lit = 0f, clipToRect = layer.clipToRect,
                faces = layer.faces, side = layer.side, mirror = layer.mirror, adjust = layer.adjust
            });
        }

        bool CoversAll(string s) => Vec("_DecalPosition" + s, new Vector4(.5f, .5f, 0f, 0f)) is Vector4 at && at.x == .5f && at.y == .5f && Vec("_DecalScale" + s, new Vector4(1f, 1f, 1f, 0f)) is Vector4 size && size.x == 1f && size.y == 1f
            && Vec("_DecalSideOffset" + s) == Vector4.zero && Num("_DecalRotation" + s, 0f) == 0f && Num("_DecalRotationSpeed" + s, 0f) == 0f;

        /// <summary>Position, size, side offsets and rotation as one transform, with that of the texture on top. False = its size is 0.</summary>
        bool Place(TexInput map, string s, string own)
        {
            Vector4 at = Vec("_DecalPosition" + s, new Vector4(.5f, .5f, 0f, 0f)), size = Vec("_DecalScale" + s, new Vector4(1f, 1f, 1f, 0f)), side = Vec("_DecalSideOffset" + s);   // side: left, right, down, up
            int aspect = Int(own + "AspectRatioMode");
            if (aspect != 0 && map.texture != null)
            {
                float wide = (float)map.texture.width / map.texture.height;
                // 1 makes the longer side fit, 2 the shorter one.
                if (wide > 1f == (aspect == 1)) size.y /= wide; else size.x *= wide;
            }
            var whole = new Vector2(size.x + side.x + side.y, size.y + side.z + side.w);
            if (Mathf.Abs(whole.x) < 1e-5f || Mathf.Abs(whole.y) < 1e-5f) return false;
            var center = new Vector2(at.x + (side.y - side.x) / 2f, at.y + (side.w - side.z) / 2f);
            var t = map.transform;
            var tiling = new Vector2(t.tiling.x / whole.x, t.tiling.y / whole.y);
            map.transform = new UvTransform
            {
                tiling = tiling, offset = t.tiling * .5f - center * tiling + t.offset, scroll = t.scroll, order = UvOrder.RotateThenTile,
                // The speed is multiplied by twice the time.
                pivot = center, rotation = Num("_DecalRotation" + s, 0f), rotationSpeed = Num("_DecalRotationSpeed" + s, 0f) * 2f
            };
            return true;
        }

        AdjustBlock DecalAdjust(string s)
        {
            var ops = new List<ColorOp>();
            if (On("_DecalHueShiftEnabled" + s)) ops.Add(Hue("_DecalHueShift" + s, "_DecalHueShiftColorSpace" + s, "_DecalHueShiftSelectOrShift" + s, "_DecalHueShiftSpeed" + s));
            if (On("_DecalColorAdjustEnabled" + s))
            {
                ops.Add(Step(ColorOpKind.Gamma, Num("_DecalGamma" + s, 1f)));
                ops.Add(Step(ColorOpKind.SaturationLuma, 1f + Num("_DecalSaturation" + s, 0f)));
                ops.Add(Step(ColorOpKind.Brightness, 1f + Num("_DecalBrightness" + s, 0f)));
                UnknownIf(Num("_DecalChromatize" + s, 0f) != 0f, "chromatize", "_DecalChromatize" + s);
            }
            ops.RemoveAll(op => op == null);
            return ops.Count > 0 ? new AdjustBlock { ops = ops } : null;
        }

        // ── Normals, detail, parallax, occlusion ──

        NormalBlock Bumps() => _model.normal ??= new NormalBlock();

        void Normals()
        {
            var map = Map("_BumpMap", TexRole.Normal, ModelField.NormalMap, nameof(NormalLayer.map));
            if (map != null) Bumps().first = new NormalLayer { map = map, scale = Number("_BumpScale", 1f, ModelField.NormalMap, nameof(NormalLayer.scale)) };
            if (On("_UseBump2ndMap") && Map("_Bump2ndMap", TexRole.Normal, ModelField.NormalSecond, nameof(NormalLayer.map)) is TexInput second)
                Bumps().second = new NormalLayer
                {
                    map = second, scale = Number("_Bump2ndScale", 1f, ModelField.NormalSecond, nameof(NormalLayer.scale)), mask = Mask("_Bump2ndScaleMask", ModelField.NormalSecond, nameof(NormalLayer.mask))
                };
            UnknownIf(On("_EnableBentNormal"), "bentNormal", "_EnableBentNormal");
        }

        void Detail()
        {
            if (!On("_DetailEnabled")) return;
            // Red is for the color, green for the normal.
            var mask = Tex("_DetailMask", TexRole.Data);
            var bumps = Map("_DetailNormalMap", TexRole.Normal, ModelField.NormalSecond, nameof(NormalLayer.map));
            float scale = Num("_DetailNormalMapScale", 1f);
            if (bumps != null && _model.normal?.second != null) Unknown("thirdNormal", "_DetailNormalMap");
            else if (bumps != null && scale != 0f)
            {
                Note(ModelField.NormalSecond, nameof(NormalLayer.scale), "_DetailNormalMapScale");
                if (mask != null) Note(ModelField.NormalSecond, nameof(NormalLayer.mask), "_DetailMask");
                Bumps().second = new NormalLayer { map = bumps, scale = scale, mask = mask == null ? null : ScalarInput.From(mask, 1) };
            }

            var color = Map("_DetailTex", TexRole.Color, ModelField.DetailAlbedo, nameof(DetailBlock.albedo));
            float strength = Num("_DetailTexIntensity", 1f);
            if (color == null || strength <= 0f) return;
            _model.detail = new DetailBlock { albedo = color, mode = DetailMode.X2Srgb, strength = strength, mask = mask == null ? null : ScalarInput.From(mask, 0) };
            Note(ModelField.DetailAlbedo, nameof(DetailBlock.strength), "_DetailTexIntensity");
            if (mask != null) Note(ModelField.DetailAlbedo, nameof(DetailBlock.mask), "_DetailMask");
            var tint = Col("_DetailTint", Color.white, out _) * Num("_DetailBrightness", 1f);
            if (tint.Equals(ColorValue.White)) return;
            // Where the detail counts in full everywhere, its color is one more factor of the main color.
            if (mask == null && strength == 1f) { _model.baseColor.color *= tint; Note(ModelField.BaseColor, nameof(BaseBlock.color), "_DetailTint"); }
            else Unknown("detailTint", "_DetailTint");
        }

        void Height()
        {
            if (!On("_PoiParallax") || !(Mask("_HeightMap", ModelField.Height, nameof(HeightBlock.map)) is ScalarInput map)) return;
            _model.height = new HeightBlock
            {
                map = map, amplitude = Number("_HeightStrength", 0.005f, ModelField.Height, nameof(HeightBlock.amplitude)), center = Mathf.Clamp01(.5f - Num("_HeightOffset", 0f)), steepParallax = true
            };
            UnknownIf(Tex("_Heightmask", TexRole.Data) != null, "heightMask", "_Heightmask");
            UnknownIf(Int("_ParallaxUV") != 0, "heightUv", "_ParallaxUV");
        }

        /// <summary>The darkest of up to four channels, each with its own strength. Multiplied it is the same for one channel, and close for more.</summary>
        void Occlusion()
        {
            var tex = Tex("_LightingAOMaps", TexRole.Data);
            int count = 0;
            var v = tex == null ? null : Channels(tex, "_LightDataAOStrength", out count);
            if (v == null) return;
            v.sourceProperty = Name("_LightDataAOStrengthR");
            _model.occlusion = v;
            Note(ModelField.Occlusion, null, "_LightingAOMaps", code: count > 1 ? "maskChannels" : null);
            Note(ModelField.Occlusion, nameof(ScalarInput.scale), "_LightDataAOStrengthR");
            Global("_LightDataAOGlobalMaskR");
        }
    }
}
