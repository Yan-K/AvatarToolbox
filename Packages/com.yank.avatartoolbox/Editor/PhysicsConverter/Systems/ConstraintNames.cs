using System;
using System.Collections.Generic;

namespace YanK.PhysicsConverter
{
    /// <summary>What a system calls the fields of its constraints, as serialized paths.</summary>
    public sealed class ConstraintNames
    {
        public string Active, Weight, Locked;
        public string PositionAtRest, PositionOffset, PositionAxes;
        public string RotationAtRest, RotationOffset, RotationAxes;
        public string ScaleAtRest, ScaleOffset, ScaleAxes;
        public string AimAxis, UpAxis, WorldUp, WorldUpVector, UpObject, UseUpObject, Roll;
        /// <summary>All null when the system can do none of these.</summary>
        public string Target, LocalSpace, FreezeToWorld, RebakeOffsets, Smoothing;

        /// <summary>What the names of all animated properties of the sources begin with.</summary>
        public string[] Sources = Array.Empty<string>();
        /// <summary>Fields that only newer versions have.</summary>
        public string[] Optional = Array.Empty<string>();
        /// <summary>One type has the fields of all kinds, and its axes are flags in one number instead of three switches.</summary>
        public bool OneType;

        private static readonly ConstraintNames s_unity = new ConstraintNames
        {
            Active = "m_Active", Weight = "m_Weight", Locked = "m_IsLocked",
            PositionAtRest = "m_TranslationAtRest", PositionOffset = "m_TranslationOffset", PositionAxes = "m_AffectTranslation",
            RotationAtRest = "m_RotationAtRest", RotationOffset = "m_RotationOffset", RotationAxes = "m_AffectRotation",
            ScaleAtRest = "m_ScaleAtRest", ScaleOffset = "m_ScaleOffset", ScaleAxes = "m_AffectScaling",
            AimAxis = "m_AimVector", UpAxis = "m_UpVector", WorldUp = "m_UpType", WorldUpVector = "m_WorldUpVector",
            UpObject = "m_WorldUpObject", UseUpObject = "m_UseUpObject", Roll = "m_Roll",
            Sources = new[] { "m_Sources", "m_TranslationOffsets", "m_RotationOffsets" },
        };

        private static readonly ConstraintNames s_vrc = new ConstraintNames
        {
            Active = "IsActive", Weight = "GlobalWeight", Locked = "Locked",
            PositionAtRest = "PositionAtRest", PositionOffset = "PositionOffset", PositionAxes = "AffectsPosition",
            RotationAtRest = "RotationAtRest", RotationOffset = "RotationOffset", RotationAxes = "AffectsRotation",
            ScaleAtRest = "ScaleAtRest", ScaleOffset = "ScaleOffset", ScaleAxes = "AffectsScale",
            AimAxis = "AimAxis", UpAxis = "UpAxis", WorldUp = "WorldUp", WorldUpVector = "WorldUpVector",
            UpObject = "WorldUpTransform", UseUpObject = "UseUpTransform", Roll = "Roll",
            Target = "TargetTransform", LocalSpace = "SolveInLocalSpace", FreezeToWorld = "FreezeToWorld",
            RebakeOffsets = "RebakeOffsetsWhenUnfrozen", Smoothing = "SmoothingFactor",
            Sources = new[] { "Sources." },
            Optional = new[] { "SmoothingFactor" },
        };

        private static readonly ConstraintNames s_imitated = new ConstraintNames
        {
            Active = "active", Weight = "globalWeight", Locked = "lockSettings",
            PositionAtRest = "positionAtRest", PositionOffset = "positionOffset", PositionAxes = "positionAxes",
            RotationAtRest = "rotationAtRest", RotationOffset = "rotationOffset", RotationAxes = "rotationAxes",
            ScaleAtRest = "scaleAtRest", ScaleOffset = "scaleOffset", ScaleAxes = "scaleAxes",
            AimAxis = "aimAxis", UpAxis = "upAxis", WorldUp = "worldUpType", WorldUpVector = "worldUpVector",
            UpObject = "worldUpObject", UseUpObject = "useUpObject", Roll = "roll",
            Target = "target", LocalSpace = "solveInLocalSpace", FreezeToWorld = "freezeToWorld",
            RebakeOffsets = "rebakeOffsetsWhenUnfrozen", Smoothing = "smoothingFactor",
            Optional = new[] { "lockSettings", "useUnityScaleOffset" },
            OneType = true,
        };

        public static ConstraintNames Of(SystemId system)
        {
            switch (system)
            {
                case SystemId.UnityConstraint: return s_unity;
                case SystemId.VrcConstraint: return s_vrc;
                case SystemId.ImitatedConstraint: return s_imitated;
                default: throw new ArgumentOutOfRangeException(nameof(system));
            }
        }

        /// <summary>The fields that only some kinds have, for one of them.</summary>
        public IEnumerable<string> Of(ConstraintKind kind)
        {
            if (ConstraintMath.Moves(kind))
            {
                yield return PositionAtRest;
                foreach (string axis in Switches(PositionAxes)) yield return axis;
            }
            if (kind == ConstraintKind.Position) yield return PositionOffset;
            if (ConstraintMath.Turns(kind))
            {
                yield return RotationAtRest;
                if (kind != ConstraintKind.Parent) yield return RotationOffset;
                // In Unity and VRChat a Look At always turns around all axes.
                if (kind != ConstraintKind.LookAt || OneType)
                    foreach (string axis in Switches(RotationAxes)) yield return axis;
            }
            if (kind == ConstraintKind.Scale)
            {
                yield return ScaleAtRest;
                yield return ScaleOffset;
                foreach (string axis in Switches(ScaleAxes)) yield return axis;
            }
            if (kind == ConstraintKind.Aim)
            {
                yield return AimAxis;
                yield return UpAxis;
                yield return WorldUp;
                yield return WorldUpVector;
            }
            if (kind == ConstraintKind.LookAt)
            {
                yield return UseUpObject;
                yield return Roll;
            }
            if (kind == ConstraintKind.Aim || kind == ConstraintKind.LookAt) yield return UpObject;
        }

        private string[] Switches(string axes) => OneType ? new[] { axes } : new[] { axes + "X", axes + "Y", axes + "Z" };
    }
}
