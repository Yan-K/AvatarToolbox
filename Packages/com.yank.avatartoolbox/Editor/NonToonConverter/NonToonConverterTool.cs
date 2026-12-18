using UnityEngine;
using UnityEditor;
using System.Collections.Generic;

namespace YanK
{
	/// <summary>
	/// Yan-K NonToon Converter — converts lilToon materials to lilxyzw NonToon / NonToonFur.
	/// </summary>
	public partial class NonToonConverterTool : YanKWindow
	{
		protected override string ToolTitle => L("ncTitle", "Yan-K NonToon Converter");
		protected override string TabIcon => "Shader Icon";

		[MenuItem("Tools/Yan-K/NonToon Converter")]
		public static void ShowWindow() => GetWindow<NonToonConverterTool>();

		// ----- persistent simple fields -----

		private readonly List<UnityEngine.Object> roots = new List<UnityEngine.Object>();
		private bool   selectAll;
		private string searchFilter = "";

		// ----- lifecycle -----

		protected override void OnEnable()
		{
			base.OnEnable();
			minSize = new Vector2(320f, 420f);
			LoadOptions();
			Selection.selectionChanged += RefreshAdd;
			Undo.undoRedoPerformed += RefreshOutside;
			EditorApplication.hierarchyChanged += RefreshOutside;
			EditorApplication.projectChanged += RefreshOutside;
		}

		protected override void OnDisable()
		{
			base.OnDisable();
			Selection.selectionChanged -= RefreshAdd;
			Undo.undoRedoPerformed -= RefreshOutside;
			EditorApplication.hierarchyChanged -= RefreshOutside;
			EditorApplication.projectChanged -= RefreshOutside;
		}

		// A material's shader can change in the Inspector without any of the events above.
		private void OnFocus() => RefreshOutside();
	}
}
