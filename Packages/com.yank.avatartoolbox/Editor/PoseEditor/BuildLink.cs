using System;
using System.Reflection;
using UnityEngine;

namespace YanK.PoseEditor
{
    /// <summary>
    /// The VRChat SDK and NDMF, when they are in the project: both copy an avatar as it stands, and while Edit is on it stands in
    /// its pose. They are only known by their names, and without them nothing ever comes from here.
    /// </summary>
    internal static class BuildLink
    {
        /// <summary>The SDK builds: its panel says so a moment before it copies the avatar.</summary>
        public static event Action Starting;
        /// <summary>That is over, whatever came of it. Also comes without a build.</summary>
        public static event Action Over;
        /// <summary>NDMF has made this copy and is about to work on it. It says nothing before it copies.</summary>
        public static event Action<GameObject> Copied;

        static BuildLink()
        {
            // Never taken back: both sides are gone with the next script reload.
            Listen("VRCSdkControlPanel, VRC.SDKBase.Editor", "OnSdkPanelStateChange", nameof(OnPanel));
            Listen("nadena.dev.ndmf.reporting.BuildEvent, nadena.dev.ndmf", "OnBuildEvent", nameof(OnBake));
        }

        /// <summary>A version that has no such event, or another kind, is as good as none.</summary>
        private static void Listen(string type, string name, string with)
        {
            try
            {
                var to = Type.GetType(type)?.GetEvent(name, BindingFlags.Public | BindingFlags.Static);
                if (to == null) return;
                var method = typeof(BuildLink).GetMethod(with, BindingFlags.NonPublic | BindingFlags.Static);
                // The panel's state is a type of the SDK, so it takes a method made for that.
                if (method.IsGenericMethodDefinition) method = method.MakeGenericMethod(to.EventHandlerType.GetGenericArguments());
                var handler = Delegate.CreateDelegate(to.EventHandlerType, method, false);
                if (handler != null) to.AddEventHandler(null, handler);
            }
            catch (Exception)
            {
                // The window does without it.
            }
        }

        /// <param name="state">Idle, Building or Uploading. An upload no longer needs the avatar.</param>
        private static void OnPanel<T>(object sender, T state)
        {
            var told = state.ToString() == "Building" ? Starting : Over;
            Guard(() => told?.Invoke());
        }

        /// <param name="what">One of several kinds, each a class of its own.</param>
        private static void OnBake(object what)
        {
            if (what?.GetType().Name != "BuildStarted") return;
            Guard(() =>
            {
                if (what.GetType().GetProperty("AvatarRoot")?.GetValue(what) is GameObject copy && copy != null) Copied?.Invoke(copy);
            });
        }

        /// <summary>Whatever goes wrong on this side, the build goes on.</summary>
        private static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }
    }
}
