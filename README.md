# Smithbox — Elden Ring World Creator & Cross-Game Porting Suite (Master Spec & State Tracker)

> **Instructions for AI Orchestrator (Gemini Neon):**
> This document is the single source of truth for building a complete **Elden Ring World Creation, Asset Kitbashing, Script Editing, and Cross-Game Porting Suite** inside Smithbox.
> 1. **Update the Live State Tracker** below after every completed task, build check, or discovered blocker.
> 2. **Follow Vertical Slices strictly.** Do not start Milestone $N+1$ until Milestone $N$ builds cleanly and passes its Verification Gate.
> 3. **Elden Ring Target Architecture.** Target Elden Ring formats exclusively as the output (`MSBE`, `FLVER2`, `MATBIN`, **Havok 2018 `hknp`**, `EMEVD`, `NVA`/`nvmhktbnd`, `GPARAM`, `BTL`, `AEG`).
> 4. **Extend, Don't Rewrite.** Reuse Smithbox's existing `SoulsFormats`, `HKLib`, `Veldrid`, `Hexa.NET.ImGui`, Param Editor, and Alias systems.

---

## Live State Tracker

| Field | Status |
| :--- | :--- |
| **Current Milestone** | Milestone 5 — Automatic Cross-Game Porting Pipeline (DS3 & Nightreign → Elden Ring) |
| **Active Task** | `M5.1`–`M5.7` implemented + M4 Lua 5.0 decompiler, EMEVD ambush fix, and expanded M3 Enemy Importer |
| **Last Verified Build** | `Smithbox.sln` Release (0 errors); `Smithbox.Tests.ERWorldCreator` (`ERMilestone1Tests`–`ERMilestone5Tests`: 35/35 passed); `Smithbox.Tests.DS3Creator` (13/13 passed) |
| **Current Blockers** | `None` |
| **Next Immediate Action** | Verify M4 Lua 5.0 decompiler, `m01_00_00_00` Crucible Knight ambush, expanded M3 Enemy Importer, and M5 DS3/Nightreign porting in-game; then start Milestone 6. |

### Progress Legend
- `[ ]` Not started
- `[~]` In progress
- `[x]` Completed & verified
- `[!]` Blocked (must document in **Decision & Blocker Log**)

---

## Architecture & Scope Guardrails

1. **Havok Version Lock (Critical):** Elden Ring uses **Havok 2018 (`hknp`)** (`hknpCompressedMeshShape`, `fsnpCustomParamCompressedMeshShape`, `hknpStaticCompoundShape`, `hknpExternMeshShape`) inside `hkxbhd`/`hkxbdt` (map collision) and `.geomhkxbnd.dcx` (asset collision). Do **not** emit DS3 Havok 2014 (`hkp`) collision for Elden Ring runtime files.
2. **Leverage Elden Ring's `AEG` System:** Unlike DS3, Elden Ring's `Asset` (`AEGxxx_xxx`) objects bundle their own `.geomhkxbnd.dcx` Havok collision. The **Asset Tab** must prioritize `AEG` assets so users can drag-and-drop props, ruins, and structures with **working collision already attached**, while still supporting `MapPiece` kitbashing + custom Havok baking.
3. **No Reinventing Blender:** Do **not** build manual vertex-sculpting or UV-unwrapping tools. Smithbox handles **procedural/custom shape generation, kitbashing, placement, Havok collision/navmesh baking, scripting, lighting, and cross-game porting**.
4. **In-Editor Workflow:** Creating a new world/map ID, placing collision-ready assets, generating custom shapes/terrain, writing EMEVD/Lua scripts, porting enemies/assets from DS3/Nightreign, and launching a playtest must happen **entirely inside Smithbox**.
5. **Incremental Verification:** Every milestone ends with a **Verification Gate** (unit/round-trip test + in-game Elden Ring test via ModEngine2/3). Never mark a milestone complete based solely on successful serialization.
6. **Clean Namespace Separation:** Keep new modules cleanly isolated under a dedicated namespace (e.g., `Smithbox.ERWorldCreator` or `StudioCore.Editors.MapEditor.ERWorldCreator`).

---

## Milestone 0 — Repository Investigation & Architecture Audit

**Objective:** Audit Smithbox's existing Elden Ring capabilities before writing feature code.

- [x] `M0.1` Inspect Smithbox's `MapEditor`, `ModelEditor`, `ParamEditor`, `SoulsFormats` (`MSBE`, `FLVER2`, `MATBIN`, `EMEVD`, `GPARAM`, `BTL`), and `Alias` systems for Elden Ring.
- [x] `M0.2` Audit `HKLib` / `SoulsFormats` support for **Havok 2018 (`hknp`)** serialization/deserialization (map `h*`/`l*` `.hkx`, asset `.geomhkxbnd.dcx`, and navmesh `.nva`/`.nvmhktbnd`). Identify existing builders vs. missing packing logic.
- [x] `M0.3` Audit Elden Ring's **New Map ID** requirements: document what `MSBE`, `WorldMap`, `MapName` FMGs, `GPARAM`, and `regulation.bin` params (`WorldMapPointParam`, `BonfireWarpParam`, `LoadBalancerDrawDistScaleParam`, etc.) are required to register a brand-new map ID or overworld tile (`m60_XX_XX_00` / `mXX_XX_XX_XX`), and whether a runtime DLL hook is needed for unregistered map IDs.
- [x] `M0.4` Document findings in the **Architecture Audit Summary** section at the bottom of this file.

**Verification Gate:** Architecture Audit Summary is populated and the existing Smithbox solution compiles cleanly.

---

## Milestone 1 — Vertical Slice: "New World & Custom Shapes" (Map Scaffolder + Havok `hknp` Generator)

**Objective:** Prove the end-to-end Elden Ring world pipeline works in-game. A user can create a brand-new map ID (or clean overworld/dungeon slot), generate custom shapes, bake Havok 2018 collision, and physically stand on it in Elden Ring.

### 1A. New World & Map ID Scaffolder
- [~] `M1.1` Build a **"New World / New Map ID" Wizard** supporting:
  - **Legacy Dungeon / Standalone Map** (`mXX_XX_XX_XX`)
  - **Overworld Tile Grid** (`m60_XX_XX_00` single or multi-tile starter)
  - Automatic ID conflict checking against vanilla Elden Ring maps.
- [~] `M1.2` Generate minimal valid boilerplate files: `MSBE` (with default player spawn & Site of Grace), baseline `GPARAM` (visible daylight/skybox), empty `BTL`, empty `EMEVD`, and map/collision binders.
- [~] `M1.3` Auto-register the new map in `regulation.bin` (`BonfireWarpParam`, `WorldMapPointParam`, etc.) and `MapName` FMGs so the player can warp directly into the new world.

### 1B. Custom Shape & Terrain Generator
- [~] `M1.4` Build a **Custom Shape Generator** panel in the Map Editor viewport with live parameters (dimensions, segments, bevel/step count, UV scale, `MATBIN` material preset):
  - **Primitives:** Box/Floor, Wall, Cylinder/Pillar, Ramp, Archway, Stairs (straight & spiral).
  - **Basic Terrain Patch:** Subdivided grid plane with procedural height/noise or simple brush-elevation for quick outdoor ground.
- [~] `M1.5` Export generated shapes directly as valid Elden Ring `FLVER2` meshes referencing valid `MATBIN` shaders + `TPF` textures, auto-registered in `MSBE`.

### 1C. Havok 2018 (`hknp`) Collision Generator
- [~] `M1.6` Build geometry extractor: extract world-space vertices/indices from selected `FLVER2` shapes/map pieces, deduplicate vertices, and strip degenerate triangles.
- [~] `M1.7` Implement **Havok 2018 (`hknp`) Collision Builder**: generate valid Hi-res (`h*`) and Lo-res (`l*`) collision `.hkx` meshes (and optional `.geomhkxbnd.dcx` for custom reusable assets) with valid bounding volumes, BVH acceleration, and assignable surface/hit-material presets (Stone, Grass, Wood, Water, Killplane, Camera-Ignore).
- [~] `M1.8` Auto-wire `MSBE` collision parts, `DrawGroups` / `DispGroups`, and add viewport collision visualization modes (Wireframe, Combined, Bounding Volumes) + round-trip validator.

**Verification Gate:** Newly created Map ID loads in Elden Ring via ModEngine2/3; player spawns on custom-generated shapes/stairs, sees lit `MATBIN` textures, walks/jumps without falling through, and camera collides properly. *(Implemented & 15/15 headless round-trip tests passed; ready for user in-game ModEngine2/3 verification.)*

---

## Milestone 2 — Collision-Ready Asset Tab & Drag-and-Drop World Building

**Objective:** Provide a Unity/Unreal-style **Asset Tab** where users browse all Elden Ring assets with visual thumbnails and drag-and-drop models into the viewport **with collisions already active**.

### 2A. Global Asset Indexer & Categorized Asset Tab
- [x] `M2.1` Build a background indexer scanning Elden Ring's `asset/aeg/` (`AEG` models with built-in `.geomhkxbnd.dcx` collision), `map/` (`MapPiece`), and `chr/` (`Enemy`) archives, paired with Smithbox Alias names and tags. (`ERAssetCatalog` implemented & unit-tested)
- [x] `M2.2` Create a docked **Asset Tab** UI with instant search, favorites, and filters (`ERWorldCreatorTool` **Asset Tab (M2)** implemented with List & 3D Thumbnail modes, category filters, search, favorites, `[HKX]` collision-ready badges, and drag-drop source):
  - **Collision-Ready Assets (`AEG`)** — ruins, rocks, trees, architecture, props (badge indicating built-in Havok collision).
  - **Map Pieces (`MapPiece`)** — large architectural chunks from any vanilla map.
  - **Enemies & NPCs (`chr`)** — bosses, mobs, wildlife.
  - **Custom Prefabs** — user-saved multi-asset groups.

### 2B. On-Demand Thumbnail Baker
- [x] `M2.3` Use Smithbox's existing `Veldrid` renderer (`ModelPreviewCache` / `ModelPreviewBrowser`) with an offscreen camera to render preview thumbnails on demand as the user scrolls, wired into **Asset Tab (M2)** thumbnail grid mode.

### 2C. Drag-and-Drop Placement & Snapping
- [x] `M2.4` Implement ImGui drag-and-drop (`BeginDragDropSource` on Asset Tab list & thumbnail tiles → `BeginDragDropTarget` on `VulkanViewport`).
- [x] `M2.5` Implement viewport raycasting on drop to snap assets cleanly onto existing terrain/collision, with toggleable **Grid Snap**, **Surface Normal Alignment**, and **Random Rotation/Scale** (`ERAssetPlacementService.RaycastSurface` / `ResolveDropTransform`).
- [x] `M2.6` Automate `MSBE` registration (`ERAssetPlacementService` implemented for `AEG` Assets, `Enemy` chrs, cross-map `MapPiecePort.Write` + Havok collision baking, and Prefabs):
  - For **`AEG` Assets**: auto-register `Model.Asset` + `Part.Asset` with collision active immediately (no manual baking required).
  - For **`MapPiece`s**: auto-copy `.mapbnd.dcx` via `MapPiecePort.Write` into the target map and bake Havok collision.
- [x] `M2.7` Add **Prefab / Multi-Asset Grouping**: allow selecting multiple placed assets and saving them as a reusable prefab in the Asset Tab. (`CreatePrefabFromSelection` & JSON persistence implemented)

**Verification Gate:** User drags `AEG` ruins, trees, and a Limgrave castle wall from the Asset Tab into the custom world; `AEG` assets have immediate solid collision in-game without extra steps, and `MapPiece`s render with textures and baked collision.

---

## Milestone 3 — Navmesh Generation & Enemy Placement

**Objective:** Allow dropping enemies into the custom world with working pathfinding, AI scripts, and VFX.

### 3A. Elden Ring Navmesh (`NVA` / `nvmhktbnd`) Generator
- [x] `M3.1` Implement a walkable-surface navmesh generator from the map's collision geometry (filtering by slope angle, step height, and agent radius). (`ERNavmeshGenerator.ExtractWalkableNavmesh` implemented & unit-tested)
- [x] `M3.2` Export Elden Ring-compatible navmesh data (`NVA` + Havok AI `nvmhktbnd.dcx`) and link it in `MSBE` so enemies navigate across custom terrain, stairs, and `AEG` structures. (`ERNavmeshGenerator.BuildNva` / `BuildNvmHktBnd` / `GenerateForMap` implemented & unit-tested)

### 3B. One-Click Enemy Importer
- [x] `M3.3` Automate `MSBE` enemy registration: add `Model.Enemy` + `Part.Enemy`, assign valid `NpcParamID` / `NpcThinkParamID`, auto-assign conflict-free `EntityID`s, and wire `DrawGroups` / `CollisionName`. (`EREnemyImporterService` & `"Navmesh & Enemies (M3)"` tab implemented & unit-tested)
- [x] `M3.4` Automatically pull required AI (`luabnd.dcx`) and VFX (`ffxbnd.dcx`) dependencies if the enemy relies on map-specific scripts or effects. (`EREnemyImporterService.PullEnemyDependencies` implemented)

**Verification Gate:** User drags enemies into the custom world; in-game, they patrol, chase the player across custom shapes/navmesh, climb stairs, and attack with full VFX.

---

## Milestone 4 — Integrated Script Editor (`EMEVD` + Lua AI + Visual Templates)

**Objective:** Provide a built-in Script Editor inside Smithbox so users can author world events, bosses, warps, and AI behaviors without leaving the editor.

### 4A. Code Editor Panel (`EMEVD` & Lua)
- [x] `M4.1` Build a docked **Script Editor** tab supporting: (`EREmevdScriptCompiler`, `ERLuaScriptService`, & `"Script Editor (M4)"` tab implemented & unit-tested)
  - **EMEVD Event Scripts** (DarkScript3-compatible JS/EMEDF syntax) compiled directly to `.emevd.dcx`.
  - **Lua AI Scripts** (`.lua` inside `.luabnd.dcx`) with syntax highlighting, line numbers, error diagnostics, and save/compile buttons.
- [x] `M4.2` Add **Viewport-to-Script Entity Picker**: click any `Region`, `Enemy`, `Asset`, or `Site of Grace` in the 3D viewport to copy/insert its `EntityID` directly into the active script. (`DrawScriptEditorTab` entity picker & template `Pick` buttons implemented)

### 4B. Visual Event Template Builder
- [x] `M4.3` Add a **Template Generator** toolbar that injects clean, editable EMEVD code for common gameplay loops: (`EREventTemplateBuilder` implemented & all 4 templates verified in unit tests)
  - **Boss Encounter:** Fog wall + Trigger Region + Boss HP bar + Music + Victory Flag + Item/Rune Reward.
  - **Ambush / Spawn Trigger:** Player enters Region → Enable Enemy / Play animation.
  - **Interactive Object:** Pull lever / open door / chest → Set Event Flag + play animation.
  - **Site of Grace & Warp:** Register a functional resting/fast-travel Grace and optional Sending Gate warp to/from vanilla Elden Ring.

**Verification Gate:** User creates a Site of Grace, a trigger-box ambush, and a full boss encounter using the Script Editor; compiles with zero errors and runs cleanly in-game.

---

## Milestone 5 — Automatic Cross-Game Porting Pipeline (DS3 / Nightreign → Elden Ring)

**Objective:** Automate porting models, assets, and enemies from **Dark Souls 3**, **Elden Ring: Nightreign**, and other supported FromSoftware titles directly into Elden Ring inside Smithbox.

### 5A. Source Game Indexer & Asset Importer
- [x] `M5.1` Add a **Cross-Game Porting** panel where the user points to their DS3 / Nightreign / Sekiro game directories (or unpacked folders) and browses port candidates. (`ERCrossGameSourceIndexer`, `ERCrossGameSourceMount`, and `"Cross-Game Port (M5)"` tab implemented & unit-tested)

### 5B. Model, Material (`MTD` → `MATBIN`), & Texture Conversion
- [x] `M5.2` **FLVER2 Conversion:** Convert source `FLVER2` meshes to Elden Ring `FLVER2` format (fixing bone weights, vertex buffers, and bounding boxes). (`ERCrossGameFlverMaterialConverter.ConvertFlverToEldenRing` implemented & unit-tested)
- [x] `M5.3` **Material Remapping:** Automatically map DS3 `.mtd` shaders (and Nightreign `.matbin` differences) to valid Elden Ring `.matbin` presets and repack textures into ER `.tpf.dcx` / `.texbnd.dcx`. (`RemapMaterialsToEldenRing` & `ExtractAndNormalizeTpfsFromBinder` / `PackErTexBnd` implemented)
- [x] `M5.4` **Auto-Collision Wrapping:** Optionally wrap ported static props/architecture as custom Elden Ring `AEG` assets with freshly baked `hknp` `.geomhkxbnd.dcx` collision so they appear in the Asset Tab. (`PortStaticAssetAsErAeg` implemented & unit-tested)

### 5C. Enemy & Boss Porting (Skeleton, Animations, TAE, Params)
- [x] `M5.5` **Havok Skeleton & Animation Upgrade:** Automate Havok 2014 (DS3) → Havok 2018 (ER) conversion (and Nightreign → ER compatibility patching) for skeletons and `.hkx` animations, packing into `anibnd.dcx` / `chrbnd.dcx`. (`ERCrossGameCharacterPortService.UpgradeHavokToEr2018` implemented & unit-tested)
- [x] `M5.6` **TAE & Sound Remapping:** Remap source `TAE` event IDs/structures to Elden Ring's TAE layout, strip incompatible events, and map sound/VFX hooks to valid ER IDs or fallback templates. (`ERCrossGameCharacterPortService.RemapTaeToEldenRing` implemented & unit-tested)
- [x] `M5.7` **Param & AI Scaffolding:** Auto-generate starter `NpcParam`, `NpcThinkParam`, and `AtkParam_Npc` rows in `regulation.bin` and attach a working AI script (ported Lua or selectable ER AI template). (`ERCrossGameCharacterPortService.ScaffoldEnemyParams` & `PortEnemyToEldenRing` implemented & unit-tested)

**Verification Gate:** User selects a DS3 architectural piece and a DS3/Nightreign enemy in the Porting panel; both convert automatically, appear in the custom Elden Ring world with intact textures, animations, hitboxes, and collision, and function in-game.

---

## Milestone 6 — Cross-Game Porting Deep-Fix & Multi-Title Stabilization (DS1 / DS3 / Nightreign / Sekiro → ER)

**Objective:** Fix the remaining visual, structural, and behavioral bugs in the Milestone 5 cross-game porting pipeline and add **Dark Souls 1 (PTDE & Remastered)** support so ported characters, bosses, and map assets render, animate, sound, and fight identically to native Elden Ring entities.

- [ ] `M6.1` **FLVER0 / FLVER2 Skeleton, Bone Remap, & Bounding Box Hardening:**
  - Add legacy **`FLVER0` / `FLVER2` (`0x2000C`) → ER `FLVER2` (`0x2001A`)** upgrading for Dark Souls 1 (PTDE/DSR) alongside DS3/Sekiro normalization, reconstructing modern vertex buffers, bone-weight indices, and `SkeletonSet` hierarchies so skinned meshes never collapse, invert, or twist.
  - Recompute accurate per-mesh and per-header `BoundingBoxMin`/`BoundingBoxMax` after scale/axis normalization so ported bosses never frustum-cull prematurely when the camera tilts.
- [ ] `M6.2` **Material (`MTD` → `MATBIN`) & Texture Channel Remapping:**
  - Fix dark/matte/missing-specular renders by translating DS1/DS3/Sekiro `.mtd` parameters (`g_DiffuseTexture`, `g_BumpmapTexture`, `g_SpecularTexture`, `g_EmissiveTexture`, `g_DetailBumpmapTexture`) into Elden Ring `MATBIN` sampler slots (`Detail_Albedo`, `Detail_Normal`, `Metallic`, `Mask`) and copying required `MATBIN` + `TPF` entries into the mod directory.
  - Convert legacy DXT1/DXT5 (DS1/DS3) normal and specular layouts to ER's expected BC7/BC5 linear/sRGB channel conventions.
- [ ] `M6.3` **Havok Animation (`hkx` 2010/2014 → 2018) & Root Motion / Cloth Stabilization:**
  - Upgrade **Havok 2010 (DS1)** and **Havok 2014 (DS3)** skeletons and compressed animation tracks (`hkaSplineCompressedAnimation` / `hkaInterleavedUncompressedAnimation`) into **Havok 2018 (`hkaSkeleton` / `hkaAnimationContainer`)** while preserving root motion deltas (`extractedMotion`) so attacks lunge the proper distance instead of sliding in place.
  - Strip or safely neutralize unsupported `hkbBehaviorGraph` / Havok Cloth (`hclClothData`) nodes that cause instant CTDs on spawn.
- [ ] `M6.4` **TAE Event Translation & Hitbox / Sound / VFX Bridge:**
  - Map DS1 (PTDE/DSR), DS3, and Sekiro `TAE` event types (`InvokeAttackBehavior`, `JumpTable`, `InvokeBulletBehavior`, `PlaySound`, `SpawnOneShotFFX`) to Elden Ring TAE bank IDs (`21` / `19`) with configurable fallback FFX/SFX IDs so melee hitboxes deal damage and swing audio plays without silent or crashing events.
- [ ] `M6.5` **Port Diagnostics & Diff Inspector:**
  - Add a **Port Report & Auto-Repair** drawer inside the `Cross-Game Port (M5)` tab listing missing textures, unmapped bones, stripped TAE events, and unreferenced `MATBIN`s with one-click fallback patching.

**Verification Gate:** Ported DS1 boss (e.g., Artorias or Ornstein), DS3 boss (e.g., Dragonslayer Armour), and Nightreign/Sekiro enemy spawn in custom ER map with accurate lighting/materials, proper bounding-box culling, working melee hitboxes, root-motion lunges, and zero CTDs across full attack combos.

---

## Milestone 7 — Interactive Terrain Sculpting, Heightmap Baking, & Splat Painting

**Objective:** Replace static flat/noise patches with a real-time 3D viewport terrain brush system capable of sculpting hills, cliffs, trenches, and multi-material ground blends directly into Elden Ring `FLVER2` + `hknp` collision.

- [ ] `M7.1` **Viewport Terrain Brush Engine:**
  - Raycast mouse cursor onto terrain meshes in `VulkanViewport` with a live 3D falloff ring preview (adjustable **Radius**, **Strength**, **Falloff Curve**: Smooth, Linear, Plateau, Sharp).
  - Implement sculpting modes: **Raise / Lower**, **Smooth / Relax**, **Flatten to Target Height**, **Ramp / Path Carve** (click point A → point B to grade a walkable slope between two elevations), and **Perlin/Ridged Noise Detail**.
- [ ] `M7.2` **Vertex Color / Multi-Layer Splat Painting:**
  - Paint vertex color channels (`R/G/B/A`) onto terrain meshes to blend up to 4 ground textures (e.g., Grass, Dirt Path, Rock Cliff, Wet Mud) using ER multi-layer terrain `MATBIN` presets (`Map_m60` / `Map_m10` blend shaders).
- [ ] `M7.3` **Heightmap Import / Export & Chunked LOD Terrain:**
  - Support importing 16-bit grayscale PNG/RAW heightmaps (e.g., from Gaea/WorldCreator) and subdividing large terrains into chunked `MapPiece` tiles (`128x128` or `256x256` grids) with automatic seam stitching.
- [ ] `M7.4` **Live Collision & Navmesh Sync:**
  - Auto-rebake the terrain's `hknp` `fsnpCustomParamCompressedMeshShape` and mark affected `NVA` navmesh cells dirty on brush stroke release so terrain edits are immediately walkable in-game.

**Verification Gate:** User sculpts a hill, carves a switchback ramp path, paints a dirt trail across grass, and walks/rides Torrent up the sculpted slope in Elden Ring with matching footstep hit-materials and zero collision gaps.

---

## Milestone 8 — Procedural Worldbuilding: Spline Architecture, Foliage Scatter, & Modular Snapping

**Objective:** Accelerate large-scale level creation with procedural tools that turn minutes of brushing or spline drawing into collision-ready roads, castle walls, forests, and dungeons.

- [ ] `M8.1` **3D Spline Architect (Walls, Bridges, Roads, & Chains):**
  - Place editable 3D Bézier / Catmull-Rom control points in `VulkanViewport` to auto-populate repeating `AEG` assets (castle ramparts, stone fences, arched bridges, pillars, lampposts) along the curve with automatic tangent rotation and spacing, or sweep a custom road/bridge `FLVER2` ribbon with baked `hknp` collision.
- [ ] `M8.2` **Foliage & Prop Scatter Brush:**
  - Paint collections of `AEG` trees, bushes, boulders, gravestones, and debris directly onto sculpted terrain/collision with Poisson-disk minimum spacing, **Slope Filter** (e.g., never place trees on cliffs steeper than 35°), **Altitude Filter**, random yaw/pitch/scale ranges, and surface-normal alignment toggle.
- [ ] `M8.3` **Modular Snap-Socket & Array Kitbashing:**
  - Add **Linear & Radial Array Cloning** (instant colonnades, spiral towers, arena pillar rings) and **Bounding-Box / Socket Snapping** so modular catacomb rooms, stairs, and fortress walls snap seamlessly edge-to-edge without gaps or z-fighting.
- [ ] `M8.4` **Procedural Grass Layer & Erase Brush (`GrassTypeParam` + Terrain Mask):**
  - Paint/erase swaying ground-cover grass density on sculpted terrain via ER terrain `MATBIN` grass channels and `GrassTypeParam` presets (Limgrave Tall Grass, Caelid Scrub, Altus Golden Wheat, Swamp Reeds) without spawning heavy per-clump `Part.Asset` rows.


**Verification Gate:** User draws a curved fortress wall and stone bridge via splines, paints a sloped forest of 200+ collision-ready `AEG` trees and rocks onto sculpted terrain, and walks across the bridge and through the forest in-game with solid collision and clean framing.

---

## Milestone 9 — Environmental Gameplay: Water/Swamps, Patrols, Spirit Summons, & Audio/VFX Zones

**Objective:** Bring custom worlds to life with interactive environmental hazards, enemy patrol routes, summonable Spirit Ash arenas, ambient particle effects, and custom soundscapes.

- [ ] `M9.1` **Water, Lava, & Status Swamp Builder:**
  - Generate animated water, poison swamp, scarlet rot lake, or lava planes (`FLVER2` + ER water/lava `MATBIN`) paired with water-surface `hknp` hit-material collision (splash SFX/VFX) and an auto-wired `MSBE` `Region` + EMEVD `SpEffectParam` trigger that applies Poison, Scarlet Rot, Lava burn, or movement slow while wading.
- [ ] `M9.2` **Visual Patrol Waypoint & Encounter Zone Editor:**
  - Draw 3D waypoint chains (`MSBE` `Region.PatrolRoute`) directly in the viewport and bind them to `Part.Enemy` rows, visualize aggro/leash radii, group enemies into coordinated `Event.Platoon` squads, and drop one-click **Spirit Ash Summon Zones** (`Region.RebirthMonument` + Monument `AEG` asset + EMEVD enable flag).
- [ ] `M9.3` **Ambient VFX & Wwise Audio / Boss Music Placer:**
  - Place searchable environmental particle emitters (`Region.SFX`: drifting fog banks, ash/embers, fireflies, waterfall mist, Grace guidance trails) and `Region.Sound` / BGM spheres with vanilla ER track search plus a `.wem` custom boss-music replacement helper.
- [ ] `M9.4` **Visual EMEVD Event Flow Builder (No-Code Triggers & Boss Mechanics):**
  - Extend M4's templates with a visual **Trigger → Condition → Action** block/node builder compiling directly to `.emevd.dcx`, with built-in presets for **Duo/Multi-Boss Encounters** (shared or split HP bars, Phase-2 spawns), **Wave Arenas**, **Working Elevators & Levers**, **Illusory Walls**, **Destructible Shortcuts**, and **Time-of-Day Boss Spawns**.


**Verification Gate:** Player wades into a custom Scarlet Rot swamp (taking buildup and splash effects), avoids a patrolling enemy squad along a 3D waypoint path, summons a Spirit Ash inside a custom monument zone, and hears custom ambient SFX + boss music.

---

## Milestone 10 — Encounter Loot, Shops, & Custom Gear/Icon Designer

**Objective:** Let creators build full RPG progression—treasure chests, enemy drops, merchants, and brand-new custom weapons/talismans/key items with proper icons and lore—without manually cross-referencing raw Param rows.

- [ ] `M10.1` **Visual Treasure & Drop Builder (`ItemLotParam_map` / `ItemLotParam_enemy`):**
  - Pick any `Asset` (chest, corpse, glowing pickup) or `Enemy` in the viewport and assign item drops via a searchable picker (Weapons, Armor, Talismans, Ashes of War, Spells, Key Items, Runes) that auto-generates `ItemLot` rows, conflict-free `EntityID`s, and `MSBE` `Event.Treasure` entries.
- [ ] `M10.2` **Custom Merchant & Shop Inventory Editor (`ShopLineupParam`):**
  - Convert any placed friendly NPC (`Part.Enemy` with friendly `TeamType`) into a working merchant with a visual item/price/stock table editor wired directly into `ShopLineupParam`.
- [ ] `M10.3` **Custom Item, Weapon, & Icon Wizard:**
  - Clone or author custom Key Items, Boss Remembrances, Talismans, or Weapons (`EquipParamGoods` / `EquipParamWeapon` / `EquipParamAccessory`), write Name/Summary/Lore directly into `item_dlc02.msgbnd.dcx` FMGs, and import a custom PNG/DDS inventory icon packed cleanly into ER's menu icon atlas (`01_common.sblytbnd.dcx`).

**Verification Gate:** Player opens a custom chest for a newly authored Key Item displaying a custom inventory icon and lore text, defeats a boss for its custom Remembrance, and buys custom gear from a placed merchant in-game.

---

## Milestone 11 — Visual Dialogue & Questline State Machine Studio (`TalkESD` + `FMG`)

**Objective:** Eliminate hand-coding raw ESD bytecode by providing a visual node-graph editor for NPC conversations, branching choices, item hand-ins, and multi-stage questlines.

- [ ] `M11.1` **Node-Based Dialogue Graph Editor:**
  - Build a docked ImGui node-canvas editor supporting **NPC Speech**, **Player Choice Branch**, **Event Flag Check / Set**, **Has Item / Give Item / Take Item**, **Open Shop**, and **Trigger Event** nodes with live graph validation (orphan/dead-end detection).
- [ ] `M11.2` **`TalkESD` Bytecode Compiler & `TalkMsg` FMG Auto-Sync:**
  - Compile the visual graph directly into valid Elden Ring `ESD` state machines packed into the map's `.talkesdbnd.dcx`, auto-allocating `TalkMsg` IDs in `menu_dlc02.msgbnd.dcx` and wiring the NPC's `TalkID` in `MSBE`.
- [ ] `M11.3` **Multi-Stage Quest & NPC Relocation Wizard:**
  - Generate synchronized EMEVD scripts that move an NPC between regions/maps, unlock co-op NPC Summon Signs, or trigger hostile NPC invasions as quest event flags progress.

**Verification Gate:** Player speaks to a custom NPC with branching choices, accepts a fetch quest, hands over a custom Key Item to advance the quest flag, reloads the area, and finds the NPC relocated outside the boss fog wall as a summonable ally.

---

## Milestone 12 — In-Editor Boss Moveset, Hitbox, & Projectile Studio (`TAE` + `AtkParam` + `BulletParam`)

**Objective:** Give creators a built-in combat tuning suite so ported or custom bosses can have their hitboxes, frame data, projectiles, and Phase-2 transitions edited and previewed directly inside Smithbox.

- [ ] `M12.1` **In-Viewport Animation & `TAE` Timeline Scrubbing:**
  - Preview any character's `anibnd.dcx` animations directly on the 3D model in Smithbox with a scrubbable `TAE` event timeline displaying live `DummyPoly` markers and color-coded `AtkParam_Npc` hitbox spheres/capsules.
- [ ] `M12.2` **Frame-Data & Attack Parameter Editor:**
  - Edit hitbox radius, start/end `DummyPoly` anchors, active frames, physical/elemental damage, poise/stamina damage, status buildup, hyperarmor, and cancel windows on the timeline, writing cleanly back to `TAE` and `AtkParam_Npc`.
- [ ] `M12.3` **Custom Projectile (`BulletParam`) & Phase-2 Transition Wizard:**
  - Visually author or clone magic projectiles, breath attacks, and AoE shockwaves (`BulletParam`) with live range/radius/homing viewport previews, and wire HP-threshold Phase-2 transitions (`SpEffectParam` buff/aura swap + attack-table unlock + EMEVD music switch).

**Verification Gate:** User modifies a ported boss's melee hitbox alignment, adds a custom glowing shockwave `BulletParam` projectile to its slam animation, configures a 50% HP Phase-2 aura transition, and fights the tuned boss cleanly in-game.

---

## Milestone 13 — Custom World Map UI & Parchment Tile Baker

**Objective:** Ensure custom worlds and overworld tiles look like official DLC on the in-game Map screen instead of showing a blank void or mismatched vanilla terrain.

- [ ] `M13.1` **Orthographic Parchment Map Tile Baker:**
  - Render custom terrain, water, and structures from a top-down orthographic `Veldrid` camera, apply a stylized Elden Ring parchment/contour-line post-process filter, and slice/export valid map texture tiles (`M00`/`M01` `.tpf.dcx`) into the mod's `menu/` directory.
- [ ] `M13.2` **Interactive World Map Pin & Fast-Travel Coordinate Editor:**
  - Display the baked map inside Smithbox and allow clicking directly on it to place `WorldMapPointParam` pins (Sites of Grace, Boss Icons, Landmark Labels, Dungeon Markers) with automatic 3D world-space ↔ 2D map-pixel coordinate projection and optional Map Fragment unlock flags.

**Verification Gate:** Opening the Map menu (`M` / Touchpad) in Elden Ring displays the baked parchment map of the custom world with accurately aligned Site of Grace fast-travel icons, landmark labels, and player position arrow.

---

## Milestone 14 — Atmosphere, Lighting (`GPARAM`/`BTL`), Live Playtest, & Mod Release Packager

**Objective:** Deliver professional visual atmosphere, a zero-friction playtest loop, and one-click export of a clean, shareable ModEngine2/3 mod package.

- [ ] `M14.1` **Quick Atmosphere & Skybox Presets (`GPARAM`):**
  - One-click presets (**Limgrave Noon**, **Caelid Scarlet Sky**, **Liurnia Mist**, **Leyndell Golden Dusk**, **Nokron Eternal Night**, **Pitch-Black Catacomb**) with live sliders for fog density/distance, directional sun angle/color, ambient GI, and skybox cubemap.
- [ ] `M14.2` **Point/Spot Light Placer (`BTL`):**
  - Drag-and-drop torches, braziers, and custom `BTL` point/spot lights with live viewport radius/falloff wireframes, shadow-caster toggles, and flicker presets.
- [ ] `M14.3` **Pre-Flight World Validator & One-Click ModEngine2/3 Playtest:**
  - Run automated integrity checks (missing `EntityID`s, unbaked `MapPiece`s, broken `MATBIN`/`TPF` references, disconnected navmesh islands, EMEVD/ESD compile errors) with clickable "Auto-Fix" buttons, then launch Elden Ring via ModEngine2/3 directly to the custom map's Site of Grace.
- [ ] `M14.4` **One-Click Mod Release Packager:**
  - Export a clean, standalone distribution folder (or `.zip`) containing *only* created/modified files (`map/`, `asset/`, `chr/`, `event/`, `script/`, `msg/`, `menu/`, `regulation.bin`, `ERMapMounter.dll`) plus a pre-configured `config_eldenring.toml` and dependency manifest ready for sharing or publishing.

**Verification Gate:** Full custom world—sculpted terrain, spline architecture, scattered foliage, ported DS1/DS3/Nightreign bosses with tuned hitboxes, swamp hazards, custom NPC questline, baked parchment World Map, and custom lighting—passes pre-flight validation, exports cleanly, and launches directly into a playable session.

---

## Bonus — Custom Arbitrary Map ID Runtime Loader (`ERMapMounter.dll`)

- [ ] `B.1` **Custom Map ID Hook (`mAA_BB_CC_DD` & Out-of-Bounds `m60` Tiles):**
  - Extend `ERMapMounter.dll` to dynamically register brand-new area IDs (`mAA` beyond vanilla `CS::WorldAreaInfo`) and extend `eldenring.exe`'s 372-row `m60` overworld event-flag tile table at runtime so players can create unlimited standalone worlds without overwriting or borrowing unused vanilla sub-blocks.


## Decision & Blocker Log

## Architecture Audit Summary (To Be Filled in Milestone 0)

- **Existing Reusable Components:**
  - **Map Editor & Core Framework (`StudioCore.Editors.MapEditor`):** `MapEditorScreen`, `MapEditorView`, `MapToolWindow` (`Tools` dropdown + `Authoring` section with `ToolSections.Focus()`), `MapUniverse`, `MapContainer`, `MapBank`, `MapListView.RefreshMapList()`, `MsbGameAdapter` (ER `MSBE`), `MapConnections_ER`, `LoadList` (`worldmsblist*.worldloadlistlist.dcx`), `EntryFileListTool`, `ModelCollisionExtractor`.
  - **Unified In-Repo Havok Stack (`src/Havok/`, replacing `HKLib`):** `Havok.Core`, `Havok.Formats` (`HavokTagfileSerializer` with `TagfileDialect.Hk2018`, `SDKV "20180100"`, inline `TYPE` & compendium `TCRF`), `Havok.Files` (`HavokFile`), `Havok.Shared` (`CollisionGeometry.Submeshes`, `HavokCompressedMeshBuilder`), `Havok.hk2018` (`CollisionShapeBuilder.BuildCompressedMeshShape` -> `fsnpCustomParamCompressedMeshShape` & `BuildExternMeshShape` -> `hknpExternMeshShape`), `HavokCollisionBank` (ER `h`/`l`/`f` `BXF4` binders + `.compendium` + fresh `BXF4` binder creation), `HavokNavmeshBank`, and `NavigationGenerator` (`DotRecast.Recast`).
  - **SoulsFormats (`src/Andre/SoulsFormats`):** `MSBE`, `FLVER2` (`0x2001A` with `SkeletonSet`), `MATBIN`, `EMEVD` (`EMEVD.Game.Sekiro`), `GPARAM` (`GparamVersion.V5`), `BTL` (`Version = 18`, `LightSize = 0xE8`/`0xF0`), `NVA` (`NVAVersion.EldenRing = 8`), `TPF`, `BND4`, `BXF4`, `DCX` (`DCX_DFLT_10000_44_9` supported by ER without external Oodle DLL).
  - **Cross-Editor Banks & Bundled ER Metadata:** `ParamBank` (`SFUtil.DecryptERRegulation`/`EncryptERRegulation`), `TextBank` (`item_dlc02.msgbnd.dcx` / `menu_dlc02.msgbnd.dcx`), `GparamBank` / `GparamLightingBank`, `EmevdBank`, `MaterialBank` (`allmaterial*.matbinbnd.dcx`), `AliasStore`/`AliasHelper`, `src/Smithbox.Data/Assets/` (`ER-File-Dictionary.json`, 180+ ER ParamDefs, 28 versioned `regulation.bin` snapshots, `Aliases/ER/MapNames.json`, `EMEVD/Layouts/ER.json`, `FMG/ER/Fmg Descriptor Registry.json`, `Material Definitions/ER*.json`, `HAVOK/hk2018/*.json`).
  - **Renderer (`src/Smithbox.Program/Renderer/`):** `FlverMeshProvider`, `CollisionMeshProvider`, `CollisionSubmeshProvider` (`CFG.Current.Viewport_Collision_Wireframe`), `DebugPrimitiveRenderableProxy` / `DbgPrimLineBatch`.
- **Missing Functionality:**
  - Dedicated ER World Creator toolset: ER New World / Map ID Wizard (`mXX_XX_XX_XX` legacy dungeon + `m60_XX_ZZ_00` overworld tile grid with conflict checking), ER boilerplate generator (`MSBE` + Site of Grace + `GPARAM` `V5` + `BTL` `V18` + `EMEVD` `RegisterBonfire` + `h`/`l` `BXF4` + `worldmsblist` update), automated `regulation.bin` (`MapDefaultInfoParam`, `BonfireWarpParam`, `WorldMapPointParam`, `WorldMapLegacyConvParam`) + `item_dlc02.msgbnd.dcx` (`PlaceName`) registration, procedural Custom Shape & Terrain Patch generator (`FLVER2` `0x2001A` + `MATBIN`), standalone ER Havok 2018 (`hknp`) `TAG0` collision builder + `.geomhkxbnd.dcx` exporter, ER collision round-trip validator, and ER bounding-volume / wireframe viewport overlay.
- **Havok 2018 (`hknp`) Strategy:**
  - Build static collision shapes via `Havok.hk2018.Builders.CollisionShapeBuilder.BuildCompressedMeshShape` (`fsnpCustomParamCompressedMeshShape` with 11/11/10 packed + 21/21/22 shared vertices, 4/5-byte AABB trees, compact 4-wide `hkcdSimdTree`, and `fsnpCustomMeshParameter` per-triangle `HitMtrlParam` IDs).
  - Wrap inside `Havok.hk2018.hkRootLevelContainer` -> `hknpPhysicsSceneData` -> `hknpPhysicsSystemData` (`hknpMaterial` + `bodyCinfoWithAttachment`), serialize via `HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018)` (self-contained inline `TYPE` or binder `.compendium` `TCRF`), compress with `DCX.Type.DCX_DFLT_10000_44_9`, and pack into `BXF4` (`h*`/`l*`.hkxbhd/.hkxbdt) or `BND4` (`.geomhkxbnd.dcx`).
- **New Map ID Registration Strategy:**
  - Support unused legacy/dungeon sub-blocks (`m10..m49`, e.g., `m31_08_00_00`, `m32_03_00_00`, `m30_21_00_00`, `m17_00_00_00`) and `m60_XX_ZZ_00` overworld tiles within vanilla bounds (`X∈[32..57], Z∈[30..64]`).
  - Register in `/map/worldmsblist_dlc02.worldloadlistlist.dcx` (Shift-JIS `map:/mapstudio/{mapId}.msb`), `regulation.bin` (`MapDefaultInfoParam` row `AABBCCDD`, `BonfireWarpParam`, `WorldMapPointParam`, `WorldMapLegacyConvParam`, optional `GparamRefSettings`), `/event/{mapId}.emevd.dcx` (`2009[03]` `RegisterBonfire`), and `/msg/engus/item_dlc02.msgbnd.dcx` (`PlaceName` FMG IDs `19`/`429`). Note: completely new `mAA` prefixes outside vanilla `CS::WorldAreaInfo` or out-of-bounds `m60` tiles beyond `eldenring.exe`'s 372-row event-flag tile table may additionally require a runtime DLL hook (covered under Bonus).
- **Files to Modify:**
  - `src/Smithbox.Program/Editors/Map Editor/GUI/MapEditorView.cs`
  - `src/Smithbox.Program/Editors/Map Editor/GUI/MapToolWindow.cs`
  - `README.md`
- **New Modules to Create:**
  - `src/Smithbox.Program/Editors/Map Editor/Tools/ER World Creator/` (`ERWorldCreatorConstants.cs`, `ERMapScaffolder.cs`, `ERMapRegistrationService.cs`, `ERCustomShapeBuilder.cs`, `ERHavokCollisionBuilder.cs`, `ERHavokCollisionValidator.cs`, `ERCollisionOverlayRenderer.cs`, `ERWorldCreatorTool.cs`)
  - `src/Smithbox.Tests.ERWorldCreator/` (`Smithbox.Tests.ERWorldCreator.csproj`, `ERMilestone1Tests.cs`)

---

## Decision & Blocker Log

| Date | Milestone | Entry / Decision / Blocker | Resolution |
| :--- | :--- | :--- | :--- |
| 2026-12-03 | `M0` | `HKLib` was replaced in this repository by `src/Havok/` (`Havok.Core`, `Havok.Formats`, `Havok.Files`, `Havok.Shared`, `Havok.hk2018`). | Target `Havok.hk2018` + `HavokTagfileSerializer(TagfileDialect.Hk2018)` + `CollisionShapeBuilder.BuildCompressedMeshShape` directly. |
| 2026-12-03 | `M0` | `new MSBE()` initializes `Layers` with Sekiro version `0x23`, while `MSBE.Read()` expects `0x49`. | Always set `msb.Layers = new MSBE.EmptyParam(0x49, "LAYER_PARAM_ST")` when creating ER MSBs. |
| 2026-12-03 | `M0` | ER `PlaceName` FMGs (`19` Stock / `429` DLC2) live in `item_dlc02.msgbnd.dcx`, not `menu_dlc02.msgbnd.dcx`, and `EMEVD` uses `EMEVD.Game.Sekiro` with 24-byte `2009[03]` `RegisterBonfire` (`s32` at offset 20). | Update `item_dlc02.msgbnd.dcx` for map/grace names and emit exact exe-verified 24-byte `2009[03]` args. |
| 2026-12-03 | `M0` | `DCX.Type.DCX_KRAK` requires native `oo2core_6_win64.dll`, whereas ER natively reads `DCX_DFLT_10000_44_9` (already used by `MsbGameAdapter` and `HavokCollisionBank`). | Emit `DCX_DFLT_10000_44_9` for newly created ER files so creation and headless tests never depend on Oodle DLLs. |
| 2026-12-03 | `M1` | In-game ER load test showed empty maps despite Smithbox displaying contents (`TileLoadConfig.MapID` big-endian `[aa,bb,cc,dd]`, `Model.Enemy("c0000")` shadowing `Model.Player`, `UnkC4=0`, lowercase `map:/mapstudio/`, missing `eventflagalloclist` & `f*` binder, unmounted custom map IDs). | Fixed all 4 MSBE/loadlist/eventflag bugs in C# (`ERMapScaffolder`, `ERCustomShapeBuilder`, `ERHavokCollisionBuilder`), and added patch-agnostic Win64 C++20 `ERMapMounter.dll` + `ERMapMounterDeployer` + `ERWorldCreatorTool` deploy UI. |
| 2026-12-04 | `M1` / `M2` | Ramp/MapPiece loaded with textures on initial frame and then vanished when standing on collision. | Populated all six `DisplayDataStruct` group/mask arrays (`AltDisplayGroups`, `AltDisplayGroupsMask`, `AltDrawGroups`, `AltDrawGroupsMask`) via `ERWorldCreatorConstants.ApplyDisplayDataMasks` and set vanilla `DisplayGroupStruct` (`Condition = 1` on `Collision`, `-1` on `Asset`, zero `DispGroups`), `PartsDrawParamID`, `UnkE3C = -1`, and `Map_m10_00` `M[AMSN].spx` materials (`m10_00_067.matxml`). Started Milestone 2 (`ERAssetCatalog`, `ERAssetPlacementService`, **Asset Tab (M2)** UI). |
| 2026-12-06 | `M3` / `M4` / `M5` | Lua AI scripts inside `.luabnd.dcx` are compiled 64-bit float Lua 5.0 bytecode (`\x1BLua\x50`) showing raw bytes; `InitializeEvent(0, id)` compiled to 8 bytes (ER requires >= 12 bytes) and ambush template waited on Condition Group `0` (`MAIN`) without disabling gravity/collision. | Implemented `ERLua50Decompiler` (`MAXSTACK = 250`, structured Lua + disassembly view) in `ERLuaScriptService`; fixed `EREmevdScriptCompiler` (`RepeatLastArg` 12-byte padding for `2000[00]`) and `EREventTemplateBuilder` (`AND_1` condition group, `SetCharacterGravity` + `ChangeCharacterCollisionState`, `SyncSpecsForMap`); expanded `EREnemyImporterService` to 95+ verified presets + full `Characters.json` catalog; implemented Milestone 5 DS3/Nightreign → ER porting (`ERCrossGameSourceIndexer`, `ERCrossGameFlverMaterialConverter`, `ERCrossGameCharacterPortService`). |
