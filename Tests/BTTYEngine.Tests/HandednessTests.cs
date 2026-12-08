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
    }
}
