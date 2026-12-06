using System;

namespace BTTYEngine.Physics
{
    /// <summary>
    /// What pushing a body costs a character (design decision 4). The adapter reports each body the hero presses against with its mass
    /// (<see cref="VoxelPhysics.PushContacts"/>); the controller scales his speed by this and, at zero, stops pushing (the body acts as immovable).
    /// A pure function so the curve is data: strength per character and per body type, a maximum pushable mass per body type.
    /// </summary>
    public static class PushResistance
    {
        /// <summary>Fraction of strength up to which the push costs nothing.</summary>
        public const float FreeFraction = 0.2f;
        /// <summary>Speed fraction left when the mass equals the character's strength.</summary>
        public const float SpeedAtStrength = 0.2f;

        /// <summary>
        /// 1 for a light body, falling linearly to <see cref="SpeedAtStrength"/> at the character's strength, then 0 (blocked). A body above
        /// <paramref name="maxPushableMass"/> is blocked whatever the strength. First guess for tuning, not a decision.
        /// </summary>
        /// <param name="mass">Kilograms of the body being pushed.</param>
        /// <param name="strength">The mass this character can push at <see cref="SpeedAtStrength"/> of walk speed (kilograms).</param>
        /// <param name="maxPushableMass">Above this the body does not move for him at all; infinity = no extra limit.</param>
        public static float SpeedScale(float mass, float strength, float maxPushableMass = float.PositiveInfinity)
        {
            if (mass > maxPushableMass || strength <= 0f) return 0f;
            float ratio = mass / strength;
            if (ratio <= FreeFraction) return 1f;
            if (ratio > 1f) return 0f;
            float t = (ratio - FreeFraction) / (1f - FreeFraction);
            return 1f + (SpeedAtStrength - 1f) * t;
        }
    }
}
