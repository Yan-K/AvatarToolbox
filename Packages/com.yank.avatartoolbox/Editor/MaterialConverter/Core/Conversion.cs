using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    internal enum ConversionStage { Preparing, Textures, Saving, Done }

    /// <summary>Skipped = a Fake Shadow on its way to another family: that slot stays, or is removed (<see cref="WriteOptions.removeFakeShadowSlots"/>). Saved = its file is written.</summary>
    internal enum ConversionState { Waiting, Unsupported, Skipped, Ready, Saved, Failed, Cancelled }

    /// <summary>Something the tool itself found wrong. Its text is always in the language of now; those of Unity and the system stay as they are.</summary>
    internal sealed class ConversionException : Exception
    {
        readonly string _key;
        public ConversionException(string key) { _key = key; }
        public override string Message => Texts.T(_key);
    }

    /// <summary>One material of a conversion, and what became of it.</summary>
    internal sealed class ConversionItem
    {
        public readonly Material source;
        public DetectResult detected;                              // set before: the user's choice. Otherwise found by asking the families
        public ConversionState state;
        public Exception error;                                    // Failed: why
        public MaterialModel model;                                // after RenderOptions; what the target was written from
        public string variant;                                     // VariantInfo.id of the target
        public Material result;                                    // in memory while Ready, the saved asset once Saved; otherwise null
        public bool native;                                        // copied property by property (WriteNative)
        public readonly List<(BakeRequest request, BakeHandle handle)> bakes = new List<(BakeRequest, BakeHandle)>();
        public ConversionReport report;

        internal LiveMaterialAccess target;
        internal MaterialAccess access;
        internal ReadResult read;
        internal WriteResult write;

        public ConversionItem(Material source) { this.source = source; }
    }

    /// <summary>Where finished materials go: a copy, or over the original.</summary>
    internal interface IConversionOutput
    {
        /// <summary>Writes <see cref="ConversionItem.result"/> to the project and returns the asset: the same object, or another one that took its values over. Throws when it can't, and then leaves nothing behind.</summary>
        Material Save(ConversionItem item);
    }

    /// <summary>The conversion, in steps small enough for a window to draw between them. Until the first file is saved the project does not change; cancelled before that, nothing has happened.</summary>
    internal sealed class ConversionRun : IDisposable
    {
        readonly ShaderFamily _family;
        readonly WriteOptions _options;
        readonly IBakePlan _plan;
        readonly IConversionOutput _output;
        readonly int _maxTextureSize;
        readonly HashSet<BakeRequest> _solids = new HashSet<BakeRequest>();
        int _next;
        bool _cancel, _computed;

        /// <param name="plan">Null = no texture can be made; every request gets a handle with an error.</param>
        /// <param name="output">Null = save nothing (preview, estimate): materials stay in <see cref="ConversionItem.result"/>, in memory, until this is disposed.</param>
        /// <param name="maxTextureSize">0 = no limit of its own.</param>
        public ConversionRun(IEnumerable<ConversionItem> items, ShaderFamily family, WriteOptions options, IBakePlan plan, IConversionOutput output, int maxTextureSize = 0)
        {
            Items = items.ToList(); _family = family; _options = options; _plan = plan; _output = output; _maxTextureSize = maxTextureSize;
            if (Items.Count == 0) Stage = ConversionStage.Done;
        }

        public IReadOnlyList<ConversionItem> Items { get; }
        public ConversionStage Stage { get; private set; }
        /// <summary>Materials looked at in Preparing and Saving.</summary>
        public int Done => _next;
        public int Total => Items.Count;
        /// <summary>0–1, in Textures.</summary>
        public float TextureProgress { get; private set; }
        public bool Cancelled { get; private set; }
        /// <summary>Called while textures are computed, which is one long step: draw a progress bar; return false to cancel.</summary>
        public Func<ConversionRun, bool> OnTextureProgress;

        /// <summary>Takes effect at the next step. What is saved by then stays.</summary>
        public void Cancel() => _cancel = true;

        /// <summary>Does the next piece: one material, or the textures. Returns false when all is done.</summary>
        public bool Step()
        {
            if (Stage == ConversionStage.Done) return false;
            if (_cancel) { End(true); return false; }
            switch (Stage)
            {
                case ConversionStage.Preparing:
                    Guarded(Items[_next++], Prepare);
                    if (_next == Items.Count) { _next = 0; Stage = ConversionStage.Textures; }
                    break;
                case ConversionStage.Textures:
                    if (!_computed)
                    {
                        if (!Compute()) { End(true); return false; }
                        _computed = true;
                        break;
                    }
                    WithPlan(plan => plan.Save());
                    foreach (var item in Items) if (item.state == ConversionState.Ready) Guarded(item, Apply);
                    Stage = ConversionStage.Saving;
                    SkipToReady();
                    break;
                case ConversionStage.Saving:
                    Guarded(Items[_next++], Finish);
                    SkipToReady();
                    break;
            }
            if (Stage == ConversionStage.Saving && _next == Items.Count) End(false);
            return Stage != ConversionStage.Done;
        }

        public void RunToEnd() { while (Step()) { } }

        /// <summary>Goes as far as it can without making a texture: the reports are there, and the plan knows how many textures would be new and reused. Step goes on from here.</summary>
        public void Estimate()
        {
            while (Stage == ConversionStage.Preparing && Step()) { }
            if (Stage != ConversionStage.Textures || _computed) return;
            WithPlan(plan => plan.Resolve());
            foreach (var item in Items) if (item.state == ConversionState.Ready) Report(item);
        }

        /// <summary>Destroys the materials that are only in memory. A run that has not ended is cancelled.</summary>
        public void Dispose()
        {
            if (Stage != ConversionStage.Done) End(true);
            foreach (var item in Items) DestroyResult(item);
            LiveMaterialAccess.DropCopy();
        }

        // ── One material: read it and write the new one in memory ──

        void Prepare(ConversionItem item)
        {
            var source = item.access = MaterialAccess.Open(item.source);
            var found = item.detected ??= ShaderFamilies.Detect(source);
            var from = found.familyId == null ? null : ShaderFamilies.Find(found.familyId);
            // A guess below 0.6 is not good enough to go by: the user has to say what it is.
            if (from == null || from.State == FamilyState.Planned || found.confidence < 0.6f) { item.state = ConversionState.Unsupported; return; }
            source.SavedFlags = from.SavedFlags;

            var variant = found.variant == null ? null : from.Variant(found.variant);
            if (variant != null && variant.isFakeShadow && from.Id != _family.Id) { item.state = ConversionState.Skipped; return; }

            item.read = new ReadResult { model = new MaterialModel { source = Describe(item, from, variant), native = source.CaptureNative(found.compatKey) } };
            var model = item.read.model;
            // The same in every shader, so no family has to think of them.
            model.surface.instancing = item.source.enableInstancing;
            model.surface.doubleSidedGI = item.source.doubleSidedGI;
            model.extra.vrcFallback = source.GetTag("VRCFallback");
            from.Read(source, found, item.read);
            RenderOptions.Apply(item.model = item.read.model, _options);
            model = item.model;

            var shader = _family.PickShader(model, _options, out item.variant);
            if (shader == null) throw new ConversionException("ymcErrorNoShader");
            item.target = MaterialAccess.Create(shader, item.source.name);
            item.result = item.target.Material;
            // A scene that is opened meanwhile would destroy it (v1 §12.4).
            item.result.hideFlags = HideFlags.HideAndDontSave;
            item.result.enableInstancing = model.surface.instancing;
            item.result.doubleSidedGI = model.surface.doubleSidedGI;

            item.write = new WriteResult();
            item.native = _options.KeepsRenderState && model.native != null && _family.WriteNative(model.native, item.target, item.variant, _options, item.write);
            if (item.native) item.result.globalIlluminationFlags = item.source.globalIlluminationFlags;
            else _family.Write(model, item.target, item.variant, _options, item.write);

            foreach (var request in item.write.bakes) item.bakes.Add((request, Ask(request.job, request.slot)));
            item.state = ConversionState.Ready;
        }

        static SourceInfo Describe(ConversionItem item, ShaderFamily family, VariantInfo variant)
        {
            var source = item.access; var found = item.detected;
            return new SourceInfo
            {
                materialName = item.source.name,
                shaderName = found.originalShader ?? source.ShaderName ?? variant?.shaderName ?? family.DisplayName,
                shaderGuid = source.ShaderGuid,
                shaderFileId = source.ShaderFileId,
                familyId = family.Id,
                variant = found.variant,
                confidence = found.confidence,
                evidence = found.evidence,
                parentMaterialGuid = source.ParentGuid,
                broken = source.Broken,
                locked = found.originalShader != null,
                gammaProject = PropertyEncoding.IsGammaProject
            };
        }

        BakeHandle Ask(BakeJob job, TargetSlot slot)
        {
            if (_plan == null) return new BakeHandle { Error = Texts.T("ymcErrorNoTexture") };
            if (_maxTextureSize > 0) job.MaxSize = Mathf.Min(job.MaxSize, _maxTextureSize);
            return _plan.Request(job, slot);
        }

        // ── The textures of all materials ──

        /// <summary>False = cancelled.</summary>
        bool Compute()
        {
            bool go = true;
            WithPlan(plan =>
            {
                do
                {
                    plan.Resolve();
                    go = plan.Compute(progress => { TextureProgress = progress; return !_cancel && (OnTextureProgress == null || OnTextureProgress(this)); });
                }
                while (go && AskSolids());
            });
            return go && !_cancel;
        }

        /// <summary>A job that comes out as one plain value makes no texture. Without an apply there is nobody to write that value into a property, so a plain texture is made after all.</summary>
        bool AskSolids()
        {
            bool asked = false;
            foreach (var item in Items)
            {
                if (item.state != ConversionState.Ready) continue;
                for (int i = 0; i < item.bakes.Count; i++)
                {
                    var (request, handle) = item.bakes[i];
                    if (request.apply != null || !handle.IsConstant || handle.Error != null || !_solids.Add(request)) continue;
                    var v = handle.Constant;
                    item.bakes[i] = (request, Ask(BakeJobs.Solid(new ColorValue(v.x, v.y, v.z), v.w), request.slot));
                    asked = true;
                }
            }
            return asked;
        }

        static void Apply(ConversionItem item)
        {
            foreach (var (request, handle) in item.bakes)
            {
                if (request.apply != null) { request.apply(item.target, handle); continue; }
                if (handle.Error != null || handle.Texture == null) continue;
                item.target.SetBaked(request.targetProperty, handle.Texture);
                if (handle.St is Vector4 st) item.target.SetTiling(request.targetProperty, new Vector2(st.x, st.y), new Vector2(st.z, st.w));
            }
        }

        /// <summary>Something wrong with the plan as a whole takes the materials that wait for textures with it; the others go on.</summary>
        void WithPlan(Action<IBakePlan> use)
        {
            if (_plan == null || !Items.Any(i => i.state == ConversionState.Ready && i.bakes.Count > 0)) return;
            try { use(_plan); }
            catch (Exception e) { foreach (var item in Items) if (item.state == ConversionState.Ready && item.bakes.Count > 0) Fail(item, e); }
        }

        // ── Saving, one by one ──

        void Finish(ConversionItem item)
        {
            // From here on it belongs to whoever saves it.
            item.result.hideFlags = HideFlags.None;
            item.write.finish?.Invoke(item.target);
            Report(item);
            if (_output == null) return;
            var made = item.result;
            var saved = _output.Save(item);
            if (saved == null) throw new ConversionException("ymcErrorNotSaved");
            item.result = saved;
            item.state = ConversionState.Saved;
            if (saved != made && !EditorUtility.IsPersistent(made)) UnityEngine.Object.DestroyImmediate(made);
            // The file is complete without this, so a mistake here does not undo it.
            try { if (!item.native && _family.AfterSave(item.model, item.variant, saved)) AssetDatabase.SaveAssetIfDirty(saved); }
            catch (Exception e) { Debug.LogException(e, saved); }
        }

        static void Report(ConversionItem item)
        {
            var read = new List<ReportEntry>(item.read.report);
            var written = new List<ReportEntry>(item.write.report);
            var model = item.model;
            if (item.native)
            {
                foreach (var p in model.native.props) if (p.textureGuid != null) read.Add(GoneTexture(p.name, p.textureGuid));
            }
            else
            {
                foreach (var gone in item.access.MissingTextures) read.Add(GoneTexture(gone.Key, gone.Value));
                foreach (var note in model.extra.unsupported) read.Add(new ReportEntry { grade = Grade.Dropped, property = note.property, code = "unsupported", args = new[] { note.id } });
            }
            // A writer that has more to say about a texture than this adds its own entry.
            foreach (var (request, handle) in item.bakes)
            {
                foreach (string code in handle.Warnings) written.Add(new ReportEntry { kind = ReportKind.Warning, field = request.field, index = request.index, property = request.targetProperty, code = code });
                if (item.write.report.Any(e => e.property == request.targetProperty && e.field == request.field && e.index == request.index)) continue;
                var entry = new ReportEntry { field = request.field, index = request.index, property = request.targetProperty };
                if (handle.Error != null) { entry.grade = Grade.Dropped; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }
                else if (handle.IsConstant || handle.Remaining != null) entry.code = "textureKept";
                else { entry.grade = Grade.Baked; entry.code = handle.Reused ? "textureReused" : "textureNew"; }
                written.Add(entry);
            }
            item.report = ConversionReport.Merge(model.source, read, written, item.native);
        }

        static ReportEntry GoneTexture(string property, string guid) => new ReportEntry { kind = ReportKind.Warning, property = property, code = "textureMissing", args = new[] { guid } };

        // ── The end, and what can go wrong ──

        void SkipToReady() { while (_next < Items.Count && Items[_next].state != ConversionState.Ready) _next++; }

        void End(bool cancelled)
        {
            Stage = ConversionStage.Done;
            Cancelled = cancelled;
            var used = new List<BakeHandle>();
            foreach (var item in Items)
            {
                if (cancelled && (item.state == ConversionState.Waiting || item.state == ConversionState.Ready)) { item.state = ConversionState.Cancelled; DestroyResult(item); }
                if (item.state == ConversionState.Saved || item.state == ConversionState.Ready) used.AddRange(item.bakes.Select(b => b.handle));
            }
            if (_plan != null && Items.Any(i => i.bakes.Count > 0)) _plan.Discard(used);
        }

        static void Guarded(ConversionItem item, Action<ConversionItem> work)
        {
            try { work(item); }
            catch (Exception e) { Fail(item, e); }
        }

        static void Fail(ConversionItem item, Exception e)
        {
            item.state = ConversionState.Failed;
            item.error = e;
            DestroyResult(item);
        }

        static void DestroyResult(ConversionItem item)
        {
            if (item.result == null || EditorUtility.IsPersistent(item.result)) return;
            UnityEngine.Object.DestroyImmediate(item.result);
            item.result = null;
        }
    }
}
