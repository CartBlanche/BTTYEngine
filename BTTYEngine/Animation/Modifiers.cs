using System;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    /// <summary>
    /// Procedural additive animation: small changes computed from time and the walk phase rather than keyframes. Each writes deltas from rest
    /// (rotation about the joint, plus an optional root movement) for <see cref="PoseOps.AddAdditive"/>, and scales with the layer weight.
    /// </summary>
    public abstract class ProceduralModifier : IPoseSource
    {
        protected readonly Skeleton Rig;
        protected ProceduralModifier(Skeleton rig) { Rig = rig; }
        public float CycleSeconds => 0f;
        public abstract void Evaluate(float time, float phase, Pose pose);

        protected void Rotate(Pose pose, string joint, float pitch, float yaw = 0f, float roll = 0f)
        {
            int i = Rig.IndexOf(joint);
            if (i >= 0) pose.Rotations[i] = Quaternion.CreateFromYawPitchRoll(yaw, pitch, roll);
        }
    }

    /// <summary>Cold or fear: fast, small tremors in the torso, shoulders, neck and arms, each joint out of step with the others.</summary>
    public class ShiverModifier : ProceduralModifier
    {
        public float Hertz { get; set; } = 5f;
        public float Amplitude { get; set; } = 0.02f;      // radians at full weight
        public ShiverModifier(Skeleton rig) : base(rig) { }
        public override void Evaluate(float time, float phase, Pose pose)
        {
            pose.Reset();
            float w = MathF.PI * 2f * Hertz * time;
            Rotate(pose, "spine", Amplitude * 0.6f * MathF.Sin(w), 0f, -Amplitude * 0.8f * MathF.Sin(w * 1.31f + 0.7f));
            Rotate(pose, "neck", Amplitude * 0.5f * MathF.Sin(w * 0.87f + 2.1f), -Amplitude * 0.9f * MathF.Sin(w * 1.17f + 1.3f));
            Rotate(pose, "shoulderL", 0f, 0f, -Amplitude * 1.2f * MathF.Sin(w * 1.07f + 0.4f));
            Rotate(pose, "shoulderR", 0f, 0f, Amplitude * 1.2f * MathF.Sin(w * 0.93f + 2.9f));
            Rotate(pose, "elbowL", Amplitude * 0.8f * MathF.Sin(w * 1.23f + 1.9f));
            Rotate(pose, "elbowR", Amplitude * 0.8f * MathF.Sin(w * 0.79f + 0.2f));
            pose.RootTranslation = new Vector3(0f, Amplitude * 0.15f * MathF.Sin(w * 1.5f), 0f);
        }
    }

    /// <summary>Slow breathing: the chest rises and the shoulders lift a little on each breath.</summary>
    public class BreathingModifier : ProceduralModifier
    {
        public float BreathsPerSecond { get; set; } = 0.28f;
        public BreathingModifier(Skeleton rig) : base(rig) { }
        public override void Evaluate(float time, float phase, Pose pose)
        {
            pose.Reset();
            float b = 0.5f - 0.5f * MathF.Cos(MathF.PI * 2f * BreathsPerSecond * time);   // 0 to 1 and back
            Rotate(pose, "spine", -0.035f * b);
            Rotate(pose, "shoulderL", 0f, 0f, -0.05f * b);
            Rotate(pose, "shoulderR", 0f, 0f, 0.05f * b);
            Rotate(pose, "neck", 0.02f * b);
            pose.RootTranslation = new Vector3(0f, 0.01f * b, 0f);
        }
    }

    /// <summary>
    /// A limp on one side, locked to the walk: that leg swings less, the hip drops towards it and the body tips as that foot takes weight. It reads
    /// the locomotion phase, so it lines up with whatever walk is underneath. Written against a walk whose left hip swings as -ReferenceSwing x sin(2 pi (phase + PhaseOffset)):
    /// the defaults fit the generated walk (<see cref="GaitGenerator"/>, a cosine of the phase, about 0.39 radians); the original sine walk was 0.65 radians and offset 0.
    /// </summary>
    public class LimpModifier : ProceduralModifier
    {
        public bool Left { get; set; } = true;
        public float ReferenceSwing { get; set; } = 0.39f;
        /// <summary>How far, as a fraction of the cycle, the walk's hip swing is ahead of a plain sine of the phase (0.25 for a cosine).</summary>
        public float PhaseOffset { get; set; } = 0.25f;
        /// <summary>0 to 1; how much of the injured leg's swing is lost.</summary>
        public float Severity { get; set; } = 0.6f;
        public LimpModifier(Skeleton rig) : base(rig) { }
        public override void Evaluate(float time, float phase, Pose pose)
        {
            pose.Reset();
            float s = MathF.Sin(MathF.PI * 2f * (phase + PhaseOffset));            // the walk's own swing signal: the left hip swings by -ReferenceSwing * s
            float side = Left ? 1f : -1f;
            // Take back part of the injured leg's swing: the left hip is -A s, the right +A s, so the correction is +/- k A s.
            Rotate(pose, Left ? "hipL" : "hipR", side * Severity * 0.7f * ReferenceSwing * s);
            Rotate(pose, Left ? "kneeL" : "kneeR", -0.12f * Severity * MathF.Max(0f, s));
            float load = MathF.Max(0f, -side * s);                 // the injured side carries the weight while the other leg swings through
            Rotate(pose, "hips", 0f, 0f, -side * 0.10f * Severity * load);
            Rotate(pose, "spine", 0f, 0f, side * 0.06f * Severity * load);
            pose.RootTranslation = new Vector3(0f, -0.10f * Severity * load, 0f);
        }
    }
}
