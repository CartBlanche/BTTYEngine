using System;
using System.Collections.Generic;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace FireDemo
{
    static class Program
    {
        static void Main(string[] args)
        {
            using var game = new FireDemoGame(args);
            game.Run();
        }
    }

    /// <summary>The existing Doom-style fire running on the shared host. Baseline for the Chemistry demo.</summary>
    sealed class FireDemoGame : DemoGame
    {
        sealed class FireSystem : ISimSystem
        {
            readonly FireDemoGame _g;
            public FireSystem(FireDemoGame g) { _g = g; }
            public string Name => "fire";
            public int Divisor => 1;
            public void Step(in SimStep step)
            {
                _g._fire.Update(step.Dt * 1000.0, _g.Particles);
                _g.Telemetry.Gauge("emitters", _g._fire.Emitters.Count);
            }
        }

        FireManager _fire;
        SimRng _rng;
        KeyboardState _prev;

        protected override string Title => "BTTYEngine Fire Demo";

        public FireDemoGame(string[] args) : base(args) { }

        protected override void InitializeDemo()
        {
            // Stone floor, 2 x 2 chunks (32 x 32 voxels), two voxels thick.
            var stone = new Color(90, 90, 100);
            for (int x = 0; x < 32; x++)
                for (int z = 0; z < 32; z++)
                    for (int y = 0; y < 2; y++)
                        World.SetVoxel(x, y, z, true, 1, VoxelType.Ground, stone, stone * 0.7f);

            // The engine's lighting expects a +Y sun component for top faces to light (Y convention quirk); see Demos/README.md.
            World.SunDirection = Vector3.Normalize(new Vector3(-0.4f, 1f, -0.3f));
            _rng = SimRng.ForStream(Seed, "fire-demo");
            _fire = new FireManager(Seed, setAsInstance: false);
            // Voxel y=2 is the first free cell above the floor; screen space is voxel * 0.5.
            var campfire = _fire.AddEmitter(8, 12, 3, new Vector3(8f, 1.0f, 8f));
            campfire.ParticleScale = 0.30f;
            Clock.Add(new FireSystem(this));
            Camera.Target = new Vector3(8f, 3f, 8f);
            Telemetry.Event("start", $"seed {Seed}");
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState();
            if (k.IsKeyDown(Keys.Space) && !_prev.IsKeyDown(Keys.Space))
            {
                var pos = new Vector3(_rng.NextFloat(3f, 13f), 1.0f, _rng.NextFloat(3f, 13f));
                _fire.SpawnTemporaryImpactFire(pos, durationMs: 4000, fadeOutMs: 1500, width: 8, height: 12, depthLayers: 3);
                Telemetry.Count("impacts");
                Telemetry.Event("impact", $"{pos.X:0.0},{pos.Z:0.0}");
            }
            if (k.IsKeyDown(Keys.R) && !_prev.IsKeyDown(Keys.R)) { _fire.Reset(); Telemetry.Event("reset"); }
            _prev = k;
        }

        protected override void RegisterLights(VoxelWorld world) => _fire.RegisterPointLights(world);

        protected override ulong StateHash()
        {
            var h = SimHash.Create();
            foreach (var e in _fire.Emitters) h.Add(e.StateHash());
            return h.Value;
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "FIRE DEMO  seed " + Seed;
            yield return "SPACE impact fire   R reset   ARROWS orbit   W S zoom   ESC quit";
            yield return $"tick {Clock.Tick}  emitters {_fire.Emitters.Count}  pooled {_fire.PooledEmitters}";
        }
    }
}
