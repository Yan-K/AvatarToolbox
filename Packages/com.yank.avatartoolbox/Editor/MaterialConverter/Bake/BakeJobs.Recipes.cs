using System;
using System.Collections.Generic;
using System.Linq;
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
    // For a slot with its own ST (TargetSlot.HasOwnSt) outUv is what comes before that ST; the ST itself comes back in BakeHandle.St.
    internal static partial class BakeJobs
    {
        /// <summary>Packs four numbers into RGBA, null = filled with 1. Where Channel returns null, it uses two steps instead (q12 B01–B11).</summary>
        public static BakeJob Pack(ScalarInput r, ScalarInput g, ScalarInput b, ScalarInput a, UvTransform mainUv, Matrix4x4 outUv, OutKind kind = OutKind.Data)
        {
            var job = Job(kind, "Mask", outUv, r?.tex ?? g?.tex ?? b?.tex ?? a?.tex);
            var pack = new PackStep();
            var values = new[] { r, g, b, a };
            for (int i = 0; i < 4; i++) pack.Rgba[i] = ChannelOf(values[i], mainUv);
            job.Steps.Add(pack);
            job.AlphaIsData = true;
            return job;
        }

        /// <summary>Merges the base color and everything on top of it into one texture (q12 B12–B14, B19, B26, B33). Kind = ColorAlpha when there is alpha or opacity, otherwise Color.</summary>
        public static BakeJob BaseStack(BaseStackInput input, UvTransform mainUv, Matrix4x4 outUv)
        {
            var color = input.baseColor;
            var steps = Base(color, input.includeColor, mainUv, input.unpremultiply);
            if (input.detail != null) AddDetail(steps, input.detail, mainUv);
            if (input.layers != null) foreach (var layer in input.layers) AddLayer(steps, layer, mainUv);
            Multiply(steps, input.occlusion, mainUv);
            if (input.shade != null) PaintShade(steps, input.shade, input.normal, mainUv);
            if (input.emissions != null) foreach (var e in input.emissions) steps.Add(Emission(e, color, mainUv));
            if (input.alpha != null) AddAlpha(steps, input.alpha, mainUv);

            bool alpha = HasOpacity(color, input.includeColor) || input.alpha != null || input.layers != null && input.layers.Any(l => l.alphaCombine != null);
            var job = Job(alpha ? OutKind.ColorAlpha : OutKind.Color, "Base", outUv, color?.map);
            job.Steps.AddRange(steps);
            return job;
        }

        /// <summary>Adds several emissions up into one texture, SplitHdr = true (q12 B26). baseColor is only used when albedoTint is not 0, can be null.</summary>
        public static BakeJob EmissionStack(IReadOnlyList<EmissionBlock> emissions, BaseBlock baseColor, UvTransform mainUv, Matrix4x4 outUv)
        {
            var job = Job(OutKind.Color, "Emission", outUv, emissions.Select(e => e.map).FirstOrDefault(m => m != null));
            job.SplitHdr = true;
            var layers = emissions.Select(e => Emission(e, baseColor, mainUv)).ToList();
            // One texture times a color stays that, so that the original can be used and the color goes into a property.
            if (layers.Count == 1 && layers[0].Mask == null && layers[0].Src?.Job == null && layers[0].IgnoreTexAlpha)
                job.Steps.Add(new SampleStep { Src = layers[0].Src, Color = Scaled(layers[0].Color, layers[0].Strength), IgnoreTexAlpha = true });
            else
            {
                job.Steps.Add(Plain(ColorValue.Black));
                job.Steps.AddRange(layers);
            }
            return job;
        }

        /// <summary>Combines two normals and bakes the strength in (q12 B17). Afterwards the strength of the target is set to 1.</summary>
        public static BakeJob Normal(NormalBlock normal, UvTransform mainUv, Matrix4x4 outUv)
        {
            var first = normal.first?.map == null ? null : normal.first;
            var second = normal.second?.map == null ? null : normal.second;
            var job = Job(OutKind.Normal, "Normal", outUv, (first ?? second)?.map);
            if (first == null || second == null) { job.Steps.Add(OneNormal(first ?? second, normal, first == null, mainUv)); return job; }

            var step = new NormalStep { B = In(second.map, mainUv), ScaleB = second.scale, SrpScale = normal.srpScale, MaskLerp = normal.secondMaskLerp, Blend = normal.secondBlend };
            SetMask(second.mask, mainUv, out step.Mask, ref step.MaskWeights);
            if (first.mask == null) { step.A = In(first.map, mainUv); step.ScaleA = first.scale; }
            else step.A = In(OneNormal(first, normal, false, mainUv));
            job.Steps.Add(step);
            return job;
        }

        /// <summary>Draws the shadow function as a 256×4 ramp (q12 B25, §8.1, formula in model.md §2.2). averageAlbedo = average color of the base color, used when the shadow color is Map or there is selfTint.
        /// A shadow that darkens nothing comes out as the constant 1.</summary>
        public static BakeJob Ramp(ToonShadeBlock shade, ColorValue averageAlbedo, bool srgb)
        {
            var job = new BakeJob { Kind = OutKind.Ramp, Name = "Ramp", FixedWidth = RampMath.Width, FixedHeight = 4, RampSrgb = srgb, WrapU = TextureWrapMode.Clamp, WrapV = TextureWrapMode.Clamp };
            var ramp = shade.ramp;
            if (ramp == null) job.Steps.Add(new RampStep { Eval = RampMath.Eval(shade, averageAlbedo) });
            else if (ramp.samples != null && ramp.samples.Length > 0) job.Steps.Add(new RampStep { Eval = RampMath.Eval(ramp) });
            else
            {
                // u of the new ramp is h, and only one row of the old one is used.
                float width = Mathf.Max(ramp.range.y - ramp.range.x, 1f / RampMath.Width);
                var src = Tex(ramp.map, new UvTransform(), Color.white);
                src.Uv = UvMath.Make(1f / width, 0f, -ramp.range.x / width, 0f, 0f, ramp.row);
                src.WrapU = src.WrapV = TextureWrapMode.Clamp;
                job.Steps.Add(new SampleStep { Src = src, IgnoreTexAlpha = true });
            }
            return job;
        }

        /// <summary>Shadow color texture (q12 B20–B22). One step in steps = changes the format, several = combined into one color. to can only be Map (absolute color) or AlbedoTimesMap (multiplied into the base color).
        /// strength is exactly what gets baked in, null = nothing: steps[0].strength is left to the target, those after it are baked. A factor can be above 1, so HdrScale has to be multiplied back.</summary>
        public static BakeJob ShadeColor(BaseBlock baseColor, IReadOnlyList<ShadeStep> steps, ScalarInput strength, float selfTint, ShadeSource to, UvTransform mainUv, Matrix4x4 outUv)
        {
            bool ratio = to == ShadeSource.AlbedoTimesMap;
            var job = Job(OutKind.Color, "Shade", outUv, steps.Select(s => s.map).FirstOrDefault(m => m != null) ?? baseColor?.map);
            job.SplitHdr = ratio;
            if (to != ShadeSource.Map && !ratio) job.Error = Texts.T("ymcBake_shadeColor");
            List<Step> Albedo() => Base(baseColor, true, mainUv);

            var shade = ShadeOf(steps[0], Albedo, ratio, mainUv);
            for (int i = 1; i < steps.Count; i++) shade.Add(new LayerStep { Src = In(ShadeOf(steps[i], Albedo, ratio, mainUv)), IgnoreTexAlpha = true, Strength = steps[i].strength });
            if (selfTint > 0f) shade.Add(new LayerStep { Src = In(Albedo()), Blend = LayerBlend.Multiply, IgnoreTexAlpha = true, Strength = selfTint });
            if (strength != null && !(strength.IsConstant && strength.Constant == 1f))
            {
                var over = ratio ? new List<Step> { Plain(ColorValue.White) } : Albedo();
                over.Add(Masked(new LayerStep { Src = In(shade), IgnoreTexAlpha = true }, strength, mainUv));
                shade = over;
            }
            job.Steps.AddRange(shade);
            return job;
        }

        /// <summary>Changes how a texture that pushes the border acts (q12 B24). Uses step.borderMap and the center of the step's border. The result is the same in R, G and B.
        /// to = AddToNdotL: a texture can't hold what is below 0, so the target has to add it with the multiplier −2. MultiplyInput only darkens, what brightens is lost. To and from MultiplyResult the values stay as they are.</summary>
        public static BakeJob BorderMap(ShadeStep step, BorderMapMode from, BorderMapMode to, UvTransform mainUv, Matrix4x4 outUv)
        {
            var map = step.borderMap;
            bool fromAdd = from == BorderMapMode.AddToNdotL, toAdd = to == BorderMapMode.AddToNdotL;
            if (fromAdd == toAdd)
            {
                var same = fromAdd ? Changed(map, -0.5f, -0.5f * map.offset) : map;
                return Renamed(Pack(same, same, same, null, mainUv, outUv), "Border");
            }
            // The border stays where h × G = c, or h + b / 2 = c: G = c / (c − b / 2), b = −2 · (c / G − c).
            float c = Mathf.Clamp(0.5f * (step.min + step.max), 1e-3f, 1f);
            var divisor = fromAdd ? Changed(map, -0.5f, c - 0.5f * map.offset) : map;
            var job = Job(OutKind.Data, "Border", outUv, map.tex);
            job.Steps.Add(Plain(ColorValue.Gray(c)));
            job.Steps.Add(new LayerStep { Src = In(Value(divisor, mainUv)), Blend = LayerBlend.Divide, IgnoreTexAlpha = true });
            if (toAdd) job.Steps.Add(new LayerStep { Color = Vec(ColorValue.Gray(c)), Blend = LayerBlend.Subtract });
            return job;
        }

        /// <summary>Changes the format of a face SDF (q12 B31). sdf.scale is baked into the texture, offset and softness are left to the properties of the target. Mirrored is written the same into R, G and B.</summary>
        public static BakeJob Sdf(SdfShadeBlock sdf, SdfLayout to, UvTransform mainUv, Matrix4x4 outUv)
        {
            var job = Job(OutKind.Data, "Sdf", outUv, sdf.map);
            bool twoSided = sdf.layout == SdfLayout.RightLeftRG;
            if (twoSided && to == SdfLayout.RightLeftRG) { job.Steps.Add(new SampleStep { Src = In(sdf.map, mainUv) }); return job; }

            var plain = In(sdf.map, mainUv);
            var flipped = In(sdf.map, mainUv);
            flipped.Uv = Then(flipped.Uv, UvMath.Make(-1f, 0f, 1f, 0f, 1f, 0f));
            var pack = new PackStep();
            if (twoSided)
            {
                // The average of both sides; when one is the mirror image of the other, that is the right side itself.
                var sides = new PackStep();
                sides.Rgba[0] = Read(plain, 0); sides.Rgba[1] = Read(flipped, 1);
                var both = In(sides);
                for (int i = 0; i < 3; i++) pack.Rgba[i] = new ChannelJob { Src = both, Weights = new Vector4(0.5f, 0.5f, 0f, 0f) };
            }
            else
            {
                ChannelJob Side(bool mirrored) { var side = Read(mirrored != sdf.reverse ? flipped : plain, sdf.channel); side.Scale = sdf.scale; return side; }
                bool rg = to == SdfLayout.RightLeftRG;
                pack.Rgba[0] = Side(false); pack.Rgba[1] = Side(rg); pack.Rgba[2] = rg ? Number(0f) : Side(false);
            }
            pack.Rgba[3] = Number(1f);
            job.Steps.Add(pack);
            return job;
        }

        /// <summary>MatCap (q12 B27–B29). It is sampled with the uv of the MatCap, which has nothing to do with the mesh UV, so there is no mainUv and the mask cannot be baked in either. includeColor = multiplied by matcap.color.
        /// What is above 1 is split off into BakeHandle.HdrScale. AlphaIntoRgb and Multiplier contain the strength, Plain and Invert do not.</summary>
        public static BakeJob Matcap(MatcapBlock matcap, MatcapBake mode, bool includeColor, Matrix4x4 outUv)
        {
            bool alpha = matcap.useMapAlpha && HasAlpha(matcap.map), rgba = mode == MatcapBake.Plain || mode == MatcapBake.Invert;
            var job = Job(rgba && alpha ? OutKind.ColorAlpha : OutKind.Color, "Matcap", outUv, matcap.map);
            job.AlphaIsData = true;
            job.SplitHdr = mode != MatcapBake.Invert;
            var color = Vec(includeColor ? matcap.color : ColorValue.White);
            var src = In(matcap.map, null);
            var sample = new LayerStep { Src = src, Color = color, IgnoreTexAlpha = !alpha, Lod = matcap.blurMip > 0f ? matcap.blurMip : -1f };
            if (!rgba)
            {
                bool black = mode == MatcapBake.AlphaIntoRgb;
                sample.Blend = black ? LayerBlend.Add : LayerBlend.Normal;
                sample.Strength = matcap.strength;
                job.Steps.Add(Plain(black ? ColorValue.Black : ColorValue.White));
                job.Steps.Add(sample);
                return job;
            }
            Step read = new SampleStep { Src = src, Color = color, IgnoreTexAlpha = !alpha };
            if (sample.Lod >= 0f) { sample.AlphaMode = 1; sample.LilAlphaMode = true; read = sample; }
            if (mode == MatcapBake.Plain) { job.Steps.Add(read); return job; }

            var result = In(read);
            var invert = new PackStep();
            for (int i = 0; i < 3; i++) { invert.Rgba[i] = Read(result, i); invert.Rgba[i].Scale = -1f; invert.Rgba[i].Offset = 1f; }
            invert.Rgba[3] = Read(result, 3);
            job.Steps.Add(invert);
            return job;
        }

        /// <summary>Outline color texture, with its color adjustment (q12 B30). Use Pack to change the channel of the width mask.</summary>
        public static BakeJob OutlineMap(OutlineBlock outline, bool includeColor, UvTransform mainUv, Matrix4x4 outUv)
        {
            var job = Job(OutKind.Color, "Outline", outUv, outline.map);
            job.Steps.AddRange(Base(new BaseBlock { map = outline.map, color = outline.color, adjust = outline.adjust, ignoreMapAlpha = true }, includeColor, mainUv));
            return job;
        }

        /// <summary>Changes the formula of a detail texture (q12 B15, B16, §1.5). normal is only for HdrpOverlay (the normal goes in G and A), can be null. toStrength = what will be written to the strength property of the target.
        /// The mask of the detail is not baked. Only X2Srgb, X2Linear, Multiply and HdrpOverlay can be turned into each other.</summary>
        public static BakeJob Detail(DetailBlock detail, NormalLayer normal, DetailMode to, float toStrength, ColorValue averageAlbedo, UvTransform mainUv, Matrix4x4 outUv)
        {
            bool overlay = to == DetailMode.HdrpOverlay, fromOverlay = detail.mode == DetailMode.HdrpOverlay;
            var job = Job(overlay || to == DetailMode.X2Linear ? OutKind.Data : to == DetailMode.AlphaBlend ? OutKind.ColorAlpha : OutKind.Color, "Detail", outUv, detail.albedo ?? normal?.map);
            var src = In(detail.albedo, mainUv);
            float s = detail.strength, t = toStrength;
            if (detail.mode == to && s == t && !(overlay && normal?.map != null)) { job.Steps.Add(new SampleStep { Src = src }); return job; }
            bool known = Factor(detail.mode, s, out float p, out float q) | fromOverlay, wanted = Factor(to, t, out float tp, out float tq) | overlay;
            if (!known || !wanted || t == 0f) { job.Error = Texts.T("ymcBake_detail"); return job; }

            // Both formulas multiply the base color by m. HdrpOverlay: √m = 1 − k² when dark, 1 + k² (1/√b − 1) when bright, b = brightness of the base color.
            float b = Mathf.Clamp(averageAlbedo.Luma, 1e-3f, 1f), root = Mathf.Sqrt(b);
            var pack = new PackStep { BaseLuma = b };
            if (overlay)
            {
                if (normal?.map != null) job.Steps.Add(new NormalStep { A = In(normal.map, mainUv), ScaleA = normal.scale, SrpScale = true, HdrpDetailLayout = true });
                else if (fromOverlay) job.Steps.Add(new SampleStep { Src = src });
                else { pack.Rgba[1] = Number(0.5f); pack.Rgba[3] = Number(0.5f); }
                pack.Rgba[0] = fromOverlay ? new ChannelJob { Src = src, Scale = s / t, Offset = 0.5f - 0.5f * s / t }
                    : new ChannelJob { Src = src, Weights = LumaWeights, Scale = p, Offset = q, Curve = Curve.HdrpDetail, Scale2 = 1f / t, Offset2 = 0.5f - 0.5f / t };
                pack.Rgba[2] = fromOverlay ? Read(src, 2) : Number(0.5f);   // smoothness, .5 = no change
            }
            else if (fromOverlay)
            {
                var k = new PackStep();
                k.Rgba[0] = new ChannelJob { Src = src, Scale = -2f * s, Offset = s, Curve = Curve.Square };
                k.Rgba[1] = new ChannelJob { Src = src, Scale = 2f * s, Offset = -s, Curve = Curve.Square };
                var both = In(k);
                for (int i = 0; i < 3; i++) pack.Rgba[i] = new ChannelJob { Src = both, Weights = new Vector4(-root, 1f - root, 0f, 0f), Const = root, Curve = Curve.Square, Scale2 = 1f / (tp * b), Offset2 = -tq / tp };
            }
            else for (int i = 0; i < 3; i++) { pack.Rgba[i] = Read(src, i); pack.Rgba[i].Scale = p / tp; pack.Rgba[i].Offset = (q - tq) / tp; }
            job.Steps.Add(pack);
            return job;
        }

        /// <summary>Metallic ↔ Specular (q12 B32). One texture at a time: Base and Metallic are for the Metallic workflow; Diffuse and Specular are for the Specular workflow. The A of Metallic and Specular holds the smoothness.</summary>
        public static BakeJob Workflow(BaseBlock baseColor, PbrBlock pbr, FlowOut output, UvTransform mainUv, Matrix4x4 outUv)
        {
            bool color = output == FlowOut.Base || output == FlowOut.Diffuse, toMetallic = output == FlowOut.Base || output == FlowOut.Metallic;
            bool isMetallic = pbr.workflow == PbrWorkflow.Metallic, same = toMetallic == isMetallic;
            if (same && output == FlowOut.Metallic) return Renamed(Pack(pbr.metallic, pbr.metallic, pbr.metallic, pbr.smoothness, mainUv, outUv), "Metallic");

            var job = Job(output == FlowOut.Metallic ? OutKind.Data : color && !HasOpacity(baseColor, true) ? OutKind.Color : OutKind.ColorAlpha, output.ToString(), outUv,
                color ? baseColor?.map : (isMetallic ? pbr.metallic.tex : pbr.specularMap) ?? pbr.smoothness.tex ?? baseColor?.map);
            job.AlphaIsData = !color;
            var specular = new List<Step> { new SampleStep { Src = pbr.specularMap == null ? null : In(pbr.specularMap, mainUv), Color = Vec(pbr.specular), IgnoreTexAlpha = true } };
            if (same) job.Steps.AddRange(color ? Base(baseColor, true, mainUv) : specular);
            else
            {
                var flow = new FlowStep { BaseOrDiffuse = Simplified(Base(baseColor, true, mainUv)), Out = output, Reflectance = NonMetal(pbr) };
                if (isMetallic) SetMask(pbr.metallic, mainUv, out flow.SpecularOrMetallic, ref flow.MetallicWeights);
                else flow.SpecularOrMetallic = In(specular);
                job.Steps.Add(flow);
            }
            if (!color) { var a = new PackStep(); a.Rgba[3] = ChannelOf(pbr.smoothness, mainUv); job.Steps.Add(a); }
            return job;
        }

        /// <summary>4×4 solid color texture (q12 B35). Only used when the target has to have a texture.</summary>
        public static BakeJob Solid(ColorValue color, float alpha = 1f)
        {
            var job = new BakeJob { Kind = alpha < 1f ? OutKind.ColorAlpha : OutKind.Color, Name = "Color", FixedWidth = 4, FixedHeight = 4, AlphaIsData = true, SplitHdr = color.Max > 1f };
            job.Steps.Add(Plain(color, alpha));
            return job;
        }

        // ── Parts ──

        static readonly Vector4 OnlyR = new Vector4(1f, 0f, 0f, 0f);
        internal static readonly Vector4 LumaWeights = new Vector4(0.2126729f, 0.7151522f, 0.0721750f, 0f);

        /// <summary>unity_ColorSpaceDouble.</summary>
        static float Double => PropertyEncoding.IsGammaProject ? 2f : 4.5947938f;

        /// <summary>F0 of non-metals. Unity's own shaders have another number for Gamma projects.</summary>
        static float NonMetal(PbrBlock pbr)
        {
            float f0 = pbr.workflow == PbrWorkflow.Metallic ? pbr.reflectance : 0.04f;
            return PropertyEncoding.IsGammaProject && f0 == 0.04f ? 0.2209163f : Mathf.Clamp(f0, 1e-3f, 0.99f);
        }

        static BakeJob Job(OutKind kind, string name, Matrix4x4 outUv, TexInput main) =>
            new BakeJob { Kind = kind, Name = name, OutUv = outUv, WrapU = main?.wrapU ?? TextureWrapMode.Repeat, WrapV = main?.wrapV ?? TextureWrapMode.Repeat };

        static BakeJob Renamed(BakeJob job, string name) { job.Name = name; return job; }

        static TexIn In(TexInput tex, UvTransform mainUv, bool clip = false)
        {
            var t = Tex(tex, mainUv ?? new UvTransform(), Color.white, clip);
            if (tex != null) t.Set = tex.uv;
            return t;
        }

        static TexIn In(IEnumerable<Step> steps) { var job = new BakeJob(); job.Steps.AddRange(steps); return new TexIn { Job = job }; }
        static TexIn In(Step step) => In(new[] { step });

        /// <summary>The texture itself when the steps do nothing but read it.</summary>
        static TexIn Simplified(List<Step> steps) =>
            steps.Count == 1 && steps[0] is SampleStep s && s.Src != null && s.Color == Vector4.one && !s.IgnoreTexAlpha ? s.Src : In(steps);

        static Vector4 Vec(ColorValue c, float a = 1f) => new Vector4(c.r, c.g, c.b, a);
        static Vector4 Scaled(Vector4 c, float k) => new Vector4(c.x * k, c.y * k, c.z * k, 1f);
        static SampleStep Plain(ColorValue color, float alpha = 1f) => new SampleStep { Color = Vec(color, alpha) };
        static LayerStep Times(ColorValue color) => new LayerStep { Color = Vec(color), Blend = LayerBlend.Multiply };
        static ChannelJob Number(float v) => new ChannelJob { Weights = Vector4.zero, Const = v };
        static ChannelJob Read(TexIn src, int channel) { var w = Vector4.zero; w[channel] = 1f; return new ChannelJob { Src = src, Weights = w }; }
        static ScalarInput Changed(ScalarInput v, float k, float offset) => new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = v.scale * k, offset = offset, times = v.times };

        static bool HasAlpha(TexInput tex) => tex != null && tex.texture != null && ImportedAs.HasAlpha(tex.texture);

        static bool HasOpacity(BaseBlock color, bool includeColor) =>
            color != null && (includeColor && color.opacity != 1f || !color.ignoreMapAlpha && HasAlpha(color.map));

        static ChannelJob ChannelOf(ScalarInput v, UvTransform mainUv)
        {
            var channel = Channel(v, mainUv ?? new UvTransform());
            if (channel == null) return new ChannelJob { Src = In(Value(v, mainUv)), Weights = v.mode == MaskMode.Weighted ? OnlyR : LumaWeights };
            if (channel.Src != null) channel.Src.Set = v.tex.uv;
            return channel;
        }

        // ── Masks ──

        /// <summary>A value as the rgb of a texture in between, for what a single step can't take.</summary>
        static List<Step> Value(ScalarInput v, UvTransform mainUv)
        {
            var steps = new List<Step> { Plain(ColorValue.White) };
            Multiply(steps, v, mainUv);
            return steps;
        }

        /// <summary>Multiplies the rgb so far by a value. null = 1.</summary>
        static void Multiply(List<Step> steps, ScalarInput v, UvTransform mainUv)
        {
            for (; v != null; v = v.times)
            {
                if (v.tex == null)
                {
                    float k = v.scale + v.offset;
                    if (v.clamp01) k = Mathf.Clamp01(k);
                    if (k != 1f) steps.Add(Times(ColorValue.Gray(k)));
                    continue;
                }
                steps.Add(Fade(v.tex, v.weights, v.mode != MaskMode.Weighted, v.scale, v.offset, mainUv));
                if (v.mode == MaskMode.Rgba) steps.Add(Fade(v.tex, new Vector4(0f, 0f, 0f, 1f), false, 1f, 0f, mainUv));
            }
        }

        /// <summary>Toward black where the mask is low: a · (1 − sat(1 − v)) = a · sat(v).</summary>
        static LayerStep Fade(TexInput tex, Vector4 weights, bool rgb, float scale, float offset, UvTransform mainUv) =>
            new LayerStep { Color = Vec(ColorValue.Black), Mask = In(tex, mainUv), MaskWeights = weights, RgbMask = rgb, MaskScale = -scale, MaskOffset = 1f - offset };

        /// <summary>Puts a value into the mask of a layer.</summary>
        static LayerStep Masked(LayerStep step, ScalarInput v, UvTransform mainUv)
        {
            if (v == null) return step;
            if (v.IsConstant) { step.Strength *= v.Constant; return step; }
            if (v.tex != null && v.mode != MaskMode.Rgba && (v.times == null || v.times.IsConstant))
            {
                step.Mask = In(v.tex, mainUv); step.MaskWeights = v.weights; step.RgbMask = v.mode == MaskMode.Rgb;
                step.MaskScale = v.scale; step.MaskOffset = v.offset;
                if (v.times != null) step.Strength *= v.times.Constant;
            }
            else { step.Mask = In(Value(v, mainUv)); step.MaskWeights = OnlyR; step.RgbMask = true; }
            return step;
        }

        /// <summary>For the steps that only take a channel as their mask.</summary>
        static void SetMask(ScalarInput v, UvTransform mainUv, out TexIn mask, ref Vector4 weights)
        {
            mask = null;
            if (v == null) return;
            bool plain = v.tex != null && v.mode == MaskMode.Weighted && v.times == null && v.scale == 1f && v.offset == 0f;
            mask = plain ? In(v.tex, mainUv) : In(Value(v, mainUv));
            weights = plain ? v.weights : v.mode == MaskMode.Weighted ? OnlyR : LumaWeights;
        }

        // ── The base color and what lies on it ──

        static List<Step> Base(BaseBlock b, bool includeColor, UvTransform mainUv, bool unpremultiply = false)
        {
            if (b == null) return new List<Step> { Plain(ColorValue.White) };
            var color = includeColor ? b.color : ColorValue.White;
            bool adjusts = b.adjust != null && b.adjust.ops.Count > 0, divides = unpremultiply && b.map != null, later = adjusts || divides;
            var steps = new List<Step> { new SampleStep { Src = b.map == null ? null : In(b.map, mainUv), Color = Vec(later ? ColorValue.White : color, includeColor ? b.opacity : 1f), IgnoreTexAlpha = b.ignoreMapAlpha } };
            if (divides) steps.Add(new LayerStep { Src = In(b.map, mainUv), GrayWeights = new Vector4(0f, 0f, 0f, 1f), Blend = LayerBlend.Divide });
            if (adjusts) Adjust(steps, b.adjust, mainUv);
            if (later && !color.Equals(ColorValue.White)) steps.Add(Times(color));
            return steps;
        }

        /// <summary>One pass does gamma → hue → saturation → value → matrix → gradation. What comes in another order, or has a mask of its own, needs another pass.</summary>
        static void Adjust(List<Step> steps, AdjustBlock adjust, UvTransform mainUv)
        {
            var chain = new List<AdjustStep>();
            int last = 0;
            foreach (var op in adjust.ops)
            {
                int rank = op.kind == ColorOpKind.Gamma ? 1 : op.kind == ColorOpKind.HueHsv || op.kind == ColorOpKind.HueOklab ? 2 : op.kind == ColorOpKind.SaturationHsv ? 3
                    : op.kind == ColorOpKind.Brightness && last != 5 ? 4 : op.kind == ColorOpKind.GradientMap ? 6 : 5;
                var step = chain.Count == 0 ? null : chain[chain.Count - 1];
                if (step == null || step.Mask != null || op.mask != null || rank < last || rank == last && rank != 5)
                {
                    chain.Add(step = new AdjustStep());
                    SetMask(op.mask, mainUv, out step.Mask, ref step.MaskWeights);
                }
                last = rank;
                if (rank == 1) step.Hsvg.w = op.amount;
                else if (rank == 2) step.Hsvg.x = op.amount / 360f;
                else if (rank == 3) step.Hsvg.y = op.amount;
                else if (rank == 4) step.Hsvg.z = op.amount;
                else if (rank == 5) step.ColorMatrix = ColorMatrix(op.kind, op.amount) * step.ColorMatrix;
                else { step.Gradation = op.gradient?.texture; step.GradationStrength = op.amount; }
            }
            if (adjust.mask == null) steps.AddRange(chain);
            else if (chain.Count == 1 && chain[0].Mask == null)
            {
                SetMask(adjust.mask, mainUv, out chain[0].Mask, ref chain[0].MaskWeights);
                steps.Add(chain[0]);
            }
            else
            {
                var done = In(steps.Concat(chain));
                steps.Add(Masked(new LayerStep { Src = done, IgnoreTexAlpha = true }, adjust.mask, mainUv));
            }
        }

        static Matrix4x4 ColorMatrix(ColorOpKind kind, float amount)
        {
            var m = Matrix4x4.identity;
            if (kind == ColorOpKind.HueGrayAxis)
            {
                // Around (1, 1, 1); 120° turns red into green, the same direction as HSV.
                float cos = Mathf.Cos(amount * Mathf.Deg2Rad), sin = Mathf.Sin(amount * Mathf.Deg2Rad) / Mathf.Sqrt(3f), third = (1f - cos) / 3f;
                for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++) m[y, x] = x == y ? cos + third : third + ((y - x + 3) % 3 == 1 ? sin : -sin);
                return m;
            }
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++) m[y, x] = (x == y ? amount : 0f) + (kind == ColorOpKind.SaturationLuma ? LumaWeights[x] * (1f - amount) : 0f);
            if (kind == ColorOpKind.Contrast) m.m03 = m.m13 = m.m23 = 0.5f * (1f - amount);
            return m;
        }

        static void AddDetail(List<Step> steps, DetailBlock d, UvTransform mainUv)
        {
            var step = new LayerStep { Src = In(d.albedo, mainUv), IgnoreTexAlpha = d.mode != DetailMode.AlphaBlend, Strength = d.strength, Blend = LayerBlend.Multiply };
            switch (d.mode)
            {
                case DetailMode.X2Srgb: step.Color = Vec(ColorValue.Gray(Double)); break;
                case DetailMode.X2Linear: step.Color = Vec(ColorValue.Gray(2f)); break;
                case DetailMode.HdrpOverlay: step.Blend = LayerBlend.HdrpDetail; step.GrayWeights = OnlyR; step.DetailScale = d.strength; step.Strength = 1f; break;
                case DetailMode.Add: step.Blend = LayerBlend.Add; break;
                case DetailMode.Overlay: step.Blend = LayerBlend.Overlay; break;
                case DetailMode.Screen: step.Blend = LayerBlend.Screen; break;
                case DetailMode.AlphaBlend: step.Blend = LayerBlend.Normal; break;
            }
            steps.Add(Masked(step, d.mask, mainUv));
        }

        /// <summary>m = p · texture + q, what the detail multiplies the base color by. False for the modes that do something else.</summary>
        static bool Factor(DetailMode mode, float strength, out float p, out float q)
        {
            p = mode == DetailMode.X2Srgb ? strength * Double : mode == DetailMode.X2Linear ? 2f * strength : strength;
            q = 1f - strength;
            return mode == DetailMode.X2Srgb || mode == DetailMode.X2Linear || mode == DetailMode.Multiply;
        }

        static void AddLayer(List<Step> steps, LayerBlock layer, UvTransform mainUv)
        {
            if (layer.strength == 0f && layer.alphaCombine == null) return;
            var src = layer.map == null ? null : In(layer.map, mainUv, layer.clipToRect);
            if (layer.adjust != null && layer.adjust.ops.Count > 0)
            {
                var inner = new List<Step> { new SampleStep { Src = src } };
                Adjust(inner, layer.adjust, mainUv);
                src = In(inner);
            }
            steps.Add(Masked(new LayerStep
            {
                Src = src, Color = Vec(layer.color), Strength = layer.strength, Blend = (LayerBlend)(int)layer.blend,
                AlphaMode = layer.alphaCombine == null ? 0 : (int)layer.alphaCombine.Value + 1, LilAlphaMode = layer.alphaCombine != null
            }, layer.mask, mainUv));
        }

        static LayerStep Emission(EmissionBlock e, BaseBlock baseColor, UvTransform mainUv)
        {
            bool alpha = e.useMapAlpha && HasAlpha(e.map);
            var src = e.map == null ? null : In(e.map, mainUv);
            var color = Vec(e.color * e.strength);
            if (e.albedoTint <= 0f && e.mask?.mode != MaskMode.Rgba) return Masked(new LayerStep { Src = src, Color = color, Blend = LayerBlend.Add, IgnoreTexAlpha = !alpha }, e.mask, mainUv);
            var steps = new List<Step> { new SampleStep { Src = src, Color = color, IgnoreTexAlpha = !alpha } };
            Multiply(steps, e.mask, mainUv);
            if (e.albedoTint > 0f) steps.Add(new LayerStep { Src = In(Base(baseColor, true, mainUv)), Blend = LayerBlend.Multiply, IgnoreTexAlpha = true, Strength = e.albedoTint });
            return new LayerStep { Src = In(steps), Blend = LayerBlend.Add, IgnoreTexAlpha = !alpha };
        }

        static void AddAlpha(List<Step> steps, AlphaBlock a, UvTransform mainUv)
        {
            LayerStep Alpha(int mode, float value) => new LayerStep { Blend = LayerBlend.Keep, AlphaMode = mode, Color = new Vector4(1f, 1f, 1f, value) };
            if (a.mask != null) steps.Add(Masked(Alpha((int)a.combine + 1, 1f), a.mask, mainUv));
            if (a.scale != 1f) steps.Add(Alpha(2, a.scale));
            if (a.offset != 0f) steps.Add(Alpha(a.offset > 0f ? 3 : 4, Mathf.Abs(a.offset)));
        }

        // ── Shadow color ──

        const float MostRatio = 4f;

        /// <summary>The color of one step: as it is seen (model.md §2.2), or with ratio what the base color has to be multiplied by to get it.</summary>
        static List<Step> ShadeOf(ShadeStep step, Func<List<Step>> albedo, bool ratio, UvTransform mainUv)
        {
            var map = step.map == null ? null : In(step.map, mainUv);
            bool weighted = map != null && step.mapAlphaIsWeight, times = step.source == ShadeSource.AlbedoTimesMap;
            if (ratio && step.source == ShadeSource.Albedo) return new List<Step> { Plain(step.color) };
            if (step.source == ShadeSource.Lut && map != null)
            {
                map.WrapU = map.WrapV = TextureWrapMode.Clamp;
                map = In(new LutStep { Base = Simplified(albedo()), Table = map });
            }
            // A texture that covers everything: the color is the texture, or the texture is the ratio.
            if (!weighted && (ratio ? times : !times && step.source != ShadeSource.Albedo)) return new List<Step> { new SampleStep { Src = map, Color = Vec(step.color), IgnoreTexAlpha = true } };

            var steps = ratio && times ? new List<Step> { Plain(ColorValue.White) } : albedo();
            if (step.source != ShadeSource.Albedo && (map != null || !times)) steps.Add(new LayerStep { Src = map, Blend = times ? LayerBlend.Multiply : LayerBlend.Normal, IgnoreTexAlpha = !weighted });
            if (!step.color.Equals(ColorValue.White)) steps.Add(Times(step.color));
            if (!ratio || times) return steps;
            steps.Add(new LayerStep { Src = In(albedo()), Blend = LayerBlend.Divide, IgnoreTexAlpha = true });
            // Where the base color is nearly black the factor gets huge and nobody sees it. All of the texture would be stored that much darker for it.
            steps.Add(new LayerStep { Color = Vec(ColorValue.Gray(MostRatio)), Blend = LayerBlend.Darken });
            return steps;
        }

        // Where the light comes from when shadows are painted in: from above and in front. Without a normal map everything is on the lit side.
        static readonly Vector3 PaintLight = new Vector3(0f, 0.70710678f, 0.70710678f);

        static void PaintShade(List<Step> steps, ToonShadeBlock shade, NormalBlock normal, UvTransform mainUv)
        {
            if (shade.steps.Count == 0 || normal?.first?.map == null && normal?.second?.map == null) return;
            var soFar = new List<Step>(steps);
            var bump = In(Normal(normal, mainUv, Matrix4x4.identity).Steps);
            // h = N · L / 2 + 1/2, and the normal is stored as N / 2 + 1/2.
            float center = 0.5f - 0.5f * (PaintLight.x + PaintLight.y + PaintLight.z);
            LayerStep Where(ShadeStep s, bool lit, LayerStep step)
            {
                float width = Mathf.Max(s.max - s.min, 1f / RampMath.Width);
                step.Mask = bump; step.MaskWeights = PaintLight;
                step.MaskScale = (lit ? 1f : -1f) / width; step.MaskOffset = lit ? (center - s.min) / width : (s.max - center) / width;
                return step;
            }
            List<Step> Color(ShadeStep s) => ShadeOf(s, () => new List<Step>(soFar), false, mainUv);

            var color = Color(shade.steps[0]);
            foreach (var s in shade.steps.Skip(1)) color.Add(Where(s, false, new LayerStep { Src = In(Color(s)), IgnoreTexAlpha = true, Strength = s.strength }));
            if (shade.selfTint > 0f) color.Add(new LayerStep { Src = In(soFar), Blend = LayerBlend.Multiply, IgnoreTexAlpha = true, Strength = shade.selfTint });
            var amount = new List<Step> { Plain(ColorValue.White), Where(shade.steps[0], true, new LayerStep { Color = Vec(ColorValue.Black) }) };
            Multiply(amount, shade.strength, mainUv);
            steps.Add(new LayerStep { Src = In(color), IgnoreTexAlpha = true, Strength = shade.steps[0].strength, Mask = In(amount) });
        }

        // ── Normals ──

        /// <summary>One normal map with its strength. A mask multiplies the strength, or with the lerp of the second map goes back to a flat surface.</summary>
        static NormalStep OneNormal(NormalLayer layer, NormalBlock block, bool isSecond, UvTransform mainUv)
        {
            if (layer == null) return new NormalStep();
            if (layer.mask == null) return new NormalStep { A = In(layer.map, mainUv), ScaleA = layer.scale, SrpScale = block.srpScale };
            var step = new NormalStep { B = In(layer.map, mainUv), ScaleB = layer.scale, SrpScale = block.srpScale, Blend = NormalBlend.Whiteout, MaskLerp = isSecond && block.secondMaskLerp };
            SetMask(layer.mask, mainUv, out step.Mask, ref step.MaskWeights);
            return step;
        }
    }
}
