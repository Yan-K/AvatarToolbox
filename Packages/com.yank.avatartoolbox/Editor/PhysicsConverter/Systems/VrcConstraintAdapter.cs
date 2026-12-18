using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>The constraints of the VRChat SDK. They can move another object than their own, and any number of them can be on one object.</summary>
    public sealed class VrcConstraintAdapter : ConstraintAdapter
    {
        // The list of sources is a struct with this many places, and a list for the rest.
        private const int kPlaces = 16;

        private static readonly string[] s_common =
        {
            "IsActive", "GlobalWeight", "Locked", "TargetTransform", "SolveInLocalSpace", "FreezeToWorld", "RebakeOffsetsWhenUnfrozen",
            "Sources.totalLength", "Sources.source0.SourceTransform", "Sources.source0.Weight", "Sources.source0.ParentPositionOffset",
            "Sources.source0.ParentRotationOffset", "Sources.source15.SourceTransform", "Sources.overflowList",
        };

        public VrcConstraintAdapter() : base(SystemId.VrcConstraint, "VRChat Constraints", int.MaxValue)
        {
            Types = Kinds.Select(kind => new TypeSpec(NameOf(kind)) { Required = s_common.Concat(Names.Of(kind)).ToArray(), Optional = Names.Optional }).ToArray();
        }

        public override IReadOnlyList<TypeSpec> Types { get; }

        private static string NameOf(ConstraintKind kind) => "VRC.SDK3.Dynamics.Constraint.Components.VRC" + kind + "Constraint";

        // ── Reading ──

        protected override ConstraintKind ReadKind(Component component, Fields fields) => Kinds.First(kind => NameOf(kind) == component.GetType().FullName);

        protected override void ReadRest(ConstraintSpec model, Fields fields, ReadContext context)
        {
            model.Locked = fields.Bool(Names.Locked, Feature.ConstraintLock, true);

            int count = Mathf.Max(0, fields.Int("Sources.totalLength", Feature.None));
            int known = Mathf.Min(count, kPlaces + fields.Size("Sources.overflowList"));
            if (known < count) context.Report(new Issue(IssueLevel.Warning, "ypcSourceLists", "The source lists have different lengths"));
            for (int i = 0; i < known; i++)
            {
                string path = PathOf(i);
                var source = new SourceSpec
                {
                    Transform = fields.Reference<Transform>(path + ".SourceTransform", Feature.None),
                    Weight = ReadWeight(path + ".Weight", fields, context),
                };
                if (model.Kind == ConstraintKind.Parent)
                {
                    source.PositionOffset = fields.Vector(path + ".ParentPositionOffset", Feature.None);
                    source.RotationOffset = fields.Vector(path + ".ParentRotationOffset", Feature.None);
                }
                model.Sources.Add(source);
            }
            // The places after the last source keep what was in them before.
            fields.Ignore("Sources", "cachedExecutionGroupIndex", "latestValidExecutionGroupIndex");
        }

        private static string PathOf(int source) =>
            source < kPlaces ? "Sources.source" + source : "Sources.overflowList.Array.data[" + (source - kPlaces) + "]";

        // ── Writing ──

        protected override void WriteRest(ConstraintSpec spec, Writer writer)
        {
            if (spec.Sources.Count > kPlaces) writer.Set("Sources.overflowList", FieldValue.Size(spec.Sources.Count - kPlaces));
            for (int i = 0; i < spec.Sources.Count; i++)
            {
                string path = PathOf(i);
                writer.Set(path + ".SourceTransform", spec.Sources[i].Transform);
                writer.Set(path + ".Weight", FieldValue.Of(spec.Sources[i].Weight));
                writer.SetPose(path + ".ParentPositionOffset", spec.Sources[i].PositionOffset);
                writer.SetPose(path + ".ParentRotationOffset", spec.Sources[i].RotationOffset);
            }
            writer.Set("Sources.totalLength", FieldValue.Of(spec.Sources.Count));
        }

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
