using Andre.Core.Util;
using Andre.IO.VFS;
using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public sealed class ERMilestone5SourceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("M5Source_").FullName;

    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(ERPortSourceGame.DS3)]
    [InlineData(ERPortSourceGame.Nightreign)]
    [InlineData(ERPortSourceGame.Sekiro)]
    public void PackedAndLoose_OneCandidateLooseWinsAndDisposeReleasesArchive(ERPortSourceGame game)
    {
        var format = game == ERPortSourceGame.Nightreign ? BHD5.Game.EldenRing : BHD5.Game.DarkSouls3;
        const string path = "/chr/c1000.chrbnd.dcx";
        var archive = new BHD5(format);
        archive.Buckets.Add(new BHD5.Bucket
        {
            new() { FileNameHash = BhdDictionary.ComputeHash(path, format), PaddedFileSize = 4, UnpaddedFileSize = 4 }
        });
        var stem = Path.Combine(root, game == ERPortSourceGame.Nightreign ? "data0" : "Data1");
        using (var output = File.Create(stem + ".bhd"))
            archive.Write(output);
        File.WriteAllBytes(stem + ".bdt", [1, 2, 3, 4]);
        var packed = ERCrossGameSourceIndexer.ScanSourceDirectory(game, root);
        Assert.True(packed.Success, packed.Error ?? string.Join(", ", packed.Warnings));
        Assert.Equal(path, Assert.Single(packed.Candidates).PrimaryVfsPath);
        using (var mount = ERCrossGameSourceMount.Open(game, root))
        {
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, mount.ReadFileBytes(path));
            Assert.True(mount.VFS.IsReadOnly);
        }
        Directory.CreateDirectory(Path.Combine(root, "chr"));
        File.WriteAllBytes(root + path, [8, 9]);
        using (var mount = ERCrossGameSourceMount.Open(game, root))
            Assert.Equal(new byte[] { 8, 9 }, mount.ReadFileBytes(path));
        Assert.Single(ERCrossGameSourceIndexer.ScanSourceDirectory(game, root).Candidates);
        using var exclusive = File.Open(stem + ".bdt", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void EmptySource_AsksForTheRequiredFolder()
    {
        var index = ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.Sekiro, "   ");
        Assert.False(index.Success);
        Assert.Contains("game or unpacked folder", index.Error);
        Assert.Empty(index.Candidates);
    }

    [Fact]
    public void CancelAndUnsupportedProfiles_DoNotMountOrPublish()
    {
        var cancelled = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() =>
            ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.Sekiro, root, cancelled));
        Assert.Throws<ArgumentOutOfRangeException>(() => ERCrossGameSourceMount.Open((ERPortSourceGame)99, root));
        Assert.False(ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.Sekiro, Path.Combine(root, "missing")).Success);
        Assert.Empty(Directory.GetFiles(root));
    }

    [Fact]
    public void MissingArchiveCompanion_FailsEmptyScanButRetainsLooseCandidatesWithWarning()
    {
        File.WriteAllBytes(Path.Combine(root, "Data1.bhd"), [0]);
        var index = ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.DS3, root);
        Assert.False(index.Success);
        Assert.Contains("Data1.bdt", index.Error);
        Directory.CreateDirectory(Path.Combine(root, "obj"));
        File.WriteAllBytes(Path.Combine(root, "obj", "o000001.objbnd.dcx"), [2]);
        var loose = ERCrossGameSourceIndexer.ScanSourceDirectory(ERPortSourceGame.Sekiro, root);
        Assert.True(loose.Success, loose.Error);
        Assert.Equal("o000001", Assert.Single(loose.Candidates).Id);
        Assert.Contains(loose.Warnings, w => w.Contains("Data1.bdt"));
    }

    [Fact]
    public void SeparateId_SkipsOrphanedFilesAndExhaustionNeverReturnsOccupiedId()
    {
        Directory.CreateDirectory(Path.Combine(root, "chr"));
        File.WriteAllBytes(Path.Combine(root, "chr", "c9899.anibnd.dcx"), [1]);
        File.WriteAllBytes(Path.Combine(root, "chr", "c9900.chrbnd.dcx"), [2]);
        var project = new ProjectEntry();
        project.VFS = new ProjectVFS(project) { ProjectFS = new RealVirtualFileSystem(root, false) };
        var conflict = ERCrossGameCharacterPortService.CheckTargetChrIdConflict(project, "c9899", 98990000, 98990000, 989900);
        Assert.True(conflict.ExistsInProject);
        Assert.Throws<InvalidOperationException>(() => ERCrossGameCharacterPortService.AllocateNextFreeCustomChrId(project, 9899));
    }

    [Fact]
    public void NoMappedAttack_DoesNotInventAnimationIds()
    {
        var script = ERLuaScriptService.BuildErBattleGoalScript(850000, "c8500_Battle", [], 4);
        Assert.DoesNotContain("3000", script);
        Assert.DoesNotContain("AttackTunableSpin", script);
        Assert.Contains("ApproachTarget", script);
    }
}
