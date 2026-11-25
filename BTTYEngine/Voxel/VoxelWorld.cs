using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BTTYEngine
{
    /// <summary>A single voxel edit: world cell plus the voxel before and after.</summary>
    public readonly record struct VoxelChange(int X, int Y, int Z, Voxel Before, Voxel After);

    public class VoxelWorld
    {
        public int X_CHUNKS = 25, Y_CHUNKS = 25, Z_CHUNKS = 1;
        public int X_SIZE;
        public int Y_SIZE;
        public int Z_SIZE;

        // Lighting parameters — any game can override these to control sun angle and colour.
        // BasicEffect Direction convention: the direction the light RAY travels (source → scene).
        // Side-scroller camera sits at +Z; visible faces have normals pointing toward +Z (normPZ)
        // OR upward (normPY for tops). BasicEffect computes max(0, dot(N, -Direction)) so:
        //   lighting top (+Y) faces  →  Direction.Y must be negative (sun coming from above)
        //   lighting front (+Z) faces →  Direction.Z must be negative (sun coming from +Z side)
        // Sun from upper-left at screen level: Y down, Z toward viewer.
        public Vector3 SunDirection = Vector3.Normalize(new Vector3(0.3f, -0.7f, -0.6f));
        public Color   SunColor     = new Color(220, 210, 190); // warm white sun (≈ 0.86 intensity)
        public Color   AmbientColor = new Color(100, 100, 120); // soft blue-grey sky fill (≈ 0.39)

        // ── Point lights ──────────────────────────────────────────────────
        public struct PointLight
        {
            public Vector3 Position;
            public Color   Color;
            public float   Radius;     // world-space radius of influence
            public float   Intensity;  // multiplier (1.0 = normal)
        }

        private const int MaxPointLights = 8;
        private readonly List<PointLight> _pointLights = new(MaxPointLights);
        public IReadOnlyList<PointLight> PointLights => _pointLights;

        public void ClearPointLights() => _pointLights.Clear();

        public void AddPointLight(PointLight light)
        {
            if (_pointLights.Count < MaxPointLights)
                _pointLights.Add(light);
        }

        const double REDRAW_INTERVAL = 10;

        public Chunk[, ,] Chunks;

        double redrawTime = 0;

        Queue<Chunk> updateQueue = new Queue<Chunk>();
        HashSet<Chunk> _inQueue  = new HashSet<Chunk>();

        public VoxelWorld()
        {
            Init();
        }
        public VoxelWorld(int xs, int ys, int zs)
        {
            X_CHUNKS = xs;
            Y_CHUNKS = ys;
            Z_CHUNKS = zs;

            Init();
        }

        void Init()
        {
            Chunks = new Chunk[X_CHUNKS, Y_CHUNKS, Z_CHUNKS];

           
            X_SIZE = X_CHUNKS * Chunk.X_SIZE;
            Y_SIZE = Y_CHUNKS * Chunk.Y_SIZE;
            Z_SIZE = Z_CHUNKS * Chunk.Z_SIZE;
        }

        /// <summary>Minimum time between rebuild batches. Default preserves the original 10 ms.</summary>
        public double RebuildIntervalMs = REDRAW_INTERVAL;
        /// <summary>Most chunks rebuilt per batch. Default 1 preserves the original behaviour; fire demos raise it.</summary>
        public int MaxRebuildsPerBatch = 1;
        /// <summary>Optional wall-clock cap per batch in ms (at least one chunk is always rebuilt). 0 = no cap.</summary>
        public double RebuildBudgetMs = 0;

        public int PendingRebuilds => updateQueue.Count;
        public long TotalRebuilds { get; private set; }
        public long TotalRebuildsQueued { get; private set; }
        public int LastBatchSize { get; private set; }

        /// <summary>Rebuilds queued chunk meshes within the configured limits. Returns how many were rebuilt. Headless-safe.</summary>
        public int ProcessRebuildQueue(double elapsedMs)
        {
            redrawTime += elapsedMs;
            LastBatchSize = 0;
            if (redrawTime <= RebuildIntervalMs || updateQueue.Count == 0) return 0;

            redrawTime = 0;
            long start = RebuildBudgetMs > 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            int max = Math.Max(1, MaxRebuildsPerBatch);
            int done = 0;
            while (done < max && updateQueue.Count > 0)
            {
                Chunk uC = updateQueue.Dequeue();
                _inQueue.Remove(uC);
                uC.UpdateMesh();
                done++;
                if (RebuildBudgetMs > 0 &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= RebuildBudgetMs) break;
            }
            TotalRebuilds += done;
            LastBatchSize = done;
            return done;
        }

        public void Update(GameTime gameTime, ICamera gameCamera)
        {
            ProcessRebuildQueue(gameTime.ElapsedGameTime.TotalMilliseconds);

            for (int z = 0; z < Z_CHUNKS; z++)
            {
                for (int y = 0; y < Y_CHUNKS; y++)
                {
                    for (int x = 0; x < X_CHUNKS; x++)
                    {
                        Chunk c = Chunks[x, y, z];
                        if (c == null) continue;
                        if (!gameCamera.BoundingFrustum.Intersects(c.boundingSphere))
                        {
                            if (c.Visible) c.Visible = false;
                        }
                        else
                        {
                            if (!c.Visible) c.Visible = true;
                        }
                    }
                }
            }
        }

        public void Explode(Vector3 pos, float radius)
        {

            BoundingSphere sphere = new BoundingSphere(pos, radius);
            int count = 0;
            for (float x = pos.X - radius; x < pos.X + radius; x += Voxel.SIZE)
                for (float y = pos.Y - radius; y < pos.Y + radius; y += Voxel.SIZE)
                    for (float z = pos.Z - radius; z < pos.Z + radius; z += Voxel.SIZE)
                    {
                        Vector3 screen = new Vector3(x, y, z);
                        Vector3 world = FromScreenSpace(screen);

                        if ((int)world.Z >= Z_SIZE - 1) continue;

                        if (sphere.Contains(screen) == ContainmentType.Contains)
                        {
                            Voxel v = GetVoxel(screen);
                            if (v.Active && (v.Destructable > 0 || v.Type == VoxelType.Ground))
                            {
                                SetVoxelActive((int)world.X, (int)world.Y, (int)world.Z, false);
                                if (Helper.Random.Next(count < 5 ? 5 : 100) == 1)
                                {
                                    ParticleController.Instance.Spawn(screen, new Vector3(-0.05f + ((float)Helper.Random.NextDouble() * 0.1f), -0.05f + ((float)Helper.Random.NextDouble() * 0.1f), -1f + ((float)Helper.Random.NextDouble() * 2f)), 0.5f, new Color(v.SR, v.SG, v.SB), 1000, false);
                                    count++;
                                }
                            }
                        }
                    }
        }

        public Vector3 FromScreenSpace(Vector3 screen)
        {
            Vector3 vox = new Vector3(screen.X / Voxel.SIZE, screen.Y / Voxel.SIZE, screen.Z / Voxel.SIZE);

            return vox;
        }

        public Vector3 ToScreenSpace(int x, int y, int z)
        {
            Vector3 screen = new Vector3(x * Voxel.SIZE, y * Voxel.SIZE, z * Voxel.SIZE);

            return screen;
        }

        public void CopySprite(int x, int y, int z, AnimChunk c)
        {
            for (int xx = 0; xx < c.X_SIZE; xx++)
            {
                for (int yy = 0; yy < c.Y_SIZE; yy++)
                {
                    for (int zz = 0; zz < c.Z_SIZE; zz++)
                    {
                        if (c.Voxels[xx, yy, zz].Active)
                        {
                            SetVoxel(x + xx, y + zz, z + yy, true, 1, VoxelType.Prefab, c.Voxels[xx, yy, zz].Color, new Color(c.Voxels[xx, yy, zz].Color.ToVector3() * 0.5f));
                        }
                    }
                }
            }

            AddToUpdateQueue(GetChunkAtWorldPosition(x,y,z));
            if(x>Chunk.X_SIZE) AddToUpdateQueue(GetChunkAtWorldPosition(x-1, y, z));

        }

        public void UpdateWorldMeshes()
        {
            foreach (Chunk c in Chunks)
            {
                if (c == null) continue;
                c.Visible = true;
                c.UpdateMesh();
            }
        }

        public void DoAsyncUpdate()
        {
            //waitingForUpdate = true;
            //waitingForUpdate = false;
        }

        /// <summary>Raised after any voxel changes through SetVoxel, SetVoxelActive or SetMaterial. Not raised for out-of-bounds calls.</summary>
        public event Action<VoxelChange> VoxelChanged;

        public void SetVoxel(int x, int y, int z, bool active, byte destruct, VoxelType type, Color top, Color side)
            => SetVoxel(x, y, z, active, destruct, type, top, side, 0);

        public void SetVoxel(int x, int y, int z, bool active, byte destruct, VoxelType type, Color top, Color side, byte material)
        {
            if (x < 0 || y < 0 || z < 0 || x >= X_SIZE || y >= Y_SIZE || z >= Z_SIZE) return;

            Chunk c = GetChunkAtWorldPosition(x, y, z);

            int lx = x & (Chunk.X_SIZE - 1), ly = y & (Chunk.Y_SIZE - 1), lz = z & (Chunk.Z_SIZE - 1);
            var handler = VoxelChanged;
            Voxel before = handler != null ? c.Voxels[lx, ly, lz] : default;

            // Chunk dimensions are powers of two, use bitmask to get the local voxel offset.
            c.SetVoxel(lx, ly, lz, active, destruct, type, top, side, material);

            c.Updated = true;

            handler?.Invoke(new VoxelChange(x, y, z, before, c.Voxels[lx, ly, lz]));
        }

        /// <summary>
        /// Queues the mesh rebuilds a change at this cell needs (its chunk, plus neighbours when it sits on a chunk edge).
        /// <see cref="SetVoxel(int,int,int,bool,byte,VoxelType,Color,Color)"/> deliberately does not queue, so bulk loads stay cheap;
        /// call this after editing a live world. <see cref="SetVoxelActive"/> already queues for itself.
        /// </summary>
        public void QueueRebuild(int x, int y, int z)
        {
            if (x < 0 || y < 0 || z < 0 || x >= X_SIZE || y >= Y_SIZE || z >= Z_SIZE) return;
            QueueChunksAffectedBy(GetChunkAtWorldPosition(x, y, z), x & (Chunk.X_SIZE - 1), y & (Chunk.Y_SIZE - 1), z & (Chunk.Z_SIZE - 1));
        }

        /// <summary>Changes only the material id. No mesh rebuild (material does not affect the mesh).</summary>
        public void SetMaterial(int x, int y, int z, byte material)
        {
            if (x < 0 || y < 0 || z < 0 || x >= X_SIZE || y >= Y_SIZE || z >= Z_SIZE) return;

            Chunk c = GetChunkAtWorldPosition(x, y, z);
            ref Voxel v = ref c.Voxels[x & (Chunk.X_SIZE - 1), y & (Chunk.Y_SIZE - 1), z & (Chunk.Z_SIZE - 1)];
            if (v.Material == material) return;

            Voxel before = v;
            v.Material = material;
            VoxelChanged?.Invoke(new VoxelChange(x, y, z, before, v));
        }

        public void SetVoxelActive(int x, int y, int z, bool active)
        {
            if (x < 0 || y < 0 || z < 0 || x >= X_SIZE || y >= Y_SIZE || z >= Z_SIZE) return;

            Chunk c = GetChunkAtWorldPosition(x, y, z);

            ref Voxel vox = ref c.Voxels[x & (Chunk.X_SIZE - 1), y & (Chunk.Y_SIZE - 1), z & (Chunk.Z_SIZE - 1)];
            Voxel before = vox;
            vox.Active = active;

            QueueChunksAffectedBy(c, x & (Chunk.X_SIZE - 1), y & (Chunk.Y_SIZE - 1), z & (Chunk.Z_SIZE - 1));

            VoxelChanged?.Invoke(new VoxelChange(x, y, z, before, vox));
        }

        public Voxel GetVoxel(int x, int y, int z)
        {
            if (x < 0 || y < 0 || z < 0 || x >= X_SIZE || y >= Y_SIZE || z >= Z_SIZE) return new Voxel();

            Chunk c = GetChunkAtWorldPosition(x, y, z);

            return c.Voxels[x & (Chunk.X_SIZE - 1), y & (Chunk.Y_SIZE - 1), z & (Chunk.Z_SIZE - 1)];
        }
        public Voxel GetVoxel(Vector3 screen)
        {
            screen = FromScreenSpace(screen);
            return GetVoxel((int)screen.X, (int)screen.Y, (int)screen.Z);
        }

        public float GetGroundHeight(Vector3 screen)
        {
            Vector3 voxSpace = FromScreenSpace(screen);
            int x = (int)voxSpace.X;
            int y = (int)voxSpace.Y;
            int z = (int)voxSpace.Z;

            for (int h = z; h < Chunk.Z_SIZE; h++)
            {
                Voxel v = GetVoxel(x, y, h);
                if (v.Active && CanCollideWith(v.Type))
                {
                    z = h;
                    break;
                }
            }

            return z * Voxel.SIZE;
        }

        public Chunk GetChunkAtWorldPosition(int x, int y, int z)
        {
            if (x < 0 || y < 0 || z < 0 || x >= X_SIZE || y >= Y_SIZE || z >= Z_SIZE) return null;

            // Compute chunk indices once to avoid repeated division.
            int cx = x / Chunk.X_SIZE;
            int cy = y / Chunk.Y_SIZE;
            int cz = z / Chunk.Z_SIZE;

            if (Chunks[cx, cy, cz] == null)
                Chunks[cx, cy, cz] = new Chunk(this, cx, cy, cz, false);

            return Chunks[cx, cy, cz];
        }



        public bool CanCollideWith(VoxelType voxelType)
        {
            switch (voxelType)
            {
                case VoxelType.Ground:
                case VoxelType.Leaf:
                case VoxelType.Prefab:
                case VoxelType.Tree:
                    return true;
                case VoxelType.Water:
                    return false;
                default:
                    return false;
            }

        }

        // A voxel's faces and ambient occlusion read at most one voxel away, so only neighbour chunks the voxel
        // touches (local coordinate on a chunk edge) need rebuilding. Interior edits rebuild one chunk, not 27.
        void QueueChunksAffectedBy(Chunk c, int lx, int ly, int lz)
        {
            int xl = lx == 0 ? -1 : 0, xh = lx == Chunk.X_SIZE - 1 ? 1 : 0;
            int yl = ly == 0 ? -1 : 0, yh = ly == Chunk.Y_SIZE - 1 ? 1 : 0;
            int zl = lz == 0 ? -1 : 0, zh = lz == Chunk.Z_SIZE - 1 ? 1 : 0;
            for (int dx = xl; dx <= xh; dx++)
                for (int dy = yl; dy <= yh; dy++)
                    for (int dz = zl; dz <= zh; dz++)
                    {
                        int cx = c.worldX + dx, cy = c.worldY + dy, cz = c.worldZ + dz;
                        if (cx < 0 || cy < 0 || cz < 0 || cx >= X_CHUNKS || cy >= Y_CHUNKS || cz >= Z_CHUNKS) continue;
                        AddToUpdateQueue(Chunks[cx, cy, cz]);
                    }
        }

        void AddToUpdateQueue(Chunk c)
        {
            if (c == null || !_inQueue.Add(c)) return;
            TotalRebuildsQueued++;
            c.Updated = true;
            updateQueue.Enqueue(c);
        }
    }
}
