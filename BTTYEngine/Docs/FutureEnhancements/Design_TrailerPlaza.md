# Design: the shop plaza set (beat 9)

Status: **P1 built** (2026-12-08, section 10); the rest is design.
Related: [Goal_VoxelTrailer.md](./Goal_VoxelTrailer.md), [Design_BottleSlice.md](./Design_BottleSlice.md), foliage field notes in [EnginePlan_Master.md](./EnginePlan_Master.md).
Reference: the owner's screenshots for beat 9 (copyrighted; not in the repo).

## 1. What you see when it is done

A dusk plaza between shops, wet and overgrown. The hero runs past a waist-high planter, takes the bottle off it, throws it at an enemy coming out of the haze, takes the stunned enemy as a shield (later work), and backs off while an archer shoots from a raised, broken slab with a wrecked car on it.

## 2. What is in the set

| Element | Notes from the reference | Built as |
|---|---|---|
| Ground | Cracked wet paving, puddles, moss, weeds at the edges | World voxels |
| Shopfronts, two or three sides | Dark doorways, windows, a sign band, ivy | World voxels for mass; fine props for frames, signs, ivy |
| Pergola | Rusted square posts, a grid of beams overhead, hanging ivy | Fine prop |
| Planters | Waist high, long and round, grass in them; one holds the bottle | Fine prop, solid |
| Raised broken slab and wrecked car | The archer's perch, at the far end | Slab: world voxels. Car: fine prop |
| Backdrop | Tall dim buildings lost in haze | Coarse world voxels, never walked on |
| Grass and ferns | Thick along edges and in planters | Foliage tufts (section 4) |
| Light and air | Overcast blue dusk, haze, no strong light sources, rain or damp | Fog, ambient, rain |

Shop names are our own. Nothing is copied from the reference's signs.

## 3. Scale and size

The hero is 2.9 units tall, so a real metre is about 1.6 units. A world voxel (0.5) is about 31 cm and a fine cell (0.11, as the throne uses) about 7 cm.

- **World:** `new VoxelWorld(6, 3, 4)`: 96 x 48 x 128 voxels, 48 x 24 x 64 units (about 30 x 40 m of ground with backdrop).
- **Rule:** anything the close camera passes or a character touches is a fine prop. At 31 cm, world voxels look like building blocks from over the shoulder.

## 4. What the engine does today, and what is missing

Read from the code on 2026-12-08. Costs are not yet measured.

| Need | Today | Proposal |
|---|---|---|
| Haze | None. Clear colour only | Distance fog (and a height term) in `VoxelEffect.fx`, off by default |
| Drawing a large scene | Every chunk and part is re-sent each frame (`DrawUserIndexedPrimitives`); the demo host culls nothing | Static vertex and index buffers with an owner that disposes them; frustum culling |
| Chunk detail | A chunk stops at 8191 quads and silently drops the rest | Count and report it; keep dense detail in props |
| Fine props | Demo code only (the throne): tiles, collision boxes and walk blocking by hand | Engine `VoxelProp`: cells (from `.vox` or code), meshes, collision boxes, blocked footprint, material |
| Items on props | A thrown item that settles is put on the terrain height, not on what it lies on | Resting height from the physics body |
| Grass and ferns | None | Voxel tufts baked into static buffers, swayed by wind in the vertex shader; bending round characters later |
| Rain | `RainCloud`: a small cloud of up to 400 drops, demo code | A rain volume that follows the camera, drawn as thin voxel streaks, with splash tiles |
| Wet ground | Tint only | First: darker surfaces and a sky glint. Later, if wanted: reflecting puddles |
| Lights | Sun, ambient, 8 point lights, baked corner shading, no shadows | Enough for the plaza. Shadows are decided for the parking structure and store |
| Camera | Orbit demo camera, closest distance 5 | Over the shoulder shots (a third person camera exists in the engine; fit unchecked) |

**Graphics profile.** The demos build for Reach. Everything above stays within Reach. Shadow maps, reflections or instanced grass would likely want HiDef; that is a separate question for the owner when we get there, and nothing here changes the profile.

**The shared shader.** `VoxelEffect.fx` is also the side-scroller's. New terms default to off, and the game and existing demos must draw exactly as before (screenshot comparison, as for B1).

## 5. Shape of the code

```
Demos/BottleDemo/            the set's layout, as code to begin with
BTTYEngine/Props/            VoxelProp (data and meshes), PropPlacement
BTTYEngine/Rendering/        StaticMesh (owns buffers), Atmosphere (fog), RainVolume, FoliagePatch
```

Layout is data (a list of placements and box fills) held in code until a second set shows what a file format needs. Prop models are generated in code first; a `.vox` made by an artist can replace any of them through `VoxFile`.

## 6. Build order

Each step ends with something to look at, a screenshot and a frame time.

| Step | What | Size |
|---|---|---|
| P1 | `BottleDemo` with a grey-box plaza: ground, walls, pergola, planters, slab; the walking hero; **measure** frame time, quads and load time | M |
| P2 | Static buffers and culling, if P1's numbers ask for them; fog and dusk light | M |
| P3 | `VoxelProp`; replace grey boxes with fine planters, pergola, shopfronts, car | L |
| P4 | Foliage tufts and wind | M |
| P5 | Rain, splashes, wet look | M |
| P6 | Camera shots for beat 9 | S to M |

P1 needs the drawn body (animation layers, foot planting, pose bends) moved out of Hero World so two demos can share it. That move is its own change, checked for no change in behaviour like B1.

**Fit with the bottle slice:** B2 and B3 (move and throw), then P1 (which creates `BottleDemo`), then B4 to B6 in the grey box. P2 to P6 follow, or run between slice steps.

## 7. Risks

- **Looks.** Haze, wet light and foliage carry the reference's mood; grey boxes will look flat until P2 to P5. Judge the voxel look after P3 and fog together, not before.
- **Performance.** Unknown until P1. Foliage and ivy are the likely cost.
- **Frame budget on mobile** is not considered here: the trailer is captured on desktop.

## 8. Not in this set

Enemy and hero art (backpack, bow, clothing), the human shield, arrows that stick, blood, breaking glass, sound.

## 9. Tests

Headless: prop meshing and collision boxes match the cells; blocked footprint stops walking; rain volume and wind allocate nothing per step; the layout builds the same twice. By eye: screenshots per step against the reference. Unchanged: the game and the other demos draw identically with the new shader terms off.

## 10. Build log

### P1 grey box (built 2026-12-08, owner has not tried it)

- The drawn body moved out of Hero World first: `Characters/CharacterFigure` (rig, idle, walk and item layers, arm and leg chains, held item frame, feet on the ground), `ThrowAction.Carry`, `MovingPickup.Between`; `DemoProps` and `Aiming` in the demo host. Hero World's poses were identical on every frame of 24 scripted runs.
- `Demos/BottleDemo`: `Plaza.cs` (the layout as code), the hero on the fixed clock, the moving and standing pick-up, the throw, three bottles on planters, Backspace puts them back. Flags: `--at --walk --run --press-f-at --throw-at --aim --cam --frames --screenshot --stats`.
- Long planters lie along the plaza so they can be run past.
- Measured on the owner's Mac, one scripted run, 1280 x 720, vsync off: about 41,500 world quads, about 1.4 to 1.9 ms a frame, 160 ms to build the scene (meshing not included). So P2's static buffers are not urgent.
- Not there yet: fog, props, foliage, rain, enemy, shattering, the scripted sequence.

