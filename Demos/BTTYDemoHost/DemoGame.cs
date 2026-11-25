using System;
using System.Collections.Generic;
using System.IO;
using BTTYEngine;
using BTTYEngine.Diagnostics;
using BTTYEngine.Sim;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace BTTYDemoHost
{
    /// <summary>
    /// Shared host for feature demos: window, voxel effect, world, orbit camera, particles, fixed-step SimClock,
    /// telemetry and the debug overlay. A demo subclasses it and fills in the three virtuals.
    ///
    /// Command line: --seed N, --frames N (exit after N frames), --screenshot PATH (write a PNG on the last frame),
    /// --telemetry PATH (JSON lines), --hash (print the sim hash on exit).
    /// </summary>
    public abstract class DemoGame : Game
    {
        readonly GraphicsDeviceManager _graphics;
        SpriteBatch _sprites;
        DebugOverlay _overlay;
        JsonLinesSink _sink;
        RenderTarget2D _shot;
        int _frame;

        public readonly string[] Args;
        public ulong Seed { get; private set; } = 1;
        int _maxFrames = -1;
        string _screenshotPath;
        string _telemetryPath;
        bool _printHash;

        protected VoxelEffect VoxelFx;
        protected VoxelWorld World;
        protected DemoCamera Camera;
        protected ParticleController Particles;
        protected SimClock Clock;
        protected readonly Telemetry Telemetry = new Telemetry(512);
        protected abstract string Title { get; }

        /// <summary>Background colour. Dark by default (night scenes); daylight demos override it.</summary>
        protected virtual Color ClearColor => new Color(14, 16, 28);

        protected DemoGame(string[] args)
        {
            Args = args;
            _graphics = new GraphicsDeviceManager(this) { PreferredBackBufferWidth = 1280, PreferredBackBufferHeight = 720 };
            Content.RootDirectory = "Content";
            IsMouseVisible = true;
        }

        void ParseArgs()
        {
            for (int i = 0; i < Args.Length; i++)
            {
                string Next() => i + 1 < Args.Length ? Args[++i] : throw new ArgumentException("Missing value for " + Args[i]);
                switch (Args[i])
                {
                    case "--seed": Seed = ulong.Parse(Next()); break;
                    case "--frames": _maxFrames = int.Parse(Next()); break;
                    case "--screenshot": _screenshotPath = Next(); break;
                    case "--telemetry": _telemetryPath = Next(); break;
                    case "--hash": _printHash = true; break;
                    default:
                        if (!HandleArg(Args[i], Next)) throw new ArgumentException("Unknown argument " + Args[i]);
                        break;
                }
            }
        }

        /// <summary>Override to change the world size. Default 2 x 2 x 1 chunks.</summary>
        protected virtual VoxelWorld CreateWorld() => new VoxelWorld(2, 2, 1);

        /// <summary>Handle a demo-specific command line flag. Call <paramref name="next"/> to read its value. Return false if unknown.</summary>
        protected virtual bool HandleArg(string arg, Func<string> next) => false;

        /// <summary>Freezes the simulation clock (rendering and camera keep running).</summary>
        protected bool Paused;

        /// <summary>True when the run is scripted (--frames), so demos should not wait for input.</summary>
        protected bool IsScripted => _maxFrames >= 0;

        /// <summary>Show every counter, gauge and recent event in the overlay (Tab toggles).</summary>
        protected bool ShowTelemetry;

        /// <summary>H hides the whole HUD (status and controls) for clean video capture.</summary>
        protected bool HudVisible = true;
        KeyboardState _prevKeys;

        /// <summary>Build the world, register ISimSystems on the clock and set the camera target.</summary>
        protected abstract void InitializeDemo();
        protected virtual void UpdateDemo(GameTime gameTime) { }
        protected virtual void DrawDemo(GameTime gameTime) { }
        protected virtual IEnumerable<string> OverlayLines() { yield break; }

        /// <summary>Demo-specific keyboard help, one "KEY = Action" per line. Common keys are added by the host.</summary>
        protected virtual IEnumerable<string> ControlLines() { yield break; }
        protected virtual ulong StateHash() => 0;

        protected override void LoadContent()
        {
            ParseArgs(); // after the subclass constructor, so HandleArg can use its fields
            if (_maxFrames >= 0)
            {
                // Scripted runs use a fixed 1/60 s step anyway, so there is no reason to wait for real time or vsync.
                IsFixedTimeStep = false;
                _graphics.SynchronizeWithVerticalRetrace = false;
                _graphics.ApplyChanges();
            }
            Window.Title = Title;
            _sprites = new SpriteBatch(GraphicsDevice);
            _overlay = new DebugOverlay(GraphicsDevice);
            VoxelFx = new VoxelEffect(Content.Load<Effect>("VoxelEffect"));
            Particles = new ParticleController(GraphicsDevice, VoxelFx);
            Clock = new SimClock(Seed);
            World = CreateWorld();
            // Engine lighting quirk: top faces light only with a positive Y sun component (see Demos/README.md).
            World.SunDirection = Vector3.Normalize(new Vector3(-0.4f, 1f, -0.3f));
            World.SunColor = new Color(150, 145, 130);
            World.AmbientColor = new Color(90, 90, 110);
            Camera = new DemoCamera(GraphicsDevice.Viewport.AspectRatio, new Vector3(8f, 2f, 8f));
            if (_telemetryPath != null) { _sink = JsonLinesSink.ToFile(_telemetryPath); _sink.Attach(Telemetry); }
            InitializeDemo();
            UpdateWorldMeshesNow();
        }

        /// <summary>Builds every allocated chunk mesh immediately (initial load). SetVoxel does not queue rebuilds, so this walks all chunks.</summary>
        protected void UpdateWorldMeshesNow() => World.UpdateWorldMeshes();

        protected override void Update(GameTime gameTime)
        {
            var k = Keyboard.GetState();
            if (k.IsKeyDown(Keys.Escape)) Exit();
            if (k.IsKeyDown(Keys.Tab) && !_prevKeys.IsKeyDown(Keys.Tab)) ShowTelemetry = !ShowTelemetry;
            if (k.IsKeyDown(Keys.H) && !_prevKeys.IsKeyDown(Keys.H)) HudVisible = !HudVisible;
            _prevKeys = k;

            // A fixed frame time under --frames keeps runs reproducible.
            var effective = _maxFrames >= 0 ? new GameTime(gameTime.TotalGameTime, TimeSpan.FromSeconds(1 / 60.0)) : gameTime;

            if (!Paused) Clock.Advance(effective.ElapsedGameTime.TotalSeconds);
            Telemetry.Tick = Clock.Tick;
            UpdateDemo(effective);
            Camera.Update(effective, World);
            World.ProcessRebuildQueue(effective.ElapsedGameTime.TotalMilliseconds);
            Particles.Update(effective, Camera, World);

            Telemetry.Gauge("rebuild queue", World.PendingRebuilds);
            Telemetry.Gauge("dropped ticks", Clock.DroppedTicks);

            if (_maxFrames >= 0 && ++_frame >= _maxFrames) { FinishRun(); Exit(); }
            base.Update(gameTime);
        }

        void FinishRun()
        {
            if (_printHash) Console.WriteLine($"hash {StateHash():x16} tick {Clock.Tick}");
            if (_sink != null) { _sink.WriteSnapshot(Telemetry); _sink.Dispose(); _sink = null; }
        }

        protected override void Draw(GameTime gameTime)
        {
            bool shoot = _screenshotPath != null && _maxFrames >= 0 && _frame + 1 >= _maxFrames;
            if (shoot)
            {
                _shot ??= new RenderTarget2D(GraphicsDevice, GraphicsDevice.PresentationParameters.BackBufferWidth,
                    GraphicsDevice.PresentationParameters.BackBufferHeight, false, SurfaceFormat.Color, DepthFormat.Depth24);
                GraphicsDevice.SetRenderTarget(_shot);
            }

            DrawScene(gameTime);

            if (shoot)
            {
                GraphicsDevice.SetRenderTarget(null);
                using (var fs = File.Create(_screenshotPath)) _shot.SaveAsPng(fs, _shot.Width, _shot.Height);
                _sprites.Begin();
                _sprites.Draw(_shot, Vector2.Zero, Color.White);
                _sprites.End();
            }
            base.Draw(gameTime);
        }

        void DrawScene(GameTime gameTime)
        {
            GraphicsDevice.Clear(ClearColor);
            GraphicsDevice.DepthStencilState = DepthStencilState.Default;
            GraphicsDevice.BlendState = BlendState.Opaque;
            GraphicsDevice.RasterizerState = RasterizerState.CullNone;

            VoxelFx.SetSun(World.SunDirection, World.SunColor, World.AmbientColor);
            World.ClearPointLights();
            RegisterLights(World);
            var lights = World.PointLights;
            for (int i = 0; i < lights.Count && i < 8; i++)
                VoxelFx.SetPointLight(i, lights[i].Position, lights[i].Color, lights[i].Radius, lights[i].Intensity);
            VoxelFx.CommitPointLights(System.Math.Min(lights.Count, 8));
            VoxelFx.SetTint(Vector3.One);
            VoxelFx.Apply(Camera.WorldMatrix, Camera.ViewMatrix, Camera.ProjectionMatrix);

            for (int z = 0; z < World.Z_CHUNKS; z++)
                for (int y = 0; y < World.Y_CHUNKS; y++)
                    for (int x = 0; x < World.X_CHUNKS; x++)
                    {
                        Chunk c = World.Chunks[x, y, z];
                        if (c == null || c.VertexArray == null || c.QuadCount == 0) continue;
                        GraphicsDevice.DrawUserIndexedPrimitives(PrimitiveType.TriangleList, c.VertexArray, 0, c.QuadCount * 4, c.IndexArray, 0, c.QuadCount * 2);
                    }

            DrawDemo(gameTime);
            VoxelFx.SetFullbright();
            Particles.Draw();

            if (HudVisible)
            {
                _sprites.Begin();
                // The help panel sits on the right; the status column on the left wraps its lines so it never runs underneath.
                var controls = new List<string>(ControlLines());
                controls.AddRange(new[] { "ARROWS = Orbit", $"{Camera.ZoomInKey} / {Camera.ZoomOutKey} = Zoom", "Q / E = Height", "TAB = Details", "H = Hide HUD", "ESC = Quit" });
                int panelChars = 0;
                foreach (var c in controls) panelChars = System.Math.Max(panelChars, c.Length);
                int panelPixels = panelChars * 6 * _overlay.Scale + 16 + 4;
                _overlay.MaxChars = _overlay.CharsThatFit(GraphicsDevice.Viewport.Width - panelPixels - 12);
                _overlay.Draw(_sprites, OverlayLines(), ShowTelemetry ? Telemetry : null);
                _overlay.DrawPanel(_sprites, controls, GraphicsDevice.Viewport.Width);
                _sprites.End();
            }
        }

        /// <summary>Add point lights for this frame (fire, etc).</summary>
        protected virtual void RegisterLights(VoxelWorld world) { }

        protected override void UnloadContent()
        {
            _sink?.Dispose();
            base.UnloadContent();
        }
    }
}
