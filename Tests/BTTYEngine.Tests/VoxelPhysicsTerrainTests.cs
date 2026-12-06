using System;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Xunit;
using static BTTYEngine.Tests.VoxelPhysicsTestKit;

namespace BTTYEngine.Tests
{
    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class VoxelPhysicsTerrainTests
    {
        [Fact]
        public void Sphere_dropped_on_a_floor_rests_on_the_surface_and_never_goes_below_it()
        {
            var w = Floor(); var r = Make(w);
            var b = r.Physics.Create(BodySpec.Sphere(0.3f, new Vector3(4f, 4f, 4f)));
            float lowest = float.MaxValue;
            for (int i = 0; i < 240; i++) { r.Steps(1); lowest = Math.Min(lowest, r.Physics.GetPosition(b).Y); }
            Assert.InRange(r.Physics.GetPosition(b).Y, FloorSurface + 0.3f - 0.02f, FloorSurface + 0.3f + 0.02f);
            Assert.True(lowest > FloorSurface + 0.3f - 0.05f, $"sank to {lowest}");
        }

        [Fact]
        public void Box_dropped_on_a_floor_rests_flat_at_its_half_height()
        {
            var w = Floor(); var r = Make(w);
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.4f, 0.4f, 0.4f), new Vector3(5f, 3f, 5f)));
            r.Seconds(4f);
            Assert.InRange(r.Physics.GetPosition(b).Y, FloorSurface + 0.4f - 0.02f, FloorSurface + 0.4f + 0.02f);
            Assert.False(r.Physics.IsAwake(b));       // a resting body goes to sleep
        }

        [Fact]
        public void Gravity_is_applied_at_the_configured_value()
        {
            var w = new VoxelWorld(1, 1, 1);       // empty world: free fall
            var r = Make(w);
            var b = r.Physics.Create(BodySpec.Sphere(0.1f, new Vector3(2f, 6f, 2f)));
            r.Seconds(1f);
            Assert.InRange(r.Physics.GetVelocity(b).Y, -9.9f, -9.7f);
            Assert.InRange(r.Physics.GetPosition(b).Y, 6f - 5.2f, 6f - 4.6f);
        }

        [Fact]
        public void Body_resting_on_the_floor_falls_into_a_hole_when_voxels_are_removed()
        {
            var w = Floor(); var r = Make(w);
            var b = r.Physics.Create(BodySpec.Box(new Vector3(0.2f, 0.2f, 0.2f), new Vector3(8f, 2.5f, 8f)));
            r.Seconds(3f);
            Assert.False(r.Physics.IsAwake(b));
            float rest = r.Physics.GetPosition(b).Y;
            // Dig a 5 x 5 voxel pit, 3 deep, under it (voxel 16 is world 8.0).
            Clear(w, 14, 1, 14, 18, FloorTopIndex, 18);
            r.Seconds(1f);
            Assert.True(r.Physics.GetPosition(b).Y < rest - 0.7f, $"rest {rest} now {r.Physics.GetPosition(b).Y}");
            // It comes to rest on the bottom of the pit (voxel y 0 top = 0.25).
            r.Seconds(3f);
            Assert.InRange(r.Physics.GetPosition(b).Y, 0.25f + 0.2f - 0.03f, 0.25f + 0.2f + 0.03f);
        }

        [Fact]
        public void Sphere_dropped_over_stairs_rests_at_the_height_of_the_step_under_it()
        {
            var w = Floor();
            Block(w, 10, FloorTopIndex + 1, 0, 11, FloorTopIndex + 1, 31);   // step 1: x voxels 10..11, one voxel high
            Block(w, 12, FloorTopIndex + 1, 0, 13, FloorTopIndex + 2, 31);   // step 2: two high
            var r = Make(w);
            float step1 = (FloorTopIndex + 1) * Voxel.SIZE + Voxel.HALF_SIZE, step2 = (FloorTopIndex + 2) * Voxel.SIZE + Voxel.HALF_SIZE;
            var onFloor = r.Physics.Create(BodySpec.Sphere(0.15f, new Vector3(2f, 4f, 4f)));
            var onStep1 = r.Physics.Create(BodySpec.Sphere(0.15f, new Vector3(5.25f, 4f, 4f)));
            var onStep2 = r.Physics.Create(BodySpec.Sphere(0.15f, new Vector3(6.25f, 4f, 4f)));
            r.Seconds(3f);
            Assert.InRange(r.Physics.GetPosition(onFloor).Y, FloorSurface + 0.13f, FloorSurface + 0.17f);
            Assert.InRange(r.Physics.GetPosition(onStep1).Y, step1 + 0.13f, step1 + 0.17f);
            Assert.InRange(r.Physics.GetPosition(onStep2).Y, step2 + 0.13f, step2 + 0.17f);
        }

        [Fact]
        public void Ball_rolled_down_a_staircase_ends_up_on_the_floor_below()
        {
            var w = Floor();
            for (int s = 1; s <= 4; s++) Block(w, 20 - 2 * s, FloorTopIndex + 1, 0, 19, FloorTopIndex + (5 - s), 31);   // descending to the west... a flight 4 steps high on the east
            var r = Make(w);
            // On top of the flight (x >= ~9.5 world units) a ball is pushed west and must roll down to the floor.
            var b = r.Physics.Create(BodySpec.Sphere(0.15f, new Vector3(9.4f, 4.5f, 8f)) with { Velocity = new Vector3(-1.5f, 0f, 0f) });
            r.Seconds(6f);
            Assert.True(r.Physics.GetPosition(b).X < 6.5f, $"x {r.Physics.GetPosition(b).X}");
            Assert.InRange(r.Physics.GetPosition(b).Y, FloorSurface + 0.1f, FloorSurface + 0.25f);
        }

        [Fact]
        public void Box_sliding_across_a_chunk_seam_keeps_its_speed_like_one_on_a_plain_stretch()
        {
            // The chunk boundary at voxel 16 (world x 8.0) is a seam between two merged boxes; a sliding crate must not catch on it.
            float Slide(float startX)
            {
                var w = Floor(); var r = Make(w);
                var b = r.Physics.Create(BodySpec.Box(new Vector3(0.3f, 0.3f, 0.3f), new Vector3(startX, FloorSurface + 0.3f + 0.005f, 4f)) with { Velocity = new Vector3(3f, 0f, 0f) });
                float maxY = 0f;
                for (int i = 0; i < 20; i++) { r.Steps(1); maxY = Math.Max(maxY, r.Physics.GetPosition(b).Y); }
                Assert.True(maxY < FloorSurface + 0.3f + 0.03f, $"start {startX} hopped to {maxY}");
                return r.Physics.GetVelocity(b).X;
            }
            float overSeam = Slide(7.2f), plain = Slide(2f);
            Assert.InRange(overSeam, plain - 0.15f, plain + 0.15f);
            Assert.True(overSeam > 0.7f, $"speed after the seam {overSeam}");
        }

        [Fact]
        public void Small_fast_body_thrown_at_a_thin_wall_is_stopped_by_it()
        {
            var w = Floor();
            Block(w, 20, FloorTopIndex + 1, 0, 20, FloorTopIndex + 8, 31);      // a wall one voxel (0.5) thick at world x 10
            var r = Make(w);
            var b = r.Physics.Create(BodySpec.Sphere(0.08f, new Vector3(6f, FloorSurface + 1f, 6f)) with { Velocity = new Vector3(30f, 0.5f, 0f), GravityScale = 0f });
            r.Seconds(1f);
            Assert.True(r.Physics.GetPosition(b).X < 10f - 0.25f + 0.01f, $"x {r.Physics.GetPosition(b).X}");
        }

        [Fact]
        public void Colliders_are_built_only_where_bodies_are()
        {
            var w = Floor(); var r = Make(w);
            Assert.Equal(0, r.Physics.BuiltChunkCount);
            r.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(2f, 3f, 2f)));
            r.Steps(1);
            Assert.InRange(r.Physics.BuiltChunkCount, 1, 4);
        }

        [Fact]
        public void Same_inputs_give_the_same_poses_and_hash()
        {
            ulong Run()
            {
                var w = Floor(); var r = Make(w);
                for (int i = 0; i < 12; i++)
                    r.Physics.Create(BodySpec.Box(new Vector3(0.25f), new Vector3(3f + 0.3f * i, 3f + 0.7f * i, 4f + 0.1f * i)) with { Velocity = new Vector3(1f, 0f, 0.5f) });
                r.Seconds(3f);
                return r.Physics.StateHash();
            }
            Assert.Equal(Run(), Run());
        }

        [Fact]
        public void Stepping_with_resting_and_moving_bodies_allocates_next_to_nothing()
        {
            var ids = new PhysicsBody[50];
            VoxelPhysicsTestKit.Rig Scene()
            {
                var w = Floor(); var r = Make(w);
                for (int i = 0; i < 50; i++)
                    ids[i] = r.Physics.Create(i % 2 == 0
                        ? BodySpec.Box(new Vector3(0.2f), new Vector3(2f + 0.35f * (i % 10), 2.5f + 0.5f * (i / 10), 3f + 0.6f * (i / 10)))
                        : BodySpec.Sphere(0.15f, new Vector3(2.1f + 0.35f * (i % 10), 3f + 0.5f * (i / 10), 3.1f + 0.6f * (i / 10))));
                return r;
            }
            void Shove(VoxelPhysicsTestKit.Rig r) { for (int i = 0; i < ids.Length; i++) r.Physics.SetVelocity(ids[i], new Vector3(0.6f, 0.5f, 0.3f)); }

            // A throw-away scene first: the first time a code path runs (a generic instantiation, the runtime) it allocates once, and which test
            // runs first in the process must not decide whether this one passes.
            var warm = Scene(); warm.Seconds(6f); Shove(warm); warm.Seconds(6f); warm.Physics.Dispose();

            // The measured scene also warms its own simulation (BEPU's buffer pool grows the first time bodies fall asleep and wake again).
            var r = Scene();
            r.Seconds(6f); Shove(r); r.Seconds(6f);
            Shove(r);           // everything moves again: lands, slides, comes to rest, sleeps
            r.Steps(13);        // waking a sleeping group allocates a few hundred bytes inside BEPU for a moment; steady state is what counts
            long builds = r.Physics.TerrainBuilds;
            long before = GC.GetAllocatedBytesForCurrentThread();
            r.Steps(300);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(builds == r.Physics.TerrainBuilds, $"builds {builds} -> {r.Physics.TerrainBuilds}, chunks {r.Physics.BuiltChunkCount}");     // a chunk build allocates its grids
            Assert.True(bytes < 512, $"allocated {bytes} bytes over 300 steps");
        }
    }
}
