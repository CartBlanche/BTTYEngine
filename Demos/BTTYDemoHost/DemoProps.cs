using System;
using System.Collections.Generic;
using BTTYEngine;
using BTTYEngine.Animation;
using Microsoft.Xna.Framework;

namespace BTTYDemoHost
{
    /// <summary>Small voxel models that more than one demo uses.</summary>
    public static class DemoProps
    {
        /// <summary>A pistol, gripped at the pivot, its barrel along +Z.</summary>
        public static VoxelPart Pistol()
        {
            // Light steel, so it reads against a night scene.
            var steel = new Color(176, 184, 200); var dark = new Color(92, 70, 56);
            var voxels = new List<(int, int, int, Color)> { (0, 0, 0, dark), (0, 1, 0, dark) };
            for (int z = 0; z < 5; z++) voxels.Add((0, 2, z, steel));
            voxels.Add((0, 1, 1, steel));
            return VoxelPart.FromVoxels("pistol", 1, 3, 5, voxels, new Vector3(0, 1, 0));
        }

        /// <summary>An arrow along +Z, its pivot at the point: pale head, wooden shaft, red flights.</summary>
        public static VoxelPart Arrow()
        {
            var wood = new Color(168, 126, 80); var head = new Color(206, 212, 222); var flight = new Color(190, 60, 50);
            var voxels = new List<(int, int, int, Color)>();
            for (int z = 0; z < 16; z++) voxels.Add((1, 1, z, z >= 14 ? head : wood));
            for (int z = 0; z < 4; z++) { voxels.Add((0, 1, z, flight)); voxels.Add((2, 1, z, flight)); voxels.Add((1, 0, z, flight)); voxels.Add((1, 2, z, flight)); }
            return VoxelPart.FromVoxels("arrow", 3, 3, 16, voxels, new Vector3(1, 1, 15));
        }

        /// <summary>A bow gripped at the pivot: upright limbs curving back from +Z, and the string.</summary>
        public static VoxelPart Bow()
        {
            var wood = new Color(132, 92, 58); var grip = new Color(60, 44, 36); var cord = new Color(220, 216, 200);
            var voxels = new List<(int, int, int, Color)>();
            for (int y = 0; y < 15; y++)
            {
                int off = Math.Abs(y - 7);
                voxels.Add((0, y, off <= 2 ? 2 : off <= 5 ? 1 : 0, off <= 1 ? grip : wood));
                if (off < 6) voxels.Add((0, y, 0, cord));
            }
            return VoxelPart.FromVoxels("bow", 1, 15, 3, voxels, new Vector3(0, 7, 2));
        }

        /// <summary>A sliver of broken glass, two cells long, centred.</summary>
        public static VoxelPart Shard() => VoxelPart.FromVoxels("shard", 2, 1, 1,
            new List<(int, int, int, Color)> { (0, 0, 0, new Color(150, 214, 170)), (1, 0, 0, new Color(58, 128, 84)) }, new Vector3(0.5f, 0, 0));

        /// <summary>A bottle standing upright, gripped round the middle: its underside is 2.5 cells below the pivot.</summary>
        public static VoxelPart Bottle()
        {
            var glass = new Color(58, 128, 84); var shine = new Color(150, 214, 170); var cap = new Color(190, 170, 120);
            var voxels = new List<(int, int, int, Color)>();
            for (int x = 0; x < 2; x++) for (int z = 0; z < 2; z++) for (int y = 0; y < 4; y++) voxels.Add((x, y, z, x == 0 && z == 1 ? shine : glass));
            voxels.Add((0, 4, 0, glass)); voxels.Add((0, 5, 0, cap));
            return VoxelPart.FromVoxels("bottle", 2, 6, 2, voxels, new Vector3(0.5f, 2, 0.5f));
        }
    }
}
