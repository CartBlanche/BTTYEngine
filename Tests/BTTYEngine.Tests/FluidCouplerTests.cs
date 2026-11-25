using BTTYEngine.Fluids;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class FluidCouplerTests
    {
        const int M = FluidSim.MaxLevel;
        static readonly Color C = new Color(1, 2, 3);

        // A walled tank, 8 x 8 cells, floor at y 0..1, water filling y = 2..(2+depth-1) completely. Water surface height in world units
        // is (2 + depth) * 0.5 - 0.25.
        static (VoxelWorld, FluidSim, float surface) Tank(int depth)
        {
            var w = new VoxelWorld(2, 2, 1);
            for (int x = 0; x < 12; x++) for (int z = 0; z < 12; z++) for (int y = 0; y < 2; y++) w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, C, C);
            for (int i = -1; i <= 8; i++) for (int y = 2; y < 2 + depth + 4; y++)
            {
                w.SetVoxel(2 + i, y, 1, true, 1, VoxelType.Ground, C, C); w.SetVoxel(2 + i, y, 10, true, 1, VoxelType.Ground, C, C);
                w.SetVoxel(1, y, 2 + i, true, 1, VoxelType.Ground, C, C); w.SetVoxel(10, y, 2 + i, true, 1, VoxelType.Ground, C, C);
            }
            var sim = new FluidSim(w);
            for (int x = 2; x < 10; x++) for (int z = 2; z < 10; z++) for (int y = 2; y < 2 + depth; y++) sim.AddWater(x, y, z, M);
            float surface = (2 + depth) * Voxel.SIZE - Voxel.HALF_SIZE;
            return (w, sim, surface);
        }

        static Vector3 Centre(float y) => new Vector3(3f, y, 3f);   // world units; x,z = 6 voxels, in the middle of the tank

        [Fact]
        public void NothingSubmergedMeansNoForce()
        {
            var (_, sim, surface) = Tank(4);
            var f = FluidCoupler.Evaluate(sim, Centre(surface + 3f), Vector3.Zero, Vector3.Zero, FluidCoupler.BoxSamples(new Vector3(0.4f)), 0.512f, 300f);
            Assert.Equal(0f, f.Submerged);
            Assert.Equal(Vector3.Zero, f.Buoyancy);
            Assert.Equal(Vector3.Zero, f.Drag);
        }

        [Fact]
        public void FullySubmergedBodyGetsArchimedesForce()
        {
            var (_, sim, surface) = Tank(6);
            float volume = 0.8f * 0.8f * 0.8f;
            var f = FluidCoupler.Evaluate(sim, Centre(surface - 1.2f), Vector3.Zero, Vector3.Zero, FluidCoupler.BoxSamples(new Vector3(0.4f)), volume, 300f);
            Assert.Equal(1f, f.Submerged);
            Assert.Equal(1000f * FluidCoupler.Gravity * volume, f.Buoyancy.Y, 2);
            Assert.Equal(0f, f.Buoyancy.X);
        }

        [Fact]
        public void PartlySubmergedBodyGetsProportionalForceAndShiftedCentre()
        {
            var (_, sim, surface) = Tank(6);
            var f = FluidCoupler.Evaluate(sim, Centre(surface), Vector3.Zero, Vector3.Zero, FluidCoupler.BoxSamples(new Vector3(0.4f)), 0.512f, 300f);
            Assert.InRange(f.Submerged, 0.3f, 0.7f);
            Assert.True(f.CentreOfBuoyancy.Y < surface);
        }

        [Fact]
        public void DragOpposesMotionOnlyWhileSubmerged()
        {
            var (_, sim, surface) = Tank(6);
            var below = FluidCoupler.Evaluate(sim, Centre(surface - 1.2f), new Vector3(2f, -3f, 0f), Vector3.Zero, FluidCoupler.BoxSamples(new Vector3(0.4f)), 0.512f, 300f);
            Assert.True(below.Drag.X < 0f && below.Drag.Y > 0f);
            var above = FluidCoupler.Evaluate(sim, Centre(surface + 2f), new Vector3(2f, -3f, 0f), Vector3.Zero, FluidCoupler.BoxSamples(new Vector3(0.4f)), 0.512f, 300f);
            Assert.Equal(Vector3.Zero, above.Drag);
        }

        [Fact]
        public void OffCentreSubmersionProducesATorqueThatLevelsTheBody()
        {
            var (_, sim, surface) = Tank(6);
            // Samples: left half under water, right half out (a body hanging over the tank wall is the extreme case; here use a tilted set).
            var pts = new[] { new Vector3(-0.3f, -0.1f, 0f), new Vector3(0.3f, 2f, 0f) };
            var f = FluidCoupler.Evaluate(sim, Centre(surface - 0.05f), Vector3.Zero, Vector3.Zero, pts, 0.5f, 300f);
            Assert.Equal(0.5f, f.Submerged);
            Assert.True(f.Torque.Z != 0f || f.Torque.X != 0f || f.Torque.Y != 0f);
        }

        // A minimal vertical integrator: enough to check where bodies come to rest.
        static float Settle(FluidSim sim, float startY, float bodyDensity, out float submerged)
        {
            var offsets = FluidCoupler.BoxSamples(new Vector3(0.4f), 5);
            float volume = 0.8f * 0.8f * 0.8f, mass = bodyDensity * volume;
            float y = startY, vy = 0f, dt = 1f / 120f;
            submerged = 0f;
            for (int i = 0; i < 120 * 12; i++)
            {
                var f = FluidCoupler.Evaluate(sim, Centre(y), new Vector3(0, vy, 0), Vector3.Zero, offsets, volume, mass);
                float fy = -mass * FluidCoupler.Gravity + f.Buoyancy.Y + f.Drag.Y;
                vy += fy / mass * dt; y += vy * dt;
                if (y < 1.65f) { y = 1.65f; vy = 0f; }        // the tank floor: its top is at 1.25, and the body is 0.4 above its centre
                submerged = f.Submerged;
            }
            return y;
        }

        [Fact]
        public void LightBodyFloatsWithTheRightFractionSubmerged()
        {
            var (_, sim, surface) = Tank(8);
            float y = Settle(sim, surface - 2f, 600f, out float sub);   // wood-like, 0.6 of water
            Assert.InRange(sub, 0.5f, 0.72f);
            Assert.InRange(y, surface - 0.8f, surface + 0.3f);          // bobbing at the surface, not on the floor
        }

        [Fact]
        public void HeavyBodySinksToTheFloor()
        {
            var (_, sim, surface) = Tank(8);
            float y = Settle(sim, surface - 0.5f, 2500f, out float sub);  // stone-like
            Assert.InRange(y, 1.64f, 1.7f);   // resting on the tank floor
            Assert.Equal(1f, sub);
        }

        [Fact]
        public void NeutralBodyHangsWherePlaced()
        {
            var (_, sim, surface) = Tank(8);
            float y = Settle(sim, surface - 1.6f, 1000f, out float sub);
            Assert.InRange(y, surface - 1.7f, surface - 1.5f);
        }

        [Fact]
        public void LighterFluidSupportsLess()
        {
            var (_, sim, surface) = Tank(8);
            sim.Density = 500f;
            var f = FluidCoupler.Evaluate(sim, Centre(surface - 1.2f), Vector3.Zero, Vector3.Zero, FluidCoupler.BoxSamples(new Vector3(0.4f)), 0.512f, 300f);
            Assert.Equal(500f * FluidCoupler.Gravity * 0.512f, f.Buoyancy.Y, 2);
        }

        [Fact]
        public void SamplesSunkIntoTerrainCountAsSubmergedOnlyWithWaterOverhead()
        {
            var (w, sim, surface) = Tank(6);
            // A pillar of solid voxels in the water: a point inside it, with water above the pillar, is still under the surface.
            w.SetVoxel(6, 2, 6, true, 1, VoxelType.Ground, C, C);
            var inside = new Vector3(6 * Voxel.SIZE, 2 * Voxel.SIZE, 6 * Voxel.SIZE);
            Assert.True(FluidCoupler.IsUnderSurface(sim, inside));
            // The floor under a dry spot has no water above it.
            var dryFloor = new Vector3(0.5f, 0.5f, 0.5f);
            Assert.False(FluidCoupler.IsUnderSurface(sim, dryFloor));
        }

        [Fact]
        public void BoxSamplesCoverTheBox()
        {
            var s = FluidCoupler.BoxSamples(new Vector3(1f, 2f, 3f), 3);
            Assert.Equal(27, s.Length);
            Assert.Contains(new Vector3(-1f, -2f, -3f), s);
            Assert.Contains(new Vector3(1f, 2f, 3f), s);
            Assert.Contains(Vector3.Zero, s);
        }
    }
}
