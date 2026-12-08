using System;
using System.IO;
using BTTYEngine.Animation;
using BTTYEngine.Physics;
using Microsoft.Xna.Framework;
using Xunit;
using static BTTYEngine.Tests.VoxelPhysicsTestKit;

namespace BTTYEngine.Tests
{
    [Collection(VoxelPhysicsTestKit.CollectionName)]
    public class RagdollTests
    {
        const float Scale = 0.22f;

        static Skeleton Rig()
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !Directory.Exists(Path.Combine(dir, "Demos", "Defs", "rigs"))) dir = Path.GetDirectoryName(dir);
            var rigs = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"));
            Assert.True(rigs.Ok);
            rigs.Value.TryRig("humanoid", out var rig);
            return rig;
        }

        // A figure standing in its rest pose with its soles at 'feet'.
        static Ragdoll Stand(VoxelPhysicsTestKit.Rig world, Skeleton rig, Vector3 feet, out Matrix[] joints, Matrix? turn = null)
        {
            joints = new Matrix[rig.JointCount];
            rig.EvaluateJoints(rig.NewPose(), Matrix.CreateScale(Scale) * (turn ?? Matrix.Identity) * Matrix.CreateTranslation(feet + new Vector3(0f, 0.02f, 0f)), joints);
            return Ragdoll.Create(world.Physics, rig, joints, null, 0f, Scale);
        }

        static readonly Vector3 Middle = new Vector3(8f, FloorSurface, 8f);

        static void Settles(VoxelPhysicsTestKit.Rig world, Ragdoll doll, float within = 8f)
        {
            for (float t = 0f; t < within && !doll.Settled; t += 0.5f) world.Seconds(0.5f);
            Assert.True(doll.Settled, "still moving after " + within + " s");
        }

        [Fact]
        public void Starts_where_the_figure_stands_and_reads_back_the_same_pose()
        {
            var w = Make(Floor()); var rig = Rig();
            var doll = Stand(w, rig, Middle, out var joints);
            Assert.NotNull(doll);
            Assert.Equal(Ragdoll.Parts, w.Physics.BodyCount);
            Assert.Equal(Ragdoll.Joints, w.Physics.JointCount);
            var pose = rig.NewPose(); var root = Matrix.Identity; var back = new Matrix[rig.JointCount];
            doll.ReadPose(pose, ref root);
            rig.EvaluateJoints(pose, root, back);
            for (int j = 0; j < rig.JointCount; j++) Assert.True(Vector3.Distance(joints[j].Translation, back[j].Translation) < 0.01f, rig.Joints[j].Name);
        }

        [Fact]
        public void Falls_settles_and_stays_on_the_floor()
        {
            var w = Make(Floor()); var rig = Rig();
            var doll = Stand(w, rig, Middle, out _);
            doll.Push(RagdollPart.Torso, new Vector3(0f, 0f, 80f));
            Settles(w, doll);
            for (int i = 0; i < Ragdoll.Parts; i++)
            {
                var p = w.Physics.GetPosition(doll.Body((RagdollPart)i));
                Assert.InRange(p.Y, FloorSurface, FloorSurface + 0.8f);
                Assert.InRange(Vector3.Distance(p, Middle), 0f, 5f);
            }
        }

        [Fact]
        public void Settles_over_a_step_and_a_hole()
        {
            var world = Floor();
            Block(world, 14, 4, 18, 22, 4, 22);             // a step
            Clear(world, 14, 2, 10, 18, 3, 13);             // a crater edge
            var w = Make(world); var rig = Rig();
            var step = Stand(w, rig, new Vector3(8f, FloorSurface, 8.2f), out _);
            step.Push(RagdollPart.Torso, new Vector3(0f, 0f, 90f));
            Settles(w, step);
            step.Remove();
            Assert.Equal((0, 0), (w.Physics.BodyCount, w.Physics.JointCount));
            var hole = Stand(w, rig, new Vector3(8f, FloorSurface, 7.2f), out _);
            hole.Push(RagdollPart.Torso, new Vector3(0f, 0f, -90f));
            Settles(w, hole);
        }

        // How far each joint is bent after a violent throw: knees and elbows one way only, and nothing comes apart.
        [Fact]
        public void Joints_hold_their_ranges_after_a_hard_hit()
        {
            var w = Make(Floor()); var rig = Rig();
            var doll = Stand(w, rig, Middle, out _);
            doll.Push(RagdollPart.Head, new Vector3(40f, 30f, 60f));
            doll.Push(RagdollPart.ShinL, new Vector3(0f, 10f, -40f));
            var pose = rig.NewPose(); var root = Matrix.Identity; var joints = new Matrix[rig.JointCount]; var rest = new Matrix[rig.JointCount];
            rig.EvaluateJoints(rig.NewPose(), Matrix.CreateScale(Scale), rest);
            float worstGap = 0f, worstOver = 0f; string where = "";
            for (int step = 0; step < 360; step++)
            {
                w.Steps(1);
                doll.ReadPose(pose, ref root);
                rig.EvaluateJoints(pose, root, joints);
                foreach (var name in new[] { "kneeL", "kneeR", "elbowL", "elbowR" })
                {
                    int j = rig.IndexOf(name);
                    var q = pose.Rotations[j];
                    float angle = 2f * MathF.Atan2(q.X, q.W);          // about the hinge
                    angle = MathHelper.WrapAngle(angle);
                    var limits = rig.Joints[j].Limits;
                    float over = Math.Max(limits.Min.X - angle, angle - limits.Max.X);
                    if (over > worstOver) { worstOver = over; where = $"{name} {MathHelper.ToDegrees(angle):0} at step {step}"; }
                }
                // The shin body is where the thigh body says the knee is.
                var thigh = w.Physics.GetPosition(doll.Body(RagdollPart.ThighL));
                var shin = w.Physics.GetPosition(doll.Body(RagdollPart.ShinL));
                worstGap = Math.Max(worstGap, Vector3.Distance(thigh, shin) - 0.75f);
            }
            Assert.True(worstOver < MathHelper.ToRadians(20f), where);
            Assert.True(worstGap < 0.1f, $"knee came apart by {worstGap:0.00}");
        }

        [Fact]
        public void Parts_of_one_group_that_are_told_to_ignore_each_other_do_not_push_apart()
        {
            var w = Make(Floor());
            BodySpec Ball(int index, uint ignore) => BodySpec.Sphere(0.3f, Middle + new Vector3(index * 0.1f, 2f, 0f)) with { GravityScale = 0f, Mass = 1f, CollisionGroup = 3, CollisionIndex = index, CollisionIgnore = ignore };
            var a = w.Physics.Create(Ball(0, 1u << 1)); var b = w.Physics.Create(Ball(1, 1u << 0));
            w.Seconds(0.5f);
            Assert.Equal(0f, w.Physics.GetVelocity(a).Length(), 3);
            w.Physics.Remove(b);
            w.Physics.Create(Ball(2, 0u));
            w.Seconds(0.5f);
            Assert.True(w.Physics.GetVelocity(a).Length() > 0.05f);
        }

        [Fact]
        public void Is_refused_whole_when_it_does_not_fit()
        {
            var w = Make(Floor(), cfg: new VoxelPhysicsConfig { MaxBodies = 20 });
            var rig = Rig();
            Assert.NotNull(Stand(w, rig, Middle, out _));
            Assert.Null(Stand(w, rig, Middle + new Vector3(3f, 0f, 0f), out _));
            Assert.Equal((Ragdoll.Parts, Ragdoll.Joints), (w.Physics.BodyCount, w.Physics.JointCount));
        }

        [Fact]
        public void Stepping_and_reading_a_ragdoll_does_not_allocate()
        {
            var w = Make(Floor()); var rig = Rig();
            var doll = Stand(w, rig, Middle, out _);
            doll.Push(RagdollPart.Torso, new Vector3(0f, 0f, 60f));
            var pose = rig.NewPose(); var root = Matrix.Identity;
            for (int i = 0; i < 120; i++) { w.Steps(1); doll.ReadPose(pose, ref root); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++) { w.Steps(1); doll.ReadPose(pose, ref root); }
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0L, 1024L);
        }
    }
}
