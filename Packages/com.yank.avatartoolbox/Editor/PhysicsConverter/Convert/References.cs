using System.Collections.Generic;
using System.Linq;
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
        /// The object whose components may have to do with what is under a root, so that nothing is missed when only a part of an
        /// avatar is converted. That is the topmost one with an Animator, because an outfit often still has its own; without any,
        /// everything that the root is part of.
        /// </summary>
        public static GameObject AvatarOf(SourceRoot root)
        {
            var animators = root.Root.GetComponentsInParent<Animator>(true);
            return animators.Length > 0 ? animators[animators.Length - 1].gameObject : root.Root.transform.root.gameObject;
        }

        /// <summary>The bones of all meshes and of the humanoid body of the avatar that a root belongs to.</summary>
        public static HashSet<Transform> BodyOf(SourceRoot root)
        {
            var avatar = AvatarOf(root);
            var bones = new HashSet<Transform>(avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true).SelectMany(m => m.bones).Where(b => b));
            foreach (var animator in avatar.GetComponentsInChildren<Animator>(true))
                if (animator.avatar && animator.avatar.isHuman) bones.UnionWith(SpringBone10Adapter.HumanBones(animator).Values);
            return bones;
        }
    }
}
