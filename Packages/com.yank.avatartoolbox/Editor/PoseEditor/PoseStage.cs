using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PoseEditor
{
    /// <summary>What a click does with the joints already selected.</summary>
    internal enum Picking { Only, Add, Toggle }

    /// <summary>
    /// The characters being posed and what they share: the selection, the one worked on, the preview and the frame around an
    /// edit (<see cref="Begin"/> … <see cref="Finish"/>), with one Undo step for all of them. The edits themselves are on
    /// <see cref="PoseActor"/>.
    /// </summary>
    internal sealed partial class PoseStage : IDisposable
    {
        /// <summary>In place of a link's index: nothing, and the point the eyes look at.</summary>
        public const int Nothing = -1, EyeTarget = -2;

        public readonly PoseStageDocument Doc;
        public readonly PosePreview Preview = new PosePreview();
        private readonly List<PoseActor> _actors = new List<PoseActor>();
        private readonly List<int> _selection = new List<int>();
        /// <summary>The same, to look one up: every joint asks in every event.</summary>
        private readonly HashSet<int> _selected = new HashSet<int>();
        /// <summary>The character the selection is of, and that the window was told of last. Undo makes another one of the document active without a word here.</summary>
        private PoseActor _of;
        /// <summary>The characters the edit under way changes, the one edited first (<see cref="Touch"/>).</summary>
        private readonly List<PoseActor> _touched = new List<PoseActor>();
        private string _act, _name;
        private int _part;
        private PoseActor _editing;
        private int _group;
        /// <summary>The mouse was down when the edit under way was last gone on with.</summary>
        private bool _held;
        /// <summary>The document's number for it.</summary>
        private int _drag;
        private bool _limits;
        private float _headFollows;
        /// <summary>How far heads follow may have changed, or poses came back from another time: those that go along with their eyes are looked after again.</summary>
        private bool _headsDue;
        /// <summary>Avatars are being moved in the scene: the characters remember the poses they had before.</summary>
        private bool _carried;

        /// <summary>Left and right move together.</summary>
        public bool Symmetry;

        /// <summary>So do the extra bones: two pigtails.</summary>
        public bool SymmetryExtras;

        /// <summary>Dragging the knee of a pinned foot takes the hips along: the character crouches. Off, the knee only turns, like an elbow.</summary>
        public bool HipsFollow = true;

        /// <summary>How far the collarbones go along with their hands: 0 not at all … 1.</summary>
        public float ShouldersFollow = 0f;

        /// <summary>How softly the extra bones bend when they are pulled: 0 … 1.</summary>
        public float Softness = 0.5f;

        /// <summary>How far around the strands beside a pulled one go along: 0 only that one moves … 1 all of them, the farther ones less.</summary>
        public float ChainsFollow = 0f;

        /// <summary>
        /// How far the neck and the head go along when the eyes look at something far aside, or are turned as a whole by hand: 0 not
        /// at all … 1. Back at 0 the heads are as they were posed.
        /// </summary>
        public float HeadFollows
        {
            get => _headFollows;
            set
            {
                if (_headFollows == value) return;
                _headFollows = value;
                _headsDue = true;
            }
        }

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
            doc.Settle();
            _applied = doc.applied;
            Match();
            _of = Active;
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

        /// <summary>The character with an id, or null. Asked for every joint in every event, so without a delegate made each time.</summary>
        public PoseActor Find(int id)
        {
            foreach (var actor in _actors)
                if (actor.Id == id) return actor;
            return null;
        }

        /// <summary>The character a transform in the scene belongs to, or null. Of an avatar inside another one's, its own.</summary>
        public PoseActor Owner(Transform transform)
        {
            PoseActor owner = null;
            if (transform == null) return null;
            foreach (var actor in _actors)
                if (actor.Rig.Animator != null && transform.IsChildOf(actor.Rig.Animator.transform)
                    && (owner == null || actor.Rig.Animator.transform.IsChildOf(owner.Rig.Animator.transform))) owner = actor;
            return owner;
        }

        /// <summary>False once an avatar is gone, until <see cref="Tick"/> has dropped it; and without any left.</summary>
        public bool IsValid => _actors.Count > 0 && _actors.TrueForAll(a => a.Rig.IsValid);

        /// <summary>Adds an avatar as it stands in the scene and works on it. Null, and <see cref="Error"/>, when it can't be posed or is here already.</summary>
        /// <param name="fits">The caller has asked <see cref="PoseRig.Problem"/> already.</param>
        public PoseActor Add(Animator animator, bool fits = false)
        {
            Error = fits ? null : PoseRig.Problem(animator);
            if (animator == null || Error != null || Doc.actors.Exists(d => d.animator == animator)) return null;
            Record("Add Character");
            // Of the one worked on so far. The new one is shown as soon as its pose is read.
            ClearSelection();
            int id = Doc.Add(animator).id;
            Sync();
            return Find(id);
        }

        /// <summary>Adds several avatars in one Undo step; the last one becomes the active one. Returns how many it added; <see cref="Error"/>: what was wrong with the first that can't be posed.</summary>
        public int Add(IEnumerable<Animator> animators, bool fit = false)
        {
            int added = 0;
            string error = null;
            foreach (var animator in animators)
                if (Add(animator, fit) != null) added++;
                else error = error ?? Error;
            Error = error;
            return added;
        }

        /// <summary>Takes a character off the stage; its avatar stands as in the scene again.</summary>
        public void Remove(PoseActor actor) => Remove(actor.Id);

        /// <summary>The same by its id, also for one whose avatar is gone. What hung on it stays where it is, and so do eyes that looked at it.</summary>
        public void Remove(int id)
        {
            Record("Remove Character");
            foreach (var data in Doc.actors)
            {
                for (int i = 0; i < data.pins.Length; i++)
                    if (data.pins[i].held && data.pins[i].actor == id) data.pins[i] = (Find(data.id)?.PinOf(i) ?? data.pins[i]).Free();
                if (data.eyeAim == EyeAim.Actor && data.eyeActor == id) data.eyeAim = EyeAim.Point;
            }
            Doc.actors.RemoveAll(d => d.id == id);
            Sync();
        }

        /// <summary>Hides the handles of all characters but one; when they are hidden already, shows them all.</summary>
        public void ShowOnly(PoseActor actor)
        {
            bool alone = !actor.Data.hidden && Doc.actors.TrueForAll(d => d.id == actor.Id || d.hidden);
            Record(alone ? "Show Characters" : "Show Only One Character");
            foreach (var data in Doc.actors) data.hidden = !alone && data.id != actor.Id;
            Repaint();
        }

        /// <summary>
        /// Once per editor update while Edit is on, for what changes without an edit: avatars deleted or moved in the scene, and
        /// cameras, objects and characters the eyes follow.
        /// </summary>
        public void Tick()
        {
            if (!IsHeld) _held = false;
            // The character stays in the document: undoing the deletion brings it back with its pose.
            foreach (var actor in _actors)
                if (!actor.Rig.IsValid)
                {
                    Sync();
                    break;
                }
            // Also for an avatar that no camera has drawn yet.
            Preview.HoldAnimators();
            if (_actors.Count == 0 || !Preview.IsActive || IsDragging || ShowsStart) return;
            TickKeys();

            _touched.Clear();
            foreach (var actor in _actors)
                if (actor.PinsMoved()) _touched.Add(actor);
            if (_touched.Count > 0)
            {
                // Worked out from the poses before the avatars were moved, each time: moved back, all is as it was.
                if (!_carried)
                {
                    End();
                    foreach (var actor in _actors) actor.Remember();
                    _carried = true;
                }
                TouchFollowers();
                foreach (var actor in _touched) actor.Recall();
                foreach (var actor in _touched) actor.Prepare(-1, 0);
                Solve();
                ShowTouched();
                return;
            }
            foreach (var actor in _actors)
                if (actor.EyesMoved() || _headsDue && actor.Data.LeadsHead) _touched.Add(actor);
            _headsDue = false;
            if (_touched.Count == 0) return;
            // What hangs on a head that turns is found to have moved the next time.
            SolveHeads(0, true);
            foreach (var actor in _touched) actor.SolveEyes();
            ShowTouched();
        }

        /// <summary>A handle of the stage or a slider is being dragged: the pose belongs to that edit.</summary>
        public bool IsDragging => _act != null && IsHeld && Lasts;

        /// <summary>The mouse is down on something: a handle in the Scene view, or a control of a window.</summary>
        private static bool IsHeld => GUIUtility.hotControl != 0 || MouseCaptureController.IsMouseCaptured();

        /// <summary>
        /// Whether the edit started last isn't over. Unity begins another Undo group at each key and shortcut, also in the middle of
        /// a drag: while the mouse is held all the same it is one edit, worked out from the pose it started on.
        /// </summary>
        private bool Lasts => _group == Undo.GetCurrentGroup() || _held && IsHeld;

        /// <summary>Works on another character. What was selected belonged to the last one.</summary>
        public void Activate(PoseActor actor) => Select(actor, Nothing);

        /// <summary>After the document changed (Undo, adding, removing): the characters it has now, in its poses.</summary>
        public void Sync()
        {
            // In the middle of a drag: one whose step is still there goes on. Undone, what comes next is a step of its own, from the
            // pose as it is now.
            string act = IsDragging && Doc.drag == _drag ? _act : null;
            Doc.Settle();
            FollowScene();
            var was = _of;
            bool changed = Match();
            _of = Active;
            if (was != Active || Primary == EyeTarget && !Active.Data.aimEyes) ClearSelection();
            Refresh();
            if (!changed) _act = act;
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
                if (data.animator != null) Preview.GiveBack(data.animator);
                var rig = PoseRig.Create(data.animator, out string error);
                Error = Error ?? error;
                if (rig == null) continue;
                var actor = new PoseActor(this, data.id, rig);
                _actors.Add(actor);
                if (!data.loaded) actor.Load(rig.CaptureScene(), null, null, 0, null);
                changed = true;
            }
            _actors.Sort((a, b) => Doc.actors.IndexOf(a.Data).CompareTo(Doc.actors.IndexOf(b.Data)));
            // One without an avatar can't be worked on; the window shows the one that is.
            if (_actors.Count > 0) Doc.active = Active.Id;
            return changed;
        }

        // ── Selection: joints of the active character ──

        /// <summary>Links' indices in the order they were picked, or <see cref="EyeTarget"/> alone.</summary>
        public IReadOnlyList<int> Selection => _selection;

        /// <summary>The one picked last, whose handles and sliders show: a link's index, <see cref="EyeTarget"/> or <see cref="Nothing"/>.</summary>
        public int Primary => _selection.Count > 0 ? _selection[_selection.Count - 1] : Nothing;

        public Link PrimaryLink => Primary >= 0 ? Active.Rig.Links[Primary] : null;

        public bool IsSelected(PoseActor actor, int index) => actor == Active && _selected.Contains(index);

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

        /// <summary>Selects all of the chain a joint is part of (a double click): the spine, an arm, a leg, a finger, a strand. The joint itself stays the primary one.</summary>
        public void SelectChain(PoseActor actor, int index)
        {
            if (index >= 0 && index < actor.Rig.Links.Count) Select(actor, actor.Rig.ChainOf(actor.Rig.Links[index]));
            else Select(actor, index);
        }

        public void ClearSelection() => Put(null, new List<int>());

        private void Put(PoseActor actor, List<int> next)
        {
            bool other = actor != null && actor != Active;
            if (!other && next.SequenceEqual(_selection)) return;
            if (other)
            {
                Doc.active = actor.Id;
                _of = actor;
            }
            _selection.Clear();
            _selection.AddRange(next);
            _selected.Clear();
            _selected.UnionWith(next);
            SceneView.RepaintAll();
            if (other) ActorsChanged?.Invoke();
            Selected?.Invoke();
        }

        /// <summary>Turns the selected joints. <paramref name="by"/>: since the drag began, in the active avatar's space.</summary>
        public void TurnSelected(Quaternion by) => Active?.Turn(_selection, by);

        // ── The frame around an edit ──

        /// <summary>Before any change of the document: an edit of its own, with one Undo step for the whole document.</summary>
        internal void Record(string name)
        {
            End();
            KeyDue();
            _carried = false;
            Undo.RegisterCompleteObjectUndo(Doc, name);
            _step = name;
            _stepGroup = Undo.GetCurrentGroup();
        }

        /// <summary>Whether this is still the edit that was started last: the same thing done to the same part, with the mouse down all the while.</summary>
        internal bool GoesOn(PoseActor actor, string act, int part)
        {
            if (_act != act || _part != part || _editing != actor || !Lasts) return false;
            _held = IsHeld;
            return true;
        }

        /// <summary>Whether the last edit was one of the character's mix, and nothing has ended it.</summary>
        internal bool IsMixing(PoseActor actor) => PoseActor.IsMix(_act) && _editing == actor && Lasts;

        /// <summary>Starts an edit and its Undo step.</summary>
        internal void Start(PoseActor actor, string act, int part, string name)
        {
            // The last edit first, for this one to begin on what is keyed.
            KeyDue();
            foreach (var each in _actors) each.Remember();
            // A group of its own, for Cancel to take back nothing else.
            Undo.IncrementCurrentGroup();
            Record(name);
            _act = act;
            _name = name;
            _part = part;
            _editing = actor;
            _group = Undo.GetCurrentGroup();
            _drag = ++Doc.drag;
            _held = IsHeld;
        }

        /// <summary>All that an edit of the character can change stands as it did at the start.</summary>
        internal void FromStart(PoseActor actor)
        {
            Touch(actor);
            foreach (var each in _touched) each.Recall();
        }

        /// <summary>The next change is a new edit, whatever it is. The Scene handles call it when the mouse is let go.</summary>
        public void End() => _act = null;

        /// <summary>
        /// Takes back the edit under way (Esc while dragging), as if it had never begun: the poses, the pins, the eyes' target
        /// and whether anything is unsaved, with no Undo step left. Does nothing without one.
        /// </summary>
        public void Cancel()
        {
            if (_act == null) return;
            End();
            _due.Clear();
            // Not only the current group: a key pressed starts another one. The last step has another name when something else
            // was changed since; that isn't ours to take back, so then the step stays, without effect.
            if (Undo.GetCurrentGroupName() == _name) Undo.RevertAllDownToGroup(_group);
            foreach (var actor in _actors) actor.TakeBack();
            Sync();
        }

        /// <summary>What follows from an edit of a character, then all of it is shown. The arguments are those of <see cref="PoseActor.Prepare"/>.</summary>
        internal void Finish(PoseActor actor, int side, int moved)
        {
            foreach (var each in _touched)
                if (each == actor) each.Prepare(Symmetry ? side : -1, moved);
                else each.Prepare(-1, 0);
            Solve();
            actor.Edited(PoseActor.IsMix(_act));
            Due();
            ShowTouched();
        }

        /// <summary>The heads, pins and eyes of all characters touched. Each pin sees to it that what it hangs on is solved before it; eyes move nothing, so they come last.</summary>
        private void Solve()
        {
            SolveHeads(0);
            foreach (var actor in _touched) actor.SolvePins();
            foreach (var actor in _touched)
            {
                actor.SolveEyes();
                actor.Data.edited = true;
            }
        }

        /// <summary>
        /// The heads that go along with their eyes, of the characters touched from one on. Those who look at each other need a few rounds:
        /// each head that turns takes its eyes elsewhere. <paramref name="alone"/>: not for an edit. Then those straight from a clip that
        /// is animated stay: it has them as they were keyed, and going along again they would go farther each time they are shown.
        /// </summary>
        private void SolveHeads(int from, bool alone = false)
        {
            bool each = false;
            for (int i = from; _headFollows > 0f && i < _touched.Count; i++) each |= _touched[i].Data.aimEyes && _touched[i].Data.eyeAim == EyeAim.Actor;
            for (int round = 0; round < (each ? 4 : 1); round++)
                for (int i = from; i < _touched.Count; i++)
                    if (!alone || !_touched[i].IsFollowing || _touched[i].Pose.IsLed) _touched[i].SolveHead();
        }

        /// <summary>Lists the characters an edit of one changes, itself first: those with a hand or foot on it, or their eyes, and those that hang on them.</summary>
        private void Touch(PoseActor actor)
        {
            _touched.Clear();
            _touched.Add(actor);
            TouchFollowers();
        }

        private void TouchFollowers()
        {
            for (int i = 0; i < _touched.Count; i++)
                foreach (var other in _actors)
                    if (!_touched.Contains(other) && other.DependsOn(_touched[i])) _touched.Add(other);
        }

        // ── Showing ──

        /// <summary>The document's poses on the copies, the avatars and the window: after Undo, loading, starting.</summary>
        public void Refresh()
        {
            End();
            _carried = false;
            _headsDue |= _headFollows > 0f || _actors.Exists(a => a.Pose.IsLed);
            foreach (var actor in _actors) Restore(actor);
            Repaint();
        }

        /// <summary>The same for one character, and what hangs on it. An edit under way goes on: a frame that is dragged is loaded again and again.</summary>
        internal void Refresh(PoseActor actor)
        {
            _carried = false;
            _headsDue |= _headFollows > 0f || actor.Pose.IsLed;
            Restore(actor);
            ShowWithFollowers(actor);
        }

        private void Restore(PoseActor actor)
        {
            actor.Rig.Set(actor.Pose);
            Preview.ShowShapes(actor.Rig, actor.Data.kept);
            Preview.Show(actor.Rig, actor.Pose);
        }

        /// <summary>Puts a character's pose on its avatar, and tells the window.</summary>
        internal void Show(PoseActor actor)
        {
            Preview.Show(actor.Rig, actor.Pose);
            Repaint();
        }

        /// <summary>The same, after those that hang on the character or look at it have gone along with its new pose.</summary>
        internal void ShowWithFollowers(PoseActor actor)
        {
            Touch(actor);
            SolveFollowers(1);
            for (int i = 1; i < _touched.Count; i++) _touched[i].Data.edited = true;
            ShowTouched();
        }

        /// <summary>The characters touched from one on go along with those before.</summary>
        private void SolveFollowers(int from)
        {
            for (int i = from; i < _touched.Count; i++) _touched[i].PrepareToFollow();
            SolveHeads(from);
            for (int i = from; i < _touched.Count; i++) _touched[i].SolvePins();
            for (int i = from; i < _touched.Count; i++) _touched[i].SolveEyes();
        }

        private void ShowTouched()
        {
            foreach (var actor in _touched) Preview.Show(actor.Rig, actor.Pose);
            Repaint();
        }

        internal void Repaint()
        {
            // Something was changed all the same: the edited poses are what it changed.
            ShowPose();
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
