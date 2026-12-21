using System;
using System.Collections.Generic;
using System.Linq;

namespace YanK.PhysicsConverter
{
    public enum ListMark { None, Note, Approximate, Lost, Warning, Error, Done, Skipped, Added, File, Animation }

    /// <summary>A <see cref="Group"/> stands for a source and is above its items; its <see cref="ListLine.Thing"/> is the source's root.</summary>
    public enum LineKind { Item, Title, Text, Group }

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
        /// <summary>It belongs to the item above it.</summary>
        public bool IsInside;
        /// <summary>What the line is about, to be selected.</summary>
        public List<UnityEngine.Object> Objects = new List<UnityEngine.Object>();
        [NonSerialized] public SourceItem Item;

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
