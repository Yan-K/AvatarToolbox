using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YanK.PoseEditor
{
    /// <summary>A transform under the avatar and its twin in the rig's copy.</summary>
    internal sealed class Link
    {
        public int Index;
        public Transform Source, Copy;
        public string Path;
        /// <summary>LastBone: no humanoid bone.</summary>
        public HumanBodyBones Bone = HumanBodyBones.LastBone;
        /// <summary>A mesh is skinned to it.</summary>
        public bool Skinned;
        /// <summary>The nearest bone above it that a line is drawn from, or null.</summary>
        public Link Parent;
        /// <summary>Its local transform in the scene pose.</summary>
        public Vector3 Position, Scale;
        public Quaternion Rotation;

        public bool IsHuman => Bone != HumanBodyBones.LastBone;
        public string Label => IsHuman ? PoseText.Bone(Bone) : Copy.name;
    }

    /// <summary>
    /// A bare copy of the avatar's transforms at the origin, posed through Mecanim's muscles. Everything is worked out on
    /// it, in the avatar's own space; the avatar only ever gets the result, so what shows is what the saved clip plays.
    /// </summary>
    internal sealed class PoseRig : IDisposable
    {
        public readonly Animator Animator;
        public readonly Avatar Avatar;
        /// <summary>Metres the body moves per unit of <see cref="PoseData.bodyPosition"/>.</summary>
        public readonly float Scale;
        public readonly List<Link> Links = new List<Link>();
        /// <summary>Skinned bones that are no humanoid ones.</summary>
        public readonly List<Link> Extras = new List<Link>();
        /// <summary>The links a humanoid pose moves: the humanoid bones and what lies between them and the root.</summary>
        public readonly List<Link> Posed = new List<Link>();

        private readonly Transform _root;
        private readonly Link[] _bones = new Link[Humanoid.BoneCount];
        private readonly Quaternion[] _axes = new Quaternion[Humanoid.BoneCount];
        private readonly Vector3[] _eyeForward = new Vector3[2];
        private readonly Vector3[] _soles = new Vector3[4];
        private readonly Vector3[] _home = new Vector3[4], _homeSide = new Vector3[4];
        private readonly Dictionary<string, Link> _byPath = new Dictionary<string, Link>(StringComparer.Ordinal);
        private readonly HumanPoseHandler _handler;
        private readonly List<Link> _turned = new List<Link>();
        private HumanPose _set, _read;

        private static readonly MethodInfo s_postRotation = typeof(Avatar).GetMethod("GetPostRotation",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(int) }, null);

        public static PoseRig Create(Animator animator, out string error)
        {
            error = Problem(animator);
            return animator != null && error == null ? new PoseRig(animator) : null;
        }

        /// <summary>Why an avatar can't be posed, for the user to read; null when it can.</summary>
        public static string Problem(Animator animator)
        {
            if (animator == null) return null;
            if (EditorUtility.IsPersistent(animator)) return PoseText.T("ypeNotInScene", "Use an avatar in the scene.");
            bool human = animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
            return human ? null : PoseText.T("ypeNotHumanoid", "The avatar has to be a Humanoid.");
        }

        private PoseRig(Animator animator)
        {
            Animator = animator;
            Avatar = animator.avatar;
            _root = Copy(animator.transform, null, null, string.Empty);
            _root.localPosition = Vector3.zero;
            _root.localRotation = Quaternion.identity;
            _root.localScale = Vector3.one;
            FindBones();
            FindExtras();

            _handler = new HumanPoseHandler(Avatar, _root);
            _set = new HumanPose { muscles = new float[Humanoid.MuscleCount] };
            _read = new HumanPose { muscles = new float[Humanoid.MuscleCount] };

            // All muscles at 0: the head upright, the eyes straight ahead.
            var zero = new PoseData();
            Set(zero);
            Vector3 hips = Hips.position;
            for (int side = 0; side < 2; side++)
            {
                var eye = this[side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye];
                if (eye != null) _eyeForward[side] = Quaternion.Inverse(eye.rotation) * Vector3.forward;
            }
            zero.bodyPosition = Vector3.right;
            Set(zero);
            float moved = (Hips.position - hips).magnitude;
            Scale = moved > 1e-4f ? moved : Mathf.Max(0.01f, animator.humanScale);
            TPose();
            MeasureSoles();
            MeasureHomes();
            CaptureScene();
        }

        public void Dispose()
        {
            _handler?.Dispose();
            if (_root != null) Object.DestroyImmediate(_root.gameObject);
        }

        public bool IsValid => _root != null && Animator != null && Animator.avatar == Avatar;
        public Transform this[HumanBodyBones bone] => _bones[(int)bone]?.Copy;
        public Link LinkOf(HumanBodyBones bone) => bone >= 0 && bone < HumanBodyBones.LastBone ? _bones[(int)bone] : null;
        public Transform Hips => _bones[(int)HumanBodyBones.Hips].Copy;
        public Link Find(Transform source) => Links.Find(l => l.Source == source);
        public Link Find(string path) => _byPath.TryGetValue(path, out var link) ? link : null;
        public bool HasEyes => this[HumanBodyBones.LeftEye] != null || this[HumanBodyBones.RightEye] != null;

        /// <summary>Mecanim's frame of a bone: X along it (twist), Y and Z the two ways it swings. Null when Unity doesn't tell.</summary>
        public Quaternion? Frame(HumanBodyBones bone) =>
            this[bone] != null && s_postRotation != null ? this[bone].rotation * _axes[(int)bone] : (Quaternion?)null;

        public Vector3 EyeForward(int side) => this[side == 0 ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye].rotation * _eyeForward[side];

        // ── Building the copy ──

        private Transform Copy(Transform source, Transform parent, Link above, string path)
        {
            var copy = new GameObject(source.name) { hideFlags = HideFlags.HideAndDontSave }.transform;
            if (parent != null) copy.SetParent(parent, false);
            var link = new Link { Index = Links.Count, Source = source, Copy = copy, Path = path, Parent = above };
            Links.Add(link);
            if (!_byPath.ContainsKey(path)) _byPath[path] = link;
            Pull(link);
            for (int i = 0; i < source.childCount; i++)
            {
                var child = source.GetChild(i);
                Copy(child, copy, link, path.Length == 0 ? child.name : path + "/" + child.name);
            }
            return copy;
        }

        /// <summary>Takes a transform as it stands in the scene.</summary>
        private static void Pull(Link link)
        {
            if (link.Source == null || link.Copy.parent == null) return;
            link.Copy.localPosition = link.Position = link.Source.localPosition;
            link.Copy.localRotation = link.Rotation = link.Source.localRotation;
            link.Copy.localScale = link.Scale = link.Source.localScale;
        }

        private void FindBones()
        {
            // Asked on the copy: an avatar that is switched off in the scene doesn't answer.
            var animator = _root.gameObject.AddComponent<Animator>();
            animator.avatar = Avatar;
            for (int b = 0; b < Humanoid.BoneCount; b++)
            {
                var t = animator.GetBoneTransform((HumanBodyBones)b);
                var link = t != null ? Links.Find(l => l.Copy == t) : null;
                if (link == null) continue;
                link.Bone = (HumanBodyBones)b;
                _bones[b] = link;
                _axes[b] = s_postRotation != null ? (Quaternion)s_postRotation.Invoke(Avatar, new object[] { b }) : Quaternion.identity;
            }
            Object.DestroyImmediate(animator);

            var between = new HashSet<Link>();
            foreach (var bone in _bones)
                for (var l = bone; l != null && l.Parent != null && between.Add(l);) l = l.Parent;
            foreach (var link in Links)
                if (between.Contains(link)) Posed.Add(link);
        }

        private void FindExtras()
        {
            var bySource = new Dictionary<Transform, Link>(Links.Count);
            foreach (var link in Links) bySource[link.Source] = link;
            foreach (var renderer in Animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var bone in renderer.bones)
                    if (bone != null && bySource.TryGetValue(bone, out var link)) link.Skinned = true;
            foreach (var link in Links)
                if (link.Skinned && !link.IsHuman && link.Parent != null && !Posed.Contains(link)) Extras.Add(link);
            // Parents were the transforms' own so far; a line goes from bone to bone.
            var parents = new Link[Links.Count];
            foreach (var link in Links)
            {
                var above = link.Parent;
                while (above != null && !above.IsHuman && !above.Skinned) above = above.Parent;
                parents[link.Index] = above;
            }
            foreach (var link in Links) link.Parent = parents[link.Index];
        }

        // ── Posing ──

        /// <summary>Poses the copy.</summary>
        public void Set(PoseData pose)
        {
            foreach (var link in _turned) link.Copy.localRotation = link.Rotation;
            _turned.Clear();
            SetBody(pose);
            foreach (var extra in pose.extras)
            {
                var link = Find(extra.path);
                if (link == null || link.IsHuman) continue;
                link.Copy.localRotation = extra.rotation;
                _turned.Add(link);
            }
        }

        private void SetBody(PoseData pose)
        {
            Array.Copy(pose.muscles, _set.muscles, Humanoid.MuscleCount);
            _set.bodyPosition = pose.bodyPosition;
            _set.bodyRotation = pose.bodyRotation;
            _handler.SetHumanPose(ref _set);
        }

        /// <summary>Only the muscles and the body, for trying poses out: where the hips end up is left open.</summary>
        public void Try(PoseData pose) => SetBody(pose);

        /// <summary>
        /// Poses the copy with the hips where they are given. Mecanim hangs a pose on its centre of mass, which every limb
        /// moves, so the body frame is worked back from where the hips ended up.
        /// </summary>
        public void Settle(PoseData pose, Vector3 hipsPosition, Quaternion hipsRotation)
        {
            SetBody(pose);
            var toBody = Quaternion.Inverse(pose.bodyRotation);
            Quaternion turn = toBody * Hips.rotation;
            Vector3 offset = toBody * (Hips.position - pose.bodyPosition * Scale);
            pose.bodyRotation = (hipsRotation * Quaternion.Inverse(turn)).normalized;
            pose.bodyPosition = (hipsPosition - pose.bodyRotation * offset) / Scale;
            SetBody(pose);
        }

        /// <summary>
        /// Reads the copy's transforms back into <paramref name="pose"/>: only the muscles in <paramref name="edited"/> (the
        /// rest keep their exact values), and the hips stay. The copy then stands as those muscles can show it.
        /// </summary>
        public void Commit(PoseData pose, int[] edited, Func<int, float, float> limit = null)
        {
            Vector3 position = Hips.position;
            Quaternion rotation = Hips.rotation;
            _handler.GetHumanPose(ref _read);
            foreach (int m in edited)
            {
                float value = _read.muscles[m];
                if (float.IsNaN(value) || float.IsInfinity(value)) continue;
                pose.muscles[m] = limit != null ? limit(m, value) : value;
            }
            pose.bodyPosition = _read.bodyPosition;
            pose.bodyRotation = _read.bodyRotation.normalized;
            Settle(pose, position, rotation);
        }

        /// <summary>Reads the whole pose off the copy's transforms.</summary>
        private void ReadAll(PoseData pose)
        {
            _handler.GetHumanPose(ref _read);
            Array.Copy(_read.muscles, pose.muscles, Humanoid.MuscleCount);
            pose.bodyPosition = _read.bodyPosition;
            pose.bodyRotation = _read.bodyRotation.normalized;
        }

        // ── Where a pose can start ──

        /// <summary>The avatar as it stands in the scene; only while nothing drives it.</summary>
        public PoseData CaptureScene()
        {
            foreach (var link in Links) Pull(link);
            _turned.Clear();
            var pose = new PoseData();
            ReadAll(pose);
            return pose;
        }

        private void BackToScene()
        {
            foreach (var link in Links)
            {
                if (link.Copy.parent == null) continue;
                link.Copy.localPosition = link.Position;
                link.Copy.localRotation = link.Rotation;
                link.Copy.localScale = link.Scale;
            }
            _turned.Clear();
        }

        /// <summary>The pose the meshes were skinned in, from their bind poses; bones no mesh uses stay as in the scene.</summary>
        public PoseData BindPose()
        {
            BackToScene();
            var bind = new Dictionary<HumanBodyBones, Matrix4x4>();
            var byBone = new Dictionary<Transform, HumanBodyBones>();
            foreach (var link in _bones)
                if (link != null) byBone[link.Source] = link.Bone;
            var toRoot = Animator.transform.worldToLocalMatrix;
            var renderers = Animator.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null)
                .OrderByDescending(r => r.bones.Count(b => b != null && byBone.ContainsKey(b)));
            foreach (var renderer in renderers)
            {
                var bones = renderer.bones;
                var poses = renderer.sharedMesh.bindposes;
                var mesh = toRoot * renderer.transform.localToWorldMatrix;
                for (int i = 0; i < bones.Length && i < poses.Length; i++)
                {
                    if (bones[i] == null || !byBone.TryGetValue(bones[i], out var bone) || bind.ContainsKey(bone)) continue;
                    if (Mathf.Abs(poses[i].determinant) > 1e-12f) bind[bone] = mesh * poses[i].inverse;
                }
            }
            foreach (var link in Posed)
            {
                if (!link.IsHuman || !bind.TryGetValue(link.Bone, out var m)) continue;
                link.Copy.rotation = m.rotation;
                if (link.Bone == HumanBodyBones.Hips) link.Copy.position = m.GetColumn(3);
            }
            return ReadOver();
        }

        /// <summary>The T-pose set up in the avatar asset.</summary>
        public PoseData TPose()
        {
            BackToScene();
            var skeleton = new Dictionary<string, SkeletonBone>(StringComparer.Ordinal);
            foreach (var bone in Avatar.humanDescription.skeleton) skeleton[bone.name] = bone;
            foreach (var link in Posed)
            {
                if (!skeleton.TryGetValue(link.Copy.name, out var bone)) continue;
                link.Copy.localRotation = bone.rotation;
                if (link.Bone == HumanBodyBones.Hips) link.Copy.localPosition = bone.position;
            }
            return ReadOver();
        }

        /// <summary>The pose on the copy's transforms, with the hips where they are.</summary>
        private PoseData ReadOver()
        {
            Vector3 position = Hips.position;
            Quaternion rotation = Hips.rotation;
            var pose = new PoseData();
            ReadAll(pose);
            Settle(pose, position, rotation);
            return pose;
        }

        /// <summary>One moment of a clip played on the copy: for generic clips, and humanoid ones without the body's curves.</summary>
        public PoseData Sample(AnimationClip clip, float time, bool humanoid)
        {
            BackToScene();
            Animator animator = null;
            if (humanoid)
            {
                animator = _root.gameObject.AddComponent<Animator>();
                animator.applyRootMotion = false;
                animator.avatar = Avatar;
            }
            clip.SampleAnimation(_root.gameObject, time);
            _root.localPosition = Vector3.zero;
            _root.localRotation = Quaternion.identity;
            _root.localScale = Vector3.one;
            var pose = new PoseData();
            ReadAll(pose);
            if (animator != null) Object.DestroyImmediate(animator);
            BackToScene();
            return pose;
        }

        // ── Ground ──

        /// <summary>Under each ankle and toe joint, where the ground is in the T-pose, in the bone's own space.</summary>
        private void MeasureSoles()
        {
            for (int i = 0; i < 4; i++)
            {
                var t = this[kSoleBones[i]];
                if (t != null) _soles[i] = Quaternion.Inverse(t.rotation) * new Vector3(0f, -t.position.y, 0f);
            }
        }

        private static readonly HumanBodyBones[] kSoleBones =
            { HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes };

        /// <summary>The height of the lowest sole.</summary>
        public float LowestSole()
        {
            float lowest = float.PositiveInfinity;
            for (int i = 0; i < 4; i++)
            {
                var t = this[kSoleBones[i]];
                if (t != null) lowest = Mathf.Min(lowest, (t.position + t.rotation * _soles[i]).y);
            }
            return lowest;
        }

        // ── Which way elbows and knees point ──

        /// <summary>Per limb a direction well inside its range, and one across it, in the space of the bone it hangs on.</summary>
        private void MeasureHomes()
        {
            foreach (var limb in Humanoid.Limbs)
            {
                if (this[limb.Upper] == null) continue;
                var toAbove = Quaternion.Inverse(this[limb.Upper].parent.rotation);
                float out_ = limb.Index % 2 == 0 ? -1f : 1f;
                Vector3 way = (limb.Leg ? new Vector3(0f, -1f, 0.3f) : new Vector3(0.6f * out_, -0.3f, 0.75f)).normalized;
                _home[limb.Index] = toAbove * way;
                _homeSide[limb.Index] = toAbove * Vector3.Cross(way, limb.Leg ? Vector3.forward : Vector3.up).normalized;
            }
        }

        /// <summary>
        /// A direction across <paramref name="way"/> (from a limb's root to its end) that depends on nothing but that way: an
        /// elbow or knee kept at one angle to it points the same way again whenever the hand or foot comes back, whatever the
        /// path.
        /// </summary>
        public Vector3 Across(Limb limb, Vector3 way)
        {
            var above = this[limb.Upper].parent.rotation;
            return Quaternion.FromToRotation(above * _home[limb.Index], way) * (above * _homeSide[limb.Index]);
        }

        // ── Clips ──

        /// <summary>
        /// The IK goals of the copy's pose as clips hold them, in the order of <see cref="Humanoid.Goals"/>: 7 values each, in
        /// the body's space. A foot's is at its sole. Null when Unity doesn't tell the bones' frames.
        /// </summary>
        public float[] Goals(PoseData pose)
        {
            if (s_postRotation == null) return null;
            var bones = new[] { HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftHand, HumanBodyBones.RightHand };
            var values = new float[28];
            var toBody = Quaternion.Inverse(pose.bodyRotation);
            for (int i = 0; i < 4; i++)
            {
                if (this[bones[i]] == null) return null;
                Quaternion frame = Frame(bones[i]).Value;
                Vector3 point = this[bones[i]].position;
                if (i < 2) point += frame * Vector3.right * (i == 0 ? Animator.leftFeetBottomHeight : Animator.rightFeetBottomHeight);
                Vector3 t = toBody * (point - pose.bodyPosition * Scale) / Scale;
                Quaternion q = toBody * frame;
                for (int k = 0; k < 3; k++) values[i * 7 + k] = t[k];
                for (int k = 0; k < 4; k++) values[i * 7 + 3 + k] = q[k];
            }
            return values;
        }

        // ── Extra bones ──

        private static readonly string[][] kSides =
        {
            new[] { "Left", "Right" }, new[] { "left", "right" }, new[] { "_L", "_R" }, new[] { ".L", ".R" }, new[] { "_l", "_r" }, new[] { ".l", ".r" },
            new[] { "L_", "R_" },
        };

        private Link PartnerOf(Link link)
        {
            foreach (var pair in kSides)
                for (int side = 0; side < 2; side++)
                {
                    if (link.Path.IndexOf(pair[side], StringComparison.Ordinal) < 0) continue;
                    var partner = Find(link.Path.Replace(pair[side], pair[1 - side]));
                    if (partner != null && partner != link) return partner;
                }
            return null;
        }

        /// <summary>
        /// The turned extra bones, left ↔ right: how far each turns from its rest, seen from the front with the avatar in the
        /// T-pose, goes mirrored to the bone on the other side (to itself for one in the middle).
        /// </summary>
        public void MirrorExtras(PoseData pose)
        {
            if (pose.extras.Count == 0) return;
            var from = pose.extras.ToArray();
            pose.extras.Clear();
            TPose();
            foreach (var extra in from)
            {
                var link = Find(extra.path);
                if (link == null) continue;
                var to = PartnerOf(link) ?? link;
                Quaternion above = link.Copy.parent.rotation, aboveTo = to.Copy.parent.rotation;
                Quaternion turn = above * extra.rotation * Quaternion.Inverse(link.Rotation) * Quaternion.Inverse(above);
                pose.SetExtra(to.Path, (Quaternion.Inverse(aboveTo) * PoseData.MirrorRotation(turn) * aboveTo * to.Rotation).normalized);
            }
        }
    }
}
