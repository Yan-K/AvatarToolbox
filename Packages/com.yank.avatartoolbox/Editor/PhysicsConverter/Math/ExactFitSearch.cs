using System;

namespace YanK.PhysicsConverter
{
    /// <summary>
    /// Looks for the numbers with the smallest error, without knowing anything about where it comes from: tries some around the
    /// best guess, moves the guess to where the better ones were, and spreads the next ones the way those were spread (an
    /// evolution strategy with an adapted covariance). It starts at 0 for all numbers. The same task always has the same result.
    /// </summary>
    internal sealed class ExactFitSearch
    {
        /// <summary>At the most.</summary>
        public const int Rounds = 30;
        /// <summary>Tries per round. They don't depend on each other.</summary>
        public const int Tries = 28;
        private const int kParents = Tries / 4;
        // How much of the spread comes from the last round, and how much narrower every round is.
        private const double kLearned = 0.4, kNarrower = 0.97;
        // It is done when so many rounds together made less than this share of a difference.
        private const int kIdleRounds = 6;
        private const double kIdle = 0.005;

        private readonly int _count;
        private readonly double[] _least, _most, _guess, _moved, _normal, _best;
        private readonly double[,] _spread, _root;
        private readonly double[] _errors = new double[Tries], _weights = new double[kParents];
        private readonly int[] _order = new int[Tries];
        private double _width = 1.0, _lastError = double.MaxValue;
        private int _idle;
        private ulong _random = 0x9E3779B97F4A7C15;

        /// <summary>The numbers of every try of this round.</summary>
        public readonly double[][] Numbers = new double[Tries][];
        public double[] Best => _best;
        public double BestError { get; private set; } = double.MaxValue;
        /// <summary>More rounds would hardly make it better.</summary>
        public bool IsDone => _idle >= kIdleRounds;

        /// <param name="step">How far from 0 to look at first; 0 = leave this number at 0.</param>
        public ExactFitSearch(double[] step, double[] least, double[] most)
        {
            _count = step.Length;
            _least = least;
            _most = most;
            _guess = new double[_count];
            _moved = new double[_count];
            _normal = new double[_count];
            _best = new double[_count];
            _spread = new double[_count, _count];
            _root = new double[_count, _count];
            for (int i = 0; i < _count; i++) _spread[i, i] = step[i] * step[i];
            for (int i = 0; i < Tries; i++) Numbers[i] = new double[_count];

            double all = 0.0;
            for (int i = 0; i < kParents; i++) all += _weights[i] = Math.Log((kParents + 1.0) / (i + 1.0));
            for (int i = 0; i < kParents; i++) _weights[i] /= all;
        }

        /// <summary>Fills in <see cref="Numbers"/>. The first try is the best one so far.</summary>
        public void Guess()
        {
            FindRoot();
            Array.Copy(_best, Numbers[0], _count);
            for (int t = 1; t < Tries; t++)
            {
                for (int i = 0; i < _count; i++) _normal[i] = NextNormal();
                for (int i = 0; i < _count; i++)
                {
                    double off = 0.0;
                    for (int j = 0; j <= i; j++) off += _root[i, j] * _normal[j];
                    Numbers[t][i] = Math.Min(Math.Max(_guess[i] + _width * off, _least[i]), _most[i]);
                }
            }
        }

        public void SetError(int attempt, double error) => _errors[attempt] = double.IsNaN(error) ? double.MaxValue : error;

        /// <summary>Takes in the errors of all tries.</summary>
        public void Learn()
        {
            for (int i = 0; i < Tries; i++) _order[i] = i;
            Array.Sort(_errors, _order);
            if (_errors[0] < BestError)
            {
                BestError = _errors[0];
                Array.Copy(Numbers[_order[0]], _best, _count);
            }
            _idle++;
            if (BestError < _lastError * (1.0 - kIdle)) (_lastError, _idle) = (BestError, 0);

            for (int i = 0; i < _count; i++)
            {
                _moved[i] = 0.0;
                for (int p = 0; p < kParents; p++) _moved[i] += _weights[p] * Numbers[_order[p]][i];
            }
            for (int i = 0; i < _count; i++)
                for (int j = 0; j < _count; j++)
                {
                    double seen = 0.0;
                    for (int p = 0; p < kParents; p++) seen += _weights[p] * (Numbers[_order[p]][i] - _guess[i]) * (Numbers[_order[p]][j] - _guess[j]);
                    _spread[i, j] = (1.0 - kLearned) * _spread[i, j] + kLearned * seen / (_width * _width);
                }
            Array.Copy(_moved, _guess, _count);
            _width *= kNarrower;
        }

        /// <summary>The lower triangle that gives the spread when multiplied with itself (Cholesky).</summary>
        private void FindRoot()
        {
            for (int i = 0; i < _count; i++)
                for (int j = 0; j <= i; j++)
                {
                    double left = _spread[i, j];
                    for (int k = 0; k < j; k++) left -= _root[i, k] * _root[j, k];
                    if (i == j) _root[i, j] = Math.Sqrt(Math.Max(left, 0.0));
                    else _root[i, j] = _root[j, j] > 1e-9 ? left / _root[j, j] : 0.0;
                }
        }

        private double NextNormal() => Math.Sqrt(-2.0 * Math.Log(1.0 - NextShare())) * Math.Cos(2.0 * Math.PI * NextShare());

        // System.Random is not the same in every runtime. This is SplitMix64, 0 to below 1.
        private double NextShare()
        {
            ulong mixed = _random += 0x9E3779B97F4A7C15;
            mixed = (mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9;
            mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EB;
            return ((mixed ^ (mixed >> 31)) >> 11) * (1.0 / (1UL << 53));
        }
    }
}
