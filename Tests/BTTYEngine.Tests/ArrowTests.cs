using System;
using BTTYEngine.Animation;
using BTTYEngine.Projectiles;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>Arrows: nothing is passed through, the hit follows the pose, a stuck arrow moves with its joint, and a shot repeats exactly.</summary>
    public class ArrowTests
    {
        const float Dt = 1f / 60f;

        static BTTYEngine.Characters.CharacterFigure Standing()
        {
            var f = CharacterFigureTests.Figure();
            f.Pose.Reset();
            f.Rig.Evaluate(f.Pose, f.Root(new Vector3(0f, 0f, 10f), 0f), f.Joints, f.Parts);
            return f;
        }

        // A world with a floor one voxel thick.
        static VoxelWorld Floor()
        {
            var world = new VoxelWorld(2, 2, 2);
            for (int x = 0; x < world.X_SIZE; x++) for (int z = 0; z < world.Z_SIZE; z++) Set(world, x, 0, z, true);
            return world;
        }

        static void Set(VoxelWorld world, int x, int y, int z, bool on) => world.SetVoxel(x, y, z, on, 1, VoxelType.Ground, Color.Gray, Color.Gray, 1);

        static Vector3 Chest(BTTYEngine.Characters.CharacterFigure f) =>
            Vector3.Lerp(f.Joints[f.Spine].Translation, f.Joints[f.Rig.IndexOf("neck")].Translation, 0.5f);

        static void Run(ArrowPool pool, int arrow, int steps = 240)
        {
            for (int i = 0; i < steps && pool.State(arrow) == ArrowState.Flying; i++) pool.Update(Dt);
        }

        [Fact]
        public void A_parts_box_is_where_its_mesh_is()
        {
            var rig = CharacterFigureTests.Figure().Rig;
            foreach (var part in rig.Parts)
            {
                var max = new Vector3(float.MinValue); var min = new Vector3(float.MaxValue);
                foreach (var v in part.Vertices) { max = Vector3.Max(max, v.position); min = Vector3.Min(min, v.position); }
                var half = new Vector3(part.SizeX, part.SizeY, part.SizeZ) * Voxel.HALF_SIZE;
                Assert.InRange(Vector3.Distance(max, half), 0f, part.Inset + 0.01f);
                Assert.InRange(Vector3.Distance(min, -half), 0f, part.Inset + 0.01f);
            }
        }

        [Fact]
        public void A_fast_arrow_does_not_pass_through_a_body()
        {
            var f = Standing();
            var pool = new ArrowPool(null) { Gravity = 0f, Drag = 0f };
            pool.AddTarget(f.Rig, f.Joints, f.Parts);
            var chest = Chest(f);
            int a = pool.Shoot(chest - Vector3.UnitZ * 20f, Vector3.UnitZ * 600f);     // ten units a step
            Run(pool, a);
            Assert.Equal(ArrowState.InBody, pool.State(a));
            Assert.InRange(pool.Frame(a).Translation.Z, chest.Z - 0.6f, chest.Z);
        }

        [Fact]
        public void A_stuck_arrow_moves_with_the_body()
        {
            var f = Standing();
            var pool = new ArrowPool(null);
            pool.AddTarget(f.Rig, f.Joints, f.Parts);
            int a = pool.Shoot(Chest(f) - Vector3.UnitZ * 6f, pool.Aim(Chest(f) - Vector3.UnitZ * 6f, Chest(f), 30f, Dt));
            Run(pool, a);
            var before = pool.Frame(a).Translation;
            f.Rig.Evaluate(f.Pose, f.Root(new Vector3(3f, 0f, 10f), 0f), f.Joints, f.Parts);
            Assert.InRange(Vector3.Distance(pool.Frame(a).Translation, before + new Vector3(3f, 0f, 0f)), 0f, 0.001f);
        }

        [Fact]
        public void An_aimed_arrow_arrives_where_it_was_aimed_over_a_long_shot()
        {
            var pool = new ArrowPool(null);
            var from = new Vector3(0f, 5f, 0f); var to = new Vector3(4f, 2f, 16f);
            var p = from; int a = pool.Shoot(from, pool.Aim(from, to, 30f, Dt));
            float nearest = float.MaxValue;
            for (int i = 0; i < 120; i++)
            {
                pool.Update(Dt);
                var next = pool.Frame(a).Translation; var leg = next - p;
                if (leg.LengthSquared() == 0f) break;      // gone
                float along = Math.Clamp(Vector3.Dot(to - p, leg) / leg.LengthSquared(), 0f, 1f);
                nearest = Math.Min(nearest, Vector3.Distance(p + leg * along, to));
                p = next;
            }
            Assert.InRange(nearest, 0f, 0.05f);
        }

        [Fact]
        public void The_world_stops_it_at_a_one_voxel_wall_and_it_drops_when_the_voxel_goes()
        {
            var world = Floor();
            Assert.True(world.Z_SIZE > 20 && world.Y_SIZE >= 12);
            for (int x = 0; x < 20; x++) for (int y = 1; y < 12; y++) Set(world, x, y, 20, true);
            var pool = new ArrowPool(world) { Gravity = 0f, Drag = 0f };
            int a = pool.Shoot(new Vector3(5f, 3f, 5f), Vector3.UnitZ * 600f);
            Run(pool, a);
            Assert.Equal(ArrowState.InTerrain, pool.State(a));
            Assert.InRange(pool.Frame(a).Translation.Z, 9.75f, 9.9f);          // the near face of cell 20 is at 9.75
            for (int x = 0; x < 20; x++) for (int y = 1; y < 12; y++) Set(world, x, y, 20, false);
            pool.Gravity = 9.81f;
            pool.Update(Dt);
            Assert.Equal(ArrowState.Flying, pool.State(a));
        }

        [Fact]
        public void The_same_shot_lands_the_same_and_costs_nothing_per_step()
        {
            var f = Standing();
            var pool = new ArrowPool(Floor());
            pool.AddTarget(f.Rig, f.Joints, f.Parts);
            var from = new Vector3(2f, 4f, 2f);
            var velocity = pool.Aim(from, Chest(f), 30f, Dt);
            int first = pool.Shoot(from, velocity); Run(pool, first);
            int second = pool.Shoot(from, velocity); Run(pool, second);
            Assert.Equal(pool.Frame(first), pool.Frame(second));
            pool.Shoot(from, velocity);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 60; i++) pool.Update(Dt);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
