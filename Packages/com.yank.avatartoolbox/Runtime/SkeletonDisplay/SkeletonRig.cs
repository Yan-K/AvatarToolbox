#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace YanK
{
    /// <summary>
    /// The bones of one character: a Humanoid's own and the extra ones (hair, skirt and the like), which are all others its visible
    /// meshes hang on. One without an Animator stands for what lies below a <see cref="SkeletonDisplay"/> and belongs to no Humanoid:
    /// all it has are extra bones. It only reads them.
    /// </summary>
    internal sealed class SkeletonRig
    {
        /// <summary>So many of <see cref="Bones"/> are the body's.</summary>
        public const int BodyCount = (int)HumanBodyBones.LastBone;

        public readonly Transform Root;
        public readonly Animator Animator;
        public readonly bool IsBody;

        /// <summary>The body's by HumanBodyBones, then the extra ones. The avatar may lack some, and others may be gone meanwhile.</summary>
        public Transform[] Bones { get; private set; }
        /// <summary>For each of <see cref="Bones"/> which of them it hangs on, or -1.</summary>
        public int[] Parents { get; private set; }

        private static readonly int[] s_parents = new int[BodyCount], s_sides = new int[BodyCount];
        private static readonly Dictionary<Transform, int> s_index = new Dictionary<Transform, int>();
        private static readonly List<SkinnedMeshRenderer> s_renderers = new List<SkinnedMeshRenderer>();
        /// <summary>Counts how often anything in the hierarchy has changed.</summary>
        private static int s_changes;

        private bool _hasExtras;
        private int _stamp;
        private double _nextLook;

        static SkeletonRig()
        {
            for (int i = 0; i < BodyCount; i++)
            {
                s_parents[i] = HumanTrait.GetParentBone(i);
                string name = ((HumanBodyBones)i).ToString();
                s_sides[i] = name.StartsWith("Left", StringComparison.Ordinal) ? 1 : name.StartsWith("Right", StringComparison.Ordinal) ? 2 : 0;
            }
            EditorApplication.hierarchyChanged += () => s_changes++;
        }

        private SkeletonRig(Transform root, Animator animator)
        {
            Root = root;
            Animator = animator;
            IsBody = animator != null;
        }

        /// <summary>The one of these that is for this character, or a new one.</summary>
        public static SkeletonRig From(List<SkeletonRig> known, Transform root, Animator animator)
        {
            foreach (var rig in known)
                if (rig.Root == root && rig.Animator == animator && rig.IsBody == (animator != null)) return rig;
            return new SkeletonRig(root, animator);
        }

        // ── Which bones ──

        public static bool IsHumanoid(Animator animator) => animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;

        /// <summary>The Humanoid something is a part of, or null.</summary>
        public static Animator HumanoidOf(Component part)
        {
            for (var at = part.transform; at != null; at = at.parent)
                if (at.TryGetComponent(out Animator animator) && IsHumanoid(animator)) return animator;
            return null;
        }

        public static bool IsFinger(int bone) => bone >= (int)HumanBodyBones.LeftThumbProximal && bone <= (int)HumanBodyBones.RightLittleDistal;

        /// <summary>Eyes and jaw never show.</summary>
        public static bool IsLeftOut(int bone) => bone == (int)HumanBodyBones.LeftEye || bone == (int)HumanBodyBones.RightEye || bone == (int)HumanBodyBones.Jaw;

        /// <summary>0 middle, 1 left, 2 right. An extra bone counts as middle.</summary>
        public static int SideOf(int bone) => bone < BodyCount ? s_sides[bone] : 0;

        // ── Finding them ──

        public bool IsShown => Root != null && Root.gameObject.activeInHierarchy && (!IsBody || Animator != null);

        /// <summary>Brings <see cref="Bones"/> up to date, looking for changes once a second. false: there are none, or the Animator can't tell yet.</summary>
        public bool Find(bool extras)
        {
            double now = EditorApplication.timeSinceStartup;
            if (Bones != null && (_hasExtras || !extras))
            {
                if (now < _nextLook) return true;
                _nextLook = now + 1.0;
                if (Stamp() == _stamp) return true;
            }
            _nextLook = now + 1.0;
            _hasExtras = extras;
            _stamp = Stamp();
            Read();
            return Bones != null;
        }

        /// <summary>Another number when the avatar, the hierarchy or the meshes that show have changed.</summary>
        private int Stamp()
        {
            int stamp = s_changes * 31 + (IsBody && Animator.avatar != null ? Animator.avatar.GetHashCode() : 0);
            if (!_hasExtras) return stamp;
            Root.GetComponentsInChildren(false, s_renderers);
            foreach (var renderer in s_renderers)
            {
                if (!renderer.enabled) continue;
                var mesh = renderer.sharedMesh;
                stamp = (stamp * 31 + renderer.GetHashCode()) * 31 + (mesh != null ? mesh.GetHashCode() : 0);
            }
            s_renderers.Clear();
            return stamp;
        }

        private void Read()
        {
            Bones = null;
            Parents = null;
            var bones = new List<Transform>(BodyCount);
            bool any = !IsBody, human = IsBody && Animator.isHuman;
            for (int i = 0; i < BodyCount; i++)
            {
                var bone = human ? Animator.GetBoneTransform((HumanBodyBones)i) : null;
                any |= bone != null;
                bones.Add(bone);
            }
            if (!any) return;

            s_index.Clear();
            for (int i = 0; i < BodyCount; i++)
                if (bones[i] != null) s_index[bones[i]] = i;
            if (_hasExtras)
            {
                Root.GetComponentsInChildren(false, s_renderers);
                foreach (var renderer in s_renderers)
                {
                    if (!renderer.enabled || !Owns(renderer)) continue;
                    // Most meshes of an avatar name the same bones again.
                    foreach (var bone in renderer.bones)
                        if (bone != null && s_index.TryAdd(bone, bones.Count)) bones.Add(bone);
                }
                s_renderers.Clear();
            }

            Bones = bones.ToArray();
            Parents = new int[Bones.Length];
            for (int i = 0; i < Bones.Length; i++) Parents[i] = i < BodyCount ? BodyParentOf(i) : ParentOf(Bones[i]);
            s_index.Clear();
        }

        /// <summary>What hangs on a Humanoid below this character, or below another Skeleton Display, is theirs.</summary>
        private bool Owns(Component part)
        {
            var humanoid = HumanoidOf(part);
            if (IsBody) return humanoid == Animator;
            var display = SkeletonDisplay.Of(part);
            return humanoid == null && display != null && display.transform == Root;
        }

        private int BodyParentOf(int bone)
        {
            for (int i = s_parents[bone]; i >= 0; i = s_parents[i])
                if (Bones[i] != null) return i;
            return -1;
        }

        /// <summary>The nearest above it that is a bone too.</summary>
        private static int ParentOf(Transform bone)
        {
            for (var at = bone.parent; at != null; at = at.parent)
                if (s_index.TryGetValue(at, out int index)) return index;
            return -1;
        }
    }
}
#endif
