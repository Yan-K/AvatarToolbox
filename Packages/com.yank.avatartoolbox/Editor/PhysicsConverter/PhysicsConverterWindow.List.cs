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

        /// <summary>
        /// The page of notices that name no system, by the system they come from. The others are on the page of the system they
        /// name, and those that are about the sources on both.
        /// </summary>
        private static readonly Dictionary<string, Category> s_noticePages = new Dictionary<string, Category>
        {
            ["ypcMobile"] = Category.Constraint,
            ["ypcBasisLimit"] = Category.Physics,
            ["ypcStepRate"] = Category.Physics,
            ["ypcLimitVersion"] = Category.Physics,
            ["ypcVrmExtras"] = Category.Physics,
            ["ypcVrmNoUpdate"] = Category.Physics,
            ["ypcVrmNoObject"] = Category.Physics,
            ["ypcLooseJoints"] = Category.Physics,
        };

        /// <summary>A notice beside the target in a few words, with the same arguments. The others are short enough as they are.</summary>
        private static readonly Dictionary<string, (string key, string english)> s_shortTexts = new Dictionary<string, (string, string)>
        {
            ["ypcNotInstalled"] = ("ypcNotInstalledShort", "Not Installed"),
            ["ypcNoUpdater"] = ("ypcNoUpdaterShort", "No {0} updater in the scene"),
            ["ypcStepRate"] = ("ypcStepRateShort", "Made for {0} steps/s, project {1}"),
            ["ypcNotOnVrchat"] = ("ypcNotOnVrchatShort", "Removed by VRChat"),
            ["ypcNotOnBasis"] = ("ypcNotOnBasisShort", "Removed by Basis"),
            ["ypcBasisLimit"] = ("ypcBasisLimitShort", "Basis keeps {1} of {0} chains"),
            ["ypcMobile"] = ("ypcMobileShort", "Not allowed on VRChat mobile"),
            ["ypcLimitVersion"] = ("ypcLimitVersionShort", "Angle limits need UniVRM 0.131.4"),
            ["ypcUnknownVersion"] = ("ypcUnknownVersionShort", "{0}: version not supported"),
        };

        /// <summary>What there is to say about one item.</summary>
        private sealed class Details
        {
            public IssueLines Issues;
            public IReadOnlyList<AnimationHit> Animations = Array.Empty<AnimationHit>();
            /// <summary>What it becomes; null when that is not known or it can't be converted.</summary>
            public string Target;
            /// <summary>Why it can't be converted; null when it can.</summary>
            public string Reason;
            /// <summary>It is of the target system already. That is nothing wrong, so the row looks like the others.</summary>
            public bool IsDone;
            public bool IsEmpty => !Issues.All.Any() && Animations.Count == 0;
        }

        /// <summary>The inside of a row with an item, or with a source above its items.</summary>
        private sealed class ItemView : VisualElement
        {
            public SourceItem Item;
            /// <summary>On the row of a source, its root; null on the row of an item.</summary>
            public GameObject Group;
            public Toggle Check;
            public readonly YanKObject Thing = new YanKObject();
            public readonly Label Path = YanKUI.Text(null, "ypc-item__path"), System = YanKUI.Text(null, "ypc-item__system"), Target = YanKUI.Text(null, "ypc-item__target"),
                Reason = YanKUI.Text(null, "ypc-item__reason"), Count = YanKUI.Text(null, "ypc-item__count");
            public Button Opener, Select;
            public readonly MarkView[] Marks = new MarkView[s_marks.Length];
            public readonly Label[] Counts = new Label[s_marks.Length];
            public readonly MarkView Animations = new MarkView(ListMark.Animation);
        }

        /// <summary>A system to convert to. One without an id can't be picked, and the note says why.</summary>
        private readonly struct TargetOption
        {
            public readonly string Name, Note;
            public readonly SystemId? Id;

            public TargetOption(string name, SystemId? id, string note)
            {
                Name = name;
                Id = id;
                Note = note;
            }
        }

        /// <summary>The page of the physics or of the constraints: the target, and what was found.</summary>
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
            private readonly VisualElement _bar, _choose, _options, _picked, _notices, _empty;
            private readonly Label _emptyText;
            private readonly Toggle _all;
            private readonly Button _target;
            private readonly LineList _list;

            public readonly VisualElement Root;

            public ListPage(PhysicsConverterWindow window, Category category)
            {
                _window = window;
                _category = category;

                // No target yet: all of them, as large buttons.
                _options = YanKUI.Box("ypc-options");
                _choose = YanKUI.Box("ypc-choose", YanKUI.Title(L("ypcTargetTooltip", "Convert to")), _options);

                // One is picked: it in one line, to be changed with its menu.
                _all = YanKUI.Check(null, false, on => Tick(Choice.Of(_category).Where(i => !on || Choice.CanTick(i)).ToList(), on), L("ypcSelectAll", "Select All"));
                var to = YanKUI.Text(L("ypcTargetTooltip", "Convert to"), "ypc-to");
                _target = YanKUI.Opener(null, string.Empty, TargetMenu);
                _target.AddToClassList("ypc-target");
                _picked = YanKUI.Line(_all, to, _target);
                _picked.AddToClassList("ypc-picked");

                _notices = YanKUI.Box("ypc-notices");
                _bar = YanKUI.Box("ypc-bar", _choose, _picked, _notices);
                _list = new LineList(MakeItem, (view, line) => ShowLine((ItemView)view, line)) { Grouped = true };
                _empty = YanKUI.Empty(category == Category.Physics ? "jointsAll" : "link", string.Empty);
                _emptyText = _empty.Q<Label>(className: "yk-empty__text");
                Root = YanKUI.Box("yk-page", _bar, _list, _empty);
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

            // ── The target ──

            /// <summary>All systems of the page, also those that are not installed.</summary>
            private IEnumerable<TargetOption> Options()
            {
                foreach (var adapter in Registry.Adapters)
                {
                    if (adapter.Category != _category) continue;
                    var status = adapter.Check(s_types);
                    yield return status.CanWrite ? new TargetOption(adapter.DisplayName, adapter.Id, null) : new TargetOption(adapter.DisplayName, null, NoteOf(status.Reason));
                }
                foreach (var listed in Registry.Upcoming)
                    if (listed.Category == _category)
                        yield return new TargetOption(listed.DisplayName, null, listed.IsInstalled(s_types) ? L("ypcNotYetSupported", "Not supported yet") : L("ypcNotInstalledShort", "Not Installed"));
            }

            /// <summary>Why a system can't be picked. A version that is not supported says so in full.</summary>
            private static string NoteOf(Issue reason) =>
                reason == null ? string.Empty : reason.Key == "ypcNotInstalled" ? ShortOf(reason) : PhysicsConverterText.Of(reason);

            /// <summary>A menu has no tooltips, so a system that can't be picked says why behind its name.</summary>
            private GenericMenu TargetMenu()
            {
                var menu = new GenericMenu();
                foreach (var option in Options())
                {
                    if (!(option.Id is SystemId id)) menu.AddDisabledItem(YanKUI.Item(option.Name + "  —  " + option.Note));
                    // The one that is picked already is taken back, so that nothing on this page is converted.
                    else menu.AddItem(YanKUI.Item(option.Name), Target == id, () => Pick(Target == id ? (SystemId?)null : id));
                }
                return menu;
            }

            private void Pick(SystemId? target)
            {
                Target = target;
                _window.Say(null);
                _window.Replan();
            }

            private void RefreshTarget()
            {
                bool picked = Target != null;
                YanKUI.Show(_choose, !picked);
                YanKUI.Show(_picked, picked);
                if (Target is SystemId target)
                {
                    YanKUI.SetText(_target, IssueText.Name(target));
                    var status = Registry.Of(target)?.Check(s_types);
                    _target.EnableInClassList("ypc-target--problem", status != null && !status.CanWrite);
                }
                else ShowOptions();
                ShowNotices(Notices());
            }

            private void ShowOptions()
            {
                _options.Clear();
                foreach (var option in Options())
                {
                    var id = option.Id;
                    var button = YanKUI.Button(null, option.Name, () => Pick(id));
                    button.SetEnabled(id != null);
                    if (!string.IsNullOrEmpty(option.Note)) button.Add(YanKUI.Text(option.Note, "ypc-option__note"));
                    _options.Add(YanKUI.Box("ypc-option", button));
                }
            }

            // ── Notices ──

            /// <summary>What there is to say about the target and the sources as a whole, the worst first.</summary>
            private List<Issue> Notices()
            {
                var notices = new List<Issue>();
                if (Target is SystemId target && Registry.Of(target)?.Check(s_types) is SystemStatus status && !status.CanWrite && status.Reason != null)
                    notices.Add(status.Reason);
                foreach (var issue in Choice.Issues)
                {
                    if (PageOf(issue) is Category page && page != _category) continue;
                    string text = PhysicsConverterText.Of(issue);
                    if (!notices.Exists(n => n.Level == issue.Level && PhysicsConverterText.Of(n) == text)) notices.Add(issue);
                }
                var levels = IssueText.Levels.ToList();
                return notices.OrderBy(n => levels.IndexOf(n.Level)).ToList();
            }

            private static Category? PageOf(Issue issue)
            {
                foreach (object argument in issue.Args)
                    if (argument is SystemId system) return ConversionChoice.CategoryOf(system);
                return s_noticePages.TryGetValue(issue.Key, out var page) ? page : (Category?)null;
            }

            private static string ShortOf(Issue issue) =>
                PhysicsConverterText.Of(s_shortTexts.TryGetValue(issue.Key, out var text) ? new Issue(issue.Level, text.key, text.english, issue.Args) : issue);

            /// <summary>A mark and a few words; the whole text is its tooltip, and it selects what it is about.</summary>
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
                YanKUI.Show(_notices, _notices.childCount > 0);
            }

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

            private void Open(SourceItem item)
            {
                if (item == null) return;
                _window._opened.Set(new[] { item }, !_window._opened.Contains(item));
                Lay();
            }

            private static void Select(SourceItem item)
            {
                if (item == null || !(ShownOf(item) is Component shown) || !shown) return;
                Selection.activeObject = shown.gameObject;
                EditorGUIUtility.PingObject(shown);
            }

            // ── Showing what is true now ──

            public void Refresh()
            {
                _details.Clear();
                foreach (var item in Choice.Of(_category)) _details.Add(item, DetailsOf(item));

                RefreshTarget();
                int ticked = Choice.Ticked(_category), possible = _details.Keys.Count(Choice.CanTick);
                _all.SetEnabled(possible > 0);
                _all.SetValueWithoutNotify(possible > 0 && ticked == possible);
                _all.showMixedValue = ticked > 0 && ticked < possible;
                YanKUI.SetText(_window._tabs.At(IsPhysics ? kPhysicsPage : kConstraintsPage), _details.Count > 0 ? Name + " " + _details.Count : Name);
                Lay();
            }

            /// <summary>The same items, whose objects may have other names.</summary>
            public void RefreshNames() => _list.Refresh();

            /// <summary>Every source above its items, which are in the order of the hierarchy.</summary>
            private void Lay()
            {
                _lines.Clear();
                _groups.Clear();
                _twins.Clear();
                foreach (var group in Choice.Of(_category).GroupBy(i => i.Root?.Root))
                {
                    if (group.Key != null)
                    {
                        _groups[group.Key] = group.ToList();
                        _lines.Add(ListLine.Group(group.Key));
                    }
                    foreach (var item in group)
                    {
                        _lines.Add(new ListLine { Kind = LineKind.Item, Item = item });
                        if (!_window._opened.Contains(item) || !_details.TryGetValue(item, out var details)) continue;
                        _lines.AddRange(ListLine.Inside(details.Issues.Titled().Concat(AnimationLines.Titled(details.Animations))));
                    }
                }
                foreach (var name in _groups.Keys.GroupBy(r => r.name).Where(g => g.Count() > 1)) _twins.Add(name.Key);

                YanKUI.Show(_bar, _details.Count > 0);
                YanKUI.Show(_list, _lines.Count > 0);
                YanKUI.Show(_empty, _lines.Count == 0);
                _emptyText.text = !_window.Alive.Any() ? L("ypcDrop", "Drop GameObjects or prefabs here")
                    : IsPhysics ? L("ypcNoPhysics", "No physics found") : L("ypcNoConstraints", "No constraints found");
                _list.Set(_lines);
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
                        foreach (var needed in NeededBy(plan, Choice.WholePlanOf(item))) issues.AddRange(needed.Issues);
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

            /// <summary>An element of a component that has several stands for a chain of its own, and is known by its first bone.</summary>
            private static UnityEngine.Object ShownOf(SourceItem item)
            {
                if (item.Element >= 0 && item.Model is ChainSet chains && chains.Chains.Count > 0 && chains.Chains[0].Root) return chains.Chains[0].Root;
                return item.Component;
            }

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
                foreach (var part in new VisualElement[] { view.Check, view.Thing, view.Path, view.System, view.Target, view.Reason, view.Count, view.Opener, view.Select }) view.Add(part);
                return view;
            }

            private void ShowLine(ItemView view, ListLine line)
            {
                bool group = line.Kind == LineKind.Group;
                view.EnableInClassList("ypc-item--group", group);
                YanKUI.Show(view.Count, group);
                YanKUI.Show(view.Opener, !group);
                YanKUI.Show(view.Select, !group);
                if (group) ShowGroup(view, line.Thing as GameObject);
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
                // In a narrow window the rows have no room for it.
                YanKUI.Show(view.System, true);
                view.System.text = view.System.tooltip = string.Join(", ", items.Select(i => InRow(SystemOf(i))).Distinct());
                int ticked = items.Count(Choice.IsTicked), possible = items.Count(Choice.CanTick);
                view.Check.SetEnabled(possible > 0);
                view.Check.SetValueWithoutNotify(possible > 0 && ticked == possible);
                view.Check.showMixedValue = ticked > 0 && ticked < possible;
                view.Thing.Set(root);
                view.Path.text = view.Path.tooltip = root != null && items.Count > 0 && _twins.Contains(root.name) ? WhereIs(items[0].Root) : string.Empty;
                view.Count.text = items.Count.ToString();
            }

            private void ShowItem(ItemView view, SourceItem item)
            {
                view.Item = item;
                view.Group = null;
                if (!_details.TryGetValue(item, out var details)) return;
                view.Check.SetEnabled(Choice.CanTick(item));
                view.Check.SetValueWithoutNotify(Choice.IsTicked(item));
                view.Check.showMixedValue = false;
                view.Thing.Set(ShownOf(item));
                view.Thing.tooltip = view.Path.tooltip = FullPathOf(item);
                view.Path.text = ParentPathOf(item);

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
                    int count = details.Issues.Count(s_marks[i]);
                    YanKUI.Show(view.Marks[i], count > 0);
                    YanKUI.Show(view.Counts[i], count > 0);
                    view.Counts[i].text = count.ToString();
                    if (count > 0) tips.Add(PhysicsConverterText.NameOf(s_marks[i]) + " " + count);
                }
                YanKUI.Show(view.Animations, details.Animations.Count > 0);
                if (details.Animations.Count > 0) tips.Add(L("ypcAnimations", "Animations that stop working") + " " + details.Animations.Count);
                view.Opener.tooltip = string.Join("\n", tips);
            }

            // ── Where things are ──

            /// <summary>The objects between the source's root and the item's object, which tell items of the same name apart.</summary>
            private static string ParentPathOf(SourceItem item)
            {
                var top = item.Root?.Root ? item.Root.Root.transform : null;
                if (!top || !(ShownOf(item) is Component shown) || !shown || shown.transform == top || !shown.transform.IsChildOf(top)) return string.Empty;
                var parent = shown.transform.parent;
                return parent == top ? string.Empty : PathOf(parent, top);
            }

            /// <summary>From the source's root down to the item's object.</summary>
            private static string FullPathOf(SourceItem item)
            {
                if (!(ShownOf(item) is Component shown) || !shown) return null;
                var top = item.Root?.Root ? item.Root.Root.transform : null;
                return top && shown.transform.IsChildOf(top) ? PathOf(shown.transform, top.parent) : shown.name;
            }

            /// <summary>Where a source is, to tell it from others of the same name: its file, or the objects above it.</summary>
            private static string WhereIs(SourceRoot root)
            {
                if (root == null || !root.Root) return string.Empty;
                if (root.Kind == SourceKind.PrefabAsset) return root.AssetPath;
                var parent = root.Root.transform.parent;
                return parent ? PathOf(parent, null) : string.Empty;
            }

            /// <summary>The names from below <paramref name="above"/> down to <paramref name="t"/>; from the top when it is null.</summary>
            private static string PathOf(Transform t, Transform above)
            {
                var names = new List<string>();
                for (; t && t != above; t = t.parent) names.Add(t.name);
                names.Reverse();
                return string.Join("/", names);
            }
        }
    }
}
