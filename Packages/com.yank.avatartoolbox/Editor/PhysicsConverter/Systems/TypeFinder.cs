using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>A component or asset type of a system, known by name only: none of the systems has to be installed.</summary>
    public sealed class TypeSpec
    {
        /// <summary>With the namespace, without the assembly.</summary>
        public readonly string FullName;
        /// <summary>Names of the assemblies a new one may come from, the first first; null = any.</summary>
        public string[] CreateIn;
        /// <summary>Serialized paths without which the type can't be used; [] stands for an element of a list, as in sources.[].weight.</summary>
        public string[] Required = Array.Empty<string>();
        /// <summary>Paths that only newer versions have.</summary>
        public string[] Optional = Array.Empty<string>();

        public TypeSpec(string fullName) { FullName = fullName; }
    }

    public interface ITypeFinder
    {
        /// <summary>All component and asset types with this full name, one from each assembly that has it; empty when there is none.</summary>
        IReadOnlyList<Type> Find(string fullName);
    }

    public sealed class TypeFinder : ITypeFinder
    {
        private static Dictionary<string, Type[]> s_types;

        public IReadOnlyList<Type> Find(string fullName)
        {
            s_types ??= TypeCache.GetTypesDerivedFrom<MonoBehaviour>().Concat(TypeCache.GetTypesDerivedFrom<ScriptableObject>())
                .Where(t => !t.IsAbstract && !t.ContainsGenericParameters && t.FullName != null)
                .GroupBy(t => t.FullName)
                .ToDictionary(g => g.Key, g => g.OrderBy(TypeCheck.AssemblyOf, StringComparer.Ordinal).ToArray());
            return s_types.TryGetValue(fullName, out var types) ? types : Array.Empty<Type>();
        }
    }

    public static class TypeCheck
    {
        internal static string AssemblyOf(Type type) => type.Assembly.GetName().Name;

        /// <summary>
        /// The serialized paths a type does not have, private fields of its base types included. Looks at the type only, so it
        /// says nothing about components built into Unity, whose fields are not in their C# type.
        /// </summary>
        public static List<string> Missing(Type type, IEnumerable<string> paths) => paths.Where(path => !Has(type, path)).ToList();

        /// <summary>The type to add new components of; null when there is none that can be used.</summary>
        public static Type ToCreate(ITypeFinder finder, TypeSpec spec) => Candidates(finder, spec).FirstOrDefault(t => Missing(t, spec.Required).Count == 0);

        /// <summary>Null when the type has all that is required, otherwise an issue with the first field that is missing.</summary>
        public static Issue Unsupported(Type type, TypeSpec spec)
        {
            var missing = Missing(type, spec.Required);
            return missing.Count == 0 ? null
                : new Issue(IssueLevel.Warning, "ypcUnknownVersion", "{0} in {2} has no field {1}. This version is not supported", type.Name, missing[0], AssemblyOf(type));
        }

        /// <summary>
        /// What can be done with a system. <paramref name="needed"/>: the types without which it can't be written, all of them
        /// when null.
        /// </summary>
        public static SystemStatus Status(ITypeFinder finder, SystemId system, IReadOnlyList<TypeSpec> types, Func<TypeSpec, bool> needed = null)
        {
            var status = new SystemStatus();
            foreach (var spec in types)
            {
                var readable = finder.Find(spec.FullName).FirstOrDefault(t => Missing(t, spec.Required).Count == 0);
                var create = ToCreate(finder, spec);
                status.CanRead |= readable != null;
                if (readable != null) status.MissingOptional.AddRange(Missing(create ?? readable, spec.Optional));
                if (create == null && status.Reason == null && (needed == null || needed(spec))) status.Reason = WhyNot(finder, system, spec);
            }
            status.CanWrite = status.Reason == null;
            return status;
        }

        private static Issue WhyNot(ITypeFinder finder, SystemId system, TypeSpec spec)
        {
            var found = finder.Find(spec.FullName);
            if (found.Count == 0) return new Issue(IssueLevel.Error, "ypcNotInstalled", "{0} is not installed", system);
            var candidate = Candidates(finder, spec).FirstOrDefault();
            return candidate != null ? Unsupported(candidate, spec)
                : new Issue(IssueLevel.Error, "ypcBundledOnly", "Only the copy of {0} inside {1} was found, which cannot be used", system, AssemblyOf(found[0]));
        }

        private static IEnumerable<Type> Candidates(ITypeFinder finder, TypeSpec spec)
        {
            var found = finder.Find(spec.FullName);
            return spec.CreateIn == null ? found.OrderBy(AssemblyOf, StringComparer.Ordinal)
                : spec.CreateIn.SelectMany(name => found.Where(t => AssemblyOf(t) == name));
        }

        private static bool Has(Type type, string path)
        {
            foreach (string step in path.Replace("[]", ".[]").Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries))
            {
                type = step == "[]" ? ElementOf(type) : FieldOf(type, step);
                if (type == null) return false;
            }
            return true;
        }

        private static Type ElementOf(Type type)
        {
            if (type.IsArray) return type.GetElementType();
            return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0] : null;
        }

        private static Type FieldOf(Type type, string name)
        {
            const BindingFlags own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (; type != null; type = type.BaseType)
            {
                var field = type.GetField(name, own);
                if (field != null && IsSerialized(field)) return field.FieldType;
            }
            return null;
        }

        private static bool IsSerialized(FieldInfo field) =>
            (field.Attributes & (FieldAttributes.NotSerialized | FieldAttributes.InitOnly)) == 0
            && (field.IsPublic || field.IsDefined(typeof(SerializeField), false) || field.IsDefined(typeof(SerializeReference), false));
    }

    public sealed class SystemStatus
    {
        /// <summary>At least one of its types has all it needs.</summary>
        public bool CanRead;
        /// <summary>All types to be added are there.</summary>
        public bool CanWrite;
        /// <summary>Why it can't be written; null when it can.</summary>
        public Issue Reason;
        public readonly List<string> MissingOptional = new List<string>();
    }
}
