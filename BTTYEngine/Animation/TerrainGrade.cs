using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// What the ground ahead of a walker is like, read from an <see cref="IGroundProbe"/>: the gradient along the direction of travel, whether the walker is on (or about to meet)
    /// stairs, whether it is going up or down, the speed factor stairs ask for and the forward lean the body should take. It does not move anything: the game reads the numbers.
    /// The lean comes from the gradient, not from a stairs flag, so slopes and stairs lean alike; the speed factor and the flags are for stairs.
    /// </summary>
    public sealed class TerrainGrade
    {
        /// <summary>How far behind the walker the window starts and how far ahead it ends, along the heading, in world units.</summary>
        public float Back { get; set; } = 0.25f;
        public float Ahead { get; set; } = 0.75f;
        /// <summary>A jump in height between two samples (0.05 apart) at least this big is a riser; a slope never makes one.</summary>
        public float RiserHeight { get; set; } = 0.15f;
        /// <summary>The gradient that counts as going up or down once on stairs (rise over run).</summary>
        public float MinGradient { get; set; } = 0.08f;
        /// <summary>Radians of forward lean per unit of gradient going up, and of backward lean going down, with their limits.</summary>
        public float LeanUp { get; set; } = 0.25f;
        public float LeanDown { get; set; } = 0.12f;
        public float MaxLeanUp { get; set; } = 0.15f;
        public float MaxLeanDown { get; set; } = 0.08f;
        /// <summary>Speed factors on stairs (owner decision: a slight slowdown).</summary>
        public float UpSpeed { get; set; } = 0.85f;
        public float DownSpeed { get; set; } = 0.9f;
        /// <summary>Seconds for the smoothed values to cover half the distance to a new reading.</summary>
        public float HalfLife { get; set; } = 0.15f;

        /// <summary>Smoothed rise over run along the heading (positive: uphill).</summary>
        public float Gradient { get; private set; }
        /// <summary>On stairs, or about to meet them (a riser is inside the window).</summary>
        public bool OnStairs => _w > 0.5f;
        public bool Ascending => OnStairs && Gradient > MinGradient;
        public bool Descending => OnStairs && Gradient < -MinGradient;
        /// <summary>Multiply the walking speed by this (1 off the stairs).</summary>
        public float SpeedFactor { get; private set; } = 1f;
        /// <summary>Spine pitch in radians, positive leaning forward, negative leaning back.</summary>
        public float LeanPitch { get; private set; }

        float _w; bool _init;

        public void Reset() { Gradient = 0f; _w = 0f; SpeedFactor = 1f; LeanPitch = 0f; _init = false; }

        static float GroundAt(IGroundProbe g, float x, float z) => g.TryGround(x, z, 1e4f, -1e4f, out var h) ? h.Height : 0f;

        /// <summary>Reads the ground along <paramref name="fwd"/> (a unit vector in the ground plane) from <paramref name="pos"/> and updates the numbers.</summary>
        public void Update(IGroundProbe ground, Vector3 pos, Vector3 fwd, float dt)
        {
            const float Step = 0.05f;
            float prev = GroundAt(ground, pos.X - fwd.X * Back, pos.Z - fwd.Z * Back), first = prev, last = prev; bool riser = false;
            for (float d = -Back + Step; d <= Ahead + 1e-4f; d += Step)
            {
                float h = GroundAt(ground, pos.X + fwd.X * d, pos.Z + fwd.Z * d);
                if (MathF.Abs(h - prev) >= RiserHeight) riser = true;
                prev = h; last = h;
            }
            float raw = (last - first) / (Back + Ahead);
            float a = _init ? 1f - MathF.Pow(0.5f, dt / MathF.Max(HalfLife, 1e-3f)) : 1f; _init = true;
            Gradient += (Math.Clamp(raw, -1f, 1f) - Gradient) * a;
            _w += ((riser ? 1f : 0f) - _w) * a;
            float want = Ascending ? UpSpeed : Descending ? DownSpeed : 1f;
            SpeedFactor += (want - SpeedFactor) * a;
            LeanPitch = Gradient >= 0f ? MathF.Min(MaxLeanUp, LeanUp * Gradient) : -MathF.Min(MaxLeanDown, LeanDown * -Gradient);
        }
    }
}
