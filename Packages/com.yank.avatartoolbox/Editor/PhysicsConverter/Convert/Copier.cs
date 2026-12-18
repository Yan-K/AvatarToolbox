using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>From an object to the one in the same place of the copy. Anything outside the copied roots stands for itself.</summary>
    public sealed class CopyMap
    {
        public static CopyMap Identity { get; } = new CopyMap();

        /// <summary>Null when the two sides don't have the same objects and components, with the place where they differ. Before the copy is changed.</summary>
        public static CopyMap Build(IReadOnlyList<(GameObject original, GameObject copy)> roots, out string difference) => throw new NotImplementedException();

        /// <summary>For a GameObject, Transform or Component; an asset stays as it is.</summary>
        public UnityEngine.Object Map(UnityEngine.Object original) => throw new NotImplementedException();
        public bool Covers(UnityEngine.Object original) => throw new NotImplementedException();
    }
}
