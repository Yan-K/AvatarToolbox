using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;

namespace YanK.MaterialConverter
{
    /// <summary>All effects of NonToon take their masks from one texture: each names a channel and has a remap, sat(x · mask + y). Here every effect says what it wants, and at the end the four channels are given out.</summary>
    internal sealed partial class NonToonWriter
    {
        sealed class MaskUse
        {
            public string module, effect;                          // the two parts of the property names
            public ModelField field;
            public int index = -1;
            public ScalarInput value;                              // null = everywhere
            public float strength = 1f;                            // multiplied into it
            public BakeJob picture;                                // instead of value: what is too much for one channel of a texture. Its brightness counts, after scale
            public float scale = 1f, middle = 1f;                  // middle = its average after that
            public Action drop;                                    // switches the effect off, for when there is no channel left

            public ScalarInput raw;                                // what the channel has to hold; null = a number
            public Vector2 remap;
            public int channel;
            public ReportEntry entry;

            public string Channel => NonToon.Of(module, effect + "MaskChannel");
            public string Remap => NonToon.Of(module, effect + "MaskRemap");
            public bool HasTexture => raw != null || picture != null;
        }

        /// <summary>Who comes first keeps its mask when there are more than four: emission on everything looks worst.</summary>
        static readonly string[] MaskOrder = { "LightBoost", "MatCapMultiply", "MatCapAdd", "RimLight", "RimShade", "Specular", "HairSpecular" };

        readonly List<MaskUse> _masks = new List<MaskUse>();
        /// <summary>The channel that is white everywhere; −1 = none. What has no mask reads the last one.</summary>
        int _white = 3;

        MaskUse Mask(string module, string effect, ModelField field, int index, ScalarInput value, float strength, Action drop)
        {
            var use = new MaskUse { module = module, effect = effect, field = field, index = index, value = value, strength = strength, drop = drop };
            _masks.Add(use);
            return use;
        }

        void Masks()
        {
            _masks.Sort((a, b) => Array.IndexOf(MaskOrder, a.effect) - Array.IndexOf(MaskOrder, b.effect));
            foreach (var use in _masks) Split(use);

            // The same picture needs only one channel, whatever the remaps do with it.
            var held = new List<MaskUse>();
            var left = new List<MaskUse>();
            foreach (var use in _masks.Where(u => u.HasTexture))
            {
                if (held.Any(h => SameMask(h.raw, use.raw) && h.picture == use.picture)) continue;
                if (held.Count < 4) held.Add(use); else left.Add(use);
            }
            foreach (var use in left)
            {
                string name = NonToon.Of(use.module, use.effect);
                _masks.Remove(use);
                use.drop();
                _result.report.RemoveAll(e => e.property != null && e.property.StartsWith(name, StringComparison.Ordinal));
                _result.bakes.RemoveAll(b => b.targetProperty == name);
                Lost(use.field, null, use.index, "maskChannels");
            }

            // A texture can stay as it is when its channels keep their places. The last channel is only taken when there is no other, so that what has no mask finds its white there.
            var places = new MaskUse[4];
            int Own(MaskUse use) => use.raw?.SingleChannel ?? -1;
            bool packed = held.All(h => Own(h) >= 0 && h.raw.tex.texture == held[0].raw.tex.texture) && held.Select(Own).Distinct().Count() == held.Count;
            foreach (var use in held) { int own = Own(use); use.channel = own >= 0 && (own < 3 || packed) && places[own] == null ? own : -1; if (use.channel >= 0) places[own] = use; }
            foreach (var use in held.Where(u => u.channel < 0)) { use.channel = Array.IndexOf(places, null); places[use.channel] = use; }
            foreach (var use in _masks.Where(u => u.HasTexture)) use.channel = held.First(h => SameMask(h.raw, use.raw) && h.picture == use.picture).channel;
            if (places[3] != null) _white = -1;

            if (held.Count == 0) { foreach (var use in _masks) Number(use, use.remap.y); return; }
            foreach (var use in _masks) use.entry = use.HasTexture ? Kept(use.field, "mask", use.Channel, use.index) : null;
            // In Map Only nothing is packed, so what is one texture already goes in as it is.
            bool asIs = _options.mapOnly && packed && Plain(held[0].raw.tex);
            if (!asIs && _options.CanBake(BakeKinds.Masks)) { AskForMask(places, Unmask(_white >= 0 ? _white : Array.IndexOf(places, null))); return; }

            // Without a new texture one of the originals can still take the slot, with all the masks that are in it.
            var direct = held.Where(h => h.raw != null && h.raw.SingleChannel >= 0 && Plain(h.raw.tex)).GroupBy(h => h.raw.tex.texture).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            t.SetTexture("_SharedMask", held.FirstOrDefault(h => h.raw?.tex.texture == direct && direct != null)?.raw.tex);
            _white = direct == null || Look(direct).Constant(3) is float a && a > 0.998f ? 3 : -1;
            Unmask(_white >= 0 ? _white : Enumerable.Range(0, 3).Where(i => Look(direct).Constant(i) > 0.998f).DefaultIfEmpty(-1).First());
            foreach (var use in _masks)
            {
                if (use.HasTexture && direct != null && use.raw?.tex.texture == direct && use.raw.SingleChannel >= 0) { use.channel = use.raw.SingleChannel; Textured(use); }
                else { Number(use, Middle(use)); if (use.entry != null) { use.entry.grade = Grade.Approx; use.entry.code = "bakeOff"; use.entry.args = new[] { BakeKinds.Masks.ToString() }; } }
            }
        }

        /// <summary>The light from behind goes by a channel as well, without a remap. Its default is alpha, where another mask may be by now.</summary>
        /// <param name="white">A channel that is white everywhere, or can be; −1 = none.</param>
        /// <returns>The channel that has to be white; −1 = none.</returns>
        int Unmask(int white)
        {
            if (m.backlight == null) return -1;
            if (white >= 0) t.SetInt("_BacklightMaskChannel", white); else Near(ModelField.Backlight, "mask", "_BacklightMaskChannel", "sharedMask");
            return white;
        }

        void AskForMask(MaskUse[] places, int white)
        {
            var channels = places.Select(p => p?.raw).ToArray();
            var job = BakeJobs.Pack(channels[0], channels[1], channels[2], channels[3], m.mainUv, Matrix4x4.identity);
            var pack = (PackStep)job.Steps[0];
            for (int i = 0; i < 4; i++) if (places[i]?.picture != null) pack.Rgba[i] = new ChannelJob { Src = new TexIn { Job = places[i].picture }, Weights = LumaWeights, Scale = places[i].scale };
            if (places.All(p => p?.picture == null)) ShaderCoreAssets.Editable(job, channels, m.mainUv);

            // Until the texture is there, every mask is as strong everywhere as it is on average.
            foreach (var use in _masks) Number(use, Middle(use));
            var reads = ColorWriteMask.Alpha;
            for (int i = 0; i < 3; i++) if (places[i] != null || i == white) reads |= Only(i);
            Bake(job, "_SharedMask", BakeKinds.Masks, _masks.First(u => u.HasTexture).field, _masks.First(u => u.HasTexture).index, reads, (target, h) =>
            {
                if (h.Error != null) { foreach (var use in _masks.Where(u => u.HasTexture)) Failed(use.entry, h, Grade.Approx); return; }
                if (h.IsConstant) { foreach (var use in _masks.Where(u => u.HasTexture)) Number(use, Mathf.Clamp01(h.Constant[use.channel] * use.remap.x + use.remap.y)); return; }
                target.SetBaked("_SharedMask", h.Texture);
                foreach (var use in _masks) if (use.HasTexture) Textured(use); else Number(use, use.remap.y);
            });
        }

        void Textured(MaskUse use)
        {
            t.SetInt(use.Channel, use.channel);
            t.SetVector(use.Remap, new Vector4(use.remap.x, use.remap.y, 0f, 0f));
        }

        /// <summary>The same strength everywhere.</summary>
        void Number(MaskUse use, float strength)
        {
            bool full = strength == 1f && _white >= 0;
            t.SetInt(use.Channel, _white >= 0 ? _white : 0);
            t.SetVector(use.Remap, full ? new Vector4(1f, 0f, 0f, 0f) : new Vector4(0f, strength, 0f, 0f));
        }

        /// <summary>What the channel has to hold, and what the remap can do. Both clamp at the end, so a multiplier behind the clamp can only move into the remap when nothing is cut off.</summary>
        void Split(MaskUse use)
        {
            if (use.picture != null) { use.remap = new Vector2(use.strength, 0f); return; }
            var v = Live(use.value);
            // A plain factor in front.
            for (; v != null && v.tex == null && !v.IsConstant; v = v.times) use.strength *= Mathf.Clamp01(v.scale + v.offset);
            if (v != null && !OnUv0(v)) { Near(use.field, "mask", use.Channel, "uvSet", use.index); v = ScalarInput.Const(Middle(v)); }
            if (v == null || v.IsConstant) { use.remap = new Vector2(0f, Mathf.Clamp01((v?.Constant ?? 1f) * use.strength)); return; }
            if (v.mode != MaskMode.Weighted)
            {
                if (!Look(v.tex).IsGray) Near(use.field, "mask", use.Channel, "maskGray", use.index);
                var alpha = v.mode == MaskMode.Rgba && Holes(v.tex) ? ScalarInput.From(v.tex, 3) : null;
                // Of a grey one any channel will do, and then the texture can stay.
                var gray = Look(v.tex).IsGray ? new Vector4(1f, 0f, 0f, 0f) : LumaWeights;
                if (alpha != null) alpha.times = v.times;
                v = new ScalarInput { tex = v.tex, weights = gray, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = alpha ?? v.times };
            }
            float low = v.offset, high = v.offset, k = use.strength * (v.times == null || !v.times.IsConstant ? 1f : v.times.Constant);
            for (int i = 0; i < 4; i++) { float part = v.weights[i] * v.scale; if (part < 0f) low += part; else high += part; }
            bool textured = v.times != null && !v.times.IsConstant, whole = low >= -1e-4f && high <= 1.0001f;
            if (textured || !whole && k != 1f)
            {
                use.raw = new ScalarInput { tex = v.tex, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = textured ? v.times : null };
                use.remap = new Vector2(k, 0f);
                return;
            }
            use.raw = new ScalarInput { tex = v.tex, weights = v.weights };
            use.remap = new Vector2(v.scale * k, v.offset * k);
        }

        static bool SameMask(ScalarInput a, ScalarInput b)
        {
            if (a == null || b == null) return a == b;
            return a.tex?.texture == b.tex?.texture && (a.tex == null || a.tex.slice == b.tex.slice && a.tex.uv == b.tex.uv && a.tex.uvBase == b.tex.uvBase && Same(BakeJobs.Matrix(a.tex.transform), BakeJobs.Matrix(b.tex.transform)))
                && a.mode == b.mode && a.weights == b.weights && a.scale == b.scale && a.offset == b.offset && SameMask(a.times, b.times);
        }

        float Middle(MaskUse use)
        {
            if (use.picture != null) return use.strength * use.middle;
            return use.raw == null ? use.remap.y : Mathf.Clamp01(Middle(use.raw) * use.remap.x + use.remap.y);
        }
    }
}
