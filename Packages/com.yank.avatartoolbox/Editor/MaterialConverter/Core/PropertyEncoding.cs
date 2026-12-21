using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>Between the number a material stores and the linear number its shader gets. The only place that knows the rule (measured in Unity 6000.0, Linear project):
    /// a property with the Gamma flag is converted, then a Color without the HDR flag, and nothing else. In a Gamma project nothing is.
    /// Pow22 is the shader's own pow(x, 2.2), so it applies in both color spaces.</summary>
    internal static class PropertyEncoding
    {
        public static bool IsGammaProject => QualitySettings.activeColorSpace == ColorSpace.Gamma;

        /// <summary>Whether Unity converts this property when it hands it to the shader.</summary>
        public static bool Converts(ShaderPropertyType type, ShaderPropertyFlags flags)
        {
            if (IsGammaProject || type == ShaderPropertyType.Int || type == ShaderPropertyType.Texture) return false;
            return (flags & ShaderPropertyFlags.Gamma) != 0 || type == ShaderPropertyType.Color && (flags & ShaderPropertyFlags.HDR) == 0;
        }

        /// <param name="converts">What <see cref="Converts"/> says. Only Auto looks at it.</param>
        public static float ToLinear(float stored, ValueEncoding encoding, bool converts)
        {
            if (encoding == ValueEncoding.Pow22) return Mathf.Pow(Mathf.Max(0f, stored), 2.2f);
            if (encoding == ValueEncoding.Linear || encoding == ValueEncoding.Auto && !converts || IsGammaProject) return stored;
            return Mathf.GammaToLinearSpace(stored);
        }

        public static float ToStored(float linear, ValueEncoding encoding, bool converts)
        {
            if (encoding == ValueEncoding.Pow22) return Mathf.Pow(Mathf.Max(0f, linear), 1f / 2.2f);
            if (encoding == ValueEncoding.Linear || encoding == ValueEncoding.Auto && !converts || IsGammaProject) return linear;
            // Below 0 Unity divides by 12.92 on the way in, but returns 0 on the way back.
            return linear < 0f ? linear * 12.92f : Mathf.LinearToGammaSpace(linear);
        }

        /// <summary>rgb; alpha is never converted.</summary>
        public static Vector4 ToLinear(Vector4 stored, ValueEncoding encoding, bool converts) =>
            new Vector4(ToLinear(stored.x, encoding, converts), ToLinear(stored.y, encoding, converts), ToLinear(stored.z, encoding, converts), stored.w);

        public static Vector4 ToStored(Vector4 linear, ValueEncoding encoding, bool converts) =>
            new Vector4(ToStored(linear.x, encoding, converts), ToStored(linear.y, encoding, converts), ToStored(linear.z, encoding, converts), linear.w);
    }
}
