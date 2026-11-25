using System;
using System.IO;
using System.Linq;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>Pins down how the older .bvx sprite path relates to the engine's axes (see BvxLoader).</summary>
    public class BvxAxesTests
    {
        // Writes a .bvx the way Tools/VoxToBvx does: sprite (x, y, z) = vox (x, z, y); layout [frame][z][y][x]; palette entry i = colour of index i.
        static byte[] MakeBvx(VoxModel m, Color[] palette)
        {
            // m is in engine axes: (x, up, forward) with forward = size.y - 1 - vox.y. So vox (x, y, z) = (x, size.forward - 1 - fwd, up).
            int sx = m.SizeX, sy = m.SizeZ, sz = m.SizeY;       // sprite sizes: X, Y = vox Z (up), Z = vox Y... see below
            // VoxToBvx: bttyX = vox.X, bttyY = vox.Z (the vox model's up), bttyZ = vox.Y (the vox model's depth).
            int voxZ = m.SizeY, voxY = m.SizeZ;
            sx = m.SizeX; sy = voxZ; sz = voxY;
            var data = new byte[1052 + sx * sy * sz];
            "BVXF".Select(c => (byte)c).ToArray().CopyTo(data, 0); data[4] = 1;
            BitConverter.GetBytes((ushort)sx).CopyTo(data, 8); BitConverter.GetBytes((ushort)sy).CopyTo(data, 10); BitConverter.GetBytes((ushort)sz).CopyTo(data, 12);
            BitConverter.GetBytes((ushort)1).CopyTo(data, 14);
            for (int i = 1; i < palette.Length; i++) { data[28 + i * 4] = palette[i].R; data[29 + i * 4] = palette[i].G; data[30 + i * 4] = palette[i].B; data[31 + i * 4] = 255; }
            foreach (var v in m.Voxels)
            {
                int voxX = v.x, voxYv = m.SizeZ - 1 - v.z, voxZv = v.y;
                int bx = voxX, by = voxZv, bz = voxYv;                        // the older tool's swap
                int idx = Array.IndexOf(palette, v.color, 1);
                data[1052 + bz * sy * sx + by * sx + bx] = (byte)idx;
            }
            return data;
        }

        static VoxModel Knightish()
        {
            // A little model with a "sword" at low x on one side and a "face" at the high-forward side, so mirroring or facing mistakes cannot hide.
            var v = new System.Collections.Generic.List<(int, int, int, Color)>();
            for (int y = 0; y < 6; y++) v.Add((0, y, 2, Color.Silver));        // sword at the low-x side (the knight's right when facing +Z)
            for (int y = 2; y < 5; y++) for (int x = 2; x < 5; x++) v.Add((x, y, 3, Color.Gray));
            v.Add((3, 4, 4, Color.Red));                                       // the face: forward (+Z) and up
            return new VoxModel { Name = "k", SizeX = 6, SizeY = 6, SizeZ = 5, Voxels = v };
        }

        static VoxelSprite Load(byte[] bvx, bool engineAxes)
        {
            string name = "bvx_axes_" + Guid.NewGuid().ToString("N") + ".bvx";
            string path = Path.Combine(AppContext.BaseDirectory, name);
            File.WriteAllBytes(path, bvx);
            try { VoxelSprite s = null; BvxLoader.LoadSprite(name, ref s, engineAxes); return s; } finally { File.Delete(path); }
        }

        static System.Collections.Generic.List<(int, int, int, Color)> Voxels(AnimChunk c)
        {
            var l = new System.Collections.Generic.List<(int, int, int, Color)>();
            for (int z = 0; z < c.Z_SIZE; z++) for (int y = 0; y < c.Y_SIZE; y++) for (int x = 0; x < c.X_SIZE; x++)
                if (c.Voxels[x, y, z].Active) l.Add((x, y, z, c.Voxels[x, y, z].Color));
            return l;
        }

        [Fact]
        public void WithEngineAxesASpriteMatchesTheVoxImporterAndWithoutItIsMirroredFrontToBack()
        {
            var model = Knightish();
            var palette = new Color[] { Color.Transparent, Color.Silver, Color.Gray, Color.Red };
            var bvx = MakeBvx(model, palette);

            var engine = Load(bvx, engineAxes: true).AnimChunks[0];
            Assert.Equal((model.SizeX, model.SizeY, model.SizeZ), (engine.X_SIZE, engine.Y_SIZE, engine.Z_SIZE));
            Assert.Equal(model.Voxels.OrderBy(v => (v.Item3, v.Item2, v.Item1)).ToList(), Voxels(engine).OrderBy(v => (v.Item3, v.Item2, v.Item1)).ToList());

            // The default keeps the file's axes: the same voxels with depth reversed (a mirror), which CopySprite then undoes.
            var raw = Load(bvx, engineAxes: false).AnimChunks[0];
            var mirrored = model.Voxels.Select(v => (v.Item1, v.Item2, model.SizeZ - 1 - v.Item3, v.Item4)).OrderBy(v => (v.Item3, v.Item2, v.Item1)).ToList();
            Assert.Equal(mirrored, Voxels(raw).OrderBy(v => (v.Item3, v.Item2, v.Item1)).ToList());
        }

        [Fact]
        public void TheWorldCopyUndoesTheSwapSoAGameSpriteKeepsItsHandedness()
        {
            // CopySprite stamps sprite (x, y, z) at world (x, z, y). Chaining the older tool's swap with it gives vox (x, y, z) at world (x, y, z): the identity.
            var world = new VoxelWorld(2, 2, 2);
            var vox = new { X = 3, Y = 4, Z = 5 };
            var sprite = new AnimChunk(8, 8, 8, false);
            sprite.SetVoxel(vox.X, vox.Z, vox.Y, true, Color.Red);              // what VoxToBvx writes: sprite (x, vox.z, vox.y)
            world.CopySprite(10, 10, 10, sprite);
            Assert.True(world.GetVoxel(10 + vox.X, 10 + vox.Y, 10 + vox.Z).Active, "the voxel lands where MagicaVoxel had it, relative to the stamp point");
        }
    }
}
