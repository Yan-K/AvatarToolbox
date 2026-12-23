using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Poses into clips. The distances between avatars that stand apart go only into what is saved here, on request;
    /// <see cref="PoseClip.Write"/> knows nothing of them, and <see cref="PoseActorData.CanSend"/> tells whether a clip is free of
    /// them.
    /// </summary>
    internal sealed partial class PoseStage
    {
        /// <summary>Whether saving with the distances makes a difference: several characters whose avatars don't stand on one point.</summary>
        public bool HasDistances => _actors.Exists(IsApart);

        /// <summary>
        /// Saves a character's pose to a file, which is its clip from then on. <paramref name="distances"/>: with the distance of
        /// its avatar to the first character's in it, so that all are right to each other once their avatars stand on one point,
        /// in whatever scene. Never for Idle Master, which takes the avatars where they stand: there it would count twice. Null when
        /// the file can't be written; then the character stays as it is.
        /// </summary>
        public AnimationClip Save(PoseActor actor, string path, bool distances = false)
        {
            var data = actor.Data;
            bool apart = distances && IsApart(actor);
            var clip = PoseClip.Save(Write(actor, apart ? FromFirst(actor) : data.pose, null, PoseClip.FormatAt(path, PoseView.NewClips)), path);
            if (clip == null) return null;
            PoseClip.MarkDistances(clip, apart);
            actor.BeforeSaved();
            Doc.Wrote(clip, data.pose, apart, data);
            // What was mixed is the clip's now: it can't be cancelled any more behind it.
            actor.EndMix();
            return clip;
        }

        /// <summary>
        /// Saves only some parts of a character's pose, such as a hand, to a file: played over another animation the clip leaves the
        /// rest alone. The character's own clip stays the one it was, and what is unsaved stays unsaved. Null when there are no parts,
        /// or the file can't be written.
        /// </summary>
        public AnimationClip SaveParts(PoseActor actor, string path, PoseMask parts, bool distances = false)
        {
            if (parts == null || parts.IsEmpty) return null;
            bool apart = distances && IsApart(actor);
            var clip = PoseClip.Save(Write(actor, apart ? FromFirst(actor) : actor.Pose, parts, PoseClip.FormatAt(path, PoseView.NewClips)), path);
            if (clip == null) return null;
            apart &= parts.HipsPosition != 0f;
            PoseClip.MarkDistances(clip, apart);
            Doc.Wrote(clip, null, apart);
            Changed?.Invoke();
            return clip;
        }

        /// <summary>
        /// A character's pose as a clip that is in no file, for Idle Master: without the distances. The character's own clip stays the
        /// one it was, and what is unsaved stays unsaved. Always made like a new one, whatever it goes over in the file of what is
        /// sent (<see cref="PoseSent.Keep"/>).
        /// </summary>
        public AnimationClip Make(PoseActor actor)
        {
            var clip = Write(actor, actor.Data.pose, null, PoseView.NewClips);
            clip.name = actor.Data.clip != null ? actor.Data.clip.name : actor.Rig.Animator.name + " Pose";
            return clip;
        }

        /// <summary>
        /// The character stands as its clip says, which has the distance to the first one in it, but its avatar stands that far off
        /// already. Not once the pose was edited, or put right by <see cref="CountOnce"/>.
        /// </summary>
        public bool CountsTwice(PoseActor actor)
        {
            var data = actor.Data;
            return data.loaded && !data.edited && !data.apart && IsApart(actor) && PoseClip.HasDistances(data.clip);
        }

        /// <summary>Puts a character that <see cref="CountsTwice"/> where its clip has it: at that distance from the first character's avatar. Reset goes back to there too.</summary>
        public void CountOnce(PoseActor actor)
        {
            var data = actor.Data;
            var first = _actors[0].Rig.Animator.transform;
            float size = (actor.ToWorld(Vector3.up) - actor.ToWorld(Vector3.zero)).magnitude;
            // Read anew: a hand that holds on to another character was pulled there, too far away.
            actor.LoadClip(data.clip, data.frame, "Count Distance Once", pose =>
            {
                pose.bodyPosition = actor.ToAvatar(first.position + first.rotation * pose.bodyPosition * (size * actor.Rig.Scale)) / actor.Rig.Scale;
                pose.bodyRotation = actor.ToAvatar(first.rotation * pose.bodyRotation).normalized;
            });
            actor.Data.apart = true;
            Repaint();
        }

        private static AnimationClip Write(PoseActor actor, PoseData pose, PoseMask parts, PoseFormat format)
        {
            var clip = PoseClip.Write(pose, actor.Data.kept, actor.Rig, parts, format);
            actor.Rig.Set(actor.Pose);
            return clip;
        }

        private bool IsApart(PoseActor actor)
        {
            var first = _actors[0];
            if (actor == first || !actor.Rig.IsValid || !first.Rig.IsValid) return false;
            Transform a = first.Rig.Animator.transform, b = actor.Rig.Animator.transform;
            return (a.position - b.position).sqrMagnitude > 1e-10f || Quaternion.Angle(a.rotation, b.rotation) > 0.01f;
        }

        /// <summary>The pose for an avatar that stands right where the first character's does. Avatars keep their own sizes.</summary>
        private PoseData FromFirst(PoseActor actor)
        {
            var pose = actor.Pose.Clone();
            var first = _actors[0].Rig.Animator.transform;
            Vector3 body = actor.ToWorld(pose.bodyPosition * actor.Rig.Scale);
            float size = (actor.ToWorld(Vector3.up) - actor.ToWorld(Vector3.zero)).magnitude;
            var back = Quaternion.Inverse(first.rotation);
            pose.bodyPosition = back * (body - first.position) / (size * actor.Rig.Scale);
            pose.bodyRotation = (back * actor.ToWorld(pose.bodyRotation)).normalized;
            return pose;
        }
    }
}
