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
        /// <summary>How far behind the grip the string runs, in the bow's mesh units.</summary>
        public static float BowBrace => 5f * Voxel.SIZE;

        /// <summary>The bow's string, a part of its own so that it can be drawn much thinner than a voxel.</summary>
        public static VoxelPart BowString()
        {
            var voxels = new List<(int, int, int, Color)>();
            for (int y = 0; y < 23; y++) voxels.Add((0, y, 0, new Color(196, 190, 172)));
            return VoxelPart.FromVoxels("bowString", 1, 23, 1, voxels, new Vector3(0, 11, 0));
        }

        /// <summary>A recurve: the grip stands well forward of the string, the limbs sweep back to it and the tips flick forward again. +Z is the way it shoots.</summary>
        public static VoxelPart Bow()
        {
            var wood = new Color(132, 92, 58); var grip = new Color(60, 44, 36);
            // How far forward the stave is, from the middle out to a tip.
            int[] stave = { 5, 5, 5, 5, 4, 4, 3, 3, 2, 1, 0, 0, 1 };
            const int Middle = 12;
            var voxels = new List<(int, int, int, Color)>();
            for (int y = 0; y <= Middle * 2; y++)
            {
                int off = Math.Abs(y - Middle);
                // Filled back to where the next one out sits, so the curve has no gaps.
                int near = off < Middle ? Math.Min(stave[off], stave[off + 1]) : stave[off];
                for (int z = near; z <= stave[off]; z++) voxels.Add((0, y, z, off <= 2 ? grip : wood));
            }
            return VoxelPart.FromVoxels("bow", 1, Middle * 2 + 1, 6, voxels, new Vector3(0, Middle, 5));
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
