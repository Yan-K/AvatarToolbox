using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>Map Only: a new material with its shader's own defaults, plus the textures of the source, the switches these need to be seen, and the render state. Nothing is baked.
    /// The family's writer does the work, from a <see cref="PlainModel"/> that has the textures and no numbers. What it writes without the textures as well has nothing to do with them, and goes back to the default.</summary>
    internal sealed class MapOnly
    {
        sealed class Shot
        {
            public LiveMaterialAccess target;
            public readonly WriteResult result = new WriteResult();
            public readonly HashSet<Texture> textures = new HashSet<Texture>();   // that are in a slot
        }

        readonly ConversionItem _item;
        readonly Shader _shader;
        readonly WriteOptions _options;
        readonly Dictionary<(Shader, string), HashSet<int>> _states;
        readonly bool _byName;                                     // nobody knows the source's shader, so not which of its textures are in use either
        readonly (int id, ShaderPropertyType type)[] _properties;
        readonly Dictionary<(Texture, string), TextureWay> _ways = new Dictionary<(Texture, string), TextureWay>();
        readonly List<Material> _made = new List<Material>();
        bool _untiled;                                             // the main texture has no tiling in this shader

        MapOnly(ConversionItem item, Shader shader, WriteOptions options, Dictionary<(Shader, string), HashSet<int>> states)
        {
            _item = item; _shader = shader; _states = states;
            _byName = item.model.native?.familyData is ShaderProfile;
            // A writer that asks for a new texture says that the original does not fit. Without the permission to ask it would settle for less.
            _options = options.With(options.variant);
            _options.allowBake = true; _options.bakeKinds = BakeKinds.All; _options.avatarSafeLight = false;
            _options.toggles = options.toggles.Where(t => t.Key != ConverterSettings.MobileShadowsToggle).ToDictionary(t => t.Key, t => t.Value);
            _properties = Enumerable.Range(0, shader.GetPropertyCount()).Select(i => (shader.GetPropertyNameId(i), shader.GetPropertyType(i))).ToArray();
        }

        /// <summary>Fills in target, result and write of the item.</summary>
        /// <param name="states">The render state properties of each shader, found once in a run.</param>
        public static void Write(ConversionItem item, ShaderFamily from, Shader shader, WriteOptions options, Dictionary<(Shader, string), HashSet<int>> states)
        {
            var work = new MapOnly(item, shader, options, states);
            try { work.Run(from); }
            finally { foreach (var material in work._made) if (material != item.result) UnityEngine.Object.DestroyImmediate(material); }
        }

        void Run(ShaderFamily from)
        {
            var best = Fit(out var uses);
            Reset(best, Shoot(new PlainModel(_item.model, _ => TextureWay.Out).model));
            var m = best.target.Material;
            // In its own family a texture has the same meaning under the same name.
            if (from == _item.family)
                foreach (var p in Textures())
                    if (uses.Any(u => u.texture == p.texture) && !best.textures.Contains(p.texture) && best.target.Has(p.name) && m.GetTexture(p.name) == null && best.target.SetNative(p)) best.textures.Add(p.texture);
            _item.target = best.target; _item.result = m; _item.write = best.result;
            _item.write.bakes.Clear();
            Report(best, uses);
        }

        // ── Which textures fit ──

        /// <summary>All textures at once is enough for most materials. Otherwise one after the other, and each stays only when nothing has to be made for it: on its own UV, then on the main one, then read a little differently.</summary>
        Shot Fit(out List<(Texture texture, string place)> uses)
        {
            var all = new PlainModel(_item.model, _ => TextureWay.AsIs, _byName, tiled: !_untiled);
            var first = Shoot(all.model);
            uses = all.uses;
            bool clean = first.result.bakes.Count == 0;
            // Without a tiling of the main texture nothing goes by it: all of them still lie on each other, and find their slots.
            if (!clean && !_untiled && PlainModel.IsTiled(_item.model) && MainBakes() > 0)
            {
                _untiled = true;
                if (MainBakes() == 0) return Fit(out uses);
                _untiled = false;
            }
            foreach (var use in uses) _ways[use] = clean && first.textures.Contains(use.texture) ? TextureWay.AsIs : TextureWay.Out;
            var left = uses.Where(u => _ways[u] == TextureWay.Out).ToList();
            if (left.Count == 0) return first;

            var best = Shoot(Plain().model);
            int bakes = 0;
            foreach (var use in left)
                foreach (var way in new[] { TextureWay.AsIs, TextureWay.MainUv, TextureWay.Near })
                {
                    if (way == TextureWay.AsIs && clean) continue;
                    _ways[use] = way;
                    var plain = Plain(use);
                    if (way == TextureWay.AsIs || plain.changed)
                    {
                        var shot = Shoot(plain.model);
                        // The main texture stays, also where a new one would do better.
                        if (_ways.All(w => w.Value == TextureWay.Out || shot.textures.Contains(w.Key.Item1)) && (shot.result.bakes.Count <= bakes || use.place == PlainModel.Base))
                        {
                            best = shot; bakes = Mathf.Max(bakes, shot.result.bakes.Count);
                            break;
                        }
                    }
                    _ways[use] = TextureWay.Out;
                }
            return best;
        }

        PlainModel Plain((Texture, string)? trying = null) => new PlainModel(_item.model, use => _ways.TryGetValue(use, out var way) ? way : TextureWay.Out, _byName, trying, !_untiled);

        /// <summary>What the main texture alone asks for.</summary>
        int MainBakes() => Shoot(new PlainModel(_item.model, use => use.Item2 == PlainModel.Base ? TextureWay.AsIs : TextureWay.Out, tiled: !_untiled).model).result.bakes.Count;

        Shot Shoot(MaterialModel model)
        {
            var shot = new Shot { target = MaterialAccess.Create(_shader, _item.source.name) };
            var m = shot.target.Material;
            m.hideFlags = HideFlags.HideAndDontSave;
            _made.Add(m);
            _item.family.Write(model, shot.target, _item.variant, _options, shot.result);
            foreach (var (id, type) in _properties) if (type == ShaderPropertyType.Texture && m.GetTexture(id) is Texture texture && texture != null) shot.textures.Add(texture);
            return shot;
        }

        // ── Back to the defaults ──

        /// <summary>Everything but the source's textures, what they changed, and the render state.</summary>
        void Reset(Shot shot, Shot without)
        {
            var m = shot.target.Material; var blank = new Material(_shader) { hideFlags = HideFlags.HideAndDontSave };
            _made.Add(blank);
            var state = State();
            var own = new HashSet<Texture>(_ways.Where(w => w.Value != TextureWay.Out).Select(w => w.Key.Item1));
            if (_byName) own.UnionWith(Textures().Select(p => p.texture));
            shot.textures.IntersectWith(own);
            for (int i = 0; i < _properties.Length; i++)
            {
                var (id, type) = _properties[i];
                if (type == ShaderPropertyType.Texture)
                {
                    var texture = m.GetTexture(id);
                    if (texture == null || !own.Contains(texture)) m.SetTexture(id, blank.GetTexture(id));
                    continue;
                }
                Vector4 now = Get(m, i), usual = Get(blank, i);
                if (now == usual || (_item.family.KeepsInMapOnly(_shader.GetPropertyName(i)) ?? (state.Contains(i) || now != Get(without.target.Material, i) && Shows(i, now, usual)))) continue;
                if (type == ShaderPropertyType.Color) m.SetColor(id, blank.GetColor(id));
                else if (type == ShaderPropertyType.Vector) m.SetVector(id, usual);
                else if (type == ShaderPropertyType.Int) m.SetInteger(id, Mathf.RoundToInt(usual.x));
                else m.SetFloat(id, usual.x);
            }
        }

        Vector4 Get(Material m, int i)
        {
            var (id, type) = _properties[i];
            return type == ShaderPropertyType.Color ? (Vector4)m.GetColor(id) : type == ShaderPropertyType.Vector ? m.GetVector(id)
                : new Vector4(type == ShaderPropertyType.Int ? m.GetInteger(id) : m.GetFloat(id), 0f, 0f, 0f);
        }

        /// <summary>A value a texture changed that decides whether it is seen: a switch or a choice, an amount that is all or nothing by default, a tiling, a color that would be black.</summary>
        bool Shows(int i, Vector4 now, Vector4 usual)
        {
            var type = _properties[i].type;
            if (type == ShaderPropertyType.Vector) return true;
            if (type == ShaderPropertyType.Color) return usual.x + usual.y + usual.z <= 0f && now.x + now.y + now.z > 0f;
            return Mathf.Abs(now.x - Mathf.Round(now.x)) < 1e-4f && (usual.x == 0f || usual.x == 1f || IsChoice(i));
        }

        bool IsChoice(int i) => _shader.GetPropertyAttributes(i).Any(a => a.IndexOf("Toggle", StringComparison.OrdinalIgnoreCase) >= 0 || a.IndexOf("Enum", StringComparison.OrdinalIgnoreCase) >= 0);

        // ── The render state ──

        /// <summary>The numbers this shader keeps its render state in: those the writer changes when nothing but the surface is different. Of an outline only the switches, for shaders that draw one by default.</summary>
        HashSet<int> State()
        {
            if (_states.TryGetValue((_shader, _item.variant), out var state)) return state;
            state = new HashSet<int>();
            Material Draw(SurfaceBlock surface, OutlineBlock outline = null, PbrBlock pbr = null) =>
                Shoot(new MaterialModel { source = _item.model.source, surface = surface, outline = outline, pbr = pbr, lighting = new LightingBlock { model = LightingModel.Flat }, native = new NativeBag() }).target.Material;
            void Compare(Material a, Material b, bool choices = false)
            {
                for (int i = 0; i < _properties.Length; i++)
                {
                    var type = _properties[i].type;
                    if (type != ShaderPropertyType.Texture && type != ShaderPropertyType.Color && Get(a, i) != Get(b, i) && (!choices || IsChoice(i))) state.Add(i);
                }
            }
            SurfaceBlock Blend(SurfaceMode mode, BlendMode source, BlendMode destination, bool? zWrite = false) => new SurfaceBlock
            { mode = mode, srcColor = source, dstColor = destination, srcAlpha = BlendMode.One, dstAlpha = BlendMode.OneMinusSrcAlpha, zWrite = zWrite };

            var usual = Draw(new SurfaceBlock());
            Compare(usual, Draw(new SurfaceBlock
            {
                mode = SurfaceMode.Cutout, cutoff = .3f, shadowCutoff = .4f, alphaToMask = true, cull = CullMode.Off, flipBackNormal = false, zTest = CompareFunction.Always, queueOffset = 7, offsetFactor = 1f, offsetUnits = 1f,
                colorMask = ColorWriteMask.Red, fog = false, castShadow = false, casterBias = .1f, doubleSidedGI = true,
                stencil = new StencilBlock { reference = 3, readMask = 15, writeMask = 7, compare = CompareFunction.Equal, pass = StencilOp.Replace, fail = StencilOp.Zero, zFail = StencilOp.Invert }
            }));
            var deep = Blend(SurfaceMode.Transparent, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha, true);
            deep.cutoff = .2f; deep.depthPrepass = true; deep.cull = CullMode.Front;
            Compare(usual, Draw(deep));
            var clear = Blend(SurfaceMode.Transparent, BlendMode.SrcAlpha, BlendMode.OneMinusSrcAlpha);
            Compare(usual, Draw(clear));
            // Whether the shine fades with the rest is a way of blending too.
            Compare(Draw(clear, pbr: new PbrBlock()), Draw(clear, pbr: new PbrBlock { fadeWithAlpha = false }));
            Compare(usual, Draw(Blend(SurfaceMode.PremultipliedTexture, BlendMode.One, BlendMode.OneMinusSrcAlpha)));
            Compare(usual, Draw(Blend(SurfaceMode.Additive, BlendMode.SrcAlpha, BlendMode.One)));
            Compare(usual, Draw(Blend(SurfaceMode.Multiply, BlendMode.DstColor, BlendMode.Zero)));
            var custom = Blend(SurfaceMode.Custom, BlendMode.OneMinusDstColor, BlendMode.SrcColor);
            custom.srcAlpha = custom.dstAlpha = BlendMode.DstAlpha; custom.colorOp = custom.alphaOp = BlendOp.Max;
            Compare(usual, Draw(custom));
            Compare(usual, Draw(new SurfaceBlock(), new OutlineBlock()), true);
            return _states[(_shader, _item.variant)] = state;
        }

        // ── Report ──

        static readonly string[] s_shipped = { "Packages/", "Resources/", "Library/" };

        IEnumerable<NativeProp> Textures() => _item.model.native == null ? Enumerable.Empty<NativeProp>()
            : _item.model.native.props.Where(p => p.type == NativeType.Texture && p.texture != null && !ShaderProfile.IsInternal(p.name));

        /// <summary>The textures that were left behind: those in use, and the others.</summary>
        void Report(Shot shot, List<(Texture texture, string place)> uses)
        {
            var state = State();
            // The numbers stay behind on purpose. Of the writer's warnings only those about the render state, the shader it picked, and an emission that needs more than its texture.
            bool Stays(ReportEntry e) => e.kind != ReportKind.Field && (e.kind != ReportKind.Warning || e.code == null || e.code.StartsWith("variant", StringComparison.Ordinal) || e.code is "surfaceFixed" or "graphlitToonEmissionUrp"
                || e.property == "m_CustomRenderQueue" || e.property != null && state.Contains(_shader.FindPropertyIndex(e.property)));
            var report = shot.result.report;
            report.RemoveAll(e => !Stays(e));
            // A shader's own helper textures come with it.
            bool Shipped(Texture texture) { string path = AssetDatabase.GetAssetPath(texture); return s_shipped.Any(folder => path.StartsWith(folder, StringComparison.Ordinal)); }
            var gone = Textures().Where(p => !p.isDefault && !shot.textures.Contains(p.texture) && !Shipped(p.texture)).ToLookup(p => uses.Any(u => u.texture == p.texture), p => p.name);
            void Say(string code, bool used) { if (gone[used].Any()) report.Add(new ReportEntry { kind = ReportKind.Warning, code = code, args = new[] { string.Join(", ", gone[used].Distinct()) } }); }
            Say("mapNoSlot", true);
            Say("mapUnused", false);
            if (_untiled) report.Add(new ReportEntry { field = ModelField.MainUvTiling, grade = Grade.Dropped, code = "notInTarget" });
        }
    }

    /// <summary>How a texture is handed to the writer: not at all, as it is, on the main UV, or there and with another reading of its channels.</summary>
    internal enum TextureWay { Out, AsIs, MainUv, Near }

    /// <summary>A model with the textures of another one, as far as they are to be seen in it, and the same plain number in every other place. Render state and ways of blending stay.</summary>
    internal sealed class PlainModel
    {
        public const string Base = "base";

        public readonly MaterialModel model = new MaterialModel();
        /// <summary>Every texture that is to be seen, once for each place, the important ones first. What one block takes from the channels of a texture counts as one place: all of it fits, or none.</summary>
        public readonly List<(Texture texture, string place)> uses = new List<(Texture, string)>();
        public readonly bool changed;                              // the way of the one that is tried makes a difference

        readonly Func<(Texture, string), TextureWay> _way;
        readonly (Texture, string)? _trying;
        bool _changed;

        public static bool IsTiled(MaterialModel m) => m.mainUv.tiling != Vector2.one || m.mainUv.offset != Vector2.zero;

        /// <param name="byName">All textures can go over by their names, not only those that have a place in the model.</param>
        /// <param name="tiled">False = without the tiling of the main UV.</param>
        public PlainModel(MaterialModel from, Func<(Texture, string), TextureWay> way, bool byName = false, (Texture, string)? trying = null, bool tiled = true)
        {
            _way = way; _trying = trying;
            var m = model; var s = from.surface;
            m.source = from.source; m.extra.vrcFallback = from.extra.vrcFallback;
            if (tiled) { m.mainUv.tiling = from.mainUv.tiling; m.mainUv.offset = from.mainUv.offset; }
            m.surface = s.Clone(); m.surface.backFace = null; m.surface.dither = false;
            m.lighting.model = LightingModel.Flat;
            // They stand for a kind of shader.
            m.refraction = from.refraction; m.gem = from.gem;

            m.baseColor.map = Map(from.baseColor.map, Base); m.baseColor.ignoreMapAlpha = from.baseColor.ignoreMapAlpha && !Rereads(from.baseColor.map, Base);
            Normal(from.normal);
            Shade(from.shade);
            Shine(from, s.mode != SurfaceMode.Opaque && s.mode != SurfaceMode.Cutout);
            Emission(from);
            Matcaps(from.matcaps);
            Layers(from);
            Effects(from);

            m.native = new NativeBag();
            if (from.native != null) m.native.props.AddRange(from.native.props.Where(p => p.type == NativeType.Texture && p.texture != null && (byName || uses.Any(u => u.texture == p.texture && way(u) != TextureWay.Out))));
            changed = _changed;
        }

        TexInput Map(TexInput t, string place)
        {
            if (t == null || t.texture == null) return null;
            var use = (t.texture, place);
            if (!uses.Contains(use)) uses.Add(use);
            var way = _way(use);
            if (way == TextureWay.Out) return null;
            var c = t.Clone(); var own = c.transform;
            own.scroll = Vector2.zero; own.rotation = own.rotationSpeed = 0f;
            if (way == TextureWay.AsIs) return c;
            bool sphere = c.uv == UvSource.MatCap;
            if (way == TextureWay.MainUv && (!own.IsIdentity || !sphere && (c.uv != UvSource.Uv0 || c.uvBase != UvBase.Main))) Change(use);
            c.transform = new UvTransform();
            if (!sphere) { c.uv = UvSource.Uv0; c.uvBase = UvBase.Main; }
            return c;
        }

        void Change((Texture, string) use) { if (_trying is (Texture, string) trying && trying.Equals(use)) _changed = true; }

        /// <summary>Whether this texture is to be read a little differently.</summary>
        bool Rereads(TexInput t, string place)
        {
            if (t?.texture == null || _way((t.texture, place)) != TextureWay.Near) return false;
            Change((t.texture, place));
            return true;
        }

        /// <summary>The channels and which way round they are, without the multiplier. Null = no texture has a say in it.</summary>
        ScalarInput Numbers(ScalarInput v, string place)
        {
            if (v == null) return null;
            var times = Numbers(v.times, place); var tex = v.scale == 0f ? null : Map(v.tex, place);
            if (tex == null) return times;
            bool turned = v.scale < 0f;
            var c = new ScalarInput { tex = tex, mode = v.mode, weights = v.weights, scale = turned ? -1f : 1f, offset = turned ? 1f : 0f, clamp01 = v.clamp01, times = times, sourceProperty = v.sourceProperty };
            // A colored mask in a slot for a gray one.
            if (v.SingleChannel < 0 && Rereads(v.tex, place)) { c.mode = MaskMode.Weighted; c.weights = new Vector4(1f, 0f, 0f, 0f); }
            return c;
        }

        static bool IsNothing(ScalarInput v) => v != null && v.IsConstant && v.Constant <= 0f;

        static bool Seen(float strength, ColorValue color, BlendKind blend = BlendKind.Add, ScalarInput mask = null) =>
            strength > 0f && !IsNothing(mask) && !(color.IsBlack && (blend == BlendKind.Add || blend == BlendKind.Screen || blend == BlendKind.Lighten || blend == BlendKind.Subtract));

        // ── The blocks ──

        NormalLayer Bump(NormalLayer layer, string place)
        {
            if (layer == null || layer.scale == 0f || IsNothing(layer.mask)) return null;
            var map = Map(layer.map, place);
            return map == null ? null : new NormalLayer { map = map, mask = Numbers(layer.mask, place + " mask") };
        }

        void Normal(NormalBlock n)
        {
            if (n == null) return;
            var plain = new NormalBlock { first = Bump(n.first, "normal"), second = Bump(n.second, "second normal"), secondBlend = n.secondBlend, secondMaskLerp = n.secondMaskLerp, srpScale = n.srpScale };
            if (plain.first != null || plain.second != null) model.normal = plain;
        }

        void Shade(ToonShadeBlock b)
        {
            if (b == null || IsNothing(b.strength)) return;
            var plain = new ToonShadeBlock { borderMapMode = b.borderMapMode, receiveMode = b.receiveMode };
            int last = 0;
            for (int i = 0; i < b.steps.Count; i++)
            {
                var s = b.steps[i]; var step = new ShadeStep { min = s.min, max = s.max };
                if (s.strength > 0f)
                {
                    step.map = Map(s.map, "shade " + i); step.borderMap = Numbers(s.borderMap, "border " + i); step.blurMap = Numbers(s.blurMap, "blur " + i);
                    if (step.map != null) { step.source = s.source; step.mapAlphaIsWeight = s.mapAlphaIsWeight; step.color = ColorValue.White; }
                }
                plain.steps.Add(step);
                if (step.map != null || step.borderMap != null || step.blurMap != null) last = i + 1;
            }
            var ramp = Map(b.ramp?.map, "ramp");
            if (ramp != null) plain.ramp = new RampInput { map = ramp, row = b.ramp.row, range = b.ramp.range };
            plain.strength = Numbers(b.strength, "shade strength");
            var flat = Numbers(b.flat?.mask, "flat shade");
            if (flat != null) plain.flat = new FlatShadeBlock { border = b.flat.border, blur = b.flat.blur, mask = flat };
            var face = Map(b.sdf?.map, "face shade");
            if (face != null) plain.sdf = new SdfShadeBlock { map = face, layout = b.sdf.layout, channel = b.sdf.channel, reverse = b.sdf.reverse, scale = b.sdf.scale, offset = b.sdf.offset };
            if (last == 0 && ramp == null && plain.strength == null && flat == null && face == null) return;
            plain.steps.RemoveRange(last, plain.steps.Count - last);
            if (plain.steps.Count == 0 && ramp == null) plain.steps.Add(new ShadeStep());
            model.shade = plain; model.lighting.model = LightingModel.Toon;
        }

        void Shine(MaterialModel from, bool blends)
        {
            const string place = "shine";
            var p = from.pbr;
            if (p != null)
            {
                var plain = new PbrBlock { workflow = p.workflow, highlight = p.highlight > 0f ? 1f : 0f, environment = p.environment > 0f ? 1f : 0f, blend = p.blend, fadeWithAlpha = p.fadeWithAlpha };
                ScalarInput metallic = Numbers(p.metallic, place), smooth = Numbers(p.smoothness, place), coat = Numbers(p.clearCoat?.strength, "coat"), coatSmooth = Numbers(p.clearCoat?.smoothness, "coat"),
                    thick = Numbers(p.subsurface?.thickness, "thickness"), through = Numbers(p.subsurface?.strength, "thickness");
                plain.metallic = metallic ?? plain.metallic; plain.smoothness = smooth ?? plain.smoothness;
                plain.specularMap = p.specular.IsBlack ? null : Map(p.specularMap, "specular");
                if (plain.specularMap != null) plain.specular = ColorValue.White;
                plain.tintMap = p.tint.IsBlack ? null : Map(p.tintMap, "tint");
                if (coat != null || coatSmooth != null) plain.clearCoat = new ClearCoatBlock { strength = coat ?? ScalarInput.Const(1f), smoothness = coatSmooth ?? ScalarInput.Const(1f) };
                if (thick != null || through != null) plain.subsurface = new SubsurfaceBlock { strength = through ?? ScalarInput.Const(1f), thickness = thick };
                var cube = p.cubemap == null || p.cubemap.color.IsBlack ? null : Map(new TexInput { texture = p.cubemap.cubemap }, "cubemap");
                if (cube != null) plain.cubemap = new CubemapBlock { cubemap = cube.texture, overrideProbe = p.cubemap.overrideProbe };
                // Of a shine that does not fade with the rest the surface takes note, also without textures.
                if (metallic != null || smooth != null || plain.specularMap != null || plain.tintMap != null || plain.clearCoat != null || plain.subsurface != null || cube != null || blends && !p.fadeWithAlpha) model.pbr = plain;
            }
            model.occlusion = Numbers(from.occlusion, place);
            var gloss = from.blinnPhong == null || from.blinnPhong.color.IsBlack ? null : Numbers(from.blinnPhong.gloss, "gloss");
            if (gloss != null) model.blinnPhong = new BlinnPhongBlock { gloss = gloss };

            if (from.toonSpec is ToonSpecBlock t && Seen(t.strength, t.color, t.blend, t.mask))
            {
                var plain = new ToonSpecBlock { map = Map(t.map, "toon highlight"), mask = Numbers(t.mask, "toon highlight mask"), blend = t.blend };
                var size = Numbers(t.smoothness, "toon highlight size");
                if (size != null) plain.smoothness = size;
                if (plain.map != null || plain.mask != null || size != null) model.toonSpec = plain;
            }
            if (from.hairSpec is HairSpecBlock h && Seen(h.strength, h.color, mask: h.mask))
            {
                var plain = new HairSpecBlock { map = Map(h.map, "hair highlight"), mask = Numbers(h.mask, "hair highlight mask") };
                if (plain.map != null || plain.mask != null) model.hairSpec = plain;
            }
        }

        void Emission(MaterialModel from)
        {
            bool fades = UnityWriter.Fades(from);
            for (int i = 0; i < from.emissions.Count; i++)
            {
                var e = from.emissions[i];
                if (!Seen(e.strength, e.color, e.blend, e.mask)) continue;
                var plain = new EmissionBlock { color = ColorValue.White, map = Map(e.map, "emission " + i), useMapAlpha = e.useMapAlpha != Rereads(e.map, "emission " + i), blend = e.blend, fadeWithAlpha = fades, gi = e.gi };
                plain.mask = Numbers(e.mask, "emission mask " + i);
                if (plain.map != null || plain.mask != null) model.emissions.Add(plain);
            }
        }

        void Matcaps(List<MatcapBlock> all)
        {
            for (int i = 0; i < all.Count; i++)
            {
                var c = all[i];
                var map = Seen(c.strength, c.color, c.blend, c.mask) ? Map(c.map, "matcap " + i) : null;
                if (map == null) continue;
                model.matcaps.Add(new MatcapBlock
                {
                    map = map, useMapAlpha = c.useMapAlpha != Rereads(c.map, "matcap " + i), mask = Numbers(c.mask, "matcap mask " + i), blend = c.blend, order = c.order, customNormal = Bump(c.customNormal, "matcap normal " + i),
                    up = c.up, perspective = c.perspective, faces = c.faces
                });
            }
        }

        void Layers(MaterialModel from)
        {
            for (int i = 0; i < from.layers.Count; i++)
            {
                var l = from.layers[i];
                var map = l.strength > 0f && !IsNothing(l.mask) ? Map(l.map, "layer " + i) : null;
                if (map != null) model.layers.Add(new LayerBlock { map = map, mask = Numbers(l.mask, "layer mask " + i), blend = l.blend, alphaCombine = l.alphaCombine, clipToRect = l.clipToRect, faces = l.faces, side = l.side, mirror = l.mirror });
            }
            var d = from.detail; var detail = d == null || d.strength == 0f || IsNothing(d.mask) ? null : Map(d.albedo, "detail");
            if (detail == null) return;
            model.detail = new DetailBlock { albedo = detail, mode = d.mode, mask = Numbers(d.mask, "detail mask") };
            if ((d.mode == DetailMode.X2Srgb || d.mode == DetailMode.X2Linear) && Rereads(d.albedo, "detail")) model.detail.mode = d.mode == DetailMode.X2Srgb ? DetailMode.X2Linear : DetailMode.X2Srgb;
        }

        void Effects(MaterialModel from)
        {
            var alpha = Numbers(from.alpha?.mask, "alpha");
            if (alpha != null) model.alpha = new AlphaBlock { mask = alpha, combine = from.alpha.combine };
            var height = from.height == null || from.height.amplitude == 0f ? null : Numbers(from.height.map, "height");
            if (height != null) model.height = new HeightBlock { map = height, center = from.height.center };
            for (int i = 0; i < from.rims.Count; i++)
            {
                var r = from.rims[i];
                if (!Seen(r.strength, r.color, r.blend, r.mask)) continue;
                var plain = new RimBlock { map = Map(r.map, "rim " + i), mask = Numbers(r.mask, "rim mask " + i), blend = r.blend, order = r.order };
                if (plain.map != null || plain.mask != null) model.rims.Add(plain);
            }
            var back = from.backlight != null && Seen(from.backlight.strength, from.backlight.color) ? Map(from.backlight.map, "backlight") : null;
            if (back != null) model.backlight = new BacklightBlock { map = back };
            var glitter = from.glitter != null && Seen(from.glitter.strength, from.glitter.color) ? Map(from.glitter.map, "glitter") : null;
            if (glitter != null) model.glitter = new GlitterBlock { map = glitter, uv = from.glitter.uv };
        }
    }
}
