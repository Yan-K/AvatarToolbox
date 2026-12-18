using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>What Reset and Copy To Other Side work on.</summary>
    internal enum Region { All, Torso, Arms, Hands, Legs, Eyes }

    /// <summary>The ways an elbow or knee is turned to at once (<see cref="PoseActor.PointTo"/>).</summary>
    internal enum PointWay { Start, Toes, Down, Back }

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
    /// always worked out from the pose it started on (<see cref="PoseStage.Begin"/>), so dragging back undoes it exactly. All
    /// points and turns are in the avatar's space; <see cref="ToWorld(Vector3)"/> and <see cref="ToAvatar(Vector3)"/> change over.
    /// </summary>
    internal sealed class PoseActor : IDisposable
    {
        public readonly PoseStage Stage;
        public readonly int Id;
        public readonly PoseRig Rig;
        public readonly PoseSolver Solver;
        private readonly PoseData _from = new PoseData();
        private readonly Pin[] _pinsFrom = new Pin[4];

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
            _from.CopyFrom(Pose);
            Array.Copy(Data.pins, _pinsFrom, 4);
        }

        /// <summary>Back to the pose the edit started on.</summary>
        internal void Recall()
        {
            Pose.CopyFrom(_from);
            Array.Copy(_pinsFrom, Data.pins, 4);
            Rig.Set(Pose);
        }

        private void Begin(string key, string name) => Stage.Begin(this, key, name);
        private void Finish(int side, int moved) => Stage.Finish(this, side, moved);

        /// <summary>
        /// What follows from an edit: symmetry, the pins and the eyes' target. <paramref name="side"/>: the side to copy to the
        /// other one, or −1. <paramref name="moved"/>: the limb edited, whose pin goes with it, or −1.
        /// </summary>
        internal void Resolve(int side, int moved)
        {
            int other = moved >= 0 ? moved ^ 1 : -1;
            if (side >= 0)
            {
                for (int m = 0; m < Humanoid.MuscleCount; m++)
                    if (Humanoid.SideOf(m) == side && !Humanoid.IsEye(Humanoid.BoneOf(m)) && !Mathf.Approximately(Pose.muscles[m], _from.muscles[m]))
                        Pose.muscles[Humanoid.Partner(m)] = Pose.muscles[m];
                Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            }
            else other = -1;

            var pins = Data.pins;
            foreach (var limb in Humanoid.Limbs)
            {
                if (!pins[limb.Index].on) continue;
                if (limb.Index == moved || limb.Index == other) Hold(limb.Index);
                else Solver.Reach(Pose, limb, pins[limb.Index].position, pins[limb.Index].rotation);
            }
            if (Data.aimEyes) Solver.Aim(Pose, Data.eyeTarget);
            Data.edited = true;
        }

        /// <summary>Pins a hand or foot where it is now.</summary>
        private void Hold(int limb)
        {
            var end = Rig[Humanoid.Limbs[limb].End];
            Data.pins[limb] = new Pin { on = true, position = end.position, rotation = end.rotation };
        }

        private void HoldAll()
        {
            for (int i = 0; i < 4; i++)
                if (Data.pins[i].on) Hold(i);
        }

        // ── Where the pose comes from ──

        /// <summary>Loads a pose as the new start; what is pinned stays pinned, where the new pose has it.</summary>
        public void Load(PoseData pose, List<KeptCurve> kept, AnimationClip clip, int frame, string undo)
        {
            if (undo != null) Stage.Record(undo);
            var data = Data;
            data.pose.CopyFrom(pose);
            data.start.CopyFrom(pose);
            data.kept.Clear();
            if (kept != null) data.kept.AddRange(kept);
            data.clip = clip;
            data.frame = frame;
            data.own = false;
            data.aimEyes = false;
            data.edited = false;
            data.loaded = true;
            Rig.Set(Pose);
            HoldAll();
            Stage.Refresh(this);
        }

        public void LoadClip(AnimationClip clip, int frame, string undo = "Load Pose")
        {
            var kept = new List<KeptCurve>();
            Load(PoseClip.Read(clip, frame, Rig, kept), kept, clip, frame, undo);
        }

        /// <summary>The avatar as it stands in the scene. The preview gives it back for the moment it is read.</summary>
        public void LoadScene() => Load(Stage.Unposed(Rig.CaptureScene), null, null, 0, "Scene Pose");

        public void LoadBind() => Load(Rig.BindPose(), null, null, 0, "Bind Pose");
        public void LoadTPose() => Load(Rig.TPose(), null, null, 0, "T-Pose");

        // ── Edits ──

        /// <summary>Turns a bone (avatar space): FK.</summary>
        public void Rotate(Link link, Quaternion rotation)
        {
            Begin("rotate" + link.Index, "Rotate " + link.Label);
            Put(link, rotation);
            Finish(SideOf(link), LimbOf(link));
        }

        /// <summary>
        /// Turns several joints, each by as much around itself on top of what the ones above it turn it. <paramref name="by"/>:
        /// since the drag began.
        /// </summary>
        public void Turn(IReadOnlyList<int> links, Quaternion by)
        {
            var picked = new List<int>();
            foreach (int index in links)
                if (index >= 0 && index < Rig.Links.Count) picked.Add(index);
            if (picked.Count == 0) return;
            // A link's index is higher than that of any above it.
            picked.Sort();
            var first = Rig.Links[picked[0]];
            bool one = picked.Count == 1;
            Begin("rotate" + string.Join(",", picked), one ? "Rotate " + first.Label : "Rotate Joints");
            int side = SideOf(first);
            foreach (int index in picked)
            {
                var link = Rig.Links[index];
                Put(link, by * link.Copy.rotation);
                if (SideOf(link) != side) side = -1;
            }
            Finish(side, one ? LimbOf(first) : -1);
        }

        private void Put(Link link, Quaternion rotation)
        {
            if (!link.IsHuman)
            {
                link.Copy.rotation = rotation;
                Pose.SetExtra(link.Path, link.Copy.localRotation.normalized);
                return;
            }
            if (Humanoid.IsEye(link.Bone)) Data.aimEyes = false;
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
                case HumanBodyBones.Spine: return Rig[HumanBodyBones.Chest] == null;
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
            Begin("move" + (int)bone, "Move " + Humanoid.Label(bone));
            int limbIndex = Humanoid.LimbOf(bone), side = Humanoid.SideOf(bone);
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
                    limbIndex = -1;
                }
                else if (bone == limb.Lower) Solver.Reach(Pose, limb, Rig[limb.End].position, Rig[limb.End].rotation, target);
                // Pinned, a hand or foot keeps its direction; free, it follows the limb.
                else Solver.Reach(Pose, limb, target, Data.pins[limbIndex].on ? Rig[bone].rotation : (Quaternion?)null);
            }
            Finish(side, limbIndex);
        }

        // ── The whole body ──

        /// <summary>Where the handle for the whole body sits: on the avatar's own ground, under the hips.</summary>
        public Vector3 BodyPoint => new Vector3(Rig.Hips.position.x, 0f, Rig.Hips.position.z);

        /// <summary>
        /// Moves and turns all of the body with its pins. <paramref name="to"/>: where <see cref="BodyPoint"/> goes;
        /// <paramref name="turn"/>: around it, since the drag began.
        /// </summary>
        public void MoveBody(Vector3 to, Quaternion turn)
        {
            Begin("body", "Move Body");
            Vector3 from = BodyPoint;
            Vector3 Go(Vector3 point) => to + turn * (point - from);
            var pins = Data.pins;
            for (int i = 0; i < 4; i++)
                if (pins[i].on) pins[i] = new Pin { on = true, position = Go(pins[i].position), rotation = turn * pins[i].rotation };
            Rig.Settle(Pose, Go(Rig.Hips.position), turn * Rig.Hips.rotation);
            Finish(-1, -1);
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
            Begin("point" + limb, limb < 2 ? "Elbow Direction" : "Knee Direction");
            if (PointerOf(limb, out var was))
            {
                Point(limb, angle);
                if (Stage.Symmetry && PointerOf(limb ^ 1, out var other)) Point(limb ^ 1, other.Angle - (angle - was.Angle));
            }
            // The pins stay where they are, and the sides are done.
            Finish(-1, -1);
        }

        private void Point(int limb, float angle)
        {
            var l = Humanoid.Limbs[limb];
            var pin = Data.pins[limb];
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

        public void SetMuscle(int muscle, float value)
        {
            Begin("muscle" + muscle, "Pose");
            Solver.SetMuscle(Pose, muscle, value);
            var bone = Humanoid.BoneOf(muscle);
            if (Humanoid.IsEye(bone)) Data.aimEyes = false;
            Finish(Humanoid.SideOf(muscle), Humanoid.LimbOf(bone));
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
            Begin("curl" + side + finger, "Finger");
            float change = value - Curl(_from, side, finger);
            for (int part = 0; part < 3; part++)
            {
                int m = Humanoid.FingerMuscle(side, finger, part);
                Pose.muscles[m] = Within(m, _from.muscles[m] - change);
            }
            FingersDone(side);
        }

        public float Spread(int side)
        {
            float sum = 0f;
            for (int finger = 1; finger < 5; finger++) sum += Pose.muscles[Humanoid.FingerMuscle(side, finger, 3)];
            return sum / 4f;
        }

        public void SetSpread(int side, float value)
        {
            Begin("spread" + side, "Finger Spread");
            float was = 0f;
            for (int finger = 1; finger < 5; finger++) was += _from.muscles[Humanoid.FingerMuscle(side, finger, 3)] / 4f;
            for (int finger = 1; finger < 5; finger++)
            {
                int m = Humanoid.FingerMuscle(side, finger, 3);
                Pose.muscles[m] = Within(m, _from.muscles[m] + value - was);
            }
            FingersDone(side);
        }

        public void SetHand(int side, int shape)
        {
            Stage.End();
            Begin("hand" + side, HandShapes.Names[shape]);
            var hand = HandShapes.Get(shape);
            for (int finger = 0; finger < 5; finger++)
                for (int part = 0; part < 4; part++)
                    Pose.muscles[Humanoid.FingerMuscle(side, finger, part)] = Stage.Limits ? Mathf.Clamp(hand[finger][part], -1f, 1f) : hand[finger][part];
            FingersDone(side);
            Stage.End();
        }

        /// <summary>The sliders stay within the muscle's range, but leave what was past it where it was.</summary>
        private float Within(int muscle, float value) => Mathf.Clamp(value, Mathf.Min(-1f, _from.muscles[muscle]), Mathf.Max(1f, _from.muscles[muscle]));

        private void FingersDone(int side)
        {
            Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            Finish(side, -1);
        }

        // ── Eyes ──

        /// <summary>Where the eyes' target is now, or null without one.</summary>
        public Vector3? EyePoint => Data.aimEyes ? Data.eyeTarget : (Vector3?)null;

        /// <summary>Whether the target is a free point, that <see cref="MoveEyeTarget"/> can move.</summary>
        public bool CanMoveEyePoint => Data.aimEyes;

        public Vector2 Gaze => PoseSolver.GazeOf(Pose);

        public void SetGaze(Vector2 way)
        {
            Begin("gaze", "Eyes");
            PoseSolver.Gaze(Pose, way);
            Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            Data.aimEyes = false;
            Finish(-1, -1);
        }

        /// <summary>A point in front of the eyes that they keep looking at, starting where they look now.</summary>
        public void SetAim(bool on)
        {
            Stage.End();
            Begin("aim", "Eye Target");
            Data.aimEyes = on;
            if (on) Data.eyeTarget = Solver.Look().GetPoint(0.6f * Rig.Scale);
            Finish(-1, -1);
            Stage.End();
            Stage.Select(this, on ? PoseStage.EyeTarget : PoseStage.Nothing);
        }

        public void MoveEyeTarget(Vector3 target)
        {
            Begin("eyeTarget", "Eye Target");
            Data.eyeTarget = target;
            Finish(-1, -1);
        }

        // ── Whole pose ──

        public void SetPin(int limb, bool on)
        {
            Stage.Record(on ? "Pin" : "Unpin");
            Stage.End();
            Rig.Set(Pose);
            if (on) Hold(limb);
            else Data.pins[limb].on = false;
            Stage.Show(this);
        }

        /// <summary>A hand's or foot's pin as it stands now, whatever it hangs on.</summary>
        public Pin PinOf(int limb) => Data.pins[limb];

        /// <summary>What a pin hangs on: a bone of this character or of another. False for a pin in free space.</summary>
        public bool HeldOn(int limb, out PoseActor on, out Link bone)
        {
            on = null;
            bone = null;
            return false;
        }

        /// <summary>Left ↔ right.</summary>
        public void Mirror()
        {
            Whole("Mirror", () =>
            {
                Rig.Set(Pose);
                Vector3 hips = Rig.Hips.position;
                Pose.Mirror();
                Rig.MirrorExtras(Pose);
                Rig.Set(Pose);
                // Mecanim's centre of mass isn't quite in the middle; the hips are.
                Rig.Settle(Pose, new Vector3(-hips.x, hips.y, hips.z), Rig.Hips.rotation);
                var pins = Data.pins;
                (pins[0].on, pins[1].on) = (pins[1].on, pins[0].on);
                (pins[2].on, pins[3].on) = (pins[3].on, pins[2].on);
                Data.eyeTarget.x = -Data.eyeTarget.x;
            });
        }

        public void CopySide(int from, Region region)
        {
            Whole(from == 0 ? "Copy Left to Right" : "Copy Right to Left", () =>
            {
                Rig.Set(Pose);
                for (int m = 0; m < Humanoid.MuscleCount; m++)
                    if (Humanoid.SideOf(m) == from && In(m, region)) Pose.muscles[Humanoid.Partner(m)] = Pose.muscles[m];
                Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            });
        }

        public void Reset(Region region)
        {
            Whole("Reset Pose", () =>
            {
                if (region == Region.All)
                {
                    Pose.CopyFrom(Data.start);
                    Data.aimEyes = false;
                    Rig.Set(Pose);
                    return;
                }
                Rig.Set(Pose);
                for (int m = 0; m < Humanoid.MuscleCount; m++)
                    if (In(m, region)) Pose.muscles[m] = Data.start.muscles[m];
                if (region == Region.Eyes) Data.aimEyes = false;
                Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            });
        }

        /// <summary>The selected bone as it was loaded.</summary>
        public void Reset(Link link)
        {
            Whole("Reset " + link.Label, () =>
            {
                if (link.Bone == HumanBodyBones.Hips)
                {
                    Rig.Set(Data.start);
                    Vector3 position = Rig.Hips.position;
                    Quaternion rotation = Rig.Hips.rotation;
                    Rig.Set(Pose);
                    Rig.Settle(Pose, position, rotation);
                    return;
                }
                if (!link.IsHuman)
                {
                    Pose.RemoveExtra(link.Path);
                    foreach (var extra in Data.start.extras)
                        if (extra.path == link.Path) Pose.SetExtra(extra.path, extra.rotation);
                    Rig.Set(Pose);
                    return;
                }
                Rig.Set(Pose);
                foreach (int m in Humanoid.MusclesOf(link.Bone)) Pose.muscles[m] = Data.start.muscles[m];
                if (Humanoid.IsEye(link.Bone)) Data.aimEyes = false;
                Rig.Settle(Pose, Rig.Hips.position, Rig.Hips.rotation);
            });
        }

        /// <summary>Lowers or lifts the avatar until its lowest sole is on the ground (the avatar's own height 0).</summary>
        public void Ground()
        {
            Whole("Ground", () =>
            {
                Rig.Set(Pose);
                Rig.Settle(Pose, Rig.Hips.position + Vector3.down * Rig.LowestSole(), Rig.Hips.rotation);
            });
        }

        /// <summary>An edit of the whole pose: the pins go along with it. <paramref name="edit"/> leaves the copy in the new pose.</summary>
        private void Whole(string name, Action edit)
        {
            Stage.Record(name);
            Stage.End();
            edit();
            HoldAll();
            if (Data.aimEyes) Solver.Aim(Pose, Data.eyeTarget);
            Data.edited = true;
            Stage.Show(this);
        }

        private static bool In(int muscle, Region region)
        {
            var bone = Humanoid.BoneOf(muscle);
            bool eye = Humanoid.IsEye(bone), finger = Humanoid.IsFinger(bone);
            int limb = Humanoid.LimbOf(bone);
            bool arm = limb == 0 || limb == 1 || bone == HumanBodyBones.LeftShoulder || bone == HumanBodyBones.RightShoulder;
            switch (region)
            {
                case Region.Torso: return !eye && !finger && limb < 0 && !arm;
                case Region.Arms: return arm;
                case Region.Hands: return finger;
                case Region.Legs: return limb >= 2;
                case Region.Eyes: return eye;
            }
            return true;
        }
    }
}
