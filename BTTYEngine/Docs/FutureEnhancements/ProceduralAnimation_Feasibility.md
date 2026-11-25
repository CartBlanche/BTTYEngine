# Procedural Animation for BTTYEngine: Feasibility and Plan

Status: Draft v0.1 (thoughts and research, not a committed spec)
Based On: https://www.youtube.com/shorts/Lk0hSBfdiJA


## 1. Short answer

Yes, the *ideas* in the transcript are achievable in BTTYEngine, and most of them are old, well-documented techniques. But the transcript describes AAA, skinned-mesh, humanoid animation. BTTYEngine has **no skeleton at all today**, so the real question is not "can we do layered procedural animation" but "what is the right rig for a voxel engine". My recommendation is a **rigid-part voxel skeleton** (each body part is its own small voxel model attached to a joint), with layered additive modifiers and a small IK toolkit on top. Skin scattering and strand hair do not translate to voxels and should be skipped or reinterpreted.

## 2. A caution about the source video

The transcript is a 60 second YouTube Short, and I could not find any primary source (GDC talk, Rockstar interview, paper) behind its technical claims.

What I could verify: Rockstar has publicly said GTA VI has roughly 600,000 animations (about double RDR2, versus about 55,000 in GTA V), reported from an interview with Rockstar North's Aaron Garbut. The same coverage quotes the line "We art-directed each individual one of them", and describes a dedicated team for NPC behaviour, which is closer to a **hand-authored** approach than the video's "procedural" framing. See sources at the end.

What I could not verify: the specific claims about "rain shiver modifier + limp modifier stacking", "runtime retargeting", "predictive finger placement" and "multi-layer skin scattering". These are plausible and match known industry techniques, but treat the video as an explainer-style summary, not documentation. The plan below stands on the published techniques, not on the video.

## 3. Mapping each claim to a known technique

| Transcript claim | Known technique | Feasible in BTTYEngine? |
|---|---|---|
| Stack base walk + shiver + limp "all simultaneously" | Layered / additive animation blending (standard in Unreal, Unity, Naughty Dog's engine) | **Yes**, cheap, high value |
| Avoid millions of clips | Modular layers + masks per body part (upper/lower body) | **Yes** |
| Fit any body type, no foot sliding ("runtime retargeting") | Skeleton-proportional retargeting + foot IK. Ubisoft's IK Rig, Hecker's Spore system | **Yes**, simpler for voxel rigs than for meshes |
| Predictive finger placement on objects | Hand IK to authored grip anchors on the held item | **Yes**, via grip sockets, no prediction needed at voxel scale |
| Smooth transitions | Inertialization / dead blending (Holden) | **Yes**, small amount of code |
| Natural locomotion without authoring every case | Motion Matching (Clavet, For Honor), Learned Motion Matching (Holden et al.), PFNN | **Later / optional**, needs mocap data and tooling |
| Skin subsurface scattering | Screen space SSS | **No**, voxels have no skin; could fake with shader rim and tint |
| Strand-based hair in wind | Strand simulation | **Reinterpret**: voxel hair/cloth as a short chain of spring-driven voxel chunks |

## 4. Where BTTYEngine is today

From the repo:

- `VoxelSprite` holds a list of `AnimChunk`s: **flipbook animation**. Each frame is a full voxel volume, with `CurrentFrame` and `FrameRate`. There are no bones, no transforms per part, no blending.
- `VoxelWorld` / `Chunk` render static voxel terrain.
- `PhysicsManager` wraps BEPU 2.4 (rigid bodies and collision events).
- Cameras, input, particles, fire, 3D audio exist; no animation system, no IK.

Consequence: every technique in section 3 first needs a **skeleton and a pose representation**. That is the foundation work. The flipbook approach also explains why variation is expensive: N states times M variants multiplies frame counts, which is exactly the "millions of files" problem the video describes.

## 5. Proposed architecture

### 5.1 Rigid-part voxel skeleton (foundation)

- A `VoxelRig` is a tree of joints. Each joint has a local transform (position, rotation, scale) and optionally one `VoxelSprite` "part" (head, torso, upper arm, forearm, hand, thigh, shin, foot, tail, wings, etc.).
- Draw each part with its joint's world matrix. The existing voxel mesh and effect path should work with a per-part world matrix. This is the biggest unknown and needs a spike to confirm (see section 7).
- Authoring: export parts from MagicaVoxel as separate `.vox` files (the existing VoxToBvx tool already converts them), plus a small rig description file (joint names, parent, offsets, part per joint).
- Accept that rotated voxel parts look "voxel-rotated" (like Minecraft models). That is a style fit for this engine, not a defect. Skinned, deforming voxels are not worth pursuing.

### 5.2 Pose and clips

- `Pose` = array of local joint transforms. `AnimationClip` = keyframes per joint (authored in a small editor, or procedurally generated, or imported from glTF/BVH for mocap-derived clips).
- Sampling a clip gives a `Pose`. Blending two poses is per-joint lerp/slerp.

### 5.3 Layers and modifiers (the video's core idea)

- `AnimLayer` = clip or procedural generator + weight + body-part mask + blend mode (override or additive).
- **Additive** clips are stored as a delta from a reference pose, so a limp or shiver can be added on top of any base walk.
- Procedural modifiers need no clip at all, for example:
  - `ShiverModifier`: small high-frequency noise on spine/shoulder rotation, strength from a "cold/wet" value.
  - `LimpModifier`: shortens one leg's stride and adds a pelvis drop on that side's footfall.
  - `BreathingModifier`, `LookAtModifier` (head/eyes toward a target), `LeanModifier` (velocity-based lean).
- State drives weights (health, weather, encumbrance, mood). That is where the combinatorial saving comes from: a few layers instead of a clip per combination.

### 5.4 Retargeting for varied bodies

- Author clips against a **reference skeleton with normalized proportions**. At runtime, scale translation channels by the target's bone-length ratios and keep rotations as is. For voxel rigs this is a few lines of code.
- Run **foot IK** afterwards to plant feet, which is what removes foot sliding: lock the foot at ground contact, solve the leg with two-bone IK. Stride length should also adapt to leg length, otherwise a short character slides.
- For truly different skeletons (quadruped vs biped), use a joint-name mapping table, like Ubisoft's IK Rig idea (below).

### 5.5 IK toolkit

- Two-bone analytic IK for legs and arms (closed form, cheap, stable).
- FABRIK for longer chains (tails, tentacles, spines, ropes). Iterative, simple, no matrices.
- **Grip sockets**: items (guns, steering wheels, tools) carry named anchor points for left and right hand. Hand IK targets those anchors. This delivers the "hands wrap perfectly around the weapon" result without any prediction, and it is the standard approach. It fits this repo directly, since VoxelShooter has weapons.

### 5.6 Transitions

- **Inertialization / dead blending** (Holden): at a transition, record offset and velocity relative to the new target and decay it with a spring. No need to run two animations at once, and it feels natural. Cost is trivial per joint.

### 5.7 Physics coupling (BEPU)

- Keep animation kinematic by default (it drives the character's parts).
- Optional later: ragdoll on death by creating BEPU bodies and constraints per part, blending from animation to ragdoll (partial ragdoll for hit reactions). This builds on the existing physics wrapper.

### 5.8 Secondary motion: "hair and cloth"

- Chain of voxel chunks driven by spring or verlet simulation, with wind as a force. This is the voxel-appropriate version of "strand hair that catches the wind", and it reuses the same chain solvers as the IK work. The Fire and Particle systems already show the style of cheap, stylised simulation the engine favours.

## 6. Research to leverage

All of these are real, published, and relevant:

- **Motion Matching** (Simon Clavet, Ubisoft, GDC 2016, "Motion Matching and The Road to Next-Gen Animation"): search a mocap database every frame for the pose and trajectory that best continues the current motion. First shipped at scale in For Honor. Needs mocap data and a feature database. Probably overkill for a voxel game, but worth knowing.
- **Learned Motion Matching** (Holden, Kanoun, Perepichka, Popa, SIGGRAPH 2020, ACM TOG 39(4)): replaces the database search with neural networks so memory use stays small.
- **Phase-Functioned Neural Networks** (Holden, Komura, Saito, SIGGRAPH 2017): learned locomotion on terrain, using a phase variable to switch network weights.
- **IK Rig: Procedural Pose Animation** (Alexander Bereznyak, Ubisoft, GDC Vault): share animations between characters and modify them at runtime. The closest published match to the video's "retargeting + modifiers" claim.
- **Real-time Motion Retargeting to Highly Varied User-Created Morphologies** (Chris Hecker et al., SIGGRAPH 2008, Spore): animation stored in a morphology-independent form and solved with IK at runtime. Most relevant for "any body shape".
- **FABRIK** (Aristidou and Lasenby, Graphical Models 73(5), 2011): fast iterative IK on joint positions, widely used in game engines.
- **Dead Blending / Inertialization** (Daniel Holden, theorangeduck.com): simple, modern transition method; also supported as nodes in Unreal Engine.

I have not read the full text of the papers above, only abstracts and summaries from search results. Before implementing any of them I should read the primary source.

## 7. Phased roadmap

| Phase | Deliverable | Risk | Notes |
|---|---|---|---|
| 0 | **Spike:** draw two `VoxelSprite` parts with independent world matrices | Low-medium | Confirms the renderer can transform per part. Gate for everything else. |
| 1 | `VoxelRig`, `Pose`, `AnimationClip`, clip sampling and pose blending | Low | Replaces flipbook for characters. Keep flipbook for simple props. |
| 2 | Layers, masks, additive blending, first modifiers (breathing, shiver, lean) | Low | This alone delivers most of the video's promise. |
| 3 | Two-bone IK, foot planting, grip sockets for weapons | Medium | Needs ground queries (the voxel world or BEPU raycast). |
| 4 | Inertialization transitions, proportional retargeting | Low | Small code, big feel improvement. |
| 5 | FABRIK chains, spring-driven hair/cloth/tails | Medium | Reuses solvers. |
| 6 | Ragdoll blend via BEPU | Medium-high | Constraint tuning is fiddly. |
| 7 | (Optional) Motion Matching experiment | High | Needs data, tooling, and a clear gameplay need. |

Phases 0 to 2 are the "is this worth it" decision point. If a stacked walk + limp + shiver on a rigid-part voxel character looks good, continue.

## 8. Is the goal possible at all?

- **Layered, procedural, state-driven animation with IK and retargeting:** yes, comfortable for a small team, and well suited to a voxel style.
- **Matching GTA VI's actual fidelity:** no, and not the goal. That result comes from huge mocap budgets, hand art direction (600,000 animations by Rockstar's own account) and a skinned-mesh pipeline.
- **Biggest risks:** (1) per-part transforms in the current voxel renderer, (2) authoring tools: a rig and clip editor is real work, and (3) scope creep into Motion Matching before layers and IK are proven.

## 9. Open questions for the project owner

1. Which characters need this first: the player, enemies in VoxelShooter, or both? Asteroids and ships suggest simple rigs may be enough at first.
2. Should characters be humanoid only, or also creatures (dragon, from the recent commits)? That affects how generic the retargeting must be.
3. Preferred authoring path: code-defined procedural clips first, or an in-engine keyframe editor?
4. Appetite for a ragdoll or hit-reaction system in this game?

## Sources

- [Rockstar art-directed 600,000 animations (Creative Bloq)](https://www.creativebloq.com/news/rockstar-art-directed-600-000-animations-so-that-gta-6s-passers-by-feel-like-real-people)
- [GTA 6 NPCs have about 600,000 animations (PC Gamer)](https://pcgamer.com/games/grand-theft-auto/gta-6s-npcs-have-about-600-000-animations-as-well-as-personality-traits-that-take-demographic-and-professional-variables-into-account)
- [GTA 6 "well over" 600,000 animations, double RDR2 (GamingBolt)](https://gamingbolt.com/grand-theft-auto-6-features-well-over-600000-animations-double-of-red-dead-redemption-2)
- [IK Rig: Procedural Pose Animation (GDC Vault)](https://gdcvault.com/play/1022984/IK-Rig-Procedural-Pose)
- [Real-time Motion Retargeting to Highly Varied User-Created Morphologies (Chris Hecker)](https://www.chrishecker.com/Real-time_Motion_Retargeting_to_Highly_Varied_User-Created_Morphologies)
- [Motion Matching and The Road to Next-Gen Animation (GDC Vault)](https://www.gdcvault.com/play/1022985/Motion-Matching-and-The-Road)
- [Learned Motion Matching (paper PDF)](https://www.theorangeduck.com/media/uploads/other_stuff/Learned_Motion_Matching.pdf)
- [Learned Motion Matching (Ubisoft La Forge)](https://www.ubisoft.com/en-us/studio/laforge/news/3NWqwcMU9lMfumgfPAEfka/learned-motion-matching)
- [Phase-Functioned Neural Networks for Character Control (paper PDF)](https://www.ipab.inf.ed.ac.uk/cgvu/phasefunction.pdf)
- [FABRIK (Andreas Aristidou)](https://www.andreasaristidou.com/FABRIK)
- [Dead Blending (Daniel Holden)](https://theorangeduck.com/page/dead-blending)
- [Dead Blending node (Unreal Engine docs)](https://dev.epicgames.com/documentation/unreal-engine/animation-blueprint-blend-nodes-in-unreal-engine)
