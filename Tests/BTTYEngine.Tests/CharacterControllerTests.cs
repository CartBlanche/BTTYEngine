using System;
using BTTYEngine.Animation;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class CharacterControllerTests
    {
        const float Dt = 1f / 60f;

        // Flat ground with an optional wall (nothing at x >= WallX can be walked into) and water of one depth everywhere.
        sealed class Flat : ICharacterTerrain
        {
            public float WallX = float.MaxValue, Water, Height;
            public Vector3 Current;
            public float HeightAt(float x, float z) => Height;
            public bool Walkable(float x, float z, float fromGround) => x < WallX;
            public float WaterSurfaceAt(float x, float z) => Water > 0f ? Height + Water : -1f;
            public Vector3 CurrentAt(Vector3 position) => Current;
            public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit) { hit = new GroundHit(Height, Vector3.UnitY); return true; }
        }

        static void Run(CharacterController body, CharacterMove move, int steps)
        {
            for (int i = 0; i < steps; i++) { body.Walk(move, Dt); body.Settle(move.Anchored, Dt); }
        }

        static CharacterMove East => new CharacterMove { Direction = new Vector2(1f, 0f) };

        static CharacterController FacingEast(Flat ground)
        {
            var body = new CharacterController(ground);
            body.Place(0f, 0f, MathF.PI / 2);
            return body;
        }

        [Fact]
        public void A_new_move_slows_nothing()
        {
            var m = new CharacterMove();
            Assert.Equal((1f, 1f, 1f, 1f), (m.Pace, m.Burden, m.Control, m.PushScale));
        }

        [Fact]
        public void Walks_at_walking_speed_and_each_factor_multiplies_it()
        {
            var body = FacingEast(new Flat());
            Run(body, East, 60);
            Assert.Equal(2.4f, body.Position.X, 3);
            Assert.True(body.Moving);
            var slow = East; slow.Burden = 0.5f; slow.Control = 0.5f; slow.Pace = 2f;
            body = FacingEast(new Flat());
            Run(body, slow, 60);
            Assert.Equal(1.2f, body.Position.X, 3);
        }

        [Fact]
        public void Running_is_faster_and_refused_in_deep_water()
        {
            var run = East; run.Run = true;
            var body = FacingEast(new Flat());
            Run(body, run, 60);
            Assert.True(body.Position.X > 3.5f);
            body = FacingEast(new Flat { Water = 1f });
            body.Settle(false, Dt);
            Run(body, run, 60);
            Assert.False(body.Run.Running);
            Assert.True(body.Position.X < 2.4f);
        }

        [Fact]
        public void Turns_before_stepping_off_unless_aiming()
        {
            var body = FacingEast(new Flat());
            var back = new CharacterMove { Direction = new Vector2(-1f, 0f) };
            body.Walk(back, Dt);
            Assert.False(body.Moving);
            body = FacingEast(new Flat());
            back.AimAt = new Vector3(10f, 0f, 0f);
            body.Walk(back, Dt);
            Assert.True(body.Moving);
            Assert.Equal(MathF.PI / 2, body.Yaw, 4);
        }

        [Fact]
        public void Slides_along_a_wall()
        {
            var body = FacingEast(new Flat { WallX = 0.5f });
            Run(body, new CharacterMove { Direction = new Vector2(1f, 1f) }, 60);
            Assert.True(body.Position.X < 0.5f);
            Assert.True(body.Position.Z > 1.2f);
        }

        [Fact]
        public void Pushing_slows_only_the_part_going_into_the_thing()
        {
            var push = East; push.PushDirection = new Vector2(1f, 0f); push.PushScale = 0.25f;
            var body = FacingEast(new Flat());
            Run(body, push, 60);
            Assert.Equal(0.6f, body.Position.X, 3);
            var away = push; away.PushDirection = new Vector2(-1f, 0f);
            body = FacingEast(new Flat());
            Run(body, away, 60);
            Assert.Equal(2.4f, body.Position.X, 3);
        }

        [Fact]
        public void Anchored_stays_put_even_in_a_current()
        {
            var body = FacingEast(new Flat { Water = 1f, Current = new Vector3(0f, 0f, 1f) });
            var move = East; move.Anchored = true;
            Run(body, move, 60);
            Assert.Equal(Vector3.Zero, body.Position);
            Run(body, new CharacterMove(), 60);
            Assert.True(body.Position.Z > 0.2f);
        }

        [Fact]
        public void Eases_up_to_higher_ground()
        {
            var ground = new Flat();
            var body = FacingEast(ground);
            ground.Height = 0.5f;
            body.Settle(false, Dt);
            Assert.InRange(body.Position.Y, 0.05f, 0.4f);
            Run(body, new CharacterMove(), 60);
            Assert.Equal(0.5f, body.Position.Y, 3);
        }

        [Fact]
        public void Carry_does_not_go_through_walls()
        {
            var body = FacingEast(new Flat { WallX = 0.5f });
            body.Carry(new Vector3(1f, 0f, 1f));
            Assert.Equal(new Vector3(0f, 0f, 1f), body.Position);
        }

        [Fact]
        public void Voxel_terrain_looks_through_overhead_cover_and_respects_steps_and_blocks()
        {
            var world = new VoxelWorld(1, 1, 1);
            for (int x = 0; x < world.X_SIZE; x++) for (int z = 0; z < world.Z_SIZE; z++) world.SetVoxel(x, 0, z, true, 1, VoxelType.Ground, Color.Green, Color.Green, 0);
            world.SetVoxel(4, 8, 4, true, 1, VoxelType.Ground, Color.Green, Color.Green, 7);        // a leaf
            world.SetVoxel(6, 1, 6, true, 1, VoxelType.Ground, Color.Gray, Color.Gray, 0);          // one voxel up
            world.SetVoxel(8, 1, 8, true, 1, VoxelType.Ground, Color.Gray, Color.Gray, 0);          // two voxels up
            world.SetVoxel(8, 2, 8, true, 1, VoxelType.Ground, Color.Gray, Color.Gray, 0);
            var terrain = new VoxelCharacterTerrain(world) { OverheadMaterial = 7 };
            terrain.Blocked.Add((10, 10));
            float floor = Voxel.HALF_SIZE;
            Assert.Equal(floor, terrain.HeightAt(4 * Voxel.SIZE, 4 * Voxel.SIZE));
            Assert.True(terrain.Walkable(6 * Voxel.SIZE, 6 * Voxel.SIZE, floor));
            Assert.False(terrain.Walkable(8 * Voxel.SIZE, 8 * Voxel.SIZE, floor));
            Assert.False(terrain.Walkable(10 * Voxel.SIZE, 10 * Voxel.SIZE, floor));
            Assert.False(terrain.Walkable(0f, 2f, floor));          // the edge column
            Assert.Equal(-1f, terrain.WaterSurfaceAt(2f, 2f));      // no water
        }

        [Fact]
        public void Walking_does_not_allocate()
        {
            var body = FacingEast(new Flat { Water = 1f });
            var run = East; run.Run = true; run.AimAt = new Vector3(5f, 0f, 5f);
            Run(body, run, 10);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Run(body, run, 1000);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
