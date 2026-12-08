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
            OpenStore(76, 49, 53);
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
            // A broken pillar on the slab, for the archer to step out from.
            Box(30, GroundTop + 4, 94, 34, GroundTop + 11, 95, new Color(104, 100, 94));
            Box(30, GroundTop + 12, 94, 31, GroundTop + 13, 95, new Color(104, 100, 94));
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

        // One doorway of the right-hand wall of shops (x = 'wall') opened into a room that can be run into, with a counter and shelves. The ceiling and what
        // is over the way in are overhead cover, so the ground under them can be walked on.
        static void OpenStore(int wall, int z0, int z1)
        {
            var inner = new Color(54, 52, 56); var wood = new Color(96, 72, 54); var shade = new Color(22, 24, 30);
            // The way in, wider than a shop door so that a camera over the shoulder can follow through it.
            for (int z = z0; z <= z1; z++)
                for (int y = 1; y <= 7; y++) _world.SetVoxel(wall, GroundTop + y, z, false, 1, VoxelType.Ground, shade, shade, _solid);
            for (int z = z0; z <= z1; z++)
                for (int y = 8; y <= 14; y++) Box(wall, GroundTop + y, z, wall + 1, GroundTop + y, z, y >= 8 && y <= 9 ? new Color(86, 96, 98) : new Color(128, 122, 114), _overhead);
            // Clear the dark backing behind the whole width of the room, then close the room in.
            int left = z0 - 4, right = z1 + 4, back = wall + 15;
            for (int z = left; z <= right; z++)
                for (int y = 1; y <= 7; y++) _world.SetVoxel(wall + 1, GroundTop + y, z, false, 1, VoxelType.Ground, shade, shade, _solid);
            Box(wall + 2, GroundTop + 1, left - 1, back, GroundTop + 7, left - 1, inner);
            Box(wall + 2, GroundTop + 1, right + 1, back, GroundTop + 7, right + 1, inner);
            Box(back, GroundTop + 1, left, back, GroundTop + 7, right, inner);
            Box(wall + 1, GroundTop + 8, left, back, GroundTop + 8, right, shade, _overhead);
            // A counter to one side and shelves across the back, with the way in left clear.
            Box(wall + 6, GroundTop + 1, left + 1, wall + 10, GroundTop + 2, left + 2, wood);
            foreach (int y in new[] { 2, 4, 6 }) Box(back - 1, GroundTop + y, left + 1, back - 1, GroundTop + y, right - 1, wood);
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
