using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter.Bake
{
    /// <summary>Import settings of a new texture: what its kind needs, and otherwise what its main source has (q12 §6.4).</summary>
    internal sealed class ImportInfo
    {
        public static readonly string[] Platforms = { "Standalone", "Android", "iPhone" };

        OutKind _kind;
        bool _srgb, _mips = true, _spreadsColor, _crunch;
        int _maxSize, _crunchQuality = 50, _aniso = 1;
        TextureWrapMode _wrapU, _wrapV;
        FilterMode _filter = FilterMode.Bilinear;
        TextureImporterCompression _compression = TextureImporterCompression.Compressed;
        readonly List<(string platform, int size, TextureImporterFormat format, TextureImporterCompression compression)> _platforms = new List<(string, int, TextureImporterFormat, TextureImporterCompression)>();

        public static bool IsSrgb(BakeJob job) => job.Kind == OutKind.Color || job.Kind == OutKind.ColorAlpha || job.Kind == OutKind.Ramp && job.RampSrgb;

        /// <param name="size">The largest side it may have on a platform; null = where a platform has no settings of its own.</param>
        public static ImportInfo For(BakeJob job, Func<string, int> size)
        {
            var info = new ImportInfo { _kind = job.Kind, _srgb = IsSrgb(job), _maxSize = Mathf.Max(32, size(null)), _wrapU = job.WrapU, _wrapV = job.WrapV };
            if (job.Kind == OutKind.Ramp) { info._mips = false; info._compression = TextureImporterCompression.Uncompressed; info._wrapU = info._wrapV = TextureWrapMode.Clamp; return info; }

            var main = Main(job);
            var ti = main == null ? null : AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(main.Tex)) as TextureImporter;
            if (main != null) { info._filter = main.Filter; info._aniso = main.Tex.anisoLevel; }
            // Where a mask or a layer makes things transparent, edges need the colors next to them as well. Divided by an alpha of 0 there is no color left at all.
            info._spreadsColor = job.KeepsOpacity && (ti == null || ti.alphaIsTransparency || job.Steps.OfType<LayerStep>().Any(s => s.AlphaMode > 0 || s.Blend == LayerBlend.Divide));
            if (ti != null)
            {
                info._mips = ti.mipmapEnabled;
                info._compression = ti.textureCompression;
                bool same = job.Kind != OutKind.Data && ti.textureType == (job.Kind == OutKind.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default);
                if (same && job.Kind != OutKind.Normal) { info._crunch = ti.crunchedCompression; info._crunchQuality = ti.compressionQuality; }
                foreach (string platform in Platforms)
                {
                    var p = ti.GetPlatformTextureSettings(platform);
                    if (p.overridden) info._platforms.Add((platform, Mathf.Max(32, size(platform)), same && Holds(p.format, job.Kind) ? p.format : TextureImporterFormat.Automatic, p.textureCompression));
                }
            }
            // Channels that have nothing to do with each other come out bad in BC1.
            if (job.Kind == OutKind.Data || job.Kind == OutKind.ColorAlpha && job.AlphaIsData)
                if (info._compression != TextureImporterCompression.Uncompressed) info._compression = TextureImporterCompression.CompressedHQ;
            return info;
        }

        /// <summary>The texture the result is named after and takes its settings from.</summary>
        public static TexIn Main(BakeJob job)
        {
            TexIn first = null;
            foreach (var input in BakeInput.All(job))
            {
                if (input.role == BakeRole.Picture) return input.tex;
                if (input.role == BakeRole.Mask) first = first ?? input.tex;
            }
            return first;
        }

        static bool Holds(TextureImporterFormat format, OutKind kind)
        {
            if ((int)format <= 0 || kind == OutKind.Color) return true;
            if (kind == OutKind.Normal) return format == TextureImporterFormat.BC5 || format == TextureImporterFormat.BC7 || format.ToString().StartsWith("ASTC", StringComparison.Ordinal);
            return GraphicsFormatUtility.HasAlphaChannel(GraphicsFormatUtility.GetGraphicsFormat((TextureFormat)(int)format, true));
        }

        public void Apply(TextureImporter ti)
        {
            ti.textureType = _kind == OutKind.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            ti.sRGBTexture = _srgb;
            ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = _spreadsColor;
            // Without streaming the VRChat SDK refuses to upload an avatar.
            ti.mipmapEnabled = _mips; ti.streamingMipmaps = _mips; ti.mipmapFilter = TextureImporterMipFilter.KaiserFilter;
            ti.wrapModeU = _wrapU; ti.wrapModeV = _wrapV; ti.filterMode = _filter; ti.anisoLevel = _aniso;
            ti.npotScale = TextureImporterNPOTScale.None; ti.ignorePngGamma = true;
            ti.maxTextureSize = _maxSize; ti.textureCompression = _compression; ti.crunchedCompression = _crunch; ti.compressionQuality = _crunchQuality;
            foreach (var p in _platforms)
                ti.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = p.platform, overridden = true, maxTextureSize = p.size, format = p.format, textureCompression = p.compression });
        }

        public bool IsApplied(TextureImporter ti) =>
            ti.textureType == (_kind == OutKind.Normal ? TextureImporterType.NormalMap : TextureImporterType.Default) && (_kind == OutKind.Normal || ti.sRGBTexture == _srgb)
            && ti.mipmapEnabled == _mips && ti.streamingMipmaps == _mips && ti.maxTextureSize == _maxSize && ti.textureCompression == _compression;

        /// <summary>Everything that makes a difference, in one line.</summary>
        public override string ToString() =>
            $"{_kind} {_srgb} {_mips} {_spreadsColor} {_crunch} {_crunchQuality} {_maxSize} {_aniso} {_wrapU} {_wrapV} {_filter} {_compression} " + string.Join(" ", _platforms.Select(p => $"{p.platform} {p.size} {p.format} {p.compression}"));
    }

    /// <summary>What a texture made here remembers about itself, in TextureImporter.userData. Only files that have it are ever used again or deleted.</summary>
    [Serializable]
    internal sealed class BakeNote
    {
        public int yk = 1;
        public string key, hash;         // what it was made from; MD5 of the PNG, so that one the user painted on is recognized
        public float hdr = 1f;           // what was split off (BakeHandle.HdrScale)
        public string[] src;             // GUIDs of the textures it was made from

        public override string ToString() => JsonUtility.ToJson(this);

        /// <summary>Null when this texture was not made here.</summary>
        public static BakeNote Of(string path)
        {
            string text = AssetImporter.GetAtPath(path)?.userData;
            if (string.IsNullOrEmpty(text) || !text.StartsWith("{\"yk\":", StringComparison.Ordinal)) return null;
            try { return JsonUtility.FromJson<BakeNote>(text); }
            catch (ArgumentException) { return null; }
        }
    }

    /// <summary>Turns a job into text, so that the same input gets the same name and the same file again (q12 §6.3).</summary>
    internal static class BakeKey
    {
        const int Version = 2;   // one more whenever the math changes, so that no old texture is taken for a new one
        const string FileHash = "YanK.MaterialConverter.Hash ";

        public static string Md5(string text) => Hex(Encoding.UTF8.GetBytes(text));
        public static string Hex(byte[] bytes) => Hex(md5 => md5.ComputeHash(bytes));

        static string Hex(Func<MD5, byte[]> compute)
        {
            using (var md5 = MD5.Create())
            {
                var text = new StringBuilder(32);
                foreach (byte b in compute(md5)) text.Append(b.ToString("x2"));
                return text.ToString();
            }
        }

        /// <param name="imported">The preview: what counts is the imported texture, not its file.</param>
        public static string Of(BakeJob job, Matrix4x4 outUv, int width, int height, string import, bool imported)
        {
            var b = new StringBuilder();
            b.Append(Version).Append(PropertyEncoding.IsGammaProject ? " gamma " : " linear ").Append(width).Append(' ').Append(height).Append(' ')
                .Append(job.Kind).Append(job.SplitHdr ? " hdr" : "").Append(job.RampSrgb ? " srgb " : " ").Append(import);
            Write(b, job, outUv, imported);
            return Md5(b.ToString());
        }

        static void Write(StringBuilder b, BakeJob job, Matrix4x4 outUv, bool imported)
        {
            void N(params float[] values) { foreach (float v in values) b.Append(' ').Append(v == 0f ? "0" : v.ToString("G6", CultureInfo.InvariantCulture)); }
            void V(Vector4 v) => N(v.x, v.y, v.z, v.w);
            void F(params bool[] flags) { b.Append(' '); foreach (bool f in flags) b.Append(f ? '1' : '0'); }
            void M(Matrix4x4 m) => N(m.m00, m.m01, m.m02, m.m10, m.m11, m.m12);
            void T(TexIn t)
            {
                if (t == null) { b.Append(" -"); return; }
                if (t.Job != null) { b.Append(" ("); Write(b, t.Job, outUv, imported); b.Append(')'); return; }
                if (t.Tex == null) { b.Append(" ="); V(t.Fallback); return; }
                b.Append(' ').Append(Of(t.Tex, imported)).Append(' ').Append(t.WrapU).Append(t.WrapV).Append(t.Filter == FilterMode.Point ? "Point" : "").Append(t.Slice); F(t.Clip);
                if (t.NormalAG) b.Append(" AG");
                M(UvMath.Relative(t.Uv, outUv, out var uv) ? uv : t.Uv);
            }
            foreach (var step in job.Steps)
            {
                b.Append('\n').Append(step.GetType().Name);
                switch (step)
                {
                    case PackStep s:
                        foreach (var c in s.Rgba)
                        {
                            if (c == null) { b.Append(" keep"); continue; }
                            T(c.IsConstant ? null : c.Src); V(c.IsConstant ? Vector4.zero : c.Weights); N(c.IsConstant ? c.Fixed : c.Const, c.Scale, c.Offset, c.Scale2, c.Offset2, (float)c.Curve);
                            if (c.Curve == Curve.HdrpDetail) N(s.BaseLuma);
                        }
                        break;
                    case SampleStep s: T(s.Src); V(s.Color); F(s.IgnoreTexAlpha); break;
                    case AdjustStep s: V(s.Hsvg); V(s.ColorMatrix.GetRow(0)); V(s.ColorMatrix.GetRow(1)); V(s.ColorMatrix.GetRow(2)); N(s.GradationStrength); if (s.Gradation != null) b.Append(' ').Append(Of(s.Gradation, imported)); T(s.Mask); V(s.MaskWeights); break;
                    case LayerStep s: T(s.Src); T(s.Mask); V(s.Color); N((float)s.Blend, s.AlphaMode, s.Strength, s.MaskScale, s.MaskOffset, s.DetailScale, s.Lod); V(s.MaskWeights); V(s.GrayWeights); F(s.RgbMask, s.LilAlphaMode, s.IgnoreTexAlpha); break;
                    case FlowStep s: T(s.BaseOrDiffuse); T(s.SpecularOrMetallic); V(s.MetallicWeights); N((float)s.Out, s.Reflectance); break;
                    case LutStep s: T(s.Base); T(s.Table); break;
                    case NormalStep s: T(s.A); T(s.B); T(s.Mask); N(s.ScaleA, s.ScaleB, (float)s.Blend); F(s.FlipGA, s.FlipGB, s.SrpScale, s.MaskLerp, s.HdrpDetailLayout); V(s.MaskWeights); break;
                    // The numbers it gives, as fine as they are stored.
                    case RampStep s: foreach (var c in BakeRunner.Colors(s, job.FixedWidth)) { b.Append(' ').Append(Mathf.RoundToInt(c.r * 4095f)).Append(',').Append(Mathf.RoundToInt(c.g * 4095f)).Append(',').Append(Mathf.RoundToInt(c.b * 4095f)); } break;
                }
            }
        }

        /// <summary>What is in a texture: its file and the import settings that change what a shader gets.</summary>
        static string Of(Texture texture, bool imported)
        {
            string path = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(path)) return Pixels(texture);
            var ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null || imported) return AssetDatabase.AssetPathToGUID(path) + (AssetDatabase.IsMainAsset(texture) ? "" : texture.name) + texture.imageContentsHash;
            var lacks = ImportedAs.Lacks(ti);
            return $"{Of(FileUtil.GetPhysicalPath(path))} {lacks.x}{lacks.y}{lacks.z}{lacks.w} {ti.textureType} {ti.textureShape} {ti.sRGBTexture} {ti.alphaSource} {ti.alphaIsTransparency} {ti.flipGreenChannel} {ti.convertToNormalmap} {ti.heightmapScale.ToString("G6", CultureInfo.InvariantCulture)} {ti.normalmapFilter} {ti.ignorePngGamma} {ti.npotScale} {ti.swizzleR}{ti.swizzleG}{ti.swizzleB}{ti.swizzleA}";
        }

        /// <summary>MD5 of a file. Only read again when it has changed, or after Unity was closed.</summary>
        public static string Of(string file)
        {
            var info = new FileInfo(file);
            if (!info.Exists) return "missing";
            string state = $"{info.LastWriteTimeUtc.Ticks} {info.Length} ", known = SessionState.GetString(FileHash + file, string.Empty), hash;
            if (known.StartsWith(state, StringComparison.Ordinal)) return known.Substring(state.Length);
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan)) hash = Hex(md5 => md5.ComputeHash(stream));
            SessionState.SetString(FileHash + file, state + hash);
            return hash;
        }

        /// <summary>A texture that only exists in memory.</summary>
        static string Pixels(Texture texture)
        {
            if (!TextureStats.HasGpu || !(texture is Texture2D)) return Guid.NewGuid().ToString("N");
            var rt = GpuMemory.Temporary(texture.width, texture.height, GraphicsFormat.R16G16B16A16_SFloat);
            Texture2D read = null;
            try
            {
                using (GpuState.Keep()) Graphics.Blit(texture, rt);
                read = BakeRunner.Read(rt);
                return Hex(read.GetRawTextureData()) + texture.width;
            }
            finally { RenderTexture.ReleaseTemporary(rt); if (read != null) Object.DestroyImmediate(read); }
        }
    }

    /// <summary>One PNG that is to be written.</summary>
    internal sealed class BakeFile
    {
        public string path, guid, note;
        public string png;               // where it waits; it is moved from there
        public ImportInfo import;
        public string error;             // set when it did not work; then there is no file
    }

    /// <summary>Writes new textures so that each is imported once, with the right settings and the GUID we want: the .meta is there before the picture (q12 §6.5).
    /// On purpose no AssetPostprocessor: having one makes Unity import every texture of the project again.</summary>
    internal static class BakeStore
    {
        public static void Write(IReadOnlyList<BakeFile> files)
        {
            if (files.Count == 0) return;
            var templates = new Dictionary<string, string>();
            try
            {
                foreach (var file in files)
                {
                    string settings = file.import.ToString();
                    if (!templates.ContainsKey(settings)) templates[settings] = Template(file.import);
                }
            }
            finally { BakeTemp.Clear(); }

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var file in files)
                {
                    string on = FileUtil.GetPhysicalPath(file.path);
                    try
                    {
                        File.WriteAllText(on + ".meta", Meta(templates[file.import.ToString()], file.guid, file.note));
                        File.Move(file.png, on);
                        AssetDatabase.ImportAsset(file.path, ImportAssetOptions.ForceSynchronousImport);
                    }
                    catch (Exception e)
                    {
                        file.error = e.Message;
                        // Half a file is worse than none. Its path was free before, so nothing of the user's is lost.
                        try { File.Delete(on); File.Delete(on + ".meta"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
            }
            finally { AssetDatabase.StopAssetEditing(); }

            foreach (var file in files)
            {
                if (file.error != null) continue;
                if (!(AssetImporter.GetAtPath(file.path) is TextureImporter ti)) { file.error = Texts.T("ymcBake_notImported", file.path); Delete(file.path); continue; }
                file.guid = AssetDatabase.AssetPathToGUID(file.path);
                if (ti.userData == file.note && file.import.IsApplied(ti)) continue;
                // Not expected: this version of Unity reads the .meta in another way. Then it is imported twice.
                file.import.Apply(ti);
                ti.userData = file.note;
                ti.SaveAndReimport();
            }
        }

        /// <summary>The text of a .meta with these settings, as this very version of Unity writes it.</summary>
        static string Template(ImportInfo import)
        {
            string path = BakeTemp.NewPath(".png");
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try { File.WriteAllBytes(path, t.EncodeToPNG()); }
            finally { Object.DestroyImmediate(t); }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            import.Apply(ti);
            EditorUtility.SetDirty(ti);
            AssetDatabase.WriteImportSettingsIfDirty(path);
            return File.ReadAllText(path + ".meta");
        }

        internal static string Meta(string template, string guid, string note)
        {
            string text = Regex.Replace(template, @"(?m)^guid:[^\r\n]*", "guid: " + guid);
            return Regex.Replace(text, @"(?m)^  userData:[^\r\n]*", _ => "  userData: '" + note.Replace("'", "''") + "'");
        }

        /// <summary>A path where there is nothing yet, also nothing Unity has not seen.</summary>
        public static string FreePath(string folder, string name, ICollection<string> taken)
        {
            for (int i = 0; ; i++)
            {
                string path = $"{folder}/{name}{(i == 0 ? "" : " " + i)}.png", on = FileUtil.GetPhysicalPath(path);
                if (!File.Exists(on) && !File.Exists(on + ".meta") && !taken.Contains(path)) return path;
            }
        }

        /// <summary>Makes the folder and those above it, and adds what it made to the list. Not in a folder whose files Unity does not import, such as StreamingAssets or one ending in ~: nothing there would become a texture, nor could it be deleted again.</summary>
        public static void Ensure(string folder, List<string> made)
        {
            // Outside Assets and the packages on the disk, Make names the part that is not there.
            if (!OutputFolder.IsUsable(folder) && OutputFolder.IsOnDisk(folder)) throw new IOException(Texts.T("ymcBake_noFolder", folder));
            Make(folder, made);
        }

        static void Make(string folder, List<string> made)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            int cut = folder.LastIndexOf('/');
            if (cut <= 0) throw new IOException(Texts.T("ymcBake_notInAssets", folder));
            Make(folder.Substring(0, cut), made);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(folder.Substring(0, cut), folder.Substring(cut + 1)))) throw new IOException(Texts.T("ymcBake_noFolder", folder));
            made.Add(folder);
        }

        /// <summary>A file of ours with its .meta, also when Unity does not know it as an asset.</summary>
        internal static void Delete(string path)
        {
            if (AssetDatabase.DeleteAsset(path)) return;
            string on = FileUtil.GetPhysicalPath(path);
            try { File.Delete(on); File.Delete(on + ".meta"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
