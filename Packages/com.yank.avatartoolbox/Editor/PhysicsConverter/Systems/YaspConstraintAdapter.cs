using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// The constraints of YASP: the fields of the VRChat constraints under other names, and a Look At that can leave out axes. Two
    /// things work otherwise: a single source is followed all the way whatever its weight, and the physics of a bone in a chain
    /// starts from where its constraint put it.
    /// </summary>
    public sealed class YaspConstraintAdapter : ConstraintAdapter
    {
        /// <summary>The number of the system.</summary>
        public const SystemId YaspConstraints = SystemId.YaspConstraint;

        private const string kChain = "YanK.Yasp.YaspChain", kVersion = "dataVersion", kActivated = "activatedObjects";
        // What this tool knows. Data of a newer version could mean something else.
        private const int kDataVersion = 1;

        private static readonly Dictionary<YaspNames, ConstraintNames> s_names = new Dictionary<YaspNames, ConstraintNames>();

        private static ConstraintNames NamesIn(YaspNames version) => s_names.TryGetValue(version, out var names) ? names : s_names[version] = new ConstraintNames
        {
            Active = "active", Weight = "weight", Locked = "locked",
            PositionAtRest = "restPosition", PositionOffset = "positionOffset", PositionAxes = "positionAxes",
            RotationAtRest = "restRotationDegrees", RotationOffset = "rotationOffsetDegrees", RotationAxes = "rotationAxes",
            ScaleAtRest = "restScale", ScaleOffset = "scaleOffset", ScaleAxes = "scaleAxes",
            AimAxis = "aimAxis", UpAxis = "upAxis", WorldUp = "upMode", WorldUpVector = "upVector",
            UpObject = "upObject", UseUpObject = "useUpObject", Roll = "rollDegrees",
            Target = version.Path("constrainedObject"), LocalSpace = "inLocalSpace", FreezeToWorld = "holdInWorld", RebakeOffsets = version.Path("rebakeOnRelease"),
            Smoothing = "smoothingSeconds",
            Sources = new[] { "sources." },
            AxisSuffixes = new[] { ".x", ".y", ".z" },
            LookAtHasAxes = true,
            Places = new SourcePlaces
            {
                Count = "sources.count", CountsAll = false, Place = "sources.item{0}", More = "sources.more",
                Transform = "transform", Weight = "weight", PositionOffset = "positionOffset", RotationOffset = "rotationOffsetDegrees",
            },
        };

        // Without the place of the first source there is no telling where any of them are.
        private static readonly string[] kSources = { "sources.item0.transform" };
        // Only what every version has; the others are in YaspNames.
        private static readonly string[] kCommon =
        {
            kVersion, "active", "weight", "locked", "inLocalSpace", "holdInWorld", "smoothingSeconds",
            "sources.count", "sources.item0.weight", "sources.item0.positionOffset", "sources.item0.rotationOffsetDegrees",
            "sources.item15.transform", "sources.more",
        };

        public YaspConstraintAdapter() : base(YaspConstraints, "YASP Constraints", int.MaxValue, NamesIn(YaspNames.Newest))
        {
            Types = Kinds.Select(kind => new TypeSpec(NameOf(kind))
            {
                CreateIn = new[] { "YanK.Yasp" }, Essential = kSources, Expected = kCommon.Concat(Names.Of(kind)).ToArray(), Optional = new[] { kActivated },
            }).ToArray();
        }

        // Those of the component being read, or of the type being added.
        private YaspNames _names = YaspNames.Newest;

        private void Use(Type type)
        {
            _names = YaspNames.Of(type);
            Names = NamesIn(_names);
        }

        public override IReadOnlyList<TypeSpec> Types { get; }

        private static string NameOf(ConstraintKind kind) => "YanK.Yasp.Yasp" + kind + "Constraint";

        // ── Reading ──

        public override SourceModel Read(SourceItem item, ReadContext context)
        {
            using (var data = new SerializedObject(item.Component))
                if ((data.FindProperty(kVersion)?.intValue ?? kDataVersion) > kDataVersion)
                {
                    context.Report(new Issue(IssueLevel.Error, "ypcNewerData", "Saved by a newer version of {0}. Not converted, so that nothing in it is lost", Id));
                    return null;
                }

            Use(item.Component.GetType());
            var model = (ConstraintSpec)base.Read(item, context);
            // Only the chains of YASP are known here. They are what a constraint of YASP is usually used with.
            if (MovesBone(model) && IsInChain(model.Target, context)) context.Report(OnChain(model.Target));
            if (UpIsLocal(model)) context.Report(LocalUp());
            if (model.Smoothing > 0f && model.FreezeToWorld) context.Report(Smoothed());
            return model;
        }

        protected override ConstraintKind ReadKind(Component component, Fields fields) => Kinds.First(kind => component.GetType().Name.EndsWith(kind + "Constraint", StringComparison.Ordinal));

        protected override void ReadRest(ConstraintSpec model, Fields fields, ReadContext context)
        {
            model.Locked = fields.Bool(Names.Locked, Feature.ConstraintLock, true);
            ReadPlaces(model, fields, context);
            // It clears the places after the last source itself, and the version was checked before. What was activated is only for its Inspector.
            fields.Ignore("sources", kVersion, kActivated);

            // Blending with the animated pose instead of the rest pose only shows when the rest pose would.
            string animated = _names.Path("objectIsAnimated");
            var pulling = ConstraintMath.Pulling(model).ToList();
            if (model.Weight != 1f || model.Sources.Count > 0 && pulling.Count == 0) fields.Bool(animated, Feature.AnimatedRest, false);
            else fields.Ignore(animated);

            // A single source counts in full, which Unity and VRChat only do at a weight of 1. A scale keeps its weight: its offset
            // takes the weight into account in all of them.
            if (pulling.Count == 1 && model.Kind != ConstraintKind.Scale) pulling[0].Weight = 1f;
        }

        /// <summary>Whether a chain of YASP moves the object: from its first bone down, without what it leaves out.</summary>
        private static bool IsInChain(Transform t, ReadContext context)
        {
            foreach (var chain in context.Components(kChain))
                using (var data = new SerializedObject(chain))
                {
                    var root = data.FindProperty("root")?.objectReferenceValue as Transform;
                    if (!root) root = chain.transform;
                    if (!t.IsChildOf(root)) continue;
                    var ignored = data.FindProperty("ignored");
                    bool left = false;
                    for (int i = 0; ignored != null && ignored.isArray && i < ignored.arraySize && !left; i++)
                    {
                        var bone = ignored.GetArrayElementAtIndex(i).objectReferenceValue as Transform;
                        left = bone && t.IsChildOf(bone);
                    }
                    if (!left) return true;
                }
            return false;
        }

        // ── Writing ──

        protected override void WriteRest(ConstraintSpec spec, Writer writer)
        {
            WritePlaces(spec, writer);
            // The others blend with the rest pose.
            writer.Set(_names.Path("objectIsAnimated"), FieldValue.Of(false));
        }

        /// <summary>
        /// What the button Activate of its Inspector remembers: the object that moves, then its sources. Without it the Inspector asks to
        /// click Activate, which would put other offsets in place of the converted ones. Not for one that was never activated.
        /// </summary>
        private static void WriteActivated(ConstraintSpec spec, ObjectRef component, OpWriter ops)
        {
            var sources = spec.Sources.Where(source => source.Transform).Select(source => source.Transform).ToList();
            if (sources.Count == 0 || !spec.Active && !spec.Locked) return;
            ops.SetArray(component, kActivated, sources.Prepend(spec.Target).Select(t => FieldValue.Of(ObjectRef.To(t))).ToList(), optional: true);
        }

        public override void Plan(SourceItem item, PlanContext context)
        {
            var model = (ConstraintSpec)item.Model;
            if (!CanAddTo(model.Host.transform, context)) return;

            var spec = ConstraintMath.Copy(model);
            Fit(spec, context.Report);
            foreach (var issue in ConstraintChecks.All(spec, Id)) context.Report(issue);
            if (ConstraintMath.IsPartial(spec, out float sum) && FollowsPositions(spec)) context.Report(ConstraintChecks.WeightSum(sum, Id));
            if (MovesBone(spec) && context.IsSimulated(spec.Target)) context.Report(OnChain(spec.Target));
            if (UpIsLocal(spec)) context.Report(LocalUp());
            if (spec.Smoothing > 0f && (spec.FreezeToWorld || IsAnimated(item, model, context))) context.Report(Smoothed());
            // The offsets never change by themselves.
            if (!model.Locked && model.Active)
                context.Report(new Issue(IssueLevel.Warning, "ypcUnlockedImitated", "Not locked: {0} always uses the saved offsets", Id));
            if (OnSameTarget(model, context).Any(other => other.model.Host != model.Host))
                context.Report(new Issue(IssueLevel.Approximate, "ypcOrder", "{0} may run these in a different order", Id));

            var type = context.TypeOf(NameOf(spec.Kind));
            Use(type);
            var component = context.Ops.AddComponent(ObjectRef.To(model.Host), type);
            context.Drives(component, spec.Target, spec.Kind);
            Write(spec, component, context.Ops);
            WriteActivated(spec, component, context.Ops);

            context.Handled(Feature.ConstraintTarget, Feature.LocalSpace, Feature.FreezeToWorld, Feature.RebakeOffsets, Feature.Smoothing, Feature.ConstraintLock);
            if (model.ExtraPositionOffset == Vector3.zero) context.Handled(Feature.ComponentOffset);
        }

        /// <summary>What YASP takes otherwise. A Look At keeps its axes.</summary>
        private void Fit(ConstraintSpec spec, Action<Issue> report)
        {
            if (spec.ExtraPositionOffset != Vector3.zero)
                report(new Issue(IssueLevel.Lost, "ypcComponentOffset", "{0} has no position offset for the whole constraint", Id) { Feature = Feature.ComponentOffset });
            spec.ExtraPositionOffset = Vector3.zero;
            ConstraintMath.SpreadRotationOffset(spec);
            ConstraintMath.SetPasses(spec, 1);

            // Without the object the others take the world's up and don't roll; YASP would look toward the origin and roll.
            if (spec.Kind == ConstraintKind.LookAt && spec.UseUpObject && !spec.UpObject) (spec.UseUpObject, spec.Roll) = (false, 0f);

            // It makes a weight that is not a number 0, and source weights below 0 as well.
            if (float.IsNaN(spec.Weight))
            {
                report(new Issue(IssueLevel.Approximate, "ypcWeightRange", "Weight {0} becomes {1}", spec.Weight, 0f));
                spec.Weight = 0f;
            }
            foreach (var source in spec.Sources)
            {
                if (source.Weight >= 0f) continue;
                report(new Issue(IssueLevel.Approximate, "ypcWeightRange", "Weight {0} becomes {1}", source.Weight, 0f));
                source.Weight = 0f;
            }
        }

        // ── What works otherwise ──

        /// <summary>Whether the result has a position that comes from the sources, or a direction toward them.</summary>
        private static bool FollowsPositions(ConstraintSpec spec) =>
            spec.Kind == ConstraintKind.Parent ? spec.PositionAxes != Axes.None : spec.Kind != ConstraintKind.Rotation && spec.Kind != ConstraintKind.Scale;

        /// <summary>Whether it does what a chain does too. Chains don't scale.</summary>
        private static bool MovesBone(ConstraintSpec spec) =>
            ConstraintMath.Moves(spec.Kind) && spec.PositionAxes != Axes.None || ConstraintMath.Turns(spec.Kind) && spec.RotationAxes != Axes.None;

        private static bool UpIsLocal(ConstraintSpec spec) => spec.SolveInLocalSpace && ConstraintMath.LooksAtUpObject(spec);

        // An animation of the object, or one that freezes it.
        private static bool IsAnimated(SourceItem item, ConstraintSpec model, PlanContext context)
        {
            string freeze = ConstraintNames.Of(model.System).FreezeToWorld;
            return freeze != null && context.Animations.Has(model.Host, item.Component.GetType(), freeze)
                || context.Animations.Has(model.Target.gameObject, typeof(Transform));
        }

        private static Issue OnChain(Transform bone) =>
            new Issue(IssueLevel.Warning, "ypcConstraintOnChain",
                "{0} is also in a physics chain. In YASP it still swings after the constraint, in other systems it may not. Take it out of the chain to fix it to the constraint",
                bone).About(bone);

        private static Issue LocalUp() =>
            new Issue(IssueLevel.Approximate, "ypcLocalUp", "Solved in local space with an object for up. YASP takes the object where it is, the others differ when the parent turns");

        private static Issue Smoothed() =>
            new Issue(IssueLevel.Approximate, "ypcSmoothing", "Smoothing on an object that is animated or frozen to the world. YASP smooths this differently");
    }
}
