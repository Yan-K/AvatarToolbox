using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Source items, known again after another scan by their component and element. Survives a script reload.</summary>
    [Serializable]
    public sealed class ItemSet
    {
        [SerializeField] private List<Component> _components = new List<Component>();
        [SerializeField] private List<int> _elements = new List<int>();

        [NonSerialized] private HashSet<(Component, int)> _items;
        [NonSerialized] private Dictionary<Component, int> _counts;

        // Filled at first use: while Unity loads the lists, the components may not be there yet.
        private HashSet<(Component, int)> Items => _items ??= new HashSet<(Component, int)>(_components.Zip(_elements, (c, e) => (c, e)));

        public bool Contains(SourceItem item) => Items.Contains((item.Component, item.Element));

        public void Set(IEnumerable<SourceItem> items, bool on)
        {
            foreach (var item in items)
            {
                if (on) Items.Add((item.Component, item.Element));
                else Items.Remove((item.Component, item.Element));
            }
            Store();
        }

        /// <summary>
        /// To be told of every scan. When a component has more or fewer elements than before, theirs can't be told apart any
        /// more: if one of them is in the set, all of them are.
        /// </summary>
        public void Follow(ScanResult scan)
        {
            var now = new Dictionary<Component, int>();
            foreach (var item in scan.Items.Concat(scan.Unlisted))
            {
                if (item.Element < 0) continue;
                now.TryGetValue(item.Component, out int count);
                now[item.Component] = count + 1;
            }
            if (_counts != null)
                foreach (var component in now)
                {
                    if (!_counts.TryGetValue(component.Key, out int before) || before == component.Value) continue;
                    if (Items.RemoveWhere(i => i.Item1 == component.Key && i.Item2 >= 0) == 0) continue;
                    for (int i = 0; i < component.Value; i++) Items.Add((component.Key, i));
                }
            _counts = now;
            Store();
        }

        public void Clear()
        {
            Items.Clear();
            Store();
        }

        private void Store()
        {
            _components = Items.Select(i => i.Item1).ToList();
            _elements = Items.Select(i => i.Item2).ToList();
        }
    }

    /// <summary>
    /// The source items that the user wants in one component, in the order they were picked. They stay when the target, a setting
    /// or the list changes, and are known again as those of an <see cref="ItemSet"/>.
    /// </summary>
    [Serializable]
    public sealed class ItemGroups
    {
        [Serializable]
        private sealed class Group
        {
            public List<Component> Components = new List<Component>();
            public List<int> Elements = new List<int>();

            public void Add(SourceItem item)
            {
                Components.Add(item.Component);
                Elements.Add(item.Element);
            }

            public bool Remove(Func<Component, int, bool> which)
            {
                int before = Components.Count;
                for (int i = before - 1; i >= 0; i--)
                {
                    if (!which(Components[i], Elements[i])) continue;
                    Components.RemoveAt(i);
                    Elements.RemoveAt(i);
                }
                return Components.Count < before;
            }
        }

        [SerializeField] private List<Group> _groups = new List<Group>();
        [NonSerialized] private Dictionary<Component, int> _counts;

        /// <summary>Those that are among these items, two at least, each in the order they were picked.</summary>
        public List<IReadOnlyList<SourceItem>> Of(IEnumerable<SourceItem> items)
        {
            var now = new Dictionary<(Component, int), SourceItem>();
            foreach (var item in items) now[(item.Component, item.Element)] = item;
            var found = new List<IReadOnlyList<SourceItem>>();
            foreach (var group in _groups)
            {
                var there = group.Components.Zip(group.Elements, (c, e) => now.TryGetValue((c, e), out var item) ? item : null).Where(i => i != null).ToList();
                if (there.Count > 1) found.Add(there);
            }
            return found;
        }

        /// <summary>One can only be in one group.</summary>
        public void Add(IReadOnlyList<SourceItem> items)
        {
            Remove(items);
            var group = new Group();
            foreach (var item in items) group.Add(item);
            _groups.Add(group);
        }

        public void Remove(IReadOnlyList<SourceItem> items)
        {
            foreach (var group in _groups) group.Remove((c, e) => items.Any(i => i.Component == c && i.Element == e));
            _groups.RemoveAll(g => g.Components.Count < 2);
        }

        /// <summary>To be told of every scan. Elements of a component that has more or fewer than before can't be told apart any more, so they leave their group.</summary>
        public void Follow(ScanResult scan)
        {
            var now = scan.Items.Concat(scan.Unlisted).Where(i => i.Element >= 0).GroupBy(i => i.Component).ToDictionary(g => g.Key, g => g.Count());
            if (_counts != null)
                foreach (var group in _groups) group.Remove((c, e) => e >= 0 && now.TryGetValue(c, out int count) && _counts.TryGetValue(c, out int before) && count != before);
            _counts = now;
        }

        public void Clear() => _groups.Clear();
    }

    /// <summary>
    /// Which of the scanned items are to be converted, and the plans that tell what becomes of them. All are, until the user takes
    /// one out. A plan only holds for exactly these items, as some get in each other's way, so it is made again for every change.
    /// </summary>
    public sealed class ConversionChoice
    {
        private static readonly SourceItem[] s_none = Array.Empty<SourceItem>();

        private readonly Func<ScanResult, ConversionRequest, ConversionPlan> _build;
        private readonly ItemSet _out;
        private readonly ItemGroups _merged;
        private ScanResult _scan;
        private Func<ConversionRequest> _settings;
        private ConversionPlan _plan, _whole;
        private Dictionary<SourceItem, PlanItem> _planned = new Dictionary<SourceItem, PlanItem>(), _wholePlanned = new Dictionary<SourceItem, PlanItem>();
        private readonly Dictionary<SourceItem, bool> _blockedAlone = new Dictionary<SourceItem, bool>();

        /// <param name="build">Makes a plan, as <see cref="Planner.Build"/>.</param>
        /// <param name="takenOut">What the user doesn't want to convert.</param>
        /// <param name="merged">What the user wants in one component.</param>
        public ConversionChoice(Func<ScanResult, ConversionRequest, ConversionPlan> build, ItemSet takenOut, ItemGroups merged = null)
        {
            _build = build;
            _out = takenOut;
            _merged = merged ?? new ItemGroups();
        }

        /// <summary>Never null.</summary>
        public IReadOnlyList<SourceItem> Items => _scan?.Items ?? (IReadOnlyList<SourceItem>)s_none;
        public SystemId? PhysicsTarget { get; private set; }
        public SystemId? ConstraintTarget { get; private set; }
        /// <summary>Of the plan and the scan, those that are about no single item.</summary>
        public IEnumerable<Issue> Issues => (_scan?.Issues ?? Enumerable.Empty<Issue>()).Concat((_plan ?? _whole)?.Issues ?? Enumerable.Empty<Issue>());

        /// <param name="scan">Null = nothing.</param>
        /// <param name="settings">The targets and options for a preview, a new request every time. What it has selected is not looked at.</param>
        public void Show(ScanResult scan, Func<ConversionRequest> settings)
        {
            _scan = null;
            Forget();
            if (scan == null) return;
            var request = settings();
            PhysicsTarget = request.PhysicsTarget;
            ConstraintTarget = request.ConstraintTarget;
            _scan = scan;
            _settings = settings;
            Plan();
        }

        public static Category CategoryOf(SystemId system) => system < SystemId.UnityConstraint ? Category.Physics : Category.Constraint;

        public IEnumerable<SourceItem> Of(Category category) => Items.Where(i => CategoryOf(i.System) == category);

        public SystemId? TargetOf(SourceItem item) => CategoryOf(item.System) == Category.Physics ? PhysicsTarget : ConstraintTarget;

        /// <summary>What would become of it: as chosen, or for one that is not, if all were. Null when there is no target, or it is the target's own.</summary>
        public PlanItem PlanOf(SourceItem item) => (IsWanted(item) ? _planned : _wholePlanned).TryGetValue(item, out var planned) ? planned : null;

        /// <summary>The plan <see cref="PlanOf"/> is from, for the shared items it needs.</summary>
        public ConversionPlan WholePlanOf(SourceItem item) => IsWanted(item) ? _plan : _whole;

        public bool IsTicked(SourceItem item) => IsWanted(item) && PlanOf(item) is PlanItem planned && !planned.Blocked;

        /// <summary>
        /// Not when it can't be converted. One that is only in the way of another can be ticked again when it was taken out, as the
        /// other may be out by then.
        /// </summary>
        public bool CanTick(SourceItem item)
        {
            if (!(PlanOf(item) is PlanItem planned)) return false;
            return !planned.Blocked || !IsWanted(item) && _blockedAlone.TryGetValue(item, out bool blocked) && !blocked;
        }

        public int Ticked(Category category) => Of(category).Count(IsTicked);

        /// <summary>What the user has put together, each in the order it was picked.</summary>
        public IReadOnlyList<IReadOnlyList<SourceItem>> Merged => _merged.Of(Of(Category.Physics));

        /// <param name="items">Two at least, the one whose settings count first.</param>
        public void Merge(IReadOnlyList<SourceItem> items)
        {
            _merged.Add(items);
            Forget();
            Plan();
        }

        /// <summary>Takes a group apart again.</summary>
        public void Split(IReadOnlyList<SourceItem> items)
        {
            _merged.Remove(items);
            Forget();
            Plan();
        }

        public void Tick(IEnumerable<SourceItem> items, bool on)
        {
            _out.Set(items.Where(HasTarget), !on);
            Plan();
        }

        /// <summary>To convert for real. What is blocked goes along, so that the report tells why.</summary>
        public ConversionRequest Request(ConversionRequest settings)
        {
            settings.Selected.Clear();
            settings.Selected.AddRange(Items.Where(IsWanted));
            settings.Merged.Clear();
            settings.Merged.AddRange(Merged);
            return settings;
        }

        private bool HasTarget(SourceItem item) => TargetOf(item) is SystemId target && target != item.System;
        private bool IsWanted(SourceItem item) => HasTarget(item) && !_out.Contains(item);

        private void Forget()
        {
            _plan = _whole = null;
            _planned.Clear();
            _wholePlanned.Clear();
            _blockedAlone.Clear();
        }

        private void Plan()
        {
            _plan = null;
            _planned.Clear();
            if (_scan == null) return;

            var possible = Items.Where(HasTarget).ToList();
            var wanted = possible.Where(IsWanted).ToList();
            if (wanted.Count > 0) _planned = ByItem(_plan = wanted.Count == possible.Count && _whole != null ? _whole : Build(wanted));
            if (wanted.Count == possible.Count)
            {
                _whole = _plan;
                _wholePlanned = new Dictionary<SourceItem, PlanItem>(_planned);
                return;
            }
            if (_whole == null) _wholePlanned = ByItem(_whole = Build(possible));
            foreach (var item in possible)
                if (!IsWanted(item) && !_blockedAlone.ContainsKey(item) && _wholePlanned.TryGetValue(item, out var planned) && planned.Blocked)
                    _blockedAlone.Add(item, ByItem(Build(new List<SourceItem> { item })).TryGetValue(item, out var alone) && alone.Blocked);
        }

        private ConversionPlan Build(List<SourceItem> selected)
        {
            var request = _settings();
            request.Selected.Clear();
            request.Selected.AddRange(selected);
            request.Merged.Clear();
            request.Merged.AddRange(Merged);
            return _build(_scan, request);
        }

        private static Dictionary<SourceItem, PlanItem> ByItem(ConversionPlan plan)
        {
            var items = new Dictionary<SourceItem, PlanItem>();
            foreach (var item in plan.Items)
                if (item.Source != null) items[item.Source] = item;
            return items;
        }
    }
}
