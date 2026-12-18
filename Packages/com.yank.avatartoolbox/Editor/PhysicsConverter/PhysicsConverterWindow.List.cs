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

        /// <summary>The inside of a row with an item.</summary>
        private sealed class ItemView : VisualElement
        {
            public SourceItem Item;
            public Toggle Check;
            public readonly YanKObject Thing = new YanKObject();
            public readonly Label System = YanKUI.Text(null, "ypc-item__system"), Target = YanKUI.Text(null, "ypc-item__target"), Reason = YanKUI.Text(null, "ypc-item__reason");
            public Button Opener, Select;
            public readonly MarkView[] Marks = new MarkView[s_marks.Length];
            public readonly Label[] Counts = new Label[s_marks.Length];
            public readonly MarkView Animations = new MarkView(ListMark.Animation);
        }

        /// <summary>The page of the physics or of the constraints: the target, and what was found.</summary>
        private sealed class ListPage
        {
            private readonly PhysicsConverterWindow _window;
            private readonly Category _category;
            private readonly Dictionary<SourceItem, Details> _details = new Dictionary<SourceItem, Details>();
            private readonly List<ListLine> _lines = new List<ListLine>();
            private readonly VisualElement _bar, _empty;
            private readonly Label _emptyText;
            private readonly Toggle _all;
            private readonly Button _target;
            private readonly LineList _list;

            public readonly VisualElement Root;

            public ListPage(PhysicsConverterWindow window, Category category)
            {
                _window = window;
                _category = category;
                _all = YanKUI.Check(null, false, on => Tick(Choice.Of(_category).Where(i => !on || Choice.CanTick(i)).ToList(), on), L("ypcSelectAll", "Select All"));
                _target = YanKUI.Opener(null, string.Empty, TargetMenu);
                _target.AddToClassList("ypc-target");
                _bar = YanKUI.Box("ypc-bar", YanKUI.Line(_all, _target));
                _list = new LineList(MakeItem, (view, line) => ShowItem((ItemView)view, line.Item));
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

            /// <summary>A menu has no tooltips, so a system that can't be picked says why in its place.</summary>
            private GenericMenu TargetMenu()
            {
                var menu = new GenericMenu();
                foreach (var adapter in Registry.Adapters)
                {
                    if (adapter.Category != _category) continue;
                    var id = adapter.Id;
                    var status = adapter.Check(s_types);
                    if (!status.CanWrite) menu.AddDisabledItem(YanKUI.Item(ReasonOf(adapter, status)));
                    // The one that is picked already is taken back, so that nothing on this page is converted.
                    else menu.AddItem(YanKUI.Item(adapter.DisplayName), Target == id, () => Pick(Target == id ? (SystemId?)null : id));
                }
                return menu;
            }

            private static string ReasonOf(ISystemAdapter adapter, SystemStatus status) =>
                status.Reason != null ? PhysicsConverterText.Of(status.Reason) : adapter.DisplayName;

            private void Pick(SystemId? target)
            {
                Target = target;
                _window.Say(null);
                _window.Replan();
            }

            private void RefreshTarget()
            {
                string tip = L("ypcTargetTooltip", "Convert to");
                bool problem = false;
                if (Target is SystemId target)
                {
                    YanKUI.SetText(_target, "→ " + IssueText.Name(target));
                    var adapter = Registry.Of(target);
                    var status = adapter?.Check(s_types);
                    problem = status != null && !status.CanWrite;
                    if (problem) tip = ReasonOf(adapter, status);
                }
                else YanKUI.SetText(_target, tip);
                _target.tooltip = tip;
                _target.EnableInClassList("ypc-target--none", Target == null);
                _target.EnableInClassList("ypc-target--problem", problem);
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

            private void Lay()
            {
                _lines.Clear();
                _lines.AddRange(new IssueLines(Choice.Issues, true).All);
                foreach (var item in Choice.Of(_category))
                {
                    _lines.Add(new ListLine { Kind = LineKind.Item, Item = item });
                    if (!_window._opened.Contains(item) || !_details.TryGetValue(item, out var details)) continue;
                    _lines.AddRange(ListLine.Inside(details.Issues.Titled().Concat(AnimationLines.Titled(details.Animations))));
                }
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

            /// <summary>The page says already that these are constraints.</summary>
            private static string InRow(string name)
            {
                const string kind = " Constraint";
                return name != null && name.EndsWith(kind, StringComparison.Ordinal) ? name.Substring(0, name.Length - kind.Length) : name;
            }

            private VisualElement MakeItem()
            {
                var view = new ItemView();
                view.Check = YanKUI.Check(null, false, on =>
                {
                    if (view.Item != null) Tick(new[] { view.Item }, on);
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
                foreach (var part in new VisualElement[] { view.Check, view.Thing, view.System, view.Target, view.Reason, view.Opener, view.Select }) view.Add(part);
                return view;
            }

            private void ShowItem(ItemView view, SourceItem item)
            {
                view.Item = item;
                if (!_details.TryGetValue(item, out var details)) return;
                view.Check.SetEnabled(Choice.CanTick(item));
                view.Check.SetValueWithoutNotify(Choice.IsTicked(item));
                view.Thing.Set(ShownOf(item));
                view.Thing.tooltip = PathOf(item);

                bool blocked = details.Reason != null && !details.IsDone;
                view.tooltip = details.IsDone ? details.Reason : null;
                view.EnableInClassList("ypc-item--done", details.IsDone);
                YanKUI.Show(view.System, !blocked);
                YanKUI.Show(view.Target, !blocked);
                YanKUI.Show(view.Reason, blocked);
                view.System.tooltip = SystemOf(item);
                view.System.text = InRow(view.System.tooltip);
                view.Target.tooltip = details.Target != null ? "→ " + details.Target : null;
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

            private static string PathOf(SourceItem item)
            {
                if (!(ShownOf(item) is Component shown) || !shown || !item.Root.Root) return null;
                string path = AnimationUtility.CalculateTransformPath(shown.transform, item.Root.Root.transform);
                return path.Length > 0 ? path : shown.name;
            }
        }
    }
}
