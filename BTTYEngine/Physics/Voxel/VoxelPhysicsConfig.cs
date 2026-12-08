using Microsoft.Xna.Framework;

namespace BTTYEngine.Physics
{
    /// <summary>Tuning for <see cref="VoxelPhysics"/>. World units are metres, y is up.</summary>
    public sealed class VoxelPhysicsConfig
    {
        public Vector3 Gravity = new Vector3(0f, -9.81f, 0f);
        /// <summary>Solver velocity iterations per substep.</summary>
        public int VelocityIterations = 4;
        public int Substeps = 2;
        /// <summary>The physics steps on every base tick that is a multiple of this (2 = 60 Hz, as the fluid).</summary>
        public int Divisor = 2;
        /// <summary>Most dynamic bodies. At the cap the oldest expendable body is recycled before a request fails.</summary>
        public int MaxBodies = 256;
        /// <summary>Most joints between bodies.</summary>
        public int MaxJoints = 128;
        /// <summary>Most kinematic bodies (heroes).</summary>
        public int MaxKinematic = 16;
        /// <summary>A terrain chunk with no body near for this long loses its collider.</summary>
        public float ChunkIdleSeconds = 4f;
        public float DefaultFriction = 0.6f;
        public float DefaultDensity = 500f;
        /// <summary>Bodies that fall below this height are removed and reported.</summary>
        public float WorldFloorY = -20f;
        /// <summary>Bodies this far (world units) outside the world's horizontal extent are removed.</summary>
        public float OutsideMargin = 50f;
        /// <summary>Approach speed (metres per second along the contact normal) above which a contact reports an impact.</summary>
        public float MinImpactSpeed = 1.5f;
        /// <summary>The same pair reports at most once in this many seconds.</summary>
        public float ImpactCooldownSeconds = 0.15f;
        /// <summary>Capacity of the impact event buffer per worker, per step; further events are dropped and counted.</summary>
        public int EventBufferCapacity = 128;
        /// <summary>How the terrain is turned into shapes. Null = <see cref="MergedBoxTerrainBuilder"/>.</summary>
        public ITerrainColliderBuilder TerrainBuilder;
        public string SystemName = "physics.voxel";
    }
}
