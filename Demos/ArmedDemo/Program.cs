using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Animation;
using BTTYEngine.Osmosis;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace ArmedDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new ArmedDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// Osmosis meets Animation. Pick up a pistol or a rifle: the package grants weapon.fire, and the animation tags and IK hints it carries (aim_pistol,
    /// grip_r, support_l...) raise the arms and put both hands on the weapon's grips. Drop it and the grant lingers for half a second, then the arms
    /// ease back down. Nothing in the animation code knows about pistols: swap in another package and its tags and sockets do the work. C swaps the
    /// adult for the child, whose arms are shorter, to show the same package fitting another body.
    /// </summary>
    sealed class ArmedDemoGame : DemoGame
    {
        const float Scale = 0.22f;            // rig units to world
        const float FloorY = 0.25f;
        const float Speed = 2.2f;             // world units per second while walking
        const float PickupReach = 1.4f;

        // One body: its rig, animation layers, bindings and the Osmosis bridge.
        sealed class Actor
        {
            public Skeleton Rig; public Animator Anim; public OsmosisAnimationBridge Bridge; public BindingDb Bindings;
            public Matrix[] Joints, Parts, Scratch; public Pose Pose; public AnimLayer Idle, Walk;
            public float ArmCells;                                   // arm length in cells: weapons are scaled to it
            public int Spine, ShoulderR; public Vector3 ShoulderRCells;
        }

        sealed class Weapon
        {
            public string Id; public VoxelPart Part; public SourceInstance Source;
            public Dictionary<string, Vector3> Sockets;               // in cells, relative to the weapon's origin (the right hand's grip)
        }

        OsmosisRuntime _osmosis; OsmosisDb _db;
        readonly HashSet<string> _flags = new HashSet<string>(StringComparer.Ordinal) { "grounded", "handsFree", "standing" };
        readonly List<Actor> _actors = new List<Actor>();
        readonly List<Weapon> _weapons = new List<Weapon>();
        readonly RigBatcher _batcher = new RigBatcher();
        Weapon _held;
        int _who;                                                     // 0 adult, 1 child
        Vector3 _pos = new Vector3(8f, FloorY, 6f);
        float _yaw = 0.25f;                                          // start facing the weapons (and the camera)
        bool _moving;
        KeyboardState _prev;
        string _message = ""; int _messageTicks;
        string _startWith;

        protected override string Title => "BTTYEngine Armed Demo: Osmosis drives the animation";
        protected override Color ClearColor => new Color(150, 195, 235);
        public ArmedDemoGame(string[] args) : base(args) { }

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--child") { _who = 1; return true; }
            if (arg == "--hold") { _startWith = next(); return true; }      // pistol1 or rifle1, picked up at the start (for screenshots)
            return false;
        }

        protected override void InitializeDemo()
        {
            string defs = Path.Combine(AppContext.BaseDirectory, "Defs");
            var packs = OsmosisDb.LoadFromFiles(Path.Combine(defs, "osmosis", "packages.json"));
            if (!packs.Ok) throw new InvalidDataException("Osmosis packages are invalid:\n" + string.Join("\n", packs.Diagnostics));
            _db = packs.Value;
            var rigs = RigDb.LoadFromFiles(Path.Combine(defs, "rigs", "humanoid.json"), Path.Combine(defs, "rigs", "child.json"));
            if (!rigs.Ok) throw new InvalidDataException("Rigs are invalid:\n" + string.Join("\n", rigs.Diagnostics));
            foreach (var id in new[] { "humanoid", "child" }) { rigs.Value.TryRig(id, out var rig); _actors.Add(BuildActor(rig, defs)); }

            World.AmbientColor = new Color(185, 185, 200); World.SunColor = new Color(215, 210, 195);
            for (int x = 0; x < 32; x++) for (int z = 0; z < 32; z++)
            {
                var c = ((x / 2 + z / 2) & 1) == 0 ? new Color(150, 150, 140) : new Color(135, 135, 128);
                World.SetVoxel(x, 0, z, true, 1, VoxelType.Ground, c, c * 0.8f);
            }

            _osmosis = new OsmosisRuntime(_db, Telemetry) { Flags = _flags };
            _osmosis.Contact = src => _held != null && src == _held.Source;       // weapons grant only while held
            Clock.Add(_osmosis);
            // Sockets are in cells from the weapon's origin, which sits at the right hand's grip. Weapons are scaled to the wearer's arm length.
            _weapons.Add(MakeWeapon("pistol1", "weapon.pistol.basic", 6f, 9f, VoxelPart.Box("pistol", 1, 3, 5, new Color(70, 72, 80), new Vector3(0, 2, 0)),
                ("grip_r", new Vector3(0, 0, 0)), ("support_l", new Vector3(0, -0.5f, 1.5f))));
            _weapons.Add(MakeWeapon("rifle1", "weapon.rifle.basic", 10f, 9f, VoxelPart.Box("rifle", 1, 2, 11, new Color(95, 78, 55), new Vector3(0, 1, 2)),
                ("grip_r", new Vector3(0, 0, 0)), ("foregrip_l", new Vector3(0, 0.5f, 4f))));
            foreach (var d in _osmosis.Diagnostics) Telemetry.Event("error", d.ToString());

            if (_startWith != null) { var w = _weapons.FirstOrDefault(x => x.Id == _startWith); if (w != null) Take(w); }
            Camera.ZoomInKey = Keys.Z; Camera.ZoomOutKey = Keys.X;       // W and S walk in this demo
            Camera.Target = new Vector3(8f, 1.3f, 7f); Camera.Distance = _startWith != null ? 6f : 12f; Camera.Yaw = 1.15f; Camera.Pitch = 0.3f;
        }

        Actor BuildActor(Skeleton rig, string defs)
        {
            var clipsLoaded = ClipDb.LoadFromFiles(rig, Path.Combine(defs, "clips", "humanoid.clips.json"));
            if (!clipsLoaded.Ok) throw new InvalidDataException("Clips are invalid:\n" + string.Join("\n", clipsLoaded.Diagnostics));
            var binds = BindingDb.LoadFromFiles(rig, clipsLoaded.Value, Path.Combine(defs, "clips", "humanoid.bindings.json"));
            if (!binds.Ok) throw new InvalidDataException("Bindings are invalid:\n" + string.Join("\n", binds.Diagnostics));
            clipsLoaded.Value.TryClip("idle", out var idle); clipsLoaded.Value.TryClip("walk", out var walk);
            var a = new Animator(rig);
            var idleL = a.Add(new AnimLayer("idle", new ClipSource(idle), LayerMode.Override, null, true) { BlendSeconds = 0.25f });
            var walkL = a.Add(new AnimLayer("walk", new ClipSource(walk), LayerMode.Override, null, false) { BlendSeconds = 0.25f, DrivesPhase = true });
            a.Add(new AnimLayer("breathing", new BreathingModifier(rig), LayerMode.Additive, null, true) { BlendSeconds = 0.25f });
            var bridge = new OsmosisAnimationBridge(a, binds.Value);     // adds its layers above the base motion
            int sh = rig.IndexOf("shoulderR");
            float arm = Math.Abs(rig.Joints[rig.IndexOf("elbowR")].Offset.Y) + Math.Abs(rig.Joints[rig.IndexOf("handR")].Offset.Y);
            return new Actor
            {
                Rig = rig, Anim = a, Bridge = bridge, Bindings = binds.Value, Idle = idleL, Walk = walkL,
                Joints = new Matrix[rig.JointCount], Parts = new Matrix[rig.Parts.Count], Scratch = new Matrix[rig.JointCount], Pose = rig.NewPose(),
                ArmCells = arm / Voxel.SIZE, Spine = rig.IndexOf("spine"), ShoulderR = sh, ShoulderRCells = rig.Joints[sh].Offset / Voxel.SIZE,
            };
        }

        Weapon MakeWeapon(string id, string package, float x, float z, VoxelPart part, params (string, Vector3)[] sockets)
        {
            var src = _osmosis.AddSource(id, package, x, 0.5f, z);
            return new Weapon { Id = id, Part = part, Source = src, Sockets = sockets.ToDictionary(s => s.Item1, s => s.Item2) };
        }

        Actor Me => _actors[_who];

        // The weapon's frame while held: ready position in front of the chest, scaled to the wearer's arms, riding on the spine joint.
        Matrix HeldWorld(Actor me, Matrix root)
        {
            me.Rig.EvaluateJoints(me.Pose, root, me.Scratch);
            float f = me.ArmCells / 10f;                                   // 1 for the adult
            var origin = new Vector3(me.ShoulderRCells.X * 0.35f, me.ShoulderRCells.Y - 2f * f, 5f * f) * Voxel.SIZE;
            return Matrix.CreateScale(f) * Matrix.CreateTranslation(origin) * me.Scratch[me.Spine];
        }

        Matrix Root => Matrix.CreateScale(Scale) * Matrix.CreateRotationY(_yaw) * Matrix.CreateTranslation(_pos);

        void Take(Weapon w)
        {
            if (_held != null) return;
            _held = w; w.Source.X = _pos.X; w.Source.Y = _pos.Y; w.Source.Z = _pos.Z;
            _flags.Remove("handsFree"); _flags.Add("armed");
        }

        void Drop()
        {
            if (_held == null) return;
            var w = _held; _held = null;
            w.Source.X = _pos.X + MathF.Sin(_yaw) * 0.9f; w.Source.Z = _pos.Z + MathF.Cos(_yaw) * 0.9f; w.Source.Y = 0.5f;
            _flags.Remove("armed"); _flags.Add("handsFree");
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prev.IsKeyDown(key);
            float dt = Math.Min(0.1f, (float)gameTime.ElapsedGameTime.TotalSeconds);

            if (k.IsKeyDown(Keys.A)) _yaw += 2.2f * dt;
            if (k.IsKeyDown(Keys.D)) _yaw -= 2.2f * dt;
            float dir = k.IsKeyDown(Keys.W) ? 1f : k.IsKeyDown(Keys.S) ? -0.6f : 0f;
            _moving = dir != 0f;
            if (_moving)
            {
                _pos += new Vector3(MathF.Sin(_yaw), 0, MathF.Cos(_yaw)) * Speed * dir * dt;
                _pos.X = Math.Clamp(_pos.X, 1f, 15f); _pos.Z = Math.Clamp(_pos.Z, 1f, 15f);
            }
            if (Pressed(Keys.F))
            {
                if (_held != null) { _message = "hands full: drop it first (G)"; _messageTicks = 90; }
                else
                {
                    var near = _weapons.OrderBy(w => Dist(w)).First();
                    if (Dist(near) <= PickupReach) { Take(near); _message = $"picked up {near.Id}"; _messageTicks = 90; }
                    else { _message = "nothing within reach"; _messageTicks = 90; }
                }
            }
            if (Pressed(Keys.G)) { if (_held != null) { _message = $"dropped {_held.Id}"; _messageTicks = 90; } Drop(); }
            if (Pressed(Keys.C)) _who = 1 - _who;
            _prev = k;
            if (_messageTicks > 0) _messageTicks--;

            _osmosis.CharacterPosition = _pos;
            if (_held != null) { _held.Source.X = _pos.X; _held.Source.Y = _pos.Y; _held.Source.Z = _pos.Z; }
            foreach (var a in _actors) { a.Idle.Enabled = !_moving; a.Walk.Enabled = _moving; }
            var me = Me;
            me.Bridge.Update(_osmosis.Resolved, dt);
            foreach (var a in _actors) if (a != me) a.Bridge.Update(null, dt);          // the body not in use stands down
            me.Anim.Update(dt);
            Camera.Target = new Vector3(_pos.X, 1.3f, _pos.Z);
        }

        float Dist(Weapon w) => MathF.Sqrt((w.Source.X - _pos.X) * (w.Source.X - _pos.X) + (w.Source.Z - _pos.Z) * (w.Source.Z - _pos.Z));

        protected override void DrawDemo(GameTime gameTime)
        {
            var me = Me; var root = Root;
            me.Anim.Evaluate(me.Pose);
            Matrix heldWorld = _held != null ? HeldWorld(me, root) : Matrix.Identity;
            me.Bridge.SolveIk(me.Pose, root, name =>
            {
                if (_held == null || !_held.Sockets.TryGetValue(name, out var cells)) return null;
                return Vector3.Transform(cells * Voxel.SIZE, heldWorld);
            }, me.Scratch);
            me.Rig.Evaluate(me.Pose, root, me.Joints, me.Parts);

            _batcher.Begin(); _batcher.Add(me.Rig, me.Parts);
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Matrix.Identity, Camera.ViewMatrix, Camera.ProjectionMatrix);
            for (int b = 0; b < _batcher.BatchCount; b++)
            {
                var batch = _batcher.Batches[b];
                if (batch.VertexCount == 0) continue;
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, batch.Vertices, 0, batch.VertexCount, batch.Indices, 0, batch.QuadCount * 2);
            }

            foreach (var w in _weapons)
            {
                Matrix world = w == _held ? Matrix.CreateTranslation(-w.Part.PivotInMesh) * heldWorld
                    : Matrix.CreateTranslation(-w.Part.PivotInMesh) * Matrix.CreateScale(Scale) * Matrix.CreateRotationY(0.6f) * Matrix.CreateTranslation(w.Source.X, FloorY + 0.07f, w.Source.Z);
                VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, w.Part.Vertices, 0, w.Part.VertexCount, w.Part.Indices, 0, w.Part.Indices.Length / 3);
            }
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "W / S = Walk";
            yield return "A / D = Turn";
            yield return "F = Pick up";
            yield return "G = Drop";
            yield return "C = Adult / child";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "OSMOSIS DRIVES THE ANIMATION";
            yield return $"body: {(_who == 0 ? "adult" : "child")}";
            yield return _held != null ? $"holding {_held.Id}" : "hands free (walk to a weapon, F)";
            if (_messageTicks > 0) yield return _message;
            yield return "";
            yield return "granted:";
            var res = _osmosis.Resolved.Grants;
            if (res.Count == 0) yield return "  nothing";
            foreach (var g in res) yield return $"  {g.CapabilityId}{(g.Lingering ? " (lingering)" : "")}";
            yield return "animation tags in use:";
            var tags = Me.Bridge.ActiveTags.ToList();
            if (tags.Count == 0) yield return "  none";
            foreach (var t in tags) yield return $"  {t}";
            if (Me.Bridge.UnboundTags.Count > 0) yield return "no art for: " + string.Join(", ", Me.Bridge.UnboundTags);
            yield return "hands:";
            foreach (var g in Me.Bridge.Goals) yield return $"  {g.Slot}: {(g.Socket ?? "free")} {g.Weight:0.00}";
        }

    }
}
