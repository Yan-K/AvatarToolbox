using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using YanK.MaterialConverter.Bake;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter.Bake
{
    /// <summary>What a job is saved as instead of a PNG: a file that is empty itself and has everything in the settings of its importer, so that the user can go on editing it there.
    /// The job still gives the folder, the name, the key and the preview.</summary>
    internal abstract class BakeAsset
    {
        /// <summary>With the dot.</summary>
        public abstract string Extension { get; }
        /// <summary>Everything that gets into the file, for the key of the job.</summary>
        public abstract string Content { get; }
        /// <summary>For what the job itself can't draw. Whoever asks for it destroys it. null = what the job gives looks the same.</summary>
        public virtual Texture Preview() => null;
        protected abstract string Importer { get; }                // full name of its type
        protected abstract void Fill(SerializedObject importer, int width, int height);

        /// <summary>Makes the file and returns its path. The guid is there first, as with the PNGs. Throws when it does not work, and then nothing is left.</summary>
        public string Save(string folder, string name, string guid, BakeNote note, int width, int height)
        {
            string path, file;
            int count = 0;
            do { path = $"{folder}/{name}{(count == 0 ? "" : " " + count)}{Extension}"; file = FileUtil.GetPhysicalPath(path); count++; } while (File.Exists(file) || File.Exists(file + ".meta"));
            try
            {
                File.WriteAllText(file + ".meta", $"fileFormatVersion: 2\nguid: {guid}\n");
                File.WriteAllText(file, string.Empty);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                var importer = AssetImporter.GetAtPath(path);
                if (importer == null || importer.GetType().FullName != Importer) throw new IOException(Texts.T("ymcBake_notImported", path));
                using (var settings = new SerializedObject(importer)) { Fill(settings, width, height); settings.ApplyModifiedPropertiesWithoutUndo(); }
                // First only the text, for the hash: every import computes the whole texture.
                EditorUtility.SetDirty(importer);
                AssetDatabase.WriteImportSettingsIfDirty(path);
                note.hash = HashOf(path);
                importer.userData = note.ToString();
                importer.SaveAndReimport();
                if (AssetDatabase.LoadAssetAtPath<Texture>(path) == null) throw new IOException(Texts.T("ymcBake_notImported", path));
                return path;
            }
            catch
            {
                AssetDatabase.DeleteAsset(path);
                try { File.Delete(file); File.Delete(file + ".meta"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        /// <summary>The settings as they are now. Another one than in the note = the user has edited the file.</summary>
        public static string HashOf(string path)
        {
            string meta = File.ReadAllText(FileUtil.GetPhysicalPath(path) + ".meta").Replace("\r", "");
            return BakeKey.Md5(Regex.Replace(meta, @"(?m)^(guid|  userData|  assetBundleName|  assetBundleVariant):.*(\n    .*)*\n?", ""));
        }
    }

    /// <summary>.scmask: four channels, each from a channel of any texture, without tiling.</summary>
    internal sealed class MaskAsset : BakeAsset
    {
        public const int Gray = 8, Luminance = 9, Custom = 10;     // 0–3 = R, G, B, A; 4–7 = the same inverted

        public struct Channel { public Texture2D tex; public int mode; public Vector4 blend; public float fallback; }

        public readonly Channel[] channels;
        public MaskAsset(Channel[] channels) { this.channels = channels; }

        public override string Extension => ".scmask";
        protected override string Importer => "jp.lilxyzw.shadercore.CustomTextures.MaskImporter";
        public override string Content => "scmask " + string.Join(" | ", channels.Select(c => string.Format(CultureInfo.InvariantCulture, "{0} {1} {2:G6} {3:G6} {4:G6} {5:G6} {6:G6}", IdOf(c.tex), c.mode, c.blend.x, c.blend.y, c.blend.z, c.blend.w, c.fallback)));

        static string IdOf(Texture2D tex) => tex != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(tex, out string guid, out long id) ? guid + ":" + id : "-";

        protected override void Fill(SerializedObject importer, int width, int height)
        {
            importer.FindProperty("width").intValue = Mathf.Clamp(Mathf.ClosestPowerOfTwo(width), 32, 8192);
            importer.FindProperty("height").intValue = Mathf.Clamp(Mathf.ClosestPowerOfTwo(height), 32, 8192);
            for (int i = 0; i < 4; i++)
            {
                var to = importer.FindProperty("RGBA"[i].ToString());
                to.FindPropertyRelative("tex").objectReferenceValue = channels[i].tex;
                to.FindPropertyRelative("mode").intValue = channels[i].mode;
                to.FindPropertyRelative("blend").vector4Value = channels[i].blend;
                to.FindPropertyRelative("fallbackValue").floatValue = channels[i].fallback;
            }
        }
    }

    /// <summary>.scgradients: a texture array with one gradient per layer.</summary>
    internal sealed class GradientsAsset : BakeAsset
    {
        public const int Size = 256;

        public readonly Gradient[] gradients;
        public GradientsAsset(Gradient[] gradients) { this.gradients = gradients; }

        public override string Extension => ".scgradients";
        protected override string Importer => "jp.lilxyzw.shadercore.CustomTextures.GradientsImporter";
        public override string Content => "scgradients " + string.Join(" | ", gradients.Select(g => string.Join(" ", g.colorKeys.Select(k => k.time.ToString("G6", CultureInfo.InvariantCulture) + (Color32)k.color))));

        protected override void Fill(SerializedObject importer, int width, int height)
        {
            importer.FindProperty("size").intValue = Size;
            var list = importer.FindProperty("gradients");
            list.arraySize = gradients.Length;
            for (int i = 0; i < gradients.Length; i++) list.GetArrayElementAtIndex(i).gradientValue = gradients[i];
        }

        /// <summary>What the importer makes of it.</summary>
        public override Texture Preview()
        {
            var t = new Texture2DArray(Size, 1, gradients.Length, TextureFormat.RGBA32, true) { name = "Gradients", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            for (int i = 0; i < gradients.Length; i++) t.SetPixels(Pixels(gradients[i], Size), i);
            t.Apply();
            return t;
        }

        /// <summary>As stored.</summary>
        public static Color[] Pixels(Gradient gradient, int size) => Enumerable.Range(0, size).Select(i => gradient.Evaluate(i / (float)size)).ToArray();
    }
}

namespace YanK.MaterialConverter
{
    /// <summary>The two kinds of files of Shader Core that NonToon uses, read and written through their importers. Nothing here needs its assembly.</summary>
    internal static class ShaderCoreAssets
    {
        static readonly Vector4 LumaWeights = new Vector4(0.2126729f, 0.7151522f, 0.0721750f, 0f);

        // ── The only tie to the bake plan ──

        static readonly FieldInfo s_asset = typeof(BakeJob).GetField("Asset");

        /// <summary>Has the job saved as this file. False = the plan only knows PNGs, and the job stays one.</summary>
        static bool SaveAs(BakeJob job, BakeAsset asset)
        {
            s_asset?.SetValue(job, asset);
            return s_asset != null;
        }

        public static bool PlanTakesAssets => s_asset != null;
        public static BakeAsset AssetOf(BakeJob job) => s_asset?.GetValue(job) as BakeAsset;

        // ── Reading ──

        /// <summary>One channel of a shared mask, with the remap of the module that reads it. In an .scmask it is the channel of the texture it was made from.</summary>
        public static ScalarInput MaskOf(TexInput mask, int channel, float scale, float offset)
        {
            channel = Mathf.Clamp(channel, 0, 3);
            string path = AssetDatabase.GetAssetPath(mask.texture);
            if (!string.IsNullOrEmpty(path) && path.EndsWith(".scmask", StringComparison.OrdinalIgnoreCase) && AssetImporter.GetAtPath(path) is AssetImporter importer)
                using (var settings = new SerializedObject(importer))
                {
                    var from = settings.FindProperty("RGBA"[channel].ToString());
                    if (from != null)
                    {
                        var tex = from.FindPropertyRelative("tex").objectReferenceValue as Texture2D;
                        if (tex == null) return ScalarInput.Const(Mathf.Clamp01(Mathf.Clamp01(from.FindPropertyRelative("fallbackValue").floatValue) * scale + offset));
                        int mode = from.FindPropertyRelative("mode").intValue;
                        var one = mask.Clone();
                        one.texture = tex;
                        if (mode >= 4 && mode < 8) { offset += scale; scale = -scale; }
                        if (mode < 8) return ScalarInput.From(one, mode % 4, scale, offset);
                        return new ScalarInput { tex = one, weights = mode == MaskAsset.Gray ? new Vector4(1f, 1f, 1f, 0f) / 3f : mode == MaskAsset.Luminance ? LumaWeights : from.FindPropertyRelative("blend").vector4Value, scale = scale, offset = offset };
                    }
                }
            return ScalarInput.From(mask, channel, scale, offset);
        }

        /// <summary>One row of a ramp, as a shader gets it. Null when it can't be read.</summary>
        public static Color[] Row(Texture texture, int layer, float v = 0.5f)
        {
            if (texture == null) return null;
            string path = AssetDatabase.GetAssetPath(texture);
            if (texture is Texture2DArray && path.EndsWith(".scgradients", StringComparison.OrdinalIgnoreCase) && AssetImporter.GetAtPath(path) is AssetImporter importer)
                using (var settings = new SerializedObject(importer))
                {
                    var list = settings.FindProperty("gradients"); var size = settings.FindProperty("size");
                    if (list != null && list.isArray && list.arraySize > 0 && size != null)
                        return GradientsAsset.Pixels(list.GetArrayElementAtIndex(Mathf.Clamp(layer, 0, list.arraySize - 1)).gradientValue, Mathf.Max(1, size.intValue)).Select(c => Seen((Color32)c)).ToArray();
                }
            if (!TextureStats.HasGpu || !(texture is Texture2D) && !(texture is Texture2DArray)) return null;
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(Mathf.Min(texture.width, 1024), 1, GraphicsFormat.R16G16B16A16_SFloat, 0));
            Texture2D read = null;
            try
            {
                using (GpuState.Keep())
                {
                    Vector2 scale = new Vector2(1f, 0f), offset = new Vector2(0f, v);
                    if (texture is Texture2DArray array) Graphics.Blit(texture, rt, scale, offset, Mathf.Clamp(layer, 0, array.depth - 1), 0);
                    else Graphics.Blit(texture, rt, scale, offset);
                }
                read = BakeRunner.Read(rt);
                return read.GetPixels();
            }
            finally { RenderTexture.ReleaseTemporary(rt); if (read != null) Object.DestroyImmediate(read); }
        }

        static Color Seen(Color stored) => PropertyEncoding.IsGammaProject ? stored : new Color(Mathf.GammaToLinearSpace(stored.r), Mathf.GammaToLinearSpace(stored.g), Mathf.GammaToLinearSpace(stored.b), stored.a);

        /// <summary>The row between its pixels, clamped at both ends like a shader samples it.</summary>
        public static Func<float, Vector3> Sampled(Color[] row) => RampMath.Eval(new RampInput { samples = row });

        // ── Writing ──

        /// <summary>Has a packed mask saved as .scmask, which only names the originals. That works when every channel is one texture just as it lies on the mesh; otherwise the job stays a PNG.</summary>
        /// <param name="channels">The same as were packed; null = 1.</param>
        public static bool Editable(BakeJob job, IReadOnlyList<ScalarInput> channels, UvTransform mainUv)
        {
            var made = new MaskAsset.Channel[4];
            for (int i = 0; i < 4; i++) if (!ChannelOf(channels[i], mainUv, out made[i])) return false;
            return SaveAs(job, new MaskAsset(made));
        }

        static bool ChannelOf(ScalarInput v, UvTransform mainUv, out MaskAsset.Channel made)
        {
            made = new MaskAsset.Channel { fallback = 1f };
            if (v == null) return true;
            if (v.IsConstant) { made.fallback = v.Constant; return true; }
            if (!(v.tex?.texture is Texture2D tex) || v.mode != MaskMode.Weighted || v.times != null || v.tex.slice >= 0 || v.tex.uv != UvSource.Uv0 || v.tex.filter == FilterMode.Point) return false;
            if (!IsStill(BakeJobs.UvMatrix(v.tex, mainUv)) || !EditorUtility.IsPersistent(tex)) return false;
            // The importer of .scmask reads PNG and JPG files itself, past the import settings of the texture.
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(tex)) is TextureImporter ti && (ti.textureType != TextureImporterType.Default || IsPicture(ti.assetPath) && !BakeSources.CanDecode(ti.assetPath, ti, true))) return false;
            made.tex = tex;
            int one = v.SingleChannel;
            if (one >= 0 && v.scale == 1f && v.offset == 0f) made.mode = one;
            else if (one >= 0 && v.scale == -1f && v.offset == 1f) made.mode = 4 + one;
            else if (v.offset == 0f) { made.mode = v.weights == LumaWeights && v.scale == 1f ? MaskAsset.Luminance : MaskAsset.Custom; if (made.mode == MaskAsset.Custom) made.blend = v.weights * v.scale; }
            else return false;
            return true;
        }

        /// <summary>The texture lies on the mesh as the UV has it.</summary>
        public static bool IsStill(Matrix4x4 uv)
        {
            for (int row = 0; row < 2; row++) for (int col = 0; col < 3; col++) if (Mathf.Abs(uv[row, col] - (row == col ? 1f : 0f)) > 1e-4f) return false;
            return true;
        }

        static bool IsPicture(string path) { string e = Path.GetExtension(path).ToLowerInvariant(); return e == ".png" || e == ".jpg" || e == ".jpeg"; }

        /// <summary>An .scgradients with one layer per ramp. Null when the plan can't save one: no picture can take its place.</summary>
        /// <param name="worst">For each ramp, how far the farthest color is from it, as stored, 0–1.</param>
        public static BakeJob Gradients(IReadOnlyList<Func<float, Vector3>> ramps, out float[] worst)
        {
            worst = new float[ramps.Count];
            var gradients = new Gradient[ramps.Count];
            for (int i = 0; i < ramps.Count; i++) gradients[i] = Fit(ramps[i], out worst[i]);
            var job = new BakeJob { Kind = OutKind.Color, Name = "Gradients", FixedWidth = GradientsAsset.Size, FixedHeight = 1, WrapU = TextureWrapMode.Clamp, WrapV = TextureWrapMode.Clamp };
            foreach (var ramp in ramps) job.Steps.Add(new RampStep { Eval = ramp });
            return SaveAs(job, new GradientsAsset(gradients)) ? job : null;
        }

        // ── Ramp → at most eight keys ──

        const int MaxKeys = 8;

        /// <summary>The best keys there are, colors as stored. Pixel i of the file is the gradient at i / size and a shader reads it at (i + .5) / size: the keys lie where the pixels are, so that comes out right.</summary>
        public static Gradient Fit(Func<float, Vector3> ramp, out float worst)
        {
            const int n = GradientsAsset.Size;
            var p = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var c = ramp((i + 0.5f) / n);
                for (int ch = 0; ch < 3; ch++) p[i][ch] = Stored(c[ch]);
            }
            var keys = Keys(p);
            worst = 0f;
            for (int k = 1; k < keys.Count; k++)
                for (int i = keys[k - 1] + 1; i < keys[k]; i++)
                {
                    var d = Vector3.LerpUnclamped(p[keys[k - 1]], p[keys[k]], (float)(i - keys[k - 1]) / (keys[k] - keys[k - 1])) - p[i];
                    worst = Mathf.Max(worst, Mathf.Abs(d.x), Mathf.Abs(d.y), Mathf.Abs(d.z));
                }
            var gradient = new Gradient { mode = GradientMode.Blend };
            gradient.SetKeys(keys.Select(i => new GradientColorKey(new Color(p[i].x, p[i].y, p[i].z), i / (float)n)).ToArray(), new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return gradient;
        }

        static float Stored(float v) => PropertyEncoding.IsGammaProject ? Mathf.Clamp01(v) : Mathf.LinearToGammaSpace(Mathf.Clamp01(v));

        /// <summary>Which of the points to keep so that straight lines between them miss the others by as little as possible: for every point the cheapest way to get there with one key less.</summary>
        static List<int> Keys(Vector3[] p)
        {
            int n = p.Length;
            // Sums up to each point of 1 · v, k · v and v², so that the error of any line takes no loop.
            var sum = new double[n + 1, 3]; var slope = new double[n + 1, 3]; var square = new double[n + 1, 3]; var first = new double[n + 1]; var second = new double[n + 1];
            for (int i = 0; i < n; i++)
            {
                first[i + 1] = first[i] + i; second[i + 1] = second[i] + (double)i * i;
                for (int ch = 0; ch < 3; ch++) { double v = p[i][ch]; sum[i + 1, ch] = sum[i, ch] + v; slope[i + 1, ch] = slope[i, ch] + i * v; square[i + 1, ch] = square[i, ch] + v * v; }
            }
            double Cost(int from, int to)
            {
                if (to - from < 2) return 0;
                double error = 0, count = to - from - 1, ks = first[to] - first[from + 1], kk = second[to] - second[from + 1];
                for (int ch = 0; ch < 3; ch++)
                {
                    double b = ((double)p[to][ch] - p[from][ch]) / (to - from), a = p[from][ch] - b * from;
                    error += square[to, ch] - square[from + 1, ch] - 2 * a * (sum[to, ch] - sum[from + 1, ch]) - 2 * b * (slope[to, ch] - slope[from + 1, ch]) + a * a * count + 2 * a * b * ks + b * b * kk;
                }
                return Math.Max(0, error);
            }
            var cost = new double[MaxKeys + 1, n]; var before = new int[MaxKeys + 1, n];
            for (int i = 0; i < n; i++) cost[1, i] = i == 0 ? 0 : 1e9;
            int keys = 1;
            while (keys < MaxKeys)
            {
                keys++;
                for (int to = 0; to < n; to++)
                {
                    cost[keys, to] = 1e9;
                    for (int from = 0; from < to; from++)
                    {
                        double c = cost[keys - 1, from] + Cost(from, to);
                        if (c < cost[keys, to]) { cost[keys, to] = c; before[keys, to] = from; }
                    }
                }
                if (cost[keys, n - 1] < 1e-6 * n) break;
            }
            var kept = new List<int>();
            for (int at = n - 1; keys > 0; at = before[keys, at], keys--) kept.Insert(0, at);
            return kept;
        }
    }
}
