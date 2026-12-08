using System;
using System.Collections.Generic;
using BTTYEngine.Characters;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>The pieces of a scripted scene: cues at fixed steps, a script's requests as an intent, and camera shots.</summary>
    public class TimelineTests
    {
        [Fact]
        public void Cues_run_at_their_step_in_the_order_added_and_again_after_a_restart()
        {
            var log = new List<string>();
            var line = new Timeline();
            line.At(2, () => log.Add("b" + line.Step)).At(0, () => log.Add("a" + line.Step)).At(2, () => log.Add("c" + line.Step));
            for (int i = 0; i < 5; i++) line.Advance();
            Assert.Equal(new[] { "a0", "b2", "c2" }, log);
            Assert.True(line.Finished);
            line.Restart(); log.Clear();
            line.Advance();
            Assert.Equal(new[] { "a0" }, log);
        }

        [Fact]
        public void A_script_walks_to_its_point_then_stops_and_presses_once()
        {
            var script = new ScriptedIntent();
            script.WalkTo(0f, 3f, true);
            script.PressThrow();
            var first = script.Read(Vector3.Zero);
            Assert.Equal(new Vector2(0f, 1f), first.Move);
            Assert.True(first.Run && first.ThrowPressed && !first.Steering);
            Assert.False(script.Read(Vector3.Zero).ThrowPressed);
            Assert.Equal(Vector2.Zero, script.Read(new Vector3(0f, 0f, 2.9f)).Move);
            Assert.False(script.Walking);
        }

        [Fact]
        public void A_shot_moves_from_its_start_to_its_end_and_holds_following_the_subject()
        {
            var shot = OrbitShot.Move(2f, 0f, 1f, 0.1f, 0.3f, 10f, 6f, Vector3.Up);
            shot.At(0f, Vector3.Zero, out var yaw, out _, out var distance, out var target);
            Assert.Equal((0f, 10f, Vector3.Up), (yaw, distance, target));
            shot.At(9f, Vector3.One, out yaw, out var pitch, out distance, out target);
            Assert.Equal((1f, 0.3f, 6f, Vector3.One + Vector3.Up), (yaw, pitch, distance, target));
        }

        [Fact]
        public void Running_a_scene_allocates_nothing()
        {
            var line = new Timeline(); var script = new ScriptedIntent(); var shot = OrbitShot.Hold(0f, 0f, 5f, Vector3.Zero);
            Action cue = () => script.WalkTo(5f, 5f);
            for (int i = 0; i < 50; i++) line.At(i * 2, cue);
            line.Advance(); script.Read(Vector3.Zero); line.Restart();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) { line.Advance(); script.Read(Vector3.Zero); shot.At(i, Vector3.Zero, out _, out _, out _, out _); }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
