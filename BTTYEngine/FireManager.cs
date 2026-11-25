using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace BTTYEngine
{
    public class FireManager
    {
        sealed class TimedEmitter
        {
            public FireEmitter Emitter;
            public float RemainingMs;
            public float FadeStartMs;
            public float PeakStrength;
        }

        public static FireManager Instance;

        readonly List<FireEmitter> emitters = new List<FireEmitter>();
        readonly List<TimedEmitter> timedEmitters = new List<TimedEmitter>();

        double simulationAccumulatorMs;

        public float SimulationStepMs = 33f;
        public int MaxSimulationStepsPerFrame = 3;

        public IReadOnlyList<FireEmitter> Emitters => emitters;

        public FireManager()
        {
            Instance = this;
        }

        public FireEmitter AddEmitter(int width, int height, int depthLayers, Vector3 position)
        {
            var emitter = new FireEmitter(width, height, depthLayers, position);
            emitters.Add(emitter);
            return emitter;
        }

        public FireEmitter SpawnTemporaryImpactFire(
            Vector3 position,
            float strength = 1f,
            float durationMs = 1200f,
            float fadeOutMs = 700f,
            int width = 8,
            int height = 12,
            int depthLayers = 4)
        {
            if (durationMs <= 0f) throw new ArgumentOutOfRangeException(nameof(durationMs));
            if (fadeOutMs <= 0f || fadeOutMs >= durationMs) throw new ArgumentOutOfRangeException(nameof(fadeOutMs));

            var emitter = AddEmitter(width, height, depthLayers, position);
            float clampedStrength = MathHelper.Clamp(strength, 0f, 1f);
            emitter.SourceStrength = clampedStrength;
            emitter.DecayMax = 3;
            emitter.HorizontalDrift = 1;
            emitter.LayerBleed = 0.35f;
            emitter.ParticleSpawnRate = 220f * clampedStrength;
            emitter.MaxParticlesPerFrame = 24;
            emitter.ParticleLifeMs = 1300;
            emitter.MinParticleIntensity = 4;
            emitter.ParticleScale = 0.30f;
            emitter.EmberLift = 0.055f;
            emitter.EmberRandomX = 0.024f;
            emitter.EmberRandomDepth = 0.022f;
            emitter.LightRadius = 18f;
            emitter.LightIntensity = 0.70f;
            emitter.LightRadiusOverdrive = 12f;
            emitter.LightIntensityOverdrive = 0.90f;
            emitter.Step();
            emitter.Step();

            timedEmitters.Add(new TimedEmitter
            {
                Emitter = emitter,
                RemainingMs = durationMs,
                FadeStartMs = fadeOutMs,
                PeakStrength = clampedStrength,
            });
            return emitter;
        }

        public bool RemoveEmitter(FireEmitter emitter)
        {
            if (emitter == null) return false;
            for (int i = timedEmitters.Count - 1; i >= 0; i--)
                if (timedEmitters[i].Emitter == emitter)
                    timedEmitters.RemoveAt(i);
            return emitters.Remove(emitter);
        }

        public void ClearEmitters()
        {
            emitters.Clear();
            timedEmitters.Clear();
            simulationAccumulatorMs = 0;
        }

        public void Update(GameTime gameTime, ParticleController particles)
        {
            if (emitters.Count == 0) return;

            float elapsedMs = (float)gameTime.ElapsedGameTime.TotalMilliseconds;
            for (int i = timedEmitters.Count - 1; i >= 0; i--)
            {
                var timed = timedEmitters[i];
                timed.RemainingMs -= elapsedMs;
                if (timed.RemainingMs <= 0f)
                {
                    RemoveEmitter(timed.Emitter);
                    continue;
                }

                if (timed.RemainingMs <= timed.FadeStartMs)
                {
                    float t = timed.RemainingMs / timed.FadeStartMs;
                    timed.Emitter.SourceStrength = timed.PeakStrength * MathHelper.Clamp(t, 0f, 1f);
                    timed.Emitter.ParticleSpawnRate = 220f * timed.Emitter.SourceStrength;
                }
            }

            simulationAccumulatorMs += gameTime.ElapsedGameTime.TotalMilliseconds;
            int maxSteps = Math.Max(1, MaxSimulationStepsPerFrame);
            int steps = 0;
            while (simulationAccumulatorMs >= SimulationStepMs && steps < maxSteps)
            {
                for (int i = 0; i < emitters.Count; i++)
                    emitters[i].Step();
                simulationAccumulatorMs -= SimulationStepMs;
                steps++;
            }

            if (steps == maxSteps && simulationAccumulatorMs > SimulationStepMs)
                simulationAccumulatorMs = SimulationStepMs;

            for (int i = 0; i < emitters.Count; i++)
                emitters[i].EmitParticles(gameTime, particles);
        }

        public void RegisterPointLights(VoxelWorld world)
        {
            for (int i = 0; i < emitters.Count; i++)
                emitters[i].RegisterPointLight(world);
        }

        public void Reset()
        {
            simulationAccumulatorMs = 0;
            timedEmitters.Clear();
            for (int i = 0; i < emitters.Count; i++)
                emitters[i].Clear();
        }
    }
}
