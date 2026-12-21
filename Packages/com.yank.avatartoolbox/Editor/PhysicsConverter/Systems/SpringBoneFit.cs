using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// The forces of a model as VRM has them, and what its springs are carried along with.
    /// VRM knows only all or nothing for the second one: everything that moves the center moves the bones with it. What only some
    /// of the movement is taken out of lags less behind, and stronger forces do that as well, so they make up for it where that
    /// comes out closer than leaving it.
    /// </summary>
    internal sealed class SpringBoneFit
    {
        // Return 0.98. More would look the same.
        private const float kMostStrength = 50f;
        private const float kMostCarried = 0.9f;
        private const float kAll = 0.999f, kNothing = 1e-3f;
        // How much of the stronger forces is used, as a power of them, the most first. Where the source follows only the movement,
        // they also take away the swing it still has after a turn: with all of them a chain that goes along with all of the
        // movement hardly moves (JigglePhysics without air drag to VRM, 6° where the source swings 44°).
        private static readonly float[] s_shares = { 1f, 0.75f, 0.5f, 0.25f, 0f };
        // As in ExactFitPath: the simulation can't take out the turning.
        private const float kMostTurnFollow = 0.01f;
        // The least share of the source's swing that is not too little. Measured: at 0.4 that chain still swung only 11°, at 0.6
        // another swung far past its source (145° where it swings 80°).
        private const double kLeastSwing = 0.5;

        private readonly ChainSet _set;
        private readonly SystemId _target;
        private readonly PlanContext _context;
        /// <summary>Null when the source is of the family: its numbers are copied.</summary>
        private readonly FitResult _fit;

        private readonly Dictionary<(Chain, Transform), Transform> _centers = new Dictionary<(Chain, Transform), Transform>();
        private readonly HashSet<(Chain, int)> _inCenter = new HashSet<(Chain, int)>();
        /// <summary>How much of the movement a segment goes along with, other than through the center.</summary>
        private readonly Dictionary<BoneSample, float> _carried = new Dictionary<BoneSample, float>();
        private readonly HashSet<Feature> _left = new HashSet<Feature>();
        private readonly bool _compensates;
        /// <summary>The power of the stronger forces that is used, see <see cref="s_shares"/>.</summary>
        private readonly float _share = 1f;
        private float _needed, _used;

        /// <param name="heads">The first bone of every spring, with the chain it is from.</param>
        public SpringBoneFit(ChainSet set, IReadOnlyList<(Chain chain, Transform head)> heads, SystemId target, string targetName, PlanContext context)
        {
            _set = set;
            _target = target;
            _context = context;

            foreach (var group in heads.GroupBy(h => h.chain)) FindCenters(group.Key, group.Select(h => h.head).ToList());
            foreach (var chain in heads.Select(h => h.chain).Distinct()) FindCarried(chain);

            if (set.Mirror != null && set.Mirror.Family == Mirror.Vrm) return;
            var fitTarget = new FitTarget { Accumulates = true, Falloff = FalloffBasis.None };
            _fit = ChainFit.Fit(set, fitTarget, context.Options.FitLongChains, targetName);
            if (context.Options.ExactFit && !set.Accumulates) _fit = ExactFit.Apply(set, fitTarget, _fit);
            bool compensates = context.Options.ApproximateImmobile && _left.Count > 0 && IsWorthIt();
            if (compensates && context.Options.ExactFit) _share = ShareOf();
            _compensates = compensates && _share > 0f;
        }

        private static float FollowOf(BoneSample bone, int inertia) => inertia < bone.Follow.Length ? bone.Follow[inertia] : 0f;

        #region The center

        private void FindCenters(Chain chain, List<Transform> heads)
        {
            // It only takes out movement, while a center takes out turning as well.
            int hold = ChainFit.HoldOf(_set, chain);
            var segments = chain.Bones.Where(b => !b.Anchored).ToList();
            var all = Enumerable.Range(0, _set.Inertias.Count)
                .Where(i => i != hold && _set.Inertias[i].Position && segments.TrueForAll(b => FollowOf(b, i) >= kAll))
                .OrderByDescending(i => DepthOf(_set.Inertias[i].Reference));
            foreach (int chosen in all)
            {
                var reference = _set.Inertias[chosen].Reference;
                var centers = heads.ConvertAll(head => CenterFor(head, reference));
                if (centers.Exists(c => !c)) continue;

                for (int i = 0; i < heads.Count; i++) _centers[(chain, heads[i])] = centers[i];
                _inCenter.Add((chain, chosen));
                // What moves an object moves all that is under it.
                for (int i = 0; i < _set.Inertias.Count; i++)
                    if (!_set.Inertias[i].Reference || centers.TrueForAll(c => c.IsChildOf(_set.Inertias[i].Reference))) _inCenter.Add((chain, i));
                Describe(_set.Inertias[chosen], centers);
                return;
            }
        }

        private static int DepthOf(Transform t)
        {
            int depth = 0;
            for (; t; t = t.parent) depth++;
            return depth;
        }

        /// <summary>The nearest object that can stand for the reference: above the head, and not moved by any spring. Null when there is none in the source.</summary>
        private Transform CenterFor(Transform head, Transform reference)
        {
            var root = _context.Root.Root.transform;
            var center = reference;
            if (!reference)
            {
                // The root itself is not in a .vrm file.
                if (!_context.Root.Covers(head) || head == root) return null;
                for (center = head; center.parent != root;) center = center.parent;
                if (center == head) return null;
            }
            while (center && (!head.IsChildOf(center) || IsMoved(center, head))) center = center.parent;
            if (!_context.Root.Covers(center)) return null;
            return center == root && reference != root ? null : center;
        }

        private bool IsMoved(Transform t, Transform head)
        {
            for (; t && _context.Root.Covers(t); t = t.parent)
                if (t != head && _context.IsSimulated(t)) return true;
            return false;
        }

        private void Describe(InertiaFollow inertia, List<Transform> centers)
        {
            if (!inertia.Rotation) _context.Report(new Issue(IssueLevel.Approximate, "ypcTurnsToo", "{0} also follows turning, not only movement", _target));
            foreach (var center in centers.Distinct())
                if (center != inertia.Reference)
                    _context.Report(new Issue(IssueLevel.Approximate, "ypcInertiaWorld", "Movement damping follows {0} instead of {1}", center, inertia.Reference ? (object)inertia.Reference : "ypcWorld"));
        }

        /// <summary>Null for none.</summary>
        public Transform CenterOf(Chain chain, Transform head) => _centers.TryGetValue((chain, head), out var center) ? center : null;

        #endregion

        #region What the center does not do

        private void FindCarried(Chain chain)
        {
            int hold = ChainFit.HoldOf(_set, chain);
            foreach (var bone in chain.Bones)
            {
                if (bone.Anchored) continue;
                float free = 1f;
                for (int i = 0; i < _set.Inertias.Count; i++)
                {
                    if (!_set.Inertias[i].Position || _inCenter.Contains((chain, i))) continue;
                    float follow = FollowOf(bone, i);
                    if (i == hold) follow /= Mathf.Max(1f - bone.Keep, 1e-4f);
                    if (follow <= kNothing) continue;
                    free *= 1f - Mathf.Min(follow, 1f);
                    _left.Add(i == hold && _set.Used.InUse.ContainsKey(Feature.Stiffness) ? Feature.Stiffness : Feature.Inertia);
                }
                _carried[bone] = 1f - free;
            }
        }

        /// <summary>
        /// Stronger forces also make the chain turn and swing faster. That is worth it where it lags far behind, so with little
        /// speed kept, or where it goes along with nearly all of the movement; on long chains it shows more. One answer for the
        /// whole source, by length: bones that differ would look odd.
        /// </summary>
        private bool IsWorthIt()
        {
            float length = 0f, keep = 0f, carried = 0f;
            foreach (var bone in _carried)
            {
                length += bone.Key.Length;
                keep += bone.Key.Keep * bone.Key.Length;
                carried += bone.Value * bone.Key.Length;
            }
            if (length <= 0f) return false;
            keep /= length;
            carried /= length;
            // 5 segments of 0.1 m may add up to a little less than what each of them has.
            const float rounding = 1e-5f;
            return keep < 0.5f - rounding || carried >= 0.9f - rounding || carried >= 0.5f - rounding && ChainFit.Runs(_set).Max(r => r.Length.Length) <= 5;
        }

        /// <summary>
        /// The most of <see cref="s_shares"/> with which the chain still swings at least half as far as the source after a quick
        /// turn and after a quick step, both simulated (<see cref="ExactFitFeel"/>). Less would let it lag further behind the
        /// movement, which is what the stronger forces are for. All of them where the simulation can't show what the source does:
        /// what it follows takes out the turning as well, or VRM gets some of it from a center.
        /// </summary>
        private float ShareOf()
        {
            if (_centers.Count > 0 || (_set.Step & SourceStep.Unknown) != 0) return 1f;
            var runs = ChainFit.Runs(_set);
            if (runs.Count == 0 || runs.Exists(r => r.TurnFollow != null && Array.Exists(r.TurnFollow, f => f > kMostTurnFollow))) return 1f;
            try
            {
                bool imitated = _set.System == SystemId.ImitatedPhysics;
                var feels = runs.ConvertAll(run =>
                {
                    var sim = new ChainSim(run.Length.Length);
                    sim.Load(run, imitated, run.MoveFollow);
                    return new ExactFitFeel(sim.Record(ExactFitFeel.Motion));
                });
                var ends = ExactFitFeel.NewEnds();
                foreach (float share in s_shares)
                {
                    // The paths together, by their length; those where the source hardly swings say nothing.
                    double swing = 0.0, length = 0.0;
                    for (int r = 0; r < runs.Count; r++)
                    {
                        var sim = new ChainSim(runs[r].Length.Length);
                        sim.Load(TargetOf(runs[r], share));
                        double least = feels[r].LeastSwing(sim.Record(ExactFitFeel.Motion), ends);
                        if (double.IsInfinity(least)) continue;
                        float along = runs[r].Length.Sum();
                        swing += least * along;
                        length += along;
                    }
                    if (length <= 0.0 || swing >= kLeastSwing * length) return share;
                }
                return 0f;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return 1f;
            }
        }

        /// <summary>One path as VRM moves it with <paramref name="share"/> of the stronger forces, see <see cref="ForceOf"/>.</summary>
        private ForceRun TargetOf(ForceRun source, float share)
        {
            int count = source.Length.Length;
            var run = new ForceRun
            {
                Length = source.Length,
                Rest = source.Rest,
                Return = new float[count],
                Keep = new float[count],
                Pull = new float[count],
                Acceleration = new float[count],
                Falloff = new float[count],
                Basis = FalloffBasis.None,
                Down = _fit.Down,
                Accumulates = true,
                Step = SourceStep.Force,
            };
            for (int i = 0; i < count; i++)
            {
                var segment = _fit.Segments[source.Bones[i]];
                float strength = Mathf.Min(segment.Return / Mathf.Max(1f - segment.Return, 1e-4f), kMostStrength) / WeakerBy(source.Bones[i], share);
                run.Return[i] = strength / (1f + strength);
                run.Keep[i] = Mathf.Clamp01(segment.Keep);
                run.Pull[i] = segment.Pull;
                run.Acceleration[i] = segment.Return > 1e-6f ? 3600f * segment.Pull * strength * source.Length[i] : segment.Acceleration;
            }
            return run;
        }

        /// <summary>What the forces of a segment are divided by.</summary>
        private float WeakerBy(BoneSample bone, float share) =>
            _carried.TryGetValue(bone, out float carried) ? Mathf.Pow(1f - Mathf.Min(carried, kMostCarried), share) : 1f;

        #endregion

        /// <summary>
        /// For a bone that is only to follow the one before it. It keeps all of its speed: that way it lags least behind a parent that
        /// moves (less than 0.2° on average, where a drag of 1 gives 0.6°), and the stiffness alone calms it down within a few steps.
        /// </summary>
        public static SpringForce Hold(float length) => new SpringForce { Stiffness = 60f * length * kMostStrength, Direction = Vector3.down };

        /// <summary>The fields for the segment that ends at <paramref name="tip"/>.</summary>
        /// <param name="length">As the target measures it.</param>
        public SpringForce ForceOf(BoneSample tip, float length)
        {
            if (_fit == null) return SpringForce.FromMirror(tip.Mirror);

            var segment = _fit.Segments[tip];
            float needed = segment.Return / Mathf.Max(1f - segment.Return, 1e-4f), strength = Mathf.Min(needed, kMostStrength);
            float scale = 60f * length;
            if (_compensates) scale /= WeakerBy(tip, _share);
            if ((needed - strength) * scale > _needed - _used) (_needed, _used) = (needed * scale, strength * scale);
            return new SpringForce
            {
                Stiffness = strength * scale,
                // Where nothing pulls back there is no angle to go by, only the force.
                Power = segment.Return > 1e-6f ? strength * scale * Mathf.Abs(segment.Pull) : Mathf.Abs(segment.Acceleration) / 60f,
                Direction = segment.Pull < 0f ? -_fit.Down : _fit.Down,
                Drag = Mathf.Clamp01(1f - segment.Keep),
            };
        }

        /// <summary>To be called once all forces have been taken.</summary>
        public void Report()
        {
            _context.Handled(Feature.Return, Feature.Keep, Feature.Gravity, Feature.GravityDirection, Feature.GravityFalloff, Feature.SecondGravity);
            if (_fit != null)
                foreach (var issue in _fit.Issues) _context.Report(issue);
            if (SpringBones.IsOutOfRange(_needed, _used)) _context.Report(SpringBones.Range(SpringForce.StiffnessPath, _needed, _used));

            foreach (var feature in new[] { Feature.Stiffness, Feature.Inertia })
            {
                if (!_left.Contains(feature)) _context.Handled(feature);
                else if (_compensates)
                    _context.Report(new Issue(IssueLevel.Approximate, "ypcInertiaBaked", "{0} has no setting for {1}. Uses stiffer bones instead", _target, feature) { Feature = feature });
            }
            if (_left.Count == 0 || _compensates) _context.Handled(Feature.InertiaReference);
        }
    }
}
