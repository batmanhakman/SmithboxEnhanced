using Andre.IO.VFS;
using SoulsFormats;
using StudioCore.Application;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

/// <summary>All paths are relative to one writable project. Defer publication until conversion has succeeded.</summary>
internal sealed class ERPortFileBatch
{
    private readonly ProjectEntry project;
    private readonly RealVirtualFileSystem fs;
    private readonly bool allowOverwrite;
    private readonly Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> createOnly = new(StringComparer.OrdinalIgnoreCase);
    private byte[] originalRegulation;

    public ERPortFileBatch(ProjectEntry project, bool allowOverwrite)
    {
        this.project = project;
        this.allowOverwrite = allowOverwrite;
        if (project.Descriptor != null && project.Descriptor.ProjectType != ProjectType.ER)
            throw new InvalidOperationException("Select an Elden Ring project.");
        fs = project.VFS.ProjectFS as RealVirtualFileSystem;
        if (fs == null || fs.IsReadOnly || fs == project.VFS.VanillaFS)
            throw new InvalidOperationException("Select a writable ER mod directory.");
        if (!string.IsNullOrWhiteSpace(project.Descriptor?.DataPath))
            RejectSource(project.Descriptor.DataPath);
    }

    private string Root => Path.GetFullPath(((RealVirtualFileSystem.RealVirtualDirectory)fs.FsRoot).path);

    public void RejectSource(string source)
    {
        if (Path.GetRelativePath(source, Root) == ".")
            throw new InvalidOperationException("The project folder must be separate from the source game folder.");
    }

    public void AddRegulation(byte[] bytes, byte[] original)
    {
        originalRegulation = original;
        Add("regulation.bin", bytes);
    }

    public void RequireNewFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var relative = ERWorldCreatorConstants.ToProjectRelativePath(path);
            if (!files.ContainsKey(relative))
                throw new InvalidOperationException($"Missing staged file '{path}'.");
            createOnly.Add(relative);
        }
    }

    public void Add(string path, byte[] bytes)
    {
        var relative = ERWorldCreatorConstants.ToProjectRelativePath(path);
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)
            || relative.Split(Path.DirectorySeparatorChar).Any(s => s is ".." or "." or ""))
            throw new InvalidDataException($"Invalid project file name '{path}'.");
        if (bytes == null || bytes.Length == 0)
            throw new InvalidDataException($"Refusing empty output '{path}'.");
        if (relative.EndsWith("bnd.dcx", StringComparison.OrdinalIgnoreCase))
        {
            using var reopened = BND4.Read(bytes);
            if (reopened.Compression != ERWorldCreatorConstants.ErDcxType || reopened.Files.Count == 0 ||
                reopened.Files.Any(f => f.Bytes.Length == 0) || reopened.Files.Select(f => f.ID).Distinct().Count() != reopened.Files.Count)
                throw new InvalidDataException($"Invalid ER binder '{path}': check compression, entries and IDs.");
        }
        if (!files.TryAdd(relative, bytes))
            throw new InvalidDataException($"Duplicate port output '{path}'.");
    }

    public void Commit()
    {
        if (project.VFS?.ProjectFS != fs)
            throw new InvalidOperationException("Project changed during import. Run the port again.");

        var staging = Path.Combine(Root, ".smithbox", "port-" + Guid.NewGuid().ToString("N"));
        var published = new Stack<(string Destination, string Backup)>();
        var ready = new List<(string Temp, string Destination, string Backup)>();
        var cleanup = true;
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var (path, bytes) in files)
            {
                var destination = Path.Combine(Root, path);
                var exists = File.Exists(destination);
                if (path == "regulation.bin")
                {
                    if (exists != (originalRegulation != null) ||
                        (exists && !File.ReadAllBytes(destination).AsSpan().SequenceEqual(originalRegulation)))
                        throw new IOException("regulation.bin changed during conversion. Reload the project and retry.");
                }
                else
                {
                    if (project.VFS.VanillaFS?.FileExists(path) == true)
                        throw new IOException($"Refusing to replace vanilla ER file '{path}'.");
                    if (exists && (!allowOverwrite || createOnly.Contains(path)))
                        throw new IOException($"'{path}' already exists in the project. Choose a free ID.");
                }
                var temp = Path.Combine(staging, path);
                Directory.CreateDirectory(Path.GetDirectoryName(temp));
                File.WriteAllBytes(temp, bytes);
                if (!File.ReadAllBytes(temp).AsSpan().SequenceEqual(bytes))
                    throw new IOException($"Staged data failed verification for '{path}'.");
                ready.Add((temp, destination, exists ? temp + ".bak" : null));
            }

            foreach (var (temp, destination, backup) in ready)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    // File.Move without overwrite also rejects files created after preflight.
                    if (backup == null)
                        File.Move(temp, destination);
                    else
                        File.Replace(temp, destination, backup);
                }
                catch (Exception ex)
                {
                    throw new IOException($"Cannot install '{destination}'. Check for locked files or a conflicting directory. {ex.Message}", ex);
                }
                published.Push((destination, backup));
            }
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var (destination, backup) in published)
            {
                try
                {
                    if (backup == null)
                    {
                        var path = Path.GetRelativePath(Root, destination);
                        if (createOnly.Contains(path) && File.Exists(destination) &&
                            !File.ReadAllBytes(destination).AsSpan().SequenceEqual(files[path]))
                            throw new IOException($"'{path}' changed during installation. The edited file was retained.");
                        File.Delete(destination);
                    }
                    else
                        File.Move(backup, destination, true);
                }
                catch (Exception ex) { errors.Add(ex); }
            }
            if (errors.Count > 1)
            {
                cleanup = false;
                throw new AggregateException($"Restore incomplete. Keep the backups in '{staging}'.", errors);
            }
            throw;
        }
        finally
        {
            if (cleanup && Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException) { /* A scanner may still hold the temporary files. */ }
                catch (UnauthorizedAccessException) { /* Do not turn a completed import into a failure. */ }
            }
        }
    }
}
