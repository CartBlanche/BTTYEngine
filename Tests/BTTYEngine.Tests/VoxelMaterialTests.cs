using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class VoxelMaterialTests
    {
        static readonly Color C = new Color(1, 2, 3);

        [Fact]
        public void VoxelIsTenBytes()
        {
            // bool + 6 colour bytes + Destructable + Type (byte enum) + Material
            Assert.Equal(10, Unsafe.SizeOf<Voxel>());
        }

        [Fact]
        public void SetVoxelWithMaterialRoundTrips()
        {
            var w = new VoxelWorld(2, 2, 1);
            w.SetVoxel(3, 4, 5, true, 1, VoxelType.Ground, C, C, 7);
            Assert.Equal(7, w.GetVoxel(3, 4, 5).Material);
        }

        [Fact]
        public void OldSetVoxelOverloadResetsMaterial()
        {
            var w = new VoxelWorld(2, 2, 1);
            w.SetVoxel(1, 1, 1, true, 1, VoxelType.Ground, C, C, 7);
            w.SetVoxel(1, 1, 1, true, 1, VoxelType.Ground, C, C);
            Assert.Equal(0, w.GetVoxel(1, 1, 1).Material);
        }

        [Fact]
        public void SetVoxelActiveKeepsMaterial()
        {
            var w = new VoxelWorld(2, 2, 1);
            w.SetVoxel(1, 1, 1, true, 1, VoxelType.Ground, C, C, 7);
            w.SetVoxelActive(1, 1, 1, false);
            Assert.Equal(7, w.GetVoxel(1, 1, 1).Material);
            Assert.False(w.GetVoxel(1, 1, 1).Active);
        }

        [Fact]
        public void HookReportsBeforeAndAfter()
        {
            var w = new VoxelWorld(2, 2, 1);
            var log = new List<VoxelChange>();
            w.VoxelChanged += log.Add;

            w.SetVoxel(2, 3, 4, true, 1, VoxelType.Ground, C, C, 5);
            w.SetVoxelActive(2, 3, 4, false);
            w.SetMaterial(2, 3, 4, 9);

            Assert.Equal(3, log.Count);
            Assert.False(log[0].Before.Active); Assert.True(log[0].After.Active); Assert.Equal(5, log[0].After.Material);
            Assert.True(log[1].Before.Active); Assert.False(log[1].After.Active);
            Assert.Equal(5, log[2].Before.Material); Assert.Equal(9, log[2].After.Material);
            Assert.Equal((2, 3, 4), (log[2].X, log[2].Y, log[2].Z));
        }

        [Fact]
        public void HookNotRaisedForOutOfBoundsOrUnchangedMaterial()
        {
            var w = new VoxelWorld(2, 2, 1);
            int n = 0;
            w.VoxelChanged += _ => n++;
            w.SetVoxel(-1, 0, 0, true, 1, VoxelType.Ground, C, C);
            w.SetVoxelActive(0, 0, 9999, true);
            w.SetMaterial(1, 1, 1, 0);
            w.SetMaterial(9999, 0, 0, 1);
            Assert.Equal(0, n);
        }

        [Fact]
        public void SetMaterialUpdatesTheVoxel()
        {
            var w = new VoxelWorld(2, 2, 1);
            w.SetVoxel(1, 1, 1, true, 1, VoxelType.Ground, C, C);
            w.SetMaterial(1, 1, 1, 3);
            Assert.Equal(3, w.GetVoxel(1, 1, 1).Material);
        }
    }
}
