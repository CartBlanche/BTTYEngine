# BTTYEngine demos

Separate DesktopGL executables that prove each engine feature before VoxelShooter adopts it. Open `Demos/Demos.slnx`.

| Project | What it is |
|---|---|
| `BTTYDemoHost` | Shared host: window, voxel effect, world, orbit camera, particles, `SimClock`, telemetry and a SpriteBatch debug overlay with a built-in bitmap font (no content font needed). |
| `ChemistryDemo` | **Burn and Douse**: a grass field with a stone wall (and a gap), a wooden fence, a straw hut and trees. Every spread, stop and burn-out comes from `Demos/Defs/*.json`. |
| `FluidsDemo` | Cellular water on voxel terrain: a spring on a hill runs down a carved channel into a lake and out through an outlet. Pour with the mouse, dig with the other button and watch the water follow. |
| `AnimationDemo` | **The voxel puppet** (the Animation go/no-go spike): a 13-part humanoid turning about real pivots, walking, waving, with a crowd of 1, 25 or 100 and a built-in benchmark. |
| `WildfireDemo` | **Everything joined** on a 64 x 64 level: the river-and-lake terrain, groves, a fence, a straw hut and floating crates. Fire stops at water, water puts fire out and gets boiled to steam, rain feeds the river, and you can dig, ignite, rain petrol or call a meteor. The bridge between the Chemistry and Fluids demos. |
| `OsmosisDemo` | Capabilities from the world: walk up to a pistol, rifle, stairs and chair and gain what their JSON packages offer; overlapping sources are resolved and explained on screen. |
| `ArmedDemo` | **Osmosis drives the animation** (A4.6): pick up a pistol or rifle and the package's `animationTags` and `ikHints` raise the arms and put both hands on the weapon's grips; drop it and the arms ease down after the linger time. The adult and a child (shorter arms) use the same packages. |
| `HeroWorldDemo` | **A hero in a world** (phases 1 to 4 of 5): walk over terrain with stairs (each foot planted on the voxel beneath it), sit in a chair (offered by an Osmosis package only when near it), and pick up, swap, drop and fire a pistol, a rifle and a torch stick, all Osmosis packages. A stream flows through the west side with three wooden crates floating down it; wading slows the hero, the current nudges them, and each body part that goes under the surface gets wet (darker and bluer, dripping) and dries over about 30 seconds. A stone-padded campfire burns permanently (it lights and dries things); hold the torch stick over its flames to light it, and drop a lit torch on the grass (G) to start a grass fire that spreads until the stream, the stone or the plateau stops it. Water puts the torch out, and the wet hero dries up to ten times faster beside the fire, steaming. R rebuilds the world. A grenade follows in the last phase. |
| `FireDemo` | The existing Doom-style fire on the host. Baseline for the Chemistry demo. |

Run: `dotnet run --project Demos/AnimationDemo`, `Demos/ArmedDemo`, `Demos/HeroWorldDemo`, `Demos/WildfireDemo`, `Demos/ChemistryDemo`, `Demos/FluidsDemo`, `Demos/OsmosisDemo` or `Demos/FireDemo`.

AnimationDemo keys: 1, 2 and 3 pick 1, 25 or 100 puppets, M switches between one draw call per part and CPU batching, J shows joint markers (one puppet). Layers, each easing in and out over about a third of a second: N walk or idle (the base motion), R raise a hand and wave (right arm only, over whatever the legs are doing), L limp (left leg), K cycles the condition preset (none, then every preset in `humanoid.modifiers.json`: shiver, drunk and zombie at the moment; add or remove entries there and the list follows), B breathing, T stoop (an additive clip), C shows a child beside the adult (hidden at first: the same animation retargeted onto `child.json`, and V makes the child's steps faster to match the shorter stride), I switches between a cross-fade and hard cuts hidden by inertialization (switch N or R and watch the joints keep moving instead of popping), F plants the feet with two-bone IK (a step block sits in front; the walking foot lands on it), G grips a sword in the right hand. The overlay lists which layers are on and their weights. Flags: `--bench --frames 1450` measures every combination and prints a table; `--zoom N`, `--count N`, `--per-part`, `--idle`, `--wave`, `--limp`, `--condition NAME` (a preset id from that file, or `none`), `--stoop`, `--feet`, `--inertia`, `--child`, `--stride`, `--hold`, `--gizmos`, `--no-hud`, `--baked` (bake the humanoid to the model format and play the reloaded copy; the overlay shows size and times) and `--model FILE.bvm` (play a baked file in place of the JSON humanoid).

ArmedDemo keys: W and S walk, A and D turn (the camera zooms with Z and X here, since W and S are taken), F picks up the weapon within reach and G drops it, C swaps the adult for the child. The overlay lists the grants, the animation tags in use, tags with no art on this rig (listed, not an error) and each hand's socket and weight. Flags: `--child`, `--hold pistol1|rifle1` (start holding it). What a tag or hint means on a rig lives in `Defs/clips/humanoid.bindings.json`.

HeroWorldDemo keys: W A S D walk relative to the camera, F picks up the nearest item within reach (swapping with the one in hand), or sits in the chair when it is granted (and stands again; moving also stands), G drops, Space fires a held gun at the rate its package sets, arrows orbit, Z and X zoom. Flags: `--sit`, `--hold pistol1|rifle1|stick1`, `--fire` (keep firing), `--auto` (walk east up the stairs), `--wade` (start east of the stream and walk through it), `--cam yaw,pitch,dist,x,z` (fixed camera) and `--water-report` and `--warmup N` (water depth along the stream), `--at x,z`, `--walk dx,dz`, `--lit`, `--wet`, `--drop-at N` and `--reset-at N`, for screenshots and checks.

WildfireDemo keys: Space starts and resets, LMB ignites the voxel under the mouse, hold RMB for the rain cloud (1 water, 2 petrol; water rain also adds to the water on the ground), M launches a burning meteor, hold G to dig, F toggles the spring, O opens and shuts the outlet, V cycles the wind, - and + change the spread rate, P pauses. `--auto` runs a script (fire in the east, a meteor into the west grove, then rain).

OsmosisDemo keys: Space starts and resets, hold RMB to walk towards the cursor, F picks up the nearest item within reach and G drops it (picking up and dropping are baseline abilities; a held item keeps its source in contact, which the weapon packages require), LMB fires (only while a held weapon grants `weapon.fire`, with that package's cooldown), 2 toggles the `grounded` flag, 3 enables or disables the stairs, 4 enables or disables the rifle, C sits on the chair (needs `interact.sit`, claims the chair's reserved slot, and swaps your `standing` flag for `seated`, which switches off everything that needs standing and makes the chair offer `interact.stand`), P pauses. The stairs grant `movement.stairs.up`: with it the character hops up one voxel step at a time; without it (stairs disabled, `grounded` off, or out of range) anything higher than a small bump stops it, and the overlay says why. Rings show each source's enter radius (bright) and exit radius (dim); green means active, orange lingering, red inactive. `--auto` walks a scripted loop through every source.

FluidsDemo keys: Space starts and resets, hold LMB to pour water at the cursor, hold RMB to dig, F toggles the spring, D opens and shuts the outlet, B drops a body at the cursor and N cycles its type (wooden crate floats, stone block sinks, beach ball rides high and rolls, and bodies are carried along by flowing water), P pauses. `--auto` starts with the spring on. Scripted runs (`--frames`) now skip vsync and real-time waiting, so they finish in seconds.

In VS Code: Terminal > Run Task lists `Run <name> Demo (Release, for recording)` for every demo (a Release build without the debugger, steadier for screen capture), and Run and Debug lists `Demo: ...` launch entries. From a shell: `dotnet run -c Release --project Demos/<Name>Demo`.

Keys, all demos: arrows orbit, W/S zoom, Q/E raise or lower the target, Tab shows every counter and recent event, H hides the whole HUD (for video capture), Esc quits. The keys are also listed on screen, one per line, down the right side.
FireDemo: Space impact fire, R reset. ChemistryDemo (Space starts the run, and pressing Space again resets everything to the initial state and waits; P pauses): left click ignites the voxel under the mouse, a rain cloud follows the mouse and hold right click makes it rain onto the first voxel below each drop (1 water, 2 petrol; petrol soaks cells so they ignite far more easily), - and + change the game-wide spread rate, M launches a burning meteor at the point under the cloud (crates, drawn as cubes, catch fire from burning grass and burn out), wet voxels tint blue, petrol-soaked ones purple and burning ones orange (the tint clears as they dry or evaporate), V cycles the wind (none, east, west, south, north), P pauses. Chemistry-only flags: `--defs DIR` (default: the copied `Defs/`), `--auto` (ignite at frame 5, water cloud from frame 90 to 130), `--auto-petrol` (petrol on a strip, then ignite), `--auto-meteor` (a meteor strikes at frame 5), `--reset-at N`.

## Command line (every demo)

- `--seed N` simulation seed (default 1)
- `--frames N` run N frames at a fixed 1/60 s step, then exit (reproducible)
- `--screenshot PATH` write a PNG of the last frame
- `--telemetry PATH` write JSON lines (events plus a final snapshot)
- `--hash` print the simulation state hash on exit

Same seed and frame count give the same hash. Example: `dotnet run --project Demos/ChemistryDemo -- --seed 3 --auto --frames 200 --hash` prints `hash f829bc1ec138e523 tick 399`.

## Content

`Demos/Content/Demos.mgcb` builds only the shared `VoxelEffect.fx` (taken from the game's content folder). It does not use `VoxelShooter.mgcb`, which needs the Tiled pipeline.

## Known engine quirks seen while building the host

- Top faces only light when the sun direction has a **positive** Y component (the game's default sun has a negative Y), so demos set `World.SunDirection` themselves.
- A faint groove appears along the chunk boundary of a flat floor. It looks like a pre-existing meshing or AO edge effect, not caused by the demos. Not investigated yet.
