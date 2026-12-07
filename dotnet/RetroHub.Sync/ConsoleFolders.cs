namespace RetroHub.Sync;

public static class ConsoleFolders
{
    public static string? SystemFromName(string name) => name.Trim().ToLowerInvariant() switch
    {
        "ps2" or "playstation2" or "playstation 2" => "ps2",
        "ps1" or "psx" or "playstation" or "playstation1" or "playstation 1" => "ps1",
        "dc" or "dreamcast" or "sega dreamcast" => "dreamcast",
        "wiiu" or "wii u" or "nintendo wii u" => "wiiu",
        "gc" or "ngc" or "gamecube" or "nintendo gamecube" => "gamecube",
        "wii" or "nintendo wii" => "wii",
        "gba" or "gameboyadvance" or "game boy advance" => "gba",
        "xbox" or "xbox original" or "xemu" => "xbox",
        "xbox360" or "xbox 360" or "xenia" => "xbox360",
        "psp" or "playstation portable" => "psp",
        _ => null
    };
    public static IReadOnlyList<ConsoleRoot> Expand(IReadOnlyList<ConsoleRoot> roots)
    {
        List<ConsoleRoot> result = [];
        void Discover(string path, int depth)
        {
            if (depth > 3 || !Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
            string? system = SystemFromName(Path.GetFileName(path));
            if (system is not null) { result.Add(new(system, path)); return; }
            foreach (string child in Directory.EnumerateDirectories(path)) Discover(child, depth + 1);
        }
        foreach (var root in roots)
        {
            if (root.Directory.StartsWith("content://", StringComparison.OrdinalIgnoreCase)) continue;
            if (root.SystemName == "auto") Discover(root.Directory, 0);
            else result.Add(root);
        }
        return result;
    }
}
