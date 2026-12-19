using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>How the second to fourth of a kind are called. The rules differ from feature to feature.</summary>
    internal static class PoiyomiNames
    {
        static readonly string[] s_matcapUv = { "", "2nd", "3rd", "4th" };

        /// <summary>"", "1", "2", "3": decals and emissions.</summary>
        public static string Suffix(int n) => n == 0 ? "" : n.ToString();

        /// <summary>"_Matcap", "_Matcap2", "_Matcap3", "_Matcap4". The custom normals count from 0 instead: "_Matcap0NormalMap".</summary>
        public static string Matcap(int n) => n == 0 ? "_Matcap" : "_Matcap" + (n + 1);

        /// <summary>"_MatCap", "_MatCap2nd", …: blending with a mesh UV, and VR parallax.</summary>
        public static string MatcapUv(int n) => "_MatCap" + s_matcapUv[n];

        /// <summary>The second rim has _Rim2 in place of _Rim, with three exceptions.</summary>
        public static string Rim(int n, string name)
        {
            if (n == 0) return name;
            switch (name)
            {
                case "_RimPoiBlendMode": return "_RimPoi2BlendMode";
                case "_LightDirection_MaskOn":
                case "_Tweak_LightDirection_MaskLevel": return name + "2";
                default: return name.Replace("Rim", "Rim2");
            }
        }
    }

    /// <summary>The numbers of Poiyomi's blend menus. Not every feature uses the same list.</summary>
    internal static class PoiyomiBlend
    {
        public const int LayerMixed = 20;                          // b + b·s

        /// <summary>Of rims and reflections in the style of lilToon, and of the highlight in the style of UnityChan.</summary>
        public static readonly BlendKind[] Lil = { BlendKind.Normal, BlendKind.Add, BlendKind.Screen, BlendKind.Multiply };

        /// <summary>Of rims in the style of Poiyomi; 3 = b + b·s.</summary>
        public static readonly BlendKind[] Rim = { BlendKind.Add, BlendKind.Normal, BlendKind.Multiply, BlendKind.Add, BlendKind.Screen };

        /// <summary>Of decals and RGBA color masking. Null = a number the model has nothing for.</summary>
        public static BlendKind? Layer(int number)
        {
            switch (number)
            {
                case 0: return BlendKind.Normal;
                case 1: return BlendKind.Darken;
                case 2: return BlendKind.Multiply;
                case 5: return BlendKind.Lighten;
                case 6: return BlendKind.Screen;
                case 7: return BlendKind.Subtract;
                case 8: return BlendKind.Add;
                case 9: return BlendKind.Overlay;
                default: return null;
            }
        }

        public static int Layer(BlendKind kind)
        {
            for (int number = 0; number < 10; number++) if (Layer(number) == kind) return number;
            return 0;
        }

        public static int LilNumber(BlendKind kind) => System.Array.IndexOf(Lil, kind);
    }

    /// <summary>The render states of Poiyomi's Rendering Presets.</summary>
    internal static class PoiyomiModes
    {
        /// <summary>What Fade has for a cutoff by itself, to leave out what is invisible.</summary>
        public const float FadeCutoff = 0.002f;

        /// <param name="multiplied">The shader itself multiplies the color by alpha.</param>
        public static SurfaceMode Of(BlendMode src, BlendMode dst, bool clips, bool multiplied)
        {
            switch (src)
            {
                case BlendMode.One when dst == BlendMode.Zero: return clips ? SurfaceMode.Cutout : SurfaceMode.Opaque;
                case BlendMode.SrcAlpha when dst == BlendMode.OneMinusSrcAlpha: return SurfaceMode.Transparent;
                case BlendMode.One when dst == BlendMode.OneMinusSrcAlpha: return multiplied ? SurfaceMode.Transparent : SurfaceMode.PremultipliedTexture;
                case BlendMode.One when dst == BlendMode.One:
                case BlendMode.SrcAlpha when dst == BlendMode.One: return SurfaceMode.Additive;
                case BlendMode.OneMinusDstColor when dst == BlendMode.One:
                case BlendMode.One when dst == BlendMode.OneMinusSrcColor: return SurfaceMode.SoftAdditive;
                case BlendMode.DstColor when dst == BlendMode.SrcColor: return SurfaceMode.Multiply2x;
                case BlendMode.DstColor when dst == BlendMode.Zero || dst == BlendMode.OneMinusSrcAlpha:
                case BlendMode.Zero when dst == BlendMode.SrcColor: return SurfaceMode.Multiply;
                default: return SurfaceMode.Custom;
            }
        }

        /// <summary>Blended, but with depth and a cutoff: Poiyomi calls it TransClipping.</summary>
        public static bool IsTransClipping(SurfaceBlock s) => s.mode == SurfaceMode.Transparent && s.zWrite == true && s.cutoff != null;

        public static bool Same(StencilBlock a, StencilBlock b)
        {
            a ??= new StencilBlock(); b ??= new StencilBlock();
            return a.reference == b.reference && a.readMask == b.readMask && a.writeMask == b.writeMask && a.compare == b.compare && a.pass == b.pass && a.fail == b.fail && a.zFail == b.zFail;
        }

        public static int Queue(SurfaceBlock s, bool urp) =>
            s.mode == SurfaceMode.Opaque && s.cutoff == null ? 2000
            : s.mode == SurfaceMode.Opaque || s.mode == SurfaceMode.Cutout ? (urp ? 2550 : 2450)
            : IsTransClipping(s) ? (urp ? 2560 : 2460) : 3000;
    }
}
