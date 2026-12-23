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
        private int _seenFrame, _seenChanges;
        /// <summary>It has a pose. One that was only just made doesn't.</summary>
        private bool _hasPose;

        /// <summary>The pose is the clip's, with nothing that isn't keyed.</summary>
        internal bool IsFollowing => _hasPose && Target != null && Target.Clip != null && !Data.edited;

        /// <summary>What there is now needs no reading: the pose here is right for it, or is to stay in its place.</summary>
        internal void See() => See(Target != null ? Target.Clip : null, Target != null ? Target.Frame : 0);

        private void See(AnimationClip clip, int frame) => (_seen, _seenFrame, _seenChanges) = (clip, frame, clip != null ? EditorUtility.GetDirtyCount(clip) : 0);

        /// <summary>After an Undo, which may have changed the clip and the pose. One that isn't keyed stays, on the frame the windows are at now; else the clip has the right one.</summary>
        internal void Reconsider()
        {
            See();
            if (!Data.edited) _seenChanges = -1;
        }

        /// <summary>
        /// Whether the clip's pose is to be shown: its time was moved, it was changed, or it has only just come. What isn't keyed is
        /// only given up when the time is moved. A clip without a pose changes nothing: the character goes on from the one it has.
        /// </summary>
        internal bool Moves()
        {
            var clip = Target != null ? Target.Clip : null;
            bool came = _seen == null, moved = !came && (clip != _seen || Target.Frame != _seenFrame);
            if (clip != null && !came && !moved && EditorUtility.GetDirtyCount(clip) == _seenChanges) return false;
            See();
            if (clip != null && Data.clip == clip) Data.keyed = true;
            _hasPose = clip != null && PoseClip.HasPose(clip);
            return _hasPose && (moved || !Data.edited);
        }

        /// <summary>
        /// Takes the pose its clip has at the frame. No Undo step, and nothing is kept for Bring Back. What of the body the clip has
        /// nothing of stays, but for what wasn't keyed. Nothing shows it yet. False when it is in that pose already.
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
            if (!given && data.clip == clip && data.frame == Target.Frame && PoseClip.Agrees(data.pose, pose, IsLedAside))
            {
                // Its mix, its start, its pins and what its eyes look at are still good.
                data.kept.Clear();
                data.kept.AddRange(kept);
                return false;
            }
            Put(pose, kept, clip, Target.Frame);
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
            var clip = target.Make();
            if (clip == null) return;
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
            _hasPose = true;
            if (wrote) target.Written();
        }
    }
}
