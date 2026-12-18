using System.Linq;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>
	/// The Yan-K tool header for UI Toolkit windows: the tool's name, the Update button while there is a newer version, and
	/// the language. The same as <see cref="YanKEditorWindow.DrawHeader"/> in the IMGUI tools. It keeps itself up to date;
	/// the window rebuilds its own texts on <see cref="YanKLocalization.LanguageChanged"/>.
	/// </summary>
	public sealed class YanKHeader : VisualElement
	{
		private readonly Button _update;
		private readonly DropdownField _language;

		public YanKHeader(string title)
		{
			style.flexDirection = FlexDirection.Row;
			style.alignItems = Align.Center;
			style.flexShrink = 0f;
			style.height = 28f;
			style.paddingLeft = 8f;
			style.paddingRight = 8f;

			var name = new Label(title);
			name.style.flexGrow = 1f;
			name.style.flexShrink = 1f;
			name.style.overflow = Overflow.Hidden;
			name.style.textOverflow = TextOverflow.Ellipsis;
			name.style.whiteSpace = WhiteSpace.NoWrap;
			name.style.fontSize = 13f;
			name.style.unityFontStyleAndWeight = FontStyle.Bold;
			Add(name);

			_update = new Button(YanKUpdatePopup.ShowPopup);
			_update.style.flexShrink = 0f;
			_update.style.minWidth = 64f;
			_update.style.height = 18f;
			_update.style.marginLeft = 0f;
			_update.style.marginRight = 6f;
			_update.style.color = new Color(0.1f, 0.1f, 0.1f);
			_update.style.backgroundColor = new Color(1f, 0.82f, 0.15f);
			Add(_update);

			_language = new DropdownField(YanKLocalization.Languages.ToList(), YanKLocalization.SelectedIndex);
			_language.style.flexShrink = 0f;
			_language.style.width = 132f;
			_language.style.marginLeft = 0f;
			_language.style.marginRight = 0f;
			_language.RegisterValueChangedCallback(_ =>
			{
				YanKLocalization.SelectedIndex = _language.index;
				// The IMGUI tools take the language over when they draw.
				InternalEditorUtility.RepaintAllViews();
			});
			Add(_language);

			RegisterCallback<AttachToPanelEvent>(_ =>
			{
				YanKLocalization.LanguageChanged += Refresh;
				YanKUpdateChecker.Changed += Refresh;
				Refresh();
			});
			RegisterCallback<DetachFromPanelEvent>(_ =>
			{
				YanKLocalization.LanguageChanged -= Refresh;
				YanKUpdateChecker.Changed -= Refresh;
			});
		}

		private void Refresh()
		{
			_update.text = YanKLocalization.L("updateButton", "Update");
			_update.tooltip = YanKLocalization.L("updateButtonTooltip", "A newer version is available. Click for download options.");
			_update.style.display = YanKUpdateChecker.ShouldShowButton() ? DisplayStyle.Flex : DisplayStyle.None;
			_language.SetValueWithoutNotify(YanKLocalization.CurrentLanguage);
		}
	}
}
