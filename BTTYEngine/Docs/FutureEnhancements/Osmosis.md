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
| ⏳ Not Started | C# contracts/interfaces | _TBD_ | Planned in section 18 step 1. |
| ⏳ Not Started | Package schema + validator | _TBD_ | Planned in section 18 step 2. |
| ⏳ Not Started | OsmosisRuntime + resolver + hysteresis | _TBD_ | Planned in section 18 step 3. |
| ⏳ Not Started | Debug overlay/telemetry hooks | _TBD_ | Planned in section 18 step 4. |
| ⏳ Not Started | Reference packages (pistol, stairs) | _TBD_ | Planned in section 18 step 5. |
| ⏳ Not Started | Demo loop integration | _TBD_ | Planned in section 18 step 6. |

---

## 17) Open Questions

1. Should capability IDs be globally namespaced (`movement.stairs.up`)?
2. Do we need per-capability cooldown authority in Osmosis or gameplay layer?
3. What minimum validator rule set is required before first content ships?
4. How should save/load persist transient active grants (if at all)?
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
