using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using YanK.PoseEditor;

namespace YanK.MaterialConverter
{
    /// <summary>A small sign that can be changed, in the colour of the text around it: one of the shapes below, or an icon of the toolbox.</summary>
    internal sealed class Mark : VisualElement
    {
        static readonly Dictionary<string, (PosePath[] areas, PosePath[] lines)> s_shapes = new Dictionary<string, (PosePath[], PosePath[])>
        {
            ["dot"] = (Paths("A.5 .5 .4 0 360"), Paths()),
            ["diamond"] = (Paths("M.5 .03L.97 .5L.5 .97L.03 .5Z"), Paths()),
            ["cross"] = (Paths(), Paths("M.12 .12L.88 .88", "M.88 .12L.12 .88")),
            ["tick"] = (Paths(), Paths("M.08 .54L.38 .84L.92 .2")),
            ["history"] = (Paths(), Paths("A.5 .5 .3625 0 360", "M.5 .275L.5 .5L.6625 .6")),
            ["about"] = (Paths(), Paths("M.175 .4C.3 .25 .4 .3 .5 .38C.6 .46 .7 .5 .825 .36", "M.175 .66C.3 .51 .4 .56 .5 .64C.6 .72 .7 .76 .825 .62")),
        };

        readonly float _size, _weight;
        readonly Dictionary<string, YanKIcon> _icons = new Dictionary<string, YanKIcon>();
        string _shape;

        /// <param name="weight">Of the lines, where the size is 1.</param>
        public Mark(float size, float weight = 0.12f)
        {
            _size = size;
            _weight = weight;
            AddToClassList("ymc-mark");
            style.width = style.height = size;
            generateVisualContent += Draw;
        }

        static PosePath[] Paths(params string[] data) => Array.ConvertAll(data, d => new PosePath(d));

        /// <summary>Null = nothing, but its room stays.</summary>
        public void Set(string shape)
        {
            foreach (var icon in _icons.Values) YanKUI.Show(icon, false);
            _shape = shape;
            MarkDirtyRepaint();
            if (shape == null || s_shapes.ContainsKey(shape)) return;
            if (!_icons.TryGetValue(shape, out var known)) Add(_icons[shape] = known = new YanKIcon(shape, _size));
            YanKUI.Show(known, true);
            known.MarkDirtyRepaint();
        }

        void Draw(MeshGenerationContext context)
        {
            if (_shape == null || !(contentRect.width > 1f) || !s_shapes.TryGetValue(_shape, out var shape)) return;
            float size = Mathf.Min(contentRect.width, contentRect.height);
            var frame = new PoseFrame(contentRect.center - Vector2.one * (size / 2f), size);
            foreach (var path in shape.areas) context.painter2D.FillPath(path, frame, resolvedStyle.color);
            foreach (var path in shape.lines) context.painter2D.StrokePath(path, frame, resolvedStyle.color, size * _weight);
        }
    }

    /// <summary>The place where materials can be dropped: a dashed frame, which USS can't draw.</summary>
    internal sealed class DashedBox : VisualElement
    {
        const float kDash = 4f, kGap = 3f, kRadius = 4f;
        static readonly Color s_line = new Color32(0x77, 0x77, 0x77, 0xff);

        public DashedBox()
        {
            AddToClassList("ymc-drop");
            generateVisualContent += Draw;
        }

        void Draw(MeshGenerationContext context)
        {
            var r = new Rect(0.5f, 0.5f, layout.width - 1f, layout.height - 1f);
            if (r.width < 10f || r.height < 10f) return;
            var p = context.painter2D;
            p.strokeColor = s_line;
            p.lineWidth = 1f;
            // Along the edges only; the corners are short arcs.
            Edge(p, new Vector2(r.xMin + kRadius, r.yMin), new Vector2(r.xMax - kRadius, r.yMin));
            Edge(p, new Vector2(r.xMax, r.yMin + kRadius), new Vector2(r.xMax, r.yMax - kRadius));
            Edge(p, new Vector2(r.xMax - kRadius, r.yMax), new Vector2(r.xMin + kRadius, r.yMax));
            Edge(p, new Vector2(r.xMin, r.yMax - kRadius), new Vector2(r.xMin, r.yMin + kRadius));
            Corner(p, new Vector2(r.xMin + kRadius, r.yMin + kRadius), 180f);
            Corner(p, new Vector2(r.xMax - kRadius, r.yMin + kRadius), 270f);
            Corner(p, new Vector2(r.xMax - kRadius, r.yMax - kRadius), 0f);
            Corner(p, new Vector2(r.xMin + kRadius, r.yMax - kRadius), 90f);
        }

        static void Edge(Painter2D p, Vector2 from, Vector2 to)
        {
            float length = (to - from).magnitude;
            var way = (to - from) / length;
            p.BeginPath();
            for (float at = 0f; at < length; at += kDash + kGap)
            {
                p.MoveTo(from + way * at);
                p.LineTo(from + way * Mathf.Min(length, at + kDash));
            }
            p.Stroke();
        }

        static void Corner(Painter2D p, Vector2 center, float from)
        {
            p.BeginPath();
            p.Arc(center, kRadius, from, from + 90f);
            p.Stroke();
        }
    }

    /// <summary>The one bar of a conversion or a scan, in place of the button: how many of how many, nothing about stages.</summary>
    internal sealed class ProgressLine : VisualElement
    {
        readonly VisualElement _fill = new VisualElement();
        readonly Label _text = YanKUI.Text(null, "ymc-progress__text");

        public ProgressLine()
        {
            AddToClassList("ymc-progress");
            _fill.AddToClassList("ymc-progress__fill");
            _fill.pickingMode = _text.pickingMode = PickingMode.Ignore;
            Add(_fill);
            Add(_text);
        }

        public string Text => _text.text;

        public void Set(float amount, string text)
        {
            _fill.style.width = Length.Percent(Mathf.Clamp01(amount) * 100f);
            _text.text = text;
        }
    }
}
