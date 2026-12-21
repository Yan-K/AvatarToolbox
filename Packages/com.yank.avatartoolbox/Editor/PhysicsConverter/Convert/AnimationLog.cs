using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public enum BindingReason
    {
        /// <summary>The original is off or gone, so the curve does nothing any more.</summary>
        ComponentReplaced,
        /// <summary>The original is kept turned off, and the animation turns it on again.</summary>
        ReEnablesOriginal,
        /// <summary>The component has moved, so turning the old object on and off makes no difference to it.</summary>
        HostNoLongerMatters,
    }

    /// <summary>Animated properties of an object that will not work after the conversion.</summary>
    public sealed class BrokenBinding
    {
        public GameObject Object;
        /// <summary>The type the curve is bound to; GameObject for its active state.</summary>
        public Type Type;
        /// <summary>What the property's name starts with; null = all of that type.</summary>
        public string Property;
        public BindingReason Reason;
        /// <summary>The object with the new component; Null = the same one.</summary>
        public ObjectRef MovedTo;
    }

    public sealed class AnimationHit
    {
        public AnimationClip Clip;
        public string Path, Property;
        public Type Type;
        public BindingReason Reason;
        public SourceItem Item;
        /// <summary>The name of the object with the new component; null = the same one.</summary>
        public string MovedTo;
    }

    /// <summary>The bindings of all clips that the sources use, by object. Reads only.</summary>
    public sealed class AnimationIndex
    {
        private readonly struct Curve
        {
            public readonly AnimationClip Clip;
            public readonly EditorCurveBinding Binding;
            public Curve(AnimationClip clip, EditorCurveBinding binding) { Clip = clip; Binding = binding; }
        }

        private readonly Dictionary<GameObject, List<Curve>> _curves = new Dictionary<GameObject, List<Curve>>();
        private readonly HashSet<(GameObject, AnimationClip, string, string, Type)> _known = new HashSet<(GameObject, AnimationClip, string, string, Type)>();

        /// <summary>False when the user stopped the reading, so that nothing is known of the animations.</summary>
        public bool IsComplete { get; private set; } = true;

        private AnimationIndex() { }

        /// <summary>
        /// Looks at the components of the whole avatar that a source belongs to, not only at the source. A clip counts wherever a
        /// component refers to it or to its controller, so it makes no difference which tool the component is from.
        /// </summary>
        public static AnimationIndex Build(IReadOnlyList<SourceRoot> roots)
        {
            var index = new AnimationIndex();
            var clips = new Dictionary<RuntimeAnimatorController, AnimationClip[]>();
            var bindings = new Dictionary<AnimationClip, EditorCurveBinding[]>();
            var objects = new Dictionary<(Transform, string), GameObject>();
            var done = new HashSet<(Transform, bool, AnimationClip)>();
            var seen = new HashSet<Component>();
            var progress = new Progress();

            foreach (var root in roots)
                foreach (var component in References.AvatarOf(root).GetComponentsInChildren<Component>(true))
                {
                    if (!component || component is Transform || !seen.Add(component)) continue;
                    var used = ClipsOf(component, clips);
                    if (used.Count == 0) continue;

                    // Only these two go by their own object for sure. With others it depends on their settings, so every Animator
                    // above is tried, the nearest first.
                    var own = component.transform;
                    bool alone = component is Animator || component is Animation;
                    var places = alone ? new List<Transform>() : component.GetComponentsInParent<Animator>(true).Select(a => a.transform).ToList();
                    if (!places.Contains(own)) places.Add(own);
                    foreach (var clip in used)
                    {
                        if (!done.Add((own, alone, clip))) continue;
                        if (!bindings.TryGetValue(clip, out var all))
                        {
                            if (progress.IsCancelled(clip, bindings.Count, clips)) return new AnimationIndex { IsComplete = false };
                            bindings.Add(clip, all = AnimationUtility.GetCurveBindings(clip).Concat(AnimationUtility.GetObjectReferenceCurveBindings(clip)).Where(b => b.type != null).ToArray());
                        }
                        foreach (var binding in all)
                        {
                            var target = places.Select(p => ObjectAt(p, binding.path, objects)).FirstOrDefault(o => o);
                            if (target) index.Add(target, new Curve(clip, binding));
                        }
                    }
                }
            return index;
        }

        /// <summary>A bar for avatars with hundreds of clips. It is not worth a flash for the others.</summary>
        private sealed class Progress
        {
            private const double kPatience = 1, kStep = .1;
            private double _next = EditorApplication.timeSinceStartup + kPatience;

            public bool IsCancelled(AnimationClip clip, int done, Dictionary<RuntimeAnimatorController, AnimationClip[]> found)
            {
                double now = EditorApplication.timeSinceStartup;
                if (now < _next) return false;
                _next = now + kStep;
                int all = found.Values.Sum(clips => clips.Length);
                return EditorUtility.DisplayCancelableProgressBar(YanKLocalization.L("ypcReading", "Reading animations"), clip.name, all > 0 ? Mathf.Clamp01((float)done / all) : 0f);
            }
        }

        private static HashSet<AnimationClip> ClipsOf(Component component, Dictionary<RuntimeAnimatorController, AnimationClip[]> known)
        {
            var clips = new HashSet<AnimationClip>();
            foreach (var reference in References.Of(component))
            {
                if (reference is AnimationClip clip) clips.Add(clip);
                if (!(reference is RuntimeAnimatorController controller)) continue;
                if (!known.TryGetValue(controller, out var all)) known.Add(controller, all = controller.animationClips);
                foreach (var one in all)
                    if (one) clips.Add(one);
            }
            return clips;
        }

        private static GameObject ObjectAt(Transform from, string path, Dictionary<(Transform, string), GameObject> known)
        {
            if (known.TryGetValue((from, path), out var found)) return found;
            var at = string.IsNullOrEmpty(path) ? from : from.Find(path);
            found = at ? at.gameObject : null;
            known.Add((from, path), found);
            return found;
        }

        private void Add(GameObject target, Curve curve)
        {
            // Several components can refer to the same controller.
            if (!_known.Add((target, curve.Clip, curve.Binding.path, curve.Binding.propertyName, curve.Binding.type))) return;
            if (!_curves.TryGetValue(target, out var curves)) _curves.Add(target, curves = new List<Curve>());
            curves.Add(curve);
        }

        public bool Has(GameObject target, Type type, string propertyPrefix = null) => Find(target, type, propertyPrefix).Any();

        /// <summary>Whether a clip turns any of these objects on or off.</summary>
        public bool TurnsOnOrOff(IEnumerable<GameObject> objects) => objects.Any(o => Has(o, typeof(GameObject), "m_IsActive"));

        public IReadOnlyList<AnimationHit> Match(BrokenBinding binding, SourceItem item) =>
            Find(binding.Object, binding.Type, binding.Property).Select(curve => new AnimationHit
            {
                Clip = curve.Clip,
                Path = curve.Binding.path,
                Property = curve.Binding.propertyName,
                Type = curve.Binding.type,
                Reason = binding.Reason,
                Item = item,
                MovedTo = binding.MovedTo.Existing ? binding.MovedTo.Existing.name : null,
            }).ToArray();

        private IEnumerable<Curve> Find(GameObject target, Type type, string prefix)
        {
            if (!target || !_curves.TryGetValue(target, out var curves)) return Enumerable.Empty<Curve>();
            return curves.Where(c => c.Binding.type.IsAssignableFrom(type) && (prefix == null || c.Binding.propertyName.StartsWith(prefix, StringComparison.Ordinal)));
        }
    }
}
