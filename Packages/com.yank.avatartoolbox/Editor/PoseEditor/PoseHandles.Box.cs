using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    // A drag that begins beside the handles draws a box; letting go selects the joints that show in it.
    internal sealed partial class PoseHandles
    {
        private readonly List<int> _boxed = new List<int>(), _others = new List<int>();
        /// <summary>Whose joints those are.</summary>
        private PoseActor _boxedOf;

        private bool IsBoxing => _held.Grip == Grip.Box;
        private Rect Box => PoseBox.Of(_held.Pressed, _held.Last);

        /// <summary>Goes on with the box, or begins one. False: something else is held.</summary>
        private bool DragBox(SceneView view, Event e)
        {
            if (_held.Grip == Grip.Empty && _held.Id == kDefaultId && !_held.Done && PoseBox.Began(_held.Pressed, e.mousePosition))
            {
                _held.Grip = Grip.Box;
                _held.Moving = true;
            }
            if (!IsBoxing) return false;
            _held.Last = e.mousePosition;
            view.Repaint();
            return true;
        }

        /// <summary>
        /// The joints in the box that could be clicked now: the active character's. Where it has none, a plain box takes those of
        /// the character with the most; Shift and Ctrl only change what is selected already.
        /// </summary>
        private void FindBoxed(Picking how)
        {
            _boxedOf = _stage.Active;
            Collect(_boxedOf, _boxed);
            if (_boxed.Count > 0 || how != Picking.Only || !PoseView.Others) return;
            foreach (var actor in _stage.Actors)
            {
                if (actor == _stage.Active) continue;
                Collect(actor, _others);
                if (_others.Count <= _boxed.Count) continue;
                _boxedOf = actor;
                _boxed.Clear();
                _boxed.AddRange(_others);
            }
        }

        private void Collect(PoseActor actor, List<int> into)
        {
            into.Clear();
            if (!(FigureFor(actor) is PoseFigure figure)) return;
            var box = Box;
            foreach (var node in figure.Human)
                if (node.Alpha > 0f && PoseBox.Has(box, node.Gui)) into.Add(node.Link.Index);
            foreach (var node in figure.Extras)
                if (node.Alpha > 0f && PoseBox.Has(box, node.Gui)) into.Add(node.Link.Index);
        }

        private static Picking HowOf(Event e) => EditorGUI.actionKey ? Picking.Toggle : e.shift ? Picking.Add : Picking.Only;

        /// <summary>The button came up. With nothing in the box it is like a click beside the joints.</summary>
        private void TakeBox(SceneView view, Event e)
        {
            _held.Last = e.mousePosition;
            Measure(view, e);
            FindBoxed(HowOf(e));
            if (_boxed.Count > 0) _stage.Select(_boxedOf, PoseBox.Pick(_boxedOf == _stage.Active ? _stage.Selection : new int[0], _boxed, HowOf(e)));
            else if (HowOf(e) == Picking.Only) _stage.ClearSelection();
        }

        /// <summary>Under the mouse, or in the box. Of a strand under the mouse the joint a click selects.</summary>
        private bool IsLit(PoseActor actor, PoseNode node) => IsBoxing ? _boxedOf == actor && _boxed.Contains(node.Link.Index) : node == _litNode || _hovered == IdOf(actor, node.Link.Index);

        private void DrawBox()
        {
            if (!IsBoxing) return;
            Handles.BeginGUI();
            var box = Box;
            Color edge = PoseView.Selected;
            EditorGUI.DrawRect(box, Faded(edge, 0.1f));
            edge = Faded(edge, 0.7f);
            EditorGUI.DrawRect(new Rect(box.x, box.y, box.width, 1f), edge);
            EditorGUI.DrawRect(new Rect(box.x, box.yMax - 1f, box.width, 1f), edge);
            EditorGUI.DrawRect(new Rect(box.x, box.y, 1f, box.height), edge);
            EditorGUI.DrawRect(new Rect(box.xMax - 1f, box.y, 1f, box.height), edge);
            Handles.EndGUI();
        }
    }
}
