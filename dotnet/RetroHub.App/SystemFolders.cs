using RetroHub.Sync;

namespace RetroHub.App;

enum LibrarySystem
{
    Roms,
    PlayStation2,
    GameCube,
    Wii,
    Gba,
    Xbox,
    Psp,
    PlayStation2Bios,
    XboxBios,
    Xbox360,
    PlayStation,
    PlayStationBios,
    Dreamcast,
    DreamcastSystem,
    WiiU,
    WiiUSystem
}

readonly record struct PickedFolder(string Path, string? Bookmark);

static class SystemFolders
{
    private static Catalog? _catalog;
    private static FileStore? _files;
    public static void BindBios(FileStore files) => _files = files;
    public static void Bind(Catalog catalog)
    {
        _catalog = catalog;
        foreach (var system in All)
        {
            if (catalog.LibraryFolder(Key(system)) is not null) continue;
            string path = Preferences.Get(Key(system), "").Trim();
            if (path.Length != 0) catalog.SaveLibraryFolder(Key(system), path, Preferences.Get(BookmarkKey(system), ""));
        }
    }
    public static IReadOnlyList<LibrarySystem> All { get; } =
    [
        LibrarySystem.Roms,
        LibrarySystem.PlayStation,
        LibrarySystem.Dreamcast,
        LibrarySystem.WiiU,
        LibrarySystem.PlayStation2,
        LibrarySystem.GameCube,
        LibrarySystem.Wii,
        LibrarySystem.Gba,
        LibrarySystem.Xbox,
        LibrarySystem.Xbox360,
        LibrarySystem.Psp,
        LibrarySystem.PlayStationBios,
        LibrarySystem.DreamcastSystem,
        LibrarySystem.WiiUSystem,
        LibrarySystem.PlayStation2Bios,
        LibrarySystem.XboxBios
    ];

    public static string Name(LibrarySystem system) => system switch
    {
        LibrarySystem.Roms => "ROM library (system subfolders)",
        LibrarySystem.PlayStation2 => "PlayStation 2",
        LibrarySystem.PlayStation => "PlayStation",
        LibrarySystem.PlayStationBios => "PlayStation BIOS (optional)",
        LibrarySystem.Dreamcast => "Dreamcast",
        LibrarySystem.DreamcastSystem => "Dreamcast system files (optional)",
        LibrarySystem.WiiU => "Wii U",
        LibrarySystem.WiiUSystem => "Wii U system files (optional)",
        LibrarySystem.PlayStation2Bios => "PlayStation 2 BIOS",
        LibrarySystem.GameCube => "GameCube",
        LibrarySystem.Wii => "Wii",
        LibrarySystem.Gba => "GBA",
        LibrarySystem.Xbox => "Xbox",
        LibrarySystem.Xbox360 => "Xbox 360",
        LibrarySystem.Psp => "PlayStation Portable",
        LibrarySystem.XboxBios => "Xbox BIOS",
        _ => "System"
    };

    public static string Key(LibrarySystem system) => system switch
    {
        LibrarySystem.Roms => "romsDirectory",
        LibrarySystem.PlayStation2 => "ps2Directory",
        LibrarySystem.PlayStation => "ps1Directory",
        LibrarySystem.PlayStationBios => "ps1BiosDirectory",
        LibrarySystem.Dreamcast => "dreamcastDirectory",
        LibrarySystem.DreamcastSystem => "dreamcastSystemDirectory",
        LibrarySystem.WiiU => "wiiuDirectory",
        LibrarySystem.WiiUSystem => "wiiuSystemDirectory",
        LibrarySystem.PlayStation2Bios => "ps2BiosDirectory",
        LibrarySystem.GameCube => "gamecubeDirectory",
        LibrarySystem.Wii => "wiiDirectory",
        LibrarySystem.Gba => "gbaDirectory",
        LibrarySystem.Xbox => "xboxDirectory",
        LibrarySystem.Xbox360 => "xbox360Directory",
        LibrarySystem.Psp => "pspDirectory",
        LibrarySystem.XboxBios => "xboxBiosDirectory",
        _ => "folder"
    };

    public static string? SystemId(LibrarySystem system) => system switch
    {
        LibrarySystem.Roms => "auto",
        LibrarySystem.PlayStation2 => "ps2",
        LibrarySystem.PlayStation => "ps1",
        LibrarySystem.Dreamcast => "dreamcast",
        LibrarySystem.WiiU => "wiiu",
        LibrarySystem.GameCube => "gamecube",
        LibrarySystem.Wii => "wii",
        LibrarySystem.Gba => "gba",
        LibrarySystem.Xbox => "xbox",
        LibrarySystem.Xbox360 => "xbox360",
        LibrarySystem.Psp => "psp",
        _ => null
    };

    public static IReadOnlyList<ConsoleRoot> GameRoots()
    {
        var roots = new List<ConsoleRoot>();
        foreach (var system in All)
        {
            var id = SystemId(system);
            if (id is null)
                continue;
            var directory = DirectoryForPlay(system);
            if (string.IsNullOrWhiteSpace(directory))
                continue;
            roots.Add(new ConsoleRoot(id, directory));
        }
        return roots;
    }

    public static string? BiosDirectory() => DirectoryForPlay(LibrarySystem.PlayStation2Bios);

    public static string? XboxBiosDirectory() => DirectoryForPlay(LibrarySystem.XboxBios);

    public static void ScopeXboxMachineFolder() =>
        SystemFolderPicker.ScopeMachineFolder(Bookmark(LibrarySystem.XboxBios));

    public static string? Directory(LibrarySystem system)
    {
        var value = (_catalog?.LibraryFolder(Key(system))?.Location ?? Preferences.Get(Key(system), "")).Trim();
        if (value.Length == 0 && _catalog is not null && _files is not null
            && system is LibrarySystem.PlayStation2Bios or LibrarySystem.XboxBios)
            return BiosSync.InstallAvailable(_catalog, _files, system == LibrarySystem.PlayStation2Bios ? "ps2" : "xbox",
                Path.Combine(FileSystem.Current.AppDataDirectory, "synced-bios"));
        return value.Length == 0 ? null : value;
    }

    public static string Line(LibrarySystem system) => Directory(system) ?? "no folder yet";

    public static string? DirectoryForPlay(LibrarySystem system)
    {
        var stored = Directory(system);
        var accessible = SystemFolderPicker.BeginAccess(Bookmark(system), stored);
        if (string.IsNullOrWhiteSpace(accessible))
            return stored;
        if (!string.Equals(accessible, stored, StringComparison.Ordinal))
        {
            _catalog?.SaveLibraryFolder(Key(system), accessible, Bookmark(system));
            Preferences.Set(Key(system), accessible);
        }
        return accessible;
    }

    public static async Task<string?> PickAsync(LibrarySystem system)
    {
        var current = Directory(system);
        SystemFolderPicker.BeginAccess(Bookmark(system), current);
        var picked = await SystemFolderPicker.PickAsync(current);
        if (picked is null)
            return null;
#if ANDROID
        if (system is LibrarySystem.PlayStationBios or LibrarySystem.PlayStation2Bios or LibrarySystem.XboxBios
                or LibrarySystem.DreamcastSystem or LibrarySystem.WiiUSystem
            && picked.Value.Path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            picked = await AndroidBiosImport.ImportAsync(picked.Value.Path);
#endif
        var path = Clean(picked.Value.Path);
        if (path is null)
            return "A folder is required.";
        if (_catalog is null) throw new InvalidOperationException("The library database is not ready.");
        _catalog.SaveLibraryFolder(Key(system), path, picked.Value.Bookmark);
        Preferences.Set(Key(system), path);
        Preferences.Set(BookmarkKey(system), picked.Value.Bookmark ?? "");
        return null;
    }

    static string BookmarkKey(LibrarySystem system) => Key(system) + "Bookmark";

    static string? Bookmark(LibrarySystem system)
    {
        var value = (_catalog?.LibraryFolder(Key(system))?.AccessToken ?? Preferences.Get(BookmarkKey(system), "")).Trim();
        return value.Length == 0 ? null : value;
    }

    static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var trimmed = path.Trim();
        if (trimmed.Length > 1)
            trimmed = trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length == 0 ? null : trimmed;
    }
}

static partial class SystemFolderPicker
{
    public static async Task<PickedFolder?> PickAsync(string? initialDirectory)
    {
        try
        {
            var picked = await PickPlatformAsync(initialDirectory);
            if (picked is null)
                return null;
            if (!IsFile(picked.Value.Path))
                return picked;
            var parent = Path.GetDirectoryName(picked.Value.Path);
            return string.IsNullOrEmpty(parent) ? null : new PickedFolder(parent, null);
        }
        catch (PlatformNotSupportedException)
        {
            return await PickFileParentAsync();
        }
    }

    public static partial string? BeginAccess(string? bookmark, string? path);

    public static partial void ScopeMachineFolder(string? bookmark);

    private static partial Task<PickedFolder?> PickPlatformAsync(string? initialDirectory);

    static async Task<PickedFolder?> PickFileParentAsync()
    {
        var picked = await FilePicker.Default.PickAsync();
        if (picked is null)
            return null;
        var directory = Path.GetDirectoryName(picked.FullPath);
        return string.IsNullOrEmpty(directory) ? null : new PickedFolder(directory, null);
    }

    static bool IsFile(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
