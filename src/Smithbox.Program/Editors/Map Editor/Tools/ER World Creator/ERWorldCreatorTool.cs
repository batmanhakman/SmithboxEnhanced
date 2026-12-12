using Hexa.NET.ImGui;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Editors.Viewport;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Veldrid.Utilities;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>
/// Authoring UI panel for the Elden Ring World Creator Suite (Milestone 1: Map Scaffolder,
/// Custom Shape & Terrain Generator, Havok 2018 hknp Collision Builder, Visualization, and Validator).
/// </summary>
public sealed class ERWorldCreatorTool
{
    private readonly MapEditorView View;
    private readonly ProjectEntry Project;

    public readonly ERCollisionOverlayRenderer CollisionOverlay = new();

    // 1A: New World & Map ID Scaffolder
    private ERWorldMode WorldMode = ERWorldMode.LegacyDungeon;
    private int PresetIndex = 0;
    private string CustomMapId = ERWorldCreatorConstants.MapSlotPresets[0].MapId;
    private int OverworldGridW = 1;
    private int OverworldGridD = 1;
    private Vector3 PlayerSpawnPosition = new(0.0f, 1.0f, 0.0f);
    private bool IncludeSiteOfGrace = true;
    private Vector3 GraceOffset = new(3.0f, -1.0f, 3.0f);
    private bool IncludeStarterFloor = true;
    private Vector3 StarterFloorSize = new(32.0f, 1.0f, 32.0f);
    private bool IncludeEmevdGraceRegistration = true;
    private bool UpdateWorldLoadList = true;
    private bool UpdateEventFlagAllocList = true;
    private bool AutoRegisterParamsAndFmg = true;
    private string DisplayName = "Custom Realm";
    private string GraceName = "Custom Realm Grace";
    private bool OverwriteExisting = false;
    private bool LoadScaffoldedImmediately = true;
    private ERMapMounterDeployResult? LastDeployResult;

    // 1B: Custom Shape & Terrain Generator
    private ERShapeType ShapeType = ERShapeType.BoxFloor;
    private Vector3 ShapeSize = new(16.0f, 1.0f, 16.0f);
    private float ShapeUvScale = ERWorldCreatorConstants.MaterialPresets[0].DefaultUvScale;
    private bool ShapeAnchorTopAtOrigin = true;
    private int ShapeSegments = 16;
    private float ShapeBevelSize = 0.0f;
    private float ArchOpeningWidthRatio = 0.55f;
    private float ArchOpeningHeightRatio = 0.65f;
    private int StairSteps = 10;
    private float SpiralInnerRadius = 1.5f;
    private float SpiralOuterRadius = 5.0f;
    private float SpiralSweepDegrees = 360.0f;
    private bool SpiralIncludePillar = true;

    // Terrain Patch & Brush Controls
    private int TerrainSegments = 24;
    private float TerrainNoiseAmp = 2.5f;
    private float TerrainNoiseFreq = 0.08f;
    private int TerrainNoiseOctaves = 3;
    private int TerrainNoiseSeed = 1337;
    private float TerrainEdgeFalloff = 0.25f;
    private float TerrainThickness = 2.0f;
    private ERTerrainBrushMode BrushMode = ERTerrainBrushMode.Raise;
    private Vector2 BrushCenterXZ = Vector2.Zero;
    private float BrushRadius = 8.0f;
    private float BrushStrength = 2.5f;
    private float BrushTargetHeight = 0.0f;
    private readonly List<ERTerrainBrushStroke> PendingBrushStrokes = new();

    private int MaterialPresetIndex = 0;
    private string CustomMatbinPath = ERWorldCreatorConstants.MaterialPresets[0].MatbinPath;
    private bool SpawnAtPlacementOrb = true;
    private Vector3 ManualSpawnPosition = Vector3.Zero;
    private bool AutoBakeShapeCollision = true;
    private string ExportAegId = "aeg900_001";

    // 1C: Havok 2018 (hknp) Collision Builder
    private int SurfacePresetIndex = 0;
    private uint CustomHitMaterialId = ERWorldCreatorConstants.CollisionSurfacePresets[0].HitMaterialId;
    private byte CustomHitFilterId = ERWorldCreatorConstants.CollisionSurfacePresets[0].HitFilterId;
    private string RequestedCollisionId6 = "";
    private bool BuildHiRes = true;
    private bool BuildLoRes = true;
    private bool RegisterCollisionInMsb = true;
    private bool FlipExtractedFlverWinding = true;

    // Status & Validation
    public bool FocusRequested;
    private string StatusMessage = "";
    private bool StatusIsError = false;
    private List<ERCollisionValidationReport> LastValidationReports = new();

    private HashSet<string> CachedVanillaMapIds;

    // Milestone 2: Global Asset Catalog, Asset Tab & Prefabs
    public const string AssetDragDropPayloadType = "ER_ASSET_CATALOG_ENTRY";
    public readonly ERAssetCatalog AssetCatalog = new();
    public ERAssetCatalogEntry DraggingAssetEntry { get; private set; }
    private ERAssetCategory AssetCategoryFilter = ERAssetCategory.AegAsset;
    private ERAssetSourceFilter AssetSourceFilter = ERAssetSourceFilter.All;
    private ERAssetThemeFilter AssetThemeFilter = ERAssetThemeFilter.All;
    private int AssetZoneFilterIndex = 0;
    private bool AssetFeaturedOnly = false;
    private string AssetSearchQuery = "";
    private bool AssetCollisionReadyOnly = false;
    private bool AssetFavoritesOnly = false;
    private List<ERAssetCatalogEntry> CachedAssetMatches = new();
    private string CachedAssetQueryKey;
    private int CachedAssetCatalogVersion = -1;
    private ERAssetCatalogEntry SelectedAssetEntry;
    private bool AssetUsePlacementOrb = true;
    private Vector3 AssetManualPosition = Vector3.Zero;
    private bool AssetUseGridSnap = false;
    private float AssetGridSnapSize = 1.0f;
    private bool AssetAlignToSurfaceNormal = false;
    private bool AssetRandomYaw = false;
    private float AssetRandomScaleMin = 1.0f;
    private float AssetRandomScaleMax = 1.0f;
    private bool AssetAutoBakeMapPieceCollision = true;
    private bool AssetUseThumbnails = false;
    private ModelPreviewBrowser AssetPreviewBrowser;
    private string NewPrefabName = "MyPrefab";

    // Milestone 3: Navmesh Generation & Enemy Placement
    private float NavMaxSlopeDegrees = 42.0f;
    private float NavMaxStepHeight = 0.6f;
    private float NavAgentRadius = 0.45f;
    private int NavModelId = 100;
    private string NavLastSummary = "";

    private int EnemyPresetIndex = 0;
    private int EnemyCategoryIndex = 0;
    private string EnemySearchQuery = "";
    private List<EREnemyPreset> CachedEnemyCatalog;
    private string EnemyChrId = EREnemyImporterService.DefaultEnemyPresets[0].ChrId;
    private int EnemyNpcParamId = EREnemyImporterService.DefaultEnemyPresets[0].NpcParamId;
    private int EnemyThinkParamId = EREnemyImporterService.DefaultEnemyPresets[0].ThinkParamId;
    private int EnemyTalkId = -1;
    private bool EnemySpawnAtOrb = true;
    private Vector3 EnemyManualPosition = new(0f, 0f, 6f);
    private bool EnemyPullDependencies = true;
    private string EnemyLastSummary = "";

    // Milestone 4: Integrated Script Editor (EMEVD + Lua AI + Visual Templates + Viewport Picker)
    private int ScriptEditorMode = 0; // 0 = EMEVD, 1 = Lua AI
    private string EmevdScriptText = EREmevdScriptCompiler.BuildStarterMapScript("m31_08_00_00", 3108950u, 31081950u);
    private string LuaBinderVfsPath = "/script/aicommon.luabnd.dcx";
    private string LuaInnerScriptName = "custom_goal.lua";
    private string LuaScriptText = ERLuaScriptService.BuildStarterGoalScript("CustomGoal_Battle");
    private List<ERLuaEntry> LoadedLuaEntries = new();
    private int SelectedLuaEntryIndex = -1;
    private string LuaLoadedFormatInfo = "Plain Lua source";
    private bool ShowLuaDisassembly = false;
    private string LuaDisassemblyText = "";
    private List<ERScriptDiagnostic> ScriptDiagnostics = new();
    private string LastSyncedTemplateMapId = "";

    private int TemplateKindIndex = 0;
    private ERBossEncounterTemplateSpec BossTplSpec = new();
    private ERAmbushTemplateSpec AmbushTplSpec = new();
    private ERInteractiveObjectTemplateSpec InteractTplSpec = new();
    private ERGraceWarpTemplateSpec GraceWarpTplSpec = new();
    private ERDuoBossIntroCutsceneSpec DuoBossTplSpec = new();

    // Milestone 5: Cross-Game Porting Pipeline (DS3 / Nightreign -> Elden Ring)
    private ERPortSourceGame PortSourceGame = ERPortSourceGame.DS3;
    private string PortSourceDirectory = "";
    private ERPortSourceIndexResult PortIndexResult;
    private int PortKindFilterIndex = 0; // 0=All, 1=Characters, 2=Props/Assets, 3=Map Pieces
    private string PortSearchQuery = "";
    private ERPortCandidate SelectedPortCandidate;
    private string PortTargetAegId = "aeg950_001";
    private bool PortBakeAegCollision = true;
    private int PortSurfacePresetIndex = 0;
    private string PortTargetChrId = "c8500";
    private int PortTargetNpcParamId = 85000000;
    private int PortTargetThinkParamId = 85000000;
    private int PortTargetBattleGoalId = 850000;
    private bool PortAllowOverwriteExistingId = false;
    private int PortParamTemplateIndex = 1;
    private bool PortUpgradeHavok = true;
    private bool PortRemapTae = true;
    private bool PortStripIncompatibleTae = true;
    private bool PortRemapTaeSounds = true;
    private bool PortScaffoldParams = true;
    private bool PortAttachAiScript = true;
    private Task<Action> PortWork;
    private CancellationTokenSource PortCancellation;
    private string PortOperation;
    private (string Chr, int Npc, int Think, int Goal) PortConflictKey;
    private ERCharacterIdConflictInfo PortConflict;
    private long PortConflictExpires;
    private bool PortSpawnInActiveMap = true;
    private string PortRepairStatus = "";
    private string PortLastSummary = "";
    private bool PendingFocusScriptEditorTab = false;
    private string LastPortedChrId = "";
    private string LastPortedLuaVfsPath = "";

    // Ported Character Customizer (5D: Attack Projectiles / Fire Spit & Separate AI)
    private List<string> PortedChrList = new();
    private int SelectedPortedChrIndex = -1;
    private ERPortedCharacterProfile ActivePortedProfile;
    private int SelectedAttackAnimIndex = 0;
    private int SelectedBulletPresetIndex = 0;
    private int CustomBulletParamId = 4500110;
    private int AttackBulletDummyPolyId = 220;
    private float AttackBulletStartTime = 1.0f;
    private float AttackBulletEndTime = 1.6f;

    public void RequestFocus() => FocusRequested = true;

    public ERWorldCreatorTool(MapEditorView view, ProjectEntry project)
    {
        View = view;
        Project = project;
        AssetPreviewBrowser = project != null ? new ModelPreviewBrowser(project) : null;
    }

    public bool CanUse() => Project?.Descriptor.ProjectType is ProjectType.ER;

    public void Update()
    {
        CollisionOverlay.Update(View);
        if (PortWork == null) return;
        if (!Project.IsSelected) PortCancellation.Cancel();
        if (!PortWork.IsCompleted) return;

        try
        {
            var complete = PortWork.GetAwaiter().GetResult();
            PortCancellation.Token.ThrowIfCancellationRequested();
            complete();
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Port operation cancelled. No files published.";
            StatusIsError = false;
        }
        catch (Exception error)
        {
            StatusMessage = $"{PortOperation} failed: {error.Message}";
            PortLastSummary = StatusMessage;
            StatusIsError = true;
        }
        finally
        {
            PortWork = null;
            PortCancellation.Dispose();
            PortCancellation = null;
            PortConflict = null;
        }
    }

    public void OnToolWindow()
    {
        if (!CanUse())
            return;

        if (ImGui.BeginTabBar("##erWorldCreatorTabs"))
        {
            if (ImGui.BeginTabItem("World & Shapes (M1)##erTabM1"))
            {
                DrawScaffolderSection();
                GUI.Spacer();

                DrawShapeGeneratorSection();
                GUI.Spacer();

                DrawCollisionBuilderSection();
                GUI.Spacer();

                DrawVisualizationSection();
                GUI.Spacer();

                DrawValidatorSection();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Asset Tab (M2)##erTabM2"))
            {
                DrawAssetCatalogTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Navmesh & Enemies (M3)##erTabM3"))
            {
                DrawMilestone3Tab();
                ImGui.EndTabItem();
            }

            var scriptTabFlags = PendingFocusScriptEditorTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
            if (ImGui.BeginTabItem("Script Editor (M4)##erTabM4", scriptTabFlags))
            {
                PendingFocusScriptEditorTab = false;
                DrawScriptEditorTab();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("Cross-Game Port (M5)##erTabM5"))
            {
                DrawCrossGamePortTab();
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        if (!string.IsNullOrEmpty(StatusMessage))
        {
            GUI.Spacer();
            var color = StatusIsError ? UI.Current.ImGui_Invalid_Text_Color : UI.Current.ImGui_AliasName_Text;
            GUI.WrappedTextColored(color, StatusMessage);
        }
    }

    private void DrawScaffolderSection()
    {
        if (!ImGui.CollapsingHeader("1A. New World & Map ID Wizard##erCreatorScaffold", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        ImGui.TextUnformatted("World Type:");
        if (ImGui.RadioButton("Legacy Dungeon##erModeLegacy", WorldMode == ERWorldMode.LegacyDungeon))
        {
            WorldMode = ERWorldMode.LegacyDungeon;
            CustomMapId = ERWorldCreatorConstants.MapSlotPresets[0].MapId;
            PresetIndex = 0;
        }
        ImGui.SameLine();
        if (ImGui.RadioButton("Overworld Tile Grid (m60)##erModeOverworld", WorldMode == ERWorldMode.OverworldTileGrid))
        {
            WorldMode = ERWorldMode.OverworldTileGrid;
            int idx = ERWorldCreatorConstants.MapSlotPresets.ToList().FindIndex(p => p.IsOverworld);
            if (idx >= 0)
            {
                PresetIndex = idx;
                CustomMapId = ERWorldCreatorConstants.MapSlotPresets[idx].MapId;
            }
        }

        ImGui.TextUnformatted("Starter Map Slot Preset:");
        ImGui.SetNextItemWidth(-1);
        var currentPreset = ERWorldCreatorConstants.MapSlotPresets[PresetIndex];
        if (ImGui.BeginCombo("##erScaffoldPreset", currentPreset.Label))
        {
            for (int i = 0; i < ERWorldCreatorConstants.MapSlotPresets.Count; i++)
            {
                var p = ERWorldCreatorConstants.MapSlotPresets[i];
                if (ImGui.Selectable($"{p.Label}##erPreset{i}", i == PresetIndex))
                {
                    PresetIndex = i;
                    CustomMapId = p.MapId;
                    WorldMode = p.IsOverworld ? ERWorldMode.OverworldTileGrid : ERWorldMode.LegacyDungeon;
                }
            }
            ImGui.EndCombo();
        }
        GUI.Tooltip(currentPreset.Notes);

        ImGui.TextUnformatted("Target Map ID (mAA_BB_CC_DD):");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##erScaffoldMapId", ref CustomMapId, 16);

        if (WorldMode == ERWorldMode.OverworldTileGrid)
        {
            ImGui.SliderInt("Grid Width (X tiles)##erGridW", ref OverworldGridW, 1, 4);
            ImGui.SliderInt("Grid Depth (Z tiles)##erGridD", ref OverworldGridD, 1, 4);
        }

        // Live conflict detection against vanilla ER maps and project folder
        var conflicts = EvaluateConflicts();
        foreach (var c in conflicts.Take(4))
        {
            var col = c.Status == ERMapConflictStatus.Clean
                ? UI.Current.ImGui_AliasName_Text
                : c.Status == ERMapConflictStatus.OutOfOverworldBounds
                    ? UI.Current.ImGui_Warning_Text_Color
                    : UI.Current.ImGui_Invalid_Text_Color;
            GUI.WrappedTextColored(col, $"{c.MapId}: {c.Notes}");
        }
        if (conflicts.Count > 4)
            GUI.WrappedText($"... and {conflicts.Count - 4} more tile(s).");

        ImGui.DragFloat3("Player Spawn##erPlayerSpawn", ref PlayerSpawnPosition, 0.25f);
        ImGui.Checkbox("Include Site of Grace + Warp Point##erIncGrace", ref IncludeSiteOfGrace);
        if (IncludeSiteOfGrace)
            ImGui.DragFloat3("Grace Offset from Spawn##erGraceOffset", ref GraceOffset, 0.25f);

        ImGui.Checkbox("Include Starter Floor + Havok 2018 Collision##erStarterFloor", ref IncludeStarterFloor);
        if (IncludeStarterFloor)
            ImGui.DragFloat3("Floor Size (W, H, D)##erStarterFloorSize", ref StarterFloorSize, 0.5f, 1.0f, 256.0f);

        ImGui.Checkbox("Generate Starter EMEVD (RegisterBonfire)##erStarterEmevd", ref IncludeEmevdGraceRegistration);
        ImGui.Checkbox("Register in worldmsblist (all load lists)##erWorldLoadList", ref UpdateWorldLoadList);
        ImGui.Checkbox("Register in eventflagalloclist (flag allocator)##erEventFlagAllocList", ref UpdateEventFlagAllocList);
        ImGui.Checkbox("Auto-Register regulation.bin + PlaceName FMG##erAutoReg", ref AutoRegisterParamsAndFmg);

        if (AutoRegisterParamsAndFmg)
        {
            ImGui.InputText("World Display Name##erDispName", ref DisplayName, 64);
            ImGui.InputText("Site of Grace Name##erGraceName", ref GraceName, 64);
        }

        ImGui.Checkbox("Overwrite Existing Files (.bak saved)##erOverwrite", ref OverwriteExisting);
        ImGui.Checkbox("Load Scaffolded Map Immediately##erLoadNow", ref LoadScaffoldedImmediately);

        bool idValid = ERWorldCreatorConstants.IsValidErMapId(CustomMapId);
        ImGui.BeginDisabled(!idValid);
        if (ImGui.Button("Scaffold Elden Ring World##erScaffoldBtn", new Vector2(-1, 0)))
        {
            var opts = new ERMapScaffoldOptions
            {
                Mode = WorldMode,
                MapId = CustomMapId,
                GridWidth = OverworldGridW,
                GridDepth = OverworldGridD,
                PlayerSpawnPosition = PlayerSpawnPosition,
                IncludeSiteOfGrace = IncludeSiteOfGrace,
                GraceOffset = GraceOffset,
                IncludeStarterFloor = IncludeStarterFloor,
                StarterFloorSize = new Vector3(
                    MathF.Max(StarterFloorSize.X, 1.0f),
                    MathF.Max(StarterFloorSize.Y, 0.2f),
                    MathF.Max(StarterFloorSize.Z, 1.0f)),
                StarterSurfacePreset = ERWorldCreatorConstants.CollisionSurfacePresets[SurfacePresetIndex],
                StarterMaterialPreset = ERWorldCreatorConstants.MaterialPresets[MaterialPresetIndex],
                IncludeEmevdGraceRegistration = IncludeEmevdGraceRegistration,
                UpdateWorldLoadList = UpdateWorldLoadList,
                UpdateEventFlagAllocList = UpdateEventFlagAllocList,
                AutoRegisterParamsAndFmg = AutoRegisterParamsAndFmg,
                DisplayName = DisplayName,
                GraceName = GraceName,
                OverwriteExisting = OverwriteExisting,
                LoadImmediately = LoadScaffoldedImmediately
            };

            var res = ERMapScaffolder.ScaffoldIntoProject(View, opts);
            if (res.Success)
            {
                StatusIsError = false;
                var regSummary = res.RegistrationResult != null
                    ? $" | Params: {res.RegistrationResult.UpdatedParams.Count}, FMGs: {res.RegistrationResult.UpdatedFmgEntries.Count}"
                    : "";
                StatusMessage = $"Scaffolded {string.Join(", ", res.CreatedMapIds)} ({res.WrittenVfsPaths.Count} files{regSummary}).";
                LastValidationReports = res.ValidationReports;
                CollisionOverlay.Invalidate();
            }
            else
            {
                StatusIsError = true;
                StatusMessage = res.Error ?? "ER world scaffolding failed.";
            }
        }
        ImGui.EndDisabled();

        var activeMap = View.Selection.SelectedMapContainer;
        ImGui.BeginDisabled(activeMap == null);
        if (ImGui.Button("Register Active Map in regulation.bin & FMG##erRegActiveBtn", new Vector2(-1, 0)) && activeMap != null)
        {
            var req = ERMapRegistrationRequest.FromMapId(activeMap.Name, DisplayName, GraceName, PlayerSpawnPosition + GraceOffset);
            var regRes = ERMapRegistrationService.RegisterInProject(Project, req);
            StatusIsError = !regRes.Success;
            StatusMessage = regRes.Success
                ? $"Registered {activeMap.Name}: {string.Join(", ", regRes.UpdatedParams)}."
                : regRes.Error ?? "Registration failed.";
        }
        ImGui.EndDisabled();

        if (ImGui.Button("Deploy ERMapMounter.dll to Project##erDeployMounterBtn", new Vector2(-1, 0)))
        {
            var deployRes = ERMapMounterDeployer.DeployToProject(Project, new[] { CustomMapId });
            LastDeployResult = deployRes;
            StatusIsError = !deployRes.Success;
            StatusMessage = deployRes.Success ? deployRes.Message : (deployRes.Error ?? "Deployment failed.");
        }
        GUI.Tooltip("Copies native ERMapMounter.dll + ERMapMounter.ini into <Project>/ERMapMounter/ so ModEngine2/3 mounts custom map IDs at runtime.");

        if (LastDeployResult is { Success: true })
        {
            GUI.WrappedTextColored(UI.Current.ImGui_AliasName_Text, $"DLL: {LastDeployResult.DllPath}");
            GUI.WrappedText($"Add to config_eldenring.toml: {LastDeployResult.ModEngine2Snippet}");
            if (ImGui.Button("Copy ModEngine2 Config Line##erCopyMe2Snippet", new Vector2(-1, 0)))
            {
                ImGui.SetClipboardText(LastDeployResult.ModEngine2Snippet);
                StatusIsError = false;
                StatusMessage = "Copied ModEngine2 external_dlls line to clipboard.";
            }
        }
    }

    private List<ERMapConflictEntry> EvaluateConflicts()
    {
        if (!ERWorldCreatorConstants.IsValidErMapId(CustomMapId))
            return [new ERMapConflictEntry(CustomMapId ?? "", ERMapConflictStatus.InvalidFormat, "Enter mAA_BB_CC_DD (e.g. m31_08_00_00).")];

        EnsureVanillaMapCache();
        var projectMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Project?.VFS?.ProjectFS != null)
        {
            foreach (var entry in Project.Locator.MapFiles.Entries)
            {
                if (Project.VFS.ProjectFS.FileExists(entry.Path))
                    projectMaps.Add(entry.Filename);
            }
        }

        var opts = new ERMapScaffoldOptions
        {
            Mode = WorldMode,
            MapId = CustomMapId,
            GridWidth = OverworldGridW,
            GridDepth = OverworldGridD
        };

        var expanded = ERMapScaffolder.ExpandTargetMapIds(opts);
        return ERMapScaffolder.CheckMapConflicts(expanded, CachedVanillaMapIds, projectMaps);
    }

    private void EnsureVanillaMapCache()
    {
        if (CachedVanillaMapIds != null)
            return;

        CachedVanillaMapIds = Project?.Locator?.MapFiles?.Entries
            .Where(e => !string.IsNullOrEmpty(e.Archive))
            .Select(e => e.Filename)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private void DrawShapeGeneratorSection()
    {
        if (!ImGui.CollapsingHeader("1B. Custom Shape & Terrain Generator##erCreatorShapes", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var activeMap = View.Selection.SelectedMapContainer;
        if (activeMap == null)
        {
            GUI.WrappedText("Load and select an Elden Ring map in the Map List to spawn shapes.");
            return;
        }

        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##erShapeType", ShapeType.ToString()))
        {
            foreach (var t in Enum.GetValues<ERShapeType>())
            {
                if (ImGui.Selectable($"{t}##erShapeOpt{t}", t == ShapeType))
                {
                    ShapeType = t;
                    ShapeSize = t switch
                    {
                        ERShapeType.BoxFloor => new(16f, 1f, 16f),
                        ERShapeType.Wall => new(12f, 5f, 1f),
                        ERShapeType.CylinderPillar => new(3f, 8f, 3f),
                        ERShapeType.Ramp => new(6f, 4f, 10f),
                        ERShapeType.Archway => new(10f, 8f, 2.5f),
                        ERShapeType.StairsStraight => new(6f, 4f, 10f),
                        ERShapeType.StairsSpiral => new(10f, 6f, 10f),
                        ERShapeType.TerrainPatch => new(48f, 4f, 48f),
                        _ => ShapeSize
                    };
                    ShapeAnchorTopAtOrigin = t is ERShapeType.BoxFloor or ERShapeType.TerrainPatch;
                }
            }
            ImGui.EndCombo();
        }

        ImGui.DragFloat3("Dimensions (W, H, D)##erShapeSize", ref ShapeSize, 0.25f, 0.2f, 256.0f);
        ImGui.SliderFloat("UV Scale (repeats/m)##erUvScale", ref ShapeUvScale, 0.05f, 4.0f, "%.2f");
        ImGui.Checkbox("Top Surface at Local Y=0##erShapeAnchorTop", ref ShapeAnchorTopAtOrigin);

        if (ShapeType is ERShapeType.BoxFloor or ERShapeType.Wall)
            ImGui.SliderFloat("Top Bevel##erBevel", ref ShapeBevelSize, 0.0f, 1.5f, "%.2f");

        if (ShapeType is ERShapeType.CylinderPillar or ERShapeType.Archway)
            ImGui.SliderInt("Radial Segments##erSegments", ref ShapeSegments, 6, 48);

        if (ShapeType == ERShapeType.Archway)
        {
            ImGui.SliderFloat("Opening Width Ratio##erArchW", ref ArchOpeningWidthRatio, 0.25f, 0.85f, "%.2f");
            ImGui.SliderFloat("Opening Height Ratio##erArchH", ref ArchOpeningHeightRatio, 0.25f, 0.85f, "%.2f");
        }

        if (ShapeType is ERShapeType.StairsStraight or ERShapeType.StairsSpiral)
            ImGui.SliderInt("Stair Steps##erSteps", ref StairSteps, 2, 64);

        if (ShapeType == ERShapeType.StairsSpiral)
        {
            ImGui.DragFloat("Inner Radius##erSpiralIn", ref SpiralInnerRadius, 0.1f, 0.25f, 20.0f);
            ImGui.DragFloat("Outer Radius##erSpiralOut", ref SpiralOuterRadius, 0.1f, 1.0f, 40.0f);
            ImGui.SliderFloat("Sweep Degrees##erSpiralSweep", ref SpiralSweepDegrees, 45.0f, 720.0f, "%.0f");
            ImGui.Checkbox("Include Center Pillar##erSpiralPillar", ref SpiralIncludePillar);
        }

        if (ShapeType == ERShapeType.TerrainPatch)
        {
            ImGui.SliderInt("Grid Subdivisions##erTerrainSeg", ref TerrainSegments, 8, 96);
            ImGui.SliderFloat("Noise Amplitude##erNoiseAmp", ref TerrainNoiseAmp, 0.0f, 20.0f, "%.2f");
            ImGui.SliderFloat("Noise Frequency##erNoiseFreq", ref TerrainNoiseFreq, 0.01f, 0.5f, "%.3f");
            ImGui.SliderInt("Noise Octaves##erNoiseOct", ref TerrainNoiseOctaves, 1, 6);
            ImGui.InputInt("Noise Seed##erNoiseSeed", ref TerrainNoiseSeed);
            ImGui.SliderFloat("Edge Falloff##erEdgeFalloff", ref TerrainEdgeFalloff, 0.0f, 0.9f, "%.2f");
            ImGui.SliderFloat("Skirt Thickness##erTerrainThick", ref TerrainThickness, 0.0f, 10.0f, "%.2f");

            if (ImGui.TreeNode("Brush Elevation Stamps##erTerrainBrush"))
            {
                if (ImGui.BeginCombo("Brush Mode##erBrushMode", BrushMode.ToString()))
                {
                    foreach (var m in Enum.GetValues<ERTerrainBrushMode>())
                    {
                        if (ImGui.Selectable($"{m}##erBrushOpt{m}", m == BrushMode))
                            BrushMode = m;
                    }
                    ImGui.EndCombo();
                }

                ImGui.DragFloat2("Stamp Local XZ##erBrushXZ", ref BrushCenterXZ, 0.5f);
                ImGui.SliderFloat("Brush Radius##erBrushRad", ref BrushRadius, 1.0f, 64.0f);
                ImGui.SliderFloat("Brush Strength##erBrushStr", ref BrushStrength, 0.1f, 15.0f);
                if (BrushMode == ERTerrainBrushMode.Flatten)
                    ImGui.DragFloat("Target Height##erBrushTargetH", ref BrushTargetHeight, 0.25f);

                if (ImGui.Button("Add Brush Stamp##erAddStamp"))
                {
                    PendingBrushStrokes.Add(new ERTerrainBrushStroke
                    {
                        CenterXZ = BrushCenterXZ,
                        Radius = BrushRadius,
                        Strength = BrushStrength,
                        Mode = BrushMode,
                        TargetHeight = BrushTargetHeight
                    });
                }
                ImGui.SameLine();
                if (ImGui.Button($"Clear Stamps ({PendingBrushStrokes.Count})##erClearStamps"))
                    PendingBrushStrokes.Clear();

                ImGui.TreePop();
            }
        }

        ImGui.TextUnformatted("ER MATBIN Preset:");
        ImGui.SetNextItemWidth(-1);
        var currentMat = ERWorldCreatorConstants.MaterialPresets[MaterialPresetIndex];
        if (ImGui.BeginCombo("##erMatPreset", currentMat.Name))
        {
            for (int i = 0; i < ERWorldCreatorConstants.MaterialPresets.Length; i++)
            {
                var mp = ERWorldCreatorConstants.MaterialPresets[i];
                if (ImGui.Selectable($"{mp.Name}##erMatOpt{i}", i == MaterialPresetIndex))
                {
                    MaterialPresetIndex = i;
                    CustomMatbinPath = mp.MatbinPath;
                    ShapeUvScale = mp.DefaultUvScale;
                }
            }
            ImGui.EndCombo();
        }
        ImGui.InputText("MATBIN Path##erMatbinPath", ref CustomMatbinPath, 128);

        ImGui.Checkbox("Spawn at Viewport Placement Orb##erUseOrb", ref SpawnAtPlacementOrb);
        if (!SpawnAtPlacementOrb)
            ImGui.DragFloat3("Spawn Position##erManualPos", ref ManualSpawnPosition, 0.25f);

        ImGui.Checkbox("Auto-Bake Havok 2018 Collision + Register MSBE##erAutoBake", ref AutoBakeShapeCollision);

        if (ImGui.Button("Spawn Custom Shape in Map##erSpawnShapeBtn", new Vector2(-1, 0)))
        {
            var pos = SpawnAtPlacementOrb && View.ViewportWindow != null
                ? View.ViewportWindow.GetPlacementPosition()
                : ManualSpawnPosition;

            var spec = BuildCurrentShapeSpec();
            var surface = ERWorldCreatorConstants.CollisionSurfacePresets[SurfacePresetIndex];
            var res = ERCustomShapeBuilder.SpawnShapeInMap(View, activeMap, spec, pos, AutoBakeShapeCollision, surface);

            if (res.Success)
            {
                StatusIsError = false;
                StatusMessage = AutoBakeShapeCollision
                    ? $"Spawned {res.MapPiecePartName} + Havok 2018 collision {res.CollisionModelName}."
                    : $"Spawned {res.MapPiecePartName} ({res.MapBndVfsPath}).";
                LastValidationReports = new List<ERCollisionValidationReport>();
                if (res.HiValidation != null) LastValidationReports.Add(res.HiValidation);
                if (res.LoValidation != null) LastValidationReports.Add(res.LoValidation);
                CollisionOverlay.Invalidate();
            }
            else
            {
                StatusIsError = true;
                StatusMessage = res.Error ?? "Shape spawn failed.";
            }
        }

        var selectedMapPiecesForRetile = View.ViewportSelection
            .GetFilteredSelection<MsbEntity>(e => EntityHelper.IsPartMapPiece(e) && e.MapID == activeMap.Name)
            .ToList();
        ImGui.BeginDisabled(selectedMapPiecesForRetile.Count == 0);
        if (ImGui.Button($"Retile UVs on Selected MapPiece(s) (Match Part Scale) ({selectedMapPiecesForRetile.Count})##erRetileBtn", new Vector2(-1, 0)))
        {
            var retileRes = ERCustomShapeBuilder.RetileSelectedMapPieces(View, activeMap, selectedMapPiecesForRetile, ShapeUvScale);
            StatusIsError = !retileRes.Success;
            StatusMessage = retileRes.Success ? retileRes.Message : (retileRes.Error ?? "Failed retiling MapPiece UVs.");
        }
        ImGui.EndDisabled();
        GUI.Tooltip("Fixes stretched textures after scaling a MapPiece in the viewport by subdividing and re-projecting repeating UVs at UV Scale.");

        ImGui.InputText("AEG Export ID##erAegId", ref ExportAegId, 24);
        if (ImGui.Button("Export Shape as Reusable AEG Asset (.geombnd + .geomhkxbnd)##erExportAegBtn", new Vector2(-1, 0)))
        {
            var spec = BuildCurrentShapeSpec();
            var surface = ERWorldCreatorConstants.CollisionSurfacePresets[SurfacePresetIndex];
            var aegRes = ERCustomShapeBuilder.ExportAsCustomAegAsset(Project, ExportAegId, spec, surface);

            StatusIsError = !aegRes.Success;
            StatusMessage = aegRes.Success
                ? $"Exported AEG {aegRes.AegId}: {aegRes.GeomBndVfsPath} + _h/_l.geomhkxbnd.dcx."
                : aegRes.Error ?? "AEG export failed.";

            if (aegRes.HiValidation != null || aegRes.LoValidation != null)
            {
                LastValidationReports = new List<ERCollisionValidationReport>();
                if (aegRes.HiValidation != null) LastValidationReports.Add(aegRes.HiValidation);
                if (aegRes.LoValidation != null) LastValidationReports.Add(aegRes.LoValidation);
            }
        }
    }

    private ERCustomShapeSpec BuildCurrentShapeSpec()
    {
        var mat = ERWorldCreatorConstants.MaterialPresets[MaterialPresetIndex];
        var spec = new ERCustomShapeSpec
        {
            Type = ShapeType,
            Width = MathF.Max(ShapeSize.X, 0.2f),
            Height = MathF.Max(ShapeSize.Y, 0.2f),
            Depth = MathF.Max(ShapeSize.Z, 0.2f),
            UvScale = ShapeUvScale,
            AnchorTopAtOrigin = ShapeAnchorTopAtOrigin,
            Segments = ShapeSegments,
            BevelSize = ShapeBevelSize,
            ArchOpeningWidthRatio = ArchOpeningWidthRatio,
            ArchOpeningHeightRatio = ArchOpeningHeightRatio,
            StairSteps = StairSteps,
            SpiralInnerRadius = SpiralInnerRadius,
            SpiralOuterRadius = SpiralOuterRadius,
            SpiralSweepDegrees = SpiralSweepDegrees,
            SpiralIncludeCenterPillar = SpiralIncludePillar,
            TerrainSegmentsX = TerrainSegments,
            TerrainSegmentsZ = TerrainSegments,
            NoiseAmplitude = TerrainNoiseAmp,
            NoiseFrequency = TerrainNoiseFreq,
            NoiseOctaves = TerrainNoiseOctaves,
            NoiseSeed = TerrainNoiseSeed,
            EdgeFalloff = TerrainEdgeFalloff,
            TerrainThickness = TerrainThickness,
            MatbinPath = CustomMatbinPath,
            AlbedoTexture = mat.AlbedoTexture,
            NormalTexture = mat.NormalTexture,
            MetallicTexture = mat.MetallicTexture
        };
        spec.BrushStrokes.AddRange(PendingBrushStrokes);
        return spec;
    }

    private void DrawCollisionBuilderSection()
    {
        if (!ImGui.CollapsingHeader("1C. Havok 2018 (hknp) Collision Builder##erCreatorCol", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var activeMap = View.Selection.SelectedMapContainer;
        if (activeMap == null)
        {
            GUI.WrappedText("Load an ER map and select MapPiece or Asset entities in the viewport.");
            return;
        }

        var selectedSources = View.ViewportSelection
            .GetFilteredSelection<MsbEntity>(e =>
                (EntityHelper.IsPartMapPiece(e) || EntityHelper.IsPartAsset(e)) && e.MapID == activeMap.Name)
            .ToList();

        GUI.WrappedText($"Selected MapPieces / Assets ({activeMap.Name}): {selectedSources.Count}");

        ImGui.TextUnformatted("Surface & Hit-Material Preset:");
        ImGui.SetNextItemWidth(-1);
        var preset = ERWorldCreatorConstants.CollisionSurfacePresets[SurfacePresetIndex];
        if (ImGui.BeginCombo("##erSurfacePreset", preset.Name))
        {
            for (int i = 0; i < ERWorldCreatorConstants.CollisionSurfacePresets.Length; i++)
            {
                var p = ERWorldCreatorConstants.CollisionSurfacePresets[i];
                if (ImGui.Selectable($"{p.Name}##erSurfOpt{i}", i == SurfacePresetIndex))
                {
                    SurfacePresetIndex = i;
                    CustomHitMaterialId = p.HitMaterialId;
                    CustomHitFilterId = p.HitFilterId;
                }
            }
            ImGui.EndCombo();
        }
        GUI.Tooltip(preset.Description);

        int matIdInt = (int)CustomHitMaterialId;
        if (ImGui.InputInt("HitMtrlParam ID##erHitMat", ref matIdInt))
            CustomHitMaterialId = (uint)Math.Max(0, matIdInt);

        int filterIdInt = CustomHitFilterId;
        if (ImGui.InputInt("MSBE HitFilterID##erHitFilter", ref filterIdInt))
            CustomHitFilterId = (byte)Math.Clamp(filterIdInt, 0, 255);

        ImGui.TextUnformatted("Collision ID (6 digits, blank = auto):");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##erColId6", ref RequestedCollisionId6, 6);

        ImGui.Checkbox("Build Hi-Res (h*)##erBuildHi", ref BuildHiRes);
        ImGui.SameLine();
        ImGui.Checkbox("Build Lo-Res (l*)##erBuildLo", ref BuildLoRes);
        ImGui.Checkbox("Auto-Register MSBE Collision + DrawGroups##erRegMsb", ref RegisterCollisionInMsb);
        ImGui.Checkbox("Flip FLVER Winding for ER hknp##erFlipWind", ref FlipExtractedFlverWinding);

        ImGui.BeginDisabled(selectedSources.Count == 0 || (!BuildHiRes && !BuildLoRes));
        if (ImGui.Button("Bake & Register Havok 2018 Collision##erBuildColBtn", new Vector2(-1, 0)))
        {
            var res = ERHavokCollisionBuilder.BuildAndRegisterForParts(
                View,
                activeMap,
                selectedSources,
                RequestedCollisionId6,
                CustomHitMaterialId,
                CustomHitFilterId,
                BuildHiRes,
                BuildLoRes,
                RegisterCollisionInMsb,
                FlipExtractedFlverWinding);

            if (res.Success)
            {
                StatusIsError = false;
                StatusMessage = $"Built ER Havok 2018 collision {res.CollisionModelName} ({res.ExtractedTriangles} tris, stripped {res.StrippedDegenerates} degens).";
                LastValidationReports = new List<ERCollisionValidationReport>();
                if (res.HiValidation != null) LastValidationReports.Add(res.HiValidation);
                if (res.LoValidation != null) LastValidationReports.Add(res.LoValidation);
                CollisionOverlay.Invalidate();
            }
            else
            {
                StatusIsError = true;
                StatusMessage = res.Error ?? "ER collision build failed.";
            }
        }
        ImGui.EndDisabled();

        int scaledColCount = ERHavokCollisionBuilder.CountScaledCollisionsForMap(activeMap);
        ImGui.BeginDisabled(scaledColCount == 0);
        if (ImGui.Button($"Bake Scaled Collisions to HKX ({scaledColCount})##erBakeScaledColBtn", new Vector2(-1, 0)))
        {
            var bakeRes = ERHavokCollisionBuilder.BakeScaledCollisionsForMap(View, activeMap);
            if (bakeRes.Success)
            {
                StatusIsError = false;
                var clonedNote = bakeRes.ClonedSharedModels > 0 ? $" (cloned {bakeRes.ClonedSharedModels} shared model(s))" : "";
                StatusMessage = $"Baked {bakeRes.BakedParts} scaled collision part(s) into Havok HKX{clonedNote}.";
                if (bakeRes.ValidationReports.Count > 0)
                    LastValidationReports = bakeRes.ValidationReports;
                CollisionOverlay.Invalidate();
            }
            else
            {
                StatusIsError = true;
                StatusMessage = bakeRes.Error ?? "Failed baking scaled collisions.";
            }
        }
        ImGui.EndDisabled();
        GUI.Tooltip("Elden Ring physics ignores MSBE Collision Scale on Havok meshes. This bakes non-unit Scale directly into h*/l* .hkx.dcx and resets Scale to (1, 1, 1).");
    }

    private void DrawVisualizationSection()
    {
        if (!ImGui.CollapsingHeader("Collision Viewport Visualization (M1.8)##erCreatorVis", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        if (ImGui.Button("Solid##erVisSolid"))
        {
            SetBasicRenderFilter(RenderFilter.Collision, true);
            CFG.Current.Viewport_Collision_Wireframe = false;
            CFG.Current.Viewport_Collision_Opacity = 1.0f;
            CollisionOverlay.ShowEdgeWireframeOverlay = false;
            CollisionTransparency.Refresh();
        }
        ImGui.SameLine();
        if (ImGui.Button("Wireframe##erVisWire"))
        {
            SetBasicRenderFilter(RenderFilter.Collision, true);
            if (SceneRenderer.Device?.Features.FillModeWireframe == true)
            {
                CFG.Current.Viewport_Collision_Wireframe = true;
                CollisionOverlay.ShowEdgeWireframeOverlay = false;
            }
            else
            {
                CFG.Current.Viewport_Collision_Wireframe = false;
                CollisionOverlay.ShowEdgeWireframeOverlay = true;
            }
            CollisionTransparency.Refresh();
        }
        ImGui.SameLine();
        if (ImGui.Button("Combined (50%)##erVisCombined"))
        {
            SetBasicRenderFilter(RenderFilter.MapPiece, true);
            SetBasicRenderFilter(RenderFilter.Collision, true);
            CFG.Current.Viewport_Collision_Wireframe = false;
            CFG.Current.Viewport_Collision_Opacity = 0.5f;
            CollisionOverlay.ShowEdgeWireframeOverlay = false;
            CollisionTransparency.Refresh();
        }
        ImGui.SameLine();
        if (ImGui.Button("Bounding Volumes##erVisBounds"))
        {
            CollisionOverlay.ShowBoundingVolumes = !CollisionOverlay.ShowBoundingVolumes;
        }

        var boundsOverlay = CollisionOverlay.ShowBoundingVolumes;
        if (ImGui.Checkbox("Show Mesh & Section AABBs##erBoundsChk", ref boundsOverlay))
            CollisionOverlay.ShowBoundingVolumes = boundsOverlay;

        var simdOverlay = CollisionOverlay.ShowSimdTreeBounds;
        if (ImGui.Checkbox("Show hkcdSimdTree BVH AABBs##erSimdChk", ref simdOverlay))
            CollisionOverlay.ShowSimdTreeBounds = simdOverlay;

        var edgeOverlay = CollisionOverlay.ShowEdgeWireframeOverlay;
        if (ImGui.Checkbox("Edge Wireframe Overlay##erEdgeWireChk", ref edgeOverlay))
            CollisionOverlay.ShowEdgeWireframeOverlay = edgeOverlay;

        var selectedOnly = CollisionOverlay.SelectedCollisionOnly;
        if (ImGui.Checkbox("Selected Collision Only##erSelOnlyChk", ref selectedOnly))
            CollisionOverlay.SelectedCollisionOnly = selectedOnly;

        var showLo = CFG.Current.MapEditor_Display_Low_Collision;
        if (ImGui.Checkbox("Low Layer (l*)##erShowLo", ref showLo))
            View.HavokCollisionBank.ToggleCollisionType(HavokCollisionType.Low);
        ImGui.SameLine();
        var showHi = CFG.Current.MapEditor_Display_High_Collision;
        if (ImGui.Checkbox("High Layer (h*)##erShowHi", ref showHi))
            View.HavokCollisionBank.ToggleCollisionType(HavokCollisionType.High);
    }

    private void SetBasicRenderFilter(RenderFilter filter, bool enabled)
    {
        var scene = View.ViewportHandler?.ActiveViewport?.RenderScene ?? View.Universe?.GetCurrentScene();
        if (scene != null)
        {
            scene.SetDrawFilter(filter, enabled);
            View.BasicFilters?.StoreFilterState();
            View.DelayPicking();
            return;
        }

        if (filter == RenderFilter.Collision)
            CFG.Current.MapEditor_BasicFilter_Collision = enabled;
        else if (filter == RenderFilter.MapPiece)
            CFG.Current.MapEditor_BasicFilter_MapPiece = enabled;
    }

    private void DrawValidatorSection()
    {
        if (!ImGui.CollapsingHeader("Havok 2018 Round-Trip Validator##erCreatorVal"))
            return;

        var activeMap = View.Selection.SelectedMapContainer;
        ImGui.BeginDisabled(activeMap == null);
        if (ImGui.Button("Validate Active ER Map Collisions##erValidateBtn", new Vector2(-1, 0)) && activeMap != null)
        {
            LastValidationReports = ERHavokCollisionValidator.ValidateActiveMap(View, activeMap);
            int passed = LastValidationReports.Count(r => r.IsValid);
            int total = LastValidationReports.Count;
            StatusIsError = passed < total;
            StatusMessage = $"ER validation completed: {passed}/{total} checks passed.";
        }
        ImGui.EndDisabled();

        foreach (var report in LastValidationReports)
        {
            var col = report.IsValid ? UI.Current.ImGui_AliasName_Text : UI.Current.ImGui_Invalid_Text_Color;
            GUI.WrappedTextColored(col, report.FormatSummary());

            foreach (var err in report.Errors)
                GUI.WrappedTextColored(UI.Current.ImGui_Invalid_Text_Color, $"  ERROR: {err}");

            foreach (var warn in report.Warnings)
                GUI.WrappedTextColored(UI.Current.ImGui_Warning_Text_Color, $"  WARN: {warn}");
        }
    }

    private void DrawAssetCatalogTab()
    {
        if (!AssetCatalog.IsIndexed && !AssetCatalog.IsIndexing)
            AssetCatalog.StartBackgroundIndex(Project);

        if (AssetCatalog.IsIndexing)
        {
            GUI.WrappedTextColored(UI.Current.ImGui_Warning_Text_Color, "Indexing Elden Ring + DLC assets in background...");
        }
        else
        {
            GUI.WrappedText(
                $"Indexed: {AssetCatalog.AegCount} AEG ({AssetCatalog.CollisionReadyAegCount} [HKX]) | " +
                $"{AssetCatalog.DlcTotalCount} DLC (SOTE) | {AssetCatalog.WallCount} Walls | {AssetCatalog.CastleCount} Castles | " +
                $"{AssetCatalog.RockAndCliffCount} Rocks/Cliffs | {AssetCatalog.TreeAndFoliageCount} Trees/Foliage | " +
                $"{AssetCatalog.MapPieceCount} MapPieces | {AssetCatalog.EnemyChrCount} Chrs | {AssetCatalog.Prefabs.Count} Prefabs");
        }

        if (ImGui.Button("Re-index Assets##erReindexBtn"))
            AssetCatalog.StartBackgroundIndex(Project);

        ImGui.SameLine();
        ImGui.Checkbox("Collision-Ready [HKX]##erColOnly", ref AssetCollisionReadyOnly);
        ImGui.SameLine();
        ImGui.Checkbox("Featured Highlights##erFeatOnly", ref AssetFeaturedOnly);
        ImGui.SameLine();
        ImGui.Checkbox("Favorites##erFavOnly", ref AssetFavoritesOnly);
        ImGui.SameLine();
        ImGui.Checkbox("3D Thumbnails##erUseThumbs", ref AssetUseThumbnails);

        DrawSourceFilterRow();
        DrawCategoryFilterRow();
        DrawThemeFilterRow();
        DrawZoneFilterRow();

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##erAssetSearch", "Search ID, wall, castle, dlc, zone, or tag...", ref AssetSearchQuery, 128);

        var zoneChoices = ERAssetMetadataCatalog.ZoneFilterChoices;
        var zoneFilter = AssetZoneFilterIndex > 0 && AssetZoneFilterIndex < zoneChoices.Count
            ? zoneChoices[AssetZoneFilterIndex]
            : "";

        var queryKey = $"{AssetCategoryFilter}|{(int)AssetSourceFilter}|{(int)AssetThemeFilter}|{zoneFilter}|{AssetSearchQuery}|{AssetCollisionReadyOnly}|{AssetFavoritesOnly}|{AssetFeaturedOnly}";
        if (CachedAssetQueryKey != queryKey || CachedAssetCatalogVersion != AssetCatalog.CatalogVersion)
        {
            CachedAssetMatches = AssetCatalog.Query(
                AssetCategoryFilter,
                AssetSearchQuery,
                AssetCollisionReadyOnly,
                AssetFavoritesOnly,
                AssetSourceFilter,
                AssetThemeFilter,
                zoneFilter,
                AssetFeaturedOnly,
                maxResults: 0);
            CachedAssetQueryKey = queryKey;
            CachedAssetCatalogVersion = AssetCatalog.CatalogVersion;
        }

        var matches = CachedAssetMatches;
        GUI.WrappedText($"Matches: {matches.Count} (Curated Wall / Castle / DLC highlights shown first: {AssetCatalog.CuratedHighlightCount})");

        var activeMap = View.Selection.SelectedMapContainer;

        if (AssetUseThumbnails && Project != null && ModelPreviewCache.IsSupported)
        {
            AssetPreviewBrowser ??= new ModelPreviewBrowser(Project);
            AssetPreviewBrowser.DisplayOptions();
            DrawAssetThumbnailGrid(matches, activeMap);
        }
        else if (ImGui.BeginChild("##erAssetCatalogList", new Vector2(-1, 280), ImGuiChildFlags.Borders))
        {
            var clipper = new ImGuiListClipper();
            clipper.Begin(matches.Count);

            while (clipper.Step())
            {
                for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var entry = matches[i];
                    bool isSelected = SelectedAssetEntry != null
                        && SelectedAssetEntry.Category == entry.Category
                        && string.Equals(SelectedAssetEntry.Id, entry.Id, StringComparison.OrdinalIgnoreCase);

                    var favLabel = entry.IsFavorite ? "*" : " ";
                    if (ImGui.SmallButton($"{favLabel}##erFav_{entry.Category}_{entry.Id}"))
                        AssetCatalog.ToggleFavorite(entry, Project?.Descriptor?.ProjectPath);

                    ImGui.SameLine();
                    var colBadge = entry.HasBuiltInCollision ? "[HKX] " : "";
                    var dlcBadge = entry.IsDlc ? "[DLC] " : "";
                    var label = string.Equals(entry.DisplayName, entry.Id, StringComparison.OrdinalIgnoreCase)
                        ? $"{colBadge}{dlcBadge}{entry.Id}"
                        : $"{colBadge}{dlcBadge}{entry.DisplayName} ({entry.Id})";

                    if (ImGui.Selectable($"{label}##erItem_{entry.Category}_{entry.Id}", isSelected, ImGuiSelectableFlags.AllowDoubleClick))
                    {
                        SelectedAssetEntry = entry;
                        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && activeMap != null)
                            PlaceAssetEntryInActiveMap(activeMap, entry);
                    }

                    if (ImGui.BeginItemTooltip())
                    {
                        ImGui.TextUnformatted($"{entry.DisplayName} ({entry.Id})");
                        if (!string.IsNullOrWhiteSpace(entry.ZoneLabel))
                            ImGui.TextUnformatted($"Zone: {entry.ZoneLabel}");
                        ImGui.TextUnformatted($"Category: {entry.Category} | Source: {(entry.IsDlc ? "DLC (Shadow of the Erdtree)" : "Base Game")} | Collision: {(entry.HasBuiltInCollision ? "Yes (HKX)" : "No")}");
                        if (entry.Tags.Count > 0)
                            ImGui.TextUnformatted($"Tags: {string.Join(", ", entry.Tags)}");
                        ImGui.EndTooltip();
                    }

                    unsafe
                    {
                        if (ImGui.BeginDragDropSource())
                        {
                            DraggingAssetEntry = entry;
                            byte dummy = 0;
                            ImGui.SetDragDropPayload(AssetDragDropPayloadType, &dummy, 1);
                            ImGui.TextUnformatted($"Place {label}");
                            ImGui.EndDragDropSource();
                        }
                    }
                }
            }

            clipper.End();
            ImGui.EndChild();
        }

        GUI.Spacer();
        GUI.SimpleHeader("Placement & Snapping Options##erPlaceOpts", "");
        ImGui.Checkbox("Spawn at Viewport Placement Orb##erM2UseOrb", ref AssetUsePlacementOrb);
        if (!AssetUsePlacementOrb)
            ImGui.DragFloat3("Manual Position##erM2ManualPos", ref AssetManualPosition, 0.25f);

        ImGui.Checkbox("Grid Snap##erM2GridSnap", ref AssetUseGridSnap);
        if (AssetUseGridSnap)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            ImGui.DragFloat("Step##erM2GridStep", ref AssetGridSnapSize, 0.25f, 0.25f, 64.0f);
        }

        ImGui.Checkbox("Align to Surface Normal##erM2AlignNorm", ref AssetAlignToSurfaceNormal);
        ImGui.Checkbox("Random Yaw##erM2RandYaw", ref AssetRandomYaw);
        ImGui.DragFloatRange2("Scale Range##erM2ScaleRng", ref AssetRandomScaleMin, ref AssetRandomScaleMax, 0.05f, 0.1f, 10.0f);
        ImGui.Checkbox("Auto-Bake MapPiece Collision##erM2AutoBake", ref AssetAutoBakeMapPieceCollision);

        ImGui.BeginDisabled(activeMap == null || SelectedAssetEntry == null);
        if (ImGui.Button("Place Selected in Active Map##erPlaceSelectedBtn", new Vector2(-1, 0))
            && activeMap != null && SelectedAssetEntry != null)
        {
            PlaceAssetEntryInActiveMap(activeMap, SelectedAssetEntry);
        }
        ImGui.EndDisabled();

        GUI.Spacer();
        if (ImGui.CollapsingHeader("Custom Prefabs (Multi-Asset Grouping)##erPrefabHeader"))
        {
            var selectedParts = View.ViewportSelection.GetFilteredSelection<MsbEntity>().ToList();
            GUI.WrappedText($"Selected map entities for prefab: {selectedParts.Count}");
            ImGui.InputText("Prefab Name##erPrefabName", ref NewPrefabName, 64);
            ImGui.BeginDisabled(selectedParts.Count == 0 || string.IsNullOrWhiteSpace(NewPrefabName));
            if (ImGui.Button("Save Selection as Prefab##erSavePrefabBtn", new Vector2(-1, 0)))
            {
                var prefab = ERAssetPlacementService.CreatePrefabFromSelection(NewPrefabName, selectedParts);
                if (prefab != null)
                {
                    AssetCatalog.AddPrefab(prefab, Project?.Descriptor?.ProjectPath);
                    StatusIsError = false;
                    StatusMessage = $"Saved prefab '{prefab.Name}' ({prefab.Items.Count} parts).";
                }
                else
                {
                    StatusIsError = true;
                    StatusMessage = "Select one or more AEG Asset, MapPiece, or Enemy parts first.";
                }
            }
            ImGui.EndDisabled();
        }
    }

    private void DrawSourceFilterRow()
    {
        ImGui.TextUnformatted("Source:");
        var sources = new (ERAssetSourceFilter Source, string Label)[]
        {
            (ERAssetSourceFilter.All, "All"),
            (ERAssetSourceFilter.BaseGame, "Base Game"),
            (ERAssetSourceFilter.DlcShadowOfErdtree, "DLC (Shadow of the Erdtree)")
        };

        for (int i = 0; i < sources.Length; i++)
        {
            ImGui.SameLine();
            var (src, lbl) = sources[i];
            if (ImGui.RadioButton($"{lbl}##erSrc_{src}", AssetSourceFilter == src))
                AssetSourceFilter = src;
        }
    }

    private void DrawCategoryFilterRow()
    {
        ImGui.TextUnformatted("Type:");
        var filters = new (ERAssetCategory Cat, string Label)[]
        {
            (ERAssetCategory.All, "All"),
            (ERAssetCategory.AegAsset, "AEG"),
            (ERAssetCategory.MapPiece, "MapPieces"),
            (ERAssetCategory.EnemyChr, "Enemies"),
            (ERAssetCategory.CustomPrefab, "Prefabs")
        };

        for (int i = 0; i < filters.Length; i++)
        {
            ImGui.SameLine();
            var (cat, lbl) = filters[i];
            if (ImGui.RadioButton($"{lbl}##erCat_{cat}", AssetCategoryFilter == cat))
                AssetCategoryFilter = cat;
        }
    }

    private void DrawThemeFilterRow()
    {
        var row1 = new (ERAssetThemeFilter Theme, string Label)[]
        {
            (ERAssetThemeFilter.All, "All Themes"),
            (ERAssetThemeFilter.Walls, "Walls"),
            (ERAssetThemeFilter.CastlesAndForts, "Castles & Forts"),
            (ERAssetThemeFilter.TowersAndKeeps, "Towers & Keeps"),
            (ERAssetThemeFilter.GatesAndArches, "Gates & Arches"),
            (ERAssetThemeFilter.BridgesAndStairs, "Bridges & Stairs")
        };
        var row2 = new (ERAssetThemeFilter Theme, string Label)[]
        {
            (ERAssetThemeFilter.RuinsAndPillars, "Ruins & Pillars"),
            (ERAssetThemeFilter.CatacombsAndDungeons, "Catacombs & Forges"),
            (ERAssetThemeFilter.RocksAndCliffs, "Rocks & Cliffs"),
            (ERAssetThemeFilter.TreesAndFoliage, "Trees & Foliage"),
            (ERAssetThemeFilter.PropsAndStatues, "Props & Statues")
        };

        void DrawRow((ERAssetThemeFilter Theme, string Label)[] items, string prefix)
        {
            for (int i = 0; i < items.Length; i++)
            {
                if (i > 0) ImGui.SameLine();
                var (theme, lbl) = items[i];
                bool active = AssetThemeFilter == theme;
                if (active)
                    ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive));

                if (ImGui.SmallButton($"{lbl}##{prefix}_{theme}"))
                    AssetThemeFilter = active && theme != ERAssetThemeFilter.All ? ERAssetThemeFilter.All : theme;

                if (active)
                    ImGui.PopStyleColor();
            }
        }

        DrawRow(row1, "erTheme1");
        DrawRow(row2, "erTheme2");
    }

    private void DrawZoneFilterRow()
    {
        var choices = ERAssetMetadataCatalog.ZoneFilterChoices;
        if (AssetZoneFilterIndex < 0 || AssetZoneFilterIndex >= choices.Count)
            AssetZoneFilterIndex = 0;

        ImGui.SetNextItemWidth(240);
        if (ImGui.BeginCombo("Zone / Pack##erAssetZone", choices[AssetZoneFilterIndex]))
        {
            for (int i = 0; i < choices.Count; i++)
            {
                bool selected = i == AssetZoneFilterIndex;
                if (ImGui.Selectable($"{choices[i]}##erZone_{i}", selected))
                    AssetZoneFilterIndex = i;
                if (selected)
                    ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }

        bool hasAnyFilter = AssetSourceFilter != ERAssetSourceFilter.All
            || AssetThemeFilter != ERAssetThemeFilter.All
            || AssetZoneFilterIndex != 0
            || AssetFeaturedOnly
            || AssetCollisionReadyOnly
            || AssetFavoritesOnly
            || !string.IsNullOrWhiteSpace(AssetSearchQuery);

        if (hasAnyFilter)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear Filters##erClearAssetFilters"))
            {
                AssetSourceFilter = ERAssetSourceFilter.All;
                AssetThemeFilter = ERAssetThemeFilter.All;
                AssetZoneFilterIndex = 0;
                AssetFeaturedOnly = false;
                AssetCollisionReadyOnly = false;
                AssetFavoritesOnly = false;
                AssetSearchQuery = "";
            }
        }
    }

    private void PlaceAssetEntryInActiveMap(MapContainer activeMap, ERAssetCatalogEntry entry)
    {
        var pos = AssetUsePlacementOrb && View.ViewportWindow != null
            ? View.ViewportWindow.GetPlacementPosition()
            : AssetManualPosition;

        var opts = new ERAssetPlacementOptions
        {
            Position = pos,
            WorldSpace = AssetUsePlacementOrb && View.ViewportWindow != null,
            Rotation = Vector3.Zero,
            Scale = Vector3.One,
            UseGridSnap = AssetUseGridSnap,
            GridSnapSize = AssetGridSnapSize,
            RandomYaw = AssetRandomYaw,
            RandomScaleMin = AssetRandomScaleMin,
            RandomScaleMax = AssetRandomScaleMax,
            AutoBakeMapPieceCollision = AssetAutoBakeMapPieceCollision
        };

        var res = ERAssetPlacementService.PlaceCatalogEntryInLoadedMap(View, activeMap, entry, opts);
        StatusIsError = !res.Success;
        StatusMessage = res.Success ? res.Message : (res.Error ?? "Asset placement failed.");
        if (res.Success)
            CollisionOverlay.Invalidate();
    }

    public void HandleViewportAssetDrop(VulkanViewport viewport, Vector2 mousePosInViewport)
    {
        var entry = DraggingAssetEntry;
        DraggingAssetEntry = null;

        if (!CanUse() || viewport == null || entry == null)
            return;

        var activeMap = View.Selection.SelectedMapContainer;
        if (activeMap == null)
        {
            StatusIsError = true;
            StatusMessage = "Select and load a map before dropping assets into the viewport.";
            return;
        }

        var ray = viewport.GetRay(mousePosInViewport.X, mousePosInViewport.Y);
        var sceneBounds = activeMap.Objects
            .OfType<MsbEntity>()
            .Where(e => EntityHelper.IsPartMapPiece(e) || EntityHelper.IsPartCollision(e) || EntityHelper.IsPartAsset(e))
            .Select(e => e.RenderSceneMesh != null ? e.RenderSceneMesh.GetBounds() : default)
            .Where(b => b.Max != b.Min);

        var baseOpts = new ERAssetPlacementOptions
        {
            Rotation = Vector3.Zero,
            Scale = Vector3.One,
            UseGridSnap = AssetUseGridSnap,
            GridSnapSize = AssetGridSnapSize,
            AlignToSurfaceNormal = AssetAlignToSurfaceNormal,
            RandomYaw = AssetRandomYaw,
            RandomScaleMin = AssetRandomScaleMin,
            RandomScaleMax = AssetRandomScaleMax,
            AutoBakeMapPieceCollision = AssetAutoBakeMapPieceCollision
        };

        var (dropPos, dropRot, dropScale) = ERAssetPlacementService.ResolveDropTransform(ray, sceneBounds, baseOpts);
        var finalOpts = new ERAssetPlacementOptions
        {
            Position = dropPos,
            WorldSpace = true,
            EnemyDropRay = ray,
            Rotation = dropRot,
            Scale = dropScale,
            UseGridSnap = false,
            RandomYaw = false,
            RandomScaleMin = 1.0f,
            RandomScaleMax = 1.0f,
            AutoBakeMapPieceCollision = AssetAutoBakeMapPieceCollision
        };

        var res = ERAssetPlacementService.PlaceCatalogEntryInLoadedMap(View, activeMap, entry, finalOpts);
        StatusIsError = !res.Success;
        StatusMessage = res.Success ? res.Message : (res.Error ?? "Viewport drop placement failed.");
        if (res.Success)
            CollisionOverlay.Invalidate();
    }

    private void DrawAssetThumbnailGrid(IReadOnlyList<ERAssetCatalogEntry> matches, MapContainer activeMap)
    {
        var cache = ModelPreviewCache.Get(Project);
        float size = Math.Clamp(CFG.Current.Interface_Model_Preview_Size, ModelPreviewBrowser.MinPreviewSize, ModelPreviewBrowser.MaxPreviewSize);
        var spacing = ImGui.GetStyle().ItemSpacing;
        var cellSize = new Vector2(size, size + ImGui.GetTextLineHeightWithSpacing());
        int columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing.X) / (size + spacing.X)));

        if (ImGui.BeginChild("##erAssetThumbGrid", new Vector2(-1, 280), ImGuiChildFlags.Borders))
        {
            int col = 0;
            foreach (var entry in matches.Take(240))
            {
                if (col > 0 && col < columns)
                    ImGui.SameLine();
                else if (col >= columns)
                    col = 0;

                var start = ImGui.GetCursorScreenPos();
                bool isSelected = SelectedAssetEntry != null
                    && SelectedAssetEntry.Category == entry.Category
                    && string.Equals(SelectedAssetEntry.Id, entry.Id, StringComparison.OrdinalIgnoreCase);

                if (ImGui.Selectable($"##erThumb_{entry.Category}_{entry.Id}", isSelected, ImGuiSelectableFlags.AllowDoubleClick, cellSize))
                {
                    SelectedAssetEntry = entry;
                    if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && activeMap != null)
                        PlaceAssetEntryInActiveMap(activeMap, entry);
                }

                if (ImGui.BeginItemTooltip())
                {
                    ImGui.TextUnformatted($"{entry.DisplayName} ({entry.Id})");
                    if (!string.IsNullOrWhiteSpace(entry.ZoneLabel))
                        ImGui.TextUnformatted($"Zone: {entry.ZoneLabel}");
                    ImGui.EndTooltip();
                }

                unsafe
                {
                    if (ImGui.BeginDragDropSource())
                    {
                        DraggingAssetEntry = entry;
                        byte dummy = 0;
                        ImGui.SetDragDropPayload(AssetDragDropPayloadType, &dummy, 1);
                        ImGui.TextUnformatted($"Place {entry.Id}");
                        ImGui.EndDragDropSource();
                    }
                }

                var drawList = ImGui.GetWindowDrawList();
                var previewEntry = ToModelPreviewEntry(entry);
                if (previewEntry != null && cache.GetPreview(previewEntry, out var texHandle) == ModelPreviewState.Ready)
                {
                    drawList.AddImage(new ImTextureID(texHandle), start, start + new Vector2(size, size));
                }
                else
                {
                    drawList.AddRect(start, start + new Vector2(size, size), ImGui.GetColorU32(ImGuiCol.Border));
                    var badge = entry.IsDlc
                        ? (entry.HasBuiltInCollision ? "[DLC][HKX]" : "[DLC]")
                        : (entry.HasBuiltInCollision ? "[HKX]" : entry.Category.ToString());
                    drawList.AddText(start + new Vector2(6, size * 0.4f), ImGui.GetColorU32(ImGuiCol.TextDisabled), badge);
                }

                drawList.PushClipRect(start, start + cellSize, true);
                drawList.AddText(start + new Vector2(0, size), ImGui.GetColorU32(ImGuiCol.Text), entry.Id);
                drawList.PopClipRect();

                col++;
            }
            ImGui.EndChild();

            if (matches.Count > 240)
            {
                GUI.WrappedTextColored(UI.Current.ImGui_Warning_Text_Color,
                    $"Showing first 240 of {matches.Count} thumbnails. Refine filters/search or uncheck 3D Thumbnails to browse all matches.");
            }
        }
    }

    private static ModelPreviewEntry ToModelPreviewEntry(ERAssetCatalogEntry entry) => entry.Category switch
    {
        ERAssetCategory.AegAsset => new ModelPreviewEntry(entry.Id, entry.DisplayName, ModelPreviewKind.Asset),
        ERAssetCategory.EnemyChr => new ModelPreviewEntry(entry.Id, entry.DisplayName, ModelPreviewKind.Character),
        ERAssetCategory.MapPiece => new ModelPreviewEntry(entry.Id, entry.DisplayName, ModelPreviewKind.MapPiece, entry.SourceMapId),
        _ => null
    };

    private void DrawMilestone3Tab()
    {
        var activeMap = View.Selection.SelectedMapContainer;

        if (ImGui.CollapsingHeader("3A. Navmesh Generator (NVA + nvmhktbnd)", ImGuiTreeNodeFlags.DefaultOpen))
        {
            GUI.WrappedText("Builds walkable-surface triangles from active map collision/geometry and exports NVA + Havok 2018 hkaiNavMesh (.nvmhktbnd.dcx).");
            ImGui.SliderFloat("Max Slope (deg)##erNavSlope", ref NavMaxSlopeDegrees, 15.0f, 70.0f, "%.1f");
            ImGui.SliderFloat("Max Step Height (m)##erNavStep", ref NavMaxStepHeight, 0.1f, 2.0f, "%.2f");
            ImGui.SliderFloat("Agent Radius (m)##erNavRadius", ref NavAgentRadius, 0.2f, 1.5f, "%.2f");
            ImGui.InputInt("Navmesh Model ID##erNavModelId", ref NavModelId);

            if (activeMap == null)
            {
                GUI.WrappedTextColored(UI.Current.ImGui_Invalid_Text_Color, "Load an Elden Ring map first to generate its navmesh.");
            }
            else if (ImGui.Button("Generate Navmesh (NVA + nvmhktbnd)##erGenNavBtn", new Vector2(-1, 0)))
            {
                var navResult = ERNavmeshGenerator.GenerateForMap(View, activeMap, new ERNavmeshBuildOptions
                {
                    MaxSlopeDegrees = NavMaxSlopeDegrees,
                    MaxStepHeight = NavMaxStepHeight,
                    AgentRadius = NavAgentRadius,
                    NavmeshModelId = Math.Max(0, NavModelId),
                    OverwriteExisting = true
                });

                StatusIsError = !navResult.Success;
                StatusMessage = navResult.Success ? navResult.Summary : (navResult.Error ?? "Navmesh generation failed.");
                NavLastSummary = navResult.Success
                    ? $"Faces: {navResult.Triangles.Count} | Verts: {navResult.Vertices.Count} | Links: {navResult.Adjacency.Count}\nNVA: {navResult.NvaVfsPath}\nBND: {navResult.NvmHktBndVfsPath}"
                    : (navResult.Error ?? "");
            }

            if (!string.IsNullOrEmpty(NavLastSummary))
            {
                GUI.WrappedText(NavLastSummary);
            }
        }

        GUI.Spacer();

        if (ImGui.CollapsingHeader("3B. One-Click Enemy Importer", ImGuiTreeNodeFlags.DefaultOpen))
        {
            CachedEnemyCatalog ??= EREnemyImporterService.BuildFullEnemyCatalog(Project);
            var cats = EREnemyImporterService.EnemyCategories;
            ImGui.Combo("Category##erEnemyCat", ref EnemyCategoryIndex, cats, cats.Length);
            ImGui.InputText("Search Enemy##erEnemySearch", ref EnemySearchQuery, 64);

            var activeCategory = cats[Math.Clamp(EnemyCategoryIndex, 0, cats.Length - 1)];
            var query = (EnemySearchQuery ?? "").Trim();
            var filteredEnemies = CachedEnemyCatalog
                .Where(e =>
                {
                    if (activeCategory == "All")
                    {
                        // Keep "All" focused on curated presets unless searching
                        if (string.IsNullOrEmpty(query) && e.Category == "All ER Characters")
                            return false;
                    }
                    else if (!string.Equals(e.Category, activeCategory, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    if (!string.IsNullOrEmpty(query))
                    {
                        return e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                            || e.ChrId.Contains(query, StringComparison.OrdinalIgnoreCase);
                    }
                    return true;
                })
                .ToList();

            GUI.WrappedText($"Showing {filteredEnemies.Count} enemies (Total catalog: {CachedEnemyCatalog.Count})");
            if (ImGui.BeginChild("##erEnemyCatalogList", new Vector2(-1, 160), ImGuiChildFlags.Borders))
            {
                for (int i = 0; i < filteredEnemies.Count; i++)
                {
                    var preset = filteredEnemies[i];
                    bool selected = string.Equals(EnemyChrId, preset.ChrId, StringComparison.OrdinalIgnoreCase);
                    var label = $"[{preset.Category}] {preset.Name} ({preset.ChrId})##erEne_{preset.ChrId}_{i}";
                    if (ImGui.Selectable(label, selected))
                    {
                        EnemyPresetIndex = i;
                        EnemyChrId = preset.ChrId;
                        EnemyNpcParamId = preset.NpcParamId;
                        EnemyThinkParamId = preset.ThinkParamId;
                    }
                }
                ImGui.EndChild();
            }

            GUI.Spacer();

            ImGui.InputText("Chr Model ID##erEnemyChr", ref EnemyChrId, 32);
            ImGui.InputInt("NpcParamID##erEnemyNpcParam", ref EnemyNpcParamId);
            ImGui.InputInt("ThinkParamID##erEnemyThinkParam", ref EnemyThinkParamId);
            ImGui.InputInt("TalkID##erEnemyTalkId", ref EnemyTalkId);
            ImGui.Checkbox("Spawn at Placement Orb##erEnemyAtOrb", ref EnemySpawnAtOrb);
            if (!EnemySpawnAtOrb)
                ImGui.DragFloat3("Manual Position##erEnemyPos", ref EnemyManualPosition, 0.25f);
            ImGui.Checkbox("Resolve / Pull AI & VFX Dependencies##erEnemyDeps", ref EnemyPullDependencies);

            if (activeMap == null)
            {
                GUI.WrappedTextColored(UI.Current.ImGui_Invalid_Text_Color, "Load an Elden Ring map first to spawn enemies.");
            }
            else
            {
                if (ImGui.Button("Spawn Enemy in Map##erSpawnEnemyBtn", new Vector2(-1, 0)))
                {
                    var spawnPos = EnemySpawnAtOrb && View.ViewportWindow != null
                        ? View.ViewportWindow.GetPlacementPosition()
                        : EnemyManualPosition;
                    var enemyRes = EREnemyImporterService.PlaceEnemyInMap(View, activeMap, new EREnemyPlacementRequest
                    {
                        ChrId = EnemyChrId,
                        NpcParamId = EnemyNpcParamId,
                        ThinkParamId = EnemyThinkParamId,
                        TalkId = EnemyTalkId,
                        Position = spawnPos,
                        WorldSpace = EnemySpawnAtOrb && View.ViewportWindow != null,
                        Rotation = Vector3.Zero,
                        Scale = Vector3.One,
                        PullDependencies = EnemyPullDependencies
                    });

                    StatusIsError = !enemyRes.Success;
                    StatusMessage = enemyRes.Success ? enemyRes.Summary : (enemyRes.Error ?? "Enemy placement failed.");
                    EnemyLastSummary = StatusMessage;
                }

                var selectedEnemies = View.ViewportSelection
                    .GetFilteredSelection<MsbEntity>()
                    .Where(e => EntityHelper.IsPartEnemy(e) || EntityHelper.IsPartDummyEnemy(e))
                    .ToList();

                if (selectedEnemies.Count > 0
                    && ImGui.Button($"Replace Selected Enemy ({selectedEnemies.Count}) with Preset##erReplaceEnemyBtn", new Vector2(-1, 0)))
                {
                    var replaceRes = EREnemyImporterService.ReplaceSelectedEnemiesInMap(
                        View,
                        activeMap,
                        selectedEnemies,
                        new EREnemyPlacementRequest
                        {
                            ChrId = EnemyChrId,
                            NpcParamId = EnemyNpcParamId,
                            ThinkParamId = EnemyThinkParamId,
                            TalkId = EnemyTalkId,
                            PullDependencies = EnemyPullDependencies
                        });

                    StatusIsError = !replaceRes.Success;
                    StatusMessage = replaceRes.Success ? replaceRes.Summary : (replaceRes.Error ?? "Enemy replacement failed.");
                    EnemyLastSummary = replaceRes.Success
                        ? $"{replaceRes.PartName} -> {replaceRes.ModelName} | EntityID={replaceRes.EntityId} | Deps={string.Join(", ", replaceRes.ResolvedDependencies)}"
                        : (replaceRes.Error ?? "");
                }
            }

            if (!string.IsNullOrEmpty(EnemyLastSummary))
            {
                GUI.WrappedText(EnemyLastSummary);
            }
        }
    }

    private void DrawScriptEditorTab()
    {
        var activeMap = View.Selection.SelectedMapContainer;
        var mapId = activeMap?.Name ?? ERWorldCreatorConstants.NormalizeMapId(CustomMapId);
        if (!string.Equals(LastSyncedTemplateMapId, mapId, StringComparison.OrdinalIgnoreCase)
            && ERWorldCreatorConstants.IsValidErMapId(mapId))
        {
            EREventTemplateBuilder.SyncSpecsForMap(mapId, BossTplSpec, AmbushTplSpec, InteractTplSpec, GraceWarpTplSpec, DuoBossTplSpec);
            LastSyncedTemplateMapId = mapId;
        }

        if (ImGui.RadioButton("EMEVD Event Script (.emevd.dcx)##erModeEmevd", ScriptEditorMode == 0))
            ScriptEditorMode = 0;
        ImGui.SameLine();
        if (ImGui.RadioButton("Lua AI Script (.luabnd.dcx)##erModeLua", ScriptEditorMode == 1))
            ScriptEditorMode = 1;

        GUI.Spacer();

        // M4.2 Viewport-to-Script Entity Picker
        uint? pickedEntityId = TryGetSelectedViewportEntityId(out var pickedEntityLabel);
        if (ImGui.CollapsingHeader("Viewport-to-Script Entity Picker (M4.2)##erEntityPicker", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (pickedEntityId is uint eid)
            {
                GUI.WrappedText($"Selected: {pickedEntityLabel} | EntityID = {eid}");
                if (ImGui.Button("Copy EntityID##erCopyEid"))
                {
                    ImGui.SetClipboardText(eid.ToString());
                    StatusIsError = false;
                    StatusMessage = $"Copied EntityID {eid} to clipboard.";
                }
                ImGui.SameLine();
                if (ImGui.Button("Append to Script##erInsertEid"))
                {
                    if (ScriptEditorMode == 0)
                        EmevdScriptText += $"\n// {pickedEntityLabel}: {eid}\n";
                    else
                        LuaScriptText += $"\n-- {pickedEntityLabel}: {eid}\n";
                    StatusIsError = false;
                    StatusMessage = $"Appended EntityID {eid} ({pickedEntityLabel}) to active script.";
                }
            }
            else
            {
                GUI.WrappedTextColored(UI.Current.ImGui_Default_Text_Color, "Select any Region, Enemy, Asset, or Grace in the 3D viewport to pick/insert its EntityID.");
            }
        }

        GUI.Spacer();

        if (ScriptEditorMode == 0)
        {
            // M4.3 Visual Event Template Builder
            DrawVisualEventTemplateToolbar(pickedEntityId);
            GUI.Spacer();

            if (ImGui.Button("Load Map EMEVD##erLoadEmevd"))
            {
                var (ok, text, msg) = EREmevdScriptCompiler.LoadMapEmevdScript(Project, mapId);
                StatusIsError = !ok;
                StatusMessage = msg;
                if (ok)
                {
                    EmevdScriptText = text;
                    ScriptDiagnostics.Clear();
                }
            }
            ImGui.SameLine();
            if (ImGui.Button("Validate##erValEmevd"))
            {
                var res = EREmevdScriptCompiler.CompileScript(EmevdScriptText);
                ScriptDiagnostics = res.Diagnostics;
                StatusIsError = !res.Success;
                StatusMessage = res.Summary;
            }
            ImGui.SameLine();
            if (ImGui.Button("Compile & Save .emevd.dcx##erSaveEmevd"))
            {
                var res = EREmevdScriptCompiler.CompileAndSaveMapEmevd(Project, mapId, EmevdScriptText);
                ScriptDiagnostics = res.Diagnostics;
                StatusIsError = !res.Success;
                StatusMessage = res.Summary;
            }

            int lineCount = EmevdScriptText.Count(c => c == '\n') + 1;
            GUI.WrappedText($"Lines: {lineCount} | Target: /event/{mapId}.emevd.dcx");
            ImGui.InputTextMultiline("##erEmevdCodeEditor", ref EmevdScriptText, 262144, new Vector2(-1, 280));
        }
        else
        {
            ImGui.InputText("Lua Binder VFS##erLuaBinderPath", ref LuaBinderVfsPath, 260);
            ImGui.InputText("Inner .lua Name##erLuaInnerName", ref LuaInnerScriptName, 128);

            if (ImGui.Button("Load .luabnd##erLoadLuaBnd"))
            {
                LoadLuaBinderIntoEditor(LuaBinderVfsPath);
            }
            ImGui.SameLine();
            if (ImGui.Button("New Starter Goal##erNewLuaGoal"))
            {
                LuaInnerScriptName = "custom_goal.lua";
                LuaScriptText = ERLuaScriptService.BuildStarterGoalScript("CustomGoal_Battle");
                LuaLoadedFormatInfo = "Plain Lua source";
                LuaDisassemblyText = "";
                ScriptDiagnostics.Clear();
            }
            ImGui.SameLine();
            if (ImGui.Button("Validate Lua##erValLua"))
            {
                ScriptDiagnostics = ERLuaScriptService.ValidateLuaSyntax(LuaScriptText);
                StatusIsError = ScriptDiagnostics.Any(d => d.Severity == "Error");
                StatusMessage = StatusIsError ? $"Lua check found {ScriptDiagnostics.Count} issue(s)." : "Lua syntax valid (0 errors).";
            }
            ImGui.SameLine();
            if (ImGui.Button("Save to .luabnd.dcx##erSaveLua"))
            {
                var (ok, diags, msg) = ERLuaScriptService.SaveLuaScriptToProject(Project, LuaBinderVfsPath, LuaInnerScriptName, LuaScriptText);
                ScriptDiagnostics = diags;
                StatusIsError = !ok;
                StatusMessage = msg;
            }

            if (ActivePortedProfile != null && ActivePortedProfile.AttackAnims.Count > 0)
            {
                int atkIdx = Math.Clamp(SelectedAttackAnimIndex, 0, ActivePortedProfile.AttackAnims.Count - 1);
                int selAnimId = (int)ActivePortedProfile.AttackAnims[atkIdx].AnimId;
                if (ImGui.SmallButton($"Insert Mid-Range Attack ({selAnimId})##erInsRangeAtk"))
                {
                    LuaScriptText += "\n" + ERCharacterAttackScriptService.BuildRangedAttackAiSnippet(selAnimId) + "\n";
                    StatusIsError = false;
                    StatusMessage = $"Appended mid-range attack snippet for {selAnimId} into Lua editor.";
                }
                ImGui.SameLine();
                if (ImGui.SmallButton($"Insert Phase 2 (<50% HP, {selAnimId})##erInsP2Atk"))
                {
                    LuaScriptText += "\n" + ERCharacterAttackScriptService.BuildPhase2HpThresholdSnippet(selAnimId) + "\n";
                    StatusIsError = false;
                    StatusMessage = $"Appended Phase 2 (<50% HP) snippet for {selAnimId} into Lua editor.";
                }
            }

            if (LoadedLuaEntries.Count > 0)
            {
                var names = LoadedLuaEntries.Select(e => e.WasBytecode ? $"{e.FileName} [Lua 5.0]" : e.FileName).ToArray();
                if (ImGui.Combo("Binder Entries##erLuaList", ref SelectedLuaEntryIndex, names, names.Length))
                {
                    var chosen = LoadedLuaEntries[Math.Clamp(SelectedLuaEntryIndex, 0, LoadedLuaEntries.Count - 1)];
                    LuaInnerScriptName = chosen.FileName;
                    LuaScriptText = chosen.Source;
                    LuaLoadedFormatInfo = chosen.FormatDescription;
                    LuaDisassemblyText = chosen.Disassembly;
                }
            }

            int lineCount = LuaScriptText.Count(c => c == '\n') + 1;
            GUI.WrappedText($"Lines: {lineCount} | File: {LuaInnerScriptName} | Format: {LuaLoadedFormatInfo}");
            if (!string.IsNullOrEmpty(LuaDisassemblyText))
                ImGui.Checkbox("Show Bytecode Disassembly##erLuaShowDisasm", ref ShowLuaDisassembly);

            ImGui.InputTextMultiline("##erLuaCodeEditor", ref LuaScriptText, 262144, new Vector2(-1, 280));
            if (ShowLuaDisassembly && !string.IsNullOrEmpty(LuaDisassemblyText))
            {
                GUI.Spacer();
                GUI.WrappedText("Lua 5.0 Bytecode Disassembly (Read-Only):");
                var disasmCopy = LuaDisassemblyText;
                ImGui.InputTextMultiline("##erLuaDisasmView", ref disasmCopy, 262144, new Vector2(-1, 180), ImGuiInputTextFlags.ReadOnly);
            }
        }

        if (ScriptDiagnostics.Count > 0)
        {
            GUI.Spacer();
            if (ImGui.CollapsingHeader($"Script Diagnostics ({ScriptDiagnostics.Count})##erScriptDiags", ImGuiTreeNodeFlags.DefaultOpen))
            {
                foreach (var d in ScriptDiagnostics.Take(20))
                {
                    GUI.WrappedTextColored(UI.Current.ImGui_Invalid_Text_Color, $"Line {d.Line} [{d.Severity}]: {d.Message}");
                }
            }
        }
    }

    private void DrawVisualEventTemplateToolbar(uint? pickedEntityId)
    {
        if (!ImGui.CollapsingHeader("Visual Event Template Builder (M4.3)##erTplBuilder", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        string[] kinds = ["Boss Encounter", "Ambush / Spawn Trigger", "Interactive Object", "Site of Grace & Warp", "Duo Boss Intro Cutscene"];
        ImGui.Combo("Template Type##erTplKind", ref TemplateKindIndex, kinds, kinds.Length);

        void PickButton(string suffix, Action<uint> apply)
        {
            if (pickedEntityId is uint eid)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Pick##erPick_{suffix}"))
                    apply(eid);
            }
        }

        switch ((EREventTemplateKind)Math.Clamp(TemplateKindIndex, 0, 4))
        {
            case EREventTemplateKind.BossEncounter:
            {
                int evId = (int)BossTplSpec.EventId;
                if (ImGui.InputInt("Event ID##erBossEvId", ref evId)) BossTplSpec.EventId = evId;
                int vFlag = (int)BossTplSpec.VictoryFlagId;
                if (ImGui.InputInt("Victory Flag##erBossFlag", ref vFlag)) BossTplSpec.VictoryFlagId = (uint)Math.Max(0, vFlag);
                int fogId = (int)BossTplSpec.FogWallAssetEntityId;
                if (ImGui.InputInt("Fog Wall EntityID##erBossFog", ref fogId)) BossTplSpec.FogWallAssetEntityId = (uint)Math.Max(0, fogId);
                PickButton("bossFog", e => BossTplSpec.FogWallAssetEntityId = e);
                int trigId = (int)BossTplSpec.TriggerRegionEntityId;
                if (ImGui.InputInt("Trigger Region EntityID##erBossReg", ref trigId)) BossTplSpec.TriggerRegionEntityId = (uint)Math.Max(0, trigId);
                PickButton("bossReg", e => BossTplSpec.TriggerRegionEntityId = e);
                int bossId = (int)BossTplSpec.BossEntityId;
                if (ImGui.InputInt("Boss EntityID##erBossEnt", ref bossId)) BossTplSpec.BossEntityId = (uint)Math.Max(0, bossId);
                PickButton("bossEnt", e => BossTplSpec.BossEntityId = e);
                int nameId = BossTplSpec.BossNameTextId;
                if (ImGui.InputInt("Boss Name FMG ID##erBossName", ref nameId)) BossTplSpec.BossNameTextId = nameId;
                int lotId = BossTplSpec.RewardItemLotId;
                if (ImGui.InputInt("Reward ItemLotID##erBossLot", ref lotId)) BossTplSpec.RewardItemLotId = lotId;
                break;
            }
            case EREventTemplateKind.AmbushTrigger:
            {
                int evId = (int)AmbushTplSpec.EventId;
                if (ImGui.InputInt("Event ID##erAmbEvId", ref evId)) AmbushTplSpec.EventId = evId;
                int flag = (int)AmbushTplSpec.TriggerFlagId;
                if (ImGui.InputInt("Trigger Flag##erAmbFlag", ref flag)) AmbushTplSpec.TriggerFlagId = (uint)Math.Max(0, flag);
                int regId = (int)AmbushTplSpec.TriggerRegionEntityId;
                if (ImGui.InputInt("Trigger Region EntityID##erAmbReg", ref regId)) AmbushTplSpec.TriggerRegionEntityId = (uint)Math.Max(0, regId);
                PickButton("ambReg", e => AmbushTplSpec.TriggerRegionEntityId = e);
                int eneId = (int)AmbushTplSpec.EnemyEntityId;
                if (ImGui.InputInt("Enemy EntityID##erAmbEne", ref eneId)) AmbushTplSpec.EnemyEntityId = (uint)Math.Max(0, eneId);
                PickButton("ambEne", e => AmbushTplSpec.EnemyEntityId = e);
                bool disGrav = AmbushTplSpec.DisableGravityAndCollision;
                if (ImGui.Checkbox("Disable Gravity & Collision while hidden (Drop-Down Ambush)##erAmbGrav", ref disGrav))
                    AmbushTplSpec.DisableGravityAndCollision = disGrav;
                bool useFlag = AmbushTplSpec.UseTriggerFlag;
                if (ImGui.Checkbox("One-Time Trigger Flag##erAmbUseFlag", ref useFlag))
                    AmbushTplSpec.UseTriggerFlag = useFlag;
                if (ImGui.SmallButton("Sync Template IDs to Active Map##erSyncTplIds"))
                {
                    var activeMapId = View?.Selection?.SelectedMapContainer?.Name ?? ERWorldCreatorConstants.NormalizeMapId(CustomMapId);
                    EREventTemplateBuilder.SyncSpecsForMap(activeMapId, BossTplSpec, AmbushTplSpec, InteractTplSpec, GraceWarpTplSpec);
                    LastSyncedTemplateMapId = activeMapId;
                }
                break;
            }
            case EREventTemplateKind.InteractiveObject:
            {
                int evId = (int)InteractTplSpec.EventId;
                if (ImGui.InputInt("Event ID##erIntEvId", ref evId)) InteractTplSpec.EventId = evId;
                int flag = (int)InteractTplSpec.FlagId;
                if (ImGui.InputInt("Event Flag##erIntFlag", ref flag)) InteractTplSpec.FlagId = (uint)Math.Max(0, flag);
                int objId = (int)InteractTplSpec.ObjectEntityId;
                if (ImGui.InputInt("Object EntityID##erIntObj", ref objId)) InteractTplSpec.ObjectEntityId = (uint)Math.Max(0, objId);
                PickButton("intObj", e => InteractTplSpec.ObjectEntityId = e);
                int tgtId = (int)InteractTplSpec.TargetEntityId;
                if (ImGui.InputInt("Target EntityID##erIntTgt", ref tgtId)) InteractTplSpec.TargetEntityId = (uint)Math.Max(0, tgtId);
                PickButton("intTgt", e => InteractTplSpec.TargetEntityId = e);
                int btnId = InteractTplSpec.ActionButtonParamId;
                if (ImGui.InputInt("ActionButtonParamID##erIntBtn", ref btnId)) InteractTplSpec.ActionButtonParamId = btnId;
                break;
            }
            case EREventTemplateKind.GraceAndWarp:
            {
                int evId = (int)GraceWarpTplSpec.EventId;
                if (ImGui.InputInt("Event ID##erGwEvId", ref evId)) GraceWarpTplSpec.EventId = evId;
                int gFlag = (int)GraceWarpTplSpec.GraceFlagId;
                if (ImGui.InputInt("Grace Event Flag##erGwFlag", ref gFlag)) GraceWarpTplSpec.GraceFlagId = (uint)Math.Max(0, gFlag);
                int gEnt = (int)GraceWarpTplSpec.GraceAssetEntityId;
                if (ImGui.InputInt("Grace Asset EntityID##erGwEnt", ref gEnt)) GraceWarpTplSpec.GraceAssetEntityId = (uint)Math.Max(0, gEnt);
                PickButton("gwEnt", e => GraceWarpTplSpec.GraceAssetEntityId = e);
                bool incWarp = GraceWarpTplSpec.IncludeSendingGateWarp;
                if (ImGui.Checkbox("Include Sending Gate Warp##erGwIncWarp", ref incWarp)) GraceWarpTplSpec.IncludeSendingGateWarp = incWarp;
                if (GraceWarpTplSpec.IncludeSendingGateWarp)
                {
                    int gateId = (int)GraceWarpTplSpec.SendingGateAssetEntityId;
                    if (ImGui.InputInt("Sending Gate EntityID##erGwGate", ref gateId)) GraceWarpTplSpec.SendingGateAssetEntityId = (uint)Math.Max(0, gateId);
                    PickButton("gwGate", e => GraceWarpTplSpec.SendingGateAssetEntityId = e);
                    string tMap = GraceWarpTplSpec.TargetMapId;
                    if (ImGui.InputText("Target Map ID##erGwMap", ref tMap, 16)) GraceWarpTplSpec.TargetMapId = tMap;
                    int tReg = (int)GraceWarpTplSpec.TargetRegionEntityId;
                    if (ImGui.InputInt("Dest Spawn EntityID##erGwReg", ref tReg)) GraceWarpTplSpec.TargetRegionEntityId = (uint)Math.Max(0, tReg);
                }
                break;
            }
            case EREventTemplateKind.DuoBossIntroCutscene:
            {
                int evId = (int)DuoBossTplSpec.EventId;
                if (ImGui.InputInt("Event ID##erDuoEvId", ref evId)) DuoBossTplSpec.EventId = evId;
                int vFlag = (int)DuoBossTplSpec.VictoryFlagId;
                if (ImGui.InputInt("Victory Flag##erDuoFlag", ref vFlag)) DuoBossTplSpec.VictoryFlagId = (uint)Math.Max(0, vFlag);
                int trigId = (int)DuoBossTplSpec.TriggerRegionEntityId;
                if (ImGui.InputInt("Trigger Region EntityID##erDuoReg", ref trigId)) DuoBossTplSpec.TriggerRegionEntityId = (uint)Math.Max(0, trigId);
                PickButton("duoReg", e => DuoBossTplSpec.TriggerRegionEntityId = e);
                int bayleId = (int)DuoBossTplSpec.BayleEntityId;
                if (ImGui.InputInt("Bayle EntityID##erDuoBayle", ref bayleId)) DuoBossTplSpec.BayleEntityId = (uint)Math.Max(0, bayleId);
                PickButton("duoBayle", e => DuoBossTplSpec.BayleEntityId = e);
                int radahnId = (int)DuoBossTplSpec.RadahnEntityId;
                if (ImGui.InputInt("Radahn EntityID##erDuoRadahn", ref radahnId)) DuoBossTplSpec.RadahnEntityId = (uint)Math.Max(0, radahnId);
                PickButton("duoRadahn", e => DuoBossTplSpec.RadahnEntityId = e);
                int circleId = (int)DuoBossTplSpec.RockCircleRegionEntityId;
                if (ImGui.InputInt("Circle Impact Region EntityID##erDuoCircle", ref circleId)) DuoBossTplSpec.RockCircleRegionEntityId = (uint)Math.Max(0, circleId);
                PickButton("duoCircle", e => DuoBossTplSpec.RockCircleRegionEntityId = e);
                bool bayleJoins = DuoBossTplSpec.BayleJoinsBossFight;
                if (ImGui.Checkbox("Bayle Joins Boss Fight (Duo)##erDuoBayleJoins", ref bayleJoins)) DuoBossTplSpec.BayleJoinsBossFight = bayleJoins;
                break;
            }
        }

        if (ImGui.Button("Inject Template into Script##erInjectTplBtn", new Vector2(-1, 0)))
        {
            var (initCall, block) = (EREventTemplateKind)Math.Clamp(TemplateKindIndex, 0, 4) switch
            {
                EREventTemplateKind.BossEncounter => EREventTemplateBuilder.BuildBossEncounterTemplate(BossTplSpec),
                EREventTemplateKind.AmbushTrigger => EREventTemplateBuilder.BuildAmbushTemplate(AmbushTplSpec),
                EREventTemplateKind.InteractiveObject => EREventTemplateBuilder.BuildInteractiveObjectTemplate(InteractTplSpec),
                EREventTemplateKind.GraceAndWarp => EREventTemplateBuilder.BuildGraceAndWarpTemplate(GraceWarpTplSpec),
                _ => EREventTemplateBuilder.BuildDuoBossIntroCutsceneTemplate(DuoBossTplSpec)
            };

            EmevdScriptText = EREventTemplateBuilder.InjectTemplateIntoScript(EmevdScriptText, initCall, block);
            var check = EREmevdScriptCompiler.CompileScript(EmevdScriptText);
            ScriptDiagnostics = check.Diagnostics;
            StatusIsError = !check.Success;
            StatusMessage = check.Success
                ? $"Injected {kinds[TemplateKindIndex]} template cleanly ({check.EventCount} events)."
                : check.Summary;
        }
    }

    private uint? TryGetSelectedViewportEntityId(out string label)
    {
        label = "";
        var selected = View?.ViewportSelection?.GetFilteredSelection<MsbEntity>().FirstOrDefault();
        if (selected?.WrappedObject == null)
            return null;

        label = selected.Name ?? "";
        return selected.WrappedObject switch
        {
            MSBE.Part p => p.EntityID,
            MSBE.Region r => r.EntityID,
            MSBE.Event ev => ev.EntityID,
            _ => null
        };
    }

    private void StartPortWork(string operation, Func<CancellationToken, Action> prepare)
    {
        if (PortWork != null) return;
        PortLastSummary = LastPortedLuaVfsPath = "";
        PortOperation = operation;
        StatusIsError = false;
        StatusMessage = $"{operation}…";
        PortCancellation = new CancellationTokenSource();
        var token = PortCancellation.Token;
        PortWork = Task.Run(() => prepare(token), token);
    }

    public void CancelPendingPort()
    {
        if (PortWork == null) return;
        PortCancellation.Cancel();
        var cancellation = PortCancellation;
        _ = PortWork.ContinueWith(t =>
        {
            _ = t.Exception;
            cancellation.Dispose();
        }, TaskScheduler.Default);
        PortWork = null;
        PortCancellation = null;
    }

    private void DrawCrossGamePortTab()
    {
        if (PortWork != null)
        {
            GUI.WrappedText($"{PortOperation}…");
            if (ImGui.Button("Cancel##erCancelPort"))
                PortCancellation.Cancel();
            return;
        }

        if (ImGui.CollapsingHeader("5A. Source game##erPort5A", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var previous = PortSourceGame;
            bool inlineSources = ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 25;
            if (ImGui.RadioButton("Dark Souls 3##erPortSrcDs3", PortSourceGame == ERPortSourceGame.DS3))
                PortSourceGame = ERPortSourceGame.DS3;
            if (inlineSources) ImGui.SameLine();
            if (ImGui.RadioButton("Nightreign##erPortSrcNr", PortSourceGame == ERPortSourceGame.Nightreign))
                PortSourceGame = ERPortSourceGame.Nightreign;
            if (inlineSources) ImGui.SameLine();
            if (ImGui.RadioButton("Sekiro##erPortSrcSdt", PortSourceGame == ERPortSourceGame.Sekiro))
                PortSourceGame = ERPortSourceGame.Sekiro;

            GUI.WrappedText("Game or unpacked folder");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##erPortDir", ref PortSourceDirectory, 512) || previous != PortSourceGame)
            {
                PortIndexResult = null;
                SelectedPortCandidate = null;
                PortLastSummary = "";
            }
            if (ImGui.Button("Scan Source Folder##erPortScanBtn", new Vector2(-1, 0)))
            {
                var game = PortSourceGame;
                var folder = PortSourceDirectory.Trim().Trim('"');
                PortIndexResult = null;
                SelectedPortCandidate = null;
                StartPortWork("Scanning " + game, token =>
                {
                    var index = ERCrossGameSourceIndexer.ScanSourceDirectory(game, folder, token);
                    return () =>
                    {
                        PortIndexResult = index;
                        StatusIsError = !index.Success;
                        StatusMessage = index.Success ? $"Indexed {game}: {index.Candidates.Count} candidates." : index.Error;
                        PortLastSummary = string.Join(Environment.NewLine, index.Warnings);
                    };
                });
            }

            if (PortIndexResult is { Success: false })
                GUI.WrappedTextColored(UI.Current.ImGui_Invalid_Text_Color, PortIndexResult.Error);

            if (PortIndexResult != null && PortIndexResult.Success)
            {
                GUI.WrappedText($"Indexed: {PortIndexResult.CharacterCount} Chrs | {PortIndexResult.PropCount} Props/AEGs | {PortIndexResult.MapPieceCount} MapPieces");
                string[] kindLabels = ["All", "Characters", "Props / Assets", "Map Pieces"];
                ImGui.Combo("Filter##erPortKind", ref PortKindFilterIndex, kindLabels, kindLabels.Length);
                ImGui.InputText("Search##erPortSearch", ref PortSearchQuery, 64);

                var q = (PortSearchQuery ?? "").Trim();
                var matches = PortIndexResult.Candidates
                    .Where(c => PortKindFilterIndex switch
                    {
                        1 => c.Kind == ERPortAssetKind.Character,
                        2 => c.Kind == ERPortAssetKind.PropOrAsset,
                        3 => c.Kind == ERPortAssetKind.MapPiece,
                        _ => true
                    })
                    .Where(c => string.IsNullOrEmpty(q)
                        || c.Id.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || c.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .Take(500)
                    .ToList();

                if (ImGui.BeginChild("##erPortCandidateList", new Vector2(-1, 170), ImGuiChildFlags.Borders))
                {
                    foreach (var cand in matches)
                    {
                        bool isSelected = SelectedPortCandidate != null
                            && SelectedPortCandidate.Kind == cand.Kind
                            && string.Equals(SelectedPortCandidate.Id, cand.Id, StringComparison.OrdinalIgnoreCase);

                        var badge = cand.Kind switch
                        {
                            ERPortAssetKind.Character => "[CHR]",
                            ERPortAssetKind.PropOrAsset => "[PROP]",
                            _ => "[MAP]"
                        };

                        if (ImGui.Selectable($"{badge} {cand.DisplayName} ({cand.Id})##erPortItem_{cand.Kind}_{cand.Id}", isSelected))
                        {
                            SelectedPortCandidate = cand;
                            if (cand.Kind == ERPortAssetKind.Character)
                            {
                                var curConflict = ERCrossGameCharacterPortService.CheckTargetChrIdConflict(
                                    Project, PortTargetChrId, PortTargetNpcParamId, PortTargetThinkParamId, PortTargetBattleGoalId);
                                if (curConflict.IsVanillaCharacter || ((curConflict.ExistsInProject || curConflict.ParamRowExists) && !PortAllowOverwriteExistingId))
                                {
                                    ApplyNextFreeCustomChrAllocation();
                                }
                            }
                        }
                    }
                }
                ImGui.EndChild();
            }
        }

        GUI.Spacer();

        if (ImGui.CollapsingHeader("5B. Static asset (AEG)##erPort5B", ImGuiTreeNodeFlags.DefaultOpen))
        {
            GUI.WrappedText("Target ER AEG ID");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##erPortAegId", ref PortTargetAegId, 32);
            ImGui.Checkbox("Bake hknp collision##erPortBakeCol", ref PortBakeAegCollision);
            if (PortBakeAegCollision)
            {
                var surfLabels = ERWorldCreatorConstants.CollisionSurfacePresets.Select(s => s.Name).ToArray();
                GUI.WrappedText("Surface Material");
                ImGui.SetNextItemWidth(-1);
                ImGui.Combo("##erPortSurf", ref PortSurfacePresetIndex, surfLabels, surfLabels.Length);
            }

            if (SelectedPortCandidate == null || SelectedPortCandidate.Kind == ERPortAssetKind.Character)
            {
                GUI.WrappedTextColored(UI.Current.ImGui_Default_Text_Color, "Select a Prop/Asset or MapPiece candidate above to port it into Elden Ring as a collision-ready AEG.");
            }
            else if (ImGui.Button($"Port to {PortTargetAegId}##erPortStaticBtn", new Vector2(-1, 0)))
            {
                var candidate = SelectedPortCandidate;
                var folder = PortIndexResult.SourceDirectory;
                var target = PortTargetAegId;
                var bake = PortBakeAegCollision;
                var surf = ERWorldCreatorConstants.CollisionSurfacePresets[
                    Math.Clamp(PortSurfacePresetIndex, 0, ERWorldCreatorConstants.CollisionSurfacePresets.Length - 1)];
                StartPortWork("Converting " + candidate.Id, token =>
                {
                    using var mount = ERCrossGameSourceMount.Open(candidate.SourceGame, folder, token);
                    var bytes = mount.ReadFileBytes(candidate.PrimaryVfsPath);
                    Action finish = null;
                    var port = ERCrossGameFlverMaterialConverter.PortStaticAssetAsErAeg(
                        Project, candidate.SourceGame, bytes, target, bake, surf, mount, action => finish = action, token);
                    return () =>
                    {
                        finish?.Invoke();
                        StatusIsError = !port.Success;
                        StatusMessage = port.Success ? port.Summary : port.Error;
                        PortLastSummary = string.Join(Environment.NewLine, new[] { StatusMessage, port.GeomBndVfsPath,
                            port.TextureVfsPath, port.GeomHkxHiVfsPath, port.GeomHkxLoVfsPath }
                            .Concat(port.Warnings).Concat(port.Notes).Where(p => !string.IsNullOrWhiteSpace(p)));
                        if (port.Success)
                            AssetCatalog.StartBackgroundIndex(Project, refreshPending: true);
                    };
                });
            }
        }

        GUI.Spacer();

        if (ImGui.CollapsingHeader("5C. Enemy or boss##erPort5C", ImGuiTreeNodeFlags.DefaultOpen))
        {
            GUI.WrappedText("Target ER ChrID");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputText("##erPortTargetChr", ref PortTargetChrId, 16);
            if (ImGui.SmallButton("Derive IDs##erPortDeriveIds"))
            {
                if (int.TryParse((PortTargetChrId ?? "").Trim().TrimStart('c', 'C'), out int cNum))
                {
                    PortTargetNpcParamId = cNum * 10000;
                    PortTargetThinkParamId = cNum * 10000;
                    PortTargetBattleGoalId = cNum * 100;
                }
            }
            if (ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 19) ImGui.SameLine();
            if (ImGui.SmallButton("Auto Next Free ID##erPortNextFreeId"))
            {
                ApplyNextFreeCustomChrAllocation();
            }

            var key = (PortTargetChrId, PortTargetNpcParamId, PortTargetThinkParamId, PortTargetBattleGoalId);
            if (PortConflict == null || key != PortConflictKey || Environment.TickCount64 >= PortConflictExpires)
            {
                PortConflictKey = key;
                PortConflictExpires = Environment.TickCount64 + 2000;
                PortConflict = ERCrossGameCharacterPortService.CheckTargetChrIdConflict(
                    Project, PortTargetChrId, PortTargetNpcParamId, PortTargetThinkParamId, PortTargetBattleGoalId);
            }
            var idConflict = PortConflict;
            var idColor = (idConflict.IsVanillaCharacter || ((idConflict.ExistsInProject || idConflict.ParamRowExists) && !PortAllowOverwriteExistingId))
                ? UI.Current.ImGui_Invalid_Text_Color
                : UI.Current.ImGui_AliasName_Text;
            GUI.WrappedTextColored(idColor, idConflict.Message);

            GUI.WrappedText("Target NpcParamID");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputInt("##erPortNpcParam", ref PortTargetNpcParamId);
            GUI.WrappedText("Target ThinkParamID");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputInt("##erPortThinkParam", ref PortTargetThinkParamId);
            GUI.WrappedText("Target BattleGoalID");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputInt("##erPortBattleGoal", ref PortTargetBattleGoalId);
            ImGui.Checkbox("Overwrite custom ID##erPortAllowOverwrite", ref PortAllowOverwriteExistingId);

            var tmplLabels = ERCrossGameCharacterPortService.DefaultParamTemplates.Select(t => t.Name).ToArray();
            GUI.WrappedText("Param Starter Template");
            ImGui.SetNextItemWidth(-1);
            ImGui.Combo("##erPortParamTmpl", ref PortParamTemplateIndex, tmplLabels, tmplLabels.Length);

            ImGui.Checkbox("Upgrade to Havok 2018##erPortUpgHk", ref PortUpgradeHavok);
            if (!PortUpgradeHavok) PortRemapTae = false;
            ImGui.BeginDisabled(!PortUpgradeHavok);
            ImGui.Checkbox("Remap TAE to ER##erPortRemapTae", ref PortRemapTae);
            if (PortRemapTae)
            {
                ImGui.Checkbox("Strip invalid events##erPortStripTae", ref PortStripIncompatibleTae);
                ImGui.Checkbox("Use ER sound fallback##erPortSndTae", ref PortRemapTaeSounds);
            }
            ImGui.EndDisabled();
            if (!PortRemapTae) PortScaffoldParams = PortAttachAiScript = false;
            ImGui.BeginDisabled(!PortRemapTae);
            ImGui.Checkbox("Create enemy params##erPortScafParams", ref PortScaffoldParams);
            if (PortScaffoldParams) PortAttachAiScript = true;
            ImGui.BeginDisabled(PortScaffoldParams);
            ImGui.Checkbox("Attach Lua 5.0 goal##erPortAttachAi", ref PortAttachAiScript);
            ImGui.EndDisabled();
            ImGui.BeginDisabled(!PortScaffoldParams);
            ImGui.Checkbox("Spawn in active map##erPortSpawnMap", ref PortSpawnInActiveMap);
            ImGui.EndDisabled();
            ImGui.EndDisabled();
            if (PortScaffoldParams)
                GUI.WrappedText("Saves the new rows to regulation.bin and generates a matching ER battle goal. Open Param Editor first.");
            if (PortScaffoldParams && PortSpawnInActiveMap)
                GUI.WrappedText("Places the enemy on the floor at the orb, or repairs existing placements on overwrite. Automatically saves a clean map. Uncheck for export only.");

            if (SelectedPortCandidate == null || SelectedPortCandidate.Kind != ERPortAssetKind.Character)
            {
                GUI.WrappedTextColored(UI.Current.ImGui_Default_Text_Color, "Select a Character candidate above to port it into Elden Ring as a standalone custom ID.");
            }
            else if (ImGui.Button($"Port {SelectedPortCandidate.Id} to {PortTargetChrId}##erPortChrBtn", new Vector2(-1, 0)))
            {
                var tmpl = ERCrossGameCharacterPortService.DefaultParamTemplates[
                    Math.Clamp(PortParamTemplateIndex, 0, ERCrossGameCharacterPortService.DefaultParamTemplates.Length - 1)];

                var spawnPos = View.ViewportWindow?.GetPlacementPosition() ?? Vector3.Zero;
                var request = new ERCharacterPortRequest
                {
                    SourceGame = PortSourceGame,
                    SourceDirectory = PortIndexResult.SourceDirectory,
                    SourceChrId = SelectedPortCandidate.Id,
                    TargetChrId = PortTargetChrId,
                    TargetNpcParamId = PortTargetNpcParamId,
                    TargetThinkParamId = PortTargetThinkParamId,
                    TargetBattleGoalId = PortTargetBattleGoalId,
                    AllowOverwriteExistingId = PortAllowOverwriteExistingId,
                    AllowReplaceVanillaId = false,
                    ParamTemplate = tmpl,
                    UpgradeHavokSkeletonAndAnims = PortUpgradeHavok,
                    RemapTae = PortRemapTae,
                    TaeOptions = new ERTaeRemapOptions
                    {
                        StripIncompatibleEvents = PortStripIncompatibleTae,
                        RemapSoundsToFallback = PortRemapTaeSounds
                    },
                    ScaffoldParams = PortScaffoldParams,
                    AttachAiScript = PortAttachAiScript,
                    SpawnInActiveMap = PortScaffoldParams && PortSpawnInActiveMap,
                    SpawnPosition = spawnPos
                };
                var map = View.Selection.SelectedMapContainer;
                StartPortWork("Converting " + request.SourceChrId, token =>
                {
                    Action finish = null;
                    var port = ERCrossGameCharacterPortService.PortEnemyToEldenRing(
                        Project, request, View, map, action => finish = action, token);
                    return () =>
                    {
                        finish?.Invoke();
                        StatusIsError = !port.Success;
                        StatusMessage = port.Success ? port.Summary : port.Error;
                        var stats = port.TaeStats;
                        PortLastSummary = string.Join(Environment.NewLine, new[] { StatusMessage,
                            $"TAE: {stats.KeptEventCount} retained, {stats.StrippedEventCount} stripped, {stats.RemappedSoundCount} sounds and {stats.RemappedVfxCount} effects remapped.",
                            port.ChrBndVfsPath, port.AniBndVfsPath, port.BehBndVfsPath, port.HksVfsPath,
                            port.TexBndVfsPath, port.LuaBndVfsPath }
                            .Concat(port.Warnings).Concat(port.Notes).Where(p => !string.IsNullOrWhiteSpace(p)));
                        if (port.Success)
                        {
                            LastPortedChrId = port.TargetChrId;
                            LastPortedLuaVfsPath = port.LuaBndVfsPath;
                            AssetCatalog.StartBackgroundIndex(Project, refreshPending: true);
                            RefreshPortedCharacterProfile(port.TargetChrId);
                            ApplyNextFreeCustomChrAllocation();
                        }
                    };
                });
            }
        }

        if (!string.IsNullOrEmpty(PortLastSummary))
        {
            GUI.Spacer();
            GUI.WrappedText(PortLastSummary);
            if (!string.IsNullOrEmpty(LastPortedLuaVfsPath) && ImGui.Button($"Open {LastPortedChrId} AI Script in Editor##erOpenLastLuaBtn", new Vector2(-1, 0)))
            {
                OpenLuaBinderInScriptEditorTab(LastPortedLuaVfsPath);
            }
        }

        GUI.Spacer();
        DrawPortedCharacterCustomizerSection();
    }

    private void ApplyNextFreeCustomChrAllocation()
    {
        ERCharacterIdAllocation alloc;
        try { alloc = ERCrossGameCharacterPortService.AllocateNextFreeCustomChrId(Project); }
        catch (InvalidOperationException ex)
        {
            StatusMessage = ex.Message;
            StatusIsError = true;
            return;
        }
        PortTargetChrId = alloc.ChrId;
        PortTargetNpcParamId = alloc.NpcParamId;
        PortTargetThinkParamId = alloc.ThinkParamId;
        PortTargetBattleGoalId = alloc.BattleGoalId;
    }

    private void LoadLuaBinderIntoEditor(string binderVfsPath)
    {
        LuaBinderVfsPath = binderVfsPath;
        LoadedLuaEntries = ERLuaScriptService.LoadProjectLuaBinder(Project, LuaBinderVfsPath);
        SelectedLuaEntryIndex = LoadedLuaEntries.Count > 0 ? 0 : -1;
        if (LoadedLuaEntries.Count > 0)
        {
            LuaInnerScriptName = LoadedLuaEntries[0].FileName;
            LuaScriptText = LoadedLuaEntries[0].Source;
            LuaLoadedFormatInfo = LoadedLuaEntries[0].FormatDescription;
            LuaDisassemblyText = LoadedLuaEntries[0].Disassembly;
            ScriptDiagnostics.Clear();
            StatusIsError = false;
            StatusMessage = $"Loaded {LoadedLuaEntries.Count} .lua file(s) from {LuaBinderVfsPath}.";
        }
        else
        {
            StatusIsError = true;
            StatusMessage = $"No .lua entries found in {LuaBinderVfsPath}.";
        }
    }

    private void OpenLuaBinderInScriptEditorTab(string binderVfsPath)
    {
        LoadLuaBinderIntoEditor(binderVfsPath);
        ScriptEditorMode = 1;
        PendingFocusScriptEditorTab = true;
    }

    private void RefreshPortedCharacterProfile(string selectChrId = null)
    {
        PortRepairStatus = "";
        PortedChrList = ERCharacterAttackScriptService.ListPortedProjectCharacters(Project);
        if (PortedChrList.Count == 0)
        {
            SelectedPortedChrIndex = -1;
            ActivePortedProfile = null;
            return;
        }

        if (!string.IsNullOrWhiteSpace(selectChrId))
        {
            int match = PortedChrList.FindIndex(c => string.Equals(c, selectChrId, StringComparison.OrdinalIgnoreCase));
            SelectedPortedChrIndex = match >= 0 ? match : 0;
        }
        else if (SelectedPortedChrIndex < 0 || SelectedPortedChrIndex >= PortedChrList.Count)
        {
            SelectedPortedChrIndex = 0;
        }

        ActivePortedProfile = ERCharacterAttackScriptService.InspectPortedCharacter(Project, PortedChrList[SelectedPortedChrIndex]);
        SelectedAttackAnimIndex = ActivePortedProfile.AttackAnims.Count > 0
            ? Math.Clamp(SelectedAttackAnimIndex, 0, ActivePortedProfile.AttackAnims.Count - 1)
            : 0;
        if (ActivePortedProfile.DummyPolyIds.Count > 0 && !ActivePortedProfile.DummyPolyIds.Contains((short)AttackBulletDummyPolyId))
        {
            AttackBulletDummyPolyId = ActivePortedProfile.DummyPolyIds.Contains(220)
                ? 220
                : ActivePortedProfile.DummyPolyIds[0];
        }
    }

    private void DrawPortedCharacterCustomizerSection()
    {
        if (!ImGui.CollapsingHeader("5D. Ported Character Customizer — Attacks, Fire/Projectiles & AI##erPort5D", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        if (ImGui.Button("Refresh Ported Characters##erCustRefresh"))
        {
            RefreshPortedCharacterProfile();
        }
        else if (ActivePortedProfile == null && PortedChrList.Count == 0)
        {
            RefreshPortedCharacterProfile();
        }

        if (PortedChrList.Count == 0)
        {
            GUI.WrappedTextColored(UI.Current.ImGui_Default_Text_Color, "No custom ported characters found in mod project /chr/ yet.");
            return;
        }

        var chrArr = PortedChrList.ToArray();
        if (ImGui.Combo("Ported Character##erCustChrCombo", ref SelectedPortedChrIndex, chrArr, chrArr.Length))
        {
            PortRepairStatus = "";
            ActivePortedProfile = ERCharacterAttackScriptService.InspectPortedCharacter(Project, chrArr[SelectedPortedChrIndex]);
            SelectedAttackAnimIndex = 0;
        }

        if (ActivePortedProfile == null)
            return;

        var prof = ActivePortedProfile;
        if (View.Selection.SelectedMapContainer is { } repairMap)
        {
            if (ImGui.Button($"Repair {prof.ChrId} spawns##erRepairSpawn", new Vector2(-1, 0)))
            {
                try
                {
                    PortRepairStatus = ERPortPlacement.Repair(View, repairMap, prof.ChrId);
                    StatusIsError = false;
                }
                catch (Exception ex)
                {
                    PortRepairStatus = $"Cannot verify {prof.ChrId} in {repairMap.Name}. {ex.Message}";
                    StatusIsError = true;
                }
                StatusMessage = PortRepairStatus;
            }
            GUI.WrappedText($"Checks existing placements in {repairMap.Name} without moving them. Saves automatically if the map has no other edits.");
            if (PortRepairStatus.Length != 0) GUI.WrappedText(PortRepairStatus);
        }
        GUI.WrappedText($"Separate IDs -> Chr: {prof.ChrId} | NpcParam: {prof.NpcParamId} | ThinkParam: {prof.ThinkParamId} | BattleGoal: {prof.BattleGoalId} | BehVar: {prof.BehaviorVariationId}");
        GUI.WrappedText($"Scripts -> Lua AI: {(string.IsNullOrEmpty(prof.LuaBndVfsPath) ? "<missing>" : prof.LuaBndVfsPath)} | HKS: {(string.IsNullOrEmpty(prof.HksVfsPath) ? "<template>" : prof.HksVfsPath)}");

        var targetLuaPath = string.IsNullOrEmpty(prof.LuaBndVfsPath) ? $"/script/{prof.BattleGoalId:D6}_battle.luabnd.dcx" : prof.LuaBndVfsPath;
        if (ImGui.Button($"Edit {prof.ChrId} AI Script ({Path.GetFileName(targetLuaPath)})##erCustEditAi", new Vector2(-1, 0)))
        {
            OpenLuaBinderInScriptEditorTab(targetLuaPath);
        }

        GUI.Spacer();

        if (prof.AttackAnims.Count == 0)
        {
            GUI.WrappedTextColored(UI.Current.ImGui_Default_Text_Color, "No attack animations found in TAE.");
            return;
        }

        var atkLabels = prof.AttackAnims
            .Select(a => $"Anim {a.AnimId} ({a.AnimFileName}) [Melee:{a.MeleeHitCount}, Projectiles:{a.BulletEvents.Count}]")
            .ToArray();
        SelectedAttackAnimIndex = Math.Clamp(SelectedAttackAnimIndex, 0, atkLabels.Length - 1);
        ImGui.Combo("Attack Animation##erCustAtkCombo", ref SelectedAttackAnimIndex, atkLabels, atkLabels.Length);

        var presetLabels = ERCharacterAttackScriptService.ProjectilePresets.Select(p => $"{p.Name} ({p.BulletParamId})").ToArray();
        if (ImGui.Combo("Fire / Projectile Preset##erCustBulletPreset", ref SelectedBulletPresetIndex, presetLabels, presetLabels.Length))
        {
            CustomBulletParamId = ERCharacterAttackScriptService.ProjectilePresets[
                Math.Clamp(SelectedBulletPresetIndex, 0, ERCharacterAttackScriptService.ProjectilePresets.Length - 1)].BulletParamId;
        }
        ImGui.InputInt("BulletParam ID##erCustBulletId", ref CustomBulletParamId);

        if (prof.DummyPolyIds.Count > 0)
        {
            var dmyLabels = prof.DummyPolyIds.Select(d => d == 220 ? $"{d} (Center/Chest)" : d.ToString()).ToArray();
            int curDmyIdx = prof.DummyPolyIds.IndexOf((short)AttackBulletDummyPolyId);
            if (curDmyIdx < 0) curDmyIdx = 0;
            if (ImGui.Combo("Spawn DummyPoly##erCustDmyCombo", ref curDmyIdx, dmyLabels, dmyLabels.Length))
                AttackBulletDummyPolyId = prof.DummyPolyIds[curDmyIdx];
        }
        ImGui.InputInt("DummyPoly ID##erCustDmyId", ref AttackBulletDummyPolyId);
        ImGui.InputFloat("Start Time (s)##erCustStartT", ref AttackBulletStartTime, 0.05f, 0.25f, "%.2f");
        ImGui.InputFloat("End Time (s)##erCustEndT", ref AttackBulletEndTime, 0.05f, 0.25f, "%.2f");

        var selAnim = prof.AttackAnims[SelectedAttackAnimIndex];
        if (ImGui.Button($"Attach Fire / Projectile to {prof.ChrId} Anim {selAnim.AnimId}##erCustAttachBullet", new Vector2(-1, 0)))
        {
            var (ok, msg, _) = ERCharacterAttackScriptService.AddAttackBulletEvent(
                Project,
                prof.ChrId,
                selAnim.AnimId,
                AttackBulletStartTime,
                AttackBulletEndTime,
                AttackBulletDummyPolyId,
                CustomBulletParamId);
            StatusIsError = !ok;
            StatusMessage = msg;
            if (ok)
                RefreshPortedCharacterProfile(prof.ChrId);
        }

        if (selAnim.BulletEvents.Count > 0)
        {
            GUI.Spacer();
            GUI.WrappedText($"Attached Projectiles on Anim {selAnim.AnimId}:");
            for (int i = 0; i < selAnim.BulletEvents.Count; i++)
            {
                var b = selAnim.BulletEvents[i];
                var bText = b.ResolvedBulletId > 0 ? $"Bullet {b.ResolvedBulletId}" : "Unmapped Bullet";
                GUI.WrappedText($"  #{i}: [{b.StartTime:F2}s..{b.EndTime:F2}s] Dmy={b.DummyPolyId} Judge={b.BehaviorJudgeId} -> {bText}");
                ImGui.SameLine();
                if (ImGui.SmallButton($"Remove##erCustRemBul_{selAnim.AnimId}_{i}"))
                {
                    var (ok, msg) = ERCharacterAttackScriptService.RemoveAttackBulletEvent(Project, prof.ChrId, selAnim.AnimId, b.EventIndex);
                    StatusIsError = !ok;
                    StatusMessage = msg;
                    if (ok)
                    {
                        RefreshPortedCharacterProfile(prof.ChrId);
                        break;
                    }
                }
            }
        }
    }
}
