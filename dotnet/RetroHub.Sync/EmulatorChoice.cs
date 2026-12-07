using System.Runtime.InteropServices;

namespace RetroHub.Sync;

public enum EmulatorEngine
{
    Dolphin = 1,
    ArmsX2 = 2,
    Pcsx2 = 3,
    Xbox = 4,
    Ppsspp = 5,
    Xbox360 = 6,
    SwanStation = 7,
    Flycast = 8,
    Cemu = 9
}

public static class EmulatorChoice
{
    public static bool UsesLibretro(EmulatorEngine engine) =>
        engine is EmulatorEngine.SwanStation or EmulatorEngine.Flycast or EmulatorEngine.Cemu;

    public static bool Xbox360CoreLinked { get; set; }

    static readonly System.Text.RegularExpressions.Regex FlatPlatforms=new(
        @"(?<![\p{L}\p{N}])(?:(?<ps2>(?:Sony\s+)?PlayStation\s+2)|(?<psp>(?:Sony\s+)?PlayStation\s+Portable|PSP)|(?<gamecube>(?:Nintendo\s+)?GameCube)|(?<wii>(?:Nintendo\s+)?Wii(?!\s+U\b))|(?<xbox360>(?:Microsoft\s+)?Xbox\s+360)|(?<xbox>(?:Microsoft\s+)?Xbox(?!\s+(?:360|One|Series|Live\s+Arcade)\b)))(?![\p{L}\p{N}])(?!\s*\((?:cancelled|canceled)\))",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant|System.Text.RegularExpressions.RegexOptions.Compiled);
    internal static IEnumerable<string> CatalogSystems(string platforms)
    {
        foreach(string token in System.Text.RegularExpressions.Regex.Split(platforms,@"[,;|\r\n]+"))yield return CatalogSystem(token);
        // Some imported infobox lists have lost separators. Still recognize
        // complete platform names without treating Xbox 360 or Wii U as older consoles.
        foreach(System.Text.RegularExpressions.Match match in FlatPlatforms.Matches(platforms))
            foreach(string name in new[]{"ps2","psp","gamecube","wii","xbox","xbox360"})if(match.Groups[name].Success)yield return name;
    }
    static string CatalogSystem(string token)=>System.Text.RegularExpressions.Regex.Replace(token,@"\s+"," ").Trim().ToLowerInvariant() switch
    {
        "playstation 2" or "sony playstation 2"=>"ps2",
        "playstation" or "sony playstation" or "playstation 1" or "sony playstation 1" or "psx"=>"ps1",
        "sega dreamcast"=>"dreamcast",
        "wii u" or "nintendo wii u"=>"wiiu",
        "playstation portable" or "sony playstation portable"=>"psp",
        "nintendo gamecube"=>"gamecube",
        "nintendo wii"=>"wii",
        "xbox 360" or "microsoft xbox 360"=>"xbox360",
        var name=>name
    };
    internal static bool MatchesCatalogSystems(string platforms, IReadOnlySet<string>? systems) =>
        systems is null || CatalogSystems(platforms).Any(systems.Contains);

    public static bool CatalogIncludesPlatform(string platforms,string platform)=>CatalogSystems(platforms).Any(token=>token==CatalogSystem(platform));
    public static IReadOnlyList<string> SupportedCatalogSystems(string platforms,Architecture architecture)=>CatalogSystems(platforms).Where(s=>For(s,architecture) is not null).Distinct().Order().ToArray();
    // Catalog platform names differ from ROM-folder system IDs. Match complete
    // platform tokens so later consoles cannot inherit an older console's support.
    public static bool SupportsCatalogPlatforms(string platforms, Architecture architecture)
    {
        foreach(string system in CatalogSystems(platforms))
        {
            if(For(system,architecture) is not null) return true;
        }
        return false;
    }
    public static EmulatorEngine? For(string systemName, Architecture architecture)
    {
        switch (Normalize(systemName))
        {
            case "gamecube":
            case "gc":
            case "gcm":
            case "dol":
            case "tgc":
            case "wii":
            case "wbfs":
            case "rvz":
            case "wia":
            case "gcz":
            case "wad":
                return EmulatorEngine.Dolphin;
            case "ps2":
            case "iso":
            case "cso":
            case "chd":
                return architecture is Architecture.X64 or Architecture.X86
                    ? EmulatorEngine.Pcsx2
                    : EmulatorEngine.ArmsX2;
            case "xbox":
            case "xiso":
                return architecture is Architecture.X64 or Architecture.Arm64
                    ? EmulatorEngine.Xbox
                    : null;
            case "xbox360":
            case "xbox 360":
                return Xbox360CoreLinked && ((OperatingSystem.IsAndroidVersionAtLeast(29) && architecture == Architecture.Arm64)
                    || (OperatingSystem.IsWindows() && architecture == Architecture.X64))
                    ? EmulatorEngine.Xbox360 : null;
            case "psp":
            case "pbp":
                return EmulatorEngine.Ppsspp;
            case "ps1":
            case "psx":
                return Available(EmulatorEngine.SwanStation, architecture);
            case "dreamcast":
                return Available(EmulatorEngine.Flycast, architecture);
            case "wiiu":
            case "wii u":
                return Available(EmulatorEngine.Cemu, architecture);
            default:
                return null;
        }
    }

    private static EmulatorEngine? Available(EmulatorEngine engine, Architecture architecture) =>
        architecture == RuntimeInformation.ProcessArchitecture && NativeCoreRuntime.HasLibretro(engine) ? engine : null;

    // The console folder wins. Extension is only for a file that was not found in one.
    public static string SystemForFile(string fileName, string? console = null)
    {
        if (KnownConsole(console) is { } system)
            return system;
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        return extension switch
        {
            "gcm" or "dol" or "tgc" => "gamecube",
            "wbfs" or "rvz" or "wia" or "gcz" or "wad" => "wii",
            "iso" or "cso" or "chd" => "ps2",
            "pbp" => "psp",
            "wua" or "wud" or "wux" or "rpx" => "wiiu",
            "cdi" => "dreamcast",
            "xiso" => "xbox",
            "" => "homebrew",
            _ => extension
        };
    }

    internal static string? KnownConsole(string? console)
    {
        if (string.IsNullOrWhiteSpace(console))
            return null;
        return console.Trim().ToLowerInvariant() switch
        {
            "gamecube" or "gc" => "gamecube",
            "wii" => "wii",
            "ps2" => "ps2",
            "ps1" or "psx" or "playstation" or "playstation 1" => "ps1",
            "dreamcast" or "sega dreamcast" => "dreamcast",
            "wiiu" or "wii u" or "nintendo wii u" => "wiiu",
            "gba" => "gba",
            "xbox" => "xbox",
            "xbox360" or "xbox 360" => "xbox360",
            "psp" => "psp",
            _ => null
        };
    }

    public static string PlayFileName(string title, string systemName)
    {
        var name = string.IsNullOrWhiteSpace(title) ? "game" : title.Trim();
        return name + ExtensionFor(systemName);
    }

    public static string DisplayName(EmulatorEngine engine) => engine switch
    {
        EmulatorEngine.Dolphin => "Dolphin",
        EmulatorEngine.ArmsX2 => "ARMSX2",
        EmulatorEngine.Pcsx2 => "PCSX2",
        EmulatorEngine.Xbox => XboxCore(RuntimeInformation.ProcessArchitecture, OperatingSystem.IsWindows()) ?? "the emulator",
        EmulatorEngine.Ppsspp => "PPSSPP",
        EmulatorEngine.SwanStation => "SwanStation",
        EmulatorEngine.Flycast => "Flycast",
        EmulatorEngine.Cemu => "Cemu",
        EmulatorEngine.Xbox360 => OperatingSystem.IsAndroid() ? "Xendroid+" : "Xenia Canary",
        _ => "the emulator"
    };

    public static string ExtensionFor(string systemName) => Normalize(systemName) switch
    {
        "gamecube" or "gc" or "gcm" => ".gcm",
        "dol" => ".dol",
        "tgc" => ".tgc",
        "wii" or "rvz" => ".rvz",
        "wbfs" => ".wbfs",
        "wia" => ".wia",
        "gcz" => ".gcz",
        "wad" => ".wad",
        "ps2" or "iso" or "xbox" or "psp" or "xbox360" or "xbox 360" => ".iso",
        "cso" => ".cso",
        "chd" => ".chd",
        "ps1" or "psx" => ".chd",
        "dreamcast" => ".chd",
        "cdi" => ".cdi",
        "wiiu" or "wii u" => ".wua",
        "rpx" => ".rpx",
        "pbp" => ".pbp",
        "xiso" => ".xiso",
        _ => ".bin"
    };

    // xemu is the Windows x64 core, the Windows ARM64 core (xemu builds that
    // host), and the macOS arm64 core. hakuX stays the Android arm64 core.
    public static string? XboxCore(Architecture architecture, bool windows) =>
        XboxCore(architecture, windows, OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst());

    public static string? XboxCore(Architecture architecture, bool windows, bool macos)
    {
        if (architecture == Architecture.X64)
            return windows ? "xemu" : null;
        if (architecture != Architecture.Arm64)
            return null;
        if (windows || macos)
            return "xemu";
        return "hakuX";
    }

    private static string Normalize(string systemName) => systemName.Trim().ToLowerInvariant();
}

public sealed partial class Catalog
{
    void RegisterSupportedCatalogPlatforms()
    {
        _db.CreateFunction<string,long>("retrohub_supported_platforms",
            platforms=>EmulatorChoice.SupportsCatalogPlatforms(platforms??"",RuntimeInformation.ProcessArchitecture)?1L:0L,isDeterministic:true);
        _db.CreateFunction<string,string,long>("retrohub_catalog_systems_match", (platforms, systems) =>
            systems is null || EmulatorChoice.CatalogSystems(platforms ?? "").Any(system => systems.Contains("|" + system + "|", StringComparison.Ordinal)) ? 1L : 0L,
            isDeterministic:true);
    }

    static object BindCatalogSystems(IReadOnlySet<string>? systems) => systems is null ? DBNull.Value : "|" + string.Join('|', systems) + "|";
}

public static class EmulatorLaunch
{
    public static string? Reject(EmulatorEngine engine, string? gamePath, IntPtr surface, string? biosDirectory, string? saveDirectory)
    {
        if (string.IsNullOrWhiteSpace(gamePath) || !File.Exists(gamePath))
            return "A game path is required.";
        if (surface == IntPtr.Zero)
            return "A native surface is required.";
        if (string.IsNullOrWhiteSpace(saveDirectory) || !Directory.Exists(saveDirectory))
            return "A save directory is required.";
        if (engine is EmulatorEngine.ArmsX2 or EmulatorEngine.Pcsx2
            && (string.IsNullOrWhiteSpace(biosDirectory) || !Directory.Exists(biosDirectory)))
            return "A PS2 BIOS directory is required.";
        if (engine == EmulatorEngine.Xbox && !OperatingSystem.IsAndroid()
            && (string.IsNullOrWhiteSpace(biosDirectory) || !Directory.Exists(biosDirectory)))
            return "An Xbox BIOS directory is required.";
        return null;
    }
}
