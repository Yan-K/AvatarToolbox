using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	public partial class SmartPackageTool : YanKWindow
	{
		/// <summary>SmartPackage.uss, wherever the toolbox was installed.</summary>
		internal const string StyleSheetGuid = "c91510e73d0844a19feb7d86cbd387b2";

		/// <summary>From this width on the export options stand beside the tree, and a package's tallies behind its name.</summary>
		private const float WideWidth = 620f;

		protected override string ToolTitle => "Yan-K Smart Package";
		protected override string TabIcon => "Package Manager";

		private enum SmartPackageTab { Exporter, Importer }

		[SerializeField] private SmartPackageTab currentTab;
		[NonSerialized] private bool wide;
		private YanKTabs tabs;

		private static class Prefs
		{
			public const string LastExportFolder = "YSP_LastExportFolder";
			public const string LastImportFolder = "YSP_LastImportFolder";
			public const string ConflictPolicy = "YSP_ConflictPolicy";
			public const string OptionsOpen = "YSP_OptionsOpen";
			public const string SourceRows = "YSP_SourceRows";

			public const string DefaultExcludeExtensions = ".cs,.shader";
		}

		[MenuItem("Tools/Yan-K/Smart Package")]
		public static void ShowWindow()
		{
			GetWindow<SmartPackageTool>();
		}

		protected override void OnEnable()
		{
			base.OnEnable();
			minSize = new Vector2(320f, 420f);
			AssemblyReloadEvents.beforeAssemblyReload += KeepTicks;
		}

		protected override void Build(VisualElement root)
		{
			YanKUI.AddSheet(root, StyleSheetGuid);
			EnsureExporterInit();

			tabs = new YanKTabs(
				("export", L("yspTabExporter", "Exporter")),
				("import", L("yspTabImporter", "Importer")));
			tabs.Picked += index => ShowTab((SmartPackageTab)index);
			root.Add(tabs);
			root.Add(BuildExportHead());
			root.Add(BuildImportHead());
			root.Add(Pages(BuildExportEmpty(), BuildExportPage(), BuildImportEmpty(), BuildImportPage()));
			root.Add(BuildExportFoot());
			root.Add(BuildImportFoot());

			YanKUI.OnDrop(root, TakesDrop, TakeDrop);
			// Unity does not tell of every folder that is picked in the Project window.
			root.RegisterCallback<PointerEnterEvent>(_ => RefreshAddSources());
			root.RegisterCallback<GeometryChangedEvent>(e =>
			{
				SetWide(e.newRect.width >= WideWidth);
				FitSources();
			});
		}

		protected override void Built()
		{
			if (currentTab == SmartPackageTab.Importer)
				EnsureImporterInit();
			RefreshExport();
			RefreshImport();
			// Runs once the page is in a panel: that of a window behind another tab is not, until it is picked.
			if (AwaitsTree)
				exportPage.schedule.Execute(RestoreSources);
		}

		private void ShowTab(SmartPackageTab tab)
		{
			bool entered = tab != currentTab;
			currentTab = tab;
			if (tab == SmartPackageTab.Importer)
			{
				EnsureImporterInit();
				if (entered && loadedPackages.Count > 0)
					QueueDirtyTargetRefresh();
				RefreshImport();
			}
			else
			{
				RestoreSources();
			}
			ShowPages();
		}

		// Which parts are there: the open tab's, with its empty page until something was added.
		private void ShowPages()
		{
			if (!IsBuilt) return;
			bool export = currentTab == SmartPackageTab.Exporter;
			bool sources = pendingRootPaths.Count > 0;
			bool packages = loadedPackages.Count > 0;
			tabs.Set((int)currentTab);
			YanKUI.Show(exportHead, export && sources);
			YanKUI.Show(exportEmpty, export && !sources);
			YanKUI.Show(exportPage, export && sources);
			YanKUI.Show(exportFoot, export && sources);
			// While the first package loads, its head is there to cancel it.
			YanKUI.Show(importHead, !export && (packages || inFlightLoads.Count > 0));
			YanKUI.Show(importEmpty, !export && !packages);
			YanKUI.Show(importPage, !export && packages);
			YanKUI.Show(importFoot, !export);
		}

		private void SetWide(bool now)
		{
			if (wide == now) return;
			wide = now;
			exportPage.EnableInClassList("sp-page--wide", wide);
			FitOptions();
			importTree.Rebuild();
		}

		// --- Drops: the open tab decides what it takes ---

		private bool TakesDrop()
		{
			return currentTab == SmartPackageTab.Exporter
				? NewSources(DragAndDrop.objectReferences).Any()
				: DroppedPackages().Any();
		}

		private void TakeDrop()
		{
			if (currentTab == SmartPackageTab.Exporter)
				AddSources(NewSources(DragAndDrop.objectReferences));
			else
				QueuePackages(DroppedPackages().ToList());
		}

		private static IEnumerable<string> DroppedPackages()
		{
			return (DragAndDrop.paths ?? Array.Empty<string>()).Where(path => !string.IsNullOrEmpty(path)
				&& path.EndsWith(".unitypackage", StringComparison.OrdinalIgnoreCase));
		}

		private static void SetState(Toggle check, PackageAssetNode.ToggleState state)
		{
			check.showMixedValue = state == PackageAssetNode.ToggleState.Mixed;
			check.SetValueWithoutNotify(state == PackageAssetNode.ToggleState.Checked);
		}

		/// <summary>A line that goes on below where the window is too narrow for it.</summary>
		private static VisualElement Wrap(params VisualElement[] children)
		{
			VisualElement line = YanKUI.Line(children);
			line.AddToClassList("yk-line--wrap");
			line.AddToClassList("sp-wrap");
			return line;
		}

		/// <summary>A text field that tells about every key.</summary>
		private static TextField Field(string shown, Action<string> changed)
		{
			var field = new TextField();
			field.AddToClassList("yk-grow");
			field.AddToClassList("sp-field");
			field.SetValueWithoutNotify(shown ?? string.Empty);
			field.RegisterValueChangedCallback(e =>
			{
				if (e.target == field) changed(e.newValue ?? string.Empty);
			});
			return field;
		}
	}
}
