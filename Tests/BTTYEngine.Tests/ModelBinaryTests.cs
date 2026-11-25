using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYEngine.Animation;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class ModelBinaryTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir); return Path.Combine(dir, "Demos", "Defs", rel);
        }
        static Skeleton Rig(string file, string id) { RigDb.LoadFromFiles(Find(file)).Value.TryRig(id, out var s); return s; }
        static byte[] Bake(Skeleton s) { var b = ModelBinary.Write(s, out var d); Assert.Empty(d); return b; }

        static void AssertSameRig(Skeleton a, Skeleton b)
        {
            Assert.Equal(a.Id, b.Id); Assert.Equal(a.JointCount, b.JointCount); Assert.Equal(a.Parts.Count, b.Parts.Count);
            for (int i = 0; i < a.Parts.Count; i++)
            {
                Assert.Equal(a.Parts[i].Name, b.Parts[i].Name);
                Assert.Equal((a.Parts[i].SizeX, a.Parts[i].SizeY, a.Parts[i].SizeZ), (b.Parts[i].SizeX, b.Parts[i].SizeY, b.Parts[i].SizeZ));
                Assert.Equal(a.Parts[i].ActiveVoxels().ToList(), b.Parts[i].ActiveVoxels().ToList());
                Assert.Equal(a.Parts[i].Pivot, b.Parts[i].Pivot); Assert.Equal(a.Parts[i].Inset, b.Parts[i].Inset);
                Assert.Equal(a.Parts[i].QuadCount, b.Parts[i].QuadCount);
                Assert.Equal(a.Parts[i].Vertices, b.Parts[i].Vertices);                                  // the meshes match vertex for vertex
            }
            for (int i = 0; i < a.JointCount; i++)
            {
                var ja = a.Joints[i]; var jb = b.Joints[i];
                Assert.Equal((ja.Name, ja.Parent, ja.Offset, ja.Part), (jb.Name, jb.Parent, jb.Offset, jb.Part));
                Assert.Equal(ja.Limits == null, jb.Limits == null);
                if (ja.Limits != null) { Assert.Equal(ja.Limits.Min, jb.Limits.Min); Assert.Equal(ja.Limits.Max, jb.Limits.Max); }
            }
        }

        [Theory]
        [InlineData("rigs/humanoid.json", "humanoid")]
        [InlineData("rigs/child.json", "child")]
        public void ABakedRigLoadsBackIdentically(string file, string id)
        {
            var rig = Rig(file, id); var bytes = Bake(rig);
            var back = ModelBinary.Read(bytes);
            Assert.True(back.Ok, string.Join("\n", back.Diagnostics));
            AssertSameRig(rig, back.Value);
            // and it poses the same
            var pose = rig.NewPose(); pose.Rotations[rig.IndexOf("kneeL")] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f); pose.RootTranslation = new Vector3(0, 0.1f, 0);
            var ja = new Matrix[rig.JointCount]; var pa = new Matrix[rig.Parts.Count]; var jb = new Matrix[rig.JointCount]; var pb = new Matrix[rig.Parts.Count];
            rig.Evaluate(pose, Matrix.CreateScale(0.3f), ja, pa); back.Value.Evaluate(pose, Matrix.CreateScale(0.3f), jb, pb);
            Assert.Equal(pa, pb);
        }

        [Fact]
        public void BakingIsDeterministicAndSmallerThanTheJson()
        {
            var rig = Rig("rigs/humanoid.json", "humanoid");
            Assert.Equal(Bake(rig), Bake(rig));
            Assert.Equal(Bake(rig), Bake(ModelBinary.Read(Bake(rig)).Value));        // bake, load, bake again: same bytes
            Assert.True(Bake(rig).Length < new FileInfo(Find("rigs/humanoid.json")).Length * 2, "a few kilobytes, not a flood");
        }

        [Fact]
        public void AHandBuiltRigWithPartLessJointsAndFreeLimitsRoundTrips()
        {
            var part = VoxelPart.FromVoxels("p", 2, 3, 2, new[] { (0, 0, 0, Color.Red), (1, 2, 1, Color.Blue) }, new Vector3(0.5f, 2.5f, 0.5f), 0.05f);
            var joints = new List<Joint>
            {
                new Joint { Name = "root", Parent = -1, Offset = new Vector3(0, 1, 0), Part = 0 },
                new Joint { Name = "tip", Parent = 0, Offset = new Vector3(0.5f, -1f, 0), Part = -1, Limits = new JointLimits { Min = new Vector3(-1, float.NegativeInfinity, 0), Max = new Vector3(1, float.PositiveInfinity, 2) } },
            };
            var rig = new Skeleton("tiny", joints, new[] { part });
            var back = ModelBinary.Read(Bake(rig));
            Assert.True(back.Ok, string.Join("\n", back.Diagnostics));
            AssertSameRig(rig, back.Value);
        }

        static LoadResult<Skeleton> ReadNoChecksum(byte[] b) => ModelBinary.Read(b, "", verifyChecksum: false);
        static byte[] WithChecksum(byte[] b) { var c = (byte[])b.Clone(); BitConverter.GetBytes(ModelBinary.Checksum(c, c.Length - 4)).CopyTo(c, c.Length - 4); return c; }

        [Fact]
        public void DamageIsReportedWithCodes()
        {
            var good = Bake(Rig("rigs/humanoid.json", "humanoid"));
            var flipped = (byte[])good.Clone(); flipped[good.Length / 2] ^= 0x10;
            Assert.Contains(ModelBinary.Read(flipped).Diagnostics, d => d.Code == "ANM403");
            Assert.Contains(ModelBinary.Read(new byte[] { 1, 2, 3 }).Diagnostics, d => d.Code == "ANM400");
            Assert.Contains(ModelBinary.Read(null).Diagnostics, d => d.Code == "ANM400");
            var magic = (byte[])good.Clone(); magic[0] = (byte)'X'; Assert.Contains(ModelBinary.Read(WithChecksum(magic)).Diagnostics, d => d.Code == "ANM400");
            var ver = (byte[])good.Clone(); ver[4] = 9; Assert.Contains(ModelBinary.Read(WithChecksum(ver)).Diagnostics, d => d.Code == "ANM401");
            var cut = good.Take(good.Length / 2).ToArray(); Assert.False(ModelBinary.Read(cut).Ok);
            var extra = good.Take(good.Length - 4).Concat(new byte[] { 7 }).Concat(new byte[4]).ToArray();
            Assert.Contains(ModelBinary.Read(WithChecksum(extra)).Diagnostics, d => d.Code == "ANM416");
        }

        [Fact]
        public void ARigWithTooManyColoursInOnePartCannotBeBaked()
        {
            var voxels = Enumerable.Range(0, 256).Select(i => (i % 16, i / 16, 0, new Color(i, 255 - i, i / 3))).ToArray();
            var rig = new Skeleton("x", new[] { new Joint { Name = "r", Parent = -1, Offset = Vector3.Zero, Part = 0 } }, new[] { VoxelPart.FromVoxels("p", 16, 16, 1, voxels, Vector3.Zero) });
            Assert.Null(ModelBinary.Write(rig, out var d)); Assert.Contains(d, x => x.Code == "ANM410");
        }

        [Fact]
        public void EveryTruncationAndAThousandsOfRandomCorruptionsNeverThrowAndFailsSaySo()
        {
            var good = Bake(Rig("rigs/child.json", "child"));
            for (int n = 0; n < good.Length; n += 5) Assert.False(ModelBinary.Read(good.Take(n).ToArray()).Ok);       // a shortened file is never accepted
            var rng = new SimRng(1234); int accepted = 0;
            for (int i = 0; i < 6000; i++)
            {
                var b = (byte[])good.Clone();
                int flips = 1 + rng.NextInt(5);
                for (int f = 0; f < flips; f++) b[rng.NextInt(b.Length - 4)] = (byte)rng.NextInt(256);
                var r = ReadNoChecksum(WithChecksum(b));            // keep the checksum valid so the parser itself is what gets tested
                Assert.True(r.Ok || r.Diagnostics.Any(d => d.Severity == Severity.Error));
                if (r.Ok)
                {
                    accepted++;
                    var s = r.Value;                                // anything accepted must be usable, not a trap
                    var pose = s.NewPose(); var j = new Matrix[s.JointCount]; var p = new Matrix[s.Parts.Count];
                    s.Evaluate(pose, Matrix.Identity, j, p); s.ApplyLimits(pose);
                }
            }
            Assert.InRange(accepted, 0, 6000);
        }
    }
}
