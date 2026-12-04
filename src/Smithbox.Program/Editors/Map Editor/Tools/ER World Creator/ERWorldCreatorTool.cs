using Hexa.NET.ImGui;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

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
    private Vector3 GraceOffset = new(3.0f, 0.0f, 3.0f);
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
    private float ShapeUvScale = 0.25f;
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

    public void RequestFocus() => FocusRequested = true;

    public ERWorldCreatorTool(MapEditorView view, ProjectEntry project)
    {
        View = view;
        Project = project;
    }

    public bool CanUse() => Project?.Descriptor.ProjectType is ProjectType.ER;

    public void Update()
    {
        CollisionOverlay.Update(View);
    }

    public void OnToolWindow()
    {
        if (!CanUse())
            return;

        DrawScaffolderSection();
        GUI.Spacer();

        DrawShapeGeneratorSection();
        GUI.Spacer();

        DrawCollisionBuilderSection();
        GUI.Spacer();

        DrawVisualizationSection();
        GUI.Spacer();

        DrawValidatorSection();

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
        ImGui.SliderFloat("UV Scale##erUvScale", ref ShapeUvScale, 0.02f, 2.0f, "%.2f");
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
}
