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

    /// <summary>How far something is, in one to three stages. The present one is wider and has the text.</summary>
    internal sealed class StageBar : VisualElement
    {
        readonly VisualElement[] _stages = new VisualElement[3], _fills = new VisualElement[3];
        readonly Label[] _texts = new Label[3];

        public StageBar()
        {
            AddToClassList("ymc-progress");
            for (int i = 0; i < 3; i++)
            {
                _stages[i] = YanKUI.Box("ymc-progress__stage", _fills[i] = YanKUI.Box("ymc-progress__fill"), _texts[i] = YanKUI.Text(null, "ymc-progress__text"));
                Add(_stages[i]);
            }
        }

        public void Set(int stages, int now, float amount, string text)
        {
            for (int i = 0; i < 3; i++)
            {
                YanKUI.Show(_stages[i], i < stages);
                _stages[i].EnableInClassList("ymc-progress__stage--now", i == now);
                _stages[i].EnableInClassList("ymc-progress__stage--first", i == 0);
                _stages[i].EnableInClassList("ymc-progress__stage--last", i == stages - 1);
                _fills[i].style.width = Length.Percent(i < now ? 100f : i == now ? Mathf.Clamp01(amount) * 100f : 0f);
                _texts[i].text = i == now ? text : null;
            }
        }
    }
}
