using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Characters
{
    /// <summary>The launch velocity that carries a thrown thing to a point. Gravity only: no drag, no bounce. No allocation.</summary>
    public static class ThrowSolver
    {
        /// <summary>
        /// The world velocity from <paramref name="from"/> that passes through <paramref name="to"/>. The flattest throw is preferred (about
        /// <paramref name="preferredSpeed"/> along the ground), lofted more if that asks too much of the arm: the speed relative to the thrower never exceeds
        /// <paramref name="maxSpeed"/>, so a running throw reaches further. False when the point cannot be reached; the velocity is then the longest throw
        /// towards it.
        /// </summary>
        public static bool Solve(Vector3 from, Vector3 to, Vector3 throwerVelocity, float maxSpeed, float preferredSpeed, float gravity, out Vector3 velocity)
        {
            var d = to - from;
            float flat = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
            float time = Math.Max(0.2f, flat / preferredSpeed);
            for (int i = 0; i < 80; i++, time += 0.025f)
            {
                velocity = new Vector3(d.X / time, d.Y / time + 0.5f * gravity * time, d.Z / time);
                if ((velocity - throwerVelocity).LengthSquared() <= maxSpeed * maxSpeed) return true;
            }
            var towards = flat > 1e-4f ? new Vector3(d.X / flat, 0f, d.Z / flat) : Vector3.UnitZ;
            float part = maxSpeed * MathF.Sqrt(0.5f);
            velocity = throwerVelocity + towards * part + new Vector3(0f, part, 0f);
            return false;
        }
    }
}
