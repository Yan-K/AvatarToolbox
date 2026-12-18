using System;
using System.Collections.Generic;
using UnityEngine;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>Input of BaseStack, stacked in this order: base color → color adjustment → detail → layers → AO → shadow → emission → alpha. Steps that are null or an empty list are skipped.</summary>
    internal sealed class BaseStackInput
    {
        public BaseBlock baseColor;                                // where it starts. null = white
        public bool includeColor = true;                           // false = not multiplied by baseColor.color and opacity (the target has its own color property, so the user can still change the color)
        public DetailBlock detail;
        public IReadOnlyList<LayerBlock> layers;                   // the layers to merge in, from bottom to top
        public ScalarInput occlusion;                              // the grayscale that is multiplied in (AO)
        public ToonShadeBlock shade;                               // the shadow to paint in (Toon Lit); null = does not paint it. Not painted by default, a switch in WriteOptions decides
        public NormalBlock normal;                                 // for the light and dark of shade; null = everything is on the lit side
        public IReadOnlyList<EmissionBlock> emissions;             // added last, clamped at 1 (Toon Lit, Unlit)
        public AlphaBlock alpha;                                   // goes into the alpha channel; null = only the alpha of baseColor
        public bool unpremultiply;                                 // divides by alpha (the source is a premultiplied texture)
    }

    /// <summary>What a matcap bake has to output.</summary>
    internal enum MatcapBake
    {
        Plain,         // only applies ST and blur, alpha unchanged
        AlphaIntoRgb,  // rgb × alpha × strength, alpha filled with 1 (Add, and the target does not look at alpha)
        Multiplier,    // lerp(1, rgb, alpha × strength) (Multiply, and the target has no strength)
        Invert         // 1 − rgb, alpha unchanged (the multiply layer when Screen is split into two layers)
    }

    // Each method only puts a BakeJob together, it does not touch the GPU and writes no files. Shared parameters: mainUv = MaterialModel.mainUv of the source; outUv = the 2×3 matrix the target will apply to this texture (Matrix4x4.identity when there is none).
    internal static partial class BakeJobs
    {
        /// <summary>Packs four numbers into RGBA, null = filled with 1. Where Channel returns null, it uses two steps instead (q12 B01–B11).</summary>
        public static BakeJob Pack(ScalarInput r, ScalarInput g, ScalarInput b, ScalarInput a, UvTransform mainUv, Matrix4x4 outUv, OutKind kind = OutKind.Data)
            => throw new NotImplementedException();

        /// <summary>Merges the base color and everything on top of it into one texture (q12 B12–B14, B19, B26, B33). Kind = ColorAlpha when there is alpha or opacity, otherwise Color.</summary>
        public static BakeJob BaseStack(BaseStackInput input, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Adds several emissions up into one texture, SplitHdr = true (q12 B26). baseColor is only used when albedoTint is not 0, can be null.</summary>
        public static BakeJob EmissionStack(IReadOnlyList<EmissionBlock> emissions, BaseBlock baseColor, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Combines two normals and bakes the strength in (q12 B17). Afterwards the strength of the target is set to 1.</summary>
        public static BakeJob Normal(NormalBlock normal, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Draws the shadow function as a 256×4 ramp (q12 B25, §8.1, formula in model.md §2.2). averageAlbedo = average color of the base color, used when the shadow color is Map or there is selfTint.</summary>
        public static BakeJob Ramp(ToonShadeBlock shade, ColorValue averageAlbedo, bool srgb)
            => throw new NotImplementedException();

        /// <summary>Shadow color texture (q12 B20–B22). One step in steps = changes the format, several = combined into one color. to can only be Map (absolute color) or AlbedoTimesMap (multiplied into the base color).</summary>
        public static BakeJob ShadeColor(BaseBlock baseColor, IReadOnlyList<ShadeStep> steps, ScalarInput strength, float selfTint, ShadeSource to, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Changes how a texture that pushes the border acts (q12 B24). Uses step.borderMap and the center of the step's border.</summary>
        public static BakeJob BorderMap(ShadeStep step, BorderMapMode from, BorderMapMode to, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Changes the format of a face SDF (q12 B31). sdf.scale is baked into the texture, offset and softness are left to the properties of the target.</summary>
        public static BakeJob Sdf(SdfShadeBlock sdf, SdfLayout to, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>MatCap (q12 B27–B29). It is sampled with the uv of the MatCap, which has nothing to do with the mesh UV, so there is no mainUv and the mask cannot be baked in either. includeColor = multiplied by matcap.color.</summary>
        public static BakeJob Matcap(MatcapBlock matcap, MatcapBake mode, bool includeColor, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Outline color texture, with its color adjustment (q12 B30). Use Pack to change the channel of the width mask.</summary>
        public static BakeJob OutlineMap(OutlineBlock outline, bool includeColor, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Changes the formula of a detail texture (q12 B15, B16, §1.5). normal is only for HdrpOverlay (the normal goes in G and A), can be null. toStrength = what will be written to the strength property of the target.</summary>
        public static BakeJob Detail(DetailBlock detail, NormalLayer normal, DetailMode to, float toStrength, ColorValue averageAlbedo, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>Metallic ↔ Specular (q12 B32). One texture at a time: Base and Metallic are for the Metallic workflow; Diffuse and Specular are for the Specular workflow. The A of Metallic and Specular holds the smoothness.</summary>
        public static BakeJob Workflow(BaseBlock baseColor, PbrBlock pbr, FlowOut output, UvTransform mainUv, Matrix4x4 outUv)
            => throw new NotImplementedException();

        /// <summary>4×4 solid color texture (q12 B35). Only used when the target has to have a texture.</summary>
        public static BakeJob Solid(ColorValue color, float alpha = 1f)
            => throw new NotImplementedException();
    }
}
