using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public enum ConstraintKind { Parent = 0, Position = 1, Rotation = 2, Scale = 3, Aim = 4, LookAt = 5 }

    [Flags]
    public enum Axes { None = 0, X = 1, Y = 2, Z = 4, All = 7 }

    public enum WorldUp { SceneUp = 0, ObjectUp = 1, ObjectRotationUp = 2, Vector = 3, None = 4 }

    public sealed class SourceSpec
    {
        /// <summary>Can be null, and keeps its place in the list then.</summary>
        public Transform Transform;
        /// <summary>As Unity and VRChat mean it: positions are not normalized when there is a single source and its weight is below 1.</summary>
        public float Weight = 1f;
        /// <summary>Parent only. In the direction of the turned source, without its scale: world meters, or the local units of the target's parent when solved in local space.</summary>
        public Vector3 PositionOffset;
        /// <summary>Parent only. Degrees, in the order of Quaternion.Euler.</summary>
        public Vector3 RotationOffset;
    }

    /// <summary>All numbers as Unity and VRChat mean them.</summary>
    public sealed class ConstraintSpec : SourceModel
    {
        public ConstraintKind Kind;
        /// <summary>What it moves; never null.</summary>
        public Transform Target;
        /// <summary>Whether it is running.</summary>
        public bool Active = true;
        /// <summary>Makes a difference in Edit Mode only.</summary>
        public bool Locked = true;
        public float Weight = 1f;
        /// <summary>In the source's order, nulls included.</summary>
        public readonly List<SourceSpec> Sources = new List<SourceSpec>();

        // Local values of the target at rest; rotations are degrees.
        public Vector3 PositionAtRest, RotationAtRest, ScaleAtRest = Vector3.one;
        /// <summary>Position: in the local space of the target's parent.</summary>
        public Vector3 PositionOffset;
        /// <summary>Rotation, Aim, Look At: multiplied on the right.</summary>
        public Vector3 RotationOffset;
        /// <summary>Scale: a factor, as it is in the source.</summary>
        public Vector3 ScaleOffset = Vector3.one;
        /// <summary>How often the source applies <see cref="ScaleOffset"/>: 1, or 2 in ImitatedConstraint without useUnityScaleOffset.</summary>
        public int ScaleOffsetPasses = 1;
        /// <summary>The offset of the whole component, only in a Parent of ImitatedConstraint.</summary>
        public Vector3 ExtraPositionOffset, ExtraRotationOffset;

        /// <summary>None where they mean nothing to the kind.</summary>
        public Axes PositionAxes, RotationAxes, ScaleAxes;

        // Aim
        public Vector3 AimAxis = Vector3.forward, UpAxis = Vector3.up;
        public WorldUp WorldUp = WorldUp.SceneUp;
        public Vector3 WorldUpVector = Vector3.up;
        /// <summary>Aim and Look At; null = none.</summary>
        public Transform UpObject;
        /// <summary>Look At.</summary>
        public bool UseUpObject;
        /// <summary>Look At, degrees: positive turns toward −Z as in Unity and VRChat; ImitatedConstraint turns the other way.</summary>
        public float Roll;

        public bool SolveInLocalSpace, FreezeToWorld, RebakeOffsetsWhenUnfrozen;
        /// <summary>Seconds; 0 = none.</summary>
        public float Smoothing;
        /// <summary>The place among those on the same target, from 0, the first to run first. Filled in by the scanner.</summary>
        public int Order;

        /// <summary>
        /// The scale offset to write for a system that applies it <paramref name="passes"/> times. Going from once to twice takes a
        /// root, which a negative factor doesn't have: check for that first.
        /// </summary>
        public Vector3 ScaleOffsetFor(int passes)
        {
            if (passes != 1 && passes != 2) throw new ArgumentOutOfRangeException(nameof(passes));
            if (passes == ScaleOffsetPasses) return ScaleOffset;
            if (passes == 1) return Vector3.Scale(ScaleOffset, ScaleOffset);
            if (ScaleOffset.x < 0f || ScaleOffset.y < 0f || ScaleOffset.z < 0f) throw new ArgumentException("A negative scale offset can't be split into two passes.");
            return new Vector3(Mathf.Sqrt(ScaleOffset.x), Mathf.Sqrt(ScaleOffset.y), Mathf.Sqrt(ScaleOffset.z));
        }
    }
}
