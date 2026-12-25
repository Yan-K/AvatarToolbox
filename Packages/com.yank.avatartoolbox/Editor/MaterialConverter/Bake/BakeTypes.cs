using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter.Bake
{
    // Types a writer uses to describe "what texture it wants". What does the work: BakePlanner (decides), BakeSources (reads), BakeRunner (computes), BakePlan (saves), BakePreview (only in memory).

    internal enum OutKind { Color, ColorAlpha, Data, Normal, Ramp }
    internal enum Curve { None = 0, Sqrt = 1, Square = 2, ToLinear = 3, ToGamma = 4, HdrpDetail = 5 }
    internal enum LayerBlend { Normal, Add, Screen, Multiply, Overlay, Darken, Lighten, Subtract, Mixed, ScreenPlain, Keep, Divide, HdrpDetail }
    internal enum FlowOut { Base, Metallic, Diffuse, Specular }
    internal enum NormalBlend { FirstOnly = -1, Whiteout = 0, Rnm = 1 }
    internal enum NormalDecode { RGB = 0, AG = 1, RG = 2, RxA_G = 3 }

    /// <summary>One texture as the source shader sees it. Uv = original uv0 → sampling position (2×3, includes the main ST).</summary>
    internal sealed class TexIn
    {
        public Texture Tex; public Matrix4x4 Uv = Matrix4x4.identity; public bool Clip; public Color Fallback = Color.white;
        public TextureWrapMode WrapU = TextureWrapMode.Repeat, WrapV = TextureWrapMode.Repeat;   // the sampler the shader really uses, not always this texture's own settings
        public FilterMode Filter = FilterMode.Bilinear;
        public int Slice = -1;                                     // index of the slice when Tex is a texture array; −1 = normal texture
        public bool NormalAG;                                      // read as a normal: x in A and y in G, also when it is not imported as a normal map (HDRP's detail map)
        public UvSource Set = UvSource.Uv0;                        // all textures of one job have to be on the same UV set, whichever that is
        public BakeJob Job;                                        // instead of Tex: the result of another job, computed first and only in memory, pixel for pixel. Of that job only Steps counts
    }

    /// <summary>One output channel: sat(curve((dot(texture, Weights) + Const) × Scale + Offset) × Scale2 + Offset2).</summary>
    internal sealed class ChannelJob
    {
        public TexIn Src; public Vector4 Weights = new Vector4(1, 0, 0, 0); public float Const;
        public float Scale = 1, Offset, Scale2 = 1, Offset2; public Curve Curve;
        public bool IsConstant => Src == null || Src.Tex == null && Src.Job == null || Weights == Vector4.zero;
        /// <summary>With IsConstant: what goes into the formula. A texture that is missing counts as its Fallback.</summary>
        public float Fixed => Src == null ? Const : Const + Vector4.Dot(Weights, Src.Fallback);
    }

    internal abstract class Step { }
    /// <summary>A channel that is null stays as the step before left it, and is 1 when there was none. BaseLuma = brightness of the base color, only for Curve.HdrpDetail.</summary>
    internal sealed class PackStep : Step { public readonly ChannelJob[] Rgba = new ChannelJob[4]; public float BaseLuma = 0.5f; }
    internal sealed class SampleStep : Step { public TexIn Src; public Vector4 Color = Vector4.one; public bool IgnoreTexAlpha; }
    internal sealed class AdjustStep : Step { public Vector4 Hsvg = new Vector4(0, 1, 1, 1); public Matrix4x4 ColorMatrix = Matrix4x4.identity; public Texture Gradation; public float GradationStrength; public TexIn Mask; public Vector4 MaskWeights = new Vector4(1, 0, 0, 0); }
    internal sealed class LayerStep : Step
    {
        public TexIn Src, Mask; public Vector4 Color = Vector4.one; public LayerBlend Blend; public int AlphaMode; public float Strength = 1, MaskScale = 1, MaskOffset, DetailScale = 1;
        public Vector4 MaskWeights = new Vector4(1, 0, 0, 0), GrayWeights; public float Lod = -1; public bool RgbMask, LilAlphaMode, IgnoreTexAlpha;
    }
    internal sealed class FlowStep : Step { public TexIn BaseOrDiffuse, SpecularOrMetallic; public Vector4 MetallicWeights = new Vector4(1, 0, 0, 0); public FlowOut Out; public float Reflectance = 0.04f; }
    /// <summary>Looks a color up in lilToon's 256×16 shadow table.</summary>
    internal sealed class LutStep : Step { public TexIn Base, Table; }
    internal sealed class NormalStep : Step { public TexIn A, B, Mask; public float ScaleA = 1, ScaleB = 1; public bool FlipGA, FlipGB, SrpScale, MaskLerp; public NormalBlend Blend = NormalBlend.FirstOnly; public bool HdrpDetailLayout; public Vector4 MaskWeights = new Vector4(1, 0, 0, 0); }
    internal sealed class RampStep : Step { public Func<float, Vector3> Eval; }

    internal sealed class BakeJob
    {
        public OutKind Kind; public string Name; public int MaxSize = 8192, FixedWidth, FixedHeight;   // MaxSize: the largest the settings offer; the conversion lowers it to the one chosen there
        public readonly List<Step> Steps = new List<Step>(); public Matrix4x4 OutUv = Matrix4x4.identity;
        public TextureWrapMode WrapU, WrapV; public bool SplitHdr;
        public bool RampSrgb;                                      // with Kind = Ramp, whether the texture has sRGB on (the convention of each target, q12 §8.1)
        public bool AlphaIsData;                                   // with Kind = ColorAlpha: A is a number and not how opaque it is, so colors are not spread into where it is 0
        public bool KeepsOpacity => Kind == OutKind.ColorAlpha && !AlphaIsData;
        public string Error;                                       // why this cannot be baked at all; the handle gets it
        public BakeAsset Asset;                                    // saved as this file instead of a PNG; null = a PNG
    }

    /// <summary>What the texture slot of the target can do. The bake system uses it to decide whether the original texture can be used directly (q12 §7.1).</summary>
    internal sealed class TargetSlot
    {
        public ColorWriteMask ReadsChannels = ColorWriteMask.All;  // the channels the shader reads; what is in the ones not listed does not matter
        public bool CanScale;                                      // has a property for the multiplier
        public bool CanOffset;                                     // has a property for the offset or a remap
        public bool CanPickChannel;                                // can choose the channel
        public bool CanInvert;                                     // can invert
        public bool HasOwnSt;                                      // this texture has its own ST
    }

    /// <summary>Handed to the writer right away, filled in only after the whole batch was imported. Four results: Error has a value = failed; IsConstant = the whole texture is constant, Texture is null; Remaining has a value = uses the original texture directly; anything else = a newly baked texture.</summary>
    internal sealed class BakeHandle
    {
        public string Key; public Texture Texture; public bool Reused; public string Error;
        public Vector3 HdrScale = Vector3.one;                     // the texture cannot store what is above 1, this is the multiplier that was split off
        public bool IsConstant; public Vector4 Constant;           // values of the four channels, linear
        public ChannelJob[] Remaining;                             // length 4: what properties still have to do for each output channel (channel, multiplier, offset)
        public Vector4? St;                                        // has to be written to this texture's own ST (tiling.xy, offset.zw); null = nothing to change
        public readonly List<string> Warnings = new List<string>();  // codes, see BakeWarning. The texture is there, but not as good as it could be
    }

    internal static class BakeWarning
    {
        public const string Reduced = "bakeReduced";                // less sharp than the source: it would need more than the largest allowed size
        public const string Imported = "bakeFromImported";          // the original file could not be read, made from the imported (compressed, smaller) texture
        public const string OneTile = "bakeOneTile";                // only right where the mesh stays inside one UV tile: a decal, a rotation or an uneven tiling is baked in
    }

    /// <summary>The conversion uses the bake system only through this interface. BakePlan implements it, tests can put in a fake one; the preview uses another implementation (small size, only in memory).</summary>
    internal interface IBakePlan
    {
        BakeHandle Request(BakeJob job, TargetSlot slot);          // adds it to the list, returns right away. slot is null = that slot can do nothing
        void Resolve();                                            // decides what has to be baked and removes duplicates. NewCount and ReusedCount only have values after this; the estimate in the list only goes this far
        bool Compute(Func<float, bool> progress);                  // computes everything in memory, writes no files. progress returns false = cancel, this then returns false
        void Save();                                               // writes the textures, imports them all at once, fills in every BakeHandle. Cannot be cancelled on the way
        void Discard(ICollection<BakeHandle> used);                // deletes textures that were newly made this time but are not in used (on cancel or failure). Does not touch reused ones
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
        /// <summary>uv of the output texture → uv of the source texture = source × inverse(output). The offset is in column 2. Returns false when the tiling of output is 0.</summary>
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
