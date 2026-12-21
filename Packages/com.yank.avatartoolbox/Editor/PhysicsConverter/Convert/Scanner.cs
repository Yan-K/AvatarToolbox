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
        private readonly IReadOnlyList<ISystemAdapter> _adapters;
        private readonly ITypeFinder _types;
        private readonly IDefaults _defaults;

        public Scanner(IReadOnlyList<ISystemAdapter> adapters, ITypeFinder types, IDefaults defaults)
        {
            _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
            _types = types ?? throw new ArgumentNullException(nameof(types));
            _defaults = defaults ?? throw new ArgumentNullException(nameof(defaults));
        }

        /// <param name="roots">One inside another, or the same one again, is left out.</param>
        public ScanResult Scan(IReadOnlyList<SourceRoot> roots, bool includeInactive) => new Pass(this, includeInactive).Run(roots);

        /// <summary>The number of missing scripts under an object, those in nested prefabs included.</summary>
        internal static int MissingScripts(GameObject root, ICollection<UnityEngine.Object> objects = null)
        {
            int count = 0;
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                int here = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
                if (here > 0) objects?.Add(t.gameObject);
                count += here;
            }
            return count;
        }

        internal static Issue Unexpected(Exception e)
        {
            Debug.LogException(e);
            return new Issue(IssueLevel.Error, "ypcUnexpected", "{0}", e.Message);
        }

        /// <summary>One scan.</summary>
        private sealed class Pass
        {
            private readonly IReadOnlyList<ISystemAdapter> _adapters;
            private readonly ITypeFinder _types;
            private readonly IDefaults _defaults;
            private readonly bool _includeInactive;

            private readonly ScanResult _result = new ScanResult();
            private readonly List<(SourceItem item, ISystemAdapter adapter)> _found = new List<(SourceItem item, ISystemAdapter adapter)>();
            private readonly Dictionary<(ISystemAdapter, Type), bool> _supported = new Dictionary<(ISystemAdapter, Type), bool>();
            private readonly Dictionary<Component, (IReadOnlyList<ColliderSpec> specs, List<Issue> issues)> _colliders = new Dictionary<Component, (IReadOnlyList<ColliderSpec> specs, List<Issue> issues)>();
            private readonly ReadCache _cache = new ReadCache();

            public Pass(Scanner scanner, bool includeInactive)
            {
                _adapters = scanner._adapters;
                _types = scanner._types;
                _defaults = scanner._defaults;
                _includeInactive = includeInactive;
            }

            public ScanResult Run(IReadOnlyList<SourceRoot> roots)
            {
                for (int i = 0; i < roots.Count; i++)
                    if (roots[i] != null && roots[i].Root && !IsInside(roots, i)) _result.Roots.Add(roots[i]);

                foreach (var root in _result.Roots) Find(root);
                ReportMissingScripts();
                // Only now: reading one chain takes knowing where the others start.
                foreach (var (item, adapter) in _found) Read(item, adapter);
                NumberConstraints();
                _result.Animations = AnimationIndex.Build(_result.Roots);
                if (!_result.Animations.IsComplete) _result.Issues.Add(new Issue(IssueLevel.Warning, "ypcReportNoAnimations", "Animations were not checked"));
                FindReferences();
                return _result;
            }

            private static bool IsInside(IReadOnlyList<SourceRoot> roots, int index)
            {
                var own = roots[index].Root;
                for (int i = 0; i < roots.Count; i++)
                    if (i != index && roots[i] != null && roots[i].Covers(own.transform) && (roots[i].Root != own || i < index)) return true;
                return false;
            }

            private void Find(SourceRoot root)
            {
                void Report(Issue issue) => Issue.Add(_result.Issues, issue);
                var contexts = new List<(ISystemAdapter adapter, ScanContext context)>();
                foreach (var adapter in _adapters)
                    contexts.Add((adapter, new ScanContext(root, _types, _includeInactive, (component, element) => Add(root, adapter, component, element), Report)));

                foreach (var component in root.Root.GetComponentsInChildren<Component>(true))
                {
                    if (!component || component is Transform) continue;
                    foreach (var (adapter, context) in contexts)
                    {
                        try
                        {
                            if (!IsSupported(adapter, component)) continue;
                            adapter.Find(component, context);
                            if (adapter is IPhysicsAdapter physics && physics.IsCollider(component) && !_result.Colliders.Contains(component)) _result.Colliders.Add(component);
                        }
                        catch (Exception e) when (!(e is OperationCanceledException)) { Report(Unexpected(e)); }
                    }
                }
            }

            private void Add(SourceRoot root, ISystemAdapter adapter, Component component, int element)
            {
                var item = new SourceItem { System = adapter.Id, Root = root, Component = component, Element = element };
                _found.Add((item, adapter));
                (_includeInactive || IsOn(root, component) ? _result.Items : _result.Unlisted).Add(item);
            }

            // Not activeInHierarchy: that is off for everything in a file, and in an avatar that is turned off as a whole.
            private static bool IsOn(SourceRoot root, Component component)
            {
                if (component is Behaviour behaviour && !behaviour.enabled) return false;
                for (var t = component.transform; t && t != root.Root.transform; t = t.parent)
                    if (!t.gameObject.activeSelf) return false;
                return true;
            }

            /// <summary>Whether this version of the type has what the adapter can't do without. What else it lacks is skipped, with a warning.</summary>
            private bool IsSupported(ISystemAdapter adapter, Component component)
            {
                var type = component.GetType();
                if (_supported.TryGetValue((adapter, type), out bool supported)) return supported;
                supported = true;
                foreach (var spec in adapter.Types)
                {
                    if (spec.FullName != type.FullName) continue;
                    var issue = TypeCheck.Unsupported(type, spec);
                    if (issue != null)
                    {
                        issue.Category = adapter.Category;
                        Issue.Add(_result.Issues, issue);
                        supported = false;
                    }
                    else if (TypeCheck.Skipped(type, spec) is Issue skipped) Skip(skipped, adapter);
                }
                _supported.Add((adapter, type), supported);
                return supported;
            }

            /// <summary>One warning for each type about all that it lacks, for the scan as a whole rather than for every item.</summary>
            private void Skip(Issue skipped, ISystemAdapter adapter)
            {
                skipped.Category ??= adapter.Category;
                TypeCheck.AddSkipped(_result.Issues, skipped);
            }

            /// <summary>Where an issue that comes up while reading goes.</summary>
            private void Tell(List<Issue> issues, Issue issue, ISystemAdapter adapter)
            {
                if (issue.Key == TypeCheck.SkippedKey) Skip(issue, adapter);
                else Issue.Add(issues, issue);
            }

            private void ReportMissingScripts()
            {
                var objects = new List<UnityEngine.Object>();
                int count = _result.Roots.Sum(root => MissingScripts(root.Root, objects));
                if (count == 0) return;
                var issue = new Issue(IssueLevel.Warning, "ypcMissingScripts", "Missing scripts: {0}", count);
                issue.Objects.AddRange(objects);
                _result.Issues.Add(issue);
            }

            private void Read(SourceItem item, ISystemAdapter adapter)
            {
                void Report(Issue issue) => Tell(item.Issues, issue, adapter);
                var context = new ReadContext(item.Root, _types, _defaults, Report, collider => Collider(collider, item, adapter), _cache);
                try { item.Model = adapter.Read(item, context); }
                catch (Exception e) when (!(e is OperationCanceledException)) { Report(Unexpected(e)); }

                if (item.Model == null && !item.Issues.Exists(i => i.Level == IssueLevel.Error))
                    Report(new Issue(IssueLevel.Error, "ypcUnexpected", "{0}", adapter.DisplayName + " could not be read"));
            }

            private IReadOnlyList<ColliderSpec> Collider(Component collider, SourceItem user, ISystemAdapter adapter)
            {
                if (!_colliders.TryGetValue(collider, out var known))
                {
                    known = (Array.Empty<ColliderSpec>(), new List<Issue>());
                    var issues = known.issues;
                    try
                    {
                        // Its own system first, in case another one takes the same component.
                        var reader = _adapters.Where(a => a == adapter).Concat(_adapters).OfType<IPhysicsAdapter>().FirstOrDefault(a => IsSupported(a, collider) && a.IsCollider(collider));
                        if (reader != null)
                        {
                            var root = _result.Roots.Find(r => r.Covers(collider.transform)) ?? user.Root;
                            known.specs = reader.ReadCollider(collider, new ReadContext(root, _types, _defaults, issue => Tell(issues, issue, reader), null, _cache)) ?? known.specs;
                        }
                    }
                    catch (Exception e) when (!(e is OperationCanceledException)) { Issue.Add(issues, Unexpected(e)); }
                    _colliders.Add(collider, known);
                }
                foreach (var issue in known.issues) Issue.Add(user.Issues, issue.Copy());
                return known.specs;
            }

            /// <summary>Until here the order is what the system itself goes by, if it has a number for that.</summary>
            private void NumberConstraints()
            {
                var all = _found.Select(f => f.item.Model).OfType<ConstraintSpec>().ToList();
                foreach (var same in all.GroupBy(c => c.Target))
                {
                    int next = 0;
                    foreach (var constraint in same.OrderBy(c => c.System).ThenBy(c => c.Order).ToList()) constraint.Order = next++;
                }
            }

            private void FindReferences()
            {
                var systems = new Dictionary<Component, HashSet<SystemId>>();
                void Know(Component component, SystemId system)
                {
                    if (!systems.TryGetValue(component, out var of)) systems.Add(component, of = new HashSet<SystemId>());
                    of.Add(system);
                }
                foreach (var (item, _) in _found) Know(item.Component, item.System);
                foreach (var collider in _result.Colliders)
                    foreach (var adapter in _adapters)
                        if (adapter is IPhysicsAdapter physics && physics.IsCollider(collider)) Know(collider, adapter.Id);
                if (systems.Count == 0) return;

                var seen = new HashSet<Component>();
                foreach (var root in _result.Roots)
                    foreach (var component in References.AvatarOf(root).GetComponentsInChildren<Component>(true))
                    {
                        if (!component || component is Transform || !seen.Add(component)) continue;
                        foreach (var reference in References.Of(component))
                        {
                            if (!(reference is Component to) || to == component || !systems.TryGetValue(to, out var of) || IsPartOf(component, of, systems)) continue;
                            if (!_result.ReferencedBy.TryGetValue(to, out var by)) _result.ReferencedBy.Add(to, by = new List<Component>());
                            if (!by.Contains(component)) by.Add(component);
                        }
                    }
            }

            /// <summary>Whether a component belongs to the same system and was looked at, so that its references are accounted for.</summary>
            private bool IsPartOf(Component component, HashSet<SystemId> systems, Dictionary<Component, HashSet<SystemId>> known)
            {
                if (!_result.Roots.Exists(r => r.Covers(component.transform))) return false;
                if (known.TryGetValue(component, out var own) && own.Overlaps(systems)) return true;
                string name = component.GetType().FullName;
                return _adapters.Any(a => systems.Contains(a.Id) && a.Types.Any(t => t.FullName == name));
            }
        }
    }
}
