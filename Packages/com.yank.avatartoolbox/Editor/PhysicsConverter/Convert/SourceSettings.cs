using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Compares the settings of sources field by field, so that also one that no adapter knows counts. Only what
    /// <see cref="TypeSpec.NotSettings"/> names is left out.
    /// </summary>
    internal sealed class SourceSettings : IDisposable
    {
        /// <summary>What every component has.</summary>
        private static readonly string[] s_unity =
        {
            "m_ObjectHideFlags", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "m_GameObject", "m_Enabled", "m_EditorHideFlags", "m_Script", "m_Name", "m_EditorClassIdentifier",
        };

        // Each is compared with many others.
        private readonly Dictionary<Component, SerializedObject> _open = new Dictionary<Component, SerializedObject>();

        public void Dispose()
        {
            foreach (var fields in _open.Values) fields.Dispose();
            _open.Clear();
        }

        public bool AreSame(SourceItem a, SourceItem b, ISystemAdapter adapter)
        {
            var (first, second) = ((ChainSet)a.Model, (ChainSet)b.Model);
            // This one can be set on another component.
            if (first.Parameter != second.Parameter) return false;
            if (a.Element >= 0 || b.Element >= 0) return a.Element >= 0 && b.Element >= 0 && AreSameElements(first, second);
            var type = a.Component.GetType();
            return type == b.Component.GetType() && AreSame(Open(a.Component), Open(b.Component), adapter.Types.FirstOrDefault(t => t.FullName == type.FullName)?.NotSettings ?? Array.Empty<string>());
        }

        private SerializedObject Open(Component component)
        {
            if (!_open.TryGetValue(component, out var fields)) _open.Add(component, fields = new SerializedObject(component));
            return fields;
        }

        private static bool AreSame(SerializedObject a, SerializedObject b, string[] leftOut)
        {
            var field = a.GetIterator();
            for (bool more = field.Next(true), into; more; more = field.Next(into))
            {
                into = false;
                string path = field.propertyPath;
                if (s_unity.Contains(path) || leftOut.Contains(path)) continue;
                var other = b.FindProperty(path);
                if (other == null || other.propertyType != field.propertyType) return false;
                if (leftOut.Any(l => l.StartsWith(path + ".", StringComparison.Ordinal))) into = true;
                else if (!(ObjectsOf(field) is HashSet<UnityEngine.Object> objects ? ObjectsOf(other) is HashSet<UnityEngine.Object> others && objects.SetEquals(others) : SerializedProperty.DataEquals(field, other)))
                    return false;
            }
            return true;
        }

        /// <summary>The order of colliders and of ignored bones makes no difference, nor do empty places. Null for anything that is not a list of objects.</summary>
        private static HashSet<UnityEngine.Object> ObjectsOf(SerializedProperty list)
        {
            if (list.propertyType != SerializedPropertyType.Generic || !list.isArray) return null;
            var objects = new HashSet<UnityEngine.Object>();
            for (int i = 0; i < list.arraySize; i++)
            {
                var element = list.GetArrayElementAtIndex(i);
                if (element.propertyType != SerializedPropertyType.ObjectReference) return null;
                if (element.objectReferenceValue) objects.Add(element.objectReferenceValue);
            }
            return objects;
        }

        /// <summary>The settings of an element are spread over other components, so it goes by what was read of them.</summary>
        private static bool AreSameElements(ChainSet a, ChainSet b) =>
            a.Chains.Count == b.Chains.Count && a.Friction == b.Friction && new HashSet<ColliderSpec>(a.Colliders).SetEquals(b.Colliders)
            && a.Inertias.Select(i => (i.Reference, i.Position, i.Rotation)).SequenceEqual(b.Inertias.Select(i => (i.Reference, i.Position, i.Rotation)))
            && Enumerable.Range(0, a.Chains.Count).All(i => a.Chains[i].Bones.Count == b.Chains[i].Bones.Count && a.Chains[i].Bones.Zip(b.Chains[i].Bones, AreSame).All(same => same));

        private static bool AreSame(BoneSample a, BoneSample b)
        {
            if (a.Radius != b.Radius || a.Parent != b.Parent || a.Anchored != b.Anchored || (a.Limit == null) != (b.Limit == null) || (a.Mirror == null) != (b.Mirror == null)) return false;
            if (a.Limit != null && (a.Limit.Shape != b.Limit.Shape || a.Limit.MaxDegrees != b.Limit.MaxDegrees || a.Limit.MaxYawDegrees != b.Limit.MaxYawDegrees)) return false;
            // Without the fields themselves, what they come to on a bone of this length has to do.
            if (a.Mirror == null) return a.Return == b.Return && a.Keep == b.Keep;
            return a.Mirror.Count == b.Mirror.Count && a.Mirror.All(p => b.Mirror.TryGetValue(p.Key, out var other) && p.Value.ToString() == other.ToString());
        }
    }
}
