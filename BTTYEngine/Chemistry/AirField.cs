using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Chemistry
{
    /// <summary>
    /// The air as a velocity at every point: the ambient wind plus the updraft above anything burning. One thing for wind and plume, so a body (or the foliage, later)
    /// asks one question. With no wind and no heat it is zero everywhere.
    /// </summary>
    public sealed class AirField
    {
        public HeatField Heat { get; } = new HeatField();
        /// <summary>Ambient wind in world units per second, the same everywhere.</summary>
        public Vector3 Wind;
        /// <summary>World units per second of wind for a chemistry wind strength of 1 (used by <see cref="FollowWind"/>).</summary>
        public float WindSpeedPerStrength { get; set; } = 3f;

        /// <summary>Seconds on the simulation clock, set by <see cref="HeatSystem"/> each step. The gusts move with it, so the same time and place always give the same air.</summary>
        public float Time;

        public Vector3 VelocityAt(Vector3 position)
        {
            float up = Heat.UpdraftAt(position, out float presence);
            var v = Wind + new Vector3(0f, up, 0f);
            float tu = Heat.Profile.Turbulence;
            if (tu > 0f && presence > 0f) v += Gust(position, Time) * (tu * Heat.Profile.Speed * presence);
            return v;
        }

        /// <summary>
        /// A smooth swirl in each direction, between about -1 and 1: sums of sines of different frequencies in position and time (no tables, no allocation, the same answer
        /// for the same inputs). Vertical gusts go both ways, so a scrap near the top of the plume is sometimes let down, and the sideways ones carry it out of the column.
        /// </summary>
        public static Vector3 Gust(Vector3 p, float t)
        {
            float gx = 0.55f * MathF.Sin(2.3f * p.Z + 1.9f * t + 0.7f * p.Y) + 0.45f * MathF.Sin(3.7f * p.Y - 2.6f * t + 1.1f * p.X);
            float gz = 0.55f * MathF.Sin(2.1f * p.X - 1.7f * t + 0.9f * p.Y) + 0.45f * MathF.Sin(3.1f * p.Y + 2.9f * t + 1.3f * p.Z);
            float gy = 0.55f * MathF.Sin(2.7f * p.X + 2.2f * t + 1.7f * p.Z) + 0.45f * MathF.Sin(3.3f * p.Z - 1.5f * t + 2.1f * p.Y);
            return new Vector3(gx, gy, gz);
        }

        /// <summary>Takes the wind from a chemistry simulation's direction and strength, so the same wind that biases fire also moves bodies.</summary>
        public void FollowWind(ChemistrySim sim) => Wind = sim.WindDirection * (sim.WindStrength * WindSpeedPerStrength);

        public void SetProfile(Defs.ElementDef element)
        {
            Heat.Profile = element == null ? default : new PlumeProfile { Speed = element.PlumeSpeed, Height = element.PlumeHeight, Radius = element.PlumeRadius, CountFull = element.PlumeCountFull, Turbulence = element.PlumeTurbulence };
            Heat.Radiant = element == null ? default : new RadiantProfile { Radius = element.RadiantRadius, Scale = element.RadiantScale };
        }
    }

    /// <summary>
    /// What the moving air does to a body: the drag of the air relative to the body, as an acceleration for the caller to add to its velocity (or to turn into an impulse
    /// for a physics engine). Light and wide things follow the air; heavy and compact things hardly move. Forces use metres, kilograms and seconds as
    /// <see cref="Fluids.FluidCoupler"/> does. Gravity is not included.
    /// </summary>
    public static class AirCoupler
    {
        /// <summary>Density of air, kilograms per cubic metre.</summary>
        public const float AirDensity = 1.2f;

        /// <param name="mass">Kilograms.</param>
        /// <param name="area">The area the air pushes on, square metres.</param>
        /// <param name="dragCoefficient">About 1 for a flat scrap, 0.5 for a ball.</param>
        /// <param name="dt">When above 0, the acceleration is limited so one step of it never overshoots the air's speed (a very light body in a fast air would otherwise oscillate).</param>
        public static Vector3 Evaluate(AirField air, Vector3 position, Vector3 velocity, float mass, float area, float dragCoefficient = 1f, float dt = 0f)
        {
            if (mass <= 0f || area <= 0f) return Vector3.Zero;
            var rel = air.VelocityAt(position) - velocity;
            float speed = rel.Length();
            if (speed < 1e-4f) return Vector3.Zero;
            float k = 0.5f * AirDensity * dragCoefficient * area * speed / mass;       // per second
            if (dt > 0f) k = Math.Min(k, 1f / dt);
            return rel * k;
        }
    }
}
