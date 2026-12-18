using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    // The starting pose beside the edited one: a faint skeleton under the handles, and what the Scene view does while the avatars show it.
    internal sealed partial class PoseHandles
    {
        /// <summary>The joints of a character's starting pose, in the avatar's space.</summary>
        private sealed class StartFigure
        {
            public Vector3[] Points;
            /// <summary>The pose they were read from, to notice another one.</summary>
            public readonly PoseData Of = new PoseData();
        }

        private static readonly Color kStart = new Color(0.86f, 0.9f, 0.96f);
        private readonly Dictionary<PoseRig, StartFigure> _starts = new Dictionary<PoseRig, StartFigure>();

        /// <summary>
        /// In place of <see cref="OnSceneGUI"/> while the avatars show their starting poses: no handles, and clicks select nothing in the
        /// scene either. Returns whether the user wants to go on editing (a click, Esc).
        /// </summary>
        public bool OnCompareGUI()
        {
            var e = Event.current;
            // A right click that began before isn't one any more.
            _rightPressed = null;
            switch (e.type)
            {
                case EventType.Layout when Picks:
                    HandleUtility.AddDefaultControl(kDefaultId);
                    return false;
                case EventType.MouseDown when Picks && e.button == 0 && !e.alt:
                case EventType.KeyDown when e.keyCode == KeyCode.Escape:
                    e.Use();
                    return true;
                case EventType.ValidateCommand when e.commandName == "Paste":
                case EventType.ExecuteCommand when e.commandName == "Paste":
                    // Unity would put what it has copied into the scene.
                    e.Use();
                    return false;
                default:
                    return false;
            }
        }

        /// <summary>For each character with handles, where it started from.</summary>
        private void DrawStarts()
        {
            if (!PoseView.StartSkeleton)
            {
                _starts.Clear();
                return;
            }
            foreach (var actor in _stage.Actors)
                if (!actor.Data.hidden && (actor == _stage.Active || PoseView.Others) && FigureOf(actor) is PoseFigure figure && StartOf(actor, figure) is Vector3[] points) DrawStart(figure, points);
        }

        private void DrawStart(PoseFigure figure, Vector3[] points)
        {
            const float faint = 0.42f;
            float width = 2.4f * PoseView.LineWidth;
            Vector3 At(PoseNode node) => figure.ToWorld(points[Array.IndexOf(figure.Human, node)]);
            void Bone(Vector3 from, Vector3 to, float wide)
            {
                if (_camera.Sees(from) && _camera.Sees(to)) DrawLine(from, to, wide, kStart, faint);
            }
            for (int i = 0; i < points.Length; i++)
            {
                var node = figure.Human[i];
                bool finger = node.Kind == PoseKind.Finger;
                if (node.Kind == PoseKind.Eye || finger && !ShowsFingers(figure, node.Side)) continue;
                Vector3 at = figure.ToWorld(points[i]);
                if (node.Above != null) Bone(At(node.Above), at, finger ? width * 0.6f : width);
                // As the edited skeleton: the head goes on upwards, and a hand without fingers to its knuckles.
                if (node == figure.Head && node.Above != null) Bone(at, at + (at - At(node.Above)).normalized * (0.2f * figure.Rig.Scale * figure.Unit), width);
                else if (node.End && node.Limb < 2 && node.Next != null && !ShowsFingers(figure, node.Side)) Bone(at, At(node.Next), width);
            }
        }

        /// <summary>The joints of the starting pose; null only until a drag is over. Read again when another pose was loaded.</summary>
        private Vector3[] StartOf(PoseActor actor, PoseFigure figure)
        {
            if (!_starts.TryGetValue(actor.Rig, out var start)) start = null;
            var pose = actor.Data.start;
            if (start != null && IsSame(start.Of, pose) || GUIUtility.hotControl != 0) return start?.Points;
            if (start == null)
            {
                // Those of characters that have left go too.
                var gone = new List<PoseRig>();
                foreach (var rig in _starts.Keys)
                    if (!_figures.Exists(f => f.Rig == rig)) gone.Add(rig);
                foreach (var rig in gone) _starts.Remove(rig);
                _starts.Add(actor.Rig, start = new StartFigure { Points = new Vector3[figure.Human.Length] });
            }
            start.Of.CopyFrom(pose);
            var points = start.Points;
            PoseStage.InStart(actor, _ =>
            {
                for (int i = 0; i < points.Length; i++) points[i] = figure.Human[i].Link.Copy.position;
            });
            return points;
        }

        /// <summary>Whether the humanoid joints stand alike.</summary>
        private static bool IsSame(PoseData a, PoseData b)
        {
            if (!a.bodyPosition.Equals(b.bodyPosition) || !a.bodyRotation.Equals(b.bodyRotation)) return false;
            for (int m = 0; m < a.muscles.Length; m++)
                if (a.muscles[m] != b.muscles[m]) return false;
            return true;
        }
    }
}
