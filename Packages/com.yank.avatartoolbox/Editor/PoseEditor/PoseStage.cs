using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>What a click does with the joints already selected.</summary>
    internal enum Picking { Only, Add, Toggle }

    /// <summary>
    /// The characters being posed and what they share: the selection, the one worked on, the preview and the frame around an
    /// edit (<see cref="Begin"/> … <see cref="Finish"/>), with one Undo step for all of them. The edits themselves are on
    /// <see cref="PoseActor"/>.
    /// </summary>
    internal sealed class PoseStage : IDisposable
    {
        /// <summary>In place of a link's index: nothing, and the point the eyes look at.</summary>
        public const int Nothing = -1, EyeTarget = -2;

        public readonly PoseStageDocument Doc;
        public readonly PosePreview Preview = new PosePreview();
        private readonly List<PoseActor> _actors = new List<PoseActor>();
        private readonly List<int> _selection = new List<int>();
        private string _edit;
        private PoseActor _editing;
        private int _group;
        private bool _limits;

        /// <summary>Left and right move together.</summary>
        public bool Symmetry;

        /// <summary>Keeps what is edited within the avatars' muscle limits.</summary>
        public bool Limits
        {
            get => _limits;
            set
            {
                _limits = value;
                foreach (var actor in _actors) actor.Solver.Limits = value;
            }
        }

        /// <summary>A pose changed, or what belongs to it (pins, clip, the eyes' target).</summary>
        public event Action Changed;
        /// <summary>Other joints are selected.</summary>
        public event Action Selected;
        /// <summary>Characters came or went, or another one is worked on.</summary>
        public event Action ActorsChanged;

        /// <summary>Why a character of the document has no actor, or null.</summary>
        public string Error { get; private set; }

        /// <summary>Takes up the document's characters. Nothing may be driving their avatars: a new one's pose is read from the scene.</summary>
        public PoseStage(PoseStageDocument doc)
        {
            Doc = doc;
            Match();
        }

        public void Dispose()
        {
            Preview.Stop();
            foreach (var actor in _actors) actor.Dispose();
            _actors.Clear();
        }

        // ── The characters ──

        public IReadOnlyList<PoseActor> Actors => _actors;

        /// <summary>The character worked on: the one with all its handles, that the window shows.</summary>
        public PoseActor Active => Find(Doc.active) ?? (_actors.Count > 0 ? _actors[0] : null);

        public PoseActor Find(int id) => _actors.Find(a => a.Id == id);

        /// <summary>The character a transform in the scene belongs to, or null.</summary>
        public PoseActor Owner(Transform transform)
        {
            if (transform == null) return null;
            return _actors.Find(a => a.Rig.Animator != null && transform.IsChildOf(a.Rig.Animator.transform));
        }

        /// <summary>False once an avatar is gone.</summary>
        public bool IsValid => _actors.Count > 0 && _actors.TrueForAll(a => a.Rig.IsValid);

        /// <summary>Adds an avatar as it stands in the scene and works on it. Null, and <see cref="Error"/>, when it can't be posed or is here already.</summary>
        public PoseActor Add(Animator animator)
        {
            Error = PoseRig.Problem(animator);
            if (animator == null || Error != null || Doc.actors.Exists(d => d.animator == animator)) return null;
            Record("Add Character");
            int id = Doc.Add(animator).id;
            Sync();
            return Find(id);
        }

        /// <summary>Takes a character off the stage; its avatar stands as in the scene again.</summary>
        public void Remove(PoseActor actor)
        {
            Record("Remove Character");
            Doc.actors.RemoveAll(d => d.id == actor.Id);
            Sync();
        }

        /// <summary>
        /// Once per editor update while Edit is on: for what changes without an edit (an avatar moved in the scene, a camera the
        /// eyes follow). So far nothing does.
        /// </summary>
        public void Tick() { }

        /// <summary>Works on another character. What was selected belonged to the last one.</summary>
        public void Activate(PoseActor actor) => Select(actor, Nothing);

        /// <summary>After the document changed (Undo, adding, removing): the characters it has now, in its poses.</summary>
        public void Sync()
        {
            var was = Active;
            bool changed = Match();
            if (was != Active) ClearSelection();
            Refresh();
            if (changed || was != Active) ActorsChanged?.Invoke();
        }

        /// <summary>Makes an actor for every character of the document that has none, and drops those that left it. Returns whether any came or went.</summary>
        private bool Match()
        {
            bool changed = false;
            Error = null;
            for (int i = _actors.Count - 1; i >= 0; i--)
            {
                var actor = _actors[i];
                var data = actor.Data;
                if (data != null && data.animator == actor.Rig.Animator && actor.Rig.IsValid) continue;
                Preview.Drop(actor.Rig);
                actor.Dispose();
                _actors.RemoveAt(i);
                changed = true;
            }
            foreach (var data in Doc.actors)
            {
                if (Find(data.id) != null) continue;
                var rig = PoseRig.Create(data.animator, out string error);
                Error = Error ?? error;
                if (rig == null) continue;
                var actor = new PoseActor(this, data.id, rig);
                _actors.Add(actor);
                if (!data.loaded) actor.Load(rig.CaptureScene(), null, null, 0, null);
                changed = true;
            }
            _actors.Sort((a, b) => Doc.actors.IndexOf(a.Data).CompareTo(Doc.actors.IndexOf(b.Data)));
            return changed;
        }

        // ── Selection: joints of the active character ──

        /// <summary>Links' indices in the order they were picked, or <see cref="EyeTarget"/> alone.</summary>
        public IReadOnlyList<int> Selection => _selection;

        /// <summary>The one picked last, whose handles and sliders show: a link's index, <see cref="EyeTarget"/> or <see cref="Nothing"/>.</summary>
        public int Primary => _selection.Count > 0 ? _selection[_selection.Count - 1] : Nothing;

        public Link PrimaryLink => Primary >= 0 ? Active.Rig.Links[Primary] : null;

        public bool IsSelected(PoseActor actor, int index) => actor == Active && _selection.Contains(index);

        /// <summary>Selects a joint (a link's index or <see cref="EyeTarget"/>), and makes its character the active one.</summary>
        public void Select(PoseActor actor, int index, Picking how = Picking.Only)
        {
            if (actor == null || index >= actor.Rig.Links.Count || index == EyeTarget && !actor.Data.aimEyes) index = Nothing;
            var next = new List<int>();
            // The eyes' target, nothing, and a joint of another character stand alone.
            if (how != Picking.Only && index >= 0 && actor == Active && Primary >= 0) next.AddRange(_selection);
            bool had = next.Remove(index);
            if (index != Nothing && !(had && how == Picking.Toggle)) next.Add(index);
            Put(actor, next);
        }

        public void Select(PoseActor actor, HumanBodyBones bone, Picking how = Picking.Only) => Select(actor, actor.Rig.LinkOf(bone)?.Index ?? Nothing, how);

        /// <summary>Selects several joints at once; the last one becomes the primary.</summary>
        public void Select(PoseActor actor, IEnumerable<int> links, bool add = false)
        {
            var next = new List<int>();
            if (add && actor == Active && Primary >= 0) next.AddRange(_selection);
            foreach (int index in links)
            {
                if (index < 0 || index >= actor.Rig.Links.Count) continue;
                next.Remove(index);
                next.Add(index);
            }
            Put(actor, next);
        }

        /// <summary>Selects all of the chain a joint is part of (a double click).</summary>
        public void SelectChain(PoseActor actor, int index) => Select(actor, index);

        public void ClearSelection() => Put(null, new List<int>());

        private void Put(PoseActor actor, List<int> next)
        {
            bool other = actor != null && actor != Active;
            if (!other && next.SequenceEqual(_selection)) return;
            if (other) Doc.active = actor.Id;
            _selection.Clear();
            _selection.AddRange(next);
            SceneView.RepaintAll();
            if (other) ActorsChanged?.Invoke();
            Selected?.Invoke();
        }

        /// <summary>Turns the selected joints. <paramref name="by"/>: since the drag began, in the active avatar's space.</summary>
        public void TurnSelected(Quaternion by) => Active?.Turn(_selection, by);

        // ── The frame around an edit ──

        /// <summary>One Undo step covers the whole document.</summary>
        internal void Record(string name) => Undo.RegisterCompleteObjectUndo(Doc, name);

        /// <summary>
        /// Starts an edit, or goes on with it: the same <paramref name="key"/> while the mouse stays down is one edit and one
        /// Undo step. All it can change stands as it did at the start.
        /// </summary>
        internal void Begin(PoseActor actor, string key, string name)
        {
            if (_edit != key || _editing != actor || _group != Undo.GetCurrentGroup())
            {
                _edit = key;
                _editing = actor;
                foreach (var each in _actors) each.Remember();
                Record(name);
                _group = Undo.GetCurrentGroup();
            }
            foreach (var each in Touched(actor)) each.Recall();
        }

        /// <summary>The next change is a new edit, whatever its key. The Scene handles call it when the mouse is let go.</summary>
        public void End() => _edit = null;

        /// <summary>What follows from an edit of a character, then all of it is shown. The arguments are those of <see cref="PoseActor.Resolve"/>.</summary>
        internal void Finish(PoseActor actor, int side, int moved)
        {
            foreach (var each in Touched(actor))
                if (each == actor) each.Resolve(Symmetry ? side : -1, moved);
                else each.Resolve(-1, -1);
            Show(actor);
        }

        /// <summary>The characters an edit of one changes, itself first. So far nothing ties one to another.</summary>
        private IEnumerable<PoseActor> Touched(PoseActor actor)
        {
            yield return actor;
        }

        // ── Showing ──

        /// <summary>The document's poses on the copies, the avatars and the window: after Undo, loading, starting.</summary>
        public void Refresh()
        {
            End();
            foreach (var actor in _actors) Restore(actor);
            Repaint();
        }

        /// <summary>The same for one character.</summary>
        internal void Refresh(PoseActor actor)
        {
            End();
            Restore(actor);
            Repaint();
        }

        private void Restore(PoseActor actor)
        {
            actor.Rig.Set(actor.Pose);
            Preview.ShowShapes(actor.Rig, actor.Data.kept);
            Preview.Show(actor.Rig, actor.Pose);
        }

        /// <summary>Puts a character's pose, and those it changed with it, on the avatars, and tells the window.</summary>
        internal void Show(PoseActor actor)
        {
            foreach (var each in Touched(actor)) Preview.Show(each.Rig, each.Pose);
            Repaint();
        }

        private void Repaint()
        {
            // The meshes are skinned once a frame, and the editor has no frames of its own.
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
            Changed?.Invoke();
        }

        /// <summary>Runs something with all avatars standing as in the scene.</summary>
        internal T Unposed<T>(Func<T> read)
        {
            bool shown = Preview.IsActive;
            Preview.Stop();
            var result = read();
            if (shown && Preview.Start())
                foreach (var actor in _actors) Restore(actor);
            return result;
        }
    }
}
