using System.IO.Compression;

namespace RetroHub.Sync;

public static class SaveCapture
{
    public static string? AfterStop(
        IEmulatorControl engine,
        string saveDirectory,
        FileStore files,
        Catalog catalog,
        string gameId,
        string authorDeviceId)
    {
        engine.Stop();
        var hash = SaveFolder.Archive(saveDirectory, files);
        if (hash is null)
            return null;
        catalog.NoteFile(hash, files.Length(hash));
        var parent = catalog.SingleTip(gameId);
        catalog.AddSnapshot(Guid.NewGuid().ToString("N"), gameId, hash, authorDeviceId, parent, DateTimeOffset.UtcNow);
        return hash;
    }
}

public static class SaveFolder
{
    public static string? Archive(string saveDirectory, FileStore files)
    {
        if (!TrySaveRoot(saveDirectory, out var root))
            return null;
        string[] paths;
        try
        {
            paths = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        Array.Sort(paths, StringComparer.Ordinal);
        using var memory = new MemoryStream();
        var wrote = false;
        try
        {
            // A name encoding skips ZipHelper.GetEncoding. Leaving a game was
            // dying in that entry-name path with a fatal CLR error.
            using var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);
            foreach (var path in paths)
            {
                // Device graphics/CPU profiles are not game progress.
                var fileName = Path.GetFileName(path);
                if (fileName == "retrohub-settings.profile" || fileName.StartsWith("xemu.toml.", StringComparison.Ordinal) && fileName.EndsWith(".profile", StringComparison.Ordinal)) continue;
                if (!TryEntryName(root, path, out var name) || name.StartsWith("Cemu/gameProfiles/default/", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    using var input = new FileStream(
                        path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                    using var output = entry.Open();
                    input.CopyTo(output);
                    wrote = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            return null;
        }

        if (!wrote)
            return null;
        memory.Position = 0;
        return files.Import(memory);
    }

    private static bool TrySaveRoot(string saveDirectory, out string root)
    {
        root = "";
        if (string.IsNullOrWhiteSpace(saveDirectory) || !Directory.Exists(saveDirectory))
            return false;
        try
        {
            root = Path.GetFullPath(saveDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }

        var separator = root.Contains('/') && !root.Contains('\\')
            ? '/'
            : Path.DirectorySeparatorChar;
        if (!root.EndsWith(separator))
            root += separator;
        return true;
    }

    private static bool TryEntryName(string root, string path, out string name)
    {
        name = "";
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!full.StartsWith(root, comparison))
            return false;
        var relative = full[root.Length..].Replace('\\', '/');
        if (relative.Length == 0 || relative.Length > 60000 || relative[0] == '/' || relative.Contains("//", StringComparison.Ordinal) || relative.Contains(':', StringComparison.Ordinal) || relative.Contains('\0', StringComparison.Ordinal))
            return false;
        foreach (var part in relative.Split('/'))
        {
            if (part.Length == 0 || part == "." || part == "..")
                return false;
        }

        name = relative;
        return true;
    }
}
