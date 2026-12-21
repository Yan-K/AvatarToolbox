using System;
using System.Collections.Generic;
using System.Linq;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>One note under a converted row: what it is about on the left, Lost, Approximate or Animated on the right.</summary>
    internal sealed class ReportLine
    {
        public string Text, Kind, Tip;                             // Kind = the word at the right, or null for a sentence

        /// <summary>Why it failed, what is lost, what is approximated, and what to keep in mind. New textures are no note. Null and null = nothing.</summary>
        public static List<ReportLine> Of(ConversionReport report, Exception error)
        {
            var lines = new List<ReportLine>();
            if (error != null) lines.Add(new ReportLine { Text = error.Message, Tip = error.Message });
            if (report == null) return lines;
            // A block is read member by member; nobody wants to read "Rim Light" five times.
            var fields = report.rows.Where(r => r.Matters && r.kind == ReportKind.Field && (r.grade == Grade.Dropped || r.grade == Grade.Approx))
                .GroupBy(r => r.field == ModelField.None ? (object)r : (r.field, r.index));
            lines.AddRange(fields.Select(g => g.OrderByDescending(r => Rank(r.grade)).ToList()).OrderByDescending(g => Rank(g[0].grade)).Select(Field));
            lines.AddRange(report.rows.Where(r => r.kind != ReportKind.Field).Select(Note));
            return lines;
        }

        static int Rank(Grade grade) => grade == Grade.Dropped ? 2 : 1;

        static ReportLine Field(List<ReportRow> rows) => new ReportLine
        {
            Text = Name(rows[0]),
            Kind = T(rows[0].grade == Grade.Dropped ? "ymcLost" : "ymcApproximate"),
            Tip = string.Join("\n", rows.Select(Why).Where(s => s.Length > 0).Distinct())
        };

        static ReportLine Note(ReportRow row) => new ReportLine { Text = Sentence(row), Kind = AnimationScan.IsCode(row.code) ? T("ymcAnimated") : null, Tip = Why(row) };

        static string Name(ReportRow row)
        {
            if (row.field != ModelField.None) return OfCode("ymcField_", row.field.ToString()) + (row.index > 0 ? " " + (row.index + 1) : string.Empty);
            // A feature the model has no place for, or a property that was copied as it is.
            if (row.code == "unsupported" && row.args.Length > 0) return OfCode("ymcFeature_", row.args[0]);
            return row.sources.Concat(row.targets).FirstOrDefault() ?? Sentence(row);
        }

        static string Why(ReportRow row)
        {
            string from = string.Join(", ", row.sources.Distinct()), to = string.Join(", ", row.targets.Distinct());
            string properties = from.Length > 0 && to.Length > 0 && from != to ? from + " → " + to : from.Length > 0 ? from : to;
            return string.Join("\n", new[] { row.code == null ? null : Sentence(row), AnimationScan.IsCode(row.code) ? row.args[1] : properties }.Where(s => !string.IsNullOrEmpty(s)));
        }

        static string Sentence(ReportRow row)
        {
            if (row.code == null) return Name(row);
            // There is one switch for all new textures.
            if (row.code == "bakeOff") return T("ymcBecauseOff", T("ymcCreateTextures"));
            string text = OfCode("ymcCode_", row.code);
            try { return string.Format(text, row.code == "textureMissing" ? new object[] { row.sources.Concat(row.targets).FirstOrDefault() ?? row.args.FirstOrDefault() } : row.args); }
            catch (FormatException) { return text; }
        }
    }

    internal sealed partial class MaterialConverterTool
    {
        /// <summary>Everything there is to say about a row, in the language of now.</summary>
        static List<ReportLine> LinesOf(Entry entry) => ReportLine.Of(entry.Report, entry.Error);
    }
}
