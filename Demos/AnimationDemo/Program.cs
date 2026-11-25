using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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
        enum Motion { Walk, Wave, Rest }

        Skeleton _rig;
        Matrix[] _joints, _parts;
        Pose _pose;
        readonly RigBatcher _batcher = new RigBatcher();
        const float PuppetScale = 0.22f;
        const float Spacing = 3.0f;

        int _count = 1;
        bool _batched = true, _gizmos;
        Motion _motion = Motion.Walk;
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
            if (arg == "--rest") { _motion = Motion.Rest; return true; }
            if (arg == "--no-hud") { HudVisible = false; return true; }
            if (arg == "--wave") { _motion = Motion.Wave; return true; }
            if (arg == "--count") { _count = int.Parse(next()); return true; }
            if (arg == "--per-part") { _batched = false; return true; }
            return false;
        }

        protected override void InitializeDemo()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Defs", "rigs", "humanoid.json");
            var loaded = RigDb.LoadFromFiles(path);
            if (!loaded.Ok || !loaded.Value.TryRig("humanoid", out _rig)) throw new InvalidDataException("Rig is invalid:\n" + string.Join("\n", loaded.Diagnostics));
            _joints = new Matrix[_rig.JointCount]; _parts = new Matrix[_rig.Parts.Count]; _pose = _rig.NewPose();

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

        // A walk made from sines: legs and arms swing in opposition, knees bend as the foot lifts, the torso twists and the hips bob.
        void Walk(Pose pose, float phase)
        {
            pose.Reset();
            float s = MathF.Sin(phase), c = MathF.Cos(phase);
            Rot(pose, "hipL", -0.65f * s); Rot(pose, "hipR", 0.65f * s);
            Rot(pose, "kneeL", 0.9f * MathF.Max(0f, MathF.Sin(phase + 1.1f))); Rot(pose, "kneeR", 0.9f * MathF.Max(0f, MathF.Sin(phase + 1.1f + MathF.PI)));
            Rot(pose, "ankleL", 0.25f * s); Rot(pose, "ankleR", -0.25f * s);
            Rot(pose, "shoulderL", 0.55f * s); Rot(pose, "shoulderR", -0.55f * s);
            Rot(pose, "elbowL", -0.45f - 0.15f * s); Rot(pose, "elbowR", -0.45f + 0.15f * s);
            pose.Rotations[_rig.IndexOf("spine")] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.14f * s);
            pose.Rotations[_rig.IndexOf("neck")] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.10f * s);
            pose.RootTranslation = new Vector3(0f, -0.06f * Math.Abs(c) * 0.5f - 0.02f, 0f);
        }

        // Raise the right arm out to the side and up (positive turn about Z swings the hanging arm outwards), then wave the forearm back and
        // forth above the head. The arm points up and out, never across the body, so the hand stays clear of the head.
        void Wave(Pose pose, float phase)
        {
            pose.Reset();
            pose.Rotations[_rig.IndexOf("shoulderR")] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 2.45f);
            pose.Rotations[_rig.IndexOf("elbowR")] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.69f + 0.45f * MathF.Sin(phase * 2.5f));
            pose.Rotations[_rig.IndexOf("neck")] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f * MathF.Sin(phase * 0.5f));
        }

        void Rot(Pose pose, string joint, float aboutX) => pose.Rotations[_rig.IndexOf(joint)] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, aboutX);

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
                if (Pressed(Keys.N)) _motion = (Motion)(((int)_motion + 1) % 3);
                if (Pressed(Keys.J)) _gizmos = !_gizmos;
            }
            _prev = k;
            _frame++;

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

            for (int i = 0; i < _count; i++)
            {
                int gx = i % side, gz = i / side;
                float phase = t * 4.2f + i * 0.37f;
                switch (_motion) { case Motion.Walk: Walk(_pose, phase); break; case Motion.Wave: Wave(_pose, phase); break; default: _pose.Reset(); break; }
                var root = Matrix.CreateScale(PuppetScale) * Matrix.CreateRotationY(MathF.PI * 0.15f) * Matrix.CreateTranslation(16f + (gx - (side - 1) / 2f) * Spacing, 0.25f, 16f + (gz - (side - 1) / 2f) * Spacing);
                _rig.Evaluate(_pose, root, _joints, _parts);
                if (_batched) _batcher.Add(_rig, _parts);
                else DrawPerPart();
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
            yield return "N = Next motion";
            yield return "J = Joint markers (one puppet)";
        }

        protected override IEnumerable<string> OverlayLines()
        {
            yield return $"VOXEL PUPPET  parts {_rig.Parts.Count}  joints {_rig.JointCount}  quads per puppet {_rig.TotalQuads}";
            yield return $"puppets {_count}  mode {(_batched ? "batched on the CPU" : "one draw per part")}  motion {_motion}";
            yield return $"frame {_frameMs:0.0} ms ({1000.0 / Math.Max(0.1, _frameMs):0} fps)  pose and batch {_poseMs:0.00} ms  draw submit {_drawMs:0.00} ms  draw calls {_drawCalls}";
            if (_bench) yield return $"bench: step {Math.Min(_frame / (WarmFrames + MeasureFrames) + 1, _plan.Length)} of {_plan.Length}";
        }
    }
}
