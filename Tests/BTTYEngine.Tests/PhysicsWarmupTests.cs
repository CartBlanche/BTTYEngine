using BTTYEngine.Physics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class PhysicsWarmupTests
    {
        [Fact]
        public void It_runs_everything_including_the_ragdolls()
        {
            var figure = CharacterFigureTests.Figure();
            int without = PhysicsWarmup.Run();
            Assert.True(without >= 60, $"the throws and the pile: {without}");
            Assert.Equal(without + 2 * Ragdoll.Parts, PhysicsWarmup.Run(null, figure.Rig, figure.Scale));
        }

        [Fact]
        public void A_world_run_after_it_comes_out_exactly_as_before_it()
        {
            ulong Play()
            {
                var world = new VoxelWorld(1, 1, 1);
                for (int x = 0; x < world.X_SIZE; x++) for (int z = 0; z < world.Z_SIZE; z++) world.SetVoxel(x, 0, z, true, 1, VoxelType.Ground, Color.Gray, Color.Gray, 0);
                using var physics = new VoxelPhysics(world);
                physics.Create(BodySpec.Box(new Vector3(0.2f), new Vector3(3f, 3f, 3f)) with { Velocity = new Vector3(2f, 0f, 1f) });
                physics.Create(BodySpec.Sphere(0.25f, new Vector3(4f, 2f, 3.5f)));
                for (int i = 1; i <= 120; i++) physics.Step(new SimStep(i, 1f / 60f, 1));
                return physics.StateHash();
            }
            ulong before = Play();
            PhysicsWarmup.Run();
            Assert.Equal(before, Play());
        }
    }
}
