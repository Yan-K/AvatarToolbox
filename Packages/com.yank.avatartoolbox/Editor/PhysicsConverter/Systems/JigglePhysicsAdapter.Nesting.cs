using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // A component whose root is a bone of another one is simulated as a part of that, with its own parameters but the colliders of
    // the one at the top. If the other one leaves out the bones it is on, it does not move at all. Other systems mostly do leave
    // them out, so a root of another component is never excluded here, and one with its root further down in what another one leaves
    // out begins where that starts. This also changes the lengths that the curves run along.
    public sealed partial class JigglePhysicsAdapter
    {
        private const int kBasisKeeps = 128;

        /// <summary>Who is above whom, once it is clear what will be there.</summary>
        private sealed class Nesting
        {
            private readonly Dictionary<Transform, Rig> _at = new Dictionary<Transform, Rig>();
            private readonly HashSet<Transform> _new = new HashSet<Transform>();
            /// <summary>With the roots they will have.</summary>
            public readonly List<Rig> Rigs;

            /// <param name="rigs">Those that are turned on.</param>
            public Nesting(List<Rig> rigs)
            {
                Rigs = rigs;
                FindRoots();
                // One that begins further up leaves out what is beside the way to its own bones. Whoever is in there is either still
                // to come, or has begun further up already.
                foreach (var rig in rigs.ToArray())
                {
                    var above = rigs.Contains(rig) ? Above(rig) : null;
                    var top = above != null ? LeftOut(rig, above) : null;
                    if (!top) continue;
                    // What did not move before the conversion either stays that way.
                    bool isStopped = above.IsNew || above.Beside.Contains(top);
                    // Several that are never on at the same time can share a root.
                    for (int i = 0; i < rigs.Count; i++)
                        if ((rigs[i].IsNew || isStopped) && rigs[i].Root == rig.Root) rigs[i] = BeginAt(top, rigs[i]);
                    FindRoots();
                }
            }

            private void FindRoots()
            {
                _at.Clear();
                _new.Clear();
                foreach (var rig in Rigs)
                {
                    if (!_at.ContainsKey(rig.Root)) _at.Add(rig.Root, rig);
                    if (rig.IsNew) _new.Add(rig.Root);
                }
            }

            /// <summary>Whether it leaves out a bone below its root, once all is converted. Never one that a new one begins at.</summary>
            public bool LeavesOut(Rig rig, Transform t) =>
                rig.Excluded.Contains(t) && !_new.Contains(t) && !(rig.IsNew && _at.ContainsKey(t)) || rig.Beside.Contains(t) && !_at.ContainsKey(t);

            /// <summary>All that it leaves out.</summary>
            public List<Transform> LeftOutOf(Rig rig) => rig.Excluded.Concat(rig.Beside).Where(t => LeavesOut(rig, t)).Distinct().ToList();

            /// <summary>The nearest one above; null when there is none.</summary>
            public Rig Above(Rig rig)
            {
                for (var t = rig.Root.parent; t; t = t.parent)
                    if (_at.TryGetValue(t, out var above)) return above;
                return null;
            }

            /// <summary>Whether the simulation of the one above gets down to it.</summary>
            public bool IsJoined(Rig rig, Rig above) => !LeftOut(rig, above);

            /// <summary>The highest bone on the way down to it that the one above it leaves out; null when there is none.</summary>
            private Transform LeftOut(Rig rig, Rig above)
            {
                Transform top = null;
                for (var t = rig.Root; t != above.Root; t = t.parent)
                    if (LeavesOut(above, t)) top = t;
                return top;
            }

            /// <summary>The nearest new one above; null when there is none.</summary>
            public Rig NewAbove(Rig rig)
            {
                do rig = Above(rig);
                while (rig != null && !rig.IsNew);
                return rig;
            }

            public Rig Outermost(Rig rig)
            {
                for (var above = Above(rig); above != null && IsJoined(rig, above); above = Above(rig)) rig = above;
                return rig;
            }
        }

        public void PlanExclusions(PlannedChains chains, IReadOnlyList<ObjectRef> helpers, PlanContext context)
        {
            if (chains.Component.NewId == 0)
            {
                foreach (var helper in helpers) context.Ops.Set(chains.Component, context.Ops.Append(chains.Component, kExcluded).At(), FieldValue.Of(helper.AsTransform));
                return;
            }

            var items = new HashSet<SourceItem>(context.Items);
            var planned = PlannedIn(context).Rigs.FindAll(r => items.Contains(r.Item));
            var all = context.Existing.Where(i => i.Model is ChainSet set && set.RootField).Select(RigOf).Concat(planned).ToList();
            var nesting = new Nesting(all.FindAll(r => r.Set.Enabled));
            var rig = nesting.Rigs.Concat(planned).First(r => r.Component.Equals(chains.Component));

            var colliders = rig.Set.Colliders.ToList();
            if (rig.Set.Enabled)
            {
                if (!CanMove(rig, nesting, planned, context)) return;
                foreach (var other in nesting.Rigs)
                    if (other.Before.Count > 0 && !other.IsNew && nesting.NewAbove(other) == rig) Adapt(other, nesting, planned, context);
                colliders.AddRange(TakeIn(rig, nesting, context));
            }
            context.Ops.Set(rig.Component, kData + "rootBone", FieldValue.Of(ObjectRef.To(rig.Root)));
            context.Ops.Set(rig.Component, kData + "excludeRoot", FieldValue.Of(rig.ExcludesRoot));
            WriteList(rig.Component, context.Options.ConvertColliders ? colliders : new List<ColliderSpec>(), context);

            var excluded = nesting.LeftOutOf(rig).FindAll(t => t && t != rig.Root && t.IsChildOf(rig.Root));
            context.Ops.SetArray(rig.Component, kExcluded, excluded.Select(ObjectRef.To).Concat(helpers.Concat(rig.Before.SelectMany(context.HelpersOn)).Select(h => h.AsTransform)).Select(FieldValue.Of).ToList());
            WriteCurves(rig, LengthFrom(rig.Root, new HashSet<Transform>(excluded), EndsFor(rig, planned)), context);

            int count = all.Count(r => r.Item.Root == context.Root);
            if (count > kBasisKeeps && context.Root.Root.GetComponents<MonoBehaviour>().Any(c => c && c.GetType().FullName == "Basis.Scripts.BasisSdk.BasisAvatar"))
                context.ReportOnce(new Issue(IssueLevel.Warning, "ypcBasisLimit", "{0} chains. Basis keeps only {1} by default", count, kBasisKeeps) { Category = Category.Physics });
        }

        private static Rig RigOf(SourceItem existing)
        {
            var set = (ChainSet)existing.Model;
            var rig = new Rig { Item = existing, Set = set, Component = ObjectRef.To(existing.Component), Root = set.RootField, ExcludesRoot = set.Chains[0].Root != set.RootField };
            rig.Excluded.AddRange(set.Exclusions);
            return rig;
        }

        /// <summary>
        /// The same one with its root further up. The bones from there to its own ones stand still, and what else is below them is
        /// left out, as all of it was.
        /// </summary>
        private static Rig BeginAt(Transform top, Rig rig)
        {
            var way = new List<Transform> { rig.Root };
            while (way[0] != top) way.Insert(0, way[0].parent);
            // Bones that are in the same place are one joint, which has the values of the first of them.
            int own = way.Count - 1, first = 0;
            for (int i = 1; i <= own; i++)
                if (Vector3.Distance(way[first].position, way[i].position) >= kMerged) first = i;

            var longer = new Rig
            {
                Item = rig.Item, Set = rig.Set, Chain = rig.Chain, Component = rig.Component, Root = top, ExcludesRoot = first > 0 || rig.ExcludesRoot,
                Forces = rig.Forces, Limits = rig.Limits, LimitSoften = rig.LimitSoften,
            };
            longer.Excluded.AddRange(rig.Excluded);
            var joints = rig.Joints.Count > 0 ? rig.Joints : new List<Joint> { new Joint { Sample = new BoneSample { Bone = rig.Root, Position = rig.Root.position, Anchored = true } } };
            Joint last = null;
            float reach = 0f;
            for (int i = 0; i < own; i++)
            {
                var bone = way[i];
                float length = Vector3.Distance(bone.position, way[i + 1].position);
                var sample = new BoneSample { Bone = bone, Position = bone.position, Length = reach - (last?.Reach ?? 0f), Anchored = true, Radius = i >= first ? joints[0].Sample.Radius : 0f };
                var joint = new Joint { Sample = sample, Parent = last, Reach = reach, IsFixed = i > 0 && (i < first || i == first && rig.ExcludesRoot) };
                last?.Children.Add(joint);
                longer.Joints.Add(joint);
                longer.Before.Add(bone);
                longer.Beside.AddRange(bone.Cast<Transform>().Where(t => t != way[i + 1]));
                last = joint;
                reach += length;
            }
            var copies = new Dictionary<Joint, Joint>();
            foreach (var joint in joints)
            {
                var copy = new Joint
                {
                    Sample = joint.Sample, Parent = joint.Parent != null ? copies[joint.Parent] : last, Reach = reach + joint.Reach,
                    IsFixed = joint.IsFixed || joint.Parent == null && rig.ExcludesRoot && first == own, IsOwnEnd = joint.IsOwnEnd,
                };
                copy.Parent.Children.Add(copy);
                copies.Add(joint, copy);
                longer.Joints.Add(copy);
            }
            return longer;
        }

        /// <summary>False, with the reason reported, when another component would keep it from moving.</summary>
        private bool CanMove(Rig rig, Nesting nesting, List<Rig> planned, PlanContext context)
        {
            // Two that are never on at the same time can share a root.
            bool IsActiveAt(Rig other) => other.Root == rig.Root && IsActive(other.Set.Host.transform, other.Item.Root);
            if (IsActiveAt(rig) && nesting.Rigs.TakeWhile(r => r != rig).Any(IsActiveAt))
            {
                context.Report(About(rig.OwnRoot, new Issue(IssueLevel.Error, "ypcRootTaken", "Only one JigglePhysics works on {0}", rig.OwnRoot)));
                return false;
            }
            var above = nesting.Above(rig);
            if (above == null) return true;
            if (!above.IsNew) Adapt(above, nesting, planned, context);
            ReportJoined(above, context);
            var outermost = nesting.Outermost(rig);
            if (!outermost.IsNew && context.Options.ConvertColliders) Share(outermost, nesting, context);
            return true;
        }

        /// <summary>Only the list of the one at the top works, so one that was there before gets the colliders of all new ones it simulates. Once for all of them.</summary>
        private void Share(Rig outermost, Nesting nesting, PlanContext context)
        {
            var colliders = nesting.Rigs.Where(r => r.IsNew && r.HasRadius && nesting.Outermost(r) == outermost).SelectMany(r => r.Set.Colliders).ToList();
            if (colliders.Count == 0) return;
            context.Shared((Id, nameof(Share), outermost.Component), shared =>
            {
                int taken;
                using (var fields = new SerializedObject(outermost.Item.Component)) taken = fields.FindProperty(kColliders).arraySize;
                int added = WriteList(outermost.Component, colliders, shared, taken);
                if (added > 0) shared.Report(About(outermost.Item.Component, new Issue(IssueLevel.Note, "ypcSharesColliders", "Adds colliders to {0}: {1}", outermost.Item.Component, added)));
                return true;
            });
        }

        /// <summary>
        /// Changes one that was there before: new ones begin at bones that it left out, or it has to begin further up itself, so
        /// that a new one above gets to it. Once for all of them.
        /// </summary>
        private void Adapt(Rig rig, Nesting nesting, List<Rig> planned, PlanContext context)
        {
            var letIn = rig.Excluded.FindAll(t => !nesting.LeavesOut(rig, t));
            bool moves = rig.Before.Count > 0;
            if (letIn.Count == 0 && !moves) return;
            context.Shared((Id, nameof(Adapt), rig.Component), shared =>
            {
                // Before anything else is added to the list.
                void Write(string path, FieldValue value) => shared.Ops.Set(rig.Component, path, value, phase: Phase.Components);
                var left = nesting.LeftOutOf(rig);
                var list = left.Select(ObjectRef.To).Concat(rig.Before.SelectMany(shared.HelpersOn).Select(h => h.AsTransform)).ToList();
                Write(kExcluded, FieldValue.Size(list.Count));
                for (int i = 0; i < list.Count; i++) Write(kExcluded + ".Array.data[" + i + "]", FieldValue.Of(list[i]));
                if (moves)
                {
                    Write(kData + "rootBone", FieldValue.Of(ObjectRef.To(rig.Root)));
                    Write(kData + "excludeRoot", FieldValue.Of(rig.ExcludesRoot));
                    shared.Report(About(rig.Item.Component, new Issue(IssueLevel.Note, "ypcRootUp", "Moves the root of {0} up to {1}", rig.Item.Component, rig.Root)));
                }
                foreach (var t in letIn)
                    shared.Report(About(rig.Item.Component, new Issue(IssueLevel.Note, "ypcLetIn", "Removes {0} from the ignore list of {1}", t, rig.Item.Component)));

                // The curves run along the longest way, which can begin earlier and be a longer one now.
                float longest = LengthFrom(rig.Root, new HashSet<Transform>(left), EndsFor(rig, planned)), before = moves ? rig.Joints[rig.Before.Count].Reach : 0f;
                float from = before / longest, to = (before + LengthFrom(rig.OwnRoot, new HashSet<Transform>(rig.Excluded))) / longest;
                var still = rig.Joints.Where(j => j.IsFixed).Select(j => j.Reach / longest).ToList();
                using (var fields = new SerializedObject(rig.Item.Component))
                    foreach (string name in kCurves)
                    {
                        var curve = fields.FindProperty(kInput + name + ".curveEnabled")?.boolValue == true ? fields.FindProperty(kInput + name + ".curve")?.animationCurveValue : null;
                        if (name == "stiffness" && still.Count > 0)
                        {
                            float value = fields.FindProperty(kInput + name + ".value").floatValue;
                            var samples = SegmentsOf(rig.Set).ConvertAll(s => (t: Mathf.Lerp(from, to, s.ParentAt), value: value * (curve?.Evaluate(s.ParentAt) ?? 1f)));
                            var loose = samples.Where(s => s.value < 1f).Select(s => s.t).ToList();
                            samples.AddRange(still.Where(t => HasRoom(loose, t)).Select(t => (t, 1f)));
                            WriteCurve(rig.Component, name, Curves.Fit(samples, CurveAxis.Length), shared);
                        }
                        else if (curve != null && (from > 0.001f || to < 0.999f)) Write(kInput + name + ".curve", FieldValue.Of(Curves.Squeeze(curve, from, to)));
                    }
                return true;
            });
        }

        /// <summary>Looks at those below it, and gives the colliders that it has to take over.</summary>
        private IEnumerable<ColliderSpec> TakeIn(Rig rig, Nesting nesting, PlanContext context)
        {
            // By the root, as several can share it.
            var others = nesting.Rigs.FindAll(r => r.Root != rig.Root);
            foreach (var other in others.Where(r => nesting.Above(r)?.Root == rig.Root)) ReportJoined(other, context);
            return others.Where(r => r.HasRadius && nesting.Outermost(r).Root == rig.Root).SelectMany(r => r.Set.Colliders);
        }

        private void ReportJoined(Rig other, PlanContext context) =>
            context.Report(About(other.OwnRoot, new Issue(IssueLevel.Approximate, "ypcJoined", "{0} simulates this together with the chain on {1}", Id, other.OwnRoot)));

        /// <summary>The added ends that count for the length. Those on its own bones that others have added are excluded.</summary>
        private static ILookup<Transform, Vector3> EndsFor(Rig rig, List<Rig> planned)
        {
            var bones = new HashSet<Transform>(rig.Joints.Where(j => j.Bone).Select(j => j.Bone));
            return planned.SelectMany(r => r.Joints, (from, joint) => (from, joint))
                .Where(e => !e.joint.Bone && !e.joint.IsOwnEnd && (e.from.Component.Equals(rig.Component) || !bones.Contains(e.joint.Parent.Bone)))
                .ToLookup(e => e.joint.Parent.Bone, e => e.joint.Sample.Position);
        }

        #region Curves

        private void WriteCurves(Rig rig, float longest, PlanContext context)
        {
            float PlaceOf(Joint joint) => Mathf.Clamp01(joint.Reach / longest);
            List<(float t, float value)> Samples(Func<BoneSample, float> value) =>
                rig.Joints.Where(j => j.Segments.Any()).Select(j => (PlaceOf(j), j.Segments.Average(value))).ToList();
            void Write(string name, List<(float t, float value)> samples) => WriteCurve(rig.Component, name, Curves.Fit(samples, CurveAxis.Length), context);

            Write("drag", Samples(b => rig.Forces[b].Drag));
            Write("airDrag", Samples(b => rig.Forces[b].AirDrag));
            Write("gravity", Samples(b => rig.Forces[b].Gravity));
            Write("angleLimit", rig.Limits != null ? Samples(b => rig.Limits[b]) : new List<(float t, float value)> { (0f, 0.5f) });
            bool world = WorldRadii(context.TypeOf(RigType.FullName));
            Write("collisionRadius", rig.Joints.Where(j => !j.IsOwnEnd).Select(j => (PlaceOf(j), j.Sample.Radius > 0f ? j.Sample.Radius / (world ? 1f : ScaleAt(j)) : 0f)).ToList());

            // A joint with a stiffness of 1 puts everything after it back to rest in each step, so the bone stays as it is on the
            // one before it. With another joint that needs less too near to it, one curve can't do both.
            var stiffness = Samples(b => rig.Forces[b].Stiffness);
            var loose = stiffness.Where(s => s.value < 1f).Select(s => s.t).ToList();
            foreach (var joint in rig.Joints.Where(j => j.IsFixed))
            {
                float place = PlaceOf(joint);
                if (HasRoom(loose, place)) stiffness.Add((place, 1f));
                else if (joint.Children.Count == 0)
                    context.Report(About(joint.Bone, new Issue(IssueLevel.Approximate, "ypcLastBoneTurns", "The last bone also turns in {0}", Id)));
            }
            Write("stiffness", stiffness);
        }

        private static bool HasRoom(List<float> loose, float place) => !loose.Exists(t => Mathf.Abs(t - place) <= 0.02f);

        #endregion
    }
}
