using BTTYEngine.Physics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    /// <summary>
    /// The physics tests run alone (not in parallel with other test classes): they are CPU heavy, and the allocation tests elsewhere measure
    /// per-thread bytes, which a busy machine can disturb (JIT tier-up on the measuring thread).
    /// </summary>
    [CollectionDefinition(VoxelPhysicsTestKit.CollectionName, DisableParallelization = true)]
    public sealed class VoxelPhysicsCollection { }

    /// <summary>Shared set-up for the voxel physics adapter tests: a flat stone floor, a clock and a stepping helper. Headless.</summary>
    static class VoxelPhysicsTestKit
    {
        public const string CollectionName = "VoxelPhysics";
        public static readonly Color C = new Color(90, 90, 90);
        /// <summary>The top of the flat floor made by <see cref="Floor"/> (floor voxels are y 0 to FloorTopIndex).</summary>
        public const int FloorTopIndex = 3;
        public const float FloorSurface = FloorTopIndex * Voxel.SIZE + Voxel.HALF_SIZE;   // 1.75

        public static VoxelWorld Floor(int xc = 2, int yc = 2, int zc = 2, byte material = 0)
        {
            var w = new VoxelWorld(xc, yc, zc);
            for (int x = 0; x < w.X_SIZE; x++)
                for (int z = 0; z < w.Z_SIZE; z++)
                    for (int y = 0; y <= FloorTopIndex; y++)
                        w.SetVoxel(x, y, z, true, 0, VoxelType.Ground, C, C, material);
            return w;
        }

        public static void Block(VoxelWorld w, int x0, int y0, int z0, int x1, int y1, int z1, byte material = 0)
        {
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                w.SetVoxel(x, y, z, true, 0, VoxelType.Ground, C, C, material);
        }

        public static void Clear(VoxelWorld w, int x0, int y0, int z0, int x1, int y1, int z1)
        {
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                w.SetVoxelActive(x, y, z, false);
        }

        public sealed class Rig
        {
            public SimClock Clock = new SimClock(1);
            public VoxelPhysics Physics;
            /// <summary>Runs this many physics steps (each is two base ticks of the 120 Hz clock).</summary>
            public void Steps(int n) { for (int i = 0; i < n * Physics.Divisor; i++) Clock.StepOne(); }
            public void Seconds(float s) => Steps((int)System.MathF.Round(s * 60f));
        }

        public static Rig Make(VoxelWorld w, Defs.DefinitionDb db = null, VoxelPhysicsConfig cfg = null)
        {
            var r = new Rig();
            r.Physics = new VoxelPhysics(w, db, cfg);
            r.Clock.Add(r.Physics);
            return r;
        }
    }
}
