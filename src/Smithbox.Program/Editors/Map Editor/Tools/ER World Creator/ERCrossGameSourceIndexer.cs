using Andre.Core;
using Andre.Core.Util;
using Andre.Formats;
using Andre.IO.VFS;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public enum ERPortSourceGame
{
    DS3 = 0,
    Nightreign = 1,
    Sekiro = 2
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

internal static class ERPortAssets
{
    public static string Find(params string[] segments)
    {
        var path = Path.Combine(segments);
        foreach (var root in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory,
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Smithbox.Data") })
        {
            var file = Path.GetFullPath(Path.Combine(root, "Assets", path));
            if (File.Exists(file))
                return file;
        }
        return null;
    }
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

    public static ERCrossGameSourceMount Open(ERPortSourceGame game, string rootDirectory, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(rootDirectory))
            throw new DirectoryNotFoundException($"Source game directory does not exist: '{rootDirectory}'.");

        var (profile, dictionaryName) = game switch
        {
            ERPortSourceGame.DS3 => (Game.DS3, "DarkSouls3Dictionary.txt"),
            ERPortSourceGame.Sekiro => (Game.SDT, "SekiroDictionary.txt"),
            ERPortSourceGame.Nightreign => (Game.NR, "EldenRingNightreignDictionary.txt"),
            _ => throw new ArgumentOutOfRangeException(nameof(game))
        };
        var warnings = new List<string>();
        var archives = new List<BinderArchive>();
        var loose = new RealVirtualFileSystem(rootDirectory, true);
        try
        {
            foreach (var name in BinderArchive.GetArchiveNames(profile))
            {
                token.ThrowIfCancellationRequested();
                var bhd = Path.Combine(rootDirectory, name + ".bhd");
                var bdt = Path.ChangeExtension(bhd, ".bdt");
                if (!File.Exists(bhd) && !File.Exists(bdt))
                    continue;
                if (!File.Exists(bhd) || !File.Exists(bdt))
                {
                    warnings.Add($"Incomplete archive: missing {name}{(File.Exists(bhd) ? ".bdt" : ".bhd")}.");
                    continue;
                }
                try
                {
                    if (new FileInfo(bdt).Length == 0 || new FileInfo(bhd).Length < 4)
                        throw new InvalidDataException("Empty or truncated archive.");
                    archives.Add(new BinderArchive(bhd, bdt, profile));
                }
                catch (Exception ex)
                {
                    warnings.Add($"Skipped {name}.bhd/.bdt: {ex.Message}");
                }
            }

            VirtualFileSystem fs = loose;
            if (archives.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                var path = ERPortAssets.Find("UXM Dictionaries", dictionaryName);
                if (path == null)
                    throw new FileNotFoundException($"Restore Assets/UXM Dictionaries/{dictionaryName} to browse packed files.");
                var dictionary = new BhdDictionary(File.ReadAllText(path), profile.AsBhdGame().Value);
                var packed = new ArchiveBinderVirtualFileSystem(archives.ToArray(), dictionary);
                token.ThrowIfCancellationRequested();
                fs = new CompundVirtualFileSystem([loose, packed]);
                // Compound VFS normally borrows the project's layers. This mount owns both.
                fs.AddDisposable(packed);
                fs.AddDisposable(loose);
            }
            var mount = new ERCrossGameSourceMount(game, rootDirectory, fs);
            mount.MountWarnings.AddRange(warnings);
            return mount;
        }
        catch
        {
            foreach (var archive in archives)
                archive.Dispose();
            loose.Dispose();
            throw;
        }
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
}

public static class ERCrossGameSourceIndexer
{
    public static ERPortSourceIndexResult ScanSourceDirectory(ERPortSourceGame game, string sourceDirectory, CancellationToken token = default)
    {
        var result = new ERPortSourceIndexResult
        {
            SourceGame = game,
            SourceDirectory = sourceDirectory ?? ""
        };

        if (string.IsNullOrWhiteSpace(sourceDirectory))
        {
            result.Error = $"Choose a {game} game or unpacked folder before scanning.";
            return result;
        }

        if (!Directory.Exists(sourceDirectory))
        {
            result.Error = $"Source directory not found: '{sourceDirectory}'.";
            return result;
        }

        try
        {
            using var mount = ERCrossGameSourceMount.Open(game, sourceDirectory, token);
            result.Warnings.AddRange(mount.MountWarnings);

            var chrAliases = LoadAliasDictionary(game, "Characters.json");
            var assetAliases = LoadAliasDictionary(game, "Assets.json");
            var mapPieceAliases = LoadAliasDictionary(game, "MapPieces.json");

            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Scan("/chr", ".chrbnd.dcx", ERPortAssetKind.Character, chrAliases, 0);
            if (game == ERPortSourceGame.Nightreign)
                Scan("/asset/aeg", ".geombnd.dcx", ERPortAssetKind.PropOrAsset, assetAliases, 2);
            else
                Scan("/obj", ".objbnd.dcx", ERPortAssetKind.PropOrAsset, assetAliases, 0);
            Scan("/map", ".mapbnd.dcx", ERPortAssetKind.MapPiece, mapPieceAliases, 3);

            void Scan(string folder, string suffix, ERPortAssetKind kind, Dictionary<string, string> aliases, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (!mount.VFS.TryGetDirectory(folder, out var dir))
                    return;
                foreach (var file in dir.EnumerateFileNames())
                {
                    token.ThrowIfCancellationRequested();
                    if (!file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var id = file[..^suffix.Length].ToLowerInvariant();
                    if (kind == ERPortAssetKind.Character &&
                        (id.Length != 5 || id[0] != 'c' || id == "c0000" || !id.Skip(1).All(char.IsAsciiDigit)))
                        continue;
                    var mapId = kind == ERPortAssetKind.MapPiece ? ExtractMapIdFromStem(id) : "";
                    AddCandidate(result.Candidates, seenKeys, game, kind, id, $"{folder}/{file}", mapId, aliases, mount);
                }
                if (depth > 0)
                    foreach (var child in dir.EnumerateDirectoryNames())
                        Scan($"{folder}/{child}", suffix, kind, aliases, depth - 1);
            }

            if (result.Candidates.Count == 0)
            {
                result.Error = $"No {game} characters, objects or map pieces found in '{sourceDirectory}'. " +
                    string.Join(" ", result.Warnings);
                return result;
            }

            result.Candidates.Sort((a, b) =>
            {
                int cmp = a.Kind.CompareTo(b.Kind);
                return cmp != 0 ? cmp : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });

            result.Success = true;
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            result.Error = $"Failed to scan {game} directory: {ex.Message}";
            return result;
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

    private static Dictionary<string, string> LoadAliasDictionary(ERPortSourceGame game, string fileName)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var folder = game switch
        {
            ERPortSourceGame.DS3 => "DS3",
            ERPortSourceGame.Sekiro => "SDT",
            ERPortSourceGame.Nightreign => "NR",
            _ => throw new ArgumentOutOfRangeException(nameof(game))
        };
        var path = ERPortAssets.Find("Aliases", folder, fileName);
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
