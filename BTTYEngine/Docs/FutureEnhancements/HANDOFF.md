# Handoff: where the work stands

Read this first in a new session. **Keep it current: update it at the end of every build step, before the session is cleared.** Last updated 2026-12-08.

## Where we are

- Branch `feature/engine-enhancements-plan`. **Do not merge into `main`** until the trailer is finished (owner decision; single changes go there only when the owner asks).
- Goal now: the voxel trailer, [Goal_VoxelTrailer.md](./Goal_VoxelTrailer.md). Scripted decisions, simulated consequences.
- Current work: [Design_BottleSlice.md](./Design_BottleSlice.md). **B1 to B4 and P1 (`Demos/BottleDemo`, plaza design section 10) are committed, not pushed.** On 2026-12-08 the owner tried `BottleDemo` and said everything works well. **B5 is committed, not pushed** (strikes data shared with the blast, stun, shattering). **B6 is committed, not pushed** (`Tools/check-bottle-scene.sh` for the repeat check). **The bottle slice is complete.** Now: the rest of beat 9, [Design_HumanShield.md](./Design_HumanShield.md): the left/right fix and S1 (standing hold) are **committed, not pushed**; the owner judged S1 good. Enemy interactions as packages (design section 11) are **committed, not pushed**; the owner tried them. **S2 (moving with the shield) is committed, not pushed**; the owner tried it. **S3 (arrow) is committed, not pushed**; the owner tried it (very good). **S4 (archer with a bow package, `arrow` strike, the captive dies, dragged feet) is committed, not pushed**; the owner tried it. **S5 (the whole beat scripted, ending inside a store; the hero carries an unused bow; over-the-shoulder camera) is committed, not pushed**; the owner tried it and called the slice done (2026-12-08). **Beat 9 is complete.** Then `ThirdPersonCamera` was added to VoxelShooter as camera 5, following the ship, with frame rate independent smoothing. At the owner's request it and the 3.8.6.21-CartBlanche package change were **committed to local `main`** (c92a09e, b3c8b8e), and `main` was merged back into this branch (ec1f29e); nothing pushed. The owner releases the game from `main`; only the Desktop build was checked there. The first use hitch is fixed with `PhysicsWarmup` (EnginePlan_Master): **committed, not pushed**; the owner tried it. Next after that is not yet decided. The camera redesign is decided but not designed (EnginePlan_Master, TODOs). Plaza polish waits until all beats work. The owner decided to stay with current voxel sizes and refine later.
- Open questions to the owner (section 11 of that design). Question 3 was taken as proposed when B1 was built. On 2026-12-08 the owner also decided: waist-high items are grabbed at a run without crouching; a bottle hit stuns briefly and the enemy stays up; ragdolls are still wanted (Design_BottleSlice section 1a). Question 2 was answered the same day: the bottle shatters. Question 4 remains:
  1. Knocked out enemy stays down for this slice? (recommended yes)
  2. Bottle shatters on impact? **Yes.**
  3. Game pad: X pick up, right trigger throw, right stick aim?
  4. New `BottleDemo`, with moving pick-up and throw also in Hero World?

## Slice progress

| Step | State |
|---|---|
| B1 controller and input | Committed 2026-12-08 (74b156e) |
| B2 pick up on the move | Committed; owner happy in BottleDemo |
| B3 throw on the move | Committed; owner happy with arc, step and either hand in BottleDemo |
| B4 joints and ragdoll | Committed; owner tried the knock-down, it works |
| B5 bottle, hit, response | Committed; owner says it works really well and looks good |
| B6 timeline and scripted scene | Committed; owner: good for now, a great start, not aiming for shot for shot |

## Built so far (details in the design docs' build logs)

Fixed step clock, definitions, telemetry; chemistry (fire, water, wind, heat, sparks); fluids; Osmosis packages; procedural animation (rigs, layers, IK, stairs, run, pat-down, blast stumble); BEPU voxel physics P1 to P7 ([Design_BepuAdapter.md](./Design_BepuAdapter.md) section 14), including water and air on bodies, blasts with cover, area based push and a `BlastHit` report; axe and bullet cutting. Hero World is the demo that carries most of it. Overall plan and TODOs: [EnginePlan_Master.md](./EnginePlan_Master.md).

## How the owner works

- Design and integration analysis before new features; no patching; aim for excellent. If a design does not work against the code, stop and say so.
- Tests first, headless. Full suite before every commit; report failures. Build and run the demo before calling a step done. Update docs as built.
- The owner tries each step in the demo and judges how it looks. Stills and numbers are not enough to say movement looks right.
- Each milestone gets its own demo project. Draw everything as voxels for now.
- The VoxelShooter side-scroller must behave as before; `PhysicsManager` and its four neighbours keep their API.
- Zero allocation in per step and per frame paths, measured. BEPU types stay inside the adapter. Graphics work on the main thread.
- Commits: one sentence, one line, no body and no attribution trailers. Stage files by name. The owner pushes.
- Uncommitted platform project files, plists, the tool manifest and several untracked files are the owner's own: leave them alone.

## Build, test, run

```
dotnet test Tests/BTTYEngine.Tests                      # 795 passing at this handoff (with ThirdPersonCameraTests)
dotnet build Demos/HeroWorldDemo
cd Demos/HeroWorldDemo && dotnet run                    # interactive
```

- MonoGame is `3.8.6.21-CartBlanche`, restored from a local package folder on the owner's machine. CI access to these packages is unchecked.
- The game: build `Dependencies/TiledLib` and `Dependencies/TiledContentPipeline` with `-c Release` first, then `VoxelShooter/Desktop/VoxelShooter.csproj`.
- Headless demo check: `--frames N`, `--screenshot path`, `--trace`, `--cam yaw,pitch,distance,x,z,y`, `--at x,z`, `--face yaw`, `--hold itemId`, `--fire`, `--aim x,z`, `--walk`, `--run`, `--press-f-at`, `--throw-item-at`, `--wall-blast frame`, `--hash`. Put a timeout on it (for example `perl -e 'alarm 100; exec @ARGV' dotnet run --no-build -- ...`).

## Things that have bitten

- Left and right: a character's own right is `CharacterController.Right` (facing +Z that is -X). Until 2026-12-08 the rig and code had them swapped; rigs, clips and modifiers were mirrored in x and the side maths flipped. Names (`handR`, `grip_r`, `Side` +1) now mean what a player sees from behind.
- `SimRng` is a struct: a `readonly` field repeats the same number.
- Chain the commit behind the test run (`if dotnet test ...; then git commit ...; fi`); a failing test once got committed.
- `--aim` holds for the whole run (the script overrides the mouse and the pad).
- Hero World's logic runs on the frame time when played, and on a fixed 1/60 s only in scripted runs.
- In zsh, `status` is read only.
- The zero allocation tests fail intermittently (about 1 full run in 14, a different one each time). Rerun once; TODO at the end of EnginePlan_Master. Do not loop the suite to chase it.
- Blast data: `impulse` is per square metre of the body; things drawn much bigger than their weight need a realistic `DragArea`.

## Known gaps

The torch stick lands short of its aim (air drag on its collision sphere). Two handed items still stop the hero to be picked up. Hero World carries and throws right handed only (its item packages are written for the right hand). Hero World logic still runs on the frame time when played (the design wants the fixed clock for the slice). Sit, chop, burden and reload posing are still private to Hero World. `--reset-at` resets on every update from that frame on. Ragdolls cannot get up; ball joint limits are untested. Rain exists only in demo code. The throne's spikes are not solid. Items snap upright when approached. An untraced allocation of about 38 KB in a 200 body pile. BEPU 2.5 experiment parked on `experiment/bepu-2.5-beta`; do not merge it unasked. Two handed carrying, backpack and slot bar are TODOs with unanswered design questions.

## Trailer look

Night or dusk. Reference screenshots for all 13 beats were received on 2026-12-08 and their corrections are at the top of section 2 of the goal doc. The first set design, [Design_TrailerPlaza.md](./Design_TrailerPlaza.md) (shop plaza), is written; the owner moved on to B2 and later with it in mind. No code for it yet. The owner can supply screenshots of the scenes on request. They are reference only and from copyrighted material: do not commit them.
