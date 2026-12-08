using System;
using System.IO;
using BTTYEngine.Animation;
using BTTYEngine.Characters;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class CharacterFigureTests
    {
        const float Scale = 0.22f;      // the demos' world units per rig unit

        internal static CharacterFigure Figure()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "Demos", "Defs", "rigs"))) dir = Path.GetDirectoryName(dir);
            var defs = Path.Combine(dir, "Demos", "Defs");
            var rigs = RigDb.LoadFromFiles(Path.Combine(defs, "rigs", "humanoid.json"));
            Assert.True(rigs.Ok);
            rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Path.Combine(defs, "clips", "humanoid.clips.json"));
            var binds = BindingDb.LoadFromFiles(rig, clips.Value, Path.Combine(defs, "clips", "humanoid.bindings.json"));
            Assert.True(clips.Ok && binds.Ok);
            var figure = new CharacterFigure(rig, clips.Value, binds.Value, Scale);
            figure.Anim.Update(0.1f);
            figure.Anim.Evaluate(figure.Pose);
            return figure;
        }

        static float LowestAnkle(CharacterFigure f, in Matrix root)
        {
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            return Math.Min(f.Scratch[f.Rig.IndexOf("ankleL")].Translation.Y, f.Scratch[f.Rig.IndexOf("ankleR")].Translation.Y);
        }

        [Theory]
        [InlineData(1f, "ankleL", "ankleR")]
        [InlineData(-1f, "ankleR", "ankleL")]
        public void A_standing_throw_steps_with_the_foot_opposite_the_arm(float side, string front, string back)
        {
            var f = Figure();
            var body = ThrowActionTests.Body();
            var root = f.Root(body.Position, body.Yaw);
            float ground = LowestAnkle(f, root) - f.AnkleRest * Scale;
            var frontBefore = f.Scratch[f.Rig.IndexOf(front)].Translation; var backBefore = f.Scratch[f.Rig.IndexOf(back)].Translation;
            var action = new ThrowAction(); action.Start(side);
            for (int i = 0; i < 13; i++) action.Update(1f / 60f, body, null);       // near the release
            action.ApplyStep(f, root, body, (x, z) => ground);
            f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            var forward = body.Forward;
            float stepped = Vector3.Dot(f.Scratch[f.Rig.IndexOf(front)].Translation - frontBefore, forward);
            float stayed = Vector3.Distance(f.Scratch[f.Rig.IndexOf(back)].Translation, backBefore);
            Assert.InRange(stepped, 0.35f, 0.7f);
            Assert.InRange(stayed, 0f, 0.12f);
        }

        [Fact]
        public void Measures_itself_for_the_actions()
        {
            var f = Figure();
            Assert.InRange(f.ShoulderHeight, 1.5f, 2.8f);
            Assert.InRange(f.ArmLength, 0.7f, 1.5f);
            Assert.True(f.AnkleRest > 0f && f.ThighLength > 0f && f.PelvisDrop > 0f);
        }

        [Fact]
        public void Feet_that_would_sink_are_put_on_the_ground()
        {
            var f = Figure();
            var root = f.Root(new Vector3(0f, 1f, 0f), 0.4f);
            float ground = 1.3f;        // a step up under the feet
            f.PlantFeet(root, (x, z) => ground);
            Assert.True(LowestAnkle(f, root) >= ground + f.AnkleRest * Scale - 0.03f);
        }

        [Fact]
        public void A_held_thing_rides_in_front_of_the_chest()
        {
            var f = Figure();
            var root = f.Root(Vector3.Zero, 0f);
            var at = f.HeldFrame(root, f.ReadyCells(null), 0f).Translation;
            Assert.True(at.Z > 0.2f && at.Y > 1f, at.ToString());
        }

        [Fact]
        public void Placing_the_feet_does_not_allocate()
        {
            var f = Figure();
            var root = f.Root(Vector3.Zero, 0f);
            Func<float, float, float> ground = (x, z) => x > 0f ? 0.3f : 0f;
            void Once()
            {
                f.Anim.Evaluate(f.Pose);
                f.PlantFeet(root, ground);
                f.ToesFirstLanding(root, ground, new Vector3(0f, 0f, 2f));
            }
            for (int i = 0; i < 200; i++) Once();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) Once();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
