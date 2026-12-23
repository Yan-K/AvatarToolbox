#if YAT_TIMELINE
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.Playables;
using UnityEngine.PlayerLoop;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Keeps the Timeline off the scene while Pose Editor's preview runs. Only one preview can run, so the Timeline's own can't.
    /// Before 6.7 it still plays the moment its time is moved to on the scene's objects, nobody puts them back, and the scene isn't
    /// even marked as changed. What it moves is what its graph has outputs for, so meanwhile its graph has none: then it plays
    /// nothing, whoever asks it to. From 6.7 on it only does that for changes in the Timeline and in the Inspector of its tracks.
    /// </summary>
    internal static class TimelineStill
    {
        /// <summary>Names our place in the player loop.</summary>
        private struct BeforeTimeline { }

        /// <summary>Pose Editor's preview; null = this doesn't run.</summary>
        private static AnimationModeDriver s_driver;
        /// <summary>The directors whose graph has no outputs now.</summary>
        private static readonly List<PlayableDirector> s_still = new List<PlayableDirector>();
        /// <summary>Those that Unity makes no graph for.</summary>
        private static readonly HashSet<PlayableDirector> s_without = new HashSet<PlayableDirector>();
        private static bool s_placed, s_ran;
        private static int s_frame;

        public static void Begin(AnimationModeDriver driver)
        {
            End();
            s_driver = driver;
            EditorApplication.update += Tick;
            Tick();
        }

        public static void End()
        {
            if (s_driver is null) return;
            s_driver = null;
            EditorApplication.update -= Tick;
            if (s_placed) Place(false);
            // The Timeline makes itself a new graph, a whole one, when it plays again.
            foreach (var director in s_still)
                if (director != null && director.playableGraph.IsValid() && director.playableGraph.GetOutputCount() == 0) director.playableGraph.Destroy();
            s_still.Clear();
            s_without.Clear();
        }

        private static void Tick()
        {
            // Edit may end within an update, and the rest of that one still comes here.
            if (s_driver is null || TimelineEditor.GetWindow() == null) return;
            // Another package may have set a loop of its own meanwhile.
            if (!s_placed || !s_ran && Time.frameCount > s_frame) Place(true);
            s_ran = false;
            s_frame = Time.frameCount;
            Empty();
        }

        // Unity has nothing public for it. Same names in 1.7, 1.8 and 6.7; without them its preview is ended like every other.
        private static readonly PropertyInfo s_state = typeof(TimelineEditor).GetProperty("state", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly MethodInfo s_setPreview = s_state?.PropertyType.GetProperty("previewMode", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetSetMethod(true);

        /// <summary>
        /// Has the Timeline end its own preview, if it has one. It takes down its graph first, and that switches objects on or off:
        /// once the preview is over nobody would put those back.
        /// </summary>
        public static void EndPreview()
        {
            var state = s_state?.GetValue(null);
            if (state != null) s_setPreview?.Invoke(state, new object[] { false });
        }

        // ── The graph ──

        private static void Empty()
        {
            if (s_driver is null || !AnimationMode.InAnimationMode(s_driver) || TimelineEditor.GetWindow() == null) return;
            var outer = TimelineEditor.masterDirector;
            var inner = TimelineEditor.inspectedDirector;
            Empty(outer);
            // In a Timeline inside another one, the inner one is played by itself for some changes in the Inspector.
            if (inner != outer) Empty(inner);
        }

        private static void Empty(PlayableDirector director)
        {
            if (director == null) return;
            var graph = director.playableGraph;
            // Without one the Timeline would make it at the moment it plays, and then nothing comes in between.
            if (!graph.IsValid())
            {
                if (director.playableAsset == null || s_without.Contains(director)) return;
                Make(director);
                graph = director.playableGraph;
                if (!graph.IsValid())
                {
                    s_without.Add(director);
                    return;
                }
            }
            int count = graph.GetOutputCount();
            if (count == 0) return;
            for (int i = count - 1; i >= 0; i--) graph.DestroyOutput(graph.GetOutput(i));
            if (!s_still.Contains(director)) s_still.Add(director);
        }

        /// <summary>Making a graph gives the particle systems on its Control tracks a seed. Here nobody asked for one, so they get their own back.</summary>
        private static void Make(PlayableDirector director)
        {
            var seeds = new Dictionary<ParticleSystem, uint>();
#if UNITY_6000_7_OR_NEWER
            var all = Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include);
#else
            var all = Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None);
#endif
            foreach (var particles in all)
                if (particles.useAutoRandomSeed) seeds.Add(particles, particles.randomSeed);
            director.RebuildGraph();
            foreach (var pair in seeds)
            {
                if (pair.Key.useAutoRandomSeed) continue;
                pair.Key.randomSeed = pair.Value;
                pair.Key.useAutoRandomSeed = true;
            }
        }

        // ── The player loop ──

        /// <summary>
        /// The Timeline makes itself a new graph after each change in it, and has it played by the player loop. Right before that
        /// is the last time to empty it.
        /// </summary>
        private static void Place(bool isOn)
        {
            s_placed = isOn;
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (loop.subSystemList == null) return;
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].subSystemList == null) continue;
                var systems = new List<PlayerLoopSystem>(loop.subSystemList[i].subSystemList);
                int gone = systems.RemoveAll(system => system.type == typeof(BeforeTimeline));
                int at = isOn ? systems.FindIndex(system => system.type == typeof(PreLateUpdate.DirectorDeferredEvaluate)) : -1;
                if (at >= 0) systems.Insert(at, new PlayerLoopSystem { type = typeof(BeforeTimeline), updateDelegate = OnLoop });
                if (at >= 0 || gone > 0) loop.subSystemList[i].subSystemList = systems.ToArray();
            }
            PlayerLoop.SetPlayerLoop(loop);
        }

        private static void OnLoop()
        {
            s_ran = true;
            Empty();
        }
    }
}
#endif
