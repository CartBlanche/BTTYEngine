using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using BTTYDemoHost;
using BTTYEngine;
using BTTYEngine.Animation;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace AnimationDemo
{
    static class Program
    {
        static int Main(string[] args)
        {
            try { using var game = new AnimationDemoGame(args); game.Run(); return 0; }
            catch (InvalidDataException ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
    }

    /// <summary>
    /// The voxel puppet: the go/no-go spike for animating characters from rigid voxel parts. A humanoid of 13 parts turns about real pivots
    /// (shoulders, elbows, hips, knees, ankles). It can be drawn one draw call per part, or posed on the CPU into a few shared batches, with one,
    /// 25 or 100 puppets, so the cost can be read off the overlay. The question it answers: do rotated voxel parts look acceptable, and can a
    /// crowd of them hold 60 fps.
    /// </summary>
    sealed class AnimationDemoGame : DemoGame
    {

        Skeleton _rig;
        Matrix[] _joints, _parts;
        Pose _pose;
        ClipDb _clips;
        ModifierDb _modifiers;
        string[] Conditions = { "none" };        // "none" plus every preset the modifiers file defines, in file order (so adding or removing a preset needs no code change)
        int _condition;                          // index into Conditions: one condition preset at a time
        string _conditionArg;                    // --condition NAME, resolved once the presets are loaded
        readonly List<Animator> _animators = new List<Animator>();
        bool _walking = true;                       // the base motion: walk or idle
        bool _waving, _limp, _breathing = true, _stooped, _feetIk, _holding, _inertia, _child, _strideMatch, _baked;
        string _modelPath, _bakedNote;
        Skeleton _childRig; Retargeter _retarget;
        Matrix[] _childJoints, _childParts; Pose _childPose, _srcPose;
        readonly RigBatcher _childBatcher = new RigBatcher();
        readonly List<Animator> _kidSources = new List<Animator>();     // a second adult-rig animator per puppet whose pose is retargeted onto the child (so it can run at its own speed)
        const float ChildOffset = 5.5f;                                  // beside the adult, in rig units (before scaling)
        TwoBoneIk _legL, _legR, _armR;
        Matrix[] _ikScratch;
        VoxelPart _sword, _step;
        float _soleOffset;                       // ankle joint height above the sole, in puppet local units
        const int StepX = -4, StepZ = 2, StepSize = 9, StepHeight = 3;     // the step block, in cells in the puppet's own space
        const float BlendSeconds = 0.35f;
        readonly RigBatcher _batcher = new RigBatcher();
        const float PuppetScale = 0.22f;
        const float Spacing = 3.0f;

        int _count = 1;
        bool _batched = true, _gizmos;
        bool _bench;
        float _zoom;
        int _frame;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        double _lastFrameAt, _frameMs = 16.7, _poseMs, _drawMs;
        int _drawCalls;
        KeyboardState _prev;

        // bench: (count, batched) combinations, each warmed up then measured
        readonly (int count, bool batched)[] _plan = { (1, false), (1, true), (25, false), (25, true), (100, false), (100, true) };
        const int WarmFrames = 60, MeasureFrames = 180;
        readonly List<(int count, bool batched, double frameMs, double poseMs, int calls, int quads)> _results = new List<(int, bool, double, double, int, int)>();
        double _benchSum, _benchPose; int _benchN; int _benchCalls, _benchQuads;

        VertexPositionNormalColor[] _gizmoVerts = new VertexPositionNormalColor[40 * 24];
        short[] _gizmoIdx = new short[40 * 36];

        protected override string Title => "BTTYEngine Animation Demo: the voxel puppet";
        protected override Color ClearColor => new Color(150, 195, 235);
        protected override VoxelWorld CreateWorld() => new VoxelWorld(4, 1, 2);

        public AnimationDemoGame(string[] args) : base(args) { }

        protected override bool HandleArg(string arg, Func<string> next)
        {
            if (arg == "--bench") { _bench = true; return true; }       // measure every combination and print a table (use with --frames 1600)
            if (arg == "--zoom") { _zoom = float.Parse(next(), System.Globalization.CultureInfo.InvariantCulture); return true; }   // camera distance, for close-ups
            if (arg == "--gizmos") { _gizmos = true; return true; }
            if (arg == "--idle") { _walking = false; return true; }
            if (arg == "--no-hud") { HudVisible = false; return true; }
            if (arg == "--wave") { _waving = true; return true; }
            if (arg == "--limp") { _limp = true; return true; }
            if (arg == "--condition") { _conditionArg = next(); return true; }   // any preset id from the modifiers file, or none
            if (arg == "--stoop") { _stooped = true; return true; }
            if (arg == "--feet") { _feetIk = true; return true; }
            if (arg == "--inertia") { _inertia = true; return true; }
            if (arg == "--child") { _child = true; return true; }
            if (arg == "--baked") { _baked = true; return true; }          // bake the loaded rig to the model format and play the reloaded copy
            if (arg == "--model") { _modelPath = next(); return true; }    // play a baked .bvm instead of the JSON humanoid (its joint names must match the clips)
            if (arg == "--stride") { _strideMatch = true; return true; }
            if (arg == "--hold") { _holding = true; return true; }
            if (arg == "--count") { _count = int.Parse(next()); return true; }
            if (arg == "--per-part") { _batched = false; return true; }
            return false;
        }

        protected override void InitializeDemo()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Defs", "rigs", "humanoid.json");
            var loaded = RigDb.LoadFromFiles(path, Path.Combine(AppContext.BaseDirectory, "Defs", "rigs", "child.json"));
            if (!loaded.Ok || !loaded.Value.TryRig("humanoid", out _rig) || !loaded.Value.TryRig("child", out _childRig)) throw new InvalidDataException("Rig is invalid:\n" + string.Join("\n", loaded.Diagnostics));
            if (_modelPath != null)
            {
                var m = ModelBinary.ReadFile(_modelPath);
                if (!m.Ok) throw new InvalidDataException("Baked model is invalid:\n" + string.Join("\n", m.Diagnostics));
                _rig = m.Value; _bakedNote = $"model: {Path.GetFileName(_modelPath)}";
            }
            else if (_baked)
            {
                var sw = Stopwatch.StartNew();
                var bytes = ModelBinary.Write(_rig, out var bd);
                if (bytes == null) throw new InvalidDataException("Cannot bake the rig:\n" + string.Join("\n", bd));
                double bakeMs = sw.Elapsed.TotalMilliseconds; sw.Restart();
                var again = ModelBinary.Read(bytes);
                if (!again.Ok) throw new InvalidDataException("The baked rig does not load back:\n" + string.Join("\n", again.Diagnostics));
                _rig = again.Value;
                _bakedNote = $"baked: {bytes.Length} bytes, bake {bakeMs:0.0} ms, load {sw.Elapsed.TotalMilliseconds:0.0} ms";
            }
            var clipsLoaded = ClipDb.LoadFromFiles(_rig, Path.Combine(AppContext.BaseDirectory, "Defs", "clips", "humanoid.clips.json"));
            if (!clipsLoaded.Ok) throw new InvalidDataException("Clips are invalid:\n" + string.Join("\n", clipsLoaded.Diagnostics));
            _clips = clipsLoaded.Value;
            var modsLoaded = ModifierDb.LoadFromFiles(_rig, Path.Combine(AppContext.BaseDirectory, "Defs", "clips", "humanoid.modifiers.json"));
            if (!modsLoaded.Ok) throw new InvalidDataException("Modifier presets are invalid:\n" + string.Join("\n", modsLoaded.Diagnostics));
            _modifiers = modsLoaded.Value;
            Conditions = new[] { "none" }.Concat(_modifiers.Profiles.Select(p => p.Id)).ToArray();
            if (_conditionArg != null)
            {
                _condition = Array.IndexOf(Conditions, _conditionArg);
                if (_condition < 0) { Console.Error.WriteLine($"Unknown condition '{_conditionArg}'. Available: {string.Join(", ", Conditions)}"); _condition = 0; }
            }
            _legL = new TwoBoneIk(_rig, "hipL", "kneeL", "ankleL"); _legR = new TwoBoneIk(_rig, "hipR", "kneeR", "ankleR"); _armR = new TwoBoneIk(_rig, "shoulderR", "elbowR", "handR");
            _ikScratch = new Matrix[_rig.JointCount];
            _rig.EvaluateJoints(_rig.NewPose(), Matrix.Identity, _ikScratch); _soleOffset = _ikScratch[_rig.IndexOf("ankleL")].Translation.Y;      // the ankle's height above the sole, from the rest pose
            _sword = VoxelPart.Box("sword", 1, 1, 9, new Color(190, 195, 205), new Vector3(0, 0, 1), new[] { (0, 0, 0, new Color(110, 70, 40)), (0, 0, 1, new Color(110, 70, 40)) });
            _step = VoxelPart.Box("step", StepSize, StepHeight, StepSize, new Color(150, 120, 90), Vector3.Zero);
            _joints = new Matrix[_rig.JointCount]; _parts = new Matrix[_rig.Parts.Count]; _pose = _rig.NewPose();

            _retarget = new Retargeter(_rig, _childRig);
            _childJoints = new Matrix[_childRig.JointCount]; _childParts = new Matrix[_childRig.Parts.Count]; _childPose = _childRig.NewPose(); _srcPose = _rig.NewPose();
            for (int i = 0; i < 100; i++) { _animators.Add(BuildAnimator(i)); _kidSources.Add(BuildAnimator(i)); }
            ApplyToggles();
            World.AmbientColor = new Color(170, 170, 190); World.SunColor = new Color(215, 205, 190);
            for (int x = 0; x < 64; x++) for (int z = 0; z < 64; z++)
            {
                var c = ((x / 4 + z / 4) & 1) == 0 ? new Color(150, 170, 140) : new Color(135, 155, 128);
                World.SetVoxel(x, 0, z, true, 1, VoxelType.Ground, c, c * 0.8f);
            }
            Camera.Target = new Vector3(16f, _zoom > 0f ? 1.6f : 1.5f, 16f);
            Camera.Distance = _zoom > 0f ? _zoom : 11f; Camera.Yaw = 0.55f; Camera.Pitch = 0.25f;
            if (_bench) Telemetry.Event("bench", "measuring 1, 25 and 100 puppets, per-part and batched");
        }

        AnimationClip Clip(string id) { _clips.TryClip(id, out var c); return c; }

        // Every puppet has its own stack: idle and walk (override, full body), a wave (override, right arm only), then additive layers on top:
        // a stoop (a clip), and procedural limp, shiver and breathing. Each puppet is a little out of step with the others.
        Animator BuildAnimator(int index)
        {
            var a = new Animator(_rig) { PhaseOffset = (index * 0.37f) % 1f };
            a.Add(new AnimLayer("idle", new ClipSource(Clip("idle")), LayerMode.Override, null, !_walking) { BlendSeconds = BlendSeconds });
            a.Add(new AnimLayer("walk", new ClipSource(Clip("walk")), LayerMode.Override, null, _walking) { BlendSeconds = BlendSeconds, DrivesPhase = true });
            a.Add(new AnimLayer("stoop", new ClipSource(Clip("hunch")), LayerMode.Additive, null, _stooped, 0.8f) { BlendSeconds = BlendSeconds });
            a.Add(new AnimLayer("limp", new LimpModifier(_rig) { Left = true, Severity = 0.85f }, LayerMode.Additive, null, _limp) { BlendSeconds = BlendSeconds });
            for (int c = 1; c < Conditions.Length; c++)
                a.Add(new AnimLayer(Conditions[c], _modifiers.Create(_rig, Conditions[c]), LayerMode.Additive, null, _condition == c) { BlendSeconds = BlendSeconds });
            a.Add(new AnimLayer("breathing", new BreathingModifier(_rig), LayerMode.Additive, null, _breathing) { BlendSeconds = BlendSeconds });
            // The wave sits above the additive layers: an override replaces the arm outright, so a zombie's held arm posture cannot push the
            // twisted waving shoulder past its limits (which folded the arm into the torso). The rest of the body keeps its condition.
            a.Add(new AnimLayer("wave", new ClipSource(Clip("wave")), LayerMode.Override, BoneMask.Subtree(_rig, "shoulderR"), _waving) { BlendSeconds = BlendSeconds });
            if (_inertia) { a.Smoother = new Inertializer(_rig.JointCount); foreach (var l in a.Layers) l.BlendSeconds = 0f; }
            return a;
        }

        void ApplyToggles()
        {
            foreach (var a in _animators.Concat(_kidSources))
            {
                // Inertialization mode: layers switch instantly (no cross-fade) and the smoother hides the jump. Off: the usual eased cross-fade.
                a.Smoother = _inertia ? (a.Smoother ?? new Inertializer(_rig.JointCount)) : null;
                foreach (var l in a.Layers) l.BlendSeconds = _inertia ? 0f : BlendSeconds;
                a.Cut();
                a.Find("idle").Enabled = !_walking; a.Find("walk").Enabled = _walking;
                a.Find("wave").Enabled = _waving; a.Find("stoop").Enabled = _stooped;
                a.Find("limp").Enabled = _limp; a.Find("breathing").Enabled = _breathing;
                for (int c = 1; c < Conditions.Length; c++) a.Find(Conditions[c]).Enabled = _condition == c;
            }
            // The child's source runs the walk faster when stride matching: shorter legs take quicker steps to keep up with the same ground speed.
            foreach (var a in _kidSources) foreach (var l in a.Layers) l.TimeScale = _strideMatch ? _retarget.StrideSpeedScale : 1f;
        }

        protected override void UpdateDemo(GameTime gameTime)
        {
            var k = Keyboard.GetState();
            bool Pressed(Keys key) => k.IsKeyDown(key) && !_prev.IsKeyDown(key);
            if (!_bench)
            {
                if (Pressed(Keys.D1)) _count = 1;
                if (Pressed(Keys.D2)) _count = 25;
                if (Pressed(Keys.D3)) _count = 100;
                if (Pressed(Keys.M)) _batched = !_batched;
                bool changed = false;
                if (Pressed(Keys.N)) { _walking = !_walking; changed = true; }
                if (Pressed(Keys.R)) { _waving = !_waving; changed = true; }
                if (Pressed(Keys.L)) { _limp = !_limp; changed = true; }
                if (Pressed(Keys.K)) { _condition = (_condition + 1) % Conditions.Length; changed = true; }
                if (Pressed(Keys.B)) { _breathing = !_breathing; changed = true; }
                if (Pressed(Keys.T)) { _stooped = !_stooped; changed = true; }
                if (Pressed(Keys.I)) { _inertia = !_inertia; changed = true; }
                if (Pressed(Keys.C)) _child = !_child;
                if (Pressed(Keys.V)) { _strideMatch = !_strideMatch; changed = true; }
                if (Pressed(Keys.F)) _feetIk = !_feetIk;
                if (Pressed(Keys.G)) _holding = !_holding;
                if (changed) ApplyToggles();
                if (Pressed(Keys.J)) _gizmos = !_gizmos;
            }
            _prev = k;
            _frame++;
            float dt = Math.Min(0.1f, (float)gameTime.ElapsedGameTime.TotalSeconds);
            for (int i = 0; i < _count; i++) { _animators[i].Update(dt); if (_child) _kidSources[i].Update(dt); }

            double now = _clock.Elapsed.TotalMilliseconds;
            if (_lastFrameAt > 0) _frameMs += ((now - _lastFrameAt) - _frameMs) * 0.05;
            double dtMs = now - _lastFrameAt; _lastFrameAt = now;

            if (_bench) RunBench(dtMs);
        }

        void RunBench(double dtMs)
        {
            int step = _frame / (WarmFrames + MeasureFrames);
            if (step >= _plan.Length) return;
            (_count, _batched) = _plan[step];
            int within = _frame % (WarmFrames + MeasureFrames);
            if (within == 0) { _benchSum = _benchPose = 0; _benchN = 0; }
            if (within >= WarmFrames && dtMs > 0) { _benchSum += dtMs; _benchPose += _poseMs; _benchN++; _benchCalls = _drawCalls; _benchQuads = _batcher.VertexCount > 0 ? _batcher.VertexCount / 4 : _count * _rig.TotalQuads; }
            if (within == WarmFrames + MeasureFrames - 1)
            {
                _results.Add((_count, _batched, _benchSum / Math.Max(1, _benchN), _benchPose / Math.Max(1, _benchN), _benchCalls, _count * _rig.TotalQuads));
                if (step == _plan.Length - 1) PrintBench();
            }
        }

        void PrintBench()
        {
            Console.WriteLine($"puppets  mode       frame ms   fps    pose+batch ms  draw calls  quads (parts: {_rig.Parts.Count}, quads per puppet: {_rig.TotalQuads})");
            foreach (var r in _results)
                Console.WriteLine($"{r.count,7}  {(r.batched ? "batched  " : "per-part "),-9}  {r.frameMs,8:0.00}  {1000.0 / r.frameMs,5:0}  {r.poseMs,13:0.00}  {r.calls,10}  {r.quads,6}");
        }

        protected override void DrawDemo(GameTime gameTime)
        {
            float t = (float)_clock.Elapsed.TotalSeconds;
            var sw = Stopwatch.StartNew();
            int side = (int)Math.Ceiling(Math.Sqrt(_count));
            _drawCalls = 0;
            if (_batched) _batcher.Begin();
            if (_child) _childBatcher.Begin();

            for (int i = 0; i < _count; i++)
            {
                int gx = i % side, gz = i / side;
                _animators[i].Evaluate(_pose);
                var root = Matrix.CreateScale(PuppetScale) * Matrix.CreateRotationY(MathF.PI * 0.15f) * Matrix.CreateTranslation(16f + (gx - (side - 1) / 2f) * Spacing, 0.25f, 16f + (gz - (side - 1) / 2f) * Spacing);
                if (_feetIk) PlantFeet(root);
                _rig.Evaluate(_pose, root, _joints, _parts);
                if (_batched) _batcher.Add(_rig, _parts);
                else DrawPerPart();
                if (_child) AddChild(i, root);
            }
            _poseMs = sw.Elapsed.TotalMilliseconds;

            if (_batched)
            {
                VoxelFx.SetTint(Vector3.One);
                VoxelFx.Apply(Matrix.Identity, Camera.ViewMatrix, Camera.ProjectionMatrix);
                for (int b = 0; b < _batcher.BatchCount; b++)
                {
                    var batch = _batcher.Batches[b];
                    if (batch.VertexCount == 0) continue;
                    GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, batch.Vertices, 0, batch.VertexCount, batch.Indices, 0, batch.QuadCount * 2);
                    _drawCalls++;
                }
            }
            DrawChildren();
            DrawExtras();
            if (_gizmos && _count == 1) DrawGizmos();
            _drawMs = sw.Elapsed.TotalMilliseconds - _poseMs;
        }

        // One draw per part: each part's matrix is the effect's world matrix, so normals and lighting follow the rotation automatically.
        void DrawPerPart()
        {
            VoxelFx.SetTint(Vector3.One);
            for (int p = 0; p < _rig.Parts.Count; p++)
            {
                var part = _parts[p];
                VoxelFx.Apply(part, Camera.ViewMatrix, Camera.ProjectionMatrix);
                var verts = _rig.Parts[p].Vertices; var idx = _rig.Parts[p].Indices;
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, verts, 0, verts.Length, idx, 0, idx.Length / 3);
                _drawCalls++;
            }
        }

        // The child: the same animation, run by its own adult-rig animator, then retargeted onto the child's proportions and posed beside the adult.
        void AddChild(int index, Matrix adultRoot)
        {
            _kidSources[index].Evaluate(_srcPose);
            _retarget.Retarget(_srcPose, _childPose);
            var root = Matrix.CreateTranslation(ChildOffset, 0f, 0f) * adultRoot;       // beside the adult, in the adult's own units and facing
            _childRig.Evaluate(_childPose, root, _childJoints, _childParts);
            _childBatcher.Add(_childRig, _childParts);
        }

        void DrawChildren()
        {
            if (!_child) return;
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Matrix.Identity, Camera.ViewMatrix, Camera.ProjectionMatrix);
            for (int b = 0; b < _childBatcher.BatchCount; b++)
            {
                var batch = _childBatcher.Batches[b];
                if (batch.VertexCount == 0) continue;
                GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, batch.Vertices, 0, batch.VertexCount, batch.Indices, 0, batch.QuadCount * 2);
                _drawCalls++;
            }
        }

        // Keeps each foot on the floor, or on the step block when it swings over it: the walk's own foot position is used unless it would sink.
        void PlantFeet(Matrix root)
        {
            var inv = Matrix.Invert(root);
            float stepTop = ((StepHeight - 1) * Voxel.SIZE + Voxel.HALF_SIZE);
            float x0 = StepX * Voxel.SIZE - Voxel.HALF_SIZE, x1 = x0 + StepSize * Voxel.SIZE, z0 = StepZ * Voxel.SIZE - Voxel.HALF_SIZE, z1 = z0 + StepSize * Voxel.SIZE;
            var legs = new[] { (ik: _legL, ankle: _rig.IndexOf("ankleL"), hip: _rig.IndexOf("hipL")), (ik: _legR, ankle: _rig.IndexOf("ankleR"), hip: _rig.IndexOf("hipR")) };
            // Pass 1: where does each foot want to be, and does the body need to drop for the leg to reach it? The deepest need wins.
            var targets = new Vector3?[2]; float drop = 0f;
            for (int l = 0; l < 2; l++)
            {
                _rig.EvaluateJoints(_pose, root, _ikScratch);
                var local = Vector3.Transform(_ikScratch[legs[l].ankle].Translation, inv);
                float ground = (local.X > x0 && local.X < x1 && local.Z > z0 && local.Z < z1 ? stepTop : 0f) + _soleOffset;
                if (local.Y >= ground) continue;
                targets[l] = Vector3.Transform(new Vector3(local.X, ground, local.Z), root);
                drop = Math.Max(drop, legs[l].ik.DropNeeded(_pose, root, targets[l].Value, _ikScratch));
            }
            if (drop > 0f) _pose.RootTranslation += new Vector3(0, -drop / PuppetScale, 0);
            // Pass 2: solve each leg onto its target, bending towards the front, inside the joint limits.
            for (int l = 0; l < 2; l++)
            {
                if (targets[l] == null) continue;
                _rig.EvaluateJoints(_pose, root, _ikScratch);
                var pole = Vector3.Transform(Vector3.Transform(_ikScratch[legs[l].hip].Translation, inv) + new Vector3(0, -0.3f, 3f), root);
                legs[l].ik.Solve(_pose, root, targets[l].Value, pole, 1f, _ikScratch);
            }
        }

        // The held sword and the step block, drawn on their own (a part's world matrix is just its joint, or a spot in the puppet's space).
        void DrawExtras()
        {
            VoxelFx.SetTint(Vector3.One);
            var root = Matrix.CreateScale(PuppetScale) * Matrix.CreateRotationY(MathF.PI * 0.15f) * Matrix.CreateTranslation(16f, 0.25f, 16f);
            if (_feetIk && _count == 1) DrawPart(_step, Matrix.CreateTranslation(-_step.PivotInMesh + new Vector3(StepX, 0, StepZ) * Voxel.SIZE) * root);
            if (_holding)
            {
                int side = (int)Math.Ceiling(Math.Sqrt(_count));
                // Joint matrices of the last puppet drawn are in _joints; for a crowd, hold it only for the first one.
                if (_count == 1) DrawPart(_sword, Matrix.CreateTranslation(-_sword.PivotInMesh) * _joints[_rig.IndexOf("handR")]);
            }
        }

        void DrawPart(VoxelPart part, Matrix world)
        {
            VoxelFx.Apply(world, Camera.ViewMatrix, Camera.ProjectionMatrix);
            GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, part.Vertices, 0, part.VertexCount, part.Indices, 0, part.Indices.Length / 3);
            _drawCalls++;
        }

        // Small bright cubes at every joint so the pivots can be seen turning limbs without drifting.
        void DrawGizmos()
        {
            int n = 0;
            for (int j = 0; j < _rig.JointCount && n < 40; j++)
                ParticleCube.Create(ref _gizmoVerts, ref _gizmoIdx, _joints[j].Translation, n++, 0.05f, j == 0 ? new Color(255, 80, 80) : new Color(255, 230, 60));
            VoxelFx.SetFullbright(); VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Matrix.Identity, Camera.ViewMatrix, Camera.ProjectionMatrix);
            GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, _gizmoVerts, 0, n * 24, _gizmoIdx, 0, n * 12);
        }

        protected override IEnumerable<string> ControlLines()
        {
            yield return "1 / 2 / 3 = 1, 25, 100 puppets";
            yield return "M = Per-part / batched";
            yield return "N = Walk / idle";
            yield return "R = Raise hand (wave)";
            yield return "L = Limp";
            yield return "K = Next condition";
            yield return "B = Breathing";
            yield return "T = Stoop";
            yield return "C = Child (retargeted)";
            yield return "V = Child steps faster";
            yield return "I = Hard cuts + inertialization";
            yield return "F = Feet plant (step)";
            yield return "G = Grip sword";
            yield return "J = Joint markers (one puppet)";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return "VOXEL PUPPET";
            yield return $"puppets {_count}   {(_batched ? "CPU batched" : "one draw per part")}";
            yield return $"parts {_rig.Parts.Count}  joints {_rig.JointCount}  quads each {_rig.TotalQuads}";
            yield return "";
            yield return $"frame {_frameMs:0.0} ms ({1000.0 / Math.Max(0.1, _frameMs):0} fps)";
            yield return $"pose + batch {_poseMs:0.00} ms";
            yield return $"draw submit {_drawMs:0.00} ms";
            yield return $"draw calls {_drawCalls}";
            yield return "";
            if (_bakedNote != null) yield return _bakedNote;
            if (_child) yield return $"child: root scale {_retarget.RootScale:0.00}, stride {(_strideMatch ? "matched x" + _retarget.StrideSpeedScale.ToString("0.00") : "same speed")}";
            yield return $"switching: {(_inertia ? "hard cut + inertialization" : "cross-fade")}";
            yield return $"condition: {Conditions[_condition]}";
            yield return "layers (first puppet):";
            foreach (var l in _animators[0].Layers) if (l.Weight > 0.005f) yield return $"  {l.Name,-10} {l.Weight:0.00}";
            if (_bench) yield return $"bench: step {Math.Min(_frame / (WarmFrames + MeasureFrames) + 1, _plan.Length)} of {_plan.Length}";
        }
    }
}
