using System.Linq;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>Surfaces that add to what is behind them, or multiply it, either fade by alpha, because the shader multiplies the color by it before blending, or do not look at alpha at all.
    /// The blend factors in the model tell which: each of these modes has one pair for both cases.</summary>
    internal static class Blending
    {
        /// <summary>For readers, once the mode is known: sets that pair.</summary>
        /// <param name="multiplied">The shader multiplies the color by alpha.</param>
        public static void Mark(SurfaceBlock s, bool multiplied)
        {
            switch (s.mode)
            {
                case SurfaceMode.Additive: if (multiplied) s.srcColor = BlendMode.SrcAlpha; break;
                // Both pairs blend the same. The first is that of Unity's soft particles, which multiply.
                case SurfaceMode.SoftAdditive: (s.srcColor, s.dstColor) = multiplied ? (BlendMode.One, BlendMode.OneMinusSrcColor) : (BlendMode.OneMinusDstColor, BlendMode.One); break;
                case SurfaceMode.Multiply: s.dstColor = multiplied || s.dstColor == BlendMode.OneMinusSrcAlpha ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero; s.srcColor = BlendMode.DstColor; break;
            }
        }

        /// <summary>For readers: Alpha to Coverage as the source has it, or that its shader has no setting for it.</summary>
        /// <param name="usual">What counts in a material that does not say.</param>
        /// <param name="known">False = no shader of this kind is known to have it: when the shader is missing, a saved value is left from another one.</param>
        public static void Coverage(SurfaceBlock s, IMaterialAccess source, string property = "_AlphaToMask", bool usual = false, bool known = true)
        {
            bool has = source.Has(property) && (known || source.Broken != BrokenKind.ShaderMissing);
            s.alphaToMask = has ? source.GetFloat(property, 0f) != 0f : usual;
            s.alphaToMaskUnset = !has;
        }

        public static bool IgnoresAlpha(SurfaceBlock s) =>
            s.mode == SurfaceMode.Additive ? s.srcColor == BlendMode.One : s.mode == SurfaceMode.SoftAdditive ? s.srcColor == BlendMode.OneMinusDstColor : s.mode == SurfaceMode.Multiply && s.dstColor == BlendMode.Zero;

        /// <summary>For writers whose target always fades these modes: what ignored alpha becomes opaque, which looks the same there. Where alpha also clips it has to stay.</summary>
        public static void Settle(MaterialModel m)
        {
            if (!IgnoresAlpha(m.surface) || m.surface.cutoff != null) return;
            m.baseColor.ignoreMapAlpha = true; m.baseColor.opacity = 1f; m.baseColor.vertexAlpha = 0f;
            m.alpha = null;
        }

        /// <summary>Alpha is not 1 everywhere.</summary>
        public static bool AlphaVaries(MaterialModel m)
        {
            var b = m.baseColor;
            return b.opacity != 1f || b.vertexAlpha > 0f || m.alpha != null || m.dissolve != null || m.distanceFade?.alphaAtEnd < 1f || m.layers.Any(l => l.alphaCombine != null) || !b.ignoreMapAlpha && NonToon.HasHoles(b.map);
        }
    }
}
