using Microsoft.Xna.Framework;
using BTTYEngine.Sim;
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

        /// <summary>Convenience global used by the game. Tests and demos can construct managers with setAsInstance: false.</summary>
        public static FireManager Instance;

        public const float ImpactSpawnRatePerStrength = 220f;

        readonly List<FireEmitter> emitters = new List<FireEmitter>();
        readonly List<TimedEmitter> timedEmitters = new List<TimedEmitter>();
        readonly Dictionary<(int, int, int), Stack<FireEmitter>> pool = new Dictionary<(int, int, int), Stack<FireEmitter>>();
        readonly Stack<TimedEmitter> timedPool = new Stack<TimedEmitter>();
        SimRng seedRng;

        double simulationAccumulatorMs;

        public float SimulationStepMs = 33f;
        public int MaxSimulationStepsPerFrame = 3;

        public IReadOnlyList<FireEmitter> Emitters => emitters;

        /// <summary>Emitters waiting to be reused (for tests and telemetry).</summary>
        public int PooledEmitters { get { int n = 0; foreach (var s in pool.Values) n += s.Count; return n; } }

        public FireManager(ulong? seed = null, bool setAsInstance = true)
        {
            seedRng = new SimRng(seed ?? (ulong)Helper.Random.NextInt64());
            if (setAsInstance) Instance = this;
        }

        ulong NextEmitterSeed() => ((ulong)seedRng.NextUInt() << 32) | seedRng.NextUInt();

        public FireEmitter AddEmitter(int width, int height, int depthLayers, Vector3 position)
        {
            FireEmitter emitter;
            if (pool.TryGetValue((width, height, depthLayers), out var stack) && stack.Count > 0)
            {
                emitter = stack.Pop();
                emitter.ResetTuning();
                emitter.Position = position;
                emitter.Rng = new SimRng(NextEmitterSeed());
            }
            else
            {
                emitter = new FireEmitter(width, height, depthLayers, position, NextEmitterSeed());
            }
            emitters.Add(emitter);
            return emitter;
        }

        void Recycle(FireEmitter emitter)
        {
            var key = (emitter.Width, emitter.Height, emitter.DepthLayers);
            if (!pool.TryGetValue(key, out var stack)) pool[key] = stack = new Stack<FireEmitter>();
            stack.Push(emitter);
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
            emitter.ParticleSpawnRate = ImpactSpawnRatePerStrength * clampedStrength;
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

            var timedEntry = timedPool.Count > 0 ? timedPool.Pop() : new TimedEmitter();
            timedEntry.Emitter = emitter;
            timedEntry.RemainingMs = durationMs;
            timedEntry.FadeStartMs = fadeOutMs;
            timedEntry.PeakStrength = clampedStrength;
            timedEmitters.Add(timedEntry);
            return emitter;
        }

        public bool RemoveEmitter(FireEmitter emitter)
        {
            if (emitter == null) return false;
            for (int i = timedEmitters.Count - 1; i >= 0; i--)
                if (timedEmitters[i].Emitter == emitter)
                {
                    timedEmitters[i].Emitter = null;
                    timedPool.Push(timedEmitters[i]);
                    timedEmitters.RemoveAt(i);
                }
            if (!emitters.Remove(emitter)) return false;
            Recycle(emitter);
            return true;
        }

        public void ClearEmitters()
        {
            for (int i = emitters.Count - 1; i >= 0; i--) RemoveEmitter(emitters[i]);
            simulationAccumulatorMs = 0;
        }

        public void Update(GameTime gameTime, IParticleSink particles)
            => Update(gameTime.ElapsedGameTime.TotalMilliseconds, particles);

        public void Update(double elapsedMilliseconds, IParticleSink particles)
        {
            if (emitters.Count == 0) return;

            float elapsedMs = (float)elapsedMilliseconds;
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
                    timed.Emitter.ParticleSpawnRate = ImpactSpawnRatePerStrength * timed.Emitter.SourceStrength;
                }
            }

            simulationAccumulatorMs += elapsedMilliseconds;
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
                emitters[i].EmitParticles(elapsedMilliseconds / 1000.0, particles);
        }

        public void RegisterPointLights(VoxelWorld world)
        {
            for (int i = 0; i < emitters.Count; i++)
                emitters[i].RegisterPointLight(world);
        }

        public void Reset()
        {
            // Temporary impact fires end with the round; permanent emitters just cool down.
            simulationAccumulatorMs = 0;
            for (int i = timedEmitters.Count - 1; i >= 0; i--)
                RemoveEmitter(timedEmitters[i].Emitter);
            for (int i = 0; i < emitters.Count; i++)
                emitters[i].Clear();
        }
    }
}
