using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Animation;
using BTTYEngine.Characters;
using BTTYEngine.Defs;
using BTTYEngine.Osmosis;
using BTTYEngine.Projectiles;
using BTTYEngine.Physics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace BottleDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new BottleDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// The bottle slice's own demo: a grey-box shop plaza, the hero walking and running in it, taking a bottle off a planter on the move and throwing it.
    /// The bottle breaks where it hits; whoever it hits staggers, and is dazed after a blow to the head. The hero is simulated on the fixed clock (the later
    /// scripted scene must play the same every time). It opens waiting on the scripted scene (Scene.cs): Enter or pad A plays it, C or pad Start takes control.
    /// </summary>
    sealed class BottleDemoGame : DemoGame, ISimSystem
    {
        const float Scale = 0.22f;                  // rig units to world, as Hero World
        const float Cell = Voxel.SIZE * Scale;      // a prop voxel
        const float BottleLift = 2.5f * Cell, BottleRadius = 0.12f, BottleMass = 0.7f, EnemyMass = 75f, PickupReach = 1.7f;
        // Auto target (for now): a throw goes to the figure's head when it is this near and roughly where the hero faces or the player points.
        const float AutoRange = 60f, AutoCone = 1.3f;      // the range covers the whole plaza
        // The standing figure's body, so thrown things strike it.
        // The enemy is a little shorter than the hero.
        const float DummySize = 0.91f, DummyScale = Scale * DummySize;
        const float DummyRadius = 0.36f * DummySize, DummyHalf = 1.08f * DummySize;

        sealed class Bottle
        {
            public string Id; public Vector3 Home, Position; public float Spin, Heading, Age, Still;
            public bool Held, Flying, Broken; public Vector3 Velocity; public float Side = 1f /* which hand has it */; public PhysicsBody Body; public SourceInstance Source;
        }

        enum Mode : byte { Free, Waiting, Playing, Done }
        Mode _mode;
        readonly Scene _scene = new Scene();
        bool _sceneFlag, _playKey;

        CharacterFigure _figure;
        // The hero's pistol, in the left hand; the right takes and throws. And the enemy taken as a shield.
        VoxelPart _pistolPart;
        // The archer on the far slab, their bow (a package) and the arrows.
        VoxelPart _arrowPart, _bowPart, _stringPart;
        CharacterFigure _archer;
        CharacterController _archerBody;
        readonly BowAction _bow = new BowAction();
        OsmosisRuntime _archerOsmosis;
        SourceInstance _bowSource;
        Matrix _bowWorld, _nockedWorld;
        int _archerTarget;
        bool _enemyDead;
        StrikeDef _arrowStrike;
        const float ArrowMass = 0.06f;
        ArrowPool _arrows;
        int _heroTarget, _enemyTarget, _arrowAt = -1;
        bool _shoot, _shootKey;
        // The hero's own bow, on their back and not yet used. And the beat's sounds (none in scripted headless runs).
        Matrix _backBowWorld;
        Sounds _sounds;
        Matrix _pistolWorld;
        readonly ShieldHold _shield = new ShieldHold();
        readonly DirectionalGait _gait = new DirectionalGait();        // legs for walking one way while facing another
        // The enemy. Standing it is posed and reacts to blows; slack (K) it is eleven physics bodies read back into the same rig.
        static readonly Vector3 DummyFeet = new Vector3(24.5f, 0f, 33f);
        CharacterFigure _dummy;
        Ragdoll _doll;
        Matrix _dummyRoot;
        Matrix[] _dummyBefore;
        bool _knock, _knockKey;
        PhysicsBody _dummyBody;
        CharacterController _enemy;
        readonly HitReaction _react = new HitReaction();
        StrikeDef _strike;
        MaterialDef _glass;
        ShardBurst _shards;
        VoxelPart _shardPart;
        string _lastHit = "";
        bool _autoTarget = true, _autoKey;
        int _knockAt = -1, _stopAt = int.MaxValue;
        VoxelCharacterTerrain _terrain;
        CharacterController _body;
        readonly ReachAction _reach = new ReachAction();
        readonly MovingPickup _grab = new MovingPickup();
        readonly ThrowAction _throw = new ThrowAction();
        VoxelPhysics _physics;
        OsmosisRuntime _osmosis;
        // The enemy carries its type's package, which says what can be done to it.
        SourceInstance _enemySource;
        readonly HashSet<string> _heroFlags = new HashSet<string>(StringComparer.Ordinal);
        VoxelPart _bottlePart;
        readonly List<Bottle> _bottles = new List<Bottle>();
        Bottle _held, _pickItem, _grabItem;
        Matrix _grabLocal, _heldWorld;
        Vector3? _throwTarget;
        Func<float, float, float> _heightAt;
        Func<string, Vector3?> _socket;

        // Input is read once a frame and used by the next fixed step; a press is remembered until a step has seen it.
        DeviceState _before;
        CharacterIntent _intent;
        Vector3? _pointed;
        int _step;

        // Scripted runs (screenshots and numbers).
        Vector2 _walk; bool _run, _stats, _cold; float[] _cam; int _pressFAt = -1, _throwAt = -1; Vector3? _aimAt; Vector3 _start = new Vector3(23.15f, 0f, 20f);
        readonly Stopwatch _frameWatch = new Stopwatch(); double _frameTotal; int _frames; long _loadMs;

        public BottleDemoGame(string[] args) : base(args) { }

        protected override string Title => "BTTYEngine Bottle Demo";
        protected override Color ClearColor => new Color(66, 82, 112);          // dusk
        protected override VoxelWorld CreateWorld() => new VoxelWorld(6, 3, 4);

        protected override bool HandleArg(string arg, Func<string> next)
        {
            float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
            switch (arg)
            {
                case "--walk": { var p = next().Split(','); _walk = new Vector2(F(p[0]), F(p[1])); return true; }
                case "--run": _run = true; return true;
                case "--at": { var p = next().Split(','); _start = new Vector3(F(p[0]), 0f, F(p[1])); return true; }
                case "--aim": { var p = next().Split(','); _aimAt = new Vector3(F(p[0]), 0f, F(p[1])); return true; }
                case "--press-f-at": _pressFAt = int.Parse(next()); return true;
                case "--throw-at": _throwAt = int.Parse(next()); return true;
                case "--stats": _stats = true; return true;
                case "--no-warmup": _cold = true; return true;
                case "--scene": _sceneFlag = true; return true;              // play the scripted scene
                case "--knock-at": _knockAt = int.Parse(next()); return true;
                case "--arrow-at": _arrowAt = int.Parse(next()); return true;      // shoot at this step
                case "--stop-at": _stopAt = int.Parse(next()); return true;      // stop walking at this step
                case "--cam": { var p = next().Split(','); _cam = Array.ConvertAll(p, F); return true; }     // yaw,pitch,distance,x,z,y
                default: return false;
            }
        }

        protected override void InitializeDemo()
        {
            var watch = Stopwatch.StartNew();
            string defs = Path.Combine(AppContext.BaseDirectory, "Defs");
            var definitions = DefinitionDb.LoadFromFiles(Directory.GetFiles(defs, "*.json").OrderBy(f => f, StringComparer.Ordinal).ToArray());
            if (definitions.Value == null) throw new InvalidDataException("Definitions are invalid:\n" + string.Join("\n", definitions.Diagnostics));
            byte Material(string name) => definitions.Value.TryMaterial(name, out var m) ? m.Id : (byte)0;

            var rigs = RigDb.LoadFromFiles(Path.Combine(defs, "rigs", "humanoid.json"));
            if (!rigs.Ok) throw new InvalidDataException("Rigs are invalid:\n" + string.Join("\n", rigs.Diagnostics));
            rigs.Value.TryRig("humanoid", out var rig);
            var clips = ClipDb.LoadFromFiles(rig, Path.Combine(defs, "clips", "humanoid.clips.json"));
            if (!clips.Ok) throw new InvalidDataException("Clips are invalid:\n" + string.Join("\n", clips.Diagnostics));
            var binds = BindingDb.LoadFromFiles(rig, clips.Value, Path.Combine(defs, "clips", "humanoid.bindings.json"));
            if (!binds.Ok) throw new InvalidDataException("Bindings are invalid:\n" + string.Join("\n", binds.Diagnostics));
            _figure = new CharacterFigure(rig, clips.Value, binds.Value, Scale);
            _dummy = new CharacterFigure(rig, clips.Value, binds.Value, DummyScale);
            _dummyBefore = new Matrix[rig.JointCount];

            if (!definitions.Value.TryStrike("bottle", out _strike) || !definitions.Value.TryMaterial("glass", out _glass))
                throw new InvalidDataException("The bottle needs the 'bottle' strike and the 'glass' material.");

            World.AmbientColor = new Color(146, 158, 192); World.SunColor = new Color(140, 146, 168);
            Plaza.Build(World, Material("stone"), Material("leaves"));
            _terrain = new VoxelCharacterTerrain(World) { OverheadMaterial = Material("leaves") };
            _body = new CharacterController(_terrain) { Handedness = Handedness.Right };      // the left hand has the pistol
            _body.Place(_start.X, _start.Z, 0f);                                // facing north, up the plaza
            _heightAt = _terrain.HeightAt;
            _socket = name => _held != null && _held.Side > 0f && name == "grip_r" ? _heldWorld.Translation : null;

            var packages = OsmosisDb.LoadFromFiles(Path.Combine(defs, "osmosis", "packages.json"));
            if (!packages.Ok) throw new InvalidDataException("Osmosis packages are invalid:\n" + string.Join("\n", packages.Diagnostics));
            _osmosis = new OsmosisRuntime(packages.Value, Telemetry) { Contact = s => _held != null && s == _held.Source, Flags = _heroFlags };
            if (packages.Value.TryPackage("reaction.blast", out var reaction)) _react.Stumble.Apply(reaction.Params);      // the blast's stumble tuning
            _bottlePart = DemoProps.Bottle();
            _shardPart = DemoProps.Shard();
            _pistolPart = DemoProps.Pistol();
            _arrowPart = DemoProps.Arrow();
            _bowPart = DemoProps.Bow();
            _stringPart = DemoProps.BowString();
            _arrows = new ArrowPool(World);
            _heroTarget = _arrows.AddTarget(_figure.Rig, _figure.Joints, _figure.Parts);
            _enemyTarget = _arrows.AddTarget(_dummy.Rig, _dummy.Joints, _dummy.Parts);
            _archer = new CharacterFigure(rig, clips.Value, binds.Value, Scale);
            _archerTarget = _arrows.AddTarget(_archer.Rig, _archer.Joints, _archer.Parts);
            _archerBody = new CharacterController(_terrain);
            _archerBody.Place(Scene.ArcherSpot.X, Scene.ArcherSpot.Z, MathF.PI);
            if (!_sceneFlag && _arrowAt < 0) _sounds = new Sounds(Content);
            for (int i = 0; i < Plaza.BottleSpots.Length; i++)
            {
                var (x, z) = Plaza.BottleSpots[i];
                var home = new Vector3(x * Voxel.SIZE, _terrain.HeightAt(x * Voxel.SIZE, z * Voxel.SIZE) + BottleLift, z * Voxel.SIZE);
                var bottle = new Bottle { Id = "bottle" + (i + 1), Home = home, Position = home };
                bottle.Source = _osmosis.AddSource(bottle.Id, "item.bottle.glass", home.X, home.Y, home.Z);
                _bottles.Add(bottle);
            }
            if (_aimAt.HasValue) _aimAt = new Vector3(_aimAt.Value.X, _terrain.HeightAt(_aimAt.Value.X, _aimAt.Value.Z), _aimAt.Value.Z);

            // First time compiling is done now, not at the first bottle or the first fall.
            if (!_cold)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                PhysicsWarmup.Run(definitions.Value, _dummy.Rig, DummyScale);
                if (_stats) Console.WriteLine($"warm up {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            }
            _physics = new VoxelPhysics(World, definitions.Value, null, Telemetry);
            _enemySource = _osmosis.AddSource("enemy1", "character.zombie", DummyFeet.X, DummyFeet.Y, DummyFeet.Z);
            // The archer's own knowledge: what they hold says what they can do.
            _archerOsmosis = new OsmosisRuntime(packages.Value) { Contact = s => true };
            _bowSource = _archerOsmosis.AddSource("bow1", "weapon.bow.basic", _archerBody.Position.X, _archerBody.Position.Y, _archerBody.Position.Z);
            _archerOsmosis.CharacterPosition = _archerBody.Position;
            definitions.Value.TryStrike("arrow", out _arrowStrike);
            Clock.Add(_osmosis);
            Clock.Add(this);            // the hero decides, then the physics moves what was thrown
            Clock.Add(_physics);

            _shards = new ShardBurst(_physics);
            _enemy = new CharacterController(_terrain);
            StandEnemyUp();
            Camera.ZoomInKey = Keys.Z; Camera.ZoomOutKey = Keys.X;      // W and S walk
            if (_cam != null) { Camera.Yaw = _cam[0]; Camera.Pitch = _cam[1]; Camera.Distance = _cam[2]; Camera.Target = new Vector3(_cam[3], _cam[5], _cam[4]); }
            else { Camera.Yaw = MathF.PI; Camera.Pitch = 0.22f; Camera.Distance = 8f; Camera.Target = _body.Position + new Vector3(0f, 2f, 0f); }
            _before = DeviceState.Capture();
            PoseHero(0f);
            StandDummy(0f);
            HoldPose();
            // Played by hand it opens on the scene's first shot, waiting. Scripted runs start free unless they ask for the scene.
            if (_sceneFlag || !IsScripted)
            {
                RestartScene();
                if (_sceneFlag) { _mode = Mode.Playing; HudVisible = false; }
                else { _mode = Mode.Waiting; Paused = true; }        // the clock stands still, so it always starts from the same state
                if (_cam == null) _scene.Aim(Camera, _body.Position, _body.Yaw, _enemy.Position, _archerBody.Position, World);
            }
            _loadMs = watch.ElapsedMilliseconds;
        }

        // ---------------------------------------------------------------- input (once a frame)

        protected override void UpdateDemo(GameTime gameTime)
        {
            var now = DeviceState.Capture();
            var read = HeroControls.Read(now, _before, Camera.Yaw);
            _before = now;
            if (IsScripted)
            {
                read = default;
                read.Move = _walk; read.Steering = false; read.Run = _run;
                if (_aimAt.HasValue) { read.Aim = AimKind.Point; read.AimPoint = _aimAt.Value; }
            }
            else
            {
                var keys = Keyboard.GetState();
                bool play = keys.IsKeyDown(Keys.Enter) || now.Pad.IsButtonDown(Buttons.A);
                if (play && !_playKey && _mode != Mode.Playing)
                {
                    if (_mode != Mode.Waiting) RestartScene();
                    _mode = Mode.Playing; Paused = false; HudVisible = false; _intent = read = default;
                }
                _playKey = play;
                if (_mode != Mode.Free && (keys.IsKeyDown(Keys.C) || now.Pad.IsButtonDown(Buttons.Start)))
                {
                    _mode = Mode.Free; Paused = false; HudVisible = true; _intent = read = default;
                    // Played by hand the archer is out where they can be seen.
                    _archerBody.Place(Scene.ArcherSpot.X, Scene.ArcherSpot.Z, MathF.PI);
                    Camera.Pitch = 0.22f; Camera.Distance = 8f;
                }
                if (_mode == Mode.Free && keys.IsKeyDown(Keys.Back)) { ResetBottles(); _shards.Clear(); _doll?.Remove(); _doll = null; _lastHit = ""; StandEnemyUp(); }
                if ((keys.IsKeyDown(Keys.K) && !_knockKey) || (now.Pad.Buttons.Y == ButtonState.Pressed && !_knockKey)) _knock = _mode == Mode.Free || _mode == Mode.Done;
                _knockKey = keys.IsKeyDown(Keys.K) || now.Pad.Buttons.Y == ButtonState.Pressed;
                bool shoot = keys.IsKeyDown(Keys.B) || now.Pad.IsButtonDown(Buttons.RightShoulder);
                if (shoot && !_shootKey) _shoot = _mode == Mode.Free || _mode == Mode.Done;
                _shootKey = shoot;
                if (keys.IsKeyDown(Keys.V) && !_autoKey) _autoTarget = !_autoTarget;
                _autoKey = keys.IsKeyDown(Keys.V);
            }
            // Keep presses that no step has seen yet.
            read.InteractPressed |= _intent.InteractPressed;
            read.ThrowPressed |= _intent.ThrowPressed;
            read.DropPressed |= _intent.DropPressed;
            _intent = read;

            _pointed = null;
            if (read.Aim == AimKind.Point) _pointed = read.AimPoint;
            else if (read.Aim == AimKind.Stick) _pointed = Aiming.Stick(_body.Position, read.AimStick, _terrain);
            else if (read.Aim == AimKind.Pointer && GraphicsDevice.Viewport.Bounds.Contains(now.Mouse.Position)
                     && Aiming.PickGround(World, GraphicsDevice.Viewport, Camera, now.Mouse, _terrain.OverheadMaterial, out var hit)) _pointed = hit;

            _sounds?.Update(Camera.Position, Camera.Target);
            if (_cam == null && _mode != Mode.Free) _scene.Aim(Camera, _body.Position, _body.Yaw, _enemy.Position, _archerBody.Position, World);
            else if (_cam == null)
                Camera.Target += (_body.Position + new Vector3(0f, 2f, 0f) - Camera.Target) * Math.Min(1f, 6f * (float)gameTime.ElapsedGameTime.TotalSeconds);
        }

        // ---------------------------------------------------------------- the hero (fixed step)

        string ISimSystem.Name => "demo.hero";
        int ISimSystem.Divisor => 2;            // 60 Hz, with the physics

        void ISimSystem.Step(in SimStep step)
        {
            const float dt = 1f / 60f;
            ReadHits();            // from the physics step before this one
            var intent = _intent;
            if (_mode == Mode.Playing)
            {
                // Only the script speaks: nothing a hand, the mouse or a setting does can change how the scene goes.
                _scene.Cues.Advance();
                intent = _scene.Hero.Read(_body.Position);
                _pointed = null; _autoTarget = true;
                if (_scene.Cues.Finished) { _mode = Mode.Done; HudVisible = true; }
            }
            else if (_mode == Mode.Done) intent = new CharacterIntent { DropPressed = intent.DropPressed };      // the shield can still be let go
            _intent.InteractPressed = _intent.ThrowPressed = _intent.DropPressed = false;
            if (_step >= _stopAt) intent.Move = Vector2.Zero;
            if (_step == _pressFAt) intent.InteractPressed = true;
            if (_step == _throwAt) intent.ThrowPressed = true;
            _step++;

            if (intent.InteractPressed && !_grab.Busy && !_throw.Busy && !_shield.Busy && _reach.Pick == PickPhase.None) { if (!TryShield()) BeginPickUp(); }       // a person on offer comes first
            if (intent.DropPressed && _shield.Busy) Shove();
            var move = intent.Move;
            UpdateGrab(dt, move);
            if (_reach.Pick != PickPhase.None)
            {
                var happened = _reach.UpdatePick(dt, _body, ReachFor(_pickItem), intent.Steering || _pickItem.Flying, ref move);
                if (happened == ReachEvent.Take) { LetGo(); Take(_pickItem, _reach.Side != 0f ? _reach.Side : 1f); }
                if (_reach.Picking) move = Vector2.Zero;
            }
            UpdateThrow(dt, intent, out var face);

            bool stooping = _grab.State == MovingPickupState.Closing && _grab.Crouch > 0.25f;
            // With a shield the walk is the hold's: slow, and facing the mouse or stick if there is one (only a player's, never the script's).
            if (_shield.Busy) _body.Walk(_shield.Steer(_body, move, _mode == Mode.Free ? _pointed : _scene.Face, dt), dt);
            else _body.Walk(new CharacterMove
            {
                Direction = move, Run = intent.Run && !_reach.Picking && !stooping,
                SlowWeight = _grab.Slow, SlowTo = _body.WalkSpeed * _grab.CrouchSpeedShare, AimAt = face,
            }, dt);
            _body.Settle(false, dt);
            if (_doll == null) _shield.Update(dt, _body, _enemy);

            if (_held != null) { _held.Source.X = _body.Position.X; _held.Source.Y = _body.Position.Y; _held.Source.Z = _body.Position.Z; }
            _osmosis.CharacterPosition = _body.Position;
            TellOsmosis();
            PoseHero(dt);
            UpdateFlying(dt);
            if (_knock || _step == _knockAt) { _knock = false; Knock(); }
            _shards.Update(dt);
            if (_doll == null) { MoveEnemy(dt); StandDummy(dt); }
            else { _doll.ReadPose(_dummy.Pose, ref _dummyRoot); _dummy.Rig.Evaluate(_dummy.Pose, _dummyRoot, _dummy.Joints, _dummy.Parts); }
            HoldPose();        // always: it also puts the pistol in the hand
            UpdateArcher(dt, step);
            UpdateArrows(dt);   // after the bodies are posed for this step
        }

        // ---------------------------------------------------------------- the figure to knock down

        // Everything back to how the scene begins. A fresh start of the demo plays it exactly the same; a replay may differ in small ways.
        void RestartScene()
        {
            ResetBottles(); _shards.Clear(); _doll?.Remove(); _doll = null; _lastHit = ""; _knock = false;
            _scene.Restart(); _step = 0; _throwTarget = null; _intent = default; _autoTarget = true;
            _body.Place(Scene.HeroStart.X, Scene.HeroStart.Z, 0f);
            _react.Reset(); _shield.Release(); _gait.Reset(); _arrows.Clear(); _shoot = false; _enemyDead = false; _bow.Reset();
            _archerBody.Place(Scene.ArcherHidden.X, Scene.ArcherHidden.Z, MathF.PI);
            _enemy.Place(Scene.EnemyStart.X, Scene.EnemyStart.Z, MathF.PI);
            SolidDummy(true);
            PoseHero(0f); StandDummy(0f); HoldPose();
        }

        // Where everyone and everything ended up, to compare two runs of the scene (--hash).
        protected override ulong StateHash()
        {
            ulong h = _physics.StateHash();
            void Mix(float v) => h = (h ^ (uint)BitConverter.SingleToInt32Bits(v)) * 1099511628211UL;
            foreach (var joints in new[] { _figure.Joints, _dummy.Joints, _archer.Joints })
                foreach (var m in joints) { Mix(m.M11); Mix(m.M12); Mix(m.M13); Mix(m.M21); Mix(m.M22); Mix(m.M23); Mix(m.M41); Mix(m.M42); Mix(m.M43); }
            for (int i = 0; i < _arrows.Capacity; i++)
                if (_arrows.State(i) != ArrowState.None) { var at = _arrows.Frame(i).Translation; Mix(at.X); Mix(at.Y); Mix(at.Z); }
            Mix(_enemyDead ? 1f : 0f);
            foreach (var b in _bottles) { Mix(b.Position.X); Mix(b.Position.Y); Mix(b.Position.Z); Mix(b.Broken ? 1f : 0f); }
            return h;
        }

        // At the captive's chest, just under the arm that holds them; otherwise at the middle of the enemy.
        Vector3 ArcherMark() => _shield.Busy ? _shield.ChestPoint(_body, _dummy, _dummy.Joints) - new Vector3(0f, 0.4f, 0f)
            : _dummy.Joints[_dummy.Spine].Translation + new Vector3(0f, 0.3f, 0f);

        // The ground a step in front of the captive, towards where the archer will be.
        Vector3 WarningMark()
        {
            var feet = _enemy.Position;
            var at = feet + Vector3.Normalize((Scene.ArcherSpot - feet) * new Vector3(1f, 0f, 1f)) * 0.8f;
            at.Y = _heightAt(at.X, at.Z);
            return at;
        }

        void UpdateArcher(float dt, in SimStep step)
        {
            _archerOsmosis.Step(step);
            var asked = _mode == Mode.Playing ? _scene.Archer.Read(_archerBody.Position) : default;
            if (_scene.Sound != null) { _sounds?.Play(_scene.Sound, _archerBody.Position + new Vector3(0f, 2f, 0f)); _scene.Sound = null; }
            if (!_bow.Busy && !_archerBody.Moving && asked.Move == Vector2.Zero) _archerBody.TurnTowards(MathF.PI, 4f, dt);
            // Only what their bow's package grants, and tuned by it.
            bool armed = _archerOsmosis.Resolved.Has("weapon.fire");
            if (armed) _bow.Configure(_bowSource.Package.Params);
            if (_shoot || _step == _arrowAt) { _shoot = false; if (armed) _bow.Start(); }
            if (_scene.Draw) { _scene.Draw = false; if (armed && _bow.Start()) _bow.Hold = true; }
            if (_scene.Loose) { _scene.Loose = false; _bow.Hold = false; }
            // The first arrow of the scene comes from where nobody can be seen yet.
            if (_scene.Ambush)
            {
                _scene.Ambush = false;
                var hidden = Scene.ArcherSpot + new Vector3(0f, _heightAt(Scene.ArcherSpot.X, Scene.ArcherSpot.Z) + 2.4f, 0f);
                if (armed) Loosed(hidden, WarningMark(), dt);
            }
            // With the bow drawn they step out holding the aim.
            var move = new CharacterMove { Direction = asked.Move };
            if (_bow.Busy)
            {
                float stand = _bow.StandYaw(_archerBody.Position, ArcherMark());
                move.AimAt = _archerBody.Position + new Vector3(MathF.Sin(stand), 0f, MathF.Cos(stand)) * 1000f;
            }
            _archerBody.Walk(move, dt);
            _bowSource.X = _archerBody.Position.X; _bowSource.Y = _archerBody.Position.Y; _bowSource.Z = _archerBody.Position.Z;
            _archerOsmosis.CharacterPosition = _archerBody.Position;
            bool loosed = _bow.Update(dt);
            var mark = ArcherMark();
            if (_bow.Busy) _archerBody.TurnTowards(_bow.StandYaw(_archerBody.Position, mark), 5f, dt);
            _archerBody.Settle(false, dt);
            PoseArcher(dt, mark);
            if (!loosed) return;
            Loosed(_bowWorld.Translation, mark, dt);
        }

        void Loosed(Vector3 from, Vector3 mark, float dt)
        {
            _arrows.Shoot(from, _arrows.Aim(from, mark, _bow.ArrowSpeed, dt), _archerTarget);
            _sounds?.Play("twang", from);
            if (_stats) Console.WriteLine($"arrow shot step {_step} at {mark.X:0.00},{mark.Y:0.00},{mark.Z:0.00}");
        }

        void PoseArcher(float dt, Vector3 mark)
        {
            var f = _archer;
            var root = f.Root(_archerBody.Position, _archerBody.Yaw);
            bool walking = _archerBody.Moving;
            f.Idle.Enabled = !walking; f.Walk.Enabled = walking;
            f.Anim.Update(dt);
            f.Anim.Evaluate(f.Pose);
            _bow.ApplyBody(f);
            f.PlantFeet(root, _heightAt);
            _bow.ApplyArms(f, root, _archerBody, mark);
            f.Rig.Evaluate(f.Pose, root, f.Joints, f.Parts);
            var hand = f.Joints[f.Rig.IndexOf("handL")].Translation;
            var aim = _bow.Busy ? Vector3.Normalize(Vector3.Lerp(_archerBody.Forward, Vector3.Normalize(mark - hand), _bow.Raise)) : _archerBody.Forward;
            _bowWorld = Matrix.CreateWorld(hand, -aim, Vector3.Up);
            // The arrow on the string, its flights at the drawing hand.
            var nock = f.Joints[f.Rig.IndexOf("handR")].Translation;
            _nockedWorld = Matrix.CreateWorld(nock + aim * 1.05f, -aim, Vector3.Up);
        }

        // The stave, and its string behind it; the place is the grip's.
        void DrawBow(in Matrix grip)
        {
            DrawPart(_bowPart, Matrix.CreateTranslation(-_bowPart.PivotInMesh) * grip);
            DrawPart(_stringPart, Matrix.CreateTranslation(-_stringPart.PivotInMesh) * Matrix.CreateScale(0.25f, 1f, 0.25f)
                * Matrix.CreateTranslation(0f, 0f, -DemoProps.BowBrace) * grip);
        }

        void UpdateArrows(float dt)
        {
            _arrows.Update(dt);
            for (int i = 0; i < _arrows.HitCount; i++)
            {
                var hit = _arrows.Hit(i);
                string what = hit.Where == ArrowState.InTerrain ? "the world" : hit.Target == _heroTarget ? "the hero" : hit.Target == _enemyTarget ? "the enemy" : "the archer";
                string joint = hit.Where == ArrowState.InBody ? (hit.Target == _heroTarget ? _figure : _dummy).Rig.Joints[hit.Joint].Name : "";
                _lastHit = $"Arrow in {what} {joint}";
                if (_stats) Console.WriteLine($"arrow hit step {_step} {what} {joint} at {hit.Point.X:0.00},{hit.Point.Y:0.00},{hit.Point.Z:0.00} speed {hit.Velocity.Length():0.0}");
                _sounds?.Play("thud", hit.Point);
                if (hit.Where == ArrowState.InBody && hit.Target == _enemyTarget) ArrowStrikes(hit);
            }
        }

        // What the arrow does to the enemy is the "arrow" strike's business. (A hit on the hero is only reported: they have no health yet.)
        void ArrowStrikes(in ArrowHit hit)
        {
            if (_enemyDead) return;
            var region = HitResponse.RegionOfJoint(_dummy.Rig, hit.Joint);
            if (!HitResponse.Resolve(_arrowStrike, region, ArrowMass * hit.Velocity.Length(), hit.Velocity, EnemyMass, out var knock, out float stun)) return;
            bool kill = _arrowStrike.For(region).Kill;
            if (_stats) Console.WriteLine($"arrow strike step {_step} {region} kill {kill}");
            if (kill)
            {
                _enemyDead = true; _react.Reset(); _scene.Enemy.Stop();
                _lastHit = _shield.Busy ? "The shield is dead (G shoves them away)" : "The arrow killed them";
                if (_shield.Busy) _shield.Kill();
                else Knock(hit.Velocity);
            }
            else if (!_shield.Busy && _doll == null) _react.Hit(knock, stun, Vector3.Dot(hit.Point - _enemy.Position, _enemy.Right));
        }

        // Where the enemy is and what state both are in, for the next resolve.
        void TellOsmosis()
        {
            _enemySource.X = _enemy.Position.X; _enemySource.Y = _enemy.Position.Y; _enemySource.Z = _enemy.Position.Z;
            _enemySource.SetFlag("stunned", _doll == null && _react.Stunned);
            _enemySource.SetFlag("held", _shield.Busy);
            _enemySource.SetFlag("dead", _enemyDead);
            if (_held == null && !_grab.Busy && _reach.Pick == PickPhase.None) _heroFlags.Add("offHandFree"); else _heroFlags.Remove("offHandFree");
        }

        // The shield, if the enemy's package offers it just now.
        bool TryShield()
        {
            bool offered = false;
            foreach (var grant in _osmosis.Resolved.Grants)
                if (grant.CapabilityId == "interact.shield" && grant.SourceId == _enemySource.SourceId) offered = true;
            // Checked again here: the grants are a few steps old.
            if (!offered || _doll != null || _held != null) return false;
            _shield.Configure(_enemySource.Package.Params);
            if (!_shield.Start(_body, _enemy)) return false;
            _react.Reset(); _scene.Enemy.Stop();
            _lastHit = "Taken as a shield (G lets go)";
            if (_stats) Console.WriteLine($"shield step {_step}");
            return true;
        }

        // Letting go: a shove, and they stumble away.
        void Shove()
        {
            if (_shield.CaptiveDead) { Knock(_body.Forward); _lastHit = "Shoved the body away"; return; }
            _shield.Release();
            _react.Hit(_body.Forward * 3.2f, 1.2f);
            _lastHit = "Shoved away";
        }

        // The holder's arms go where the captive has ended up this step, so this comes after both are posed.
        void HoldPose()
        {
            var f = _figure;
            var root = f.Root(_body.Position, _body.Yaw);
            if (_shield.Busy)
            {
                _shield.ApplyHolderArms(f, root, _body, _dummy, _dummy.Joints);
                f.Rig.Evaluate(f.Pose, root, f.Joints, f.Parts);
            }
            _backBowWorld = Matrix.CreateScale(0.8f) * Matrix.CreateRotationY(MathF.PI / 2f) * Matrix.CreateRotationZ(0.6f)
                * Matrix.CreateTranslation(0.5f, 3.4f, -1.9f) * f.Joints[f.Spine];
            // The hand joint is the tip of the arm: the grip sits just back from it, inside the fist.
            var tip = f.Joints[f.Rig.IndexOf("handL")];
            var hand = tip.Translation - Vector3.Normalize(tip.Down) * 0.1f;
            // Carried pointing ahead and down, a little out to clear the leg.
            var aim = _body.Forward - _body.Right * 0.12f + new Vector3(0f, -0.35f, 0f);
            if (_shield.Busy)
            {
                _shield.GunPoint(_body, _dummy, _dummy.Joints, out var atHead);
                aim = Vector3.Lerp(aim, atHead, _shield.Weight);
            }
            _pistolWorld = Matrix.CreateScale(Scale * 1.25f) * Matrix.CreateWorld(Vector3.Zero, -Vector3.Normalize(aim), Vector3.Up) * Matrix.CreateTranslation(hand);
        }

        void StandEnemyUp()
        {
            _react.Reset(); _shield.Release(); _arrows.Clear(); _enemyDead = false; _bow.Reset();
            _enemy.Place(DummyFeet.X, DummyFeet.Z, MathF.PI);                   // facing the south end of the plaza
            SolidDummy(true);
        }

        // Carried by the stumble, never through walls; its capsule goes with it.
        void MoveEnemy(float dt)
        {
            if (_react.Active)
            {
                _enemy.Carry(_react.Velocity * dt, Voxel.SIZE);
                _react.Update(dt);
            }
            var asked = _mode == Mode.Playing ? _scene.Enemy.Read(_enemy.Position) : default;
            if (_react.Active) { _scene.Enemy.Stop(); asked = default; }            // the blow ends the rush
            if (_shield.Busy) asked = default;
            _enemy.Walk(new CharacterMove { Direction = asked.Move, Run = asked.Run }, dt);
            _enemy.Settle(false, dt);
            if (_physics.IsAlive(_dummyBody)) _physics.SetPose(_dummyBody, CapsuleMiddle(), Quaternion.Identity);
        }

        Vector3 CapsuleMiddle() => _enemy.Position + new Vector3(0f, DummyRadius + DummyHalf, 0f);

        // Idling, with whatever the last blow adds. Keeps last step's joints, for the speeds a ragdoll starts with.
        void StandDummy(float dt)
        {
            var f = _dummy;
            Array.Copy(f.Joints, _dummyBefore, f.Joints.Length);
            _dummyRoot = f.Root(_enemy.Position, _enemy.Yaw);
            bool held = _shield.Busy;      // a captive's feet go where their holder takes them
            bool walking = held ? _shield.Moving && !_shield.CaptiveDead : _enemy.Moving && !_react.Active;
            f.Idle.Enabled = !walking; f.Walk.Enabled = walking;
            f.Walk.TimeScale = (held ? _gait.Direction * _shield.Pace : _enemy.Run.Scale) / DummySize;       // shorter legs, quicker steps
            f.Anim.Update(dt);
            f.Anim.Evaluate(f.Pose);
            _react.ApplyBody(f, _enemy.Yaw);
            if (held && !_shield.CaptiveDead) _gait.Apply(f.Pose, f.Rig.IndexOf("hips"), f.Spine);
            _shield.ApplyCaptiveBody(f);
            _enemy.Run.Apply(f.Pose, f.Spine, f.Rig.IndexOf("elbowL"), f.Rig.IndexOf("elbowR"), true);
            _enemy.Run.Swing(f.Pose, f.Rig.IndexOf("shoulderL"), f.Rig.IndexOf("shoulderR"));
            f.PlantFeet(_dummyRoot, _heightAt);
            if (walking && !held) f.ToesFirstLanding(_dummyRoot, _heightAt, _enemy.Velocity);
            _react.ApplyLegs(f, _dummyRoot, _heightAt, dt);
            _shield.ApplyCaptiveFeet(f, _dummyRoot, _heightAt);
            _react.ApplyArms(f, _dummyRoot);
            _shield.ApplyCaptiveArms(f, _dummyRoot, _enemy, _body);
            f.Rig.Evaluate(f.Pose, _dummyRoot, f.Joints, f.Parts);
        }

        // Standing, the enemy is one kinematic capsule: thrown things strike it. Slack, the ragdoll's own bodies take its place.
        void SolidDummy(bool solid)
        {
            if (_physics.IsAlive(_dummyBody)) _physics.Remove(_dummyBody);
            _dummyBody = PhysicsBody.None;
            if (solid) _dummyBody = _physics.Create(BodySpec.Capsule(DummyRadius, DummyHalf, CapsuleMiddle()) with { Kinematic = true });
        }

        // What flying bottles struck in the physics step before this one: the enemy reacts, and glass hit hard enough breaks.
        void ReadHits()
        {
            foreach (var impact in _physics.Impacts)
            {
                bool first = Flying(impact.A, out var bottle);
                if (!first && !Flying(impact.B, out bottle)) continue;
                var other = first ? impact.B : impact.A;
                var away = first ? impact.Normal : -impact.Normal;
                if (!other.IsNone && other == _dummyBody) Strike(bottle, impact.Point, impact.ApproachSpeed);
                if (_glass.ShatterSpeed > 0f && impact.ApproachSpeed >= _glass.ShatterSpeed) Shatter(bottle, impact.Point, away);
            }
        }

        bool Flying(PhysicsBody body, out Bottle bottle)
        {
            bottle = !body.IsNone && _physics.IsAlive(body) ? _physics.GetOwner(body) as Bottle : null;
            return bottle != null && bottle.Flying;
        }

        void Strike(Bottle bottle, Vector3 point, float speed)
        {
            var region = HitResponse.Region(_dummy.Rig, _dummy.Joints, point);
            bool felt = HitResponse.Resolve(_strike, region, BottleMass * speed, bottle.Velocity, EnemyMass, out var knock, out float stun);
            if (felt) _react.Hit(knock, stun, Vector3.Dot(point - _enemy.Position, _enemy.Right));
            _lastHit = region == BodyRegion.Head ? "HIT: the head" : region == BodyRegion.Torso ? "HIT: the body" : region == BodyRegion.Arm ? "HIT: an arm" : "HIT: a leg";
            if (_stats) Console.WriteLine($"hit step {_step} {bottle.Id} {region} speed {speed:0.0} knock {knock.Length():0.00} stun {stun:0.0}");
        }

        void Shatter(Bottle b, Vector3 point, Vector3 away)
        {
            _physics.Remove(b.Body);
            _shards.Burst(point, b.Velocity, away, 14, _glass.Id);
            b.Flying = false; b.Broken = true;
            _osmosis.RemoveSource(b.Id); b.Source = null;
            if (_stats) Console.WriteLine($"shatter step {_step} {b.Id} at {point.X:0.00},{point.Y:0.00},{point.Z:0.00}");
        }

        // The first press: it goes slack with a shove in the chest from the hero's side. Pressed again, it is kicked where it lies.
        // Falls as a ragdoll, pushed the given way, or away from the hero.
        void Knock(Vector3? towards = null)
        {
            var from = towards ?? _enemy.Position - _body.Position;
            from.Y = 0f;
            var away = from.LengthSquared() > 0.01f ? Vector3.Normalize(from) : Vector3.UnitZ;
            if (_doll == null) { SolidDummy(false); _react.Reset(); _shield.Release(); }
            if (_doll == null) _doll = Ragdoll.Create(_physics, _dummy.Rig, _dummy.Joints, _dummyBefore, 1f / 60f, DummyScale);
            if (_doll == null) SolidDummy(true);       // refused: it stays standing
            _doll?.Push(RagdollPart.Torso, away * 130f + new Vector3(0f, 25f, 0f));
            if (_stats) Console.WriteLine($"knock step {_step}");
        }

        ReachTarget ReachFor(Bottle b) => new ReachTarget
        {
            Position = b.Position, Height = b.Position.Y - _body.Position.Y, ShoulderHeight = _figure.ShoulderHeight, ArmLength = _figure.ArmLength,
        };

        float Distance(Bottle b) => new Vector2(b.Position.X - _body.Position.X, b.Position.Z - _body.Position.Z).Length();

        // Moving: the first bottle ahead is taken without stopping. Otherwise the nearest one close by, standing.
        void BeginPickUp()
        {
            Bottle ahead = null, near = null; float best = float.MaxValue;
            foreach (var b in _bottles)
            {
                if (b.Held || b.Flying || b.Broken) continue;
                if (_grab.CanStart(_body, ReachFor(b), out float a) && a < best) { best = a; ahead = b; }
                if (near == null || Distance(b) < Distance(near)) near = b;
            }
            if (ahead != null && _grab.Start(_body, ReachFor(ahead))) _grabItem = ahead;
            else if (near != null && Distance(near) <= PickupReach) { _pickItem = near; _reach.StartPick(_body, near.Position); }
        }

        void UpdateGrab(float dt, Vector2 move)
        {
            if (_grab.State == MovingPickupState.Idle) return;
            var b = _grabItem; var target = ReachFor(b);
            bool gone = _grab.State == MovingPickupState.Closing && (b.Flying || b.Held);
            var happened = _grab.Update(dt, _body, target, move != Vector2.Zero, gone);
            if (happened == MovingPickupEvent.Grab)
            {
                var lay = Lying(b);
                LetGo(); Take(b, _grab.Side); _grabLocal = lay * Matrix.Invert(_figure.Root(_body.Position, _body.Yaw));
            }
            else if (happened == MovingPickupEvent.Stopped)
            {
                float weight = _grab.Weight;
                if (Distance(b) <= PickupReach) { _grab.Reset(); _pickItem = b; _reach.ResumeReach(target, weight, _grab.Side); }
                else _grab.Abort();
            }
        }

        void UpdateThrow(float dt, in CharacterIntent intent, out Vector3? face)
        {
            face = null;
            if (intent.ThrowPressed && _held != null && !_reach.Picking && _grab.State != MovingPickupState.Closing && _throw.Start(_held.Side))
            {
                _throwTarget = Target();
                if (_body.Moving) _throw.TimeToStride(_figure.WalkContacts, _figure.Walk.Time, _figure.Walk.TimeScale);
            }
            else if (_throw.Phase == ThrowPhase.WindUp && intent.Throw && _pointed.HasValue) _throwTarget = Target();
            if (_throw.Update(dt, _body, _throwTarget) == ThrowEvent.Release && _held != null)
            {
                var from = _heldWorld.Translation;
                Launch(from, _throw.LaunchVelocity(from, _throwTarget, _body, BottleMass));
                if (_grab.State != MovingPickupState.Idle) _grab.Abort();
            }
            if (_throwTarget.HasValue && _throw.TryFaceAt(_body, _throwTarget.Value, out var towards)) face = towards;
        }

        // Where a throw goes: the figure's head under auto target, else where the player points.
        Vector3? Target()
        {
            if (!_autoTarget || _doll != null) return _pointed;
            var head = _dummy.Joints[_dummy.Rig.IndexOf("neck")].Translation + new Vector3(0f, 0.2f, 0f);
            var to = new Vector2(head.X - _body.Position.X, head.Z - _body.Position.Z);
            if (to.Length() > AutoRange) return _pointed;
            float bearing = MathF.Atan2(to.X, to.Y);
            bool faced = MathF.Abs(MathHelper.WrapAngle(bearing - _body.Yaw)) <= AutoCone;
            bool pointedAt = _pointed.HasValue && MathF.Abs(MathHelper.WrapAngle(bearing - MathF.Atan2(_pointed.Value.X - _body.Position.X, _pointed.Value.Z - _body.Position.Z))) <= AutoCone * 0.5f;
            return faced || pointedAt ? head : _pointed;
        }

        void Take(Bottle b, float side) { _held = b; b.Held = true; b.Side = side; _heldWorld = Lying(b); }

        void Launch(Vector3 from, Vector3 velocity)
        {
            var b = _held; _held = null; b.Held = false; b.Flying = true; b.Age = 0f; b.Still = 0f; b.Spin = 0f; b.Position = from; b.Heading = MathF.Atan2(velocity.X, velocity.Z); b.Velocity = velocity;
            b.Body = _physics.Create(BodySpec.Sphere(BottleRadius, from) with { Velocity = velocity, Mass = BottleMass, Material = _glass.Id, Continuous = true, AngularDamping = 0.4f, Owner = b });
            if (_stats) Console.WriteLine($"throw step {_step} {b.Id} {(b.Side > 0f ? "right" : "left")} hand, moving {_body.Moving}, from {from.X:0.00},{from.Y:0.00},{from.Z:0.00}");
        }

        // A bottle already in the hand is dropped before another is taken.
        void LetGo()
        {
            if (_held == null) return;
            var forward = _body.Forward;
            Launch(_body.Position + forward * 0.8f + new Vector3(0f, 1.4f, 0f), forward * 0.3f);
        }

        void UpdateFlying(float dt)
        {
            foreach (var b in _bottles)
            {
                if (!b.Flying) continue;
                b.Age += dt;
                bool alive = _physics.IsAlive(b.Body);
                var velocity = Vector3.Zero;
                if (alive) { b.Position = _physics.GetPosition(b.Body); velocity = b.Velocity = _physics.GetVelocity(b.Body); }
                // Slow for a while, not just for a moment: the top of a bounce is slow too.
                b.Still = velocity.LengthSquared() < 0.36f ? b.Still + dt : 0f;
                bool resting = alive && b.Age > 0.4f && b.Still >= 0.25f;
                if (b.Still <= 0f) b.Spin += 9f * dt;
                if (!resting && alive && b.Age <= 8f) continue;
                if (alive) _physics.Remove(b.Body);
                b.Flying = false; b.Spin = 0f;
                b.Position.Y += BottleLift - BottleRadius;      // stand it on what it came to rest on
                b.Source.X = b.Position.X; b.Source.Y = b.Position.Y; b.Source.Z = b.Position.Z;
                if (_stats) Console.WriteLine($"rest step {_step} {b.Id} at {b.Position.X:0.00},{b.Position.Y:0.00},{b.Position.Z:0.00}");
            }
        }

        void ResetBottles()
        {
            _held = null; _reach.Cancel(); _grab.Reset(); _throw.Cancel();
            foreach (var b in _bottles)
            {
                if (b.Flying && _physics.IsAlive(b.Body)) _physics.Remove(b.Body);
                b.Held = b.Flying = b.Broken = false; b.Position = b.Home; b.Spin = 0f;
                b.Source ??= _osmosis.AddSource(b.Id, "item.bottle.glass", b.Home.X, b.Home.Y, b.Home.Z);
                b.Source.X = b.Home.X; b.Source.Y = b.Home.Y; b.Source.Z = b.Home.Z;
            }
        }

        // ---------------------------------------------------------------- the pose

        Matrix Lying(Bottle b) => Matrix.CreateScale(Scale) * Matrix.CreateRotationX(b.Spin) * Matrix.CreateRotationY(b.Heading) * Matrix.CreateTranslation(b.Position);

        // The walk or idle, then what the actions add to the body, the feet on the ground, and the arms last.
        void PoseHero(float dt)
        {
            var f = _figure;
            var root = f.Root(_body.Position, _body.Yaw);
            bool held = _shield.Busy;
            bool walking = held ? _shield.Moving : _body.Moving;
            f.Idle.Enabled = !walking; f.Walk.Enabled = walking;
            _gait.Update(dt, _body.Yaw, held && walking ? _shield.Velocity : Vector3.Zero);
            if (dt > 0f && walking && !held && !_reach.Picking && f.WalkContacts.NaturalSpeed > 0.01f)
                f.Pacer.Update(dt, _terrain, f.Predictor, f.WalkContacts, root, f.Walk.Time, Math.Max(0.1f, f.Walk.TimeScale), _body.Velocity, Scale, true);
            else f.Pacer.Reset();
            f.Walk.TimeScale = held ? _gait.Direction * _shield.Pace
                : f.Pacer.RateScale * _body.Run.Scale * _body.SlowFactor * _throw.StrideRate;
            f.Bridge.Update(_held == null || _held.Side > 0f ? _osmosis.Resolved : null, dt);      // the item package poses the right arm
            f.Anim.Update(dt);
            f.Anim.Evaluate(f.Pose);
            _reach.ApplyBody(f.Rig, f.Pose);
            _grab.ApplyBody(f.Rig, f.Pose);
            _throw.ApplyBody(f.Rig, f.Pose);
            // The pistol arm swings with the gait, elbow in; the other only while its hand is empty.
            _body.Run.Apply(f.Pose, f.Spine, f.Rig.IndexOf("elbowL"), _held == null ? f.Rig.IndexOf("elbowR") : -1);
            _body.Run.Swing(f.Pose, f.Rig.IndexOf("shoulderL"), _held == null ? f.Rig.IndexOf("shoulderR") : -1);
            _gait.Apply(f.Pose, f.Rig.IndexOf("hips"), f.Spine);
            f.PlantFeet(root, _heightAt);
            if (held) { }       // short backward and side steps: no toe-first landing
            else if (_body.Moving) f.ToesFirstLanding(root, _heightAt, _body.Velocity);
            else _throw.ApplyStep(f, root, _body, _heightAt);
            if (_reach.Picking)
            {
                var grip = Lying(_pickItem).Translation;
                _reach.ApplyArms(f.Rig, f.Pose, root, f.Scratch, _body, f.ArmR, f.ArmL, ReachFor(_pickItem), grip, grip);
            }
            Matrix carried = default;
            if (_held != null)
            {
                carried = f.HeldFrame(root, f.ReadyCells(null, _held.Side), 0f);
                carried = _throw.Carry(carried, Vector3.Zero, f.Scratch[(_held.Side > 0f ? f.ArmR : f.ArmL).Root].Translation, _body.Yaw);
                _heldWorld = _grab.State == MovingPickupState.CarryingOut && _held == _grabItem
                    ? MovingPickup.Between(_grabLocal * root, carried, 1f - _grab.Weight) : carried;
            }
            if (_grab.State != MovingPickupState.Idle && !_grabItem.Flying)
                _grab.ApplyArm(f.Rig, f.Pose, root, f.Scratch, _body, f.ArmR, f.ArmL, _held == _grabItem ? _heldWorld.Translation : Lying(_grabItem).Translation);
            f.Bridge.SolveIk(f.Pose, root, _socket, f.Scratch);
            if (_held != null && _held.Side < 0f && !_grab.Busy) ReachPose.ApplyArm(f.Rig, f.Pose, root, f.Scratch, _body, f.ArmL, _heldWorld.Translation, -1f, 1f);
            _throw.ApplyFollowArm(f.Rig, f.Pose, root, f.Scratch, _body, _throw.Side > 0f ? f.ArmR : f.ArmL);
            f.Rig.Evaluate(f.Pose, root, f.Joints, f.Parts);
        }

        // ---------------------------------------------------------------- drawing

        void DrawPart(VoxelPart part, in Matrix world)
        {
            VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
            GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, part.Vertices, 0, part.VertexCount, part.Indices, 0, part.Indices.Length / 3);
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            if (_stats)
            {
                if (_frameWatch.IsRunning && ++_frames > 30) _frameTotal += _frameWatch.Elapsed.TotalMilliseconds;       // after warm up
                _frameWatch.Restart();
            }
            for (int p = 0; p < _figure.Rig.Parts.Count; p++) DrawPart(_figure.Rig.Parts[p], _figure.Parts[p]);
            VoxelFx.SetTint(new Vector3(0.55f, 0.75f, 0.6f));      // the same figure in other colours
            for (int p = 0; p < _dummy.Rig.Parts.Count; p++) DrawPart(_dummy.Rig.Parts[p], _dummy.Parts[p]);
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.SetTint(new Vector3(0.75f, 0.65f, 0.95f));
            for (int p = 0; p < _archer.Rig.Parts.Count; p++) DrawPart(_archer.Rig.Parts[p], _archer.Parts[p]);
            VoxelFx.SetTint(Vector3.One);
            DrawBow(Matrix.CreateScale(0.16f) * _bowWorld);
            if (_bow.State == BowState.Drawing || _bow.State == BowState.Aimed)
                DrawPart(_arrowPart, Matrix.CreateTranslation(-_arrowPart.PivotInMesh) * Matrix.CreateScale(0.14f) * _nockedWorld);
            DrawBow(_backBowWorld);
            DrawPart(_pistolPart, Matrix.CreateTranslation(-_pistolPart.PivotInMesh) * _pistolWorld);
            var fromTip = Matrix.CreateTranslation(-_arrowPart.PivotInMesh) * Matrix.CreateScale(0.14f);
            for (int i = 0; i < _arrows.Capacity; i++)
                if (_arrows.State(i) != ArrowState.None) DrawPart(_arrowPart, fromTip * _arrows.Frame(i));
            var offset = Matrix.CreateTranslation(-_bottlePart.PivotInMesh);
            foreach (var b in _bottles) if (!b.Broken) DrawPart(_bottlePart, offset * (b.Held ? _heldWorld : Lying(b)));
            var centred = Matrix.CreateTranslation(-_shardPart.PivotInMesh - new Vector3(Voxel.HALF_SIZE, 0f, 0f)) * Matrix.CreateScale(0.14f);
            for (int i = 0; i < _shards.Capacity; i++)
                if (_shards.TryGet(i, out var at, out var turned)) DrawPart(_shardPart, centred * Matrix.CreateFromQuaternion(turned) * Matrix.CreateTranslation(at));
        }

        protected override void UnloadContent()
        {
            if (_stats)
            {
                int quads = 0;
                foreach (var chunk in World.Chunks) if (chunk != null) quads += chunk.QuadCount;
                Console.WriteLine($"stats load {_loadMs} ms (scene and definitions, before meshing), world quads {quads}, frame {(_frames > 30 ? _frameTotal / (_frames - 30) : 0):0.00} ms over {Math.Max(0, _frames - 30)} frames");
            }
            _physics?.Dispose();
            _sounds?.Dispose();
            base.UnloadContent();
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "ENTER (PAD A) = Play the scene";
            yield return "C (PAD START) = Take control";
            yield return "W A S D = Move (SHIFT runs)";
            yield return "F = Pick up, or take a dazed enemy";
            yield return "G (PAD B) = Let the shield go";
            yield return "Holding: W A S D moves, the mouse faces";
            yield return "T / RIGHT-CLICK = Throw at the mouse";
            yield return "K (PAD Y) = Knock the enemy down";
            yield return "B (PAD RB) = The archer shoots";
            yield return "V = Auto target on / off";
            yield return "BACKSPACE = Bottles back, enemy up";
            yield return "PAD: sticks move / aim, LB run, X pick up, RT throw";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "BOTTLE DEMO: SHOP PLAZA (GREY BOX)";
            if (_mode == Mode.Waiting) { yield return "Press ENTER to play the scene, C to take control"; yield break; }
            if (_mode == Mode.Done) yield return "Scene over: ENTER plays it again, C takes control";
            yield return _held != null ? "Holding a bottle" : "A bottle stands on three of the planters";
            yield return _autoTarget ? "Auto target: on" : "Auto target: off (aim with the mouse)";
            if (_lastHit.Length > 0) yield return _lastHit;
            if (_react.Stunned) yield return "Enemy is stunned";
        }
    }
}
