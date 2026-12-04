namespace RetroHub.Sync;

// Home shelves. Last played is ordered by the device's play history.
// Console shelves exist only for systems that currently have games.
public static class LibraryShelves
{
    public readonly record struct Shelf(string Heading, IReadOnlyList<LibraryEntry> Games);

    // The order under Last played. Systems the catalog does not contain are omitted.
    static readonly string[] ConsoleOrder =
    [
        "GameCube",
        "PlayStation 2",
        "PlayStation Portable",
        "Wii",
        "Game Boy Advance",
        "Xbox"
    ];

    public static string Heading(string? systemName)
    {
        switch ((systemName ?? "").Trim().ToLowerInvariant())
        {
            case "gamecube":
            case "gc":
            case "gcm":
            case "dol":
            case "tgc":
                return "GameCube";
            case "wii":
            case "wbfs":
            case "rvz":
            case "wia":
            case "gcz":
            case "wad":
                return "Wii";
            case "ps2":
            case "iso":
            case "cso":
            case "chd":
                return "PlayStation 2";
            case "gba":
                return "Game Boy Advance";
            case "psp":
            case "pbp":
                return "PlayStation Portable";
            case "xbox":
            case "xiso":
                return "Xbox";
            case "homebrew":
                return "Homebrew";
            default:
                var trimmed = (systemName ?? "").Trim();
                return trimmed.Length == 0 ? "System" : trimmed;
        }
    }

    // Continue Playing's game is first when it is still in the library.
    // The rest follow the play history, newest first. Games never opened are left out.
    public static IReadOnlyList<LibraryEntry> LastPlayed(
        IReadOnlyList<LibraryEntry> games,
        IReadOnlyList<string> playedNewestFirst,
        string? continueId)
    {
        var remaining = new Dictionary<string, LibraryEntry>(games.Count, StringComparer.Ordinal);
        foreach (var game in games)
            remaining[game.Id] = game;

        var played = new List<LibraryEntry>();
        Take(continueId);
        foreach (var id in playedNewestFirst)
            Take(id);
        return played;

        void Take(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return;
            if (!remaining.Remove(id, out var game))
                return;
            played.Add(game);
        }
    }

    public static IReadOnlyList<Shelf> Consoles(IReadOnlyList<LibraryEntry> games)
    {
        var groups = new Dictionary<string, List<LibraryEntry>>(StringComparer.Ordinal);
        var seen = new List<string>();
        foreach (var game in games)
        {
            var heading = Heading(game.SystemName);
            if (!groups.TryGetValue(heading, out var list))
            {
                list = new List<LibraryEntry>();
                groups.Add(heading, list);
                seen.Add(heading);
            }
            list.Add(game);
        }

        var shelves = new List<Shelf>();
        foreach (var name in ConsoleOrder)
        {
            if (groups.TryGetValue(name, out var list))
                shelves.Add(new Shelf(name, list));
        }

        var rest = new List<string>();
        foreach (var name in seen)
        {
            if (Array.IndexOf(ConsoleOrder, name) < 0)
                rest.Add(name);
        }
        rest.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var name in rest)
            shelves.Add(new Shelf(name, groups[name]));
        return shelves;
    }
}
