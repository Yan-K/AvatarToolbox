using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>The constraints of the VRChat SDK. They can move another object than their own, and any number of them can be on one object.</summary>
    public sealed class VrcConstraintAdapter : ConstraintAdapter
    {
        // Without the place of the first source there is no telling where any of them are.
        private static readonly string[] s_sources = { "Sources.source0.SourceTransform" };
        private static readonly string[] s_common =
        {
            "IsActive", "GlobalWeight", "Locked", "TargetTransform", "SolveInLocalSpace", "FreezeToWorld", "RebakeOffsetsWhenUnfrozen",
            "Sources.totalLength", "Sources.source0.Weight", "Sources.source0.ParentPositionOffset",
            "Sources.source0.ParentRotationOffset", "Sources.source15.SourceTransform", "Sources.overflowList",
        };

        public VrcConstraintAdapter() : base(SystemId.VrcConstraint, "VRChat Constraints", int.MaxValue)
        {
            Types = Kinds.Select(kind => new TypeSpec(NameOf(kind)) { Essential = s_sources, Expected = s_common.Concat(Names.Of(kind)).ToArray(), Optional = Names.Optional }).ToArray();
        }

        public override IReadOnlyList<TypeSpec> Types { get; }

        private static string NameOf(ConstraintKind kind) => "VRC.SDK3.Dynamics.Constraint.Components.VRC" + kind + "Constraint";

        // ── Reading ──

        protected override ConstraintKind ReadKind(Component component, Fields fields) => Kinds.First(kind => NameOf(kind) == component.GetType().FullName);

        protected override void ReadRest(ConstraintSpec model, Fields fields, ReadContext context)
        {
            model.Locked = fields.Bool(Names.Locked, Feature.ConstraintLock, true);
            ReadPlaces(model, fields, context);
            // The places after the last source keep what was in them before.
            fields.Ignore("Sources", "cachedExecutionGroupIndex", "latestValidExecutionGroupIndex");
        }

        // ── Writing ──

        protected override void WriteRest(ConstraintSpec spec, Writer writer) => WritePlaces(spec, writer);

        public override void Plan(SourceItem item, PlanContext context)
        {
            var model = (ConstraintSpec)item.Model;
            if (!CanAddTo(model.Host.transform, context)) return;

            var spec = ConstraintMath.Copy(model);
            FitKind(spec, context.Report);
            foreach (var issue in ConstraintChecks.All(spec, Id)) context.Report(issue);
            ReportUnlocked(model, context);
            // It decides about the order of components on different objects by itself.
            if (OnSameTarget(model, context).Any(other => other.model.Host != model.Host))
                context.Report(new Issue(IssueLevel.Approximate, "ypcOrder", "{0} may run these in a different order", Id));

            var type = context.TypeOf(NameOf(spec.Kind));
            var component = context.Ops.AddComponent(ObjectRef.To(model.Host), type);
            context.Drives(component, spec.Target, spec.Kind);
            Write(spec, component, context.Ops);
            context.Ops.Call(component, "ApplyConfigurationChanges");

            context.Handled(Feature.ConstraintTarget, Feature.LocalSpace, Feature.FreezeToWorld, Feature.RebakeOffsets, Feature.ConstraintLock);
            if (model.ExtraPositionOffset == Vector3.zero) context.Handled(Feature.ComponentOffset);
            if (TypeCheck.Missing(type, new[] { Names.Smoothing }).Count == 0) context.Handled(Feature.Smoothing);
        }
    }
}
