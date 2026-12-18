using System;
using System.Reflection;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Idle Master, when it is in the project. The two tools share nothing but clips: its window and the class that takes them
    /// are only known by their names, and without them nothing of this shows.
    /// </summary>
    internal static class IdleMasterLink
    {
        public const string Window = "YanK.IdleMasterWindow";

        /// <summary>In place of a slot: the one with the same avatar, or a new one at the end.</summary>
        public const int Same = -1;

        private static readonly Type s_type = Type.GetType("YanK.IdleMasterBaker, YanK.IdleMaster.Editor");
        private static readonly Func<Animator[]> s_avatars = Find<Func<Animator[]>>("Avatars");
        private static readonly Func<Animator[], AnimationClip[], int[], bool> s_send = Find<Func<Animator[], AnimationClip[], int[], bool>>("Send", Takes);
        private static readonly Func<Animator[], AnimationClip[], int[], int[]> s_check = Find<Func<Animator[], AnimationClip[], int[], int[]>>("Check", Takes);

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
    }
}
