using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Following Unity's Animation window and Timeline, and writing keys there. While one of them is at a clip for a character
    /// (<see cref="PoseActor.Target"/>), the character has the clip's pose at that frame. What is edited stays until it is keyed or
    /// the time is moved. Without a target nothing here does anything.
    /// </summary>
    internal sealed partial class PoseStage
    {
        private const string kKeyStep = "Key Pose", kFrameStep = "Pose Frame";
        /// <summary>Seconds without a change after which an edit that no mouse button holds is over, such as one by the mouse wheel.</summary>
        private const double kPause = 0.3;

        /// <summary>The characters that edits have changed and that weren't looked after since.</summary>
        private readonly List<int> _due = new List<int>();
        private double _dueAt;
        /// <summary>The Undo step made last here.</summary>
        private string _step;
        private int _stepGroup;
        private readonly List<PoseActor> _moving = new List<PoseActor>();
        private bool _follows, _autoKey;

        /// <summary>What an edit has changed is keyed as soon as it is over. What was changed before stays as it is when this is switched on.</summary>
        public bool AutoKey
        {
            get => _autoKey;
            set
            {
                if (_autoKey == value) return;
                // By how it was during the edit.
                KeyDue();
                _autoKey = value;
            }
        }

        /// <summary>
        /// Where the keys of a document's characters go. To be asked before other previews are ended: that also ends what tells the
        /// Timeline and the Animation window apart.
        /// </summary>
        public static Dictionary<int, KeyTarget> TargetsOf(PoseStageDocument doc)
        {
            var targets = new Dictionary<int, KeyTarget>();
            foreach (var data in doc.actors) targets[data.id] = AnimationLink.Find(data.animator);
            return targets;
        }

        /// <summary>From now on the characters follow the clips they have, and first those in <paramref name="targets"/>. Not for a stage that is only there to save with: it would save other poses.</summary>
        public void Follow(Dictionary<int, KeyTarget> targets)
        {
            _follows = true;
            foreach (var actor in _actors) actor.Target = targets.TryGetValue(actor.Id, out var target) ? target : null;
            FollowMoved();
        }

        /// <summary>Moves the time of the window that is at a character's clip, and goes along.</summary>
        public void GoTo(PoseActor actor, int frame)
        {
            actor.Target?.SetFrame(frame);
            if (!IsDragging) TickKeys();
        }

        /// <summary>After an Undo or a Redo: <see cref="Sync"/>, and the characters go by their clips again, which may have lost keys or got them back. A pose that isn't keyed is as the document says.</summary>
        public void Undone()
        {
            _due.Clear();
            if (_actors.Exists(a => a.Target != null)) PoseClip.Forget();
            Sync();
            if (!_follows) return;
            FindTargets();
            foreach (var actor in _actors) actor.Reconsider();
            if (Preview.IsActive && !IsDragging) FollowMoved();
        }

        // ── Following ──

        private void FindTargets()
        {
            foreach (var actor in _actors) actor.Target = AnimationLink.Find(actor.Rig.Animator);
        }

        /// <summary>Once per editor update, while no handle is dragged and the poses show.</summary>
        private void TickKeys()
        {
            if (!_follows) return;
            bool over = _act == null || !Lasts || EditorApplication.timeSinceStartup - _dueAt > kPause;
            if (_due.Count > 0)
            {
                // Its keys go where it was made: before the time is another one.
                if (!over && !IsMoving()) return;
                KeyDue();
            }
            FindTargets();
            // What is done next is done to a frame, so it doesn't go on with this.
            if (over && _act != null && _actors.Exists(a => a.Target != null)) End();
            FollowMoved();
        }

        private bool IsMoving()
        {
            foreach (var actor in _actors)
            {
                var next = AnimationLink.Find(actor.Rig.Animator);
                if (next == null ? actor.Target != null : !next.Same(actor.Target) || next.Frame != actor.Target.Frame) return true;
            }
            return false;
        }

        /// <summary>Shows the clips' poses of the characters whose time was moved or whose clip was changed.</summary>
        private void FollowMoved()
        {
            _moving.Clear();
            bool given = false;
            foreach (var actor in _actors)
            {
                if (!actor.Moves()) continue;
                _moving.Add(actor);
                given |= actor.Data.edited;
            }
            if (_moving.Count == 0) return;
            if (given)
            {
                // What isn't keyed goes, but Undo has it: on the frame the time is at then.
                Undo.IncrementCurrentGroup();
                Record(kFrameStep);
            }
            else End();
            _carried = false;
            for (int i = _moving.Count - 1; i >= 0; i--)
            {
                var actor = _moving[i];
                if (actor.Follow()) continue;
                Restore(actor);
                _moving.RemoveAt(i);
            }
            if (given) Undo.IncrementCurrentGroup();

            _touched.Clear();
            _touched.AddRange(_moving);
            TouchFollowers();
            // Those that have a clip of their own are as it says. Only what they hold on to has gone somewhere else.
            int from = _moving.Count;
            for (int i = from; i < _touched.Count; i++)
            {
                var actor = _touched[i];
                if (!actor.IsFollowing) continue;
                _touched[i] = _touched[from];
                _touched[from++] = actor;
            }
            for (int i = 0; i < from; i++) _touched[i].HoldAll();
            // The others go along. That is no change of the user's.
            SolveFollowers(from);
            _headsDue |= _headFollows > 0f;
            foreach (var actor in _moving) Restore(actor);
            ShowTouched();
        }

        // ── Keying ──

        /// <summary>The user has changed the poses of the characters touched: they are to be keyed when that is over. Not for what changes without them, such as eyes that follow a camera or an avatar that is moved.</summary>
        internal void Due()
        {
            foreach (var actor in _touched) Due(actor);
        }

        internal void Due(PoseActor actor)
        {
            if (!_follows) return;
            if (!_due.Contains(actor.Id)) _due.Add(actor.Id);
            _dueAt = EditorApplication.timeSinceStartup;
        }

        /// <summary>With <see cref="AutoKey"/> writes what the last edit has changed, into the same Undo step. Of every character that has a clip that can be written.</summary>
        internal void KeyDue()
        {
            if (_due.Count == 0) return;
            var due = new List<PoseActor>();
            foreach (int id in _due)
                if (_autoKey && Find(id) is PoseActor actor && CanKey(actor)) due.Add(actor);
            _due.Clear();
            if (due.Count == 0) return;
            End();
            // Something else was changed since: then that step isn't for this to be put in.
            bool same = Undo.GetCurrentGroupName() == _step;
            string name = same ? _step : kKeyStep;
            int group = _stepGroup;
            if (!same)
            {
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
                Undo.RegisterCompleteObjectUndo(Doc, name);
            }
            Key(due, false, name, group);
        }

        /// <summary>Whether <see cref="KeyPose"/> has somewhere to write to.</summary>
        public bool CanKey(PoseActor actor) => actor != null && actor.Rig.IsValid && actor.Data.loaded && actor.Target != null && actor.Target.CanKey;

        /// <summary>Writes the whole pose of the character worked on. And of the others that have something that isn't keyed: with poses made together, keying one of them would leave the rest behind.</summary>
        public void KeyPose()
        {
            if (IsDragging) return;
            // The time may have been moved while the loaded poses showed.
            ShowPose();
            KeyDue();
            TickKeys();
            var actors = _actors.FindAll(a => CanKey(a) && (a == Active || a.Data.edited));
            if (actors.Count == 0) return;
            Undo.IncrementCurrentGroup();
            Record(kKeyStep);
            Key(actors, true, kKeyStep, _stepGroup);
        }

        private void Key(List<PoseActor> actors, bool whole, string name, int group)
        {
            foreach (var actor in actors) actor.Key(whole);
            // The clips and the poses are one step, and the next one isn't part of it.
            Undo.SetCurrentGroupName(name);
            Undo.CollapseUndoOperations(group);
            Undo.IncrementCurrentGroup();
            Repaint();
        }
    }
}
