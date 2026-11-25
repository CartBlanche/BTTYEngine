# Research: Chemistry Rules, Fire Spread and Fluids for BTTYEngine

Status: Research note v0.1 (planning only, no code changed)
Date: 2026-11-25
Related: [ChemistryEngine_BotW.md](../ChemistryEngine_BotW.md), [Fluids.md](../Fluids.md), [Osmosis.md](../Osmosis.md)

Confidence tags used below:
- [V] verified in a source I fetched or saw in search results (URL given)
- [S] secondary only (blog, news, community), not the primary source
- [U] unverified: my own engineering judgement or recollection, treat as a hypothesis

Important limit of this research: the primary GDC talk and the full papers were not readable in this session (GDC Vault is members-only; I only had search snippets for the papers). Where a number or equation matters, check the paper before building.

---

## 1. Summary and recommendation

1. **Build the chemistry layer first, and build it as cellular, not particle based.** The Breath of the Wild model (elements act on materials, elements act on elements, materials never act on materials) maps almost one-to-one onto a sparse "active element cell" list over the existing `Voxel` grid. It is cheap, deterministic, mobile friendly and needs no new rendering.
2. **Do not make Position Based Fluids the first water.** PBF/XPBD is the right long-term "splashy" fluid for `Fluids.md`, but in managed C# on Android/iOS without compute shaders it is limited to a few thousand particles (estimate [U]). Its payoff (splashes, rigid coupling) is real but it is the expensive path.
3. **Use a two-tier water plan.** Tier A (default, ships first): a cellular-automaton / "water level per voxel" fluid for pools, flow, flooding and extinguishing, which is what the chemistry layer needs. Tier B (later, local): a small PBF particle pool (target 1,500 to 3,000) for splash/jet effects around the player and for fluid-rigid showcase moments, spawned from and absorbed back into Tier A.
4. **Share one data-driven rule table** (JSON, loadable as an Osmosis knowledge package) keyed by `(element, material)` and `(element, element)`. Fluids become just another element source (`Water`), so extinguishing, steam and wet-state fall out of the same table instead of special code.
5. **Proposed proof of concept: "Burn and Douse" (about 6 working days).** A grass/wood/stone patch where an arrow ignites grass, fire spreads and burns out, stone stops it, and a water source flowing downhill (cellular water) extinguishes it and produces steam puffs, with the existing `FireEmitter` rendering burning cells. Detail in section 4.
6. The Zelda "three rules" are verifiable from secondary press coverage of the GDC talk [S], not from the talk itself. The engine design does not depend on Nintendo's internals, so this is low risk.

---

## 2. Findings

### 2.1 Breath of the Wild chemistry engine

What is verified:

- The session exists: "Change and Constant: Breaking Conventions with The Legend of Zelda: Breath of the Wild", GDC 2017, by Hidemaro Fujibayashi (Game Director), Satoru Takizawa (Art Director), Takuhiro Dohta (Technical Director). The Vault page gives only a two-sentence abstract and a members-only notice; it has no outline of the chemistry section and does not state whether video is free. [V] https://gdcvault.com/play/1024562
- Three rules, as reported by press covering the talk: elements can change the state of materials; elements can change each other's states; materials cannot change each other's states. Examples: fire lights a tree but a tree cannot light another tree; water extinguishes fire; a leaf fan pushes a boat's sail; a thrown sword attracts lightning in a storm. [S] https://gamesbeat.com/the-legend-of-zelda-breath-of-the-wild-makes-chemistry-just-as-important-as-physics/
- Dohta separated "elements" (things without a constant state: fire, water, ice) from "materials" (solid objects: trees, rocks, the player), with five elements named in a breakdown: fire, water, ice, wind, electricity. [S, search summary, I did not open the individual pages] https://www.thumbsticks.com/gdc-17-breath-of-the-wild-science-lies and https://saschb2b.github.io/game-mechanics/games/zelda-botw/chemistry-engine
- The chemistry system is described as a separate "rule-based state calculator" beside the physics engine, which is a "rule-based movement calculator". [S] same GamesBeat link above. This matches the existing note.
- Dohta stated plainly that little of it is real chemistry; it is designed in-game logic. [S] GamesBeat link above.

What I could not verify:

- Any implementation detail: spatial structure, update rates, per-element data, how many rules there are. GamesBeat explicitly gives no technical figures. [V that none exist in that article]
- The "39 to 46 minutes" timing in the existing note. Not checked.
- The exact terms "Rule-Based State Calculator" from the talk itself (the reel in the existing note and the GamesBeat summary agree, but neither is the primary source).

Takeaway for BTTYEngine: the design principle is verified enough to adopt (it is a constraint, not an algorithm). Rule 3 keeps the rule count linear in the number of materials instead of quadratic, because materials do not need pairwise rules; only `element x material` and `element x element` exist.

### 2.2 Cheap fire and heat spread on voxel worlds

Existing code facts (read from the repo):

- `FireEmitter` is a Doom-style fire propagation on a `Width x Height x DepthLayers` int grid, stepped by `FireManager` at a fixed 33 ms with a cap of 3 steps per frame, then emitting particles and point lights. Fire is a visual emitter with no link to what is burning.
- `Voxel` is a struct with `Active`, six colour bytes, `Destructable` and a `VoxelType` enum (`Ground, Tree, Leaf, Water, Prefab`). A coarse material id already exists as `VoxelType`; `Tree`, `Leaf` and `Water` are natural first materials. `Chunk` is 16 x 16 x 32 voxels, world is 25 x 25 x 1 chunks, voxel size 0.5. `ParticleController` has `MAX_PARTICLES = 300`.
- `PhysicsManager` creates BEPU with zero gravity and `SolveDescription(4, 1)`.

Approaches:

| Approach | Idea | Cost | Fit |
|---|---|---|---|
| A. Active-cell list ("burning set") | Keep a list of burning cells; each tick roll ignition on 6 face neighbours using material flammability; decrement burn timers; remove on burnout | O(burning cells) per tick, typically tens to hundreds | Best fit, matches the BotW rules, deterministic with a seeded RNG [U] |
| B. Heat scalar per cell | Cells carry a temperature; heat diffuses to neighbours and rises; ignition when temperature passes a material threshold | O(active cells), a few floats | Gives wind/updraft and "heat lifts glider" for free, a good second step [U] |
| C. Full-grid CA sweep | Update every voxel each tick | O(world), 25 x 25 x 16 x 16 x 32 is about 5 million cells | Too expensive for mobile; avoid [U arithmetic from Chunk constants] |

Prior art found (limited):

- Fire spread modelled as discretised conduction, radiation and wind convection on a structured voxel grid exists in research (a 2026 preprint about urban fire, not games). [S] https://www.preprints.org/manuscript/202607.0157
- I could not find a primary description of how Teardown simulates fire; only a mod changelog mentioning a "firespread registry". [S, weak] https://steamcommunity.com/sharedfiles/filedetails/changelog/2593750226?p=4. Do not cite Teardown as a reference design.
- Minecraft-style schedule-per-block updates (water every 5 ticks, lava every 30, per one explainer) show the standard trick of per-cell scheduled ticks instead of sweeping the grid. [S] https://minecraft.fandom.com/wiki/Water and the mc-mod.net / Mojang bug links in the search result for the same query.

Recommendation: approach A with an optional heat scalar (B) added only if the demo needs updrafts. Store element state in a sparse dictionary keyed by packed `(x,y,z)` or per-chunk small arrays allocated lazily; update on a fixed 10 to 15 Hz tick (not every frame), which is plenty for fire spread and keeps cost negligible on mobile [U]. Feed burning cells to `FireEmitter`/`SpawnTemporaryImpactFire` for visuals. Cap simultaneously visible emitters (each emitter is a W x H x D int grid with two buffers, so many small emitters are not free) and merge adjacent burning cells into one emitter per cluster [U].

### 2.3 Fluids: PBF, XPBD, Unified Particles and cheaper alternatives

Primary-source facts I could confirm from search snippets:

- Position Based Fluids (Macklin and Mueller-Fischer, SIGGRAPH 2013): one density constraint per particle depending on its neighbours; position correction sums neighbour lambda terms weighted by a kernel gradient; the PBD framing amortises neighbour search to once per time step rather than per solver iteration; spatial hashing is the usual search. [V for the points listed, snippets only, equations not checked] https://cgweb.informatik.uni-freiburg.de/intern/seminar/positionBasedFluids_2014_SIGGRAPH.pdf , https://history.siggraph.org/?p=108378 , https://interactivecomputergraphics.github.io/physics-simulation/examples/pbf.html
- XPBD (Macklin, Mueller, Chentanez 2016): adds compliance so constraint stiffness no longer depends on iteration count or step size; zero compliance reduces to PBD. [V] https://matthias-research.github.io/pages/publications/XPBD.pdf
- "Small Steps in Physics Simulation" (SCA 2019): n substeps with one iteration each beats one step with n iterations. [V] https://diglib.eg.org/handle/10.1145/3309486-3340247. Note BEPU v2 already uses substepping, which is consistent with the README's `substepCount` setting.
- Unified Particle Physics (Macklin, Mueller, Chentanez, Kim, SIGGRAPH 2014): one PBD framework for fluids, rigid bodies, cloth and gases. Reported numbers are GPU: most scenes real time, a 300k-particle Rayleigh-Taylor scene at about 150 ms per frame. [V] https://matthias-research.github.io/pages/publications/flex.pdf , https://vimeo.com/94622661. These are GPU numbers and say nothing about C# on a phone.
- Noita: falling-sand cellular simulation, GDC 2019 talk by Petri Purho (free on the GDC YouTube channel per Game Developer). Multithreading by chunks in a checkerboard pattern is community-described, not confirmed by me from the talk. [V that the talk exists; S for threading] https://gdcvault.com/play/1025695/Exploring-the-Tech-and-Design , https://news.ycombinator.com/item?id=31309616
- MLS-MPM (Hu et al., SIGGRAPH 2018): claims about 2x speedup versus the earlier MPM and a very short reference implementation; I found no mobile benchmark. [V for the claims, none for mobile] https://www.math.ucla.edu/~cffjiang/research/mlsmpm/hu2018mlsmpm.pdf

Comparison for this engine (DesktopGL + Android + iOS, MonoGame, no compute shaders, single-threaded C# physics):

| Option | Strength | Weakness | Verdict |
|---|---|---|---|
| Cellular water level per voxel (Minecraft, Terasology SimpleLiquids style) | Cheap, deterministic, fits the voxel grid, trivially coupled to chemistry (wet, extinguish, steam), easy to render as voxels | Blocky; no splashes; no smooth rigid coupling | **Tier A, default** |
| Noita-style falling sand | Very cheap per cell, rich material interactions | 2D heritage; here the world is 3D voxels so it is the same as the row above in effect | Folded into Tier A |
| Height field / shallow water (virtual pipes) | Smooth surface, cheap, good rivers and lakes with buoyancy from a surface height | Cannot do overhangs, waterfalls or water inside caves; needs a separate surface mesh | Optional for a big lake; skip in the demo [U] |
| PBF/XPBD particles (CPU) | True incompressible look, splashes, two-way coupling hooks | CPU bound; neighbour search and kernel maths in managed C#; tuning heavy | **Tier B, local only** |
| FLIP / MPM (CPU) | Better volume conservation and viscosity variety | Grid transfers cost more than PBF per particle; no mobile numbers found | Not recommended now |
| Compute shader SPH/PBF | Highest counts | Not available in MonoGame DesktopGL/Android/iOS paths used here | Excluded by constraints |

Suggested PBF scale and budgets (all [U], hypotheses to be measured, not sourced):

- Particle budget on mobile: start at 1,500 particles, 3 solver iterations at 30 Hz fixed step with 1 to 2 substeps; stretch to 3,000 on desktop. Anything near 10k+ particles needs multithreading or a GPU path.
- Neighbour search: uniform grid (spatial hash) with cell size equal to the kernel radius h; counting sort into a flat `int[]` of particle indices plus `int[] cellStart`, allocated once, no per-frame allocation; store neighbours in a fixed-capacity `int[]` (cap around 32 per particle) to avoid recomputing during iterations. Use `struct` arrays of positions (SoA with `float[]` x/y/z or `System.Numerics.Vector3[]`), and `System.Numerics` SIMD where available.
- Kernels: Poly6 for density, Spiky gradient for corrections (named in snippets of the PBF course notes). [V that these are the kernels named in the fragments]
- Fixed timestep and a stable particle order give deterministic results on one platform; cross-platform bit-exact floating point is not guaranteed [U].
- Rendering without compute: draw particles as the existing voxel-cube particles (visually consistent with the engine) or as billboards; screen-space fluid rendering is a later option and I would not scope it. `ParticleController` is capped at 300 and uses large per-particle vertex data (24 verts and 36 indices per cube), so a dedicated instanced/batched water renderer is needed for thousands of particles [U, from reading the constants].

Recommendation: ship Tier A, then Tier B as a bounded local effect. This also matches the "mid-realism, deterministic, portable" goals in `Fluids.md`, which currently names PBF/XPBD as the baseline; I suggest amending that to "cellular first, PBF for local dynamics".

### 2.4 Fluid-rigid coupling with BEPUphysics v2, and fire-water interaction

What I could confirm:

- BEPU v2 customises gravity, damping and per-step behaviour through `IPoseIntegratorCallbacks` passed at `Simulation.Create`; solver/integrator callbacks run at the substep rate (4 substeps at 60 Hz means 240 Hz). [V via a DeepWiki summary, which I did not cross-check against `PoseIntegrator.cs`] https://deepwiki.com/bepu/bepuphysics2/2.4-pose-integration and the repo README https://github.com/bepu/bepuphysics2
- I did not find BEPU-specific buoyancy documentation; the technique below is generic physics applied to BEPU's API. The exact `IntegrateVelocity` signature must be read from the BEPU 2.4 source before coding. [U for BEPU-specific wiring]

Coupling design (generic hydrodynamics, [U] for the numbers):

- Buoyancy: for each dynamic body, sample the fluid at a few points (body AABB corners or voxelised proxy points). With Tier A, submerged fraction f = fraction of sample points whose cell has water level above the sample height. Apply force `F_b = rho_fluid * g * V_body * f` upward at the centre of buoyancy (average of submerged sample points to get torque for free).
- Drag: apply `-k_lin * v * f` and `-k_ang * w * f` per body, plus a quadratic term if desired. This is also what makes bodies settle instead of bouncing forever (the Box2D buoyancy tutorial makes the same point generically [S] https://phaser.io/tutorials/box2d-tutorials/buoyancy).
- Where to apply: either as impulses via `Simulation.Bodies` references before `Timestep` (per game frame), or inside the pose integrator callback at substep rate (better stability, needs per-body fluid-state lookup in a thread-safe way, fine since the engine steps single threaded). I recommend start with pre-step impulses for the demo.
- Two-way coupling (bodies push water): with Tier A, inject displaced volume as a water-level bump at the body's cell (cheap, visually enough); with Tier B particles, push particles out of body shapes as boundary constraints and apply the reaction impulse to the body. The reaction path is the hard part, so defer it.
- Gravity: `PhysicsManager` initialises BEPU with zero gravity, so a buoyancy demo needs the body gravity to be applied somewhere (either change the callback or apply gravity explicitly in the coupler). Flag this in the plan; I did not change code.

Fire-water interaction (design, all [U]):

- Rule 2 in action: `Water` element on a burning cell sets fire to extinguished, optionally spawns a short `Steam` event (a short-lived particle burst; no steam simulation needed), and marks the material cell `Wet` for N seconds so re-ignition probability is scaled down (this is the Zelda "rain stops fire" behaviour, plausible per the reported examples but the exact Nintendo values are unknown).
- Reverse direction: fire next to a water cell can evaporate one unit of water level per tick with a cooldown, producing steam; this makes campfires near lakes behave plausibly, and conserves water if the cellular fluid tracks a level per cell.
- Wind: a vector field (single global vector in the demo) biases spread probability toward its direction (the reel and press describe wind pushing fire; implementation is mine).

### 2.5 One shared data-driven rule table

Goal: `ChemistryEngine_BotW.md`, `Fluids.md` and `Osmosis.md` each currently invent their own data. Proposal: one table type with three sections, loaded from JSON (same loader style as other engine content) and addressable as an Osmosis knowledge package.

```jsonc
{
  "materials": {
    "grass": { "flammability": 0.8, "burnMs": 4000, "becomes": "ash", "wetDryMs": 8000 },
    "wood":  { "flammability": 0.4, "burnMs": 9000, "becomes": "char" },
    "stone": { "flammability": 0.0 },
    "water": { "fluid": "cellular", "density": 1000, "viscosity": 1.0 }
  },
  "elements": {
    "fire":  { "heat": 1.0, "light": { "radius": 12, "intensity": 0.5 }, "emitter": "campfire" },
    "water": { "wet": true },
    "steam": { "lifeMs": 800 }
  },
  "rules": [
    { "element": "fire",  "target": "material:grass", "effect": "ignite", "chancePerTick": 0.15 },
    { "element": "fire",  "target": "material:wood",  "effect": "ignite", "chancePerTick": 0.05 },
    { "element": "water", "target": "material:*",     "effect": "setWet", "durationMs": 8000 },
    { "element": "water", "target": "element:fire",   "effect": "extinguish", "spawn": "steam" },
    { "element": "fire",  "target": "element:water",  "effect": "evaporate", "units": 1, "spawn": "steam" },
    { "element": "wind",  "target": "element:fire",   "effect": "biasSpread", "factor": 2.0 }
  ]
}
```

Design constraints:

- Schema validation rejects any rule whose source is `material:*`, which enforces BotW rule 3 at load time (materials cannot act on materials). That is the verified design principle [S] encoded as data.
- Fluid profiles (`Fluids.md` section 6.1: `restDensity`, `viscosityStrength`, `solverType`) live in the same `materials`/`elements` blocks, referenced by id, so a fluid is "a material whose `fluid` field points to a solver", and its element behaviour (wet, extinguish) comes from rules, not solver code.
- Osmosis fit: an Osmosis "Knowledge Package" is a data asset granting capabilities; a rule table is data, so a package can add or override rules (for example, a fire-resistant cloak adds `{ "element":"fire","target":"material:player_cloak","effect":"none" }` for the carrier). Conflict resolution reuses Osmosis priorities. This is a design proposal; `Osmosis.md` is still a draft and I have not checked how its resolver would address rule tables. [U]
- Runtime: precompile to a small `Rule[]` indexed by `[elementId, materialId]` for O(1) lookup in the 6-neighbour update loop; no strings at runtime.

---

## 3. Existing-code integration points (read, not modified)

| Place | Change needed (plan only) |
|---|---|
| `Voxel` / `VoxelType` | Map to material ids; add a parallel sparse element-state store instead of widening `Voxel` (the struct already has 10 bytes of colour/flags per voxel across millions of voxels) |
| `FireManager` / `FireEmitter` | Add `FireManager.SetBurningCells(...)` or a cluster-merge step; emitters become renderers; keep `SpawnTemporaryImpactFire` for one-offs |
| `Chunk.UpdateMesh` | Burnt voxels must mark the chunk dirty so meshes rebuild; throttle rebuilds (chunks are 16 x 16 x 32) |
| `ParticleController` | `MAX_PARTICLES = 300` is far below Tier B needs; add a separate water renderer |
| `PhysicsManager` | Zero gravity today; coupler needs explicit gravity or a pose-integrator callback change |
| `VoxelWorld.Explode` | Natural ignition source: explosion applies a `fire` element at its radius |

---

## 4. Proposed demo: "Burn and Douse"

What it shows (single scene, one camera, no new shaders):

1. A flat 48 x 48 voxel patch with grass, a wooden fence line, a stone wall and a small hill with a water source at the top.
2. Player shot or key press ignites one grass voxel. Fire spreads across grass with visible randomness, climbs the fence, stops at the stone wall, burns out leaving ash-coloured voxels.
3. Wind key biases spread direction.
4. Water source is toggled; cellular water flows downhill; on reaching the fire it extinguishes it, spawns steam puffs, and leaves the grass wet (slower to re-ignite).
5. A BEPU crate dropped into a water pool floats and settles (buoyancy plus drag), proving the coupling hook. (Gravity must be enabled for this scene.)

Scope in days (estimate [U]):

| Day | Work |
|---|---|
| 1 | Material table loader and rule table (JSON), `Voxel` to material map, sparse element store |
| 2 | Burning-set update loop at 10 to 15 Hz, ignite/burnout/convert voxels, chunk dirty throttling |
| 3 | Bridge to `FireEmitter` (cluster emitters, lights), ash/char colour change, stone barrier test |
| 4 | Cellular water (level per cell, fall then spread), render as voxels, water element source |
| 5 | Fire-water rules (extinguish, wet, steam burst, evaporate), wind bias |
| 6 | BEPU buoyancy/drag for one crate, profiling on Android and iOS, polish |

Success criteria (measurable):

- Fire starts from one voxel, spreads across grass, stops at stone, and fully burns out with no per-patch script; same seed gives the same burn pattern.
- At 400 simultaneously burning cells, chemistry update costs under 1 ms per tick on a mid-range Android device and the game holds 60 fps (target is mine, not sourced).
- Water poured on fire extinguishes it within a second of contact; re-ignition probability is visibly lower for wet cells.
- Adding a new material (for example `hay`) requires only a JSON edit, no code.
- Zero per-frame managed allocations in the update loop (checked with the .NET allocation counters or a profiler).
- Crate floats at a stable height (settles within 3 s, no jitter).

Stretch (only if all above pass): a Tier B 1,500-particle PBF splash patch when the crate falls in, to measure real mobile cost before committing to Tier B.

---

## 5. Risks

| Risk | Impact | Mitigation |
|---|---|---|
| Primary sources not read (GDC talk video, full papers) | Rules or equations misquoted | Watch the talk if accessible; check PBF equations in the paper PDF before implementing Tier B |
| Voxel mesh rebuild cost when many voxels change (burn, water) | Frame hitches on mobile | Throttle per frame, batch changes per chunk, async update path (`DoAsyncUpdate` exists in `VoxelWorld`) |
| Fire visuals: many `FireEmitter` grids | Memory and per-step cost | Merge into clusters, cap count, LOD to particles-only far away |
| Cellular water looks too blocky | Art disapproval | Render level as partial voxel height; reserve Tier B for hero moments |
| PBF in C# slower than assumed | Tier B infeasible on mobile | Measure early in a stretch task; fall back to cellular only |
| Rule table explosion or surprising chain reactions (a design risk BotW itself notes in spirit: "not real chemistry", per GamesBeat) | Hard-to-debug emergent bugs | Validation (no material-to-material rules), a debug overlay of active elements, seeded RNG |
| Determinism across platforms | Rewind or replay desync | Use fixed step and integer or seeded RNG for the CA; avoid float-order dependent logic in the chemistry loop |
| Zero-gravity BEPU setup | Buoyancy demo blocked | Plan the gravity decision explicitly |
| Legal/IP | Naming | Present as "rule-based element system"; do not use Nintendo assets or names beyond attribution in docs |

---

## 6. Open questions

1. Should voxel state stay in `Voxel` (add a material byte) or be a parallel sparse layer? (I recommend parallel plus `VoxelType` as the default material.)
2. Does VoxelShooter's 25 x 25 x 1 chunk world (note `Z_CHUNKS = 1`, Z size 32) have vertical extent for water to fall and flames to rise, or is play effectively 2.5D? This changes the 6-neighbour assumption.
3. Is the target device floor known (frame budget on a low-end Android)? It sets the Tier B particle ceiling.
4. Should entities (Asteroid, crates, enemies) carry material ids in the same table? The existing note says yes; needs an ownership decision (entity vs voxel element state).
5. Is multithreading acceptable for fluid or chemistry updates given `PhysicsManager` is deliberately single threaded?
6. Should `Fluids.md` be amended to make cellular water the baseline and PBF a "local dynamics" extension?
7. Who reads the actual GDC video (or the GDC YouTube release, if any) to confirm the reported rules and extract anything about update frequency? I could not.
8. Does the Osmosis resolver need a per-entity rule-override channel, or should rule tables stay global?

---

## 7. Source index

- GDC Vault session page: https://gdcvault.com/play/1024562
- GamesBeat coverage: https://gamesbeat.com/the-legend-of-zelda-breath-of-the-wild-makes-chemistry-just-as-important-as-physics/
- Secondary BotW chemistry pages (not opened): https://www.thumbsticks.com/gdc-17-breath-of-the-wild-science-lies , https://saschb2b.github.io/game-mechanics/games/zelda-botw/chemistry-engine
- Position Based Fluids: https://cgweb.informatik.uni-freiburg.de/intern/seminar/positionBasedFluids_2014_SIGGRAPH.pdf , https://history.siggraph.org/?p=108378 , https://interactivecomputergraphics.github.io/physics-simulation/examples/pbf.html
- XPBD: https://matthias-research.github.io/pages/publications/XPBD.pdf
- Small Steps: https://diglib.eg.org/handle/10.1145/3309486-3340247
- Unified Particle Physics: https://matthias-research.github.io/pages/publications/flex.pdf , https://vimeo.com/94622661
- MLS-MPM: https://www.math.ucla.edu/~cffjiang/research/mlsmpm/hu2018mlsmpm.pdf
- Noita talk: https://gdcvault.com/play/1025695/Exploring-the-Tech-and-Design
- Minecraft water mechanics: https://minecraft.fandom.com/wiki/Water
- Voxel fire preprint: https://www.preprints.org/manuscript/202607.0157
- BEPU v2: https://github.com/bepu/bepuphysics2 , https://deepwiki.com/bepu/bepuphysics2/2.4-pose-integration
- Generic buoyancy and drag tutorial: https://phaser.io/tutorials/box2d-tutorials/buoyancy
