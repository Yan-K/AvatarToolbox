using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Where two systems give different results from the same numbers. Each check returns null when there is no difference. They look
    /// at the current pose; nothing is told when a later pose makes a difference.
    /// </summary>
    public static class ConstraintChecks
    {
        /// <param name="spec">In its final form: the kind that is written.</param>
        public static IEnumerable<Issue> All(ConstraintSpec spec, SystemId target) =>
            new[] { WeightSum(spec, target), Mixing(spec, target), Mirrored(spec, target), LimitedAxes(spec), NoUp(spec, target) }.Where(issue => issue != null);

        /// <summary>Unity and VRChat don't make up for weights that add up to less than 1, ImitatedConstraint does.</summary>
        public static Issue WeightSum(ConstraintSpec spec, SystemId target)
        {
            if (spec.System == SystemId.ImitatedConstraint || !ConstraintMath.IsPartial(spec, out float sum)) return null;

            bool differs;
            if (target != SystemId.ImitatedConstraint)
                // The offset shrinks with the weights in VRChat, but only under a scaled parent.
                differs = spec.Kind == ConstraintKind.Position && spec.PositionOffset != Vector3.zero
                    && spec.Target.parent && spec.Target.parent.lossyScale != Vector3.one;
            else if (spec.Kind == ConstraintKind.Parent) differs = spec.PositionAxes != Axes.None;
            else if (spec.Kind == ConstraintKind.Scale) differs = spec.ScaleOffset != Vector3.one;
            else differs = spec.Kind != ConstraintKind.Rotation;
            return differs ? WeightSum(sum, target) : null;
        }

        public static Issue WeightSum(float sum, SystemId target) =>
            new Issue(IssueLevel.Warning, "ypcWeightSum", "The source weights add up to {0}. {1} positions this differently", sum, target);

        /// <summary>Rotations are mixed all at once in Unity and VRChat and one after the other in ImitatedConstraint, scales by factors or by sums.</summary>
        public static Issue Mixing(ConstraintSpec spec, SystemId target)
        {
            if (!IsWithImitated(spec, target)) return null;
            bool local = spec.SolveInLocalSpace, differs = false;
            var sources = ConstraintMath.Pulling(spec).ToList();
            if (spec.Kind == ConstraintKind.Scale)
                differs = sources.Exists(s => !IsNear(ScaleOf(s.Transform, local), ScaleOf(sources[0].Transform, local)));
            else if (spec.RotationAxes != Axes.None && (spec.Kind == ConstraintKind.Rotation || spec.Kind == ConstraintKind.Parent))
            {
                var rotations = sources.ConvertAll(s => (local ? s.Transform.localRotation : s.Transform.rotation)
                    * Quaternion.Euler(spec.Kind == ConstraintKind.Parent ? s.RotationOffset : spec.RotationOffset));
                if (rotations.Count == 2) differs = sources[0].Weight != sources[1].Weight && Quaternion.Angle(rotations[0], rotations[1]) > 60f;
                else
                    for (int i = 0; i < rotations.Count; i++)
                        for (int j = i + 1; j < rotations.Count; j++) differs |= Quaternion.Angle(rotations[i], rotations[j]) > 30f;

                if (spec.Weight != 0f && spec.Weight != 0.5f && spec.Weight != 1f)
                {
                    var parent = spec.Target.parent;
                    var rest = (local || !parent ? Quaternion.identity : parent.rotation) * Quaternion.Euler(spec.RotationAtRest);
                    differs |= rotations.Exists(r => Quaternion.Angle(rest, r) > 60f);
                }
            }
            else if (spec.RotationAxes != Axes.None && (spec.Kind == ConstraintKind.Aim || spec.Kind == ConstraintKind.LookAt))
                // How far it turns from rest is not known here, so any weight in between counts.
                differs = sources.Count > 0 && spec.Weight != 0f && spec.Weight != 1f;
            return differs ? new Issue(IssueLevel.Approximate, "ypcMixing", "{0} mixes rotations and scales differently", target) : null;
        }

        /// <summary>Under a parent with a negative scale every system turns in its own way.</summary>
        public static Issue Mirrored(ConstraintSpec spec, SystemId target)
        {
            var parent = spec.Target.parent;
            if (!parent || !IsNegative(parent.lossyScale) || !ConstraintMath.Turns(spec.Kind)) return null;
            // Between Unity and VRChat only the offset differs, and for a Parent not even that.
            if (!IsWithImitated(spec, target) && (spec.Kind == ConstraintKind.Parent || spec.RotationOffset == Vector3.zero && spec.Roll == 0f)) return null;

            var mirror = parent;
            while (mirror.parent && !IsNegative(mirror.localScale)) mirror = mirror.parent;
            return new Issue(IssueLevel.Warning, "ypcMirrored", "{0} has a negative scale. The result may be mirrored", mirror).About(mirror);
        }

        /// <summary>The same rotation has two sets of angles, and the axes that are on can come from the other one.</summary>
        public static Issue LimitedAxes(ConstraintSpec spec) =>
            ConstraintMath.Turns(spec.Kind) && spec.RotationAxes != Axes.None && spec.RotationAxes != Axes.All
                ? new Issue(IssueLevel.Warning, "ypcLimitedAxes", "Only some rotation axes are on. It can flip after turning more than 90°") : null;

        /// <summary>ImitatedConstraint starts from the current rotation when there is no up direction.</summary>
        public static Issue NoUp(ConstraintSpec spec, SystemId target) =>
            spec.Kind == ConstraintKind.Aim && spec.WorldUp == WorldUp.None && IsWithImitated(spec, target) ? NoUp() : null;

        public static Issue NoUp() => new Issue(IssueLevel.Warning, "ypcNoUp", "No up direction: the twist can differ");

        /// <summary>Adds something that can be selected from the list.</summary>
        internal static Issue About(this Issue issue, params Object[] objects)
        {
            issue.Objects.AddRange(objects);
            return issue;
        }

        private static bool IsWithImitated(ConstraintSpec spec, SystemId target) =>
            spec.System == SystemId.ImitatedConstraint != (target == SystemId.ImitatedConstraint);

        private static Vector3 ScaleOf(Transform t, bool local) => local ? t.localScale : t.lossyScale;

        private static bool IsNear(Vector3 a, Vector3 b) => (a - b).magnitude <= 0.001f * Mathf.Max(a.magnitude, b.magnitude);

        private static bool IsNegative(Vector3 scale) => scale.x < 0f || scale.y < 0f || scale.z < 0f;
    }
}
