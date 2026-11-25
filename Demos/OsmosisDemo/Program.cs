using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Diagnostics;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace OsmosisDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new OsmosisDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// Osmosis: walk up to things and gain what they offer. A pistol, a rifle, stairs and a chair each grant capabilities from their JSON package
    /// when you come close, keep them for a moment after you leave, and lose them when too far. Where two sources compete (pistol versus rifle),
    /// the overlay shows who won and why. Fire is only possible while some source grants weapon.fire, with that source's cooldown.
    /// </summary>
    sealed class OsmosisDemoGame : DemoGame
    {
        OsmosisRuntime _osmosis;
        OsmosisDb _db;
        readonly HashSet<string> _flags = new HashSet<string>(StringComparer.Ordinal) { "grounded", "handsFree" };
        Vector3 _player = new Vector3(8f, 0.5f, 3f);
        Vector3 _target;
        KeyboardState _prevKeys;
        MouseState _prevMouse;
        bool _ready = true;
        long _lastFireTick = -1000;
        string _message = "";
        int _messageTicks;
        int _shots, _denied;
        bool _autoWalk;
        int _frame;

        // visuals
        readonly List<(Vector3 pos, Color color, float size)> _marks = new List<(Vector3, Color, float)>();
        VertexPositionNormalColor[] _verts = new VertexPositionNormalColor[1300 * 24];
        short[] _idx = new short[1300 * 36];

        protected override string Title => "BTTYEngine Osmosis Demo: capabilities from the world";
        protected override Color ClearColor => new Color(150, 195, 235);

        public OsmosisDemoGame(string[] args) : base(args) { }

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--auto") { _autoWalk = true; return true; }   // scripted walk past every source
            return false;
        }

        static Vector3 W(float x, float y, float z) => new Vector3(x, y, z);

        protected override void InitializeDemo()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Defs", "osmosis", "packages.json");
            var loaded = OsmosisDb.LoadFromFiles(path);
            if (!loaded.Ok) throw new InvalidDataException("Osmosis packages are invalid:\n" + string.Join("\n", loaded.Diagnostics));
            _db = loaded.Value;

            World.AmbientColor = new Color(185, 185, 200);
            World.SunColor = new Color(215, 210, 195);

            // A flat tiled floor.
            for (int x = 0; x < 32; x++) for (int z = 0; z < 32; z++)
            {
                var c = ((x / 2 + z / 2) & 1) == 0 ? new Color(150, 150, 140) : new Color(135, 135, 128);
                World.SetVoxel(x, 0, z, true, 1, VoxelType.Ground, c, c * 0.8f);
            }
            // Stairs: four voxel steps.
            for (int step = 0; step < 4; step++) for (int x = 20; x < 26; x++) for (int z = 22 + step; z < 26; z++)
                World.SetVoxel(x, 1 + step, z, true, 1, VoxelType.Ground, new Color(190, 160, 120), new Color(150, 125, 95));

            _osmosis = new OsmosisRuntime(_db, Telemetry) { Flags = _flags };
            Clock.Add(_osmosis);
            // Sources, in world units (voxel x 0.5). Pistol and rifle are close enough that their radii overlap.
            _osmosis.AddSource("pistol1", "weapon.pistol.basic", 4f, 0.5f, 4f);
            _osmosis.AddSource("rifle1", "weapon.rifle.basic", 6f, 0.5f, 4.5f);
            _osmosis.AddSource("pistol2", "weapon.pistol.basic", 4f, 0.5f, 10f);
            _osmosis.AddSource("stairs1", "environment.stairs.standard", 11.5f, 0.5f, 12f);
            _osmosis.AddSource("chair1", "environment.chair.basic", 12f, 0.5f, 4f);
            foreach (var d in _osmosis.Diagnostics) Telemetry.Event("error", d.ToString());

            _target = _player;
            Camera.Target = new Vector3(8f, 0.5f, 7f);
            Camera.Distance = 26f; Camera.Yaw = 0.3f; Camera.Pitch = 0.95f;
            _ready = !_autoWalk && !IsScripted;
            Paused = _ready;
        }

        void ResetScene()
        {
            _player = new Vector3(8f, 0.5f, 3f); _target = _player;
            _osmosis.Reset();
            foreach (var s in _osmosis.Sources) s.Enabled = true;
            _flags.Clear(); _flags.Add("grounded"); _flags.Add("handsFree");
            _shots = _denied = 0; _message = ""; _lastFireTick = -1000;
            _ready = true; Paused = true;
        }

        bool Pick(MouseState m, out Vector3 point)
        {
            var vp = GraphicsDevice.Viewport;
            var near = vp.Unproject(new Vector3(m.X, m.Y, 0f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var far = vp.Unproject(new Vector3(m.X, m.Y, 1f), Camera.ProjectionMatrix, Camera.ViewMatrix, Matrix.Identity);
            var dir = Vector3.Normalize(far - near);
            if (MathF.Abs(dir.Y) < 1e-4f) { point = default; return false; }
            float t = (0.5f - near.Y) / dir.Y;                  // intersect the plane at player height
            point = near + dir * t;
            return t > 0f;
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState(); var m = Mouse.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prevKeys.IsKeyDown(key);
            float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
            _frame++;

            if (Pressed(Keys.Space)) { if (_ready) { _ready = false; Paused = false; } else ResetScene(); }
            if (Pressed(Keys.P) && !_ready) Paused = !Paused;
            if (Pressed(Keys.D1)) Toggle("handsFree");
            if (Pressed(Keys.D2)) Toggle("grounded");
            if (Pressed(Keys.D3)) Toggle("armed");
            if (Pressed(Keys.D4)) { var s = _osmosis.Sources.First(x => x.SourceId == "rifle1"); s.Enabled = !s.Enabled; Telemetry.Event("rifle1", s.Enabled ? "enabled" : "disabled"); }

            bool fire = false;
            Vector3 aim = Vector3.Zero;
            if (_autoWalk)
            {
                // Scripted: walk a loop through the pistol, rifle, stairs and chair, firing along the way.
                float t = _frame * dt;
                Vector3[] route = { W(8, .5f, 3), W(5, .5f, 4), W(6.5f, .5f, 4.5f), W(9, .5f, 6), W(11.5f, .5f, 11), W(12, .5f, 4.5f), W(8, .5f, 3) };
                int seg = Math.Min((int)(t / 2.5f), route.Length - 2);
                float f = Math.Clamp((t - seg * 2.5f) / 2.5f, 0f, 1f);
                _target = Vector3.Lerp(route[seg], route[seg + 1], f);
                _player = _target;
                fire = _frame % 15 == 0;
                aim = _player + new Vector3(0f, 0f, 3f);
            }
            else if (GraphicsDevice.Viewport.Bounds.Contains(m.Position) && Pick(m, out var pt))
            {
                aim = pt;
                if (m.RightButton == ButtonState.Pressed) _target = new Vector3(Math.Clamp(pt.X, 0.5f, 15f), 0.5f, Math.Clamp(pt.Z, 0.5f, 15f));
                fire = m.LeftButton == ButtonState.Pressed;
            }
            if (!Paused && !_autoWalk)
            {
                var d = _target - _player; float len = d.Length();
                if (len > 0.01f) _player += d / len * Math.Min(len, 3.5f * dt);
            }
            _osmosis.CharacterPosition = _player;

            if (fire && !Paused) TryFire(aim);
            if (_messageTicks > 0) _messageTicks--; else _message = "";
            _prevKeys = k; _prevMouse = m;
            BuildMarks();
        }

        void Toggle(string flag)
        {
            if (!_flags.Remove(flag)) _flags.Add(flag);
            Telemetry.Event("flag", $"{flag} {(_flags.Contains(flag) ? "on" : "off")}");
        }

        // Fire needs weapon.fire from some source; that source's package sets the cooldown.
        void TryFire(Vector3 aim)
        {
            var grant = _osmosis.Resolved.Grants.FirstOrDefault(g => g.CapabilityId == "weapon.fire");
            if (grant.Capability == null)
            {
                _denied++; _message = "cannot fire: no source grants weapon.fire"; _messageTicks = 20; return;
            }
            long cooldownTicks = (long)MathF.Round(grant.Capability.CooldownSeconds * 120f);
            if (Clock.Tick - _lastFireTick < cooldownTicks) return;
            _lastFireTick = Clock.Tick; _shots++;
            var dir = aim - _player; dir.Y = 0f;
            dir = dir.LengthSquared() < 1e-4f ? Vector3.UnitZ : Vector3.Normalize(dir);
            Particles.Spawn(_player + new Vector3(0f, 0.7f, 0f) + dir * 0.4f, dir * 0.6f, 0.12f, new Color(255, 220, 90), 700, false);
            _message = $"fired ({grant.SourceId}, cooldown {grant.Capability.CooldownSeconds:0.##}s)"; _messageTicks = 20;
        }

        // Everything drawn here is a cube: the player, the items, and rings showing each source's enter and exit radius.
        void BuildMarks()
        {
            _marks.Clear();
            _marks.Add((_player + new Vector3(0f, 0.35f, 0f), new Color(70, 110, 230), 0.28f));
            _marks.Add((_player + new Vector3(0f, 0.85f, 0f), new Color(240, 200, 160), 0.18f));
            var candidates = new HashSet<string>(_osmosis.Candidates.Select(c => c.Source.SourceId), StringComparer.Ordinal);
            var lingering = new HashSet<string>(_osmosis.Candidates.Where(c => c.Lingering).Select(c => c.Source.SourceId), StringComparer.Ordinal);
            foreach (var s in _osmosis.Sources)
            {
                var c = new Vector3(s.X, s.Y, s.Z);
                Color body = s.Package.Id.Contains("pistol") ? new Color(110, 110, 125) : s.Package.Id.Contains("rifle") ? new Color(60, 60, 70)
                           : s.Package.Id.Contains("chair") ? new Color(150, 98, 48) : new Color(0, 0, 0, 0);
                if (body.A > 0) _marks.Add((c + new Vector3(0f, 0.25f, 0f), s.Enabled ? body : new Color(90, 90, 90), s.Package.Id.Contains("rifle") ? 0.32f : 0.2f));
                bool active = candidates.Contains(s.SourceId);
                Color ring = !s.Enabled ? new Color(120, 120, 120) : lingering.Contains(s.SourceId) ? new Color(255, 160, 40) : active ? new Color(40, 200, 80) : new Color(200, 60, 60);
                Ring(c, s.Package.EnterRadius, ring, 0.07f);
                Ring(c, s.Package.ExitRadius, new Color(ring.R, ring.G, ring.B) * 0.6f, 0.05f);
            }
        }

        void Ring(Vector3 centre, float radius, Color color, float size)
        {
            int n = Math.Max(16, (int)(radius * 14f));
            for (int i = 0; i < n; i++)
            {
                float a = MathF.PI * 2f * i / n;
                _marks.Add((new Vector3(centre.X + MathF.Cos(a) * radius, 0.27f, centre.Z + MathF.Sin(a) * radius), new Color(color.R, color.G, color.B), size));
            }
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            int n = 0;
            foreach (var (pos, color, size) in _marks) { if (n >= 1300) break; ParticleCube.Create(ref _verts, ref _idx, pos, n++, size, color); }
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);
            if (n > 0) GraphicsDevice.DrawUserIndexedPrimitives(Microsoft.Xna.Framework.Graphics.PrimitiveType.TriangleList, _verts, 0, n * 24, _idx, 0, n * 12);
        }

        protected override ulong StateHash()
        {
            var h = SimHash.Create();
            foreach (var g in _osmosis.Resolved.Grants) { h.Add(g.CapabilityId.Length); h.Add(g.SourceId.Length); h.Add(g.Lingering); h.Add(g.Additive); }
            h.Add(_shots); h.Add(_denied);
            h.Add(_player.X); h.Add(_player.Z);
            return h.Value;
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "SPACE = Start / Reset";
            yield return "RMB (hold) = Walk";
            yield return "LMB = Fire (needs weapon.fire)";
            yield return "1 = Toggle handsFree";
            yield return "2 = Toggle grounded";
            yield return "4 = Enable/disable rifle1";
            yield return "P = Pause";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            string state = _ready ? "READY: PRESS SPACE" : Paused ? "PAUSED" : "RUNNING";
            yield return $"OSMOSIS  {state}   flags [{string.Join(", ", _flags.OrderBy(f => f, StringComparer.Ordinal))}]";
            yield return $"sources {_osmosis.SourceCount}  active {_osmosis.Candidates.Count}  grants {_osmosis.Resolved.Grants.Count}  shots {_shots}  denied {_denied}";
            if (_message.Length > 0) yield return "> " + _message;
            foreach (var g in _osmosis.Resolved.Grants)
                yield return $"GRANT {g.CapabilityId}  from {g.SourceId}{(g.Additive ? " (additive)" : "")}{(g.Lingering ? " (lingering)" : "")}";
            int shown = 0;
            foreach (var t in _osmosis.Resolved.Trace)
            {
                if (t.Outcome == Outcome.Granted || t.Outcome == Outcome.Merged) continue;
                if (shown++ >= 6) break;
                yield return $"  {t.Outcome}: {t.CapabilityId} <- {t.SourceId}  {t.Detail}";
            }
        }
    }
}
