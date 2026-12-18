using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>What the fields of components point to, whichever tool they belong to.</summary>
    internal static class References
    {
        /// <summary>Every object that a field of the component refers to, as often as it is referred to.</summary>
        public static List<Object> Of(Component component)
        {
            var found = new List<Object>();
            // Managed references can go around in circles.
            var managed = new HashSet<long>();
            using (var fields = new SerializedObject(component))
            {
                var property = fields.GetIterator();
                for (bool more = property.Next(true); more; more = property.Next(CanHoldAny(property, managed)))
                {
                    if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var value = property.objectReferenceValue;
                    if (value) found.Add(value);
                }
            }
            return found;
        }

        private static bool CanHoldAny(SerializedProperty property, HashSet<long> managed)
        {
            switch (property.propertyType)
            {
                case SerializedPropertyType.ManagedReference: return managed.Add(property.managedReferenceId);
                case SerializedPropertyType.ExposedReference: return true;
                case SerializedPropertyType.Generic:
                    if (!property.isArray) return true;
                    // Meshes of numbers and the like are not worth going through.
                    return property.arraySize > 0 && IsOfObjects(property.GetArrayElementAtIndex(0).propertyType);
                default: return false;
            }
        }

        private static bool IsOfObjects(SerializedPropertyType type) =>
            type == SerializedPropertyType.Generic || type == SerializedPropertyType.ObjectReference
            || type == SerializedPropertyType.ManagedReference || type == SerializedPropertyType.ExposedReference;

        /// <summary>
        /// The object whose components may have to do with what is under a root: the one with the nearest Animator above it, so
        /// that nothing of an avatar is missed when only a part of it is converted; otherwise the root itself.
        /// </summary>
        public static GameObject AvatarOf(SourceRoot root)
        {
            var above = root.Root.transform.parent;
            var animator = above ? above.GetComponentInParent<Animator>(true) : null;
            return animator ? animator.gameObject : root.Root;
        }
    }
}
