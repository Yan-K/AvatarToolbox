using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter.Bake
{
    /// <summary>What drawing changes for the whole editor. Put back when this is disposed.</summary>
    internal readonly struct GpuState : IDisposable
    {
        readonly RenderTexture _active;
        readonly bool _srgbWrite, _async;

        GpuState(RenderTexture active, bool srgbWrite, bool async) { _active = active; _srgbWrite = srgbWrite; _async = async; }

        public static GpuState Keep()
        {
            var state = new GpuState(RenderTexture.active, GL.sRGBWrite, ShaderUtil.allowAsyncCompilation);
            GL.sRGBWrite = false;
            ShaderUtil.allowAsyncCompilation = false;
            return state;
        }

        public void Dispose()
        {
            RenderTexture.active = _active;
            GL.sRGBWrite = _srgbWrite;
            ShaderUtil.allowAsyncCompilation = _async;
        }
    }

    /// <summary>Render textures that really exist. Without memory for one Unity only logs an error, and what is drawn into it is lost.</summary>
    internal static class GpuMemory
    {
        /// <summary>Give it back with RenderTexture.ReleaseTemporary.</summary>
        public static RenderTexture Temporary(int width, int height, GraphicsFormat format, bool mips = false)
        {
            // Larger than the GPU can have: Unity 6000.0 says it made one, and makes none or a smaller one.
            var rt = Mathf.Max(width, height) <= SystemInfo.maxTextureSize && Fits(width, height, format, mips, SystemInfo.graphicsMemorySize) ? RenderTexture.GetTemporary(new RenderTextureDescriptor(width, height, format, 0) { useMipMap = mips, autoGenerateMips = false }) : null;
            try { Check(rt, width, height); }
            catch { if (rt != null) RenderTexture.ReleaseTemporary(rt); throw; }
            return rt;
        }

        public static void Check(RenderTexture rt, int width, int height)
        {
            if (rt == null || !rt.IsCreated() && !rt.Create() || rt.width != width || rt.height != height) throw new InvalidOperationException(Texts.T("ymcBake_gpuMemory", width, height));
        }

        /// <summary>Above 4096 a single one takes half a gigabyte, and what is read is there at the same time (q12 §2.5).</summary>
        internal static bool Fits(int width, int height, GraphicsFormat format, bool mips, int megabytes)
        {
            if (Mathf.Max(width, height) <= 4096 || megabytes <= 0) return true;
            long bytes = (long)width * height * GraphicsFormatUtility.GetBlockSize(format);
            if (mips) bytes += bytes / 3;
            return 2 * bytes <= (long)megabytes << 20;
        }
    }

    /// <summary>What the importer makes of a texture on a computer, taken from its settings. The one that is loaded is for the platform the editor is set to now, and what is made from it must not depend on that (q12 §6.3).</summary>
    internal static class ImportedAs
    {
        const string Desktop = "Standalone";

        static TextureImporter Of(Texture texture) => AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) as TextureImporter;

        /// <summary>What a platform uses: its own settings, or those for all. Null = those for all.</summary>
        static TextureImporterPlatformSettings On(TextureImporter ti, string platform)
        {
            var own = platform == null ? null : ti.GetPlatformTextureSettings(platform);
            return own != null && own.overridden ? own : ti.GetDefaultPlatformTextureSettings();
        }

        /// <summary>How large it is in its file, and imported for a platform. Where that can't be told, as it is loaded.</summary>
        public static (Vector2Int file, Vector2Int imported) Size(Texture texture, string platform = Desktop)
        {
            var loaded = new Vector2Int(texture.width, texture.height);
            var ti = Of(texture);
            if (ti == null || ti.textureShape != TextureImporterShape.Texture2D) return (loaded, loaded);
            ti.GetSourceTextureWidthAndHeight(out int width, out int height);
            if (width <= 0 || height <= 0) return (loaded, loaded);
            var imported = Limited(Side(width, ti.npotScale), Side(height, ti.npotScale), On(ti, platform).maxTextureSize);
            return (Vector2Int.Max(imported, new Vector2Int(width, height)), imported);
        }

        static int Side(int pixels, TextureImporterNPOTScale scale) =>
            scale == TextureImporterNPOTScale.ToNearest ? Mathf.ClosestPowerOfTwo(pixels) : scale == TextureImporterNPOTScale.ToLarger ? Mathf.NextPowerOfTwo(pixels)
                : scale == TextureImporterNPOTScale.ToSmaller ? Mathf.NextPowerOfTwo(pixels + 1) / 2 : pixels;

        internal static Vector2Int Limited(int width, int height, int most)
        {
            int longest = Mathf.Max(width, height);
            return most <= 0 || longest <= most ? new Vector2Int(width, height)
                : new Vector2Int(Mathf.Max(1, Mathf.RoundToInt((float)width * most / longest)), Mathf.Max(1, Mathf.RoundToInt((float)height * most / longest)));
        }

        static bool IsPicture(TextureImporter ti) => ti.textureType == TextureImporterType.Default || ti.textureType == TextureImporterType.Sprite || ti.textureType == TextureImporterType.GUI;

        /// <summary>The channels the chosen format has no room for, 1 for each: a shader gets 0 there, and 1 as alpha. None where Unity chooses the format, as it then keeps what is in the file.</summary>
        public static Vector4 Lacks(TextureImporter ti) => IsPicture(ti) ? Lacks(On(ti, Desktop).format) : Vector4.zero;

        internal static Vector4 Lacks(TextureImporterFormat format)
        {
            if ((int)format <= 0 || format == TextureImporterFormat.Alpha8) return Vector4.zero;
            var held = GraphicsFormatUtility.GetGraphicsFormat((TextureFormat)(int)format, false);
            if (held == GraphicsFormat.None || HasRoomForAlpha(held)) return Vector4.zero;
            uint channels = GraphicsFormatUtility.GetComponentCount(held);
            return new Vector4(0f, channels < 2 ? 1f : 0f, channels < 3 ? 1f : 0f, 1f);
        }

        /// <summary>DXT1 could have one bit of it, but the importer never uses that.</summary>
        public static bool HasRoomForAlpha(GraphicsFormat format) => format != GraphicsFormat.RGBA_DXT1_SRGB && format != GraphicsFormat.RGBA_DXT1_UNorm && GraphicsFormatUtility.HasAlphaChannel(format);

        /// <summary>Whether there is any alpha for a shader to read.</summary>
        public static bool HasAlpha(Texture texture)
        {
            bool loaded = HasRoomForAlpha(texture.graphicsFormat);
            var ti = Of(texture);
            if (ti == null || !IsPicture(ti) || ti.textureShape != TextureImporterShape.Texture2D || ti.swizzleA != TextureImporterSwizzle.A) return loaded;
            if (ti.alphaSource == TextureImporterAlphaSource.None || ti.alphaSource == TextureImporterAlphaSource.FromInput && !ti.DoesSourceTextureHaveAlpha() || Lacks(ti).w > 0f) return false;
            // When Unity chooses the format it looks at the pixels, so one without alpha means that the file has nothing in it.
            return loaded || (int)On(ti, NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget)).TargetName).format > 0;
        }
    }

    /// <summary>Looks at textures in a small size, with the values a shader gets.</summary>
    internal static class TextureStats
    {
        const int Size = 64;

        public static bool HasGpu => SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null;

        /// <summary>64×64 pixels of it; null when it can't be read.</summary>
        public static Color[] Small(Texture texture)
        {
            if (!HasGpu || !(texture is Texture2D)) return null;
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(Size, Size, GraphicsFormat.R16G16B16A16_SFloat, 0));
            var read = new Texture2D(Size, Size, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                using (GpuState.Keep())
                {
                    Graphics.Blit(texture, rt);
                    RenderTexture.active = rt;
                    read.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                }
                return read.GetPixels();
            }
            finally { RenderTexture.ReleaseTemporary(rt); Object.DestroyImmediate(read); }
        }

        /// <summary>White when it can't be read.</summary>
        public static Color Average(Texture texture)
        {
            var pixels = Small(texture);
            if (pixels == null) return Color.white;
            var sum = Vector4.zero;
            foreach (var p in pixels) sum += (Vector4)p;
            return sum / pixels.Length;
        }

        /// <summary>The average color of a surface, for the recipes that want one. Color adjustments are left out.</summary>
        public static ColorValue Average(BaseBlock baseColor)
        {
            if (baseColor == null) return ColorValue.White;
            if (baseColor.map?.texture == null) return baseColor.color;
            var map = Average(baseColor.map.texture);
            return baseColor.color * new ColorValue(map.r, map.g, map.b);
        }
    }

    /// <summary>The folder for files that only live while something is computed. Never ends with ~, Unity would not import it.</summary>
    internal static class BakeTemp
    {
        const string Parent = "Assets", Name = "YanK_MaterialConverterTemp";
        public const string Folder = Parent + "/" + Name;
        static readonly Regex s_made = new Regex(@"^\d+\.(?!meta$)[^.]+$", RegexOptions.IgnoreCase);
        static int s_next;

        public static string NewPath(string extension)
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder(Parent, Name);
            string path;
            do path = $"{Folder}/{++s_next}{extension}"; while (File.Exists(FileUtil.GetPhysicalPath(path)));
            return path;
        }

        /// <summary>Removes the files named by <see cref="NewPath"/>, also those left by a crash, and the folder once it is empty. Anything else in it belongs to the user.</summary>
        public static void Clear()
        {
            string on = FileUtil.GetPhysicalPath(Folder);
            if (!Directory.Exists(on)) return;
            var ours = Directory.GetFiles(on).Select(Path.GetFileName).Where(name => s_made.IsMatch(name)).Select(name => Folder + "/" + name).ToArray();
            var unknown = new List<string>();
            // All in one go: one by one, each would be a refresh of its own.
            if (ours.Length > 0) AssetDatabase.DeleteAssets(ours, unknown);
            foreach (string path in unknown)
            {
                // Unity has not seen it yet.
                string file = FileUtil.GetPhysicalPath(path);
                try { File.Delete(file); File.Delete(file + ".meta"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            if (Directory.GetFileSystemEntries(on).Length == 0) AssetDatabase.DeleteAsset(Folder);
        }

        /// <summary>For pictures that are done and wait for the others, so that they take no memory. In the Temp folder of the project, which Unity does not import and empties itself.</summary>
        public const string Waiting = "Temp/YanK.MaterialConverter";

        public static string NewWaiting()
        {
            Directory.CreateDirectory(Waiting);
            return $"{Waiting}/{Guid.NewGuid():N}.png";
        }

        public static void Drop(string waiting)
        {
            if (waiting == null) return;
            try { File.Delete(waiting); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>One texture, ready to be sampled.</summary>
    internal sealed class Source
    {
        public Texture texture;
        public NormalDecode decode;      // when it is read as a normal map
        public bool flipG;
        public float lod;                // mip levels it has on top of the imported texture
        public Vector4 lacks;            // channels that are in the file, but that its shader does not get (ImportedAs.Lacks)
        public bool imported;            // the original file could not be read
        internal Object own;             // destroyed with it
        internal RenderTexture copy;
    }

    /// <summary>Reads source textures as their shader sees them, but whole and not compressed: from the original file when there is one (q12 §5). Every texture is read once and freed after its last job.</summary>
    internal sealed class BakeSources : IDisposable
    {
        readonly bool _original;
        readonly Dictionary<(Texture, int, bool, TextureWrapMode, TextureWrapMode, bool, bool), Source> _loaded = new Dictionary<(Texture, int, bool, TextureWrapMode, TextureWrapMode, bool, bool), Source>();
        readonly Dictionary<(Texture, int, bool, TextureWrapMode, TextureWrapMode, bool, bool), int> _waiting = new Dictionary<(Texture, int, bool, TextureWrapMode, TextureWrapMode, bool, bool), int>();
        readonly Dictionary<string, string> _wholes = new Dictionary<string, string>();   // path of a source → its copy in BakeTemp, imported whole
        bool _usedTemp;

        /// <param name="original">False = the imported textures as they are, for the preview.</param>
        public BakeSources(bool original) { _original = original; }

        static (Texture, int, bool, TextureWrapMode, TextureWrapMode, bool, bool) Key(TexIn t, bool normal, bool keepsAlpha) =>
            (t.Tex, t.Slice, normal, t.WrapU, t.WrapV, t.Filter == FilterMode.Point, keepsAlpha);

        /// <summary>Announces a job, so that its textures stay until it is done.</summary>
        public void Expect(BakeJob job) { foreach (var key in Keys(job)) _waiting[key] = (_waiting.TryGetValue(key, out int n) ? n : 0) + 1; }

        public void Done(BakeJob job)
        {
            foreach (var key in Keys(job))
            {
                if (--_waiting[key] > 0) continue;
                _waiting.Remove(key);
                if (_loaded.TryGetValue(key, out var source)) { Free(source); _loaded.Remove(key); }
            }
        }

        static IEnumerable<(Texture, int, bool, TextureWrapMode, TextureWrapMode, bool, bool)> Keys(BakeJob job)
        {
            foreach (var input in BakeInput.All(job)) if (input.tex.Tex != null) yield return Key(input.tex, input.normal, job.KeepsOpacity);
        }

        /// <param name="keepsAlpha">The result still has the opacity of the source, so the importer spreads its colors once more.</param>
        public Source Get(TexIn t, bool normal, bool keepsAlpha)
        {
            var key = Key(t, normal, keepsAlpha);
            if (_loaded.TryGetValue(key, out var source)) return source;
            source = new Source();
            try { Load(source, t, normal, keepsAlpha); }
            catch { Free(source); throw; }
            return _loaded[key] = source;
        }

        public void Dispose()
        {
            foreach (var source in _loaded.Values) Free(source);
            _loaded.Clear();
            if (_usedTemp) BakeTemp.Clear();
        }

        static void Free(Source source)
        {
            if (source.copy != null) RenderTexture.ReleaseTemporary(source.copy);
            if (source.own != null) Object.DestroyImmediate(source.own);
            source.copy = null; source.own = null; source.texture = null;
        }

        /// <summary>Whether the texture has to be read from its file, as the imported one has less than the file. Only for the originals of Texture2D.</summary>
        bool NeedsFile(TexIn t, bool normal, out string path, out TextureImporter importer, out bool isNormalMap, out int width, out int height)
        {
            var asset = t.Tex;
            path = AssetDatabase.GetAssetPath(asset);
            importer = _original && t.Slice < 0 && asset is Texture2D ? AssetImporter.GetAtPath(path) as TextureImporter : null;
            isNormalMap = (AssetImporter.GetAtPath(path) as TextureImporter)?.textureType == TextureImporterType.NormalMap;
            width = height = 0;
            // A normal map that something else reads: the shader gets the channels the way Unity stores them, the file has them in other places.
            if (importer == null || importer.textureShape != TextureImporterShape.Texture2D || !normal && isNormalMap) return false;
            importer.GetSourceTextureWidthAndHeight(out width, out height);
            return asset.width < width || asset.height < height || GraphicsFormatUtility.IsCompressedFormat(asset.graphicsFormat) || ((Texture2D)asset).streamingMipmaps && QualitySettings.streamingMipmapsActive
                || !ImportedAs.HasRoomForAlpha(asset.graphicsFormat) && ImportedAs.HasAlpha(asset);
        }

        void Load(Source source, TexIn t, bool normal, bool keepsAlpha)
        {
            var asset = t.Tex;
            bool needsFile = NeedsFile(t, normal, out string path, out var importer, out bool isNormalMap, out int width, out int height), fromFile = false;
            if (importer != null) source.lacks = ImportedAs.Lacks(importer);
            Texture found = asset;
            if (needsFile)
            {
                Texture2D whole = null;
                if (CanDecode(path, importer, keepsAlpha))
                {
                    whole = Decode(path, importer);
                    // Turned by its EXIF data, or something else the importer does and LoadImage does not.
                    if (whole != null && (whole.width != width || whole.height != height)) { Object.DestroyImmediate(whole); whole = null; }
                    source.own = whole;
                    fromFile = whole != null;
                }
                if (whole == null) whole = _wholes.TryGetValue(path, out string copy) ? Whole(copy, width, height) : ImportWhole(path, width, height);
                if (whole != null) found = whole; else source.imported = true;
            }
            if (normal)
            {
                // Not imported as a normal map: what the unpacking of a desktop shader makes of it.
                source.decode = !isNormalMap ? NormalDecode.RxA_G : fromFile ? NormalDecode.RGB : LayoutOf(TextureStats.Small(found));
                source.flipG = isNormalMap && fromFile && importer.flipGreenChannel;
            }
            source.lod = Mathf.Log((float)found.width / ImportedAs.Size(asset).imported.x, 2f);

            var filter = t.Filter == FilterMode.Point ? FilterMode.Point : FilterMode.Trilinear;
            if (found != asset) { found.wrapModeU = t.WrapU; found.wrapModeV = t.WrapV; found.filterMode = filter; found.anisoLevel = 1; }
            else if (t.Slice >= 0 || !(found is Texture2D) || found.wrapModeU != t.WrapU || found.wrapModeV != t.WrapV || found.filterMode == FilterMode.Point != (t.Filter == FilterMode.Point))
                found = source.copy = Copy(found, Mathf.Max(0, t.Slice), t, filter);   // the settings of somebody else's texture stay as they are
            source.texture = found;
        }

        static RenderTexture Copy(Texture texture, int slice, TexIn t, FilterMode filter)
        {
            var rt = GpuMemory.Temporary(texture.width, texture.height, GraphicsFormat.R16G16B16A16_SFloat, true);
            using (GpuState.Keep())
            {
                if (texture is Texture2D) Graphics.Blit(texture, rt); else Graphics.Blit(texture, rt, slice, 0);
                rt.GenerateMips();
            }
            rt.wrapModeU = t.WrapU; rt.wrapModeV = t.WrapV; rt.filterMode = filter; rt.anisoLevel = 1;
            return rt;
        }

        /// <summary>Where an imported normal map has x and y: A and G unless A is empty. True for all four ways Unity stores them.</summary>
        internal static NormalDecode LayoutOf(Color[] pixels)
        {
            if (pixels == null) return NormalDecode.RxA_G;
            foreach (var p in pixels) if (p.a < 254f / 255f) return NormalDecode.AG;
            return NormalDecode.RGB;
        }

        // ── PNG and JPG: decoded directly ──

        /// <summary>Whether LoadImage gives the same values as the importer.</summary>
        public static bool CanDecode(string path, TextureImporter ti, bool keepsAlpha)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            if (e != ".png" && e != ".jpg" && e != ".jpeg") return false;
            if (ti.textureShape != TextureImporterShape.Texture2D || ti.convertToNormalmap || ti.textureType != TextureImporterType.Default && ti.textureType != TextureImporterType.NormalMap) return false;
            if (ti.swizzleR != TextureImporterSwizzle.R || ti.swizzleG != TextureImporterSwizzle.G || ti.swizzleB != TextureImporterSwizzle.B || ti.swizzleA != TextureImporterSwizzle.A) return false;
            if (ti.alphaSource == TextureImporterAlphaSource.FromGrayScale) return false;
            bool dropsAlpha = ti.alphaSource == TextureImporterAlphaSource.None, spreads = ti.alphaIsTransparency && !keepsAlpha;
            if (ti.textureType != TextureImporterType.NormalMap && (dropsAlpha || spreads) && ti.DoesSourceTextureHaveAlpha()) return false;
            return e != ".png" || ti.ignorePngGamma || !PngHasOddGamma(FileUtil.GetPhysicalPath(path));
        }

        /// <summary>The importer follows the gAMA chunk, LoadImage does not.</summary>
        public static bool PngHasOddGamma(string file)
        {
            using (var f = File.OpenRead(file))
            {
                var h = new byte[8];
                f.Seek(8, SeekOrigin.Begin);
                while (f.Read(h, 0, 8) == 8)
                {
                    int length = Number(h, 0);
                    string type = Encoding.ASCII.GetString(h, 4, 4);
                    if (type == "IDAT" || type == "IEND" || length < 0) return false;
                    if (type == "gAMA") return f.Read(h, 0, 4) == 4 && Math.Abs(Number(h, 0) - 45455) > 50;
                    f.Seek(length + 4L, SeekOrigin.Current);
                }
                return false;
            }
        }

        static int Number(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];

        static Texture2D Decode(string path, TextureImporter ti)
        {
            bool linear = !ti.sRGBTexture || ti.textureType == TextureImporterType.NormalMap;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { hideFlags = HideFlags.HideAndDontSave };
            if (t.LoadImage(File.ReadAllBytes(FileUtil.GetPhysicalPath(path)), false)) return t;
            Object.DestroyImmediate(t);
            return null;
        }

        // ── Everything else: a copy imported in full size. The import settings of the user's texture are never touched ──

        /// <summary>Copies of all the files the jobs will need whole and can't decode directly, imported together: one import instead of one for each (FB §1.5 P7). They are loaded only when a job needs them.</summary>
        public void Prepare(IEnumerable<BakeJob> jobs)
        {
            if (!_original) return;
            var paths = new HashSet<string>();
            foreach (var job in jobs)
                foreach (var input in BakeInput.All(job))
                    if (input.tex.Tex != null && NeedsFile(input.tex, input.normal, out string path, out var importer, out _, out _, out _) && !_wholes.ContainsKey(path) && !CanDecode(path, importer, job.KeepsOpacity)) paths.Add(path);
            if (paths.Count == 0) return;
            var made = new List<(string path, string copy, bool patched)>();
            foreach (string path in paths)
                try { made.Add((path, Copy(path, out bool patched), patched)); }
                // Then it is tried once more when it is needed, on its own.
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning(e.Message); }
            if (made.Count == 0) return;
            AssetDatabase.StartAssetEditing();
            try { foreach (var m in made) AssetDatabase.ImportAsset(m.copy, ImportAssetOptions.ForceUpdate); }
            finally { AssetDatabase.StopAssetEditing(); }
            // A .meta of Unity 5 could not be changed as text: its settings are set through the importer, once more for all of them together.
            var again = new List<TextureImporter>();
            foreach (var (path, copy, patched) in made)
            {
                _wholes[path] = copy;
                if (patched || !(AssetImporter.GetAtPath(copy) is TextureImporter ti)) continue;
                MakeWhole(ti, path);
                again.Add(ti);
            }
            if (again.Count == 0) return;
            AssetDatabase.StartAssetEditing();
            try { foreach (var ti in again) ti.SaveAndReimport(); }
            finally { AssetDatabase.StopAssetEditing(); }
        }

        /// <summary>The file in BakeTemp, with a .meta that imports it whole when it could be written; not imported yet.</summary>
        string Copy(string path, out bool patched)
        {
            _usedTemp = true;
            string copy = BakeTemp.NewPath(Path.GetExtension(path)), file = FileUtil.GetPhysicalPath(path);
            patched = TryPatchMeta(File.ReadAllText(file + ".meta"), Guid.NewGuid().ToString("N"), out string meta);
            if (patched) File.WriteAllText(copy + ".meta", meta);
            File.Copy(file, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            return copy;
        }

        static void MakeWhole(TextureImporter ti, string original)
        {
            EditorUtility.CopySerialized(AssetImporter.GetAtPath(original), ti);
            ti.maxTextureSize = 16384; ti.textureCompression = TextureImporterCompression.Uncompressed; ti.crunchedCompression = false; ti.streamingMipmaps = false;
            foreach (string platform in ImportInfo.Platforms) ti.ClearPlatformTextureSettings(platform);
        }

        /// <summary>One that was not prepared: copied and imported on its own.</summary>
        Texture2D ImportWhole(string path, int width, int height)
        {
            string copy = Copy(path, out bool patched);
            AssetDatabase.ImportAsset(copy, ImportAssetOptions.ForceSynchronousImport);
            _wholes[path] = copy;
            if (!patched && AssetImporter.GetAtPath(copy) is TextureImporter ti) { MakeWhole(ti, path); ti.SaveAndReimport(); }
            return Whole(copy, width, height);
        }

        /// <summary>The imported copy, when it is whole. Otherwise its importer is told once more, as the patched .meta may not have said everything to this version of Unity.</summary>
        static Texture2D Whole(string copy, int width, int height)
        {
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(copy);
            if (IsWhole(t, width, height) || !(AssetImporter.GetAtPath(copy) is TextureImporter ti)) return t;
            ti.maxTextureSize = 16384; ti.textureCompression = TextureImporterCompression.Uncompressed; ti.crunchedCompression = false; ti.streamingMipmaps = false;
            foreach (string platform in ImportInfo.Platforms) ti.ClearPlatformTextureSettings(platform);
            ti.SaveAndReimport();
            t = AssetDatabase.LoadAssetAtPath<Texture2D>(copy);
            return IsWhole(t, width, height) ? t : null;
        }

        /// <summary>The importer may have made the sides powers of two, so they need not be the same.</summary>
        static bool IsWhole(Texture2D t, int width, int height) =>
            t != null && !GraphicsFormatUtility.IsCompressedFormat(t.graphicsFormat) && t.width > width * 0.7f && t.height > height * 0.7f;

        /// <summary>Changes the text of a .meta: new guid, full size, not compressed. Everything else stays. False for files of Unity 5, which do not have all the lines.</summary>
        public static bool TryPatchMeta(string meta, string guid, out string patched)
        {
            patched = null;
            var version = Regex.Match(meta, @"(?m)^  serializedVersion: (\d+)");
            int cut = meta.IndexOf("\n  platformSettings:", StringComparison.Ordinal);
            if (!meta.Contains("\nTextureImporter:") || !version.Success || int.Parse(version.Groups[1].Value) < 9 || cut < 0) return false;
            string Set(string text, string key, string value) => Regex.Replace(text, @"(?m)^(\s*(?:- )?" + key + @":)[^\r\n]*", "${1} " + value);
            string head = Set(Regex.Replace(meta.Substring(0, cut), @"(?m)^guid:[^\r\n]*", "guid: " + guid), "maxTextureSize", "16384");
            string tail = meta.Substring(cut);
            foreach (var (key, value) in new[] { ("maxTextureSize", "16384"), ("textureFormat", "-1"), ("textureCompression", "0"), ("crunchedCompression", "0"), ("overridden", "0"), ("userData", ""), ("assetBundleName", "") }) tail = Set(tail, key, value);
            patched = Set(head, "streamingMipmaps", "0") + tail;
            return true;
        }
    }
}
