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
        bool _ready = true;   // waiting for Space; the simulation has not started
        bool _autoPetrol, _autoMeteor;

        // Entities that take part in chemistry without being voxels: wooden crates and a burning meteor.
        readonly List<ChemistryBody> _crates = new List<ChemistryBody>();
        ChemistryBody _meteor;
        Vector3 _meteorVel;
        bool _meteorLanded;
        static readonly (int x, int z)[] CrateSpots = { (12, 15), (13, 7), (20, 12) };

        // Rain cloud: follows the mouse and drops water or petrol onto the first voxel below each drop.
        const int MaxDrops = 400, PuffCount = 14;
        const float CloudHeight = 8f;      // world units
        const float CloudRadiusVoxels = 4f;
        const float DropGravity = 30f;
        const float DropsPerSecond = 140f;
        readonly Vector3[] _drops = new Vector3[MaxDrops];
        readonly float[] _dropSpeed = new float[MaxDrops];
        int _dropCount;
        float _dropBudget;
        Vector2 _cloudXZ = new Vector2(8f, 8f);         // world units
        Vector3[] _puffs;                                // offsets in world units
        SimRng _rainRng;
        int _tool;                                       // 0 water, 1 petrol
        static readonly string[] ToolNames = { "water", "petrol" };
        VertexPositionNormalColor[] _cloudVerts = new VertexPositionNormalColor[(PuffCount + MaxDrops + 16) * 24];
        short[] _cloudIdx = new short[(PuffCount + MaxDrops + 16) * 36];
        int _cloudCubes;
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
                case "--auto-meteor": _autoDemo = true; _autoMeteor = true; return true; // scripted: a meteor strikes the field at frame 5
                case "--auto-petrol": _autoDemo = true; _autoPetrol = true; return true; // scripted: petrol rain on a strip, then ignite one end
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
            _rainRng = SimRng.ForStream(Seed, "rain");
            var cloudRng = SimRng.ForStream(Seed, "cloud");
            _puffs = new Vector3[PuffCount];
            for (int i = 0; i < PuffCount; i++)
            {
                float a = cloudRng.NextFloat(0f, MathHelper.TwoPi), r = cloudRng.NextFloat(0f, CloudRadiusVoxels * Voxel.SIZE * 0.8f);
                _puffs[i] = new Vector3(MathF.Cos(a) * r, cloudRng.NextFloat(-0.15f, 0.25f), MathF.Sin(a) * r);
            }
            BuildScene();

            _fire = new FireManager(Seed, setAsInstance: false);
            _adapter = new FireVisualAdapter();
            _sim = new ChemistrySim(World, _db, Telemetry);
            _sim.BurningChanged += OnBurningChanged;
            _sim.CoatingChanged += OnCoatingChanged;
            _sim.BodyBurningChanged += (b, on) => Telemetry.Event(on ? "body ignites" : "body out", b == _meteor ? "meteor" : "crate");
            _sim.BodyBurntOut += b => Telemetry.Event("body burnt", b == _meteor ? "meteor" : "crate");
            SpawnBodies();
            Clock.Add(_sim);
            Clock.Add(new FireVisualSystem(this));

            // Interactive runs wait for Space so nothing is missed; scripted runs (--auto, --frames) start immediately.
            _ready = !_autoDemo && !IsScripted;
            Paused = _ready;
            Camera.Target = new Vector3(8f, 2f, 8f);
            Camera.Distance = 38f;
            Camera.Yaw = 0.8f; Camera.Pitch = 0.75f;
            Telemetry.Event("start", $"seed {Seed}, {_db.Materials.Count} materials, {_db.Rules.Count} rules");
        }

        // Visual layer over the simulation: each voxel the chemistry touches keeps its original colours, and the displayed colour is
        // composed from them: wet tints blue, petrol tints purple, burning glows orange. Events drive it; nothing flows back.
        struct Look { public Color Top, Side; public byte Material; public bool Wet, Soaked, Burning; }
        readonly Dictionary<long, Look> _looks = new Dictionary<long, Look>();
        static long CKey(int x, int y, int z) => (long)x | ((long)y << 21) | ((long)z << 42);

        void OnBurningChanged(int x, int y, int z, bool burning) => UpdateLook(x, y, z, (ref Look l) => l.Burning = burning);
        void OnCoatingChanged(int x, int y, int z, bool wet, bool soaked) => UpdateLook(x, y, z, (ref Look l) => { l.Wet = wet; l.Soaked = soaked; });

        void UpdateLook(int x, int y, int z, ModifyLook change)
        {
            var v = World.GetVoxel(x, y, z);
            if (!v.Active) return;
            long key = CKey(x, y, z);
            if (!_looks.TryGetValue(key, out var look) || look.Material != v.Material)
                look = new Look { Top = new Color(v.TR, v.TG, v.TB), Side = new Color(v.SR, v.SG, v.SB), Material = v.Material };
            change(ref look);

            if (!look.Wet && !look.Soaked && !look.Burning) _looks.Remove(key); else _looks[key] = look;
            Color top = look.Top, side = look.Side;
            if (look.Wet) { top = Color.Lerp(top, new Color(25, 55, 110), 0.45f); side = Color.Lerp(side, new Color(25, 55, 110), 0.45f); }
            if (look.Soaked) { top = Color.Lerp(top, new Color(70, 45, 95), 0.5f); side = Color.Lerp(side, new Color(70, 45, 95), 0.5f); }
            if (look.Burning) { top = Color.Lerp(top, new Color(255, 110, 20), 0.65f); side = Color.Lerp(side, new Color(255, 110, 20), 0.55f); }
            World.SetVoxel(x, y, z, true, v.Destructable, v.Type, top, side, v.Material);
            World.QueueRebuild(x, y, z);
        }

        delegate void ModifyLook(ref Look look);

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

        // One drop has landed on a voxel: apply the selected element to that single cell.
        void Land(Vector3 pos, int x, int y, int z)
        {
            Telemetry.Count("rain.drops");
            if (_tool == 0)
            {
                bool wasBurning = _sim.IsBurning(x, y, z);
                if (_sim.Apply("water", x, y, z) && wasBurning)
                {
                    Telemetry.Event("steam", $"{x},{y},{z}");
                    Particles.Spawn(new Vector3(x + 0.5f, y + 1.2f, z + 0.5f) * Voxel.SIZE, new Vector3(0f, 0.03f, 0f), 0.35f, new Color(210, 215, 225), 900, false);
                }
            }
            else _sim.Apply("petrol", x, y, z);   // the tint comes from CoatingChanged
        }

        void UpdateRain(float dt, bool raining)
        {
            // Cloud drifts toward the target point under the mouse.
            // (target is set by the caller into _cloudTarget)
            _cloudXZ += (_cloudTarget - _cloudXZ) * (1f - MathF.Exp(-10f * dt));

            if (raining)
            {
                _dropBudget += DropsPerSecond * dt;
                while (_dropBudget >= 1f && _dropCount < MaxDrops)
                {
                    _dropBudget -= 1f;
                    float a = _rainRng.NextFloat(0f, MathHelper.TwoPi), r = CloudRadiusVoxels * Voxel.SIZE * MathF.Sqrt(_rainRng.NextFloat());
                    _drops[_dropCount] = new Vector3(_cloudXZ.X + MathF.Cos(a) * r, CloudHeight - 0.2f, _cloudXZ.Y + MathF.Sin(a) * r);
                    _dropSpeed[_dropCount] = 0f;
                    _dropCount++;
                }
            }
            else _dropBudget = 0f;

            for (int i = 0; i < _dropCount; i++)
            {
                _dropSpeed[i] += DropGravity * dt;
                var p = _drops[i];
                float newY = p.Y - _dropSpeed[i] * dt;
                int vx = (int)MathF.Floor(p.X / Voxel.SIZE), vz = (int)MathF.Floor(p.Z / Voxel.SIZE);
                // Walk the drop's vertical path voxel by voxel so a fast drop cannot tunnel through a thin layer.
                bool hitBody = false;
                if (_tool == 0)
                    foreach (var body in _sim.Bodies)
                        if (!body.Burnt && Vector3.DistanceSquared(body.Position, new Vector3(p.X, newY, p.Z)) < body.Radius * body.Radius)
                        { _sim.ApplyToBody("water", body); hitBody = true; break; }
                if (hitBody) { _drops[i] = _drops[--_dropCount]; _dropSpeed[i] = _dropSpeed[_dropCount]; i--; continue; }
                int yFrom = (int)MathF.Floor(p.Y / Voxel.SIZE), yTo = (int)MathF.Floor(newY / Voxel.SIZE);
                bool landed = false;
                for (int vy = yFrom; vy >= yTo && vy >= 0; vy--)
                    if (World.GetVoxel(vx, vy, vz).Active) { Land(p, vx, vy, vz); landed = true; break; }
                if (landed || newY < 0f) { _drops[i] = _drops[--_dropCount]; _dropSpeed[i] = _dropSpeed[_dropCount]; i--; continue; }
                _drops[i] = new Vector3(p.X, newY, p.Z);
            }
        }

        Vector2 _cloudTarget = new Vector2(8f, 8f);

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState(); var m = Mouse.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prevKeys.IsKeyDown(key);

            if (_resetAt >= 0 && ++_scriptFrame == _resetAt) ResetScene();
            bool raining = false;
            if (_autoDemo && _autoMeteor)
            {
                _autoFrame++;
                if (_autoFrame == 5) LaunchMeteor(new Vector2(8.5f, 6f));
            }
            else            if (_autoDemo && _autoPetrol)
            {
                _autoFrame++;
                _tool = 1;
                if (_autoFrame >= 10 && _autoFrame < 70) { _cloudTarget = new Vector2(3f + (_autoFrame - 10) * 0.05f, 7f); raining = true; }
                if (_autoFrame == 5) Ignite(new Point3(8, 2, 8));    // a plain grass fire in the middle for comparison
                if (_autoFrame == 80) Ignite(new Point3(6, 2, 14));  // west end of the soaked strip
            }
            else if (_autoDemo)
            {
                _autoFrame++;
                if (_autoFrame == 5) Ignite(new Point3(8, 2, 8));
                // The cloud sweeps across the west side of the fire for 40 frames, raining water.
                if (_autoFrame >= 60) _cloudTarget = new Vector2(4f + Math.Min(_autoFrame - 60, 60) * 0.06f, 5.5f);
                raining = _autoFrame >= 90 && _autoFrame < 130;
            }
            else if (GraphicsDevice.Viewport.Bounds.Contains(m.Position))
            {
                bool over = Pick(m, out var hit);
                if (over) _cloudTarget = new Vector2((hit.X + 0.5f) * Voxel.SIZE, (hit.Z + 0.5f) * Voxel.SIZE);
                if (over && m.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released) Ignite(hit);
                raining = m.RightButton == ButtonState.Pressed;
            }
            if (Pressed(Keys.M)) LaunchMeteor(_cloudTarget);
            if (!Paused) UpdateMeteor((float)gameTime.ElapsedGameTime.TotalSeconds);
            if (Pressed(Keys.D1)) { _tool = 0; Telemetry.Event("tool", ToolNames[0]); }
            if (Pressed(Keys.D2)) { _tool = 1; Telemetry.Event("tool", ToolNames[1]); }
            if (Pressed(Keys.OemMinus)) { _sim.SpreadRate = Math.Max(0.1f, _sim.SpreadRate / 1.25f); Telemetry.Event("spread", _sim.SpreadRate.ToString("0.00")); }
            if (Pressed(Keys.OemPlus)) { _sim.SpreadRate = Math.Min(8f, _sim.SpreadRate * 1.25f); Telemetry.Event("spread", _sim.SpreadRate.ToString("0.00")); }
            if (!Paused) UpdateRain((float)gameTime.ElapsedGameTime.TotalSeconds, raining);
            if (Pressed(Keys.V)) { _wind = (_wind + 1) % Winds.Length; ApplyWind(); }
            // Space: Ready -> Running, then Running -> back to the initial state, ready again. P pauses a running sim.
            if (Pressed(Keys.Space)) { if (_ready) { _ready = false; Paused = false; Telemetry.Event("start"); } else ResetScene(); }
            if (Pressed(Keys.P) && !_ready) Paused = !Paused;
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
            _looks.Clear(); _dropCount = 0; _sim.SpreadRate = 1f;
            _sim.Reset();
            SpawnBodies();
            _adapter.Clear(_fire);
            _fire.Reset();
            _sceneRng = SimRng.ForStream(Seed, "scene");
            BuildScene();
            World.UpdateWorldMeshes();
            _wind = 0; ApplyWind();
            _ready = true; Paused = true;
            Telemetry.Event("reset", "scene rebuilt");
        }

        void SpawnBodies()
        {
            foreach (var b in new List<ChemistryBody>(_sim.Bodies)) _sim.RemoveBody(b);
            _crates.Clear(); _meteor = null; _meteorLanded = false;
            _db.TryMaterial("wood", out var wood);
            foreach (var (x, z) in CrateSpots)
            {
                var c = new ChemistryBody(new Vector3((x + 0.5f) * Voxel.SIZE, 3f * Voxel.SIZE + 0.2f, (z + 0.5f) * Voxel.SIZE), 0.4f, wood.Id);
                _crates.Add(c); _sim.AddBody(c);
            }
        }

        void LaunchMeteor(Vector2 targetXZ)
        {
            if (_meteor != null) _sim.RemoveBody(_meteor);
            _db.TryMaterial("wood", out var wood);
            var target = new Vector3(targetXZ.X, 1.5f, targetXZ.Y);
            var start = target + new Vector3(-7f, 11f, -5f);
            _meteor = new ChemistryBody(start, 0.55f, wood.Id);
            _meteorVel = Vector3.Normalize(target - start) * 14f;
            _meteorLanded = false;
            _sim.AddBody(_meteor);
            _sim.ApplyToBody("fire", _meteor);
            Telemetry.Event("meteor", $"{targetXZ.X:0.0},{targetXZ.Y:0.0}");
        }

        void UpdateMeteor(float dt)
        {
            if (_meteor == null || _meteor.Burnt || _meteorLanded) return;
            _meteor.Position += _meteorVel * dt;
            int vx = (int)MathF.Floor(_meteor.Position.X / Voxel.SIZE), vy = (int)MathF.Floor((_meteor.Position.Y - _meteor.Radius * 0.5f) / Voxel.SIZE), vz = (int)MathF.Floor(_meteor.Position.Z / Voxel.SIZE);
            if (_meteor.Position.Y < 0.4f || World.GetVoxel(vx, vy, vz).Active) { _meteorLanded = true; Telemetry.Event("meteor lands", $"{vx},{vy},{vz}"); }
        }

        void ApplyWind()
        {
            _sim.WindDirection = Winds[_wind].dir;
            _sim.WindStrength = _wind == 0 ? 0f : 0.8f;
            Telemetry.Event("wind", Winds[_wind].name);
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            // Cloud puffs and drops, drawn fullbright with the host's own vertex buffer (not the 300 particle cap).
            Color puff = _tool == 0 ? new Color(235, 238, 245) : new Color(150, 110, 190);
            Color drop = _tool == 0 ? new Color(90, 150, 255) : new Color(170, 90, 230);
            float bob = MathF.Sin(Clock.Tick * 0.02f) * 0.06f;
            int n = 0;
            var center = new Vector3(_cloudXZ.X, CloudHeight + bob, _cloudXZ.Y);
            for (int i = 0; i < PuffCount; i++)
                ParticleCube.Create(ref _cloudVerts, ref _cloudIdx, center + _puffs[i], n++, i == 0 ? 0.5f : 0.38f, puff);
            for (int i = 0; i < _dropCount; i++)
                ParticleCube.Create(ref _cloudVerts, ref _cloudIdx, _drops[i], n++, 0.05f, drop);
            foreach (var c in _crates)
                if (!c.Burnt) ParticleCube.Create(ref _cloudVerts, ref _cloudIdx, c.Position, n++, c.Radius * 0.9f, BodyColor(c, new Color(150, 98, 48)));
            if (_meteor != null && !_meteor.Burnt)
                ParticleCube.Create(ref _cloudVerts, ref _cloudIdx, _meteor.Position, n++, _meteor.Radius * 0.9f, BodyColor(_meteor, new Color(90, 80, 75)));
            _cloudCubes = n;
            VoxelFx.SetFullbright();
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
            GraphicsDevice.DrawUserIndexedPrimitives(Microsoft.Xna.Framework.Graphics.PrimitiveType.TriangleList, _cloudVerts, 0, n * 24, _cloudIdx, 0, n * 12);
        }

        static Color BodyColor(ChemistryBody b, Color baseColor)
        {
            if (b.IsBurning) return Color.Lerp(baseColor, new Color(255, 120, 20), 0.75f);
            if (b.Wet > 0) return Color.Lerp(baseColor, new Color(30, 60, 100), 0.4f * b.Wet / 255f);
            return baseColor;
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

        protected override IEnumerable<string> ControlLines()
        {
            yield return "SPACE = Start / Reset";
            yield return "LMB = Ignite";
            yield return "RMB (hold) = Rain";
            yield return "1 = Water";
            yield return "2 = Petrol";
            yield return "- / + = Spread rate";
            yield return "M = Meteor";
            yield return "V = Wind";
            yield return "P = Pause";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            string state = _ready ? "READY: PRESS SPACE" : Paused ? "PAUSED" : "RUNNING";
            yield return $"BURN AND DOUSE  seed {Seed}  {state}";
            yield return $"tool {ToolNames[_tool]}  spread x{_sim.SpreadRate:0.00}  wind {Winds[_wind].name}  lights {_lights}";
            yield return $"burning {_sim.BurningCount}  wet {_sim.WetCount}  ignitions {_sim.TotalIgnitions}  burnouts {_sim.TotalBurnouts}  out {_sim.TotalExtinguished}";
            yield return $"emitters {_adapter.ActiveEmitters}  rebuilds pending {World.PendingRebuilds}  crates {_crates.FindAll(c => !c.Burnt).Count}/{_crates.Count}";
        }
    }
}
