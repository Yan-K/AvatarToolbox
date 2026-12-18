using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>How one transform in the scene stood before and after a pose was put on its avatar.</summary>
    internal struct SceneMove
    {
        public Transform At;
        public Vector3 Position, ToPosition;
        public Quaternion Rotation, ToRotation;
    }

    /// <summary>One time that poses were put on avatars (<see cref="PoseStage.ApplyToScene"/>).</summary>
    internal sealed class SceneStep
    {
        public int Number;
        public List<SceneMove> Moves;
    }

    /// <summary>Putting poses on the avatars in the scene for good. All else here only shows them.</summary>
    internal sealed partial class PoseStage
    {
        private const string kApply = "Apply Pose to Scene";
        /// <summary><see cref="PoseStageDocument.applied"/> as it was the last time; another number: Undo or Redo went over it.</summary>
        private int _applied;

        /// <summary>
        /// Poses the avatars of some characters in the scene as they show here, in one Undo step: the bones of the body and the
        /// extra bones the pose turns. Expressions aren't part of it. This changes the user's scene: only for a click that asks for
        /// it. False when all of it stands so already; then there is no Undo step either.
        /// </summary>
        public bool ApplyToScene(params PoseActor[] actors)
        {
            End();
            var posed = new List<PoseActor>();
            var moves = new List<SceneMove>();
            foreach (var actor in actors)
            {
                if (actor == null || Find(actor.Id) != actor || !actor.Rig.IsValid || posed.Contains(actor)) continue;
                posed.Add(actor);
                actor.Rig.Set(actor.Pose);
                foreach (var link in actor.Rig.Posed) Want(moves, link);
                foreach (var extra in actor.Pose.extras)
                    if (actor.Rig.Find(extra.path) is Link link && !actor.Rig.Posed.Contains(link)) Want(moves, link);
            }
            if (posed.Count == 0) return false;

            // Before anything else the avatars have to stand as in the scene: what the preview moved would be remembered by Undo
            // as how they were, and put back over the new pose once the preview stops.
            bool shown = Preview.IsActive;
            Preview.Stop();
            PosePreview.StopOthers();
            for (int i = moves.Count - 1; i >= 0; i--)
            {
                var move = moves[i];
                move.Position = move.At.localPosition;
                move.Rotation = move.At.localRotation;
                if (Stands(move.At, move.ToPosition, move.ToRotation)) moves.RemoveAt(i);
                else moves[i] = move;
            }
            if (moves.Count > 0)
            {
                Undo.IncrementCurrentGroup();
                Record(kApply);
                Undo.RecordObjects(moves.ConvertAll(m => (Object)m.At).ToArray(), kApply);
                Doc.applied = ++_applied;
                foreach (var move in moves)
                {
                    move.At.localPosition = move.ToPosition;
                    move.At.localRotation = move.ToRotation;
                    if (PrefabUtility.IsPartOfPrefabInstance(move.At)) PrefabUtility.RecordPrefabInstancePropertyModifications(move.At);
                }
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                Doc.Steps.RemoveAll(s => s.Number >= _applied);
                Doc.Steps.Add(new SceneStep { Number = _applied, Moves = moves });
                // That is how they stand in the scene from now on.
                foreach (var actor in posed) actor.Rig.CaptureScene();
            }
            if (shown) Preview.Start();
            Refresh();
            return moves.Count > 0;
        }

        private static void Want(List<SceneMove> moves, Link link)
        {
            if (link.Source != null) moves.Add(new SceneMove { At = link.Source, ToPosition = link.Copy.localPosition, ToRotation = link.Copy.localRotation });
        }

        /// <summary>Whether a transform stands like that but for rounding: then it gets no change of its own.</summary>
        private static bool Stands(Transform at, Vector3 position, Quaternion rotation)
        {
            var turned = at.localRotation;
            float sign = Quaternion.Dot(turned, rotation) < 0f ? -1f : 1f, off = 0f;
            for (int i = 0; i < 4; i++) off += (turned[i] - rotation[i] * sign) * (turned[i] - rotation[i] * sign);
            return off <= 1e-11f && (at.localPosition - position).sqrMagnitude <= 1e-10f * Mathf.Max(position.sqrMagnitude, 1e-6f);
        }

        /// <summary>
        /// Undo or Redo went over a time that poses were put on the avatars, with the preview running. The preview took the avatars
        /// as they stood when it began, and would put that back when it stops: so it stops now, then they are put as Undo wants them,
        /// and it begins anew.
        /// </summary>
        private void FollowScene()
        {
            int from = _applied, to = Doc.applied;
            if (from == to) return;
            _applied = to;
            bool shown = Preview.IsActive;
            var moves = new List<SceneMove>();
            if (shown && !Remembered(from, to, moves)) FindUndone(moves);
            Preview.Stop();
            foreach (var move in moves)
            {
                if (move.At == null) continue;
                if (!move.At.localPosition.Equals(move.ToPosition)) move.At.localPosition = move.ToPosition;
                if (!move.At.localRotation.Equals(move.ToRotation)) move.At.localRotation = move.ToRotation;
            }
            foreach (var actor in _actors)
                if (actor.Rig.IsValid) actor.Rig.CaptureScene();
            if (shown) Preview.Start();
        }

        /// <summary>Where the steps from one number to another lead, as far as this session made them all.</summary>
        private bool Remembered(int from, int to, List<SceneMove> moves)
        {
            int way = to > from ? 1 : -1;
            for (int number = way > 0 ? from + 1 : from; number != (way > 0 ? to + 1 : to); number += way)
            {
                var step = Doc.Steps.Find(s => s.Number == number);
                if (step == null) return false;
                foreach (var move in step.Moves)
                    moves.Add(way > 0 ? move : new SceneMove { At = move.At, ToPosition = move.Position, ToRotation = move.Rotation });
            }
            return true;
        }

        /// <summary>After a script reload: what doesn't stand as it was shown last, Undo has just moved.</summary>
        private void FindUndone(List<SceneMove> moves)
        {
            moves.Clear();
            foreach (var actor in _actors)
            {
                if (!actor.Rig.IsValid) continue;
                foreach (var link in actor.Rig.Links)
                {
                    var at = link.Source;
                    if (at == null || at == actor.Rig.Animator.transform || Stands(at, link.Copy.localPosition, link.Copy.localRotation)) continue;
                    moves.Add(new SceneMove { At = at, ToPosition = at.localPosition, ToRotation = at.localRotation });
                }
            }
        }
    }
}
