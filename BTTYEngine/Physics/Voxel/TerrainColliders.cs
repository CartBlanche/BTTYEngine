using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using System;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using BNum = System.Numerics;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// Static collision for the voxel world, built lazily per chunk and only where bodies are (design 3). Each merged box becomes its own static
    /// (not one compound per chunk: BEPU reduces a compound pair to four contacts and prefers penetrating ones, so a crate resting on the floor
    /// lost its speculative contact with a wall in the same chunk and hit it late and deep). A chunk's colliders are built synchronously
    /// before the step that needs it, rebuilt when a voxel in it becomes solid or open, and dropped when no body has been near for a while.
    /// All BEPU work happens on the main thread.
    /// </summary>
    internal sealed class TerrainColliders : IDisposable
    {
        readonly VoxelWorld _world;
        readonly Simulation _sim;
        readonly BufferPool _pool;
        readonly PhysicsShared _shared;
        readonly ITerrainColliderBuilder _builder;
        readonly ChunkSnapshot _snapshot = new ChunkSnapshot();
        readonly TerrainBoxList _boxes = new TerrainBoxList();
        readonly int _nx, _ny, _nz;

        enum State : byte { Unbuilt, Empty, Solid }
        readonly State[] _state;
        readonly bool[] _dirty;
        readonly StaticHandle[][] _statics;
        readonly TypedIndex[][] _shapes;
        readonly long[] _lastNear;
        readonly int[] _built;                 // chunk indices that currently hold a static or an empty mark
        int _builtCount;

        public int BuiltChunkCount => _builtCount;
        public long BuildCount { get; private set; }
        public long RebuildCount { get; private set; }
        public double LastBuildMs { get; private set; }
        public double TotalBuildMs { get; private set; }

        public TerrainColliders(VoxelWorld world, Simulation sim, BufferPool pool, PhysicsShared shared, ITerrainColliderBuilder builder)
        {
            _world = world; _sim = sim; _pool = pool; _shared = shared; _builder = builder;
            _nx = world.X_CHUNKS; _ny = world.Y_CHUNKS; _nz = world.Z_CHUNKS;
            int n = _nx * _ny * _nz;
            _state = new State[n]; _dirty = new bool[n]; _statics = new StaticHandle[n][]; _shapes = new TypedIndex[n][]; _lastNear = new long[n]; _built = new int[n];
            shared.XChunks = _nx; shared.YChunks = _ny; shared.ZChunks = _nz; shared.ChunkMaterials = new byte[n][]; shared.ChunkSolid = new bool[n][];
            world.VoxelChanged += OnVoxelChanged;
        }

        public void Dispose()
        {
            _world.VoxelChanged -= OnVoxelChanged;
            for (int i = _builtCount - 1; i >= 0; i--) Retire(_built[i]);
        }

        int Index(int cx, int cy, int cz) => (cz * _ny + cy) * _nx + cx;

        static bool IsSolid(in Voxel v, VoxelWorld w) => v.Active && w.CanCollideWith(v.Type);

        void OnVoxelChanged(VoxelChange c)
        {
            int cx = c.X / Chunk.X_SIZE, cy = c.Y / Chunk.Y_SIZE, cz = c.Z / Chunk.Z_SIZE;
            int i = Index(cx, cy, cz);
            if (_state[i] == State.Unbuilt) return;
            bool before = IsSolid(c.Before, _world), after = IsSolid(c.After, _world);
            if (before != after) { _dirty[i] = true; return; }
            // Same solidity: only the material may have changed. The shape is the same, so just keep the material grid current.
            var grid = _shared.ChunkMaterials[i];
            if (after && grid != null) grid[ChunkSnapshot.Index(c.X - cx * Chunk.X_SIZE, c.Y - cy * Chunk.Y_SIZE, c.Z - cz * Chunk.Z_SIZE)] = c.After.Material;
        }

        /// <summary>
        /// Makes sure every chunk the box touches has a current collider and marks them as in use at <paramref name="tick"/>.
        /// Returns true if any chunk was rebuilt (as opposed to built for the first time), so the caller can wake bodies resting on it.
        /// </summary>
        public bool Require(BNum.Vector3 min, BNum.Vector3 max, long tick)
        {
            const float S = Voxel.SIZE, H = Voxel.HALF_SIZE;
            int x0 = Clamp((int)MathF.Floor((min.X + H) / S) / Chunk.X_SIZE, _nx), x1 = Clamp((int)MathF.Floor((max.X + H) / S) / Chunk.X_SIZE, _nx);
            int y0 = Clamp((int)MathF.Floor((min.Y + H) / S) / Chunk.Y_SIZE, _ny), y1 = Clamp((int)MathF.Floor((max.Y + H) / S) / Chunk.Y_SIZE, _ny);
            int z0 = Clamp((int)MathF.Floor((min.Z + H) / S) / Chunk.Z_SIZE, _nz), z1 = Clamp((int)MathF.Floor((max.Z + H) / S) / Chunk.Z_SIZE, _nz);
            if (max.X < -H || max.Y < -H || max.Z < -H) return false;
            bool rebuilt = false;
            for (int cz = z0; cz <= z1; cz++) for (int cy = y0; cy <= y1; cy++) for (int cx = x0; cx <= x1; cx++)
            {
                int i = Index(cx, cy, cz);
                _lastNear[i] = tick;
                if (_state[i] == State.Unbuilt) Build(cx, cy, cz, i, false);
                else if (_dirty[i]) { Build(cx, cy, cz, i, true); rebuilt = true; }
            }
            return rebuilt;
        }

        static int Clamp(int v, int n) => v < 0 ? 0 : v >= n ? n - 1 : v;

        /// <summary>Drops the colliders of chunks nothing has been near since <paramref name="idleBefore"/>, and those that are stale and unwatched.</summary>
        public void RetireIdle(long idleBefore, long tick)
        {
            for (int k = _builtCount - 1; k >= 0; k--)
            {
                int i = _built[k];
                if (_lastNear[i] < idleBefore || (_dirty[i] && _lastNear[i] < tick)) Retire(i);
            }
        }

        /// <summary>The world-space bounds of a chunk.</summary>
        public static void ChunkBounds(int cx, int cy, int cz, out BNum.Vector3 min, out BNum.Vector3 max)
        {
            const float S = Voxel.SIZE, H = Voxel.HALF_SIZE;
            min = new BNum.Vector3(cx * Chunk.X_SIZE * S - H, cy * Chunk.Y_SIZE * S - H, cz * Chunk.Z_SIZE * S - H);
            max = new BNum.Vector3((cx + 1) * Chunk.X_SIZE * S - H, (cy + 1) * Chunk.Y_SIZE * S - H, (cz + 1) * Chunk.Z_SIZE * S - H);
        }

        // ----------------------------------------------------------------------------------------------------------------

        void Build(int cx, int cy, int cz, int i, bool rebuild)
        {
            long t0 = Stopwatch.GetTimestamp();
            if (_state[i] == State.Solid) RemoveStatic(i);
            else if (_state[i] == State.Unbuilt) _built[_builtCount++] = i;

            Snapshot(cx, cy, cz, i);
            _boxes.Clear();
            _builder.Build(_snapshot, _boxes);
            _dirty[i] = false;
            if (_boxes.Count == 0) { _state[i] = State.Empty; _shared.ChunkMaterials[i] = null; _shared.ChunkSolid[i] = null; }
            else
            {
                AddStatics(i);
                _state[i] = State.Solid;
            }
            BuildCount++; if (rebuild) RebuildCount++;
            LastBuildMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds; TotalBuildMs += LastBuildMs;
        }

        void Snapshot(int cx, int cy, int cz, int i)
        {
            var s = _snapshot;
            s.OriginX = cx * Chunk.X_SIZE; s.OriginY = cy * Chunk.Y_SIZE; s.OriginZ = cz * Chunk.Z_SIZE; s.SolidCount = 0;
            var chunk = _world.Chunks[cx, cy, cz];
            if (chunk == null) { Array.Clear(s.Solid); Array.Clear(s.Material); return; }
            byte[] grid = _shared.ChunkMaterials[i] ??= new byte[ChunkSnapshot.Count];
            bool[] solidGrid = _shared.ChunkSolid[i] ??= new bool[ChunkSnapshot.Count];
            for (int z = 0; z < ChunkSnapshot.NZ; z++)
                for (int y = 0; y < ChunkSnapshot.NY; y++)
                    for (int x = 0; x < ChunkSnapshot.NX; x++)
                    {
                        ref readonly Voxel v = ref chunk.Voxels[x, y, z];
                        int k = ChunkSnapshot.Index(x, y, z);
                        bool solid = IsSolid(v, _world);
                        s.Solid[k] = solid; s.Material[k] = solid ? v.Material : (byte)0; grid[k] = s.Material[k]; solidGrid[k] = solid;
                        if (solid) s.SolidCount++;
                    }
        }

        void AddStatics(int i)
        {
            int n = _boxes.Count;
            var handles = new StaticHandle[n]; var shapes = new TypedIndex[n];
            for (int b = 0; b < n; b++)
            {
                ref var box = ref _boxes.Items[b];
                var he = box.HalfExtents;
                shapes[b] = _sim.Shapes.Add(new Box(he.X * 2f, he.Y * 2f, he.Z * 2f));
                handles[b] = _sim.Statics.Add(new StaticDescription(new BNum.Vector3(box.Center.X, box.Center.Y, box.Center.Z), shapes[b]));
            }
            _statics[i] = handles; _shapes[i] = shapes;
        }

        void Retire(int i)
        {
            if (_state[i] == State.Solid) RemoveStatic(i);
            _state[i] = State.Unbuilt; _dirty[i] = false; _shared.ChunkMaterials[i] = null; _shared.ChunkSolid[i] = null;
            for (int k = 0; k < _builtCount; k++)
                if (_built[k] == i) { _built[k] = _built[--_builtCount]; break; }
        }

        void RemoveStatic(int i)
        {
            var handles = _statics[i]; var shapes = _shapes[i];
            for (int b = 0; b < handles.Length; b++) { _sim.Statics.Remove(handles[b]); _sim.Shapes.Remove(shapes[b]); }
            _statics[i] = null; _shapes[i] = null;
        }
    }
}
