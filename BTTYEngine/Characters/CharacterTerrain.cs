using System;
using System.Collections.Generic;
using BTTYEngine.Animation;
using BTTYEngine.Fluids;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>What a walking character needs to know about the world it is in. Must not allocate.</summary>
    public interface ICharacterTerrain : IGroundProbe
    {
        /// <summary>The surface a character stands on at x, z.</summary>
        float HeightAt(float x, float z);
        /// <summary>Whether a character standing at <paramref name="fromGround"/> may step to x, z.</summary>
        bool Walkable(float x, float z, float fromGround);
        /// <summary>The water surface in the column at x, z, or -1 when there is none.</summary>
        float WaterSurfaceAt(float x, float z);
        /// <summary>How the water is moving at a character's feet.</summary>
        Vector3 CurrentAt(Vector3 position);
    }

    /// <summary>A voxel world, with its water if it has any, as ground for characters.</summary>
    public sealed class VoxelCharacterTerrain : ICharacterTerrain
    {
        readonly VoxelWorld _world;

        public VoxelCharacterTerrain(VoxelWorld world) { _world = world ?? throw new ArgumentNullException(nameof(world)); }

        public FluidSim Fluid { get; set; }
        /// <summary>The tallest ledge walked up.</summary>
        public float MaxStep { get; set; } = Voxel.SIZE * 1.05f;
        /// <summary>A material that is overhead cover and not ground (leaves), or -1 for none. <see cref="HeightAt"/> looks through it.</summary>
        public int OverheadMaterial { get; set; } = -1;
        /// <summary>Columns (voxel x, z) nobody may walk into, for props the voxels know nothing of.</summary>
        public HashSet<(int, int)> Blocked { get; } = new HashSet<(int, int)>();

        static int Column(float w) => (int)MathF.Round(w / Voxel.SIZE);

        public float HeightAt(float x, float z) => ColumnTop(Column(x), Column(z));

        float ColumnTop(int ix, int iz)
        {
            for (int y = _world.Y_SIZE - 1; y >= 0; y--)
            {
                var v = _world.GetVoxel(ix, y, iz);
                if (v.Active && v.Material != OverheadMaterial) return y * Voxel.SIZE + Voxel.HALF_SIZE;
            }
            return 0f;
        }

        /// <summary>Inside the world (a column in from its edge), not blocked, and no more than <see cref="MaxStep"/> up.</summary>
        public bool Walkable(float x, float z, float fromGround)
        {
            int ix = Column(x), iz = Column(z);
            if (ix < 1 || iz < 1 || ix > _world.X_SIZE - 2 || iz > _world.Z_SIZE - 2) return false;
            if (Blocked.Contains((ix, iz))) return false;
            return ColumnTop(ix, iz) - fromGround <= MaxStep;
        }

        public float WaterSurfaceAt(float x, float z)
        {
            if (Fluid == null) return -1f;
            int ix = Column(x), iz = Column(z);
            for (int y = _world.Y_SIZE - 1; y >= 0; y--)
            {
                int level = Fluid.Level(ix, y, iz);
                if (level > 0) return (y - 0.5f) * Voxel.SIZE + level / (float)FluidSim.MaxLevel * Voxel.SIZE;
                if (_world.GetVoxel(ix, y, iz).Active) break;
            }
            return -1f;
        }

        public Vector3 CurrentAt(Vector3 position) =>
            Fluid == null ? Vector3.Zero : Fluid.CurrentAt(Column(position.X), Column(position.Y) + 1, Column(position.Z));

        // For foot placement: the top of the highest voxel in the column that is not above the search window.
        public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit)
        {
            int ix = Column(x), iz = Column(z);
            int y0 = Math.Min(_world.Y_SIZE - 1, (int)MathF.Floor(topY / Voxel.SIZE) + 1);
            for (int y = y0; y >= 0; y--)
                if (_world.GetVoxel(ix, y, iz).Active)
                {
                    float h = y * Voxel.SIZE + Voxel.HALF_SIZE;
                    if (h > topY) continue;
                    hit = new GroundHit(h, Vector3.UnitY); return h >= bottomY;
                }
            hit = default; return false;
        }
    }
}
