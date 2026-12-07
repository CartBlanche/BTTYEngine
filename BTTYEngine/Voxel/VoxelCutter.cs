using System.Collections.Generic;
using BTTYEngine.Defs;

namespace BTTYEngine
{
    public enum CutResult : byte { None, Damaged, Removed }

    /// <summary>
    /// Cutting voxels with a tool. A material's <c>chopHits</c> says how many hits remove one of its voxels (0 = it cannot be cut). Damage is kept per
    /// voxel until it is removed or becomes another material (a change of colour, such as scorching, keeps it). The game decides what was hit and what happens around it (chips, anything above falling).
    /// </summary>
    public sealed class VoxelCutter
    {
        readonly VoxelWorld _world;
        readonly DefinitionDb _db;
        readonly Dictionary<long, int> _hits = new Dictionary<long, int>();

        public VoxelCutter(VoxelWorld world, DefinitionDb db)
        {
            _world = world; _db = db;
            _world.VoxelChanged += c => { if (!c.After.Active || c.Before.Material != c.After.Material) _hits.Remove(Key(c.X, c.Y, c.Z)); };
        }

        static long Key(int x, int y, int z) => ((long)x << 40) | ((long)y << 20) | (uint)z;

        public CutResult Hit(int x, int y, int z)
        {
            if (x < 0 || y < 0 || z < 0 || x >= _world.X_SIZE || y >= _world.Y_SIZE || z >= _world.Z_SIZE) return CutResult.None;
            var v = _world.GetVoxel(x, y, z);
            if (!v.Active) return CutResult.None;
            int needed = _db.Material(v.Material)?.ChopHits ?? 0;
            if (needed <= 0) return CutResult.None;
            long key = Key(x, y, z);
            _hits.TryGetValue(key, out int hits);
            if (++hits < needed) { _hits[key] = hits; return CutResult.Damaged; }
            _hits.Remove(key);
            _world.SetVoxelActive(x, y, z, false);
            return CutResult.Removed;
        }

        public void Reset() => _hits.Clear();
    }
}
