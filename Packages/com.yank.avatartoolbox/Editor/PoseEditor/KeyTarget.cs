using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>What a <see cref="KeyTarget"/> was found in: an Animation window, or a track of the Timeline.</summary>
    internal interface IKeySource
    {
        bool CanMove { get; }
        /// <summary>To this second of the clip, or as near as it can be shown there.</summary>
        void MoveTo(double seconds);
        /// <summary>See <see cref="KeyTarget.Make"/>.</summary>
        AnimationClip Make();
        /// <summary>See <see cref="KeyTarget.Place"/>.</summary>
        void Place(Animator avatar);
        /// <summary>See <see cref="KeyTarget.Written"/>.</summary>
        void Written();
        bool Same(IKeySource other);
    }

    /// <summary>Where the keys of one avatar go: the clip and the frame that Unity's Animation window or Timeline shows for it.</summary>
    internal sealed class KeyTarget
    {
        private readonly IKeySource _source;

        /// <summary>Null when <see cref="IsNew"/>, and once it was deleted.</summary>
        public AnimationClip Clip { get; }
        /// <summary>A track of the Timeline that is to be recorded and has no clip yet: the first key makes it one (<see cref="Make"/>).</summary>
        public bool IsNew { get; }
        /// <summary>In the clip, at its own frame rate.</summary>
        public int Frame { get; }
        /// <summary>Null = keys can be written; else why not, translated.</summary>
        public string Refusal { get; }
        public bool CanSetFrame => Clip != null && _source.CanMove;
        public bool CanKey => Refusal == null && (IsNew || Clip != null);

        /// <param name="seconds">In the clip.</param>
        public KeyTarget(IKeySource source, AnimationClip clip, double seconds, string refusal) : this(source, seconds, Rate(clip), refusal)
        {
            Clip = clip;
            IsNew = false;
        }

        /// <summary>Without a clip yet. <paramref name="rate"/>: the frame rate it is going to have.</summary>
        public KeyTarget(IKeySource source, double seconds, double rate, string refusal)
        {
            _source = source;
            IsNew = true;
            Frame = Mathf.Max(0, Mathf.RoundToInt((float)(seconds * rate)));
            Refusal = refusal;
        }

        private static float Rate(AnimationClip clip) => clip.frameRate > 0f ? clip.frameRate : 60f;

        /// <summary>Moves the time of the Animation window or the Timeline. Neither begins to preview, and nothing in the scene changes.</summary>
        public void SetFrame(int frame)
        {
            if (CanSetFrame) _source.MoveTo(Mathf.Max(0, frame) / (double)Rate(Clip));
        }

        /// <summary>The clip for the first key of a track that has none, as Unity makes it when it records there. In the Undo step under way. Null when it can't be made.</summary>
        public AnimationClip Make() => IsNew ? _source.Make() : Clip;

        /// <summary>
        /// The clip has the place of the body since this key, and had none before. A Timeline counts that from where its track stands,
        /// so as when Unity records it is told where the avatar does, or it would play somewhere else. In the Undo step under way.
        /// </summary>
        public void Place(Animator avatar) => _source.Place(avatar);

        /// <summary>
        /// After keys were written, to show them. Setting curves already tells Unity's windows to read the clip again; this only draws
        /// them. More must not be asked of the Timeline now: anything that rebuilds it starts its preview, or poses the scene without one.
        /// </summary>
        public void Written() => _source.Written();

        /// <summary>The same clip in the same place, whatever the frame.</summary>
        public bool Same(KeyTarget other) => other != null && IsNew == other.IsNew && Clip == other.Clip && _source.Same(other._source);
    }
}
