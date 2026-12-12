using Andre.Formats;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.ParamEditor;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

// Persist the IDs the user actually selected. They need not be the ones derived from the model number.
internal sealed record ERPortedEnemy(string Character, int NpcId, int ThinkId, int Goal, int[] Judges, bool HasParams,
    string[] Outputs)
{
    internal static string PathFor(string chr) => $"/.smithbox/er_ports/{chr}.json";

    public static ERPortedEnemy Read(ProjectEntry project, string chr)
    {
        var fs = project?.VFS?.ProjectFS;
        if (fs == null || string.IsNullOrEmpty(chr) || !fs.FileExists(PathFor(chr)))
            return null;
        var entry = JsonSerializer.Deserialize<ERPortedEnemy>(fs.ReadFileOrThrow(PathFor(chr)).Span);
        if (entry?.Character != chr || entry.NpcId <= 0 || entry.ThinkId <= 0 || entry.Goal <= 0 ||
            entry.Judges == null || entry.Outputs == null)
            throw new InvalidDataException($"Invalid port metadata in {PathFor(chr)}.");
        return entry;
    }

    // Only the changed rows are copied to the live bank. Serializing the entire live bank would
    // silently save unrelated editor changes, including work on other rows of the same table.
    internal Action StageParams(ProjectEntry project, ERPortFileBatch batch, ERCharacterPortRequest request,
        ERCharacterPortResult result, ERCharacterBodyMetrics metrics, HashSet<int> masks, short[] dummyIds, ERPortedEnemy prior)
    {
        if (prior != null && prior.HasParams != HasParams)
            throw new InvalidOperationException("Choose a new character ID when switching between a model export and an enemy with params.");
        if (prior != null)
        {
            var owned = prior.Outputs.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var requested = Outputs.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!owned.SetEquals(requested))
            {
                // Older imports can be missing both texture binders. A repair may add the
                // complete pair, but it cannot claim existing files or abandon prior outputs.
                string[] textures = [$"/chr/{Character}_h.texbnd.dcx", $"/chr/{Character}_l.texbnd.dcx"];
                if (!request.AllowOverwriteExistingId || owned.Overlaps(textures) ||
                    !requested.SetEquals(owned.Concat(textures)))
                    throw new InvalidOperationException("The new export would change the set of character files. Use a free ID to preserve existing files.");
                batch.RequireNewFiles(textures);
            }
        }
        batch.Add(PathFor(Character), JsonSerializer.SerializeToUtf8Bytes(this));
        if (!HasParams)
            return batch.Commit;

        var bank = project.Handler?.ParamData?.PrimaryBank;
        if (bank?.Params == null || bank._pendingUpgrade)
            throw new InvalidOperationException("Open the ER Param Editor and finish loading or upgrading regulation.bin before porting.");

        int n = int.Parse(Character[1..]);
        var targets = new Dictionary<string, int[]>
        {
            ["NpcParam"] = [NpcId],
            ["NpcThinkParam"] = [ThinkId],
            ["ChrModelParam"] = [n],
            ["BehaviorParam"] = Judges.Select(j => 200000000 + n * 10000 + j).ToArray(),
            ["AtkParam_Npc"] = Judges.Select(j => n * 1000 + j).ToArray()
        };
        var original = project.VFS.ProjectFS.ReadFile("regulation.bin")?.ToArray();
        var source = original ?? project.VFS.FS?.ReadFile("regulation.bin")?.ToArray()
            ?? project.VFS.VanillaFS?.ReadFile("regulation.bin")?.ToArray();
        if (source == null)
            throw new FileNotFoundException("Missing ER regulation.bin in project and game. Check the game's data directory.");

        using var regulation = SFUtil.DecryptERRegulation(source);
        if (ulong.Parse(regulation.Version) != bank.ParamVersion)
            throw new InvalidDataException("The ER regulation version changed. Reload the project before importing.");
        var tables = new Dictionary<string, Param>();
        var revisions = new Dictionary<Param, long>();
        var edits = new List<(Param Table, int Id, Param.Row Row)>();

        foreach (var (key, ids) in targets)
        {
            if (!bank.Params.TryGetValue(key, out var live) || live.AppliedParamdef == null)
                throw new InvalidDataException($"Load {key} with the ER ParamDefs before importing.");
            revisions[live] = ParamDirtyTracker.GetVersion(live);
            var table = Param.Read(Entry(regulation, key).Bytes.ToArray());
            table.ApplyParamdef(live.AppliedParamdef, bank.ParamVersion);
            if (table.RowSize != live.RowSize || table.Rows.Count == 0)
                throw new InvalidDataException($"Missing or incompatible {key} template rows. Reload the ER project.");
            foreach (var id in ids)
            {
                bool existing = table.ContainsRow(id) || live.ContainsRow(id);
                bool owned = prior != null && (key is not ("BehaviorParam" or "AtkParam_Npc") || prior.Judges.Contains(id % 1000));
                if (existing && !owned)
                    throw new InvalidOperationException($"{key}[{id}] already exists. Choose a free ID.");
                if (existing && ParamDirtyTracker.IsDirty(live))
                    throw new InvalidOperationException($"Save pending {key} edits before replacing this character.");
            }
            tables.Add(key, table);
        }
        if (tables["NpcThinkParam"].Rows.Any(r => r.ID != ThinkId && Convert.ToInt32(r["battleGoalID"].Value.Value) == Goal))
            throw new InvalidOperationException($"Battle goal {Goal} is assigned to another NPC.");
        if (!tables["NpcParam"].ContainsRow(request.ParamTemplate.TemplateNpcParamId)
            || !tables["NpcThinkParam"].ContainsRow(request.ParamTemplate.TemplateThinkParamId))
            throw new InvalidDataException($"Missing NPC or think row for {request.ParamTemplate.Name}. Choose another template.");

        result.UpdatedParams.AddRange(ERCrossGameCharacterPortService.ScaffoldEnemyParams(tables, Character,
            NpcId, ThinkId, request.ParamTemplate, usedModelMasks: masks, bodyMetrics: metrics,
            taeAttackJudgeIds: Judges, battleGoalIdOverride: Goal));
        ERCrossGameCharacterPortService.BindAttackHitPoints(
            targets["AtkParam_Npc"].Select(id => tables["AtkParam_Npc"][id]), dummyIds, result);
        foreach (var (name, ids) in targets)
        {
            if (ids.Length == 0) continue;
            var table = tables[name];
            table.Rows = table.Rows.OrderBy(r => r.ID).ToList();
            Entry(regulation, name).Bytes = table.Write();
        }
        var encrypted = SFUtil.EncryptERRegulation(regulation, ERWorldCreatorConstants.ErDcxType);
        using var reopened = SFUtil.DecryptERRegulation(encrypted);
        foreach (var (key, ids) in targets)
        {
            if (ids.Length == 0) continue;
            var check = Param.Read(Entry(reopened, key).Bytes.ToArray());
            check.ApplyParamdef(tables[key].AppliedParamdef, bank.ParamVersion);
            foreach (var id in ids)
            {
                var row = check.Rows.Single(r => r.ID == id);
                if (!row.DataEquals(tables[key][id]))
                    throw new InvalidDataException($"Failed to round-trip {key}[{id}].");
                edits.Add((bank.Params[key], id, row));
            }
        }
        batch.AddRegulation(encrypted, original);

        return () =>
        {
            if (project.Handler?.ParamData?.PrimaryBank != bank ||
                revisions.Any(pair => ParamDirtyTracker.GetVersion(pair.Key) != pair.Value))
                throw new InvalidOperationException("Param data changed during import. Retry with the current project.");
            // Allocate the rows before publishing so layout or conversion errors leave the project intact.
            var prepared = edits.Select(edit => (edit.Table, edit.Id, Row: new Param.Row(edit.Row, edit.Table))).ToList();
            batch.Commit();
            foreach (var (table, id, row) in prepared)
            {
                if (table[id] is { } existing)
                    table.RemoveRow(existing);
                int index = 0;
                while (index < table.Rows.Count && table.Rows[index].ID < id) index++;
                table.InsertRow(index, row);
            }
        };
    }

    private static BinderFile Entry(BND4 binder, string key) =>
        binder.Files.SingleOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f.Name), key, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException($"ER regulation.bin is missing {key}.param.");
}

public static partial class ERCrossGameCharacterPortService
{
    // ScaffoldEnemyParams can clone the same template for hundreds of judges. Report a missing
    // point once per import while retaining the exact row and field changes in the port notes.
    public static void BindAttackHitPoints(IEnumerable<Param.Row> attacks, short[] dummyIds, ERCharacterPortResult result)
    {
        var missingIds = new HashSet<short>();
        var rowsByChange = new Dictionary<string, List<int>>();
        int replacements = 0, affectedRows = 0;
        foreach (var attack in attacks)
        {
            if (dummyIds.Length == 0)
                throw new InvalidDataException("No FLVER DummyPoly points for melee hits. Supply a character with hit points or export without params.");

            var changes = new List<string>();
            // The ER starter row can point to a separate model. Use the imported body instead.
            var source = attack["hitSourceType"].Value;
            if (Convert.ToByte(source.Value) != 1)
            {
                source.SetValue((byte)1);
                changes.Add("switched to body DummyPoly points");
            }

            int before = replacements;
            for (int i = 0; i < 16; i++)
            {
                if (Convert.ToSingle(attack[$"hit{i}_Radius"].Value.Value) <= 0) continue;
                for (int end = 1; end <= 2; end++)
                {
                    string field = $"hit{i}_DmyPoly{end}";
                    var cell = attack[field].Value;
                    short original = Convert.ToInt16(cell.Value);
                    // A negative second endpoint is a sphere, not a missing capsule endpoint.
                    if ((original < 0 && end == 2) || dummyIds.Contains(original))
                        continue;
                    short fallback = dummyIds[Math.Min(end - 1, dummyIds.Length - 1)];
                    cell.SetValue(fallback);
                    missingIds.Add(original);
                    replacements++;
                    changes.Add($"{field} {original} -> {fallback}");
                }
            }
            if (replacements > before) affectedRows++;
            if (changes.Count == 0) continue;
            string detail = string.Join(", ", changes);
            if (!rowsByChange.TryGetValue(detail, out var rows))
                rowsByChange[detail] = rows = new List<int>();
            rows.Add(attack.ID);
        }

        if (replacements > 0)
            result.Warnings.Add($"Missing DummyPoly IDs: {missingIds.Count}. Replaced references: {replacements}. " +
                $"Affected AtkParam_Npc rows: {affectedRows}. Check hit placement.");
        foreach (var (detail, rows) in rowsByChange)
            result.Notes.Add($"AtkParam_Npc[{string.Join(", ", RowRanges(rows))}]: {detail}.");

        static IEnumerable<string> RowRanges(List<int> rows)
        {
            rows.Sort();
            for (int i = 0; i < rows.Count; i++)
            {
                int first = rows[i];
                while (i + 1 < rows.Count && rows[i + 1] == rows[i] + 1) i++;
                yield return first == rows[i] ? first.ToString() : $"{first}-{rows[i]}";
            }
        }
    }
}
