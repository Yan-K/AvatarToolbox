using System;
using System.Collections.Generic;
using UnityEngine;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>BaseStack 的輸入，依這個順序疊：底色 → 調色 → 細節 → 圖層 → AO → 陰影 → 發光 → alpha。null、空清單的步驟略過。</summary>
    internal sealed class BaseStackInput
    {
        public BaseBlock baseColor;                                // 起點。null = 白
        public bool includeColor = true;                           // false = 不乘 baseColor.color 和 opacity（目標自己有顏色屬性，使用者還能改色）
        public DetailBlock detail;
        public IReadOnlyList<LayerBlock> layers;                   // 要併進來的圖層，由下往上
        public ScalarInput occlusion;                              // 乘上的灰階（AO）
        public ToonShadeBlock shade;                               // 要畫進去的陰影（Toon Lit）；null = 不畫。預設不畫，由 WriteOptions 的開關決定
        public NormalBlock normal;                                 // 算 shade 的明暗用；null = 整張都是亮面
        public IReadOnlyList<EmissionBlock> emissions;             // 最後加上去，夾在 1（Toon Lit、Unlit）
        public AlphaBlock alpha;                                   // 算進 alpha 通道；null = 只用 baseColor 的 alpha
        public bool unpremultiply;                                 // 除以 alpha（來源是預乘貼圖）
    }

    /// <summary>Matcap 烘焙要輸出什麼。</summary>
    internal enum MatcapBake
    {
        Plain,         // 只套 ST、模糊，alpha 不變
        AlphaIntoRgb,  // rgb × alpha × strength，alpha 填 1（Add，而且目標不看 alpha）
        Multiplier,    // lerp(1, rgb, alpha × strength)（Multiply，而且目標沒有強度）
        Invert         // 1 − rgb，alpha 不變（Screen 拆成兩層時，乘法那一層）
    }

    // 每個方法只組出 BakeJob，不碰 GPU、不寫檔。共同參數：mainUv = 來源的 MaterialModel.mainUv；outUv = 目標會對這張圖套的 2×3 矩陣（沒有就 Matrix4x4.identity）。
    internal static partial class BakeJobs
    {
        /// <summary>四個數值打包成 RGBA，null = 填 1。Channel 回傳 null 的格子改用兩步（q12 B01–B11）。</summary>
        public static BakeJob Pack(ScalarInput r, ScalarInput g, ScalarInput b, ScalarInput a, UvTransform mainUv, Matrix4x4 outUv, OutKind kind = OutKind.Data)
            => throw new NotImplementedException();

        /// <summary>把底色和所有疊加物併成一張（q12 B12–B14、B19、B26、B33）。有 alpha 或 opacity 時 Kind = ColorAlpha，否則 Color。</summary>
        public static BakeJob BaseStack(BaseStackInput input, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>多組發光加成一張，SplitHdr = true（q12 B26）。baseColor 只在 albedoTint 不是 0 時用到，可以是 null。</summary>
        public static BakeJob EmissionStack(IReadOnlyList<EmissionBlock> emissions, BaseBlock baseColor, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>兩張法線合成、強度烘進去（q12 B17）。寫完目標的強度填 1。</summary>
        public static BakeJob Normal(NormalBlock normal, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>把陰影函式畫成 256×4 的 ramp（q12 B25、§8.1，公式在規格 2.2）。averageAlbedo = 底色平均色，陰影色是 Map 或有 selfTint 時要用。</summary>
        public static BakeJob Ramp(ToonShadeBlock shade, ColorValue averageAlbedo, bool srgb)
            => throw new NotImplementedException();

        /// <summary>陰影色圖（q12 B20–B22）。steps 一層 = 換格式，多層 = 合成一色。to 只能是 Map（絕對色）或 AlbedoTimesMap（乘在底色上）。</summary>
        public static BakeJob ShadeColor(BaseBlock baseColor, IReadOnlyList<ShadeStep> steps, ScalarInput strength, float selfTint, ShadeSource to, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>推邊界的圖換作用方式（q12 B24）。用 step.borderMap 和 step 的邊界中心。</summary>
        public static BakeJob BorderMap(ShadeStep step, BorderMapMode from, BorderMapMode to, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>臉部 SDF 換格式（q12 B31）。sdf.scale 烘進圖裡，offset、softness 留給目標的屬性。</summary>
        public static BakeJob Sdf(SdfShadeBlock sdf, SdfLayout to, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>MatCap（q12 B27–B29）。取樣座標是 MatCap 的 uv，和網格 UV 無關，所以沒有 mainUv，遮罩也烘不進來。includeColor = 乘上 matcap.color。</summary>
        public static BakeJob Matcap(MatcapBlock matcap, MatcapBake mode, bool includeColor, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>描邊顏色圖，含調色（q12 B30）。寬度遮罩換通道用 Pack。</summary>
        public static BakeJob OutlineMap(OutlineBlock outline, bool includeColor, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>細節圖換公式（q12 B15、B16、§1.5）。normal 只給 HdrpOverlay（法線放進 G、A），可以是 null。toStrength = 目標的強度屬性會寫多少。</summary>
        public static BakeJob Detail(DetailBlock detail, NormalLayer normal, DetailMode to, float toStrength, ColorValue averageAlbedo, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Metallic ↔ Specular（q12 B32）。一次一張：Base、Metallic 給金屬流程；Diffuse、Specular 給高光流程。Metallic 和 Specular 的 A 放光滑度。</summary>
        public static BakeJob Workflow(BaseBlock baseColor, PbrBlock pbr, FlowOut output, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>4×4 純色圖（q12 B35）。只在目標一定要有貼圖時用。</summary>
        public static BakeJob Solid(ColorValue color, float alpha = 1f)
            => throw new NotImplementedException();
    }
}
