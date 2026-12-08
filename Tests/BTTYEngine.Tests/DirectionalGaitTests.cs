using System;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>Facing one way and walking another from the forward walk: reverse for backing away, hips turned for the angles between.</summary>
    public class DirectionalGaitTests
    {
        static DirectionalGait After(float travelDegrees)
        {
            var gait = new DirectionalGait();
            float a = MathHelper.ToRadians(travelDegrees);
            for (int i = 0; i < 60; i++) gait.Update(1f / 60f, 0f, new Vector3(MathF.Sin(a), 0f, MathF.Cos(a)));
            return gait;
        }

        [Theory]
        [InlineData(0f, 1f, 0f)]
        [InlineData(45f, 1f, 45f)]
        [InlineData(-45f, 1f, -45f)]
        [InlineData(180f, -1f, 0f)]
        [InlineData(135f, -1f, -45f)]
        [InlineData(-135f, -1f, 45f)]
        public void Backing_away_reverses_the_walk_and_the_hips_point_along_the_line_of_travel(float travel, float direction, float twist)
        {
            var gait = After(travel);
            Assert.Equal(direction, gait.Direction);
            Assert.Equal(twist, MathHelper.ToDegrees(gait.Twist), 1);
        }

        [Fact]
        public void Standing_still_brings_the_hips_back_to_the_front()
        {
            var gait = After(60f);
            for (int i = 0; i < 60; i++) gait.Update(1f / 60f, 0f, Vector3.Zero);
            Assert.Equal(0f, gait.Twist, 4);
        }

        [Fact]
        public void The_chest_keeps_facing_while_the_hips_turn()
        {
            var figure = CharacterFigureTests.Figure();
            var rig = figure.Rig; int hips = rig.IndexOf("hips"), spine = figure.Spine;
            var root = figure.Root(Vector3.Zero, 0f);
            figure.Pose.Reset();
            rig.EvaluateJoints(figure.Pose, root, figure.Scratch);
            var chest = Vector3.Normalize(figure.Scratch[spine].Backward);
            var gait = After(60f);
            gait.Apply(figure.Pose, hips, spine);
            rig.EvaluateJoints(figure.Pose, root, figure.Scratch);
            Assert.InRange(Vector3.Distance(chest, Vector3.Normalize(figure.Scratch[spine].Backward)), 0f, 0.001f);
            Assert.InRange(Vector3.Distance(chest, Vector3.Normalize(figure.Scratch[hips].Backward)), 0.8f, 2f);
        }

        [Fact]
        public void The_walk_can_be_played_backwards_past_the_start_of_the_clip()
        {
            var figure = CharacterFigureTests.Figure();
            var back = new Pose(figure.Rig.Joints.Count); var wrapped = new Pose(figure.Rig.Joints.Count);
            figure.WalkClip.Sample(-0.2f, back);
            figure.WalkClip.Sample(figure.WalkClip.Duration - 0.2f, wrapped);
            for (int i = 0; i < back.Rotations.Length; i++)
                Assert.InRange(MathF.Abs(Quaternion.Dot(back.Rotations[i], wrapped.Rotations[i])), 0.9999f, 1.0001f);
        }
    }
}
