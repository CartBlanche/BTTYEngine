# Goal: a voxel remake of "The Last of Us Part II" E3 2018 reveal, made in BTTYEngine

Status: goal, capability map and proposed order, v0.2 (2026-12-07). No trailer code yet. Owner request, 2026-12-06. `main` is not to receive the engine branch until this trailer is finished (owner, 2026-12-07).
Reference video: https://youtu.be/btmN-bWwv0A ("The Last of Us Part II - E3 2018 Gameplay Reveal Trailer | PS4").
Related: [EnginePlan_Master.md](./EnginePlan_Master.md), [Design_BepuAdapter.md](./Design_BepuAdapter.md), [Design_ChemistryCoupling.md](./Design_ChemistryCoupling.md), [ProceduralAnimation_Feasibility.md](./ProceduralAnimation_Feasibility.md)

## 1. Purpose

Two jobs in one document:

1. **A showcase.** When the updated BTTYEngine is revealed, a voxelised version of this trailer shows off everything the engine can do, in one piece of footage a viewer already knows how to read.
2. **A bar for the engine.** The trailer is a statement of the kind of game the engine should be able to carry: believable stealth, grounded melee and gun combat, enemies that react to the hero and to each other, wounds, a living wet environment and physical destruction. Each beat below is therefore also a capability requirement. Where the engine cannot yet do something, that gap belongs on the engine plan, not only in the trailer.

The owner's three headline beats: the violent encounter; the hero fights through a sequence where enemies react to the hero and to each other; the action is brutal and grounded, and the characters are hurt and desperate.

Source of the beats: the owner's own breakdown of the trailer (below), not a transcript. **Scope (owner, 2026-12-06):** only the gameplay part is in scope. The opening (a festive setting, pure cutscene, which includes the kiss the first beat cuts away from) and the ending were left out of the breakdown on purpose, so the section numbering starts at 2 and nothing is missing. The remake covers the gameplay only; the smash cut in section 2 is its start.

## 1a. Owner decisions (2026-12-07)

- **A close remake** of the gameplay part.
- **A night or dusk scene.** The owner can supply screenshots of the scenes when the look matters (reference only, not to be committed).
- **The protagonist is a man**, not the original's lead, with a nod to Nathan Fillion.
- **Everything is scripted from start to finish, enemy AI included.** AI is generally game specific and can be faked for the trailer. **The physical things must really work in the engine.**
- **Why:** BTTYEngine is open source. The trailer has to impress enough to bring in contributors and sponsors, and the technology it shows has to be real.

The rule that follows: **script the decisions, simulate the consequences.**

| Scripted | Done by the engine |
|---|---|
| Patrols, spotting, searching, calling out | Arrows and bottles flying, hitting and sticking |
| Who attacks, dodges or is hit, and when | Hit reactions, falling and dying |
| The archer's "accidental" hit on an ally | Glass, shelves and cover breaking; blasts, fire, rain, water |
| Camera moves and cuts | Grabbing, dragging and holding a person; wounds and injured movement |

Say so wherever the trailer is published (for example "AI and choreography scripted, physics simulated in real time"). Anyone can read the code, and the claim should hold up.

**Rights (a risk the owner should settle before anything is published, not legal advice).** The game, its characters, names, dialogue, music and trailer belong to Sony and Naughty Dog, and a close remake used to attract sponsors may be taken down or lead to a claim. Whatever is decided: use none of their footage, audio or assets. Likewise a nod to a real actor should stay a nod: no use of their name, likeness or voice that suggests they take part or endorse it. Get advice before publishing.

## 2. The beats and what each one asks of the engine

**Owner corrections from reference screenshots (2026-12-08).** These override the tables below where they differ; statuses were not rechecked.
- Beats are numbered 1 to 13 in table order.
- Beat 3: three takedowns, one by arrow and two by melee (one with a knife, one on the man with a claw hammer). It plays in an overgrown, fire lit parking structure, not the forest.
- Beat 6: the shot to the face, then dragged by the feet.
- Beat 7: the hero kicks the attacker off and shoots while still lying on their back.
- Beat 9: run and grab the bottle, throw it, take the enemy as a human shield; an enemy arrow hits the shield near the hand that is not on the gun.
- Beat 10: the arrow is pulled out inside the store with attackers closing in.
- Beat 11: slipping between shelves, then taking an arrow back from a dead enemy (new: arrow recovery).
- Beat 12 is the explosive arrow (craft, then fire) and beat 13 the brute (huge two handed axe, not a hammer).

Status key: **Built** (in the engine and tested), **Planned** (on the master plan, not built), **Gap** (not on any plan yet), **Scripted** (faked by the trailer script, no engine feature needed). Statuses are as of 2026-12-07 and come from the repo docs and code, so recheck before relying on them.

### 2. The transition and initial stealth

| Beat | What it needs | Status |
|---|---|---|
| Smash cut to violence, then a bloodied, older hero in a rainy forest slits a cultist's throat | Scripted camera moves and hard cuts; rain; blood; a close, contact driven kill | Camera transitions and shake: **Built** (`CameraTransitionManager`); a shot list that drives them: **Gap**. Rain: **Built** in demo code only (`RainCloud`, Wildfire demo), not yet an engine feature. Blood and wounds: **Gap**. Paired takedown animation: **Gap** |
| Infiltrating the forest through rain slicked foliage and tall grass | Crouch and prone movement; grass that bends and hides; wet surfaces | Postures: **Gap**. Foliage that moves: **Planned** (foliage field notes). Water wetting surfaces and bodies: **Built**; rain over a whole scene as an engine feature, and a wet shine: **Gap** |
| Silent takedowns of patrolling enemies who whistle to each other: one by arrow, one by melee | Patrol and signals; a bow; an arrow that flies, hits and sticks; a paired kill | Patrol and whistles: **Scripted**. Projectiles with impact events: **Built**. Sticking into a body: **Gap**. Paired takedown: **Gap** |

### 3. Escalation and under-car stealth

| Beat | What it needs | Status |
|---|---|---|
| Dive into grass and crawl under an abandoned vehicle | Dive and prone crawl that fit under a collider | Postures: **Gap**. Terrain colliders: **Built**. A vehicle prop with colliders: **Gap** (content; the throne shows how a prop is made solid) |
| Enemies sweep the area, call each other, check under cars | Search movement and barks | **Scripted**. Positional audio: **Built** (`Audio3DManager`); the voice lines are content |
| Spotted under the chassis: the hero shoots an attacker in the face and is dragged out by the leg by another | A hit reaction and death; a grab that moves the hero by a limb | Firing: **Built**. Reactions, deaths, being dragged: **Gap**, all need jointed bodies |

### 4. Close-quarters brawl and environmental combat

| Beat | What it needs | Status |
|---|---|---|
| Pinned down, kicks the attacker off and shoots them three times | Two body contact animation, a kick with a shove, hit locations, death | Firing: **Built**. Paired animation, hit locations, reactions: **Gap** |
| An archer's arrow hits the hero's shoulder | Arrow attaches to a body part; an injury that changes movement and arm use | Attachment: **Gap**. Injury as a flag that changes abilities: **Built** (Osmosis); the content is **Gap** |
| A thrown bottle stuns a rushing enemy, who becomes a human shield and takes the archer's arrow | Stun on impact; holding another character; an arrow that hits whoever is there | Throwing and impact events: **Built**. Stun reaction, holding a person: **Gap**. The archer's aim: **Scripted** |
| Pulls the arrow out in cover and flees | A short arm layer that removes the attachment; an injured walk after | Layer approach: **Built** (`PatDown`, `BlastStumble`); content **Gap** |

### 5. The storefront showdown

| Beat | What it needs | Status |
|---|---|---|
| Smashes a window, dives behind a counter, slips sideways between shelves | Glass that shatters; dive and squeeze postures; pursuit | Voxels breaking by material, thrown pieces: **Built**. A glass material and shards: **Gap** (small). Postures: **Gap**. Pursuit: **Scripted** |
| Crafts an explosive arrow, fires it and blows the remaining enemies apart | Crafting animation; a projectile that explodes; bodies thrown and broken apart | Blasts with cover, fire, pieces and a report of what reached each thing: **Built**. Bodies thrown limp: **Gap** (jointed bodies). Blown apart: **Planned** (A4.8). Crafting animation: **Gap** |
| A brute with a huge two handed axe: dodge, weave and counter with a blade, bring them down with arrows; the brute ends on their knees | A large character; swings that hit the world and people; a dodge | A second rig and retargeting: **Built**. Blasts without fire for a hammer's impact: **Built** (`BlastCoupler` data). Swing and dodge animation, being struck: **Gap**. Timing: **Scripted** |

## 3. What the engine already brings to this

Real and tested today:

- **Rigid body physics on voxel terrain** (BEPU adapter): stacking, rolling, friction, impact events, water and air forces, terrain that rebuilds when voxels break.
- **Blasts:** cover by thickness and material, push by surface and weight, craters, thrown pieces, fire and heat, a stumble for a character, and a report of what reached each thing.
- **Fire, water, wind and heat:** spread, wet, soak, extinguish, radiant heat, catching fire with a pat-down; sparks from hard strikes.
- **Cutting:** axe and bullets wear materials away.
- **Procedural animation:** adults and children from one skeleton, walking, running, stairs, pick-up reach, sitting, two bone IK, layers, smoothed cuts between animations.
- **Abilities from data** (Osmosis), which fits injury states.
- **Cameras** with transitions and shake, and **positional audio**.
- **A fixed step clock, seeded randomness and state hashing,** and the `game-trailer-recorder` skill (OBS and ffmpeg).

## 4. The work, in the proposed order

The first slice below was approved for design (owner, 2026-12-07; [Design_BottleSlice.md](./Design_BottleSlice.md)); the rest of the order is a proposal. Sizes as in the master plan (S under 1 day, M 1 to 3, L 3 to 8, XL over 8) and rough: none of these is designed. Each step gets its own design and demo.

| Step | What | Size | Why here |
|---|---|---|---|
| T1 | **Director:** a timeline of cues for characters, cameras, sounds and effects, and takes that repeat exactly. Prove a scripted throw lands in the same place every run | M to L | Every later step is judged inside a shot, and repeatability is the main unproven risk |
| T2 | **Jointed bodies:** joints in the physics adapter, then ragdoll (A4.7), with a blend from animation to physics and back | XL | The adapter has no joints today. Deaths, being thrown, dragged or held all rest on this |
| T3 | **Hits:** projectiles that stick (arrows), hit locations on a character, reactions, attachments, injury states | L | Needs T2 |
| T4 | **Contact choreography:** paired animations (takedown, struggle, grab, drag, shield) and the posture set (crouch, prone, crawl, dive, squeeze, dodge) | XL | The most hand authored work; likely where an animator contributor helps most |
| T5 | **The world:** glass and shelves that break, vehicle and shop props, rain and wetness on everything, foliage and tall grass | L | Can run beside T3 and T4 |
| T6 | **Wounds:** blood, and breaking apart (A4.8) | L | After T3 |
| T7 | **Content:** voxel characters (the hero, enemies, the brute), sets, original sound | XL | Starts early as placeholders, finished late |
| T8 | **Shot list and recording** | M | The owner supplies the exact shots |

**Suggested first slice** (to show early that the approach works, and as something to share while the rest is built): one beat, the thrown bottle that stuns an enemy who falls. It needs a small part of T1, T2 and T3 and nothing else.

Not needed because it is scripted: enemy perception, search, communication, flanking and aim. Electricity is not in this trailer. Pick-up while moving and two handed carrying (master plan TODOs) may help the human shield and crafting shots but are not required.

Risks to settle early: repeatable takes with physics (T1); ragdolls that look right in voxels, where gaps open at joints (T2); rights (section 1a).

## 5. How to use this document

- Treat each step in section 4 as a candidate milestone and put it on the master plan when its turn comes; each gets its own design review and demo, like the others.
- Do not start work from this document alone. It is a goal and a map; designs come first.
- Do not plan shots yet. When the time comes, the owner supplies the exact shots wanted, and a shot list (cue by cue) is written then, for the `game-trailer-recorder` skill. Whether any cutscene bookends are added around the gameplay is the owner's call and not assumed.
- Keep the voxel look in mind: a close remake (section 1a), stylised in voxels and built from the engine's own strengths, with none of the original's footage, audio or assets.
