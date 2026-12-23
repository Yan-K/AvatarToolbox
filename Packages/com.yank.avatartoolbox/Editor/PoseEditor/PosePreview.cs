using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>
    /// Shows the poses on the avatars in the scene through AnimationMode: nothing goes into the scene or its Undo, and the
    /// avatars stand as before once it stops. One for the whole stage, as Unity runs only one. Without Begin/EndSampling: the
    /// end of such a block puts back, and forgets, every property that was not registered in that very block.
    /// </summary>
    internal sealed class PosePreview
    {
        private const string kDriver = "Pose Editor", kCulling = "m_CullingMode";
        private static readonly string[] kMoved =
        {
            "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z", "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w",
        };

        /// <summary>What an avatar stood like before, by what was moved.</summary>
        private sealed class Held
        {
            public readonly Dictionary<Link, (Vector3, Quaternion)> Links = new Dictionary<Link, (Vector3, Quaternion)>();
            public readonly Dictionary<(SkinnedMeshRenderer, int), Shape> Shapes = new Dictionary<(SkinnedMeshRenderer, int), Shape>();
        }

        /// <summary>
        /// A blendshape the clip's expression moves. The user may well edit it meanwhile, or undo that: then the value is theirs
        /// (<see cref="IsTheirs"/>), it stays until another expression comes, and the avatar keeps it.
        /// </summary>
        private sealed class Shape
        {
            /// <summary>Before the preview, which is what AnimationMode puts back.</summary>
            public float First;
            /// <summary>What the avatar has without the preview: now, and before the user touched what shows.</summary>
            public float Own, Was;
            /// <summary>What was shown last, and what the clip says if it has that curve.</summary>
            public float Shown;
            public float? Clip, Next;
            public bool IsTheirs;
        }

        private AnimationModeDriver _driver;
        private readonly Dictionary<PoseRig, Held> _held = new Dictionary<PoseRig, Held>();
        /// <summary>The Animators held still, with their own setting (<see cref="HoldAnimators"/>).</summary>
        private readonly Dictionary<Animator, AnimatorCullingMode> _animators = new Dictionary<Animator, AnimatorCullingMode>();

        private Held Of(PoseRig rig)
        {
            if (!_held.TryGetValue(rig, out var held)) _held.Add(rig, held = new Held());
            return held;
        }

        /// <summary>False as well once something else (the Animation window, play mode) ended it.</summary>
        public bool IsActive => _driver != null && AnimationMode.InAnimationMode(_driver);

        public bool Start()
        {
            Stop();
            StopOthers();
            _driver = ScriptableObject.CreateInstance<AnimationModeDriver>();
            _driver.hideFlags = HideFlags.HideAndDontSave;
            _driver.name = kDriver;
            AnimationMode.StartAnimationMode(_driver);
            if (!IsActive)
            {
                Stop();
                return false;
            }
            Camera.onPreCull += OnCamera;
            RenderPipelineManager.beginCameraRendering += OnCamera;
            HoldAnimators();
#if YAT_TIMELINE
            TimelineStill.Begin(_driver);
#endif
            return true;
        }

        /// <summary>
        /// Only one preview can run. The one that does (Idle Master's, the Animation window's) makes way and gives its avatars
        /// back; its window sees that and switches its preview off.
        /// </summary>
        public static void StopOthers()
        {
#if YAT_TIMELINE
            TimelineStill.EndPreview();
#endif
            // Unity's Animation window has to end its own: stopped from here, it would go on being asked about every change to a prefab.
            foreach (var window in Resources.FindObjectsOfTypeAll<AnimationWindow>())
                if (window.previewing) window.previewing = false;
            foreach (var other in Resources.FindObjectsOfTypeAll<AnimationModeDriver>())
                if (other != null && AnimationMode.InAnimationMode(other)) AnimationMode.StopAnimationMode(other);
            if (AnimationMode.InAnimationMode()) AnimationMode.StopAnimationMode();
        }

        public void Stop()
        {
            Camera.onPreCull -= OnCamera;
            RenderPipelineManager.beginCameraRendering -= OnCamera;
            if (_driver != null)
            {
#if YAT_TIMELINE
                TimelineStill.End();
#endif
                if (AnimationMode.InAnimationMode(_driver))
                {
                    // While they still show what the user made of them.
                    foreach (var held in _held.Values) Reread(held);
                    AnimationMode.StopAnimationMode(_driver);
                    PutBack();
                }
                Object.DestroyImmediate(_driver);
            }
            _driver = null;
            foreach (var pair in _held)
                if (pair.Key.Animator == null) Remember(pair.Key, pair.Value);
            PoseDeleted.Settle();
            _held.Clear();
            _animators.Clear();
        }

        // ── Unity's own hand in it ──

        private void OnCamera(Camera camera) => HoldAnimators();
        private void OnCamera(ScriptableRenderContext context, Camera camera) => HoldAnimators();

        /// <summary>
        /// Keeps Unity from posing avatars by itself. While any preview runs, an Animator with a controller is evaluated each time
        /// its meshes come into view: placed, switched on, changed by Undo, or the Scene view turned back to it. Without play mode
        /// its controller gives no values, so in the middle of drawing the avatar drops into the default pose, its hips on the
        /// ground. It does that to every such avatar in the scene, also those that aren't posed here, and nothing would put them
        /// back. One set to Always Animate doesn't wait to be seen, and is left alone. Asked before each camera draws: an avatar
        /// may have come since. AnimationMode keeps the setting out of the scene's file and puts it back.
        /// </summary>
        public void HoldAnimators()
        {
            if (!IsActive) return;
#if UNITY_6000_7_OR_NEWER
            var all = Object.FindObjectsByType<Animator>();
#else
            var all = Object.FindObjectsByType<Animator>(FindObjectsSortMode.None);
#endif
            foreach (var animator in all) Hold(animator);
            // Those in a preview scene aren't found.
            foreach (var rig in _held.Keys)
                if (rig.Animator != null) Hold(rig.Animator);
        }

        private void Hold(Animator animator)
        {
            var mode = animator.cullingMode;
            if (mode == AnimatorCullingMode.AlwaysAnimate || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null) return;
            if (!_animators.ContainsKey(animator))
            {
                var property = new SerializedObject(animator).FindProperty(kCulling);
                AnimationMode.AddPropertyModification(EditorCurveBinding.DiscreteCurve(string.Empty, typeof(Animator), kCulling),
                    new PropertyModification { target = animator, propertyPath = kCulling, value = ((int)mode).ToString() }, property != null && property.prefabOverride);
            }
            // Set by the user meanwhile: then that is what it gets back.
            _animators[animator] = mode;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        }

        /// <summary>
        /// Gives one avatar back. AnimationMode only gives back all it has at once, so the preview starts anew, and the others
        /// have to be shown again. Returns whether that is so.
        /// </summary>
        public bool Drop(PoseRig rig)
        {
            if (!_held.TryGetValue(rig, out var held)) return false;
            if (rig.Animator == null)
            {
                _held.Remove(rig);
                Remember(rig, held);
                return false;
            }
            bool active = IsActive;
            Stop();
            return active && Start();
        }

        /// <summary>An avatar was deleted while it was posed. Undoing that may bring it back in this pose, also once this preview is over.</summary>
        private static void Remember(PoseRig rig, Held held)
        {
            var stood = new PoseDeleted.Stood { animator = rig.Animator };
            foreach (var pair in held.Links)
            {
                var (position, rotation) = pair.Value;
                stood.links.Add(new PoseDeleted.Turned { at = pair.Key.Source, position = position, rotation = rotation });
            }
            foreach (var pair in held.Shapes)
            {
                var (renderer, index) = pair.Key;
                stood.shapes.Add(new PoseDeleted.Shaped { on = renderer, index = index, first = pair.Value.First, own = pair.Value.Was, shown = pair.Value.Shown });
            }
            PoseDeleted.Keep(stood);
        }

        /// <summary>An avatar that was deleted while it was posed is here again: it stands as before the preview.</summary>
        public void GiveBack(Animator animator) => PoseDeleted.GiveBack(animator);

        /// <summary>AnimationMode has done this already, unless something else sampled in it meanwhile.</summary>
        private void PutBack()
        {
            foreach (var held in _held.Values) PutBack(held);
            foreach (var pair in _animators)
                if (pair.Key != null && pair.Key.cullingMode != pair.Value) pair.Key.cullingMode = pair.Value;
        }

        private static void PutBack(Held held)
        {
            foreach (var pair in held.Links)
            {
                var source = pair.Key.Source;
                var (position, rotation) = pair.Value;
                if (source == null || source.localPosition.Equals(position) && source.localRotation.Equals(rotation)) continue;
                source.localPosition = position;
                source.localRotation = rotation;
            }
            foreach (var pair in held.Shapes)
            {
                var (renderer, index) = pair.Key;
                if (!Has(renderer, index) || renderer.GetBlendShapeWeight(index) == pair.Value.Own) continue;
                renderer.SetBlendShapeWeight(index, pair.Value.Own);
                if (pair.Value.Own == pair.Value.First) continue;
                // Unity took the edit for a part of the preview: only now it is one of the scene.
                EditorUtility.SetDirty(renderer);
                if (PrefabUtility.IsPartOfPrefabInstance(renderer)) PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
        }

        // ── A copy made meanwhile ──

        /// <summary>
        /// What another tool has just copied, if this preview has a hand in it: a posed avatar, one whose Animator is held still, or
        /// what such a one is in. Null otherwise. The copy still has all its objects, and its name with something added.
        /// </summary>
        public Transform OriginalOf(Transform copy)
        {
            if (!IsActive) return null;
            string name = copy.name;
            Transform found = null;
            int least = int.MaxValue;
            foreach (var rig in _held.Keys) Look(rig.Animator);
            foreach (var animator in _animators.Keys) Look(animator);
            return found;

            void Look(Animator animator)
            {
                for (var at = animator != null ? animator.transform : null; at != null; at = at.parent)
                {
                    // One with the very same name is an earlier copy, unless this isn't a copy at all but the avatar.
                    if (at != copy && (at.name.Length >= name.Length || !name.StartsWith(at.name, System.StringComparison.Ordinal))) continue;
                    int apart = Apart(at, copy);
                    // Of several alike the one that stands like it; "Avatar (1)" also begins like "Avatar".
                    if (apart < 0 || apart > least || apart == least && at.name.Length <= found.name.Length) continue;
                    found = at;
                    least = apart;
                }
            }
        }

        /// <summary>How many of the objects below them stand differently; -1 when those aren't the same ones.</summary>
        private static int Apart(Transform one, Transform other)
        {
            if (one.childCount != other.childCount) return -1;
            int apart = 0;
            for (int i = 0; i < one.childCount; i++)
            {
                Transform a = one.GetChild(i), b = other.GetChild(i);
                int below = a.name == b.name ? Apart(a, b) : -1;
                if (below < 0) return -1;
                apart += below;
                if (a.localPosition != b.localPosition || a.localRotation != b.localRotation) apart++;
            }
            return apart;
        }

        /// <summary>Has the copy stand as its original does now that the preview is over. Where the whole of it stands is its own.</summary>
        public static void Align(Transform original, Transform copy)
        {
            if (original.TryGetComponent(out Animator animator) && copy.TryGetComponent(out Animator copied) && copied.cullingMode != animator.cullingMode)
                copied.cullingMode = animator.cullingMode;
            if (original.TryGetComponent(out SkinnedMeshRenderer renderer) && copy.TryGetComponent(out SkinnedMeshRenderer other))
                for (int i = 0; Has(renderer, i) && Has(other, i); i++)
                {
                    float own = renderer.GetBlendShapeWeight(i);
                    if (other.GetBlendShapeWeight(i) != own) other.SetBlendShapeWeight(i, own);
                }
            for (int i = 0; i < original.childCount && i < copy.childCount; i++)
            {
                Transform from = original.GetChild(i), to = copy.GetChild(i);
                if (!to.localPosition.Equals(from.localPosition)) to.localPosition = from.localPosition;
                if (!to.localRotation.Equals(from.localRotation)) to.localRotation = from.localRotation;
                Align(from, to);
            }
        }

        /// <summary>Ends a preview that lost its window (a crash or reload in between).</summary>
        public static void StopLeftovers()
        {
            foreach (var driver in Resources.FindObjectsOfTypeAll<AnimationModeDriver>())
            {
                if (driver == null || driver.name != kDriver) continue;
                if (AnimationMode.InAnimationMode(driver)) AnimationMode.StopAnimationMode(driver);
                Object.DestroyImmediate(driver);
            }
        }

        /// <summary>Puts the pose the rig's copy stands in on the avatar.</summary>
        public void Show(PoseRig rig, PoseData pose)
        {
            if (!IsActive) return;
            var held = Of(rig).Links;
            foreach (var link in rig.Posed)
            {
                Drive(held, link);
                Move(link);
            }
            foreach (var extra in pose.extras)
                if (rig.Find(extra.path) is Link link) Drive(held, link);
            // Also the ones turned before, which now stand as in the scene again.
            foreach (var link in held.Keys)
                if (!link.IsHuman) Move(link);
        }

        private static void Move(Link link)
        {
            if (link.Source == null) return;
            link.Source.localPosition = link.Copy.localPosition;
            link.Source.localRotation = link.Copy.localRotation;
        }

        /// <summary>Has AnimationMode remember the transform, to put it back when it stops.</summary>
        private static void Drive(Dictionary<Link, (Vector3, Quaternion)> held, Link link)
        {
            if (link.Source == null || held.ContainsKey(link)) return;
            held.Add(link, (link.Source.localPosition, link.Source.localRotation));
            foreach (string property in kMoved)
                AnimationMode.AddEditorCurveBinding(link.Source.gameObject, EditorCurveBinding.FloatCurve(string.Empty, typeof(Transform), property));
        }

        /// <summary>The source clip's expression. A shape the user has changed since it was shown stays as it is.</summary>
        public void ShowShapes(PoseRig rig, List<KeptCurve> kept)
        {
            if (!IsActive) return;
            var held = Of(rig);
            Reread(held);
            foreach (var shape in held.Shapes.Values) shape.Next = null;
            foreach (var curve in kept)
            {
                string name = curve.Shape;
                var renderer = name != null && rig.Find(curve.path) is Link link && link.Source != null ? link.Source.GetComponent<SkinnedMeshRenderer>() : null;
                int index = renderer != null && renderer.sharedMesh != null ? renderer.sharedMesh.GetBlendShapeIndex(name) : -1;
                if (index < 0) continue;
                if (!held.Shapes.TryGetValue((renderer, index), out var shape))
                {
                    float own = renderer.GetBlendShapeWeight(index);
                    held.Shapes.Add((renderer, index), shape = new Shape { First = own, Own = own, Was = own, Shown = own });
                    AnimationMode.AddEditorCurveBinding(renderer.gameObject, EditorCurveBinding.FloatCurve(string.Empty, typeof(SkinnedMeshRenderer), curve.property));
                }
                shape.Next = curve.value;
            }
            foreach (var pair in held.Shapes)
            {
                var (renderer, index) = pair.Key;
                var shape = pair.Value;
                if (!Has(renderer, index) || shape.IsTheirs && shape.Next == shape.Clip) continue;
                renderer.SetBlendShapeWeight(index, shape.Next ?? shape.Own);
                shape.Was = shape.Own;
                shape.Clip = shape.Next;
                shape.Shown = renderer.GetBlendShapeWeight(index);
                shape.IsTheirs = false;
            }
        }

        /// <summary>Which shapes don't have the value shown last: the user, or Undo, has set those.</summary>
        private static void Reread(Held held)
        {
            foreach (var pair in held.Shapes)
            {
                var (renderer, index) = pair.Key;
                var shape = pair.Value;
                if (!Has(renderer, index)) continue;
                float now = renderer.GetBlendShapeWeight(index);
                shape.IsTheirs = now != shape.Shown;
                shape.Own = shape.IsTheirs ? now : shape.Was;
            }
        }

        internal static bool Has(SkinnedMeshRenderer renderer, int index) => renderer != null && renderer.sharedMesh != null && index < renderer.sharedMesh.blendShapeCount;
    }
}
