using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    // ───────────────────────── 1. 屬性存取層 ─────────────────────────

    /// <summary>數值存在材質裡的編碼。Auto = 看屬性旗標（絕大多數）；其他三個只給 shader 自己又換算一次的例外（規格 2.1）。</summary>
    internal enum ValueEncoding { Auto, Linear, Srgb, Pow22 }

    /// <summary>所有讀寫器唯一的材質出入口。色彩空間換算只發生在這裡：讀出來一律是線性、寫進去一律給線性。
    /// 兩種實作：一般材質（Material API，材質變體拿到的是實際值）；shader 遺失（SerializedObject 的 m_SavedProperties，變體沿 m_Parent 由上往下疊）。</summary>
    internal interface IMaterialAccess
    {
        // ── 材質本身 ──
        Material Material { get; }                                 // 原本的資產，來源時唯讀。shader 遺失時也不是 null，但 GetFloat、HasProperty 都讀不到，一律用下面的方法
        string ShaderName { get; }                                 // shader 遺失時是 null（檔案裡只存 GUID）
        string ShaderGuid { get; }                                 // 從 .mat 文字取，遺失時也有；記憶體裡的材質是 null
        long ShaderFileId { get; }                                 // 內建 shader 靠它區分
        BrokenKind Broken { get; }
        IMaterialAccess Saved { get; }                             // 同一個材質，改成只看存檔的值、不管 shader 有沒有宣告。給鎖定的 Poiyomi 用；其他家族用了會讀到別的 shader 留下的值

        // ── 讀 ──
        bool Has(string property);                                 // 目前的 shader 有沒有宣告；shader 遺失和 Saved 時 = 存檔裡有沒有
        bool IsDefault(string property);                           // 和 shader 預設值相同；shader 遺失時一律 false
        bool Keyword(string keyword);                              // 有效和無效的都算
        float GetFloat(string property, float fallback, ValueEncoding encoding = ValueEncoding.Auto);
        int GetInt(string property, int fallback);                 // Float、Integer 都能讀
        Vector4 GetVector(string property, Vector4 fallback);
        ColorValue GetColor(string property, ColorValue fallback, out float alpha, ValueEncoding encoding = ValueEncoding.Auto);   // fallback 給線性值
        TexInput GetTexture(string property, TexRole role, UvBase uvBase, bool usesOwnTiling = true);  // 沒有貼圖回傳 null
        string GetTag(string tag);                                 // 材質自己的 override tag；沒有設 = null
        int RawQueue { get; }                                      // 存檔的值，−1 = 跟 shader
        int RenderQueue { get; }                                   // 實際的值；shader 遺失又是 −1 時回傳 −1（queueOffset 當 0）
        bool PassEnabled(string lightMode);
        NativeBag CaptureNative(string compatKey);                 // 整包原始屬性。只收目前 shader 宣告的；shader 遺失時收存檔的全部

        // ── 寫 ──
        void SetFloat(string property, float linear, ValueEncoding encoding = ValueEncoding.Auto);
        void SetInt(string property, int value);                   // 依宣告選 SetInteger 或 SetFloat
        void SetVector(string property, Vector4 value);
        void SetColor(string property, ColorValue linear, float alpha, ValueEncoding encoding = ValueEncoding.Auto);
        void SetTexture(string property, TexInput tex);            // null = 清掉。只寫貼圖，不寫 ST
        void SetBaked(string property, Texture texture);           // 烘好的圖（BakeHandle.Texture）
        void SetTiling(string property, Vector2 tiling, Vector2 offset);
        void SetKeyword(string keyword, bool on);
        void SetPass(string lightMode, bool enabled);
        void SetTag(string tag, string value);
        void SetQueue(int queue);                                  // −1 = 跟 shader
        bool SetNative(NativeProp prop);                           // 原樣搬，兩邊旗標不同時換算；目前 shader 沒有宣告這個名稱就不寫，回傳 false
    }

    // ───────────────────────── 2. 管線 ─────────────────────────

    /// <summary>專案現在的管線。只用型別名稱和 GUID 判斷，不 reference URP、HDRP。</summary>
    internal static class ActivePipeline
    {
        const string UrpLit = "933532a4fcc9baf4fa0491de14d08ed7", HdrpLit = "6e4ae4064600d784cac1e41a9e6f2e59";

        /// <summary>實際在用的一個管線（畫質等級優先）。None = 自訂的管線，什麼目標都不能選。</summary>
        public static PipelineMask Current => Of(GraphicsSettings.currentRenderPipeline);

        /// <summary>不同畫質等級用了不同的管線，要警告。</summary>
        public static bool IsMixed => Enumerable.Range(0, QualitySettings.names.Length)
            .Select(i => { var own = QualitySettings.GetRenderPipelineAssetAt(i); return Of(own != null ? own : GraphicsSettings.defaultRenderPipeline); })
            .Distinct().Count() > 1;

        /// <summary>套件有沒有裝，和有沒有啟用無關。</summary>
        public static bool IsInstalled(PipelineMask pipeline) =>
            pipeline == PipelineMask.BuiltIn || !string.IsNullOrEmpty(LitPath(pipeline));

        /// <summary>URP 主版號；0 = 沒有裝。</summary>
        public static int UrpMajor
        {
            get
            {
                string path = LitPath(PipelineMask.Urp);
                var info = string.IsNullOrEmpty(path) ? null : UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
                return info != null && int.TryParse(info.version.Split('.')[0], out int major) ? major : 0;
            }
        }

        static string LitPath(PipelineMask pipeline) => AssetDatabase.GUIDToAssetPath(pipeline == PipelineMask.Hdrp ? HdrpLit : UrpLit);

        static PipelineMask Of(RenderPipelineAsset asset)
        {
            if (asset == null) return PipelineMask.BuiltIn;
            string type = asset.GetType().FullName;
            if (type == "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset") return PipelineMask.Urp;
            return type == "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset" ? PipelineMask.Hdrp : PipelineMask.None;
        }
    }

    // ───────────────────────── 3. 家族 ─────────────────────────

    /// <summary>目標選單的組。</summary>
    internal enum FamilyGroup { Toon, General }

    /// <summary>Ready = 讀寫都有；ReadOnly = 只能當來源；Planned = 只認得出名字，還沒做。只有 Ready 會出現在目標選單。</summary>
    internal enum FamilyState { Planned, ReadOnly, Ready }

    /// <summary>一個變體現在能不能當目標。對應的介面文字在規格 3。</summary>
    internal enum VariantStatus { Ready, ReadOnly, NotInstalled, WrongPipeline, UrpTooOld }

    /// <summary>來源能不能轉。Planned 和 Unknown 在介面上都是「不支援」，不能勾選；差別是 Planned 寫得出家族名稱。</summary>
    internal enum SourceSupport { Supported, Planned, Unknown }

    /// <summary>家族裡的一個 shader。目標選單、GUID 辨識、載入都用這一份資料。</summary>
    internal sealed class VariantInfo
    {
        public string id;                                          // 變體代號，例如 "lts_cutout_o"；同家族裡不重複
        public string displayName;                                 // 選單第二層的名稱；null = 不列（由 PickShader 選，或只用來辨識）
        public string menuName;                                    // 選單第一層要換的名稱，例如 "lilToon Variants"；null = 用家族的
        public string shaderGuid;
        public long shaderFileId;                                  // 0 = 不比對；內建 shader 一定要填
        public string shaderName;                                  // 內建 shader、或 GUID 找不到時用名稱找
        public string compatKey;                                   // 快速路徑的鑰匙（規格 2.8）；null = 不能走
        public PipelineMask pipelines = PipelineMask.BuiltIn;      // 這個 shader 能用的管線
        public int minUrpMajor;                                    // 0 = 不限
        public bool canWrite = true;                               // false = 只能當來源（Legacy、Mobile）
        public bool isFakeShadow;                                  // lilToon 的 Fake Shadow：只能在同家族裡轉；轉到別家時流程保留或移除那個 slot

        const string BuiltInGuid = "0000000000000000f000000000000000";

        /// <summary>找不到回傳 null。</summary>
        public Shader Load()
        {
            string path = string.IsNullOrEmpty(shaderGuid) || shaderGuid == BuiltInGuid ? null : AssetDatabase.GUIDToAssetPath(shaderGuid);
            var shader = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Shader>(path);
            return shader != null || string.IsNullOrEmpty(shaderName) ? shader : Shader.Find(shaderName);
        }

        /// <summary>會載入 shader。選單打開時算一次，專案或管線改變時重算，不要每次重畫都問。</summary>
        public VariantStatus Status
        {
            get
            {
                if (!canWrite) return VariantStatus.ReadOnly;
                if (Load() == null) return VariantStatus.NotInstalled;
                var now = ActivePipeline.Current;
                if ((pipelines & now) == 0) return VariantStatus.WrongPipeline;
                return now == PipelineMask.Urp && minUrpMajor > ActivePipeline.UrpMajor ? VariantStatus.UrpTooOld : VariantStatus.Ready;
            }
        }
    }

    internal sealed class DetectResult
    {
        public SourceSupport support;                              // 由 ShaderFamilies 填，家族不用管
        public string familyId;                                    // ShaderFamily.Id，由 ShaderFamilies 填；null = 沒有人認得
        public string variant;                                     // VariantInfo.id；null = 沒有分
        public string compatKey;                                   // 快速路徑的鑰匙；null = 不能走
        public float confidence = 1f;                              // 1 = 用 GUID 或完整名稱認出；低於 1 = 猜的（q11 §1.3）
        public string evidence;                                    // 依據的代號，抄進 SourceInfo.evidence
        public string originalShader;                              // 鎖定材質原本的 shader 名稱，抄進 SourceInfo.shaderName 並設 locked；null = 沒有鎖定
    }

    internal sealed class ReadResult
    {
        public MaterialModel model;                                // 呼叫 Read 前已經建好，source、native 也填好了
        public List<ReportEntry> report = new List<ReportEntry>();
    }

    internal sealed class WriteResult
    {
        public List<ReportEntry> report = new List<ReportEntry>();
        public List<BakeRequest> bakes = new List<BakeRequest>();  // 需要的貼圖；烘完後依清單順序呼叫每一個的 apply
        public Action<IMaterialAccess> finish;                     // 全部 apply 之後才做的事（keyword、pass、官方驗證函式、queue）；null = 沒有
    }

    /// <summary>Render Mode。SameAsSource 以外 = 強制用那種，Render Queue、ZWrite、Blend 由模式決定，不看 CopyState。</summary>
    internal enum RenderModeChoice { SameAsSource, Opaque, Cutout, Transparent }

    /// <summary>Copy from Source。沒勾的項目用目標自己的標準值。</summary>
    [Flags]
    internal enum CopyState
    {
        None = 0,
        Cull = 1,
        RenderQueue = 2,
        Stencil = 4,       // 含描邊的
        ZWrite = 8,
        Blend = 16,        // 含 alpha 的混合、混合方式、Alpha To Mask
        All = Cull | RenderQueue | Stencil | ZWrite | Blend
    }

    /// <summary>Textures to Create。每一種包含哪些 BakeJobs 方法在規格 2.9。</summary>
    [Flags]
    internal enum BakeKinds
    {
        None = 0,
        MainColor = 1,     // 顏色、調色、細節、圖層、tiling、描邊顏色
        Normal = 2,
        Shadow = 4,        // 陰影色、ramp、.scgradients、推邊界的圖、SDF
        Emission = 8,
        MatCap = 16,
        Masks = 32,        // 透明遮罩、各效果的遮罩、金屬／光滑／AO 打包
        All = MainColor | Normal | Shadow | Emission | MatCap | Masks
    }

    /// <summary>使用者在設定頁的選擇（ui.md §8）。會改變結果的自動處理都要在這裡有開關。關掉時誰要做什麼在規格 0.4。</summary>
    internal sealed class WriteOptions
    {
        public string variant;                                     // 使用者在選單指定的 VariantInfo.id；null = 沒有指定。只有 PickShader 看它，Write 用 PickShader 給的

        // ── RenderOptions.Apply 先改好模型，writer 不用看 ──
        public RenderModeChoice renderMode = RenderModeChoice.SameAsSource;
        public CopyState copy = CopyState.All;

        // ── writer 要看，一律用 CanBake 問 ──
        public bool allowBake = true;                              // Create Textures。false = 一張都不產生，bakeKinds 全部無效
        public BakeKinds bakeKinds = BakeKinds.All;
        public bool avatarSafeLight;                               // false = 照來源；true = 來源沒有亮度上下限時，writer 補自己家族的安全值並關掉頂點光
        public Dictionary<string, bool> toggles = new Dictionary<string, bool>();  // 家族自己的開關，介面每次填完整；沒列 = false。例如 "vrc.toonlit.bakeShade"

        // ── 流程處理，writer 不用看 ──
        public bool removeFakeShadowSlots;                         // 從換了材質的 renderer 移除 Fake Shadow 的 slot；目標是同一個家族（lilToon）時無效

        public bool CanBake(BakeKinds kind) => allowBake && (bakeKinds & kind) != 0;
        public bool Toggle(string key) => toggles.TryGetValue(key, out bool on) && on;
        /// <summary>render state 全部照來源。false 時不能走快速路徑，因為它會原樣搬過去。</summary>
        public bool KeepsRenderState => renderMode == RenderModeChoice.SameAsSource && copy == CopyState.All;
    }

    /// <summary>把 Render Mode 和 Copy from Source 套到模型上。所有家族共用，writer 和 PickShader 只看模型。</summary>
    internal static class RenderOptions
    {
        /// <summary>Read 之後、PickShader 之前呼叫一次。會直接改這次讀出來的模型。</summary>
        public static void Apply(MaterialModel model, WriteOptions options)
        {
            var s = model.surface; var copy = options.copy;
            if (options.renderMode != RenderModeChoice.SameAsSource)
            {
                copy &= ~(CopyState.RenderQueue | CopyState.ZWrite | CopyState.Blend);
                bool cutout = options.renderMode == RenderModeChoice.Cutout;
                s.mode = cutout ? SurfaceMode.Cutout : options.renderMode == RenderModeChoice.Opaque ? SurfaceMode.Opaque : SurfaceMode.Transparent;
                s.cutoff = cutout ? s.cutoff ?? 0.5f : (float?)null;
                if (!cutout) s.shadowCutoff = null;
                s.dither = s.depthPrepass = false;
            }
            if ((copy & CopyState.Blend) == 0)
            {
                bool solid = s.mode == SurfaceMode.Opaque || s.mode == SurfaceMode.Cutout;
                if (!solid) s.mode = SurfaceMode.Transparent;
                s.srcColor = solid ? BlendMode.One : BlendMode.SrcAlpha; s.srcAlpha = BlendMode.One;
                s.dstColor = s.dstAlpha = solid ? BlendMode.Zero : BlendMode.OneMinusSrcAlpha;
                s.colorOp = s.alphaOp = BlendOp.Add;
                s.alphaToMask = false;
            }
            if ((copy & CopyState.RenderQueue) == 0) s.queueOffset = 0;
            if ((copy & CopyState.ZWrite) == 0) s.zWrite = null;
            if ((copy & CopyState.Cull) == 0) s.cull = CullMode.Back;
            if ((copy & CopyState.Stencil) == 0)
            {
                s.stencil = null;
                if (model.outline != null) model.outline.stencil = null;
            }
        }
    }

    /// <summary>一個 shader 家族。ShaderFamilies 用 TypeCache 找到所有子類別，所以要有無參數建構子，也不可以存狀態。</summary>
    internal abstract class ShaderFamily
    {
        // ── 資料 ──
        public abstract string Id { get; }                         // 固定代號，例如 "liltoon"。存進對應檔和 History，不可以改
        public abstract string DisplayName { get; }                // 清單上的短名。產品名稱，不翻譯
        public virtual string MenuName => DisplayName;             // 選單第一層。兩個家族相同就放在一起（例："VRChat Mobile"）
        public abstract FamilyGroup Group { get; }
        public virtual int Order => 0;                             // 同一組裡由小到大
        public virtual FamilyState State => FamilyState.Ready;
        public abstract IReadOnlyList<VariantInfo> Variants();     // 固定的清單，包含沒安裝的；能不能用問 VariantInfo.Status
        public VariantInfo Variant(string id) => Variants().FirstOrDefault(v => v.id == id);

        // ── 認出來源 ──
        /// <summary>只用 GUID 和 fileID，不載入任何東西，給清單的文字掃描用。不是自己的回傳 null。鎖定材質請拿 tag OriginalShaderGUID 來問。GUID 很多的家族可以改成查表。</summary>
        public virtual DetectResult MatchGuid(string guid, long fileId)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            foreach (var v in Variants())
                if (v.shaderGuid == guid && (v.shaderFileId == 0 || v.shaderFileId == fileId))
                    return new DetectResult { variant = v.id, compatKey = v.compatKey, evidence = "guid" };
            return null;
        }
        /// <summary>完整辨識：GUID → tag → 名稱 → 屬性指紋（q11 §1.3）。不是自己的回傳 null。</summary>
        public virtual DetectResult Detect(IMaterialAccess source) => MatchGuid(source.ShaderGuid, source.ShaderFileId);

        /// <summary>屬性沒有 shader 可以查旗標時用（shader 遺失、Saved）。只要列 [HDR]、[Gamma] 的；其他回傳 None，Color 會照一般規則換算。</summary>
        public virtual ShaderPropertyFlags SavedFlags(string property) => ShaderPropertyFlags.None;

        // ── 讀 ──
        /// <summary>把自己支援的欄位全部填好，可以整個蓋掉通用對應的結果，也不可以依賴它（第一階段沒有通用對應）。</summary>
        public abstract void Read(IMaterialAccess source, DetectResult detected, ReadResult result);

        // ── 寫 ──
        /// <summary>決定用哪個 shader，一定在 Write、WriteNative 之前呼叫。options.variant 有值就限制在那一個，可以回傳更細的（選單選 lilSSAO，回傳 lilSSAO 的裁切加描邊）；
        /// null 就從一般版開始。表面模式、描邊、毛、折射都照模型選。
        /// model.native 是自己家族的時候，可以再看 model.source.variant，保留模型分不出來的差別（曲面細分、兩次透明）。
        /// 找不到 shader 回傳 null，這個材質算失敗，不會呼叫 Write。</summary>
        public abstract Shader PickShader(MaterialModel model, WriteOptions options, out string variant);
        /// <summary>target 是用 PickShader 的 shader 新建的材質，全部是預設值。variant 是 PickShader 給的，不會是 null。不可以讀 model.native。</summary>
        public abstract void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result);
        public abstract TargetCaps Caps(string variant);

        /// <summary>同家族快速路徑。有 native、而且 options.KeepsRenderState 就會先呼叫，由家族自己判斷 key 能不能用。回傳 true = 寫完了，不再呼叫 Write；false = 走模型，這時不可以已經寫了任何東西。
        /// 預設：key 和目標變體的相同，就把屬性、keyword、pass、tag、queue 逐個搬過去。要另外跑 keyword 函式的家族，覆寫後先呼叫 base 再設 result.finish。</summary>
        public virtual bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            string key = Variant(variant)?.compatKey;
            if (string.IsNullOrEmpty(key) || native.compatKey != key) return false;
            foreach (var p in native.props)
            {
                bool ok = target.SetNative(p);
                if (p.isDefault) continue;
                result.report.Add(new ReportEntry { property = p.name, grade = ok ? Grade.Exact : Grade.Dropped, code = ok ? "nativeCopied" : "nativeDropped" });
            }
            foreach (string k in native.keywords) target.SetKeyword(k, true);
            foreach (string pass in native.disabledPasses) target.SetPass(pass, false);
            foreach (var tag in native.overrideTags) target.SetTag(tag.Key, tag.Value);
            if (native.renderQueue >= 0) target.SetQueue(native.renderQueue);
            return true;
        }
    }

    /// <summary>還沒做的家族。只要填資料，就認得出來源、寫得出名字；不會出現在目標選單。做好時把基底類別換成 ShaderFamily。</summary>
    internal abstract class PlannedFamily : ShaderFamily
    {
        public sealed override FamilyState State => FamilyState.Planned;
        public sealed override void Read(IMaterialAccess source, DetectResult detected, ReadResult result) => throw new NotSupportedException(Id);
        public sealed override Shader PickShader(MaterialModel model, WriteOptions options, out string variant) => throw new NotSupportedException(Id);
        public sealed override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) => throw new NotSupportedException(Id);
        public sealed override TargetCaps Caps(string variant) => new TargetCaps();
    }

    /// <summary>全部家族的清單，不用登記：新增子類別就會出現。</summary>
    internal static class ShaderFamilies
    {
        static List<ShaderFamily> s_all;

        /// <summary>依組、Order、名稱排好。</summary>
        public static IReadOnlyList<ShaderFamily> All => s_all ??= TypeCache.GetTypesDerivedFrom<ShaderFamily>().Where(t => !t.IsAbstract)
            .Select(t => (ShaderFamily)Activator.CreateInstance(t)).OrderBy(f => f.Group).ThenBy(f => f.Order).ThenBy(f => f.DisplayName, StringComparer.Ordinal).ToList();

        public static ShaderFamily Find(string id) => All.FirstOrDefault(f => f.Id == id);

        /// <summary>目標選單要列的。沒安裝、管線不符的也在裡面（停用並寫原因），還沒做的和只讀的不在。</summary>
        public static IEnumerable<(ShaderFamily family, VariantInfo variant)> Targets() =>
            from f in All where f.State == FamilyState.Ready from v in f.Variants() where v.canWrite && v.displayName != null select (f, v);

        /// <summary>清單的文字掃描用。不會回傳 null：沒有人認得時 support = Unknown，之後載入材質再用 Detect 查一次。</summary>
        public static DetectResult MatchGuid(string guid, long fileId) => Best(f => f.MatchGuid(guid, fileId));

        /// <summary>完整辨識，取信心最高的。不會回傳 null。</summary>
        public static DetectResult Detect(IMaterialAccess source) => Best(f => f.Detect(source));

        static DetectResult Best(Func<ShaderFamily, DetectResult> ask)
        {
            DetectResult best = null;
            foreach (var f in All)
            {
                var d = ask(f);
                if (d == null || best != null && d.confidence <= best.confidence) continue;
                d.familyId = f.Id;
                d.support = f.State == FamilyState.Planned ? SourceSupport.Planned : SourceSupport.Supported;
                best = d;
            }
            return best ?? new DetectResult { support = SourceSupport.Unknown, confidence = 0f };
        }
    }
}
