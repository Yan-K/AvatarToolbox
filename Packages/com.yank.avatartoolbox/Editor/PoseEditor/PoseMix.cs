using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The poses a character always has at hand: what Reset goes back to, and some of what can be mixed in.</summary>
    internal enum PoseOrigin { Start, TPose, BindPose, Scene }

    internal enum SourceKind { Other, Start, TPose, BindPose, Scene, Clip, Character, Copied }

    /// <summary>Which source it was: the mix keeps that, for the window to show the right one after Undo or a script reload.</summary>
    [Serializable]
    internal struct SourceTag
    {
        public SourceKind kind;
        /// <summary>Of a clip.</summary>
        public AnimationClip clip;
        public int frame;
        /// <summary>The id of the other character.</summary>
        public int actor;
    }

    /// <summary>A pose that parts are taken from: to mix them in, to paste them or to reset to them.</summary>
    internal sealed class PoseSource
    {
        public SourceTag Tag;
        public readonly PoseData Pose;
        /// <summary>What of the pose the source tells. The rest of it changes nothing.</summary>
        public readonly PoseMask Has;
        /// <summary>Whether an extra bone (by its path) that the pose doesn't list is known to stand as in the scene.</summary>
        public readonly Predicate<string> Rests;

        public PoseSource(PoseData pose, PoseMask has, Predicate<string> rests)
        {
            Pose = pose;
            Has = has;
            Rests = rests;
        }

        /// <summary>One of the character's own.</summary>
        public static PoseSource Of(PoseActor actor, PoseOrigin origin)
        {
            if (actor.Rig.Animator == null) return null;
            PoseData pose;
            switch (origin)
            {
                case PoseOrigin.TPose: pose = actor.Rig.TPose(); break;
                case PoseOrigin.BindPose: pose = actor.Rig.BindPose(); break;
                case PoseOrigin.Scene: pose = actor.Stage.Unposed(actor.Rig.CaptureScene); break;
                default: pose = actor.Data.start.Clone(); break;
            }
            // Reading them moved the copy.
            actor.Rig.Set(actor.Pose);
            return new PoseSource(pose, PoseMask.All, path => true) { Tag = new SourceTag { kind = SourceKind.Start + (int)origin } };
        }

        /// <summary>The pose another character is in now; null when it is gone.</summary>
        public static PoseSource Of(PoseActor other)
        {
            if (other == null || other.Rig.Animator == null || other.Stage.Find(other.Id) != other) return null;
            return new PoseSource(other.Pose.Clone(), PoseMask.All, path => other.Rig.Find(path) != null) { Tag = new SourceTag { kind = SourceKind.Character, actor = other.Id } };
        }

        /// <summary>A frame of a clip, for a character. What the clip has no curves of changes nothing; null when that is all of the pose.</summary>
        public static PoseSource Of(PoseActor actor, AnimationClip clip, int frame = 0)
        {
            if (clip == null) return null;
            var has = new PoseMask();
            var pose = PoseClip.Read(clip, frame, actor.Rig, new List<KeptCurve>(), has);
            actor.Rig.Set(actor.Pose);
            return has.IsEmpty ? null : new PoseSource(pose, has, path => false) { Tag = new SourceTag { kind = SourceKind.Clip, clip = clip, frame = frame } };
        }
    }

    /// <summary>A source made ready for a character: mirrored if asked, with the hips where its avatar has them in it.</summary>
    [Serializable]
    internal sealed class PoseGoal
    {
        public PoseData pose = new PoseData();
        public PoseMask has = new PoseMask();
        public Vector3 hips;
        public Quaternion hipsTurn = Quaternion.identity;
        /// <summary>The extra bones after this many are those the source doesn't list, but is known to have as in the scene.</summary>
        public int listed;

        public void CopyFrom(PoseGoal other)
        {
            pose.CopyFrom(other.pose);
            has.CopyFrom(other.has);
            (hips, hipsTurn, listed) = (other.hips, other.hipsTurn, other.listed);
        }
    }

    /// <summary>A mix under way. It is part of the document, so that Undo takes the strengths back together with the pose.</summary>
    [Serializable]
    internal sealed class PoseMix
    {
        public bool on, mirrored;
        public PoseMask strength = new PoseMask();
        /// <summary>What the character was like when it began. Every strength is worked out from this.</summary>
        public PoseData from = new PoseData();
        public Vector3 hips;
        public Quaternion hipsTurn = Quaternion.identity;
        public Pin[] pins = new Pin[4];
        public bool aimEyes, edited;
        /// <summary>The source as it is, and mirrored if that is on.</summary>
        public PoseGoal source = new PoseGoal(), goal = new PoseGoal();
        public SourceTag tag;

        public void CopyFrom(PoseMix other)
        {
            (on, mirrored, hips, hipsTurn, aimEyes, edited, tag) = (other.on, other.mirrored, other.hips, other.hipsTurn, other.aimEyes, other.edited, other.tag);
            strength.CopyFrom(other.strength);
            from.CopyFrom(other.from);
            Array.Copy(other.pins, pins, 4);
            source.CopyFrom(other.source);
            goal.CopyFrom(other.goal);
        }
    }

    /// <summary>The unsaved pose that another one was loaded over, until the next edit.</summary>
    [Serializable]
    internal sealed class LostPose
    {
        public bool on;
        public PoseData pose = new PoseData(), start = new PoseData();
        public List<KeptCurve> kept = new List<KeptCurve>();
        public Pin[] pins = new Pin[4];
        public AnimationClip clip;
        public int frame;
        public bool own, aimEyes;

        public void Take(PoseActorData data)
        {
            on = true;
            Copy(data.pose, pose, data.start, start, data.kept, kept, data.pins, pins);
            (clip, frame, own, aimEyes) = (data.clip, data.frame, data.own, data.aimEyes);
        }

        public void GiveTo(PoseActorData data)
        {
            on = false;
            Copy(pose, data.pose, start, data.start, kept, data.kept, pins, data.pins);
            (data.clip, data.frame, data.own, data.aimEyes) = (clip, frame, own, aimEyes);
            data.edited = true;
        }

        private static void Copy(PoseData pose, PoseData toPose, PoseData start, PoseData toStart, List<KeptCurve> kept, List<KeptCurve> toKept, Pin[] pins, Pin[] toPins)
        {
            toPose.CopyFrom(pose);
            toStart.CopyFrom(start);
            toKept.Clear();
            toKept.AddRange(kept);
            Array.Copy(pins, toPins, 4);
        }
    }
}
