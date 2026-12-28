using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Carries out a plan, reads back what it wrote, and puts everything back when that is not the same.</summary>
    public sealed class Applier
    {
        private readonly Func<PlanSession, IApplyTarget> _targets;

        /// <param name="targets">Asked once for every attempt. Null = <see cref="AssetTarget"/> for files and <see cref="SceneTarget"/> for the rest.</param>
        public Applier(Func<PlanSession, IApplyTarget> targets = null)
        {
            _targets = targets ?? (session => session.IsAsset ? (IApplyTarget)new AssetTarget(session) : new SceneTarget(session));
        }

        /// <param name="rebuild">Plans again with the items that are left after one failed, as <see cref="Planner.Build"/> with the same scan does.</param>
        public Report Apply(ConversionPlan plan, Func<ConversionRequest, ConversionPlan> rebuild)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (rebuild == null) throw new ArgumentNullException(nameof(rebuild));

            var report = new Report { Time = DateTime.Now, Request = plan.Request };
            var reason = WhyNotNow();
            if (reason != null)
            {
                report.Issues.Add(reason);
                return report;
            }
            foreach (var issue in plan.Issues) Issue.Add(report.Issues, issue.Copy());
            foreach (var item in plan.Items)
            {
                if (item.Source == null) continue;
                var entry = new ReportItem { Source = item.Source, Target = item.Target };
                report.Items.Add(entry);
                if (item.Blocked) Finish(entry, item, ItemResult.Skipped);
            }
            for (int i = 0; i < plan.Sessions.Count; i++) ApplySession(plan, i, rebuild, report);
            return report;
        }

        /// <summary>
        /// After a conversion with <see cref="ConvertOptions.AddWhatItNeeds"/>: adds what the targets need in the open scenes and
        /// lack, and says so in the report. <paramref name="group"/>: the Undo group from just before the conversion, which then takes
        /// all of it, so that one Undo takes back both.
        /// </summary>
        public static void AddToScenes(Report report, IReadOnlyList<ISystemAdapter> adapters, ITypeFinder types, int group)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            bool added = false;
            foreach (var target in report.Items.Where(i => i.Result == ItemResult.Converted).GroupBy(i => i.Target))
            {
                if (!(adapters.FirstOrDefault(a => a.Id == target.Key) is ISceneCheck check)) continue;
                foreach (var component in check.AddToScenes(target.Select(i => i.Source.Root).Distinct().ToList(), types))
                {
                    added = true;
                    var issue = new Issue(IssueLevel.Note, "ypcAddedToScene", "Added {0} to the scene", component.gameObject);
                    issue.Objects.Add(component.gameObject);
                    Issue.Add(report.Issues, issue);
                }
            }
            if (!added) return;
            // Named before collapsing: on 2022.3, naming it after leaves an empty step on top, and the first Undo takes only that.
            Undo.SetCurrentGroupName(SceneTarget.UndoName);
            Undo.CollapseUndoOperations(group);
            Undo.IncrementCurrentGroup();
        }

        private static Issue WhyNotNow()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return new Issue(IssueLevel.Error, "ypcPlaying", "Leave Play Mode");
            if (AnimationMode.InAnimationMode()) return new Issue(IssueLevel.Error, "ypcPreviewing", "Stop the animation preview");
            return EditorApplication.isCompiling ? new Issue(IssueLevel.Error, "ypcCompiling", "Wait until scripts are compiled") : null;
        }

        private static void Finish(ReportItem entry, PlanItem item, ItemResult result, IEnumerable<Issue> more = null)
        {
            entry.Result = result;
            entry.Issues.Clear();
            foreach (var issue in item.Issues.Concat(more ?? Enumerable.Empty<Issue>())) Issue.Add(entry.Issues, issue.Copy());
        }

        private void ApplySession(ConversionPlan plan, int session, Func<ConversionRequest, ConversionPlan> rebuild, Report report)
        {
            ReportItem EntryOf(SourceItem source) => report.Items.Find(i => i.Source == source);
            while (true)
            {
                var items = plan.Items.FindAll(i => i.Session == session && i.Source != null && !i.Blocked);
                if (items.Count == 0) return;
                var run = new ApplyRun(plan, session, _targets(plan.Sessions[session]));
                bool done = run.Go();
                report.NewAssets.AddRange(run.NewFiles);
                if (done)
                {
                    foreach (var skipped in run.Skipped) TypeCheck.AddSkipped(report.Issues, skipped);
                    foreach (var converted in run.Entries.Where(e => e.Item.Source != null))
                    {
                        var entry = EntryOf(converted.Item.Source);
                        Finish(entry, converted.Item, ItemResult.Converted, converted.Issues);
                        entry.Created.AddRange(run.CreatedFor(converted));
                        entry.Animations.AddRange(converted.Item.Animations);
                    }
                    return;
                }

                var left = new List<PlanItem>();
                foreach (var entry in run.Entries.Where(e => e.Item.Source != null))
                    if (entry.Failed || run.Broken != null) Finish(EntryOf(entry.Item.Source), entry.Item, ItemResult.Failed, run.Broken != null ? entry.Issues.Append(run.Broken) : entry.Issues);
                    else left.Add(entry.Item);
                if (left.Count == 0) return;

                // Not the same plan without the operations of those that failed: what others leave out, share and retire changes too.
                ConversionPlan next = null;
                Issue why = null;
                try
                {
                    if (left.Count < items.Count) next = rebuild(RequestFor(plan.Request, left));
                }
                catch (Exception e) { why = Scanner.Unexpected(e); }

                foreach (var item in left)
                {
                    var again = next?.Items.Find(i => i.Source == item.Source);
                    if (again != null && again.Blocked) Finish(EntryOf(item.Source), again, ItemResult.Skipped);
                    else if (again == null) Finish(EntryOf(item.Source), item, ItemResult.Failed, why != null ? new[] { why } : null);
                }
                var first = next?.Items.Find(i => i.Source != null);
                if (first == null) return;
                foreach (var issue in next.Issues) Issue.Add(report.Issues, issue.Copy());
                plan = next;
                session = first.Session;
            }
        }

        private static ConversionRequest RequestFor(ConversionRequest request, List<PlanItem> items)
        {
            var next = new ConversionRequest { PhysicsTarget = request.PhysicsTarget, ConstraintTarget = request.ConstraintTarget, Originals = request.Originals, Options = request.Options };
            next.Selected.AddRange(items.Select(i => i.Source));
            next.Merged.AddRange(request.Merged);
            return next;
        }

        // ── Curves ──

        /// <summary>
        /// Gives every serialized curve field an AnimationCurve of its own. Fields of a new component can all refer to the same
        /// one, which can even be a static one of its type. Unity writes into the one that is there, so they would all get the last
        /// curve that is written, and so would every component that is added later.
        /// </summary>
        public static void SeparateCurves(object component)
        {
            if (component != null) Separate(component, new HashSet<object>(new ByReference()));
        }

        private sealed class ByReference : IEqualityComparer<object>
        {
            bool IEqualityComparer<object>.Equals(object a, object b) => ReferenceEquals(a, b);
            int IEqualityComparer<object>.GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        private static void Separate(object owner, HashSet<object> seen)
        {
            const BindingFlags own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            if (!owner.GetType().IsValueType && !seen.Add(owner)) return;
            for (var type = owner.GetType(); type != null && type != typeof(object); type = type.BaseType)
                foreach (var field in type.GetFields(own))
                {
                    if (!IsSerialized(field) || !CanHoldCurves(field.FieldType, field.IsDefined(typeof(SerializeReference), false))) continue;
                    var value = field.GetValue(owner);
                    if (value == null) continue;
                    var separate = Separated(value, seen);
                    // A struct comes out as a copy, which has to go back in to have any effect.
                    if (!ReferenceEquals(separate, value) || value.GetType().IsValueType) field.SetValue(owner, separate);
                }
        }

        private static object Separated(object value, HashSet<object> seen)
        {
            if (value is AnimationCurve curve) return CurveParam.Clone(curve);
            if (value.GetType().IsArray || value.GetType().IsGenericType && value.GetType().GetGenericTypeDefinition() == typeof(List<>))
            {
                var list = (IList)value;
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null) list[i] = Separated(list[i], seen);
                return value;
            }
            Separate(value, seen);
            return value;
        }

        private static bool IsSerialized(FieldInfo field) =>
            (field.Attributes & (FieldAttributes.NotSerialized | FieldAttributes.InitOnly)) == 0
            && (field.IsPublic || field.IsDefined(typeof(SerializeField), false) || field.IsDefined(typeof(SerializeReference), false));

        /// <param name="byReference">The field can have any type then, also one that could not be saved otherwise.</param>
        private static bool CanHoldCurves(Type type, bool byReference)
        {
            if (type == typeof(AnimationCurve)) return true;
            if (type.IsArray) return type.GetArrayRank() == 1 && CanHoldCurves(type.GetElementType(), byReference);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>)) return CanHoldCurves(type.GetGenericArguments()[0], byReference);
            // The types of .NET and the basic ones of Unity have no curves inside.
            return (type.IsSerializable || byReference) && !type.IsPrimitive && !type.IsEnum
                && !typeof(UnityEngine.Object).IsAssignableFrom(type) && !typeof(Delegate).IsAssignableFrom(type)
                && type.Assembly != typeof(object).Assembly && type.Assembly != typeof(Vector3).Assembly;
        }
    }
}
