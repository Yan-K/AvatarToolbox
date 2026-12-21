using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter.Bake
{
    /// <summary>The toolbox itself is broken, so no texture can be made at all.</summary>
    internal sealed class BakeShaderException : InvalidOperationException
    {
        public BakeShaderException() : base(Texts.T("ymcBake_shader")) { }
    }

    /// <summary>Computes jobs on the GPU with YkMaterialBake.shader, one pass per step. In between everything is half float, in the color space of the project.</summary>
    internal sealed class BakeRunner : IDisposable
    {
        const string ShaderGuid = "7da8b5d5b0a24f3a9f2fbd0944da2b22";   // YkMaterialBake.shader.meta. Not by name: another package may have the same one
        const int Pack = 0, Adjust = 1, Layer = 2, Normal = 3, Flow = 4, Bytes = 5, Lut = 6;
        static readonly Color NoNormal = new Color(0.5f, 0.5f, 1f, 1f);
        static readonly Vector4 OnlyR = new Vector4(1f, 0f, 0f, 0f);

        readonly BakeSources _sources;
        readonly HashSet<RenderTexture> _temporary = new HashSet<RenderTexture>();
        readonly Dictionary<Color, Texture2D> _plain = new Dictionary<Color, Texture2D>();
        Material _material;
        int _width, _height;
        Matrix4x4 _outUv;
        bool _keepsAlpha;

        /// <summary>Whether colors are linear while they are mixed. As the project is; tests set it.</summary>
        public bool linear = !PropertyEncoding.IsGammaProject;
        /// <summary>The last job had to use the imported texture, because the original file could not be read.</summary>
        public bool UsedImported { get; private set; }

        public BakeRunner(BakeSources sources) { _sources = sources; }

        public void Dispose()
        {
            foreach (var rt in new List<RenderTexture>(_temporary)) Free(rt);
            foreach (var t in _plain.Values) Object.DestroyImmediate(t);
            _plain.Clear();
            if (_material != null) Object.DestroyImmediate(_material);
        }

        Material Mat
        {
            get
            {
                if (_material != null) return _material;
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(ShaderGuid));
                if (shader == null || !shader.isSupported || ShaderUtil.ShaderHasError(shader)) throw new BakeShaderException();
                return _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
        }

        // ── A whole job ──

        /// <summary>The result before it is made into bytes. <see cref="Free"/> it.</summary>
        public RenderTexture Run(BakeJob job, int width, int height, Matrix4x4 outUv)
        {
            _width = width; _height = height; _outUv = outUv; _keepsAlpha = job.KeepsOpacity; UsedImported = false;
            var before = new HashSet<RenderTexture>(_temporary);
            using (GpuState.Keep())
            {
                try
                {
                    var result = Steps(job);
                    if (job.Kind != OutKind.Color) return result;
                    var opaque = Do(new SampleStep { IgnoreTexAlpha = true }, null, result);
                    Free(result);
                    return opaque;
                }
                catch
                {
                    foreach (var rt in new List<RenderTexture>(_temporary)) if (!before.Contains(rt)) Free(rt);
                    throw;
                }
            }
        }

        RenderTexture Steps(BakeJob job)
        {
            RenderTexture result = null;
            foreach (var step in job.Steps)
            {
                var next = Do(step, result);
                Free(result);
                result = next;
            }
            return result;
        }

        /// <param name="instead">With a SampleStep: read this and not its texture.</param>
        RenderTexture Do(Step step, RenderTexture before, Texture instead = null)
        {
            // Jobs inside this step use the same material, so they come first.
            var ready = new Dictionary<TexIn, Input>();
            Texture gradation = Texture2D.whiteTexture;
            foreach (var t in BakeInput.Of(step))
            {
                if (!ready.ContainsKey(t.tex)) ready.Add(t.tex, Prepare(t.tex, t.normal));
                if (t.role == BakeRole.Table) gradation = ready[t.tex].texture;
            }
            Texture2D drawn = null;
            try
            {
                var m = Mat;
                m.SetTexture("_Acc", before != null ? (Texture)before : Texture2D.blackTexture);
                m.SetFloat("_IsLinear", linear ? 1f : 0f);
                var clip = Vector4.zero;
                var lacks = new Vector4[4];
                Input Bind(int slot, TexIn t, Color empty)
                {
                    var input = t != null && ready.TryGetValue(t, out var found) ? found : new Input { texture = Plain(t == null ? empty : t.Fallback), uv = Matrix4x4.identity };
                    m.SetTexture("_T" + slot, input.texture);
                    m.SetVectorArray("_M" + slot, new[] { Row(input.uv, 0), Row(input.uv, 1) });
                    clip[slot] = t != null && t.Clip ? 1f : 0f;
                    m.SetVector("_Clip0", clip);
                    lacks[slot] = input.lacks;
                    m.SetVectorArray("_Lacks", lacks);
                    return input;
                }

                int pass;
                switch (step)
                {
                    case PackStep s:
                    {
                        pass = Pack;
                        var weights = new Vector4[4];
                        Vector4 constant = Vector4.zero, scale = Vector4.one, offset = Vector4.zero, curve = Vector4.zero, scale2 = Vector4.one, offset2 = Vector4.zero, keep = Vector4.zero;
                        for (int i = 0; i < 4; i++)
                        {
                            var c = s.Rgba[i];
                            Bind(i, c?.Src, Color.white);
                            if (c == null) { constant[i] = 1f; keep[i] = before != null ? 1f : 0f; continue; }
                            weights[i] = c.IsConstant ? Vector4.zero : c.Weights;
                            constant[i] = c.IsConstant ? c.Fixed : c.Const; scale[i] = c.Scale; offset[i] = c.Offset; curve[i] = (float)c.Curve; scale2[i] = c.Scale2; offset2[i] = c.Offset2;
                        }
                        m.SetVectorArray("_W", weights); m.SetVector("_WK", constant); m.SetVector("_Scale", scale); m.SetVector("_Offset", offset); m.SetVector("_Curve", curve);
                        m.SetVector("_Scale2", scale2); m.SetVector("_Offset2", offset2); m.SetVector("_Keep", keep); m.SetFloat("_BaseLuma", s.BaseLuma);
                        break;
                    }
                    case AdjustStep s:
                        pass = Adjust;
                        Bind(0, s.Mask, Color.white);
                        m.SetTexture("_T1", gradation);
                        m.SetVector("_MaskW", s.Mask == null ? OnlyR : s.MaskWeights);
                        m.SetVector("_Hsvg", s.Hsvg);
                        m.SetVectorArray("_CM", new[] { s.ColorMatrix.GetRow(0), s.ColorMatrix.GetRow(1), s.ColorMatrix.GetRow(2) });
                        m.SetFloat("_GradStrength", s.Gradation != null ? s.GradationStrength : 0f);
                        break;
                    case SampleStep s:
                        pass = Layer;
                        Bind(0, s.Src, Color.white); Bind(1, null, Color.white);
                        if (instead != null) m.SetTexture("_T0", instead);
                        SetLayer(m, new LayerStep { Color = s.Color, AlphaMode = 1, LilAlphaMode = true, IgnoreTexAlpha = s.IgnoreTexAlpha }, 0f);
                        break;
                    case LayerStep s:
                        pass = Layer;
                        float lod = Bind(0, s.Src, Color.white).lod;
                        Bind(1, s.Mask, Color.white);
                        SetLayer(m, s, lod);
                        break;
                    case RampStep s:
                        pass = Layer;
                        Bind(0, null, Color.white); Bind(1, null, Color.white);
                        m.SetTexture("_T0", drawn = Picture(s));
                        SetLayer(m, new LayerStep { AlphaMode = 1, LilAlphaMode = true }, 0f);
                        break;
                    case NormalStep s:
                        pass = Normal;
                        Input a = Bind(0, s.A, NoNormal), b = Bind(1, s.B, NoNormal);
                        Bind(2, s.Mask, Color.white);
                        m.SetVector("_MaskW", s.Mask == null ? OnlyR : s.MaskWeights);
                        m.SetVector("_Decode", new Vector4((float)a.decode, (float)b.decode, 0f, 0f));
                        m.SetVector("_NScale", new Vector4(s.ScaleA, s.ScaleB, s.FlipGA != a.flipG ? 1f : 0f, s.FlipGB != b.flipG ? 1f : 0f));
                        m.SetFloat("_ZFirst", s.SrpScale ? 1f : 0f); m.SetFloat("_NBlend", (float)s.Blend); m.SetFloat("_NMaskLerp", s.MaskLerp ? 1f : 0f); m.SetFloat("_NOut", s.HdrpDetailLayout ? 1f : 0f);
                        break;
                    case FlowStep s:
                        pass = Flow;
                        Bind(0, s.BaseOrDiffuse, Color.white); Bind(1, s.SpecularOrMetallic, Color.white);
                        m.SetVector("_MaskW", s.MetallicWeights);
                        m.SetFloat("_Flow", (float)s.Out); m.SetFloat("_F0", s.Reflectance);
                        break;
                    case LutStep s:
                        pass = Lut;
                        Bind(0, s.Base, Color.white); Bind(1, s.Table, Color.white);
                        break;
                    default: throw new NotSupportedException(step.GetType().Name);
                }
                return Draw(pass, GraphicsFormat.R16G16B16A16_SFloat);
            }
            finally
            {
                foreach (var input in ready.Values) Free(input.texture as RenderTexture);
                if (drawn != null) Object.DestroyImmediate(drawn);
            }
        }

        static void SetLayer(Material m, LayerStep s, float lod)
        {
            m.SetVector("_Color", s.Color); m.SetFloat("_Strength", s.Strength); m.SetFloat("_DetailScale", s.DetailScale);
            m.SetFloat("_Blend", (float)s.Blend); m.SetFloat("_AlphaMode", s.AlphaMode); m.SetFloat("_FixedAlpha", s.LilAlphaMode ? 1f : 0f);
            m.SetFloat("_NoTexAlpha", s.IgnoreTexAlpha ? 1f : 0f);
            m.SetFloat("_SrcGray", s.GrayWeights != Vector4.zero ? 1f : 0f); m.SetVector("_SrcW", s.GrayWeights);
            m.SetFloat("_Lod", s.Lod < 0f ? -1f : s.Lod + lod);
            m.SetVector("_MaskW", s.Mask == null ? OnlyR : s.MaskWeights);
            // Without a texture the mask is 1, whatever the remap says.
            m.SetVector("_MaskRemap", s.Mask == null ? OnlyR : new Vector4(s.MaskScale, s.MaskOffset, s.RgbMask ? 1f : 0f, 0f));
        }

        /// <summary>a, b and offset of one line of a uv matrix.</summary>
        static Vector4 Row(Matrix4x4 m, int row) => new Vector4(m[row, 0], m[row, 1], m[row, 2], 0f);

        // ── Inputs ──

        struct Input { public Texture texture; public Matrix4x4 uv; public NormalDecode decode; public bool flipG; public float lod; public Vector4 lacks; }

        Input Prepare(TexIn t, bool normal)
        {
            if (t.Job != null) return new Input { texture = Steps(t.Job), uv = Matrix4x4.identity };
            if (t.Tex == null) return new Input { texture = Plain(normal ? NoNormal : t.Fallback), uv = Matrix4x4.identity };
            var source = _sources.Get(t, normal, _keepsAlpha);
            UsedImported |= source.imported;
            // Imported as a normal map it is unpacked to the same x and y either way.
            var decode = normal && t.NormalAG && source.decode == NormalDecode.RxA_G ? NormalDecode.AG : source.decode;
            return new Input { texture = source.texture, uv = UvMath.Relative(t.Uv, _outUv, out var uv) ? uv : t.Uv, decode = decode, flipG = source.flipG, lod = source.lod, lacks = source.lacks };
        }

        Texture Plain(Color color)
        {
            if (color == Color.white) return Texture2D.whiteTexture;
            if (_plain.TryGetValue(color, out var t)) return t;
            t = new Texture2D(1, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, color); t.Apply(false);
            return _plain[color] = t;
        }

        Texture2D Picture(RampStep s)
        {
            var colors = Colors(s, _width);
            var t = new Texture2D(_width, 1, GraphicsFormat.R32G32B32A32_SFloat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            t.SetPixels(colors); t.Apply(false);
            return t;
        }

        public static Color[] Colors(RampStep s, int width)
        {
            var colors = new Color[width];
            for (int i = 0; i < width; i++) { var c = s.Eval((i + 0.5f) / width); colors[i] = new Color(c.x, c.y, c.z, 1f); }
            return colors;
        }

        // ── Drawing and reading ──

        RenderTexture Draw(int pass, GraphicsFormat format)
        {
            var rt = GpuMemory.Temporary(_width, _height, format);
            rt.filterMode = FilterMode.Point; rt.wrapMode = TextureWrapMode.Clamp;
            _temporary.Add(rt);
            Graphics.Blit(null, rt, Mat, pass);
            return rt;
        }

        public void Free(RenderTexture rt)
        {
            if (rt == null || !_temporary.Remove(rt)) return;
            if (RenderTexture.active == rt) RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(rt);
        }

        /// <summary>What goes into the file, or with half = true the same numbers without being cut into bytes.</summary>
        /// <param name="divide">What the rgb is divided by, so that it fits into 0–1.</param>
        public RenderTexture Encode(RenderTexture result, bool srgb, float divide = 1f, bool half = false)
        {
            using (GpuState.Keep())
            {
                _width = result.width; _height = result.height;
                var m = Mat;
                m.SetTexture("_Acc", result); m.SetFloat("_IsLinear", linear ? 1f : 0f);
                m.SetVector("_Div", new Vector4(divide, divide, divide, 1f)); m.SetFloat("_OutSRGB", srgb ? 1f : 0f);
                return Draw(Bytes, half ? GraphicsFormat.R16G16B16A16_SFloat : GraphicsFormat.R8G8B8A8_UNorm);
            }
        }

        /// <summary>The caller destroys it.</summary>
        public static Texture2D Read(RenderTexture rt, int width = 0, int height = 0)
        {
            var t = new Texture2D(width > 0 ? width : rt.width, height > 0 ? height : rt.height, rt.graphicsFormat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            using (GpuState.Keep())
            {
                RenderTexture.active = rt;
                t.ReadPixels(new Rect(0, 0, t.width, t.height), 0, 0, false);
                t.Apply(false, false);
            }
            return t;
        }

        public static Vector4 First(RenderTexture result)
        {
            var t = Read(result, 1, 1);
            try { return t.GetPixel(0, 0); }
            finally { Object.DestroyImmediate(t); }
        }

        /// <summary>The highest r, g or b. Infinity stays infinity, what is not a number does not count.</summary>
        public static float Highest(RenderTexture result)
        {
            var t = Read(result);
            try
            {
                // Positive half floats are in the same order as the whole numbers with the same bits.
                NativeArray<ushort> bits = t.GetPixelData<ushort>(0);
                int top = 0;
                for (int i = 0; i < bits.Length; i++)
                {
                    int v = bits[i];
                    if (v > top && v <= 0x7C00 && (i & 3) != 3) top = v;
                }
                return top == 0x7C00 ? float.PositiveInfinity : Mathf.HalfToFloat((ushort)top);
            }
            finally { Object.DestroyImmediate(t); }
        }

        /// <summary>Whether a picture has only one color.</summary>
        public static bool IsPlain(Texture2D bytes)
        {
            NativeArray<Color32> pixels = bytes.GetPixelData<Color32>(0);
            Color32 f = pixels[0];
            for (int i = 1; i < pixels.Length; i++) { Color32 p = pixels[i]; if (p.r != f.r || p.g != f.g || p.b != f.b || p.a != f.a) return false; }
            return true;
        }
    }
}
