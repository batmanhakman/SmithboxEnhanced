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
| **Current Milestone** | Milestone 0 — Repository Investigation & Architecture Audit |
| **Active Task** | `M0.1` — Inspect Smithbox ER Map Editor, `MSBE`, `AEG` Asset pipeline, and `HKLib` Havok 2018 (`hknp`) support |
| **Last Verified Build** | `Not yet built` |
| **Current Blockers** | `None` |
| **Next Immediate Action** | Complete `M0.1`–`M0.4` and populate the Architecture Audit Summary below. |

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

- [ ] `M0.1` Inspect Smithbox's `MapEditor`, `ModelEditor`, `ParamEditor`, `SoulsFormats` (`MSBE`, `FLVER2`, `MATBIN`, `EMEVD`, `GPARAM`, `BTL`), and `Alias` systems for Elden Ring.
- [ ] `M0.2` Audit `HKLib` / `SoulsFormats` support for **Havok 2018 (`hknp`)** serialization/deserialization (map `h*`/`l*` `.hkx`, asset `.geomhkxbnd.dcx`, and navmesh `.nva`/`.nvmhktbnd`). Identify existing builders vs. missing packing logic.
- [ ] `M0.3` Audit Elden Ring's **New Map ID** requirements: document what `MSBE`, `WorldMap`, `MapName` FMGs, `GPARAM`, and `regulation.bin` params (`WorldMapPointParam`, `BonfireWarpParam`, `LoadBalancerDrawDistScaleParam`, etc.) are required to register a brand-new map ID or overworld tile (`m60_XX_XX_00` / `mXX_XX_XX_XX`), and whether a runtime DLL hook is needed for unregistered map IDs.
- [ ] `M0.4` Document findings in the **Architecture Audit Summary** section at the bottom of this file.

**Verification Gate:** Architecture Audit Summary is populated and the existing Smithbox solution compiles cleanly.

---

## Milestone 1 — Vertical Slice: "New World & Custom Shapes" (Map Scaffolder + Havok `hknp` Generator)

**Objective:** Prove the end-to-end Elden Ring world pipeline works in-game. A user can create a brand-new map ID (or clean overworld/dungeon slot), generate custom shapes, bake Havok 2018 collision, and physically stand on it in Elden Ring.

### 1A. New World & Map ID Scaffolder
- [ ] `M1.1` Build a **"New World / New Map ID" Wizard** supporting:
  - **Legacy Dungeon / Standalone Map** (`mXX_XX_XX_XX`)
  - **Overworld Tile Grid** (`m60_XX_XX_00` single or multi-tile starter)
  - Automatic ID conflict checking against vanilla Elden Ring maps.
- [ ] `M1.2` Generate minimal valid boilerplate files: `MSBE` (with default player spawn & Site of Grace), baseline `GPARAM` (visible daylight/skybox), empty `BTL`, empty `EMEVD`, and map/collision binders.
- [ ] `M1.3` Auto-register the new map in `regulation.bin` (`BonfireWarpParam`, `WorldMapPointParam`, etc.) and `MapName` FMGs so the player can warp directly into the new world.

### 1B. Custom Shape & Terrain Generator
- [ ] `M1.4` Build a **Custom Shape Generator** panel in the Map Editor viewport with live parameters (dimensions, segments, bevel/step count, UV scale, `MATBIN` material preset):
  - **Primitives:** Box/Floor, Wall, Cylinder/Pillar, Ramp, Archway, Stairs (straight & spiral).
  - **Basic Terrain Patch:** Subdivided grid plane with procedural height/noise or simple brush-elevation for quick outdoor ground.
- [ ] `M1.5` Export generated shapes directly as valid Elden Ring `FLVER2` meshes referencing valid `MATBIN` shaders + `TPF` textures, auto-registered in `MSBE`.

### 1C. Havok 2018 (`hknp`) Collision Generator
- [ ] `M1.6` Build geometry extractor: extract world-space vertices/indices from selected `FLVER2` shapes/map pieces, deduplicate vertices, and strip degenerate triangles.
- [ ] `M1.7` Implement **Havok 2018 (`hknp`) Collision Builder**: generate valid Hi-res (`h*`) and Lo-res (`l*`) collision `.hkx` meshes (and optional `.geomhkxbnd.dcx` for custom reusable assets) with valid bounding volumes, BVH acceleration, and assignable surface/hit-material presets (Stone, Grass, Wood, Water, Killplane, Camera-Ignore).
- [ ] `M1.8` Auto-wire `MSBE` collision parts, `DrawGroups` / `DispGroups`, and add viewport collision visualization modes (Wireframe, Combined, Bounding Volumes) + round-trip validator.

**Verification Gate:** Newly created Map ID loads in Elden Ring via ModEngine2/3; player spawns on custom-generated shapes/stairs, sees lit `MATBIN` textures, walks/jumps without falling through, and camera collides properly.

---

## Milestone 2 — Collision-Ready Asset Tab & Drag-and-Drop World Building

**Objective:** Provide a Unity/Unreal-style **Asset Tab** where users browse all Elden Ring assets with visual thumbnails and drag-and-drop models into the viewport **with collisions already active**.

### 2A. Global Asset Indexer & Categorized Asset Tab
- [ ] `M2.1` Build a background indexer scanning Elden Ring's `asset/aeg/` (`AEG` models with built-in `.geomhkxbnd.dcx` collision), `map/` (`MapPiece`), and `chr/` (`Enemy`) archives, paired with Smithbox Alias names and tags.
- [ ] `M2.2` Create a docked **Asset Tab** UI with instant search, favorites, and filters:
  - **Collision-Ready Assets (`AEG`)** — ruins, rocks, trees, architecture, props (badge indicating built-in Havok collision).
  - **Map Pieces (`MapPiece`)** — large architectural chunks from any vanilla map.
  - **Enemies & NPCs (`chr`)** — bosses, mobs, wildlife.
  - **Custom Prefabs** — user-saved multi-asset groups.

### 2B. On-Demand Thumbnail Baker
- [ ] `M2.3` Use Smithbox's existing `Veldrid` renderer with an offscreen camera to render 128×128 preview thumbnails on demand as the user scrolls, caching PNGs to disk.

### 2C. Drag-and-Drop Placement & Snapping
- [ ] `M2.4` Implement ImGui drag-and-drop (`BeginDragDropSource` on Asset Tab tiles → `BeginDragDropTarget` on the 3D Map Viewport).
- [ ] `M2.5` Implement viewport raycasting on drop to snap assets cleanly onto existing terrain/collision, with toggleable **Grid Snap**, **Surface Normal Alignment**, and **Random Rotation/Scale** (for foliage/rocks).
- [ ] `M2.6` Automate `MSBE` registration:
  - For **`AEG` Assets**: auto-register `Model.Asset` + `Part.Asset` with collision active immediately (no manual baking required).
  - For **`MapPiece`s**: auto-copy `FLVER2` + required `TPF`/`MATBIN` dependencies into the target map and flag for Havok collision baking.
- [ ] `M2.7` Add **Prefab / Multi-Asset Grouping**: allow selecting multiple placed assets and saving them as a reusable prefab in the Asset Tab.

**Verification Gate:** User drags `AEG` ruins, trees, and a Limgrave castle wall from the Asset Tab into the custom world; `AEG` assets have immediate solid collision in-game without extra steps, and `MapPiece`s render with textures and baked collision.

---

## Milestone 3 — Navmesh Generation & Enemy Placement

**Objective:** Allow dropping enemies into the custom world with working pathfinding, AI scripts, and VFX.

### 3A. Elden Ring Navmesh (`NVA` / `nvmhktbnd`) Generator
- [ ] `M3.1` Implement a walkable-surface navmesh generator from the map's collision geometry (filtering by slope angle, step height, and agent radius).
- [ ] `M3.2` Export Elden Ring-compatible navmesh data (`NVA` + Havok AI `nvmhktbnd.dcx`) and link it in `MSBE` so enemies navigate across custom terrain, stairs, and `AEG` structures.

### 3B. One-Click Enemy Importer
- [ ] `M3.3` Automate `MSBE` enemy registration: add `Model.Enemy` + `Part.Enemy`, assign valid `NpcParamID` / `NpcThinkParamID`, auto-assign conflict-free `EntityID`s, and wire `DrawGroups` / `CollisionName`.
- [ ] `M3.4` Automatically pull required AI (`luabnd.dcx`) and VFX (`ffxbnd.dcx`) dependencies if the enemy relies on map-specific scripts or effects.

**Verification Gate:** User drags enemies into the custom world; in-game, they patrol, chase the player across custom shapes/navmesh, climb stairs, and attack with full VFX.

---

## Milestone 4 — Integrated Script Editor (`EMEVD` + Lua AI + Visual Templates)

**Objective:** Provide a built-in Script Editor inside Smithbox so users can author world events, bosses, warps, and AI behaviors without leaving the editor.

### 4A. Code Editor Panel (`EMEVD` & Lua)
- [ ] `M4.1` Build a docked **Script Editor** tab supporting:
  - **EMEVD Event Scripts** (DarkScript3-compatible JS/EMEDF syntax) compiled directly to `.emevd.dcx`.
  - **Lua AI Scripts** (`.lua` inside `.luabnd.dcx`) with syntax highlighting, line numbers, error diagnostics, and save/compile buttons.
- [ ] `M4.2` Add **Viewport-to-Script Entity Picker**: click any `Region`, `Enemy`, `Asset`, or `Site of Grace` in the 3D viewport to copy/insert its `EntityID` directly into the active script.

### 4B. Visual Event Template Builder
- [ ] `M4.3` Add a **Template Generator** toolbar that injects clean, editable EMEVD code for common gameplay loops:
  - **Boss Encounter:** Fog wall + Trigger Region + Boss HP bar + Music + Victory Flag + Item/Rune Reward.
  - **Ambush / Spawn Trigger:** Player enters Region → Enable Enemy / Play animation.
  - **Interactive Object:** Pull lever / open door / chest → Set Event Flag + play animation.
  - **Site of Grace & Warp:** Register a functional resting/fast-travel Grace and optional Sending Gate warp to/from vanilla Elden Ring.

**Verification Gate:** User creates a Site of Grace, a trigger-box ambush, and a full boss encounter using the Script Editor; compiles with zero errors and runs cleanly in-game.

---

## Milestone 5 — Automatic Cross-Game Porting Pipeline (DS3 / Nightreign → Elden Ring)

**Objective:** Automate porting models, assets, and enemies from **Dark Souls 3**, **Elden Ring: Nightreign**, and other supported FromSoftware titles directly into Elden Ring inside Smithbox.

### 5A. Source Game Indexer & Asset Importer
- [ ] `M5.1` Add a **Cross-Game Porting** panel where the user points to their DS3 / Nightreign / Sekiro game directories (or unpacked folders) and browses port candidates.

### 5B. Model, Material (`MTD` → `MATBIN`), & Texture Conversion
- [ ] `M5.2` **FLVER2 Conversion:** Convert source `FLVER2` meshes to Elden Ring `FLVER2` format (fixing bone weights, vertex buffers, and bounding boxes).
- [ ] `M5.3` **Material Remapping:** Automatically map DS3 `.mtd` shaders (and Nightreign `.matbin` differences) to valid Elden Ring `.matbin` presets and repack textures into ER `.tpf.dcx` / `.texbnd.dcx`.
- [ ] `M5.4` **Auto-Collision Wrapping:** Optionally wrap ported static props/architecture as custom Elden Ring `AEG` assets with freshly baked `hknp` `.geomhkxbnd.dcx` collision so they appear in the Asset Tab.

### 5C. Enemy & Boss Porting (Skeleton, Animations, TAE, Params)
- [ ] `M5.5` **Havok Skeleton & Animation Upgrade:** Automate Havok 2014 (DS3) → Havok 2018 (ER) conversion (and Nightreign → ER compatibility patching) for skeletons and `.hkx` animations, packing into `anibnd.dcx` / `chrbnd.dcx`.
- [ ] `M5.6` **TAE & Sound Remapping:** Remap source `TAE` event IDs/structures to Elden Ring's TAE layout, strip incompatible events, and map sound/VFX hooks to valid ER IDs or fallback templates.
- [ ] `M5.7` **Param & AI Scaffolding:** Auto-generate starter `NpcParam`, `NpcThinkParam`, and `AtkParam_Npc` rows in `regulation.bin` and attach a working AI script (ported Lua or selectable ER AI template).

**Verification Gate:** User selects a DS3 architectural piece and a DS3/Nightreign enemy in the Porting panel; both convert automatically, appear in the custom Elden Ring world with intact textures, animations, hitboxes, and collision, and function in-game.

---

## Milestone 6 — Atmosphere, Lighting, & One-Click Playtest Polish

**Objective:** Give the custom world professional atmosphere and a fast iteration loop.

- [ ] `M6.1` **Quick Atmosphere & Skybox Presets (`GPARAM`):** One-click presets (Limgrave Noon, Caelid Scarlet Sky, Liurnia Fog, Leyndell Dusk, Nokron Underground, Pitch-Black Dungeon) with live sliders for fog distance, sun angle, and ambient color.
- [ ] `M6.2` **Point/Spot Light Placer (`BTL`):** Drag-and-drop torches, braziers, and custom `BTL` lights with live viewport radius preview.
- [ ] `M6.3` **World Validator & One-Click Playtest:** Pre-flight check (missing `EntityID`s, unbaked `MapPiece`s, broken `MATBIN` references, EMEVD syntax errors) + one-click launch into Elden Ring via ModEngine2/3 directly to the custom map's Site of Grace.

**Verification Gate:** Full custom world with custom terrain, `AEG` assets, ported DS3/Nightreign content, custom lighting, and scripted boss encounter passes pre-flight validation and launches directly into a playable session.

---
## BONUS ** ONLY WHEN DONE **
- **Make it able to create new map id meaning, the game can load custom map ids created by the player**
## Decision & Blocker Log

## Architecture Audit Summary (To Be Filled in Milestone 0)

- **Existing Reusable Components:** *(Pending M0)*
- **Missing Functionality:** *(Pending M0)*
- **Havok 2018 (`hknp`) Strategy:** *(Pending M0)*
- **New Map ID Registration Strategy:** *(Pending M0)*
- **Files to Modify:** *(Pending M0)*
- **New Modules to Create:** *(Pending M0)*

---

## Decision & Blocker Log

| Date | Milestone | Entry / Decision / Blocker | Resolution |
| :--- | :--- | :--- | :--- |
| *YYYY-MM-DD* | `M0` | *Log architectural decisions, format quirks, and blockers here.* | *Open* |
