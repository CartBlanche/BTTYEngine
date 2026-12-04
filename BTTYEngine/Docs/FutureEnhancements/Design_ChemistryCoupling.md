# Design: chemistry coupling (physics, wet surfaces) and electricity

Status: design v0.1, no code yet. For review.
Related: [ChemistryEngine_BotW.md](./ChemistryEngine_BotW.md), [Fluids.md](./Fluids.md), `BTTYEngine/Chemistry/`, `BTTYEngine/Fluids/FluidCoupler.cs`

## 1. Where we are

`ChemistrySim` has fire, wet, soak (accelerant), wind bias, water extinguish via the fluid bridge, and `ChemistryBody` for non-voxel things. It is an `ISimSystem` at 30 Hz, deterministic, with a sparse side layer. It has no electricity, no effect on physics, and physics has no effect on it.

Fix found while checking eviction (done, 476 tests pass): a cell emptied and then touched again before the next `Step` was listed twice in the visit order and aged twice per step. Emptied cells now stay in the layer until `Step` evicts them. Resting worlds already cost nothing (new test compares the state hash with a fresh simulation).

## 2. Principles (apply to every item below)

1. Chemistry never calls physics and physics never calls chemistry. Each publishes facts; a thin coupling layer reads one and tells the other. Same shape as `FluidCoupler`.
2. Rule 3 stays: materials never act on materials. New behaviour is a new element or a new effect on the rule table, never a material to material special case.
3. All tuning is definition data (Osmosis package `params` or the defs json), not code.
4. Sparse and deterministic: only active cells are visited; randomness from `SimRng.ForStep`; the new state joins `StateHash`.
5. No per-frame allocation in the step or the coupling layer.

## 3. Physics to chemistry (impact sparks)

- `CollisionEventHandler` already queues `CollisionEvent(A, B)`. Add a `ChemistryImpactCoupler` that, per drained event, reads the two bodies' speeds and `ChemistryBody.Material` (via `Tag`).
- Data: a rule effect `spark` with `source` = a material (metal), `target` = a material (stone), `minSpeed`, `chance`. On a hit above `minSpeed` it calls `sim.Apply("fire", cell)` at the contact cell. Rule 3 is respected because the result is a fire element, and fire then acts on the neighbours.
- Open: BEPU reports no contacts for static terrain (noted in `ChemistryBody`), so impacts with the world need a speed-change check or an overlap query instead. Decide when building.

## 4. Chemistry to physics

### 4.1 Updraft from fire
- New read-only view on `ChemistrySim`: `HeatAt(Vector3)` computed from burning cells (count within radius r above the point, falling off with height). Burning cells are already copied out by `GetBurning`.
- `HeatCoupler.Evaluate(sim, position, mass, area)` returns an upward force, like `FluidCoupler.Evaluate`. The caller applies it through the pose integrator callbacks for light bodies (gliders, ash, paper).
- Data: `liftPerCell`, `liftRadius`, `maxLift` on the `fire` element.

### 4.2 Wet surfaces change grip
- Expose `ChemistrySim.WetLevel` as a cheap query (exists). A `SurfaceGrip` service maps wet level to a friction multiplier: `grip = 1 - wetSlip * wet/255`.
- Two consumers: BEPU contact friction (currently a constant 0.2 in `NarrowPhaseCallbacks`) and the hero's foot and walk speed (slows on wet stairs, reuses the `TerrainGrade` speed factor).
- Data: `wetSlip` per material (a wet stone floor is slick, wet grass less so).

## 5. Electricity (new element)

We have none. BotW models electricity as a conductor chain: metal carries it, wet things carry it better, it shocks what stands in it, and it ignites flammable materials.

### 5.1 Data
- Element `electricity` (like `fire`).
- Material property `conductivity` 0..1 (metal high, wood low, stone zero). Wet cells multiply it (`wetBoost`).
- New effects on the rule table: `charge` (element acts on a material: sets a charged state) and `shock` (reserved for bodies). `ChemistryRules.Validate` gets matching checks (a charge rule must target a material; no conductive material may be unreachable).

### 5.2 Sim model
- Charge is a new field on `Cell` (byte, decays each step) in the same sparse layer. Charged cells join the active list and leave it when the charge reaches zero, same as wet.
- A charged cell offers charge to its six neighbours, scaled by the neighbour's conductivity (plus wet bonus) and a per-step loss. This is "element acts on neighbour's material"; no material to material path.
- Charge on a flammable material rolls the existing ignite rule (`electricity` + `grass` -> ignite). Charge in water spreads through the fluid bridge (water cells count as conductive), and a charged wet cell next to a body shocks it.
- Order of passes stays decide then apply, so results do not depend on iteration order.

### 5.3 Bodies and hero
- `ChemistryBody` gets `Charge`. `ApplyToBody("electricity", body)` charges it; a body standing in a charged cell is shocked. What a shock does (stun, damage, knock-back) is game data via events, not engine behaviour.

### 5.4 Cost and risk
- Largest item. New field on `Cell`, a new pass, new rules, new tests. Risk is runaway chains in big metal structures; `chargeLoss` and a per-step cap on charged cells (a telemetry gauge `chem.charged`) keep it bounded.

## 6. Optional: heat accumulation

A `Heat` byte on `Cell` (rises near fire, falls otherwise, ignites at a per-material threshold) would give smouldering and "wet resists, then catches". Only worth adding if fire looks too binary in play. Not planned.

## 7. Order of work

1. Surface grip (4.2): smallest, uses data that already exists, visible in the Hero World on stairs.
2. Impact sparks (3): small, needs the static-terrain decision.
3. Updraft (4.1): medium, needs one body to demo it (a leaf or a glider).
4. Electricity (5): largest; design review again before code.

Each step: its own test file, package params, and a harness or demo check; the existing 476 tests must stay green.

## 8. Questions for review

1. Is electricity wanted for the games, or only for engine completeness?
2. Should wet stairs slow the hero (4.2), or is that a separate gameplay decision?
3. Do we want the updraft before sparks, as it is the more visible effect?
