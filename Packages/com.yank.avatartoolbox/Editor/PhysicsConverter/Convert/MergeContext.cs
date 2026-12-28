using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>What an adapter can ask and tell while it plans several items together.</summary>
    public sealed class MergeContext
    {
        private readonly Planning _planning;
        private readonly Planning.Merge _merge;
        private readonly Dictionary<SourceItem, PlanContext> _contexts = new Dictionary<SourceItem, PlanContext>();

        internal MergeContext(Planning planning, Planning.Merge merge)
        {
            _planning = planning;
            _merge = merge;
            Items = merge.Drafts.ConvertAll(d => d.Source);
        }

        /// <summary>In the order the user picked them, otherwise in that of the hierarchy.</summary>
        public IReadOnlyList<SourceItem> Items { get; }
        /// <summary>The user wants them in one component. Otherwise only what swings the same in one may go together.</summary>
        public bool Picked => _merge.Picked;
        public ConvertOptions Options => _planning.Request.Options;

        /// <summary>For what is about one item, and for a component that is its alone.</summary>
        public PlanContext Of(SourceItem item)
        {
            if (!_contexts.TryGetValue(item, out var context)) _contexts.Add(item, context = new PlanContext(_planning, DraftOf(item), Phase.Components));
            return context;
        }

        /// <summary>Plans a part that only one item has to do with. False when the item can't be converted: then it has no part in the rest.</summary>
        public bool Try(SourceItem item, Action<PlanContext> plan)
        {
            var draft = DraftOf(item);
            Planning.Try(draft, () => plan(Of(item)));
            draft.Absorb();
            return !draft.Blocked;
        }

        /// <summary>For one component that these items go into. Everything about the component goes here, and is told to all of them.</summary>
        /// <param name="items">The one with the settings first.</param>
        public PlanContext Share(IReadOnlyList<SourceItem> items)
        {
            var first = DraftOf(items[0]);
            var component = new Draft(null, first.Item.Target, first.Session, first.Root, first.From);
            component.Item.Merges.AddRange(items);
            _merge.Components.Add(component);
            foreach (var item in items) DraftOf(item).Needs.Add(component);
            return new PlanContext(_planning, component, Phase.Components);
        }

        private Draft DraftOf(SourceItem item) => _merge.Drafts.Find(d => d.Source == item) ?? throw new ArgumentException("The item is not one of these.", nameof(item));

        /// <summary>The nearest object that all of these are on or under; null when there is none.</summary>
        public static Transform CommonOf(IEnumerable<Transform> objects)
        {
            Transform common = null;
            bool any = false;
            foreach (var t in objects)
            {
                if (!any) common = t;
                any = true;
                while (common && !t.IsChildOf(common)) common = common.parent;
            }
            return common;
        }

        /// <summary>The object for a component of all these: <see cref="CommonOf"/>, or the root of the first one's source when they are on different avatars.</summary>
        public static Transform PlaceFor(IEnumerable<Transform> objects, PlanContext context)
        {
            var common = CommonOf(objects);
            return common && (common.IsChildOf(context.Root.Root.transform) || context.CanWrite(common)) ? common : context.Root.Root.transform;
        }

        #region What to tell

        /// <summary>Says that they share the component, and with whom.</summary>
        public void Tell(IReadOnlyList<SourceItem> items, object place, PlanContext shared)
        {
            var merged = new Issue(IssueLevel.Note, "ypcMerged", "In one component on {0}. Others in it: {1}", place, items.Count - 1);
            merged.Objects.AddRange(items.Select(ShownOf).Where(o => o));
            shared.Report(merged);
            if (!Picked) return;
            shared.Report(new Issue(IssueLevel.Note, "ypcMergedSettings", "Uses the settings of {0}", NameOf(items[0])));
            foreach (var root in items.Select(i => i.Root).Distinct().Skip(1))
                shared.Report(new Issue(IssueLevel.Warning, "ypcMergeAvatars", "{0} and {1} are separate objects. The component only works while both are there", items[0].Root.Root, root.Root));

            var used = items.Select(i => ((ChainSet)i.Model).Colliders).ToList();
            var all = used.SelectMany(c => c).Distinct().ToList();
            if (!Options.ConvertColliders || used.TrueForAll(c => c.Distinct().Count() == all.Count)) return;
            var colliders = new Issue(IssueLevel.Approximate, "ypcMergeColliders", "Colliders: all {0} use {1}", items.Count, Names(all.Select(c => c.Bone.name).ToList())) { Feature = Feature.Colliders };
            colliders.Objects.AddRange(all.Select(c => c.Bone.gameObject).Distinct());
            shared.Report(colliders);
        }

        internal static UnityEngine.Object ShownOf(SourceItem item) => SourcePaths.ShownOf(item) is Component shown && shown ? shown.gameObject : null;
        internal static string NameOf(SourceItem item) => ShownOf(item) is GameObject shown ? shown.name : "?";

        /// <summary>A few of them are enough to know which are meant.</summary>
        internal static string Names(IReadOnlyList<string> names)
        {
            const int most = 4;
            var distinct = names.Distinct().ToList();
            return string.Join(", ", distinct.Take(most)) + (distinct.Count > most ? ", +" + (distinct.Count - most) : string.Empty);
        }

        #endregion
    }

    /// <summary>What the items of a component would have had on their own, where that is not what they get.</summary>
    public sealed class MergeDifferences
    {
        // As a share of the larger one. Less would hardly be seen in the numbers either.
        private const float kNoticed = 0.02f;

        private readonly List<(string field, string used, string own, SourceItem item)> _all = new List<(string field, string used, string own, SourceItem item)>();

        public static bool Differ(float a, float b, float share = kNoticed) => Mathf.Abs(a - b) > share * Mathf.Max(Mathf.Abs(a), Mathf.Abs(b)) + 1e-6f;

        /// <param name="field">Its name in the component, without the path.</param>
        public void Add(SourceItem item, string field, float used, float own)
        {
            if (Differ(used, own)) Add(item, field, Text(used), Text(own));
        }

        /// <summary>For a switch: the texts are keys of the language files.</summary>
        public void Add(SourceItem item, string field, bool used, bool own) => Add(item, field, used ? "ypcOn" : "ypcOff", own ? "ypcOn" : "ypcOff");

        public void Add(SourceItem item, string field, Vector3 used, Vector3 own) => Add(item, field, Text(used), Text(own));
        public void Add(SourceItem item, string field, Transform used, Transform own) => Add(item, field, used ? used.name : "None", own ? own.name : "None");

        /// <summary>Of a field with a curve the bone where it matters most.</summary>
        public void Add(SourceItem item, string field, IEnumerable<(float used, float own)> bones)
        {
            var worst = bones.Where(b => Differ(b.used, b.own)).OrderByDescending(b => Mathf.Abs(b.used - b.own)).Take(1).ToList();
            if (worst.Count > 0) Add(item, field, Text(worst[0].used), Text(worst[0].own));
        }

        private void Add(SourceItem item, string field, string used, string own)
        {
            if (used != own) _all.Add((field, used, own, item));
        }

        /// <summary>One line for all items that have the same in place of the same.</summary>
        public void Report(PlanContext context)
        {
            foreach (var same in _all.GroupBy(d => (d.field, d.used, d.own)))
            {
                var items = same.Select(d => d.item).Distinct().ToList();
                var issue = new Issue(IssueLevel.Approximate, "ypcMergeValue", "{0}: {1} instead of {2} on {3}", UnityEditor.ObjectNames.NicifyVariableName(same.Key.field), same.Key.used, same.Key.own,
                    MergeContext.Names(items.ConvertAll(MergeContext.NameOf)));
                issue.Objects.AddRange(items.Select(MergeContext.ShownOf).Where(o => o));
                context.Report(issue);
            }
        }

        private static string Text(float value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        private static string Text(Vector3 value) => "(" + Text(value.x) + ", " + Text(value.y) + ", " + Text(value.z) + ")";
    }
}
