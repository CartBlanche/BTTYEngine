using System;
using System.IO;
using System.Linq;
using BTTYEngine.Animation;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class AnimatorTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }

        static (Skeleton rig, ClipDb clips) Setup()
        {
            var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json")); r.Value.TryRig("humanoid", out var rig);
            var c = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json"));
            Assert.True(c.Ok, string.Join("\n", c.Diagnostics));
            return (rig, c.Value);
        }

        static AnimationClip Clip(ClipDb db, string id) { Assert.True(db.TryClip(id, out var c)); return c; }
        static void SameRot(Quaternion a, Quaternion b) => Assert.True(Math.Abs(Quaternion.Dot(a, b)) > 0.9999f, $"{a} vs {b}");

        static Animator Walker(Skeleton rig, ClipDb db)
        {
            var a = new Animator(rig);
            a.Add(new AnimLayer("walk", new ClipSource(Clip(db, "walk")), LayerMode.Override) { DrivesPhase = true });
            return a;
        }

        [Fact]
        public void ASingleOverrideLayerReproducesItsClip()
        {
            var (rig, db) = Setup();
            var anim = Walker(rig, db); var pose = rig.NewPose(); var direct = rig.NewPose();
            for (int i = 0; i < 40; i++)
            {
                anim.Update(1f / 30f); anim.Evaluate(pose);
                Clip(db, "walk").Sample(anim.Layers[0].Time, direct);
                for (int j = 0; j < rig.JointCount; j++) SameRot(direct.Rotations[j], pose.Rotations[j]);
            }
        }

        [Fact]
        public void PhaseFollowsTheLocomotionLayer()
        {
            var (rig, db) = Setup();
            var anim = Walker(rig, db);
            float duration = Clip(db, "walk").Duration;
            anim.Update(duration * 0.25f); Assert.Equal(0.25f, anim.Phase, 3);
            anim.Update(duration * 0.5f); Assert.Equal(0.75f, anim.Phase, 3);
            anim.Update(duration * 0.5f); Assert.Equal(0.25f, anim.Phase, 3);       // wraps
        }

        [Fact]
        public void LayerWeightsEaseInOverTheBlendTimeAndNeverPop()
        {
            var (rig, db) = Setup();
            var anim = new Animator(rig);
            var layer = anim.Add(new AnimLayer("wave", new ClipSource(Clip(db, "wave")), LayerMode.Override, null, enabled: false) { BlendSeconds = 0.5f });
            Assert.Equal(0f, layer.Weight);
            layer.Enabled = true;
            float last = 0f;
            for (int i = 0; i < 15; i++)
            {
                anim.Update(1f / 30f);
                Assert.True(layer.Weight >= last && layer.Weight - last < 0.1f, $"step {layer.Weight - last}");
                last = layer.Weight;
            }
            Assert.Equal(1f, layer.Weight, 3);                                       // 15 steps of 1/30 s is exactly the 0.5 s blend
            layer.Enabled = false;
            for (int i = 0; i < 15; i++) anim.Update(1f / 30f);
            Assert.Equal(0f, layer.Weight, 3);
        }

        [Fact]
        public void AMaskedWaveLeavesTheWalkingLegsExactlyAsTheyWere()
        {
            var (rig, db) = Setup();
            var walkOnly = Walker(rig, db);
            var withWave = Walker(rig, db);
            withWave.Add(new AnimLayer("wave", new ClipSource(Clip(db, "wave")), LayerMode.Override, BoneMask.Subtree(rig, "shoulderR")));
            var a = rig.NewPose(); var b = rig.NewPose();
            for (int i = 0; i < 50; i++)
            {
                walkOnly.Update(1f / 30f); withWave.Update(1f / 30f);
                walkOnly.Evaluate(a); withWave.Evaluate(b);
                foreach (var name in new[] { "hips", "hipL", "hipR", "kneeL", "kneeR", "ankleL", "ankleR", "spine", "neck", "shoulderL", "elbowL" })
                    SameRot(a.Rotations[rig.IndexOf(name)], b.Rotations[rig.IndexOf(name)]);
            }
            // while the right arm is doing something different
            Assert.True(Quaternion.Dot(a.Rotations[rig.IndexOf("shoulderR")], b.Rotations[rig.IndexOf("shoulderR")]) < 0.9f);
        }

        [Fact]
        public void LimpTakesBackTheInjuredLegsSwingAndLeavesTheOtherAlone()
        {
            var (rig, db) = Setup();
            var plain = Walker(rig, db);
            var limping = Walker(rig, db);
            limping.Add(new AnimLayer("limp", new LimpModifier(rig) { Left = true, Severity = 0.8f }, LayerMode.Additive));
            var a = rig.NewPose(); var b = rig.NewPose();
            float swingPlain = 0, swingLimp = 0, swingRightPlain = 0, swingRightLimp = 0;
            for (int i = 0; i < 60; i++)
            {
                plain.Update(1f / 30f); limping.Update(1f / 30f);
                plain.Evaluate(a); limping.Evaluate(b);
                swingPlain = Math.Max(swingPlain, AngleX(a.Rotations[rig.IndexOf("hipL")])); swingLimp = Math.Max(swingLimp, AngleX(b.Rotations[rig.IndexOf("hipL")]));
                swingRightPlain = Math.Max(swingRightPlain, AngleX(a.Rotations[rig.IndexOf("hipR")])); swingRightLimp = Math.Max(swingRightLimp, AngleX(b.Rotations[rig.IndexOf("hipR")]));
            }
            Assert.True(swingLimp < swingPlain * 0.65f, $"limp {swingLimp} plain {swingPlain}");
            Assert.True(Math.Abs(swingRightLimp - swingRightPlain) < 0.02f, "the good leg keeps its full swing");
            Assert.True(b.RootTranslation.Y < 0f || limping.Layers[1].Weight > 0f);
        }

        static float AngleX(Quaternion q) { q.Normalize(); return 2f * MathF.Asin(Math.Clamp(Math.Abs(q.X), 0f, 1f)); }

        [Fact]
        public void LimpDipsTheHipWhileTheInjuredLegTakesWeight()
        {
            var (rig, db) = Setup();
            var anim = Walker(rig, db);
            anim.Add(new AnimLayer("limp", new LimpModifier(rig) { Left = true, Severity = 1f }, LayerMode.Additive));
            var pose = rig.NewPose();
            float lowest = 0f, highest = 0f;
            for (int i = 0; i < 60; i++) { anim.Update(1f / 30f); anim.Evaluate(pose); lowest = Math.Min(lowest, pose.RootTranslation.Y); highest = Math.Max(highest, pose.RootTranslation.Y); }
            Assert.True(lowest < -0.05f, $"lowest {lowest}");
        }

        [Fact]
        public void ShiverAndBreathingAreSmallAndScaleWithTheirWeight()
        {
            var (rig, _) = Setup();
            foreach (IPoseSource src in new IPoseSource[] { new ShiverModifier(rig), new BreathingModifier(rig) })
            {
                var anim = new Animator(rig);
                var layer = anim.Add(new AnimLayer("m", src, LayerMode.Additive, null, enabled: true, weight: 1f));
                var pose = rig.NewPose(); float full = 0f;
                for (int i = 0; i < 90; i++)
                {
                    anim.Update(1f / 60f); anim.Evaluate(pose);
                    for (int j = 0; j < rig.JointCount; j++) full = Math.Max(full, 2f * MathF.Acos(Math.Clamp(Math.Abs(pose.Rotations[j].W), 0f, 1f)));
                }
                Assert.InRange(full, 0.005f, 0.2f);

                var half = new Animator(rig); half.Add(new AnimLayer("m", src, LayerMode.Additive, null, true, 0.5f));
                var hp = rig.NewPose(); float halfMax = 0f;
                for (int i = 0; i < 90; i++)
                {
                    half.Update(1f / 60f); half.Evaluate(hp);
                    for (int j = 0; j < rig.JointCount; j++) halfMax = Math.Max(halfMax, 2f * MathF.Acos(Math.Clamp(Math.Abs(hp.Rotations[j].W), 0f, 1f)));
                }
                Assert.True(halfMax < full * 0.75f && halfMax > full * 0.25f, $"half {halfMax} full {full}");
            }
        }

        [Fact]
        public void AdditiveClipHunchesAnyBaseMotion()
        {
            var (rig, db) = Setup();
            var anim = Walker(rig, db);
            anim.Add(new AnimLayer("hunch", new ClipSource(Clip(db, "hunch")), LayerMode.Additive));
            var plain = Walker(rig, db);
            var a = rig.NewPose(); var b = rig.NewPose();
            plain.Update(0.3f); anim.Update(0.3f); plain.Evaluate(a); anim.Evaluate(b);
            int spine = rig.IndexOf("spine");
            Assert.True(Quaternion.Dot(a.Rotations[spine], b.Rotations[spine]) < 0.999f);
            // the stoop is the extra spine pitch of 14 degrees on top of the walk's twist
            var extra = Quaternion.Concatenate(Quaternion.Inverse(a.Rotations[spine]), b.Rotations[spine]);
            SameRot(Quaternion.CreateFromYawPitchRoll(0, MathHelper.ToRadians(14), 0), extra);
        }

        [Fact]
        public void StackedLayersAreDeterministicAndOrderOfUpdatesDoesNotDrift()
        {
            ulong Run()
            {
                var (rig, db) = Setup();
                var anim = Walker(rig, db);
                anim.Add(new AnimLayer("wave", new ClipSource(Clip(db, "wave")), LayerMode.Override, BoneMask.Subtree(rig, "shoulderR"), enabled: true, weight: 0.8f));
                anim.Add(new AnimLayer("limp", new LimpModifier(rig), LayerMode.Additive));
                anim.Add(new AnimLayer("shiver", new ShiverModifier(rig), LayerMode.Additive, null, true, 0.5f));
                anim.Add(new AnimLayer("breath", new BreathingModifier(rig), LayerMode.Additive));
                var pose = rig.NewPose(); var h = SimHash.Create();
                for (int i = 0; i < 300; i++)
                {
                    anim.Update(1f / 60f); anim.Evaluate(pose);
                    foreach (var q in pose.Rotations) { h.Add(q.X); h.Add(q.Y); h.Add(q.Z); h.Add(q.W); }
                    h.Add(pose.RootTranslation.Y);
                }
                return h.Value;
            }
            Assert.Equal(Run(), Run());
        }

        [Fact]
        public void EvaluateAllocatesNothingInSteadyState()
        {
            var (rig, db) = Setup();
            var anim = Walker(rig, db);
            anim.Add(new AnimLayer("wave", new ClipSource(Clip(db, "wave")), LayerMode.Override, BoneMask.Subtree(rig, "shoulderR")));
            anim.Add(new AnimLayer("limp", new LimpModifier(rig), LayerMode.Additive));
            anim.Add(new AnimLayer("shiver", new ShiverModifier(rig), LayerMode.Additive));
            var pose = rig.NewPose();
            for (int i = 0; i < 200; i++) { anim.Update(1f / 60f); anim.Evaluate(pose); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++) { anim.Update(1f / 60f); anim.Evaluate(pose); }
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0L, 4096L);
        }

        [Fact]
        public void AnimatedPosesStillKeepEveryBoneTheSameLength()
        {
            var (rig, db) = Setup();
            var anim = Walker(rig, db);
            anim.Add(new AnimLayer("limp", new LimpModifier(rig), LayerMode.Additive));
            anim.Add(new AnimLayer("shiver", new ShiverModifier(rig), LayerMode.Additive));
            var pose = rig.NewPose(); var j = new Matrix[rig.JointCount]; var p = new Matrix[rig.Parts.Count];
            for (int t = 0; t < 120; t++)
            {
                anim.Update(1f / 60f); anim.Evaluate(pose);
                rig.Evaluate(pose, Matrix.Identity, j, p);
                for (int i = 1; i < rig.JointCount; i++)
                    Assert.True(Math.Abs(rig.Joints[i].Offset.Length() - Vector3.Distance(j[i].Translation, j[rig.Joints[i].Parent].Translation)) < 1e-3f);
            }
        }
    }
}
