using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed record EREnemyPreset(
    string Name,
    string ChrId,
    int NpcParamId,
    int ThinkParamId,
    string Category);

public sealed class EREnemyPlacementRequest
{
    public string ChrId { get; set; } = "c4311";
    public int NpcParamId { get; set; } = 43110000;
    public int ThinkParamId { get; set; } = 43110000;
    public int TalkId { get; set; } = -1;
    public Vector3 Position { get; set; } = new(0f, 0f, 6f);
    public bool WorldSpace { get; set; }
    internal EREnemyGround Ground { get; set; }
    public Vector3 Rotation { get; set; } = Vector3.Zero;
    public Vector3 Scale { get; set; } = Vector3.One;
    public string PreferredCollisionPartName { get; set; }
    public bool PullDependencies { get; set; } = true;
}

public sealed class EREnemyPlacementResult
{
    public bool Success { get; set; }
    public string PartName { get; set; } = "";
    public string ModelName { get; set; } = "";
    public uint EntityId { get; set; }
    public string CollisionPartName { get; set; } = "";
    public List<string> ResolvedDependencies { get; } = new();
    public List<string> CopiedDependencies { get; } = new();
    public List<string> Warnings { get; } = new();
    public string Error { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>
/// Milestone 3 (M3.3 / M3.4): One-Click Elden Ring Enemy Importer automating MSBE Model.Enemy + Part.Enemy
/// registration, NpcParam/ThinkParam wiring, conflict-free EntityID allocation, CollisionPartName linking,
/// and AI/VFX dependency resolution.
/// </summary>
public static class EREnemyImporterService
{
    public static readonly string[] EnemyCategories =
    [
        "All",
        "Mob",
        "Soldier",
        "Elite",
        "Beast",
        "Boss",
        "DLC",
        "All ER Characters"
    ];

    public static readonly EREnemyPreset[] DefaultEnemyPresets =
    [
        // Soldiers & Knights
        new("Godrick Soldier", "c4311", 43110000, 43110000, "Soldier"),
        new("Raya Lucaria Soldier", "c4312", 43120000, 43120000, "Soldier"),
        new("Leyndell Soldier", "c4313", 43130000, 43130000, "Soldier"),
        new("Radahn Soldier", "c4314", 43140000, 43140000, "Soldier"),
        new("Mausoleum Soldier", "c4315", 43150000, 43150000, "Soldier"),
        new("Haligtree Soldier", "c4316", 43160000, 43160000, "Soldier"),
        new("Exile Soldier", "c3000", 30000000, 30000000, "Soldier"),
        new("Exile Soldier (Large)", "c3020", 30200000, 30200000, "Soldier"),
        new("Kaiden Sellsword", "c4050", 40500000, 40500000, "Soldier"),
        new("Fire Monk", "c3900", 39000000, 39000000, "Soldier"),
        new("Blackflame Monk", "c3901", 39010000, 39010000, "Soldier"),
        new("Depraved Perfumer", "c3700", 37000000, 37000000, "Soldier"),
        new("Glintstone Sorcerer", "c3702", 37020000, 37020000, "Soldier"),
        new("Page", "c3703", 37030000, 37030000, "Soldier"),
        new("Albinauric Archer", "c3170", 31700000, 31700000, "Soldier"),

        // Mobs
        new("Wandering Noble", "c4300", 43000000, 43000000, "Mob"),
        new("Demi-Human", "c4100", 41000000, 41000000, "Mob"),
        new("Commoner", "c3660", 36600000, 36600000, "Mob"),
        new("Putrid Corpse", "c3661", 36610000, 36610000, "Mob"),
        new("Imp", "c3080", 30800000, 30800000, "Mob"),
        new("Vulgar Militia", "c4321", 43210000, 43210000, "Mob"),
        new("Misbegotten", "c3450", 34500000, 34500000, "Mob"),
        new("Skeleton (Sword & Shield)", "c3510", 35100000, 35100000, "Mob"),
        new("Large Skeleton (Spear)", "c3500", 35000000, 35000000, "Mob"),
        new("Oracle Envoy", "c3610", 36100000, 36100000, "Mob"),
        new("Marionette Soldier", "c3850", 38500000, 38500000, "Mob"),
        new("Kindred of Rot", "c3810", 38100000, 38100000, "Mob"),
        new("Man-Serpent", "c3950", 39500000, 39500000, "Mob"),
        new("Azula Beastman", "c3970", 39700000, 39700000, "Mob"),
        new("Living Jar Warrior", "c4490", 44900000, 44900000, "Mob"),

        // Elite
        new("Crucible Knight", "c2500", 25000000, 25000000, "Elite"),
        new("Banished Knight", "c3010", 30100000, 30100000, "Elite"),
        new("Godrick Knight", "c4351", 43510000, 43510000, "Elite"),
        new("Cuckoo Knight", "c4352", 43520000, 43520000, "Elite"),
        new("Leyndell Knight", "c4353", 43530000, 43530000, "Elite"),
        new("Redmane Knight", "c4354", 43540000, 43540000, "Elite"),
        new("Cleanrot Knight", "c3800", 38000000, 38000000, "Elite"),
        new("Black Knife Assassin", "c2100", 21000000, 21000000, "Elite"),
        new("Bloodhound Knight", "c4290", 42900000, 42900000, "Elite"),
        new("Omen", "c2140", 21400000, 21400000, "Elite"),
        new("Omenkiller", "c4820", 48200000, 48200000, "Elite"),
        new("Nox Swordstress", "c3300", 33000000, 33000000, "Elite"),
        new("Crystalian", "c3350", 33500000, 33500000, "Elite"),
        new("Grave Warden Duelist", "c3400", 34000000, 34000000, "Elite"),
        new("Alabaster Lord", "c3600", 36000000, 36000000, "Elite"),
        new("Mad Pumpkin Head", "c4340", 43400000, 43400000, "Elite"),
        new("Abductor Virgin", "c4470", 44700000, 44700000, "Elite"),
        new("Fire Prelate", "c3910", 39100000, 39100000, "Elite"),

        // Beasts & Large Monsters
        new("Troll", "c4600", 46000000, 46000000, "Beast"),
        new("Runebear", "c4630", 46300000, 46300000, "Beast"),
        new("Guardian Golem", "c4660", 46600000, 46600000, "Beast"),
        new("Erdtree Burial Watchdog", "c4260", 42600000, 42600000, "Beast"),
        new("Elder Lion", "c4270", 42700000, 42700000, "Beast"),
        new("Red Wolf of Radagon", "c3181", 31810000, 31810000, "Beast"),
        new("Royal Revenant", "c4020", 40200000, 40200000, "Beast"),
        new("Giant Crayfish", "c4420", 44200000, 44200000, "Beast"),
        new("Fingercreeper (Large)", "c4241", 42410000, 42410000, "Beast"),
        new("Basilisk", "c4150", 41500000, 41500000, "Beast"),
        new("Ulcerated Tree Spirit", "c4640", 46400000, 46400000, "Beast"),

        // Bosses
        new("Tree Sentinel", "c3251", 32510000, 32510000, "Boss"),
        new("Draconic Tree Sentinel", "c3250", 32500000, 32500000, "Boss"),
        new("Night's Cavalry", "c3150", 31500000, 31500000, "Boss"),
        new("Bell Bearing Hunter / Elemer", "c3100", 31000000, 31000000, "Boss"),
        new("Leonine Misbegotten", "c3460", 34600000, 34600000, "Boss"),
        new("Godskin Apostle", "c3560", 35600000, 35600000, "Boss"),
        new("Godskin Noble", "c3570", 35700000, 35700000, "Boss"),
        new("Erdtree Avatar", "c4810", 48100000, 48100000, "Boss"),
        new("Magma Wyrm", "c4910", 49100000, 49100000, "Boss"),
        new("Flying Dragon", "c4500", 45000000, 45000000, "Boss"),
        new("Ancient Dragon", "c4510", 45100000, 45100000, "Boss"),
        new("Dragonkin Soldier", "c4650", 46500000, 46500000, "Boss"),
        new("Fallingstar Beast", "c4680", 46800000, 46800000, "Boss"),
        new("Valiant Gargoyle", "c4770", 47700000, 47700000, "Boss"),
        new("Death Rite Bird", "c4980", 49800000, 49800000, "Boss"),
        new("Margit / Morgott", "c2130", 21300000, 21300000, "Boss"),
        new("Godrick the Grafted", "c4750", 47500000, 47500000, "Boss"),
        new("Rennala, Queen of the Full Moon", "c2030", 20300000, 20300000, "Boss"),
        new("Starscourge Radahn", "c4730", 47300000, 47300000, "Boss"),
        new("Godfrey, First Elden Lord", "c4720", 47200000, 47200000, "Boss"),
        new("Mohg, Lord of Blood", "c4800", 48000000, 48000000, "Boss"),
        new("Beast Clergyman / Maliketh", "c2110", 21100000, 21100000, "Boss"),
        new("Malenia, Blade of Miquella", "c2120", 21200000, 21200000, "Boss"),
        new("Fire Giant", "c4760", 47600000, 47600000, "Boss"),
        new("Astel, Naturalborn of the Void", "c4620", 46200000, 46200000, "Boss"),
        new("Radagon", "c2190", 21900000, 21900000, "Boss"),
        new("Elden Beast", "c2200", 22000000, 22000000, "Boss"),

        // Shadow of the Erdtree (DLC)
        new("Messmer Soldier", "c5830", 58300000, 58300000, "DLC"),
        new("Black Knight", "c5840", 58400000, 58400000, "DLC"),
        new("Fire Knight", "c5160", 51600000, 51600000, "DLC"),
        new("Horned Warrior", "c5250", 52500000, 52500000, "DLC"),
        new("Death Knight", "c5070", 50700000, 50700000, "DLC"),
        new("Furnace Golem", "c5170", 51700000, 51700000, "DLC"),
        new("Divine Beast Dancing Lion", "c5210", 52100000, 52100000, "DLC"),
        new("Rellana, Twin Moon Knight", "c5300", 53000000, 53000000, "DLC"),
        new("Putrescent Knight", "c5020", 50200000, 50200000, "DLC"),
        new("Commander Gaius", "c5000", 50000000, 50000000, "DLC"),
        new("Messmer the Impaler", "c5130", 51300000, 51300000, "DLC"),
        new("Midra, Lord of Frenzied Flame", "c5051", 50510000, 50510000, "DLC"),
        new("Bayle the Dread", "c5120", 51200000, 51200000, "DLC"),
        new("Metyr, Mother of Fingers", "c5200", 52000000, 52000000, "DLC"),
        new("Promised Consort Radahn", "c5220", 52200000, 52200000, "DLC")
    ];

    public static List<EREnemyPreset> BuildFullEnemyCatalog(ProjectEntry project = null)
    {
        var list = new List<EREnemyPreset>(DefaultEnemyPresets);
        var seenChrIds = new HashSet<string>(list.Select(p => p.ChrId), StringComparer.OrdinalIgnoreCase);

        var npcParamIds = LoadParamRowIdSet("NpcParam.json", project, "NpcParam");
        var thinkParamIds = LoadParamRowIdSet("NpcThinkParam.json", project, "NpcThinkParam");

        var charsPath = FindAssetFile("Aliases", "ER", "Characters.json");
        if (charsPath == null)
            return list;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(charsPath));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (!elem.TryGetProperty("ID", out var idProp) || !elem.TryGetProperty("Name", out var nameProp))
                    continue;

                var chrId = (idProp.GetString() ?? "").Trim().ToLowerInvariant();
                var name = (nameProp.GetString() ?? "").Trim();
                if (!chrId.StartsWith('c') || chrId.Length < 5 || !int.TryParse(chrId[1..], out int chrNum))
                    continue;
                if (chrId is "c0000" or "c0100" or "c1000" || seenChrIds.Contains(chrId))
                    continue;
                if (string.IsNullOrWhiteSpace(name) || name.Equals("Dummy", StringComparison.OrdinalIgnoreCase))
                    continue;

                int baseId = chrNum * 10000;
                int npcId = FindBestParamId(npcParamIds, baseId);
                int thinkId = FindBestParamId(thinkParamIds, baseId);
                var cat = chrNum >= 5000 && chrNum < 6000 ? "DLC" : "All ER Characters";

                seenChrIds.Add(chrId);
                list.Add(new EREnemyPreset(name, chrId, npcId, thinkId, cat));
            }
        }
        catch
        {
            // Keep curated presets if alias JSON cannot be parsed
        }

        return list;
    }

    private static int FindBestParamId(SortedSet<int> ids, int baseId)
    {
        if (ids.Contains(baseId))
            return baseId;

        var view = ids.GetViewBetween(baseId, baseId + 9999);
        return view.Count > 0 ? view.Min : baseId;
    }

    private static SortedSet<int> LoadParamRowIdSet(string rowNameFile, ProjectEntry project, string paramKey)
    {
        var set = new SortedSet<int>();
        var bank = project?.Handler?.ParamData?.PrimaryBank;
        if (bank?.Params != null && bank.Params.TryGetValue(paramKey, out var param))
        {
            foreach (var r in param.Rows)
                set.Add(r.ID);
            if (set.Count > 0)
                return set;
        }

        var path = FindAssetFile("PARAM", "ER", "Param Row Names", "English", rowNameFile);
        if (path == null)
            return set;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("Entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.TryGetProperty("ID", out var idProp) && idProp.TryGetInt32(out int id))
                        set.Add(id);
                }
            }
        }
        catch
        {
        }

        return set;
    }

    private static string FindAssetFile(params string[] relativeParts)
    {
        var rel = Path.Combine(relativeParts);
        string[] roots =
        [
            Path.Combine(AppContext.BaseDirectory, "Assets"),
            Path.Combine(Directory.GetCurrentDirectory(), "Assets"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Smithbox.Data", "Assets")),
            @"e:\SmithboxEnhanced\src\Smithbox.Data\Assets"
        ];

        foreach (var root in roots)
        {
            var full = Path.Combine(root, rel);
            if (File.Exists(full))
                return full;
        }

        return null;
    }

    public static uint AllocateConflictFreeEntityId(MSBE msb, string mapId)
    {
        ArgumentNullException.ThrowIfNull(msb);

        var usedIds = new HashSet<uint>();
        foreach (var part in msb.Parts.GetEntries())
        {
            if (part.EntityID != 0)
                usedIds.Add(part.EntityID);
        }
        foreach (var region in msb.Regions.GetEntries())
        {
            if (region.EntityID != 0)
                usedIds.Add(region.EntityID);
        }
        foreach (var evt in msb.Events.GetEntries())
        {
            if (evt.EntityID != 0)
                usedIds.Add(evt.EntityID);
        }

        uint baseEntityId = DeriveEnemyBaseEntityId(mapId);
        uint candidate = baseEntityId;
        while (usedIds.Contains(candidate))
            candidate++;

        return candidate;
    }

    public static uint AllocateConflictFreeEntityId(MapContainer map, string mapId)
    {
        var usedIds = new HashSet<uint>();
        if (map != null)
        {
            foreach (var ent in map.Objects.OfType<MsbEntity>())
            {
                if (ent.WrappedObject is IMsbEntry entry)
                {
                    if (entry is MSBE.Part part && part.EntityID != 0)
                        usedIds.Add(part.EntityID);
                    else if (entry is MSBE.Region region && region.EntityID != 0)
                        usedIds.Add(region.EntityID);
                    else if (entry is MSBE.Event evt && evt.EntityID != 0)
                        usedIds.Add(evt.EntityID);
                }
            }
        }

        uint baseEntityId = DeriveEnemyBaseEntityId(mapId);
        uint candidate = baseEntityId;
        while (usedIds.Contains(candidate))
            candidate++;

        return candidate;
    }

    public static MSBE.Part.Enemy BuildEnemyPart(
        MSBE msb,
        string mapId,
        EREnemyPlacementRequest request,
        out uint assignedEntityId)
    {
        ArgumentNullException.ThrowIfNull(msb);
        ArgumentNullException.ThrowIfNull(request);

        var chrId = NormalizeChrId(request.ChrId);
        if (!msb.Models.Enemies.Any(m => string.Equals(m.Name, chrId, StringComparison.OrdinalIgnoreCase)))
        {
            msb.Models.Enemies.Add(new MSBE.Model.Enemy
            {
                Name = chrId,
                SibPath = $@"N:\GR\data\Model\chr\{chrId}\sib\{chrId}.sib"
            });
        }

        var collisionName = ResolveNearestCollisionName(
            msb.Parts.Collisions,
            request.Position,
            request.PreferredCollisionPartName);

        var existingParts = msb.Parts.GetEntries().ToList();
        var usedNames = existingParts.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedInst = existingParts
            .OfType<MSBE.Part.Enemy>()
            .Where(p => string.Equals(p.ModelName, chrId, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.InstanceID)
            .ToHashSet();

        string partName = $"{chrId}_9999";
        for (int i = 0; i < 10000; i++)
        {
            var candidate = $"{chrId}_{i:D4}";
            if (!usedNames.Contains(candidate))
            {
                partName = candidate;
                break;
            }
        }

        int instanceId = 0;
        while (usedInst.Contains(instanceId))
            instanceId++;

        assignedEntityId = AllocateConflictFreeEntityId(msb, mapId);

        var part = ERAssetPlacementService.BuildEnemyPart(
            partName,
            chrId,
            request.Position,
            request.Rotation,
            request.Scale,
            request.NpcParamId,
            request.ThinkParamId,
            collisionName,
            instanceId);

        part.EntityID = assignedEntityId;
        part.TalkID = request.TalkId;
        msb.Parts.Enemies.Add(part);
        return part;
    }

    public static EREnemyPlacementResult PlaceEnemyInMap(
        MapEditorView view,
        MapContainer map,
        EREnemyPlacementRequest request)
    {
        var result = new EREnemyPlacementResult();
        if (view?.Project == null || map == null || request == null)
        {
            result.Error = "No active map or enemy placement request.";
            return result;
        }

        if (view.Project.Descriptor.ProjectType is not ProjectType.ER)
        {
            result.Error = "ER Enemy Importer only targets Elden Ring projects.";
            return result;
        }

        var chrId = NormalizeChrId(request.ChrId);
        if (string.IsNullOrEmpty(chrId))
        {
            result.Error = "Character ID cannot be empty (e.g. c4311).";
            return result;
        }

        try
        {
            if (ERPortedEnemy.Read(view.Project, chrId) is { } port)
            {
                var placement = ERPortPlacement.Add(view, map, port, request.Position, request.Rotation,
                    request.Scale, request.WorldSpace, ground: request.Ground);
                var placed = (MSBE.Part.Enemy)placement.PlacedEntities.Single().WrappedObject;
                result.Success = true;
                result.PartName = placed.Name;
                result.ModelName = placed.ModelName;
                result.EntityId = placed.EntityID;
                result.CollisionPartName = placed.CollisionPartName;
                result.Summary = placement.Message;
                return result;
            }
            var mapId = ERWorldCreatorConstants.NormalizeMapId(map.Name);
            var partName = ERCustomShapeBuilder.AllocateUniquePartName(map, chrId);

            var usedInst = map.Objects.OfType<MsbEntity>()
                .Select(e => e.WrappedObject as MSBE.Part.Enemy)
                .Where(p => p != null && string.Equals(p.ModelName, chrId, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.InstanceID)
                .ToHashSet();
            int instanceId = 0;
            while (usedInst.Contains(instanceId))
                instanceId++;

            var collisions = map.Objects.OfType<MsbEntity>()
                .Select(e => e.WrappedObject as MSBE.Part.Collision)
                .Where(c => c != null);
            var collisionName = ResolveNearestCollisionName(collisions, request.Position, request.PreferredCollisionPartName);

            var entityId = AllocateConflictFreeEntityId(map, mapId);
            var part = ERAssetPlacementService.BuildEnemyPart(
                partName,
                chrId,
                request.Position,
                request.Rotation,
                request.Scale,
                request.NpcParamId,
                request.ThinkParamId,
                collisionName,
                instanceId);
            part.EntityID = entityId;
            part.TalkID = request.TalkId;

            var entity = new MsbEntity(view.Universe, map, part, MsbEntityType.Part)
            {
                ModelName = chrId
            };
            view.ViewportActionManager.ExecuteAction(
                new EntAddAction(view, map, new List<MsbEntity> { entity }, map.RootObject));

            if (Smithbox.Instance?.HasRenderer == true)
            {
                entity.RefreshModel();
            }

            result.PartName = partName;
            result.ModelName = chrId;
            result.EntityId = entityId;
            result.CollisionPartName = collisionName ?? "";

            if (request.PullDependencies)
            {
                PullEnemyDependencies(view.Project, mapId, chrId, result);
            }

            result.Success = true;
            result.Summary = $"Spawned Enemy {partName} ({chrId}) | EntityID={entityId} | Collision={result.CollisionPartName} | Deps={result.ResolvedDependencies.Count}";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"Failed to place enemy '{chrId}': {ex.Message}";
            Smithbox.LogError(typeof(EREnemyImporterService), result.Error, ex);
            return result;
        }
    }

    public static EREnemyPlacementResult ReplaceSelectedEnemiesInMap(
        MapEditorView view,
        MapContainer map,
        IEnumerable<MsbEntity> selectedEnemies,
        EREnemyPlacementRequest request)
    {
        var result = new EREnemyPlacementResult();
        if (view?.Project == null || map == null || request == null)
        {
            result.Error = "No active map or enemy replacement request.";
            return result;
        }

        if (view.Project.Descriptor.ProjectType is not ProjectType.ER)
        {
            result.Error = "ER Enemy Importer only targets Elden Ring projects.";
            return result;
        }

        var chrId = NormalizeChrId(request.ChrId);
        if (string.IsNullOrEmpty(chrId))
        {
            result.Error = "Character ID cannot be empty (e.g. c4311).";
            return result;
        }

        var targets = (selectedEnemies ?? Enumerable.Empty<MsbEntity>())
            .Where(e => e?.WrappedObject is MSBE.Part.EnemyBase)
            .Distinct()
            .ToList();

        if (targets.Count == 0)
        {
            result.Error = "Select one or more Enemy parts in the map to replace.";
            return result;
        }

        try
        {
            var actions = new List<ViewportAction>();
            foreach (var ent in targets)
            {
                var partActions = new List<ViewportAction>();
                void AddChange(string propName, object val)
                {
                    var act = ent.GetPropertyChangeAction(ent, propName, val);
                    if (act != null)
                        partActions.Add(act);
                }

                AddChange("ModelName", chrId);
                AddChange("NPCParamID", request.NpcParamId);
                AddChange("ThinkParamID", request.ThinkParamId);
                AddChange("TalkID", request.TalkId);

                if (partActions.Count > 0)
                {
                    actions.Add(new ViewportCompoundAction(partActions));
                }
            }

            if (actions.Count > 0)
            {
                view.ViewportActionManager.ExecuteAction(new ViewportCompoundAction(actions));
            }

            if (Smithbox.Instance?.HasRenderer == true)
            {
                foreach (var ent in targets)
                {
                    ent.RefreshModel();
                }
            }

            var mapId = ERWorldCreatorConstants.NormalizeMapId(map.Name);
            if (request.PullDependencies)
            {
                PullEnemyDependencies(view.Project, mapId, chrId, result);
            }

            var firstPart = (MSBE.Part.EnemyBase)targets[0].WrappedObject;
            result.PartName = targets[0].Name ?? firstPart.Name ?? chrId;
            result.ModelName = chrId;
            result.EntityId = firstPart.EntityID;
            result.CollisionPartName = firstPart.CollisionPartName ?? "";
            result.Success = true;
            result.Summary = $"Replaced {targets.Count} enemy part(s) with {chrId} (NpcParam={request.NpcParamId}, ThinkParam={request.ThinkParamId}) | Deps={result.ResolvedDependencies.Count}";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"Failed to replace enemy '{chrId}': {ex.Message}";
            Smithbox.LogError(typeof(EREnemyImporterService), result.Error, ex);
            return result;
        }
    }

    public static void PullEnemyDependencies(
        ProjectEntry project,
        string mapId,
        string chrId,
        EREnemyPlacementResult result)
    {
        if (project?.VFS?.FS == null || result == null)
            return;

        var normChr = NormalizeChrId(chrId);
        var normMapId = ERWorldCreatorConstants.NormalizeMapId(mapId);

        // Vanilla game archives automatically streamed by Elden Ring when chr model + AI/VFX exist
        var candidateList = new List<string>
        {
            $"/chr/{normChr}.chrbnd.dcx",
            $"/chr/{normChr}.anibnd.dcx",
            $"/chr/{normChr}.behbnd.dcx",
            $"/chr/{normChr}_h.texbnd.dcx",
            $"/chr/{normChr}_l.texbnd.dcx",
            $"/chr/{normChr}.texbnd.dcx",
            $"/action/script/{normChr}.hks",
            "/script/aicommon.luabnd.dcx",
            $"/script/{normChr}.luabnd.dcx",
            "/sfx/sfxbnd_commoneffects.ffxbnd.dcx",
            $"/sfx/sfxbnd_{normChr}.ffxbnd.dcx"
        };

        // Shared base character fallback (e.g. c4354 -> c4350 shares anibnd/texbnd/ffxbnd)
        if (normChr.Length == 5 && normChr[0] == 'c' && char.IsDigit(normChr[4]) && normChr[4] != '0')
        {
            var baseChr = normChr[..4] + "0";
            candidateList.Add($"/chr/{baseChr}.anibnd.dcx");
            candidateList.Add($"/chr/{baseChr}_h.texbnd.dcx");
            candidateList.Add($"/chr/{baseChr}_l.texbnd.dcx");
            candidateList.Add($"/sfx/sfxbnd_{baseChr}.ffxbnd.dcx");
        }

        foreach (var vfsPath in candidateList.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (project.VFS.FS.FileExists(vfsPath))
                result.ResolvedDependencies.Add(vfsPath);
        }

        // If map-specific script/VFX overrides don't yet exist in ProjectFS, verify fallback coverage
        if (!result.ResolvedDependencies.Any(p => p.EndsWith(".chrbnd.dcx", StringComparison.OrdinalIgnoreCase)))
        {
            result.Warnings.Add($"Archive /chr/{normChr}.chrbnd.dcx was not found in active VFS; ensure game data is unpacked/mounted.");
        }

        // Copy map-specific Lua/VFX starter bundle only when a mod-local source script needs explicit binding
        var mapLuaVfs = $"/script/{normMapId}.luabnd.dcx";
        if (!project.VFS.ProjectFS.FileExists(mapLuaVfs) && project.VFS.FS.FileExists(mapLuaVfs))
        {
            var data = project.VFS.FS.ReadFile(mapLuaVfs);
            if (data != null && data.Value.Length > 0)
            {
                project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(mapLuaVfs), data.Value.ToArray());
                result.CopiedDependencies.Add(mapLuaVfs);
            }
        }
    }

    private static string NormalizeChrId(string chrId)
    {
        var trimmed = (chrId ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(trimmed))
            return "";
        return trimmed.StartsWith('c') ? trimmed : $"c{trimmed}";
    }

    private static uint DeriveEnemyBaseEntityId(string mapId)
    {
        if (ERWorldCreatorConstants.TryParseMapId(mapId, out var aa, out var bb, out var cc, out _))
        {
            if (aa == 60 || aa == 61)
                return (aa == 61 ? 2_000_000_000u : 1_000_000_000u) + (uint)(bb * 100 + cc) * 10_000u + 200u;

            return (uint)(aa * 100 + bb) * 10_000u + 200u;
        }

        return 100_200u;
    }

    private static string ResolveNearestCollisionName(
        IEnumerable<MSBE.Part.Collision> collisions,
        Vector3 position,
        string preferredName)
    {
        var list = collisions?.ToList() ?? new List<MSBE.Part.Collision>();
        if (list.Count == 0)
            return null;

        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            var match = list.FirstOrDefault(c => string.Equals(c.Name, preferredName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match != null)
                return match.Name;
        }

        return list
            .OrderBy(c => Vector3.DistanceSquared(c.Position, position))
            .First()
            .Name;
    }
}
