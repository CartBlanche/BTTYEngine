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
