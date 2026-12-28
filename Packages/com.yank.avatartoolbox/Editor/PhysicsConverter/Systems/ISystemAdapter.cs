using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Reads the components of one system into the models, and plans how to write any model as components of that system. Nothing
    /// here may change a scene, an asset or a source component, or call a method of one: changes go through
    /// <see cref="PlanContext.Ops"/>. Exceptions are caught by the caller and become an error of the item.
    /// </summary>
    public interface ISystemAdapter
    {
        SystemId Id { get; }
        Category Category { get; }
        /// <summary>The name of the product, which is not translated.</summary>
        string DisplayName { get; }
        /// <summary>All types it reads or adds.</summary>
        IReadOnlyList<TypeSpec> Types { get; }

        /// <summary><see cref="TypeCheck.Status"/> does most of it.</summary>
        SystemStatus Check(ITypeFinder types);

        /// <summary>Adds the component to the context if it is a source of this system, several times if it has several elements. Does nothing otherwise.</summary>
        void Find(Component component, ScanContext context);

        /// <summary>Null when it can't be read and the reason has been reported. The target is not known yet, so no issue can name it.</summary>
        SourceModel Read(SourceItem item, ReadContext context);

        /// <summary>Plans how to write the item's model, read from any system, as this one. Every field is written, also those at their default: defaults change with the version.</summary>
        void Plan(SourceItem item, PlanContext context);

        /// <summary>
        /// What to do with the original, for each item that is converted. <paramref name="mode"/> is KeepDisabled or Delete. What
        /// other items use as well goes through <see cref="PlanContext.RetireShared"/>.
        /// </summary>
        void Retire(SourceItem item, OriginalMode mode, PlanContext context);
    }

    public interface IPhysicsAdapter : ISystemAdapter
    {
        bool IsCollider(Component component);
        IReadOnlyList<ColliderSpec> ReadCollider(Component collider, ReadContext context);

        /// <summary>
        /// What to put in the chain's list: usually new collider components, but objects that were already there are fine too, as
        /// the Transforms that JigglePhysics takes. Empty when it can't be done and the reason has been reported.
        /// </summary>
        IReadOnlyList<ObjectRef> PlanCollider(ColliderSpec collider, PlanContext context);

        /// <summary>
        /// Called when all items are planned, to write the exclusions of the source and the added objects that ended up in the
        /// chains. Exactly once for every new component, with no helpers if there are none; for one that was there before only
        /// when there are helpers in its chains.
        /// </summary>
        void PlanExclusions(PlannedChains chains, IReadOnlyList<ObjectRef> helpers, PlanContext context);
    }

    /// <summary>For a system in which one component can take care of several roots.</summary>
    public interface IMergingAdapter : IPhysicsAdapter
    {
        /// <summary>Whether the installed version can. Only asked when it can be written at all.</summary>
        bool TakesSeveralRoots(ITypeFinder types);

        /// <summary>
        /// Plans several items in one go, so that they share components. When the user has picked them, all of them do, whatever
        /// it changes, and the first one's settings count. Otherwise only those that swing the same in one: the others get what
        /// <see cref="ISystemAdapter.Plan"/> gives them, without a word.
        /// </summary>
        void PlanTogether(MergeContext merge);
    }

    public interface IConstraintAdapter : ISystemAdapter
    {
        /// <summary>How many of one kind an object can have; int.MaxValue when there is no limit.</summary>
        int MaxPerTarget { get; }
    }

    /// <summary>
    /// For a system whose result needs something in the open scenes. The window asks again whenever a scene changes, without
    /// scanning or planning, so it has to be quick and may not read the sources' components.
    /// </summary>
    public interface ISceneCheck
    {
        /// <summary>What the open scenes lack for items of these roots to work once converted to this system; empty when nothing.</summary>
        IReadOnlyList<Issue> CheckScenes(IEnumerable<SourceRoot> roots, ITypeFinder types);

        /// <summary>
        /// Adds what <see cref="CheckScenes"/> finds missing, and what the conversion assumes the scene to have, with Undo, after
        /// items of these roots were converted to this system. Only when it is missing; nothing for prefab files, which are in no
        /// scene. Returns what it added.
        /// </summary>
        IReadOnlyList<Component> AddToScenes(IEnumerable<SourceRoot> roots, ITypeFinder types);
    }

    public sealed class PlannedChains
    {
        /// <summary>A new component, or one that was there before and is not being converted.</summary>
        public ObjectRef Component;
        public ChainSet Model;
        /// <summary>Those of the model that this component takes care of.</summary>
        public IReadOnlyList<Chain> Chains;
    }

    /// <summary>Something that can be converted: a component, or one element of it.</summary>
    public sealed class SourceItem
    {
        public SystemId System;
        public SourceRoot Root;
        /// <summary>Never null.</summary>
        public Component Component;
        /// <summary>Index of the element when a component has several (Springs of VRM 1.0); −1 = the whole component.</summary>
        public int Element = -1;
        /// <summary>Null when it could not be read.</summary>
        public SourceModel Model;
        /// <summary>From scanning and reading.</summary>
        public readonly List<Issue> Issues = new List<Issue>();
    }
}
