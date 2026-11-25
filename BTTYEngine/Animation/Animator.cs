using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Animation
{
    public enum LayerMode { Override, Additive }

    /// <summary>Anything that can write a pose: a clip, or a procedural modifier. <paramref name="phase"/> is the locomotion cycle (0 to 1) so modifiers can stay in step with the walk.</summary>
    public interface IPoseSource
    {
        void Evaluate(float time, float phase, Pose pose);
        /// <summary>Length of one cycle in seconds, or 0 when it does not cycle (modifiers).</summary>
        float CycleSeconds { get; }
    }

    public sealed class ClipSource : IPoseSource
    {
        public AnimationClip Clip { get; }
        public ClipSource(AnimationClip clip) { Clip = clip; }
        public void Evaluate(float time, float phase, Pose pose) => Clip.Sample(time, pose);
        public float CycleSeconds => Clip.Loop ? Clip.Duration : 0f;
    }

    /// <summary>
    /// One layer in an <see cref="Animator"/>: a source, how it combines (override or additive), how strongly, and where on the body. The weight
    /// eases to its target over <see cref="BlendSeconds"/> so switching a layer on or off never pops.
    /// </summary>
    public sealed class AnimLayer
    {
        public string Name { get; }
        public IPoseSource Source { get; }
        public LayerMode Mode { get; }
        public BoneMask Mask { get; set; }
        /// <summary>The weight this layer is heading for when enabled.</summary>
        public float TargetWeight { get; set; } = 1f;
        public bool Enabled { get; set; } = true;
        public float BlendSeconds { get; set; } = 0.25f;
        public float TimeScale { get; set; } = 1f;
        /// <summary>Marks the layer whose cycle defines the locomotion phase that modifiers (a limp) follow.</summary>
        public bool DrivesPhase { get; set; }
        public float Weight { get; private set; }
        public float Time { get; private set; }

        public AnimLayer(string name, IPoseSource source, LayerMode mode, BoneMask mask = null, bool enabled = true, float weight = 1f)
        {
            Name = name; Source = source; Mode = mode; Mask = mask; Enabled = enabled; TargetWeight = weight;
            Weight = enabled ? weight : 0f;
        }

        internal void Advance(float dt)
        {
            Time += dt * TimeScale;
            float goal = Enabled ? TargetWeight : 0f;
            float step = BlendSeconds <= 1e-5f ? float.MaxValue : dt / BlendSeconds * Math.Max(1f, Math.Abs(TargetWeight));
            Weight = Weight < goal ? Math.Min(goal, Weight + step) : Math.Max(goal, Weight - step);
        }

        internal void Restart() { Time = 0f; }
    }

    /// <summary>
    /// Combines layers into one pose: the layers run in order, each laid over what is below it, as an override (moves joints towards its pose) or as
    /// additive (adds its deltas). With masks this gives an upper-body wave over a full-body walk, and a limp or shiver over any base motion, from a
    /// few layers instead of a clip for every combination. Deterministic: no clocks or randomness, time is whatever <see cref="Update"/> is given.
    /// </summary>
    public sealed class Animator
    {
        public Skeleton Skeleton { get; }
        public List<AnimLayer> Layers { get; } = new List<AnimLayer>();
        /// <summary>Locomotion phase 0 to 1, taken from the layer that drives it (or 0).</summary>
        public float Phase { get; private set; }
        public float PhaseOffset { get; set; }
        /// <summary>When true (the default), the final pose is held inside the rig's joint limits, whatever the layers did.</summary>
        public bool EnforceLimits { get; set; } = true;

        /// <summary>Optional: hides hard cuts. Call <see cref="Cut"/> just before an abrupt change and the jump is smoothed away.</summary>
        public Inertializer Smoother { get; set; }

        readonly Pose _scratch;

        public Animator(Skeleton skeleton) { Skeleton = skeleton; _scratch = skeleton.NewPose(); }

        public AnimLayer Add(AnimLayer layer) { Layers.Add(layer); return layer; }
        public AnimLayer Find(string name) => Layers.Find(l => l.Name == name);

        /// <summary>Marks an abrupt change (call it just before switching layers with a zero blend time). No effect without a <see cref="Smoother"/>.</summary>
        public void Cut() => Smoother?.Cut();

        public void Update(float dt)
        {
            Smoother?.Advance(dt);
            foreach (var l in Layers)
            {
                l.Advance(dt);
                if (l.DrivesPhase && l.Source.CycleSeconds > 0f && l.Weight > 0f)
                {
                    float p = (l.Time / l.Source.CycleSeconds + PhaseOffset) % 1f;
                    Phase = p < 0f ? p + 1f : p;
                }
            }
        }

        /// <summary>Resets <paramref name="result"/> to the rest pose and lays every layer over it, bottom first.</summary>
        public void Evaluate(Pose result)
        {
            result.Reset();
            foreach (var l in Layers)
            {
                if (l.Weight <= 0f) continue;
                l.Source.Evaluate(l.Time + PhaseOffset * Math.Max(1f, l.Source.CycleSeconds), Phase, _scratch);
                if (l.Mode == LayerMode.Override) PoseOps.Override(result, _scratch, l.Weight, l.Mask);
                else PoseOps.AddAdditive(result, _scratch, l.Weight, l.Mask);
            }
            Smoother?.Apply(result);
            if (EnforceLimits) Skeleton.ApplyLimits(result);
        }
    }
}
