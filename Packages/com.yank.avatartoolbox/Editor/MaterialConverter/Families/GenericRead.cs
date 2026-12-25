using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    internal sealed partial class GenericFamily
    {
        /// <summary>Reads what the names tell. The profile goes into native.familyData, so that a generic writer knows what went through the model.</summary>
        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var model = result.model;
            var from = source.ShaderName != null ? ShaderProfile.Of(source.Material.shader) : ShaderProfile.Of(model.native, source.ShaderGuid, source.ShaderFileId);
            if (model.native != null && model.native.familyData == null) model.native.familyData = from;
            new Reader(source, result, from).Run();
        }

        /// <summary>Whether the shader has this keyword at all. Unknown (shader gone) = false.</summary>
        internal static bool Declares(Shader shader, string keyword) => shader != null && shader.keywordSpace.FindKeyword(keyword).isValid;

        sealed class Reader
        {
            readonly IMaterialAccess s;
            readonly MaterialModel m;
            readonly ShaderProfile p;
            readonly UnityReader r;
            readonly List<ReportEntry> _report;
            readonly Shader _shader;

            public Reader(IMaterialAccess source, ReadResult result, ShaderProfile profile)
            {
                s = source; m = result.model; p = profile; r = new UnityReader(source, result); _report = result.report;
                _shader = source.ShaderName != null ? source.Material.shader : null;
            }

            public void Run()
            {
                r.Base(p[Slot.BaseMap], p[Slot.BaseColor]);
                Normal();
                Pbr();
                Occlusion();
                Emission();
                Height();
                Surface();
                Alpha();
                if ((p.shaderName ?? "").IndexOf("Unlit", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    m.lighting.model = LightingModel.Unlit; m.lighting.unlit = 1f;
                    Note(ModelField.LightingUnlit, null, null, FieldConfidence.Likely);
                }
                Sure();
            }

            // ── Report ──

            /// <summary>Gives every entry the confidence of its property.</summary>
            void Sure()
            {
                for (int i = 0; i < _report.Count; i++)
                    if (_report[i].property != null && p.ConfidenceOf(_report[i].property) != FieldConfidence.Sure) _report[i].confidence = p.ConfidenceOf(_report[i].property);
            }

            void Note(ModelField field, string member, string property, FieldConfidence confidence = FieldConfidence.Sure, int index = -1)
            {
                r.Note(field, member, property, index);
                var entry = _report[_report.Count - 1];
                entry.confidence = confidence != FieldConfidence.Sure ? confidence : p.ConfidenceOf(property);
            }

            bool Has(string property) => property != null && p.Has(property);
            float Number(string property, float fallback) => Has(property) ? s.GetFloat(property, fallback) : fallback;
            int Whole(string property, int fallback) => Has(property) ? s.GetInt(property, fallback) : fallback;

            TexInput Map(string property, TexRole role, ModelField field, string member)
            {
                if (property == null) return null;
                var tex = s.GetTexture(property, role, UvBase.Main, false);
                if (tex == null || tex.IsMissing) return null;
                Note(field, member, property);
                return tex;
            }

            // ── Render state ──

            void Surface()
            {
                var sf = m.surface;
                string tag = s.GetTag("RenderType") ?? p.renderType;
                int queue = s.RenderQueue >= 0 ? s.RenderQueue : p.queue;
                int legacyMode = Has("_Mode") ? Whole("_Mode", 0) : -1;
                bool clips = Number("_AlphaClip", 0f) != 0f || s.Keyword("_ALPHATEST_ON") || legacyMode == 1 || tag == "TransparentCutout" || queue >= 2450 && queue < 2500;
                SurfaceMode mode;
                var confidence = FieldConfidence.Sure;
                if (Has("_SrcBlend") && Has("_DstBlend"))
                {
                    var src = (BlendMode)Whole("_SrcBlend", 1); var dst = (BlendMode)Whole("_DstBlend", 0);
                    mode = ModeOf(src, dst, clips, false);
                    ReadBlend(sf, mode, src, dst, Has("_SrcBlendAlpha") ? (BlendMode)Whole("_SrcBlendAlpha", 1) : src, Has("_DstBlendAlpha") ? (BlendMode)Whole("_DstBlendAlpha", 0) : dst);
                    if (Has("_BlendOp")) sf.colorOp = (BlendOp)Whole("_BlendOp", 0);
                }
                else if (Has("_Surface"))
                {
                    int blend = Whole("_Blend", 0);
                    mode = Number("_Surface", 0f) == 0f ? (clips ? SurfaceMode.Cutout : SurfaceMode.Opaque) : blend == 2 ? SurfaceMode.Additive : blend == 3 ? SurfaceMode.Multiply : SurfaceMode.Transparent;
                    sf.mode = mode;
                }
                else if (legacyMode >= 0) mode = sf.mode = legacyMode == 0 ? SurfaceMode.Opaque : legacyMode == 1 ? SurfaceMode.Cutout : SurfaceMode.Transparent;
                else
                {
                    // Nothing to set it with: the shader is as it is. Tags and queue tell it.
                    bool through = tag == "Transparent" || queue >= 2500;
                    mode = sf.mode = through ? SurfaceMode.Transparent : clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
                    confidence = FieldConfidence.Likely;
                    if (through) { sf.srcColor = BlendMode.SrcAlpha; sf.dstColor = BlendMode.OneMinusSrcAlpha; }
                }
                if (mode != SurfaceMode.Opaque && mode != SurfaceMode.Cutout)
                {
                    Note(ModelField.SurfaceTransparent, nameof(SurfaceBlock.mode), Has("_SrcBlend") ? "_SrcBlend" : Has("_Surface") ? "_Surface" : Has("_Mode") ? "_Mode" : null, confidence);
                    if (m.pbr != null && legacyMode == 3) m.pbr.fadeWithAlpha = false;
                }
                if (clips || mode == SurfaceMode.Cutout)
                {
                    string cutoff = p[Slot.Cutoff];
                    sf.cutoff = Number(cutoff, 0.5f);
                    Note(ModelField.SurfaceCutout, nameof(SurfaceBlock.cutoff), cutoff, confidence);
                }
                sf.zWrite = Has("_ZWrite") ? Number("_ZWrite", 1f) != 0f : mode == SurfaceMode.Opaque || mode == SurfaceMode.Cutout;
                if (Has("_ZTest")) sf.zTest = (CompareFunction)Whole("_ZTest", 4);
                if (Has("_ColorMask")) sf.colorMask = (ColorWriteMask)Whole("_ColorMask", 15);
                if (Has("_AlphaToMask")) sf.alphaToMask = Number("_AlphaToMask", 0f) != 0f; else sf.alphaToMaskUnset = true;
                if (p[Slot.Cull] != null)
                {
                    sf.cull = (CullMode)Mathf.Clamp(Whole(p[Slot.Cull], 2), 0, 2);
                    if (sf.cull != CullMode.Back) Note(ModelField.SurfaceCull, nameof(SurfaceBlock.cull), p[Slot.Cull]);
                }
                if (Has("_StencilRef") || Has("_StencilComp"))
                {
                    var st = new StencilBlock
                    {
                        reference = Whole("_StencilRef", 0), readMask = Whole("_StencilReadMask", 255), writeMask = Whole("_StencilWriteMask", 255), compare = (CompareFunction)Whole("_StencilComp", 8),
                        pass = (StencilOp)Whole("_StencilPass", 0), fail = (StencilOp)Whole("_StencilFail", 0), zFail = (StencilOp)Whole("_StencilZFail", 0)
                    };
                    // 0 is Disabled; a shader that leaves it there tests nothing.
                    if (st.compare == CompareFunction.Disabled) st.compare = CompareFunction.Always;
                    if (!st.IsDefault) { sf.stencil = st; Note(ModelField.SurfaceStencil, null, "_StencilRef"); }
                }
                if (s.RenderQueue >= 0) r.Queue(QueueOffset(s, mode == SurfaceMode.Cutout || mode == SurfaceMode.Opaque ? mode : SurfaceMode.Transparent));
            }

            // ── The look ──

            void Normal()
            {
                var map = Map(p[Slot.NormalMap], TexRole.Normal, ModelField.NormalMap, nameof(NormalLayer.map));
                if (map == null) return;
                float scale = 1f;
                if (p[Slot.NormalScale] != null) { scale = Number(p[Slot.NormalScale], 1f); Note(ModelField.NormalMap, nameof(NormalLayer.scale), p[Slot.NormalScale]); }
                r.Normals().first = new NormalLayer { map = map, scale = scale };
            }

            TexInput MapOf(Part part, ModelField field, string member, out int channel)
            {
                var map = p.MapOf(part);
                channel = map?.ChannelOf(part) ?? -1;
                return map == null ? null : Map(map.property, part == Part.Specular ? TexRole.Color : TexRole.Data, field, member);
            }

            void Pbr()
            {
                bool metal = p[Slot.Metallic] != null || p.MapOf(Part.Metallic) != null, spec = p[Slot.Specular] != null || p.MapOf(Part.Specular) != null;
                bool smooth = p[Slot.Smoothness] != null || p[Slot.Roughness] != null || p.MapOf(Part.Smoothness) != null || p.MapOf(Part.Roughness) != null;
                if (!metal && !spec && !smooth) return;
                bool specular = spec && !metal;
                var pbr = m.pbr = new PbrBlock { workflow = specular ? PbrWorkflow.Specular : PbrWorkflow.Metallic };
                TexInput map;
                int channel;
                if (specular)
                {
                    map = pbr.specularMap = MapOf(Part.Specular, ModelField.PbrSpecularWorkflow, nameof(PbrBlock.specularMap), out channel);
                    // Standard's texture takes the place of the color; others are multiplied by it.
                    bool replaces = map != null && p.MapOf(Part.Specular).property == "_SpecGlossMap";
                    if (p[Slot.Specular] != null && !replaces) pbr.specular = r.Color(p[Slot.Specular], ColorValue.Gray(0.04f), ModelField.PbrSpecularWorkflow, nameof(PbrBlock.specular));
                    else if (map != null) pbr.specular = ColorValue.White;
                }
                else
                {
                    map = MapOf(Part.Metallic, ModelField.PbrMetallic, nameof(PbrBlock.metallic), out channel);
                    float value = Number(p[Slot.Metallic], map != null ? 1f : 0f);
                    bool replaces = map != null && p.MapOf(Part.Metallic).property == "_MetallicGlossMap";
                    if (p[Slot.Metallic] != null && !replaces) Note(ModelField.PbrMetallic, nameof(PbrBlock.metallic), p[Slot.Metallic]);
                    pbr.metallic = map != null ? ScalarInput.From(map, channel, replaces ? 1f : value) : ScalarInput.Const(value);
                    pbr.metallic.sourceProperty = p[Slot.Metallic];
                }

                string packed = map == null ? null : p.MapOf(specular ? Part.Specular : Part.Metallic).property;
                string scaleName = (packed == "_MetallicGlossMap" || packed == "_SpecGlossMap") && Has("_GlossMapScale") ? "_GlossMapScale" : null;
                if (Number("_SmoothnessTextureChannel", 0f) != 0f && m.baseColor.map != null)
                {
                    scaleName ??= p[Slot.Smoothness];
                    pbr.smoothness = ScalarInput.From(m.baseColor.map, 3, Number(scaleName, 1f));
                    m.baseColor.ignoreMapAlpha = true;
                    Note(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), "_SmoothnessTextureChannel");
                }
                else if (MapOf(Part.Smoothness, ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), out channel) is TexInput gloss)
                    pbr.smoothness = ScalarInput.From(gloss, channel, Number(scaleName ?? p[Slot.Smoothness], 1f));
                else if (MapOf(Part.Roughness, ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), out channel) is TexInput rough)
                {
                    float k = Number(p[Slot.Roughness], 1f);
                    pbr.smoothness = ScalarInput.From(rough, channel, -k, 1f);
                    scaleName = p[Slot.Roughness];
                }
                else if (p[Slot.Smoothness] != null) pbr.smoothness = ScalarInput.Const(Number(scaleName = p[Slot.Smoothness], 0.5f));
                else if (p[Slot.Roughness] != null) pbr.smoothness = ScalarInput.Const(1f - Number(scaleName = p[Slot.Roughness], 0.5f));
                scaleName ??= p[Slot.Smoothness];
                if (scaleName != null) Note(ModelField.PbrSmoothness, nameof(PbrBlock.smoothness), scaleName);
                pbr.smoothness.sourceProperty = scaleName;

                if (Has("_SpecularHighlights")) pbr.highlight = Number("_SpecularHighlights", 1f) != 0f ? 1f : 0f;
                string reflections = Has("_GlossyReflections") ? "_GlossyReflections" : Has("_EnvironmentReflections") ? "_EnvironmentReflections" : null;
                if (reflections != null) pbr.environment = Number(reflections, 1f) != 0f ? 1f : 0f;
            }

            void Occlusion()
            {
                var map = MapOf(Part.Occlusion, ModelField.Occlusion, null, out int channel);
                if (map == null) return;
                string name = p[Slot.OcclusionStrength];
                float strength = Number(name, 1f);
                if (name != null) Note(ModelField.Occlusion, nameof(ScalarInput.scale), name);
                m.occlusion = ScalarInput.From(map, channel, strength, 1f - strength);
                m.occlusion.sourceProperty = name;
            }

            void Emission()
            {
                string color = p[Slot.EmissionColor], mapName = p[Slot.EmissionMap], strengthName = p[Slot.EmissionStrength];
                if (color == null && mapName == null) return;
                // A switch the shader has, and that is off: nothing lights up.
                bool switches = Declares(_shader, "_EMISSION"), off = switches && !s.Keyword("_EMISSION");
                float strength = Mathf.Max(0f, Number(strengthName, 1f));
                bool lights = !off && strength > 0f && (color != null ? !s.GetColor(color, ColorValue.Black, out _).IsBlack : s.GetTexture(mapName, TexRole.Color, UvBase.Main, false) != null);
                if (lights) Add();
                // Nothing is seen of this one, so nobody would notice a wrong guess: only with names that are clear.
                else if (Clear(color) && Clear(mapName)) r.Dark(off ? true : switches && color != null ? false : (bool?)null, color ?? mapName, Add);

                bool Clear(string property) => p.ConfidenceOf(property) is FieldConfidence.Sure or FieldConfidence.User;

                void Add()
                {
                    var map = mapName == null ? null : s.GetTexture(mapName, TexRole.Color, UvBase.Main, false);
                    var c = color != null ? s.GetColor(color, ColorValue.Black, out _) : lights || map?.texture != null ? ColorValue.White : ColorValue.Black;
                    int i = m.emissions.Count;
                    if (color != null) Note(ModelField.Emission, nameof(EmissionBlock.color), color, index: i);
                    if (map != null) Note(ModelField.Emission, nameof(EmissionBlock.map), mapName, index: i);
                    if (strengthName != null) Note(ModelField.Emission, nameof(EmissionBlock.strength), strengthName, index: i);
                    m.emissions.Add(new EmissionBlock { color = c, map = map, strength = strength, gi = s.GlobalIllumination });
                }
            }

            void Height()
            {
                var map = Map(p[Slot.HeightMap], TexRole.Data, ModelField.Height, nameof(HeightBlock.map));
                if (map == null) return;
                m.height = new HeightBlock { map = ScalarInput.From(map, p.ChannelOf(Slot.HeightMap)), amplitude = Number(p[Slot.Height], 0.02f) };
                if (p[Slot.Height] != null) Note(ModelField.Height, nameof(HeightBlock.amplitude), p[Slot.Height]);
            }

            void Alpha()
            {
                if (m.surface.mode == SurfaceMode.Opaque && m.surface.cutoff == null) return;
                var map = p[Slot.AlphaMask] == null ? null : s.GetTexture(p[Slot.AlphaMask], TexRole.Data, UvBase.Main, false);
                if (map == null || map.IsMissing) return;
                // Which channel it is, the name does not tell, only the user; most take R.
                Note(ModelField.AlphaMask, nameof(AlphaBlock.mask), p[Slot.AlphaMask], p.Said(MapField.Transparency) ? FieldConfidence.Sure : FieldConfidence.Likely);
                m.alpha = new AlphaBlock { mask = ScalarInput.From(map, p.ChannelOf(Slot.AlphaMask)), combine = AlphaCombine.Multiply };
            }
        }
    }
}
