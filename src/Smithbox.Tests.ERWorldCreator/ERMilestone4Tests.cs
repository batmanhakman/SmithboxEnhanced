using SoulsFormats;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone4Tests
{
    [Fact]
    public void EmevdCompiler_CompileAndDecompile_RoundTripsValidEldenRingEmevd()
    {
        var source = @"
// Starter Grace script
Event(0, Default, function() {
    RegisterBonfire(10010950, 10011950, 0, 0, 0, 5);
    InitializeEvent(0, 10012000);
});

Event(10012000, Restart, function() {
    WaitFixedTimeSeconds(1.5);
    SetEventFlag(0, 10010955, 1);
});
";

        var compile = EREmevdScriptCompiler.CompileScript(source);
        Assert.True(compile.Success, string.Join(" | ", compile.Diagnostics));
        Assert.NotNull(compile.Emevd);
        Assert.Equal(2, compile.EventCount);
        Assert.Equal(4, compile.InstructionCount);

        var written = compile.Emevd.Write();
        var reloaded = EMEVD.Read(written);
        Assert.Equal(2, reloaded.Events.Count);
        Assert.Equal(2009, reloaded.Events[0].Instructions[0].Bank);
        Assert.Equal(3, reloaded.Events[0].Instructions[0].ID);
        Assert.Equal(24, reloaded.Events[0].Instructions[0].ArgData.Length);

        var decompiled = EREmevdScriptCompiler.DecompileToScript(reloaded);
        Assert.Contains("RegisterBonfire(10010950, 10011950", decompiled);
        Assert.Contains("Event(10012000, Restart", decompiled);

        var recompile = EREmevdScriptCompiler.CompileScript(decompiled);
        Assert.True(recompile.Success, string.Join(" | ", recompile.Diagnostics));
        Assert.Equal(compile.EventCount, recompile.EventCount);
        Assert.Equal(compile.InstructionCount, recompile.InstructionCount);
    }

    [Fact]
    public void EmevdCompiler_ReportsLineNumberedDiagnostics_OnInvalidSyntaxOrUnknownInstruction()
    {
        var badSource = @"
Event(0, Default, function() {
    RegisterBonfire(10010950, 10011950, 0, 0, 0, 5);
    NonExistentInstruction(1, 2, 3);
    SetEventFlag(0, 10010955);
});
";

        var compile = EREmevdScriptCompiler.CompileScript(badSource);
        Assert.False(compile.Success);
        Assert.Contains(compile.Diagnostics, d => d.Line == 4 && d.Message.Contains("Unknown EMEVD instruction"));
        Assert.Contains(compile.Diagnostics, d => d.Line == 5 && d.Message.Contains("at least 3"));
    }

    [Fact]
    public void EventTemplates_AllFourTemplates_CompileCleanlyWithZeroErrors()
    {
        string script = EREmevdScriptCompiler.BuildStarterMapScript("m31_08_00_00", 3108950u, 31081950u);

        var (bossInit, bossBlock) = EREventTemplateBuilder.BuildBossEncounterTemplate(new ERBossEncounterTemplateSpec());
        script = EREventTemplateBuilder.InjectTemplateIntoScript(script, bossInit, bossBlock);

        var (ambInit, ambBlock) = EREventTemplateBuilder.BuildAmbushTemplate(new ERAmbushTemplateSpec());
        script = EREventTemplateBuilder.InjectTemplateIntoScript(script, ambInit, ambBlock);

        var (intInit, intBlock) = EREventTemplateBuilder.BuildInteractiveObjectTemplate(new ERInteractiveObjectTemplateSpec());
        script = EREventTemplateBuilder.InjectTemplateIntoScript(script, intInit, intBlock);

        var (gwInit, gwBlock) = EREventTemplateBuilder.BuildGraceAndWarpTemplate(new ERGraceWarpTemplateSpec());
        script = EREventTemplateBuilder.InjectTemplateIntoScript(script, gwInit, gwBlock);

        var res = EREmevdScriptCompiler.CompileScript(script);
        Assert.True(res.Success, string.Join(" | ", res.Diagnostics));
        Assert.Equal(5, res.EventCount);
        Assert.True(res.InstructionCount > 25);
    }

    [Fact]
    public void LuaScriptService_ValidatesSyntaxAndRoundTripsLuaBnd()
    {
        var validLua = ERLuaScriptService.BuildStarterGoalScript("CustomGoal_Test");
        var validDiags = ERLuaScriptService.ValidateLuaSyntax(validLua);
        Assert.Empty(validDiags);

        var badLua = @"
function BrokenGoal()
    if true then
        print('hello')
end
";
        var badDiags = ERLuaScriptService.ValidateLuaSyntax(badLua);
        Assert.Contains(badDiags, d => d.Severity == "Error" && d.Message.Contains("Unclosed"));

        var packed = ERLuaScriptService.UpsertLuaScriptInBinder(null, "custom_goal.lua", validLua);
        var entries = ERLuaScriptService.ListLuaScriptsInBinder(packed, "/script/custom.luabnd.dcx");
        var entry = Assert.Single(entries);
        Assert.Equal("custom_goal.lua", entry.FileName);
        Assert.Contains("CustomGoal_Test", entry.Source);
        Assert.False(entry.WasBytecode);
    }

    [Fact]
    public void Lua50Decompiler_DecodesCompiledLua50BytecodeIntoValidReadableLua()
    {
        byte[] chunk = BuildSyntheticLua50Chunk();

        var bnd = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };
        bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 1000, @"N:\GR\data\INTERROOT_win64\script\ai\out\bin\250000_battle.lua", chunk));

        var entries = ERLuaScriptService.ListLuaScriptsInBinder(bnd.Write(), "/script/c2500.luabnd.dcx");
        var entry = Assert.Single(entries);
        Assert.True(entry.WasBytecode);
        Assert.Contains("Lua 5.0", entry.FormatDescription);
        Assert.Contains("function CustomGoal_Activate(arg0, arg1, goal)", entry.Source);
        Assert.Contains("GetDist", entry.Source);
        Assert.Contains("if ", entry.Source);
        Assert.Contains("AddSubGoal", entry.Source);
        Assert.DoesNotContain("\x1BLua", entry.Source, StringComparison.Ordinal);
        Assert.False(entry.Source.Contains('\x1B'));

        var diags = ERLuaScriptService.ValidateLuaSyntax(entry.Source);
        Assert.DoesNotContain(diags, d => d.Severity == "Error");
    }

    [Fact]
    public void EmevdCompiler_InitializeEventAlways12Bytes_AndAmbushDeactivatesGravityAndCollision()
    {
        // Even 2-arg InitializeEvent(0, id) must pad 3rd param so 2000[00] is 12 bytes
        var twoArg = EREmevdScriptCompiler.CompileScript(@"
Event(0, Default, function() {
    InitializeEvent(0, 1002200);
});");
        Assert.True(twoArg.Success, string.Join(" | ", twoArg.Diagnostics));
        Assert.Equal(12, twoArg.Emevd.Events[0].Instructions[0].ArgData.Length);

        // Ambush template for m01_00_00_00 uses map-local IDs, AND_1 (group 1), and disables gravity + collision
        var boss = new ERBossEncounterTemplateSpec();
        var ambush = new ERAmbushTemplateSpec();
        var interact = new ERInteractiveObjectTemplateSpec();
        var gw = new ERGraceWarpTemplateSpec();
        EREventTemplateBuilder.SyncSpecsForMap("m01_00_00_00", boss, ambush, interact, gw);

        Assert.Equal(1002200, ambush.EventId);
        Assert.Equal(1000200u, ambush.EnemyEntityId);

        var (initCall, block) = EREventTemplateBuilder.BuildAmbushTemplate(ambush);
        Assert.Contains("InitializeEvent(0, 1002200, 0);", initCall);
        Assert.Contains("SetCharacterGravity(1000200, 0);", block);
        Assert.Contains("ChangeCharacterCollisionState(1000200, 0);", block);
        Assert.Contains("IfInOutsideArea(1, 1, 10000, 1002210, 1);", block);
        Assert.Contains("WaitForConditionGroupState(1, 1);", block);

        var full = EREventTemplateBuilder.InjectTemplateIntoScript(
            EREmevdScriptCompiler.BuildStarterMapScript("m01_00_00_00", 100950u, 1001950u),
            initCall,
            block);

        var compiled = EREmevdScriptCompiler.CompileScript(full);
        Assert.True(compiled.Success, string.Join(" | ", compiled.Diagnostics));
        var reloaded = EMEVD.Read(compiled.Emevd.Write());
        var initInstr = Assert.Single(reloaded.Events[0].Instructions, i => i.Bank == 2000 && i.ID == 0);
        Assert.Equal(12, initInstr.ArgData.Length);
    }

    private static byte[] BuildSyntheticLua50Chunk()
    {
        static uint Abc(int op, int a, int b, int c) =>
            (uint)((op & 0x3F) | ((c & 0x1FF) << 6) | ((b & 0x1FF) << 15) | ((a & 0xFF) << 24));

        static uint Abx(int op, int a, int bx) =>
            (uint)((op & 0x3F) | ((bx & 0x3FFFF) << 6) | ((a & 0xFF) << 24));

        static uint AsBx(int op, int a, int sbx) =>
            Abx(op, a, sbx + 131071);

        static void WriteStr(BinaryWriter bw, string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                bw.Write((long)0);
                return;
            }
            var raw = Encoding.UTF8.GetBytes(s + "\0");
            bw.Write((long)raw.Length);
            bw.Write(raw);
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        // Lua 5.0 64-bit float header
        bw.Write(new byte[] { 0x1B, (byte)'L', (byte)'u', (byte)'a' });
        bw.Write((byte)0x50); // version 5.0
        bw.Write((byte)1);    // little endian
        bw.Write((byte)4);    // sizeof(int)
        bw.Write((byte)8);    // sizeof(size_t)
        bw.Write((byte)4);    // sizeof(Instruction)
        bw.Write((byte)6);    // SIZE_OP
        bw.Write((byte)8);    // SIZE_A
        bw.Write((byte)9);    // SIZE_B
        bw.Write((byte)9);    // SIZE_C
        bw.Write((byte)4);    // sizeof(lua_Number) = float
        bw.Write(3.14159265e7f); // TEST_NUMBER

        // Top-level Proto
        WriteStr(bw, "@test_goal.lua");
        bw.Write(0);          // lineDefined
        bw.Write((byte)0);    // nups
        bw.Write((byte)0);    // numParams
        bw.Write((byte)0);    // isVararg
        bw.Write((byte)4);    // maxStackSize

        bw.Write(0);          // lines
        bw.Write(0);          // locals
        bw.Write(0);          // upvalues

        // Top constants: K[0] = "CustomGoal_Activate"
        bw.Write(1);
        bw.Write((byte)4); WriteStr(bw, "CustomGoal_Activate");

        // Child Protos: 1
        bw.Write(1);
        {
            WriteStr(bw, "");
            bw.Write(3);      // lineDefined
            bw.Write((byte)0); // nups
            bw.Write((byte)3); // numParams (arg0, arg1, goal)
            bw.Write((byte)0);
            bw.Write((byte)10); // maxStackSize

            bw.Write(0); // lines
            // locals for params
            bw.Write(3);
            WriteStr(bw, "arg0"); bw.Write(0); bw.Write(10);
            WriteStr(bw, "arg1"); bw.Write(0); bw.Write(10);
            WriteStr(bw, "goal"); bw.Write(0); bw.Write(10);

            bw.Write(0); // upvalues

            // Constants: K[0]="GetDist", K[1]="TARGET_ENE_0", K[2]=4.0f, K[3]="AddSubGoal", K[4]="GOAL_COMMON_Attack"
            bw.Write(5);
            bw.Write((byte)4); WriteStr(bw, "GetDist");
            bw.Write((byte)4); WriteStr(bw, "TARGET_ENE_0");
            bw.Write((byte)3); bw.Write(4.0f);
            bw.Write((byte)4); WriteStr(bw, "AddSubGoal");
            bw.Write((byte)4); WriteStr(bw, "GOAL_COMMON_Attack");

            bw.Write(0); // nested protos

            var childCode = new List<uint>
            {
                Abx(5, 3, 1),              // 0: GETGLOBAL R3, K[1] ("TARGET_ENE_0")
                Abc(11, 4, 1, 250 + 0),    // 1: SELF R4, R1, K[0] ("GetDist")
                Abc(0, 6, 3, 0),           // 2: MOVE R6, R3
                Abc(25, 4, 3, 2),          // 3: CALL R4, 3, 2 -> R4 = arg1:GetDist(TARGET_ENE_0)
                Abc(23, 0, 4, 250 + 2),    // 4: LE 0, R4, K[2] (4.0)
                AsBx(20, 0, 3),            // 5: JMP -> pc 9 (skip 3 instrs if false)
                Abc(11, 5, 2, 250 + 3),    // 6: SELF R5, R2, K[3] ("AddSubGoal")
                Abx(5, 7, 4),              // 7: GETGLOBAL R7, K[4] ("GOAL_COMMON_Attack")
                Abc(25, 5, 3, 1),          // 8: CALL R5, 3, 1 -> goal:AddSubGoal(GOAL_COMMON_Attack)
                Abc(27, 0, 1, 0)           // 9: RETURN R0, 1
            };
            bw.Write(childCode.Count);
            foreach (var instr in childCode)
                bw.Write(instr);
        }

        // Top code
        var topCode = new List<uint>
        {
            Abx(34, 0, 0), // 0: CLOSURE R0, P[0]
            Abx(7, 0, 0),  // 1: SETGLOBAL R0, K[0]
            Abc(27, 0, 1, 0) // 2: RETURN R0, 1
        };
        bw.Write(topCode.Count);
        foreach (var instr in topCode)
            bw.Write(instr);

        return ms.ToArray();
    }

    [Fact]
    public void DuoBossIntroCutsceneTemplate_CompilesAndRoundTripsEmevdCleanly()
    {
        // 1. Default prologue mode: Bayle (Phantom Wings) flies over toward Radahn and exits out of view;
        //    Radahn performs his Phase 2 Meteor (Anim 3024) onto the rock circle and is the sole boss fight.
        var prologueSpec = new ERDuoBossIntroCutsceneSpec();
        Assert.False(prologueSpec.BayleJoinsBossFight);
        var (initCall, eventBlock) = EREventTemplateBuilder.BuildDuoBossIntroCutsceneTemplate(prologueSpec);

        var script = EREventTemplateBuilder.InjectTemplateIntoScript(
            "Event(0, Default, function() {\n    RegisterBonfire(100950, 1001950, 0, 0, 0, 5);\n});\n",
            initCall,
            eventBlock);

        var compile = EREmevdScriptCompiler.CompileScript(script);
        Assert.True(compile.Success, string.Join(" | ", compile.Diagnostics));
        Assert.NotNull(compile.Emevd);
        Assert.Contains(compile.Emevd.Events, e => e.ID == 1002800);
        Assert.Contains(compile.Emevd.Events, e => e.ID == 1002801);

        var bytes = compile.Emevd.Write();
        var reloaded = EMEVD.Read(bytes);
        var decompiled = EREmevdScriptCompiler.DecompileToScript(reloaded);

        Assert.Contains("Event(1002800, Default", decompiled);
        Assert.Contains("Event(1002801, Restart", decompiled);
        Assert.Contains("SetCharacterFadeOnEnable(1000202, 1)", decompiled);
        Assert.Contains("ClearSpEffect(1000202, 20010825)", decompiled);
        Assert.Contains("SetSpEffect(1000202, 20010826)", decompiled);
        Assert.Contains("SetSpEffect(1000202, 20010840)", decompiled);
        Assert.Contains("ForceAnimationPlayback(1000202, 3025, 0, 0, 1, 0, 1)", decompiled);
        Assert.Contains("ChangeCharacterEnableState(1000202, 0)", decompiled);
        Assert.Contains("SetSpEffect(1000200, 20011576)", decompiled);
        Assert.Contains("ForceAnimationPlayback(1000200, 3024, 0, 0, 0, 0, 1)", decompiled);
        Assert.Contains("RequestCharacterAnimationReset(1000200, 0)", decompiled);
        Assert.Contains("WarpCharacterAndCopyFloor(", decompiled);
        Assert.Contains("SetCameraVibration(105, 1, 1002814", decompiled);
        Assert.Contains("DisplayBossHealthBar(1, 1000200, 0, 905220000)", decompiled);
        Assert.Contains("SetBossBGM(944000, 1)", decompiled);
        Assert.Contains("IFCharacterHasSpEffect(1, 1000200, 20011572", decompiled);
        Assert.DoesNotContain("DisplayBossHealthBar(1, 1000202", decompiled);
        Assert.DoesNotContain("SetCharacterAIState(1000202, 1)", decompiled);

        // 2. Optional duo-boss mode: Bayle lands and joins Radahn
        var duoSpec = new ERDuoBossIntroCutsceneSpec { BayleJoinsBossFight = true };
        var (duoInit, duoBlock) = EREventTemplateBuilder.BuildDuoBossIntroCutsceneTemplate(duoSpec);
        var duoScript = EREventTemplateBuilder.InjectTemplateIntoScript(
            "Event(0, Default, function() {\n    RegisterBonfire(100950, 1001950, 0, 0, 0, 5);\n});\n",
            duoInit,
            duoBlock);

        var duoCompile = EREmevdScriptCompiler.CompileScript(duoScript);
        Assert.True(duoCompile.Success, string.Join(" | ", duoCompile.Diagnostics));
        var duoDecompiled = EREmevdScriptCompiler.DecompileToScript(EMEVD.Read(duoCompile.Emevd.Write()));
        Assert.Contains("DisplayBossHealthBar(1, 1000202, 1, 905120000)", duoDecompiled);
        Assert.Contains("SetCharacterAIState(1000202, 1)", duoDecompiled);
    }
}
