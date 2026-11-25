# Rule-Based Elements and Materials (Breath of the Wild "Chemistry Engine")

Status: Note v0.1 (idea capture, not a spec)
Related: [Osmosis.md](./Osmosis.md), [Fluids.md](./Fluids.md), the fire section in `BTTYEngine/README.md`

## 1. What it is

In The Legend of Zelda: Breath of the Wild (2017), fire spreads across grass, burns crates, lifts a glider with hot air and is put out by rain, without any of it being scripted per object. The game does this with a second system beside its physics engine.

Per the reel this note came from (see section 5), the GDC 2017 talk calls the two systems:

- **Rule-Based Movement Calculator**: the physics engine.
- **Rule-Based State Calculator**: the "chemistry engine".

The model has two kinds of thing:

- **Elements**: fire, water, electricity, wind.
- **Materials**: grass, wood, rock and so on.

and "Three Simple Rules":

1. Elements can change a material's state (fire burns grass).
2. Elements can change an element's state (water puts out fire, wind pushes fire).
3. Materials cannot change another material's state (grass does not light grass; only the *fire on it* does).

Rule 3 is the clever part. Materials never talk to each other, so the number of rules stays small even as the world grows. A burning material simply *is* a fire element, and fire already knows how to light its neighbours. The team's line for it was "Connect Everything in the World!"

## 2. Why it matters for BTTYEngine

The engine already has the ingredients in separate places, but nothing joins them:

| Existing piece | What it does today | Gap |
|---|---|---|
| `FireManager` / `FireEmitter` | Stacked 2D Doom-style fire grid, particles and point lights | Fire is a standalone emitter. It does not know what it is burning, and it cannot spread through the voxel world. |
| `VoxelWorld` / `SpriteVoxel` | Voxels store `Active` and `Color` only | No material identity, so no "this voxel is grass". |
| `Fluids.md` | Draft for water simulation coupled to BEPU | Water and fire cannot affect each other yet. |
| `Osmosis.md` | Draft for streaming capabilities/interactions at runtime | A natural home for the rule tables as data. |
| `PhysicsManager` (BEPU) | Rigid bodies, collision events | Collision events could be the trigger for element contact (a flaming arrow hits a crate). |

## 3. How the three rules could fit

### 3.1 Data

- Add a small **material id** per voxel type (for example `Grass`, `Wood`, `Stone`, `Water`), stored separately from colour. A palette lookup (id to material properties) keeps the per-voxel cost to a byte.
- Material properties are data, not code: `Flammability`, `IgnitionTemperature`, `BurnDurationMs`, `Conductive`, `Wetness`.
- **Element state** lives in a sparse layer over the world: a dictionary or per-chunk grid keyed by voxel cell, holding `Burning(remainingMs)`, `Wet`, `Charged`. Sparse storage matters, because at any moment almost no voxels are on fire.

### 3.2 Rules as a small table

Each rule is `(element, target) -> result`. A starting set:

| Rule | Example entry |
|---|---|
| 1. Element changes material | `Fire` + `Grass` -> start burning, then become `Ash` (or inactive) after `BurnDurationMs` |
| 1. Element changes material | `Water` + `Wood` -> `Wet` flag set (slower to ignite) |
| 2. Element changes element | `Water` + `Fire` -> extinguish; `Wind` + `Fire` -> bias spread direction |
| 3. Material cannot change material | Enforced by construction: the update loop only reads element states, never other materials |

Rule 3 is a design constraint rather than code: keep the update loop as "for each active element, apply to neighbours".

### 3.3 Update loop

1. Each tick, visit only **active element cells** (a burning list, not the whole world).
2. For each, look at the face neighbours (the reel's demo used a four-neighbour spread; a voxel world naturally suggests six) and roll against the target material's flammability.
3. Decrement burn timers, convert burnt voxels, and remove expired elements from the active list.
4. Hand burning cells to the **existing** `FireEmitter` machinery for visuals: particles, embers, point lights. The emitter becomes a renderer for the simulation instead of the simulation itself.

### 3.4 Connecting the existing systems

- **Fire to physics**: a heat field above fire lifts light bodies (the glider effect). BEPU can take this as an applied force, which the pose integrator callbacks already allow.
- **Water to fire**: `Fluids.md` volumes and rain emit `Water` elements, so extinguishing falls out of rule 2.
- **Collisions to elements**: a collision event involving a burning body applies `Fire` to the contacted voxel or entity.
- **Entities, not just voxels**: crates, enemies and asteroids would carry a material id so the same rules apply to them (VoxelShooter's `Asteroid` is an obvious test case).
- **Osmosis**: rule tables and material properties are the kind of data that can ship as a streamed knowledge package, so mods or levels can add materials without touching engine code.

## 4. Suggested first experiment

Small and testable, no new rendering:

1. Add a material id to `SpriteVoxel` (or a parallel array) with two materials: `Grass` (flammable) and `Stone` (not).
2. Add a sparse `Burning` set and the update loop above on a flat test patch.
3. Feed burning cells to a `FireEmitter` for visuals.
4. Success criterion: light one voxel of a grass patch and watch it spread and burn out, stopping at stone, with no per-patch scripting.

Then add `Water` extinguishing, then wind bias, and only then the physics lift.

## 5. Source and confidence

**What this note is based on**: an Instagram reel by the account *How It Spawns* (https://www.instagram.com/reel/Df3DLJ3lFno/). I could not get a spoken transcript. The reel's own sound is "made in code", and the text above comes from the **post description**. That description states the rules and the quoted terms were read frame by frame from the slides and demo footage of the talk below.

**Primary source (not yet read by me)**:

- "Change and Constant: Breaking Conventions with The Legend of Zelda: Breath of the Wild", Hidemaro Fujibayashi, Satoru Takizawa and Takuhiro Dohta (Nintendo), GDC 2017. GDC Vault: https://gdcvault.com/play/1024562. The chemistry engine section is about 39 to 46 minutes in, per the reel's description.

**Caveats**:

- The element/material split, the three rules and the quoted names are secondhand, via the reel. Check them against the GDC session before building on them.
- The reel's own simulation (four-neighbour spread, burn times, speed) is the creator's simplified version, and the reel says explicitly it is not Nintendo's.
- Everything in sections 3 and 4 is my proposal for BTTYEngine, not something the talk says.
- Unofficial and unaffiliated with Nintendo, as the reel itself notes.
