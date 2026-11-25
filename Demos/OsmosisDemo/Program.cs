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
        readonly HashSet<string> _flags = new HashSet<string>(StringComparer.Ordinal) { "grounded", "handsFree", "standing" };
        Vector3 _player = new Vector3(8f, 0.5f, 3f);
        Vector3 _target;
        KeyboardState _prevKeys;
        MouseState _prevMouse;
        bool _ready = true;
        long _lastFireTick = -1000;
        string _message = "";
        int _messageTicks;
        int _shots, _denied;
        bool _autoWalk, _noStairs, _autoSit;
        float _feetY = 0.25f;          // height of the character's feet (top of the floor to start with)
        float _hopT = 1f;              // 0..1 progress of the current hop up a step; 1 = not hopping
        const float StepNoCapability = 0.3f;   // without movement.stairs.up the character cannot climb a ledge higher than this
        const float StepWithCapability = 0.55f; // with it, one voxel (0.5) at a time
        string _blockedNote = "";
        bool _seated;
        SourceInstance _held;          // the item being carried; its source follows the character, so it stays in contact
        const float PickupReach = 1.3f;
        SourceInstance _seat;          // the chair being sat on (its reserved slot is taken while seated)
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
            if (arg == "--auto-sit") { _autoSit = true; return true; }   // scripted: walk to the chair, sit, try to fire, stand
            if (arg == "--no-stairs") { _noStairs = true; return true; }   // scripted: the stairs source starts disabled, to show the blocked climb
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
            _osmosis.Contact = src => src == _held;   // weapons require contact: they only count while held
            Clock.Add(_osmosis);
            // Sources, in world units (voxel x 0.5). Pistol and rifle are close enough that their radii overlap.
            _osmosis.AddSource("pistol1", "weapon.pistol.basic", 4f, 0.5f, 4f);
            _osmosis.AddSource("rifle1", "weapon.rifle.basic", 6f, 0.5f, 4.5f);
            _osmosis.AddSource("pistol2", "weapon.pistol.basic", 4f, 0.5f, 10f);
            _osmosis.AddSource("stairs1", "environment.stairs.standard", 11.5f, 0.5f, 12f);
            _osmosis.AddSource("chair1", "environment.chair.basic", 12f, 0.5f, 4f);
            foreach (var d in _osmosis.Diagnostics) Telemetry.Event("error", d.ToString());

            if (_noStairs) _osmosis.Sources.First(x => x.SourceId == "stairs1").Enabled = false;
            _target = _player;
            Camera.Target = new Vector3(8f, 0.5f, 7f);
            Camera.Distance = 26f; Camera.Yaw = 0.3f; Camera.Pitch = 0.95f;
            _ready = !_autoWalk && !_autoSit && !IsScripted;
            Paused = _ready;
        }

        void ResetScene()
        {
            _player = new Vector3(8f, 0.5f, 3f); _target = _player; _feetY = 0.25f; _hopT = 1f; _blockedNote = "";
            _osmosis.Reset();
            foreach (var s in _osmosis.Sources) s.Enabled = true;
            _flags.Clear(); _flags.Add("grounded"); _flags.Add("handsFree"); _flags.Add("standing"); _seated = false; _seat = null; _held = null;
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
            if (Pressed(Keys.D2)) Toggle("grounded");
            if (Pressed(Keys.C)) SitOrStand();
            if (Pressed(Keys.F)) PickUp();
            if (Pressed(Keys.G)) Drop();
            if (Pressed(Keys.D3)) { var st = _osmosis.Sources.First(x => x.SourceId == "stairs1"); st.Enabled = !st.Enabled; Telemetry.Event("stairs1", st.Enabled ? "enabled" : "disabled"); }
            if (Pressed(Keys.D4)) { var s = _osmosis.Sources.First(x => x.SourceId == "rifle1"); s.Enabled = !s.Enabled; Telemetry.Event("rifle1", s.Enabled ? "enabled" : "disabled"); }

            bool fire = false;
            Vector3 aim = Vector3.Zero;
            if (_autoSit)
            {
                // Scripted: walk to the chair, sit, try to fire while seated, stand, fire again.
                if (_frame == 1) _target = W(12f, 0.5f, 3.3f);
                if (_frame == 250) SitOrStand();
                if (_frame >= 260 && _frame < 290) { fire = true; aim = _player + W(0, 0, 2); }
                if (_frame == 300) SitOrStand();
                if (_frame == 310) SitOrStand();          // should sit again: the slot was released
                if (_frame == 330) SitOrStand();
                if (_frame >= 340 && _frame < 370) { fire = true; aim = _player + W(0, 0, 2); }
            }
            else if (_autoWalk)
            {
                // Scripted: walk a loop through the pistol, rifle, stairs and chair, firing along the way.
                float t = _frame * dt;
                Vector3[] route = { W(8, .5f, 3), W(5, .5f, 4), W(6.5f, .5f, 4.5f), W(9, .5f, 6), W(11.2f, .5f, 10.6f), W(11.2f, .5f, 12.3f), W(12, .5f, 4.5f), W(8, .5f, 3) };
                int seg = Math.Min((int)(t / 3f), route.Length - 2);
                float f = Math.Clamp((t - seg * 3f) / 3f, 0f, 1f);
                _target = Vector3.Lerp(route[seg], route[seg + 1], f);
                if (_frame == 330) PickUp();      // near the rifle
                if (_frame == 700) Drop();
                fire = _frame % 15 == 0;
                aim = _player + new Vector3(0f, 0f, 3f);
            }
            else if (GraphicsDevice.Viewport.Bounds.Contains(m.Position) && Pick(m, out var pt))
            {
                aim = pt;
                if (m.RightButton == ButtonState.Pressed) _target = new Vector3(Math.Clamp(pt.X, 0.5f, 15f), 0.5f, Math.Clamp(pt.Z, 0.5f, 15f));
                fire = m.LeftButton == ButtonState.Pressed;
            }
            if (!Paused) Move(dt);
            if (_held != null) { _held.X = _player.X + 0.35f; _held.Y = _player.Y; _held.Z = _player.Z + 0.1f; }
            _osmosis.CharacterPosition = _player;

            if (fire && !Paused) TryFire(aim);
            if (_messageTicks > 0) _messageTicks--; else _message = "";
            _prevKeys = k; _prevMouse = m;
            BuildMarks();
        }

        // Height of the highest solid voxel top in the column under (x, z), in world units.
        float GroundY(float x, float z)
        {
            int vx = (int)MathF.Round(x / Voxel.SIZE), vz = (int)MathF.Round(z / Voxel.SIZE);
            for (int vy = World.Y_SIZE - 1; vy >= 0; vy--)
                if (World.GetVoxel(vx, vy, vz).Active) return vy * Voxel.SIZE + Voxel.HALF_SIZE;
            return 0f;
        }

        // Walking. Climbing a ledge is a capability: without movement.stairs.up the character is stopped by anything higher than a small
        // bump; with it (granted while near stairs) it hops up one voxel at a time. Stepping down is always allowed.
        void Move(float dt)
        {
            if (_seated) { if (_target != _player) { _blockedNote = "you are seated: stand up first (C)"; _target = _player; } _player.Y = _feetY + 0.12f; return; }
            bool canClimb = _osmosis.Resolved.Has("movement.stairs.up");
            float allowance = canClimb ? StepWithCapability : StepNoCapability;
            var delta = _target - _player; delta.Y = 0f;
            float len = delta.Length();
            if (len > 0.01f)
            {
                var step = delta / len * Math.Min(len, 3.5f * dt);
                var next = _player + step;
                float nextGround = GroundY(next.X, next.Z);
                if (nextGround - _feetY > allowance)
                {
                    _blockedNote = $"blocked: a {nextGround - _feetY:0.00} unit step needs movement.stairs.up";
                    _target = _player;   // stop at the foot of the ledge
                }
                else
                {
                    _blockedNote = "";
                    if (nextGround > _feetY + 0.05f && _hopT >= 1f) { _hopT = 0f; Telemetry.Count("steps up"); }
                    _player.X = next.X; _player.Z = next.Z;
                }
            }
            // Feet follow the ground; a hop adds a small arc over a quarter of a second.
            float g = GroundY(_player.X, _player.Z);
            _feetY += (g - _feetY) * Math.Min(1f, 16f * dt);
            if (_hopT < 1f) _hopT = Math.Min(1f, _hopT + dt / 0.25f);
            float hop = _hopT < 1f ? 0.18f * MathF.Sin(MathF.PI * _hopT) : 0f;
            _player.Y = _feetY + 0.25f + hop;
            Telemetry.Gauge("player feet y", _feetY);
        }

        // Sitting is a capability the chair grants (interact.sit) and the chair's reserved slot is claimed while someone sits. Sitting changes the
        // character's flags: it is no longer "standing", so everything that needs standing (firing, stairs, sitting again) switches off, and the
        // chair now offers interact.stand because the flag "seated" is set.
        void SitOrStand()
        {
            if (_seated)
            {
                if (!_osmosis.Resolved.Has("interact.stand")) { _message = "cannot stand: no source grants interact.stand"; _messageTicks = 40; return; }
                _seated = false;
                _flags.Remove("seated"); _flags.Add("standing");
                if (_seat != null) { _seat.OccupiedSlots = Math.Max(0, _seat.OccupiedSlots - 1); _player.Z = _seat.Z - 0.9f; _player.X = _seat.X; _target = _player; }
                _seat = null; _blockedNote = ""; _message = "stood up"; _messageTicks = 40; Telemetry.Event("stand", "");
                return;
            }
            var grant = _osmosis.Resolved.Grants.FirstOrDefault(g => g.CapabilityId == "interact.sit");
            if (grant.Capability == null)
            {
                _message = _osmosis.Candidates.Any(c => c.Source.Package.Id.Contains("chair"))
                    ? "cannot sit: the chair is in range but you do not meet its conditions (see the list below)"
                    : "cannot sit: no chair in range";
                _messageTicks = 60; return;
            }
            var chair = _osmosis.Sources.First(x => x.SourceId == grant.SourceId);
            if (chair.OccupiedSlots >= chair.Package.Slots) { _message = "cannot sit: the chair is occupied"; _messageTicks = 40; return; }
            chair.OccupiedSlots++; _seat = chair; _seated = true;
            _flags.Remove("standing"); _flags.Add("seated");
            _player = new Vector3(chair.X, _feetY + 0.37f, chair.Z); _target = _player;
            _message = "sat down"; _messageTicks = 40; Telemetry.Event("sit", chair.SourceId);
        }

        // Picking up and dropping are baseline abilities (spec section 1), so they are plain game code, not grants. Holding changes the character's
        // state (handsFree off, armed on for a weapon) and keeps the item in contact, which is what the weapon packages ask for.
        static bool IsItem(SourceInstance s) => s.Package.Kind == SourceKind.Item;

        void PickUp()
        {
            if (_held != null) { _message = $"hands full: drop {_held.SourceId} first (G)"; _messageTicks = 40; return; }
            if (_seated) { _message = "stand up first (C)"; _messageTicks = 40; return; }
            SourceInstance best = null; float bestD = PickupReach;
            foreach (var s in _osmosis.Sources)
            {
                if (!IsItem(s) || !s.Enabled) continue;
                float d = Vector3.Distance(_player, new Vector3(s.X, s.Y, s.Z));
                if (d <= bestD) { best = s; bestD = d; }
            }
            if (best == null) { _message = "nothing within reach to pick up"; _messageTicks = 40; return; }
            _held = best;
            _flags.Remove("handsFree"); if (best.Package.Id.StartsWith("weapon.")) _flags.Add("armed");
            _message = $"picked up {best.SourceId}"; _messageTicks = 40; Telemetry.Event("pick up", best.SourceId);
        }

        void Drop()
        {
            if (_held == null) { _message = "you are not holding anything"; _messageTicks = 40; return; }
            var item = _held; _held = null;
            item.X = _player.X; item.Y = 0.5f; item.Z = _player.Z - 0.6f;     // set it down just in front of the character
            _flags.Add("handsFree"); _flags.Remove("armed");
            _message = $"dropped {item.SourceId}"; _messageTicks = 40; Telemetry.Event("drop", item.SourceId);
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
                _denied++; _message = _held == null ? "cannot fire: pick up a weapon first (F)" : "cannot fire: the weapon offers nothing right now (see the list below)"; _messageTicks = 30; return;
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
                if (s.Package.Id.Contains("chair")) _marks.Add((c + new Vector3(0f, 0.55f, 0.28f), s.Enabled ? body : new Color(90, 90, 90), 0.2f));   // the back rest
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
            yield return "LMB = Fire (hold a weapon)";
            yield return "C = Sit / stand";
            yield return "F = Pick up";
            yield return "G = Drop";
            yield return "2 = Toggle grounded";
            yield return "3 = Enable/disable stairs";
            yield return "4 = Enable/disable rifle1";
            yield return "P = Pause";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            string state = _ready ? "READY: PRESS SPACE" : Paused ? "PAUSED" : "RUNNING";
            yield return $"OSMOSIS  {state}   flags [{string.Join(", ", _flags.OrderBy(f => f, StringComparer.Ordinal))}]";
            yield return $"sources {_osmosis.SourceCount}  active {_osmosis.Candidates.Count}  grants {_osmosis.Resolved.Grants.Count}  shots {_shots}  denied {_denied}";
            if (_message.Length > 0) yield return "> " + _message;
            if (_held != null) yield return $"holding {_held.SourceId}  (G to drop)";
            else
            {
                var near = _osmosis.Sources.Where(x => IsItem(x) && x.Enabled && Vector3.Distance(_player, new Vector3(x.X, x.Y, x.Z)) <= PickupReach).OrderBy(x => x.SourceId, StringComparer.Ordinal).FirstOrDefault();
                if (near != null) yield return $"F: pick up {near.SourceId} to use what it offers";
            }
            if (_blockedNote.Length > 0) yield return "! " + _blockedNote;
            else if (_feetY > 0.4f) yield return $"on the stairs: {(_feetY - 0.25f) / Voxel.SIZE:0} step(s) up";
            foreach (var g in _osmosis.Resolved.Grants)
                yield return $"GRANT {g.CapabilityId}  from {g.SourceId}{(g.Additive ? " (additive)" : "")}{(g.Lingering ? " (lingering)" : "")}";
            // Why a nearby source is NOT giving you something. Conditions are about you (the character's flags), so they are listed with what is missing.
            int shown = 0;
            foreach (var t in _osmosis.Resolved.Trace)
            {
                if (t.Outcome == Outcome.Granted || t.Outcome == Outcome.Merged) continue;
                if (shown++ >= 7) break;
                if (t.Outcome == Outcome.ConditionFailed)
                {
                    var cap = _osmosis.Candidates.First(c => c.Source.SourceId == t.SourceId).Source.Package.Capabilities.First(c => c.CapabilityId == t.CapabilityId);
                    var missing = cap.Conditions.Where(f => !_flags.Contains(f));
                    yield return $"  NOT OFFERED {t.CapabilityId} from {t.SourceId}: you are missing {string.Join(" and ", missing)}";
                }
                else yield return $"  LOST {t.CapabilityId} from {t.SourceId}: {t.Detail}";
            }
        }
    }
}
