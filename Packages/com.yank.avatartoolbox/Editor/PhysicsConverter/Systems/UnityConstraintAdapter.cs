using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Unity's own constraints. They move the object they are on, always in world space, and an object can have only one of each kind:
    /// most of the work is to make the others fit into that.
    /// </summary>
    public sealed class UnityConstraintAdapter : ConstraintAdapter
    {
        private const string kObjectActive = "m_IsActive";

        private static readonly Type[] s_types =
        {
            typeof(ParentConstraint), typeof(PositionConstraint), typeof(RotationConstraint), typeof(ScaleConstraint), typeof(AimConstraint), typeof(LookAtConstraint),
        };

        public UnityConstraintAdapter() : base(SystemId.UnityConstraint, "Unity Constraints", 1) { }

        // No fields to check: the C# types of these don't have them.
        public override IReadOnlyList<TypeSpec> Types { get; } = Array.ConvertAll(s_types, type => new TypeSpec(type.FullName));

        public override SystemStatus Check(ITypeFinder types) => new SystemStatus { CanRead = true, CanWrite = true };

        private static Type TypeOf(ConstraintKind kind) => s_types[(int)kind];

        // ── Reading ──

        public override void Find(Component component, ScanContext context)
        {
            if (Array.IndexOf(s_types, component.GetType()) >= 0 && !IsColliderBinding(component)) context.Add(component);
        }

        // ImitatedPhysics keeps the bones of converted colliders in constraints that never run.
        private static bool IsColliderBinding(Component component)
        {
            if (!(component is ParentConstraint)) return false;
            for (var t = component.transform; t; t = t.parent)
                if (t.name == "Imitated Physics Collider Bindings" && !t.gameObject.activeSelf) return true;
            return false;
        }

        public override SourceModel Read(SourceItem item, ReadContext context)
        {
            var model = (ConstraintSpec)base.Read(item, context);
            // Unity stays within this range when it runs, the others go beyond the source.
            model.Weight = Mathf.Clamp01(model.Weight);
            return model;
        }

        protected override ConstraintKind ReadKind(Component component, Fields fields) => (ConstraintKind)Array.IndexOf(s_types, component.GetType());

        protected override void ReadRest(ConstraintSpec model, Fields fields, ReadContext context)
        {
            model.Locked = fields.Bool(Names.Locked, Feature.ConstraintLock, true);

            bool parent = model.Kind == ConstraintKind.Parent;
            int count = fields.Size("m_Sources"), positions = parent ? fields.Size("m_TranslationOffsets") : 0, rotations = parent ? fields.Size("m_RotationOffsets") : 0;
            int used = 0;
            for (int i = 0; i < count; i++)
            {
                string path = "m_Sources.Array.data[" + i + "]";
                var source = new SourceSpec
                {
                    Transform = fields.Reference<Transform>(path + ".sourceTransform", Feature.None),
                    Weight = ReadWeight(path + ".weight", fields, context),
                };
                model.Sources.Add(source);
                if (!parent || !source.Transform) continue;
                // Unity leaves out empty sources but not their offsets, so every source after one gets the offsets of an earlier place.
                if (used < positions) source.PositionOffset = fields.Vector("m_TranslationOffsets.Array.data[" + used + "]", Feature.None);
                if (used < rotations) source.RotationOffset = fields.Vector("m_RotationOffsets.Array.data[" + used + "]", Feature.None);
                used++;
            }
            if (parent && used > Mathf.Min(positions, rotations))
                context.Report(new Issue(IssueLevel.Warning, "ypcSourceLists", "The source lists have different lengths"));
        }

        // ── Writing ──

        protected override void WriteRest(ConstraintSpec spec, Writer writer)
        {
            bool parent = spec.Kind == ConstraintKind.Parent;
            // At the end, empty sources don't shift the offsets of others.
            var sources = parent ? spec.Sources.OrderBy(s => s.Transform ? 0 : 1).ToList() : spec.Sources;
            writer.Set("m_Sources", FieldValue.Size(sources.Count));
            for (int i = 0; i < sources.Count; i++)
            {
                writer.Set("m_Sources.Array.data[" + i + "].sourceTransform", sources[i].Transform);
                writer.Set("m_Sources.Array.data[" + i + "].weight", FieldValue.Of(sources[i].Weight));
            }
            if (!parent) return;
            writer.Set("m_TranslationOffsets", FieldValue.Size(sources.Count));
            writer.Set("m_RotationOffsets", FieldValue.Size(sources.Count));
            for (int i = 0; i < sources.Count; i++)
            {
                writer.SetPose("m_TranslationOffsets.Array.data[" + i + "]", sources[i].PositionOffset);
                writer.SetPose("m_RotationOffsets.Array.data[" + i + "]", sources[i].RotationOffset);
            }
        }

        public override void Plan(SourceItem item, PlanContext context)
        {
            var model = (ConstraintSpec)item.Model;
            if (!CanAddTo(model.Target, context)) return;

            var issues = new List<Issue>();
            var spec = Fit(model, issues.Add);
            if (spec == null)
            {
                issues.ForEach(context.Report);
                return;
            }
            var place = PlaceOf(item, model, context);
            if (place == null)
            {
                context.Report(IsTaken(model.Target, spec.Kind)
                    ? new Issue(IssueLevel.Error, "ypcTargetTaken", "{0} already has {1}", model.Target, spec.Kind).About(model.Target.GetComponent(TypeOf(spec.Kind)))
                    : new Issue(IssueLevel.Error, "ypcSameKind", "Unity allows one {0} on {1}", spec.Kind, model.Target).About(model.Target));
                return;
            }
            if (place.ReplacedBy != null)
            {
                context.Report(new Issue(IssueLevel.Warning, "ypcOverridden", "Not added: the next {0} on {1} always replaces its result", spec.Kind, model.Target)
                    .About(place.ReplacedBy.Component));
                // Nothing that it uses made a difference.
                context.Handled(model.Used.InUse.Keys.ToArray());
                return;
            }

            issues.ForEach(context.Report);
            if (place.AsParent)
            {
                context.Report(new Issue(IssueLevel.Note, "ypcAsParent", "Added as a Parent Constraint, because {0} already has a {1}", model.Target, spec.Kind));
                spec = ConstraintMath.AsParent(spec);
            }
            foreach (var issue in ConstraintChecks.All(spec, Id)) context.Report(issue);
            ReportUnlocked(model, context);
            ReportSurroundings(item, model, spec, context);

            var above = ObjectsAbove(model);
            spec.Enabled &= above.All(o => o.activeSelf);
            var component = context.Ops.AddComponent(ObjectRef.To(model.Target.gameObject), TypeOf(spec.Kind));
            context.Drives(component, model.Target, spec.Kind);
            Write(spec, component, context.Ops);

            if (model.Target.gameObject != model.Host)
            {
                context.Report(new Issue(IssueLevel.Note, "ypcMovedTo", "Added to {0}. Turning {1} off no longer stops it", model.Target, model.Host).About(model.Target));
                foreach (var o in above)
                    context.Breaks(new BrokenBinding { Object = o, Type = typeof(GameObject), Property = kObjectActive, Reason = BindingReason.HostNoLongerMatters, MovedTo = component.AsGameObject });
            }
            context.Handled(Feature.ConstraintTarget, Feature.LocalSpace, Feature.ConstraintLock);
            if (model.ExtraPositionOffset == Vector3.zero) context.Handled(Feature.ComponentOffset);
        }

        /// <summary>A copy that Unity can do, still of its own kind. Null when there is none; the reason is reported as an error.</summary>
        private ConstraintSpec Fit(ConstraintSpec model, Action<Issue> report)
        {
            if (float.IsNaN(model.Weight))
            {
                report(new Issue(IssueLevel.Error, "ypcNaN", "The weight is not a number. Unity Constraints cannot do this"));
                return null;
            }
            if (model.FreezeToWorld)
            {
                report(new Issue(IssueLevel.Error, "ypcFrozen", "Frozen to the world. Unity Constraints cannot do this") { Feature = Feature.FreezeToWorld });
                return null;
            }

            var spec = ConstraintMath.Copy(model);
            FitKind(spec, report);
            if (spec.SolveInLocalSpace && !FitSpace(spec, report)) return null;
            spec.Weight = Mathf.Clamp01(model.Weight);
            if (spec.Weight != model.Weight) report(new Issue(IssueLevel.Approximate, "ypcWeightRange", "Weight {0} becomes {1}", model.Weight, spec.Weight));
            return spec;
        }

        /// <summary>From local space to the world. False when that can't be done.</summary>
        private bool FitSpace(ConstraintSpec spec, Action<Issue> report)
        {
            var kind = spec.Kind;
            var strangers = ConstraintMath.ToWorld(spec, out bool approximate);
            if (strangers.Count > 0)
            {
                report(new Issue(IssueLevel.Error, "ypcLocalParents", "Solved in local space, and the sources are not under the same parent as {0}", spec.Target) { Feature = Feature.LocalSpace }
                    .About(strangers.ToArray<UnityEngine.Object>()));
                return false;
            }
            if (spec.Kind != kind) report(AsAim());
            var parent = spec.Target.parent;
            if (approximate)
                report(new Issue(IssueLevel.Approximate, "ypcLocalScale", "The offset is right for the current pose only, because {0} is scaled unevenly", parent).About(parent));
            if (spec.Kind == ConstraintKind.Aim && spec.WorldUp == WorldUp.ObjectUp && !spec.UpObject) report(ConstraintChecks.NoUp());
            // Weights that add up to less than 1 pull toward the origin, which is another point now.
            if (parent && ConstraintMath.IsPartial(spec, out float sum) && kind != ConstraintKind.Rotation && kind != ConstraintKind.Scale)
                report(ConstraintChecks.WeightSum(sum, Id));
            return true;
        }

        private static void ReportSurroundings(SourceItem item, ConstraintSpec model, ConstraintSpec spec, PlanContext context)
        {
            string freeze = ConstraintNames.Of(model.System).FreezeToWorld;
            if (freeze != null && context.Animations.Has(model.Host, item.Component.GetType(), freeze))
                context.Report(new Issue(IssueLevel.Warning, "ypcFreezeAnimated", "An animation freezes it to the world. That will not work any more"));

            foreach (var existing in context.Existing)
                if (existing.Model is ConstraintSpec other && other.Target == model.Target && IsSameProperty(other, spec))
                    context.Report(new Issue(IssueLevel.Warning, "ypcRunsAfter", "Runs after the {0} that is already on {1}", other.Kind, model.Target).About(existing.Component));

            for (var t = model.Target; t; t = t.parent)
            {
                if (!t.GetComponents<MonoBehaviour>().Any(c => c && c.GetType().Name == "VRCAvatarDescriptor")) continue;
                context.ReportOnce(new Issue(IssueLevel.Warning, "ypcMobile", "VRChat does not allow Unity Constraints on mobile avatars"));
                break;
            }
        }

        private static bool IsSameProperty(ConstraintSpec a, ConstraintSpec b) =>
            a.PositionAxes != Axes.None && b.PositionAxes != Axes.None || a.RotationAxes != Axes.None && b.RotationAxes != Axes.None
            || a.ScaleAxes != Axes.None && b.ScaleAxes != Axes.None;

        /// <summary>
        /// The objects that turn the original off but not its target: from its own object up to where both meet. Those further up turn
        /// off both, so whether they are active now says nothing about the constraint.
        /// </summary>
        private static List<GameObject> ObjectsAbove(ConstraintSpec model)
        {
            var above = new List<GameObject>();
            for (var t = model.Host.transform; t && !model.Target.IsChildOf(t); t = t.parent) above.Add(t.gameObject);
            return above;
        }

        // ── Several of a kind on one object ──

        /// <summary>Where one of several constraints goes.</summary>
        private sealed class Place
        {
            /// <summary>It becomes the Parent Constraint that nothing else needs.</summary>
            public bool AsParent;
            /// <summary>It goes nowhere: nothing is left of its result after this one.</summary>
            public SourceItem ReplacedBy;
        }

        private static bool IsTaken(Transform target, ConstraintKind kind) => target.GetComponent(TypeOf(kind));

        /// <summary>Null when there is no place left.</summary>
        private Place PlaceOf(SourceItem item, ConstraintSpec model, PlanContext context)
        {
            var places = OnSameTarget(model, context).Skip(1).Any()
                ? context.Shared((Id, model.Target), _ => Places(model.Target, OnSameTarget(model, context), context))
                : Places(model.Target, new[] { (item, model) }, context);
            return places.TryGetValue(item, out var place) ? place : null;
        }

        private Dictionary<SourceItem, Place> Places(Transform target, IEnumerable<(SourceItem item, ConstraintSpec model)> items, PlanContext context)
        {
            // What can't be converted stays as it is and needs no place.
            var wanted = new List<(SourceItem item, ConstraintSpec model, ConstraintSpec spec)>();
            foreach (var (item, model) in items)
            {
                var spec = Fit(model, issue => { });
                if (spec != null && !IsTaken(target, spec.Kind)) wanted.Add((item, model, spec));
            }

            var places = new Dictionary<SourceItem, Place>();
            bool parentIsFree = !IsTaken(target, ConstraintKind.Parent) && !wanted.Exists(w => w.spec.Kind == ConstraintKind.Parent);
            foreach (var kind in wanted.GroupBy(w => w.spec.Kind))
            {
                var all = kind.ToList();
                int first = Mathf.Max(0, all.FindLastIndex(w => ReplacesAll(w.item, w.model, w.spec, context)));
                for (int i = 0; i < first; i++) places.Add(all[i].item, new Place { ReplacedBy = all[first].item });
                places.Add(all[all.Count - 1].item, new Place());
                for (int i = all.Count - 2; i >= first && parentIsFree; i--)
                {
                    if (ConstraintMath.AsParent(all[i].spec) == null) continue;
                    places.Add(all[i].item, new Place { AsParent = true });
                    parentIsFree = false;
                }
            }
            return places;
        }

        /// <summary>Whether nothing is ever left of what the ones before it did.</summary>
        private static bool ReplacesAll(SourceItem item, ConstraintSpec model, ConstraintSpec spec, PlanContext context)
        {
            var above = ObjectsAbove(model);
            bool now = spec.Enabled && spec.Active && spec.Weight == 1f && spec.Smoothing == 0f && above.All(o => o.activeSelf)
                && (!ConstraintMath.Moves(spec.Kind) || spec.PositionAxes == Axes.All)
                && (!ConstraintMath.Turns(spec.Kind) || spec.RotationAxes == Axes.All)
                && (spec.Kind != ConstraintKind.Scale || spec.ScaleAxes == Axes.All)
                && ConstraintMath.WeightSum(spec) > 0f;
            return now && !context.Animations.Has(model.Host, item.Component.GetType())
                && !above.Exists(o => context.Animations.Has(o, typeof(GameObject), kObjectActive));
        }
    }
}
