using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>The surface found under a point: its height and its unit normal.</summary>
    public readonly struct GroundHit
    {
        public readonly float Height;
        public readonly Vector3 Normal;
        public GroundHit(float height, Vector3 normal) { Height = height; Normal = normal; }
    }

    /// <summary>
    /// Answers "where is the ground under this point?" for foot placement. The search window (<paramref name="topY"/> down to <paramref name="bottomY"/>) lets a
    /// caller ignore surfaces above the foot (a plateau, a ceiling) and holes far below it. A voxel world scans a column; a physics world would raycast. Must not allocate.
    /// </summary>
    public interface IGroundProbe
    {
        bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit);
    }

    /// <summary>A flat floor at one height (the simplest probe, and the control case for every measurement).</summary>
    public sealed class FlatGround : IGroundProbe
    {
        public float Height { get; }
        public FlatGround(float height = 0f) { Height = height; }
        public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit)
        {
            hit = new GroundHit(Height, Vector3.UnitY);
            return Height <= topY && Height >= bottomY;
        }
    }

    /// <summary>
    /// A synthetic flight of stairs along +X: flat ground, then <see cref="Count"/> steps of <see cref="Rise"/> high and <see cref="Tread"/> deep starting at
    /// <see cref="StartX"/>, then flat ground at the top. Built up (climbing as X increases) or down. Used to measure foot placement without a game world.
    /// </summary>
    public sealed class StairProfile : IGroundProbe
    {
        public float StartX { get; }
        public float Rise { get; }
        public float Tread { get; }
        public int Count { get; }
        public bool Descending { get; }
        public float BaseHeight { get; }

        public StairProfile(float startX, float rise, float tread, int count, bool descending = false, float baseHeight = 0f)
        {
            if (rise <= 0f || tread <= 0f || count < 1) throw new ArgumentException("Stairs need a positive rise, a positive tread and at least one step.");
            StartX = startX; Rise = rise; Tread = tread; Count = count; Descending = descending; BaseHeight = baseHeight;
        }

        public static StairProfile Up(float startX, float rise, float tread, int count) => new StairProfile(startX, rise, tread, count, false);
        public static StairProfile Down(float startX, float rise, float tread, int count) => new StairProfile(startX, rise, tread, count, true);

        /// <summary>Length along X from the first riser to the top (or bottom) of the flight.</summary>
        public float Length => Count * Tread;
        public float TotalRise => Count * Rise;

        /// <summary>Number of risers passed at x: 0 before the flight, Count after it, the step index plus one on it.</summary>
        public int StepsPassed(float x)
        {
            if (x < StartX) return 0;
            int n = (int)MathF.Floor((x - StartX) / Tread) + 1;
            return Math.Min(Count, n);
        }

        public float HeightAt(float x)
        {
            int n = StepsPassed(x);
            return Descending ? BaseHeight + (Count - n) * Rise : BaseHeight + n * Rise;
        }

        public bool TryGround(float x, float z, float topY, float bottomY, out GroundHit hit)
        {
            float h = HeightAt(x);
            hit = new GroundHit(h, Vector3.UnitY);
            return h <= topY && h >= bottomY;
        }
    }
}
