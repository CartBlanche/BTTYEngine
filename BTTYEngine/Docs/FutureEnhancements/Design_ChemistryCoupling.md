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

### 4.2 Surface grip and slipping (see section 4A)
Moved to its own section below, because it is a feature in its own right and the first one to build.

## 4A. Surface grip and slipping

Owner's requirement: careful walking down wet stairs should rarely slip; running down them should. There is a speed at which grip runs out. Stairs carry their own dry friction as package data, water lowers it, soap lowers it further.

### 4A.1 Split of responsibility
- **Engine:** friction as data, how wet and soap change it, a grip query per cell, and a slip-speed query. Also the hero's visible reaction (slide and lean) so the feet agree with the numbers.
- **Game:** what a slip means (stumble, fall, damage, nothing). The engine raises an event and a flag; it never decides the consequence.

### 4A.2 Data
- Material: `friction` (dry, around 0.6 for stone, 0.8 for wood, 0.4 for ice-like). Falls back to the current constant 0.2 only where a material gives none, so nothing existing changes.
- Element rules, same machinery as `wet`: `water` + material `wet` with `slip` (fraction of friction lost at full wet, per material, since wet stone is slicker than wet grass); a new element `soap` + `wet`-style rule with a larger `slip`. Soap on top of water multiplies.
- Stairs package `params` (Osmosis): `friction`, `slipWet`, `slipSoap`, so a staircase can be made treacherous in data.

### 4A.3 Queries
- `SurfaceGrip.At(cell)` returns `mu = friction * (1 - slip * wet/255)` and takes soap into account. Cheap: one dictionary lookup, already used for wetness.
- `SurfaceGrip.SlipSpeed(mu, slope, direction)` returns the walking speed at which the grip the foot needs equals `mu`. Needed grip rises with speed squared for turning and linearly with the stride impulse, rises on a downward slope and falls on an upward one. First version: `needed = base + k * speed + slopeTerm`; `k` and `base` are package params so they can be tuned by feel. Slip when `needed > mu`.
- The hero reads this each frame under the feet (both feet, worst of the two).

### 4A.4 Hero behaviour
- Below the slip speed: nothing changes, so dry stairs and careful wet stairs are untouched.
- Near it (say 80 percent): a warning band. Feet slide a few centimetres on landing and the lean eases, so a player can feel the limit.
- Over it: raise `Slipped` (event with cell, speed, direction). The engine plays a small slide and then returns control; the game decides if it becomes a fall.
- Uses `TerrainGrade` for slope and direction and the foot planter for the slide, so it sits on top of the stairs work, not inside it.

### 4A.5 Physics bodies
- BEPU friction is a constant 0.2 in `NarrowPhaseCallbacks`. A coupling layer reads `SurfaceGrip` for the contact cell and sets `FrictionCoefficient` per pair. Behind a switch, off by default, so existing physics is identical until a game turns it on.

### 4A.6 Tests
- Grip falls with wet and again with soap; falls back to the old value with no data.
- Slip speed is lower going down than up, and lower wet than dry.
- Harness: hero walking dry stairs and walking wet stairs slowly never raises `Slipped`; running wet stairs does; the speed at which it first happens matches `SlipSpeed` within a tolerance.
- Dry flat ground unchanged, existing 476 tests green.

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

1. Surface grip and slipping (4A): the owner's first priority, uses wetness data that already exists, visible on the Hero World stairs.
2. Updraft (4.1): most visible effect, needs one light demo body (a leaf or a glider).
3. Impact sparks (3): small, needs the static-terrain decision.
4. Electricity (5): largest. Wanted for engine completeness, since other games may need it; nothing else depends on it. Design review again before code.

Each step: its own test file, package params, and a harness or demo check; the existing tests must stay green.

## 8. Decisions so far

1. Electricity: for engine completeness, last in the order.
2. Wet stairs: friction and slip speed are engine data and queries; the consequence of a slip is the game's decision.
3. Order: grip, updraft, sparks, electricity.

## 9. Still open

1. First-version constants for `base`, `k` and the slope term in 4A.3 (tune by feel in the demo).
2. Whether the slip warning band (80 percent) should be visible to the player or only in the feet.
3. How impacts against static terrain are detected (section 3).
