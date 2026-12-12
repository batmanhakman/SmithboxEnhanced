using Havok;
using Havok.Files;
using Havok.Formats.Tagfile;
using Havok.hk2018;
using Havok.hk2018.Builders;
using Havok.Shared;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Editors.HavokEditor;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed class ERCollisionBuildResult
{
    public bool Success { get; set; }
    public string CollisionModelName { get; set; } = "";
    public string HiFileName { get; set; } = "";
    public string LoFileName { get; set; } = "";
    public string CollisionPartName { get; set; } = "";
    public int ExtractedTriangles { get; set; }
    public int ExtractedVertices { get; set; }
    public int StrippedDegenerates { get; set; }
    public string Error { get; set; }
    public ERCollisionValidationReport HiValidation { get; set; }
    public ERCollisionValidationReport LoValidation { get; set; }
}

public sealed class ERScaledCollisionBakeResult
{
    public bool Success { get; set; }
    public int BakedParts { get; set; }
    public int ClonedSharedModels { get; set; }
    public List<string> BakedFileNames { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<ERCollisionValidationReport> ValidationReports { get; } = new();
    public string Error { get; set; }
}

/// <summary>
/// Elden Ring geometry extractor, standalone Havok 2018 (hknp / TAG0) collision builder,
/// .geomhkxbnd.dcx asset collision packer, and MSBE Collision registration pipeline (M1.6, M1.7, M1.8).
/// </summary>
public static class ERHavokCollisionBuilder
{
    public static ModelCollisionGeometry ExtractFromFlver2(
        FLVER2 flver,
        Matrix4x4 worldTransform,
        uint defaultMaterialId = ERWorldCreatorConstants.DefaultWalkableMaterialId,
        bool flipWinding = true,
        bool weldVertices = true,
        float weldTolerance = 0.0001f)
    {
        return ModelCollisionExtractor.ExtractFromFlver(
            flver,
            CreateExtractionOptions(worldTransform, defaultMaterialId, flipWinding, weldVertices, weldTolerance));
    }

    public static ModelCollisionGeometry ExtractFromMultiPart(
        IReadOnlyList<ModelPartSource> parts,
        uint defaultMaterialId = ERWorldCreatorConstants.DefaultWalkableMaterialId,
        bool flipWinding = true,
        bool weldVertices = true,
        float weldTolerance = 0.0001f)
    {
        return ModelCollisionExtractor.ExtractFromParts(
            parts,
            CreateExtractionOptions(Matrix4x4.Identity, defaultMaterialId, flipWinding, weldVertices, weldTolerance));
    }

    private static ModelCollisionExtractionOptions CreateExtractionOptions(
        Matrix4x4 transform,
        uint defaultMaterialId,
        bool flipWinding,
        bool weldVertices,
        float weldTolerance)
    {
        return new ModelCollisionExtractionOptions
        {
            ApplyNodeTransforms = true,
            ObjectTransform = transform,
            WeldVertices = weldVertices,
            WeldTolerance = weldTolerance,
            WeldAcrossMaterials = true,
            RemoveDegenerateTriangles = true,
            DegenerateAreaEpsilon = ERHavokCollisionValidator.DefaultDegenerateAreaEpsilon,
            RemoveInvalidGeometry = true,
            FlipWinding = flipWinding,
            DefaultMaterialId = defaultMaterialId,
            ColorNormalIsNode = true
        };
    }

    /// <summary>
    /// Builds a standalone Elden Ring Havok 2018 (hknp) TAG0 document with fsnpCustomParamCompressedMeshShape
    /// (inline TYPE section when <paramref name="compendium"/> is null, or TCRF when supplied).
    /// </summary>
    public static HavokDocument BuildStandaloneErDocument(
        IReadOnlyList<Vector3> vertices,
        IReadOnlyList<int> indices,
        IReadOnlyList<uint> triangleMaterials,
        string bodyName,
        uint defaultMaterialId = ERWorldCreatorConstants.DefaultWalkableMaterialId,
        HavokCompendium compendium = null)
    {
        var shape = CollisionShapeBuilder.BuildCompressedMeshShape(
            vertices,
            indices,
            triangleMaterials,
            defaultMaterialId);

        var root = BuildRootContainer(shape, bodyName);

        var serializer = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018);
        if (compendium != null)
            serializer.LoadCompendium(compendium);

        var rawTagfile = serializer.Write(root);
        return HavokFile.Read(rawTagfile, HavokProfile.ER, compendium);
    }

    public static (HavokDocument HiDoc, HavokDocument LoDoc) BuildHiAndLoDocuments(
        ModelCollisionGeometry geometry,
        string mapId,
        string id6,
        uint defaultMaterialId = ERWorldCreatorConstants.DefaultWalkableMaterialId,
        HavokCompendium hiCompendium = null,
        HavokCompendium loCompendium = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);

        var hiBody = $"h{id6}";
        var loBody = $"l{id6}";

        var hi = BuildStandaloneErDocument(geometry.Vertices, geometry.Indices, geometry.TriangleMaterials, hiBody, defaultMaterialId, hiCompendium);
        var lo = BuildStandaloneErDocument(geometry.Vertices, geometry.Indices, geometry.TriangleMaterials, loBody, defaultMaterialId, loCompendium);
        return (hi, lo);
    }

    public static hkRootLevelContainer BuildRootContainer(hknpShape shape, string bodyName)
    {
        ArgumentNullException.ThrowIfNull(shape);

        var material = BuildDefaultErMaterial();
        var bodyCinfo = BuildDefaultErBodyCinfo(bodyName, shape);

        var physicsSystemData = new hknpPhysicsSystemData
        {
            m_name = "Default Physics System Data",
            m_materials = [material],
            m_motionProperties = new List<hknpMotionProperties>(),
            m_bodyCinfos = [bodyCinfo],
            m_constraintCinfos = new List<hknpConstraintCinfo>(),
            m_microStepMultiplier = 1
        };

        var physicsSceneData = new hknpPhysicsSceneData
        {
            m_systemDatas = [physicsSystemData],
            m_worldCinfo = null
        };

        return new hkRootLevelContainer
        {
            m_namedVariants =
            [
                new hkRootLevelContainer.NamedVariant
                {
                    m_name = "Physics Scene Data",
                    m_className = "hknpPhysicsSceneData",
                    m_variant = physicsSceneData
                }
            ]
        };
    }

    public static hknpMaterial BuildDefaultErMaterial()
    {
        return new hknpMaterial
        {
            m_name = "",
            m_isExclusive = 0,
            m_flags = 0,
            m_triggerType = hknpMaterial.TriggerType.TRIGGER_TYPE_NONE,
            m_triggerManifoldTolerance = new hkUFloat8 { m_value = 255 },
            m_dynamicFriction = 0.5f,
            m_staticFriction = 0.5f,
            m_restitution = 0.4f,
            m_frictionCombinePolicy = hknpMaterial.CombinePolicy.COMBINE_MIN,
            m_restitutionCombinePolicy = hknpMaterial.CombinePolicy.COMBINE_MAX,
            m_weldingTolerance = 0.05f,
            m_maxContactImpulse = 3.40282E+38F,
            m_fractionOfClippedImpulseToApply = 1f,
            m_massChangerCategory = hknpMaterial.MassChangerCategory.MASS_CHANGER_IGNORE,
            m_massChangerHeavyObjectFactor = 1f,
            m_softContactForceFactor = 0f,
            m_softContactDampFactor = 0f,
            m_softContactSeparationVelocity = new hkUFloat8 { m_value = 0 },
            m_surfaceVelocity = null,
            m_disablingCollisionsBetweenCvxCvxDynamicObjectsDistance = 5f,
            m_userData = 0
        };
    }

    public static hknpPhysicsSystemData.bodyCinfoWithAttachment BuildDefaultErBodyCinfo(string bodyName, hknpShape shape)
    {
        return new hknpPhysicsSystemData.bodyCinfoWithAttachment
        {
            m_shape = shape,
            m_flags = 1,
            m_collisionCntrl = 0,
            m_collisionFilterInfo = 0,
            m_materialId = 0,
            m_qualityId = 0,
            m_name = bodyName ?? "",
            m_userData = 0,
            m_motionType = 0,
            m_position = new Vector4(0f, 0f, 0f, 1f),
            m_orientation = Quaternion.Identity,
            m_linearVelocity = Vector4.Zero,
            m_angularVelocity = Vector4.Zero,
            m_mass = -1f,
            m_massDistribution = null,
            m_dragProperties = null,
            m_motionPropertiesId = 0xFFFF,
            m_desiredBodyId = new hknpBodyId { m_serialAndIndex = 0x00FFFFFF },
            m_motionId = 0x7FFFFFFF,
            m_collisionLookAheadDistance = 0f,
            m_localFrame = null,
            m_activationPriority = 0,
            m_attachedBody = -1
        };
    }

    public static byte[] PackAssetGeomHkxBnd(string aegId, HavokDocument doc, string suffix)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var upper = aegId.Trim().ToUpperInvariant();
        var group = upper.Length >= 6 ? upper.Substring(0, 6) : upper;
        var rawHkx = HavokFile.Write(doc);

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
            300,
            $@"N:\GR\data\INTERROOT_win64\asset\aeg\{group}\{upper}\hkx_{suffix.ToUpperInvariant()}\{upper}_{suffix.ToUpperInvariant()}.hkx",
            rawHkx)
        {
            CompressionType = DCX.Type.None
        });

        return binder.Write();
    }

    public static MSBE.Part.Collision BuildErCollisionPart(
        string partName,
        string modelName,
        string mapId,
        Vector3 position,
        Vector3 rotation,
        byte hitFilterId = ERWorldCreatorConstants.DefaultSolidHitFilterId,
        int locationTextId = -1,
        uint[] customDrawGroups = null,
        uint[] customDispGroups = null)
    {
        var part = new MSBE.Part.Collision
        {
            Name = partName,
            ModelName = modelName,
            SibPath = "",
            Position = position,
            Rotation = rotation,
            Scale = Vector3.One,
            MapStudioLayer = uint.MaxValue,
            EntityID = 0,
            InstanceID = -1,
            isUsePartsDrawParamID = 0,
            PartsDrawParamID = 0,
            IsDirLightShadowSrc = 1,
            IsShadowDest = 1,
            UnkE3C = -1,
            HitFilterID = hitFilterId,
            OutdoorIndoorType = 255,
            EasyOcclusionID = 0,
            PlayerLightScale = -1f,
            LocationTextID = locationTextId,
            UnkT1C = -1,
            PlayRegionID = 0,
            LegacyPlayRegionID = -1,
            OpenChrActivateThreshold = -1,
            DisplayDataStruct = new MSBE.Part.DisplayDataStruct { UnkC4 = -1 },
            DisplayGroupStruct = new MSBE.Part.DisplayGroupStruct { Condition = 1, Unk26 = -1 },
            GparamConfigStruct = new MSBE.Part.GparamConfigStruct { LightSetID = -1, FogParamID = -1 },
            SceneGparamConfigStruct = new MSBE.Part.SceneGparamConfigStruct(),
            UnkStruct8 = new MSBE.Part.UnkStruct8(),
            TileLoadConfig = new MSBE.Part.TileLoadConfig { TileLoadConfig_Unk0C = -1, CullingHeightBehavior = -1 },
            UnkStruct11 = new MSBE.Part.UnkStruct11()
        };

        ERWorldCreatorConstants.ApplyDisplayDataMasks(part.DisplayDataStruct, customDispGroups, customDrawGroups);

        part.TileLoadConfig.MapID[0] = 0xFF;
        part.TileLoadConfig.MapID[1] = 0xFF;
        part.TileLoadConfig.MapID[2] = 0xFF;
        part.TileLoadConfig.MapID[3] = 0xFF;

        return part;
    }

    public static string ResolvePartModelName(MsbEntity entity)
    {
        if (entity == null)
            return null;

        var propName = entity.GetPartModelName();
        return !string.IsNullOrEmpty(propName) ? propName : entity.ModelName;
    }

    public static ERCollisionBuildResult BuildAndRegisterForParts(
        MapEditorView view,
        MapContainer map,
        IReadOnlyList<MsbEntity> sourceParts,
        string requestedId6 = null,
        uint materialId = ERWorldCreatorConstants.DefaultWalkableMaterialId,
        byte hitFilterId = ERWorldCreatorConstants.DefaultSolidHitFilterId,
        bool buildHi = true,
        bool buildLo = true,
        bool registerInMsb = true,
        bool flipWinding = true)
    {
        var result = new ERCollisionBuildResult();

        if (view?.Project == null || map == null)
        {
            result.Error = "No active Elden Ring project or map loaded.";
            return result;
        }

        if (sourceParts == null || sourceParts.Count == 0)
        {
            result.Error = "Select at least one MapPiece or Asset entity to bake collision from.";
            return result;
        }

        var project = view.Project;
        if (project.Descriptor.ProjectType is not ProjectType.ER)
        {
            result.Error = "ER Collision Builder only supports Elden Ring projects.";
            return result;
        }

        try
        {
            var anchor = sourceParts[0];
            var anchorScale = anchor.GetPropertyValue("Scale") is Vector3 s ? s : Vector3.One;
            static float Inv(float v) => MathF.Abs(v) > 1e-6f ? 1f / v : 1f;
            var anchorUnscaledWorld = Matrix4x4.CreateScale(Inv(anchorScale.X), Inv(anchorScale.Y), Inv(anchorScale.Z)) * anchor.GetWorldMatrix();
            var toAnchor = Matrix4x4.Invert(anchorUnscaledWorld, out var inv) ? inv : Matrix4x4.Identity;

            var parts = new List<ModelPartSource>();
            var failures = new List<string>();

            foreach (var entity in sourceParts)
            {
                var modelName = ResolvePartModelName(entity);
                if (string.IsNullOrEmpty(modelName))
                {
                    failures.Add($"{entity.Name}: empty ModelName");
                    continue;
                }

                var flver = ReadEntityFlver2(project, entity, out var readFailure);
                if (flver == null)
                {
                    failures.Add($"{entity.Name} ({modelName}): {readFailure}");
                    continue;
                }

                Matrix4x4 sourceTransform = ReferenceEquals(entity, anchor)
                    ? Matrix4x4.CreateScale(anchorScale)
                    : entity.GetWorldMatrix() * toAnchor;

                parts.Add(new ModelPartSource
                {
                    Name = entity.Name ?? modelName,
                    Flver2 = flver,
                    Transform = sourceTransform
                });
            }

            if (parts.Count == 0)
            {
                result.Error = failures.Count > 0
                    ? $"No readable FLVER2 model found: {string.Join(" | ", failures)}"
                    : "None of the selected parts had a readable FLVER2 model.";
                return result;
            }

            var geometry = ExtractFromMultiPart(parts, materialId, flipWinding);
            result.ExtractedVertices = geometry.Vertices.Count;
            result.ExtractedTriangles = geometry.TriangleCount;
            result.StrippedDegenerates = geometry.Stats.DegenerateTrianglesCount;

            if (geometry.TriangleCount == 0 || geometry.Vertices.Count == 0)
            {
                result.Error = "Geometry extraction produced 0 valid non-degenerate triangles.";
                return result;
            }

            var id6 = NormalizeOrAllocateCollisionId6(view, map, requestedId6);
            var colModelName = $"h{id6}";
            var bank = view.HavokCollisionBank;

            if (buildHi)
            {
                var hiName = $"h{map.Name.Substring(1)}_{id6}.hkx.dcx";
                var hiDoc = BuildStandaloneErDocument(geometry.Vertices, geometry.Indices, geometry.TriangleMaterials, $"h{id6}", materialId);
                var hiReport = ERHavokCollisionValidator.ValidateDocument(hiDoc, hiName, geometry.TriangleCount);
                result.HiValidation = hiReport;
                result.HiFileName = hiName;

                if (!hiReport.IsValid)
                {
                    result.Error = $"Hi-res Havok 2018 collision validation failed: {string.Join("; ", hiReport.Errors)}";
                    return result;
                }

                bank.AddMapCollision(map.Name, "h", hiName, hiDoc);
            }

            if (buildLo)
            {
                var loName = $"l{map.Name.Substring(1)}_{id6}.hkx.dcx";
                var loDoc = BuildStandaloneErDocument(geometry.Vertices, geometry.Indices, geometry.TriangleMaterials, $"l{id6}", materialId);
                var loReport = ERHavokCollisionValidator.ValidateDocument(loDoc, loName, geometry.TriangleCount);
                result.LoValidation = loReport;
                result.LoFileName = loName;

                if (!loReport.IsValid)
                {
                    result.Error = $"Lo-res Havok 2018 collision validation failed: {string.Join("; ", loReport.Errors)}";
                    return result;
                }

                bank.AddMapCollision(map.Name, "l", loName, loDoc);
            }

            var saved = true;
            if (buildHi) saved &= bank.SaveMapCollision(map.Name, "h");
            if (buildLo) saved &= bank.SaveMapCollision(map.Name, "l");

            if (!saved)
            {
                result.Error = "Failed saving ER collision BXF4 binder(s) to project.";
                return result;
            }

            if (buildHi) RegisterCollisionBinderLocatorEntry(project, ERWorldCreatorConstants.GetCollisionBhdVfsPath(map.Name, "h"), $"h{map.Name.Substring(1)}");
            if (buildLo) RegisterCollisionBinderLocatorEntry(project, ERWorldCreatorConstants.GetCollisionBhdVfsPath(map.Name, "l"), $"l{map.Name.Substring(1)}");

            ReloadCollisionModelInViewport(project, bank, map.Name, colModelName);

            if (registerInMsb)
            {
                var anchorPos = anchor.GetPropertyValue("Position") is Vector3 p ? p : Vector3.Zero;
                var anchorRot = anchor.GetPropertyValue("Rotation") is Vector3 r ? r : Vector3.Zero;
                var colPartName = ERCustomShapeBuilder.AllocateUniquePartName(map, colModelName);
                var msbCol = BuildErCollisionPart(colPartName, colModelName, map.Name, anchorPos, anchorRot, hitFilterId);

                var colEntity = new MsbEntity(view.Universe, map, msbCol, MsbEntityType.Part)
                {
                    ModelName = colModelName
                };
                view.ViewportActionManager.ExecuteAction(
                    new EntAddAction(view, map, new List<MsbEntity> { colEntity }, map.RootObject));

                result.CollisionPartName = colPartName;
            }

            view.CollisionEditorTool?.OnCollisionCreated();
            result.CollisionModelName = colModelName;
            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"ER collision generation failed: {ex.Message}";
            Smithbox.LogError(typeof(ERHavokCollisionBuilder), result.Error, ex);
            return result;
        }
    }

    private static FLVER2 ReadEntityFlver2(ProjectEntry project, MsbEntity entity, out string failureReason)
    {
        failureReason = "";
        var model = ResolvePartModelName(entity);
        if (string.IsNullOrEmpty(model))
        {
            failureReason = "empty ModelName";
            return null;
        }

        ResourceDescriptor asset;
        string assetName;
        if (EntityHelper.IsPartMapPiece(entity))
        {
            var mapId = PathBuilder.GetAssetMapID(project, entity.MapID);
            assetName = ModelLocator.MapModelNameToAssetName(project, mapId, model);
            asset = ModelLocator.GetMapModel(project, mapId, assetName, assetName);
        }
        else
        {
            assetName = model;
            asset = ModelLocator.GetObjModel(project, model.ToLowerInvariant(), model);
        }

        var containerPath = asset.GetContainerPath(project);
        if (string.IsNullOrEmpty(containerPath))
        {
            failureReason = $"unresolved container path for '{assetName}'";
            return null;
        }

        byte[] ReadFromVfs(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            var candidates = new[] { path, path.Replace('\\', '/') };
            foreach (var candidate in candidates)
            {
                if (project.VFS.ProjectFS.FileExists(candidate))
                {
                    var data = project.VFS.ProjectFS.ReadFile(candidate);
                    if (data != null) return data.Value.ToArray();
                }

                if (project.VFS.FS.FileExists(candidate))
                {
                    var data = project.VFS.FS.ReadFile(candidate);
                    if (data != null) return data.Value.ToArray();
                }
            }

            return null;
        }

        var raw = CollisionFlverReader.FindModelBytes(ReadFromVfs, containerPath, assetName);
        if (raw == null)
        {
            failureReason = $"model '{assetName}' not found/readable in '{containerPath}'";
            return null;
        }

        return FLVER2.Read(raw);
    }

    private static string NormalizeOrAllocateCollisionId6(MapEditorView view, MapContainer map, string requestedId6)
    {
        var naming = CollisionEditorNaming.For("ER");
        if (!string.IsNullOrWhiteSpace(requestedId6))
        {
            var trimmed = requestedId6.Trim();
            if (naming.IsValid(trimmed))
                return naming.Normalize(trimmed);
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (view.HavokCollisionBank.MapCollisions.TryGetValue(map.Name, out var names))
        {
            foreach (var n in names)
            {
                if (naming.IdFromFile(n) is { } id)
                    used.Add(id);
            }
        }

        foreach (var e in map.Objects.OfType<MsbEntity>().Where(EntityHelper.IsPartCollision))
        {
            var colModel = ResolvePartModelName(e);
            if (!string.IsNullOrEmpty(colModel) && naming.IdFromModel(colModel) is { } id)
                used.Add(id);
        }

        return naming.Suggest(used);
    }

    public static void RegisterCollisionBinderLocatorEntry(ProjectEntry project, string bhdVfsPath, string stem)
    {
        if (project?.Locator?.CollisionFiles == null)
            return;

        var normalized = bhdVfsPath.StartsWith('/') ? bhdVfsPath : "/" + bhdVfsPath;
        if (project.Locator.CollisionFiles.Entries.Any(e => string.Equals(e.Path, normalized, StringComparison.OrdinalIgnoreCase)))
            return;

        var lastSlash = normalized.LastIndexOf('/');
        var entry = new FileDictionaryEntry
        {
            Archive = "",
            Path = normalized,
            Folder = lastSlash > 0 ? normalized[..lastSlash] : "",
            Filename = stem,
            Extension = "hkxbhd",
            Validated = true
        };

        project.Locator.CollisionFiles.Entries.Add(entry);
        if (project.Locator.HavokCollisionFiles != null &&
            !project.Locator.HavokCollisionFiles.Entries.Any(e => string.Equals(e.Path, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            project.Locator.HavokCollisionFiles.Entries.Add(entry);
        }
    }

    public static bool HasNonUnitScale(Vector3 scale, float tolerance = 0.001f)
    {
        return MathF.Abs(scale.X - 1f) > tolerance
            || MathF.Abs(scale.Y - 1f) > tolerance
            || MathF.Abs(scale.Z - 1f) > tolerance;
    }

    public static int CountScaledCollisionsForMap(MapContainer map)
    {
        if (map == null)
            return 0;

        int count = 0;
        foreach (var obj in map.Objects)
        {
            if (obj.WrappedObject is MSBE.Part.Collision col && HasNonUnitScale(GetEntityScale(obj, col)))
                count++;
        }

        return count;
    }

    /// <summary>
    /// Extracts triangle geometry from an existing Havok collision document, applies <paramref name="scale"/>
    /// to every vertex (reversing triangle winding if the scale determinant is negative and filtering degenerates),
    /// and rebuilds a standalone Havok 2018 (hknp / TAG0) document so Elden Ring honors the scaled bounds.
    /// </summary>
    public static HavokDocument ScaleHavokCollisionDocument(
        HavokDocument sourceDoc,
        Vector3 scale,
        string bodyName = "",
        uint defaultMaterialId = ERWorldCreatorConstants.DefaultWalkableMaterialId,
        HavokCompendium compendium = null)
    {
        ArgumentNullException.ThrowIfNull(sourceDoc);

        var submeshes = CollisionGeometry.Submeshes(sourceDoc.Objects);
        if (submeshes.Count == 0)
            throw new InvalidOperationException("Source Havok document contains no extractable collision geometry.");

        var resolvedBodyName = bodyName;
        if (string.IsNullOrEmpty(resolvedBodyName))
        {
            resolvedBodyName = sourceDoc.Objects
                .OfType<hknpPhysicsSceneData>()
                .FirstOrDefault()?.m_systemDatas?.FirstOrDefault()?
                .m_bodyCinfos?.FirstOrDefault()?.m_name ?? "";
        }

        bool flipWinding = (scale.X * scale.Y * scale.Z) < 0f;
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        var triangleMaterials = new List<uint>();

        foreach (var meshVerts in submeshes)
        {
            int triVertCount = meshVerts.Count - (meshVerts.Count % 3);
            for (int i = 0; i < triVertCount; i += 3)
            {
                var a = meshVerts[i] * scale;
                var b = meshVerts[i + 1] * scale;
                var c = meshVerts[i + 2] * scale;

                if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c))
                    continue;

                var ab = b - a;
                var ac = c - a;
                if (Vector3.Cross(ab, ac).LengthSquared() < 1e-10f)
                    continue;

                int baseIdx = vertices.Count;
                vertices.Add(a);
                if (flipWinding)
                {
                    vertices.Add(c);
                    vertices.Add(b);
                }
                else
                {
                    vertices.Add(b);
                    vertices.Add(c);
                }

                indices.Add(baseIdx);
                indices.Add(baseIdx + 1);
                indices.Add(baseIdx + 2);
                triangleMaterials.Add(defaultMaterialId);
            }
        }

        if (indices.Count == 0)
            throw new InvalidOperationException($"Scaling collision by {scale} left zero valid non-degenerate triangles.");

        return BuildStandaloneErDocument(
            vertices,
            indices,
            triangleMaterials,
            resolvedBodyName,
            defaultMaterialId,
            compendium);
    }

    /// <summary>
    /// Bakes any non-unit <see cref="MSBE.Part.Collision.Scale"/> on parts in <paramref name="map"/> directly
    /// into their high-res (<c>h*</c>) and low-res (<c>l*</c>) Havok collision meshes and resets <c>Scale</c> to
    /// <see cref="Vector3.One"/>. Parts sharing a collision model automatically clone into a newly allocated model ID.
    /// </summary>
    public static ERScaledCollisionBakeResult BakeScaledCollisionsForMap(MapEditorView view, MapContainer map)
    {
        var result = new ERScaledCollisionBakeResult();

        if (view?.Project == null || map == null)
        {
            result.Error = "No active Elden Ring project or map loaded.";
            return result;
        }

        var project = view.Project;
        if (project.Descriptor.ProjectType is not ProjectType.ER)
        {
            result.Error = "Scaled collision baking only supports Elden Ring projects.";
            return result;
        }

        var bank = view.HavokCollisionBank;
        if (bank == null)
        {
            result.Error = "HavokCollisionBank is not available.";
            return result;
        }

        var modelUsageCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var scaledTargets = new List<(Entity Entity, MSBE.Part.Collision Part, Vector3 Scale, string ModelName)>();

        foreach (var obj in map.Objects)
        {
            if (obj.WrappedObject is not MSBE.Part.Collision col)
                continue;

            var modelName = !string.IsNullOrWhiteSpace(col.ModelName) ? col.ModelName.Trim() : obj.ModelName?.Trim() ?? "";
            if (!string.IsNullOrEmpty(modelName))
                modelUsageCounts[modelName] = modelUsageCounts.GetValueOrDefault(modelName) + 1;

            var scale = GetEntityScale(obj, col);
            if (HasNonUnitScale(scale))
                scaledTargets.Add((obj, col, scale, modelName));
        }

        if (scaledTargets.Count == 0)
        {
            result.Success = true;
            return result;
        }

        if (!ERWorldCreatorConstants.TryParseMapId(map.Name, out _, out _, out _, out _))
        {
            result.Error = $"Map '{map.Name}' does not match Elden Ring map ID format (mXX_XX_XX_XX).";
            return result;
        }

        var mapSuffix = map.Name.Substring(1);
        var writtenTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bakedModelsInPlace = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modifiedColModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (entity, col, scale, origModelName) in scaledTargets)
        {
            if (!TryExtractCollisionId6(origModelName, out var origId6))
            {
                result.Warnings.Add($"Skipped collision part '{col.Name}': unrecognized model name '{origModelName}'.");
                continue;
            }

            bool needsNewModel = modelUsageCounts.GetValueOrDefault(origModelName) > 1
                              || bakedModelsInPlace.Contains(origModelName);

            string targetId6 = needsNewModel
                ? NormalizeOrAllocateCollisionId6(view, map, null)
                : origId6;

            if (!needsNewModel)
                bakedModelsInPlace.Add(origModelName);
            else
                result.ClonedSharedModels++;

            string targetColModel = $"h{targetId6}";
            bool anyTypeBaked = false;
            bool hadValidationFailure = false;

            foreach (var type in new[] { "h", "l" })
            {
                var srcFile = $"{type}{mapSuffix}_{origId6}.hkx.dcx";
                var srcDoc = bank.GetMapDocument(srcFile)
                          ?? ReadMapCollisionDocumentFromVfs(project, map.Name, type, srcFile);
                if (srcDoc == null)
                    continue;

                var targetFile = $"{type}{mapSuffix}_{targetId6}.hkx.dcx";
                var targetBodyName = $"{type}{targetId6}";

                try
                {
                    var scaledDoc = ScaleHavokCollisionDocument(srcDoc, scale, targetBodyName);
                    var submeshTris = CollisionGeometry.Submeshes(scaledDoc.Objects).Sum(m => m.Count / 3);
                    var report = ERHavokCollisionValidator.ValidateDocument(scaledDoc, targetFile, submeshTris);
                    result.ValidationReports.Add(report);

                    if (!report.IsValid)
                    {
                        result.Warnings.Add($"Validation failed for scaled collision '{targetFile}': {string.Join("; ", report.Errors)}");
                        hadValidationFailure = true;
                        break;
                    }

                    bank.AddMapCollision(map.Name, type, targetFile, scaledDoc);
                    result.BakedFileNames.Add(targetFile);
                    writtenTypes.Add(type);
                    anyTypeBaked = true;
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"Failed scaling '{srcFile}' for part '{col.Name}': {ex.Message}");
                    hadValidationFailure = true;
                    break;
                }
            }

            if (hadValidationFailure || !anyTypeBaked)
            {
                if (!hadValidationFailure)
                    result.Warnings.Add($"Skipped collision part '{col.Name}': no h*/l* Havok document found for '{origModelName}'.");
                continue;
            }

            if (needsNewModel)
            {
                col.ModelName = targetColModel;
                entity.ModelName = targetColModel;
                if (entity is MsbEntity msbEnt)
                    msbEnt.AssignDrawable();
            }

            col.Scale = Vector3.One;
            entity.SetPropertyValue("Scale", Vector3.One);
            entity.UpdateRenderModel();
            modifiedColModels.Add(targetColModel);
            map.HasUnsavedChanges = true;
            result.BakedParts++;
        }

        if (writtenTypes.Count > 0)
        {
            bool saved = true;
            foreach (var type in writtenTypes)
            {
                if (!bank.SaveMapCollision(map.Name, type))
                    saved = false;
                else
                    RegisterCollisionBinderLocatorEntry(project, ERWorldCreatorConstants.GetCollisionBhdVfsPath(map.Name, type), $"{type}{mapSuffix}");
            }

            if (!saved)
            {
                result.Error = $"Baked {result.BakedParts} collision part(s), but saving BXF4 collision binder(s) failed.";
                return result;
            }

            foreach (var colModel in modifiedColModels)
                ReloadCollisionModelInViewport(project, bank, map.Name, colModel);

            view.CollisionEditorTool?.OnCollisionCreated();
        }

        result.Success = result.BakedParts > 0 || result.Warnings.Count == 0;
        if (!result.Success && string.IsNullOrEmpty(result.Error))
            result.Error = string.Join(" | ", result.Warnings);

        return result;
    }

    private static void ReloadCollisionModelInViewport(
        ProjectEntry project,
        HavokCollisionBank bank,
        string mapName,
        string colModelName)
    {
        var assetMapId = PathBuilder.GetAssetMapID(project, mapName);
        var assetName = ModelLocator.MapModelNameToAssetName(project, assetMapId, colModelName);
        foreach (var visibleType in bank.GetVisibleCollisionTypes())
        {
            var colAsset = ModelLocator.GetMapCollisionModel(project, assetMapId, assetName, false, visibleType);
            if (colAsset.IsValid())
            {
                ResourceManager.DefaultPool.LoadAsset<HavokCollisionResource>(project, colAsset, new LoadOptions
                {
                    JobName = LOC.Get("MAP_ResourceManager_Collision_Models"),
                    Types = ResourceType.CollisionHKX,
                    AccessLevel = AccessLevel.AccessGPUOptimizedOnly,
                    OnlyNames = [colAsset.Name],
                    Reload = true
                });
            }
        }
    }

    private static Vector3 GetEntityScale(Entity entity, MSBE.Part.Collision col)
    {
        return entity.GetPropertyValue("Scale") is Vector3 s ? s : col.Scale;
    }

    private static bool TryExtractCollisionId6(string modelName, out string id6)
    {
        id6 = "";
        if (string.IsNullOrWhiteSpace(modelName))
            return false;

        var trimmed = modelName.Trim();
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (digits.Length < 6)
            return false;

        id6 = digits.Substring(digits.Length - 6);
        return true;
    }

    private static HavokDocument ReadMapCollisionDocumentFromVfs(
        ProjectEntry project,
        string mapId,
        string type,
        string leafFileName)
    {
        var bhdPath = ERWorldCreatorConstants.GetCollisionBhdVfsPath(mapId, type);
        var bdtPath = ERWorldCreatorConstants.GetCollisionBdtVfsPath(mapId, type);

        byte[] ReadVfs(string path)
        {
            if (project.VFS.ProjectFS.FileExists(path))
                return project.VFS.ProjectFS.ReadFile(path)?.ToArray();
            if (project.VFS.FS.FileExists(path))
                return project.VFS.FS.ReadFile(path)?.ToArray();
            return null;
        }

        var bhdBytes = ReadVfs(bhdPath);
        var bdtBytes = ReadVfs(bdtPath);
        if (bhdBytes == null || bdtBytes == null)
            return null;

        try
        {
            using var reader = new BXF4Reader((Memory<byte>)bhdBytes, (Memory<byte>)bdtBytes);
            var targetFile = reader.Files.FirstOrDefault(f =>
                string.Equals(f.Name?.Split('\\', '/').LastOrDefault(), leafFileName, StringComparison.OrdinalIgnoreCase));
            if (targetFile == null)
                return null;

            HavokCompendium compendium = null;
            var compFile = reader.Files.FirstOrDefault(f =>
                f.Name != null && f.Name.EndsWith(".compendium.dcx", StringComparison.OrdinalIgnoreCase));
            if (compFile != null)
            {
                var compBytes = DCX.Decompress(reader.ReadFile(compFile));
                compendium = HavokFile.ReadCompendium(compBytes.ToArray(), HavokProfile.ER);
            }

            var hkxBytes = DCX.Decompress(reader.ReadFile(targetFile));
            return HavokFile.Read(hkxBytes.ToArray(), HavokProfile.ER, compendium);
        }
        catch (Exception ex)
        {
            Smithbox.LogError(typeof(ERHavokCollisionBuilder), $"Fallback VFS read failed for '{leafFileName}': {ex.Message}", ex);
            return null;
        }
    }

    private static bool IsFinite(Vector3 v)
    {
        return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }
}
