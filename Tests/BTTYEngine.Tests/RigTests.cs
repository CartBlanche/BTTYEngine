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
    public class RigTests
    {
        static Skeleton Humanoid()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir);
            var r = RigDb.LoadFromFiles(Path.Combine(dir, "Demos", "Defs", "rigs", "humanoid.json"));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            Assert.True(r.Value.TryRig("humanoid", out var s));
            return s;
        }

        static LoadResult<RigDb> Load(string json) => RigDb.Load(("t.json", new MemoryStream(Encoding.UTF8.GetBytes(json))));

        const float Eps = 1e-3f;
        static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < Eps, $"expected {expected} got {actual}");

        // ---- loading and validation

        [Fact]
        public void HumanoidLoadsWithAllPartsAndJoints()
        {
            var s = Humanoid();
            Assert.Equal(15, s.JointCount);          // 13 jointed parts plus a wrist pivot on each arm
            Assert.Equal(13, s.Parts.Count);
            Assert.Equal(0, s.IndexOf("hips"));
            Assert.True(s.IndexOf("kneeL") > s.IndexOf("hipL"));     // parents come first
            Assert.True(s.TotalQuads > 300);
        }

        [Theory]
        [InlineData("{ nope", "ANM001")]
        [InlineData("{\"rigs\":[{\"parts\":[],\"joints\":[]}]}", "ANM002")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[{\"name\":\"a\",\"size\":[0,1,1],\"color\":\"#FFFFFF\"}],\"joints\":[{\"name\":\"j\",\"parent\":\"\",\"offset\":[0,0,0]}]}]}", "ANM012")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[{\"name\":\"a\",\"size\":[1,1,1],\"color\":\"red\"}],\"joints\":[{\"name\":\"j\",\"parent\":\"\",\"offset\":[0,0,0]}]}]}", "ANM013")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[{\"name\":\"a\",\"size\":[2,2,2],\"color\":\"#FFFFFF\",\"pivot\":[9,0,0]}],\"joints\":[{\"name\":\"j\",\"parent\":\"\",\"offset\":[0,0,0]}]}]}", "ANM015")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[{\"name\":\"a\",\"size\":[2,2,2],\"color\":\"#FFFFFF\",\"marks\":[{\"at\":[5,0,0],\"color\":\"#000000\"}]}],\"joints\":[{\"name\":\"j\",\"parent\":\"\",\"offset\":[0,0,0]}]}]}", "ANM016")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[],\"joints\":[{\"name\":\"a\",\"parent\":\"\",\"offset\":[0,0,0]},{\"name\":\"a\",\"parent\":\"a\",\"offset\":[0,0,0]}]}]}", "ANM021")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[],\"joints\":[{\"name\":\"a\",\"parent\":\"b\",\"offset\":[0,0,0]},{\"name\":\"b\",\"parent\":\"a\",\"offset\":[0,0,0]}]}]}", "ANM022")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[],\"joints\":[{\"name\":\"a\",\"parent\":\"\",\"offset\":[0,0,0]},{\"name\":\"b\",\"parent\":\"\",\"offset\":[0,0,0]}]}]}", "ANM023")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[],\"joints\":[{\"name\":\"a\",\"parent\":\"\",\"offset\":[0,0]}]}]}", "ANM024")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[],\"joints\":[{\"name\":\"a\",\"parent\":\"\",\"offset\":[0,0,0],\"part\":\"ghost\"}]}]}", "ANM025")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[{\"name\":\"p\",\"size\":[1,1,1],\"color\":\"#FFFFFF\"}],\"joints\":[{\"name\":\"a\",\"parent\":\"\",\"offset\":[0,0,0],\"part\":\"p\"},{\"name\":\"b\",\"parent\":\"a\",\"offset\":[0,0,0],\"part\":\"p\"}]}]}", "ANM026")]
        [InlineData("{\"rigs\":[{\"id\":\"r\",\"parts\":[],\"joints\":[]}]}", "ANM027")]
        public void ReportsErrors(string json, string code)
        {
            var r = Load(json);
            Assert.False(r.Ok);
            Assert.Null(r.Value);
            Assert.Contains(r.Diagnostics, d => d.Code == code && d.Severity == Severity.Error);
        }

        [Fact]
        public void InsetShrinksAPartSidewaysAboutItsPivotAxisOnly()
        {
            var plain = VoxelPart.Box("a", 4, 6, 4, Color.Red, new Vector3(1.5f, 5.5f, 1.5f));
            var inset = VoxelPart.Box("a", 4, 6, 4, Color.Red, new Vector3(1.5f, 5.5f, 1.5f), null, 0.1f);
            Assert.Equal(plain.VertexCount, inset.VertexCount);
            var c = plain.PivotInMesh;
            for (int i = 0; i < plain.VertexCount; i++)
            {
                var p = plain.Vertices[i].position; var q = inset.Vertices[i].position;
                Assert.Equal(c.X + (p.X - c.X) * 0.9f, q.X, 4);
                Assert.Equal(c.Z + (p.Z - c.Z) * 0.9f, q.Z, 4);
                Assert.Equal(p.Y, q.Y, 5);
            }
            Assert.Equal(plain.PivotInMesh, inset.PivotInMesh);          // the pivot itself does not move
        }

        [Fact]
        public void InsetOutsideTheAllowedRangeIsAnError()
        {
            var r = Load("{\"rigs\":[{\"id\":\"r\",\"parts\":[{\"name\":\"a\",\"size\":[2,2,2],\"color\":\"#FFFFFF\",\"inset\":0.5}],\"joints\":[{\"name\":\"j\",\"parent\":\"\",\"offset\":[0,0,0],\"part\":\"a\"}]}]}");
            Assert.Contains(r.Diagnostics, d => d.Code == "ANM017");
        }

        [Fact]
        public void UnusedPartIsAWarningNotAnError()
        {
            var r = Load("{\"rigs\":[{\"id\":\"r\",\"parts\":[{\"name\":\"spare\",\"size\":[1,1,1],\"color\":\"#FFFFFF\"}],\"joints\":[{\"name\":\"j\",\"parent\":\"\",\"offset\":[0,0,0]}]}]}");
            Assert.True(r.Ok);
            Assert.Contains(r.Diagnostics, d => d.Code == "ANM030" && d.Severity == Severity.Warning);
        }

        // ---- forward kinematics: the things the spike has to prove

        static Matrix[] Joints(Skeleton s) => new Matrix[s.JointCount];
        static Matrix[] Parts(Skeleton s) => new Matrix[s.Parts.Count];

        [Fact]
        public void RestPoseStandsOnTheFloorAndIsSymmetric()
        {
            var s = Humanoid(); var pose = s.NewPose();
            var j = Joints(s); var p = Parts(s);
            s.Evaluate(pose, Matrix.Identity, j, p);
            // Feet: each foot part's lowest vertex should sit on y = 0 (13 cells of leg = 6.5 world units).
            float lowest = float.MaxValue;
            for (int i = 0; i < s.Parts.Count; i++)
                foreach (var v in s.Parts[i].Vertices) lowest = Math.Min(lowest, Vector3.Transform(v.position, p[i]).Y);
            Assert.Equal(0f, lowest, 2);
            Near(new Vector3(-s.Joints[s.IndexOf("hipR")].Offset.X, 0, 0), s.Joints[s.IndexOf("hipL")].Offset);
        }

        [Fact]
        public void APartTurnsAboutItsPivotAndTheJointDoesNotMove()
        {
            var s = Humanoid(); var j = Joints(s); var p = Parts(s);
            int elbow = s.IndexOf("elbowL"), arm = s.Joints[elbow].Part;
            var rest = s.NewPose(); s.Evaluate(rest, Matrix.Identity, j, p);
            var jointRest = j[elbow].Translation;
            var pivotRest = Vector3.Transform(s.Parts[arm].PivotInMesh, p[arm]);
            Near(jointRest, pivotRest);                                  // the pivot is at the joint

            var bent = s.NewPose();
            bent.Rotations[elbow] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathHelper.ToRadians(110));
            s.Evaluate(bent, Matrix.Identity, j, p);
            Near(jointRest, j[elbow].Translation);                       // the joint itself does not move
            Near(jointRest, Vector3.Transform(s.Parts[arm].PivotInMesh, p[arm]));   // and the part's pivot is still exactly on it

            // But the rest of the forearm has swung: its far end is no longer straight below the joint.
            float lowestY = s.Parts[arm].Vertices.Min(v => Vector3.Transform(v.position, p[arm]).Y);
            Assert.True(lowestY > jointRest.Y - 5 * Voxel.SIZE + 0.3f);
        }

        [Fact]
        public void ChildrenFollowTheirParentsAndBoneLengthsNeverChange()
        {
            var s = Humanoid(); var j = Joints(s); var p = Parts(s);
            var rng = new SimRng(77);
            for (int trial = 0; trial < 200; trial++)
            {
                var pose = s.NewPose();
                for (int i = 0; i < s.JointCount; i++)
                    pose.Rotations[i] = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(rng.NextFloat(-1.5f, 1.5f), rng.NextFloat(-1.5f, 1.5f), rng.NextFloat(-1.5f, 1.5f)));
                s.Evaluate(pose, Matrix.CreateScale(1.7f) * Matrix.CreateTranslation(3, 1, -2), j, p);
                for (int i = 1; i < s.JointCount; i++)
                {
                    float expected = s.Joints[i].Offset.Length() * 1.7f;
                    float actual = Vector3.Distance(j[i].Translation, j[s.Joints[i].Parent].Translation);
                    Assert.True(Math.Abs(expected - actual) < 1e-3f, $"joint {s.Joints[i].Name}: {expected} vs {actual}");
                }
            }
        }

        [Fact]
        public void RotatingAParentCarriesTheWholeLimb()
        {
            var s = Humanoid(); var j = Joints(s); var p = Parts(s);
            int hip = s.IndexOf("hipL"), ankle = s.IndexOf("ankleL");
            s.Evaluate(s.NewPose(), Matrix.Identity, j, p);
            var ankleRest = j[ankle].Translation; var hipPos = j[hip].Translation;
            var swing = s.NewPose();
            swing.Rotations[hip] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathHelper.ToRadians(-90));   // swing the whole leg forward
            s.Evaluate(swing, Matrix.Identity, j, p);
            float legLength = (ankleRest - hipPos).Length();
            Near(hipPos + new Vector3(0, 0, legLength), j[ankle].Translation);     // straight out in front (+Z)
        }

        [Fact]
        public void RootTranslationMovesEverythingTogether()
        {
            var s = Humanoid(); var j1 = Joints(s); var p1 = Parts(s); var j2 = Joints(s); var p2 = Parts(s);
            s.Evaluate(s.NewPose(), Matrix.Identity, j1, p1);
            var moved = s.NewPose(); moved.RootTranslation = new Vector3(0, 0.4f, 0);
            s.Evaluate(moved, Matrix.Identity, j2, p2);
            for (int i = 0; i < s.JointCount; i++) Near(j1[i].Translation + new Vector3(0, 0.4f, 0), j2[i].Translation);
        }

        // ---- batching

        [Fact]
        public void BatcherPutsEveryPartVertexInThePlaceItsMatrixSays()
        {
            var s = Humanoid(); var j = Joints(s); var p = Parts(s);
            var pose = s.NewPose(); pose.Rotations[s.IndexOf("shoulderR")] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.9f);
            s.Evaluate(pose, Matrix.CreateTranslation(2, 0, 3), j, p);
            var b = new RigBatcher(); b.Begin(); b.Add(s, p);
            Assert.Equal(s.TotalVertices, b.VertexCount);
            Assert.Equal(1, b.BatchCount);
            var batch = b.Batches[0];
            int v = 0;
            for (int part = 0; part < s.Parts.Count; part++)
                foreach (var src in s.Parts[part].Vertices)
                {
                    Near(Vector3.Transform(src.position, p[part]), batch.Vertices[v].position);
                    Assert.True(Math.Abs(batch.Vertices[v].normal.Length() - 1f) < 1e-3f);
                    Assert.Equal(src.color, batch.Vertices[v].color);
                    v++;
                }
            // Indices stay inside the batch and form whole quads.
            for (int i = 0; i < batch.QuadCount * 6; i++) Assert.InRange((int)batch.Indices[i], 0, batch.VertexCount - 1);
        }

        [Fact]
        public void ACrowdSplitsIntoBatchesThatFitSixteenBitIndices()
        {
            var s = Humanoid(); var j = Joints(s); var p = Parts(s);
            s.Evaluate(s.NewPose(), Matrix.Identity, j, p);
            var b = new RigBatcher(); b.Begin();
            for (int i = 0; i < 100; i++) b.Add(s, p);
            Assert.Equal(100 * s.TotalVertices, b.VertexCount);
            Assert.True(b.BatchCount > 1);
            foreach (var batch in b.Batches.Take(b.BatchCount)) Assert.InRange(batch.VertexCount, 1, RigBatch.MaxVertices);
        }

        [Fact]
        public void ReusingTheBatcherStartsFromScratch()
        {
            var s = Humanoid(); var j = Joints(s); var p = Parts(s);
            s.Evaluate(s.NewPose(), Matrix.Identity, j, p);
            var b = new RigBatcher();
            b.Begin(); for (int i = 0; i < 50; i++) b.Add(s, p);
            b.Begin(); b.Add(s, p);
            Assert.Equal(s.TotalVertices, b.VertexCount);
        }
    }
}
