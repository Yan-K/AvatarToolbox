using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Skipped: planning already found that it can't be done.</summary>
    public enum ItemResult { Converted, Failed, Skipped }

    public sealed class ReportItem
    {
        public SourceItem Source;
        public SystemId Target;
        public ItemResult Result;
        /// <summary>From planning and from carrying it out.</summary>
        public readonly List<Issue> Issues = new List<Issue>();
        /// <summary>New objects and components; in a file those loaded after saving.</summary>
        public readonly List<UnityEngine.Object> Created = new List<UnityEngine.Object>();
        public readonly List<AnimationHit> Animations = new List<AnimationHit>();
    }

    public sealed class Report
    {
        public DateTime Time;
        public ConversionRequest Request;
        public readonly List<ReportItem> Items = new List<ReportItem>();
        public readonly List<Issue> Issues = new List<Issue>();
        /// <summary>Files that were made. Undo does not delete them.</summary>
        public readonly List<string> NewAssets = new List<string>();

        public int Count(ItemResult result) => Items.Count(i => i.Result == result);

        /// <param name="localize">From a key and its English text to the text to show.</param>
        public string ToText(Func<string, string, string> localize)
        {
            var text = new StringBuilder();
            void Line(int depth, string line) => text.Append(' ', depth * 2).Append(line).Append('\n');
            void Total(ItemResult result, string key, string fallback)
            {
                int count = Count(result);
                if (count > 0) Line(0, string.Format(localize(key, fallback), count));
            }

            Line(0, localize("ypcReport", "Conversion Report") + "  " + Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            Total(ItemResult.Converted, "ypcReportConverted", "Converted: {0}");
            Total(ItemResult.Failed, "ypcReportFailed", "Failed: {0}");
            Total(ItemResult.Skipped, "ypcReportSkipped", "Not converted: {0}");
            foreach (var issue in Issues) Line(0, IssueText.Of(issue, localize));

            if (NewAssets.Count > 0)
            {
                text.Append('\n');
                Line(0, localize("ypcReportFiles", "New files. Undo does not delete them"));
                foreach (string path in NewAssets) Line(1, path);
            }

            foreach (var item in Items)
            {
                text.Append('\n');
                Line(0, PathOf(item.Source) + ": " + IssueText.Name(item.Source.System) + " > " + IssueText.Name(item.Target));
                foreach (var level in IssueText.Levels)
                {
                    var issues = item.Issues.FindAll(i => i.Level == level);
                    if (issues.Count == 0) continue;
                    Line(1, IssueText.Title(level, localize));
                    foreach (var issue in issues) Line(2, IssueText.Of(issue, localize));
                }
                if (item.Created.Exists(o => o))
                {
                    Line(1, localize("ypcReportCreated", "Added"));
                    foreach (var made in item.Created)
                        if (made) Line(2, made is Component ? made.name + ": " + ObjectNames.NicifyVariableName(made.GetType().Name) : made.name);
                }
                if (item.Animations.Count == 0) continue;
                Line(1, localize("ypcAnimations", "Animations that stop working"));
                foreach (var hit in item.Animations)
                    Line(2, (hit.Clip ? hit.Clip.name : "?") + ", " + (hit.Path.Length > 0 ? hit.Path : "/") + ", " + hit.Type.Name + "." + hit.Property + ": " + IssueText.Of(hit, localize));
            }
            return text.ToString();
        }

        // By the object, because the component may be gone.
        private static string PathOf(SourceItem item)
        {
            var on = item.Model != null && item.Model.Host ? item.Model.Host.transform : item.Component ? item.Component.transform : null;
            if (!on) return "?";
            var top = item.Root != null && item.Root.Root ? item.Root.Root.transform : null;
            string path = on.name;
            for (; on != top && on.parent; on = on.parent) path = on.parent.name + "/" + path;
            return path;
        }
    }

    /// <summary>Puts issues into words. <c>localize</c> goes from a key and its English text to the text to show.</summary>
    public static class IssueText
    {
        /// <summary>In the order to list them, the worst first.</summary>
        public static readonly IReadOnlyList<IssueLevel> Levels = new[] { IssueLevel.Error, IssueLevel.Warning, IssueLevel.Lost, IssueLevel.Approximate, IssueLevel.Note };

        public static string Title(IssueLevel level, Func<string, string, string> localize)
        {
            switch (level)
            {
                case IssueLevel.Note: return localize("ypcLevelNote", "Changes");
                case IssueLevel.Approximate: return localize("ypcLevelApproximate", "Approximate");
                case IssueLevel.Lost: return localize("ypcLevelLost", "Lost");
                case IssueLevel.Warning: return localize("ypcLevelWarning", "Warnings");
                default: return localize("ypcLevelError", "Cannot Convert");
            }
        }

        public static string Of(Issue issue, Func<string, string, string> localize)
        {
            string text = localize(issue.Key, issue.Fallback);
            return issue.Args.Length == 0 ? text : string.Format(text, Array.ConvertAll(issue.Args, a => (object)Argument(a, localize)));
        }

        /// <summary>Why a curve does not work any more.</summary>
        public static string Of(AnimationHit hit, Func<string, string, string> localize)
        {
            switch (hit.Reason)
            {
                case BindingReason.ReEnablesOriginal: return localize("ypcReasonReEnables", "Turns the original component back on");
                case BindingReason.HostNoLongerMatters: return string.Format(localize("ypcReasonHost", "Turning this object off no longer stops {0}"), hit.MovedTo);
                default: return localize("ypcReasonReplaced", "The component is replaced");
            }
        }

        /// <summary>The name of the product, which is not translated.</summary>
        public static string Name(SystemId system) => Registry.Of(system)?.DisplayName ?? ObjectNames.NicifyVariableName(system.ToString());

        private static string Argument(object argument, Func<string, string, string> localize)
        {
            switch (argument)
            {
                case null: return "None";
                case SystemId system: return Name(system);
                case Feature feature: return localize("ypcFeature" + feature, ObjectNames.NicifyVariableName(feature.ToString()).ToLowerInvariant());
                case ConstraintKind kind: return ObjectNames.NicifyVariableName(kind + "Constraint");
                case UnityEngine.Object o: return o ? o.name : "?";
                case string key when key.StartsWith("ypc", StringComparison.Ordinal): return localize(key, key);
                case float number: return number.ToString("0.###", CultureInfo.InvariantCulture);
                default: return Convert.ToString(argument, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>One that can be added to without changing this one.</summary>
        internal static Issue Copy(this Issue issue)
        {
            var copy = new Issue(issue.Level, issue.Key, issue.Fallback, issue.Args) { Feature = issue.Feature };
            copy.Fields.AddRange(issue.Fields);
            copy.Objects.AddRange(issue.Objects);
            return copy;
        }
    }
}
