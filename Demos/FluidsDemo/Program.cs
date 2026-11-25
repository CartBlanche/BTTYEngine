using System;
using System.Collections.Generic;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Defs;
using BTTYEngine.Fluids;
using System.IO;
using System.Linq;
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
        float _zoom;

        // Floating bodies: a toy integrator (gravity, voxel collision) driven by the FluidCoupler's forces, to show floating and sinking.
        sealed class Floater
        {
            public Vector3 Pos, Vel;
            public float Radius = 0.4f, Density;
            public Color Colour;
            public string Name;
            public bool Sphere;
            public Vector3[] Samples;
            public Quaternion Orient = Quaternion.Identity;
            public float Mass => Density * Volume;
            public float Volume => Sphere ? 4f / 3f * MathF.PI * Radius * Radius * Radius : 8f * Radius * Radius * Radius;
            public float Submerged;
            public bool OnGround;
        }
        readonly List<Floater> _floaters = new List<Floater>();
        static readonly (string name, string material, Color colour)[] BodyTypes =
        {
            ("wooden crate", "wood", new Color(150, 98, 48)), ("stone block", "stone", new Color(120, 120, 130)), ("beach ball", "ball", Color.White),
        };
        int _bodyType;
        DefinitionDb _db;
        Vector3[] _samples;

        protected override Color ClearColor => new Color(150, 195, 235);   // daylight sky

        protected override string Title => "BTTYEngine Fluids Demo: cellular water";

        public FluidsDemoGame(string[] args) : base(args) { }

        protected override VoxelWorld CreateWorld() => new VoxelWorld(2, 2, 1);   // 32 x 32 x 32: the world edge is a wall for water

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--auto") { _autoSpring = true; return true; } // scripted: spring on from the start
            if (arg == "--zoom") { _zoom = float.Parse(next(), System.Globalization.CultureInfo.InvariantCulture); return true; } // camera distance, for close-up screenshots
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
            string defs = Path.Combine(AppContext.BaseDirectory, "Defs");
            var loaded = DefinitionDb.LoadFromFiles(Directory.GetFiles(defs, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray());
            if (!loaded.Ok) throw new InvalidDataException("Definitions are invalid:\n" + string.Join("\n", loaded.Diagnostics));
            _db = loaded.Value;
            _samples = FluidCoupler.BoxSamples(new Vector3(0.4f), 5);
            _fluid = new FluidSim(World, Telemetry);
            if (_db.TryFluid("water", out var water)) _fluid.ApplyProfile(water);   // spread, film and drag come from fluids.json
            _mesh = new FluidMesh { ShallowColor = new Color(70, 170, 255, 190), DeepColor = new Color(10, 90, 230, 230) };
            Clock.Add(_fluid);
            FillLake();
            AddOutlet();
            _springX = RiverTerrain.Spring.x; _springZ = RiverTerrain.Spring.z; _springY = Height(6, 8) + 1;
            Camera.Target = _zoom > 0f ? new Vector3(10.5f, 2f, 10f) : new Vector3(8f, 3f, 8f);
            Camera.Distance = _zoom > 0f ? _zoom : 34f; Camera.Yaw = 2.5f; Camera.Pitch = 0.75f; Camera.Target = _zoom > 0f ? new Vector3(10.5f, 2f, 10f) : new Vector3(8f, 3f, 8f);
            World.MaxRebuildsPerBatch = 8; World.RebuildIntervalMs = 0;
            _ready = !_autoSpring && !IsScripted;
            Paused = _ready;
            if (_autoSpring) SetSpring(true);
            Telemetry.Event("start", $"seed {Seed}");
        }

        // Pre-fill the lake bowl so there is deep water from the start (the river then tops it up).
        void FillLake() => RiverTerrain.FillLake((x, y, z) => _fluid.AddWater(x, y, z, FluidSim.MaxLevel));

        // A river mouth at the low east edge, so the spring reaches a steady state instead of flooding the map.
        bool _outletOn = true;
        void AddOutlet()
        {
            _fluid.ClearDrains();
            if (_outletOn) _fluid.AddDrain(RiverTerrain.Outlet.x, Height(RiverTerrain.Outlet.x, RiverTerrain.Outlet.z), RiverTerrain.Outlet.z);
        }

        void DropBody(int vx, int vy, int vz)
        {
            var (name, material, colour) = BodyTypes[_bodyType];
            _db.TryMaterial(material, out var mat);
            var body = new Floater { Pos = new Vector3(vx * Voxel.SIZE, vy * Voxel.SIZE, vz * Voxel.SIZE), Density = mat.Density, Colour = colour, Name = name, Sphere = material == "ball" };
            if (body.Sphere) { body.Radius = 0.6f; body.Samples = FluidCoupler.SphereSamples(body.Radius, 5); } else body.Samples = _samples;
            _floaters.Add(body);
            Telemetry.Event("drop", $"{name} density {mat.Density:0}");
        }

        void UpdateFloaters(float dt)
        {
            int idx = 0;
            foreach (var f in _floaters)
            {
                Telemetry.Gauge($"body{idx++} {f.Name} y", f.Pos.Y);
                var forces = FluidCoupler.Evaluate(_fluid, f.Pos, f.Vel, Vector3.Zero, f.Samples, f.Volume, f.Mass);
                f.Submerged = forces.Submerged;
                Telemetry.Gauge($"body{idx - 1} spin deg", 2f * MathF.Acos(Math.Clamp(f.Orient.W, -1f, 1f)) * 180f / MathF.PI); Telemetry.Gauge($"body{idx - 1} speed", new Vector2(f.Vel.X, f.Vel.Z).Length());
                Telemetry.Gauge($"body{idx - 1} sub", forces.Submerged); Telemetry.Gauge($"body{idx - 1} x", f.Pos.X); Telemetry.Gauge($"body{idx - 1} z", f.Pos.Z);
                var accel = new Vector3(0f, -FluidCoupler.Gravity, 0f) + (forces.Buoyancy + forces.Drag) / f.Mass;
                f.Vel += accel * dt;
                f.Pos += f.Vel * dt;
                f.OnGround = false;
                Collide(f);
                if (f.OnGround) { float k = MathF.Exp(-2.5f * dt); f.Vel = new Vector3(f.Vel.X * k, f.Vel.Y, f.Vel.Z * k); }   // rolling and sliding friction on dry ground
                if (f.Sphere) Roll(f, dt);
            }
        }

        // A ball turns as it moves: rolling about the axis perpendicular to its horizontal velocity, at v / r radians per second.
        static void Roll(Floater f, float dt)
        {
            var h = new Vector3(f.Vel.X, 0f, f.Vel.Z);
            float speed = h.Length();
            if (speed < 0.01f) return;
            var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, h));
            f.Orient = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, speed / f.Radius * dt) * f.Orient);
        }

        // Sphere against voxels using the six axis points: push out of any solid voxel along that axis and cancel the velocity into it.
        void Collide(Floater f)
        {
            float S = Voxel.SIZE, H = Voxel.HALF_SIZE, r = f.Radius;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int axis = 0; axis < 6; axis++)
                {
                    int sign = (axis & 1) == 0 ? 1 : -1, a = axis >> 1;
                    var p = f.Pos; float[] c = { p.X, p.Y, p.Z };
                    c[a] += sign * r;
                    int vx = (int)MathF.Round(c[0] / S), vy = (int)MathF.Round(c[1] / S), vz = (int)MathF.Round(c[2] / S);
                    if (vx < 0 || vy < 0 || vz < 0 || vx >= World.X_SIZE || vy >= World.Y_SIZE || vz >= World.Z_SIZE || !World.GetVoxel(vx, vy, vz).Active) continue;
                    int[] v = { vx, vy, vz };
                    float face = v[a] * S - sign * H;          // the face of that voxel that points back at the body
                    float pen = (c[a] - face) * sign;           // how far the sphere's edge is inside
                    if (pen <= 0f) continue;
                    float[] pos = { f.Pos.X, f.Pos.Y, f.Pos.Z }; float[] vel = { f.Vel.X, f.Vel.Y, f.Vel.Z };
                    pos[a] -= sign * pen;
                    if (a == 1 && sign < 0) f.OnGround = true;
                    if (vel[a] * sign > 0f) vel[a] = 0f;
                    f.Pos = new Vector3(pos[0], pos[1], pos[2]); f.Vel = new Vector3(vel[0], vel[1], vel[2]);
                }
            }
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
            _floaters.Clear();
            _fluid.Reset();
            _springOn = false; _outletOn = true; AddOutlet();
            BuildTerrain();
            FillLake();
            World.UpdateWorldMeshes();
            _ready = true; Paused = true;
            Telemetry.Event("reset");
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState(); var m = Mouse.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prevKeys.IsKeyDown(key);
            _frame++;
            if (_autoSpring && _frame == 400)
            {
                // Scripted: drop one of each body type above the lake.
                int save = _bodyType;
                for (int i = 0; i < BodyTypes.Length; i++) { _bodyType = i; DropBody(21 + i, 12, 19 + i); }
                _bodyType = 2; DropBody(12, Height(12, 10) + 3, 10);   // and one ball into the river itself, to be carried downstream
                _bodyType = save;
            }
            if (_frame == _resetAt) ResetScene();

            if (Pressed(Keys.Space)) { if (_ready) { _ready = false; Paused = false; Telemetry.Event("start"); } else ResetScene(); }
            if (Pressed(Keys.P) && !_ready) Paused = !Paused;
            if (Pressed(Keys.F)) SetSpring(!_springOn);
            if (Pressed(Keys.N)) { _bodyType = (_bodyType + 1) % BodyTypes.Length; Telemetry.Event("body", BodyTypes[_bodyType].name); }
            if (Pressed(Keys.B) && !IsScripted && Pick(m, out int bx, out int by, out int bz)) DropBody(bx, by + 6, bz);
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

            if (!Paused) UpdateFloaters((float)gameTime.ElapsedGameTime.TotalSeconds);
            if (_frame % 2 == 0) _mesh.Update(_fluid);
            Telemetry.Gauge("water cells", _fluid.CellCount);
            Telemetry.Gauge("pending cells", _fluid.PendingCount);
        }

        // A beach ball built from cubes: a hollow lattice of small voxels shaped like a sphere. The cubes stay axis aligned, so it looks like voxel
        // art; the six coloured panels are painted from the ball's orientation, so the stripes roll while the blob stays chunky.
        const float BallVoxel = 0.15f;                      // edge of one ball voxel, world units (radius is four voxels)
        static readonly Color[] BallPanels = { new Color(225, 50, 50), Color.White, new Color(40, 100, 220), Color.White, new Color(250, 200, 40), Color.White };
        static readonly Vector3 BallMarkerDir = Vector3.Normalize(new Vector3(1f, 0.15f, 0.4f));
        static readonly Color BallCap = new Color(250, 200, 40);
        Vector3[] _ballLattice;                             // shell cell centres relative to the ball centre, for radius 0.6
        VertexPositionNormalColor[] _ballVerts = new VertexPositionNormalColor[0];
        short[] _ballIdx = new short[0];

        void BuildBallLattice(float radius)
        {
            var cells = new List<Vector3>();
            int n = (int)MathF.Ceiling(radius / BallVoxel);
            for (int x = -n; x <= n; x++) for (int y = -n; y <= n; y++) for (int z = -n; z <= n; z++)
            {
                var c = new Vector3(x, y, z) * BallVoxel;
                float d = c.Length();
                if (d <= radius + BallVoxel * 0.25f && d > radius - BallVoxel * 1.6f) cells.Add(c);   // a shell two voxels thick: no holes, and the inside is never seen
            }
            _ballLattice = cells.ToArray();
            _ballVerts = new VertexPositionNormalColor[_ballLattice.Length * 24 * 8];
            _ballIdx = new short[_ballLattice.Length * 36 * 8];
        }

        void DrawBalls()
        {
            if (_ballLattice == null) BuildBallLattice(0.6f);
            int n = 0;
            foreach (var f in _floaters)
            {
                if (!f.Sphere) continue;
                var inv = Quaternion.Inverse(f.Orient);
                foreach (var c in _ballLattice)
                {
                    if ((n + 1) * 24 > _ballVerts.Length) break;
                    // Colour from where this cell lies on the ball's own surface, so the pattern turns with the ball.
                    var local = Vector3.Transform(c, inv);
                    Color col;
                    if (Vector3.Dot(Vector3.Normalize(local), BallMarkerDir) > 0.93f) col = new Color(20, 20, 40);   // a dark valve patch: an easy mark to see the ball turn by
                    else if (MathF.Abs(local.Y) > f.Radius * 0.82f) col = BallCap;
                    else
                    {
                        float lon = MathF.Atan2(local.Z, local.X) + MathF.PI;                     // 0 to 2 pi
                        col = BallPanels[(int)(lon / (MathF.PI * 2f) * BallPanels.Length) % BallPanels.Length];
                    }
                    ParticleCube.Create(ref _ballVerts, ref _ballIdx, f.Pos + c, n++, BallVoxel * 0.5f, col);
                }
            }
            if (n == 0) return;
            GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _ballVerts, 0, n * 24, _ballIdx, 0, n * 12);
        }

        VertexPositionNormalColor[] _bodyVerts = new VertexPositionNormalColor[64 * 24];
        short[] _bodyIdx = new short[64 * 36];

        protected override void DrawDemo(GameTime gameTime)
        {
            if (_floaters.Count > 0)
            {
                int n = 0;
                foreach (var f in _floaters) { if (f.Sphere || n >= 64) continue; ParticleCube.Create(ref _bodyVerts, ref _bodyIdx, f.Pos, n++, f.Radius, f.Colour); }
                VoxelFx.SetTint(Vector3.One);
                VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
                if (n > 0) GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _bodyVerts, 0, n * 24, _bodyIdx, 0, n * 12);
                DrawBalls();
            }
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
            foreach (var f in _floaters) { h.Add(f.Pos.X); h.Add(f.Pos.Y); h.Add(f.Pos.Z); }
            return h.Value;
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "SPACE = Start / Reset";
            yield return "LMB (hold) = Pour water";
            yield return "RMB (hold) = Dig";
            yield return "F = Spring on / off";
            yield return "D = Outlet open / shut";
            yield return "B = Drop body";
            yield return "N = Next body type";
            yield return "P = Pause";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            string state = _ready ? "READY: PRESS SPACE" : Paused ? "PAUSED" : "RUNNING";
            yield return $"FLUIDS  seed {Seed}  {state}";
            yield return $"spring {(_springOn ? "on" : "off")}  outlet {(_outletOn ? "open" : "shut")}  water {_fluid.Volume / (double)FluidSim.MaxLevel:0.0} cells  cells {_fluid.CellCount}  pending {_fluid.PendingCount}";
            yield return $"body {BodyTypes[_bodyType].name}  bodies {_floaters.Count}  floating {_floaters.Count(f => f.Submerged > 0f && f.Vel.LengthSquared() < 0.5f && f.Submerged < 1f)}";
            yield return $"added {_fluid.TotalAdded / (double)FluidSim.MaxLevel:0.0}  lost {_fluid.LostVolume}  dried {_fluid.TotalEvaporated}  mesh quads {_mesh.QuadCount}  rebuilds pending {World.PendingRebuilds}";
        }
    }
}
