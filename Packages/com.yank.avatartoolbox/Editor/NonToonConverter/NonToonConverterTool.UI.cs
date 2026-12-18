using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor;
using System.Collections.Generic;
using System.Linq;

namespace YanK
{
	public partial class NonToonConverterTool
	{
		/// <summary>NonToonConverter.uss.</summary>
		private const string kSheet = "03bdaf9eb5a345449810eeff551bc806";
		private const int kMaterialsPage = 0, kSettingsPage = 1;
		/// <summary>From this width on the checks stand in two columns.</summary>
		private const float kWide = 440f;

		private int _page;

		private VisualElement _head, _sources, _empty, _bar, _pathLine, _caution;
		private VisualElement[] _pages;
		private Label _emptyText, _pathHint;
		private Button _addButton, _where, _convert;
		private YanKTabs _tabs;
		private YanKChoice _output;
		private TextField _path;
		private string _shownSources;
		private bool _typingPath;

		// =====================================================================
		// Building
		// =====================================================================

		protected override void Build(VisualElement root)
		{
			YanKUI.AddSheet(root, kSheet);
			root.Add(_head = BuildSources());

			_tabs = new YanKTabs(("material", L("ncMaterials", "Materials")), ("options", L("ncSettings", "Settings")));
			_tabs.Picked += ShowPage;
			root.Add(_tabs);

			_pages = new[] { BuildMaterials(), BuildSettings() };
			root.Add(Pages(_pages));

			_where = YanKUI.Button("folder", string.Empty, () => ShowPage(kSettingsPage));
			_where.AddToClassList("nc-where");
			_convert = YanKUI.Primary(null, string.Empty, StartConvert, L("ncConvertSelectedTooltip", "Create NonToon material assets and assign to renderers"));
			root.Add(YanKUI.Foot(_where, YanKUI.Space(), _convert));

			root.RegisterCallback<GeometryChangedEvent>(e => root.EnableInClassList("nc-wide", e.newRect.width >= kWide));
			YanKUI.OnDrop(root, () => DragAndDrop.objectReferences.Any(IsSource), () => AddSources(DragAndDrop.objectReferences));
		}

		protected override void Built()
		{
			ShowPage(_page);
			RefreshAll();
		}

		private VisualElement BuildSources()
		{
			_sources = YanKUI.Box("nc-sources");
			var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			scroll.AddToClassList("nc-sources__scroll");
			scroll.Add(_sources);
			var line = YanKUI.Line(
				scroll,
				YanKUI.Flat("refresh", Rescan, L("ncRescan", "Rescan")),
				YanKUI.Flat("trash", ClearSources, L("ncClearAll", "Clear All")));
			line.AddToClassList("nc-sources__line");
			return YanKUI.Head(line);
		}

		private VisualElement BuildMaterials()
		{
			_addButton = YanKUI.Button(null, L("ncAddSelection", "Add Selection"), () => AddSources(Selection.objects));
			_empty = YanKUI.Empty("material", string.Empty, _addButton);
			_empty.tooltip = L("ncDropZoneTooltip", "Drop multiple objects — lilToon materials are detected automatically");
			_emptyText = _empty.Q<Label>(className: "yk-empty__text");
			return YanKUI.Box("yk-page", _bar = BuildBar(), _list = BuildList(), _empty);
		}

		private VisualElement BuildSettings()
		{
			var page = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			page.AddToClassList("yk-page");

			// Output
			_output = new YanKChoice(L("ncOutputModeOriginal", "Next to Source"), L("ncOutputModeCustom", "Custom Folder"));
			_output.Picked += index =>
			{
				SetOutputMode((OutputMode)index);
				RefreshOutput();
			};
			page.Add(YanKUI.Block(YanKUI.Title(L("ncOutputFolder", "Output Folder")), YanKUI.Line(_output), BuildPath()));

			// What becomes of a material
			string tip = L("ncForceRenderingModeTooltip", "Override auto-detection from lilToon shader name");
			var mode = new DropdownField(System.Enum.GetNames(typeof(ForceMode)).ToList(), (int)options.ForceRenderingMode) { tooltip = tip };
			mode.RegisterValueChangedCallback(_ => SetForceRenderingMode((ForceMode)mode.index));
			var row = YanKUI.Row(L("ncForceRenderingMode", "Rendering Mode"), mode);
			row.Q<Label>(className: "yk-row__label").tooltip = tip;
			page.Add(YanKUI.Block(row, Check("ncConvertFur", "Convert Fur",
				"Convert lilToon Fur materials to NonToonFur. OFF leaves Fur materials completely unconverted (they stay lilToon).",
				options.ConvertFur, on =>
				{
					SetConvertFur(on);
					// The list says what is skipped.
					RefreshRows();
				})));

			page.Add(YanKUI.Block(YanKUI.Title(L("ncPipelineCopy", "Copy from Source")), YanKUI.Box("nc-checks",
				Check("ncCopyCull", "Cull",
					"Copy _Cull from source (Back=2, Front=1, Off=0)",
					options.CopyCull, SetCopyCull),
				Check("ncCopyRenderQueue", "Render Queue",
					"Copy renderQueue verbatim. OFF = mode-derived queue (Opaque=-1, Cutout=2450, Transparent=3000)",
					options.CopyRenderQueue, SetCopyRenderQueue),
				Check("ncCopyStencil", "Stencil",
					"Copy _StencilRef / _StencilComp / _StencilPass from source",
					options.CopyStencil, SetCopyStencil),
				Check("ncCopyZWrite", "ZWrite",
					"Copy _ZWrite from source",
					options.CopyZWrite, SetCopyZWrite),
				Check("ncCopyBlend", "Blend",
					"Copy raw _SrcBlend / _DstBlend / _AlphaToMask, overriding mode-derived blend",
					options.CopyBlend, SetCopyBlend))));

			page.Add(YanKUI.Block(YanKUI.Title(L("ncBakeOptions", "Texture Baking")), YanKUI.Box("nc-checks",
				BakeCheck("ncBakeMainTex", "Main Texture",
					"Composite Color, HSVG, and 2nd/3rd layers into one texture with lilToon's baker",
					options.BakeMainTex, SetBakeMainTex),
				BakeCheck("ncBakeAlphaMask", "Alpha Mask",
					"Bake the active lilToon alpha mask into the base texture's alpha channel when transparency and cutoff are within usable ranges",
					options.BakeAlphaMask, SetBakeAlphaMask),
				BakeCheck("ncBakeEmission", "Emission",
					"Transfer HDR color, alpha, Blend, and texture strength through an editable SharedMask. This works best with lilToon Add mode; the color remains grayscale.",
					options.BakeEmission, SetBakeEmission),
				BakeCheck("ncBakeNormalMap", "Normal Map (tiling)",
					"Re-bake normal map when tiling/offset is non-default",
					options.BakeNormalMap, SetBakeNormalMap),
				BakeCheck("ncBakeMasks", "Create SharedMask",
					"Create a Shader Core .scmask and link source textures or required composite bakes to its RGBA slots",
					options.BakeMasks, SetBakeMasks),
				BakeCheck("ncBakeShadow", "Create Shadow Gradients",
					"Create an editable Shader Core .scgradients asset from lilToon shadow color",
					options.BakeShadow, SetBakeShadow)),
				_caution = YanKUI.Box("nc-caution", new YanKIcon("warning"), YanKUI.Text(L("ncBakeAtOwnRisk", "Baked results may require manual adjustment.")))));
			RefreshCaution();
			return page;
		}

		private VisualElement BuildPath()
		{
			_path = new TextField { isDelayed = true };
			_path.AddToClassList("yk-grow");
			_path.AddToClassList("nc-path");
			_path.RegisterValueChangedCallback(e =>
			{
				SetCustomOutputFolder(e.newValue);
				RefreshOutput();
			});
			// An empty field says what belongs in it. TextField has no placeholder in 2022.3.
			_pathHint = YanKUI.Text("Assets/…", "nc-path__hint");
			_pathHint.pickingMode = PickingMode.Ignore;
			_path.Add(_pathHint);
			_typingPath = false;
			_path.RegisterCallback<FocusInEvent>(_ => ShowPathHint(true));
			_path.RegisterCallback<FocusOutEvent>(_ => ShowPathHint(false));
			return _pathLine = YanKUI.Line(_path, YanKUI.Flat("folder", Browse, L("ncBrowse", "Browse…")));
		}

		private static Toggle Check(string key, string text, string tip, bool value, System.Action<bool> set) =>
			YanKUI.Check(L(key, text), value, set, L(key + "Tooltip", tip));

		private Toggle BakeCheck(string key, string text, string tip, bool value, System.Action<bool> set) =>
			Check(key, text, tip, value, on =>
			{
				set(on);
				RefreshCaution();
			});

		// =====================================================================
		// What the user does
		// =====================================================================

		private static bool IsSource(UnityEngine.Object obj) => obj is GameObject || obj is Material;

		private void AddSources(IEnumerable<UnityEngine.Object> objects)
		{
			bool changed = false;
			foreach (var obj in objects)
			{
				if (!IsSource(obj) || roots.Contains(obj)) continue;
				roots.Add(obj);
				changed = true;
			}
			if (!changed) return;
			Say(null);
			Rescan();
		}

		private void RemoveSource(int index)
		{
			if (index >= roots.Count) return;
			roots.RemoveAt(index);
			Rescan();
		}

		private void ClearSources()
		{
			roots.Clear();
			conversionSlots.Clear();
			selectAll = false;
			RefreshAll();
		}

		private void Rescan()
		{
			ScanMaterials();
			RefreshAll();
		}

		private void StartConvert()
		{
			Say(null);
			ConvertSelected();
		}

		private void Browse()
		{
			string picked = EditorUtility.OpenFolderPanel(L("ncOutputFolder", "Output Folder"), "Assets", "");
			if (string.IsNullOrEmpty(picked)) return;
			if (picked.StartsWith(Application.dataPath))
				picked = "Assets" + picked.Substring(Application.dataPath.Length);
			SetCustomOutputFolder(picked);
			RefreshOutput();
		}

		private void ShowPage(int page)
		{
			_page = page;
			_tabs.Set(page);
			for (int i = 0; i < _pages.Length; i++) YanKUI.Show(_pages[i], i == page);
		}

		/// <summary>A problem that is solved on the Settings page.</summary>
		private void SayInSettings(string problem)
		{
			if (_page == kSettingsPage) Say(problem, true);
			else Say(problem, true, L("ncSettings", "Settings"), () => ShowPage(kSettingsPage));
		}

		// =====================================================================
		// Showing what is true now
		// =====================================================================

		// After a script reload the window can be told of changes before it is built again.
		private bool IsShown => IsBuilt && _list != null;

		private void RefreshAll()
		{
			if (!IsShown) return;
			RefreshSources();
			RefreshRows();
			RefreshOutput();
		}

		/// <summary>Something changed outside the window: names, shaders, objects that are gone or back.</summary>
		private void RefreshOutside()
		{
			if (!IsShown) return;
			if (_shownSources != SourceNames()) RefreshSources();
			RefreshRows();
		}

		private string SourceNames() => string.Join("\n", roots.Select(r => r != null ? r.name : string.Empty));

		private void RefreshSources()
		{
			_shownSources = SourceNames();
			YanKUI.Show(_head, roots.Count > 0);
			_sources.Clear();
			for (int i = 0; i < roots.Count; i++)
			{
				int index = i;
				var shown = roots[i] != null ? (VisualElement)new YanKObject(roots[i]) : YanKUI.Text("(null)");
				_sources.Add(YanKUI.Box("nc-source", shown, YanKUI.Flat("close", () => RemoveSource(index), null, 9f)));
			}
			RefreshAdd();
		}

		private void RefreshAdd()
		{
			if (IsShown) _addButton.SetEnabled(Selection.objects.Any(o => IsSource(o) && !roots.Contains(o)));
		}

		private void RefreshOutput()
		{
			bool custom = outputMode == OutputMode.Custom, named = !string.IsNullOrEmpty(customOutputFolder);
			_output.Set((int)outputMode);
			YanKUI.Show(_pathLine, custom);
			_path.SetValueWithoutNotify(customOutputFolder);
			ShowPathHint(_typingPath);
			string where = !custom ? L("ncOutputModeOriginal", "Next to Source") : named ? customOutputFolder : L("ncOutputModeCustom", "Custom Folder");
			YanKUI.SetText(_where, where);
			_where.tooltip = L("ncOutputFolder", "Output Folder") + ": " + where;
		}

		private void ShowPathHint(bool typing)
		{
			_typingPath = typing;
			YanKUI.Show(_pathHint, !typing && string.IsNullOrEmpty(_path.value));
		}

		private void RefreshCaution() =>
			YanKUI.Show(_caution, options.BakeMainTex || options.BakeAlphaMask || options.BakeShadow ||
			                      options.BakeEmission || options.BakeNormalMap || options.BakeMasks);
	}
}
