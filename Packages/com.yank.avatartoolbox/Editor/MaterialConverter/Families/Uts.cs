using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    /// <summary>What UnityChanToonShader and Unity Toon Shader have in common: nearly all properties and formulas. Only names, GUIDs and formulas of their shaders are used (q13).</summary>
    internal abstract class UtsFamily : ShaderFamily
    {
        public const string KeyFiles = "uts2", KeySrp = "uts2.srp", Key3 = "uts3";
        /// <summary>The same number for Toon_DoubleShadeWithFeather of UTS2 and Toon (Built-in) of Unity Toon Shader up to 0.7: the material has to tell them apart.</summary>
        public const string SharedGuid = "9baf30ce95c751649b14d96da3a4b4d5";

        protected const PipelineMask All = PipelineMask.BuiltIn | PipelineMask.Urp | PipelineMask.Hdrp;

        public override FamilyGroup Group => FamilyGroup.Toon;
        public override IReadOnlyList<string> Marks => new[] { "_utsTechnique", "_ClippingMode", "_utsVersionX", "_isUnityToonshader" };

        /// <summary>The URP and HDRP shaders of UTS2 have the number of their version; Unity Toon Shader has it only up to 0.12, next to a mark of its own. Null = not one of them. The one for URP's 2D renderer has other properties.</summary>
        protected static VariantInfo Known(string shader, Func<string, string> mark)
        {
            if (mark("_utsTechnique") == null || shader.StartsWith("Toon/Toon 3D as 2D", StringComparison.Ordinal)) return null;
            bool keywords = mark("_ClippingMode") != null, srp = keywords && mark("_utsVersionX") != null && mark("_isUnityToonshader") == null;
            bool urp = shader.IndexOf("Universal", StringComparison.Ordinal) >= 0 || shader.IndexOf("URP", StringComparison.Ordinal) >= 0, hdrp = shader.IndexOf("HDRP", StringComparison.Ordinal) >= 0;
            return new VariantInfo
            {
                displayName = shader, compatKey = !keywords ? KeyFiles : srp ? KeySrp : Key3, canWrite = !hdrp || !srp,
                pipelines = !keywords ? PipelineMask.BuiltIn : hdrp ? PipelineMask.Hdrp : urp || srp ? PipelineMask.Urp : All
            };
        }

        public static UtsKind KindOf(string compatKey) => compatKey == Key3 ? UtsKind.Uts3 : compatKey == KeySrp ? UtsKind.Srp : UtsKind.Files;

        public override DetectResult MatchGuid(string guid, long fileId) => guid == SharedGuid ? null : base.MatchGuid(guid, fileId);

        /// <summary>For a shader that is gone: a material of Unity Toon Shader has settings the files of UTS2 never had.</summary>
        protected static bool IsShared(IMaterialAccess source, out bool three)
        {
            three = source.Has("_ClippingMode") || source.Has("_AutoRenderQueue");
            return source.ShaderName == null && source.ShaderGuid == SharedGuid;
        }

        public override ShaderPropertyFlags SavedFlags(string property) => property == "_Emissive_Color" || property == "_ColorShift" || property == "_ViewShift" ? ShaderPropertyFlags.HDR : ShaderPropertyFlags.None;

        public override void Read(IMaterialAccess source, DetectResult detected, ReadResult result)
        {
            var shape = UtsShape.Of(source, KindOf(detected.compatKey), source.ShaderName ?? Variant(detected.variant)?.shaderName, true);
            if (result.model.native != null) result.model.native.familyData = shape;
            new UtsReader(source, result, shape).Read();
        }

        /// <summary>Between the three everything goes over by name, so the source says what the material is.</summary>
        protected static UtsShape ShapeOf(MaterialModel model, WriteOptions options, UtsKind kind)
        {
            if (!options.KeepsRenderState || !(model.native?.familyData is UtsShape own)) return UtsShape.For(model, kind);
            own = own.Clone(); own.kind = kind;
            return own;
        }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            var kind = KindOf(Variant(variant)?.compatKey);
            new UtsWriter(model, target, kind == UtsKind.Files ? FileOf(target, variant) : UtsShape.For(model, kind), options, result).Write();
        }

        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) =>
            new UtsWriter(new MaterialModel { mainUv = LilUv.Of(target, "_MainTex") }, target, new UtsShape { kind = KindOf(Variant(variant)?.compatKey) }, new WriteOptions { allowBake = false }, new WriteResult()).DarkEmission(dark);

        /// <summary>The names are the same in all of them, so nothing is lost: angel ring, animated emission, all masks. Then the render state is set the way the target has it, as their own converter does (q13 §6).</summary>
        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!(native.familyData is UtsShape from)) return false;
            var kind = KindOf(Variant(variant)?.compatKey);
            var shape = from.Clone(); shape.kind = kind; shape.onlyOutline = false; shape.tessellation = variant.IndexOf("Tessellation", StringComparison.Ordinal) >= 0;
            if (kind == UtsKind.Files) { shape = FileOf(target, variant); shape.fromPosition = from.fromPosition; shape.animated = from.animated; }
            new UtsNative(native, target, from, shape, options, result).Write();
            return true;
        }

        /// <summary>The shader is chosen by now, so it says what it can do.</summary>
        static UtsShape FileOf(IMaterialAccess target, string variant) => variant.StartsWith(UtsShaders.Root, StringComparison.Ordinal) ? UtsShape.OfFile(variant) : UtsShape.Of(target, UtsKind.Files, null, false);

        /// <summary>The clipping is a part of the render state, whatever its numbers are.</summary>
        public override bool? KeepsInMapOnly(string property) =>
            property == "_Clipping_Level" || property == "_Tweak_transparency" || property == "_IsBaseMapAlphaAsClippingMask" || property == "_Inverse_Clipping" || property == "_StencilNo" ? true : (bool?)null;

        public override TargetCaps Caps(string variant)
        {
            var kind = KindOf(Variant(variant)?.compatKey);
            var caps = new TargetCaps { layers = 0, matcaps = 1, rims = 1, emissions = 1, shadeSteps = 2 };
            void Add(WriteCap cap, params ModelField[] fields) { foreach (var f in fields) caps.fields[f] = cap; }
            Add(WriteCap.Exact, MainUvTiling, TexOwnTiling, SurfaceCutout, SurfaceTransparent, SurfaceCull, SurfaceQueue, BaseMap, BaseColor, NormalMap, LightingUnlit, LightingFlat, LightingDirection, LightingReceiveShadow,
                ShadeStep1, ShadeStep2, ShadeColorAlbedo, ShadeColorMap, ModelField.ToonSpec, ModelField.Matcap, MatcapAfter, MatcapUnlit, MatcapMask, MatcapCustomNormal, ModelField.Rim, RimUnlit, RimMask,
                ModelField.Emission, ModelField.Outline, OutlineMask, OutlineMap, OutlineAlbedoTint, OutlineUnlit, VrcFallback);
            Add(WriteCap.Approx, SurfaceStencil, LightingLambert, LightingMinMax, ShadeStep3, ShadeRamp, MatcapBefore, MatcapBlend, RimEdge, RimDirection, OutlineScreen, OutlineDepthOffset);
            Add(WriteCap.Bake, SurfacePremultipliedTexture, BaseAdjust, AlphaMask, ModelField.Layers, ModelField.LayerBlend, LayerDecal, DetailAlbedo, ShadeStrengthMask, ShadeBorderMap, EmissionMask, EmissionOwnUv);
            if (kind != UtsKind.Files) Add(WriteCap.Exact, SurfaceStencil);
            return caps;
        }
    }

    /// <summary>UnityChanToonShader 2: 110 files for the Built-in pipeline, chosen by what a material needs, and one shader for URP. Its shader for HDRP, the ones for mobile and with tessellation are only read.</summary>
    internal sealed class Uts2 : UtsFamily
    {
        public const string Main = UtsShaders.Root + "Toon_DoubleShadeWithFeather", Urp = "Universal Render Pipeline/Toon";

        static readonly VariantInfo[] s_variants = UtsShaders.Files.Select(f =>
        {
            string name = UtsShaders.Root + f.name;
            bool only = f.name.StartsWith("Mobile/", StringComparison.Ordinal) || f.name.StartsWith("Tessellation/", StringComparison.Ordinal) || f.name.StartsWith("Helper/", StringComparison.Ordinal);
            return new VariantInfo { id = name, shaderName = name, shaderGuid = f.guid, displayName = name == Main ? "UnityChanToonShader" : null, compatKey = KeyFiles, group = "uts2", isMain = name == Main, canWrite = !only };
        }).Concat(new[]
        {
            new VariantInfo { id = Urp, shaderName = Urp, shaderGuid = "766736548846cdf459a9766614dcccab", displayName = "UnityChanToonShader", compatKey = KeySrp, group = "uts2", isMain = true, pipelines = PipelineMask.Urp },
            new VariantInfo { id = "HDRP/Toon", shaderName = "HDRP/Toon", shaderGuid = "873188af6a7b5ca49aa69929a5d863c1", compatKey = KeySrp, group = "uts2", pipelines = PipelineMask.Hdrp, canWrite = false },
            new VariantInfo { id = "HDRP/ToonTessellation", shaderName = "HDRP/ToonTessellation", shaderGuid = "6499b7b5ccaae6944ae5fe89b016c50b", compatKey = KeySrp, group = "uts2", pipelines = PipelineMask.Hdrp, canWrite = false }
        }).ToArray();

        public override string Id => "uts2";
        public override string DisplayName => "UnityChanToonShader";
        public override int Order => 60;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;

        public override VariantInfo Recognize(string shader, Func<string, string> mark) { var v = Known(shader, mark); return v?.compatKey == Key3 ? null : v; }

        public override DetectResult Detect(IMaterialAccess source)
        {
            if (!IsShared(source, out bool three)) return base.Detect(source);
            return three ? null : new DetectResult { variant = Main, compatKey = KeyFiles, evidence = "guid", confidence = source.Has("_utsVersion") ? 1f : 0.6f };
        }

        /// <summary>The row stands for all files and for URP; any other choice is that very shader.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            var names = new List<string>();
            if (asked != null && asked.canWrite && !asked.isMain) names.Add(asked.id);
            else
            {
                names.Add(ShapeOf(model, options, UtsKind.Files).AsFile().FileName); names.Add(Main);
                names.Insert(ActivePipeline.Current == PipelineMask.Urp ? 0 : 2, Urp);
            }
            return First(names, out variant);
        }

        Shader First(IEnumerable<string> names, out string variant)
        {
            foreach (string name in names)
            {
                var shader = Variant(name)?.Load();
                if (shader != null) { variant = name; return shader; }
            }
            variant = null;
            return null;
        }
    }

    /// <summary>Unity Toon Shader (UTS3): one shader for the Built-in pipeline, URP and HDRP, and one more with tessellation. In 0.12, the last one for Unity 2022.3, they have other names, but the same GUIDs. The two shaders it had before 0.8 are only read.</summary>
    internal sealed class Uts3 : UtsFamily
    {
        public const string Main = "Toon/Toon", Tessellation = "Toon/Toon (Tessellation)", OldBuiltIn = "Toon (Built-in)", Main12 = "Toon", Tessellation12 = "Toon(Tessellation)";

        static readonly VariantInfo[] s_variants =
        {
            new VariantInfo { id = Main, shaderName = Main, shaderGuid = "be891319084e9d147b09d89e80ce60e0", displayName = "Unity Toon Shader", compatKey = Key3, isMain = true, pipelines = All },
            new VariantInfo { id = Tessellation, shaderName = Tessellation, shaderGuid = "e4468eb8a8320f7488ddbb0e591f9fbc", displayName = "Unity Toon Shader (Tessellation)", compatKey = Key3, pipelines = All },
            // Without its GUID, which a file of UTS2 has as well.
            new VariantInfo { id = OldBuiltIn, shaderName = OldBuiltIn, compatKey = Key3, canWrite = false },
            new VariantInfo { id = "ToonTessellation (Built-in)", shaderName = "ToonTessellation (Built-in)", shaderGuid = "31dfbecc7cb879847aa8626f0d30ec43", compatKey = Key3, canWrite = false }
        };

        public override string Id => "uts3";
        public override string DisplayName => "Unity Toon Shader";
        public override int Order => 61;
        public override IReadOnlyList<VariantInfo> Variants() => s_variants;

        public override VariantInfo Recognize(string shader, Func<string, string> mark) { var v = Known(shader, mark); return v?.compatKey == Key3 ? v : null; }

        public override DetectResult Detect(IMaterialAccess source)
        {
            if (IsShared(source, out bool three)) return three ? new DetectResult { variant = OldBuiltIn, compatKey = Key3, evidence = "guid" } : null;
            var found = base.Detect(source);
            // By its name in 0.12 it is still one of the table.
            if (found != null && source.ShaderName is string name && (name == Main12 || name == Tessellation12)) found.variant = name == Main12 ? Main : Tessellation;
            return found;
        }

        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            foreach (var v in asked != null && asked.canWrite ? new[] { asked } : new[] { Variant(Main), Variant(Tessellation) })
            {
                var shader = v.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }
    }
}
