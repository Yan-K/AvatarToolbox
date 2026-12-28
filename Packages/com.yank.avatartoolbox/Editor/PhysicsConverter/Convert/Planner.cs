using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public enum OriginalMode { KeepDisabled, ConvertCopy, Delete }

    public sealed class ConvertOptions
    {
        /// <summary>Inactive objects and components as well.</summary>
        public bool IncludeInactive = true;
        public bool ConvertColliders = true;
        /// <summary>Makes up for the way bending adds up along long chains in some systems only.</summary>
        public bool FitLongChains = true;
        /// <summary>Simulates chains to and from Dynamic Bone, and to MagicaCloth2, to find values that swing more like the original. Slower.</summary>
        public bool ExactFit = true;
        /// <summary>Allows adding an object at the end of a chain.</summary>
        public bool AddEndBones = true;
        /// <summary>Uses other parameters for inertia that the target doesn't have.</summary>
        public bool ApproximateImmobile = true;
        /// <summary>Turns on grabbing, posing and collisions with players, when the source has nothing of the kind.</summary>
        public bool PhysBoneInteraction;
        /// <summary>
        /// Adds what the target needs to run when it is missing: a Vrm10Instance for VRM 1.0 while planning, and after converting
        /// what the open scenes need (<see cref="ISceneCheck.AddToScenes"/>).
        /// </summary>
        public bool AddWhatItNeeds = true;
        /// <summary>The parameters that a PhysBone or YASP chain writes into the Animator are carried over between the two.</summary>
        public bool AnimatorParameters = true;
        /// <summary>Uses BoneSpring for roots with two segments at most.</summary>
        public bool MagicaBoneSpring;
        /// <summary>How the Dynamic Bone components that are written take their steps.</summary>
        public DynamicBoneSteps DynamicBoneSteps = DynamicBoneSteps.EveryFrame;
        /// <summary>The frame rate that Dynamic Bone is converted for in its usual update mode, and its steps per second in the fixed one.</summary>
        public float DynamicBoneFps = 60f;
        /// <summary>Physics steps per second of the project that will use a JigglePhysics result, 30–240.</summary>
        public float JiggleStepRate = 50f;
        /// <summary>Which object the MagicaCloth2 components that are written go on.</summary>
        public MagicaLocation MagicaLocation = MagicaLocation.OriginalObject;
        /// <summary>
        /// Sources with the same settings go into one component, where the target's components take several roots and it swings the
        /// same.
        /// </summary>
        public bool MergeSameSettings;
        /// <summary>How the curves of a MagicaCloth2 component for several sources are written.</summary>
        public MergedCurves MergedCurves = MergedCurves.Stepped;
        /// <summary>
        /// Only to show what would become of the items: what takes long and changes only numbers is worked out the quick way
        /// (MagicaCloth2 takes the formula instead of fitting and simulating), so what is said about them can differ a little from
        /// converting.
        /// </summary>
        public bool Preview;
    }

    public sealed class ConversionRequest
    {
        /// <summary>Null = nothing of this category is converted.</summary>
        public SystemId? PhysicsTarget, ConstraintTarget;
        /// <summary>Prefab files are always converted as a copy.</summary>
        public OriginalMode Originals = OriginalMode.KeepDisabled;
        public ConvertOptions Options = new ConvertOptions();
        public readonly List<SourceItem> Selected = new List<SourceItem>();
        /// <summary>
        /// What the user wants in one component each, whatever it changes: with the settings of the first that is selected as well.
        /// Those that are not selected are left out.
        /// </summary>
        public readonly List<IReadOnlyList<SourceItem>> Merged = new List<IReadOnlyList<SourceItem>>();
    }

    public sealed class PlanItem
    {
        /// <summary>From 1.</summary>
        public int Id;
        /// <summary>Index in <see cref="ConversionPlan.Sessions"/>.</summary>
        public int Session;
        /// <summary>Null for something that several items share, as a collider.</summary>
        public SourceItem Source;
        public SystemId Target;
        /// <summary>For a component that several sources go into: those sources, the one with the settings first. Empty for all others.</summary>
        public readonly List<SourceItem> Merges = new List<SourceItem>();
        /// <summary>The shared items that have to work out first.</summary>
        public readonly List<int> Needs = new List<int>();
        public readonly List<Operation> Operations = new List<Operation>();
        public readonly List<Issue> Issues = new List<Issue>();
        public readonly List<BrokenBinding> Bindings = new List<BrokenBinding>();
        /// <summary>The curves behind the <see cref="Bindings"/>, each once.</summary>
        public readonly List<AnimationHit> Animations = new List<AnimationHit>();
        public bool Blocked => Issues.Exists(i => i.Level == IssueLevel.Error);
    }

    /// <summary>What is carried out and undone together: all sources in scenes and in Prefab Mode, or one prefab file.</summary>
    public sealed class PlanSession
    {
        public readonly List<SourceRoot> Roots = new List<SourceRoot>();
        public bool IsAsset;
        /// <summary>Works on a copy; always for a file.</summary>
        public bool Copies;
        /// <summary>Where the copy of a file is meant to go.</summary>
        public string OutputPath;
        /// <summary>In a scene, what the copy of each of the <see cref="Roots"/> is called before it is numbered apart from its siblings.</summary>
        public readonly Dictionary<SourceRoot, string> CopyNames = new Dictionary<SourceRoot, string>();
    }

    /// <summary>What to do with one original component, or one element of it. Only once for each, and only when all items are converted.</summary>
    public sealed class RetireStep
    {
        public Component Component;
        /// <summary>As <see cref="SourceItem.Element"/>.</summary>
        public int Element = -1;
        public int Session;
        /// <summary>The items that use it.</summary>
        public readonly List<int> Items = new List<int>();
        public readonly List<Operation> Operations = new List<Operation>();
    }

    public sealed class ConversionPlan
    {
        public ConversionRequest Request;
        public readonly List<PlanSession> Sessions = new List<PlanSession>();
        public readonly List<PlanItem> Items = new List<PlanItem>();
        public readonly List<RetireStep> Retire = new List<RetireStep>();
        /// <summary>Those that belong to no single item.</summary>
        public readonly List<Issue> Issues = new List<Issue>();
    }

    /// <summary>What an adapter can ask and tell while planning.</summary>
    public sealed class PlanContext
    {
        private readonly Planning _planning;
        private readonly Draft _draft;
        private readonly bool _retiring;

        public SystemId Source => _draft.From;
        public SystemId Target => _draft.Item.Target;
        public SourceRoot Root => _draft.Root;
        public ConvertOptions Options => _planning.Request.Options;
        public ITypeFinder Types => _planning.Types;
        /// <summary>Never null.</summary>
        public AnimationIndex Animations => _planning.Animations;
        /// <summary>All that is converted to the same target together, in the order it is carried out, without those that are blocked.</summary>
        public IReadOnlyList<SourceItem> Items => _draft.Session.ItemsTo(Target);
        /// <summary>What was there of the target's system before, inactive and unlisted ones included.</summary>
        public IReadOnlyList<SourceItem> Existing => _draft.Session.Of(Target);
        public OpWriter Ops { get; }

        /// <param name="components">When new components are added; Retire for taking care of the originals.</param>
        /// <param name="operations">Where the operations go; null = to the item.</param>
        internal PlanContext(Planning planning, Draft draft, Phase components, List<Operation> operations = null)
        {
            _planning = planning;
            _draft = draft;
            _retiring = components == Phase.Retire;
            Ops = new OpWriter(operations ?? draft.Item.Operations, planning.Ids, components);
        }

        /// <summary>The type to add; never null once the system's check has passed.</summary>
        public Type TypeOf(string fullName) => _planning.TypeOf(Target, fullName);
        /// <summary>Whether something can be added on or under it. To be asked every time before doing so.</summary>
        public bool CanWrite(Transform t) => _draft.Session.CanWrite(t);
        /// <summary>Whether it is in any chain, one that is there or one that is planned.</summary>
        public bool IsSimulated(Transform t) => t && _draft.Session.Bones.Contains(t);

        /// <summary>
        /// Whether it only moves together with the source as a whole: neither it nor anything above it is in a chain, a bone of a
        /// mesh or of a body, animated, or moved by a constraint. True for the root of the source, false for what is outside of it.
        /// </summary>
        public bool IsStill(Transform t)
        {
            var root = Root.Root.transform;
            for (; t && t != root; t = t.parent)
                if (CanMove(t)) return false;
            return t;
        }

        /// <summary>
        /// Whether two objects never move against each other: nothing from them up to where both meet is in a chain, a bone of a mesh or
        /// of a body, animated, or moved by a constraint.
        /// </summary>
        public bool MovesWith(Transform a, Transform b)
        {
            if (a == b) return true;
            var both = MergeContext.CommonOf(new[] { a, b });
            return both && IsFixedTo(a, both) && IsFixedTo(b, both);
        }

        private bool IsFixedTo(Transform t, Transform above)
        {
            for (; t != above; t = t.parent)
                if (CanMove(t)) return false;
            return true;
        }

        private bool CanMove(Transform t) => IsSimulated(t) || _draft.Session.Movable.Contains(t) || Animations.Has(t.gameObject, typeof(Transform));

        /// <summary>In the world, also for an object that is only planned.</summary>
        public Vector3 PositionOf(ObjectRef transform) => _planning.MatrixOf(transform).GetColumn(3);

        /// <summary>The target's objects for a collider, planned when the first chain asks for them.</summary>
        public IReadOnlyList<ObjectRef> Colliders(ColliderSpec collider) => collider != null ? _planning.Colliders(_draft, collider) : Array.Empty<ObjectRef>();

        /// <summary>
        /// The object at the end of a chain, for a target without a field for it: one for all chains that end there. Another chain
        /// or an earlier conversion may have added it already, and then the source can have it in its exclusions.
        /// </summary>
        public ObjectRef End(Transform bone, Vector3 localOffset) => _planning.End(_draft, bone, localOffset);

        /// <summary>What the plan adds right below a bone. Only known when the exclusions are planned.</summary>
        public IEnumerable<ObjectRef> HelpersOn(Transform bone) => _planning.HelpersOn(bone);

        /// <summary>
        /// Plans something that several items need once for every key. For a collider that takes more than itself to plan, the key
        /// is a tuple that starts with the <see cref="ColliderSpec"/>.
        /// </summary>
        public T Shared<T>(object key, Func<PlanContext, T> create) =>
            _planning.Shared(_draft, key, key as ColliderSpec ?? (key is ITuple parts && parts.Length > 0 ? parts[0] as ColliderSpec : null), create);

        /// <summary>Tells about a new component and the chains it takes care of. Needed for every one.</summary>
        /// <param name="model">What they are from when several sources go into the component; null = the item's own.</param>
        public void Chains(ObjectRef component, IReadOnlyList<Chain> chains, ChainSet model = null) => _draft.AddChains(component, chains, model);
        /// <summary>Tells about a new constraint. Needed for every one.</summary>
        public void Drives(ObjectRef component, Transform target, ConstraintKind kind) => _draft.AddConstraint(component, target, kind);

        /// <summary>These are converted in full.</summary>
        public void Handled(params Feature[] features) => _draft.Handled.UnionWith(features);
        /// <summary>An issue with a feature also counts as having said something about it.</summary>
        public void Report(Issue issue) => _draft.Tell(issue);
        /// <summary>For something that is not about the item. The same one is listed once.</summary>
        public void ReportOnce(Issue issue) => Issue.Add(_planning.Plan.Issues, issue.Copy());
        /// <summary>Tells about animated properties that will not work any more.</summary>
        public void Breaks(BrokenBinding binding) => _draft.Item.Bindings.Add(binding);

        /// <summary>
        /// Only while retiring, for a component that several source items use. <paramref name="usedBy"/> is asked about every item
        /// of the source's system, selected or not; only when all of its users are converted something is done. Only the first
        /// <paramref name="write"/> for a component runs.
        /// </summary>
        public void RetireShared(Component component, Func<SourceItem, bool> usedBy, Action<OpWriter> write)
        {
            if (!_retiring) throw new InvalidOperationException("An original can only be changed while retiring it.");
            _planning.RetireShared(_draft.Session, component, Source, usedBy, write);
        }
    }

    /// <summary>Turns the selected items into a plan. Changes nothing.</summary>
    public sealed class Planner
    {
        private readonly IReadOnlyList<ISystemAdapter> _adapters;
        private readonly ITypeFinder _types;

        public Planner(IReadOnlyList<ISystemAdapter> adapters, ITypeFinder types)
        {
            _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
            _types = types ?? throw new ArgumentNullException(nameof(types));
        }

        /// <param name="request">Its selected items have to be listed in the same scan.</param>
        public ConversionPlan Build(ScanResult scan, ConversionRequest request)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (request == null) throw new ArgumentNullException(nameof(request));
            return new Planning(_adapters, _types, scan, request).Build();
        }
    }
}
