using System;
using System.Collections.Generic;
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
        /// <summary>Simulates every chain to find the best values, which takes longer.</summary>
        public bool ExactFit;
        /// <summary>Allows adding an object at the end of a chain.</summary>
        public bool AddEndBones = true;
        /// <summary>Uses other parameters for inertia that the target doesn't have.</summary>
        public bool ApproximateImmobile = true;
        /// <summary>Turns on grabbing, posing and collisions with players, when the source has nothing of the kind.</summary>
        public bool PhysBoneInteraction;
        /// <summary>Adds a Vrm10Instance when VRM 1.0 has none.</summary>
        public bool AddVrmInstance;
        /// <summary>Uses BoneSpring for roots with two segments at most.</summary>
        public bool MagicaBoneSpring;
        /// <summary>The frame rate that Dynamic Bone is converted for in its usual update mode.</summary>
        public float DynamicBoneFps = 60f;
        /// <summary>Physics steps per second of the project that will use a JigglePhysics result, 30–240.</summary>
        public float JiggleStepRate = 50f;
    }

    public sealed class ConversionRequest
    {
        /// <summary>Null = nothing of this category is converted.</summary>
        public SystemId? PhysicsTarget, ConstraintTarget;
        /// <summary>Prefab files are always converted as a copy.</summary>
        public OriginalMode Originals = OriginalMode.KeepDisabled;
        public ConvertOptions Options = new ConvertOptions();
        public readonly List<SourceItem> Selected = new List<SourceItem>();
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
        /// <summary>The shared items that have to work out first.</summary>
        public readonly List<int> Needs = new List<int>();
        public readonly List<Operation> Operations = new List<Operation>();
        public readonly List<Issue> Issues = new List<Issue>();
        public readonly List<BrokenBinding> Bindings = new List<BrokenBinding>();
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
        public SystemId Source { get; }
        public SystemId Target { get; }
        public SourceRoot Root { get; }
        public ConvertOptions Options { get; }
        public ITypeFinder Types { get; }
        /// <summary>Never null.</summary>
        public AnimationIndex Animations { get; }
        /// <summary>All that is converted to the same target together, in the order it is carried out, without those that are blocked.</summary>
        public IReadOnlyList<SourceItem> Items { get; }
        /// <summary>What was there of the target's system before, inactive and unlisted ones included.</summary>
        public IReadOnlyList<SourceItem> Existing { get; }
        public OpWriter Ops { get; }

        /// <summary>The type to add; never null once the system's check has passed.</summary>
        public Type TypeOf(string fullName) => throw new NotImplementedException();
        /// <summary>Whether something can be added on or under it. To be asked every time before doing so.</summary>
        public bool CanWrite(Transform t) => throw new NotImplementedException();
        /// <summary>Whether it is in any chain, one that is there or one that is planned.</summary>
        public bool IsSimulated(Transform t) => throw new NotImplementedException();
        /// <summary>In the world, also for an object that is only planned.</summary>
        public Vector3 PositionOf(ObjectRef transform) => throw new NotImplementedException();

        /// <summary>The target's objects for a collider, planned when the first chain asks for them.</summary>
        public IReadOnlyList<ObjectRef> Colliders(ColliderSpec collider) => throw new NotImplementedException();
        /// <summary>Plans something that several items need once for every key.</summary>
        public T Shared<T>(object key, Func<PlanContext, T> create) => throw new NotImplementedException();
        /// <summary>Tells about a new component and the chains it takes care of. Needed for every one.</summary>
        public void Chains(ObjectRef component, IReadOnlyList<Chain> chains) => throw new NotImplementedException();
        /// <summary>Tells about a new constraint. Needed for every one.</summary>
        public void Drives(ObjectRef component, Transform target, ConstraintKind kind) => throw new NotImplementedException();

        /// <summary>These are converted in full.</summary>
        public void Handled(params Feature[] features) => throw new NotImplementedException();
        /// <summary>An issue with a feature also counts as having said something about it.</summary>
        public void Report(Issue issue) => throw new NotImplementedException();
        /// <summary>For something that is not about the item. The same one is listed once.</summary>
        public void ReportOnce(Issue issue) => throw new NotImplementedException();
        /// <summary>Tells about animated properties that will not work any more.</summary>
        public void Breaks(BrokenBinding binding) => throw new NotImplementedException();

        /// <summary>
        /// Only while retiring, for a component that several source items use. <paramref name="usedBy"/> is asked about every item
        /// of the source's system, selected or not; only when all of its users are converted something is done. Only the first
        /// <paramref name="write"/> for a component runs.
        /// </summary>
        public void RetireShared(Component component, Func<SourceItem, bool> usedBy, Action<OpWriter> write) => throw new NotImplementedException();
    }

    /// <summary>Turns the selected items into a plan. Changes nothing.</summary>
    public sealed class Planner
    {
        public Planner(IReadOnlyList<ISystemAdapter> adapters, ITypeFinder types) => throw new NotImplementedException();
        public ConversionPlan Build(ScanResult scan, ConversionRequest request) => throw new NotImplementedException();
    }
}
