using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YanK.PhysicsConverter
{
    public sealed partial class PhysicsConverterWindow
    {
        /// <summary>The marks of a row, in their order. What is only to be known has none, and what can't be converted says why.</summary>
        private static readonly IssueLevel[] s_marks = { IssueLevel.Warning, IssueLevel.Lost, IssueLevel.Approximate };
        /// <summary>What most rows of a page lose or get only near is said once at the target, and the rows count only the rest.</summary>
        private static readonly IssueLevel[] s_shared = { IssueLevel.Lost, IssueLevel.Approximate };

        /// <summary>
        /// Below the first the rows have no system and the marks no numbers; from the second on the system and the marks are
        /// columns of one width. Of the list, which is narrower than the window when the targets stand beside it.
        /// </summary>
        private const float kNarrowRows = 400f, kWideRows = 520f;
        /// <summary>Below the list, the targets and notices are at most this tall, and scroll.</summary>
        private const float kBelow = 196f, kTargetRow = 24f;

        /// <summary>A notice beside the target in a few words, with the same arguments. The others are short enough as they are.</summary>
        private static readonly Dictionary<string, (string key, string english)> s_shortTexts = new Dictionary<string, (string, string)>
        {
            ["ypcNotInstalled"] = ("ypcNotInstalledShort", "Not Installed"),
            ["ypcNoUpdater"] = ("ypcNoUpdaterShort", "No {0} updater in the scene"),
            ["ypcStepRate"] = ("ypcStepRateShort", "Made for {0} steps/s, project {1}"),
            ["ypcNotOnVrchat"] = ("ypcNotOnVrchatShort", "Removed by VRChat"),
            ["ypcNotOnBasis"] = ("ypcNotOnBasisShort", "Removed by Basis"),
            ["ypcBasisLimit"] = ("ypcBasisLimitShort", "Basis keeps {1} of {0} chains"),
            ["ypcLimitVersion"] = ("ypcLimitVersionShort", "Angle limits need UniVRM 0.131.4"),
            ["ypcUnknownVersion"] = ("ypcUnknownVersionShort", "{0}: unknown version, some settings skipped"),
        };

        /// <summary>What there is to say about one item.</summary>
        private sealed class Details
        {
            public IssueLines Issues;
            /// <summary>The texts of these that are about a component it shares with others. Each row of the group counts them, however many rows that are.</summary>
            public readonly HashSet<string> Merged = new HashSet<string>();
            public IReadOnlyList<AnimationHit> Animations = Array.Empty<AnimationHit>();
            /// <summary>What it becomes; null when that is not known or it can't be converted.</summary>
            public string Target;
            /// <summary>Why it can't be converted; null when it can.</summary>
            public string Reason;
            /// <summary>It is of the target system already. That is nothing wrong, so the row looks like the others.</summary>
            public bool IsDone;
            public bool IsEmpty => !Issues.All.Any() && Animations.Count == 0;
        }

        /// <summary>The inside of a row with an item, with a source above its items, or with what is above items that go into one component.</summary>
        private sealed class ItemView : VisualElement
        {
            public SourceItem Item;
            /// <summary>On the row of a source, its root; null on the row of an item.</summary>
            public GameObject Group;
            public Toggle Check;
            /// <summary>On the row above items that go into one component, those items; otherwise null.</summary>
            public IReadOnlyList<SourceItem> Members;
            public readonly Label Merged = YanKUI.Text(null, "ypc-item__merged"), Together = YanKUI.Text(null, "ypc-item__together");
            public Button Split;
            public readonly YanKObject Thing = new YanKObject();
            public readonly Label Path = YanKUI.Text(null, "ypc-item__path"), System = YanKUI.Text(null, "ypc-item__system"), Target = YanKUI.Text(null, "ypc-item__target"),
                Reason = YanKUI.Text(null, "ypc-item__reason"), Count = YanKUI.Text(null, "ypc-item__count");
            public Button Opener, Select;
            public readonly MarkView[] Marks = new MarkView[s_marks.Length];
            public readonly Label[] Counts = new Label[s_marks.Length];
            public readonly MarkView Animations = new MarkView(ListMark.Animation);
        }

        /// <summary>A system to convert to. One that can't be picked says why in its note.</summary>
        private readonly struct TargetOption
        {
            public readonly string Name, Note;
            public readonly SystemId Id;
            public readonly bool CanPick;
            /// <summary>The note is a sentence, which goes below the name.</summary>
            public readonly bool IsLong;

            public TargetOption(string name, SystemId id, bool canPick, string note, bool isLong = false)
            {
                Name = name;
                Id = id;
                CanPick = canPick;
                Note = note;
                IsLong = isLong;
            }
        }

        /// <summary>The page of the physics or of the constraints: what was found, and beside or below it the targets.</summary>
        private sealed class ListPage
        {
            private readonly PhysicsConverterWindow _window;
            private readonly Category _category;
            private readonly Dictionary<SourceItem, Details> _details = new Dictionary<SourceItem, Details>();
            private readonly List<ListLine> _lines = new List<ListLine>();
            /// <summary>The items of each source, by its root.</summary>
            private readonly Dictionary<GameObject, List<SourceItem>> _groups = new Dictionary<GameObject, List<SourceItem>>();
            /// <summary>Names that more than one source has.</summary>
            private readonly HashSet<string> _twins = new HashSet<string>();
            /// <summary>What more than half of the rows that are converted lose or get only near, in the order of the first of them, and in how many.</summary>
            private readonly List<(IssueLevel level, string text, int rows)> _shared = new List<(IssueLevel, string, int)>();
            private int _converted;
            private readonly VisualElement _head, _empty, _rows, _notices, _sharedLines;
            private readonly Button _clear;
            private readonly ScrollView _body;
            private readonly Label _emptyText, _count;
            private readonly Toggle _all;
            private readonly LineList _list;
            private readonly Button _merge;
            /// <summary>The rows the user has picked to merge, the first one first, and the one that Shift goes on from.</summary>
            private List<SourceItem> _picked = new List<SourceItem>();
            private SourceItem _pickedLast;
            private bool _sharedOpen;
            /// <summary>Which target the list of them was last scrolled to.</summary>
            private SystemId? _scrolledTo;

            public readonly VisualElement Root;

            public ListPage(PhysicsConverterWindow window, Category category)
            {
                _window = window;
                _category = category;

                // What was found.
                _all = YanKUI.Check(null, false, on => Tick(Choice.Of(_category).Where(i => !on || Choice.CanTick(i)).ToList(), on), L("ypcSelectAll", "Select All"));
                _count = YanKUI.Text(null, "ypc-head__count");
                _merge = YanKUI.Button(null, string.Empty, Merge, L("ypcMergeTooltip", "Puts the selected rows into one component, with the settings of the one selected first"));
                _head = YanKUI.Line(_all, YanKUI.Space(), _merge, _count);
                _head.AddToClassList("ypc-head");
                _list = new LineList(MakeItem, (view, line) => ShowLine((ItemView)view, line)) { Grouped = true };
                // Nothing can be done with several constraints at once.
                if (IsPhysics)
                {
                    _list.Clicked = (line, e) => PickRow(line, e.ctrlKey || e.commandKey, e.shiftKey, e.clickCount);
                    _list.IsPicked = line => line.Kind == LineKind.Item && _picked.Contains(line.Item);
                }
                _empty = YanKUI.Empty(category == Category.Physics ? "jointsAll" : "link", string.Empty);
                _emptyText = _empty.Q<Label>(className: "yk-empty__text");
                var left = YanKUI.Box("ypc-left", _head, _list, _empty);
                left.RegisterCallback<GeometryChangedEvent>(e =>
                {
                    Root.EnableInClassList("ypc-rows--narrow", e.newRect.width < kNarrowRows);
                    Root.EnableInClassList("ypc-rows--wide", e.newRect.width >= kWideRows);
                });

                // What it becomes: every system, one in a line, and below them what there is to say about the target.
                // Clicking the picked one again takes it back as well, but nobody sees that.
                _clear = YanKUI.Button(null, L("ypcClearTarget", "Clear"), () => Pick(null));
                var title = YanKUI.Box("ypc-title", YanKUI.Text(L("ypcTargetTooltip", "Convert to"), "ypc-title__text"), _clear);
                _rows = YanKUI.Box("ypc-targets");
                _notices = YanKUI.Box("ypc-notices");
                _sharedLines = YanKUI.Box("ypc-shared");
                _body = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
                _body.AddToClassList("ypc-right__body");
                foreach (var part in new[] { _rows, _notices, _sharedLines })
                {
                    _body.Add(part);
                    part.RegisterCallback<GeometryChangedEvent>(_ => FitPane());
                }
                var right = YanKUI.Box("ypc-right", title, _body);

                Root = YanKUI.Box("yk-page", YanKUI.Box("ypc-panes", left, right));
                Root.RegisterCallback<GeometryChangedEvent>(_ => FitPane());
            }

            private ConversionChoice Choice => _window._choice;
            private bool IsPhysics => _category == Category.Physics;
            private string Name => IsPhysics ? L("ypcPhysics", "Physics") : L("ypcConstraints", "Constraints");

            private SystemId? Target
            {
                get
                {
                    int target = IsPhysics ? _window._physicsTarget : _window._constraintTarget;
                    return target == kNoTarget ? (SystemId?)null : (SystemId)target;
                }
                set
                {
                    int target = value == null ? kNoTarget : (int)value.Value;
                    if (IsPhysics) _window._physicsTarget = target;
                    else _window._constraintTarget = target;
                }
            }

            /// <summary>How many would be converted and to what, in a line; null when nothing is.</summary>
            public string Summary
            {
                get
                {
                    int count = Choice.Ticked(_category);
                    return count == 0 || Target == null ? null : Name + " " + count + " → " + IssueText.Name(Target.Value);
                }
            }

            // ── The targets ──

            /// <summary>All systems of the page, also those that are not installed.</summary>
            private IEnumerable<TargetOption> Options()
            {
                foreach (var adapter in Registry.Adapters)
                {
                    if (adapter.Category != _category) continue;
                    var status = adapter.Check(s_types);
                    var reason = status.CanWrite ? null : status.Reason;
                    string note = reason != null ? NoteOf(reason) : OnLine(status);
                    yield return new TargetOption(adapter.DisplayName, adapter.Id, status.CanWrite, note, reason != null ? reason.Key != "ypcNotInstalled" : note != null);
                }
            }

            /// <summary>Why a system can't be picked. A version that is not supported says so in full.</summary>
            private static string NoteOf(Issue reason) =>
                reason == null ? null : reason.Key == "ypcNotInstalled" ? ShortOf(reason) : PhysicsConverterText.Of(reason);

            /// <summary>What a version that can be picked leaves out, in full; null when nothing.</summary>
            private static string OnLine(SystemStatus status) =>
                status.Warnings.Count == 0 ? null : string.Join("\n", status.Warnings.Select(PhysicsConverterText.Of));

            /// <summary>The one that is picked already is taken back, so that nothing on this page is converted; null takes back any.</summary>
            private void Pick(TargetOption? option)
            {
                if (option == null || Target == option.Value.Id) Target = null;
                else if (option.Value.CanPick) Target = option.Value.Id;
                else return;
                _window.Say(null);
                _window.Replan();
            }

            private void RefreshTargets()
            {
                _rows.Clear();
                VisualElement picked = null;
                foreach (var option in Options())
                {
                    bool on = option.Id == Target;
                    var line = TargetLine(option, on);
                    if (on) picked = line;
                    _rows.Add(line);
                }
                // A target that was picked before may be further down than a short list shows. The rows may be made again before then.
                if (_scrolledTo != Target && picked != null)
                    _body.schedule.Execute(() => { if (_body.contentContainer.Contains(picked)) _body.ScrollTo(picked); }).StartingIn(50);
                _scrolledTo = Target;
                YanKUI.Show(_clear, Target != null);
                ShowNotices(Notices());
            }

            private VisualElement TargetLine(TargetOption option, bool on)
            {
                var line = YanKUI.Box("ypc-to");
                line.EnableInClassList("ypc-to--on", on);
                line.EnableInClassList("ypc-to--gone", !option.CanPick);
                line.EnableInClassList("ypc-to--long", option.IsLong);
                line.Add(YanKUI.Text(option.Name, "ypc-to__name"));
                if (!string.IsNullOrEmpty(option.Note)) line.Add(YanKUI.Text(option.Note, "ypc-to__note"));
                line.RegisterCallback<ClickEvent>(_ => Pick(option));
                return line;
            }

            /// <summary>Beside the list the targets have the height of the window; below it, as much as they need, up to a part of the page.</summary>
            public void FitPane()
            {
                if (_window._side)
                {
                    if (_body.style.height.keyword != StyleKeyword.Null) _body.style.height = StyleKeyword.Null;
                    return;
                }
                float content = _rows.layout.height + _notices.layout.height + _sharedLines.layout.height;
                if (float.IsNaN(content)) return;
                float most = Mathf.Max(kTargetRow * 4f, float.IsNaN(Root.layout.height) ? kBelow : Root.layout.height * 0.4f);
                float height = Mathf.Ceil(Mathf.Min(content, kBelow, most));
                if (Mathf.Abs(_body.resolvedStyle.height - height) > 0.5f) _body.style.height = height;
            }

            // ── Notices ──

            /// <summary>What there is to say about the target, the scenes and the sources as a whole, the worst first.</summary>
            private List<Issue> Notices()
            {
                // Why the picked target can't be used, or what its version leaves out, is on its line already.
                var onLine = new HashSet<string>();
                if (Target is SystemId target && Registry.Of(target)?.Check(s_types) is SystemStatus status)
                {
                    if (!status.CanWrite && status.Reason != null) onLine.Add(PhysicsConverterText.Of(status.Reason));
                    if (status.CanWrite) onLine.UnionWith(status.Warnings.Select(PhysicsConverterText.Of));
                }
                var notices = new List<Issue>();
                foreach (var issue in _window._sceneNotes.Concat(Choice.Issues))
                {
                    if (PageOf(issue) is Category page && page != _category) continue;
                    string text = PhysicsConverterText.Of(issue);
                    if (!onLine.Contains(text) && !notices.Exists(n => n.Level == issue.Level && PhysicsConverterText.Of(n) == text)) notices.Add(issue);
                }
                var levels = IssueText.Levels.ToList();
                return notices.OrderBy(n => levels.IndexOf(n.Level)).ToList();
            }

            /// <summary>The page it is shown on; null for both.</summary>
            private static Category? PageOf(Issue issue)
            {
                if (issue.Category != null) return issue.Category;
                foreach (object argument in issue.Args)
                    if (argument is SystemId system) return ConversionChoice.CategoryOf(system);
                return null;
            }

            private static string ShortOf(Issue issue) =>
                PhysicsConverterText.Of(s_shortTexts.TryGetValue(issue.Key, out var text) ? new Issue(issue.Level, text.key, text.english, issue.Args) : issue);

            /// <summary>Those about the scenes may change without a new plan.</summary>
            public void RefreshNotices() => ShowNotices(Notices());

            /// <summary>A mark and a few words each; the whole text is its tooltip, and it selects what it is about.</summary>
            private void ShowNotices(List<Issue> notices)
            {
                _notices.Clear();
                foreach (var issue in notices)
                {
                    var objects = issue.Objects.Where(o => o).Select(o => o is Component c ? c.gameObject : o).Distinct().ToArray();
                    var notice = objects.Length > 0 ? YanKUI.Button(null, null, () => SelectObjects(objects)) : new VisualElement();
                    notice.AddToClassList("ypc-notice");
                    notice.AddToClassList("ypc-notice--" + issue.Level.ToString().ToLowerInvariant());
                    notice.Add(new MarkView(IssueLines.MarkOf(issue.Level)));
                    notice.Add(YanKUI.Text(ShortOf(issue), "ypc-notice__text"));
                    notice.tooltip = PhysicsConverterText.Of(issue);
                    _notices.Add(notice);
                }
                if (_shared.Count > 0) _notices.Add(SharedNotice());
                YanKUI.Show(_notices, _notices.childCount > 0);
                ShowShared();
            }

            /// <summary>What most rows have, counted with the marks of the rows. It opens to the whole texts.</summary>
            private VisualElement SharedNotice()
            {
                var notice = YanKUI.Button(null, null, () =>
                {
                    _sharedOpen = !_sharedOpen;
                    ShowNotices(Notices());
                });
                notice.AddToClassList("ypc-notice");
                notice.AddToClassList("ypc-notice--shared");
                notice.EnableInClassList("ypc-notice--open", _sharedOpen);
                notice.Add(YanKUI.Text(L("ypcMostRows", "In most rows"), "ypc-notice__text"));
                foreach (var level in s_shared)
                {
                    int count = _shared.Count(s => s.level == level);
                    if (count == 0) continue;
                    notice.Add(new MarkView(IssueLines.MarkOf(level)));
                    notice.Add(YanKUI.Text(count.ToString(), "ypc-notice__count"));
                }
                var arrow = new YanKIcon("right", 8f);
                arrow.AddToClassList("ypc-notice__arrow");
                notice.Add(arrow);
                notice.tooltip = string.Join("\n", _shared.Select(s => s.text));
                return notice;
            }

            private void ShowShared()
            {
                _sharedLines.Clear();
                if (_sharedOpen)
                    foreach (var level in s_shared)
                    {
                        var texts = _shared.Where(s => s.level == level).ToList();
                        if (texts.Count == 0) continue;
                        _sharedLines.Add(YanKUI.Box("ypc-shared__title", new MarkView(IssueLines.MarkOf(level)), YanKUI.Text(PhysicsConverterText.NameOf(level), "ypc-shared__name")));
                        foreach (var shared in texts)
                            _sharedLines.Add(YanKUI.Box("ypc-shared__line", YanKUI.Text(shared.text, "ypc-shared__text"),
                                YanKUI.Text(PhysicsConverterText.Format("ypcRowCount", "{0} / {1} rows", shared.rows, _converted), "ypc-shared__rows")));
                    }
                YanKUI.Show(_sharedLines, _sharedLines.childCount > 0);
            }

            /// <summary>
            /// Only with two rows or more: of one row, the row says it all. In every row is too much to ask, as a chain or two are
            /// always different.
            /// </summary>
            private void FindShared()
            {
                _shared.Clear();
                var converted = _details.Values.Where(d => d.Target != null).ToList();
                _converted = converted.Count;
                if (converted.Count < 2) return;
                foreach (var level in s_shared)
                {
                    var counts = new Dictionary<string, int>();
                    var order = new List<string>();
                    foreach (var details in converted)
                        foreach (string text in details.Issues.Of(level).Select(l => l.Text).Distinct().Where(t => !details.Merged.Contains(t)))
                        {
                            if (!counts.TryGetValue(text, out int count)) order.Add(text);
                            counts[text] = count + 1;
                        }
                    foreach (string text in order)
                        if (2 * counts[text] > converted.Count) _shared.Add((level, text, counts[text]));
                }
            }

            private bool IsShared(IssueLevel level, string text) => _shared.Exists(s => s.level == level && s.text == text);

            private static void SelectObjects(UnityEngine.Object[] objects)
            {
                var alive = objects.Where(o => o).ToArray();
                if (alive.Length == 0) return;
                Selection.objects = alive;
                EditorGUIUtility.PingObject(alive[0]);
            }

            // ── What the user does ──

            private void Tick(IReadOnlyCollection<SourceItem> items, bool on)
            {
                _window.Try(() => Choice.Tick(items, on));
                // What is converted changes what there is to say about the others, on both pages.
                _window.RefreshAll();
            }

            /// <summary>
            /// One row alone, with Ctrl one more or less, with Shift all from the last one on, as in any list. The order is kept: the
            /// first one is the one whose settings a common component gets.
            /// </summary>
            private void PickRow(ListLine line, bool more, bool range, int clicks)
            {
                if (clicks > 1 || line.Kind != LineKind.Item && line.Kind != LineKind.Merged) return;
                var clicked = line.Kind == LineKind.Merged ? line.Members : new[] { line.Item };
                if (range && _pickedLast != null)
                {
                    var rows = _lines.Where(l => l.Kind == LineKind.Item).Select(l => l.Item).ToList();
                    int from = rows.IndexOf(_pickedLast), to = rows.IndexOf(clicked[clicked.Count - 1]);
                    if (from < 0 || to < 0) return;
                    var between = rows.GetRange(Mathf.Min(from, to), Mathf.Abs(to - from) + 1);
                    if (to < from) between.Reverse();
                    if (!more) _picked.Clear();
                    _picked.AddRange(between.Except(_picked).ToList());
                }
                else
                {
                    bool off = clicked.All(_picked.Contains) && (more || _picked.Count == clicked.Count);
                    if (!more) _picked.Clear();
                    if (off) _picked.RemoveAll(clicked.Contains);
                    else _picked.AddRange(clicked.Except(_picked).ToList());
                    _pickedLast = off ? _picked.LastOrDefault() : clicked[clicked.Count - 1];
                }
                RefreshPicked();
                _list.Refresh();
            }

            private void RefreshPicked()
            {
                YanKUI.SetText(_merge, PhysicsConverterText.Format("ypcMerge", "Merge {0}", _picked.Count));
                YanKUI.Show(_merge, _picked.Count > 1);
            }

            private void Merge()
            {
                var items = _picked.ToList();
                _picked.Clear();
                _pickedLast = null;
                _window.Try(() => Choice.Merge(items));
                _window.RefreshAll();
            }

            private void Split(IReadOnlyList<SourceItem> items)
            {
                if (items == null) return;
                _window.Try(() => Choice.Split(items));
                _window.RefreshAll();
            }

            private void Open(SourceItem item)
            {
                if (item == null) return;
                _window._opened.Set(new[] { item }, !_window._opened.Contains(item));
                Lay();
            }

            private static void Select(SourceItem item)
            {
                if (item == null || !(SourcePaths.ShownOf(item) is Component shown) || !shown) return;
                Selection.activeObject = shown.gameObject;
                EditorGUIUtility.PingObject(shown);
            }

            // ── Showing what is true now ──

            public void Refresh()
            {
                _details.Clear();
                foreach (var item in Choice.Of(_category)) _details.Add(item, DetailsOf(item));
                FindShared();
                // Another scan has other items for the same components.
                SourceItem Now(SourceItem before) => before == null || _details.ContainsKey(before) ? before : _details.Keys.FirstOrDefault(i => i.Component == before.Component && i.Element == before.Element);
                _picked = _picked.Select(Now).Where(i => i != null).ToList();
                _pickedLast = Now(_pickedLast);
                RefreshPicked();

                RefreshTargets();
                int ticked = Choice.Ticked(_category), possible = _details.Keys.Count(Choice.CanTick);
                _all.SetEnabled(possible > 0);
                _all.SetValueWithoutNotify(possible > 0 && ticked == possible);
                _all.showMixedValue = ticked > 0 && ticked < possible;
                _count.text = PhysicsConverterText.Format("ypcTickedOf", "{0} of {1}", ticked, _details.Count);
                YanKUI.SetText(_window._tabs.At(IsPhysics ? kPhysicsPage : kConstraintsPage), _details.Count > 0 ? Name + " " + _details.Count : Name);
                Lay();
            }

            /// <summary>The same items, whose objects may have other names.</summary>
            public void RefreshNames() => _list.Refresh();

            /// <summary>
            /// Every source above its items, which are in the order of the hierarchy. Those that go into one component are together, where
            /// the first of them would be.
            /// </summary>
            private void Lay()
            {
                _lines.Clear();
                _groups.Clear();
                _twins.Clear();
                var merged = Choice.Merged;
                var laid = new HashSet<SourceItem>();
                foreach (var group in Choice.Of(_category).GroupBy(i => i.Root?.Root))
                {
                    if (group.Key != null)
                    {
                        _groups[group.Key] = group.ToList();
                        _lines.Add(ListLine.Group(group.Key));
                    }
                    foreach (var item in group)
                    {
                        if (laid.Contains(item)) continue;
                        var members = merged.FirstOrDefault(m => m.Contains(item));
                        if (members == null)
                        {
                            LayItem(item, false);
                            continue;
                        }
                        _lines.Add(new ListLine { Kind = LineKind.Merged, Members = members });
                        foreach (var member in _details.Keys.Where(members.Contains))
                        {
                            LayItem(member, true);
                            laid.Add(member);
                        }
                    }
                }
                foreach (var name in _groups.Keys.GroupBy(r => r.name).Where(g => g.Count() > 1)) _twins.Add(name.Key);

                YanKUI.Show(_head, _details.Count > 0);
                YanKUI.Show(_list, _lines.Count > 0);
                YanKUI.Show(_empty, _lines.Count == 0);
                _emptyText.text = !_window.Alive.Any() ? L("ypcDrop", "Drop GameObjects or prefabs here")
                    : IsPhysics ? L("ypcNoPhysics", "No physics found") : L("ypcNoConstraints", "No constraints found");
                _list.Set(_lines);
            }

            private void LayItem(SourceItem item, bool isMember)
            {
                int from = _lines.Count;
                _lines.Add(new ListLine { Kind = LineKind.Item, Item = item });
                if (_window._opened.Contains(item) && _details.TryGetValue(item, out var details))
                    _lines.AddRange(ListLine.Inside(details.Issues.Titled().Concat(AnimationLines.Titled(details.Animations))));
                for (int i = from; i < _lines.Count; i++) _lines[i].IsMember = isMember;
            }

            private Details DetailsOf(SourceItem item)
            {
                var details = new Details();
                var issues = new List<Issue>(item.Issues);
                var plan = Choice.PlanOf(item);
                if (Choice.TargetOf(item) == item.System)
                {
                    details.IsDone = true;
                    details.Reason = PhysicsConverterText.Of(new Issue(IssueLevel.Error, "ypcSameSystem", "This is already {0}", item.System));
                }
                else if (plan != null)
                {
                    issues.AddRange(plan.Issues);
                    if (!plan.Blocked)
                    {
                        foreach (var needed in NeededBy(plan, Choice.WholePlanOf(item)))
                        {
                            issues.AddRange(needed.Issues);
                            if (needed.Merges.Count > 0) details.Merged.UnionWith(needed.Issues.Select(PhysicsConverterText.Of));
                        }
                        details.Animations = plan.Animations;
                        details.Target = TargetOf(plan);
                    }
                }
                details.Issues = new IssueLines(issues);
                details.Reason ??= details.Issues.Of(IssueLevel.Error).FirstOrDefault()?.Text;
                return details;
            }

            /// <summary>The shared items, as colliders, with those that they need themselves.</summary>
            private static List<PlanItem> NeededBy(PlanItem item, ConversionPlan plan)
            {
                var found = new List<PlanItem>();
                var open = new Queue<int>(item.Needs);
                while (open.Count > 0)
                {
                    int id = open.Dequeue();
                    var needed = plan.Items.Find(i => i.Id == id);
                    if (needed == null || found.Contains(needed)) continue;
                    found.Add(needed);
                    foreach (int more in needed.Needs) open.Enqueue(more);
                }
                return found;
            }

            private string TargetOf(PlanItem plan)
            {
                var type = IsPhysics ? null : plan.Operations.OfType<AddComponent>().FirstOrDefault()?.Type;
                return type != null ? PhysicsConverterText.NameOf(type) : IssueText.Name(plan.Target);
            }

            // ── The rows ──

            /// <summary>Of a constraint the component, which tells the system and the kind.</summary>
            private string SystemOf(SourceItem item) =>
                !IsPhysics && item.Component ? PhysicsConverterText.NameOf(item.Component.GetType()) : IssueText.Name(item.System);

            /// <summary>
            /// What a constraint becomes, when it is another kind than it was. The rest is the same for all rows of the page and stands
            /// at the target.
            /// </summary>
            private string NewKindOf(SourceItem item, Details details)
            {
                if (IsPhysics || details.Target == null || !(item.Model is ConstraintSpec spec)) return null;
                string kind = ObjectNames.NicifyVariableName(spec.Kind.ToString()) + " Constraint";
                return details.Target.EndsWith(kind, StringComparison.Ordinal) ? null : details.Target;
            }

            /// <summary>The page says already that these are constraints.</summary>
            private static string InRow(string name)
            {
                const string kind = " Constraint";
                return name != null && name.EndsWith(kind, StringComparison.Ordinal) ? name.Substring(0, name.Length - kind.Length) : name;
            }

            private VisualElement MakeItem()
            {
                var view = new ItemView();
                view.AddToClassList("ypc-item");
                view.Check = YanKUI.Check(null, false, on =>
                {
                    if (view.Item != null) Tick(new[] { view.Item }, on);
                    else if (view.Members != null) Tick(view.Members.Where(i => !on || Choice.CanTick(i)).ToList(), on);
                    else if (view.Group != null && _groups.TryGetValue(view.Group, out var items)) Tick(items.Where(i => !on || Choice.CanTick(i)).ToList(), on);
                });
                view.Opener = YanKUI.Button(null, null, () => Open(view.Item));
                view.Opener.AddToClassList("ypc-opener");
                for (int i = 0; i < s_marks.Length; i++)
                {
                    view.Opener.Add(view.Marks[i] = new MarkView(IssueLines.MarkOf(s_marks[i])));
                    view.Opener.Add(view.Counts[i] = YanKUI.Text(null, "ypc-opener__count"));
                }
                view.Opener.Add(view.Animations);
                var arrow = new YanKIcon("right", 8f);
                arrow.AddToClassList("ypc-opener__arrow");
                view.Opener.Add(arrow);
                view.Select = YanKUI.Flat("target", () => Select(view.Item), null);
                view.Split = YanKUI.Button(null, L("ypcMergeSplit", "Split"), () => Split(view.Members));
                foreach (var part in new VisualElement[] { view.Check, view.Merged, view.Together, view.Split, view.Thing, view.Path, view.System, view.Target, view.Reason, view.Count, view.Opener, view.Select }) view.Add(part);
                return view;
            }

            private void ShowLine(ItemView view, ListLine line)
            {
                bool group = line.Kind == LineKind.Group, merged = line.Kind == LineKind.Merged;
                view.EnableInClassList("ypc-item--group", group);
                YanKUI.Show(view.Count, group);
                YanKUI.Show(view.Opener, !group && !merged);
                YanKUI.Show(view.Select, !group && !merged);
                foreach (var part in new VisualElement[] { view.Merged, view.Together, view.Split }) YanKUI.Show(part, merged);
                foreach (var part in new VisualElement[] { view.Thing, view.Path, view.System, view.Target, view.Reason }) YanKUI.Show(part, !merged);
                view.Members = line.Members;
                if (merged) ShowMerged(view);
                else if (group) ShowGroup(view, line.Thing as GameObject);
                else ShowItem(view, line.Item);
            }

            private void ShowGroup(ItemView view, GameObject root)
            {
                view.Item = null;
                view.Group = root;
                view.tooltip = null;
                view.RemoveFromClassList("ypc-item--done");
                YanKUI.Show(view.Target, false);
                YanKUI.Show(view.Reason, false);

                var items = root != null && _groups.TryGetValue(root, out var found) ? found : new List<SourceItem>();
                // In a narrow list the rows have no room for it.
                YanKUI.Show(view.System, true);
                view.System.text = view.System.tooltip = string.Join(", ", items.Select(i => InRow(SystemOf(i))).Distinct());
                int ticked = items.Count(Choice.IsTicked), possible = items.Count(Choice.CanTick);
                view.Check.SetEnabled(possible > 0);
                view.Check.SetValueWithoutNotify(possible > 0 && ticked == possible);
                view.Check.showMixedValue = ticked > 0 && ticked < possible;
                view.Thing.Set(root);
                view.Path.text = view.Path.tooltip = root != null && items.Count > 0 && _twins.Contains(root.name) ? SourcePaths.WhereIs(items[0].Root) : string.Empty;
                view.Count.text = items.Count.ToString();
            }

            private void ShowMerged(ItemView view)
            {
                view.Item = null;
                view.Group = null;
                view.tooltip = null;
                view.RemoveFromClassList("ypc-item--done");
                int ticked = view.Members.Count(Choice.IsTicked), possible = view.Members.Count(Choice.CanTick);
                view.Check.SetEnabled(possible > 0);
                view.Check.SetValueWithoutNotify(possible > 0 && ticked == possible);
                view.Check.showMixedValue = ticked > 0 && ticked < possible;
                view.Merged.text = view.Merged.tooltip = MergedOn(view.Members);

                int count = ticked > 0 ? ticked : view.Members.Count, components = CountComponents(view.Members.Where(i => ticked == 0 || Choice.IsTicked(i)));
                view.Together.text = view.Together.tooltip = components > 1
                    ? PhysicsConverterText.Format("ypcMergedApart", "{0} in {1} components", count, components)
                    : PhysicsConverterText.Format("ypcMergedTogether", "{0} in one component", count);
            }

            /// <summary>The name of the object that the common component goes on, or without one, of the object that all of them are under.</summary>
            private string MergedOn(IReadOnlyList<SourceItem> members)
            {
                foreach (var item in members)
                {
                    var plan = Choice.WholePlanOf(item);
                    if (!(CommonOf(item).FirstOrDefault()?.Operations.OfType<AddComponent>().FirstOrDefault() is AddComponent added)) continue;
                    if (added.GameObject.Existing) return added.GameObject.Existing.name;
                    var made = plan.Items.SelectMany(i => i.Operations).OfType<AddObject>().FirstOrDefault(o => o.NewId == added.GameObject.NewId);
                    if (made != null) return made.Name;
                }
                var common = MergeContext.CommonOf(members.Select(SourcePaths.ShownOf).OfType<Component>().Where(c => c).Select(c => c.transform));
                return common ? common.name : string.Empty;
            }

            /// <summary>The components that it goes into together with others.</summary>
            private IEnumerable<PlanItem> CommonOf(SourceItem item) =>
                Choice.PlanOf(item) is PlanItem plan && !plan.Blocked ? NeededBy(plan, Choice.WholePlanOf(item)).Where(n => n.Merges.Count > 0) : Enumerable.Empty<PlanItem>();

            private int CountComponents(IEnumerable<SourceItem> items)
            {
                var common = new HashSet<PlanItem>();
                int alone = 0;
                foreach (var item in items)
                {
                    common.UnionWith(CommonOf(item));
                    alone += Choice.PlanOf(item)?.Operations.OfType<AddComponent>().Count() ?? 0;
                }
                return common.Count + alone;
            }

            private void ShowItem(ItemView view, SourceItem item)
            {
                view.Item = item;
                view.Group = null;
                if (!_details.TryGetValue(item, out var details)) return;
                view.Check.SetEnabled(Choice.CanTick(item));
                view.Check.SetValueWithoutNotify(Choice.IsTicked(item));
                view.Check.showMixedValue = false;
                view.Thing.Set(SourcePaths.ShownOf(item));
                view.Thing.tooltip = view.Path.tooltip = SourcePaths.FullOf(item);
                view.Path.text = SourcePaths.ParentOf(item);

                bool blocked = details.Reason != null && !details.IsDone;
                view.tooltip = details.IsDone ? details.Reason : null;
                view.EnableInClassList("ypc-item--done", details.IsDone);
                YanKUI.Show(view.System, !blocked);
                YanKUI.Show(view.Reason, blocked);
                view.System.tooltip = SystemOf(item);
                view.System.text = InRow(view.System.tooltip);
                string kind = blocked ? null : NewKindOf(item, details);
                YanKUI.Show(view.Target, kind != null);
                view.Target.tooltip = kind != null ? "→ " + kind : null;
                view.Target.text = InRow(view.Target.tooltip);
                view.Reason.text = view.Reason.tooltip = details.Reason;

                view.Opener.EnableInClassList("ypc-opener--none", details.IsEmpty);
                view.Opener.EnableInClassList("ypc-opener--open", _window._opened.Contains(item));
                var tips = new List<string>();
                for (int i = 0; i < s_marks.Length; i++)
                {
                    var level = s_marks[i];
                    int count = details.Issues.Of(level).Count(l => !IsShared(level, l.Text));
                    YanKUI.Show(view.Marks[i], count > 0);
                    YanKUI.Show(view.Counts[i], count > 0);
                    view.Counts[i].text = count.ToString();
                    if (count > 0) tips.Add(PhysicsConverterText.NameOf(level) + " " + count);
                }
                YanKUI.Show(view.Animations, details.Animations.Count > 0);
                if (details.Animations.Count > 0) tips.Add(L("ypcAnimations", "Animations that stop working") + " " + details.Animations.Count);
                view.Opener.tooltip = string.Join("\n", tips);
            }
        }
    }
}
