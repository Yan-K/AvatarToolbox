using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    // Extra bones. A chain of them is a strand: lit and picked by the whole of its line, and not only by its joints.
    internal sealed partial class PoseHandles
    {
        /// <summary>Pixels: the dot that stands for a strand, its other joints, one of those that is selected, and the one the tool does most with while it is open.</summary>
        private const float kStrand = 3.2f, kStrandJoint = 2.5f, kStrandSelected = 3.6f, kStrandEnd = 4.6f;
        /// <summary>Pixels: so near its line a press takes hold of a strand. Farther off, where it is only lit, a click selects and a drag draws a box.</summary>
        private const float kStrandTake = 6f;

        /// <summary>The strand under the mouse, and its joint that a click selects; null without one.</summary>
        private PoseStrand _lit;
        private PoseNode _litNode;
        /// <summary>One has something selected: the others step back.</summary>
        private bool _strandOpen;
        /// <summary>The joint of a strand the last press was for, or −1: pressed again in a double click it is so again, though its arrows may lie there by now.</summary>
        private int _strandPressed = -1;

        private void ShowStrands(PoseActor actor, PoseFigure figure, Event e)
        {
            var shows = OnPage(PosePage.Body) ? PoseView.ExtraShow : ExtraShow.Off;
            bool moves = Moves;
            actor.Rig.Groups.Mark(_stage.Selection, actor.Rig.Links);
            _strandOpen = false;
            foreach (var strand in figure.Strands)
            {
                bool open = strand.Chain.Open;
                _strandOpen |= open;
                strand.Chain.Follows = actor.FollowOf(strand.Chain);
                strand.Here = shows != ExtraShow.Off && strand.Chain.Shown;
                foreach (var node in strand.Nodes) node.Alpha = 0f;
                if (!strand.Here && !open) continue;
                strand.Measure(actor, figure, _version);
                strand.Look(moves, _camera);
                strand.Room = open ? 1f : RoomFor(figure, strand);
                strand.Alpha = open || PoseView.NearMouse <= 0f ? strand.Room : strand.Room * HandleMath.Nearness(strand.From(_mouse, out _), PoseView.NearMouse);
            }
            // In the events between, the one found last is still the one. Another Scene view may have been the last before a press.
            if (e.type == EventType.Layout || e.type == EventType.MouseMove || e.type == EventType.MouseDown) FindStrand(actor, e);
            foreach (var strand in figure.Strands)
                if (strand.Here || strand.Chain.Open) ShowDots(actor, strand, shows == ExtraShow.All, moves);
        }

        /// <summary>0 for a strand that is only a few pixels long, however it is turned. One of a single bone has no length to speak of.</summary>
        private float RoomFor(PoseFigure figure, PoseStrand strand)
        {
            if (!PoseView.HideSmall) return 1f;
            float length = strand.Nodes.Length > 1 ? strand.Length : Mathf.Max(strand.Length, 0.08f * figure.Rig.Scale * figure.Unit);
            return Mathf.Clamp01(length / _camera.PixelAt(strand.Points[0]) / 12f - 1f);
        }

        /// <summary>Which joints of a strand have a dot: one, or all while it is lit, has something selected, or all are to.</summary>
        private void ShowDots(PoseActor actor, PoseStrand strand, bool all, bool moves)
        {
            bool open = strand.Chain.Open, lit = strand == _lit;
            if (open || lit || all) strand.Know(actor);
            PoseNode main = strand.Main(moves), before = null;
            foreach (var node in strand.Nodes)
            {
                bool selected = open && _stage.IsSelected(actor, node.Link.Index);
                node.Dot = node == main ? open ? kStrandEnd : kStrand : selected ? kStrandSelected : kStrandJoint;
                if (selected || lit) node.Alpha = _camera.Sees(node.Handle) ? 1f : 0f;
                else if (strand.Here && (node == main || open || all && !Crowded(node, before, strand.Last))) node.Alpha = strand.Room * Dimmed(strand) * Near(node);
                if (node.Alpha > 0f) before = node;
            }
        }

        /// <summary>No room for a dot between the one before it and the last one of the strand.</summary>
        private static bool Crowded(PoseNode node, PoseNode before, PoseNode last) =>
            PoseView.HideSmall && before != null && node != last && ((node.Gui - before.Gui).sqrMagnitude < 81f || (node.Gui - last.Gui).sqrMagnitude < 81f);

        /// <summary>Those that go along with the one that is pulled step back the less the farther they go.</summary>
        private float Dimmed(PoseStrand strand) => _strandOpen && !strand.Chain.Open ? Mathf.Lerp(PoseView.OtherStrands, 1f, strand.Chain.Follows) : 1f;

        // ── The one under the mouse ──

        private void FindStrand(PoseActor actor, Event e)
        {
            // Pressed beside its line, it stays the one a click selects.
            if (_held.Grip == Grip.Empty && !_held.Done) return;
            _lit = FreeMouse(e) && FigureFor(actor) is PoseFigure figure ? figure.StrandAt(_mouse, _lit, PoseView.Covered == CoveredShow.Show, _camera) : null;
            _lit?.Know(actor);
            _litNode = _lit?.NodeAt(_mouse, Moves);
        }

        /// <summary>The line takes the mouse, for the joint nearest to it: after the dots, the arrows and rings, and before nothing at all.</summary>
        private void RegisterStrand(PoseActor actor)
        {
            if (_litNode == null || _held.Grip != Grip.None || _lit.Off > kStrandTake) return;
            // Bones and capsules are large, and hair lies on them: that behind them isn't lit.
            bool shapes = PoseView.Style == GizmoStyle.Bones || PoseView.Style == GizmoStyle.Capsules;
            HandleUtility.AddControl(IdOf(actor, _litNode.Link.Index), shapes ? 2f + _lit.Off / 12f : 3f + _lit.Off / 6f);
        }

        /// <summary>Once everything is registered: what is lit is what a click would select. A joint's dot may be another strand's, and a handle of another kind comes first.</summary>
        private void SettleStrand(PoseActor actor, Event e)
        {
            int id = HandleUtility.nearestControl;
            if (!FreeMouse(e) || id == 0 || id == kDefaultId) return;
            var grip = WhatIs(id, out var of, out int index);
            // After a move Unity's own box selection is the nearest beside everything. The layout before the next event tells.
            if (grip == Grip.None && e.type == EventType.MouseMove) return;
            _litNode = grip == Grip.Joint && of == actor ? FigureFor(actor)?.NodeOf(index) : null;
            _lit = _litNode?.Strand;
            if (_lit == null) _litNode = null;
        }

        // ── How they look ──

        /// <summary>The lines: faint ones that get stronger toward the tip, and above everything those that are lit or have something selected.</summary>
        private void DrawStrands(PoseFigure figure)
        {
            foreach (var strand in figure.Strands)
            {
                float alpha = strand.Alpha * Dimmed(strand);
                if (!strand.Here || strand.Chain.Open || strand == _lit || alpha <= 0f || !PoseView.Skeleton) continue;
                var color = ColorOf(strand.First);
                for (int i = 1; i < strand.Count; i++)
                    _under.Line(strand.Points[i - 1], strand.Points[i], 1.5f * PoseView.LineWidth, Faded(color, alpha * Mathf.Lerp(0.35f, 0.75f, (i - 1f) / (strand.Count - 1))), Faded(color, alpha * Mathf.Lerp(0.35f, 0.75f, i / (strand.Count - 1f))));
            }
            foreach (var strand in figure.Strands)
                if (strand.Here && strand.Chain.Open && strand != _lit) DrawStrand(strand, 3f, ColorOf(strand.First));
            if (_lit != null && _lit.Here) DrawStrand(_lit, 3.2f, Lit(ColorOf(_lit.First)));
        }

        private void DrawStrand(PoseStrand strand, float width, Color color)
        {
            width *= PoseView.LineWidth;
            _over.Polyline(strand.Points, strand.Count, width + 1.6f, Faded(kEdge, 0.55f));
            _over.Polyline(strand.Points, strand.Count, width, color);
        }
    }
}
