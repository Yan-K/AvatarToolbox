using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// The constraint of ImitatedPhysics: one type for all kinds. Some of its numbers mean something else than in Unity and VRChat,
    /// see <see cref="ConstraintMath.FromImitated"/> and <see cref="ConstraintMath.ToImitated"/>.
    /// </summary>
    public sealed class ImitatedConstraintAdapter : ConstraintAdapter
    {
        private const string kType = "ImitatedConstraint", kOnePass = "useUnityScaleOffset", kOrder = "executionOrder";

        public ImitatedConstraintAdapter() : base(SystemId.ImitatedConstraint, "ImitatedPhysics Constraints", int.MaxValue)
        {
            var common = new[]
            {
                "kind", Names.Target, Names.Active, Names.Weight, Names.LocalSpace, Names.FreezeToWorld, Names.RebakeOffsets, Names.Smoothing, kOrder,
                "sources", "sources.[].transform", "sources.[].weight", "sources.[].positionOffset", "sources.[].rotationOffset",
            };
            Types = new[] { new TypeSpec(kType) { Required = common.Concat(Kinds.SelectMany(Names.Of)).Distinct().ToArray(), Optional = Names.Optional } };
        }

        public override IReadOnlyList<TypeSpec> Types { get; }

        // ── Reading ──

        public override SourceModel Read(SourceItem item, ReadContext context)
        {
            var model = (ConstraintSpec)base.Read(item, context);
            ConstraintMath.FromImitated(model);
            return model;
        }

        protected override ConstraintKind ReadKind(Component component, Fields fields)
        {
            var kind = (ConstraintKind)fields.Int("kind", Feature.None);
            return Enum.IsDefined(typeof(ConstraintKind), kind) ? kind : throw new InvalidOperationException("Unknown kind of constraint: " + (int)kind);
        }

        protected override void ReadRest(ConstraintSpec model, Fields fields, ReadContext context)
        {
            // It uses the saved offsets whether it is locked or not.
            fields.Ignore(Names.Locked);
            // The scanner sorts by it and then counts anew.
            model.Order = fields.Int(kOrder, Feature.None);

            fields.Inactive(kOnePass);
            if (model.Kind == ConstraintKind.Scale) model.ScaleOffsetPasses = fields.Has(kOnePass) && fields.Bool(kOnePass, Feature.None) ? 1 : 2;
            if (model.Kind == ConstraintKind.Parent)
            {
                model.ExtraPositionOffset = fields.Vector(Names.PositionOffset, Feature.ComponentOffset, Vector3.zero);
                model.ExtraRotationOffset = fields.Vector(Names.RotationOffset, Feature.ComponentOffset, Vector3.zero);
            }

            int count = fields.Size("sources");
            for (int i = 0; i < count; i++)
            {
                string path = PathOf(i);
                var source = new SourceSpec
                {
                    Transform = fields.Reference<Transform>(path + ".transform", Feature.None),
                    Weight = ReadWeight(path + ".weight", fields, context),
                };
                if (model.Kind == ConstraintKind.Parent)
                {
                    source.PositionOffset = fields.Vector(path + ".positionOffset", Feature.None);
                    source.RotationOffset = fields.Vector(path + ".rotationOffset", Feature.None);
                }
                model.Sources.Add(source);
            }
        }

        private static string PathOf(int source) => "sources.Array.data[" + source + "]";

        // ── Writing ──

        protected override void WriteRest(ConstraintSpec spec, Writer writer)
        {
            writer.Set("kind", FieldValue.OfEnum((int)spec.Kind));
            writer.Set(kOrder, FieldValue.Of(spec.Order));
            // Off by default, and then it applies the scale offset twice.
            writer.Set(kOnePass, FieldValue.Of(true));
            writer.Set("sources", FieldValue.Size(spec.Sources.Count));
            for (int i = 0; i < spec.Sources.Count; i++)
            {
                string path = PathOf(i);
                writer.Set(path + ".transform", spec.Sources[i].Transform);
                writer.Set(path + ".weight", FieldValue.Of(spec.Sources[i].Weight));
                writer.SetPose(path + ".positionOffset", spec.Sources[i].PositionOffset);
                writer.SetPose(path + ".rotationOffset", spec.Sources[i].RotationOffset);
            }
        }

        public override void Plan(SourceItem item, PlanContext context)
        {
            var model = (ConstraintSpec)item.Model;
            if (!CanAddTo(model.Host.transform, context)) return;

            var type = context.TypeOf(kType);
            int passes = TypeCheck.Missing(type, new[] { kOnePass }).Count == 0 ? 1 : 2;
            var spec = ConstraintMath.Copy(model);
            if (passes > spec.ScaleOffsetPasses && (spec.ScaleOffset.x < 0f || spec.ScaleOffset.y < 0f || spec.ScaleOffset.z < 0f))
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNegativeScale", "A negative scale offset cannot be converted to {0}", Id));
                return;
            }

            foreach (var issue in ConstraintChecks.All(spec, Id)) context.Report(issue);
            ReportRunning(item, model, context);
            foreach (var source in ConstraintMath.ToImitated(spec, passes))
                context.Report(new Issue(IssueLevel.Warning, "ypcZeroScale", "{0} has a scale of 0, so its offset cannot be converted", source).About(source));
            if (spec.Sources.Count == 0 && spec.Active)
            {
                // It would go back to rest, where the others leave the object alone.
                spec.Active = false;
                context.Report(new Issue(IssueLevel.Warning, "ypcNoSources", "No sources, so it is turned off"));
            }
            spec.Order = FirstFreeOrder(model.Target, context) + OnSameTarget(model, context).TakeWhile(other => other.item != item).Count();

            var component = context.Ops.AddComponent(ObjectRef.To(model.Host), type);
            context.Drives(component, spec.Target, spec.Kind);
            Write(spec, component, context.Ops);

            context.Handled(Feature.ConstraintTarget, Feature.LocalSpace, Feature.FreezeToWorld, Feature.RebakeOffsets, Feature.Smoothing, Feature.ConstraintLock,
                Feature.ComponentOffset);
        }

        /// <summary>What is different about when it runs and what it can follow.</summary>
        private void ReportRunning(SourceItem item, ConstraintSpec model, PlanContext context)
        {
            context.ReportOnce(new Issue(IssueLevel.Note, "ypcPlayModeOnly", "{0} works in Play Mode only", Id));
            if (!model.Locked && model.Active)
                context.Report(new Issue(IssueLevel.Warning, "ypcUnlockedImitated", "Not locked: {0} always uses the saved offsets", Id));

            var animations = context.Animations;
            if (ConstraintNames.Of(model.System).Sources.Any(name => animations.Has(model.Host, item.Component.GetType(), name)))
                context.Report(new Issue(IssueLevel.Warning, "ypcSourceAnimated", "Its sources are animated. {0} cannot do this", Id));
            if (IsAnimated(model, animations))
                context.Report(new Issue(IssueLevel.Warning, "ypcAnimatedBone", "{0} is animated. The animation can replace the result", model.Target).About(model.Target));
            if (model.Kind != ConstraintKind.Parent) return;
            foreach (var source in model.Sources)
            {
                if (!source.Transform || source.PositionOffset == Vector3.zero) continue;
                for (var t = source.Transform; t; t = t.parent)
                {
                    if (!animations.Has(t.gameObject, typeof(Transform), "m_LocalScale")) continue;
                    context.Report(new Issue(IssueLevel.Warning, "ypcScaleAnimated", "The scale of {0} is animated, which also scales the offset", source.Transform).About(source.Transform));
                    break;
                }
            }
        }

        // The other systems write after the animation and win, this one loses.
        private static bool IsAnimated(ConstraintSpec model, AnimationIndex animations)
        {
            var target = model.Target;
            bool Has(string property) => animations.Has(target.gameObject, typeof(Transform), property);
            if (model.Kind == ConstraintKind.Scale) return Has("m_LocalScale");
            if (ConstraintMath.Moves(model.Kind) && Has("m_LocalPosition")) return true;
            if (ConstraintMath.Turns(model.Kind) && (Has("m_LocalRotation") || Has("localEulerAngles"))) return true;
            return target.GetComponentsInParent<Animator>(true)
                .Any(a => a.avatar && a.avatar.isHuman && a.avatar.humanDescription.human.Any(bone => bone.boneName == target.name));
        }

        /// <summary>The number after those that move the same object already. The order in their models is counted anew, so it reads the components.</summary>
        private static int FirstFreeOrder(Transform target, PlanContext context)
        {
            int first = 0;
            foreach (var existing in context.Existing)
            {
                if (!(existing.Model is ConstraintSpec model) || model.Target != target) continue;
                using (var fields = new SerializedObject(existing.Component)) first = Mathf.Max(first, fields.FindProperty(kOrder).intValue + 1);
            }
            return first;
        }
    }
}
