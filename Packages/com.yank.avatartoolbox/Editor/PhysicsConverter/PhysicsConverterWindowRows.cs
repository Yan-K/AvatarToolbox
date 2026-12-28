using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PhysicsConverter
{
    /// <summary>The small picture that tells what kind a line is.</summary>
    public sealed class MarkView : VisualElement
    {
        private ListMark _mark;

        public MarkView(ListMark mark = ListMark.None)
        {
            AddToClassList("ypc-mark");
            pickingMode = PickingMode.Ignore;
            Mark = mark;
        }

        public ListMark Mark
        {
            get => _mark;
            set
            {
                if (_mark == value) return;
                RemoveFromClassList(ClassOf(_mark));
                _mark = value;
                AddToClassList(ClassOf(_mark));
                Clear();
                string icon = IconOf(value);
                if (icon != null) Add(new YanKIcon(icon, 12f));
                else if (value == ListMark.Approximate) Add(YanKUI.Text("≈", "ypc-mark__sign"));
            }
        }

        private static string ClassOf(ListMark mark) => "ypc-mark--" + mark.ToString().ToLowerInvariant();

        private static string IconOf(ListMark mark)
        {
            switch (mark)
            {
                case ListMark.Note: return "info";
                case ListMark.Lost: return "minus";
                case ListMark.Warning: return "warning";
                case ListMark.Error: return "close";
                case ListMark.Done: return "check";
                case ListMark.Skipped: return "minus";
                case ListMark.Added: return "plus";
                case ListMark.File: return "folder";
                case ListMark.Animation: return "clip";
                default: return null;
            }
        }
    }

    /// <summary>
    /// A list of items and what there is to say about them. All rows are of one height, so that only those that show are built.
    /// A long text takes several rows: each holds the whole text, moved up, and shows its part of it.
    /// </summary>
    public sealed class LineList : VisualElement
    {
        // Comes out as whole pixels at a display scale of 125 %, 150 % and 175 % too, so the parts of a text meet.
        private const float kRow = 24f;
        // The last three are the same as in the style sheet.
        private const float kTextLeft = 30f, kTextRight = 32f, kScrollbar = 14f, kInside = 22f, kGrouped = 16f, kMember = 18f;

        private readonly struct Place
        {
            public readonly int Line, Part, Parts;
            public Place(int line, int part, int parts) { Line = line; Part = part; Parts = parts; }
        }

        private sealed class RowView : VisualElement
        {
            public int Index = -1;
            public VisualElement Item;
            public readonly MarkView Mark = new MarkView();
            public readonly YanKObject Thing = new YanKObject();
            public readonly Label Title = YanKUI.Text(null, "ypc-line__title"), Note = YanKUI.Text(null, "ypc-line__note"), Text = YanKUI.Text(null, "ypc-line__text");
            public Button Select;
        }

        private readonly List<Place> _places = new List<Place>();
        private readonly ListView _list;
        private readonly Label _ruler;
        private readonly Func<VisualElement> _makeItem;
        private readonly Action<VisualElement, ListLine> _showItem;
        private IReadOnlyList<ListLine> _lines = Array.Empty<ListLine>();
        private float _width;
        private bool _grouped;

        /// <summary>A row was clicked, but not a button or a box in it. Null when rows can't be picked.</summary>
        public Action<ListLine, ClickEvent> Clicked;
        /// <summary>Whether a row is shown as picked. Null when rows can't be.</summary>
        public Func<ListLine, bool> IsPicked;

        /// <param name="makeItem">Makes the inside of a row for a <see cref="LineKind.Item"/>, <see cref="LineKind.Group"/> or <see cref="LineKind.Merged"/>. It is used for one after another.</param>
        public LineList(Func<VisualElement> makeItem, Action<VisualElement, ListLine> showItem)
        {
            _makeItem = makeItem;
            _showItem = showItem;
            AddToClassList("ypc-lines");
            _ruler = YanKUI.Text(null, "ypc-line__text");
            _ruler.AddToClassList("ypc-line__ruler");
            _ruler.pickingMode = PickingMode.Ignore;
            Add(_ruler);
            Add(_list = YanKUI.List(_places, kRow, MakeRow, (element, index) => Show((RowView)element, index)));
            RegisterCallback<GeometryChangedEvent>(e =>
            {
                // Hidden, it has no width.
                if (e.newRect.width <= 1f || Mathf.Abs(e.newRect.width - _width) < 0.5f) return;
                _width = e.newRect.width;
                Lay();
            });
        }

        public void Set(IReadOnlyList<ListLine> lines)
        {
            _lines = lines;
            Lay();
        }

        /// <summary>The same lines, with something else to show in them.</summary>
        public void Refresh() => _list.RefreshItems();

        /// <summary>Whether all but the groups stand further in, below the group they are in.</summary>
        public bool Grouped
        {
            get => _grouped;
            set
            {
                _grouped = value;
                EnableInClassList("ypc-lines--grouped", value);
            }
        }

        private float LeftOf(ListLine line) => (line.IsInside ? kTextLeft + kInside : kTextLeft) + (_grouped ? kGrouped : 0f) + (line.IsMember ? kMember : 0f);
        private float WidthOf(ListLine line) => Mathf.Max(40f, _width - kScrollbar - LeftOf(line) - kTextRight);

        private void Lay()
        {
            _places.Clear();
            for (int i = 0; i < _lines.Count; i++)
            {
                int parts = PartsOf(_lines[i]);
                for (int part = 0; part < parts; part++) _places.Add(new Place(i, part, parts));
            }
            _list.RefreshItems();
        }

        private static bool Wraps(ListLine line) => line.Kind == LineKind.Text && line.Name == null;

        private int PartsOf(ListLine line)
        {
            if (!Wraps(line) || _width <= 1f || panel == null) return 1;
            float height = _ruler.MeasureTextSize(line.Text, WidthOf(line), MeasureMode.Exactly, 0f, MeasureMode.Undefined).y;
            return Mathf.Max(1, Mathf.CeilToInt((height + 3f) / kRow));
        }

        private VisualElement MakeRow()
        {
            var row = new RowView();
            row.AddToClassList("yk-item");
            row.AddToClassList("ypc-row");
            if (_makeItem != null)
            {
                row.Item = _makeItem();
                row.Item.AddToClassList("ypc-row__item");
                row.Add(row.Item);
            }
            row.Select = YanKUI.Flat("target", () => Select(row.Index), null);
            foreach (var part in new VisualElement[] { row.Mark, row.Title, row.Thing, row.Note, row.Text, row.Select }) row.Add(part);
            row.RegisterCallback<ClickEvent>(e =>
            {
                if (Clicked == null || row.Index < 0 || row.Index >= _places.Count) return;
                for (var at = e.target as VisualElement; at != null && at != row; at = at.parent)
                    if (at is Button || at is Toggle) return;
                Clicked(_lines[_places[row.Index].Line], e);
            });
            return row;
        }

        private void Select(int index)
        {
            if (index < 0 || index >= _places.Count) return;
            var objects = _lines[_places[index].Line].Objects.Where(o => o).Select(o => o is Component c ? c.gameObject : o).Distinct().ToArray();
            if (objects.Length == 0) return;
            Selection.objects = objects;
            EditorGUIUtility.PingObject(objects[0]);
        }

        private void Show(RowView row, int index)
        {
            row.Index = index;
            if (index < 0 || index >= _places.Count) return;
            var place = _places[index];
            var line = _lines[place.Line];
            bool item = line.Kind == LineKind.Item || line.Kind == LineKind.Group || line.Kind == LineKind.Merged, title = line.Kind == LineKind.Title, wraps = Wraps(line);

            row.EnableInClassList("ypc-row--line", !item);
            row.EnableInClassList("ypc-row--group", line.Kind == LineKind.Group);
            row.EnableInClassList("ypc-row--inside", line.IsInside);
            row.EnableInClassList("ypc-row--member", line.IsMember);
            row.EnableInClassList("ypc-row--picked", IsPicked != null && IsPicked(line));
            if (row.Item != null) YanKUI.Show(row.Item, item);
            YanKUI.Show(row.Mark, !item && place.Part == 0 && line.Mark != ListMark.None);
            YanKUI.Show(row.Title, title);
            YanKUI.Show(row.Thing, line.Kind == LineKind.Text && !wraps && line.Thing);
            YanKUI.Show(row.Note, line.Kind == LineKind.Text && !wraps);
            YanKUI.Show(row.Text, wraps);
            YanKUI.Show(row.Select, wraps && place.Part == 0 && line.Objects.Exists(o => o));
            row.tooltip = null;
            if (item)
            {
                _showItem(row.Item, line);
                return;
            }

            row.Mark.Mark = line.Mark;
            if (title) row.Title.text = row.tooltip = line.Text;
            else if (wraps)
            {
                row.Text.text = line.Text;
                row.Text.style.left = LeftOf(line);
                row.Text.style.width = WidthOf(line);
                row.Text.style.height = place.Parts * kRow;
                row.Text.style.top = -place.Part * kRow;
            }
            else
            {
                row.Thing.Set(line.Thing);
                row.Note.text = line.Thing ? line.Text : line.Name + "  " + line.Text;
                row.Note.tooltip = line.Text;
            }
        }
    }
}
