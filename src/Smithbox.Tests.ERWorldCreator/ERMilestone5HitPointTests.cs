using Andre.Formats;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone5HitPointTests
{
    private static Param.Row Attack(int id, short first, short second)
    {
        var table = new Param(ERMilestone5Tests.RequiredDef("AtkParam.xml"));
        var row = new Param.Row(id, "Template", table);
        row["hit0_Radius"].Value.SetValue(0.5f);
        row["hit0_DmyPoly1"].Value.SetValue(first);
        row["hit0_DmyPoly2"].Value.SetValue(second);
        return row;
    }

    [Fact]
    public void ClonedAttacks_RepairEveryEndpointAndReportRepeatedMissingPointsOnce()
    {
        var template = Attack(4310100, 300, 640);
        template["hit15_Radius"].Value.SetValue(0.4f);
        template["hit15_DmyPoly1"].Value.SetValue((short)300);
        template["hit15_DmyPoly2"].Value.SetValue((short)-1);
        template["hit3_DmyPoly1"].Value.SetValue((short)900); // Inactive hit.
        var rows = new[] { 8500012, 8500016, 8500011 }
            .Select(id => new Param.Row(template) { ID = id }).ToArray();
        var result = new ERCharacterPortResult();

        ERCrossGameCharacterPortService.BindAttackHitPoints(rows, [20, 30], result);

        var warning = Assert.Single(result.Warnings);
        Assert.Contains("Missing DummyPoly IDs: 2", warning);
        Assert.Contains("Replaced references: 9", warning);
        Assert.Contains("Affected AtkParam_Npc rows: 3", warning);
        var note = Assert.Single(result.Notes);
        Assert.Contains("AtkParam_Npc[8500011-8500012, 8500016]", note);
        Assert.Contains("hit0_DmyPoly1 300 -> 20", note);
        Assert.Contains("hit0_DmyPoly2 640 -> 30", note);
        Assert.Contains("hit15_DmyPoly1 300 -> 20", note);
        foreach (var row in rows)
        {
            Assert.Equal((byte)1, row["hitSourceType"].Value.Value);
            Assert.Equal((short)20, row["hit0_DmyPoly1"].Value.Value);
            Assert.Equal((short)30, row["hit0_DmyPoly2"].Value.Value);
            Assert.Equal((short)20, row["hit15_DmyPoly1"].Value.Value);
            Assert.Equal((short)-1, row["hit15_DmyPoly2"].Value.Value);
            Assert.Equal((short)900, row["hit3_DmyPoly1"].Value.Value);
        }

        var repeat = new ERCharacterPortResult();
        ERCrossGameCharacterPortService.BindAttackHitPoints(rows, [20, 30], repeat);
        Assert.Empty(repeat.Warnings);
        Assert.Empty(repeat.Notes);
    }

    [Fact]
    public void DifferentRepairs_KeepPerRowDetailsAndUnrelatedWarnings()
    {
        var valid = Attack(8500010, 20, -1);
        var firstMissing = Attack(8500011, 300, -1);
        var secondMissing = Attack(8500012, 20, 300);
        var result = new ERCharacterPortResult();
        result.Warnings.Add("Unrelated texture issue");

        ERCrossGameCharacterPortService.BindAttackHitPoints([valid, firstMissing, secondMissing], [20], result);

        Assert.Equal(2, result.Warnings.Count);
        Assert.Equal("Unrelated texture issue", result.Warnings[0]);
        Assert.Contains("Missing DummyPoly IDs: 1", result.Warnings[1]);
        Assert.Contains("Replaced references: 2", result.Warnings[1]);
        Assert.Contains("Affected AtkParam_Npc rows: 2", result.Warnings[1]);
        Assert.Contains(result.Notes, n => n.Contains("[8500011]") && n.Contains("hit0_DmyPoly1 300 -> 20"));
        Assert.Contains(result.Notes, n => n.Contains("[8500012]") && n.Contains("hit0_DmyPoly2 300 -> 20"));
        Assert.Equal((short)20, secondMissing["hit0_DmyPoly2"].Value.Value);
        Assert.Equal((short)-1, valid["hit0_DmyPoly2"].Value.Value);
    }

    [Fact]
    public void NoBodyPoints_StillRejectsMeleeImport()
    {
        var row = Attack(8500010, 300, -1);
        var result = new ERCharacterPortResult();
        var error = Assert.Throws<InvalidDataException>(() =>
            ERCrossGameCharacterPortService.BindAttackHitPoints([row], [], result));
        Assert.Contains("No FLVER DummyPoly", error.Message);
        Assert.Empty(result.Warnings);
        Assert.Equal((short)300, row["hit0_DmyPoly1"].Value.Value);
    }
}
