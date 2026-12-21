using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// How to say the same constraint in another way. Everything that changes a spec is for copies: a model that was read is planned
    /// again for every target.
    /// </summary>
    public static class ConstraintMath
    {
        public static bool Moves(ConstraintKind kind) => kind == ConstraintKind.Parent || kind == ConstraintKind.Position;
        public static bool Turns(ConstraintKind kind) => kind != ConstraintKind.Position && kind != ConstraintKind.Scale;

        /// <summary>With what its kind uses only; all else is at its default. <see cref="SourceModel.Used"/> is empty.</summary>
        public static ConstraintSpec Copy(ConstraintSpec model)
        {
            var copy = new ConstraintSpec
            {
                System = model.System, Host = model.Host, Enabled = model.Enabled,
                Kind = model.Kind, Target = model.Target, Active = model.Active, Locked = model.Locked, Weight = model.Weight, Order = model.Order,
                SolveInLocalSpace = model.SolveInLocalSpace, FreezeToWorld = model.FreezeToWorld,
                RebakeOffsetsWhenUnfrozen = model.RebakeOffsetsWhenUnfrozen, Smoothing = model.Smoothing,
            };
            bool parent = model.Kind == ConstraintKind.Parent;
            foreach (var source in model.Sources)
                copy.Sources.Add(new SourceSpec
                {
                    Transform = source.Transform,
                    Weight = source.Weight,
                    PositionOffset = parent ? source.PositionOffset : Vector3.zero,
                    RotationOffset = parent ? source.RotationOffset : Vector3.zero,
                });
            if (parent)
            {
                copy.ExtraPositionOffset = model.ExtraPositionOffset;
                copy.ExtraRotationOffset = model.ExtraRotationOffset;
            }
            if (Moves(model.Kind))
            {
                copy.PositionAtRest = model.PositionAtRest;
                copy.PositionAxes = model.PositionAxes;
                if (!parent) copy.PositionOffset = model.PositionOffset;
            }
            if (Turns(model.Kind))
            {
                copy.RotationAtRest = model.RotationAtRest;
                copy.RotationAxes = model.RotationAxes;
                if (!parent) copy.RotationOffset = model.RotationOffset;
            }
            if (model.Kind == ConstraintKind.Scale)
            {
                copy.ScaleAtRest = model.ScaleAtRest;
                copy.ScaleAxes = model.ScaleAxes;
                copy.ScaleOffset = model.ScaleOffset;
                copy.ScaleOffsetPasses = model.ScaleOffsetPasses;
            }
            if (model.Kind == ConstraintKind.Aim)
            {
                copy.AimAxis = model.AimAxis;
                copy.UpAxis = model.UpAxis;
                copy.WorldUp = model.WorldUp;
                copy.WorldUpVector = model.WorldUpVector;
                copy.UpObject = model.UpObject;
            }
            if (model.Kind == ConstraintKind.LookAt)
            {
                copy.UseUpObject = model.UseUpObject;
                copy.UpObject = model.UpObject;
                copy.Roll = model.Roll;
            }
            return copy;
        }

        /// <summary>All weights together, without those of empty sources.</summary>
        public static float WeightSum(ConstraintSpec spec) => spec.Sources.Where(s => s.Transform).Sum(s => s.Weight);

        /// <summary>
        /// Whether a single source has a weight below 1. Unity and VRChat don't make up for that where it is about positions: the result
        /// moves toward the origin. With several sources they divide by the sum, whatever it is.
        /// </summary>
        public static bool IsPartial(ConstraintSpec spec, out float sum)
        {
            sum = WeightSum(spec);
            return Pulling(spec).Count() == 1 && IsBelowOne(sum);
        }

        // Weights like 0.4 and 0.6 don't always add up to exactly 1.
        private static bool IsBelowOne(float sum) => sum > 0f && sum < 0.9999f;

        /// <summary>The sources that have a say in the result.</summary>
        public static IEnumerable<SourceSpec> Pulling(ConstraintSpec spec) => spec.Sources.Where(s => s.Transform && s.Weight != 0f);

        /// <summary>Whether its up direction comes from an object.</summary>
        public static bool LooksAtUpObject(ConstraintSpec spec)
        {
            if (!spec.UpObject) return false;
            if (spec.Kind == ConstraintKind.LookAt) return spec.UseUpObject;
            return spec.Kind == ConstraintKind.Aim && (spec.WorldUp == WorldUp.ObjectUp || spec.WorldUp == WorldUp.ObjectRotationUp);
        }

        // ── Look At ──

        /// <summary>The rotation offset that does the same as this one together with the roll.</summary>
        public static Vector3 WithRoll(Vector3 rotationOffset, float roll) =>
            roll == 0f ? rotationOffset : (Quaternion.Euler(0f, 0f, -roll) * Quaternion.Euler(rotationOffset)).eulerAngles;

        // Set to use an object for up but without one, no system rolls.
        private static float RollOf(ConstraintSpec spec) => spec.UseUpObject && !spec.UpObject ? 0f : spec.Roll;

        /// <summary>A Look At as the Aim that gives the same, for axes of its own and other directions for up.</summary>
        public static void LookAtToAim(ConstraintSpec spec)
        {
            spec.WorldUp = LooksAtUpObject(spec) ? WorldUp.ObjectUp : WorldUp.SceneUp;
            spec.WorldUpVector = Vector3.up;
            spec.AimAxis = Vector3.forward;
            spec.UpAxis = Vector3.up;
            spec.RotationOffset = WithRoll(spec.RotationOffset, RollOf(spec));
            if (spec.WorldUp == WorldUp.SceneUp) spec.UpObject = null;
            spec.UseUpObject = false;
            spec.Roll = 0f;
            spec.Kind = ConstraintKind.Aim;
        }

        // ── Parent ──

        /// <summary>Moves the rotation offset of the whole constraint into every source, which mixes to the same result.</summary>
        public static void SpreadRotationOffset(ConstraintSpec spec)
        {
            if (spec.ExtraRotationOffset != Vector3.zero)
                foreach (var source in spec.Sources)
                    source.RotationOffset = (Quaternion.Euler(source.RotationOffset) * Quaternion.Euler(spec.ExtraRotationOffset)).eulerAngles;
            spec.ExtraRotationOffset = Vector3.zero;
        }

        /// <summary>A Position or Rotation as a Parent that gives the same; null when there is none.</summary>
        public static ConstraintSpec AsParent(ConstraintSpec spec)
        {
            bool position = spec.Kind == ConstraintKind.Position;
            // The offset of a Position follows the target's parent, those of a Parent follow the sources.
            if (position ? spec.PositionOffset != Vector3.zero : spec.Kind != ConstraintKind.Rotation) return null;

            var parent = Copy(spec);
            parent.Kind = ConstraintKind.Parent;
            if (!position)
                foreach (var source in parent.Sources) source.RotationOffset = spec.RotationOffset;
            parent.RotationOffset = Vector3.zero;
            return parent;
        }

        // ── Local space ──

        /// <summary>
        /// Rewrites a constraint solved in local space as one solved in the world. That takes the same parent for the target and for
        /// everything it follows: returns what has another one, and changes nothing then.
        /// </summary>
        /// <param name="approximate">The result is right for the current pose only, because the parent is scaled unevenly.</param>
        public static List<Transform> ToWorld(ConstraintSpec spec, out bool approximate)
        {
            approximate = false;
            var parent = spec.Target.parent;
            bool byObject = LooksAtUpObject(spec);
            var strangers = Pulling(spec).Select(s => s.Transform).Where(t => t.parent != parent).ToList();
            if (byObject && spec.UpObject.parent != parent) strangers.Add(spec.UpObject);
            if (strangers.Count > 0) return strangers;

            spec.SolveInLocalSpace = false;
            if (!parent) return strangers;

            bool uneven = IsUneven(parent.lossyScale);
            if (spec.Kind == ConstraintKind.Parent)
                foreach (var source in spec.Sources)
                {
                    if (!source.Transform || source.Transform.parent != parent || source.PositionOffset == Vector3.zero) continue;
                    source.PositionOffset = Quaternion.Inverse(source.Transform.rotation) * parent.TransformVector(source.Transform.localRotation * source.PositionOffset);
                    approximate |= uneven;
                }
            if (spec.Kind == ConstraintKind.LookAt && !byObject) LookAtToAim(spec);
            if (spec.Kind == ConstraintKind.Aim || spec.Kind == ConstraintKind.LookAt) approximate |= uneven;
            if (spec.Kind == ConstraintKind.Aim && !byObject)
            {
                // Up is a direction of the parent then, whatever the parent does.
                if (spec.WorldUp == WorldUp.SceneUp) UpFrom(parent, Vector3.up);
                else if (spec.WorldUp == WorldUp.Vector || spec.WorldUp == WorldUp.ObjectRotationUp) UpFrom(parent, spec.WorldUpVector);
            }
            return strangers;

            void UpFrom(Transform up, Vector3 direction)
            {
                spec.WorldUp = WorldUp.ObjectRotationUp;
                spec.UpObject = up;
                spec.WorldUpVector = direction;
            }
        }

        /// <summary>Also for a scale that mirrors.</summary>
        public static bool IsUneven(Vector3 scale)
        {
            float min = Mathf.Min(scale.x, scale.y, scale.z), max = Mathf.Max(scale.x, scale.y, scale.z);
            return min <= 0f || max - min > 0.01f * max;
        }

        // ── ImitatedConstraint ──

        /// <summary>From the numbers of an ImitatedConstraint to what they are in Unity and VRChat.</summary>
        public static void FromImitated(ConstraintSpec spec)
        {
            if (spec.Kind == ConstraintKind.Parent)
                foreach (var source in spec.Sources)
                    source.PositionOffset = Vector3.Scale(source.PositionOffset, ScaleOf(source.Transform, spec.SolveInLocalSpace));
            if (spec.Kind == ConstraintKind.LookAt)
            {
                // With an object for up it does not roll, and without that object up is the world's.
                spec.Roll = spec.UseUpObject ? 0f : -spec.Roll;
                spec.UseUpObject = spec.UseUpObject && spec.UpObject;
            }
            // It always divides by the sum. Unity and VRChat don't for a single source, and for several it changes nothing.
            float sum = WeightSum(spec);
            if (IsBelowOne(sum))
                foreach (var source in spec.Sources) source.Weight /= sum;
            // Without any source it goes back to rest, which the others do only when they have an empty one.
            if (spec.Sources.Count == 0) spec.Sources.Add(new SourceSpec());
        }

        /// <summary>
        /// From what is the same in Unity and VRChat to the numbers of an ImitatedConstraint that applies its scale offset
        /// <paramref name="passes"/> times. Returns the sources whose offset has no equivalent, because their scale is 0.
        /// </summary>
        public static List<Transform> ToImitated(ConstraintSpec spec, int passes = 1)
        {
            var flat = new List<Transform>();
            if (spec.Kind == ConstraintKind.Parent)
            {
                SpreadRotationOffset(spec);
                foreach (var source in spec.Sources)
                    if (!Divide(ref source.PositionOffset, ScaleOf(source.Transform, spec.SolveInLocalSpace))) flat.Add(source.Transform);
                spec.PositionOffset = spec.ExtraPositionOffset;
                spec.ExtraPositionOffset = Vector3.zero;
            }
            if (spec.Kind == ConstraintKind.LookAt)
            {
                // With an object for up it does not roll, so the offset has to.
                bool byObject = LooksAtUpObject(spec);
                if (byObject) spec.RotationOffset = WithRoll(spec.RotationOffset, spec.Roll);
                spec.Roll = byObject ? 0f : -RollOf(spec);
                spec.UseUpObject = byObject;
            }
            SetPasses(spec, passes);
            spec.Locked = true;
            return flat;
        }

        /// <summary>Changes the scale offset to what has the same effect when it is applied this often. See <see cref="ConstraintSpec.ScaleOffsetFor"/>.</summary>
        public static void SetPasses(ConstraintSpec spec, int passes)
        {
            spec.ScaleOffset = spec.ScaleOffsetFor(passes);
            spec.ScaleOffsetPasses = passes;
        }

        private static Vector3 ScaleOf(Transform source, bool local) => !source ? Vector3.one : local ? source.localScale : source.lossyScale;

        // False when an axis can't be divided; it stays as it is.
        private static bool Divide(ref Vector3 offset, Vector3 scale)
        {
            bool all = true;
            for (int i = 0; i < 3; i++)
            {
                if (scale[i] != 0f) offset[i] /= scale[i];
                else if (offset[i] != 0f) all = false;
            }
            return all;
        }
    }
}
