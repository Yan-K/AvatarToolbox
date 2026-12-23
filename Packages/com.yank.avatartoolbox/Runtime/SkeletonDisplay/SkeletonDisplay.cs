using UnityEngine;
#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace YanK
{
    /// <summary>
    /// Draws the skeleton of the characters on this object and below it in the Game view, also outside Play mode. Where the Scene
    /// view shows skeletons too, it takes the opacity, line width, colours, fingers and extra bones from here. Every field can be
    /// animated. Editor only: a build shows nothing.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent, AddComponentMenu("Yan-K/Skeleton Display")]
    public sealed class SkeletonDisplay : MonoBehaviour
#if YANK_VRCHAT_SDK
        // Or the VRChat SDK refuses to upload an avatar that has it.
        , global::VRC.SDKBase.IEditorOnly
#endif
    {
        // The Pose Editor's default colours.
        internal static readonly Color kLeft = new Color32(0x4C, 0x9B, 0xE8, 255), kRight = new Color32(0xEC, 0x7A, 0x6E, 255), kMiddle = new Color32(0xF0, 0xC4, 0x5A, 255);
        internal const float kLineWidth = 3f;

        [Range(0f, 1f)] public float opacity = 1f;
        public bool bones = true;
        public bool fingers = true;
        public bool extraBones = false;
        public bool ikHandles = true;
        /// <summary>Of the body's bones, in pixels of a picture 720 pixels high; a larger picture has wider lines.</summary>
        [Range(1f, 10f)] public float lineWidth = kLineWidth;
        [ColorUsage(false)] public Color leftColor = kLeft;
        [ColorUsage(false)] public Color rightColor = kRight;
        [ColorUsage(false)] public Color middleColor = kMiddle;

        /// <summary>Which one something belongs to: the nearest above it, also when that is switched off.</summary>
        internal static SkeletonDisplay Of(Component part) => part.GetComponentInParent<SkeletonDisplay>(true);

#if UNITY_EDITOR
        private static Camera[] s_cameras = new Camera[8];
        private static readonly List<Animator> s_animators = new List<Animator>();

        private List<SkeletonRig> _rigs = new List<SkeletonRig>(), _known = new List<SkeletonRig>();
        private SkeletonCanvas _canvas;
        private double _nextLook;

        internal SkeletonLook Look => new SkeletonLook
        {
            Bones = bones, Fingers = fingers, ExtraBones = extraBones, IkHandles = ikHandles, LineWidth = lineWidth, Left = leftColor, Right = rightColor, Middle = middleColor,
        };

        private void OnEnable()
        {
            useGUILayout = false;
            _nextLook = 0.0;
        }

        private void OnDisable()
        {
            _canvas?.Release();
            _canvas = null;
            _rigs.Clear();
            _known.Clear();
        }

        private void OnValidate()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || opacity <= 0f || !bones && !extraBones && !ikHandles) return;
            // One that is open in Prefab Mode isn't in what the Game view shows.
            if (EditorSceneManager.IsPreviewScene(gameObject.scene)) return;
            var camera = GameCamera(Event.current.displayIndex);
            if (camera == null) return;
            if (EditorApplication.timeSinceStartup >= _nextLook) Collect();

            var size = new Vector2Int(Screen.width, Screen.height);
            // As large on a 4K picture as on a small one.
            float scale = Mathf.Max(1f, Mathf.Min(size.x, size.y) / 720f);
            if (_canvas == null) _canvas = new SkeletonCanvas();
            _canvas.Begin(camera, size, scale);
            var look = Look;
            foreach (var rig in _rigs) _canvas.Add(rig, look);
            _canvas.Draw(new Rect(0f, 0f, size.x, size.y), opacity);
        }

        /// <summary>Looks again once a second, so characters and avatars may change.</summary>
        private void Collect()
        {
            _nextLook = EditorApplication.timeSinceStartup + 1.0;
            (_rigs, _known) = (_known, _rigs);
            _rigs.Clear();
            GetComponentsInChildren(s_animators);
            foreach (var animator in s_animators)
                if (SkeletonRig.IsHumanoid(animator) && Of(animator) == this) _rigs.Add(SkeletonRig.From(_known, animator.transform, animator));
            _rigs.Add(SkeletonRig.From(_known, transform, null));
            _known.Clear();
            s_animators.Clear();
        }

        /// <summary>The main camera, or else the one drawn last.</summary>
        private static Camera GameCamera(int display)
        {
            int count = Camera.allCamerasCount;
            if (s_cameras.Length < count) s_cameras = new Camera[count * 2];
            count = Camera.GetAllCameras(s_cameras);
            Camera main = Camera.main, best = null;
            for (int i = 0; i < count; i++)
            {
                var camera = s_cameras[i];
                if (camera.targetTexture != null || camera.targetDisplay != display) continue;
                if (camera == main) return camera;
                if (best == null || camera.depth > best.depth) best = camera;
            }
            return best;
        }

        /// <summary>
        /// There is a character on this object or below it, be it switched off at the moment or left to another Skeleton Display
        /// further down. With the extra bones on, any other mesh with bones will do.
        /// </summary>
        internal bool HasSkeleton()
        {
            foreach (var animator in GetComponentsInChildren<Animator>(true))
                if (SkeletonRig.IsHumanoid(animator)) return true;
            if (!extraBones) return false;
            foreach (var renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (Of(renderer) == this && SkeletonRig.HumanoidOf(renderer) == null && renderer.bones.Length > 0) return true;
            return false;
        }
#endif
    }
}
