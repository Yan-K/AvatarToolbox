using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>The Blendshape Editor, when its menu is there. It is only known by that, so this tool does without it.</summary>
    internal static class BlendshapeLink
    {
        private const string kMenu = "Tools/Yan-K/Blendshape Editor";

        private static readonly MethodInfo s_menu = TypeCache.GetMethodsWithAttribute<MenuItem>()
            .FirstOrDefault(m => m.DeclaringType.Namespace == "YanK" && m.GetCustomAttributes<MenuItem>().Any(i => i.menuItem == kMenu && !i.validate));
        /// <summary>Opens it for an avatar; null in a version that can't.</summary>
        private static readonly Action<GameObject> s_open = FindOpen();

        private static Action<GameObject> FindOpen()
        {
            var method = s_menu?.DeclaringType.GetMethod("ShowWindow", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(GameObject) }, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(Action<GameObject>), method, false) as Action<GameObject>;
        }

        public static bool IsHere => s_menu != null;

        public static void Open(GameObject avatar)
        {
            if (s_open != null) s_open(avatar);
            else EditorApplication.ExecuteMenuItem(kMenu);
        }
    }
}
