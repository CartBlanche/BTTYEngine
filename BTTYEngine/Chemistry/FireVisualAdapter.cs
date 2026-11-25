using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BTTYEngine.Chemistry
{
    /// <summary>
    /// Turns burning cells into visuals without ever touching the simulation: burning cells are grouped into small
    /// buckets (default 2x2x2 voxels) and each bucket gets one pooled <see cref="FireEmitter"/>, so a burning field
    /// costs a bounded number of emitters and at most <see cref="MaxLights"/> point lights (the shader has 8 slots).
    /// The emitter is a renderer for the simulation, not the other way round.
    /// </summary>
    public sealed class FireVisualAdapter
    {
        struct Bucket { public int Count; public int MaxY; }

        public int BucketSize = 2;
        public int MaxEmitters = 24;
        public int MaxLights = 8;

        readonly Dictionary<long, Bucket> _buckets = new Dictionary<long, Bucket>();
        readonly Dictionary<long, FireEmitter> _emitters = new Dictionary<long, FireEmitter>();
        readonly List<ChemistrySim.BurningCell> _cells = new List<ChemistrySim.BurningCell>();
        readonly List<KeyValuePair<long, Bucket>> _ranked = new List<KeyValuePair<long, Bucket>>();
        readonly List<long> _remove = new List<long>();
        readonly HashSet<long> _keep = new HashSet<long>();
        readonly List<FireEmitter> _lit = new List<FireEmitter>();

        public int ActiveEmitters => _emitters.Count;

        static long BKey(int x, int y, int z) => (long)(x & 0xFFFFF) | ((long)(y & 0xFFFFF) << 20) | ((long)(z & 0xFFFFF) << 40);

        public void Update(ChemistrySim sim, FireManager fire)
        {
            sim.GetBurning(_cells);
            _buckets.Clear();
            int B = Math.Max(1, BucketSize);
            foreach (var c in _cells)
            {
                long key = BKey(c.X / B, c.Y / B, c.Z / B);
                _buckets.TryGetValue(key, out var b);
                b.Count++;
                b.MaxY = b.Count == 1 ? c.Y : Math.Max(b.MaxY, c.Y);
                _buckets[key] = b;
            }

            _ranked.Clear();
            foreach (var kv in _buckets) _ranked.Add(kv);
            // Strongest first; ties broken by key so the choice is stable from frame to frame.
            _ranked.Sort((a, b) => a.Value.Count != b.Value.Count ? b.Value.Count.CompareTo(a.Value.Count) : a.Key.CompareTo(b.Key));
            if (_ranked.Count > MaxEmitters) _ranked.RemoveRange(MaxEmitters, _ranked.Count - MaxEmitters);

            _keep.Clear();
            _lit.Clear();
            float cell = B * Voxel.SIZE / 3f;
            float full = B * B * B * 0.5f;
            foreach (var kv in _ranked)
            {
                _keep.Add(kv.Key);
                if (!_emitters.TryGetValue(kv.Key, out var e))
                {
                    e = fire.AddEmitter(3, 5, 3, Vector3.Zero);
                    e.CellWidth = e.CellHeight = e.LayerSpacing = cell;
                    e.ParticleScale = 0.16f;
                    e.ParticleSpawnRate = 40f;
                    e.MaxParticlesPerFrame = 4;
                    e.LightRadius = 9f; e.LightRadiusOverdrive = 6f;
                    e.LightIntensity = 0.55f; e.LightIntensityOverdrive = 0.5f;
                    _emitters[kv.Key] = e;
                }
                long k = kv.Key;
                int bx = (int)(k & 0xFFFFF), by = (int)((k >> 20) & 0xFFFFF), bz = (int)((k >> 40) & 0xFFFFF);
                e.Position = new Vector3((bx * B + B * 0.5f) * Voxel.SIZE, (kv.Value.MaxY + 1) * Voxel.SIZE, (bz * B + B * 0.5f) * Voxel.SIZE);
                e.SourceStrength = MathHelper.Clamp(kv.Value.Count / full, 0.35f, 1f);
                if (_lit.Count < MaxLights) _lit.Add(e);
            }

            _remove.Clear();
            foreach (var kv in _emitters) if (!_keep.Contains(kv.Key)) _remove.Add(kv.Key);
            foreach (var key in _remove) { fire.RemoveEmitter(_emitters[key]); _emitters.Remove(key); }
        }

        /// <summary>Registers point lights for the strongest emitters only (<see cref="MaxLights"/>), not for every emitter.</summary>
        public int RegisterPointLights(VoxelWorld world)
        {
            foreach (var e in _lit) e.RegisterPointLight(world);
            return _lit.Count;
        }

        /// <summary>Drops every emitter this adapter created (scene reset).</summary>
        public void Clear(FireManager fire)
        {
            foreach (var e in _emitters.Values) fire.RemoveEmitter(e);
            _emitters.Clear(); _lit.Clear();
        }
    }
}
