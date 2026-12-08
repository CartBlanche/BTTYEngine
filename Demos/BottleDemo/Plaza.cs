using BTTYEngine;
using Microsoft.Xna.Framework;

namespace BottleDemo
{
    /// <summary>
    /// The shop plaza of beat 9 as grey boxes (Design_TrailerPlaza.md, step P1): ground, shopfronts, a pergola, waist-high planters, a raised broken slab with
    /// a wreck on it and tall backdrop buildings. Positions are voxel indices; the plaza runs north along +Z.
    /// </summary>
    static class Plaza
    {
        public const int GroundTop = 2;
        /// <summary>A planter's rim is this many voxels above the ground: waist high.</summary>
        public const int PlanterHeight = 2;

        static VoxelWorld _world;
        static byte _solid, _overhead;

        /// <summary>The planters a bottle stands on (voxel x, z).</summary>
        public static readonly (int X, int Z)[] BottleSpots = { (45, 48), (54, 66), (40, 80) };

        public static void Build(VoxelWorld world, byte solid, byte overhead)
        {
            _world = world; _solid = solid; _overhead = overhead;
            // Paving, in two greys so movement over it can be seen.
            for (int x = 0; x < world.X_SIZE; x++)
                for (int z = 0; z < world.Z_SIZE; z++)
                {
                    var c = ((x / 4 + z / 4) & 1) == 0 ? new Color(96, 100, 104) : new Color(86, 90, 96);
                    Box(x, 0, z, x, GroundTop, z, c);
                }
            Shopfront(18, 20, 100, +1);
            Shopfront(76, 20, 100, -1);
            // Pergola: square posts and a grid of beams overhead.
            var rust = new Color(112, 78, 62);
            foreach (int x in new[] { 28, 38 })
                foreach (int z in new[] { 38, 50, 62 })
                    Box(x, GroundTop + 1, z, x, GroundTop + 9, z, rust);
            foreach (int x in new[] { 28, 33, 38 }) Box(x, GroundTop + 10, 38, x, GroundTop + 10, 62, rust, _overhead);
            foreach (int z in new[] { 38, 44, 50, 56, 62 }) Box(28, GroundTop + 10, z, 38, GroundTop + 10, z, rust, _overhead);
            // Planters: long ones lying along the plaza, to run past with the bottle at hand, and two stubby ones.
            Planter(44, 44, 45, 51);
            Planter(54, 62, 55, 69);
            Planter(39, 76, 40, 83);
            Planter(60, 44, 62, 46);
            Planter(34, 70, 36, 72);
            // The raised, broken slab at the far end (the archer's perch) and the wrecked car on it.
            var slab = new Color(120, 118, 112);
            Box(30, GroundTop + 1, 92, 66, GroundTop + 3, 102, slab);
            Box(34, GroundTop + 1, 89, 44, GroundTop + 2, 91, slab);        // broken pieces at its foot
            Box(60, GroundTop + 1, 90, 63, GroundTop + 1, 91, slab);
            var body = new Color(92, 70, 60);
            Box(46, GroundTop + 4, 95, 55, GroundTop + 5, 99, body);
            Box(48, GroundTop + 6, 95, 52, GroundTop + 7, 99, new Color(60, 64, 72));
            // Backdrop: tall dim buildings, never walked on.
            for (int i = 0; i < 8; i++)
            {
                int x0 = i * 12, height = 20 + (i * 7) % 22;
                Box(x0, GroundTop + 1, 112, x0 + 9, GroundTop + height, 120, new Color(58 + i % 3 * 6, 66 + i % 3 * 6, 84 + i % 3 * 6));
            }
        }

        // A row of shops: a wall with doorways and windows set back, and a sign band. 'facing' is the side of the wall the plaza is on.
        static void Shopfront(int x, int z0, int z1, int facing)
        {
            var wall = new Color(128, 122, 114); var dark = new Color(38, 42, 50); var band = new Color(86, 96, 98);
            Box(x - facing, GroundTop + 1, z0, x - facing, GroundTop + 14, z1, dark);       // the back of the shops
            for (int z = z0; z <= z1; z++)
            {
                int bay = (z - z0) % 14;
                bool door = bay >= 2 && bay <= 4, window = bay >= 7 && bay <= 11;
                for (int y = 1; y <= 14; y++)
                {
                    bool open = (door && y <= 6) || (window && y >= 3 && y <= 6);
                    if (!open) Box(x, GroundTop + y, z, x, GroundTop + y, z, y >= 8 && y <= 9 ? band : wall);
                }
            }
        }

        static void Planter(int x0, int z0, int x1, int z1)
        {
            Box(x0, GroundTop + 1, z0, x1, GroundTop + PlanterHeight, z1, new Color(150, 142, 128));
        }

        static void Box(int x0, int y0, int z0, int x1, int y1, int z1, Color color, byte? material = null)
        {
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    for (int z = z0; z <= z1; z++)
                        _world.SetVoxel(x, y, z, true, 1, VoxelType.Ground, color, color * 0.78f, material ?? _solid);
        }
    }
}
