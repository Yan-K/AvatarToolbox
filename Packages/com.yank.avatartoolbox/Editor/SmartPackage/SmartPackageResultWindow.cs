using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	// Opens only when something failed: each failed file and why, with the counts for the rest.
	public sealed class SmartPackageResultWindow : EditorWindow
	{
		private const int FailuresAtOnce = 100;

		// Serialized so the list survives the script reload an import can start.
		[SerializeField] private int imported;
		[SerializeField] private int skipped;
		[SerializeField] private List<string> failedPaths = new List<string>();
		[SerializeField] private List<string> failedReasons = new List<string>();
		[SerializeField] private List<string> importedPaths = new List<string>();

		public static void Show(ImportRunResult result)
		{
			var window = CreateInstance<SmartPackageResultWindow>();
			window.imported = result.Written + result.Updated;
			window.skipped = result.Skipped;
			foreach (ImportFailure failure in result.Failures)
			{
				window.failedPaths.Add(failure.Path ?? string.Empty);
				window.failedReasons.Add(failure.Reason ?? string.Empty);
			}
			window.importedPaths.AddRange(result.ImportedPaths);
			window.minSize = new Vector2(440f, 280f);
			Rect main = EditorGUIUtility.GetMainWindowPosition();
			window.position = new Rect(main.x + (main.width - 560f) * 0.5f, main.y + (main.height - 360f) * 0.5f, 560f, 360f);
			window.ShowUtility();
		}

		private static string L(string key, string defaultValue)
		{
			return YanKLocalization.L(key, defaultValue);
		}

		private void OnEnable()
		{
			YanKLocalization.LanguageChanged += Build;
		}

		private void OnDisable()
		{
			YanKLocalization.LanguageChanged -= Build;
		}

		private void CreateGUI()
		{
			Build();
		}

		private void Build()
		{
			titleContent = new GUIContent(L("yspResultTitle", "Import Results"));
			var frame = new VisualElement();
			YanKUI.Style(frame);
			YanKUI.AddSheet(frame, SmartPackageTool.StyleSheetGuid);
			// With nothing in focus, keys only reach the top of the panel.
			frame.RegisterCallback<AttachToPanelEvent>(e =>
				e.destinationPanel.visualTree.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown));

			Label counts = YanKUI.Text(string.Format(L("yspResultCounts", "Imported: {0}  Skipped: {1}  Failed: {2}"),
				imported, skipped, failedPaths.Count), "yk-name");
			counts.AddToClassList("yk-dim");
			frame.Add(YanKUI.Head(YanKUI.Line(
				YanKUI.Text(imported > 0 ? L("yspResultPartly", "Partly imported") : L("yspResultFailed", "Import failed"), "sp-result"),
				counts)));
			// A path and a reason take as many lines as they need. Not a list: one with rows of different heights can stay blank in 2022.3
			// when it is scrolled to its end.
			var failures = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			failures.AddToClassList("sp-failures");
			// In portions, so that the window is there at once however many there are.
			failures.schedule.Execute(() =>
			{
				for (int i = 0; i < FailuresAtOnce && failures.childCount < failedPaths.Count; i++)
					failures.Add(MakeFailure(failures.childCount));
			}).Until(() => failures.childCount >= failedPaths.Count);
			frame.Add(YanKUI.Box("yk-pages", failures));
			frame.Add(YanKUI.Foot(
				importedPaths.Count > 0 ? YanKUI.Button(null, L("yspShowInProject", "Show in Project"), ShowInProject) : null,
				YanKUI.Space(),
				YanKUI.Primary(null, L("yspClose", "Close"), Close)));

			rootVisualElement.Clear();
			rootVisualElement.Add(frame);
		}

		private void OnKey(KeyDownEvent e)
		{
			if (e.keyCode != KeyCode.Escape) return;
			e.StopPropagation();
			Close();
		}

		private VisualElement MakeFailure(int index)
		{
			string why = index < failedReasons.Count ? failedReasons[index] : string.Empty;
			Label path = YanKUI.Text(failedPaths[index], "sp-failure__path"), reason = YanKUI.Text(why, "sp-failure__reason");
			path.selection.isSelectable = reason.selection.isSelectable = true;
			VisualElement row = YanKUI.Box("sp-failure", path, reason);
			row.tooltip = failedPaths[index] + "\n" + why;
			return row;
		}

		// Highlights the deepest folder holding everything imported, or else each top-level item.
		private void ShowInProject()
		{
			List<string[]> paths = importedPaths.Where(path => !string.IsNullOrEmpty(path))
				.Select(path => path.Split('/')).ToList();
			if (paths.Count == 0)
				return;
			int common = paths[0].Length;
			foreach (string[] path in paths)
			{
				int same = 0;
				while (same < common && same < path.Length && path[same] == paths[0][same])
					same++;
				common = same;
			}
			IEnumerable<string> targets = common >= 2
				? new[] { string.Join("/", paths[0].Take(common)) }
				: paths.Select(path => string.Join("/", path.Take(Math.Min(2, path.Length)))).Distinct();
			UnityEngine.Object[] found = targets.Select(AssetDatabase.LoadAssetAtPath<UnityEngine.Object>)
				.Where(target => target != null).ToArray();
			if (found.Length == 0)
				return;
			Selection.objects = found;
			EditorUtility.FocusProjectWindow();
			EditorGUIUtility.PingObject(found[0]);
		}
	}
}
