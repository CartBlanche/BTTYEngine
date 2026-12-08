using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Walking one way while facing another, from the forward walk alone: backing away plays the walk in reverse, and for the angles between, the hips turn
    /// towards the line of travel while the spine turns back, so the legs step along it and the chest keeps facing. No allocation.
    /// </summary>
    public sealed class DirectionalGait
    {
        /// <summary>The furthest the hips turn from the chest, radians.</summary>
        public float MaxTwist { get; set; } = 1.3f;
        /// <summary>How fast the hips swing round, radians per second.</summary>
        public float TwistRate { get; set; } = 6f;

        /// <summary>1 to play the walk forwards, -1 in reverse.</summary>
        public float Direction { get; private set; } = 1f;
        /// <summary>The hips' turn from the facing now, radians (as yaw).</summary>
        public float Twist { get; private set; }

        public void Reset() { Direction = 1f; Twist = 0f; }

        /// <param name="facing">The yaw the chest faces.</param>
        /// <param name="velocity">Ground movement in world x and z; nothing eases the hips back to the front.</param>
        public void Update(float dt, float facing, Vector3 velocity)
        {
            float goal = 0f;
            if (velocity.X * velocity.X + velocity.Z * velocity.Z > 1e-4f)
            {
                float travel = MathHelper.WrapAngle(MathF.Atan2(velocity.X, velocity.Z) - facing);
                // Two thresholds, so a straight side step does not flicker between forwards and reverse.
                float off = MathF.Abs(travel);
                if (off > 1.85f) Direction = -1f; else if (off < 1.45f) Direction = 1f;
                goal = Math.Clamp(Direction > 0f ? travel : MathHelper.WrapAngle(travel - MathF.PI), -MaxTwist, MaxTwist);
            }
            Twist += Math.Clamp(goal - Twist, -TwistRate * dt, TwistRate * dt);
        }

        public void Apply(Pose pose, int hips, int spine)
        {
            if (Math.Abs(Twist) < 1e-4f) return;
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Twist);
            pose.Rotations[hips] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[hips], turn));
            pose.Rotations[spine] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[spine], Quaternion.Inverse(turn)));
        }
    }
}
