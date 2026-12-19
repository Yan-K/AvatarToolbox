using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    // ───────────────────────── 1. Property access ─────────────────────────

    /// <summary>How a number is stored in the material. Auto = by the flags of the property (nearly always); the other three are only for the exceptions where the shader itself converts once more (model.md §2.1).</summary>
    internal enum ValueEncoding { Auto, Linear, Srgb, Pow22 }

    /// <summary>The only way all readers and writers get to a material. Color space is converted only here: what you read is always linear, what you write is always given as linear.
    /// Two implementations: normal material (Material API, a material variant gives its effective values); shader gone (m_SavedProperties through SerializedObject, a variant is stacked from the top down along m_Parent).</summary>
    internal interface IMaterialAccess
    {
        // ── The material itself ──
        Material Material { get; }                                 // the original asset, read-only when it is the source. Never ask a source itself for a property: that can change it (LiveMaterialAccess). Always use the methods below
        string ShaderName { get; }                                 // null when the shader is gone (the file only stores the GUID)
        string ShaderGuid { get; }                                 // taken from the text of the .mat, also there when the shader is gone; null for a material in memory
        long ShaderFileId { get; }                                 // tells built-in shaders apart
        BrokenKind Broken { get; }
        IMaterialAccess Saved { get; }                             // the same material, but only looks at the saved values, no matter if the shader declares them. For locked Poiyomi; other families would read values that other shaders left behind

        // ── Reading ──
        bool Has(string property);                                 // whether the current shader declares it; when the shader is gone and with Saved = whether it is in the file
        bool IsDefault(string property);                           // same as the shader's default; always false when the shader is gone
        bool Keyword(string keyword);                              // valid and invalid ones both count
        float GetFloat(string property, float fallback, ValueEncoding encoding = ValueEncoding.Auto);
        int GetInt(string property, int fallback);                 // reads both Float and Integer
        Vector4 GetVector(string property, Vector4 fallback);
        ColorValue GetColor(string property, ColorValue fallback, out float alpha, ValueEncoding encoding = ValueEncoding.Auto);   // fallback is given as a linear value
        TexInput GetTexture(string property, TexRole role, UvBase uvBase, bool usesOwnTiling = true);  // returns null when there is no texture
        void GetTiling(string property, out Vector2 tiling, out Vector2 offset);   // also of a slot without a texture; (1, 1) and (0, 0) when there is none of that name
        string GetTag(string tag);                                 // the material's own override tag; not set = null
        int RawQueue { get; }                                      // the saved value, −1 = the shader's
        int RenderQueue { get; }                                   // the effective value; returns −1 when the shader is gone and it is −1 (queueOffset counts as 0)
        bool PassEnabled(string lightMode);
        NativeBag CaptureNative(string compatKey);                 // the whole bag of original properties. Only those the current shader declares; everything in the file when the shader is gone

        // ── Writing ──
        void SetFloat(string property, float linear, ValueEncoding encoding = ValueEncoding.Auto);
        void SetInt(string property, int value);                   // picks SetInteger or SetFloat by the declaration
        void SetVector(string property, Vector4 value);
        void SetColor(string property, ColorValue linear, float alpha, ValueEncoding encoding = ValueEncoding.Auto);
        void SetTexture(string property, TexInput tex);            // null = clears it. Only writes the texture, not the ST
        void SetBaked(string property, Texture texture);           // a baked texture (BakeHandle.Texture)
        void SetTiling(string property, Vector2 tiling, Vector2 offset);
        void SetKeyword(string keyword, bool on);
        void SetPass(string lightMode, bool enabled);
        void SetTag(string tag, string value);
        void SetQueue(int queue);                                  // −1 = the shader's
        bool SetNative(NativeProp prop);                           // moved over as it is, converted when the flags of the two sides differ; when the current shader does not declare this name, writes nothing and returns false
    }

    // ───────────────────────── 2. Pipeline ─────────────────────────

    /// <summary>The project's current pipeline. Judged only by type names and GUIDs, without a reference to URP or HDRP.</summary>
    internal static class ActivePipeline
    {
        const string UrpLit = "933532a4fcc9baf4fa0491de14d08ed7", HdrpLit = "6e4ae4064600d784cac1e41a9e6f2e59";

        /// <summary>The one pipeline that is really in use (the quality level comes first). None = a custom pipeline, no target can be chosen.</summary>
        public static PipelineMask Current => Of(GraphicsSettings.currentRenderPipeline);

        /// <summary>Different quality levels use different pipelines, this needs a warning.</summary>
        public static bool IsMixed => Enumerable.Range(0, QualitySettings.names.Length)
            .Select(i => { var own = QualitySettings.GetRenderPipelineAssetAt(i); return Of(own != null ? own : GraphicsSettings.defaultRenderPipeline); })
            .Distinct().Count() > 1;

        /// <summary>Whether the package is installed, no matter if it is active.</summary>
        public static bool IsInstalled(PipelineMask pipeline) =>
            pipeline == PipelineMask.BuiltIn || !string.IsNullOrEmpty(LitPath(pipeline));

        /// <summary>Major version of URP; 0 = not installed.</summary>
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

    // ───────────────────────── 3. Families ─────────────────────────

    /// <summary>Groups of the target menu.</summary>
    internal enum FamilyGroup { Toon, General }

    /// <summary>Ready = reads and writes; ReadOnly = only as a source; Planned = only the name is recognized, not done yet. Only Ready shows up in the target menu.</summary>
    internal enum FamilyState { Planned, ReadOnly, Ready }

    /// <summary>Whether a variant can be the target right now. The UI texts for these are in model.md §3.</summary>
    internal enum VariantStatus { Ready, ReadOnly, NotInstalled, WrongPipeline, UrpTooOld }

    /// <summary>Whether a source can be converted. In the UI Planned and Unknown are both "not supported" and cannot be ticked; the difference is that Planned can name the family.</summary>
    internal enum SourceSupport { Supported, Planned, Unknown }

    /// <summary>One shader of a family. The target menu, recognizing by GUID and loading all use this data.</summary>
    internal sealed class VariantInfo
    {
        public string id;                                          // variant code, for example "lts_cutout_o"; unique in the family
        public string displayName;                                 // name on the second level of the menu; null = not listed (PickShader chooses it, or it is only for recognizing)
        public string menuName;                                    // another name for the first level of the menu, for example "lilToon Variants"; null = the family's
        public string ownName;                                     // what a material with this shader is said to be, when it is not listed and is not simply the family; for example "lilSSAO"
        public string shaderGuid;
        public long shaderFileId;                                  // 0 = not compared; always has to be filled in for built-in shaders
        public string shaderName;                                  // for built-in shaders, or to find it by name when the GUID is not found
        public string compatKey;                                   // key for the fast path (model.md §2.8); null = cannot take it
        public PipelineMask pipelines = PipelineMask.BuiltIn;      // the pipelines this shader works in
        public int minUrpMajor;                                    // 0 = no limit
        public bool canWrite = true;                               // false = only as a source (Legacy, Mobile)
        public bool isFakeShadow;                                  // lilToon's Fake Shadow: can only be converted within the family; when converting to another family, the conversion keeps or removes that slot

        const string BuiltInGuid = "0000000000000000f000000000000000";

        /// <summary>Returns null when it is not found.</summary>
        public Shader Load()
        {
            string path = string.IsNullOrEmpty(shaderGuid) || shaderGuid == BuiltInGuid ? null : AssetDatabase.GUIDToAssetPath(shaderGuid);
            var shader = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Shader>(path);
            return shader != null || string.IsNullOrEmpty(shaderName) ? shader : Shader.Find(shaderName);
        }

        /// <summary>Loads the shader. Work it out once when the menu opens and again when the project or the pipeline changes, do not ask on every repaint.</summary>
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
        public SourceSupport support;                              // filled in by ShaderFamilies, not the family's business
        public string familyId;                                    // ShaderFamily.Id, filled in by ShaderFamilies; null = nobody recognizes it
        public string variant;                                     // VariantInfo.id; null = no distinction
        public string compatKey;                                   // key for the fast path; null = cannot take it
        public float confidence = 1f;                              // 1 = recognized by GUID or full name; below 1 = guessed (q11 §1.3)
        public string evidence;                                    // code for what it is based on, copied to SourceInfo.evidence
        public string originalShader;                              // original shader name of a locked material, copied to SourceInfo.shaderName, and locked is set; null = not locked
    }

    internal sealed class ReadResult
    {
        public MaterialModel model;                                // already made before Read is called, with source and native filled in
        public List<ReportEntry> report = new List<ReportEntry>();
    }

    internal sealed class WriteResult
    {
        public List<ReportEntry> report = new List<ReportEntry>();
        public List<BakeRequest> bakes = new List<BakeRequest>();  // the textures it needs; after baking, apply of each one is called in list order
        public Action<IMaterialAccess> finish;                     // what is only done after every apply (keywords, passes, official validation functions, queue); null = nothing
    }

    /// <summary>Render Mode. All but SameAsSource = forces that mode; Render Queue, ZWrite and Blend are then decided by the mode, not by CopyState.</summary>
    internal enum RenderModeChoice { SameAsSource, Opaque, Cutout, Transparent }

    /// <summary>Copy from Source. Items that are not ticked use the target's own standard values.</summary>
    [Flags]
    internal enum CopyState
    {
        None = 0,
        Cull = 1,
        RenderQueue = 2,
        Stencil = 4,       // includes the outline's
        ZWrite = 8,
        Blend = 16,        // includes the blending of alpha, the blend operation, Alpha To Mask
        All = Cull | RenderQueue | Stencil | ZWrite | Blend
    }

    /// <summary>Textures to Create. Which BakeJobs methods belong to each kind is in model.md §2.9.</summary>
    [Flags]
    internal enum BakeKinds
    {
        None = 0,
        MainColor = 1,     // color, color adjustment, detail, layers, tiling, outline color
        Normal = 2,
        Shadow = 4,        // shadow color, ramp, .scgradients, textures that push the border, SDF
        Emission = 8,
        MatCap = 16,
        Masks = 32,        // transparency mask, masks of the effects, metallic / smoothness / AO packing
        All = MainColor | Normal | Shadow | Emission | MatCap | Masks
    }

    /// <summary>What the user chose on the settings page (ui.md §8). Everything automatic that changes the result has to have a switch here. Who has to do what when one is off is in model.md §0.4.</summary>
    internal sealed class WriteOptions
    {
        public string variant;                                     // VariantInfo.id the user chose in the menu; null = none chosen. Only PickShader looks at it, Write uses the one PickShader gives

        // ── RenderOptions.Apply changes the model for these first, writers do not look at them ──
        public RenderModeChoice renderMode = RenderModeChoice.SameAsSource;
        public CopyState copy = CopyState.All;

        // ── Writers look at these, always ask with CanBake ──
        public bool allowBake = true;                              // Create Textures. false = makes no texture at all, bakeKinds has no effect
        public BakeKinds bakeKinds = BakeKinds.All;
        public bool avatarSafeLight;                               // false = as in the source; true = when the source has no lower and upper limit for brightness, the writer fills in the safe values of its own family and switches off vertex lights
        public Dictionary<string, bool> toggles = new Dictionary<string, bool>();  // the family's own switches, the UI fills in all of them every time; not listed = false. For example "vrc.toonlit.bakeShade"

        // ── Handled by the conversion, writers do not look at these ──
        public bool removeFakeShadowSlots;                         // removes the Fake Shadow slots from renderers that got new materials; no effect when the target is the same family (lilToon)

        public bool CanBake(BakeKinds kind) => allowBake && (bakeKinds & kind) != 0;
        public bool Toggle(string key) => toggles.TryGetValue(key, out bool on) && on;
        /// <summary>All render state is as in the source. When false, the fast path cannot be taken, because it moves everything over as it is.</summary>
        public bool KeepsRenderState => renderMode == RenderModeChoice.SameAsSource && copy == CopyState.All;
    }

    /// <summary>Applies Render Mode and Copy from Source to the model. Shared by all families, writers and PickShader only look at the model.</summary>
    internal static class RenderOptions
    {
        /// <summary>Called once after Read and before PickShader. Directly changes the model that was just read.</summary>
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

    /// <summary>One shader family. ShaderFamilies finds all subclasses with TypeCache, so it needs a constructor without parameters and must not keep state.</summary>
    internal abstract class ShaderFamily
    {
        // ── Data ──
        public abstract string Id { get; }                         // fixed code, for example "liltoon". Saved in mapping files and History, must not change
        public abstract string DisplayName { get; }                // short name in the list. A product name, not translated
        public virtual string MenuName => DisplayName;             // first level of the menu. Two families with the same one are put together (example: "VRChat Mobile")
        public abstract FamilyGroup Group { get; }
        public virtual int Order => 0;                             // from low to high within a group
        public virtual FamilyState State => FamilyState.Ready;
        public abstract IReadOnlyList<VariantInfo> Variants();     // a fixed list, includes what is not installed; ask VariantInfo.Status whether it can be used
        public VariantInfo Variant(string id) => Variants().FirstOrDefault(v => v.id == id);

        // ── Recognizing the source ──
        /// <summary>Only uses GUID and fileID and loads nothing, for the text scan of the list. Returns null when it is not its own. For a locked material, ask with the tag OriginalShaderGUID. Families with many GUIDs can use a lookup table instead.</summary>
        public virtual DetectResult MatchGuid(string guid, long fileId)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            foreach (var v in Variants())
                if (v.shaderGuid == guid && (v.shaderFileId == 0 || v.shaderFileId == fileId))
                    return new DetectResult { variant = v.id, compatKey = v.compatKey, evidence = "guid" };
            return null;
        }
        /// <summary>Full check: GUID → tag → name → property fingerprint (q11 §1.3). Returns null when it is not its own.</summary>
        public virtual DetectResult Detect(IMaterialAccess source) => MatchGuid(source.ShaderGuid, source.ShaderFileId);

        /// <summary>Used when a property has no shader to look up its flags in (shader gone, Saved). Only list those with [HDR] or [Gamma]; return None for the others, Color is converted by the normal rule.</summary>
        public virtual ShaderPropertyFlags SavedFlags(string property) => ShaderPropertyFlags.None;

        // ── Reading ──
        /// <summary>Fills in all the fields it supports. Can overwrite the whole result of the generic mapping, and must not rely on it (there is no generic mapping in phase 1).</summary>
        public abstract void Read(IMaterialAccess source, DetectResult detected, ReadResult result);

        // ── Writing ──
        /// <summary>Decides which shader to use, always called before Write and WriteNative. When options.variant has a value, it is limited to that one, but can return a more specific one (the menu says lilSSAO, it returns lilSSAO with cutout and outline);
        /// with null it starts from the normal version. Surface mode, outline, fur and refraction are all chosen by the model.
        /// When model.native is of its own family, it can also look at model.source.variant to keep differences the model does not show (tessellation, two-pass transparent).
        /// Returns null when the shader is not found; the material then counts as failed and Write is not called.</summary>
        public abstract Shader PickShader(MaterialModel model, WriteOptions options, out string variant);
        /// <summary>target is a new material made with the shader from PickShader, everything is at its default. variant is the one PickShader gave, never null. Must not read model.native.</summary>
        public abstract void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result);
        public abstract TargetCaps Caps(string variant);
        /// <summary>Right after the file was saved, for shaders whose own editor code changes a material at that moment. saved is the asset. Returns true = changed, save it once more.</summary>
        public virtual bool AfterSave(MaterialModel model, string variant, Material saved) => false;

        /// <summary>Fast path within a family. Called first when there is native and options.KeepsRenderState, the family itself decides whether the key can be used. Returns true = all written, Write is not called; false = goes through the model, and nothing must have been written by then.
        /// Default: when the key is the same as the one of the target variant, moves properties, keywords, passes, tags and queue over one by one. Families that also have to run a keyword function override it, call base first and then set result.finish.</summary>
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

    /// <summary>A family that is not done yet. Filling in the data is enough to recognize the source and give its name; it does not show up in the target menu. When it is done, change the base class to ShaderFamily.</summary>
    internal abstract class PlannedFamily : ShaderFamily
    {
        public sealed override FamilyState State => FamilyState.Planned;
        public sealed override void Read(IMaterialAccess source, DetectResult detected, ReadResult result) => throw new NotSupportedException(Id);
        public sealed override Shader PickShader(MaterialModel model, WriteOptions options, out string variant) => throw new NotSupportedException(Id);
        public sealed override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) => throw new NotSupportedException(Id);
        public sealed override TargetCaps Caps(string variant) => new TargetCaps();
    }

    /// <summary>The list of all families, nothing to register: a new subclass shows up by itself.</summary>
    internal static class ShaderFamilies
    {
        static List<ShaderFamily> s_all;

        /// <summary>Sorted by group, Order and name.</summary>
        public static IReadOnlyList<ShaderFamily> All => s_all ??= TypeCache.GetTypesDerivedFrom<ShaderFamily>().Where(t => !t.IsAbstract)
            .Select(t => (ShaderFamily)Activator.CreateInstance(t)).OrderBy(f => f.Group).ThenBy(f => f.Order).ThenBy(f => f.DisplayName, StringComparer.Ordinal).ToList();

        public static ShaderFamily Find(string id) => All.FirstOrDefault(f => f.Id == id);

        /// <summary>What the target menu lists. What is not installed or does not fit the pipeline is in it too (disabled, with the reason); what is not done yet or read-only is not.</summary>
        public static IEnumerable<(ShaderFamily family, VariantInfo variant)> Targets() =>
            from f in All where f.State == FamilyState.Ready from v in f.Variants() where v.canWrite && v.displayName != null select (f, v);

        /// <summary>For the text scan of the list. Never returns null: when nobody recognizes it, support = Unknown, and Detect checks again later when the material is loaded.</summary>
        public static DetectResult MatchGuid(string guid, long fileId) => Best(f => f.MatchGuid(guid, fileId));

        /// <summary>Full check, takes the one with the highest confidence. Never returns null.</summary>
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
