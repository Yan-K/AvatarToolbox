using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public interface IDefaults
    {
        /// <summary>The fields of a component that was just added; null when one can't be made. Not to be changed or disposed of.</summary>
        SerializedObject Of(Type componentType);
    }

    /// <summary>Adds one component of each type to an inactive object of its own that nobody sees, so that neither Awake nor OnEnable runs.</summary>
    public sealed class ComponentDefaults : IDefaults
    {
        public static ComponentDefaults Shared { get; } = new ComponentDefaults();

        private readonly Dictionary<Type, SerializedObject> _defaults = new Dictionary<Type, SerializedObject>();

        // The objects would outlive the scripts they belong to.
        private ComponentDefaults() { AssemblyReloadEvents.beforeAssemblyReload += Clear; }

        public SerializedObject Of(Type componentType)
        {
            if (_defaults.TryGetValue(componentType, out var known) && (known == null || known.targetObject)) return known;
            return _defaults[componentType] = Make(componentType);
        }

        public void Clear()
        {
            foreach (var defaults in _defaults.Values)
            {
                if (defaults == null) continue;
                if (defaults.targetObject) UnityEngine.Object.DestroyImmediate(((Component)defaults.targetObject).gameObject);
                defaults.Dispose();
            }
            _defaults.Clear();
        }

        private static SerializedObject Make(Type type)
        {
            var holder = EditorUtility.CreateGameObjectWithHideFlags("YPC Defaults", HideFlags.HideAndDontSave);
            holder.SetActive(false);
            Component component = null;
            try { component = holder.AddComponent(type); }
            catch (Exception e) { Debug.LogException(e); }
            if (component) return new SerializedObject(component);
            UnityEngine.Object.DestroyImmediate(holder);
            return null;
        }
    }

    /// <summary>
    /// Reads the fields of one component and keeps track of them: which feature each belongs to and whether it is in use, and, when
    /// disposed of, which fields that are not at their default were never looked at. A field that is not there or of another type is
    /// reported as an error.
    /// </summary>
    public sealed class Fields : IDisposable
    {
        private static readonly HashSet<string> kOfUnity = new HashSet<string>
        {
            "m_ObjectHideFlags", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "m_GameObject", "m_Enabled",
            "m_EditorHideFlags", "m_Script", "m_Name", "m_EditorClassIdentifier",
        };

        private readonly SerializedObject _object, _defaults;
        private readonly FeatureLog _log;
        private readonly Action<Issue> _report;
        private readonly string _typeName;
        // What was looked at as a whole, and all that has such a path under it.
        private readonly HashSet<string> _seen = new HashSet<string>(), _above = new HashSet<string>();
        private readonly HashSet<string> _missing = new HashSet<string>();
        private bool _done;

        /// <param name="defaults">Null when there are none. Then every field that is given no value for "off" counts as in use.</param>
        public Fields(Component component, SerializedObject defaults, FeatureLog log, Action<Issue> report)
        {
            _object = new SerializedObject(component);
            _defaults = defaults;
            _log = log;
            _report = report;
            _typeName = component.GetType().Name;
        }

        public bool Has(string path) => _object.FindProperty(path) != null;

        // none: the value that does nothing; null = the component's default. Any other value notes the feature down as in use.
        // Feature.None: read, but not noted down, for fields that every target takes care of anyway.

        public float Float(string path, Feature feature, float? none = null)
        {
            var property = Find(path, ValueKind.Float);
            if (property == null) return none ?? 0f;
            Use(feature, path, none.HasValue ? property.floatValue != none.Value : !IsDefault(property));
            return property.floatValue;
        }

        /// <summary>Also for enums: the number itself, not the place in the list.</summary>
        public int Int(string path, Feature feature, int? none = null)
        {
            var property = Find(path, ValueKind.Int);
            if (property == null) return none ?? 0;
            Use(feature, path, none.HasValue ? property.intValue != none.Value : !IsDefault(property));
            return property.intValue;
        }

        public bool Bool(string path, Feature feature, bool? none = null)
        {
            var property = Find(path, ValueKind.Bool);
            if (property == null) return none ?? false;
            Use(feature, path, none.HasValue ? property.boolValue != none.Value : !IsDefault(property));
            return property.boolValue;
        }

        /// <summary>In use unless it is empty.</summary>
        public string Text(string path, Feature feature)
        {
            string text = Find(path, ValueKind.String)?.stringValue ?? string.Empty;
            Use(feature, path, text.Length > 0);
            return text;
        }

        /// <summary>Also for any struct of x, y and z.</summary>
        public Vector3 Vector(string path, Feature feature, Vector3? none = null)
        {
            var property = Find(path, ValueKind.Vector3);
            if (property == null) return none ?? Vector3.zero;
            var value = FieldIO.Read(property).Vector3;
            Use(feature, path, none.HasValue ? !value.Equals(none.Value) : !IsDefault(property));
            return value;
        }

        /// <summary>In use unless it is the identity. One that was never set, all zeros, is the identity as well.</summary>
        public Quaternion Rotation(string path, Feature feature)
        {
            var property = Find(path, ValueKind.Quaternion);
            if (property == null) return Quaternion.identity;
            var value = property.quaternionValue;
            if (value.x == 0f && value.y == 0f && value.z == 0f) return Quaternion.identity;
            Use(feature, path, true);
            return value;
        }

        /// <summary>Null when it has no keys.</summary>
        public AnimationCurve Curve(string path, Feature feature)
        {
            var curve = CurveAt(path);
            Use(feature, path, curve != null);
            return curve;
        }

        public T Reference<T>(string path, Feature feature) where T : UnityEngine.Object
        {
            var value = Find(path, ValueKind.Reference)?.objectReferenceValue;
            Use(feature, path, value);
            return value as T;
        }

        /// <summary>Keeps the order and the empty places. In use when there is anything in it.</summary>
        public List<T> References<T>(string arrayPath, Feature feature) where T : UnityEngine.Object
        {
            var list = new List<T>();
            var property = Find(arrayPath, ValueKind.ArraySize);
            bool any = false;
            for (int i = 0; property != null && i < property.arraySize; i++)
            {
                var element = property.GetArrayElementAtIndex(i);
                if (element.propertyType != SerializedPropertyType.ObjectReference)
                {
                    Missing(element.propertyPath);
                    break;
                }
                var value = element.objectReferenceValue;
                if (value) any = true;
                list.Add(value as T);
            }
            Use(feature, arrayPath, any);
            return list;
        }

        /// <summary>The whole list counts as looked at.</summary>
        public int Size(string arrayPath) => Find(arrayPath, ValueKind.ArraySize)?.arraySize ?? 0;

        /// <summary>A field with the curve that multiplies it. <paramref name="curvePath"/> null = it has none.</summary>
        public CurveParam Param(string valuePath, string curvePath, CurveAxis axis, Feature feature, float? none = null, float factor = float.NaN)
        {
            var property = Find(valuePath, ValueKind.Float);
            float value = property?.floatValue ?? none ?? 0f;
            var curve = curvePath != null ? CurveAt(curvePath) : null;

            // A curve changes nothing when all it multiplies is 0.
            bool inUse = none.HasValue
                ? value != none.Value || curve != null && none.Value != 0f
                : property != null && !IsDefault(property) || curve != null && value != 0f && !IsDefault(_object.FindProperty(curvePath));
            Use(feature, valuePath, inUse);
            if (curve != null) Use(feature, curvePath, inUse);
            return new CurveParam { Value = value, Curve = curve, Axis = curve != null ? axis : CurveAxis.None, Factor = factor };
        }

        /// <summary>Whatever type the field has, for those whose type differs from version to version. Notes down no feature.</summary>
        public FieldValue Raw(string path)
        {
            var value = Peek(path);
            if (value.Kind == ValueKind.None) Missing(path);
            else See(path);
            return value;
        }

        /// <summary>The same without counting as read; of kind None when the field is not there.</summary>
        internal FieldValue Peek(string path)
        {
            var property = _object.FindProperty(path);
            return property != null ? FieldIO.Read(property) : default;
        }

        /// <summary>Looked at: they do nothing in the mode the component is in.</summary>
        public void Inactive(params string[] paths) => SeeAll(paths);

        /// <summary>Looked at: they are only for display, for the editor, or kept by the component itself.</summary>
        public void Ignore(params string[] paths) => SeeAll(paths);

        /// <summary>Finds the fields that were never looked at.</summary>
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            if (_defaults == null) _report(new Issue(IssueLevel.Note, "ypcNoDefaults", "Could not check {0} for unknown settings", _typeName));
            else
            {
                var property = _object.GetIterator();
                for (bool more = property.Next(true); more; more = property.Next(false))
                    if (!kOfUnity.Contains(property.propertyPath)) CollectUnread(property);
            }
            _object.Dispose();
        }

        private void CollectUnread(SerializedProperty property)
        {
            string path = property.propertyPath;
            if (_seen.Contains(path)) return;
            if (!_above.Contains(path))
            {
                if (!IsDefault(property) && !_log.Unread.Contains(path)) _log.Unread.Add(path);
                return;
            }
            var child = property.Copy();
            var end = property.GetEndProperty();
            for (bool more = child.Next(true); more && !SerializedProperty.EqualContents(child, end); more = child.Next(false))
                CollectUnread(child);
        }

        private SerializedProperty Find(string path, ValueKind kind)
        {
            var property = _object.FindProperty(path);
            if (property == null || !FieldIO.Fits(property, kind))
            {
                Missing(path);
                return null;
            }
            See(path);
            return property;
        }

        private AnimationCurve CurveAt(string path)
        {
            var curve = Find(path, ValueKind.Curve)?.animationCurveValue;
            return curve != null && curve.length > 0 ? curve : null;
        }

        private void Missing(string path)
        {
            if (!_missing.Add(path)) return;
            var issue = new Issue(IssueLevel.Error, "ypcFieldMissing", "{0} has no field {1}", _typeName, path);
            issue.Fields.Add(path);
            _report(issue);
        }

        private bool IsDefault(SerializedProperty property)
        {
            var other = _defaults?.FindProperty(property.propertyPath);
            return other != null && SerializedProperty.DataEquals(property, other);
        }

        private void Use(Feature feature, string path, bool inUse)
        {
            if (inUse) _log.Add(feature, path);
        }

        private void SeeAll(string[] paths)
        {
            foreach (string path in paths) See(path);
        }

        private void See(string path)
        {
            if (!_seen.Add(path)) return;
            for (int dot = path.LastIndexOf('.'); dot > 0; dot = path.LastIndexOf('.', dot - 1))
                if (!_above.Add(path.Substring(0, dot))) return;
        }
    }

    /// <summary>Between <see cref="FieldValue"/> and <see cref="SerializedProperty"/>.</summary>
    public static class FieldIO
    {
        /// <summary>The kind of value a property takes; None for what is not supported, such as a class.</summary>
        public static ValueKind KindOf(SerializedProperty property)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.Float: return ValueKind.Float;
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask: return ValueKind.Int;
                case SerializedPropertyType.Enum: return ValueKind.Enum;
                case SerializedPropertyType.Boolean: return ValueKind.Bool;
                case SerializedPropertyType.String: return ValueKind.String;
                case SerializedPropertyType.Vector3: return ValueKind.Vector3;
                case SerializedPropertyType.Quaternion: return ValueKind.Quaternion;
                case SerializedPropertyType.AnimationCurve: return ValueKind.Curve;
                case SerializedPropertyType.ObjectReference: return ValueKind.Reference;
                case SerializedPropertyType.Generic:
                    if (property.isArray) return ValueKind.ArraySize;
                    bool vector = IsFloat(property, "x") && IsFloat(property, "y") && IsFloat(property, "z") && property.FindPropertyRelative("w") == null;
                    return vector ? ValueKind.Vector3 : ValueKind.None;
                default: return ValueKind.None;
            }
        }

        private static bool IsFloat(SerializedProperty parent, string name)
        {
            var property = parent.FindPropertyRelative(name);
            return property != null && property.propertyType == SerializedPropertyType.Float;
        }

        /// <summary>Whole numbers and enums can stand in for each other, nothing else.</summary>
        internal static bool Fits(SerializedProperty property, ValueKind kind)
        {
            if (kind == ValueKind.None) return false;
            var own = KindOf(property);
            return own == kind || own == ValueKind.Enum && kind == ValueKind.Int || own == ValueKind.Int && kind == ValueKind.Enum;
        }

        /// <summary>Writes nothing and returns false when the property takes another kind. <paramref name="reference"/>: the object itself, for a reference.</summary>
        public static bool Write(SerializedProperty property, FieldValue value, UnityEngine.Object reference)
        {
            if (property == null || !Fits(property, value.Kind)) return false;
            switch (value.Kind)
            {
                case ValueKind.Float: property.floatValue = value.Float; break;
                // Not enumValueIndex: that is the place in the list of names.
                case ValueKind.Int:
                case ValueKind.Enum: property.intValue = value.Int; break;
                case ValueKind.Bool: property.boolValue = value.Bool; break;
                case ValueKind.String: property.stringValue = value.String; break;
                case ValueKind.Vector3:
                    if (property.propertyType == SerializedPropertyType.Vector3) property.vector3Value = value.Vector3;
                    else
                    {
                        property.FindPropertyRelative("x").floatValue = value.Vector3.x;
                        property.FindPropertyRelative("y").floatValue = value.Vector3.y;
                        property.FindPropertyRelative("z").floatValue = value.Vector3.z;
                    }
                    break;
                case ValueKind.Quaternion: property.quaternionValue = value.Quaternion; break;
                case ValueKind.Curve: property.animationCurveValue = CurveParam.Clone(value.Curve); break;
                case ValueKind.Reference: property.objectReferenceValue = reference; break;
                case ValueKind.ArraySize: property.arraySize = value.Int; break;
            }
            return true;
        }

        /// <summary>Of kind None when the type is not supported. A list gives its size.</summary>
        public static FieldValue Read(SerializedProperty property)
        {
            switch (KindOf(property))
            {
                case ValueKind.Float: return FieldValue.Of(property.floatValue);
                case ValueKind.Int: return FieldValue.Of(property.intValue);
                case ValueKind.Enum: return FieldValue.OfEnum(property.intValue);
                case ValueKind.Bool: return FieldValue.Of(property.boolValue);
                case ValueKind.String: return FieldValue.Of(property.stringValue);
                case ValueKind.Vector3:
                    if (property.propertyType == SerializedPropertyType.Vector3) return FieldValue.Of(property.vector3Value);
                    return FieldValue.Of(new Vector3(property.FindPropertyRelative("x").floatValue, property.FindPropertyRelative("y").floatValue, property.FindPropertyRelative("z").floatValue));
                case ValueKind.Quaternion: return FieldValue.Of(property.quaternionValue);
                case ValueKind.Curve: return FieldValue.Of(property.animationCurveValue);
                case ValueKind.Reference: return FieldValue.Of(ObjectRef.To(property.objectReferenceValue));
                case ValueKind.ArraySize: return FieldValue.Size(property.arraySize);
                default: return default;
            }
        }

        /// <summary>Whether a property read back has what was written, but for rounding. <paramref name="reference"/>: the object itself, for a reference.</summary>
        public static bool Same(SerializedProperty property, FieldValue expected, UnityEngine.Object reference)
        {
            if (property == null || !Fits(property, expected.Kind)) return false;
            var actual = Read(property);
            switch (expected.Kind)
            {
                case ValueKind.Float: return Near(actual.Float, expected.Float);
                case ValueKind.Vector3: return Near(actual.Vector3.x, expected.Vector3.x) && Near(actual.Vector3.y, expected.Vector3.y) && Near(actual.Vector3.z, expected.Vector3.z);
                // With all signs turned around it is still the same rotation.
                case ValueKind.Quaternion: return 1f - Mathf.Abs(Quaternion.Dot(actual.Quaternion, expected.Quaternion)) <= 1e-6f;
                case ValueKind.String: return actual.String == expected.String;
                case ValueKind.Curve: return Same(actual.Curve, expected.Curve);
                case ValueKind.Reference: return reference ? property.objectReferenceValue == reference : IsEmpty(property);
                default: return actual.Int == expected.Int;
            }
        }

        // Next to infinity everything would be within the tolerance.
        private static bool Near(float actual, float expected) =>
            actual == expected || float.IsNaN(actual) && float.IsNaN(expected)
            || !float.IsInfinity(expected) && Mathf.Abs(actual - expected) <= Mathf.Max(1e-6f, 1e-5f * Mathf.Abs(expected));

        private static bool Same(AnimationCurve actual, AnimationCurve expected)
        {
            if (actual.length != expected.length || actual.preWrapMode != expected.preWrapMode || actual.postWrapMode != expected.postWrapMode) return false;
            Keyframe[] a = actual.keys, b = expected.keys;
            for (int i = 0; i < a.Length; i++)
                if (!Within(a[i].time, b[i].time, 1e-5f) || !Within(a[i].value, b[i].value, 1e-5f)
                    || !Within(a[i].inTangent, b[i].inTangent, 1e-4f) || !Within(a[i].outTangent, b[i].outTangent, 1e-4f)
                    || !Within(a[i].inWeight, b[i].inWeight, 1e-4f) || !Within(a[i].outWeight, b[i].outWeight, 1e-4f)
                    || a[i].weightedMode != b[i].weightedMode) return false;
            return true;
        }

        // Stepped keys have infinite tangents.
        private static bool Within(float a, float b, float tolerance) => a == b || Mathf.Abs(a - b) <= tolerance;

        // A reference to something that is gone reads as null too, but is not what null leaves behind.
        private static bool IsEmpty(SerializedProperty property)
        {
            if (property.objectReferenceValue) return false;
            using (var other = new SerializedObject(property.serializedObject.targetObject))
            {
                var empty = other.FindProperty(property.propertyPath);
                empty.objectReferenceValue = null;
                return SerializedProperty.DataEquals(property, empty);
            }
        }
    }
}
