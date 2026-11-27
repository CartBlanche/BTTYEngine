# Design: the approach pacer (first landing on stairs)

Status: DESIGN FOR REVIEW. No code has been written for it. Written 2026-11-27 under the standing rule "architecture first, no patches"
(see `EnginePlan_Master.md`, "Standing rule for new features").

## 1. What the owner wants

Walking onto stairs, the first foot that lands on the stairs should land well, and the rest of the flight then looks right.

* Going **down**: the foot comes to the lower step toes first, and the toes land closest to the **far edge** of the step being stepped onto
  (owner clarification, 2026-11-27). The toes-first pitch is already ported (`FootPitch`, `ToesFirstLanding`) and the owner finds it clearly
  more realistic; this design is about *where* that first foot lands.
* Going **up**: the first foot lands wholly on the first tread (forefoot first; the heel is not asked to touch while moving).
* The owner's observation, which the measurements support: if the first step is placed correctly the following steps usually follow.
  The exception is approaching and climbing at an angle to the stairs' axis.
* The hero is never steered or pulled to a mark (owner decision, 2026-11-26). Any adjustment is to the length of the last step or two.
* It must work with the **old (standard) feet**, which are the default again. It must not change flat-ground walking at all.

Non-goals: the stepping solver (`FootStepSolver`, opt-in under L, not touched), stairs speed and lean (`TerrainGrade`, only used under L today),
the stop pose, placing every foot individually, the child on 0.5 risers (beyond its reach; a separate gait problem), the blended pick-up.

## 2. How things work today (facts, checked in the code)

* **Standard mode** (`_footLock` false): `PlantFeet` only fixes feet that are below the ground (sink-only: feet below the surface are raised by IK and the
  body is lowered by the largest sink). `ToesFirstLanding` then pitches a landing foot toes-down on a descent. The walk layer's `TimeScale` is **1**
  (`Program.cs`, the line that sets `actor.Walk.TimeScale`): the clip plays at its natural rate whatever the speed. The generated walk clip's natural
  speed is 2.4 units/s, which is the demo's speed, so on the flat the planted foot is still; wading and carrying skate (existing behaviour).
* **The walk clip**: cycle 0.89 s, contacts authored (each foot planted 50 percent), `ClipContacts` gives `Planted`, `SecondsToPlanted`,
  `SecondsSincePlanted`, `CycleSeconds`, `NaturalSpeed`. Stride per step at 2.4 units/s is about 1.07 units.
* **Demo stairs**: risers 0.5, treads 1.0, two steps then a plateau. Voxel surfaces are offset by 0.25 (a surface reads 3.25, not 3.0), which is why
  everything is expressed relative to the probe, never as absolute heights.
* **What the stepping solver learned** (harness sweeps, adult, 0.5 x 1.0):
  * Stepping onto stairs from a start offset of 0 to 1.1 gives a clean and a messy window that repeat with a period equal to the tread depth. The phase
    of the walk cycle when the first riser arrives decides how clean the whole flight is.
  * Nudging the clip rate by at most 25 percent on the approach, so the first landing falls at a chosen mark, made every offset clean going up
    (touchdown error under 1 cm) and the later steps followed without help.
  * Per-step snapping was a patch for the *angled* case (a tread is 1/cos(angle) deep along the heading, so the stride no longer matches it).
* `FootStepSolver.UpdateApproach` holds this logic today, inside a 600-line solver, fed by solver-private state (the swing foot's predicted landing). It cannot be
  used from the standard feet. That is the architectural problem to fix: the idea is good, its home is wrong.

## 3. Architecture

Three small engine pieces, each doing one thing, each testable alone, none knowing about the Hero World.

```
 IGroundProbe ──► StairsAhead ──► EdgeInfo ─────────────┐
                                                        ▼
 clip + contacts + root + velocity ──► LandingPredictor ──► FootLanding ──► ApproachPacer ──► RateScale
                                                                             ▲
                                         StairsSpec (package params) ────────┘
```

### 3.1 `StairsAhead` (pure function over an `IGroundProbe`)

Finds what is ahead on the flat: the first height change along the heading.

* Input: probe, a point (the hips' ground position), heading, search range (default 3.0 units), minimum step height (0.15, the same as `TerrainGrade`).
* Output `EdgeInfo`: `Found`, `Distance` to the edge along the heading, `Rise` (signed: positive up, negative down), `TreadDepth` (the distance to the *next*
  height change, or unknown on a plateau), `Normal` (the horizontal direction the edge faces, found by probing sideways, so an angled edge is known) and
  `Angle` between the heading and the normal.
* Rules: only reports an edge when the ground between the point and the edge is level (the flat before the stairs). Standing on a tread it reports the next riser (the ground
  ahead is level up to it), so the pacer, not the finder, decides it is no longer approaching (state `Settling`, section 5); the cadence option (3.4) uses `TreadDepth`. It never mutates anything.
* Overlap with `TerrainGrade` (which also looks ahead): they stay separate for now. `TerrainGrade` answers "what is the slope and am I on stairs" for
  speed and lean; `StairsAhead` answers "where exactly is the first edge". Both can share a scan helper later; merging them now would mean touching the
  solver-path code, which this design does not.

### 3.2 `LandingPredictor` (reusable service)

Answers "where will each foot next touch down, and when?" without a solver.

* Input: rig, walk clip, `ClipContacts`, current clip time and rate, root matrix, ground velocity.
* Method: sample the clip at the next touchdown, take the ankle where the clip puts it, and carry the body there at its ground velocity. (The solver
  measured the ankle against the hips; that is only needed when something else moves the hips horizontally, which neither foot system does.) Output per foot: seconds until touchdown, predicted ankle position (world xz), `Planted` now.
* Why a shared service: three consumers need it. The pacer (this design); `ToesFirstLanding` (which approximates a landing with `ankle + velocity * time`
  today, and would become more accurate); and the blended pick-up (where the hand and the feet both need "where will I be" answers). It is the piece that
  makes the next features not need another private copy.

### 3.3 `ApproachPacer` (stateful, small)

Owns exactly one output: `RateScale`, a multiplier on the walk clip's playback rate, plus `Weight` (0 to 1) for diagnostics.

* Each frame: if there is a stairs edge ahead (`EdgeInfo.Found`), the hero is walking (`CycleSeconds > 0.1`, speed above 0.3), and the nearest landing
  that will meet the edge can be predicted, compute the nudge that puts that landing on the **mark**, smooth it, clamp it. Otherwise ease back to 1.
* The mark (where the first landing should be), from `StairsSpec` and the measured geometry, in terms of the foot's **toe tip along the tread**, so it is
  correct for any tread depth and any foot size:
  * Down: the toe tip lands `entryMargin` (default 0.08 units, about 5 cm at human scale) before the **far edge** of the lower step:
    `ankle = nearEdge + treadDepth - toeLength - entryMargin`. Owner clarification A. If the depth is unknown (a drop onto open ground), fall back to the
    old fixed mark.
  * Up: the foot wholly on the first tread, at `entryFootFraction` of the free run (default 0.5, centred; the heel clear of the riser by a small margin).
* Rate nudge: the playback rate changes smoothly (half-life 0.12 s, the value the solver settled on) by at most `approachMaxScale`. The solver used 25 percent
  as a ceiling and it was usually far less; the default here is 15 percent until the owner has seen it (open question 1).
* Fades with angle: `Weight = 1` square on, falling to 0 between `angleFadeStart` (20 degrees) and `angleFadeEnd` (50 degrees). Beyond that the pacer is silent
  and the clip plays as today. It never fights an oblique approach.
* Silent when: no edge, edge too far (outside the lookahead), the hero is stopped or very slow, picking up or putting down, sitting, or the clip has no cycle.
* No side effects. It does not move the hero, touch the pose, or read the feet. It reads the probe, the predictor, the velocity, the spec.

### 3.4 Cadence on the flight (optional, second step)

On a long flight the stride (1.07) and the tread (1.0) differ, so a foot drifts 0.07 a step. If the owner sees drift on longer stairs, the same pacer can run
in a second mode: once on the stairs, set the step period so the stride equals the tread depth along the heading:
`rate = speed * (cycle / 2) / (treadDepth / cos(angle))`. This is one number, continuous, no per-step logic, and it adapts to angle by itself up to about
45 degrees (a 70 degree approach asks for a 2.9 unit stride, which is not natural, so the mode is limited to a stride ratio of 0.75 to 1.35 and goes silent
outside it). It is specified here so the structure leaves room for it, but it is **not built in the first pass**: the demo's stairs are two steps.

## 4. Integration (the contract, and what does not change)

* One new field on the actor, `ApproachPacer Pacer`. One call per frame, in `UpdateDemo`, before the walk `TimeScale` is set:
  `pacer.Update(dt, probe, hipsGroundPos, heading, rootVelocity, clipTime, rate)`.
* One changed expression: `Walk.TimeScale = baseRate * pacer.RateScale` (where `baseRate` is today's value: 1 in standard mode, the speed-matched
  value under L). Under L the solver keeps its own `RateScale`; the two must not both apply, so under L the pacer is bypassed (the solver's approach adjust
  stays as is until the pacer has proven itself, then the solver can be changed to *use* the pacer, which deletes the duplicate; not in this change).
* `ToesFirstLanding` reads `_walk.TimeScale` for its timing; because the pacer is applied before it, the two stay consistent without any new coupling.
* `PlantFeet` (sink-only) is untouched. `FootStepSolver` is untouched. `TerrainGrade` is untouched. Flat ground: `RateScale` is exactly 1, so every flat
  number is unchanged (a test asserts the reports are identical).
* Data: `StairsSpec` gains `entryMargin`, `entryFootFraction`, `approachRange`, `angleFadeStart`, `angleFadeEnd` (plus the existing `approachMaxScale`);
  the stairs package carries them; missing keys use defaults. The existing `entryMarkUp` and `entryMarkDown` keys are in the solver's terms (ankle past the
  edge), so they stay for the solver and the pacer does not read them.
* The put-down, the pick-up and the stop pose never see the pacer.

## 5. States and failure cases

States: `Off` (no stairs ahead), `Approaching` (edge ahead, nudging), `Settling` (the first landing is done; ease back to 1 over the half-life).

| Case | Behaviour |
|---|---|
| Walks past the stairs, not at them | the edge is not along the heading or the angle weight is 0; stays 1 |
| Stops before the stairs | speed gate; eases to 1 |
| Turns or zigzags on the approach | the edge and weight are recomputed every frame; the smoothing hides changes; no state is carried that can be wrong for long |
| Wading, carrying, picking up | the prediction uses the real velocity; with pick-up or put-down active, the pacer is silent |
| Two staircases or a landing | only the nearest edge on a level run is used; after the first landing it is `Settling` |
| Edge where the probe is unreliable (a hole, an item) | `Found` requires a consistent height on both sides; otherwise silent |
| Child rig (the 0.5 riser is beyond its reach) | the pacer still places the first landing; the reach problem is separate and unchanged |
| Landing cannot be predicted (clip has no contacts) | silent |

## 6. How it will be tested and judged

* **Pure unit tests**: `StairsAhead` on `StairProfile` up and down at several angles (distance, rise, tread depth, normal, angle), flat ground (not found),
  a ramp (not found); `LandingPredictor` against the harness (the predicted touchdown matches where the foot actually lands within 2 cm and 1 frame);
  `ApproachPacer` fades with angle, clamps, is 1 with no edge, and is continuous (bounded rate of change).
* **Harness measurement with the old feet** (`SinkOnlyFootPlanter` is in the harness): for start offsets 0 to 1.1 and angles 0, 20, 45, going up and down,
  measure the first landing's toe-tip position against the far edge (down) and the foot being wholly on the tread (up), with and without the pacer. The
  acceptance numbers are set after the first run, but the shape is: down, toe tip within 5 cm of the mark, at every offset; up, the foot wholly on the
  tread at every offset; flat-ground reports bit-identical.
* **In the Hero World**: a scripted run (`--at x,z --walk dx,dz`, the existing flags) prints the first landing against the edge in the trace, so there
  is a number as well as a look; then a build for the owner to judge **by eye**, which is the real test, going up and down, square on and at an angle.
  The harness result alone does not count (the lesson of the stepping solver).
* **Regression**: all existing tests; flat-walk numbers unchanged; the L (stepping) mode behaves as before.

## 7. Risks and open questions

1. **How much rate change is acceptable?** A nudge of 15 percent in the last step or two should read as someone adjusting their stride, but a visible speed-up
   before the stairs would be a regression of feel. Proposed default 15 percent; the owner decides after seeing it. (Smaller means fewer offsets are fully
   corrected; the remaining ones fall back to what the old feet do today.)
2. **The toe margin**: 0.08 units (about 5 cm human scale) before the far edge. A different feel (toes right at the edge, or a ball-of-foot target) is a data
   change, not a code change.
3. **Old feet and skating**: with the clip at a rate other than the speed-matched one, the planted foot slides a little in standard mode. Nudges are small
   and short, so this should not be noticeable, but it is a visible artefact to look for.
4. **Angled stairs**: the pacer fades out. Whether feet on nosings at an angle then need a light correction is decided by looking at it, not assumed.
5. **Longer flights**: the cadence mode (3.4) is the plan if drift shows. The demo's two steps will not show it.
6. **Duplicate logic until the solver is converted**: `FootStepSolver.UpdateApproach` and the pacer do the same job for the two modes. Accepted for now to
   avoid touching the solver; the follow-up is to make the solver call the pacer and delete its copy.

## 8. Build order, with decision points

1. `StairsAhead` and `LandingPredictor`, with their tests. (No behaviour change anywhere.)
2. `ApproachPacer` and `StairsSpec` keys, with unit tests and the harness measurement against the old feet. **Review the numbers together.**
3. Wire into the Hero World (standard mode), add the trace line, build. **Owner judges by eye.** Tune the data, not the code.
4. Only if wanted: cadence mode (3.4); an oblique correction; converting the solver to use the pacer and the predictor.

Each step ends in a state where the project builds, tests pass and the old behaviour is unchanged unless a step says otherwise.

## 9. Step 1 built (2026-11-27)

`StairsAhead` and `LandingPredictor` are in `BTTYEngine/Animation` with tests in `ApproachTests.cs`; nothing in the game uses them yet, so no behaviour changed.

* `StairsAhead.Find(probe, from, heading, range = 4)`: edge distance, rise, tread depth (square to the edge), and the angle off square. Tested on level ground, ramps (no edge),
  beyond the range, walking away, up and down square on, and at 20, 45, 60 and -30 degrees (distance within 6 cm of 3 / cos(angle), angle within 0.05 radians, tread depth
  within 0.1 of the true 1.0). The range is along the heading, so an angled approach needs a longer range (45 degrees puts a 3 unit edge at 4.2).
* `LandingPredictor.Predict(left, root, clipTime, rate, velocity)`: over 32 predictions (both feet, all phases of the cycle) the worst position error is 0.2 cm and the worst
  time error 3 ms.

## 10. Steps 2 and 3 built (2026-11-27)

`ApproachPacer`, the `StairsSpec` keys (`pacerMaxScale`, `entryMargin`, `entryFootFraction`, `angleFadeStart`, `angleFadeEnd`, `approachRange`, on the stairs package) and the Hero World wiring
(standard feet only: the walk layer's time scale is multiplied by `Pacer.RateScale`; under L the stepping solver keeps its own) are in, with the pacer reset while picking up, putting down, sitting or
stopped. The probe is asked for a window of 3 units above and below the walker (a voxel world scans a column between them, so an unbounded window is slow).

**Harness result against the old feet** (`ApproachTests`, adult, 0.5 x 1.0 stairs, first riser from 3.0 to 4.1 in steps of 0.1, square on; the mark is 5 cm, in human-scale centimetres):

| | without the pacer | with the pacer |
|---|---|---|
| Down: toe tip short of the far edge | from -29 (a foot past the far edge) to +29 | 2.7 to 7.0 at every offset |
| Up: the smaller of heel past the edge and toe short of the far edge | from -25 (the foot hanging off a nosing) to +15 | 12.7 to 15.8 at every offset (wholly on the tread) |
| Largest rate change | none | 15 percent (the cap) at some offsets, usually well under |

Off square: the largest rate change is 14.7 percent at 0 degrees, 13.9 at 20, 7.5 at 35 and 0.0 at 50 and 70. On level ground the pacer changes nothing and the reports are identical to the
old feet's, to the printed digit. 473 tests pass.

Not yet seen: the owner's judgement by eye (step 3's decision point), and the demo trace of the first landing against the edge: the headless demo does not advance frames while the screen is locked
(the sandbox run stalled after frame 0 with the pacer bypassed too), so that has to be done with the owner at the machine.

## 11. Angles (owner idea, 2026-11-27: at an angle the distance is longer, so lengthen the step with the angle)

The idea is right and is the geometry of the cadence lock (3.4): the depth of a step along the heading is the square depth over cos(angle), so the stride that puts one foot on each step is
the natural stride over cos(angle). Two things in the first pacer did not follow it, and are fixed:

1. The mark used the square depth; it now uses the depth along the heading (`TreadDepth / cos(angle)`).
2. The edge distance was the body centre's; the edge is diagonal, so each foot is nearer or further by its sideways offset times tan(angle). Each landing now compares against the edge at its own
   foot's side.

With those, and the fade moved to 40 to 70 degrees (it was 20 to 50 and halved the correction at 35 degrees), the first landing at 0, 20, 35 and -35 degrees: down, the toe tip 1 to 7 cm short of
the far edge (aim 5); up, wholly on the tread, at every start offset, within the 15 percent cap. At 45 degrees the cap is not enough for every offset (down still ranges from -11 to 34 cm; 25 percent
fixes the up case and not the down): the stride it asks for is 32 percent longer than the clip makes, and a longer stride from a slower rate makes the old feet slide. So the practical limit of
"lengthen the step" is about 35 to 40 degrees; beyond that the plan stays: let the old behaviour show, and decide by eye whether an oblique correction (moving a landing off a nosing) is wanted.
