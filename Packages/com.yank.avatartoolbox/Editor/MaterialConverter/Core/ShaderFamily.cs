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
        MaterialGlobalIlluminationFlags GlobalIllumination { get; }   // as stored, without asking the material itself (Material.globalIlluminationFlags)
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
        public string listName;                                    // its line below the family in the target list; null = displayName. Neither = no line of its own
        public string group;                                       // variants of one group share one line of the list, and a material in any of them already is there (cutout, outline, the other pipeline); null = the id
        public bool isMain;                                        // what the family's own row stands for: its group gets no line below the row
        public bool isUnknown;                                     // found in the project and in no table (detection.md §1.4): its own settings mean nothing to the converter

        public string Group => group ?? id;
        /// <summary>Null = not listed.</summary>
        public string ListName => listName ?? displayName;

        internal const string BuiltInGuid = "0000000000000000f000000000000000";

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
        public HashSet<string> copied = new HashSet<string>();     // source properties that went over under their own name (generic family); what is left of the source's own settings is reported by the conversion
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

    /// <summary>What becomes of a lilToon Fake Shadow on its way to another family.</summary>
    internal enum FakeShadowChoice { Keep, RemoveSlot, Convert }

    /// <summary>What the user chose on the settings page (ui.md §8). Everything automatic that changes the result has to have a switch here. Who has to do what when one is off is in model.md §0.4.</summary>
    internal sealed class WriteOptions
    {
        public string variant;                                     // VariantInfo.id the user chose in the menu; null = none chosen. Only PickShader looks at it, Write uses the one PickShader gives
        public bool mapOnly;                                       // Mode is Map Only: textures and render state, everything else at the shader's defaults (MapOnly). Write then gets a model without numbers; only a finish that brings some of its own has to look at this

        // ── RenderOptions.Apply changes the model for these first, writers do not look at them ──
        public RenderModeChoice renderMode = RenderModeChoice.SameAsSource;
        public CopyState copy = CopyState.All;

        // ── Writers look at these, always ask with CanBake ──
        public bool allowBake = true;                              // Create Textures. false = makes no texture at all, bakeKinds has no effect
        public BakeKinds bakeKinds = BakeKinds.All;
        public bool avatarSafeLight;                               // false = as in the source; true = when the source has no lower and upper limit for brightness, the writer fills in the safe values of its own family and switches off vertex lights
        public Dictionary<string, bool> toggles = new Dictionary<string, bool>();  // the family's own switches, the UI fills in all of them every time; not listed = false. For example "vrc.toonlit.bakeShade"

        public int mobileMaxSize = 1024;                           // Max Size of the textures for the mobile shaders of VRChat

        // ── Handled by the conversion, writers do not look at these ──
        public FakeShadowChoice fakeShadow;                        // no effect when the target is the same family (lilToon). RemoveSlot: the slots go from renderers that got new materials, never when the originals are replaced
        public bool removeFakeShadowSlots => fakeShadow == FakeShadowChoice.RemoveSlot;

        public bool CanBake(BakeKinds kind) => allowBake && (bakeKinds & kind) != 0;
        public bool Toggle(string key) => toggles.TryGetValue(key, out bool on) && on;
        /// <summary>The same for another variant: a target with several families chooses one for each material.</summary>
        internal WriteOptions With(string chosen) { var o = (WriteOptions)MemberwiseClone(); o.variant = chosen; return o; }
        /// <summary>All render state is as in the source. When false, the fast path cannot be taken, because it moves everything over as it is; so it is in Map Only.</summary>
        public bool KeepsRenderState => !mapOnly && renderMode == RenderModeChoice.SameAsSource && copy == CopyState.All;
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
                s.alphaToMask = s.alphaToMaskUnset = false;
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
        public abstract IReadOnlyList<VariantInfo> Variants();     // a fixed list, includes what is not installed; ask VariantInfo.Status whether it can be used. The target list uses Discover
        /// <summary>Of the table, of what Discover found, or a shader this family recognizes by its name and properties. Null when none of them has this id.</summary>
        public VariantInfo Variant(string id) => id == null ? null : Variants().FirstOrDefault(v => v.id == id) ?? ShaderFamilies.Installed(this).FirstOrDefault(v => v.id == id) ?? ShaderFamilies.Unlisted(this, id);

        // ── What is in this project (detection.md §1) ──

        /// <summary>Properties only shaders of this family declare. ShaderIndex looks for them in the text of every .shader file and keeps their display names.</summary>
        public virtual IReadOnlyList<string> Marks => Array.Empty<string>();

        /// <summary>A shader that is in no table: its data when it is of this family, otherwise null. mark gives the display name of a property of <see cref="Marks"/>, "" when it has none, and null when the shader does not declare it (or that is not known yet).
        /// Fill in what only the family knows (listName, group, canWrite, pipelines, compatKey); the id is the shader's name, and the rest is filled in by the caller. A name starting with Hidden/ is recognized, but never listed.</summary>
        public virtual VariantInfo Recognize(string shader, Func<string, string> mark) => null;

        /// <summary>The variants that are in this project: those of the table that are installed, and the shaders <see cref="Recognize"/> knows. Loads nothing. Ask through <see cref="ShaderFamilies.Installed"/>, which keeps the result until the project changes.</summary>
        public virtual IEnumerable<VariantInfo> Discover(ShaderIndex shaders)
        {
            var table = Variants();
            foreach (var v in table) if (shaders.Has(v)) yield return v;
            var guids = new HashSet<string>(table.Where(v => v.shaderGuid != null).Select(v => v.shaderGuid));
            var names = new HashSet<string>(table.Where(v => v.shaderName != null).Select(v => v.shaderName));
            foreach (var entry in shaders.Shaders)
            {
                if (entry.guid != null && guids.Contains(entry.guid) || names.Contains(entry.name)) continue;
                var found = Recognize(entry.name, entry.Mark);
                if (found != null) yield return ShaderFamilies.Complete(found, entry.name, entry.guid, entry.fileId);
            }
        }

        /// <summary>The shader of this family an unknown variant was made from, to tell what that adds. Null = not known, or not installed.</summary>
        public virtual Shader Original(VariantInfo variant) => null;

        /// <summary>A material of the one is already of the other: they share a line of the target list.</summary>
        public virtual bool SameGroup(string a, string b) => a == b || a != null && b != null && Variant(a)?.Group is string x && x == Variant(b)?.Group;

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
        /// <summary>Full check: GUID → tag → name → property fingerprint (q11 §1.3). Returns null when it is not its own.
        /// Default: GUID, then the name of a shader in the table, then <see cref="Recognize"/>: by properties .9, by the saved values of a material whose shader is gone .6.</summary>
        public virtual DetectResult Detect(IMaterialAccess source)
        {
            var found = MatchGuid(source.ShaderGuid, source.ShaderFileId);
            if (found != null) return found;
            string name = source.ShaderName;
            var v = name == null ? null : Variants().FirstOrDefault(x => x.shaderName == name);
            if (v != null) return new DetectResult { variant = v.id, compatKey = v.compatKey, evidence = "name" };
            return Recognized(source);
        }

        /// <summary>What <see cref="Recognize"/> says of the shader of a material.</summary>
        protected DetectResult Recognized(IMaterialAccess source)
        {
            string name = source.ShaderName;
            var shader = name == null ? null : source.Material.shader;
            var v = Recognize(name ?? "", p => shader != null ? ShaderProfile.Mark(shader, p) : source.Has(p) ? "" : null);
            if (v == null) return null;
            // The values of a material are kept when it gets another shader, so they say less than a shader's own properties.
            return new DetectResult { variant = name == null ? null : Variant(name)?.id, compatKey = v.compatKey, confidence = name == null ? 0.6f : 0.9f, evidence = name == null ? "fingerprint" : "property" };
        }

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
        /// <summary>target is a new material made with the shader from PickShader, everything is at its default. variant is the one PickShader gave, never null. Must not read model.native (only the generic family does, for properties of the same name).</summary>
        public abstract void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result);
        /// <summary>Called after finish, only when the model has no emission that gives light. Writes one that gives none now, so that what lights it later finds its texture and color. The look must not change. False = no place for it.</summary>
        public virtual bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => false;
        public abstract TargetCaps Caps(string variant);
        /// <summary>Map Only: whether this number or color stays as Write left it (true) or goes back to the shader's default (false). Null = as <see cref="MapOnly"/> finds by itself: render state stays, and what a texture made Write change to a switch, a choice, 0 or 1, or from black to a color.
        /// Only for exceptions, like a strength that is 0 by default and gets something in between.</summary>
        public virtual bool? KeepsInMapOnly(string property) => null;
        /// <summary>Right after the file was saved, for shaders whose own editor code changes a material at that moment. saved is the asset. Returns true = changed, save it once more.</summary>
        public virtual bool AfterSave(MaterialModel model, string variant, Material saved) => false;
        /// <summary>Once per conversion, after the materials went onto the objects (copies put on them, or the originals replaced), for families that set up the scene.
        /// renderers = the objects that use this family's saved materials. Must leave everything else alone; throwing is reported, not passed on.</summary>
        public virtual void AfterAssign(IReadOnlyList<Renderer> renderers, WriteOptions options) { }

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

    /// <summary>A family that has no reader and writer of its own yet. Filling in the data is enough to recognize the source, to give its name and to list its shaders; reading and writing go through the generic family, by the names of the properties.
    /// When it is done, change the base class to ShaderFamily.</summary>
    internal abstract class PlannedFamily : ShaderFamily
    {
        public sealed override FamilyState State => FamilyState.Planned;
        public sealed override void Read(IMaterialAccess source, DetectResult detected, ReadResult result) => ShaderFamilies.Generic.Read(source, detected, result);

        /// <summary>The one asked for, or of its group the one that fits the pipeline; without a choice the first of the table that fits, then the first that is there.</summary>
        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            var asked = Variant(options.variant);
            var all = Variants().Concat(ShaderFamilies.Installed(this)).Where(v => v.canWrite && !v.isFakeShadow).Distinct().ToList();
            var candidates = asked == null ? all : new[] { asked }.Concat(all.Where(v => v.Group == asked.Group)).ToList();
            var now = ActivePipeline.Current;
            foreach (var v in candidates.Where(v => now == PipelineMask.None || (v.pipelines & now) != 0).Concat(candidates))
            {
                var shader = v.Load();
                if (shader != null) { variant = v.id; return shader; }
            }
            variant = null;
            return null;
        }

        public sealed override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result) => ShaderFamilies.Generic.Write(model, target, GenericFamily.IdOf(target.Material.shader), options, result);
        public sealed override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant) => ShaderFamilies.Generic.WriteDarkEmission(dark, target, GenericFamily.IdOf(target.Material.shader));
        public sealed override TargetCaps Caps(string variant) => ShaderFamilies.Generic.Caps(GenericFamily.IdOf(Variant(variant)?.Load()));
    }

    /// <summary>The list of all families, nothing to register: a new subclass shows up by itself.</summary>
    internal static class ShaderFamilies
    {
        static List<ShaderFamily> s_all;
        static GenericFamily s_generic;

        /// <summary>Sorted by group, Order and name. Without the generic family, which is no family of its own.</summary>
        public static IReadOnlyList<ShaderFamily> All => s_all ??= TypeCache.GetTypesDerivedFrom<ShaderFamily>().Where(t => !t.IsAbstract && t != typeof(GenericFamily))
            .Select(t => (ShaderFamily)Activator.CreateInstance(t)).OrderBy(f => f.Group).ThenBy(f => f.Order).ThenBy(f => f.DisplayName, StringComparer.Ordinal).ToList();

        /// <summary>Reads and writes any shader by the names of its properties. Never wins over a family.</summary>
        public static GenericFamily Generic => s_generic ??= new GenericFamily();

        public static ShaderFamily Find(string id) => id == GenericFamily.FamilyId ? Generic : All.FirstOrDefault(f => f.Id == id);

        /// <summary>What the target menu lists. What is not installed or does not fit the pipeline is in it too (disabled, with the reason); what is not done yet or read-only is not.</summary>
        public static IEnumerable<(ShaderFamily family, VariantInfo variant)> Targets() =>
            from f in All where f.State == FamilyState.Ready from v in f.Variants() where v.canWrite && v.displayName != null select (f, v);

        /// <summary>For the text scan of the list. Never returns null: when nobody recognizes it, support = Unknown, and Detect checks again later when the material is loaded.</summary>
        public static DetectResult MatchGuid(string guid, long fileId) => Best(f => f.MatchGuid(guid, fileId));

        /// <summary>Full check, takes the one with the highest confidence. Never returns null: familyId null = nobody knows it, the generic family reads it.</summary>
        public static DetectResult Detect(IMaterialAccess source) => Best(f => f.Detect(source));

        static DetectResult Best(Func<ShaderFamily, DetectResult> ask) => Best(All, ask);

        /// <summary>The highest confidence. At equal confidence a GUID match beats any other, then a family of this tool beats one from another assembly (a test's), then the first in order.</summary>
        internal static DetectResult Best(IEnumerable<ShaderFamily> families, Func<ShaderFamily, DetectResult> ask)
        {
            DetectResult best = null;
            int bestRank = -1;
            foreach (var f in families)
            {
                var d = ask(f);
                if (d == null) continue;
                int rank = (d.evidence == "guid" ? 2 : 0) + (f.GetType().Assembly == typeof(ShaderFamily).Assembly ? 1 : 0);
                if (best != null && (d.confidence < best.confidence || d.confidence == best.confidence && rank <= bestRank)) continue;
                d.familyId = f.Id;
                d.support = f.State == FamilyState.Planned ? SourceSupport.Planned : SourceSupport.Supported;
                best = d; bestRank = rank;
            }
            return best ?? new DetectResult { support = SourceSupport.Unknown, confidence = 0f };
        }

        // ── What is in the project, kept until it changes ──

        static readonly Dictionary<ShaderFamily, IReadOnlyList<VariantInfo>> s_installed = new Dictionary<ShaderFamily, IReadOnlyList<VariantInfo>>();
        static readonly Dictionary<(ShaderFamily, string), VariantInfo> s_unlisted = new Dictionary<(ShaderFamily, string), VariantInfo>();
        static (int version, PipelineMask pipeline) s_state = (-1, PipelineMask.None);

        static void Check()
        {
            var now = (ShaderIndex.Version, ActivePipeline.Current);
            if (now == s_state) return;
            s_state = now; s_installed.Clear(); s_unlisted.Clear();
        }

        /// <summary><see cref="ShaderFamily.Discover"/>, once for each change of the project or the pipeline.</summary>
        public static IReadOnlyList<VariantInfo> Installed(ShaderFamily family)
        {
            Check();
            if (s_installed.TryGetValue(family, out var found)) return found;
            // Variant() of the family may ask while it is worked out.
            s_installed[family] = Array.Empty<VariantInfo>();
            return s_installed[family] = family.Discover(ShaderIndex.Current).ToList();
        }

        /// <summary>A shader of that name that the family recognizes, though the index has not read its file yet. Loads it, the material that asks has it loaded anyway.</summary>
        internal static VariantInfo Unlisted(ShaderFamily family, string id)
        {
            Check();
            if (s_unlisted.TryGetValue((family, id), out var known)) return known;
            var entry = ShaderIndex.Current.Find(id);
            var shader = entry == null ? null : Shader.Find(id);
            var v = shader == null ? null : family.Recognize(shader.name, p => ShaderProfile.Mark(shader, p));
            if (v != null)
            {
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string guid, out long fileId);
                v = Complete(v, shader.name, string.IsNullOrEmpty(guid) ? null : guid, fileId);
            }
            return s_unlisted[(family, id)] = v;
        }

        /// <summary>What every recognized shader has.</summary>
        internal static VariantInfo Complete(VariantInfo v, string name, string guid, long fileId)
        {
            v.id ??= name; v.shaderName = name; v.shaderGuid ??= guid; if (v.shaderGuid == guid) v.shaderFileId = fileId; v.isUnknown = true;
            if (name.StartsWith("Hidden/", StringComparison.Ordinal)) v.displayName = v.listName = null;
            return v;
        }
    }
}
