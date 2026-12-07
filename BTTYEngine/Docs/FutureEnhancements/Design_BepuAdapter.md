# Design: the BEPU adapter (real rigid-body physics for the voxel world)

Status: design v0.2, **reviewed and approved by the owner on 2026-12-06; the decisions are in section 13.** Where section 13 differs from earlier text, section 13 wins. **Build status (section 14): P1 to P4 built; waiting for the owner's demo review before P5.**
Related: [Design_ChemistryCoupling.md](./Design_ChemistryCoupling.md) (sections 3, 4A, 4B), [Fluids.md](./Fluids.md), [EnginePlan_Master.md](./EnginePlan_Master.md), `BTTYEngine/Physics/`, `BTTYEngine/Fluids/FluidCoupler.cs`, `BTTYEngine/Chemistry/AirField.cs`

## 1. Why, and where we are

The Hero World crates, thrown items, grenades and debris are moved by small hand-written integrators in the demo (a velocity, a gravity constant, a ground-height check). That is why the demos do not "mimic real physics": nothing stacks, tumbles, rolls off a stair or slides on a wet step, and the couplers (`FluidCoupler`, `AirCoupler`) return forces that nothing real applies.

What exists (read from the code, `BTTYEngine/Physics/`, 195 lines in all):

| Piece | State |
|---|---|
| `PhysicsManager` | Creates a BEPU 2.4.0 `Simulation` with **zero gravity**, 4 velocity iterations, 1 substep, single threaded, one static `Instance`. Used only by the VoxelShooter side-scroller (`BaseEntity`, `Hero`, `EnemyController`). |
| `PoseIntegratorCallbacks` | Global gravity vector (zero), added to every body's velocity. Vectorised and global: it cannot hold a force for one body without a lookup. |
| `NarrowPhaseCallbacks` | Friction fixed at 0.2 for every pair, `PhysicsLayers.ShouldCollide` always true. Every contact manifold of every step calls `CollisionEventHandler.OnContact`. |
| `CollisionEventHandler` | A `ConcurrentQueue` of `(BodyHandle, BodyHandle)`, enqueued for dynamic-dynamic pairs only, **every step a pair touches** (a resting crate floods it) and each enqueue allocates. No speed, no point, no material. |
| Terrain | **None.** Voxels have no colliders at all. |

So the adapter is mostly new: terrain, gravity, body lifecycle, friction and events, with the existing five files kept working for the side-scroller (section 9).

## 2. Principles

1. **One-way coupling, as everywhere else.** Chemistry, fluids and air publish facts; thin couplers turn them into accelerations; the adapter applies them. Physics never calls chemistry. Impacts and positions flow back as plain data.
2. **The adapter is the only code that touches BEPU types.** Demos and game code hold an opaque `PhysicsBody` handle struct; BEPU types do not leak into game code or the other engine namespaces.
3. **Fixed step on the shared clock.** Physics is an `ISimSystem` (divisor 2, 60 Hz, as the fluid is) so it cannot drift from chemistry and fluids, replays match, and rendering interpolates with `SimClock.Alpha`.
4. **Zero garbage in the step.** No `ConcurrentQueue`, no LINQ, no closures, no per-step arrays; per-worker preallocated buffers and arrays that grow only during setup. Measured with `GC.GetAllocatedBytesForCurrentThread()`.
5. **Workers read, the main thread writes.** Narrow-phase callbacks run on BEPU worker threads and may only read arrays the main thread filled before the step and write to their own event buffer.
6. **Data, not code.** Densities, friction and restitution live in the definitions (`materials.json`); the adapter reads them through `DefinitionDb`.
7. **Do not change existing public APIs unasked.** `PhysicsManager` keeps its constructor and zero-gravity default; the side-scroller must behave exactly as before. New behaviour is new classes (section 9).
8. **Units.** World units treated as metres, y up, voxel size 0.5, as `FluidCoupler` and `AirCoupler` already do. Right-handed, -Z forward. Conversion between XNA and `System.Numerics` vectors is a free reinterpret (same layout), isolated in one helper.

## 3. Terrain colliders

Voxels need static collision. The world is 3D (stairs, overhangs, burnt holes), destructible, and changes through `VoxelWorld.VoxelChanged`.

### 3.1 Options

| Option | For | Against |
|---|---|---|
| A. One box static per surface voxel | Trivial; exact | Thousands of statics for a hill; every voxel face is a seam where a rolling body can catch on an internal edge (the "ghost bump"); broadphase churn |
| **B. Per-chunk compound of greedily merged boxes** | Few shapes (a flat floor is one box); fewer seams; an edit rebuilds one chunk; exact to the voxel; box-box and box-sphere are BEPU's cheapest pairs | Seams remain between boxes where merging stops; rebuild cost on edit (small, section 3.3) |
| C. Per-chunk triangle mesh from the render mesh | Smooth, seamless faces | Heavier to build and to collide; BEPU meshes are one-sided and need care for thin walls; a burnt-away voxel rebuilds a whole mesh |
| D. Heightfield | Cheapest | No overhangs, stairs undersides, caves or bridges; wrong for this world |

**Recommendation: B.** A chunk is 16 by 16 by 32 voxels. For each chunk, find solid voxels that have at least one open face (interior voxels need nothing), merge them into boxes by sweeping runs along X then growing across Z then Y (the usual greedy merge), and build one `Compound` static per chunk. One static per non-empty chunk, handle stored in a table indexed by chunk coordinate.

Which voxels are solid: `VoxelWorld.CanCollideWith(VoxelType)` already answers this; the adapter uses it so the physics world agrees with what the hero walks on.

### 3.2 When to build

- **Lazy, by interest.** Build a chunk's collider only when a dynamic body's expanded bounds (position plus `velocity * dt * 2` plus its radius) overlap that chunk. Retire colliders after N seconds with no body near. A level of 25 by 25 chunks is never fully built.
- **Guaranteed before the step.** The chunks a body needs this step are built synchronously before `Timestep`, so a fast body never falls through unbuilt ground. The per-frame time budget applies only to prefetching the neighbours and to rebuilds of chunks nobody is near.
- **Worker thread builds the data, main thread touches BEPU.** The merge (flat arrays of box centre and size) may run on a worker; creating the shape and adding or replacing the static happens on the main thread. Rule 3 of the project.

### 3.3 Edits

`VoxelWorld.VoxelChanged` marks the chunk dirty (and its neighbour when the voxel is on a chunk edge, since merging looks across the boundary only for open faces). Dirty chunks rebuild before the next step if a body is near, otherwise within the budget. Replacing a static: remove the old static and its compound shape (BEPU does not free shapes for you; shapes are disposed explicitly, see section 5), add the new one. A burnt-out grass voxel becoming ash changes material, not shape, so it does not rebuild (only the per-chunk material table in 3.4 changes).

### 3.4 Terrain material

Friction and restitution depend on the voxel material (`friction`, `slipWet` already exist in `materials.json`). The compound keeps the merge **per material** (a box never spans two materials), and a static's child index maps to a material id through a small per-chunk table. The narrow phase asks "what material is the child I touched", which is a flat array lookup. See section 6.

### 3.5 Open items for the terrain

- Seams: boxes merged by greedy runs still have edges at every merge boundary. Expected to be fine at 0.5 voxels and rounded or spherical bodies; box crates sliding across a seam are the test (section 11). If it catches, the fallback is C for floors only.
- Unit tests build a small world, drop a sphere and a box, assert they come to rest at the surface height and never below it.

## 4. Gravity and per-body forces

### 4.1 Gravity

`PhysicsManager.Initialize` is zero-gravity because the side-scroller wanted that. The adapter creates its own `Simulation` through a new constructor path with gravity (0, -9.81, 0) from configuration. Per-body gravity scale (a floating balloon, a glider, a kinematic body) is a per-body float read in the integrator callback.

### 4.2 Why couplers return accelerations, and how to apply them

BEPU's integrator callbacks are vectorised: they receive a block of body *indices* and positions as `Vector<float>` lanes. A per-body force from `AirCoupler` or `FluidCoupler` cannot be computed there without reaching into chemistry and fluids from a SIMD callback (and from worker threads).

Chosen approach: **before each `Timestep` the main thread loops over the adapter's dynamic bodies** (dozens, not thousands), calls the couplers, and applies the result as `velocity += acceleration * dt` (and angular for fluid torque) through `BodyReference.Velocity`. Straightforward, allocation-free, deterministic, and the couplers stay physics-engine independent.

Facts that matter, checked against the BEPU 2.4.0 documentation: `ApplyImpulse` and `ApplyLinearImpulse` **do not wake a sleeping body**. A resting scrap lifted by a plume must be awakened explicitly (`Simulation.Awakener.AwakenBody`) when the coupler returns a non-zero acceleration above a small threshold; otherwise a paper scrap sleeping on the logs stays asleep in a gale. The adapter owns this rule: it wakes a body only when a coupler acts on it above a threshold, so a calm world still sleeps.

If the body count ever reaches thousands, the alternative is a per-handle array of acceleration written by the main thread and gathered inside `IntegrateVelocity` through the body index to handle map. That is a later optimisation, not needed now.

### 4.3 What the adapter does each step (order)

1. Build any terrain colliders needed (3.2), apply queued add and remove requests (5).
2. Refresh the per-body friction array (6).
3. Run the couplers: air drag, fluid buoyancy and drag; wake bodies they act on.
4. `Timestep(dt)`.
5. Drain the event buffers (7), write poses back for the game to read, sync `ChemistryBody.Position`, run the removals queued during the step.

## 5. Body lifecycle

### 5.1 The handle

Game code gets a small struct `PhysicsBody { int Id; }` backed by slot arrays in the adapter (position, rotation, velocity read on demand; the BEPU `BodyHandle`, the shape index, the owner tag, a flag set). Ids are reused with a generation count so a stale handle is detected, not dereferenced.

### 5.2 Creation

`Create(in BodySpec)`: shape (sphere, box, capsule from the spec), mass from **density times volume** (`MaterialDef.Density` already exists), friction material id, linear and angular damping, gravity scale, continuous detection for small fast bodies (thrown items, grenades; voxels are 0.5 wide), initial pose and velocity, an optional `ChemistryBody` to keep in sync, an optional owner `object`. Creation requests are queued and applied at the start of the step, never during.

### 5.3 Removal and ownership

Everything that BEPU does not own is owned by the adapter and freed together: the body, its shape (`Simulation.Shapes.Remove`), its slot. Bodies are removed **after** the step (never from inside a callback or while workers run). `Dispose` of the adapter removes everything and clears the buffer pool. The side-scroller's `BaseEntity.DestroyPhysics` is unaffected.

### 5.4 Limits and cleanup

A configurable cap on dynamic bodies (default 256); when the cap is hit the oldest *debris* body (flagged expendable) is recycled before a request fails. Bodies that fall below the world floor or far outside the loaded area are removed and reported to the owner. Burnt-out chemistry bodies (`ChemistryBody.Burnt` with `burnsInto`) may swap material and density on the fly; the adapter exposes `SetMaterial`.

### 5.5 Kinematic bodies (the hero)

The hero is animated procedurally, not simulated. He gets a **kinematic** capsule the controller moves every frame (velocity set so BEPU resolves pushes against crates correctly), so he shoves a crate and a crate does not move him. Whether the hero is ever pushed (a rolling boulder) is a game decision; the adapter exposes a one-way force on request.

## 6. Friction and materials (per-body friction array)

Surface grip (design 4A) already computes a friction coefficient per surface point from material, wetness and slick (`ChemistryGripProbe`, `IGripProbe.TryGrip`). A physics body should slide on a wet or soapy stair for the same reason the hero does.

- **Main thread, once per step:** for each dynamic body, probe the grip at the cell below it (`TryGrip`), then store `mu[bodyIndex]` in a flat array together with the body's own material friction. The probe reads chemistry state; nothing writes it during the physics step, so it is deterministic.
- **Narrow phase (worker):** `ConfigureContactManifold` reads only that array (and, for terrain, the static material table of 3.4): `FrictionCoefficient = combine(mu[A], mu[B])`, restitution from the two material entries. No dictionary lookups, no chemistry calls, no allocation on worker threads.
- Combination rule: product of the two coefficients' square roots by default (geometric mean), configurable. Wet makes both bodies slide because the surface film is on both.
- Held-object grip (a wet stone is harder to pick up, a soapy one harder still) is **not** part of this; it needs the blended pick-up design and consumes the same `mu`.

## 7. Collision events

Replaces the current handler. What is wrong now: a resting contact reports every step, the queue allocates, there is no impact speed, no point, no material, and terrain contacts are not reported at all (`ChemistryBody` documents that BEPU reports no terrain contacts; in fact `ConfigureContactManifold` is called for dynamic-static pairs, it was simply filtered out).

### 7.1 What an event is

A blittable struct `ImpactEvent { PhysicsBody A, B; Vector3 Point; Vector3 Normal; float ApproachSpeed; byte MaterialA, MaterialB; }`. `B` is none for terrain, with the terrain material from 3.4.

### 7.2 How it is gathered

- In `ConfigureContactManifold` the worker computes the approach speed along the contact normal from the two bodies' velocities (read-only, before the solver changes them) and the contact point from the manifold (`GetContact`, offset relative to A).
- A pair reports **only when** the approach speed is above a threshold (`minImpactSpeed`, data), and **at most once per cooldown** for the same pair (a small per-body "last reported step" array, indexed by handle, written by the worker that owns the pair; each pair is processed by exactly one worker per step, so no locking).
- Events go into **one preallocated buffer per worker** (fixed capacity, dropped and counted when full). The main thread merges them in worker-index order after the step. Deterministic, no allocation, no queue.

### 7.3 Consumers

- **Impact sparks (design 3):** `ChemistryImpactCoupler` reads events, looks up the two materials, and a rule with effect `spark` (source material, target material, `minSpeed`, `chance`) ignites the contact cell. Rule 3 holds: it is data on the rule table, and a materials-act-on-materials special case is not created.
- Audio and particles (thud, dust) by speed and material, game side.
- Damage, if a game wants it, reads the same event.

## 8. Chemistry, fluid and air interplay

- `ChemistryBody.Position` follows the physics pose each step for bodies that have one, so a burning crate that is thrown or pushed keeps burning where it lands. A body that is burning heats the air (`ChemistryHeat` already supports `PointHeat`); a plume lifts light bodies through the coupling in 4.2.
- Fluids: `FluidCoupler.Evaluate` samples the body's shape; the adapter feeds it position, velocity, angular velocity and the sample points of the shape and applies buoyancy, drag and torque (the same step 3 of 4.3).
- Wind: `AirField.Wind` already moves light bodies through `AirCoupler`.
- Sleeping: a body sleeping in a still, dry, cool place costs nothing. Anything that can act on it (air above a threshold, water, a collision) wakes it through the adapter.

### 8.1 Explosions (blasts)

**Today.** An explosion is demo code: `Explode` in the Hero World carves a crater, throws debris, lights the rim cells, pushes crates (and lights those within 1.8 units) and gives the hero a flat sideways knockback within 3.4 units. It never lights the hero directly (he can only catch fire later from the rim fire's radiant heat), the push has no mass in it (adult and child are knocked alike), and it does not touch thrown items, debris or scraps. The only engine code is `VoxelWorld.Explode`, which removes voxels and spawns particles for the side-scroller. Nothing is shared or data driven.

**Design.** One engine feature, `BlastCoupler`, that any source calls (a grenade, an explosive arrow, a barrel, a hammer slam with a smaller blast). It is the same shape as the other couplers: a plain struct in, effects out, no physics or chemistry types leaking.

```
struct Blast { Vector3 Position; float Radius; float Impulse; float Upward; float FireRadius; float HeatPower; float IgniteChance; int CraterRadius; int CraterDepth; object Owner; }
```

Per blast, on the main thread, in this order, before the next `Timestep`:

1. **Cover.** For each candidate body, a cheap voxel line walk (the same grid walk the stairs and grip probes use) from the blast to the body's centre. A solid voxel in between shields it, scaled by how much is in the way, so ducking behind a counter or a wall works. Optional per blast (a flag), on by default.
2. **Impulse.** Every dynamic body within `Radius` gets a velocity change of `Impulse * (1 - d / Radius)^2 / mass`, directed away from the centre with an upward bias (`Upward`). **Mass decides the distance**: a scrap or a thrown bottle flies, a crate shifts, a boulder barely moves. A sleeping body is woken (impulses do not wake it, section 4.2). A cap on the resulting speed keeps one huge blast from tunnelling bodies through terrain.
3. **Characters.** The hero is kinematic (5.5), so BEPU does not move him. The coupler returns a knock velocity per character, scaled by that character's mass class (a child is knocked further than an adult), and the controller applies it as it does today (`_knock`), or starts a stagger or knock-down layer when the game wants one. Whether a blast knocks a character down, and any damage, is the game's decision; the engine reports the impulse and the distance.
4. **Fire and heat.** Bodies within `FireRadius` that are flammable, dry and not shielded are lit through the normal chemistry path (`ApplyToBody("fire")`, chance `IgniteChance`, so rule 1 still decides what can burn); a wet body is protected, as it is from the campfire. A short, strong `PointHeat` burst (`HeatPower`, fading over about a second) is added so the radiant heat dries and ignites things nearby over the next seconds and the plume lifts light things. The rim fire stays, now chosen by the same cover test.
5. **Terrain.** The crater is carved through `VoxelWorld` as today, so `VoxelChanged` rebuilds the colliders (3.3). A crater edits one or two chunks; chunks with a body near are rebuilt before the next step, so nothing stands on air for a frame.
6. **Debris.** Some of the removed voxels become real, short-lived, expendable bodies (5.4) instead of hand-integrated particles, with a cap per blast.
7. **Event.** A `BlastEvent` (position, radius, strength) is published for the game: flash, camera shake, audio, damage, AI alarm.

**Data.** Blast parameters are definition data on the thing that explodes (the grenade, the explosive arrow, a barrel), with validation codes added to the definition validator when built. No numbers in code.

**Determinism and cost.** Bodies are visited in handle order; the line walks are bounded by `Radius`; per-blast cost is the number of bodies in range times a short grid walk, and the crater edit. No allocation in the coupler.

**Tests.** A heavy body moves less than a light one for the same blast; the push falls off with distance and is zero beyond the radius; a wall between the blast and a body shields it; a sleeping body wakes; a wet flammable body is not lit and a dry one is (with a seeded chance); the knock velocity for a child exceeds an adult's; the same seed gives the same poses after the blast.

This also serves the trailer goal ([Goal_VoxelTrailer.md](./Goal_VoxelTrailer.md)): the explosive-arrow finish where the remaining enemies are blown apart needs exactly this plus severing (master plan A4.x).

## 9. Compatibility with the side-scroller and project layout

- `PhysicsManager`, `NarrowPhaseCallbacks`, `PoseIntegratorCallbacks`, `CollisionEventHandler`, `PhysicsLayers` keep their public shape and the side-scroller keeps working untouched. The new adapter lives in new files (`BTTYEngine/Physics/Voxel/`: `VoxelPhysics`, `TerrainColliders`, `PhysicsBody`, `BodySpec`, `ImpactEvents`, plus a narrow-phase struct of its own that reads the friction and material arrays). It uses its own `Simulation`, so the two cannot interfere.
- No change to `PhysicsManager.Instance` behaviour. Whether to later fold the side-scroller onto the adapter is a separate decision.
- Tests live in `Tests/BTTYEngine.Tests` (the engine project already references BEPU), headless, no graphics.

## 10. Build order (each step ships with tests and a demo run)

1. **P1 Terrain and gravity.** `VoxelPhysics` with lazy per-chunk merged compound statics, gravity, a fixed-step `ISimSystem`, one body type (box and sphere). Tests: rests on the surface; falls into a hole when a voxel is removed; stairs; allocation after warm-up.
2. **P2 Lifecycle.** `PhysicsBody`, `BodySpec`, density from material, removal after step, caps, cleanup, kinematic hero capsule.
3. **P3 Friction array.** Per-body friction fed by `ChemistryGripProbe`; test: a box slides farther on a soaped stair than a dry one.
4. **P4 Events.** Preallocated per-worker buffers, threshold and cooldown, terrain contacts; test: a resting crate emits none, a dropped one emits one with the right speed.
5. **P5 Impact sparks.** `spark` rule effect and the coupler; hitting stone with metal lights dry grass, not wet.
5b. **P5b Blasts.** `BlastCoupler` (8.1): mass-scaled impulse with falloff and cover, character knock, fire and heat, crater and debris bodies, `BlastEvent`; the Hero World grenade moves onto it.
6. **P6 Couplers on rigid bodies.** Plume and wind on scraps (including waking), buoyancy on crates in the stream.
7. **P7 Hero World migration.** Crates, thrown items, grenades and scraps move to the adapter; the hand-written integrators are deleted. Demo run to compare.

## 11. Risks and tests that decide them

| Risk | Test |
|---|---|
| Seams catch a sliding box | A box pushed across a flat floor of merged boxes keeps its speed within a tolerance; if not, fall back for floors |
| Tunnelling through a 0.5 voxel | A fast small body thrown at a wall at 30 units a second stops at it (continuous detection) |
| Replays diverge | Same seed and inputs give the same poses after N steps; include a physics hash in the state check |
| Allocation | `GC.GetAllocatedBytesForCurrentThread()` over 300 steps with 50 bodies after warm-up is below a small bound |
| Rebuild spikes | An edit in a chunk with bodies near rebuilds within the frame; many edits are budgeted; time reported through telemetry |
| Sleeping bodies ignore forces | A sleeping scrap above a fire wakes and rises; one far away stays asleep |

## 12. Questions for review (answered, see section 13)

Numbered once, for the whole document.

1. **Terrain shape (3.1).** Agree with B (merged boxes per chunk), with C held back as a floor-only fallback if seams show?
2. **Lazy colliders (3.2).** Agree that colliders exist only near dynamic bodies and are built synchronously for chunks bodies are entering?
3. **Step rate (principle 3).** 60 Hz physics (divisor 2) like the fluid, or 120 Hz for better stacking at the cost of CPU? Recommendation: 60 Hz with 2 substeps.
4. **Hero (5.5).** A kinematic capsule that pushes crates and is never pushed back. Is that the right default for the Hero World?
5. **Body cap (5.4).** 256 dynamic bodies with oldest-debris recycling. Reasonable for the demos and a game?
6. **Friction combine (6).** Geometric mean of the two coefficients. Acceptable, or should the lower of the two win?
7. **Scope.** Build P1 to P4 first and stop for a demo (crates, items and scraps on real physics, stairs included), then P5 to P7?
8. **Blasts (8.1).** Should cover block a blast (a wall or counter shields you), on by default?
9. **Blasts (8.1).** Should the knock scale with each character's mass so a child is thrown further than an adult? Or the same for everyone, as today?

## 13. Decisions (owner, 2026-12-06)

Answers to the questions in section 12, with what each changes in the design.

1. **Terrain shape: merged boxes per chunk. Approved, and it may be improved later.** Keep the terrain behind a small interface (`ITerrainColliderBuilder`: voxel data of a chunk in, shapes out) so the representation can change (a mesh for floors, smoother ramps, a different merge) without touching the rest of the adapter. Tests assert behaviour (rests at the surface, slides across seams), never the shape count.
2. **Lazy colliders near bodies: approved.**
3. **Step rate: 60 Hz with 2 substeps: approved.**
4. **Hero and big crates: revised.** The owner's point is right: everything in the world has mass (density times volume, 5.2), and a big crate must not be pushed as easily as a bottle. Kinematic is only how BEPU moves the hero's body; it must not mean he can shove anything. Revised design:
   - The hero stays a kinematic capsule (BEPU never moves him), but the adapter reports **push contacts** each step: which bodies he touches, their mass and how hard he is pressing.
   - The controller turns that into a **push resistance**: his speed is scaled down by the mass ratio against his strength (data, per character and per body type, so a child pushes less than an adult), and above a **maximum pushable mass** the body does not move for him at all (it acts as immovable). A character flag (for example `pushing`, `pushingHeavy`) is exposed for Osmosis rules and animation.
   - A pushing animation layer (lean, arms forward, shorter steps) is a later, separate item; the physics gives it the numbers.
   - Open for tuning, not a decision: the exact mass-to-speed curve. First guess: full speed to 20 percent of his strength, then falling to 20 percent of walk speed at his strength, then blocked.
5. **Body cap 256, recycling oldest expendable debris: approved.**
6. **Friction combine: geometric mean: approved.**
7. **Scope: build P1 to P4 first, then stop for a demo, then P5 onwards: approved.** The agent follows section 10 in order and stops after P4.
8. **Blast cover: approved, and extended.** Cover is not all or nothing: it depends on the **thickness and material** of what is in the way, and a blast can destroy it.
   - Replace the simple "solid voxel shields" test in 8.1 step 1 with an **energy walk**: along the line from the blast to the target the blast starts with its strength (falling with distance) and each solid voxel it crosses absorbs some, by a new per-material number `blastResistance` (data in `materials.json`, with validation). Energy that is left after the walk is what reaches the body (so a thin wall lets some through, a thick one none).
   - A voxel whose material **toughness** (the same data, or a second field if tuning needs it) is below the energy arriving at it is **destroyed** (removed through `VoxelWorld`, which rebuilds the colliders and may send debris), and the walk continues with the remainder. So a thin wooden counter breaks and passes part of the blast; a thick stone wall stands and shields. The same walk decides which voxels the crater removes, so crater and cover agree.
   - Cost stays bounded by `Radius` and the number of targets; the walk is a short grid traversal.
9. **Blast knock scales with mass: approved, plus a blast-back package.**
   - Mass scaling as designed in 8.1: a child is thrown further than an adult.
   - **Blast-back package (owner idea; judged feasible, scoped small).** An Osmosis package that is granted to a character when a blast reaches him above a threshold, for a short time: flags (`blasted`, `airborne`, `staggered`), controls limited, and an **animation layer** that plays the blast reaction (thrown back, arms flung, a stumble or a roll on landing, using the foot planting and IK that already exist). It reads the impulse the engine reports (direction and strength) so a small blast gives a stagger and a big one a launch. It fits the existing package and layer systems (the pat-down and pick-up layers are the same kind of thing), so it is a layer plus data, not a new engine.
   - **Ragdoll later.** The package is the first version, and a physical ragdoll (deferred in the master plan) can take over from it above a larger threshold, so the two are layered, not rivals. The package is a separate milestone after P5b and after the physics lifecycle exists; it is not part of P1 to P5b.

### 13.1 What the next agent does first

1. Read sections 1 to 11, then this section. Read the code listed in `EnginePlan_Master.md` ("Next: the BEPU adapter").
2. Build P1 to P4 in order, each with tests (section 11) and, at the end of P4, a demo run for the owner (crates, thrown items and scraps on real physics, including the stairs).
3. Do not start P5 onwards before the owner has seen the P4 demo.
4. Items added by these decisions and not yet in the build order: push contacts and push resistance (decision 4, with P2 or P3), `blastResistance` in the blast walk (decision 8, with P5b), the blast-back package (decision 9, after P5b), the terrain builder interface (decision 1, with P1).

## 14. Build log and what the build taught (kept short; newest last)

Code: `BTTYEngine/Physics/Voxel/`. Tests: `Tests/BTTYEngine.Tests/VoxelPhysics*Tests.cs`.

### P1 Terrain and gravity: built
- `VoxelPhysics` (an `ISimSystem`, divisor 2, 60 Hz, 2 substeps, 4 velocity iterations) owns its own `Simulation`; `TerrainColliders` builds the statics of a chunk through `ITerrainColliderBuilder` (superseded: see P4, each merged box is its own static, not a compound) (`MergedBoxTerrainBuilder`: greedy X, Z, Y merge per material, interior voxels merged too). Colliders are built synchronously for the chunks a body's bounds (radius, plus two steps of velocity) touch, rebuilt when a voxel becomes solid or open, dropped after `ChunkIdleSeconds` with no body near. Sleeping bodies near an edited chunk are woken.
- **The seam risk (section 11) was real.** A crate sliding at 3 u/s lost two thirds of its speed and hopped at a chunk boundary: its front bottom edge caught the internal face where two boxes meet (a ghost collision). Fixed in the narrow phase, not in the shapes: a contact on a face with solid voxel on both sides is neutralised (`PhysicsShared.IsInternalFace`, workers read a per-chunk solid grid the main thread filled). It samples the cells around the contact point, so the top edge of a seam face is caught and the edge of a real step is kept. Fallback C (meshes for floors) was not needed.
- The merge does not look across chunk boundaries, so an edit dirties only its own chunk (the neighbour rebuild in 3.3 is unnecessary). A material-only change updates the material grid without rebuilding the shape.
- BEPU does not free the child box shapes of a compound when the compound is removed; the adapter removes them itself.
- Gravity scale and damping are applied by the main thread before the step (a velocity nudge per awake body), not inside the vectorised integrator callback, so the callback looks nothing up. Gravity is therefore not exactly zero inside a substep for a scale 0 body (an error of order g dt squared per step, about 3 mm).
- Create and Remove are immediate, and throw if called during the step (nothing the adapter calls back into game code runs mid-step, so the queue of 5.2 added no safety).
- Terrain builds run on the main thread. Moving the merge to a worker is possible (the builder is a pure function of a `ChunkSnapshot`) but not needed yet.
- Allocation: 300 steps with 50 bodies, some still moving, allocate 0 bytes once the chunks are built (a chunk build allocates its two 8 KB grids once).

### P2 Lifecycle, kinematic hero, push contacts: built
- `PhysicsBody` (id plus generation), `BodySpec` (factories `Sphere`, `Box`, `Capsule`, then `with { ... }`), mass from `Mass`, else density times volume (density from the spec, else the material, else `DefaultDensity`), friction the same way. `SetMaterial` swaps material, mass and inertia on the fly. The cap recycles the oldest `Expendable` body and reports it; bodies below `WorldFloorY` or beyond `OutsideMargin` of the world are removed after the step. Both raise `BodyRemoved` with the owner object. `ChemistryBody.Position` follows the pose after every step. Shapes are freed with their body (tested through `ShapeCapacity`, which stays flat over 700 create and remove cycles).
- **Hero.** A `Kinematic` spec is moved by the controller through `SetVelocity` each frame; BEPU integrates it, gives it no gravity, and the narrow phase lets it collide with dynamic bodies only (never the terrain, which the controller already handles). BEPU wakes a sleeping crate the hero touches, so no wake loop was needed.
- **Push contacts (decision 4).** Each step `PushContacts` lists every dynamic body a kinematic body touches: the body, the unit normal from the pusher, `Pressing` (the pusher's own speed along the normal, not the relative speed, because a crate being pushed soon moves with him and the relative speed would read zero) and the body's mass. `PushResistance.SpeedScale(mass, strength, maxPushableMass)` is the first-guess curve as a pure function (full to 20 percent of strength, down to 20 percent of walk speed at strength, then 0). The controller owns the use of it: it reads last step's contacts, scales his speed, and sets the `pushing` and `pushingHeavy` flags. The one step of latency (1/60 s) gives a new contact at most a few centimetres of full speed push.
- **BEPU's contact normal points from B to A**, not A to B. This was wrong in my first draft of the seam filter and the push code (the seam test still passed by symmetry); both are fixed and the push test would catch it again.
- The body cap counts dynamic bodies only; kinematic bodies have their own cap (`MaxKinematic`, 16).
- Existing allocation tests in the suite (`AirFieldTests`, `AnimationClipTests`) failed in a few full-suite runs that rebuilt first, on a busy machine, and passed in 30 of 30 runs with `--no-build` (and 25 of 25 on the commit before this work). They measure per-thread bytes without warming every code path. The physics tests run in their own non-parallel collection (last) and warm up with a throw-away scene. The older tests were not changed.

### P3 Per-body friction array: built
- `VoxelPhysics.GripProbe` takes any `IGripProbe` (a `ChemistryGripProbe` in practice). Once per step, on the main thread, each awake body gets two numbers in flat arrays indexed by BEPU handle: its own friction (spec or material, less `slipWet` times the `ChemistryBody.Wet` of a wet body) and the grip of the surface under its centre (material, wetness and slippery coating, from the probe at the cell below its lowest point). The narrow phase reads only these: terrain contact friction is the geometric mean of the two (decision 6); body against body is the geometric mean of the two own frictions (a film on both). Where the probe has no data, the material of the voxel at the contact point decides, from a per-chunk material grid the main thread keeps current (a material-only edit updates it without a rebuild). One probe sample per body per step: a body straddling a soaped and a dry cell gets the grip of the cell under its centre.
- **BEPU 2.4.0 friction is a quarter of the coefficient for a box face.** Found by test, reproduced in a bare BEPU simulation with a plain static box and the repository's own old callbacks (so it is not the adapter): the friction limit follows one contact's normal impulse, not the sum, so a manifold of four contacts grips with mu / 4 (a box holds on a slope up to atan(mu / 4); a single contact sphere up to atan(mu); a two contact edge mu / 2). The adapter multiplies the coefficient by the manifold's contact count, and the tests pin the absolute value (a box holds on a 27 degree slope and slides on a 35 degree one for mu 0.6, including straddling a chunk seam; a sliding box stops in v squared over 2 mu g). The side-scroller's old callbacks (0.2) therefore grip a fifth of what they say; untouched, as asked.
- **BEPU 2.4.0 has no restitution** (`PairMaterialProperties` is friction, recovery velocity and spring only). The design's "restitution from the two material entries" (6, 7.1) is not built; bodies do not bounce. Contact spring tuning can fake a little bounce; not attempted. Open item for the owner (the Hero World grenade and thrown items bounced a little in the old integrator).
- Waking a sleeping group allocates a few hundred bytes inside BEPU for that step; steady state (flying, sliding, landing, sleeping) allocates zero, which the test measures after the wake.

### P4 Collision events: built
- `VoxelPhysics.Impacts` (after each step, valid until the next) lists `ImpactEvent { A, B, Point, Normal, ApproachSpeed, MaterialA, MaterialB }`. `A` is always a body, `B` none for terrain (then `MaterialB` is the material of the voxel touched, from the chunk material grid). `Normal` points away from what A hit (up for a crate landing on a floor).
- Workers (narrow phase) compute the closing speed along the contact normal from the velocities before the solver runs and write a record into their own fixed buffer when it passes `MinImpactSpeed` and the contact will touch within this step (speculative contacts count; a fast body is stopped exactly at the surface, so the next step would read zero). When a buffer is full the hit is dropped and counted (`DroppedImpacts`). Contact velocity is linear only (spin is not included).
- The main thread merges the buffers, sorts them by (A, B, fastest first) so a replay and a multi threaded run agree, and applies the per pair cooldown (`ImpactCooldownSeconds`, a small open addressing table keyed by both bodies' slot and generation). I moved the cooldown from the workers to the main thread: a body touches several statics and pairs in parallel, so a per body "last reported" array written by workers would race. Same observable behaviour as 7.2, no locking, deterministic.
- Tests: a crate resting for ten seconds emits nothing; a crate dropped from 2 m emits one event at sqrt(2 g h) within a few percent, with the right normal, point and both materials; a landing under the threshold emits nothing; a body dropped on another reports both bodies; a crate thrown at a wall reports one wall hit at its true speed, not one per step; a second hard hit after the cooldown is reported again; replays match; the buffer cap drops and counts; 300 steps of gathering and reading allocate nothing.
- **Compound terrain was wrong for fast bodies, so the terrain is now one static per merged box.** BEPU 2.4 reduces a compound pair's manifold to four contacts and prefers penetrating ones: a crate resting on the floor lost its speculative contact with a wall in the same chunk compound, hit the wall late (13 cm deep) and the event read half the true speed. With a separate static per box every pair keeps its own manifold. This changes only how the adapter turns the builder's boxes into BEPU objects (decision 1 allows it); a flat floor is still one box per chunk. Friction scaling by contact count and the seam filter are unchanged and still hold.

### Hero World on the adapter (demo run after P4)
- Crates, thrown items, grenades and the paper scraps are now `VoxelPhysics` bodies; the hero is a kinematic capsule driven by his own walk, and `PushContacts` scale his speed through `PushResistance` (adult strength 600 kg, child 250 kg, first guesses). Water buoyancy and drag (`FluidCoupler`) and hot air (`AirCoupler`) are applied by the demo as impulses each frame (the P5 couplers will take that over). The side-scroller is untouched.
- Not carried over: the throne's prop cells are not voxels, so thrown items and grenades pass through the throne;  explosion debris and sparks stay on the old particle path (visual only).
- Bounce: BEPU 2.4 (still the latest stable; 2.5 is beta only) has no restitution, so `BodySpec.Restitution` is applied by the adapter: on a hard terrain hit (an impact event) the body's normal velocity is set to Restitution x approach speed. Terrain only, not body against body; hits under `MinImpactSpeed` settle. The demo uses 0.3 for thrown items and 0.35 for grenades.
- Bounce modes (`VoxelPhysics.Bounce`, K in the Hero World demo): Impulse (default, terrain only, exact) or Spring (BEPU's BouncinessDemo recipe: per body damping ratio from Restitution, spring frequency 6 Hz, max recovery velocity unlimited, and the solver switched to 8 substeps of 1 iteration because a spring contact needs a fast solver). Spring works body against body, but the same drop gives 78% of the ideal height against 91% for Impulse, the ball sinks about 15 cm into the floor on impact, and at the adapter's normal 2 substeps it gives only 18%.
- **Open decision (owner, 2026-12-07): which bounce mode to keep.** Both stay for now, Impulse the default. The owner wants bodies to bounce off each other (more realism), which today only Spring does; the alternative is extending Impulse to body pairs. Both looked very good in the demo. Decide before the P5 blast tuning; before choosing Spring, run the friction and stacking tests in that mode (its 8 substeps of 1 iteration apply to every body).
- Restitution now comes from the material definitions (`restitution`, next to friction and density; `BodySpec.Restitution` below 0, the default, means use the material). Impulse mode now covers body against body as well as terrain: the higher of the two values, one impulse along the normal shared by mass (momentum kept, kinematic bodies and terrain unmoved), only for hits above `MinImpactSpeed`, linear velocity only (no spin exchange). Spring mode still takes its damping from the bodies alone, not the terrain material. This removes the main reason to prefer Spring in the open decision above. Demo values are first guesses (stone 0.2, wood 0.25, steel 0.35, rubber 0.8).
- Rolling resistance (owner saw balls travel too long; BEPU has none, so a ball launched at 3 m/s still did 1.1 m/s after 8 s): material value `rollingResistance`, higher of ball and ground, applied to spheres touching terrain from above as r x g of horizontal speed per second, spin reduced in step. Spheres on terrain only (not on top of other bodies, not capsules). They were rolling, not sliding: the demo drew them as cubes that never turned.
- A character does not bounce what he walks into: no restitution when the kinematic side is the one moving in (he walks at 2.4 m/s, above MinImpactSpeed, and was batting items away). Learned for design decision 4: PushContacts arrive too late to resist a heavy loose object (the first touch shoves it at full walking speed and it slides out of contact), so the Hero World applies PushResistance from a proximity check just before contact; a P5+ character controller should do the same.
- **Decided (owner, 2026-12-07): Spring bounce mode removed.** Impulse is the only bounce; the Spring notes above are kept as the record of why.
- **Build order changed (owner, 2026-12-07):** P5 sparks, then P6 couplers on rigid bodies, then P5b blasts (blasts are tuned once water and air forces are final).

### P5 impact sparks (built 2026-12-07)
Section 7.3 and ChemistryCoupling section 3 could not be built as written: a `spark` rule with a material source is rejected by RULE3, `Apply` on the struck stone lights nothing, and `Apply` ignores wetness. Built as agreed with the owner instead:
- A `spark` element, and ordinary ignite rules for what it lights (dry grass and straw 0.9; grass, wood and cloth 0.1; each times the material's flammability).
- A separate `impacts` table: `{ between: [a, b], emits, minSpeed, chance, reach }` (DEF051 to DEF054). The materials do not change; they throw off an element. Demo data: steel on stone, steel on steel, 3 m/s.
- `ChemistrySim.Strike`: tries every exposed cell within `reach` of the contact once; never a wet cell or one in or beside water; what catches burns as `fire`.
- `ChemistryImpactCoupler` (ISimSystem after the physics, same divisor) reads `VoxelPhysics.Impacts`, uses the per-step random stream, and raises `Struck` for effects. `minSpeed` below the physics' `MinImpactSpeed` (1.5) has no effect.
- Not covered: terrain material is not part of `Apply`, so the torch and grenade behave as before; bodies carrying a `ChemistryBody` (crates) are not lit by sparks, only voxels.

### Axe, reported hits and cutting (2026-12-07, owner request)
- `ChemistryImpactCoupler.Report(materialA, materialB, point, normal, speed)`: hits the physics does not see (a swung blade) are judged by the same `impacts` table on the next step.
- Material `chopHits` (DEF055) and `VoxelCutter` (`BTTYEngine/Voxel/`): hits needed to remove one voxel; wood takes 3 in the demo.
- Hero World: an axe (package `tool.axe.basic`, capability `tool.chop`, left click or Space; right click still throws), a stone slab along the dry patch and a tree with a leafy top (material `leaves`, flammable; not treated as ground, so the hero walks under it; it settles with the trunk and falls apart at the third block).
- Limits: the swing and its 7 m/s edge speed are demo code; no felling (the tree settles by one voxel); a thrown axe is one steel body, so a handle-first landing also sparks (per part materials are not supported).
- Fixed on the way: the demo's `SimRng` field was `readonly`, so as a struct it returned the same number every call (debris and sparks stacked on each other).
- Burnt trees and grenade chains (2026-12-07): leaves now burn away completely, wood burns into `charcoal` (2 chops) in the shared demo definitions, and a blast sets off grenades within 2.8 units (no shielding by walls; one in the hand is left alone). Demo flag `--burn-tree`.

### P6 water and air on rigid bodies (built 2026-12-07)
- `VoxelPhysics.Fluid` and `.Air` (`Physics/Voxel/VoxelPhysicsForces.cs`): applied on the main thread before each timestep with `FluidCoupler` and `AirCoupler`; `GetSubmerged(body)`.
- `BodySpec.Displacement` (0 = mass over density, never more than the shape, so a steel pistol sinks; a hollow ball is given its whole volume) and `DragArea` (0 = a quarter of the shape's surface).
- Still air is skipped, so throws are as before. Sleeping bodies wake only for lift, current or wind above 0.5 m/s2, or when their water drains away.
- Spin: the lift acts through the body's inertia (capped per step for thin things) and the fluid's angular drag damps it.
- Hero World: the demo's own water and air code is gone; items float or sink (the stick floats), balls float, floating items settle and are picked up where they are.
- Not covered: the hero's own buoyancy, water pushed aside by bodies (one way coupling), and splashes.
- Water energy and splashes (owner feedback, same day): hollow balls bounced off the surface like a trampoline. Added quadratic water drag (coefficient 0.3 on the shape's average section) and damping of vertical motion while a body breaks the surface; `VoxelPhysics.Splashed` reports entries above 1 m/s. Hero World draws voxel ripple rings and drops. The hero's wading and bullets make no rings yet.

### P5b blasts (built 2026-12-07)
- `BlastCoupler` (`Physics/Voxel/`): `Detonate`, `Exposure` (share reaching a point through cover), `KnockOn` (characters), `DebrisThrown` and `Blasted` events; `VoxelPhysics.BodiesWithin`. Blast data in a `blasts` table (DEF056, DEF057); materials gain `blastResistance` (DEF058), which is both what a voxel absorbs and what destroys it (decision 8, one field).
- Push: `min(maxSpeed x (1 - d/radius), impulse x falloff / mass) x exposure`. The distance limited cap is a change from 8.1: without it every light thing left at the same top speed.
- Crater: below the surface only inside the bowl, so it can still be climbed out of; above it, within the crater radius. Soil layers shield each other, so the demo's power is 20.
- Heat: a pool of four `PointHeat`s fading over one second.
- Hero World: the grenade uses it (the demo's own crater, rim fire and pushing are gone); the chain respects cover; the tree comes down where its trunk is blown out. New in play: the hero can catch fire from a blast within 1.8, and stone mostly survives.
- Cover test (2026-12-07): the map is now 64 x 64, with a stone and a wooden wall at the south end, a spare grenade behind each, and K for a blast 1.5 in front of the nearer wall. Cover for the chain is judged before the blast breaks anything, as the engine already does for bodies and the hero.
- Not built: the blast back package (decision 9), severing, water attenuating a blast; the side-scroller keeps `VoxelWorld.Explode`.

### P7 Hero World migration (built 2026-12-07)
- Crates, thrown items, grenades and scraps had already moved to the adapter in earlier steps; this removed what was left behind: the unused `StepBall` mover and the air force on hand moved particles.
- Still moved by hand, on purpose: sparks, chips, smoke and ripples (for the eye only, and more of them than the body cap allows) and the hero's own controller.
- Fixed: the throne is a prop, so bodies had been passing through it since they moved to the adapter; six fixed (kinematic) boxes make it solid. Its spikes are left open.
- Also since P5b: bullets wear down whatever the axe can cut (`VoxelCutter`, shared damage).

### Blast push by area and weight (2026-12-07, owner's description)
- Replaces the P5b push formula. `impulse` is now per square metre: speed = `min(maxSpeed x (1 - d/radius), impulse x (1 - d/radius)^2 x area / mass) x exposure`, where area is the body's drag area or its average cross section. Below `minSpeed` the body is not stirred or woken.
- So near a blast paper reacts far more than a grenade, near the edge paper still stirs where a grenade does not move, and heavy crates hardly shift. A grenade set off by the chain keeps the push the blast gave it. Things drawn much larger than their weight (the demo grenade) set `DragArea` to a realistic one.
- Characters are unchanged (`KnockOn`, from `knock` and mass).

### Blast back: the stumble (built 2026-12-07)
- Owner: the reaction is a stumble backwards, staying on the feet (no launch or knock down for now); a hard one drops what is held; someone seated stays seated.
- Only characters have it. Loose objects react through the physics push, voxels by their material; the package never touches them.
- `BlastStumble` (`Animation/`, a layer like `PatDown`): the knock speed from `BlastCoupler.KnockOn` gives nothing, a light stagger or a hard stumble; it carries the body (the game moves it, so walls stop it), leans the trunk, flings the free arms and takes catching steps with the leg solvers, with planted feet held still.
- Package `reaction.blast` grants `reaction.stumble` while the `staggered` flag is set; its `params` are the tuning. The game adds it as a source on the character and removes it when the stumble ends.
- Hero World: control is lost for the first half of a hard stumble and halved in a stagger. Not built: being thrown off the ground, ragdoll, falling, reactions for other kinds of character.

### Blast hit report (built 2026-12-07)
- `BlastHit`: position, direction, distance, exposure, strength (compare with a toughness), pressure (kick per square metre), velocity and impulse given, heat and delay. The engine reports; each game decides what it means.
- Bodies: the `Reached` event, once each, after the blast's work is done, so a handler may remove bodies or detonate again. A body too heavy to stir is still reported; one fully covered or out of reach is not.
- Characters: `Reach(blast, position, centre, mass)`, asked before `Detonate`.
- Heat is a strength in the blast's own `heat` units, not a temperature. Delay is distance over the new `waveSpeed` (default 340); nothing waits for it yet, the blast is still instant.
- Not reported: voxels and chemistry bodies that have no physics body.

