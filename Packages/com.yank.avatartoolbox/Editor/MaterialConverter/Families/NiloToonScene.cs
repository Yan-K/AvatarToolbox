using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace YanK.MaterialConverter
{
    /// <summary>What a NiloToon character needs besides its materials (q7 §8): the renderer feature on URP's renderer, and the character component on its root.
    /// Missing parts only go into the report, nothing is blocked. NiloToon is only known by its type names.</summary>
    internal static class NiloToonScene
    {
        public const string FeatureType = "NiloToon.NiloToonURP.NiloToonAllInOneRendererFeature";
        public const string ControllerType = "NiloToon.NiloToonURP.NiloToonPerCharacterRenderController";
        const string EditorType = "NiloToon.NiloToonURP.NiloToonEditorPerCharacterRenderControllerCustomEditor";

        public static Type Find(string fullName) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName)).FirstOrDefault(t => t != null);

        /// <summary>Requirements written with every NiloToon material.</summary>
        public static void Notes(MaterialModel model, string kind, WriteOptions options, WriteResult result)
        {
            if (kind != NiloToon.Character) return;
            // Without the feature the character is drawn all black (V1 §9.5).
            if (HasFeature() == false) result.report.Add(new ReportEntry { kind = ReportKind.Requirement, field = ModelField.None, code = "niloRendererFeature" });
            if (!options.Toggle(ConverterSettings.NiloComponentToggle)) result.report.Add(new ReportEntry { kind = ReportKind.Requirement, field = ModelField.None, code = "niloCharacterComponent" });
        }

        /// <summary>The renderers of URP's asset that is in use; empty when it is not URP.</summary>
        public static List<ScriptableObject> Renderers()
        {
            var list = new List<ScriptableObject>();
            var asset = GraphicsSettings.currentRenderPipeline;
            if (asset == null || asset.GetType().FullName != "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset") return list;
            var data = new SerializedObject(asset).FindProperty("m_RendererDataList");
            if (data == null || !data.isArray) return list;
            for (int i = 0; i < data.arraySize; i++) if (data.GetArrayElementAtIndex(i).objectReferenceValue is ScriptableObject r && r != null) list.Add(r);
            return list;
        }

        /// <summary>Null = not URP, or the renderers can't be read: nothing to say.</summary>
        public static bool? HasFeature()
        {
            var renderers = Renderers();
            if (renderers.Count == 0) return null;
            var asset = GraphicsSettings.currentRenderPipeline;
            int index = new SerializedObject(asset).FindProperty("m_DefaultRendererIndex")?.intValue ?? 0;
            var main = renderers[Mathf.Clamp(index, 0, renderers.Count - 1)];
            var features = new SerializedObject(main).FindProperty("m_RendererFeatures");
            if (features == null || !features.isArray) return null;
            for (int i = 0; i < features.arraySize; i++)
                if (features.GetArrayElementAtIndex(i).objectReferenceValue is ScriptableObject f && f != null && f.GetType().FullName == FeatureType && Active(f)) return true;
            return false;
        }

        static bool Active(ScriptableObject feature) => new SerializedObject(feature).FindProperty("m_Active")?.boolValue ?? true;

        /// <summary>Puts NiloToon's character component on the root of every character that uses these renderers, with NiloToon's own setup, which leaves the materials alone.
        /// Only objects in open scenes; a prefab asset is counted in skipped. Returns how many got it.</summary>
        public static int AddCharacters(IEnumerable<Renderer> renderers, out int skipped)
        {
            skipped = 0;
            var controller = Find(ControllerType);
            var setup = Find(EditorType)?.GetMethod("AutoSetupCharacterGameObject", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(GameObject), typeof(bool), typeof(bool) }, null);
            if (controller == null || setup == null) return 0;
            int added = 0;
            foreach (var root in renderers.Where(r => r != null).Select(Root).Distinct())
            {
                if (!root.scene.IsValid()) { skipped++; continue; }
                if (root.GetComponent(controller) != null) continue;
                try
                {
                    Undo.RegisterFullObjectHierarchyUndo(root, "Add NiloToon Character Component");
                    var had = new HashSet<Component>(root.GetComponentsInChildren<Component>(true));
                    try { setup.Invoke(null, new object[] { root, false, false }); }
                    // For the history, which takes them away again; also what a setup that stopped half way added.
                    finally { foreach (var made in root.GetComponentsInChildren<Component>(true)) if (made != null && !had.Contains(made)) ComponentLog.Added(made); }
                    if (root.GetComponent(controller) != null) added++;
                }
                catch (TargetInvocationException e) { Debug.LogWarning($"[Material Converter] NiloToon setup of {root.name}: {e.InnerException?.Message}"); skipped++; }
            }
            return added;
        }

        /// <summary>The topmost object with an Animator above it, otherwise the root.</summary>
        public static GameObject Root(Renderer renderer)
        {
            Transform found = null;
            for (var t = renderer.transform; t != null; t = t.parent) if (t.GetComponent<Animator>() != null) found = t;
            return (found ?? renderer.transform.root).gameObject;
        }
    }
}
