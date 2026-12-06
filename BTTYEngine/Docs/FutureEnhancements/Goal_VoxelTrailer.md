# Goal: a voxel remake of "The Last of Us Part II" E3 2018 reveal, made in BTTYEngine

Status: goal and capability map, v0.1. Not scheduled; no code. Owner request, 2026-12-06.
Reference video: https://youtu.be/btmN-bWwv0A ("The Last of Us Part II - E3 2018 Gameplay Reveal Trailer | PS4").
Related: [EnginePlan_Master.md](./EnginePlan_Master.md), [Design_BepuAdapter.md](./Design_BepuAdapter.md), [Design_ChemistryCoupling.md](./Design_ChemistryCoupling.md), [ProceduralAnimation_Feasibility.md](./ProceduralAnimation_Feasibility.md)

## 1. Purpose

Two jobs in one document:

1. **A showcase.** When the updated BTTYEngine is revealed, a voxelised version of this trailer shows off everything the engine can do, in one piece of footage a viewer already knows how to read.
2. **A bar for the engine.** The trailer is a statement of the kind of game the engine should be able to carry: believable stealth, grounded melee and gun combat, enemies that react to the hero and to each other, wounds, a living wet environment and physical destruction. Each beat below is therefore also a capability requirement. Where the engine cannot yet do something, that gap belongs on the engine plan, not only in the trailer.

The owner's three headline beats: the violent encounter; the hero fights through a sequence where enemies react to her and to each other; the action is brutal and grounded, and the characters are hurt and desperate.

Source of the beats: the owner's own breakdown of the trailer (below), not a transcript. **Scope (owner, 2026-12-06):** only the gameplay part is in scope. The opening (a festive setting, pure cutscene, which includes the kiss the first beat cuts away from) and the ending were left out of the breakdown on purpose, so the section numbering starts at 2 and nothing is missing. The remake covers the gameplay only; the smash cut in section 2 is its start.

## 2. The beats and what each one asks of the engine

Status key: **Built** (in the engine and tested), **Designed** (a design exists, not built), **Planned** (on the master plan, no design), **Gap** (not on any plan yet). Statuses are as of this document and come from the repo docs and code, so recheck before relying on them.

### 2. The transition and initial stealth

| Beat | What it needs | Status |
|---|---|---|
| Smash cut to violence: the camera pans around the kiss (the last moment of the excluded cutscene) and cuts to a bloodied, older hero in a rainy forest slitting a cultist's throat | Scripted camera moves and hard cuts (the engine has orbit and follow cameras only); rain; blood on a character; a close, contact-driven kill animation | Camera cuts: **Gap**. Rain cloud: **Built** (`ChemistrySim` rain, Wildfire demo). Blood and wounds: **Gap**. Takedown animation: **Gap** (IK and layers exist, see 3) |
| Infiltrating the forest: stealth through dense, rain-slicked foliage and tall grass, prone and analogue stealth | Prone posture and slow, quiet movement; grass that rustles and hides; wet surfaces and wet foliage; foliage bent by the hero | Prone and crouch postures: **Gap** (sit and pick-up layers exist). Wet surfaces from rain: **Planned** (listed as an open item; only test keys wet things today). Foliage that moves: **Gap** ("a plume that bends foliage" is noted, not built) |
| Silent takedowns: patrolling enemies who whistle to each other; one dies to an arrow, one to a stealth melee kill | Enemy patrol, hearing and sight, signalling between enemies; a bow and arrow that fly, hit and stick; a paired melee kill | Enemy perception and communication: **Gap**. Arrows as physical projectiles: needs the BEPU adapter (**Designed**); sticking into a body: **Gap**. Paired takedown: **Gap** |

### 3. Escalation and under-car stealth

| Beat | What it needs | Status |
|---|---|---|
| Going prone under a car after being spotted: dive into tall grass, crawl under an abandoned vehicle to break line of sight | A prone crawl that fits under a collider; line-of-sight that grass and chassis block | Prone crawl and under-clearance posture: **Gap**. Terrain and vehicle colliders: **Designed** (BEPU adapter) |
| Enemies sweep the area, call each other by name, check under nearby cars | Search behaviour (go to last known position, look under things), spoken or text barks tied to state | Search AI: **Gap**. Audio exists in `BTTYEngine/Audio`; barks and state: **Gap** |
| Cover blown: a cultist spots her under the chassis, she shoots her in the face, and another attacker drags her out by the leg | Sight detection into a low gap; a hit reaction; a grab that moves the hero by a limb, physically | Hit and kill reactions: **Gap** (limb breakage and severing are **Planned**, master plan A4.x). Dragged by a limb: **Gap**, shares the physics-body work |

### 4. Close-quarters brawl and environmental combat

| Beat | What it needs | Status |
|---|---|---|
| Hand-to-hand struggle: pinned down, she kicks him off and shoots him three times in the chest | Two-body contact animation, kick impact with a shove, firearm hit locations, death reaction | Firing a held weapon: **Built** (Armed and Hero World demos). Contact fighting and shove impulses: **Gap** (needs the BEPU adapter and hit reactions) |
| Taking an arrow: out of pistol ammunition, an archer hits her in the shoulder | Arrow hit that attaches to a body part; an injury state that changes movement and arm use | Attachment on a part: **Gap**. Injury state as a flag that changes capabilities: **Built in principle** (Osmosis flags and layers), **Gap** as content |
| Human shield: she throws a bottle to stun a rushing enemy, takes her as a shield, and the archer accidentally shoots their own ally | Throwing an item that stuns on impact; holding another character as a held object; projectiles that hit allies; enemies that are not perfectly accurate | Throwing: **Built** (Hero World). Stun on impact: **Gap** (needs impact events). Holding a person: **Gap**, ties to the blended pick-up design and the held-object grip work. Friendly fire: **Gap** (needs projectile physics and enemy AI) |
| Extracting the arrow: in brief cover she pulls the arrow out of her shoulder and flees | A short layered animation on arm and shoulder that removes the attachment; a limp or arm-use penalty after | The animation layer approach is **Built** (`PatDown`, pick-up reach); the content is **Gap** |

### 5. The storefront showdown

| Beat | What it needs | Status |
|---|---|---|
| Squeezing through cover: smashes a glass window, dives behind a counter, slips sideways through a narrow gap between shelves with three enemies chasing | Breakable glass (a voxel material that shatters into debris), a dive animation, a posture that turns to fit a gap, pursuit | Voxel removal and explosions: **Built** (`VoxelWorld.Explode`). Shattering glass with shards as bodies: **Gap**, needs the BEPU adapter. Gap-fitting posture: **Gap**. Chasing AI: **Gap** |
| Heavy melee encounter: a huge hammer-wielding brute; a dodge button to weave under swings and counterattack | A large character on a second rig, telegraphed swings with a hit window, a dodge with invulnerability and a counter, a heavy impact on the world | Rigs for different bodies and retargeting: **Built** (adult and child rigs and `Retargeter`). Attack timing and dodge: **Gap**. Hammer impact on voxels and bodies: **Gap**, needs BEPU and `Explode` coupling |
| Crafting and the explosive finish: ducks into cover, crafts an explosive arrow on the fly, fires it, and blows the remaining enemies apart | A crafting animation with held parts, a projectile that explodes on impact, a blast that pushes and kills bodies, loose parts flying | Explosions on voxels: **Built**. Fire and chemistry from the blast: **Built**. Bodies blown apart into loose chunks: **Planned** (severing, needs the BEPU adapter). Crafting animation: **Gap** |

## 3. What the engine already brings to this

These are real and tested today, and several are things the original trailer's engine does too:

- **Fire, water, wind and heat (chemistry):** fire spread, wet, soak, extinguish, rain, wind bias, radiant heat that dries and ignites, catching fire with a pat-down.
- **Air:** heat plumes and turbulence that lift light things, a wind field.
- **Fluids:** cellular water that floats and drags bodies, a stream, steam.
- **Surface grip:** wet and soapy surfaces make a hero (soon any body) slip.
- **Procedural animation:** one skeleton for adults and children by retargeting, procedural walking, foot placement, running posture, stairs, pick-up reach, sitting, two-bone IK, animation layers (the right tool for wounds, prone, pulling an arrow).
- **Definition-driven rules (Osmosis):** characters gain or lose abilities from flags, which fits injury and fear states.
- **Determinism:** one fixed-step clock, seeded randomness, state hashing; useful for a trailer that must be recorded repeatably.
- **A scripted-recording workflow:** the `game-trailer-recorder` skill runs the game, records through OBS and edits with ffmpeg.

## 4. The gaps, grouped into engine work

Most of the table above falls into a few pieces of engine work. In rough dependency order:

1. **BEPU adapter** ([Design_BepuAdapter.md](./Design_BepuAdapter.md)): terrain and prop colliders, real bodies for items, shards and arrows, impact events. Almost every physical beat needs it first.
2. **Character combat layer:** hit reactions, a death that is physical (ragdoll is explicitly deferred in the master plan and would need pulling forward), limb damage and severing (**Planned**), wounds and attachments (an arrow in a shoulder), blood.
3. **Posture set:** prone, crawl, crouch-walk, a diving roll, a sideways squeeze, a dodge. Each is a layer or a posture, the same way sitting and the pick-up reach are.
4. **Enemy behaviour (AI):** patrol, sight cones and line-of-sight against grass and objects, hearing, whistles and shouts, search, flanking, friendly fire, a heavy brute with telegraphed attacks. Nothing of this is on the plan. It is the largest gap. (The approach pacer is a stairs feature, not enemy AI.)
5. **Cinematics:** scripted camera moves, hard cuts, slow motion, a way to author and replay a shot list.
6. **Living environment:** foliage that bends and rustles, rain on every surface (real wetness sources), tall grass as concealment, breakable glass and shelves.
7. **Held and carried things:** a person as a shield, a crafted item in hand; links to the blended pick-up and held-object grip designs.

Electricity (planned last for completeness) is not in this trailer.

## 5. How to use this document

- Treat each numbered engine-work group in section 4 as a candidate milestone and put it on the master plan when its turn comes; each should get its own design review and demo, like the others.
- Do not start work from this document alone. It is a goal and a map; designs come first.
- Do not plan shots yet. When the time comes, the owner supplies the exact shots wanted, and a shot list (cue by cue) is written then, for the `game-trailer-recorder` skill. Whether any cutscene bookends are added around the gameplay is the owner's call and not assumed.
- Keep the voxel look in mind: the aim is a stylised, recognisable homage built from the engine's own strengths, not a shot-for-shot reproduction.
