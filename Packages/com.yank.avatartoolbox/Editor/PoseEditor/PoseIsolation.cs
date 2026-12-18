using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Only the characters (and the lights, so they look the same) in the Scene view, through Unity's own isolation. That keeps
    /// what the user has hidden apart and brings it back by itself; nothing goes into the scene. An isolation that is
    /// there already belongs to the user, and isn't touched.
    /// </summary>
    internal sealed class PoseIsolation
    {
        private const BindingFlags kAny = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly List<GameObject> _shown = new List<GameObject>();
        private bool _on;

        /// <summary>The Scene view is isolated, by whomever.</summary>
        private static bool IsIsolated => SceneVisibilityManager.instance.IsCurrentStageIsolated();

        /// <summary>It is, and by this. The user, or Unity with another scene or prefab, may have ended it.</summary>
        public bool IsOn => _on && IsIsolated;

        /// <summary>The user has isolated something.</summary>
        public bool IsTaken => !_on && IsIsolated;

        /// <summary>Returns whether only these show now.</summary>
        public bool Start(IEnumerable<GameObject> characters)
        {
            var next = characters.Where(IsHere).ToList();
            if (IsOn && next.SequenceEqual(_shown)) return true;
            // Others than before: anew, as only without isolation it can be seen what the user has hidden on them.
            Stop();
            if (next.Count == 0 || IsIsolated) return false;
            _shown.AddRange(next);
            var hidden = HiddenIn(_shown);
            Scenes.Isolate();
            _on = true;
            Scenes.Hide(_shown, false, true);
            // Clothes and the like that the user has hidden one by one.
            Scenes.Hide(hidden, true, false);
            Scenes.Hide(Lights(), false, false);
            return true;
        }

        /// <summary>Everything shows as before.</summary>
        public void Stop()
        {
            if (IsOn) Scenes.Exit();
            _on = false;
            _shown.Clear();
        }

        /// <summary>In what the Scene view shows now: not in another prefab or a preview.</summary>
        private static bool IsHere(GameObject go) => go != null && StageUtility.GetStageHandle(go) == StageUtility.GetCurrentStageHandle();

        private static List<GameObject> HiddenIn(IEnumerable<GameObject> characters)
        {
            var manager = SceneVisibilityManager.instance;
            return characters.SelectMany(go => go.GetComponentsInChildren<Transform>(true)).Select(t => t.gameObject).Where(go => manager.IsHidden(go)).Distinct().ToList();
        }

        private static List<GameObject> Lights()
        {
            var stage = StageUtility.GetCurrentStageHandle();
            return stage.FindComponentsOfType<Light>().Select(l => l.gameObject).Concat(stage.FindComponentsOfType<ReflectionProbe>().Select(p => p.gameObject)).Distinct().ToList();
        }

        /// <summary>
        /// What SceneVisibilityManager.Isolate, Show, Hide and ExitIsolation do, without the Undo step each of them leaves: looking at
        /// the characters alone must neither stand between the user's last steps nor throw away what can be redone. The same
        /// members from 2022.3 to 6000.7; where one is missing, the public ones do.
        /// </summary>
        private static class Scenes
        {
            private static readonly Action s_isolate = Find<Action>("IsolateCurrentStage"), s_hideAll = Find<Action>("HideAllNoUndo"), s_exit = Find<Action>("RevertIsolationCurrentStage");
            private static readonly Action<GameObject[], bool, bool> s_hide = Make<Action<GameObject[], bool, bool>>(typeof(SceneVisibilityManager).Assembly.GetType("UnityEditor.SceneVisibilityState")?
                .GetMethod("SetGameObjectsHidden", kAny, null, new[] { typeof(GameObject[]), typeof(bool), typeof(bool) }, null));

            /// <summary>No Undo steps are left.</summary>
            public static bool Quiet => s_isolate != null && s_hideAll != null && s_exit != null && s_hide != null;

            private static T Find<T>(string name) where T : Delegate => Make<T>(typeof(SceneVisibilityManager).GetMethod(name, kAny, null, Type.EmptyTypes, null));

            private static T Make<T>(MethodInfo method) where T : Delegate =>
                method == null ? null : (T)Delegate.CreateDelegate(typeof(T), method.IsStatic ? null : SceneVisibilityManager.instance, method, false);

            public static void Isolate()
            {
                if (Quiet)
                {
                    s_isolate();
                    s_hideAll();
                }
                else SceneVisibilityManager.instance.Isolate(Array.Empty<GameObject>(), false);
            }

            public static void Exit()
            {
                if (Quiet) s_exit();
                else SceneVisibilityManager.instance.ExitIsolation();
            }

            public static void Hide(List<GameObject> objects, bool hidden, bool all)
            {
                if (objects.Count == 0) return;
                if (Quiet) s_hide(objects.ToArray(), hidden, all);
                else if (hidden) SceneVisibilityManager.instance.Hide(objects.ToArray(), all);
                else SceneVisibilityManager.instance.Show(objects.ToArray(), all);
            }
        }

        /// <summary>For tests.</summary>
        internal static bool LeavesNoUndo => Scenes.Quiet;
    }
}
