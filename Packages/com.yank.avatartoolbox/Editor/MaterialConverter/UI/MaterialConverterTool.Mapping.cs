using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>The wizard for shaders nobody knows yet (ui.md §8): after Convert is pressed, one page per shader, the target first. Each page starts with what scoring found; nothing is shown live.</summary>
    internal sealed partial class MaterialConverterTool
    {
        /// <summary>One shader, and the materials of the list that have it.</summary>
        internal sealed class AskPage
        {
            public string Key;
            public bool Target, Missing;
            public ShaderProfile Profile;
            public readonly List<Entry> Entries = new List<Entry>();
            public ShaderMapping Answer;                           // the rows as they are now
            public readonly bool[] Unsure = new bool[8];           // "Not sure", until the user changes the row
            public bool Remember = true, Skipped;
        }

        /// <summary>One of the eight rows, used for every page.</summary>
        sealed class AskRow
        {
            public MapField Field;
            public VisualElement Root, Pic, Channels, More;           // More: White Is Rough and Not Sure, on a line of their own when the window is narrow
            public DropdownField Choice;
            public readonly VisualElement[] Channel = new VisualElement[4];
            public Toggle Rough;
            public Label Sure;
            public readonly List<string> Properties = new List<string>();   // in the order of the choices; null = None
        }

        static readonly string[] s_fieldKeys = { "ymcMapColor", "ymcMapNormal", "ymcMapMetallic", "ymcMapSmoothness", "ymcMapOcclusion", "ymcMapHeight", "ymcMapTransparency", "ymcMapEmission" };

        /// <summary>The slots of scoring whose order the choices of a row follow.</summary>
        static readonly MatchSlot[][] s_rowSlots =
        {
            new[] { MatchSlot.BaseMap }, new[] { MatchSlot.NormalMap }, new[] { MatchSlot.MetallicMap, MatchSlot.PackedMap },
            new[] { MatchSlot.SmoothnessMap, MatchSlot.RoughnessMap, MatchSlot.PackedMap, MatchSlot.MetallicMap }, new[] { MatchSlot.OcclusionMap, MatchSlot.PackedMap },
            new[] { MatchSlot.HeightMap }, new[] { MatchSlot.AlphaMask }, new[] { MatchSlot.EmissionMap }
        };

        [NonSerialized] List<AskPage> _pages;                      // null = no wizard
        [NonSerialized] int _pageAt;
        [NonSerialized] List<Entry> _asked;                        // what the button was pressed for
        [NonSerialized] bool _editing;                             // opened by Edit in Settings: saves, converts nothing
        [NonSerialized] VisualElement _askView;
        [NonSerialized] Label _askTitle, _askOf, _askSays, _askMaterials;
        [NonSerialized] Toggle _remember;
        [NonSerialized] Button _askCancel, _askSkip, _askBack, _askGo;
        readonly AskRow[] _askRows = new AskRow[8];
        readonly Dictionary<Texture, Texture2D[]> _channelPics = new Dictionary<Texture, Texture2D[]>();

        internal bool IsAsking => _pages != null;
        internal IReadOnlyList<AskPage> AskPages => _pages ?? (IReadOnlyList<AskPage>)Array.Empty<AskPage>();
        internal int AskPageAt => _pageAt;

        // ── Building ──

        VisualElement BuildAsk()
        {
            _askTitle = YanKUI.Text(null, "ymc-ask__title");
            _askOf = YanKUI.Text(null, "ymc-ask__of");
            _askSays = YanKUI.Text(null, "ymc-ask__says");
            _askMaterials = YanKUI.Text(null, "ymc-ask__materials");
            var top = YanKUI.Box("ymc-ask__top", YanKUI.Box("ymc-ask__head", _askTitle, _askOf), _askSays, _askMaterials);

            var rows = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            rows.AddToClassList("ymc-ask__rows");
            for (int i = 0; i < _askRows.Length; i++) rows.Add((_askRows[i] = MakeAskRow((MapField)i)).Root);

            _remember = YanKUI.Check(T("ymcRemember"), true, on => { if (_pages != null) _pages[_pageAt].Remember = on; });
            _askCancel = YanKUI.Button(null, T("ymcCancel"), CancelAsk);
            _askSkip = YanKUI.Button(null, null, SkipAsk);
            _askSkip.Add(YanKUI.Text(null, "yk-button__text"));
            _askBack = YanKUI.Button(null, T("ymcBack"), () => GoAsk(_pageAt - 1));
            _askGo = YanKUI.Primary(null, T("ymcConvert"), NextAsk);
            _askCancel.AddToClassList("ymc-ask__cancel"); _askSkip.AddToClassList("ymc-ask__skip"); _askBack.AddToClassList("ymc-ask__back"); _askGo.AddToClassList("ymc-ask__go");
            var end = YanKUI.Box("ymc-ask__end", _remember, YanKUI.Space(), _askCancel, _askSkip, _askBack, _askGo);
            _askView = YanKUI.Box("ymc-ask", top, rows, end);
            _askView.AddToClassList("yk-page");
            return _askView;
        }

        AskRow MakeAskRow(MapField field)
        {
            var row = new AskRow { Field = field, Pic = YanKUI.Box("ymc-map__pic"), Channels = YanKUI.Box("ymc-map__channels"), Choice = new DropdownField() };
            row.Choice.AddToClassList("ymc-map__choice");
            row.Choice.RegisterValueChangedCallback(_ => PickTexture(row, row.Choice.index));
            for (int c = 0; c < 4; c++)
            {
                int channel = c;
                var box = YanKUI.Box("ymc-channel", YanKUI.Text(ShaderMapping.ChannelLetter(c), "ymc-channel__letter"));
                box.RegisterCallback<ClickEvent>(_ => PickChannel(row, channel));
                row.Channel[c] = box;
                row.Channels.Add(box);
            }
            if (field == MapField.Smoothness)
            {
                row.Rough = YanKUI.Check(T("ymcWhiteIsRough"), false, on => SetRough(row, on));
                row.Rough.AddToClassList("ymc-map__rough");
            }
            row.Sure = YanKUI.Text(T("ymcNotSure"), "ymc-map__sure");
            row.More = YanKUI.Box("ymc-map__more", row.Rough, row.Sure);
            // Lines of their own, not wrapped: a wrapping row inside the scroll view kept the height of a line too many.
            row.Root = YanKUI.Box("ymc-map", YanKUI.Text(T(s_fieldKeys[(int)field]), "ymc-map__label"), YanKUI.Box("ymc-map__line", row.Pic, row.Choice, row.Channels), row.More);
            return row;
        }

        // ── Opening ──

        /// <summary>Where Convert goes first: shaders that have no family of their own and no mapping the user gave get a page each, the target first. Without any, it converts at once.</summary>
        void BeforeConvert(List<Entry> ticked)
        {
            if (!CanConvert) return;
            var pages = PagesFor(ticked, Target);
            if (pages.Count == 0) { Convert(ticked); return; }
            OpenAsk(pages, ticked, false);
        }

        /// <summary>For tests: the big button.</summary>
        internal void PressConvert() => BeforeConvert(Entries.Where(e => e.Ticked).ToList());

        static string KeyOf(string guid, long fileId, string name) => !string.IsNullOrEmpty(guid) ? guid + ":" + fileId : "name:" + name;

        List<AskPage> PagesFor(List<Entry> ticked, ConversionTarget target)
        {
            var pages = new List<AskPage>();
            // Only a shader of All Shaders can be one that no family writes.
            if (target != null && !target.IsKnown && target.id.StartsWith("shader:", StringComparison.Ordinal))
            {
                var shader = GenericFamily.Load(target.id.Substring("shader:".Length));
                var profile = ShaderProfile.Of(shader);
                if (shader != null && profile.NeedsAsking) pages.Add(new AskPage { Key = KeyOf(profile.guid, profile.fileId, shader.name), Target = true, Profile = profile });
            }
            var sources = new List<AskPage>();
            foreach (var group in ticked.Where(e => e.Found.Detected?.familyId == null).GroupBy(e => KeyOf(e.Found.ShaderGuid, e.Found.ShaderFileId, e.Found.ShaderName ?? e.Found.Name)))
            {
                if (pages.Any(p => p.Key == group.Key)) continue;
                var first = group.First();
                var profile = ProfileOf(first);
                if (profile == null || !profile.NeedsAsking) continue;
                var page = new AskPage { Key = group.Key, Missing = first.Missing, Profile = profile };
                page.Entries.AddRange(group);
                sources.Add(page);
            }
            pages.AddRange(sources.OrderBy(p => p.Missing ? 1 : 0).ThenBy(p => p.Profile.shaderName, StringComparer.OrdinalIgnoreCase));
            return pages;
        }

        /// <summary>A shader that is gone: the names the material saved, and the GUID it had.</summary>
        static ShaderProfile ProfileOf(Entry entry)
        {
            var material = entry.Found.Load();
            if (material == null) return null;
            if (!entry.Missing) return ShaderProfile.Of(material.shader);
            var access = MaterialAccess.Open(material);
            return ShaderProfile.Of(access.CaptureNative(null), access.ShaderGuid, access.ShaderFileId);
        }

        void OpenAsk(List<AskPage> pages, List<Entry> asked, bool editing)
        {
            foreach (var page in pages)
            {
                page.Answer = page.Profile.Current();
                for (int i = 0; i < 8; i++) page.Unsure[i] = !page.Profile.IsSure((MapField)i);
            }
            _pages = pages;
            _asked = asked;
            _editing = editing;
            ShowPage(Page.Convert);
            GoAsk(0);
        }

        /// <summary>Opened by Edit in Settings: the page of a remembered shader, with the materials of the list that have it.</summary>
        internal void EditMapping(ShaderMapping mapping)
        {
            var shader = ShaderOf(mapping);
            if (shader == null || IsBusy) return;
            var profile = ShaderProfile.Of(shader);
            var page = new AskPage { Key = KeyOf(profile.guid, profile.fileId, shader.name), Profile = profile };
            page.Entries.AddRange(Entries.Where(e => KeyOf(e.Found.ShaderGuid, e.Found.ShaderFileId, e.Found.ShaderName) == page.Key));
            page.Target = page.Entries.Count == 0;
            OpenAsk(new List<AskPage> { page }, new List<Entry>(), true);
        }

        static Shader ShaderOf(ShaderMapping mapping) =>
            (!string.IsNullOrEmpty(mapping.shader.guid) ? GenericFamily.Load(mapping.shader.guid + ":" + mapping.shader.fileID) : null) ?? (string.IsNullOrEmpty(mapping.shader.name) ? null : Shader.Find(mapping.shader.name));

        void CloseAsk()
        {
            if (_pages == null) return;
            _pages = null;
            _asked = null;
            foreach (var pics in _channelPics.Values.Where(p => p != null)) foreach (var pic in pics) DestroyImmediate(pic);
            _channelPics.Clear();
            if (_askView != null && _page == Page.Convert) ShowPage(Page.Convert);
        }

        // ── The buttons ──

        /// <summary>Back to where it was opened from; nothing was changed.</summary>
        void CancelAsk()
        {
            bool editing = _editing;
            CloseAsk();
            if (editing) ShowPage(Page.Settings);
        }

        void SkipAsk()
        {
            if (_pages == null) return;
            _pages[_pageAt].Skipped = true;
            if (_pageAt + 1 < _pages.Count) GoAsk(_pageAt + 1);
            else EndAsk();
        }

        void NextAsk()
        {
            if (_pages == null) return;
            if (_pageAt + 1 < _pages.Count) GoAsk(_pageAt + 1);
            else EndAsk();
        }

        /// <summary>What was answered counts from here on: in a file when it is to be remembered, else for this one conversion.</summary>
        void EndAsk()
        {
            var pages = _pages; var asked = _asked; bool editing = _editing;
            foreach (var page in pages.Where(p => !p.Skipped))
                if (page.Remember || editing) ShaderMapping.Save(page.Answer);
                else ShaderMapping.UseOnce(page.Answer);
            var skipped = pages.Where(p => p.Skipped).SelectMany(p => p.Entries).ToList();
            CloseAsk();
            if (editing) { ShowPage(Page.Settings); RefreshSettings(); return; }
            Convert(asked.Except(skipped), skipped);
            if (!IsConverting) ShaderMapping.EndOnce();
        }

        /// <summary>For tests: the buttons at the bottom of the wizard.</summary>
        internal void AskButton(string which)
        {
            switch (which)
            {
                case "cancel": CancelAsk(); break;
                case "skip": SkipAsk(); break;
                case "back": GoAsk(_pageAt - 1); break;
                default: NextAsk(); break;
            }
        }

        // ── A page ──

        void GoAsk(int at)
        {
            if (_pages == null || at < 0 || at >= _pages.Count) return;
            _pageAt = at;
            var page = _pages[at];
            // Coming back to a page undoes its Skip.
            page.Skipped = false;
            bool last = at == _pages.Count - 1;
            _askTitle.text = page.Missing ? T("ymcMissingShader") : page.Profile.shaderName;
            _askTitle.EnableInClassList("ymc-bad", page.Missing);
            _askOf.text = T("ymcOf", at + 1, _pages.Count);
            YanKUI.Show(_askOf, _pages.Count > 1);
            _askSays.text = page.Target ? T("ymcAskTarget") : T("ymcAskSays");
            YanKUI.Show(_askSays, !_editing);
            string names = string.Join(", ", page.Entries.Select(e => e.Found.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            _askMaterials.text = T(page.Entries.Count == 1 ? "ymcAskMaterialsOne" : "ymcAskMaterials", page.Entries.Count, names);
            _askMaterials.tooltip = names;
            YanKUI.Show(_askMaterials, page.Entries.Count > 0);

            _remember.SetValueWithoutNotify(page.Remember);
            YanKUI.Show(_remember, !_editing);
            YanKUI.Show(_askSkip, !page.Target && !_editing);
            YanKUI.SetText(_askSkip, Count("ymcSkipThese", page.Entries.Count));
            YanKUI.Show(_askBack, at > 0);
            YanKUI.SetText(_askGo, _editing ? T("ymcSaveMapping") : !last ? T("ymcNext") : T("ymcConvert"));
            foreach (var row in _askRows) ShowAskRow(row, page);
        }

        /// <summary>The order of a row's choices: by score for what the row is, then as the shader declares them.</summary>
        static List<ShaderProperty> ChoicesOf(ShaderProfile profile, MapField field)
        {
            var textures = profile.properties.Where(p => p.IsTexture && !ShaderProfile.IsInternal(p.name)).ToList();
            int Best(ShaderProperty p) => s_rowSlots[(int)field].Select(s => PropertyMatcher.Score(s, p)).Max() ?? int.MinValue;
            return textures.Select((p, i) => (p, i, score: Best(p))).OrderByDescending(x => x.score).ThenBy(x => x.i).Select(x => x.p).ToList();
        }

        void ShowAskRow(AskRow row, AskPage page)
        {
            var field = row.Field;
            var choices = ChoicesOf(page.Profile, field);
            row.Properties.Clear();
            row.Properties.Add(null);
            row.Properties.AddRange(choices.Select(p => p.name));
            // Two of the same display name are told apart by the property's name.
            var names = choices.Select(p => string.IsNullOrEmpty(p.display) ? p.name : p.display).ToList();
            var shown = new List<string> { T("ymcNone") };
            for (int i = 0; i < names.Count; i++) shown.Add(names.Count(n => n == names[i]) > 1 || names[i] == shown[0] ? names[i] + " (" + choices[i].name + ")" : names[i]);
            row.Choice.choices = shown;
            ShowAnswer(row, page);
        }

        /// <summary>What the row says now: its texture, its picture and channels, and whether it is sure.</summary>
        void ShowAnswer(AskRow row, AskPage page)
        {
            var field = row.Field;
            var entry = page.Answer[field];
            string property = string.IsNullOrEmpty(entry?.property) ? null : entry.property;
            int index = Mathf.Max(0, row.Properties.IndexOf(property));
            row.Choice.SetValueWithoutNotify(row.Choice.choices[index]);
            var texture = page.Target ? null : TextureOf(page, property);
            row.Choice.tooltip = property == null ? null : texture != null ? property + "\n" + System.IO.Path.GetFileName(AssetDatabase.GetAssetPath(texture)) : property;

            YanKUI.Show(row.Pic, !page.Target);
            row.Pic.style.backgroundImage = texture is Texture2D flat ? new StyleBackground(flat) : new StyleBackground(StyleKeyword.None);
            bool channels = ShaderMapping.HasChannel(field) && property != null;
            row.Channels.EnableInClassList("ymc-map__channels--off", !channels);
            int channel = ShaderMapping.ChannelIndex(entry?.channel);
            var pics = channels ? ChannelPics(texture) : null;
            for (int c = 0; c < 4; c++)
            {
                row.Channel[c].EnableInClassList("ymc-channel--on", channels && c == channel);
                row.Channel[c].style.backgroundImage = pics != null ? new StyleBackground(pics[c]) : new StyleBackground(StyleKeyword.None);
            }
            if (row.Rough != null)
            {
                row.Rough.SetValueWithoutNotify(entry?.invert ?? false);
                YanKUI.Show(row.Rough, property != null);
            }
            row.Sure.text = page.Unsure[(int)field] ? T("ymcNotSure") : string.Empty;
            row.Sure.EnableInClassList("ymc-map__sure--none", !page.Unsure[(int)field]);
            row.More.EnableInClassList("ymc-map__more--none", (row.Rough == null || property == null) && !page.Unsure[(int)field]);
        }

        void PickTexture(AskRow row, int index)
        {
            if (_pages == null || index < 0 || index >= row.Properties.Count) return;
            var page = _pages[_pageAt];
            var old = page.Answer[row.Field];
            string property = row.Properties[index];
            // A texture that is new to this row starts where the profile would read it, else in R.
            int channel = property != null && property == old?.property ? ShaderMapping.ChannelIndex(old.channel) : ChannelFor(page.Profile, row.Field, property);
            page.Answer.Set(row.Field, property, channel, old?.invert ?? false);
            page.Unsure[(int)row.Field] = false;
            ShowAnswer(row, page);
        }

        static int ChannelFor(ShaderProfile profile, MapField field, string property)
        {
            var part = field == MapField.Metallic ? Part.Metallic : field == MapField.Occlusion ? Part.Occlusion : field == MapField.Smoothness ? Part.Smoothness : Part.None;
            var map = profile.maps.FirstOrDefault(m => m.property == property && (m.Holds(part) || part == Part.Smoothness && m.Holds(Part.Roughness)));
            if (map != null) return map.Holds(part) ? map.ChannelOf(part) : map.ChannelOf(Part.Roughness);
            return 0;
        }

        void PickChannel(AskRow row, int channel)
        {
            if (_pages == null) return;
            var page = _pages[_pageAt];
            var entry = page.Answer[row.Field];
            if (!ShaderMapping.HasChannel(row.Field) || string.IsNullOrEmpty(entry?.property)) return;
            page.Answer.Set(row.Field, entry.property, channel, entry.invert);
            page.Unsure[(int)row.Field] = false;
            ShowAnswer(row, page);
        }

        void SetRough(AskRow row, bool on)
        {
            if (_pages == null) return;
            var page = _pages[_pageAt];
            var entry = page.Answer[row.Field];
            if (string.IsNullOrEmpty(entry?.property)) return;
            page.Answer.Set(row.Field, entry.property, ShaderMapping.ChannelIndex(entry.channel), on);
            page.Unsure[(int)row.Field] = false;
            ShowAnswer(row, page);
        }

        // ── Pictures ──

        /// <summary>The texture of the first material that has one in this property.</summary>
        static Texture TextureOf(AskPage page, string property)
        {
            if (property == null) return null;
            foreach (var entry in page.Entries)
            {
                var material = entry.Found.Load();
                if (material == null) continue;
                var texture = MaterialAccess.Open(material).GetTexture(property, TexRole.Color, UvBase.Main, false)?.texture;
                if (texture != null) return texture;
            }
            return null;
        }

        /// <summary>Each channel of a texture by itself, in gray, as small as the boxes. Made once per texture while the wizard is open.</summary>
        Texture2D[] ChannelPics(Texture texture)
        {
            if (texture == null || texture.dimension != UnityEngine.Rendering.TextureDimension.Tex2D) return null;
            if (_channelPics.TryGetValue(texture, out var known)) return known;
            const int size = 32;
            Color32[] pixels;
            bool srgb = GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat);
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            var before = RenderTexture.active;
            var read = new Texture2D(size, size, TextureFormat.RGBA32, false, !srgb);
            try
            {
                Graphics.Blit(texture, rt);
                RenderTexture.active = rt;
                read.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                pixels = read.GetPixels32();
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Debug.LogWarning(e.Message); return _channelPics[texture] = null; }
            finally { RenderTexture.active = before; RenderTexture.ReleaseTemporary(rt); DestroyImmediate(read); }
            var pics = new Texture2D[4];
            for (int c = 0; c < 4; c++)
            {
                var gray = new Color32[pixels.Length];
                for (int i = 0; i < pixels.Length; i++) { byte v = c == 0 ? pixels[i].r : c == 1 ? pixels[i].g : c == 2 ? pixels[i].b : pixels[i].a; gray[i] = new Color32(v, v, v, 255); }
                pics[c] = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                pics[c].SetPixels32(gray);
                pics[c].Apply(false, true);
            }
            return _channelPics[texture] = pics;
        }

        // ── Settings: Remembered Shaders ──

        [NonSerialized] VisualElement _rememberedBlock, _rememberedRows;
        [NonSerialized] int _shownMappings = -1;

        VisualElement Remembered()
        {
            _rememberedRows = YanKUI.Box("ymc-rows");
            _shownMappings = -1;
            return _rememberedBlock = Block(T("ymcRemembered"), _rememberedRows);
        }

        /// <summary>One row for every mapping file; the block is not there without one.</summary>
        void RefreshRemembered()
        {
            if (_rememberedRows == null || _shownMappings == ShaderMapping.Version) return;
            var saved = ShaderMapping.Saved();
            _shownMappings = ShaderMapping.Version;
            _rememberedRows.Clear();
            foreach (var mapping in saved)
            {
                var name = YanKUI.Text(string.IsNullOrEmpty(mapping.shader.name) ? T("ymcMissingShader") : mapping.shader.name, "yk-name");
                name.tooltip = mapping.path;
                var edit = YanKUI.Button(null, T("ymcEdit"), () => EditMapping(mapping));
                edit.SetEnabled(ShaderOf(mapping) != null);
                var forget = YanKUI.Button(null, T("ymcForget"), () => { ShaderMapping.Forget(mapping); RefreshSettings(); });
                forget.SetEnabled(ShaderMapping.CanForget(mapping));
                _rememberedRows.Add(YanKUI.Box("ymc-remembered", name, edit, forget));
            }
            YanKUI.Show(_rememberedBlock, saved.Count > 0);
        }
    }
}
