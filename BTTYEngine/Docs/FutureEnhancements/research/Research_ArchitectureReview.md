# BTTYEngine Architecture Review and Integration Plan

Status: Research note v0.1 (read-only review, no code changed)
Scope: Chemistry (ChemistryEngine_BotW.md), Fluids (Fluids.md), Osmosis (Osmosis.md), Procedural Animation (ProceduralAnimation_Feasibility.md)
Legend: **[V]** verified by reading the cited file; **[I]** inferred or from general knowledge, not run or confirmed here.
Paths are relative to the repo root `/Users/dominique/Projects/VoxelShooter` unless noted. No builds or tests were run.

---

## 0. Summary and recommendation

1. The engine is a small, single-threaded, variable-timestep MonoGame library with several global singletons and one shared unseeded RNG. Nothing in it is a fixed-step, deterministic simulation today. The only fixed-step loop is private to `FireManager` (33 ms accumulator, `BTTYEngine/FireManager.cs:24,123-132`) [V].
2. All four specs promise "deterministic fixed-step" behaviour (Fluids.md section 7 rule 1, Osmosis.md section 7 rule 3). That promise needs three small shared pieces first, in this order:
   - a `SimClock` (one accumulator, systems tick at integer divisors of a base rate),
   - a seedable `SimRng` (replace `Helper.Random` inside sim code only),
   - a `DefinitionDb` (JSON, loaded from a `Stream`, string ids mapped to byte ids at load).
3. Put all new simulation code in a **GraphicsDevice-free** layer inside BTTYEngine (`BTTYEngine/Sim/`, `Defs/`, `Diagnostics/`), with rendering as thin adapters. This is what makes headless tests and a headless runner possible, and it costs almost nothing.
4. Use **JSON via System.Text.Json (source generated), not the MonoGame content pipeline**, for rule and definition data. Reasons in section 2.2.
5. Create `Demos/Demos.sln` (separate DesktopGL `Exe` projects, one per feature) plus `Tests/BTTYEngine.Tests` (xUnit) **outside the `BTTYEngine/` folder**. A test project placed inside `BTTYEngine/` would be globbed into the engine assembly by the SDK [V: `BTTYEngine/BTTYEngine.csproj` has no `EnableDefaultCompileItems=false`].
6. Biggest technical risks, in order: (a) `VoxelWorld.SetVoxelActive` queues up to 27 chunk rebuilds per voxel and rebuilds only one chunk per 10 ms (`VoxelWorld.cs:84-95,224-230`), which a spreading fire will saturate; (b) `ParticleController` is capped at 300 particles with a linear spawn scan (`ParticleController.cs:10,97-119`), so it cannot render fluids; (c) CI and build hygiene (section 5.1) will break the first time a new project is added.
7. Recommended order: **Phase 0 foundations (clock, RNG, defs, telemetry, test project)**, then Chemistry on a flat patch, then Fluids on a CPU solver with a particle-sprite renderer of its own, then Osmosis (pure data plus resolver, almost no engine coupling, cheap), then Animation (needs a renderer spike first). One note on order: Osmosis is the cheapest feature by far and has no dependency on Fluids; if momentum is needed it can move ahead of Fluids without harm (section 5.3).

---

## 1. Current architecture map

### 1.1 Layout [V]

| Area | Files | Notes |
|---|---|---|
| Engine library | `BTTYEngine/BTTYEngine.csproj` | `net10.0`, `BepuPhysics 2.4.*`, `MonoGame.Framework.DesktopGL 3.8.5.4405-develop` with `PrivateAssets=All`. No content pipeline, no JSON package, no test project. |
| Engine props | `BTTYEngine/Directory.Build.props` | Only `Version 0.2.0-alpha`. Applies to everything under `BTTYEngine/`. |
| Game | `VoxelShooter/Core/Core.csproj` (class library, refs engine, `Dependencies/TiledLib`), `Desktop/`, `Windows/`, `Android/`, `iOS/` heads | Heads use `MonoGame.Content.Builder.Task 3.8.5.4405-develop`, one shared `Core/Content/VoxelShooter.mgcb`. |
| Tools | `Tools/VxsToVox`, `Tools/VoxToBvx`, `Tools/VoxSplit` (new, untracked) | Plain `net10.0` `Exe`, `Nullable` and `ImplicitUsings` on. No MonoGame reference. |
| Dependencies | `Dependencies/TiledLib` (net8.0), `Dependencies/TiledContentPipeline` | Content pipeline extension for `.tmx`. |

The engine has **no** SpriteFont, no font loading, no `Game` subclass, and no content assets of its own; `VoxelEffect.fx` lives in the game (`VoxelShooter/Core/Content/VoxelEffect.fx`, built at `VoxelShooter.mgcb:81-85`) [V].

### 1.2 Update and draw flow (VoxelShooter, the only consumer)

Update (`VoxelShooter/Core/VoxelShooter.cs:306-462`) [V]:

1. `inputManager.Update()` (line 308), early-outs for pause, death and explosion states (lines 313-350, each duplicates a subset of the frame).
2. Hero input, then `physicsManager.Step((float)gameTime.ElapsedGameTime.TotalSeconds)` (line 414): **variable dt**, BEPU guards only dt<=0 (`Physics/PhysicsManager.cs:42-46`).
3. `CollisionEventHandler.Instance.ProcessPending(...)` dispatches entity collisions on the game thread (lines 417-422).
4. `cameraManager.Update`, `gameWorld.Update` (one chunk mesh rebuild per call at most, frustum visibility), then hero, enemies, projectiles.
5. `fireManager.Update(gameTime, particleController)` (line 454), `particleController.Update` (455), powerups, starfield.

Draw (`VoxelShooter.cs:469-584`) [V]: starfield; `gameWorld.ClearPointLights()`; projectiles, fire and particles each call `RegisterPointLights(gameWorld)`; up to **8** lights are pushed to the shader (`VoxelWorld.cs:36`, `VoxelEffect.cs:16`); chunk meshes drawn with `DrawUserIndexedPrimitives` straight from `Chunk.VertexArray` (line 500; no vertex buffers, CPU arrays each draw); then hero, enemies, projectiles, particles, powerups; then `SpriteBatch` HUD. I did not review the rest of Draw in depth.

### 1.3 Ownership and singletons [V]

| Singleton or global | Where | Consequence for new work |
|---|---|---|
| `PhysicsManager.Instance` (set in `Initialize`) | `Physics/PhysicsManager.cs:16,29` | Last-created wins. Tests and demos must not run two at once. |
| `FireManager.Instance` (set in ctor) | `FireManager.cs:17,31` | Same. |
| `ParticleController.Instance` (set in ctor, needs `GraphicsDevice`) | `ParticleController.cs:12,35` | `VoxelWorld.Explode` dereferences it (`VoxelWorld.cs:141`), so `Explode` NREs headless. |
| `CollisionEventHandler.Instance` (static readonly, `ConcurrentQueue`) | `Physics/CollisionEventHandler.cs:13,15` | Shared across tests; queue not reset between them. |
| `EntityRegistry.Instance` (game side) | `VoxelShooter/Core/EntityRegistry.cs:12` | Maps `BodyHandle` to entity. |
| `Helper.Random` (static, unseeded `new Random()`) | `Helper.cs:11` | Used by fire (`FireEmitter.cs:117-123,157,177,181`), explosions (`ParticleController.cs:87-93`, `VoxelWorld.cs:139-141`), Asteroid (`VoxelShooter/Core/Enemies/Asteroid.cs:19-21`). Not seedable per system, so no replay. |
| `BaseCamera.shakeRng` (static `System.Random`) | `Camera/BaseCamera.cs:25` | Separate RNG; cosmetic, can stay. |

Ownership is by the `Game` subclass: it news `PhysicsManager`, `FireManager` and so on and calls their `Update` (`VoxelShooter.cs:211,226`). There is no shared service container or system list.

### 1.4 Threading [V unless marked]

- BEPU is created with `Simulation.Create(bufferPool, narrowCallbacks, poseCallbacks, SolveDescription(4, 1))` and no `IThreadDispatcher` (`PhysicsManager.cs:32-36`), so it steps on the calling thread [V]. The comment at `CollisionEventHandler.cs:17` says "Bepu worker threads" while the README says main thread (README Physics section); the code agrees with the README (single thread) and the `ConcurrentQueue` is a harmless safeguard. If a dispatcher is ever added, `OnContact` is already queue-based.
- Contact events only fire for **Dynamic vs Dynamic** pairs (`CollisionEventHandler.cs:20-24`), and the callback returns after queuing for every manifold (`NarrowPhaseCallbacks.cs:39`). Static terrain contacts are never reported. Chemistry's "collision applies fire to contacted voxel" (ChemistryEngine_BotW.md 3.4) therefore needs a different path (voxel overlap queries, not BEPU contacts).
- `PoseIntegratorCallbacks` has zero gravity (`PhysicsManager.cs:35`) and `Gravity` is a field on a struct callback; per-body forces (buoyancy, heat lift) are possible through `IntegrateVelocity` or direct `Bodies.ApplyImpulse` [I for the exact BEPU call, API exists in 2.4].
- Mesh building is single threaded with static shared scratch buffers (`Voxel/Chunk.cs:28-29`), so chunk meshing cannot be parallelised without changing that [V].
- `VoxelWorld.DoAsyncUpdate` is an empty stub (`VoxelWorld.cs:194-198`).

### 1.5 Allocation and performance habits [V]

- Good: fire uses preallocated `int[]` grids and a ping-pong scratch (`FireEmitter.cs:22-23,79-81`), particles are a pooled array (`ParticleController.cs:40-41`), mesh scratch arrays are static, point-light staging arrays are preallocated (`VoxelEffect.cs:21-24`).
- Bad for new systems:
  - `Chunk.Voxels` is a rank-3 `Voxel[,,]` (16x16x32 = 8192 voxels per chunk, `Chunk.cs:9-12`), slower to index than a flat array. `Voxel` is a 9-byte struct (bool, six colour bytes, `Destructable`, `Type`; `Voxel.cs:18-34`), `GetVoxel` returns a copy and returns `new Voxel()` out of bounds (`VoxelWorld.cs:233-239`).
  - `VoxelWorld.GetChunkAtWorldPosition` **creates** chunks on read (`VoxelWorld.cs:276-277`), so a neighbour probe near the edge of used space allocates a 82 KB chunk.
  - `SetVoxelActive` queues the chunk and all 26 neighbours (`VoxelWorld.cs:224-230`); the queue is deduplicated with a `HashSet` but only one chunk is meshed per call, and only if 10 ms of frame time has accumulated since the last rebuild (`VoxelWorld.cs:83-95`). Roughly one rebuild per frame at best. A fire front converting voxels continuously will build an unbounded backlog.
  - `ParticleController` rebuilds all cube geometry every 10 ms of accumulated time (`:56-68`), `Spawn` is an O(300) scan (`:103-116`), `Particle.Update` does `Position += Speed` with no dt (`Particle.cs:48`), so particle speed is frame-rate dependent.
  - `Helper.GetRotationMatrix` and `FaceMatrix` normalise zero vectors without guards (`Helper.cs:139-165`); not a blocker, but IK code should not reuse them.
- Fire (`FireEmitter.cs`) is the model for a cheap stylised sim: a per-cell stochastic cellular automaton, 30 Hz, 3 steps max per frame, `FireManager.cs:24-25`.

### 1.6 Voxel data and where "material" would live [V]

- `Voxel.Type` is a `byte` enum `VoxelType {Ground, Tree, Leaf, Water, Prefab}` (`Voxel.cs:9-16`) and drives collision (`VoxelWorld.CanCollideWith`, `:284-299`). `Water` exists as a type but is not simulated.
- `SpriteVoxel` has only `Active` and `Color` (`SpriteVoxel.cs:14-15`); `CopySprite` stamps sprites into the world as `Prefab` with a derived darker side colour (`VoxelWorld.cs:173`). Any material identity on sprites is lost on stamp.
- Coordinates: `CopySprite` swaps y and z (`VoxelWorld.cs:173`), matching the March 2026 Y-axis fix noted in project memory. Do not touch that while adding material data (memory: fix flips and row order together).

### 1.7 Rendering contract [V]

`VoxelEffect` wraps one effect with sun, ambient, 8 point lights, tint and WVP (`VoxelEffect.cs`). Chunk and particle drawing go through `VertexPositionNormalColor` (`Voxel/VertexPositionNormalColor.cs`). `VoxelRendering_Handoff.md` (659 lines) plans a GPU compute ray-tracing path (phases 0-5, headings at lines 320-566). Per its own title it is a plan, not implemented. **Interaction to respect**: if a compute or SVO renderer lands, material data stored per voxel and a "dirty voxel" feed will matter; keep the voxel-change notification (section 2.5) renderer-agnostic.

### 1.8 Input, camera, audio [V]

- `InputManager<TAction>` is generic over a game enum and polled once per frame (`Input/InputManager.cs:15,269`). Demos will each define their own tiny action enum; do not add engine-level actions.
- Cameras are `ICamera` with `Update(GameTime, VoxelWorld)` (`Camera/ICamera.cs:34`), perspective and orthographic variants. `FirstPersonCamera` is modified in the working tree (git status), so check for conflicts before a demo depends on it.
- `Audio3DManager` needs a `ContentManager` (`Audio/Audio3DManager.cs:18`); out of scope for headless tests.

### 1.9 Handoff docs [V]

- `VoxelShooter/VoxelShooter_Handoff.md` (149 lines): level system, TMX `AlignGroup`, `CameraMode {Forward, Side}`; nothing sim-related.
- `VoxelShooter/VoxelRendering_Handoff.md`: see 1.7.

---

## 2. Cross-cutting design (minimal)

### 2.1 Shared fixed-step simulation clock

**Problem.** Fluids needs 60-120 Hz stability, Chemistry wants 10-30 Hz, Fire already runs 30 Hz, BEPU runs at render dt, Osmosis resolves per frame, Animation is per render frame (it must interpolate). Four ad-hoc accumulators would drift apart and make replays impossible.

**Design (about 80 lines of code).** In `BTTYEngine/Sim/`:

```csharp
public interface ISimSystem { string Name { get; } int Divisor { get; } void Step(in SimStep s); }
public readonly record struct SimStep(long Tick, float Dt, ulong Seed);
public sealed class SimClock {
    public const int BaseHz = 120;          // base tick; 1/120 s
    public long Tick { get; private set; }
    public int MaxStepsPerFrame = 4;        // spiral-of-death guard, as FireManager does today
    public void Add(ISimSystem sys);        // registration order = execution order (deterministic)
    public int Advance(double elapsedSeconds);  // returns steps run, fills telemetry
    public float Alpha { get; }             // leftover fraction for render interpolation
}
```

- Systems run when `Tick % Divisor == 0` with `Dt = Divisor / BaseHz`. Suggested: Fluids divisor 2 (60 Hz, 1 for "high"), BEPU divisor 2, Chemistry divisor 8 (15 Hz) to 4 (30 Hz, matches Fire's 33 ms), Osmosis divisor 4 (30 Hz; hysteresis makes this safe), Animation not on the clock for sampling, only for modifiers that need determinism (it reads `Alpha`).
- Execution order is explicit registration order. Recommended: Input snapshot, Chemistry, Fluids, BEPU (`PhysicsManager.Step(fixedDt)`), coupling (reads BEPU after step, writes impulses before next), Osmosis, then render-frame work (Animation, particles). This mirrors Fluids.md 9 steps 1-8.
- BEPU: call `PhysicsManager.Step` with the fixed dt from the clock. Do not change `PhysicsManager` itself; the game opts in by driving it from the clock. VoxelShooter keeps its current call until it is migrated.
- Determinism contract to write down: **same binary, same machine class, same seed, same input stream gives bit-identical state at tick N** (tested). Cross-architecture identity is **not** promised [I]: BEPU uses `System.Numerics.Vector<T>` whose width differs by CPU, and floating point contraction can differ between ARM and x64. Fluids.md rule 1 and Osmosis.md rule 3 only need same-platform determinism.
- Existing `FireManager` stays as is for the game; for Chemistry the clock drives `FireEmitter.Step()` directly (it is already a public step method, `FireEmitter.cs:93`) and the manager's accumulator is bypassed. See 2.6 for the one change fire needs.

### 2.2 Data-driven loading: JSON, not content pipeline

Checked facts [V]: MonoGame is `3.8.5.4405-develop` everywhere (engine, Desktop, Android, iOS, Windows csprojs); content builds go through `MonoGame.Content.Builder.Task` plus a root `.config/dotnet-tools.json` (mgcb 3.8.5.4405-develop); the only custom importer is Tiled, which needs a built `TiledContentPipeline.dll` referenced by path in the mgcb (`VoxelShooter.mgcb:13-17`) and has to be built first (CI does this, `.github/workflows/dotnet.yml`). The engine itself references neither the pipeline nor `System.Text.Json` explicitly (it is in-box in `net10.0`).

| Option | For | Against |
|---|---|---|
| **JSON files + `System.Text.Json` source generator** | In-box on net10.0 [V target]. Loadable from a `Stream`, so works in unit tests with no MonoGame at all. Works in a CLI validator. Human diff-able. AOT/iOS safe when source-generated [I]. Hot reload on desktop is trivial. | You own validation and error messages (needed anyway: specs demand "fail loudly", Osmosis.md 7.7 and 13, Fluids.md 7.6). |
| MonoGame content pipeline (custom importer/processor) | Build-time validation. | A pipeline DLL per data type; ties the engine to MGCB; cannot be used from tests or a CLI; the Tiled precedent shows the build-order fragility (net8.0 pipeline DLL referenced by hard path). Pipeline runs on the build host, so a rule-table validator CLI would need a second code path. |
| Hybrid (JSON authored, MGCB `/copy` to ship) | Same files ship identically on desktop, Android and iOS. | Only a packaging step; no new importer. **Recommended for the game**. [I: MGCB `/copy:` is a standard build action.] |

**Decision.** Authoring format is JSON. Loader signature takes a `Stream` (callers open it with `TitleContainer.OpenStream` in games, `File.OpenRead` in tools and tests). Games ship the JSON via MGCB `/copy`; demos copy via `<Content CopyToOutputDirectory>`. Add `JsonSerializerContext` source generation for iOS trimming safety [I].

Validation contract (shared): every loader returns `LoadResult<T>` with a list of `Diagnostic(Severity, FilePath, JsonPointer, Code, Message)`; the game decides whether errors throw. No silent defaults (matches Osmosis.md 13). The same validator code is what the CLI in section 6 calls.

### 2.3 Shared element and material definition

Keep it to one small data model that all three data-driven features read. Do not unify their rule or package schemas.

```
Defs/
  elements.json     [{ "id": "fire", "tags": ["hot","light"], "props": {...} }, ...]
  materials.json    [{ "id": "grass", "tags": ["flammable","organic"], "props": {...}, "voxelType": "Leaf" }, ...]
  rules.chem.json   Chemistry only: [{ "element": "fire", "target": "grass", "result": ... }]
  fluids.json       Fluids profiles; reference element/material ids
  osmosis/*.json    Knowledge packages; reference tags/ids only
```

Runtime types in `BTTYEngine/Defs/`:

- `DefinitionDb`: loads the two shared files, sorts ids ordinally, and assigns **stable byte ids** (0 = none). Exposes `MaterialId`/`ElementId` as `readonly record struct (byte)`, `TryGet(string)`, `Props(id)` as a fixed struct of floats (not a dictionary in the hot path), and `Tags(id)` as a small bitset (up to 64 tags, `ulong`).
- Material props (numeric, all optional with documented defaults): `flammability`, `ignitionTemp`, `burnMs`, `conductive`, `absorbency` (Chemistry "Wet", Osmosis-free), `density` and `porosity` (Fluids buoyancy and seepage), `hardness` (collision/destruct).
- Element props: `heat`, `spreadRadius`, `lightColor`, `extinguishedBy` tags (not a rule engine, just data the rules file may reference).
- **Tags** are the bridge. Chemistry rules can match on tags (`"target": "#flammable"`), Fluids profiles declare which material tags are "solid boundary" vs "absorbent", Osmosis conditions and sources can reference tags (`"requiresMaterialTag": "climbable"`). Tags make the three features interoperate without any of them knowing the others' schemas.

Voxel storage (the one engine data change):

- Add `public byte Material;` to `Voxel` (`Voxel.cs:18`). The struct has no explicit layout; it grows from 9 to 10 bytes (about 8 KB more per chunk) [I, depends on padding; `bool` plus eight bytes]. Keep `VoxelType` for collision; `voxelType` in `materials.json` provides the mapping so existing `CanCollideWith` keeps working. Add the same byte to `SpriteVoxel` and propagate in `CopySprite` (`VoxelWorld.cs:173`), otherwise stamped prefabs are materialless.
- Do not store element state in the voxel. Per Chemistry 3.1 it is a **sparse layer**: a `Dictionary<long, ElementCell>` or per-chunk small list keyed by packed (x,y,z), with an "active list" iterated each tick. Packed key uses the voxel coordinates, not the `Voxel.SIZE` scaled floats (`VoxelWorld.cs:149-161` conversions).
- Authoring path for materials: extend the BVX loader or a sidecar JSON mapping palette colour to material id; do not change `.vox` import in phase 1. Chemistry's first experiment can paint materials by code.

Voxel change notification: `VoxelWorld` has no event today. Add one small `Action<int,int,int>` hook (or a ring buffer of changed cells) written by `SetVoxel` and `SetVoxelActive`. It is needed by Chemistry (burn-out conversion), Fluids (boundary refresh) and any future renderer. This is the only intrusive change in the world class.

### 2.4 Debug overlay and telemetry (minimal)

Fluids.md 12, Osmosis.md 12, and Chemistry's success criterion all require counters and reason strings. One surface serves them.

- `BTTYEngine/Diagnostics/Telemetry`, **not** a static singleton: an instance passed in (or held by the host). Contents:
  - `Counter` registry: named `int/float` gauges registered once (no per-frame allocation), read as arrays.
  - `EventRing`: fixed-size ring of `struct TelemetryEvent(long Tick, ushort SystemId, ushort ReasonCode, int A, int B)`. Reasons are enums per system, formatted to strings only when displayed. Covers "eviction reason", "budget rejection", "winner/loser".
  - `ISimSystem.Report(TelemetryWriter)` optional: system pushes its counters each step.
- `DebugOverlay` (needs `SpriteBatch` and a `SpriteFont` passed in by the host, since the engine owns no font [V]): draws counters, tick, steps per frame, and the last N events. Lives in the Demos shared project in phase 1; moves into the engine only if the game wants it.
- Headless sink: `JsonLinesSink` writes the same counters per tick to a file, used by the runner and by tests (section 4, 6).
- Debug draw (voxel highlight for active cells, particle bounds, point-light radii) is demo-side and optional.

### 2.5 Seam rules (apply to all four features)

1. Sim code must not reference `GraphicsDevice`, `Game`, `ContentManager`, `SpriteBatch`, or `ParticleController`. It may use `Vector3`, `Color`, `Point`, `MathHelper` (pure structs, no device [I]).
2. Sim code takes `SimRng` (a small struct, e.g. xoshiro or PCG, seeded from `SimStep.Seed` mixed with a system id), never `Helper.Random`.
3. Anything that spawns visuals goes through a one-method interface (`IParticleSink.Spawn(...)`) that `ParticleController` implements. Tests supply a recording sink.
4. Sim state is plain arrays and structs, snapshot-able (`ReadOnlySpan<byte> Hash()` per system) so determinism tests and replays can compare cheaply.

### 2.6 What changes in existing code (smallest set)

| Change | File | Size |
|---|---|---|
| Inject `SimRng` (default to an adapter over `Helper.Random` for the game) into `FireEmitter`; stop calling `Helper.Random` directly | `FireEmitter.cs:117-123,157,177,181` | S |
| `IParticleSink` extracted from `ParticleController.Spawn`; `FireEmitter.EmitParticles` takes the interface | `ParticleController.cs:97`, `FireEmitter.cs:104` | S |
| `Voxel.Material` and `SpriteVoxel.Material`; thread through `SetVoxel` and `CopySprite` | `Voxel.cs`, `SpriteVoxel.cs`, `VoxelWorld.cs:173,200` | S-M |
| Voxel-changed hook | `VoxelWorld.cs:200,214` | S |
| Guard `Explode` against null `ParticleController.Instance` | `VoxelWorld.cs:141` | S |
| Bound mesh rebuilds per frame (budget, not one-per-10 ms) and an option to skip neighbour queueing when only a colour or tint changes | `VoxelWorld.cs:83-95,224-230` | M |

Nothing here changes game behaviour if defaults are preserved; each is independently committable.

---

## 3. Demos solution

### 3.1 Why a new solution

The repo has two overlapping solutions [V]:

- Root `VoxelShooter.sln`: Dependencies (Tiled), BTTYEngine, Core, Desktop, Windows, Android, iOS heads, Tools (VxsToVox, VoxToBvx). It does **not** list `Tools/VoxSplit` (new, untracked) [V from grep of project lines].
- `VoxelShooter/VoxelShooter.sln`: Core, Desktop, iOS, Android, Windows heads only (no engine, no tools, no Tiled dependency) [V]. The inner one is untracked in the git status snapshot (`?? VoxelShooter/VoxelShooter.sln`), the root one is not listed, so it is presumably tracked [I].
- Root solution project GUIDs look hand-made (`A1B2C3D4-...`) [V]; harmless but easy to collide if copied.

Recommendation: leave both alone; treat the **root** `.sln` as the canonical "everything" solution (add `Tests/` and later a `Demos` solution folder reference only if you want one IDE session), and decide whether to delete the inner one (it is a convenience for opening only the game). Do not add demos to either of them by default: demos need `DesktopGL` only, and the root solution builds Android and iOS heads that fail on hosts without those workloads [I]. A separate `Demos/Demos.sln` keeps `dotnet build Demos/Demos.sln` fast and workload-free.

### 3.2 Proposed tree

```
Demos/
  Demos.sln
  Directory.Build.props           net10.0, MonoGame DesktopGL ref, Nullable off (match engine), RollForward Major
  Shared/
    BTTYDemoHost/BTTYDemoHost.csproj   class library: DemoGame base class, DebugOverlay, free-fly camera helper,
                                       CLI args (--seed N --frames N --headless --script file), screenshot hotkey
  Content/
    Demos.mgcb                    VoxelEffect.fx (linked from VoxelShooter/Core/Content), font.spritefont (own copy or link)
    Defs/                         elements.json, materials.json, rules.chem.json, fluids.json, osmosis/*.json
  ChemistryDemo/ChemistryDemo.csproj
  FluidsDemo/FluidsDemo.csproj
  OsmosisDemo/OsmosisDemo.csproj
  AnimationDemo/AnimationDemo.csproj
Tests/
  BTTYEngine.Tests/BTTYEngine.Tests.csproj    (xUnit; outside BTTYEngine/ on purpose)
  Fixtures/                       small defs and golden hash files
Tools/
  BTTYSim/BTTYSim.csproj          headless runner + validator CLI (section 6)
```

### 3.3 csproj approach (consistent with repo) [V patterns, I for new files]

- Target `net10.0` to match every project but Tiled (net8.0) [V].
- Reference style: `Core.csproj` uses `ProjectReference ..\..\BTTYEngine\BTTYEngine.csproj` plus its own `MonoGame.Framework.DesktopGL 3.8.5.4405-develop` with `PrivateAssets=All` because the engine's reference is private (`BTTYEngine.csproj:8-10`) [V]. Demos must repeat both.
- Demo head: `OutputType Exe` (not `WinExe`; on macOS an `Exe` keeps stdout for telemetry and is launchable from `dotnet run`) [I]. Copy the Desktop head's `RollForward Major` and `TieredCompilation false` (`Desktop/VoxelShooter.csproj:5-7`) [V].
- Content: reuse the Desktop head's content pattern: `MonoGame.Content.Builder.Task 3.8.5.4405-develop`, `MonoGameContentReference` to `Demos/Content/Demos.mgcb`, and the `RestoreDotnetTools` Exec target (`Desktop/VoxelShooter.csproj:41-44`) [V]. That target runs `dotnet tool restore`, which needs the root `.config/dotnet-tools.json` (present at the repo root [V]); demos under `Demos/` find it by walking up [I].
- `VoxelEffect.fx` is the only shader the demos need. Link it from the game content rather than copying: in `Demos.mgcb`, `/build:../../VoxelShooter/Core/Content/VoxelEffect.fx` [I: mgcb accepts relative paths outside its folder]. Effect compilation on macOS: CI sets `MGFXC_WINE_PATH` and installs wine (`dotnet.yml` env and "Setup for MonoGame" step) [V], so the developer machine either has wine for mgfxc or a prebuilt effect on the NuGet path [I: current 3.8.5 develop builds may compile natively on macOS; check once with a real build].
- Defs: `<Content Include="Content/Defs/**/*.json" CopyToOutputDirectory="PreserveNewest" LinkBase="Defs" />` in `Directory.Build.props`. Games later use MGCB `/copy`.
- No `ImplicitUsings`; the engine does not use them [V]. Tools do; keep `BTTYSim` consistent with other tools (Nullable and ImplicitUsings on).

### 3.4 Running on macOS

```
dotnet build Demos/Demos.sln -c Debug
dotnet run --project Demos/ChemistryDemo -- --seed 1234
dotnet run --project Demos/ChemistryDemo -- --headless --frames 600 --seed 1234 --dump out/chem.jsonl
```

- DesktopGL needs SDL and OpenAL natives, supplied by `MonoGame.Framework.DesktopGL` / its `monogame.library.*` packages (present in the local NuGet cache [V]); nothing to install separately [I].
- Apple Silicon: the `.csproj` carries no RID, so `dotnet run` uses the host RID (arm64) [I].
- `--headless` mode in `DemoGame` must not create a window (see section 6, `BTTYSim`, which is the real headless path; the demo flag only skips drawing and keeps the GL context for effect creation).

---

## 4. Test strategy

### 4.1 Where tests live

`Tests/BTTYEngine.Tests/BTTYEngine.Tests.csproj`, xUnit, `net10.0`. **Not** under `BTTYEngine/`: the engine csproj uses default globbing and would compile test sources into the engine (and a `Directory.Build.props` there would apply version props to tests) [V csproj, I outcome]. xUnit 2.9.3 and `xunit.runner.visualstudio` are already in the local NuGet cache (`~/.nuget/packages/xunit`, `xunit.runner.visualstudio`) [V], so restore works offline with the local feed in `NuGet.Config`; nothing was installed by this review.

Test project references: `ProjectReference` to `BTTYEngine.csproj` **and** an explicit `MonoGame.Framework.DesktopGL 3.8.5.4405-develop` because the engine marks it `PrivateAssets=All` [V `BTTYEngine.csproj:8-10`]. Disable xunit parallelism (`[assembly: CollectionBehavior(DisableTestParallelization = true)]`) while `PhysicsManager.Instance`, `FireManager.Instance`, `CollisionEventHandler.Instance` and `Helper.Random` remain static [V].

### 4.2 What is testable with no GraphicsDevice

| Component | Headless today? | Evidence |
|---|---|---|
| `Voxel`, `SpriteVoxel`, `Chunk` (incl. `UpdateMesh`), `VoxelWorld` `SetVoxel/GetVoxel/GetGroundHeight` | Yes | `Chunk.cs` has no `GraphicsDevice` references (grep) [V]. `VoxelWorld.Update` needs an `ICamera` for its frustum, so tests call mesh update directly via `UpdateWorldMeshes()` (`:184`). |
| `VoxelWorld.Explode` | No | derefs `ParticleController.Instance` (`:141`) [V] |
| `FireEmitter.Step`, `Clear`, grids | Yes, nondeterministic | uses `Helper.Random` (`:157,177,181`) [V]. Deterministic after the RNG seam (2.6). |
| `FireEmitter.EmitParticles`, `FireManager.Update` | No | needs `ParticleController` (needs `GraphicsDevice`) [V]. After the `IParticleSink` seam: yes. `GameTime` is a plain class and can be constructed in tests [I]. |
| `PhysicsManager` + BEPU bodies | Yes | `Physics/*` uses BepuPhysics and `System.Numerics` only [V `PhysicsManager.cs:1-3`]. |
| `Particle` | Partly | takes `VoxelWorld`; fine headless [V]. |
| Cameras | Not worth it | need `GraphicsDevice` and `Viewport` in ctor (README, camera section) [V from README]. |
| `InputManager` | Mostly | reads MonoGame input state structs; testable by feeding `InputState` [I]. |
| `VoxelEffect`, drawing, `Audio3DManager` | No | need device or content [V]. |

### 4.3 The seam, concretely

1. `SimClock`, `SimRng`, `DefinitionDb`, rule tables, Osmosis resolver, fluid solver, IK solvers, pose blending, clip sampling: all pure C# over structs and arrays. This is where nearly all new test value is, and the specs already say so (Osmosis 8 is a deterministic comparator; Fluids 8 is a deterministic budget order).
2. A `World` abstraction is **not** needed up front. Chemistry operates on `VoxelWorld` directly (headless-capable), and Fluids reads boundaries through a small `IBoundaryQuery` (`bool Solid(int x,int y,int z)`, `float SignedDistance(Vector3)`) implemented by `VoxelWorld` and by a test stub. Resist adding more interfaces than that.
3. Determinism tests (the highest-value tests):
   - run N ticks twice with the same seed and assert equal state hash;
   - run with 1x and 3x frame-time jitter in the clock input and assert equal hash after the same tick count;
   - golden-file hash for a canonical scenario per feature, regenerated deliberately.
4. Property tests worth writing: Chemistry rule 3 (materials never change materials) by asserting the update loop's only writes are element-state and the burnt-out conversion; Osmosis resolver permutation invariance (shuffle source order, expect identical output; the spec requires order independence, Osmosis.md 7.3); hysteresis (exit >= enter); Fluids "no NaN, particle count never exceeds budget"; IK reachability and bone-length preservation.
5. Fluids/BEPU coupling tests run a real BEPU `Simulation` headless (it has no device dependency [V]); bound the force per step as Fluids 7.3 requires.

### 4.4 What stays manual

Rendering, shaders, input feel, camera, audio, visual plausibility of water and fire. The demos plus screenshot and recording tools (section 6) cover these.

---

## 5. Build, CI, platform risks and backlog

### 5.1 Build and CI risks (all verified unless marked)

| # | Risk | Evidence | Impact | Mitigation |
|---|---|---|---|---|
| 1 | CI installs .NET **9.0.x** but all projects target **net10.0** | `.github/workflows/dotnet.yml` (`dotnet-version: 9.0.x`, both jobs) vs `BTTYEngine.csproj:4`, `Desktop/*.csproj:4` | Builds fail on CI unless a net10 SDK is otherwise present [I]. Also affects any new test job. | Add `global.json` and set `dotnet-version: 10.0.x` in CI. Local SDK is 10.0.301 [V]. |
| 2 | `NuGet.Config` is **untracked** and points at `/Users/dominique/Downloads/mg-nuget` | `NuGet.Config:4`, git status | CI and other machines cannot restore the pinned `3.8.5.4405-develop` packages unless nuget.org (or the MonoGame develop feed) serves them [I: unknown]. The local feed holds 4980/4986, not 4405 [V]. | Decide the canonical MonoGame source. If a public develop feed is needed, add it to a **tracked** `NuGet.Config` and remove the personal path; or pin to a released 3.8.x version. |
| 3 | `*.lscache` files are untracked **and not git-ignored** | `git check-ignore` returned nothing; 8 files in git status | Noise, accidental commits. | Add `*.lscache` to `.gitignore`. |
| 4 | Two `.sln` files at root and `VoxelShooter/` | section 3.1 | Confusion about which builds what; the inner one omits the engine project. | Pick one canonical; document in README. |
| 5 | `BTTYEngine` uses `BepuPhysics 2.4.*` floating version | `BTTYEngine.csproj:6` | A 2.4.x bump can change solver results and break golden determinism files. | Pin exact version (local cache has 2.4.0 [V]) before writing golden tests. |
| 6 | Content build depends on Tiled pipeline DLLs built first from fixed paths | `VoxelShooter.mgcb:13-17`; CI builds them first | Demos must **not** reference `VoxelShooter.mgcb`; use their own mgcb. | Separate `Demos.mgcb` (section 3.3). |
| 7 | CI runs only a macOS desktop package and a Windows Android build; no iOS, no tests | `dotnet.yml` | New tests never run. | Add `dotnet test Tests/...` as a cheap ubuntu or macOS job, no content build needed. |
| 8 | Effect compile on macOS needs wine on CI | `dotnet.yml` env `MGFXC_WINE_PATH` | Demos that build `VoxelEffect.fx` inherit that. Tests must not. | Keep tests free of the content pipeline (they are, by design). |
| 9 | `Directory.Build.props` in `BTTYEngine/` and `VoxelShooter/` carry different versions (0.2.0-alpha, 0.1.1-alpha) | both files [V] | Cosmetic. New `Tests/` and `Demos/` need their own props. | None needed. |

### 5.2 Platform constraints

- **DesktopGL (macOS, Linux, Windows)**: OpenGL 3.x-class. **No compute shaders** in MonoGame DesktopGL [I]. So GPU fluids and the compute ray tracer in `VoxelRendering_Handoff.md` are not available on this backend; Fluids.md already chose C# CPU first (decision log v0.1) [V]. Parallelism: `Parallel.For` is available but breaks determinism unless partitioned by fixed ranges and combined in order.
- **Android (`net10.0-android`)**, **iOS (`net10.0-ios`)** heads exist [V]. Constraints [I]: iOS has no JIT, so avoid runtime reflection (JSON must be source-generated, no `dynamic`, no `Reflection.Emit`); `Vector<T>` and BEPU work on ARM but with a different width; thermal throttling means Fluids needs the quality tiers the spec already lists (Fluids.md 6.1 `qualityTier`).
- **WindowsDX** head exists (`Windows/VoxelShooter.csproj`, `net10.0-windows`) [V]. Fluids.md lists it as a target; nothing here is DX specific.
- The engine references `MonoGame.Framework.DesktopGL` while Android and iOS heads reference their own MonoGame packages [V]. The game already works that way, but **any new engine type exposed in a public signature that differs between MonoGame backends will bite**; keep new APIs on shared types (`Vector3`, `Color`, `GameTime`) and keep `SpriteBatch`/`GraphicsDevice` out of the Sim layer.
- Memory: a 25x25x1 default world is 625 chunks of about 82 KB each, about 51 MB if all allocated [V from `VoxelWorld.cs:11` and `Chunk.cs:12`; `Voxel` 9 bytes]. Material byte raises this slightly. Sparse element layers should not scale with world size.
- Particles: `ParticleController` cap is 300 [V]. Fluids needs its own pooled renderer (instanced quads or billboard `DrawUserPrimitives` with a dynamic vertex buffer). Do not raise the shared cap to cover it.

### 5.3 Prioritised, dependency-ordered backlog

Sizes: S under 1 day, M 1-3 days, L 3-8 days, XL over 8 days (rough, one developer, excluding art). Dependencies in brackets.

**Phase 0: Foundations (all four features depend on these)**

| ID | Item | Size | Depends |
|---|---|---|---|
| F0.1 | Build hygiene: `global.json`, CI SDK 10, `.gitignore` lscache, canonical NuGet source, pin BEPU | S | none |
| F0.2 | `Tests/BTTYEngine.Tests` project plus a CI test job; first tests on `Chunk`/`VoxelWorld` set/get | S | F0.1 |
| F0.3 | `SimRng` struct plus tests (reproducible streams, no shared state) | S | F0.2 |
| F0.4 | `SimClock` + `ISimSystem` + determinism harness (hash compare, jitter test) | M | F0.3 |
| F0.5 | `DefinitionDb` + JSON loaders + `Diagnostic` model + elements/materials files + tests | M | F0.2 |
| F0.6 | `Telemetry` counters and event ring, `JsonLinesSink` | S | F0.4 |
| F0.7 | `Voxel.Material`/`SpriteVoxel.Material`, voxel-changed hook, null-guard in `Explode` | S-M | F0.5 |
| F0.8 | World mesh-rebuild budget and optional skip of neighbour queueing | M | F0.2 |
| F0.9 | `IParticleSink` and RNG injection in `FireEmitter` (keep game behaviour) | S | F0.3 |
| F0.10 | `Demos/` solution, `BTTYDemoHost`, `DebugOverlay`, empty `ChemistryDemo` running on macOS | M | F0.1, F0.6 |

**Phase 1: Chemistry (first, per brief)**

| ID | Item | Size | Depends |
|---|---|---|---|
| C1.1 | Rule table schema + validator + tests for rules 1-3 | M | F0.5 |
| C1.2 | Sparse element layer, active list, 6-neighbour spread, burn timers (pure sim, on the clock at 15-30 Hz) | M | F0.4, F0.7 |
| C1.3 | Burn-out voxel conversion with batched mesh updates | M | C1.2, F0.8 |
| C1.4 | Fire visual adapter: feed burning cells to `FireEmitter` (cap emitters by merging cells into a few emitters) and point lights (8 max, `VoxelEffect.cs:16`) | M | F0.9, C1.2 |
| C1.5 | Demo: grass patch with stone border, spread-and-stop success criterion from ChemistryEngine_BotW.md section 4, plus a golden determinism test | S | F0.10, C1.3 |
| C1.6 | Water element extinguish (rule 2), wind bias | S-M | C1.2 |
| C1.7 | Entity materials (Asteroid), collision-to-element via overlap queries not BEPU contacts | M | C1.2; see 1.4 |
| C1.8 | Heat lift force on BEPU bodies | M | F0.4 |

**Phase 2: Fluids**

| ID | Item | Size | Depends |
|---|---|---|---|
| L2.1 | Fluid profile schema + validator (Fluids.md 6.1) | S | F0.5 |
| L2.2 | Spatial hash grid neighbour search, SoA particle store, budget and deterministic spawn order (Fluids.md 8) | M | F0.4 |
| L2.3 | PBF/XPBD solver, density and viscosity, NaN containment, tests (no NaN, bounded energy, determinism) | L | L2.2 |
| L2.4 | Boundary provider from `VoxelWorld` (`IBoundaryQuery`) | M | F0.7 |
| L2.5 | Own particle renderer (billboards, dynamic vertex buffer), not `ParticleController` | M | F0.10 |
| L2.6 | BEPU coupling: buoyancy, drag, bounded impulses, body to fluid influence | L | L2.3, F0.4 |
| L2.7 | Chemistry bridge: fluid volumes and rain emit `Water` element (extinguish) | S | C1.6, L2.3 |
| L2.8 | Quality tiers and mobile budgets, telemetry panel | M | L2.3, F0.6 |
| L2.9 | Surface smoothing/meshing (optional, later) | L | L2.5 |

**Phase 3: Osmosis**

| ID | Item | Size | Depends |
|---|---|---|---|
| O3.1 | C# contracts (Osmosis.md 18 step 1) and package schema + validator | M | F0.5 |
| O3.2 | `OsmosisRuntime`: candidate query (spatial grid), enter/exit hysteresis, linger, eviction reasons | M | F0.4 |
| O3.3 | Deterministic resolver (priority, instance offset, distance, `sourceId`) with permutation-invariance property tests | M | O3.1 |
| O3.4 | Telemetry: winner/loser explanations | S | F0.6, O3.3 |
| O3.5 | Reference packages (`weapon.pistol.basic`, `environment.stairs.standard`) and demo | M | O3.2, F0.10 |
| O3.6 | Input bridge (`InputManager<TAction>` takes capabilities as context) | S-M | O3.2 |

Note: Osmosis has no technical dependency on Fluids or Chemistry beyond tags in `DefinitionDb`. If a quick win is wanted, O3.1-O3.4 can run in parallel with Phase 2.

**Phase 4: Animation (needs a renderer spike before commitment)**

| ID | Item | Size | Depends |
|---|---|---|---|
| A4.0 | **Spike**: draw two `VoxelSprite` parts with independent world matrices. `VoxelEffect.Apply(world, view, projection)` already takes a world matrix per call (`VoxelEffect.cs:81`) [V], and `AnimChunk` keeps its own vertex arrays (`AnimChunk.cs:20-21`) [V], so the spike is likely small [I]; the risk is per-part mesh generation cost and how `VoxelSprite` frames map to parts. Go/no-go gate. | S-M | none |
| A4.1 | `VoxelRig`, `Pose`, `AnimationClip`, sampler and blend, pure sim with tests | M | A4.0 |
| A4.2 | Layers, masks, additive blending, modifiers (breathing, shiver, lean) | M | A4.1 |
| A4.3 | Rig description file + loader (JSON) + `.vox` part export script | M | F0.5, A4.1 |
| A4.4 | Two-bone IK, FABRIK, foot plant against `IBoundaryQuery`, grip sockets | L | A4.1, L2.4 (boundary query) |
| A4.5 | Inertialization and proportional retargeting | M | A4.2 |
| A4.6 | Osmosis bridge: capabilities provide animation tags and IK sockets (Osmosis.md 10) | M | O3.2, A4.4 |
| A4.7 | Ragdoll blend through BEPU (optional) | L | A4.4 |

The animation doc's own phase 0-2 decision point (ProceduralAnimation_Feasibility.md section 7) is preserved: A4.0 to A4.2 are the "is this worth it" gate.

### 5.4 Cross-feature dependency notes

- Chemistry, Fluids and Osmosis all read `DefinitionDb`; Chemistry and Fluids both write to the voxel world through the change hook; Fluids and Animation both use `IBoundaryQuery`; Animation and Osmosis meet only through tags and socket names. Keep those as the only shared seams.
- BEPU handle mapping lives in the game's `EntityRegistry` (`VoxelShooter/Core/EntityRegistry.cs:12-26`) [V]. Demos need their own small registry; do not move the game's into the engine until a second consumer needs it.
- `PhysicsLayers.ShouldCollide` always returns true (`Physics/PhysicsLayers.cs:18`) [V]; Fluids and Chemistry entities will need filtering (`PhysicsGroup` exists, `:5-13`). Add it in L2.6 or C1.7, whichever comes first.

---

## 6. Specialised tools, ranked

Ranked by value divided by effort. All go in `Tools/` or the Tests project; none touch engine code.

| Rank | Tool | Value | Effort | Notes |
|---|---|---|---|---|
| 1 | **Definition and rule validator CLI** (`BTTYSim validate Defs/`) | Very high | S | Shares the loader and `Diagnostic` code from F0.5; checks ids, tag references, ranges, hysteresis (`exitRadius >= enterRadius`, Osmosis.md 6.1), duplicate ids, contradictory rules. Run in CI as a test. Delivers the "fail loudly" requirement of all three specs cheaply. |
| 2 | **Headless simulation runner** (`BTTYSim run --scenario file --ticks N --seed S --dump out.jsonl`) | Very high | M | References engine and sim layer only; no window. Outputs per-tick telemetry and a state hash. Enables determinism regression in CI, performance baselines (ticks per second per tier, useful for Fluids mobile budgets), and agent-driven iteration (the specs stress multi-agent editing). Requires the section 2.5 seams. |
| 3 | **Golden hash and diff tool** (`BTTYSim hash`, `BTTYSim diff a.jsonl b.jsonl`) | High | S | Finds the first tick at which two runs diverge; makes "not deterministic" debuggable. Built on tool 2. |
| 4 | **Rule graph / explain tool** (`BTTYSim explain fire grass`) | Medium-high | S | Prints which rules fire for an element-material pair and why; later extended to explain Osmosis winners from telemetry events. |
| 5 | **Demo recorder** (scripted input plus frame capture) | Medium | M | The repo already has a skill for scripted trailers (`game-trailer-recorder` skill, OBS-based) [V from the available skills list]; for dev use, a simpler `--script` input replay plus `--screenshot-every N` PNG dump inside `DemoGame` is cheaper and runs without OBS. Input replay comes free if the sim is deterministic. |
| 6 | **Material painter** (palette colour to material id mapping, sidecar JSON for `.vox`/`.bvx`) | Medium | S-M | Needed once levels need real materials. Extends `Tools/VoxToBvx`; the BVX loader is `Voxel/BvxLoader.cs`. |
| 7 | **Rig/clip viewer** (animation demo with joint gizmos) | Medium | M | Part of AnimationDemo; becomes an editor only if the A4.0 spike passes. |
| 8 | **Fluid profile tuner** (live sliders in the demo) | Low-medium | M | Nice for Fluids tuning, but needs a UI; start with keyboard hot-keys and JSON hot reload instead. |

---

## 7. Open items to confirm with the owner

1. Which MonoGame source is canonical for CI (public `3.8.5.4405-develop` feed or a released 3.8.x)? Risk #2.
2. Is `net10.0` a hard requirement, i.e. should CI move to SDK 10? Risk #1.
3. Should the game (VoxelShooter) migrate to the `SimClock` or should only demos use it at first? This review assumes **demos first, game later**.
4. Is a 10-byte `Voxel` acceptable, or should material be packed into the existing `Type` byte (losing the collision enum's meaning)? This review assumes a new byte.
5. Preferred debug surface for demos (Fluids.md 17.5, Osmosis.md 17.5): this note proposes counters plus an event ring plus a SpriteBatch overlay.
6. Keep or delete `VoxelShooter/VoxelShooter.sln`.

## 8. Verification log

Verified by reading: all files cited above, the four FutureEnhancements docs, both csprojs of the engine and game heads, root and inner `.sln` project lists, `NuGet.Config`, `.github/workflows/dotnet.yml`, `build-macos-desktop-android.sh` header (options only; MonoPack RIDs and `.pkg` flow, not read in full), `VoxelShooter_Handoff.md` (first 120 lines), heading structure of `VoxelRendering_Handoff.md`.
Not done: no build, no test run, no profiling. All allocation and performance statements are from reading code. MonoGame/BEPU/iOS statements marked [I] come from general knowledge of those libraries and need a spike to confirm.
