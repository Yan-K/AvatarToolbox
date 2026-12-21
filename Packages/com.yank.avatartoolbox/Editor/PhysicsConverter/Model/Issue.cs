using System;
using System.Collections.Generic;

namespace YanK.PhysicsConverter
{
    public enum IssueLevel
    {
        /// <summary>Something to know: what is added, where a component goes.</summary>
        Note = 0,
        /// <summary>Converted, but the result is not quite the same.</summary>
        Approximate = 1,
        /// <summary>The target cannot do this.</summary>
        Lost = 2,
        /// <summary>Converted, but it goes wrong in some cases.</summary>
        Warning = 3,
        /// <summary>The item is not converted, or converting it failed.</summary>
        Error = 4,
    }

    /// <summary>Something to tell about an item. The text is translated and put together only when it is shown.</summary>
    public sealed class Issue
    {
        public readonly IssueLevel Level;
        /// <summary>The key in the language files.</summary>
        public readonly string Key;
        /// <summary>The English text, with {0} for the arguments.</summary>
        public readonly string Fallback;
        /// <summary>Never null.</summary>
        public readonly object[] Args;
        /// <summary>The feature this speaks for, so that it is not listed as lost as well.</summary>
        public Feature Feature = Feature.None;
        /// <summary>
        /// Whether it is about physics or constraints, for one that names no system: where the window shows it. Null for one that
        /// names a system, which tells it, and for one about the sources as a whole.
        /// </summary>
        public Category? Category;
        /// <summary>The source's fields, as serialized paths.</summary>
        public readonly List<string> Fields = new List<string>();
        /// <summary>What can be selected from the list.</summary>
        public readonly List<UnityEngine.Object> Objects = new List<UnityEngine.Object>();

        public Issue(IssueLevel level, string key, string fallback, params object[] args)
        {
            Level = level;
            Key = key;
            Fallback = fallback;
            Args = args ?? Array.Empty<object>();
        }

        /// <summary>Adds an issue to a list; one that says the same as another only adds its fields and objects to that.</summary>
        public static void Add(List<Issue> issues, Issue issue)
        {
            var same = issues.Find(issue.SaysTheSame);
            if (same == null)
            {
                issues.Add(issue);
                return;
            }
            if (ReferenceEquals(same, issue)) return;
            foreach (string field in issue.Fields)
                if (!same.Fields.Contains(field)) same.Fields.Add(field);
            foreach (var o in issue.Objects)
                if (!same.Objects.Contains(o)) same.Objects.Add(o);
        }

        /// <summary>One that can be added to without changing this one.</summary>
        public Issue Copy()
        {
            var copy = new Issue(Level, Key, Fallback, Args) { Feature = Feature, Category = Category };
            copy.Fields.AddRange(Fields);
            copy.Objects.AddRange(Objects);
            return copy;
        }

        private bool SaysTheSame(Issue other)
        {
            if (Level != other.Level || Key != other.Key || Feature != other.Feature || Args.Length != other.Args.Length) return false;
            for (int i = 0; i < Args.Length; i++)
                if (!Equals(Args[i], other.Args[i])) return false;
            return true;
        }
    }

    /// <summary>
    /// What a source can make use of. Reading notes down what is in use, and the target has to say something about each; what it
    /// says nothing about is listed as lost. Every value needs its ypcFeature text in all languages.
    /// </summary>
    public enum Feature
    {
        None = 0,

        // Bone chains
        Return, Keep, AirDrag, Soften, Stiffness, Gravity, GravityFalloff, SecondGravity, GravityDirection,
        Inertia, InertiaReference, LimitCone, LimitHinge, LimitPolar, LimitRotation, SoftLimit,
        Stretch, Squish, StretchMotion, EndBone, Exclusions, IgnoreOthers, MultiChild, RootMotion,
        Radius, Colliders, GlobalCollision, CollisionFilter, Friction,
        Grab, Pose, GrabTuning, Parameters, AnimatedRest, ResetOnDisable, BlendWeight, DistanceDisable, UpdateMode,
        CrossLinks, SelfCollision, Wind, MaxDistance, Backstop, SpeedLimits, Teleport, Culling,

        // Colliders
        ColliderInside, ColliderTaper, ColliderSpheresOnly, ColliderSymmetry,

        // Constraints
        ConstraintTarget, LocalSpace, FreezeToWorld, RebakeOffsets, Smoothing, ConstraintOrder, ConstraintAxes,
        ConstraintLock, ComponentOffset, ScaleOffset,

        /// <summary>None of the above: the name of the field is shown instead.</summary>
        Other,
    }
}
