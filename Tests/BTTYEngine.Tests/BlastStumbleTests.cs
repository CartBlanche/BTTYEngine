using System;
using System.Collections.Generic;
using System.IO;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>The stumble a blast gives a character who stays on their feet: how hard, how far, the lean, and the catching steps.</summary>
    public class BlastStumbleTests
    {
        const float Dt = 1f / 60f;

        static Skeleton Rig()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
            var r = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"), Path.Combine(dir, "Demos", "Defs", "rigs", "child.json"));
            Assert.True(r.Ok);
            r.Value.TryRig("humanoid", out var rig); return rig;
        }

        static Matrix Root => Matrix.CreateScale(0.22f);

        [Fact]
        public void The_strength_of_the_knock_decides_between_nothing_a_stagger_and_a_hard_stumble()
        {
            var s = new BlastStumble();
            Assert.Equal(StumbleKind.None, s.Hit(new Vector3(0.3f, 0f, 0f)));
            Assert.False(s.Active);
            Assert.Equal(StumbleKind.Light, s.Hit(new Vector3(1.5f, 0f, 0f)));
            Assert.Equal(StumbleKind.Light, s.Kind);
            s.Reset();
            Assert.Equal(StumbleKind.Hard, s.Hit(new Vector3(0f, 0f, -5f)));
            Assert.Equal(StumbleKind.None, s.Hit(new Vector3(1.5f, 0f, 0f)));       // a weaker one does not take over
            Assert.Equal(StumbleKind.Hard, s.Kind);
        }

        [Fact]
        public void It_carries_the_body_away_slowing_to_a_stop_then_ends()
        {
            var s = new BlastStumble();
            s.Hit(new Vector3(0f, 3f, 5f));                                          // only the level part counts
            float travelled = 0f, last = float.MaxValue, seconds = 0f;
            while (s.Active)
            {
                var v = s.Velocity;
                Assert.Equal(0f, v.X); Assert.Equal(0f, v.Y);
                Assert.True(v.Z >= 0f && v.Z <= last);
                last = v.Z; travelled += v.Z * Dt; seconds += Dt;
                s.Update(Dt);
            }
            Assert.InRange(seconds, s.HardSeconds - 0.05f, s.HardSeconds + 0.05f);
            Assert.InRange(travelled, 5f * s.HardSeconds / 3f * 0.9f, 5f * s.HardSeconds / 3f * 1.1f);
            Assert.Equal(Vector3.Zero, s.Velocity);
            Assert.Equal(0f, s.Weight);
        }

        [Fact]
        public void Control_is_lost_in_a_hard_stumble_only_reduced_in_a_light_one_and_returns()
        {
            var hard = new BlastStumble(); hard.Hit(new Vector3(5f, 0f, 0f));
            var light = new BlastStumble(); light.Hit(new Vector3(1.5f, 0f, 0f));
            hard.Update(0.1f); light.Update(0.1f);
            Assert.Equal(0f, hard.Control);
            Assert.InRange(light.Control, 0.2f, 0.8f);
            hard.Update(3f); light.Update(3f);
            Assert.Equal(1f, hard.Control); Assert.Equal(1f, light.Control);
        }

        [Fact]
        public void The_body_leans_the_way_it_is_thrown()
        {
            var rig = Rig();
            var joints = new Matrix[rig.JointCount];
            Vector3 Neck(Vector3 knock)
            {
                var s = new BlastStumble(); var pose = rig.NewPose();
                if (knock != Vector3.Zero) { s.Hit(knock); s.Update(0.2f); }
                s.ApplyBody(pose, rig.IndexOf("spine"), rig.IndexOf("neck"), 0f);          // facing +z
                rig.EvaluateJoints(pose, Root, joints);
                return joints[rig.IndexOf("neck")].Translation;
            }
            var still = Neck(Vector3.Zero);
            Assert.True(Neck(new Vector3(0f, 0f, -5f)).Z < still.Z - 0.1f);             // blown backwards: leans back
            Assert.True(Neck(new Vector3(0f, 0f, 5f)).Z > still.Z + 0.1f);
            Assert.True(Neck(new Vector3(5f, 0f, 0f)).X > still.X + 0.1f);
        }

        [Fact]
        public void Planted_feet_stay_where_they_are_and_the_feet_step_to_catch_the_body()
        {
            var s = new BlastStumble();
            s.Hit(new Vector3(0f, 0f, -5f));
            var body = Vector3.Zero;
            var homeL = new Vector3(-0.2f, 0f, 0f); var homeR = new Vector3(0.2f, 0f, 0f);
            Vector3 lastL = homeL, lastR = homeR;
            int steps = 0, still = 0; bool wasMoving = false;
            while (s.Active)
            {
                body += s.Velocity * Dt;
                s.UpdateFeet(Dt, body + homeL, body + homeR, out var l, out var r);
                bool movedL = Vector3.Distance(l, lastL) > 1e-5f, movedR = Vector3.Distance(r, lastR) > 1e-5f;
                Assert.False(movedL && movedR && s.Weight > 0.99f);                     // one foot is always on the ground
                if (!movedL && !movedR) still++;
                bool moving = movedL || movedR;
                if (moving && !wasMoving) steps++;
                wasMoving = moving; lastL = l; lastR = r;
                s.Update(Dt);
            }
            Assert.True(steps >= 1, $"steps {steps}");
            Assert.True(still > 3);
            Assert.True(Vector3.Distance(lastL, body + homeL) < 0.45f, $"left foot {Vector3.Distance(lastL, body + homeL)}");
            Assert.True(Vector3.Distance(lastR, body + homeR) < 0.45f, $"right foot {Vector3.Distance(lastR, body + homeR)}");
        }

        [Fact]
        public void With_no_stumble_the_pose_is_left_alone()
        {
            var rig = Rig(); var s = new BlastStumble();
            var pose = rig.NewPose(); var copy = rig.NewPose(); var joints = new Matrix[rig.JointCount];
            var armL = new TwoBoneIk(rig, "shoulderL", "elbowL", "handL"); var armR = new TwoBoneIk(rig, "shoulderR", "elbowR", "handR");
            var legL = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL"); var legR = new TwoBoneIk(rig, "hipR", "kneeR", "ankleR");
            s.ApplyBody(pose, rig.IndexOf("spine"), rig.IndexOf("neck"), 0f);
            s.ApplyArms(rig, pose, Root, joints, armL, armR);
            s.ApplyLegs(rig, pose, Root, joints, legL, legR, (x, z) => 0f, 0.1f, 0.22f, Dt);
            for (int i = 0; i < pose.Rotations.Length; i++) Assert.Equal(copy.Rotations[i], pose.Rotations[i]);
            Assert.Equal(copy.RootTranslation, pose.RootTranslation);
        }

        [Fact]
        public void The_whole_stumble_allocates_nothing()
        {
            var rig = Rig(); var s = new BlastStumble();
            var pose = rig.NewPose(); var joints = new Matrix[rig.JointCount];
            var armL = new TwoBoneIk(rig, "shoulderL", "elbowL", "handL"); var armR = new TwoBoneIk(rig, "shoulderR", "elbowR", "handR");
            var legL = new TwoBoneIk(rig, "hipL", "kneeL", "ankleL"); var legR = new TwoBoneIk(rig, "hipR", "kneeR", "ankleR");
            Func<float, float, float> ground = (x, z) => 0f;
            void Frame()
            {
                s.Update(Dt); pose.Reset();
                s.ApplyBody(pose, 1, 2, 0f);
                s.ApplyLegs(rig, pose, Root, joints, legL, legR, ground, 0.1f, 0.22f, Dt);
                s.ApplyArms(rig, pose, Root, joints, armL, armR);
            }
            s.Hit(new Vector3(0f, 0f, -5f)); for (int i = 0; i < 100; i++) Frame();
            long before = GC.GetAllocatedBytesForCurrentThread();
            s.Hit(new Vector3(0f, 0f, -5f)); for (int i = 0; i < 100; i++) Frame();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        [Fact]
        public void The_package_data_tunes_it()
        {
            var s = new BlastStumble();
            s.Apply(new Dictionary<string, float> { ["hardSpeed"] = 6f, ["hardSeconds"] = 2f, ["lightSpeed"] = 2f });
            Assert.Equal(2f, s.HardSeconds);
            Assert.Equal(StumbleKind.Light, s.Hit(new Vector3(5f, 0f, 0f)));
            s.Reset();
            Assert.Equal(StumbleKind.None, s.Hit(new Vector3(1.5f, 0f, 0f)));
        }
    }
}
