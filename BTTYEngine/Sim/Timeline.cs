using System;

namespace BTTYEngine.Sim
{
    /// <summary>
    /// A scripted scene's cues, at step numbers of the fixed clock, so the scene plays the same however fast frames are drawn. Build it once, then call
    /// <see cref="Advance"/> once a step; cues for that step run in the order they were added. Running it allocates nothing.
    /// </summary>
    public sealed class Timeline
    {
        int[] _at = new int[16];
        Action[] _cues = new Action[16];
        int _count, _next;

        /// <summary>The step the next <see cref="Advance"/> will run.</summary>
        public int Step { get; private set; }
        /// <summary>Steps the scene lasts: at least past its last cue.</summary>
        public int Length { get; set; }
        public bool Finished => Step >= Length;

        public Timeline At(int step, Action cue)
        {
            if (step < 0) throw new ArgumentOutOfRangeException(nameof(step));
            if (_count == _at.Length) { Array.Resize(ref _at, _count * 2); Array.Resize(ref _cues, _count * 2); }
            int i = _count++;
            for (; i > 0 && _at[i - 1] > step; i--) { _at[i] = _at[i - 1]; _cues[i] = _cues[i - 1]; }
            _at[i] = step; _cues[i] = cue ?? throw new ArgumentNullException(nameof(cue));
            Length = Math.Max(Length, step + 1);
            return this;
        }

        public void Advance()
        {
            while (_next < _count && _at[_next] <= Step) _cues[_next++]();
            Step++;
        }

        public void Restart() { _next = 0; Step = 0; }
    }
}
