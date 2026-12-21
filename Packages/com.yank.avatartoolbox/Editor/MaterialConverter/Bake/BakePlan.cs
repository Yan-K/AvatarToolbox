using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter.Bake
{
    /// <summary>What saving and previewing have in common: collects the jobs of all materials, sorts out those that need no texture, and computes the same thing only once.</summary>
    internal abstract class BakePlanner : IBakePlan
    {
        protected enum State { Waiting, Found, Computed, Done, Plain, Failed, Deleted }

        /// <summary>One texture, for everybody who asked for it.</summary>
        protected sealed class Item
        {
            public string key;
            public BakeJob job;
            public Matrix4x4 outUv;
            public int width, height;
            public State state;
            public readonly List<BakeHandle> handles = new List<BakeHandle>();
            public readonly List<string> warnings = new List<string>();
            public Vector4 constant;
            public float hdr = 1f;
            public string error;
            public ImportInfo import;
            public string guid, path, hash;
            public string png;               // where the picture waits until it is saved
            public Item same;                // computed to the same picture as this one
        }

        readonly List<(BakeJob job, TargetSlot slot, BakeHandle handle)> _asked = new List<(BakeJob, TargetSlot, BakeHandle)>();
        readonly Dictionary<Texture, BakeDecision.Look> _looks = new Dictionary<Texture, BakeDecision.Look>();
        protected readonly List<Item> items = new List<Item>();

        public BakeHandle Request(BakeJob job, TargetSlot slot)
        {
            var handle = new BakeHandle();
            _asked.Add((job, slot ?? new TargetSlot(), handle));
            return handle;
        }

        public void Resolve()
        {
            foreach (var (job, slot, handle) in _asked)
            {
                try { Decide(job, slot, handle); }
                catch (Exception e) when (!(e is BakeShaderException)) { handle.Error = e.Message; }
            }
            _asked.Clear();
            _looks.Clear();
        }

        void Decide(BakeJob job, TargetSlot slot, BakeHandle handle)
        {
            if (job.Error != null) { handle.Error = job.Error; return; }
            if (BakeDecision.IsConstant(job, slot, out handle.Constant)) { handle.IsConstant = true; return; }
            if (BakeDecision.IsOriginal(job, slot, Look, out var original, out var remaining, out var st))
            {
                handle.Texture = original.Tex; handle.Remaining = remaining; handle.St = st;
                return;
            }
            handle.Error = BakeDecision.Problem(job) ?? (TextureStats.HasGpu ? null : Texts.T("ymcBake_noGpu"));
            if (handle.Error != null) return;
            if (!BakeDecision.MustBeTexture(job) && !BakeInput.All(job).Any() && IsPlain(job, out handle.Constant)) { handle.IsConstant = true; return; }

            var outUv = BakeDecision.Layout(job, slot, out handle.St);
            BakeDecision.Size(job, outUv, Size, out int width, out int height, out _, out bool reduced);
            var item = Describe(job, outUv, width, height);
            handle.Key = item.key;
            var known = items.FirstOrDefault(i => i.key == item.key && i.state != State.Deleted);
            if (known != null) { known.handles.Add(handle); Fill(known); return; }
            if (reduced) item.warnings.Add(BakeWarning.Reduced);
            if (BakeDecision.NeedsOneTile(job, outUv)) item.warnings.Add(BakeWarning.OneTile);
            item.handles.Add(handle);
            items.Add(item);
            Find(item);
            Fill(item);
        }

        BakeDecision.Look Look(Texture texture) => _looks.TryGetValue(texture, out var look) ? look : _looks[texture] = BakeDecision.Look.At(texture);

        /// <summary>Nothing but numbers goes in, so one pixel says it all.</summary>
        static bool IsPlain(BakeJob job, out Vector4 value)
        {
            value = Vector4.one;
            if (job.Steps.Count == 1 && job.Steps[0] is RampStep ramp)
            {
                var colors = BakeRunner.Colors(ramp, job.FixedWidth);
                if (colors.Any(c => Mathf.Max(Mathf.Abs(c.r - colors[0].r), Mathf.Abs(c.g - colors[0].g), Mathf.Abs(c.b - colors[0].b)) > 0.5f / 255f)) return false;
                value = colors[0];
                return true;
            }
            if (job.Steps.OfType<RampStep>().Any()) return false;
            using (var sources = new BakeSources(false))
            using (var runner = new BakeRunner(sources)) value = Clamped(job, BakeRunner.First(runner.Run(job, 1, 1, job.OutUv)));
            return true;
        }

        protected static Vector4 Clamped(BakeJob job, Vector4 v) => job.SplitHdr ? new Vector4(v.x, v.y, v.z, Mathf.Clamp01(v.w)) : new Vector4(Mathf.Clamp01(v.x), Mathf.Clamp01(v.y), Mathf.Clamp01(v.z), Mathf.Clamp01(v.w));

        /// <summary>Puts what is known about a texture into the handles.</summary>
        protected void Fill(Item item)
        {
            var from = item.same ?? item;
            bool first = item.same == null && item.state != State.Found;
            foreach (var handle in item.handles)
            {
                handle.Error = item.error;
                handle.IsConstant = item.state == State.Plain;
                if (handle.IsConstant) { handle.Constant = item.constant; handle.St = null; }
                handle.HdrScale = Vector3.one * item.hdr;
                handle.Reused = !first;
                first = false;
                handle.Warnings.Clear();
                handle.Warnings.AddRange(item.warnings);
                handle.Texture = item.error != null || handle.IsConstant ? null : Texture(from);
            }
        }

        protected static void Fail(Item item, string error) { item.state = State.Failed; item.error = error; Drop(item); }
        protected static void Drop(Item item) { BakeTemp.Drop(item.png); item.png = null; }

        // ── What differs ──

        protected abstract (Vector2Int file, Vector2Int imported) Size(Texture texture);
        /// <summary>Fills in the key and what the saving needs.</summary>
        protected abstract Item Describe(BakeJob job, Matrix4x4 outUv, int width, int height);
        /// <summary>Sets state to Found when there is a texture already.</summary>
        protected abstract void Find(Item item);
        protected abstract Texture Texture(Item item);
        public abstract bool Compute(Func<float, bool> progress);
        public abstract void Save();
        public abstract void Discard(ICollection<BakeHandle> used);

        static bool Counts(Item item) => item.state != State.Plain && item.state != State.Failed && item.state != State.Deleted;

        /// <summary>Textures made in this run.</summary>
        public int NewCount => items.Count(i => Counts(i) && i.state != State.Found && i.same == null);
        /// <summary>How often a texture did not have to be made, because it was there already or another material had asked for the same one.</summary>
        public int ReusedCount => items.Where(Counts).Sum(i => i.handles.Count) - NewCount;

        /// <summary>Computes the items one after the other. False = cancelled.</summary>
        protected bool Run(bool original, Func<float, bool> progress, Action<BakeRunner, Item> work)
        {
            bool Go(float done) => progress == null || progress(done);
            var todo = items.Where(i => i.state == State.Waiting).ToList();
            using (var sources = new BakeSources(original))
            using (var runner = new BakeRunner(sources))
            {
                foreach (var item in todo) sources.Expect(item.job);
                sources.Prepare(todo.Select(i => i.job));
                for (int i = 0; i < todo.Count; i++)
                {
                    if (!Go((float)i / todo.Count)) return false;
                    try { work(runner, todo[i]); }
                    catch (Exception e) when (!(e is BakeShaderException)) { Fail(todo[i], e.Message); }
                    sources.Done(todo[i].job);
                    if (original && runner.UsedImported && todo[i].error == null) todo[i].warnings.Add(BakeWarning.Imported);
                }
            }
            return Go(1f);
        }
    }

    /// <summary>Makes the textures of a conversion and saves them as PNG. The GUID of a file comes from what it was made of, so the same input finds the same file again, wherever the user has moved it. Dispose removes what was computed and not saved.</summary>
    internal sealed class BakePlan : BakePlanner, IDisposable
    {
        readonly string _folder, _fallback;
        readonly List<string> _madeFolders = new List<string>();

        /// <param name="outputFolder">They go into "Textures" in this folder. Null = beside the source: each one into the folder of the texture it is mostly made of.</param>
        /// <param name="fallbackFolder">With outputFolder = null, for textures that have no source, or one in an installed package: they go into "Textures" in this folder, for example that of the first material.</param>
        public BakePlan(string outputFolder, string fallbackFolder = "Assets") { _folder = outputFolder?.TrimEnd('/'); _fallback = fallbackFolder.TrimEnd('/'); }

        protected override (Vector2Int, Vector2Int) Size(Texture texture) => ImportedAs.Size(texture);

        protected override Item Describe(BakeJob job, Matrix4x4 outUv, int width, int height)
        {
            int Largest(string platform) { BakeDecision.Size(job, outUv, t => ImportedAs.Size(t, platform), out _, out _, out int import, out _); return import; }
            var settings = ImportInfo.For(job, Largest);
            return new Item { job = job, outUv = outUv, width = width, height = height, import = settings, key = BakeKey.Of(job, outUv, width, height, settings.ToString() + job.Asset?.Extension + job.Asset?.Content, false) };
        }

        protected override void Find(Item item)
        {
            item.guid = item.key;
            for (int i = 2; ; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(item.guid), file = string.IsNullOrEmpty(path) ? null : FileUtil.GetPhysicalPath(path);
                if (file == null || !File.Exists(file) || AssetDatabase.AssetPathToGUID(path) != item.guid) return;
                var note = BakeNote.Of(path);
                if (note != null && note.key == item.key && note.hash == (item.job.Asset == null ? BakeKey.Of(file) : BakeAsset.HashOf(path)))
                {
                    item.state = State.Found; item.path = path; item.hash = note.hash; item.hdr = note.hdr;
                    return;
                }
                // The user has painted on it. It stays, and the one that is wanted becomes a file of its own.
                item.guid = BakeKey.Md5(item.key + "#" + i);
            }
        }

        protected override Texture Texture(Item item) => item.path != null && (item.state == State.Found || item.state == State.Done) ? AssetDatabase.LoadAssetAtPath<Texture>(item.path) : null;

        public override bool Compute(Func<float, bool> progress)
        {
            BakeTemp.Clear();   // in case Unity was closed in the middle of the last one
            if (!Run(true, progress, ComputeOne)) return false;
            // Different jobs, the same picture: one file is enough.
            foreach (var item in items.Where(i => i.state == State.Computed && i.same == null))
                item.same = items.TakeWhile(i => i != item).Concat(items.Where(i => i.state == State.Found))
                    .FirstOrDefault(i => i != item && i.same == null && (i.state == State.Computed || i.state == State.Done || i.state == State.Found) && i.hash == item.hash && i.hdr == item.hdr && i.import.ToString() == item.import.ToString());
            foreach (var item in items.Where(i => i.same != null)) Drop(item);
            foreach (var item in items) Fill(item);
            return true;
        }

        static void ComputeOne(BakeRunner runner, Item item)
        {
            // Its importer does the work when it is saved.
            if (item.job.Asset != null) { item.hash = item.key; item.state = State.Computed; return; }
            RenderTexture result = null, bytes = null;
            Texture2D picture = null;
            try
            {
                result = runner.Run(item.job, item.width, item.height, item.outUv);
                if (item.job.SplitHdr)
                {
                    item.hdr = Mathf.Max(1f, BakeRunner.Highest(result));
                    if (float.IsInfinity(item.hdr)) throw new InvalidDataException(Texts.T("ymcBake_tooBright"));
                }
                bytes = runner.Encode(result, ImportInfo.IsSrgb(item.job), item.hdr);
                picture = BakeRunner.Read(bytes);
                if (BakeRunner.IsPlain(picture))
                {
                    if (!BakeDecision.MustBeTexture(item.job)) { item.constant = Clamped(item.job, BakeRunner.First(result)); item.hdr = 1f; item.state = State.Plain; return; }
                    if (picture.width > 4 || picture.height > 4) { Object.DestroyImmediate(picture); picture = BakeRunner.Read(bytes, 4, 4); }
                }
                var png = picture.EncodeToPNG();
                item.hash = BakeKey.Hex(png);
                item.png = BakeTemp.NewWaiting();   // before it is written, so that half a file is removed as well
                File.WriteAllBytes(item.png, png);
                item.state = State.Computed;
            }
            finally
            {
                runner.Free(result); runner.Free(bytes);
                if (picture != null) Object.DestroyImmediate(picture);
            }
        }

        public override void Save()
        {
            var files = new List<(Item item, BakeFile file)>();
            var taken = new HashSet<string>();
            foreach (var item in items.Where(i => i.state == State.Computed && i.same == null))
            {
                try
                {
                    var main = ImportInfo.Main(item.job);
                    string folder = Folder(main);
                    BakeStore.Ensure(folder, _madeFolders);
                    var note = new BakeNote { key = item.key, hash = item.hash, hdr = item.hdr, src = Guids(item.job) };
                    if (item.job.Asset != null) { item.path = item.job.Asset.Save(folder, Name(main, item), item.guid, note, item.width, item.height); item.guid = AssetDatabase.AssetPathToGUID(item.path); item.state = State.Done; continue; }
                    string path = BakeStore.FreePath(folder, Name(main, item), taken);
                    taken.Add(path);
                    files.Add((item, new BakeFile { path = path, guid = item.guid, png = item.png, import = item.import, note = note.ToString() }));
                }
                catch (Exception e) { Fail(item, e.Message); }
            }
            BakeStore.Write(files.Select(f => f.file).ToList());
            foreach (var (item, file) in files)
            {
                if (file.error != null) { Fail(item, file.error); continue; }
                item.path = file.path; item.guid = file.guid; item.state = State.Done; item.png = null;
            }
            foreach (var item in items.Where(i => i.same != null))
                if (item.same.error != null) Fail(item, item.same.error); else item.state = State.Done;
            foreach (var item in items) Fill(item);
        }

        string Folder(TexIn main)
        {
            if (_folder != null) return _folder + "/Textures";
            string path = main == null ? null : AssetDatabase.GetAssetPath(main.Tex);
            return path != null && path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(path).Replace('\\', '/') : _fallback + "/Textures";
        }

        static string Name(TexIn main, Item item)
        {
            string name = main == null ? "" : main.Tex.name;
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Trim().TrimStart('.');
            if (name.Length > 60) name = name.Substring(0, 60).TrimEnd();
            return (name.Length == 0 ? "" : name + "_") + item.job.Name + "_" + item.key.Substring(0, 8);
        }

        static string[] Guids(BakeJob job) =>
            BakeInput.All(job).Select(i => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(i.tex.Tex))).Where(g => !string.IsNullOrEmpty(g)).Distinct().ToArray();

        /// <summary>Deletes what this run has saved and nobody in used needs. A texture that was there before stays, and so does everything that is not from here.</summary>
        public override void Discard(ICollection<BakeHandle> used)
        {
            foreach (var item in items)
            {
                Drop(item);
                if (item.state != State.Done || item.same != null) continue;
                if (items.Any(i => (i == item || i.same == item) && i.handles.Any(used.Contains))) continue;
                if (BakeNote.Of(item.path)?.key == item.key && AssetDatabase.AssetPathToGUID(item.path) == item.guid) AssetDatabase.DeleteAsset(item.path);
                foreach (var i in items.Where(i => i == item || i.same == item)) { i.state = State.Deleted; foreach (var handle in i.handles) handle.Texture = null; }
            }
            foreach (var item in items.Where(i => i.state == State.Waiting || i.state == State.Computed)) item.state = State.Deleted;
            for (int i = _madeFolders.Count - 1; i >= 0; i--)
            {
                string folder = _madeFolders[i];
                if (AssetDatabase.IsValidFolder(folder) && !Directory.EnumerateFileSystemEntries(FileUtil.GetPhysicalPath(folder)).Any()) AssetDatabase.DeleteAsset(folder);
            }
            _madeFolders.Clear();
        }

        public void Dispose() { foreach (var item in items) Drop(item); }
    }

    /// <summary>The same textures for the preview: small, made from the imported sources, and only in memory. Writes nothing.
    /// Keep one as long as the preview is open and give it to every ConversionRun: what was computed before is used again. Dispose frees everything, so it has to happen before scripts are reloaded.</summary>
    internal sealed class BakePreview : BakePlanner, IDisposable
    {
        const int Kept = 32;
        /// <summary>From the oldest to the one used last.</summary>
        readonly List<(string key, Texture texture)> _textures = new List<(string, Texture)>();

        /// <summary>The longest side. Smaller while a slider is dragged.</summary>
        public int size;

        public BakePreview(int size = 512) { this.size = size; }

        protected override (Vector2Int, Vector2Int) Size(Texture texture)
        {
            var s = new Vector2Int(texture.width, texture.height);
            return (s, s);
        }

        protected override Item Describe(BakeJob job, Matrix4x4 outUv, int width, int height)
        {
            while (job.FixedWidth == 0 && Mathf.Max(width, height) > size) { width = Mathf.Max(4, width / 2); height = Mathf.Max(4, height / 2); if (width == 4 && height == 4) break; }
            string settings = $"preview {job.WrapU} {job.WrapV}";
            return new Item { job = job, outUv = outUv, width = width, height = height, key = BakeKey.Of(job, outUv, width, height, settings, true) };
        }

        protected override void Find(Item item)
        {
            int at = _textures.FindIndex(t => t.key == item.key);
            if (at < 0) return;
            var found = _textures[at];
            _textures.RemoveAt(at);
            if (found.texture == null) return;
            _textures.Add(found);
            item.state = State.Found;
        }

        protected override Texture Texture(Item item) => item.state == State.Found || item.state == State.Done ? _textures.FirstOrDefault(t => t.key == item.key).texture : null;

        public override bool Compute(Func<float, bool> progress)
        {
            bool done = Run(false, progress, ComputeOne);
            foreach (var item in items) Fill(item);
            return done;
        }

        void ComputeOne(BakeRunner runner, Item item)
        {
            if (item.job.Asset?.Preview() is Texture made) { _textures.Add((item.key, made)); item.state = State.Done; return; }
            RenderTexture result = null, cut = null, kept = null;
            try
            {
                result = runner.Run(item.job.Kind == OutKind.Normal && SwapsNormals ? Swapped(item.job) : item.job, item.width, item.height, item.outUv);
                // Half float holds what is above 1, so nothing is split off; what a file would cut off is cut off here too.
                if (!item.job.SplitHdr) cut = runner.Encode(result, false, 1f, true);
                bool mips = item.job.Kind != OutKind.Ramp;
                kept = new RenderTexture(new RenderTextureDescriptor(item.width, item.height, result.graphicsFormat, 0) { useMipMap = mips, autoGenerateMips = false })
                {
                    name = item.job.Name, hideFlags = HideFlags.HideAndDontSave, wrapModeU = item.job.WrapU, wrapModeV = item.job.WrapV, filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear
                };
                GpuMemory.Check(kept, item.width, item.height);
                using (GpuState.Keep())
                {
                    Graphics.Blit(cut != null ? cut : result, kept);
                    if (mips) kept.GenerateMips();
                }
                _textures.Add((item.key, kept));
                kept = null;
                item.state = State.Done;
            }
            finally
            {
                runner.Free(result); runner.Free(cut);
                if (kept != null) Delete(kept);
            }
        }

        /// <summary>Shaders for phones may expect an imported normal map as (y, y, y, x); on a desktop they also take (x, y, z, 1).</summary>
        static bool SwapsNormals
        {
            get
            {
                var group = EditorUserBuildSettings.selectedBuildTargetGroup;
                return (group == BuildTargetGroup.Android || group == BuildTargetGroup.iOS) && PlayerSettings.GetNormalMapEncoding(NamedBuildTarget.FromBuildTargetGroup(group)) == NormalMapEncoding.DXT5nm;
            }
        }

        static BakeJob Swapped(BakeJob job)
        {
            var swap = new PackStep();
            var normal = new TexIn { Job = job };
            for (int i = 0; i < 4; i++) swap.Rgba[i] = new ChannelJob { Src = normal, Weights = i == 3 ? new Vector4(1f, 0f, 0f, 0f) : new Vector4(0f, 1f, 0f, 0f) };
            var swapped = new BakeJob { Kind = OutKind.Data, Name = job.Name };
            swapped.Steps.Add(swap);
            return swapped;
        }

        public override void Save() { foreach (var item in items) Fill(item); }

        /// <summary>The end of one run. Textures stay for the next one; only the oldest that nobody uses go.</summary>
        public override void Discard(ICollection<BakeHandle> used)
        {
            var needed = new HashSet<string>(items.Where(i => i.handles.Any(used.Contains)).Select(i => i.key));
            for (int i = 0; i < _textures.Count && _textures.Count > Kept;)
            {
                if (needed.Contains(_textures[i].key)) { i++; continue; }
                Delete(_textures[i].texture);
                _textures.RemoveAt(i);
            }
            items.Clear();
        }

        public void Dispose()
        {
            foreach (var t in _textures) Delete(t.texture);
            _textures.Clear();
            items.Clear();
        }

        static void Delete(Texture texture)
        {
            if (texture == null) return;
            if (texture is RenderTexture rt) rt.Release();
            Object.DestroyImmediate(texture);
        }
    }
}
