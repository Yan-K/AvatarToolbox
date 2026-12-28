using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Several sources in one component. Its curves run along every root by itself, so what one chain gets does not depend on the
    // others. Only m_Inert does: it goes by the object of the component.
    public sealed partial class DynamicBoneAdapter
    {
        /// <summary>What one source needs one component for.</summary>
        private sealed class Part
        {
            public SourceItem Item;
            public PlanContext Context;
            public ChainSet Set;
            public List<Tree> Trees;
            /// <summary>The object that a component of its own would go on.</summary>
            public Transform Place;
        }

        private static readonly (string name, Func<Tree, float[]> of, int from)[] s_curved =
        {
            ("damping", t => t.Damping, 1), ("elasticity", t => t.Elasticity, 1), ("stiffness", t => t.Stiffness, 1), ("inert", t => t.Inert, 1), ("radius", t => t.Radius, 0),
        };

        // In the world, as for MagicaCloth2.
        private const float kMostAside = 0.01f;
        // Of a field that would be 0 without rounding, two are never within a share of each other.
        private const float kNothing = 1e-6f;

        public bool TakesSeveralRoots(ITypeFinder types) => TypeCheck.ToCreate(types, ChainType) is Type type && Has(type, "m_Roots");

        public void PlanTogether(MergeContext merge)
        {
            var parts = new List<Part>();
            foreach (var item in merge.Items)
            {
                List<Part> own = null;
                if (merge.Try(item, context => own = PartsOf(item, context))) parts.AddRange(own);
            }
            if (parts.Count == 0) return;

            var type = parts[0].Context.TypeOf(ChainType.FullName);
            var groups = merge.Picked ? InOne(parts) : Alike(parts);
            foreach (var group in groups)
                if (IsCommon(group)) AddCommon(group, type, merge);
                else
                    foreach (var part in group) AddComponent(part.Set, part.Trees, type, part.Context);

            foreach (var own in parts.GroupBy(p => p.Item))
            {
                var context = merge.Of(own.Key);
                int count = groups.Sum(g => IsCommon(g) ? Mathf.Min(g.Count(own.Contains), 1) : g.Count(own.Contains));
                if (count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", count));
                ReportDifferences((ChainSet)own.Key.Model, type, context);
            }
        }

        private List<Part> PartsOf(SourceItem item, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            // So that one whose colliders can't be converted is out before it is in the way of the others.
            if (context.Options.ConvertColliders)
                foreach (var collider in set.Colliders.Where(c => c.Shape != ColliderShape.Plane)) context.Colliders(collider);
            return GroupsOf(set, context.TypeOf(ChainType.FullName), context)
                .ConvertAll(trees => new Part { Item = item, Context = context, Set = set, Trees = trees, Place = PlaceOf(set, trees[0], context, null) });
        }

        private static bool IsCommon(List<Part> group) => group.Exists(p => p.Item != group[0].Item);

        private static bool AreNested(Part a, Part b) =>
            a.Trees.Exists(x => b.Trees.Exists(y => x.Chain.Root.IsChildOf(y.Chain.Root) || y.Chain.Root.IsChildOf(x.Chain.Root)));

        private static bool IsInert(Part part) => part.Trees.Exists(t => t.Inert.Any(i => i > kNothing));

        private static Transform PlaceFor(List<Part> group) => MergeContext.PlaceFor(group.Select(p => p.Place), group[0].Context);

        /// <summary>Puts each part into the first component in which none of them swings differently.</summary>
        private static List<List<Part>> Alike(List<Part> parts)
        {
            var groups = new List<List<Part>>();
            foreach (var part in parts)
            {
                var group = groups.Find(g => IsAlike(g, part));
                if (group != null) group.Add(part);
                else groups.Add(new List<Part> { part });
            }
            return groups;
        }

        private static bool IsAlike(List<Part> group, Part part)
        {
            if (!group.TrueForAll(p => p.Trees.TrueForAll(a => part.Trees.TrueForAll(b => CanShare(a, b, kNothing))) && !AreNested(p, part))) return false;
            var all = group.Append(part).ToList();
            var place = PlaceFor(all);
            if (all.Exists(IsInert) && !all.TrueForAll(p => MovesAs(place, p.Place, part.Context))) return false;
            if (!part.Context.CanWrite(place) || ScaleOf(place) < 1e-5f || !all.TrueForAll(p => IsTurnedOffWith(p, place))) return false;
            var chains = all.SelectMany(p => p.Trees).ToList();
            bool adds = AddsEndBones(chains.Select(t => t.Chain), part.Context);
            return all.TrueForAll(p => AddsEndBones(p.Trees.Select(t => t.Chain), p.Context) == adds) && (adds || HaveOneEnd(chains, out _));
        }

        /// <summary>The movement that is taken out is that of the object, so another one must move the same, also when the avatar turns.</summary>
        private static bool MovesAs(Transform place, Transform own, PlanContext context) => place == own || context.MovesWith(place, own) && Vector3.Distance(place.position, own.position) <= kMostAside;

        /// <summary>Whether what turns a component of its own off still turns the one on this object off.</summary>
        private static bool IsTurnedOffWith(Part part, Transform place) =>
            !ObjectsAbove(part.Set.Host, place).Exists(o => part.Place.IsChildOf(o.transform) && (!o.activeSelf || part.Context.Animations.TurnsOnOrOff(new[] { o })));

        /// <summary>All in one with the values of the first, but for roots under other roots, whose bones would be moved twice.</summary>
        private static List<List<Part>> InOne(List<Part> parts)
        {
            var lead = parts.Where(p => p.Item == parts[0].Item).OrderByDescending(p => p.Trees.Count).First();
            var together = new List<Part>();
            var groups = new List<List<Part>> { together };
            foreach (var part in parts.OrderBy(p => p != lead))
            {
                var other = together.Find(p => AreNested(p, part));
                if (other == null)
                {
                    together.Add(part);
                    continue;
                }
                var (a, b) = (from x in part.Trees from y in other.Trees where x.Chain.Root.IsChildOf(y.Chain.Root) || y.Chain.Root.IsChildOf(x.Chain.Root) select (x.Chain.Root, y.Chain.Root)).First();
                if (b.IsChildOf(a)) (a, b) = (b, a);
                part.Context.Report(On(a.gameObject, new Issue(IssueLevel.Warning, "ypcMergeNested", "{0} is under {1}, so they cannot be in one component", a, b)));
                groups.Add(new List<Part> { part });
            }
            return groups;
        }

        private void AddCommon(List<Part> group, Type type, MergeContext merge)
        {
            var items = group.Select(p => p.Item).Distinct().ToList();
            var lead = group[0];
            var context = merge.Share(items);
            var place = PlaceFor(group);
            if (!CanHold(place, context)) return;

            merge.Tell(items, place.gameObject, context);
            var trees = group.SelectMany(p => p.Trees).ToList();
            var sets = group.Select(p => p.Set).Distinct().ToList();
            if (merge.Picked) ReportPicked(group, place, type, context);
            else
                foreach (var part in group) PlaceOf(part.Set, part.Trees[0], part.Context, part.Context.Report);

            var model = new ChainSet { System = lead.Set.System, Host = lead.Set.Host };
            foreach (var set in sets)
            {
                model.Chains.AddRange(set.Chains);
                model.Exclusions.AddRange(set.Exclusions.Except(model.Exclusions).ToList());
                model.ImpliedExclusions.AddRange(set.ImpliedExclusions.Except(model.ImpliedExclusions).ToList());
            }
            var component = context.Ops.AddComponent(ObjectRef.To(place.gameObject), type);
            context.Chains(component, trees.ConvertAll(t => t.Chain), model);
            foreach (var part in group.GroupBy(p => p.Item).Select(own => own.First())) LeaveHost(part.Set, place, component, part.Context);
            Write(component, trees, merge.Picked ? lead.Trees : trees, lead.Set.Friction, place, IsOnAt(place, lead.Set), type,
                () => sets.SelectMany(s => CollidersOf(s, trees, context)).Distinct().ToList(), context);
        }

        /// <summary>What changes for each of them.</summary>
        private static void ReportPicked(List<Part> group, Transform place, Type type, PlanContext context)
        {
            var lead = group[0];
            var differences = new MergeDifferences();
            bool on = IsOnAt(place, lead.Set), collides = context.Options.ConvertColliders && group.Exists(p => p.Set.Colliders.Count > 0);
            var used = s_curved.ToDictionary(f => f.name, f => FieldOf(lead.Trees, f.of, f.from));
            foreach (var part in group)
            {
                differences.Add(part.Item, "enabled", on, IsOnAt(place, part.Set));
                foreach (var tree in part.Trees)
                {
                    foreach (var (name, of, from) in s_curved)
                    {
                        if (name == "radius" && !collides) continue;
                        // As the component gets them on its own, which is off by what a curve leaves out.
                        var own = FieldOf(new List<Tree> { tree }, of, from);
                        differences.Add(part.Item, name, Enumerable.Range(from, tree.Count - from).Select(i => (used[name].At(tree.Place[i]), own.At(tree.Place[i]))));
                    }
                    Vector3 gravity = Average(lead.Trees, t => t.Gravity), force = Average(lead.Trees, t => t.Force);
                    if (!IsSame(gravity, tree.Gravity)) differences.Add(part.Item, "gravity", gravity, tree.Gravity);
                    if (!IsSame(force, tree.Force)) differences.Add(part.Item, "force", force, tree.Force);
                    if (Has(type, "m_FreezeAxis")) differences.Add(part.Item, "freezeAxis", lead.Trees[0].FreezeAxis, tree.FreezeAxis);
                }
                if (Has(type, "m_Friction")) differences.Add(part.Item, "friction", lead.Set.Friction, part.Set.Friction);
            }
            differences.Report(context);

            if (!IsInert(lead)) return;
            foreach (var part in group.Where(p => !MovesAs(place, p.Place, context)))
                context.Report(On(part.Place.gameObject, new Issue(IssueLevel.Approximate, "ypcInertiaWorld", "Movement damping follows {0} instead of {1}", place, part.Place) { Feature = Feature.Inertia }));
        }
    }
}
