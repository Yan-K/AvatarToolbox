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
        /// <summary>The extra bones the source doesn't list are known to stand as in the scene there, but for those in <see cref="unknown"/>.</summary>
        public bool rests;
        public List<string> unknown = new List<string>();

        public void CopyFrom(PoseGoal other)
        {
            pose.CopyFrom(other.pose);
            has.CopyFrom(other.has);
            (hips, hipsTurn, rests) = (other.hips, other.hipsTurn, other.rests);
            unknown.Clear();
            unknown.AddRange(other.unknown);
        }
    }

    /// <summary>One source of a mix, and how much of it.</summary>
    [Serializable]
    internal sealed class MixLayer
    {
        public SourceTag tag;
        public bool mirrored;
        /// <summary>How much of the source the parts get, times how much each of them does.</summary>
        public float weight = 1f;
        public PoseMask strength = new PoseMask();
        /// <summary>The source as it is, and mirrored if that is on.</summary>
        public PoseGoal source = new PoseGoal(), goal = new PoseGoal();

        /// <summary>Whether anything of it can be in the pose.</summary>
        public bool Shows => weight != 0f && !strength.IsEmpty;

        public void CopyFrom(MixLayer other)
        {
            (tag, mirrored, weight) = (other.tag, other.mirrored, other.weight);
            strength.CopyFrom(other.strength);
            source.CopyFrom(other.source);
            goal.CopyFrom(other.goal);
        }
    }

    /// <summary>A mix under way. It is part of the document, so that Undo takes its sources and strengths back together with the pose.</summary>
    [Serializable]
    internal sealed class PoseMix
    {
        public bool on;
        /// <summary>One after the other: each goes on from what the ones before it have made, so the last one has the last word.</summary>
        public List<MixLayer> layers = new List<MixLayer>();
        /// <summary>What the character was like when it began. Every change of the mix is worked out from this.</summary>
        public PoseData from = new PoseData();
        public Vector3 hips;
        public Quaternion hipsTurn = Quaternion.identity;
        public Pin[] pins = new Pin[4];
        public bool aimEyes, gazed, edited;

        public bool Shows
        {
            get
            {
                foreach (var layer in layers)
                    if (layer.Shows) return true;
                return false;
            }
        }

        /// <summary>It is over, whatever became of the pose.</summary>
        public void End()
        {
            on = false;
            layers.Clear();
        }

        public void CopyFrom(PoseMix other)
        {
            (on, hips, hipsTurn, aimEyes, gazed, edited) = (other.on, other.hips, other.hipsTurn, other.aimEyes, other.gazed, other.edited);
            from.CopyFrom(other.from);
            Array.Copy(other.pins, pins, 4);
            // Never the other one's own: each changes by itself from then on.
            while (layers.Count > other.layers.Count) layers.RemoveAt(layers.Count - 1);
            while (layers.Count < other.layers.Count) layers.Add(new MixLayer());
            for (int i = 0; i < layers.Count; i++) layers[i].CopyFrom(other.layers[i]);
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
        public int source, frame;
        public bool own, keyed, aimEyes, gazed;

        public void Take(PoseActorData data)
        {
            on = true;
            Copy(data.pose, pose, data.start, start, data.kept, kept, data.pins, pins);
            (source, clip, frame, own, keyed, aimEyes, gazed) = (data.source, data.clip, data.frame, data.own, data.keyed, data.aimEyes, data.gazed);
        }

        public void GiveTo(PoseActorData data)
        {
            on = false;
            Copy(pose, data.pose, start, data.start, kept, data.kept, pins, data.pins);
            (data.source, data.writing, data.clip, data.frame, data.own, data.keyed, data.aimEyes, data.gazed) = (source, 0, clip, frame, own, keyed, aimEyes, gazed);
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
