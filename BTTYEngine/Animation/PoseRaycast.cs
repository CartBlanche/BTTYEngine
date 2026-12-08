using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Where a straight segment first enters a posed character: each part is tested as its box in its own frame, so the answer follows the pose exactly,
    /// whether animation or a ragdoll made it. No allocation.
    /// </summary>
    public static class PoseRaycast
    {
        /// <param name="partWorld">The part matrices <see cref="Skeleton.Evaluate"/> produced for the pose now.</param>
        /// <param name="t">How far along the segment, 0 to 1.</param>
        public static bool Segment(Skeleton rig, Matrix[] partWorld, Vector3 from, Vector3 to, out float t, out int part)
        {
            t = float.MaxValue; part = -1;
            for (int p = 0; p < rig.Parts.Count; p++)
            {
                var piece = rig.Parts[p];
                var inverse = Matrix.Invert(partWorld[p]);
                var a = Vector3.Transform(from, inverse); var d = Vector3.Transform(to, inverse) - a;
                var half = new Vector3(piece.SizeX, piece.SizeY, piece.SizeZ) * Voxel.HALF_SIZE;
                float enter = 0f, leave = 1f;
                if (Slab(a.X, d.X, half.X, ref enter, ref leave) && Slab(a.Y, d.Y, half.Y, ref enter, ref leave) && Slab(a.Z, d.Z, half.Z, ref enter, ref leave) && enter < t)
                { t = enter; part = p; }
            }
            return part >= 0;
        }

        static bool Slab(float a, float d, float half, ref float enter, ref float leave)
        {
            if (MathF.Abs(d) < 1e-8f) return MathF.Abs(a) <= half;
            float u = (-half - a) / d, v = (half - a) / d;
            if (u > v) (u, v) = (v, u);
            enter = Math.Max(enter, u); leave = Math.Min(leave, v);
            return enter <= leave;
        }
    }
}
