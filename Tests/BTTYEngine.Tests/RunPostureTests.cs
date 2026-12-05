using System;
using System.IO;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class RunPostureTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }

        sealed class NullSolver : IFootSolver
        {
            public string Name => "none"; public bool WantsSpeedMatch => false; public void Reset() { }
            public float RootHeight(float current, float groundUnderRoot, float dt) => groundUnderRoot;
            public void Apply(Pose pose, in FootFrame frame, Matrix[] scratch) { }
        }

        [Fact]
        public void WalkingIsExactlyUntouched()
        {
            var r = new RunPosture();
            Assert.Equal(1f, r.Scale); Assert.False(r.Running);
            r.Update(1f, false); Assert.Equal(0f, r.Weight);
            var rig = Rig();
            var pose = rig.NewPose(); var copy = rig.NewPose();
            r.Apply(pose, rig.IndexOf("spine"), rig.IndexOf("elbowL"), rig.IndexOf("elbowR"));
            for (int i = 0; i < pose.Rotations.Length; i++) Assert.Equal(copy.Rotations[i], pose.Rotations[i]);
        }

        [Fact]
        public void RunningEasesInAndOutAndScalesSpeedAndRate()
        {
            var r = new RunPosture { Factor = 2f, EaseSeconds = 0.5f };
            r.Update(0.25f, true); Assert.Equal(0.5f, r.Weight, 3); Assert.Equal(1.5f, r.Scale, 3);
            r.Update(1f, true); Assert.Equal(1f, r.Weight); Assert.Equal(2f, r.Scale);
            r.Update(0.25f, false); Assert.Equal(0.5f, r.Weight, 3);
            r.Update(1f, false); Assert.False(r.Running); Assert.Equal(1f, r.Scale);
        }

        [Fact]
        public void RunningLeansTheSpineAndBendsTheElbowsUnlessTheHandsAreFull()
        {
            var rig = Rig(); int sp = rig.IndexOf("spine"), el = rig.IndexOf("elbowL"), er = rig.IndexOf("elbowR");
            var r = new RunPosture(); r.Update(10f, true);
            var free = rig.NewPose(); r.Apply(free, sp, el, er, true);
            var held = rig.NewPose(); r.Apply(held, sp, el, er, false);
            float Pitch(Quaternion q) { var f = Vector3.Transform(Vector3.UnitZ, q); return MathF.Atan2(-f.Y, f.Z); }
            Assert.True(Math.Abs(Pitch(free.Rotations[sp]) - r.Lean) < 0.01f || Math.Abs(Pitch(free.Rotations[sp]) + r.Lean) < 0.01f);
            Assert.NotEqual(Quaternion.Identity, free.Rotations[el]);
            Assert.Equal(Quaternion.Identity, held.Rotations[el]);                 // a held item poses the arms
            Assert.NotEqual(Quaternion.Identity, held.Rotations[sp]);              // but the lean is still there
        }

        [Theory]
        [InlineData("humanoid")]
        [InlineData("child")]
        public void TheFeetStandStillWhenTheClipRateAndTheGroundSpeedRiseTogether(string rigId)
        {
            var rig = Rig(rigId);
            var c = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")); Assert.True(c.Ok);
            Assert.True(c.Value.TryClip("walk", out var walk));
            var h = new LocomotionHarness(rig, walk);
            var walkRep = h.Run(new FootScenario { Name = "walk", Ground = new FlatGround(0f), StartX = 0f, Speed = h.Contacts.NaturalSpeed, Seconds = 6f }, new NullSolver());
            float f = 1.8f;
            var runRep = h.Run(new FootScenario { Name = "run", Ground = new FlatGround(0f), StartX = 0f, Speed = h.Contacts.NaturalSpeed * f, TimeScale = f, Seconds = 6f }, new NullSolver());
            var wrongRep = h.Run(new FootScenario { Name = "wrong", Ground = new FlatGround(0f), StartX = 0f, Speed = h.Contacts.NaturalSpeed * f, Seconds = 6f }, new NullSolver());
            Assert.True(runRep.StanceDriftMean < walkRep.StanceDriftMean * 1.5f + 0.01f, $"run drift {runRep.StanceDriftMean} walk {walkRep.StanceDriftMean}");
            Assert.True(wrongRep.StanceDriftMean > runRep.StanceDriftMean * 3f);   // speed without the rate slides, so the rate is what matters
        }

        static Skeleton Rig(string id = "humanoid")
        {
            var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); Assert.True(r.Ok);
            r.Value.TryRig(id, out var rig); return rig;
        }
    }
}
