using System.Collections.Generic;
using System.Linq;

namespace YanK.MaterialConverter
{
    /// <summary>One line of the finished report: what became of one field, and from which properties to which.</summary>
    internal sealed class ReportRow
    {
        public ReportKind kind;
        public Grade grade;                                        // only for Field
        public ModelField field;
        public int index = -1;
        public string member;
        public readonly List<string> sources = new List<string>(); // properties of the source
        public readonly List<string> targets = new List<string>(); // properties of the target. Both together are what an animation has to be renamed by
        public FieldConfidence confidence;                         // the least certain of what was read
        public bool isDefault;                                     // the source has nothing but its shader's defaults here
        public string code;                                        // of the entry that decided the grade
        public string[] args = System.Array.Empty<string>();

        /// <summary>Worth a line: not what went over exactly, nor the loss of something nobody set.</summary>
        public bool Matters => kind != ReportKind.Field || grade != Grade.Exact && !(grade == Grade.Dropped && isDefault);
    }

    /// <summary>The reader's and the writer's entries, put together by field, index and member.</summary>
    internal sealed class ConversionReport
    {
        public readonly List<ReportRow> rows = new List<ReportRow>();
        public bool guessed;                                       // the family of the source was guessed, so everything here is

        public bool HasLoss => rows.Any(r => r.kind == ReportKind.Field && r.grade == Grade.Dropped && r.Matters);

        /// <param name="native">Copied property by property: how the reader would have put it into the model no longer counts.</param>
        public static ConversionReport Merge(SourceInfo source, IEnumerable<ReportEntry> read, IEnumerable<ReportEntry> written, bool native)
        {
            var report = new ConversionReport { guessed = source.confidence < 1f };
            var readFields = new List<ReportEntry>();
            foreach (var e in read)
            {
                if (e.kind != ReportKind.Field) report.Add(e).sources.AddRange(Name(e));
                else if (!native) readFields.Add(e);
            }

            var byField = new Dictionary<(ModelField, int, string), ReportRow>();
            foreach (var e in readFields) Worse(report.Row(byField, e), e).sources.AddRange(Name(e));
            foreach (var row in report.rows)
            {
                var own = readFields.Where(e => e.field != ModelField.None && Covers(row, e)).ToList();
                if (own.Count == 0) continue;
                row.isDefault = own.All(e => e.isDefault);
                row.confidence = own.Max(e => e.confidence);
            }
            foreach (var e in written)
            {
                if (e.kind != ReportKind.Field) { report.Add(e).targets.AddRange(Name(e)); continue; }
                bool known = e.field != ModelField.None && byField.ContainsKey((e.field, e.index, e.member));
                var row = Worse(report.Row(byField, e), e);
                row.targets.AddRange(Name(e));
                if (known) continue;
                if (e.field == ModelField.None) { row.isDefault = e.isDefault; continue; }
                // The writer spoke of the whole block, or of a part the reader did not name: all that was read of it belongs here.
                var own = readFields.Where(r => r.field == e.field && r.index == e.index && (e.member == null || r.member == null)).ToList();
                if (row.sources.Count == 0) foreach (var r in own) row.sources.AddRange(Name(r));
                row.isDefault = own.Count > 0 ? own.All(r => r.isDefault) : e.isDefault;
                if (own.Count > 0) row.confidence = own.Max(r => r.confidence);
            }
            // A copy within the family keeps the stored values as they are, so it looks the same in Gamma too.
            if (source.gammaProject && !native)
                foreach (var row in report.rows)
                    if (row.kind == ReportKind.Field && row.grade == Grade.Exact) row.grade = Grade.Approx;
            return report;
        }

        static bool Covers(ReportRow row, ReportEntry e) => row.kind == ReportKind.Field && row.field == e.field && row.index == e.index && row.member == e.member;
        static IEnumerable<string> Name(ReportEntry e) { if (!string.IsNullOrEmpty(e.property)) yield return e.property; }

        ReportRow Add(ReportEntry e)
        {
            var row = new ReportRow { kind = e.kind, grade = e.grade, field = e.field, index = e.index, member = e.member, confidence = e.confidence, isDefault = e.isDefault, code = e.code, args = e.args };
            rows.Add(row);
            return row;
        }

        /// <summary>Entries of one field share a row; those without a field (native properties) each have their own.</summary>
        ReportRow Row(Dictionary<(ModelField, int, string), ReportRow> byField, ReportEntry e)
        {
            if (e.field == ModelField.None) return Add(e);
            var key = (e.field, e.index, e.member);
            if (!byField.TryGetValue(key, out var row)) byField[key] = row = Add(e);
            return row;
        }

        static ReportRow Worse(ReportRow row, ReportEntry e)
        {
            if (Rank(e.grade) > Rank(row.grade) || row.code == null && Rank(e.grade) == Rank(row.grade)) { row.grade = e.grade; row.code = e.code; row.args = e.args; }
            return row;
        }

        /// <summary>A field that was both baked and approximated is an approximation.</summary>
        static int Rank(Grade grade) => grade == Grade.Exact ? 0 : grade == Grade.Baked ? 1 : grade == Grade.Approx ? 2 : 3;
    }
}
