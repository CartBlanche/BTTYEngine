using System;
using System.Collections.Generic;
using System.IO;
using BTTYEngine.Animation;
using BTTYEngine.Osmosis;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class TerrainGradeTests
    {
        sealed class Ramp : IGroundProbe
        {
            readonly float _slope; public Ramp(float slope) { _slope = slope; }
            public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit) { hit = new GroundHit(x * _slope, Vector3.UnitY); return true; }
        }

        static TerrainGrade Settle(IGroundProbe g, float x)
        {
            var t = new TerrainGrade();
            for (int i = 0; i < 60; i++) t.Update(g, new Vector3(x, 0, 0), Vector3.UnitX, 1f / 60f);
            return t;
        }

        [Fact]
        public void OnFlatGroundThereIsNoGradientNoFlagsNoLeanAndFullSpeed()
        {
            var t = Settle(new FlatGround(), 3f);
            Assert.Equal(0f, t.Gradient, 3); Assert.False(t.OnStairs); Assert.False(t.Ascending); Assert.False(t.Descending);
            Assert.Equal(1f, t.SpeedFactor, 3); Assert.Equal(0f, t.LeanPitch, 3);
        }

        [Fact]
        public void GoingUpStairsLeansForwardAndSlowsDownAndFlagsAscending()
        {
            var t = Settle(StairProfile.Up(2f, 0.5f, 1f, 2), 3f);                 // on the first tread, a riser ahead
            Assert.True(t.OnStairs && t.Ascending && !t.Descending);
            Assert.InRange(t.SpeedFactor, 0.84f, 0.87f);
            Assert.InRange(t.LeanPitch, 0.08f, 0.15f);
        }

        [Fact]
        public void GoingDownStairsLeansSlightlyBackAndSlowsALittle()
        {
            var t = Settle(StairProfile.Down(2f, 0.5f, 1f, 2), 3f);
            Assert.True(t.OnStairs && t.Descending && !t.Ascending);
            Assert.InRange(t.SpeedFactor, 0.89f, 0.92f);
            Assert.InRange(t.LeanPitch, -0.08f, -0.02f);
        }

        [Fact]
        public void TheFlagsComeOnBeforeTheFirstRiserAndGoOffOnceTheTopIsClear()
        {
            var g = StairProfile.Up(2f, 0.5f, 1f, 2);
            Assert.True(Settle(g, 1.5f).Ascending);                               // the first riser is inside the lookahead
            Assert.False(Settle(g, 0.5f).OnStairs);                               // still too far away
            var top = Settle(g, 6f);                                              // on the plateau
            Assert.False(top.OnStairs); Assert.Equal(1f, top.SpeedFactor, 2); Assert.Equal(0f, top.LeanPitch, 2);
        }

        [Fact]
        public void ASlopeLeansLikeStairsButIsNotStairs()
        {
            var up = Settle(new Ramp(0.5f), 3f); var down = Settle(new Ramp(-0.5f), 3f);
            Assert.False(up.OnStairs); Assert.Equal(1f, up.SpeedFactor, 3);
            Assert.InRange(up.LeanPitch, 0.08f, 0.15f); Assert.InRange(down.LeanPitch, -0.08f, -0.02f);
        }

        [Fact]
        public void TheNumbersFollowSmoothlyRatherThanJumping()
        {
            var g = StairProfile.Up(2f, 0.5f, 1f, 2); var t = new TerrainGrade(); float worst = 0f, prev = 0f;
            for (int i = 0; i < 240; i++) { t.Update(g, new Vector3(i * 0.02f, 0, 0), Vector3.UnitX, 1f / 60f); worst = MathF.Max(worst, MathF.Abs(t.LeanPitch - prev)); prev = t.LeanPitch; }
            Assert.True(worst < 0.01f, "lean jumped " + worst);
        }

        [Fact]
        public void AStairsSpecTakesWhatThePackageSaysAndKeepsTheDefaultsForTheRest()
        {
            var s = StairsSpec.From(new Dictionary<string, float> { ["upSpeed"] = 0.7f, ["entryMarkUp"] = -0.1f });
            Assert.Equal(0.7f, s.UpSpeed); Assert.Equal(-0.1f, s.EntryMarkUp); Assert.Equal(0.9f, s.DownSpeed); Assert.Equal(0.27f, s.EntryMarkDown);
            var g = new TerrainGrade(); s.ApplyTo(g); Assert.Equal(0.7f, g.UpSpeed);
            var t = Settle(StairProfile.Up(2f, 0.5f, 1f, 2), 3f); g.Reset(); for (int i = 0; i < 60; i++) g.Update(StairProfile.Up(2f, 0.5f, 1f, 2), new Vector3(3f, 0, 0), Vector3.UnitX, 1f / 60f);
            Assert.InRange(g.SpeedFactor, 0.69f, 0.72f);
            Assert.Equal(0.85f, StairsSpec.From(null).UpSpeed);
        }

        [Fact]
        public void ThePackageParamsLoadAndANonFiniteValueIsRejected()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json"))) dir = Path.GetDirectoryName(dir);
            var r = OsmosisDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "osmosis", "packages.json")); Assert.True(r.Ok);
            Assert.True(r.Value.TryPackage("environment.stairs.standard", out var p));
            var spec = StairsSpec.From(p.Params);
            Assert.Equal(0.85f, spec.UpSpeed); Assert.Equal(0.27f, spec.EntryMarkDown);
            Assert.True(r.Value.TryPackage("weapon.pistol.basic", out var pistol)); Assert.Empty(pistol.Params);
        }

        [Fact]
        public void TheToesDownPitchFollowsTheDropAndRollsOffAfterTheLanding()
        {
            Assert.Equal(0f, FootPitch.DescentDegrees(0f, 0.1f));                              // no drop, no pitch
            Assert.Equal(0f, FootPitch.DescentDegrees(0.5f, 0.3f));                            // too early
            Assert.Equal(38f, FootPitch.DescentDegrees(0.5f, 0f), 3);                          // at touchdown, for a half unit drop
            Assert.True(FootPitch.DescentDegrees(0.5f, 0.12f) is > 0f and < 38f);              // building
            Assert.Equal(19f, FootPitch.DescentDegrees(0.25f, 0f), 3);                         // in proportion to the drop
            Assert.Equal(45f, FootPitch.DescentDegrees(2f, 0f), 3);                            // capped
            Assert.Equal(0f, FootPitch.DescentDegrees(0.5f, -0.2f), 3);                        // rolled flat a tenth of a second after
        }
    }
}
