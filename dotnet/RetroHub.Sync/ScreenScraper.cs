using System.Globalization;
using System.Text.RegularExpressions;

namespace RetroHub.Sync;

public enum ScreenScrapeScope
{
    All = 0,
    System = 1,
    Title = 2
}

public enum ScreenScraperHalt
{
    None = 0,
    RateLimit,
    Quota,
    Credentials,
    Closed,
    Transport
}

public sealed record ScreenScraperCredentials(string UserName, string Password, string DeveloperId, string DeveloperPassword);

public readonly record struct ScreenScraperMatch(bool Found, string? BoxUrl)
{
    public string Miss => Found ? "no box art" : "no matching title";
}

// ScreenScraper name search. jeuInfos.php requires a file hash, so a library
// title is looked up with jeuRecherche.php. Both calls need devid, devpassword,
// and softname. System ids are the public screenscraper.fr system list
// (systemeinfos.php, checked November 2026): GameCube 13, Wii 16,
// PlayStation 2 58, Game Boy Advance 12, Xbox 32, PSP 61.
public static class ScreenScraper
{
    public const string SoftName = "RetroHub";
    public const string SearchEndpoint = "https://api.screenscraper.fr/api2/jeuRecherche.php";

    static readonly Regex Tags = new(@"\s*[\[(][^\[\]()]*[\])]", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool TrySystemId(string? systemName, out int id)
    {
        id = 0;
        switch ((systemName ?? "").Trim().ToLowerInvariant())
        {
            case "gamecube":
            case "gc":
            case "gcm":
            case "dol":
            case "tgc":
                id = 13;
                return true;
            case "wii":
            case "wbfs":
            case "rvz":
            case "wia":
            case "gcz":
            case "wad":
                id = 16;
                return true;
            case "ps2":
            case "iso":
            case "cso":
            case "chd":
                id = 58;
                return true;
            case "gba":
                id = 12;
                return true;
            case "psp":
            case "pbp":
                id = 61;
                return true;
            case "xbox":
            case "xiso":
                id = 32;
                return true;
            default:
                return false;
        }
    }

    // jeuRecherche.php requires devid and devpassword. ssid and sspassword are optional.
    public static string? RequiredCredentials(ScreenScraperCredentials credentials)
    {
        if (string.IsNullOrWhiteSpace(credentials.DeveloperId) || string.IsNullOrWhiteSpace(credentials.DeveloperPassword))
            return "Enter a ScreenScraper developer id and developer password. The API is not called until those are filled in.";
        return null;
    }

    // Null when the API's developer fields are missing, the system has no id, or the title is blank.
    public static string? SearchUrl(ScreenScraperCredentials credentials, string systemName, string title)
    {
        if (string.IsNullOrWhiteSpace(credentials.DeveloperId) || string.IsNullOrWhiteSpace(credentials.DeveloperPassword))
            return null;
        if (!TrySystemId(systemName, out var id))
            return null;
        var recherche = CleanTitle(title);
        if (recherche.Length == 0)
            return null;
        var pairs = new List<KeyValuePair<string, string>>
        {
            new("devid", credentials.DeveloperId.Trim()),
            new("devpassword", credentials.DeveloperPassword),
            new("softname", SoftName),
            new("output", "json"),
            new("systemeid", id.ToString(CultureInfo.InvariantCulture)),
            new("recherche", recherche)
        };
        if (!string.IsNullOrWhiteSpace(credentials.UserName))
            pairs.Add(new("ssid", credentials.UserName.Trim()));
        if (!string.IsNullOrWhiteSpace(credentials.Password))
            pairs.Add(new("sspassword", credentials.Password));
        return SearchEndpoint + "?" + Encode(pairs);
    }

    public static IReadOnlyList<LibraryEntry> Choose(
        IReadOnlyList<LibraryEntry> library,
        ScreenScrapeScope scope,
        string? systemHeading,
        string? gameId)
    {
        switch (scope)
        {
            case ScreenScrapeScope.System:
                if (string.IsNullOrWhiteSpace(systemHeading))
                    return [];
                return library
                    .Where(game => string.Equals(LibraryShelves.Heading(game.SystemName), systemHeading, StringComparison.Ordinal))
                    .ToArray();
            case ScreenScrapeScope.Title:
                if (string.IsNullOrWhiteSpace(gameId))
                    return [];
                foreach (var game in library)
                {
                    if (string.Equals(game.Id, gameId, StringComparison.Ordinal))
                        return [game];
                }
                return [];
            default:
                return library.ToArray();
        }
    }

    public static ScreenScraperMatch Match(string? json, string title)
    {
        if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(title))
            return new ScreenScraperMatch(false, null);
        try
        {
            using var document = JsonDocument.Parse(json);
            return Match(document.RootElement, FoldTitle(title));
        }
        catch (JsonException)
        {
            return new ScreenScraperMatch(false, null);
        }
    }

    public static Uri? AuthorizedMedia(string? raw, ScreenScraperCredentials credentials)
    {
        if (!TryScreenScraper(raw, out var uri))
            return null;
        var query = ParseQuery(uri.Query);
        var added = false;
        if (!string.IsNullOrWhiteSpace(credentials.DeveloperId))
            added |= Put(query, "devid", credentials.DeveloperId.Trim());
        if (!string.IsNullOrWhiteSpace(credentials.DeveloperPassword))
            added |= Put(query, "devpassword", credentials.DeveloperPassword);
        added |= Put(query, "softname", SoftName);
        if (!string.IsNullOrWhiteSpace(credentials.UserName))
            added |= Put(query, "ssid", credentials.UserName.Trim());
        if (!string.IsNullOrWhiteSpace(credentials.Password))
            added |= Put(query, "sspassword", credentials.Password);
        if (!added)
            return uri;
        var pairs = new List<KeyValuePair<string, string>>(query.Count);
        foreach (var pair in query)
            pairs.Add(pair);
        return new Uri(uri.GetLeftPart(UriPartial.Path) + "?" + Encode(pairs));
    }

    public static bool IsScreenScraperHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;
        var value = host.Trim().TrimEnd('.');
        return value.Equals("screenscraper.fr", StringComparison.OrdinalIgnoreCase)
            || value.EndsWith(".screenscraper.fr", StringComparison.OrdinalIgnoreCase);
    }

    public static ScreenScraperHalt HaltFor(int status, string? body)
    {
        if (status == 429)
            return ScreenScraperHalt.RateLimit;
        if (status is 430 or 431)
            return ScreenScraperHalt.Quota;
        if (status == 403)
            return ScreenScraperHalt.Credentials;
        if (status is 401 or 423 or 426)
            return ScreenScraperHalt.Closed;
        if (status is >= 200 and < 300)
            return ScreenScraperHalt.None;
        var text = body ?? "";
        if (text.Contains("quota", StringComparison.OrdinalIgnoreCase))
            return ScreenScraperHalt.Quota;
        if (text.Contains("identifiants développeur", StringComparison.OrdinalIgnoreCase)
            || text.Contains("identifiants developpeur", StringComparison.OrdinalIgnoreCase))
            return ScreenScraperHalt.Credentials;
        return ScreenScraperHalt.None;
    }

    public static string? StopSentence(ScreenScraperHalt halt) => halt switch
    {
        ScreenScraperHalt.RateLimit => "stopped because ScreenScraper returned HTTP 429",
        ScreenScraperHalt.Quota => "stopped because the ScreenScraper quota is used up",
        ScreenScraperHalt.Credentials => "stopped because ScreenScraper rejected the developer id or developer password",
        ScreenScraperHalt.Closed => "stopped because ScreenScraper is closed right now",
        ScreenScraperHalt.Transport => "stopped because ScreenScraper could not be reached",
        _ => null
    };

    public static string Summary(int updated, IReadOnlyList<string>? missed, string? stopped)
    {
        var count = updated == 1 ? "1 game" : updated + " games";
        var sentence = "Updated " + count;
        if (missed is { Count: > 0 })
            sentence += ", missed " + string.Join("; ", missed);
        if (!string.IsNullOrWhiteSpace(stopped))
            sentence += ", " + stopped.Trim().TrimEnd('.');
        return sentence + ".";
    }

    public static string? ImageExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 32
            && bytes[0] == 0x89
            && bytes[1] == 0x50
            && bytes[2] == 0x4E
            && bytes[3] == 0x47)
            return ".png";
        if (bytes.Length >= 32 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        return null;
    }

    static ScreenScraperMatch Match(JsonElement root, string foldedTitle)
    {
        var matched = new List<JsonElement>();
        foreach (var game in Games(root))
        {
            if (TitleEquals(game, foldedTitle))
                matched.Add(game);
        }
        if (matched.Count == 0)
            return new ScreenScraperMatch(false, null);
        var pool = new List<JsonElement>();
        foreach (var game in matched)
        {
            if (!IsNotGame(game))
                pool.Add(game);
        }
        if (pool.Count == 0)
            pool = matched;
        Candidate? best = null;
        foreach (var game in pool)
        {
            var art = BestBox(game);
            if (art is null)
                continue;
            if (best is null || art.Value.Rank < best.Value.Rank)
                best = art;
        }
        return new ScreenScraperMatch(true, best?.Url);
    }

    static bool TitleEquals(JsonElement game, string foldedTitle)
    {
        if (foldedTitle.Length == 0)
            return false;
        if (game.TryGetProperty("nom", out var nom) && nom.ValueKind == JsonValueKind.String)
        {
            if (FoldTitle(nom.GetString() ?? "") == foldedTitle)
                return true;
        }
        if (!game.TryGetProperty("noms", out var noms))
            return false;
        foreach (var item in Items(noms))
        {
            var text = StringProp(item, "text");
            if (text is not null && FoldTitle(text) == foldedTitle)
                return true;
        }
        return false;
    }

    static Candidate? BestBox(JsonElement game)
    {
        if (!game.TryGetProperty("medias", out var medias))
            return null;
        Candidate? best = null;
        foreach (var media in Items(medias))
        {
            var url = StringProp(media, "url");
            if (string.IsNullOrWhiteSpace(url))
                continue;
            var typeRank = TypeRank(StringProp(media, "type"));
            if (typeRank < 0)
                continue;
            var rank = typeRank * 10 + RegionRank(StringProp(media, "region"));
            if (best is null || rank < best.Value.Rank)
                best = new Candidate(url.Trim(), rank);
        }
        return best;
    }

    static int TypeRank(string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
            return -1;
        if (type.Trim().Equals("box-2D", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (type.Trim().Equals("box-2D-side", StringComparison.OrdinalIgnoreCase))
            return 1;
        if (type.Trim().Equals("box-2D-back", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (type.Trim().Equals("box-texture", StringComparison.OrdinalIgnoreCase)
            || type.Trim().Equals("box-texture-2D", StringComparison.OrdinalIgnoreCase))
            return 3;
        return -1;
    }

    static int RegionRank(string? region)
    {
        var value = (region ?? "").Trim();
        if (value.Equals("wor", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (value.Equals("us", StringComparison.OrdinalIgnoreCase))
            return 1;
        if (value.Equals("eu", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (value.Equals("jp", StringComparison.OrdinalIgnoreCase))
            return 3;
        if (value.Equals("ss", StringComparison.OrdinalIgnoreCase))
            return 4;
        if (value.Equals("fr", StringComparison.OrdinalIgnoreCase))
            return 5;
        return value.Length == 0 ? 8 : 7;
    }

    static bool IsNotGame(JsonElement game)
    {
        if (!game.TryGetProperty("notgame", out var value))
            return false;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        return text is "1" or "true" or "True";
    }

    static IEnumerable<JsonElement> Games(JsonElement root)
    {
        if (!root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object)
            yield break;
        if (response.TryGetProperty("jeux", out var jeux))
        {
            foreach (var game in Items(jeux))
                yield return game;
            yield break;
        }
        if (response.TryGetProperty("jeu", out var jeu))
        {
            foreach (var game in Items(jeu))
                yield return game;
        }
    }

    static IEnumerable<JsonElement> Items(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                yield return item;
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
        }
    }

    static string? StringProp(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    static string FoldTitle(string value)
    {
        var current = value.Trim();
        while (true)
        {
            var next = Tags.Replace(current, " ");
            if (next == current)
                break;
            current = next;
        }
        current = current.ToLowerInvariant().Replace("&", " and ", StringComparison.Ordinal);
        var builder = new StringBuilder(current.Length);
        var space = false;
        foreach (var character in current)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(character);
                space = false;
            }
            else if (!space && builder.Length > 0)
            {
                builder.Append(' ');
                space = true;
            }
        }
        var folded = builder.ToString().Trim();
        if (folded.StartsWith("the ", StringComparison.Ordinal))
            folded = folded[4..];
        return folded.Replace(" the ", " ", StringComparison.Ordinal).Trim();
    }

    static string CleanTitle(string title)
    {
        var trimmed = title.Trim();
        if (trimmed.IndexOfAny(['\r', '\n', '\t']) < 0)
            return trimmed;
        var builder = new StringBuilder(trimmed.Length);
        var space = false;
        foreach (var character in trimmed)
        {
            if (character is '\r' or '\n' or '\t')
            {
                if (!space && builder.Length > 0)
                {
                    builder.Append(' ');
                    space = true;
                }
                continue;
            }
            builder.Append(character);
            space = character == ' ';
        }
        return builder.ToString().Trim();
    }

    static bool TryScreenScraper(string? raw, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        var text = raw.Trim();
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text["http://".Length..];
        else if (text.StartsWith("//", StringComparison.Ordinal))
            text = "https:" + text;
        else if (text.StartsWith("/", StringComparison.Ordinal))
            text = "https://api.screenscraper.fr" + text;
        else if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://api.screenscraper.fr/" + text.TrimStart('/');
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed))
            return false;
        if (!string.Equals(parsed.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!IsScreenScraperHost(parsed.IdnHost))
            return false;
        uri = parsed;
        return true;
    }

    static Dictionary<string, string> ParseQuery(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var text = query.StartsWith('?') ? query[1..] : query;
        if (text.Length == 0)
            return map;
        foreach (var part in text.Split('&'))
        {
            if (part.Length == 0)
                continue;
            var cut = part.IndexOf('=');
            if (cut < 0)
            {
                map[Uri.UnescapeDataString(part)] = "";
                continue;
            }
            map[Uri.UnescapeDataString(part[..cut])] = Uri.UnescapeDataString(part[(cut + 1)..]);
        }
        return map;
    }

    static bool Put(Dictionary<string, string> query, string key, string value)
    {
        if (query.ContainsKey(key))
            return false;
        query[key] = value;
        return true;
    }

    static string Encode(IReadOnlyList<KeyValuePair<string, string>> pairs)
    {
        var builder = new StringBuilder();
        foreach (var pair in pairs)
        {
            if (builder.Length > 0)
                builder.Append('&');
            builder.Append(Uri.EscapeDataString(pair.Key));
            builder.Append('=');
            builder.Append(Uri.EscapeDataString(pair.Value));
        }
        return builder.ToString();
    }

    readonly record struct Candidate(string Url, int Rank);
}
