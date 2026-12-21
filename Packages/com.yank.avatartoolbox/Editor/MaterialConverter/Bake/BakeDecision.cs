using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter.Bake
{
    /// <summary>Picture = its pixels end up in the result; Mask = only says how much of something; Table = colors are looked up in it, so it is not on the mesh at all.</summary>
    internal enum BakeRole { Picture, Mask, Table }

    /// <summary>A texture a job reads, and what for.</summary>
    internal readonly struct BakeInput
    {
        public readonly TexIn tex;
        public readonly BakeRole role;
        public readonly bool normal;

        BakeInput(TexIn tex, BakeRole role, bool normal = false) { this.tex = tex; this.role = role; this.normal = normal; }

        /// <summary>What one step reads, without what is inside other jobs.</summary>
        public static IEnumerable<BakeInput> Of(Step step) => Listed(step).Where(i => i.tex != null);

        static IEnumerable<BakeInput> Listed(Step step)
        {
            switch (step)
            {
                case PackStep s: foreach (var c in s.Rgba) if (c != null && !c.IsConstant) yield return new BakeInput(c.Src, BakeRole.Picture); break;
                case SampleStep s: yield return new BakeInput(s.Src, BakeRole.Picture); break;
                case LayerStep s: yield return new BakeInput(s.Src, BakeRole.Picture); yield return new BakeInput(s.Mask, BakeRole.Mask); break;
                case AdjustStep s:
                    yield return new BakeInput(s.Mask, BakeRole.Mask);
                    if (s.Gradation != null) yield return new BakeInput(new TexIn { Tex = s.Gradation, WrapU = TextureWrapMode.Clamp, WrapV = TextureWrapMode.Clamp }, BakeRole.Table);
                    break;
                case NormalStep s: yield return new BakeInput(s.A, BakeRole.Picture, true); yield return new BakeInput(s.B, BakeRole.Picture, true); yield return new BakeInput(s.Mask, BakeRole.Mask); break;
                case FlowStep s: yield return new BakeInput(s.BaseOrDiffuse, BakeRole.Picture); yield return new BakeInput(s.SpecularOrMetallic, BakeRole.Picture); break;
                case LutStep s: yield return new BakeInput(s.Base, BakeRole.Picture); yield return new BakeInput(s.Table, BakeRole.Table); break;
            }
        }

        /// <summary>Every texture of a job, also those of the jobs inside it.</summary>
        public static IEnumerable<BakeInput> All(BakeJob job)
        {
            foreach (var step in job.Steps)
                foreach (var input in Of(step))
                {
                    if (input.tex.Job == null) { if (input.tex.Tex != null) yield return input; continue; }
                    foreach (var inner in All(input.tex.Job)) yield return input.role == BakeRole.Picture ? inner : new BakeInput(inner.tex, inner.role == BakeRole.Table ? BakeRole.Table : input.role, inner.normal);
                }
        }
    }

    /// <summary>What can be said about a job without computing it: whether it needs a texture at all (q12 §7.1), where it is laid out and how large it gets (§1.4, §6.1).</summary>
    internal static class BakeDecision
    {
        /// <summary>Jobs that always end in a texture: there is no number to write instead of a normal map, and Solid is asked for because somebody needs a texture.</summary>
        public static bool MustBeTexture(BakeJob job) => job.Kind == OutKind.Normal || job.FixedWidth > 0 && job.Kind != OutKind.Ramp;

        /// <summary>Why a job can't be computed; null = it can.</summary>
        public static string Problem(BakeJob job)
        {
            if (job.Error != null) return job.Error;
            UvSource? set = null;
            foreach (var input in BakeInput.All(job))
            {
                var tex = input.tex.Tex;
                if (tex is RenderTexture) return Texts.T("ymcBake_live", tex.name);
                if (!(tex is Texture2D) && !(tex is Texture2DArray)) return Texts.T("ymcBake_notFlat", tex.name);
                if (input.role == BakeRole.Table) continue;
                if (set != null && set != input.tex.Set) return Texts.T("ymcBake_uvSets", tex.name);
                set = input.tex.Set;
            }
            return null;
        }

        // ── No texture needed ──

        /// <summary>A packed texture where every channel the target reads is a number.</summary>
        public static bool IsConstant(BakeJob job, TargetSlot slot, out Vector4 value)
        {
            value = Vector4.one;
            if (MustBeTexture(job) || job.Steps.Count != 1 || !(job.Steps[0] is PackStep pack)) return false;
            for (int i = 0; i < 4; i++)
            {
                var c = pack.Rgba[i];
                if (c != null && !c.IsConstant || c != null && c.Curve == Curve.HdrpDetail) { if (Reads(slot, i)) return false; continue; }
                if (c != null) value[i] = Number(c);
            }
            return true;
        }

        static float Number(ChannelJob c)
        {
            float x = Mathf.Clamp01(c.Fixed * c.Scale + c.Offset);
            x = c.Curve == Curve.Sqrt ? Mathf.Sqrt(x) : c.Curve == Curve.Square ? x * x : c.Curve == Curve.ToLinear ? Mathf.GammaToLinearSpace(x) : c.Curve == Curve.ToGamma ? Mathf.LinearToGammaSpace(x) : x;
            return Mathf.Clamp01(x * c.Scale2 + c.Offset2);
        }

        static bool Reads(TargetSlot slot, int channel) => (slot.ReadsChannels & (ColorWriteMask)(8 >> channel)) != 0;

        // ── The original is good enough ──

        /// <summary>Whether the target can use a texture of the source as it is. remaining = what its properties then have to do for each channel.</summary>
        public static bool IsOriginal(BakeJob job, TargetSlot slot, Func<Texture, Look> look, out TexIn original, out ChannelJob[] remaining, out Vector4? st)
        {
            original = null; remaining = null; st = null;
            if (job.Steps.Count != 1 || job.FixedWidth > 0) return false;
            var channels = Channels(job);
            if (channels == null) return false;
            for (int i = 0; i < 4; i++)
            {
                var src = channels[i].IsConstant ? null : channels[i].Src;
                if (src == null || !Reads(slot, i)) continue;
                if (src.Job != null || src.Clip || src.Slice >= 0) return false;
                if (original != null && (original.Tex != src.Tex || !Same(original.Uv, src.Uv))) return false;
                original = original ?? src;
            }
            if (original == null || !Place(original.Uv, job.OutUv, slot, out st)) return false;

            remaining = new ChannelJob[4];
            for (int i = 0; i < 4; i++)
            {
                var keep = remaining[i] = new ChannelJob { Src = original, Weights = One(i) };
                if (!Reads(slot, i)) continue;
                var c = channels[i];
                if (c.Curve != Curve.None || c.Scale2 != 1f && !Fits(c)) return false;
                float scale = c.Scale * c.Scale2, offset = ((c.IsConstant ? c.Fixed : c.Const) * c.Scale + c.Offset) * c.Scale2 + c.Offset2;
                if (c.IsConstant)
                {
                    // Only when the original has the same number everywhere in this channel, or one that can be multiplied up to it.
                    if (!(look(original.Tex).Constant(i) is float there)) return false;
                    if (Mathf.Abs(there - offset) < 0.002f) continue;
                    if (!slot.CanScale || there <= 0f) return false;
                    keep.Scale = offset / there;
                    continue;
                }
                int from = Single(c.Weights, out float weight);
                if (from != i && from != 3 && i != 3)
                {
                    // Any of r, g and b will do when they are all the same.
                    var rgb = (Vector3)c.Weights;
                    if (c.Weights.w == 0f && look(original.Tex).IsGray) { from = i; weight = rgb.x + rgb.y + rgb.z; }
                }
                if (from < 0 || from != i && !slot.CanPickChannel) return false;
                if (!Allowed(slot, scale * weight, offset)) return false;
                keep.Weights = One(from); keep.Scale = scale * weight; keep.Offset = offset;
            }
            return true;
        }

        /// <summary>The job as four independent channels of textures; null when it is more than that.</summary>
        static ChannelJob[] Channels(BakeJob job)
        {
            switch (job.Steps[0])
            {
                case PackStep s: return s.Rgba.Select(c => c ?? new ChannelJob { Weights = Vector4.zero, Const = 1f }).ToArray();
                case SampleStep s when s.Src != null:
                    return Enumerable.Range(0, 4).Select(i => i == 3 && (s.IgnoreTexAlpha || job.Kind == OutKind.Color)
                        ? new ChannelJob { Weights = Vector4.zero, Const = job.Kind == OutKind.Color ? 1f : s.Color.w }
                        : new ChannelJob { Src = s.Src, Weights = One(i), Scale = s.Color[i] }).ToArray();
                case NormalStep s when s.A != null && s.Blend == NormalBlend.FirstOnly && !s.FlipGA && !s.HdrpDetailLayout && !s.A.NormalAG:
                    return Enumerable.Range(0, 4).Select(i => new ChannelJob { Src = s.A, Weights = One(i), Scale = s.ScaleA }).ToArray();
                default: return null;
            }
        }

        static Vector4 One(int channel) { var w = Vector4.zero; w[channel] = 1f; return w; }

        /// <summary>The one channel that is read, −1 when there are several.</summary>
        static int Single(Vector4 weights, out float weight)
        {
            int found = -1; weight = 0f;
            for (int i = 0; i < 4; i++)
            {
                if (weights[i] == 0f) continue;
                if (found >= 0) return -1;
                found = i; weight = weights[i];
            }
            return found;
        }

        /// <summary>The first half of the formula stays inside 0–1, so leaving out the clamp in the middle changes nothing.</summary>
        static bool Fits(ChannelJob c)
        {
            float low = c.Const * c.Scale + c.Offset, high = low;
            for (int i = 0; i < 4; i++) { float part = c.Weights[i] * c.Scale; if (part < 0f) low += part; else high += part; }
            return low >= -1e-4f && high <= 1.0001f;
        }

        static bool Allowed(TargetSlot slot, float scale, float offset)
        {
            bool one = Mathf.Abs(scale - 1f) < 1e-4f, none = Mathf.Abs(offset) < 1e-4f;
            if ((one || slot.CanScale) && (none || slot.CanOffset)) return true;
            // k · (1 − x)
            return slot.CanInvert && scale < 0f && Mathf.Abs(scale + offset) < 1e-4f && (Mathf.Abs(scale + 1f) < 1e-4f || slot.CanScale);
        }

        // ── Uv ──

        static bool Same(Matrix4x4 a, Matrix4x4 b)
        {
            for (int y = 0; y < 2; y++) for (int x = 0; x < 3; x++) if (Mathf.Abs(a[y, x] - b[y, x]) > 1e-4f) return false;
            return true;
        }

        static bool IsSt(Matrix4x4 m) => Mathf.Abs(m.m01) < 1e-4f && Mathf.Abs(m.m10) < 1e-4f;

        /// <summary>Whether a texture laid out like wanted ends up in the right place. st = what its own tiling has to be for that.</summary>
        static bool Place(Matrix4x4 wanted, Matrix4x4 outUv, TargetSlot slot, out Vector4? st)
        {
            st = null;
            if (Same(wanted, outUv)) return true;
            if (!slot.HasOwnSt || !UvMath.Relative(wanted, outUv, out var own) || !IsSt(own)) return false;
            st = new Vector4(own.m00, own.m11, own.m02, own.m12);
            return true;
        }

        /// <summary>How the new texture is laid out (q12 §1.4). Only a slot with its own tiling leaves a choice: like the inputs when they all agree, otherwise so that every input repeats a whole number of times.</summary>
        public static Matrix4x4 Layout(BakeJob job, TargetSlot slot, out Vector4? st)
        {
            st = null;
            var inputs = BakeInput.All(job).Where(i => i.role != BakeRole.Table).Select(i => i.tex).ToList();
            if (!slot.HasOwnSt || inputs.Count == 0 || job.FixedWidth > 0 || inputs.Any(t => t.Clip)) return job.OutUv;
            if (inputs.All(t => Same(t.Uv, inputs[0].Uv)) && UvMath.Relative(inputs[0].Uv, inputs[0].Uv, out _) && Place(inputs[0].Uv, job.OutUv, slot, out st)) return inputs[0].Uv;

            int x = 0, y = 0;
            foreach (var t in inputs)
            {
                if (t.WrapU != TextureWrapMode.Repeat || t.WrapV != TextureWrapMode.Repeat || !UvMath.Relative(t.Uv, job.OutUv, out var m) || !IsSt(m) || !IsWhole(m.m00) || !IsWhole(m.m11)) return job.OutUv;
                x = CommonDivisor(x, Mathf.RoundToInt(Mathf.Abs(m.m00))); y = CommonDivisor(y, Mathf.RoundToInt(Mathf.Abs(m.m11)));
            }
            if (x <= 1 && y <= 1) return job.OutUv;
            st = new Vector4(x, y, 0f, 0f);
            return BakeJobs.Then(job.OutUv, UvMath.St(st.Value));
        }

        static bool IsWhole(float tiling) => Mathf.Abs(tiling) > 0.5f && Mathf.Abs(tiling - Mathf.Round(tiling)) < 1e-4f;
        static int CommonDivisor(int a, int b) { while (b != 0) { int rest = a % b; a = b; b = rest; } return a; }

        /// <summary>Whether the result is only right inside one tile of the uv.</summary>
        public static bool NeedsOneTile(BakeJob job, Matrix4x4 outUv)
        {
            foreach (var input in BakeInput.All(job))
            {
                if (input.role == BakeRole.Table || input.tex.Set == UvSource.MatCap) continue;
                if (input.tex.Clip) return true;
                if (!UvMath.Relative(input.tex.Uv, outUv, out var m) || !IsSt(m) || !IsWhole(m.m00) || !IsWhole(m.m11)) return true;
                // Without repeating it has to end where the result ends.
                if (input.tex.WrapU != TextureWrapMode.Repeat && !Fills(m.m00, m.m02) || input.tex.WrapV != TextureWrapMode.Repeat && !Fills(m.m11, m.m12)) return true;
            }
            return false;
        }

        /// <summary>0–1 comes out as 0–1, maybe the other way round.</summary>
        static bool Fills(float tiling, float offset) => Mathf.Abs(Mathf.Abs(tiling) - 1f) < 1e-4f && Mathf.Abs(offset - (tiling < 0f ? 1f : 0f)) < 1e-4f;

        // ── Size ──

        /// <param name="size">How large a texture is: in its file, and as it is imported.</param>
        /// <param name="import">The largest side it may have in the project: as sharp as the source is now, no more.</param>
        /// <param name="reduced">The limit makes it less sharp than the source is now.</param>
        public static void Size(BakeJob job, Matrix4x4 outUv, Func<Texture, (Vector2Int file, Vector2Int imported)> size, out int width, out int height, out int import, out bool reduced)
        {
            reduced = false;
            width = job.FixedWidth; height = job.FixedHeight; import = Mathf.Max(width, height);
            if (width > 0) return;
            Vector2 file = Vector2.zero, imported = Vector2.zero;
            bool color = job.Kind == OutKind.Color || job.Kind == OutKind.ColorAlpha;
            var inputs = BakeInput.All(job).Where(i => i.role != BakeRole.Table).ToList();
            // A large mask does not make the main texture any sharper.
            if (color && inputs.Any(i => i.role == BakeRole.Picture)) inputs.RemoveAll(i => i.role != BakeRole.Picture);
            foreach (var input in inputs)
            {
                var m = UvMath.Relative(input.tex.Uv, outUv, out var relative) ? relative : input.tex.Uv;
                var s = size(input.tex.Tex);
                file = Vector2.Max(file, Pixels(m, s.file)); imported = Vector2.Max(imported, Pixels(m, s.imported));
            }
            int limit = Mathf.Max(4, Mathf.NextPowerOfTwo(job.MaxSize + 1) / 2);   // a power of two, not above MaxSize
            width = Side(Mathf.Max(file.x, imported.x), limit); height = Side(Mathf.Max(file.y, imported.y), limit);
            import = Mathf.Max(Side(imported.x, limit), Side(imported.y, limit));
            reduced = imported.x > limit * 1.01f || imported.y > limit * 1.01f;
        }

        /// <summary>Pixels of the source along one side of the result.</summary>
        static Vector2 Pixels(Matrix4x4 m, Vector2Int s) =>
            new Vector2(new Vector2(m.m00 * s.x, m.m10 * s.y).magnitude, new Vector2(m.m01 * s.x, m.m11 * s.y).magnitude);

        static int Side(float pixels, int limit) => Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.CeilToInt(pixels * 0.999f)), 4, limit);

        /// <summary>What the pixels of a texture have in common. Looked at in 64×64.</summary>
        internal sealed class Look
        {
            readonly float?[] _constant = new float?[4];
            public readonly bool IsGray;
            public float? Constant(int channel) => _constant[channel];

            public Look(Color[] pixels, bool hasAlpha)
            {
                if (!hasAlpha) _constant[3] = 1f;
                if (pixels == null) return;
                IsGray = true;
                Vector4 low = pixels[0], high = low;
                foreach (var p in pixels)
                {
                    low = Vector4.Min(low, p); high = Vector4.Max(high, p);
                    if (Mathf.Max(p.r, p.g, p.b) - Mathf.Min(p.r, p.g, p.b) > 2f / 255f) IsGray = false;
                }
                for (int i = 0; i < 4; i++) if (_constant[i] == null && high[i] - low[i] < 1e-4f) _constant[i] = low[i];
            }

            public static Look At(Texture texture)
            {
                bool alpha = ImportedAs.HasAlpha(texture);
                var look = new Look(TextureStats.Small(texture), alpha);
                // Only the platform the editor is set to now has no room for it.
                if (alpha && !ImportedAs.HasRoomForAlpha(texture.graphicsFormat)) look._constant[3] = null;
                return look;
            }
        }
    }
}
