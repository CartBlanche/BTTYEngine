using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>One axis aligned box of terrain in world units.</summary>
    public struct TerrainBox
    {
        public Vector3 Center;
        public Vector3 HalfExtents;
        public byte Material;
    }

    /// <summary>A reusable list of boxes (grows only while warming up).</summary>
    public sealed class TerrainBoxList
    {
        public TerrainBox[] Items = new TerrainBox[64];
        public int Count;
        public void Clear() => Count = 0;
        public void Add(in TerrainBox box)
        {
            if (Count == Items.Length) System.Array.Resize(ref Items, Items.Length * 2);
            Items[Count++] = box;
        }
    }

    /// <summary>The solid voxels of one chunk, copied out of the world so a builder is a pure function of its input.</summary>
    public sealed class ChunkSnapshot
    {
        public const int NX = Chunk.X_SIZE, NY = Chunk.Y_SIZE, NZ = Chunk.Z_SIZE, Count = NX * NY * NZ;
        /// <summary>Voxel index of the chunk's first voxel.</summary>
        public int OriginX, OriginY, OriginZ;
        /// <summary>Per voxel, index = (z * NY + y) * NX + x (chunk local).</summary>
        public readonly bool[] Solid = new bool[Count];
        public readonly byte[] Material = new byte[Count];
        public int SolidCount;

        public static int Index(int x, int y, int z) => (z * NY + y) * NX + x;
    }

    /// <summary>
    /// Turns the voxels of one chunk into collision shapes. Kept behind an interface so the representation can change (a mesh for floors, smoother
    /// ramps, another merge) without touching the rest of the adapter. Tests assert behaviour, never the box count.
    /// </summary>
    public interface ITerrainColliderBuilder
    {
        /// <summary>Appends the boxes that cover the solid voxels of the chunk (world units). A box never spans two materials.</summary>
        void Build(ChunkSnapshot chunk, TerrainBoxList output);
    }

    /// <summary>
    /// Greedy merge: runs along X, grown across Z, then Y, per material. A flat floor of one material is one box per chunk. Interior voxels are
    /// merged too, so a solid block is a single box. Not thread safe (it owns scratch space).
    /// </summary>
    public sealed class MergedBoxTerrainBuilder : ITerrainColliderBuilder
    {
        readonly bool[] _used = new bool[ChunkSnapshot.Count];

        public void Build(ChunkSnapshot c, TerrainBoxList output)
        {
            if (c.SolidCount == 0) return;
            System.Array.Clear(_used);
            const int NX = ChunkSnapshot.NX, NY = ChunkSnapshot.NY, NZ = ChunkSnapshot.NZ;
            for (int z = 0; z < NZ; z++)
                for (int y = 0; y < NY; y++)
                    for (int x = 0; x < NX; x++)
                    {
                        int i = ChunkSnapshot.Index(x, y, z);
                        if (!c.Solid[i] || _used[i]) continue;
                        byte m = c.Material[i];
                        int x1 = x; while (x1 + 1 < NX && Free(c, x1 + 1, y, z, m)) x1++;
                        int z1 = z;
                        while (z1 + 1 < NZ && RowFree(c, x, x1, y, z1 + 1, m)) z1++;
                        int y1 = y;
                        while (y1 + 1 < NY && SlabFree(c, x, x1, y1 + 1, z, z1, m)) y1++;
                        for (int zz = z; zz <= z1; zz++) for (int yy = y; yy <= y1; yy++) for (int xx = x; xx <= x1; xx++) _used[ChunkSnapshot.Index(xx, yy, zz)] = true;
                        float S = Voxel.SIZE, H = Voxel.HALF_SIZE;
                        var min = new Vector3((c.OriginX + x) * S - H, (c.OriginY + y) * S - H, (c.OriginZ + z) * S - H);
                        var max = new Vector3((c.OriginX + x1) * S + H, (c.OriginY + y1) * S + H, (c.OriginZ + z1) * S + H);
                        output.Add(new TerrainBox { Center = (min + max) * 0.5f, HalfExtents = (max - min) * 0.5f, Material = m });
                    }
        }

        bool Free(ChunkSnapshot c, int x, int y, int z, byte m) { int i = ChunkSnapshot.Index(x, y, z); return c.Solid[i] && !_used[i] && c.Material[i] == m; }
        bool RowFree(ChunkSnapshot c, int x0, int x1, int y, int z, byte m) { for (int x = x0; x <= x1; x++) if (!Free(c, x, y, z, m)) return false; return true; }
        bool SlabFree(ChunkSnapshot c, int x0, int x1, int y, int z0, int z1, byte m) { for (int z = z0; z <= z1; z++) if (!RowFree(c, x0, x1, y, z, m)) return false; return true; }
    }
}
