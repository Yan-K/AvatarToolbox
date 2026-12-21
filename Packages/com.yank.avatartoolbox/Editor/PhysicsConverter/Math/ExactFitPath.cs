using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace YanK.PhysicsConverter
{
    /// <summary>What was found for one path. Knows no objects, so that it can be kept for later.</summary>
    internal sealed class PathFit
    {
        /// <summary>For every segment; all null when nothing is better than the start.</summary>
        public float[] Return, Keep, Pull, Falloff;
        /// <summary>What to multiply the one force of the target with.</summary>
        public float Scale = 1f;
        /// <summary>See <see cref="ExactFitFeel"/>.</summary>
        public double StartError;

        public bool IsBetter => Return != null;
    }

    /// <summary>
    /// Finds the numbers of the target for one path of a chain by simulating both. What is looked for are changes of the numbers
    /// from <see cref="ChainFit"/>, so that the differences between the bones of the source stay: how strongly the first and the
    /// last segment go back, how much speed they keep, and how strong gravity is.
    /// </summary>
    internal sealed class ExactFitPath
    {
        // Less than this is as good as the same (see ExactFitFeel), and a change has to be better by this share and by this much.
        private const double kGoodEnough = 1e-3, kWorthIt = 0.03;
        // ρ of Return 0.0001, 0.95 and 0.98. Where gravity has to act some of the way back must be left for it.
        private const double kLeastStrength = 1e-4, kMostUnderGravity = 19.0, kMostStrength = 49.0;
        // So that a force can still be written as w where nothing pulls back, and where everything does.
        private const double kLeastForWeight = 1e-9, kMostForWeight = 1e6;
        // ImitatedPhysics never keeps more of the speed.
        private const float kMostKeptByImitated = 0.96f;
        // The simulation knows no limits. Where a segment has none, it may swing on by itself up to this damping ratio, unless the
        // formula already lets it swing more. Where it has one, a segment that goes back more weakly, keeps more speed or swings
        // on longer than the formula's hangs against it: measured, a ribbon with 45° then took three times as long to settle.
        private const double kLeastDampingRatio = 0.7;
        // The simulation cannot take the turning out of what the root is fixed to, as immobile does in PhysBone. Above this share a
        // target that gets the source's following in another way would be fitted to a source that turns too much.
        private const float kMostTurnFollow = 0.01f;
        // Dynamic Bone has one gravity for all segments, and the search changes it with the strengths. Where the source's gravity has
        // falloff, the formula has the chain rest as the component does, but the simulated source rests elsewhere, and the swing
        // pulls towards it: a long hair hung 4° higher upright and 10° lying than with the formula. So there the formula's rest is
        // kept, upright and turned across gravity, within this many degrees, and each squared degree more costs this much.
        // Not where a segment has a limit: the source rests against it, which neither of the two knows. Nor without the long chain
        // correction, which the formula needs to rest there (a long hair: 19° off, against 5° when left free).
        private const double kRestFree = 0.5, kRestWeight = 1.0;
        // Below this cosine between the chain and down, upright already shows how it hangs across gravity (60°).
        private const float kAcross = 0.5f;
        // Turning the root across gravity in 0.5 s and waiting 3 s, as lying down does. It has to start in the pose of the editor,
        // where falloff takes off its share.
        private const int kTurnAcross = 30, kAcrossSteps = 210;
        // A round waits for its slowest try. With more of them on a busy computer there is always one that doesn't get its turn.
        private static readonly ParallelOptions s_threads = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount / 2, 6)) };

        private readonly ForceRun _source;
        private readonly FitTarget _target;
        private readonly bool _fromImitated, _toImitated, _falls;
        /// <summary>The simulation would miss what matters most for this path, so the formula's numbers stay.</summary>
        private readonly bool _blind;
        private readonly bool[] _limited;
        /// <summary>The numbers to start from.</summary>
        private readonly float[] _strength, _keep, _pull, _falloff;
        /// <summary>The least damping ratio and the most speed kept in a step, for every segment.</summary>
        private readonly double[] _leastRatio, _mostSpeed;
        private readonly float _force, _side, _mostKept;
        private readonly Vector3 _down;
        /// <summary>The following of the root's movement that only moves the joints (m_Inert); null = none.</summary>
        private readonly float[] _sourceCarried, _carried;
        private ExactFitFeel _wanted;
        /// <summary>Where it rests is kept; see <see cref="kRestFree"/>.</summary>
        private readonly bool _holdsRest;
        /// <summary>The formula at rest: upright, and turned across gravity (null where upright is enough).</summary>
        private ChainTrack _restUpright, _restAcross;
        /// <summary>The turn that lays the chain across gravity; null where it already lies so.</summary>
        private ChainMotion _across;

        public ExactFitPath(ForceRun source, bool imitated, FitTarget target, FitResult start)
        {
            _source = source;
            _target = target;
            _fromImitated = imitated;
            // No other target looks at the bone itself.
            _toImitated = target.Falloff == FalloffBasis.Bone;
            _mostKept = _toImitated ? kMostKeptByImitated : 1f;
            _down = start.Down;
            _force = start.AlwaysStep + start.FalloffStep;

            int count = source.Length.Length;
            _strength = new float[count];
            _keep = new float[count];
            _pull = new float[count];
            _falloff = new float[count];
            _leastRatio = new double[count];
            _mostSpeed = new double[count];
            _limited = new bool[count];
            // With one segment bending can't add up, and only that is what the formulas miss.
            _blind = count < 2;
            var inert = new float[count];
            float all = 0f;
            for (int i = 0; i < count; i++)
            {
                var segment = start.Segments[source.Bones[i]];
                _strength[i] = segment.Return < 1f ? segment.Return / (1f - segment.Return) : float.PositiveInfinity;
                _keep[i] = segment.Keep;
                _pull[i] = segment.Pull;
                // Without gravity it says nothing, but this segment may get some.
                _falloff[i] = segment.Pull == 0f && i > 0 ? _falloff[i - 1] : segment.Falloff;
                inert[i] = segment.Inert;
                all += segment.Pull;

                double speed = (1.0 - segment.Return) * Mathf.Min(segment.Keep, _mostKept), ratio = AnswerFit.DampingRatio(segment.Return, 1.0 - Mathf.Min(segment.Keep, _mostKept));
                bool limited = source.Bones[i]?.Limit != null;
                _limited[i] = limited;
                _leastRatio[i] = limited ? ratio : Math.Min(ratio, kLeastDampingRatio);
                _mostSpeed[i] = limited ? speed : 1.0;
            }
            _side = all < 0f ? -1f : 1f;
            _falls = target.OneForce ? _force != 0f : Array.Exists(_pull, w => w != 0f);
            _holdsRest = start.Compensated && target.OneForce && _falls && source.Falloff != null && Array.Exists(source.Falloff, f => f > 0f) && !Array.Exists(_limited, l => l);

            // Only Dynamic Bone has m_Inert, and the formula finds it. Other targets get the source's following from the adapter,
            // after this, so it is left out on both sides.
            if (target.OneForce && target.Inert)
            {
                _sourceCarried = source.MoveFollow;
                _blind |= source.TurnFollow != null && Array.Exists(source.TurnFollow, f => f > kMostTurnFollow);
                // Without the long chain correction the formula leaves it to the adapter, which takes all following of the movement.
                _carried = Array.Exists(inert, f => f != 0f) ? inert : Followed(source);
            }
        }

        /// <summary>As the adapter writes m_Inert without a fitted one.</summary>
        private static float[] Followed(ForceRun source)
        {
            int count = source.Length.Length;
            var carried = new float[count];
            for (int i = 0; i < count; i++)
            {
                float hold = source.Hold != null ? Mathf.Clamp01(source.Hold[i] / Mathf.Max(1f - source.Keep[i], 1e-4f)) : 0f;
                float move = source.MoveFollow != null ? Mathf.Clamp01(source.MoveFollow[i]) : 0f;
                carried[i] = 1f - (1f - hold) * (1f - move);
            }
            return carried;
        }

        #region The same task again

        // Changes when what is measured changes, so that nothing found before is taken.
        private const float kVersion = 3f;

        /// <summary>All that the result depends on.</summary>
        public float[] Key()
        {
            var key = new List<float> { kVersion, _fromImitated ? 1f : 0f, _target.Accumulates ? 1f : 0f, _target.OneForce ? 1f : 0f, _target.Inert ? 1f : 0f, (int)_target.Falloff, (int)_source.Step, (int)_source.Basis, _force, _holdsRest ? 1f : 0f };
            void Add(Vector3 v) { key.Add(v.x); key.Add(v.y); key.Add(v.z); }
            Add(_source.Down);
            Add(_down);
            foreach (var rest in _source.Rest) Add(rest);
            var limits = new float[_strength.Length];
            for (int i = 0; i < limits.Length; i++) limits[i] = _source.Bones?[i]?.Limit != null ? 1f : 0f;
            foreach (var numbers in new[] { _source.Length, _source.Return, _source.Keep, _source.Pull, _source.Acceleration, _source.Falloff, _source.Hold, _source.TurnFollow, _source.MoveFollow, _strength, _keep, _pull, _falloff, _carried, limits })
            {
                key.Add(numbers != null ? numbers.Length : -1f);
                if (numbers != null) key.AddRange(numbers);
            }
            return key.ToArray();
        }

        public sealed class SameKey : IEqualityComparer<float[]>
        {
            public bool Equals(float[] a, float[] b)
            {
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++)
                    if (!a[i].Equals(b[i])) return false;
                return true;
            }

            public int GetHashCode(float[] key)
            {
                int hash = key.Length;
                foreach (float number in key) hash = unchecked(hash * 31 + number.GetHashCode());
                return hash;
            }
        }

        #endregion

        /// <summary>The target's side of one try, with arrays of its own so that tries can run at the same time.</summary>
        private sealed class Attempt
        {
            public ForceRun Run;
            public ChainSim Sim;
            public Double3[] Ends;
        }

        private Attempt NewAttempt()
        {
            int count = _source.Length.Length;
            return new Attempt
            {
                Run = new ForceRun
                {
                    Length = _source.Length,
                    Rest = _source.Rest,
                    Return = new float[count],
                    Keep = new float[count],
                    Pull = new float[count],
                    Acceleration = new float[count],
                    Falloff = _falloff,
                    Basis = _target.Falloff,
                    Down = _down,
                    Accumulates = _target.Accumulates,
                    // PhysBone and ImitatedPhysics are written as version 1.1.
                    Step = _target.Accumulates && _target.Falloff != FalloffBasis.None ? SourceStep.FixedLength : SourceStep.Force,
                },
                Sim = new ChainSim(count),
                Ends = ExactFitFeel.NewEnds(),
            };
        }

        /// <summary>The movement to come close to.</summary>
        private ExactFitFeel Wanted()
        {
            if (_wanted != null) return _wanted;
            var sim = new ChainSim(_source.Length.Length);
            sim.Load(_source, _fromImitated, _sourceCarried);
            var track = sim.Record(ExactFitFeel.Motion);
            if (_holdsRest)
            {
                _across = AcrossOf(track.Tips[0]);
                var start = NewAttempt();
                Set(start.Run, new double[6]);
                start.Sim.Load(start.Run, _toImitated, _carried);
                _restUpright = start.Sim.Record(ExactFitFeel.Motion);
                if (_across != null) _restAcross = start.Sim.Record(_across);
            }
            return _wanted = new ExactFitFeel(track);
        }

        /// <summary>The root turning so that a chain pointing <paramref name="tip"/> lies across gravity. Null where it does already.</summary>
        private ChainMotion AcrossOf(Double3 tip)
        {
            var along = (Vector3)tip;
            var down = _source.Down.normalized;
            if (Mathf.Abs(Vector3.Dot(along, down)) <= kAcross) return null;
            var level = Vector3.ProjectOnPlane(along, down);
            if (level.sqrMagnitude < 1e-8f) level = Vector3.ProjectOnPlane(Mathf.Abs(down.x) < 0.9f ? Vector3.right : Vector3.forward, down);
            var turn = Quaternion.FromToRotation(along, level.normalized);
            var places = new Vector3[kAcrossSteps];
            var turns = new Quaternion[kAcrossSteps];
            for (int i = 0; i < kAcrossSteps; i++)
            {
                float share = Mathf.Clamp01(i / (float)kTurnAcross);
                turns[i] = Quaternion.Slerp(Quaternion.identity, turn, share * share * (3f - 2f * share));
            }
            return new ChainMotion(places, turns);
        }

        /// <summary>In degrees, the root of the mean square of how far the ends and, half as much, the segments are from the formula's at rest.</summary>
        private double RestOf(ChainTrack upright, ChainSim sim)
        {
            double sum = Apart(upright, _restUpright, 0);
            int poses = 1;
            if (_across != null)
            {
                sum += Apart(sim.Record(_across), _restAcross, kAcrossSteps - 1);
                poses++;
            }
            return Math.Sqrt(sum / poses) * (180.0 / Math.PI);
        }

        private static double Apart(ChainTrack a, ChainTrack b, int step)
        {
            int at = step * a.Segments;
            double segments = 0.0;
            for (int i = 0; i < a.Segments; i++) segments += SquaredAngle(a.Directions[at + i], b.Directions[at + i]);
            return SquaredAngle(a.Tips[step], b.Tips[step]) + 0.5 * segments / a.Segments;
        }

        private static double SquaredAngle(Double3 a, Double3 b)
        {
            double angle = Math.Acos(Math.Min(Math.Max(Double3.Dot(a, b), -1.0), 1.0));
            return angle * angle;
        }

        /// <summary>What resting elsewhere than the formula costs. Needs <see cref="Wanted"/>.</summary>
        private double RestCost(ChainTrack track, ChainSim sim)
        {
            if (!_holdsRest) return 0.0;
            double more = Math.Max(RestOf(track, sim) - kRestFree, 0.0);
            return kRestWeight * more * more;
        }

        /// <param name="progress">Gets 0–1, and gives back true to stop with an <see cref="OperationCanceledException"/>.</param>
        public PathFit Find(Func<float, bool> progress)
        {
            if (progress(0f)) throw new OperationCanceledException();
            var fit = new PathFit();
            var wanted = Wanted();

            // The strength of the first segment and of the last one, the speed they keep, gravity as a whole and on every segment.
            bool several = _strength.Length > 1, everywhere = _falls && !_target.OneForce;
            var search = new ExactFitSearch(
                new[] { 0.3, several ? 0.4 : 0.0, 0.12, several ? 0.12 : 0.0, _falls ? 0.3 : 0.0, everywhere ? 0.1 : 0.0 },
                new[] { -4.0, -4.0, -1.0, -1.0, -4.0, 0.0 },
                new[] { 4.0, 4.0, 1.0, 1.0, 2.0, 2.0 });
            var attempts = new Attempt[ExactFitSearch.Tries];
            attempts[0] = NewAttempt();
            fit.StartError = Measure(attempts[0], search.Best, wanted);
            if (fit.StartError < kGoodEnough || _blind) return fit;
            for (int i = 1; i < attempts.Length; i++) attempts[i] = NewAttempt();

            Action<int> measure = i => search.SetError(i, Measure(attempts[i], search.Numbers[i], wanted));
            for (int round = 0; round < ExactFitSearch.Rounds && !search.IsDone; round++)
            {
                if (round > 0 && progress((float)round / ExactFitSearch.Rounds)) throw new OperationCanceledException();
                search.Guess();
                Parallel.For(0, ExactFitSearch.Tries, s_threads, measure);
                search.Learn();
            }
            // Not either when one of them is not a number.
            if (!(search.BestError < fit.StartError - Math.Max(kGoodEnough, kWorthIt * fit.StartError))) return fit;

            var found = attempts[0].Run;
            Set(found, search.Best);
            (fit.Return, fit.Keep, fit.Pull, fit.Falloff) = (found.Return, found.Keep, found.Pull, _falloff);
            if (_target.OneForce) fit.Scale = (float)Math.Exp(search.Best[4]);
            return fit;
        }

        /// <summary>The error of these numbers, as in <see cref="PathFit.StartError"/>.</summary>
        public double ErrorOf(FitResult result)
        {
            var attempt = NewAttempt();
            var falloff = new float[_falloff.Length];
            for (int i = 0; i < falloff.Length; i++)
            {
                var segment = result.Segments[_source.Bones[i]];
                attempt.Run.Return[i] = segment.Return;
                attempt.Run.Keep[i] = Mathf.Min(segment.Keep, _mostKept);
                attempt.Run.Pull[i] = segment.Pull;
                attempt.Run.Acceleration[i] = segment.Acceleration;
                falloff[i] = segment.Falloff;
            }
            attempt.Run.Falloff = falloff;
            attempt.Sim.Load(attempt.Run, _toImitated, _carried);
            var track = attempt.Sim.Record(ExactFitFeel.Motion);
            return Wanted().ErrorOf(track, attempt.Ends) + RestCost(track, attempt.Sim);
        }

        private double Measure(Attempt attempt, double[] changes, ExactFitFeel wanted)
        {
            Set(attempt.Run, changes);
            attempt.Sim.Load(attempt.Run, _toImitated, _carried);
            var track = attempt.Sim.Record(ExactFitFeel.Motion);
            return wanted.ErrorOf(track, attempt.Ends) + RestCost(track, attempt.Sim);
        }

        private void Set(ForceRun run, double[] changes)
        {
            double mostStrength = _falls ? kMostUnderGravity : kMostStrength, gravity = Math.Exp(changes[4]);
            for (int i = 0; i < _strength.Length; i++)
            {
                double start = _strength[i], along = _strength.Length > 1 ? i / (_strength.Length - 1.0) : 0.0, strength = start;
                if (!double.IsInfinity(start))
                    strength = Math.Min(Math.Max(start * Math.Exp(changes[0] + changes[1] * along), _limited[i] ? start : Math.Min(start, kLeastStrength)), Math.Max(start, mostStrength));
                double ret = double.IsInfinity(start) ? 1.0 : strength / (1.0 + strength);
                run.Return[i] = (float)ret;
                run.Keep[i] = (float)Steadied(i, ret, Math.Min(Math.Max(_keep[i] + changes[2] + changes[3] * along, 0.0), _mostKept));

                double weight = Math.Max(Math.Min(strength, kMostForWeight), kLeastForWeight) * _source.Length[i];
                double pull = _target.OneForce ? _force * gravity / weight : _pull[i] * gravity + _side * changes[5];
                run.Pull[i] = (float)pull;
                run.Acceleration[i] = (float)(3600.0 * pull * weight);
            }
        }

        /// <summary>The most of <paramref name="keep"/> with which segment <paramref name="i"/> still has its least damping ratio and keeps no more speed than it may.</summary>
        private double Steadied(int i, double ret, double keep)
        {
            // The start itself is steady, although its numbers went through floats.
            bool Steady(double k) => (1.0 - ret) * k <= _mostSpeed[i] * (1.0 + 1e-5) + 1e-9 && AnswerFit.DampingRatio(ret, 1.0 - k) >= _leastRatio[i] - 1e-5;
            if (Steady(keep)) return keep;
            // Without speed it never swings past rest.
            double low = 0.0, high = keep;
            for (int round = 0; round < 30; round++)
            {
                double middle = 0.5 * (low + high);
                if (Steady(middle)) low = middle;
                else high = middle;
            }
            return low;
        }
    }
}
