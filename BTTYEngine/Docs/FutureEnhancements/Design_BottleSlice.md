# Design: the bottle slice (pick up and throw on the move, a hit, a fall)

Status: **B1 built** (2026-12-08, section 12). Section 11 questions 2 and 4 are still open; they are needed before B4 and B5. Owner decisions of 2026-12-08 are in section 1a.
Related: [Goal_VoxelTrailer.md](./Goal_VoxelTrailer.md) (steps T1 to T3), [EnginePlan_Master.md](./EnginePlan_Master.md) (TODO "pick up while walking or running", A4.7 ragdoll), [Design_BepuAdapter.md](./Design_BepuAdapter.md).

## 1. What you see when it is done

The hero walks or runs towards a bottle, presses the pick-up button and takes it without stopping. Still moving, they throw it at an enemy. It strikes, shatters, and the enemy is stunned and falls as a physical body. The same scene can also play by itself, scripted, with camera cuts, and plays the same way every time.

Owner decisions that bind this design:
- Script the decisions, simulate the consequences.
- The engine, not only the demo, must allow picking up while walking or running, and throwing on the move.
- Pick-up is on a key or button press (never automatic), at about half walking speed, as a moving crouch (2026-11-27).
- Architecture first, no patches. Everything is drawn as voxels.

## 1a. Owner decisions (2026-12-08), overriding the text below where they differ

- **A waist-high item is taken at a run, with no crouch.** The half speed moving crouch is for items on the floor. So in section 4 the crouch comes from the item's height (as `ReachAction` already derives it). Proposed for heights between: the speed cap follows the crouch, from no cap at no crouch to half walking speed at full crouch.
- **A bottle hit stuns briefly; the enemy stays standing.** `HitResponse` (section 6) gains `stunned` between stagger and knocked out, and the bottle in this slice gives it. The human shield itself is later work.
- **Ragdolls are still built (B4):** explosions and other deaths need them.

## 2. What exists and what is missing

| Piece | Today | Needed |
|---|---|---|
| Pick-up | Stops the hero: walk up, turn, timed reach (`PickPhase`, demo code) | Timed by distance while moving; engine code |
| Throw | Instant: the item leaves the hand with no swing (demo code) | A swing layered over the walk, released at a set moment |
| Hero controller | Inline in the 2300 line Hero World `Program.cs`, reading keys directly | Intent separated from input; reusable by a second demo |
| Time step | Fixed 1/60 s in scripted runs only; interactive play uses the frame time | Slice logic runs on the fixed clock in both |
| Impacts | `VoxelPhysics.Impacts`: bodies, point, normal, speed, materials | Which part of a character was hit |
| Joints | None. All dynamic bodies collide with each other | Joints, and a way to stop connected parts colliding |
| Ragdoll | Not started (A4.7) | A first version |
| Stagger | `BlastStumble` | Reused for a light hit |
| Director | Frame numbered test flags | Cues and camera shots |

BEPU 2.4.0 contains the constraint types needed (`BallSocket`, `SwingLimit`, `TwistLimit`, `AngularHinge`, `Weld`, motors and some servos; checked by name in the package, their use still to be proven).

## 3. Shape of the solution

```
input (keys, game pad)  or  Timeline cues
              \                /
               CharacterIntent (move, run, pick up, throw, aim)
                       |
     MovingPickup, ThrowAction (engine, pure state machines)
                       |
        character controller (position, speed caps)  ->  animation layers and IK
                       |
                VoxelPhysics (bottle, hit capsule, joints)  ->  Impacts  ->  HitResponse  ->  stumble or Ragdoll
```

Engine pieces are plain classes with values in and values out, no input, graphics or BEPU types outside the adapter. Tuning is data.

## 4. Pick up on the move (`Animation/MovingPickup`)

**States:** Idle, Closing (reaching while approaching), Carrying out (item taken, standing up), Aborting. Standing still is the existing reach and stays as it is.

**On the press**, with the nearest item that can be taken: let `ahead` be the distance to it along the direction of travel and `aside` the distance across it.
- Moving, `aside` within reach and `ahead` between 0 and about 2: pick up on the move.
- Otherwise (behind, too far to the side, or not moving): today's stop, turn and reach.
- Two handed items (the chest): today's stop. They are not thrown either.

**Timing is by distance, not by a clock.** The crouch and lean weight rises as `ahead` closes, the hand's IK target is the item itself with that same weight, the grab happens when `ahead` reaches the hand's lead distance, and the weight falls with distance travelled afterwards. So it looks right at a walk and a run without separate timings. A very short `ahead` compresses the ramp, with a lowest duration so it cannot snap.

**Speed.** A cap of half walking speed, eased in over about a quarter second (from a run too) and eased out after the grab, back to whatever the player is asking for. It combines with the other factors (burden, water, stumble) as one more multiplier.

**Steering stays with the player.** The geometry is recomputed each tick. If the item moves out of reach the reach aborts and eases out. If the player stops, it becomes the stationary reach from the current weight. A blast stumble cancels it.

**Hands.** The hand on the item's side reaches. Today a held item always sits in the right hand, so a left hand grab moves across at the grab; the existing smoothing (`Inertializer`) hides it. If something is already held it is dropped, as today.

**Feet.** The walk continues; the crouch lowers the hips and the existing foot planting keeps the soles on the ground. This is the part most likely to look wrong and is judged in the demo, not only by tests.

## 5. Throw on the move (`Animation/ThrowAction`)

- **Phases:** wind up (about 0.25 s), release (one tick, reported as an event), follow through (about 0.3 s). Timings in data.
- **Layered:** the spine and arms only (a bone mask), so the legs keep walking or running. The torso twists towards the target within the rig's limit; beyond that the body turns while still moving as it is, which today means the forward walk plays while going sideways (a known limit).
- **Release:** the item leaves from the hand's position at the release tick. The launch velocity is solved to hit the aim point, with the speed relative to the thrower capped by their strength, so a running throw reaches further than a standing one. The flight is then pure physics.
- **Aim:** mouse point as today; game pad right stick, with a gentle pull to a character within a small cone.
- A stumble before release cancels the throw and the item is dropped by the existing rules.

## 6. The bottle, the hit and the reaction

**Bottle:** a one handed throwable item with a `glass` material. A new material number, `shatterSpeed`: an impact faster than it removes the bottle and throws a few expendable shards.

**Being hit.** A standing character carries one kinematic capsule, as the hero does. On an impact between a thrown body and that capsule, the part struck is the bone nearest the contact point in the current pose. This avoids a body per limb for every standing character (the adapter allows 16 kinematic bodies).

**`HitResponse`** takes the momentum (the item's mass times the impact speed), the part and the direction, and reports one of: nothing, stagger, knocked out. Thresholds are data. The head needs less than the body. A stagger is `BlastStumble`; knocked out starts the ragdoll. What it means for health or alertness is the game's business.

## 7. Joints and the first ragdoll

**Adapter additions** (new public API on `VoxelPhysics`, nothing changes in `PhysicsManager`, so the side-scroller is unaffected):
- `PhysicsJoint Connect(PhysicsBody a, PhysicsBody b, in JointSpec spec)` and `Disconnect`. Kinds: ball with swing and twist limits, and hinge with a range. Joints go when either body goes. A cap, like bodies.
- `BodySpec.CollisionGroup` and a mask of which parts in the group it ignores, read in the narrow phase from a flat array. Connected parts do not collide; unconnected parts of the same body still do.

**`Ragdoll`** (`Physics/Voxel/`):
- 11 bodies: pelvis, torso, head, upper and lower arms, thighs, shins with feet. Capsules and boxes sized from the rig's parts. 75 kg shared by fixed fractions.
- Joint limits derived from the rig's own (knees and elbows as hinges; the others as a swing cone and a twist range, an approximation of the rig's three angles).
- **Handover:** bodies start at the current pose, with each bone's velocity measured over the last tick, plus the hit's impulse on the struck part. The capsule is removed and held items are dropped.
- **Back to the screen:** body poses are converted to joint rotations and a root, so drawing is unchanged and a later get-up can blend from them.
- The knocked out character stays down. Getting up, powered or half powered bodies, being dragged and being held are later work.

**Known risk to settle early:** the characters are about 2.9 units tall and units are metres to the physics, so falls will take about a quarter longer than a person's and may feel floaty. Options if so: a higher gravity scale on ragdoll bodies only.

## 8. The director (the part of T1 this slice needs)

- `Sim/Timeline`: cues at tick numbers on the shared clock. A cue sets a character's intent (walk to a point, run, pick up, throw at a target) or starts a camera shot (cut, or a move over a time using the existing camera transitions).
- Cues are code to begin with; a data format when a second scene shows what it needs.
- **Repeatability is an acceptance test:** the scene run twice in a fresh process gives the same physics state hash and the same character poses at the end. Today's evidence covers the physics adapter on one machine with one thread, which is all that is claimed.
- Recording uses the existing `game-trailer-recorder` skill later; not part of this slice.

## 9. Rules, failure cases and tests

Rules as elsewhere: no allocation per step or in callbacks (measured), simulation on the shared clock, workers read only arrays the main thread filled, graphics on the main thread, tests first and headless.

| Failure case | What happens |
|---|---|
| Item taken or destroyed while being reached for | Abort and ease out |
| Two presses, or throw during a pick-up | The second is ignored until the item is in the hand |
| Body or joint cap reached | The ragdoll is refused whole (never half built); the character stumbles instead |
| Fast bottle passes through the capsule | Continuous detection is on for thrown bodies; a test throws at the highest speed |
| Ragdoll jitters, explodes or sinks into voxels | Test: settles and sleeps within a few seconds on flat ground, stairs and a crater edge |

Tests include: the grab happens at the same place at walk and run speed; the reach aborts when steered away; the throw lands within a tolerance of the aim point standing, walking and running; a head hit knocks out where the same hit on the body staggers; joint limits hold after a hard hit; connected parts do not push each other apart; the scripted scene repeats exactly; zero allocation.

## 10. Build order

Each step ends with tests and something to try. Sizes are estimates.

| Step | What | Where you try it | Size |
|---|---|---|---|
| B1 | Separate the character controller from input (`CharacterIntent`), move it where a second demo can use it, game pad reading. No change in behaviour | Hero World plays exactly as before | M to L |
| B2 | `MovingPickup` | Hero World: walk or run, press, keep going | M |
| B3 | `ThrowAction` and the launch solver | Hero World: throw anything on the move | M |
| B4 | Joints, collision groups, `Ragdoll` | New `BottleDemo`: a key drops a standing figure | L |
| B5 | Bottle, shatter, hit capsule, `HitResponse` | `BottleDemo`: knock the enemy out | M |
| B6 | Timeline, camera cues, the scripted scene and its repeat test | `BottleDemo` plays itself | M |

B2 and B3 deliver your move and throw request before any ragdoll work. B4 carries the most risk; if it looks poor in voxels, that is the point to stop and reconsider.

B1 is the one step with no visible result. It is there because the controller is currently one demo's private code, and building B2 and B3 on it as it stands would be patching.

## 11. Questions for the owner

1. Does the knocked out enemy stay down for this slice? (Recommended: yes.)
2. Should the bottle shatter on impact? (Recommended: yes.)
3. Game pad: X to pick up (as F), right trigger to throw, right stick to aim. Agreed?
4. A new `BottleDemo` for the scripted scene, with pick-up and throw on the move also in Hero World. Agreed?

## 12. Build log

### B1: controller and input (2026-12-08)

- `BTTYEngine/Characters/`: `CharacterIntent`; `CharacterController` (turn, walk, run, walls, wading, current, steps, being carried by a blow) with `CharacterMove` holding the speed factors; `ICharacterTerrain` and `VoxelCharacterTerrain` (ground, water, blocked columns); `ReachAction` (the standing pick-up and put-down, with its pose).
- `BTTYDemoHost/HeroControls`: keys, mouse and pad to an intent. It reads device snapshots, not `InputManager`, because a click must count as a new press while Space is already held.
- Pad: left stick move (direction only, one walking speed), right stick aim (2 to 12 units by how far it is pushed), X pick up and sit, right trigger throw (question 3 as proposed). Added, not asked before: left shoulder run, right shoulder fire and use, B drop, Y reload. The camera stays on the keyboard.
- Behaviour check: 19 scripted runs compared before and after. Per frame hero state at full float precision and all trace output identical; screenshots identical apart from the new PAD help lines. The runs do not cover live keys, the mouse pointer or a pad.
- Allocation: none measured in `Walk` and `Settle`, `ReachAction` updates and `HeroControls.Read` (tests). Device capture and the voxel terrain queries were not measured.
- Not done: the fixed clock for interactive play (section 2).
