using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Writing. A model with branches becomes several springs: one is always a single line of joints.
    // UniVRM writes back the rotation in the world of every bone a spring has to do with, but only works it out anew for those that
    // have a next joint. The others stay turned as they are in the world, whatever the bones above them do, and all that is under
    // them starts from there. So a bone that only follows the one before it needs a joint that holds it, see IsHeld.
    public sealed partial class SpringBone10Adapter
    {
        /// <summary>A spring to add: the bones of a chain from the first joint to the end.</summary>
        private sealed class Piece
        {
            public Chain Chain;
            public readonly List<BoneSample> Bones = new List<BoneSample>();
            public Transform Head => Bones[0].Bone;
        }

        /// <summary>Whether the bone only follows the one before it, so that the segment to the next one has no parameters.</summary>
        private static bool IsHeld(BoneSample head, BoneSample tip) => !head.Rotates || tip.Anchored;

        /// <summary>The springs for a model. One that others branch off from comes before them.</summary>
        /// <param name="forks">Takes the bones with several children that can't turn as they did.</param>
        private static List<Piece> PiecesOf(ChainSet set, PlanContext context, ICollection<Transform> forks)
        {
            var pieces = new List<Piece>();
            foreach (var chain in set.Chains)
            {
                var children = chain.Bones.Where(b => b.Parent >= 0 && (b.Bone || context.Options.AddEndBones)).ToLookup(b => chain.Bones[b.Parent]);
                // Those that turn by themselves, and those above them. Nothing else needs a joint.
                var turning = new HashSet<BoneSample>();
                for (int i = chain.Bones.Count - 1; i >= 0; i--)
                {
                    var bone = chain.Bones[i];
                    if (bone.Rotates && children[bone].Any() || children[bone].Any(turning.Contains)) turning.Add(bone);
                }

                var starts = new Queue<BoneSample>();
                Start(chain.Bones[0], IsMoved(chain.Root.parent, context));
                while (starts.Count > 0)
                {
                    var piece = new Piece { Chain = chain };
                    for (var bone = starts.Dequeue(); bone != null;)
                    {
                        piece.Bones.Add(bone);
                        NoteFork(bone);
                        var below = children[bone].ToList();
                        // One that is held can go to any child, so to one where the spring has more to do.
                        var next = (bone.Rotates ? below.Find(c => !c.Anchored) : null) ?? below.Find(turning.Contains) ?? below.FirstOrDefault();
                        foreach (var other in below)
                            if (other != next && turning.Contains(other)) starts.Enqueue(other);
                        bone = next;
                    }
                    pieces.Add(piece);
                }

                void Start(BoneSample bone, bool moved)
                {
                    if (!turning.Contains(bone)) return;
                    if (bone.Rotates || moved) starts.Enqueue(bone);
                    else
                    {
                        // Nothing moves it, so there is nothing to hold.
                        NoteFork(bone);
                        foreach (var child in children[bone]) Start(child, false);
                    }
                }

                void NoteFork(BoneSample bone)
                {
                    if (children[bone].Count(c => !c.Anchored) > 1) forks.Add(bone.Bone);
                }
            }
            return pieces;
        }

        private static bool IsMoved(Transform t, PlanContext context)
        {
            for (; t; t = t.parent)
                if (context.IsSimulated(t)) return true;
            return false;
        }

        public void Plan(SourceItem item, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            var forks = new HashSet<Transform>();
            var pieces = PiecesOf(set, context, forks);
            if (pieces.Count == 0)
            {
                context.Report(SpringBones.NothingMoves(Id));
                return;
            }
            var bones = pieces.SelectMany(p => p.Bones).Where(b => b.Bone).Select(b => b.Bone).ToList();
            var outside = bones.Find(b => !context.CanWrite(b));
            if (outside)
            {
                context.Report(SpringBones.Outside(outside));
                return;
            }
            var place = PlaceFor(bones, context);
            if (place == null) return;
            var twice = TwiceIn(bones, item, place, context);
            if (twice)
            {
                context.Report(Twice(IssueLevel.Error, twice));
                return;
            }

            foreach (var bone in forks) context.Report(SpringBones.Fork(Id, bone));
            if (context.Options.AddEndBones || set.Chains.TrueForAll(c => c.Bones.TrueForAll(b => b.Bone))) context.Handled(Feature.EndBone);
            else context.Report(SpringBones.Lost(Feature.EndBone, Id));
            foreach (var piece in pieces) HoldLast(piece, context);

            var fit = new SpringBoneFit(set, pieces.ConvertAll(p => (p.Chain, p.Head)), Id, DisplayName, context);
            var limits = new LimitWriter(this, context);
            var groups = GroupsFor(set, place, context);
            foreach (var piece in pieces) AddSpring(piece, set, fit, limits, groups, place, context);
            context.Chains(place.Instance, pieces.Select(p => p.Chain).Distinct().ToList());
            fit.Report();
            limits.Report(set);

            ReportSwitches(set, place, context);
            SpringBones.ReportAnimatedRest(set, Id, context);
            SpringBones.WarnOfVrchat(Id, context);
            context.Handled(Feature.Exclusions, Feature.IgnoreOthers, Feature.MultiChild, Feature.Radius);
        }

        /// <summary>A bone that another spring has, or that this item has twice. With one such joint no spring in the scene moves any more.</summary>
        private static Transform TwiceIn(List<Transform> bones, SourceItem item, Place place, PlanContext context)
        {
            var taken = new HashSet<Transform>();
            var twice = bones.Find(b => !taken.Add(b));
            if (twice) return twice;

            if (place.Existing)
            {
                var there = new HashSet<Transform>(SpringsOf(place.Existing).SelectMany(s => s.Joints).Select(j => j.transform));
                twice = bones.Find(there.Contains);
                if (twice) return twice;
            }

            // Only those before it: they have been planned, and the ones that could not be converted are no longer among them.
            foreach (var other in context.Items)
            {
                if (other == item) break;
                if (!(other.Model is ChainSet set) || !set.Chains.Exists(c => c.Bones.Exists(b => b.Bone && taken.Contains(b.Bone)))) continue;
                var shared = PiecesOf(set, context, new HashSet<Transform>()).SelectMany(p => p.Bones).FirstOrDefault(b => b.Bone && taken.Contains(b.Bone));
                if (shared != null) return shared.Bone;
            }
            return null;
        }

        private const float kLeastReach = 0.02f, kMostReach = 0.05f;

        /// <summary>Adds an end for the last bone to point to, if it would show that it does not turn along.</summary>
        private void HoldLast(Piece piece, PlanContext context)
        {
            var last = piece.Bones[piece.Bones.Count - 1];
            if (!last.Bone || !IsSeen(last.Bone, context)) return;
            if (!context.Options.AddEndBones)
            {
                context.Report(SpringBones.About(new Issue(IssueLevel.Approximate, "ypcLastBoneStays", "The last bone does not turn along in {0}", Id), last.Bone.gameObject));
                return;
            }
            // A joint without a radius collides as well. No further away than the bone's own radius, the end can't touch anything first;
            // much shorter, it would shake.
            float reach = last.Radius > 0f ? Mathf.Clamp(last.Radius, kLeastReach, kMostReach) : kMostReach;
            var along = (last.Position - piece.Bones[piece.Bones.Count - 2].Position).normalized;
            var position = last.Position + (along != Vector3.zero ? along : last.Bone.up) * reach;
            piece.Bones.Add(new BoneSample
            {
                Parent = piece.Chain.Bones.IndexOf(last), Depth = last.Depth + 1, Position = position, LocalOffset = last.Bone.InverseTransformPoint(position), Length = reach, Anchored = true,
            });
        }

        /// <summary>Something is on the bone or under it, or a mesh is bound to it. Many chains end with an object that is only there to mark the end.</summary>
        private bool IsSeen(Transform bone, PlanContext context)
        {
            if (SpringBones.HasNoScale(bone)) return false;
            if (!SpringBones.IsBare(bone)) return true;
            // The mesh can be beside what is converted.
            var top = context.Root.Root.transform.root;
            return context.Shared((Id, "skinned", top), _ => new HashSet<Transform>(top.GetComponentsInChildren<SkinnedMeshRenderer>(true).SelectMany(m => m.bones))).Contains(bone);
        }

        private void AddSpring(Piece piece, ChainSet set, SpringBoneFit fit, LimitWriter limits, List<FieldValue> groups, Place place, PlanContext context)
        {
            var ops = context.Ops;
            var joints = new List<FieldValue>();
            for (int i = 0; i < piece.Bones.Count; i++)
            {
                var joint = AddJoint(piece.Bones[i], i > 0 ? piece.Bones[i - 1].Bone : null, context);
                joints.Add(FieldValue.Of(joint));
                // The last one only marks the end. Nothing reads its settings, so it gets those before it.
                var tip = piece.Bones[Mathf.Min(i + 1, piece.Bones.Count - 1)];
                var head = piece.Chain.Bones[tip.Parent];
                bool held = IsHeld(head, tip);
                float length = SpringBones.LengthOf(head, tip);
                (held ? SpringBoneFit.Hold(length) : fit.ForceOf(tip, length)).Write(joint, ops);
                ops.Set(joint, kRadius, FieldValue.Of(held ? 0f : tip.Radius));
                limits.Write(joint, head, tip, held ? null : tip.Limit);
            }

            var spring = ops.Append(place.Instance, kSprings);
            ops.Set(place.Instance, spring.At(kName), FieldValue.Of(piece.Head.name));
            ops.SetArray(place.Instance, spring.At(kJoints), joints);
            ops.Set(place.Instance, spring.At(kCenter), FieldValue.Of(ObjectRef.To(fit.CenterOf(piece.Chain, piece.Head))));
            bool collides = SpringBones.IsVrm(set.System) || piece.Bones.Skip(1).Any(b => b.Radius > 0f);
            ops.SetArray(place.Instance, spring.At(kSpringGroups), collides ? groups : new List<FieldValue>());
        }

        /// <param name="above">The bone before it, which an added end goes on.</param>
        private ObjectRef AddJoint(BoneSample bone, Transform above, PlanContext context)
        {
            var type = context.TypeOf(_joint.FullName);
            if (!bone.Bone)
                return context.Ops.AddComponent(context.Ops.AddObject(ObjectRef.To(above), ChainWalk.EndName, bone.LocalOffset, Quaternion.identity, Vector3.one, HelperKind.EndBone), type);
            // An object can have only one. No spring uses it, or the bone would be in two.
            var loose = bone.Bone.GetComponent(type);
            if (!loose) return context.Ops.AddComponent(ObjectRef.To(bone.Bone.gameObject), type);
            context.Report(SpringBones.About(new Issue(IssueLevel.Note, "ypcReusesJoint", "Uses the joint that is already on {0}", bone.Bone), loose));
            return ObjectRef.To(loose);
        }

        /// <summary>The springs go on the instance, so the object of the original has no say any more.</summary>
        private void ReportSwitches(ChainSet set, Place place, PlanContext context)
        {
            var above = SpringBones.ObjectsAbove(set.Host, place.On);
            if (!set.Enabled || above.Exists(o => !o.activeSelf)) context.Report(new Issue(IssueLevel.Warning, "ypcNoSwitch", "It is off here, but {0} has no switch. It will be on", Id));
            SpringBones.ReportHostSwitches(above, ObjectRef.To(place.On.gameObject), context);
        }

        /// <summary>There is nothing to exclude: only bones with a joint in the list move.</summary>
        public void PlanExclusions(PlannedChains chains, IReadOnlyList<ObjectRef> helpers, PlanContext context) { }

        #region Limits

        private sealed class LimitWriter
        {
            private readonly PlanContext _context;
            private readonly Type _type;
            private readonly bool _supported;
            private float _needed, _used;

            public LimitWriter(SpringBone10Adapter adapter, PlanContext context)
            {
                _context = context;
                _type = context.TypeOf(adapter._joint.FullName);
                _supported = TypeCheck.Missing(_type, adapter._joint.Optional).Count == 0;
            }

            private static bool IsNone(AngleLimit limit) => limit == null || limit.Shape == LimitShape.Cone && limit.MaxDegrees >= 180f;

            public void Write(ObjectRef joint, BoneSample head, BoneSample tip, AngleLimit limit)
            {
                // Versions before 0.129.4 have no limits.
                if (!_supported) return;
                if (IsNone(limit)) limit = null;
                float yaw = limit != null && limit.Shape == LimitShape.Polar ? limit.MaxYawDegrees * Mathf.Deg2Rad : 0f, most = Mathf.Min(yaw, Mathf.PI * 0.5f);
                if (yaw - most > _needed - _used) (_needed, _used) = (yaw, most);

                var ops = _context.Ops;
                ops.Set(joint, kLimit, FieldValue.OfEnum(limit != null ? (int)limit.Shape : 0));
                ops.Set(joint, kLimitOffset, FieldValue.Of(limit != null ? Quaternion.Inverse(LimitBase(head, tip)) * limit.Frame : Quaternion.identity));
                ops.Set(joint, kPitch, FieldValue.Of(limit != null ? Mathf.Clamp(limit.MaxDegrees * Mathf.Deg2Rad, 0f, Mathf.PI) : Mathf.PI));
                ops.Set(joint, kYaw, FieldValue.Of(most));
            }

            public void Report(ChainSet set)
            {
                if (!_supported) return;
                _context.Handled(Feature.LimitCone, Feature.LimitHinge, Feature.LimitPolar, Feature.LimitRotation);
                var limits = set.Chains.SelectMany(c => c.Bones).Select(b => b.Limit).Where(l => !IsNone(l)).ToList();
                if (limits.Count == 0) return;
                if (limits.Exists(l => !l.FollowsParent))
                    _context.Report(new Issue(IssueLevel.Approximate, "ypcLimitParent", "Angle limits are measured from {0} instead of {1}", "ypcFromParent", "ypcFromAnimation"));
                if (SpringBones.IsOutOfRange(_needed, _used)) _context.Report(SpringBones.Range(kYaw, _needed, _used));
                if (!IsExported()) _context.ReportOnce(new Issue(IssueLevel.Note, "ypcLimitVersion", "Angle limits in a .vrm file need UniVRM 0.131.4 or later") { Category = Category.Physics });
            }

            private bool IsExported()
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(_type.Assembly);
                return package != null && Version.TryParse(package.version.Split('-')[0], out var version) && version >= new Version(0, 131, 4);
            }
        }

        #endregion
    }
}
