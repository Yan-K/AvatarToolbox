using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // Several sources in one component. Its curves run along the longest of all chains and most other fields are there only once,
    // so what every bone would get alone is worked out first, as the component itself reads the fields, and compared with what it
    // gets in the common one.
    public sealed partial class MagicaCloth2Adapter
    {
        // How far what a bone gets, and a field that is there once, may be off without anybody seeing it. Measured: 3 % on a few
        // bones already sends some long hair to the other side of a collider.
        private const float kSameCurve = 0.01f, kSameValue = 0.02f;
        // Then the plain curve does, which is easier to edit than steps.
        private const float kNoStepsNeeded = 1e-3f;
        private const float kAll = 0.9999f;
        // In the world; what kSamePlace is in the space of the component.
        private const float kMixedUp = 1e-4f;

        /// <summary>What one source needs one component for.</summary>
        private sealed class Part
        {
            public SourceItem Item;
            public PlanContext Context;
            public ChainSet Set;
            public Group Group;
            /// <summary>The fields of a component of its own, and where that would go.</summary>
            public Values Own;
            public Placing Alone;
            public Ties Ties;

            private readonly Dictionary<CurvedField, SampledCurve> _samples = new Dictionary<CurvedField, SampledCurve>();

            /// <summary>What a component of its own makes of a field.</summary>
            public SampledCurve Sampled(CurvedField field)
            {
                if (!_samples.TryGetValue(field, out var samples)) _samples.Add(field, samples = SampledCurve.Of(field.Get(Own)));
                return samples;
            }

            /// <summary>The bones for which a field counts.</summary>
            public IEnumerable<(BoneSample bone, float reach)> BonesOf(CurvedField field) =>
                Group.Trees.SelectMany(t => t.Chain.Bones.Where(b => field.CountsAtRoot || !b.Anchored).Select(b => (b, t.Reach[b])));

            /// <summary>Where on the curves of its own component.</summary>
            public float PlaceOf(float reach) => Group.Length > 0f ? reach / Group.Length : 0f;
        }

        private sealed class CurvedField
        {
            public string Name;
            /// <summary>A capsule can start at a root, but nothing else about it matters.</summary>
            public bool CountsAtRoot;
            /// <summary>Null when it is not in use.</summary>
            public Func<Values, CurveParam> Get;
            public Action<Values, CurveParam> Set;
        }

        private static readonly CurvedField s_radius = new CurvedField { Name = "radius", CountsAtRoot = true, Get = v => v.Radius, Set = (v, p) => v.Radius = p };
        private static readonly CurvedField[] s_curved =
        {
            new CurvedField { Name = "damping", Get = v => v.Damping, Set = (v, p) => v.Damping = p },
            new CurvedField { Name = "stiffness", Get = v => v.Stiffness, Set = (v, p) => v.Stiffness = p },
            new CurvedField { Name = "limitAngle", Get = v => v.LimitAngle, Set = (v, p) => v.LimitAngle = p },
            s_radius,
        };

        private static readonly (string name, Func<Values, float> get, Action<Values, float> set)[] s_single =
        {
            ("velocityAttenuation", v => v.Attenuation, (v, x) => v.Attenuation = x),
            ("gravity", v => v.Gravity, (v, x) => v.Gravity = x),
            ("gravityFalloff", v => v.Gravity > 0f ? v.Falloff : 0f, (v, x) => v.Falloff = x),
            ("worldInertia", v => v.World, (v, x) => v.World = x),
            ("localInertia", v => v.Local, (v, x) => v.Local = x),
            ("angleLimitStiffness", v => v.LimitStiffness, (v, x) => v.LimitStiffness = x),
            ("friction", v => v.Friction, (v, x) => v.Friction = x),
            ("springPower", v => v.SpringPower, (v, x) => v.SpringPower = x),
            ("springLimitDistance", v => v.SpringDistance, (v, x) => v.SpringDistance = x),
        };

        /// <summary>One component, for one part or for several.</summary>
        private sealed class Cloth
        {
            public List<Part> Parts;
            public Values Values;
            public Ties Ties;
            public Placing At;
            /// <summary>Where the longest chain ends.</summary>
            public float Length;

            public float PlaceOf(float reach) => Length > 0f ? reach / Length : 0f;
            public List<SourceItem> Items => Parts.Select(p => p.Item).Distinct().ToList();
        }

        public bool TakesSeveralRoots(ITypeFinder types) => true;

        public void PlanTogether(MergeContext merge)
        {
            var parts = new List<Part>();
            foreach (var item in merge.Items)
            {
                List<Part> own = null;
                if (merge.Try(item, context => own = PartsOf(item, context))) parts.AddRange(own);
            }
            if (parts.Count == 0) return;

            var cloths = merge.Picked ? InOne(parts, merge) : Alike(parts, merge.Options);
            var without = new HashSet<SourceItem>();
            foreach (var cloth in cloths)
                if (cloth.Items.Count > 1) AddCommon(cloth, merge);
                else
                    foreach (var part in cloth.Parts)
                        if (!AddCloth(part.Set, part.Group, part.Own.Springs, part.Context)) without.Add(part.Item);

            foreach (var own in parts.Where(p => !without.Contains(p.Item)).GroupBy(p => p.Item))
            {
                var context = merge.Of(own.Key);
                int count = cloths.Sum(c => c.Items.Count > 1 ? Mathf.Min(c.Parts.Count(own.Contains), 1) : c.Parts.Count(own.Contains));
                if (count > 1) context.Report(new Issue(IssueLevel.Note, "ypcSplit", "Adds {0} components", count));
                ReportDifferences((ChainSet)own.Key.Model, own.Select(p => p.Group).ToList(), own.First().Own.Springs, context);
            }
        }

        private List<Part> PartsOf(SourceItem item, PlanContext context)
        {
            var set = (ChainSet)item.Model;
            // So that one whose colliders can't be converted is out before it is in the way of the others.
            CollidersOf(set, context);
            return GroupsOf(set, context, out bool springs).ConvertAll(group =>
            {
                var ties = TiesOf(set, group, springs);
                return new Part { Item = item, Context = context, Set = set, Group = group, Own = ValuesOf(set, group, springs), Ties = ties, Alone = FindPlace(set.Host.transform, ties, context) };
            });
        }

        private static bool IsNear(float a, float b, float share) => !MergeDifferences.Differ(a, b, share);

        /// <summary>The value of a field for every bone of these, along the curves of a component that ends at <paramref name="length"/>.</summary>
        /// <param name="of">Whose value a bone gets, at the same place of its own chain.</param>
        private static List<(float t, int segment, float value)> WantedOf(List<Part> parts, CurvedField field, float length, Func<Part, Part> of) =>
            (from part in parts
             from bone in part.BonesOf(field)
             select (length > 0f ? bone.reach / length : 0f, bone.bone.Depth, of(part).Sampled(field).At(part.PlaceOf(bone.reach)))).ToList();

        /// <summary>Whether a curve gives every bone what it wants.</summary>
        private static bool Fits(SampledCurve curve, List<(float t, int segment, float value)> wanted, float share) => wanted.TrueForAll(w => IsNear(curve.At(w.t), w.value, share));

        #region What swings the same

        /// <summary>Puts each part into the first component in which none of them swings differently.</summary>
        private static List<Cloth> Alike(List<Part> parts, ConvertOptions options)
        {
            var cloths = new List<Cloth>();
            foreach (var part in parts)
            {
                int found = -1;
                Cloth together = null;
                for (int i = 0; i < cloths.Count && together == null; i++)
                    if ((together = Common(cloths[i].Parts.Append(part).ToList(), options)) != null) found = i;
                if (together != null) cloths[found] = together;
                else cloths.Add(new Cloth { Parts = new List<Part> { part } });
            }
            return cloths;
        }

        /// <summary>One component for all of these; null when one of them would swing differently in it.</summary>
        private static Cloth Common(List<Part> parts, ConvertOptions options)
        {
            var first = parts[0];
            if (!parts.TrueForAll(p => IsSameKind(p.Own, first.Own) && DepthsOf(p).SetEquals(DepthsOf(first))) || AreNested(parts)) return null;

            var cloth = new Cloth { Parts = parts, Length = parts.Max(p => p.Group.Length), Values = Copy(first.Own) };
            foreach (var (_, get, set) in s_single)
            {
                float common = parts.Average(p => get(p.Own));
                if (!parts.TrueForAll(p => IsNear(get(p.Own), common, kSameValue))) return null;
                set(cloth.Values, common);
            }
            if (cloth.Values.Gravity > 0f && !parts.TrueForAll(p => Vector3.Angle(p.Own.Down, first.Own.Down) <= 1f)) return null;

            cloth.Ties = new Ties(parts.Exists(p => p.Ties.World), FalloffOf(cloth.Values));
            cloth.At = FindPlace(MergeContext.PlaceFor(parts.Select(p => p.Set.Host.transform), first.Context), cloth.Ties, first.Context);
            if (!cloth.At.Place || !parts.TrueForAll(p => IsSamePlace(p, cloth))) return null;
            if (TurnsByMiddle(cloth.Values) && !MoveTogether(parts, out _, out _)) return null;
            if (AreMixedUp(parts)) return null;

            var longest = parts.OrderByDescending(p => p.Group.Length).First();
            foreach (var field in s_curved)
            {
                if (field.Get(first.Own) == null) continue;
                var wanted = WantedOf(parts, field, cloth.Length, p => p);
                var steps = SampledCurve.Steps(wanted);
                if (!Fits(steps, wanted, kSameCurve)) return null;
                bool plain = options.MergedCurves == MergedCurves.Smooth || Fits(longest.Sampled(field), wanted, kNoStepsNeeded);
                field.Set(cloth.Values, plain ? field.Get(longest.Own) : steps.ToParam(CurveAxis.ComponentDepth));
            }
            return cloth;
        }

        private static bool IsSameKind(Values a, Values b) =>
            a.Springs == b.Springs && a.Turns == b.Turns && a.Restores == b.Restores && a.Limits == b.Limits && a.FollowsAnimation == b.FollowsAnimation && a.Carried == b.Carried
            && a.Radius == null == (b.Radius == null);

        /// <summary>How many segments its chains have.</summary>
        private static HashSet<int> DepthsOf(Part part) => new HashSet<int>(part.Group.Trees.Select(t => t.Segments));

        private static bool AreNested(List<Part> parts)
        {
            var trees = parts.SelectMany(p => p.Group.Trees).ToList();
            for (int i = 0; i < trees.Count; i++)
                for (int j = 0; j < i; j++)
                    if (IsNested(trees[i], trees[j])) return true;
            return false;
        }

        private static Vector3 FalloffOf(Values values) => values.Gravity > 0f && values.Falloff > 0f ? values.Down : Vector3.zero;

        /// <summary>Whether a part swings on the common object as on its own, and is still turned off by the same objects.</summary>
        private static bool IsSamePlace(Part part, Cloth cloth)
        {
            Transform own = part.Alone.Place, common = cloth.At.Place;
            if (!own) return false;
            if (own == common) return true;
            var context = part.Context;
            if (cloth.Ties.Lean(common, own) >= kMostLean) return false;
            // Both go by how their object moves.
            if ((cloth.Ties.World || cloth.Values.Carried) && !(context.IsStill(own) && context.IsStill(common) && Vector3.Distance(own.position, common.position) <= kMostAside)) return false;
            if (LostReferences(part.Set, part.Group, common, context).Any() && !LostReferences(part.Set, part.Group, own, context).Any()) return false;
            return !ObjectsAbove(part.Set.Host, common).Exists(o => own.IsChildOf(o.transform) && (!o.activeSelf || context.Animations.TurnsOnOrOff(new[] { o })));
        }

        /// <summary>localInertia and the falloff of gravity go by the middle of all roots.</summary>
        private static bool TurnsByMiddle(Values values) => values.Local < kAll || FalloffOf(values) != Vector3.zero;

        /// <summary>Whether what the roots are fixed to never moves against each other; otherwise two that can.</summary>
        private static bool MoveTogether(List<Part> parts, out Transform one, out Transform other)
        {
            var anchors = parts.SelectMany(p => p.Group.Trees).Select(t => ChainFit.AnchorOf(t.Chain.Root)).Distinct().ToList();
            var first = one = anchors[0];
            other = anchors.Find(a => !parts[0].Context.MovesWith(a, first));
            return !other;
        }

        /// <summary>The component keeps marks by position, so what is in the same place under roots of several parts has to have the same.</summary>
        private static bool AreMixedUp(List<Part> parts)
        {
            var all = new List<(Vector3 at, int mark, Part part)>();
            foreach (var part in parts)
                foreach (var chain in part.Group.Chains)
                {
                    var bones = new HashSet<Transform>(chain.Bones.Select(b => b.Bone).Where(b => b));
                    foreach (var t in chain.Root.GetComponentsInChildren<Transform>(true)) all.Add((t.position, t == chain.Root ? kFixed : bones.Contains(t) ? kMove : kInvalid, part));
                    foreach (var end in chain.Bones)
                        if (!end.Bone) all.Add((end.Position, kMove, part));
                }
            all.Sort((a, b) => a.at.x.CompareTo(b.at.x));
            for (int i = 0; i < all.Count; i++)
                for (int j = i + 1; j < all.Count && all[j].at.x - all[i].at.x <= kMixedUp; j++)
                    if (all[i].part != all[j].part && all[i].mark != all[j].mark && Vector3.Distance(all[i].at, all[j].at) <= kMixedUp) return true;
            return false;
        }

        #endregion

        #region What the user has picked

        /// <summary>All in one with the values of the first, but for roots under other roots, which one component can't have.</summary>
        private static List<Cloth> InOne(List<Part> parts, MergeContext merge)
        {
            var lead = parts.Where(p => p.Item == parts[0].Item).OrderByDescending(p => p.Group.Trees.Count).First();
            var together = new List<Part>();
            var cloths = new List<Cloth>();
            foreach (var part in parts.OrderBy(p => p != lead))
            {
                var above = (from tree in part.Group.Trees from other in together.SelectMany(p => p.Group.Trees) where IsNested(tree, other) select other).FirstOrDefault();
                if (above == null) together.Add(part);
                else
                {
                    var root = part.Group.Trees.Find(t => IsNested(t, above)).Chain.Root;
                    bool isAbove = above.Chain.Root.IsChildOf(root);
                    part.Context.Report(On(root.gameObject, new Issue(IssueLevel.Warning, "ypcMergeNested", "{0} is under {1}, so they cannot be in one component", isAbove ? above.Chain.Root : root, isAbove ? root : above.Chain.Root)));
                    cloths.Add(new Cloth { Parts = new List<Part> { part } });
                }
            }

            var cloth = new Cloth { Parts = together, Length = together.Max(p => p.Group.Length), Values = Copy(lead.Own) };
            foreach (var field in s_curved)
            {
                if (field.Get(lead.Own) == null) continue;
                var wanted = WantedOf(together, field, cloth.Length, _ => lead);
                bool plain = merge.Options.MergedCurves == MergedCurves.Smooth || Fits(lead.Sampled(field), wanted, kNoStepsNeeded);
                field.Set(cloth.Values, plain ? field.Get(lead.Own) : SampledCurve.Steps(wanted).ToParam(CurveAxis.ComponentDepth));
            }
            cloth.Ties = new Ties(lead.Ties.World, FalloffOf(cloth.Values));
            cloth.At = FindPlace(MergeContext.PlaceFor(together.Select(p => p.Set.Host.transform), lead.Context), cloth.Ties, lead.Context);
            cloths.Insert(0, cloth);
            return cloths;
        }

        /// <summary>What changes for each of them.</summary>
        private static void ReportPicked(Cloth cloth, bool collides, PlanContext context)
        {
            var (used, lead) = (cloth.Values, cloth.Parts[0]);
            var differences = new MergeDifferences();
            bool on = IsOnAt(cloth.At.Place, lead.Set);
            foreach (var part in cloth.Parts)
            {
                var (item, own) = (part.Item, part.Own);
                differences.Add(item, "enabled", on, IsOnAt(cloth.At.Place, part.Set));
                differences.Add(item, "boneSpring", used.Springs, own.Springs);
                differences.Add(item, "rootRotation", used.Turns ? 1f : 0f, own.Turns ? 1f : 0f);
                differences.Add(item, "animationPoseRatio", used.FollowsAnimation ? 1f : 0f, own.FollowsAnimation ? 1f : 0f);
                differences.Add(item, "useAngleLimit", used.Limits, own.Limits);
                differences.Add(item, "movementSpeedLimit", used.Carried, own.Carried);
                foreach (var field in s_curved)
                {
                    if (field == s_radius && !collides) continue;
                    var param = field.Get(used);
                    if (param == null && field.Get(own) == null || field.Name == "limitAngle" && (param == null || field.Get(own) == null)) continue;
                    var got = param != null ? SampledCurve.Of(param) : null;
                    var alone = field.Get(own) != null ? part.Sampled(field) : null;
                    differences.Add(item, field.Name, part.BonesOf(field).Select(b => (got?.At(cloth.PlaceOf(b.reach)) ?? 0f, alone?.At(part.PlaceOf(b.reach)) ?? 0f)));
                }
                foreach (var (name, get, _) in s_single)
                    if (name != "gravityFalloff" || used.Gravity > 0f && own.Gravity > 0f) differences.Add(item, name, get(used), get(own));
                if (used.Gravity > 0f && own.Gravity > 0f && Vector3.Angle(used.Down, own.Down) > 1f) differences.Add(item, "gravityDirection", used.Down, own.Down);
            }
            differences.Report(context);

            bool curved = s_curved.Any(f => f.Get(used)?.Curve != null);
            if (curved && cloth.Parts.SelectMany(DepthsOf).Distinct().Count() > 1)
                context.Report(new Issue(IssueLevel.Approximate, "ypcMergeSegments", "Chains with different numbers of bones share the curves, so all of them swing a little differently"));
            if (TurnsByMiddle(used) && !MoveTogether(cloth.Parts, out var one, out var other))
                context.Report(On(other.gameObject, On(one.gameObject, new Issue(IssueLevel.Approximate, "ypcMergeParents", "{0} and {1} can move separately, but one component goes by the middle of both", one, other) { Feature = Feature.InertiaReference })));
            if (cloth.Parts.Exists(p => p.Alone.Home && cloth.Ties.Lean(cloth.At.Place, p.Alone.Home) >= kMostLean)) context.Report(SwingsOn(cloth.At.Place));
        }

        #endregion

        #region The component

        private void AddCommon(Cloth cloth, MergeContext merge)
        {
            var items = cloth.Items;
            var lead = cloth.Parts[0];
            var context = merge.Share(items);
            var place = PlaceOf(MergeContext.PlaceFor(cloth.Parts.Select(p => p.Set.Host.transform), context), cloth.Ties, context);
            if (!place)
            {
                context.Report(NoPlace(lead.Set.Host));
                return;
            }

            var colliders = cloth.Parts.Select(p => p.Set).Distinct().SelectMany(s => CollidersOf(s, context)).Distinct().ToList();
            merge.Tell(items, place.gameObject, context);
            if (merge.Picked)
            {
                // Only what the fields that are used can't take.
                ValuesOf(lead.Set, lead.Group, lead.Own.Springs, context.Report, LostReferences(lead.Set, lead.Group, place, context));
                ReportPicked(cloth, colliders.Count > 0, context);
                foreach (var part in cloth.Parts.Skip(1))
                    foreach (var (bone, reach) in part.BonesOf(s_radius)) bone.Radius = cloth.Values.Radius != null ? lead.Sampled(s_radius).At(part.PlaceOf(reach)) : 0f;
            }
            else
            {
                foreach (var part in cloth.Parts) ValuesOf(part.Set, part.Group, part.Own.Springs, part.Context.Report, LostReferences(part.Set, part.Group, place, part.Context));
                if (merge.Options.MergedCurves == MergedCurves.Smooth) ReportSmooth(cloth, context);
            }

            var trees = cloth.Parts.SelectMany(p => p.Group.Trees).ToList();
            var component = Write(trees, cloth.Values, place, colliders, IsOnAt(place, lead.Set), context);
            context.Chains(component, trees.ConvertAll(t => t.Chain), lead.Set);
            foreach (var part in cloth.Parts.GroupBy(p => p.Item).Select(own => own.First())) LeaveHost(part.Set, place, component, part.Context);
        }

        /// <summary>Which chains swing differently because the curves are not in steps.</summary>
        private static void ReportSmooth(Cloth cloth, PlanContext context)
        {
            var differ = cloth.Parts.FindAll(p => s_curved.Any(f => f.Get(cloth.Values) != null && !Fits(SampledCurve.Of(f.Get(cloth.Values)), WantedOf(new List<Part> { p }, f, cloth.Length, own => own), kSameCurve)));
            if (differ.Count == 0) return;
            var issue = new Issue(IssueLevel.Approximate, "ypcMergeSmooth", "Smooth curves run along the longest chain, so these swing differently: {0}", MergeContext.Names(differ.ConvertAll(p => MergeContext.NameOf(p.Item))));
            issue.Objects.AddRange(differ.Select(p => MergeContext.ShownOf(p.Item)).Where(o => o));
            context.Report(issue);
        }

        private static Values Copy(Values from) => new Values
        {
            Springs = from.Springs, Turns = from.Turns, Restores = from.Restores, Limits = from.Limits, FollowsAnimation = from.FollowsAnimation, Carried = from.Carried,
            Damping = from.Damping, Stiffness = from.Stiffness, LimitAngle = from.LimitAngle, Radius = from.Radius,
            Attenuation = from.Attenuation, Gravity = from.Gravity, Falloff = from.Falloff, World = from.World, Local = from.Local, LimitStiffness = from.LimitStiffness, Friction = from.Friction,
            Down = from.Down, SpringPower = from.SpringPower, SpringDistance = from.SpringDistance,
        };

        #endregion
    }
}
