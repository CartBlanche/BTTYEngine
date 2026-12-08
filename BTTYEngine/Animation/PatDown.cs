using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// A person on fire patting the flames out: both hands slap the sides of the body at the height the fire has reached, alternating, and for a low fire the body
    /// bends forward to reach (the lower the fire, the deeper the bend). A layer over the arms and the spine only, so it never takes the controls: the body can
    /// keep walking, running and wade into water while it plays. It eases in and out with <see cref="Weight"/> and is exactly nothing at weight 0. A hand that holds
    /// something is left alone. The animation does not put anything out: whether patting helps is the game's decision (the flag is <see cref="Patting"/>).
    /// </summary>
    public sealed class PatDown
    {
        /// <summary>Seconds to ease in or out.</summary>
        public float EaseSeconds { get; set; } = 0.25f;
        /// <summary>Slaps per second for each hand (the hands alternate).</summary>
        public float Hz { get; set; } = 2.6f;
        /// <summary>Slap travel up and down the body, as a fraction of the distance from the ankle to the shoulder.</summary>
        public float Travel { get; set; } = 0.07f;
        /// <summary>Forward bend of the spine when the fire is at the feet, radians. A fire at the chest bends nothing.</summary>
        public float MaxBend { get; set; } = 0.85f;
        /// <summary>The highest the hands go, as a fraction of the way from the ankle to the shoulder (the chest, never the face).</summary>
        public float HighestLevel { get; set; } = 0.95f;

        public float Weight { get; private set; }
        public float Level { get; private set; }
        public bool Patting => Weight > 0.001f;
        float _time;

        public void Reset() { Weight = 0f; Level = 0f; _time = 0f; }

        /// <summary>Call once a frame. <paramref name="level"/> is how high the fire reaches (0 feet, 1 head).</summary>
        public void Update(float dt, bool burning, float level)
        {
            float step = EaseSeconds > 0f ? dt / EaseSeconds : 1f;
            Weight = Math.Clamp(Weight + (burning ? step : -step), 0f, 1f);
            Level += (Math.Clamp(level, 0f, 1f) - Level) * Math.Min(1f, 6f * dt);       // the hands follow the flames up the body
            if (Weight > 0f) _time += dt;
        }

        float Eased => Weight * Weight * (3f - 2f * Weight);

        /// <summary>The forward bend of the spine for the current level, radians (0 when not patting). Add it to the spine before the legs are planted.</summary>
        public float Bend => MaxBend * Eased * Math.Clamp(1f - Level / 0.7f, 0f, 1f);

        /// <summary>Adds the forward bend to the spine of a pose.</summary>
        public void ApplyBend(Pose pose, int spine)
        {
            float b = Bend; if (b <= 0.0005f || spine < 0) return;
            pose.Rotations[spine] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[spine], Quaternion.CreateFromAxisAngle(Vector3.UnitX, b)));
        }

        /// <summary>
        /// Puts the free hands on the sides of the body at the fire's level. Call after the pose is final apart from the arms; <paramref name="joints"/> is scratch
        /// (one matrix per joint). Solves with the two-bone arm solvers, weighted by the ease.
        /// </summary>
        public void ApplyHands(Skeleton rig, Pose pose, in Matrix root, Matrix[] joints, TwoBoneIk armL, TwoBoneIk armR, bool leftFree = true, bool rightFree = true)
        {
            if (Weight <= 0.001f) return;
            rig.EvaluateJoints(pose, root, joints);
            int ankleL = rig.IndexOf("ankleL"), hipL = rig.IndexOf("hipL"), hipR = rig.IndexOf("hipR"), shoulderL = rig.IndexOf("shoulderL"), shoulderR = rig.IndexOf("shoulderR");
            if (ankleL < 0 || hipL < 0 || hipR < 0 || shoulderL < 0 || shoulderR < 0) return;
            float footY = joints[ankleL].Translation.Y, shoulderY = (joints[shoulderL].Translation.Y + joints[shoulderR].Translation.Y) * 0.5f;
            float span = Math.Max(1e-3f, shoulderY - footY);
            var right = Vector3.TransformNormal(-Vector3.UnitX, root); right.Y = 0f; if (right.LengthSquared() < 1e-8f) return; right.Normalize();
            var fwd = Vector3.TransformNormal(Vector3.UnitZ, root); fwd.Y = 0f; if (fwd.LengthSquared() < 1e-8f) return; fwd.Normalize();
            float w = Eased;
            for (int side = 0; side < 2; side++)
            {
                bool left = side == 0;
                if (left ? !leftFree : !rightFree) continue;
                var hip = joints[left ? hipL : hipR].Translation; var sh = joints[left ? shoulderL : shoulderR].Translation;
                float phase = _time * Hz * MathF.PI * 2f + (left ? 0f : MathF.PI);
                float slap = MathF.Sin(phase);
                float level = Math.Min(Level, HighestLevel);
                float y = footY + span * (level + Travel * slap);
                float s = left ? -1f : 1f;
                float outward = 0.06f * span + 0.05f * span * (0.5f + 0.5f * MathF.Cos(phase));       // in and out with each slap
                var target = new Vector3(hip.X, y, hip.Z) + right * (s * outward) + fwd * (0.03f * span);
                var pole = sh + right * (s * 0.45f * span) + new Vector3(0f, -0.3f * span, 0f) - fwd * (0.15f * span);
                (left ? armL : armR).Solve(pose, root, target, pole, w, joints);
            }
        }
    }
}
