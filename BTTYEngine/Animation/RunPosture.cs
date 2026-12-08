using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// A jog made from the walk: the walk clip is played faster (so the planted foot still stands still at the faster ground speed: the stride keeps its length
    /// and the cadence rises) and the body changes posture, leaning forward with the elbows bent. It eases in and out, and with no run wanted it is exactly nothing:
    /// <see cref="Scale"/> is 1 and <see cref="Apply"/> leaves the pose alone, so walking is untouched. A real run (a flight phase, its own clip and contacts) is a
    /// separate piece of work; this is the gait the walk can honestly do.
    /// </summary>
    public sealed class RunPosture
    {
        /// <summary>Speed (and clip rate) at full run, as a multiple of walking.</summary>
        public float Factor { get; set; } = 1.8f;
        /// <summary>Forward lean of the spine at full run, radians.</summary>
        public float Lean { get; set; } = 0.14f;
        /// <summary>Extra elbow flexion at full run, degrees.</summary>
        public float ElbowDegrees { get; set; } = 55f;
        /// <summary>How much further the arms swing at full run, as a multiple of the walk's own swing.</summary>
        public float SwingScale { get; set; } = 2.4f;
        /// <summary>Seconds to ease fully in or out.</summary>
        public float EaseSeconds { get; set; } = 0.35f;

        /// <summary>0 walking, 1 fully running.</summary>
        public float Weight { get; private set; }
        public bool Running => Weight > 0.001f;
        /// <summary>The multiple of walking speed and walk clip rate now: 1 when walking, <see cref="Factor"/> at full run.</summary>
        public float Scale => 1f + (Factor - 1f) * Weight;

        public void Reset() { Weight = 0f; }

        public void Update(float dt, bool wantRun)
        {
            float step = EaseSeconds > 0f ? dt / EaseSeconds : 1f;
            Weight = Math.Clamp(Weight + (wantRun ? step : -step), 0f, 1f);
        }

        /// <summary>Adds the run posture to a pose that already holds the walk: the spine leans forward and the elbows bend, in proportion to the weight.</summary>
        public void Apply(Pose pose, int spine, int elbowL, int elbowR, bool armsFree = true)
        {
            if (Weight <= 0.001f) return;
            float w = Weight * Weight * (3f - 2f * Weight);       // smooth in and out
            Add(pose, spine, Lean * w);
            float bend = -MathHelper.ToRadians(ElbowDegrees) * w;   // a negative pitch bends the elbow (the rig's convention)
            if (armsFree) { Add(pose, elbowL, bend); Add(pose, elbowR, bend); }       // held items pose the arms themselves
        }

        /// <summary>Widens the arm swing the walk already gives the shoulders, in proportion to the weight. Pass -1 for an arm something else is posing.</summary>
        public void Swing(Pose pose, int shoulderL, int shoulderR)
        {
            if (Weight <= 0.001f) return;
            float extra = (SwingScale - 1f) * Weight * Weight * (3f - 2f * Weight);
            Widen(pose, shoulderL, extra); Widen(pose, shoulderR, extra);
        }

        static void Widen(Pose pose, int joint, float extra)
        {
            if (joint < 0) return;
            Euler.XyzFromQuaternion(pose.Rotations[joint], out float pitch, out _, out _);
            Add(pose, joint, pitch * extra);
        }

        static void Add(Pose pose, int joint, float pitch)
        {
            if (joint < 0) return;
            pose.Rotations[joint] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[joint], Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch)));
        }
    }
}
