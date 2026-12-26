using System;

namespace FeatherLab
{
    /// <summary>
    /// Which of several ways to do the same thing keeps the server's main thread busy the least, measured on the running
    /// server. Each way is in effect for a short block of frames, all of them in turns, so whatever else goes on in the round
    /// hits them alike. The whole frame counts, because what something costs does not always show where it is done: switching an
    /// animator off and on takes 5 microseconds where FeatherLab does it, and 50 more somewhere else in the frame.
    /// </summary>
    internal sealed class FrameTrial
    {
        /// <summary>
        /// Frames at the start of a block that do not count (the change itself, and what it leaves behind), and those that do.
        /// Physics runs 50 times a second: at 60 TPS, 24 frames have the same number of its steps wherever they start.
        /// </summary>
        internal const int Drop = 4, Count = 24;

        /// <summary>Rounds (a block of each way) before anything is decided, and after how many it is in any case.</summary>
        internal const int Fewest = 12, Most = 40;

        /// <summary>A difference this many times as large as its standard error is not chance.</summary>
        internal const double Sure = 3.5;

        private readonly int _ways, _most;
        private readonly double _even;
        private readonly double[] _block = new double[Count], _round, _sum, _squares;
        private int _at, _frame;
        private double _first;

        /// <param name="most">The trial ends after this many rounds in any case.</param>
        /// <param name="even">It also ends once it is certain that the other way (with two of them) does not take longer by more than this part of a frame; NaN: that is of no interest.</param>
        public FrameTrial(int ways, int most = Most, double even = double.NaN)
        {
            _ways = ways;
            _most = most;
            _even = even;
            _round = new double[ways];
            _sum = new double[ways];
            _squares = new double[ways];
        }

        /// <summary>The way that is to be in effect now. Way 0 is the one the others are compared with.</summary>
        public int Way { get; private set; }

        /// <summary>Finished rounds.</summary>
        public int Rounds { get; private set; }

        public bool Done { get; private set; }

        /// <summary>How long the main thread is busy per frame with way 0 (ms).</summary>
        public double First
        {
            get { return Rounds == 0 ? double.NaN : _first / Rounds; }
        }

        /// <summary>By how much a way shortens the frame compared with way 0 (ms), and the standard error of that.</summary>
        public double Saved(int way)
        {
            return Rounds == 0 ? double.NaN : _sum[way] / Rounds;
        }

        public double Error(int way)
        {
            if (Rounds < 2) return double.NaN;
            double mean = _sum[way] / Rounds;
            return Math.Sqrt(Math.Max(0, _squares[way] - Rounds * mean * mean) / (Rounds - 1) / Rounds);
        }

        /// <summary>The way, other than way 0, that saves the most.</summary>
        public int Best
        {
            get
            {
                int best = 1;
                for (int i = 2; i < _ways; i++)
                    if (_sum[i] > _sum[best]) best = i;
                return best;
            }
        }

        /// <summary>Once per frame, before <see cref="Way"/> is used: how long the last frame kept the main thread busy (ms).</summary>
        public void Frame(double ms)
        {
            if (Done || ++_frame <= Drop) return;
            _block[_frame - Drop - 1] = ms;
            if (_frame < Drop + Count) return;
            _frame = 0;
            _round[Way] = Middle();
            if (++_at == _ways)
            {
                _at = 0;
                EndRound();
            }
            Way = Turn(_at);
        }

        /// <summary>Something else changed (players came or went): this round starts again, the finished ones stay.</summary>
        public void Again()
        {
            _frame = _at = 0;
            Way = Turn(0);
        }

        // Every other round backwards, and every second round another one begins: a drift during the round cancels out.
        private int Turn(int at)
        {
            if ((Rounds & 1) == 1) at = _ways - 1 - at;
            return (at + Rounds / 2) % _ways;
        }

        /// <summary>The average without the three shortest and the three longest frames: one garbage collection must not decide it.</summary>
        private double Middle()
        {
            Array.Sort(_block);
            double sum = 0;
            for (int i = 3; i < Count - 3; i++) sum += _block[i];
            return sum / (Count - 6);
        }

        private void EndRound()
        {
            Rounds++;
            _first += _round[0];
            for (int i = 1; i < _ways; i++)
            {
                double saved = _round[0] - _round[i];
                _sum[i] += saved;
                _squares[i] += saved * saved;
            }
            if (Rounds < Fewest) return;
            bool allWorse = true;
            for (int i = 1; i < _ways; i++)
                if (Saved(i) + Sure * Error(i) >= 0) allWorse = false;
            Done = allWorse || Rounds >= _most || Saved(Best) > Sure * Error(Best) || _ways == 2 && NoWorse(_even);
        }

        /// <summary>With two ways: the other one certainly does not keep the main thread busy for longer than this part of a frame.</summary>
        public bool NoWorse(double even)
        {
            return Rounds >= Fewest && Saved(1) - Fairly * Error(1) > -even * First;
        }

        /// <summary>What a difference is at least, in standard errors, to be believed when little depends on it.</summary>
        private const double Fairly = 2;
    }
}
