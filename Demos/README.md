# BTTYEngine demos

Separate DesktopGL executables that prove each engine feature before VoxelShooter adopts it. Open `Demos/Demos.slnx`.

| Project | What it is |
|---|---|
| `BTTYDemoHost` | Shared host: window, voxel effect, world, orbit camera, particles, `SimClock`, telemetry and a SpriteBatch debug overlay with a built-in bitmap font (no content font needed). |
| `FireDemo` | The existing Doom-style fire on the host. Baseline for the Chemistry demo. |

Run: `dotnet run --project Demos/FireDemo`. Keys: Space impact fire, R reset, arrows orbit, W/S zoom, Q/E raise or lower the target, Esc quit.

## Command line (every demo)

- `--seed N` simulation seed (default 1)
- `--frames N` run N frames at a fixed 1/60 s step, then exit (reproducible)
- `--screenshot PATH` write a PNG of the last frame
- `--telemetry PATH` write JSON lines (events plus a final snapshot)
- `--hash` print the simulation state hash on exit

Same seed and frame count give the same hash. Example: `dotnet run --project Demos/FireDemo -- --seed 5 --frames 240 --hash`.

## Content

`Demos/Content/Demos.mgcb` builds only the shared `VoxelEffect.fx` (taken from the game's content folder). It does not use `VoxelShooter.mgcb`, which needs the Tiled pipeline.

## Known engine quirks seen while building the host

- Top faces only light when the sun direction has a **positive** Y component (the game's default sun has a negative Y), so demos set `World.SunDirection` themselves.
- A faint groove appears along the chunk boundary of a flat floor. It looks like a pre-existing meshing or AO edge effect, not caused by the demos. Not investigated yet.
