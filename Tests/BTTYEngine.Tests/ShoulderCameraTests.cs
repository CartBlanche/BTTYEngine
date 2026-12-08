using System;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ShoulderCameraTests
    {
        const float Dt = 1f / 60f;
        // Facing +X, so the character's own right is +Z.
        const float East = MathF.PI / 2f;

        static VoxelWorld World() => new VoxelWorld(4, 2, 2);
        static void Fill(VoxelWorld w, int x, int z0, int z1) { for (int y = 0; y < 16; y++) for (int z = z0; z <= z1; z++) w.SetVoxel(x, y, z, true, 1, VoxelType.Ground, Color.Gray, Color.Gray, 0); }
        static bool Inside(VoxelWorld w, Vector3 p) => w.GetVoxel((int)MathF.Floor(p.X / Voxel.SIZE + 0.5f), (int)MathF.Floor(p.Y / Voxel.SIZE + 0.5f), (int)MathF.Floor(p.Z / Voxel.SIZE + 0.5f)).Active;

        [Fact]
        public void In_the_open_it_sits_behind_and_over_the_right_shoulder_looking_ahead()
        {
            var cam = new ShoulderCamera();
            var feet = new Vector3(15f, 0f, 15f);
            cam.Update(Dt, feet, East, World());
            Assert.InRange(feet.X - cam.Eye.X, cam.Distance - 0.01f, cam.Distance + 0.01f);
            Assert.InRange(cam.Eye.Z - feet.Z, cam.Side - 0.01f, cam.Side + 0.01f);
            Assert.True(cam.LookAt.X > feet.X + 2f);
            Assert.InRange(cam.LookAt.Z, cam.Eye.Z - 0.01f, cam.Eye.Z + 0.01f);       // not at the character, so they stand to one side
        }

        [Fact]
        public void A_wall_behind_brings_it_in_and_it_eases_back_out()
        {
            var w = World(); var cam = new ShoulderCamera();
            var feet = new Vector3(15f, 0f, 15f);
            cam.Update(Dt, feet, East, w);
            float open = cam.Eye.X;
            Fill(w, 26, 20, 40);                                       // a wall 2 units behind
            cam.Update(Dt, feet, East, w);
            Assert.True(cam.Eye.X > 13.25f && !Inside(w, cam.Eye), $"in front of the wall at once: {cam.Eye.X}");
            float near = cam.Eye.X;
            cam.Update(Dt, feet + new Vector3(10f, 0f, 0f), East, w);
            Assert.InRange(feet.X + 10f - cam.Eye.X, feet.X - near, cam.Distance - 0.5f);
            for (int i = 0; i < 300; i++) cam.Update(Dt, feet + new Vector3(10f, 0f, 0f), East, w);
            Assert.InRange(cam.Eye.X, open + 9.95f, open + 10.05f);
        }

        [Fact]
        public void It_follows_through_a_doorway_without_going_into_the_frame()
        {
            var w = World(); var cam = new ShoulderCamera();
            Fill(w, 40, 0, 27); Fill(w, 40, 33, 63);                    // a doorway 2.5 wide, centred on z = 15
            for (float x = 14f; x < 28f; x += 4.3f * Dt)
            {
                cam.Update(Dt, new Vector3(x, 0f, 15f), East, w);
                foreach (var d in new[] { Vector3.Zero, Vector3.UnitZ, -Vector3.UnitZ }) Assert.False(Inside(w, cam.Eye + d * 0.2f), $"clipped with the character at {x}");
            }
        }

        [Fact]
        public void Off_centre_in_a_doorway_it_slides_behind_the_head_rather_than_crowding_them()
        {
            var w = World(); var cam = new ShoulderCamera();
            Fill(w, 40, 0, 27); Fill(w, 40, 33, 63);
            for (float x = 14f; x < 28f; x += 4.3f * Dt)
            {
                var feet = new Vector3(x, 0f, 15.6f);                  // to the side of the middle the camera hangs on
                cam.Update(Dt, feet, East, w);
                Assert.False(Inside(w, cam.Eye), $"clipped at {x}");
                Assert.True(feet.X - cam.Eye.X > cam.Distance * 0.8f, $"crowded at {x}: {feet.X - cam.Eye.X}");
            }
        }

        [Fact]
        public void It_turns_after_the_character_rather_than_with_them()
        {
            var w = World(); var cam = new ShoulderCamera();
            var feet = new Vector3(15f, 0f, 15f);
            cam.Update(Dt, feet, East, w);
            cam.Update(Dt, feet, 0f, w);
            Assert.True(cam.Eye.X < feet.X - 3f, "still mostly behind the old way");
            for (int i = 0; i < 300; i++) cam.Update(Dt, feet, 0f, w);
            Assert.InRange(cam.Eye.Z, feet.Z - cam.Distance - 0.05f, feet.Z - cam.Distance + 0.05f);
        }

        [Fact]
        public void Following_allocates_nothing()
        {
            var w = World(); var cam = new ShoulderCamera();
            cam.Update(Dt, new Vector3(15f, 0f, 15f), East, w);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) cam.Update(Dt, new Vector3(15f, 0f, 15f), East, w);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
