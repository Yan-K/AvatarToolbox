using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PhysicsConverter
{
    /// <summary>What the last conversion did, to be read, copied or saved.</summary>
    public sealed class PhysicsConverterReportWindow : EditorWindow
    {
        private sealed class ItemView : VisualElement
        {
            public readonly MarkView Mark = new MarkView();
            public readonly YanKObject Thing = new YanKObject();
            public readonly Label Name = YanKUI.Text(null, "yk-name"), Path = YanKUI.Text(null, "ypc-item__path"), Systems = YanKUI.Text(null, "ypc-item__system");
        }

        // A report can't outlive a script reload, so what is shown of it is kept instead, in the language it was in.
        [SerializeField] private List<ListLine> _lines = new List<ListLine>();
        [SerializeField] private string _counts, _text;
        [NonSerialized] private Report _report;

        public static void Show(Report report)
        {
            var window = GetWindow<PhysicsConverterReportWindow>();
            window._report = report;
            window.Build();
        }

        private void OnEnable()
        {
            minSize = new Vector2(360f, 240f);
            YanKLocalization.LanguageChanged += Build;
            AssemblyReloadEvents.beforeAssemblyReload += KeepText;
        }

        private void OnDisable()
        {
            YanKLocalization.LanguageChanged -= Build;
            AssemblyReloadEvents.beforeAssemblyReload -= KeepText;
        }

        private void CreateGUI() => Build();

        private static string L(string key, string english) => YanKLocalization.L(key, english);

        // ── The content ──

        private string Text => _report != null ? _report.ToText(YanKLocalization.L) : _text ?? string.Empty;

        private void KeepText() => _text = Text;

        private static string CountsOf(Report report)
        {
            int Of(ItemResult result) => report.Items.Count(i => i.Result == result);
            var counts = new List<string> { PhysicsConverterText.Format("ypcReportConverted", "Converted: {0}", Of(ItemResult.Converted)) };
            if (Of(ItemResult.Failed) > 0) counts.Add(PhysicsConverterText.Format("ypcReportFailed", "Failed: {0}", Of(ItemResult.Failed)));
            if (Of(ItemResult.Skipped) > 0) counts.Add(PhysicsConverterText.Format("ypcReportSkipped", "Not converted: {0}", Of(ItemResult.Skipped)));
            return string.Join("    ", counts);
        }

        private static List<ListLine> LinesOf(Report report)
        {
            var lines = new List<ListLine>(new IssueLines(report.Issues, true).All);
            if (report.NewAssets.Count > 0)
            {
                lines.Add(ListLine.Title(ListMark.File, L("ypcReportFiles", "New files. Undo does not delete them")));
                foreach (string path in report.NewAssets) lines.Add(ListLine.Of(path, new[] { AssetDatabase.LoadMainAssetAtPath(path) }));
            }
            // What went wrong comes first, the rest is in the order of the hierarchy.
            foreach (var item in report.Items.OrderBy(i => i.Result == ItemResult.Failed ? 0 : i.Result == ItemResult.Skipped ? 1 : 2))
            {
                lines.Add(LineOf(item));
                lines.AddRange(ListLine.Inside(DetailsOf(item)));
            }
            return lines;
        }

        private static ListLine LineOf(ReportItem item)
        {
            // The component may be gone by now, the object it was on is not.
            UnityEngine.Object source = item.Source.Component;
            if (!source && item.Source.Model != null) source = item.Source.Model.Host;
            var shown = item.Source.Component ? SourcePaths.ShownOf(item.Source) : source;
            return new ListLine
            {
                Kind = LineKind.Item,
                Mark = item.Result == ItemResult.Converted ? ListMark.Done : item.Result == ItemResult.Failed ? ListMark.Error : ListMark.Skipped,
                Thing = source,
                Name = PhysicsConverterText.NameOf(source),
                Path = SourcePaths.ParentOf(shown is Component c && c ? c.transform : shown is GameObject o && o ? o.transform : null, item.Source.Root),
                Text = IssueText.Name(item.Source.System) + " → " + IssueText.Name(item.Target),
            };
        }

        private static IEnumerable<ListLine> DetailsOf(ReportItem item)
        {
            // The new objects themselves are listed after it.
            foreach (var line in new IssueLines(item.Issues.Where(i => i.Key != "ypcAddsObject" && i.Key != "ypcAddsAsset")).Titled()) yield return line;

            var created = item.Created.Where(o => o).ToList();
            if (created.Count > 0) yield return ListLine.Title(ListMark.Added, L("ypcReportCreated", "Added"));
            foreach (var o in created) yield return ListLine.Of(o, o is Component component ? PhysicsConverterText.NameOf(component.GetType()) : string.Empty);

            foreach (var line in AnimationLines.Titled(item.Animations)) yield return line;
        }

        // ── The window ──

        private void Build()
        {
            titleContent = new GUIContent(L("ypcReport", "Conversion Report"));
            if (_report != null)
            {
                _lines = LinesOf(_report);
                _counts = CountsOf(_report);
            }

            var frame = new VisualElement();
            YanKUI.Style(frame);
            YanKUI.AddSheet(frame, PhysicsConverterWindow.StyleSheetGuid);
            var list = new LineList(MakeItem, ShowItem);
            var head = YanKUI.Head(YanKUI.Line(YanKUI.Text(_counts, "yk-name")));
            head.AddToClassList("ypc-report__head");
            frame.Add(head);
            frame.Add(YanKUI.Box("yk-pages", list));
            frame.Add(YanKUI.Foot(
                YanKUI.Button(null, L("ypcReportSave", "Save…"), Save),
                YanKUI.Space(),
                YanKUI.Button("copy", L("ypcReportCopy", "Copy Text"), () => EditorGUIUtility.systemCopyBuffer = Text)));

            rootVisualElement.Clear();
            rootVisualElement.Add(frame);
            list.Set(_lines);
        }

        private static VisualElement MakeItem()
        {
            var view = new ItemView();
            view.AddToClassList("ypc-item");
            foreach (var part in new VisualElement[] { view.Mark, view.Thing, view.Name, view.Path, view.Systems }) view.Add(part);
            return view;
        }

        private static void ShowItem(VisualElement element, ListLine line)
        {
            var view = (ItemView)element;
            view.Mark.Mark = line.Mark;
            view.Thing.Set(line.Thing);
            YanKUI.Show(view.Thing, line.Thing);
            YanKUI.Show(view.Name, !line.Thing);
            view.Name.text = line.Name;
            view.Path.text = view.Path.tooltip = line.Path ?? string.Empty;
            view.Systems.text = view.Systems.tooltip = line.Text;
        }

        private void Save()
        {
            string title = L("ypcReport", "Conversion Report");
            string path = EditorUtility.SaveFilePanel(title, string.Empty, "Physics Converter Report", "txt");
            if (string.IsNullOrEmpty(path)) return;
            try { File.WriteAllText(path, Text); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { EditorUtility.DisplayDialog(title, e.Message, "OK"); }
        }
    }
}
