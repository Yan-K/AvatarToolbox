using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.PoseEditor.PoseText;

namespace YanK
{
    /// <summary>
    /// Draws the skeleton of every Humanoid in the Scene view without the Pose Editor, so it stays visible while scrubbing Timeline or
    /// the Animation window. It only draws: it never moves a bone or takes a click. Both switches are off until the user turns them
    /// on. A character with a <see cref="SkeletonDisplay"/> looks as set there, its extra bones included.
    /// </summary>
    [InitializeOnLoad]
    internal static class SkeletonScene
    {
        private const string kBonesKey = "YanK.SkeletonDisplay.SceneBones", kIkKey = "YanK.SkeletonDisplay.SceneIkHandles";

        private static List<SkeletonRig> s_rigs = new List<SkeletonRig>(), s_known = new List<SkeletonRig>();
        private static readonly Dictionary<SceneView, SkeletonCanvas> s_canvases = new Dictionary<SceneView, SkeletonCanvas>();
        private static StageHandle s_stage;
        private static double s_nextLook;
        private static bool s_bones, s_ik;

        public static event Action Changed;

        static SkeletonScene()
        {
            s_bones = EditorPrefs.GetBool(kBonesKey, false);
            s_ik = EditorPrefs.GetBool(kIkKey, false);
            EditorApplication.hierarchyChanged += () => s_nextLook = 0.0;
            SceneView.duringSceneGui += OnScene;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
        }

        public static bool Bones
        {
            get => s_bones;
            set => Set(ref s_bones, value, kBonesKey);
        }

        public static bool IkHandles
        {
            get => s_ik;
            set => Set(ref s_ik, value, kIkKey);
        }

        private static void Set(ref bool field, bool value, string key)
        {
            if (field == value) return;
            field = value;
            EditorPrefs.SetBool(key, value);
            if (!s_bones && !s_ik) Release();
            Changed?.Invoke();
            SceneView.RepaintAll();
        }

        private static void OnScene(SceneView view)
        {
            // The Pose Editor draws its own handles while it edits.
            if (Event.current.type != EventType.Repaint || !s_bones && !s_ik || PoseEditor.PoseEditorWindow.Editing != null) return;
            var stage = StageUtility.GetCurrentStageHandle();
            if (EditorApplication.timeSinceStartup >= s_nextLook || stage != s_stage) Collect(stage);

            float points = EditorGUIUtility.pixelsPerPoint;
            var size = new Vector2Int(view.camera.pixelWidth, view.camera.pixelHeight);
            var rect = new Rect(0f, 0f, size.x / points, size.y / points);
            var canvas = CanvasOf(view);
            float opacity = 1f;
            Handles.BeginGUI();
            canvas.Begin(view.camera, size, points);
            foreach (var rig in s_rigs)
            {
                if (!rig.IsShown || SceneVisibilityManager.instance.IsHidden(rig.Root.gameObject)) continue;
                var display = SkeletonDisplay.Of(rig.Root);
                if (display != null && !display.enabled) display = null;
                float own = display != null ? display.opacity : 1f;
                if (own <= 0f) continue;
                if (own != opacity)
                {
                    canvas.Draw(rect, opacity);
                    canvas.Begin(view.camera, size, points);
                    opacity = own;
                }
                canvas.Add(rig, LookOf(display));
            }
            canvas.Draw(rect, opacity);
            Handles.EndGUI();
        }

        private static SkeletonLook LookOf(SkeletonDisplay display)
        {
            var look = display != null ? display.Look : SkeletonLook.Default;
            look.Bones = s_bones;
            look.ExtraBones &= s_bones;
            look.IkHandles = s_ik;
            return look;
        }

        /// <summary>At once when the hierarchy changes, else once a second: a new avatar in an Animator isn't told.</summary>
        private static void Collect(StageHandle stage)
        {
            s_nextLook = EditorApplication.timeSinceStartup + 1.0;
            s_stage = stage;
            (s_rigs, s_known) = (s_known, s_rigs);
            s_rigs.Clear();
            foreach (var animator in stage.FindComponentsOfType<Animator>())
                if (SkeletonRig.IsHumanoid(animator)) s_rigs.Add(SkeletonRig.From(s_known, animator.transform, animator));
            foreach (var display in stage.FindComponentsOfType<SkeletonDisplay>()) s_rigs.Add(SkeletonRig.From(s_known, display.transform, null));
            s_known.Clear();
        }

        // ── One canvas for each view, as they differ in size ──

        private static SkeletonCanvas CanvasOf(SceneView view)
        {
            if (s_canvases.Count > SceneView.sceneViews.Count) Release();
            if (!s_canvases.TryGetValue(view, out var canvas)) s_canvases[view] = canvas = new SkeletonCanvas();
            return canvas;
        }

        private static void Release()
        {
            foreach (var canvas in s_canvases.Values) canvas.Release();
            s_canvases.Clear();
        }
    }

    /// <summary>The two switches. Not shown until the user picks it in the Scene view's Overlays menu.</summary>
    [Overlay(typeof(SceneView), "YanK.SkeletonDisplay.Overlay", "Skeleton Display", false)]
    internal sealed class SkeletonOverlay : Overlay
    {
        public override VisualElement CreatePanelContent()
        {
            var root = new VisualElement();
            var bones = new Toggle();
            var ik = new Toggle();
            bones.RegisterValueChangedCallback(e => SkeletonScene.Bones = e.newValue);
            ik.RegisterValueChangedCallback(e => SkeletonScene.IkHandles = e.newValue);
            void Refresh()
            {
                bones.text = T("ypeStyleBones", "Bones");
                ik.text = T("ypeIkHandles", "IK Handles");
                bones.SetValueWithoutNotify(SkeletonScene.Bones);
                ik.SetValueWithoutNotify(SkeletonScene.IkHandles);
            }
            root.RegisterCallback<AttachToPanelEvent>(_ =>
            {
                Refresh();
                SkeletonScene.Changed += Refresh;
                YanKLocalization.LanguageChanged += Refresh;
            });
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                SkeletonScene.Changed -= Refresh;
                YanKLocalization.LanguageChanged -= Refresh;
            });
            root.Add(bones);
            root.Add(ik);
            return root;
        }
    }
}
