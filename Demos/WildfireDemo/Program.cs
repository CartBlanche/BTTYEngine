using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Chemistry;
using BTTYEngine.Defs;
using BTTYEngine.Diagnostics;
using BTTYEngine.Fluids;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace WildfireDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new WildfireDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// Fire, water and bodies in one world: a hill with a spring, a river down a carved channel into a lake, grass, groves of trees, a fence, a
    /// straw hut and wooden crates floating on the water. Fire spreads through everything that burns and stops at the river; water, rain, a dug
    /// channel or the lake puts it out and the fire boils a little of the water away as steam. This is the Chemistry demo and the Fluids demo
    /// joined by the fire and water bridge.
    /// </summary>
    sealed class WildfireDemoGame : DemoGame
    {
        sealed class FireVisualSystem : ISimSystem
        {
            readonly WildfireDemoGame _g;
            public FireVisualSystem(WildfireDemoGame g) { _g = g; }
            public string Name => "fire-visual";
            public int Divisor => 1;
            public void Step(in SimStep step) => _g._fire.Update(step.Dt * 1000.0, _g.Particles);
        }

        // A crate: a chemistry body (it burns and catches fire) that also floats, drifts with currents and rests on the terrain.
        sealed class Crate
        {
            public ChemistryBody Body;
            public Vector3 Vel;
            public float Submerged;
            public Vector3 Home;
        }

        static readonly (string name, Vector3 dir)[] Winds =
        {
            ("none", Vector3.Zero), ("east", Vector3.UnitX), ("west", -Vector3.UnitX), ("south", Vector3.UnitZ), ("north", -Vector3.UnitZ),
        };
        static readonly string[] ToolNames = { "water", "petrol" };
        static readonly (int x, int z)[] Groves =
        {
            (10, 46), (15, 51), (12, 56),          // a western grove
            (52, 10), (57, 16),                    // an eastern pair
            (30, 8),                               // a lone tree on the north side
            (56, 52),                              // and one by the hut
        };
        const float CrateRadius = 0.4f;
        const int Scale = 2;                       // the level is 64 x 64 voxels: the river map stretched twice
        static readonly RiverMap Map = new RiverMap(Scale) { TerraceStep = 2 };
        static readonly int Size = Map.Size;

        DefinitionDb _db;
        ChemistrySim _chem;
        FluidSim _fluid;
        FluidMesh _mesh;
        FireManager _fire;
        FireVisualAdapter _adapter;
        VoxelTint _tint;
        RainCloud _cloud;
        SimRng _sceneRng;
        readonly List<Crate> _crates = new List<Crate>();
        ChemistryBody _meteor; Vector3 _meteorVel; bool _meteorLanded;
        Vector3[] _crateSamples;

        KeyboardState _prevKeys; MouseState _prevMouse;
        bool _ready = true, _springOn = true, _outletOn = true;
        int _tool, _wind, _lights, _frame, _resetAt = -1, _steamCounter, _steamTotal;
        bool _auto;

        VertexPositionNormalColor[] _bodyVerts = new VertexPositionNormalColor[32 * 24];
        short[] _bodyIdx = new short[32 * 36];

        protected override string Title => "BTTYEngine Wildfire Demo: fire, water and bodies together";
        protected override Color ClearColor => new Color(105, 150, 205);
        protected override VoxelWorld CreateWorld() => new VoxelWorld(4, 2, 2);   // 64 x 32 x 64: twice the area in each direction

        public WildfireDemoGame(string[] args) : base(args) { }

        protected override bool HandleArg(string arg, Func<string> next)
        {
            switch (arg)
            {
                case "--auto": _auto = true; return true;                               // scripted: ignite at the lake shore, meteor at the grove, rain
                case "--reset-at": _resetAt = int.Parse(next()); return true;
                default: return false;
            }
        }

        // ---------------------------------------------------------------- scene

        protected override void InitializeDemo()
        {
            string defs = Path.Combine(AppContext.BaseDirectory, "Defs");
            var loaded = DefinitionDb.LoadFromFiles(Directory.GetFiles(defs, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray());
            var diags = new List<Diagnostic>(loaded.Diagnostics);
            if (loaded.Value != null) diags.AddRange(ChemistryRules.Validate(loaded.Value));
            if (loaded.Value == null || diags.Any(d => d.Severity == Severity.Error))
                throw new InvalidDataException("Definitions are invalid:\n" + string.Join("\n", diags));
            _db = loaded.Value;

            World.AmbientColor = new Color(150, 150, 172);
            World.SunColor = new Color(200, 185, 165);
            // A nearly overhead sun: gentle slopes then show as soft terraces instead of a bright line at every one-voxel step.
            World.SunDirection = Vector3.Normalize(new Vector3(-0.12f, 1f, -0.08f));
            World.MaxRebuildsPerBatch = 8; World.RebuildIntervalMs = 0;

            _sceneRng = SimRng.ForStream(Seed, "scene");
            BuildScene();

            _fluid = new FluidSim(World, Telemetry);
            if (_db.TryFluid("water", out var water)) _fluid.ApplyProfile(water);
            _mesh = new FluidMesh { ShallowColor = new Color(70, 170, 255, 190), DeepColor = new Color(10, 90, 230, 230) };
            _chem = new ChemistrySim(World, _db, Telemetry) { Fluid = _fluid };
            _fire = new FireManager(Seed, setAsInstance: false);
            _adapter = new FireVisualAdapter();
            _tint = new VoxelTint();
            _cloud = new RainCloud(Seed);
            _crateSamples = FluidCoupler.BoxSamples(new Vector3(CrateRadius), 5);

            _chem.BurningChanged += (x, y, z, on) => _tint.Burning(World, x, y, z, on);
            _chem.CoatingChanged += (x, y, z, wet, soaked) => _tint.Coating(World, x, y, z, wet, soaked);
            _chem.Steam += OnSteam;
            _chem.BodyBurningChanged += (b, on) => Telemetry.Event(on ? "body ignites" : "body out", b == _meteor ? "meteor" : "crate");
            _chem.BodyBurntOut += b => Telemetry.Event("body burnt", b == _meteor ? "meteor" : "crate");

            Clock.Add(_fluid);          // water first, then fire reads it
            Clock.Add(_chem);
            Clock.Add(new FireVisualSystem(this));

            ResetWorldState();
            Camera.Target = new Vector3(16f, 3f, 16f);
            Camera.Distance = 56f; Camera.Yaw = 2.5f; Camera.Pitch = 0.75f;
            _ready = !_auto && !IsScripted;
            Paused = _ready;
            Telemetry.Event("start", $"seed {Seed}");
        }

        void Place(string material, int x, int y, int z, bool jitter = false)
        {
            _db.TryMaterial(material, out var m);
            int r = (int)(m.ColorRgb >> 16 & 0xFF), g = (int)(m.ColorRgb >> 8 & 0xFF), b = (int)(m.ColorRgb & 0xFF);
            if (jitter) { int j = _sceneRng.NextInt(-10, 11); r = Math.Clamp(r + j, 0, 255); g = Math.Clamp(g + j, 0, 255); b = Math.Clamp(b + j, 0, 255); }
            var top = new Color(r, g, b);
            World.SetVoxel(x, y, z, true, 1, VoxelType.Ground, top, top * 0.7f, m.Id);
        }

        static int H(int x, int z) => Map.Height(x, z);

        void BuildScene()
        {
            for (int x = 0; x < Size; x++)
                for (int z = 0; z < Size; z++)
                {
                    int h = H(x, z);
                    for (int y = 0; y < h; y++)
                    {
                        bool top = y == h - 1;
                        string mat = !top ? "dirt" : h <= 4 ? "dirt" : h >= 13 ? "stone" : "grass";
                        Place(mat, x, y, z, jitter: top);
                    }
                }
            foreach (var (tx, tz) in Groves)
            {
                int b = H(tx, tz);
                for (int y = b; y < b + 5; y++) Place("wood", tx, y, tz);
                for (int x = tx - 2; x <= tx + 2; x++) for (int y = b + 5; y <= b + 7; y++) for (int z = tz - 2; z <= tz + 2; z++)
                    if (Math.Abs(x - tx) + Math.Abs(z - tz) + (y - b - 5) <= 3 && x >= 0 && z >= 0 && x < Size && z < Size) Place("grass", x, y, z, jitter: true);
            }
            for (int x = 24; x <= 40; x++) { int b = H(x, 54); for (int y = b; y < b + 3; y++) Place("wood", x, y, 54); }            // a fence
            foreach (var (hx, hz) in new[] { (50, 50) })                                                                                // a straw hut
            {
                int hb = 0; for (int x = hx; x <= hx + 2; x++) for (int z = hz; z <= hz + 2; z++) hb = Math.Max(hb, H(x, z));
                for (int x = hx; x <= hx + 2; x++) for (int z = hz; z <= hz + 2; z++) for (int y = H(x, z); y < hb + 3; y++) Place("straw", x, y, z);
            }
        }

        // Everything that is not the voxel terrain: water, sources, crates, fire state. Used at start and on reset.
        void ResetWorldState()
        {
            _fluid.Reset(); _chem.Reset(); _fire.Reset(); _adapter.Clear(_fire); _tint.Clear(); _cloud.Clear();
            Map.FillLake((x, y, z) => _fluid.AddWater(x, y, z, FluidSim.MaxLevel));
            _springOn = true; _outletOn = true; ApplyFluidSettings();

            foreach (var b in new List<ChemistryBody>(_chem.Bodies)) _chem.RemoveBody(b);
            _crates.Clear(); _meteor = null; _meteorLanded = false;
            _db.TryMaterial("wood", out var wood);
            foreach (var (vx, vz) in new[] { (42, 34), (46, 42), (30, 50), (50, 28) })
            {
                var pos = new Vector3(vx * Voxel.SIZE, (RiverMap.LakeLevel + 1) * Voxel.SIZE, vz * Voxel.SIZE);
                if (H(vx, vz) > RiverMap.LakeLevel) pos.Y = H(vx, vz) * Voxel.SIZE + CrateRadius;
                var body = new ChemistryBody(pos, CrateRadius, wood.Id);
                _chem.AddBody(body);
                _crates.Add(new Crate { Body = body, Home = pos });
            }
            _wind = 0; ApplyWind(); _chem.SpreadRate = 1f; _steamTotal = 0; _steamCounter = 0;
        }

        void ApplyFluidSettings()
        {
            _fluid.ClearSources(); _fluid.ClearDrains();
            if (_springOn) _fluid.AddSource(Map.Spring.x, H(Map.Spring.x, Map.Spring.z) + 1, Map.Spring.z, 90);
            if (_outletOn) _fluid.AddDrain(Map.Outlet.x, H(Map.Outlet.x, Map.Outlet.z), Map.Outlet.z);
        }

        void ApplyWind()
        {
            _chem.WindDirection = Winds[_wind].dir;
            _chem.WindStrength = _wind == 0 ? 0f : 0.8f;
        }

        void ResetScene()
        {
            for (int x = 0; x < Size; x++) for (int y = 0; y < 32; y++) for (int z = 0; z < Size; z++)
                if (World.GetVoxel(x, y, z).Active) World.SetVoxel(x, y, z, false, 0, VoxelType.Ground, Color.Black, Color.Black, 0);
            _sceneRng = SimRng.ForStream(Seed, "scene");
            BuildScene();
            World.UpdateWorldMeshes();
            ResetWorldState();
            _ready = true; Paused = true;
            Telemetry.Event("reset");
        }

        // ---------------------------------------------------------------- interaction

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
            hx = hy = hz = 0; return false;
        }

        void Ignite(int x, int y, int z) { if (_chem.Apply("fire", x, y, z)) Telemetry.Event("ignite", $"{x},{y},{z}"); }

        void OnSteam(int x, int y, int z)
        {
            _steamTotal++;
            if (++_steamCounter % 3 != 0) return;     // the particle pool is small; one puff in three is plenty
            Particles.Spawn(new Vector3((x + 0.5f) * Voxel.SIZE, (y + 1.2f) * Voxel.SIZE, (z + 0.5f) * Voxel.SIZE), new Vector3(0f, 0.035f, 0f), 0.4f, new Color(215, 220, 230), 1100, false);
        }

        void LaunchMeteor(Vector2 targetXZ)
        {
            if (_meteor != null) _chem.RemoveBody(_meteor);
            _db.TryMaterial("wood", out var wood);
            var target = new Vector3(targetXZ.X, 3f, targetXZ.Y);
            var start = target + new Vector3(-7f, 11f, -5f);
            _meteor = new ChemistryBody(start, 0.55f, wood.Id);
            _meteorVel = Vector3.Normalize(target - start) * 14f;
            _meteorLanded = false;
            _chem.AddBody(_meteor);
            _chem.ApplyToBody("fire", _meteor);
            Telemetry.Event("meteor", $"{targetXZ.X:0.0},{targetXZ.Y:0.0}");
        }

        void UpdateMeteor(float dt)
        {
            if (_meteor == null || _meteor.Burnt || _meteorLanded) return;
            _meteor.Position += _meteorVel * dt;
            int vx = (int)MathF.Floor(_meteor.Position.X / Voxel.SIZE), vy = (int)MathF.Floor((_meteor.Position.Y - _meteor.Radius * 0.5f) / Voxel.SIZE), vz = (int)MathF.Floor(_meteor.Position.Z / Voxel.SIZE);
            if (_meteor.Position.Y < 0.4f || World.GetVoxel(vx, vy, vz).Active) { _meteorLanded = true; Telemetry.Event("meteor lands", $"{vx},{vy},{vz}"); }
        }

        // One raindrop has landed on a voxel.
        void Land(int x, int y, int z)
        {
            Telemetry.Count("rain.drops");
            if (_tool == 0)
            {
                _chem.Apply("water", x, y, z);                       // wets it, puts out any fire on it
                _fluid.AddWater(x, y + 1, z, 30);                    // and the rain becomes water on the ground, so streams and the lake can rise
            }
            else _chem.Apply("petrol", x, y, z);
        }

        bool DropHitsBody(Vector3 p)
        {
            if (_tool != 0) return false;
            foreach (var b in _chem.Bodies)
                if (!b.Burnt && Vector3.DistanceSquared(b.Position, p) < b.Radius * b.Radius) { _chem.ApplyToBody("water", b); return true; }
            return false;
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState(); var m = Mouse.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prevKeys.IsKeyDown(key);
            float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
            _frame++;
            if (_frame == _resetAt) ResetScene();

            if (Pressed(Keys.Space)) { if (_ready) { _ready = false; Paused = false; Telemetry.Event("start"); } else ResetScene(); }
            if (Pressed(Keys.P) && !_ready) Paused = !Paused;
            if (Pressed(Keys.D1)) _tool = 0;
            if (Pressed(Keys.D2)) _tool = 1;
            if (Pressed(Keys.F)) { _springOn = !_springOn; ApplyFluidSettings(); Telemetry.Event("spring", _springOn ? "on" : "off"); }
            if (Pressed(Keys.O)) { _outletOn = !_outletOn; ApplyFluidSettings(); Telemetry.Event("outlet", _outletOn ? "open" : "shut"); }
            if (Pressed(Keys.V)) { _wind = (_wind + 1) % Winds.Length; ApplyWind(); Telemetry.Event("wind", Winds[_wind].name); }
            if (Pressed(Keys.OemMinus)) _chem.SpreadRate = Math.Max(0.1f, _chem.SpreadRate / 1.25f);
            if (Pressed(Keys.OemPlus)) _chem.SpreadRate = Math.Min(8f, _chem.SpreadRate * 1.25f);

            bool raining = false;
            if (_auto)
            {
                // Scripted: fire on the lake shore, a meteor into the western grove, then rain over the shore fire.
                if (_frame == 5) { int x = 52, z = 18; Ignite(x, H(x, z) - 1, z); }
                if (_frame == 120) LaunchMeteor(new Vector2(5.2f, 23.6f));
                if (_frame >= 300 && _frame < 420) { _cloud.Target = new Vector2(27f, 16.4f); raining = true; }
            }
            else if (GraphicsDevice.Viewport.Bounds.Contains(m.Position) && Pick(m, out int hx, out int hy, out int hz))
            {
                _cloud.Target = new Vector2((hx + 0.5f) * Voxel.SIZE, (hz + 0.5f) * Voxel.SIZE);
                if (m.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released) Ignite(hx, hy, hz);
                raining = m.RightButton == ButtonState.Pressed;
                if (Pressed(Keys.M)) LaunchMeteor(_cloud.Target);
                if (k.IsKeyDown(Keys.G))
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                        if (Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz) <= 1 && hy + dy >= 1) World.SetVoxelActive(hx + dx, hy + dy, hz + dz, false);
            }
            _prevKeys = k; _prevMouse = m;

            _cloud.PuffColor = _tool == 0 ? new Color(235, 238, 245) : new Color(150, 110, 190);
            _cloud.DropColor = _tool == 0 ? new Color(90, 150, 255) : new Color(170, 90, 230);
            if (!Paused)
            {
                _cloud.Update(dt, raining, World, DropHitsBody, Land);
                UpdateMeteor(dt);
                UpdateCrates(dt);
            }
            if (_frame % 2 == 0) _mesh.Update(_fluid);
            _adapter.Update(_chem, _fire);
            Telemetry.Gauge("emitters", _adapter.ActiveEmitters);
            Telemetry.Gauge("water cells", _fluid.CellCount);
        }

        // ---------------------------------------------------------------- crates: gravity, buoyancy, currents and voxel collision

        void UpdateCrates(float dt)
        {
            foreach (var c in _crates)
            {
                var b = c.Body;
                if (b.Burnt) continue;
                float volume = 8f * CrateRadius * CrateRadius * CrateRadius, mass = 600f * volume;
                var f = FluidCoupler.Evaluate(_fluid, b.Position, c.Vel, Vector3.Zero, _crateSamples, volume, mass);
                c.Submerged = f.Submerged;
                c.Vel += (new Vector3(0f, -FluidCoupler.Gravity, 0f) + (f.Buoyancy + f.Drag) / mass) * dt;
                var pos = b.Position + c.Vel * dt;
                bool ground = false;
                // Push out of solid voxels along each axis from the six extreme points.
                for (int pass = 0; pass < 2; pass++)
                    for (int axis = 0; axis < 6; axis++)
                    {
                        int sign = (axis & 1) == 0 ? 1 : -1, a = axis >> 1;
                        float[] cc = { pos.X, pos.Y, pos.Z }; cc[a] += sign * CrateRadius;
                        int vx = (int)MathF.Round(cc[0] / Voxel.SIZE), vy = (int)MathF.Round(cc[1] / Voxel.SIZE), vz = (int)MathF.Round(cc[2] / Voxel.SIZE);
                        if (vx < 0 || vy < 0 || vz < 0 || vx >= World.X_SIZE || vy >= World.Y_SIZE || vz >= World.Z_SIZE || !World.GetVoxel(vx, vy, vz).Active) continue;
                        int[] v = { vx, vy, vz };
                        float face = v[a] * Voxel.SIZE - sign * Voxel.HALF_SIZE, pen = (cc[a] - face) * sign;
                        if (pen <= 0f) continue;
                        float[] pp = { pos.X, pos.Y, pos.Z }, vv = { c.Vel.X, c.Vel.Y, c.Vel.Z };
                        pp[a] -= sign * pen; if (vv[a] * sign > 0f) vv[a] = 0f;
                        if (a == 1 && sign < 0) ground = true;
                        pos = new Vector3(pp[0], pp[1], pp[2]); c.Vel = new Vector3(vv[0], vv[1], vv[2]);
                    }
                if (ground) { float kf = MathF.Exp(-2.5f * dt); c.Vel = new Vector3(c.Vel.X * kf, c.Vel.Y, c.Vel.Z * kf); }
                b.Position = pos;
            }
        }

        // ---------------------------------------------------------------- drawing

        protected override void RegisterLights(VoxelWorld world) => _lights = _adapter.RegisterPointLights(world);

        static Color BodyColor(ChemistryBody b, Color baseColor)
        {
            if (b.IsBurning) return Color.Lerp(baseColor, new Color(255, 120, 20), 0.75f);
            if (b.Wet > 0) return Color.Lerp(baseColor, new Color(30, 60, 100), 0.4f * b.Wet / 255f);
            return baseColor;
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            int n = 0;
            foreach (var c in _crates) if (!c.Body.Burnt && n < 30) ParticleCube.Create(ref _bodyVerts, ref _bodyIdx, c.Body.Position, n++, CrateRadius, BodyColor(c.Body, new Color(150, 98, 48)));
            if (_meteor != null && !_meteor.Burnt && n < 31) ParticleCube.Create(ref _bodyVerts, ref _bodyIdx, _meteor.Position, n++, _meteor.Radius * 0.9f, BodyColor(_meteor, new Color(90, 80, 75)));
            if (n > 0)
            {
                VoxelFx.SetTint(Vector3.One);
                VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _bodyVerts, 0, n * 24, _bodyIdx, 0, n * 12);
            }
            if (_mesh.BatchCount > 0)
            {
                var old = GraphicsDevice.BlendState;
                GraphicsDevice.BlendState = BlendState.NonPremultiplied;
                VoxelFx.SetTint(Vector3.One);
                VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
                for (int i = 0; i < _mesh.BatchCount; i++)
                {
                    var bt = _mesh.Batches[i];
                    if (bt.VertexCount > 0) GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, bt.Vertices, 0, bt.VertexCount, bt.Indices, 0, bt.QuadCount * 2);
                }
                GraphicsDevice.BlendState = old;
            }
            _cloud.Draw(GraphicsDevice, VoxelFx, Camera, Clock.Tick);
        }

        protected override ulong StateHash()
        {
            var h = SimHash.Create();
            h.Add(_chem.StateHash()); h.Add(_fluid.StateHash()); h.Add(_fluid.Volume);
            for (int x = 0; x < Size; x++) for (int y = 0; y < 20; y++) for (int z = 0; z < Size; z++) { var v = World.GetVoxel(x, y, z); h.Add(v.Active); h.Add(v.Material); }
            foreach (var c in _crates) { h.Add(c.Body.Position.X); h.Add(c.Body.Position.Y); h.Add(c.Body.Position.Z); h.Add(c.Body.IsBurning); h.Add(c.Body.Burnt); }
            return h.Value;
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "SPACE = Start / Reset";
            yield return "LMB = Ignite";
            yield return "RMB (hold) = Rain";
            yield return "1 = Water";
            yield return "2 = Petrol";
            yield return "M = Meteor";
            yield return "G (hold) = Dig";
            yield return "F = Spring on / off";
            yield return "O = Outlet open / shut";
            yield return "V = Wind";
            yield return "- / + = Spread rate";
            yield return "P = Pause";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            string state = _ready ? "READY: PRESS SPACE" : Paused ? "PAUSED" : "RUNNING";
            yield return $"WILDFIRE  seed {Seed}  {state}";
            yield return $"tool {ToolNames[_tool]}  spread x{_chem.SpreadRate:0.00}  wind {Winds[_wind].name}  spring {(_springOn ? "on" : "off")}  outlet {(_outletOn ? "open" : "shut")}";
            yield return $"burning {_chem.BurningCount}  wet {_chem.WetCount}  out {_chem.TotalExtinguished}  burnt {_chem.TotalBurnouts}  steam {_steamTotal}";
            yield return $"water {_fluid.Volume / (double)FluidSim.MaxLevel:0.0} cells  crates {_crates.Count(c => !c.Body.Burnt)}/{_crates.Count}  lights {_lights}  emitters {_adapter.ActiveEmitters}";
        }
    }
}
