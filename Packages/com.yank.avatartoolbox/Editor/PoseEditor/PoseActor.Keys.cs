using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The clip and the frame that Unity's Animation window or Timeline is at for the character: its pose comes from there, and its keys go there (<see cref="PoseStage.Follow"/>).</summary>
    internal sealed partial class PoseActor
    {
        /// <summary>Found anew at every tick; null = neither window is at a clip for it.</summary>
        public KeyTarget Target { get; internal set; }

        /// <summary>What <see cref="Target"/> was at when it was looked at last, and how often its clip had been changed by then.</summary>
        private AnimationClip _seen;
        private KeyTarget _seenAt;
        private int _seenFrame, _seenChanges;
        /// <summary>It has a pose. One that was only just made doesn't.</summary>
        private bool _hasPose;
        /// <summary>The pose from before the changes that were saved to a clip, which may be another one than <see cref="_seen"/>; good while <see cref="_wasSaved"/> is on.</summary>
        private readonly PoseData _unsaved = new PoseData();
        private bool _wasSaved;
        /// <summary>An Undo step has what is unsaved, from before it went along with others.</summary>
        private bool _isKept;

        /// <summary>The pose is the clip's, with nothing that isn't keyed.</summary>
        internal bool IsFollowing => _hasPose && Target != null && Target.Clip != null && !Data.edited;

        /// <summary>The clip is there for something else than a pose, such as an expression. An empty one may become anything.</summary>
        internal bool IsAtOther { get; private set; }

        /// <summary>It has changes of the user's that no Undo step would bring back if it went along with others now.</summary>
        internal bool IsUnkept => Data.edited && !_isKept;

        /// <summary>What there is now needs no reading: the pose here is right for it, or is to stay in its place.</summary>
        internal void See() => See(Target != null ? Target.Clip : null, Target != null ? Target.Frame : 0);

        private void See(AnimationClip clip, int frame)
        {
            (_seen, _seenAt, _seenFrame, _seenChanges) = (clip, Target, frame, clip != null ? EditorUtility.GetDirtyCount(clip) : 0);
            _hasPose = clip != null && PoseClip.HasPose(clip);
            IsAtOther = clip != null && !_hasPose && !clip.empty;
            if (clip != null && Data.clip == clip) Data.keyed = true;
        }

        /// <summary>After an Undo, which may have changed the clip and the pose. One that isn't keyed stays, on the frame the windows are at now; else the clip has the right one.</summary>
        internal void Reconsider()
        {
            See();
            _wasSaved = false;
            _isKept = !Data.edited;
            if (!Data.edited) _seenChanges = -1;
        }

        /// <summary>
        /// Whether the clip's pose is to be shown: its time was moved, it was changed, or it has only just come, which goes for one in
        /// another window too. What isn't keyed is only given up when the time is moved. A clip without a pose changes nothing: the
        /// character goes on from the one it has.
        /// </summary>
        internal bool Moves()
        {
            var clip = Target != null ? Target.Clip : null;
            bool came = _seen == null || Target != null && !Target.SameWindow(_seenAt), moved = !came && (clip != _seen || Target.Frame != _seenFrame);
            if (clip != null && !came && !moved && EditorUtility.GetDirtyCount(clip) == _seenChanges) return false;
            See();
            return _hasPose && (moved || !Data.edited);
        }

        /// <summary>The user has changed it.</summary>
        internal void Unkeep() => _isKept = false;

        /// <summary>
        /// A hand or foot of it is about to go along with others that took the poses of their clips: the pose it comes to is in no clip.
        /// <paramref name="kept"/>: an Undo step has the one it leaves.
        /// </summary>
        internal void GoesAlong(bool kept)
        {
            var data = Data;
            _isKept |= kept || !data.edited;
            if (data.edited) return;
            data.saved.CopyFrom(data.pose);
            data.edited = true;
        }

        /// <summary>
        /// Its pose is about to be saved to a clip. Nothing is unsaved then, and what waits for that goes by it: a window that is
        /// closed, or Idle Master. Whether it is also what <see cref="Target"/> has is looked at with the next update (<see cref="IsOffClip"/>).
        /// </summary>
        internal void BeforeSaved()
        {
            if (!_hasPose || !Data.edited) return;
            _unsaved.CopyFrom(Data.saved);
            _wasSaved = true;
        }

        /// <summary>Once after it was saved: whether it still isn't keyed, for the clip that is animated has another pose. Then it counts as unsaved again.</summary>
        internal bool IsOffClip()
        {
            if (!_wasSaved) return false;
            _wasSaved = false;
            if (Data.edited || IsKeyed(_unsaved) != false) return false;
            Data.saved.CopyFrom(_unsaved);
            Data.edited = true;
            return true;
        }

        /// <summary>
        /// Whether the clip it was at last has its pose at the frame, but for rounding, and for what turns by itself while the eyes
        /// follow something. Null without a clip that has one. <paramref name="before"/>: what of the body the clip has nothing of is to
        /// be as in this pose.
        /// </summary>
        private bool? IsKeyed(PoseData before)
        {
            if (!_hasPose || _seen == null) return null;
            var kept = new List<KeptCurve>();
            var found = new PoseMask();
            var pose = PoseClip.Read(_seen, _seenFrame, Rig, kept, found);
            if (!found.IsWhole) Complete(pose, found, kept, before);
            if (Data.aimEyes || Pose.IsLed)
            {
                // The body's middle moves with the head, the hips don't.
                Rig.Set(pose);
                Vector3 hips = Rig.Hips.position;
                Quaternion turn = Rig.Hips.rotation;
                for (int m = 0; m < Humanoid.MuscleCount; m++)
                    if (IsLedAside(m)) pose.muscles[m] = Pose.muscles[m];
                Rig.Settle(pose, hips, turn);
            }
            Rig.Set(Pose);
            return IsIn(pose);
        }

        /// <summary>
        /// Takes the pose its clip has at the frame. No Undo step, and nothing is kept for Bring Back. What of the body the clip has
        /// nothing of stays, but for what wasn't keyed. So does what the eyes look at, which isn't the clip's either: they are still to
        /// be turned there. Nothing shows it yet. False when it is in that pose already.
        /// </summary>
        internal bool Follow()
        {
            var data = Data;
            var clip = Target.Clip;
            bool given = data.edited, own = data.own && data.clip == clip;
            if (given) data.pose.CopyFrom(data.saved);
            var kept = new List<KeptCurve>();
            var found = new PoseMask();
            var pose = PoseClip.Read(clip, Target.Frame, Rig, kept, found);
            if (!found.IsWhole) Complete(pose, found, kept);
            if (!given && data.clip == clip && data.frame == Target.Frame && PoseClip.Agrees(data.pose, pose, Rig, IsLedAside))
            {
                // Its mix, its start, its pins and what its eyes look at are still good.
                data.kept.Clear();
                data.kept.AddRange(kept);
                return false;
            }
            Stage.TakesAlong(this);
            bool aims = data.aimEyes;
            Put(pose, kept, clip, Target.Frame);
            data.aimEyes = aims;
            data.own = own;
            data.keyed = true;
            return true;
        }

        private bool IsLedAside(int muscle) => Data.aimEyes && Humanoid.IsEye(Humanoid.BoneOf(muscle)) || Data.pose.IsLed && System.Array.IndexOf(PoseSolver.LedMuscles, muscle) >= 0;

        /// <summary>Its pins hold on where its hands and feet are now, also on another character that has moved.</summary>
        internal void HoldAll()
        {
            Rig.Set(Pose);
            Prepare(-1, kLimbs);
            SolvePins();
        }

        /// <summary>
        /// Writes its pose to <see cref="Target"/>: all of it, or what differs from the clip. Within an Undo step of the stage; nothing
        /// is unsaved then.
        /// </summary>
        internal void Key(bool whole)
        {
            var data = Data;
            var target = Target;
            bool isNew = target.IsNew, other = IsAtOther;
            var clip = target.Make();
            if (clip == null) return;
            // Without this Redo would give back the pose as it was before the clip was made: not keyed.
            if (isNew) Undo.RegisterCompleteObjectUndo(Stage.Doc, "Key Pose");
            bool placed = PoseClip.PlacesBody(clip);
            bool wrote = PoseClip.Key(clip, target.Frame, Rig, data.pose, data.edited ? data.saved : data.pose, whole);
            if (wrote && !placed && PoseClip.PlacesBody(clip)) target.Place(Rig.Animator);
            // A pose of its own, like one that was loaded: what was written over other clips from here says nothing of it.
            data.source = Stage.Doc.NextNumber();
            data.writing = 0;
            data.own &= data.clip == clip;
            data.clip = clip;
            data.frame = target.Frame;
            data.apart = false;
            data.keyed = true;
            data.edited = false;
            // What it was before the mix isn't what the clip has any more.
            if (data.mix.on) data.mix.edited = data.mix.Shows;
            See(clip, target.Frame);
            // What it was there for, such as an expression, was never read: the next update does, or saving would leave it out.
            if (other) _seenChanges = -1;
            if (wrote) target.Written();
        }
    }
}
