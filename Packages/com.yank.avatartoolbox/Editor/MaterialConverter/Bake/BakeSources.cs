using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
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
        static int s_next;

        public static string NewPath(string extension)
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder(Parent, Name);
            return $"{Folder}/{++s_next}{extension}";
        }

        /// <summary>Also after a crash: worth calling when the window opens.</summary>
        public static void Clear() { if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder); }
    }

    /// <summary>One texture, ready to be sampled.</summary>
    internal sealed class Source
    {
        public Texture texture;
        public NormalDecode decode;      // when it is read as a normal map
        public bool flipG;
        public float lod;                // mip levels it has on top of the imported texture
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

        void Load(Source source, TexIn t, bool normal, bool keepsAlpha)
        {
            var asset = t.Tex;
            string path = AssetDatabase.GetAssetPath(asset);
            var importer = _original && t.Slice < 0 && asset is Texture2D ? AssetImporter.GetAtPath(path) as TextureImporter : null;
            bool isNormalMap = (AssetImporter.GetAtPath(path) as TextureImporter)?.textureType == TextureImporterType.NormalMap, fromFile = false;
            Texture found = asset;
            // A normal map that something else reads: the shader gets the channels the way Unity stores them, the file has them in other places.
            if (importer != null && importer.textureShape == TextureImporterShape.Texture2D && (normal || !isNormalMap))
            {
                importer.GetSourceTextureWidthAndHeight(out int width, out int height);
                if (asset.width < width || asset.height < height || GraphicsFormatUtility.IsCompressedFormat(asset.graphicsFormat) || ((Texture2D)asset).streamingMipmaps && QualitySettings.streamingMipmapsActive)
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
                    if (whole == null) whole = ImportWhole(path, width, height);
                    if (whole != null) found = whole; else source.imported = true;
                }
            }
            if (normal)
            {
                // Not imported as a normal map: what the unpacking of a desktop shader makes of it.
                source.decode = !isNormalMap ? NormalDecode.RxA_G : fromFile ? NormalDecode.RGB : LayoutOf(TextureStats.Small(found));
                source.flipG = isNormalMap && fromFile && importer.flipGreenChannel;
            }
            source.lod = Mathf.Log((float)found.width / asset.width, 2f);

            var filter = t.Filter == FilterMode.Point ? FilterMode.Point : FilterMode.Trilinear;
            if (found != asset) { found.wrapModeU = t.WrapU; found.wrapModeV = t.WrapV; found.filterMode = filter; found.anisoLevel = 1; }
            else if (t.Slice >= 0 || !(found is Texture2D) || found.wrapModeU != t.WrapU || found.wrapModeV != t.WrapV || found.filterMode == FilterMode.Point != (t.Filter == FilterMode.Point))
                found = source.copy = Copy(found, Mathf.Max(0, t.Slice), t, filter);   // the settings of somebody else's texture stay as they are
            source.texture = found;
        }

        static RenderTexture Copy(Texture texture, int slice, TexIn t, FilterMode filter)
        {
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(texture.width, texture.height, GraphicsFormat.R16G16B16A16_SFloat, 0) { useMipMap = true, autoGenerateMips = false });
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

        Texture2D ImportWhole(string path, int width, int height)
        {
            _usedTemp = true;
            string copy = BakeTemp.NewPath(Path.GetExtension(path)), file = FileUtil.GetPhysicalPath(path);
            bool patched = TryPatchMeta(File.ReadAllText(file + ".meta"), Guid.NewGuid().ToString("N"), out string meta);
            if (patched) File.WriteAllText(copy + ".meta", meta);
            File.Copy(file, copy);
            File.SetAttributes(copy, FileAttributes.Normal);
            AssetDatabase.ImportAsset(copy, ImportAssetOptions.ForceSynchronousImport);

            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(copy);
            if (patched && IsWhole(t, width, height) || !(AssetImporter.GetAtPath(copy) is TextureImporter ti)) return t;
            if (!patched) EditorUtility.CopySerialized(AssetImporter.GetAtPath(path), ti);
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
