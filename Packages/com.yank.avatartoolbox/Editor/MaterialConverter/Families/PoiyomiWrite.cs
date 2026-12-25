using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;
using YanK.MaterialConverter.Bake;
using F = YanK.MaterialConverter.ModelField;

namespace YanK.MaterialConverter
{
    internal sealed partial class PoiyomiFamily
    {
        const string TwoPass = " Two Pass", World = " World";

        /// <summary>A shader of one kind, chosen in All Shaders (World, Grab Pass, Fur…): that one and no other. The plain Toon shaders stand for their line in the list, where the material picks the kind (ui.md §5).</summary>
        static bool IsExact(WriteOptions options) => options.variant != null && Plain(options.variant) != options.variant;

        public override Shader PickShader(MaterialModel model, WriteOptions options, out string variant)
        {
            bool own = model.native != null && model.source.familyId == Name && model.source.variant != null;
            var ids = IsExact(options) ? new[] { options.variant } : own && model.source.variant == FakeShadowId ? new[] { FakeShadowId } : Wanted(model, options, own).Distinct();
            foreach (string id in ids)
            {
                var v = Variant(id);
                if (v == null || !v.canWrite) continue;
                var shader = v.Load();
                if (shader != null) { variant = id; return shader; }
            }
            variant = null;
            return null;
        }

        /// <summary>From what fits best to what is enough. A line that was chosen keeps to its own shaders: fur is a line of its own.</summary>
        IEnumerable<string> Wanted(MaterialModel model, WriteOptions options, bool own)
        {
            string source = own ? Plain(model.source.variant) : null, kind = own ? model.source.variant.Substring(Plain(model.source.variant).Length) : "";
            // Property by property a material can stay exactly what it is.
            bool Moves(string id) => own && options.KeepsRenderState && model.native.compatKey != null && model.native.compatKey == Variant(id)?.compatKey;
            foreach (string start in options.variant != null ? new[] { options.variant } : Normal(source))
            {
                bool world = start.EndsWith(World, StringComparison.Ordinal);
                if (options.variant == null && kind == World) yield return start + World;
                if (!world && kind != World && kind != "" && Moves(start + kind)) yield return start + kind;
                if (!world && model.fur != null && options.variant == null) yield return start + " + Lil Fur";
                // Glass shows what is behind it. Gems do the same in another way, for which there is nothing here.
                if (!world && model.refraction != null && model.gem == null) yield return start + " Grab Pass";
                if (!world && kind == " Outline Early") yield return start + kind;
                yield return start;
            }
        }

        static string[] Normal(string source)
        {
            bool urp = ActivePipeline.Current == PipelineMask.Urp;
            var usual = urp ? new[] { "10.0 Toon URP" } : new[] { "10.0 Toon", "9.3 Toon" };
            return source == "9.3 Toon" && !urp ? new[] { "9.3 Toon", "10.0 Toon" } : usual;
        }

        /// <summary>"10.0 Toon URP Grab Pass" → "10.0 Toon URP".</summary>
        static string Plain(string variant) { var m = Regex.Match(variant, @"^\S+ \w+(?: URP)?"); return m.Success ? m.Value : variant; }

        public override void Write(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (variant == FakeShadowId) { WriteFakeShadow(model, target, result); return; }
            new PoiyomiWriter(model, target, variant, options, result).Write();
            // Only here the tiling of the source is known: a new main texture takes it away from _MainTex.
            if (model.darkEmission != null && model.emissions.Count == 0) new PoiyomiWriter(model, target, variant, new WriteOptions { allowBake = false }, new WriteResult()).DarkTextures(model.darkEmission);
        }

        /// <summary>Its texture and its mask are there already when the slots can show them (PoiyomiWriter.DarkTextures).</summary>
        public override bool WriteDarkEmission(EmissionBlock dark, IMaterialAccess target, string variant)
        {
            if (!target.Has("_EnableEmission")) return false;
            Texture In(string slot) => target.GetTexture(slot, TexRole.Color, UvBase.Raw)?.texture;
            if (dark.map?.texture != null && In("_EmissionMap") != dark.map.texture || DarkReader.IsMasked(dark) && In("_EmissionMask") == null) return false;
            float strength = dark.strength * DarkReader.Part(dark);
            // Up to 20 here, the rest goes into the color.
            target.SetColor("_EmissionColor", dark.color * Mathf.Max(strength / 20f, 1f), 1f);
            target.SetFloat("_EmissionStrength", Mathf.Clamp(strength, 0f, 20f));
            target.SetFloat("_EmissionBaseColorAsMap", dark.albedoTint);
            target.SetFloat("_EnableEmission", dark.off ? 0f : 1f);
            if (!dark.off) target.Material.globalIlluminationFlags = dark.gi;
            PoiyomiKeywords.Apply(target);
            return true;
        }

        static void WriteFakeShadow(MaterialModel m, IMaterialAccess t, WriteResult result)
        {
            t.SetTexture("_MainTex", m.baseColor.map);
            t.SetColor("_Color", m.baseColor.color, m.baseColor.opacity);
            t.SetFloat("_Cull", (float)m.surface.cull);
            if (m.surface.zWrite != null) t.SetFloat("_ZWrite", m.surface.zWrite == true ? 1f : 0f);
            result.report.Add(new ReportEntry { field = F.BaseColor, member = nameof(BaseBlock.color), property = "_Color" });
        }

        public override bool WriteNative(NativeBag native, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            if (!base.WriteNative(native, target, variant, options, result)) return false;
            if (variant == FakeShadowId) return true;
            bool urp = Variant(variant).pipelines == PipelineMask.Urp;
            result.finish = t =>
            {
                PoiyomiKeywords.Apply(t);
                // The standard places of Cutout and TransClipping are 100 later in URP.
                int queue = native.renderQueue;
                if (urp && (queue == 2450 || queue == 2460)) t.SetQueue(queue + 100); else if (!urp && (queue == 2550 || queue == 2560)) t.SetQueue(queue - 100);
            };
            return true;
        }
    }

    /// <summary>The keywords that go with the numbers and textures of a material. Every property says itself which one it switches, so this is the same for all versions (q5 §5.9).</summary>
    internal static class PoiyomiKeywords
    {
        static readonly Regex s_attribute = new Regex(@"^(ThryToggle|Toggle|KeywordEnum)(?:\((.*)\))?$", RegexOptions.Compiled);

        /// <summary>Properties of the type Float, and textures; the inspector looks at no others.</summary>
        public static SortedSet<string> Of(IEnumerable<(string name, bool texture, string[] attributes)> properties, Func<string, float> number, Func<string, bool> filled)
        {
            var on = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (name, texture, attributes) in properties)
            {
                if (texture) { if (attributes.Contains("TextureKeyword") && filled(name)) on.Add("PROP_" + name.TrimStart('_').ToUpperInvariant()); continue; }
                foreach (string attribute in attributes)
                {
                    var match = s_attribute.Match(attribute);
                    if (!match.Success) continue;
                    string kind = match.Groups[1].Value;
                    var args = match.Groups[2].Success ? match.Groups[2].Value.Split(',').Select(a => a.Trim()).ToArray() : Array.Empty<string>();
                    float value = number(name);
                    if (kind == "KeywordEnum") { if (value >= 0f && value < args.Length) on.Add((name + "_" + args[(int)value].Replace(' ', '_')).ToUpperInvariant()); }
                    else if (value != 1f) continue;
                    else if (args.Length > 0) { if (args[0] != "true" && args[0] != "false") on.Add(args[0]); }
                    else if (kind == "Toggle") on.Add(name.ToUpperInvariant() + "_ON");
                }
            }
            return on;
        }

        /// <summary>Switches on what belongs on, and everything else off.</summary>
        public static void Apply(IMaterialAccess target)
        {
            var own = target.Material; var shader = own.shader;
            var wanted = Of(Enumerable.Range(0, shader.GetPropertyCount())
                .Select(i => (name: shader.GetPropertyName(i), type: shader.GetPropertyType(i), i)).Where(p => p.type == ShaderPropertyType.Float || p.type == ShaderPropertyType.Texture)
                .Select(p => (p.name, p.type == ShaderPropertyType.Texture, shader.GetPropertyAttributes(p.i))), own.GetFloat, name => own.GetTexture(name) != null);
            foreach (string k in own.shaderKeywords) if (!wanted.Contains(k)) target.SetKeyword(k, false);
            foreach (string k in wanted) target.SetKeyword(k, true);
        }
    }

    /// <summary>Model → Poiyomi Toon 10.0 or 9.3. The material is new, with the shader's defaults; those that do something by themselves are switched off here. Textures go in as they are whenever the slot can show them that way;
    /// otherwise a new one is asked for, and until it is there the material has what comes closest without it. This file has the slots, the render states, the color, the layers and the normals.</summary>
    internal sealed partial class PoiyomiWriter
    {
        readonly MaterialModel m;
        readonly IMaterialAccess t;
        readonly WriteOptions _options;
        readonly WriteResult _result;
        readonly bool _ten, _urp, _grab, _fur;                     // _ten = 10.0, otherwise 9.3
        readonly UvSource _setUv;                                  // the UV set the main texture is on
        readonly UvTransform _set;                                 // what that set as a whole does; null = nothing
        readonly UvTransform _main = new UvTransform();            // what is then left of the main UV for each texture
        readonly bool _turns;                                      // the main UV is rotated
        ColorValue _tint = ColorValue.White;                       // what else the main color is multiplied by
        bool _flow;                                                // the main texture comes out of a change from Specular to Metallic

        public PoiyomiWriter(MaterialModel model, IMaterialAccess target, string variant, WriteOptions options, WriteResult result)
        {
            m = model; t = target; _options = options; _result = result;
            _ten = !variant.StartsWith("9", StringComparison.Ordinal); _urp = variant.Contains("URP"); _grab = variant.Contains("Grab Pass"); _fur = variant.Contains("Lil Fur");

            var u = model.mainUv;
            _main.tiling = u.tiling; _main.offset = u.offset; _main.scroll = u.scroll;
            _turns = u.rotation != 0f || u.rotationSpeed != 0f;
            _setUv = Live(model.baseColor.map)?.uv ?? UvSource.Uv0;
            if (!_turns || !_ten || _setUv > UvSource.Uv3) return;
            // Only a whole UV set can turn, around its middle. Another center is a step to the side afterwards.
            _set = new UvTransform { rotation = u.rotation, rotationSpeed = u.rotationSpeed };
            Vector2 off = u.pivot - Vector2.one * .5f, aside = off - Turn(off, u.rotation);
            if (u.order == UvOrder.TileThenRotate) { _set.tiling = u.tiling; _set.offset = u.offset; _main.tiling = Vector2.one; _main.offset = aside; }
            else _main.offset = aside * u.tiling + u.offset;
        }

        bool SeesAlpha => Mode != SurfaceMode.Opaque;
        SurfaceMode Mode => m.surface.mode == SurfaceMode.Opaque && m.surface.cutoff != null ? SurfaceMode.Cutout : m.surface.mode;
        bool Can(BakeKinds kind) => _options.CanBake(kind);

        public void Write()
        {
            MainUv();
            Surface();
            Lighting();
            Shine();
            Base();
            Alpha();
            Layers();
            Normals();
            Detail();
            Height();
            Occlusion();
            Matcaps();
            Rims();
            Emissions();
            Outline();
            Effects();
            _result.finish = Finish;
        }

        // ── Report ──

        ReportEntry Add(Grade grade, F field, string member, string property, string code, int index, params string[] args)
        {
            var entry = new ReportEntry { grade = grade, field = field, member = member, property = property, code = code, index = index, args = args };
            _result.report.Add(entry);
            return entry;
        }

        ReportEntry Kept(F field, string member, string property, int index = -1) => Add(Grade.Exact, field, member, property, null, index);
        ReportEntry Near(F field, string member, string property, string code, int index = -1, params string[] args) => Add(Grade.Approx, field, member, property, code, index, args);
        ReportEntry Lost(F field, string member = null, int index = -1, string code = "notInTarget") => Add(Grade.Dropped, field, member, null, code, index);
        void LostIf(bool on, F field, string member = null, int index = -1) { if (on) Lost(field, member, index); }
        void Warn(string code, string property) => _result.report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, property = property });
        /// <summary>The user does not want textures of this kind.</summary>
        ReportEntry Off(BakeKinds kind, Grade grade, F field, string member, string property, int index = -1) => Add(grade, field, member, property, "bakeOff", index, kind.ToString());
        static void Failed(ReportEntry entry, BakeHandle handle) { entry.grade = Grade.Dropped; entry.code = "bakeFailed"; entry.args = new[] { handle.Error }; }

        /// <summary>Writes a number and says where it went.</summary>
        void Number(string property, float value, F field, string member, int index = -1) { t.SetFloat(property, value); Kept(field, member, property, index); }
        void Set(string property, float value) => t.SetFloat(property, value);
        void Flag(string property, bool on) => t.SetFloat(property, on ? 1f : 0f);
        /// <summary>For what is only on or off here.</summary>
        void Switch(string property, float amount, F field, string member, int index = -1)
        {
            Flag(property, amount >= .5f);
            if (amount == 0f || amount == 1f) Kept(field, member, property, index); else Near(field, member, property, "onOff", index);
        }

        // ── Texture slots ──

        /// <summary>Where a texture goes, and what the report calls it.</summary>
        readonly struct At
        {
            public readonly string property, member; public readonly F field; public readonly int index;
            public At(string property, F field, string member, int index = -1) { this.property = property; this.field = field; this.member = member; this.index = index; }
        }

        static Vector2 Turn(Vector2 v, float degrees)
        {
            float sin = Mathf.Sin(degrees * Mathf.Deg2Rad), cos = Mathf.Cos(degrees * Mathf.Deg2Rad);
            return new Vector2(v.x * cos - v.y * sin, v.x * sin + v.y * cos);
        }

        static TexInput Live(TexInput tex) => tex?.texture != null ? tex : null;

        static ScalarInput Live(ScalarInput v)
        {
            if (v == null || Live(v.tex) == v.tex && Live(v.times) == v.times) return v;
            return new ScalarInput { tex = Live(v.tex), mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = Live(v.times), sourceProperty = v.sourceProperty };
        }

        /// <summary>Its alpha is not white everywhere, so it makes a difference whether the shader looks at it.</summary>
        static bool AlphaMatters(TexInput tex)
        {
            if (tex?.texture == null || !ImportedAs.HasAlpha(tex.texture)) return false;
            var pixels = TextureStats.HasGpu ? TextureStats.Small(tex.texture) : null;
            return pixels == null || pixels.Any(p => p.a < .99f);
        }

        /// <summary>Whether two inputs read the same spot of the same texture.</summary>
        static bool Same(TexInput a, TexInput b) => a != null && b != null && a.texture == b.texture && a.slice == b.slice && a.uv == b.uv && a.uvBase == b.uvBase && BakeJobs.Matrix(a.transform) == BakeJobs.Matrix(b.transform)
            && a.transform.scroll == b.transform.scroll && a.transform.rotationSpeed == b.transform.rotationSpeed;

        /// <summary>The same without the alpha of map, for slots where that counts anyway.</summary>
        static ScalarInput WithoutAlpha(ScalarInput v, TexInput map, ref bool found)
        {
            if (v == null || found) return v;
            if (v.mode == MaskMode.Weighted && v.weights == new Vector4(0f, 0f, 0f, 1f) && v.scale == 1f && v.offset == 0f && Same(v.tex, map)) { found = true; return v.times; }
            var rest = WithoutAlpha(v.times, map, ref found);
            return !found ? v : new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = rest, sourceProperty = v.sourceProperty };
        }

        static bool OnSet(ScalarInput v, UvSource set) { for (; v != null; v = v.times) if (v.tex != null && v.tex.uv != set) return false; return true; }
        static TexInput First(ScalarInput v) { for (; v != null; v = v.times) if (v.tex != null) return v.tex; return null; }

        /// <summary>What the original UV goes through before the tiling of a slot.</summary>
        Matrix4x4 Before(UvSource set) => set == _setUv && _set != null ? BakeJobs.Matrix(_set) : Matrix4x4.identity;

        static int SetNumber(UvSource uv) => uv <= UvSource.Uv3 ? (int)uv : uv == UvSource.World ? 5 : uv == UvSource.Object ? 8 : uv == UvSource.MatCap ? 9 : uv == UvSource.Screen ? 10 : 0;

        /// <summary>Tiling, offset and movement for the slot itself. A slot can't turn.</summary>
        /// <param name="still">The rotation that gets lost does not move, so a new texture could have it.</param>
        UvTransform Own(TexInput tex, out bool exact, out bool still)
        {
            var o = tex.transform;
            bool main = tex.uvBase == UvBase.Main, first = tex.uv == _setUv;
            var own = new UvTransform { tiling = o.tiling, offset = o.offset, scroll = o.scroll };
            if (main) { own.tiling = _main.tiling * o.tiling; own.offset = _main.offset * o.tiling + o.offset; own.scroll = _main.scroll * o.tiling + o.scroll; }
            // With the whole set turning, what did not turn before turns along, and what is on another set does not.
            bool along = main ? !_turns || _set != null && first : _set == null || !first;
            exact = along && o.rotation == 0f && o.rotationSpeed == 0f;
            still = o.rotationSpeed == 0f && m.mainUv.rotationSpeed == 0f;
            return own;
        }

        static bool Moves(UvTransform own) => own.scroll != Vector2.zero;

        void Put(in At at, TexInput tex, UvTransform own)
        {
            t.SetTexture(at.property, tex);
            Lay(at, tex.uv, own);
        }

        void Lay(in At at, UvSource uv, UvTransform own)
        {
            t.SetTiling(at.property, own.tiling, own.offset);
            if (!own.IsIdentity && at.property != "_MainTex") Kept(F.TexOwnTiling, null, at.property + "_ST", at.index);
            string set = at.property + "UV", pan = at.property + "Pan";
            if (t.Has(set)) { t.SetFloat(set, SetNumber(uv)); if (uv != UvSource.Uv0) { if (uv == UvSource.Other) Near(at.field, at.member, set, "uvSet", at.index); else Kept(F.TexUvSet, null, set, at.index); } }
            else if (uv != UvSource.Uv0 && uv != UvSource.MatCap) Near(at.field, at.member, at.property, "uvSet", at.index);
            if (t.Has(pan)) t.SetVector(pan, own.scroll * 20f);
            else if (Moves(own)) Near(at.field, at.member, at.property, "uvMotion", at.index);
        }

        /// <param name="then">What else changes once the new texture is there.</param>
        BakeRequest Bake(in At at, BakeJob job, BakeKinds kind, ColorWriteMask reads = ColorWriteMask.All, Action<IMaterialAccess, BakeHandle> then = null)
        {
            string property = at.property;
            var request = new BakeRequest
            {
                job = job, targetProperty = property, kind = kind, field = at.field, index = at.index, slot = new TargetSlot { ReadsChannels = reads, HasOwnSt = true },
                apply = (x, h) =>
                {
                    if (h.Error != null) return;
                    x.SetBaked(property, h.IsConstant ? null : h.Texture);
                    // Without a St it is laid out like the mesh.
                    var st = h.St ?? new Vector4(1f, 1f, 0f, 0f);
                    x.SetTiling(property, new Vector2(st.x, st.y), new Vector2(st.z, st.w));
                    then?.Invoke(x, h);
                }
            };
            _result.bakes.Add(request);
            return request;
        }

        /// <summary>What properties still have to multiply a finished texture by.</summary>
        static Vector4 Rest(BakeHandle h)
        {
            var k = h.IsConstant ? h.Constant : Vector4.one;
            for (int i = 0; i < 4; i++)
            {
                if (h.Remaining?[i] != null) k[i] *= h.Remaining[i].Scale * h.Remaining[i].Scale2;
                if (i < 3) k[i] *= h.HdrScale[i];
            }
            return k;
        }

        const ColorWriteMask Rgb = ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue;
        static ColorWriteMask Only(int channel) => (ColorWriteMask)(8 >> channel);

        /// <summary>Puts a texture into its slot: as it is when that shows the same, otherwise laid out anew by job. True = it was asked for.</summary>
        /// <param name="plain">Only the uv can be in the way.</param>
        bool Place(in At at, TexInput tex, bool plain, BakeKinds kind, Func<Matrix4x4, BakeJob> job, ColorWriteMask reads = ColorWriteMask.All, Action<IMaterialAccess, BakeHandle> then = null)
        {
            var own = Own(tex, out bool exact, out bool still);
            bool flat = tex.slice < 0;
            if (flat) Put(at, tex, own); else Lay(at, tex.uv, own);
            if (plain && flat && (exact || !still))
            {
                if (exact) Kept(at.field, at.member, at.property, at.index); else Near(at.field, at.member, at.property, "uvMotion", at.index);
                return false;
            }
            if (!Can(kind)) { Off(kind, flat ? Grade.Approx : Grade.Dropped, at.field, at.member, at.property, at.index); return false; }
            Add(Grade.Baked, at.field, at.member, at.property, null, at.index);
            Bake(at, job(Before(tex.uv)), kind, reads, then);
            if (!still) Near(at.field, at.member, at.property, "uvMotion", at.index);
            return true;
        }

        /// <summary>A texture of which all four channels count, or only the color.</summary>
        bool Picture(in At at, TexInput tex, BakeKinds kind, bool ignoreAlpha = false, AdjustBlock adjust = null)
        {
            bool fill = ignoreAlpha && AlphaMatters(tex);
            return Place(at, tex, !fill && adjust == null, kind, outUv => BakeJobs.BaseStack(new BaseStackInput { baseColor = new BaseBlock { map = tex, ignoreMapAlpha = fill, adjust = adjust }, includeColor = false }, m.mainUv, outUv));
        }

        /// <summary>v = raw × scale + offset, so that the last two can go into properties. raw = null: it is the number offset.</summary>
        static void Split(ScalarInput v, out ScalarInput raw, out float scale, out float offset)
        {
            raw = null; scale = 0f; offset = 1f;
            if (v == null) return;
            if (v.IsConstant) { offset = v.Constant; return; }
            raw = v; scale = 1f; offset = 0f;
            if (v.tex == null || v.times != null && !v.times.IsConstant || v.mode != MaskMode.Weighted && (v.scale != 1f || v.offset != 0f)) return;
            float k = v.times?.Constant ?? 1f, low = v.offset, high = v.offset;
            if (v.mode == MaskMode.Weighted) for (int i = 0; i < 4; i++) { float part = v.weights[i] * v.scale; low += Mathf.Min(0f, part); high += Mathf.Max(0f, part); }
            // Clamped first and multiplied then is only the same when there is nothing to clamp.
            if (k != 1f && v.clamp01 && (low < -1e-4f || high > 1.0001f)) return;
            raw = new ScalarInput { tex = v.tex, mode = v.mode, weights = v.weights };
            scale = v.scale * k; offset = v.offset * k;
        }

        /// <summary>The number to take when its texture can't be used: the middle of what it can give.</summary>
        static float Middle(ScalarInput v)
        {
            if (v == null) return 1f;
            if (v.IsConstant) return v.Constant;
            var c = v.tex == null ? Color.white : TextureStats.HasGpu ? TextureStats.Average(v.tex.texture) : Color.gray;
            float x = v.mode == MaskMode.Weighted ? Vector4.Dot(v.weights, c) : new ColorValue(c.r, c.g, c.b).Luma;
            return Mathf.Clamp01(x * v.scale + v.offset) * Middle(v.times);
        }

        /// <summary>One channel of a texture and nothing else. −1 = it is more than that.</summary>
        static int ChannelOf(ScalarInput raw) => raw?.tex != null && raw.tex.slice < 0 && raw.times == null && raw.scale == 1f && raw.offset == 0f ? raw.SingleChannel : -1;

        /// <summary>The texture can go into a slot as it is.</summary>
        bool Fits(TexInput tex) { Own(tex, out bool exact, out bool still); return exact || !still; }

        /// <summary>One number out of a colored mask. In a gray texture that is any of its channels, so that can stay as it is.</summary>
        ScalarInput Gray(in At at, ScalarInput v)
        {
            if (v?.tex == null || v.mode == MaskMode.Weighted) return v;
            bool gray = BakeDecision.Look.At(v.tex.texture).IsGray;
            if (!gray) Near(at.field, at.member, at.property, "maskGray", at.index);
            var times = v.times;
            if (v.mode == MaskMode.Rgba && AlphaMatters(v.tex)) { times = ScalarInput.From(v.tex, 3); times.times = v.times; }
            return new ScalarInput { tex = v.tex, weights = gray ? new Vector4(1f, 0f, 0f, 0f) : BakeJobs.LumaWeights, scale = v.scale, offset = v.offset, clamp01 = v.clamp01, times = times, sourceProperty = v.sourceProperty };
        }

        /// <summary>Puts a number into a slot that reads one channel. Returns what a property still has to multiply by; 1 = nothing.</summary>
        /// <param name="channel">The property that chooses the channel; null = it is always reads.</param>
        /// <param name="invert">The property for 1 − value; null = there is none.</param>
        float Mask(in At at, ScalarInput v, string channel = null, string invert = null, int reads = 0, BakeKinds kind = BakeKinds.Masks)
        {
            v = Gray(at, Live(v));
            Split(v, out var raw, out float k, out float o);
            if (raw == null) return o;
            int c = ChannelOf(raw);
            // k·c, or k·(1 − c).
            bool turned = invert != null && k < 0f && Mathf.Abs(k + o) < 1e-4f && o <= 1.0001f;
            if (c >= 0 && (channel != null || c == reads) && Fits(raw.tex) && (turned || o == 0f && k > 0f && k <= 1.0001f))
            {
                var own = Own(raw.tex, out bool exact, out _);
                Put(at, raw.tex, own);
                if (exact) Kept(at.field, at.member, at.property, at.index); else Near(at.field, at.member, at.property, "uvMotion", at.index);
                if (channel != null) Set(channel, c);
                if (turned) Set(invert, 1f);
                return turned ? o : k;
            }
            if (o != 0f || k <= 0f || k > 1f) { raw = v; k = 1f; }
            return Channel(at, raw, channel, reads, kind) ? k : Middle(v);
        }

        /// <summary>Makes a texture with v in the channel reads. False = it can't be made, and the report has the reason.</summary>
        bool Channel(in At at, ScalarInput v, string channel, int reads, BakeKinds kind)
        {
            var first = First(v);
            if (!OnSet(v, first.uv)) { Near(at.field, at.member, null, "average", at.index); return false; }
            if (!Can(kind)) { Off(kind, Grade.Approx, at.field, at.member, at.property, at.index); return false; }
            Pack(at, first, kind, reads == 3 ? new[] { null, null, null, v } : new[] { v, v, v, null }, Only(reads));
            if (channel != null) Set(channel, reads);
            return true;
        }

        /// <summary>Four numbers in one new texture, laid out like like.</summary>
        void Pack(in At at, TexInput like, BakeKinds kind, ScalarInput[] v, ColorWriteMask reads, Action<IMaterialAccess, BakeHandle> then = null)
        {
            Lay(at, like.uv, new UvTransform { scroll = Own(like, out _, out bool still).scroll });
            Add(Grade.Baked, at.field, at.member, at.property, null, at.index);
            Bake(at, BakeJobs.Pack(v[0], v[1], v[2], v[3], m.mainUv, Before(like.uv)), kind, reads, then);
            if (!still) Near(at.field, at.member, at.property, "uvMotion", at.index);
        }

        /// <summary>A slot whose color is a color and whose alpha is a strength. Returns what the strength still has to be multiplied by.</summary>
        float Tinted(in At at, TexInput map, ScalarInput mask, BakeKinds kind = BakeKinds.Masks)
        {
            map = Live(map); mask = Live(mask);
            Split(mask, out var raw, out float k, out float o);
            if (raw == null) { if (map != null) Picture(at, map, kind, true); return o; }
            if (o != 0f || k <= 0f || k > 1f) { raw = mask; k = 1f; }
            // Put in as it is, the color of the mask would count as well.
            if (map == null) return Channel(at, raw, null, 3, kind) ? k : Middle(mask);
            if (Same(raw.tex, map) && ChannelOf(raw) == 3) { Picture(at, map, kind); return k; }
            if (!OnSet(raw, map.uv)) { Picture(at, map, kind, true); Near(at.field, "mask", null, "average", at.index); return Middle(mask); }
            if (!Can(kind)) { Picture(at, map, kind, true); Off(kind, Grade.Approx, at.field, "mask", null, at.index); return Middle(mask); }
            var both = new BaseStackInput { baseColor = new BaseBlock { map = map, ignoreMapAlpha = true }, includeColor = false, alpha = new AlphaBlock { mask = raw, combine = AlphaCombine.Replace } };
            Place(at, map, false, kind, outUv => BakeJobs.BaseStack(both, m.mainUv, outUv));
            return k;
        }

        /// <summary>The slot has a texture, or gets a new one.</summary>
        bool Filled(string property) => t.GetTexture(property, TexRole.Data, UvBase.Raw) != null || _result.bakes.Any(b => b.targetProperty == property);

        // ── Render states ──

        void MainUv()
        {
            if (_turns)
            {
                if (_set == null) Near(F.MainUvMotion, nameof(UvTransform.rotation), null, "uvMotion");
                else
                {
                    string n = ((int)_setUv).ToString();
                    t.SetVector("_UVSettingsTiling" + n, _set.tiling); t.SetVector("_UVSettingsOffset" + n, _set.offset);
                    Set("_UVSettingsAngle" + n, _set.rotation); Set("_UVSettingsRotate" + n, _set.rotationSpeed);
                    if (m.mainUv.rotationSpeed != 0f && m.mainUv.pivot != Vector2.one * .5f) Near(F.MainUvMotion, nameof(UvTransform.pivot), "_UVSettingsRotate" + n, "uvMotion"); else Kept(F.MainUvMotion, nameof(UvTransform.rotation), "_UVSettingsAngle" + n);
                }
            }
            LostIf(m.uvMotionMask != null, F.MainUvMotion, nameof(MaterialModel.uvMotionMask));
            if (!m.shiftBackfaceUv) return;
            if (_ten) Number("_UVSettingsShiftBackfaceUV", 1f, F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv)); else Lost(F.MainUvTiling, nameof(MaterialModel.shiftBackfaceUv));
        }

        /// <summary>What the Rendering Preset menu sets. Nobody picks it here, so every single value is written (q5 §3.7).</summary>
        void Surface()
        {
            var s = m.surface;
            int preset = 2; BlendMode src = BlendMode.SrcAlpha, dst = BlendMode.OneMinusSrcAlpha;
            string type = "Transparent"; float cutoff = 0f; bool writes = false, multiplied = false;
            switch (Mode)
            {
                case SurfaceMode.Opaque: preset = 0; src = BlendMode.One; dst = BlendMode.Zero; type = "Opaque"; writes = true; break;
                case SurfaceMode.Cutout: preset = 1; src = BlendMode.One; dst = BlendMode.Zero; type = "TransparentCutout"; writes = true; cutoff = .5f; break;
                case SurfaceMode.Transparent:
                    multiplied = Stays();
                    if (multiplied) src = BlendMode.One;
                    if (PoiyomiModes.IsTransClipping(s)) { preset = 9; type = "TransparentCutout"; } else if (!multiplied) cutoff = PoiyomiModes.FadeCutoff;
                    Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_Mode");
                    break;
                case SurfaceMode.PremultipliedTexture: preset = 3; src = BlendMode.One; Kept(F.SurfacePremultipliedTexture, null, "_Mode"); break;
                case SurfaceMode.Additive:
                    preset = 4; multiplied = !Blending.IgnoresAlpha(s) && Stays(); src = multiplied || Blending.IgnoresAlpha(s) ? BlendMode.One : BlendMode.SrcAlpha; dst = BlendMode.One;
                    Kept(F.SurfaceAdditive, nameof(SurfaceBlock.mode), "_Mode"); break;
                case SurfaceMode.SoftAdditive: preset = 5; multiplied = FadesFirst(); src = BlendMode.OneMinusDstColor; dst = BlendMode.One; Kept(F.SurfaceAdditive, nameof(SurfaceBlock.mode), "_Mode"); break;
                case SurfaceMode.Multiply: preset = 6; multiplied = FadesFirst(); src = BlendMode.DstColor; dst = multiplied ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero; Kept(F.SurfaceMultiply, nameof(SurfaceBlock.mode), "_Mode"); break;
                case SurfaceMode.Multiply2x:
                    preset = 7; src = BlendMode.DstColor; dst = BlendMode.SrcColor;
                    if (Blending.AlphaVaries(m)) Near(F.SurfaceMultiply, nameof(SurfaceBlock.mode), "_Mode", "blendClose"); else Kept(F.SurfaceMultiply, nameof(SurfaceBlock.mode), "_Mode");
                    break;
                default: src = s.srcColor; dst = s.dstColor; Kept(F.SurfaceTransparent, nameof(SurfaceBlock.mode), "_SrcBlend"); break;
            }
            bool opaque = Mode == SurfaceMode.Opaque, custom = Mode == SurfaceMode.Custom;
            // With every other number the pass for further lights multiplies by alpha once more. Grab Pass has a menu of its own (_GrabMode) instead.
            if (t.Has("_Mode")) Set("_Mode", multiplied ? 3 : preset);
            Set("_SrcBlend", (float)src); Set("_DstBlend", (float)dst); Set("_SrcBlendAlpha", custom ? (float)s.srcAlpha : 1f); Set("_DstBlendAlpha", custom ? (float)s.dstAlpha : 1f);
            Set("_BlendOp", custom ? (float)s.colorOp : 0f); Set("_BlendOpAlpha", custom ? (float)s.alphaOp : 4f);
            Set("_AddSrcBlend", (float)src); Set("_AddDstBlend", 1f); Set("_AddSrcBlendAlpha", 0f); Set("_AddDstBlendAlpha", 1f);
            Set("_OutlineSrcBlend", (float)src); Set("_OutlineDstBlend", (float)dst); Set("_OutlineSrcBlendAlpha", 1f); Set("_OutlineDstBlendAlpha", opaque ? 0f : 1f); Set("_OutlineBlendOp", 0f); Set("_OutlineBlendOpAlpha", 4f);
            Set("_Cutoff", opaque ? 0f : s.cutoff ?? cutoff);
            if (s.cutoff != null) Kept(F.SurfaceCutout, nameof(SurfaceBlock.cutoff), "_Cutoff");
            if (!opaque && s.shadowCutoff != null && s.shadowCutoff != s.cutoff) Lost(F.SurfaceCutout, nameof(SurfaceBlock.shadowCutoff));
            Flag("_AlphaForceOpaque", opaque); Flag("_AlphaPremultiply", multiplied);
            Flag("_AlphaToCoverage", s.alphaToMask);
            // Without it whatever is above the cutoff gets see-through with MSAA.
            if (t.Has("_AlphaSharpenedA2C")) Flag("_AlphaSharpenedA2C", s.alphaToMask);
            Flag("_ZWrite", s.zWrite ?? writes);
            Set("_ZTest", (float)s.zTest); Set("_OffsetFactor", s.offsetFactor); Set("_OffsetUnits", s.offsetUnits); Set("_ColorMask", (float)s.colorMask);
            if (s.casterBias != 0f) Add(Grade.Dropped, F.None, nameof(SurfaceBlock.casterBias), null, "unsupported", -1, "shadowBias");
            Set("_Cull", (float)s.cull);
            if (s.cull != CullMode.Back) Kept(F.SurfaceCull, nameof(SurfaceBlock.cull), "_Cull");
            Flag("_FlipBackfaceNormals", s.flipBackNormal);
            if (s.flipBackNormal) Kept(F.SurfaceFlipBackNormal, nameof(SurfaceBlock.flipBackNormal), "_FlipBackfaceNormals");
            Flag("_IgnoreFog", !s.fog);
            if (s.dither && !opaque) { Set("_AlphaDithering", 1f); Set("_AlphaDitherGradient", 1f); Near(F.SurfaceDither, nameof(SurfaceBlock.dither), "_AlphaDithering", "ditherPattern"); }
            if (s.depthPrepass) { if (t.Has("_RenderingEarlyZEnabled")) Set("_RenderingEarlyZEnabled", 1f); else Lost(F.SurfaceTransparent, nameof(SurfaceBlock.depthPrepass)); }
            t.SetTag("RenderType", type);
            if (s.stencil != null) { Stencil("_Stencil", s.stencil); Kept(F.SurfaceStencil, nameof(SurfaceBlock.stencil), "_StencilRef"); }

            if (s.backFace == null) return;
            Set("_BackFaceEnabled", 1f); Set("_BackFaceReplaceAlpha", 0f);
            t.SetColor("_BackFaceColor", s.backFace.color, s.backFace.strength);
            if (s.backFace.order == LightOrder.BeforeLighting) Kept(F.SurfaceBackFace, null, "_BackFaceColor"); else Near(F.SurfaceBackFace, null, "_BackFaceColor", "beforeLight");
        }

        /// <summary>Whether highlights, reflections and emission stay where the surface is transparent. Here that is one decision for all of them.</summary>
        bool Stays()
        {
            var fades = Fading();
            if (fades.Contains(true) && fades.Contains(false)) Near(F.PbrFadeSplit, null, "_AlphaPremultiply", "fadeTogether"); else if (fades.Count > 0) Kept(F.PbrFadeSplit, null, "_AlphaPremultiply");
            return fades.Count(x => !x) * 2 > fades.Count;
        }

        /// <summary>Soft additive and multiplying only fade when the shader multiplies by alpha first, and what shines does not fade along then.</summary>
        bool FadesFirst()
        {
            if (Blending.IgnoresAlpha(m.surface) || !Blending.AlphaVaries(m)) return false;
            if (Fading().Contains(true)) Near(F.PbrFadeSplit, null, "_AlphaPremultiply", "fadeTogether");
            return true;
        }

        /// <summary>Of everything that shines: whether it fades with the surface.</summary>
        List<bool> Fading()
        {
            var fades = m.emissions.Select(e => e.fadeWithAlpha).Concat(m.matcaps.Where(x => x.order == LightOrder.AfterLighting).Select(x => x.fadeWithAlpha)).Concat(m.rims.Where(x => x.order == LightOrder.AfterLighting).Select(x => x.fadeWithAlpha)).ToList();
            if (m.pbr != null && (m.pbr.highlight > 0f || m.pbr.environment > 0f || m.pbr.clearCoat != null)) fades.Add(m.pbr.fadeWithAlpha);
            if (m.toonSpec != null) fades.Add(m.toonSpec.fadeWithAlpha);
            if (m.glitter != null) fades.Add(m.glitter.fadeWithAlpha);
            return fades;
        }

        /// <summary>The shader has one set of settings for both sides and one for each side. Which of them counts is not certain, so all are the same.</summary>
        void Stencil(string prefix, StencilBlock s)
        {
            Set(prefix + "Type", 0f); Set(prefix + "Ref", s.reference); Set(prefix + "ReadMask", s.readMask); Set(prefix + "WriteMask", s.writeMask);
            foreach (string side in new[] { "", "Front", "Back" })
            {
                Set(prefix + side + "PassOp", (float)s.pass); Set(prefix + side + "FailOp", (float)s.fail); Set(prefix + side + "ZFailOp", (float)s.zFail); Set(prefix + side + "CompareFunction", (float)s.compare);
            }
        }

        void Finish(IMaterialAccess target)
        {
            var own = target.Material;
            PoiyomiKeywords.Apply(target);
            if (!m.surface.castShadow) target.SetPass("ShadowCaster", false);
            if (m.emissions.Count > 0) own.globalIlluminationFlags = m.emissions[0].gi;
            if (!string.IsNullOrEmpty(m.extra.vrcFallback)) { target.SetTag("VRCFallback", m.extra.vrcFallback); Kept(F.VrcFallback, nameof(ExtraBlock.vrcFallback), null); }
            if (_options.Toggle(ConverterSettings.PoiMarkAnimatedToggle)) MarkAnimated(target, m.source.animatedProperties);
            target.SetQueue(PoiyomiModes.Queue(m.surface, _urp) + m.surface.queueOffset);
            if (m.surface.queueOffset != 0) Kept(F.SurfaceQueue, nameof(SurfaceBlock.queueOffset), null);
        }

        /// <summary>Keeps properties changeable when the material gets locked. Names the target does not have are left out.</summary>
        internal static void MarkAnimated(IMaterialAccess target, IEnumerable<string> properties)
        {
            foreach (string name in properties) if (target.Has(name)) target.SetTag(name + "Animated", "1");
        }

        // ── Base color ──

        /// <summary>What has to be painted into the main texture, because there is no other place for it.</summary>
        readonly List<LayerBlock> _merged = new List<LayerBlock>();
        readonly List<ReportEntry> _mergedEntries = new List<ReportEntry>();

        void Base()
        {
            var b = m.baseColor;
            var map = Live(b.map);
            var at = new At("_MainTex", F.BaseMap, nameof(BaseBlock.map));
            if (map != null)
            {
                var own = Own(map, out bool exact, out _);
                if (map.slice < 0) Put(at, map, own); else Lay(at, map.uv, own);
                if (_main.tiling != Vector2.one || _main.offset != Vector2.zero || _set != null) Kept(F.MainUvTiling, null, "_MainTex_ST");
                if (Moves(own)) Kept(F.MainUvMotion, nameof(UvTransform.scroll), "_MainTexPan");
                if (!exact && (!_turns || _set != null)) Near(F.BaseMap, nameof(BaseBlock.map), "_MainTex", "uvMotion");
            }
            Flag("_MainIgnoreTexAlpha", b.ignoreMapAlpha);
            if (b.vertexColor > 0f || b.vertexAlpha > 0f)
            {
                Set("_MainVertexColoringEnabled", 1f); Flag("_MainVertexColoringLinearSpace", b.vertexColorIsSrgb);
                Number("_MainVertexColoring", b.vertexColor, F.BaseVertexColor, nameof(BaseBlock.vertexColor)); Number("_MainUseVertexColorAlpha", b.vertexAlpha, F.BaseVertexColor, nameof(BaseBlock.vertexAlpha));
            }

            // Without a texture an adjustment changes the color alone.
            var color = b.color;
            var adjust = b.adjust != null && b.adjust.ops.Count > 0 ? b.adjust : null;
            if (map == null && adjust != null && adjust.mask == null && adjust.ops.All(o => o.kind != ColorOpKind.GradientMap && o.mask == null))
            {
                foreach (var op in adjust.ops) if (op.kind == ColorOpKind.Brightness) color *= op.amount;
                adjust = null;
            }
            t.SetColor("_Color", color * _tint, b.opacity);
            Kept(F.BaseColor, nameof(BaseBlock.color), "_Color");

            PlanLayers();
            bool paints = adjust != null && !FitsAdjust(adjust), slice = map != null && map.slice >= 0, flows = _flow && (map != null || _merged.Count > 0 || Live(m.pbr.specularMap) != null);
            if (adjust != null && (!paints || !Can(BakeKinds.MainColor)))
            {
                WriteAdjust(adjust);
                if (paints) { Off(BakeKinds.MainColor, Grade.Approx, F.BaseAdjust, nameof(BaseBlock.adjust), "_MainColorAdjustToggle"); paints = false; }
            }
            if (slice && !Can(BakeKinds.MainColor)) { Off(BakeKinds.MainColor, Grade.Dropped, F.BaseMap, nameof(BaseBlock.map), null); slice = false; }
            if (!paints && !slice && !flows && _merged.Count == 0) { if (map != null) Kept(F.BaseMap, nameof(BaseBlock.map), "_MainTex"); return; }

            if (paints) _mergedEntries.Add(Add(Grade.Baked, F.BaseAdjust, null, null, "merged", -1));
            // Layers lie on the finished color, so that has to be in the texture as well.
            bool include = _merged.Count > 0 || flows;
            var block = new BaseBlock { map = map, color = b.color * _tint, opacity = b.opacity, ignoreMapAlpha = b.ignoreMapAlpha || !SeesAlpha, adjust = paints ? b.adjust : null };
            var set = map?.uv ?? UvSource.Uv0;
            var job = flows ? BakeJobs.Workflow(block, m.pbr, FlowOut.Base, m.mainUv, Before(set)) : BakeJobs.BaseStack(new BaseStackInput { baseColor = block, includeColor = include, layers = _merged }, m.mainUv, Before(set));
            var rest = include ? ColorValue.White : color * _tint; float opacity = include ? 1f : b.opacity; bool sees = SeesAlpha;
            var entries = _mergedEntries;
            var request = Bake(at, job, BakeKinds.MainColor, sees ? ColorWriteMask.All : Rgb, (x, h) =>
            {
                var k = Rest(h);
                x.SetColor("_Color", rest * new ColorValue(k.x, k.y, k.z), sees ? opacity * k.w : b.opacity);
                if (include) x.SetFloat("_MainIgnoreTexAlpha", sees ? 0f : 1f);
            });
            var land = request.apply;
            request.apply = (x, h) => { if (h.Error != null) foreach (var entry in entries) Failed(entry, h); land(x, h); };
        }

        static int Rank(ColorOpKind kind) => kind == ColorOpKind.HueHsv || kind == ColorOpKind.HueOklab ? 0 : kind == ColorOpKind.GradientMap ? 1 : kind == ColorOpKind.Gamma ? 2 : kind == ColorOpKind.SaturationLuma ? 3 : kind == ColorOpKind.Brightness ? 4 : -1;

        static bool InOrder(AdjustBlock adjust)
        {
            int last = -1;
            foreach (var op in adjust.ops) { int rank = Rank(op.kind); if (rank <= last) return false; last = rank; }
            return true;
        }

        /// <summary>The color is in it before it is adjusted. Hue and saturation do not care about a gray one, gamma does.</summary>
        bool FitsAdjust(AdjustBlock adjust)
        {
            var c = m.baseColor.color;
            bool gray = Mathf.Abs(c.r - c.g) < 1e-3f && Mathf.Abs(c.g - c.b) < 1e-3f, white = gray && Mathf.Abs(c.r - 1f) < 1e-3f;
            return InOrder(adjust) && (white || adjust.ops.All(o => o.kind == ColorOpKind.Brightness || gray && o.kind != ColorOpKind.Gamma && o.kind != ColorOpKind.GradientMap));
        }

        void WriteAdjust(AdjustBlock adjust)
        {
            Set("_MainColorAdjustToggle", 1f);
            var mask = new ScalarInput[4];
            foreach (var op in adjust.ops)
            {
                string name = null; int channel = 0; float value = op.amount;
                switch (op.kind)
                {
                    case ColorOpKind.HueHsv: case ColorOpKind.HueOklab: case ColorOpKind.HueGrayAxis:
                        Set("_MainHueShiftToggle", 1f); Set("_MainHueShiftColorSpace", op.kind == ColorOpKind.HueOklab ? 0f : 1f); name = "_MainHueShift"; value = Mathf.Repeat(op.amount / 360f, 1f); break;
                    case ColorOpKind.GradientMap:
                        if (Live(op.gradient) == null) continue;
                        Set("_ColorGradingToggle", 1f); t.SetTexture("_MainGradationTex", op.gradient); name = "_MainGradationStrength"; channel = -1; break;
                    case ColorOpKind.Gamma: name = "_MainGamma"; channel = 3; break;
                    case ColorOpKind.SaturationHsv: case ColorOpKind.SaturationLuma: name = "_Saturation"; channel = 2; value -= 1f; break;
                    case ColorOpKind.Brightness: name = "_MainBrightness"; channel = 1; value -= 1f; break;
                    default: Lost(F.BaseAdjust, op.kind.ToString()); continue;
                }
                Number(name, value, F.BaseAdjust, op.kind.ToString());
                var own = Live(op.mask) ?? Live(adjust.mask);
                if (own == null) continue;
                if (channel >= 0) mask[channel] = own; else Near(F.BaseAdjust, nameof(AdjustBlock.mask), name, "sharedMask");
            }
            Packed(new At("_MainColorAdjustTexture", F.BaseAdjust, nameof(AdjustBlock.mask)), mask);
        }

        /// <summary>Numbers that each have their own channel of one texture. Null = 1. False = the slot stays empty.</summary>
        bool Packed(in At at, ScalarInput[] v, BakeKinds kind = BakeKinds.Masks, int count = 4)
        {
            var first = v.Select(First).FirstOrDefault(x => x != null);
            if (first == null && v.All(x => x == null || x.IsConstant && x.Constant == 1f)) return false;
            if (first != null && first.slice < 0 && Fits(first) && Enumerable.Range(0, count).All(i => v[i] != null && ChannelOf(v[i]) == i && Same(v[i].tex, first)))
            {
                Put(at, first, Own(first, out _, out _)); Kept(at.field, at.member, at.property, at.index);
                return true;
            }
            if (first == null || v.Any(x => !OnSet(x, first.uv))) { Near(at.field, at.member, null, "average", at.index); return false; }
            if (!Can(kind)) { Off(kind, Grade.Dropped, at.field, at.member, null, at.index); return false; }
            var reads = (ColorWriteMask)0;
            for (int i = 0; i < count; i++) reads |= Only(i);
            Pack(at, first, kind, new[] { v[0], v[1], v[2], v[3] }, reads);
            return true;
        }

        // ── Alpha ──

        void Alpha()
        {
            var a = m.alpha;
            if (a == null || !SeesAlpha) return;
            float scale = a.scale, offset = a.offset, opacity = m.baseColor.opacity;
            bool ignores = m.baseColor.ignoreMapAlpha, replaces = a.combine == AlphaCombine.Replace;
            Split(Live(a.mask), out var raw, out float k, out float o);
            if (a.mask != null && raw == null)
            {
                // The mask is a number, so it can go into the others.
                if (replaces) { opacity = o; ignores = true; } else if (a.combine == AlphaCombine.Multiply) opacity *= o; else offset += (a.combine == AlphaCombine.Add ? o : -o) * scale;
            }
            if (raw == null || !replaces) opacity *= scale;
            if (raw != null && a.combine != AlphaCombine.Multiply) { k *= scale; o *= scale; }
            if (raw != null && !AlphaMask(a, raw, k, o)) { float middle = Middle(a.mask); if (replaces) { opacity = middle * scale; ignores = true; } else if (a.combine == AlphaCombine.Multiply) opacity *= middle; }
            // A new main texture has the opacity in it, if it had to have the color.
            var color = t.GetColor("_Color", ColorValue.White, out _);
            t.SetColor("_Color", color, opacity); Flag("_MainIgnoreTexAlpha", ignores);
            if (opacity != m.baseColor.opacity) KeepOpacity(opacity / Mathf.Max(m.baseColor.opacity, 1e-4f));
            if (offset != 0f) Number("_AlphaMod", offset, F.AlphaMask, nameof(AlphaBlock.offset));
            if (a.fresnel is FresnelAlphaBlock f)
            {
                Set("_AlphaFresnel", 1f); Set("_AlphaFresnelSharpness", f.sharpness); Set("_AlphaFresnelWidth", f.width); Flag("_AlphaFresnelInvert", f.invert);
                Number("_AlphaFresnelAlpha", f.strength, F.AlphaFresnel, nameof(FresnelAlphaBlock.strength));
            }
        }

        /// <summary>The request for the main texture writes the color itself once it is there.</summary>
        void KeepOpacity(float times)
        {
            var request = _result.bakes.FirstOrDefault(r => r.targetProperty == "_MainTex");
            if (request == null) return;
            var land = request.apply;
            request.apply = (x, h) => { land(x, h); if (h.Error != null) return; var c = x.GetColor("_Color", ColorValue.White, out float alpha); x.SetColor("_Color", c, alpha * times); };
        }

        /// <summary>strength × mask + value, or for the other way round 1 − (strength × mask + value). Before 10.0 inverting also turns the sign of the value.</summary>
        bool AlphaMask(AlphaBlock a, ScalarInput raw, float k, float o)
        {
            var at = new At("_AlphaMask", F.AlphaMask, nameof(AlphaBlock.mask));
            int c = ChannelOf(raw);
            bool weighted = _ten && c < 0 && raw.tex != null && raw.tex.slice < 0 && raw.times == null && raw.scale == 1f && raw.offset == 0f && raw.mode == MaskMode.Weighted && Enumerable.Range(0, 4).All(i => raw.weights[i] >= 0f && raw.weights[i] <= 1f);
            if ((weighted || c >= 0 && (_ten || c == 0)) && Fits(raw.tex))
            {
                Put(at, raw.tex, Own(raw.tex, out _, out _)); Kept(at.field, at.member, at.property);
                var use = weighted ? raw.weights : Vector4.zero;
                if (!weighted) use[c] = 1f;
                if (_ten) { for (int i = 0; i < 4; i++) Set("_AlphaMask" + "RGBA"[i], use[i]); Set("_AlphaMaskChannelBlendMode", weighted ? 7f : c == 0 ? 2f : 0f); }
            }
            else if (!Channel(at, raw, null, 0, BakeKinds.Masks)) return false;
            Set("_MainAlphaMaskMode", a.combine == AlphaCombine.Replace ? 1f : a.combine == AlphaCombine.Multiply ? 2f : a.combine == AlphaCombine.Add ? 3f : 4f);
            bool inverts = k < 0f;
            Flag("_AlphaMaskInvert", inverts);
            Number("_AlphaMaskBlendStrength", Mathf.Abs(k), F.AlphaMask, nameof(ScalarInput.scale));
            Set("_AlphaMaskValue", !inverts ? o : _ten ? 1f - o : o - 1f);
            return true;
        }

        // ── Layers ──

        /// <summary>One of the four decals.</summary>
        sealed class Decal { public LayerBlock layer; public int index; public float lit, glow; public bool black; }

        readonly List<Decal> _decals = new List<Decal>();

        /// <summary>A detail texture that does not multiply is a layer here, below the others.</summary>
        LayerBlock DetailLayer()
        {
            var d = m.detail;
            if (d == null || Live(d.albedo) == null || d.mode != DetailMode.Add && d.mode != DetailMode.AlphaBlend && d.mode != DetailMode.Overlay && d.mode != DetailMode.Screen) return null;
            return new LayerBlock
            {
                map = d.albedo, strength = Mathf.Clamp01(d.strength), mask = d.mask, blend = d.mode == DetailMode.Add ? BlendKind.Add : d.mode == DetailMode.Overlay ? BlendKind.Overlay : d.mode == DetailMode.Screen ? BlendKind.Screen : BlendKind.Normal
            };
        }

        static int Decals(LayerBlock l) => l.lit < 1f && l.blend == BlendKind.Normal ? 2 : 1;

        /// <summary>Four decals; what is below them is painted into the main texture.</summary>
        void PlanLayers()
        {
            var all = m.layers.Select((layer, index) => (layer, index, field: F.Layers)).ToList();
            if (DetailLayer() is LayerBlock detail) all.Insert(0, (detail, -1, F.DetailAlbedo));
            for (int i = all.Count - 1; i >= 0; i--) if (all[i].layer.flipbook != null) { Lost(F.LayerFlipbook, null, all[i].index); all.RemoveAt(i); }

            int from = all.Count, used = 0;
            while (from > 0 && used + Decals(all[from - 1].layer) <= 4) used += Decals(all[--from].layer);
            for (int i = 0; i < from; i++)
            {
                var (layer, index, field) = all[i];
                string reason = Unmergeable(layer);
                if (reason != null) Lost(field, null, index, reason);
                else if (!Can(BakeKinds.MainColor)) Off(BakeKinds.MainColor, Grade.Dropped, field, null, null, index);
                else { _merged.Add(layer); _mergedEntries.Add(Add(Grade.Baked, field, null, null, "merged", index)); }
            }
            foreach (var (layer, index, _) in all.Skip(from))
            {
                float lit = Mathf.Clamp01(layer.lit);
                // Without light it has to cover what is below it and then glow: two decals, the first one is black.
                if (Decals(layer) == 2) { _decals.Add(new Decal { layer = layer, index = index, lit = 1f, black = lit == 0f }); _decals.Add(new Decal { layer = layer, index = index, glow = 1f - lit }); }
                else if (layer.blend == BlendKind.Add) _decals.Add(new Decal { layer = layer, index = index, lit = lit, glow = 1f - lit });
                else _decals.Add(new Decal { layer = layer, index = index, lit = 1f });
            }
        }

        /// <summary>Why it can't be painted into the main texture; null = it can.</summary>
        string Unmergeable(LayerBlock l)
        {
            var set = Live(m.baseColor.map)?.uv ?? UvSource.Uv0;
            if (l.map != null && l.map.uv != set || !OnSet(Live(l.mask), set)) return "uvSet";
            return l.lit < 1f || l.faces != FaceSide.Both || l.side != LayerSide.Both || l.mirror != LayerMirror.None || l.map != null && l.map.transform.HasMotion ? "layerNotFlat" : null;
        }

        void Layers()
        {
            var strength = DecalMasks();
            for (int n = 0; n < _decals.Count; n++) WriteDecal(n, _decals[n], strength[n]);
        }

        /// <summary>One texture has the masks of all decals, and each of them reads a channel of it: the ones without a mask need a white one. Returns what is left for their strength.</summary>
        float[] DecalMasks()
        {
            var left = Enumerable.Repeat(1f, 4).ToArray(); var raw = new ScalarInput[4];
            for (int n = 0; n < _decals.Count; n++)
            {
                var v = Live(_decals[n].layer.mask);
                Split(v, out raw[n], out float k, out float o);
                if (raw[n] == null) left[n] = o; else if (o != 0f || k <= 0f || k > 1f) raw[n] = v; else left[n] = k;
            }
            var first = raw.Select(First).FirstOrDefault(x => x != null);
            if (first == null) return left;
            var at = new At("_DecalMask", F.Layers, nameof(LayerBlock.mask));
            if (Fits(first) && Enumerable.Range(0, _decals.Count).All(n => raw[n] != null && ChannelOf(raw[n]) >= 0 && Same(raw[n].tex, first)))
            {
                Put(at, first, Own(first, out _, out _));
                for (int n = 0; n < _decals.Count; n++) { Set("_Decal" + n + "MaskChannel", ChannelOf(raw[n])); Kept(at.field, at.member, at.property, _decals[n].index); }
                return left;
            }
            for (int n = 0; n < _decals.Count; n++) if (raw[n] != null && (!OnSet(raw[n], first.uv) || !Can(BakeKinds.Masks)))
            {
                if (Can(BakeKinds.Masks)) Near(at.field, at.member, null, "average", _decals[n].index); else Off(BakeKinds.Masks, Grade.Approx, at.field, at.member, null, _decals[n].index);
                left[n] *= Middle(raw[n]); raw[n] = null;
            }
            if (raw.All(v => v == null)) return left;
            for (int n = 0; n < 4; n++) Set("_Decal" + n + "MaskChannel", n);
            Pack(at, first, BakeKinds.Masks, raw, ColorWriteMask.All);
            return left;
        }

        void WriteDecal(int n, Decal d, float masked)
        {
            string s = PoiyomiNames.Suffix(n), own = "_Decal" + n;
            var l = d.layer; int i = d.index;
            float strength = l.strength * masked;
            Set("_DecalEnabled" + s, 1f);
            var map = Live(l.map);
            var at = new At("_DecalTexture" + s, F.Layers, nameof(LayerBlock.map), i);
            bool paints = l.adjust != null && l.adjust.ops.Count > 0 && !DecalAdjust(l.adjust, s, i, map != null);
            if (map != null) PlaceDecal(at, s, l, map, paints ? l.adjust : null); else Flag("_DecalTiled" + s, !l.clipToRect);
            t.SetColor("_DecalColor" + s, d.black ? ColorValue.Black : l.color, 1f);
            Kept(F.Layers, nameof(LayerBlock.color), "_DecalColor" + s, i);
            float covers = strength * d.lit;
            Set("_DecalBlendAlpha" + s, Mathf.Min(covers, 1f));
            // More than all of it only makes a difference where the texture is partly transparent.
            if (covers > 1f) Set("_DecalAlphaIntensity" + s, covers);
            Kept(F.Layers, nameof(LayerBlock.strength), "_DecalBlendAlpha" + s, i);
            Set("_DecalEmissionStrength" + s, strength * d.glow);
            Set("_DecalBlendType" + s, PoiyomiBlend.Layer(l.blend)); Kept(F.LayerBlend, nameof(LayerBlock.blend), "_DecalBlendType" + s, i);
            if (l.lit < 1f && d.glow > 0f) { if (l.lit > 0f && l.blend == BlendKind.Normal) Near(F.LayerUnlit, nameof(LayerBlock.lit), "_DecalEmissionStrength" + s, "blendClose", i); else Kept(F.LayerUnlit, nameof(LayerBlock.lit), "_DecalEmissionStrength" + s, i); }
            // Multiplied comes out the same before and after the light.
            else if (l.lit < 1f && !d.black && l.blend != BlendKind.Normal && l.blend != BlendKind.Multiply) Near(F.LayerUnlit, nameof(LayerBlock.lit), null, "beforeLight", i);
            if (l.alphaCombine is AlphaCombine combine && SeesAlpha && d.lit > 0f)
            {
                Set("_DecalOverrideAlpha" + s, combine == AlphaCombine.Replace ? 1f : combine == AlphaCombine.Multiply ? 2f : combine == AlphaCombine.Add ? 3f : 4f);
                Near(F.Layers, nameof(LayerBlock.alphaCombine), "_DecalOverrideAlpha" + s, "layerAlpha", i);
            }
            Set(own + "FaceMask", l.faces == FaceSide.Front ? 1f : l.faces == FaceSide.Back ? 2f : 0f);
            bool flips = (l.mirror & LayerMirror.FlipMirrored) != 0;
            Set("_DecalMirroredUVMode" + s, l.side == LayerSide.LeftOnly ? 2f : l.side == LayerSide.RightOnly ? flips ? 4f : 3f : flips ? 1f : 0f);
            Set("_DecalSymmetryMode" + s, (l.mirror & LayerMirror.FlipCopy) != 0 ? 2f : (l.mirror & LayerMirror.Copy) != 0 ? 1f : 0f);
        }

        /// <summary>A decal is a rectangle with a center, a size and an angle; the texture goes over it once, or repeats from there. Only it can be turned.</summary>
        void PlaceDecal(in At at, string s, LayerBlock l, TexInput map, AdjustBlock adjust)
        {
            var o = map.transform;
            bool turns = o.rotation != 0f || o.rotationSpeed != 0f;
            if (!l.clipToRect && !turns)
            {
                Set("_DecalTiled" + s, 1f);
                Picture(at, map, BakeKinds.MainColor, false, adjust);
                return;
            }
            // First what the main UV does, then turned, then tiled: R(uv − pivot) · size + pivot · size + offset.
            bool main = map.uvBase == UvBase.Main;
            Vector2 before = main ? _main.tiling : Vector2.one, moved = main ? _main.offset : Vector2.zero, tiling, pivot, offset;
            bool even = true;
            if (!turns) { tiling = before * o.tiling; pivot = Vector2.zero; offset = moved * o.tiling + o.offset; }
            else if (o.order == UvOrder.RotateThenTile)
            {
                even = Mathf.Abs(before.x - before.y) < 1e-4f; tiling = before * o.tiling; pivot = (o.pivot - moved) / before; offset = o.pivot * o.tiling + o.offset - pivot * tiling;
            }
            else
            {
                tiling = before * o.tiling; var first = moved * o.tiling + o.offset;
                even = Mathf.Abs(tiling.x - tiling.y) < 1e-4f; pivot = (o.pivot - first) / tiling; offset = o.pivot - pivot * tiling;
            }
            // The middle of the picture is where the result is .5.
            var center = (Vector2.one * .5f - offset) / tiling;
            if (turns) center = pivot + Turn(center - pivot, -o.rotation);
            bool still = o.rotationSpeed == 0f || (center - pivot).sqrMagnitude < 1e-6f;

            t.SetVector("_DecalPosition" + s, center); t.SetVector("_DecalScale" + s, new Vector4(1f / tiling.x, 1f / tiling.y, 1f, 0f));
            Set("_DecalRotation" + s, o.rotation); Set("_DecalRotationSpeed" + s, o.rotationSpeed / 2f); Flag("_DecalTiled" + s, !l.clipToRect);
            var scroll = main ? _main.scroll * o.tiling + o.scroll : o.scroll;
            // Its place is in the decal, so the slot itself only has the picture.
            var bare = map.Clone(); bare.uvBase = UvBase.Raw; bare.transform = new UvTransform { scroll = scroll };
            if (adjust != null || map.slice >= 0) Picture(at, bare, BakeKinds.MainColor, false, adjust); else Put(at, bare, bare.transform);
            if (l.clipToRect) Kept(F.LayerDecal, nameof(LayerBlock.clipToRect), "_DecalPosition" + s, at.index);
            if (!even || !still || _turns) Near(at.field, at.member, at.property, "uvMotion", at.index); else Kept(at.field, at.member, at.property, at.index);
        }

        /// <summary>False = it needs a new texture.</summary>
        bool DecalAdjust(AdjustBlock adjust, string s, int index, bool hasMap)
        {
            bool fits = adjust.mask == null && InOrder(adjust) && adjust.ops.All(o => o.mask == null && o.kind != ColorOpKind.GradientMap && (_ten || Rank(o.kind) == 0));
            if (!fits && hasMap && Can(BakeKinds.MainColor)) return false;
            foreach (var op in adjust.ops)
            {
                int rank = op.kind == ColorOpKind.SaturationHsv ? 3 : op.kind == ColorOpKind.HueGrayAxis ? 0 : Rank(op.kind);
                if (rank == 0) { Set("_DecalHueShiftEnabled" + s, 1f); Set("_DecalHueShiftColorSpace" + s, op.kind == ColorOpKind.HueOklab ? 0f : 1f); Set("_DecalHueShift" + s, Mathf.Repeat(op.amount / 360f, 1f)); }
                else if (rank > 1 && _ten) { Set("_DecalColorAdjustEnabled" + s, 1f); Set((rank == 2 ? "_DecalGamma" : rank == 3 ? "_DecalSaturation" : "_DecalBrightness") + s, rank == 2 ? op.amount : op.amount - 1f); }
            }
            if (fits) Kept(F.Layers, nameof(LayerBlock.adjust), "_DecalHueShift" + s, index); else if (!hasMap) Near(F.Layers, nameof(LayerBlock.adjust), "_DecalHueShift" + s, "average", index); else Off(BakeKinds.MainColor, Grade.Approx, F.Layers, nameof(LayerBlock.adjust), "_DecalHueShift" + s, index);
            return true;
        }

        // ── Normals, detail, parallax, occlusion ──

        void Normals()
        {
            var n = m.normal;
            if (n == null) return;
            var first = Live(n.first?.map) == null ? null : n.first; var second = Live(n.second?.map) == null ? null : n.second;
            if (first != null) Bump(new At("_BumpMap", F.NormalMap, nameof(NormalLayer.map)), "_BumpScale", first, first.scale, Live(first.mask), n.srpScale);
            if (second == null) return;
            if (first != null && (n.secondBlend == NormalBlend.Rnm || n.secondMaskLerp && second.mask != null)) Near(F.NormalSecond, nameof(NormalBlock.secondBlend), null, "normalBlend");
            if (_ten)
            {
                Set("_UseBump2ndMap", 1f);
                float left = Mask(new At("_Bump2ndScaleMask", F.NormalSecond, nameof(NormalLayer.mask)), second.mask);
                Bump(new At("_Bump2ndMap", F.NormalSecond, nameof(NormalLayer.map)), "_Bump2ndScale", second, second.scale * left, null, n.srpScale);
                return;
            }
            // The mask is the green channel of the one for the details.
            Set("_DetailEnabled", 1f);
            Bump(new At("_DetailNormalMap", F.NormalSecond, nameof(NormalLayer.map)), "_DetailNormalMapScale", second, second.scale, null, n.srpScale);
        }

        void Bump(in At at, string scaleName, NormalLayer layer, float scale, ScalarInput mask, bool srpScale)
        {
            bool masks = mask != null && !mask.IsConstant;
            if (mask != null && mask.IsConstant) scale *= mask.Constant;
            Number(scaleName, scale, at.field, nameof(NormalLayer.scale), at.index);
            var one = new NormalLayer { map = layer.map, scale = scale, mask = masks ? mask : null };
            // A new one has the strength in it.
            Place(at, layer.map, !masks, BakeKinds.Normal, outUv => BakeJobs.Normal(new NormalBlock { first = one, srpScale = srpScale }, m.mainUv, outUv), then: (x, h) => x.SetFloat(scaleName, 1f));
        }

        /// <summary>base · lerp(1, detail · brightness · 2 (as a gamma value), strength).</summary>
        void Detail()
        {
            var d = m.detail; var map = d == null || DetailLayer() != null ? null : Live(d.albedo);
            var second = _ten ? null : Live(m.normal?.second?.map) == null ? null : Live(m.normal.second.mask);
            float left = 1f;
            if (map != null || second != null)
            {
                var at = new At("_DetailMask", map != null ? F.DetailAlbedo : F.NormalSecond, "mask");
                if (second == null) left = Mask(at, d.mask); else Packed(at, new[] { map == null ? null : Live(d.mask), second, null, null }, count: 2);
            }
            if (map == null) return;
            Set("_DetailEnabled", 1f);
            var slot = new At("_DetailTex", F.DetailAlbedo, nameof(DetailBlock.albedo));
            float twice = PropertyEncoding.IsGammaProject ? 2f : 4.5947938f, strength = d.strength;
            if (d.mode == DetailMode.HdrpOverlay)
            {
                Place(slot, map, false, BakeKinds.MainColor, outUv => BakeJobs.Detail(d, null, DetailMode.X2Srgb, 1f, TextureStats.Average(m.baseColor), m.mainUv, outUv), Rgb);
                strength = 1f;
            }
            else
            {
                Picture(slot, map, BakeKinds.MainColor);
                if (d.mode != DetailMode.X2Srgb) Number("_DetailBrightness", (d.mode == DetailMode.X2Linear ? 2f : 1f) / twice, F.DetailAlbedo, nameof(DetailBlock.mode));
            }
            Number("_DetailTexIntensity", strength * left, F.DetailAlbedo, nameof(DetailBlock.strength));
        }

        void Height()
        {
            var h = m.height; var v = Live(h?.map);
            Split(v, out var raw, out float k, out float o);
            if (h == null || raw == null) return;
            if (k <= 0f) { raw = v; k = 1f; o = 0f; }
            var at = new At("_HeightMap", F.Height, nameof(HeightBlock.map));
            if (ChannelOf(raw) == 0 && Fits(raw.tex)) { Put(at, raw.tex, Own(raw.tex, out _, out _)); Kept(at.field, at.member, at.property); }
            else if (!Channel(at, raw, null, 0, BakeKinds.Masks)) return;
            Set("_PoiParallax", 1f); Set("_ParallaxUV", First(raw).uv <= UvSource.Uv3 ? (int)First(raw).uv : 0);
            // (c · k + o − center) · amplitude
            Set("_HeightStrength", h.amplitude * k); Set("_HeightOffset", .5f - (h.center - o) / k);
            if (h.steepParallax) Kept(F.Height, nameof(HeightBlock.amplitude), "_HeightStrength"); else Near(F.Height, nameof(HeightBlock.amplitude), "_HeightStrength", "heightSteps");
        }

        /// <summary>lerp(1, channel, strength); the channels that are not used have the strength 0.</summary>
        void Occlusion()
        {
            var v = Live(m.occlusion);
            Split(v, out var raw, out float k, out float o);
            if (v == null) return;
            if (raw == null) { LostIf(o < 1f, F.Occlusion); return; }
            if (!Shares(new At("_LightingAOMaps", F.Occlusion, null), "_LightDataAOStrength", v, raw, k, o, BakeKinds.Masks)) return;
            if (m.pbr != null) Near(F.Occlusion, null, "_LightingAOMaps", "aoReflections"); else Kept(F.Occlusion, null, "_LightingAOMaps");
        }

        /// <summary>A slot where each channel has its own strength: lerp(1, channel, strength).</summary>
        bool Shares(in At at, string strength, ScalarInput v, ScalarInput raw, float k, float o, BakeKinds kind)
        {
            int c = ChannelOf(raw);
            bool fits = c >= 0 && Fits(raw.tex) && k > 0f && k <= 1.0001f && Mathf.Abs(k + o - 1f) < 1e-4f;
            if (fits) Put(at, raw.tex, Own(raw.tex, out _, out _)); else if (!Channel(at, v, null, 0, kind)) return false;
            for (int i = 0; i < 4; i++) Set(strength + "RGBA"[i], !fits ? i == 0 ? 1f : 0f : i == c ? k : 0f);
            return true;
        }
    }
}
