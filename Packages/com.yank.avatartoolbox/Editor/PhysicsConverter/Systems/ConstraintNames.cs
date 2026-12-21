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
        /// <summary>What the three switches of the axes add to the name of the group, as in AffectsPositionX.</summary>
        public string[] AxisSuffixes = { "X", "Y", "Z" };
        /// <summary>A Look At can leave out axes. In Unity and VRChat it always turns around all of them.</summary>
        public bool LookAtHasAxes;
        /// <summary>Where the sources are when they are kept in a fixed number of places and a list for the rest; null otherwise.</summary>
        public SourcePlaces Places;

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
            Places = new SourcePlaces
            {
                Count = "Sources.totalLength", CountsAll = true, Place = "Sources.source{0}", More = "Sources.overflowList",
                Transform = "SourceTransform", Weight = "Weight", PositionOffset = "ParentPositionOffset", RotationOffset = "ParentRotationOffset",
            },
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
            LookAtHasAxes = true,
        };

        private static readonly Dictionary<SystemId, ConstraintNames> s_known = new Dictionary<SystemId, ConstraintNames>
        {
            { SystemId.UnityConstraint, s_unity }, { SystemId.VrcConstraint, s_vrc }, { SystemId.ImitatedConstraint, s_imitated },
        };

        public static ConstraintNames Of(SystemId system) =>
            s_known.TryGetValue(system, out var names) ? names : throw new ArgumentOutOfRangeException(nameof(system));

        /// <summary>The names of a system that is not one of the three above; its adapter adds them when it is made.</summary>
        public static void Add(SystemId system, ConstraintNames names) => s_known[system] = names;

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
                if (kind != ConstraintKind.LookAt || LookAtHasAxes)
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

        /// <summary>The fields of a group of axes: one with flags, or three switches.</summary>
        public string[] Switches(string axes) => OneType ? new[] { axes } : Array.ConvertAll(AxisSuffixes, suffix => axes + suffix);
    }

    /// <summary>Sources in a fixed number of places, each a struct, with a list for those that don't fit.</summary>
    public sealed class SourcePlaces
    {
        /// <summary>How many sources there are.</summary>
        public string Count;
        /// <summary>The count includes the list. If not, it counts the places that are used, and the list has its own length.</summary>
        public bool CountsAll;
        public int Size = 16;
        /// <summary>The path of a place, with {0} for its number from 0.</summary>
        public string Place;
        /// <summary>The list for the rest.</summary>
        public string More;
        /// <summary>The fields of one source.</summary>
        public string Transform, Weight, PositionOffset, RotationOffset;

        /// <summary>
        /// The path of the source with this number. <paramref name="inPlaces"/>: how many are in the places; the list starts after
        /// them, or after all places when the count includes the list.
        /// </summary>
        public string PathOf(int source, int inPlaces) =>
            source < (CountsAll ? Size : inPlaces) ? string.Format(Place, source) : More + ".Array.data[" + (source - (CountsAll ? Size : inPlaces)) + "]";
    }
}
