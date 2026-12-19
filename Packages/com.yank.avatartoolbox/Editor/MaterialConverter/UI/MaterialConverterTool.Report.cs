using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static YanK.MaterialConverter.Texts;

namespace YanK.MaterialConverter
{
    /// <summary>One line the user gets to read about a conversion.</summary>
    internal sealed class ReportLine
    {
        public string Icon, Look, Text, Kind, Tip;                 // Look = the class of the icon's colour; Kind = the word at the end of the line, or null

        /// <summary>The lines of a report that are not "as it was": what failed, what is lost, what is approximated, new textures, and what to keep in mind. Null and null = nothing.</summary>
        public static List<ReportLine> Of(ConversionReport report, Exception error)
        {
            var lines = new List<ReportLine>();
            if (error != null) lines.Add(new ReportLine { Icon = "warning", Look = "ymc-broken", Text = error.Message, Tip = error.Message });
            if (report == null) return lines;
            // A block is read member by member; nobody wants to read "Rim Light" five times.
            var fields = report.rows.Where(r => r.Matters && r.kind == ReportKind.Field).GroupBy(r => r.field == ModelField.None ? (object)r : (r.field, r.index));
            lines.AddRange(fields.Select(g => (rows: g.OrderByDescending(r => Rank(r.grade)).ToList(), worst: g.Max(r => Rank(r.grade)))).OrderByDescending(g => g.worst).Select(g => Field(g.rows)));
            lines.AddRange(report.rows.Where(r => r.kind != ReportKind.Field).Select(Note));
            return lines;
        }

        static int Rank(Grade grade) => grade == Grade.Dropped ? 3 : grade == Grade.Approx ? 2 : 1;

        static ReportLine Field(List<ReportRow> rows)
        {
            var first = rows[0];
            bool reused = rows.All(r => r.grade != Grade.Baked || r.code == "textureReused");
            return new ReportLine
            {
                Icon = first.grade == Grade.Dropped ? "minus" : first.grade == Grade.Approx ? "about" : "texture",
                Look = first.grade == Grade.Dropped ? "ymc-lossy" : "yk-dim",
                Text = Name(first),
                Kind = T(first.grade == Grade.Dropped ? "ymcLost" : first.grade == Grade.Approx ? "ymcApproximate" : reused ? "ymcReused" : "ymcNewTexture"),
                Tip = string.Join("\n", rows.Select(Why).Where(s => s.Length > 0).Distinct())
            };
        }

        static ReportLine Note(ReportRow row) => new ReportLine { Icon = "info", Look = "yk-dim", Text = Sentence(row), Tip = Why(row) };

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
            if (row.code == "bakeOff") return T("ymcBecauseOff", Kinds(row.args));
            string text = OfCode("ymcCode_", row.code);
            try { return string.Format(text, row.code == "textureMissing" ? new object[] { row.sources.Concat(row.targets).FirstOrDefault() ?? row.args.FirstOrDefault() } : row.args); }
            catch (FormatException) { return text; }
        }

        /// <summary>The switch that was off: the one for all textures, or the one of this kind.</summary>
        static string Kinds(string[] args)
        {
            if (args.Length == 0 || !new ConverterSettings().CreateTextures.Value || !Enum.TryParse(args[0], out BakeKinds kind)) return T("ymcCreateTextures");
            return T(kind == BakeKinds.MainColor ? "ymcBakeColor" : kind == BakeKinds.Normal ? "ymcBakeNormal" : kind == BakeKinds.Shadow ? "ymcBakeShadow" : kind == BakeKinds.Emission ? "ymcBakeEmission" : kind == BakeKinds.MatCap ? "ymcBakeMatCap" : "ymcBakeMasks");
        }
    }

    /// <summary>A report line on screen: in the details, or as a row of the list.</summary>
    internal sealed class ReportView : VisualElement
    {
        readonly Mark _icon = new Mark(12f);
        readonly Label _text = YanKUI.Text(null, "yk-name"), _kind = YanKUI.Text(null, "ymc-kind");

        public ReportView()
        {
            AddToClassList("ymc-report__line");
            Add(_icon); Add(_text); Add(_kind);
        }

        public ReportView(ReportLine line) : this() { Show(line); }

        public void Show(ReportLine line)
        {
            _icon.Set(line.Icon);
            foreach (string look in new[] { "ymc-broken", "ymc-lossy", "yk-dim" }) _icon.EnableInClassList(look, line.Look == look);
            _text.text = line.Text;
            _kind.text = line.Kind;
            YanKUI.Show(_kind, line.Kind != null);
            tooltip = line.Tip;
        }
    }

    internal sealed partial class MaterialConverterTool
    {
        [NonSerialized] VisualElement _detail, _detailBody;

        /// <summary>The place beside the list. Filled by <see cref="RefreshDetail"/> for the shown material.</summary>
        VisualElement BuildDetail()
        {
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.AddToClassList("ymc-detail");
            scroll.Add(_detailBody = YanKUI.Box("ymc-detail__body"));
            return scroll;
        }

        void RefreshDetail()
        {
            if (!IsShown) return;
            bool any = _wide && _shown != null && Entries.Count > 0;
            YanKUI.Show(_detail, any);
            _detailBody.Clear();
            if (any) FillDetail(_detailBody, _shown);
            RefreshPreview();
        }

        /// <summary>From the top: the name with the preview's buttons, the preview, the report, the button.</summary>
        void FillDetail(VisualElement into, Entry entry)
        {
            var title = YanKUI.Title(entry.Found.Name);
            title.tooltip = RowTip(entry);
            if (NewPreviewButtons() is PreviewButtons buttons) { buttons.Show(ShowsPreview); title.Add(buttons); }
            into.Add(title);
            AddPictures(into, entry);
            var report = YanKUI.Box("ymc-report");
            foreach (var line in entry.Lines) report.Add(new ReportView(line));
            if (entry.Lines.Count == 0 && entry.Report != null) report.Add(new ReportView(Exact()));
            into.Add(report);
            var convert = YanKUI.Button(null, T("ymcConvertThis"), () => ConvertThis(entry));
            convert.SetEnabled(CanConvertThis(entry));
            convert.tooltip = WhyNot;
            into.Add(YanKUI.Box("ymc-end", YanKUI.Space(), convert));
        }
    }
}
