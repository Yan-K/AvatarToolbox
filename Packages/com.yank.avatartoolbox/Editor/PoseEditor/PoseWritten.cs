using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>What a clip got when it was written from here.</summary>
    [Serializable]
    internal sealed class Writing
    {
        /// <summary>From the same count as <see cref="PoseActorData.source"/>: a pose with a higher one was loaded after this.</summary>
        public int number;
        /// <summary>The <see cref="PoseActorData.source"/> of the character that has the clip as its own since then; 0 = none has.</summary>
        public int source;
        public AnimationClip clip;
        /// <summary>With the distance to the first character in it.</summary>
        public bool apart;
        /// <summary>All of <see cref="pose"/> is in the clip; else it got only some parts of one.</summary>
        public bool whole;
        public PoseData pose = new PoseData();

        /// <summary>Whether the clip has this pose in it. Undo brings poses back to the last digit, so next to nothing is let pass: a small change is one too.</summary>
        public bool Holds(PoseData other)
        {
            if (!whole || pose.extras.Count != other.extras.Count) return false;
            for (int m = 0; m < pose.muscles.Length; m++)
                if (!IsSame(pose.muscles[m], other.muscles[m])) return false;
            for (int i = 0; i < 3; i++)
                if (!IsSame(pose.bodyPosition[i], other.bodyPosition[i])) return false;
            if (!IsSame(pose.bodyRotation, other.bodyRotation)) return false;
            for (int i = 0; i < pose.extras.Count; i++)
            {
                var extra = pose.extras[i];
                // Mostly they are in the same order.
                int at = other.extras[i].path == extra.path ? i : other.IndexOf(extra.path);
                if (at < 0 || !IsSame(extra.rotation, other.extras[at].rotation)) return false;
            }
            return true;
        }

        private static bool IsSame(float a, float b) => Mathf.Abs(a - b) <= 1e-5f;

        private static bool IsSame(Quaternion a, Quaternion b) => IsSame(a.x, b.x) && IsSame(a.y, b.y) && IsSame(a.z, b.z) && IsSame(a.w, b.w);
    }

    /// <summary>
    /// What was written to clips from here. Undo doesn't take a file back, so this is in no Undo step: it lies beside the
    /// document, which puts its characters right by it after each one (<see cref="PoseStageDocument.Settle"/>). A hidden asset
    /// like that, so it also outlives script reloads.
    /// </summary>
    internal sealed class PoseWritten : ScriptableObject
    {
        [SerializeField] private int _last;
        /// <summary>The oldest first.</summary>
        [SerializeField] private List<Writing> _writings = new List<Writing>();

        /// <summary>A number that was never given before. Out of Undo's reach too, or a pose loaded after it would get one that is taken.</summary>
        public int Next() => ++_last;

        public void Add(Writing writing)
        {
            _writings.Add(writing);
            for (int i = _writings.Count - 2; i >= 0; i--)
            {
                // Only the last one of each clip and of each character's pose is asked for. That also goes for a file that was
                // deleted: without it one from before would be taken for the last, and version control can bring the file back.
                var each = _writings[i];
                bool clip = _writings.FindIndex(i + 1, w => w.clip == each.clip) >= 0, source = each.source == 0 || _writings.FindIndex(i + 1, w => w.source == each.source) >= 0;
                if (clip && source) _writings.RemoveAt(i);
            }
        }

        /// <summary>
        /// What is in the clip of a pose now: the one it was saved to last, also if that was deleted since, or else
        /// <paramref name="clip"/>. Null when that wasn't written from here since the pose was loaded.
        /// </summary>
        public Writing Of(int source, AnimationClip clip)
        {
            var own = source != 0 ? _writings.FindLast(w => w.source == source) : null;
            if (own != null) clip = own.clip;
            else if (clip == null) return null;
            // Two that were deleted are still told apart.
            return _writings.FindLast(w => w.clip == clip && w.number > source);
        }
    }
}
