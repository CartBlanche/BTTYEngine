using BTTYEngine;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    // Headless tests: no GraphicsDevice is created anywhere in this file.
    public class VoxelWorldTests
    {
        static readonly Color Top = new Color(10, 20, 30);
        static readonly Color Side = new Color(40, 50, 60);

        [Fact]
        public void SetVoxel_then_GetVoxel_round_trips_all_fields()
        {
            var world = new VoxelWorld(2, 2, 1);

            world.SetVoxel(5, 6, 7, true, 3, VoxelType.Tree, Top, Side);
            Voxel v = world.GetVoxel(5, 6, 7);

            Assert.True(v.Active);
            Assert.Equal(VoxelType.Tree, v.Type);
            Assert.Equal(3, v.Destructable);
            Assert.Equal((byte)10, v.TR);
            Assert.Equal((byte)20, v.TG);
            Assert.Equal((byte)30, v.TB);
            Assert.Equal((byte)40, v.SR);
            Assert.Equal((byte)50, v.SG);
            Assert.Equal((byte)60, v.SB);
        }

        [Theory]
        [InlineData(-1, 0, 0)]
        [InlineData(0, -1, 0)]
        [InlineData(0, 0, -1)]
        [InlineData(32, 0, 0)]   // X_SIZE = 2 chunks * 16
        [InlineData(0, 32, 0)]   // Y_SIZE = 2 chunks * 16
        [InlineData(0, 0, 32)]   // Z_SIZE = 1 chunk * 32
        public void Out_of_bounds_reads_are_inactive_and_writes_are_ignored(int x, int y, int z)
        {
            var world = new VoxelWorld(2, 2, 1);

            world.SetVoxel(x, y, z, true, 0, VoxelType.Ground, Top, Side);
            world.SetVoxelActive(x, y, z, true);

            Assert.False(world.GetVoxel(x, y, z).Active);
            Assert.Null(world.GetChunkAtWorldPosition(x, y, z));
        }

        [Fact]
        public void Chunks_are_allocated_lazily_on_first_access()
        {
            var world = new VoxelWorld(2, 2, 1);
            Assert.Null(world.Chunks[1, 1, 0]);

            world.SetVoxel(Chunk.X_SIZE, Chunk.Y_SIZE, 0, true, 0, VoxelType.Ground, Top, Side);

            Assert.NotNull(world.Chunks[1, 1, 0]);
            Assert.Null(world.Chunks[0, 0, 0]);
        }

        [Fact]
        public void Voxel_on_a_chunk_boundary_lands_in_the_next_chunk_at_local_zero()
        {
            var world = new VoxelWorld(2, 1, 1);

            world.SetVoxel(Chunk.X_SIZE, 0, 0, true, 0, VoxelType.Ground, Top, Side);

            Chunk c = world.Chunks[1, 0, 0];
            Assert.NotNull(c);
            Assert.True(c.Voxels[0, 0, 0].Active);
            Assert.False(world.GetVoxel(Chunk.X_SIZE - 1, 0, 0).Active);
        }

        // Design decision D3: the engine is full 3D. Z_CHUNKS > 1 must work.
        [Fact]
        public void Multiple_chunk_layers_in_Z_address_correctly()
        {
            var world = new VoxelWorld(1, 1, 3);
            Assert.Equal(3 * Chunk.Z_SIZE, world.Z_SIZE);

            world.SetVoxel(2, 3, Chunk.Z_SIZE + 4, true, 0, VoxelType.Leaf, Top, Side);

            Assert.True(world.GetVoxel(2, 3, Chunk.Z_SIZE + 4).Active);
            Assert.NotNull(world.Chunks[0, 0, 1]);
            Assert.True(world.Chunks[0, 0, 1].Voxels[2, 3, 4].Active);
            Assert.Null(world.Chunks[0, 0, 0]);
            Assert.Null(world.Chunks[0, 0, 2]);
        }

        [Fact]
        public void SetVoxelActive_on_an_edge_chunk_with_unallocated_neighbours_does_not_throw()
        {
            var world = new VoxelWorld(3, 3, 3);

            var ex = Record.Exception(() => world.SetVoxelActive(0, 0, 0, true));

            Assert.Null(ex);
            Assert.True(world.GetVoxel(0, 0, 0).Active);
        }

        [Fact]
        public void SetVoxelActive_marks_the_chunk_as_needing_a_rebuild()
        {
            var world = new VoxelWorld(1, 1, 1);
            world.SetVoxelActive(1, 1, 1, true);

            Assert.True(world.Chunks[0, 0, 0].Updated);
        }
    }
}
