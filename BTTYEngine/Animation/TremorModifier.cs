using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>A preset ready to run: joint indices resolved against a skeleton. Immutable; one profile can drive many <see cref="TremorModifier"/>s.</summary>
    public sealed class TremorProfile
    {
        public string Id { get; init; }
        public float Hertz { get; init; }
        public float Amplitude { get; init; }
        public float Irregularity { get; init; }
        public int[] Joints { get; init; } = Array.Empty<int>();
        public float[] Weights { get; init; } = Array.Empty<float>();
        public Vector3[] Axes { get; init; } = Array.Empty<Vector3>();          // pitch, yaw, roll mix per joint
        public int[] BiasJoints { get; init; } = Array.Empty<int>();
        public Quaternion[] Bias { get; init; } = Array.Empty<Quaternion>();
        public float RootBob { get; init; }
        public float RootSway { get; init; }
    }

    /// <summary>
    /// A data-driven additive modifier: the same movement code as a shiver, but every parameter comes from a <see cref="TremorProfile"/>, so a drunk's slow
    /// sway, a zombie's lurch, cold, and a tremor that favours the arms are all just presets. The knobs (<see cref="Hertz"/>, <see cref="Amplitude"/>,
    /// <see cref="Irregularity"/>) can also be changed live. Deterministic: it depends only on time.
    /// </summary>
    public sealed class TremorModifier : ProceduralModifier
    {
        public TremorProfile Profile { get; }
        public float Hertz { get; set; }
        public float Amplitude { get; set; }
        public float Irregularity { get; set; }

        public TremorModifier(Skeleton rig, TremorProfile profile) : base(rig)
        {
            Profile = profile; Hertz = profile.Hertz; Amplitude = profile.Amplitude; Irregularity = profile.Irregularity;
        }

        public override void Evaluate(float time, float phase, Pose pose)
        {
            pose.Reset();
            var p = Profile;
            float irr = Math.Clamp(Irregularity, 0f, 1f);
            // Irregularity wanders the speed and the size slowly, using sums of unrelated sines so it never visibly repeats within a minute.
            float wander = 1f + irr * 0.45f * MathF.Sin(time * 0.71f + 0.3f) * MathF.Sin(time * 0.37f + 1.7f);
            float surge = 1f - irr * 0.5f * (0.5f + 0.5f * MathF.Sin(time * 0.53f + 2.2f));
            float w = MathF.PI * 2f * Hertz * time * wander;

            for (int i = 0; i < p.Joints.Length; i++)
            {
                int j = p.Joints[i];
                float k = Amplitude * p.Weights[i] * surge;
                var a = p.Axes[i];
                // Each joint (and each axis of it) is out of step with the others, fixed by its index so the result is repeatable.
                float ph = j * 1.713f;
                float pitch = a.X * k * MathF.Sin(w * (1f + 0.07f * (j % 5)) + ph);
                float yaw = a.Y * k * MathF.Sin(w * (1f + 0.11f * (j % 4)) + ph + 1.9f);
                float roll = a.Z * k * MathF.Sin(w * (1f + 0.05f * (j % 7)) + ph + 3.7f);
                pose.Rotations[j] = Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll);
            }
            for (int i = 0; i < p.BiasJoints.Length; i++)
            {
                int j = p.BiasJoints[i];
                pose.Rotations[j] = Quaternion.Normalize(Quaternion.Concatenate(pose.Rotations[j], p.Bias[i]));
            }
            // Whole-body movement at the main frequency: a drunk's sway side to side, a lurch up and down at twice the rate (each step).
            pose.RootTranslation = new Vector3(p.RootSway * Voxel.SIZE * surge * MathF.Sin(w * 0.5f + 0.4f), p.RootBob * Voxel.SIZE * surge * MathF.Sin(w * 2f), 0f);
        }
    }
}
