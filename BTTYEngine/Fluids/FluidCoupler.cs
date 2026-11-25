using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Fluids
{
    /// <summary>Forces a fluid puts on a body, for the owner to apply with whatever physics it uses.</summary>
    public struct FluidForces
    {
        /// <summary>Fraction (0 to 1) of the body's sample points that are under the surface.</summary>
        public float Submerged;
        /// <summary>Average position of the submerged sample points (the centre of buoyancy), world units. Meaningless when nothing is submerged.</summary>
        public Vector3 CentreOfBuoyancy;
        /// <summary>Upward force in newtons: fluid density x g x body volume x submerged fraction.</summary>
        public Vector3 Buoyancy;
        /// <summary>Average water velocity at the submerged sample points, world units per second.</summary>
        public Vector3 Current;
        /// <summary>Resistance to the body's motion relative to the water, newtons. A body at rest in a current is pushed along with it.</summary>
        public Vector3 Drag;
        /// <summary>Torque about the body's position from the buoyancy acting at the centre of buoyancy, plus angular drag, newton metres.</summary>
        public Vector3 Torque;
    }

    /// <summary>
    /// Buoyancy and drag from a <see cref="FluidSim"/>, with no dependency on any physics engine: pass in where the body is and how it
    /// moves, get forces back. The caller applies them (to a BEPU body as an impulse of force x dt, or to its own integrator).
    /// One world unit is treated as one metre. A body floats when its density is below the fluid's, and rests with that fraction of
    /// its sample points submerged.
    /// </summary>
    public static class FluidCoupler
    {
        public const float Gravity = 9.81f;

        /// <summary>
        /// Evaluates the fluid's effect on one body.
        /// <paramref name="offsets"/> are sample points relative to <paramref name="position"/>, already rotated into world orientation,
        /// spread through the body's volume (more points give a smoother result).
        /// </summary>
        public static FluidForces Evaluate(FluidSim fluid, Vector3 position, Vector3 velocity, Vector3 angularVelocity,
                                           ReadOnlySpan<Vector3> offsets, float volume, float mass)
        {
            var result = new FluidForces();
            if (offsets.Length == 0 || volume <= 0f) return result;

            int under = 0;
            Vector3 sum = Vector3.Zero, flow = Vector3.Zero;
            foreach (var o in offsets)
            {
                var p = position + o;
                if (IsUnderSurface(fluid, p)) { under++; sum += p; flow += CurrentAtPoint(fluid, p); }
            }
            if (under == 0) return result;

            float f = under / (float)offsets.Length;
            result.Submerged = f;
            result.CentreOfBuoyancy = sum / under;
            result.Buoyancy = new Vector3(0f, fluid.Density * Gravity * volume * f, 0f);
            // Drag acts on the velocity relative to the water, so a body in a current is carried along with it.
            result.Current = flow / under;
            result.Drag = -(velocity - result.Current) * (fluid.LinearDrag * mass * f);
            result.Torque = Vector3.Cross(result.CentreOfBuoyancy - position, result.Buoyancy) - angularVelocity * (fluid.AngularDrag * mass * f);
            return result;
        }

        static Vector3 CurrentAtPoint(FluidSim fluid, Vector3 p)
        {
            float S = Voxel.SIZE;
            int x = (int)MathF.Round(p.X / S), y = (int)MathF.Floor((p.Y + Voxel.HALF_SIZE) / S), z = (int)MathF.Round(p.Z / S);
            return x < 0 || y < 0 || z < 0 ? Vector3.Zero : fluid.CurrentAt(x, y, z);
        }

        /// <summary>
        /// True when the point lies inside a water cell, below that cell's surface. A point that has sunk into solid terrain (a box
        /// corner against a sloping bank) counts as submerged when there is water directly above it, since that part of the body is
        /// still under the water.
        /// </summary>
        public static bool IsUnderSurface(FluidSim fluid, Vector3 p)
        {
            float S = Voxel.SIZE;
            int x = (int)MathF.Round(p.X / S), y = (int)MathF.Floor((p.Y + Voxel.HALF_SIZE) / S), z = (int)MathF.Round(p.Z / S);
            if (x < 0 || y < 0 || z < 0) return false;
            if (fluid.IsSolid(x, y, z)) return fluid.Level(x, y + 1, z) > 0;
            int level = fluid.Level(x, y, z);
            if (level <= 0) return false;
            float floor = y * S - Voxel.HALF_SIZE;
            return p.Y <= floor + S * level / FluidSim.MaxLevel;
        }

        /// <summary>A regular grid of sample points filling a sphere of the given radius, centred on the origin (grid points outside the sphere are dropped).</summary>
        public static Vector3[] SphereSamples(float radius, int perAxis = 5)
        {
            var pts = new System.Collections.Generic.List<Vector3>();
            foreach (var b in BoxSamples(new Vector3(radius), perAxis)) if (b.LengthSquared() <= radius * radius * 1.0001f) pts.Add(b);
            return pts.ToArray();
        }

        /// <summary>A regular grid of sample points filling a box of the given half extents, centred on the origin.</summary>
        public static Vector3[] BoxSamples(Vector3 halfExtents, int perAxis = 3)
        {
            var pts = new Vector3[perAxis * perAxis * perAxis];
            int i = 0;
            for (int x = 0; x < perAxis; x++) for (int y = 0; y < perAxis; y++) for (int z = 0; z < perAxis; z++)
            {
                float u = perAxis == 1 ? 0f : (x / (float)(perAxis - 1)) * 2f - 1f;
                float v = perAxis == 1 ? 0f : (y / (float)(perAxis - 1)) * 2f - 1f;
                float w = perAxis == 1 ? 0f : (z / (float)(perAxis - 1)) * 2f - 1f;
                pts[i++] = new Vector3(u * halfExtents.X, v * halfExtents.Y, w * halfExtents.Z);
            }
            return pts;
        }
    }
}
