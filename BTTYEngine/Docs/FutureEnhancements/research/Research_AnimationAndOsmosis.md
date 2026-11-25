# Research: Voxel Character Animation and the Osmosis System

Status: Research note, 2026-11-25. Read-only investigation; no engine code was changed.
Companion docs: `../ProceduralAnimation_Feasibility.md`, `../Osmosis.md`.

Confidence legend used below:
- [V] verified against a primary source page I actually fetched (cited).
- [S] seen only in search-result snippets or a secondary page; plausible, not read in full.
- [A] my own analysis from reading the repo or from general engineering judgement; no external source.

---

## 1. Summary and recommendation

1. **The renderer already supports per-part world matrices.** The "biggest unknown" in `ProceduralAnimation_Feasibility.md` section 7 (Phase 0) is largely answered: `Hero.Draw` draws two chunks of one sprite with two different world matrices (`VoxelShooter/Core/Hero.cs:197-214`), and the turret draws a second, independently rotated chunk (`VoxelShooter/Core/EnemyController.cs:172-186`). `VoxelEffect.Apply(world, view, proj)` (`BTTYEngine/VoxelEffect.cs:81-92`) takes any matrix per call. A rigid-part skeleton needs one new thing in the render path: a **per-part pivot** (the .bvx header has pivot fields that the loader ignores and VoxToBvx writes as zero). [A, from code]
2. **Build the rig and layers first, in this order:** Phase 0 puppet (2 days), then pose/clip/layer/mask/additive blending with unit tests (4 days), then two-bone IK with foot planting and weapon grip sockets (5 days), then inertialization (2 days). These are all well-documented, cheap techniques.
3. **Defer Motion Matching and Learned Motion Matching.** They need mocap-scale data, a feature database or trained networks, and tooling that a small voxel game does not have. Hand-authored clips plus layers plus IK reach the target look at a fraction of the cost. [A, supported by sources in section 4]
4. **Osmosis is a sound design that maps onto known patterns** (Sims-style object-authored behaviour, Unreal Smart Objects, GAS tag/grant model), but it is closer to a *capability grant set* than to a smart-object *claim* system. Its weakest points are not conceptual but specification gaps that will bite determinism (section 5.4). Fix those on paper, then build the resolver as a **pure function with no engine dependencies** and test it headless, before touching rendering or input.
5. **Tooling value ranking:** (1) in-engine pose/clip preview viewer with live scrubbing, (2) Osmosis package validator plus resolver explain trace (CLI and overlay), (3) VoxToBvx/VoxSplit rig export (pivot plus named parts), (4) a full keyframe clip editor (do later, only if procedural clips prove insufficient).
6. **Biggest risks:** authoring burden of clips, visual quality of rotated rigid voxel parts (seams, aliasing), Osmosis scope creep into general AI, and the repo's per-draw `DrawUserIndexedPrimitives` path on mobile targets.

---

## 2. Findings: topic 1, rigid-part voxel skeleton rendering in MonoGame

### 2.1 What the code does today (all [A], read from the repo)

| Question | Answer | Where |
|---|---|---|
| Can one sprite chunk be drawn with an arbitrary world matrix? | Yes. Every character already does this. | `EnemyController.cs:157-168` (enemy world = camera.WorldMatrix * RotX * RotY * RotZ * Scale * Translation) |
| Can two chunks of the same character be drawn with different matrices in one frame? | Yes, already done twice. Hero ship vs orb: `Hero.cs:203-214`. Turret base vs barrel: `EnemyController.cs:172-186`. Projectiles: `ProjectileController.cs:62-71`. | see left |
| How does the shader get the matrix? | `Apply` sets `WorldViewProj`, `World`, `WorldInverseTranspose`, then `Passes[0].Apply()`. Sun and point-light parameters are set once per frame in world space, so a per-part `World` lights correctly. | `VoxelEffect.cs:81-92`, `VoxelShooter.cs:480-488` |
| Is Apply expensive? | It does a `Matrix.Invert` and `Transpose` per call (`VoxelEffect.cs:87-88`). Trivial for tens of parts per frame; measure before scaling to hundreds. | same |
| What is the mesh origin? | `AnimChunk.UpdateMesh` re-centres geometry on the **box centre**: `meshCenter = size*SIZE/2 - HALF_SIZE` (`AnimChunk.cs:62`, used at `:72`). | `AnimChunk.cs:62-72` |
| Is the .bvx pivot used? | **No.** The header documents PivotX/Y/Z at bytes 16-21 (`BvxLoader.cs:16-18`), but the loader reads only size, frame count and frame rate (`BvxLoader.cs:62-66`). `VoxToBvx` writes zeros (`Tools/VoxToBvx/Program.cs:227-230`). | see left |
| How are meshes submitted? | `DrawUserIndexedPrimitives` with managed arrays each draw (for example `EnemyController.cs:168`). No `VertexBuffer`/`IndexBuffer` caching. Indices are `short`. | `AnimChunk.cs:20-21`, `:91` |
| Does the sprite mesh get ambient occlusion? | No. World `Chunk` computes AO (`Chunk.cs`, `CalcAO`); `AnimChunk` uses one flat colour per voxel. Characters will look flatter than terrain. | `AnimChunk.cs:74` vs `Chunk.cs:126-131` |
| Is there per-voxel logic tied to the un-rotated sprite? | Yes: `Enemy.cs:138` reads `AnimChunks[CurrentFrame].Voxels[x,y,z]` in sprite space (for destruction or hit effects). Rotating parts breaks any code that assumes the sprite is axis-aligned at the entity position. | `Enemies/Enemy.cs:138` |

### 2.2 What must change (honest list)

Must change (small):
1. **Pivot support.** Add `Pivot` (Vector3, in voxel units) to `VoxelSprite`; parse it in `BvxLoader` (header bytes 16-21 already reserved and documented); make `VoxToBvx` emit it. Because `UpdateMesh` centres on the box centre, a joint's local matrix must include `Translate(-(pivot - boxCentre) * Voxel.SIZE)` before the rotation. Alternative with no loader change: author each part so its joint sits at the box centre (wasteful, constraining). [A]
2. **A `Rig` / `Pose` layer** that computes one world matrix per part (parent chain, local TRS) and a draw loop: `SetTint`, `Apply(partWorld, view, proj)`, `DrawUserIndexedPrimitives(part chunk)`. The loop is a copy of the existing turret pattern. [A]
3. **Treat `camera.WorldMatrix` as a root model-space basis.** Existing code multiplies it first (`EnemyController.cs:157`). Every camera class sets it to `Matrix.CreateWorld(Zero, Forward, Up)` or identity (`Camera/*Camera.cs`), and `CameraTransitionManager.cs:116` lerps it during transitions. Apply it once at the rig root and not per joint. I did not verify what each camera's `WorldMatrix` evaluates to numerically; the Phase 0 spike should print it. [A]

Should change (before many characters or mobile):
4. **Cache GPU buffers per part chunk.** `DrawUserIndexedPrimitives` re-copies vertices every call. Fine for a puppet demo; on the Android/iOS projects in the solution it will matter once there are dozens of characters. Not a blocker. [A]
5. **Hit tests on animated parts.** Use BEPU shapes per part (the physics wrapper exists, `Physics/PhysicsManager.cs`) or transform the query point by the inverse part matrix into sprite space. [A]
6. **Gaps at bent joints.** Rigid boxes rotated about a pivot reveal gaps and clip through each other. Overlap voxels at joints in the art, or accept the "Minecraft look". Voxel-art convention, not a renderer defect. [A]

Not needed:
- No skinning shader, no bone-weight vertex format. `VertexPositionNormalColor` (`Voxel/VertexPositionNormalColor.cs`) stays unchanged. [A]

### 2.3 Authoring pipeline: it is closer than the feasibility doc assumes

- MagicaVoxel `.vox` v200 stores a scene graph with `nTRN` (transform; attributes `_name`, `_hidden`; per-frame `_t`, `_r`, `_f`), `nGRP`, `nSHP`, and supports per-frame transform keys. [V] https://github.com/ephtracy/voxel-model/blob/master/MagicaVoxel-file-format-vox-extension.txt
- `Tools/VoxSplit/Program.cs` already parses `nSHP` and `nTRN` (lines ~105-253, reading `_name` and `_t`) and splits a scene into separate files. [A] So named parts exist today. What is missing is **parent/child hierarchy plus joint pivot export** into a small rig sidecar file (JSON), and pivot in .bvx.
- Related open-source reference for what a runtime animation library should offer (sampling, blending, additive, partial blending, two-bone IK, look-at, foot IK samples; C++, MIT): [V] https://guillaumeblanc.github.io/ozz-animation/ . Useful as a design checklist, not as a dependency (C++).

Verdict for topic 1: Phase 0 can start immediately and the risk is **low**, lower than the feasibility doc's "low-medium". Confidence high (direct code evidence); the only unverified item is visual quality, which a demo answers.

---

## 3. Findings: topic 2, blending, masks, inertialization, IK, retargeting

### 3.1 Layered and additive blending, masks

- Unreal exposes this as `Layered Blend per Bone` (masked blend over a chosen bone subset, branch filter or blend mask) and `Apply Additive` (adds an additive pose onto a base by alpha). [S, official docs index seen via search] https://dev.epicgames.com/documentation/unreal-engine/animation-blueprint-blend-nodes-in-unreal-engine
- Unity: animator layers are Override or Additive, each with an Avatar Mask choosing which body parts receive the layer; additive clips store change relative to a reference pose. [S] https://docs.unity3d.com/2022.3/Documentation/Manual/AnimationLayers.html
- Both engines agree on the model: `finalPose = base; for layer in layers: pose = Blend(pose, layer.pose, layer.weight * mask[joint])` with additive layers computed as `pose.rotation = pose.rotation * slerp(identity, delta, w)` and `pose.translation += w * deltaT`. [A: standard formulation, consistent with the above docs]
- Fit for BTTYEngine: trivially cheap (per joint lerp/slerp, a rig has 10 to 30 joints). Additive delta clips must be authored relative to a reference pose (frame 0 of the clip, or a bind pose); the engine computes `delta = clip(t) - ref` at load time. [A]
- Masks: store a `float[] weight` per joint, built from named joint subtrees ("spine and up", "left arm"). Hierarchical rigs make masking by subtree natural. [A]

### 3.2 Inertialization and dead blending

- Bollo, "Inertialization: High-Performance Animation Transitions in Gears of War", GDC 2018. Claim: blended transitions evaluate both states, roughly doubling animation cost during the transition; Gears of War 4 replaced them with inertialization applied as a post-process, evaluating only the target. Talk covers vector and quaternion math. [V] https://www.gdcvault.com/play/1025331/Inertialization-High-Performance-Animation-Transitions
- Holden, "Dead Blending": a variant. Standard inertialization stores the pose difference and decays it, needing both animations plus velocities at the transition moment. Dead blending keeps only the source pose and velocity, extrapolates it, and cross-fades into the destination. Stated limitations: long extrapolations produce unrealistic poses; foot sliding and a mushy feel can appear; sign-tracked slerp is needed. [V] https://theorangeduck.com/page/dead-blending
- Recommendation: implement **offset-style inertialization** (per-joint offset plus velocity, critically damped spring decay). It is the smaller code, it avoids extrapolation artefacts, and a rig with 20 joints makes the cost negligible. I could not read the talk's slides, so the spring formulation itself is from Holden's and Bollo's descriptions plus general knowledge. [A]
- Unreal has an Inertialization node family and a Dead Blending node. [S] same Epic docs page as 3.1.

### 3.3 Two-bone IK and foot planting

- Two-bone IK is closed form via the law of cosines; reachable range is `|l1 - l2|` to `l1 + l2`; unreachable targets fall back to the nearest reachable pose; the user chooses the bend direction (pole vector). [V, 2D derivation] https://www.ryanjuckett.com/analytic-two-bone-ik-in-2d/ . The 3D case adds a pole vector; I did not find a primary 3D write-up and would derive it from the 2D one. [A]
- Foot planting: a "plant weight" (1 planted, 0 airborne) gates the IK correction; the pelvis must also drop to reach the lower foot and the foot must rotate to the surface normal. [S] https://docs.vulkan.org/tutorial/latest/Advanced_glTF/Procedural_Animation_IK/04_foot_placement.html . A practitioner warning: the common mistake is to trace to the ground and plant exactly where the trace hit. [S] https://forums.unrealengine.com/t/mordhau/50400/20
- Ubisoft GDC 2016 "Fitting the World: A Biomechanical Approach to Foot IK" (Roche, Torres-Cros): only the overview was readable (free page). [S] https://gdcvault.com/play/1023009/Fitting-the-World-A-Biomechanical
- Valve, "The Right Foot in the Wrong Place" (SIGGRAPH 2021 talk, Half-Life: Alyx locomotion). Listed; not read. [S] https://history.siggraph.org/wp-content/uploads/2022/06/2021-Talks-Heuvel_The-Right-Foot-in-the-Wrong-Place.pdf
- Voxel adaptation: **ground queries should sample the voxel grid** (`VoxelWorld` column top), not BEPU raycasts. The physics world has zero gravity (`PhysicsManager.cs:31-37`) and the terrain is voxels. Foot contact timing comes from clip markers (authored foot-down frames) or a sine phase for procedural walks. [A]

### 3.4 FABRIK

- Aristidou and Lasenby, "FABRIK: A fast, iterative solver for the Inverse Kinematics problem", Graphical Models 73(5), 243-260, 2011, DOI 10.1016/j.gmod.2011.05.003. Operates on joint positions along lines, avoids rotation angles and matrices, "converges in few iterations", constraints "can easily be incorporated". The author page gives no convergence proof and no constraint detail. [V] https://www.andreasaristidou.com/FABRIK
- Use for tails, tentacles, long spines, rope. Not needed for limbs. Convert the solved joint positions back to local rotations for the rigid parts (one extra step the paper does not provide). [A]

### 3.5 Retargeting by proportion (Hecker et al. 2008) and Ubisoft IK Rig

- Hecker, Raabe, Enslow, DeWeese, Maynard, van Prooijen, "Real-time Motion Retargeting to Highly Varied User-Created Morphologies", ACM Transactions on Graphics 27(3), article 27, SIGGRAPH 2008 (used in Spore). Core idea: animation stored in a morphology-independent form, adapted at runtime to each character's body. [S, publication record and summary from search] https://dl.acm.org/doi/10.1145/1360612.1360626 (record), https://www.cse.chalmers.se/edu/year/2011/course/TDA361/Advanced%20Computer%20Graphics/027-hecker%20copy.pdf (paper PDF, not read). The author's page was down when I tried. https://www.chrishecker.com/Real-time_Motion_Retargeting_to_Highly_Varied_User-Created_Morphologies
- Bereznyak, "IK Rig: Procedural Pose Animation", GDC 2016, Ubisoft: share animations between characters and modify base animations at runtime so characters react to obstacles, props, fatigue or injury. [V, session abstract only] https://www.gdcvault.com/play/1022984/IK-Rig-Procedural-Pose
- Honest scoping: Hecker's system solves for *arbitrary topology*; the voxel game has a handful of hand-built rigs. **Scale translation channels by bone-length ratio, keep rotations, then foot IK** is enough, as the feasibility doc already says. Do not implement the Spore solver. [A]
- A relevant caveat from the retargeting literature (seen in the search summary): the Spore approach supports a limited set of annotated topologies with predefined mappings. [S] same Hecker search result.

---

## 4. Findings: topic 3, Motion Matching and Learned Motion Matching

- Clavet, "Motion Matching and The Road to Next-Gen Animation", GDC 2016 (Ubisoft Montreal): long mocap clips with structured markup; at runtime continually search the mocap data for the frame best matching current pose and desired future trajectory, then blend with a short blend time. Looks close to raw mocap while staying responsive. [V] https://www.gdcvault.com/play/1022985/Motion-Matching-and-The-Road
- Holden, Kanoun, Perepichka, Popa, "Learned Motion Matching", ACM TOG 39(4) / SIGGRAPH 2020. Problem: Motion Matching memory scales linearly with data; LMM trains three networks to replace parts of the algorithm so animation data and matching metadata need not be stored. The Ubisoft page gives no quantitative figures. [V for problem statement; paper details not read] https://www.ubisoft.com/en-us/studio/laforge/news/3NWqwcMU9lMfumgfPAEfka/learned-motion-matching and https://www.theorangeduck.com/page/learned-motion-matching . Venue/volume from the feasibility doc and my memory; the page itself did not state them. [A]

**Recommendation: defer, and do not put it on the near roadmap.** Reasons [A]:
1. Needs a large, clean, markup-annotated mocap set. A voxel game has none; hand-keyed voxel walks are a few dozen frames.
2. LMM adds a training pipeline (Python, GPU, dataset curation) and a runtime NN inference path inside MonoGame.
3. The gain (organic starts, stops, turns on a realistic humanoid) is mostly invisible on a blocky rigid-part character whose silhouette changes in steps.
4. A cheaper subset gives most of the feel: layered locomotion blend (idle/walk/run by speed), lean from velocity, inertialized transitions, foot IK.
5. Revisit only if (a) a genuinely humanoid, mocap-driven character becomes central and (b) the locomotion state machine becomes the bottleneck on iteration.

---

## 5. Findings: topic 4, Osmosis versus existing patterns

### 5.1 Summary of Osmosis (from `Osmosis.md`)

Packages (data) carried by world sources grant **capabilities** to a character when the character is near or holding the source; a **deterministic resolver** merges overlapping grants by priority (package priority, instance offset, distance, then `sourceId`); activation has enter/exit radii (hysteresis) and linger; output is a per-frame resolved capability set for input, gameplay and animation/IK consumers; animation is carried as **intent metadata** (tags, IK anchors), not clips.

### 5.2 Comparison table

| Pattern | What it is | Match with Osmosis | Main difference |
|---|---|---|---|
| Gibson affordances | An affordance is a relation between environment and actor ("action possibilities provided to the actor by the environment"); Norman later narrowed it to perceived affordances and introduced signifiers (2013). [S] https://jnd.org/affordances-and-design/ and https://web.eecs.umich.edu/%7Estellayu/teach/2023action/papers/1979gibsonAffordance.pdf | The theoretical foundation: a capability exists only in relation to the character's state (`handsFree`, `grounded`). | Osmosis lacks an explicit notion of *signifier* (UI prompt). `inputHints` partly cover it. |
| The Sims "advertisements" | Objects broadcast what they offer ("sleep on me for +energy"); Sims choose by need. Wright: make "people really dumb" and "environment and objects really smart". Lets content ship without core code changes. [S, secondary article, quote not checked against primary] https://www.pcgamer.com/games/the-sims/will-wright-says-the-original-sims-ai-was-actually-too-good-almost-anything-the-player-did-was-worse-than-the-sims-running-on-autopilot . Primary: Forbus and Wright, "Some notes on programming objects in The Sims" (2001, Edith, object-side programs). [S, PDF fetched but not readable by my tools] https://qrg.northwestern.edu/papers/Files/Programming_Objects_in_The_Sims.pdf | Same authoring philosophy: logic lives with the object. | Sims picks by *utility over needs*. Osmosis has **no scoring**; the player picks and the resolver only de-conflicts. |
| Smart Objects (Kallmann and Thalmann) | Objects carry interaction data: parts, graspable sites, functionalities, behaviours. [S] https://infoscience.epfl.ch/record/98943?ln=fr (2002 journal), https://www.academia.edu/103237805/Modeling_Objects_for_Interaction_Tasks (1998) | Closest academic ancestor: grasp sites = Osmosis IK anchors; functionalities = capabilities. | Their interaction plans are executable; Osmosis exports intent only. |
| Unreal Smart Objects | Definition assets with slots, activity tags, user-required tags, behaviour definitions; global spatially partitioned database; agents **claim** and **release** slots. [S] https://dev.epicgames.com/documentation/unreal-engine/smart-objects-in-unreal-engine---overview | Data-driven definitions, tag filters, spatial query. | Smart Objects model **exclusive occupancy** (claim handles). Osmosis (single-player) has none; a chair with one seat and two NPCs would need it. |
| Unreal Gameplay Ability System | Components hold granted abilities; tags gate activation and block/cancel other abilities; gameplay effects apply changes. [S] https://dev.epicgames.com/documentation/unreal-engine/understanding-the-unreal-engine-gameplay-ability-system | Grant/revoke abilities from equipment; tag-based conditions and blocking are what Osmosis `conditions[]` and `override` stackMode approximate. | GAS has explicit cancel/block tag semantics and a lifecycle (commit, end). Osmosis is only the *availability* layer. |
| Utility AI | Score each option with response curves, pick the best. Mark and Dill, "Improving AI Decision Modeling Through Utility Theory", GDC 2010. [S] https://gdcvault.com/play/1012841/Improving-AI-Decision-Modeling-Through | Could sit **on top** of Osmosis for NPCs: Osmosis answers "what is possible", utility AI answers "what do I want". | Different layer. Do not merge. |
| GOAP / smart objects in F.E.A.R. | Orkin, "Three States and a Plan" (GDC 2006): three states Goto, Animate, UseSmartObject; planner chooses actions. [S] https://pages.cs.wisc.edu/~dyer/cs540/handouts/gdc2006_orkin_jeff_fear.pdf | Smart object as the unit of "animate here". | Planning is out of scope for Osmosis. |

Unverified items: I did not find a GDC talk specifically on "streaming capabilities by distance". The combination of distance-streamed grants, hysteresis and a deterministic resolver is, as far as I could find, **not a published named pattern**; treat it as a bespoke design assembled from the ones above. [A] I also did not find the "Unity Timeline-free affordance systems" the brief mentioned; no primary source was located, so no claim is made.

### 5.3 Where Osmosis is sound

- Object-authored behaviour with a core that stays small is the best-attested idea in the table (Sims, Smart Objects, GAS grants). [S/A]
- Enter/exit hysteresis is the right fix for flicker at a boundary; make it a normative rule (spec section 7 rule 4 already does).
- Intent metadata rather than animation implementation keeps it decoupled from the future rig. Good: Osmosis can ship before the rig.

### 5.4 Specification gaps to close before coding [A, from reading `Osmosis.md`]

1. **Statefulness.** Hysteresis and linger require memory (the active set from the last frame). Split into a stateful `ActivationTracker` (applies enter/exit/linger to produce the candidate set) and a **pure** `Resolve(candidates) -> ResolvedSet` (the part spec section 8 describes). Only the pure part must be bit-for-bit deterministic and order-independent.
2. **Float ties.** Section 8 sorts by "nearest distance (asc)" before the lexical `sourceId` tie-breaker. Float distances almost never tie, so jitter can flip winners frame to frame. Quantize distance (for example to 1/16 voxel) or compare squared distance with an epsilon bucket before the tie-breaker. Use `string.CompareOrdinal` for `sourceId`, never culture compare.
3. **Mixed stackModes in one group.** Undefined: what if one `exclusive` and one `additive` candidate share a `conflictGroup`? Add one explicit precedence rule (for example override > exclusive > additive) and test it.
4. **`capabilityId` versus `conflictGroup` grouping.** Section 8 says "group by capabilityId (or conflictGroup where defined)". Two capabilities in the same conflict group with different ids need defined behaviour (the winner takes the group, losers are suppressed, reason logged).
5. **Time source.** `lingerSeconds` must run on simulation time stepped at a fixed dt (not wall clock), otherwise tests and replays diverge.
6. **Iteration order.** Never iterate a `Dictionary` or `HashSet` to build the output; sort by the explicit key.
7. **Occupancy.** Add an optional `slots` or `claim` concept now (even unused), otherwise two characters or a stateful object (door, chair) will force a breaking schema change later. Unreal's claim/release lifecycle is the reference. [S, see table]
8. **Saving.** Open question 4 in the spec: recommend **not** persisting grants; recompute from world state on load (derived data), which keeps save files stable.
9. **Namespacing (open question 1).** Yes: dotted, lowercase, validated against a registry file (`movement.stairs.up`). A validator can reject unknown ids ("fail loudly", spec rule 7).

### 5.5 Recommended minimal C# design

Keep it a plain .NET class library namespace inside BTTYEngine, no MonoGame types in the resolver (use `System.Numerics`-style float math or tiny structs) so it unit-tests without a GraphicsDevice. [A]

```
Osmosis/
  OsmosisIds.cs          // CapabilityId (string wrapper), SourceId, PackageId; ordinal compare
  KnowledgePackage.cs    // immutable record from section 6.1 (JSON via System.Text.Json)
  PackageValidator.cs    // schema + registry checks, returns List<ValidationIssue> (never throws silently)
  SourceInstance.cs      // sourceId, packageId, position, priorityOffset, enabled
  ActivationTracker.cs   // stateful: enter/exit radii, linger, hardEvict; Update(snapshot, simTime) -> candidates
  CapabilityResolver.cs  // PURE: Resolve(IReadOnlyList<Candidate>) -> ResolvedSet
  ResolvedSet.cs         // winners per capability + Trace (winner, losers, reason enum)
  OsmosisRuntime.cs      // glue: gathers sources (spatial lookup), calls tracker then resolver, publishes
```

Rules for the resolver: no clocks, no randomness, no allocation beyond a reusable scratch list, output sorted by `capabilityId` ordinal. Trace is a first-class output (spec section 12 already demands "winner/loser explanation"), not a debug afterthought.

### 5.6 Test strategy for the deterministic resolver

1. **Golden tables** (table-driven xUnit/NUnit cases): each rule in spec section 8 gets named cases (priority beats distance; offset beats distance; distance beats id; id breaks exact ties; exclusive/additive/override semantics; mixed-mode precedence).
2. **Permutation invariance property:** for random candidate sets, `Resolve(shuffle(c))` equals `Resolve(c)` for 1000 shuffles. This directly tests spec rule 3 "order-independent". FsCheck supports property tests with generators, shrinking to a minimal counterexample, and C#. [V] https://fscheck.github.io/FsCheck/
3. **Hysteresis property:** drive a source at a distance oscillating around `enterRadius` (with noise below `exitRadius - enterRadius`) and assert at most one grant/evict transition; assert `exitRadius >= enterRadius` is validated at load.
4. **Linger/evict scenarios** on a fixed-dt simulated clock (for example 60 Hz, 10 seconds): assert exact transition frames.
5. **Replay test:** record a 60-second scripted path past a pistol and stairs, serialize the per-frame `ResolvedSet`, commit it as a golden file; any resolver change must either keep it or update it with a decision-log entry (spec section 15).
6. **Validator tests:** one invalid fixture per error class in spec section 13 (bad schema, missing package, invalid capability id, contradictory metadata). Assert that **errors are reported, never swallowed**.
7. Add a test project (for example `BTTYEngine.Tests`) with no MonoGame dependency for the pure parts. The repo currently has no test project that I could find; adding one is a decision for the owner. [A]

---

## 6. Proposed demos (proofs of concept)

Order is the recommended build order. "Days" are focused engineering days for one developer, my estimate. [A]

### D0. Voxel puppet (rig spike)
- **Shows:** a character built from 6 to 8 `VoxelSprite` parts (torso, head, 2 upper arms, 2 forearms optional) animated by joint rotations about proper pivots.
- **Scope (2 days):** `Pivot` in `VoxelSprite` + `BvxLoader` + `VoxToBvx`; `Rig`/`Joint`/`Pose`; draw loop modelled on `EnemyController.cs:172-186`; debug key to wave arms with a sine.
- **Success:** limbs rotate about visible joints without drifting; lighting is correct on rotated faces (check `WorldInverseTranspose`); 100 puppets at 60 fps on desktop; printed `camera.WorldMatrix` confirms the basis assumption; seams at joints judged acceptable by the owner.

### D1. Layered locomotion
- **Shows:** idle, walk and run clips blended by speed; additive breathing; additive limp; upper-body mask (aim while walking).
- **Scope (4 days):** `AnimationClip` (keyframes per joint, JSON, procedural sine option), `Pose.Blend`, `AnimLayer` with joint mask and additive mode, unit tests for slerp sign handling and mask weights.
- **Success:** limp toggle changes the walk without a new clip; masks verified in tests (a masked-out joint equals base exactly); no pops when weights change over 0.2 s.

### D2. IK: feet and weapon grip
- **Shows:** feet planted on a stepped voxel floor; hands holding a rifle through two grip sockets.
- **Scope (5 days):** two-bone IK with pole vector, pelvis drop, foot plant weights from clip markers, ground height from `VoxelWorld`, `GripSocket` data on a weapon sprite sidecar.
- **Success:** no visible foot slide at 1x and 2x speed on flat ground (measure foot world velocity during plant phase, target below 5 percent of body speed); climbs a 1-voxel step without leg hyperextension; hands stay within 0.5 voxel of sockets during aim sweep.

### D3. Inertialization
- **Shows:** idle to run to attack transitions with no blend overlap.
- **Scope (2 days):** per-joint offset plus velocity, spring decay, quaternion handling.
- **Success:** transition at arbitrary frames shows no pop in a plotted per-joint trace; animation evaluates only the target (log evaluation count); half-life exposed as a parameter.

### D4a. Osmosis resolver, headless (can run in parallel with D0)
- **Shows:** the pure resolver plus validator, driven from a console test host.
- **Scope (3 days):** classes in section 5.5, JSON packages for `weapon.pistol.basic` and `environment.stairs.standard`, test suite from section 5.6.
- **Success:** all golden and property tests green; permutation invariance holds over 1000 shuffles; trace explains every loser; validator rejects each bad fixture with a distinct message.

### D4b. Osmosis in the game
- **Shows:** walk up to a pickup, the prompt appears, the capability is granted; walk away, it lingers then evicts; two overlapping sources resolve visibly.
- **Scope (3 days):** `OsmosisRuntime` integration with `InputManager` (action availability), debug overlay listing candidates, active grants, winners, evictions.
- **Success:** no flicker at the radius boundary during player jitter; overlay matches the resolver trace exactly; adding a third package requires only a JSON file (no C#).

### D5. Secondary motion (optional, after D2)
- **Shows:** a spring-driven tail or scarf via FABRIK or verlet chain.
- **Scope (2 days).** **Success:** chain reaches a target, respects segment lengths within 1 percent, stable at 30 fps.

### Explicitly deferred
Ragdoll blend via BEPU; Motion Matching; learned networks; mocap import (BVH/glTF) beyond a spike.

---

## 7. Tool proposals ranked by value / effort

| Rank | Tool | Value | Effort | Notes |
|---|---|---|---|---|
| 1 | **Pose and clip preview viewer** (in-engine demo scene: orbit camera, joint list, sliders per joint, clip scrubber, layer weights, toggle masks, hot-reload JSON) | Very high | 3 to 4 days | Cheapest way to author and debug D0 to D3. Reuses existing cameras and `VoxelEffect`. A text-plus-viewer workflow can replace a full clip editor for a long time. [A] |
| 2 | **Osmosis validator CLI + resolver trace dump** (`osmosis-lint` console tool that validates packages and prints a winner/loser table for a scripted scenario; same code as the runtime) | High | 1 to 2 days after D4a | Enforces spec rule 7 in CI; supports the multi-agent editing the spec cares about. |
| 3 | **Osmosis debug overlay** (in D4b) | High | 1 day | Spec section 12 calls it critical. |
| 4 | **VoxToBvx and VoxSplit rig export:** emit pivot in .bvx, emit `rig.json` with joint names, parents, pivots, part file refs from the .vox scene graph | High | 2 to 3 days | `VoxSplit` already reads `nTRN` names and translations (`Tools/VoxSplit/Program.cs:105-253`). MagicaVoxel groups give hierarchy for free. [V for format, A for effort] |
| 5 | **Clip recorder:** capture a pose from the preview viewer as a keyframe (poor man's editor) | Medium | 1 to 2 days | Bridges to a real editor without building one. |
| 6 | **Pose diff / golden-frame tests** (render pose to a small offscreen target and compare hashes) | Medium | 2 days | Catches regressions in blend math; flaky across GPUs, so prefer comparing joint matrices instead. |
| 7 | **Full timeline keyframe clip editor** | Medium, but only if procedural/captured clips fail | 10+ days | Defer; decision point after D1 and D2 are judged on look. |
| 8 | **BVH/glTF import** | Low now | 5+ days | Only if mocap enters the plan. |

---

## 8. Risks

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| Rotated rigid voxel parts look poor (seams, shimmering, aliasing) | Medium | High | Run D0 first and judge; overlap voxels at joints; consider limiting rotation to coarse angles; accept the "blocky puppet" style. |
| `DrawUserIndexedPrimitives` overhead with many parts on Android/iOS | Medium | Medium | Cache `VertexBuffer`/`IndexBuffer` per chunk; measure on a device before optimising. [A] |
| `short` indices cap part meshes (about 16k quads per chunk in `AnimChunk`) | Low | Low | Parts are small; assert at load. `Chunk.cs:25-27` documents the same limit for world chunks (8191 quads). |
| Authoring burden (clips by hand) | High | Medium | Procedural clips and viewer tooling first; additive modifiers reduce clip count (the video's core idea in `ProceduralAnimation_Feasibility.md` is unverified). |
| Per-voxel gameplay code (destruction, hit effects, `Enemy.cs:138`) assumes an un-rotated sprite | Medium | Medium | Hit-test against part-space via inverse matrices or BEPU shapes. |
| Osmosis scope creep into AI, planning or quest logic | Medium | High | Keep the spec's non-goals; Osmosis only answers "what is available". |
| Float non-determinism in resolver tie-breaks and cross-platform float differences | Medium | High | Quantize distances; fixed dt; ordinal ids; golden replay tests run on desktop CI. |
| Spec drift as multiple agents edit `Osmosis.md` | Medium | Medium | Follow the spec's own decision log (section 15) and status table (section 16); validator in CI. |
| Source reliability: several GDC pages are paywalled beyond the abstract; statements about talk content here come from abstracts only | Certain | Low | Read slides before implementing each technique. |

---

## 9. Open questions

1. Which character first: the player hero (currently a rigid ship plus orb, `Hero.cs:54-90`), a walking enemy, or a new humanoid? The answer sets the D0 art.
2. Is the engine targeting mobile seriously (Android/iOS projects exist in `VoxelShooter/`)? That moves buffer caching up the priority list.
3. Rig file: bespoke JSON sidecar next to .bvx, or parse the MagicaVoxel scene graph directly at build time through VoxSplit?
4. Keyframe interpolation: linear per joint is enough for voxel aesthetics, or is stepped ("held") interpolation desired for a deliberately chunky look?
5. Does Osmosis need claim/occupancy now (chairs, doors), or is that a later schema version? Recommendation: reserve the field now.
6. Should the resolver live inside `BTTYEngine.csproj` or in a separate pure-.NET project to keep tests free of MonoGame? (Recommendation: separate.)
7. Test framework and CI: none found in the repo; choose xUnit or NUnit and where it runs.
8. Primary-source gaps to close before implementing: Bollo GDC 2018 slides, Hecker 2008 paper full text, the Forbus and Wright Sims paper, Valve's foot-placement talk.

---

## 10. Source index

Verified by fetching (page content read):
- Bollo, Inertialization, GDC 2018: https://www.gdcvault.com/play/1025331/Inertialization-High-Performance-Animation-Transitions
- Holden, Dead Blending: https://theorangeduck.com/page/dead-blending
- Aristidou and Lasenby, FABRIK: https://www.andreasaristidou.com/FABRIK
- Bereznyak, IK Rig, GDC 2016: https://www.gdcvault.com/play/1022984/IK-Rig-Procedural-Pose
- Clavet, Motion Matching, GDC 2016: https://www.gdcvault.com/play/1022985/Motion-Matching-and-The-Road
- Learned Motion Matching: https://www.ubisoft.com/en-us/studio/laforge/news/3NWqwcMU9lMfumgfPAEfka/learned-motion-matching , https://www.theorangeduck.com/page/learned-motion-matching
- MagicaVoxel .vox scene graph: https://github.com/ephtracy/voxel-model/blob/master/MagicaVoxel-file-format-vox-extension.txt
- ozz-animation: https://guillaumeblanc.github.io/ozz-animation/
- FsCheck: https://fscheck.github.io/FsCheck/

Seen in search results only (not read in full): Epic animation blend nodes, Unity animation layers, Unreal Smart Objects, Unreal GAS, Hecker 2008 (ACM record and Chalmers PDF), Juckett 2D two-bone IK, Vulkan foot placement tutorial, Ubisoft foot IK abstract, Valve 2021 talk, Kallmann and Thalmann smart objects, Mark and Dill utility AI, Orkin GOAP, Gibson and Norman affordances, PC Gamer Will Wright interview, Forbus and Wright Sims object paper.

Repo evidence cited by path and line is in sections 2 and 6.
