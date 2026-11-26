using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>Keyframes for one joint: times (ascending, seconds) and the rotation at each.</summary>
    public sealed class RotationTrack
    {
        public int Joint { get; init; }
        public float[] Times { get; init; }
        public Quaternion[] Rotations { get; init; }
    }

    /// <summary>A stretch of a looping clip in which a joint (an ankle) carries weight: fractions of the cycle; <see cref="End"/> may exceed 1 and wrap.</summary>
    public sealed class ContactSpan
    {
        public int Joint { get; init; }
        public float Start { get; init; }
        public float End { get; init; }
    }

    /// <summary>
    /// A set of joint keyframes bound to one skeleton. Sampling gives a <see cref="Pose"/>: rotations are interpolated with slerp, and a looping
    /// clip wraps from its last key back to its first. An additive clip stores deltas from the rest pose and is meant for <see cref="PoseOps.AddAdditive"/>.
    /// Sampling allocates nothing.
    /// </summary>
    public sealed class AnimationClip
    {
        public string Id { get; init; }
        public float Duration { get; init; }
        public bool Loop { get; init; }
        public bool Additive { get; init; }
        public RotationTrack[] Tracks { get; init; } = Array.Empty<RotationTrack>();
        public float[] RootTimes { get; init; } = Array.Empty<float>();
        public Vector3[] RootPositions { get; init; } = Array.Empty<Vector3>();
        /// <summary>Authored foot contacts (empty when the clip has none; see <c>ClipEntry.Contacts</c>).</summary>
        public ContactSpan[] Contacts { get; init; } = Array.Empty<ContactSpan>();
        public bool HasContacts => Contacts.Length > 0;

        /// <summary>True when the joint carries weight at this time (seconds; wraps for a looping clip).</summary>
        public bool IsPlanted(int joint, float time)
        {
            float u = Phase(time);
            foreach (var c in Contacts) if (c.Joint == joint && InSpan(c, u)) return true;
            return false;
        }

        float Phase(float time) { float u = Normalise(time) / Duration; u -= MathF.Floor(u); return u; }
        static bool InSpan(ContactSpan c, float u) => (u >= c.Start && u <= c.End) || (c.End > 1f && u + 1f <= c.End);

        /// <summary>Wraps a time into the clip: looping clips repeat, others clamp at the ends.</summary>
        public float Normalise(float time)
        {
            if (Duration <= 0f) return 0f;
            if (Loop) { time %= Duration; return time < 0f ? time + Duration : time; }
            return Math.Clamp(time, 0f, Duration);
        }

        /// <summary>Phase 0 to 1 through the clip.</summary>
        public float PhaseAt(float time) => Duration <= 0f ? 0f : Normalise(time) / Duration;

        /// <summary>
        /// Writes the clip's pose at <paramref name="time"/> into <paramref name="pose"/>. Joints without a track get the identity rotation, which
        /// is the rest pose for a normal clip and "no change" for an additive one.
        /// </summary>
        public void Sample(float time, Pose pose)
        {
            pose.Reset();
            float t = Normalise(time);
            foreach (var track in Tracks) pose.Rotations[track.Joint] = SampleRotation(track.Times, track.Rotations, t);
            if (RootTimes.Length > 0) pose.RootTranslation = SamplePosition(t);
        }

        Quaternion SampleRotation(float[] times, Quaternion[] values, float t)
        {
            int n = times.Length;
            if (n == 1) return values[0];
            if (t <= times[0] && !Loop) return values[0];
            if (t >= times[n - 1])
            {
                if (!Loop) return values[n - 1];
                // Between the last key and the end of the clip, blend towards the first key (which sits at the start of the next repeat).
                float span = Duration - times[n - 1] + times[0];
                float u = span <= 1e-6f ? 0f : (t - times[n - 1]) / span;
                return Quaternion.Slerp(values[n - 1], values[0], u);
            }
            if (t < times[0])   // looping clip, before its first key: the tail of the previous repeat
            {
                float span = Duration - times[n - 1] + times[0];
                float u = span <= 1e-6f ? 0f : (Duration - times[n - 1] + t) / span;
                return Quaternion.Slerp(values[n - 1], values[0], u);
            }
            int i = 0;
            while (i < n - 2 && t >= times[i + 1]) i++;
            float k = (t - times[i]) / Math.Max(1e-6f, times[i + 1] - times[i]);
            return Quaternion.Slerp(values[i], values[i + 1], k);
        }

        Vector3 SamplePosition(float t)
        {
            int n = RootTimes.Length;
            if (n == 1 || t <= RootTimes[0]) return RootPositions[0];
            if (t >= RootTimes[n - 1])
            {
                if (!Loop) return RootPositions[n - 1];
                float span = Duration - RootTimes[n - 1] + RootTimes[0];
                float u = span <= 1e-6f ? 0f : (t - RootTimes[n - 1]) / span;
                return Vector3.Lerp(RootPositions[n - 1], RootPositions[0], u);
            }
            int i = 0;
            while (i < n - 2 && t >= RootTimes[i + 1]) i++;
            float k = (t - RootTimes[i]) / Math.Max(1e-6f, RootTimes[i + 1] - RootTimes[i]);
            return Vector3.Lerp(RootPositions[i], RootPositions[i + 1], k);
        }
    }
}
