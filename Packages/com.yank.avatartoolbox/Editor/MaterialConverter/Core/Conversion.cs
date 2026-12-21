using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    internal enum ConversionStage { Preparing, Textures, Saving, Done }

    /// <summary>Skipped = left alone, <see cref="ConversionItem.skip"/> says why (already the target, a Fake Shadow on its way to another family, or the user's choice). Saved = its file is written.
    /// Any shader is read and written, by the names of its properties when no family knows it.</summary>
    internal enum ConversionState { Waiting, Skipped, Ready, Saved, Failed, Cancelled }

    /// <summary>Why a material was left out, or what was done in place of converting it.</summary>
    internal enum SkipReason { None, SameShader, KeptFakeShadow, RemovedFakeShadow, ByUser, InModelOrPackage, ReadOnlyFile }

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
        public SkipReason skip;                                    // Skipped: why. Can be set before the run starts, the material is then left alone
        public Exception error;                                    // Failed: why
        public MaterialModel model;                                // after RenderOptions; what the target was written from
        public string variant;                                     // VariantInfo.id of the target
        public ShaderFamily family;                                // that wrote it; a target with several families chooses one for each material
        public Material result;                                    // in memory while Ready, the saved asset once Saved; otherwise null
        public bool native;                                        // copied property by property (WriteNative)
        public readonly List<(BakeRequest request, BakeHandle handle)> bakes = new List<(BakeRequest, BakeHandle)>();
        public ConversionReport report;

        internal LiveMaterialAccess target;
        internal MaterialAccess access;
        internal ReadResult read;
        internal WriteResult write;
        internal WriteOptions options;                             // the run's, with the variant this one goes to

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
        readonly ConversionTarget _target;
        readonly WriteOptions _options;
        readonly IBakePlan _plan;
        readonly IConversionOutput _output;
        readonly int _maxTextureSize;
        readonly HashSet<BakeRequest> _solids = new HashSet<BakeRequest>();
        int _next;
        bool _cancel, _computed;
        float _textures;

        /// <param name="plan">Null = no texture can be made; every request gets a handle with an error.</param>
        /// <param name="output">Null = save nothing (preview, estimate): materials stay in <see cref="ConversionItem.result"/>, in memory, until this is disposed.</param>
        /// <param name="maxTextureSize">0 = no limit of its own.</param>
        public ConversionRun(IEnumerable<ConversionItem> items, ConversionTarget target, WriteOptions options, IBakePlan plan, IConversionOutput output, int maxTextureSize = 0)
        {
            Items = items.ToList(); _target = target; _options = options; _plan = plan; _output = output; _maxTextureSize = maxTextureSize;
            if (Items.Count == 0) Stage = ConversionStage.Done;
        }

        /// <summary>Always to this family and options.variant, and never skipped as already there.</summary>
        public ConversionRun(IEnumerable<ConversionItem> items, ShaderFamily family, WriteOptions options, IBakePlan plan, IConversionOutput output, int maxTextureSize = 0)
            : this(items, new ConversionTarget { entry = new TargetEntry { id = family.Id, name = family.DisplayName }, IsKnown = family.State == FamilyState.Ready, For = _ => (family, options.variant) }, options, plan, output, maxTextureSize) { }

        public IReadOnlyList<ConversionItem> Items { get; }
        public ConversionStage Stage { get; private set; }
        /// <summary>Materials looked at in Preparing and Saving.</summary>
        public int Done => _next;
        public int Total => Items.Count;
        /// <summary>0–1 over all of the work, never goes back, 1 only when there is nothing left to wait for. The only number the window shows: as materials, <see cref="Shown"/> of <see cref="Total"/>.</summary>
        public float Progress => Stage == ConversionStage.Done ? 1f : Total == 0 ? 0f : Stage == ConversionStage.Preparing ? .3f * _next / Total : Stage == ConversionStage.Textures ? .3f + .4f * TextureProgress : .7f + .3f * _next / Total;
        public int Shown => Mathf.FloorToInt(Progress * Total);
        /// <summary>0–1, in Textures. Never goes back, also when a second round of textures is asked for.</summary>
        public float TextureProgress { get => _textures; private set => _textures = Mathf.Max(_textures, Mathf.Clamp01(value)); }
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
            if (item.skip != SkipReason.None) { item.state = ConversionState.Skipped; return; }
            var source = item.access = MaterialAccess.Open(item.source);
            // The finder shares one result between the materials of a shader: it is never changed here.
            var found = item.detected ??= ShaderFamilies.Detect(source);
            var from = found.familyId == null ? null : ShaderFamilies.Find(found.familyId);
            var reader = from ?? ShaderFamilies.Generic;
            source.SavedFlags = reader.SavedFlags;
            var variant = from?.Variant(found.variant);

            // Already what was asked for. A broken one is converted all the same: that can mend it.
            if (_target.IsAlready != null && source.Broken == BrokenKind.None && _target.IsAlready(found, source.ShaderGuid, source.ShaderFileId)) { Skip(item, SkipReason.SameShader); return; }

            item.read = new ReadResult { model = new MaterialModel { source = Describe(item, from, variant), native = source.CaptureNative(found.compatKey) } };
            var model = item.read.model;
            // The same in every shader, so no family has to think of them.
            model.surface.instancing = item.source.enableInstancing;
            model.surface.doubleSidedGI = item.source.doubleSidedGI;
            model.extra.vrcFallback = source.GetTag("VRCFallback");
            reader.Read(source, found, item.read);
            RenderOptions.Apply(item.model = item.read.model, _options);
            model = item.model;

            var (family, chosen) = _target.For(model);
            item.family = family ?? throw new ConversionException("ymcErrorNoShader");
            var options = item.options = chosen == _options.variant ? _options : _options.With(chosen);
            if (variant != null && variant.isFakeShadow && from.Id != family.Id && _options.fakeShadow != FakeShadowChoice.Convert)
            {
                Skip(item, _options.fakeShadow == FakeShadowChoice.Keep ? SkipReason.KeptFakeShadow : SkipReason.RemovedFakeShadow);
                return;
            }

            var shader = family.PickShader(model, options, out item.variant);
            if (shader == null) throw new ConversionException("ymcErrorNoShader");
            item.target = MaterialAccess.Create(shader, item.source.name);
            item.result = item.target.Material;
            // A scene that is opened meanwhile would destroy it (v1 §12.4).
            item.result.hideFlags = HideFlags.HideAndDontSave;
            item.result.enableInstancing = model.surface.instancing;
            item.result.doubleSidedGI = model.surface.doubleSidedGI;

            item.write = new WriteResult();
            item.native = options.KeepsRenderState && model.native != null && family.WriteNative(model.native, item.target, item.variant, options, item.write);
            if (item.native) item.result.globalIlluminationFlags = item.source.globalIlluminationFlags;
            else family.Write(model, item.target, item.variant, options, item.write);
            Variants(item, from, variant, family, shader);

            foreach (var request in item.write.bakes) item.bakes.Add((request, Ask(request.job, request.slot)));
            item.state = ConversionState.Ready;
        }

        static void Skip(ConversionItem item, SkipReason why) { item.skip = why; item.state = ConversionState.Skipped; }

        static ReportEntry Warning(string code, string property, params string[] args) => new ReportEntry { kind = ReportKind.Warning, code = code, property = property, args = args };

        /// <summary>What only names could tell, and the shaders nobody knows (detection.md §1.4): one line each, so the user knows to look.</summary>
        static void Variants(ConversionItem item, ShaderFamily from, VariantInfo variant, ShaderFamily family, Shader shader)
        {
            var read = item.read.report; var written = item.write.report; var found = item.detected;
            string sourceName = item.model.source.shaderName ?? "";
            if (from == null || from.State == FamilyState.Planned) read.Add(Warning("readByName", null, from?.DisplayName ?? sourceName));
            else if (found.confidence < 0.6f) read.Add(Warning("familyGuessed", null, from.DisplayName));
            if (family is GenericFamily || family.State == FamilyState.Planned) written.Add(Warning("writtenByName", null, family is GenericFamily ? shader.name : family.DisplayName));

            var target = family.Variant(item.variant);
            bool same = from == family && variant != null && target != null && family.SameGroup(variant.id, target.id);
            if (variant != null && variant.isUnknown)
            {
                read.Add(Warning("variantUnknown", null, variant.ListName ?? variant.shaderName));
                // lilToon says this itself, in one line.
                if (!same && !item.model.extra.unsupported.Any(n => n.id == "variantOwn") && item.access.ShaderName != null)
                    Own(item, ShaderProfile.Added(item.source.shader, from.Original(variant)), variant.ListName ?? variant.shaderName);
            }
            if (target != null && target.isUnknown && (variant == null || !variant.isUnknown || !same))
            {
                written.Add(Warning("variantUnknown", null, target.ListName ?? target.shaderName));
                var on = ShaderProfile.OnByDefault(shader, family.Original(target));
                if (!same && on.Count > 0 && !written.Any(e => e.code == "variantDefaultOn")) written.Add(Warning("variantDefaultOn", string.Join(", ", on), string.Join(", ", on)));
            }
            // Read by names: what went neither through the model nor over by its own name.
            if (item.model.native?.familyData is ShaderProfile profile && !item.native)
                Own(item, item.model.native.props.Where(p => !profile.Owns(p.name)).Select(p => p.name), sourceName);
        }

        /// <summary>One line for the settings of the source that the target has nowhere: those that are not at their default.</summary>
        static void Own(ConversionItem item, IEnumerable<string> names, string shader)
        {
            var native = item.model.native;
            if (native == null) return;
            var copied = item.write.copied;
            var own = names.Distinct().Where(n => !ShaderProfile.IsInternal(n) && !ShaderProfile.IsRenderState(n) && !copied.Contains(n) && native.props.Any(p => p.name == n && !p.isDefault && !p.IsEmptyTexture())).ToList();
            if (own.Count == 0) return;
            item.read.report.Add(new ReportEntry { grade = Grade.Dropped, property = string.Join(", ", own), code = "ownSettings", args = new[] { own.Count.ToString(), shader } });
        }

        static SourceInfo Describe(ConversionItem item, ShaderFamily family, VariantInfo variant)
        {
            var source = item.access; var found = item.detected;
            return new SourceInfo
            {
                materialName = item.source.name,
                shaderName = found.originalShader ?? source.ShaderName ?? variant?.shaderName ?? family?.DisplayName,
                shaderGuid = source.ShaderGuid,
                shaderFileId = source.ShaderFileId,
                familyId = family?.Id,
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
            try { if (!item.native && item.family.AfterSave(item.model, item.variant, saved)) AssetDatabase.SaveAssetIfDirty(saved); }
            catch (Exception e) { Debug.LogException(e, saved); }
        }

        static void Report(ConversionItem item)
        {
            var read = new List<ReportEntry>(item.read.report);
            var written = new List<ReportEntry>(item.write.report);
            var model = item.model;
            // A variant nobody knows that lacks what the writer expects: that was not written (detection.md §1.4).
            if (item.family?.Variant(item.variant)?.isUnknown == true)
                foreach (var entry in written)
                    if (entry.property != null && entry.grade != Grade.Dropped && item.target.Undeclared.Contains(entry.property)) { entry.grade = Grade.Dropped; entry.code = "notInTarget"; }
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
