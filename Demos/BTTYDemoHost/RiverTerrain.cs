using System;

namespace BTTYDemoHost
{
    /// <summary>
    /// A 32 x 32 heightfield used by the Fluids demo and the headless water benchmark: a hill with a spring on top, a carved channel
    /// running down to a lake, and a gentle tilt towards the east edge. Height is the number of solid voxels in the column.
    /// </summary>
    public static class RiverTerrain
    {
        public const int Size = 32;
        public static readonly (int x, int z) Spring = (6, 8);
        public static readonly (int x, int z) Lake = (22, 20);
        public static readonly (int x, int z) Outlet = (31, 24);

        /// <summary>Voxel layer of the lake surface: cells below this inside the bowl are pre-filled so there is deep water from the start.</summary>
        public const int LakeLevel = 4;

        // Channel centre line, spring to lake.
        static readonly (double x, double z)[] Path = { (6, 8), (10, 9), (14, 12), (17, 16), (20, 18), (22, 20) };

        static double BaseHeight(int x, int z)
        {
            double hill = 6.0 * Math.Exp(-((x - 6.0) * (x - 6.0) + (z - 8.0) * (z - 8.0)) / 40.0);
            double lake = 4.5 * Math.Exp(-((x - Lake.x) * (double)(x - Lake.x) + (z - Lake.z) * (double)(z - Lake.z)) / 30.0);
            return 5.0 + hill + (31 - x) * 0.07 - lake;
        }

        public static int Height(int x, int z)
        {
            double b = BaseHeight(x, z);
            double bedStart = BaseHeight(Spring.x, Spring.z) - 0.5, bedEnd = BaseHeight(Lake.x, Lake.z);

            // Nearest point on the channel line.
            double best = double.MaxValue, bestT = 0, total = 0, run = 0;
            for (int i = 0; i + 1 < Path.Length; i++) total += Dist(Path[i], Path[i + 1]);
            for (int i = 0; i + 1 < Path.Length; i++)
            {
                var (ax, az) = Path[i]; var (bx, bz) = Path[i + 1];
                double dx = bx - ax, dz = bz - az, len2 = dx * dx + dz * dz;
                double u = Math.Clamp(((x - ax) * dx + (z - az) * dz) / len2, 0, 1);
                double px = ax + u * dx, pz = az + u * dz;
                double d = Math.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
                if (d < best) { best = d; bestT = (run + u * Math.Sqrt(len2)) / total; }
                run += Math.Sqrt(len2);
            }
            double bed = bedStart + (bedEnd - bedStart) * bestT;
            if (best <= 1.6) return Math.Max(1, (int)Math.Round(Math.Min(b, bed)));         // the bed
            if (best <= 3.2) return Math.Max(1, (int)Math.Round(Math.Max(b, bed + 2.0)));   // raised banks
            return Math.Max(1, (int)Math.Round(b));
        }

        /// <summary>Calls <paramref name="fill"/>(x, y, z) for every cell of the lake bowl below <see cref="LakeLevel"/>.</summary>
        public static void FillLake(Action<int, int, int> fill)
        {
            for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                {
                    double d = Math.Sqrt((x - Lake.x) * (x - Lake.x) + (z - Lake.z) * (z - Lake.z));
                    int h = Height(x, z);
                    if (d > 9 || h >= LakeLevel) continue;
                    for (int y = h; y < LakeLevel; y++) fill(x, y, z);
                }
        }

        static double Dist((double x, double z) a, (double x, double z) b) => Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z));
    }
}
