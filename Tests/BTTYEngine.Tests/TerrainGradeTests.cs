using System;
using BTTYEngine.Animation;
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
    }
}
