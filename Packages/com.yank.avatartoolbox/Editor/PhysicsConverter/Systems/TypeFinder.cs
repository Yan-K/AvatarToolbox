using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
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
        /// <summary>
        /// Serialized paths without which the type can't be used at all, such as the one that says which bones move. A type of the
        /// same name without one of them is taken for something else. [] stands for an element of a list, as in sources.[].weight.
        /// </summary>
        public string[] Essential = Array.Empty<string>();
        /// <summary>
        /// The other paths that every known version has. A version without some of them is used all the same: what they hold is
        /// skipped, and one warning for the type says so.
        /// </summary>
        public string[] Expected = Array.Empty<string>();
        /// <summary>Paths that only some versions have; skipped without a warning.</summary>
        public string[] Optional = Array.Empty<string>();
        /// <summary>
        /// Paths that are no settings of the user's: which bones it moves, what the component has worked out itself, and how its
        /// inspector looks. Two sources that differ only in them have the same settings.
        /// </summary>
        public string[] NotSettings = Array.Empty<string>();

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
        /// <summary>The key of the warning about what a version lacks, one for each type.</summary>
        public const string SkippedKey = "ypcUnknownVersion";

        private static readonly Regex s_element = new Regex(@"\.Array\.data\[\d+\]|\.\[\]");
        // The window checks every system whenever it plans. Types don't change until the next domain reload.
        private static readonly Dictionary<(Type, string), bool> s_has = new Dictionary<(Type, string), bool>();

        internal static string AssemblyOf(Type type) => type.Assembly.GetName().Name;

        /// <summary>
        /// The serialized paths a type does not have, private fields of its base types included. Looks at the type only, so it
        /// says nothing about components built into Unity, whose fields are not in their C# type.
        /// </summary>
        public static List<string> Missing(Type type, IEnumerable<string> paths) => paths.Where(path => !Has(type, path)).ToList();

        /// <summary>The type to add new components of, the one that lacks the least; null when there is none that can be used.</summary>
        public static Type ToCreate(ITypeFinder finder, TypeSpec spec) => Best(Candidates(finder, spec), spec);

        /// <summary>Null when the type has all that is essential, otherwise an issue with the first field that is missing.</summary>
        public static Issue Unsupported(Type type, TypeSpec spec)
        {
            var missing = Missing(type, spec.Essential);
            return missing.Count == 0 ? null
                : new Issue(IssueLevel.Warning, "ypcVersionUnusable", "{0}: this version has no {1}, so it cannot be used", type.Name, Plain(missing[0]));
        }

        /// <summary>Null when the type has all that every known version has, otherwise one warning with all that it lacks.</summary>
        public static Issue Skipped(Type type, TypeSpec spec)
        {
            var missing = Missing(type, spec.Expected);
            return missing.Count == 0 ? null : Skipped(type.Name, missing);
        }

        /// <summary>The warning that a type has none of these fields, and that what they hold is skipped.</summary>
        public static Issue Skipped(string typeName, IEnumerable<string> paths)
        {
            var plain = paths.Select(Plain).Distinct().ToList();
            var issue = new Issue(IssueLevel.Warning, SkippedKey, "{0}: this version has no {1}. Those settings are skipped", typeName, string.Join(", ", plain));
            issue.Fields.AddRange(plain);
            return issue;
        }

        /// <summary>Adds such a warning to the one about the same type in the list, so that there is one for each type.</summary>
        public static void AddSkipped(List<Issue> issues, Issue skipped)
        {
            int at = issues.FindIndex(i => i.Key == SkippedKey && i.Args.Length > 0 && Equals(i.Args[0], skipped.Args[0]));
            if (at < 0)
            {
                issues.Add(skipped);
                return;
            }
            var known = issues[at];
            if (skipped.Fields.All(known.Fields.Contains)) return;
            var both = Skipped((string)known.Args[0], known.Fields.Concat(skipped.Fields));
            both.Category = known.Category ?? skipped.Category;
            both.Objects.AddRange(known.Objects.Concat(skipped.Objects).Distinct());
            issues[at] = both;
        }

        /// <summary>A path as it is shown: an element of a list is [], whichever it is.</summary>
        public static string Plain(string path) => s_element.Replace(path, "[]");

        /// <summary>
        /// What can be done with a system. <paramref name="needed"/>: the types without which it can't be written, all of them
        /// when null.
        /// </summary>
        public static SystemStatus Status(ITypeFinder finder, SystemId system, IReadOnlyList<TypeSpec> types, Func<TypeSpec, bool> needed = null)
        {
            var status = new SystemStatus();
            foreach (var spec in types)
            {
                var readable = Best(finder.Find(spec.FullName), spec);
                var create = ToCreate(finder, spec);
                status.CanRead |= readable != null;
                if (readable != null)
                {
                    status.MissingOptional.AddRange(Missing(create ?? readable, spec.Optional));
                    var skipped = Skipped(create ?? readable, spec);
                    if (skipped != null) status.Warnings.Add(skipped);
                }
                if (create == null && status.Reason == null && (needed == null || needed(spec))) status.Reason = WhyNot(finder, system, spec);
            }
            status.CanWrite = status.Reason == null;
            return status;
        }

        // The order of the candidates decides between those that lack as much.
        private static Type Best(IEnumerable<Type> candidates, TypeSpec spec) =>
            candidates.Where(t => Missing(t, spec.Essential).Count == 0).OrderBy(t => Missing(t, spec.Expected).Count).FirstOrDefault();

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
            if (!s_has.TryGetValue((type, path), out bool has)) s_has.Add((type, path), has = Walk(type, path));
            return has;
        }

        private static bool Walk(Type type, string path)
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
        /// <summary>What this version lacks, one warning for each type: those settings are skipped.</summary>
        public readonly List<Issue> Warnings = new List<Issue>();
        public readonly List<string> MissingOptional = new List<string>();
    }
}
