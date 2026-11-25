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
    public class VoxFileTests
    {
        static VoxModel Model(string name, int sx, int sy, int sz, params (int, int, int, Color)[] v) => new VoxModel { Name = name, SizeX = sx, SizeY = sy, SizeZ = sz, Voxels = v };
        static byte[] Bytes(params VoxModel[] models) { var b = VoxFile.Write(models, out var d); Assert.Empty(d); return b; }
        static LoadResult<IReadOnlyList<VoxModel>> Read(byte[] b) => VoxFile.Read(new MemoryStream(b));

        static readonly Color Red = new Color(200, 30, 30), Blue = new Color(20, 40, 220), Green = new Color(10, 200, 10);

        [Fact]
        public void ModelsRoundTripWithNamesSizesVoxelsAndColours()
        {
            var head = Model("head", 4, 5, 6, (0, 0, 0, Red), (3, 4, 5, Blue), (1, 2, 3, Green));
            var arm = Model("upperArmL", 2, 8, 2, (1, 7, 1, Blue));
            var r = Read(Bytes(head, arm));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            Assert.Equal(new[] { "head", "upperArmL" }, r.Value.Select(m => m.Name));
            Assert.Equal((4, 5, 6), (r.Value[0].SizeX, r.Value[0].SizeY, r.Value[0].SizeZ));
            Assert.Equal(head.Voxels.OrderBy(v => v).ToList(), r.Value[0].Voxels.OrderBy(v => v).ToList());
            Assert.Equal(arm.Voxels.ToList(), r.Value[1].Voxels.ToList());
        }

        [Fact]
        public void AxesAreRotatedNotMirroredAndUpIsUp()
        {
            // Write one voxel at engine (x=1, y=2 up, z=3 forward); in the file it must sit at vox (1, size.y-1-3, 2): MagicaVoxel's Z is up.
            var bytes = Bytes(Model("m", 4, 5, 6, (1, 2, 3, Red)));
            int xyzi = FindTag(bytes, "XYZI");
            Assert.Equal((byte)1, bytes[xyzi + 12 + 4]);                      // x
            Assert.Equal((byte)(6 - 1 - 3), bytes[xyzi + 12 + 5]);            // y (depth)
            Assert.Equal((byte)2, bytes[xyzi + 12 + 6]);                      // z (up)
            var back = Read(bytes).Value[0];
            Assert.Equal((4, 5, 6), (back.SizeX, back.SizeY, back.SizeZ));
            Assert.Equal((1, 2, 3), (back.Voxels[0].x, back.Voxels[0].y, back.Voxels[0].z));
        }

        static int FindTag(byte[] b, string tag) { for (int i = 0; i + 4 <= b.Length; i++) if (b[i] == tag[0] && b[i + 1] == tag[1] && b[i + 2] == tag[2] && b[i + 3] == tag[3]) return i; return -1; }

        [Fact]
        public void AFileWithoutSceneGraphNamesGetsDefaultNames()
        {
            var bytes = Bytes(Model("a", 2, 2, 2, (0, 0, 0, Red)));
            int trn = FindTag(bytes, "nTRN");
            int len = bytes.Length - trn;                                      // drop everything from the scene graph on, then the palette is gone too
            var cut = bytes.Take(trn).ToArray();
            // rebuild MAIN's children size to match
            BitConverter.GetBytes(cut.Length - 20).CopyTo(cut, 16);
            var r = Read(cut);
            Assert.True(r.Ok);
            Assert.Equal("model0", r.Value[0].Name);
            Assert.Contains(r.Diagnostics, d => d.Code == "ANM509" && d.Severity == Severity.Warning);     // no palette: grey ramp
        }

        [Theory]
        [InlineData(0, "ANM500")]
        public void BadMagicIsReported(int _, string code)
        {
            var b = Bytes(Model("a", 2, 2, 2, (0, 0, 0, Red))); b[0] = (byte)'X';
            var r = Read(b); Assert.False(r.Ok); Assert.Contains(r.Diagnostics, d => d.Code == code);
        }

        [Fact]
        public void UnsupportedVersionEmptyFileAndVoxelProblemsAreReported()
        {
            var good = Bytes(Model("a", 2, 2, 2, (0, 0, 0, Red)));
            var v = (byte[])good.Clone(); BitConverter.GetBytes(99).CopyTo(v, 4);
            Assert.Contains(Read(v).Diagnostics, d => d.Code == "ANM501");
            Assert.Contains(Read(new byte[3]).Diagnostics, d => d.Code == "ANM500");
            Assert.Contains(Read(good.Take(good.Length / 2).ToArray()).Diagnostics, d => d.Code == "ANM502" || d.Code == "ANM508");

            var big = (byte[])good.Clone(); int size = FindTag(big, "SIZE"); BitConverter.GetBytes(300).CopyTo(big, size + 12);
            Assert.Contains(Read(big).Diagnostics, d => d.Code == "ANM503");

            var outside = (byte[])good.Clone(); int xyzi = FindTag(outside, "XYZI"); outside[xyzi + 12 + 4] = 9;     // x = 9 in a 2-wide model
            Assert.Contains(Read(outside).Diagnostics, d => d.Code == "ANM504");

            var zero = (byte[])good.Clone(); zero[FindTag(zero, "XYZI") + 12 + 7] = 0;                              // colour index 0
            Assert.Contains(Read(zero).Diagnostics, d => d.Code == "ANM505");
        }

        [Fact]
        public void TooManyColoursCannotBeWritten()
        {
            var voxels = Enumerable.Range(0, 256).Select(i => (i % 16, i / 16, 0, new Color(i, i / 2, 255 - i))).ToArray();
            var b = VoxFile.Write(new[] { Model("a", 16, 16, 1, voxels) }, out var d);
            Assert.Null(b); Assert.Contains(d, x => x.Code == "ANM510");
        }

        [Fact]
        public void EveryTruncationAndRandomCorruptionReturnsDiagnosticsAndNeverThrows()
        {
            var good = Bytes(Model("head", 5, 5, 5, (0, 0, 0, Red), (4, 4, 4, Blue), (2, 2, 2, Green)), Model("leg", 3, 6, 3, (1, 1, 1, Red)));
            for (int n = 0; n < good.Length; n += 3) Read(good.Take(n).ToArray());           // must not throw
            var rng = new SimRng(31);
            for (int i = 0; i < 4000; i++)
            {
                var b = (byte[])good.Clone();
                int flips = 1 + rng.NextInt(4);
                for (int f = 0; f < flips; f++) b[rng.NextInt(b.Length)] = (byte)rng.NextInt(256);
                var r = Read(b);
                Assert.True(r.Ok || r.Diagnostics.Any(d => d.Severity == Severity.Error), "a failed read must say why");
            }
        }
    }
}

namespace BTTYEngine.Tests
{
    public class VoxPartRigTests
    {
        static string Find(string rel)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Demos", "Defs", rel))) dir = Path.GetDirectoryName(dir);
            Assert.NotNull(dir); return Path.Combine(dir, "Demos", "Defs", rel);
        }
        static readonly System.Text.Json.JsonSerializerOptions Opt = new System.Text.Json.JsonSerializerOptions { ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true, PropertyNameCaseInsensitive = true };

        static Stream S(string json) => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));

        static Func<string, string, Stream> Files(params (string name, byte[] data)[] files) =>
            (rig, rel) => files.Where(f => f.name == rel).Select(f => (Stream)new MemoryStream(f.data)).FirstOrDefault();

        static string OneJointRig(string partJson) =>
            "{\"rigs\":[{\"id\":\"r\",\"parts\":[" + partJson + "],\"joints\":[{\"name\":\"root\",\"parent\":\"\",\"offset\":[0,0,0],\"part\":\"p\"}]}]}";

        static byte[] OneModel(string name, int sx, int sy, int sz) =>
            VoxFile.Write(new[] { new VoxModel { Name = name, SizeX = sx, SizeY = sy, SizeZ = sz, Voxels = new[] { (0, 0, 0, new Color(200, 30, 30)), (sx - 1, sy - 1, sz - 1, new Color(30, 30, 200)) } } }, out _);

        [Fact]
        public void APartCanTakeItsVoxelsFromAVoxModel()
        {
            var r = RigDb.Load(Files(("p.vox", OneModel("head", 3, 3, 3))), ("r.json", S(OneJointRig("{\"name\":\"p\",\"vox\":{\"file\":\"p.vox\",\"model\":\"head\"},\"pivot\":[1,0,1]}"))));
            Assert.True(r.Ok, string.Join("\n", r.Diagnostics));
            r.Value.TryRig("r", out var rig);
            Assert.Equal(2 * 6, rig.Parts[0].QuadCount);                    // two separate voxels, six faces each
            Assert.Equal((3, 3, 3), (rig.Parts[0].SizeX, rig.Parts[0].SizeY, rig.Parts[0].SizeZ));
        }

        [Fact]
        public void VoxProblemsAreReportedWithTheirCodes()
        {
            string Part(string extra) => "{\"name\":\"p\"," + extra + "}";
            var ok = Files(("p.vox", OneModel("head", 3, 3, 3)), ("big.vox", OneModel("huge", 40, 4, 4)), ("bad.vox", new byte[] { 1, 2, 3, 4, 5 }));
            LoadResult<RigDb> Load(string part, Func<string, string, Stream> open) => RigDb.Load(open, ("r.json", S(OneJointRig(part))));
            Assert.Contains(Load(Part("\"vox\":{\"file\":\"missing.vox\",\"model\":\"head\"}"), ok).Diagnostics, d => d.Code == "ANM033");
            Assert.Contains(Load(Part("\"vox\":{\"file\":\"bad.vox\",\"model\":\"head\"}"), ok).Diagnostics, d => d.Code == "ANM033");
            Assert.Contains(Load(Part("\"vox\":{\"file\":\"p.vox\"}"), ok).Diagnostics, d => d.Code == "ANM033");
            Assert.Contains(Load(Part("\"vox\":{\"file\":\"p.vox\",\"model\":\"head\"}"), null).Diagnostics, d => d.Code == "ANM033");     // no way to open files
            Assert.Contains(Load(Part("\"vox\":{\"file\":\"p.vox\",\"model\":\"nope\"}"), ok).Diagnostics, d => d.Code == "ANM034" && d.Message.Contains("head"));
            Assert.Contains(Load(Part("\"vox\":{\"file\":\"p.vox\",\"model\":\"head\"},\"size\":[2,2,2],\"color\":\"#FFFFFF\""), ok).Diagnostics, d => d.Code == "ANM035");
            Assert.Contains(Load(Part("\"vox\":{\"file\":\"big.vox\",\"model\":\"huge\"}"), ok).Diagnostics, d => d.Code == "ANM036");
        }

        [Fact]
        public void TheHumanoidBuiltFromVoxModelsPosesAndMeshesLikeTheBoxVersion()
        {
            // Export every box part of the humanoid to a .vox, then point a copy of the rig at it: same joints, same limits, same look.
            string jsonPath = Find("rigs/humanoid.json");
            var boxRig = RigDb.LoadFromFiles(jsonPath).Value; boxRig.TryRig("humanoid", out var box);
            var models = box.Parts.Select(p => new VoxModel { Name = p.Name, SizeX = p.SizeX, SizeY = p.SizeY, SizeZ = p.SizeZ, Voxels = p.ActiveVoxels().ToList() }).ToList();
            var vox = VoxFile.Write(models, out var wd); Assert.Empty(wd);

            var file = System.Text.Json.JsonSerializer.Deserialize<RigFile>(File.ReadAllText(jsonPath), Opt);
            foreach (var p in file.Rigs[0].Parts) { p.Vox = new VoxRefEntry { File = "humanoid.vox", Model = p.Name }; p.Size = null; p.Color = null; p.Marks = null; }
            var copy = RigDb.Load(Files(("humanoid.vox", vox)), ("r.json", S(System.Text.Json.JsonSerializer.Serialize(file))));
            Assert.True(copy.Ok, string.Join("\n", copy.Diagnostics));
            copy.Value.TryRig("humanoid", out var fromVox);

            Assert.Equal(box.JointCount, fromVox.JointCount);
            for (int i = 0; i < box.Parts.Count; i++)
            {
                Assert.Equal(box.Parts[i].QuadCount, fromVox.Parts[i].QuadCount);
                Assert.Equal(box.Parts[i].ActiveVoxels().ToList(), fromVox.Parts[i].ActiveVoxels().ToList());      // already in x, y, z order
                Assert.Equal(box.Parts[i].PivotInMesh, fromVox.Parts[i].PivotInMesh);
                Assert.Equal(box.Parts[i].Inset, fromVox.Parts[i].Inset);
            }
            var pose = box.NewPose(); pose.Rotations[box.IndexOf("kneeL")] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.7f);
            var a = new Matrix[box.JointCount]; var pa = new Matrix[box.Parts.Count]; var b = new Matrix[box.JointCount]; var pb = new Matrix[box.Parts.Count];
            box.Evaluate(pose, Matrix.Identity, a, pa); fromVox.Evaluate(pose, Matrix.Identity, b, pb);
            for (int i = 0; i < pa.Length; i++) Assert.Equal(pa[i], pb[i]);
            for (int i = 0; i < box.JointCount; i++) Assert.Equal(box.Joints[i].Limits?.Max, fromVox.Joints[i].Limits?.Max);
        }
    }
}
