using BTTYEngine.Sim;
using Xunit;

namespace BTTYEngine.Tests
{
    public class SimHashTests
    {
        [Fact]
        public void Empty_hash_is_the_FNV_offset_basis()
        {
            Assert.Equal(0xcbf29ce484222325UL, SimHash.Create().Value);
            Assert.Equal(SimHash.Empty, default(SimHash).Value);
        }

        [Fact]
        public void Single_byte_a_matches_the_FNV1a_64_reference()
        {
            var h = SimHash.Create();
            h.Add((byte)'a');
            Assert.Equal(0xaf63dc4c8601ec8cUL, h.Value);
        }

        [Fact]
        public void Order_matters_and_equal_input_gives_equal_hash()
        {
            var a = SimHash.Create(); a.Add(1); a.Add(2);
            var b = SimHash.Create(); b.Add(1); b.Add(2);
            var c = SimHash.Create(); c.Add(2); c.Add(1);
            Assert.Equal(a.Value, b.Value);
            Assert.NotEqual(a.Value, c.Value);
        }

        [Fact]
        public void Floats_are_hashed_by_exact_bits()
        {
            var a = SimHash.Create(); a.Add(1.0f);
            var b = SimHash.Create(); b.Add(System.BitConverter.Int32BitsToSingle(System.BitConverter.SingleToInt32Bits(1.0f) + 1));
            Assert.NotEqual(a.Value, b.Value);
        }

        [Fact]
        public void Spans_hash_the_same_as_adding_each_element()
        {
            int[] data = { 3, 1, 4, 1, 5 };
            var a = SimHash.Create(); a.Add(data);
            var b = SimHash.Create(); foreach (int d in data) b.Add(d);
            Assert.Equal(a.Value, b.Value);
        }
    }
}
