using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>What of a character comes to the ground.</summary>
    internal enum GroundBy
    {
        /// <summary>The lowest part of the body: the soles of someone who stands, the seat of someone who sits, the back of someone who lies.</summary>
        Body,
        /// <summary>The lower foot, whatever else is below it.</summary>
        Soles,
    }

    /// <summary>
    /// How deep a pose goes, measured on the meshes as they show: the skin, the clothes and the shoes, as far as they go along
    /// with the body. What hangs on bones of its own (a skirt, a tail, long hair) may well reach below the ground.
    /// </summary>
    internal static class PoseGround
    {
        /// <summary>Up to this many extra bones in a row belong to the body still: a twist, a breast, a toe. Not on the head.</summary>
        private const int kShort = 2;

        /// <summary>
        /// The height of the lowest point of the body in the pose the rig's copy stands in, in the avatar's space.
        /// <paramref name="without"/>: limbs left out, as bits.
        /// </summary>
        public static float Lowest(PoseRig rig, int without = 0)
        {
            float lowest = OfMeshes(rig, without);
            if (float.IsInfinity(lowest)) lowest = OfJoints(rig, without);
            return float.IsInfinity(lowest) ? 0f : lowest;
        }

        /// <summary>Without a mesh that tells: the joints, and what is under the feet.</summary>
        private static float OfJoints(PoseRig rig, int without)
        {
            float lowest = (without & 12) == 0 ? rig.LowestSole() : float.PositiveInfinity;
            foreach (var link in rig.Posed)
                if (link.IsHuman && Counts(rig, link, without)) lowest = Mathf.Min(lowest, link.Copy.position.y);
            return lowest;
        }

        private static float OfMeshes(PoseRig rig, int without)
        {
            float lowest = float.PositiveInfinity;
            var bySource = new Dictionary<Transform, Link>(rig.Links.Count);
            foreach (var link in rig.Links)
                if (link.Source != null) bySource[link.Source] = link;
            var root = rig.Links[0].Copy;
            var points = new List<Vector3>();
            // Skinned to the copy, which stands in the pose whether the avatar shows it or not; there for a moment only.
            var skin = new GameObject("Pose Ground") { hideFlags = HideFlags.HideAndDontSave }.AddComponent<SkinnedMeshRenderer>();
            var baked = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                skin.quality = SkinQuality.Bone4;
                foreach (var renderer in rig.Animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var mesh = renderer.sharedMesh;
                    if (mesh == null || mesh.vertexCount == 0 || !IsShown(renderer, rig.Animator) || !bySource.TryGetValue(renderer.transform, out var at)) continue;
                    var bones = renderer.bones;
                    var counts = mesh.GetBonesPerVertex();
                    var weights = mesh.GetAllBoneWeights();
                    bool skinned = bones.Length > 0 && counts.Length > 0, some = false;
                    var body = new bool[bones.Length];
                    for (int i = 0; i < bones.Length; i++)
                    {
                        var link = bones[i] != null && bySource.TryGetValue(bones[i], out var found) ? found : null;
                        some |= body[i] = link != null && Counts(rig, link, without);
                        bones[i] = link != null ? link.Copy : root;
                    }
                    if (skinned ? !some : !Counts(rig, at, without)) continue;

                    skin.transform.SetParent(skinned ? root : at.Copy, false);
                    skin.bones = skinned ? bones : new Transform[0];
                    skin.sharedMesh = mesh;
                    for (int shape = 0; shape < mesh.blendShapeCount; shape++) skin.SetBlendShapeWeight(shape, renderer.GetBlendShapeWeight(shape));
                    skin.BakeMesh(baked, true);
                    baked.GetVertices(points);

                    int next = 0;
                    for (int v = 0; v < points.Count; v++)
                    {
                        if (skinned)
                        {
                            float share = 0f;
                            for (int end = next + counts[v]; next < end; next++)
                            {
                                var weight = weights[next];
                                if (weight.boneIndex >= 0 && weight.boneIndex < body.Length && body[weight.boneIndex]) share += weight.weight;
                            }
                            if (share < 0.5f) continue;
                        }
                        lowest = Mathf.Min(lowest, (skinned ? points[v] : skin.transform.TransformPoint(points[v])).y);
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(skin.gameObject);
                Object.DestroyImmediate(baked);
            }
            return lowest;
        }

        /// <summary>Whether what hangs on a bone is the body's, and of no limb that is left out.</summary>
        private static bool Counts(PoseRig rig, Link link, int without)
        {
            int limb = rig.LimbOf(link);
            if (limb >= 0 && (without & 1 << limb) != 0) return false;
            int extras = 0;
            for (var each = link; each != null; each = each.Parent)
            {
                // An outfit that isn't merged has a skeleton of its own, which doesn't end at the body's: it stays as it is in the scene.
                if (each.IsHuman) return extras == 0 || each.Bone != HumanBodyBones.Head && each.Bone != HumanBodyBones.Neck && each.Bone != HumanBodyBones.Jaw && !Humanoid.IsEye(each.Bone);
                // A copy of a body's bone, one between two of them, and what only holds a mesh.
                if (each.Chain == null || each.IsBody) continue;
                if (each.Chain.Bones.Length > kShort || ++extras > kShort) return false;
            }
            return false;
        }

        /// <summary>Whether a mesh can be seen, the avatar's own object aside: it may well be switched off while it is posed.</summary>
        private static bool IsShown(SkinnedMeshRenderer renderer, Animator animator)
        {
            if (!renderer.enabled) return false;
            if (renderer.gameObject.activeInHierarchy) return true;
            if (animator.gameObject.activeInHierarchy) return false;
            for (var t = renderer.transform; t != null && t != animator.transform; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }
    }
}
