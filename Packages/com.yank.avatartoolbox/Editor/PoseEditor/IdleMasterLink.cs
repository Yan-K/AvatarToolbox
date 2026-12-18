using System;
using System.Reflection;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Idle Master, when it is in the project. The two tools share nothing but clips: the class that takes them and its
    /// component are only known by their names, and without them nothing of this shows.
    /// </summary>
    internal static class IdleMasterLink
    {
        /// <summary>In place of a slot: the one with the same avatar, or a new one at the end.</summary>
        public const int Same = -1;

        private static readonly Type s_type = Type.GetType("YanK.IdleMasterBaker, YanK.IdleMaster.Editor");
        // Not readonly: tests put others in their place.
        private static Func<Animator[]> s_avatars = Find<Func<Animator[]>>("Avatars");
        private static Func<Animator[], AnimationClip[], int[], bool> s_send = Find<Func<Animator[], AnimationClip[], int[], bool>>("Send", Takes);
        private static Func<Animator[], AnimationClip[], int[], int[]> s_check = Find<Func<Animator[], AnimationClip[], int[], int[]>>("Check", Takes);
        private static readonly EventInfo s_asked = s_type?.GetEvent("PreviewAsked", BindingFlags.Public | BindingFlags.Static);
        private static Type s_component = Type.GetType("YanK.IdleMaster, YanK.IdleMaster");
        private static PropertyInfo s_source = s_component?.GetProperty("source", typeof(AnimationClip));

        private static Type[] Takes => new[] { typeof(Animator[]), typeof(AnimationClip[]), typeof(int[]) };

        private static T Find<T>(string name, params Type[] takes) where T : Delegate
        {
            var method = s_type?.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, takes, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
        }

        /// <summary>As if it weren't in the project, to see the window without it.</summary>
        internal static bool Absent { get; set; }
        public static bool IsHere => !Absent && s_avatars != null && s_send != null && s_check != null;

        /// <summary>The characters in it, by slot; an empty slot is null.</summary>
        public static Animator[] Avatars() => s_avatars() ?? Array.Empty<Animator>();

        public static bool Send(Animator[] avatars, AnimationClip[] clips, int[] slots) => s_send(avatars, clips, slots);

        /// <summary>For each: 0 it can be sent, 1 no humanoid avatar of the scene, 2 the clip won't do, 3 there is no such slot, 4 the slot or avatar is taken twice.</summary>
        public static int[] Check(Animator[] avatars, AnimationClip[] clips, int[] slots) => s_check(avatars, clips, slots);

        /// <summary>
        /// The user wants a preview there while the avatars are taken. Older ones don't tell: their preview waits until Edit is off.
        /// </summary>
        public static event Action PreviewAsked
        {
            add
            {
                if (s_asked?.EventHandlerType == typeof(Action)) s_asked.AddEventHandler(null, value);
            }
            remove
            {
                if (s_asked?.EventHandlerType == typeof(Action)) s_asked.RemoveEventHandler(null, value);
            }
        }

        /// <summary>One of its components, in an open scene or a prefab in use, plays the clip.</summary>
        public static bool IsPlayed(AnimationClip clip)
        {
            if (clip == null || s_source == null) return false;
            foreach (var component in Resources.FindObjectsOfTypeAll(s_component))
                if (s_source.GetValue(component) as AnimationClip == clip) return true;
            return false;
        }
    }
}
