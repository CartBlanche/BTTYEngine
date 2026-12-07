using BepuPhysics;
using BepuPhysics.Collidables;
using System;
using System.Numerics;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// The arrays the narrow phase reads on worker threads. The main thread fills them before the step and the workers only read them (and write
    /// their own event buffer), so nothing here needs a lock. Indexed by BEPU body handle value, which is small and reused.
    /// </summary>
    internal sealed class PhysicsShared
    {
        public Simulation Simulation;

        // Per body handle.
        public float[] Friction = new float[16];
        /// <summary>Grip of the surface under the body (from the grip probe), or below 0 when there is no data and the terrain material decides.</summary>
        public float[] Grip = new float[16];
        public byte[] Material = new byte[16];
        public int[] SlotOfHandle = new int[16];
        public bool[] Kinematic = new bool[16];
        /// <summary>Set by the narrow phase when a ball rests on terrain this step: 1 + the ground's material (0 = not touching). Cleared by the main thread.</summary>
        public int[] Ground = new int[16];
        public bool[] Rolls = new bool[16];
        /// <summary>Per body spring damping ratio for spring bounce (negative = the body does not bounce).</summary>
        public float[] BounceDamping = new float[16];
        /// <summary>True when bounce comes from the contact spring (BEPU's own recipe) instead of the adapter's velocity reflection.</summary>
        public bool SpringBounce;
        public float BounceFrequency = 6f;

        // Per material id.
        public readonly float[] MaterialFriction = new float[256];
        public float DefaultFriction = 0.6f;

        // Terrain: per chunk material grids (null where no collider is built), chunk-local index as in ChunkSnapshot.
        public byte[][] ChunkMaterials = Array.Empty<byte[]>();
        public bool[][] ChunkSolid = Array.Empty<bool[]>();
        public int XChunks, YChunks, ZChunks;

        // Push contacts a worker saw this step (kinematic pusher against a dynamic body). One buffer per worker; the main thread merges them.
        public struct PushRecord { public int PusherSlot, BodySlot; public Vector3 Normal; public float Pressing; }
        public PushRecord[][] Push = { new PushRecord[64] };
        public int[] PushCount = new int[1];

        // Hard contacts a worker saw this step, above the speed threshold. One buffer per worker, fixed capacity: when full, further hits are
        // dropped and counted. SlotB is -1 for terrain. The main thread merges, orders and de-duplicates them (cooldown) after the step.
        public struct ImpactRecord { public int SlotA, SlotB; public Vector3 Point, Normal; public float Speed; public byte MaterialA, MaterialB; }
        public ImpactRecord[][] Impact = { new ImpactRecord[1] };
        public int[] ImpactCount = new int[1];
        public int[] ImpactDropped = new int[1];
        public float MinImpactSpeed = 1.5f, StepDt = 1f / 60f;

        public void ConfigureWorkers(int workers, int pushCapacity, int impactCapacity)
        {
            Push = new PushRecord[workers][]; PushCount = new int[workers];
            Impact = new ImpactRecord[workers][]; ImpactCount = new int[workers]; ImpactDropped = new int[workers];
            for (int i = 0; i < workers; i++) { Push[i] = new PushRecord[pushCapacity]; Impact[i] = new ImpactRecord[impactCapacity]; }
        }

        public void EnsureHandleCapacity(int handleValue)
        {
            if (handleValue < Friction.Length) return;
            int n = Math.Max(Friction.Length * 2, handleValue + 1);
            Array.Resize(ref Friction, n); Array.Resize(ref Grip, n); Array.Resize(ref Material, n); Array.Resize(ref SlotOfHandle, n); Array.Resize(ref Kinematic, n); Array.Resize(ref Ground, n); Array.Resize(ref Rolls, n); Array.Resize(ref BounceDamping, n);
        }

        /// <summary>The material of the terrain voxel containing the world point (0 when there is none or no collider is built there).</summary>
        public byte TerrainMaterialAt(Vector3 p)
        {
            const float S = Voxel.SIZE, H = Voxel.HALF_SIZE;
            int vx = (int)MathF.Floor((p.X + H) / S), vy = (int)MathF.Floor((p.Y + H) / S), vz = (int)MathF.Floor((p.Z + H) / S);
            if (vx < 0 || vy < 0 || vz < 0) return 0;
            int cx = vx / Chunk.X_SIZE, cy = vy / Chunk.Y_SIZE, cz = vz / Chunk.Z_SIZE;
            if (cx >= XChunks || cy >= YChunks || cz >= ZChunks) return 0;
            var grid = ChunkMaterials[(cz * YChunks + cy) * XChunks + cx];
            if (grid == null) return 0;
            return grid[ChunkSnapshot.Index(vx - cx * Chunk.X_SIZE, vy - cy * Chunk.Y_SIZE, vz - cz * Chunk.Z_SIZE)];
        }

        /// <summary>True when the world point lies in a solid terrain voxel whose chunk has a collider built. Unbuilt chunks read as open.</summary>
        public bool TerrainSolidAt(Vector3 p)
        {
            const float S = Voxel.SIZE, H = Voxel.HALF_SIZE;
            int vx = (int)MathF.Floor((p.X + H) / S), vy = (int)MathF.Floor((p.Y + H) / S), vz = (int)MathF.Floor((p.Z + H) / S);
            if (vx < 0 || vy < 0 || vz < 0) return false;
            int cx = vx / Chunk.X_SIZE, cy = vy / Chunk.Y_SIZE, cz = vz / Chunk.Z_SIZE;
            if (cx >= XChunks || cy >= YChunks || cz >= ZChunks) return false;
            var grid = ChunkSolid[(cz * YChunks + cy) * XChunks + cx];
            return grid != null && grid[ChunkSnapshot.Index(vx - cx * Chunk.X_SIZE, vy - cy * Chunk.Y_SIZE, vz - cz * Chunk.Z_SIZE)];
        }

        /// <summary>
        /// A contact on a face with solid voxel on both sides is a seam between two merged boxes, not a surface: a body sliding over it would catch
        /// on the edge (a ghost collision). A contact point can sit on the border of several face cells (the top edge of a seam face, the edge of a
        /// step), so the cells around it are sampled: the contact is a ghost only when none of them is a real surface (solid behind, open in front)
        /// and at least one is a seam.
        /// </summary>
        public bool IsInternalFace(Vector3 point, Vector3 outward)
        {
            float ax = MathF.Abs(outward.X), ay = MathF.Abs(outward.Y), az = MathF.Abs(outward.Z);
            const float eps = 0.02f, nudge = 0.1f;
            Vector3 n, t1, t2;
            if (ax > 0.97f) { n = new Vector3(MathF.Sign(outward.X), 0, 0); t1 = Vector3.UnitY; t2 = Vector3.UnitZ; }
            else if (ay > 0.97f) { n = new Vector3(0, MathF.Sign(outward.Y), 0); t1 = Vector3.UnitX; t2 = Vector3.UnitZ; }
            else if (az > 0.97f) { n = new Vector3(0, 0, MathF.Sign(outward.Z)); t1 = Vector3.UnitX; t2 = Vector3.UnitY; }
            else return false;
            bool seam = false;
            for (int k = 0; k < 5; k++)
            {
                Vector3 p = k == 0 ? point : k == 1 ? point + t1 * eps : k == 2 ? point - t1 * eps : k == 3 ? point + t2 * eps : point - t2 * eps;
                bool back = TerrainSolidAt(p - n * nudge), front = TerrainSolidAt(p + n * nudge);
                if (back && !front) return false;      // a real surface is under the contact
                if (back && front) seam = true;
            }
            return seam;
        }

        public float FrictionOfMaterial(byte material)
        {
            float f = MaterialFriction[material];
            return f > 0f ? f : DefaultFriction;
        }
    }
}
