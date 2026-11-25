# Fluid Simulation Integration (BTTYEngine Draft Spec)

Status: Draft v0.1  
Owner: Engine design (multi-agent editable)  
Scope: Single-player runtime architecture for real-time water simulation with BEPU coupling

---

## 1) Purpose

The Fluid Simulation Integration adds interactive water to BTTYEngine while preserving deterministic game-loop behavior and cross-platform viability.

Example:
- A level can place fluid emitters (pipe, burst, pool refill) that create and sustain water particles.
- Water collides with world geometry and rigid bodies.
- Dynamic rigid bodies receive buoyancy and drag forces from nearby water.
- Water state can be queried by gameplay systems (damage, movement penalties, triggers).

Design intent:
- Keep BEPU as the rigid-body authority.
- Add a dedicated fluid solver (C#) for fluid-specific math.
- Preserve a clear integration seam between simulation, coupling, and rendering.

---

## 2) Product Goals

1. **Mid-realism interactive water**  
   Produce convincing real-time water behavior suitable for gameplay (not offline film quality).

2. **Two-way rigid-body coupling**  
   Water affects bodies (buoyancy/drag/impulses) and bodies affect water motion.

3. **Cross-platform runtime viability**  
   Keep the initial architecture portable across DesktopGL, WindowsDX, Android, and iOS.

4. **Deterministic fixed-step simulation**  
   Ensure repeatable outcomes under the same input sequence and timestep.

5. **Data-driven authoring first**  
   Designers define fluid behavior via assets/profiles instead of per-level hardcoded logic.

---

## 3) Non-Goals (for this phase)

- Ocean-scale simulation with infinite extent.
- Multiplayer replication and rollback synchronization.
- GPU-compute-only fluid path as a hard requirement.
- Perfect physically accurate splashes/foam/cavitation.
- Replacing BEPU rigid-body simulation.

---

## 4) Core Terms

- **Fluid Profile**: Data asset with solver parameters and quality limits.
- **Fluid Volume**: Logical region containing fluid particles and runtime state.
- **Emitter**: Source that spawns fluid particles into a volume.
- **Coupler**: Runtime bridge applying fluid↔rigid-body influence.
- **Boundary Proxy**: Collider representation used by the fluid solver for constraints.
- **Surface Output**: Render-facing representation (particles/fields/mesh hints).

---

## 5) High-Level Architecture

### 5.1 Main Runtime Components

1. **FluidSimulationManager**
   - Owns fluid volumes and per-frame simulation flow.
   - Runs fixed-step updates and budget enforcement.
   - Publishes outputs for rendering/gameplay.

2. **FluidSolver (C#)**
   - Executes neighbor search, density/pressure solve, viscosity, and integration.
   - Supports stable incompressibility method suited for runtime (PBF/XPBD baseline).

3. **FluidBodyCoupler**
   - Pulls rigid-body state from BEPU.
   - Applies buoyancy, drag, and pressure-derived impulses back to BEPU bodies.

4. **FluidBoundaryProvider**
   - Extracts static/dynamic boundary proxies from world + BEPU collidables.
   - Supplies collision constraints to the solver.

5. **FluidRenderBridge**
   - Converts simulation outputs to renderable data (phase-dependent).
   - Exposes simple particle/surface streams for current renderer path.

### 5.2 Integration Surfaces

- **Physics layer**: BEPU remains rigid-body and collision authority.
- **Rendering layer**: Receives fluid surface output, independent of solver internals.
- **Gameplay layer**: Queries fluid occupancy, depth, and flow at positions.
- **Authoring/content layer**: Defines profiles, emitters, and volume placement.

---

## 6) Data Model (Engine-Agnostic Contract)

The exact file format can be JSON (or content pipeline equivalent), but the contract should include:

### 6.1 Fluid Profile Fields

- `id`: stable unique identifier
- `displayName`
- `solverType`: `pbf_xpbd` (initial baseline)
- `qualityTier`: `low | medium | high`
- `fixedStepHz`
- `particleRadius`
- `restDensity`
- `solverIterations`
- `viscosityStrength`
- `surfaceTensionStrength` (optional)
- `vorticityStrength` (optional)
- `xsphStrength` (optional)
- `gravity`
- `maxParticles`
- `maxParticlesPerEmitterPerStep`
- `collisionMargin`
- `coupling`:
  - `buoyancyScale`
  - `dragScale`
  - `pressureImpulseScale`

### 6.2 Fluid Volume Instance Fields

- `volumeId`
- `profileId`
- `bounds` (AABB or shape ref)
- `initialFill` (optional)
- `enabled`
- `priority` (for budget decisions if needed)

### 6.3 Fluid Emitter Instance Fields

- `emitterId`
- `volumeId`
- `positionRef` / transform ref
- `spawnRate`
- `initialVelocity`
- `temperature` (optional future extension)
- `enabled`

---

## 7) Runtime Rules (Normative)

1. Fluid simulation runs in a fixed timestep loop decoupled from render delta jitter.
2. BEPU remains the single rigid-body authority; fluid never directly mutates transforms outside legal BEPU integration points.
3. Two-way coupling must be explicit and bounded each step (no unbounded force spikes).
4. Particle budget limits are mandatory; overflow handling must be deterministic.
5. Deterministic tie-breakers are required when budget culling or emitter arbitration occurs.
6. Missing/invalid fluid profile references must fail loudly in logs.
7. Runtime must expose stable per-frame outputs for render and gameplay consumers.

---

## 8) Priority and Budget Resolution

When particle or compute budgets are constrained, resolution order is:

1. Filter emitters by validity (`enabled`, profile loaded, volume active).
2. Group by owning volume.
3. Sort candidates by:
   1) volume priority (desc)  
   2) emitter priority override (desc, optional)  
   3) nearest camera distance (asc, optional quality heuristic)  
   4) stable deterministic tie-breaker (`emitterId` lexical)
4. Allocate spawn/compute budget in sorted order.
5. Apply deterministic overflow policy:
   - preferred: reject new spawn first
   - optional: recycle oldest particles in selected volume

This rule set should be kept fixed unless versioned.

---

## 9) Simulation Lifecycle

1. Accumulate frame time and execute zero or more fixed fluid steps.
2. Gather active emitters and boundary proxies.
3. Spawn particles under budget limits.
4. Run neighbor search and solver iterations.
5. Resolve collisions/constraints against boundaries.
6. Compute fluid→body coupling forces and apply to BEPU bodies.
7. Read body motion for body→fluid influence next step.
8. Publish surface/gameplay outputs + telemetry.

Performance guidance:
- Use spatial hashing/uniform grids for neighbor search.
- Avoid allocations in the hot path.
- Keep data SoA-friendly where practical.
- Prefer platform-scalable quality tiers over custom forks per platform.

---

## 10) Rendering Contract

Fluid runtime should provide **render intent/output data**, not renderer-specific hardcoded behavior.

Output may include:
- active particle positions and velocities
- optional per-particle density/foam hints
- volume bounds and debug fields
- optional coarse surface field for smoothing

Renderer decides:
- particle impostors vs screen-space fluid smoothing
- lighting model and material response
- fallback behavior per platform capability

---

## 11) Authoring Workflow (Data-Driven First)

1. Creator selects or clones a fluid profile template.
2. Creator tunes profile values (density, iterations, coupling scales, budgets).
3. Creator places fluid volumes and emitters in content.
4. Validator checks profile ranges and references.
5. Playtest with debug overlay (budget, solver stats, coupling forces, stability).

---

## 12) Observability and Debugging

Runtime should expose debug views/logging for:
- active volumes and emitters
- particle count vs budget
- fixed-step count per frame
- solver iteration count and timing
- coupling force totals per body
- eviction/rejection reasons (budget, invalid profile, disabled source)

This is critical for low-friction multi-agent and designer iteration.

---

## 13) Error Handling Expectations

- Invalid profile schema/range: explicit validation error.
- Missing profile reference: explicit runtime warning/error with volume/emitter ID.
- NaN/Inf in solver state: explicit fault event and safe containment action.
- Unsupported platform feature path: explicit fallback notice (not silent quality drop).

No silent default behavior that mimics success.

---

## 14) Versioning and Change Control (Minimizing Churn)

To keep this document stable for future agents:

1. **Do not rewrite sections wholesale.**  
   Prefer additive edits and targeted subsection updates.

2. **Keep stable IDs and names.**  
   If renaming terms, add compatibility note in section 15.

3. **Separate policy from examples.**  
   Update examples freely; keep normative rules concise and stable.

4. **Annotate behavior changes explicitly.**  
   Use a short entry in section 15 for each meaningful semantic change.

5. **Maintain deterministic contracts first.**  
   Any change affecting simulation/coupling output must include migration notes.

6. **Keep Implementation Status current.**  
   Any agent making fluid-related changes must update section 16 in the same change.

---

## 15) Decision Log (Append-Only)

- v0.1:
  - Fidelity target chosen: mid realism for gameplay.
  - Coupling model chosen: two-way fluid↔rigid-body interaction.
  - Implementation direction chosen: C# solver first.
  - Platform scope chosen: DesktopGL, WindowsDX, Android, iOS.
  - BEPU role chosen: rigid-body authority and coupling target, not fluid solver.

- v0.2:
  - Baseline water model changed: **cellular water** (per-cell level, fall then spread) is the baseline and is built with the Chemistry system. The PBF/XPBD particle solver above is retained as an optional local-dynamics extension for splashes and hero moments, to be built only after the cellular baseline is proven. Sections 5 to 9 still describe the PBF extension. Rationale and sources: [research/Research_ChemistryAndFluids.md](./research/Research_ChemistryAndFluids.md).
  - Platform priority: desktop first; mobile budgets and quality tiers (section 6.1 `qualityTier`) are deferred to a later hardening phase.
  - World dimensionality: full 3D (6-neighbour) is the design target.

Future entries should append; do not rewrite history.

---

## 16) Implementation Status (Keep Updated)

This section is the canonical index of what has been implemented and where it lives.

Update policy (required for future agents):
- When adding/changing fluid code or content, update this section in the same change.
- Add or update a row with status, exact location, and a concise note.
- Prefer links to concrete files (and symbols/lines when useful).
- Do not delete historical rows; mark them superseded in Notes if needed.

Status legend:
- ✅ Done
- 🚧 In Progress
- ⏳ Not Started
- ⚠️ Blocked

| Status | Work Item | Location | Notes |
|---|---|---|---|
| ✅ Done | Initial architecture draft spec | [Fluids.md](./Fluids.md) | Draft v0.1 created with goals, data contract, coupling rules, and lifecycle. |
| ⏳ Not Started | C# contracts/interfaces | _TBD_ | Planned in section 18 step 1. |
| ⏳ Not Started | Baseline solver (PBF/XPBD) | _TBD_ | Planned in section 18 step 2. |
| ⏳ Not Started | BEPU boundary + coupling bridge | [PhysicsManager.cs](./Physics/PhysicsManager.cs) | Integrate without breaking existing BEPU ownership boundaries. |
| ⏳ Not Started | Render bridge (particle/surface output) | _TBD_ | Planned in section 18 step 4. |
| ⏳ Not Started | Debug overlay/telemetry hooks | _TBD_ | Planned in section 18 step 5. |
| ⏳ Not Started | Demo loop integration | _TBD_ | Planned in section 18 step 6. |

---

## 17) Open Questions

1. Should first shipped gameplay use localized emitters/volumes or broader world water bodies?
2. What minimum stable particle budget per platform tier should be guaranteed?
3. Should save/load persist full particle state or only source/volume configuration?
4. Which quality knobs should be user-exposed vs content-authored only?
5. Which debug UI surface is preferred for BTTYEngine fluid diagnostics?

---

## 18) Suggested Next Implementation Steps

1. Define C# interfaces/contracts mirroring sections 6–8.
2. Implement baseline C# solver with deterministic fixed-step update.
3. Implement BEPU boundary extraction and two-way coupling.
4. Add render bridge with a low-risk particle visualization path.
5. Add debug overlay/telemetry hooks and hard validation checks.
6. Integrate with one demo scene and validate cross-platform quality tiers.
