using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	internal enum ConflictDecision
	{
		Skip,
		Overwrite,
		SkipAll,
		OverwriteAll
	}

	// Asks what to do with one conflict, or with it and all that follow. Esc and closing skip this one.
	internal sealed class ConflictDecisionWindow : EditorWindow
	{
		private static bool hasLastPosition;
		private static Rect lastPosition;

		private ConflictDecision decision = ConflictDecision.Skip;

		public static void ResetPosition()
		{
			hasLastPosition = false;
			lastPosition = default;
		}

		public static ConflictDecision ShowDialog(string message)
		{
			ConflictDecisionWindow window = CreateInstance<ConflictDecisionWindow>();
			window.titleContent = new GUIContent(L("yspConflictWindowTitle", "Smart Package Conflict"));
			window.minSize = new Vector2(420f, 200f);
			window.maxSize = new Vector2(760f, 420f);
			if (hasLastPosition)
			{
				window.position = lastPosition;
			}
			else
			{
				Rect main = EditorGUIUtility.GetMainWindowPosition();
				const float width = 600f;
				const float height = 240f;
				window.position = new Rect(
					main.x + (main.width - width) * 0.5f,
					main.y + (main.height - height) * 0.5f,
					width,
					height);
			}
			// Before it shows: the modal call only returns when the window is closed.
			window.Build(message);
			window.ShowModalUtility();
			return window.decision;
		}

		private static string L(string key, string defaultValue)
		{
			return YanKLocalization.L(key, defaultValue);
		}

		private void Build(string message)
		{
			var frame = new VisualElement();
			YanKUI.Style(frame);
			YanKUI.AddSheet(frame, SmartPackageTool.StyleSheetGuid);
			// With nothing in focus, keys only reach the top of the panel.
			frame.RegisterCallback<AttachToPanelEvent>(e =>
				e.destinationPanel.visualTree.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown));

			var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
			scroll.AddToClassList("yk-page");
			Label details = YanKUI.Text(message ?? string.Empty, "sp-message");
			details.selection.isSelectable = true;
			scroll.Add(details);
			frame.Add(scroll);

			string all = L("yspConflictRemaining", "This and all remaining conflicts");
			frame.Add(YanKUI.Foot(
				YanKUI.Button(null, L("yspOverwriteAll", "Overwrite All"), () => Choose(ConflictDecision.OverwriteAll), all),
				YanKUI.Button(null, L("yspSkipAll", "Skip All"), () => Choose(ConflictDecision.SkipAll), all),
				YanKUI.Space(),
				YanKUI.Button(null, L("yspSkip", "Skip"), () => Choose(ConflictDecision.Skip)),
				YanKUI.Primary(null, L("yspOverwrite", "Overwrite"), () => Choose(ConflictDecision.Overwrite))));
			rootVisualElement.Add(frame);
		}

		private void OnKey(KeyDownEvent e)
		{
			if (e.keyCode != KeyCode.Escape) return;
			e.StopPropagation();
			Choose(ConflictDecision.Skip);
		}

		private void Choose(ConflictDecision selected)
		{
			decision = selected;
			RememberPosition();
			Close();
		}

		private void OnDisable()
		{
			RememberPosition();
		}

		private void RememberPosition()
		{
			if (position.width <= 0f || position.height <= 0f)
				return;
			lastPosition = position;
			hasLastPosition = true;
		}
	}
}
