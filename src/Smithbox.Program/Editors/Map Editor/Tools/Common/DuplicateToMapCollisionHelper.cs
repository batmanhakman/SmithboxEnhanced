using StudioCore.Application;
using StudioCore.Editors.Common;
using StudioCore.Renderer;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StudioCore.Editors.MapEditor;

/// <summary>
/// Helpers for cross-map duplication: collects referenced collision parts, copies their Havok collision
/// files and map piece models into the target map when asset map IDs differ, and rewrites collision references
/// on the duplicated entities.
/// </summary>
public static class DuplicateToMapCollisionHelper
{
    /// <summary>
    /// Collects all collision parts in <paramref name="sourceMap"/> referenced by <paramref name="sources"/>
    /// (including transitive collision-to-collision references) that are not already in
    /// <paramref name="alreadySelected"/>.
    /// </summary>
    public static List<MsbEntity> CollectReferencedCollisions(
        ObjectContainer sourceMap,
        IEnumerable<MsbEntity> sources,
        HashSet<MsbEntity> alreadySelected)
    {
        var result = new List<MsbEntity>();

        if (sourceMap == null || sources == null)
            return result;

        var byName = new Dictionary<string, List<MsbEntity>>(StringComparer.Ordinal);
        foreach (var ent in sourceMap.Objects.OfType<MsbEntity>())
        {
            if (string.IsNullOrEmpty(ent.Name))
                continue;

            if (!byName.TryGetValue(ent.Name, out var list))
            {
                list = new List<MsbEntity>();
                byName[ent.Name] = list;
            }

            list.Add(ent);
        }

        var visited = new HashSet<MsbEntity>();
        if (alreadySelected != null)
            visited.UnionWith(alreadySelected);

        var queue = new Queue<MsbEntity>();
        foreach (var src in sources)
        {
            if (src == null)
                continue;

            visited.Add(src);
            queue.Enqueue(src);
        }

        while (queue.Count > 0)
        {
            var entity = queue.Dequeue();

            foreach (var slot in MsbReferences.GetSlots(entity))
            {
                if (!byName.TryGetValue(slot.Value, out var candidates))
                    continue;

                var candidate = candidates.FirstOrDefault(c =>
                    c != entity && slot.CanReferTo(c) && EntityHelper.IsPartCollision(c));

                if (candidate != null && visited.Add(candidate))
                {
                    result.Add(candidate);
                    queue.Enqueue(candidate);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Rewrites collision reference fields on duplicated clones to point at the newly created collision names
    /// in the target map, without modifying the source entities.
    /// </summary>
    public static void RewriteCollisionReferences(
        IEnumerable<(MsbEntity Source, MsbEntity Clone)> pairs,
        IReadOnlyDictionary<(string SourceMapId, string SourceName), string> collisionNameMap)
    {
        if (pairs == null || collisionNameMap == null || collisionNameMap.Count == 0)
            return;

        foreach (var (source, clone) in pairs)
        {
            if (source == null || clone == null || string.IsNullOrEmpty(source.MapID))
                continue;

            foreach (var slot in MsbReferences.GetSlots(clone))
            {
                if (collisionNameMap.TryGetValue((source.MapID, slot.Value), out var newName) &&
                    !string.Equals(newName, slot.Value, StringComparison.Ordinal))
                {
                    slot.Set(newName);
                }
            }
        }
    }

    /// <summary>
    /// Collects all collision model IDs already in use on <paramref name="targetMap"/> (both from its Havok
    /// collision files and its placed collision/connect-collision parts).
    /// </summary>
    public static HashSet<string> GetUsedCollisionModelIds(MapEditorView view, MapContainer targetMap)
    {
        var naming = CollisionEditorNaming.For(view.Project.Descriptor.ProjectType.ToString());
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetAssetMap = PathBuilder.GetAssetMapID(view.Project, targetMap.Name);

        foreach (var name in view.HavokCollisionBank.GetAllMapCollisionNames(targetAssetMap))
        {
            if (naming.IdFromFile(name) is { } id)
                used.Add(id);
        }

        if (!string.Equals(targetAssetMap, targetMap.Name, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var name in view.HavokCollisionBank.GetAllMapCollisionNames(targetMap.Name))
            {
                if (naming.IdFromFile(name) is { } id)
                    used.Add(id);
            }
        }

        foreach (var entity in targetMap.Objects.OfType<MsbEntity>())
        {
            if (!EntityHelper.IsPartCollision(entity) && !EntityHelper.IsPartConnectCollision(entity))
                continue;

            if (naming.IdFromModel(entity.GetPartModelName()) is { } id)
                used.Add(id);
        }

        return used;
    }

    /// <summary>
    /// Copies the Havok collision files for <paramref name="sourceCollision"/> from <paramref name="sourceMap"/>
    /// into <paramref name="targetMap"/> under a free collision model ID (keeping the original ID if unused),
    /// and updates <paramref name="targetCollision"/>'s <c>ModelName</c>.
    /// </summary>
    public static string PortCollisionModel(
        MapEditorView view,
        MapContainer sourceMap,
        MapContainer targetMap,
        MsbEntity sourceCollision,
        MsbEntity targetCollision,
        HashSet<string> usedTargetModelIds,
        Dictionary<(string SourceAssetMap, string SourceModelId), string> portedCollisionModels)
    {
        var project = view.Project;
        var sourceAssetMap = PathBuilder.GetAssetMapID(project, sourceMap.Name);
        var targetAssetMap = PathBuilder.GetAssetMapID(project, targetMap.Name);

        var sourceModelName = sourceCollision.GetPartModelName();
        if (string.IsNullOrEmpty(sourceModelName) ||
            string.Equals(sourceAssetMap, targetAssetMap, StringComparison.OrdinalIgnoreCase))
        {
            return sourceModelName;
        }

        var naming = CollisionEditorNaming.For(project.Descriptor.ProjectType.ToString());
        var sourceModelId = naming.IdFromModel(sourceModelName);
        if (sourceModelId == null)
            return sourceModelName;

        if (!portedCollisionModels.TryGetValue((sourceAssetMap, sourceModelId), out var targetModelId))
        {
            targetModelId = !usedTargetModelIds.Contains(sourceModelId)
                ? sourceModelId
                : naming.Suggest(usedTargetModelIds);

            if (string.IsNullOrEmpty(targetModelId))
            {
                Smithbox.LogWarning(typeof(DuplicateToMapCollisionHelper),
                    $"No free collision model ID available in {targetAssetMap} for {sourceModelName}.");
                return sourceModelName;
            }

            usedTargetModelIds.Add(targetModelId);

            var copied = view.HavokCollisionBank.CopyMapCollision(
                sourceAssetMap, sourceModelId, targetAssetMap, targetModelId, out var copiedTypes);

            portedCollisionModels[(sourceAssetMap, sourceModelId)] = targetModelId;

            if (copied && copiedTypes.Count > 0)
            {
                if (Smithbox.Instance?.CurrentBackend is not RenderingBackend.OpenGL &&
                    ResourceManager.DefaultPool != null)
                {
                    var assetName = ModelLocator.MapModelNameToAssetName(project, targetAssetMap, naming.ModelName(targetModelId));
                    foreach (var visibleType in view.HavokCollisionBank.GetVisibleCollisionTypes())
                    {
                        var colAsset = ModelLocator.GetMapCollisionModel(project, targetAssetMap, assetName, false, visibleType);
                        if (!colAsset.IsValid())
                            continue;

                        ResourceManager.DefaultPool.LoadAsset<HavokCollisionResource>(project, colAsset, new LoadOptions
                        {
                            JobName = LOC.Get("MAP_ResourceManager_Collision_Models"),
                            Types = ResourceType.CollisionHKX,
                            AccessLevel = AccessLevel.AccessGPUOptimizedOnly,
                            OnlyNames = new[] { colAsset.Name },
                            Reload = true
                        });
                    }
                }

                view.CollisionEditorTool?.OnCollisionCreated();
            }
        }

        var targetModelName = naming.ModelName(targetModelId);
        targetCollision.SetPropertyValue("ModelName", targetModelName);
        targetCollision.ModelName = targetModelName;
        return targetModelName;
    }

    /// <summary>
    /// Ports a map piece model into <paramref name="targetMap"/> when source and target use different asset map
    /// folders, and updates <paramref name="targetPiece"/>'s <c>ModelName</c>.
    /// </summary>
    public static string PortMapPieceModel(
        ProjectEntry project,
        MapContainer sourceMap,
        MapContainer targetMap,
        MsbEntity sourcePiece,
        MsbEntity targetPiece,
        HashSet<string> reservedStems,
        Dictionary<(string SourceAssetMap, string SourceModelName), string> portedMapPieces)
    {
        if (!MapPiecePort.IsSupported(project.Descriptor.ProjectType))
            return null;

        var sourceAssetMap = PathBuilder.GetAssetMapID(project, sourceMap.Name);
        var targetAssetMap = PathBuilder.GetAssetMapID(project, targetMap.Name);

        if (string.Equals(sourceAssetMap, targetAssetMap, StringComparison.OrdinalIgnoreCase))
            return null;

        var sourceModelName = sourcePiece.GetPartModelName();
        if (string.IsNullOrEmpty(sourceModelName))
            return null;

        if (!portedMapPieces.TryGetValue((sourceAssetMap, sourceModelName), out var targetModelName))
        {
            var stem = ModelLocator.MapModelNameToAssetName(project, sourceAssetMap, sourceModelName);
            var plan = MapPiecePort.CreatePlan(project, sourceAssetMap, stem, targetMap.Name, reservedStems, out var error);
            if (plan == null)
            {
                Smithbox.LogWarning(typeof(DuplicateToMapCollisionHelper), error);
                return null;
            }

            var result = MapPiecePort.Write(project, plan);
            if (result.Error != null)
            {
                Smithbox.LogWarning(typeof(DuplicateToMapCollisionHelper), result.Error);
                return null;
            }

            targetModelName = result.ModelName;
            portedMapPieces[(sourceAssetMap, sourceModelName)] = targetModelName;
        }

        targetPiece.SetPropertyValue("ModelName", targetModelName);
        targetPiece.ModelName = targetModelName;
        return targetModelName;
    }

    /// <summary>
    /// Clears EntityID and EntityGroupIDs on an auto-brought-over collision part so it does not conflict with
    /// existing IDs or leave stale source-map entity IDs.
    /// </summary>
    public static void ClearAutoBroughtCollisionIds(CollisionEditorNaming naming, MsbEntity colEnt)
    {
        if (colEnt?.WrappedObject == null)
            return;

        SetIntProperty(colEnt.WrappedObject, "EntityID", naming.NoEntityId);

        if (colEnt.WrappedObject.GetType().GetProperty("EntityGroupIDs")?.GetValue(colEnt.WrappedObject) is Array groupIds)
            Array.Clear(groupIds);

        if (colEnt.WrappedObject.GetType().GetProperty("EntityGroups")?.GetValue(colEnt.WrappedObject) is Array groups)
            Array.Clear(groups);
    }

    /// <summary>
    /// Safely sets an integer or unsigned integer property via <see cref="Convert.ChangeType(object, Type)"/>.
    /// </summary>
    public static void SetIntProperty(object target, string propertyName, int value)
    {
        if (target == null)
            return;

        var prop = target.GetType().GetProperty(propertyName);
        if (prop == null || !prop.CanWrite)
            return;

        if (prop.PropertyType == typeof(int))
            prop.SetValue(target, value);
        else if (prop.PropertyType == typeof(uint))
            prop.SetValue(target, value < 0 ? 0u : (uint)value);
        else if (prop.PropertyType.IsPrimitive)
            prop.SetValue(target, Convert.ChangeType(value, prop.PropertyType));
    }
}
