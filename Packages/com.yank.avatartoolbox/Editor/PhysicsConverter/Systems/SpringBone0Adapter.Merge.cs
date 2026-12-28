using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Several sources in one component. It has one value of everything for all of its roots, and each is simulated by itself, so
    // the same values are all it takes.
    public sealed partial class SpringBone0Adapter
    {
        public bool TakesSeveralRoots(ITypeFinder types) => true;

        public void PlanTogether(MergeContext merge)
        {
            var parts = new List<Part>();
            var colliders = new Dictionary<SourceItem, List<FieldValue>>();
            foreach (var item in merge.Items)
            {
                List<Part> own = null;
                if (merge.Try(item, context =>
                {
                    own = PartsOf(item, context);
                    if (own.Count > 0) colliders[item] = GroupsFor(own[0].Set, context);
                })) parts.AddRange(own);
            }
            if (parts.Count == 0) return;

            var groups = merge.Picked ? InOne(parts) : Alike(parts);
            foreach (var group in groups)
                if (IsCommon(group)) AddCommon(group, merge);
                else
                    foreach (var part in group) AddComponent(part, colliders[part.Item]);

            foreach (var own in parts.GroupBy(p => p.Item))
            {
                var context = merge.Of(own.Key);
                int count = groups.Sum(g => IsCommon(g) ? Mathf.Min(g.Count(own.Contains), 1) : g.Count(own.Contains));
                if (count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", count));
                ReportRest((ChainSet)own.Key.Model, context);
            }
        }

        private static bool IsCommon(List<Part> group) => group.Exists(p => p.Item != group[0].Item);

        private static bool AreNested(Part a, Part b) => a.Trees.Exists(x => b.Trees.Exists(y => x.Root.IsChildOf(y.Root) || y.Root.IsChildOf(x.Root)));

        private static List<List<Part>> Alike(List<Part> parts)
        {
            var groups = new List<List<Part>>();
            foreach (var part in parts)
            {
                var group = groups.Find(g => g.TrueForAll(p => p.Place.Equals(part.Place) && p.Enabled == part.Enabled && AreSame(p.Trees[0], part.Trees[0]) && !AreNested(p, part)));
                if (group != null) group.Add(part);
                else groups.Add(new List<Part> { part });
            }
            return groups;
        }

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
                var (a, b) = (from x in part.Trees from y in other.Trees where x.Root.IsChildOf(y.Root) || y.Root.IsChildOf(x.Root) select (x.Root, y.Root)).First();
                if (b.IsChildOf(a)) (a, b) = (b, a);
                part.Context.Report(SpringBones.About(new Issue(IssueLevel.Warning, "ypcMergeNested", "{0} is under {1}, so they cannot be in one component", a, b), a.gameObject));
                groups.Add(new List<Part> { part });
            }
            return groups;
        }

        private void AddCommon(List<Part> group, MergeContext merge)
        {
            var items = group.Select(p => p.Item).Distinct().ToList();
            var lead = group[0];
            var context = merge.Share(items);
            var colliders = group.Select(p => p.Set).Distinct().SelectMany(s => GroupsFor(s, context)).Distinct().ToList();
            merge.Tell(items, lead.Place.Existing ? lead.Place.Existing : (object)kHolder, context);
            if (merge.Picked) ReportPicked(group, colliders.Count > 0, context);
            AddComponent(group.SelectMany(p => p.Trees).ToList(), lead, colliders, context);
        }

        /// <summary>What changes for each of them.</summary>
        private static void ReportPicked(List<Part> group, bool collides, PlanContext context)
        {
            var lead = group[0];
            var used = lead.Trees[0];
            var differences = new MergeDifferences();
            foreach (var part in group)
            {
                differences.Add(part.Item, "enabled", lead.Enabled, part.Enabled);
                var own = part.Trees[0];
                differences.Add(part.Item, "stiffnessForce", used.Force.Stiffness, own.Force.Stiffness);
                differences.Add(part.Item, "gravityPower", used.Force.Gravity.magnitude, own.Force.Gravity.magnitude);
                if (used.Force.Gravity != Vector3.zero && own.Force.Gravity != Vector3.zero && Vector3.Angle(used.Force.Gravity, own.Force.Gravity) > 1f)
                    differences.Add(part.Item, "gravityDir", used.Force.Gravity.normalized, own.Force.Gravity.normalized);
                differences.Add(part.Item, "dragForce", used.Force.Drag, own.Force.Drag);
                if (collides) differences.Add(part.Item, "hitRadius", used.Radius, own.Radius);
                if (used.Center != own.Center) differences.Add(part.Item, "center", used.Center, own.Center);
            }
            differences.Report(context);
        }
    }
}
