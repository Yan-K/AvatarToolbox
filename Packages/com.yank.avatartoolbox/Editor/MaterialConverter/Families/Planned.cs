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
