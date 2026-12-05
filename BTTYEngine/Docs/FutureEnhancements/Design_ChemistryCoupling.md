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

### 4.1 Updraft from fire (revised after review, see section 4B)
Moved to its own section, 4B, after review against the code found that the first sketch was wrong in several places.

### 4.2 Surface grip and slipping (see section 4A)
Moved to its own section below, because it is a feature in its own right and the first one to build.

## 4B. Air field and plume (updraft), revised after review

Goal (BotW): fire heats the air, the air rises, light things (paper, leaves, ash, a glider) are carried up, heavy things are not. No scripting per object.

### 4B.1 What the review of the first sketch found
1. **Wrong integration point.** I wrote that the force would go through the pose integrator callbacks. In BEPU those callbacks are vectorised and global (one gravity for every body), so a per-body force does not belong there, and the Hero World does not use BEPU for its bodies at all (crates and debris are integrated by hand, with the fluid coupling adding an acceleration). A coupling that returns an acceleration is what fits both: BEPU users apply it as an impulse before the step, hand-integrated bodies add it to their velocity. `PoseIntegratorCallbacks` stays untouched.
2. **Fire is not always a burning cell.** The demo's campfire and torch are `FireEmitter`s (permanent heat sources), not burning voxels, so `GetBurning` would give no updraft over the one fire everybody looks at. Heat needs sources that are not chemistry cells.
3. **Wind already exists, but only for fire.** `ChemistrySim.WindDirection` and `WindStrength` only bias spread; nothing moves a body. A plume is a second kind of moving air. They should be one thing.
4. **A force from heat is the wrong model.** "Lift per cell" would lift a crate as readily as a leaf. Light things rise because the air carries them: drag against moving air. A paper scrap has a large area for its mass and follows the air; a crate does not.
5. **Per-body cost.** Summing every burning cell for every body each frame is bodies times cells. A query has to be a lookup.
6. **Nothing light to show it.** The Hero World has crates (heavy), grenades and debris (short-lived particles). The demo needs one light body.
7. **Where the numbers live.** Elements have only an id and tags; plume strength has to be data.

### 4B.2 Design
- **`IHeatSource`** (in `Chemistry`, no dependency on animation): `void Emit(HeatField field)`; sources add heat points `(position, power)`. Two sources ship: `ChemistryHeat` (reads `ChemistrySim.GetBurning`, into the same list the visual adapter uses, no new scan) and `PointHeat` (a position, a power and an on/off, for a campfire or torch the game owns). The emitters stay purely visual and are never read back.
- **`HeatField`**: rebuilt once per chemistry step (30 Hz) into a reused column table keyed by (x, z): burning count and top cell. Queries do not allocate and cost a 3 by 3 lookup. The step cost is one pass over burning cells plus the point sources.
- **`AirField`**: `Vector3 VelocityAt(Vector3 p)`: ambient wind (the existing wind direction and strength, now also usable by bodies) plus the plume above each column. Plume speed is `plumeSpeed * min(1, n / nRef)` and falls off with height above the column top over a plume height that grows with the square root of the count, and falls off sideways with a radius that widens with height, blended between the four nearest columns so it is smooth. No plume under or beside the source.
- **`AirCoupler.Evaluate(air, position, velocity, mass, area)`**: returns an acceleration `0.5 * rhoAir * cd * area * |dv| * dv / mass` where `dv = air - velocity`, the same drag form `FluidCoupler` uses, with units treated as metres for forces as it does. Light and wide: it follows the air. Heavy: it hardly moves. The caller applies it.
- **Not in the field:** inflow toward the plume (air drawn in at the base) and turbulence. Both are cheap additions later; a little deterministic noise from `SimRng` can make a paper scrap tumble, left out of version 1.
- **Fire out, plume out.** Because sources are burning cells and point sources, water extinguishing a fire removes the plume on the next step with no extra code.

### 4B.3 Data
- Element: optional `plume` block on `fire`: `speed` (units per second at full strength), `height` (units for one cell), `radius` (units at the base), `countFull` (burning cells in a column for full strength). Absent means no plume, so nothing existing changes. Validated like the other definitions (new DEF codes).
- Material: optional `heat` multiplier (default 1) so a burning log counts for more than burning grass. Version 1 may leave it at 1.
- Body: `mass` and `area` come from the body (a crate already has both through its volume and density). A light body type in the demo sets a low density.

### 4B.4 Layering and threading
Everything is read on the main thread between simulation steps. The field is built in the chemistry step (the same thread as the world), so there is no concurrent read, and nothing touches the physics worker threads.

### 4B.5 Hero World demo
- A key drops a handful of paper scraps (light bodies: low density, large area) over the campfire. They rise in the plume, drift, and fall away from it. A crate dropped in the same place does not.
- Point heat for the campfire (always on) and for the torch while lit; burning voxels count automatically.
- Status line: plume speed at the hero and the number of heat sources, for tuning.

### 4B.6 Tests
- Plume speed is zero away from a fire, positive above it, falls with height, widens with height, rises with the burning count and is capped.
- A light body (paper) in a plume gains height; a heavy one (crate) gains almost none; with no fire neither moves.
- Extinguishing the fire (water) removes the plume within a step.
- A point source works with no chemistry at all.
- Ambient wind alone moves a light body and not a heavy one.
- Smoothness: the speed does not jump across a column boundary.
- No allocation in `Rebuild` or a query after warm-up (`GC.GetAllocatedBytesForCurrentThread`).
- Determinism: two runs give the same field and the same body path.
- Existing tests and demos unchanged; with no plume data and no wind, `AirField` returns zero everywhere.

### 4B.7 Integration checklist
- New in `Chemistry`: `IHeatSource`, `ChemistryHeat`, `PointHeat`, `HeatField`, `AirField`, `AirCoupler`.
- `ElementEntry.plume`, `MaterialEntry.heat` and their validation.
- `ChemistrySim`: no change to the simulation. It only needs a hook after `Step` to rebuild the field, or the game rebuilds it on the same clock (decide in review: the clock is the cleaner owner, as `FluidSim` and `ChemistrySim` are both `ISimSystem`s).
- Hero World: light body, key, point heat, status line.
- Not touched: `PoseIntegratorCallbacks`, `FluidCoupler`, the fire visuals, the foliage. A foliage field that bends in a plume could read the same `AirField` later.

### 4B.7a Version 1 as built (notes)
- Built: `PlumeEntry` and `ElementDef.Plume*` (DEF040 to DEF043), `PlumeProfile`, `IHeatSource` with `ChemistryHeat` and `PointHeat`, `HeatField` (columns, a 7 by 7 column search, smooth saturating sum), `AirField` (wind plus updraft, follows the chemistry wind), `AirCoupler` (drag acceleration, with a one-step overshoot limit for very light bodies), `HeatSystem` on the clock at 30 Hz. Tests in `AirFieldTests.cs` cover every item in 4B.6.
- Decisions taken (owner agreed the order; the three open questions below were answered by my recommendation, not yet confirmed): paper and debris only (no lifting the hero), the wind stays on `ChemistrySim` and the air copies it (so no demo changes), ash flakes are a follow-up.
- Hero World: P drops 14 paper scraps over the campfire (`--scraps N` does it at frame N for tests); the campfire and the lit torch are `PointHeat`; the status line shows the updraft above the campfire and above the hero. Headless check: scraps rise about 2 units above the campfire and settle where the updraft balances their fall.
- Not in version 1 (as designed): turbulence, so scraps hover at the top of the plume instead of tumbling and drifting; inflow toward the plume; material `heat` multiplier. Turbulence is the first thing to add if the hover looks artificial.

### 4B.8 Open questions
1. Is the plume purely visual-physical (paper, ash, debris), or should it also lift the hero or a glider? Lifting the hero is a gameplay feature and the engine would only supply the acceleration.
2. Should wind from `ChemistrySim` move to the field (the field owns the wind and the sim reads it) or stay where it is and be copied? Moving is cleaner but changes where two demos set it.
3. Do you want ash flakes spawned from burn-out (a voxel that burns into ash releases a few light flakes that ride the plume)? It is a good use of the field and is its own small feature.

## 4C. Radiant heat and catching fire (design, reviewed against the code, awaiting approval)

Owner's requirements: the closer the hero stands to a fire, the faster his clothes dry. Standing in the fire, once the clothes are dry, he catches fire. Section 6 (heat accumulation) is promoted from "optional" to this feature.

### 4C.1 What exists today (found in review)
- **Drying near a fire already works,** but in the demo only: `UpdateWetness` keeps a wetness per rig part (0 to 1) and dries it up to ten times faster beside the campfire, using `HeatAt`, a hard-coded linear falloff to 3 units from the campfire position. The torch, burning grass and any other fire do nothing.
- **Chemistry bodies catch fire only from burning voxel cells they overlap** (`StepBodies`). The campfire and torch are point heat (not cells), so standing in the campfire cannot ignite anything today. (The demo's torch lights voxels by explicit `Apply` calls around its tip.)
- **A `ChemistryBody` has one wet byte,** not one per part. The hero is not a chemistry body at all.
- **The campfire logs block the hero** (`_blocked`), so "standing in the fire" means standing right beside the logs.

### 4C.2 Design
- **Radiant heat query** on `HeatField`: `RadiantAt(Vector3 p, object ignore = null)` returns 0 to 1: `1 - exp(-scale * sum(power_i * (1 - d_i / R)^2))` over sources within R. Smooth, saturating, 3D distance. Data: optional `radiant` block on the fire element: `radius` (R, units) and `scale`. Absent means 0 everywhere, so nothing changes.
- **Cost:** burning cells are merged at rebuild into coarse cells (one unit wide: summed power and a power-weighted centre), so a big fire is tens of points, not hundreds, and a query is a short loop over them. Point sources with an owner are kept separate (below). No allocation after warm-up.
- **No self-ignition from what you hold.** `PointHeat.Owner`: a source whose owner is the body being asked is ignored (`RadiantAt(p, ignore: owner)`). Without this the hero holding a lit torch would burn after a few seconds (found in review). Found by reasoning, tested.
- **Heat exposure on bodies.** A `ChemistryBody` gets `Heat` (0 to 1, how close to igniting). `ChemistrySim.Expose(body, exposure, dt)` is another way an element acts from outside (like `ApplyToBody`):
  1. Exposure first dries the body: `Wet` falls by `exposure * dryBoost` extra per second.
  2. Only when the body is dry does `Heat` rise by `exposure * dt / ignitionHeat`. A wet body does not heat.
  3. Below a small exposure `Heat` cools at a set rate.
  4. At `Heat >= 1` the body ignites with the heat-ignition element (fire), exactly as `ApplyToBody("fire")` does: the same `BodyBurningChanged` event and burn timer.
  Rule 1 stays true: the ignition needs an `ignite` rule from that element on the body's material (its chance is not used).
- **`HeatSystem` drives it** after rebuilding the field: for each chemistry body in the simulation, `Expose(b, field.RadiantAt(b.Position, owner: b.Tag), dt)`. No circular dependency: the sim does not read the field.
- **Wetness owned by the game.** `ChemistryBody.WetManaged` (default false): when true the simulation does not drain `Wet`; the owner sets it. The hero keeps his per-part wetness (it drives the per-part tint) and writes the average into his body each frame. "Dry" means all parts dry, so the clothes are dry.
- **Data:** material `ignitionHeat` (full-exposure seconds for a dry body to ignite; 0 or absent means not heat-ignitable) and `dryBoost`; a `cloth` material in the demo (flammable, burnTicks, burnsInto ash) with an `ignite` rule from fire and a `wet` rule from water. Wood is left without `ignitionHeat`, so the crates near the campfire do not start burning by themselves in this version (they still can from contact with fire). Validation: new DEF codes for radiant, ignitionHeat and dryBoost.
- **The game decides what burning means.** The engine raises `BodyBurningChanged` and sets `IsBurning`; the Hero World shows a fire emitter on the hero, a message, an Osmosis flag `burning`, and puts him out in water (`ApplyToBody("water")` when he is in deep enough water, using the existing water-extinguishes-fire rule). No damage or death logic in the engine.
- **Hero drying** switches from `HeatAt` to `RadiantAt` per part, with the same ten-times maximum, so the torch and burning grass dry him too and the 3 unit hard-code goes away.

### 4C.3 Tests
- Radiant heat falls with distance, is zero beyond R and with no data, saturates below 1, is 3D (more above the fire than far to the side at equal distance), and ignores an owner's own source.
- A wet body dries faster the closer it is; a wet body does not heat; a dry body ignites after about `ignitionHeat` seconds at full exposure, later at half, never at the edge of the radius; `Heat` cools when exposure stops.
- Ignition needs an `ignite` rule and `ignitionHeat`; a material without them never heat-ignites; water extinguishes and a managed `Wet` is not drained by the sim.
- Burning cells count as heat; the torch held by its owner does not burn him; the field and ignition are deterministic; no allocation after warm-up; existing tests and demos unchanged with no radiant data.

### 4C.4 Hero World demo (after approval and build)
Stand by the campfire: steam, and the status line shows exposure, heat and wetness. Soak him in the stream, dry him by the fire (faster closer), keep standing there and he catches fire; walk into the water and he is put out. A held torch does not set him alight.

### 4C.5 Owner decisions (2026-12-05) and what they add
1. **Do not kill him.** Burning is an effect and a flag. No damage in the engine or the demo.
2. **A pat-down animation at the level the fire reaches.** This needs the engine to know how high the fire reaches, which the first design did not have. See 4C.6.
3. **He must stay free to move while burning** and be able to walk into the stream to put the fire out. So the pat-down is an arm (and a little spine) animation that never locks the controls, and water extinguishes through the existing water-extinguishes-fire rule.
4. Crates stay as they are (no heat ignition for wood), and burnt-out clothes are a message and a flag (my defaults, not contradicted).

### 4C.6 Fire level and the pat-down
- **`ChemistryBody.Height`** (0 means a point or ball, as today): a standing body with `Position` at its centre. **`FireLevel`** (0 at the feet to 1 at the head) is how high the flames reach.
- **Where the fire starts.** `HeatSystem` samples the radiant heat at four heights up the body (a tenth, a third, three fifths and four fifths of the height) and passes them to `Expose`. Ignition is driven by the strongest sample; the starting `FireLevel` is the sample where the heat is strongest (found by running it: taking the highest warm sample started the flames at his head, because the radiant radius is wide), so a fire pit at his feet starts the flames low and one above him starts them higher.
- **Flames climb.** While a body burns, `FireLevel` rises at `fireClimb` per second up to 1 (set on the simulation, default 0.08, data later), so a burn that starts at the shins works up the body. Extinguishing resets it.
- **`PatDown`** (in `Animation`, no chemistry dependency): given a level, a weight and a clock it drives both hands to the side of the body at that height, alternating a short slap up and down, with the two-bone arm solver; for a low level the spine bends forward in proportion (a tenth of the height needs a deep bend, the chest none), and for a high level the hands go to the shoulders and chest (never above the chest). It eases in and out with `Weight`, is exactly nothing at weight 0 (walking untouched), and leaves a hand alone if it holds something (a torch stays in the hand, the other hand pats).
- **No control lock.** The animation is a layer over the arms and spine only. He keeps walking, running and can enter the water; he can still pat while walking. Swimming and sitting suppress it (it would fight their poses).
- **Does patting put the fire out?** Not in this version: that is a gameplay decision (the animation only shows it). The flag `patting` is raised so a game rule could use it.
- **Fire visuals:** one fire emitter on the hero, moved to the fire level and sized by it, removed when he is put out.
- **Water:** in water deeper than his knees `ApplyToBody("water")` runs each frame: it wets him and extinguishes (rule 2). His per-part wetness already rises in water, so he does not re-ignite while wet.
- **Tests added:** exposure samples set the starting level (legs for a low fire); the level climbs and is capped; extinguishing resets it; `PatDown` at weight 0 leaves a pose unchanged, at weight 1 puts the hand at the level (within a tolerance, the hand is within reach and the hand holding an item is untouched), a low level bends the spine and a high one does not, and it is deterministic.

### 4C.6a Version 1 as built (notes)
- Built: `RadiantEntry` and `ElementDef.Radiant*` (DEF044, DEF045), material `ignitionHeat` and `dryBoost` (DEF046, DEF047), `HeatField.RadiantAt` with merged coarse points and owned sources, `PointHeat.Owner`, `ChemistryBody.Height`, `Heat`, `Exposure`, `FireLevel`, `WetManaged`, `ChemistrySim.Expose`, `HeatSystem.ExposeBodies`, `PatDown`. Tests in `RadiantHeatTests.cs`.
- Hero World: the hero is a cloth chemistry body (`NewHeroBody`, `SyncHero`); his per-part wetness dries by `RadiantAt` (any fire, faster the closer); the demo `HeatAt` function is gone; a fire emitter follows the flames up his body; the stream (water deeper than 0.5) puts him out; flags `burning` and `patting`; status line. The pat-down never locks the controls, and a hand that holds an item is left alone (one-handed items in the right hand, heavy items both).
- Headless result (soaked, standing 0.8 units from the campfire, exposure 0.7): dry in about 10 s, heat reaches 1 about 10 s later, ignites with the flames at about 40 percent of his height, climbing 8 percent a second, burns about 10 s, then the clothes are burnt out (`Burnt`).
- Found while running it: taking the highest warm sample as the starting level put the flames at his head (the radius is wide). It is now the strongest sample.
- Not built: patting does not put the fire out (a game decision), crates do not heat-ignite, no damage.

### 4B.x Turbulence (added after the first demo)
The first updraft was smooth, so a scrap rose until the plume faded and then hovered where its fall speed matched the air. The plume now has an optional `turbulence` (fraction of speed, default 0, 0.5 in the demo): `AirField.Gust` is a deterministic swirl (sums of sines in position and `AirField.Time`, set from the sim tick by `HeatSystem`), scaled by how much plume is at the point. The stirred region reaches half as high again as the updraft, so at the top the vertical gusts let scraps down and the sideways ones carry them out. Tests: steady when 0, deterministic, calm away from the fire, a smooth plume hovers and a stirred one lets the scrap down, no allocation, DEF048.

### 4C.7 Open questions (answered by the owner above)
Resolved: no consequences beyond effect and flag; crates unchanged; burnt-out is a message and a flag.

## 4A. Surface grip and slipping (revised after review)

Owner's requirement: careful walking down wet stairs should rarely slip; running down them should. There is a speed at which grip runs out. Stairs are made of a material with a dry friction, water lowers it, soap lowers it further.

### 4A.1 Split of responsibility
- **Engine:** friction as data, how wet and soap change it, a grip query per cell, a slip-speed query, and a `Slipped` event with the numbers.
- **Game:** what a slip means (stumble, fall, damage, nothing). The engine never decides it.

### 4A.2 Layering (found in review)
`Animation` must not depend on `Chemistry`, and the harness has no chemistry at all. So the hero reads grip through a small interface in `Animation`, like `IGroundProbe`:

- `IGripProbe.TryGrip(x, z, surfaceY, out float mu)` returns the friction under a point. A flat, dry default returns the material default (or "no data", so nothing changes).
- `ChemistryGripProbe` (in `Chemistry`, wraps `VoxelWorld` and `ChemistrySim`) is the real one. It maps the surface height to the voxel cell below it, reads the material's `friction`, then applies wet and slick. The harness gets a fake with a wet flag per step.
- `GroundHit` is not changed. Grip is a separate probe, so no existing probe or test is touched.

### 4A.3 Data
- `MaterialDef.friction` (new, optional; stone about 0.6, wood 0.8, ice-like 0.1). Absent means "no data": no slip logic runs, current behaviour is identical.
- Water: the existing `Wet` byte. Per-material `slipWet` (fraction of friction lost at full wet; wet stone is slicker than wet grass).
- Soap is not a `Wet`. `Cell` has one wet byte and one accelerant byte whose factor means "ignition chance", so neither can hold it (found in review). New state in the sparse layer: `Slick` (0..255) and `SlickFactor` (grip multiplier at full coat), set by a new effect `slick` on a rule (element `soap` on a material), the same pattern as `soak`. It dries on its own, much slower than water, and can be set to never dry. `CoatingChanged` also reports it, so a visual layer can tint it. Validation: a `slick` rule must target a material, and its factor must be below 1 (CHEM007, CHEM008).
- Grip at a cell: `mu = friction * (1 - slipWet * wet/255) * lerp(1, SlickFactor, slick/255)`. Water and soap combine by multiplying, so soapy water is slipperier than either.
- Package override: a stairs package may carry `friction` in `params` for a one-off staircase. Order of precedence: package override, then material. Material is the default, because the same stone should behave the same everywhere.

### 4A.4 The slip model (and what is left out of version 1)
- It is evaluated once per footfall at touchdown, not every frame. The foot lands where the `LandingPredictor` says, and a slip starts at heel strike, so one check per step is both cheaper and more faithful. Only the landing foot counts, not the worst of both.
- Needed grip: `needed = base + kSpeed * v + kTurn * turnRate * v + slope`, where `v` is the ground speed along the path in units per second (the real speed, after the pacer and stairs factors), `turnRate` is the heading change rate, and `slope` is positive going down and negative going up. This is a first version with every constant in package params, tuned by feel. Slip when `needed > mu`.
- Slope and direction come from the ground probe at the landing point (height difference over the stride), not from `TerrainGrade`, which is only used with the optional stepping solver (L) and so cannot be a dependency of the default feet.
- `SlipMonitor` (new, in `Animation`) holds the state: raises `Slipped(cell, speed, needed, mu, descending)` once per episode, with a cooldown and hysteresis so it cannot fire every step while grip stays low.
- Version 1 has no visible slide. The hero's feet are planted by a sink-only planter on the standard feet, so a sliding foot is a new behaviour that could regress walking, and a kinematic hero has nothing for a slip to do until the game decides. Version 1 delivers: data, queries, the monitor and the event, all unit-tested in the harness. A visible skid and the warning band come as a separate step, judged by eye, once the numbers are right.

### 4A.5 Physics bodies (deferred)
BEPU calls `ConfigureContactManifold` on worker threads. Reading `ChemistrySim` there while the simulation steps on the main thread is a data race (found in review), and the manifold has no cheap cell lookup anyway. If it is ever built: the main thread writes a per-body friction multiplier into a plain array before the physics step, and the callback reads only that array. Not part of this work.

### 4A.6 Tests
- Grip falls with wet, falls again with soap, soap outlasts water, and grip with no friction data is "no data".
- Water and soap multiply; precedence is package, then material.
- Slip speed is lower going down than up, and lower wet than dry.
- Harness: walking dry stairs, and walking wet stairs slowly, never raises `Slipped`; running down wet stairs does, at a speed within a tolerance of the computed one; `Slipped` fires once per episode.
- Defs: new validation codes; existing definition files load unchanged.
- Dry flat ground and all existing tests unchanged.

### 4A.7 Integration checklist
- `ChemistryBody`: `Slick` and `SlickFactor`, same as a cell (see 4A.8).
- `MaterialDef` and the defs loader: one new optional field.
- `ChemistrySim`: one new pair of `Cell` fields, one effect, one validation rule, `StateHash` includes them.
- `Animation`: `IGripProbe`, `SlipMonitor`. The Hero World wires them up; flags and package params are data.
- No change to feet, pacer, `TerrainGrade`, `GroundHit` or physics.

### 4A.8 Hands and held objects (owner's addition)
A wet stone is harder to pick up than a dry one, and a soapy stone harder still. This is the same rule as feet: grip needed against grip available.

- **One grip value per thing.** `ChemistryBody` already has `Wet` and a `Material`. It gets `Slick` and `SlickFactor` like a voxel cell, so `mu = friction * (1 - slipWet * wet/255) * lerp(1, SlickFactor, slick/255)` is the same function for a floor cell and for a held object. `IGripProbe` gets a second method, `GripOf(body)`, so the pick-up code never touches chemistry directly.
- **Needed grip for a held object:** `needed = base + kWeight * mass + kMotion * handAcceleration`. Heavy objects, and carrying one while running or turning (see the blended pick-up while walking), need more grip. Holding still needs the least.
- **What the engine reports, not what it does.** Two numbers go to the game: the grip margin (`mu - needed`, which can be negative) and a `Dropped`/`SlippedFromGrasp` event on the same once-per-episode monitor as foot slips. Whether a low margin makes the reach slower, makes the pick-up fail, or makes the item fall out of the hand later is the pick-up feature's decision. Nothing happens in the engine unless the game uses it.
- **Fit with the pick-up design.** It belongs in the blended pick-up design (already queued), as an input to the hand phase: a slick item could lengthen the grasp, and carrying it fast could risk a drop. It must not be a patch on the current stop-to-pick-up code. Build it after that design is reviewed; version 1 of grip (feet) does not depend on it.
- **Tests:** a wet body has lower grip than a dry one, soapy lower again; the same body needs more grip while moving than at rest; heavier needs more; the event fires once per episode.

### 4A.9 Version 1 as built (notes)
- Built: `MaterialDef.friction` and `slipWet`, the `slick` effect and `Slick` cell state, `ChemistryGripProbe`, `IGripProbe`, `SlipModel`, `SlipMonitor`, `FootfallDetector`, `StairsSpec` slip keys, demo data (friction on stone, wood, dirt, grass; `soap` element and rules) and the Hero World wiring (`--wet-stairs`, `--soap-stairs`, `--speed`). Tests in `SurfaceGripTests.cs`.
- **Found while wiring: a surface film.** The demo's stairs are stone with absorbency 0, and chemistry never wetted a material that holds no liquid, so those stairs could not get wet. Rule now: a material with absorbency 0 but friction data gets a full-level film when water acts on it (stone gets wet and slippery; a material with no friction data is unchanged). It dries on the normal wet clock, which is 5 seconds by default.
- **The footfall check uses the landing foot's ankle position,** not the root, so the grip is read from the step the foot is on.
- **The demo has no run,** only a walk at 2.4. `--speed` multiplies it for testing. On the demo stairs: dry never slips (even at 2.5 times), wet slips only at about 2.2 times walking speed, soap slips going down at a plain walk. A Shift to run would need the walk clip to follow the speed, so it is a separate decision.
- **Fixed (owner approved): the drying durations.** `Wet`, `Fuel`, `Slick` and body wetness all drain through one helper that rounds the fractional drop up now and then from the step's own random stream, so `WetSteps` and `SoakSteps` mean what they say (before, wet dried in about 128 steps instead of 150 and the accelerant in 255 instead of 1200). Tests pin both within 5 percent, and fail on the old code.
- **Running (added for testing, `RunPosture`).** Shift runs in the Hero World (`--run` holds it). It is a jog made from the walk, not a new gait: the walk clip plays 1.8 times faster and the ground speed rises by the same factor, so the planted foot still stands still (the stride keeps its length, the cadence rises), with a forward spine lean (0.14 rad) and bent elbows (55 degrees, left alone when a held item poses the arms). It eases in over 0.35 s and is exactly nothing when off, which a test pins. A true run (a flight phase, its own clip and foot contacts, gait switching by speed) is a separate animation project and is not started. Running is refused while sitting, burdened, picking up or wading deep.
- **Turn cap.** The model caps how much turning asks for grip (`slipMaxTurn`, 3 rad/s), because the demo snaps the heading round at about 9 rad/s and every turn would otherwise slip.
- Demo results with Shift: wet stairs going down slip at a run and not at a walk; soap slips at a run and a walk; dry stairs never slip.
- Still to do from 4A: the visible skid and warning band, the blended-pick-up held-object grip (4A.8), and the per-body physics friction (4A.5).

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
2. Updraft (4B): most visible effect, needs one light demo body (a leaf or a glider).
3. Impact sparks (3): small, needs the static-terrain decision.
4. Electricity (5): largest. Wanted for engine completeness, since other games may need it; nothing else depends on it. Design review again before code.

Each step: its own test file, package params, and a harness or demo check; the existing tests must stay green.

## 8. Decisions so far

1. Electricity: for engine completeness, last in the order.
2. Wet stairs: friction and slip speed are engine data and queries; the consequence of a slip is the game's decision.
3. Order: grip, updraft, sparks, electricity.

## 9. Still open

1. First-version constants for the slip model in 4A.4 (tune by feel in the demo).
2. Whether the slip warning band should be visible to the player, decided when the skid is built (after version 1).
3. How impacts against static terrain are detected (section 3).
