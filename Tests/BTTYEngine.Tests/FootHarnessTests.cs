using System;
using System.IO;
using System.Linq;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;
using Xunit;
using Xunit.Abstractions;

namespace BTTYEngine.Tests
{
    /// <summary>
    /// Stage S0 of the foot placement plan: the ground probe, a synthetic flight of stairs and the headless harness that measures feet. These tests check the
    /// measuring instrument itself, and pin down how bad "today's" sink-only system is, so every later solver has numbers to beat.
    /// </summary>
    public class FootHarnessTests
    {
        readonly ITestOutputHelper _out;
        public FootHarnessTests(ITestOutputHelper output) { _out = output; }

        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }

        static LocomotionHarness Harness(string rigId)
        {
            var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            r.Value.TryRig(rigId, out var rig);
            var c = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); Assert.True(c.Ok, string.Join("\n", c.Diagnostics));
            Assert.True(c.Value.TryClip("walk", out var walk));
            return new LocomotionHarness(rig, walk);
        }

        /// <summary>A solver that does nothing: the body rides on the ground and the feet are whatever the clip says. The control case.</summary>
        sealed class NullSolver : IFootSolver
        {
            public string Name => "none";
            public float RootHeight(float current, float groundUnderRoot, float dt) => groundUnderRoot;
            public void Apply(Pose pose, in Matrix root, IGroundProbe ground, float scale, Matrix[] scratch) { }
        }

        [Fact]
        public void AStairProfileGivesTheHeightOfTheStepUnderAPoint()
        {
            var up = StairProfile.Up(3f, 0.5f, 1f, 4);
            Assert.Equal(0f, up.HeightAt(0f)); Assert.Equal(0f, up.HeightAt(2.99f));
            Assert.Equal(0.5f, up.HeightAt(3.0f)); Assert.Equal(0.5f, up.HeightAt(3.99f)); Assert.Equal(1.0f, up.HeightAt(4.0f));
            Assert.Equal(2.0f, up.HeightAt(6.5f)); Assert.Equal(2.0f, up.HeightAt(40f));          // the top is flat for ever
            var down = StairProfile.Down(3f, 0.5f, 1f, 4);
            Assert.Equal(2.0f, down.HeightAt(0f)); Assert.Equal(1.5f, down.HeightAt(3.5f)); Assert.Equal(0f, down.HeightAt(7.5f));
            Assert.Equal(4f, up.Length); Assert.Equal(2f, up.TotalRise);
            Assert.Throws<ArgumentException>(() => StairProfile.Up(0f, 0f, 1f, 3));
        }

        [Fact]
        public void TheProbeSearchWindowIgnoresSurfacesAboveAndBelow()
        {
            var up = StairProfile.Up(0f, 0.5f, 1f, 4);
            Assert.True(up.TryGround(2.5f, 0f, 2f, -1f, out var hit)); Assert.Equal(1.5f, hit.Height); Assert.Equal(Vector3.UnitY, hit.Normal);
            Assert.False(up.TryGround(2.5f, 0f, 1.0f, -1f, out _));                              // that step is above the window: a ceiling to this foot
            Assert.False(new FlatGround(-5f).TryGround(0f, 0f, 1f, -1f, out _));                  // a hole far below the foot
            Assert.True(new FlatGround(0.3f).TryGround(9f, 9f, 1f, -1f, out var flat)); Assert.Equal(0.3f, flat.Height);
        }

        [Theory]
        [InlineData("humanoid")]
        [InlineData("child")]
        public void TheWalkClipHasHalfAStancePerFootInOppositePhase(string rigId)
        {
            var c = Harness(rigId).Contacts;
            Assert.InRange(c.PlantedFractionLeft, 0.35f, 0.6f); Assert.InRange(c.PlantedFractionRight, 0.35f, 0.6f);
            Assert.True(c.NaturalSpeed > 0.5f);
            int both = 0, neither = 0;
            for (int i = 0; i < ClipContacts.Samples; i++) { if (c.Left[i] && c.Right[i]) both++; if (!c.Left[i] && !c.Right[i]) neither++; }
            _out.WriteLine($"{rigId}: both feet moving back {both * 100f / ClipContacts.Samples:0}% of the cycle, neither {neither * 100f / ClipContacts.Samples:0}%");
            Assert.True(both < ClipContacts.Samples * 0.1f, "the feet should take turns: " + both);
            // A real walk always has a foot down. The adult clip does not quite: its knee flexion makes both ankles move forward together for about a fifth of the cycle,
            // so contacts derived from foot motion alone are unreliable for it. S1 therefore needs authored contact data and a validator that flags a flight phase.
            Assert.True(neither < ClipContacts.Samples * 0.25f, "too much of the cycle has no foot clearly planted: " + neither);
            if (rigId == "child") Assert.True(neither < ClipContacts.Samples * 0.1f);
        }

        [Fact]
        public void TheChildsClipIsNaturallySlowerThanTheAdultsBecauseItsLegsAreShorter()
        {
            Assert.True(Harness("child").Contacts.NaturalSpeed < Harness("humanoid").Contacts.NaturalSpeed * 0.8f);
        }

        [Fact]
        public void TheHarnessIsDeterministic()
        {
            var h = Harness("humanoid"); var sc = LocomotionHarness.StandardScenarios()[1];
            var a = h.Run(sc, new SinkOnlyFootPlanter(h.Rig)); var b = h.Run(sc, new SinkOnlyFootPlanter(h.Rig));
            Assert.Equal(a.ToString(), b.ToString());
            Assert.Equal(a.TouchdownErrorMax, b.TouchdownErrorMax); Assert.Equal(a.PelvisAccelMax, b.PelvisAccelMax);
        }

        [Fact]
        public void ControlCaseAFootInAClipThatMatchesTheGroundSpeedDoesNotSlideMuch()
        {
            // Checks the drift metric itself: walk on flat ground at exactly the clip's natural speed with no solver at all. The planted foot still moves a little
            // (the clip swings the leg on an arc and its speed is not constant) but nothing like the slide of a mismatched speed.
            var h = Harness("humanoid");
            var matched = h.Run(new FootScenario { Name = "matched", Ground = new FlatGround(0f), StartX = 0f, Speed = h.Contacts.NaturalSpeed, Seconds = 6f }, new NullSolver());
            var fast = h.Run(new FootScenario { Name = "fast", Ground = new FlatGround(0f), StartX = 0f, Speed = h.Contacts.NaturalSpeed * 1.6f, Seconds = 6f }, new NullSolver());
            _out.WriteLine($"matched drift mean {FootReport.Cm(matched.StanceDriftMean):0.0} cm max {FootReport.Cm(matched.StanceDriftMax):0.0}; 1.6x speed mean {FootReport.Cm(fast.StanceDriftMean):0.0} max {FootReport.Cm(fast.StanceDriftMax):0.0}");
            Assert.True(matched.StanceDriftMean < fast.StanceDriftMean * 0.5f);
            Assert.True(matched.Touchdowns >= 8);
        }

        [Theory]
        [InlineData("humanoid")]
        [InlineData("child")]
        public void BaselineTodaysSolverSlidesFloatsAndPopsOnStairsAndNeverStretchesALeg(string rigId)
        {
            var h = Harness(rigId); var solver = new SinkOnlyFootPlanter(h.Rig);
            var reports = h.RunAll(solver);
            _out.WriteLine(LocomotionHarness.Table(reports));
            foreach (var r in reports)
            {
                Assert.True(r.Frames > 100 && r.Touchdowns >= 6, r.Scenario);
                Assert.True(r.BoneStretchMax < 0.01f, $"{r.Scenario}: a leg changed length by {r.BoneStretchMax:P1}");        // true of any sound solver
                Assert.False(float.IsNaN(r.PelvisAccelMax) || float.IsNaN(r.StanceDriftMax));
            }
            // The weaknesses S1 to S3 exist to fix. These are pinned loosely (the real numbers are in the table above) so a later solver can be compared, and so
            // the baseline cannot silently improve or worsen by accident.
            var flat = reports.First(r => r.Scenario == "flat walk"); var down = reports.First(r => r.Scenario.StartsWith("stairs down")); var up = reports.First(r => r.Scenario.StartsWith("stairs up"));
            Assert.True(FootReport.Cm(flat.StanceDriftMean) > 10f, $"planted feet slide on flat ground: {FootReport.Cm(flat.StanceDriftMean):0.0} cm");
            Assert.True(FootReport.Cm(down.FloatPlantedMax) > 15f, $"a foot hangs over the lower step: {FootReport.Cm(down.FloatPlantedMax):0.0} cm");
            Assert.True(down.PelvisAccelMax > 100f && up.PelvisAccelMax > 100f, "the hips pop at every riser");
        }
    }
}
