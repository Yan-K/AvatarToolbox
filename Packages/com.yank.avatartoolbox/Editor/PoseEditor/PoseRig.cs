using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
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
        /// <summary>The chain an extra bone is part of; null for the others.</summary>
        public ExtraChain Chain;
        /// <summary>The nearest bone above it that a line is drawn from, or null.</summary>
        public Link Parent;
        /// <summary>What it lies in; null for the avatar itself.</summary>
        public Link Holder;
        /// <summary>Its local transform in the scene pose.</summary>
        public Vector3 Position, Scale;
        public Quaternion Rotation;
        /// <summary>It is among the turned extra bones of the rig, which alone sets this.</summary>
        public bool IsTurned;

        public bool IsHuman => Bone != HumanBodyBones.LastBone;
        /// <summary>Moves with the body: a humanoid bone, or an outfit's copy of one.</summary>
        public bool IsBody => IsHuman || Chain != null && Chain.Kind == ExtraKind.Copy;
        public string Label => IsHuman ? PoseText.Bone(Bone) : ExtraSorter.Clean(Copy.name);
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
        /// <summary>The same sorted by what they belong to, and which of them show.</summary>
        public readonly ExtraGroups Groups;
        /// <summary>The links a humanoid pose moves: the humanoid bones and what lies between them and the root.</summary>
        public readonly List<Link> Posed = new List<Link>();

        private readonly Transform _root;
        private readonly Link[] _bones = new Link[Humanoid.BoneCount];
        private readonly Quaternion[] _axes = new Quaternion[Humanoid.BoneCount];
        private readonly Vector3[] _eyeForward = new Vector3[2];
        private readonly Vector3[] _soles = new Vector3[4];
        private readonly Vector3[] _balls = new Vector3[2], _footWay = new Vector3[2];
        private readonly Quaternion[] _footFlat = new Quaternion[2], _toesFlat = new Quaternion[2];
        private readonly Vector3[] _home = new Vector3[4], _homeSide = new Vector3[4], _shoulderWay = new Vector3[2];
        private readonly Dictionary<string, Link> _byPath = new Dictionary<string, Link>(StringComparer.Ordinal);
        private readonly HumanPoseHandler _handler;
        private readonly List<Link> _turned = new List<Link>();
        private readonly List<SkinnedMeshRenderer> _renderers = new List<SkinnedMeshRenderer>();
        private readonly List<ExtraMesh> _meshes = new List<ExtraMesh>();
        /// <summary>How the avatar and the <see cref="Posed"/> links are turned in the T-pose, by index.</summary>
        private readonly Dictionary<int, Quaternion> _upright = new Dictionary<int, Quaternion>();
        /// <summary>Where the links are in the T-pose, by index.</summary>
        private readonly List<Vector3> _rest;
        // Found out once: the bones stay what they are.
        private Link[] _nexts;
        private readonly Dictionary<int, (Link partner, int side)> _partners = new Dictionary<int, (Link, int)>();
        private HumanPose _set, _read;

        private static readonly MethodInfo s_postRotation = typeof(Avatar).GetMethod("GetPostRotation",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(int) }, null);

        /// <summary>Null, and why, when the avatar can't be posed; nothing of the copy stays behind then.</summary>
        public static PoseRig Create(Animator animator, out string error)
        {
            error = Unfit(animator);
            if (animator == null || error != null) return null;
            try
            {
                return new PoseRig(animator);
            }
            catch (NoHipsException)
            {
                error = NoHips;
            }
            catch (Exception e)
            {
                error = Mismatch;
                Debug.LogWarning("Pose Editor: " + e);
            }
            return null;
        }

        /// <summary>Why an avatar can't be posed, for the user to read; null when it can. Copies all its transforms for a moment, so not for every event.</summary>
        public static string Problem(Animator animator)
        {
            string unfit = Unfit(animator);
            return animator == null || unfit != null || HasHips(animator) ? unfit : NoHips;
        }

        /// <summary>What can be told without looking at the bones.</summary>
        private static string Unfit(Animator animator)
        {
            if (animator == null) return null;
            if (EditorUtility.IsPersistent(animator)) return PoseText.T("ypeNotInScene", "Use an avatar in the scene");
            bool human = animator.avatar != null && animator.avatar.isValid && animator.avatar.isHuman;
            return human ? null : PoseText.T("ypeNotHumanoid", "The avatar has to be a Humanoid");
        }

        /// <summary>The transforms aren't those the Avatar was made for: renamed, moved elsewhere, or left out by Optimize Game Objects.</summary>
        private static string Mismatch => PoseText.T("ypeBonesDiffer", "The avatar's bones don't match its Humanoid setup");
        private static string NoHips => Mismatch + " (" + PoseText.Bone(HumanBodyBones.Hips) + ")";

        /// <summary>Without hips there is nothing to hang a pose on. Any other bone may be missing.</summary>
        private sealed class NoHipsException : Exception { }

        /// <summary>Asked as <see cref="FindBones"/> does, for the same answer: the avatar's own Animator still knows bones by the names they had when it looked last.</summary>
        private static bool HasHips(Animator animator)
        {
            var root = Twin(animator.transform, null);
            try
            {
                Fill(animator.transform, root);
                var asked = root.gameObject.AddComponent<Animator>();
                asked.avatar = animator.avatar;
                return asked.GetBoneTransform(HumanBodyBones.Hips) != null;
            }
            finally
            {
                Object.DestroyImmediate(root.gameObject);
            }

            void Fill(Transform source, Transform twin)
            {
                for (int i = 0; i < source.childCount; i++) Fill(source.GetChild(i), Twin(source.GetChild(i), twin));
            }
        }

        private PoseRig(Animator animator)
        {
            Animator = animator;
            Avatar = animator.avatar;
            try
            {
                _root = Copy(animator.transform, null, null, string.Empty);
                _root.localPosition = Vector3.zero;
                _root.localRotation = Quaternion.identity;
                _root.localScale = Vector3.one;
                FindBones();
                if (LinkOf(HumanBodyBones.Hips) == null) throw new NoHipsException();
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
                _rest = Links.ConvertAll(l => l.Copy.position);
                _upright[0] = Quaternion.identity;
                foreach (var link in Posed) _upright[link.Index] = link.Copy.rotation;
                CaptureScene();
                Groups = SortExtras();
                EditorApplication.hierarchyChanged += RefreshGroups;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>Also of one that was only built in part.</summary>
        public void Dispose()
        {
            EditorApplication.hierarchyChanged -= RefreshGroups;
            Groups?.Dispose();
            _handler?.Dispose();
            // The first link is the root, and there as soon as the first object is.
            if (Links.Count > 0 && Links[0].Copy != null) Object.DestroyImmediate(Links[0].Copy.gameObject);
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

        /// <summary>A bare object with a transform's name.</summary>
        private static Transform Twin(Transform source, Transform parent)
        {
            var twin = new GameObject(source.name) { hideFlags = HideFlags.HideAndDontSave }.transform;
            if (parent != null) twin.SetParent(parent, false);
            return twin;
        }

        private Transform Copy(Transform source, Transform parent, Link above, string path)
        {
            var copy = Twin(source, parent);
            var link = new Link { Index = Links.Count, Source = source, Copy = copy, Path = path, Parent = above, Holder = above };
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
            {
                var bones = renderer.bones;
                var told = WeightedBones(renderer.sharedMesh, bones.Length);
                var used = new HashSet<int>();
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == null || !bySource.TryGetValue(bones[i], out var link)) continue;
                    link.Skinned = true;
                    if (told == null || told[i]) used.Add(link.Index);
                }
                if (!bySource.TryGetValue(renderer.transform, out var at)) continue;
                _renderers.Add(renderer);
                _meshes.Add(new ExtraMesh { Holder = (at.Parent?.Parent != null ? at.Parent : at).Index, Bones = used.ToArray(), Guessed = told == null });
            }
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

        /// <summary>
        /// The bones of a renderer that have weights on its mesh. The list alone says little: many avatars give every mesh all the
        /// bones there are. null when the mesh doesn't tell.
        /// </summary>
        private static bool[] WeightedBones(Mesh mesh, int count)
        {
            var weighted = new bool[count];
            if (mesh == null) return weighted;
            int left = count;
            // The mesh's own memory, read where it is: it isn't to be disposed of.
            var weights = mesh.GetAllBoneWeights();
            if (weights.Length == 0) return null;
            foreach (var each in weights)
            {
                if (each.weight <= 0.01f || each.boneIndex < 0 || each.boneIndex >= count || weighted[each.boneIndex]) continue;
                weighted[each.boneIndex] = true;
                if (--left == 0) break;
            }
            return weighted;
        }

        /// <summary>The copy stands as in the scene.</summary>
        private ExtraGroups SortExtras()
        {
            var bones = new ExtraBone[Links.Count];
            foreach (var link in Links)
                bones[link.Index] = new ExtraBone
                {
                    Name = link.Copy.name, Path = link.Path, Parent = link.Parent?.Index ?? -1, Human = link.IsHuman, Partner = -1, Rest = _rest[link.Index], Scene = link.Copy.position,
                };
            foreach (var link in Extras)
            {
                bones[link.Index].Extra = true;
                bones[link.Index].Partner = PartnerOf(link)?.Index ?? -1;
            }
            var groups = new ExtraGroups(bones, _meshes, IsShown, ExtraMemory.Of(Avatar));
            foreach (var chain in groups.Chains)
                foreach (int index in chain.Bones) Links[index].Chain = chain;
            return groups;
        }

        /// <summary>Whether a mesh can be seen, the avatar's own object aside: it may well be switched off while it is posed.</summary>
        private bool IsShown(int mesh)
        {
            var renderer = _renderers[mesh];
            if (renderer == null || !renderer.enabled || renderer.sharedMesh == null) return false;
            if (renderer.gameObject.activeInHierarchy) return true;
            if (Animator.gameObject.activeInHierarchy) return false;
            for (var t = renderer.transform; t != null && t != Animator.transform; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        /// <summary>Adds the objects of the meshes that can be seen.</summary>
        public void AddMeshes(List<GameObject> to)
        {
            for (int m = 0; m < _renderers.Count; m++)
                if (IsShown(m)) to.Add(_renderers[m].gameObject);
        }

        /// <summary>The extra bones that belong to a mesh's object, or null.</summary>
        public ExtraGroup GroupOf(GameObject clothes)
        {
            int mesh = _renderers.FindIndex(r => r != null && r.gameObject == clothes);
            return mesh < 0 ? null : Groups.GroupOf(mesh);
        }

        /// <summary>Clothes may have been switched on or off in the scene.</summary>
        public void RefreshGroups()
        {
            if (Animator != null) Groups.Refresh();
        }

        // ── Posing ──

        /// <summary>Poses the copy.</summary>
        public void Set(PoseData pose)
        {
            foreach (var link in _turned) link.Copy.localRotation = link.Rotation;
            ForgetTurned();
            SetBody(pose);
            foreach (var extra in pose.extras)
            {
                var link = Find(extra.path);
                if (link == null || link.IsHuman) continue;
                link.Copy.localRotation = extra.rotation;
                Turned(link);
            }
        }

        /// <summary>
        /// Whether the copy's joints are turned as the avatar's are in the scene, but for rounding. Muscles alone don't tell: read off
        /// an avatar that a pose was put on, they share the twist of the arms differently.
        /// </summary>
        public bool StandsAsInScene()
        {
            foreach (var link in Links)
            {
                if (link.Source == null || link.Copy.parent == null) continue;
                if (Quaternion.Angle(link.Copy.localRotation, link.Rotation) >= 0.2f) return false;
                if (link.Bone == HumanBodyBones.Hips && (link.Copy.localPosition - link.Position).sqrMagnitude >= 1e-6f) return false;
            }
            return true;
        }

        /// <summary>An extra bone of the copy was turned by hand: the next <see cref="Set"/> has to put it back.</summary>
        public void Turned(Link link)
        {
            if (link.IsTurned) return;
            link.IsTurned = true;
            _turned.Add(link);
        }

        private void ForgetTurned()
        {
            foreach (var link in _turned) link.IsTurned = false;
            _turned.Clear();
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
            ForgetTurned();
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
            ForgetTurned();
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
            for (int side = 0; side < 2; side++)
            {
                Transform foot = this[kSoleBones[side]], toes = this[kSoleBones[side + 2]];
                if (foot == null) continue;
                Vector3 under = new Vector3(foot.position.x, 0f, foot.position.z);
                // Without toes the ball is a guess, from the height of the ankle.
                Vector3 ball = toes != null ? new Vector3(toes.position.x, 0f, toes.position.z) : under + Vector3.forward * Mathf.Abs(foot.position.y) * 1.5f;
                Vector3 way = ball - under;
                _balls[side] = Quaternion.Inverse(foot.rotation) * (ball - foot.position);
                _footWay[side] = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.forward;
                _footFlat[side] = foot.rotation;
                _toesFlat[side] = toes != null ? Quaternion.Inverse(foot.rotation) * toes.rotation : Quaternion.identity;
            }
        }

        // Feet (side 0 left, 1 right) as they stand on the ground in the T-pose, which high heels do with their soles on a slope.

        /// <summary>The sole's points a foot tips on, from the ankle in the foot's own space: under the ankle, and under the toes' joint.</summary>
        public Vector3 HeelOf(int side) => _soles[side];
        public Vector3 BallOf(int side) => _balls[side];
        /// <summary>The foot's rotation flat on the ground, the way it points then, and the toes' rotation in the foot's space.</summary>
        public Quaternion FootFlat(int side) => _footFlat[side];
        public Vector3 FootWay(int side) => _footWay[side];
        public Quaternion ToesFlat(int side) => _toesFlat[side];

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
                var shoulder = limb.Leg ? null : this[limb.Index == 0 ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder];
                if (shoulder != null) _shoulderWay[limb.Index] = (Quaternion.Inverse(shoulder.parent.rotation) * (this[limb.Upper].position - shoulder.position)).normalized;
            }
        }

        /// <summary>The way a collarbone (side 0 left, 1 right) points in the T-pose, in the chest's space.</summary>
        public Vector3 ShoulderWay(int side) => _shoulderWay[side];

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

        // ── What belongs together ──

        /// <summary>
        /// The limb that takes a link along when its hand or foot is solved anew, or −1: its own bones, its fingers or toes,
        /// the collarbone and all that hangs on them.
        /// </summary>
        public int LimbOf(Link link)
        {
            while (link != null && !link.IsHuman) link = link.Parent;
            if (link == null) return -1;
            if (Humanoid.IsFinger(link.Bone)) return Humanoid.SideOf(link.Bone);
            if (link.Bone == HumanBodyBones.LeftShoulder) return 0;
            if (link.Bone == HumanBodyBones.RightShoulder) return 1;
            return Humanoid.LimbOf(link.Bone);
        }

        private static readonly HumanBodyBones[][] kChains =
        {
            new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest },
            new[] { HumanBodyBones.Neck, HumanBodyBones.Head },
            new[] { HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand },
            new[] { HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand },
            new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes },
            new[] { HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes },
            new[] { HumanBodyBones.LeftEye, HumanBodyBones.RightEye },
        };

        /// <summary>The links of the chain one is part of: the spine, an arm, a leg, a finger, a strand or a tail. The one asked for comes last.</summary>
        public List<int> ChainOf(Link link)
        {
            var chain = new List<int>();
            void Add(Link each)
            {
                if (each != null && each != link) chain.Add(each.Index);
            }
            if (!link.IsHuman)
            {
                var top = link;
                while (top.Parent != null && !top.Parent.IsBody && Next(top.Parent) == top) top = top.Parent;
                for (var l = top; l != null; l = Next(l)) Add(l);
            }
            else if (Humanoid.IsFinger(link.Bone))
            {
                int joint = ((int)link.Bone - (int)HumanBodyBones.LeftThumbProximal) % 3;
                for (int j = 0; j < 3; j++) Add(LinkOf(link.Bone - joint + j));
            }
            else
                foreach (var bones in kChains)
                    if (Array.IndexOf(bones, link.Bone) >= 0)
                        foreach (var bone in bones) Add(LinkOf(bone));
            chain.Add(link.Index);
            return chain;
        }

        /// <summary>An extra bone and those its strand goes on with, to the end.</summary>
        public List<Link> StrandFrom(Link link)
        {
            var strand = new List<Link>();
            for (; link != null; link = Next(link)) strand.Add(link);
            return strand;
        }

        /// <summary>The extra bone a strand goes on with: where it branches the longest way, or none when several are as long and each is a strand of its own.</summary>
        private Link Next(Link link) => (_nexts = _nexts ?? FindNexts())[link.Index];

        private Link[] FindNexts()
        {
            var nexts = new Link[Links.Count];
            // How many extra bones follow each other below a link, the longest way.
            var longest = new int[Links.Count];
            // From the last one back: a link's index is higher than that of any above it, so all that hangs on it has been counted by then.
            for (int i = Extras.Count - 1; i >= 0; i--)
            {
                var extra = Extras[i];
                if (extra.Parent == null) continue;
                int parent = extra.Parent.Index, length = longest[extra.Index] + 1;
                if (length < longest[parent]) continue;
                nexts[parent] = length > longest[parent] ? extra : null;
                longest[parent] = length;
            }
            return nexts;
        }

        // ── Extra bones ──

        private static readonly string[][] kSides =
        {
            new[] { "Left", "Right" }, new[] { "left", "right" }, new[] { "_L", "_R" }, new[] { ".L", ".R" }, new[] { "_l", "_r" }, new[] { ".l", ".r" },
            new[] { "L_", "R_" },
        };

        /// <summary>The bone on the other side, or null.</summary>
        public Link PartnerOf(Link link)
        {
            if (link.IsHuman) return Enum.TryParse(Humanoid.Swap(link.Bone.ToString()), out HumanBodyBones bone) && bone != link.Bone ? LinkOf(bone) : null;
            return PartnerOf(link, out _);
        }

        /// <summary>0 left, 1 right, −1 in the middle. An extra bone is on the side its name or one above it says, if there is one like it on the other.</summary>
        public int SideOf(Link link)
        {
            if (link.IsHuman) return Humanoid.SideOf(link.Bone);
            PartnerOf(link, out int side);
            return side;
        }

        private Link PartnerOf(Link extra, out int side)
        {
            if (!_partners.TryGetValue(extra.Index, out var found)) _partners.Add(extra.Index, found = (FindPartner(extra, out side), side));
            side = found.side;
            return found.partner;
        }

        private Link FindPartner(Link extra, out int side)
        {
            foreach (var (from, path) in OtherSides(extra.Path))
            {
                side = from;
                if (Find(path) is Link partner && partner != extra) return partner;
            }
            side = -1;
            return null;
        }

        /// <summary>What the path of the bone on the other side may be, and which side this one is on then.</summary>
        private static IEnumerable<(int from, string path)> OtherSides(string path)
        {
            foreach (var pair in kSides)
                for (int side = 0; side < 2; side++)
                {
                    string from = pair[side], to = pair[1 - side];
                    var other = new StringBuilder();
                    int done = 0;
                    for (int at; (at = path.IndexOf(from, done, StringComparison.Ordinal)) >= 0; done = at + from.Length)
                    {
                        other.Append(path, done, at - done);
                        // "_R" isn't the right side in "Hair_Root", nor is "R_" in "HAIR_TIP".
                        int next = at + from.Length;
                        bool inWord = from.Length == 2 && (char.IsLetter(from[0]) ? at > 0 && char.IsLetter(path[at - 1]) : next < path.Length && char.IsLower(path[next]));
                        other.Append(inWord ? from : to);
                    }
                    if (done == 0) continue;
                    string found = other.Append(path, done, path.Length - done).ToString();
                    if (found != path) yield return (side, found);
                }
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
                pose.SetExtra(to.Path, Across(extra.rotation, link, link.Copy.parent.rotation, to, to.Copy.parent.rotation));
            }
        }

        /// <param name="above">How what the link lies in is turned in the T-pose.</param>
        private static Quaternion Across(Quaternion rotation, Link link, Quaternion above, Link to, Quaternion aboveTo)
        {
            Quaternion turn = above * rotation * Quaternion.Inverse(link.Rotation) * Quaternion.Inverse(above);
            return (Quaternion.Inverse(aboveTo) * PoseData.MirrorRotation(turn) * aboveTo * to.Rotation).normalized;
        }

        /// <summary>
        /// The extra bone on the other side, and how it is turned as the mirror image of this one now, by the same rule as
        /// <see cref="MirrorExtras"/>. The copy stays as it stands. False where there is none.
        /// </summary>
        public bool MirrorExtra(Link link, out Link partner, out Quaternion rotation)
        {
            rotation = default;
            partner = PartnerOf(link);
            if (partner == null || partner.IsHuman || partner.Chain == null) return false;
            rotation = Across(link.Copy.localRotation, link, UprightAbove(link), partner, UprightAbove(partner));
            return true;
        }

        /// <summary>Where a link is in the T-pose.</summary>
        public Vector3 RestOf(Link link) => _rest[link.Index];

        /// <summary>How a part of the body has turned since the T-pose.</summary>
        public Quaternion SinceTPose(Link body) =>
            body.Copy.rotation * Quaternion.Inverse(_upright.TryGetValue(body.Index, out var upright) ? upright : UprightAbove(body) * body.Rotation);

        /// <summary>How what a link lies in is turned in the T-pose, with all that is no part of the body at rest.</summary>
        private Quaternion UprightAbove(Link link)
        {
            var rest = Quaternion.identity;
            for (var above = link.Holder; above != null; above = above.Holder)
            {
                if (_upright.TryGetValue(above.Index, out var upright)) return upright * rest;
                rest = above.Rotation * rest;
            }
            return rest;
        }
    }
}
