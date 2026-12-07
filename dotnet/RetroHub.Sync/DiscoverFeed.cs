namespace RetroHub.Sync;

public sealed record DiscoverFeedCard(CuratedGame Game, string? Series = null);
public sealed record DiscoverFeedRow(string Title, IReadOnlyList<DiscoverFeedCard> Cards, string? Tag = null);

public sealed partial class Catalog
{
    private sealed record FeedEntry(CuratedGame Game, string Series, string NameKey, string SeriesKey, string[] Tags, HashSet<string> NameWords,
        HashSet<string> TagWords, HashSet<string> DescriptionWords, long Views);

    private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "for", "from", "game", "games", "has", "have",
        "in", "into", "is", "it", "its", "me", "of", "on", "or", "player", "players", "show", "that", "the",
        "this", "to", "video", "was", "were", "which", "with", "you", "find", "want", "suggest", "developed",
        "published", "released", "version", "playstation", "nintendo", "xbox", "windows"
    };

    private FeedEntry[] _discoverFeedEntries = [];
    private string? _discoverFeedRevision;

    public IReadOnlyList<DiscoverFeedRow> DiscoverFeed(IReadOnlyList<LibraryEntry> recent, string query, IReadOnlySet<string>? systems = null)
    {
        var entries = FeedEntries();
        var phrase = OfflineWikipediaTitles.TextKey(query);
        var search = Words(phrase);
        if (query.Length > 0 && search.Count == 0) return [];

        var seeds = recent.Take(6).Select(game =>
        {
            string name = OfflineWikipediaTitles.TextKey(game.Title);
            var key = ConsoleKey(game.SystemName);
            return entries.FirstOrDefault(entry => entry.NameKey == name &&
                EmulatorChoice.CatalogIncludesPlatform(entry.Game.Platforms, key));
        }).OfType<FeedEntry>().DistinctBy(entry => entry.Game.Id).ToArray();
        var played = seeds.Select(entry => entry.Game.Id).ToHashSet(StringComparer.Ordinal);

        var scored = entries.Where(entry => EmulatorChoice.MatchesCatalogSystems(entry.Game.Platforms, systems)).Select(entry => (Entry: entry, Score: search.Count > 0
                ? MatchQuery(entry, search, phrase)
                : seeds.Select((seed, index) => MatchGame(entry, seed) / (1 + index * .22)).DefaultIfEmpty(0).Max()))
            .Where(candidate => search.Count > 0 || !played.Contains(candidate.Entry.Game.Id)).ToArray();
        bool personalized = search.Count == 0 && scored.Any(candidate => candidate.Score > 0);
        var ranked = scored.Where(candidate => !(search.Count > 0 || personalized) || candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score).ThenByDescending(candidate => candidate.Entry.Views)
            .ThenBy(candidate => candidate.Entry.Game.Title, StringComparer.OrdinalIgnoreCase).ThenBy(candidate => candidate.Entry.Game.Id)
            .Select(candidate => candidate.Entry).ToArray();
        if (ranked.Length == 0) return [];

        var rows = new List<DiscoverFeedRow>();
        var shown = new HashSet<string>(StringComparer.Ordinal);
        var suggestions = ranked.Where(entry => shown.Add(entry.Game.Id)).Take(8).Select(entry => new DiscoverFeedCard(entry.Game)).ToArray();
        rows.Add(new(search.Count > 0 ? "Suggested matches" : personalized ? "For you" : "Explore games", suggestions));

        var series = ranked.Where(entry => entry.Series.Length > 0)
            .GroupBy(entry => entry.Series, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.FirstOrDefault(entry => !shown.Contains(entry.Game.Id)) ?? group.First())
            .Take(6).Select(entry =>
            {
                shown.Add(entry.Game.Id);
                return new DiscoverFeedCard(entry.Game, entry.Series);
            }).ToArray();
        if (series.Length > 0) rows.Add(new("Series to explore", series));

        var genres = ranked.Take(96).SelectMany(entry => entry.Tags.Where(IsGenre).Select(tag => (Tag: tag, Entry: entry)))
            .GroupBy(item => item.Tag, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => Words(group.Key).Overlaps(search)).ThenByDescending(group => group.Count());
        foreach (var genre in genres)
        {
            var games = genre.Select(item => item.Entry.Game).Where(game => !shown.Contains(game.Id)).Take(7).ToArray();
            if (games.Length < 2 && genre.Count() < 2) continue;
            foreach (var game in games) shown.Add(game.Id);
            rows.Add(new(genre.Key, games.Select(game => new DiscoverFeedCard(game)).ToArray(), genre.Key));
            if (rows.Count(row => row.Tag is not null) == 2) break;
        }
        return rows;
    }

    private static HashSet<string> Words(string text) => OfflineWikipediaTitles.TextKey(text)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => !CommonWords.Contains(word)).ToHashSet(StringComparer.Ordinal);

    private static bool IsGenre(string tag) => tag is not ("Single-player" or "Multiplayer");

    private static int MatchQuery(FeedEntry entry, HashSet<string> terms, string phrase)
    {
        int score = 10 * terms.Count(entry.NameWords.Contains) + 7 * terms.Count(entry.TagWords.Contains)
            + 2 * terms.Count(entry.DescriptionWords.Contains);
        if (phrase.Length > 2 && (entry.NameKey.Contains(phrase, StringComparison.Ordinal) ||
            entry.SeriesKey.Contains(phrase, StringComparison.Ordinal))) score += 24;
        return score;
    }

    private static int MatchGame(FeedEntry entry, FeedEntry seed)
    {
        int series = seed.Series.Length > 0 && seed.Series.Equals(entry.Series, StringComparison.OrdinalIgnoreCase) ? 32 : 0;
        int tags = seed.Tags.Count(tag => IsGenre(tag) && entry.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
        int text = seed.DescriptionWords.Count(entry.DescriptionWords.Contains);
        return series + tags * 7 + Math.Min(5, Math.Max(0, text - 2));
    }

    private FeedEntry[] FeedEntries()
    {
        lock (_gate)
        {
            var month = MetadataPopularity.Month(DateTimeOffset.UtcNow);
            var revision = $"{MetadataValue("revision")}/{month}/{EmulatorChoice.Xbox360CoreLinked}";
            if (_discoverFeedRevision == revision) return _discoverFeedEntries;
            EnsureMetadata(); EnsureDescriptions(); RegisterSupportedCatalogPlatforms();
            using var sql = _db.CreateCommand();
            sql.CommandText = """
                SELECT d.Id,d.Title,d.Platforms,d.Series,COALESCE(i.Tags,'[]'),
                  COALESCE((SELECT group_concat(w.Tag,'|') FROM WikipediaTags w WHERE w.GameId=d.Id),''),
                  COALESCE(substr(g.Body,1,420),''),CASE WHEN i.ViewsMonth=$month THEN COALESCE(i.Views,-1) ELSE -1 END
                FROM DiscoveryGames d LEFT JOIN GameInsights i ON i.GameId=d.Id
                  LEFT JOIN GameDescriptions g ON g.GameId=d.Id
                WHERE retrohub_supported_platforms(d.Platforms)=1
                """;
            sql.Parameters.AddWithValue("$month", month);
            using var reader = sql.ExecuteReader();
            var result = new List<FeedEntry>();
            while (reader.Read())
            {
                var game = new CuratedGame(reader.GetString(0), reader.GetString(1), reader.GetString(2));
                string series = reader.GetString(3).Trim();
                var tags = reader.GetString(5).Split('|', StringSplitOptions.RemoveEmptyEntries)
                    .Concat((JsonSerializer.Deserialize(reader.GetString(4), RetroJsonContext.Default.ListTagEvidence) ?? [])
                        .Select(tag => tag.Tag)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                result.Add(new(game, series, OfflineWikipediaTitles.TextKey(game.Title), OfflineWikipediaTitles.TextKey(series),
                    tags, Words(game.Title + " " + series), Words(string.Join(' ', tags)),
                    Words(reader.GetString(6)), reader.GetInt64(7)));
            }
            _discoverFeedRevision = revision;
            return _discoverFeedEntries = result.ToArray();
        }
    }
}
