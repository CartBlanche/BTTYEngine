using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYEngine.Animation;
using BTTYEngine.Diagnostics;
using BTTYEngine.Osmosis;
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

namespace BTTYEngine.Tests
{
    public class ModifierPresetTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }

        static Skeleton Rig() { var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json")); r.Value.TryRig("humanoid", out var s); return s; }
        static ModifierDb Presets(Skeleton s) { var r = ModifierDb.LoadFromFiles(s, Find("clips/humanoid.modifiers.json")); Assert.True(r.Ok, string.Join("\n", r.Diagnostics)); return r.Value; }
        static Microsoft.Xna.Framework.Quaternion Q(float p, float y, float r) => Microsoft.Xna.Framework.Quaternion.CreateFromYawPitchRoll(y, p, r);

        static float MaxAngle(Skeleton rig, TremorModifier m, float seconds, string joint)
        {
            var pose = rig.NewPose(); float max = 0f; int j = rig.IndexOf(joint);
            for (float t = 0; t < seconds; t += 1f / 60f)
            {
                m.Evaluate(t, 0f, pose);
                max = Math.Max(max, 2f * MathF.Acos(Math.Clamp(Math.Abs(pose.Rotations[j].W), 0f, 1f)));
            }
            return max;
        }

        [Fact]
        public void ShippedPresetsLoadCleanAndBindToTheRig()
        {
            var rig = Rig(); var db = Presets(rig);
            Assert.NotEmpty(db.Profiles);                                  // whatever the file defines loads clean and binds to the rig (the file is free to change)
            foreach (var p in db.Profiles) Assert.True(db.TryProfile(p.Id, out _), p.Id);
        }

        [Theory]
        [InlineData("{ nope", "ANM200")]
        [InlineData("{\"modifiers\":[{\"hertz\":1}]}", "ANM201")]
        [InlineData("{\"modifiers\":[{\"id\":\"a\",\"hertz\":0,\"joints\":{\"neck\":{}}}]}", "ANM203")]
        [InlineData("{\"modifiers\":[{\"id\":\"a\",\"amplitude\":2,\"joints\":{\"neck\":{}}}]}", "ANM204")]
        [InlineData("{\"modifiers\":[{\"id\":\"a\",\"irregularity\":-1,\"joints\":{\"neck\":{}}}]}", "ANM205")]
        [InlineData("{\"modifiers\":[{\"id\":\"a\",\"joints\":{\"tail\":{}}}]}", "ANM206")]
        [InlineData("{\"modifiers\":[{\"id\":\"a\",\"joints\":{\"neck\":{\"weight\":5}}}]}", "ANM207")]
        [InlineData("{\"modifiers\":[{\"id\":\"a\",\"joints\":{\"neck\":{\"axes\":[1,1]}}}]}", "ANM208")]
        [InlineData("{\"modifiers\":[{\"id\":\"a\",\"bias\":{\"neck\":[1,2]}}]}", "ANM209")]
        public void ReportsErrors(string json, string code)
        {
            var r = ModifierDb.Load(Rig(), ("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json))));
            Assert.False(r.Ok); Assert.Null(r.Value);
            Assert.Contains(r.Diagnostics, d => d.Code == code);
        }

        [Fact]
        public void DuplicateIdAndEmptyPresetAreReported()
        {
            var rig = Rig();
            var dup = ModifierDb.Load(rig, ("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"modifiers\":[{\"id\":\"a\",\"rootBob\":1},{\"id\":\"a\",\"rootBob\":1}]}"))));
            Assert.Contains(dup.Diagnostics, d => d.Code == "ANM202");
            var empty = ModifierDb.Load(rig, ("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"modifiers\":[{\"id\":\"a\"}]}"))));
            Assert.True(empty.Ok);
            Assert.Contains(empty.Diagnostics, d => d.Code == "ANM210" && d.Severity == Severity.Warning);
        }

        [Fact]
        public void TheKnobsChangeHowMuchAndHowFastAJointMoves()
        {
            var rig = Rig(); var db = Presets(rig);
            var calm = db.Create(rig, "drunk"); calm.Amplitude = 0.04f;
            var wild = db.Create(rig, "drunk"); wild.Amplitude = 0.20f;
            Assert.True(MaxAngle(rig, wild, 8f, "spine") > MaxAngle(rig, calm, 8f, "spine") * 2.5f);

            // A higher frequency crosses zero more often over the same time.
            int Crossings(float hertz)
            {
                var m = db.Create(rig, "shiver"); m.Hertz = hertz; m.Irregularity = 0f;
                var pose = rig.NewPose(); int n = 0; float last = 0; int j = rig.IndexOf("shoulderL");
                for (float t = 0; t < 4f; t += 1f / 240f)
                {
                    m.Evaluate(t, 0f, pose);
                    float v = pose.Rotations[j].Z;
                    if (last != 0 && Math.Sign(v) != Math.Sign(last) && v != 0) n++;
                    if (v != 0) last = v;
                }
                return n;
            }
            Assert.True(Crossings(10f) > Crossings(3f) * 2);
        }

        [Fact]
        public void IrregularityMakesItWanderAndZeroIsAPureRegularWave()
        {
            var rig = Rig(); var db = Presets(rig);
            float Peak(float irr, float from)
            {
                var m = db.Create(rig, "shiver"); m.Irregularity = irr; var pose = rig.NewPose(); int j = rig.IndexOf("shoulderL"); float peak = 0;
                for (float t = from; t < from + 1f; t += 1f / 240f) { m.Evaluate(t, 0f, pose); peak = Math.Max(peak, Math.Abs(pose.Rotations[j].Z)); }
                return peak;
            }
            Assert.True(Math.Abs(Peak(0f, 0f) - Peak(0f, 7f)) < 0.003f, "a regular wave has the same peak every second");
            float a = Peak(1f, 0f), b = Peak(1f, 7f), c = Peak(1f, 15f);
            Assert.True(Math.Max(a, Math.Max(b, c)) - Math.Min(a, Math.Min(b, c)) > 0.002f, "an irregular one does not");
        }

        [Fact]
        public void ZombieBiasHoldsTheArmsForwardAndTheBodyStooped()
        {
            var rig = Rig(); var db = Presets(rig);
            var anim = new Animator(rig);
            anim.Add(new AnimLayer("zombie", db.Create(rig, "zombie"), LayerMode.Additive));
            var pose = rig.NewPose();
            anim.Update(0.5f); anim.Evaluate(pose);
            // Arms forward: the hanging arm's tip should now point towards +Z (forward) in the shoulder's frame.
            var armDir = Microsoft.Xna.Framework.Vector3.Transform(-Microsoft.Xna.Framework.Vector3.UnitY, pose.Rotations[rig.IndexOf("shoulderL")]);
            Assert.True(armDir.Z > 0.8f, $"arm direction {armDir}");
            Assert.True(MathHelper.ToDegrees(2f * MathF.Acos(Math.Clamp(Math.Abs(pose.Rotations[rig.IndexOf("spine")].W), 0f, 1f))) > 10f);
        }

        [Fact]
        public void ATremorOnOneArmMovesThatArmAndLeavesTheLegStill()
        {
            var rig = Rig();
            const string json = "{\"modifiers\":[{\"id\":\"arm\",\"hertz\":5.5,\"amplitude\":0.09,\"irregularity\":0.5,\"joints\":{\"elbowR\":{\"weight\":1.6,\"axes\":[1,0,0.2]}},\"bias\":{\"elbowR\":[-70,0,0]}}]}";
            var db = ModifierDb.Load(rig, ("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))).Value;
            var m = db.Create(rig, "arm");
            float Spread(string joint)
            {
                var pose = rig.NewPose(); int j = rig.IndexOf(joint); float lo = 9, hi = -9;
                for (float t = 0; t < 6f; t += 1f / 120f) { m.Evaluate(t, 0f, pose); float v = pose.Rotations[j].X; lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
                return hi - lo;
            }
            Assert.True(Spread("elbowR") > 0.1f);
            Assert.True(Spread("kneeL") < 0.0001f);
        }

        [Fact]
        public void ADerivedModifierCanReuseTheKnobs()
        {
            var rig = Rig();
            var custom = new SteadyShiver(rig) { Hertz = 2f, Amplitude = 0.1f };
            var pose = rig.NewPose(); custom.Evaluate(0.2f, 0f, pose);
            Assert.True(pose.Rotations[rig.IndexOf("neck")].Y != 0f);
        }

        sealed class SteadyShiver : ShiverModifier
        {
            public SteadyShiver(Skeleton rig) : base(rig) { }
            public override void Evaluate(float time, float phase, Pose pose) { base.Evaluate(time, phase, pose); }
        }
    }
}

namespace BTTYEngine.Tests
{
    public class JointLimitTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            return Path.Combine(dir, "Demos", "Defs", rel);
        }
        static Skeleton Rig() { var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json")); Assert.True(r.Ok, string.Join("\n", r.Diagnostics)); r.Value.TryRig("humanoid", out var s); return s; }
        static float Deg(float r) => MathHelper.ToDegrees(r);

        [Fact]
        public void EulerRoundTripsAcrossTheWholeRangeOfXAndZ()
        {
            var rng = new SimRng(5);
            for (int i = 0; i < 2000; i++)
            {
                float x = rng.NextFloat(-3.1f, 3.1f), y = rng.NextFloat(-1.4f, 1.4f), z = rng.NextFloat(-3.1f, 3.1f);
                var q = Euler.XyzToQuaternion(x, y, z);
                Euler.XyzFromQuaternion(q, out float rx, out float ry, out float rz);
                Assert.True(Math.Abs(Quaternion.Dot(q, Euler.XyzToQuaternion(rx, ry, rz))) > 0.99999f, $"{x} {y} {z}");
                Assert.Equal(x, rx, 3); Assert.Equal(y, ry, 3); Assert.Equal(z, rz, 3);
            }
        }

        [Fact]
        public void LimitsLoadAndAreValidated()
        {
            var rig = Rig();
            var knee = rig.Joints[rig.IndexOf("kneeL")].Limits;
            Assert.NotNull(knee);
            Assert.Equal(0f, knee.Min.X); Assert.Equal(MathHelper.ToRadians(150f), knee.Max.X, 4);
            Assert.Null(rig.Joints[rig.IndexOf("hips")].Limits);          // the root turns freely

            RigDb.Load(("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{}"))));
            LoadResult<RigDb> Bad(string limits) => RigDb.Load(("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                "{\"rigs\":[{\"id\":\"r\",\"parts\":[],\"joints\":[{\"name\":\"a\",\"parent\":\"\",\"offset\":[0,0,0],\"limits\":" + limits + "}]}]}"))));
            Assert.Contains(Bad("{\"x\":[10,5]}").Diagnostics, d => d.Code == "ANM031");
            Assert.Contains(Bad("{\"x\":[0]}").Diagnostics, d => d.Code == "ANM031");
            Assert.Contains(Bad("{\"z\":[-200,0]}").Diagnostics, d => d.Code == "ANM031");
            Assert.Contains(Bad("{\"y\":[-120,0]}").Diagnostics, d => d.Code == "ANM032");
            Assert.True(Bad("{\"x\":[-150,150],\"z\":[-170,170],\"y\":[-90,90]}").Ok);
        }

        [Fact]
        public void AKneeCannotBendBackwardsOrPastItsRange()
        {
            var rig = Rig(); var pose = rig.NewPose(); int knee = rig.IndexOf("kneeL");
            pose.Rotations[knee] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathHelper.ToRadians(-40f));     // hyperextended
            Assert.False(rig.WithinLimits(pose));
            rig.ApplyLimits(pose);
            Euler.XyzFromQuaternion(pose.Rotations[knee], out float x, out _, out _);
            Assert.Equal(0f, Deg(x), 2);
            pose.Rotations[knee] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathHelper.ToRadians(170f));      // folded too far
            rig.ApplyLimits(pose);
            Euler.XyzFromQuaternion(pose.Rotations[knee], out x, out _, out _);
            Assert.Equal(150f, Deg(x), 2);
            Assert.True(rig.WithinLimits(pose));
        }

        [Fact]
        public void PosesInsideTheLimitsAreReturnedUntouchedAndClampingIsIdempotent()
        {
            var rig = Rig(); var rng = new SimRng(9);
            for (int trial = 0; trial < 300; trial++)
            {
                var pose = rig.NewPose();
                for (int i = 0; i < rig.JointCount; i++)
                    pose.Rotations[i] = Quaternion.CreateFromYawPitchRoll(rng.NextFloat(-1f, 1f), rng.NextFloat(-1.5f, 1.5f), rng.NextFloat(-1f, 1f));
                var once = rig.NewPose(); once.CopyFrom(pose); rig.ApplyLimits(once);
                Assert.True(rig.WithinLimits(once));
                var twice = rig.NewPose(); twice.CopyFrom(once); rig.ApplyLimits(twice);
                for (int i = 0; i < rig.JointCount; i++) Assert.True(Math.Abs(Quaternion.Dot(once.Rotations[i], twice.Rotations[i])) > 0.99999f);
                // a pose that was already inside comes back bit for bit
                var inside = rig.NewPose(); inside.CopyFrom(once);
                var again = rig.NewPose(); again.CopyFrom(once); rig.ApplyLimits(again);
                for (int i = 0; i < rig.JointCount; i++) Assert.Equal(once.Rotations[i], again.Rotations[i]);
            }
        }

        [Fact]
        public void EveryShippedMotionStaysInsideTheLimitsAndIsNotShavedByThem()
        {
            var rig = Rig();
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")).Value;
            var mods = ModifierDb.LoadFromFiles(rig, Find("clips/humanoid.modifiers.json")).Value;
            var raw = rig.NewPose();
            foreach (var id in new[] { "walk", "idle", "wave", "hunch" })
            {
                clips.TryClip(id, out var clip);
                for (float t = 0; t < clip.Duration * 2; t += 0.02f)
                {
                    clip.Sample(t, raw);
                    Assert.True(rig.WithinLimits(raw), $"clip {id} at {t:0.00}s leaves the limits");
                }
            }
            foreach (var id in mods.Profiles.Select(p => p.Id))
            {
                var m = mods.Create(rig, id);
                var anim = new Animator(rig) { EnforceLimits = false };
                clips.TryClip("walk", out var walk);
                anim.Add(new AnimLayer("walk", new ClipSource(walk), LayerMode.Override));
                anim.Add(new AnimLayer(id, m, LayerMode.Additive));
                for (int i = 0; i < 600; i++) { anim.Update(1f / 60f); anim.Evaluate(raw); Assert.True(rig.WithinLimits(raw, 0.02f), $"{id} walks out of the limits at step {i}"); }
            }
        }

        [Fact]
        public void TheAnimatorEnforcesLimitsOnAnythingALayerDoes()
        {
            var rig = Rig();
            var anim = new Animator(rig);
            anim.Add(new AnimLayer("bad", new HyperKnee(rig), LayerMode.Additive));
            var pose = rig.NewPose(); anim.Update(0.1f); anim.Evaluate(pose);
            Assert.True(rig.WithinLimits(pose));
            anim.EnforceLimits = false; anim.Evaluate(pose);
            Assert.False(rig.WithinLimits(pose));
        }

        sealed class HyperKnee : ProceduralModifier
        {
            public HyperKnee(Skeleton rig) : base(rig) { }
            public override void Evaluate(float time, float phase, Pose pose) { pose.Reset(); Rotate(pose, "kneeR", -0.9f); }
        }
    }
}

namespace BTTYEngine.Tests
{
    public class TwoBoneIkTests
    {
        static Skeleton Rig()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
            var r = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json")); Assert.True(r.Ok);
            r.Value.TryRig("humanoid", out var s); return s;
        }

        static Vector3 Pos(Skeleton rig, Pose pose, Matrix root, string joint)
        {
            var m = new Matrix[rig.JointCount]; rig.EvaluateJoints(pose, root, m); return m[rig.IndexOf(joint)].Translation;
        }

        [Fact]
        public void TheFootLandsOnAReachableTargetAndBoneLengthsHold()
        {
            var rig = Rig(); var pose = rig.NewPose(); var root = Matrix.Identity; var scratch = new Matrix[rig.JointCount];
            var ik = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL");
            var m0 = new Matrix[rig.JointCount]; rig.EvaluateJoints(pose, root, m0);
            float l1 = Vector3.Distance(m0[rig.IndexOf("hipL")].Translation, m0[rig.IndexOf("kneeL")].Translation);
            float l2 = Vector3.Distance(m0[rig.IndexOf("kneeL")].Translation, m0[rig.IndexOf("ankleL")].Translation);
            var hip = m0[rig.IndexOf("hipL")].Translation;
            var target = hip + new Vector3(0.1f, -(l1 + l2) * 0.8f, 0.5f * (l1 + l2) * 0.4f);
            Assert.True(ik.Solve(pose, root, target, hip + new Vector3(0, -0.2f, 3f), 1f, scratch));
            Assert.True(Vector3.Distance(Pos(rig, pose, root, "ankleL"), target) < 1e-3f);
            Assert.Equal(l1, Vector3.Distance(Pos(rig, pose, root, "hipL"), Pos(rig, pose, root, "kneeL")), 3);
            Assert.Equal(l2, Vector3.Distance(Pos(rig, pose, root, "kneeL"), Pos(rig, pose, root, "ankleL")), 3);
            Assert.True(Pos(rig, pose, root, "kneeL").Z > hip.Z, "the knee bends towards the pole (forward)");
        }

        [Fact]
        public void AnOutOfReachTargetStraightensTheLimbTowardsIt()
        {
            var rig = Rig(); var pose = rig.NewPose(); var root = Matrix.Identity; var scratch = new Matrix[rig.JointCount];
            var ik = new TwoBoneIk(rig, "shoulderR", "elbowR", "handR");
            var s = Pos(rig, pose, root, "shoulderR");
            var far = s + new Vector3(0, 0, 50f);
            Assert.False(ik.Solve(pose, root, far, null, 1f, scratch));
            var hand = Pos(rig, pose, root, "handR");
            var dir = Vector3.Normalize(hand - s);
            Assert.True(Vector3.Dot(dir, Vector3.UnitZ) > 0.999f);
        }

        [Fact]
        public void WeightZeroLeavesThePoseAndHalfIsBetween()
        {
            var rig = Rig(); var pose = rig.NewPose(); var root = Matrix.Identity; var scratch = new Matrix[rig.JointCount];
            var ik = new TwoBoneIk(rig, "hipR", "kneeR", "ankleR");
            var start = Pos(rig, pose, root, "ankleR");
            var target = start + new Vector3(0, 0.3f, 0.4f);
            var p0 = rig.NewPose(); p0.CopyFrom(pose);
            ik.Solve(p0, root, target, null, 0f, scratch);
            Assert.Equal(start, Pos(rig, p0, root, "ankleR"));
            var p1 = rig.NewPose(); p1.CopyFrom(pose); ik.Solve(p1, root, target, null, 1f, scratch);
            var ph = rig.NewPose(); ph.CopyFrom(pose); ik.Solve(ph, root, target, null, 0.5f, scratch);
            float dFull = Vector3.Distance(Pos(rig, p1, root, "ankleR"), start), dHalf = Vector3.Distance(Pos(rig, ph, root, "ankleR"), start);
            Assert.True(dHalf > 0.05f && dHalf < dFull);
        }

        [Fact]
        public void BadChainsAreRejected()
        {
            var rig = Rig();
            Assert.Throws<ArgumentException>(() => new TwoBoneIk(rig, "hipL", "kneeR", "ankleL"));
            Assert.Throws<ArgumentException>(() => new TwoBoneIk(rig, "hipL", "kneeL", "tail"));
        }

        [Fact]
        public void TheSolveWorksUnderARotatedAndMovedRoot()
        {
            var rig = Rig(); var pose = rig.NewPose(); var scratch = new Matrix[rig.JointCount];
            var root = Matrix.CreateRotationY(1.1f) * Matrix.CreateTranslation(5, 0, -3);
            var ik = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL");
            var hip = Pos(rig, pose, root, "hipL");
            var target = hip + new Vector3(0.05f, -0.5f, 0.1f);
            ik.Solve(pose, root, target, null, 1f, scratch, respectLimits: false);
            Assert.True(Vector3.Distance(Pos(rig, pose, root, "ankleL"), target) < 1e-3f);
        }
    }
}

namespace BTTYEngine.Tests
{
    public class IkFinishingTests
    {
        static Skeleton Rig()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
            var r = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json")); Assert.True(r.Ok);
            r.Value.TryRig("humanoid", out var s); return s;
        }
        static Vector3 Pos(Skeleton rig, Pose pose, string joint) { var m = new Matrix[rig.JointCount]; rig.EvaluateJoints(pose, Matrix.Identity, m); return m[rig.IndexOf(joint)].Translation; }

        [Fact]
        public void TheKneeNeverBendsBackwardsEvenWhenThePoleAsksForIt()
        {
            var rig = Rig(); var pose = rig.NewPose(); var scratch = new Matrix[rig.JointCount];
            var ik = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL");
            var hip = Pos(rig, pose, "hipL");
            ik.Solve(pose, Matrix.Identity, hip + new Vector3(0, -0.25f, 0.05f), hip + new Vector3(0, -0.2f, -3f), 1f, scratch);     // pole behind the body
            Assert.True(rig.WithinLimits(pose, 0.01f));
            var unlimited = rig.NewPose();
            ik.Solve(unlimited, Matrix.Identity, hip + new Vector3(0, -0.25f, 0.05f), hip + new Vector3(0, -0.2f, -3f), 1f, scratch, respectLimits: false);
            Assert.False(rig.WithinLimits(unlimited, 0.01f));
        }

        [Fact]
        public void DropNeededIsZeroWithinReachAndLowersTheBodyEnoughOtherwise()
        {
            var rig = Rig(); var pose = rig.NewPose(); var scratch = new Matrix[rig.JointCount];
            var ik = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL");
            var ankle = Pos(rig, pose, "ankleL");
            Assert.True(ik.DropNeeded(pose, Matrix.Identity, ankle, scratch) < 0.01f);       // standing straight is within reach, give or take the hair kept off full stretch
            var low = ankle + new Vector3(0, -0.3f, 0);                       // a hole: the foot target is far below the leg's reach
            float drop = ik.DropNeeded(pose, Matrix.Identity, low, scratch);
            Assert.True(drop > 0.2f, $"{drop}");
            pose.RootTranslation = new Vector3(0, -drop, 0);
            Assert.True(ik.Solve(pose, Matrix.Identity, low, null, 1f, scratch, respectLimits: false));
            Assert.True(Vector3.Distance(Pos(rig, pose, "ankleL"), low) < 1e-3f);
        }

        [Fact]
        public void TheChainReachesAReachableTargetKeepsBoneLengthsAndFixesTheBase()
        {
            var rig = Rig(); var pose = rig.NewPose(); var scratch = new Matrix[rig.JointCount];
            var chain = new FabrikChain(rig, "hips", "spine", "neck");
            float l1 = Vector3.Distance(Pos(rig, pose, "hips"), Pos(rig, pose, "spine")), l2 = Vector3.Distance(Pos(rig, pose, "spine"), Pos(rig, pose, "neck"));
            var basePos = Pos(rig, pose, "hips");
            var target = basePos + new Vector3(0.6f, 0.85f * (l1 + l2), 0.9f);
            chain.RespectLimits = false;
            bool ok = chain.Solve(pose, Matrix.Identity, target, 1f, scratch);
            Assert.True(ok, $"base {Pos(rig, pose, "hips")} from {basePos} spine {Pos(rig, pose, "spine")} tip {Pos(rig, pose, "neck")} target {target} l1 {l1} l2 {l2}");
            Assert.True(Vector3.Distance(Pos(rig, pose, "neck"), target) < 0.01f);
            Assert.Equal(l1, Vector3.Distance(Pos(rig, pose, "hips"), Pos(rig, pose, "spine")), 3);
            Assert.Equal(l2, Vector3.Distance(Pos(rig, pose, "spine"), Pos(rig, pose, "neck")), 3);
            Assert.Equal(basePos, Pos(rig, pose, "hips"));
        }

        [Fact]
        public void AnOutOfReachTargetStraightensTheChainTowardsIt()
        {
            var rig = Rig(); var pose = rig.NewPose(); var scratch = new Matrix[rig.JointCount];
            var chain = new FabrikChain(rig, "hips", "spine", "neck");
            var b = Pos(rig, pose, "hips");
            Assert.False(chain.Solve(pose, Matrix.Identity, b + new Vector3(0, 0, 30f), 1f, scratch));
            var dir = Vector3.Normalize(Pos(rig, pose, "neck") - b);
            Assert.True(Vector3.Dot(dir, Vector3.UnitZ) > 0.95f, $"{dir}");     // the spine's limits hold it a little short of straight
        }

        [Fact]
        public void ChainsMustBeThreeOrMoreParentedJoints()
        {
            var rig = Rig();
            Assert.Throws<ArgumentException>(() => new FabrikChain(rig, "hips", "spine"));
            Assert.Throws<ArgumentException>(() => new FabrikChain(rig, "hips", "neck", "spine"));
            Assert.Throws<ArgumentException>(() => new FabrikChain(rig, "hips", "spine", "tail"));
        }
    }
}

namespace BTTYEngine.Tests
{
    public class InertializationAndRetargetTests
    {
        static Skeleton Rig()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
            var r = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json")); Assert.True(r.Ok);
            r.Value.TryRig("humanoid", out var s); return s;
        }
        static ClipDb Clips(Skeleton rig)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "clips", "humanoid.clips.json"))) dir = Path.GetDirectoryName(dir);
            return ClipDb.LoadFromFiles(rig, Path.Combine(dir, "Demos", "Defs", "clips", "humanoid.clips.json")).Value;
        }
        static float Angle(Quaternion a, Quaternion b) { var d = Quaternion.Concatenate(Quaternion.Inverse(a), b); return 2f * MathF.Atan2(new Vector3(d.X, d.Y, d.Z).Length(), Math.Abs(d.W)); }
        static float MaxDiff(Skeleton rig, Pose a, Pose b) { float m = 0; for (int i = 0; i < rig.JointCount; i++) m = Math.Max(m, Angle(a.Rotations[i], b.Rotations[i])); return m; }

        static (Animator anim, AnimLayer walk, AnimLayer idle) Make(Skeleton rig, bool smooth)
        {
            var clips = Clips(rig); clips.TryClip("walk", out var w); clips.TryClip("idle", out var i);
            var a = new Animator(rig) { EnforceLimits = false };
            if (smooth) a.Smoother = new Inertializer(rig.JointCount) { HalfLife = 0.1f };
            var walk = a.Add(new AnimLayer("walk", new ClipSource(w), LayerMode.Override, null, true) { BlendSeconds = 0f, DrivesPhase = true });
            var idle = a.Add(new AnimLayer("idle", new ClipSource(i), LayerMode.Override, null, false) { BlendSeconds = 0f });
            return (a, walk, idle);
        }

        [Fact]
        public void AHardCutWithoutInertializationPops()
        {
            var rig = Rig(); var (a, walk, idle) = Make(rig, false);
            var before = rig.NewPose(); var after = rig.NewPose();
            for (int i = 0; i < 40; i++) { a.Update(1f / 60f); a.Evaluate(before); }
            walk.Enabled = false; idle.Enabled = true; a.Update(1f / 60f); a.Evaluate(after);
            Assert.True(MaxDiff(rig, before, after) > 0.2f);
        }

        [Fact]
        public void InertializationKeepsTheFirstFrameContinuousThenConvergesToTheNewAnimation()
        {
            var rig = Rig(); var (a, walk, idle) = Make(rig, true); var (raw, rwalk, ridle) = Make(rig, false);
            var before = rig.NewPose(); var after = rig.NewPose(); var rawPose = rig.NewPose();
            for (int i = 0; i < 40; i++) { a.Update(1f / 60f); a.Evaluate(before); raw.Update(1f / 60f); raw.Evaluate(rawPose); }
            a.Cut(); walk.Enabled = false; idle.Enabled = true; rwalk.Enabled = false; ridle.Enabled = true;
            a.Update(1f / 60f); a.Evaluate(after); raw.Update(1f / 60f); raw.Evaluate(rawPose);
            float jumpRaw = MaxDiff(rig, before, rawPose), jumpSmooth = MaxDiff(rig, before, after);
            Assert.True(jumpRaw > 0.2f);
            Assert.True(jumpSmooth < jumpRaw * 0.35f, $"smooth {jumpSmooth} raw {jumpRaw}");
            for (int i = 0; i < 90; i++) { a.Update(1f / 60f); a.Evaluate(after); raw.Update(1f / 60f); raw.Evaluate(rawPose); }
            Assert.True(MaxDiff(rig, after, rawPose) < 0.01f, "after 1.5 s the offset is gone");
            Assert.False(a.Smoother.IsActive);
        }

        [Fact]
        public void WithNoCutTheSmootherChangesNothing()
        {
            var rig = Rig(); var (a, _, _) = Make(rig, true); var (b, _, _) = Make(rig, false);
            var p = rig.NewPose(); var q = rig.NewPose();
            for (int i = 0; i < 100; i++) { a.Update(1f / 60f); a.Evaluate(p); b.Update(1f / 60f); b.Evaluate(q); Assert.True(MaxDiff(rig, p, q) < 1e-5f); }
        }

        [Fact]
        public void TheOffsetNeverGrowsPastItsStartAndTheRunIsRepeatable()
        {
            var rig = Rig();
            List<float> Run()
            {
                var (a, walk, idle) = Make(rig, true); var p = rig.NewPose(); var raw = Make(rig, false); var rp = rig.NewPose();
                var gaps = new List<float>();
                for (int i = 0; i < 40; i++) { a.Update(1f / 60f); a.Evaluate(p); raw.anim.Update(1f / 60f); raw.anim.Evaluate(rp); }
                a.Cut(); walk.Enabled = false; idle.Enabled = true; raw.walk.Enabled = false; raw.idle.Enabled = true;
                for (int i = 0; i < 60; i++) { a.Update(1f / 60f); a.Evaluate(p); raw.anim.Update(1f / 60f); raw.anim.Evaluate(rp); gaps.Add(MaxDiff(rig, p, rp)); }
                return gaps;
            }
            var one = Run(); var two = Run();
            Assert.Equal(one, two);
            Assert.True(one.Max() < 1.2f * one[0] + 0.05f);
            Assert.True(one[^1] < one[0] * 0.2f);
        }

        [Fact]
        public void ResetForgetsHistoryAndRootMovementIsSmoothedToo()
        {
            var rig = Rig(); var inert = new Inertializer(rig.JointCount) { HalfLife = 0.1f };
            var p = rig.NewPose(); p.RootTranslation = new Vector3(0, 0.5f, 0); inert.Apply(p);
            var q = rig.NewPose(); inert.Cut(); inert.Apply(q);
            Assert.True(q.RootTranslation.Y > 0.4f, "the cut starts from where the root was");
            for (int i = 0; i < 120; i++) { inert.Advance(1f / 60f); var r = rig.NewPose(); inert.Apply(r); }
            var z = rig.NewPose(); inert.Apply(z);
            Assert.True(Math.Abs(z.RootTranslation.Y) < 0.01f);
            inert.Reset(); var y = rig.NewPose(); inert.Cut(); inert.Apply(y);
            Assert.False(inert.IsActive);
        }

        // ---- retargeting ----

        static Skeleton TinyRig(string id, float hipHeight, string spineName = "spine")
        {
            string json = "{\"rigs\":[{\"id\":\"" + id + "\",\"parts\":[],\"joints\":[" +
                "{\"name\":\"hips\",\"parent\":\"\",\"offset\":[0," + hipHeight.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",0]}," +
                "{\"name\":\"" + spineName + "\",\"parent\":\"hips\",\"offset\":[0,2,0]}," +
                "{\"name\":\"head\",\"parent\":\"" + spineName + "\",\"offset\":[0,3,0]}]}]}";
            var r = RigDb.Load(("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))); Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            r.Value.TryRig(id, out var s); return s;
        }

        [Fact]
        public void RotationsCarryOverAndTheBodyMovementScalesWithTheRootHeight()
        {
            var tall = TinyRig("tall", 12f); var small = TinyRig("small", 6f);
            var rt = new Retargeter(tall, small);
            Assert.Equal(0.5f, rt.RootScale, 3);
            Assert.Equal(2f, rt.StrideSpeedScale, 3);
            Assert.Equal(3, rt.MappedCount); Assert.Empty(rt.Unmapped);
            var src = tall.NewPose(); src.Rotations[1] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.7f); src.RootTranslation = new Vector3(0.2f, 0.4f, 0f);
            var dst = small.NewPose(); rt.Retarget(src, dst);
            Assert.Equal(src.Rotations[1], dst.Rotations[1]);
            Assert.Equal(new Vector3(0.1f, 0.2f, 0f), dst.RootTranslation);
        }

        [Fact]
        public void ANameMapHandlesRenamedJointsAndUnmappedJointsAreListed()
        {
            var a = TinyRig("a", 10f, "spine"); var b = TinyRig("b", 10f, "torso");
            var plain = new Retargeter(a, b);
            Assert.Equal(2, plain.MappedCount); Assert.Equal(new[] { "torso" }, plain.Unmapped);
            var mapped = new Retargeter(a, b, new Dictionary<string, string> { ["spine"] = "torso" });
            Assert.Equal(3, mapped.MappedCount); Assert.Empty(mapped.Unmapped);
            var src = a.NewPose(); src.Rotations[1] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f);
            var dst = b.NewPose(); mapped.Retarget(src, dst);
            Assert.Equal(src.Rotations[1], dst.Rotations[1]);
        }

        [Fact]
        public void RetargetingTheRealWalkOntoAnotherRigKeepsItsJointsInLimits()
        {
            var rig = Rig(); var clips = Clips(rig); clips.TryClip("walk", out var walk);
            var rt = new Retargeter(rig, rig);
            Assert.Equal(1f, rt.RootScale, 3);
            var src = rig.NewPose(); var dst = rig.NewPose();
            for (float t = 0; t < walk.Duration; t += 0.05f) { walk.Sample(t, src); rt.Retarget(src, dst); Assert.True(rig.WithinLimits(dst, 0.01f)); Assert.True(MaxDiff(rig, src, dst) < 1e-5f); }
        }
    }
}

namespace BTTYEngine.Tests
{
    public class ChildRigTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir); return Path.Combine(dir, "Demos", "Defs", rel);
        }

        static (Skeleton adult, Skeleton child) Rigs()
        {
            var db = RigDb.LoadFromFiles(Find("rigs/humanoid.json"), Find("rigs/child.json")); Assert.True(db.Ok, string.Join("\n", db.Diagnostics));
            db.Value.TryRig("humanoid", out var a); db.Value.TryRig("child", out var c); return (a, c);
        }

        [Fact]
        public void TheChildSharesEveryJointNameWithTheAdultAndIsShorter()
        {
            var (a, c) = Rigs();
            Assert.Equal(a.JointCount, c.JointCount);
            for (int i = 0; i < a.JointCount; i++) Assert.Equal(a.Joints[i].Name, c.Joints[i].Name);
            var rt = new Retargeter(a, c);
            Assert.Equal(a.JointCount, rt.MappedCount); Assert.Empty(rt.Unmapped);
            Assert.InRange(rt.RootScale, 0.6f, 0.75f);
        }

        [Fact]
        public void TheChildStandsOnTheFloorAtRestJustLikeTheAdult()
        {
            var (a, c) = Rigs();
            foreach (var rig in new[] { a, c })
            {
                var pose = rig.NewPose(); var joints = new Matrix[rig.JointCount]; var parts = new Matrix[rig.Parts.Count];
                rig.Evaluate(pose, Matrix.Identity, joints, parts);
                float lowest = float.MaxValue;
                foreach (var name in new[] { "footL", "footR" })
                {
                    int j = rig.IndexOf(name.Replace("foot", "ankle"));
                    lowest = Math.Min(lowest, joints[j].Translation.Y - 1.5f * Voxel.SIZE);       // the foot part hangs 2 cells below its ankle pivot's top edge
                }
                Assert.True(Math.Abs(lowest + 0.5f * Voxel.SIZE) < Voxel.SIZE * 1.01f, $"{rig.Id} sole at {lowest}");
            }
        }

        [Fact]
        public void TheAdultsClipsPlayOnTheChildAndStayInItsLimits()
        {
            var (a, c) = Rigs();
            var clips = ClipDb.LoadFromFiles(a, Find("clips/humanoid.clips.json")).Value; clips.TryClip("walk", out var walk);
            var rt = new Retargeter(a, c); var src = a.NewPose(); var dst = c.NewPose();
            for (float t = 0; t < walk.Duration; t += 0.05f) { walk.Sample(t, src); rt.Retarget(src, dst); Assert.True(c.WithinLimits(dst, 0.01f)); }
            // And the clip file binds to the child directly too, because the joint names match.
            Assert.True(ClipDb.LoadFromFiles(c, Find("clips/humanoid.clips.json")).Ok);
        }
    }
}

namespace BTTYEngine.Tests
{
    public class WaveWithConditionsTests
    {
        [Fact]
        public void AWaveLaidOverAnyPresetCondition_KeepsTheWavingArmInsideItsLimitsAtEveryMoment()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
            var rig = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json")).Value; rig.TryRig("humanoid", out var s);
            var clips = ClipDb.LoadFromFiles(s, Path.Combine(dir, "Demos", "Defs", "clips", "humanoid.clips.json")).Value; clips.TryClip("wave", out var wave);
            var mods = ModifierDb.LoadFromFiles(s, Path.Combine(dir, "Demos", "Defs", "clips", "humanoid.modifiers.json")).Value;
            foreach (var condition in mods.Profiles.Select(p => p.Id))
            {
            var a = new Animator(s) { EnforceLimits = false };
            a.Add(new AnimLayer(condition, mods.Create(s, condition), LayerMode.Additive));
            a.Add(new AnimLayer("wave", new ClipSource(wave), LayerMode.Override, BoneMask.Subtree(s, "shoulderR")));     // above the condition: the override replaces the arm
            var pose = s.NewPose();
            int sh = s.IndexOf("shoulderR"), el = s.IndexOf("elbowR");
            for (int i = 0; i < 600; i++)
            {
                a.Update(1f / 60f); a.Evaluate(pose);
                Assert.True(s.Joints[sh].Limits.Contains(pose.Rotations[sh], 0.02f), $"{condition}: shoulder out of limits at step {i}");
                Assert.True(s.Joints[el].Limits.Contains(pose.Rotations[el], 0.02f), $"{condition}: elbow out of limits at step {i}");
            }
            }
        }
    }
}

namespace BTTYEngine.Tests
{
    public class ModifierOrderTests
    {
        [Fact]
        public void PresetsComeBackInFileOrderAndAnyNumberOfThemLoads()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
            var rig = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json")).Value; rig.TryRig("humanoid", out var s);
            var two = ModifierDb.Load(s, ("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"modifiers\":[{\"id\":\"b\",\"rootBob\":1},{\"id\":\"a\",\"rootBob\":1}]}")))).Value;
            Assert.Equal(new[] { "b", "a" }, two.Profiles.Select(p => p.Id));
            var none = ModifierDb.Load(s, ("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"modifiers\":[]}"))));
            Assert.True(none.Ok); Assert.Empty(none.Value.Profiles);
        }
    }
}

namespace BTTYEngine.Tests
{
    public class NearestLimitTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir); return Path.Combine(dir, "Demos", "Defs", rel);
        }
        static Skeleton Rig() { var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json")); r.Value.TryRig("humanoid", out var s); return s; }
        static float Angle(Quaternion a, Quaternion b) { var d = Quaternion.Concatenate(Quaternion.Inverse(a), b); return 2f * MathF.Atan2(new Vector3(d.X, d.Y, d.Z).Length(), MathF.Abs(d.W)); }

        // What the clamp did before: each angle on its own.
        static Quaternion PerAxis(JointLimits l, Quaternion q)
        {
            Euler.XyzFromQuaternion(q, out float x, out float y, out float z);
            return Euler.XyzToQuaternion(Math.Clamp(x, l.Min.X, l.Max.X), Math.Clamp(y, l.Min.Y, l.Max.Y), Math.Clamp(z, l.Min.Z, l.Max.Z));
        }

        [Fact]
        public void TheResultIsInsideTheLimitsAndNeverFurtherFromTheInputThanTheOldClamp()
        {
            var rig = Rig(); var rng = new SimRng(77);
            int improved = 0, total = 0;
            foreach (var name in new[] { "shoulderR", "shoulderL", "hipL", "kneeR", "elbowL", "neck", "spine" })
            {
                var lim = rig.Joints[rig.IndexOf(name)].Limits;
                for (int i = 0; i < 400; i++)
                {
                    var q = Quaternion.CreateFromYawPitchRoll(rng.NextFloat(-3f, 3f), rng.NextFloat(-3f, 3f), rng.NextFloat(-3f, 3f));
                    var now = lim.Clamp(q);
                    Assert.True(lim.Contains(now, 0.01f), $"{name} result outside its limits");
                    float newGap = Angle(q, now), oldGap = Angle(q, PerAxis(lim, q));
                    Assert.True(newGap <= oldGap + 1e-3f, $"{name}: nearest {newGap} vs per-axis {oldGap}");
                    total++; if (newGap < oldGap - 0.05f) improved++;
                }
            }
            Assert.True(improved > total / 20, $"the old clamp was clearly worse in only {improved} of {total} cases");     // it really did make a difference
        }

        [Fact]
        public void APoseSlightlyOutsideStopsAtTheEdgeInsteadOfJumping()
        {
            var rig = Rig(); var lim = rig.Joints[rig.IndexOf("shoulderR")].Limits;
            // Start on the boundary of the allowed range, a twisted raised arm like the wave, then push it a few degrees further.
            var onEdge = Euler.XyzToQuaternion(lim.Max.X, -1.2f, -1.9f);
            var pushed = Quaternion.Concatenate(onEdge, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathHelper.ToRadians(6f)));
            var clamped = lim.Clamp(pushed);
            Assert.True(lim.Contains(clamped, 0.01f));
            Assert.True(Angle(pushed, clamped) < MathHelper.ToRadians(12f), $"moved {MathHelper.ToDegrees(Angle(pushed, clamped)):0} degrees");
        }

        [Fact]
        public void TheWaveWithAZombieArmPostureLaidOnTopNoLongerFoldsIntoTheBody()
        {
            var rig = Rig();
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")).Value; clips.TryClip("wave", out var wave);
            const string json = "{\"modifiers\":[{\"id\":\"arms\",\"hertz\":1,\"amplitude\":0.01,\"bias\":{\"shoulderR\":[-80,0,6],\"elbowR\":[-8,0,0]}}]}";
            var mods = ModifierDb.Load(rig, ("t.json", new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))).Value;
            int sh = rig.IndexOf("shoulderR");
            // the bug order: the additive posture laid over the wave
            var raw = new Animator(rig) { EnforceLimits = false }; var fixedA = new Animator(rig);
            foreach (var a in new[] { raw, fixedA })
            {
                a.Add(new AnimLayer("wave", new ClipSource(wave), LayerMode.Override, BoneMask.Subtree(rig, "shoulderR")));
                a.Add(new AnimLayer("arms", mods.Create(rig, "arms"), LayerMode.Additive));
            }
            var p = rig.NewPose(); var q = rig.NewPose();
            var armTip = new Vector3(0, -1, 0);
            for (int i = 0; i < 120; i++)
            {
                raw.Update(1f / 60f); raw.Evaluate(p); fixedA.Update(1f / 60f); fixedA.Evaluate(q);
                Assert.True(rig.Joints[sh].Limits.Contains(q.Rotations[sh], 0.02f));
                var wanted = Vector3.Transform(armTip, p.Rotations[sh]); var got = Vector3.Transform(armTip, q.Rotations[sh]);
                Assert.True(Vector3.Dot(wanted, got) > 0.2f, $"step {i}: the arm points {got} but the unlimited pose points {wanted}");     // roughly the same way, not turned round
            }
        }

        [Fact]
        public void ClampingIsRepeatableAndIdempotent()
        {
            var rig = Rig(); var lim = rig.Joints[rig.IndexOf("shoulderL")].Limits; var rng = new SimRng(5);
            for (int i = 0; i < 300; i++)
            {
                var q = Quaternion.CreateFromYawPitchRoll(rng.NextFloat(-3f, 3f), rng.NextFloat(-3f, 3f), rng.NextFloat(-3f, 3f));
                var a = lim.Clamp(q); var b = lim.Clamp(q);
                Assert.Equal(a, b);
                Assert.True(Angle(a, lim.Clamp(a)) < 0.01f);
            }
        }
    }
}

namespace BTTYEngine.Tests
{
    public class OsmosisBridgeTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir); return Path.Combine(dir, "Demos", "Defs", rel);
        }
        static Stream S(string json) => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));

        static (Skeleton rig, ClipDb clips, BindingDb binds) Load()
        {
            var r = RigDb.LoadFromFiles(Find("rigs/humanoid.json")).Value; r.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Find("clips/humanoid.clips.json")).Value;
            var b = BindingDb.LoadFromFiles(rig, clips, Find("clips/humanoid.bindings.json"));
            Assert.True(b.Ok, string.Join("\n", b.Diagnostics));
            return (rig, clips, b.Value);
        }

        static OsmosisDb Packages()
        {
            var r = OsmosisDb.LoadFromFiles(Find("osmosis/packages.json")); Assert.True(r.Ok, string.Join("\n", r.Diagnostics)); return r.Value;
        }

        // Runs the real Osmosis runtime with a held pistol so the bridge sees real resolved grants.
        static OsmosisRuntime Runtime(OsmosisDb db, string package, bool contact = true)
        {
            var rt = new OsmosisRuntime(db) { CharacterPosition = Vector3.Zero, Flags = new HashSet<string> { "grounded", "handsFree", "standing" }, Contact = _ => contact };
            rt.AddSource("held", package, 0.2f, 0f, 0f);
            return rt;
        }
        static void Run(OsmosisRuntime rt, int steps, long start = 0)
        {
            for (int i = 0; i < steps; i++) { long t = start + i; rt.Step(new SimStep(t, 1f / 30f, SimRng.SplitMix64(1 ^ SimRng.SplitMix64((ulong)t)))); }
        }

        [Fact]
        public void TheShippedBindingsLoadCleanAndNameRealClipsAndJoints()
        {
            var (rig, clips, binds) = Load();
            Assert.True(binds.TryTag("aim_pistol", out var t)); Assert.Equal(LayerMode.Override, t.Mode); Assert.NotNull(t.Mask);
            Assert.True(binds.TrySlot("rightHand", out var s)); Assert.Equal(rig.IndexOf("handR"), s.Chain.End);
        }

        [Theory]
        [InlineData("{ nope", "ANM300")]
        [InlineData("{\"tags\":[{\"clip\":\"idle\"}]}", "ANM301")]
        [InlineData("{\"tags\":[{\"tag\":\"a\",\"clip\":\"idle\",\"mask\":[\"neck\"]},{\"tag\":\"a\",\"clip\":\"idle\",\"mask\":[\"neck\"]}]}", "ANM302")]
        [InlineData("{\"tags\":[{\"tag\":\"a\",\"clip\":\"nope\"}]}", "ANM303")]
        [InlineData("{\"tags\":[{\"tag\":\"a\",\"clip\":\"idle\",\"mode\":\"blend\"}]}", "ANM304")]
        [InlineData("{\"tags\":[{\"tag\":\"a\",\"clip\":\"hunch\",\"mode\":\"override\",\"mask\":[\"neck\"]}]}", "ANM305")]
        [InlineData("{\"tags\":[{\"tag\":\"a\",\"clip\":\"idle\",\"mask\":[\"neck\"],\"weight\":5}]}", "ANM306")]
        [InlineData("{\"tags\":[{\"tag\":\"a\",\"clip\":\"idle\",\"mask\":[\"neck\"],\"blendSeconds\":-1}]}", "ANM307")]
        [InlineData("{\"tags\":[{\"tag\":\"a\",\"clip\":\"idle\",\"mask\":[\"tail\"]}]}", "ANM308")]
        [InlineData("{\"ikSlots\":[{\"chain\":[\"a\",\"b\",\"c\"]}]}", "ANM310")]
        [InlineData("{\"ikSlots\":[{\"slot\":\"x\",\"chain\":[\"shoulderR\",\"elbowR\",\"handR\"]},{\"slot\":\"x\",\"chain\":[\"shoulderR\",\"elbowR\",\"handR\"]}]}", "ANM311")]
        [InlineData("{\"ikSlots\":[{\"slot\":\"x\",\"chain\":[\"shoulderR\",\"elbowR\"]}]}", "ANM312")]
        [InlineData("{\"ikSlots\":[{\"slot\":\"x\",\"chain\":[\"shoulderR\",\"elbowR\",\"tail\"]}]}", "ANM313")]
        [InlineData("{\"ikSlots\":[{\"slot\":\"x\",\"chain\":[\"shoulderR\",\"elbowL\",\"handR\"]}]}", "ANM314")]
        [InlineData("{\"ikSlots\":[{\"slot\":\"x\",\"chain\":[\"shoulderR\",\"elbowR\",\"handR\"],\"blendSeconds\":99}]}", "ANM315")]
        public void ReportsErrors(string json, string code)
        {
            var (rig, clips, _) = Load();
            var r = BindingDb.Load(rig, clips, ("t.json", S(json)));
            Assert.False(r.Ok); Assert.Null(r.Value);
            Assert.Contains(r.Diagnostics, d => d.Code == code);
        }

        [Fact]
        public void WarnsAboutAnUnmaskedOverrideAndAnEmptyFile()
        {
            var (rig, clips, _) = Load();
            var w = BindingDb.Load(rig, clips, ("t.json", S("{\"tags\":[{\"tag\":\"a\",\"clip\":\"idle\"}]}")));
            Assert.True(w.Ok); Assert.Contains(w.Diagnostics, d => d.Code == "ANM309" && d.Severity == Severity.Warning);
            var e = BindingDb.Load(rig, clips, ("t.json", S("{}")));
            Assert.True(e.Ok); Assert.Contains(e.Diagnostics, d => d.Code == "ANM316");
        }

        [Fact]
        public void AHeldPistolRaisesTheAimLayerAndAskedForGripsAndLowersThemAfterTheLinger()
        {
            var (rig, clips, binds) = Load(); var db = Packages();
            var anim = new Animator(rig); var bridge = new OsmosisAnimationBridge(anim, binds);
            var rt = Runtime(db, "weapon.pistol.basic");
            Run(rt, 4);
            bridge.Update(rt.Resolved, 1f / 30f);
            Assert.Contains("aim_pistol", bridge.ActiveTags);
            Assert.True(anim.Find("osm:aim_pistol").Enabled);
            Assert.Contains("recoil_light", bridge.UnboundTags);                 // no art for it on this rig: ignored, listed
            Assert.Equal(new[] { "leftHand", "rightHand" }, bridge.Goals.Select(g => g.Slot).ToArray());
            for (int i = 0; i < 12; i++) bridge.Update(rt.Resolved, 1f / 30f);
            Assert.All(bridge.Goals, g => Assert.Equal(1f, g.Weight, 3));
            Assert.Equal("grip_r", bridge.Goals.First(g => g.Slot == "rightHand").Socket);
            Assert.Equal("support_l", bridge.Goals.First(g => g.Slot == "leftHand").Socket);

            // dropped: contact lost, the grant lingers 0.5 s, then goes
            rt.Contact = _ => false;
            long t = 4; int stillOn = 0;
            for (int i = 0; i < 40; i++) { Run(rt, 1, t++); bridge.Update(rt.Resolved, 1f / 30f); if (anim.Find("osm:aim_pistol").Enabled) stillOn++; }
            Assert.InRange(stillOn, 10, 20);                                     // about the 0.5 s linger (15 steps at 30 Hz)
            Assert.False(anim.Find("osm:aim_pistol").Enabled);
            Assert.All(bridge.Goals, g => Assert.Equal(0f, g.Weight, 3));
            Assert.Empty(bridge.ActiveTags);
        }

        [Fact]
        public void TheHandReachesTheSocketAndWithoutAGrantTheArmIsLeftAlone()
        {
            var (rig, clips, binds) = Load(); var db = Packages();
            var anim = new Animator(rig); var bridge = new OsmosisAnimationBridge(anim, binds);
            var rt = Runtime(db, "weapon.pistol.basic"); Run(rt, 4);
            for (int i = 0; i < 20; i++) { bridge.Update(rt.Resolved, 1f / 30f); anim.Update(1f / 30f); }
            var pose = rig.NewPose(); anim.Evaluate(pose);
            var scratch = new Matrix[rig.JointCount]; var joints = new Matrix[rig.JointCount];
            rig.EvaluateJoints(pose, Matrix.Identity, joints);
            var grip = joints[rig.IndexOf("handR")].Translation + new Vector3(0.15f, -0.3f, -0.35f);      // a grip a little way from where the aim pose already holds the hand, as a held weapon's would be
            bridge.SolveIk(pose, Matrix.Identity, name => name == "grip_r" ? grip : (Vector3?)null, scratch);
            rig.EvaluateJoints(pose, Matrix.Identity, joints);
            Assert.True(Vector3.Distance(joints[rig.IndexOf("handR")].Translation, grip) < 0.1f, $"hand {joints[rig.IndexOf("handR")].Translation} grip {grip}");
            Assert.True(rig.WithinLimits(pose, 0.02f));

            var quiet = new Animator(rig); var b2 = new OsmosisAnimationBridge(quiet, binds);
            b2.Update(new ResolvedSet(), 1f / 30f);
            var p1 = rig.NewPose(); quiet.Update(0.1f); quiet.Evaluate(p1); var p2 = rig.NewPose(); p2.CopyFrom(p1);
            b2.SolveIk(p2, Matrix.Identity, _ => Vector3.One, scratch);
            for (int i = 0; i < rig.JointCount; i++) Assert.Equal(p1.Rotations[i], p2.Rotations[i]);
        }

        [Fact]
        public void ARifleWinsTheSharedGroupAndItsAimReplacesThePistolsWithBothAtOnceImpossible()
        {
            var (rig, clips, binds) = Load(); var db = Packages();
            var anim = new Animator(rig); var bridge = new OsmosisAnimationBridge(anim, binds);
            var rt = Runtime(db, "weapon.rifle.basic"); Run(rt, 4);
            bridge.Update(rt.Resolved, 1f / 30f);
            Assert.Equal(new[] { "aim_rifle" }, bridge.ActiveTags.ToArray());
            Assert.False(anim.Find("osm:aim_pistol").Enabled);
            Assert.Equal("foregrip_l", bridge.Goals.First(g => g.Slot == "leftHand").Socket);
        }

        [Fact]
        public void TheBridgeIsDeterministicAndHandlesANullResolvedSet()
        {
            var (rig, clips, binds) = Load(); var db = Packages();
            string Trace()
            {
                var anim = new Animator(rig); var bridge = new OsmosisAnimationBridge(anim, binds); var rt = Runtime(db, "weapon.pistol.basic");
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < 30; i++) { Run(rt, 1, i); bridge.Update(rt.Resolved, 1f / 30f); sb.Append(string.Join(",", bridge.ActiveTags)).Append(bridge.Goals[0].Weight.ToString("0.000")).Append(';'); }
                return sb.ToString();
            }
            Assert.Equal(Trace(), Trace());
            var a = new Animator(rig); var b = new OsmosisAnimationBridge(a, binds);
            b.Update(null, 0.1f);
            Assert.Empty(b.ActiveTags);
        }
    }
}
