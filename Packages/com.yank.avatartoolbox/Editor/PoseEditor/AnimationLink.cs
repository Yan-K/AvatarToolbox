using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.VersionControl;
using UnityEngine;
using static YanK.PoseEditor.PoseText;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>What a <see cref="KeyTarget"/> was found in: an Animation window, or a track of the Timeline.</summary>
    internal interface IKeySource
    {
        bool CanMove { get; }
        /// <summary>To this second of the clip, or as near as it can be shown there.</summary>
        void MoveTo(double seconds);
        void Repaint();
        bool Same(IKeySource other);
    }

    /// <summary>Where the keys of one avatar go: the clip and the frame that Unity's Animation window or Timeline shows for it.</summary>
    internal sealed class KeyTarget
    {
        private readonly IKeySource _source;

        /// <summary>Never null.</summary>
        public AnimationClip Clip { get; }
        /// <summary>In the clip, at its own frame rate.</summary>
        public int Frame { get; }
        /// <summary>Null = keys can be written; else why not, translated.</summary>
        public string Refusal { get; }
        public bool CanSetFrame => _source.CanMove;

        /// <param name="seconds">In the clip.</param>
        public KeyTarget(IKeySource source, AnimationClip clip, double seconds, string refusal)
        {
            _source = source;
            Clip = clip;
            Frame = Mathf.Max(0, Mathf.RoundToInt((float)(seconds * Rate(clip))));
            Refusal = refusal;
        }

        private static float Rate(AnimationClip clip) => clip.frameRate > 0f ? clip.frameRate : 60f;

        /// <summary>Moves the time of the Animation window or the Timeline. Neither begins to preview, and nothing in the scene changes.</summary>
        public void SetFrame(int frame)
        {
            if (Clip != null && CanSetFrame) _source.MoveTo(Mathf.Max(0, frame) / (double)Rate(Clip));
        }

        /// <summary>
        /// After keys were written, to show them. Setting curves already tells Unity's windows to read the clip again; this only draws
        /// them. More must not be asked of the Timeline: anything that rebuilds it starts its preview, or poses the scene without one.
        /// </summary>
        public void Written() => _source.Repaint();

        /// <summary>The same clip in the same place, whatever the frame.</summary>
        public bool Same(KeyTarget other) => other != null && Clip == other.Clip && _source.Same(other._source);
    }

    /// <summary>
    /// What Unity's Animation window and Timeline are at. Only looks: it opens no window, and changes nothing in the ones there are.
    /// </summary>
    internal static class AnimationLink
    {
        private const BindingFlags kAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        // Unity doesn't tell which object a window is at, or that the Timeline drives it. Same names in 2022.3, 6000.0 and 6000.7.
        private static readonly PropertyInfo s_state = typeof(AnimationWindow).GetProperty("state", kAny);
        private static readonly PropertyInfo s_root = s_state?.PropertyType.GetProperty("activeRootGameObject", kAny);
        private static readonly FieldInfo s_driven = s_state?.PropertyType.GetField("linkedWithSequencer", kAny);
        private static readonly Func<List<AnimationWindow>> s_all = AllWindows();

        private static Func<List<AnimationWindow>> AllWindows()
        {
            var method = typeof(AnimationWindow).GetMethod("GetAllAnimationWindows", kAny, null, Type.EmptyTypes, null);
            return method == null || !method.IsStatic ? null : Delegate.CreateDelegate(typeof(Func<List<AnimationWindow>>), method, false) as Func<List<AnimationWindow>>;
        }

        /// <summary>
        /// Where this avatar's keys go now; null = nowhere. For every editor tick. With several places, the window that had the
        /// focus last counts.
        /// </summary>
        public static KeyTarget Find(Animator avatar)
        {
            if (avatar == null) return null;
            NoteFocus();
            AnimationWindow window = null;
            AnimationClip clip = null;
            int age = int.MaxValue;
#if YAT_TIMELINE
            AnimationClip driven = null;
            int drivenAge = int.MaxValue;
#endif
            var windows = Windows();
            for (int i = 0; i < windows.Count; i++)
            {
                var each = windows[i];
                if (each == null) continue;
                var its = ClipIn(each, avatar, out bool isDriven);
                if (its == null) continue;
                int itsAge = Age(each);
#if YAT_TIMELINE
                // The Timeline moves this one, and knows better: here a time before the clip reads as its first frame.
                if (isDriven)
                {
                    if (driven == null || itsAge < drivenAge) (driven, drivenAge) = (its, itsAge);
                    continue;
                }
#endif
                if (window == null || itsAge < age) (window, clip, age) = (each, its, itsAge);
            }
#if YAT_TIMELINE
            int timelineAge = Age(TimelineLink.Window);
            var target = TimelineLink.Find(avatar, driven, drivenAge < timelineAge);
            timelineAge = Mathf.Min(timelineAge, drivenAge);
            if (target != null && (window == null || (timelineAge >= kNever && age >= kNever ? SessionState.GetBool(kTimelineLast, true) : timelineAge < age))) return target;
#endif
            return window == null ? null : new KeyTarget(new WindowSource(window), clip, window.time, Refusal(clip));
        }

        // ── The Animation windows ──

        private const double kLook = 1;
        private static readonly List<AnimationWindow> s_found = new List<AnimationWindow>();
        private static double s_foundAt = double.NegativeInfinity;

        /// <summary>Those that are open, also behind other tabs. Unity's own list; without it they are searched for once a second.</summary>
        private static List<AnimationWindow> Windows()
        {
            if (s_all != null) return s_all();
            double now = EditorApplication.timeSinceStartup;
            if (now - s_foundAt < kLook) return s_found;
            s_foundAt = now;
            s_found.Clear();
            s_found.AddRange(Resources.FindObjectsOfTypeAll<AnimationWindow>());
            return s_found;
        }

        /// <summary>The clip the window has open, if this Animator is what it animates there; else null.</summary>
        private static AnimationClip ClipIn(AnimationWindow window, Animator avatar, out bool driven)
        {
            driven = false;
            try
            {
                var clip = window.animationClip;
                // A legacy clip is played by an Animation component on the same object, not by the Animator.
                if (clip == null || clip.legacy) return null;
                if (s_root == null) return Plays(avatar, clip) ? clip : null;
                object state = s_state.GetValue(window);
                if (state == null || s_root.GetValue(state) as GameObject != avatar.gameObject) return null;
                driven = s_driven != null && s_driven.GetValue(state) is true;
                return clip;
            }
            catch (Exception)
            {
                // One that is only just opening or closing has nothing yet. Asked at every tick, so nothing is logged.
                return null;
            }
        }

        private static readonly Dictionary<Animator, (AnimationClip clip, bool plays, double at)> s_plays = new Dictionary<Animator, (AnimationClip, bool, double)>();

        /// <summary>The next best where the window's object can't be read: the avatar's controller has the clip. Two avatars with the same clip both count.</summary>
        private static bool Plays(Animator avatar, AnimationClip clip)
        {
            double now = EditorApplication.timeSinceStartup;
            if (s_plays.TryGetValue(avatar, out var known) && known.clip == clip && now - known.at < kLook) return known.plays;
            if (s_plays.Count >= kMostKept) s_plays.Clear();
            bool plays = Array.IndexOf(AnimationUtility.GetAnimationClips(avatar.gameObject), clip) >= 0;
            s_plays[avatar] = (clip, plays, now);
            return plays;
        }

        private sealed class WindowSource : IKeySource
        {
            private readonly AnimationWindow _window;

            public WindowSource(AnimationWindow window) => _window = window;

            /// <summary>Not where it can't be told whether the Timeline drives it: that has moments when it mustn't be moved.</summary>
            public bool CanMove => _window != null && s_driven != null;

            public void MoveTo(double seconds)
            {
                WithoutPreview(() => _window.time = (float)seconds);
                _window.Repaint();
            }

            public void Repaint()
            {
                if (_window != null) _window.Repaint();
            }

            public bool Same(IKeySource other) => other is WindowSource source && source._window == _window;
        }

        /// <summary>
        /// Unity's windows start their preview when their time is moved and no other runs. So for that moment one does that shows nothing.
        /// While Edit is on, Pose Editor's own is there; and one of theirs that already runs just moves along.
        /// </summary>
        public static void WithoutPreview(Action move)
        {
            if (AnimationMode.InAnimationMode())
            {
                move();
                return;
            }
            var driver = ScriptableObject.CreateInstance<AnimationModeDriver>();
            driver.hideFlags = HideFlags.HideAndDontSave;
            driver.name = "Pose Editor Time";
            try
            {
                AnimationMode.StartAnimationMode(driver);
                move();
            }
            finally
            {
                if (AnimationMode.InAnimationMode(driver)) AnimationMode.StopAnimationMode(driver);
                Object.DestroyImmediate(driver);
            }
        }

        // ── Which had the focus last ──

        private const string kTimelineLast = "YanK.PoseEditor.TimelineLast";
        /// <summary>The age of a window that hasn't had the focus since the scripts were loaded; one behind other tabs is one older.</summary>
        private const int kNever = int.MaxValue - 1;
        private static readonly List<EditorWindow> s_recent = new List<EditorWindow>();
        private static EditorWindow s_focused;

        /// <summary>
        /// Looked up at every tick rather than told by Unity, which has no event for it in 2022.3. After a script reload only which of
        /// the two kinds was last is still known; when neither ever was, the Timeline counts: there something had to be picked for it.
        /// </summary>
        private static void NoteFocus()
        {
            var focused = EditorWindow.focusedWindow;
            if (ReferenceEquals(focused, s_focused)) return;
            s_focused = focused;
            bool isTimeline = false;
#if YAT_TIMELINE
            isTimeline = TimelineLink.IsWindow(focused);
#endif
            if (focused == null || !isTimeline && !(focused is AnimationWindow)) return;
            s_recent.RemoveAll(window => window == null || window == focused);
            s_recent.Insert(0, focused);
            SessionState.SetBool(kTimelineLast, isTimeline);
        }

        /// <summary>0 = had the focus last.</summary>
        private static int Age(EditorWindow window)
        {
            if (window == null) return int.MaxValue;
            int at = s_recent.IndexOf(window);
            return at >= 0 ? at : window.hasFocus ? kNever : int.MaxValue;
        }

        // ── Whether a clip can be written ──

        private const int kMostKept = 64;
        private static readonly Dictionary<AnimationClip, (string why, double at)> s_refusals = new Dictionary<AnimationClip, (string, double)>();

        /// <summary>Why no keys can be written into the clip, translated; null = they can. Asked of the files once a second.</summary>
        public static string Refusal(AnimationClip clip)
        {
            double now = EditorApplication.timeSinceStartup;
            if (s_refusals.TryGetValue(clip, out var known) && now - known.at < kLook) return known.why;
            if (s_refusals.Count >= kMostKept) s_refusals.Clear();
            string why = WhyNot(clip);
            s_refusals[clip] = (why, now);
            return why;
        }

        private static string WhyNot(AnimationClip clip)
        {
            bool isAsset = AssetDatabase.Contains(clip);
            if (isAsset && AssetDatabase.IsForeignAsset(clip)) return T("ypeKeyImported", "Duplicate this imported clip to add keys.");
            if ((clip.hideFlags & HideFlags.NotEditable) != 0) return T("ypeKeyReadOnly", "This clip is read-only.");
            if (!isAsset) return null;
            if (!AssetDatabase.IsOpenForEdit(clip)) return Provider.isActive ? T("ypeKeyCheckOut", "Check out this clip to add keys.") : T("ypeKeyReadOnly", "This clip is read-only.");
            string path = AssetDatabase.GetAssetPath(clip);
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0 ? T("ypeKeyReadOnly", "This clip is read-only.") : null;
        }
    }
}
