using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>What <see cref="StairsAhead.Find"/> found on the level ground ahead of a walker.</summary>
    public readonly struct EdgeInfo
    {
        /// <summary>True when the level ground ahead ends in a step up or a drop.</summary>
        public readonly bool Found;
        /// <summary>Distance along the heading to the edge.</summary>
        public readonly float Distance;
        /// <summary>The height change at the edge: positive going up, negative for a drop.</summary>
        public readonly float Rise;
        /// <summary>How deep the first step is measured square to the edge (not along the heading), or 0 when the next edge is out of range (a plateau, open ground).</summary>
        public readonly float TreadDepth;
        /// <summary>The angle between the heading and the edge's normal, in radians: 0 when walking square on. Positive when the edge is nearer on the walker's left.</summary>
        public readonly float Angle;
        /// <summary>False when the edge's direction could not be measured (it ends within a body's width); <see cref="Angle"/> is then 0 and should not be trusted.</summary>
        public readonly bool AngleKnown;

        public EdgeInfo(float distance, float rise, float treadDepth, float angle, bool angleKnown) { Found = true; Distance = distance; Rise = rise; TreadDepth = treadDepth; Angle = angle; AngleKnown = angleKnown; }
        public static EdgeInfo None => default;
    }

    /// <summary>
    /// Looks ahead along a heading over level ground for the first step up or drop: how far away it is, how high, how deep the first step is and which way the edge runs.
    /// Pure (reads an <see cref="IGroundProbe"/>, changes nothing), so it can serve the approach pacing, a stop pose, an animation choice or a camera. It reports only an edge that ends
    /// a level run: on a ramp, on the stairs themselves or on rough ground it reports nothing.
    /// </summary>
    public static class StairsAhead
    {
        /// <summary>A height change over one scan step at least this big is an edge.</summary>
        public const float MinStep = 0.15f;
        const float Scan = 0.03f, Level = 0.06f, Lateral = 0.4f;

        /// <summary>How far above and below the walker's height the probe looks (a voxel world scans a column between them, so an unbounded window is slow).</summary>
        public const float Window = 3f;
        static float GroundAt(IGroundProbe g, float x, float z, float y) => g.TryGround(x, z, y + Window, y - Window, out var h) ? h.Height : float.NaN;

        /// <summary>The distance along <paramref name="heading"/> (a unit vector in the ground plane) from <paramref name="from"/> to the first edge, or null when the ground is not level up to one.</summary>
        static float? EdgeAlong(IGroundProbe g, float x, float z, Vector3 h, float range, float baseHeight, float y, out float rise)
        {
            rise = 0f; float prev = baseHeight;
            for (float d = Scan; d <= range; d += Scan)
            {
                float here = GroundAt(g, x + h.X * d, z + h.Z * d, y);
                if (float.IsNaN(here)) return null;
                if (MathF.Abs(here - baseHeight) > Level)
                {
                    if (MathF.Abs(here - prev) < MinStep) return null;                  // it got higher or lower gradually: a slope, not an edge
                    rise = here - baseHeight; return d - Scan * 0.5f;
                }
                prev = here;
            }
            return null;
        }

        public static EdgeInfo Find(IGroundProbe ground, Vector3 from, Vector3 heading, float range = 4f)
        {
            heading.Y = 0f; if (heading.LengthSquared() < 1e-6f) return EdgeInfo.None; heading.Normalize();
            float y0 = from.Y, h0 = GroundAt(ground, from.X, from.Z, y0); if (float.IsNaN(h0)) return EdgeInfo.None;
            var d0 = EdgeAlong(ground, from.X, from.Z, heading, range, h0, y0, out float rise);
            if (d0 == null) return EdgeInfo.None;

            // The edge's direction: the same search along lines to the right and left of the walker.
            var p = new Vector3(heading.Z, 0f, -heading.X); float angle = 0f; bool known = false;
            float hr = GroundAt(ground, from.X + p.X * Lateral, from.Z + p.Z * Lateral, y0), hl = GroundAt(ground, from.X - p.X * Lateral, from.Z - p.Z * Lateral, y0);
            if (!float.IsNaN(hr) && !float.IsNaN(hl) && MathF.Abs(hr - h0) <= Level && MathF.Abs(hl - h0) <= Level)
            {
                var dr = EdgeAlong(ground, from.X + p.X * Lateral, from.Z + p.Z * Lateral, heading, range * 2f, hr, y0, out float riseR);
                var dl = EdgeAlong(ground, from.X - p.X * Lateral, from.Z - p.Z * Lateral, heading, range * 2f, hl, y0, out float riseL);
                if (dr != null && dl != null && MathF.Sign(riseR) == MathF.Sign(rise) && MathF.Sign(riseL) == MathF.Sign(rise)) { angle = MathF.Atan2(dr.Value - dl.Value, 2f * Lateral); known = true; }
            }

            // How deep the first step is: on along the heading to the next height change, then square to the edge.
            float x1 = from.X + heading.X * (d0.Value + 0.05f), z1 = from.Z + heading.Z * (d0.Value + 0.05f), tread = 0f, hEdge = GroundAt(ground, x1, z1, y0);
            if (!float.IsNaN(hEdge))
                for (float d = Scan; d <= 4f; d += Scan)
                {
                    float here = GroundAt(ground, x1 + heading.X * d, z1 + heading.Z * d, y0);
                    if (float.IsNaN(here)) break;
                    if (MathF.Abs(here - hEdge) > Level) { tread = (d + 0.05f - Scan * 0.5f) * MathF.Cos(angle); break; }
                }
            return new EdgeInfo(d0.Value, rise, tread, angle, known);
        }
    }
}
