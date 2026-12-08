using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine
{
    /// <summary>The first solid cell a straight segment enters, walking the grid cell by cell so nothing thin is stepped over. Cells are centred on multiples of <see cref="Voxel.SIZE"/>. No allocation.</summary>
    public static class VoxelRaycast
    {
        /// <param name="t">How far along from <paramref name="from"/> to <paramref name="to"/> the cell is entered, 0 to 1.</param>
        public static bool Segment(VoxelWorld world, Vector3 from, Vector3 to, out float t, out Point3 cell)
        {
            // Grid space, where cell i covers i to i + 1.
            var a = from / Voxel.SIZE + new Vector3(0.5f); var d = to / Voxel.SIZE + new Vector3(0.5f) - a;
            int x = (int)MathF.Floor(a.X), y = (int)MathF.Floor(a.Y), z = (int)MathF.Floor(a.Z);
            int sx = MathF.Sign(d.X), sy = MathF.Sign(d.Y), sz = MathF.Sign(d.Z);
            float dx = sx == 0 ? float.MaxValue : 1f / MathF.Abs(d.X), dy = sy == 0 ? float.MaxValue : 1f / MathF.Abs(d.Y), dz = sz == 0 ? float.MaxValue : 1f / MathF.Abs(d.Z);
            float nx = sx == 0 ? float.MaxValue : (sx > 0 ? x + 1 - a.X : a.X - x) * dx;
            float ny = sy == 0 ? float.MaxValue : (sy > 0 ? y + 1 - a.Y : a.Y - y) * dy;
            float nz = sz == 0 ? float.MaxValue : (sz > 0 ? z + 1 - a.Z : a.Z - z) * dz;
            t = 0f;
            while (t <= 1f)
            {
                if (world.GetVoxel(x, y, z).Active) { cell = new Point3(x, y, z); return true; }
                if (nx <= ny && nx <= nz) { t = nx; nx += dx; x += sx; }
                else if (ny <= nz) { t = ny; ny += dy; y += sy; }
                else { t = nz; nz += dz; z += sz; }
            }
            t = 1f; cell = default;
            return false;
        }
    }

    /// <summary>A cell's place in a voxel world.</summary>
    public readonly record struct Point3(int X, int Y, int Z);
}
