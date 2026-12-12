using Andre.Formats;
using Andre.IO.VFS;
using Havok;
using Havok.Files;
using Havok.Formats.Tagfile;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using StudioCore.Editors.ParamEditor;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public partial class ERMilestone5Tests
{
    private static void VerifyGameplayPort(string root, string source, byte[] originalAni)
    {
        const string chr = "c8500";
        const int npcId = 85000042, thinkId = 85000076, goal = 850037;
        var mod = Directory.CreateDirectory(Path.Combine(root, "Gameplay")).FullName;
        var game = Directory.CreateDirectory(Path.Combine(root, "Vanilla")).FullName;
        var fixture = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "Smithbox.Data", "Assets", "PARAM", "ER"));
        var reg = Path.Combine(fixture, "Regulations", "1.17.3 (11730034)", "regulation.bin");
        Assert.True(File.Exists(reg), $"Missing ER regulation fixture at {reg}");
        File.Copy(reg, Path.Combine(game, "regulation.bin"));
        var data = new Havok.hk2018.hkRootLevelContainer();
        data.m_namedVariants.Add(new()
        {
            m_name = "hkbCharacterData", m_className = "hkbCharacterData",
            m_variant = new Havok.hk2018.hkbCharacterData
            {
                m_stringData = new() { m_name = "c3010", m_luaFiles = ["c3010.hks"] }
            }
        });
        var ser = new HavokTagfileSerializer(HavokFile.ClassSetFor(HavokProfile.ER), TagfileDialect.Hk2018);
        using var behavior = new BND4 { Compression = ERWorldCreatorConstants.ErDcxType };
        behavior.Files.Add(new BinderFile(Binder.FileFlags.Flag1, 7000400, @"Characters\c3010.hkx", ser.Write(data)));
        Directory.CreateDirectory(Path.Combine(game, "chr"));
        File.WriteAllBytes(Path.Combine(game, "chr", "c3010.behbnd.dcx"), behavior.Write());
        Directory.CreateDirectory(Path.Combine(game, "action", "script"));
        File.WriteAllText(Path.Combine(game, "action", "script", "c3010.hks"), "function Update() end");

        ProjectEntry Open()
        {
            var project = new ProjectEntry { Descriptor = new ProjectDescriptor { ProjectType = ProjectType.ER, ProjectPath = mod } };
            project.Locator = new ProjectFileLocator(project);
            project.VFS = new ProjectVFS(project)
            {
                ProjectFS = new RealVirtualFileSystem(mod, false), VanillaFS = new RealVirtualFileSystem(game, true)
            };
            project.VFS.FS = new CompundVirtualFileSystem([project.VFS.ProjectFS, project.VFS.VanillaFS]);
            var bank = new ParamBank("Primary", project, project.VFS.FS) { _params = new() };
            project.Handler = new ProjectEditorHandler(project) { ParamData = new ParamData(project) { PrimaryBank = bank } };
            using var bnd = SFUtil.DecryptERRegulation(project.VFS.FS.ReadFileOrThrow("regulation.bin").ToArray());
            bank._paramVersion = ulong.Parse(bnd.Version);
            foreach (var key in new[] { "NpcParam", "NpcThinkParam", "ChrModelParam", "BehaviorParam", "AtkParam_Npc" })
            {
                var file = bnd.Files.Single(f => Path.GetFileNameWithoutExtension(f.Name) == key);
                var param = Param.Read(file.Bytes.ToArray());
                var def = PARAMDEF.XmlDeserialize(Path.Combine(fixture, "Defs", (key == "AtkParam_Npc" ? "AtkParam" : key) + ".xml"), true);
                param.ApplyParamdef(def, bank.ParamVersion, key);
                bank._params.Add(key, param);
            }
            return project;
        }

        var project = Open();
        var request = new ERCharacterPortRequest
        {
            SourceDirectory = source, SourceChrId = "c4354", TargetChrId = chr,
            TargetNpcParamId = npcId, TargetThinkParamId = thinkId, TargetBattleGoalId = goal,
            ParamTemplate = ERCrossGameCharacterPortService.DefaultParamTemplates[0]
        };
        var live = project.Handler.ParamData.PrimaryBank.Params;
        var template = live["NpcParam"][43110000];
        Assert.Equal(43100, template["behaviorVariationId"].Value.Value);
        var oldHp = template["hp"].Value.Value;
        template["hp"].Value.SetValue(Convert.ChangeType(123, oldHp.GetType()));
        ParamDirtyTracker.MarkDirty(template);
        var conflict = new Param.Row(live["AtkParam_Npc"].Rows.First()) { ID = 8500010 };
        live["AtkParam_Npc"].AddRow(conflict);
        var blocked = ERCrossGameCharacterPortService.PortEnemyToEldenRing(project, request);
        Assert.False(blocked.Success);
        Assert.Contains("already exists", blocked.Error);
        Assert.Same(conflict, live["AtkParam_Npc"][8500010]);
        live["AtkParam_Npc"].RemoveRow(conflict);

        // Force failure after publishing files. Nothing from the failed import should survive.
        var obstruction = Path.Combine(mod, "script");
        File.WriteAllText(obstruction, "preserve");
        var failure = ERCrossGameCharacterPortService.PortEnemyToEldenRing(project, request);
        Assert.False(failure.Success);
        Assert.Contains("script", failure.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("preserve", File.ReadAllText(obstruction));
        Assert.Single(Directory.GetFiles(mod, "*", SearchOption.AllDirectories));
        Assert.False(live["NpcParam"].ContainsRow(npcId));
        Assert.Empty(project.Locator.ChrFiles.Entries);
        File.Delete(obstruction);

        Action finish = null;
        var success = ERCrossGameCharacterPortService.PortEnemyToEldenRing(project, request, publish: action => finish = action);
        Assert.True(finish != null, success.Error);
        Assert.False(success.Success);
        Assert.Empty(Directory.GetFiles(mod, "*", SearchOption.AllDirectories));
        finish();
        Assert.True(success.Success, success.Error);
        Assert.True(live["NpcParam"].ContainsRow(npcId));
        Assert.Equal(123, Convert.ToInt32(template["hp"].Value.Value));
        Assert.True(ParamDirtyTracker.IsDirty(live["NpcParam"]));

        var reopened = Open();
        var bank = reopened.Handler.ParamData.PrimaryBank.Params;
        Assert.Equal(oldHp, bank["NpcParam"][43110000]["hp"].Value.Value);
        var profile = ERCharacterAttackScriptService.InspectPortedCharacter(reopened, chr);
        Assert.Equal(npcId, profile.NpcParamId);
        Assert.Equal(thinkId, profile.ThinkParamId);
        Assert.Equal(goal, profile.BattleGoalId);
        var map = new MSBE { Layers = new MSBE.EmptyParam(0x49, "LAYER_PARAM_ST") };
        EREnemyImporterService.BuildEnemyPart(map, "m01_00_00_00", new EREnemyPlacementRequest
        {
            ChrId = profile.ChrId, NpcParamId = profile.NpcParamId, ThinkParamId = profile.ThinkParamId
        }, out var entityId);
        var saved = MSBE.Read(map.Write(ERWorldCreatorConstants.ErDcxType));
        var placed = Assert.Single(saved.Parts.Enemies);
        Assert.Equal(entityId, placed.EntityID);
        Assert.Equal(chr, placed.ModelName);
        var npc = bank["NpcParam"][placed.NPCParamID];
        Assert.Equal(85000, npc["behaviorVariationId"].Value.Value);
        Assert.Equal((byte)1, npc["modelDispMask5"].Value.Value);
        Assert.Equal((byte)0, npc["modelDispMask1"].Value.Value);
        Assert.NotNull(bank["ChrModelParam"][8500]);
        var think = bank["NpcThinkParam"][placed.ThinkParamID];
        Assert.Equal(goal, Convert.ToInt32(think["battleGoalID"].Value.Value));
        var fs = reopened.VFS.ProjectFS;
        using var ai = BND4.Read(fs.ReadFileOrThrow(profile.LuaBndVfsPath).ToArray());
        var script = System.Text.Encoding.UTF8.GetString(ai.Files.Single(f => f.ID == 1000).Bytes.Span);
        Assert.Contains($"RegisterTableGoal({goal},", script);
        Assert.Contains("local atkId = 3000", script);
        using var ani = BND4.Read(fs.ReadFileOrThrow($"/chr/{chr}.anibnd.dcx").ToArray());
        var clip = HavokFile.Read(ani.Files.Single(f => f.ID == 1000003000).Bytes.ToArray(), HavokProfile.ER);
        Assert.Equal(chr, Assert.Single(clip.ObjectsOf<Havok.hk2018.hkaAnimationBinding>()).m_originalSkeletonName);
        var tae = TAE.Read(ani.Files.Single(f => f.ID == 5000000).Bytes.ToArray());
        var attack = tae.Animations.Single(a => a.ID == 3000);
        var judge = BitConverter.ToInt32(attack.Events.Single(e => e.Type == 1).GetParameterBytes(false), 8);
        var row = bank["BehaviorParam"][200000000 + profile.BehaviorVariationId * 1000 + judge];
        Assert.Equal(10, row["behaviorJudgeId"].Value.Value);
        Assert.Equal(8500010, row["refId"].Value.Value);
        Assert.Equal(120, Convert.ToInt32(bank["AtkParam_Npc"][8500010]["atkPhys"].Value.Value));
        var hit = bank["AtkParam_Npc"][8500010];
        Assert.Equal(1, Convert.ToInt32(hit["hitSourceType"].Value.Value));
        Assert.True(Convert.ToSingle(hit["hit0_Radius"].Value.Value) > 0);
        Assert.Contains(Convert.ToInt16(hit["hit0_DmyPoly1"].Value.Value), profile.DummyPolyIds);
        Assert.Contains(Convert.ToInt16(hit["hit0_DmyPoly2"].Value.Value), profile.DummyPolyIds);
        Assert.Equal(200001, BitConverter.ToInt32(attack.Events.Single(e => e.Type == 96).GetParameterBytes(false)));
        Assert.Equal(999996016, BitConverter.ToInt32(attack.Events.Single(e => e.Type == 128).GetParameterBytes(false), 4));
        using var beh = BND4.Read(fs.ReadFileOrThrow($"/chr/{chr}.behbnd.dcx").ToArray());
        var doc = HavokFile.Read(beh.Files.Single().Bytes.ToArray(), HavokProfile.ER);
        Assert.Contains("c8500.hks", doc.ObjectsOf<Havok.hk2018.hkbCharacterData>().Single().m_stringData.m_luaFiles);
        Assert.Equal(File.ReadAllBytes(Path.Combine(game, "action", "script", "c3010.hks")), fs.ReadFileOrThrow(profile.HksVfsPath).ToArray());

        var bytes = fs.ReadFileOrThrow("regulation.bin").ToArray();
        Assert.False(ERCrossGameCharacterPortService.PortEnemyToEldenRing(reopened, request).Success);
        Assert.Equal(bytes, fs.ReadFileOrThrow("regulation.bin").ToArray());
        request.AllowOverwriteExistingId = true;
        var before = Directory.GetFiles(mod, "*", SearchOption.AllDirectories).ToDictionary(p => p, File.ReadAllBytes);
        using (File.Open(Path.Combine(mod, "script", $"{goal}_battle.luabnd.dcx"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var locked = ERCrossGameCharacterPortService.PortEnemyToEldenRing(reopened, request);
            Assert.False(locked.Success);
            Assert.Contains("luabnd", locked.Error);
        }
        Assert.Equal(before.Count, Directory.GetFiles(mod, "*", SearchOption.AllDirectories).Length);
        foreach (var file in before)
            Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        var repeat = ERCrossGameCharacterPortService.PortEnemyToEldenRing(reopened, request);
        Assert.True(repeat.Success, repeat.Error);
        Assert.Single(Open().Handler.ParamData.PrimaryBank.Params["NpcParam"].Rows, r => r.ID == npcId);
        Assert.Equal(originalAni, File.ReadAllBytes(Path.Combine(source, "chr", "c4354.anibnd.dcx")));
    }
}
