using SoulsFormats;
using StudioCore.Editors.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Veldrid.Utilities;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>One placement path for the import tab, the enemy browser and Asset Tab drops.</summary>
internal static class ERPortPlacement
{
    internal static ERAssetPlaceResult Add(MapEditorView view, MapContainer map, ERPortedEnemy port,
        Vector3 position, Vector3 rotation, Vector3 scale, bool worldSpace, Ray? cursor = null, EREnemyGround ground = null)
    {
        CheckPort(view, port);
        ground ??= EREnemyGround.Find(view, map, position, worldSpace, cursor);
        var chr = port.Character;
        var part = ERAssetPlacementService.BuildEnemyPart(
            ERCustomShapeBuilder.AllocateUniquePartName(map, chr), chr, ground.Position, rotation, scale,
            port.NpcId, port.ThinkId, ground.Collision, ERAssetPlacementService.AllocateNextInstanceId(map, chr));
        part.EntityID = EREnemyImporterService.AllocateConflictFreeEntityId(map, map.Name);
        part.TalkID = -1;
        var pending = map.DirtyFiles;
        var entity = ERAssetPlacementService.AddPartToMap(view, map, part, chr);
        var status = Persist(view, map, [part], pending);
        return new ERAssetPlaceResult
        {
            Success = true,
            PlacedPartNames = { part.Name },
            PlacedEntities = { entity },
            Message = $"{part.Name} | Entity {part.EntityID} | {ground.Surface} → {ground.Collision}. {status}"
        };
    }

    internal static List<MsbEntity> Existing(MapContainer map, string chr) =>
        map.Objects.OfType<MsbEntity>().Where(e => e.WrappedObject is MSBE.Part.Enemy enemy &&
            string.Equals(enemy.ModelName, chr, StringComparison.OrdinalIgnoreCase)).ToList();

    // Reimporting an existing ID should repair its placements in situ, never spawn a second copy.
    internal static string Repair(MapEditorView view, MapContainer map, string chr)
    {
        var port = ERPortedEnemy.Read(view.Project, chr)
            ?? throw new InvalidOperationException($"No saved port metadata for {chr}. Reimport it with enemy params enabled.");
        CheckPort(view, port);
        var existing = Existing(map, chr);
        if (existing.Count == 0)
            throw new InvalidOperationException($"No {chr} enemy in {map.Name}. Place it from the Asset Tab first.");

        var pending = map.DirtyFiles;
        var actions = new List<ViewportAction>();
        var parts = new List<MSBE.Part.Enemy>();
        var changes = new List<string>();
        var next = EREnemyImporterService.AllocateConflictFreeEntityId(map, map.Name);
        var used = map.Objects.OfType<MsbEntity>().Select(e => e.WrappedObject).Select(obj => obj switch
        {
            MSBE.Part p => p.EntityID, MSBE.Event e => e.EntityID, MSBE.Region r => r.EntityID, _ => 0u
        }).ToHashSet();
        foreach (var entity in existing)
        {
            var part = (MSBE.Part.Enemy)entity.WrappedObject;
            var ground = EREnemyGround.Find(view, map, part.Position, false, keepPosition: true);
            void Change(string key, object before, object after)
            {
                if (!Equals(before, after))
                    actions.Add(entity.GetPropertyChangeAction(entity, key, after));
            }
            Change(nameof(part.CollisionPartName), part.CollisionPartName, ground.Collision);
            Change(nameof(part.NPCParamID), part.NPCParamID, port.NpcId);
            Change(nameof(part.ThinkParamID), part.ThinkParamID, port.ThinkId);
            if (part.EntityID is 0 or uint.MaxValue)
            {
                while (used.Contains(next)) next++;
                Change(nameof(part.EntityID), part.EntityID, next++);
            }
            changes.Add($"{part.Name}: {part.CollisionPartName ?? "none"} → {ground.Collision} ({ground.Surface})");
            parts.Add(part);
        }
        if (actions.Count > 0)
            view.ViewportActionManager.ExecuteAction(new ViewportCompoundAction(actions));
        return $"{string.Join("; ", changes)}. {Persist(view, map, parts, pending)}";
    }

    private static void CheckPort(MapEditorView view, ERPortedEnemy port)
    {
        if (!port.HasParams)
            throw new InvalidOperationException($"{port.Character} is a model-only export. Import with Create enemy params enabled before placing it.");
        var project = view.Project;
        foreach (var path in port.Outputs.Append("regulation.bin"))
            if (!project.VFS.ProjectFS.FileExists(path))
                throw new InvalidDataException($"Missing {path} for {port.Character}. Restore the port files before placing this enemy.");

        var tables = project.Handler.ParamData?.PrimaryBank?.Params;
        if (tables != null && tables.Count > 0)
        {
            foreach (var (key, id) in new[] { ("NpcParam", port.NpcId), ("NpcThinkParam", port.ThinkId),
                ("ChrModelParam", int.Parse(port.Character[1..])) })
                if (!tables.TryGetValue(key, out var table) || !table.ContainsRow(id))
                    throw new InvalidDataException($"{port.Character} is missing {key}[{id}]. Reload the project or restore its regulation.bin.");
        }
    }

    private static string Persist(MapEditorView view, MapContainer map, List<MSBE.Part.Enemy> parts, MapFileType pending)
    {
        // Do not silently publish the user's other edits. Save only an otherwise clean map's MSB.
        if ((pending & (MapFileType.MSB | MapFileType.Collision)) != 0)
            return $"{map.Name} has other edits. Save the map to include the placement.";
        try
        {
            if (map.IsDirty(MapFileType.MSB))
                (map.OwnerView?.Universe ?? view.Universe).SaveMapStudioFile(map);
            if (map.SaveError != null || map.IsDirty(MapFileType.MSB))
                throw new IOException(map.SaveError ?? "The map is still marked as modified.");
            var path = view.Project.Locator.MapFiles.Entries.First(e => e.Filename == map.Name).Path;
            var saved = MSBE.Read(view.Project.VFS.ProjectFS.ReadFileOrThrow(path).ToArray());
            foreach (var part in parts)
                EREnemyGround.VerifyPlacement(saved, part);
            return $"Saved and verified {map.Name}.";
        }
        catch (Exception ex)
        {
            map.MarkDirty(MapFileType.MSB);
            throw new IOException($"Placement is in the editor, but saving or verifying {map.Name} failed. Retry Save Map. {ex.Message}", ex);
        }
    }
}
