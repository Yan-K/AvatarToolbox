using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The extra bones as a list: a row per group with its eye, colour and "only this one", and below it, when it is open, a row per
    /// chain. What isn't worn lies in a part of its own at the end. It shows what <see cref="ExtraGroups"/> says and only tells what
    /// the user wants; the window does it and calls <see cref="Refresh"/>.
    /// </summary>
    internal sealed class ExtraList : VisualElement
    {
        private const float kRow = 20f;

        /// <summary>A row: a chain, a group, or with neither the one that opens what isn't worn.</summary>
        private sealed class Item
        {
            public ExtraGroup Group;
            public ExtraChain Chain;
        }

        private readonly Glyph _fold;
        private readonly ToolbarSearchField _search;
        /// <summary>The two switches of the title: whether extra bones show at all, and whether all their joints do.</summary>
        private readonly Button _view, _all;
        private readonly ListView _list;
        private readonly List<Item> _items = new List<Item>();
        private readonly HashSet<string> _openGroups = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<int> _selected = new HashSet<int>();
        private readonly List<int> _rows = new List<int>();
        private ExtraGroups _groups;
        private string[] _words = Array.Empty<string>();
        private int _primary = PoseStage.Nothing;
        private bool _open = true, _restOpen, _telling, _refreshing;
        /// <summary>The list was clicked with Ctrl last: that row is added or taken out, the others stay.</summary>
        private bool _toggles;

        /// <summary>An eye was clicked: these chains are to show, or not.</summary>
        public event Action<IReadOnlyList<ExtraChain>, bool> ShownRequested;
        /// <summary>Only this group is to show; all again if it is the only one already.</summary>
        public event Action<ExtraGroup> OnlyRequested;
        /// <summary>All chains selected in the list now, the last one picked last. <see cref="ExtraGroups.Joints"/> gives their joints.</summary>
        public event Action<IReadOnlyList<ExtraChain>> Picked;
        /// <summary>Right click on one of the title's switches: a menu with what else there is to choose belongs below it.</summary>
        public event Action<VisualElement> ViewRequested;
        /// <summary>Right click on a group, or on a chain of it (null: the group itself). The position is the window's.</summary>
        public event Action<ExtraGroup, ExtraChain, Vector2> MenuRequested;
        /// <summary>The list was opened or closed by its title.</summary>
        public event Action<bool> OpenChanged;

        public ExtraList()
        {
            AddToClassList("pose-extras");
            _fold = new Glyph("down", 11f);
            var title = new Label(T("ypeShowExtraBones", "Extra Bones"));
            title.AddToClassList("pose-extras__title");
            var opener = new Button(() =>
            {
                Open = !Open;
                OpenChanged?.Invoke(Open);
            });
            opener.AddToClassList("pose-extras__opener");
            opener.Add(_fold);
            opener.Add(title);
            _search = new ToolbarSearchField();
            _search.AddToClassList("pose-extras__search");
            _search.RegisterValueChangedCallback(e => Search(e.newValue));
            _view = Flat(new Eye(), () => PoseView.Extras = !PoseView.Extras);
            _view.tooltip = T("ypeShowExtraBones", "Extra Bones");
            _all = Flat(new Glyph("jointsFirst", 15f), () => PoseView.ExtraAll = !PoseView.ExtraAll);
            _all.tooltip = T("ypeAllJoints", "All Joints");
            foreach (var button in new[] { _view, _all }) button.RegisterCallback<ContextClickEvent>(_ => ViewRequested?.Invoke(button));
            var head = new VisualElement();
            head.AddToClassList("pose-extras__head");
            head.Add(opener);
            head.Add(_search);
            head.Add(_view);
            head.Add(_all);
            Add(head);

            _list = new ListView(_items, kRow, () => new Row(this), (row, i) => ((Row)row).Set(_items[i]))
            {
                selectionType = SelectionType.Multiple, virtualizationMethod = CollectionVirtualizationMethod.FixedHeight, horizontalScrollingEnabled = false,
            };
            _list.AddToClassList("pose-extras__list");
            _list.selectionChanged += _ => OnPicked();
            _list.itemsChosen += _ => Fold(_list.selectedItem as Item);
            _list.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            _list.RegisterCallback<PointerDownEvent>(e => _toggles = e.actionKey, TrickleDown.TrickleDown);
            Add(_list);
            Refresh();
        }

        // ── What the window says ──

        /// <summary>The groups of the character worked on; null without one.</summary>
        public void SetGroups(ExtraGroups groups)
        {
            _groups = groups;
            Refresh();
        }

        /// <summary>The joints selected in the Scene view, the primary one last; those that are no extra bones don't matter. The list scrolls to it.</summary>
        public void SetSelection(IReadOnlyList<int> links)
        {
            _selected.Clear();
            for (int i = 0; i < links.Count; i++) _selected.Add(links[i]);
            _primary = links.Count > 0 ? links[links.Count - 1] : PoseStage.Nothing;
            // Picked in the list, the list has it already, and knows better where the next arrow key goes on from.
            if (_telling) return;
            SelectRows();
            int at = _items.FindIndex(i => i.Chain != null ? Array.IndexOf(i.Chain.Bones, _primary) >= 0 : i.Group != null && !IsOpen(i.Group) && i.Group.Chains.Exists(c => Array.IndexOf(c.Bones, _primary) >= 0));
            if (at >= 0 && _open) _list.ScrollToItem(at);
        }

        /// <summary>The list below its title; the title's switches stay.</summary>
        public bool Open
        {
            get => _open;
            set
            {
                _open = value;
                _fold.Icon = value ? "down" : "right";
                _list.style.display = _search.style.display = value ? DisplayStyle.Flex : DisplayStyle.None;
                EnableInClassList("pose-extras--closed", !value);
            }
        }

        /// <summary>How high its rows are with every group open, whatever is open or searched for: sized by this, the list doesn't move when a group is opened.</summary>
        public float FullHeight => _groups == null ? 0f : (_groups.Groups.Sum(g => 1 + g.Chains.Count) + (_groups.Groups.Any(g => !g.Worn) ? 1 : 0)) * kRow;

        /// <summary>After <see cref="ExtraGroups.Changed"/>, <see cref="PoseView.Changed"/>, or when <see cref="ExtraGroups.ReadEdited"/> says so.</summary>
        public void Refresh()
        {
            _items.Clear();
            bool rest = false;
            if (_groups != null)
                foreach (var group in _groups.Groups)
                {
                    if (!group.Worn && !rest && _words.Length == 0)
                    {
                        rest = true;
                        _items.Add(new Item());
                    }
                    if (rest && !_restOpen) break;
                    bool all = Matches(group.Label, group.Path, null);
                    var chains = all ? IsOpen(group) ? group.Chains : null : group.Chains.FindAll(c => Matches(group.Label, group.Path, c.Words));
                    if (!all && chains.Count == 0) continue;
                    _items.Add(new Item { Group = group });
                    if (chains != null)
                        foreach (var chain in chains) _items.Add(new Item { Group = group, Chain = chain });
                }
            // As high as it needs to be; with less room it scrolls.
            _list.style.flexBasis = _items.Count * kRow;
            _list.style.minHeight = Mathf.Min(_items.Count, 3) * kRow;
            _view.Q<Eye>().On = PoseView.Extras;
            _all.Q<Glyph>().Icon = PoseView.ExtraAll ? "jointsAll" : "jointsFirst";
            _all.SetEnabled(PoseView.Extras);
            // With fewer rows than before the list would tell that others are selected.
            _refreshing = true;
            _list.SetSelectionWithoutNotify(Array.Empty<int>());
            _list.RefreshItems();
            SelectRows();
            _refreshing = false;
        }

        // ── Searching ──

        private void Search(string text)
        {
            _words = (text ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Refresh();
        }

        /// <summary>Every word is somewhere in one of the texts.</summary>
        private bool Matches(string name, string path, string words)
        {
            foreach (string word in _words)
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0 && path.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0
                    && (words == null || words.IndexOf(word, StringComparison.OrdinalIgnoreCase) < 0)) return false;
            return true;
        }

        // ── Opening groups ──

        private bool IsOpen(ExtraGroup group) => _openGroups.Contains(group.Key);

        private void Fold(Item item, bool? open = null)
        {
            if (item == null || item.Chain != null) return;
            if (item.Group == null) _restOpen = open ?? !_restOpen;
            else if (open ?? !IsOpen(item.Group)) _openGroups.Add(item.Group.Key);
            else _openGroups.Remove(item.Group.Key);
            Refresh();
        }

        private void OnKey(KeyDownEvent e)
        {
            _toggles = false;
            if (e.keyCode != KeyCode.LeftArrow && e.keyCode != KeyCode.RightArrow || !(_list.selectedItem is Item item)) return;
            if (item.Chain != null) return;
            Fold(item, e.keyCode == KeyCode.RightArrow);
            e.StopPropagation();
        }

        // ── Selecting ──

        private void OnPicked()
        {
            if (_refreshing) return;
            var chains = _list.selectedIndices.Where(i => i >= 0 && i < _items.Count && _items[i].Group != null).SelectMany(PickedAt).Distinct().ToList();
            // Only the row that opens the rest: nothing to select, and nothing to lose either.
            if (chains.Count == 0 && _list.selectedIndex >= 0) return;
            _telling = true;
            try
            {
                Picked?.Invoke(chains);
            }
            finally
            {
                _telling = false;
            }
        }

        /// <summary>What a selected row stands for: a closed group marked for some of its chains only for those while others are added with Ctrl, else for all of it.</summary>
        private IReadOnlyList<ExtraChain> PickedAt(int row)
        {
            var item = _items[row];
            var had = _toggles && item.Chain == null && !IsListed(row) ? item.Group.Chains.FindAll(HasSelected) : null;
            return had != null && had.Count > 0 ? had : ChainsOf(item);
        }

        private static IReadOnlyList<ExtraChain> ChainsOf(Item item) => item.Chain != null ? new[] { item.Chain } : (IReadOnlyList<ExtraChain>)item.Group.Chains;

        private bool HasSelected(ExtraChain chain) => Array.Exists(chain.Bones, _selected.Contains);

        /// <summary>Chains of the group in this row have rows of their own below it.</summary>
        private bool IsListed(int row) => row + 1 < _items.Count && _items[row + 1].Chain != null;

        /// <summary>Marks the rows of the chains with something selected; of a closed group the group's, of an open one only when it is all of them.</summary>
        private void SelectRows()
        {
            _rows.Clear();
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item.Group == null || _selected.Count == 0) continue;
                if (item.Chain != null ? HasSelected(item.Chain) : IsListed(i) ? item.Group.Chains.TrueForAll(HasSelected) : item.Group.Chains.Exists(HasSelected)) _rows.Add(i);
            }
            _list.SetSelectionWithoutNotify(_rows);
        }

        // ── Pieces ──

        private static Button Flat(VisualElement picture, Action clicked)
        {
            var button = new Button(clicked) { focusable = false };
            button.AddToClassList("pose-extras__flat");
            button.Add(picture);
            return button;
        }

        private sealed class Row : VisualElement
        {
            private readonly ExtraList _owner;
            private readonly Button _eye, _foldButton, _only;
            private readonly VisualElement _dot = new VisualElement(), _edited = new VisualElement();
            private readonly Label _name = new Label();
            private Item _item;

            public Row(ExtraList owner)
            {
                _owner = owner;
                AddToClassList("pose-extras__row");
                _eye = Flat(new Eye(), () => _owner.ShownRequested?.Invoke(ChainsOf(_item), !IsShown()));
                _foldButton = Flat(new Glyph("right", 11f), () => _owner.Fold(_item));
                _foldButton.AddToClassList("pose-extras__fold");
                _dot.AddToClassList("pose-extras__dot");
                _name.AddToClassList("pose-extras__name");
                _edited.AddToClassList("pose-extras__edited");
                _only = Flat(new Glyph("only", 12f), () => _owner.OnlyRequested?.Invoke(_item.Group));
                _only.AddToClassList("pose-extras__only");
                _only.tooltip = T("ypeExtraOnly", "Show Only This") + PoseEditorWindow.ClothesTip;
                foreach (var piece in new VisualElement[] { _eye, _foldButton, _dot, _name, _edited, _only }) Add(piece);
                // The part that isn't worn opens wherever its row is clicked; it can't be selected.
                RegisterCallback<PointerDownEvent>(e =>
                {
                    if (e.button != 0 || _item == null || _item.Group != null) return;
                    e.StopPropagation();
                    _owner.Fold(_item);
                });
                RegisterCallback<ContextClickEvent>(e =>
                {
                    if (_item?.Group != null) _owner.MenuRequested?.Invoke(_item.Group, _item.Chain, e.mousePosition);
                });
            }

            private bool IsShown() => _item.Chain != null ? _item.Chain.Shown : _item.Group.Chains.Exists(c => c.Shown);

            public void Set(Item item)
            {
                _item = item;
                ExtraGroup group = item.Group;
                ExtraChain chain = item.Chain;
                bool shown = group != null && IsShown();
                EnableInClassList("pose-extras__row--rest", group == null);
                EnableInClassList("pose-extras__row--chain", chain != null);
                EnableInClassList("pose-extras__row--off", group != null && (!shown || !PoseView.Extras));
                Show(_eye, group != null);
                Show(_foldButton, chain == null);
                Show(_dot, group != null && chain == null);
                Show(_only, group != null && chain == null);
                _name.text = chain != null ? chain.Name : group != null ? group.Label : T("ypeExtraRest", "Not Worn");
                tooltip = chain != null ? chain.Path : group?.Path ?? string.Empty;
                _foldButton.Q<Glyph>().Icon = (group == null ? _owner._restOpen : _owner.IsOpen(group)) ? "down" : "right";
                Show(_edited, chain != null ? chain.Edited : group != null && group.Chains.Exists(c => c.Edited));
                if (group == null) return;
                var eye = _eye.Q<Eye>();
                eye.On = shown;
                // Some of it shows.
                eye.style.opacity = chain == null && shown && group.Chains.Exists(c => !c.Shown) ? 0.5f : 1f;
                _dot.style.backgroundColor = PoseView.ExtraColor(group.Color);
                _only.EnableInClassList("pose-on", _owner._groups.Solo == group);
            }

            private static void Show(VisualElement element, bool on) => element.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
        }

        /// <summary>Unity's own picture of what is visible or not.</summary>
        private sealed class Eye : Image
        {
            private bool? _on;

            public Eye()
            {
                scaleMode = ScaleMode.ScaleToFit;
                pickingMode = PickingMode.Ignore;
                style.width = style.height = 16f;
                On = true;
            }

            public bool On
            {
                set
                {
                    if (_on == value) return;
                    _on = value;
                    image = EditorGUIUtility.IconContent(value ? "animationvisibilitytoggleon" : "animationvisibilitytoggleoff").image;
                }
            }
        }

        /// <summary>An icon that can become another one, in the colour of the text around it.</summary>
        private sealed class Glyph : VisualElement
        {
            private string _icon;

            public Glyph(string icon, float size)
            {
                _icon = icon;
                pickingMode = PickingMode.Ignore;
                AddToClassList("pose-icon");
                style.width = style.height = size;
                generateVisualContent += Paint;
            }

            public string Icon
            {
                set
                {
                    if (_icon == value) return;
                    _icon = value;
                    MarkDirtyRepaint();
                }
            }

            private void Paint(MeshGenerationContext context)
            {
                float size = Mathf.Min(contentRect.width, contentRect.height);
                if (size > 1f) context.painter2D.Icon(_icon, contentRect.center, size, resolvedStyle.color);
            }
        }
    }
}
