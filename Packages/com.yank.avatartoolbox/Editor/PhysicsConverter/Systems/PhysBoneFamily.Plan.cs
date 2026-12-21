using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Writing. A source of the family gives the fields that mean the same in both as they are (Mirror); all others, and everything
    // for other sources, is calculated from the model. The forces are always calculated: it takes all of them together.
    public abstract partial class PhysBoneFamily
    {
        #region What differs

        /// <summary>The fields for <see cref="PhysBoneForce.Spring"/>; all get the same value.</summary>
        protected abstract IReadOnlyList<string> SpringNames { get; }
        /// <summary>The highest <see cref="PhysBoneForce.Spring"/> that does anything.</summary>
        protected abstract float MostSpring { get; }
        protected abstract void WriteLimitAngles(Sheet sheet, CurveParam main, CurveParam yaw);
        protected abstract void WriteFilter(Sheet sheet, GlobalCollision collision);
        /// <summary>Fields and features that only this system has.</summary>
        protected abstract void WriteOwn(Sheet sheet);
        /// <summary>Whether a component can be added for the chain; if not, an error has been reported.</summary>
        protected abstract bool CanAdd(SourceItem item, Chain chain, PlanContext context);
        /// <summary>Whether grabbing, posing and collisions are to be turned on for a source that has nothing of the kind.</summary>
        protected virtual bool AddsInteraction(SystemId source, ConvertOptions options) => false;
        /// <summary>The bones with several children where the result does not move as the source does.</summary>
        protected virtual IEnumerable<Transform> ForksThatDiffer(Chain chain, ForkMode fork) => fork == ForkMode.Shift ? Forks(chain) : Enumerable.Empty<Transform>();
        /// <summary>Groups of <see cref="ChainRules"/> that are copied from this source as well, such as all forces together.</summary>
        protected virtual ICollection<string> CopiedGroups(ChainSet set) => null;
        /// <summary>The type of a new component, before anything of it is written.</summary>
        protected virtual void Adding(Type type) { }
        /// <summary>What a field is called in reports, by the name of PhysBone or one of the system's own.</summary>
        protected virtual string Label(string name) => ObjectNames.NicifyVariableName(name);

        #endregion

        /// <summary>A new component that is being planned, with the chain it is for.</summary>
        protected sealed class Sheet
        {
            private readonly HashSet<string> _copied;
            private readonly int _deepest;
            private readonly PhysBoneNames _names;
            private readonly Func<string, string> _label;

            public readonly ChainSet Set;
            public readonly Chain Chain;
            public readonly PlanContext Context;
            public readonly ObjectRef Component;
            public readonly IReadOnlyList<BoneSample> Segments;

            public Sheet(ChainSet set, Chain chain, PlanContext context, ObjectRef component, HashSet<string> copied, PhysBoneNames names, Func<string, string> label)
            {
                _names = names;
                _label = label;
                Set = set;
                Chain = chain;
                Context = context;
                Component = component;
                Segments = chain.Bones.Where(b => !b.Anchored).ToList();
                _copied = copied;
                _deepest = chain.Bones.Max(b => b.Depth);
            }

            /// <summary>Whether the source is of the same family.</summary>
            public bool IsFamily => Set.Mirror != null && Set.Mirror.Family == Mirror.PhysBone;
            public bool Collides => Chain.Bones.Exists(b => b.Radius > 0f);
            public bool InUse(Feature feature) => Set.Used.InUse.ContainsKey(feature);

            /// <summary>
            /// Does nothing when the source has given the field already, or when the system has no such field. <paramref name="name"/>:
            /// the name of PhysBone, or one of the system's own; <paramref name="key"/>: the family's name of it, if that is another.
            /// </summary>
            public void Write(string name, FieldValue value, bool optional = false, string key = null)
            {
                string path = _names.Path(name);
                if (path != null && !_copied.Contains(key ?? name)) Context.Ops.Set(Component, path, value, optional);
            }

            public void Write(string name, CurveParam param, string key = null) => Write(_names.Curve(name), param, key ?? name);

            /// <summary>A number with its curve; a curve that a switch turns on is switched on when there is one.</summary>
            public void Write(CurveSlot slot, CurveParam param, string key)
            {
                if (_copied.Contains(key)) return;
                if (slot.Value != null) Context.Ops.Set(Component, slot.Value, FieldValue.Of(param.Value));
                Context.Ops.Set(Component, slot.Curve, param.Curve != null ? FieldValue.Of(param.Curve) : _names.NoCurve);
                if (slot.Use != null) Context.Ops.Set(Component, slot.Use, FieldValue.Of(param.Curve != null));
            }

            /// <summary>A choice of 0 (off), 1 (on) and 2 (only for some), as the system keeps it.</summary>
            public void WriteChoice(string name, int choice) => Write(name, _names.Choice(name, choice));

            /// <summary>The values of the bones as a field and a curve. <paramref name="scale"/>: see <see cref="Curves.For"/>.</summary>
            public CurveParam Take(ParamId id, CurveAxis axis, Func<BoneSample, float> value, float scale = float.NaN)
            {
                if (Set.Chains.Count == 1) return Curves.For(Set, id, axis, value, scale);
                return Curves.Fit(Samples(id == ParamId.Radius ? Chain.Bones : Segments, axis, value), axis);
            }

            /// <summary>The same for angles that only say something together, where small differences add up.</summary>
            public CurveParam TakeDegrees(CurveAxis axis, Func<BoneSample, float> value)
            {
                var samples = Samples(Segments, axis, value);
                return Curves.Fit(samples, axis, Mathf.Min(0.01f / Mathf.Max(samples.Max(s => Mathf.Abs(s.value)), 1e-3f), 1e-3f));
            }

            // The places in the model are those in the whole source, while this component has a single chain of it.
            private List<(float t, float value)> Samples(IReadOnlyList<BoneSample> bones, CurveAxis axis, Func<BoneSample, float> value) =>
                bones.Select(b => (PlaceOf(b, axis), value(b))).ToList();

            private float PlaceOf(BoneSample bone, CurveAxis axis)
            {
                int part = axis == CurveAxis.JointIndex ? bone.Depth : bone.Depth - 1, whole = axis == CurveAxis.BoneIndex ? _deepest - 1 : _deepest;
                return whole > 0 ? Mathf.Clamp01((float)part / whole) : 0f;
            }

            public void Report(IssueLevel level, string key, string fallback, Feature feature, params object[] args) =>
                Context.Report(new Issue(level, key, fallback, args) { Feature = feature });

            /// <summary>A value that does not fit into a field. Nothing for differences nobody would notice.</summary>
            public void ReportRange(string field, float needed, float used)
            {
                if (Mathf.Abs(needed - used) > 0.005f) Report(IssueLevel.Approximate, "ypcForceRange", "{0} would need {1}. Uses {2}", Feature.None, _label(field), needed, used);
            }
        }

        private Issue Lost(Feature feature) => new Issue(IssueLevel.Lost, "ypcLost", "{1} has no {0}", feature, Id) { Feature = feature };

        /// <summary>
        /// Whether this component gets the Animator parameters of the source: only the first one, as the components of the other chains
        /// would write the same parameters.
        /// </summary>
        protected static bool WritesParameters(Sheet sheet) =>
            sheet.Context.Options.AnimatorParameters && !string.IsNullOrEmpty(sheet.Set.Parameter) && sheet.Set.Chains.First(c => c.Bones.Exists(b => !b.Anchored)) == sheet.Chain;

        public void Plan(SourceItem item, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            if (!context.CanWrite(set.Host.transform))
            {
                context.Report(new Issue(IssueLevel.Error, "ypcTargetOutside", "{0} is outside the converted object", set.Host));
                return;
            }
            var chains = set.Chains.Where(c => c.Bones.Exists(b => !b.Anchored)).ToList();
            if (chains.Count == 0)
            {
                context.Report(new Issue(IssueLevel.Error, "ypcNothingMoves", "No bone would move in {0}", Id));
                return;
            }

            var target = new FitTarget { Accumulates = true, Falloff = Basis };
            var fit = ChainFit.Fit(set, target, context.Options.FitLongChains, DisplayName);
            if (context.Options.ExactFit && !set.Accumulates) fit = ExactFit.Apply(set, target, fit);
            foreach (var issue in fit.Issues) context.Report(issue);

            foreach (var chain in chains)
            {
                if (!CanAdd(item, chain, context)) return;
                PlanChain(item, chain, fit, context);
            }
            context.Handled(Feature.Return, Feature.Keep, Feature.Stiffness, Feature.Gravity, Feature.GravityFalloff, Feature.SecondGravity,
                Feature.LimitCone, Feature.LimitHinge, Feature.LimitPolar, Feature.LimitRotation, Feature.EndBone, Feature.Exclusions,
                Feature.IgnoreOthers, Feature.MultiChild, Feature.Radius, Feature.GlobalCollision, Feature.AnimatedRest);
        }

        private void PlanChain(SourceItem item, Chain chain, FitResult fit, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            var type = context.TypeOf(ChainType.FullName);
            Adding(type);
            var component = context.Ops.AddComponent(ObjectRef.To(set.Host), type);
            context.Chains(component, new[] { chain });
            context.Ops.SetEnabled(component, set.Enabled);
            var copied = Mirror.Copy(set.Mirror, Mirror.PhysBone, ChainRules, component, context.Ops, ChainNames.NoCurve, CopiedGroups(set));
            var sheet = new Sheet(set, chain, context, component, copied, ChainNames, Label);

            sheet.Write("version", FieldValue.OfEnum(1));
            sheet.Write("integrationType", FieldValue.OfEnum(1));
            sheet.Write("rootTransform", FieldValue.Of(sheet.IsFamily && !set.RootField ? ObjectRef.Null : ObjectRef.To(chain.Root)));
            sheet.Write("ignoreOtherPhysBones", FieldValue.Of(!HasOtherRoots(item, chain, context)), true);
            WriteShape(sheet);
            WriteForces(sheet, fit);
            WriteImmobile(sheet);
            WriteLimits(sheet);
            WriteStretch(sheet);
            WriteCollision(sheet);
            WriteGrab(sheet);
            WriteOwn(sheet);
        }

        /// <summary>Whether the chain has gone over the root of something else that is converted. It did so in the source, so it goes on doing it.</summary>
        private static bool HasOtherRoots(SourceItem item, Chain chain, PlanContext context)
        {
            var bones = new HashSet<Transform>(chain.Bones.Where(b => b.Bone && b.Bone != chain.Root).Select(b => b.Bone));
            return context.Items.Any(other => other != item && other.Model is ChainSet set && set.Chains.Exists(c => bones.Contains(c.Root)));
        }

        private void WriteShape(Sheet sheet)
        {
            var fork = sheet.Set.Fork;
            sheet.Write("multiChildType", FieldValue.OfEnum(fork == ForkMode.First ? 1 : fork == ForkMode.Average ? 2 : 0));
            foreach (var bone in ForksThatDiffer(sheet.Chain, fork))
            {
                var issue = new Issue(IssueLevel.Approximate, "ypcFork", "{1} turns differently in {0}, because it has several children", Id, bone) { Feature = Feature.MultiChild };
                issue.Objects.Add(bone.gameObject);
                sheet.Context.Report(issue);
            }

            sheet.Write("endpointPosition", FieldValue.Of(EndOf(sheet)));
        }

        private static Vector3 EndOf(Sheet sheet)
        {
            var bones = sheet.Chain.Bones;
            var ends = bones.Where(b => !b.Bone).ToList();
            if (ends.Count == 0) return Vector3.zero;
            var longest = ends.OrderByDescending(LengthTo).First();

            // It goes to every end, also to one that had none.
            var parents = new HashSet<int>(bones.Select(b => b.Parent));
            bool same = ends.TrueForAll(e => IsNear(e.LocalOffset, longest.LocalOffset)) && !bones.Where((b, i) => b.Bone && !parents.Contains(i)).Any();
            if (!same) sheet.Report(IssueLevel.Approximate, "ypcOneEnd", "All ends get the same offset", Feature.EndBone);
            return longest.LocalOffset;

            float LengthTo(BoneSample bone) => bone.Parent < 0 ? 0f : bone.Length + LengthTo(bones[bone.Parent]);
            bool IsNear(Vector3 a, Vector3 b) => Mathf.Abs(a.x - b.x) <= 1e-4f && Mathf.Abs(a.y - b.y) <= 1e-4f && Mathf.Abs(a.z - b.z) <= 1e-4f;
        }

        #region Forces

        private void WriteForces(Sheet sheet, FitResult fit)
        {
            var forces = ForcesFor(sheet, fit);
            var used = new Dictionary<BoneSample, PhysBoneForce>();
            PhysBoneForce worst = default, worstUsed = default;
            foreach (var pair in forces)
            {
                var needed = pair.Value;
                var force = new PhysBoneForce
                {
                    Pull = Mathf.Clamp01(needed.Pull),
                    Spring = Mathf.Clamp(needed.Spring, 0f, MostSpring),
                    Stiffness = Mathf.Clamp01(needed.Stiffness),
                    Gravity = Mathf.Clamp(needed.Gravity, -1f, 1f),
                    Falloff = Mathf.Clamp01(needed.Falloff),
                };
                used.Add(pair.Key, force);
                if (needed.Pull - force.Pull > worst.Pull - worstUsed.Pull) (worst.Pull, worstUsed.Pull) = (needed.Pull, force.Pull);
                if (needed.Spring - force.Spring > worst.Spring - worstUsed.Spring) (worst.Spring, worstUsed.Spring) = (needed.Spring, force.Spring);
            }
            sheet.ReportRange("pull", worst.Pull, worstUsed.Pull);
            sheet.ReportRange(SpringNames[0], worst.Spring, worstUsed.Spring);

            sheet.Write("pull", sheet.Take(ParamId.Return, SegmentAxis, b => used[b].Pull));
            var spring = sheet.Take(ParamId.Keep, SegmentAxis, b => used[b].Spring);
            // All of them are the family's spring, also when copied as one.
            foreach (string name in SpringNames) sheet.Write(name, spring, "spring");
            sheet.Write("stiffness", sheet.Take(ParamId.Stiffness, SegmentAxis, b => used[b].Stiffness));
            sheet.Write("gravity", sheet.Take(ParamId.Gravity, SegmentAxis, b => used[b].Gravity));
            sheet.Write("gravityFalloff", sheet.Take(ParamId.GravityFalloff, SegmentAxis, b => used[b].Falloff));
        }

        private Dictionary<BoneSample, PhysBoneForce> ForcesFor(Sheet sheet, FitResult fit)
        {
            // Gravity can only go up and down.
            float vertical = Mathf.Abs(fit.Down.y);
            if (vertical < 0.05f) vertical = 0f;
            bool falls = sheet.Segments.Any(b => fit.Segments[b].Pull != 0f);
            // Cosine of 1°.
            if (!falls || vertical > 0.99985f) sheet.Context.Handled(Feature.GravityDirection);
            else if (vertical > 0f) sheet.Report(IssueLevel.Approximate, "ypcGravitySide", "{0} has no sideways gravity. Uses the vertical part", Feature.GravityDirection, Id);

            int hold = HoldOf(sheet);
            var forces = new Dictionary<BoneSample, PhysBoneForce>();
            foreach (var bone in sheet.Segments)
            {
                var segment = fit.Segments[bone];
                float gravity = segment.Pull * vertical * (fit.Down.y > 0f ? -1f : 1f);
                var force = ForceOf(new PhysBoneMotion { Return = segment.Return, Keep = segment.Keep, Hold = FollowOf(bone, hold), Gravity = gravity, Falloff = segment.Falloff });
                // Without gravity the falloff says nothing, and a curve that goes to 0 there would only confuse.
                if (gravity == 0f) force.Falloff = forces.TryGetValue(sheet.Chain.Bones[bone.Parent], out var before) ? before.Falloff : 0f;
                forces.Add(bone, force);
            }
            return forces;
        }

        /// <summary>The inertia that becomes stiffness; −1 = none. m_Inert of Dynamic Bone works differently when the avatar speeds up or stops, so it becomes immobile.</summary>
        private static int HoldOf(Sheet sheet) => sheet.Set.System == SystemId.DynamicBone ? -1 : ChainFit.HoldOf(sheet.Set, sheet.Chain);

        private static float FollowOf(BoneSample bone, int inertia) => inertia >= 0 && inertia < bone.Follow.Length ? bone.Follow[inertia] : 0f;

        #endregion

        #region Inertia

        private void WriteImmobile(Sheet sheet)
        {
            var set = sheet.Set;
            int hold = HoldOf(sheet), stored = ChainFit.HoldOf(set, sheet.Chain), best = -1;
            var follows = new Dictionary<int, float[]>();
            for (int i = 0; i < set.Inertias.Count; i++)
            {
                if (i == hold) continue;
                // Read like stiffness, although it is not written as such.
                follows[i] = sheet.Segments.Select(b => Mathf.Clamp01(i == stored ? FollowOf(b, i) / Mathf.Max(1f - b.Keep, 1e-4f) : FollowOf(b, i))).ToArray();
                if (follows[i].Max() > (best >= 0 ? follows[best].Max() : 0f)) best = i;
            }
            foreach (var follow in follows)
                if (follow.Key != best && follow.Value.Max() > 0.01f) sheet.Context.Report(Lost(Feature.InertiaReference));

            int type = 0;
            if (best >= 0 && !CanFollow(sheet, set.Inertias[best], out type)) best = -1;
            else sheet.Context.Handled(Feature.Inertia, Feature.InertiaReference);

            var places = new Dictionary<BoneSample, float>();
            for (int i = 0; i < sheet.Segments.Count; i++) places.Add(sheet.Segments[i], best >= 0 ? follows[best][i] : 0f);
            sheet.Write("immobileType", FieldValue.OfEnum(best >= 0 ? type : 0));
            sheet.Write("immobile", sheet.Take(ParamId.Follow, ImmobileAxis, b => places[b], 1f));
        }

        /// <summary>Whether to write an inertia, and as which type of immobile: 0 follows the root's parent, 1 the avatar as a whole.</summary>
        private bool CanFollow(Sheet sheet, InertiaFollow inertia, out int type)
        {
            var anchor = ChainFit.AnchorOf(sheet.Chain.Root);
            var reference = inertia.Reference;
            type = reference && inertia.Rotation ? 0 : 1;
            bool exact = !reference || (inertia.Rotation ? reference == anchor : reference == sheet.Context.Root.Root.transform);
            if (exact) return true;
            if (!sheet.Context.Options.ApproximateImmobile)
            {
                sheet.Context.Report(Lost(Feature.Inertia));
                // Nothing is left that could follow the wrong object.
                sheet.Context.Handled(Feature.InertiaReference);
                return false;
            }
            if (inertia.Rotation) sheet.Report(IssueLevel.Approximate, "ypcInertiaWorld", "Movement damping follows {0} instead of {1}", Feature.InertiaReference, anchor, reference);
            else sheet.Report(IssueLevel.Approximate, "ypcInertiaAvatarOnly", "Movement damping works only when the whole avatar moves, not when only {0} moves", Feature.InertiaReference, reference);
            return true;
        }

        #endregion

        #region Limits

        private void WriteLimits(Sheet sheet)
        {
            var limits = sheet.Segments.Where(b => b.Limit != null).Select(b => b.Limit).ToList();
            if (limits.Count == 0)
            {
                sheet.Write("limitType", FieldValue.OfEnum(0));
                WriteLimitAngles(sheet, new CurveParam { Value = 45f }, new CurveParam { Value = 45f });
                WriteLimitRotation(sheet, new[] { new CurveParam(), new CurveParam(), new CurveParam() });
                return;
            }

            bool mixed = limits.Exists(l => l.Shape != limits[0].Shape), some = limits.Count < sheet.Segments.Count;
            if (mixed) sheet.Report(IssueLevel.Approximate, "ypcLimitMixed", "Bones have different kinds of limits. {0} has one setting", Feature.None, Id);
            if (limits.Exists(l => !l.FollowsParent)) sheet.Report(IssueLevel.Approximate, "ypcLimitParent", "Angle limits are measured from {0} instead of {1}", Feature.None, "ypcFromParent", "ypcFromAnimation");
            // Polar can do the others, or nearly. A hinge can't let go of a bone, even at 180°.
            var shape = mixed || some && limits[0].Shape == LimitShape.Hinge ? LimitShape.Polar : limits[0].Shape;

            sheet.Write("limitType", FieldValue.OfEnum((int)shape));
            var main = sheet.Take(ParamId.LimitMain, SegmentAxis, b => b.Limit != null ? b.Limit.MaxDegrees : 180f, 1f);
            var yaw = shape == LimitShape.Polar ? sheet.Take(ParamId.LimitYaw, SegmentAxis, YawOf, 1f) : new CurveParam { Value = 45f };
            WriteLimitAngles(sheet, main, yaw);
            WriteLimitRotation(sheet);

            float YawOf(BoneSample bone) => bone.Limit == null ? 90f : MostYaw(bone.Limit);
        }

        /// <summary>The yaw of a limit of any kind, as a polar one. More than 90° to the side there is nothing to limit.</summary>
        protected virtual float MostYaw(AngleLimit limit) => limit.Shape == LimitShape.Polar ? limit.MaxYawDegrees : limit.Shape == LimitShape.Cone ? Mathf.Min(limit.MaxDegrees, 90f) : 0f;

        private void WriteLimitRotation(Sheet sheet)
        {
            var rotations = new Dictionary<BoneSample, Vector3>();
            foreach (var bone in sheet.Segments)
            {
                bool hasBefore = rotations.TryGetValue(sheet.Chain.Bones[bone.Parent], out var before);
                if (bone.Limit == null)
                {
                    rotations.Add(bone, before);
                    continue;
                }
                var direction = RestDirection(sheet.Set, sheet.Chain, bone);
                var degrees = ToLimitRotation(Quaternion.Inverse(LimitBase(direction)) * bone.Limit.Frame, bone.Limit.Shape == LimitShape.Cone);
                for (int i = 0; i < 3; i++)
                {
                    if (hasBefore) degrees[i] = before[i] + Mathf.DeltaAngle(before[i], degrees[i]);
                    // What is left of a rotation that comes to nothing.
                    if (Mathf.Abs(degrees[i]) < 1e-3f) degrees[i] = 0f;
                }
                rotations.Add(bone, degrees);
            }

            var angles = new CurveParam[3];
            for (int i = 0; i < 3; i++)
            {
                int axis = i;
                angles[i] = sheet.TakeDegrees(SegmentAxis, b => rotations[b][axis]);
            }
            WriteLimitRotation(sheet, angles);
        }

        /// <summary>The angles about X, Y and Z that turn a limit.</summary>
        private void WriteLimitRotation(Sheet sheet, CurveParam[] angles)
        {
            string vector = ChainNames.LimitRotation;
            for (int i = 0; i < 3; i++)
            {
                var slot = ChainNames.LimitAngle(i);
                if (vector == null) sheet.Write(slot, angles[i], ChainNames.LimitAngles[i]);
                else sheet.Write(slot.Curve, FieldValue.Of(angles[i].Curve));
            }
            if (vector != null) sheet.Write(vector, FieldValue.Of(new Vector3(angles[0].Value, angles[1].Value, angles[2].Value)));
        }

        #endregion

        #region Everything else

        private void WriteStretch(Sheet sheet)
        {
            if (sheet.InUse(Feature.Stretch) && sheet.Segments.All(b => b.Stretch == null))
                sheet.Report(IssueLevel.Lost, "ypcStretchNoLimit", "{0} cannot stretch bones without a limit", Feature.Stretch, Id);
            else sheet.Context.Handled(Feature.Stretch);
            sheet.Context.Handled(Feature.Squish, Feature.StretchMotion);

            sheet.Write("maxStretch", sheet.Take(ParamId.MaxStretch, SegmentAxis, b => b.Stretch != null ? b.Stretch.MaxStretch : 0f, 1f));
            sheet.Write("maxSquish", sheet.Take(ParamId.MaxSquish, SegmentAxis, b => b.Stretch != null ? b.Stretch.MaxSquish : 0f, 1f));
            sheet.Write("stretchMotion", sheet.Take(ParamId.StretchMotion, SegmentAxis, b => b.Stretch != null ? b.Stretch.Motion : 0f, 1f));
        }

        private void WriteCollision(Sheet sheet)
        {
            float scale = Mathf.Max(Shapes.MaxScale(sheet.Chain.Root), 1e-6f);
            sheet.Write("radius", sheet.Take(ParamId.Radius, CurveAxis.JointIndex, b => b.Radius / scale, 1f / scale));

            var collision = sheet.Set.GlobalCollision;
            bool added = AddsInteraction(sheet.Set.System, sheet.Context.Options);
            sheet.WriteChoice("allowCollision", added ? 1 : collision == null ? 0 : collision.Filtered ? 2 : 1);
            WriteFilter(sheet, collision);

            var colliders = new List<FieldValue>();
            if (sheet.Context.Options.ConvertColliders)
            {
                foreach (var collider in sheet.Set.Colliders)
                    foreach (var made in sheet.Context.Colliders(collider)) colliders.Add(FieldValue.Of(made));
                sheet.Context.Handled(Feature.Colliders);
            }
            sheet.Context.Ops.SetArray(sheet.Component, ChainNames.Path("colliders"), colliders);
            if (colliders.Count > MostColliders) sheet.Report(IssueLevel.Warning, "ypcTooManyColliders", "Only the first 32 colliders work", Feature.None);
        }

        private void WriteGrab(Sheet sheet)
        {
            bool added = AddsInteraction(sheet.Set.System, sheet.Context.Options);
            if (sheet.IsFamily) sheet.Context.Handled(Feature.Grab, Feature.Pose, Feature.GrabTuning);
            // Without a radius nothing can be grabbed.
            bool grabs = !sheet.IsFamily && sheet.InUse(Feature.Grab) && sheet.Collides;
            if (grabs) sheet.Context.Handled(Feature.Grab);
            sheet.WriteChoice("allowGrabbing", added || grabs ? 1 : 0);
            sheet.WriteChoice("allowPosing", added ? 1 : 0);
            sheet.Write("snapToHand", FieldValue.Of(false), true);
            sheet.Write("grabMovement", FieldValue.Of(0.5f));
        }

        public void PlanExclusions(PlannedChains chains, IReadOnlyList<ObjectRef> helpers, PlanContext context)
        {
            if (chains.Component.NewId == 0)
            {
                foreach (var helper in helpers) context.Ops.Set(chains.Component, context.Ops.Append(chains.Component, ChainNames.Path("ignoreTransforms")).At(), FieldValue.Of(helper.AsTransform));
                return;
            }
            var excluded = chains.Model.Exclusions.Concat(chains.Model.ImpliedExclusions).Distinct()
                .Where(t => chains.Chains.Any(c => t != c.Root && t.IsChildOf(c.Root))).Select(ObjectRef.To);
            context.Ops.SetArray(chains.Component, ChainNames.Path("ignoreTransforms"), excluded.Concat(helpers.Select(h => h.AsTransform)).Select(FieldValue.Of).ToList());
        }

        #endregion
    }
}
