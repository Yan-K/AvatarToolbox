using System;
using System.Collections.Generic;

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

        public int Count(ItemResult result) => throw new NotImplementedException();
        /// <param name="localize">From a key and its English text to the text to show.</param>
        public string ToText(Func<string, string, string> localize) => throw new NotImplementedException();
    }
}
