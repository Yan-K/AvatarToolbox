using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>
	/// The window behind the Update button of a Yan-K tool's header: the places to download from, and
	/// "skip this update", which asks first.
	/// </summary>
	public class YanKUpdatePopup : EditorWindow
	{
		private const string BoothUrl  = "https://yan-k.booth.pm/items/8191277";
		private const string VccUrl    = "https://xtlcdn.github.io/vpm/";
		private const string GithubUrl = "https://github.com/Yan-K/AvatarToolbox";

		/// <summary>Opens it, or brings the open one to the front.</summary>
		public new static void ShowPopup()
		{
			if (HasOpenInstances<YanKUpdatePopup>())
			{
				FocusWindowIfItsOpen<YanKUpdatePopup>();
				return;
			}
			var w = CreateInstance<YanKUpdatePopup>();
			w.minSize = w.maxSize = new Vector2(280, 196);
			w.ShowUtility();
		}

		private void OnEnable()
		{
			YanKLocalization.LanguageChanged += Build;
			YanKUpdateChecker.Changed += Build;
			SetTitle();
		}

		private void OnDisable()
		{
			YanKLocalization.LanguageChanged -= Build;
			YanKUpdateChecker.Changed -= Build;
		}

		private void CreateGUI() => Build();

		private void SetTitle() => titleContent = new GUIContent(YanKLocalization.L("updateDialogTitle", "Update Available"));

		private void Build()
		{
			SetTitle();
			rootVisualElement.Clear();
			var root = new VisualElement();
			YanKUI.Style(root);
			root.style.paddingLeft = root.style.paddingRight = 16f;
			root.style.paddingTop = root.style.paddingBottom = 12f;
			rootVisualElement.Add(root);

			var version = YanKUI.Text($"v{YanKUpdateChecker.CurrentVersion ?? "?"} → v{YanKUpdateChecker.LatestVersion ?? "?"}");
			version.AddToClassList("yk-strong");
			version.style.fontSize = 18f;
			version.style.unityTextAlign = TextAnchor.MiddleCenter;
			version.style.marginBottom = 8f;
			root.Add(version);

			root.Add(Source(YanKLocalization.L("updateSourceBooth", "Booth"), BoothUrl));
			root.Add(Source(YanKLocalization.L("updateSourceVcc", "VCC / ALCOM"), VccUrl));
			root.Add(Source(YanKLocalization.L("updateSourceGitHub", "GitHub"), GithubUrl));
			root.Add(YanKUI.Space());

			var skip = YanKUI.Button(null, YanKLocalization.L("updateSkip", "Skip this update"), Skip);
			skip.AddToClassList("yk-button--flat");
			// Flat buttons are as wide as an icon.
			skip.style.width = StyleKeyword.Auto;
			skip.style.paddingLeft = skip.style.paddingRight = 8f;
			skip.style.alignSelf = Align.Center;
			root.Add(skip);
		}

		private static Button Source(string name, string url)
		{
			var button = YanKUI.Button(null, name, () => Application.OpenURL(url), url);
			button.style.height = 28f;
			button.style.marginTop = 4f;
			return button;
		}

		private void Skip()
		{
			if (!EditorUtility.DisplayDialog(
				YanKLocalization.L("updateSkipConfirmTitle", "Skip Update"),
				YanKLocalization.L("updateSkipConfirmMessage",
					"This will hide the update notice until the next release. Skip this update?"),
				YanKLocalization.L("updateSkipConfirmYes", "Yes, Skip"),
				YanKLocalization.L("updateSkipConfirmNo", "No, Keep Reminding")))
				return;
			YanKUpdateChecker.SkipCurrent();
			Close();
		}
	}
}
