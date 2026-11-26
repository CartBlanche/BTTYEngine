# Osmosis System (BTTYEngine Draft Spec)

Status: Draft v0.1  
Owner: Engine design (multi-agent editable)  
Scope: Single-player runtime architecture for dynamic interaction knowledge streaming

---

## 1) Purpose

The Osmosis System allows world objects and environment features to grant interaction knowledge to a character at runtime.

Example:
- Before contact, the character only knows core baseline abilities (walk/run/jump/punch/pick/drop).
- On approaching or acquiring an object (gun/chair/stairs), the object injects its own interaction knowledge.
- Knowledge is streamed out when no longer relevant (distance-based eviction).

Design intent:
- Put authoring responsibility on item/environment creators.
- Keep core character logic lean.
- Preserve deterministic behavior under overlap/conflict.

---

## 2) Product Goals

1. **Dynamic capability streaming**  
   Capabilities are granted/revoked based on proximity/contact/equipment state.

2. **Object-authored behavior**  
   Items and environment assets define the interactions they provide.

3. **Deterministic conflict handling**  
   Overlapping grants resolve through explicit priority rules.

4. **Data-driven authoring first**  
   No per-item code requirement for standard interactions.

5. **Stable integration points**  
   Runtime output is predictable for input, animation, and gameplay systems.

---

## 3) Non-Goals (for this phase)

- Multiplayer replication.
- Full behavior trees or quest logic replacement.
- Solving all animation authoring concerns inside Osmosis.
- Replacing baseline character movement/combat implementation.

---

## 4) Core Terms

- **Knowledge Package**: Data asset declaring interactions, conditions, and priorities.
- **Source**: World instance that emits a knowledge package (item or environmental feature).
- **Grant**: Runtime activation of package-defined capabilities on the character.
- **Capability**: A usable interaction semantic (e.g., FireWeapon, SitOnChair, TraverseStairs).
- **Resolver**: Deterministic merge logic producing final active capabilities each frame.
- **Eviction**: Automatic deactivation when distance/context rules fail.

---

## 5) High-Level Architecture

### 5.1 Main Runtime Components

1. **OsmosisRuntime (character-side manager)**
   - Collects candidate sources each update.
   - Evaluates activation conditions.
   - Resolves conflicts by priority.
   - Publishes final capability set to consumers.

2. **OsmosisSource (world-side emitter)**
   - References one Knowledge Package.
   - Defines activation geometry/radii for this instance.
   - Provides source transform/socket metadata (for alignment/IK hooks).

3. **Knowledge Package (data asset)**
   - Defines interaction entries.
   - Declares priority/category/conflict metadata.
   - Declares animation + IK intent metadata (not solver code).

4. **Capability Resolver**
   - Computes deterministic winners for overlapping capabilities.
   - Produces frame-stable output for gameplay/input/animation systems.

### 5.2 Integration Surfaces

- **Input layer**: Uses active capabilities to expose available action map/context prompts.
- **Gameplay logic**: Executes semantic actions (fire, throw, sit, climb).
- **Animation/IK bridge**: Consumes metadata to request clips/IK targets/locomotion adjustments.

---

## 6) Data Model (Engine-Agnostic Contract)

The exact file format can be JSON (or content pipeline equivalent), but the contract should include:

### 6.1 Knowledge Package Fields

- `id`: stable unique identifier
- `displayName`
- `sourceKind`: item | environment
- `priority`: integer (higher wins unless otherwise stated)
- `capabilities[]`:
  - `capabilityId` (semantic, engine-facing)
  - `inputHints[]` (optional)
  - `conditions[]` (grounded, handsFree, etc.)
  - `animationTags[]`
  - `ikHints` (optional structured metadata)
  - `cooldowns` / `timingHints` (optional)
- `conflictGroup` (optional)
- `stackMode`: exclusive | additive | override
- `activationRules`:
  - `enterRadius`
  - `exitRadius` (must be >= enterRadius for hysteresis)
  - `requiresLineOfSight` (optional)
  - `requiresContact` (optional)
- `evictionRules`:
  - `lingerSeconds` (grace period)
  - `hardEvictDistance`

### 6.2 Source Instance Fields

- `sourceId`
- `packageId`
- `transformRef`
- `instancePriorityOffset` (optional per-instance tuning)
- `enabled` / runtime state

---

## 7) Runtime Rules (Normative)

1. Baseline character abilities are always present.
2. Only active sources within activation constraints may grant capabilities.
3. Conflict resolution is deterministic and order-independent.
4. Enter/exit hysteresis is mandatory (`exitRadius >= enterRadius`).
5. Source loss does not instantly flicker capabilities if linger is configured.
6. Runtime must expose the final resolved capability set each frame.
7. Missing/invalid package data must fail loudly in logs (no silent fallback behavior).

---

## 8) Priority and Conflict Resolution

Recommended resolver order:

1. Filter by validity (enabled, distance, conditions).
2. Group by `capabilityId` (or `conflictGroup` where defined).
3. Sort candidates by:
   1) package priority (desc)  
   2) instance priority offset (desc)  
   3) nearest distance (asc)  
   4) stable deterministic tie-breaker (`sourceId` lexical)
4. Apply `stackMode`:
   - `exclusive`: top candidate only
   - `additive`: merge all valid candidates (where capability semantics allow)
   - `override`: candidate may suppress lower-priority entries in target group

This rule set should be kept fixed unless versioned.

---

## 9) Streaming Lifecycle

1. Discover candidate sources near character.
2. Evaluate enter/exit transitions.
3. Maintain active grant set.
4. Resolve to final frame capability set.
5. Publish outputs + telemetry.
6. Evict grants beyond exit/linger thresholds.

Performance guidance:
- Use spatial partitioning or coarse culling for large source counts.
- Avoid allocations in per-frame hot path.
- Keep package parsing off critical runtime path (preload/cache).

---

## 10) Animation + IK Contract

Osmosis should provide **intent metadata**, not hard animation implementation.

Package-level metadata can include:
- locomotion mode tags (e.g., `stairs_up`, `stairs_down`)
- stance tags
- hand occupancy hints
- IK target anchors/socket identifiers
- foot placement mode hints

Consumer systems decide exact clip/state-machine/IK solver usage.

---

## 11) Authoring Workflow (Data-Driven First)

1. Creator selects a package template (weapon/chair/stairs/etc.).
2. Creator fills semantic capability + activation fields.
3. Validator checks schema + required references.
4. Source instances reference package IDs in world content.
5. Playtest with debug overlay (active sources, resolved capabilities, winner reasons).

---

## 12) Observability and Debugging

Runtime should expose debug views/logging for:
- Candidate source count.
- Active grants list.
- Final resolved capability set.
- Conflict winner/loser explanation per capability.
- Eviction reason (distance, disabled, condition fail, timeout).

This is critical for low-friction multi-agent and designer iteration.

---

## 13) Error Handling Expectations

- Invalid package schema: explicit validation error.
- Missing package reference: explicit runtime warning/error with source ID.
- Invalid capability IDs: reject package entry and report.
- Circular/contradictory metadata: report and disable offending entry.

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
   Any change affecting resolver output must include migration notes.

6. **Keep Implementation Status current.**  
   Any agent making Osmosis-related changes must update section 16 in the same change.

---

## 15) Decision Log (Append-Only)

- v0.1:
  - Grant model chosen: full capability injection.
  - Knowledge lifetime chosen: distance-based streaming.
  - Conflict strategy chosen: priority rules.
  - Authoring chosen: data-driven assets.
  - Multiplayer deferred; single-player only for now.

- v0.2 (resolves the specification gaps found in the review, `research/Research_AnimationAndOsmosis.md` 5.4; behaviour is now fixed and tested):
  - **Stateful and pure halves.** `ActivationTracker` holds the memory (enter/exit hysteresis, linger, hard eviction). `CapabilityResolver.Resolve(candidates, flags)` is pure: no clock, no randomness, no state.
  - **Quantised distance.** Distances are compared in steps of 1/32 world unit (`OsmosisConstants.DistanceQuantum`) before the tie-break, so float noise cannot flip a winner. `sourceId` and `capabilityId` compare with `string.CompareOrdinal`.
  - **Ordering inside a group** (section 8 step 3): package priority desc, instance priority offset desc, quantised distance asc, `sourceId` ordinal, then `capabilityId` ordinal.
  - **Mode precedence inside a group:** `override` beats `exclusive` beats `additive`. An override suppresses every other entry in its group (several overrides use the normal ordering). With no override the first exclusive wins and also suppresses additive entries. A group of only additive entries is granted in full. Mode is decided before priority, so a low-priority override still beats a high-priority exclusive.
  - **Grouping.** A capability is grouped by its package's `conflictGroup`, or by its own `capabilityId` when there is none. Different capability ids in one `conflictGroup` compete; the winner takes the group and the losers are suppressed with a reason.
  - **Conditions** (`capabilities[].conditions`) are character flags. An entry whose flags are not all present is filtered out before grouping and reported as `ConditionFailed`, so it cannot win or block. A condition may start with `!` to require that a flag is **absent** (`"!seated"`); the registry check uses the bare name. Prefer naming what actually blocks a capability over listing every posture that allows it, so a held gun keeps working when the character sits, crouches or swims.
  - **Time** is fixed-step simulation time. Linger is counted in whole steps (`round(lingerSeconds / dt)`): a lost source stays a candidate for exactly that many steps, then is evicted with reason `Timeout`. Coming back inside `exitRadius` during linger revives it and resets the timer. With no linger the eviction reports its cause (`Distance` or `ConditionFailed`).
  - **Eviction reasons:** `Distance`, `HardDistance`, `ConditionFailed`, `Timeout`, `Disabled`, `Removed`.
  - **Output order** is always sorted (grants by capability then source id); no dictionary or set order reaches the output.
  - **Occupancy reserved:** packages carry `slots` (validated, unused) and source instances carry `OccupiedSlots`, so claim/release can be added without a schema break.
  - **Saving:** active grants are not persisted. They are recomputed from world state after load.
  - **Capability ids are dotted lowercase** with at least two segments (`movement.stairs.up`). An optional `capabilityRegistry` (and `flagRegistry`) in the package files makes the validator reject any id not listed.
  - **Loader.** Packages load through their own `OsmosisDb` (same `Diagnostic` and `LoadResult` types as the definitions loader) rather than the chemistry `DefinitionDb`, so Osmosis stays independent of materials and elements. Tags are the planned bridge between them.
  - **Validation codes:** OSM001 to OSM030 (see `OsmosisDb`); runtime source errors OSM100 to OSM102. A package with any error stops the whole load: nothing half-valid is ever granted.

Future entries should append; do not rewrite history.

---

## 16) Implementation Status (Keep Updated)

This section is the canonical index of what has been implemented and where it lives.

Update policy (required for future agents):
- When adding/changing Osmosis code or content, update this section in the same change.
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
| ✅ Done | Initial architecture draft spec | [Osmosis.md](./Osmosis.md) | Draft v0.1 created with goals, data contract, resolver rules, and lifecycle. |
| ✅ Done | C# contracts, package schema, validator | `BTTYEngine/Osmosis/PackageModels.cs`, `KnowledgePackage.cs`, `OsmosisDb.cs` | JSON via System.Text.Json source generation; validator codes OSM000 to OSM030; registries; tests in `Tests/BTTYEngine.Tests/OsmosisTests.cs`. |
| ✅ Done | Activation tracker (hysteresis, linger, hard evict) | `BTTYEngine/Osmosis/ActivationTracker.cs` | Fixed-step time, exact linger frames, evictions with reasons. |
| ✅ Done | Pure resolver with trace | `BTTYEngine/Osmosis/CapabilityResolver.cs` | Golden tables, mixed-mode precedence, and a permutation test over 60 random scenes x 100 shuffles. |
| ✅ Done | `OsmosisRuntime` | `BTTYEngine/Osmosis/OsmosisRuntime.cs` | `ISimSystem` at 30 Hz; coarse distance cull; grant and revoke events with reasons; telemetry gauges and counters; bad sources reported, never ignored. |
| ✅ Done | Reference packages | `Demos/Defs/osmosis/packages.json` | Pistol and rifle (exclusive, same conflict group), stairs (additive), chair (reserves a slot). Clean under the validator. |
| ✅ Done | `BTTYSim osmosis lint` and `trace` | `Tools/BTTYSim/Program.cs` | Lint exits 1 on errors. Trace places sources, puts a character (or walks one) and prints grants plus every loser with its reason. |
| ✅ Done | Demo with on-screen explanation | `Demos/OsmosisDemo` | Walk to a pistol, rifle, stairs and chair; rings show the radii; the overlay lists grants and the loser table; fire is gated by the granted capability and its cooldown. A scripted walk was granted and revoked all four package types. |
| ✅ Done | A capability that does something: stairs | `Demos/OsmosisDemo` | Climbing a ledge higher than 0.3 units needs `movement.stairs.up`; with it the character hops up one voxel step at a time. The chair grants `interact.sit` (needs `grounded` and `standing`) and, while `seated`, `interact.stand`; sitting claims the chair's reserved slot and swaps the `standing` flag for `seated`, which switches off every capability that needs standing (the demo's overlay lists what you are missing). |
| ✅ Done | Picking up and dropping items | `Demos/OsmosisDemo`, `Demos/Defs/osmosis/packages.json` | Pick up and drop are baseline abilities (section 1), so they are game code, not grants. A held item's source follows the character and counts as in contact; the pistol and rifle packages set `requiresContact`, so they grant `weapon.fire` only while held, keep it for the linger time after a drop, then lose it with reason `Timeout`. Not part of any later plan item, so done here. |
| ⏳ Not Started | Input bridge into `InputManager`, and use in VoxelShooter | _TBD_ | Section 18 step 6. The demo gates fire by checking the resolved set directly; wiring the engine's `InputManager` is next. |

---

## 17) Open Questions

1. ~~Should capability IDs be globally namespaced (`movement.stairs.up`)?~~ **Answered in v0.2:** yes, dotted lowercase, optionally checked against a registry.
2. Do we need per-capability cooldown authority in Osmosis or gameplay layer?
3. What minimum validator rule set is required before first content ships?
4. ~~How should save/load persist transient active grants (if at all)?~~ **Answered in v0.2:** not persisted; recomputed from world state.
5. Which debug UI surface is preferred in BTTYEngine demos?

---

## 18) Suggested Next Implementation Steps

1. Define C# interfaces/contracts mirroring sections 6–8.
2. Implement package schema + validator.
3. Implement OsmosisRuntime with deterministic resolver and hysteresis.
4. Add debug overlay/telemetry hooks.
5. Build two reference packages:
   - `weapon.pistol.basic`
   - `environment.stairs.standard`
6. Integrate with one demo character loop.


## Conflict groups per capability (added with the Hero World reload fix)

A capability competes in this group: its own `conflictGroup` if it names one, else its package's, else its own id. Only one capability can win a group, so **a package-level group shared by several capabilities silently loses all but one of them**; a pistol with `weapon.fire` and `weapon.reload` in the package group `weapon.primary` never offered its reload. Put the capabilities that must not block each other in their own groups (`"conflictGroup": "weapon.reload"` on the reload capability: a pistol's and a rifle's reloads still compete with each other, but not with firing). The loader now warns (`OSM031`) when a package group is shared by more than one capability that does not name its own, and checks a capability-level group's format like the package-level one (`OSM030`).
