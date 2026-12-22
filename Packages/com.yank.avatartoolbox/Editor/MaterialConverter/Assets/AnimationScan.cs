using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.MaterialConverter
{
    /// <summary>Finds the animations that move values of the materials on some renderers. Every step looks into one component, controller or clip; nothing is changed. What a clip animates is kept until the clip is edited.</summary>
    internal sealed class AnimationScan
    {
        /// <summary>One value that an animation moves: the property, without the part of a color or vector.</summary>
        internal readonly struct Hit : IEquatable<Hit>
        {
            public readonly AnimationClip clip;
            public readonly string property;
            public Hit(AnimationClip clip, string property) { this.clip = clip; this.property = property; }
            public bool Equals(Hit other) => ReferenceEquals(clip, other.clip) && property == other.property;
            public override bool Equals(object o) => o is Hit other && Equals(other);
            public override int GetHashCode() => clip.GetHashCode() * 31 + property.GetHashCode();
        }

        const string kPrefix = "material.", kCode = "animated", kCodeOne = "animatedOne";
        const int kLines = 20;

        /// <summary>How many steps were made, for tests.</summary>
        internal static int Steps;

        static readonly List<Hit> s_none = new List<Hit>();

        readonly Dictionary<AnimationClip, (int edits, List<(string path, Type type, string property)> values)> _clips = new Dictionary<AnimationClip, (int, List<(string, Type, string)>)>();
        readonly Dictionary<Renderer, List<Hit>> _hits = new Dictionary<Renderer, List<Hit>>();
        IEnumerator _work;

        /// <summary>Everything that was begun is found.</summary>
        public bool IsDone => _work == null;
        public bool HasHits => _hits.Count > 0;
        public IReadOnlyList<Hit> Of(Renderer renderer) => _hits.TryGetValue(renderer, out var hits) ? hits : s_none;

        /// <summary>Starts again for other renderers; what is known about the clips stays.</summary>
        public void Begin(IEnumerable<Renderer> renderers)
        {
            _hits.Clear();
            var wanted = new HashSet<Renderer>(renderers.Where(r => r != null));
            _work = wanted.Count > 0 ? Work(wanted) : null;
        }

        /// <summary>Returns false when all is found.</summary>
        public bool Step(double seconds)
        {
            double end = EditorApplication.timeSinceStartup + seconds;
            while (_work != null)
            {
                Steps++;
                try { if (!_work.MoveNext()) _work = null; }
                catch (Exception e) { Debug.LogException(e); _work = null; }
                if (EditorApplication.timeSinceStartup >= end) break;
            }
            return _work != null;
        }

        IEnumerator Work(HashSet<Renderer> wanted)
        {
            foreach (var avatar in wanted.GroupBy(r => TopOf(r.transform)).ToList())
            {
                var top = avatar.Key;
                var renderers = avatar.ToList();
                var motions = new List<(Object motion, Transform at)>();
                foreach (var component in top != null ? top.GetComponentsInChildren<Component>(true) : Array.Empty<Component>())
                {
                    if (component == null || !(component is Animator || component is Animation || component is MonoBehaviour)) continue;
                    foreach (var motion in MotionsOf(component)) motions.Add((motion, component.transform));
                    yield return null;
                }
                var seen = new HashSet<(AnimationClip, Transform)>();
                foreach (var (motion, at) in motions.Distinct())
                {
                    if (motion == null) continue;
                    var clips = new HashSet<AnimationClip>();
                    Collect(motion, clips, 0);
                    yield return null;
                    foreach (var clip in clips)
                    {
                        if (clip == null || at == null || top == null || !seen.Add((clip, at))) continue;
                        foreach (var (path, type, property) in ValuesOf(clip))
                            foreach (var renderer in Find(path, type, at, top, renderers))
                                if (wanted.Contains(renderer)) Add(renderer, new Hit(clip, property));
                        yield return null;
                    }
                }
            }
        }

        void Add(Renderer renderer, Hit hit)
        {
            if (!_hits.TryGetValue(renderer, out var hits)) _hits[renderer] = hits = new List<Hit>();
            if (!hits.Contains(hit)) hits.Add(hit);
        }

        // ── Where animations are ──

        /// <summary>The avatar; where there is none, the highest object that can play an animation.</summary>
        static Transform TopOf(Transform at)
        {
            Transform top = at.root;
            for (; at != null; at = at.parent)
            {
                // By name: the toolbox must not need the SDK.
                if (at.GetComponent("VRCAvatarDescriptor") != null) return at;
                if (at.TryGetComponent(out Animator _) || at.TryGetComponent(out Animation _)) top = at;
            }
            return top;
        }

        /// <summary>The descriptor of an avatar, Modular Avatar, VRCFury and the like keep theirs in fields of their own, so all fields are looked at.</summary>
        internal static IEnumerable<Object> MotionsOf(Object holder)
        {
            if (holder is Animator animator) return new Object[] { animator.runtimeAnimatorController }.Where(m => m != null);
            if (holder is Animation animation) return AnimationUtility.GetAnimationClips(animation.gameObject).Where(c => c != null);
            var found = new List<Object>();
            using (var saved = new SerializedObject(holder))
            {
                var seen = new HashSet<long>();
                var at = saved.GetIterator();
                for (bool more = at.Next(true); more; more = at.Next(GoesDeeper(at, seen)))
                {
                    // Only these are loaded: "PPtr<$RuntimeAnimatorController>", "PPtr<$Motion>", "PPtr<$Object>".
                    if (at.propertyType != SerializedPropertyType.ObjectReference || !CanBeMotion(at.type)) continue;
                    var value = at.objectReferenceValue;
                    if (value is Motion || value is RuntimeAnimatorController) found.Add(value);
                }
            }
            return found;
        }

        static bool CanBeMotion(string type) => type.Contains("Anim") || type.Contains("Motion") || type.Contains("BlendTree") || type.EndsWith("$Object>", StringComparison.Ordinal) || type == "PPtr<Object>";

        /// <summary>Not into texts and lists of numbers, and not twice into an object that is referred to more than once: such references can go in a circle.</summary>
        static bool GoesDeeper(SerializedProperty at, HashSet<long> seen)
        {
            if (at.propertyType == SerializedPropertyType.ManagedReference) return seen.Add(at.managedReferenceId);
            if (at.propertyType != SerializedPropertyType.Generic) return false;
            if (!at.isArray) return true;
            string element = at.arrayElementType;
            // Classes and structs have a name of their own, numbers a short one in lower case.
            return element.StartsWith("PPtr<", StringComparison.Ordinal) ? CanBeMotion(element) : element.Length > 0 && char.IsUpper(element[0]) && !element.StartsWith("UInt", StringComparison.Ordinal) && !element.StartsWith("SInt", StringComparison.Ordinal)
                || element.StartsWith("managedReference", StringComparison.Ordinal);
        }

        static void Collect(Object motion, HashSet<AnimationClip> clips, int depth)
        {
            if (motion is AnimationClip clip) clips.Add(clip);
            else if (motion is RuntimeAnimatorController controller) clips.UnionWith(controller.animationClips.Where(c => c != null));
            else if (motion is BlendTree tree && depth < 32) foreach (var child in tree.children) if (child.motion != null) Collect(child.motion, clips, depth + 1);
        }

        // ── What they animate ──

        List<(string path, Type type, string property)> ValuesOf(AnimationClip clip)
        {
            int edits = EditorUtility.GetDirtyCount(clip);
            if (_clips.TryGetValue(clip, out var known) && known.edits == edits) return known.values;
            var values = AnimationUtility.GetCurveBindings(clip).Where(b => b.propertyName.StartsWith(kPrefix, StringComparison.Ordinal) && typeof(Renderer).IsAssignableFrom(b.type))
                .Select(b => (b.path, b.type, PropertyOf(b.propertyName))).Distinct().ToList();
            _clips[clip] = (edits, values);
            return values;
        }

        /// <summary>"material._Color.r" → "_Color".</summary>
        internal static string PropertyOf(string binding)
        {
            int end = binding.IndexOf('.', kPrefix.Length);
            return end < 0 ? binding.Substring(kPrefix.Length) : binding.Substring(kPrefix.Length, end - kPrefix.Length);
        }

        /// <summary>Paths start at the object that plays the animation, or at the avatar. One that leads nowhere may be put right when the avatar is built, so there the name of the object has to do.</summary>
        static IEnumerable<Renderer> Find(string path, Type type, Transform at, Transform top, List<Renderer> all)
        {
            var found = path.Length == 0 ? at : at.Find(path);
            if (found == null && at != top) found = top.Find(path);
            if (found != null) return found.TryGetComponent(type, out var component) && component is Renderer renderer ? new[] { renderer } : Array.Empty<Renderer>();
            string name = path.Substring(path.LastIndexOf('/') + 1);
            return all.Where(r => r != null && r.name == name && type.IsInstanceOfType(r));
        }

        // ── The line in the report ──

        public static bool IsCode(string code) => code == kCode || code == kCodeOne;

        /// <summary>The animations that do nothing to the new material, as a warning: the value is gone, or is called something else. Null when there are none.</summary>
        /// <param name="item">After it was written, and before the conversion is disposed.</param>
        public static ReportRow Broken(ConversionItem item, IEnumerable<Hit> hits)
        {
            var native = item.model?.native;
            if (item.report == null || native == null || item.result == null) return null;
            var declared = new HashSet<string>(native.props.Select(p => p.name));
            var broken = new List<(AnimationClip clip, string text)>();
            foreach (var hit in hits)
            {
                string name = Unlocked(hit.property, native, declared);
                bool renamed = name != hit.property;
                // Tiling and offset are a vector of their own in an animation, but belong to the texture.
                if (!declared.Contains(name) && name.EndsWith("_ST", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 3);
                // The other materials of a renderer get the value as well, and it can be meant for one of those.
                if (!declared.Contains(name)) continue;
                // In Map Only no number goes over, but what an animation sets is set all the same.
                bool kept = item.native || item.options?.mapOnly == true ? item.result.shader.FindPropertyIndex(name) >= 0 : IsKept(item, name);
                if (kept && !renamed) continue;
                var now = kept ? new List<string> { name } : item.report.rows.Where(r => r.sources.Contains(name)).SelectMany(r => r.targets).Where(t => t != name).Distinct().ToList();
                broken.Add((hit.clip, now.Count == 0 ? hit.property : hit.property + " → " + string.Join(", ", now)));
            }
            if (broken.Count == 0) return null;
            var lines = broken.GroupBy(b => b.clip).Select(g => (g.Key != null ? g.Key.name : string.Empty) + ": " + string.Join(", ", g.Select(b => b.text).Distinct())).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
            string tip = string.Join("\n", lines.Take(kLines)) + (lines.Count > kLines ? "\n…" : string.Empty);
            return new ReportRow { kind = ReportKind.Warning, code = lines.Count == 1 ? kCodeOne : kCode, args = new[] { lines.Count.ToString(), tip } };
        }

        /// <summary>The same name and the same meaning. An animated number arrives as it is, whatever the flags of the property (v1 §11.4).</summary>
        static bool IsKept(ConversionItem item, string name)
        {
            var rows = item.report.rows.Where(r => r.kind == ReportKind.Field && r.sources.Contains(name)).ToList();
            // In a gamma project no row is exact.
            return rows.Count > 0 && rows.All(r => r.targets.Contains(name) && (r.grade == Grade.Exact || r.grade == Grade.Approx && item.model.source.gammaProject));
        }

        /// <summary>Poiyomi can give an animated property another name in a locked material: that of the property with a suffix.</summary>
        static string Unlocked(string property, NativeBag native, HashSet<string> declared)
        {
            foreach (string tag in new[] { "thry_locked_rename_suffix", "thry_rename_suffix" })
            {
                if (!native.overrideTags.TryGetValue(tag, out string suffix) || string.IsNullOrEmpty(suffix) || !property.EndsWith("_" + suffix, StringComparison.Ordinal)) continue;
                string name = property.Substring(0, property.Length - suffix.Length - 1);
                if (native.overrideTags.TryGetValue(name + "Animated", out string mark) && mark == "2") { declared.Add(name); return name; }
            }
            return property;
        }
    }
}
