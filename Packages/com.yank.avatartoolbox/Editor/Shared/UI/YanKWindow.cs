using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	/// <summary>
	/// A Yan-K tool's window: the header, then what the tool builds, all of it anew when the language changes. A tool that edits
	/// the scene and keeps the originals tells about it through the unsaved-edit hooks.
	/// </summary>
	public abstract class YanKWindow : EditorWindow
	{
		/// <summary>The whole name, for the header: "Yan-K …", in every language.</summary>
		protected abstract string ToolTitle { get; }
		/// <summary>One of Unity's own icons, for the window's tab.</summary>
		protected abstract string TabIcon { get; }

		// A script reload brings private fields back, but not what was built or what a button was to do.
		[NonSerialized] private VisualElement _notice;
		[NonSerialized] private Label _noticeText;
		[NonSerialized] private Button _noticeButton;
		[NonSerialized] private string _said;
		[NonSerialized] private bool _saidProblem;
		[NonSerialized] private string _saidAction;
		[NonSerialized] private Action _saidDo;
		[NonSerialized] private bool _built;

		/// <summary>The window is there, with everything in it.</summary>
		protected bool IsBuilt => _built;

		protected virtual void OnEnable()
		{
			titleContent = new GUIContent(ToolTitle, EditorGUIUtility.IconContent(TabIcon).image);
			YanKLocalization.LanguageChanged += Rebuild;
			YanKUpdateChecker.CheckOnWindowOpen();
		}

		protected virtual void OnDisable() => YanKLocalization.LanguageChanged -= Rebuild;

		private void CreateGUI() => BuildAll();

		/// <summary>Everything below the header. The parts' values come after it, in <see cref="Built"/>.</summary>
		protected abstract void Build(VisualElement root);

		/// <summary>All parts are there: show what is true now.</summary>
		protected virtual void Built() { }

		/// <summary>Builds the window again, if it was built.</summary>
		protected void Rebuild()
		{
			if (IsBuilt) BuildAll();
		}

		private void BuildAll()
		{
			_built = false;
			_notice = null;
			// The root outlives this, so what listens to it belongs on this child.
			var root = rootVisualElement;
			root.Clear();
			var frame = new VisualElement();
			YanKUI.Style(frame);
			root.Add(frame);
			frame.Add(new YanKHeader(ToolTitle));
			Build(frame);
			_built = true;
			Built();
			RefreshNotice();
		}

		protected static string L(string key, string english) => YanKLocalization.L(key, english);

		// ── The line that says something ──

		/// <summary>The part between head and foot. The notice lies on its lower end, so nothing moves when it comes and goes.</summary>
		protected VisualElement Pages(params VisualElement[] children)
		{
			var pages = YanKUI.Box("yk-pages", children);
			_noticeText = YanKUI.Text(null, "yk-notice__text");
			_noticeButton = YanKUI.Button(null, string.Empty, () =>
			{
				var go = _saidDo;
				Say(null);
				go?.Invoke();
			});
			_notice = YanKUI.Box("yk-notice", _noticeText, _noticeButton, YanKUI.Flat("close", () => Say(null), L("uiDismiss", "Dismiss"), 11f));
			pages.Add(_notice);
			return pages;
		}

		/// <summary>Tells the user something until they close it or the next one comes; null takes it away.</summary>
		protected void Say(string text, bool problem = false, string action = null, Action go = null)
		{
			_said = text;
			_saidProblem = problem;
			_saidAction = action;
			_saidDo = go;
			RefreshNotice();
		}

		private void RefreshNotice()
		{
			if (_notice == null) return;
			YanKUI.Show(_notice, !string.IsNullOrEmpty(_said));
			if (string.IsNullOrEmpty(_said)) return;
			_noticeText.text = _said;
			_notice.EnableInClassList("yk-notice--problem", _saidProblem);
			YanKUI.Show(_noticeButton, _saidAction != null);
			YanKUI.SetText(_noticeButton, _saidAction ?? string.Empty);
			_notice.BringToFront();
		}

		// ── Unsaved edits ──

		protected virtual bool HasUnsavedEdits() => false;

		/// <summary>Keeps the current values as the new originals.</summary>
		protected virtual void SaveEdits() { }

		/// <summary>Gives every edited value its original back.</summary>
		protected virtual void RevertEdits() { }

		/// <summary>Asks before the edited target is taken away or replaced. False when the user cancels.</summary>
		protected bool ConfirmUnsavedEdits()
		{
			if (!HasUnsavedEdits()) return true;
			int choice = EditorUtility.DisplayDialogComplex(
				L("unsavedTitle", "Unsaved Edits"),
				L("unsavedMessage", "There are unsaved edits. Do you want to continue?"),
				L("unsavedSave", "Save to Scene"),
				L("unsavedCancel", "Cancel"),
				L("unsavedRevert", "Revert to Original"));
			if (choice == 1) return false;
			if (choice == 0) SaveEdits();
			else RevertEdits();
			RefreshUnsavedState();
			return true;
		}

		/// <summary>Unity asks before the window closes while there are edits.</summary>
		protected void RefreshUnsavedState()
		{
			saveChangesMessage = string.Format(L("unsavedCloseMessage", "{0} has unsaved edits. Save keeps them in the scene; Discard reverts them to the original values."), ToolTitle);
			bool pending = HasUnsavedEdits();
			if (hasUnsavedChanges != pending) hasUnsavedChanges = pending;
		}

		public override void SaveChanges()
		{
			SaveEdits();
			base.SaveChanges();
		}

		public override void DiscardChanges()
		{
			RevertEdits();
			base.DiscardChanges();
		}
	}
}
