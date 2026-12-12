using Andre.Formats;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.ParamEditor;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed record ERAttackProjectilePreset(
    string Name,
    int BulletParamId,
    string Description);

public sealed record ERAttackBulletEventInfo(
    int EventIndex,
    float StartTime,
    float EndTime,
    int DummyPolyId,
    int BehaviorJudgeId,
    int ResolvedBulletId);

public sealed record ERCharacterAttackAnimInfo(
    long AnimId,
    string AnimFileName,
    List<ERAttackBulletEventInfo> BulletEvents,
    int MeleeHitCount);

public sealed record ERPortedCharacterProfile(
    string ChrId,
    int ChrNum,
    int NpcParamId,
    int ThinkParamId,
    int BattleGoalId,
    int BehaviorVariationId,
    string LuaBndVfsPath,
    string HksVfsPath,
    List<short> DummyPolyIds,
    List<ERCharacterAttackAnimInfo> AttackAnims);

/// <summary>
/// Per-character customization service for ported custom ER characters:
/// inspects separate IDs, injects/removes custom projectile/fire-breath TAE EventType 2
/// events wired to isolated BehaviorParam bullet rows, and generates Lua 5.0 AI snippets.
/// </summary>
public static class ERCharacterAttackScriptService
{
    public static readonly ERAttackProjectilePreset[] ProjectilePresets =
    [
        new("Dragon Fire Breath (Forward Stream)", 4500110, "Flying Dragon forward fire breath stream (Bullet 4500110)."),
        new("Crucible Fire Breath (Sweeping)", 2500210, "Crucible Knight sweeping fire breath (Bullet 2500210)."),
        new("Giantsflame Fireball (Explosive)", 10610000, "Giantsflame Take Thee giant explosive fireball (Bullet 10610000)."),
        new("Godskin Black Fireball", 3560260, "Godskin Apostle black flame projectile (Bullet 3560260)."),
        new("Magma Shot (Lava Glob)", 10480000, "Explosive magma projectile (Bullet 10480000)."),
        new("Dragonfire Breath", 10700000, "Dragonfire incantation breath (Bullet 10700000)."),
        new("Dragonice Frost Breath", 10702000, "Dragonice frost breath (Bullet 10702000)."),
        new("Bayle Flame-Lightning", 205120100, "Bayle the Dread flame-lightning burst (Bullet 205120100).")
    ];

    public static List<string> ListPortedProjectCharacters(ProjectEntry project)
    {
        var list = new List<string>();
        var projectFs = project?.VFS?.ProjectFS;
        if (projectFs == null || !projectFs.DirectoryExists("/chr"))
            return list;

        var dir = projectFs.GetDirectory("/chr");
        if (dir == null)
            return list;

        foreach (var fileName in dir.EnumerateFileNames())
        {
            if (!fileName.EndsWith(".chrbnd.dcx", StringComparison.OrdinalIgnoreCase))
                continue;

            var chrId = fileName[..^".chrbnd.dcx".Length].ToLowerInvariant();
            if (chrId.StartsWith('c') && chrId.Length >= 5)
                list.Add(chrId);
        }

        return list
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static byte[] BuildErInvokeBulletEventBytes(int dummyPolyId, int behaviorJudgeId)
    {
        var bytes = new byte[32];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), dummyPolyId);
        BitConverter.TryWriteBytes(bytes.AsSpan(4, 4), 0);
        BitConverter.TryWriteBytes(bytes.AsSpan(8, 4), behaviorJudgeId);
        BitConverter.TryWriteBytes(bytes.AsSpan(12, 4), 0);
        BitConverter.TryWriteBytes(bytes.AsSpan(16, 4), 0x00FFFFFF);
        return bytes;
    }

    public static ERPortedCharacterProfile InspectPortedCharacter(ProjectEntry project, string chrId)
    {
        var normChr = ERCrossGameCharacterPortService.NormalizeChrId(chrId);
        int chrNum = int.TryParse(normChr.TrimStart('c'), out int parsed) ? parsed : 8500;
        var saved = ERPortedEnemy.Read(project, normChr);
        int npcParamId = saved?.NpcId ?? chrNum * 10000;
        int thinkParamId = saved?.ThinkId ?? chrNum * 10000;
        int battleGoalId = saved?.Goal ?? chrNum * 100;
        int behaviorVarId = chrNum * 10;

        var paramsByName = project?.Handler?.ParamData?.PrimaryBank?.Params;
        if (paramsByName != null)
        {
            if (paramsByName.TryGetValue("NpcParam", out var npcParam))
            {
                var npcRow = npcParam.Rows.FirstOrDefault(r => r.ID == npcParamId);
                if (npcRow != null && npcRow["behaviorVariationId"] is { } bvCell && bvCell.Value != null)
                {
                    int val = Convert.ToInt32(bvCell.Value, CultureInfo.InvariantCulture);
                    if (val > 0)
                        behaviorVarId = val;
                }
            }

            if (paramsByName.TryGetValue("NpcThinkParam", out var thinkParam))
            {
                var thinkRow = thinkParam.Rows.FirstOrDefault(r => r.ID == thinkParamId);
                if (thinkRow != null && thinkRow["battleGoalID"] is { } bgCell && bgCell.Value != null)
                {
                    int val = Convert.ToInt32(bgCell.Value, CultureInfo.InvariantCulture);
                    if (val > 0)
                        battleGoalId = val;
                }
            }
        }

        var luaVfs = $"/script/{battleGoalId:D6}_battle.luabnd.dcx";
        var hksVfs = $"/action/script/{normChr}.hks";
        var fs = project?.VFS?.ProjectFS ?? project?.VFS?.FS;
        if (fs == null || string.IsNullOrEmpty(normChr))
        {
            return new ERPortedCharacterProfile(normChr, chrNum, npcParamId, thinkParamId, battleGoalId, behaviorVarId, luaVfs, hksVfs, [], []);
        }

        var dummyIds = new List<short>();
        var chrVfs = $"/chr/{normChr}.chrbnd.dcx";
        if (fs.FileExists(chrVfs))
        {
            try
            {
                var rawChr = fs.ReadFile(chrVfs);
                if (rawChr != null && rawChr.Value.Length > 0)
                {
                    using var cb = BND4.Read(rawChr.Value.ToArray());
                    var flverFile = cb.Files.FirstOrDefault(f => f.Name.EndsWith(".flver", StringComparison.OrdinalIgnoreCase));
                    if (flverFile != null)
                    {
                        var flver = FLVER2.Read(flverFile.Bytes.ToArray());
                        if (flver.Dummies != null)
                        {
                            dummyIds = flver.Dummies
                                .Select(d => d.ReferenceID)
                                .Distinct()
                                .OrderBy(id => id)
                                .ToList();
                        }
                    }
                }
            }
            catch
            {
                // Ignore malformed FLVER read while inspecting profile
            }
        }

        Param behParam = null;
        paramsByName?.TryGetValue("BehaviorParam", out behParam);

        var attacks = new List<ERCharacterAttackAnimInfo>();
        var aniVfs = $"/chr/{normChr}.anibnd.dcx";
        if (fs.FileExists(aniVfs))
        {
            try
            {
                var rawAni = fs.ReadFile(aniVfs);
                if (rawAni != null && rawAni.Value.Length > 0)
                {
                    using var ab = BND4.Read(rawAni.Value.ToArray());
                    var seenAnimIds = new HashSet<long>();
                    foreach (var f in ab.Files.Where(x => x.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)))
                    {
                        var tae = TAE.Read(f.Bytes.ToArray());
                        foreach (var a in tae.Animations)
                        {
                            bool isAttack = (a.ID >= 3000 && a.ID <= 3099)
                                || (a.Events != null && a.Events.Any(e => e.Type is 1 or 2));
                            if (!isAttack || !seenAnimIds.Add(a.ID))
                                continue;

                            var bullets = new List<ERAttackBulletEventInfo>();
                            int meleeCount = 0;
                            int bulletIdx = 0;
                            if (a.Events != null)
                            {
                                foreach (var ev in a.Events)
                                {
                                    if (ev.Type == 1)
                                    {
                                        meleeCount++;
                                    }
                                    else if (ev.Type == 2)
                                    {
                                        var bs = ev.GetParameterBytes(false);
                                        int dmy = bs.Length >= 4 ? BitConverter.ToInt32(bs, 0) : -1;
                                        int judgeId = bs.Length >= 12 ? BitConverter.ToInt32(bs, 8) : -1;
                                        int resolvedBullet = -1;
                                        if (behParam != null && judgeId >= 0)
                                        {
                                            int behId = 200000000 + behaviorVarId * 1000 + judgeId;
                                            var bRow = behParam.Rows.FirstOrDefault(r => r.ID == behId);
                                            if (bRow != null && bRow["refId"] is { } refCell && refCell.Value != null)
                                                resolvedBullet = Convert.ToInt32(refCell.Value, CultureInfo.InvariantCulture);
                                        }

                                        bullets.Add(new ERAttackBulletEventInfo(bulletIdx++, ev.StartTime, ev.EndTime, dmy, judgeId, resolvedBullet));
                                    }
                                }
                            }

                            attacks.Add(new ERCharacterAttackAnimInfo(a.ID, a.AnimFileName ?? $"a000_{a.ID:D6}.hkt", bullets, meleeCount));
                        }
                    }

                    attacks = attacks.OrderBy(a => a.AnimId).ToList();
                }
            }
            catch
            {
                // Ignore malformed anibnd during UI inspection
            }
        }

        string existingLuaVfs = fs.FileExists(luaVfs) ? luaVfs : "";
        string existingHksVfs = fs.FileExists(hksVfs) ? hksVfs : "";

        return new ERPortedCharacterProfile(
            normChr, chrNum, npcParamId, thinkParamId,
            battleGoalId, behaviorVarId, existingLuaVfs, existingHksVfs,
            dummyIds, attacks);
    }

    public static (bool Success, string Message, int AssignedJudgeId) AddAttackBulletEvent(
        ProjectEntry project,
        string chrId,
        long attackAnimId,
        float startTime,
        float endTime,
        int dummyPolyId,
        int bulletParamId,
        int requestedJudgeId = -1)
    {
        if (project?.VFS?.ProjectFS == null)
            return (false, "No writable Elden Ring project loaded.", -1);
        if (bulletParamId <= 0)
            return (false, "BulletParam ID must be positive.", -1);

        var normChr = ERCrossGameCharacterPortService.NormalizeChrId(chrId);
        if (string.IsNullOrEmpty(normChr))
            return (false, "Invalid target ChrID.", -1);

        var aniVfs = $"/chr/{normChr}.anibnd.dcx";
        if (!project.VFS.ProjectFS.FileExists(aniVfs))
            return (false, $"Character archive '{aniVfs}' was not found in the mod project.", -1);

        var aniBytes = project.VFS.ProjectFS.ReadFile(aniVfs);
        if (aniBytes == null || aniBytes.Value.Length == 0)
            return (false, $"Failed to read '{aniVfs}'.", -1);

        int chrNum = int.TryParse(normChr.TrimStart('c'), out int parsedChr) ? parsedChr : 8500;
        int npcParamId = ERPortedEnemy.Read(project, normChr)?.NpcId ?? chrNum * 10000;
        int behaviorVarId = chrNum * 10;

        var paramsByName = project.Handler?.ParamData?.PrimaryBank?.Params;
        if (paramsByName != null && paramsByName.TryGetValue("NpcParam", out var npcParam))
        {
            var npcRow = npcParam.Rows.FirstOrDefault(r => r.ID == npcParamId);
            if (npcRow != null && npcRow["behaviorVariationId"] is { } bvCell && bvCell.Value != null)
            {
                int existingBv = Convert.ToInt32(bvCell.Value, CultureInfo.InvariantCulture);
                if (existingBv > 0)
                    behaviorVarId = existingBv;
            }
        }

        using var aniBnd = BND4.Read(aniBytes.Value.ToArray());
        TAE targetTae = null;
        BinderFile targetTaeFile = null;
        TAE.Animation targetAnim = null;
        var usedJudgeIds = new HashSet<int>();

        foreach (var f in aniBnd.Files.Where(x => x.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)))
        {
            var parsedTae = TAE.Read(f.Bytes.ToArray());
            foreach (var a in parsedTae.Animations)
            {
                if (a.Events != null)
                {
                    foreach (var ev in a.Events)
                    {
                        if (ev.Type is 1 or 2)
                        {
                            var bs = ev.GetParameterBytes(false);
                            if (bs != null && bs.Length >= 12)
                                usedJudgeIds.Add(BitConverter.ToInt32(bs, 8));
                        }
                    }
                }

                if (targetAnim == null && a.ID == attackAnimId)
                {
                    targetTae = parsedTae;
                    targetTaeFile = f;
                    targetAnim = a;
                }
            }
        }

        if (targetAnim == null || targetTae == null || targetTaeFile == null)
            return (false, $"Attack animation {attackAnimId} was not found in '{aniVfs}'.", -1);

        int assignedJudgeId = requestedJudgeId >= 0 ? requestedJudgeId : 500;
        if (requestedJudgeId < 0)
        {
            while (usedJudgeIds.Contains(assignedJudgeId) && assignedJudgeId < 999)
                assignedJudgeId++;
        }

        float safeStart = MathF.Max(0f, startTime);
        float safeEnd = MathF.Max(safeStart + 0.10f, endTime);

        targetAnim.Events ??= [];
        targetAnim.EventGroups ??= [];

        var evGroup = new TAE.EventGroup(2);
        targetAnim.EventGroups.Add(evGroup);
        var bulletEvent = new TAE.Event(
            safeStart,
            safeEnd,
            2,
            0,
            BuildErInvokeBulletEventBytes(dummyPolyId, assignedJudgeId),
            false)
        {
            Group = evGroup
        };

        targetAnim.Events.Add(bulletEvent);
        targetAnim.Events = targetAnim.Events.OrderBy(e => e.StartTime).ToList();

        targetTaeFile.Bytes = targetTae.Write(DCX.Type.None);
        aniBnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
        project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(aniVfs), aniBnd.Write());

        bool behUpdated = false;
        if (paramsByName != null && paramsByName.TryGetValue("BehaviorParam", out var behParam) && behParam.Rows.Count > 0)
        {
            int behRowId = 200000000 + behaviorVarId * 1000 + assignedJudgeId;
            int tmplRowId = behParam.Rows.FirstOrDefault(r => r.ID >= 200000000 && r["refType"] is { } c && c.Value is byte rt && rt == 1)?.ID
                ?? behParam.Rows[0].ID;

            var row = ERCrossGameCharacterPortService.GetOrCreateClonedRow(
                behParam,
                behRowId,
                $"Ported {normChr} Bullet {assignedJudgeId}",
                tmplRowId);
            ERCrossGameCharacterPortService.SetCellIfExists(row, "variationId", behaviorVarId);
            ERCrossGameCharacterPortService.SetCellIfExists(row, "behaviorJudgeId", assignedJudgeId);
            ERCrossGameCharacterPortService.SetCellIfExists(row, "refType", (byte)1);
            ERCrossGameCharacterPortService.SetCellIfExists(row, "refId", bulletParamId);
            ParamDirtyTracker.MarkDirty(behParam);

            if (paramsByName.TryGetValue("NpcParam", out var npcP))
            {
                var npcRow = npcP.Rows.FirstOrDefault(r => r.ID == npcParamId);
                if (npcRow != null)
                {
                    ERCrossGameCharacterPortService.SetCellIfExists(npcRow, "behaviorVariationId", behaviorVarId);
                    ParamDirtyTracker.MarkDirty(npcP);
                }
            }

            behUpdated = true;
        }

        string paramNote = behUpdated
            ? $"BehaviorParam[{200000000 + behaviorVarId * 1000 + assignedJudgeId}] -> Bullet {bulletParamId}"
            : "BehaviorParam unavailable (open Param Editor & re-apply if needed)";

        return (true, $"Added Bullet {bulletParamId} (DummyPoly {dummyPolyId}, Judge {assignedJudgeId}) to {normChr} anim {attackAnimId} [{safeStart:F2}s..{safeEnd:F2}s] | {paramNote}.", assignedJudgeId);
    }

    public static (bool Success, string Message) RemoveAttackBulletEvent(
        ProjectEntry project,
        string chrId,
        long attackAnimId,
        int bulletEventIndex)
    {
        if (project?.VFS?.ProjectFS == null)
            return (false, "No writable Elden Ring project loaded.");

        var normChr = ERCrossGameCharacterPortService.NormalizeChrId(chrId);
        var aniVfs = $"/chr/{normChr}.anibnd.dcx";
        if (!project.VFS.ProjectFS.FileExists(aniVfs))
            return (false, $"Character archive '{aniVfs}' was not found in the mod project.");

        var aniBytes = project.VFS.ProjectFS.ReadFile(aniVfs);
        if (aniBytes == null || aniBytes.Value.Length == 0)
            return (false, $"Failed to read '{aniVfs}'.");

        using var aniBnd = BND4.Read(aniBytes.Value.ToArray());
        foreach (var f in aniBnd.Files.Where(x => x.Name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase)))
        {
            var tae = TAE.Read(f.Bytes.ToArray());
            var anim = tae.Animations.FirstOrDefault(a => a.ID == attackAnimId);
            if (anim?.Events == null)
                continue;

            int curIdx = 0;
            for (int i = 0; i < anim.Events.Count; i++)
            {
                if (anim.Events[i].Type != 2)
                    continue;

                if (curIdx == bulletEventIndex)
                {
                    anim.Events.RemoveAt(i);
                    f.Bytes = tae.Write(DCX.Type.None);
                    aniBnd.Files.Sort((a, b) => a.ID.CompareTo(b.ID));
                    project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(aniVfs), aniBnd.Write());
                    return (true, $"Removed bullet event #{bulletEventIndex} from {normChr} anim {attackAnimId}.");
                }
                curIdx++;
            }
        }

        return (false, $"Bullet event #{bulletEventIndex} on anim {attackAnimId} was not found.");
    }

    public static string BuildRangedAttackAiSnippet(int attackAnimId, float minDist = 6.0f, float maxDist = 18.0f)
    {
        return FormattableString.Invariant(
$@"    -- Mid-range custom attack / fire spit ({attackAnimId})
    if targetDist >= {minDist:F2} and targetDist <= {maxDist:F2} then
        goal:AddSubGoal(GOAL_COMMON_AttackTunableSpin, 10.0, {attackAnimId}, TARGET_ENE_0, 999, 1.5, 90, 0, 0)
        goal:AddSubGoal(GOAL_COMMON_Wait, 0.8, TARGET_ENE_0, 0, 0, 0)
        return
    end");
    }

    public static string BuildPhase2HpThresholdSnippet(int phase2AttackAnimId, float hpRatio = 0.50f)
    {
        return FormattableString.Invariant(
$@"    -- Phase 2 HP threshold behavior (<= {hpRatio * 100f:F0}% HP)
    if arg1:GetHpRate(TARGET_SELF) <= {hpRatio:F2} and arg1:GetNumber(0) == 0 then
        arg1:SetNumber(0, 1)
        goal:AddSubGoal(GOAL_COMMON_AttackTunableSpin, 10.0, {phase2AttackAnimId}, TARGET_ENE_0, 999, 1.5, 90, 0, 0)
        return
    end");
    }
}
