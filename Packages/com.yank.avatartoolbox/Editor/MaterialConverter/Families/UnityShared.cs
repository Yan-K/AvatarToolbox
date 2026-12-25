using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>What the families of Unity's own shaders share: how they are found, their render states, and Unity's functions that set the keywords.</summary>
    internal abstract class UnityFamily : ShaderFamily
    {
        protected const string BuiltInGuid = "0000000000000000f000000000000000";

        static readonly int s_directEmission = Enum.GetNames(typeof(MaterialGlobalIlluminationFlags)).Contains("RealtimeDirectEmission") ? 8 : 0;
        static readonly MethodInfo s_validate = typeof(ShaderGUI).Assembly.GetType("UnityEditor.ShaderGUIUtility")?
            .GetMethod("ValidateMaterial", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Material) }, null);

        public sealed override FamilyGroup Group => FamilyGroup.General;

        public override DetectResult Detect(IMaterialAccess source)
        {
            var found = base.Detect(source);
            if (found != null || source.ShaderName == null) return found;
            // A material that only exists in memory has no guid.
            var v = Variants().FirstOrDefault(x => x.shaderName == source.ShaderName);
            return v == null ? null : new DetectResult { variant = v.id, compatKey = v.compatKey, evidence = "name" };
        }

        // ── Render states ──

        protected static int StandardQueue(SurfaceMode mode) => mode == SurfaceMode.Opaque ? 2000 : mode == SurfaceMode.Cutout ? 2450 : 3000;

        /// <param name="multiplied">The shader itself multiplies the color by alpha.</param>
        protected static SurfaceMode ModeOf(BlendMode src, BlendMode dst, bool clips, bool multiplied)
        {
            if (src == BlendMode.One && dst == BlendMode.Zero) return clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
            if (src == BlendMode.SrcAlpha && dst == BlendMode.OneMinusSrcAlpha) return SurfaceMode.Transparent;
            if (src == BlendMode.One && dst == BlendMode.OneMinusSrcAlpha) return multiplied ? SurfaceMode.Transparent : SurfaceMode.PremultipliedTexture;
            if ((src == BlendMode.SrcAlpha || src == BlendMode.One) && dst == BlendMode.One) return SurfaceMode.Additive;
            if (src == BlendMode.OneMinusDstColor && dst == BlendMode.One || src == BlendMode.One && dst == BlendMode.OneMinusSrcColor) return SurfaceMode.SoftAdditive;
            if (src == BlendMode.DstColor && dst == BlendMode.SrcColor) return SurfaceMode.Multiply2x;
            if (src == BlendMode.DstColor && (dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha) || src == BlendMode.Zero && dst == BlendMode.SrcColor) return SurfaceMode.Multiply;
            return SurfaceMode.Custom;
        }

        protected static void ReadBlend(SurfaceBlock s, SurfaceMode mode, BlendMode src, BlendMode dst, BlendMode srcAlpha, BlendMode dstAlpha)
        {
            s.mode = mode; s.srcColor = src; s.dstColor = dst; s.srcAlpha = srcAlpha; s.dstAlpha = dstAlpha;
        }

        protected static int QueueOffset(IMaterialAccess source, SurfaceMode mode) => source.RenderQueue < 0 ? 0 : source.RenderQueue - StandardQueue(mode);

        // ── Unity's own functions ──

        /// <summary>Lets the shader's inspector set keywords and the like from the properties, as it does after every edit. Whoever calls it has set the same before, for the case that it can't be called.</summary>
        protected static void Validate(Material material)
        {
            try { s_validate?.Invoke(null, new object[] { material }); }
            catch (TargetInvocationException) { }
        }

        /// <summary>Emission is on or off by these flags, not by its color. From 6000.7 on there is one more, and URP there shows no emission without it.</summary>
        protected static MaterialGlobalIlluminationFlags EmissionFlags(EmissionBlock emission, bool urp)
        {
            if (emission == null) return MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            int flags = (int)emission.gi & ~(int)MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            // 1 = realtime, 2 = baked. URP 17.0 needs one of them.
            if (urp) flags |= ((flags & 3) == 0 ? 2 : 0) | s_directEmission;
            return (MaterialGlobalIlluminationFlags)flags;
        }

        /// <summary>The flags of an emission that gives no light now. On goes without the baked bit: with it the inspectors switch a black one off (MaterialEditor.FixupEmissiveFlag), and baking gets nothing from it anyway. URP takes realtime for on.</summary>
        internal static MaterialGlobalIlluminationFlags DarkFlags(EmissionBlock dark, bool urp) =>
            dark.off ? MaterialGlobalIlluminationFlags.EmissiveIsBlack : (MaterialGlobalIlluminationFlags)((int)dark.gi & ~6 | (urp ? 1 | s_directEmission : 0));

        /// <summary>WriteDarkEmission under the names of Standard and URP Lit: color, texture, and the switch as the source has it. Keyword and flags agree, so the next edit leaves them alone.</summary>
        /// <param name="main">The texture whose ST the emission goes with.</param>
        internal static bool DarkEmission(EmissionBlock dark, IMaterialAccess target, string main, bool urp)
        {
            if (!UnityWriter.Dark(dark, out var map, out var color) || !UnityWriter.Fits(map, LilUv.Of(target, main))) return false;
            target.SetColor("_EmissionColor", color, 1f);
            if (map != null) target.SetTexture("_EmissionMap", map);
            target.SetKeyword("_EMISSION", !dark.off);
            target.Material.globalIlluminationFlags = DarkFlags(dark, urp);
            return true;
        }

        protected static bool HasTexture(IMaterialAccess target, string property) => target.Has(property) && target.Material.GetTexture(property) != null;

        protected static TargetCaps Can(int emissions, ModelField[] exact, ModelField[] approx, ModelField[] bake)
        {
            var caps = new TargetCaps { emissions = emissions };
            foreach (var f in exact) caps.fields.Add(f, WriteCap.Exact);
            foreach (var f in approx) caps.fields.Add(f, WriteCap.Approx);
            foreach (var f in bake) caps.fields.Add(f, WriteCap.Bake);
            return caps;
        }
    }

    /// <summary>The same inputs under the names of Standard and of URP Lit.</summary>
    internal sealed class PbrNames
    {
        public string map, color, smoothness, mapSmoothness, reflections;   // mapSmoothness = the multiplier when smoothness comes from a texture

        public static readonly PbrNames Standard = new PbrNames { map = "_MainTex", color = "_Color", smoothness = "_Glossiness", mapSmoothness = "_GlossMapScale", reflections = "_GlossyReflections" };
        public static readonly PbrNames Urp = new PbrNames { map = "_BaseMap", color = "_BaseColor", smoothness = "_Smoothness", mapSmoothness = "_Smoothness", reflections = "_EnvironmentReflections" };
    }

    /// <summary>Reads properties into the model and notes for the report where each value came from.</summary>
    internal sealed class UnityReader
    {
        public readonly IMaterialAccess source;
        public readonly MaterialModel model;
        readonly List<ReportEntry> _report;

        public UnityReader(IMaterialAccess source, ReadResult result) { this.source = source; model = result.model; _report = result.report; }

        public void Note(ModelField field, string member, string property, int index = -1, string code = null) => _report.Add(new ReportEntry
        {
            field = field, index = index, member = member, property = property, isDefault = property != null && source.IsDefault(property),
            grade = code == null ? Grade.Exact : Grade.Approx, code = code
        });

        public void Warn(string code, string property, params string[] args) => _report.Add(new ReportEntry { kind = ReportKind.Warning, property = property, code = code, args = args });

        public float Number(string property, float fallback, ModelField field, string member) { Note(field, member, property); return source.GetFloat(property, fallback); }

        public ColorValue Color(string property, ColorValue fallback, ModelField field, string member, int index = -1) { Note(field, member, property, index); return source.GetColor(property, fallback, out _); }

        /// <summary>A texture that goes with the ST of the main texture; its own does nothing.</summary>
        public TexInput Map(string property, TexRole role, ModelField field, string member, int index = -1)
        {
            var tex = source.GetTexture(property, role, UvBase.Main, false);
            if (tex != null) Note(field, member, property, index);
            return tex;
        }

        /// <summary>One whose shader acts as if there was none when the file is gone: the numbers beside it count then.</summary>
        public TexInput MapOrNumber(string property, TexRole role, ModelField field, string member) => source.GetTexture(property, role, UvBase.Main, false) is TexInput t && t.IsMissing ? null : Map(property, role, field, member);

        /// <summary>The main texture, its ST and the color.</summary>
        public void Base(string map, string color)
        {
            var b = model.baseColor;
            if (map != null)
            {
                b.map = Map(map, TexRole.Color, ModelField.BaseMap, nameof(BaseBlock.map));
                St(map, out model.mainUv.tiling, out model.mainUv.offset);
                if (!model.mainUv.IsIdentity) Note(ModelField.MainUvTiling, null, map + "_ST");
            }
            if (color == null) return;
            b.color = source.GetColor(color, ColorValue.White, out b.opacity);
            Note(ModelField.BaseColor, nameof(BaseBlock.color), color);
        }

        /// <summary>The ST of a texture slot, also of an empty one.</summary>
        public void St(string property, out Vector2 tiling, out Vector2 offset)
        {
            tiling = Vector2.one; offset = Vector2.zero;
            var saved = model.native?.props.FirstOrDefault(p => p.name == property && p.type == NativeType.Texture);
            if (saved != null) { tiling = saved.tiling; offset = saved.offset; }
            else if (source.ShaderName != null) source.GetTiling(property, out tiling, out offset);
        }

        public void Cutoff() => model.surface.cutoff = Number("_Cutoff", 0.5f, ModelField.SurfaceCutout, nameof(SurfaceBlock.cutoff));

        public void Queue(int offset, string property = null)
        {
            model.surface.queueOffset = offset;
            if (offset != 0) Note(ModelField.SurfaceQueue, nameof(SurfaceBlock.queueOffset), property);
        }

        /// <summary>A texture without its keyword does nothing until the next edit switches it on, and the other way round. It is read as it will be then.</summary>
        public void ExpectKeyword(string keyword, bool expected, string property)
        {
            if (source.Keyword(keyword) == expected) return;
            // A missing file has its own warning.
            if (expected || source.GetTexture(property, TexRole.Data, UvBase.Main, false)?.IsMissing != true) Warn("keywordMismatch", property, keyword);
        }

        // ── The inputs Standard and URP Lit have in common ──

        /// <param name="specular">The Specular workflow.</param>
        /// <param name="inAlpha">Smoothness is in the alpha of the main texture.</param>
        public void Pbr(PbrNames n, bool specular, bool inAlpha)
        {
            var pbr = model.pbr = new PbrBlock { workflow = specular ? PbrWorkflow.Specular : PbrWorkflow.Metallic };
            TexInput map;
            if (specular)
            {
                map = pbr.specularMap = MapOrNumber("_SpecGlossMap", TexRole.Color, ModelField.PbrSpecularWorkflow, nameof(PbrBlock.specularMap));
                pbr.specular = map != null ? ColorValue.White : Color("_SpecColor", ColorValue.Gray(Mathf.GammaToLinearSpace(0.2f)), ModelField.PbrSpecularWorkflow, nameof(PbrBlock.specular));
            }
            else
            {
                map = MapOrNumber("_MetallicGlossMap", TexRole.Data, ModelField.PbrMetallic, nameof(PbrBlock.metallic));
                pbr.metallic = map != null ? ScalarInput.From(map, 0) : ScalarInput.Const(Number("_Metallic", 0f, ModelField.PbrMetallic, nameof(PbrBlock.metallic)));
                pbr.metallic.sourceProperty = map != null ? null : "_Metallic";
            }
            var from = inAlpha ? model.baseColor.map : map;
            string property = inAlpha || map != null ? n.mapSmoothness : n.smoothness;
            float smoothness = Number(property, property == "_GlossMapScale" ? 1f : 0.5f, ModelField.PbrSmoothness, nameof(PbrBlock.smoothness));
            pbr.smoothness = from != null ? ScalarInput.From(from, 3, smoothness) : ScalarInput.Const(smoothness);
            pbr.smoothness.sourceProperty = property;
            model.baseColor.ignoreMapAlpha = inAlpha;
            Switches(n.reflections);
        }

        public void Switches(string reflections)
        {
            model.pbr.highlight = Number("_SpecularHighlights", 1f, ModelField.PbrHighlight, nameof(PbrBlock.highlight)) != 0f ? 1f : 0f;
            model.pbr.environment = Number(reflections, 1f, ModelField.PbrEnvironment, nameof(PbrBlock.environment)) != 0f ? 1f : 0f;
        }

        public void NormalMap()
        {
            var map = Map("_BumpMap", TexRole.Normal, ModelField.NormalMap, nameof(NormalLayer.map));
            if (map != null) Normals().first = new NormalLayer { map = map, scale = Number("_BumpScale", 1f, ModelField.NormalMap, nameof(NormalLayer.scale)) };
        }

        public NormalBlock Normals() => model.normal ??= new NormalBlock();

        public void Occlusion()
        {
            var map = Map("_OcclusionMap", TexRole.Data, ModelField.Occlusion, null);
            if (map == null) return;
            float strength = Number("_OcclusionStrength", 1f, ModelField.Occlusion, nameof(ScalarInput.scale));
            model.occlusion = ScalarInput.From(map, 1, strength, 1f - strength);
            model.occlusion.sourceProperty = "_OcclusionStrength";
        }

        public void Height(float fallback)
        {
            var map = Map("_ParallaxMap", TexRole.Data, ModelField.Height, nameof(HeightBlock.map));
            if (map != null && !map.IsMissing) model.height = new HeightBlock { map = ScalarInput.From(map, 1), amplitude = Number("_Parallax", fallback, ModelField.Height, nameof(HeightBlock.amplitude)) };
        }

        /// <param name="on">The shader's switch for it.</param>
        public void Emission(bool fades, bool on = true)
        {
            var color = source.GetColor("_EmissionColor", ColorValue.Black, out _);
            if (on && !color.IsBlack) Add(); else Dark(!on, "_EmissionColor", Add);

            void Add()
            {
                var map = source.GetTexture("_EmissionMap", TexRole.Color, UvBase.Main, false);
                int i = model.emissions.Count;
                Note(ModelField.Emission, nameof(EmissionBlock.color), "_EmissionColor", i);
                if (map != null) Note(ModelField.Emission, nameof(EmissionBlock.map), "_EmissionMap", i);
                model.emissions.Add(new EmissionBlock { color = color, map = map, fadeWithAlpha = fades, gi = source.GlobalIllumination });
            }
        }

        /// <summary>An emission that gives no light now (MaterialModel.darkEmission), when there is none that does. One that is on counts as it is. One that is off, or black in a shader without a switch, is what every new material has: somebody has to have set it up.</summary>
        /// <param name="off">Null = the shader has no switch for it.</param>
        /// <param name="color">The property of its color.</param>
        /// <param name="add">Reads it into the list, as one that gives light.</param>
        /// <param name="toggle">The property that switches it on; null = there is none.</param>
        public void Dark(bool? off, string color, Action add, string toggle = null)
        {
            if (model.emissions.Count > 0 || model.darkEmission != null) return;
            // Without the shader nothing says what the default is; most have white.
            var usual = source.ShaderName == null ? ColorValue.White : ColorValue.Black;
            DarkReader.Read(source, model, _report, off == true, off == false ? null : (Func<EmissionBlock, bool>)(e => DarkReader.IsSetUp(e, source, color, usual)), add, toggle);
        }

        /// <param name="urp">The ST comes on top of the main one, there is only the first UV set, and the color has a strength.</param>
        public void Detail(bool urp)
        {
            var uvBase = urp ? UvBase.Main : UvBase.Raw;
            var color = source.GetTexture("_DetailAlbedoMap", TexRole.Color, uvBase); var bumps = source.GetTexture("_DetailNormalMap", TexRole.Normal, uvBase, false);
            if (color == null && bumps == null) return;
            // Both use the ST of the color texture, and one UV set.
            var uv = !urp && source.GetFloat("_UVSec", 0f) != 0f ? UvSource.Uv1 : UvSource.Uv0;
            St("_DetailAlbedoMap", out var tiling, out var offset);
            foreach (var t in new[] { color, bumps }) if (t != null) { t.uv = uv; t.transform.tiling = tiling; t.transform.offset = offset; }
            if (tiling != Vector2.one || offset != Vector2.zero) Note(ModelField.TexOwnTiling, null, "_DetailAlbedoMap_ST");
            if (uv != UvSource.Uv0) Note(ModelField.TexUvSet, null, "_UVSec");

            var mask = source.GetTexture("_DetailMask", TexRole.Data, UvBase.Main, false);
            if (color != null && !color.IsMissing)
            {
                Note(ModelField.DetailAlbedo, nameof(DetailBlock.albedo), "_DetailAlbedoMap");
                model.detail = new DetailBlock { albedo = color, mode = urp ? DetailMode.X2Linear : DetailMode.X2Srgb, mask = mask == null ? null : ScalarInput.From(mask, 3) };
                if (urp) model.detail.strength = Number("_DetailAlbedoMapScale", 1f, ModelField.DetailAlbedo, nameof(DetailBlock.strength));
                if (mask != null) Note(ModelField.DetailAlbedo, nameof(DetailBlock.mask), "_DetailMask");
            }
            if (bumps == null || bumps.IsMissing) return;
            Note(ModelField.NormalSecond, nameof(NormalLayer.map), "_DetailNormalMap");
            var block = Normals();
            block.second = new NormalLayer { map = bumps, scale = Number("_DetailNormalMapScale", 1f, ModelField.NormalSecond, nameof(NormalLayer.scale)), mask = mask == null ? null : ScalarInput.From(mask, 3) };
            block.secondBlend = urp ? NormalBlend.Rnm : NormalBlend.Whiteout;
            block.secondMaskLerp = true;
            if (mask != null) Note(ModelField.NormalSecond, nameof(NormalLayer.mask), "_DetailMask");
        }
    }
}
