using System;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace BTTYDemoHost
{
    /// <summary>The devices as they were at one moment.</summary>
    public readonly struct DeviceState
    {
        public readonly KeyboardState Keys;
        public readonly MouseState Mouse;
        public readonly GamePadState Pad;
        public DeviceState(KeyboardState keys, MouseState mouse, GamePadState pad) { Keys = keys; Mouse = mouse; Pad = pad; }
        public static DeviceState Capture() => new DeviceState(Keyboard.GetState(), Microsoft.Xna.Framework.Input.Mouse.GetState(), GamePad.GetState(PlayerIndex.One));
    }

    /// <summary>
    /// The demos' keys, mouse and game pad turned into a <see cref="CharacterIntent"/>. Movement and the right stick are relative to the camera.
    /// Keys: WASD move, Shift run, F interact, G drop, R reload, Space or left click use, T or right click throw.
    /// Pad: left stick move, left shoulder run, X interact, B drop, Y reload, right shoulder use, right trigger throw, right stick aim.
    /// </summary>
    public static class HeroControls
    {
        public const float StickDeadzone = 0.25f;
        public const float TriggerThreshold = 0.5f;

        public static CharacterIntent Read(in DeviceState now, in DeviceState before, float cameraYaw)
        {
            var fwd = new Vector2(-MathF.Sin(cameraYaw), -MathF.Cos(cameraYaw));
            var right = new Vector2(-fwd.Y, fwd.X);
            var k = now.Keys; var pad = now.Pad;
            var intent = new CharacterIntent();

            bool keyMove = k.IsKeyDown(Keys.W) || k.IsKeyDown(Keys.A) || k.IsKeyDown(Keys.S) || k.IsKeyDown(Keys.D);
            var move = Vector2.Zero;
            if (k.IsKeyDown(Keys.W)) move += fwd; if (k.IsKeyDown(Keys.S)) move -= fwd;
            if (k.IsKeyDown(Keys.D)) move += right; if (k.IsKeyDown(Keys.A)) move -= right;
            var left = pad.ThumbSticks.Left;
            bool stickMove = left.Length() > StickDeadzone;
            if (!keyMove && stickMove) move = right * left.X + fwd * left.Y;     // direction only: the walk has one speed
            intent.Move = move;
            intent.Steering = keyMove || stickMove;

            intent.Run = k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift) || pad.IsButtonDown(Buttons.LeftShoulder);
            intent.InteractPressed = Pressed(now, before, Keys.F) || Pressed(now, before, Buttons.X);
            intent.DropPressed = Pressed(now, before, Keys.G) || Pressed(now, before, Buttons.B);
            intent.ReloadPressed = Pressed(now, before, Keys.R) || Pressed(now, before, Buttons.Y);

            bool leftClick = now.Mouse.LeftButton == ButtonState.Pressed, rightClick = now.Mouse.RightButton == ButtonState.Pressed;
            bool padUse = pad.IsButtonDown(Buttons.RightShoulder);
            bool padThrow = pad.Triggers.Right > TriggerThreshold;
            intent.Use = k.IsKeyDown(Keys.Space) || leftClick || padUse;
            intent.UsePressed = Pressed(now, before, Keys.Space) || (leftClick && before.Mouse.LeftButton == ButtonState.Released) || Pressed(now, before, Buttons.RightShoulder);
            intent.Throw = k.IsKeyDown(Keys.T) || rightClick || padThrow;
            intent.ThrowPressed = Pressed(now, before, Keys.T) || (rightClick && before.Mouse.RightButton == ButtonState.Released) || (padThrow && before.Pad.Triggers.Right <= TriggerThreshold);

            // The right stick aims when it is pushed. A pad button with the stick at rest means straight ahead, not wherever the mouse happens to be.
            var aim = pad.ThumbSticks.Right;
            if (aim.Length() > StickDeadzone)
            {
                intent.Aim = AimKind.Stick;
                var world = right * aim.X + fwd * aim.Y;
                float length = world.Length();
                intent.AimStick = length > 1f ? world / length : world;
            }
            else intent.Aim = (padUse || padThrow) && !(k.IsKeyDown(Keys.Space) || k.IsKeyDown(Keys.T) || leftClick || rightClick) ? AimKind.None : AimKind.Pointer;
            return intent;
        }

        static bool Pressed(in DeviceState now, in DeviceState before, Keys key) => now.Keys.IsKeyDown(key) && !before.Keys.IsKeyDown(key);
        static bool Pressed(in DeviceState now, in DeviceState before, Buttons button) => now.Pad.IsButtonDown(button) && !before.Pad.IsButtonDown(button);
    }
}
