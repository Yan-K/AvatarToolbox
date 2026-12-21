using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    // All systems come down to the same few numbers per segment:
    //   ρ = Return ÷ (1 − Return), how strongly it goes back to rest;
    //   w = the tangent of the sag, gravity over that strength, and f = w·ρ·L, gravity as a movement per step in meters;
    //   F = how much of w is taken off in the first pose.
    // A segment comes to rest along normalize(b + w·Down), b being its rest direction. Where bending adds up, b turns with the
    // segment before it; elsewhere only with the root. So hanging is a matter of w alone, and swinging one of Return and Keep.

    /// <summary>One way from a fixed joint to an end, without the fixed joint. Bones before a branch are in several of them.</summary>
    public sealed class ForceRun
    {
        /// <summary>The tips of the segments. Null in a run made by hand.</summary>
        public BoneSample[] Bones;
        public float[] Length;
        /// <summary>World directions in the pose as it is in the editor, of length 1.</summary>
        public Vector3[] Rest;
        public float[] Return, Keep;
        /// <summary>w. Negative = away from <see cref="Down"/>.</summary>
        public float[] Pull;
        /// <summary>3600·f in m/s², with the sign of <see cref="Pull"/>. Null in a run made by hand = what Pull says.</summary>
        public float[] Acceleration;
        public float[] Falloff;
        public FalloffBasis Basis;
        public Vector3 Down = Vector3.down;
        public bool Accumulates;
        /// <summary>How far the segments go along with the parent of the root, see <see cref="ChainFit.HoldOf"/>. Null = not at all.</summary>
        public float[] Hold;
        /// <summary>
        /// 0–1: how much of the turning and of the movement of what the root is fixed to the segments go along with besides
        /// <see cref="Hold"/>, all inertias together. Null = none.
        /// </summary>
        public float[] TurnFollow, MoveFollow;
        /// <summary>Only for simulating.</summary>
        public SourceStep Step;
    }

    /// <summary>What matters of the system to convert to.</summary>
    public sealed class FitTarget
    {
        /// <summary>Bending adds up along the chain.</summary>
        public bool Accumulates;
        /// <summary>One force for the whole component (Dynamic Bone); otherwise every segment has its own gravity.</summary>
        public bool OneForce;
        /// <summary>What its gravity falloff looks at; None = it has none.</summary>
        public FalloffBasis Falloff;
        /// <summary>With <see cref="OneForce"/>: it has a following of the movement alone (m_Inert), with which immobile and stiffness are made up.</summary>
        public bool Inert;
    }

    /// <summary>At 60 steps per second; signs as in <see cref="ForceRun"/>.</summary>
    public struct SegmentForce
    {
        public float Return, Keep, Pull, Acceleration, Falloff;
        /// <summary>0–1, only with <see cref="FitTarget.Inert"/>: how much of the movement of what the root is fixed to the segment goes along with.</summary>
        public float Inert;
    }

    public sealed class FitResult
    {
        /// <summary>For every bone that is not anchored.</summary>
        public readonly Dictionary<BoneSample, SegmentForce> Segments = new Dictionary<BoneSample, SegmentForce>();
        /// <summary>Of length 1; straight down without gravity.</summary>
        public Vector3 Down;
        /// <summary>Only with <see cref="FitTarget.OneForce"/>, in meters per step along <see cref="Down"/>: the force that always acts, and the one that cancels out in the first pose.</summary>
        public float AlwaysStep, FalloffStep;
        /// <summary>Whether long chains were made up for; without it a long chain does not rest where the source does.</summary>
        public bool Compensated;
        /// <summary>For the adapter to report.</summary>
        public readonly List<Issue> Issues = new List<Issue>();
    }

    /// <summary>
    /// Finds the forces with which a chain hangs and swings in the target as it does in the source, although bending adds up along
    /// the chain in some systems and not in others.
    /// </summary>
    public static class ChainFit
    {
        /// <summary>With this many segments the swing is clearly different whatever the numbers are.</summary>
        public const int LongChain = 6;

        // Shorter segments have no direction, and the systems leave them out as well.
        private const float kShortest = 1e-5f;
        // So that a force can still be written as w where nothing pulls back.
        private const float kLeastStrength = 1e-9f;
        // What gravity this much stronger than the way back can't reach, no gravity can.
        private const float kMostPull = 10f;
        // One force for a chain that the source bends further down than the target can ever hang: so many times the strongest
        // force of the source at most. More would only hold the chain still.
        private const float kMostOneForce = 4f;
        // Degrees short of the most a force can bend the chain down, which is near enough.
        private const float kNearEnough = 1f;

        #region Reading the model

        /// <summary>What a root is fixed to. An object at the top of the scene has no parent and stands for itself.</summary>
        public static Transform AnchorOf(Transform root) => root.parent ? root.parent : root;

        /// <summary>
        /// Index in <see cref="ChainSet.Inertias"/> of the one that works like stiffness: it follows the movement, not the turning,
        /// of what the root is fixed to. It pushes in every step and the push becomes speed, while all other inertias move the bone
        /// together with its last position. So its <see cref="BoneSample.Follow"/> ÷ max(1 − Keep, 1e-4) is that of the others.
        /// −1 = there is none.
        /// </summary>
        public static int HoldOf(ChainSet set, Chain chain)
        {
            var anchor = AnchorOf(chain.Root);
            return set.Inertias.FindIndex(i => i.Position && !i.Rotation && i.Reference == anchor);
        }

        /// <summary>A run for every end, with one direction of gravity for all.</summary>
        public static List<ForceRun> Runs(ChainSet set) => Runs(set, out _);

        private static List<ForceRun> Runs(ChainSet set, out bool mixed)
        {
            var down = DownOf(set);
            var runs = new List<ForceRun>();
            mixed = false;
            foreach (var chain in set.Chains)
            {
                var goesOn = new HashSet<int>(chain.Bones.Where(b => !b.Anchored).Select(b => b.Parent));
                int hold = set.System == SystemId.DynamicBone ? -1 : HoldOf(set, chain);
                for (int i = 0; i < chain.Bones.Count; i++)
                {
                    if (chain.Bones[i].Anchored || goesOn.Contains(i)) continue;
                    var run = RunTo(set, chain, i, hold, down, ref mixed);
                    if (run.Bones.Length > 0) runs.Add(run);
                }
            }
            return runs;
        }

        private static ForceRun RunTo(ChainSet set, Chain chain, int end, int hold, Vector3 down, ref bool mixed)
        {
            var bones = new List<BoneSample>();
            for (int i = end; !chain.Bones[i].Anchored; i = chain.Bones[i].Parent)
                if (chain.Bones[i].Length >= kShortest) bones.Add(chain.Bones[i]);
            bones.Reverse();

            int count = bones.Count;
            var run = new ForceRun
            {
                Bones = bones.ToArray(),
                Length = bones.Select(b => b.Length).ToArray(),
                Rest = bones.Select(b => (b.Position - chain.Bones[b.Parent].Position) / b.Length).ToArray(),
                Return = bones.Select(b => b.Return).ToArray(),
                Keep = bones.Select(b => b.Keep).ToArray(),
                Pull = new float[count],
                Acceleration = new float[count],
                Falloff = new float[count],
                Down = down,
                Accumulates = set.Accumulates,
                Hold = hold >= 0 ? bones.Select(b => hold < b.Follow.Length ? b.Follow[hold] : 0f).ToArray() : null,
                TurnFollow = new float[count],
                MoveFollow = new float[count],
                Step = set.Step,
            };
            for (int i = 0; i < count; i++)
            {
                float turn = 1f, move = 1f;
                for (int j = 0; j < set.Inertias.Count && j < bones[i].Follow.Length; j++)
                {
                    if (j == hold) continue;
                    float left = 1f - Mathf.Clamp01(bones[i].Follow[j]);
                    if (set.Inertias[j].Rotation) turn *= left;
                    if (set.Inertias[j].Position) move *= left;
                }
                (run.TurnFollow[i], run.MoveFollow[i]) = (1f - turn, 1f - move);
            }
            for (int i = 0; i < count; i++)
            {
                float faded = 0f;
                foreach (var pull in bones[i].Gravity)
                {
                    float w = PullOf(bones[i], pull), along = Vector3.Dot(pull.Direction, down);
                    if (w == 0f) continue;
                    run.Pull[i] += w * along;
                    run.Acceleration[i] += pull.Acceleration * along;
                    faded += w * along * pull.Falloff;
                    if (run.Basis == FalloffBasis.None && pull.Falloff != 0f) run.Basis = pull.Basis;
                    // More than 1° away from the common direction, or from the opposite one.
                    mixed |= Mathf.Abs(along) < 0.99985f;
                }
                if (faded == 0f) continue;
                float share = run.Pull[i] != 0f ? faded / run.Pull[i] : 0f;
                run.Falloff[i] = Mathf.Clamp01(share);
                mixed |= run.Pull[i] == 0f || Mathf.Abs(share - run.Falloff[i]) > 1e-3f;
            }
            return run;
        }

        private static Vector3 DownOf(ChainSet set)
        {
            Vector3 sum = Vector3.zero, strongest = Vector3.down;
            float all = 0f, most = 0f;
            foreach (var chain in set.Chains)
                foreach (var bone in chain.Bones)
                {
                    if (bone.Anchored || bone.Length < kShortest) continue;
                    foreach (var pull in bone.Gravity)
                    {
                        float w = PullOf(bone, pull);
                        sum += pull.Direction * w;
                        all += w;
                        if (w > most) (most, strongest) = (w, pull.Direction);
                    }
                }
            return sum.magnitude > 1e-4f * all ? sum / sum.magnitude : strongest;
        }

        // The tangent of an angle near 90° is nothing to go by.
        private static float PullOf(BoneSample bone, GravityPull pull) =>
            pull.SagDegrees <= 89f ? Mathf.Tan(pull.SagDegrees * Mathf.Deg2Rad) : pull.Acceleration / 3600f / Low(Strength(bone.Return), bone.Length);

        #endregion

        #region Hanging

        /// <summary>The directions of the segments at rest under gravity, after the editor's pose was turned by <paramref name="turn"/>.</summary>
        public static Vector3[] Hang(ForceRun run, bool falloff, Quaternion turn) => Hang(run, falloff, turn, out _);

        /// <param name="facing">How much of the falloff acts on each segment: the cosine of the turn it looks at, not below 0.</param>
        private static Vector3[] Hang(ForceRun run, bool falloff, Quaternion turn, out float[] facing)
        {
            int count = run.Length.Length;
            var hang = new Vector3[count];
            facing = new float[count];
            var bent = turn;
            for (int i = 0; i < count; i++)
            {
                var from = run.Accumulates ? bent : turn;
                Vector3 rest = from * run.Rest[i], now = rest;
                float share = falloff ? run.Falloff[i] : 0f;
                // The falloff depends on the direction the segment ends up in, unless it looks at the root.
                bool atOnce = share == 0f || run.Basis == FalloffBasis.RootRotation;
                for (int step = 0; step < 200; step++)
                {
                    var next = Bend(rest, run.Pull[i] * (1f - share * Facing(run, turn, from, rest, now)), run.Down);
                    // Going all the way would jump back and forth.
                    if (!atOnce) next = (now + next).normalized;
                    var change = next - now;
                    now = next;
                    if (atOnce || Mathf.Max(Mathf.Abs(change.x), Mathf.Abs(change.y), Mathf.Abs(change.z)) < 1e-7f) break;
                }
                facing[i] = Facing(run, turn, from, rest, now);
                hang[i] = now;
                if (run.Accumulates) bent = Shapes.Turn(rest, now) * from;
            }
            return hang;
        }

        private static float Facing(ForceRun run, Quaternion turn, Quaternion from, Vector3 rest, Vector3 now)
        {
            float cosine;
            if (run.Basis == FalloffBasis.RootRotation) cosine = Vector3.Dot(turn * run.Down, run.Down);
            else if (run.Basis == FalloffBasis.Bone) cosine = Vector3.Dot(rest, now);
            else cosine = Vector3.Dot(Shapes.Turn(rest, now) * (from * run.Down), run.Down);
            return Mathf.Max(cosine, 0f);
        }

        private static Vector3 Bend(Vector3 rest, float pull, Vector3 down)
        {
            var sum = rest + pull * down;
            float size = sum.magnitude;
            return size > 1e-6f ? sum / size : rest;
        }

        /// <summary>The direction from the fixed joint to the end.</summary>
        public static Vector3 TipDirection(Vector3[] directions, float[] length)
        {
            var sum = Vector3.zero;
            for (int i = 0; i < directions.Length; i++) sum += directions[i] * length[i];
            float size = sum.magnitude;
            return size > 1e-6f ? sum / size : directions[directions.Length - 1];
        }

        /// <summary>
        /// A chain that hangs straight down does not show gravity. The turn puts it at 45° to the vertical, on the side where it
        /// is; none when it is already more than 10° away from it.
        /// </summary>
        public static Quaternion PoseTurn(ForceRun run)
        {
            var across = Vector3.Cross(run.Rest[0], run.Down);
            if (across.magnitude >= 0.17f) return Quaternion.identity;
            float angle = Shapes.Angle(run.Rest[0], run.Down);
            return Quaternion.AngleAxis(angle - (angle > 90f ? 135f : 45f), across.magnitude > 1e-4f ? across / across.magnitude : SideOf(run.Down));
        }

        /// <summary>A turn after which the chain lies flat and falloff does nothing: a quarter turn around its own direction, so that what was down is level.</summary>
        public static Quaternion LevelTurn(ForceRun run)
        {
            var tip = TipDirection(run.Rest, run.Length);
            var level = tip - run.Down * Vector3.Dot(tip, run.Down);
            return Quaternion.AngleAxis(90f, level.magnitude >= 0.1f ? level.normalized : SideOf(run.Down));
        }

        private static Vector3 SideOf(Vector3 down) => Mathf.Abs(down.x) > 0.9848f ? Vector3.forward : Vector3.right;

        /// <summary>
        /// The number, 0 to <paramref name="max"/>, with which the target's end hangs as far from its rest direction as that of
        /// the source. <paramref name="pose"/> gives the target's directions for a number and a turn, and must go further with a
        /// larger number. <paramref name="turn"/> null = <see cref="PoseTurn"/>.
        /// </summary>
        public static float MatchTip(ForceRun source, bool falloff, float max, Func<float, Quaternion, Vector3[]> pose, Quaternion? turn = null)
        {
            var turned = turn ?? PoseTurn(source);
            var rest = turned * TipDirection(source.Rest, source.Length);
            float wanted = Shapes.Angle(rest, TipDirection(Hang(source, falloff, turned), source.Length));
            // Near the most it can reach the angle hardly grows, and the force that is still added makes the chain stiff.
            wanted = Mathf.Min(wanted, Shapes.Angle(rest, TipDirection(pose(max, turned), source.Length)) - kNearEnough);
            float low = 0f, high = max;
            for (int i = 0; i < 40; i++)
            {
                float middle = (low + high) * 0.5f;
                if (Shapes.Angle(rest, TipDirection(pose(middle, turned), source.Length)) < wanted) low = middle;
                else high = middle;
            }
            return (low + high) * 0.5f;
        }

        #endregion

        #region Strength

        /// <summary>
        /// What to multiply the strength ρ of a segment with, the first one being 1, so that the chain swings about as far. Not for a
        /// chain whose bending adds up going to one force, which <see cref="AnswerFit"/> does.
        /// </summary>
        public static float Taper(bool sourceAccumulates, bool targetAccumulates, int segment) =>
            sourceAccumulates == targetAccumulates ? 1f : sourceAccumulates ? 1f / segment : segment;

        private static float Strength(float ret) => ret / Mathf.Max(1f - ret, 1e-6f);
        private static float ReturnOf(float strength) => strength / (1f + strength);
        private static float Low(float strength, float length) => Mathf.Max(strength, kLeastStrength) * length;

        /// <summary>
        /// 0–1: how far gravity is so much stronger than the way back that the angle of the sag says nothing any more and the force
        /// itself has to be carried over. Starts at about 63° of sag and is 1 from 76°. Without any way back falloff does not count.
        /// </summary>
        public static float Dominance(float ret, float pull, float falloff) => Mathf.Clamp01((Mathf.Abs(pull) * (ret < 1e-4f ? 1f : 1f - falloff) - 2f) * 0.5f);

        /// <summary>
        /// From <see cref="BoneSample.Return"/> to the one in the fields of PhysBone and ImitatedPhysics 1.1. They don't add a
        /// force but pull to a point one bone length away, so gravity is never stronger than the pull, and where it has to be the
        /// pull must hold it.
        /// </summary>
        public static float ToFixedLength(float ret, float pull, float falloff)
        {
            float share = Dominance(ret, pull, falloff);
            if (share == 0f || ret >= 1f) return ret;
            float left = Mathf.Abs(pull) * (1f - falloff);
            if (ret < 1e-4f && left < 4f) left = Mathf.Abs(pull);
            return ReturnOf(Mathf.Max(Strength(ret), kLeastStrength) * (1f + share * (Mathf.Sqrt(1f + left * left) - 1f)));
        }

        /// <summary>The reverse.</summary>
        public static float FromFixedLength(float ret, float pull, float falloff)
        {
            float left = Mathf.Abs(pull) * (1f - falloff);
            if (left <= 2f || ret >= 1f) return ret;
            return ReturnOf(Strength(ret) / (1f + Mathf.Clamp01((left - 2f) * 0.5f) * (Mathf.Sqrt(1f + left * left) - 1f)));
        }

        #endregion

        #region Fitting

        // What a run comes to in the target. Always and Fading are signed like ForceRun.Pull.
        private sealed class Fitted
        {
            public float[] Strength, Return, Keep, Inert, Pull, Falloff;
            public float Always, Fading;
        }

        /// <param name="compensate">Makes up for the bending that adds up in one of the two systems only. Without it every segment is converted as if it were alone.</param>
        /// <param name="targetName">For the issues.</param>
        public static FitResult Fit(ChainSet set, FitTarget target, bool compensate, string targetName)
        {
            var result = new FitResult { Down = DownOf(set), Compensated = compensate };
            var runs = Runs(set, out bool mixed);
            var fits = runs.ConvertAll(run => Fit(run, target, compensate));
            if (target.OneForce) ShareForce(runs, fits, result, ref mixed);

            for (int r = 0; r < runs.Count; r++)
                for (int i = 0; i < runs[r].Bones.Length; i++)
                    result.Segments[runs[r].Bones[i]] = new SegmentForce
                    {
                        Return = fits[r].Return[i],
                        Keep = fits[r].Keep[i],
                        Pull = fits[r].Pull[i],
                        Acceleration = 3600f * fits[r].Pull[i] * Low(fits[r].Strength[i], runs[r].Length[i]),
                        Falloff = fits[r].Falloff[i],
                        Inert = fits[r].Inert[i],
                    };
            AddShort(set, result);
            AddIssues(set, runs, target, targetName, mixed, result.Issues);
            return result;
        }

        private static Fitted Fit(ForceRun run, FitTarget target, bool compensate)
        {
            int count = run.Length.Length;
            var fit = new Fitted
            {
                Strength = new float[count], Return = new float[count], Keep = (float[])run.Keep.Clone(), Inert = new float[count],
                Pull = (float[])run.Pull.Clone(), Falloff = (float[])run.Falloff.Clone(),
            };
            var steps = Steps(run);
            var shares = Dominances(run, steps);
            if (compensate && target.OneForce && run.Accumulates && !target.Accumulates)
            {
                // The force pulls back as well, and how strong it has to be depends on the elasticity: first as if the target hung
                // like the source with the source's force, then once more with the force that came out.
                var hang = Hang(run, true, Quaternion.identity, out var facing);
                var source = new float[count];
                for (int i = 0; i < count; i++)
                    if ((run.Step & (SourceStep.FixedLength | SourceStep.Unknown)) == 0) source[i] = PulledBack(run, i, steps[i] * (1f - run.Falloff[i] * facing[i]), hang[i]);
                Answer(run, target, source, Enumerable.Range(0, count).Select(i => PulledBack(run, i, steps[i], hang[i])).ToArray(), fit);
                SolveOneForce(run, target, compensate, steps, shares, fit);
                Answer(run, target, source, Enumerable.Range(0, count).Select(i =>
                    PulledBack(run, i, fit.Always, Bend(run.Rest[i], fit.Always / Low(fit.Strength[i], run.Length[i]), run.Down))).ToArray(), fit);
            }
            else
                for (int i = 0; i < count; i++)
                {
                    fit.Strength[i] = Strength(run.Return[i]) * (compensate ? Taper(run.Accumulates, target.Accumulates, i + 1) : 1f);
                    fit.Return[i] = run.Return[i] >= 1f ? 1f : ReturnOf(fit.Strength[i]);
                }

            if (target.OneForce) SolveOneForce(run, target, compensate, steps, shares, fit);
            else
            {
                if (compensate && run.Accumulates != target.Accumulates) SolveSegments(run, target, steps, shares, fit);
                if (target.Falloff == FalloffBasis.None) BakeFalloff(run, target, shares, fit);
            }
            return fit;
        }

        /// <summary>From a chain whose bending adds up to one force, whose bending does not.</summary>
        private static void Answer(ForceRun run, FitTarget target, float[] source, float[] made, Fitted fit)
        {
            var segments = new AnswerFit.Segment[run.Length.Length];
            // Where the source pulls to a point, gravity it cannot outweigh was taken out of Return; it has the pull that holds it.
            bool toPoint = (run.Step & SourceStep.FixedLength) != 0;
            for (int i = 0; i < segments.Length; i++)
                segments[i] = new AnswerFit.Segment
                {
                    Return = toPoint ? ToFixedLength(run.Return[i], run.Pull[i], run.Falloff[i]) : run.Return[i],
                    Keep = run.Keep[i],
                    Length = run.Length[i],
                    Hold = run.Hold != null ? run.Hold[i] : 0f,
                    TurnFollow = run.TurnFollow != null ? run.TurnFollow[i] : 0f,
                    MoveFollow = run.MoveFollow != null ? run.MoveFollow[i] : 0f,
                    Gravity = source[i],
                    TargetGravity = made[i],
                    Limit = LimitOf(run.Bones?[i]?.Limit),
                };
            var answers = AnswerFit.ToDynamicBone(segments, target.Inert);
            for (int i = 0; i < answers.Length; i++)
            {
                fit.Return[i] = answers[i].Return;
                fit.Strength[i] = Strength(answers[i].Return);
                fit.Keep[i] = answers[i].Keep;
                fit.Inert[i] = answers[i].Inert;
            }
        }

        private static float LimitOf(AngleLimit limit) =>
            limit == null ? 0f : Mathf.Max(limit.Shape == LimitShape.Polar ? Mathf.Max(limit.MaxDegrees, limit.MaxYawDegrees) : limit.MaxDegrees, 1e-3f);

        /// <summary>See <see cref="AnswerFit.Segment.Gravity"/>; <paramref name="step"/> with the sign of <see cref="ForceRun.Pull"/>.</summary>
        private static float PulledBack(ForceRun run, int i, float step, Vector3 direction) =>
            Mathf.Max(step * Vector3.Dot(direction, run.Down), 0f) / Mathf.Max(run.Length[i], 1e-6f);

        /// <summary>f of every segment, in meters per step.</summary>
        private static float[] Steps(ForceRun run)
        {
            var steps = new float[run.Length.Length];
            for (int i = 0; i < steps.Length; i++)
                steps[i] = run.Acceleration != null ? run.Acceleration[i] / 3600f : run.Pull[i] * Low(Strength(run.Return[i]), run.Length[i]);
            return steps;
        }

        private static float[] Dominances(ForceRun run, float[] steps)
        {
            var shares = new float[steps.Length];
            for (int i = 0; i < shares.Length; i++) shares[i] = Dominance(run.Return[i], steps[i] / Low(Strength(run.Return[i]), run.Length[i]), run.Falloff[i]);
            return shares;
        }

        /// <summary>Goes along the chain as the target bends it, and takes for every segment the gravity that brings it closest to where the source has it.</summary>
        private static void SolveSegments(ForceRun run, FitTarget target, float[] steps, float[] shares, Fitted fit)
        {
            var turn = PoseTurn(run);
            var bare = Pulls(run, Hang(run, false, turn), turn, target.Accumulates);
            var faded = Pulls(run, Hang(run, true, turn), turn, target.Accumulates);
            Hang(Like(run, target.Accumulates, faded, new float[bare.Length], FalloffBasis.BoneTotal), false, turn, out var facing);
            for (int i = 0; i < bare.Length; i++)
            {
                // In another pose than the first one the falloff can't be told from the gravity.
                float falloff = turn != Quaternion.identity ? run.Falloff[i]
                    : Mathf.Abs(bare[i]) > 1e-5f ? Mathf.Clamp01((1f - faded[i] / bare[i]) / Mathf.Max(facing[i], 0.05f)) : 0f;
                fit.Pull[i] = shares[i] == 0f ? bare[i] : Mathf.Lerp(bare[i] * fit.Strength[i] * run.Length[i], steps[i], shares[i]) / Low(fit.Strength[i], run.Length[i]);
                fit.Falloff[i] = Mathf.Lerp(falloff, run.Falloff[i], shares[i]);
            }
        }

        /// <summary>w for every segment of a chain with the rest directions of <paramref name="run"/>, so that it hangs as near to <paramref name="hang"/> as it can.</summary>
        private static float[] Pulls(ForceRun run, Vector3[] hang, Quaternion turn, bool accumulates)
        {
            var pulls = new float[hang.Length];
            var bent = turn;
            for (int i = 0; i < pulls.Length; i++)
            {
                var rest = bent * run.Rest[i];
                pulls[i] = Nearest(rest, hang[i], run.Down);
                if (accumulates) bent = Shapes.Turn(rest, Bend(rest, pulls[i], run.Down)) * bent;
            }
            return pulls;
        }

        // Gravity moves a direction only in the plane of the rest direction and down, so the wanted one is projected on that.
        private static float Nearest(Vector3 rest, Vector3 wanted, Vector3 down)
        {
            var side = Vector3.Cross(rest, down);
            float size = side.magnitude;
            if (size < 1e-4f) return 0f;
            side /= size;
            float pull = Vector3.Dot(Vector3.Cross(rest, wanted), side) / Mathf.Max(Vector3.Dot(Vector3.Cross(wanted, down), side), 0.001f);
            return Mathf.Abs(pull) < 1e-5f ? 0f : Mathf.Clamp(pull, -kMostPull, kMostPull);
        }

        /// <summary>For a target without falloff: leaves the gravity that acts in the editor's pose.</summary>
        private static void BakeFalloff(ForceRun run, FitTarget target, float[] shares, Fitted fit)
        {
            if (Array.TrueForAll(fit.Falloff, f => f == 0f)) return;
            // Looking at the root only says nothing about a single bone.
            var basis = run.Basis == FalloffBasis.Bone ? FalloffBasis.Bone : FalloffBasis.BoneTotal;
            var own = Like(run, target.Accumulates, fit.Pull, fit.Falloff, basis);
            var hang = Hang(own, true, Quaternion.identity, out var facing);
            // Nearly straight down the angle is no help, but there the force itself is known.
            bool byForce = Array.Exists(shares, s => s > 0f);
            var pulls = byForce ? (float[])fit.Pull.Clone() : Pulls(own, hang, Quaternion.identity, target.Accumulates);
            for (int i = 0; i < pulls.Length; i++)
            {
                if (byForce) pulls[i] *= 1f - fit.Falloff[i] * facing[i];
                fit.Falloff[i] = 0f;
            }
            fit.Pull = pulls;
        }

        private static ForceRun Like(ForceRun run, bool accumulates, float[] pull, float[] falloff, FalloffBasis basis) => new ForceRun
        {
            Length = run.Length,
            Rest = run.Rest,
            Return = run.Return,
            Keep = run.Keep,
            Pull = pull,
            Falloff = falloff,
            Basis = basis,
            Down = run.Down,
            Accumulates = accumulates,
        };

        /// <summary>
        /// One force has to do for all segments, so only the end can hang as it should. Its falloff looks at the root alone, while
        /// in the source bending takes it off as well; so the two parts are solved in two poses, the editor's and one where falloff
        /// does nothing.
        /// </summary>
        private static void SolveOneForce(ForceRun run, FitTarget target, bool compensate, float[] steps, float[] shares, Fitted fit)
        {
            bool fades = target.Falloff != FalloffBasis.None;
            if (!compensate)
            {
                fit.Fading = fades ? steps[0] * run.Falloff[0] : 0f;
                fit.Always = steps[0] - fit.Fading;
                return;
            }
            float most = shares.Max();
            if (most < 1f && Array.Exists(run.Pull, w => w != 0f))
            {
                float sign = run.Pull.Sum() < 0f ? -1f : 1f;
                Vector3[] Pose(float step, Quaternion turned)
                {
                    var directions = new Vector3[run.Length.Length];
                    for (int i = 0; i < directions.Length; i++) directions[i] = Bend(turned * run.Rest[i], sign * step / Low(fit.Strength[i], run.Length[i]), run.Down);
                    return directions;
                }

                float strongest = Mathf.Min(2f, kMostOneForce * steps.Max(s => Mathf.Abs(s)));
                float still = MatchTip(run, true, strongest, Pose), level = still;
                if (fades && Array.Exists(run.Falloff, f => f != 0f)) level = Mathf.Max(still, MatchTip(run, true, strongest, Pose, LevelTurn(run)));
                fit.Fading = sign * Mathf.Min((level - still) / Vector3.Dot(PoseTurn(run) * run.Down, run.Down), level);
                fit.Always = sign * level - fit.Fading;
            }
            if (most == 0f) return;

            float length = run.Length.Sum(), all = 0f, faded = 0f;
            for (int i = 0; i < steps.Length; i++)
            {
                all += steps[i] * run.Length[i] / length;
                if (fades) faded += steps[i] * run.Length[i] / length * run.Falloff[i];
            }
            fit.Always = Mathf.Lerp(fit.Always, all - faded, most);
            fit.Fading = Mathf.Lerp(fit.Fading, faded, most);
        }

        /// <summary>The same force for all runs: their average by length.</summary>
        private static void ShareForce(List<ForceRun> runs, List<Fitted> fits, FitResult result, ref bool mixed)
        {
            if (runs.Count == 0) return;
            float length = 0f, always = 0f, fading = 0f;
            for (int r = 0; r < runs.Count; r++)
            {
                float own = runs[r].Length.Sum();
                length += own;
                always += fits[r].Always * own;
                fading += fits[r].Fading * own;
                mixed |= Array.Exists(runs[r].Pull, w => w > 0f) && Array.Exists(runs[r].Pull, w => w < 0f);
            }
            float sign = always + fading < 0f ? -1f : 1f;
            always *= sign / length;
            fading *= sign / length;
            result.Down *= sign;
            result.AlwaysStep = always;
            result.FalloffStep = fading;

            float strongest = fits.Max(f => Mathf.Abs(f.Always) + Mathf.Abs(f.Fading));
            bool differ = fits.Max(f => f.Always) - fits.Min(f => f.Always) >= 0.25f * strongest || fits.Max(f => f.Fading) - fits.Min(f => f.Fading) >= 0.25f * strongest;
            if (strongest > 0f && differ) result.Issues.Add(new Issue(IssueLevel.Approximate, "ypcGravityRuns", "One gravity value for branches that hang differently"));

            float all = always + fading;
            for (int r = 0; r < runs.Count; r++)
                for (int i = 0; i < fits[r].Pull.Length; i++)
                {
                    fits[r].Pull[i] = all / Low(fits[r].Strength[i], runs[r].Length[i]);
                    fits[r].Falloff[i] = all > 0f ? fading / all : 0f;
                }
        }

        // Segments too short for a run do nothing. They get the values next to them, so that curves don't jump there.
        private static void AddShort(ChainSet set, FitResult result)
        {
            foreach (var chain in set.Chains)
            {
                var bones = chain.Bones;
                foreach (var bone in bones)
                    if (!bone.Anchored && !result.Segments.ContainsKey(bone) && result.Segments.TryGetValue(bones[bone.Parent], out var before)) result.Segments.Add(bone, before);
                for (int i = bones.Count - 1; i > 0; i--)
                {
                    if (bones[i].Anchored) continue;
                    var parent = bones[bones[i].Parent];
                    if (!parent.Anchored && !result.Segments.ContainsKey(parent) && result.Segments.TryGetValue(bones[i], out var after)) result.Segments.Add(parent, after);
                }
                foreach (var bone in bones)
                    if (!bone.Anchored && !result.Segments.ContainsKey(bone)) result.Segments.Add(bone, new SegmentForce { Return = bone.Return, Keep = bone.Keep });
            }
        }

        private static void AddIssues(ChainSet set, List<ForceRun> runs, FitTarget target, string targetName, bool mixed, List<Issue> issues)
        {
            if (mixed) issues.Add(new Issue(IssueLevel.Approximate, "ypcGravityMixed", "Gravity in several directions is combined into one"));
            if (runs.Exists(run => FalloffDiffers(run, target)))
                issues.Add(new Issue(IssueLevel.Approximate, "ypcFalloffBaked", "Gravity falloff works differently in {0}. The current pose is kept", targetName));

            int longest = runs.Count > 0 ? runs.Max(r => r.Length.Length) : 0;
            if (set.Accumulates == target.Accumulates || longest < 2) return;
            issues.Add(new Issue(IssueLevel.Approximate, "ypcLongChain", "Long chains swing differently in {0}", targetName));
            if (longest >= LongChain) issues.Add(new Issue(IssueLevel.Warning, "ypcVeryLong", "{0} segments in one chain. Check the swing in Play Mode", longest));
        }

        private static bool FalloffDiffers(ForceRun run, FitTarget target)
        {
            if (Array.TrueForAll(run.Falloff, f => f == 0f)) return false;
            if (run.Basis != target.Falloff) return true;
            var shares = Dominances(run, Steps(run));
            for (int i = 0; i < shares.Length; i++)
                if (shares[i] > 0f && run.Falloff[i] != 0f) return true;
            return false;
        }

        #endregion
    }
}
