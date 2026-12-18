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
        /// <summary>In degrees, see <see cref="ChainSim.Compare"/>.</summary>
        public double StartError;

        public bool IsBetter => Return != null;
    }

    /// <summary>
    /// Finds the numbers of the target for one path of a chain by simulating both. What is looked for are changes of the numbers
    /// from <see cref="ChainFit"/>, so that the differences between the bones of the source stay: how strongly the first and the
    /// last segment go back, how much speed is kept, and how strong gravity is.
    /// </summary>
    internal sealed class ExactFitPath
    {
        // Nobody sees less than this, in degrees.
        private const double kGoodEnough = 0.05;
        // ρ of Return 0.0001, 0.95 and 0.98. Where gravity has to act some of the way back must be left for it.
        private const double kLeastStrength = 1e-4, kMostUnderGravity = 19.0, kMostStrength = 49.0;
        // So that a force can still be written as w where nothing pulls back, and where everything does.
        private const double kLeastForWeight = 1e-9, kMostForWeight = 1e6;
        // ImitatedPhysics never keeps more of the speed.
        private const float kMostKeptByImitated = 0.96f;
        // A round waits for its slowest try. With more of them on a busy computer there is always one that doesn't get its turn.
        private static readonly ParallelOptions s_threads = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount / 2, 6)) };

        private readonly ForceRun _source;
        private readonly FitTarget _target;
        private readonly bool _fromImitated, _toImitated, _falls;
        /// <summary>The numbers to start from.</summary>
        private readonly float[] _strength, _keep, _pull, _falloff;
        private readonly float _force, _side, _mostKept;
        private readonly Vector3 _down;
        private readonly float[] _carried;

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
            float all = 0f;
            for (int i = 0; i < count; i++)
            {
                var segment = start.Segments[source.Bones[i]];
                _strength[i] = segment.Return < 1f ? segment.Return / (1f - segment.Return) : float.PositiveInfinity;
                _keep[i] = segment.Keep;
                _pull[i] = segment.Pull;
                // Without gravity it says nothing, but this segment may get some.
                _falloff[i] = segment.Pull == 0f && i > 0 ? _falloff[i - 1] : segment.Falloff;
                all += segment.Pull;
            }
            _side = all < 0f ? -1f : 1f;
            _falls = target.OneForce ? _force != 0f : Array.Exists(_pull, w => w != 0f);
            if (target.OneForce && source.Hold != null)
            {
                // As it will be written to m_Inert.
                _carried = new float[count];
                for (int i = 0; i < count; i++) _carried[i] = Mathf.Clamp01(source.Hold[i] / Mathf.Max(1f - source.Keep[i], 1e-4f));
            }
        }

        #region The same task again

        /// <summary>All that the result depends on.</summary>
        public float[] Key()
        {
            var key = new List<float> { _fromImitated ? 1f : 0f, _target.Accumulates ? 1f : 0f, _target.OneForce ? 1f : 0f, (int)_target.Falloff, (int)_source.Step, (int)_source.Basis, _force };
            void Add(Vector3 v) { key.Add(v.x); key.Add(v.y); key.Add(v.z); }
            Add(_source.Down);
            Add(_down);
            foreach (var rest in _source.Rest) Add(rest);
            foreach (var numbers in new[] { _source.Length, _source.Return, _source.Keep, _source.Pull, _source.Acceleration, _source.Falloff, _source.Hold, _strength, _keep, _pull, _falloff })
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
            };
        }

        /// <summary>The movement to come close to.</summary>
        private ChainTrack Wanted()
        {
            var sim = new ChainSim(_source.Length.Length);
            sim.Load(_source, _fromImitated);
            return sim.Record(ChainMotion.Training);
        }

        /// <param name="progress">Gets 0–1, and gives back true to stop with an <see cref="OperationCanceledException"/>.</param>
        public PathFit Find(Func<float, bool> progress)
        {
            if (progress(0f)) throw new OperationCanceledException();
            var wanted = Wanted();
            var attempts = new Attempt[ExactFitSearch.Tries];
            for (int i = 0; i < attempts.Length; i++) attempts[i] = NewAttempt();

            // The strength of the first segment and of the last one, speed, gravity as a whole and on every segment.
            bool several = _strength.Length > 1, everywhere = _falls && !_target.OneForce;
            var search = new ExactFitSearch(
                new[] { 0.3, several ? 0.4 : 0.0, 0.12, _falls ? 0.3 : 0.0, everywhere ? 0.1 : 0.0 },
                new[] { -4.0, -4.0, -1.0, -4.0, 0.0 },
                new[] { 4.0, 4.0, 1.0, 2.0, 2.0 });
            var fit = new PathFit { StartError = Measure(attempts[0], search.Best, wanted) };
            if (fit.StartError < kGoodEnough) return fit;

            Action<int> measure = i => search.SetError(i, Measure(attempts[i], search.Numbers[i], wanted));
            for (int round = 0; round < ExactFitSearch.Rounds && !search.IsDone; round++)
            {
                if (round > 0 && progress((float)round / ExactFitSearch.Rounds)) throw new OperationCanceledException();
                search.Guess();
                Parallel.For(0, ExactFitSearch.Tries, s_threads, measure);
                search.Learn();
            }
            // Not either when one of them is not a number.
            if (!(search.BestError < fit.StartError)) return fit;

            var found = attempts[0].Run;
            Set(found, search.Best);
            (fit.Return, fit.Keep, fit.Pull, fit.Falloff) = (found.Return, found.Keep, found.Pull, _falloff);
            if (_target.OneForce) fit.Scale = (float)Math.Exp(search.Best[3]);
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
            return attempt.Sim.Compare(ChainMotion.Training, Wanted());
        }

        private double Measure(Attempt attempt, double[] changes, ChainTrack wanted)
        {
            Set(attempt.Run, changes);
            attempt.Sim.Load(attempt.Run, _toImitated, _carried);
            return attempt.Sim.Compare(ChainMotion.Training, wanted);
        }

        private void Set(ForceRun run, double[] changes)
        {
            double mostStrength = _falls ? kMostUnderGravity : kMostStrength, gravity = Math.Exp(changes[3]);
            for (int i = 0; i < _strength.Length; i++)
            {
                double start = _strength[i], along = _strength.Length > 1 ? i / (_strength.Length - 1.0) : 0.0, strength = start;
                if (!double.IsInfinity(start))
                    strength = Math.Min(Math.Max(start * Math.Exp(changes[0] + changes[1] * along), Math.Min(start, kLeastStrength)), Math.Max(start, mostStrength));
                run.Return[i] = double.IsInfinity(start) ? 1f : (float)(strength / (1.0 + strength));
                run.Keep[i] = (float)Math.Min(Math.Max(_keep[i] + changes[2], 0.0), _mostKept);

                double weight = Math.Max(Math.Min(strength, kMostForWeight), kLeastForWeight) * _source.Length[i];
                double pull = _target.OneForce ? _force * gravity / weight : _pull[i] * gravity + _side * changes[4];
                run.Pull[i] = (float)pull;
                run.Acceleration[i] = (float)(3600.0 * pull * weight);
            }
        }
    }
}
