using System;
using System.Collections.Generic;
using System.IO;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Animation;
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
    /// A hero in a small world. Phase 1: a camera-relative walk over terrain with stairs (each foot is planted on whatever voxel it lands on, the
    /// body drops or rises to suit) and a chair to sit in. Later phases add items, a stream, wetness, fire and grenades; see EnginePlan_Master.md.
    /// </summary>
    sealed class HeroWorldDemoGame : DemoGame
    {
        const float Scale = 0.22f;            // rig units to world
        const float Speed = 2.4f;             // world units per second
        const float MaxStep = Voxel.SIZE * 1.05f;   // the tallest ledge the hero walks up: one voxel
        const int PlateauX = 30, PlateauZ0 = 22, PlateauZ1 = 42, PlateauTop = 3;   // voxel indices
        const int ChairX = 38, ChairZ = 32;                                         // seat centre voxel; the chair faces west (-X)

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
        bool _startSeated, _auto;

        protected override string Title => "BTTYEngine Hero World Demo";
        protected override Color ClearColor => new Color(150, 195, 235);
        protected override VoxelWorld CreateWorld() => new VoxelWorld(3, 2, 3);     // 48 x 32 x 48 voxels
        public HeroWorldDemoGame(string[] args) : base(args) { }

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--sit") { _startSeated = true; return true; }              // start in the chair (for screenshots)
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
            _legL = new TwoBoneIk(_rig, "hipL", "kneeL", "ankleL"); _legR = new TwoBoneIk(_rig, "hipR", "kneeR", "ankleR");
            _joints = new Matrix[_rig.JointCount]; _parts = new Matrix[_rig.Parts.Count]; _scratch = new Matrix[_rig.JointCount]; _pose = _rig.NewPose();
            _rig.EvaluateJoints(_rig.NewPose(), Matrix.Identity, _scratch);
            _ankleRest = _scratch[_rig.IndexOf("ankleL")].Translation.Y;

            World.AmbientColor = new Color(170, 170, 190); World.SunColor = new Color(220, 210, 185);
            BuildScene();

            _pos = new Vector3(9.5f, HeightAt(9.5f, 16f), 16f); _yaw = MathF.PI / 2; _lastGround = _pos.Y;
            if (_startSeated) Sit();
            Camera.ZoomInKey = Keys.Z; Camera.ZoomOutKey = Keys.X;       // W and S walk here
            Camera.Target = _pos + new Vector3(0, 1.2f, 0); Camera.Distance = 15f; Camera.Yaw = -2.2f; Camera.Pitch = 0.6f;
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
        bool NearChair => !_sitting && Vector3.Distance(new Vector3(_pos.X, 0, _pos.Z), new Vector3(SeatPos.X - 0.85f, 0, SeatPos.Z)) < 0.75f;

        void Sit() { _sitting = true; _pos = SeatPos; _yaw = -MathF.PI / 2; _lastGround = _pos.Y; }
        void Stand()
        {
            _sitting = false; _pos = new Vector3(SeatPos.X - 0.9f, 0, SeatPos.Z); _pos.Y = HeightAt(_pos.X, _pos.Z); _lastGround = _pos.Y;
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
                if (_sitting) { Stand(); _message = "stood up"; _messageTicks = 90; }
                else if (NearChair) { Sit(); _message = "sat down"; _messageTicks = 90; }
                else { _message = "nothing to use here"; _messageTicks = 90; }
            }
            else if (_sitting && move != Vector2.Zero) { Stand(); }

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
            _prev = k;
            if (_messageTicks > 0) _messageTicks--;

            _idle.Enabled = !_moving && !_sitting; _walk.Enabled = _moving && !_sitting; _sit.Enabled = _sitting;
            _anim.Update(dt);
            Camera.Target += (_pos + new Vector3(0, 1.2f, 0) - Camera.Target) * Math.Min(1f, 6f * dt);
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
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "W A S D = Move";
            yield return "F = Sit / stand";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "HERO WORLD (phase 1: stairs and a chair)";
            yield return _sitting ? "sitting (F or move to stand)" : NearChair ? "chair in reach: F to sit" : _moving ? "walking" : "standing";
            yield return $"ground height {_lastGround:0.00}";
            if (_messageTicks > 0) yield return _message;
        }
    }
}
