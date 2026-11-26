using System;
using System.Collections.Generic;
using System.IO;
using BTTYDemoHost;
using BTTYEngine;
using System.Linq;
using BTTYEngine.Animation;
using BTTYEngine.Osmosis;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace HeroWorldDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new HeroWorldDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// A hero in a small world. Phase 2: items and Osmosis. A camera-relative walk over terrain with stairs (each foot is planted on whatever voxel it lands on, the
    /// body drops or rises to suit), a chair to sit in, and three items (pistol, rifle, torch stick) that are Osmosis packages: pick one up (F) and its
    /// capabilities, animation tags and grip sockets raise the arm(s) and put the hands on it; Space fires (rate from the package). One item in hand at a
    /// time: F beside another swaps, G drops. Later phases add a stream, wetness, fire and grenades; see EnginePlan_Master.md.
    /// </summary>
    sealed class HeroWorldDemoGame : DemoGame
    {
        const float Scale = 0.22f;            // rig units to world
        const float Speed = 2.4f;             // world units per second
        const float MaxStep = Voxel.SIZE * 1.05f;   // the tallest ledge the hero walks up: one voxel
        const int PlateauX = 30, PlateauZ0 = 22, PlateauZ1 = 42, PlateauTop = 3;   // voxel indices
        const int ChairX = 38, ChairZ = 32;                                         // seat centre voxel; the chair faces west (-X)

        sealed class Item
        {
            public string Id; public VoxelPart Part; public SourceInstance Source; public float Pitch; public float Muzzle; public bool Gun;
            public Dictionary<string, Vector3> Sockets;               // in cells, relative to the item's origin (the right hand's grip)
        }

        OsmosisRuntime _osmosis; OsmosisDb _db; OsmosisAnimationBridge _bridge; CapabilityCooldowns _cooldowns;
        readonly HashSet<string> _flags = new HashSet<string>(StringComparer.Ordinal) { "grounded", "handsFree", "standing" };
        readonly List<Item> _items = new List<Item>();
        Item _held; Matrix _heldWorld; double _time; int _spine; Vector3 _shoulderRCells; float _armCells;
        const float PickupReach = 1.3f;

        Skeleton _rig; Animator _anim; AnimLayer _idle, _walk, _sit;
        TwoBoneIk _legL, _legR;
        Matrix[] _joints, _parts, _scratch; Pose _pose;
        readonly RigBatcher _batcher = new RigBatcher();
        float _ankleRest;                     // ankle joint height above the sole, rig units

        Vector3 _pos; float _yaw = -MathF.PI / 2 + 0.6f, _lastGround;
        bool _moving, _sitting;
        readonly HashSet<(int, int)> _blocked = new HashSet<(int, int)>();
        KeyboardState _prev;
        string _message = ""; int _messageTicks;
        bool _startSeated, _auto, _autoFire; string _startHold;

        protected override string Title => "BTTYEngine Hero World Demo";
        protected override Color ClearColor => new Color(150, 195, 235);
        protected override VoxelWorld CreateWorld() => new VoxelWorld(3, 2, 3);     // 48 x 32 x 48 voxels
        public HeroWorldDemoGame(string[] args) : base(args) { }

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--sit") { _startSeated = true; return true; }              // start in the chair (for screenshots)
            if (arg == "--hold") { _startHold = next(); return true; }             // pistol1, rifle1 or stick1, picked up at the start
            if (arg == "--fire") { _autoFire = true; return true; }                // keep firing (for screenshots)
            if (arg == "--auto") { _auto = true; return true; }                    // walk east towards the stairs and up them (for screenshots)
            return false;
        }

        // ---------------------------------------------------------------- scene

        protected override void InitializeDemo()
        {
            string defs = Path.Combine(AppContext.BaseDirectory, "Defs");
            var rigs = RigDb.LoadFromFiles(Path.Combine(defs, "rigs", "humanoid.json"));
            if (!rigs.Ok) throw new InvalidDataException("Rigs are invalid:\n" + string.Join("\n", rigs.Diagnostics));
            rigs.Value.TryRig("humanoid", out _rig);
            var clips = ClipDb.LoadFromFiles(_rig, Path.Combine(defs, "clips", "humanoid.clips.json"));
            if (!clips.Ok) throw new InvalidDataException("Clips are invalid:\n" + string.Join("\n", clips.Diagnostics));
            clips.Value.TryClip("idle", out var idle); clips.Value.TryClip("walk", out var walk); clips.Value.TryClip("sit", out var sit);
            _anim = new Animator(_rig);
            _idle = _anim.Add(new AnimLayer("idle", new ClipSource(idle), LayerMode.Override, null, true) { BlendSeconds = 0.25f });
            _walk = _anim.Add(new AnimLayer("walk", new ClipSource(walk), LayerMode.Override, null, false) { BlendSeconds = 0.25f, DrivesPhase = true });
            _sit = _anim.Add(new AnimLayer("sit", new ClipSource(sit), LayerMode.Override, null, false) { BlendSeconds = 0.35f });
            _anim.Add(new AnimLayer("breathing", new BreathingModifier(_rig), LayerMode.Additive, null, true) { BlendSeconds = 0.25f });
            var binds = BindingDb.LoadFromFiles(_rig, clips.Value, Path.Combine(defs, "clips", "humanoid.bindings.json"));
            if (!binds.Ok) throw new InvalidDataException("Bindings are invalid:\n" + string.Join("\n", binds.Diagnostics));
            _bridge = new OsmosisAnimationBridge(_anim, binds.Value);     // adds its layers above the base motion
            var packs = OsmosisDb.LoadFromFiles(Path.Combine(defs, "osmosis", "packages.json"));
            if (!packs.Ok) throw new InvalidDataException("Osmosis packages are invalid:\n" + string.Join("\n", packs.Diagnostics));
            _db = packs.Value;
            _osmosis = new OsmosisRuntime(_db, Telemetry) { Flags = _flags };
            _osmosis.Contact = src => _held != null && src == _held.Source;       // items grant only while held
            Clock.Add(_osmosis);
            _cooldowns = new CapabilityCooldowns(_osmosis);
            _osmosis.AddSource("chair1", "environment.chair.basic", ChairX * Voxel.SIZE - 0.35f, (PlateauTop + 1) * Voxel.SIZE, ChairZ * Voxel.SIZE);
            int sh = _rig.IndexOf("shoulderR"); _spine = _rig.IndexOf("spine");
            _shoulderRCells = _rig.Joints[sh].Offset / Voxel.SIZE;
            _armCells = (Math.Abs(_rig.Joints[_rig.IndexOf("elbowR")].Offset.Y) + Math.Abs(_rig.Joints[_rig.IndexOf("handR")].Offset.Y)) / Voxel.SIZE;
            _legL = new TwoBoneIk(_rig, "hipL", "kneeL", "ankleL"); _legR = new TwoBoneIk(_rig, "hipR", "kneeR", "ankleR");
            _joints = new Matrix[_rig.JointCount]; _parts = new Matrix[_rig.Parts.Count]; _scratch = new Matrix[_rig.JointCount]; _pose = _rig.NewPose();
            _rig.EvaluateJoints(_rig.NewPose(), Matrix.Identity, _scratch);
            _ankleRest = _scratch[_rig.IndexOf("ankleL")].Translation.Y;

            World.AmbientColor = new Color(170, 170, 190); World.SunColor = new Color(220, 210, 185);
            BuildScene();

            AddItem("pistol1", "weapon.pistol.basic", 11f, 18f, 0f, 5f, true, VoxelPart.Box("pistol", 1, 3, 5, new Color(70, 72, 80), new Vector3(0, 2, 0)),
                ("grip_r", new Vector3(0, 0, 0)), ("support_l", new Vector3(0, -0.5f, 1.5f)));
            AddItem("rifle1", "weapon.rifle.basic", 18f, 12f, 0f, 11f, true, VoxelPart.Box("rifle", 1, 2, 11, new Color(95, 78, 55), new Vector3(0, 1, 2)),
                ("grip_r", new Vector3(0, 0, 0)), ("foregrip_l", new Vector3(0, 0.5f, 4f)));
            // The stick lies flat and is held upright-ish: its far end (charred) is the end that will be lit in a later phase.
            AddItem("stick1", "tool.torch.stick", 8f, 12.5f, -0.95f, 0f, false, VoxelPart.Box("stick", 1, 1, 10, new Color(120, 82, 48), new Vector3(0, 0, 2),
                new[] { (0, 0, 9, new Color(45, 38, 34)), (0, 0, 8, new Color(70, 52, 38)) }),
                ("grip_r", new Vector3(0, 0, 0)));
            foreach (var d in _osmosis.Diagnostics) Telemetry.Event("error", d.ToString());
            _pos = new Vector3(9.5f, HeightAt(9.5f, 16f), 16f); _yaw = MathF.PI / 2; _lastGround = _pos.Y;
            if (_startHold != null) { var it = _items.FirstOrDefault(i => i.Id == _startHold); if (it != null) Take(it); }
            if (_startSeated) Sit();
            Camera.ZoomInKey = Keys.Z; Camera.ZoomOutKey = Keys.X;       // W and S walk here
            Camera.Target = _pos + new Vector3(0, 1.2f, 0); Camera.Distance = 15f; Camera.Yaw = -2.2f; Camera.Pitch = 0.6f;
        }

        void AddItem(string id, string package, float x, float z, float pitch, float muzzle, bool gun, VoxelPart part, params (string, Vector3)[] sockets)
        {
            var src = _osmosis.AddSource(id, package, x, HeightAt(x, z) + 0.1f, z);
            _items.Add(new Item { Id = id, Part = part, Source = src, Pitch = pitch, Muzzle = muzzle, Gun = gun, Sockets = sockets.ToDictionary(t => t.Item1, t => t.Item2) });
        }

        void Put(int x, int y, int z, Color top, Color? side = null) =>
            World.SetVoxel(x, y, z, true, 1, VoxelType.Ground, top, side ?? top * 0.75f);

        void BuildScene()
        {
            var rng = new Random(7);
            for (int x = 0; x < 48; x++) for (int z = 0; z < 48; z++)
            {
                int j = rng.Next(-8, 9);
                Put(x, 0, z, new Color(88 + j, 140 + j, 70 + j), new Color(120, 90, 60));
            }
            // A plateau reached by stairs on its west side: two steps of two voxels' depth, then the top.
            for (int x = PlateauX; x < 46; x++) for (int z = PlateauZ0; z < PlateauZ1; z++)
                for (int y = 1; y <= PlateauTop; y++)
                    Put(x, y, z, y == PlateauTop ? new Color(165, 160, 150) : new Color(120, 112, 100));
            for (int s = 1; s <= 2; s++)
                for (int x = PlateauX - 2 * (3 - s); x < PlateauX - 2 * (3 - s) + 2; x++) for (int z = 28; z < 36; z++)
                    for (int y = 1; y <= s; y++) Put(x, y, z, y == s ? new Color(175, 170, 158) : new Color(125, 118, 105));
            // A chair: a seat one voxel high and two deep (shorter than the thighs, so the knees clear the front edge), a three-voxel back, facing west.
            var wood = new Color(130, 85, 50); var cushion = new Color(170, 50, 50);
            int top = PlateauTop;
            for (int dx = 0; dx <= 1; dx++) for (int dz = -1; dz <= 1; dz++)
            {
                Put(ChairX + dx, top + 1, ChairZ + dz, cushion, wood);
                _blocked.Add((ChairX + dx, ChairZ + dz));
            }
            for (int dz = -1; dz <= 1; dz++)
            {
                _blocked.Add((ChairX + 2, ChairZ + dz));
                for (int y = top + 1; y <= top + 4; y++) Put(ChairX + 2, y, ChairZ + dz, wood);
            }
        }

        // Surface height at a world position: the top of the highest voxel in that column.
        float HeightAt(float wx, float wz)
        {
            int ix = (int)MathF.Round(wx / Voxel.SIZE), iz = (int)MathF.Round(wz / Voxel.SIZE);
            return ColumnTop(ix, iz);
        }

        float ColumnTop(int ix, int iz)
        {
            for (int y = 31; y >= 0; y--) if (World.GetVoxel(ix, y, iz).Active) return y * Voxel.SIZE + Voxel.HALF_SIZE;
            return 0f;
        }

        bool Walkable(float wx, float wz, float fromGround)
        {
            int ix = (int)MathF.Round(wx / Voxel.SIZE), iz = (int)MathF.Round(wz / Voxel.SIZE);
            if (ix < 1 || iz < 1 || ix > 46 || iz > 46) return false;
            if (_blocked.Contains((ix, iz))) return false;
            return ColumnTop(ix, iz) - fromGround <= MaxStep;
        }

        // ---------------------------------------------------------------- hero

        Vector3 SeatPos => new Vector3((ChairX + 0.5f) * Voxel.SIZE, (PlateauTop + 1) * Voxel.SIZE + Voxel.HALF_SIZE, ChairZ * Voxel.SIZE);
        bool Granted(string capability) { foreach (var g in _osmosis.Resolved.Grants) if (g.CapabilityId == capability) return true; return false; }

        void Sit() { _sitting = true; _flags.Remove("standing"); _flags.Add("seated"); _pos = SeatPos; _yaw = -MathF.PI / 2; _lastGround = _pos.Y; }
        void Stand()
        {
            _sitting = false; _flags.Remove("seated"); _flags.Add("standing"); _pos = new Vector3(SeatPos.X - 0.9f, 0, SeatPos.Z); _pos.Y = HeightAt(_pos.X, _pos.Z); _lastGround = _pos.Y;
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prev.IsKeyDown(key);
            float dt = Math.Min(0.1f, (float)gameTime.ElapsedGameTime.TotalSeconds);

            // Camera-relative movement: W goes away from the camera, A to its left.
            var fwd = new Vector2(-MathF.Sin(Camera.Yaw), -MathF.Cos(Camera.Yaw));
            var right = new Vector2(-fwd.Y, fwd.X);
            var move = Vector2.Zero;
            if (k.IsKeyDown(Keys.W)) move += fwd; if (k.IsKeyDown(Keys.S)) move -= fwd;
            if (k.IsKeyDown(Keys.D)) move += right; if (k.IsKeyDown(Keys.A)) move -= right;

            if (_auto) move = new Vector2(1f, 0f);
            if (Pressed(Keys.F))
            {
                var near = _items.OrderBy(Dist).First();
                if (!_sitting && Dist(near) <= PickupReach && near != _held)
                {
                    if (_held != null) Drop();                                     // swapping: the held item goes down first
                    Take(near); Say($"picked up {near.Id}");
                }
                else if (_sitting) { Stand(); Say("stood up"); }
                else if (Granted("interact.sit")) { Sit(); Say("sat down"); }
                else Say("nothing to use here");
            }
            else if (_sitting && move != Vector2.Zero) { Stand(); }
            if (Pressed(Keys.G) && _held != null) { Say($"dropped {_held.Id}"); Drop(); }

            _moving = false;
            if (!_sitting && move != Vector2.Zero)
            {
                move.Normalize();
                float target = MathF.Atan2(move.X, move.Y);
                float diff = MathHelper.WrapAngle(target - _yaw);
                _yaw += Math.Clamp(diff, -9f * dt, 9f * dt);
                if (MathF.Abs(diff) < 1.2f)
                {
                    _moving = true;
                    var step = move * Speed * dt;
                    // Try the full move, then each axis alone so the hero slides along walls.
                    if (Walkable(_pos.X + step.X, _pos.Z + step.Y, _lastGround)) { _pos.X += step.X; _pos.Z += step.Y; }
                    else if (Walkable(_pos.X + step.X, _pos.Z, _lastGround)) _pos.X += step.X;
                    else if (Walkable(_pos.X, _pos.Z + step.Y, _lastGround)) _pos.Z += step.Y;
                    else _moving = false;
                }
            }
            if (!_sitting)
            {
                float ground = HeightAt(_pos.X, _pos.Z);
                _lastGround = ground;
                _pos.Y += (ground - _pos.Y) * Math.Min(1f, 14f * dt);       // the body eases up or down steps
            }
            _time += dt;
            if ((k.IsKeyDown(Keys.Space) || _autoFire) && _held != null && _held.Gun && _cooldowns.TryUse("weapon.fire", _time)) Fire();
            _prev = k;
            if (_messageTicks > 0) _messageTicks--;
            _osmosis.CharacterPosition = _pos;
            if (_held != null) { _held.Source.X = _pos.X; _held.Source.Y = _pos.Y; _held.Source.Z = _pos.Z; }
            _bridge.Update(_osmosis.Resolved, dt);

            _idle.Enabled = !_moving && !_sitting; _walk.Enabled = _moving && !_sitting; _sit.Enabled = _sitting;
            _anim.Update(dt);
            Camera.Target += (_pos + new Vector3(0, 1.2f, 0) - Camera.Target) * Math.Min(1f, 6f * dt);
        }

        void Say(string text) { _message = text; _messageTicks = 90; }
        float Dist(Item i) => MathF.Sqrt((i.Source.X - _pos.X) * (i.Source.X - _pos.X) + (i.Source.Z - _pos.Z) * (i.Source.Z - _pos.Z));

        void Take(Item it)
        {
            _held = it; it.Source.X = _pos.X; it.Source.Y = _pos.Y; it.Source.Z = _pos.Z; _flags.Remove("handsFree");
        }

        void Drop()
        {
            var it = _held; _held = null;
            float x = _pos.X + MathF.Sin(_yaw) * 0.8f, z = _pos.Z + MathF.Cos(_yaw) * 0.8f;
            if (!Walkable(x, z, _lastGround)) { x = _pos.X; z = _pos.Z; }
            it.Source.X = x; it.Source.Z = z; it.Source.Y = HeightAt(x, z) + 0.1f; _flags.Add("handsFree");
        }

        // A shot: a muzzle flash and a fast tracer along the barrel. The rate comes from the package's cooldown, not from this code.
        void Fire()
        {
            var muzzle = Vector3.Transform(new Vector3(0, 0.5f, _held.Muzzle) * Voxel.SIZE, _heldWorld);
            var dir = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, _heldWorld));
            Particles.Spawn(muzzle, Vector3.Zero, 0.35f, new Color(255, 220, 120), 70, false);
            Particles.Spawn(muzzle, dir * 28f, 0.14f, new Color(255, 245, 190), 450, false);
        }

        // The item's frame while held: a ready position in front of the chest, riding on the spine joint.
        Matrix HeldFrame(Item it, Matrix root)
        {
            _rig.EvaluateJoints(_pose, root, _scratch);
            float f = _armCells / 10f;
            var origin = new Vector3(_shoulderRCells.X * 0.35f, _shoulderRCells.Y - 2f * f, 5f * f) * Voxel.SIZE;
            return Matrix.CreateRotationX(it.Pitch) * Matrix.CreateScale(f) * Matrix.CreateTranslation(origin) * _scratch[_spine];
        }

        Matrix Root => Matrix.CreateScale(Scale) * Matrix.CreateRotationY(_yaw) * Matrix.CreateTranslation(_pos);

        // Plants each foot on the voxel surface beneath it. A foot that would sink is lifted onto the surface with IK; the body drops first
        // if the leg cannot reach.
        void PlantFeet(Matrix root)
        {
            var legs = new[] { (ik: _legL, ankle: _rig.IndexOf("ankleL"), hip: _rig.IndexOf("hipL")), (ik: _legR, ankle: _rig.IndexOf("ankleR"), hip: _rig.IndexOf("hipR")) };
            var targets = new Vector3?[2]; float drop = 0f;
            for (int l = 0; l < 2; l++)
            {
                _rig.EvaluateJoints(_pose, root, _scratch);
                var a = _scratch[legs[l].ankle].Translation;
                float ground = HeightAt(a.X, a.Z) + _ankleRest * Scale;
                if (a.Y >= ground) continue;
                targets[l] = new Vector3(a.X, ground, a.Z);
                drop = Math.Max(drop, legs[l].ik.DropNeeded(_pose, root, targets[l].Value, _scratch));
            }
            if (drop > 0f) _pose.RootTranslation += new Vector3(0, -drop / Scale, 0);
            var inv = Matrix.Invert(root);
            for (int l = 0; l < 2; l++)
            {
                if (targets[l] == null) continue;
                _rig.EvaluateJoints(_pose, root, _scratch);
                var hipLocal = Vector3.Transform(_scratch[legs[l].hip].Translation, inv);
                var pole = Vector3.Transform(hipLocal + new Vector3(0, -0.3f, 3f), root);
                legs[l].ik.Solve(_pose, root, targets[l].Value, pole, 1f, _scratch);
            }
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            var root = Root;
            _anim.Evaluate(_pose);
            if (_sitting)
            {
                // Lower the hips so the pelvis rests on the seat (the legs fold more; the feet are planted below).
                _rig.EvaluateJoints(_pose, root, _scratch);
                float hipsY = _scratch[_rig.IndexOf("hips")].Translation.Y;
                float wanted = _pos.Y + 1.5f * Voxel.SIZE * Scale;
                _pose.RootTranslation += new Vector3(0, (wanted - hipsY) / Scale, 0);
                // The feet rest on the floor below the seat, not on the seat itself: plant against the floor of the plateau.
            }
            PlantFeet(root);
            if (_held != null) _heldWorld = HeldFrame(_held, root);
            _bridge.SolveIk(_pose, root, name =>
            {
                if (_held == null || !_held.Sockets.TryGetValue(name, out var cells)) return null;
                return Vector3.Transform(cells * Voxel.SIZE, _heldWorld);
            }, _scratch);
            _rig.Evaluate(_pose, root, _joints, _parts);
            _batcher.Begin(); _batcher.Add(_rig, _parts);
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Matrix.Identity, Camera.ViewMatrix, Camera.ProjectionMatrix);
            for (int b = 0; b < _batcher.BatchCount; b++)
            {
                var batch = _batcher.Batches[b];
                if (batch.VertexCount == 0) continue;
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, batch.Vertices, 0, batch.VertexCount, batch.Indices, 0, batch.QuadCount * 2);
            }
            foreach (var it in _items)
            {
                Matrix world = it == _held ? Matrix.CreateTranslation(-it.Part.PivotInMesh) * _heldWorld
                    : Matrix.CreateTranslation(-it.Part.PivotInMesh) * Matrix.CreateScale(Scale) * Matrix.CreateRotationY(0.6f) * Matrix.CreateTranslation(it.Source.X, HeightAt(it.Source.X, it.Source.Z) + 0.07f, it.Source.Z);
                VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, it.Part.Vertices, 0, it.Part.VertexCount, it.Part.Indices, 0, it.Part.Indices.Length / 3);
            }
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "W A S D = Move";
            yield return "F = Pick up / swap / sit";
            yield return "G = Drop";
            yield return "SPACE = Fire";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "HERO WORLD (phase 2: items and Osmosis)";
            yield return _sitting ? "sitting (F or move to stand)" : Granted("interact.sit") ? "chair in reach: F to sit" : _moving ? "walking" : "standing";
            yield return _held != null ? $"holding {_held.Id}" : "hands free";
            if (_messageTicks > 0) yield return _message;
            yield return "granted:";
            var res = _osmosis.Resolved.Grants;
            if (res.Count == 0) yield return "  nothing";
            foreach (var g in res) yield return $"  {g.CapabilityId}{(g.Lingering ? " (lingering)" : "")}";
            if (_held != null && _held.Gun)
            {
                float r = _cooldowns.Remaining("weapon.fire", _time);
                yield return r < 0 ? "fire: not granted" : r > 0 ? $"fire: ready in {r:0.00} s" : "fire: ready";
            }
            var tags = _bridge.ActiveTags.ToList();
            if (tags.Count > 0) yield return "animation tags: " + string.Join(", ", tags);
            if (_bridge.UnboundTags.Count > 0) yield return "no art for: " + string.Join(", ", _bridge.UnboundTags);
        }
    }
}
