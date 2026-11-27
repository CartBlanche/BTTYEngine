using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>Where and when a foot will next touch down.</summary>
    public readonly struct FootLanding
    {
        /// <summary>False when it cannot be known (the contacts have no cycle, or the foot never lands).</summary>
        public readonly bool Valid;
        /// <summary>True when the foot is on the ground now (the landing is then the next one after this stance).</summary>
        public readonly bool PlantedNow;
        /// <summary>Real seconds until the touchdown (0 when planted now and the next landing is the stride after).</summary>
        public readonly float Seconds;
        /// <summary>The ankle's world position at the touchdown, with the body carried there at its ground velocity.</summary>
        public readonly Vector3 Ankle;
        public FootLanding(bool plantedNow, float seconds, Vector3 ankle) { Valid = true; PlantedNow = plantedNow; Seconds = seconds; Ankle = ankle; }
    }

    /// <summary>
    /// Answers "where will each foot next land, and when?" for a clip-driven walk, with no solver and no pose to change. It samples the clip at the touchdown, takes the ankle where the
    /// clip puts it, and carries the body there at its ground velocity. Exact in the horizontal plane as long as nothing else moves the body horizontally (the foot systems only move it
    /// vertically); the height it reports is the clip's own, before any ground correction.
    /// </summary>
    public sealed class LandingPredictor
    {
        readonly Skeleton _rig; readonly AnimationClip _clip; readonly IContactSource _contacts; readonly int[] _ankle = new int[2];
        readonly Pose _pose; readonly Matrix[] _joints;

        public LandingPredictor(Skeleton rig, AnimationClip clip, IContactSource contacts)
        {
            _rig = rig; _clip = clip; _contacts = contacts; _ankle[0] = rig.IndexOf("ankleL"); _ankle[1] = rig.IndexOf("ankleR");
            _pose = rig.NewPose(); _joints = new Matrix[rig.JointCount];
        }

        /// <param name="left">Which foot.</param>
        /// <param name="root">The body's root matrix now (scale, heading and position).</param>
        /// <param name="clipTime">The walk layer's clip time now.</param>
        /// <param name="rate">The walk layer's time scale (clip seconds per real second).</param>
        /// <param name="groundVelocity">The body's velocity in the ground plane (y ignored).</param>
        public FootLanding Predict(bool left, in Matrix root, float clipTime, float rate, Vector3 groundVelocity)
        {
            if (_contacts.CycleSeconds < 0.1f || rate < 1e-3f) return default;
            bool planted = _contacts.Planted(left, clipTime);
            float toClip = _contacts.SecondsToPlanted(left, clipTime);
            if (planted || float.IsInfinity(toClip))
            {
                // Planted now: the next landing is after this stance ends and the foot swings. SecondsToPlanted is 0 in a stance, so look from the end of it.
                float t = clipTime; int guard = 0;
                while (_contacts.Planted(left, t) && guard++ < 400) t += _contacts.CycleSeconds / 200f;
                toClip = _contacts.SecondsToPlanted(left, t) + (t - clipTime);
                if (float.IsInfinity(toClip) || guard >= 400) return default;
            }
            float seconds = toClip / rate;
            _clip.Sample(clipTime + toClip, _pose);
            _rig.EvaluateJoints(_pose, Matrix.Identity, _joints);
            var move = new Vector3(groundVelocity.X * seconds, 0f, groundVelocity.Z * seconds);
            var at = Vector3.Transform(_joints[_ankle[left ? 0 : 1]].Translation, root * Matrix.CreateTranslation(move));
            return new FootLanding(planted, seconds, at);
        }
    }
}
