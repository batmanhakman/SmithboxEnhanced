using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Veldrid.Utilities;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed class ERAssetPlacementOptions
{
    internal Ray? EnemyDropRay { get; set; }
    internal bool WorldSpace { get; set; }
    public Vector3 Position { get; set; }
    public Vector3 Rotation { get; set; }
    public Vector3 Scale { get; set; } = Vector3.One;
    public bool UseGridSnap { get; set; } = false;
    public float GridSnapSize { get; set; } = 1.0f;
    public bool AlignToSurfaceNormal { get; set; } = false;
    public bool RandomYaw { get; set; } = false;
    public float RandomScaleMin { get; set; } = 1.0f;
    public float RandomScaleMax { get; set; } = 1.0f;
    public bool AutoBakeMapPieceCollision { get; set; } = true;
}

public sealed class ERAssetPlaceResult
{
    public bool Success { get; set; }
    public List<string> PlacedPartNames { get; } = new();
    public List<MsbEntity> PlacedEntities { get; } = new();
    public string Message { get; set; } = "";
    public string Error { get; set; }
}

/// <summary>
/// Milestone 2 (M2.5 / M2.6) placement & automated MSBE registration service for collision-ready AEG assets,
/// MapPieces, Enemy chrs, and Custom Prefabs.
/// </summary>
public static class ERAssetPlacementService
{
    public static Vector3 SnapPosition(Vector3 position, float gridSnapSize)
    {
        if (gridSnapSize <= 1e-4f)
            return position;

        return new Vector3(
            MathF.Round(position.X / gridSnapSize) * gridSnapSize,
            MathF.Round(position.Y / gridSnapSize) * gridSnapSize,
            MathF.Round(position.Z / gridSnapSize) * gridSnapSize);
    }

    public static (Vector3 Position, Vector3 Rotation, Vector3 Scale) ResolveTransform(
        Vector3 basePos,
        Vector3 baseRot,
        Vector3 baseScale,
        ERAssetPlacementOptions options,
        Random rng = null)
    {
        options ??= new ERAssetPlacementOptions();
        rng ??= Random.Shared;

        var pos = options.UseGridSnap ? SnapPosition(basePos, options.GridSnapSize) : basePos;
        var rot = baseRot;
        if (options.RandomYaw)
            rot = new Vector3(rot.X, (float)(rng.NextDouble() * 360.0), rot.Z);

        var scale = baseScale == Vector3.Zero ? Vector3.One : baseScale;
        float sMin = MathF.Min(options.RandomScaleMin, options.RandomScaleMax);
        float sMax = MathF.Max(options.RandomScaleMin, options.RandomScaleMax);
        if (sMax > 0.01f && MathF.Abs(sMax - sMin) > 1e-4f)
        {
            float factor = sMin + (float)rng.NextDouble() * (sMax - sMin);
            scale *= factor;
        }
        else if (MathF.Abs(sMin - 1.0f) > 1e-4f && sMin > 0.01f && options.Scale == Vector3.One)
        {
            scale *= sMin;
        }

        return (pos, rot, scale);
    }

    public static Vector3 EulerDegreesFromUpNormal(Vector3 surfaceNormal)
    {
        var n = surfaceNormal.LengthSquared() > 1e-6f
            ? Vector3.Normalize(surfaceNormal)
            : Vector3.UnitY;

        float dot = Math.Clamp(Vector3.Dot(Vector3.UnitY, n), -1.0f, 1.0f);
        if (dot > 0.9999f)
            return Vector3.Zero;

        const float radToDeg = 180.0f / MathF.PI;
        if (dot < -0.9999f)
            return new Vector3(180.0f, 0.0f, 0.0f);

        var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n));
        var angle = MathF.Acos(dot);
        var q = Quaternion.CreateFromAxisAngle(axis, angle);
        var m = Matrix4x4.CreateFromQuaternion(q);

        // Extract X-Y-Z Euler angles matching Souls XYZ degrees
        float sy = -m.M13;
        float pitchX, yawY, rollZ;
        if (MathF.Abs(sy) < 0.999f)
        {
            yawY = MathF.Asin(Math.Clamp(sy, -1f, 1f)) * radToDeg;
            pitchX = MathF.Atan2(m.M23, m.M33) * radToDeg;
            rollZ = MathF.Atan2(m.M12, m.M11) * radToDeg;
        }
        else
        {
            yawY = MathF.CopySign(90.0f, sy);
            pitchX = MathF.Atan2(-m.M32, m.M22) * radToDeg;
            rollZ = 0.0f;
        }

        return new Vector3(pitchX, yawY, rollZ);
    }

    public static bool RaycastSurface(
        Ray ray,
        IEnumerable<BoundingBox> sceneBounds,
        out Vector3 hitPoint,
        out Vector3 hitNormal)
    {
        float bestDist = float.MaxValue;
        Vector3 bestNormal = Vector3.UnitY;
        bool hit = false;

        if (sceneBounds != null)
        {
            foreach (var box in sceneBounds)
            {
                if (TryIntersectRayBox(ray, box, out float dist, out var n) && dist < bestDist)
                {
                    bestDist = dist;
                    bestNormal = n;
                    hit = true;
                }
            }
        }

        // Ground plane Y=0 fallback when nothing closer was hit
        if (MathF.Abs(ray.Direction.Y) > 1e-5f)
        {
            float tGround = -ray.Origin.Y / ray.Direction.Y;
            if (tGround > 0.01f && (!hit || tGround < bestDist))
            {
                bestDist = tGround;
                bestNormal = ray.Direction.Y < 0 ? Vector3.UnitY : -Vector3.UnitY;
                hit = true;
            }
        }

        if (hit)
        {
            hitPoint = ray.Origin + ray.Direction * bestDist;
            hitNormal = bestNormal;
            return true;
        }

        hitPoint = ray.Origin + Vector3.Normalize(ray.Direction) * 10.0f;
        hitNormal = Vector3.UnitY;
        return false;
    }

    public static (Vector3 Position, Vector3 Rotation, Vector3 Scale) ResolveDropTransform(
        Ray ray,
        IEnumerable<BoundingBox> sceneBounds,
        ERAssetPlacementOptions options,
        Random rng = null)
    {
        options ??= new ERAssetPlacementOptions();
        RaycastSurface(ray, sceneBounds, out var hitPoint, out var hitNormal);

        var baseRot = options.Rotation;
        if (options.AlignToSurfaceNormal)
            baseRot += EulerDegreesFromUpNormal(hitNormal);

        return ResolveTransform(hitPoint, baseRot, options.Scale, options, rng);
    }

    private static bool TryIntersectRayBox(Ray ray, BoundingBox box, out float distance, out Vector3 normal)
    {
        distance = 0f;
        normal = Vector3.UnitY;

        float tMin = 0.0f;
        float tMax = float.MaxValue;
        Vector3 hitNormal = Vector3.UnitY;

        for (int axis = 0; axis < 3; axis++)
        {
            float origin = axis == 0 ? ray.Origin.X : axis == 1 ? ray.Origin.Y : ray.Origin.Z;
            float dir = axis == 0 ? ray.Direction.X : axis == 1 ? ray.Direction.Y : ray.Direction.Z;
            float bMin = axis == 0 ? box.Min.X : axis == 1 ? box.Min.Y : box.Min.Z;
            float bMax = axis == 0 ? box.Max.X : axis == 1 ? box.Max.Y : box.Max.Z;

            if (MathF.Abs(dir) < 1e-7f)
            {
                if (origin < bMin || origin > bMax)
                    return false;
                continue;
            }

            float invD = 1.0f / dir;
            float t1 = (bMin - origin) * invD;
            float t2 = (bMax - origin) * invD;
            var axisNorm = axis == 0 ? new Vector3(-1, 0, 0) : axis == 1 ? new Vector3(0, -1, 0) : new Vector3(0, 0, -1);

            if (t1 > t2)
            {
                (t1, t2) = (t2, t1);
                axisNorm = -axisNorm;
            }

            if (t1 > tMin)
            {
                tMin = t1;
                hitNormal = axisNorm;
            }

            tMax = MathF.Min(tMax, t2);
            if (tMin > tMax)
                return false;
        }

        if (tMin <= 0.01f)
            return false;

        distance = tMin;
        normal = hitNormal;
        return true;
    }

    public static MSBE.Part.Asset BuildAssetPart(
        string partName,
        string modelName,
        Vector3 position,
        Vector3 rotation,
        Vector3 scale,
        int instanceId = 0)
    {
        var part = new MSBE.Part.Asset
        {
            Name = partName,
            ModelName = modelName,
            SibPath = "",
            Position = position,
            Rotation = rotation,
            Scale = scale == Vector3.Zero ? Vector3.One : scale,
            MapStudioLayer = uint.MaxValue,
            EntityID = 0,
            InstanceID = instanceId,
            isUsePartsDrawParamID = 0,
            PartsDrawParamID = 0,
            IsDirLightShadowSrc = 1,
            IsShadowDest = 1,
            UnkE3C = -1,
            UnkT12 = 255,
            AssetSfxParamRelativeID = -1,
            UnkT1E = -1,
            UnkT24 = 255,
            UnkT25 = 255,
            UnkT26 = 255,
            UnkT27 = 255,
            PickUpItemLotParamID = -1,
            BreakItemLotParamID = -1,
            UnkModelMaskAndAnimID = -1,
            UnkT5C = -1,
            UnkT60 = -1,
            UnkT64 = -1,
            DisplayDataStruct = new MSBE.Part.DisplayDataStruct(),
            DisplayGroupStruct = new MSBE.Part.DisplayGroupStruct { Condition = -1, Unk26 = -1 },
            GparamConfigStruct = new MSBE.Part.GparamConfigStruct { LightSetID = -1, FogParamID = -1 },
            GrassConfigStruct = new MSBE.Part.GrassConfigStruct
            {
                GrassConfigStruct_Unk18 = -1,
                GrassConfigStruct_Unk1a = -1
            },
            UnkStruct8 = new MSBE.Part.UnkStruct8(),
            UnkStruct9 = new MSBE.Part.UnkStruct9(),
            TileLoadConfig = BuildDefaultTileLoadConfig(),
            UnkStruct11 = new MSBE.Part.UnkStruct11()
        };

        ERWorldCreatorConstants.ApplyDisplayDataMasks(part.DisplayDataStruct);
        return part;
    }

    public static MSBE.Part.Enemy BuildEnemyPart(
        string partName,
        string modelName,
        Vector3 position,
        Vector3 rotation,
        Vector3 scale,
        int npcParamId = -1,
        int thinkParamId = -1,
        string collisionPartName = null,
        int instanceId = 0)
    {
        var part = new MSBE.Part.Enemy
        {
            Name = partName,
            ModelName = modelName,
            SibPath = "",
            Position = position,
            Rotation = rotation,
            Scale = scale == Vector3.Zero ? Vector3.One : scale,
            MapStudioLayer = uint.MaxValue,
            EntityID = 0,
            InstanceID = instanceId,
            isUsePartsDrawParamID = 0,
            PartsDrawParamID = -1,
            IsDirLightShadowSrc = 1,
            IsShadowDest = 1,
            UnkE3C = -1,
            NPCParamID = npcParamId,
            ThinkParamID = thinkParamId,
            CollisionPartName = collisionPartName,
            DisplayDataStruct = new MSBE.Part.DisplayDataStruct(),
            GparamConfigStruct = new MSBE.Part.GparamConfigStruct { LightSetID = -1, FogParamID = -1 },
            UnkStruct8 = new MSBE.Part.UnkStruct8(),
            TileLoadConfig = BuildDefaultTileLoadConfig()
        };

        ERWorldCreatorConstants.ApplyDisplayDataMasks(part.DisplayDataStruct);
        return part;
    }

    public static MSBE.Part.Asset AddAegAssetToMsbe(
        MSBE msb,
        string aegModelId,
        Vector3 position,
        Vector3 rotation = default,
        Vector3? scale = null)
    {
        ArgumentNullException.ThrowIfNull(msb);
        if (string.IsNullOrWhiteSpace(aegModelId))
            throw new ArgumentException("AEG model ID cannot be empty.", nameof(aegModelId));

        var upper = aegModelId.Trim().ToUpperInvariant();
        var group = upper.Length >= 6 ? upper[..6] : upper;

        if (!msb.Models.Assets.Any(m => string.Equals(m.Name, upper, StringComparison.OrdinalIgnoreCase)))
        {
            msb.Models.Assets.Add(new MSBE.Model.Asset
            {
                Name = upper,
                SibPath = $@"N:\GR\data\Asset\Environment\geometry\{group}\{upper}\sib\{upper}.sib"
            });
        }

        var (partName, instanceId) = AllocateUniqueMsbePartNameAndInstance(msb.Parts.GetEntries(), upper);
        var part = BuildAssetPart(partName, upper, position, rotation, scale ?? Vector3.One, instanceId);
        msb.Parts.Assets.Add(part);
        return part;
    }

    public static MSBE.Part.Enemy AddEnemyChrToMsbe(
        MSBE msb,
        string chrId,
        Vector3 position,
        Vector3 rotation = default,
        Vector3? scale = null,
        int npcParamId = -1,
        int thinkParamId = -1)
    {
        ArgumentNullException.ThrowIfNull(msb);
        if (string.IsNullOrWhiteSpace(chrId))
            throw new ArgumentException("Character ID cannot be empty.", nameof(chrId));

        var normChr = chrId.Trim().ToLowerInvariant();
        if (!msb.Models.Enemies.Any(m => string.Equals(m.Name, normChr, StringComparison.OrdinalIgnoreCase)))
        {
            msb.Models.Enemies.Add(new MSBE.Model.Enemy
            {
                Name = normChr,
                SibPath = $@"N:\GR\data\Model\chr\{normChr}\sib\{normChr}.sib"
            });
        }

        var firstCol = msb.Parts.Collisions.FirstOrDefault()?.Name;
        var (partName, instanceId) = AllocateUniqueMsbePartNameAndInstance(msb.Parts.GetEntries(), normChr);
        var part = BuildEnemyPart(partName, normChr, position, rotation, scale ?? Vector3.One, npcParamId, thinkParamId, firstCol, instanceId);
        msb.Parts.Enemies.Add(part);
        return part;
    }

    public static ERAssetPlaceResult PlaceCatalogEntryInLoadedMap(
        MapEditorView view,
        MapContainer map,
        ERAssetCatalogEntry entry,
        ERAssetPlacementOptions options)
    {
        var result = new ERAssetPlaceResult();
        if (view?.Project == null || map == null || entry == null)
        {
            result.Error = "No active Elden Ring map or asset entry selected.";
            return result;
        }

        options ??= new ERAssetPlacementOptions();

        try
        {
            if (entry.Category == ERAssetCategory.CustomPrefab && entry.PrefabData != null)
            {
                var prefab = entry.PrefabData;
                for (int i = 0; i < prefab.Items.Count; i++)
                {
                    var item = prefab.Items[i];
                    var itemPos = options.Position + prefab.GetPosition(i);
                    var itemRot = options.Rotation + prefab.GetRotation(i);
                    var itemScale = prefab.GetScale(i) * (options.Scale == Vector3.Zero ? Vector3.One : options.Scale);
                    var subOpts = new ERAssetPlacementOptions
                    {
                        Position = itemPos,
                        Rotation = itemRot,
                        Scale = itemScale,
                        UseGridSnap = options.UseGridSnap,
                        GridSnapSize = options.GridSnapSize,
                        RandomYaw = options.RandomYaw,
                        RandomScaleMin = options.RandomScaleMin,
                        RandomScaleMax = options.RandomScaleMax,
                        AutoBakeMapPieceCollision = options.AutoBakeMapPieceCollision
                    };
                    var subEntry = new ERAssetCatalogEntry(item.AssetId, item.AssetId, item.Category, item.SourceMapId, item.Category == ERAssetCategory.AegAsset, Array.Empty<string>());
                    var subRes = PlaceSingleEntry(view, map, subEntry, subOpts);
                    if (!subRes.Success)
                    {
                        result.Error = subRes.Error;
                        return result;
                    }
                    result.PlacedPartNames.AddRange(subRes.PlacedPartNames);
                    result.PlacedEntities.AddRange(subRes.PlacedEntities);
                }

                result.Success = true;
                result.Message = $"Placed prefab '{prefab.Name}' ({result.PlacedPartNames.Count} parts).";
                return result;
            }

            return PlaceSingleEntry(view, map, entry, options);
        }
        catch (Exception ex)
        {
            result.Error = $"Placement failed: {ex.Message}";
            Smithbox.LogError(typeof(ERAssetPlacementService), result.Error, ex);
            return result;
        }
    }

    public static ERAssetPrefab CreatePrefabFromSelection(string prefabName, IEnumerable<MsbEntity> selectedEntities)
    {
        var items = new List<(string ModelId, ERAssetCategory Category, Vector3 Pos, Vector3 Rot, Vector3 Scale)>();
        foreach (var e in selectedEntities ?? Enumerable.Empty<MsbEntity>())
        {
            if (e?.WrappedObject is MSBE.Part part)
            {
                var cat = part switch
                {
                    MSBE.Part.Asset => ERAssetCategory.AegAsset,
                    MSBE.Part.MapPiece => ERAssetCategory.MapPiece,
                    MSBE.Part.Enemy => ERAssetCategory.EnemyChr,
                    _ => ERAssetCategory.All
                };
                if (cat == ERAssetCategory.All || string.IsNullOrWhiteSpace(part.ModelName))
                    continue;

                items.Add((part.ModelName, cat, part.Position, part.Rotation, part.Scale));
            }
        }

        if (items.Count == 0)
            return null;

        var anchor = items[0].Pos;
        var prefab = new ERAssetPrefab { Name = prefabName.Trim() };
        foreach (var it in items)
        {
            var rel = it.Pos - anchor;
            prefab.Items.Add(new ERAssetPrefabItem
            {
                AssetId = it.ModelId,
                Category = it.Category,
                LocalPosition = [rel.X, rel.Y, rel.Z],
                LocalRotation = [it.Rot.X, it.Rot.Y, it.Rot.Z],
                Scale = [it.Scale.X, it.Scale.Y, it.Scale.Z]
            });
        }

        return prefab;
    }

    private static ERAssetPlaceResult PlaceSingleEntry(
        MapEditorView view,
        MapContainer map,
        ERAssetCatalogEntry entry,
        ERAssetPlacementOptions options)
    {
        var result = new ERAssetPlaceResult();
        var (pos, rot, scale) = ResolveTransform(options.Position, options.Rotation, options.Scale, options);

        switch (entry.Category)
        {
            case ERAssetCategory.AegAsset:
            {
                var upper = entry.Id.Trim().ToUpperInvariant();
                var partName = ERCustomShapeBuilder.AllocateUniquePartName(map, upper);
                int instId = AllocateNextInstanceId(map, upper);
                var part = BuildAssetPart(partName, upper, pos, rot, scale, instId);
                var entity = AddPartToMap(view, map, part, upper);
                result.Success = true;
                result.PlacedPartNames.Add(partName);
                result.PlacedEntities.Add(entity);
                result.Message = entry.HasBuiltInCollision
                    ? $"Placed collision-ready AEG {partName}."
                    : $"Placed AEG {partName}.";
                return result;
            }

            case ERAssetCategory.EnemyChr:
            {
                var chrId = entry.Id.Trim().ToLowerInvariant();
                if (ERPortedEnemy.Read(view.Project, chrId) is { } port)
                    return ERPortPlacement.Add(view, map, port, pos, rot, scale,
                        options.WorldSpace, options.EnemyDropRay);
                var partName = ERCustomShapeBuilder.AllocateUniquePartName(map, chrId);
                int instId = AllocateNextInstanceId(map, chrId);
                var firstCol = map.Objects.OfType<MsbEntity>().FirstOrDefault(EntityHelper.IsPartCollision)?.Name;
                var part = BuildEnemyPart(partName, chrId, pos, rot, scale, collisionPartName: firstCol, instanceId: instId);
                var entity = AddPartToMap(view, map, part, chrId);
                result.Success = true;
                result.PlacedPartNames.Add(partName);
                result.PlacedEntities.Add(entity);
                result.Message = $"Placed Enemy {partName}.";
                return result;
            }

            case ERAssetCategory.MapPiece:
            {
                var targetMap = map.Name;
                string modelName;

                if (string.Equals(entry.SourceMapId, targetMap, StringComparison.OrdinalIgnoreCase))
                {
                    var suffix = entry.Id.Length > targetMap.Length + 1 && entry.Id.StartsWith(targetMap + "_", StringComparison.OrdinalIgnoreCase)
                        ? entry.Id[(targetMap.Length + 1)..]
                        : entry.Id;
                    modelName = suffix.StartsWith('m') ? suffix : $"m{suffix}";
                }
                else
                {
                    var plan = MapPiecePort.CreatePlan(view.Project, entry.SourceMapId, entry.Id, targetMap, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out var planErr);
                    if (plan == null)
                    {
                        result.Error = planErr ?? $"Failed to plan MapPiece port for '{entry.Id}'.";
                        return result;
                    }
                    var portRes = MapPiecePort.Write(view.Project, plan);
                    if (!string.IsNullOrEmpty(portRes.Error))
                    {
                        result.Error = portRes.Error;
                        return result;
                    }
                    modelName = portRes.ModelName;
                }

                var partName = ERCustomShapeBuilder.AllocateUniquePartName(map, modelName);
                var part = ERCustomShapeBuilder.BuildErMapPiecePart(partName, modelName, targetMap, pos);
                part.Rotation = rot;
                part.Scale = scale;
                var entity = AddPartToMap(view, map, part, modelName);

                if (options.AutoBakeMapPieceCollision)
                {
                    ERHavokCollisionBuilder.BuildAndRegisterForParts(
                        view, map, [entity],
                        requestedId6: modelName.Length > 1 ? modelName[1..] : "000100",
                        materialId: ERWorldCreatorConstants.DefaultWalkableMaterialId,
                        hitFilterId: ERWorldCreatorConstants.DefaultSolidHitFilterId,
                        buildHi: true, buildLo: true, registerInMsb: true, flipWinding: true);
                }

                result.Success = true;
                result.PlacedPartNames.Add(partName);
                result.PlacedEntities.Add(entity);
                result.Message = options.AutoBakeMapPieceCollision
                    ? $"Placed MapPiece {partName} with baked Havok collision."
                    : $"Placed MapPiece {partName}.";
                return result;
            }

            default:
                result.Error = $"Unsupported asset category '{entry.Category}'.";
                return result;
        }
    }

    internal static MsbEntity AddPartToMap(MapEditorView view, MapContainer map, MSBE.Part part, string modelName)
    {
        var entity = new MsbEntity(view.Universe, map, part, MsbEntityType.Part)
        {
            ModelName = modelName
        };

        view.ViewportActionManager.ExecuteAction(
            new EntAddAction(view, map, new List<MsbEntity> { entity }, map.RootObject));

        if (Smithbox.Instance?.HasRenderer == true)
        {
            entity.RefreshModel();
        }

        return entity;
    }

    internal static int AllocateNextInstanceId(MapContainer map, string modelName)
    {
        var used = new HashSet<int>();
        foreach (var obj in map.Objects.OfType<MsbEntity>())
        {
            if (obj.WrappedObject is MSBE.Part p && string.Equals(p.ModelName, modelName, StringComparison.OrdinalIgnoreCase))
                used.Add(p.InstanceID);
        }

        int id = 0;
        while (used.Contains(id))
            id++;
        return id;
    }

    private static (string PartName, int InstanceId) AllocateUniqueMsbePartNameAndInstance(
        IEnumerable<IMsbPart> existingParts,
        string modelName)
    {
        var list = existingParts?.ToList() ?? new List<IMsbPart>();
        var usedNames = list.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedInst = list
            .Where(p => string.Equals(p.ModelName, modelName, StringComparison.OrdinalIgnoreCase))
            .Select(p => p is MSBE.Part ep ? ep.InstanceID : -1)
            .ToHashSet();

        string chosenName = $"{modelName}_9999";
        for (int i = 0; i < 10000; i++)
        {
            var candidate = $"{modelName}_{i:D4}";
            if (!usedNames.Contains(candidate))
            {
                chosenName = candidate;
                break;
            }
        }

        int inst = 0;
        while (usedInst.Contains(inst))
            inst++;

        return (chosenName, inst);
    }

    private static MSBE.Part.TileLoadConfig BuildDefaultTileLoadConfig() => new()
    {
        MapID = [0xFF, 0xFF, 0xFF, 0xFF],
        TileLoadConfig_Unk0C = -1,
        CullingHeightBehavior = -1
    };
}
