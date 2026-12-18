using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter.Bake
{
    // writer 描述「要一張什麼圖」用的型別。執行端（讀原檔、Blit、存檔）在 q12 附錄 B 的後半。

    internal enum OutKind { Color, ColorAlpha, Data, Normal, Ramp }
    internal enum Curve { None = 0, Sqrt = 1, Square = 2, ToLinear = 3, ToGamma = 4, HdrpDetail = 5 }
    internal enum LayerBlend { Normal, Add, Screen, Multiply, Overlay, Darken, Lighten, Subtract, Mixed, ScreenPlain, Keep, Divide, HdrpDetail }
    internal enum FlowOut { Base, Metallic, Diffuse, Specular }
    internal enum NormalBlend { FirstOnly = -1, Whiteout = 0, Rnm = 1 }
    internal enum NormalDecode { RGB = 0, AG = 1, RG = 2, RxA_G = 3 }

    /// <summary>來源 shader 看到的一張圖。Uv = 原始 uv0 → 取樣位置（2×3，含主 ST）。</summary>
    internal sealed class TexIn
    {
        public Texture Tex; public Matrix4x4 Uv = Matrix4x4.identity; public bool Clip; public Color Fallback = Color.white;
        public TextureWrapMode WrapU = TextureWrapMode.Repeat, WrapV = TextureWrapMode.Repeat;   // shader 實際用的 sampler，不一定是這張圖自己的設定
        public FilterMode Filter = FilterMode.Bilinear;
        public int Slice = -1;                                     // Tex 是貼圖陣列時的第幾張；−1 = 一般貼圖
    }

    /// <summary>一個輸出通道：sat(curve((dot(圖, Weights) + Const) × Scale + Offset) × Scale2 + Offset2)。</summary>
    internal sealed class ChannelJob
    {
        public TexIn Src; public Vector4 Weights = new Vector4(1, 0, 0, 0); public float Const;
        public float Scale = 1, Offset, Scale2 = 1, Offset2; public Curve Curve;
        public bool IsConstant => Src == null || Src.Tex == null || Weights == Vector4.zero;
    }

    internal abstract class Step { }
    internal sealed class PackStep : Step { public readonly ChannelJob[] Rgba = new ChannelJob[4]; }
    internal sealed class SampleStep : Step { public TexIn Src; public Vector4 Color = Vector4.one; }
    internal sealed class AdjustStep : Step { public Vector4 Hsvg = new Vector4(0, 1, 1, 1); public Matrix4x4 ColorMatrix = Matrix4x4.identity; public Texture Gradation; public float GradationStrength; public TexIn Mask; public Vector4 MaskWeights = new Vector4(1, 0, 0, 0); }
    internal sealed class LayerStep : Step
    {
        public TexIn Src, Mask; public Vector4 Color = Vector4.one; public LayerBlend Blend; public int AlphaMode; public float Strength = 1, MaskScale = 1, MaskOffset, DetailScale = 1;
        public Vector4 MaskWeights = new Vector4(1, 0, 0, 0), GrayWeights; public float Lod = -1; public bool RgbMask, LilAlphaMode, IgnoreTexAlpha;
    }
    internal sealed class FlowStep : Step { public TexIn BaseOrDiffuse, SpecularOrMetallic; public Vector4 MetallicWeights = new Vector4(1, 0, 0, 0); public FlowOut Out; }
    internal sealed class NormalStep : Step { public TexIn A, B, Mask; public float ScaleA = 1, ScaleB = 1; public bool FlipGA, FlipGB, SrpScale, MaskLerp; public NormalBlend Blend = NormalBlend.FirstOnly; public bool HdrpDetailLayout; }
    internal sealed class RampStep : Step { public Func<float, Vector3> Eval; }

    internal sealed class BakeJob
    {
        public OutKind Kind; public string Name; public int MaxSize = 4096, FixedWidth, FixedHeight;
        public readonly List<Step> Steps = new List<Step>(); public Matrix4x4 OutUv = Matrix4x4.identity;
        public TextureWrapMode WrapU, WrapV; public bool SplitHdr;
        public bool RampSrgb;                                      // Kind = Ramp 時，圖要不要開 sRGB（各目標的慣例，q12 §8.1）
    }

    /// <summary>目標的那一格貼圖做得到什麼。烘焙系統靠它判斷能不能直接用原圖（q12 §7.1）。</summary>
    internal sealed class TargetSlot
    {
        public ColorWriteMask ReadsChannels = ColorWriteMask.All;  // shader 會讀的通道；沒列的內容隨便
        public bool CanScale;                                      // 有倍率屬性
        public bool CanOffset;                                     // 有位移或 remap 屬性
        public bool CanPickChannel;                                // 可以選通道
        public bool CanInvert;                                     // 可以反相
        public bool HasOwnSt;                                      // 這張圖有自己的 ST
    }

    /// <summary>馬上交給 writer，內容等整批匯入後才填。四種結果：Error 有值 = 失敗；IsConstant = 整張都是常數，Texture 是 null；Remaining 有值 = 直接用原圖；其他 = 新烘的圖。</summary>
    internal sealed class BakeHandle
    {
        public string Key; public Texture Texture; public bool Reused; public string Error;
        public Vector3 HdrScale = Vector3.one;                     // 圖存不下大於 1 的部分，拆出來的倍率
        public bool IsConstant; public Vector4 Constant;           // 四個通道的值，線性
        public ChannelJob[] Remaining;                             // 長度 4：每個輸出通道還要由屬性做的事（通道、倍率、位移）
        public Vector4? St;                                        // 要寫進這張圖自己的 ST（tiling.xy、offset.zw）；null = 不用改
    }

    /// <summary>轉換流程只透過這個介面用烘焙系統。任務 2 的 BakePlan 實作它，測試可以放假的；預覽用另一個實作（小尺寸、只放記憶體）。</summary>
    internal interface IBakePlan
    {
        BakeHandle Request(BakeJob job, TargetSlot slot);          // 排進清單，馬上回傳。slot 是 null = 那一格什麼都做不到
        void Resolve();                                            // 判斷要不要烘、去重。之後 NewCount、ReusedCount 才有值，清單的預估只做到這裡
        bool Compute(Func<float, bool> progress);                  // 在記憶體算完，不寫任何檔案。progress 回傳 false = 取消，這時回傳 false
        void Save();                                               // 寫圖、一次匯入、填好每個 BakeHandle。中途不能取消
        void Discard(ICollection<BakeHandle> used);                // 刪掉這次新建、但 used 裡沒有的圖（取消或失敗時）。重用的不動
        int NewCount { get; }
        int ReusedCount { get; }
    }

    internal static class UvMath
    {
        public static Matrix4x4 St(Vector4 st) => Make(st.x, 0, st.z, 0, st.y, st.w);
        public static Matrix4x4 RotateAt(float rad, Vector2 c)
        {
            float k = Mathf.Cos(rad), s = Mathf.Sin(rad);
            return Make(k, -s, c.x - k * c.x + s * c.y, s, k, c.y - s * c.x - k * c.y);
        }
        public static Matrix4x4 Make(float a, float b, float tx, float c, float d, float ty)
        {
            var m = Matrix4x4.identity; m.m00 = a; m.m01 = b; m.m02 = tx; m.m10 = c; m.m11 = d; m.m12 = ty; return m;
        }
        /// <summary>輸出圖的 uv → 來源圖的 uv = source × inverse(output)。位移放在第 2 欄。output 的 tiling 是 0 時回傳 false。</summary>
        public static bool Relative(Matrix4x4 src, Matrix4x4 output, out Matrix4x4 rel)
        {
            float det = output.m00 * output.m11 - output.m01 * output.m10; rel = Matrix4x4.identity;
            if (Mathf.Abs(det) < 1e-8f) return false;
            float ia = output.m11 / det, ib = -output.m01 / det, ic = -output.m10 / det, id = output.m00 / det;
            var inv = Make(ia, ib, -(ia * output.m02 + ib * output.m12), ic, id, -(ic * output.m02 + id * output.m12));
            rel = Make(src.m00 * inv.m00 + src.m01 * inv.m10, src.m00 * inv.m01 + src.m01 * inv.m11, src.m00 * inv.m02 + src.m01 * inv.m12 + src.m02,
                       src.m10 * inv.m00 + src.m11 * inv.m10, src.m10 * inv.m01 + src.m11 * inv.m11, src.m10 * inv.m02 + src.m11 * inv.m12 + src.m12);
            return true;
        }
    }
}
