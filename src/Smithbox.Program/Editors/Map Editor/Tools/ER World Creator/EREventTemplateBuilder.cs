using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public enum EREventTemplateKind
{
    BossEncounter = 0,
    AmbushTrigger = 1,
    InteractiveObject = 2,
    GraceAndWarp = 3,
    DuoBossIntroCutscene = 4
}

public sealed class ERBossEncounterTemplateSpec
{
    public long EventId { get; set; } = 10012800;
    public uint VictoryFlagId { get; set; } = 10010800;
    public uint FogWallAssetEntityId { get; set; } = 10011800;
    public uint TriggerRegionEntityId { get; set; } = 10012810;
    public uint BossEntityId { get; set; } = 10010200;
    public int BossNameTextId { get; set; } = 90010;
    public uint BgmParamId { get; set; } = 100000;
    public int RewardItemLotId { get; set; } = 10000;
}

public sealed class ERAmbushTemplateSpec
{
    public long EventId { get; set; } = 10012200;
    public uint TriggerFlagId { get; set; } = 10010250;
    public uint TriggerRegionEntityId { get; set; } = 10012210;
    public uint EnemyEntityId { get; set; } = 10010201;
    public bool DisableGravityAndCollision { get; set; } = true;
    public bool UseTriggerFlag { get; set; } = true;
}

public sealed class ERInteractiveObjectTemplateSpec
{
    public long EventId { get; set; } = 10012500;
    public uint FlagId { get; set; } = 10010500;
    public uint ObjectEntityId { get; set; } = 10011500;
    public uint TargetEntityId { get; set; } = 10011510;
    public int ActionButtonParamId { get; set; } = 9000;
    public int AnimationId { get; set; } = 1;
}

public sealed class ERGraceWarpTemplateSpec
{
    public long EventId { get; set; } = 10012950;
    public uint GraceFlagId { get; set; } = 10010950;
    public uint GraceAssetEntityId { get; set; } = 10011950;
    public bool IncludeSendingGateWarp { get; set; } = true;
    public uint SendingGateAssetEntityId { get; set; } = 10011960;
    public int ActionButtonParamId { get; set; } = 9000;
    public string TargetMapId { get; set; } = "m60_42_36_00";
    public uint TargetRegionEntityId { get; set; } = 1042360980;
    public int SubareaMessageId { get; set; } = -1;
}

public sealed class ERDuoBossIntroCutsceneSpec
{
    public long EventId { get; set; } = 1002800;
    public uint VictoryFlagId { get; set; } = 100800;
    public uint TriggerRegionEntityId { get; set; } = 1002810;
    public uint BayleEntityId { get; set; } = 1000202;
    public uint BayleStartRegionEntityId { get; set; } = 1002811;
    public uint BayleLandingRegionEntityId { get; set; } = 1002812;
    public int BayleFlyoverAnimId { get; set; } = 3025;
    public float BayleFlyoverSeconds { get; set; } = 10.5f;
    public int BayleFlyoverStrokes { get; set; } = 1;
    public int BaylePhase1SpEffectId { get; set; } = 20010825;
    public int BaylePhantomPhaseSpEffectId { get; set; } = 20010826;
    public int BaylePhase2FlagSpEffectId { get; set; } = 20010840;
    public int BayleNameTextId { get; set; } = 905120000;
    public uint RadahnEntityId { get; set; } = 1000200;
    public uint RadahnMeteorStartRegionEntityId { get; set; } = 1002813;
    public uint RockCircleRegionEntityId { get; set; } = 1002814;
    public int RadahnCombatUnlockSpEffectId { get; set; } = 20011576;
    public int RadahnMeteorAnimId { get; set; } = 3024;
    public float RadahnMeteorImpactDelaySeconds { get; set; } = 4.30f;
    public float RadahnMeteorPostImpactSeconds { get; set; } = 4.10f;
    public int MeteorImpactSfxId { get; set; } = 0;
    public int RadahnNameTextId { get; set; } = 905220000;
    public uint BgmParamId { get; set; } = 944000;
    public int CutsceneCameraId { get; set; } = 2200;
    public int CameraVibrationId { get; set; } = 105;
    public uint FogWallAssetEntityId { get; set; } = 0;
    public int RewardItemLotId { get; set; } = 0;
    public long RadahnMeteorRecoveryEventId { get; set; } = 1002801;
    public bool BayleJoinsBossFight { get; set; } = false;
    public bool LoopBayleFlyoverUntilExit { get; set; } = false;
}

/// <summary>
/// Milestone 4 (M4.3): Visual Event Template Builder generating clean, editable DarkScript3-compatible
/// EMEVD scripts for Boss Encounters, Ambush Triggers, Interactive Objects, and Grace / Sending Gate Warps.
/// </summary>
public static class EREventTemplateBuilder
{
    private static readonly Regex EventZeroRegex = new(
        @"Event\s*\(\s*0\s*,\s*(Default|Restart|End)\s*,\s*function\s*\([^)]*\)\s*\{",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static (string InitCall, string EventBlock) BuildBossEncounterTemplate(ERBossEncounterTemplateSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var init = $"    InitializeEvent(0, {spec.EventId}, 0);";
        var sb = new StringBuilder();
        sb.AppendLine($"// Boss Encounter (VictoryFlag={spec.VictoryFlagId}, Boss={spec.BossEntityId})");
        sb.AppendLine($"Event({spec.EventId}, Default, function() {{");
        sb.AppendLine($"    EndIfEventFlag(0, 1, 0, {spec.VictoryFlagId});");
        sb.AppendLine($"    ChangeAssetEnableState({spec.FogWallAssetEntityId}, 0);");
        sb.AppendLine($"    IfInOutsideArea(1, 1, 10000, {spec.TriggerRegionEntityId}, 1);");
        sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
        sb.AppendLine($"    ChangeAssetEnableState({spec.FogWallAssetEntityId}, 1);");
        sb.AppendLine($"    SetCharacterAIState({spec.BossEntityId}, 1);");
        sb.AppendLine($"    DisplayBossHealthBar(1, {spec.BossEntityId}, 0, {spec.BossNameTextId});");
        sb.AppendLine($"    SetBossBGM({spec.BgmParamId}, 1);");
        sb.AppendLine($"    IfCharacterDeadAlive(1, {spec.BossEntityId}, 1, 0, 1);");
        sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
        sb.AppendLine($"    SetBossBGM({spec.BgmParamId}, 0);");
        sb.AppendLine($"    DisplayBossHealthBar(0, {spec.BossEntityId}, 0, {spec.BossNameTextId});");
        sb.AppendLine($"    ChangeAssetEnableState({spec.FogWallAssetEntityId}, 0);");
        sb.AppendLine($"    HandleBossDefeatAndDisplayBanner({spec.BossEntityId}, 1);");
        sb.AppendLine($"    AwardItemLot({spec.RewardItemLotId});");
        sb.AppendLine($"    SetEventFlag(0, {spec.VictoryFlagId}, 1);");
        sb.AppendLine("});");

        return (init, sb.ToString());
    }

    public static (string InitCall, string EventBlock) BuildAmbushTemplate(ERAmbushTemplateSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var init = $"    InitializeEvent(0, {spec.EventId}, 0);";
        bool oneTime = spec.UseTriggerFlag && spec.TriggerFlagId > 0;
        var restBehavior = oneTime ? "Default" : "Restart";

        var sb = new StringBuilder();
        sb.AppendLine($"// Ambush / Spawn Trigger (Region={spec.TriggerRegionEntityId} -> Enemy={spec.EnemyEntityId})");
        sb.AppendLine($"Event({spec.EventId}, {restBehavior}, function() {{");
        if (oneTime)
            sb.AppendLine($"    EndIfEventFlag(0, 1, 0, {spec.TriggerFlagId});");
        sb.AppendLine($"    ChangeCharacterEnableState({spec.EnemyEntityId}, 0);");
        if (spec.DisableGravityAndCollision)
        {
            sb.AppendLine($"    SetCharacterGravity({spec.EnemyEntityId}, 0);");
            sb.AppendLine($"    ChangeCharacterCollisionState({spec.EnemyEntityId}, 0);");
        }
        sb.AppendLine($"    SetCharacterAIState({spec.EnemyEntityId}, 0);");
        sb.AppendLine($"    IfInOutsideArea(1, 1, 10000, {spec.TriggerRegionEntityId}, 1);");
        sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
        sb.AppendLine($"    ChangeCharacterEnableState({spec.EnemyEntityId}, 1);");
        if (spec.DisableGravityAndCollision)
        {
            sb.AppendLine($"    ChangeCharacterCollisionState({spec.EnemyEntityId}, 1);");
            sb.AppendLine($"    SetCharacterGravity({spec.EnemyEntityId}, 1);");
        }
        sb.AppendLine($"    SetCharacterAIState({spec.EnemyEntityId}, 1);");
        if (oneTime)
            sb.AppendLine($"    SetEventFlag(0, {spec.TriggerFlagId}, 1);");
        sb.AppendLine("});");

        return (init, sb.ToString());
    }

    public static (string InitCall, string EventBlock) BuildInteractiveObjectTemplate(ERInteractiveObjectTemplateSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var init = $"    InitializeEvent(0, {spec.EventId}, 0);";
        var sb = new StringBuilder();
        sb.AppendLine($"// Interactive Object (Lever/Door/Chest Object={spec.ObjectEntityId} -> Target={spec.TargetEntityId})");
        sb.AppendLine($"Event({spec.EventId}, Default, function() {{");
        sb.AppendLine($"    EndIfEventFlag(0, 1, 0, {spec.FlagId});");
        sb.AppendLine($"    IfActionButtonInArea(1, {spec.ActionButtonParamId}, {spec.ObjectEntityId});");
        sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
        sb.AppendLine($"    ReproduceAssetAnimation({spec.ObjectEntityId}, {spec.AnimationId});");
        sb.AppendLine($"    ChangeAssetEnableState({spec.TargetEntityId}, 0);");
        sb.AppendLine($"    SetEventFlag(0, {spec.FlagId}, 1);");
        sb.AppendLine("});");

        return (init, sb.ToString());
    }

    public static (string InitCall, string EventBlock) BuildGraceAndWarpTemplate(ERGraceWarpTemplateSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var init = spec.IncludeSendingGateWarp
            ? $"    RegisterBonfire({spec.GraceFlagId}, {spec.GraceAssetEntityId}, 0, 0, 0, 5);\r\n    InitializeEvent(0, {spec.EventId}, 0);"
            : $"    RegisterBonfire({spec.GraceFlagId}, {spec.GraceAssetEntityId}, 0, 0, 0, 5);";

        if (!spec.IncludeSendingGateWarp)
            return (init, "");

        byte aa = 60, bb = 42, cc = 36, dd = 0;
        if (ERWorldCreatorConstants.TryParseMapId(spec.TargetMapId, out var paa, out var pbb, out var pcc, out var pdd))
        {
            aa = paa;
            bb = pbb;
            cc = pcc;
            dd = pdd;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"// Sending Gate Warp ({spec.SendingGateAssetEntityId} -> {spec.TargetMapId} Region={spec.TargetRegionEntityId})");
        sb.AppendLine($"Event({spec.EventId}, Default, function() {{");
        sb.AppendLine($"    IfActionButtonInArea(1, {spec.ActionButtonParamId}, {spec.SendingGateAssetEntityId});");
        sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
        sb.AppendLine($"    WarpPlayer({aa}, {bb}, {cc}, {dd}, {spec.TargetRegionEntityId}, {spec.SubareaMessageId});");
        sb.AppendLine("});");

        return (init, sb.ToString());
    }

    public static (string InitCall, string EventBlock) BuildDuoBossIntroCutsceneTemplate(ERDuoBossIntroCutsceneSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var init = spec.RadahnMeteorRecoveryEventId > 0
            ? $"    InitializeEvent(0, {spec.EventId}, 0);\r\n    InitializeEvent(0, {spec.RadahnMeteorRecoveryEventId}, 0);"
            : $"    InitializeEvent(0, {spec.EventId}, 0);";
        var sb = new StringBuilder();
        var flySec = spec.BayleFlyoverSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        var impactSec = spec.RadahnMeteorImpactDelaySeconds.ToString("0.###", CultureInfo.InvariantCulture);
        var postImpactSec = spec.RadahnMeteorPostImpactSeconds.ToString("0.###", CultureInfo.InvariantCulture);

        var modeLabel = spec.BayleJoinsBossFight ? "Duo Boss Intro Cutscene + Fight" : "Prologue Intro Cutscene (Bayle Phantom Flyover -> Radahn Phase 2 Meteor Boss)";
        sb.AppendLine($"// {modeLabel} (Bayle={spec.BayleEntityId}, Radahn={spec.RadahnEntityId}, VictoryFlag={spec.VictoryFlagId})");
        sb.AppendLine($"Event({spec.EventId}, Default, function() {{");
        sb.AppendLine($"    EndIfEventFlag(0, 1, 0, {spec.VictoryFlagId});");
        sb.AppendLine($"    SetCharacterDisableOnHitUnload({spec.BayleEntityId}, 1);");
        sb.AppendLine($"    SetCharacterDisableOnHitUnload({spec.RadahnEntityId}, 1);");
        sb.AppendLine($"    SetCharacterFadeOnEnable({spec.BayleEntityId}, 1);");
        sb.AppendLine($"    ChangeCharacterEnableState({spec.BayleEntityId}, 0);");
        sb.AppendLine($"    ChangeCharacterEnableState({spec.RadahnEntityId}, 0);");
        sb.AppendLine($"    SetCharacterAIState({spec.BayleEntityId}, 0);");
        sb.AppendLine($"    SetCharacterAIState({spec.RadahnEntityId}, 0);");
        sb.AppendLine($"    SetCharacterImmortality({spec.BayleEntityId}, 1);");
        sb.AppendLine($"    SetCharacterImmortality({spec.RadahnEntityId}, 1);");
        if (spec.FogWallAssetEntityId > 0)
            sb.AppendLine($"    ChangeAssetEnableState({spec.FogWallAssetEntityId}, 0);");
        sb.AppendLine($"    IfInOutsideArea(1, 1, 10000, {spec.TriggerRegionEntityId}, 1);");
        sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
        if (spec.FogWallAssetEntityId > 0)
            sb.AppendLine($"    ChangeAssetEnableState({spec.FogWallAssetEntityId}, 1);");
        sb.AppendLine($"    SetBossBGM({spec.BgmParamId}, 1);");
        if (spec.CutsceneCameraId > 0)
            sb.AppendLine($"    ChangeCamera({spec.CutsceneCameraId}, {spec.CutsceneCameraId});");
        // Act I: Bayle in Phase 2 Phantom Wings flies overhead toward Radahn's arena
        sb.AppendLine($"    WarpCharacterAndCopyFloor({spec.BayleEntityId}, 1, {spec.BayleStartRegionEntityId}, -1, 10000);");
        sb.AppendLine($"    SetCharacterGravity({spec.BayleEntityId}, 0);");
        sb.AppendLine($"    ChangeCharacterCollisionState({spec.BayleEntityId}, 0);");
        sb.AppendLine($"    ChangeCharacterEnableState({spec.BayleEntityId}, 1);");
        if (spec.BaylePhase1SpEffectId > 0)
            sb.AppendLine($"    ClearSpEffect({spec.BayleEntityId}, {spec.BaylePhase1SpEffectId});");
        if (spec.BaylePhantomPhaseSpEffectId > 0)
            sb.AppendLine($"    SetSpEffect({spec.BayleEntityId}, {spec.BaylePhantomPhaseSpEffectId});");
        if (spec.BaylePhase2FlagSpEffectId > 0)
            sb.AppendLine($"    SetSpEffect({spec.BayleEntityId}, {spec.BaylePhase2FlagSpEffectId});");
        int strokes = Math.Max(1, spec.BayleFlyoverStrokes);
        for (int i = 0; i < strokes; i++)
        {
            sb.AppendLine($"    ForceAnimationPlayback({spec.BayleEntityId}, {spec.BayleFlyoverAnimId}, 0, 0, 1, 0, 1);");
            sb.AppendLine($"    WaitFixedTimeSeconds({flySec});");
        }
        if (spec.BayleJoinsBossFight)
        {
            sb.AppendLine($"    ChangeCharacterCollisionState({spec.BayleEntityId}, 1);");
            sb.AppendLine($"    SetCharacterGravity({spec.BayleEntityId}, 1);");
            sb.AppendLine($"    RequestCharacterAnimationReset({spec.BayleEntityId}, 0);");
        }
        else if (spec.LoopBayleFlyoverUntilExit)
        {
            // Keep Bayle soaring further toward the horizon while Radahn descends
            sb.AppendLine($"    ForceAnimationPlayback({spec.BayleEntityId}, {spec.BayleFlyoverAnimId}, 0, 0, 1, 0, 1);");
        }
        // Act II: Promised Consort Radahn Phase 2 Meteor strikes the rock circle
        sb.AppendLine($"    WarpCharacterAndCopyFloor({spec.RadahnEntityId}, 1, {spec.RadahnMeteorStartRegionEntityId}, -1, 10000);");
        sb.AppendLine($"    SetCharacterGravity({spec.RadahnEntityId}, 1);");
        sb.AppendLine($"    ChangeCharacterEnableState({spec.RadahnEntityId}, 1);");
        if (spec.RadahnCombatUnlockSpEffectId > 0)
            sb.AppendLine($"    SetSpEffect({spec.RadahnEntityId}, {spec.RadahnCombatUnlockSpEffectId});");
        sb.AppendLine($"    ForceAnimationPlayback({spec.RadahnEntityId}, {spec.RadahnMeteorAnimId}, 0, 0, 0, 0, 1);");
        sb.AppendLine($"    WaitFixedTimeSeconds({impactSec});");
        if (spec.MeteorImpactSfxId > 0)
            sb.AppendLine($"    SpawnOneshotSFX(1, {spec.RockCircleRegionEntityId}, -1, {spec.MeteorImpactSfxId});");
        sb.AppendLine($"    SetCameraVibration({spec.CameraVibrationId}, 1, {spec.RockCircleRegionEntityId}, -1, 0.0, 120.0);");
        sb.AppendLine($"    WaitFixedTimeSeconds({postImpactSec});");
        // Act III: Transition into boss fight
        if (spec.BayleJoinsBossFight)
        {
            sb.AppendLine($"    WarpCharacterAndCopyFloor({spec.BayleEntityId}, 1, {spec.BayleLandingRegionEntityId}, -1, 10000);");
            sb.AppendLine($"    RequestCharacterAnimationReset({spec.RadahnEntityId}, 0);");
            if (spec.RadahnCombatUnlockSpEffectId > 0)
                sb.AppendLine($"    SetSpEffect({spec.RadahnEntityId}, {spec.RadahnCombatUnlockSpEffectId});");
            if (spec.CutsceneCameraId > 0)
                sb.AppendLine($"    ChangeCamera(-1, -1);");
            sb.AppendLine($"    SetCharacterImmortality({spec.BayleEntityId}, 0);");
            sb.AppendLine($"    SetCharacterImmortality({spec.RadahnEntityId}, 0);");
            sb.AppendLine($"    SetCharacterAIState({spec.BayleEntityId}, 1);");
            sb.AppendLine($"    SetCharacterAIState({spec.RadahnEntityId}, 1);");
            sb.AppendLine($"    DisplayBossHealthBar(1, {spec.RadahnEntityId}, 0, {spec.RadahnNameTextId});");
            sb.AppendLine($"    DisplayBossHealthBar(1, {spec.BayleEntityId}, 1, {spec.BayleNameTextId});");
            // Victory wait & cleanup (duo)
            sb.AppendLine($"    IfCharacterDeadAlive(1, {spec.RadahnEntityId}, 1, 0, 1);");
            sb.AppendLine($"    IfCharacterDeadAlive(1, {spec.BayleEntityId}, 1, 0, 1);");
            sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
            sb.AppendLine($"    SetBossBGM({spec.BgmParamId}, 0);");
            sb.AppendLine($"    DisplayBossHealthBar(0, {spec.RadahnEntityId}, 0, {spec.RadahnNameTextId});");
            sb.AppendLine($"    DisplayBossHealthBar(0, {spec.BayleEntityId}, 1, {spec.BayleNameTextId});");
        }
        else
        {
            sb.AppendLine($"    ChangeCharacterEnableState({spec.BayleEntityId}, 0);");
            sb.AppendLine($"    RequestCharacterAnimationReset({spec.BayleEntityId}, 0);");
            sb.AppendLine($"    RequestCharacterAnimationReset({spec.RadahnEntityId}, 0);");
            if (spec.RadahnCombatUnlockSpEffectId > 0)
                sb.AppendLine($"    SetSpEffect({spec.RadahnEntityId}, {spec.RadahnCombatUnlockSpEffectId});");
            if (spec.CutsceneCameraId > 0)
                sb.AppendLine($"    ChangeCamera(-1, -1);");
            sb.AppendLine($"    SetCharacterImmortality({spec.RadahnEntityId}, 0);");
            sb.AppendLine($"    SetCharacterAIState({spec.RadahnEntityId}, 1);");
            sb.AppendLine($"    DisplayBossHealthBar(1, {spec.RadahnEntityId}, 0, {spec.RadahnNameTextId});");
            // Victory wait & cleanup (Radahn solo)
            sb.AppendLine($"    IfCharacterDeadAlive(1, {spec.RadahnEntityId}, 1, 0, 1);");
            sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
            sb.AppendLine($"    SetBossBGM({spec.BgmParamId}, 0);");
            sb.AppendLine($"    DisplayBossHealthBar(0, {spec.RadahnEntityId}, 0, {spec.RadahnNameTextId});");
        }
        if (spec.FogWallAssetEntityId > 0)
            sb.AppendLine($"    ChangeAssetEnableState({spec.FogWallAssetEntityId}, 0);");
        sb.AppendLine($"    HandleBossDefeatAndDisplayBanner({spec.RadahnEntityId}, 1);");
        if (spec.RewardItemLotId > 0)
            sb.AppendLine($"    AwardItemLot({spec.RewardItemLotId});");
        sb.AppendLine($"    SetEventFlag(0, {spec.VictoryFlagId}, 1);");
        sb.AppendLine("});");

        if (spec.RadahnMeteorRecoveryEventId > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"// Radahn Phase 2 Meteor Recovery (matches vanilla Ev20012835 for SpEffect 20011572 -> Anim 3024)");
            sb.AppendLine($"Event({spec.RadahnMeteorRecoveryEventId}, Restart, function() {{");
            sb.AppendLine($"    EndIfEventFlag(0, 1, 0, {spec.VictoryFlagId});");
            sb.AppendLine($"    IFCharacterHasSpEffect(1, {spec.RadahnEntityId}, 20011572, 1, 0, 1);");
            sb.AppendLine($"    WaitForConditionGroupState(1, 1);");
            sb.AppendLine($"    SetCharacterAIState({spec.RadahnEntityId}, 0);");
            sb.AppendLine($"    ChangeCharacterEnableState({spec.RadahnEntityId}, 0);");
            sb.AppendLine($"    ChangeCharacterCollisionState({spec.RadahnEntityId}, 0);");
            sb.AppendLine($"    WarpCharacterAndCopyFloor({spec.RadahnEntityId}, 2, 10000, -1, 10000);");
            sb.AppendLine($"    ChangeCharacterEnableState({spec.RadahnEntityId}, 1);");
            sb.AppendLine($"    ChangeCharacterCollisionState({spec.RadahnEntityId}, 1);");
            if (spec.RadahnCombatUnlockSpEffectId > 0)
                sb.AppendLine($"    SetSpEffect({spec.RadahnEntityId}, {spec.RadahnCombatUnlockSpEffectId});");
            sb.AppendLine($"    SetCharacterAIState({spec.RadahnEntityId}, 1);");
            sb.AppendLine($"    ForceAnimationPlayback({spec.RadahnEntityId}, {spec.RadahnMeteorAnimId}, 0, 0, 0, 0, 1);");
            sb.AppendLine($"    WaitFixedTimeSeconds(1);");
            sb.AppendLine($"    EndUnconditionally(1);");
            sb.AppendLine("});");
        }

        return (init, sb.ToString());
    }

    public static void SyncSpecsForMap(
        string mapId,
        ERBossEncounterTemplateSpec boss,
        ERAmbushTemplateSpec ambush,
        ERInteractiveObjectTemplateSpec interact,
        ERGraceWarpTemplateSpec graceWarp,
        ERDuoBossIntroCutsceneSpec duoBoss = null)
    {
        if (!ERWorldCreatorConstants.TryParseMapId(mapId, out var aa, out var bb, out var cc, out _))
            return;

        uint baseEntity;
        uint baseFlag;
        if (aa == 60 || aa == 61)
        {
            uint block = (uint)(bb * 100 + cc);
            baseEntity = 1_000_000_000u + block * 10_000u;
            baseFlag = 76_000u + block;
        }
        else
        {
            uint prefix = (uint)(aa * 100 + bb);
            baseEntity = prefix * 10_000u;
            baseFlag = prefix * 1_000u;
        }

        var graceIds = ERWorldCreatorConstants.DeriveGraceEntityIds(mapId);

        if (boss != null)
        {
            boss.EventId = baseEntity + 2800u;
            boss.VictoryFlagId = baseFlag + 800u;
            boss.FogWallAssetEntityId = baseEntity + 1800u;
            boss.TriggerRegionEntityId = baseEntity + 2810u;
            boss.BossEntityId = baseEntity + 200u;
        }

        if (ambush != null)
        {
            ambush.EventId = baseEntity + 2200u;
            ambush.TriggerFlagId = baseFlag + 250u;
            ambush.TriggerRegionEntityId = baseEntity + 2210u;
            ambush.EnemyEntityId = baseEntity + 200u;
        }

        if (interact != null)
        {
            interact.EventId = baseEntity + 2500u;
            interact.FlagId = baseFlag + 500u;
            interact.ObjectEntityId = baseEntity + 1500u;
            interact.TargetEntityId = baseEntity + 1510u;
        }

        if (graceWarp != null)
        {
            graceWarp.EventId = baseEntity + 2950u;
            graceWarp.GraceFlagId = graceIds.EventFlagId;
            graceWarp.GraceAssetEntityId = graceIds.AssetEntityId;
            graceWarp.SendingGateAssetEntityId = baseEntity + 1960u;
        }

        if (duoBoss != null)
        {
            duoBoss.EventId = baseEntity + 2800u;
            duoBoss.VictoryFlagId = baseFlag + 800u;
            duoBoss.TriggerRegionEntityId = baseEntity + 2810u;
            duoBoss.BayleStartRegionEntityId = baseEntity + 2811u;
            duoBoss.BayleLandingRegionEntityId = baseEntity + 2812u;
            duoBoss.RadahnMeteorStartRegionEntityId = baseEntity + 2813u;
            duoBoss.RockCircleRegionEntityId = baseEntity + 2814u;
            duoBoss.RadahnEntityId = baseEntity + 200u;
            duoBoss.BayleEntityId = baseEntity + 202u;
        }
    }

    public static string InjectTemplateIntoScript(string existingScript, string initCallLine, string eventBlock)
    {
        var current = string.IsNullOrWhiteSpace(existingScript)
            ? "Event(0, Default, function() {\n});\n"
            : existingScript;

        var m = EventZeroRegex.Match(current);
        if (m.Success)
        {
            int insertPos = m.Index + m.Length;
            if (!string.IsNullOrWhiteSpace(initCallLine))
                current = current.Insert(insertPos, "\n" + initCallLine.TrimEnd());
        }
        else
        {
            var header = $"Event(0, Default, function() {{\n{initCallLine}\n}});\n\n";
            current = header + current;
        }

        if (!string.IsNullOrWhiteSpace(eventBlock))
        {
            current = current.TrimEnd() + "\n\n" + eventBlock.TrimEnd() + "\n";
        }

        return current;
    }
}
