using Andre.Core;
using Andre.IO.VFS;
using StudioCore.Application;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public enum ERPortSourceGame
{
    DS3 = 0,
    Nightreign = 1
}

public enum ERPortAssetKind
{
    Character = 0,
    PropOrAsset = 1,
    MapPiece = 2
}

public sealed record ERPortCandidate(
    ERPortSourceGame SourceGame,
    ERPortAssetKind Kind,
    string Id,
    string DisplayName,
    string PrimaryVfsPath,
    string SourceMapId,
    List<string> RelatedVfsPaths);

public sealed class ERPortSourceIndexResult
{
    public bool Success { get; set; }
    public ERPortSourceGame SourceGame { get; set; }
    public string SourceDirectory { get; set; } = "";
    public List<ERPortCandidate> Candidates { get; } = new();
    public List<string> Warnings { get; } = new();
    public string Error { get; set; }
    public int CharacterCount => Candidates.Count(c => c.Kind == ERPortAssetKind.Character);
    public int PropCount => Candidates.Count(c => c.Kind == ERPortAssetKind.PropOrAsset);
    public int MapPieceCount => Candidates.Count(c => c.Kind == ERPortAssetKind.MapPiece);
}

public sealed class ERCrossGameSourceMount : IDisposable
{
    public ERPortSourceGame SourceGame { get; }
    public string RootDirectory { get; }
    public VirtualFileSystem VFS { get; }
    public List<string> MountWarnings { get; } = new();

    private ERCrossGameSourceMount(ERPortSourceGame game, string rootDir, VirtualFileSystem vfs)
    {
        SourceGame = game;
        RootDirectory = rootDir;
        VFS = vfs;
    }

    public static ERCrossGameSourceMount Open(ERPortSourceGame game, string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
            throw new DirectoryNotFoundException($"Source game directory does not exist: '{rootDirectory}'.");

        var layers = new List<VirtualFileSystem>();
        var realFs = new RealVirtualFileSystem(rootDirectory, false);
        layers.Add(realFs);

        var mountWarnings = new List<string>();
        bool hasArchives = Directory.EnumerateFiles(rootDirectory, "*.bhd*", SearchOption.TopDirectoryOnly).Any();
        if (hasArchives)
        {
            var prevCwd = Environment.CurrentDirectory;
            try
            {
                // ArchiveBinderVirtualFileSystem resolves "Assets/UXM Dictionaries/..." relative to CWD
                var assetsParent = FindAssetsParentDirectory();
                if (!string.IsNullOrEmpty(assetsParent) && !Directory.Exists(Path.Combine(prevCwd, "Assets", "UXM Dictionaries")))
                    Environment.CurrentDirectory = assetsParent;

                var andreGame = game == ERPortSourceGame.DS3 ? Game.DS3 : Game.NR;
                var archiveFs = ArchiveBinderVirtualFileSystem.FromGameFolder(rootDirectory, andreGame);
                layers.Add(archiveFs);
            }
            catch (Exception ex)
            {
                mountWarnings.Add($"Archive BHD/BDT mount skipped ({ex.Message}); scanning loose files only.");
            }
            finally
            {
                if (Environment.CurrentDirectory != prevCwd)
                    Environment.CurrentDirectory = prevCwd;
            }
        }

        var compound = layers.Count == 1 ? layers[0] : new CompundVirtualFileSystem(layers);
        var mount = new ERCrossGameSourceMount(game, rootDirectory, compound);
        mount.MountWarnings.AddRange(mountWarnings);
        return mount;
    }

    public byte[] ReadFileBytes(string vfsPath)
    {
        if (string.IsNullOrWhiteSpace(vfsPath))
            return null;

        var normalized = vfsPath.StartsWith('/') ? vfsPath : "/" + vfsPath;
        if (!VFS.FileExists(normalized))
            return null;

        var mem = VFS.ReadFile(normalized);
        return mem?.ToArray();
    }

    public bool FileExists(string vfsPath)
    {
        if (string.IsNullOrWhiteSpace(vfsPath))
            return false;

        var normalized = vfsPath.StartsWith('/') ? vfsPath : "/" + vfsPath;
        return VFS.FileExists(normalized);
    }

    public void Dispose()
    {
        VFS.Dispose();
    }

    private static string FindAssetsParentDirectory()
    {
        string[] candidates =
        [
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Smithbox.Data")),
            @"e:\SmithboxEnhanced\src\Smithbox.Data"
        ];

        foreach (var dir in candidates)
        {
            if (Directory.Exists(Path.Combine(dir, "Assets", "UXM Dictionaries")))
                return dir;
        }

        return null;
    }
}

/// <summary>
/// Milestone 5 (M5.1): Indexes Dark Souls 3 and Elden Ring: Nightreign packed/unpacked game directories
/// for cross-game character, static prop/AEG, and map-piece porting candidates.
/// </summary>
public static class ERCrossGameSourceIndexer
{
    public static ERPortSourceIndexResult ScanSourceDirectory(ERPortSourceGame game, string sourceDirectory)
    {
        var result = new ERPortSourceIndexResult
        {
            SourceGame = game,
            SourceDirectory = sourceDirectory ?? ""
        };

        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            result.Error = $"Source directory not found: '{sourceDirectory}'.";
            return result;
        }

        try
        {
            using var mount = ERCrossGameSourceMount.Open(game, sourceDirectory);
            result.Warnings.AddRange(mount.MountWarnings);

            var chrAliases = LoadAliasDictionary(game, "Characters.json");
            var assetAliases = LoadAliasDictionary(game, "Assets.json");
            var mapPieceAliases = LoadAliasDictionary(game, "MapPieces.json");

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Loose files directly on disk (fast & catches custom unpacked folders)
            ScanLooseFolder(sourceDirectory, game, mount, chrAliases, assetAliases, mapPieceAliases, result.Candidates, seenKeys);

            // 2. Archive-mounted / VFS-enumerated paths (packed Data*.bdt)
            ScanVfsDirectory(mount, "/chr", ".chrbnd.dcx", game, ERPortAssetKind.Character, chrAliases, result.Candidates, seenKeys);
            if (game == ERPortSourceGame.DS3)
            {
                ScanVfsDirectory(mount, "/obj", ".objbnd.dcx", game, ERPortAssetKind.PropOrAsset, assetAliases, result.Candidates, seenKeys);
            }
            else
            {
                ScanVfsSubdirectories(mount, "/asset/aeg", ".geombnd.dcx", game, ERPortAssetKind.PropOrAsset, assetAliases, result.Candidates, seenKeys);
            }
            ScanMapPiecesVfs(mount, game, mapPieceAliases, result.Candidates, seenKeys);

            result.Candidates.Sort((a, b) =>
            {
                int cmp = a.Kind.CompareTo(b.Kind);
                return cmp != 0 ? cmp : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });

            result.Success = true;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = $"Failed to scan {game} directory: {ex.Message}";
            return result;
        }
    }

    private static void ScanLooseFolder(
        string rootDir,
        ERPortSourceGame game,
        ERCrossGameSourceMount mount,
        Dictionary<string, string> chrAliases,
        Dictionary<string, string> assetAliases,
        Dictionary<string, string> mapPieceAliases,
        List<ERPortCandidate> output,
        HashSet<string> seenKeys)
    {
        var chrDir = Path.Combine(rootDir, "chr");
        if (Directory.Exists(chrDir))
        {
            foreach (var file in Directory.EnumerateFiles(chrDir, "*.chrbnd.dcx", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(file);
                var id = StripSuffix(fileName, ".chrbnd.dcx").ToLowerInvariant();
                if (!id.StartsWith('c') || id == "c0000")
                    continue;
                AddCandidate(output, seenKeys, game, ERPortAssetKind.Character, id, $"/chr/{fileName}", "", chrAliases, mount);
            }
        }

        if (game == ERPortSourceGame.DS3)
        {
            var objDir = Path.Combine(rootDir, "obj");
            if (Directory.Exists(objDir))
            {
                foreach (var file in Directory.EnumerateFiles(objDir, "*.objbnd.dcx", SearchOption.TopDirectoryOnly))
                {
                    var fileName = Path.GetFileName(file);
                    var id = StripSuffix(fileName, ".objbnd.dcx").ToLowerInvariant();
                    AddCandidate(output, seenKeys, game, ERPortAssetKind.PropOrAsset, id, $"/obj/{fileName}", "", assetAliases, mount);
                }
            }
        }
        else
        {
            var aegDir = Path.Combine(rootDir, "asset", "aeg");
            if (Directory.Exists(aegDir))
            {
                foreach (var file in Directory.EnumerateFiles(aegDir, "*.geombnd.dcx", SearchOption.AllDirectories))
                {
                    var rel = "/" + Path.GetRelativePath(rootDir, file).Replace('\\', '/').ToLowerInvariant();
                    var id = StripSuffix(Path.GetFileName(file), ".geombnd.dcx").ToLowerInvariant();
                    AddCandidate(output, seenKeys, game, ERPortAssetKind.PropOrAsset, id, rel, "", assetAliases, mount);
                }
            }
        }

        var mapDir = Path.Combine(rootDir, "map");
        if (Directory.Exists(mapDir))
        {
            foreach (var file in Directory.EnumerateFiles(mapDir, "*.mapbnd.dcx", SearchOption.AllDirectories))
            {
                var rel = "/" + Path.GetRelativePath(rootDir, file).Replace('\\', '/').ToLowerInvariant();
                var stem = StripSuffix(Path.GetFileName(file), ".mapbnd.dcx").ToLowerInvariant();
                var mapId = ExtractMapIdFromStem(stem);
                AddCandidate(output, seenKeys, game, ERPortAssetKind.MapPiece, stem, rel, mapId, mapPieceAliases, mount);
            }
        }
    }

    private static void ScanVfsDirectory(
        ERCrossGameSourceMount mount,
        string vfsDir,
        string suffix,
        ERPortSourceGame game,
        ERPortAssetKind kind,
        Dictionary<string, string> aliases,
        List<ERPortCandidate> output,
        HashSet<string> seenKeys)
    {
        if (!mount.VFS.TryGetDirectory(vfsDir, out var dir))
            return;

        foreach (var fileName in dir.EnumerateFileNames())
        {
            if (!fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                continue;

            var id = StripSuffix(fileName, suffix).ToLowerInvariant();
            if (kind == ERPortAssetKind.Character && (id == "c0000" || !id.StartsWith('c')))
                continue;

            AddCandidate(output, seenKeys, game, kind, id, $"{vfsDir}/{fileName}", "", aliases, mount);
        }
    }

    private static void ScanVfsSubdirectories(
        ERCrossGameSourceMount mount,
        string parentVfsDir,
        string suffix,
        ERPortSourceGame game,
        ERPortAssetKind kind,
        Dictionary<string, string> aliases,
        List<ERPortCandidate> output,
        HashSet<string> seenKeys)
    {
        if (!mount.VFS.TryGetDirectory(parentVfsDir, out var parent))
            return;

        foreach (var subName in parent.EnumerateDirectoryNames())
        {
            var subPath = $"{parentVfsDir}/{subName}";
            ScanVfsDirectory(mount, subPath, suffix, game, kind, aliases, output, seenKeys);
        }
    }

    private static void ScanMapPiecesVfs(
        ERCrossGameSourceMount mount,
        ERPortSourceGame game,
        Dictionary<string, string> aliases,
        List<ERPortCandidate> output,
        HashSet<string> seenKeys)
    {
        if (!mount.VFS.TryGetDirectory("/map", out var mapRoot))
            return;

        foreach (var sub1 in mapRoot.EnumerateDirectoryNames())
        {
            var sub1Path = $"/map/{sub1}";
            if (!mount.VFS.TryGetDirectory(sub1Path, out var d1))
                continue;

            foreach (var fileName in d1.EnumerateFileNames())
            {
                if (fileName.EndsWith(".mapbnd.dcx", StringComparison.OrdinalIgnoreCase))
                {
                    var stem = StripSuffix(fileName, ".mapbnd.dcx").ToLowerInvariant();
                    AddCandidate(output, seenKeys, game, ERPortAssetKind.MapPiece, stem, $"{sub1Path}/{fileName}", sub1, aliases, mount);
                }
            }

            foreach (var sub2 in d1.EnumerateDirectoryNames())
            {
                var sub2Path = $"{sub1Path}/{sub2}";
                if (!mount.VFS.TryGetDirectory(sub2Path, out var d2))
                    continue;

                foreach (var fileName in d2.EnumerateFileNames())
                {
                    if (fileName.EndsWith(".mapbnd.dcx", StringComparison.OrdinalIgnoreCase))
                    {
                        var stem = StripSuffix(fileName, ".mapbnd.dcx").ToLowerInvariant();
                        AddCandidate(output, seenKeys, game, ERPortAssetKind.MapPiece, stem, $"{sub2Path}/{fileName}", sub2, aliases, mount);
                    }
                }
            }
        }
    }

    private static void AddCandidate(
        List<ERPortCandidate> output,
        HashSet<string> seenKeys,
        ERPortSourceGame game,
        ERPortAssetKind kind,
        string id,
        string primaryVfsPath,
        string sourceMapId,
        Dictionary<string, string> aliases,
        ERCrossGameSourceMount mount)
    {
        var key = $"{kind}:{id}";
        if (!seenKeys.Add(key))
            return;

        var related = new List<string>();
        if (kind == ERPortAssetKind.Character)
        {
            string[] candidates =
            [
                $"/chr/{id}.anibnd.dcx",
                $"/chr/{id}.texbnd.dcx",
                $"/chr/{id}_h.texbnd.dcx",
                $"/chr/{id}_l.texbnd.dcx",
                $"/script/{id}.luabnd.dcx"
            ];
            foreach (var p in candidates)
            {
                if (mount.FileExists(p))
                    related.Add(p);
            }
        }
        else if (kind == ERPortAssetKind.PropOrAsset && game == ERPortSourceGame.Nightreign)
        {
            var stem = primaryVfsPath[..^".geombnd.dcx".Length];
            if (mount.FileExists($"{stem}_h.geomhkxbnd.dcx")) related.Add($"{stem}_h.geomhkxbnd.dcx");
            if (mount.FileExists($"{stem}_l.geomhkxbnd.dcx")) related.Add($"{stem}_l.geomhkxbnd.dcx");
        }

        var aliasName = aliases.TryGetValue(id, out var found) && !string.IsNullOrWhiteSpace(found) ? found : id;
        output.Add(new ERPortCandidate(game, kind, id, aliasName, primaryVfsPath, sourceMapId ?? "", related));
    }

    private static string ExtractMapIdFromStem(string stem)
    {
        if (stem.Length >= 12 && stem[0] == 'm' && stem[3] == '_' && stem[6] == '_' && stem[9] == '_')
            return stem[..12];
        return "";
    }

    private static string StripSuffix(string value, string suffix) =>
        value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? value[..^suffix.Length]
            : value;

    private static Dictionary<string, string> LoadAliasDictionary(ERPortSourceGame game, string fileName)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folder = game == ERPortSourceGame.DS3 ? "DS3" : "NR";

        string[] roots =
        [
            Path.Combine(AppContext.BaseDirectory, "Assets", "Aliases", folder, fileName),
            Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Aliases", folder, fileName),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Smithbox.Data", "Assets", "Aliases", folder, fileName)),
            Path.Combine(@"e:\SmithboxEnhanced\src\Smithbox.Data\Assets\Aliases", folder, fileName)
        ];

        var path = roots.FirstOrDefault(File.Exists);
        if (path == null)
            return dict;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return dict;

            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (elem.TryGetProperty("ID", out var idProp) && elem.TryGetProperty("Name", out var nameProp))
                {
                    var id = (idProp.GetString() ?? "").Trim();
                    var name = (nameProp.GetString() ?? "").Trim();
                    if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                        dict.TryAdd(id, name);
                }
            }
        }
        catch
        {
        }

        return dict;
    }
}
