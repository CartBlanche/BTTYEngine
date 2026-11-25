using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace ChemistryDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new ChemistryDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// "Burn and Douse": a grass field with a stone firebreak (and a gap), a wooden fence, a straw hut and trees.
    /// Everything that burns, spreads, stops or goes out comes from the JSON definitions in Defs/, not from code.
    /// </summary>
    sealed class ChemistryDemoGame : DemoGame
    {
        sealed class FireVisualSystem : ISimSystem
        {
            readonly ChemistryDemoGame _g;
            public FireVisualSystem(ChemistryDemoGame g) { _g = g; }
            public string Name => "fire-visual";
            public int Divisor => 1;
            public void Step(in SimStep step) => _g._fire.Update(step.Dt * 1000.0, _g.Particles);
        }

        static readonly (string name, Vector3 dir)[] Winds =
        {
            ("none", Vector3.Zero), ("east", Vector3.UnitX), ("west", -Vector3.UnitX), ("south", Vector3.UnitZ), ("north", -Vector3.UnitZ),
        };

        DefinitionDb _db;
        ChemistrySim _sim;
        FireManager _fire;
        FireVisualAdapter _adapter;
        SimRng _sceneRng;
        KeyboardState _prevKeys;
        MouseState _prevMouse;
        int _wind;
        int _lights;
        string _defsDir;
        bool _autoDemo;
        int _autoFrame;
        int _resetAt = -1;
        int _scriptFrame;

        protected override string Title => "BTTYEngine Chemistry Demo: Burn and Douse";

        public ChemistryDemoGame(string[] args) : base(args) { }

        protected override VoxelWorld CreateWorld() => new VoxelWorld(2, 2, 2);

        protected override bool HandleArg(string arg, Func<string> next)
        {
            switch (arg)
            {
                case "--defs": _defsDir = next(); return true;
                case "--reset-at": _resetAt = int.Parse(next()); return true; // scripted: press R at this frame (for verification)
                case "--auto": _autoDemo = true; return true; // scripted: ignite at frame 5, hose from frame 90 to 130 (for screenshots and hash runs)
                default: return false;
            }
        }

        protected override void InitializeDemo()
        {
            _defsDir ??= Path.Combine(AppContext.BaseDirectory, "Defs");
            var files = Directory.GetFiles(_defsDir, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var loaded = DefinitionDb.LoadFromFiles(files);
            var diags = new List<Diagnostic>(loaded.Diagnostics);
            if (loaded.Value != null) diags.AddRange(ChemistryRules.Validate(loaded.Value));
            if (loaded.Value == null || diags.Any(d => d.Severity == Severity.Error))
                throw new InvalidDataException("Definitions are invalid:\n" + string.Join("\n", diags));
            foreach (var d in diags) Telemetry.Event("defs", d.ToString());
            _db = loaded.Value;

            World.MaxRebuildsPerBatch = 8;   // fire edits many voxels; the rebuild budget keeps frames steady
            World.RebuildIntervalMs = 0;

            _sceneRng = SimRng.ForStream(Seed, "scene");
            BuildScene();

            _fire = new FireManager(Seed, setAsInstance: false);
            _adapter = new FireVisualAdapter();
            _sim = new ChemistrySim(World, _db, Telemetry);
            _sim.BurningChanged += OnBurningChanged;
            Clock.Add(_sim);
            Clock.Add(new FireVisualSystem(this));

            // Interactive runs wait for Space so nothing is missed; scripted runs (--auto, --frames) start immediately.
            Paused = !_autoDemo && !IsScripted;
            Camera.Target = new Vector3(8f, 2f, 8f);
            Camera.Distance = 38f;
            Camera.Yaw = 0.8f; Camera.Pitch = 0.75f;
            Telemetry.Event("start", $"seed {Seed}, {_db.Materials.Count} materials, {_db.Rules.Count} rules");
        }

        // Burning cells glow orange; extinguished ones get their colour back. Visual only.
        readonly Dictionary<long, (Color top, Color side)> _original = new Dictionary<long, (Color, Color)>();
        static long CKey(int x, int y, int z) => (long)x | ((long)y << 21) | ((long)z << 42);

        void OnBurningChanged(int x, int y, int z, bool burning)
        {
            var v = World.GetVoxel(x, y, z);
            if (!v.Active) return;
            long key = CKey(x, y, z);
            if (burning)
            {
                var top = new Color(v.TR, v.TG, v.TB); var side = new Color(v.SR, v.SG, v.SB);
                _original[key] = (top, side);
                var glow = new Color(255, 110, 20);
                World.SetVoxel(x, y, z, true, v.Destructable, v.Type, Color.Lerp(top, glow, 0.65f), Color.Lerp(side, glow, 0.55f), v.Material);
                World.QueueRebuild(x, y, z);
            }
            else if (_original.Remove(key, out var o))
            {
                World.SetVoxel(x, y, z, true, v.Destructable, v.Type, o.top, o.side, v.Material);
                World.QueueRebuild(x, y, z);
            }
        }

        void Place(string material, int x, int y, int z, bool jitter = false)
        {
            _db.TryMaterial(material, out var m);
            int r = (int)(m.ColorRgb >> 16 & 0xFF), g = (int)(m.ColorRgb >> 8 & 0xFF), b = (int)(m.ColorRgb & 0xFF);
            if (jitter) { int j = _sceneRng.NextInt(-10, 11); r = Math.Clamp(r + j, 0, 255); g = Math.Clamp(g + j, 0, 255); b = Math.Clamp(b + j, 0, 255); }
            var top = new Color(r, g, b);
            World.SetVoxel(x, y, z, true, 1, VoxelType.Ground, top, top * 0.7f, m.Id);
        }

        void BuildScene()
        {
            const int N = 30;
            for (int x = 0; x < N + 2; x++)
                for (int z = 0; z < N + 2; z++)
                {
                    Place("dirt", x, 0, z); Place("dirt", x, 1, z);
                    bool pond = (x - 8) * (x - 8) + (z - 22) * (z - 22) <= 16;  // bare earth patch: a natural firebreak
                    if (x >= 1 && x <= N && z >= 1 && z <= N) Place(pond ? "dirt" : "grass", x, 2, z, jitter: true);
                }
            // Stone wall with a three voxel gap, splitting the field.
            for (int z = 1; z <= N; z++)
                if (z < 14 || z > 16) for (int y = 3; y <= 5; y++) Place("stone", 15, y, z);
            // Wooden fence.
            for (int x = 18; x <= 28; x++) for (int y = 3; y <= 5; y++) Place("wood", x, y, 22);
            // Straw hut.
            for (int x = 22; x <= 24; x++) for (int y = 3; y <= 5; y++) for (int z = 8; z <= 10; z++) Place("straw", x, y, z);
            // Two trees: wood trunk, grass leaves.
            foreach (var (tx, tz) in new[] { (6, 6), (10, 11) })
            {
                for (int y = 3; y <= 8; y++) Place("wood", tx, y, tz);
                for (int x = tx - 2; x <= tx + 2; x++) for (int y = 9; y <= 11; y++) for (int z = tz - 2; z <= tz + 2; z++)
                    if (Math.Abs(x - tx) + Math.Abs(z - tz) + (y - 9) <= 4) Place("grass", x, y, z, jitter: true);
            }
        }

        // Ray from the mouse into the voxel world; returns the first active voxel.
        bool Pick(MouseState m, out Point3 hit)
        {
            var vp = GraphicsDevice.Viewport;
            var near = vp.Unproject(new Vector3(m.X, m.Y, 0f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var far = vp.Unproject(new Vector3(m.X, m.Y, 1f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var dir = Vector3.Normalize(far - near);
            for (float t = 0f; t < 200f; t += 0.1f)
            {
                var p = (near + dir * t) / Voxel.SIZE;
                int x = (int)MathF.Floor(p.X), y = (int)MathF.Floor(p.Y), z = (int)MathF.Floor(p.Z);
                if (World.GetVoxel(x, y, z).Active) { hit = new Point3(x, y, z); return true; }
            }
            hit = default;
            return false;
        }

        readonly record struct Point3(int X, int Y, int Z);

        void Ignite(Point3 p)
        {
            if (_sim.Apply("fire", p.X, p.Y, p.Z)) Telemetry.Event("ignite", $"{p.X},{p.Y},{p.Z}");
        }

        void Douse(Point3 p, int radius)
        {
            for (int x = p.X - radius; x <= p.X + radius; x++)
                for (int y = p.Y - radius; y <= p.Y + radius; y++)
                    for (int z = p.Z - radius; z <= p.Z + radius; z++)
                    {
                        int dx = x - p.X, dy = y - p.Y, dz = z - p.Z;
                        if (dx * dx + dy * dy + dz * dz > radius * radius) continue;
                        bool wasBurning = _sim.IsBurning(x, y, z);
                        if (_sim.Apply("water", x, y, z) && wasBurning)
                        {
                            Telemetry.Event("steam", $"{x},{y},{z}");
                            Particles.Spawn(new Vector3(x + 0.5f, y + 1.2f, z + 0.5f) * Voxel.SIZE, new Vector3(0f, 0.03f, 0f), 0.35f, new Color(210, 215, 225), 900, false);
                        }
                    }
            Particles.Spawn(new Vector3(p.X + 0.5f, p.Y + 4f, p.Z + 0.5f) * Voxel.SIZE, new Vector3(0f, -0.1f, 0f), 0.15f, new Color(80, 140, 255), 500, true);
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState(); var m = Mouse.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prevKeys.IsKeyDown(key);

            if (_resetAt >= 0 && ++_scriptFrame == _resetAt) ResetScene();
            if (_autoDemo)
            {
                _autoFrame++;
                if (_autoFrame == 5) Ignite(new Point3(8, 2, 8));
                // A hose sweeps across the west side of the fire for 40 frames, then stops.
                if (_autoFrame >= 90 && _autoFrame < 130) Douse(new Point3(8 + (_autoFrame - 90) / 4, 2, 11), 3);
            }
            else if (GraphicsDevice.Viewport.Bounds.Contains(m.Position))
            {
                bool left = m.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;
                if ((left || m.RightButton == ButtonState.Pressed) && Pick(m, out var hit))
                {
                    if (left) Ignite(hit);
                    if (m.RightButton == ButtonState.Pressed) Douse(hit, 2);
                }
            }
            if (Pressed(Keys.V)) { _wind = (_wind + 1) % Winds.Length; ApplyWind(); }
            if (Pressed(Keys.P) || Pressed(Keys.Space)) Paused = !Paused;
            if (Pressed(Keys.R)) ResetScene();
            _prevKeys = k; _prevMouse = m;

            // Visuals follow the simulation; they never feed back into it.
            _adapter.Update(_sim, _fire);
            Telemetry.Gauge("emitters", _adapter.ActiveEmitters);
            Telemetry.Gauge("pending rebuilds", World.PendingRebuilds);
        }

        /// <summary>Rebuilds the scene from the seed, clears all fire and water state, and waits for Space again.</summary>
        void ResetScene()
        {
            // Remove everything first: burnt-away voxels (straw, wood) would otherwise stay missing.
            for (int x = 0; x < World.X_SIZE; x++)
                for (int y = 0; y < 16; y++)
                    for (int z = 0; z < 32; z++)
                        if (World.GetVoxel(x, y, z).Active) { World.SetVoxel(x, y, z, false, 0, VoxelType.Ground, Color.Black, Color.Black, 0); }
            _original.Clear();
            _sim.Reset();
            _adapter.Clear(_fire);
            _fire.Reset();
            _sceneRng = SimRng.ForStream(Seed, "scene");
            BuildScene();
            World.UpdateWorldMeshes();
            _wind = 0; ApplyWind();
            Paused = true;
            Telemetry.Event("reset", "scene rebuilt");
        }

        void ApplyWind()
        {
            _sim.WindDirection = Winds[_wind].dir;
            _sim.WindStrength = _wind == 0 ? 0f : 0.8f;
            Telemetry.Event("wind", Winds[_wind].name);
        }

        protected override void RegisterLights(VoxelWorld world) => _lights = _adapter.RegisterPointLights(world);

        protected override ulong StateHash()
        {
            var h = SimHash.Create();
            h.Add(_sim.StateHash());
            for (int x = 0; x < World.X_SIZE; x++) for (int y = 0; y < 12; y++) for (int z = 0; z < 32; z++)
            { var v = World.GetVoxel(x, y, z); h.Add(v.Active); h.Add(v.Material); }
            return h.Value;
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "BURN AND DOUSE  seed " + Seed + (Paused ? "  PAUSED: PRESS SPACE TO START" : "");
            yield return "LMB ignite  RMB douse  V wind  R reset  SPACE start/pause  TAB details  ARROWS orbit  W S zoom";
            yield return $"burning {_sim.BurningCount}  wet {_sim.WetCount}  wind {Winds[_wind].name}  lights {_lights}";
            yield return $"ignitions {_sim.TotalIgnitions}  burnouts {_sim.TotalBurnouts}  extinguished {_sim.TotalExtinguished}";
            yield return $"fire emitters {_adapter.ActiveEmitters}  mesh rebuilds pending {World.PendingRebuilds}  done {World.TotalRebuilds}  TAB details";
        }
    }
}
