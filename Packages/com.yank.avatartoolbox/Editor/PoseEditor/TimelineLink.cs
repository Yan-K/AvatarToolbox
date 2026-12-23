#if YAT_TIMELINE
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using static YanK.PoseEditor.PoseText;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The Timeline's part of <see cref="AnimationLink"/>. The package is optional: YAT_TIMELINE is defined where it is installed
    /// (versionDefines in the .asmdef), and without it none of this is there. Only what is public in 1.7, 1.8 and 6.7 is used.
    /// </summary>
    internal static class TimelineLink
    {
        /// <summary>Seconds that make no difference: far less than a frame, far more than what adding up times is off by.</summary>
        private const double kSlack = 1e-6;

        /// <summary>The open one, or null.</summary>
        public static EditorWindow Window => TimelineEditor.GetWindow();
        public static bool IsWindow(EditorWindow window) => window is TimelineEditorWindow;

        static TimelineLink()
        {
            Selection.selectionChanged += () => s_picked = false;
            // Undo puts other clip objects in the tracks.
            Undo.undoRedoPerformed += () => s_picked = false;
        }

        /// <summary>
        /// The clip at the playhead, on a track that plays on this avatar: of the track that records, else one that is selected, else
        /// <paramref name="driven"/>, which an Animation window has open from the Timeline. That one comes first with
        /// <paramref name="drivenFirst"/>. A muted track counts like in Unity, after the others. A track that is to be recorded and has
        /// nothing on it yet counts too: Unity would make its clip with the first key.
        /// </summary>
        public static KeyTarget Find(Animator avatar, AnimationClip driven, bool drivenFirst)
        {
            var window = TimelineEditor.GetWindow();
            // In a Timeline inside another one, the inner one and its time.
            var director = TimelineEditor.inspectedDirector;
            var asset = TimelineEditor.inspectedAsset;
            if (window == null || director == null || asset == null) return null;
            Pick();
            double time = double.NaN;
            AnimationTrack onTrack = null;
            TimelineClip onPart = null;
            AnimationClip found = null;
            int best = int.MaxValue;
            foreach (var track in Tracks(asset))
            {
                if (track == null) continue;
                // Stays true when Pose Editor ends the Timeline's preview.
                bool isArmed = track.IsRecording();
                if (!isArmed && driven == null && s_parts.Count == 0 && s_tracks.Count == 0) continue;
                if (PlaysOn(director, track) != avatar) continue;
                // Not the director's, which is only the time shown while the Timeline previews.
                if (double.IsNaN(time)) time = window.playbackControls.GetCurrentTime();
                int muted = track.mutedInHierarchy ? 4 : 0;
                if (!track.inClipMode)
                {
                    // Selecting it selects its track.
                    var clip = track.infiniteClip;
                    if (clip == null && !(isArmed && CanMake(track))) continue;
                    int rank = clip == null ? kArmed : Rank(isArmed, s_tracks.Contains(track), clip, driven, drivenFirst);
                    if (rank < 0 || rank + muted >= best) continue;
                    (best, onTrack, onPart, found) = (rank + muted, track, null, clip);
                    continue;
                }
                foreach (var part in track.GetClips())
                {
                    if (time < part.start - kSlack || time > part.end + kSlack) continue;
                    var clip = part.animationClip;
                    if (clip == null) continue;
                    bool isPicked = s_parts.Contains(part.asset);
                    int rank = Rank(isArmed, isPicked, clip, driven, drivenFirst);
                    if (rank < 0) continue;
                    // Where two meet, the one that begins there. Where they blend, the selected one, else the earlier one, which Unity records into.
                    rank += muted + (time > part.end - kSlack ? 2 : 0) + (isPicked ? 0 : 1);
                    if (rank > best || rank == best && onPart != null && part.start >= onPart.start) continue;
                    (best, onTrack, onPart, found) = (rank, track, part, clip);
                }
            }
            if (onTrack == null) return null;
            // An infinite clip runs with the Timeline. The offset such a track has a field for isn't played by Unity either.
            double seconds = onPart == null ? time : onPart.ToLocalTimeUnbound(time);
            // A clip that loops starts over: beyond its first round it is still a second of the clip that is shown, and that is to be keyed.
            var round = onPart == null ? default : new ClipRound(seconds, RoundOf(onPart, found), onPart.ToLocalTimeUnbound(onPart.end));
            seconds = round.Within(seconds);
            string refusal = onTrack.lockedInHierarchy ? T("ypeKeyTrackLocked", "This Timeline track is locked.") : AnimationLink.Refusal(found != null ? (Object)found : onTrack);
            var source = new TrackSource(director, onTrack, onPart, round);
            return found != null ? new KeyTarget(source, found, seconds, refusal) : new KeyTarget(source, seconds, asset.editorSettings.frameRate, refusal);
        }

        /// <summary>The seconds after which the Timeline plays a clip again from its start; 0 = it doesn't, or the clip has no length yet and only gets one by its keys.</summary>
        private static double RoundOf(TimelineClip part, AnimationClip clip)
        {
            // By the Loop setting on the track, or where that leaves it to the clip by its own Loop Time.
            if ((part.clipCaps & ClipCaps.Looping) == 0 || clip.empty) return 0;
            // A whole number of frames is told more exactly by them: many rounds add up.
            double frames = clip.length * (double)clip.frameRate, whole = Math.Round(frames);
            return clip.frameRate > 0f && Math.Abs(frames - whole) < 1e-3 ? whole / clip.frameRate : clip.length;
        }

        /// <summary>Lower comes first; −1 = nothing points at it.</summary>
        private static int Rank(bool isArmed, bool isPicked, AnimationClip clip, AnimationClip driven, bool drivenFirst)
        {
            if (drivenFirst && clip == driven) return 0;
            return isArmed ? kArmed : isPicked ? 16 : clip == driven ? 24 : -1;
        }

        private const int kArmed = 8;

        /// <summary>Whether Unity would record on the track. It doesn't with the offsets of old Timelines (Auto), where it can't tell the avatar's place.</summary>
        private static bool CanMake(AnimationTrack track)
        {
            var above = track;
            while (above.isSubTrack && above.parent is AnimationTrack next) above = next;
            return above.trackOffset != TrackOffset.Auto && track.timelineAsset != null;
        }

        // ── The tracks ──

        private const double kLook = 0.1;
        private static readonly List<AnimationTrack> s_all = new List<AnimationTrack>();
        private static TimelineAsset s_asset;
        private static double s_allAt = double.NegativeInfinity;

        /// <summary>Those that animate, also inside groups, and the override tracks under them. Listed ten times a second.</summary>
        private static List<AnimationTrack> Tracks(TimelineAsset asset)
        {
            double now = EditorApplication.timeSinceStartup;
            if (asset == s_asset && now - s_allAt < kLook) return s_all;
            (s_asset, s_allAt) = (asset, now);
            s_all.Clear();
            for (int i = 0; i < asset.outputTrackCount; i++)
                if (asset.GetOutputTrack(i) is AnimationTrack track) Add(track);
            return s_all;
        }

        private static void Add(AnimationTrack track)
        {
            s_all.Add(track);
            foreach (var under in track.GetChildTracks())
                if (under is AnimationTrack over) Add(over);
        }

        private static Animator PlaysOn(PlayableDirector director, TrackAsset track)
        {
            // An override track plays on what the track above it is bound to.
            while (track.isSubTrack && track.parent is TrackAsset above) track = above;
            var bound = director.GetGenericBinding(track);
            if (bound is Animator animator) return animator;
            return bound is GameObject body && body != null ? body.GetComponent<Animator>() : null;
        }

        // ── The selection ──

        private static bool s_picked;
        /// <summary>The selected clips by their assets: the selection may have copies of the clips themselves.</summary>
        private static readonly HashSet<Object> s_parts = new HashSet<Object>();
        private static readonly HashSet<AnimationTrack> s_tracks = new HashSet<AnimationTrack>();

        private static void Pick()
        {
            if (s_picked) return;
            s_picked = true;
            s_parts.Clear();
            s_tracks.Clear();
            foreach (var part in TimelineEditor.selectedClips)
                if (part.asset != null) s_parts.Add(part.asset);
            foreach (var track in Selection.GetFiltered<AnimationTrack>(SelectionMode.Unfiltered)) s_tracks.Add(track);
        }

        // ── The Timeline's own preview afterwards ──

        // Its preview driver tells it from every other preview. Same name in 1.7, 1.8 and 6.7; without it nothing is done.
        private static readonly PropertyInfo s_preview = typeof(TimelineEditor).Assembly.GetType("UnityEditor.Timeline.WindowState")?.GetProperty("previewDriver", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        private static bool s_waits;

        /// <summary>
        /// Pose Editor ends the Timeline's preview but not the graph it plays, which goes on with the curves it was built with. So the
        /// first time the Timeline previews again by itself, it is told that its clips were changed, as it is after every change
        /// made in it. Not before: that would start its preview.
        /// </summary>
        private static void RebuildLater()
        {
            if (s_waits || s_preview == null) return;
            s_waits = true;
            EditorApplication.update += Rebuild;
        }

        private static void Rebuild()
        {
            if (TimelineEditor.GetWindow() != null)
            {
                if (!AnimationMode.InAnimationMode() || !(s_preview.GetValue(null) is AnimationModeDriver driver) || !AnimationMode.InAnimationMode(driver)) return;
                TimelineEditor.Refresh(RefreshReason.ContentsModified);
            }
            // One that is opened later builds a graph of its own.
            s_waits = false;
            EditorApplication.update -= Rebuild;
        }

        private sealed class TrackSource : IKeySource
        {
            private readonly PlayableDirector _director;
            private readonly AnimationTrack _track;
            /// <summary>Null on a track with an infinite clip.</summary>
            private readonly TimelineClip _part;
            /// <summary>The one of the part's clip that the playhead is in.</summary>
            private readonly ClipRound _round;
            private readonly Object _asset;

            public TrackSource(PlayableDirector director, AnimationTrack track, TimelineClip part, ClipRound round)
            {
                _director = director;
                _track = track;
                _part = part;
                _round = round;
                _asset = part?.asset;
            }

            /// <summary>
            /// When its time is moved without a preview, the Timeline before 6.7 still plays that moment on the scene's objects, and
            /// nobody puts them back. With Scene Preview off in its settings, and in Play Mode, every version does.
            /// </summary>
            public bool CanMove
            {
                get
                {
#if YAT_TIMELINE_6_7
                    var outer = TimelineEditor.masterAsset;
                    return _track != null && _director != null && TimelineEditor.inspectedDirector == _director && !Application.isPlaying
                        && outer != null && outer.editorSettings.scenePreview;
#else
                    return false;
#endif
                }
            }

            public void MoveTo(double seconds)
            {
                // Not off the clip: there it isn't what is at the playhead any more.
                double time = _part == null ? seconds : Math.Min(Math.Max((_round.At(seconds) - _part.clipIn) / _part.timeScale + _part.start, _part.start), _part.end);
                AnimationLink.WithoutPreview(() => TimelineEditor.GetWindow().playbackControls.SetCurrentTime(time));
                Repaint();
            }

            /// <summary>Like Unity's AnimationTrackRecorder for the first key: with the same name, and holding its first and last pose.</summary>
            public AnimationClip Make()
            {
                if (_track == null || _part != null || _track.inClipMode) return null;
                if (_track.infiniteClip != null) return _track.infiniteClip;
                Undo.RegisterCompleteObjectUndo(_track, "Key Pose");
                _track.CreateInfiniteClip(FreeName(_track));
                var clip = _track.infiniteClip;
                if (clip == null) return null;
                _track.infiniteClipPreExtrapolation = _track.infiniteClipPostExtrapolation = TimelineClip.ClipExtrapolation.Hold;
                EditorUtility.SetDirty(_track);
                return clip;
            }

            /// <summary>Like TimelineRecording.AddTrackOffset and AddClipOffset.</summary>
            public void Place(Animator avatar)
            {
                // With Apply Scene Offsets the Timeline takes the place from the scene each time it plays.
                if (_track == null || !CanMake(_track) || _track.trackOffset == TrackOffset.ApplySceneOffsets) return;
                bool moves = _track.trackOffset == TrackOffset.ApplyTransformOffsets;
                var back = moves ? Quaternion.Inverse(_track.rotation) : Quaternion.identity;
                var position = back * (avatar.transform.localPosition - (moves ? _track.position : Vector3.zero));
                var rotation = back * avatar.transform.localRotation;
                if (_part == null)
                {
                    Undo.RegisterCompleteObjectUndo(_track, "Key Pose");
                    _track.infiniteClipOffsetPosition = position;
                    _track.infiniteClipOffsetEulerAngles = rotation.eulerAngles;
                    EditorUtility.SetDirty(_track);
                }
                else if (_asset is AnimationPlayableAsset played)
                {
                    Undo.RegisterCompleteObjectUndo(played, "Key Pose");
                    played.position = position;
                    played.rotation = rotation;
                    EditorUtility.SetDirty(played);
                }
            }

            private static string FreeName(AnimationTrack track)
            {
                const string kRecorded = "Recorded";
                string path = AssetDatabase.GetAssetPath(track);
                if (string.IsNullOrEmpty(path)) return kRecorded;
                var names = new List<string>();
                foreach (var each in AssetDatabase.LoadAllAssetsAtPath(path))
                    if (each != null) names.Add(each.name);
                return ObjectNames.GetUniqueName(names.ToArray(), kRecorded);
            }

            public void Written()
            {
                Repaint();
                RebuildLater();
            }

            // Every other reason to refresh builds the Timeline's graph anew: see KeyTarget.Written.
            private static void Repaint() => TimelineEditor.Refresh(RefreshReason.WindowNeedsRedraw);

            public bool Same(IKeySource other) =>
                other is TrackSource source && source._director == _director && source._track == _track && source._asset == _asset;

            public bool SameWindow(IKeySource other) => other is TrackSource;
        }
    }
}
#endif
