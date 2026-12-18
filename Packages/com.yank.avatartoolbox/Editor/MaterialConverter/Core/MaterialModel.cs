using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;   // BakeTypes.cs

namespace YanK.MaterialConverter
{
    // ───────────────────────── 1. 列舉 ─────────────────────────

    /// <summary>貼圖用哪一組 UV。Other = 來源有、模型不收的（Panosphere、Polar、Rim…），原始值在 native。</summary>
    internal enum UvSource { Uv0, Uv1, Uv2, Uv3, MatCap, Screen, World, Object, Other }

    /// <summary>Raw = 直接用原始 UV。Main = 先套 MaterialModel.mainUv，再套這張圖自己的變換。</summary>
    internal enum UvBase { Raw, Main }

    /// <summary>旋轉和 ST 誰先做。公式在規格 2.3。</summary>
    internal enum UvOrder { TileThenRotate, RotateThenTile }

    /// <summary>取樣後的值是什麼。Color = 顏色（sRGB 匯入）；Data = 數值（關 sRGB）；Normal = 切線空間法線（Unity 慣例）。</summary>
    internal enum TexRole { Color, Data, Normal }

    /// <summary>遮罩怎麼變成強度。Weighted = dot(rgba, weights)；Rgb = 三個通道各自當強度；Rgba = RGB 乘顏色、A 乘強度。</summary>
    internal enum MaskMode { Weighted, Rgb, Rgba }

    /// <summary>混合方式。公式在規格 2.5。</summary>
    internal enum BlendKind { Normal, Add, Screen, Multiply, Overlay, Darken, Lighten, Subtract }

    /// <summary>效果混進去的時機。Before = 混進底色，之後會再乘光和陰影；After = 疊在打光後的顏色上。</summary>
    internal enum LightOrder { BeforeLighting, AfterLighting }

    /// <summary>在哪一面看得到。</summary>
    internal enum FaceSide { Both, Front, Back }

    /// <summary>邊界曲線。硬邊用 min = max 表示，不另外設一種。</summary>
    internal enum EdgeCurve { Linear, Smoothstep }

    /// <summary>表面混合。沒有 Standard 的 Fade／Transparent 之分，差別記在各效果的 fadeWithAlpha（規格 2.4）。</summary>
    internal enum SurfaceMode { Opaque, Cutout, Transparent, PremultipliedTexture, Additive, SoftAdditive, Multiply, Multiply2x, Custom }

    /// <summary>光照方式。Unlit = 不受光；Flat = 乘光但沒有明暗面；Lambert = saturate(N·L)；Toon = 看 shade。</summary>
    internal enum LightingModel { Unlit, Flat, Lambert, Toon }

    /// <summary>陰影色從哪裡來。公式在規格 2.2。</summary>
    internal enum ShadeSource { Albedo, AlbedoTimesMap, Map, Lut }

    /// <summary>接收的陰影套在哪裡。BeforeBorder = 乘在明暗值；AfterBorder = 乘在邊界算完的結果；DarkenLight = 只讓光變暗。</summary>
    internal enum ShadowReceiveMode { BeforeBorder, AfterBorder, DarkenLight }

    /// <summary>邊界圖怎麼作用。MultiplyInput = 乘在明暗值；MultiplyResult = 乘在邊界結果；AddToNdotL = 加在 N·L。</summary>
    internal enum BorderMapMode { MultiplyInput, MultiplyResult, AddToNdotL }

    /// <summary>臉部 SDF 圖的格式。RightLeftRG = lilToon 式（R 光在右、G 光在左、B 混回一般陰影、A 強度）；Mirrored = 單通道，另一側左右翻轉。</summary>
    internal enum SdfLayout { RightLeftRG, Mirrored }

    /// <summary>細節貼圖乘法的倍率。公式在規格 2.5。</summary>
    internal enum DetailMode { X2Srgb, X2Linear, HdrpOverlay, Multiply, Add, AlphaBlend, Overlay, Screen }

    internal enum PbrWorkflow { Metallic, Specular }

    internal enum AlphaCombine { Replace, Multiply, Add, Subtract }

    /// <summary>調色步驟。每一種的公式在規格 2.5。</summary>
    internal enum ColorOpKind { Gamma, HueHsv, HueGrayAxis, HueOklab, SaturationHsv, SaturationLuma, Brightness, Contrast, GradientMap }

    internal enum MatcapUp { Camera, World }

    internal enum OutlineSpace { Object, World, Screen }

    internal enum VertexChannel { None, R, G, B, A }

    internal enum LayerSide { Both, LeftOnly, RightOnly }

    /// <summary>Copy = 左右對稱複製；FlipCopy = 左半邊的圖再左右翻；FlipMirrored = 鏡像 UV 的那側翻轉。可以同時成立。</summary>
    [Flags] internal enum LayerMirror { None = 0, Copy = 1, FlipCopy = 2, FlipMirrored = 4 }

    internal enum BlinkWave { Sine, Square }

    /// <summary>來源材質為什麼顯示不正常（q11 §1.4，照這個順序判斷）。None = 正常。CompileError 的 shader 名稱是正常的，要用 ShaderUtil.ShaderHasError 才查得到。</summary>
    internal enum BrokenKind { None, ShaderMissing, CompileError, WrongPipeline, NotSupported, VariantBroken }

    /// <summary>欄位對應的把握。Sure = 家族讀取器或高分；Likely = 帶問號；Ask = 要使用者確認；User = 使用者指定的。</summary>
    internal enum FieldConfidence { Sure, Likely, Ask, User }

    // ───────────────────────── 2. 基本值 ─────────────────────────

    /// <summary>顏色。一律是 shader 內看到的線性 RGB，可以大於 1。沒有 alpha：alpha 不是不透明度就是強度，各自有欄位。</summary>
    internal struct ColorValue : IEquatable<ColorValue>
    {
        public float r, g, b;   // 線性，0 以上，沒有上限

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

    /// <summary>一次 UV 變換。順序和公式在規格 2.3。</summary>
    internal sealed class UvTransform
    {
        public Vector2 tiling = Vector2.one;             // 倍率
        public Vector2 offset = Vector2.zero;            // 位移（UV）
        public Vector2 scroll = Vector2.zero;            // 捲動，每秒 UV
        public float rotation;                           // 角度（度），正 = x' = x·cos − y·sin
        public float rotationSpeed;                      // 度／秒
        public Vector2 pivot = new Vector2(0.5f, 0.5f);  // 旋轉中心，單位是「做旋轉那一步」的 UV
        public UvOrder order = UvOrder.TileThenRotate;   // ST 和旋轉的先後

        public bool IsIdentity => tiling == Vector2.one && offset == Vector2.zero && !HasMotion && rotation == 0f;
        public bool HasMotion => scroll != Vector2.zero || rotationSpeed != 0f;
        public UvTransform Clone() => (UvTransform)MemberwiseClone();
    }

    /// <summary>一個貼圖輸入。變數本身是 null = 來源沒有指定貼圖（不要放一張白圖代替）。</summary>
    internal sealed class TexInput
    {
        public Texture texture;                              // 貼圖。null 只會在 missingGuid 有值時出現（檔案遺失）
        public string missingGuid;                           // 貼圖檔不見時原本的 GUID；null = 沒有遺失
        public string sourceProperty;                        // 來自哪個屬性，給報告和動畫改寫用；null = 合成出來的
        public TexRole role = TexRole.Color;                 // 取樣後的值怎麼看
        public UvSource uv = UvSource.Uv0;                   // 哪一組 UV
        public UvBase uvBase = UvBase.Raw;                   // 先不先套 mainUv
        public UvTransform transform = new UvTransform();    // 這張圖自己的變換；來源 shader 沒用到它的 ST 時要留 identity
        public TextureWrapMode wrapU = TextureWrapMode.Repeat;  // shader 實際用的 sampler，不一定是這張圖自己的設定
        public TextureWrapMode wrapV = TextureWrapMode.Repeat;
        public FilterMode filter = FilterMode.Bilinear;
        public int slice = -1;                               // texture 是貼圖陣列時的第幾張；−1 = 一般貼圖

        public bool IsMissing => texture == null && !string.IsNullOrEmpty(missingGuid);
        public TexInput Clone() { var c = (TexInput)MemberwiseClone(); c.transform = transform.Clone(); return c; }
    }

    /// <summary>一個數值輸入：v = c × scale + offset，clamp01 時再夾在 0–1；c = 遮罩值，沒有貼圖時 c = 1。times 不是 null 就再乘上它。</summary>
    internal sealed class ScalarInput
    {
        public TexInput tex;                                 // null = 常數（這時值 = scale + offset）
        public MaskMode mode = MaskMode.Weighted;            // 怎麼從 RGBA 取值
        public Vector4 weights = new Vector4(1, 0, 0, 0);    // mode = Weighted 才用；單一通道 = 該格 1、其他 0
        public float scale = 1f;                             // 倍率；反相 = scale 負、offset 補回來
        public float offset;                                 // 位移
        public bool clamp01 = true;                          // 只有 AddToNdotL 的邊界圖會用 false
        public ScalarInput times;                            // 再乘上的第二個輸入；null = 沒有
        public string sourceProperty;                        // 倍率來自哪個屬性（例：_Smoothness），給動畫改名用；null = 沒有

        public static ScalarInput Const(float v) => new ScalarInput { scale = v };
        public static ScalarInput From(TexInput t, int channel, float scale = 1f, float offset = 0f)
        { var w = Vector4.zero; w[channel] = 1f; return new ScalarInput { tex = t, weights = w, scale = scale, offset = offset }; }

        public bool IsConstant => tex == null && (times == null || times.IsConstant);
        /// <summary>貼圖那一項用平均值 1 算出來的常數。IsConstant 時就是真正的值。</summary>
        public float Constant { get { float v = scale + offset; if (clamp01) v = Mathf.Clamp01(v); return times == null ? v : v * times.Constant; } }
        /// <summary>剛好只讀一個通道時回傳 0–3，否則 −1（要烘）。</summary>
        public int SingleChannel { get {
            if (mode != MaskMode.Weighted) return -1;
            int found = -1;
            for (int i = 0; i < 4; i++) { if (weights[i] == 0f) continue; if (weights[i] != 1f || found >= 0) return -1; found = i; }
            return found; } }
    }

    // ───────────────────────── 3. 模型 ─────────────────────────

    /// <summary>一個材質的全部內容。可為 null 的區塊：null = 來源沒有開這個功能。清單是空的 = 沒有。
    /// 這些型別故意不加 [Serializable]：Unity 重載時會把 null 區塊變成預設值，等於把關掉的功能打開。</summary>
    internal sealed class MaterialModel
    {
        public SourceInfo source = new SourceInfo();              // 從哪裡來。不會是 null
        public UvTransform mainUv = new UvTransform();            // 主 UV（主貼圖的 ST、捲動、旋轉）。不會是 null
        public ScalarInput uvMotionMask;                          // 乘在 mainUv 的時間上（MToon）；null = 沒有
        public bool shiftBackfaceUv;                              // 背面的 uv0.x 加 1；預設 false
        public SurfaceBlock surface = new SurfaceBlock();         // 混合、深度、剔除。不會是 null
        public BaseBlock baseColor = new BaseBlock();             // 主色。不會是 null
        public LightingBlock lighting = new LightingBlock();      // 光照。不會是 null
        public AlphaBlock alpha;                                  // 主貼圖以外的 alpha 來源；null = 只有主色 alpha
        public List<LayerBlock> layers = new List<LayerBlock>();  // 疊在主色上的圖，照混合順序排
        public NormalBlock normal;                                // 法線；null = 用頂點法線
        public DetailBlock detail;                                // 細節顏色（細節法線放 normal.second）；null = 沒開
        public HeightBlock height;                                // 視差；null = 沒開
        public ScalarInput occlusion;                             // AO：只壓暗間接光，1 = 不暗。推陰影邊界的圖放 ShadeStep.borderMap；null = 沒有
        public PbrBlock pbr;                                      // 金屬、光滑、反射；null = 來源沒有 PBR（不要填成 metallic 0、smoothness 0）
        public BlinnPhongBlock blinnPhong;                        // Legacy、URP Simple Lit 的高光；null = 沒有。和 pbr 不會同時存在
        public ToonShadeBlock shade;                              // 卡通陰影；lighting.model = Toon 時一定有，其他時候是 null
        public ToonSpecBlock toonSpec;                            // 卡通高光；null = 沒開
        public HairSpecBlock hairSpec;                            // 頭髮高光（天使環）；null = 沒開
        public List<MatcapBlock> matcaps = new List<MatcapBlock>();      // 照混合順序排
        public List<RimBlock> rims = new List<RimBlock>();               // 邊緣光；RimShade = blend 是 Multiply 的 rim
        public BacklightBlock backlight;                          // 逆光；null = 沒開
        public List<EmissionBlock> emissions = new List<EmissionBlock>(); // 發光，照順序
        public OutlineBlock outline;                              // 描邊；null = 沒有描邊（writer 一定要主動關掉）
        public GlitterBlock glitter;                              // 亮片；null = 沒開
        public DissolveBlock dissolve;                            // 溶解；null = 沒開
        public DistanceFadeBlock distanceFade;                    // 依距離變色或淡出；null = 沒開
        public RefractionBlock refraction;                        // 折射；null = 沒開
        public GemBlock gem;                                      // 寶石；null = 不是寶石。有值時 refraction 也會有
        public FurBlock fur;                                      // 毛；null = 沒有
        public UdimDiscardBlock udim;                             // UV 格子隱藏；null = 沒開
        public ExtraBlock extra = new ExtraBlock();               // 附加系統。不會是 null
        public NativeBag native;                                  // 來源的原始屬性。讀檔成功就一定有
    }

    /// <summary>來源資訊，由流程的共用部分填（isFace、gammaProject 以外家族不用管）。writer 不可以因為來源是誰而改變寫法，這裡只給報告、快速路徑和介面用。</summary>
    internal sealed class SourceInfo
    {
        public string materialName;           // 材質名稱
        public string shaderName;             // shader 名稱；鎖定材質填原本的名稱；shader 遺失又沒有人認得時是 null
        public string shaderGuid;             // shader 的 GUID。一律從原本的資產拿：複製出來的材質，遺失的 GUID 會不見
        public long shaderFileId;             // 內建 shader 共用同一個 GUID，靠它區分；也是對應檔 key 的一半
        public string familyId;               // ShaderFamily.Id；null = 未知 shader，只跑了通用對應
        public string variant;                // 家族自己定的變體代號；null = 沒有分
        public float confidence = 1f;         // 認出家族的信心 0–1：1 = 確定；0.6 以上 = 整份報告標「推測」；低於 0.6 = 要使用者選
        public string evidence;               // 靠什麼認出來的代號（guid、lockedTag、user、fingerprint…），報告用；null = 沒有記
        public string parentMaterialGuid;     // 材質變體的父層；null = 不是變體
        public BrokenKind broken;             // 為什麼壞掉；None = 正常。ShaderMissing 時值來自 m_SavedProperties，沒存過的值用讀取器給的預設
        public bool locked;                   // 最佳化鎖定過（Poiyomi）
        public bool gammaProject;             // 來源專案是 Gamma：結果只能是 Approx
        public bool isFace;                   // 來源明確標成臉（NiloToon、PotaToon）；預設 false，不要用名稱猜
        public List<string> animatedProperties = new List<string>();  // 有動畫標記或被動畫控制的屬性名稱；烘進貼圖前要警告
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
        public SurfaceMode mode = SurfaceMode.Opaque;              // 以實際 render state 判斷，不看 Inspector 的選單值
        public BlendMode srcColor = BlendMode.One, dstColor = BlendMode.Zero;   // 只有 mode = Custom 時 writer 要照抄；其他模式只供核對
        public BlendMode srcAlpha = BlendMode.One, dstAlpha = BlendMode.Zero;
        public BlendOp colorOp = BlendOp.Add, alphaOp = BlendOp.Add;
        public float? cutoff;                                      // clip(alpha − cutoff)；0–1；null = 不裁切。透明也可以有值
        public float? shadowCutoff;                                // 陰影、深度 pass 的門檻；null = 和 cutoff 相同
        public bool alphaToMask;                                   // Alpha to Coverage；預設 false
        public bool dither;                                        // 用抖動代替裁切或半透明；預設 false
        public CullMode cull = CullMode.Back;                      // Off = 雙面
        public bool flipBackNormal = true;                         // 背面法線翻轉。URP 內建 shader 是 false
        public bool? zWrite = true;                                // 寫深度；null = 照目標自己在這個模式的標準（使用者不帶過去）。讀取器一定填 true 或 false
        public CompareFunction zTest = CompareFunction.LessEqual;
        public bool depthPrepass;                                  // 先畫一次深度（兩次透明、EarlyZ、HDRP prepass）
        public int queueOffset;                                    // renderQueue − 這個家族這個模式的標準 queue（規格 2.4）；預設 0
        public float offsetFactor, offsetUnits;                    // Offset；預設 0
        public ColorWriteMask colorMask = ColorWriteMask.All;      // 0 = 只寫深度或 stencil，不畫顏色
        public StencilBlock stencil;                               // null = 沒有用 stencil
        public bool fog = true;                                    // 吃霧
        public bool castShadow = true;                             // 投射陰影（材質上的 pass 開關）
        public bool instancing;                                    // Material.enableInstancing
        public bool doubleSidedGI;                                 // Material.doubleSidedGI
        public BackFaceBlock backFace;                             // 背面換色；null = 背面和正面一樣
    }

    /// <summary>col = lerp(col, color, strength)，只在背面。</summary>
    internal sealed class BackFaceBlock
    {
        public ColorValue color = ColorValue.White;                // 線性
        public float strength = 1f;                                // 0–1，來源顏色的 alpha
        public LightOrder order = LightOrder.BeforeLighting;       // lilToon 是 After，Poiyomi、NiloToon 是 Before
    }

    /// <summary>主色：rgb = 調色(map.rgb) × 頂點色 × color；a = map.a × 頂點色 a × opacity。</summary>
    internal sealed class BaseBlock
    {
        public TexInput map;                                       // 主貼圖；uvBase = Main、transform = identity。null = 純色
        public ColorValue color = ColorValue.White;                // 線性
        public float opacity = 1f;                                 // 0–1，來源主色的 alpha
        public bool ignoreMapAlpha;                                // true = 不透明度只看 opacity（例：光滑度放在主貼圖 A）
        public float vertexColor;                                  // 頂點色混入量 0–1；0 = 不用
        public float vertexAlpha;                                  // 頂點 alpha 混入量 0–1；0 = 不用
        public bool vertexColorIsSrgb;                             // true = shader 會先把頂點色轉線性；預設 false = 直接乘
        public AdjustBlock adjust;                                 // 調色；null = 沒有
    }

    /// <summary>調色：照 ops 的順序一步一步做，最後 lerp(原色, 結果, mask)。順序不同結果就不同，所以存清單。</summary>
    internal sealed class AdjustBlock
    {
        public List<ColorOp> ops = new List<ColorOp>();            // 不可以放「沒有作用」的步驟
        public ScalarInput mask;                                   // 整串的遮罩；null = 全部

        /// <summary>剛好能寫成 lilToon 的 HSVG（gamma → 色相 → 飽和 → 明度，沒有各自的遮罩）時取出四個值。</summary>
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
        public float amount = 1f;                                  // 色相：度（0 = 不變）；其他：倍率或次方（1 = 不變）；GradientMap：混合量 0–1
        public TexInput gradient;                                  // 只給 GradientMap：橫向一維圖，R、G、B 各自查
        public ScalarInput mask;                                   // 這一步自己的遮罩；null = 全部
    }

    /// <summary>a = combine(a, mask)；再 a = saturate(a × scale + offset)；再乘 fresnel。</summary>
    internal sealed class AlphaBlock
    {
        public ScalarInput mask;                                   // null = 沒有遮罩，只有下面的 scale、offset、fresnel
        public AlphaCombine combine = AlphaCombine.Multiply;       // Replace 時主貼圖 alpha 和 opacity 都不算
        public float scale = 1f, offset;                           // 最後的線性調整（HDRP remap、Poiyomi AlphaMod、Uber AlphaStrength）
        public FresnelAlphaBlock fresnel;                          // 依視角改 alpha；null = 沒有
    }

    /// <summary>h = saturate(1 − smoothstep(min(sharpness, width), width, N·V))；f = |lerp(1, h, strength)|，invert 時 1 − f。</summary>
    internal sealed class FresnelAlphaBlock
    {
        public float strength = 1f;                                // 強度
        public float sharpness;                                    // smoothstep 下端，N·V
        public float width = 0.5f;                                 // smoothstep 上端，N·V
        public bool invert;
    }

    /// <summary>圖層：a = map.a × strength × mask；col = blend(col, map.rgb × color, a)。lit &lt; 1 時打光前混 a·lit、打光後再混 a·(1−lit)。</summary>
    internal sealed class LayerBlock
    {
        public TexInput map;                                       // null = 純色
        public ColorValue color = ColorValue.White;                // 線性
        public float strength = 1f;                                // 0–1，含來源顏色的 alpha
        public ScalarInput mask;                                   // null = 全部
        public BlendKind blend = BlendKind.Normal;
        public AlphaCombine? alphaCombine;                         // 圖層 alpha 怎麼改材質 alpha；null = 不改。有值時圖層 rgb 改成整片混入（規格 2.5）
        public float lit = 1f;                                     // 1 = 受光；0 = 不受光
        public bool clipToRect;                                    // 貼花：變換後的 UV 超出 0–1 就透明
        public FaceSide faces = FaceSide.Both;
        public LayerSide side = LayerSide.Both;                    // 左右限定（用切線方向判斷，鏡像 UV 才有意義）
        public LayerMirror mirror = LayerMirror.None;
        public AdjustBlock adjust;                                 // 圖層自己的調色；null = 沒有
        public FlipbookBlock flipbook;                             // 翻頁動畫；null = 沒有
    }

    internal sealed class FlipbookBlock
    {
        public int columns = 1, rows = 1, frames = 1;              // 格數、總格數
        public float fps = 30f;                                    // 0 = 停在最後一格
        public Vector2 frameScale = Vector2.one;                   // 每格實際使用的比例 0–1
    }

    internal sealed class NormalLayer
    {
        public TexInput map;                                       // role = Normal。不會是 null
        public float scale = 1f;                                   // 強度，可以是負的
        public ScalarInput mask;                                   // null = 全部。作用方式：first 一律乘在 scale；second 看 NormalBlock.secondMaskLerp
    }

    internal sealed class NormalBlock
    {
        public NormalLayer first;                                  // 主法線；null = 只有第二張
        public NormalLayer second;                                 // 第二張或細節法線；null = 沒有
        public NormalBlend secondBlend = NormalBlend.Whiteout;     // 兩張怎麼合：Whiteout = xy 相加 z 相乘（Built-in、lilToon、Poiyomi）；Rnm = URP、HDRP。列舉用 q12 的，FirstOnly 不會出現
        public bool secondMaskLerp;                                // second.mask 怎麼用：false = 乘在強度（lilToon）；true = 合完再 lerp 回第一張（Standard、URP、HDRP）
        public bool srpScale;                                      // 強度怎麼套：false = 先縮放 xy 再算 z（Built-in、lilToon）；true = 先算 z 再縮放（URP、HDRP）。這三格只影響烘焙
    }

    /// <summary>細節顏色，打光前乘在底色上。法線在 normal.second。</summary>
    internal sealed class DetailBlock
    {
        public TexInput albedo;                                    // 不會是 null。HdrpOverlay 只用 R（線性）
        public DetailMode mode = DetailMode.X2Srgb;
        public float strength = 1f;                                // X2Linear、HdrpOverlay 是 0–2；其他 0–1
        public ScalarInput mask;                                   // null = 全部
    }

    /// <summary>視差：位移 = (h − center) × amplitude × 視線 xy／z。單位是 UV（已經套完 tiling）。</summary>
    internal sealed class HeightBlock
    {
        public ScalarInput map;                                    // 高度 0–1。不會是 null
        public float amplitude = 0.02f;                            // UV 單位。HDRP 公分換算見規格 2.1
        public float center = 0.5f;                                // 哪個高度算表面：Standard 0.5、HDRP POM 1
        public bool steepParallax;                                 // true = 逐步追蹤（POM）；false = 只偏移一次
    }

    internal sealed class PbrBlock
    {
        public PbrWorkflow workflow = PbrWorkflow.Metallic;
        public ScalarInput metallic = ScalarInput.Const(0f);       // 0–1，線性。Specular 流程不用
        public ScalarInput smoothness = ScalarInput.Const(0.5f);   // 0–1，perceptual smoothness = 1 − perceptual roughness
        public ColorValue specular = ColorValue.Gray(0.04f);       // Specular 流程的 F0 顏色，線性。Metallic 流程不用
        public TexInput specularMap;                               // F0 貼圖，rgb 和 specular 相乘；null = 沒有
        public float reflectance = 0.04f;                          // 非金屬的 F0（線性）0–1。Metallic 流程用
        public float highlight = 1f;                               // 直射高光強度；0 = 關
        public float environment = 1f;                             // 環境反射強度；0 = 關
        public ColorValue tint = ColorValue.White;                 // 乘在高光和反射上的顏色
        public TexInput tintMap;                                   // 同上的貼圖；null = 沒有
        public BlendKind blend = BlendKind.Add;                    // 反射怎麼疊上去；PBR 家族一定是 Add
        public float normalStrength = 1f;                          // 反射用的法線：0 = 頂點法線、1 = 法線貼圖
        public bool fadeWithAlpha = true;                          // 透明時高光和反射跟著淡。Standard Fade = true、Transparent = false
        public bool specularAA;                                    // 幾何高光抗鋸齒
        public float anisotropy;                                   // −1–1；0 = 等向
        public ColorValue? sheen;                                  // 布料的邊緣色，線性；null = 不是布料
        public ClearCoatBlock clearCoat;                           // null = 沒開
        public SubsurfaceBlock subsurface;                         // 次表面、透光；null = 沒開
        public CubemapBlock cubemap;                               // 自訂反射圖；null = 用場景的反射探針
    }

    internal sealed class ClearCoatBlock
    {
        public ScalarInput strength = ScalarInput.Const(1f);       // 0–1
        public ScalarInput smoothness = ScalarInput.Const(1f);     // 0–1，perceptual
    }

    internal sealed class SubsurfaceBlock
    {
        public ColorValue color = ColorValue.White;                // 透出來的顏色，線性
        public ScalarInput strength = ScalarInput.Const(1f);       // 0–1
        public ScalarInput thickness;                              // 0–1，1 = 厚、不透光；null = 沒有厚度圖
    }

    internal sealed class CubemapBlock
    {
        public Texture cubemap;                                    // 不會是 null
        public ColorValue color = ColorValue.White;                // 線性
        public bool overrideProbe;                                 // true = 永遠用這張；false = 場景沒有探針才用
        public float lit;                                          // 0–1，乘上光
    }

    /// <summary>高光 = pow(N·H, exponent) × color × gloss × 光，不乘 N·L。</summary>
    internal sealed class BlinnPhongBlock
    {
        public ColorValue color = ColorValue.Gray(0.5f);           // 線性
        public float exponent = 10f;                               // 次方，2 以上
        public ScalarInput gloss = ScalarInput.Const(1f);          // 0–1
    }

    internal sealed class LightingBlock
    {
        public LightingModel model = LightingModel.Lambert;
        public float unlit;                                        // 0–1，往「不受光」混的量。model = Unlit 時固定 1
        public float? min;                                         // 光的下限（線性亮度）；null = 沒有下限
        public float? max;                                         // 光的上限；null = 沒有上限
        public float monochrome;                                   // 0–1，光色變灰階的量
        public float indirectFlatten;                              // 0 = 環境光看法線；1 = 全部用平均值
        public float receiveShadow = 1f;                           // 0–1。model = Toon 時不看這裡，看 ShadeStep.receiveShadow
        public float vertexLights = 1f;                            // 0–1，頂點光強度
        public bool additiveMax;                                   // 附加光取最大值、不累加（lilToon、Poiyomi）；預設 false
        public LightDirectionBlock direction;                      // 改變光方向；null = 照場景的光
    }

    internal sealed class LightDirectionBlock
    {
        public Vector3 direction = Vector3.up;                     // 往光的方向
        public bool objectSpace;                                   // false = 世界空間
        public bool replace = true;                                // true = 取代；false = 加到場景光的方向上（長度 = 影響力，lilToon）
    }

    // ── 卡通陰影 ──

    /// <summary>一道陰影邊界。t = 邊界(明暗值 h；min, max, curve)，1 = 亮；h = 半 Lambert = N·L/2 + 1/2。</summary>
    internal sealed class ShadeStep
    {
        public float min = 0.45f, max = 0.55f;                     // h 的範圍，min ≤ max；可以小於 0 或大於 1，不要夾；min = max = 硬邊
        public EdgeCurve curve = EdgeCurve.Linear;
        public ShadeSource source = ShadeSource.Albedo;            // 陰影色怎麼算
        public ColorValue color = ColorValue.Gray(0.75f);          // 陰影色，線性
        public TexInput map;                                       // 陰影色圖；null = 白。source = Map 又是 null 就是純色
        public bool mapAlphaIsWeight;                              // true = 圖的 alpha 是「用圖還是用底色」的混合量
        public float strength = 1f;                                // 0–1，這一層的強度。0 的層不要放進清單
        public float normalStrength = 1f;                          // 0 = 頂點法線、1 = 法線貼圖
        public float receiveShadow = 1f;                           // 0–1，接收陰影的量
        public ScalarInput borderMap;                              // 推邊界的圖（作用方式看 ToonShadeBlock.borderMapMode）；null = 沒有
        public ScalarInput blurMap;                                // 乘在邊界寬度上；null = 沒有
    }

    /// <summary>卡通陰影。ramp 有值時 steps 是空的；sdf 可以和 steps 同時存在。合成順序在規格 2.2。</summary>
    internal sealed class ToonShadeBlock
    {
        public List<ShadeStep> steps = new List<ShadeStep>();      // 1–3 層，由亮往暗排：steps[0] 的邊界最靠近亮面
        public RampInput ramp;                                     // null = 用 steps
        public ScalarInput strength;                               // 整個陰影的濃度 0–1；null = 1
        public float selfTint;                                     // 0–1，陰影色再乘一次底色的量
        public BorderTintBlock border;                             // 明暗交界的色帶；null = 沒有（writer 要主動關掉）
        public BorderMapMode borderMapMode = BorderMapMode.MultiplyInput;
        public ShadowReceiveMode receiveMode = ShadowReceiveMode.BeforeBorder;
        public float environmentStrength;                          // 0–1，間接光把陰影推回底色的量
        public float backfaceShadow;                               // 0–1，背面強制進陰影的量
        public FlatShadeBlock flat;                                // 部分區域改用平面陰影；null = 沒有
        public SdfShadeBlock sdf;                                  // 臉部 SDF；null = 沒有
    }

    /// <summary>ramp(u) 直接乘在「底色 × 光」上。u = saturate((h × 接收的陰影 − range.x) / (range.y − range.x))，左暗右亮。</summary>
    internal sealed class RampInput
    {
        public Color[] samples;                                    // 256 格線性顏色。有值就以它為準（來源要先換算過的 ramp）；null = 看 map
        public TexInput map;                                       // 來源的 ramp 圖；samples 有值時只供參考
        public float row = 0.5f;                                   // map 的 V 座標 0–1
        public Vector2 range = new Vector2(0f, 1f);                // u 對應的 h 範圍
        public float receiveShadow = 1f;                           // 0–1
    }

    /// <summary>邊界色：w = 邊界(h；saturate(min − range), max)，S = lerp(S, 亮面色, w × color)，只看得到交界那一段。</summary>
    internal sealed class BorderTintBlock
    {
        public ColorValue color = new ColorValue(1f, 0.1f, 0f);    // 線性，三個通道各自當混合量
        public float range = 0.08f;                                // h 的寬度，0–1
    }

    /// <summary>平面陰影 = saturate((dot(normalize(物件空間 (0, .25, 1)), L) + border) / blur)；t = lerp(平面陰影, t, mask)。</summary>
    internal sealed class FlatShadeBlock
    {
        public float border = 1f, blur = 1f;
        public ScalarInput mask;                                   // 1 = 用一般陰影、0 = 用平面陰影。不會是 null
    }

    internal sealed class SdfShadeBlock
    {
        public TexInput map;                                       // role = Data。不會是 null
        public SdfLayout layout = SdfLayout.RightLeftRG;
        public int channel;                                        // layout = Mirrored 時讀哪個通道 0–3
        public bool reverse;                                       // layout = Mirrored 時左右對調
        public float scale = 1f;                                   // Mirrored：圖值的倍率（反相 = 負的）
        public float offset;                                       // Mirrored：圖值 × scale + offset > 1 − cosθ 就是亮，θ = 臉正面和光的水平夾角
        public float softness = 0.01f;                             // Mirrored：邊緣半寬，單位同上式。RightLeftRG 的邊界用 steps[0] 的 min、max
        public float vertical;                                     // RightLeftRG：光的上下方向算多少 0–1；0 = 只看水平
    }

    // ── 疊加效果 ──

    /// <summary>t = 邊界(pow(saturate(N·H), 1/(1 − smoothness)²)；min, max, Linear)；col = blend(col, color × map × 光, t × strength × mask)。</summary>
    internal sealed class ToonSpecBlock
    {
        public ColorValue color = ColorValue.White;                // 線性
        public TexInput map;                                       // 乘在顏色上；null = 沒有
        public float strength = 1f;                                // 0–1
        public ScalarInput mask;                                   // null = 全部
        public ScalarInput smoothness = ScalarInput.Const(0.9f);   // 0–1，決定大小。0 = 次方 1
        public float min = 0.5f, max = 0.5f;                       // pow 之後的值 0–1；min = max = 硬邊
        public BlendKind blend = BlendKind.Add;
        public float normalStrength = 1f;                          // 0 = 頂點法線
        public float shadowMask = 1f;                              // 0–1，陰影裡看不見的量
        public bool fadeWithAlpha = true;
    }

    /// <summary>頭髮高光。各家演算法都不同，只帶外觀，一律 Approx。</summary>
    internal sealed class HairSpecBlock
    {
        public ColorValue color = ColorValue.White;                // 線性
        public float strength = 1f;                                // 0 以上
        public TexInput map;                                       // 形狀圖；null = 用公式
        public ScalarInput mask;                                   // null = 全部
        public float exponent = 100f;                              // Kajiya-Kay 的次方，越大越細
        public float shift;                                        // 沿法線方向的偏移，正 = 往髮根
    }

    /// <summary>uv = (m × .5 + .5) 再套 map.transform，m = 視線空間法線 xy。公式在規格 2.5。</summary>
    internal sealed class MatcapBlock
    {
        public TexInput map;                                       // uv = MatCap。不會是 null
        public ColorValue color = ColorValue.White;                // 線性
        public float strength = 1f;                                // 混合量，含來源顏色的 alpha；通常 0–1
        public bool useMapAlpha = true;                            // 貼圖 alpha 也乘進混合量
        public ScalarInput mask;                                   // null = 全部；可以是 Rgb
        public BlendKind blend = BlendKind.Add;
        public LightOrder order = LightOrder.AfterLighting;
        public float lit = 1f;                                     // 0–1，乘上光的量。order = Before 時固定 1
        public float shadowMask;                                   // 0–1，陰影裡看不見的量
        public float albedoTint;                                   // 0–1，顏色再乘底色的量
        public float normalStrength = 1f;                          // 0 = 頂點法線
        public NormalLayer customNormal;                           // 自己的法線圖；null = 用材質的法線
        public float blurMip;                                      // 模糊，mip 層數；0 = 清楚
        public MatcapUp up = MatcapUp.Camera;                      // World = 歪頭時不跟著轉
        public bool perspective;                                   // true = 用視線方向修正邊緣
        public Vector2 uv1Blend;                                   // 0–1，混進 UV1 的量（x、y）
        public FaceSide faces = FaceSide.Both;
        public bool fadeWithAlpha = true;                          // 透明時跟著淡
    }

    /// <summary>r = 邊界(pow(saturate(1 − |N·V| + lift), power)；min, max, curve)；col = blend(col, color × map, r × strength × mask)。</summary>
    internal sealed class RimBlock
    {
        public ColorValue color = ColorValue.White;                // 線性
        public TexInput map;                                       // 顏色圖；null = 沒有
        public ScalarInput mask;                                   // null = 全部
        public float strength = 1f;                                // 0–1，含來源顏色的 alpha
        public BlendKind blend = BlendKind.Add;                    // Multiply = RimShade（邊緣變暗）
        public LightOrder order = LightOrder.AfterLighting;
        public float power = 1f;                                   // 次方，大於 0
        public float lift;                                         // 0–1（MToon）
        public float min, max = 1f;                                // 次方之後的值；0、1 = 沒有邊界（MToon）
        public EdgeCurve curve = EdgeCurve.Linear;
        public float lit = 1f;                                     // 0–1，乘上光的量
        public float shadowMask;                                   // 0–1，陰影裡看不見的量
        public float albedoTint;                                   // 0–1，顏色再乘底色的量
        public float normalStrength = 1f;                          // 0 = 頂點法線
        public FaceSide faces = FaceSide.Both;
        public bool fadeWithAlpha = true;
        public RimDirectionBlock direction;                        // 依光的方向分亮暗兩側；null = 不分
    }

    /// <summary>有方向的 rim（lilToon、Poiyomi 的 LilToon 樣式、NiloToon 公式相同）。RimBlock 的值是受光側。</summary>
    internal sealed class RimDirectionBlock
    {
        public float strength = 1f;                                // 0–1，方向的影響
        public float range;                                        // −1–1，受光側範圍
        public float indirectRange;                                // −1–1，背光側範圍
        public ColorValue indirectColor = ColorValue.Black;        // 背光側顏色，線性
        public float indirectStrength = 1f;                        // 0–1
        public float indirectMin = 0.45f, indirectMax = 0.55f;     // 背光側的邊界
    }

    /// <summary>f = pow(saturate(−dot(頭部視線, L)·.5 + .5), directivity)；h = dot(normalize(−頭部視線·viewStrength + L), N)·.5 + .5。</summary>
    internal sealed class BacklightBlock
    {
        public ColorValue color = ColorValue.White;                // 線性
        public TexInput map;                                       // null = 沒有
        public float strength = 1f;                                // 0–1，含來源顏色的 alpha
        public float min = 0.3f, max = 0.4f;                       // h 的邊界
        public float directivity = 5f;                             // 次方
        public float viewStrength = 1f;                            // 0–1
        public float normalStrength = 1f;
        public float albedoTint;                                   // 0–1
        public bool receiveShadow = true;
        public FaceSide faces = FaceSide.Both;
    }

    /// <summary>c = color × map × lerp(1, 底色, albedoTint) × strength × mask × blink × 漸層。線性值，1 = 不受光的白；HDRP 要把曝光權重設 0。</summary>
    internal sealed class EmissionBlock
    {
        public ColorValue color = ColorValue.Black;                // 線性，可以大於 1。全黑的發光不要放進清單
        public TexInput map;                                       // null = 純色
        public bool useMapAlpha;                                   // 貼圖 alpha 也乘進去（lilToon、Poiyomi）
        public float strength = 1f;                                // 0 以上
        public ScalarInput mask;                                   // null = 全部；可以是 Rgba（lilToon）
        public BlendKind blend = BlendKind.Add;
        public float albedoTint;                                   // 0–1
        public float fluorescence;                                 // 0–1，越暗越亮的量
        public bool fadeWithAlpha;                                 // 透明時跟著淡：lilToon、Fade 是 true；Standard Transparent 是 false
        public BlinkBlock blink;                                   // 閃爍；null = 不閃
        public TexInput colorOverTime;                             // 橫向一維圖，U = 時間 × colorOverTimeSpeed；null = 不變色
        public float colorOverTimeSpeed;                           // 每秒幾輪
        public MaterialGlobalIlluminationFlags gi = MaterialGlobalIlluminationFlags.EmissiveIsBlack;  // 會不會影響烘焙光
    }

    /// <summary>Sine：lerp(min, max, sin(2π·(t·frequency + phase))·.5 + .5)。Square：sin 大於 0 時 max，否則 min。</summary>
    internal sealed class BlinkBlock
    {
        public BlinkWave wave = BlinkWave.Sine;
        public float min, max = 1f;                                // 倍率
        public float frequency = 0.5f;                             // 每秒幾次
        public float phase;                                        // 0–1 圈
    }

    /// <summary>顏色 = color × map × lerp(1, 底色, albedoTint) × lerp(1, 光, lit)。位移 = 法線 × width × mask × 頂點色。</summary>
    internal sealed class OutlineBlock
    {
        public float width = 0.001f;                               // Object、World：公尺。Screen：佔畫面高度的比例。大於 0
        public OutlineSpace space = OutlineSpace.Object;           // Object = 跟著物件縮放；World = 不跟；Screen = 螢幕上等寬
        public ScalarInput mask;                                   // 寬度遮罩；null = 全部
        public VertexChannel vertexWidth = VertexChannel.None;     // 頂點色哪個通道乘在寬度
        public bool vertexNormal;                                  // 頂點色 RGB 是切線空間的描邊方向（rgb × 2 − 1）
        public float nearFade;                                     // 0–1，靠近時變細：寬度 × lerp(1, saturate(距離／nearFadeDistance), nearFade)
        public float nearFadeDistance = 1f;                        // 公尺
        public ColorValue color = ColorValue.Black;                // 線性
        public TexInput map;                                       // null = 沒有
        public AdjustBlock adjust;                                 // 描邊圖的調色；null = 沒有
        public float albedoTint;                                   // 0 = 用固定色；1 = 乘上底色
        public float lit = 1f;                                     // 0 = 不受光
        public float depthOffset;                                  // 往後推，公尺；0 = 不推
        public bool hideZeroWidth;                                 // 寬度 0 的地方不畫
        public StencilBlock stencil;                               // 描邊自己的 stencil；null = 和主體相同
        public OutlineHighlightBlock highlight;                    // 受光側換色；null = 沒有
    }

    /// <summary>k = 邊界(螢幕空間 N·L·.5 + .5；min, max, Linear) × strength；描邊色 = lerp(描邊色, color, k)。</summary>
    internal sealed class OutlineHighlightBlock
    {
        public ColorValue color = ColorValue.White;                // 線性
        public float strength = 1f;                                // 0–1
        public float min = 0.4f, max = 0.6f;
        public bool multiplyMap;                                   // 再乘描邊圖
        public bool receiveShadow;
    }

    /// <summary>亮片（Voronoi 式，lilToon、PotaToon 參數相同）。其他家只能近似。</summary>
    internal sealed class GlitterBlock
    {
        public ColorValue color = ColorValue.White;                // 線性；PotaToon 的 ×0.5 由它的讀寫器處理
        public TexInput map;                                       // 顏色圖；null = 沒有
        public float strength = 1f;                                // 0 以上，含來源顏色的 alpha
        public UvSource uv = UvSource.Uv0;                         // 亮片位置用的 UV
        public Vector2 density = new Vector2(256f, 256f);          // 每單位 UV 的格數
        public float size = 0.4f;                                  // 粒徑，0–2（lilToon 存的是平方，要開根號）
        public float contrast = 50f;
        public float blinkSpeed = 0.1f;
        public float colorRandomness;                              // 0–1
        public float lit = 1f, shadowMask, albedoTint;             // 各 0–1
        public bool fadeWithAlpha = true;
    }

    /// <summary>圖值 &lt; amount 的地方消失；邊緣 edgeWidth 內加上 edgeColor。只收貼圖型，其他形狀在 native。</summary>
    internal sealed class DissolveBlock
    {
        public ScalarInput map;                                    // 0–1。不會是 null
        public float amount;                                       // 0–1，0 = 完整
        public float edgeWidth;                                    // 圖值的寬度 0–1
        public ColorValue edgeColor = ColorValue.Black;            // 發光色，線性
    }

    /// <summary>t = saturate((距離 − start)／(end − start)) × strength；rgb = lerp(rgb, color, t)；alpha × lerp(1, alphaAtEnd, t)。</summary>
    internal sealed class DistanceFadeBlock
    {
        public float start = 0.1f, end = 0.01f;                    // 公尺；start 大於 end = 越近越明顯
        public float strength = 1f;                                // 0–1；0 的不要建立區塊
        public ColorValue color = ColorValue.Black;                // 線性
        public float alphaAtEnd = 1f;                              // 1 = alpha 不變、0 = 完全淡出
    }

    /// <summary>螢幕 UV 偏移 = strength × pow(1 − N·V, fresnelPower) × 視空間法線 xy。背景 × color 和表面用 alpha 混合。</summary>
    internal sealed class RefractionBlock
    {
        public float strength = 0.1f;                              // 螢幕 UV，−1–1
        public float fresnelPower = 0.5f;
        public ColorValue color = ColorValue.White;                // 乘在背景上，線性
        public float blur;                                         // 0–1；0 = 清楚
        public float ior = 1.5f;                                   // 折射率，只有 HDRP、Filamented 用
    }

    internal sealed class GemBlock
    {
        public float chromaticAberration;                          // 色差 0–1
        public float particleLoop = 8f;                            // 內部顆粒的重複次數
        public ColorValue particleColor = ColorValue.Black;        // 線性；黑 = 沒有顆粒
    }

    internal sealed class FurBlock
    {
        public float length = 0.01f;                               // 公尺，物件空間
        public Vector3 direction = new Vector3(0f, 0f, 1f);        // 切線空間方向，正規化過
        public TexInput directionMap;                              // 切線空間方向圖；null = 沒有
        public float directionStrength = 1f;
        public ScalarInput lengthMask;                             // null = 全部一樣長
        public ScalarInput mask;                                   // 哪裡有毛；null = 全部
        public ScalarInput noise;                                  // 毛的形狀；null = 目標的預設
        public float gravity;                                      // 0–1，往下垂的量（乘長度）
        public float randomize;                                    // 0–1
        public float occlusion;                                    // 0–1，毛根變暗
        public int density = 2;                                    // 1–3，細分程度
    }

    internal sealed class UdimDiscardBlock
    {
        public UvSource uv = UvSource.Uv0;                         // 只會是 Uv0–Uv3
        public bool perPixel;                                      // false = 頂點、true = 像素
        public bool[] hidden = new bool[16];                       // [列 × 4 + 欄]，true = 藏起來
    }

    /// <summary>附加系統。只放「至少兩個家族都有」的；lilToon 變體之間的細節放 NativeBag.familyData。</summary>
    internal sealed class ExtraBlock
    {
        public DepthRimBlock depthRim;                             // 螢幕空間等寬邊光；null = 沒開
        public bool? lightVolumes;                                 // VRC Light Volumes；null = 來源沒有這個選項
        public bool? ltcgi;                                        // LTCGI；null = 來源沒有這個選項
        public string vrcFallback;                                 // VRCFallback tag；null = 沒有設定
        public List<FeatureNote> unsupported = new List<FeatureNote>();  // 開著、但模型不收的功能。一定要列，不可以默默丟掉
    }

    internal sealed class DepthRimBlock
    {
        public ColorValue color = ColorValue.White;                // 線性
        public float strength = 1f;                                // 0 以上
        public float width;                                        // 公尺；0 = 來源的單位不是長度，用目標的預設
    }

    internal sealed class FeatureNote
    {
        public string id;                                          // 固定代號，例如 "audioLink"、"softShadow"、"idMask"
        public string property;                                    // 開關屬性的名稱；null = 不是由屬性控制
    }

    // ───────────────────────── 4. 原始屬性 ─────────────────────────

    internal enum NativeType { Float, Integer, Vector, Color, Texture }

    /// <summary>一個原始屬性。值是材質裡存的樣子，沒有換算過色彩空間。</summary>
    internal sealed class NativeProp
    {
        public string name;
        public NativeType type;
        public bool hdr, gamma;                                    // 來源 shader 的 ShaderPropertyFlags.HDR、Gamma。兩邊旗標不同時由 IMaterialAccess.SetNative 換算
        public Vector4 value;                                      // Float、Integer 放 x
        public Texture texture;                                    // 只給 Texture；可以是 null
        public string textureGuid;                                 // 貼圖遺失時用
        public Vector2 tiling = Vector2.one, offset = Vector2.zero;
        public bool isDefault;                                     // 和 shader 預設值相同；報告不列預設值
    }

    /// <summary>來源的原始屬性袋，由流程的共用部分用 IMaterialAccess.CaptureNative 填；只有 familyData 由家族的 Read 填。用法在規格 2.8。</summary>
    internal sealed class NativeBag
    {
        public string compatKey;                                   // 例如 "liltoon"、"standard.metallic"；null = 不能走快速路徑
        public List<NativeProp> props = new List<NativeProp>();    // 含不屬於目前 shader 的殘留屬性時要先剔除
        public List<string> keywords = new List<string>();         // 啟用的 keyword，m_ValidKeywords 加 m_InvalidKeywords（shader 遺失時全部在後者）
        public List<string> disabledPasses = new List<string>();   // 被關掉的 LightMode
        public Dictionary<string, string> overrideTags = new Dictionary<string, string>();
        public int renderQueue = -1;                               // −1 = 跟 shader
        public object familyData;                                  // 家族自己的型別（例如 lilToon 變體的 SSAO、SSRT、PCSS）；別的家族不可以讀
    }

    // ───────────────────────── 5. 報告 ─────────────────────────

    /// <summary>Exact = 數學相同；Approx = 有公式但外觀只是接近；Baked = 產生了新貼圖；Dropped = 做不到。</summary>
    internal enum Grade { Exact, Approx, Baked, Dropped }

    /// <summary>Field = 一個欄位的結果；Warning = 使用者要注意；Requirement = 場景或專案要先有的東西（例如 Renderer Feature）。</summary>
    internal enum ReportKind { Field, Warning, Requirement }

    internal sealed class ReportEntry
    {
        public ReportKind kind = ReportKind.Field;
        public Grade grade = Grade.Exact;                          // 只有 kind = Field 有意義
        public ModelField field = ModelField.None;                 // 哪個欄位；None = 和單一欄位無關
        public int index = -1;                                     // 清單裡第幾個；−1 = 不是清單
        public string member;                                      // 區塊裡的欄位名稱，用 nameof（例："color"）；null = 整個區塊
        public string property;                                    // 讀取時是來源屬性、寫出時是目標屬性；可以是 null。讀寫兩份用 field＋index＋member 對起來，就是動畫改名表
        public FieldConfidence confidence = FieldConfidence.Sure;  // 讀取時用：通用對應猜的欄位不是 Sure
        public bool isDefault;                                     // 讀取時用：值和來源 shader 的預設值相同；Dropped 又是預設值的不用列給使用者看
        public string code;                                        // 固定代號，介面用它查翻譯。不要直接放句子
        public string[] args = Array.Empty<string>();              // 代號的參數
    }

    // ───────────────────────── 6. 目標能力 ─────────────────────────

    /// <summary>覆蓋表的列（規格第 3 章），也是 TargetCaps 和報告的代號。</summary>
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

    /// <summary>E = 完全相同；A = 近似；B = 要烘貼圖；None = 做不到。</summary>
    internal enum WriteCap { None, Exact, Approx, Bake }

    [Flags] internal enum PipelineMask { None = 0, BuiltIn = 1, Urp = 2, Hdrp = 4 }

    /// <summary>一個目標做得到什麼。writer 的實際結果以 ReportEntry 為準，這裡是轉換前的預告和烘焙規劃。支援的管線在 VariantInfo。</summary>
    internal sealed class TargetCaps
    {
        public int layers, matcaps, rims, emissions, shadeSteps;   // 各清單最多幾個。超過的 writer 要合併、烘或丟
        public Dictionary<ModelField, WriteCap> fields = new Dictionary<ModelField, WriteCap>();  // 沒列的 = None
        public WriteCap this[ModelField f] => fields.TryGetValue(f, out var c) ? c : WriteCap.None;
        public bool Can(ModelField f) => this[f] != WriteCap.None;
    }

    // ───────────────────────── 7. 烘焙需求 ─────────────────────────

    /// <summary>writer 要的一張貼圖。內容是 BakeJob；這裡只多記「放到哪裡、那一格做得到什麼、拿到之後怎麼寫」。</summary>
    internal sealed class BakeRequest
    {
        public BakeJob job;                                        // 不會是 null。用 BakeJobs 的方法產生，不要自己拼 Step
        public TargetSlot slot = new TargetSlot();
        public string targetProperty;                              // 放進哪個屬性
        public BakeKinds kind;                                     // 哪一種貼圖（設定頁的開關）。先用 WriteOptions.CanBake(kind) 問過才可以放進清單
        public ModelField field = ModelField.None;                 // 為了哪個欄位（報告用）
        public int index = -1;                                     // 清單裡第幾個；−1 = 不是清單
        public Action<IMaterialAccess, BakeHandle> apply;          // 拿到結果後寫屬性（四種結果看 BakeHandle；HdrScale 要乘回顏色或強度）；null = 只指派貼圖，結果是常數時由流程改用 4×4 純色圖
    }

    /// <summary>模型 → q12 的工作。所有 writer 共用這一份，UV 和通道的換算只寫一次。這裡是兩邊型別的接點，其他方法在 BakeJobs.Recipes.cs。</summary>
    internal static partial class BakeJobs
    {
        /// <summary>UvTransform → 2×3 矩陣，公式同規格 2.3。捲動和旋轉速度烘不進去，不算在內。</summary>
        public static Matrix4x4 Matrix(UvTransform t)
        {
            var st = UvMath.St(new Vector4(t.tiling.x, t.tiling.y, t.offset.x, t.offset.y));
            if (t.rotation == 0f) return st;
            var turn = UvMath.RotateAt(t.rotation * Mathf.Deg2Rad, t.pivot);
            return t.order == UvOrder.TileThenRotate ? Then(st, turn) : Then(turn, st);
        }

        /// <summary>先做 first 再做 second。</summary>
        public static Matrix4x4 Then(Matrix4x4 first, Matrix4x4 second) => UvMath.Make(
            second.m00 * first.m00 + second.m01 * first.m10, second.m00 * first.m01 + second.m01 * first.m11, second.m00 * first.m02 + second.m01 * first.m12 + second.m02,
            second.m10 * first.m00 + second.m11 * first.m10, second.m10 * first.m01 + second.m11 * first.m11, second.m10 * first.m02 + second.m11 * first.m12 + second.m12);

        /// <summary>原始 uv0 → 這張圖的取樣座標。</summary>
        public static Matrix4x4 UvMatrix(TexInput tex, UvTransform mainUv) =>
            tex.uvBase == UvBase.Main ? Then(Matrix(mainUv), Matrix(tex.transform)) : Matrix(tex.transform);

        /// <summary>tex 是 null 時回傳只有 fallback 的 TexIn。</summary>
        public static TexIn Tex(TexInput tex, UvTransform mainUv, Color fallback, bool clip = false) =>
            tex == null ? new TexIn { Fallback = fallback } : new TexIn { Tex = tex.texture, Uv = UvMatrix(tex, mainUv), Clip = clip, Fallback = fallback, WrapU = tex.wrapU, WrapV = tex.wrapV, Filter = tex.filter, Slice = tex.slice };

        /// <summary>ScalarInput → 一個輸出通道。寫不成一步時回傳 null，要分兩步烘（q12 B08）：不是 Weighted、times 有貼圖、或先夾在 1 再乘 times。</summary>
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
