using System;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Fluids;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Xunit;
using static BTTYEngine.Tests.VoxelPhysicsTestKit;

namespace BTTYEngine.Tests
{
    /// <summary>P6: water and moving air act on the rigid bodies inside the adapter.</summary>
    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class VoxelPhysicsForceTests
    {
        const float Depth = 2f;                     // four cells of still water above the floor
        static float Surface => FloorSurface + Depth;

        static Rig Pool(out FluidSim water, bool fill = true)
        {
            var w = Floor();
            var rig = Make(w);
            water = new FluidSim(w);                // not on the clock: the levels stay as poured
            if (fill) Fill(water);
            rig.Physics.Fluid = water;
            return rig;
        }

        static void Fill(FluidSim water)
        {
            for (int x = 2; x < 14; x++) for (int z = 2; z < 14; z++) for (int y = 1; y <= 4; y++) water.AddWater(x, FloorTopIndex + y, z, FluidSim.MaxLevel);
        }

        static BodySpec Crate(float density, float y) => BodySpec.Box(new Vector3(0.4f), new Vector3(4f, y, 4f)) with { Density = density, Restitution = 0f };

        [Fact]
        public void A_light_crate_floats_with_about_its_density_fraction_under_water()
        {
            var rig = Pool(out _);
            var crate = rig.Physics.Create(Crate(500f, Surface + 0.2f));
            rig.Seconds(8f);
            Assert.InRange(rig.Physics.GetPosition(crate).Y, Surface - 0.2f, Surface + 0.2f);
            Assert.InRange(rig.Physics.GetSubmerged(crate), 0.3f, 0.7f);
            Assert.True(rig.Physics.GetVelocity(crate).Length() < 0.5f);
        }

        [Fact]
        public void A_heavy_crate_sinks_to_the_bottom_and_without_a_fluid_nothing_floats()
        {
            var rig = Pool(out _);
            var heavy = rig.Physics.Create(Crate(3000f, Surface));
            rig.Seconds(5f);
            Assert.InRange(rig.Physics.GetPosition(heavy).Y, FloorSurface + 0.3f, FloorSurface + 0.5f);
            Assert.Equal(1f, rig.Physics.GetSubmerged(heavy));

            var dry = Make(Floor());
            var light = dry.Physics.Create(Crate(100f, Surface));
            dry.Seconds(3f);
            Assert.InRange(dry.Physics.GetPosition(light).Y, FloorSurface + 0.3f, FloorSurface + 0.5f);
        }

        [Fact]
        public void A_thing_displaces_its_own_material_not_its_bounding_box_unless_told_otherwise()
        {
            var rig = Pool(out _);
            var at = new Vector3(4f, Surface, 4f);
            // A flat 20 litre box weighing a kilo: steel inside it sinks, a hollow one told to displace its whole box floats.
            var solid = rig.Physics.Create(BodySpec.Box(new Vector3(0.1f, 0.1f, 0.25f), at) with { Mass = 1f, Density = 7800f });
            var hollow = rig.Physics.Create(BodySpec.Box(new Vector3(0.1f, 0.1f, 0.25f), at + new Vector3(1.5f, 0f, 0f)) with { Mass = 1f, Density = 7800f, Displacement = 0.02f });
            rig.Seconds(6f);
            Assert.True(rig.Physics.GetPosition(solid).Y < FloorSurface + 0.4f);
            Assert.True(rig.Physics.GetPosition(hollow).Y > Surface - 0.3f);
        }

        [Fact]
        public void Water_rising_over_a_sleeping_body_wakes_and_lifts_it()
        {
            var rig = Pool(out var water, fill: false);
            var crate = rig.Physics.Create(Crate(400f, FloorSurface + 0.45f));
            rig.Seconds(5f);
            Assert.False(rig.Physics.IsAwake(crate));
            Fill(water);
            rig.Seconds(6f);
            Assert.True(rig.Physics.GetPosition(crate).Y > Surface - 0.4f);
        }

        [Fact]
        public void Wind_moves_a_sleeping_scrap_but_not_a_heavy_crate()
        {
            var rig = Make(Floor());
            var air = new AirField();
            rig.Physics.Air = air;
            var scrap = rig.Physics.Create(BodySpec.Sphere(0.07f, new Vector3(4f, FloorSurface + 0.07f, 4f)) with { Mass = 0.004f, DragArea = 0.04f, AngularDamping = 0.9f });
            var crate = rig.Physics.Create(Crate(600f, FloorSurface + 0.41f) with { Position = new Vector3(4f, FloorSurface + 0.41f, 6f) });
            rig.Seconds(5f);
            Assert.False(rig.Physics.IsAwake(scrap));
            air.Wind = new Vector3(0f, 6f, 0f);
            rig.Seconds(1f);
            Assert.True(rig.Physics.GetPosition(scrap).Y > FloorSurface + 1f);
            Assert.InRange(rig.Physics.GetPosition(crate).Y, FloorSurface + 0.3f, FloorSurface + 0.5f);
        }

        [Fact]
        public void Still_air_leaves_a_throw_as_it_was()
        {
            Vector3 Throw(bool withAir)
            {
                var rig = Make(Floor());
                if (withAir) rig.Physics.Air = new AirField();
                var ball = rig.Physics.Create(BodySpec.Sphere(0.2f, new Vector3(2f, FloorSurface + 3f, 4f)) with { Mass = 0.2f, Velocity = new Vector3(6f, 3f, 0f) });
                rig.Seconds(0.5f);
                return rig.Physics.GetPosition(ball);
            }
            Assert.Equal(Throw(false), Throw(true));
        }

        static BodySpec HollowBall(Vector3 at) => BodySpec.Sphere(0.2f, at) with { Mass = 0.5f, Displacement = 4f / 3f * MathF.PI * 0.008f, Restitution = 0f };

        [Fact]
        public void A_hollow_ball_dropped_on_water_is_not_thrown_back_and_comes_to_rest()
        {
            var rig = Pool(out _);
            var ball = rig.Physics.Create(HollowBall(new Vector3(4f, Surface + 3f, 4f)));
            bool entered = false; float rebound = 0f;
            for (int i = 0; i < 240; i++)
            {
                rig.Seconds(1f / 60f);
                float y = rig.Physics.GetPosition(ball).Y;
                entered |= rig.Physics.GetSubmerged(ball) > 0f;
                if (entered) rebound = MathF.Max(rebound, y - Surface);
            }
            Assert.True(entered);
            Assert.True(rebound < 0.5f, $"rebound {rebound}");                         // dropped from 3 m
            Assert.InRange(rig.Physics.GetPosition(ball).Y, Surface - 0.3f, Surface + 0.3f);
            Assert.True(MathF.Abs(rig.Physics.GetVelocity(ball).Y) < 0.5f);
        }

        [Fact]
        public void Entering_the_water_reports_one_splash_with_its_speed()
        {
            var rig = Pool(out _);
            int splashes = 0; float speed = 0f;
            rig.Physics.Splashed += s => { splashes++; speed = s.Speed; };
            rig.Physics.Create(Crate(3000f, Surface + 2f));
            rig.Seconds(3f);
            Assert.Equal(1, splashes);
            Assert.InRange(speed, 4f, 7f);
        }

        [Fact]
        public void The_forces_allocate_nothing()
        {
            var rig = Pool(out _);
            rig.Physics.Air = new AirField { Wind = new Vector3(1f, 0f, 0f) };
            for (int i = 0; i < 8; i++) rig.Physics.Create(Crate(500f, Surface + i * 0.9f));
            rig.Seconds(4f);
            rig.Seconds(1f);
            long before = GC.GetAllocatedBytesForCurrentThread();
            rig.Seconds(1f);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
