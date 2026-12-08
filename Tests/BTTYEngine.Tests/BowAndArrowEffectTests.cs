using System;
using System.IO;
using BTTYEngine.Characters;
using BTTYEngine.Defs;
using BTTYEngine.Osmosis;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>The archer's side of beat 9: the bow's package, the arrow strike that kills, and the captive going limp.</summary>
    public class BowAndArrowEffectTests
    {
        const float Dt = 1f / 60f;

        static string Defs(string rel)
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }

        [Fact]
        public void An_arrow_kills_in_the_head_or_body_and_not_in_a_limb()
        {
            var db = DefinitionDb.LoadFromFiles(Defs("materials.json"), Defs("elements.json"), Defs("rules.json"), Defs("fluids.json"));
            Assert.True(db.Ok, string.Join("\n", db.Diagnostics));
            Assert.True(db.Value.TryStrike("arrow", out var arrow));
            Assert.True(arrow.For(BodyRegion.Head).Kill);
            Assert.True(arrow.For(BodyRegion.Torso).Kill);
            Assert.False(arrow.For(BodyRegion.Arm).Kill);
            Assert.False(arrow.For(BodyRegion.Leg).Kill);
            Assert.True(db.Value.TryStrike("bottle", out var bottle));
            Assert.False(bottle.For(BodyRegion.Head).Kill);
        }

        [Theory]
        [InlineData("neck", BodyRegion.Head)]
        [InlineData("spine", BodyRegion.Torso)]
        [InlineData("hips", BodyRegion.Torso)]
        [InlineData("elbowL", BodyRegion.Arm)]
        [InlineData("shoulderR", BodyRegion.Arm)]
        [InlineData("hipL", BodyRegion.Leg)]
        [InlineData("ankleR", BodyRegion.Leg)]
        public void The_part_hit_says_the_region(string joint, BodyRegion region)
        {
            var rig = CharacterFigureTests.Figure().Rig;
            Assert.Equal(region, HitResponse.RegionOfJoint(rig, rig.IndexOf(joint)));
        }

        [Fact]
        public void The_bow_takes_its_timing_from_its_package_and_looses_once()
        {
            var packages = OsmosisDb.LoadFromFiles(Defs("osmosis/packages.json"));
            Assert.True(packages.Ok, string.Join("\n", packages.Diagnostics));
            Assert.True(packages.Value.TryPackage("weapon.bow.basic", out var package));
            var bow = new BowAction { DrawSeconds = 0f, HoldSeconds = 0f, ArrowSpeed = 0f };
            bow.Configure(package.Params);
            Assert.Equal(package.Params["arrow.speed"], bow.ArrowSpeed);
            Assert.True(bow.Start());
            Assert.False(bow.Start());
            int loosed = 0, at = 0, step = 0;
            while (bow.Busy && step < 600) { step++; if (bow.Update(Dt)) { loosed++; at = step; } }
            Assert.Equal(1, loosed);
            Assert.InRange(at * Dt, bow.DrawSeconds + bow.HoldSeconds - Dt, bow.DrawSeconds + bow.HoldSeconds + 3f * Dt);
            Assert.False(bow.Busy);
        }

        [Fact]
        public void A_held_bow_stays_drawn_until_it_is_let_go()
        {
            var bow = new BowAction();
            bow.Start(); bow.Hold = true;
            for (int i = 0; i < 600; i++) Assert.False(bow.Update(Dt));
            Assert.Equal(BowState.Aimed, bow.State);
            bow.Hold = false;
            Assert.True(bow.Update(Dt));
        }

        [Fact]
        public void A_dead_captives_feet_stay_put_until_the_leg_is_stretched_then_drag()
        {
            var holder = ThrowActionTests.Body(); var captive = ThrowActionTests.Body();
            captive.Position = holder.Position + holder.Forward * 1.2f;
            var hold = new ShieldHold();
            hold.Start(holder, captive);
            for (int i = 0; i < 60; i++) hold.Update(Dt, holder, captive);
            hold.Kill();
            for (int i = 0; i < 60; i++) hold.Update(Dt, holder, captive);
            var f = CharacterFigureTests.Figure();
            int ankle = f.Rig.IndexOf("ankleL"), knee = f.Rig.IndexOf("kneeL"), hip = f.Rig.IndexOf("hipL");
            Vector3 At(int joint) => f.Scratch[joint].Translation;
            float Bend() => Vector3.Dot(Vector3.Normalize(At(knee) - At(hip)), Vector3.Normalize(At(ankle) - At(knee)));      // 1 is straight
            void Pose()
            {
                f.Pose.Reset(); hold.ApplyCaptiveBody(f);
                var root = f.Root(captive.Position, captive.Yaw);
                hold.ApplyCaptiveFeet(f, root, (x, z) => 0f);
                f.Rig.EvaluateJoints(f.Pose, root, f.Scratch);
            }
            Pose();
            var lay = At(ankle); float bentStanding = Bend();
            captive.Position -= Vector3.UnitZ * 0.1f;                  // a small shift: friction holds the foot
            Pose();
            Assert.InRange(Vector3.Distance(At(ankle), lay), 0f, 0.05f);
            for (int i = 0; i < 100; i++) { captive.Position -= Vector3.UnitZ * 0.02f; Pose(); }     // dragged two units back
            Assert.True(At(ankle).Z > At(hip).Z + 0.3f, "the foot trails behind the way they are pulled");
            Assert.True(At(ankle).Z < lay.Z - 1f, "and it does come along");
            Assert.True(Bend() > bentStanding + 0.02f && Bend() > 0.95f, $"the leg straightens: {bentStanding} to {Bend()}");
            Assert.InRange(At(ankle).Y, 0f, f.AnkleRest * f.Scale + 0.08f);
        }

        [Fact]
        public void A_captive_that_dies_goes_limp_in_the_grip_and_release_clears_it()
        {
            var holder = ThrowActionTests.Body(); var captive = ThrowActionTests.Body();
            captive.Position = holder.Position + holder.Forward * 1.2f;
            var hold = new ShieldHold();
            hold.Start(holder, captive);
            for (int i = 0; i < 60; i++) hold.Update(Dt, holder, captive);
            var alive = CharacterFigureTests.Figure(); var dead = CharacterFigureTests.Figure();
            alive.Pose.Reset(); hold.ApplyCaptiveBody(alive);
            hold.Kill();
            for (int i = 0; i < 60; i++) hold.Update(Dt, holder, captive);
            Assert.Equal(1f, hold.Limp, 3);
            Assert.True(hold.Busy);
            dead.Pose.Reset(); hold.ApplyCaptiveBody(dead);
            Assert.True(dead.Pose.RootTranslation.Y < alive.Pose.RootTranslation.Y - 0.5f);
            hold.Release();
            Assert.False(hold.CaptiveDead);
            Assert.Equal(0f, hold.Limp);
        }
    }
}
