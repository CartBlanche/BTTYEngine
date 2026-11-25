using System;

namespace BTTYEngine.Sim
{
    /// <summary>
    /// Incremental 64-bit FNV-1a hash for fingerprinting simulation state. Determinism tests and the
    /// headless runner compare these values tick by tick to find the first tick where two runs diverge.
    /// Floats are hashed by their exact bit pattern, so any difference at all changes the hash.
    /// </summary>
    public struct SimHash
    {
        public const ulong Empty = 0xcbf29ce484222325UL;
        const ulong Prime = 0x100000001b3UL;

        ulong value;

        public static SimHash Create() => new SimHash { value = Empty };

        /// <summary>The current hash. A default(SimHash) that was never created reports Empty.</summary>
        public ulong Value => value == 0 ? Empty : value;

        public void Add(byte b)
        {
            if (value == 0) value = Empty;
            value ^= b;
            value *= Prime;
        }

        public void Add(ulong v)
        {
            for (int i = 0; i < 8; i++)
            {
                Add((byte)(v & 0xFF));
                v >>= 8;
            }
        }

        public void Add(long v) => Add(unchecked((ulong)v));
        public void Add(uint v) => Add((ulong)v);
        public void Add(int v) => Add(unchecked((ulong)(uint)v));
        public void Add(bool v) => Add((byte)(v ? 1 : 0));
        public void Add(float v) => Add(BitConverter.SingleToInt32Bits(v));

        public void Add(ReadOnlySpan<int> values)
        {
            for (int i = 0; i < values.Length; i++) Add(values[i]);
        }

        public void Add(ReadOnlySpan<float> values)
        {
            for (int i = 0; i < values.Length; i++) Add(values[i]);
        }

        public void Add(ReadOnlySpan<byte> values)
        {
            for (int i = 0; i < values.Length; i++) Add(values[i]);
        }
    }
}
