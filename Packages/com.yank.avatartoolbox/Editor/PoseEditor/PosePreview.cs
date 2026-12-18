using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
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
        private const string kDriver = "Pose Editor";
        private static readonly string[] kMoved =
        {
            "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z", "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w",
        };

        /// <summary>What an avatar stood like before, by what was moved.</summary>
        private sealed class Held
        {
            public readonly Dictionary<Link, (Vector3, Quaternion)> Links = new Dictionary<Link, (Vector3, Quaternion)>();
            public readonly Dictionary<(SkinnedMeshRenderer, int), float> Shapes = new Dictionary<(SkinnedMeshRenderer, int), float>();
        }

        private AnimationModeDriver _driver;
        private readonly Dictionary<PoseRig, Held> _held = new Dictionary<PoseRig, Held>();
        /// <summary>What avatars that were deleted meanwhile stood like. Undoing that may bring them back in the pose they were deleted in.</summary>
        private readonly Dictionary<PoseRig, Held> _deleted = new Dictionary<PoseRig, Held>();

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
            if (IsActive) return true;
            Stop();
            return false;
        }

        /// <summary>
        /// Only one preview can run. The one that does (Idle Master's, the Animation window's) makes way and gives its avatars
        /// back; its window sees that and switches its preview off.
        /// </summary>
        public static void StopOthers()
        {
            foreach (var other in Resources.FindObjectsOfTypeAll<AnimationModeDriver>())
                if (other != null && AnimationMode.InAnimationMode(other)) AnimationMode.StopAnimationMode(other);
            if (AnimationMode.InAnimationMode()) AnimationMode.StopAnimationMode();
        }

        public void Stop()
        {
            if (_driver != null)
            {
                if (AnimationMode.InAnimationMode(_driver))
                {
                    AnimationMode.StopAnimationMode(_driver);
                    PutBack();
                }
                Object.DestroyImmediate(_driver);
            }
            _driver = null;
            _held.Clear();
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
                _deleted[rig] = held;
                return false;
            }
            bool active = IsActive;
            Stop();
            return active && Start();
        }

        /// <summary>An avatar that was deleted while it was posed is here again: it stands as before the preview.</summary>
        public void GiveBack(Animator animator)
        {
            foreach (var rig in _deleted.Keys)
            {
                if (rig.Animator != animator) continue;
                PutBack(_deleted[rig]);
                _deleted.Remove(rig);
                return;
            }
        }

        /// <summary>AnimationMode has done this already, unless something else sampled in it meanwhile.</summary>
        private void PutBack()
        {
            foreach (var held in _held.Values) PutBack(held);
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
                if (renderer != null && renderer.GetBlendShapeWeight(index) != pair.Value) renderer.SetBlendShapeWeight(index, pair.Value);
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

        /// <summary>The source clip's expression.</summary>
        public void ShowShapes(PoseRig rig, List<KeptCurve> kept)
        {
            if (!IsActive) return;
            var held = Of(rig).Shapes;
            foreach (var pair in held)
                if (pair.Key.Item1 != null) pair.Key.Item1.SetBlendShapeWeight(pair.Key.Item2, pair.Value);
            foreach (var curve in kept)
            {
                string shape = curve.Shape;
                var renderer = shape != null && rig.Find(curve.path) is Link link && link.Source != null ? link.Source.GetComponent<SkinnedMeshRenderer>() : null;
                int index = renderer != null && renderer.sharedMesh != null ? renderer.sharedMesh.GetBlendShapeIndex(shape) : -1;
                if (index < 0) continue;
                if (!held.ContainsKey((renderer, index)))
                {
                    held.Add((renderer, index), renderer.GetBlendShapeWeight(index));
                    AnimationMode.AddEditorCurveBinding(renderer.gameObject, EditorCurveBinding.FloatCurve(string.Empty, typeof(SkinnedMeshRenderer), curve.property));
                }
                renderer.SetBlendShapeWeight(index, curve.value);
            }
        }
    }
}
