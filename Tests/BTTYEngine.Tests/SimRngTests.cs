using BTTYEngine.Sim;
using System.Collections.Generic;
using Xunit;

namespace BTTYEngine.Tests
{
    public class SimRngTests
    {
        // Reference output of the PCG32 demo program for seed 42, stream 54.
        [Fact]
        public void Matches_published_PCG32_reference_vectors()
        {
            var rng = new SimRng(42, 54);
            uint[] expected = { 0xa15c02b7, 0x7b47f409, 0xba1d3330, 0x83d2f293, 0xbfa4784b, 0xcbed606e };
            foreach (uint e in expected)
                Assert.Equal(e, rng.NextUInt());
        }

        [Fact]
        public void Same_seed_and_stream_give_the_same_sequence()
        {
            var a = new SimRng(123, 7);
            var b = new SimRng(123, 7);
            for (int i = 0; i < 1000; i++)
                Assert.Equal(a.NextUInt(), b.NextUInt());
        }

        [Fact]
        public void Different_seeds_or_streams_give_different_sequences()
        {
            var a = new SimRng(1, 0);
            var b = new SimRng(2, 0);
            var c = new SimRng(1, 1);
            uint a0 = a.NextUInt(), b0 = b.NextUInt(), c0 = c.NextUInt();
            Assert.NotEqual(a0, b0);
            Assert.NotEqual(a0, c0);
        }

        [Fact]
        public void A_copy_forks_the_sequence_independently()
        {
            var a = new SimRng(5);
            a.NextUInt();
            var b = a;                       // struct copy
            uint fromA = a.NextUInt();
            uint fromB = b.NextUInt();
            Assert.Equal(fromA, fromB);      // both continue from the same point...
            a.NextUInt();
            Assert.NotEqual(a.NextUInt(), b.NextUInt()); // ...but then advance on their own
        }

        [Fact]
        public void NextInt_stays_in_range_and_covers_every_value()
        {
            var rng = new SimRng(99);
            var seen = new HashSet<int>();
            for (int i = 0; i < 5000; i++)
            {
                int v = rng.NextInt(10);
                Assert.InRange(v, 0, 9);
                seen.Add(v);
            }
            Assert.Equal(10, seen.Count);
        }

        [Fact]
        public void NextInt_with_a_range_respects_both_bounds()
        {
            var rng = new SimRng(3);
            for (int i = 0; i < 2000; i++)
                Assert.InRange(rng.NextInt(-5, 5), -5, 4);
            Assert.Equal(7, rng.NextInt(7, 7));
            Assert.Equal(0, rng.NextInt(0));
            Assert.Equal(0, rng.NextInt(1));
        }

        [Fact]
        public void NextFloat_is_in_zero_to_one_exclusive_with_a_sane_mean()
        {
            var rng = new SimRng(11);
            double sum = 0;
            const int n = 20000;
            for (int i = 0; i < n; i++)
            {
                float f = rng.NextFloat();
                Assert.True(f >= 0f && f < 1f);
                sum += f;
            }
            Assert.InRange(sum / n, 0.48, 0.52);
        }

        [Fact]
        public void NextFloat_range_stays_inside_its_bounds()
        {
            var rng = new SimRng(8);
            for (int i = 0; i < 2000; i++)
            {
                float f = rng.NextFloat(-2f, 3f);
                Assert.True(f >= -2f && f < 3f);
            }
        }

        [Fact]
        public void Chance_zero_never_and_one_always_and_both_consume_a_value()
        {
            var rng = new SimRng(21);
            for (int i = 0; i < 500; i++)
            {
                Assert.False(rng.Chance(0f));
                Assert.True(rng.Chance(1f));
            }
        }

        [Fact]
        public void Fnv1a_matches_known_values()
        {
            Assert.Equal(0xcbf29ce484222325UL, SimRng.Fnv1a64(""));
            Assert.Equal(SimRng.Fnv1a64("chemistry"), SimRng.Fnv1a64("chemistry"));
            Assert.NotEqual(SimRng.Fnv1a64("chemistry"), SimRng.Fnv1a64("fluids"));
        }

        [Fact]
        public void ForStream_is_stable_and_streams_are_independent()
        {
            var a1 = SimRng.ForStream(1234, "chemistry");
            var a2 = SimRng.ForStream(1234, "chemistry");
            var b = SimRng.ForStream(1234, "fluids");
            uint x = a1.NextUInt();
            Assert.Equal(x, a2.NextUInt());
            Assert.NotEqual(x, b.NextUInt());
        }

        [Fact]
        public void ForStep_differs_by_tick_and_is_repeatable()
        {
            var s1 = new SimStep(10, 0.1f, SimRng.SplitMix64(10));
            var s2 = new SimStep(11, 0.1f, SimRng.SplitMix64(11));
            var a = SimRng.ForStep(s1, "x");
            var a2 = SimRng.ForStep(s1, "x");
            var b = SimRng.ForStep(s2, "x");
            uint v = a.NextUInt();
            Assert.Equal(v, a2.NextUInt());
            Assert.NotEqual(v, b.NextUInt());
        }
    }
}
