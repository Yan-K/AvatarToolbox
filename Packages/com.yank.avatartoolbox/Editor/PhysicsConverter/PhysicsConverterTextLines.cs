using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public enum ListMark { None, Note, Approximate, Lost, Warning, Error, Done, Skipped, Added, File, Animation }

    /// <summary>
    /// A <see cref="Group"/> stands for a source and is above its items; its <see cref="ListLine.Thing"/> is the source's root.
    /// <see cref="Merged"/> is above items that go into one component.
    /// </summary>
    public enum LineKind { Item, Title, Text, Group, Merged }

    /// <summary>One entry of the window's lists or of the report. Serializable, so that a report survives a script reload.</summary>
    [Serializable]
    public sealed class ListLine
    {
        public LineKind Kind;
        public ListMark Mark;
        public string Text;
        /// <summary>The name of <see cref="Thing"/>, for when it is gone.</summary>
        public string Name;
        /// <summary>Shown in front of the text.</summary>
        public UnityEngine.Object Thing;
        /// <summary>Of an item of the report, the objects above it, as in the window's list.</summary>
        public string Path;
        /// <summary>It belongs to the item above it.</summary>
        public bool IsInside;
        /// <summary>It is one of the items below a <see cref="LineKind.Merged"/>, or belongs to one.</summary>
        public bool IsMember;
        /// <summary>What the line is about, to be selected.</summary>
        public List<UnityEngine.Object> Objects = new List<UnityEngine.Object>();
        [NonSerialized] public SourceItem Item;
        /// <summary>Of a <see cref="LineKind.Merged"/>, in the order they were picked.</summary>
        [NonSerialized] public IReadOnlyList<SourceItem> Members;

        public static ListLine Title(ListMark mark, string text) => new ListLine { Kind = LineKind.Title, Mark = mark, Text = text };

        public static ListLine Group(UnityEngine.GameObject root) => new ListLine { Kind = LineKind.Group, Thing = root, Name = PhysicsConverterText.NameOf(root) };

        public static ListLine Of(string text, IEnumerable<UnityEngine.Object> objects = null, ListMark mark = ListMark.None)
        {
            var line = new ListLine { Kind = LineKind.Text, Mark = mark, Text = text };
            if (objects != null) line.Objects.AddRange(objects.Where(o => o));
            return line;
        }

        public static ListLine Of(UnityEngine.Object thing, string text) =>
            new ListLine { Kind = LineKind.Text, Thing = thing, Name = PhysicsConverterText.NameOf(thing), Text = text };

        public static IEnumerable<ListLine> Inside(IEnumerable<ListLine> lines)
        {
            foreach (var line in lines)
            {
                line.IsInside = true;
                yield return line;
            }
        }
    }

    /// <summary>The issues of one item or of several that say the same once, and their texts.</summary>
    public sealed class IssueLines
    {
        private readonly List<(IssueLevel level, ListLine line)> _lines = new List<(IssueLevel, ListLine)>();

        /// <param name="markEach">Marks every line, for a list without titles.</param>
        public IssueLines(IEnumerable<Issue> issues, bool markEach = false)
        {
            foreach (var issue in issues)
            {
                string text = PhysicsConverterText.Of(issue);
                var same = _lines.Find(l => l.level == issue.Level && l.line.Text == text).line;
                if (same == null) _lines.Add((issue.Level, same = ListLine.Of(text, null, markEach ? MarkOf(issue.Level) : ListMark.None)));
                foreach (var o in issue.Objects)
                    if (o && !same.Objects.Contains(o)) same.Objects.Add(o);
            }
        }

        public int Count(IssueLevel level) => _lines.Count(l => l.level == level);
        public IEnumerable<ListLine> Of(IssueLevel level) => _lines.Where(l => l.level == level).Select(l => l.line);
        public IEnumerable<ListLine> All => IssueText.Levels.SelectMany(Of);

        /// <summary>Every level under its name.</summary>
        public IEnumerable<ListLine> Titled()
        {
            foreach (var level in IssueText.Levels)
            {
                if (Count(level) == 0) continue;
                yield return ListLine.Title(MarkOf(level), PhysicsConverterText.NameOf(level));
                foreach (var line in Of(level)) yield return line;
            }
        }

        public static ListMark MarkOf(IssueLevel level)
        {
            switch (level)
            {
                case IssueLevel.Approximate: return ListMark.Approximate;
                case IssueLevel.Lost: return ListMark.Lost;
                case IssueLevel.Warning: return ListMark.Warning;
                case IssueLevel.Error: return ListMark.Error;
                default: return ListMark.Note;
            }
        }
    }

    /// <summary>Where the object of an item is, to tell items of the same name apart.</summary>
    public static class SourcePaths
    {
        /// <summary>An element of a component that has several stands for a chain of its own, and is known by its first bone.</summary>
        public static UnityEngine.Object ShownOf(SourceItem item)
        {
            if (item.Element >= 0 && item.Model is ChainSet chains && chains.Chains.Count > 0 && chains.Chains[0].Root) return chains.Chains[0].Root;
            return item.Component;
        }

        /// <summary>The objects between the source's root and the item's object, without either.</summary>
        public static string ParentOf(SourceItem item) => ParentOf(ShownOf(item) is Component shown && shown ? shown.transform : null, item.Root);

        public static string ParentOf(Transform shown, SourceRoot root)
        {
            var top = root != null && root.Root ? root.Root.transform : null;
            if (!top || !shown || shown == top || !shown.IsChildOf(top)) return string.Empty;
            var parent = shown.parent;
            return parent == top ? string.Empty : Of(parent, top);
        }

        /// <summary>From the source's root down to the item's object.</summary>
        public static string FullOf(SourceItem item)
        {
            if (!(ShownOf(item) is Component shown) || !shown) return null;
            var top = item.Root?.Root ? item.Root.Root.transform : null;
            return top && shown.transform.IsChildOf(top) ? Of(shown.transform, top.parent) : shown.name;
        }

        /// <summary>Where a source is, to tell it from others of the same name: its file, or the objects above it.</summary>
        public static string WhereIs(SourceRoot root)
        {
            if (root == null || !root.Root) return string.Empty;
            if (root.Kind == SourceKind.PrefabAsset) return root.AssetPath;
            var parent = root.Root.transform.parent;
            return parent ? Of(parent, null) : string.Empty;
        }

        /// <summary>The names from below <paramref name="above"/> down to <paramref name="t"/>; from the top when it is null.</summary>
        public static string Of(Transform t, Transform above)
        {
            var names = new List<string>();
            for (; t && t != above; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }
    }

    /// <summary>The animated properties that stop working: the clips under each reason.</summary>
    public static class AnimationLines
    {
        public static IEnumerable<ListLine> Titled(IEnumerable<AnimationHit> hits)
        {
            var reasons = hits.GroupBy(PhysicsConverterText.Of).ToList();
            if (reasons.Count == 0) yield break;
            yield return ListLine.Title(ListMark.Animation, PhysicsConverterText.L("ypcAnimations", "Animations that stop working"));
            foreach (var reason in reasons)
            {
                yield return ListLine.Of(reason.Key);
                foreach (var clip in reason.GroupBy(h => h.Clip))
                    foreach (string property in clip.Select(PropertyOf).Distinct())
                        yield return ListLine.Of(clip.Key, property);
            }
        }

        private static string PropertyOf(AnimationHit hit) => string.IsNullOrEmpty(hit.Path) ? hit.Property : hit.Path + " : " + hit.Property;
    }
}
