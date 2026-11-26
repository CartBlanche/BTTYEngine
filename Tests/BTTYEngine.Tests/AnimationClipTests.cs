using System;
using System.IO;
using System.Linq;
using System.Text;
using BTTYEngine.Animation;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class AnimationClipTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }

        static Skeleton Rig()
        {
            var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json"));
            Assert.True(r.Ok); r.Value.TryRig("humanoid", out var s); return s;
        }

        static ClipDb Clips(Skeleton s)
        {
            var r = ClipDb.LoadFromFiles(s, Find("clips/humanoid.clips.json"));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            Assert.Empty(r.Diagnostics);
            return r.Value;
        }

        static LoadResult<ClipDb> Load(Skeleton s, string json) => ClipDb.Load(s, ("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));

        static string OneClip(string body) => "{\"clips\":[{\"id\":\"c\",\"duration\":1," + body + "}]}";
        const float Eps = 1e-3f;
        static void SameRot(Quaternion a, Quaternion b) => Assert.True(Math.Abs(Quaternion.Dot(a, b)) > 1f - Eps, $"{a} vs {b}");

        // ---- loading

        [Fact]
        public void ShippedClipsLoadCleanAndBindToTheRig()
        {
            var s = Rig(); var db = Clips(s);
            Assert.True(db.TryClip("walk", out var walk)); Assert.True(walk.Loop && !walk.Additive);
            Assert.True(db.TryClip("hunch", out var hunch)); Assert.True(hunch.Additive && !hunch.Loop);
            Assert.True(db.TryClip("wave", out _)); Assert.True(db.TryClip("idle", out _));
            Assert.Contains(walk.Tracks, t => t.Joint == s.IndexOf("kneeL"));
        }

        [Theory]
        [InlineData("{ nope", "ANM100")]
        [InlineData("{\"clips\":[{\"duration\":1}]}", "ANM101")]
        [InlineData("{\"clips\":[{\"id\":\"c\",\"duration\":0,\"tracks\":{}}]}", "ANM103")]
        [InlineData("{\"clips\":[{\"id\":\"c\",\"duration\":1,\"tracks\":{\"tail\":[{\"t\":0,\"euler\":[0,0,0]}]}}]}", "ANM104")]
        [InlineData("{\"clips\":[{\"id\":\"c\",\"duration\":1,\"tracks\":{\"neck\":[]}}]}", "ANM105")]
        [InlineData("{\"clips\":[{\"id\":\"c\",\"duration\":1,\"tracks\":{\"neck\":[{\"t\":0,\"euler\":[0,0]}]}}]}", "ANM106")]
        [InlineData("{\"clips\":[{\"id\":\"c\",\"duration\":1,\"tracks\":{\"neck\":[{\"t\":2,\"euler\":[0,0,0]}]}}]}", "ANM107")]
        [InlineData("{\"clips\":[{\"id\":\"c\",\"duration\":1,\"tracks\":{\"neck\":[{\"t\":0.5,\"euler\":[0,0,0]},{\"t\":0.2,\"euler\":[0,0,0]}]}}]}", "ANM108")]
        [InlineData("{\"clips\":[{\"id\":\"c\",\"duration\":1,\"root\":[{\"t\":0,\"pos\":[0,0]}]}]}", "ANM109")]
        public void ReportsErrors(string json, string code)
        {
            var r = Load(Rig(), json);
            Assert.False(r.Ok);
            Assert.Null(r.Value);
            Assert.Contains(r.Diagnostics, d => d.Code == code && d.Severity == Severity.Error);
        }

        [Fact]
        public void DuplicateIdsAndEmptyClipsAndLoopJumpsAreReported()
        {
            var s = Rig();
            var dup = Load(s, "{\"clips\":[{\"id\":\"c\",\"duration\":1,\"root\":[{\"t\":0,\"pos\":[0,0,0]}]},{\"id\":\"c\",\"duration\":1,\"root\":[{\"t\":0,\"pos\":[0,0,0]}]}]}");
            Assert.Contains(dup.Diagnostics, d => d.Code == "ANM102");
            var empty = Load(s, OneClip("\"tracks\":{}"));
            Assert.True(empty.Ok);
            Assert.Contains(empty.Diagnostics, d => d.Code == "ANM111" && d.Severity == Severity.Warning);
            var jump = Load(s, OneClip("\"loop\":true,\"tracks\":{\"neck\":[{\"t\":0,\"euler\":[0,0,0]},{\"t\":1,\"euler\":[30,0,0]}]}"));
            Assert.True(jump.Ok);
            Assert.Contains(jump.Diagnostics, d => d.Code == "ANM110");
        }

        // ---- sampling

        [Fact]
        public void SamplingHitsKeysExactlyAndSlerpsBetweenThem()
        {
            var s = Rig();
            var r = Load(s, OneClip("\"tracks\":{\"neck\":[{\"t\":0,\"euler\":[0,0,0]},{\"t\":1,\"euler\":[90,0,0]}]}"));
            r.Value.TryClip("c", out var clip);
            var pose = s.NewPose(); int neck = s.IndexOf("neck");
            clip.Sample(0f, pose); SameRot(Quaternion.Identity, pose.Rotations[neck]);
            clip.Sample(1f, pose); SameRot(Quaternion.CreateFromYawPitchRoll(0, MathHelper.PiOver2, 0), pose.Rotations[neck]);
            clip.Sample(0.5f, pose); SameRot(Quaternion.CreateFromYawPitchRoll(0, MathHelper.PiOver4, 0), pose.Rotations[neck]);
            clip.Sample(-5f, pose); SameRot(Quaternion.Identity, pose.Rotations[neck]);        // a one-shot clamps
            clip.Sample(9f, pose); SameRot(Quaternion.CreateFromYawPitchRoll(0, MathHelper.PiOver2, 0), pose.Rotations[neck]);
        }

        [Fact]
        public void LoopingClipWrapsSmoothlyAcrossTheSeam()
        {
            var s = Rig(); var db = Clips(s);
            db.TryClip("walk", out var walk);
            var a = s.NewPose(); var b = s.NewPose();
            walk.Sample(0f, a); walk.Sample(walk.Duration, b);
            for (int i = 0; i < s.JointCount; i++) SameRot(a.Rotations[i], b.Rotations[i]);
            walk.Sample(walk.Duration * 3.25f, a); walk.Sample(walk.Duration * 0.25f, b);
            for (int i = 0; i < s.JointCount; i++) SameRot(a.Rotations[i], b.Rotations[i]);
            // And the step either side of the seam is small: no pop.
            var before = s.NewPose(); var after = s.NewPose();
            walk.Sample(walk.Duration - 0.01f, before); walk.Sample(0.01f, after);
            for (int i = 0; i < s.JointCount; i++) Assert.True(Quaternion.Dot(before.Rotations[i], after.Rotations[i]) > 0.999f);
        }

        [Fact]
        public void TheGeneratedWalkHasTheTwoLegsHalfACycleApartAndKneesThatFlexAndFeetThatPitch()
        {
            var s = Rig(); Clips(s).TryClip("walk", out var walk);
            var left = s.NewPose(); var right = s.NewPose();
            float kneeMin = 99f, kneeMax = -99f;
            for (int k = 0; k < 12; k++)
            {
                float t = walk.Duration * k / 12f;
                walk.Sample(t, left); walk.Sample(t + walk.Duration * 0.5f, right);
                // The generator makes the right leg the left leg half a cycle later, for the hip, the knee and the ankle.
                SameRot(left.Rotations[s.IndexOf("hipL")], right.Rotations[s.IndexOf("hipR")]);
                SameRot(left.Rotations[s.IndexOf("kneeL")], right.Rotations[s.IndexOf("kneeR")]);
                SameRot(left.Rotations[s.IndexOf("ankleL")], right.Rotations[s.IndexOf("ankleR")]);
                float knee = 2f * MathF.Asin(Math.Clamp(left.Rotations[s.IndexOf("kneeL")].X, -1f, 1f)); kneeMin = Math.Min(kneeMin, knee); kneeMax = Math.Max(kneeMax, knee);
            }
            Assert.InRange(MathHelper.ToDegrees(kneeMin), 0f, 12f);          // nearly straight at heel strike and in mid-stance
            Assert.InRange(MathHelper.ToDegrees(kneeMax), 40f, 80f);         // well bent in the swing
        }

        [Fact]
        public void SamplingAllocatesNothing()
        {
            var s = Rig(); Clips(s).TryClip("walk", out var walk);
            var pose = s.NewPose();
            for (int i = 0; i < 100; i++) walk.Sample(i * 0.013f, pose);     // warm up
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) walk.Sample(i * 0.013f, pose);
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0L, 1024L);
        }

        // ---- pose operations

        [Fact]
        public void BlendGoesFromAToB()
        {
            var s = Rig(); int neck = s.IndexOf("neck");
            var a = s.NewPose(); var b = s.NewPose(); var r = s.NewPose();
            b.Rotations[neck] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1f); b.RootTranslation = new Vector3(0, 2, 0);
            PoseOps.Blend(a, b, 0f, r); SameRot(Quaternion.Identity, r.Rotations[neck]); Assert.Equal(Vector3.Zero, r.RootTranslation);
            PoseOps.Blend(a, b, 1f, r); SameRot(b.Rotations[neck], r.Rotations[neck]); Assert.Equal(new Vector3(0, 2, 0), r.RootTranslation);
            PoseOps.Blend(a, b, 0.5f, r); SameRot(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f), r.Rotations[neck]); Assert.Equal(new Vector3(0, 1, 0), r.RootTranslation);
        }

        [Fact]
        public void AdditiveKeepsTheBaseAndScalesTheDelta()
        {
            var s = Rig(); int neck = s.IndexOf("neck");
            var baseP = s.NewPose(); baseP.Rotations[neck] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
            var delta = s.NewPose(); delta.Rotations[neck] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f); delta.RootTranslation = new Vector3(0, 0.2f, 0);

            var none = s.NewPose(); none.CopyFrom(baseP); PoseOps.AddAdditive(none, delta, 0f, null);
            SameRot(baseP.Rotations[neck], none.Rotations[neck]); Assert.Equal(Vector3.Zero, none.RootTranslation);

            var identity = s.NewPose(); identity.CopyFrom(baseP); PoseOps.AddAdditive(identity, s.NewPose(), 1f, null);
            SameRot(baseP.Rotations[neck], identity.Rotations[neck]);

            var onRest = s.NewPose(); PoseOps.AddAdditive(onRest, delta, 1f, null);
            SameRot(delta.Rotations[neck], onRest.Rotations[neck]);

            var half = s.NewPose(); PoseOps.AddAdditive(half, delta, 0.5f, null);
            SameRot(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f), half.Rotations[neck]);
            Assert.Equal(new Vector3(0, 0.1f, 0), half.RootTranslation);
        }

        [Fact]
        public void MasksLimitWhereALayerActs()
        {
            var s = Rig();
            var mask = BoneMask.Subtree(s, "shoulderR");
            Assert.Equal(1f, mask.Weights[s.IndexOf("shoulderR")]);
            Assert.Equal(1f, mask.Weights[s.IndexOf("elbowR")]);
            Assert.Equal(0f, mask.Weights[s.IndexOf("shoulderL")]);
            Assert.Equal(0f, mask.Weights[s.IndexOf("hipR")]);
            Assert.Equal(0f, mask.Weights[0]);
            var inv = mask.Inverse();
            Assert.Equal(0f, inv.Weights[s.IndexOf("elbowR")]);
            Assert.Equal(1f, inv.Weights[s.IndexOf("hipR")]);

            var target = s.NewPose(); var layer = s.NewPose();
            for (int i = 0; i < s.JointCount; i++) layer.Rotations[i] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
            PoseOps.Override(target, layer, 1f, mask);
            SameRot(layer.Rotations[0], target.Rotations[s.IndexOf("elbowR")]);
            SameRot(Quaternion.Identity, target.Rotations[s.IndexOf("hipL")]);
        }

        [Fact]
        public void FeatheredMaskBlendsPartWay()
        {
            var s = Rig();
            var mask = BoneMask.Subtree(s, "spine").With(s, "spine", 0.5f);
            var target = s.NewPose(); var layer = s.NewPose();
            layer.Rotations[s.IndexOf("spine")] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1f);
            PoseOps.Override(target, layer, 1f, mask);
            SameRot(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f), target.Rotations[s.IndexOf("spine")]);
        }
    }
}
