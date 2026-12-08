using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ThirdPersonCameraTests
    {
        static float After(int framesPerSecond, float seconds)
        {
            var cam = new ThirdPersonCamera(null, new Viewport(0, 0, 1280, 720)) { Target = new Vector3(100f, 0f, 0f) };
            var frame = TimeSpan.FromSeconds(1.0 / framesPerSecond);
            for (int i = 0; i < (int)Math.Round(seconds * framesPerSecond); i++) cam.Update(new GameTime(TimeSpan.Zero, frame), null);
            return cam.Position.X;
        }

        [Fact]
        public void It_catches_up_as_fast_at_any_frame_rate()
        {
            float at60 = After(60, 0.5f);
            Assert.InRange(After(30, 0.5f), at60 - 0.1f, at60 + 0.1f);
            Assert.InRange(After(144, 0.5f), at60 - 0.1f, at60 + 0.1f);
        }

        [Fact]
        public void At_sixty_frames_it_moves_as_it_did_before() =>
            Assert.InRange(After(60, 1f / 60f), 5.99f, 6.01f);                  // MoveSpeed 0.06 of 100
    }
}
