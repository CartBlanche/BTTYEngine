using System;

namespace BTTYEngine.Sim
{
    /// <summary>
    /// Small, seedable, allocation-free random number generator (PCG32) for simulation code.
    /// Same seed and stream always give the same sequence on every platform (integer maths only).
    /// Use this inside simulation systems instead of Helper.Random, which is unseeded and shared.
    /// This is a mutable struct: pass it by ref, and note that copying it forks the sequence.
    /// </summary>
    public struct SimRng
    {
        const ulong Multiplier = 6364136223846793005UL;

        ulong state;
        ulong inc;

        /// <summary>Create a generator from a seed and a stream selector (PCG "initstate" and "initseq").</summary>
        public SimRng(ulong seed, ulong stream = 0)
        {
            state = 0;
            inc = (stream << 1) | 1UL;
            NextUInt();
            state += seed;
            NextUInt();
        }

        /// <summary>
        /// Create an independent generator for a named stream (for example a system name) from a master seed.
        /// The name is hashed with FNV-1a, so the result does not depend on the runtime's string hashing.
        /// </summary>
        public static SimRng ForStream(ulong masterSeed, string streamName)
        {
            return new SimRng(SplitMix64(masterSeed), Fnv1a64(streamName));
        }

        /// <summary>Create a generator for one system on one tick, from a step seed (see SimStep.Seed).</summary>
        public static SimRng ForStep(in SimStep step, string streamName)
        {
            return new SimRng(step.Seed, Fnv1a64(streamName));
        }

        public uint NextUInt()
        {
            ulong old = state;
            state = unchecked(old * Multiplier + inc);
            uint xorShifted = (uint)(((old >> 18) ^ old) >> 27);
            int rot = (int)(old >> 59);
            return (xorShifted >> rot) | (xorShifted << ((-rot) & 31));
        }

        /// <summary>Uniform integer in [0, maxExclusive). Unbiased. Returns 0 when maxExclusive is 0 or 1.</summary>
        public int NextInt(int maxExclusive)
        {
            if (maxExclusive <= 1) return 0;
            uint bound = (uint)maxExclusive;
            uint threshold = (uint)(-(int)bound) % bound;
            while (true)
            {
                uint r = NextUInt();
                if (r >= threshold) return (int)(r % bound);
            }
        }

        /// <summary>Uniform integer in [minInclusive, maxExclusive).</summary>
        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive) return minInclusive;
            return minInclusive + NextInt(maxExclusive - minInclusive);
        }

        /// <summary>Uniform float in [0, 1).</summary>
        public float NextFloat()
        {
            return (NextUInt() >> 8) * (1f / 16777216f);
        }

        /// <summary>Uniform float in [min, max).</summary>
        public float NextFloat(float min, float max)
        {
            return min + (max - min) * NextFloat();
        }

        /// <summary>True with the given probability (clamped to 0..1). Always consumes one value.</summary>
        public bool Chance(float probability)
        {
            return NextFloat() < probability;
        }

        /// <summary>Stable 64-bit FNV-1a hash of a string's UTF-16 code units (not string.GetHashCode).</summary>
        public static ulong Fnv1a64(string text)
        {
            ulong h = 0xcbf29ce484222325UL;
            if (text == null) return h;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                h ^= (byte)(c & 0xFF);
                h *= 0x100000001b3UL;
                h ^= (byte)(c >> 8);
                h *= 0x100000001b3UL;
            }
            return h;
        }

        /// <summary>SplitMix64 finaliser: a good way to turn a small or patterned seed into a well mixed one.</summary>
        public static ulong SplitMix64(ulong x)
        {
            unchecked
            {
                x += 0x9E3779B97F4A7C15UL;
                x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
                x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
                return x ^ (x >> 31);
            }
        }
    }
}
