using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>The ready-made hands as small pictures, four in a row. Click one to use it.</summary>
    internal sealed class HandShapeGrid : VisualElement
    {
        private const int kColumns = 4;
        private readonly List<ShapeButton> _buttons = new List<ShapeButton>();

        /// <summary>The index of the name that was clicked.</summary>
        public event Action<int> Picked;

        /// <param name="names">HandShapes.Names. A name without a picture shows as text.</param>
        /// <param name="text">Turns an English text into the user's language; null = English.</param>
        public HandShapeGrid(IReadOnlyList<string> names, Func<string, string> text = null)
        {
            AddToClassList("pose-shapes");
            VisualElement row = null;
            for (int i = 0; i < names.Count; i++)
            {
                if (i % kColumns == 0)
                {
                    Add(row = new VisualElement());
                    row.AddToClassList("pose-shapes__row");
                }
                int shape = i;
                var button = new ShapeButton(names[i], text, () => Picked?.Invoke(shape));
                if (i % kColumns == kColumns - 1) button.AddToClassList("pose-shape--last");
                _buttons.Add(button);
                row.Add(button);
            }
            row?.AddToClassList("pose-shapes__row--last");
            RegisterCallback<KeyDownEvent>(Walk);
        }

        /// <summary>The hand the pose has now; −1 = none of them.</summary>
        public void SetCurrent(int shape)
        {
            for (int i = 0; i < _buttons.Count; i++) _buttons[i].SetOn(i == shape);
        }

        private void Walk(KeyDownEvent e)
        {
            int step = e.keyCode == KeyCode.LeftArrow ? -1 : e.keyCode == KeyCode.RightArrow ? 1
                : e.keyCode == KeyCode.UpArrow ? -kColumns : e.keyCode == KeyCode.DownArrow ? kColumns : 0;
            int at = _buttons.IndexOf(e.target as ShapeButton);
            if (step == 0 || at < 0) return;
            if (at + step >= 0 && at + step < _buttons.Count) _buttons[at + step].Focus();
            e.StopPropagation();
        }

        private sealed class ShapeButton : Button
        {
            private bool _on;

            public ShapeButton(string shape, Func<string, string> text, Action clicked) : base(clicked)
            {
                AddToClassList("pose-shape");
                if (!PoseShapes.Gestures.ContainsKey(shape))
                {
                    this.text = text != null ? text(shape) : shape;
                    return;
                }
                RegisterCallback<TooltipEvent>(e =>
                {
                    e.tooltip = text != null ? text(shape) : shape;
                    e.rect = worldBound;
                    e.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
                generateVisualContent += context =>
                {
                    float size = Mathf.Min(contentRect.width, contentRect.height) - 8f;
                    if (size > 4f) context.painter2D.Gesture(shape, new Rect(contentRect.center - Vector2.one * (size / 2f), Vector2.one * size), _on);
                };
            }

            public void SetOn(bool on)
            {
                if (_on == on) return;
                _on = on;
                EnableInClassList("pose-on", on);
                MarkDirtyRepaint();
            }
        }
    }
}
