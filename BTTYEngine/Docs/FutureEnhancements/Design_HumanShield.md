# Design: the human shield and the arrow (the rest of beat 9)

Status: **S1 built, waiting for the owner to judge it** (2026-12-08). Owner answers in section 8, build log in section 9.
Related: [Design_BottleSlice.md](./Design_BottleSlice.md) (built, B1 to B6), [Goal_VoxelTrailer.md](./Goal_VoxelTrailer.md), [Design_TrailerPlaza.md](./Design_TrailerPlaza.md). Reference: the owner's four beat 9 screenshots (copyrighted; not in the repo).

The plaza's look (P2 onwards) waits for a polish phase after all beats work (owner, 2026-12-08).

## 1. What you see when it is done

The hero runs with a pistol in the left hand, takes the bottle with the right without stopping, throws it and reaches the dazed enemy. They get behind them, lock the right arm across their chest and put the pistol to their head, seen over the hero's left shoulder. The captive struggles. Facing an archer on the raised slab, the archer draws and shoots; the arrow drops a little, strikes the shield close to the right hand and kills them. The hero shoves the body away and runs. The pistol is not fired.

Scripted: when the hero grabs, where they back to, when the archer shoots and at what. Simulated: the arrow's flight, what it hits, where it sticks, and the reaction.

## 2. What exists and what is missing

| Need | Today | To build |
|---|---|---|
| Stunned enemy to take | `HitReaction.Stunned` | A rule for when a grab can start |
| Holding a person | Nothing | A paired action over two characters |
| Walking backwards | Only the forward walk (known limit) | The walk played in reverse; `AnimLayer.TimeScale` below zero is unproven |
| Pistol | Item and package in Hero World; the model is demo code | A pistol in `DemoProps`; held at a target by arm IK |
| Archer | Nothing | A third figure on the slab, a bow and arrow in voxels, a draw pose |
| Arrow flight and sticking | Bottles are physics spheres; nothing sticks | An arrow with its own flight and exact hits (section 4) |
| Where on a body | `HitResponse.Region` (nearest bone) | The exact voxel part and point |

## 3. The hold (`Characters/ShieldHold`)

**States:** Idle, Closing (the hero steps in behind), Held. Letting go is immediate; what happens to the captive is the game's.

- **Start:** the target is stunned and standing, the hero is near, with the other hand free of everything. In play: the interact key (F, pad X) when there is nothing to pick up first.
- **Closing (about 0.4 s):** the hero moves to the place just behind the target while the target turns to face away. Walls still count.
- **Held:** the hero is the one who is controlled; the target's root follows at a fixed place in front. Both are posed after the hero's root: the free arm across the target's chest (arm IK to a point on the target), the pistol hand beside their head, the target's hands gripping and tugging the arm across them, their back arched, twisting and kicking a little.
- **Moving:** at about half walking speed, the body facing where it is told to (the archer), the walk reversed or forward by the direction of travel. No running.
- **Collision:** the pair is kept out of walls by both bodies' positions; the target keeps its capsule.
- **Release:** the hero shoves the target forward: a stumble, or a ragdoll if they are dead.
- **Failure cases:** a blast or blow on the hero releases; a target that cannot be placed (against a wall) refuses the start.

## 4. The arrow (`Physics/Arrow`)

An arrow is long, thin and fast, and where it sticks must be exact, so it is not a physics body.

- Flight is integrated on the fixed step with gravity and a little drag. Each step the segment travelled is tested against the terrain voxels and against the posed voxel parts of characters (a ray against each part's box in its joint's frame, new `PoseRaycast`). No tunnelling, and the same every run.
- **A character hit:** it stops there and is remembered as an offset in that joint's frame, so it moves with the body, animated or ragdoll. It reports the character, joint, point and speed, and the game passes a knock to `HitReaction` through the `strikes` table (a new `arrow` entry).
- **A terrain hit:** it stays stuck in place. If that voxel goes, it drops.
- A fixed pool; nothing allocated per step.
- The archer's aim reuses `ThrowSolver`, aimed at a point on the shield beside the hero's hand. If the pair moves after the release, the arrow can miss: that is real.

## 5. The scene

`Scene.cs` grows after the current end: the hero closes and grabs, draws the pistol, backs towards the shopfront, camera behind the hero's shoulder looking at the archer, the draw, the shot, a cut close on the arrow striking. The pistol is in the hero's left hand from the start; a character whose hand is taken sets `Handedness` to the other one.

## 6. Build order

Each step ends with tests and something to try.

| Step | What | You try | Size |
|---|---|---|---|
| S1 | `ShieldHold` standing still: grab, pose, pistol, release | Stun the enemy, press F, press G | M to L |
| S2 | Moving with the shield, backwards included | Walk them round the plaza | M |
| S3 | `PoseRaycast` and the arrow, sticking into terrain and characters | A key fires an arrow from the slab | M |
| S4 | The archer, the draw, and the shield's reaction | The archer shoots at you | M |
| S5 | The scene extended, repeat check | Enter plays the whole beat | M |

S1 is the riskiest: two voxel bodies pressed together may overlap or leave gaps. **Judge it by eye before S2**; if it looks poor, reconsider the pose or the distance.

## 7. Tests

Headless: a grab only from a valid state; the pair keeps its offset through turns and against walls; both hands reach their points within a tolerance; release always frees both; the arrow never passes through a thin wall or a figure at full speed; a stuck arrow follows its joint; the same shot lands the same twice; zero allocation per step. By eye: the hold from several angles.

## 8. Owner answers (2026-12-08)

1. Carry on in `BottleDemo`.
2. The arrow kills the shield.
3. The beat ends by shoving the body away and running.
4. No firing.

Also asked: the pistol in the left hand throughout, so the right takes and throws the bottle; the camera over the left shoulder until the grab and again for the capture; a longer run to the bottle and from it; the captive struggles a little before the arrow.

## 9. Build log

**Before S1: left and right were swapped in the engine.** The rig's "R" parts were on the character's own left. Rigs, clips, modifiers and the side maths were mirrored; `CharacterController.Right` states the convention.

**S1 (standing hold).** `Characters/ShieldHold`: Idle, Closing (0.45 s), Held; `CaptivePlace`, `ChestPoint`, `GunPoint`, and pose calls for both bodies. The holder can turn slowly on the spot but not walk (S2). `DemoProps.Pistol()`. `BottleDemo`: pistol in the left hand, F takes a dazed enemy, G shoves them away; hero start and bottle planter moved for the two longer runs; scene retimed (480 steps). Tests: `ShieldHoldTests`. Not yet done: walls against the pair are untested, and a captive that cannot be placed does not refuse the start.

After the owner's first look: the pistol arm is left to the gait (no carry pose); `RunPosture.Swing` (new) widens the arm swing while running; the grip sits just back from the hand joint, which is the tip of the arm. In the demo, G was lost when pressed between two steps (fixed), and G and K now also work after the scene ends.

## 10. Owner feedback and requests after S1 (2026-12-08)

S1 judged good (elbow, arm swing, hold; G and K work). Done since: the enemy is a little shorter (0.91 of the hero; will eventually be female), and the pistol sits and aims further forward so it clears the hero's head.

**Requested, to design before building:**

- **Enemy interactions come from a package, not demo code.** Today they do not: `ShieldHold` is engine code and `BottleDemo.TryShield` decides who can be taken. Proposed: each character is an Osmosis source with a package per enemy type, granting `interact.shield` (and later `interact.shoot`), with the hold's tuning (distances, struggle) in `params`. F asks what the nearby character grants; the engine runs the matching action. Open: how "only while stunned" is expressed, since flags describe the holder, not the target (the `Contact` predicate is one way).
- **The archer** appears in the distance on the right and is heard before the fatal arrow; the player turns with the captive to face the sound. `BTTYEngine/Audio` has positional audio (`Audio3DManager`) to build on.

Owner answers (2026-12-08): the package work comes before S2; no shooting yet, only leave room for it; when the archer is heard, **the script** turns the hero and captive (not the player).

## 11. Enemy interactions as packages (S1b, before S2): built 2026-12-08

**Goal:** what can be done to a character is data carried by that character. A new enemy type is a new package, with no game code.

**What already works:** a `SourceInstance` has a mutable position, so a character can carry its package around; packages have float `params`; the resolver already picks the nearest of rivals; bottles are already sources, so one F press can be decided between them and a person.

**The gap:** capability `conditions` are read against the holder's flags only. "Only while dazed" is about the target. `SourceInstance.Enabled` could fake it, but would switch off everything else the character offers.

**Engine change:** `SourceInstance.Flags` (the state of the thing offering), and a condition written `target.stunned` (or `!target.dead`) is read against it. Other conditions are unchanged. Names go in the existing flag registry, so a typo is rejected.

**Data** (sketch):

| Package | Capability | Conditions | Params |
|---|---|---|---|
| `character.zombie` (`sourceKind` character) | `interact.shield` | `target.stunned`, `!target.held`, `offHandFree` | `hold.reach` 2.4, `hold.closeSeconds` 0.45, `hold.ahead` 0.52, `hold.aside` 0.16, `hold.struggle` 1 |
| (later, not now) | `interact.shoot` | `target.held` | |

**Flow:** the game keeps the source at the character's feet and sets its flags (`stunned`, `held`, later `dead`). On F it reads the resolved grants: `interact.shield` starts `ShieldHold`, configured from that package's params; otherwise the item pick up as now. The two share a conflict group, so priority decides when both are in reach (the person first). The grant gates only the start; a hold under way does not end because the daze does.

**Boundaries:** `ShieldHold` stays the mechanism and learns `Configure(params)`; which characters allow it moves out of `BottleDemo`. No generic action registry yet: with one action it would be guesswork. A second action (shooting) is when to add it.

**Tests:** target conditions (met, unmet, negated, unknown name rejected); the holder's conditions unchanged; the nearer of two dazed enemies wins; a type without `interact.shield` cannot be taken; the scripted scene's hash repeats.

**As built:** as above, with two differences. Bottles grant no pick up ability, so there is no shared conflict group: F takes the enemy if one is offered, and otherwise picks up. `ShieldHold.Start` and `CanStart` lost their `stunned` argument (the package decides). `SourceKind.Character` and `SourceInstance.Flags` / `SetFlag` are new. Tests: `EnemyPackageTests`.

## 12. S2: moving with the shield (built 2026-12-08)

`ShieldHold.Steer` gives the holder's walk: half speed (`hold.pace`), no running, turning at `hold.turnRate` to a given point, else to the way of travel, except that backing away keeps the facing. `ShieldHold.Velocity` / `Moving` report what the pair really did. `Animation/DirectionalGait` (new, general) plays the walk in reverse when backing and turns the hips towards the line of travel with the spine turned back; both bodies use it. `CharacterController.CanStand` (new) lets the hold keep the captive out of walls, sliding along them. In `BottleDemo`, a player faces the pair with the mouse or right stick; the script never does (it will turn them itself in S5).

Limits: a pure side step leaves about 15 degrees of foot slide (hips turn at most 75 degrees); the pair's legs can pass through each other a little; no foot placement refinements (pacing, toe first) while holding; stairs with a captive are untested.

TODO (owner, 2026-12-08, fine for this stage): the blending while moving and turning with the captive can look a little odd at times.

## 13. S3: the arrow (built 2026-12-08)

`Voxel/VoxelRaycast` (cell by cell, nothing thin skipped), `Animation/PoseRaycast` (each part's box in its own frame) and `Projectiles/ArrowPool` (new namespace, not under `Physics`): fixed pool, own flight with gravity and a little drag, `Aim` that allows for both, hits reported with target, joint, part, point and velocity; stuck arrows follow their joint, or drop when their voxel goes. `DemoProps.Arrow()`. In `BottleDemo`, B or pad RB shoots from the slab (on the right looking up the plaza) at the captive's chest under the holding arm, or at the enemy's middle. Tests: `ArrowTests`.

No reaction to a hit yet (S4: a knock through a `strikes` entry, and the captive dies). From the scene's over-the-shoulder camera the arrow is hidden behind the hero, so S5 needs its own close shot. Targets are tested in the pose at the end of the step, not swept.

## 14. S4: the archer, and the shield dies (built 2026-12-08)

**Data:** `weapon.bow.basic` package (capability `weapon.fire`; params `bow.drawSeconds`, `bow.holdSeconds`, `arrow.speed`); an `arrow` entry in `strikes` (head and torso kill; limbs knock). Strike regions gained `kill`. The zombie's shield capability also needs `!target.dead`.

**Engine:** `Characters/BowAction` (Idle, Drawing, Aimed, Loosed; stance and both arms); `ShieldHold.Kill`, `CaptiveDead`, `Limp` (jerk, then head, trunk and knees give, hands let go); `HitResponse.RegionOfJoint`, used for arrows because the part is known exactly (guessing from the point scored a chest hit as the captive's own crossed arm). `DemoProps.Bow()`.

**Demo:** the archer stands on the slab with their own `OsmosisRuntime` and bow source. B makes them draw and shoot at the captive or the enemy. A killed free enemy falls as a ragdoll; a killed captive hangs in the grip until G shoves the body away. A hit on the hero is only reported. Tests: `BowAndArrowEffectTests`.

Not yet: the archer is always in view on the slab (S5 decides how they appear and are heard); no sound; the bow's string does not bend.

Owner feedback on S4 (2026-12-08): draw and death good, but the dead captive's legs stayed bent as posed. Now `Characters/DraggedFeet` (new): each foot stays where it lies until the leg is stretched, then is pulled along; the death pose no longer sets hip or knee angles. `ShieldHold.ApplyCaptiveFeet` uses it. Not handled: a dragged foot can end up inside a low wall, and the legs can cross the holder's.

## 15. Build log: S5, the whole beat scripted (2026-12-08)

Owner decisions: the archer steps into view; a generated placeholder sound; the original ends with a duck into a store on the left, so the plaza gets one; the hero carries a bow on their back for later scenes (unused).

- `Scene.cs` now runs the beat to the end (1060 steps): capture, struggle, a snap from the slab, the archer steps out from behind a broken pillar, the script turns the pair (`Scene.Face`, through `ShieldHold.Steer`), a shot of the archer drawing, the arrow, the death, the shove, the run into the store.
- `ScriptedIntent.PressDrop` is new (the shove).
- `Plaza.OpenStore`: one doorway opened into a dark room; the lintel is overhead cover so it can be walked under.
- `Sounds.cs`: snap, bow string and strike made from noise and tones, played in 3D through `Audio3DManager`. Not part of the simulation; off in `--scene` runs. Each play allocates a `SoundEffectInstance`.
- The arrow aim moved to 0.4 below the chest point: higher, it caught the captive's own crossed elbow and did not kill. The outcome is still simulated, so a change to the hold can change what is hit; `--scene --stats` prints it.
- The repeat check now runs the whole beat and also hashes the archer, the arrows and the death.

Not done: the bow on the hero's back and the arrows cannot be used; the store has no contents; the sounds are placeholders.

Owner feedback on S5 (2026-12-08), built:
- The snap is followed by a first arrow into the ground at the captive's feet (`Scene.Warning`); the second kills. The scene is now 1260 steps.
- The camera follows behind the hero, as in play, and goes into the store after them. The room is deeper and wider, with a ceiling, a counter and shelves.
- The bow is a larger recurve; its string is a separate part (`DemoProps.BowString`) drawn thinner than a voxel. The string still does not bend when drawn.

Second round of owner feedback on S5 (2026-12-08), built:
- The first arrow now comes from out of sight, before anyone is seen, into the ground at the captive's feet. Only then the camera swivels to the archer stepping out with the bow already drawn; the second arrow kills. `BowAction.Hold` (new) keeps a bow drawn until cleared. The scene is 1170 steps.
- The follow camera is over the shoulder, as in Uncharted or The Last of Us: new `Camera/ShoulderCamera` (eye and look-at only). By a wall it comes in behind the head first, then closer. The old `ThirdPersonCamera` is a side-scrolling chase camera and was left alone. `DemoCamera.MinDistance` (new): the demo camera had been holding every shot at 5 units or more.
- The store's way in is wider and taller.

Not done: free play still uses the orbit camera; the shoulder camera has no player control of its own (look up, down, round).
