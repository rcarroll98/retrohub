namespace RetroHub.Sync;

public sealed record ConsoleRoot(string SystemName, string Directory);

public static class FolderLibrary
{
    public static string Attribute(string path, IReadOnlyList<ConsoleRoot> roots)
    {
        var console = FolderSystem(path, roots);
        return EmulatorChoice.SystemForFile(Path.GetFileName(path), console);
    }

    public static string? FolderSystem(string path, IReadOnlyList<ConsoleRoot> roots)
    {
        string? system = null;
        var best = -1;
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root.Directory))
                continue;
            if (EmulatorChoice.KnownConsole(root.SystemName) is not { } named)
                continue;
            if (!Contains(root.Directory, path))
                continue;
            int length;
            try
            {
                length = Full(root.Directory).Length;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
                continue;
            }
            if (length <= best)
                continue;
            best = length;
            system = named;
        }
        return system;
    }

    public static void Apply(
        Catalog catalog,
        IReadOnlyList<ConsoleRoot> roots,
        string? biosDirectory = null,
        IEnumerable<string>? genericPaths = null,
        string? xboxBiosDirectory = null)
    {
        var usable = roots
            .Where(root => EmulatorChoice.KnownConsole(root.SystemName) is not null && !string.IsNullOrWhiteSpace(root.Directory))
            .ToArray();

        foreach (var game in catalog.GameLocations())
        {
            if (string.IsNullOrWhiteSpace(game.SourcePath) || UnderBios(game.SourcePath, biosDirectory, xboxBiosDirectory))
                continue;
            var console = FolderSystem(game.SourcePath, usable);
            if (console is null || console == game.SystemName)
                continue;
            try
            {
                catalog.SetSystemAndSource(game.Id, console, Full(game.SourcePath));
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
            {
            }
        }

        var files = new List<string>();
        var seen = new HashSet<string>(Comparer);
        var admitted = new HashSet<string>(Comparer);
        foreach (var root in usable)
        {
            foreach (var file in PlayableUnder(root.Directory, biosDirectory, xboxBiosDirectory))
                Add(files, seen, file);
        }
        if (genericPaths is not null)
        {
            foreach (var path in genericPaths)
            {
                Admit(path, biosDirectory, xboxBiosDirectory, admitted);
                Collect(path, biosDirectory, xboxBiosDirectory, files, seen);
            }
        }

        var removed = ActiveRemovals(catalog, admitted);
        var locations = catalog.GameLocations().ToList();
        var unlocated = locations
            .Where(game => string.IsNullOrWhiteSpace(game.SourcePath) && Identifiers.IsSha256(game.RomHash))
            .ToList();

        foreach (var file in files)
        {
            var system = Attribute(file, usable);
            var located = IndexOfPath(locations, file);
            if (located >= 0)
            {
                if (locations[located].SystemName != system)
                {
                    catalog.SetSystemAndSource(locations[located].Id, system, file);
                    locations[located] = locations[located] with { SystemName = system, SourcePath = file };
                }
                continue;
            }

            if (IsRemoved(removed, file))
                continue;

            long size;
            try
            {
                size = new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (unlocated.Any(game => game.Size == size))
            {
                string hash;
                try
                {
                    hash = Hash(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                if (ClaimHash(catalog, locations, unlocated, hash, system, file))
                    continue;
            }

            var title = Title(file);
            var id = catalog.AddFolderGame(title, system, file, size);
            locations.Add(new GameLocation(id, title, system, "folder-" + id, size, file));
        }
    }

    private static List<string> ActiveRemovals(Catalog catalog, HashSet<string> admitted)
    {
        var removed = catalog.RemovedSources().ToList();
        if (admitted.Count == 0 || removed.Count == 0)
            return removed;
        var forget = new List<string>();
        foreach (var path in removed)
        {
            foreach (var file in admitted)
            {
                if (!Same(path, file))
                    continue;
                forget.Add(path);
                break;
            }
        }
        if (forget.Count == 0)
            return removed;
        catalog.ForgetRemovedSources(forget);
        var gone = new HashSet<string>(forget, StringComparer.Ordinal);
        removed.RemoveAll(gone.Contains);
        return removed;
    }

    private static bool IsRemoved(List<string> removed, string file)
    {
        foreach (var path in removed)
        {
            if (Same(path, file))
                return true;
        }
        return false;
    }

    private static void Admit(string path, string? biosDirectory, string? xboxBiosDirectory, HashSet<string> admitted)
    {
        if (string.IsNullOrWhiteSpace(path) || UnderBios(path, biosDirectory, xboxBiosDirectory) || IsDirectory(path))
            return;
        if (IsPlayable(path) && IsRegularFile(path))
            admitted.Add(Full(path));
    }

    private static bool ClaimHash(
        Catalog catalog,
        List<GameLocation> locations,
        List<GameLocation> unlocated,
        string hash,
        string system,
        string file)
    {
        var found = false;
        for (var i = 0; i < locations.Count; i++)
        {
            if (!string.Equals(locations[i].RomHash, hash, StringComparison.Ordinal))
                continue;
            found = true;
            if (!string.IsNullOrWhiteSpace(locations[i].SourcePath))
                continue;
            catalog.SetSystemAndSource(locations[i].Id, system, file);
            locations[i] = locations[i] with { SystemName = system, SourcePath = file };
        }
        if (!found)
            return false;
        unlocated.RemoveAll(game => string.Equals(game.RomHash, hash, StringComparison.Ordinal));
        return true;
    }

    private static void Collect(string path, string? biosDirectory, string? xboxBiosDirectory, List<string> files, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(path) || UnderBios(path, biosDirectory, xboxBiosDirectory))
            return;
        if (IsDirectory(path))
        {
            foreach (var file in PlayableUnder(path, biosDirectory, xboxBiosDirectory))
                Add(files, seen, file);
            return;
        }
        if (IsPlayable(path) && IsRegularFile(path))
            Add(files, seen, Full(path));
    }

    private static void Add(List<string> files, HashSet<string> seen, string file)
    {
        if (seen.Add(Key(file)))
            files.Add(file);
    }

    private static List<string> PlayableUnder(string directory, string? biosDirectory, string? xboxBiosDirectory)
    {
        var found = new List<string>();
        if (string.IsNullOrWhiteSpace(directory) || UnderBios(directory, biosDirectory, xboxBiosDirectory) || !IsDirectory(directory))
            return found;
        var pending = new Stack<string>();
        var seen = new HashSet<string>(Comparer);
        pending.Push(Full(directory));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            if (!seen.Add(Key(dir)))
                continue;
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                string name;
                try
                {
                    name = Path.GetFileName(entry);
                }
                catch (IOException)
                {
                    continue;
                }
                if (name.Length == 0 || name[0] == '.')
                    continue;
                if (UnderBios(entry, biosDirectory, xboxBiosDirectory))
                    continue;
                if (IsDirectory(entry))
                {
                    pending.Push(Full(entry));
                    continue;
                }
                if (IsPlayable(entry) && IsRegularFile(entry))
                    found.Add(Full(entry));
            }
        }
        return found;
    }

    public static bool IsPlayable(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".iso", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".cso", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".chd", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gcm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gcz", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".dol", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tgc", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wbfs", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rvz", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wia", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wad", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gba", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pbp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wua", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wud", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".wux", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".rpx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".cdi", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xiso", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDirectory(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && !IsLink(info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsRegularFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && !IsLink(info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsLink(FileSystemInfo info)
    {
        if (info.LinkTarget is not null)
            return true;
        try
        {
            return (info.Attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool UnderBios(string path, string? biosDirectory, string? xboxBiosDirectory = null)
    {
        return UnderOne(path, biosDirectory) || UnderOne(path, xboxBiosDirectory);
    }

    private static bool UnderOne(string path, string? biosDirectory)
    {
        if (string.IsNullOrWhiteSpace(biosDirectory))
            return false;
        return Same(biosDirectory, path) || Contains(biosDirectory, path);
    }

    private static bool Contains(string directory, string path)
    {
        try
        {
            var root = Full(directory);
            var full = Full(path);
            if (root.Length == 0 || full.Length == 0 || string.Equals(root, full, Comparison))
                return false;
            return full.StartsWith(root + Path.DirectorySeparatorChar, Comparison);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool Same(string left, string right)
    {
        try
        {
            return string.Equals(Full(left), Full(right), Comparison);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static int IndexOfPath(List<GameLocation> locations, string file)
    {
        for (var i = 0; i < locations.Count; i++)
        {
            if (locations[i].SourcePath is { } path && Same(path, file))
                return i;
        }
        return -1;
    }

    private static string Title(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(name) ? "game" : name;
    }

    private static string Hash(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha = SHA256.Create();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            sha.TransformBlock(buffer, 0, read, null, 0);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
    }

    private static string Full(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string Key(string path) => Full(path);

    private static StringComparison Comparison =>
        OperatingSystem.IsLinux() || OperatingSystem.IsAndroid()
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

    private static StringComparer Comparer =>
        Comparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
}
