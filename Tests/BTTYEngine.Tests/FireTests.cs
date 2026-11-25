using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Xunit;

namespace BTTYEngine.Tests
{
    public class FireTests
    {
        sealed class CaptureSink : IParticleSink
        {
            public readonly List<(Vector3 pos, Color col)> Spawned = new List<(Vector3, Color)>();
            public void Spawn(Vector3 pos, Vector3 speed, float scale, Color col, double life, bool gravity) => Spawned.Add((pos, col));
        }

        static ulong Run(ulong seed, int steps, CaptureSink sink)
        {
            var e = new FireEmitter(8, 12, 3, Vector3.Zero, seed);
            for (int i = 0; i < steps; i++) { e.Step(); e.EmitParticles(1 / 30.0, sink); }
            return e.StateHash();
        }

        [Fact]
        public void SameSeedGivesIdenticalFireAndParticles()
        {
            var a = new CaptureSink(); var b = new CaptureSink();
            Assert.Equal(Run(7, 60, a), Run(7, 60, b));
            Assert.Equal(a.Spawned, b.Spawned);
            Assert.NotEmpty(a.Spawned);
        }

        [Fact]
        public void DifferentSeedsDiverge()
        {
            Assert.NotEqual(Run(7, 60, new CaptureSink()), Run(8, 60, new CaptureSink()));
        }

        [Fact]
        public void FireBurnsUpFromTheSource()
        {
            var e = new FireEmitter(6, 10, 1, Vector3.Zero, 1);
            for (int i = 0; i < 20; i++) e.Step();
            Assert.True(e.HottestIntensity > 20);
        }

        [Fact]
        public void ImpactFireExpiresAndIsPooled()
        {
            var m = new FireManager(1, setAsInstance: false);
            m.SpawnTemporaryImpactFire(Vector3.Zero, durationMs: 500, fadeOutMs: 200);
            Assert.Single(m.Emitters);
            m.Update(300, new CaptureSink());
            Assert.Single(m.Emitters);
            m.Update(300, new CaptureSink());
            Assert.Empty(m.Emitters);
            Assert.Equal(1, m.PooledEmitters);
        }

        [Fact]
        public void PooledEmitterIsReusedWithCleanTuning()
        {
            var m = new FireManager(1, setAsInstance: false);
            var first = m.SpawnTemporaryImpactFire(Vector3.Zero, width: 8, height: 12, depthLayers: 3, durationMs: 400, fadeOutMs: 100);
            m.Update(500, null);
            Assert.Equal(1, m.PooledEmitters);

            var second = m.AddEmitter(8, 12, 3, new Vector3(5, 5, 5));
            Assert.Same(first, second);
            Assert.Equal(0, m.PooledEmitters);
            Assert.Equal(FireEmitter.DefaultParticleSpawnRate, second.ParticleSpawnRate);
            Assert.Equal(FireEmitter.DefaultLightRadius, second.LightRadius);
            Assert.Equal(new Vector3(5, 5, 5), second.Position);
            Assert.Equal(0, second.HottestIntensity);
        }

        [Fact]
        public void ResetRemovesTemporaryFireButKeepsPermanentEmitters()
        {
            var m = new FireManager(1, setAsInstance: false);
            var permanent = m.AddEmitter(6, 8, 1, Vector3.Zero);
            m.SpawnTemporaryImpactFire(Vector3.Zero, durationMs: 5000, fadeOutMs: 1000);
            Assert.Equal(2, m.Emitters.Count);

            m.Reset();

            Assert.Single(m.Emitters);
            Assert.Same(permanent, m.Emitters[0]);
            // The old bug: the temporary fire survived Reset and burned forever.
            for (int i = 0; i < 100; i++) m.Update(100, null);
            Assert.Single(m.Emitters);
        }

        [Fact]
        public void ManagerSeedMakesWholeSimulationReproducible()
        {
            ulong Hash(ulong seed)
            {
                var m = new FireManager(seed, setAsInstance: false);
                var em = m.SpawnTemporaryImpactFire(Vector3.Zero, durationMs: 2000, fadeOutMs: 500);
                var sink = new CaptureSink();
                for (int i = 0; i < 30; i++) m.Update(33, sink);
                return em.StateHash() ^ (ulong)sink.Spawned.Count;
            }
            Assert.Equal(Hash(3), Hash(3));
            Assert.NotEqual(Hash(3), Hash(4));
        }

        [Fact]
        public void InstanceIsOnlySetWhenRequested()
        {
            FireManager.Instance = null;
            new FireManager(1, setAsInstance: false);
            Assert.Null(FireManager.Instance);
            var m = new FireManager(1);
            Assert.Same(m, FireManager.Instance);
            FireManager.Instance = null;
        }
    }
}
