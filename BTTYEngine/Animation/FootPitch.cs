using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Pitches a foot to an angle in the world (toes down is positive), inside the ankle's limits, blended in by a weight. It does not move the ankle: it turns the foot about it.
    /// </summary>
    public static class FootPitch
    {
        /// <summary>Foot points in the ankle's own space (rig units; +Z is forward): the sole under the ankle, the toe tip and the heel, all on the sole.</summary>
        public const float ToeRig = 2.0f, HeelRig = -0.5f;

        static Quaternion RotationOf(Matrix m)
        {
            var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23); var z = new Vector3(m.M31, m.M32, m.M33);
            x.Normalize(); y.Normalize(); z.Normalize();
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
        }

        /// <summary>Sets the pitch of the foot at <paramref name="ankle"/> (whose parent is <paramref name="knee"/>) so it is <paramref name="pitchRadians"/> in the world, blended in by <paramref name="weight"/> (0 leaves the pose, 1 sets it).</summary>
        public static void Set(Skeleton rig, Pose pose, in Matrix root, Matrix[] scratch, int knee, int ankle, float pitchRadians, float weight)
        {
            rig.EvaluateJoints(pose, root, scratch);
            var parentWorld = RotationOf(scratch[knee]);
            var desired = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchRadians), RotationOf(root));
            var local = Quaternion.Normalize(Quaternion.Concatenate(desired, Quaternion.Inverse(parentWorld)));
            var lim = rig.Joints[ankle].Limits; if (lim != null) local = lim.Clamp(local);
            pose.Rotations[ankle] = Quaternion.Normalize(Quaternion.Slerp(pose.Rotations[ankle], local, weight));
        }

        /// <summary>The toes-down pitch, in degrees, for a foot about to land on a step <paramref name="drop"/> below the one the body stands on: in proportion to the drop (38 degrees for 0.5), reaching its
        /// full value at touchdown and rolling off over <paramref name="rollSeconds"/> after it. <paramref name="secondsToTouchdown"/> is negative after the touchdown (minus the seconds since).</summary>
        public static float DescentDegrees(float drop, float secondsToTouchdown, float rampSeconds = 0.25f, float rollSeconds = 0.1f, float perHalfUnit = 38f, float max = 45f)
        {
            if (drop <= 0.02f) return 0f;
            float full = Math.Min(drop / 0.5f * perHalfUnit, max);
            if (secondsToTouchdown >= 0f) { float t = Math.Clamp(1f - secondsToTouchdown / rampSeconds, 0f, 1f); return full * t * t * (3f - 2f * t); }
            float r = Math.Clamp(-secondsToTouchdown / rollSeconds, 0f, 1f); return full * (1f - r * r * (3f - 2f * r));
        }
    }
}
