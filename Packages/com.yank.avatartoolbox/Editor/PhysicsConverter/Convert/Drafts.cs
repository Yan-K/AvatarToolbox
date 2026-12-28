using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>A plan item while it is worked out, with what only matters until then.</summary>
    internal sealed class Draft
    {
        public readonly PlanItem Item;
        public readonly SessionDraft Session;
        public readonly SourceRoot Root;
        /// <summary>The system it is converted from.</summary>
        public readonly SystemId From;
        /// <summary>The features that are converted in full.</summary>
        public readonly HashSet<Feature> Handled = new HashSet<Feature>();
        /// <summary>The issues about the item itself, without those from what it shares.</summary>
        public readonly List<Issue> Told = new List<Issue>();
        public readonly List<Draft> Needs = new List<Draft>();
        public readonly List<PlannedChains> Chains = new List<PlannedChains>();
        public readonly List<(ObjectRef component, Transform target, ConstraintKind kind)> Constraints = new List<(ObjectRef component, Transform target, ConstraintKind kind)>();

        /// <param name="source">Null for something that several items share.</param>
        public Draft(SourceItem source, SystemId target, SessionDraft session, SourceRoot root, SystemId from)
        {
            Item = new PlanItem { Source = source, Target = target };
            Session = session;
            Root = root;
            From = from;
        }

        /// <summary>It was planned when it was the turn of another one that it goes together with.</summary>
        public bool Planned;

        public SourceItem Source => Item.Source;
        public bool Blocked => Item.Blocked;

        /// <summary>It is the object at the end of a chain, see <see cref="Planning.End"/>.</summary>
        private bool IsEnd => Source == null && Item.Operations.Count > 0 && Item.Operations[0] is AddObject added && added.Helper == HelperKind.EndBone;

        /// <summary>The components it shares with other sources, as if they were its own.</summary>
        public IEnumerable<Draft> Merged => Needs.Where(n => n.Item.Merges.Count > 0);

        /// <summary>The first component it adds for itself, or that it goes into with others; Null when there is none.</summary>
        public ObjectRef Added => Chains.Count > 0 ? Chains[0].Component : Constraints.Count > 0 ? Constraints[0].component : Merged.Select(m => m.Added).FirstOrDefault();

        public void Tell(Issue issue)
        {
            Told.Add(issue);
            Issue.Add(Item.Issues, issue.Copy());
        }

        /// <summary>What goes wrong with something shared goes wrong for everyone who needs it.</summary>
        public void Absorb()
        {
            foreach (var need in WithNeeds(new[] { this }))
                if (need != this)
                    foreach (var issue in need.Item.Issues) Issue.Add(Item.Issues, issue.Copy());
        }

        public void AddChains(ObjectRef component, IReadOnlyList<Chain> chains, ChainSet model = null)
        {
            if (component.IsNull) throw new ArgumentException("There is no component.", nameof(component));
            var same = Chains.Find(c => c.Component.Equals(component));
            if (same != null) same.Chains = same.Chains.Concat(chains).ToArray();
            else Chains.Add(new PlannedChains { Component = component, Model = model ?? Source?.Model as ChainSet ?? Session.SetOf(chains), Chains = chains.ToArray() });
        }

        public void AddConstraint(ObjectRef component, Transform target, ConstraintKind kind)
        {
            if (component.IsNull) throw new ArgumentException("There is no component.", nameof(component));
            Constraints.Add((component, target, kind));
        }

        /// <summary>It is not converted. Only its issues are left.</summary>
        public void Drop()
        {
            Item.Operations.Clear();
            Item.Bindings.Clear();
            Needs.Clear();
            Chains.Clear();
            Constraints.Clear();
        }

        /// <summary>The given ones and all that they need, each once and after what it needs.</summary>
        public static List<Draft> WithNeeds(IEnumerable<Draft> drafts)
        {
            var seen = new HashSet<Draft>();
            var all = new List<Draft>();
            void Put(Draft draft)
            {
                if (!seen.Add(draft)) return;
                // On every bone the end comes after the colliders, whichever was asked for first.
                foreach (var need in draft.Needs.OrderBy(n => n.IsEnd)) Put(need);
                all.Add(draft);
            }
            foreach (var draft in drafts) Put(draft);
            return all;
        }

        /// <summary>Returns what puts everything back to how it is now.</summary>
        public Action Remember()
        {
            var issues = Item.Issues.ConvertAll(i => i.Copy());
            var handled = Handled.ToArray();
            var chains = Chains.ConvertAll(c => (planned: c, own: c.Chains));
            int operations = Item.Operations.Count, bindings = Item.Bindings.Count, told = Told.Count, needs = Needs.Count, constraints = Constraints.Count;
            return () =>
            {
                Item.Issues.Clear();
                Item.Issues.AddRange(issues);
                Handled.IntersectWith(handled);
                Cut(Chains, chains.Count);
                foreach (var (planned, own) in chains) planned.Chains = own;
                Cut(Item.Operations, operations);
                Cut(Item.Bindings, bindings);
                Cut(Told, told);
                Cut(Needs, needs);
                Cut(Constraints, constraints);
            };
        }

        private static void Cut<T>(List<T> list, int count) => list.RemoveRange(count, list.Count - count);
    }

    /// <summary>Everything that is carried out together, and what is there besides the selected items.</summary>
    internal sealed class SessionDraft
    {
        public readonly PlanSession Plan;
        /// <summary>All of the scan that belong here, also those without anything selected.</summary>
        public readonly List<SourceRoot> Roots = new List<SourceRoot>();
        /// <summary>All items under the <see cref="Roots"/>, unlisted ones last.</summary>
        public readonly List<SourceItem> Items = new List<SourceItem>();
        /// <summary>One for each selected item, in the order they are carried out. Blocked ones stay.</summary>
        public readonly List<Draft> Drafts = new List<Draft>();
        public Dictionary<(SystemId target, object key), (object value, Draft draft)> Shared = new Dictionary<(SystemId target, object key), (object value, Draft draft)>();

        /// <summary>What to do with the originals, and for which items.</summary>
        public readonly List<(RetireStep step, List<Draft> users)> Steps = new List<(RetireStep step, List<Draft> users)>();
        /// <summary>Shared originals that have been decided about, whatever the outcome.</summary>
        public readonly HashSet<Component> Decided = new HashSet<Component>();

        private readonly Dictionary<SystemId, List<SourceItem>> _live = new Dictionary<SystemId, List<SourceItem>>();
        private readonly Dictionary<SystemId, SourceItem[]> _of = new Dictionary<SystemId, SourceItem[]>();
        private HashSet<Transform> _bones, _movable;

        public SessionDraft(PlanSession plan) { Plan = plan; }

        public List<Draft> Converted => Drafts.FindAll(d => !d.Blocked);

        /// <summary>All bones of all chains, whether or not they will be converted.</summary>
        public HashSet<Transform> Bones => _bones ??= BonesOf(Items.Select(i => i.Model).OfType<ChainSet>().SelectMany(s => s.Chains));

        /// <summary>Bones that an animation can move, and what a constraint moves, whether or not it will be converted.</summary>
        public HashSet<Transform> Movable => _movable ??=
            new HashSet<Transform>(Roots.SelectMany(References.BodyOf).Concat(Items.Select(i => i.Model).OfType<ConstraintSpec>().Select(c => c.Target)).Where(t => t));

        public static HashSet<Transform> BonesOf(IEnumerable<Chain> chains) =>
            new HashSet<Transform>(chains.SelectMany(c => c.Bones).Select(b => b.Bone).Where(b => b));

        public IReadOnlyList<SourceItem> Of(SystemId system)
        {
            if (!_of.TryGetValue(system, out var items)) _of.Add(system, items = Items.Where(i => i.System == system).ToArray());
            return items;
        }

        public IReadOnlyList<SourceItem> ItemsTo(SystemId target) => _live.TryGetValue(target, out var items) ? items : (IReadOnlyList<SourceItem>)Array.Empty<SourceItem>();

        /// <summary>To be called whenever an item has been blocked.</summary>
        public void UpdateItems()
        {
            _live.Clear();
            foreach (var group in Converted.GroupBy(d => d.Item.Target)) _live.Add(group.Key, group.Select(d => d.Source).ToList());
        }

        // What is read-only, as in an installed package, can still be copied, and the copy is not.
        public bool CanWrite(Transform t) => t && (Plan.Copies || (t.gameObject.hideFlags & HideFlags.NotEditable) == 0) && Roots.Exists(r => r.Covers(t));

        /// <summary>The set that a chain is from.</summary>
        public ChainSet SetOf(IReadOnlyList<Chain> chains) =>
            chains.Count == 0 ? null : Items.Select(i => i.Model).OfType<ChainSet>().FirstOrDefault(s => s.Chains.Contains(chains[0]));

        public (RetireStep step, List<Draft> users) StepOf(Component component, int element)
        {
            int index = Steps.FindIndex(s => s.step.Component == component && s.step.Element == element);
            if (index < 0)
            {
                index = Steps.Count;
                Steps.Add((new RetireStep { Component = component, Element = element }, new List<Draft>()));
            }
            return Steps[index];
        }

        /// <summary>For a file: the object at its top, also when only a part of an opened prefab was dropped.</summary>
        public Transform WholeFile() => Copier.OriginalOf(Roots[0]).transform;

        /// <summary>Whether something in a session that works on a copy has a counterpart in it.</summary>
        public bool IsCopied(Transform t) => Plan.IsAsset ? t.IsChildOf(WholeFile()) : Plan.Roots.Exists(r => r.Covers(t));
    }
}
