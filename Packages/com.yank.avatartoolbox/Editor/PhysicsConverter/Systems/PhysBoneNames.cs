using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Where a number is kept together with the curve that multiplies it.</summary>
    public readonly struct CurveSlot
    {
        /// <summary>Null when the number is part of another field, as the angles of PhysBone's limitRotation are.</summary>
        public readonly string Value;
        public readonly string Curve;
        /// <summary>The switch without which the curve does nothing; null when a curve with keys always counts.</summary>
        public readonly string Use;

        public CurveSlot(string value, string curve, string use = null)
        {
            Value = value;
            Curve = curve;
            Use = use;
        }
    }

    /// <summary>
    /// Where a system of the PhysBone family keeps its fields, asked with the name that PhysBone gives a field. A name that is not
    /// in the table is the path itself, so a system that has a field PhysBone doesn't can be asked with its own name as well.
    /// </summary>
    public sealed class PhysBoneNames
    {
        /// <summary>PhysBone and ImitatedPhysics, for the components and for the colliders.</summary>
        public static readonly PhysBoneNames PhysBone = new PhysBoneNames();

        private static readonly string[] kAxes = { "X", "Y", "Z" };

        /// <summary>Paths that are not the name; a null path = the system has no such field.</summary>
        public IReadOnlyDictionary<string, string> Paths = new Dictionary<string, string>();
        /// <summary>The fields of a number and its curve, by the name of the number. Null: the name is the path, and the curve has "Curve" added.</summary>
        public Func<string, CurveSlot> Curves;
        /// <summary>Names of fields that are on or off where PhysBone has a choice of 0 (off), 1 (on) and 2 (only for some).</summary>
        public ICollection<string> Switches = Array.Empty<string>();
        /// <summary>The three angles that turn a limit, in one field. Null when each of them is a number with a curve of its own.</summary>
        public string LimitRotation = "limitRotation";
        /// <summary>The angles about X, Y and Z, by the name of the number. With <see cref="LimitRotation"/> only their curves are used.</summary>
        public string[] LimitAngles = { "limitRotationX", "limitRotationY", "limitRotationZ" };
        /// <summary>What a curve field gets when there is no curve.</summary>
        public FieldValue NoCurve = FieldValue.Of((AnimationCurve)null);

        /// <summary>Null when the system has no such field.</summary>
        public string Path(string name) => Paths.TryGetValue(name, out string path) ? path : name;

        public CurveSlot Curve(string name) => Curves != null ? Curves(name) : new CurveSlot(name, name + "Curve");

        /// <summary>The angle about one axis of a turned limit.</summary>
        public CurveSlot LimitAngle(int axis)
        {
            if (LimitRotation == null) return Curve(LimitAngles[axis]);
            // The value is the axis of the vector.
            var slot = Curve(LimitRotation + kAxes[axis]);
            return new CurveSlot(null, slot.Curve, slot.Use);
        }

        public bool IsSwitch(string name) => Switches.Contains(name);

        /// <summary>A switch or a choice as PhysBone's number: 0 off, 1 on, 2 only for some.</summary>
        public FieldValue Choice(string name, int choice) => IsSwitch(name) ? FieldValue.Of(choice != 0) : FieldValue.OfEnum(choice);
    }
}
