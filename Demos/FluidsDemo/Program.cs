using System;
using System.Collections.Generic;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Fluids;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace FluidsDemo
{
    static class Program
    {
        static void Main(string[] args)
        {
            using var game = new FluidsDemoGame(args);
            game.Run();
        }
    }

    /// <summary>
    /// Cellular water on voxel terrain: a spring on a hill runs downhill into a lake. Pour water with the left mouse button,
    /// dig with the right one and watch the water follow. Volume is conserved and settled water costs nothing.
    /// </summary>
    sealed class FluidsDemoGame : DemoGame
    {
        FluidSim _fluid;
        FluidMesh _mesh;
        int _springX, _springY, _springZ;
        bool _springOn;
        bool _ready = true;
        bool _autoSpring;
        MouseState _prevMouse;
        KeyboardState _prevKeys;
        int _frame;
        float _pourBudget;
        int _resetAt = -1;

        protected override Color ClearColor => new Color(150, 195, 235);   // daylight sky

        protected override string Title => "BTTYEngine Fluids Demo: cellular water";

        public FluidsDemoGame(string[] args) : base(args) { }

        protected override VoxelWorld CreateWorld() => new VoxelWorld(2, 2, 1);   // 32 x 32 x 32: the world edge is a wall for water

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--auto") { _autoSpring = true; return true; } // scripted: spring on from the start
            if (arg == "--reset-at") { _resetAt = int.Parse(next()); return true; } // scripted: press Space-to-reset at this frame
            return false;
        }

        static int Height(int x, int z) => RiverTerrain.Height(x, z);

        void BuildTerrain()
        {
            for (int x = 0; x < 32; x++)
                for (int z = 0; z < 32; z++)
                {
                    int h = Height(x, z);
                    for (int y = 0; y < h; y++)
                    {
                        bool top = y == h - 1;
                        Color c = !top ? new Color(110, 78, 50) : h <= 4 ? new Color(205, 190, 130) : h <= 8 ? new Color(80, 150, 70) : new Color(125, 125, 135);
                        World.SetVoxel(x, y, z, true, 1, VoxelType.Ground, c, c * 0.7f);
                    }
                }
        }

        protected override void InitializeDemo()
        {
            // Daylight: brighter than the host default (which suits fire at night), so water and terrain are easy to read.
            World.AmbientColor = new Color(185, 185, 200);
            World.SunColor = new Color(215, 210, 195);
            BuildTerrain();
            _fluid = new FluidSim(World, Telemetry) { FilmEvaporation = 4 };
            _mesh = new FluidMesh { ShallowColor = new Color(70, 170, 255, 190), DeepColor = new Color(10, 90, 230, 230) };
            Clock.Add(_fluid);
            AddOutlet();
            _springX = RiverTerrain.Spring.x; _springZ = RiverTerrain.Spring.z; _springY = Height(6, 8) + 1;
            Camera.Target = new Vector3(8f, 2f, 8f);
            Camera.Distance = 34f; Camera.Yaw = 2.5f; Camera.Pitch = 0.75f; Camera.Target = new Vector3(8f, 2f, 8f);
            World.MaxRebuildsPerBatch = 8; World.RebuildIntervalMs = 0;
            _ready = !_autoSpring && !IsScripted;
            Paused = _ready;
            if (_autoSpring) SetSpring(true);
            Telemetry.Event("start", $"seed {Seed}");
        }

        // A river mouth at the low east edge, so the spring reaches a steady state instead of flooding the map.
        bool _outletOn = true;
        void AddOutlet()
        {
            _fluid.ClearDrains();
            if (_outletOn) _fluid.AddDrain(RiverTerrain.Outlet.x, Height(RiverTerrain.Outlet.x, RiverTerrain.Outlet.z), RiverTerrain.Outlet.z);
        }

        void SetSpring(bool on)
        {
            _springOn = on;
            _fluid.ClearSources();
            if (on) _fluid.AddSource(_springX, _springY, _springZ, 60);
            Telemetry.Event("spring", on ? "on" : "off");
        }

        bool Pick(MouseState m, out int hx, out int hy, out int hz)
        {
            var vp = GraphicsDevice.Viewport;
            var near = vp.Unproject(new Vector3(m.X, m.Y, 0f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var far = vp.Unproject(new Vector3(m.X, m.Y, 1f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var dir = Vector3.Normalize(far - near);
            for (float t = 0f; t < 250f; t += 0.1f)
            {
                var p = (near + dir * t) / Voxel.SIZE;
                int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
                if (World.GetVoxel(x, y, z).Active) { hx = x; hy = y; hz = z; return true; }
            }
            hx = hy = hz = 0;
            return false;
        }

        void ResetScene()
        {
            for (int x = 0; x < 32; x++) for (int y = 0; y < 16; y++) for (int z = 0; z < 32; z++)
                if (World.GetVoxel(x, y, z).Active) World.SetVoxel(x, y, z, false, 0, VoxelType.Ground, Color.Black, Color.Black);
            _fluid.Reset();
            _springOn = false; _outletOn = true; AddOutlet();
            BuildTerrain();
            World.UpdateWorldMeshes();
            _ready = true; Paused = true;
            Telemetry.Event("reset");
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState(); var m = Mouse.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prevKeys.IsKeyDown(key);
            _frame++;
            if (_frame == _resetAt) ResetScene();

            if (Pressed(Keys.Space)) { if (_ready) { _ready = false; Paused = false; Telemetry.Event("start"); } else ResetScene(); }
            if (Pressed(Keys.P) && !_ready) Paused = !Paused;
            if (Pressed(Keys.F)) SetSpring(!_springOn);
            if (Pressed(Keys.D)) { _outletOn = !_outletOn; AddOutlet(); Telemetry.Event("outlet", _outletOn ? "open" : "closed"); }

            if (!IsScripted && GraphicsDevice.Viewport.Bounds.Contains(m.Position) && Pick(m, out int hx, out int hy, out int hz))
            {
                float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
                if (m.LeftButton == ButtonState.Pressed)
                {
                    _pourBudget += 1500f * dt;                 // level units per second poured
                    int amount = (int)_pourBudget; _pourBudget -= amount;
                    if (amount > 0) _fluid.AddWater(hx, hy + 1, hz, amount);
                }
                if (m.RightButton == ButtonState.Pressed)
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                        if (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz) <= 1 && hy + dy >= 1) World.SetVoxelActive(hx + dx, hy + dy, hz + dz, false);
            }
            _prevKeys = k; _prevMouse = m;

            if (_frame % 2 == 0) _mesh.Update(_fluid);
            Telemetry.Gauge("water cells", _fluid.CellCount);
            Telemetry.Gauge("pending cells", _fluid.PendingCount);
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            if (_mesh.BatchCount == 0) return;
            var old = GraphicsDevice.BlendState;
            GraphicsDevice.BlendState = BlendState.NonPremultiplied;
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
            for (int i = 0; i < _mesh.BatchCount; i++)
            {
                var b = _mesh.Batches[i];
                if (b.VertexCount == 0) continue;
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, b.Vertices, 0, b.VertexCount, b.Indices, 0, b.QuadCount * 2);
            }
            GraphicsDevice.BlendState = old;
        }

        protected override ulong StateHash()
        {
            var h = SimHash.Create();
            h.Add(_fluid.StateHash());
            h.Add(_fluid.Volume);
            return h.Value;
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "SPACE = Start / Reset";
            yield return "LMB (hold) = Pour water";
            yield return "RMB (hold) = Dig";
            yield return "F = Spring on / off";
            yield return "D = Outlet open / shut";
            yield return "P = Pause";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            string state = _ready ? "READY: PRESS SPACE" : Paused ? "PAUSED" : "RUNNING";
            yield return $"FLUIDS  seed {Seed}  {state}";
            yield return $"spring {(_springOn ? "on" : "off")}  outlet {(_outletOn ? "open" : "shut")}  water {_fluid.Volume / (double)FluidSim.MaxLevel:0.0} cells  cells {_fluid.CellCount}  pending {_fluid.PendingCount}";
            yield return $"added {_fluid.TotalAdded / (double)FluidSim.MaxLevel:0.0}  lost {_fluid.LostVolume}  dried {_fluid.TotalEvaporated}  mesh quads {_mesh.QuadCount}  rebuilds pending {World.PendingRebuilds}";
        }
    }
}
