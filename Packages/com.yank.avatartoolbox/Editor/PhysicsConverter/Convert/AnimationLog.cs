using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    public enum BindingReason
    {
        /// <summary>The original is off or gone, so the curve does nothing any more.</summary>
        ComponentReplaced,
        /// <summary>The original is kept turned off, and the animation turns it on again.</summary>
        ReEnablesOriginal,
        /// <summary>The component has moved, so turning the old object on and off makes no difference to it.</summary>
        HostNoLongerMatters,
    }

    /// <summary>Animated properties of an object that will not work after the conversion.</summary>
    public sealed class BrokenBinding
    {
        public GameObject Object;
        /// <summary>The type the curve is bound to; GameObject for its active state.</summary>
        public Type Type;
        /// <summary>What the property's name starts with; null = all of that type.</summary>
        public string Property;
        public BindingReason Reason;
        /// <summary>The object with the new component; Null = the same one.</summary>
        public ObjectRef MovedTo;
    }

    public sealed class AnimationHit
    {
        public AnimationClip Clip;
        public string Path, Property;
        public Type Type;
        public BindingReason Reason;
        public SourceItem Item;
    }

    /// <summary>The bindings of all clips that the sources use, by object. Reads only.</summary>
    public sealed class AnimationIndex
    {
        public static AnimationIndex Build(IReadOnlyList<SourceRoot> roots) => throw new NotImplementedException();
        public bool Has(GameObject target, Type type, string propertyPrefix = null) => throw new NotImplementedException();
        public IReadOnlyList<AnimationHit> Match(BrokenBinding binding, SourceItem item) => throw new NotImplementedException();
    }
}
