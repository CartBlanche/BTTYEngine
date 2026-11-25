using System;

namespace BTTYDemoHost
{
    /// <summary>
    /// The river-and-lake terrain of <see cref="RiverTerrain"/> stretched by an integer factor. Scale 1 is the original 32 x 32 map; scale 2 is
    /// 64 x 64 with the hill, lake and channel twice as far apart and twice as wide, but a channel only as wide as before (so it still reads as
    /// a stream) and the same heights, so slopes are gentler. Height is the number of solid voxels in the column.
    /// </summary>
    public sealed class RiverMap
    {
        public int Scale { get; }
        public int Size => 32 * Scale;
        public (int x, int z) Spring { get; }
        public (int x, int z) Lake { get; }
        public (int x, int z) Outlet { get; }
        public const int LakeLevel = RiverTerrain.LakeLevel;

        static readonly (double x, double z)[] Path = { (6, 8), (10, 9), (14, 12), (17, 16), (20, 18), (22, 20) };

        public RiverMap(int scale)
        {
            Scale = Math.Max(1, scale);
            Spring = (RiverTerrain.Spring.x * Scale, RiverTerrain.Spring.z * Scale);
            Lake = (RiverTerrain.Lake.x * Scale, RiverTerrain.Lake.z * Scale);
            Outlet = (Size - 1, RiverTerrain.Outlet.z * Scale);
        }

        // Height before rounding, in the original (scale 1) coordinate frame.
        static double Base(double x, double z)
        {
            var (lx, lz) = RiverTerrain.Lake;
            double hill = 6.0 * Math.Exp(-((x - 6.0) * (x - 6.0) + (z - 8.0) * (z - 8.0)) / 40.0);
            double lake = 6.5 * Math.Exp(-((x - lx) * (x - lx) + (z - lz) * (z - lz)) / 30.0);
            return 7.0 + hill + (31 - x) * 0.07 - lake;
        }

        /// <summary>Open ground is rounded to steps of this many voxels, so gentle slopes become a few broad terraces instead of a contour line at every voxel. The channel and lake keep full detail.</summary>
        public int TerraceStep { get; init; } = 1;

        public int Height(int vx, int vz)
        {
            double x = vx / (double)Scale, z = vz / (double)Scale;       // original frame
            double b = Base(x, z);
            double bedStart = Base(RiverTerrain.Spring.x, RiverTerrain.Spring.z) - 0.5, bedEnd = Base(RiverTerrain.Lake.x, RiverTerrain.Lake.z);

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
            // The channel keeps its width in voxels: widths are measured in the original frame, so divide by the scale.
            if (best <= 1.6 / Scale) return Math.Max(1, (int)Math.Round(Math.Min(b, bed)));
            if (best <= 3.2 / Scale) return Math.Max(1, (int)Math.Round(Math.Max(b, bed + 2.0)));
            if (TerraceStep > 1) return Math.Max(1, (int)Math.Round(b / TerraceStep) * TerraceStep);
            return Math.Max(1, (int)Math.Round(b));
        }

        /// <summary>Calls <paramref name="fill"/>(x, y, z) for every cell of the lake bowl below <see cref="LakeLevel"/>.</summary>
        public void FillLake(Action<int, int, int> fill)
        {
            for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                {
                    double d = Math.Sqrt((x - Lake.x) * (double)(x - Lake.x) + (z - Lake.z) * (double)(z - Lake.z));
                    int h = Height(x, z);
                    if (d > 9 * Scale || h >= LakeLevel) continue;
                    for (int y = h; y < LakeLevel; y++) fill(x, y, z);
                }
        }

        static double Dist((double x, double z) a, (double x, double z) b) => Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z));
    }
}
