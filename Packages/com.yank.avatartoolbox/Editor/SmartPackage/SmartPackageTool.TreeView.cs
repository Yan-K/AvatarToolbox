using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK
{
	public partial class SmartPackageTool
	{
		// Folder states of each tree; they hold until something in it is ticked.
		private readonly Dictionary<PackageAssetNode, PackageAssetNode.ToggleState> exportStates = new Dictionary<PackageAssetNode, PackageAssetNode.ToggleState>();
		private readonly Dictionary<PackageAssetNode, PackageAssetNode.ToggleState> treeStates = new Dictionary<PackageAssetNode, PackageAssetNode.ToggleState>();
		private int treeStateVersion = -1;

		private PackageAssetNode.ToggleState GetTreeState(PackageAssetNode node)
		{
			if (treeStateVersion != importerCheckVersion)
			{
				treeStates.Clear();
				treeStateVersion = importerCheckVersion;
			}
			return StateOf(node, treeStates);
		}

		// A folder's checkbox state, computed once per selection change instead of walking its
		// subtree for every row.
		private static PackageAssetNode.ToggleState StateOf(PackageAssetNode node, Dictionary<PackageAssetNode, PackageAssetNode.ToggleState> known)
		{
			if (known.TryGetValue(node, out PackageAssetNode.ToggleState state))
				return state;
			state = node.IsChecked ? PackageAssetNode.ToggleState.Checked : PackageAssetNode.ToggleState.Unchecked;
			if (node.IsFolder && node.Children.Count > 0)
			{
				state = StateOf(node.Children[0], known);
				for (int i = 1; i < node.Children.Count && state != PackageAssetNode.ToggleState.Mixed; i++)
					if (StateOf(node.Children[i], known) != state)
						state = PackageAssetNode.ToggleState.Mixed;
			}
			known[node] = state;
			return state;
		}

		private void ForgetTreeStates()
		{
			treeStates.Clear();
			treeStateVersion = -1;
			importTree?.Forget();
		}

		private static Texture GetCachedIconFor(PackageAssetNode node)
		{
			string path = node.FullPath;
			if (string.IsNullOrEmpty(path))
				return ResolveFallbackIcon(node);
			// A texture's icon is destroyed when the texture is imported again.
			if (s_IconCache.TryGetValue(path, out Texture cached) && cached != null)
				return cached;

			// Exporter rows point at assets that already exist in the project, so this
			// returns the real per-type icon. Importer rows reference assets that aren't
			// in the project yet, so it returns null and we fall back to an icon derived
			// from the node's kind / file extension below.
			Texture icon = AssetDatabase.GetCachedIcon(path);
			if (icon == null)
				icon = ResolveFallbackIcon(node);
			s_IconCache[path] = icon;
			return icon;
		}

		// Used when no project asset backs the row (mainly the importer): folders get
		// the folder icon and files get an extension-based icon (.png / .anim / .prefab
		// / .mat / .cs … each show their proper project-window icon) instead of a single
		// generic icon for every file.
		private static Texture ResolveFallbackIcon(PackageAssetNode node)
		{
			if (node.IsFolder)
				return FolderIcon;

			Texture icon = null;
			if (!string.IsNullOrEmpty(node.Name))
				icon = UnityEditorInternal.InternalEditorUtility.GetIconForFile(node.Name);
			if (icon == null)
				icon = AssetPreview.GetMiniTypeThumbnail(typeof(UnityEngine.Object));
			return icon;
		}

		private static Texture s_FolderIcon;

		// The real yellow folder icon. Package-internal folders don't exist in the
		// project, so AssetDatabase.GetCachedIcon returns null for them; the built-in
		// "Folder Icon" content is the reliable source, with the always-present "Assets"
		// folder's icon as a final fallback.
		private static Texture FolderIcon
		{
			get
			{
				if (s_FolderIcon == null)
				{
					GUIContent c = EditorGUIUtility.IconContent("Folder Icon");
					s_FolderIcon = c != null ? c.image : null;
					if (s_FolderIcon == null)
						s_FolderIcon = AssetDatabase.GetCachedIcon("Assets");
				}
				return s_FolderIcon;
			}
		}

		private bool IsNodeVisible(PackageAssetNode node)
		{
			if (node == null) return false;
			EnsureVisibilityCache();
			return visibleCache.Contains(node);
		}

		private void EnsureVisibilityCache()
		{
			if (visibleCacheValid) return;
			visibleCacheValid = true;
			visibleCache.Clear();
			if (rootNode == null) return;
			ComputeVisibilityRecursive(rootNode);
		}

		private bool ComputeVisibilityRecursive(PackageAssetNode node)
		{
			if (node.IsFolder)
			{
				bool anyVisible = false;
				List<PackageAssetNode> kids = GetSortedChildren(node);
				if (kids != null)
				{
					foreach (PackageAssetNode c in kids)
					{
						if (ComputeVisibilityRecursive(c))
							anyVisible = true;
					}
				}
				bool visible = anyVisible || node.Parent == null;
				if (visible) visibleCache.Add(node);
				return visible;
			}

			string ext = node.Extension ?? string.Empty;
			if (excludeExtSet != null && !string.IsNullOrEmpty(ext) && excludeExtSet.Contains(ext.ToLowerInvariant()))
				return false;
			if (excludeRegex != null && excludeRegex.IsExcluded(node.FullPath))
				return false;
			string search = settings?.SearchText;
			if (!string.IsNullOrEmpty(search) && node.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
				return false;

			visibleCache.Add(node);
			return true;
		}

		private static string FormatSize(long bytes)
		{
			if (bytes <= 0) return "";
			if (bytes < 1024) return bytes + " B";
			if (bytes < 1024L * 1024L) return (bytes / 1024f).ToString("0.0") + " KB";
			if (bytes < 1024L * 1024L * 1024L) return (bytes / (1024f * 1024f)).ToString("0.0") + " MB";
			return (bytes / (1024f * 1024f * 1024f)).ToString("0.0") + " GB";
		}

		/// <summary>One row of a tree: a file or folder, or a package, whose node is its tree's unnamed root.</summary>
		private struct TreeItem
		{
			public PackageAssetNode Node;
			public LoadedPackage Package;
			public bool IsPackage;
			/// <summary>The second row of a package: how many of its files are of which kind.</summary>
			public bool IsTally;
			public int Depth;

			public bool CanFold => Node.IsFolder && Node.Children.Count > 0;
			public bool IsOpen => IsPackage ? Package.IsExpanded : Node.IsExpanded;

			public void Open(bool open)
			{
				if (IsPackage) Package.IsExpanded = open;
				else Node.IsExpanded = open;
			}
		}

		/// <summary>A row's parts. Which of them show is decided for each item it is used for.</summary>
		private sealed class TreeRow : VisualElement
		{
			public const int BadgeCount = 5;
			private const float IndentWidth = 14f;
			// Below a package's name, behind its arrow and box.
			private const float TallyIndent = 36f;

			public readonly Button Fold = YanKUI.Flat(null, null, null);
			public readonly Toggle Check = YanKUI.Check(null, false, null);
			public readonly Image Picture = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
			public readonly Label Name = YanKUI.Text(null, "yk-name");
			public readonly Label Count = YanKUI.Text(null, "sp-count");
			public readonly Button Close = YanKUI.Button(null, L("yspRemove", "Remove"), null);
			private readonly Label origin = YanKUI.Text(null, "sp-row__origin");
			private readonly VisualElement indent = YanKUI.Box("sp-row__indent");
			private readonly VisualElement closedArrow = new YanKIcon("right", 10f), openArrow = new YanKIcon("down", 10f);
			private readonly Label[] badges = new Label[BadgeCount];

			/// <summary>Where the item it shows now stands in the list.</summary>
			public int Index;

			public TreeRow()
			{
				AddToClassList("yk-item");
				AddToClassList("sp-row");
				Fold.AddToClassList("sp-row__fold");
				Fold.Add(closedArrow);
				Fold.Add(openArrow);
				Picture.AddToClassList("sp-row__picture");
				Count.AddToClassList("sp-row__count");
				Close.AddToClassList("sp-row__close");
				// Also a name that is still being typed stands there.
				Name.enableRichText = origin.enableRichText = false;
				YanKUI.Show(origin, false);
				// The list keeps the keys.
				Fold.focusable = Check.focusable = Close.focusable = false;
				Add(indent);
				Add(Fold);
				Add(Check);
				Add(Picture);
				Add(Name);
				Add(origin);
				Add(Count);
				for (int i = 0; i < badges.Length; i++)
					Add(badges[i] = YanKUI.Text(null, "sp-badge"));
				Add(Close);
			}

			public void Set(TreeItem item, PackageAssetNode.ToggleState state)
			{
				indent.style.width = item.IsTally ? TallyIndent : item.Depth * IndentWidth;
				YanKUI.Show(Fold, !item.IsTally);
				YanKUI.Show(Check, !item.IsTally);
				YanKUI.Show(Name, !item.IsTally);
				Fold.EnableInClassList("sp-row__fold--none", !item.CanFold);
				YanKUI.Show(closedArrow, !item.IsOpen);
				YanKUI.Show(openArrow, item.IsOpen);
				SetState(Check, state);
			}

			/// <summary>Where a file is in the project, behind the name it has in the package; null = nothing there.</summary>
			public void SetOrigin(string text, string tip = null, bool renamed = false)
			{
				YanKUI.Show(origin, text != null);
				EnableInClassList("sp-row--moved", text != null);
				origin.text = text;
				origin.tooltip = tip;
				origin.EnableInClassList("sp-row__origin--renamed", renamed);
			}

			/// <param name="text">null = no badge there.</param>
			public void SetBadge(int index, string text, ImportConflictKind kind = default, string tip = null)
			{
				Label badge = badges[index];
				YanKUI.Show(badge, text != null);
				if (text == null) return;
				badge.text = text;
				badge.tooltip = tip;
				badge.EnableInClassList("sp-badge--new", kind == ImportConflictKind.New);
				badge.EnableInClassList("sp-badge--identical", kind == ImportConflictKind.Duplicate);
				badge.EnableInClassList("sp-badge--update", kind == ImportConflictKind.Update);
			}
		}

		/// <summary>
		/// A tree as a list of the rows that are open, so that only those in view are built. Up and Down move the picked row,
		/// Left and Right fold, Space ticks.
		/// </summary>
		private sealed class AssetTree
		{
			private readonly List<TreeItem> items = new List<TreeItem>();
			private readonly Action<List<TreeItem>> fill;
			private readonly Func<PackageAssetNode, PackageAssetNode.ToggleState> state;
			private readonly Action<TreeRow, TreeItem> bind;
			// The row last picked, kept while a closed folder hides it.
			private PackageAssetNode picked;

			public readonly ListView View;
			public event Action Ticked, Folded;
			public event Action<LoadedPackage> Closed;

			public AssetTree(Action<List<TreeItem>> fill, Func<PackageAssetNode, PackageAssetNode.ToggleState> state, Action<TreeRow, TreeItem> bind)
			{
				this.fill = fill;
				this.state = state;
				this.bind = bind;
				View = YanKUI.List(items, 20f, Make, Bind);
				View.selectionType = SelectionType.Single;
				View.selectionChanged += _ => picked = Has(View.selectedIndex) ? items[View.selectedIndex].Node : null;
				View.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
			}

			public int Count => items.Count;

			private bool Has(int index) => index >= 0 && index < items.Count;

			/// <summary>Other rows: something was added, filtered, sorted or folded.</summary>
			public void Rebuild()
			{
				items.Clear();
				fill(items);
				// With fewer rows than before the list would tell that another one was picked.
				View.SetSelectionWithoutNotify(Array.Empty<int>());
				View.RefreshItems();
				int index = picked == null ? -1 : items.FindIndex(item => item.Node == picked);
				if (index >= 0) View.SetSelectionWithoutNotify(new[] { index });
			}

			/// <summary>The picked row belongs to what was taken away.</summary>
			public void Forget() => picked = null;

			private VisualElement Make()
			{
				var row = new TreeRow();
				row.Fold.clicked += () => Toggle(row.Index);
				row.Check.RegisterValueChangedCallback(e =>
				{
					e.StopPropagation();
					Tick(row.Index);
				});
				row.Name.RegisterCallback<ClickEvent>(_ =>
				{
					if (Has(row.Index) && items[row.Index].IsPackage) Toggle(row.Index);
				});
				row.Close.clicked += () =>
				{
					if (Has(row.Index)) Closed?.Invoke(items[row.Index].Package);
				};
				return row;
			}

			private void Bind(VisualElement element, int index)
			{
				var row = (TreeRow)element;
				TreeItem item = items[index];
				row.Index = index;
				row.Set(item, state(item.Node));
				bind(row, item);
			}

			// The keys then go on from the row whose arrow or box was clicked.
			private void Pick(int index)
			{
				picked = items[index].Node;
				View.SetSelectionWithoutNotify(new[] { index });
				View.Focus();
			}

			private void Toggle(int index)
			{
				if (Has(index)) Fold(index, !items[index].IsOpen);
			}

			private void Fold(int index, bool open)
			{
				Pick(index);
				if (!items[index].CanFold || items[index].IsOpen == open) return;
				items[index].Open(open);
				Rebuild();
				Folded?.Invoke();
			}

			private void Tick(int index)
			{
				if (!Has(index)) return;
				Pick(index);
				PackageAssetNode node = items[index].Node;
				node.SetChecked(state(node) != PackageAssetNode.ToggleState.Checked, true);
				Ticked?.Invoke();
			}

			private void OnKey(KeyDownEvent e)
			{
				int index = View.selectedIndex;
				if (!Has(index)) return;
				TreeItem item = items[index];
				if (e.keyCode == KeyCode.Space) Tick(index);
				else if (e.keyCode == KeyCode.RightArrow) Fold(index, true);
				else if (e.keyCode != KeyCode.LeftArrow) return;
				else if (item.CanFold && item.IsOpen) Fold(index, false);
				else
				{
					int parent = items.FindLastIndex(index, above => above.Depth < item.Depth);
					if (parent >= 0)
					{
						View.selectedIndex = parent;
						View.ScrollToItem(parent);
					}
				}
				e.StopPropagation();
			}
		}
	}
}
