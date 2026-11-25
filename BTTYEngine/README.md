![BTTY Engine - Logo](btty-engine.png)

# BTTYEngine Developer Guide

BTTYEngine is a simple voxel game engine that is built on [MonoGame](https://monogame.net/).

 [`VoxelShooter/README.md`](../VoxelShooter/README.md) is the first demo, but the engine is (hopefully) designed to be used by any MonoGame project via a `<ProjectReference>`.

---

## Getting started

Add a project reference from your game project to `BTTYEngine.csproj`:

```xml
<ProjectReference Include="..\BTTYEngine\BTTYEngine.csproj" />
```

---

## 3D audio helpers

For games that need positional sound, the engine includes a small reusable 3D audio layer built on MonoGame's `AudioListener`/`AudioEmitter` APIs.

```csharp
using BTTYEngine;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;

var audio = new Audio3DManager(content);
var emitter = new SpatialEmitter
{
    Position = new Vector3(10f, 0f, 0f),
    Forward = Vector3.Forward,
    Up = Vector3.Up,
};

audio.RegisterSound("explosion", "Audio/explosion");
audio.SetListener(camera.Position, camera.Forward, camera.Up, cameraVelocity);
audio.PlayOneShot("explosion", emitter, volume: 0.9f);
audio.Update();
```

The reusable pieces are:

- `IAudioEmitter` for any world object that emits sound
- `SpatialEmitter` for a simple positional emitter
- `Audio3DManager` for registering sounds, updating 3D attenuation, and playing one-shots
- `TestToneFactory` for generating procedural fallback tones when a content asset is missing

These are intentionally generic and do not hardcode gameplay-specific cues such as dog, cat, or dragon sounds. Your game can register its own names and content assets without pulling in a demo scene.

---

## Camera system

### The interface

Every camera implements `ICamera`, which gives you:

| Member | What it's for |
|--------|---------------|
| `ViewMatrix` / `ProjectionMatrix` | Drop straight into a `BasicEffect` or custom shader |
| `BoundingFrustum` | Ready for frustum culling (call `.Intersects(sphere)`) |
| `Position` / `Target` | Drive where the camera sits and what it tracks |
| `Update(GameTime, VoxelWorld)` | Call once per frame |
| `TriggerShake(float)` | Kick off a screen-shake of the given amplitude (world units) |

### Concrete cameras

All four extend `BaseCamera`, which handles screen-shake and the shared matrix/frustum state.

| Class | Projection | Good for |
|-------|-----------|----------|
| `SideScrollingCamera` | Orthographic | Classic side-scroller |
| `IsometricCamera` | Orthographic | 45° isometric view |
| `FirstPersonCamera` | Perspective | First-person |
| `TopDownCamera` | Orthographic | Top-down / minimap style |

Construct any of them with the `GraphicsDevice` and starting `Viewport`, set `Position` and `Target`, then call `Update` each frame.

```csharp
var camera = new SideScrollingCamera(GraphicsDevice, GraphicsDevice.Viewport);

// Position is the scene focus point that the camera tracks. The eye sits at Position + Offset (default Z+95).
// Set Target = Position on startup so the camera doesn't drift before the first Update().
camera.Position = new Vector3(scrollX, worldCentreY, 0f);
camera.Target   = camera.Position;
```

### Smooth transitions with CameraTransitionManager

Pass your cameras to a `CameraTransitionManager` and the rest of your code never needs to know a transition is happening:

```csharp
var manager = new CameraTransitionManager(sideCamera);

// Switch cameras with a 1.5-second smoothstep blend
manager.TransitionTo(isoCamera, durationSeconds: 1.5f);

// Each frame, update and read matrices as normal
manager.Update(gameTime, world);
drawEffect.View       = manager.ViewMatrix;
drawEffect.Projection = manager.ProjectionMatrix;
```

`manager.IsTransitioning` is `true` while the blend is playing. `manager.ActiveCamera` returns the camera that's currently in full control.

### Screen-shake

Call `TriggerShake` on either a camera directly or the manager:

```csharp
cameraManager.TriggerShake(5f); // 5 world-units peak amplitude
```

The shake decays at 15% per frame and won't cancel an in-progress shake. It takes the maximum of the two. The shake should work through transitions too.

---

## Input

`InputManager<TAction>` is a game-agnostic input system, inspired by SDL3's. 
The engine never hardcodes a single key, your game defines its own action enum and builds a binding table. Any combination of keyboard keys, gamepad buttons, gamepad analogue axes, mouse buttons, mouse analogue axes, and touch gestures can be bound to the same action.

### Step 1:Define your action enum

```csharp
// In your game project (not in BTTYEngine)
public enum MyAction
{
    MoveLeft, MoveRight, MoveUp, MoveDown,
    Fire, Quit,
    ZoomIn, ZoomOut,
}
```

### Step 2:Create the manager

```csharp
InputManager<MyAction> input = new InputManager<MyAction>();
```

### Step 3:Bind physical inputs in `LoadContent`

**Keyboard keys** one or more keys per call, all map to the same action:

```csharp
input.Bind(MyAction.MoveUp,    Keys.W, Keys.Up);
input.Bind(MyAction.MoveDown,  Keys.S, Keys.Down);
input.Bind(MyAction.MoveLeft,  Keys.A, Keys.Left);
input.Bind(MyAction.MoveRight, Keys.D, Keys.Right);
input.Bind(MyAction.Fire,      Keys.Space);
input.Bind(MyAction.Quit,      Keys.Escape);
```

**Gamepad buttons:**

```csharp
input.Bind(MyAction.Fire, Buttons.A);
input.Bind(MyAction.Quit, Buttons.Back);
```

**Gamepad analogue axes** (`sign` is `+1` for positive direction, `-1` for negative):

```csharp
// Left stick horizontal → MoveLeft / MoveRight
input.BindAxis(MyAction.MoveRight, GamePadAxis.LeftStickX,  1f);
input.BindAxis(MyAction.MoveLeft,  GamePadAxis.LeftStickX, -1f);

// Left stick vertical → MoveUp / MoveDown
input.BindAxis(MyAction.MoveUp,   GamePadAxis.LeftStickY,  1f);
input.BindAxis(MyAction.MoveDown, GamePadAxis.LeftStickY, -1f);

// Right trigger → Fire (with a 0.1 deadzone)
input.BindAxis(MyAction.Fire, GamePadAxis.RightTrigger, 1f, 0.1f);
```

Available `GamePadAxis` values: `LeftStickX`, `LeftStickY`, `RightStickX`, `RightStickY`, `LeftTrigger`, `RightTrigger`.

**Mouse buttons:**

```csharp
input.Bind(MyAction.Fire,    MouseButton.Left);
input.Bind(MyAction.ZoomIn,  MouseButton.X1);
```

Available `MouseButton` values: `Left`, `Right`, `Middle`, `X1`, `X2`.

**Mouse analogue axes** (frame-relative deltas, not cumulative):

```csharp
// Scroll wheel → zoom
input.BindMouseAxis(MyAction.ZoomIn,  MouseAxis.ScrollWheel,  1f);
input.BindMouseAxis(MyAction.ZoomOut, MouseAxis.ScrollWheel, -1f);
```

Available `MouseAxis` values: `DeltaX`, `DeltaY`, `ScrollWheel`.

**Touch gestures:**

```csharp
// Automatically enables the gesture on TouchPanel
input.BindGesture(MyAction.Fire, GestureType.Tap);
```

### Step 4: Frame lifecycle

Call these at the top and bottom of `Update()`:

```csharp
input.Update();
// ... your Update() logic ...
```

### Step 5: Query actions

**Digital held / pressed:**

```csharp
if (input.IsHeld(MyAction.Fire))
    projectile.Fire();

if (input.IsPressed(MyAction.Quit))   // rising-edge only: true for one frame
    Exit();
```

`IsHeld` is true for every frame the binding is active. `IsPressed` is true only on the first frame it becomes active.

**Analogue value (0 – 1 for sticks/triggers; unbounded for mouse delta):**

```csharp
float throttle = input.GetValue(MyAction.Fire);   // 0..1 from trigger or 1.0 from button
```

**2D vector from four directional actions:**

```csharp
// Works seamlessly whether the actions are bound to keys, buttons, or analogue sticks
Vector2 move = input.GetAxis2D(MyAction.MoveLeft, MyAction.MoveRight,
                                MyAction.MoveDown, MyAction.MoveUp);
```

### Direct positional queries (mouse & touch)

These are not mapped to actions, instead use them for UI, camera look, virtual joysticks, etc.

```csharp
Point   cursor = input.GetMousePosition();     // screen-space pixel position
Vector2 delta  = input.GetMouseDelta();        // pixels moved this frame (+X right, +Y down)
int     scroll = input.GetMouseScrollDelta();  // +ve = scrolled up, -ve = scrolled down

IReadOnlyList<TouchPoint> touches = input.GetTouches();
foreach (var t in touches)
{
    // t.Id        — unique contact identifier
    // t.Position  — screen-space position
    // t.Delta     — movement since last frame
    // t.State     — Pressed / Moved / Released / Invalid
}
```

### Escape hatch

If you need the raw MonoGame state beyond what the API exposes:

```csharp
KeyboardState  kb  = input.CurrentState.KeyState;
GamePadState   pad = input.CurrentState.PadState;
MouseState     ms  = input.CurrentState.MouseState;
TouchCollection tc = input.CurrentState.Touches;
```

---

## Physics

BTTYEngine wraps [BepuPhysics 2.4.0](https://github.com/bepu/bepuphysics2) behind `PhysicsManager`, which runs single-threaded, which is fine for smaller games. I may look into making it multi-threaded down the line, if more complex games require it. 

```csharp
// Startup
var physics = new PhysicsManager();
physics.Initialize();   // sets PhysicsManager.Instance

// In Update() pass your real delta time
physics.Step((float)gameTime.ElapsedGameTime.TotalSeconds);

// Cleanup
physics.Dispose();
```

`PhysicsManager.Instance` is available statically anywhere you need to add or query bodies directly via `PhysicsManager.Instance.Simulation`.

### Collision events

BEPU callbacks run on the main thread (for now). BTTYEngine queues collision pairs and lets you process them safely on the main thread via `CollisionEventHandler`:

```csharp
CollisionEventHandler.Instance.ProcessPending(evt =>
{
    var a = EntityRegistry.Instance.FindByHandle(evt.A);
    var b = EntityRegistry.Instance.FindByHandle(evt.B);
    a?.OnCollision(b);
    b?.OnCollision(a);
});
```

---

## Voxel world

`VoxelWorld` is a 3-D grid of `Chunk` objects. Each chunk builds VertexArray/IndexArray s and draws them via DrawUserIndexedPrimitives; the game loop asks for `BoundingFrustum.Intersects(chunk.boundingSphere)` before drawing, so off-screen chunks cost nothing.

```csharp
var world = new VoxelWorld(widthInChunks, heightInChunks, depthInChunks);

// Copy a VoxelSprite into the world at voxel coordinates
world.CopySprite(tileX * Chunk.X_SIZE, tileY * Chunk.Y_SIZE, 0, sprite);

// Rebuild dirty chunk meshes (call after making changes)
world.UpdateWorldMeshes();

// Each frame
world.Update(gameTime, cameraManager);
```

Voxel geometry is stored in `.bvx` files, a custom binary format that converts MagicaVoxel (`.vox`) files into a GPU-friendly layout. Load them with `BvxLoader.LoadSprite`.

---

## Particles

`ParticleController` manages a pool of `ParticleCube` instances that fly out on impact, fade, and return to the pool automatically.

```csharp
var particles = new ParticleController(GraphicsDevice, voxelEffect);

// Spawn a burst (position, velocity, size, colour, lifetime ms, loop)
particles.Spawn(position, velocity, 0.5f, Color.OrangeRed, 800, false);

// Each frame
particles.Update(gameTime, cameraManager, world);
particles.Draw();
```

### Pseudo-3D fire (stacked 2D Doom-style propagation)

`FireManager` + `FireEmitter` provide a reusable fire simulation that runs stacked 2D layers (cheap pseudo-3D), and can emit both fire particles and point lights.

```csharp
var particles = new ParticleController(GraphicsDevice, voxelEffect);
var fire = new FireManager();

var campfire = fire.AddEmitter(width: 16, height: 18, depthLayers: 5,
                               position: new Vector3(20f, 10f, 2f));
campfire.SourceStrength = 0.95f;
campfire.ParticleSpawnRate = 85f;

// Each frame (before particles.Update is ideal)
fire.Update(gameTime, particles);

// During light registration
world.ClearPointLights();
fire.RegisterPointLights(world);
```

The simulation can be tuned per-emitter:
- `DecayMax`, `HorizontalDrift` control flame shape and turbulence
- `LayerBleed` controls how strongly neighboring depth layers exchange heat
- `SourceStrength` (0-1) controls overall heat output
- `ParticleSpawnRate` and `MaxParticlesPerFrame` control visual density/perf

For impact-driven fire that burns and peters out automatically:

```csharp
fire.SpawnTemporaryImpactFire(
    position: impactPosition,
    strength: 1f,
    durationMs: 1400f,
    fadeOutMs: 900f);
```

---

## Coordinate convention

Y-up, right-handed. The camera sits on the +Z axis and looks toward −Z. World units are in voxels; one voxel = `Voxel.SIZE` (check the constant for the current value).

---

## Architecture draft specs (handoff docs)

These specs are intended to be stable handoff documents for future agents and contributors:

- [Osmosis.md](./Docs/FutureEnhancements/Osmosis.md) — dynamic capability/interaction streaming architecture
- [Fluids.md](./Docs/FutureEnhancements/Fluids.md) — water simulation integration architecture (C# solver + BEPU coupling)
