using System;
using BTTYEngine.Animation;

namespace BTTYEngine.Chemistry
{
    /// <summary>
    /// Grip under a point in a voxel world: the surface material's dry friction, less what water takes off (per material), times any
    /// slippery coating. Materials with no friction data report no grip, so nothing changes for them. Read on the main thread only,
    /// between simulation steps (the chemistry layer is not thread safe).
    /// </summary>
    public sealed class ChemistryGripProbe : IGripProbe
    {
        readonly VoxelWorld _world; readonly Defs.DefinitionDb _db; readonly ChemistrySim _sim;

        public ChemistryGripProbe(VoxelWorld world, Defs.DefinitionDb db, ChemistrySim sim)
        { _world = world; _db = db; _sim = sim; }

        public bool TryGrip(float x, float z, float surfaceY, out float mu)
        {
            mu = 0f;
            int ix = (int)MathF.Round(x / Voxel.SIZE), iz = (int)MathF.Round(z / Voxel.SIZE);
            int iy = (int)MathF.Round((surfaceY - Voxel.HALF_SIZE) / Voxel.SIZE); // the voxel whose top is the surface
            if (ix < 0 || iy < 0 || iz < 0) return false;
            var v = _world.GetVoxel(ix, iy, iz);
            if (!v.Active || v.Material == 0) return false;
            var m = _db.Material(v.Material);
            if (m == null || m.Friction <= 0f) return false;
            float wet = _sim.WetLevel(ix, iy, iz) / 255f;
            mu = m.Friction * (1f - m.SlipWet * wet) * _sim.SlickGrip(ix, iy, iz);
            return true;
        }
    }
}
