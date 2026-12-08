using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine
{
    /// <summary>
    /// One camera shot of a scripted scene, as an orbit round a subject: where it starts and where it has moved to by the end. A new shot is a cut.
    /// The game supplies the subject's position each time, so a shot can follow.
    /// </summary>
    public struct OrbitShot
    {
        public float Seconds;
        public float YawFrom, YawTo, PitchFrom, PitchTo, DistanceFrom, DistanceTo;
        /// <summary>From the subject to the point looked at.</summary>
        public Vector3 Offset;

        public static OrbitShot Hold(float yaw, float pitch, float distance, Vector3 offset) => Move(0f, yaw, yaw, pitch, pitch, distance, distance, offset);

        public static OrbitShot Move(float seconds, float yawFrom, float yawTo, float pitchFrom, float pitchTo, float distanceFrom, float distanceTo, Vector3 offset) =>
            new OrbitShot { Seconds = seconds, YawFrom = yawFrom, YawTo = yawTo, PitchFrom = pitchFrom, PitchTo = pitchTo, DistanceFrom = distanceFrom, DistanceTo = distanceTo, Offset = offset };

        /// <summary>The camera this many seconds into the shot; it eases in and out and then holds.</summary>
        public readonly void At(float time, Vector3 subject, out float yaw, out float pitch, out float distance, out Vector3 target)
        {
            float t = Seconds <= 0f ? 1f : Math.Clamp(time / Seconds, 0f, 1f);
            t = t * t * (3f - 2f * t);
            yaw = MathHelper.Lerp(YawFrom, YawTo, t); pitch = MathHelper.Lerp(PitchFrom, PitchTo, t); distance = MathHelper.Lerp(DistanceFrom, DistanceTo, t);
            target = subject + Offset;
        }
    }
}
