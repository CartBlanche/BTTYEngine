using System;
using BTTYDemoHost;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Xunit;

namespace BTTYEngine.Tests
{
    public class HeroControlsTests
    {
        static DeviceState Keyed(params Keys[] keys) => new DeviceState(new KeyboardState(keys), default, default);
        static DeviceState Padded(Vector2 left = default, Vector2 right = default, float rt = 0f, Buttons buttons = 0) =>
            new DeviceState(default, default, new GamePadState(left, right, 0f, rt, buttons));
        static DeviceState Clicked() =>
            new DeviceState(default, new MouseState(0, 0, 0, ButtonState.Pressed, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released), default);

        static void Near(Vector2 expected, Vector2 actual)
        {
            Assert.Equal(expected.X, actual.X, 4);
            Assert.Equal(expected.Y, actual.Y, 4);
        }

        // With the camera yaw at 0 the camera looks down -Z: forward is (0,-1) and right is (1,0).
        [Fact]
        public void Movement_is_relative_to_the_camera_from_keys_or_stick()
        {
            Near(new Vector2(0f, -1f), HeroControls.Read(Keyed(Keys.W), default, 0f).Move);
            Near(new Vector2(1f, 0f), HeroControls.Read(Keyed(Keys.D), default, 0f).Move);
            Near(new Vector2(0f, -1f), HeroControls.Read(Padded(left: new Vector2(0f, 1f)), default, 0f).Move);
            Near(new Vector2(-1f, 0f), HeroControls.Read(Padded(left: new Vector2(0f, 1f)), default, MathF.PI / 2).Move);
            Assert.True(HeroControls.Read(Padded(left: new Vector2(0f, 1f)), default, 0f).Steering);
        }

        [Fact]
        public void Opposite_keys_still_count_as_steering()
        {
            var intent = HeroControls.Read(Keyed(Keys.W, Keys.S), default, 0f);
            Assert.Equal(Vector2.Zero, intent.Move);
            Assert.True(intent.Steering);
        }

        [Fact]
        public void A_resting_stick_does_nothing()
        {
            var intent = HeroControls.Read(Padded(new Vector2(0.1f, 0.1f), new Vector2(0.1f, 0f)), default, 0f);
            Assert.Equal(Vector2.Zero, intent.Move);
            Assert.False(intent.Steering);
            Assert.NotEqual(AimKind.Stick, intent.Aim);
        }

        [Fact]
        public void Pad_X_interacts_and_the_right_trigger_throws_once_per_press()
        {
            var x = Padded(buttons: Buttons.X);
            Assert.True(HeroControls.Read(x, default, 0f).InteractPressed);
            Assert.False(HeroControls.Read(x, x, 0f).InteractPressed);
            var pulled = Padded(rt: 0.9f);
            Assert.True(HeroControls.Read(pulled, Padded(rt: 0.2f), 0f).ThrowPressed);
            Assert.False(HeroControls.Read(pulled, pulled, 0f).ThrowPressed);
            Assert.True(HeroControls.Read(pulled, pulled, 0f).Throw);
        }

        [Fact]
        public void The_right_stick_aims_and_a_pad_action_without_it_ignores_the_mouse()
        {
            var aimed = HeroControls.Read(Padded(right: new Vector2(1f, 0f), rt: 1f), default, 0f);
            Assert.Equal(AimKind.Stick, aimed.Aim);
            Near(new Vector2(1f, 0f), aimed.AimStick);
            Assert.Equal(AimKind.None, HeroControls.Read(Padded(rt: 1f), default, 0f).Aim);
            Assert.Equal(AimKind.Pointer, HeroControls.Read(Clicked(), default, 0f).Aim);
        }

        [Fact]
        public void A_click_is_a_new_use_even_with_space_already_down()
        {
            var space = Keyed(Keys.Space);
            var both = new DeviceState(space.Keys, Clicked().Mouse, default);
            Assert.True(HeroControls.Read(both, space, 0f).UsePressed);
        }

        [Fact]
        public void Reading_does_not_allocate()
        {
            var now = Padded(new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), 1f, Buttons.X); var before = Keyed(Keys.W);
            HeroControls.Read(now, before, 1f);
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) { HeroControls.Read(now, before, 1f); HeroControls.Read(before, now, 1f); }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
        }
    }
}
