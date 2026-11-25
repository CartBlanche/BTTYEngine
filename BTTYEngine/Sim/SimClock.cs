using System;
using System.Collections.Generic;

namespace BTTYEngine.Sim
{
    /// <summary>Everything a system needs to know about the tick it is stepping.</summary>
    /// <param name="Tick">Index of the base tick being executed (the first tick is 0).</param>
    /// <param name="Dt">Seconds this system advances: Divisor / SimClock.BaseHz.</param>
    /// <param name="Seed">Well mixed per-tick seed derived from the clock seed and the tick index.</param>
    public readonly record struct SimStep(long Tick, float Dt, ulong Seed);

    /// <summary>A simulation system that runs on the shared fixed-step clock.</summary>
    public interface ISimSystem
    {
        string Name { get; }

        /// <summary>The system steps on every base tick whose index is a multiple of this value (1 or more).</summary>
        int Divisor { get; }

        void Step(in SimStep step);
    }

    /// <summary>
    /// One fixed-step clock that drives every simulation system, so Chemistry, Fluids, Osmosis and the rest
    /// cannot drift apart. The base rate is 120 Hz; a system with Divisor 4 steps at 30 Hz.
    ///
    /// Determinism contract: the same sequence of ticks with the same seed and the same inputs gives the same
    /// state. How wall-clock time is chopped into ticks (the frame rate) does not matter, as long as the
    /// per-frame step cap is never hit. Use StepOne when exact replay is needed.
    /// </summary>
    public sealed class SimClock
    {
        public const int BaseHz = 120;
        public const double BaseDt = 1.0 / BaseHz;

        // Accumulated frame times add up with tiny rounding error; this keeps a tick that is "due" from being late.
        const double Epsilon = 1e-9;

        readonly List<ISimSystem> systems = new List<ISimSystem>();
        double accumulator;

        public SimClock(ulong seed = 0)
        {
            Seed = seed;
        }

        public ulong Seed { get; }

        /// <summary>Number of base ticks completed so far (also the index of the next tick to run).</summary>
        public long Tick { get; private set; }

        /// <summary>Spiral-of-death guard: at most this many base ticks run per Advance call.</summary>
        public int MaxStepsPerFrame = 4;

        /// <summary>Base ticks run by the most recent Advance call.</summary>
        public int LastFrameSteps { get; private set; }

        /// <summary>Total base ticks discarded because Advance hit MaxStepsPerFrame. Non-zero means the run is not replayable from frame times.</summary>
        public long DroppedTicks { get; private set; }

        public IReadOnlyList<ISimSystem> Systems => systems;

        /// <summary>Fraction (0..1) of the next tick already elapsed, for render interpolation.</summary>
        public float Alpha => (float)Math.Min(1.0, Math.Max(0.0, accumulator / BaseDt));

        /// <summary>Register a system. Registration order is execution order. Only allowed before the first tick.</summary>
        public void Add(ISimSystem system)
        {
            if (system == null) throw new ArgumentNullException(nameof(system));
            if (Tick > 0) throw new InvalidOperationException("Systems must be added before the clock has run.");
            if (system.Divisor < 1) throw new ArgumentOutOfRangeException(nameof(system), $"System '{system.Name}' has Divisor {system.Divisor}; it must be 1 or more.");
            for (int i = 0; i < systems.Count; i++)
                if (string.Equals(systems[i].Name, system.Name, StringComparison.Ordinal))
                    throw new ArgumentException($"A system named '{system.Name}' is already registered.", nameof(system));
            systems.Add(system);
        }

        /// <summary>Add elapsed real time and run every tick that is now due. Returns the number of base ticks run.</summary>
        public int Advance(double elapsedSeconds)
        {
            if (double.IsNaN(elapsedSeconds) || elapsedSeconds < 0) throw new ArgumentOutOfRangeException(nameof(elapsedSeconds));

            accumulator += elapsedSeconds;
            int steps = 0;
            int cap = Math.Max(1, MaxStepsPerFrame);

            while (accumulator >= BaseDt - Epsilon && steps < cap)
            {
                RunTick();
                accumulator -= BaseDt;
                if (accumulator < 0) accumulator = 0;
                steps++;
            }

            if (accumulator >= BaseDt - Epsilon)
            {
                // Still behind after hitting the cap: drop the backlog instead of spiralling.
                long dropped = (long)((accumulator + Epsilon) / BaseDt);
                DroppedTicks += dropped;
                accumulator -= dropped * BaseDt;
                if (accumulator < 0) accumulator = 0;
            }

            LastFrameSteps = steps;
            return steps;
        }

        /// <summary>Run exactly one base tick, ignoring real time and the step cap. Used by tests and the headless runner.</summary>
        public void StepOne()
        {
            RunTick();
        }

        void RunTick()
        {
            long tick = Tick;
            ulong seed = SimRng.SplitMix64(Seed ^ SimRng.SplitMix64((ulong)tick));
            for (int i = 0; i < systems.Count; i++)
            {
                ISimSystem s = systems[i];
                if (tick % s.Divisor != 0) continue;
                s.Step(new SimStep(tick, (float)(s.Divisor * BaseDt), seed));
            }
            Tick = tick + 1;
        }
    }
}
