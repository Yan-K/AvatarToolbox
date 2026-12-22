using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// What the constraint systems have in common: the same fields under other names. Models hold what the numbers mean in Unity and
    /// VRChat; only the adapter of ImitatedConstraint converts.
    /// </summary>
    public abstract class ConstraintAdapter : IConstraintAdapter
    {
        /// <summary>The kinds, in the order of <see cref="ConstraintKind"/>.</summary>
        protected static readonly ConstraintKind[] Kinds = (ConstraintKind[])Enum.GetValues(typeof(ConstraintKind));

        /// <summary>
        /// The same for every version of a system, but for one that has renamed fields: that sets those of the component being read
        /// or of the type being added, one at a time.
        /// </summary>
        protected ConstraintNames Names { get; set; }

        /// <param name="names">For a system other than Unity, VRChat and ImitatedConstraint; null for those.</param>
        protected ConstraintAdapter(SystemId id, string displayName, int maxPerTarget, ConstraintNames names = null)
        {
            Id = id;
            DisplayName = displayName;
            MaxPerTarget = maxPerTarget;
            if (names != null) ConstraintNames.Add(id, names);
            Names = ConstraintNames.Of(id);
        }

        public SystemId Id { get; }
        public Category Category => Category.Constraint;
        public string DisplayName { get; }
        public int MaxPerTarget { get; }
        public abstract IReadOnlyList<TypeSpec> Types { get; }

        public virtual SystemStatus Check(ITypeFinder types) => TypeCheck.Status(types, Id, Types);

        public virtual void Find(Component component, ScanContext context)
        {
            string name = component.GetType().FullName;
            if (Types.Any(type => type.FullName == name)) context.Add(component);
        }

        public void Retire(SourceItem item, OriginalMode mode, PlanContext context)
        {
            var original = ObjectRef.To(item.Component);
            if (mode == OriginalMode.Delete) context.Ops.Remove(original);
            else context.Ops.SetEnabled(original, false);
        }

        // ── Reading ──

        public virtual SourceModel Read(SourceItem item, ReadContext context)
        {
            var component = item.Component;
            var model = new ConstraintSpec { System = Id, Host = component.gameObject, Target = component.transform };
            using (var fields = context.Open(component, model.Used))
            {
                model.Kind = ReadKind(component, fields);
                model.Enabled = fields.Bool("m_Enabled", Feature.None);
                model.Active = fields.Bool(Names.Active, Feature.None);
                model.Weight = fields.Float(Names.Weight, Feature.None);
                if (Names.Target != null) ReadTarget(model, fields);
                ReadFields(model, fields);
                ReadRest(model, fields, context);
            }
            if ((model.PositionAxes | model.RotationAxes | model.ScaleAxes) == Axes.None)
                context.Report(new Issue(IssueLevel.Warning, "ypcNoAxes", "No axes are on, so it does nothing"));
            return model;
        }

        protected abstract ConstraintKind ReadKind(Component component, Fields fields);
        /// <summary>The lock, the sources and all that only this system has.</summary>
        protected abstract void ReadRest(ConstraintSpec model, Fields fields, ReadContext context);

        private void ReadTarget(ConstraintSpec model, Fields fields)
        {
            var target = fields.Reference<Transform>(Names.Target, Feature.None);
            if (target && target != model.Target)
            {
                model.Target = target;
                model.Used.Add(Feature.ConstraintTarget, Names.Target);
            }
            model.SolveInLocalSpace = fields.Bool(Names.LocalSpace, Feature.LocalSpace, false);
            model.FreezeToWorld = fields.Bool(Names.FreezeToWorld, Feature.FreezeToWorld, false);
            model.RebakeOffsetsWhenUnfrozen = fields.Bool(Names.RebakeOffsets, Feature.RebakeOffsets, false);
            if (fields.Has(Names.Smoothing)) model.Smoothing = fields.Float(Names.Smoothing, Feature.Smoothing, 0f);
        }

        private void ReadFields(ConstraintSpec model, Fields fields)
        {
            if (Names.OneType)
                foreach (var kind in Kinds) fields.Inactive(Names.Of(kind).ToArray());

            var own = model.Kind;
            if (ConstraintMath.Moves(own))
            {
                model.PositionAtRest = fields.Vector(Names.PositionAtRest, Feature.None);
                model.PositionAxes = ReadAxes(Names.PositionAxes, fields);
            }
            if (own == ConstraintKind.Position) model.PositionOffset = fields.Vector(Names.PositionOffset, Feature.None);
            if (ConstraintMath.Turns(own))
            {
                model.RotationAtRest = fields.Vector(Names.RotationAtRest, Feature.None);
                model.RotationAxes = own == ConstraintKind.LookAt && !Names.LookAtHasAxes ? Axes.All : ReadAxes(Names.RotationAxes, fields);
                if (own != ConstraintKind.Parent) model.RotationOffset = fields.Vector(Names.RotationOffset, Feature.None);
            }
            if (own == ConstraintKind.Scale)
            {
                model.ScaleAtRest = fields.Vector(Names.ScaleAtRest, Feature.None);
                model.ScaleAxes = ReadAxes(Names.ScaleAxes, fields);
                model.ScaleOffset = fields.Vector(Names.ScaleOffset, Feature.None);
            }
            if (own == ConstraintKind.Aim)
            {
                model.AimAxis = fields.Vector(Names.AimAxis, Feature.None);
                model.UpAxis = fields.Vector(Names.UpAxis, Feature.None);
                model.WorldUp = (WorldUp)fields.Int(Names.WorldUp, Feature.None);
                model.WorldUpVector = fields.Vector(Names.WorldUpVector, Feature.None);
            }
            if (own == ConstraintKind.LookAt)
            {
                model.UseUpObject = fields.Bool(Names.UseUpObject, Feature.None);
                model.Roll = fields.Float(Names.Roll, Feature.None);
            }
            if (own == ConstraintKind.Aim || own == ConstraintKind.LookAt) model.UpObject = fields.Reference<Transform>(Names.UpObject, Feature.None);
        }

        private Axes ReadAxes(string name, Fields fields)
        {
            if (Names.OneType) return (Axes)fields.Int(name, Feature.None) & Axes.All;
            var switches = Names.Switches(name);
            return (fields.Bool(switches[0], Feature.None) ? Axes.X : Axes.None)
                | (fields.Bool(switches[1], Feature.None) ? Axes.Y : Axes.None)
                | (fields.Bool(switches[2], Feature.None) ? Axes.Z : Axes.None);
        }

        protected static float ReadWeight(string path, Fields fields, ReadContext context)
        {
            float weight = fields.Float(path, Feature.None);
            if (!float.IsNaN(weight) && !float.IsInfinity(weight)) return weight;
            var issue = new Issue(IssueLevel.Warning, "ypcBadWeight", "A source weight is not a number. Uses 0");
            issue.Fields.Add(path);
            context.Report(issue);
            return 0f;
        }

        /// <summary>The sources from <see cref="ConstraintNames.Places"/>.</summary>
        protected void ReadPlaces(ConstraintSpec model, Fields fields, ReadContext context)
        {
            var places = Names.Places;
            int count = Mathf.Max(0, fields.Int(places.Count, Feature.None)), inPlaces = Mathf.Min(count, places.Size), known;
            if (places.CountsAll)
            {
                known = Mathf.Min(count, places.Size + fields.Size(places.More));
                if (known < count) context.Report(new Issue(IssueLevel.Warning, "ypcSourceLists", "The source lists have different lengths"));
            }
            else known = inPlaces + fields.Size(places.More);

            for (int i = 0; i < known; i++)
            {
                string path = places.PathOf(i, inPlaces);
                var source = new SourceSpec
                {
                    Transform = fields.Reference<Transform>(path + "." + places.Transform, Feature.None),
                    Weight = ReadWeight(path + "." + places.Weight, fields, context),
                };
                if (model.Kind == ConstraintKind.Parent)
                {
                    source.PositionOffset = fields.Vector(path + "." + places.PositionOffset, Feature.None);
                    source.RotationOffset = fields.Vector(path + "." + places.RotationOffset, Feature.None);
                }
                model.Sources.Add(source);
            }
        }

        // ── Writing ──

        public abstract void Plan(SourceItem item, PlanContext context);

        /// <summary>Writes every field of a new component. <paramref name="spec"/> has the numbers of this system by now.</summary>
        public void Write(ConstraintSpec spec, ObjectRef component, OpWriter ops)
        {
            var writer = new Writer(component, ops, Names.Optional, spec.Locked || !spec.Active);
            ops.SetEnabled(component, spec.Enabled);
            // One that is active and not locked takes its offsets from the current pose, so lock it first and start it last.
            writer.Set(Names.Locked, FieldValue.Of(true));
            writer.Set(Names.Weight, FieldValue.Of(spec.Weight));
            if (Names.Target != null)
            {
                writer.Set(Names.Target, spec.Target.gameObject == spec.Host ? null : spec.Target);
                writer.Set(Names.LocalSpace, FieldValue.Of(spec.SolveInLocalSpace));
                writer.Set(Names.FreezeToWorld, FieldValue.Of(spec.FreezeToWorld));
                writer.Set(Names.RebakeOffsets, FieldValue.Of(spec.RebakeOffsetsWhenUnfrozen));
                writer.Set(Names.Smoothing, FieldValue.Of(spec.Smoothing));
            }
            WriteFields(spec, writer);
            WriteRest(spec, writer);
            writer.Set(Names.Active, FieldValue.Of(spec.Active));
            if (!spec.Locked) ops.Set(component, Names.Locked, FieldValue.Of(false), phase: Phase.Finish);
        }

        /// <summary>The sources and all that only this system has.</summary>
        protected abstract void WriteRest(ConstraintSpec spec, Writer writer);

        private void WriteFields(ConstraintSpec spec, Writer writer)
        {
            bool all = Names.OneType, aim = spec.Kind == ConstraintKind.Aim, look = spec.Kind == ConstraintKind.LookAt;
            if (all || ConstraintMath.Moves(spec.Kind))
            {
                writer.SetPose(Names.PositionAtRest, spec.PositionAtRest);
                WriteAxes(Names.PositionAxes, spec.PositionAxes, writer);
            }
            if (all || spec.Kind == ConstraintKind.Position) writer.SetPose(Names.PositionOffset, spec.PositionOffset);
            if (all || ConstraintMath.Turns(spec.Kind)) writer.SetPose(Names.RotationAtRest, spec.RotationAtRest);
            if (all || ConstraintMath.Turns(spec.Kind) && (!look || Names.LookAtHasAxes)) WriteAxes(Names.RotationAxes, spec.RotationAxes, writer);
            if (all || ConstraintMath.Turns(spec.Kind) && spec.Kind != ConstraintKind.Parent) writer.SetPose(Names.RotationOffset, spec.RotationOffset);
            if (all || spec.Kind == ConstraintKind.Scale)
            {
                writer.SetPose(Names.ScaleAtRest, spec.ScaleAtRest);
                WriteAxes(Names.ScaleAxes, spec.ScaleAxes, writer);
                writer.SetPose(Names.ScaleOffset, spec.ScaleOffset);
            }
            if (all || aim)
            {
                writer.Set(Names.AimAxis, FieldValue.Of(spec.AimAxis));
                writer.Set(Names.UpAxis, FieldValue.Of(spec.UpAxis));
                writer.Set(Names.WorldUp, FieldValue.OfEnum((int)spec.WorldUp));
                writer.Set(Names.WorldUpVector, FieldValue.Of(spec.WorldUpVector));
            }
            if (all || look)
            {
                writer.Set(Names.UseUpObject, FieldValue.Of(spec.UseUpObject));
                writer.Set(Names.Roll, FieldValue.Of(spec.Roll));
            }
            if (all || aim || look) writer.Set(Names.UpObject, spec.UpObject);
        }

        private void WriteAxes(string name, Axes axes, Writer writer)
        {
            if (Names.OneType)
            {
                writer.Set(name, FieldValue.OfEnum((int)axes));
                return;
            }
            var switches = Names.Switches(name);
            writer.Set(switches[0], FieldValue.Of((axes & Axes.X) != 0));
            writer.Set(switches[1], FieldValue.Of((axes & Axes.Y) != 0));
            writer.Set(switches[2], FieldValue.Of((axes & Axes.Z) != 0));
        }

        /// <summary>The sources into <see cref="ConstraintNames.Places"/>.</summary>
        protected void WritePlaces(ConstraintSpec spec, Writer writer)
        {
            var places = Names.Places;
            int count = spec.Sources.Count, inPlaces = Mathf.Min(count, places.Size);
            if (!places.CountsAll) writer.Set(places.More, FieldValue.Size(count - inPlaces));
            else if (count > places.Size) writer.Set(places.More, FieldValue.Size(count - places.Size));
            for (int i = 0; i < count; i++)
            {
                string path = places.PathOf(i, inPlaces);
                writer.Set(path + "." + places.Transform, spec.Sources[i].Transform);
                writer.Set(path + "." + places.Weight, FieldValue.Of(spec.Sources[i].Weight));
                writer.SetPose(path + "." + places.PositionOffset, spec.Sources[i].PositionOffset);
                writer.SetPose(path + "." + places.RotationOffset, spec.Sources[i].RotationOffset);
            }
            writer.Set(places.Count, FieldValue.Of(places.CountsAll ? count : inPlaces));
        }

        /// <summary>Writes the fields of one new component.</summary>
        protected sealed class Writer
        {
            private readonly ObjectRef _component;
            private readonly OpWriter _ops;
            private readonly string[] _optional;
            private readonly bool _keepsPose;

            /// <param name="keepsPose">Rest and offsets stay as they are written.</param>
            public Writer(ObjectRef component, OpWriter ops, string[] optional, bool keepsPose)
            {
                _component = component;
                _ops = ops;
                _optional = optional;
                _keepsPose = keepsPose;
            }

            public void Set(string path, FieldValue value) => _ops.Set(_component, path, value, Array.IndexOf(_optional, path) >= 0);
            public void Set(string path, Transform value) => Set(path, FieldValue.Of(ObjectRef.To(value)));
            /// <summary>For rest and offsets.</summary>
            public void SetPose(string path, Vector3 value) => _ops.Set(_component, path, FieldValue.Of(value), verify: _keepsPose);
        }

        // ── Planning ──

        /// <summary>Whether a component can be added to the object. Reports it when not.</summary>
        protected static bool CanAddTo(Transform t, PlanContext context)
        {
            if (context.CanWrite(t)) return true;
            context.Report(new Issue(IssueLevel.Error, "ypcTargetOutside", "{0} is outside the converted object", t).About(t));
            return false;
        }

        /// <summary>For the two systems in which a Look At turns around all axes and a Parent has no offset of its own.</summary>
        protected void FitKind(ConstraintSpec spec, Action<Issue> report)
        {
            if (spec.Kind == ConstraintKind.LookAt && spec.RotationAxes != Axes.All)
            {
                ConstraintMath.LookAtToAim(spec);
                report(AsAim());
            }
            if (spec.ExtraPositionOffset != Vector3.zero)
                report(new Issue(IssueLevel.Lost, "ypcComponentOffset", "{0} has no position offset for the whole constraint", Id) { Feature = Feature.ComponentOffset });
            spec.ExtraPositionOffset = Vector3.zero;
            ConstraintMath.SpreadRotationOffset(spec);
            ConstraintMath.SetPasses(spec, 1);
        }

        protected static Issue AsAim() => new Issue(IssueLevel.Note, "ypcLookAtAsAim", "Added as an Aim Constraint, which gives the same result");

        /// <summary>Says that the offsets of one that is not locked will change. A lock that does nothing is not worth a word.</summary>
        protected void ReportUnlocked(ConstraintSpec model, PlanContext context)
        {
            if (!model.Locked && model.Active)
                context.Report(new Issue(IssueLevel.Warning, "ypcUnlocked", "Not locked: {0} changes the offsets when the pose changes in Edit Mode", Id));
        }

        /// <summary>The other items that will move the same object, in the order they run.</summary>
        protected static IEnumerable<(SourceItem item, ConstraintSpec model)> OnSameTarget(ConstraintSpec model, PlanContext context)
        {
            foreach (var item in context.Items)
                if (item.Model is ConstraintSpec other && other.Target == model.Target) yield return (item, other);
        }
    }
}
