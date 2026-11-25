using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class RebuildBudgetTests
    {
        static readonly Color C = new Color(1, 2, 3);
        const int S = 16; // Chunk.X_SIZE, asserted below

        static VoxelWorld World3x3()
        {
            var w = new VoxelWorld(3, 3, 1);
            // Allocate every chunk so neighbours exist.
            for (int x = 0; x < 3; x++) for (int y = 0; y < 3; y++) w.GetChunkAtWorldPosition(x * S, y * S, 0);
            return w;
        }

        [Fact]
        public void ChunkSizeAssumption() => Assert.Equal(S, Chunk.X_SIZE);

        [Fact]
        public void InteriorEditQueuesOneChunk()
        {
            var w = World3x3();
            w.SetVoxelActive(S + 5, S + 5, 5, true);
            Assert.Equal(1, w.PendingRebuilds);
        }

        [Fact]
        public void EdgeEditQueuesTheTouchedNeighbour()
        {
            var w = World3x3();
            w.SetVoxelActive(S, S + 5, 5, true); // local x = 0
            Assert.Equal(2, w.PendingRebuilds);
        }

        [Fact]
        public void CornerEditQueuesFourChunksIn2_5D()
        {
            var w = World3x3();
            w.SetVoxelActive(S, S, 0, true); // local x = 0, y = 0 (z neighbours do not exist with one layer)
            Assert.Equal(4, w.PendingRebuilds);
        }

        [Fact]
        public void SetVoxelDoesNotQueueButQueueRebuildDoes()
        {
            var w = World3x3();
            w.SetVoxel(S + 5, S + 5, 5, true, 1, VoxelType.Ground, C, C);
            Assert.Equal(0, w.PendingRebuilds);
            w.QueueRebuild(S + 5, S + 5, 5);
            Assert.Equal(1, w.PendingRebuilds);
            w.QueueRebuild(-1, 0, 0); // out of bounds is ignored
            Assert.Equal(1, w.PendingRebuilds);
        }

        [Fact]
        public void RepeatedEditsDoNotDuplicateQueueEntries()
        {
            var w = World3x3();
            for (int i = 0; i < 10; i++) w.SetVoxelActive(S + 5, S + 5, i, true);
            Assert.Equal(1, w.PendingRebuilds);
            Assert.Equal(1, w.TotalRebuildsQueued);
        }

        [Fact]
        public void DefaultsKeepOneChunkPerInterval()
        {
            var w = World3x3();
            for (int x = 0; x < 3; x++) for (int y = 0; y < 3; y++) w.SetVoxelActive(x * S + 5, y * S + 5, 5, true);
            Assert.Equal(9, w.PendingRebuilds);
            Assert.Equal(0, w.ProcessRebuildQueue(5));   // under the interval
            Assert.Equal(1, w.ProcessRebuildQueue(6));
            Assert.Equal(8, w.PendingRebuilds);
            Assert.Equal(1, w.LastBatchSize);
        }

        [Fact]
        public void RaisedBatchSizeDrainsFaster()
        {
            var w = World3x3();
            w.MaxRebuildsPerBatch = 4;
            for (int x = 0; x < 3; x++) for (int y = 0; y < 3; y++) w.SetVoxelActive(x * S + 5, y * S + 5, 5, true);
            Assert.Equal(4, w.ProcessRebuildQueue(11));
            Assert.Equal(4, w.ProcessRebuildQueue(11));
            Assert.Equal(1, w.ProcessRebuildQueue(11));
            Assert.Equal(0, w.PendingRebuilds);
            Assert.Equal(9, w.TotalRebuilds);
        }

        [Fact]
        public void TimeBudgetStillRebuildsAtLeastOne()
        {
            var w = World3x3();
            w.MaxRebuildsPerBatch = 100;
            w.RebuildBudgetMs = 1e-9;
            for (int x = 0; x < 3; x++) w.SetVoxelActive(x * S + 5, 5, 5, true);
            int n = w.ProcessRebuildQueue(11);
            Assert.InRange(n, 1, 3);
            Assert.True(w.PendingRebuilds == 3 - n);
        }

        [Fact]
        public void RebuiltChunkClearsUpdatedFlag()
        {
            var w = World3x3();
            w.SetVoxelActive(S + 5, S + 5, 5, true);
            var c = w.GetChunkAtWorldPosition(S, S, 0);
            Assert.True(c.Updated);
            w.ProcessRebuildQueue(11);
            Assert.False(c.Updated);
        }
    }
}
