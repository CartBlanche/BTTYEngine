using BTTYEngine.Sim;
using System;
using System.Collections.Generic;
using Xunit;

namespace BTTYEngine.Tests
{
    public class SimClockTests
    {
        // A toy system whose state depends on its own RNG stream, so any scheduling or seeding difference shows up in the hash.
        sealed class Recorder : ISimSystem
        {
            readonly List<string> log;
            SimRng rng;
            public Recorder(string name, int divisor, List<string> log = null, ulong seed = 0)
            {
                Name = name; Divisor = divisor; this.log = log;
                rng = SimRng.ForStream(seed, name);
            }
            public string Name { get; }
            public int Divisor { get; }
            public int Steps;
            public float LastDt;
            public long LastTick = -1;
            public SimHash Hash = SimHash.Create();
            public void Step(in SimStep step)
            {
                Steps++;
                LastDt = step.Dt;
                LastTick = step.Tick;
                log?.Add(Name + "@" + step.Tick);
                Hash.Add(step.Tick);
                Hash.Add(step.Seed);
                Hash.Add(rng.NextUInt());
            }
        }

        [Fact]
        public void One_second_of_real_time_is_120_base_ticks()
        {
            var clock = new SimClock { MaxStepsPerFrame = int.MaxValue };
            var s = new Recorder("a", 1);
            clock.Add(s);

            clock.Advance(1.0);

            Assert.Equal(120, clock.Tick);
            Assert.Equal(120, s.Steps);
        }

        [Fact]
        public void Divisors_set_each_systems_rate_and_dt()
        {
            var clock = new SimClock { MaxStepsPerFrame = int.MaxValue };
            var fast = new Recorder("fast", 2);
            var slow = new Recorder("slow", 8);
            clock.Add(fast);
            clock.Add(slow);

            clock.Advance(1.0);

            Assert.Equal(60, fast.Steps);
            Assert.Equal(15, slow.Steps);
            Assert.Equal(2 / 120f, fast.LastDt);
            Assert.Equal(8 / 120f, slow.LastDt);
        }

        [Fact]
        public void Systems_run_in_registration_order_within_a_tick()
        {
            var log = new List<string>();
            var clock = new SimClock();
            clock.Add(new Recorder("first", 1, log));
            clock.Add(new Recorder("second", 1, log));
            clock.Add(new Recorder("third", 2, log));

            clock.StepOne();
            clock.StepOne();

            Assert.Equal(new[] { "first@0", "second@0", "third@0", "first@1", "second@1" }, log);
        }

        [Fact]
        public void Frame_rate_jitter_does_not_change_the_simulation()
        {
            const ulong seed = 777;

            // Run A: irregular frame times between 1 ms and 30 ms (never enough to hit the step cap).
            var a = new SimClock(seed);
            var aSys = new Recorder("chem", 4, seed: seed);
            var aSys2 = new Recorder("fluid", 2, seed: seed);
            a.Add(aSys); a.Add(aSys2);
            var frames = new SimRng(5);
            double total = 0;
            while (total < 5.0)
            {
                double dt = 0.001 + frames.NextFloat() * 0.029;
                total += dt;
                a.Advance(dt);
            }
            Assert.Equal(0, a.DroppedTicks);

            // Run B: the same number of ticks, produced by a steady 60 fps frame cadence.
            var b = new SimClock(seed);
            var bSys = new Recorder("chem", 4, seed: seed);
            var bSys2 = new Recorder("fluid", 2, seed: seed);
            b.Add(bSys); b.Add(bSys2);
            while (b.Tick < a.Tick) b.Advance(1.0 / 60);
            Assert.Equal(a.Tick, b.Tick);

            Assert.Equal(aSys.Hash.Value, bSys.Hash.Value);
            Assert.Equal(aSys2.Hash.Value, bSys2.Hash.Value);
        }

        [Fact]
        public void Different_seeds_give_different_state()
        {
            var a = new SimClock(1);
            var b = new SimClock(2);
            var sa = new Recorder("x", 1, seed: 1);
            var sb = new Recorder("x", 1, seed: 2);
            a.Add(sa); b.Add(sb);
            for (int i = 0; i < 50; i++) { a.StepOne(); b.StepOne(); }

            Assert.NotEqual(sa.Hash.Value, sb.Hash.Value);
        }

        [Fact]
        public void A_long_stall_is_capped_and_the_backlog_is_dropped_and_counted()
        {
            var clock = new SimClock { MaxStepsPerFrame = 4 };
            var s = new Recorder("a", 1);
            clock.Add(s);

            int steps = clock.Advance(1.0);   // would be 120 ticks

            Assert.Equal(4, steps);
            Assert.Equal(4, clock.LastFrameSteps);
            Assert.Equal(116, clock.DroppedTicks);
            Assert.Equal(4, s.Steps);
            Assert.InRange(clock.Alpha, 0f, 1f);

            // The next normal frame must not replay the dropped backlog.
            Assert.Equal(1, clock.Advance(1.0 / 120));
        }

        [Fact]
        public void Alpha_reports_the_leftover_fraction_of_a_tick()
        {
            var clock = new SimClock();
            clock.Add(new Recorder("a", 1));

            clock.Advance(SimClock.BaseDt * 1.5);

            Assert.Equal(1, clock.Tick);
            Assert.Equal(0.5f, clock.Alpha, 3);
        }

        [Fact]
        public void Tiny_rounding_error_does_not_make_a_due_tick_late()
        {
            var clock = new SimClock();
            clock.Add(new Recorder("a", 1));

            // Ten frames that should add up to exactly 1/12 s = 10 ticks, but not in binary floating point.
            for (int i = 0; i < 10; i++) clock.Advance(SimClock.BaseDt);

            Assert.Equal(10, clock.Tick);
        }

        [Fact]
        public void Zero_elapsed_runs_nothing_and_bad_input_is_rejected()
        {
            var clock = new SimClock();
            clock.Add(new Recorder("a", 1));

            Assert.Equal(0, clock.Advance(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(-0.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(double.NaN));
        }

        [Fact]
        public void Registration_rules_are_enforced()
        {
            var clock = new SimClock();
            clock.Add(new Recorder("a", 1));

            Assert.Throws<ArgumentException>(() => clock.Add(new Recorder("a", 2)));           // duplicate name
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.Add(new Recorder("b", 0))); // bad divisor
            Assert.Throws<ArgumentNullException>(() => clock.Add(null));

            clock.StepOne();
            Assert.Throws<InvalidOperationException>(() => clock.Add(new Recorder("late", 1)));
        }

        [Fact]
        public void StepOne_ignores_the_step_cap_and_real_time()
        {
            var clock = new SimClock { MaxStepsPerFrame = 1 };
            var s = new Recorder("a", 1);
            clock.Add(s);

            for (int i = 0; i < 25; i++) clock.StepOne();

            Assert.Equal(25, clock.Tick);
            Assert.Equal(25, s.Steps);
            Assert.Equal(0f, clock.Alpha);
        }
    }
}
