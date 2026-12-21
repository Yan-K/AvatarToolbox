using System;
using System.Collections.Generic;

namespace YanK.MaterialConverter
{
    // The families of the roadmap that have no reader and writer of their own yet (model.md §3, detection.md §1.2). They read and write through the generic family.
    // Each class stands alone: the batch that gives one its own converter deletes it here and makes a ShaderFamily of the same Id in its own file.

    /// <summary>One line of a table.</summary>
    internal static class PlannedTable
    {
        /// <param name="list">Its line in the target list; null = displayName.</param>
        /// <param name="write">False = only as a source.</param>
        public static VariantInfo V(string id, string name, string guid, string shader, PipelineMask pipelines, string compat, string list = null, string group = null, bool main = false, bool write = true) => new VariantInfo
        {
            id = id, displayName = write ? name : null, listName = write ? list : null, shaderGuid = guid, shaderName = shader, pipelines = pipelines, compatKey = compat, group = group, isMain = main, canWrite = write
        };

        public static bool Starts(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal);
    }

    internal sealed class HdrpFamily : PlannedFamily
    {
        public override string Id => "hdrp";
        public override string DisplayName => "HDRP";
        public override FamilyGroup Group => FamilyGroup.General;
        public override int Order => 3;
        const PipelineMask H = PipelineMask.Hdrp;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("lit", "Lit", "6e4ae4064600d784cac1e41a9e6f2e59", "HDRP/Lit", H, "hdrp.lit", main: true),
            PlannedTable.V("littessellation", "Lit Tessellation", "756bac9090102564582875f4c7e30202", "HDRP/LitTessellation", H, "hdrp.lit"),
            PlannedTable.V("layeredlit", null, "81d02e8644315b742b154842a3a2f98c", "HDRP/LayeredLit", H, "hdrp.layeredlit", write: false),
            PlannedTable.V("layeredlittessellation", null, "eab0538d9d5746246806a9611c04ac4d", "HDRP/LayeredLitTessellation", H, "hdrp.layeredlit", write: false),
            PlannedTable.V("unlit", null, "c4edd00ff2db5b24391a4fcb1762e459", "HDRP/Unlit", H, "hdrp.unlit", write: false),
            PlannedTable.V("decal", null, "1d64af84bdc970c4fae0c1e06dd95b73", "HDRP/Decal", H, null, write: false),
            PlannedTable.V("axf", null, "6510c57cccce5674092bdc0dd1ae98c1", "HDRP/AxF", H, null, write: false),
            PlannedTable.V("terrainlit", null, "eb607f5e8fc16e140b732f33d26c8c31", "HDRP/TerrainLit", H, null, write: false),
            PlannedTable.V("eye", null, "bcebc9ce27c38914ab465c3189313b56", null, H, null, write: false),
            PlannedTable.V("hair", null, "384d88ff5b296a44b89f1fb2d4442c01", null, H, null, write: false),
            PlannedTable.V("water", null, "3fda5e465882bec4d8e64161b681806c", null, H, null, write: false)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
    }

    internal sealed class MToonFamily : PlannedFamily
    {
        public override string Id => "mtoon";
        public override string DisplayName => "MToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 50;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("1.0", "MToon 1.0", "e0edbf68d81d1f340ae8b110086b7063", "VRM10/MToon10", PipelineMask.BuiltIn, "mtoon1", group: "1.0", main: true),
            PlannedTable.V("1.0 URP", "MToon 1.0", "0781c64b7f2a1604ea6aa7e252080372", "VRM10/Universal Render Pipeline/MToon10", PipelineMask.Urp, "mtoon1", group: "1.0", main: true),
            PlannedTable.V("0.x", "MToon 0.x", "1a97144e4ad27a04aafd70f7b915cedb", "VRM/MToon", PipelineMask.BuiltIn, "mtoon0"),
            PlannedTable.V("soulflame 0.x", null, "c1f3a1091c958cd6939763f2e7187652", "Hidden/SoulFlame/UniVRM/VRM/MToon", PipelineMask.BuiltIn, "mtoon0", write: false),
            PlannedTable.V("soulflame 1.0", null, "9a0b232793bcb1018b8e1925fc9f1085", "Hidden/SoulFlame/UniVRM/VRM10/MToon10", PipelineMask.BuiltIn, "mtoon1", write: false),
            PlannedTable.V("soulflame 1.0 URP", null, "b27b01898be60bc13f98651c5f542d03", "Hidden/SoulFlame/UniVRM/VRM10/Universal Render Pipeline/MToon10", PipelineMask.Urp, "mtoon1", write: false)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_ShadingToonyFactor", "_ShadeToony" };

        public override VariantInfo Recognize(string shader, Func<string, string> mark)
        {
            bool one = mark("_ShadingToonyFactor") != null;
            if (!one && mark("_ShadeToony") == null) return null;
            bool urp = shader.IndexOf("Universal Render Pipeline", StringComparison.Ordinal) >= 0;
            return new VariantInfo { displayName = shader, compatKey = one ? "mtoon1" : "mtoon0", pipelines = urp ? PipelineMask.Urp : PipelineMask.BuiltIn };
        }
    }

    internal sealed class VrcToonStandardFamily : PlannedFamily
    {
        public override string Id => "vrc.toonstandard";
        public override string DisplayName => "VRChat Toon Standard";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 60;
        const PipelineMask B = PipelineMask.BuiltIn;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("toonstandard", "Toon Standard", "e765db0afa7ecfc44ade2e4e2491f65a", "VRChat/Mobile/Toon Standard", B, "vrc.toonstandard", group: "toonstandard", main: true),
            PlannedTable.V("toonstandardoutline", "Toon Standard (Outline)", "051a0ed2f2aedd741aa8186ae92f97e0", "VRChat/Mobile/Toon Standard (Outline)", B, "vrc.toonstandard", group: "toonstandard", main: true)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_ShadowAlbedo" };
        public override VariantInfo Recognize(string shader, Func<string, string> mark) => mark("_ShadowAlbedo") == null ? null : new VariantInfo { displayName = shader, compatKey = "vrc.toonstandard", pipelines = B };
    }

    internal sealed class VrcToonLitFamily : PlannedFamily
    {
        public override string Id => "vrc.toonlit";
        public override string DisplayName => "VRChat Toon Lit";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 61;
        const PipelineMask B = PipelineMask.BuiltIn;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("toonlit", "Toon Lit", "affc81f3d164d734d8f13053effb1c5c", "VRChat/Mobile/Toon Lit", B, "vrc.toonlit"),
            PlannedTable.V("standardlite", "Standard Lite", "0b7113dea2069fc4e8943843eff19f70", "VRChat/Mobile/Standard Lite", B, "vrc.standardlite"),
            PlannedTable.V("matcaplit", null, "3ad043b7f9839cb48a75a9238d433dec", "VRChat/Mobile/MatCap Lit", B, null, write: false),
            PlannedTable.V("diffuse", null, "2dcd9e0568e0a6f45b92c60ba2eb16a0", "VRChat/Mobile/Diffuse", B, null, write: false),
            PlannedTable.V("bumpeddiffuse", null, "f8c1f8ac363df824899534a0b30eef00", "VRChat/Mobile/Bumped Diffuse", B, null, write: false),
            PlannedTable.V("bumpedspecular", null, "528d55c4e8adab14b974ca665ed1b996", "VRChat/Mobile/Bumped Mapped Specular", B, null, write: false),
            PlannedTable.V("bumpedspecular2", null, "584dc70fbb9834e48beb29e3206e3ca0", "VRChat/Mobile/Bumped Mapped Specular", B, null, write: false),
            PlannedTable.V("additive", null, "9200bec112b65ec4fbbbd33fa89c20f4", "VRChat/Mobile/Particles/Additive", B, null, write: false),
            PlannedTable.V("multiply", null, "d5b89f0c74ccf5049ba803c14a090378", "VRChat/Mobile/Particles/Multiply", B, null, write: false),
            PlannedTable.V("alphablended", null, "8b39b95ac85682040beff730e0cfc77a", "VRChat/Mobile/Particles/Alpha Blended", B, null, write: false),
            PlannedTable.V("lightmapped", null, "b1f7ecc80417c414b9d62ce541d5bcbf", "VRChat/Mobile/Lightmapped", B, null, write: false),
            PlannedTable.V("spritesdefault", null, "5f8fef09682fab74fb7a29d783391edb", "VRChat/Sprites/Default", B, null, write: false),
            PlannedTable.V("spritesdiffuse", null, "9ae8ad653e1d98940bbc79866b9170f3", "VRChat/Sprites/Diffuse", B, null, write: false)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
    }

    internal sealed class NiloToonFamily : PlannedFamily
    {
        public override string Id => "nilotoon";
        public override string DisplayName => "NiloToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 30;
        const string Prefix = "Universal Render Pipeline/NiloToon/";
        const PipelineMask U = PipelineMask.Urp;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("character", "Character", "b4f674f383806e5419ee221e39445de0", Prefix + "NiloToon_Character", U, "nilotoon.character", main: true),
            PlannedTable.V("environment", "Environment", "50e19b7c9fbe3324e978246ad9789e96", Prefix + "NiloToon_Environment", U, "nilotoon.environment"),
            PlannedTable.V("stickeradditive", "Sticker (Additive)", "124d1fd0a91c2bf47a43e16982d983ab", Prefix + "NiloToon_Character Sticker(Additive)", U, "nilotoon.sticker", "Sticker", "sticker"),
            PlannedTable.V("stickermultiply", "Sticker (Multiply)", "857b2dee4074d6641a1e2afeb7c02f16", Prefix + "NiloToon_Character Sticker(Multiply)", U, "nilotoon.sticker", "Sticker", "sticker"),
            PlannedTable.V("stencilunlit", null, "da682a72c08f9bc47aebcd4528d5df2a", Prefix + "GenericStencilUnlit", U, null, write: false)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_CelShadeMidPoint" };

        public override VariantInfo Recognize(string shader, Func<string, string> mark) => PlannedTable.Starts(shader, Prefix) || mark("_CelShadeMidPoint") != null
            ? new VariantInfo { displayName = PlannedTable.Starts(shader, Prefix) ? shader.Substring(Prefix.Length) : shader, pipelines = U } : null;
    }

    internal sealed class PotaToonFamily : PlannedFamily
    {
        public override string Id => "potatoon";
        public override string DisplayName => "PotaToon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 40;
        const PipelineMask U = PipelineMask.Urp;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("toon", "General", "cc5c1aecf31d1844db2e888dbfff02a9", "PotaToon/Toon", U, "potatoon", main: true),
            PlannedTable.V("simple", "Simple", "c99244a4f1ef447ba4e5dd695e5d68da", "PotaToon/SimpleToon", U, "potatoon.simple"),
            PlannedTable.V("eye", "Eye", "cf585d0d717caed4fabcb3c580b2c2b8", "PotaToon/Eye", U, "potatoon.eye"),
            PlannedTable.V("gem", "Gem", "e811219858b10de4e8fec78ca91fc944", "PotaToon/Gem", U, "potatoon.gem"),
            PlannedTable.V("fur", "Fur", "ae325356cace0d342a7a8ec5acde9a98", "PotaToon/Fur", U, "potatoon.fur")
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_ToonType", "_PotaToonShaderMode" };

        // Its post effects and hidden passes share the prefix; only the two properties tell a material shader.
        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            mark("_ToonType") != null && mark("_PotaToonShaderMode") != null ? new VariantInfo { displayName = PlannedTable.Starts(shader, "PotaToon/") ? shader.Substring(9) : shader, pipelines = U } : null;
    }

    internal sealed class GraphlitLitFamily : PlannedFamily
    {
        public override string Id => "graphlit.lit";
        public override string DisplayName => "Graphlit";
        public override FamilyGroup Group => FamilyGroup.General;
        public override int Order => 5;
        const PipelineMask BU = PipelineMask.BuiltIn | PipelineMask.Urp;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("lit", "Lit", "2918c08764a2abb41887082aebb996a1", "Graphlit/Lit", BU, "graphlit.lit", main: true),
            PlannedTable.V("standardcompatible", "Standard Compatible", "670c5101911e40b4a86f134562962c22", "Graphlit/Standard Compatible", BU, "graphlit.standard"),
            PlannedTable.V("unlit", "Unlit", "0066d2c6a2a3a074ca765f76afd7f2e4", "Graphlit/Unlit", BU, "graphlit.unlit"),
            PlannedTable.V("litsimple", null, "fcb6919e09a6f8f4c91d36305da420dd", "Graphlit/Samples/Lit Simple", BU, null, write: false),
            PlannedTable.V("litold", null, "06647fe1f1938a0428b0ed9ad8b28ab2", "Graphlit/Samples/Lit (Old Sample)", BU, null, write: false),
            PlannedTable.V("custompbr", null, "0a5b7f0f0be072444992ef3accdb730a", "Graphlit/Samples/CustomPBR", BU, null, write: false),
            PlannedTable.V("custom", null, "71789b39d274eec489e761e0d5c1cb6b", "Graphlit/Samples/Custom", BU, null, write: false)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_GraphlitMaterial" };

        // The graphs users make are only a source (detection.md §1.2).
        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            (mark("_GraphlitMaterial") != null || PlannedTable.Starts(shader, "Graphlit/")) && shader.IndexOf("Toon", StringComparison.OrdinalIgnoreCase) < 0 ? new VariantInfo { pipelines = BU, canWrite = false } : null;
    }

    internal sealed class GraphlitToonFamily : PlannedFamily
    {
        public override string Id => "graphlit.toon";
        public override string DisplayName => "Graphlit Toon";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 70;
        const PipelineMask BU = PipelineMask.BuiltIn | PipelineMask.Urp;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("toon", "Toon", "b9546e45d1fb4e240a13e05f848fa124", "Graphlit/Toon", BU, "graphlit.toon", group: "toon"),
            PlannedTable.V("toonoutline", "Toon Outline", "136f046c9694c9246a2d865113f77b72", "Graphlit/Toon Outline", BU, "graphlit.toon", "Toon", "toon")
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_GraphlitMaterial" };

        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            (mark("_GraphlitMaterial") != null || PlannedTable.Starts(shader, "Graphlit/")) && shader.IndexOf("Toon", StringComparison.OrdinalIgnoreCase) >= 0 ? new VariantInfo { pipelines = BU, canWrite = false } : null;
    }

    internal sealed class FilamentedFamily : PlannedFamily
    {
        public override string Id => "filamented";
        public override string DisplayName => "Filamented";
        public override FamilyGroup Group => FamilyGroup.General;
        public override int Order => 6;
        const PipelineMask B = PipelineMask.BuiltIn;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("metallic", "Filamented", "9829e18681954944a8b25de9b080a0b6", "Silent/Filamented", B, "filamented", main: true),
            PlannedTable.V("roughness", "Roughness Setup", "075dbc3edcecd8747919086245d79325", "Silent/Filamented (Roughness setup)", B, "filamented.roughness"),
            PlannedTable.V("specular", "Specular Setup", "d1e71c1f97670b843a43924d87ceb04b", "Silent/Filamented (Specular setup)", B, "filamented.specular"),
            PlannedTable.V("cloth", "Cloth Setup", "deca4036fd687004ca874acb20f3fd5f", "Silent/Filamented (Cloth setup)", B, "filamented.cloth"),
            PlannedTable.V("selector", null, "5835b3b76534b964c8b4b6f41edd479f", null, B, null, write: false),
            PlannedTable.V("template", null, "88e4dbdb6ade3b14da90a528eaec41f5", null, B, null, write: false),
            PlannedTable.V("detailstemplate", null, "fdde3e81293f3dd4f9d7c390d4b95a5a", null, B, null, write: false),
            PlannedTable.V("refraction", null, "15d843c037dba3d44b1241383a0caf43", null, B, null, write: false),
            PlannedTable.V("vertexcolor", null, "9d2eaba013d66c24a9b2e5e3bc2cb259", "Silent/Filamented Template (Vertex Color)", B, null, write: false),
            PlannedTable.V("blending", null, "bba5baa3e3ab1e1408b673307df0108e", null, B, null, write: false),
            PlannedTable.V("triplanar", null, "044744ced35f660428c5b5f0477a6e1d", null, B, null, write: false),
            PlannedTable.V("pixelart", null, "2dfcee83c1697d34db26ab4c73ff85d1", null, B, null, write: false),
            PlannedTable.V("rotate", null, "bb6f3dbf7de087b41886f3805bfaf97b", null, B, null, write: false),
            PlannedTable.V("fractal", null, "9dabe5d8b925aff4a8ce5e93b20bd940", null, B, null, write: false),
            PlannedTable.V("canvas", null, "a1fe9ddc772e6c846835192876484746", null, B, null, write: false)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_ExposureOcclusion" };
        // Its extras are only a source.
        public override VariantInfo Recognize(string shader, Func<string, string> mark) => mark("_ExposureOcclusion") != null ? new VariantInfo { pipelines = B, canWrite = false } : null;
    }

    internal sealed class MochieStandardFamily : PlannedFamily
    {
        public override string Id => "mochie.standard";
        public override string DisplayName => "Mochie Standard";
        public override FamilyGroup Group => FamilyGroup.General;
        public override int Order => 7;
        const PipelineMask B = PipelineMask.BuiltIn;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("standard", "Standard", "61dfaeeda7ef44742b40324ecd77f87c", "Mochie/Standard", B, "mochie.standard", main: true),
            PlannedTable.V("glass", "Glass", "1109e9bdc6f65cb44abfa6b4981829dc", "Mochie/Glass", B, "mochie.glass"),
            PlannedTable.V("mobile", null, "7c21c744999237049b529bcf3b0f272a", "Mochie/Standard Mobile", B, null, write: false),
            PlannedTable.V("glasstwopass", null, "1090f65e4e7307941b7844c00b91320a", null, B, null, write: false),
            PlannedTable.V("particles", null, "74e814afd5b766447b0de37c532cc8f9", null, B, null, write: false),
            PlannedTable.V("led", null, "396751a2316820640b493caee7f0c916", null, B, null, write: false),
            PlannedTable.V("water", null, "7e018b47cc1d059439656129107b3445", null, B, null, write: false),
            PlannedTable.V("watermobile", null, "47adf98dc4fc439f9739cd11fcb32517", null, B, null, write: false),
            PlannedTable.V("old1", null, "cddaa3a02eb956746b502b80b76e92bc", null, B, "mochie.standard", write: false),
            PlannedTable.V("old2", null, "f927f4173320600459911ac97d99d0a2", null, B, "mochie.standard", write: false),
            PlannedTable.V("old3", null, "cc6f91d2b31e3e4408db75c7c6a5f034", null, B, "mochie.standard", write: false)
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_MochieMaterialVersion" };
        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            mark("_MochieMaterialVersion") != null && shader.IndexOf("Uber", StringComparison.Ordinal) < 0 ? new VariantInfo { pipelines = B, canWrite = false } : null;
    }

    internal sealed class MochieUberFamily : PlannedFamily
    {
        public override string Id => "mochie.uber";
        public override string DisplayName => "Mochie Uber";
        public override FamilyGroup Group => FamilyGroup.Toon;
        public override int Order => 71;
        const PipelineMask B = PipelineMask.BuiltIn;

        static readonly VariantInfo[] s_variants =
        {
            PlannedTable.V("uber", "Uber", "5398f14cd241f2649988529db4480d1c", "Mochie/Uber", B, "mochie.uber", group: "uber"),
            PlannedTable.V("uberoutline", "Uber (Outline)", "b252ff402bce931488cf8ff5152bf2dc", "Mochie/Uber (Outline)", B, "mochie.uber", "Uber", "uber")
        };

        public override IReadOnlyList<VariantInfo> Variants() => s_variants;
        public override IReadOnlyList<string> Marks => new[] { "_MochieMaterialVersion" };
        public override VariantInfo Recognize(string shader, Func<string, string> mark) =>
            mark("_MochieMaterialVersion") != null && shader.IndexOf("Uber", StringComparison.Ordinal) >= 0 ? new VariantInfo { pipelines = B, canWrite = false } : null;
    }
}
