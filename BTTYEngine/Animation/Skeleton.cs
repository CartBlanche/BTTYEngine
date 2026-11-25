using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>One joint: where it sits relative to its parent (world units) and which part, if any, turns about it.</summary>
    public sealed class Joint
    {
        public string Name { get; init; }
        /// <summary>Index of the parent joint, -1 for the root. A parent always has a lower index than its children.</summary>
        public int Parent { get; init; }
        /// <summary>Rest position relative to the parent joint, in world units.</summary>
        public Vector3 Offset { get; init; }
        /// <summary>Index into <see cref="Skeleton.Parts"/>, or -1 for a joint with nothing drawn.</summary>
        public int Part { get; init; }
        /// <summary>Allowed range of the local rotation, or null for a joint that may turn freely.</summary>
        public JointLimits Limits { get; init; }
    }

    /// <summary>
    /// Per-axis angle range in radians for a joint's local rotation, measured as X then Y then Z turns (pitch about X first, then yaw about Y, then
    /// roll about Z; the rotation is Rx x Ry x Rz for row vectors). X and Z can use their whole range, which suits swinging limbs (a knee bends 150
    /// degrees about X, an arm lifts 170 degrees about Z). Y, the middle axis, is held to -90 to 90 by the angle form itself, and suits twist.
    /// An unlimited axis is -infinity to +infinity.
    /// </summary>
    public sealed class JointLimits
    {
        public Vector3 Min { get; init; } = new Vector3(float.NegativeInfinity);
        public Vector3 Max { get; init; } = new Vector3(float.PositiveInfinity);

        /// <summary>
        /// Returns the nearest rotation inside the limits (the input itself when it is already inside). "Nearest" means the smallest turn away from
        /// the input, so a pose that is a little out of range stops at the edge of its range instead of jumping to some other orientation. Clamping
        /// each angle on its own does not give that: the three angles of a twisted joint are tied together, and pulling one back can swing the limb
        /// somewhere unrelated (a raised arm folding into the torso). Here the per-angle clamp is only the starting guess, then a small search along
        /// the three angles closes in on the true nearest pose. Deterministic, allocation-free, and only runs for joints that are out of range.
        /// </summary>
        public Quaternion Clamp(Quaternion q)
        {
            Euler.XyzFromQuaternion(q, out float x, out float y, out float z);
            // The middle angle is kept just short of +-90 degrees: exactly there the three angles stop being unique (gimbal lock), so a result sitting on
            // that edge would read back as a different set of angles and look out of range.
            float ylo = Math.Max(Min.Y, -MaxMiddle), yhi = Math.Min(Max.Y, MaxMiddle);
            float cx = Math.Clamp(x, Min.X, Max.X), cy = Math.Clamp(y, ylo, yhi), cz = Math.Clamp(z, Min.Z, Max.Z);
            // Already inside, or within rounding of the edge (rebuilding a rotation sitting exactly on a limit lands a hair beyond it): leave it alone.
            if (MathF.Abs(cx - x) < 1e-5f && MathF.Abs(cy - y) < 1e-5f && MathF.Abs(cz - z) < 1e-5f) return q;

            q = Quaternion.Normalize(q);
            var best = Euler.XyzToQuaternion(cx, cy, cz);
            float bestGap = Gap(q, best);
            // A second starting point: the centre of the allowed range (finite parts only). Escapes the rare case where the per-angle clamp starts
            // on the wrong side of a fold.
            float mx = Mid(Min.X, Max.X), my = Mid(ylo, yhi), mz = Mid(Min.Z, Max.Z);
            var alt = Euler.XyzToQuaternion(mx, my, mz); float altGap = Gap(q, alt);
            if (altGap < bestGap) { best = alt; bestGap = altGap; cx = mx; cy = my; cz = mz; }

            // Coordinate descent with halving steps: try moving each angle either way (inside its range) and keep any move that gets nearer.
            float step = 0.35f;
            for (int round = 0; round < 12 && bestGap > 1e-9f; round++, step *= 0.5f)
            {
                bool moved = true;
                for (int pass = 0; pass < 4 && moved; pass++)
                {
                    moved = false;
                    for (int axis = 0; axis < 3; axis++)
                        for (int dir = -1; dir <= 1; dir += 2)
                        {
                            float tx = cx, ty = cy, tz = cz;
                            if (axis == 0) tx = Math.Clamp(cx + dir * step, Min.X, Max.X);
                            else if (axis == 1) ty = Math.Clamp(cy + dir * step, ylo, yhi);
                            else tz = Math.Clamp(cz + dir * step, Min.Z, Max.Z);
                            if (tx == cx && ty == cy && tz == cz) continue;
                            var cand = Euler.XyzToQuaternion(tx, ty, tz); float gap = Gap(q, cand);
                            if (gap < bestGap - 1e-10f) { best = cand; bestGap = gap; cx = tx; cy = ty; cz = tz; moved = true; }
                        }
                }
            }
            return best;
        }

        const float MaxMiddle = 1.55f;          // 88.8 degrees

        static float Mid(float lo, float hi) => float.IsInfinity(lo) || float.IsInfinity(hi) ? Math.Clamp(0f, lo, hi) : (lo + hi) * 0.5f;

        // Zero when the rotations are the same; grows as the turn between them grows (1 - |dot|, so q and -q are the same rotation).
        static float Gap(Quaternion a, Quaternion b) => 1f - MathF.Abs(Quaternion.Dot(a, b));

        public bool Contains(Quaternion q, float tolerance = 1e-3f)
        {
            Euler.XyzFromQuaternion(q, out float x, out float y, out float z);
            return x >= Min.X - tolerance && x <= Max.X + tolerance && y >= Min.Y - tolerance && y <= Max.Y + tolerance && z >= Min.Z - tolerance && z <= Max.Z + tolerance;
        }
    }

    /// <summary>Euler angles in X, Y, Z order (rotation = Rx x Ry x Rz for row vectors), used for joint limits.</summary>
    public static class Euler
    {
        // X first, then Y, then Z: the same rotation as Rx x Ry x Rz for row vectors, built from three axis turns without a matrix.
        public static Quaternion XyzToQuaternion(float x, float y, float z) =>
            Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, x), Quaternion.CreateFromAxisAngle(Vector3.UnitY, y)), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, z)));

        public static void XyzFromQuaternion(Quaternion q, out float x, out float y, out float z)
        {
            var m = Matrix.CreateFromQuaternion(Quaternion.Normalize(q));
            // From M = Rx Ry Rz: M13 = -sin(y), M23 = sin(x) cos(y), M33 = cos(x) cos(y), M12 = cos(y) sin(z), M11 = cos(y) cos(z).
            y = MathF.Asin(Math.Clamp(-m.M13, -1f, 1f));
            if (MathF.Abs(m.M13) < 0.99999f) { x = MathF.Atan2(m.M23, m.M33); z = MathF.Atan2(m.M12, m.M11); }
            else { x = MathF.Atan2(-m.M32, m.M22); z = 0f; }      // Y at +-90 degrees: X and Z are the same turn, give it all to X
        }
    }

    /// <summary>A pose: one local rotation per joint plus a movement of the root. Everything else comes from the skeleton's rest offsets.</summary>
    public sealed class Pose
    {
        public readonly Quaternion[] Rotations;
        public Vector3 RootTranslation;

        public Pose(int jointCount)
        {
            Rotations = new Quaternion[jointCount];
            Reset();
        }

        public void Reset() { for (int i = 0; i < Rotations.Length; i++) Rotations[i] = Quaternion.Identity; RootTranslation = Vector3.Zero; }

        public void CopyFrom(Pose other)
        {
            Array.Copy(other.Rotations, Rotations, Rotations.Length);
            RootTranslation = other.RootTranslation;
        }
    }

    /// <summary>
    /// A rigid-part voxel skeleton. Joints form a tree (parents first); each can carry one <see cref="VoxelPart"/> that rotates about its pivot at
    /// the joint. Forward kinematics only: a <see cref="Pose"/> goes in, one world matrix per part comes out. No graphics device is involved.
    /// Coordinates: Y up, the character faces +Z, units are world units (a voxel is <see cref="Voxel.SIZE"/>).
    /// </summary>
    public sealed class Skeleton
    {
        public string Id { get; }
        public IReadOnlyList<Joint> Joints { get; }
        public IReadOnlyList<VoxelPart> Parts { get; }
        public int JointCount => Joints.Count;

        readonly Dictionary<string, int> _jointIndex;

        public Skeleton(string id, IReadOnlyList<Joint> joints, IReadOnlyList<VoxelPart> parts)
        {
            Id = id; Joints = joints; Parts = parts;
            _jointIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < joints.Count; i++) _jointIndex[joints[i].Name] = i;
        }

        public int IndexOf(string jointName) => _jointIndex.TryGetValue(jointName, out int i) ? i : -1;

        public Pose NewPose() => new Pose(JointCount);

        /// <summary>Holds every limited joint's rotation inside its range, in place. Joints without limits are untouched; a pose already inside is unchanged.</summary>
        public void ApplyLimits(Pose pose)
        {
            for (int i = 0; i < Joints.Count; i++)
            {
                var lim = Joints[i].Limits;
                if (lim != null) pose.Rotations[i] = lim.Clamp(pose.Rotations[i]);
            }
        }

        /// <summary>True when every limited joint is inside its range.</summary>
        public bool WithinLimits(Pose pose, float toleranceRadians = 1e-3f)
        {
            for (int i = 0; i < Joints.Count; i++) { var lim = Joints[i].Limits; if (lim != null && !lim.Contains(pose.Rotations[i], toleranceRadians)) return false; }
            return true;
        }

        /// <summary>
        /// Computes each joint's world transform for a pose, then the matrix that places each part: the part's pivot is moved to the joint,
        /// then the part turns with the joint. <paramref name="jointWorld"/> must have <see cref="JointCount"/> entries; the result for each
        /// part is written to <paramref name="partWorld"/> (one per part). <paramref name="root"/> places the whole character in the world.
        /// </summary>
        public void Evaluate(Pose pose, in Matrix root, Matrix[] jointWorld, Matrix[] partWorld)
        {
            for (int i = 0; i < Joints.Count; i++)
            {
                var j = Joints[i];
                // Row-vector convention: rotate about the joint, then move to its place in the parent, then apply the parent's transform.
                var local = Matrix.CreateFromQuaternion(pose.Rotations[i]);
                var offset = j.Offset + (j.Parent < 0 ? pose.RootTranslation : Vector3.Zero);
                local.Translation = offset;
                jointWorld[i] = j.Parent < 0 ? local * root : local * jointWorld[j.Parent];

                if (j.Part >= 0) partWorld[j.Part] = Matrix.CreateTranslation(-Parts[j.Part].PivotInMesh) * jointWorld[i];
            }
        }

        /// <summary>Just the joint world matrices (no part matrices), for solvers that only need joint positions.</summary>
        public void EvaluateJoints(Pose pose, in Matrix root, Matrix[] jointWorld)
        {
            for (int i = 0; i < Joints.Count; i++)
            {
                var j = Joints[i];
                var local = Matrix.CreateFromQuaternion(pose.Rotations[i]);
                local.Translation = j.Offset + (j.Parent < 0 ? pose.RootTranslation : Vector3.Zero);
                jointWorld[i] = j.Parent < 0 ? local * root : local * jointWorld[j.Parent];
            }
        }

        /// <summary>Position of a joint in the world for a pose (convenience for tests, IK targets and gizmos).</summary>
        public Vector3 JointPosition(Pose pose, in Matrix root, int joint)
        {
            var joints = new Matrix[JointCount];
            var parts = new Matrix[Parts.Count];
            Evaluate(pose, root, joints, parts);
            return joints[joint].Translation;
        }

        public int TotalVertices { get { int n = 0; foreach (var p in Parts) n += p.VertexCount; return n; } }
        public int TotalQuads => TotalVertices / 4;
    }
}
