# BTTYEngine Enhancement Program: Master Plan

Status: Draft v0.2, owner decisions D1 to D5 recorded in section 10 (planning only, no engine code changed)
Branch: `feature/engine-enhancements-plan`
Built from three research notes in [research/](./research/):
[Chemistry and Fluids](./research/Research_ChemistryAndFluids.md),
[Animation and Osmosis](./research/Research_AnimationAndOsmosis.md),
[Architecture Review](./research/Research_ArchitectureReview.md).
Feature specs: [ChemistryEngine_BotW.md](./ChemistryEngine_BotW.md), [Fluids.md](./Fluids.md), [Osmosis.md](./Osmosis.md), [ProceduralAnimation_Feasibility.md](./ProceduralAnimation_Feasibility.md).

Evidence tags used below: **[V]** verified by reading code or a primary page, **[S]** secondary source or search snippet only, **[A]** analysis or estimate, not measured.

---

## 1. Goal and order

Add four features to BTTYEngine, each proven by a runnable proof-of-concept demo before the next starts:

1. **Chemistry** (BotW-style element and material rules, fire spread) first, as you asked.
2. **Fluids** (water that extinguishes fire and floats BEPU bodies).
3. **Osmosis** (object-granted capabilities, deterministic resolver).
4. **Procedural animation** (voxel rig, layers, IK).

Osmosis has almost no dependency on Fluids or Chemistry and is the cheapest feature. If you want an early second win it can run in parallel with Fluids [A, architecture review 5.3].

## 2. What the research changed in our earlier assumptions

| Earlier assumption | Finding |
|---|---|
| Rendering rotated voxel parts might be a blocker (feasibility doc, phase 0) | **Low risk.** `Hero.cs:203-214` and `EnemyController.cs:172-186` already draw sprite chunks with different world matrices, and `VoxelEffect.Apply` accepts any matrix [V]. The real gap is a **per-part pivot**: `AnimChunk` centres meshes on the box centre and `BvxLoader` ignores the header pivot bytes [V]. |
| Authoring a rig needs a new editor | `Tools/VoxSplit` already reads MagicaVoxel scene-graph names and translations [V]. Hierarchy and pivot export are the gap. |
| `FireEmitter`/`FireManager` might be replaced | **Keep.** They become the visual layer for burning cells. A few small prerequisite fixes are listed in section 5 (F0.9). |
| BotW rules are well documented | **Only secondhand.** The GDC Vault page is abstract-only, and the rules come from press coverage [S]. Treat as design inspiration, not a spec. |
| Fluids.md baseline is a PBF/XPBD particle solver | Research recommends **cellular water first**, with a small particle pool (PBF) only for splashes. Agreed by the owner (decision D2); Fluids.md amended. |
| "Deterministic fixed step" is a given | Not today. The engine is variable-step, with unseeded `Helper.Random`, and the only fixed-step loop is private to `FireManager` [V]. Needs `SimClock` and `SimRng`. |

## 3. Shared foundations (Phase 0)

All four features depend on these. Keep them minimal.

- **SimClock**: one accumulator, systems tick at integer divisors of a base rate. Systems are `ISimSystem`.
- **SimRng**: small seedable struct. Used inside simulation code only; `Helper.Random` stays for pure visuals.
- **DefinitionDb**: JSON definitions (materials, elements, rules, later Osmosis packages and fluid profiles), loaded from a `Stream`, with string ids mapped to byte ids at load. **System.Text.Json source generation**, not the content pipeline, because iOS has no JIT and agents can edit JSON easily.
- **Material byte** on `Voxel`/`SpriteVoxel` (the review assumes a new byte, 10-byte voxel) plus a **voxel-changed hook**. Element state is a **sparse side layer**, not a widened voxel.
- **Sim layer is GraphicsDevice-free** (`BTTYEngine/Sim/`, `Defs/`, `Diagnostics/`) with rendering as thin adapters. This is what makes headless tests and a headless runner possible.
- **Telemetry**: counters plus an event ring, shown by one SpriteBatch debug overlay.
- **Mesh-rebuild budget** in `VoxelWorld`: `SetVoxelActive` queues up to 27 chunk rebuilds per voxel and only one chunk rebuilds per 10 ms (`VoxelWorld.cs:84-95,224-230`) [V]. A spreading fire will saturate this, so batching is mandatory before the Chemistry demo.
- **Rule 3 enforced in the validator**: loading rejects any material-to-material rule.

## 4. Project layout

- `Demos/Demos.sln`: separate DesktopGL `Exe` projects, one per feature (ChemistryDemo, FluidsDemo, OsmosisDemo, AnimationDemo), plus a shared host library (`BTTYDemoHost`, `DebugOverlay`). Own `Demos.mgcb`; do **not** reuse `VoxelShooter.mgcb` (it depends on Tiled pipeline DLLs). Run with `dotnet run` on macOS.
- `Tests/BTTYEngine.Tests`: xUnit, deliberately **outside** `BTTYEngine/` because the engine csproj globs every `.cs` under its folder [V].
- `Tools/BTTYSim`: headless runner and validator CLI (section 6).
- VoxelShooter stays untouched until a feature is proven in a demo. Then the game adopts it.

## 5. Backlog (dependency ordered; sizes S under 1 day, M 1-3, L 3-8, XL over 8)

Full tables with dependencies are in [Architecture Review section 5.3](./research/Research_ArchitectureReview.md). Summary:

**Phase 0 foundations (10 items, about 2-3 weeks)**
F0.1 build hygiene (S) -> F0.2 test project and CI test job (S) -> F0.3 SimRng (S) -> F0.4 SimClock and determinism harness (M) -> F0.5 DefinitionDb, JSON loaders, diagnostics (M) -> F0.6 telemetry (S) -> F0.7 material byte and voxel-changed hook (S-M) -> F0.8 mesh-rebuild budget (M) -> F0.9 `IParticleSink` and RNG injection in `FireEmitter`, with pooling, instance injection and de-duplicated tuning constants (S) -> F0.10 Demos solution, host and overlay (M).

**Phase 1 Chemistry (8 items)**
C1.1 rule schema and validator (M), C1.2 sparse element layer, 6-neighbour spread, burn timers (M), C1.3 burn-out conversion with batched meshes (M), C1.4 fire visual adapter feeding `FireEmitter` and at most 8 point lights (M, `VoxelEffect.cs:16`), **C1.5 demo "Burn and Douse"** (S), C1.6 water extinguish and wind bias (S-M), C1.7 entity materials such as Asteroid via overlap queries (M, BEPU reports only dynamic-vs-dynamic contacts), C1.8 heat lift on BEPU bodies (M).

**Phase 2 Fluids (9 items)**
L2.1 profile schema (S), L2.2 spatial hash and SoA store (M), L2.3 PBF/XPBD solver with NaN containment (L), L2.4 boundary provider from `VoxelWorld` (M), L2.5 **own** particle renderer because `ParticleController` is capped at 300 (M), L2.6 BEPU buoyancy and drag (L), L2.7 chemistry bridge (S), L2.8 quality tiers and mobile budgets (M), L2.9 surface meshing (L, optional). Cellular water (the Tier A plan below) is built in C1.6 and the Chemistry demo first.

**Phase 3 Osmosis (6 items)**
O3.1 contracts and package schema (M), O3.2 runtime with hysteresis and linger (M), O3.3 deterministic resolver with permutation-invariance tests (M), O3.4 winner/loser telemetry (S), O3.5 reference packages (pistol, stairs) and demo (M), O3.6 `InputManager` bridge (S-M). First fix the spec gaps listed in section 8.

**Phase 4 Animation (9 items)**
A4.0 rig spike with pivots (S-M, go/no-go gate), A4.1 rig, pose, clip (M), A4.2 layers, masks, additive modifiers (M), A4.3 baked model format v1 plus VoxSplit, see the authoring roadmap below (M), A4.4 two-bone IK, FABRIK, foot plant, grip sockets (L), A4.5 inertialization and proportional retargeting (M), A4.6 Osmosis bridge (M), A4.7 ragdoll blend (L, optional), A4.8 damage and dismemberment (L, see below).

**Cross-cutting: lighting (backlog, not scheduled)**
Today's `VoxelEffect.fx` is direct lighting only: one directional Lambert sun, a flat ambient colour, up to 8 unoccluded point lights, and AO baked into vertex colours per chunk from adjacent voxels (`Chunk.CalcAO`). There are no shadows, no bounce light and no point-light occlusion (a fire lights through walls). Verified by reading the shader. The default sun has a negative Y, so top faces light only if a demo sets a positive Y component. Options, in rising cost:
- **LT1 voxel light grid (recommended first, M-L):** flood-fill block light, Minecraft style. Burning cells from Chemistry are the sources, light stops at solid voxels, updates through the `VoxelChanged` hook and the rebuild queue, baked into vertex colour so no shader rewrite is needed. Pairs with C1.4.
- LT2 re-bake AO across chunk boundaries (S): diagonal and cross-chunk lookups currently count as unoccluded (`Chunk.IsVoxelAt`); this also likely explains the faint groove at chunk edges seen in the Fire demo.
- LT3 sun shadow map (L).
- LT4 voxel cone tracing or similar global illumination (XL, heavy on mobile).

## 6. Proof-of-concept demos

| # | Demo | Shows | Days [A] | Success criteria (abridged) |
|---|---|---|---|---|
| 1 | **Burn and Douse** (Chemistry) | One voxel ignites grass; fire climbs a fence, stops at stone, burns out; wind biases spread; cellular water extinguishes it with steam; wet cells re-ignite less; a BEPU crate floats | ~6 | Same seed gives same burn pattern; new material added by JSON only; zero per-frame allocations; under 1 ms for 400 burning cells on mid-range Android (target is the research agent's, not sourced) |
| 2 | **Fluids splash** (stretch of demo 1, then FluidsDemo) | 1,500 to 3,000 PBF particles in a local pool | ~5-8 | Measured mobile cost decides whether Tier B ships; falls back to cellular only if not |
| 3 | **Osmosis headless, then in-game** | Walk up to a pickup, capability granted, lingers, evicts; overlapping sources resolve visibly | 3 + 3 | No flicker at radius boundary; overlay matches resolver trace exactly; third package needs only a JSON file |
| 4 | **Voxel puppet** (D0) | 6-8 part rig rotating about proper pivots | 2 | Correct lighting on rotated faces; 100 puppets at 60 fps on desktop; seams acceptable to you |
| 5 | **Layered locomotion, IK, inertialization** (D1-D3) | Walk/run blend, additive limp and breathing, upper-body mask, planted feet, weapon grip, pop-free transitions | 4 + 5 + 2 | Limp toggle changes walk without a new clip; foot slide under 5 percent of body speed; no pops in per-joint trace |
| 6 | Spring tail (D5, optional) | Chain via FABRIK or verlet | 2 | Segment lengths within 1 percent; stable at 30 fps |

Demos 1 and 3's headless half can start as soon as Phase 0 items F0.1 to F0.7 exist. Demo 4 can run in parallel with demo 3.

## 7. Specialised tools worth building

Ranked by value over effort (merged from the architecture and animation reports):

1. **Definition and rule validator CLI** (`BTTYSim validate Defs/`), S. Shares the loader from F0.5. Delivers the "fail loudly" rule of all three specs and runs in CI.
2. **Headless simulation runner** (`BTTYSim run --scenario --ticks --seed --dump`), M. Enables determinism regression, performance baselines and fast agent iteration with no window.
3. **Golden hash and diff tool**, S. Finds the first tick where two runs diverge.
4. **Explain tool** (`BTTYSim explain fire grass`), S. Later extended to explain Osmosis winners.
5. **Osmosis lint and trace dump**, 1-2 days after the resolver exists.
6. **Pose and clip preview viewer** (in-engine, orbit camera, joint sliders, clip scrubber, layer weights, hot-reload), 3-4 days. Replaces a full clip editor for a long time.
7. **VoxToBvx/VoxSplit rig and pivot export**, 2-3 days.
8. **Demo recorder** (scripted input replay plus `--screenshot-every N`), M. Cheaper than OBS for dev use.
9. Later: material painter, clip recorder, fluid tuner.

A full keyframe clip editor, BVH/glTF import, ragdoll and Motion Matching are explicitly deferred until earlier demos show a need.

## 8. Spec changes to make before coding

**Osmosis.md** (from the animation report) [A]:
- Split the stateful hysteresis and linger tracker from a pure resolver.
- Quantize distance before the tie-break so float noise cannot flip winners.
- Define precedence when `stackMode`s are mixed in one group, and how `capabilityId` and `conflictGroup` interact.
- Run linger on the fixed-dt simulation clock.
- Reserve a slot/claim field now (chairs, doors); do not persist grants in saves.
- Keep the resolver in a pure .NET project or a MonoGame-free folder so tests stay light.

**Fluids.md**:
- Amend the decision log: cellular water is the baseline, PBF is a local-dynamics extension (decision D2).
- Note that `PhysicsManager` starts BEPU with zero gravity (buoyancy needs it enabled), `PhysicsLayers.ShouldCollide` always returns true, and `ParticleController` is capped at 300 [V].

**ChemistryEngine_BotW.md**: note that the three rules are secondhand and that the validator enforces rule 3.

## 9. Risks (top items)

| Risk | Mitigation |
|---|---|
| Voxel mesh rebuilds saturate when fire or water change many voxels | F0.8 budget and batching before the demo; reuse `DoAsyncUpdate` if viable |
| Rotated voxel parts look poor | A4.0/D0 is a go/no-go gate; overlap voxels at joints |
| PBF in C# too slow on phones | Measure in the demo 2 stretch; fall back to cellular only |
| CI breaks on first new project: CI installs .NET 9 but projects target net10.0; `NuGet.Config` is untracked and points at a personal path; BEPU `2.4.*` floats; `*.lscache` not ignored | F0.1 first, and your decisions D1 |
| Determinism across architectures and iOS AOT behaviour | Unverified [I]. Use fixed step, integer or seeded RNG, quantized values; confirm with a real build |
| Primary sources not fully read (GDC BotW talk; Hecker 2008; Bollo 2018 slides; Sims paper) | Read before implementing each technique |
| Scope creep (Osmosis into AI; Chemistry into real chemistry) | Keep each spec's non-goals; validator blocks surprising rules |

## 10. Decisions

### 10.1 Decided by the owner

| # | Decision | Consequence for the plan |
|---|---|---|
| D1 | CI bumped to SDK 10 | Both jobs in `dotnet.yml` now `10.0.x` (verified). |
| D2 | Cellular water is the Fluids baseline; PBF is an optional local-splash extension | Fluids.md decision log amended (v0.2 entry). Cellular water is built inside Chemistry (C1.6) and the Burn and Douse demo. L2.2 to L2.6 (PBF) move to "after the cellular baseline is proven". |
| D3 | The engine supports **full 3D** | Simulation uses 6-neighbour logic from day one; 2.5D (`Z_CHUNKS = 1`, as VoxelShooter uses today) is the special case. Demos run with `Z_CHUNKS > 1`. VoxelShooter is unchanged: new code is additive and the game keeps its current world shape until a feature is proven. Fire visuals must work from burning cells, not only stacked 2D `FireEmitter` grids (see C1.4). |
| D4 | **Desktop first**; mobile efficiency and memory later | Mobile budgets, vertex-buffer caching and device profiling move to a later hardening phase. Design stays allocation-free and sparse, but no device testing now. The 1 ms Android budget in the demo criteria becomes a later stretch target. |
| D5 | First animated character is a **new humanoid** made for the demo | Does not touch the player hero or any enemy. D0 art is a new 6 to 8 part humanoid. |

| D6 | MonoGame is pinned to **3.8.5.4986-develop, locally only** | The `4986` pins live in the owner's working tree and are **not committed**, because CI cannot use `4986` yet. Committed csproj files stay on `4405-develop`. The local feed (`~/Downloads/mg-nuget`) holds `4986`. The new test project references `4986`, so it will not restore on CI until CI can. |
| D7 | `Voxel` grows to 10 bytes with a new material byte | F0.7 adds `Material` as a new field, not packed into `Type`. |
| D8 | Convert the old `.sln` to `.slnx` with valid projects | Done: root `VoxelShooter.slnx` generated with `dotnet sln migrate`; all projects resolve. The old `VoxelShooter.sln` files are kept for now (the READMEs reference `VoxelShooter.sln`). `Tools/VoxSplit` is not in it yet because it is untracked. |
| D9 | Demos adopt `SimClock` first; the game adopts later, after a feature is proven | Matches the plan. VoxelShooter is untouched during Phases 0 to 3. |

### 10.2 Still open

1. **Old solution files.** Delete the old `.sln` files and update the two README references to `VoxelShooter.slnx`?
2. **Add `Tools/VoxSplit` to the `.slnx`** once it is tracked?
3. **Phase 0 progress** is tracked in section 12.

## 11. How agents will be used

Research is done. For implementation, suggested specialists (each on a feature branch, one worktree each if run in parallel):

- **Foundations engineer**: F0.1 to F0.10 (serial, one agent).
- **Chemistry engineer**: C1.x, after F0.7 and F0.8.
- **Test and tooling engineer**: `BTTYSim` validator, runner, golden tools, in parallel with Chemistry.
- **Osmosis engineer**: spec fixes then O3.x, in parallel with Fluids.
- **Fluids and animation engineers**: later phases, started only after their gates pass.

Agents will not install packages or change CI without your explicit approval.

## 12. Phase 0 progress (keep updated)

| Status | Item | Notes |
|---|---|---|
| Done | F0.1 build hygiene | Committed `26fc773`: CI on SDK 10 (both jobs), `global.json`, BEPU pinned to exactly `2.4.0`, `*.lscache` ignored. **Local only, uncommitted:** MonoGame `4986-develop` pins in all csproj files and `.config/dotnet-tools.json`. In that manifest `dotnet-mgcb-editor-linux` is removed because `4986-develop` of it is not in the local feed and `dotnet tool restore` fails without that change (the original `4405` manifest also failed to restore here). Verified by building BTTYEngine, TiledLib, TiledContentPipeline and the Desktop game; Android, iOS and Windows heads not built here. |
| Done | F0.2 test project | Committed `8a2d389`. `Tests/BTTYEngine.Tests` (xunit 2.9.3, Test SDK 17.14.1, runner 3.1.4, all from the local NuGet cache). 12 headless tests on `VoxelWorld`/`Chunk`: round trip, bounds, lazy chunk allocation, chunk boundaries, multi-layer Z (D3), null-safe neighbour queueing, rebuild flag. References MonoGame `4986`, so it will not restore on CI until CI can. No CI test job yet. |
| Done | Solution migration | Committed `4518629`. `VoxelShooter.slnx` replaces both old `.sln` files; READMEs updated. `Tools/VoxSplit` still to be added once it is tracked. |
| Done | F0.3 `SimRng` | `BTTYEngine/Sim/SimRng.cs`: PCG32 struct, integer-only, `ForStream`/`ForStep` helpers, stable FNV-1a stream names. Verified against the published PCG32 reference vectors (seed 42, stream 54). |
| Done | F0.4 `SimClock` and determinism harness | `BTTYEngine/Sim/SimClock.cs` (120 Hz base, per-system divisors, registration order = execution order, step cap with counted drops, `Alpha`, `StepOne`) and `SimHash.cs` (FNV-1a state fingerprint). Test proves frame-rate jitter does not change simulation state. 28 tests; 40 in the suite, all passing. Not yet wired into the game (D9: demos first). |
| Done | F0.5 `DefinitionDb` + JSON loaders + diagnostics | `BTTYEngine/Defs/` (System.Text.Json source-generated, comments and trailing commas allowed) and `BTTYEngine/Diagnostics/`. Elements, materials and rules load from several streams and merge. Byte ids come from ordinal sort (0 = none) so they do not depend on file order. Tags are a ulong bitset (max 64, 255 ids per kind). Rule 3 is enforced: a rule whose source is a material is error `RULE3`. Loaders return `LoadResult<T>` with coded diagnostics and never throw for bad data. 19 new tests (59 in the suite). Sample definition files arrive with the Demos project (F0.10). |
| Done | F0.6 telemetry | `BTTYEngine/Diagnostics/Telemetry.cs`: counters, gauges, fixed-size event ring (oldest first) and `JsonLinesSink` (one JSON object per line, events plus snapshots). GraphicsDevice-free; the SpriteBatch overlay that displays it comes with the Demos host (F0.10). 5 tests (64 in the suite). |
| Done | F0.7 `Voxel.Material` byte + voxel-changed hook | `Voxel.Material` (voxel is now 10 bytes, asserted by a test). `VoxelWorld.VoxelChanged` raises a `VoxelChange(X,Y,Z,Before,After)` from `SetVoxel`, `SetVoxelActive` and the new `SetMaterial` (which queues no mesh rebuild). Old `SetVoxel` signatures still work and reset material to 0; a new overload takes a material. Out-of-bounds and unchanged calls raise nothing. 7 tests (71 in the suite). |
| Done | F0.8 mesh-rebuild budget | `VoxelWorld`: an edit now queues only the chunks it can affect (own chunk plus neighbours when the voxel is on a chunk edge) instead of up to 27; interior edits queue one. The rebuild loop moved into headless-safe `ProcessRebuildQueue` with `RebuildIntervalMs`, `MaxRebuildsPerBatch` and an optional `RebuildBudgetMs`; defaults keep the original one-chunk-per-10 ms behaviour. Counters: `PendingRebuilds`, `TotalRebuilds`, `TotalRebuildsQueued`, `LastBatchSize`. 9 tests (80 in the suite). Not verified visually in the running game. |
| Done | F0.9 `FireEmitter` and `FireManager` fixes | New `IParticleSink` (implemented by `ParticleController`) so fire runs headless. Each emitter owns a seedable `SimRng`; `FireManager(seed, setAsInstance)` derives emitter seeds, and the static `Instance` is now optional. Emitters and timed entries are pooled by grid size, with `ResetTuning()` restoring defaults. All tuning defaults are named constants, the impact spawn rate is one constant. **Bug fixed:** `Reset()` used to drop the timed list but keep the emitters, so impact fire burned forever after a restart. 8 tests (88 in the suite). Game call sites compile unchanged; not run in-game. |
| Done | F0.10 Demos solution, host and overlay | `Demos/Demos.slnx`: `BTTYDemoHost` (window, effect, world, orbit camera, particles, `SimClock`, telemetry, bitmap-font overlay needing no content font) and `FireDemo`. Own `Demos.mgcb` building only the shared shader. CLI flags `--seed --frames --screenshot --telemetry --hash`; same seed and frames reproduced the same hash across two runs and the screenshot was inspected. Two engine quirks noted in `Demos/README.md` (sun Y sign, chunk-boundary groove). Phase 0 complete. |
| Done | C1.1 rule validation | `ChemistryRules.Validate`: ignite/wet must target a material, extinguish an element (errors), unknown effect and flammable-but-unreachable materials (warnings), burn loops (error). Materials gained an optional `#RRGGBB` color. Sample definitions in `Demos/Defs/` are checked clean by a test. |
| Done | C1.2, C1.3 element layer, spread, burn-out, water (sim only) | `BTTYEngine/Chemistry/ChemistrySim.cs`: sparse cell layer, six-neighbour spread, per-direction bias (fire climbs), wind, burn timers, burn-out conversion to the `burnsInto` material (or removal), water extinguish and wetness that suppresses ignition and dries out. Runs on `SimClock` at divisor 4 (30 Hz). Rule 3 is tested (no fire means no change). 24 tests (112 in the suite). C1.6 water and wind are therefore already in the sim; the demo still has to show them. |
| Done | `BTTYSim` tool (validate, explain, run) | `Tools/BTTYSim`, in the root solution. `validate PATH...` loads definitions plus chemistry checks (exit 1 on errors). `explain fire grass --defs DIR` prints the matching rules and effective per-step chance, and says why a material cannot act (rule 3). `run --defs DIR --seed N --steps N` runs a headless grass-field scenario and prints counters and a state hash (seed 7 gave `20d5452f91800569` twice; seed 8 differs; all 484 interior grass voxels burned and the stone border held). Golden-hash use in CI is still to wire. |
| Done | C1.4 fire visual adapter | `FireVisualAdapter`: burning cells grouped into 2x2x2 buckets, one pooled `FireEmitter` per bucket, at most 24 emitters (strongest buckets win, stable ties) and at most 8 point lights. Visual only; nothing flows back to the sim. `ChemistrySim.BurningChanged` event lets a demo tint burning voxels. 5 tests. |
| Done | C1.5 demo "Burn and Douse" | `Demos/ChemistryDemo`. Spread, burn-out to ash, stone firebreak, fence and straw hut, trees climbing in Y, wind, mouse ignite and douse. Scripted run `--seed 3 --auto --frames 200 --hash` gave `f829bc1ec138e523` on repeated runs; screenshots inspected at frames 160, 200 and 480 (field burns to ash, hose extinguishes 78 cells and wets 213). **Not yet checked by a human at 60 fps with the mouse.** Material `.json` only: no per-scene scripting. Three defects found and fixed on the way: screenshots lacked a depth buffer; `SetVoxel` does not queue mesh rebuilds so burn-out was invisible (added `VoxelWorld.QueueRebuild`); sim tests were reusing one seed per step. |
| Done | Spread tuning, accelerants, rain cloud | `ChemistrySim.SpreadRate` (game-wide multiplier) and data-driven accelerants: a `soak` rule with a `factor` (petrol on grass x5, wood x6, straw x3) multiplies a cell's ignition chance, fading as it evaporates (`SoakSteps`). Default rule chance cut from 0.20 to 0.13. Demo: a voxel cloud follows the mouse and rains water or petrol (keys 1 and 2) onto the first voxel below each drop; `-` and `+` change the spread rate live. Drops use the demo's own vertex buffer, not the 300-particle cap. Wet and soaked cells are not tinted back when they dry or evaporate (no event for that yet). |
| Done | C1.7 entity materials | `ChemistryBody` (position, radius, material, fire, wet) registered with `ChemistrySim.AddBody`. Overlap queries against the voxel world, not BEPU contacts: a burning body ignites the flammable voxels it touches with the same rule chances, and a body catches fire from burning cells it touches (one roll, up to 3 cells), burns for its material's `burnTicks`, then becomes its `burnsInto` material and raises `BodyBurntOut`. `ApplyToBody` handles fire, water (wet or extinguish). Events for visuals. 10 tests (139 in the suite). Demo: three wooden crates and an `M` key meteor; a scripted meteor run lit the tree, grass and later a crate. **Not yet wired into VoxelShooter's `Asteroid`** (D9: the game adopts it after the demos). |
| Done | C1.6 wet and soak tint | `ChemistrySim.CoatingChanged(x, y, z, wet, soaked)` fires only on transitions (not every drying step); burn-out now consumes a cell's fuel so no stale entry survives on the ash voxel. The demo composes colours from the original (wet blue, petrol purple, burning orange) and restores them as cells dry. 2 tests (141 in the suite). The Chemistry demo hash for `--seed 3 --auto --frames 200` is now `f829bc1ec138e523` (crate positions changed earlier and crates now take part). |
| Not started | C1.8 heat lift on BEPU bodies | Deferred: needs gravity enabled in `PhysicsManager` first. Chemistry is otherwise complete. | Next. Not yet measured: the 1 ms for 400 burning cells budget; allocation per frame. |

## 13. Phase 2 Fluids progress

| Status | Item | Notes |
|---|---|---|
| Done | Cellular water core (Tier A) | `BTTYEngine/Fluids/FluidSim.cs`: a level per cell (`MaxLevel` 1024), full 3D with Y up, `ISimSystem` at 60 Hz. Water falls first (lowest cells first), then levels out sideways in `SpreadIterations` passes decided from a snapshot so processing order cannot bias direction. Only cells whose surroundings changed are processed, so a settled lake costs nothing. Volume is conserved exactly: every move is a transfer; only sources, drains, optional film evaporation and water squeezed out by a placed voxel (counted in `LostVolume`) change it. Reacts to `VoxelChanged` (a removed wall releases water, a placed voxel displaces it). 15 tests. |
| Done | Water geometry | `FluidMesh`: top faces and exposed side faces at partial heights, batched under 16-bit indices, rebuilt only when `FluidSim.Version` changes. 10 tests. |
| Done | `FluidsDemo` and `BTTYSim water` | Spring, carved channel, lake, outlet, pour and dig. `BTTYSim water --steps N --rate N --map 1` benchmarks headless and prints a top-down depth map; a typical run was about 0.4 to 1.6 ms per step in a Debug build with under 250 bytes allocated per step (not a Release or device figure). |
| Found and fixed | Bugs the tests and the map caught | Sideways order bias (a system on divisor 2 sees only even ticks, so the rotation never reached half the directions; now counts its own steps); integer rounding left whole-number slopes (levels are now 1024 high and thin films can dry up optionally); a settled stack above a not-yet-full cell spread sideways too early (cells now spread only when supported). |
| Known limits | Not done | Water does not rise through U-bends (no pressure). Thin sheets on shallow slopes spread slowly and, with `FilmEvaporation`, can dry before travelling far, so streams need a channel or a strong source. Buoyancy and bodies pushing water (L2.6), the chemistry bridge (L2.7: water next to fire extinguishes it) and fluid profiles in JSON (L2.1) are next. PBF particles (Tier B) are still only a stretch goal. |
| Done | L2.1 fluid profiles and material properties | JSON `fluids` (id, element, density, spreadIterations 1 to 8, filmEvaporation, linearDrag, angularDrag) loaded and validated (codes DEF030 to DEF036); `FluidSim.ApplyProfile`. Materials gained `absorbency` (default 1), `porosity` (default 0) and `density` (default 1000, kg/m3), validated (DEF015 to DEF017). **Absorbency is live in Chemistry:** it scales how wet or soaked a cell or body gets and so how long it stays that way; 0 means not wetted at all (stone). Porosity is loaded but unused until seepage exists. Sample `Demos/Defs/fluids.json` added; Chemistry demo hash is now `f829bc1ec138e523`. 16 tests (183 in the suite). |
| Done | L2.6 buoyancy and drag (physics-engine independent) | `FluidCoupler.Evaluate` returns buoyancy, drag and torque for a body from sample points, volume and mass; the caller applies them. Archimedes: force = fluid density x g x volume x submerged fraction, so a body floats when its material `density` is below the fluid's and rests with about that fraction under (tested: 600 kg/m3 settles near 60 percent, 2500 sinks, 1000 hangs). Samples sunk into terrain count as submerged when water is overhead. 11 tests (194 in the suite). **Not done:** the BEPU adapter (`PhysicsManager` still starts with zero gravity and has no voxel terrain colliders) and bodies pushing water. The demo uses a small toy integrator (gravity plus sphere against voxels) to drive it: `B` drops a crate, stone block or straw bale. |
| Done | Water currents | `FluidSim.CurrentAt(x, y, z)`: horizontal water velocity estimated from how water spread through each cell (share moved x cell size / step time, smoothed; `CurrentScale` and `CurrentPersistence` tune it). Falling water adds no current (a cell per step is an artefact). `FluidCoupler` now applies drag relative to the water, so a body in a stream is carried along. Found when you dug a channel and the crate and bale did not move: buoyancy alone only works vertically. 3 tests; a scripted ball dropped in the river drifted about 1.2 units downstream in 3 seconds. |
| Done | Demo polish | Lake level 6 (bowl about 3 units deep), a beach ball replaces the straw bale (sphere samples, 0.6 radius, rolls as it moves), `FluidCoupler.SphereSamples`. 198 tests. |
| Done | Voxel beach ball and ground friction | The ball is now built from 0.15 unit cubes (a two voxel thick shell, radius four voxels), axis aligned so it reads as voxel art; its six stripes are painted from the ball's orientation so they roll. Crate and stone are cubes. None of the bodies are stored in the voxel world: they are separate entities, like `ChemistryBody`. Bodies now lose speed on dry ground (rolling and sliding friction) instead of coasting. `--zoom N` flag for close-up screenshots. |

## 13b. Phase 3 Osmosis progress

| Status | Item | Notes |
|---|---|---|
| Done | Spec gaps closed | `Osmosis.md` decision log v0.2: pure resolver versus stateful tracker, quantised distance, mode precedence (override, exclusive, additive), grouping, fixed-step linger, ordinal ordering, reserved slots, no persisted grants, dotted ids with registries. |
| Done | O3.1 to O3.4 | `BTTYEngine/Osmosis/`: `PackageModels`, `KnowledgePackage`, `OsmosisDb` (validator), `ActivationTracker`, `CapabilityResolver` (with trace), `OsmosisRuntime`. 64 Osmosis tests (262 in the suite at that point), including a permutation test over 60 random scenes x 100 shuffles and exact-frame linger and hysteresis tests. |
| Done | O3.5 | Reference packages in `Demos/Defs/osmosis/packages.json`; `BTTYSim osmosis lint` and `trace`; `Demos/OsmosisDemo`. |
| Done (engine and VoxelShooter) | O3.6 input bridge | `InputManager.Capabilities` (an `ICapabilityContext`), `Require(action, anyOf...)` and `IsAvailable`: a gated action reads inactive in `IsHeld`, `IsPressed` and `GetValue` while none of its capabilities is granted (a press made while missing does not fire on arrival, `IsHeld` does). `OsmosisCapabilityContext` answers from the runtime. `RequireFromHints(db)` gates every action whose enum name matches a capability's `inputHints` entry (Fire, Reload in the shipped packages). `CapabilityCooldowns.TryUse(id, now)` uses the package's own `cooldownSeconds`, and keeps the last-use time across losing and regaining a weapon. 6 tests. Adopted in VoxelShooter: see the section below. |

## 14. The bridging demo: WildfireDemo (done, see below)

**WildfireDemo, a separate project** (`Demos/WildfireDemo`, added to `Demos.slnx`), built **after Osmosis**, so the demos show how the engine and its systems evolved over time: `FireDemo`, then `ChemistryDemo`, then `FluidsDemo`, then this one joining them. Each demo stays as it was; none is folded into another.

Scope, agreed in outline and to be confirmed when we get there:
- **Engine bridge (with tests first):** a neutral fluid query interface that `FluidSim` implements and `ChemistrySim` consumes. A burning cell next to water above a threshold goes out and is left wet; fire next to water evaporates a little of it and raises a steam event; grass beside water resists ignition. No effect when no fluid is attached.
- **Scene:** the river-and-lake terrain with grass, trees, a fence, a straw hut and crates; the spring and channel from the Fluids demo; the rain cloud, petrol, meteor, wind and dig tools; fire visuals and tints from the Chemistry demo.
- **Success:** a grass fire burns up to the river and stops, rain or a dug channel can put it out, steam shows where fire meets water, and the scene resets with Space.
- The owner asked for the coupling to wait until it makes sense in the plan; this is that point (after Osmosis). Shared pieces (rain cloud, voxel tint layer) go into `BTTYDemoHost` as reusable classes rather than copying code.

**Done (2026-11-25).** Engine: `IFluidSource` (in `Sim/`, implemented by `FluidSim`); `ChemistrySim.Fluid`, `WaterElement`, `WaterContactLevel`, `EvaporationPerStep` and a `Steam` event. A burning cell next to enough water goes out instead of spreading, is left wet, and boils a little water away; a cell beside water is much harder to ignite; a voxel that is dug away takes its fire with it. With no fluid attached nothing changes, and a test proves the random stream is untouched when no water is near. 9 bridge tests (271 in the suite). Host: reusable `RainCloud` and `VoxelTint`. Demo: `Demos/WildfireDemo`, with crates that burn and also float and drift. A scripted run (`--auto`) burned the western grove and field, stopped at the lake, put out 29 fires at the water, raised steam, and gave the identical state hash on two runs (`1c9a62cf2ec8b1e3` for `--auto --frames 1500` on the first 32 x 32 layout). Not yet checked by a human at 60 fps with the mouse.

**Larger level (owner feedback: "very cluttered").** The WildfireDemo level is now 64 x 32 x 64 voxels (twice the area each way) built from `RiverMap(scale 2)`: the same hill, river and lake stretched out, a channel kept as wide as before so it still reads as a stream, open ground rounded to two-voxel terraces (`RiverMap.TerraceStep`) so gentle slopes become a few broad steps instead of a bright contour line at every voxel, a nearly overhead sun, seven trees in a grove, a pair and two singles instead of eighteen, one straw hut, four crates, and a camera pulled back to suit. A scripted run (`--auto --frames 2400`) burnt the west and south, stopped at the lake and river, put out 38 fires at the water and raised steam; the state hash was identical on two runs (`a6a6fbbb4cbcd50f`).

## 15. Phase 4 Animation progress

| Status | Item | Notes |
|---|---|---|
| Done | A4.0 rig spike (go/no-go) | `BTTYEngine/Animation/`: `VoxelPart` (a voxel box with a pivot, meshed by the existing `AnimChunk`; the pivot gap noted in the research is closed by `PivotInMesh`), `Skeleton` and `Pose` (forward kinematics: one world matrix per part), `RigDb` (JSON rigs with validation codes ANM001 to ANM030, never half-built), `RigBatcher` (CPU posing into shared batches under 16-bit indices). Sample rig `Demos/Defs/rigs/humanoid.json`: 13 parts, 13 joints, 1098 quads. 23 tests (294 in the suite): a part turns about its pivot and the joint never moves; bone lengths survive 200 random poses; rotating a parent carries the limb; batched vertices equal matrix x vertex. |
| Done | `Demos/AnimationDemo` and measurements | A walking, waving humanoid with joint markers. **Measured on this Mac (Apple GPU, desktop), uncapped, 1 / 25 / 100 puppets, Release:** per-part draws 0.58 / 1.55 / 4.63 ms per frame (1729 / 646 / 216 fps; 13 / 325 / 1300 draw calls; 110,000 quads at 100); CPU-batched 0.65 / 2.17 / 7.03 ms (1539 / 461 / 142 fps; 1 / 7 / 28 calls). Debug build: 100 puppets 5.6 ms per-part, 16.5 ms batched. Per-part and batched renders look the same, so lighting on rotated parts is consistent either way. |
| Decision | **GO for desktop** | The three measurable criteria pass: limbs turn about visible joints without drifting; lighting on rotated faces is correct in both draw paths; 100 puppets are far above 60 fps. The fourth criterion, whether the seams at joints look acceptable, is the owner's call (close-up screenshots show clean joints at rest, walking and waving). **Not measured:** mobile (D4: desktop first). At 1300 draw calls for 100 puppets, per-part drawing would be the first thing to revisit on a phone; batching costs about 4 ms of CPU per 100 puppets here. |
| Done | A4.1 clips and pose blending | `AnimationClip` (keyframes per joint as euler degrees, slerp between keys, looping wraps from the last key to the first, one-shots clamp, root movement track, additive flag; sampling allocates nothing), `ClipDb` (JSON bound to a skeleton, codes ANM099 to ANM111: unknown joint, key times, loop seam warning), `PoseOps.Blend`. Clips `Demos/Defs/clips/humanoid.clips.json`: walk, idle, wave (override) and hunch (additive). 21 tests. |
| Done | A4.2 layers, masks and additive modifiers | `BoneMask` (subtree, inverse, feathered joints), `PoseOps.Override` and `AddAdditive`, `AnimLayer` (weight eases over a blend time, so switching never pops) and `Animator` (layers bottom to top, locomotion phase shared with modifiers), procedural `LimpModifier` (locked to the walk phase: the injured leg swings less, the hip dips and tips), `ShiverModifier`, `BreathingModifier`. 11 tests (326 in the suite): a masked wave leaves the walking legs exactly as they were, a limp takes back about a third or more of the injured leg's swing and leaves the other alone, stacked layers give identical results on repeat, steady-state evaluation allocates nothing, bone lengths survive every combination. Demo: each puppet has its own stack of seven layers; with 100 puppets and the default layers the Release frame is still about 4.8 ms per-part (207 fps). |
| Not started | A4.3 baked model format v1 done (see below), A4.4 IK and grips done (see below), A4.5 inertialization and retargeting done (see below), A4.6 Osmosis bridge done (see below), A4.7 ragdoll | Joint limits (so a pose cannot fold a limb through the body) belong with A4.4. |

**Spike follow-up (owner feedback on the wave).** The hand waved through the head because the wave pose swung the arm the wrong way (inward across the head), not because collisions are missing. Fixed: the arm now rises out and up. Related: bodies have no self-collision and no joint limits, so any pose can put a limb through the body; the usual answer is per-joint angle limits in the rig JSON (A4.2 or A4.4), not collision. Bending a forearm or shin also opened a wedge-shaped gap at the elbow or knee, so those parts are now one cell longer with the extra cell tucked inside the part above; the overlap shows a small patch of z-fighting at the joint, which a later pass could avoid.

**Spike follow-up 2 (owner feedback: the elbow flickered while moving).** The one-cell overlap I added to close the elbow and knee gaps made the overlapping cell share coplanar faces with the part above, which z-fights as the arm moves. Fixed with a rig field `inset` (0 to 0.2, validated as ANM017): the forearms and shins are shrunk 4 percent sideways about their pivot axis, so the overlapping cell sits just inside the parent. 2 tests (296 in the suite). Also added `Run <name> Demo (Release, for recording)` tasks for every demo.

**Modifier presets (owner request).** A modifier is now data: `TremorModifier` runs a `TremorProfile` loaded from `humanoid.modifiers.json` by `ModifierDb` (codes ANM199 to ANM210): main `hertz`, `amplitude` in radians, `irregularity` (0 regular, 1 wandering), per-joint `weight` and pitch/yaw/roll mix, a constant `bias` posture, and whole-body `rootBob` and `rootSway`. Shipped presets: shiver (the owner's 5 Hz, 0.02 values), drunk, zombie, palsy. The knobs can also be changed live, and `ShiverModifier`, `BreathingModifier` and `LimpModifier` are now unsealed so code can derive from them. 16 tests (342 in the suite). Demo: **K** cycles the condition. Limp (locked to the walk phase) and breathing (one-sided) are still code, not presets.

**Joint limits (A4.2 follow-on).** Rig joints take `limits` (degrees, `x`, `y`, `z`, each `[min, max]`; codes ANM031 and ANM032). Limits are measured as X, then Y, then Z turns (rotation = Rx x Ry x Rz): X and Z get their whole range, which is what swinging limbs need (a knee bends 150 degrees about X, an arm lifts 170 about Z), and Y, the middle axis, is held to -90 to 90 and suits twist. `Skeleton.ApplyLimits` holds a pose inside them (a pose already inside comes back untouched; clamping is idempotent), and `Animator` enforces them on the final pose by default (`EnforceLimits`). The humanoid now has knees that only bend one way, elbows that only fold forward, and ranges for hips, shoulders, spine, neck and ankles. A test checks every shipped clip and every preset over a walk stays inside them. Found while doing it: the walk swings the hip 37 degrees back, so the hip limit is 45, not the 30 I first guessed; and the wave could not roll the elbow sideways any more, so it now wags at the shoulder with the forearm bent forward. 6 tests (348 in the suite).

**Two-bone IK and grips (A4.2 follow-on).** `TwoBoneIk` (analytic: root, middle, end joints; world target, pole point for the bend direction, blend weight; out-of-reach straightens the limb; bone lengths hold) writes the two joints' local rotations into a pose and allocates nothing. The humanoid gained `handL` and `handR` wrist pivots (15 joints). `RigBatcher.AddPart` batches an extra part such as a held item. Demo: **F** plants the feet (a foot that would sink is solved onto the floor, or onto the step block when the walk swings it over), **G** puts a sword in the right hand via the wrist joint. 5 tests (353 in the suite). Not done: IK does not yet re-apply joint limits to its own result, the hips do not drop when a foot needs to reach lower, and FABRIK for longer chains is left until a rig needs one.

## Authoring roadmap (owner discussion, 2026-11-25)

**Decision on formats.** `.vox` (MagicaVoxel) is a static model format: no skeleton, limits, weights or clips, and MagicaVoxel drops unknown chunks when it saves, so extending it would silently lose rig data. Its development also looks slow (last release I know of was 0.99.7; unverified, check before relying on it). So: keep `.vox` as an authoring input for part shapes and colours only, keep the human-editable source in JSON (`rigs/*.json`, clips, modifiers), and add a baked engine-native binary for shipping.

**Roadmap, in order**
1. **A4.3 revised: baked model format v1 plus `Tools/VoxSplit`.** Load parts from `.vox` models by name, using the model pivot as the joint pivot where it fits. Hierarchy, offsets and limits stay in the rig JSON. A build step bakes parts, joints, limits, grips and optional pre-meshed parts into one binary with coded diagnostics. Version 1 covers only what `RigDb` loads today; add fields when retargeting (A4.5) and ragdoll (A4.7) need them. Reading the `.vox` scene graph to suggest parents and offsets is optional.
2. **Model viewer.** Generalise AnimationDemo to load any model file and play its clips and presets, desktop first. It guarantees the preview matches the game.
3. **WebGL spike (gated).** Waiting on the MonoGame WebGL pull request, expected to ship publicly in 3.8.7 (owner's understanding: December 2026; not verified here; the owner knows the author and sits on the MonoGame Foundation board). Build the viewer for the browser and check: the custom `VoxelEffect` shader, `DrawUserIndexedPrimitives` and dynamic vertex data, file loading, 100-puppet performance (7 ms CPU batched on desktop) and download size. If it fails, the fallback is a separate TypeScript tool sharing the file format spec and test files.
4. **Browser editor.** BTTYEngine running in the browser: rig, joint limits, condition presets and clips first, with `.vox` import for parts; voxel painting last or never (MagicaVoxel and others cover it). Needs a UI layer (text fields, file dialogs, undo), which is the largest hidden cost.
5. **Distribution on itch**, plus native viewers for each platform built from the same viewer project.

**Side effect to check when 3.8.7 lands:** moving to a normal NuGet release should remove the local `4986-develop` pins (`dotnet-tools.json` and the csproj edits), since CI cannot use the dev build.

**References:** WebGL pull request https://github.com/MonoGame/MonoGame/pull/9559 and the running 3D example https://monogame.itch.io/3d-platform-starter (neither read in this session).

**A4.4 finished.** `TwoBoneIk.Solve` now holds both solved joints inside their limits by default (`respectLimits`), so a pole behind the body can no longer bend a knee backwards; the foot may then fall slightly short, which is the intended trade. `TwoBoneIk.DropNeeded` gives how far the body must lower for the foot to reach a target (zero within reach; legs are kept a hair short of fully straight), and the demo's foot planting applies the deepest drop to the root translation before solving both legs. `FabrikChain` (three or more parented joints, for spine, tail or tentacle) keeps bone lengths, pins the base, straightens towards an out-of-reach target, turns each bone from its old direction to its new one so twist is kept, and holds joints in their limits (`RespectLimits`). Found while testing: FABRIK on a chain whose target is much closer than its length folds the chain back on itself (valid, but a near-180 degree turn that overshot by 0.6 units in a quick test), so it is for targets the chain can mostly stretch towards, not for tucking a spine in. 5 tests (358 in the suite). Not wired into the demo: FABRIK has no visible use on the humanoid yet.

## A4.8 Damage and dismemberment (added at owner request, after A4.7)

**Today:** nothing supports breakage. Joint limits are hard clamps (a limb pushed past its range stops), nothing tracks force, strain or damage, and a part cannot detach. What helps already: bone masks, data-driven poses, and layers whose weights ease in and out.

**Scope**
- **Per-instance joint state:** `Intact`, `Broken` (floppy: widened limits, a relaxed or drag contribution instead of the clip) and `Severed` (the part and everything below it is hidden by the batcher). Kept on the animator or instance, never in the shared rig data. States and their effects are defined in JSON.
- **Triggers:** an explicit gameplay call (damage, an explosion) and an optional strain model with a threshold per joint measured against its limit and an applied force.
- **Severing spawns a loose part:** a voxel chunk with its own physics body. Needs the BEPU adapter, which is not built yet (see the Fluids follow-ups), so a first version can drop the part as a simple falling visual.
- **Locomotion replacement for a lost or broken leg:** the walk clip assumes two working legs. A missing leg needs a replacement layer (drag, hop or crawl), supplied as clips or presets so a one-legged zombie is data, not code. This is more than a mask: the replacement has its own phase.
- **IK:** skip severed limbs, and let a Broken leg relax its limits instead of planting. Hand grips on a severed arm drop the held item.
- **Blending stays valid:** the blend system does not care which joints are active. Inertialization (A4.5) is the right tool to smooth the moment a limb breaks mid-stride, so build A4.5 first.
- **Osmosis link:** a limb-damage condition can be a character flag, so a damaged zombie gains or loses capabilities through the existing package system (pairs with A4.6).

**Order:** after A4.5 (smooth transitions) and ideally after A4.7 (ragdoll shares the physics-body work). Estimate L.

**A4.5 inertialization and retargeting.** `Inertializer` hides a hard cut: `Animator.Cut()` marks it, the next evaluate measures the jump per joint (a rotation vector) and for the root translation from the last output, and a critically damped spring (`HalfLife`, default 0.12 s) decays it, with the outgoing velocity continued and clamped so the offset never swings through zero. The new animation plays at full strength from its first frame, with no second animation running and no cross-fade. Set `Animator.Smoother` to turn it on; with no cut it changes nothing (tested to 1e-5). Known approximation: the incoming animation's own velocity is not subtracted, so very fast incoming motion is slightly over-corrected. `Retargeter` plays a pose from one skeleton on another with the same kind of body: joints matched by name or a name map, rotations carried over unchanged, whole-body movement scaled by the ratio of root heights, unmatched target joints listed in `Unmapped`, and `StrideSpeedScale` for matching foot speed (a shorter-legged character needs a faster cycle). It assumes both rigs share a rest stance (all rest rotations here are identity). Demo: **I** toggles hard cuts with inertialization against the cross-fade; there is no retargeting demo yet because no second rig exists (a child or tall variant is a small follow-up). 8 tests (366 in the suite). Not done: velocity-aware inertialization of the incoming clip, a bind-pose correction for rigs with different rest rotations, and retargeting IK targets.

**Child rig and the retargeting demo (A4.5 follow-up).** `Demos/Defs/rigs/child.json`: the same 15 joint names as the humanoid (so clips, modifiers and `Retargeter` carry over) with shorter limbs and a bigger head; hips 9 cells above the floor against 13 (root scale 0.69). The demo hides it until **C**; the adult's animation is run by a second adult-rig animator and retargeted onto the child, and **V** plays that source at `StrideSpeedScale` (about 1.45 times) so the child's steps keep pace. Modifiers need no rescaling: they work in angles, which do not depend on size; only whole-body distances (bob, sway, the limp's hip dip) do, and `Retargeter` already scales the root translation. 3 tests (369 in the suite). Frequencies were left as they are (a style choice).

**Wave fix (owner report: the wave pointed at the camera).** Cause: when joint limits forbade a sideways elbow roll I made the wave bend the elbow forward, so the forearm pointed at the camera instead of up. Fix: raise the arm out (roll about Z, which is applied first in clip euler order), then turn it 80 degrees about the sideways axis (pitch about X, which is now a twist along the arm) so the elbow's forward bend folds the forearm upward, and wag the arm at the shoulder (92 degrees plus or minus 13, twice per second). Found on the way: clip euler angles are applied roll, pitch, yaw (`CreateFromYawPitchRoll`), while joint limits are checked as X, Y, Z turns, so one pose has different numbers in the two conventions. A twisted raised arm reads as about 45 to 70 degrees of "x" in the limit convention, which is why the wave stays within 106 degrees of roll to stay inside the shoulder's x limit of 60. A clean fix, if it keeps biting, is one convention for both (or swing-twist limits for shoulders).

**Wave fix, second round (owner: the arm moved back and forth, not side to side).** The shoulder wag was applied before the 80 degree twist, so the twist turned it into a forward and back swing. The wag now lives in the elbow: after the twist the elbow's bend axis points along the body's front-to-back axis, so bending it between about 47 and 103 degrees swings the forearm side to side, which is what a hand wave is. The shoulder is held still at the twisted, raised pose. Lesson for the clip format: motion applied before a twist (clip euler order is roll, pitch, yaw) is carried round by it; put the oscillation on a joint below the twist.

**Wave with zombie or palsy (owner report: the raised hand half disappears).** Confirmed with a probe: the zombie and palsy presets add a held arm posture (bias) to the right shoulder, and laid over the wave's twisted raised arm that put the shoulder far outside its limits (about 173, 20, -93 degrees against a limit of 60 on x), after which the limit clamp threw the arm back into the torso. Fix in the demo: the wave layer now sits above the additive layers, so its override replaces the arm outright and the rest of the body keeps the condition; 4 tests check the waving arm stays inside its limits for shiver, drunk, zombie and palsy (373 in the suite). Underlying weakness, still open: clamping per euler axis can turn a slightly out-of-range pose into a very different orientation (a flip), so any additive that pushes a twisted joint out of its box can look like a limb vanishing into the body. A robust fix is swing-twist limits for shoulders and hips, or clamping by moving back along the shortest rotation to the nearest allowed pose. Worth doing before A4.8 (damage), which will push joints past their limits on purpose.

**Limit clamp fixed (nearest allowed pose).** `JointLimits.Clamp` used to clamp the three limit angles one at a time, which for a twisted joint (a raised, twisted shoulder) can turn a slightly out-of-range pose into an unrelated one, such as an arm folding into the torso. It now returns the nearest allowed rotation, meaning the smallest turn away from the input: the per-angle clamp is only the starting guess, followed by a small coordinate-descent search (halving steps, at most 12 rounds) over the three angles inside their ranges, with the centre of the range as a second starting point. Only joints that are actually out of range pay for it; it allocates nothing and is deterministic. The middle angle is held to plus or minus 88.8 degrees, because at exactly 90 the three angles stop being unique and a result sitting on that edge would read back as out of range. `Euler.XyzToQuaternion` now composes three axis turns instead of building matrices. 4 tests (375 in the suite): the result is always inside the limits and never further from the input than the old clamp (and clearly nearer in more than 5 percent of random cases), a pose a few degrees past the edge stops near it, the wave under a zombie arm posture stays pointing the way the unlimited pose does, and clamping is repeatable and idempotent. This removes the main blocker for A4.8 (damage pushes joints past their limits on purpose).

## A4.6 Osmosis animation bridge (done)

**Design.** Packages already carried intent metadata per capability (`animationTags`, `ikHints`, Osmosis.md section 10); nothing consumed it. Osmosis still says only what the character can do; a per-rig bindings file says what that looks like, and a small bridge does the switching, so no animation code names a weapon.
- `humanoid.bindings.json` (`BindingDb`, codes ANM300 to ANM316, never half-built): `tags` bind an animation tag to a clip layer (override or additive, with a mask of joint subtrees, weight, blend time; an override with no mask warns because it would replace the legs too) and `ikSlots` bind an IK hint key (`rightHand`, `leftHand`) to a three-joint chain. Tags and hints with no binding are not errors: a rig may lack art for some (`recoil_light` here), and the bridge lists them.
- `OsmosisAnimationBridge` reads the `ResolvedSet` each update and never writes to Osmosis. It adds one disabled layer per binding ("osm:aim_pistol") to the animator; a layer is on while any grant, lingering ones included, carries its tag, so a dropped weapon is lowered after the package's linger time with the layer's normal eased blend. Each IK hint becomes a goal (slot, socket, weight) that eases in and out; the first grant to ask for a slot owns it. `SolveIk` reaches each limb for the socket's world position (the game supplies positions), and keeps the last target while easing out after a drop.
- `TwoBoneIk` learned to twist the upper bone so the elbow or knee's one bend axis lines up with the bend plane; before, the shortest-arc aim left the elbow needing a sideways roll its limits forbid, so grips were missed by a hand's width. It tries the plain aim and both twists and keeps the best result inside the limits (the plain one whenever it already reaches).
- New clips `aim_pistol` and `aim_rifle` (arm poses, masked to both shoulders).

**Demo `Demos/ArmedDemo`** (own project, per the one-demo-per-milestone rule): walk with W, A, D, pick up with F, drop with G, swap adult and child with C. The weapon rides in front of the chest, scaled to the wearer's arm length, with its sockets in cells from its origin; both hands reach them. Grants, tags in use, unbound tags and hand weights are on the overlay. Tasks and launch entries added.

**Tests:** 21 in `OsmosisBridgeTests` (396 in the suite): bindings load and every ANM3xx error code, a held pistol raises the aim layer and both goals, linger then lowering after about 0.5 s, a rifle's different tags and sockets, the hand reaching a socket within a tenth of a unit while staying inside limits, no change without a grant, determinism, a null resolved set.

**Not done:** no demo of stairs or chair intent (no clips for `stairs_up` or sit yet, they appear as unbound tags); sockets live in game code, not in the package or a model file (a baked model format from A4.3 is the natural home); firing recoil; the child does not get its own weapon proportions beyond scaling.

## A4.3 Baked model format v1 and `.vox` import (done)

Following the authoring roadmap: `.vox` supplies part shapes, JSON stays the human-edited source for joints, limits and everything else, and a baked binary ships.

**`.vox` in (`VoxFile`, codes ANM500 to ANM510).** Reads the pieces the engine uses (model sizes, voxels, the RGBA palette, scene-graph names that say which model is which part) and skips the rest; bad files give coded diagnostics and never throw (every truncation and 4000 random corruptions are tested). Axes: MagicaVoxel is Z-up, and models are rotated, not mirrored, into the engine's axes by (x, y, z) to (x, z, size.y - 1 - y), so MagicaVoxel's -Y becomes forward (+Z). **This assumes characters face MagicaVoxel's front; I have not tried a real model, so check the first one an artist makes, and if it arrives backwards this is the one line to change.** Colour index i uses palette entry i - 1. A writer exists too (names round trip), and `VoxelPart.FromVoxels` builds a part from any coloured voxels.

**Rig JSON.** A part may say `"vox": { "file": "humanoid.vox", "model": "head" }` (path relative to the rig file) instead of size, color and marks (ANM033 to ANM036: cannot open or read the file, no such model (the message lists the models it has), both forms given, model over 32 per side). Pivot, inset and joints stay in JSON. A test exports every humanoid part to a `.vox`, points a copy of the rig at it, and checks the same voxels, quad counts, pivots, part matrices and limits.

**Baked format (`ModelBinary`, "BTVM" version 1, ANM400 to ANM416).** Header, rig id, parts (name, size, pivot, inset, palette, run-length voxels), joints (name, parent, offset, part, optional limits), then an FNV-1a checksum. The humanoid bakes to 2401 bytes (13 parts, 15 joints, 12 with limits); load was about 2 ms in a Debug build. Writing is deterministic (bake, load, bake again gives the same bytes). Reading validates sizes, pivots, insets, palette indices, run totals, parent order, part use and limits, and rejects trailing bytes; a test flips bytes in the child model 6000 times with the checksum kept valid so the parser itself is tested, and anything it accepts is evaluated and limited without trouble. Not in v1, on purpose: clips, modifiers and bindings (still JSON), pre-meshed parts (meshing at load is cheap), sockets, parts over 32 per side. New fields go behind a new version number.

**Tools (`BTTYSim rig ...`).** `rig validate FILE` (rig JSON with its `.vox` models, or a `.bvm`), `rig info FILE [RIGID]` (parts, quads, limits, baked size), `rig bake FILE.json RIGID OUT.bvm` (checks that the file loads back before reporting success), `rig export-vox FILE.json RIGID OUT.vox` (writes the parts as named models, so an artist can open and edit them in MagicaVoxel). `Tools/VoxSplit` is a separate, untracked tool for scene splitting and is not used here.

**Demo.** AnimationDemo `--baked` bakes the humanoid and plays the reloaded copy (overlay: bytes, bake and load times); `--model FILE.bvm` plays a baked file in place of the JSON humanoid (its joint names must match the clips).

**Tests:** 7 in `VoxFileTests`, 3 in `VoxPartRigTests`, 7 in `ModelBinaryTests` (413 in the suite).

**Not done / next:** clips and modifiers in the baked file; sockets (the Armed demo's weapon grips still live in demo code, the natural next field); a viewer that loads any model (roadmap step 2); parts over 32 voxels per side.

## Sprite pipeline axes and colours (investigated 2026-11-25)

**Trigger.** The owner's knight (sword in the right hand in Trice) came out left-handed through `VoxToBvx` and a demo. `BTTYSim vox render` draws a model through both mappings: the importer (rotation) shows the front with the sword on the knight's right; the older (x, z, y) swap shows the back, mirrored front to back, so the sword is in the left hand.

**Cause and why the game is fine.** `VoxToBvx` writes a sprite as (x, y, z) = vox (x, z, y), which is a reflection. The game stamps sprites with `VoxelWorld.CopySprite`, which swaps Y and Z again (world (x, z, y)). The two swaps cancel: a MagicaVoxel voxel lands at the same (x, y, z) relative to the stamp point, with world Z as height, so game sprites keep their handedness. A test (`BvxAxesTests`) pins this down. The mirror appears only when a sprite is drawn directly as an `AnimChunk` in a Y-up scene (the owner's demo, a rig part), because then only the first swap has happened. The old `(Z_SIZE - 1) - zz` flip that `CopySprite` used to have (removed in the March coordinate fix) was the same kind of compensation, which fits the lesson that these inversions have to be fixed together.

**Change.** `BvxLoader.LoadSprite(fn, ref sprite, engineAxes: false)`: with `engineAxes: true` the depth axis is reversed on load, giving exactly the voxels `VoxFile` and the baked model format produce (tested). The default is unchanged, so the game and every existing caller behave as before. `VoxToBvx`, `VxsToVox` and `CopySprite` were deliberately not changed: changing any one would break the others. New content for rigs and Y-up scenes should come through `VoxFile` or `.bvm`; game tile and prop sprites can keep using `.bvx`.

**Colours.** The converter is exact: for the knight, all six colours and their counts are identical in the `.vox` and in the sprite loaded from the `.bvx` (the palette rotation by one is handled correctly). `AnimChunk` meshes copy the voxel colour straight to every face. What changes colour on screen is lighting: the voxel effect applies ambient plus a Lambert sun plus point lights (so a face can come out darker, or washed out where the sum passes 1), and `CopySprite` gives world voxels a side colour of half the top colour, so sprite sides are dark in the game. Both are lighting-model choices, not conversion errors. If a model needs to look exactly like it does in Trice, draw it with `VoxelEffect.SetFullbright()`. Not measured against the owner's screen: which of the two they meant.

## O3.6 adoption in VoxelShooter (weapons as packages)

**What changed.** The hero's hardcoded weapons (Hero.cs chose a pattern and a cooldown from a `powerupLevel` number) are now Osmosis packages in `VoxelShooter/Core/Content/weapons.json` (copied by the content file, so it ships on every platform). One package per level: single laser (level 0, 0.30 s), twin laser (1, 0.20 s), orbiting shield (2), spread shot (3, 0.15 s), spread with wing lasers (4, 0.15 s), rocket launcher (5, 2.0 s). The fire packages share the conflict group `weapon.primary`, so the highest-priority one is the only fire grant at any time; the orb and rocket are additive. `HeroWeapons` (new) owns the runtime, a sim clock and the package cooldowns; `Hero.Powerup()` calls `Equip(level)`; `Hero.Fire()` shoots whichever pattern Osmosis granted if its cooldown has passed, and the rocket on its own cooldown; the orb is active while `defense.orb` is granted. What each pattern spawns is still game code (`Hero.SpawnPattern`, the previous code moved unchanged); how often and what unlocks when is data. `Hero.BindInput` makes the Fire action need a `weapon.fire.*` capability through the packages' `"fire"` hint, so there is no separate "may I fire" test in the input code. The one edit to `VoxelShooter.cs` is one line, `gameHero.BindInput(inputManager)`.

**Behaviour.** Cooldown values equal the old hardcoded ones (300, 200, 150 ms, rocket 2000 ms), tested against the data. Differences to expect: after equipping (game start, restart, level-up) Osmosis resolves at 30 Hz, so the new pattern or the orb appears up to about 33 ms later and Fire is unavailable for that first moment. Checked: the game builds, the file is copied next to the executable, and the game ran for 9 seconds with no errors. **Not checked: playing it and firing**, so the visible behaviour at each power-up level should be confirmed by playing. 4 data tests (`ShooterWeaponsTests`; 425 in the suite).

**Left alone on purpose.** The owner's uncommitted edits in `VoxelShooter.cs` and `Asteroid.cs` were not touched or committed (only the one line above was staged). Possible next steps: pickup fields that grant temporary capabilities (rapid fire, shield), the second option discussed.


## VoxelShooter needs a design pass (owner note, 2026-11-25)

**The note.** VoxelShooter needs a **game designer agent, and possibly more agents**, to turn it into a proper shmup. In the owner's words it is "way too bland and generic" right now: it needs more juice, and more of everything (enemies, weapons, level moments, feedback). Nothing is decided beyond that: no roles are set up yet, and the list below is a starting proposal to react to, not a plan.

**Roles that could help (proposal).**
- **Game designer:** the core loop and what makes this shmup its own thing (a hook beyond "fly right and shoot"), pacing and difficulty curve, enemy and boss behaviours, weapon and powerup roles, scoring and risk/reward.
- **Level designer:** wave composition and set pieces using the Tiled levels and the new camera-mode work (side-scrolling, isometric and first-person sections are already in the owner's uncommitted level files and handoff documents).
- **Juice and VFX:** hit stop, screen shake (a trigger exists), muzzle flashes, impact and death bursts, trails, enemy telegraphs, powerup pickup flourishes, damage flashes on enemies, and audio feedback (sound effects are currently commented out in `Hero.cs`).
- **Balance and playtest:** tuning cooldowns, damage and spawn rates from data, and a headless way to run waves and report survivability.

**What the engine can already feed it.**
- Weapons and power-up levels are data (`VoxelShooter/Core/Content/weapons.json`, Osmosis): new weapons, fire rates and unlocks are JSON edits, and pickup fields that grant temporary capabilities (rapid fire, shields) are a natural next step.
- Fire and impact effects (`FireManager`, now on asteroid hits), plus chemistry (burning and spreading fire), fluids (water) and the voxel animation system (rigged, animated enemies and bosses with limits, IK and condition presets).
- Camera work (first-person yaw offset, camera modes) and a Tiled level pipeline with camera-conditional walls.

**Why now.** The new systems are at the point where the game can use them; a design pass is what decides which of them become gameplay. Suggested first step: the designer agent reads the game and the two handoff documents, plays or reads through a level, and proposes the hook and a short list of juice and content items before any implementation.

**Pickups: notes for the designer.** Not every pickup should go through Osmosis; pick the model per kind.
- **Instant or consumable (health, ammo refills, XP, score):** plain game state. The existing `Powerup` entity already works this way. Osmosis describes what the character can do right now, not a stock of things.
- **Ammo or weapon types (plasma, spread, homing):** one Osmosis package per type, equipped like the level packages in `HeroWeapons`, with cooldown and pattern from JSON. The ammo count lives in game code; the game sets a character flag such as `hasPlasmaAmmo` while the count is above zero, so the capability is only offered then. Works today with no engine change.
- **Timed buffs and zones (rapid fire, shield):** an Osmosis field that grants a capability while the ship is inside it, or a package the game adds and removes after N seconds (the timer is game code; Osmosis has linger but no duration).
- **Where it lives:** pickup entities, counts, spawning, visuals and HUD are game side. The only engine side item is a small optional `params` dictionary on capabilities (for values like "rate 2.5 times"), needed only by timed buffs. A data-driven pickup definition file (instant, equip or buff, and what it does) would be game-side JSON and is the designer's call.

## Hero World demo (in progress)

A new demo, `Demos/HeroWorldDemo`, merges the Armed and Osmosis demos into one scene to show a hero interacting with the world. Isometric-style orbit camera like WildfireDemo. Planned scene: stairs, a chair, a pistol, a rifle, a grenade (thrown, carves terrain like the Wildfire dig), a flowing stream with floating crates (the toy integrator, not BEPU, since the BEPU buoyancy adapter is not built), a campfire, wet clothes that dry over time after wading, and a stick that lights as a torch and sets things on fire. A v2 with zombies waits for A4.7 and A4.8.

Phases: 1 scene, stairs, chair; 2 items and hand swap; 3 wetness prototype (the riskiest piece, nothing like it exists) then stream and crates; 4 fire (campfire, torch, water extinguishes, drying); 5 grenade with crater and blast; then polish (child toggle, help panel, reset, and a sit-down transition: walk to the seat and play a sit-down and stand-up animation instead of snapping).

**Phase 1 done.** Camera-relative WASD walk; terrain height read from the voxel column under each foot; the body eases up and down steps (one voxel is the tallest ledge) and each foot is planted by `TwoBoneIk` with `DropNeeded`; a `sit` clip (thighs level, knees bent, hands on thighs) added to `humanoid.clips.json`, with the hips lowered onto the seat and the legs folding to keep the feet on the floor. `--sit` and `--auto` flags for screenshots. Not yet: walking down stairs plants only sinking feet (a foot hanging over a lower step is not reached down), no sit transition animation (the hero snaps to the seat and the clip blends in).

**Phase 2 done.** Pistol, rifle and a torch stick as Osmosis packages (`tool.torch.stick` is new, with capabilities `tool.light` and `tool.ignite` registered; `carry_torch` clip and binding added). Items are sources granted only while held; pick-up, swap (F beside another item) and drop (G); Space fires a held gun with the cooldown from `CapabilityCooldowns` (muzzle flash and a tracer particle, no hit detection yet). The chair is now an Osmosis environment package too: sitting is only offered while `interact.sit` is granted near it, and sitting swaps the `standing` and `seated` flags. Not yet: the torch cannot be lit (phase 4), recoil tags have no art (listed in the overlay as "no art for"), no child toggle (polish).

**Polish note: reach-to-pick-up (owner note, 2026-11-26).** Picking up is a base ability of the character, so reaching for an item should be an animation blend, not a snap: as the hero closes on an item (or on pressing F), blend towards it, then attach it, then blend back. The pose depends on where the item is, because it might be on the ground, on a table or on a shelf:
- **Height decides the motion.** Compare the item's height with the hero's hip and shoulder height. Low (floor): a knee bend or crouch and a forward spine lean. Mid (table or counter): no back bend, just a small lean from the spine and an arm extension. High (shelf): a lean and a raised arm, up on the toes if needed.
- **Built from existing pieces.** The arm reach is a `TwoBoneIk` goal on the grabbing hand with a weight that blends in and out (as the Osmosis bridge already does for grips); the lean is an additive spine layer scaled by distance and height; the crouch uses the hip drop the foot planting already has. Hand choice: the nearer hand.
- **Data-driven.** The pick-up capability would carry the hint (an `ikHints` entry such as `"rightHand": "reach"` plus an animation tag such as `reach_low` or `reach_mid`), and the item package would say where its grab point is, so a new item or a table needs no code.
- **Timing.** The item attaches when the hand arrives (an animation event or a distance threshold), and the pick-up input is blocked while reaching (a cooldown or flag, via the input gating).
Not needed for phase 3 or 4; it fits the polish phase beside the sit-down transition, and the same mechanism would serve sitting, opening doors and pulling levers.

**Phase 3 done (stream, crates and the wetness prototype).** The ground is now four voxels thick with a V-shaped channel carved along the west side (a one-voxel step halfway keeps the water moving); `FluidSim` runs a source at the north end and a drain at the south, with 20 simulated seconds before the player arrives so the stream is already flowing. Three crates are `ChemistryBody` wood bodies floated by `FluidCoupler` through the same toy integrator as the Wildfire demo (no BEPU). **Wetness (game side, a prototype):** one value per rig part from 0 to 1; a part rises quickly while any of three sample points up its height is under the water surface (surface found from the fluid levels in the column) and dries linearly over 30 seconds; each part is drawn with its own `VoxelFx` tint (darker and bluer with wetness) so nothing in the engine changed; wet parts drip blue particles; an average above 0.3 sets an Osmosis flag `wet` (registered in the flag list) so packages can later require or react to it; wading slows the hero by up to 45 percent by depth and the current nudges the hero past knee depth. Findings: water depth is flow-limited (about 0.7 units at the crossing, knee deep; a stronger source floods the banks at the north end, a pool or dam would give hip depth); `SimClock.Advance` clamps the catch-up per call, so a warm-up must be many small advances. **Promotion path:** if a second game wants wetness, move the per-part array and the water-surface sampling into the engine (a `Wetness` component beside `ChemistryBody.Wet`, which already exists for chemistry bodies and is what a burning check should read). **Not yet:** drying faster beside fire (phase 4), a shiver or cold reaction to the `wet` flag, wet items.

**Posture and held items are separate layers (Hero World, owner report 2026-11-26).** Sitting made the hero lose a held weapon's arm pose and the ability to fire, because the item packages said `"conditions": ["standing"]` (and a condition could only require a flag, never forbid one) and the sit clip posed the arms too. Fixes: (1) **negated conditions** in Osmosis, `"!seated"`, with the registry check on the bare name (`CapabilityResolver.ConditionMet`, 2 tests); the pistol, rifle and torch packages no longer name any posture and the chair now says `["grounded", "!seated"]`. (2) **Three kinds of animation layer:** posture (idle, walk, sit: one at a time), a held item's masked arm pose from the Osmosis bridge above it, and additive flavour (breathing, later shiver and recoil). `sit` is now legs only (a masked override, so the idle upper body keeps going), a separate `rest_hands` clip puts the hands on the thighs, and the bridge's item layers sit above both, so a held rifle or torch wins the arms it needs while the other hand still rests. Seated with a rifle the hero aims and fires; with the stick the right hand carries it and the left rests. Convention for new postures (crouch, swim, climb): a legs or full-body clip, an optional hands layer, and no posture names in item packages.

## Stairs and foot placement: "like a boss" (owner note, 2026-11-26)

**Goal.** Characters do not float up stairs. Every foot lands on a step, stays planted without sliding while it carries weight, and the body rises and falls with the feet, the way Uncharted and The Last of Us do it. This is an engine feature (a reusable foot placement system), not a Hero World demo trick. Targeted at the polish phase, or earlier if the owner asks.

**What the demo does today, and where it falls short.** The body eases to the ground height under its centre over a fixed time, and each foot is lifted by `TwoBoneIk` only when it would sink into a step. So: a foot does not reach ahead and up before it lands; going down, a foot never reaches down to the lower step (it hangs in the air); the planted foot is not locked, so it can slide; the walk clip's stride has nothing to do with the tread depth; the body height follows time, not the feet; the foot is not tilted to the surface.

**The system, in layers (each usable on its own).**
1. **Ground probe.** A small interface, `IGroundProbe`, answering "height and normal under this point" (voxel columns today, a raycast in a physics game). Cheap, allocation-free, called a few times per foot per frame.
2. **Foot contact phases.** Each locomotion clip declares when each foot is planted (a `contacts` track in the clip data: stance from heel strike to toe off). Without it, derive from the foot's height above the floor in the clip.
3. **Swing foot targeting.** While a foot swings, find where it will land (the ground at the planned landing point, one stride ahead), and raise or lower the swing trajectory so it clears the lip of the step and arrives on the tread, not through the riser. Going down it reaches down early.
4. **Stance foot lock.** From touchdown the foot is pinned at its landing point (position and yaw) with IK until toe off, so it never slides. The body moves over it.
5. **Pelvis height from the feet.** The hips rise and fall to the lowest-reaching and highest-planted feet (with a short smooth), instead of easing to the ground under the centre. Knee and hip bend then read as effort going up and braced going down.
6. **Stride match.** Playback speed and stride length adapt to the tread depth so the feet land one per step, not across two. Uses the same phase driver as the walk (`DrivesPhase`).
7. **Foot orientation.** Tilt the foot to the surface normal within the ankle limits, heel and toe roll on landing.
8. **Authored stair motion.** The `environment.stairs.standard` package already emits `stairs_up` and `stairs_down` animation tags (they show up as "no art for" today). Bind them to clips with higher knee lift, a forward torso lean going up and a rear weight shift going down; the IK above fixes the last centimetres. Authored clips plus IK is what the AAA games do; pure IK on a flat walk looks like a robot on stairs.

**Acceptance (headless, in tests).** A scripted run up and down a stair flight measures: foot-to-surface distance at every touchdown under 1 cm; stance foot drift under 1 cm; no foot inside a riser at any frame; pelvis height within a tolerance of the average stance foot height plus the leg's rest drop; both directions, several tread and riser sizes, adult and child rig. These numbers become unit tests so it stays good as the engine changes.

**Where it fits.** Layers 1 to 5 are the biggest win and build on `TwoBoneIk`, `DropNeeded`, the animator layers and the existing foot plant code in the demos; 6 to 8 need clip work. Also feeds the A4.7 ragdoll hand-off (a body that was ragdolling should land its feet properly) and later slopes.

**Stairs note: descending (owner, 2026-11-26).** Going down, the trailing (stance) leg bends at the knee and hip to lower the body while the leading foot reaches down onto the next step; the pelvis drops with the stance leg and the weight is caught as the front foot lands. In the system above that means: the pelvis target comes from the stance foot (layer 5) and drops ahead of the swing foot's touchdown, the stance knee is allowed to flex far enough (check the knee limit and the `DropNeeded` reach), and the swing foot targets the lower tread early (layer 3). Test it explicitly: a descent where the stance leg cannot flex would show as the front foot hanging above the step or the body dropping late.

**Phase 4 done (fire).** Voxels now carry materials (grass on top, dirt below, stone for the plateau, stairs and the campfire pad, wood for the chair), and the Wildfire demo's fire plumbing is in the Hero World: `ChemistrySim` with `FireManager`, `FireVisualAdapter` and `VoxelTint`, so burning grass glows, burns to ash and spreads (water, stone and the plateau stop it). **Campfire:** crossed logs on a 5 x 5 stone pad with a permanent `FireEmitter` and point light; it is a heat source, not a burning voxel, so it never burns out (a fuel model is a later step); the logs are solid to the hero. **Torch:** the stick lights when its tip is held over the campfire's flames, burns for 90 seconds, and goes out in water or when its fuel runs out; while lit it has its own emitter and light, and every 0.15 seconds applies fire to the 3 x 2 x 3 cells around its tip and to any crate body near it, so a dropped lit torch ignites the grass it lies on and a lit torch held to a crate burns it. **Drying:** wetness dries up to ten times faster within three units of the campfire and wet parts steam; **reset:** R (or `--reset-at`) rebuilds terrain, water, crates, items, torch, wetness and the hero. Stream tuning found along the way: the source rate was flooding the east bank at the north end (a thin film spread across the meadow indefinitely), so it is now 200 per step with drains across the channel at the south end. Not yet: the hero takes no damage from fire (zombie v2), a held torch is head-high so it only ignites things by being dropped or lowered (a "touch" pose would fix that), the campfire does not warm or light the torch from a distance, no sound.
