using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Editors.MaterialEditor;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public enum ERShapeType
{
    BoxFloor = 0,
    Wall = 1,
    CylinderPillar = 2,
    Ramp = 3,
    Archway = 4,
    StairsStraight = 5,
    StairsSpiral = 6,
    TerrainPatch = 7
}

public enum ERTerrainBrushMode
{
    Raise = 0,
    Lower = 1,
    Flatten = 2,
    Smooth = 3
}

public sealed class ERTerrainBrushStroke
{
    public Vector2 CenterXZ { get; set; }
    public float Radius { get; set; } = 6.0f;
    public float Strength { get; set; } = 2.0f;
    public ERTerrainBrushMode Mode { get; set; } = ERTerrainBrushMode.Raise;
    public float TargetHeight { get; set; } = 0.0f;
}

public sealed class ERCustomShapeSpec
{
    public ERShapeType Type { get; set; } = ERShapeType.BoxFloor;
    public float Width { get; set; } = 16.0f;
    public float Height { get; set; } = 1.0f;
    public float Depth { get; set; } = 16.0f;
    public float UvScale { get; set; } = 0.25f;

    /// <summary>
    /// When true (floor/terrain mode), anchors the top surface at Y = 0 and extends down to -Height.
    /// </summary>
    public bool AnchorTopAtOrigin { get; set; } = false;

    // Shape-specific parameters
    public int Segments { get; set; } = 16;
    public float BevelSize { get; set; } = 0.0f;
    public float ArchOpeningWidthRatio { get; set; } = 0.55f;
    public float ArchOpeningHeightRatio { get; set; } = 0.65f;

    public int StairSteps { get; set; } = 10;
    public float SpiralInnerRadius { get; set; } = 1.5f;
    public float SpiralOuterRadius { get; set; } = 5.0f;
    public float SpiralSweepDegrees { get; set; } = 360.0f;
    public bool SpiralIncludeCenterPillar { get; set; } = true;

    // Terrain Patch parameters
    public int TerrainSegmentsX { get; set; } = 24;
    public int TerrainSegmentsZ { get; set; } = 24;
    public float NoiseAmplitude { get; set; } = 2.5f;
    public float NoiseFrequency { get; set; } = 0.08f;
    public int NoiseOctaves { get; set; } = 3;
    public int NoiseSeed { get; set; } = 1337;
    public float EdgeFalloff { get; set; } = 0.25f;
    public float TerrainThickness { get; set; } = 2.0f;
    public List<ERTerrainBrushStroke> BrushStrokes { get; } = new();

    // ER MATBIN material & texture references
    public string MaterialName { get; set; } = "er_blockout_mat";
    public string MatbinPath { get; set; } = ERWorldCreatorConstants.DefaultMatbinPath;
    public string AlbedoTexture { get; set; } = ERWorldCreatorConstants.DefaultDiffuseTexture;
    public string NormalTexture { get; set; } = ERWorldCreatorConstants.DefaultNormalTexture;
    public string MetallicTexture { get; set; } = ERWorldCreatorConstants.DefaultMetallicTexture;
}

public sealed class ERSpawnShapeResult
{
    public bool Success { get; set; }
    public string MapPieceModelName { get; set; } = "";
    public string MapPiecePartName { get; set; } = "";
    public string MapBndVfsPath { get; set; } = "";
    public string CollisionModelName { get; set; } = "";
    public string Error { get; set; }
    public ERCollisionValidationReport HiValidation { get; set; }
    public ERCollisionValidationReport LoValidation { get; set; }
}

public sealed class ERAegExportResult
{
    public bool Success { get; set; }
    public string AegId { get; set; } = "";
    public string GeomBndVfsPath { get; set; } = "";
    public string GeomHkxHiVfsPath { get; set; } = "";
    public string GeomHkxLoVfsPath { get; set; } = "";
    public ERCollisionValidationReport HiValidation { get; set; }
    public ERCollisionValidationReport LoValidation { get; set; }
    public string Error { get; set; }
}

/// <summary>
/// Procedural Elden Ring shape & terrain generator exporting watertight ER FLVER2 (0x2001A) meshes
/// referencing MATBIN shaders, packed into .mapbnd.dcx (MapPiece) or .geombnd.dcx + .geomhkxbnd.dcx (AEG Asset).
/// </summary>
public static class ERCustomShapeBuilder
{
    public static ERCustomShapeSpec CreateStarterFloorSpec(
        float width = 32.0f,
        float height = 1.0f,
        float depth = 32.0f,
        ERWorldCreatorConstants.ERMaterialPreset materialPreset = null)
    {
        materialPreset ??= ERWorldCreatorConstants.MaterialPresets[0];
        return new ERCustomShapeSpec
        {
            Type = ERShapeType.BoxFloor,
            Width = width,
            Height = height,
            Depth = depth,
            AnchorTopAtOrigin = true,
            UvScale = 0.25f,
            MatbinPath = materialPreset.MatbinPath,
            AlbedoTexture = materialPreset.AlbedoTexture,
            NormalTexture = materialPreset.NormalTexture,
            MetallicTexture = materialPreset.MetallicTexture
        };
    }

    public static (List<FLVER.Vertex> Vertices, List<int> Indices, Vector3 Min, Vector3 Max) BuildShapeGeometry(ERCustomShapeSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        float w = MathF.Max(spec.Width, 0.2f);
        float h = MathF.Max(spec.Height, 0.2f);
        float d = MathF.Max(spec.Depth, 0.2f);
        float uvScale = MathF.Max(spec.UvScale, 0.001f);

        float yMin = spec.AnchorTopAtOrigin ? -h : 0.0f;
        float yMax = spec.AnchorTopAtOrigin ? 0.0f : h;

        var vertices = new List<FLVER.Vertex>();
        var indices = new List<int>();

        switch (spec.Type)
        {
            case ERShapeType.BoxFloor:
            case ERShapeType.Wall:
                AppendBoxWithOptionalBevel(-w * 0.5f, w * 0.5f, yMin, yMax, -d * 0.5f, d * 0.5f, spec.BevelSize, uvScale, vertices, indices);
                break;

            case ERShapeType.CylinderPillar:
                AppendCylinder(w * 0.5f, d * 0.5f, yMin, yMax, Math.Clamp(spec.Segments, 6, 64), uvScale, vertices, indices);
                break;

            case ERShapeType.Ramp:
                AppendRamp(-w * 0.5f, w * 0.5f, yMin, yMax, -d * 0.5f, d * 0.5f, uvScale, vertices, indices);
                break;

            case ERShapeType.Archway:
                AppendArchway(w, h, d, yMin,
                    Math.Clamp(spec.Segments, 4, 32),
                    Math.Clamp(spec.ArchOpeningWidthRatio, 0.25f, 0.85f),
                    Math.Clamp(spec.ArchOpeningHeightRatio, 0.25f, 0.85f),
                    uvScale, vertices, indices);
                break;

            case ERShapeType.StairsStraight:
                AppendStairsStraight(-w * 0.5f, w * 0.5f, yMin, yMax, -d * 0.5f, d * 0.5f,
                    Math.Clamp(spec.StairSteps, 2, 64), uvScale, vertices, indices);
                break;

            case ERShapeType.StairsSpiral:
                AppendStairsSpiral(yMin, yMax,
                    Math.Clamp(spec.StairSteps, 4, 96),
                    MathF.Max(spec.SpiralInnerRadius, 0.25f),
                    MathF.Max(spec.SpiralOuterRadius, MathF.Max(spec.SpiralInnerRadius + 0.5f, 1.0f)),
                    Math.Clamp(spec.SpiralSweepDegrees, 45.0f, 1080.0f),
                    spec.SpiralIncludeCenterPillar,
                    uvScale, vertices, indices);
                break;

            case ERShapeType.TerrainPatch:
                AppendTerrainPatch(spec, w, d, uvScale, vertices, indices);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(spec.Type));
        }

        ComputeBounds(vertices, out var min, out var max);
        return (vertices, indices, min, max);
    }

    public static FLVER2 BuildFlver2(string rootNodeName, ERCustomShapeSpec spec, MaterialBank materialBank = null)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var (vertices, indices, min, max) = BuildShapeGeometry(spec);
        bool requiresFloatUv = vertices.Any(v =>
            v.UVs.Count > 0 && (MathF.Abs(v.UVs[0].X) >= 15.0f || MathF.Abs(v.UVs[0].Y) >= 15.0f));

        var layout = new FLVER2.BufferLayout
        {
            new FLVER.LayoutMember(FLVER.LayoutType.Float3, FLVER.LayoutSemantic.Position, 0),
            new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.Normal, 0),
            new FLVER.LayoutMember(FLVER.LayoutType.UByte4Norm, FLVER.LayoutSemantic.Tangent, 0),
            new FLVER.LayoutMember(FLVER.LayoutType.Color, FLVER.LayoutSemantic.VertexColor, 0),
            new FLVER.LayoutMember(
                requiresFloatUv ? FLVER.LayoutType.Float2 : FLVER.LayoutType.Short2,
                FLVER.LayoutSemantic.UV, 0)
        };

        var material = BuildMaterial(spec, materialBank);

        var flver = new FLVER2
        {
            Header = new FLVER2.FLVERHeader
            {
                BigEndian = false,
                Version = ERWorldCreatorConstants.ErFlverVersion,
                Unicode = true,
                Unk4C = 0xFFFF,
                BoundingBoxMin = min,
                BoundingBoxMax = max
            },
            Skeletons = new FLVER2.SkeletonSet
            {
                BaseSkeleton = [new FLVER2.SkeletonSet.Bone(0)],
                AllSkeletons = [new FLVER2.SkeletonSet.Bone(0)]
            }
        };

        flver.Nodes.Add(new FLVER.Node
        {
            Name = rootNodeName,
            ParentIndex = -1,
            FirstChildIndex = -1,
            NextSiblingIndex = -1,
            PreviousSiblingIndex = -1,
            Scale = Vector3.One,
            BoundingBoxMin = min,
            BoundingBoxMax = max
        });

        flver.Materials.Add(material);
        flver.BufferLayouts.Add(layout);

        var mesh = new FLVER2.Mesh
        {
            UseBoneWeights = false,
            MaterialIndex = 0,
            NodeIndex = 0,
            BoundingBox = new FLVER2.Mesh.BoundingBoxes
            {
                Min = min,
                Max = max
            }
        };

        mesh.BoneIndices.Add(0);
        mesh.Vertices.AddRange(vertices);
        mesh.VertexBuffers.Add(new FLVER2.VertexBuffer(0));
        mesh.FaceSets.Add(new FLVER2.FaceSet(
            FLVER2.FaceSet.FSFlags.None,
            triangleStrip: false,
            cullBackfaces: true,
            unk06: 0,
            indices: indices));

        flver.Meshes.Add(mesh);
        return flver;
    }

    public static byte[] PackMapBnd(string mapId, string id6, FLVER2 flver)
    {
        ArgumentNullException.ThrowIfNull(flver);

        var stem = $"{mapId}_{id6}";
        var flverBytes = flver.Write(DCX.Type.None);

        var binder = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        binder.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            200,
            $@"N:\GR\data\Model\map\{mapId}\MapPiece\{stem}.flver",
            flverBytes)
        {
            CompressionType = DCX.Type.None
        });

        return binder.Write();
    }

    public static byte[] PackCustomAegGeomBnd(string aegId, FLVER2 flver)
    {
        ArgumentNullException.ThrowIfNull(flver);

        var upper = aegId.Trim().ToUpperInvariant();
        var group = upper.Length >= 6 ? upper.Substring(0, 6) : upper;
        var flverBytes = flver.Write(DCX.Type.None);

        var binder = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        binder.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            200,
            $@"N:\GR\data\Asset\Environment\geometry\{group}\{upper}\sib\{upper}.flver",
            flverBytes)
        {
            CompressionType = DCX.Type.None
        });

        return binder.Write();
    }

    public static MSBE.Part.MapPiece BuildErMapPiecePart(
        string partName,
        string modelName,
        string mapId,
        Vector3 position)
    {
        var part = new MSBE.Part.MapPiece
        {
            Name = partName,
            ModelName = modelName,
            SibPath = "",
            Position = position,
            Rotation = Vector3.Zero,
            Scale = Vector3.One,
            EntityID = 0,
            InstanceID = 0,
            UnkE3C = -1,
            DisplayDataStruct = new MSBE.Part.DisplayDataStruct { UnkC4 = -1 },
            GparamConfigStruct = new MSBE.Part.GparamConfigStruct(),
            GrassConfigStruct = new MSBE.Part.GrassConfigStruct
            {
                GrassConfigStruct_Unk18 = -1,
                GrassConfigStruct_Unk1a = -1
            },
            UnkStruct8 = new MSBE.Part.UnkStruct8(),
            UnkStruct9 = new MSBE.Part.UnkStruct9(),
            TileLoadConfig = new MSBE.Part.TileLoadConfig { TileLoadConfig_Unk0C = -1 },
            UnkStruct11 = new MSBE.Part.UnkStruct11()
        };

        var full = ERWorldCreatorConstants.CreateFullGroupMask();
        Array.Copy(full, part.DisplayDataStruct.DrawGroups, 8);
        Array.Copy(full, part.DisplayDataStruct.DisplayGroups, 8);

        if (ERWorldCreatorConstants.TryParseMapId(mapId, out var aa, out var bb, out var cc, out var dd))
        {
            part.TileLoadConfig.MapID[0] = dd;
            part.TileLoadConfig.MapID[1] = cc;
            part.TileLoadConfig.MapID[2] = bb;
            part.TileLoadConfig.MapID[3] = aa;
        }

        return part;
    }

    public static ERSpawnShapeResult SpawnShapeInMap(
        MapEditorView view,
        MapContainer map,
        ERCustomShapeSpec spec,
        Vector3 worldPosition,
        bool alsoCreateCollision = true,
        ERWorldCreatorConstants.ERCollisionSurfacePreset surfacePreset = null)
    {
        var result = new ERSpawnShapeResult();

        if (view?.Project == null || map == null || spec == null)
        {
            result.Error = "No active map or project loaded.";
            return result;
        }

        if (view.Project.Descriptor.ProjectType is not ProjectType.ER)
        {
            result.Error = "ER Custom Shape Spawner only targets Elden Ring projects.";
            return result;
        }

        surfacePreset ??= ERWorldCreatorConstants.CollisionSurfacePresets[0];

        try
        {
            var project = view.Project;
            var mapId = map.Name;
            var id6 = AllocateNextMapPieceId6(project, map, mapId);
            var stem = $"{mapId}_{id6}";
            var modelName = $"m{id6}";
            var partName = AllocateUniquePartName(map, modelName);

            var materialBank = project.Handler.MaterialData?.PrimaryBank;
            var flver = BuildFlver2(stem, spec, materialBank);
            var mapBndBytes = PackMapBnd(mapId, id6, flver);

            var vfsPath = ERWorldCreatorConstants.GetMapBndVfsPath(mapId, id6);
            var relPath = ERWorldCreatorConstants.ToProjectRelativePath(vfsPath);

            project.VFS.ProjectFS.WriteFile(relPath, mapBndBytes);
            RegisterMapPieceEntry(project, vfsPath, stem);

            var assetDesc = ModelLocator.GetMapModel(project, mapId, stem, stem);
            if (assetDesc.IsValid())
            {
                ResourceManager.DefaultPool.LoadAsset<FlverResource>(project, assetDesc, new LoadOptions
                {
                    JobName = $"ER Shape ({stem})",
                    Types = ResourceType.Flver,
                    AccessLevel = AccessLevel.AccessGPUOptimizedOnly,
                    Reload = true
                });
            }

            var msbPart = BuildErMapPiecePart(partName, modelName, mapId, worldPosition);
            var entity = new MsbEntity(view.Universe, map, msbPart, MsbEntityType.Part)
            {
                ModelName = modelName
            };

            view.ViewportActionManager.ExecuteAction(
                new EntAddAction(view, map, new List<MsbEntity> { entity }, map.RootObject));

            result.MapPieceModelName = modelName;
            result.MapPiecePartName = partName;
            result.MapBndVfsPath = vfsPath;

            if (alsoCreateCollision)
            {
                var colResult = ERHavokCollisionBuilder.BuildAndRegisterForParts(
                    view,
                    map,
                    [entity],
                    requestedId6: id6,
                    materialId: surfacePreset.HitMaterialId,
                    hitFilterId: surfacePreset.HitFilterId,
                    buildHi: true,
                    buildLo: true,
                    registerInMsb: true,
                    flipWinding: true);

                if (!colResult.Success)
                {
                    result.Error = colResult.Error ?? "Shape spawned, but Havok 2018 collision generation failed.";
                    return result;
                }

                result.CollisionModelName = colResult.CollisionModelName;
                result.HiValidation = colResult.HiValidation;
                result.LoValidation = colResult.LoValidation;
            }

            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"Failed to spawn ER shape: {ex.Message}";
            Smithbox.LogError(typeof(ERCustomShapeBuilder), result.Error, ex);
            return result;
        }
    }

    public static ERAegExportResult ExportAsCustomAegAsset(
        ProjectEntry project,
        string aegId,
        ERCustomShapeSpec spec,
        ERWorldCreatorConstants.ERCollisionSurfacePreset surfacePreset = null)
    {
        var result = new ERAegExportResult();

        if (project == null || spec == null || string.IsNullOrWhiteSpace(aegId))
        {
            result.Error = "Invalid project, shape spec, or AEG asset ID.";
            return result;
        }

        var normId = aegId.Trim().ToLowerInvariant();
        if (!normId.StartsWith("aeg", StringComparison.Ordinal) || normId.Length < 10)
        {
            result.Error = "AEG asset ID must match 'aegXXX_XXX' (e.g., aeg900_001).";
            return result;
        }

        surfacePreset ??= ERWorldCreatorConstants.CollisionSurfacePresets[0];

        try
        {
            var materialBank = project.Handler.MaterialData?.PrimaryBank;
            var flver = BuildFlver2(normId.ToUpperInvariant(), spec, materialBank);
            var geomBndBytes = PackCustomAegGeomBnd(normId, flver);

            var extracted = ERHavokCollisionBuilder.ExtractFromFlver2(
                flver,
                Matrix4x4.Identity,
                surfacePreset.HitMaterialId,
                flipWinding: true);

            var hiDoc = ERHavokCollisionBuilder.BuildStandaloneErDocument(
                extracted.Vertices, extracted.Indices, extracted.TriangleMaterials,
                $"{normId.ToUpperInvariant()}_h", surfacePreset.HitMaterialId);

            var loDoc = ERHavokCollisionBuilder.BuildStandaloneErDocument(
                extracted.Vertices, extracted.Indices, extracted.TriangleMaterials,
                $"{normId.ToUpperInvariant()}_l", surfacePreset.HitMaterialId);

            var hiReport = ERHavokCollisionValidator.ValidateDocument(hiDoc, $"{normId}_h.hkx", extracted.TriangleCount);
            var loReport = ERHavokCollisionValidator.ValidateDocument(loDoc, $"{normId}_l.hkx", extracted.TriangleCount);
            result.HiValidation = hiReport;
            result.LoValidation = loReport;

            if (!hiReport.IsValid || !loReport.IsValid)
            {
                result.Error = $"AEG collision failed validation: {string.Join("; ", hiReport.Errors.Concat(loReport.Errors))}";
                return result;
            }

            var geomVfs = ERWorldCreatorConstants.GetAssetGeomBndVfsPath(normId);
            var hiVfs = ERWorldCreatorConstants.GetAssetGeomHkxBndVfsPath(normId, "h");
            var loVfs = ERWorldCreatorConstants.GetAssetGeomHkxBndVfsPath(normId, "l");

            project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(geomVfs), geomBndBytes);
            project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(hiVfs),
                ERHavokCollisionBuilder.PackAssetGeomHkxBnd(normId, hiDoc, "h"));
            project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(loVfs),
                ERHavokCollisionBuilder.PackAssetGeomHkxBnd(normId, loDoc, "l"));

            RegisterAssetLocatorEntry(project.Locator.AssetFiles, geomVfs, normId, "geombnd");
            RegisterAssetLocatorEntry(project.Locator.HavokAssetFiles, hiVfs, $"{normId}_h", "geomhkxbnd");
            RegisterAssetLocatorEntry(project.Locator.HavokAssetFiles, loVfs, $"{normId}_l", "geomhkxbnd");

            result.AegId = normId.ToUpperInvariant();
            result.GeomBndVfsPath = geomVfs;
            result.GeomHkxHiVfsPath = hiVfs;
            result.GeomHkxLoVfsPath = loVfs;
            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"AEG export failed: {ex.Message}";
            Smithbox.LogError(typeof(ERCustomShapeBuilder), result.Error, ex);
            return result;
        }
    }

    public static string AllocateNextMapPieceId6(ProjectEntry project, MapContainer map, string mapId, int startNumber = 100)
    {
        var used = new HashSet<string>(MapPiecePort.ExistingStems(project, mapId), StringComparer.OrdinalIgnoreCase);

        if (map != null)
        {
            foreach (var obj in map.Objects.OfType<MsbEntity>().Where(EntityHelper.IsPartMapPiece))
            {
                var mName = ERHavokCollisionBuilder.ResolvePartModelName(obj);
                if (!string.IsNullOrEmpty(mName) && mName.Length == 7 && mName[0] is 'm' or 'M')
                    used.Add($"{mapId}_{mName.Substring(1)}");
            }
        }

        for (int n = Math.Max(0, startNumber); n < 900000; n++)
        {
            var id6 = n.ToString("D6");
            if (!used.Contains($"{mapId}_{id6}"))
                return id6;
        }

        return "899999";
    }

    public static string AllocateUniquePartName(MapContainer map, string modelName)
    {
        var names = map.Objects.Select(o => o.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < 10000; i++)
        {
            var candidate = $"{modelName}_{i:D4}";
            if (!names.Contains(candidate))
                return candidate;
        }

        return $"{modelName}_9999";
    }

    public static void RegisterMapPieceEntry(ProjectEntry project, string vfsPath, string stem) =>
        RegisterAssetLocatorEntry(project.Locator.MapPieceFiles, vfsPath, stem, "mapbnd");

    private static void RegisterAssetLocatorEntry(FileDictionary dict, string vfsPath, string stem, string extension)
    {
        if (dict == null)
            return;

        var normalized = vfsPath.StartsWith('/') ? vfsPath : "/" + vfsPath;
        if (dict.Entries.Any(e => string.Equals(e.Path, normalized, StringComparison.OrdinalIgnoreCase)))
            return;

        var lastSlash = normalized.LastIndexOf('/');
        dict.Entries.Add(new FileDictionaryEntry
        {
            Archive = "",
            Path = normalized,
            Folder = lastSlash > 0 ? normalized[..lastSlash] : "",
            Filename = stem,
            Extension = extension,
            Validated = true
        });
    }

    private static FLVER2.Material BuildMaterial(ERCustomShapeSpec spec, MaterialBank materialBank)
    {
        var matbinPath = string.IsNullOrWhiteSpace(spec.MatbinPath)
            ? ERWorldCreatorConstants.DefaultMatbinPath
            : spec.MatbinPath.Trim();

        var material = new FLVER2.Material(spec.MaterialName, matbinPath, 0)
        {
            GXIndex = -1,
            Index = 0
        };

        var shortName = Path.GetFileNameWithoutExtension(matbinPath.Replace('\\', '/'));
        MATBIN resolvedMatbin = materialBank?.GetMatbin(shortName);

        if (resolvedMatbin?.Samplers != null && resolvedMatbin.Samplers.Count > 0)
        {
            foreach (var sampler in resolvedMatbin.Samplers)
            {
                var param = sampler.Type ?? "";
                if (string.IsNullOrEmpty(param))
                    continue;

                material.Textures.Add(new FLVER2.Texture
                {
                    ParamName = param,
                    Path = ResolveDefaultTextureForParam(param, spec),
                    TilingScale = Vector2.One,
                    TilingTypeU = FLVER2.Texture.TilingType.Repeat,
                    TilingTypeV = FLVER2.Texture.TilingType.Repeat
                });
            }
        }

        if (material.Textures.Count == 0)
        {
            material.Textures.Add(CreateTextureSlot("C_Metalness_snp_Texture2D_0_AlbedoMap", spec.AlbedoTexture));
            material.Textures.Add(CreateTextureSlot("C_Metalness_snp_Texture2D_1_NormalMap", spec.NormalTexture));
            material.Textures.Add(CreateTextureSlot("C_Metalness_snp_Texture2D_2_MetallicMap", spec.MetallicTexture));
        }

        return material;
    }

    private static FLVER2.Texture CreateTextureSlot(string paramName, string path) => new()
    {
        ParamName = paramName,
        Path = path,
        TilingScale = Vector2.One,
        TilingTypeU = FLVER2.Texture.TilingType.Repeat,
        TilingTypeV = FLVER2.Texture.TilingType.Repeat
    };

    private static string ResolveDefaultTextureForParam(string paramName, ERCustomShapeSpec spec)
    {
        var upper = paramName.ToUpperInvariant();
        if (upper.Contains("NORMAL") || upper.Contains("BUMP"))
            return spec.NormalTexture;
        if (upper.Contains("METALLIC") || upper.Contains("SPECULAR") || upper.Contains("MASK"))
            return spec.MetallicTexture;
        return spec.AlbedoTexture;
    }

    // ---- Shape Geometry Builders ----------------------------------------------------------------------------------

    private static void AppendBoxWithOptionalBevel(
        float x0, float x1, float y0, float y1, float z0, float z1,
        float bevel, float uvScale, List<FLVER.Vertex> vertices, List<int> indices)
    {
        float maxBevel = MathF.Min(MathF.Min(x1 - x0, y1 - y0), z1 - z0) * 0.22f;
        float b = Math.Clamp(bevel, 0.0f, maxBevel);

        if (b < 0.01f)
        {
            AppendBoxQuads(x0, x1, y0, y1, z0, z1, uvScale, vertices, indices);
            return;
        }

        // Chamfered top/side block: core vertical sides + 45-degree top bevels + top cap + bottom cap
        float w = x1 - x0;
        float d = z1 - z0;
        float h = y1 - y0;
        float yBevel = y1 - b;
        float ix0 = x0 + b, ix1 = x1 - b;
        float iz0 = z0 + b, iz1 = z1 - b;

        // Bottom (-Y)
        AddQuadOutward(vertices, indices,
            new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1),
            -Vector3.UnitY, new(0, 0), new(w * uvScale, 0), new(w * uvScale, d * uvScale), new(0, d * uvScale));

        // Top inset (+Y)
        AddQuadOutward(vertices, indices,
            new(ix0, y1, iz1), new(ix1, y1, iz1), new(ix1, y1, iz0), new(ix0, y1, iz0),
            Vector3.UnitY,
            new(b * uvScale, b * uvScale), new((w - b) * uvScale, b * uvScale),
            new((w - b) * uvScale, (d - b) * uvScale), new(b * uvScale, (d - b) * uvScale));

        // Vertical sides up to yBevel
        float sideH = yBevel - y0;
        AddQuadOutward(vertices, indices,
            new(x0, y0, z1), new(x1, y0, z1), new(x1, yBevel, z1), new(x0, yBevel, z1),
            Vector3.UnitZ, new(0, sideH * uvScale), new(w * uvScale, sideH * uvScale), new(w * uvScale, 0), new(0, 0));
        AddQuadOutward(vertices, indices,
            new(x1, y0, z0), new(x0, y0, z0), new(x0, yBevel, z0), new(x1, yBevel, z0),
            -Vector3.UnitZ, new(0, sideH * uvScale), new(w * uvScale, sideH * uvScale), new(w * uvScale, 0), new(0, 0));
        AddQuadOutward(vertices, indices,
            new(x0, y0, z0), new(x0, y0, z1), new(x0, yBevel, z1), new(x0, yBevel, z0),
            -Vector3.UnitX, new(0, sideH * uvScale), new(d * uvScale, sideH * uvScale), new(d * uvScale, 0), new(0, 0));
        AddQuadOutward(vertices, indices,
            new(x1, y0, z1), new(x1, y0, z0), new(x1, yBevel, z0), new(x1, yBevel, z1),
            Vector3.UnitX, new(0, sideH * uvScale), new(d * uvScale, sideH * uvScale), new(d * uvScale, 0), new(0, 0));

        // 4 top bevel chamfers
        float bDiag = b * 1.4142135f * uvScale;
        AddQuadOutward(vertices, indices,
            new(x0, yBevel, z1), new(x1, yBevel, z1), new(ix1, y1, iz1), new(ix0, y1, iz1),
            Vector3.Normalize(new(0, 1, 1)), new(0, bDiag), new(w * uvScale, bDiag), new((w - b) * uvScale, 0), new(b * uvScale, 0));
        AddQuadOutward(vertices, indices,
            new(x1, yBevel, z0), new(x0, yBevel, z0), new(ix0, y1, iz0), new(ix1, y1, iz0),
            Vector3.Normalize(new(0, 1, -1)), new(0, bDiag), new(w * uvScale, bDiag), new((w - b) * uvScale, 0), new(b * uvScale, 0));
        AddQuadOutward(vertices, indices,
            new(x0, yBevel, z0), new(x0, yBevel, z1), new(ix0, y1, iz1), new(ix0, y1, iz0),
            Vector3.Normalize(new(-1, 1, 0)), new(0, bDiag), new(d * uvScale, bDiag), new((d - b) * uvScale, 0), new(b * uvScale, 0));
        AddQuadOutward(vertices, indices,
            new(x1, yBevel, z1), new(x1, yBevel, z0), new(ix1, y1, iz0), new(ix1, y1, iz1),
            Vector3.Normalize(new(1, 1, 0)), new(0, bDiag), new(d * uvScale, bDiag), new((d - b) * uvScale, 0), new(b * uvScale, 0));
    }

    private static void AppendBoxQuads(
        float x0, float x1, float y0, float y1, float z0, float z1,
        float uvScale, List<FLVER.Vertex> vertices, List<int> indices)
    {
        var p000 = new Vector3(x0, y0, z0);
        var p100 = new Vector3(x1, y0, z0);
        var p101 = new Vector3(x1, y0, z1);
        var p001 = new Vector3(x0, y0, z1);

        var p010 = new Vector3(x0, y1, z0);
        var p110 = new Vector3(x1, y1, z0);
        var p111 = new Vector3(x1, y1, z1);
        var p011 = new Vector3(x0, y1, z1);

        float w = x1 - x0;
        float h = y1 - y0;
        float d = z1 - z0;

        AddQuadOutward(vertices, indices, p011, p111, p110, p010, Vector3.UnitY,
            new(0, 0), new(w * uvScale, 0), new(w * uvScale, d * uvScale), new(0, d * uvScale));
        AddQuadOutward(vertices, indices, p000, p100, p101, p001, -Vector3.UnitY,
            new(0, 0), new(w * uvScale, 0), new(w * uvScale, d * uvScale), new(0, d * uvScale));
        AddQuadOutward(vertices, indices, p001, p101, p111, p011, Vector3.UnitZ,
            new(0, h * uvScale), new(w * uvScale, h * uvScale), new(w * uvScale, 0), new(0, 0));
        AddQuadOutward(vertices, indices, p100, p000, p010, p110, -Vector3.UnitZ,
            new(0, h * uvScale), new(w * uvScale, h * uvScale), new(w * uvScale, 0), new(0, 0));
        AddQuadOutward(vertices, indices, p000, p001, p011, p010, -Vector3.UnitX,
            new(0, h * uvScale), new(d * uvScale, h * uvScale), new(d * uvScale, 0), new(0, 0));
        AddQuadOutward(vertices, indices, p101, p100, p110, p111, Vector3.UnitX,
            new(0, h * uvScale), new(d * uvScale, h * uvScale), new(d * uvScale, 0), new(0, 0));
    }

    private static void AppendCylinder(
        float rx, float rz, float y0, float y1, int segments,
        float uvScale, List<FLVER.Vertex> vertices, List<int> indices)
    {
        float h = y1 - y0;
        float circumference = MathF.PI * (rx + rz);

        for (int i = 0; i < segments; i++)
        {
            float a0 = (float)i / segments * MathF.Tau;
            float a1 = (float)(i + 1) / segments * MathF.Tau;
            float am = (a0 + a1) * 0.5f;

            var b0 = new Vector3(MathF.Cos(a0) * rx, y0, MathF.Sin(a0) * rz);
            var b1 = new Vector3(MathF.Cos(a1) * rx, y0, MathF.Sin(a1) * rz);
            var t0 = new Vector3(b0.X, y1, b0.Z);
            var t1 = new Vector3(b1.X, y1, b1.Z);

            var sideNormal = Vector3.Normalize(new Vector3(MathF.Cos(am) / rx, 0, MathF.Sin(am) / rz));
            float u0 = (float)i / segments * circumference * uvScale;
            float u1 = (float)(i + 1) / segments * circumference * uvScale;

            AddQuadOutward(vertices, indices, b0, b1, t1, t0, sideNormal,
                new(u0, h * uvScale), new(u1, h * uvScale), new(u1, 0), new(u0, 0));

            // Top cap triangle
            var topCenter = new Vector3(0, y1, 0);
            AddTriangleOutward(vertices, indices, topCenter, t1, t0, Vector3.UnitY,
                new(0, 0), new(t1.X * uvScale, t1.Z * uvScale), new(t0.X * uvScale, t0.Z * uvScale));

            // Bottom cap triangle
            var botCenter = new Vector3(0, y0, 0);
            AddTriangleOutward(vertices, indices, botCenter, b0, b1, -Vector3.UnitY,
                new(0, 0), new(b0.X * uvScale, b0.Z * uvScale), new(b1.X * uvScale, b1.Z * uvScale));
        }
    }

    private static void AppendRamp(
        float x0, float x1, float y0, float y1, float z0, float z1,
        float uvScale, List<FLVER.Vertex> vertices, List<int> indices)
    {
        float w = x1 - x0;
        float h = y1 - y0;
        float d = z1 - z0;
        float slopeLen = MathF.Sqrt(h * h + d * d);

        var b00 = new Vector3(x0, y0, z0);
        var b10 = new Vector3(x1, y0, z0);
        var b11 = new Vector3(x1, y0, z1);
        var b01 = new Vector3(x0, y0, z1);
        var t01 = new Vector3(x0, y1, z1);
        var t11 = new Vector3(x1, y1, z1);

        var slopeNormal = Vector3.Normalize(new Vector3(0.0f, d, -h));
        AddQuadOutward(vertices, indices, b00, b10, t11, t01, slopeNormal,
            new(0, 0), new(w * uvScale, 0), new(w * uvScale, slopeLen * uvScale), new(0, slopeLen * uvScale));
        AddQuadOutward(vertices, indices, b00, b10, b11, b01, -Vector3.UnitY,
            new(0, 0), new(w * uvScale, 0), new(w * uvScale, d * uvScale), new(0, d * uvScale));
        AddQuadOutward(vertices, indices, b01, b11, t11, t01, Vector3.UnitZ,
            new(0, h * uvScale), new(w * uvScale, h * uvScale), new(w * uvScale, 0), new(0, 0));

        AddTriangleOutward(vertices, indices, b00, b01, t01, -Vector3.UnitX,
            new(0, h * uvScale), new(d * uvScale, h * uvScale), new(d * uvScale, 0));
        AddTriangleOutward(vertices, indices, b11, b10, t11, Vector3.UnitX,
            new(0, h * uvScale), new(d * uvScale, h * uvScale), new(0, 0));
    }

    private static void AppendArchway(
        float width, float height, float depth, float y0,
        int archSegments, float openingWidthRatio, float openingHeightRatio,
        float uvScale, List<FLVER.Vertex> vertices, List<int> indices)
    {
        float halfW = width * 0.5f;
        float halfD = depth * 0.5f;
        float z0 = -halfD;
        float z1 = halfD;
        float yTop = y0 + height;

        float openHalfW = MathF.Max(0.25f, halfW * openingWidthRatio);
        float openTopY = y0 + height * openingHeightRatio;
        float archSpringY = MathF.Max(y0 + 0.1f, openTopY - openHalfW * 0.65f);
        float archRiseY = openTopY - archSpringY;

        // Left & right solid piers up to archSpringY
        if (archSpringY > y0 + 0.01f)
        {
            AppendBoxQuads(-halfW, -openHalfW, y0, archSpringY, z0, z1, uvScale, vertices, indices);
            AppendBoxQuads(openHalfW, halfW, y0, archSpringY, z0, z1, uvScale, vertices, indices);
        }

        // Top spandrel cap above opening peak if there is headroom
        float archOuterTopY = MathF.Min(yTop, openTopY + MathF.Max(0.25f, (yTop - openTopY) * 0.5f));
        if (yTop > openTopY + 0.05f)
        {
            // Keep outer piers & lintel cohesive via curved segments from angle 0..PI
        }

        // Build curved arch ring + outer rectangular frame from archSpringY to yTop
        for (int i = 0; i < archSegments; i++)
        {
            float t0 = (float)i / archSegments * MathF.PI;
            float t1 = (float)(i + 1) / archSegments * MathF.PI;

            // Inner curve (arch opening: right->top->left, mapped to x in [-openHalfW..openHalfW])
            float ix0 = -MathF.Cos(t0) * openHalfW;
            float iy0 = archSpringY + MathF.Sin(t0) * archRiseY;
            float ix1 = -MathF.Cos(t1) * openHalfW;
            float iy1 = archSpringY + MathF.Sin(t1) * archRiseY;

            // Outer frame edge projected onto top/sides rectangle [-halfW..halfW, archSpringY..yTop]
            float ox0 = -MathF.Cos(t0) * halfW;
            float ox1 = -MathF.Cos(t1) * halfW;
            float oy0 = yTop;
            float oy1 = yTop;

            var fIn0 = new Vector3(ix0, iy0, z1);
            var fIn1 = new Vector3(ix1, iy1, z1);
            var fOut0 = new Vector3(ox0, oy0, z1);
            var fOut1 = new Vector3(ox1, oy1, z1);

            var bIn0 = new Vector3(ix0, iy0, z0);
            var bIn1 = new Vector3(ix1, iy1, z0);
            var bOut0 = new Vector3(ox0, oy0, z0);
            var bOut1 = new Vector3(ox1, oy1, z0);

            // Front face (+Z) & Back face (-Z)
            AddQuadOutward(vertices, indices, fIn0, fIn1, fOut1, fOut0, Vector3.UnitZ,
                new(ix0 * uvScale, iy0 * uvScale), new(ix1 * uvScale, iy1 * uvScale),
                new(ox1 * uvScale, oy1 * uvScale), new(ox0 * uvScale, oy0 * uvScale));
            AddQuadOutward(vertices, indices, bIn1, bIn0, bOut0, bOut1, -Vector3.UnitZ,
                new(ix1 * uvScale, iy1 * uvScale), new(ix0 * uvScale, iy0 * uvScale),
                new(ox0 * uvScale, oy0 * uvScale), new(ox1 * uvScale, oy1 * uvScale));

            // Inner arch soffit (facing inward toward opening center)
            var soffitMid = new Vector3((ix0 + ix1) * 0.5f, (iy0 + iy1) * 0.5f, 0);
            var soffitCenter = new Vector3(0, archSpringY, 0);
            var soffitNormal = Vector3.Normalize(soffitCenter - soffitMid);
            AddQuadOutward(vertices, indices, fIn0, bIn0, bIn1, fIn1, soffitNormal,
                new(0, 0), new(depth * uvScale, 0), new(depth * uvScale, uvScale), new(0, uvScale));

            // Top face (+Y)
            AddQuadOutward(vertices, indices, fOut0, fOut1, bOut1, bOut0, Vector3.UnitY,
                new(ox0 * uvScale, 0), new(ox1 * uvScale, 0), new(ox1 * uvScale, depth * uvScale), new(ox0 * uvScale, depth * uvScale));
        }

        // Side triangular fillers between pier tops (y = archSpringY, x = ±halfW / ±openHalfW) and top corners (y = yTop, x = ±halfW)
        var lfBotOut = new Vector3(-halfW, archSpringY, z1);
        var lfBotIn = new Vector3(-openHalfW, archSpringY, z1);
        var lfTopOut = new Vector3(-halfW, yTop, z1);
        var lbBotOut = new Vector3(-halfW, archSpringY, z0);
        var lbBotIn = new Vector3(-openHalfW, archSpringY, z0);
        var lbTopOut = new Vector3(-halfW, yTop, z0);

        AddTriangleOutward(vertices, indices, lfBotOut, lfBotIn, lfTopOut, Vector3.UnitZ,
            new(0, 0), new(uvScale, 0), new(0, uvScale));
        AddTriangleOutward(vertices, indices, lbBotIn, lbBotOut, lbTopOut, -Vector3.UnitZ,
            new(0, 0), new(uvScale, 0), new(uvScale, uvScale));
        AddQuadOutward(vertices, indices, lbBotOut, lfBotOut, lfTopOut, lbTopOut, -Vector3.UnitX,
            new(0, 0), new(depth * uvScale, 0), new(depth * uvScale, (yTop - archSpringY) * uvScale), new(0, (yTop - archSpringY) * uvScale));

        var rfBotOut = new Vector3(halfW, archSpringY, z1);
        var rfBotIn = new Vector3(openHalfW, archSpringY, z1);
        var rfTopOut = new Vector3(halfW, yTop, z1);
        var rbBotOut = new Vector3(halfW, archSpringY, z0);
        var rbBotIn = new Vector3(openHalfW, archSpringY, z0);
        var rbTopOut = new Vector3(halfW, yTop, z0);

        AddTriangleOutward(vertices, indices, rfBotIn, rfBotOut, rfTopOut, Vector3.UnitZ,
            new(0, 0), new(uvScale, 0), new(uvScale, uvScale));
        AddTriangleOutward(vertices, indices, rbBotOut, rbBotIn, rbTopOut, -Vector3.UnitZ,
            new(0, 0), new(uvScale, 0), new(0, uvScale));
        AddQuadOutward(vertices, indices, rfBotOut, rbBotOut, rbTopOut, rfTopOut, Vector3.UnitX,
            new(0, 0), new(depth * uvScale, 0), new(depth * uvScale, (yTop - archSpringY) * uvScale), new(0, (yTop - archSpringY) * uvScale));
    }

    private static void AppendStairsStraight(
        float x0, float x1, float y0, float y1, float z0, float z1,
        int steps, float uvScale, List<FLVER.Vertex> vertices, List<int> indices)
    {
        float w = x1 - x0;
        float h = y1 - y0;
        float d = z1 - z0;
        float stepD = d / steps;
        float stepH = h / steps;

        AddQuadOutward(vertices, indices,
            new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1),
            -Vector3.UnitY, new(0, 0), new(w * uvScale, 0), new(w * uvScale, d * uvScale), new(0, d * uvScale));
        AddQuadOutward(vertices, indices,
            new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1),
            Vector3.UnitZ, new(0, h * uvScale), new(w * uvScale, h * uvScale), new(w * uvScale, 0), new(0, 0));

        for (int i = 0; i < steps; i++)
        {
            float sz0 = z0 + i * stepD;
            float sz1 = sz0 + stepD;
            float syBottom = y0 + i * stepH;
            float syTop = y0 + (i + 1) * stepH;

            AddQuadOutward(vertices, indices,
                new(x0, syBottom, sz0), new(x1, syBottom, sz0), new(x1, syTop, sz0), new(x0, syTop, sz0),
                -Vector3.UnitZ, new(0, stepH * uvScale), new(w * uvScale, stepH * uvScale), new(w * uvScale, 0), new(0, 0));
            AddQuadOutward(vertices, indices,
                new(x0, syTop, sz0), new(x1, syTop, sz0), new(x1, syTop, sz1), new(x0, syTop, sz1),
                Vector3.UnitY, new(0, 0), new(w * uvScale, 0), new(w * uvScale, stepD * uvScale), new(0, stepD * uvScale));

            AddQuadOutward(vertices, indices,
                new(x0, y0, sz1), new(x0, y0, sz0), new(x0, syTop, sz0), new(x0, syTop, sz1),
                -Vector3.UnitX, new(0, (syTop - y0) * uvScale), new(stepD * uvScale, (syTop - y0) * uvScale),
                new(stepD * uvScale, 0), new(0, 0));
            AddQuadOutward(vertices, indices,
                new(x1, y0, sz0), new(x1, y0, sz1), new(x1, syTop, sz1), new(x1, syTop, sz0),
                Vector3.UnitX, new(0, (syTop - y0) * uvScale), new(stepD * uvScale, (syTop - y0) * uvScale),
                new(stepD * uvScale, 0), new(0, 0));
        }
    }

    private static void AppendStairsSpiral(
        float y0, float y1, int steps, float rIn, float rOut, float sweepDegrees,
        bool includeCenterPillar, float uvScale, List<FLVER.Vertex> vertices, List<int> indices)
    {
        float h = y1 - y0;
        float stepH = h / steps;
        float totalRad = sweepDegrees * (MathF.PI / 180.0f);
        float stepRad = totalRad / steps;

        if (includeCenterPillar && rIn > 0.15f)
        {
            AppendCylinder(rIn, rIn, y0, y1, 12, uvScale, vertices, indices);
        }

        for (int i = 0; i < steps; i++)
        {
            float a0 = i * stepRad;
            float a1 = (i + 1) * stepRad;
            float am = (a0 + a1) * 0.5f;

            float syTop = y0 + (i + 1) * stepH;
            float syBot = y0 + i * stepH;

            var pInBot0 = new Vector3(MathF.Cos(a0) * rIn, syBot, MathF.Sin(a0) * rIn);
            var pOutBot0 = new Vector3(MathF.Cos(a0) * rOut, syBot, MathF.Sin(a0) * rOut);
            var pInBot1 = new Vector3(MathF.Cos(a1) * rIn, syBot, MathF.Sin(a1) * rIn);
            var pOutBot1 = new Vector3(MathF.Cos(a1) * rOut, syBot, MathF.Sin(a1) * rOut);

            var pInTop0 = new Vector3(pInBot0.X, syTop, pInBot0.Z);
            var pOutTop0 = new Vector3(pOutBot0.X, syTop, pOutBot0.Z);
            var pInTop1 = new Vector3(pInBot1.X, syTop, pInBot1.Z);
            var pOutTop1 = new Vector3(pOutBot1.X, syTop, pOutBot1.Z);

            // Top tread
            AddQuadOutward(vertices, indices, pInTop0, pOutTop0, pOutTop1, pInTop1, Vector3.UnitY,
                new(0, 0), new((rOut - rIn) * uvScale, 0),
                new((rOut - rIn) * uvScale, rOut * stepRad * uvScale), new(0, rOut * stepRad * uvScale));

            // Underside
            AddQuadOutward(vertices, indices, pOutBot0, pInBot0, pInBot1, pOutBot1, -Vector3.UnitY,
                new(0, 0), new((rOut - rIn) * uvScale, 0),
                new((rOut - rIn) * uvScale, rOut * stepRad * uvScale), new(0, rOut * stepRad * uvScale));

            // Riser (angle a0 side)
            var riserN0 = Vector3.Normalize(new Vector3(MathF.Sin(a0), 0, -MathF.Cos(a0)));
            AddQuadOutward(vertices, indices, pInBot0, pOutBot0, pOutTop0, pInTop0, riserN0,
                new(0, stepH * uvScale), new((rOut - rIn) * uvScale, stepH * uvScale),
                new((rOut - rIn) * uvScale, 0), new(0, 0));

            // Back (angle a1 side)
            var backN1 = Vector3.Normalize(new Vector3(-MathF.Sin(a1), 0, MathF.Cos(a1)));
            AddQuadOutward(vertices, indices, pOutBot1, pInBot1, pInTop1, pOutTop1, backN1,
                new(0, stepH * uvScale), new((rOut - rIn) * uvScale, stepH * uvScale),
                new((rOut - rIn) * uvScale, 0), new(0, 0));

            // Outer arc
            var outN = Vector3.Normalize(new Vector3(MathF.Cos(am), 0, MathF.Sin(am)));
            AddQuadOutward(vertices, indices, pOutBot0, pOutBot1, pOutTop1, pOutTop0, outN,
                new(0, stepH * uvScale), new(rOut * stepRad * uvScale, stepH * uvScale),
                new(rOut * stepRad * uvScale, 0), new(0, 0));

            // Inner arc
            var inN = -outN;
            AddQuadOutward(vertices, indices, pInBot1, pInBot0, pInTop0, pInTop1, inN,
                new(0, stepH * uvScale), new(rIn * stepRad * uvScale, stepH * uvScale),
                new(rIn * stepRad * uvScale, 0), new(0, 0));
        }
    }

    private static void AppendTerrainPatch(
        ERCustomShapeSpec spec, float width, float depth, float uvScale,
        List<FLVER.Vertex> vertices, List<int> indices)
    {
        int segX = Math.Clamp(spec.TerrainSegmentsX, 4, 128);
        int segZ = Math.Clamp(spec.TerrainSegmentsZ, 4, 128);
        float halfW = width * 0.5f;
        float halfD = depth * 0.5f;

        var heights = new float[segX + 1, segZ + 1];

        // 1. Procedural multi-octave heightfield
        for (int ix = 0; ix <= segX; ix++)
        {
            float fx = (float)ix / segX;
            float wx = -halfW + fx * width;

            for (int iz = 0; iz <= segZ; iz++)
            {
                float fz = (float)iz / segZ;
                float wz = -halfD + fz * depth;

                float h = spec.NoiseAmplitude != 0.0f
                    ? SampleFbm(wx * spec.NoiseFrequency, wz * spec.NoiseFrequency,
                        Math.Clamp(spec.NoiseOctaves, 1, 6), spec.NoiseSeed) * spec.NoiseAmplitude
                    : 0.0f;

                if (spec.EdgeFalloff > 0.001f)
                {
                    float dx = MathF.Abs(fx - 0.5f) * 2.0f;
                    float dz = MathF.Abs(fz - 0.5f) * 2.0f;
                    float edgeDist = MathF.Max(dx, dz);
                    float falloffStart = Math.Clamp(1.0f - spec.EdgeFalloff, 0.0f, 0.98f);
                    if (edgeDist > falloffStart)
                    {
                        float t = Math.Clamp((edgeDist - falloffStart) / MathF.Max(1.0f - falloffStart, 1e-4f), 0.0f, 1.0f);
                        float smooth = 1.0f - (t * t * (3.0f - 2.0f * t));
                        h *= smooth;
                    }
                }

                heights[ix, iz] = h;
            }
        }

        // 2. Apply interactive elevation brush strokes
        if (spec.BrushStrokes != null && spec.BrushStrokes.Count > 0)
        {
            foreach (var stroke in spec.BrushStrokes)
            {
                ApplyTerrainBrushStroke(heights, segX, segZ, width, depth, stroke);
            }
        }

        float baseOffsetY = spec.AnchorTopAtOrigin ? -ComputeMaxHeight(heights) : 0.0f;

        // 3. Emit top surface grid with smooth finite-difference normals
        float dxStep = width / segX;
        float dzStep = depth / segZ;
        int gridBaseVertex = vertices.Count;

        for (int iz = 0; iz <= segZ; iz++)
        {
            float wz = -halfD + iz * dzStep;
            for (int ix = 0; ix <= segX; ix++)
            {
                float wx = -halfW + ix * dxStep;
                float wy = baseOffsetY + heights[ix, iz];

                float hL = heights[Math.Max(0, ix - 1), iz];
                float hR = heights[Math.Min(segX, ix + 1), iz];
                float hD = heights[ix, Math.Max(0, iz - 1)];
                float hU = heights[ix, Math.Min(segZ, iz + 1)];

                float stepX = (ix == 0 || ix == segX) ? dxStep : dxStep * 2.0f;
                float stepZ = (iz == 0 || iz == segZ) ? dzStep : dzStep * 2.0f;
                var normal = Vector3.Normalize(new Vector3((hL - hR) / stepX, 1.0f, (hD - hU) / stepZ));

                var tangent = Vector3.Normalize(new Vector3(1.0f, (hR - hL) / stepX, 0.0f));
                tangent = Vector3.Normalize(tangent - Vector3.Dot(tangent, normal) * normal);

                vertices.Add(MakeVertex(
                    new Vector3(wx, wy, wz),
                    normal,
                    new Vector4(tangent, 1.0f),
                    new FLVER.VertexColor(255, 255, 255, 255),
                    new Vector2((wx + halfW) * uvScale, (wz + halfD) * uvScale)));
            }
        }

        int stride = segX + 1;
        for (int iz = 0; iz < segZ; iz++)
        {
            for (int ix = 0; ix < segX; ix++)
            {
                int i00 = gridBaseVertex + iz * stride + ix;
                int i10 = i00 + 1;
                int i01 = i00 + stride;
                int i11 = i01 + 1;

                // Top-facing LH CCW winding: (i01, i11, i10) and (i01, i10, i00)
                AddGridTriangleOutward(vertices, indices, i01, i11, i10, Vector3.UnitY);
                AddGridTriangleOutward(vertices, indices, i01, i10, i00, Vector3.UnitY);
            }
        }

        // 4. Optional watertight skirt & bottom cap
        if (spec.TerrainThickness > 0.05f)
        {
            float minY = baseOffsetY + ComputeMinHeight(heights) - spec.TerrainThickness;

            // Bottom cap (-Y)
            AddQuadOutward(vertices, indices,
                new(-halfW, minY, -halfD), new(halfW, minY, -halfD), new(halfW, minY, halfD), new(-halfW, minY, halfD),
                -Vector3.UnitY, new(0, 0), new(width * uvScale, 0), new(width * uvScale, depth * uvScale), new(0, depth * uvScale));

            // Front (+Z, iz = segZ) & Back (-Z, iz = 0) skirts
            for (int ix = 0; ix < segX; ix++)
            {
                float xA = -halfW + ix * dxStep;
                float xB = xA + dxStep;

                float yFrontA = baseOffsetY + heights[ix, segZ];
                float yFrontB = baseOffsetY + heights[ix + 1, segZ];
                AddQuadOutward(vertices, indices,
                    new(xA, minY, halfD), new(xB, minY, halfD), new(xB, yFrontB, halfD), new(xA, yFrontA, halfD),
                    Vector3.UnitZ, new(0, uvScale), new(dxStep * uvScale, uvScale), new(dxStep * uvScale, 0), new(0, 0));

                float yBackA = baseOffsetY + heights[ix, 0];
                float yBackB = baseOffsetY + heights[ix + 1, 0];
                AddQuadOutward(vertices, indices,
                    new(xB, minY, -halfD), new(xA, minY, -halfD), new(xA, yBackA, -halfD), new(xB, yBackB, -halfD),
                    -Vector3.UnitZ, new(0, uvScale), new(dxStep * uvScale, uvScale), new(dxStep * uvScale, 0), new(0, 0));
            }

            // Left (-X, ix = 0) & Right (+X, ix = segX) skirts
            for (int iz = 0; iz < segZ; iz++)
            {
                float zA = -halfD + iz * dzStep;
                float zB = zA + dzStep;

                float yLeftA = baseOffsetY + heights[0, iz];
                float yLeftB = baseOffsetY + heights[0, iz + 1];
                AddQuadOutward(vertices, indices,
                    new(-halfW, minY, zA), new(-halfW, minY, zB), new(-halfW, yLeftB, zB), new(-halfW, yLeftA, zA),
                    -Vector3.UnitX, new(0, uvScale), new(dzStep * uvScale, uvScale), new(dzStep * uvScale, 0), new(0, 0));

                float yRightA = baseOffsetY + heights[segX, iz];
                float yRightB = baseOffsetY + heights[segX, iz + 1];
                AddQuadOutward(vertices, indices,
                    new(halfW, minY, zB), new(halfW, minY, zA), new(halfW, yRightA, zA), new(halfW, yRightB, zB),
                    Vector3.UnitX, new(0, uvScale), new(dzStep * uvScale, uvScale), new(dzStep * uvScale, 0), new(0, 0));
            }
        }
    }

    private static void ApplyTerrainBrushStroke(
        float[,] heights, int segX, int segZ, float width, float depth, ERTerrainBrushStroke stroke)
    {
        if (stroke == null || stroke.Radius <= 1e-4f)
            return;

        float halfW = width * 0.5f;
        float halfD = depth * 0.5f;
        float radiusSq = stroke.Radius * stroke.Radius;
        float[,] snapshot = stroke.Mode == ERTerrainBrushMode.Smooth ? (float[,])heights.Clone() : null;

        for (int ix = 0; ix <= segX; ix++)
        {
            float wx = -halfW + (float)ix / segX * width;
            float dx = wx - stroke.CenterXZ.X;

            for (int iz = 0; iz <= segZ; iz++)
            {
                float wz = -halfD + (float)iz / segZ * depth;
                float dz = wz - stroke.CenterXZ.Y;
                float distSq = dx * dx + dz * dz;
                if (distSq >= radiusSq)
                    continue;

                float t = 1.0f - MathF.Sqrt(distSq) / stroke.Radius;
                float weight = t * t * (3.0f - 2.0f * t);

                switch (stroke.Mode)
                {
                    case ERTerrainBrushMode.Raise:
                        heights[ix, iz] += stroke.Strength * weight;
                        break;
                    case ERTerrainBrushMode.Lower:
                        heights[ix, iz] -= stroke.Strength * weight;
                        break;
                    case ERTerrainBrushMode.Flatten:
                        heights[ix, iz] = heights[ix, iz] + (stroke.TargetHeight - heights[ix, iz]) * Math.Clamp(weight * MathF.Min(stroke.Strength, 1.0f), 0.0f, 1.0f);
                        break;
                    case ERTerrainBrushMode.Smooth when snapshot != null:
                        float sum = 0.0f;
                        int count = 0;
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            for (int oz = -1; oz <= 1; oz++)
                            {
                                int sx = Math.Clamp(ix + ox, 0, segX);
                                int sz = Math.Clamp(iz + oz, 0, segZ);
                                sum += snapshot[sx, sz];
                                count++;
                            }
                        }
                        float avg = sum / count;
                        heights[ix, iz] = snapshot[ix, iz] + (avg - snapshot[ix, iz]) * Math.Clamp(weight * MathF.Min(stroke.Strength, 1.0f), 0.0f, 1.0f);
                        break;
                }
            }
        }
    }

    private static float SampleFbm(float x, float z, int octaves, int seed)
    {
        float sum = 0.0f;
        float amp = 1.0f;
        float freq = 1.0f;
        float norm = 0.0f;

        for (int o = 0; o < octaves; o++)
        {
            sum += ValueNoise2D(x * freq, z * freq, seed + o * 1013) * amp;
            norm += amp;
            amp *= 0.5f;
            freq *= 2.0f;
        }

        return norm > 0.0f ? (sum / norm) * 2.0f - 1.0f : 0.0f;
    }

    private static float ValueNoise2D(float x, float z, int seed)
    {
        int xi = (int)MathF.Floor(x);
        int zi = (int)MathF.Floor(z);
        float tx = x - xi;
        float tz = z - zi;
        tx = tx * tx * (3.0f - 2.0f * tx);
        tz = tz * tz * (3.0f - 2.0f * tz);

        float v00 = Hash2D(xi, zi, seed);
        float v10 = Hash2D(xi + 1, zi, seed);
        float v01 = Hash2D(xi, zi + 1, seed);
        float v11 = Hash2D(xi + 1, zi + 1, seed);

        float a = v00 + (v10 - v00) * tx;
        float b = v01 + (v11 - v01) * tx;
        return a + (b - a) * tz;
    }

    private static float Hash2D(int x, int z, int seed)
    {
        unchecked
        {
            uint h = (uint)seed;
            h ^= (uint)x * 374761393u;
            h = (h << 13) | (h >> 19);
            h ^= (uint)z * 668265263u;
            h *= 1274126177u;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) / 16777215.0f;
        }
    }

    private static float ComputeMinHeight(float[,] heights)
    {
        float min = float.MaxValue;
        foreach (float h in heights)
            if (h < min) min = h;
        return min;
    }

    private static float ComputeMaxHeight(float[,] heights)
    {
        float max = float.MinValue;
        foreach (float h in heights)
            if (h > max) max = h;
        return max;
    }

    private static void AddGridTriangleOutward(
        List<FLVER.Vertex> vertices, List<int> indices, int iA, int iB, int iC, Vector3 expectedNormal)
    {
        var a = vertices[iA].Position;
        var b = vertices[iB].Position;
        var c = vertices[iC].Position;
        var lhCross = Vector3.Cross(c - a, b - a);
        if (Vector3.Dot(lhCross, expectedNormal) >= 0.0f)
        {
            indices.Add(iA);
            indices.Add(iB);
            indices.Add(iC);
        }
        else
        {
            indices.Add(iA);
            indices.Add(iC);
            indices.Add(iB);
        }
    }

    private static void AddQuadOutward(
        List<FLVER.Vertex> vertices,
        List<int> indices,
        Vector3 a, Vector3 b, Vector3 c, Vector3 d,
        Vector3 outwardNormal,
        Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD)
    {
        AddTriangleOutward(vertices, indices, a, b, c, outwardNormal, uvA, uvB, uvC);
        AddTriangleOutward(vertices, indices, a, c, d, outwardNormal, uvA, uvC, uvD);
    }

    private static void AddTriangleOutward(
        List<FLVER.Vertex> vertices,
        List<int> indices,
        Vector3 a, Vector3 b, Vector3 c,
        Vector3 outwardNormal,
        Vector2 uvA, Vector2 uvB, Vector2 uvC)
    {
        var n = Vector3.Normalize(outwardNormal);
        var tangentDir = Vector3.Normalize(b - a);
        if (!float.IsFinite(tangentDir.X) || tangentDir.LengthSquared() < 1e-6f)
            tangentDir = MathF.Abs(n.Y) < 0.9f ? Vector3.Normalize(Vector3.Cross(n, Vector3.UnitY)) : Vector3.UnitX;
        else
            tangentDir = Vector3.Normalize(tangentDir - Vector3.Dot(tangentDir, n) * n);

        var tangent = new Vector4(tangentDir, 1.0f);
        var color = new FLVER.VertexColor(255, 255, 255, 255);

        int idxA = vertices.Count;
        vertices.Add(MakeVertex(a, n, tangent, color, uvA));
        int idxB = vertices.Count;
        vertices.Add(MakeVertex(b, n, tangent, color, uvB));
        int idxC = vertices.Count;
        vertices.Add(MakeVertex(c, n, tangent, color, uvC));

        // Outward LH CCW: Dot(Cross(c - a, b - a), n) >= 0
        var lhCross = Vector3.Cross(c - a, b - a);
        if (Vector3.Dot(lhCross, n) >= 0.0f)
        {
            indices.Add(idxA);
            indices.Add(idxB);
            indices.Add(idxC);
        }
        else
        {
            indices.Add(idxA);
            indices.Add(idxC);
            indices.Add(idxB);
        }
    }

    private static FLVER.Vertex MakeVertex(Vector3 pos, Vector3 normal, Vector4 tangent, FLVER.VertexColor color, Vector2 uv)
    {
        var v = new FLVER.Vertex(1, 1, 1)
        {
            Position = pos,
            Normal = normal,
            NormalW = 0
        };
        v.UVs.Add(new Vector3(uv.X, uv.Y, 0.0f));
        v.Tangents.Add(tangent);
        v.Colors.Add(color);
        return v;
    }

    private static void ComputeBounds(IReadOnlyList<FLVER.Vertex> vertices, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);

        foreach (var v in vertices)
        {
            min = Vector3.Min(min, v.Position);
            max = Vector3.Max(max, v.Position);
        }

        if (vertices.Count == 0)
        {
            min = Vector3.Zero;
            max = Vector3.Zero;
        }
    }
}
