using System;
using System.Collections.Generic;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>Which bones belong to a chain, by the rules of the system it is read from.</summary>
    public sealed class WalkRules
    {
        public ForkMode Fork;
        /// <summary>What the user excluded; all under it is left out as well.</summary>
        public ICollection<Transform> Exclusions = Array.Empty<Transform>();
        /// <summary>True for the top of a branch that does not belong to the chain, as another component's root. Null = none.</summary>
        public Func<Transform, bool> Skip;
        /// <summary>Given a bone at the end and its parent object (null for an object at the top of the scene): where the chain goes on without an object, in the bone's local space. Null = it ends there.</summary>
        public Func<Transform, Transform, Vector3?> End;
    }

    public static class ChainWalk
    {
        /// <summary>The names of the objects this tool adds. A number may follow.</summary>
        public const string ColliderName = "YPC Collider", EndName = "YPC End";

        // In the world. MagicaCloth2 tells the objects under a root apart by their places, so ends that are closer than this get mixed
        // up, and nobody can see the difference.
        private const float kSamePlace = 1e-4f;

        // All components that can end up on an object added for a collider, whichever of the systems are installed.
        private static readonly HashSet<string> kColliders = new HashSet<string>
        {
            "VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBoneCollider",
            "DynamicBoneCollider", "DynamicBonePlaneCollider",
            "UniVRM10.VRM10SpringBoneCollider", "UniVRM10.VRM10SpringBoneColliderGroup", "VRM.VRMSpringBoneColliderGroup",
            "MagicaCloth2.MagicaSphereCollider", "MagicaCloth2.MagicaCapsuleCollider", "MagicaCloth2.MagicaPlaneCollider",
            "ImitatedPhysicsCollider",
            "YanK.Yasp.YaspCollider",
        };

        /// <summary>
        /// The bones under a root with their places and lengths, and which of them are fixed and which turn. The tops of the
        /// branches left out by <see cref="WalkRules.Skip"/> or because this tool added them go into <paramref name="implied"/>.
        /// Call <see cref="FillAxes"/> once all chains of the set are there.
        /// </summary>
        public static Chain Build(Transform root, WalkRules rules, ICollection<Transform> implied)
        {
            var chain = new Chain { Root = root };
            Add(chain, new BoneSample { Bone = root, Position = root.position, Anchored = true }, rules, implied);
            return chain;
        }

        private static void Add(Chain chain, BoneSample sample, WalkRules rules, ICollection<Transform> implied)
        {
            int index = chain.Bones.Count;
            chain.Bones.Add(sample);

            var bone = sample.Bone;
            var children = new List<Transform>();
            foreach (Transform child in bone)
            {
                if (rules.Exclusions.Contains(child)) continue;
                if (HelperOf(child) == HelperKind.Collider || rules.Skip != null && rules.Skip(child))
                {
                    if (!implied.Contains(child)) implied.Add(child);
                    continue;
                }
                children.Add(child);
            }

            if (children.Count == 0)
            {
                // What an earlier conversion added for this end is the end, and not one more bone that goes on from there.
                bool isEnd = index > 0 && SpringBones.IsAddedEnd(bone) && rules.End?.Invoke(bone.parent, bone.parent.parent) is Vector3 place && IsSameEnd(bone.parent, place, bone.localPosition);
                var end = isEnd ? null : rules.End?.Invoke(bone, bone.parent);
                if (!end.HasValue) return;
                sample.Rotates = true;
                chain.Bones.Add(Below(sample, index, null, bone.TransformPoint(end.Value), end.Value));
                return;
            }

            bool fork = children.Count > 1;
            sample.Rotates = !fork || rules.Fork == ForkMode.First || rules.Fork == ForkMode.Average;
            for (int i = 0; i < children.Count; i++)
            {
                var child = Below(sample, index, children[i], children[i].position, Vector3.zero);
                child.Anchored = fork && (rules.Fork == ForkMode.Ignore || rules.Fork == ForkMode.First && i > 0);
                Add(chain, child, rules, implied);
            }
        }

        private static BoneSample Below(BoneSample parent, int index, Transform bone, Vector3 position, Vector3 localOffset) => new BoneSample
        {
            Bone = bone,
            Parent = index,
            Depth = parent.Depth + 1,
            Position = position,
            LocalOffset = localOffset,
            Length = Vector3.Distance(parent.Position, position),
        };

        /// <summary>The places on every axis. An axis that has no length at all is 0 everywhere.</summary>
        public static void FillAxes(ChainSet set)
        {
            int deepest = 0;
            float longestRun = 0f;
            foreach (var chain in set.Chains)
            {
                float longest = 0f;
                foreach (var bone in chain.Bones)
                {
                    var parent = bone.Parent >= 0 ? chain.Bones[bone.Parent].Axis : default;
                    bone.Axis = new AxisPosition { Length = parent.Length + bone.Length, ComponentDepth = bone.Anchored ? 0f : parent.ComponentDepth + bone.Length };
                    longest = Mathf.Max(longest, bone.Axis.Length);
                    longestRun = Mathf.Max(longestRun, bone.Axis.ComponentDepth);
                    deepest = Mathf.Max(deepest, bone.Depth);
                }
                foreach (var bone in chain.Bones) bone.Axis.Length = Share(bone.Axis.Length, longest);
            }
            foreach (var chain in set.Chains)
                foreach (var bone in chain.Bones)
                {
                    bone.Axis.ComponentDepth = Share(bone.Axis.ComponentDepth, longestRun);
                    bone.Axis.JointIndex = Share(bone.Depth, deepest);
                    bone.Axis.BoneIndex = Share(bone.Depth - 1, deepest - 1);
                    bone.Axis.ParentJoint = Share(bone.Depth - 1, deepest);
                }
        }

        private static float Share(float part, float whole) => whole > 0f ? Mathf.Clamp01(part / whole) : 0f;

        /// <summary>
        /// The simulated segments in pieces without branches, as indices of <see cref="Chain.Bones"/>. A piece starts with the
        /// joint it hangs on, a fixed one or the one where it branches off, and has at least one segment.
        /// </summary>
        public static List<int[]> LinearRuns(Chain chain)
        {
            var children = new List<int>[chain.Bones.Count];
            for (int i = 0; i < children.Length; i++)
            {
                children[i] = new List<int>();
                if (!chain.Bones[i].Anchored) children[chain.Bones[i].Parent].Add(i);
            }

            var runs = new List<int[]>();
            for (int i = 0; i < children.Length; i++)
            {
                if (!chain.Bones[i].Anchored && children[i].Count < 2) continue;
                foreach (int first in children[i])
                {
                    var run = new List<int> { i, first };
                    for (int last = first; children[last].Count == 1; run.Add(last)) last = children[last][0];
                    runs.Add(run.ToArray());
                }
            }
            return runs;
        }

        /// <summary>The bones that the simulation moves or turns, each once.</summary>
        public static IEnumerable<Transform> Simulated(ChainSet set)
        {
            var seen = new HashSet<Transform>();
            foreach (var chain in set.Chains)
                foreach (var sample in chain.Bones)
                    if (sample.Bone && (sample.Rotates || !sample.Anchored) && seen.Add(sample.Bone)) yield return sample.Bone;
        }

        /// <summary>Whether two ends on a bone, in its local space, are in the same place.</summary>
        public static bool IsSameEnd(Transform bone, Vector3 a, Vector3 b) => Vector3.Distance(bone.TransformPoint(a), bone.TransformPoint(b)) <= kSamePlace;

        /// <summary>
        /// The object that an earlier conversion added for an end in this place; null when there is none. A chain that was there at
        /// that time and was not converted leaves it out, so such a chain still has an end without an object there.
        /// </summary>
        public static Transform EndAt(Transform bone, Vector3 localOffset)
        {
            foreach (Transform child in bone)
                if (SpringBones.IsAddedEnd(child) && IsSameEnd(bone, child.localPosition, localOffset)) return child;
            return null;
        }

        /// <summary>
        /// What this tool added the object for in an earlier conversion, if it did. Goes by the name and by what is on it: an
        /// object with children or with other components is the user's.
        /// </summary>
        public static HelperKind HelperOf(Transform t)
        {
            bool collider = t.name.StartsWith(ColliderName, StringComparison.Ordinal), end = t.name.StartsWith(EndName, StringComparison.Ordinal);
            if (!collider && !end || t.childCount > 0) return HelperKind.None;
            foreach (var component in t.GetComponents<Component>())
            {
                if (component is Transform) continue;
                if (end || !component || !kColliders.Contains(component.GetType().FullName)) return HelperKind.None;
            }
            return collider ? HelperKind.Collider : HelperKind.EndBone;
        }
    }
}
