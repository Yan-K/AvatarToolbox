using System;
using System.Globalization;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Points to an object that exists, always one of the original hierarchy or an asset, or to one the plan will make.
    /// Plain data: the copies are looked up when the plan is carried out.
    /// </summary>
    public readonly struct ObjectRef : IEquatable<ObjectRef>
    {
        public enum Part { Self, GameObject, Transform }

        /// <summary>Null for a new object.</summary>
        public readonly UnityEngine.Object Existing;
        /// <summary>The number in the plan, from 1; 0 = not a new object.</summary>
        public readonly int NewId;
        /// <summary>The object itself, or its GameObject or Transform.</summary>
        public readonly Part As;

        private ObjectRef(UnityEngine.Object existing, int newId, Part part) { Existing = existing; NewId = newId; As = part; }

        public static ObjectRef Null => default;
        public static ObjectRef To(UnityEngine.Object existing) => existing ? new ObjectRef(existing, 0, Part.Self) : default;
        public static ObjectRef New(int id) => new ObjectRef(null, id, Part.Self);

        public bool IsNull => NewId == 0 && ReferenceEquals(Existing, null);
        /// <summary>What to write into a field that takes a Transform: Unity turns a GameObject there into null.</summary>
        public ObjectRef AsTransform => IsNull ? default : new ObjectRef(Existing, NewId, Part.Transform);
        public ObjectRef AsGameObject => IsNull ? default : new ObjectRef(Existing, NewId, Part.GameObject);

        public bool Equals(ObjectRef other) => ReferenceEquals(Existing, other.Existing) && NewId == other.NewId && As == other.As;
        public override bool Equals(object obj) => obj is ObjectRef other && Equals(other);
        public override int GetHashCode() => (ReferenceEquals(Existing, null) ? 0 : Existing.GetHashCode()) * 397 ^ NewId * 31 ^ (int)As;
        public override string ToString() => IsNull ? "None" : NewId != 0 ? "#" + NewId : Existing ? Existing.name : "Missing";
    }

    public enum ValueKind { None, Float, Int, Bool, Enum, String, Vector3, Quaternion, Curve, Reference, ArraySize }

    /// <summary>The value of one serialized field.</summary>
    public readonly struct FieldValue
    {
        public readonly ValueKind Kind;
        private readonly Vector4 _number;
        private readonly int _whole;
        private readonly object _object;
        private readonly ObjectRef _reference;

        private FieldValue(ValueKind kind, Vector4 number, int whole, object obj, ObjectRef reference)
        {
            Kind = kind;
            _number = number;
            _whole = whole;
            _object = obj;
            _reference = reference;
        }

        public static FieldValue Of(float v) => new FieldValue(ValueKind.Float, new Vector4(v, 0f, 0f, 0f), 0, null, default);
        public static FieldValue Of(int v) => new FieldValue(ValueKind.Int, default, v, null, default);
        public static FieldValue Of(bool v) => new FieldValue(ValueKind.Bool, default, v ? 1 : 0, null, default);
        public static FieldValue OfEnum(int v) => new FieldValue(ValueKind.Enum, default, v, null, default);
        public static FieldValue Of(string v) => new FieldValue(ValueKind.String, default, 0, v ?? string.Empty, default);
        public static FieldValue Of(Vector3 v) => new FieldValue(ValueKind.Vector3, v, 0, null, default);
        public static FieldValue Of(Quaternion v) => new FieldValue(ValueKind.Quaternion, new Vector4(v.x, v.y, v.z, v.w), 0, null, default);
        public static FieldValue Of(AnimationCurve v) => new FieldValue(ValueKind.Curve, default, 0, CurveParam.Clone(v), default);
        public static FieldValue Of(ObjectRef v) => new FieldValue(ValueKind.Reference, default, 0, null, v);
        public static FieldValue Size(int v) => new FieldValue(ValueKind.ArraySize, default, v, null, default);

        public float Float => _number.x;
        /// <summary>Also of an enum and an array size.</summary>
        public int Int => _whole;
        public bool Bool => _whole != 0;
        public string String => (string)_object;
        public Vector3 Vector3 => _number;
        public Quaternion Quaternion => new Quaternion(_number.x, _number.y, _number.z, _number.w);
        /// <summary>Never null for a curve: no curve has 0 keys. Don't change it.</summary>
        public AnimationCurve Curve => (AnimationCurve)_object;
        public ObjectRef Reference => _reference;

        public override string ToString()
        {
            switch (Kind)
            {
                case ValueKind.Float: return Float.ToString("R", CultureInfo.InvariantCulture);
                case ValueKind.Int:
                case ValueKind.Enum:
                case ValueKind.ArraySize: return Int.ToString(CultureInfo.InvariantCulture);
                case ValueKind.Bool: return Bool ? "True" : "False";
                case ValueKind.String: return String;
                case ValueKind.Vector3: return Vector3.ToString("G6", CultureInfo.InvariantCulture);
                case ValueKind.Quaternion: return Quaternion.ToString("G6", CultureInfo.InvariantCulture);
                case ValueKind.Curve: return Curve.length + " keys";
                case ValueKind.Reference: return Reference.ToString();
                default: return "None";
            }
        }
    }
}
