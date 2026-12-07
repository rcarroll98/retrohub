using System.Text.RegularExpressions;

namespace RetroHub.Sync;

public sealed record GameDescription(string GameId, string Text, string SourceTitle, string SourceUrl, DateTimeOffset CheckedAt);

public sealed partial class Catalog
{
    void EnsureDescriptions() => Execute("CREATE TABLE IF NOT EXISTS GameDescriptions (GameId TEXT PRIMARY KEY, Body TEXT NOT NULL, SourceTitle TEXT NOT NULL, SourceUrl TEXT NOT NULL, CheckedAt TEXT NOT NULL)");
    public GameDescription? Description(string id)
    {
        lock (_gate)
        {
            EnsureDescriptions(); using var command = _db.CreateCommand();
            command.CommandText = "SELECT Body,SourceTitle,SourceUrl,CheckedAt FROM GameDescriptions WHERE GameId=$id";
            command.Parameters.AddWithValue("$id", id); using var reader = command.ExecuteReader();
            return reader.Read() ? new(id, reader.GetString(0), reader.GetString(1), reader.GetString(2), DateTimeOffset.Parse(reader.GetString(3))) : null;
        }
    }
    public void SaveDescription(GameDescription description)
    {
        lock (_gate)
        {
            EnsureDescriptions(); Execute("INSERT INTO GameDescriptions (GameId,Body,SourceTitle,SourceUrl,CheckedAt) VALUES ($id,$body,$title,$url,$at) ON CONFLICT(GameId) DO UPDATE SET Body=excluded.Body,SourceTitle=excluded.SourceTitle,SourceUrl=excluded.SourceUrl,CheckedAt=excluded.CheckedAt",
                ("$id", description.GameId), ("$body", description.Text[..Math.Min(4000, description.Text.Length)]), ("$title", description.SourceTitle), ("$url", description.SourceUrl), ("$at", description.CheckedAt.ToString("O")));
        }
    }
}

// Public Wikipedia search + Page Content Service. No login or API key, no ROM
// paths or file contents. Queries are serialized and cached, including misses.
public sealed class WikipediaDescriptions(HttpClient http, IMetadataRequestGate? limiter = null)
{
    static readonly SemaphoreSlim Gate = new(1, 1);
    static DateTimeOffset _nextRequest;
    public static string SearchTitle(string title)
    {
        string clean = Regex.Replace(title, @"\([^)]*\)|\[[^\]]*\]", " ");
        clean = Regex.Replace(clean.Trim(), @"(?:\.(?:nkit|iso|gcm|rvz|chd|cso|wbfs|xiso))+$", "", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"^[A-Z0-9]{2,6}\s+-\s+", "");
        return Regex.Replace(clean, @"\s+", " ").Trim();
    }
    public static string Platform(string system) => system.ToLowerInvariant() switch
    {
        "ps1" or "psx" => "PlayStation",
        "dreamcast" => "Dreamcast",
        "wiiu" or "wii u" => "Wii U",
        "ps2" or "iso" or "chd" => "PlayStation 2", "psp" or "pbp" or "cso" => "PlayStation Portable",
        "gc" or "gamecube" or "gcm" => "GameCube", "wii" => "Wii", "gba" => "Game Boy Advance", "xbox" or "xiso" => "Xbox", _ => system
    };
    static string Fold(string text) => Regex.Replace(Regex.Replace(text.ToLowerInvariant(), @"\([^)]*\)", " "), @"[^\p{L}\p{N}]+", " ").Trim();
    public static double TitleScore(string requested, string candidate)
    {
        var a = Fold(SearchTitle(requested)).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var b = Fold(candidate).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (a.Count == 0 || b.Count == 0) return 0;
        return (double)a.Intersect(b).Count() / Math.Max(a.Count, b.Count);
    }
    public async Task<GameDescription?> GetAsync(Catalog catalog, LibraryEntry game, CancellationToken ct)
    {
        var cached = catalog.OfflineDescriptionFor(game)??catalog.Description(game.Id);
        if (cached is not null && (cached.Text.Length > 0 || DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromDays(7))) return cached;
        await Gate.WaitAsync(ct);
        try
        {
            cached = catalog.Description(game.Id);
            if (cached is not null && (cached.Text.Length > 0 || DateTimeOffset.UtcNow - cached.CheckedAt < TimeSpan.FromDays(7))) return cached;
            string query = SearchTitle(game.Title) + " " + Platform(game.SystemName) + " video game";
            using var search = await ReadJson("https://en.wikipedia.org/w/api.php?action=query&list=search&srnamespace=0&srlimit=5&format=json&formatversion=2&srsearch=" + Uri.EscapeDataString(query), ct);
            if (!search.RootElement.TryGetProperty("query", out var root) || !root.TryGetProperty("search", out var results)) throw new IOException("Wikipedia search is unavailable. Retry later.");
            var candidates = results.EnumerateArray().Select(p => p.GetProperty("title").GetString() ?? "")
                .Select(title => (Title: title, Score: TitleScore(game.Title, title))).Where(p => p.Score >= .7).OrderByDescending(p => p.Score).Take(3);
            GameDescription? best = null; double bestScore = 0;
            foreach (var candidate in candidates)
            {
                using var summary = await ReadJson("https://en.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(candidate.Title.Replace(' ', '_')), ct, allowMissing: true);
                var page = summary.RootElement;
                if (!page.TryGetProperty("extract", out var extract) || page.TryGetProperty("type", out var type) && type.GetString() != "standard") continue;
                string text = extract.GetString() ?? "";
                string detail = page.TryGetProperty("description", out var description) ? description.GetString() ?? "" : "";
                string lower = (detail + " " + text).ToLowerInvariant();
                if (!lower.Contains("game") || detail.Contains("series", StringComparison.OrdinalIgnoreCase) || detail.Contains("franchise", StringComparison.OrdinalIgnoreCase)
                    || detail.Contains("film", StringComparison.OrdinalIgnoreCase) && !detail.Contains("game", StringComparison.OrdinalIgnoreCase)) continue;
                double score = candidate.Score + (lower.Contains(Platform(game.SystemName).ToLowerInvariant()) ? .4 : 0);
                if (score <= bestScore) continue;
                string title = page.TryGetProperty("title", out var name) ? name.GetString() ?? candidate.Title : candidate.Title;
                best = new(game.Id, text[..Math.Min(4000, text.Length)], title, "https://en.wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_')), DateTimeOffset.UtcNow);
                bestScore = score;
            }
            best ??= new(game.Id, "", "", "", DateTimeOffset.UtcNow);
            catalog.SaveDescription(best); return best;
        }
        finally { Gate.Release(); }
    }
    async Task<JsonDocument> ReadJson(string url, CancellationToken ct, bool allowMissing = false)
    {
        if (limiter is not null) await limiter.WaitAsync(ct);
        TimeSpan wait = _nextRequest - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.FromSeconds(5)) throw new IOException("Wikipedia has asked us to pause. Retry the description later.");
        if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        _nextRequest = DateTimeOffset.UtcNow.AddSeconds(1);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "RetroHub/1.0 (personal game-library description lookup; MediaWiki client)");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)response.StatusCode is 429 or 503)
        { var pause = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1); limiter?.BackOff(pause); _nextRequest = DateTimeOffset.UtcNow.Add(pause); throw new IOException("Wikipedia is busy. Description lookup is paused; retry later."); }
        if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) return JsonDocument.Parse("{}");
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream(); byte[] buffer = new byte[8192]; int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        { if (output.Length + count > 512 * 1024) throw new IOException("Description response is too large."); output.Write(buffer, 0, count); }
        return JsonDocument.Parse(output.ToArray());
    }

    public async Task<GameDescription?> GetExactAsync(Catalog catalog, LibraryEntry game, string wikiTitle, CancellationToken ct)
    {
        var cached = catalog.Description(game.Id); if (cached is { Text.Length: > 0 }) return cached;
        using var json = await ReadJson("https://en.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(wikiTitle.Replace(' ', '_')), ct, true);
        var root = json.RootElement;
        if (!root.TryGetProperty("extract", out var body) || root.TryGetProperty("type", out var type) && type.GetString() != "standard") return null;
        string text = body.GetString() ?? ""; if (text.Length == 0) return null;
        string title = root.TryGetProperty("title", out var t) ? t.GetString() ?? wikiTitle : wikiTitle;
        var result = new GameDescription(game.Id, text[..Math.Min(4000, text.Length)], title, "https://en.wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_')), DateTimeOffset.UtcNow);
        catalog.SaveDescription(result); return result;
    }
}
