using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;   // BakeTypes.cs

namespace YanK.MaterialConverter
{
    // ───────────────────────── 1. Enums ─────────────────────────

    /// <summary>Which UV set a texture uses. Other = the source has it and the model does not take it (Panosphere, Polar, Rim…); the original value is in native.</summary>
    internal enum UvSource { Uv0, Uv1, Uv2, Uv3, MatCap, Screen, World, Object, Other }

    /// <summary>Raw = the original UV as it is. Main = MaterialModel.mainUv first, then this texture's own transform.</summary>
    internal enum UvBase { Raw, Main }

    /// <summary>Which comes first, the rotation or the ST. Formula in model.md §2.3.</summary>
    internal enum UvOrder { TileThenRotate, RotateThenTile }

    /// <summary>What the sampled value is. Color = a color (imported as sRGB); Data = numbers (sRGB off); Normal = a tangent-space normal (Unity's convention).</summary>
    internal enum TexRole { Color, Data, Normal }

    /// <summary>How a mask becomes a strength. Weighted = dot(rgba, weights); Rgb = each of the three channels is its own strength; Rgba = RGB multiplies the color, A multiplies the strength.</summary>
    internal enum MaskMode { Weighted, Rgb, Rgba }

    /// <summary>How it is blended. Formulas in model.md §2.5.</summary>
    internal enum BlendKind { Normal, Add, Screen, Multiply, Overlay, Darken, Lighten, Subtract }

    /// <summary>When an effect is blended in. Before = blended into the base color, so light and shadow multiply it afterwards; After = laid over the color after lighting.</summary>
    internal enum LightOrder { BeforeLighting, AfterLighting }

    /// <summary>Which side it is visible on.</summary>
    internal enum FaceSide { Both, Front, Back }

    /// <summary>Curve of a border. A hard edge is min = max, there is no extra kind for it.</summary>
    internal enum EdgeCurve { Linear, Smoothstep }

    /// <summary>Surface blending. There is no split like Standard's Fade / Transparent; the difference is kept in each effect's fadeWithAlpha (model.md §2.4).</summary>
    internal enum SurfaceMode { Opaque, Cutout, Transparent, PremultipliedTexture, Additive, SoftAdditive, Multiply, Multiply2x, Custom }

    /// <summary>How it is lit. Unlit = takes no light; Flat = multiplied by the light but without a light and a dark side; Lambert = saturate(N·L); Toon = see shade.</summary>
    internal enum LightingModel { Unlit, Flat, Lambert, Toon }

    /// <summary>Where the shadow color comes from. Formulas in model.md §2.2.</summary>
    internal enum ShadeSource { Albedo, AlbedoTimesMap, Map, Lut }

    /// <summary>Where received shadows are applied. BeforeBorder = multiplied into the shade value; AfterBorder = multiplied into the result of the border; DarkenLight = only darkens the light.</summary>
    internal enum ShadowReceiveMode { BeforeBorder, AfterBorder, DarkenLight }

    /// <summary>How a border map acts. MultiplyInput = multiplied into the shade value; MultiplyResult = multiplied into the result of the border; AddToNdotL = added to N·L.</summary>
    internal enum BorderMapMode { MultiplyInput, MultiplyResult, AddToNdotL }

    /// <summary>Format of a face SDF texture. RightLeftRG = lilToon style (R light on the right, G light on the left, B blends back to the normal shadow, A strength); Mirrored = one channel, flipped left to right for the other side.</summary>
    internal enum SdfLayout { RightLeftRG, Mirrored }

    /// <summary>How a detail texture acts on the base color. Formulas in model.md §2.5.</summary>
    internal enum DetailMode { X2Srgb, X2Linear, HdrpOverlay, Multiply, Add, AlphaBlend, Overlay, Screen }

    internal enum PbrWorkflow { Metallic, Specular }

    internal enum AlphaCombine { Replace, Multiply, Add, Subtract }

    /// <summary>Color adjustment steps. The formula of each one is in model.md §2.5.</summary>
    internal enum ColorOpKind { Gamma, HueHsv, HueGrayAxis, HueOklab, SaturationHsv, SaturationLuma, Brightness, Contrast, GradientMap }

    internal enum MatcapUp { Camera, World }

    internal enum OutlineSpace { Object, World, Screen }

    internal enum VertexChannel { None, R, G, B, A }

    internal enum LayerSide { Both, LeftOnly, RightOnly }

    /// <summary>Copy = copied symmetrically to left and right; FlipCopy = the image on the left half is flipped left to right as well; FlipMirrored = flipped on the side with mirrored UV. Several can be set at once.</summary>
    [Flags] internal enum LayerMirror { None = 0, Copy = 1, FlipCopy = 2, FlipMirrored = 4 }

    internal enum BlinkWave { Sine, Square }

    /// <summary>Why the source material does not display properly (q11 §1.4, checked in this order). None = it is fine. With CompileError the shader name is normal; only ShaderUtil.ShaderHasError finds it.</summary>
    internal enum BrokenKind { None, ShaderMissing, CompileError, WrongPipeline, NotSupported, VariantBroken }

    /// <summary>How sure the mapping of a field is. Sure = a family reader or a high score; Likely = with a question mark; Ask = the user has to confirm; User = the user chose it.</summary>
    internal enum FieldConfidence { Sure, Likely, Ask, User }

    // ───────────────────────── 2. Basic values ─────────────────────────

    /// <summary>A color. Always the linear RGB the shader sees, can be above 1. No alpha: alpha is either an opacity or a strength, and each has its own field.</summary>
    internal struct ColorValue : IEquatable<ColorValue>
    {
        public float r, g, b;   // linear, 0 or more, no upper limit

        public ColorValue(float r, float g, float b) { this.r = r; this.g = g; this.b = b; }
        public static ColorValue White => new ColorValue(1f, 1f, 1f);
        public static ColorValue Black => new ColorValue(0f, 0f, 0f);
        public static ColorValue Gray(float v) => new ColorValue(v, v, v);
        public float Max => Mathf.Max(r, Mathf.Max(g, b));
        public float Luma => 0.2126729f * r + 0.7151522f * g + 0.0721750f * b;   // Rec.709
        public bool IsBlack => Max <= 0f;
        public static ColorValue operator *(ColorValue a, float s) => new ColorValue(a.r * s, a.g * s, a.b * s);
        public static ColorValue operator *(ColorValue a, ColorValue c) => new ColorValue(a.r * c.r, a.g * c.g, a.b * c.b);
        public static ColorValue Lerp(ColorValue a, ColorValue c, float t) => new ColorValue(a.r + (c.r - a.r) * t, a.g + (c.g - a.g) * t, a.b + (c.b - a.b) * t);
        public bool Equals(ColorValue o) => r == o.r && g == o.g && b == o.b;
        public override bool Equals(object o) => o is ColorValue c && Equals(c);
        public override int GetHashCode() => (r, g, b).GetHashCode();
    }

    /// <summary>One UV transform. Order and formula in model.md §2.3.</summary>
    internal sealed class UvTransform
    {
        public Vector2 tiling = Vector2.one;             // multiplier
        public Vector2 offset = Vector2.zero;            // offset (UV)
        public Vector2 scroll = Vector2.zero;            // scroll, UV per second
        public float rotation;                           // angle (degrees), positive = x' = x·cos − y·sin
        public float rotationSpeed;                      // degrees / second
        public Vector2 pivot = new Vector2(0.5f, 0.5f);  // center of the rotation, in the UV of "the step that rotates"
        public UvOrder order = UvOrder.TileThenRotate;   // which comes first, ST or rotation

        public bool IsIdentity => tiling == Vector2.one && offset == Vector2.zero && !HasMotion && rotation == 0f;
        public bool HasMotion => scroll != Vector2.zero || rotationSpeed != 0f;
        public UvTransform Clone() => (UvTransform)MemberwiseClone();
    }

    /// <summary>One texture input. The variable itself is null = the source has no texture assigned (do not put a white texture there instead).</summary>
    internal sealed class TexInput
    {
        public Texture texture;                              // the texture. Only null when missingGuid has a value (the file is gone)
        public string missingGuid;                           // the original GUID when the texture file is gone; null = not missing
        public string sourceProperty;                        // the property it comes from, for the report and for rewriting animations; null = put together, not from a property
        public TexRole role = TexRole.Color;                 // how to read the sampled value
        public UvSource uv = UvSource.Uv0;                   // which UV set
        public UvBase uvBase = UvBase.Raw;                   // whether mainUv is applied first
        public UvTransform transform = new UvTransform();    // this texture's own transform; leave it at identity when the source shader does not use its ST
        public TextureWrapMode wrapU = TextureWrapMode.Repeat;  // the sampler the shader really uses, not always this texture's own settings
        public TextureWrapMode wrapV = TextureWrapMode.Repeat;
        public FilterMode filter = FilterMode.Bilinear;
        public int slice = -1;                               // index of the slice when texture is a texture array; −1 = normal texture
        public bool normalAG;                                // role = Normal: x in A and y in G, also when it is not imported as a normal map (HDRP's detail map); false = unpacked like a normal map

        public bool IsMissing => texture == null && !string.IsNullOrEmpty(missingGuid);
        public TexInput Clone() { var c = (TexInput)MemberwiseClone(); c.transform = transform.Clone(); return c; }
    }

    /// <summary>One number input: v = c × scale + offset, then clamped to 0–1 with clamp01; c = the mask value, without a texture c = 1. When times is not null, it is multiplied in too.</summary>
    internal sealed class ScalarInput
    {
        public TexInput tex;                                 // null = constant (the value is then scale + offset)
        public MaskMode mode = MaskMode.Weighted;            // how to get a value from RGBA
        public Vector4 weights = new Vector4(1, 0, 0, 0);    // only used with mode = Weighted; a single channel = 1 in its place, 0 in the others
        public float scale = 1f;                             // multiplier; inverted = negative scale, and offset makes up for it
        public float offset;                                 // offset
        public bool clamp01 = true;                          // only the border map of AddToNdotL uses false
        public ScalarInput times;                            // a second input that is multiplied in; null = none
        public string sourceProperty;                        // the property the multiplier comes from (example: _Smoothness), for renaming in animations; null = none

        public static ScalarInput Const(float v) => new ScalarInput { scale = v };
        public static ScalarInput From(TexInput t, int channel, float scale = 1f, float offset = 0f)
        { var w = Vector4.zero; w[channel] = 1f; return new ScalarInput { tex = t, weights = w, scale = scale, offset = offset }; }

        public bool IsConstant => tex == null && (times == null || times.IsConstant);
        /// <summary>The constant you get when the texture term counts as its average, 1. With IsConstant it is the real value.</summary>
        public float Constant { get { float v = scale + offset; if (clamp01) v = Mathf.Clamp01(v); return times == null ? v : v * times.Constant; } }
        /// <summary>0–3 when it reads exactly one channel, otherwise −1 (has to be baked).</summary>
        public int SingleChannel { get {
            if (mode != MaskMode.Weighted) return -1;
            int found = -1;
            for (int i = 0; i < 4; i++) { if (weights[i] == 0f) continue; if (weights[i] != 1f || found >= 0) return -1; found = i; }
            return found; } }
    }

    // ───────────────────────── 3. The model ─────────────────────────

    /// <summary>Everything in one material. Blocks that can be null: null = the source does not have this feature on. An empty list = none.
    /// These types have no [Serializable] on purpose: on a reload Unity would turn null blocks into default values, which switches on features that are off.</summary>
    internal sealed class MaterialModel
    {
        public SourceInfo source = new SourceInfo();              // where it comes from. Never null
        public UvTransform mainUv = new UvTransform();            // main UV (ST, scroll, rotation of the main texture). Never null
        public ScalarInput uvMotionMask;                          // multiplied into the time of mainUv (MToon); null = none
        public bool shiftBackfaceUv;                              // adds 1 to uv0.x on back faces; default false
        public SurfaceBlock surface = new SurfaceBlock();         // blending, depth, culling. Never null
        public BaseBlock baseColor = new BaseBlock();             // main color. Never null
        public LightingBlock lighting = new LightingBlock();      // lighting. Never null
        public AlphaBlock alpha;                                  // alpha from anywhere but the main texture; null = only the main color's alpha
        public List<LayerBlock> layers = new List<LayerBlock>();  // textures laid over the main color, in blend order
        public NormalBlock normal;                                // normals; null = the vertex normals
        public DetailBlock detail;                                // detail color (the detail normal goes in normal.second); null = off
        public HeightBlock height;                                // parallax; null = off
        public ScalarInput occlusion;                             // AO: only darkens indirect light, 1 = not darkened. A texture that pushes the shadow border goes in ShadeStep.borderMap; null = none
        public PbrBlock pbr;                                      // metallic, smoothness, reflection; null = the source has no PBR (do not fill in metallic 0, smoothness 0)
        public BlinnPhongBlock blinnPhong;                        // highlight of Legacy and URP Simple Lit; null = none. Never there together with pbr
        public ToonShadeBlock shade;                              // toon shadows; always there when lighting.model = Toon, null in all other cases
        public ToonSpecBlock toonSpec;                            // toon highlight; null = off
        public HairSpecBlock hairSpec;                            // hair highlight (angel ring); null = off
        public List<MatcapBlock> matcaps = new List<MatcapBlock>();      // in blend order
        public List<RimBlock> rims = new List<RimBlock>();               // rim light; RimShade = a rim whose blend is Multiply
        public BacklightBlock backlight;                          // backlight; null = off
        public List<EmissionBlock> emissions = new List<EmissionBlock>(); // emission, in order
        public EmissionBlock darkEmission;                        // an emission that gives no light now: black, strength 0, or switched off; an animation or a script lights it. Only when emissions is empty; null = none
        public OutlineBlock outline;                              // outline; null = no outline (the writer always has to switch it off itself)
        public GlitterBlock glitter;                              // glitter; null = off
        public DissolveBlock dissolve;                            // dissolve; null = off
        public DistanceFadeBlock distanceFade;                    // changes color or fades out with distance; null = off
        public RefractionBlock refraction;                        // refraction; null = off
        public GemBlock gem;                                      // gem; null = not a gem. When it has a value, refraction has one too
        public FurBlock fur;                                      // fur; null = none
        public UdimDiscardBlock udim;                             // hiding of UV tiles; null = off
        public ExtraBlock extra = new ExtraBlock();               // additional systems. Never null
        public NativeBag native;                                  // the source's original properties. Always there once the file was read
    }

    /// <summary>About the source, filled in by the shared part of the conversion (families only deal with isFace and gammaProject). A writer must not write differently because of what the source is; this is only for the report, the fast path and the UI.</summary>
    internal sealed class SourceInfo
    {
        public string materialName;           // material name
        public string shaderName;             // shader name; for a locked material the original name; null when the shader is gone and nobody recognizes it
        public string shaderGuid;             // the shader's GUID. Always taken from the original asset: a copied material loses the GUID of a shader that is gone
        public long shaderFileId;             // built-in shaders share one GUID, this tells them apart; also half of the key of a mapping file
        public string familyId;               // ShaderFamily.Id; null = unknown shader, only the generic mapping ran
        public string variant;                // variant code the family defines itself; null = no distinction
        public float confidence = 1f;         // how sure the family is, 0–1: 1 = certain; 0.6 or more = the whole report is marked "guessed"; below 0.6 = the user has to choose
        public string evidence;               // code for what it was recognized by (guid, lockedTag, user, fingerprint…), for the report; null = not recorded
        public string parentMaterialGuid;     // parent of a material variant; null = not a variant
        public BrokenKind broken;             // why it is broken; None = it is fine. With ShaderMissing the values come from m_SavedProperties, and values that were never saved use the default the reader gives
        public bool locked;                   // was locked by optimizing (Poiyomi)
        public bool gammaProject;             // the source project is Gamma: results can only be Approx
        public bool isFace;                   // the source clearly marks it as a face (NiloToon, PotaToon); default false, do not guess from the name
        public float objectScale = 1f;        // scale of the objects that use it (NonToonScale.FromUsers); 1 = none or not known
        public bool objectScaleMixed;         // those objects differ in scale, or one is stretched
        public List<string> animatedProperties = new List<string>();  // names of properties that are marked as animated or driven by an animation; warn before baking them into a texture
    }

    internal sealed class StencilBlock
    {
        public int reference;                                      // 0–255
        public int readMask = 255, writeMask = 255;                // 0–255
        public CompareFunction compare = CompareFunction.Always;
        public StencilOp pass = StencilOp.Keep, fail = StencilOp.Keep, zFail = StencilOp.Keep;
        public bool IsDefault => reference == 0 && readMask == 255 && writeMask == 255 && compare == CompareFunction.Always && pass == StencilOp.Keep && fail == StencilOp.Keep && zFail == StencilOp.Keep;
    }

    internal sealed class SurfaceBlock
    {
        public SurfaceMode mode = SurfaceMode.Opaque;              // judged by the real render state, not by the menu value in the Inspector
        public BlendMode srcColor = BlendMode.One, dstColor = BlendMode.Zero;   // mode = Custom: to be copied. Additive, SoftAdditive, Multiply: whether the color is multiplied by alpha, see Blending. Otherwise just for checking
        public BlendMode srcAlpha = BlendMode.One, dstAlpha = BlendMode.Zero;
        public BlendOp colorOp = BlendOp.Add, alphaOp = BlendOp.Add;
        public float? cutoff;                                      // clip(alpha − cutoff); 0–1; null = no clipping. Transparent can have a value too
        public float? shadowCutoff;                                // threshold of the shadow and depth passes; null = same as cutoff
        public bool alphaToMask;                                   // Alpha to Coverage; default false
        public bool alphaToMaskUnset;                              // the source shader has no setting for Alpha to Coverage
        public bool dither;                                        // dithering instead of clipping or transparency; default false
        public CullMode cull = CullMode.Back;                      // Off = double-sided
        public bool flipBackNormal = true;                         // flips the normal on back faces. false for URP's built-in shaders
        public bool? zWrite = true;                                // write depth; null = the target's own standard for this mode (the user does not carry it over). Readers always fill in true or false
        public CompareFunction zTest = CompareFunction.LessEqual;
        public bool depthPrepass;                                  // draws depth once first (two-pass transparent, EarlyZ, HDRP prepass)
        public int queueOffset;                                    // renderQueue − the standard queue of this family for this mode (model.md §2.4); default 0
        public float offsetFactor, offsetUnits;                    // Offset; default 0
        public ColorWriteMask colorMask = ColorWriteMask.All;      // 0 = only writes depth or stencil, draws no color
        public StencilBlock stencil;                               // null = does not use stencil
        public bool fog = true;                                    // takes fog
        public bool castShadow = true;                             // casts shadows (the pass switch on the material)
        public float casterBias;                                   // the shadow pass moves the surface this far away from the light, in metres; 0 = casts at the surface
        public bool instancing;                                    // Material.enableInstancing
        public bool doubleSidedGI;                                 // Material.doubleSidedGI
        public BackFaceBlock backFace;                             // another color on back faces; null = back looks the same as front

        public SurfaceBlock Clone() => (SurfaceBlock)MemberwiseClone();
    }

    /// <summary>col = lerp(col, color, strength), only on back faces.</summary>
    internal sealed class BackFaceBlock
    {
        public ColorValue color = ColorValue.White;                // linear
        public float strength = 1f;                                // 0–1, alpha of the source color
        public LightOrder order = LightOrder.BeforeLighting;       // After in lilToon, Before in Poiyomi and NiloToon
    }

    /// <summary>Main color: rgb = adjust(map.rgb) × vertex color × color; a = map.a × vertex color a × opacity.</summary>
    internal sealed class BaseBlock
    {
        public TexInput map;                                       // main texture; uvBase = Main, transform = identity. null = plain color
        public ColorValue color = ColorValue.White;                // linear
        public float opacity = 1f;                                 // 0–1, alpha of the source's main color
        public bool ignoreMapAlpha;                                // true = how opaque it is depends only on opacity (example: smoothness is in the main texture's A)
        public float vertexColor;                                  // how much vertex color is mixed in, 0–1; 0 = not used
        public float vertexAlpha;                                  // how much vertex alpha is mixed in, 0–1; 0 = not used
        public bool vertexColorIsSrgb;                             // true = the shader converts the vertex color to linear first; default false = multiplied directly
        public AdjustBlock adjust;                                 // color adjustment; null = none
    }

    /// <summary>Color adjustment: does the steps in ops one by one in their order, then lerp(original color, result, mask). Another order gives another result, so it is kept as a list.</summary>
    internal sealed class AdjustBlock
    {
        public List<ColorOp> ops = new List<ColorOp>();            // never put in steps that "do nothing"
        public ScalarInput mask;                                   // mask of the whole chain; null = everywhere

        /// <summary>Gets the four values when it can be written exactly as lilToon's HSVG (gamma → hue → saturation → value, without masks of their own).</summary>
        public bool TryGetHsvg(out float hueTurns, out float saturation, out float value, out float gamma)
        {
            hueTurns = 0f; saturation = 1f; value = 1f; gamma = 1f;
            int last = -1;
            foreach (var op in ops)
            {
                int rank = op.kind == ColorOpKind.Gamma ? 0 : op.kind == ColorOpKind.HueHsv ? 1 : op.kind == ColorOpKind.SaturationHsv ? 2 : op.kind == ColorOpKind.Brightness ? 3 : -1;
                if (rank <= last || op.mask != null) return false;
                last = rank;
                if (rank == 0) gamma = op.amount; else if (rank == 1) hueTurns = op.amount / 360f; else if (rank == 2) saturation = op.amount; else value = op.amount;
            }
            return true;
        }
    }

    internal sealed class ColorOp
    {
        public ColorOpKind kind;
        public float amount = 1f;                                  // hue: degrees (0 = no change); others: multiplier or exponent (1 = no change); GradientMap: blend amount 0–1
        public TexInput gradient;                                  // only for GradientMap: horizontal 1D texture, R, G and B are each looked up on their own
        public ScalarInput mask;                                   // this step's own mask; null = everywhere
    }

    /// <summary>a = combine(a, mask); then a = saturate(a × scale + offset); then times fresnel.</summary>
    internal sealed class AlphaBlock
    {
        public ScalarInput mask;                                   // null = no mask, only scale, offset and fresnel below
        public AlphaCombine combine = AlphaCombine.Multiply;       // with Replace neither the main texture's alpha nor opacity counts
        public float scale = 1f, offset;                           // last linear adjustment (HDRP remap, Poiyomi AlphaMod, Uber AlphaStrength)
        public FresnelAlphaBlock fresnel;                          // changes alpha with the view angle; null = none
    }

    /// <summary>h = saturate(1 − smoothstep(min(sharpness, width), width, N·V)); f = |lerp(1, h, strength)|, with invert 1 − f.</summary>
    internal sealed class FresnelAlphaBlock
    {
        public float strength = 1f;                                // strength
        public float sharpness;                                    // lower end of the smoothstep, N·V
        public float width = 0.5f;                                 // upper end of the smoothstep, N·V
        public bool invert;
    }

    /// <summary>A layer: a = map.a × strength × mask; col = blend(col, map.rgb × color, a). With lit &lt; 1, blends a·lit before lighting and then a·(1−lit) after lighting.</summary>
    internal sealed class LayerBlock
    {
        public TexInput map;                                       // null = plain color
        public ColorValue color = ColorValue.White;                // linear
        public float strength = 1f;                                // 0–1, includes the alpha of the source color
        public ScalarInput mask;                                   // null = everywhere
        public BlendKind blend = BlendKind.Normal;
        public AlphaCombine? alphaCombine;                         // how the layer's alpha changes the material's alpha; null = no change. With a value, the layer's rgb is blended in over the whole surface instead (model.md §2.5)
        public float lit = 1f;                                     // 1 = lit; 0 = unlit
        public bool clipToRect;                                    // decal: transparent where the transformed UV is outside 0–1
        public FaceSide faces = FaceSide.Both;
        public LayerSide side = LayerSide.Both;                    // only left or only right (judged by the tangent direction, only makes sense with mirrored UV)
        public LayerMirror mirror = LayerMirror.None;
        public AdjustBlock adjust;                                 // the layer's own color adjustment; null = none
        public FlipbookBlock flipbook;                             // flipbook animation; null = none
    }

    internal sealed class FlipbookBlock
    {
        public int columns = 1, rows = 1, frames = 1;              // size of the grid, number of frames in all
        public float fps = 30f;                                    // 0 = stays on the last frame
        public Vector2 frameScale = Vector2.one;                   // share of each cell that is really used, 0–1
    }

    internal sealed class NormalLayer
    {
        public TexInput map;                                       // role = Normal. Never null
        public float scale = 1f;                                   // strength, can be negative
        public ScalarInput mask;                                   // null = everywhere. How it acts: for first it always multiplies scale; for second see NormalBlock.secondMaskLerp
    }

    internal sealed class NormalBlock
    {
        public NormalLayer first;                                  // main normal; null = only the second one
        public NormalLayer second;                                 // second normal or detail normal; null = none
        public NormalBlend secondBlend = NormalBlend.Whiteout;     // how the two are combined: Whiteout = xy added, z multiplied (Built-in, lilToon, Poiyomi); Rnm = URP, HDRP. The enum is the one of q12, FirstOnly never occurs
        public bool secondMaskLerp;                                // how second.mask is used: false = multiplied into the strength (lilToon); true = combine first, then lerp back to the first one (Standard, URP, HDRP)
        public bool srpScale;                                      // how the strength is applied: false = scales xy first, then computes z (Built-in, lilToon); true = computes z first, then scales (URP, HDRP). These three fields only affect baking
    }

    /// <summary>Detail color, multiplied into the base color before lighting. The normal is in normal.second.</summary>
    internal sealed class DetailBlock
    {
        public TexInput albedo;                                    // never null. HdrpOverlay only uses R (linear)
        public DetailMode mode = DetailMode.X2Srgb;
        public float strength = 1f;                                // 0–2 for X2Linear and HdrpOverlay; 0–1 for the others
        public ScalarInput mask;                                   // null = everywhere
    }

    /// <summary>Parallax: offset = (h − center) × amplitude × view direction xy / z. The unit is UV (tiling already applied).</summary>
    internal sealed class HeightBlock
    {
        public ScalarInput map;                                    // height 0–1. Never null
        public float amplitude = 0.02f;                            // in UV. For converting HDRP centimeters see model.md §2.1
        public float center = 0.5f;                                // which height counts as the surface: Standard 0.5, HDRP POM 1
        public bool steepParallax;                                 // true = traced step by step (POM); false = only offset once
    }

    internal sealed class PbrBlock
    {
        public PbrWorkflow workflow = PbrWorkflow.Metallic;
        public ScalarInput metallic = ScalarInput.Const(0f);       // 0–1, linear. Not used by the Specular workflow
        public ScalarInput smoothness = ScalarInput.Const(0.5f);   // 0–1, perceptual smoothness = 1 − perceptual roughness
        public ColorValue specular = ColorValue.Gray(0.04f);       // F0 color of the Specular workflow, linear. Not used by the Metallic workflow
        public TexInput specularMap;                               // F0 texture, its rgb is multiplied with specular; null = none
        public float reflectance = 0.04f;                          // F0 of non-metals (linear) 0–1. Used by the Metallic workflow
        public float highlight = 1f;                               // strength of direct highlights; 0 = off
        public float environment = 1f;                             // strength of environment reflections; 0 = off
        public ColorValue tint = ColorValue.White;                 // color multiplied into highlights and reflections
        public TexInput tintMap;                                   // texture for the same; null = none
        public BlendKind blend = BlendKind.Add;                    // how reflections are laid on top; always Add for PBR families
        public float normalStrength = 1f;                          // normal used for reflections: 0 = vertex normal, 1 = normal map
        public bool fadeWithAlpha = true;                          // when transparent, highlights and reflections fade along. Standard Fade = true, Transparent = false
        public bool specularAA;                                    // geometric specular anti-aliasing
        public float anisotropy;                                   // −1–1; 0 = isotropic
        public ColorValue? sheen;                                  // edge color of cloth, linear; null = not cloth
        public ClearCoatBlock clearCoat;                           // null = off
        public SubsurfaceBlock subsurface;                         // subsurface, light passing through; null = off
        public CubemapBlock cubemap;                               // custom reflection texture; null = uses the scene's reflection probes
    }

    internal sealed class ClearCoatBlock
    {
        public ScalarInput strength = ScalarInput.Const(1f);       // 0–1
        public ScalarInput smoothness = ScalarInput.Const(1f);     // 0–1, perceptual
    }

    internal sealed class SubsurfaceBlock
    {
        public ColorValue color = ColorValue.White;                // color that shines through, linear
        public ScalarInput strength = ScalarInput.Const(1f);       // 0–1
        public ScalarInput thickness;                              // 0–1, 1 = thick, lets no light through; null = no thickness texture
    }

    internal sealed class CubemapBlock
    {
        public Texture cubemap;                                    // never null
        public ColorValue color = ColorValue.White;                // linear
        public bool overrideProbe;                                 // true = always uses this one; false = only when the scene has no probe
        public float lit;                                          // 0–1, multiplied by the light
    }

    /// <summary>Highlight = pow(N·H, exponent) × color × gloss × light, not multiplied by N·L.</summary>
    internal sealed class BlinnPhongBlock
    {
        public ColorValue color = ColorValue.Gray(0.5f);           // linear
        public float exponent = 10f;                               // exponent, 2 or more
        public ScalarInput gloss = ScalarInput.Const(1f);          // 0–1
    }

    internal sealed class LightingBlock
    {
        public LightingModel model = LightingModel.Lambert;
        public float unlit;                                        // 0–1, how much is blended toward "unlit". Always 1 when model = Unlit
        public float? min;                                         // lower limit of the light (linear brightness); null = no lower limit
        public float? max;                                         // upper limit of the light; null = no upper limit
        public float monochrome;                                   // 0–1, how much the light color turns gray
        public float indirectFlatten;                              // 0 = ambient light follows the normal; 1 = the average is used everywhere
        public float receiveShadow = 1f;                           // 0–1. Not used when model = Toon, see ShadeStep.receiveShadow then
        public float vertexLights = 1f;                            // 0–1, strength of vertex lights
        public bool additiveMax;                                   // additional lights take the maximum and do not add up (lilToon, Poiyomi); default false
        public LightDirectionBlock direction;                      // changes the light direction; null = the light of the scene
    }

    internal sealed class LightDirectionBlock
    {
        public Vector3 direction = Vector3.up;                     // direction toward the light
        public bool objectSpace;                                   // false = world space
        public bool replace = true;                                // true = replaces; false = added to the direction of the scene's light (length = influence, lilToon)
    }

    // ── Toon shadows ──

    /// <summary>One shadow border. t = border(shade value h; min, max, curve), 1 = lit; h = half Lambert = N·L/2 + 1/2.</summary>
    internal sealed class ShadeStep
    {
        public float min = 0.45f, max = 0.55f;                     // range in h, min ≤ max; can be below 0 or above 1, do not clamp; min = max = hard edge
        public EdgeCurve curve = EdgeCurve.Linear;
        public ShadeSource source = ShadeSource.Albedo;            // how the shadow color is computed
        public ColorValue color = ColorValue.Gray(0.75f);          // shadow color, linear
        public TexInput map;                                       // shadow color texture; null = white. source = Map and null here is a plain color
        public bool mapAlphaIsWeight;                              // true = the texture's alpha says how much of it is used; where it is 0: the base color (source = Map) or white (AlbedoTimesMap), model.md §2.2
        public float strength = 1f;                                // 0–1, strength of this step. Steps with 0 do not go in the list
        public float normalStrength = 1f;                          // 0 = vertex normal, 1 = normal map
        public float receiveShadow = 1f;                           // 0–1, how much shadow is received
        public ScalarInput borderMap;                              // texture that pushes the border (how it acts is in ToonShadeBlock.borderMapMode); null = none
        public ScalarInput blurMap;                                // multiplied into the width of the border; null = none
    }

    /// <summary>Toon shadows. When ramp has a value, steps is empty; sdf can be there together with steps. The order they are combined in is in model.md §2.2.</summary>
    internal sealed class ToonShadeBlock
    {
        public List<ShadeStep> steps = new List<ShadeStep>();      // 1–3 steps, from light to dark: the border of steps[0] is the closest to the lit side
        public RampInput ramp;                                     // null = uses steps
        public ScalarInput strength;                               // density of the whole shadow 0–1; null = 1
        public float selfTint;                                     // 0–1, how much the shadow color is multiplied by the base color once more
        public BorderTintBlock border;                             // color band where light meets dark; null = none (the writer has to switch it off itself)
        public BorderMapMode borderMapMode = BorderMapMode.MultiplyInput;
        public ShadowReceiveMode receiveMode = ShadowReceiveMode.BeforeBorder;
        public float environmentStrength;                          // 0–1, how much indirect light pushes the shadow back to the base color
        public float backfaceShadow;                               // 0–1, how much back faces are forced into shadow
        public FlatShadeBlock flat;                                // some areas use a flat shadow instead; null = none
        public SdfShadeBlock sdf;                                  // face SDF; null = none
    }

    /// <summary>ramp(u) is multiplied directly into "base color × light". u = saturate((h × received shadow − range.x) / (range.y − range.x)), dark on the left, bright on the right.</summary>
    internal sealed class RampInput
    {
        public Color[] samples;                                    // 256 linear colors. When it has a value, it is the one that counts (ramps the source has to convert first); null = see map
        public TexInput map;                                       // the source's ramp texture; only for reference when samples has a value
        public float row = 0.5f;                                   // V coordinate in map 0–1
        public Vector2 range = new Vector2(0f, 1f);                // the range of h that u stands for
        public float receiveShadow = 1f;                           // 0–1
    }

    /// <summary>Border color: w = border(h; saturate(min − range), max), S = lerp(S, color of the lit side, w × color), only visible in the part where light meets dark.</summary>
    internal sealed class BorderTintBlock
    {
        public ColorValue color = new ColorValue(1f, 0.1f, 0f);    // linear, each of the three channels is its own blend amount
        public float range = 0.08f;                                // width in h, 0–1
    }

    /// <summary>Flat shadow = saturate((dot(normalize(object space (0, .25, 1)), L) + border) / blur); t = lerp(flat shadow, t, mask).</summary>
    internal sealed class FlatShadeBlock
    {
        public float border = 1f, blur = 1f;
        public ScalarInput mask;                                   // 1 = uses the normal shadow, 0 = uses the flat shadow. Never null
    }

    internal sealed class SdfShadeBlock
    {
        public TexInput map;                                       // role = Data. Never null
        public SdfLayout layout = SdfLayout.RightLeftRG;
        public int channel;                                        // which channel to read when layout = Mirrored, 0–3
        public bool reverse;                                       // swaps left and right when layout = Mirrored
        public float scale = 1f;                                   // Mirrored: multiplier of the texture value (inverted = negative)
        public float offset;                                       // Mirrored: lit where texture value × scale + offset > 1 − cosθ, θ = horizontal angle between the front of the face and the light
        public float softness = 0.01f;                             // Mirrored: half the width of the edge, same unit as the formula above. The border of RightLeftRG uses min and max of steps[0]
        public float vertical;                                     // RightLeftRG: how much the up and down direction of the light counts, 0–1; 0 = only horizontal
    }

    // ── Effects on top ──

    /// <summary>t = border(pow(saturate(N·H), 1/(1 − smoothness)²); min, max, Linear); col = blend(col, color × map × light, t × strength × mask).</summary>
    internal sealed class ToonSpecBlock
    {
        public ColorValue color = ColorValue.White;                // linear
        public TexInput map;                                       // multiplied into the color; null = none
        public float strength = 1f;                                // 0–1
        public ScalarInput mask;                                   // null = everywhere
        public ScalarInput smoothness = ScalarInput.Const(0.9f);   // 0–1, decides the size. 0 = exponent 1
        public float min = 0.5f, max = 0.5f;                       // value after the pow, 0–1; min = max = hard edge
        public BlendKind blend = BlendKind.Add;
        public float normalStrength = 1f;                          // 0 = vertex normal
        public float shadowMask = 1f;                              // 0–1, how much it is hidden in shadow
        public bool fadeWithAlpha = true;
    }

    /// <summary>Hair highlight. Every shader uses another algorithm, so only the look is carried over, always Approx.</summary>
    internal sealed class HairSpecBlock
    {
        public ColorValue color = ColorValue.White;                // linear
        public float strength = 1f;                                // 0 or more
        public TexInput map;                                       // shape texture; null = uses the formula
        public ScalarInput mask;                                   // null = everywhere
        public float exponent = 100f;                              // Kajiya-Kay exponent, the higher the thinner
        public float shift;                                        // offset along the normal, positive = toward the hair roots
    }

    /// <summary>uv = (m × .5 + .5), then map.transform is applied, m = view-space normal xy. Formula in model.md §2.5.</summary>
    internal sealed class MatcapBlock
    {
        public TexInput map;                                       // uv = MatCap. Never null
        public ColorValue color = ColorValue.White;                // linear
        public float strength = 1f;                                // blend amount, includes the alpha of the source color; usually 0–1
        public bool useMapAlpha = true;                            // the texture's alpha is multiplied into the blend amount too
        public ScalarInput mask;                                   // null = everywhere; can be Rgb
        public BlendKind blend = BlendKind.Add;
        public LightOrder order = LightOrder.AfterLighting;
        public float lit = 1f;                                     // 0–1, how much it is multiplied by the light. Always 1 when order = Before
        public float shadowMask;                                   // 0–1, how much it is hidden in shadow
        public float albedoTint;                                   // 0–1, how much the color is also multiplied by the base color
        public float normalStrength = 1f;                          // 0 = vertex normal
        public NormalLayer customNormal;                           // its own normal map; null = uses the material's normal
        public float blurMip;                                      // blur, in mip levels; 0 = sharp
        public MatcapUp up = MatcapUp.Camera;                      // World = does not turn along when the head tilts
        public bool perspective;                                   // true = corrects the edges with the view direction
        public Vector2 uv1Blend;                                   // 0–1, how much UV1 is mixed in (x, y)
        public FaceSide faces = FaceSide.Both;
        public bool fadeWithAlpha = true;                          // fades along when transparent
    }

    /// <summary>r = border(pow(saturate(1 − |N·V| + lift), power); min, max, curve); col = blend(col, color × map, r × strength × mask).</summary>
    internal sealed class RimBlock
    {
        public ColorValue color = ColorValue.White;                // linear
        public TexInput map;                                       // color texture; null = none
        public ScalarInput mask;                                   // null = everywhere
        public float strength = 1f;                                // 0–1, includes the alpha of the source color
        public BlendKind blend = BlendKind.Add;                    // Multiply = RimShade (darkens the edge)
        public LightOrder order = LightOrder.AfterLighting;
        public float power = 1f;                                   // exponent, above 0
        public float lift;                                         // 0–1 (MToon)
        public float min, max = 1f;                                // value after the exponent; 0, 1 = no border (MToon)
        public EdgeCurve curve = EdgeCurve.Linear;
        public float lit = 1f;                                     // 0–1, how much it is multiplied by the light
        public float shadowMask;                                   // 0–1, how much it is hidden in shadow
        public float albedoTint;                                   // 0–1, how much the color is also multiplied by the base color
        public float normalStrength = 1f;                          // 0 = vertex normal
        public FaceSide faces = FaceSide.Both;
        public bool fadeWithAlpha = true;
        public RimDirectionBlock direction;                        // splits it into a lit and a dark side by the light direction; null = no split
    }

    /// <summary>Rim with a direction (lilToon, Poiyomi's LilToon style and NiloToon use the same formula). The values in RimBlock are for the lit side.</summary>
    internal sealed class RimDirectionBlock
    {
        public float strength = 1f;                                // 0–1, influence of the direction
        public float range;                                        // −1–1, range of the lit side
        public float indirectRange;                                // −1–1, range of the side away from the light
        public ColorValue indirectColor = ColorValue.Black;        // color of the side away from the light, linear
        public float indirectStrength = 1f;                        // 0–1
        public float indirectMin = 0.45f, indirectMax = 0.55f;     // border of the side away from the light
    }

    /// <summary>f = pow(saturate(−dot(head view direction, L)·.5 + .5), directivity); h = dot(normalize(−head view direction·viewStrength + L), N)·.5 + .5.</summary>
    internal sealed class BacklightBlock
    {
        public ColorValue color = ColorValue.White;                // linear
        public TexInput map;                                       // null = none
        public float strength = 1f;                                // 0–1, includes the alpha of the source color
        public float min = 0.3f, max = 0.4f;                       // border in h
        public float directivity = 5f;                             // exponent
        public float viewStrength = 1f;                            // 0–1
        public float normalStrength = 1f;
        public float albedoTint;                                   // 0–1
        public bool receiveShadow = true;
        public FaceSide faces = FaceSide.Both;
    }

    /// <summary>c = color × map × lerp(1, base color, albedoTint) × strength × mask × blink × gradient. Linear value, 1 = the white of an unlit surface; HDRP has to set the exposure weight to 0.</summary>
    internal sealed class EmissionBlock
    {
        public ColorValue color = ColorValue.Black;                // linear, can be above 1. An emission that is all black does not go in the list
        public TexInput map;                                       // null = plain color
        public bool useMapAlpha;                                   // the texture's alpha is multiplied in too (lilToon, Poiyomi)
        public float strength = 1f;                                // 0 or more
        public ScalarInput mask;                                   // null = everywhere; can be Rgba (lilToon)
        public BlendKind blend = BlendKind.Add;
        public float albedoTint;                                   // 0–1
        public float fluorescence;                                 // 0–1, how much brighter it gets the darker it is
        public bool fadeWithAlpha;                                 // fades along when transparent: true for lilToon and Fade; false for Standard Transparent
        public BlinkBlock blink;                                   // blinking; null = does not blink
        public TexInput colorOverTime;                             // horizontal 1D texture, U = time × colorOverTimeSpeed; null = the color does not change
        public float colorOverTimeSpeed;                           // rounds per second
        public MaterialGlobalIlluminationFlags gi = MaterialGlobalIlluminationFlags.EmissiveIsBlack;  // whether it affects baked lighting
        public bool off;                                           // only in darkEmission: the source's own switch is off. false = on, but black
    }

    /// <summary>Sine: lerp(min, max, sin(2π·(t·frequency + phase))·.5 + .5). Square: max when the sin is above 0, otherwise min.</summary>
    internal sealed class BlinkBlock
    {
        public BlinkWave wave = BlinkWave.Sine;
        public float min, max = 1f;                                // multiplier
        public float frequency = 0.5f;                             // times per second
        public float phase;                                        // 0–1 rounds
    }

    /// <summary>Color = color × map × lerp(1, base color, albedoTint) × lerp(1, light, lit). Offset = normal × width × mask × vertex color.</summary>
    internal sealed class OutlineBlock
    {
        public float width = 0.001f;                               // Object, World: meters. Screen: share of the screen height. Above 0
        public OutlineSpace space = OutlineSpace.Object;           // Object = scales with the object; World = does not; Screen = same width everywhere on screen
        public ScalarInput mask;                                   // width mask; null = everywhere
        public VertexChannel vertexWidth = VertexChannel.None;     // which channel of the vertex color is multiplied into the width
        public bool vertexNormal;                                  // the vertex color's RGB is the outline direction in tangent space (rgb × 2 − 1)
        public float nearFade;                                     // 0–1, thinner when close: width × lerp(1, saturate(distance / nearFadeDistance), nearFade)
        public float nearFadeDistance = 1f;                        // meters
        public ColorValue color = ColorValue.Black;                // linear
        public TexInput map;                                       // null = none
        public AdjustBlock adjust;                                 // color adjustment of the outline texture; null = none
        public float albedoTint;                                   // 0 = uses a fixed color; 1 = multiplied by the base color
        public float lit = 1f;                                     // 0 = unlit
        public float depthOffset;                                  // pushed back, meters; 0 = not pushed
        public bool hideZeroWidth;                                 // not drawn where the width is 0
        public StencilBlock stencil;                               // the outline's own stencil; null = same as the main surface
        public OutlineHighlightBlock highlight;                    // another color on the lit side; null = none
    }

    /// <summary>k = border(screen-space N·L·.5 + .5; min, max, Linear) × strength; outline color = lerp(outline color, color, k).</summary>
    internal sealed class OutlineHighlightBlock
    {
        public ColorValue color = ColorValue.White;                // linear
        public float strength = 1f;                                // 0–1
        public float min = 0.4f, max = 0.6f;
        public bool multiplyMap;                                   // also multiplied by the outline texture
        public bool receiveShadow;
    }

    /// <summary>Glitter (Voronoi type, lilToon and PotaToon have the same parameters). Others can only be approximated.</summary>
    internal sealed class GlitterBlock
    {
        public ColorValue color = ColorValue.White;                // linear; PotaToon's ×0.5 is handled by its reader and writer
        public TexInput map;                                       // color texture; null = none
        public float strength = 1f;                                // 0 or more, includes the alpha of the source color
        public UvSource uv = UvSource.Uv0;                         // UV for the positions of the glitter
        public Vector2 density = new Vector2(256f, 256f);          // cells per unit of UV
        public float size = 0.4f;                                  // particle size, 0–2 (lilToon stores the square, take the square root)
        public float contrast = 50f;
        public float blinkSpeed = 0.1f;
        public float colorRandomness;                              // 0–1
        public float lit = 1f, shadowMask, albedoTint;             // each 0–1
        public bool fadeWithAlpha = true;
    }

    /// <summary>Gone where the texture value &lt; amount; edgeColor is added within edgeWidth at the edge. Only the texture type is taken, other shapes are in native.</summary>
    internal sealed class DissolveBlock
    {
        public ScalarInput map;                                    // 0–1. Never null
        public float amount;                                       // 0–1, 0 = complete
        public float edgeWidth;                                    // width in texture values 0–1
        public ColorValue edgeColor = ColorValue.Black;            // emission color, linear
    }

    /// <summary>t = saturate((distance − start) / (end − start)) × strength; rgb = lerp(rgb, color, t); alpha × lerp(1, alphaAtEnd, t).</summary>
    internal sealed class DistanceFadeBlock
    {
        public float start = 0.1f, end = 0.01f;                    // meters; start above end = stronger the closer it is
        public float strength = 1f;                                // 0–1; do not create the block for 0
        public ColorValue color = ColorValue.Black;                // linear
        public float alphaAtEnd = 1f;                              // 1 = alpha does not change, 0 = fades out completely
    }

    /// <summary>Screen UV offset = strength × pow(1 − N·V, fresnelPower) × view-space normal xy. Background × color is blended with the surface by alpha.</summary>
    internal sealed class RefractionBlock
    {
        public float strength = 0.1f;                              // screen UV, −1–1
        public float fresnelPower = 0.5f;
        public ColorValue color = ColorValue.White;                // multiplied into the background, linear
        public float blur;                                         // 0–1; 0 = sharp
        public float ior = 1.5f;                                   // index of refraction, only used by HDRP and Filamented
    }

    internal sealed class GemBlock
    {
        public float chromaticAberration;                          // chromatic aberration 0–1
        public float particleLoop = 8f;                            // how often the particles inside repeat
        public ColorValue particleColor = ColorValue.Black;        // linear; black = no particles
    }

    internal sealed class FurBlock
    {
        public float length = 0.01f;                               // meters, object space
        public Vector3 direction = new Vector3(0f, 0f, 1f);        // direction in tangent space, normalized
        public TexInput directionMap;                              // texture with the direction in tangent space; null = none
        public float directionStrength = 1f;
        public ScalarInput lengthMask;                             // null = the same length everywhere
        public ScalarInput mask;                                   // where there is fur; null = everywhere
        public ScalarInput noise;                                  // shape of the fur; null = the target's default
        public float gravity;                                      // 0–1, how much it hangs down (multiplied by the length)
        public float randomize;                                    // 0–1
        public float occlusion;                                    // 0–1, darkens the roots
        public int density = 2;                                    // 1–3, how finely it is subdivided
    }

    internal sealed class UdimDiscardBlock
    {
        public UvSource uv = UvSource.Uv0;                         // only Uv0–Uv3
        public bool perPixel;                                      // false = vertex, true = pixel
        public bool[] hidden = new bool[16];                       // [row × 4 + column], true = hidden
    }

    /// <summary>Additional systems. Only those that "at least two families have"; details between lilToon variants go in NativeBag.familyData.</summary>
    internal sealed class ExtraBlock
    {
        public DepthRimBlock depthRim;                             // rim light of constant width in screen space; null = off
        public bool? lightVolumes;                                 // VRC Light Volumes; null = the source does not have this option
        public bool? ltcgi;                                        // LTCGI; null = the source does not have this option
        public string vrcFallback;                                 // VRCFallback tag; null = not set
        public List<FeatureNote> unsupported = new List<FeatureNote>();  // features that are on but the model does not take. Always list them, never drop them silently
    }

    internal sealed class DepthRimBlock
    {
        public ColorValue color = ColorValue.White;                // linear
        public float strength = 1f;                                // 0 or more
        public float width;                                        // meters; 0 = the source's unit is not a length, use the target's default
    }

    internal sealed class FeatureNote
    {
        public string id;                                          // fixed code, for example "audioLink", "softShadow", "idMask"
        public string property;                                    // name of the property that switches it; null = not controlled by a property
    }

    // ───────────────────────── 4. Original properties ─────────────────────────

    internal enum NativeType { Float, Integer, Vector, Color, Texture }

    /// <summary>One original property. The value is as the material stores it, with no color space conversion.</summary>
    internal sealed class NativeProp
    {
        public string name;
        public NativeType type;
        public bool hdr, gamma;                                    // ShaderPropertyFlags.HDR and Gamma of the source shader. When the flags of the two sides differ, IMaterialAccess.SetNative converts
        public Vector4 value;                                      // Float and Integer are in x
        public Texture texture;                                    // only for Texture; can be null
        public string textureGuid;                                 // used when the texture is gone
        public Vector2 tiling = Vector2.one, offset = Vector2.zero;
        public bool isDefault;                                     // same as the shader's default; the report does not list defaults
    }

    /// <summary>The source's bag of original properties, filled in by the shared part of the conversion with IMaterialAccess.CaptureNative; only familyData is filled in by the family's Read. How to use it is in model.md §2.8.</summary>
    internal sealed class NativeBag
    {
        public string compatKey;                                   // for example "liltoon", "standard.metallic"; null = cannot take the fast path
        public List<NativeProp> props = new List<NativeProp>();    // without leftovers of other shaders: CaptureNative only takes what the current shader declares (everything when the shader is gone)
        public List<string> keywords = new List<string>();         // keywords that are on, m_ValidKeywords plus m_InvalidKeywords (when the shader is gone, all are in the latter)
        public List<string> disabledPasses = new List<string>();   // LightModes that are switched off
        public Dictionary<string, string> overrideTags = new Dictionary<string, string>();
        public int renderQueue = -1;                               // −1 = the shader's
        public object familyData;                                  // the family's own type (for example SSAO, SSRT, PCSS of the lilToon variants); other families must not read it
    }

    // ───────────────────────── 5. Report ─────────────────────────

    /// <summary>Exact = the same math; Approx = there is a formula but the look is only close; Baked = a new texture was made; Dropped = not possible.</summary>
    internal enum Grade { Exact, Approx, Baked, Dropped }

    /// <summary>Field = result of one field; Warning = the user should take note; Requirement = something the scene or the project needs first (for example a Renderer Feature).</summary>
    internal enum ReportKind { Field, Warning, Requirement }

    internal sealed class ReportEntry
    {
        public ReportKind kind = ReportKind.Field;
        public Grade grade = Grade.Exact;                          // only means something with kind = Field
        public ModelField field = ModelField.None;                 // which field; None = not about a single field
        public int index = -1;                                     // index in the list; −1 = not a list
        public string member;                                      // name of the field in the block, use nameof (example: "color"); null = the whole block
        public string property;                                    // the source property when reading, the target property when writing; can be null. Matching the two reports, read and write, by field + index + member gives the rename table for animations
        public FieldConfidence confidence = FieldConfidence.Sure;  // used when reading: fields the generic mapping guessed are not Sure
        public bool isDefault;                                     // used when reading: the value is the same as the source shader's default; what is Dropped and also a default does not have to be listed for the user
        public string code;                                        // fixed code, the UI looks up the translation with it. Do not put a sentence here
        public string[] args = Array.Empty<string>();              // arguments of the code
    }

    // ───────────────────────── 6. What targets can do ─────────────────────────

    /// <summary>Rows of the coverage table (model.md §3), also the codes for TargetCaps and the report.</summary>
    internal enum ModelField
    {
        None,
        MainUvTiling, MainUvMotion, TexOwnTiling, TexUvSet,
        SurfaceCutout, SurfaceTransparent, SurfacePremultipliedTexture, SurfaceAdditive, SurfaceMultiply, SurfaceCull, SurfaceFlipBackNormal,
        SurfaceStencil, SurfaceQueue, SurfaceDither, SurfaceBackFace,
        BaseMap, BaseColor, BaseVertexColor, BaseAdjust,
        AlphaMask, AlphaFresnel,
        Layers, LayerBlend, LayerUnlit, LayerDecal, LayerFlipbook,
        NormalMap, NormalSecond, DetailAlbedo, Height, Occlusion,
        PbrMetallic, PbrSmoothness, PbrSpecularWorkflow, PbrReflectance, PbrHighlight, PbrEnvironment, PbrFadeSplit, PbrClearCoat, PbrAnisotropy, PbrSheen, PbrSubsurface, PbrCubemap, BlinnPhong,
        LightingUnlit, LightingFlat, LightingLambert, LightingMinMax, LightingMonochrome, LightingDirection, LightingReceiveShadow,
        ShadeStep1, ShadeStep2, ShadeStep3, ShadeColorAlbedo, ShadeColorMap, ShadeStrengthMask, ShadeBorderTint, ShadeBorderMap, ShadeRamp, ShadeSdf,
        ToonSpec, HairSpec,
        Matcap, MatcapBlend, MatcapBefore, MatcapAfter, MatcapUnlit, MatcapMask, MatcapCustomNormal,
        Rim, RimEdge, RimUnlit, RimMask, RimDirection, RimShade,
        Backlight,
        Emission, EmissionMask, EmissionOwnUv, EmissionBlink,
        Outline, OutlineMask, OutlineMap, OutlineAlbedoTint, OutlineUnlit, OutlineScreen, OutlineVertexColor, OutlineDepthOffset,
        Glitter, Dissolve, DistanceFade, Refraction, Gem, Fur, Udim, DepthRim, VrcFallback
    }

    /// <summary>Exact = the same; Approx = only looks similar; Bake = a texture has to be baked; None = not possible. E, A, B in model.md §3.</summary>
    internal enum WriteCap { None, Exact, Approx, Bake }

    [Flags] internal enum PipelineMask { None = 0, BuiltIn = 1, Urp = 2, Hdrp = 4 }

    /// <summary>What a target can do. What the writer really did is in ReportEntry; this is for the preview before converting and for planning bakes. The supported pipelines are in VariantInfo.</summary>
    internal sealed class TargetCaps
    {
        public int layers, matcaps, rims, emissions, shadeSteps;   // how many entries each list can have at most. The writer has to merge, bake or drop what is above that
        public Dictionary<ModelField, WriteCap> fields = new Dictionary<ModelField, WriteCap>();  // not listed = None
        public WriteCap this[ModelField f] => fields.TryGetValue(f, out var c) ? c : WriteCap.None;
        public bool Can(ModelField f) => this[f] != WriteCap.None;
    }

    // ───────────────────────── 7. Bake requests ─────────────────────────

    /// <summary>One texture a writer wants. The content is BakeJob; this only adds "where it goes, what that slot can do, how to write it once it is there".</summary>
    internal sealed class BakeRequest
    {
        public BakeJob job;                                        // never null. Make it with the methods of BakeJobs, do not put Steps together yourself
        public TargetSlot slot = new TargetSlot();
        public string targetProperty;                              // which property it goes into
        public BakeKinds kind;                                     // which kind of texture (the switches on the settings page). Ask WriteOptions.CanBake(kind) first, only then it can go in the list
        public ModelField field = ModelField.None;                 // for which field (for the report)
        public int index = -1;                                     // index in the list; −1 = not a list
        public Action<IMaterialAccess, BakeHandle> apply;          // writes the properties once the result is there (for the four results see BakeHandle; HdrScale has to be multiplied back into the color or strength); null = only assigns the texture, and when the result is a constant the conversion uses a 4×4 solid color texture instead
    }

    /// <summary>Model → jobs of q12. All writers share this one, so converting UVs and channels is written only once. This is where the types of both sides meet; the other methods are in BakeJobs.Recipes.cs.</summary>
    internal static partial class BakeJobs
    {
        /// <summary>UvTransform → 2×3 matrix, same formula as model.md §2.3. Scroll and rotation speed cannot be baked and are not included.</summary>
        public static Matrix4x4 Matrix(UvTransform t)
        {
            var st = UvMath.St(new Vector4(t.tiling.x, t.tiling.y, t.offset.x, t.offset.y));
            if (t.rotation == 0f) return st;
            var turn = UvMath.RotateAt(t.rotation * Mathf.Deg2Rad, t.pivot);
            return t.order == UvOrder.TileThenRotate ? Then(st, turn) : Then(turn, st);
        }

        /// <summary>Does first, then second.</summary>
        public static Matrix4x4 Then(Matrix4x4 first, Matrix4x4 second) => UvMath.Make(
            second.m00 * first.m00 + second.m01 * first.m10, second.m00 * first.m01 + second.m01 * first.m11, second.m00 * first.m02 + second.m01 * first.m12 + second.m02,
            second.m10 * first.m00 + second.m11 * first.m10, second.m10 * first.m01 + second.m11 * first.m11, second.m10 * first.m02 + second.m11 * first.m12 + second.m12);

        /// <summary>Original uv0 → the coordinate this texture is sampled at.</summary>
        public static Matrix4x4 UvMatrix(TexInput tex, UvTransform mainUv) =>
            tex.uvBase == UvBase.Main ? Then(Matrix(mainUv), Matrix(tex.transform)) : Matrix(tex.transform);

        /// <summary>When tex is null, returns a TexIn with nothing but the fallback.</summary>
        public static TexIn Tex(TexInput tex, UvTransform mainUv, Color fallback, bool clip = false) =>
            tex == null ? new TexIn { Fallback = fallback } : new TexIn { Tex = tex.texture, Uv = UvMatrix(tex, mainUv), Clip = clip, Fallback = fallback, WrapU = tex.wrapU, WrapV = tex.wrapV, Filter = tex.filter, Slice = tex.slice, NormalAG = tex.normalAG };

        /// <summary>ScalarInput → one output channel. Returns null when one step cannot do it and it has to be baked in two (q12 B08): not Weighted, times has a texture, or it is clamped at 1 before times is multiplied in.</summary>
        public static ChannelJob Channel(ScalarInput v, UvTransform mainUv)
        {
            if (v == null) return new ChannelJob { Weights = Vector4.zero, Const = 1f };
            if (v.IsConstant) return new ChannelJob { Weights = Vector4.zero, Const = v.Constant };
            if (v.tex == null || v.mode != MaskMode.Weighted || (v.times != null && !v.times.IsConstant)) return null;
            float k = v.times == null ? 1f : v.times.Constant, top = v.offset;
            for (int i = 0; i < 4; i++) top += Mathf.Max(0f, v.weights[i] * v.scale);
            if (v.clamp01 && k < 1f && top > 1f) return null;
            return new ChannelJob { Src = Tex(v.tex, mainUv, Color.white), Weights = v.weights, Scale = v.scale, Offset = v.offset, Scale2 = k };
        }
    }
}
