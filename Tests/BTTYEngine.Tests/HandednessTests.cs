using Microsoft.Xna.Framework;
using BTTYEngine.Characters;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>"Right" is the character's own right: the way a player sees it from behind. Facing +Z in a right handed, Y up world, that is -X.</summary>
    public class HandednessTests
    {
        [Fact]
        public void The_right_hand_and_foot_are_on_the_characters_right()
        {
            var body = ThrowActionTests.Body();                 // facing +Z
            Assert.True(Vector3.Dot(body.Right, Vector3.Cross(body.Forward, Vector3.Up)) > 0.999f);
            var f = CharacterFigureTests.Figure();
            f.Rig.EvaluateJoints(f.Pose, f.Root(Vector3.Zero, 0f), f.Scratch);
            float Rightward(string joint) => Vector3.Dot(f.Scratch[f.Rig.IndexOf(joint)].Translation, body.Right);
            foreach (var part in new[] { "shoulder", "hand", "hip", "ankle" })
            {
                Assert.True(Rightward(part + "R") > 0.05f, part + "R");
                Assert.True(Rightward(part + "L") < -0.05f, part + "L");
            }
        }

        [Fact]
        public void Running_widens_the_arm_swing_and_walking_leaves_it_alone()
        {
            var run = new Animation.RunPosture();
            var pose = new Animation.Pose(1);
            var walking = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
            pose.Rotations[0] = walking;
            run.Swing(pose, 0, -1);
            Assert.Equal(walking, pose.Rotations[0]);
            run.Update(1f, true);
            run.Swing(pose, 0, -1);
            Animation.Euler.XyzFromQuaternion(pose.Rotations[0], out float pitch, out _, out _);
            Assert.Equal(0.3f * run.SwingScale, pitch, 3);
        }
    }
}
