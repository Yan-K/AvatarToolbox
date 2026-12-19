using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using YanK.MaterialConverter.Bake;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>What the details have besides the report: the preview, and the animations that will no longer fit. Each has a switch, and with it off nothing of it exists.</summary>
    internal sealed partial class MaterialConverterTool
    {
        /// <summary>Rows of the list the pictures take in a narrow window.</summary>
        const int kStrips = 5;
        /// <summary>More imported materials than this are added as their folder.</summary>
        const int kChips = 8;

        [SerializeField] PreviewShape _shape;

        [NonSerialized] ConversionPreview _preview;                // null = the switch is off, or there is nothing to show
        [NonSerialized] Entry _previewed;
        [NonSerialized] PreviewView _pictures;                     // beside the list; those in the list are in its rows
        [NonSerialized] (Entry entry, PreviewShape shape, PreviewBody body) _body;

        [NonSerialized] AnimationScan _animations;                 // null = the switch is off, or no renderer gets another material
        [NonSerialized] List<Entry> _animationsOf;
        [NonSerialized] bool _animationsReplace;
        [NonSerialized] Dictionary<(string, long), List<Renderer>> _inScenes;

        /// <summary>After the list: what is left to do for the shown material, then for the animations.</summary>
        void TickDetails()
        {
            // In a window behind another one, or on another page, nobody would see it.
            if (_preview != null && _page == Page.Materials && _root.panel != null)
            {
                foreach (var (view, _) in PicturesOnScreen()) { _preview.Resize(view.Size, view.Scale); break; }
                _preview.Tick();
            }
            if (!_lookMore) StepAnimations(kTickTime);
        }

        void StopDetails()
        {
            DropPreview();
            _animations = null;
            _animationsOf = null;
            _inScenes = null;
        }

        // ── The preview ──

        static bool HasPreview => Finished.Has(ToolParts.Preview) && TextureStats.HasGpu;
        bool ShowsPreview => HasPreview && _settings.ShowPreview.Value;
        internal ConversionPreview Preview => _preview;

        void DropPreview()
        {
            _previewed = null;
            _body = default;
            _preview?.Dispose();
            _preview = null;
        }

        /// <summary>Follows what is on screen.</summary>
        void RefreshPreview()
        {
            // While a scan runs nothing would be drawn.
            var entry = !ShowsPreview || _finder != null || Entries.Count == 0 ? null : _wide ? _shown : Entries.FirstOrDefault(e => e.Open && Passes(e));
            var material = entry?.Found.Load();
            if (material == null) { DropPreview(); return; }
            _previewed = entry;
            if (_preview == null)
            {
                _preview = new ConversionPreview();
                _preview.Changed += ShowPictures;
                _preview.SourceEdited += LookAgain;
            }
            bool convert = BecomesAnother(entry) && Target.Status == VariantStatus.Ready;
            _preview.Show(new PreviewRequest
            {
                source = material, broken = entry.Found.Broken != BrokenKind.None, body = BodyFor(entry, material),
                family = convert ? Target.Family : null, options = convert ? _settings.ToOptions(Target.Variant.id) : null, maxTextureSize = _settings.MaxSize.Value
            });
            ShowPictures();
        }

        void LookAgain() { if (_previewed != null) Outdate(_previewed); }

        PreviewBody BodyFor(Entry entry, Material material)
        {
            if (_body.entry == entry && _body.shape == _shape && (_shape != PreviewShape.UsedMesh || _body.body.shape != PreviewShape.UsedMesh || _body.body.mesh != null)) return _body.body;
            PreviewBody? used = _shape == PreviewShape.UsedMesh ? PreviewBody.Of(MeshUser(entry), material) : null;
            _body = (entry, _shape, used ?? new PreviewBody(_shape == PreviewShape.UsedMesh ? PreviewShape.Sphere : _shape));
            return _body.body;
        }

        static Renderer MeshUser(Entry entry) => entry.Found.Users.Select(u => u.owner).OfType<Renderer>().FirstOrDefault(r => r != null && PreviewBody.MeshOf(r) != null);

        bool BecomesAnother(Entry e) => Target != null && CanTick(e);

        /// <summary>What stands in the place of the new material when the target can't be used here.</summary>
        string InsteadOf(Entry e)
        {
            if (!BecomesAnother(e) || Target.Status == VariantStatus.Ready) return null;
            if (Target.Status != VariantStatus.WrongPipeline) return Target.Reason;
            var needs = Target.Variant.pipelines;
            return T("ymcNeedsPipeline", (needs & PipelineMask.BuiltIn) != 0 ? "Built-in" : (needs & PipelineMask.Urp) != 0 ? "URP" : "HDRP");
        }

        PreviewView NewPictures(int strips)
        {
            var view = new PreviewView(strips, kRowHeight);
            view.Turned += by => _preview?.Turn(by);
            view.TurnedBack += () => _preview?.TurnBack();
            view.Dragged += on => _preview?.Drag(on);
            return view;
        }

        void ShowPictures()
        {
            foreach (var (view, strip) in PicturesOnScreen()) FillPictures(view, strip);
        }

        IEnumerable<(PreviewView view, int strip)> PicturesOnScreen()
        {
            if (_previewed == null) yield break;
            if (_wide) { if (_pictures?.panel != null) yield return (_pictures, 0); yield break; }
            foreach (var view in _views)
                if (view.Pictures?.panel != null && view.Index >= 0 && view.Index < _rows.Count && _rows[view.Index].Kind == RowKind.Pictures && _rows[view.Index].Entry == _previewed) yield return (view.Pictures, _rows[view.Index].Strip);
        }

        void FillPictures(PreviewView view, int strip) => view.Show(_preview?.Picture(0), _preview?.Picture(1), _preview != null && _preview.IsReady && _preview.IsRebuilt ? T("ymcApproximate") : null,
            InsteadOf(_previewed), BecomesAnother(_previewed), strip);

        // ── Its parts in the window ──

        /// <summary>The names of both shaders, as exact as they are known.</summary>
        (string left, string right) ShaderNames(Entry e)
        {
            string right = !BecomesAnother(e) ? null : NameOf(Target.Family, (e.Known && e.Variant != null ? Target.Family.Variant(e.Variant) : null) ?? Target.Variant);
            var family = e.Found.Detected.familyId == null ? null : ShaderFamilies.Find(e.Found.Detected.familyId);
            return (family != null && e.From != null ? NameOf(family, e.From) : e.Source, right);

            // A shader that is in no menu has only its own name.
            static string NameOf(ShaderFamily family, VariantInfo variant) => variant.displayName == null && variant.shaderName != null ? variant.shaderName.Substring(variant.shaderName.LastIndexOf('/') + 1) : TargetChoice.NameOf(family, variant);
        }

        void FillCaptions(CaptionView view, Entry entry)
        {
            var (left, right) = ShaderNames(entry);
            view.Left.text = left; view.Left.tooltip = entry.Found.ShaderName ?? left;
            view.Right.text = right; view.Right.tooltip = right;
        }

        internal sealed class CaptionView : VisualElement
        {
            public readonly Label Left = YanKUI.Text(null, "ymc-caption"), Right = YanKUI.Text(null, "ymc-caption");
            public CaptionView() { AddToClassList("ymc-captions"); Add(Left); Add(Right); }
        }

        /// <summary>The switch, and what the materials are shown on.</summary>
        internal sealed class PreviewButtons : VisualElement
        {
            readonly Button _switch, _shape;

            public PreviewButtons(Action toggle, Func<GenericMenu> shapes)
            {
                AddToClassList("ymc-preview");
                Add(_switch = YanKUI.Flat("compare", toggle, T("ymcPreview")));
                Add(_shape = YanKUI.Opener("material", null, shapes));
                _shape.AddToClassList("ymc-shape");
            }

            public void Show(bool on) { YanKUI.SetOn(_switch, on); YanKUI.Show(_shape, on); }
        }

        PreviewButtons NewPreviewButtons() => HasPreview ? new PreviewButtons(TogglePreview, ShapeMenu) : null;

        internal void TogglePreview()
        {
            _settings.ShowPreview.Value = !_settings.ShowPreview.Value;
            RefreshRows();
        }

        GenericMenu ShapeMenu()
        {
            var menu = new GenericMenu();
            foreach (PreviewShape shape in Enum.GetValues(typeof(PreviewShape)))
            {
                var text = new GUIContent(T("ymcShape" + shape));
                bool can = shape != PreviewShape.UsedMesh || _previewed != null && MeshUser(_previewed) != null;
                if (can) menu.AddItem(text, shape == _shape, () => PickShape(shape)); else menu.AddDisabledItem(text, shape == _shape);
            }
            return menu;
        }

        internal void PickShape(PreviewShape shape)
        {
            _shape = shape;
            RefreshPreview();
        }

        /// <summary>In front of the report, in the place beside the list.</summary>
        void AddPictures(VisualElement into, Entry entry)
        {
            if (!ShowsPreview) return;
            into.Add(_pictures ??= NewPictures(1));
            var captions = new CaptionView();
            FillCaptions(captions, entry);
            into.Add(captions);
        }

        /// <summary>Whether a row has anything to open in a narrow window.</summary>
        bool HasDetails(Entry e) => e.Lines.Count > 0 || ShowsPreview;

        static readonly ReportLine s_exact = new ReportLine { Icon = "tick", Look = "yk-dim" };
        static ReportLine Exact() { s_exact.Text = T("ymcExact"); return s_exact; }

        /// <summary>The rows below an opened one: the same as beside the list, in the same order.</summary>
        IEnumerable<ListRow> DetailRows(Entry entry)
        {
            if (ShowsPreview)
            {
                for (int i = 0; i < kStrips; i++) yield return new ListRow(RowKind.Pictures, entry, null, i);
                yield return new ListRow(RowKind.Captions, entry);
            }
            foreach (var line in entry.Lines) yield return new ListRow(RowKind.Line, entry, line);
            if (entry.Lines.Count == 0 && entry.Report != null) yield return new ListRow(RowKind.Line, entry, Exact());
            yield return new ListRow(RowKind.End, entry);
        }

        // ── Animations ──

        /// <summary>Only a renderer that gets another material, or whose material becomes another, can lose an animation.</summary>
        bool WantsAnimations => Finished.Has(ToolParts.Animations) && _settings.WarnAnimations.Value && (_settings.Replace.Value || _settings.AssignCopies.Value);
        internal AnimationScan Animations => _animations;

        /// <summary>Returns true as long as there is something to find.</summary>
        bool StepAnimations(double seconds)
        {
            if (!WantsAnimations || _entries == null) { _animations = null; _animationsOf = null; _inScenes = null; return false; }
            if (_animations == null || _animationsOf != _entries || _animationsReplace != _settings.Replace.Value)
            {
                _animations ??= new AnimationScan();
                _animationsOf = _entries;
                _animationsReplace = _settings.Replace.Value;
                _inScenes = _animationsReplace ? InOpenScenes() : null;
                _animations.Begin(_entries.SelectMany(RenderersOf));
            }
            if (_animations.IsDone) return false;
            if (_animations.Step(seconds)) return true;
            // Those that were looked at before this was known are looked at again.
            foreach (var entry in Entries)
            {
                if (!entry.Known || entry.Outcome != Outcome.None || !RenderersOf(entry).Any(r => _animations.Of(r).Count > 0)) continue;
                entry.Known = false;
                _lookMore = true;
            }
            return false;
        }

        IEnumerable<Renderer> RenderersOf(Entry entry)
        {
            var known = entry.Found.Users.Select(u => u.owner).OfType<Renderer>().Where(r => r != null);
            return _inScenes != null && entry.Found.Guid != null && _inScenes.TryGetValue((entry.Found.Guid, entry.Found.FileId), out var more) ? known.Concat(more.Where(r => r != null)).Distinct() : known;
        }

        /// <summary>A material that is replaced changes wherever it is used, also where nobody was asked to look.</summary>
        static Dictionary<(string, long), List<Renderer>> InOpenScenes()
        {
            var found = new Dictionary<(string, long), List<Renderer>>();
            var ids = new Dictionary<Material, (string, long)>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                foreach (var renderer in scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<Renderer>(true)))
                    foreach (var material in renderer.sharedMaterials)
                    {
                        if (material == null) continue;
                        if (!ids.TryGetValue(material, out var id)) ids[material] = id = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string guid, out long file) ? (guid, file) : default;
                        if (id.Item1 == null) continue;
                        if (!found.TryGetValue(id, out var users)) found[id] = users = new List<Renderer>();
                        users.Add(renderer);
                    }
            }
            return found;
        }

        /// <summary>As long as the new material is there it is known what the properties are called now.</summary>
        void AddAnimations(Entry entry, ConversionItem item)
        {
            if (!WantsAnimations || _animations == null || !_animations.IsDone || !_animations.HasHits || item.report == null || item.report.rows.Any(r => AnimationScan.IsCode(r.code))) return;
            var row = AnimationScan.Broken(item, RenderersOf(entry).SelectMany(r => _animations.Of(r)).Distinct());
            if (row != null) item.report.rows.Add(row);
        }

        // ── Imports ──

        /// <summary>False = nobody can see this window now.</summary>
        internal bool TellImported(string text, List<string> paths)
        {
            if (!IsShown || _root.panel == null) return false;
            Say(text, true, T("ymcAdd"), () => { if (!IsBusy) AddSources(SourcesOf(paths)); });
            return true;
        }

        static IEnumerable<MaterialSource> SourcesOf(List<string> paths)
        {
            var there = paths.Where(p => File.Exists(FileUtil.GetPhysicalPath(p))).ToList();
            if (there.Count <= kChips) return there.Select(p => MaterialSource.Of(AssetDatabase.LoadAssetAtPath<Material>(p))).Where(s => s != null).ToList();
            string folder = Path.GetDirectoryName(there[0]).Replace('\\', '/');
            while (there.Any(p => !p.StartsWith(folder + "/", StringComparison.Ordinal))) folder = Path.GetDirectoryName(folder).Replace('\\', '/');
            return new[] { MaterialSource.Of(AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder)) }.Where(s => s != null);
        }
    }
}
