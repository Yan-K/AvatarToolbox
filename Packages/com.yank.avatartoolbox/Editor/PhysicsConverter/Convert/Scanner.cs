using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Takes in what <see cref="ISystemAdapter.Find"/> finds under one source.</summary>
    public sealed class ScanContext
    {
        private readonly Action<Component, int> _add;
        private readonly Action<Issue> _report;

        public SourceRoot Root { get; }
        public ITypeFinder Types { get; }
        public bool IncludeInactive { get; }

        public ScanContext(SourceRoot root, ITypeFinder types, bool includeInactive, Action<Component, int> add, Action<Issue> report)
        {
            Root = root;
            Types = types;
            IncludeInactive = includeInactive;
            _add = add;
            _report = report;
        }

        /// <param name="element">Index of the element when a component has several; −1 = the whole component.</param>
        public void Add(Component component, int element = -1) => _add(component, element);
        public void Report(Issue issue) => _report(issue);
    }

    /// <summary>What one scan keeps for all that it reads, in every source.</summary>
    public sealed class ReadCache
    {
        internal readonly Dictionary<object, object> Shared = new Dictionary<object, object>();
        private readonly Dictionary<GameObject, ILookup<string, Component>> _components = new Dictionary<GameObject, ILookup<string, Component>>();

        internal IReadOnlyList<Component> Components(GameObject root, string fullName)
        {
            if (!_components.TryGetValue(root, out var all))
                _components.Add(root, all = root.GetComponentsInChildren<Component>(true).Where(c => c).ToLookup(c => c.GetType().FullName));
            return all[fullName].ToArray();
        }
    }

    /// <summary>What <see cref="ISystemAdapter.Read"/> can look at.</summary>
    public sealed class ReadContext
    {
        private static readonly HashSet<MethodInfo> s_notOnlyComputing = new HashSet<MethodInfo>();

        private readonly IDefaults _defaults;
        private readonly Action<Issue> _report;
        private readonly Func<Component, IReadOnlyList<ColliderSpec>> _colliders;
        private readonly ReadCache _cache;

        public SourceRoot Root { get; }
        public ITypeFinder Types { get; }

        /// <param name="report">Takes the issues of the item that is read.</param>
        /// <param name="colliders">Reads a collider, the same objects every time; never asked for null. Null when there are no colliders.</param>
        /// <param name="cache">One for the whole scan; null = one of its own.</param>
        public ReadContext(SourceRoot root, ITypeFinder types, IDefaults defaults, Action<Issue> report, Func<Component, IReadOnlyList<ColliderSpec>> colliders = null, ReadCache cache = null)
        {
            Root = root;
            Types = types;
            _defaults = defaults;
            _report = report;
            _colliders = colliders;
            _cache = cache ?? new ReadCache();
        }

        /// <summary>To be disposed of when all of the component has been read.</summary>
        public Fields Open(Component component, FeatureLog log) => new Fields(component, _defaults.Of(component.GetType()), log, _report);

        /// <summary>Always the same objects for the same component; empty for null.</summary>
        public IReadOnlyList<ColliderSpec> Colliders(Component collider) => collider && _colliders != null ? _colliders(collider) : Array.Empty<ColliderSpec>();

        /// <summary>All of exactly this type under the same source, inactive ones included. Types of Unity itself work too.</summary>
        public IReadOnlyList<Component> Components(string fullName) => _cache.Components(Root.Root, fullName);

        /// <summary>
        /// Gives the same object for the same key all through the scan, also in other sources. For a collider that has no component
        /// but is listed by several chains. The key is a tuple that starts with the <see cref="SystemId"/>, so that adapters don't
        /// get each other's.
        /// </summary>
        public T Shared<T>(object key, Func<T> create)
        {
            if (!_cache.Shared.TryGetValue(key, out var value)) _cache.Shared.Add(key, value = create());
            return (T)value;
        }

        /// <summary>
        /// Calls a method of a source component that only computes something; out parameters end up in <paramref name="arguments"/>.
        /// False when there is no such method, when it throws, or when the component is not the same afterwards. In that case it is
        /// put back, and the method is never called again. Only for what can't be found out in any other way.
        /// </summary>
        public bool TryCompute(Component component, string method, object[] arguments, out object result)
        {
            result = null;
            if (!component) return false;
            var info = MethodOf(component.GetType(), method, arguments);
            if (info == null || s_notOnlyComputing.Contains(info)) return false;

            string before = EditorJsonUtility.ToJson(component);
            bool done = false;
            try
            {
                result = info.Invoke(component, arguments);
                done = true;
            }
            catch (TargetInvocationException) { }
            if (EditorJsonUtility.ToJson(component) == before) return done;

            EditorJsonUtility.FromJsonOverwrite(before, component);
            s_notOnlyComputing.Add(info);
            result = null;
            return false;
        }

        public void Report(Issue issue) => _report(issue);

        private static MethodInfo MethodOf(Type type, string name, object[] arguments)
        {
            const BindingFlags own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (; type != null; type = type.BaseType)
                foreach (var method in type.GetMethods(own))
                    if (method.Name == name && !method.ContainsGenericParameters && Takes(method.GetParameters(), arguments)) return method;
            return null;
        }

        private static bool Takes(ParameterInfo[] parameters, object[] arguments)
        {
            if (parameters.Length != arguments.Length) return false;
            for (int i = 0; i < parameters.Length; i++)
            {
                var type = parameters[i].ParameterType;
                bool fits = parameters[i].IsOut
                    || (arguments[i] == null ? !type.IsValueType : (type.IsByRef ? type.GetElementType() : type).IsInstanceOfType(arguments[i]));
                if (!fits) return false;
            }
            return true;
        }
    }

    public sealed class ScanResult
    {
        public readonly List<SourceRoot> Roots = new List<SourceRoot>();
        /// <summary>Of all systems, also the one to convert to, in the order of the hierarchy.</summary>
        public readonly List<SourceItem> Items = new List<SourceItem>();
        /// <summary>Inactive ones that were left out. Not shown and not converted, but read all the same: they may be in the way, or use what others use.</summary>
        public readonly List<SourceItem> Unlisted = new List<SourceItem>();
        /// <summary>The collider components of all systems.</summary>
        public readonly List<Component> Colliders = new List<Component>();
        public readonly List<Issue> Issues = new List<Issue>();
        /// <summary>The other components that refer to a source or a collider.</summary>
        public readonly Dictionary<Component, List<Component>> ReferencedBy = new Dictionary<Component, List<Component>>();
        public AnimationIndex Animations;
    }

    /// <summary>Finds and reads everything that can be converted. Changes nothing.</summary>
    public sealed class Scanner
    {
        public Scanner(IReadOnlyList<ISystemAdapter> adapters, ITypeFinder types, IDefaults defaults) => throw new NotImplementedException();
        public ScanResult Scan(IReadOnlyList<SourceRoot> roots, bool includeInactive) => throw new NotImplementedException();
    }
}
