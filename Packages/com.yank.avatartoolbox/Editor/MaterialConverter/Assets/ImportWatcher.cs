using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>Says so when broken materials were imported; it never converts any. As long as no material comes in it does nothing but look at the names of the files.</summary>
    internal sealed class ImportWatcher : AssetPostprocessor
    {
        /// <summary>That many come when a project is opened for the first time, not with something the user has just imported.</summary>
        const int kMost = 2000;
        const double kQuiet = 0.5, kTickTime = 0.01;
        const string kKept = "YMC_Imported", kTold = "YMC_ImportedTold";

        static readonly ConverterSettings s_settings = new ConverterSettings();
        static readonly HashSet<string> s_waiting = new HashSet<string>();
        static readonly List<string> s_broken = new List<string>();
        static readonly Queue<string> s_todo = new Queue<string>();
        static Dictionary<(string, string), bool> s_shaders;       // broken or not; null = nothing is under way
        static double s_due;
        static int s_ignore;

        /// <summary>For tests: the files that were opened, the materials that were loaded, and who is told in place of the user.</summary>
        internal static int Read, Loaded;
        internal static Func<string, IReadOnlyList<string>, bool> Teller;
        internal static bool IsWaiting => s_shaders != null;

        static bool IsOn => Finished.Has(ToolParts.Imports) && s_settings.NotifyImports.Value;

        /// <summary>For what the tool imports itself.</summary>
        public static IDisposable Ignore() { s_ignore++; return new Ignoring(); }

        sealed class Ignoring : IDisposable
        {
            bool _over;
            public void Dispose() { if (!_over) s_ignore--; _over = true; }
        }

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (!IsOn || s_ignore > 0) return;
            bool any = false;
            foreach (string path in imported) if (path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && path.StartsWith("Assets/", StringComparison.Ordinal)) any |= s_waiting.Add(path);
            if (any) Wait();
        }

        /// <summary>Materials often come before their shaders, and packages one after another. update, as delayCall does not come in batch mode.</summary>
        static void Wait()
        {
            s_due = EditorApplication.timeSinceStartup + kQuiet;
            if (s_shaders != null) return;
            s_shaders = new Dictionary<(string, string), bool>();
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += Keep;
        }

        static void Stop()
        {
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= Keep;
            s_shaders = null;
            s_waiting.Clear(); s_todo.Clear(); s_broken.Clear();
        }

        /// <summary>Packages with scripts load the scripts again before anything could be looked at.</summary>
        static void Keep() => SessionState.SetString(kKept, string.Join("\n", s_waiting.Concat(s_todo).Concat(s_broken)));

        [InitializeOnLoadMethod]
        static void GoOn()
        {
            string kept = SessionState.GetString(kKept, string.Empty);
            if (kept.Length == 0) return;
            SessionState.EraseString(kKept);
            if (!IsOn) return;
            s_waiting.UnionWith(kept.Split('\n'));
            Wait();
        }

        static void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < s_due || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            if (!IsOn || s_waiting.Count > kMost) { Stop(); return; }
            foreach (string path in s_waiting) s_todo.Enqueue(path);
            s_waiting.Clear();
            while (s_todo.Count > 0)
            {
                string path = s_todo.Dequeue();
                try { if (IsBroken(path)) s_broken.Add(path); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                if (EditorApplication.timeSinceStartup > now + kTickTime) return;
            }
            var window = s_broken.Count == 0 || Teller != null ? null : Resources.FindObjectsOfTypeAll<MaterialConverterTool>().FirstOrDefault();
            if (window != null && window.IsBusy) { s_due = now + kQuiet; return; }
            var broken = s_broken.Distinct().ToList();
            Stop();
            Tell(broken, window);
        }

        // ── One material ──

        /// <summary>Only its text is read; one material of each shader is loaded, to ask the shader.</summary>
        static bool IsBroken(string path)
        {
            string at = path;
            for (int depth = 0; depth < 32; depth++)
            {
                // Deleted again in the meantime, or the parent of a variant that did not come along.
                if (!IsThere(at)) return depth > 0;
                string file = FileUtil.GetPhysicalPath(at);
                Read++;
                string block = at.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) ? MaterialFile.Block(File.ReadAllText(file), MaterialRef.kMain.ToString()) : null;
                if (block == null) return AskShader(path);
                string parent = Reference(block, "m_Parent").guid;
                if (parent != null) { at = AssetDatabase.GUIDToAssetPath(parent); continue; }
                // The shader of a variant is that of its topmost parent.
                var shader = Reference(block, "m_Shader");
                if (shader.guid == null || !IsThere(AssetDatabase.GUIDToAssetPath(shader.guid))) return true;
                if (!s_shaders.TryGetValue(shader, out bool broken)) s_shaders[shader] = broken = AskShader(path);
                return broken;
            }
            return false;
        }

        /// <summary>Unity still knows the path of what was deleted since it was started. Its own shaders are in no file.</summary>
        static bool IsThere(string path) => !string.IsNullOrEmpty(path) && (File.Exists(FileUtil.GetPhysicalPath(path)) || !path.StartsWith("Assets/", StringComparison.Ordinal) && !path.StartsWith("Packages/", StringComparison.Ordinal));

        static bool AskShader(string path)
        {
            Loaded++;
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            return material != null && MaterialHealth.Check(material) != BrokenKind.None;
        }

        static (string guid, string fileId) Reference(string block, string name)
        {
            var m = Regex.Match(block, @"\b" + name + @":\s*\{\s*fileID:\s*(-?\d+),\s*guid:\s*([0-9a-fA-F]{32})");
            return m.Success ? (m.Groups[2].Value, m.Groups[1].Value) : default;
        }

        // ── Telling ──

        /// <summary>Each material once in a session: a broken one is imported again with every change to it. Where nothing can show the text, nobody was told.</summary>
        static void Tell(List<string> paths, MaterialConverterTool window)
        {
            if (paths.Count == 0) return;
            var told = new HashSet<string>(SessionState.GetString(kTold, string.Empty).Split(';'));
            paths.RemoveAll(p => !told.Add(AssetDatabase.AssetPathToGUID(p)));
            if (paths.Count == 0) return;

            string text = Count("ymcImported", paths.Count);
            bool shown = Teller != null ? Teller(text, paths) : window != null && window.TellImported(text, paths) || Notify(text);
            if (shown) SessionState.SetString(kTold, string.Join(";", told));
        }

        /// <summary>In a Scene view that is not behind another tab.</summary>
        static bool Notify(string text)
        {
            var view = SceneView.sceneViews.OfType<SceneView>().Where(v => v != null && v.rootVisualElement.panel != null).OrderBy(v => v == SceneView.lastActiveSceneView ? 0 : 1).FirstOrDefault();
            if (view == null) return false;
            view.ShowNotification(new GUIContent(text), 4d);
            return true;
        }

        internal static void ForgetTold() => SessionState.EraseString(kTold);
    }
}
