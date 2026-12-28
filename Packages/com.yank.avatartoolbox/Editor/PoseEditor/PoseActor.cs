using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The ways an elbow or knee is turned to at once (<see cref="PoseActor.PointTo"/>).</summary>
    internal enum PointWay { Start, Toes, Down, Back }

    /// <summary>A bone a hand or foot can be pinned to, and how far from it the hand or foot is (<see cref="PoseActor.PlacesFor"/>).</summary>
    internal struct PinPlace
    {
        public PoseActor Actor;
        public Link Link;
        /// <summary>Metres in the scene, to the line of the bone.</summary>
        public float Distance;
    }

    /// <summary>Which way an elbow or knee points, in the avatar's space; also known for a straight limb.</summary>
    internal struct LimbPointer
    {
        /// <summary>The elbow or knee.</summary>
        public Vector3 Joint;
        /// <summary>From the shoulder or hip to the hand or foot, length 1: the axis <see cref="Angle"/> turns around.</summary>
        public Vector3 Axis;
        /// <summary>Across the axis, the side the joint sticks out to, length 1.</summary>
        public Vector3 Out;
        /// <summary>Degrees; what <see cref="PoseActor.SetPointing"/> takes.</summary>
        public float Angle;
        /// <summary>Upper and lower bone together, metres in the avatar's space.</summary>
        public float Length;
    }

    /// <summary>
    /// One character on the stage: its rig, its solver and every edit the Scene handles and the window make on it. An edit is
    /// always worked out from the pose it started on (<see cref="PoseStage.FromStart"/>), so dragging back undoes it exactly. All
    /// points and turns are in the avatar's space; <see cref="ToWorld(Vector3)"/> and <see cref="ToAvatar(Vector3)"/> change over.
    /// </summary>
    internal sealed partial class PoseActor : IDisposable
    {
        public readonly PoseStage Stage;
        public readonly int Id;
        public readonly PoseRig Rig;
        public readonly PoseSolver Solver;
        private readonly PoseData _from = new PoseData();
        private readonly Pin[] _pinsFrom = new Pin[4];
        private (bool aims, EyeAim aim, Vector3 target, Transform item, int actor, bool gazed, bool edited, bool reset, bool lost) _restFrom;
        private readonly PoseMix _mixFrom = new PoseMix();
        /// <summary>Where the collarbones leaned when the edit started (<see cref="PoseSolver.Lean"/>).</summary>
        private readonly Quaternion[] _lean = new Quaternion[2];
        private const int kLimbs = 15;
        /// <summary>Limbs as bits: edited by themselves, so that their pins go with them; and done with in this round.</summary>
        private int _moved, _solved = kLimbs;
        private readonly List<int> _picked = new List<int>(), _turned = new List<int>();
        private int _turns;

        public PoseActor(PoseStage stage, int id, PoseRig rig)
        {
            Stage = stage;
            Id = id;
            Rig = rig;
            Solver = new PoseSolver(rig) { From = _from, Limits = stage.Limits };
        }

        public void Dispose() => Rig.Dispose();

        /// <summary>Its part of the document. Looked up every time: Undo puts new objects in its place.</summary>
        public PoseActorData Data => Stage.Doc.Find(Id);
        public PoseData Pose => Data.pose;
        public Color Color => PoseView.ActorColor(Id);

        // ── The avatar's space and the scene's ──

        private Transform Root => Rig.Animator.transform;
        public Vector3 ToWorld(Vector3 point) => Root.TransformPoint(point);
        public Vector3 ToAvatar(Vector3 point) => Root.InverseTransformPoint(point);
        public Quaternion ToWorld(Quaternion rotation) => Root.rotation * rotation;
        public Quaternion ToAvatar(Quaternion rotation) => Quaternion.Inverse(Root.rotation) * rotation;

        // ── Its part in an edit ──

        /// <summary>Remembers the pose an edit starts on.</summary>
        internal void Remember()
        {
            var data = Data;
            if (!data.edited) data.saved.CopyFrom(data.pose);
            _from.CopyFrom(data.pose);
            Array.Copy(data.pins, _pinsFrom, 4);
            _restFrom = (data.aimEyes, data.eyeAim, data.eyeTarget, data.eyeObject, data.eyeActor, data.gazed, data.edited, data.reset, data.lost.on);
            if (data.mix.on) _mixFrom.CopyFrom(data.mix);
            else _mixFrom.on = false;
        }

        /// <summary>All that an edit can change is in the document again as it was when the edit started.</summary>
        internal void TakeBack()
        {
            var data = Data;
            if (data == null) return;
            data.pose.CopyFrom(_from);
            Array.Copy(_pinsFrom, data.pins, 4);
            (data.aimEyes, data.eyeAim, data.eyeTarget, data.eyeObject, data.eyeActor, data.gazed, data.edited, data.reset, data.lost.on) = _restFrom;
            if (_mixFrom.on) data.mix.CopyFrom(_mixFrom);
            else data.mix.End();
        }

        /// <summary>Back to the pose the edit started on.</summary>
        internal void Recall()
        {
            Pose.CopyFrom(_from);
            Array.Copy(_pinsFrom, Data.pins, 4);
            Rig.Set(Pose);
            MeasureLean();
        }

        private void MeasureLean()
        {
            if (Stage.ShouldersFollow <= 0f) return;
            for (int side = 0; side < 2; side++)
            {
                var hand = Rig[Humanoid.Limbs[side].End];
                var pin = Data.pins[side];
                if (hand != null) _lean[side] = Solver.Lean(side, pin.on ? pin.position : hand.position, Stage.ShouldersFollow);
            }
        }

        /// <summary>Starts an edit or goes on with it. <paramref name="part"/>: what <paramref name="act"/> is done to; another one is another edit.</summary>
        private void Begin(string act, int part = 0, string name = null)
        {
            // Putting the name together costs more than the rest of this, and only the start of an edit needs it.
            if (!Stage.GoesOn(this, act, part)) Stage.Start(this, act, part, name ?? NameOf(act, part));
            Stage.FromStart(this);
        }

        private string NameOf(string act, int part) => act == "move" ? "Move " + Humanoid.Label((HumanBodyBones)part) : (act == "bend" ? "Move " : "Rotate ") + Rig.Links[part].Label;

        /// <summary><paramref name="side"/>: the side Symmetry copies to the other one, or −1. <paramref name="moved"/>: the limbs edited, as bits; their pins go with them.</summary>
        private void Finish(int side, int moved) => Stage.Finish(this, side, moved);

        private static int Bit(int limb) => limb >= 0 ? 1 << limb : 0;

        // ── What follows from an edit ──

        /// <summary>Symmetry, and the limbs left to solve. The arguments are those of <see cref="Finish"/>.</summary>
        internal void Prepare(int side, int moved)
        {
            if (side >= 0)
            {
                var pose = Pose;
                for (int m = 0; m < Humanoid.MuscleCount; m++)
                    if (Humanoid.SideOf(m) == side && !Humanoid.IsEye(Humanoid.BoneOf(m)) && !Mathf.Approximately(pose.muscles[m], _from.muscles[m]))
                        pose.muscles[Humanoid.Partner(m)] = pose.muscles[m];
                Rig.Settle(pose, Rig.Hips.position, Rig.Hips.rotation);
                moved |= (moved & 5) << 1 | (moved & 10) >> 1;
            }
            Data.reset = false;
            _moved = moved;
            _solved = _still;
            _still = 0;
        }

        /// <summary>For a character that only goes along with another one's edit.</summary>
        internal void PrepareToFollow()
        {
            Remember();
            MeasureLean();
            Prepare(-1, 0);
        }

        internal void SolvePins()
        {
            for (int limb = 0; limb < 4; limb++) SolvePin(limb);
        }

        /// <summary>Puts a pinned hand or foot where its pin is, or the pin where the limb was moved to; but first what it hangs on.</summary>
        private void SolvePin(int limb)
        {
            // Marked before going on to the next: should pins hang on each other in a ring, the last one takes the first as it was.
            if ((_solved & Bit(limb)) != 0) return;
            _solved |= Bit(limb);
            if (!Data.pins[limb].on || Rig[Humanoid.Limbs[limb].End] == null) return;
            if (HeldOn(limb, out var on, out var bone))
            {
                int under = on.Rig.LimbOf(bone);
                if (under >= 0) on.SolvePin(under);
            }
            if ((_moved & Bit(limb)) != 0)
            {
                Hold(limb);
                return;
            }
            var pin = PinOf(limb);
            Data.pins[limb] = pin;
            ReachFor(Humanoid.Limbs[limb], pin.position, pin.rotation);
        }

        private void ReachFor(Limb limb, Vector3 target, Quaternion? rotation)
        {
            if (!limb.Leg && Stage.ShouldersFollow > 0f) Solver.Follow(Pose, limb.Index, target, _lean[limb.Index], Stage.ShouldersFollow);
            Solver.Reach(Pose, limb, target, rotation);
        }

        /// <summary>The head goes along with the eyes, as far as <see cref="PoseStage.HeadFollows"/> says; before the pins, which may hang on it.</summary>
        internal void SolveHead()
        {
            var data = Data;
            if (!data.LeadsHead)
            {
                // Without a target the head stays as it is.
                data.pose.LetGo();
                return;
            }
            if (Stage.HeadFollows <= 0f && !data.pose.IsLed) return;
            if (!data.aimEyes)
            {
                Solver.LeadFree(data.pose, Stage.HeadFollows);
                return;
            }
            if (LookTarget(out Vector3 point)) data.eyeTarget = point;
            Solver.Lead(data.pose, data.eyeTarget, Stage.HeadFollows);
        }

        internal void SolveEyes()
        {
            var data = Data;
            if (!data.aimEyes) return;
            if (LookTarget(out Vector3 point)) data.eyeTarget = point;
            Solver.Aim(data.pose, data.eyeTarget);
        }

        /// <summary>Pins a hand or foot where it is now; on the bone it hangs on, when it does.</summary>
        private void Hold(int limb)
        {
            var end = Rig[Humanoid.Limbs[limb].End];
            if (end == null) return;
            ref Pin pin = ref Data.pins[limb];
            pin.on = true;
            pin.position = end.position;
            pin.rotation = end.rotation;
            if (!HeldOn(limb, out var on, out var bone)) return;
            var back = Quaternion.Inverse(bone.Copy.rotation);
            pin.localPosition = back * ((on == this ? end.position : on.ToAvatar(ToWorld(end.position))) - bone.Copy.position);
            pin.localRotation = (back * (on == this ? end.rotation : on.ToAvatar(ToWorld(end.rotation)))).normalized;
        }

        // ── Where the pose comes from ──

        /// <summary>
        /// Loads a pose as the new start; what is pinned stays pinned, where the new pose has it. <paramref name="saved"/>: it without
        /// the unsaved changes that may be left in it; null when there are none.
        /// </summary>
        public void Load(PoseData pose, List<KeptCurve> kept, AnimationClip clip, int frame, string undo, PoseData saved = null)
        {
            if (undo != null)
            {
                Stage.Record(undo);
                KeepLost();
            }
            Put(pose, kept, clip, frame);
            if (saved != null)
            {
                Data.saved.CopyFrom(saved);
                Data.edited = !IsIn(saved);
            }
            Stage.Refresh(this);
        }

        /// <summary>Before another pose goes over this one. Loaded over again before any edit, such as frame after frame: still the one that was edited.</summary>
        private void KeepLost()
        {
            if (!Data.lost.on) Data.KeepLost();
        }

        /// <summary>The loading itself. Nothing shows it yet.</summary>
        private void Put(PoseData pose, List<KeptCurve> kept, AnimationClip clip, int frame)
        {
            var data = Data;
            data.mix.End();
            data.pose.CopyFrom(pose);
            data.start.CopyFrom(pose);
            data.kept.Clear();
            if (kept != null) data.kept.AddRange(kept);
            data.source = Stage.Doc.NextNumber();
            data.writing = 0;
            data.clip = clip;
            data.frame = frame;
            data.own = data.apart = data.keyed = false;
            data.aimEyes = data.gazed = false;
            data.edited = false;
            data.loaded = true;
            Rig.Set(Pose);
            Prepare(-1, kLimbs);
            SolvePins();
        }

        /// <summary>Loads a frame of a clip. Parts of the body that the clip has nothing of stay as they are. <paramref name="change"/>: what is to be different from the clip.</summary>
        public void LoadClip(AnimationClip clip, int frame, string undo = "Load Pose", Action<PoseData> change = null)
        {
            var kept = new List<KeptCurve>();
            var found = new PoseMask();
            var pose = PoseClip.Read(clip, frame, Rig, kept, found);
            PoseData saved = null;
            if (Data.loaded && !found.IsWhole)
            {
                // What stays may have changes that are in no clip.
                if (Data.edited) Complete(saved = pose.Clone(), found, new List<KeptCurve>(), Data.saved);
                Complete(pose, found, kept);
            }
            change?.Invoke(pose);
            Load(pose, kept, clip, frame, undo, saved);
            Stage.Due();
        }

        /// <summary>Loads another frame of the clip the pose is from. One Undo step while a frame is dragged, until <see cref="PoseStage.End"/>.</summary>
        public void LoadFrame(int frame)
        {
            if (Data.clip == null) return;
            if (!Stage.GoesOn(this, "frame", 0))
            {
                Stage.Start(this, "frame", 0, "Pose Frame");
                KeepLost();
            }
            LoadClip(Data.clip, frame, null);
        }

        /// <summary>Fills in what a clip doesn't tell from how the character is now, or in another pose, as if the clip were played on top of it.</summary>
        private void Complete(PoseData read, PoseMask found, List<KeptCurve> kept, PoseData on = null)
        {
            var data = Data;
            var now = on ?? data.pose;
            for (int m = 0; m < Humanoid.MuscleCount; m++)
                if (found.Get(PoseMask.Parts.OfMuscle[m]) == 0f) read.muscles[m] = now.muscles[m];
            bool place = found.HipsPosition != 0f, way = found.HipsRotation != 0f;
            // A clip that places the body is of the whole character; what else it lacks is as in the scene, as it always was.
            if (place && way) return;
            Vector3 hips = Vector3.zero;
            Quaternion turn = Quaternion.identity;
            if (place || way)
            {
                Rig.Set(read);
                (hips, turn) = (Rig.Hips.position, Rig.Hips.rotation);
            }
            Rig.Set(now);
            Rig.Settle(read, place ? hips : Rig.Hips.position, way ? turn : Rig.Hips.rotation);
            foreach (var extra in now.extras)
                if (read.IndexOf(extra.path) < 0) read.SetExtra(extra.path, extra.rotation);
            foreach (var curve in data.kept)
                if (!kept.Exists(k => k.path == curve.path && k.type == curve.type && k.property == curve.property)) kept.Add(curve);
        }

        // Starting over in one of these, without the clip. The user resets to them, which is an edit (Reset); tests start here.

        /// <summary>The avatar as it stands in the scene. The preview gives it back for the moment it is read.</summary>
        public void LoadScene() => Load(Stage.Unposed(Rig.CaptureScene), null, null, 0, "Scene Pose");

        public void LoadBind() => Load(Rig.BindPose(), null, null, 0, "Bind Pose");
        public void LoadTPose() => Load(Rig.TPose(), null, null, 0, "T-Pose");

        // ── Edits ──

        /// <summary>Turns a bone (avatar space): FK.</summary>
        public void Rotate(Link link, Quaternion rotation)
        {
            Begin("rotate", link.Index);
            Put(link, rotation);
            TurnPartner(link);
            Finish(SideOf(link), Bit(LimbOf(link)));
        }

        /// <summary>
        /// Turns several joints, each by as much around itself on top of what the ones above it turn it; the pins of the limbs
        /// they are in go along. <paramref name="by"/>: since the drag began. With Symmetry the other side does the same, unless
        /// joints of both sides are turned.
        /// </summary>
        public void Turn(IReadOnlyList<int> links, Quaternion by)
        {
            _picked.Clear();
            for (int i = 0; i < links.Count; i++)
                if (links[i] >= 0 && links[i] < Rig.Links.Count) _picked.Add(links[i]);
            if (_picked.Count == 0) return;
            // A link's index is higher than that of any above it.
            _picked.Sort();
            if (_picked.Count == 1) Begin("rotate", _picked[0]);
            else
            {
                bool same = _picked.Count == _turned.Count;
                for (int i = 0; same && i < _picked.Count; i++) same = _picked[i] == _turned[i];
                if (!same)
                {
                    _turned.Clear();
                    _turned.AddRange(_picked);
                    _turns++;
                }
                Begin("turn", _turns, "Rotate Joints");
            }
            int sides = 0, moved = 0;
            foreach (int index in _picked)
            {
                var link = Rig.Links[index];
                Put(link, by * link.Copy.rotation);
                sides |= Bit(SideOf(link));
                moved |= Bit(LimbOf(link));
            }
            foreach (int index in _picked) TurnPartner(Rig.Links[index], _picked);
            Finish(sides == 1 ? 0 : sides == 2 ? 1 : -1, moved);
        }

        private void Put(Link link, Quaternion rotation)
        {
            if (!link.IsHuman)
            {
                link.Copy.rotation = rotation;
                Rig.Turned(link);
                Pose.SetExtra(link.Path, link.Copy.localRotation.normalized);
                return;
            }
            if (Humanoid.IsEye(link.Bone)) Data.aimEyes = Data.gazed = false;
            Solver.Rotate(Pose, link.Bone, rotation);
        }

        private static int SideOf(Link link) => link.IsHuman ? Humanoid.SideOf(link.Bone) : -1;
        private static int LimbOf(Link link) => link.IsHuman ? Humanoid.LimbOf(link.Bone) : -1;

        /// <summary>Whether the Move tool does something with the bone.</summary>
        public bool CanMove(HumanBodyBones bone)
        {
            if (Humanoid.IsFinger(bone)) return ((int)bone - (int)HumanBodyBones.LeftThumbProximal) % 3 == 2;
            switch (bone)
            {
                case HumanBodyBones.Hips:
                case HumanBodyBones.Head:
                    return true;
                case HumanBodyBones.UpperChest: return true;
                // The chest's top: the neck's joint isn't worth a handle of its own next to it.
                case HumanBodyBones.Chest: return Rig[HumanBodyBones.UpperChest] == null;
                case HumanBodyBones.LeftUpperArm: return Rig[HumanBodyBones.LeftShoulder] != null;
                case HumanBodyBones.RightUpperArm: return Rig[HumanBodyBones.RightShoulder] != null;
            }
            int limb = Humanoid.LimbOf(bone);
            return limb >= 0 && (bone == Humanoid.Limbs[limb].Lower || bone == Humanoid.Limbs[limb].End);
        }

        /// <summary>Where the bone's Move handle sits (avatar space).</summary>
        public Vector3 HandleOf(HumanBodyBones bone)
        {
            if (!Humanoid.IsFinger(bone)) return Rig[bone].position;
            int i = (int)bone - (int)HumanBodyBones.LeftThumbProximal;
            return Solver.Fingertip(i / 15, i % 15 / 3);
        }

        /// <summary>Moves a bone's joint to a point (avatar space): IK, whichever kind the bone calls for.</summary>
        public void Move(HumanBodyBones bone, Vector3 target)
        {
            Begin("move", (int)bone);
            int limbIndex = Humanoid.LimbOf(bone), side = Humanoid.SideOf(bone), moved = Bit(limbIndex);
            if (Humanoid.IsFinger(bone))
            {
                int i = (int)bone - (int)HumanBodyBones.LeftThumbProximal;
                Solver.MoveFingertip(Pose, i / 15, i % 15 / 3, target);
            }
            else if (bone == HumanBodyBones.Hips) Solver.MoveHips(Pose, target, Rig.Hips.rotation);
            else if (limbIndex < 0) Solver.BendTorso(Pose, bone, target);
            else
            {
                var limb = Humanoid.Limbs[limbIndex];
                if (bone == limb.Upper)
                {
                    Solver.MoveShoulder(Pose, limbIndex, target);
                    moved = 0;
                }
                else if (bone == limb.Lower)
                {
                    if (!Data.pins[limbIndex].on) Solver.Draw(Pose, limb, target);
                    else
                    {
                        // The pin stays where it is.
                        moved = 0;
                        if (limb.Leg && Stage.HipsFollow) Solver.Crouch(Pose, limb, target, Stage.Symmetry);
                        else
                        {
                            Swivel(limbIndex, target);
                            side = -1;
                        }
                    }
                }
                else
                {
                    if (!limb.Leg && Stage.ShouldersFollow > 0f) _lean[limbIndex] = Solver.Lean(limbIndex, Rig[bone].position, Stage.ShouldersFollow);
                    // Pinned, a hand or foot keeps its direction; free, it follows the limb.
                    ReachFor(limb, target, Data.pins[limbIndex].on ? Rig[bone].rotation : (Quaternion?)null);
                }
            }
            Finish(side, moved);
        }

        // ── The whole body ──

        /// <summary>Where the handle for the whole body sits: on the avatar's own ground, under the hips.</summary>
        public Vector3 BodyPoint => new Vector3(Rig.Hips.position.x, 0f, Rig.Hips.position.z);

        /// <summary>
        /// Moves and turns all of the body with its pins, but those that hang on a bone. <paramref name="to"/>: where
        /// <see cref="BodyPoint"/> goes; <paramref name="turn"/>: around it, since the drag began.
        /// </summary>
        public void MoveBody(Vector3 to, Quaternion turn)
        {
            Begin("body", 0, "Move Body");
            Vector3 from = BodyPoint;
            Vector3 Go(Vector3 point) => to + turn * (point - from);
            var pins = Data.pins;
            for (int i = 0; i < 4; i++)
            {
                if (!pins[i].on || HeldOn(i, out _, out _)) continue;
                pins[i].position = Go(pins[i].position);
                pins[i].rotation = turn * pins[i].rotation;
            }
            Rig.Settle(Pose, Go(Rig.Hips.position), turn * Rig.Hips.rotation);
            Finish(-1, 0);
        }

        // ── Which way elbows and knees point ──

        /// <summary>Which way a limb's elbow or knee points now. False when the avatar lacks one of its bones.</summary>
        public bool PointerOf(int limb, out LimbPointer pointer)
        {
            pointer = default;
            var l = Humanoid.Limbs[limb];
            if (!Solver.Pointing(Pose, l, out pointer.Angle, out pointer.Axis, out pointer.Out)) return false;
            pointer.Joint = Rig[l.Lower].position;
            pointer.Length = (pointer.Joint - Rig[l.Upper].position).magnitude + (Rig[l.End].position - pointer.Joint).magnitude;
            return true;
        }

        /// <summary>
        /// Turns an elbow or knee to an angle (<see cref="LimbPointer.Angle"/>); the hand or foot stays as it is. With Symmetry
        /// the other side turns as far the other way round, from its own angle.
        /// </summary>
        public void SetPointing(int limb, float angle)
        {
            Begin("point", limb, limb < 2 ? "Elbow Direction" : "Knee Direction");
            if (PointerOf(limb, out var was)) Point(limb, angle, was.Angle);
            // The pins stay where they are, and the sides are done.
            Finish(-1, 0);
        }

        /// <summary>Turns the elbow or knee of a hand or foot that stays toward a point it is dragged to.</summary>
        private void Swivel(int limb, Vector3 target)
        {
            if (!PointerOf(limb, out var was)) return;
            var l = Humanoid.Limbs[limb];
            // A straight limb's doesn't stick out; taken as if by three tenths of its length, it turns with the drag instead of jumping there.
            // From a tenth on it is as far as it really is.
            float sticks = Vector3.Dot(was.Joint - Rig[l.Upper].position, was.Out);
            sticks = Mathf.Max(sticks, was.Length * 0.3f - sticks * 2f);
            Vector3 way = was.Out * sticks + Vector3.ProjectOnPlane(target - was.Joint, was.Axis);
            if (way.sqrMagnitude > 1e-6f) Point(limb, Solver.PointingTo(l, way), was.Angle);
        }

        /// <summary>From an angle to another, and with Symmetry the other side as far the other way round.</summary>
        private void Point(int limb, float angle, float was)
        {
            Point(limb, angle);
            if (Stage.Symmetry && PointerOf(limb ^ 1, out var other)) Point(limb ^ 1, other.Angle - (angle - was));
        }

        private void Point(int limb, float angle)
        {
            var l = Humanoid.Limbs[limb];
            var pin = PinOf(limb);
            if (pin.on) Solver.Reach(Pose, l, pin.position, pin.rotation, null, angle);
            else Solver.Reach(Pose, l, Rig[l.End].position, Rig[l.End].rotation, null, angle);
        }

        /// <summary>Turns an elbow or knee to one of the ready-made ways, as an edit of its own.</summary>
        public void PointTo(int limb, PointWay way)
        {
            Stage.End();
            Rig.Set(Pose);
            var l = Humanoid.Limbs[limb];
            if (!PointerOf(limb, out var now)) return;
            float angle = now.Angle;
            if (way == PointWay.Start)
            {
                Rig.Set(Data.start);
                if (Solver.Pointing(Data.start, l, out float start, out _, out _)) angle = start;
                Rig.Set(Pose);
            }
            else angle = Solver.PointingTo(l, way == PointWay.Down ? Vector3.down : way == PointWay.Back ? Vector3.back : ToesWay(limb));
            SetPointing(limb, angle);
            Stage.End();
        }

        private Vector3 ToesWay(int limb)
        {
            Transform toes = Rig[limb == 2 ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes], foot = Rig[Humanoid.Limbs[limb].End];
            return toes != null ? toes.position - foot.position : Vector3.forward;
        }

        // ── Feet on the ground ──

        /// <summary>How far a foot (limb 2 or 3) tips, in degrees: up on its toes above 0, back on its heel below, flat at 0. 0 without such a foot.</summary>
        public float FootRoll(int limb) => limb >= 2 && Rig[Humanoid.Limbs[limb].End] != null ? Solver.FootRoll(limb - 2, out _) : 0f;

        /// <summary>
        /// Tips a foot to an angle (<see cref="FootRoll"/>) on its ball or its heel, whichever is down then; up on the toes they
        /// stay flat. The leg follows, the hips stay.
        /// </summary>
        public void SetFootRoll(int limb, float degrees)
        {
            if (limb < 2) return;
            Begin("foot", limb, "Tip Foot");
            Solver.RollFoot(Pose, limb - 2, degrees);
            Finish(limb & 1, Bit(limb));
        }

        /// <summary>Lays a foot flat on the lowest point of its sole, facing as it does; an edit of its own.</summary>
        public void FlattenFoot(int limb)
        {
            if (limb < 2) return;
            Stage.End();
            Begin("flat", limb, "Flat Foot");
            Solver.FlattenFoot(Pose, limb - 2);
            Finish(limb & 1, Bit(limb));
            Stage.End();
        }

        // ── Muscles: the sliders of the body, the neck, the head and the jaw ──

        public void SetMuscle(int muscle, float value)
        {
            Begin("muscle", muscle, "Pose");
            Solver.SetMuscle(Pose, muscle, value);
            var bone = Humanoid.BoneOf(muscle);
            if (Humanoid.IsEye(bone)) Data.aimEyes = Data.gazed = false;
            Finish(Humanoid.SideOf(muscle), Bit(Humanoid.LimbOf(bone)));
        }

        // ── Fingers ──

        /// <summary>How far a finger is bent: −1 fist … 1.</summary>
        public float Curl(int side, int finger) => Curl(Pose, side, finger);

        private static float Curl(PoseData pose, int side, int finger)
        {
            float sum = 0f;
            for (int part = 0; part < 3; part++) sum += pose.muscles[Humanoid.FingerMuscle(side, finger, part)];
            return -sum / 3f;
        }

        public void SetCurl(int side, int finger, float value)
        {
            Begin("curl", side * 5 + finger, "Finger");
            PutCurl(side, finger, value);
            FingersDone(side);
        }

        /// <summary>How far the four fingers are spread, or with <paramref name="finger"/> (0 the thumb … 4) that one.</summary>
        public float Spread(int side, int finger = -1) => finger < 0 ? Spread(Pose, side) : Finger(side, finger, 3);

        /// <summary>Spreads the four fingers, or with <paramref name="finger"/> (0 the thumb … 4) that one.</summary>
        public void SetSpread(int side, float value, int finger = -1)
        {
            if (finger >= 0)
            {
                SetFinger(side, finger, 3, value);
                return;
            }
            Begin("spread", side, "Finger Spread");
            PutSpread(side, value);
            FingersDone(side);
        }

        /// <summary>The sliders stay within the muscle's range, but leave what was past it where it was.</summary>
        private float Within(int muscle, float value) => Mathf.Clamp(value, Mathf.Min(-1f, _from.muscles[muscle]), Mathf.Max(1f, _from.muscles[muscle]));

        private void FingersDone(int side)
        {
            Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            Finish(side, 0);
        }

        // ── Eyes ──

        /// <summary>Where the eyes' target is now, or null without one.</summary>
        public Vector3? EyePoint => !Data.aimEyes ? (Vector3?)null : LookTarget(out Vector3 point) ? point : Data.eyeTarget;

        /// <summary>Whether the target is a free point, that <see cref="MoveEyeTarget"/> can move; not a camera, an object or another character.</summary>
        public bool CanMoveEyePoint => Data.aimEyes && Data.eyeAim == EyeAim.Point;

        /// <summary>The camera of the Scene view used last, or null.</summary>
        internal static Camera SceneCamera
        {
            get
            {
                var view = SceneView.lastActiveSceneView;
                return view != null ? view.camera : null;
            }
        }

        /// <summary>A target that moves by itself, in the avatar's space. False for a free point, and for one that is gone: the eyes stay on where it was.</summary>
        private bool LookTarget(out Vector3 point)
        {
            var data = Data;
            point = data.eyeTarget;
            switch (data.eyeAim)
            {
                case EyeAim.Camera:
                    var view = SceneCamera;
                    var camera = data.eyeObject != null ? data.eyeObject : view != null ? view.transform : null;
                    if (camera == null) return false;
                    point = ToAvatar(camera.position);
                    return true;
                case EyeAim.Object:
                    if (data.eyeObject == null) return false;
                    point = ToAvatar(data.eyeObject.position);
                    return true;
                case EyeAim.Actor:
                    var other = Stage.Find(data.eyeActor);
                    if (other == null || other == this || !other.Rig.IsValid) return false;
                    point = ToAvatar(other.ToWorld(other.Solver.Look().origin));
                    return true;
            }
            return false;
        }

        /// <summary>The way both eyes look: x to the avatar's right, y up; −1 and 1 are the avatar's own limits.</summary>
        public Vector2 Gaze => PoseSolver.GazeOf(Pose);

        /// <summary>The way one eye looks: 0 left, 1 right.</summary>
        public Vector2 GazeOf(int side) => PoseSolver.GazeOf(Pose, side);

        /// <summary>How far that eye can be turned: no further than its limits while those are kept.</summary>
        public (Vector2 low, Vector2 high) GazeRange(int side) => Solver.GazeRange(side);

        /// <summary>Turns both eyes, and lets go of their target. The head goes along if it follows them.</summary>
        public void SetGaze(Vector2 way) => SetGaze(-1, way);

        /// <summary>Turns one eye (0 left, 1 right) or with −1 both, and lets go of their target.</summary>
        public void SetGaze(int side, Vector2 way)
        {
            Begin("gaze", side, "Eyes");
            if (side < 0) PoseSolver.Gaze(Pose, way);
            else PoseSolver.Gaze(Pose, side, way);
            Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            Data.aimEyes = false;
            Data.gazed = true;
            Finish(-1, 0);
        }

        /// <summary>
        /// Turns both eyes to a point once, as if they had been dragged there: they don't keep looking at it. The head goes along if it
        /// follows them, and then the eyes are on the point too. One Undo step; none, and false, when they look there already.
        /// </summary>
        public bool LookAt(Vector3 point)
        {
            Stage.End();
            var to = Pose.Clone();
            Rig.Set(to);
            Solver.AimFree(to, point, Stage.HeadFollows);
            float off = 0f;
            for (int m = 0; m < Humanoid.MuscleCount; m++) off = Mathf.Max(off, Mathf.Abs(to.muscles[m] - Pose.muscles[m]));
            if (off < 1e-3f && !Data.aimEyes)
            {
                Rig.Set(Pose);
                return false;
            }
            Begin("look", 0, "Eyes to Camera");
            Pose.CopyFrom(to);
            Rig.Set(Pose);
            Data.aimEyes = false;
            Data.gazed = true;
            Finish(-1, 0);
            Stage.End();
            return true;
        }

        /// <summary>A point in front of the eyes that they keep looking at, starting where they look now; false lets go of any target.</summary>
        public void SetAim(bool on)
        {
            Aim(on, EyeAim.Point, null, -1);
            Stage.Select(this, on ? PoseStage.EyeTarget : PoseStage.Nothing);
        }

        /// <summary>The eyes keep looking at a camera, or with none at the Scene view's.</summary>
        public void AimAtCamera(Camera camera = null) => Aim(true, EyeAim.Camera, camera != null ? camera.transform : null, -1);

        /// <summary>The eyes keep looking at an object in the scene; another character's avatar means its eyes.</summary>
        public void AimAt(Transform target)
        {
            var owner = Stage.Owner(target);
            if (owner != null && owner != this && target == owner.Root) AimAt(owner);
            else if (target != null) Aim(true, EyeAim.Object, target, -1);
        }

        /// <summary>The eyes keep looking into another character's.</summary>
        public void AimAt(PoseActor other)
        {
            if (other != null && other != this) Aim(true, EyeAim.Actor, null, other.Id);
        }

        private void Aim(bool on, EyeAim aim, Transform target, int actor)
        {
            Stage.End();
            Begin("aim", 0, "Eye Target");
            var data = Data;
            data.aimEyes = on;
            data.gazed = false;
            data.eyeAim = aim;
            data.eyeObject = target;
            data.eyeActor = actor;
            if (on && aim == EyeAim.Point) data.eyeTarget = Solver.Look().GetPoint(0.6f * Rig.Scale);
            Finish(-1, 0);
            Stage.End();
        }

        /// <summary>The eyes stay on the point their target is at now, whatever it does from then on, and wherever the character moves or turns. One Undo step.</summary>
        public void FixEyeTarget()
        {
            if (!(EyePoint is Vector3 point)) return;
            Stage.End();
            MoveEyeTarget(point);
            Stage.End();
        }

        /// <summary>Moves the eyes' target; one that was a camera, an object or a character becomes a free point.</summary>
        public void MoveEyeTarget(Vector3 target)
        {
            Begin("eyeTarget", 0, "Eye Target");
            Data.eyeAim = EyeAim.Point;
            Data.eyeTarget = target;
            Finish(-1, 0);
        }

        // ── Pins ──

        /// <summary>Pins a hand or foot in space, where it is, or lets go of it. One that hung on a bone leaves that either way.</summary>
        public void SetPin(int limb, bool on)
        {
            Stage.Record(on ? "Pin" : "Unpin");
            Rig.Set(Pose);
            Data.pins[limb] = default;
            if (on) Hold(limb);
            Edited(false);
            Stage.Show(this);
        }

        /// <summary>A hand's or foot's pin as it stands now, whatever it hangs on.</summary>
        public Pin PinOf(int limb)
        {
            var pin = Data.pins[limb];
            if (!HeldOn(limb, out var on, out var bone)) return pin;
            pin.position = bone.Copy.position + bone.Copy.rotation * pin.localPosition;
            pin.rotation = (bone.Copy.rotation * pin.localRotation).normalized;
            if (on == this) return pin;
            pin.position = ToAvatar(on.ToWorld(pin.position));
            pin.rotation = ToAvatar(on.ToWorld(pin.rotation)).normalized;
            return pin;
        }

        /// <summary>What a pin hangs on: a bone of this character or of another. False for a pin in free space, and while that character or bone is missing.</summary>
        public bool HeldOn(int limb, out PoseActor on, out Link bone)
        {
            on = null;
            bone = null;
            var pin = Data.pins[limb];
            if (!pin.on || !pin.held) return false;
            on = Stage.Find(pin.actor);
            if (on != null && on.Rig.IsValid) bone = pin.bone != HumanBodyBones.LastBone ? on.Rig.LinkOf(pin.bone) : on.Rig.Find(pin.path);
            return bone != null;
        }

        /// <summary>
        /// Pins a hand or foot, where it is, to a bone of another character or of this one, and it goes with that from then on.
        /// Returns whether it can (<see cref="CanHold"/>).
        /// </summary>
        public bool HoldOn(int limb, PoseActor on, Link bone)
        {
            if (!CanHold(limb, on, bone)) return false;
            Stage.Record("Pin To");
            Rig.Set(Pose);
            Data.pins[limb] = new Pin { on = true, held = true, actor = on.Id, bone = bone.Bone, path = bone.IsHuman ? null : bone.Path };
            Hold(limb);
            Edited(false);
            Stage.Show(this);
            return true;
        }

        /// <summary>
        /// Whether a hand or foot can hang on a bone. Not when that bone goes where the hand or foot does, by itself or through
        /// other pins: neither would know where to stop.
        /// </summary>
        public bool CanHold(int limb, PoseActor on, Link bone)
        {
            if (on == null || bone == null || Stage.Find(on.Id) != on || !on.Rig.IsValid || Rig[Humanoid.Limbs[limb].End] == null) return false;
            // An avatar that is an object under this one's skeleton is carried around by it.
            if (on != this && on.Root.IsChildOf(Rig.LinkOf(HumanBodyBones.Hips).Source)) return false;
            var at = on;
            int under = on.Rig.LimbOf(bone);
            for (int step = 0; under >= 0 && step < Stage.Actors.Count * 4; step++)
            {
                if (at == this && under == limb) return false;
                if (!at.HeldOn(under, out var next, out var link)) return true;
                at = next;
                under = next.Rig.LimbOf(link);
            }
            return true;
        }

        /// <summary>
        /// The bones nearest to a hand or foot that it can be pinned to (<see cref="HoldOn"/>), of all characters, the nearest
        /// first. Fingers, toes, eyes and jaws are left out.
        /// </summary>
        public List<PinPlace> PlacesFor(int limb, int count = 3)
        {
            var places = new List<PinPlace>();
            var end = Rig[Humanoid.Limbs[limb].End];
            if (end == null) return places;
            Vector3 at = ToWorld(end.position);
            var far = new float[Humanoid.BoneCount];
            foreach (var actor in Stage.Actors)
            {
                if (!actor.Rig.IsValid) continue;
                for (int b = 0; b < far.Length; b++) far[b] = float.PositiveInfinity;
                foreach (var link in actor.Rig.Posed)
                {
                    if (!link.IsHuman || Humanoid.IsEye(link.Bone) || link.Bone == HumanBodyBones.Jaw) continue;
                    Vector3 joint = actor.ToWorld(link.Copy.position);
                    far[(int)link.Bone] = Mathf.Min(far[(int)link.Bone], (at - joint).magnitude);
                    var above = link.Parent;
                    while (above != null && !above.IsHuman) above = above.Parent;
                    if (above == null) continue;
                    // The line down to a bone belongs to the one above it.
                    Vector3 from = actor.ToWorld(above.Copy.position), along = joint - from;
                    float part = along.sqrMagnitude > 1e-10f ? Mathf.Clamp01(Vector3.Dot(at - from, along) / along.sqrMagnitude) : 0f;
                    far[(int)above.Bone] = Mathf.Min(far[(int)above.Bone], (at - from - along * part).magnitude);
                }
                for (int b = 0; b < far.Length; b++)
                {
                    var bone = (HumanBodyBones)b;
                    if (float.IsInfinity(far[b]) || Humanoid.IsFinger(bone) || bone == HumanBodyBones.LeftToes || bone == HumanBodyBones.RightToes) continue;
                    var link = actor.Rig.LinkOf(bone);
                    if (CanHold(limb, actor, link)) places.Add(new PinPlace { Actor = actor, Link = link, Distance = far[b] });
                }
            }
            places.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            if (places.Count > count) places.RemoveRange(count, places.Count - count);
            return places;
        }

        // ── Its part in what others do ──

        /// <summary>Whether a pin hangs on that character, or the eyes look at it.</summary>
        internal bool DependsOn(PoseActor actor)
        {
            var data = Data;
            return data.aimEyes && data.eyeAim == EyeAim.Actor && data.eyeActor == actor.Id || HangsOn(actor);
        }

        /// <summary>Whether a hand or foot is on another character: that takes more along than the eyes.</summary>
        internal bool HangsOn(PoseActor actor)
        {
            foreach (var pin in Data.pins)
                if (pin.on && pin.held && pin.actor == actor.Id) return true;
            return false;
        }

        /// <summary>Whether what a pin hangs on went elsewhere since the pin was solved, by other means than an edit: an avatar moved in the scene.</summary>
        internal bool PinsMoved()
        {
            for (int limb = 0; limb < 4; limb++)
            {
                if (!HeldOn(limb, out _, out _)) continue;
                Pin was = Data.pins[limb], now = PinOf(limb);
                if ((now.position - was.position).sqrMagnitude > 1e-10f || Quaternion.Angle(now.rotation, was.rotation) > 0.05f) return true;
            }
            return false;
        }

        /// <summary>Whether the eyes' target is somewhere else than when they were aimed at it.</summary>
        internal bool EyesMoved() => Data.aimEyes && LookTarget(out Vector3 point) && (point - Data.eyeTarget).sqrMagnitude > 1e-8f;

        // ── In the Scene view ──

        /// <summary>No handles in the Scene view; the avatar still shows its pose.</summary>
        public void SetHidden(bool on)
        {
            if (Data.hidden == on) return;
            Stage.Record(on ? "Hide Character" : "Show Character");
            Data.hidden = on;
            Stage.Repaint();
        }

        /// <summary>Its handles show but can't be clicked.</summary>
        public void SetLocked(bool on)
        {
            if (Data.locked == on) return;
            Stage.Record(on ? "Lock Character" : "Unlock Character");
            Data.locked = on;
            Stage.Repaint();
        }

        // ── Whole pose ──

        /// <summary>Left ↔ right.</summary>
        public void Mirror()
        {
            Whole("Mirror", () =>
            {
                Mirror(Pose);
                var pins = Data.pins;
                (pins[0], pins[1]) = (pins[1], pins[0]);
                (pins[2], pins[3]) = (pins[3], pins[2]);
                for (int i = 0; i < 4; i++)
                {
                    // What hung on this character's own left now hangs on its right.
                    if (!HeldOn(i, out var on, out var bone) || on != this || !(Rig.PartnerOf(bone) is Link partner)) continue;
                    pins[i].bone = partner.Bone;
                    pins[i].path = partner.IsHuman ? null : partner.Path;
                }
                Data.eyeTarget.x = -Data.eyeTarget.x;
            });
        }

        /// <summary>
        /// Lowers or lifts the character until the lowest part of its body is on the ground (the avatar's own height 0), whether
        /// it stands, sits or lies. Hands and feet pinned in free space or on itself go along with their pins. Those that hold on
        /// to another character keep their hold, so they don't count for what is lowest either.
        /// </summary>
        public void Ground(GroundBy by = GroundBy.Body)
        {
            int free = kLimbs;
            for (int i = 0; i < 4; i++)
                if (HeldOn(i, out var on, out _) && on != this) free &= ~Bit(i);
            Whole("Ground", () =>
            {
                Rig.Set(Pose);
                float lowest = by == GroundBy.Body ? PoseGround.Lowest(Rig, kLimbs & ~free) : Rig.LowestSole();
                if (!float.IsInfinity(lowest)) Rig.Settle(Pose, Rig.Hips.position + Vector3.down * lowest, Rig.Hips.rotation);
            }, free);
        }

        /// <summary>
        /// An edit of the whole pose: the pins go along with it, or only those of the limbs in <paramref name="moved"/>.
        /// <paramref name="edit"/> leaves the copy in the new pose.
        /// </summary>
        private void Whole(string name, Action edit, int moved = kLimbs) => Whole(name, () =>
        {
            edit();
            return moved;
        });

        /// <summary>The same for an edit that tells the limbs whose pins go along itself. <paramref name="done"/>: once the pose is made, before anyone hears of it.</summary>
        private void Whole(string name, Func<int> edit, Action done = null)
        {
            Stage.Record(name);
            Remember();
            MeasureLean();
            Prepare(-1, edit());
            SolveHead();
            SolvePins();
            SolveEyes();
            Data.edited = true;
            Edited(false);
            done?.Invoke();
            Stage.ShowWithFollowers(this);
            Stage.Due();
        }
    }
}
