namespace RetroHub.Sync;

public sealed record DiscoveryGame(string Id, string Title, string Platforms, string WikiTitle, string Series, string SourceUrl);
public sealed record TagEvidence(string Tag, string Evidence);
public sealed record GameInsight(string GameId, List<TagEvidence> Tags, string Series, string SeriesSource, string Model,
    string DescriptionHash, long? Views, string ViewsMonth, DateTimeOffset UpdatedAt);
public sealed record MetadataJob(string GameId, bool Discovery, string Status, DateTimeOffset RetryAt);
public sealed record MetadataCard(string Id, string Title, string System, bool Discovery, bool Local, GameInsight? Insight);

public sealed partial class Catalog
{
    void EnsureMetadata() => Execute("""
        CREATE TABLE IF NOT EXISTS DiscoveryGames (Id TEXT PRIMARY KEY, Title TEXT NOT NULL, Platforms TEXT NOT NULL, WikiTitle TEXT NOT NULL, Series TEXT NOT NULL, SourceUrl TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS GameInsights (GameId TEXT PRIMARY KEY, Tags TEXT NOT NULL, Series TEXT NOT NULL, SeriesSource TEXT NOT NULL, Model TEXT NOT NULL, DescriptionHash TEXT NOT NULL, Views INTEGER NULL, ViewsMonth TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS MetadataJobs (GameId TEXT PRIMARY KEY, Discovery INTEGER NOT NULL, Status TEXT NOT NULL, RetryAt TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS MetadataState (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS WikipediaTags (GameId TEXT NOT NULL, Tag TEXT NOT NULL, Evidence TEXT NOT NULL, PRIMARY KEY(GameId,Tag));
        CREATE INDEX IF NOT EXISTS WikipediaTagFilter ON WikipediaTags(Tag,GameId);
        CREATE INDEX IF NOT EXISTS MetadataJobsReady ON MetadataJobs (Status,RetryAt,Discovery);
        CREATE INDEX IF NOT EXISTS DiscoveryTitles ON DiscoveryGames (Title);
        CREATE INDEX IF NOT EXISTS DiscoveryWikiTitles ON DiscoveryGames (WikiTitle);
        """);
    public string MetadataValue(string key, string fallback = "")
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand(); c.CommandText = "SELECT Value FROM MetadataState WHERE Key=$key";
            c.Parameters.AddWithValue("$key", key); return c.ExecuteScalar() as string ?? fallback;
        }
    }
    public void SetMetadataValue(string key, string value)
    {
        lock (_gate) { EnsureMetadata(); Execute("INSERT INTO MetadataState (Key,Value) VALUES ($key,$value) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value", ("$key", key), ("$value", value)); }
    }
    public TimeSpan ClaimMetadataRequest(DateTimeOffset now, TimeSpan interval)
    {
        lock (_gate)
        {
            EnsureMetadata(); using var transaction=_db.BeginTransaction();
            TimeSpan wait=TimeSpan.Zero;
            if (DateTimeOffset.TryParse(MetadataValue("nextRequest"), out var next) && next > now) wait=next-now;
            else SetMetadataValue("nextRequest", now.Add(interval).ToString("O"));
            transaction.Commit(); return wait;
        }
    }
    public void DelayMetadataUntil(DateTimeOffset next)
    {
        lock (_gate)
        {
            if (DateTimeOffset.TryParse(MetadataValue("nextRequest"), out var old) && old > next) next = old;
            SetMetadataValue("nextRequest", next.ToString("O"));
        }
    }
    void BumpMetadata() => SetMetadataValue("revision", (long.TryParse(MetadataValue("revision"), out long n) ? n + 1 : 1).ToString());
    public void ImportDiscovery(IEnumerable<DiscoveryGame> entries, string nextCursor)
    {
        lock (_gate)
        {
            EnsureMetadata(); EnsureDescriptions();
            foreach (var game in entries)
            {
                if (!Identifiers.IsId(game.Id) || !game.Id.StartsWith("wd_Q", StringComparison.Ordinal) || game.Title.Length is 0 or > 300) continue;
                Execute("INSERT INTO DiscoveryGames (Id,Title,Platforms,WikiTitle,Series,SourceUrl) VALUES ($id,$title,$platforms,$wiki,$series,$url) ON CONFLICT(Id) DO UPDATE SET Title=excluded.Title,Platforms=excluded.Platforms,WikiTitle=excluded.WikiTitle,Series=excluded.Series,SourceUrl=excluded.SourceUrl",
                    ("$id", game.Id), ("$title", game.Title), ("$platforms", game.Platforms), ("$wiki", game.WikiTitle), ("$series", game.Series), ("$url", game.SourceUrl));
                EnqueueMetadata(game.Id, true);
                if (game.Series.Length > 0)
                    Execute("UPDATE GameInsights SET Series=$series,SeriesSource='Wikidata' WHERE GameId IN (SELECT GameId FROM GameDescriptions WHERE SourceTitle=$wiki)", ("$series", game.Series), ("$wiki", game.WikiTitle));
            }
            SetMetadataValue("discoveryCursor", nextCursor); BumpMetadata();
        }
    }
    public IReadOnlyList<DiscoveryGame> DiscoveryGames()
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand(); c.CommandText = "SELECT Id,Title,Platforms,WikiTitle,Series,SourceUrl FROM DiscoveryGames ORDER BY Title";
            using var r = c.ExecuteReader(); var result = new List<DiscoveryGame>();
            while (r.Read()) result.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5))); return result;
        }
    }
    public void EnqueueMetadata(string gameId, bool discovery)
    {
        lock (_gate) { EnsureMetadata(); Execute("INSERT OR IGNORE INTO MetadataJobs (GameId,Discovery,Status,RetryAt) VALUES ($id,$discovery,'pending','')", ("$id", gameId), ("$discovery", discovery ? 1 : 0)); }
    }
    public void EnqueueLibraryMetadata()
    {
        lock (_gate) { EnsureMetadata(); Execute("INSERT OR IGNORE INTO MetadataJobs (GameId,Discovery,Status,RetryAt) SELECT Id,0,'pending','' FROM Games"); }
    }
    public void SetMetadataJob(string id, string status, DateTimeOffset retry)
    {
        lock (_gate) { EnsureMetadata(); Execute("UPDATE MetadataJobs SET Status=$status,RetryAt=$retry WHERE GameId=$id", ("$id", id), ("$status", status), ("$retry", retry.ToUniversalTime().ToString("O"))); }
    }
    public MetadataJob? NextMetadataJob(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand();
            c.CommandText = "SELECT GameId,Discovery,Status,RetryAt FROM MetadataJobs WHERE Status<>'done' AND RetryAt <= $now ORDER BY Discovery,RetryAt,GameId LIMIT 1";
            c.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O")); using var r = c.ExecuteReader();
            return r.Read() ? new(r.GetString(0), r.GetInt64(1) != 0, r.GetString(2), DateTimeOffset.TryParse(r.GetString(3), out var at) ? at : DateTimeOffset.MinValue) : null;
        }
    }
    public string MetadataCounts()
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand();
            c.CommandText = "SELECT (SELECT COUNT(*) FROM DiscoveryGames),(SELECT COUNT(*) FROM MetadataJobs WHERE Status='done'),(SELECT COUNT(*) FROM MetadataJobs WHERE Status<>'done')";
            using var r = c.ExecuteReader(); r.Read(); return $"{r.GetInt64(0)} discovery games · {r.GetInt64(1)} processed · {r.GetInt64(2)} pending";
        }
    }
    public DiscoveryGame? Discovery(string id)
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand(); c.CommandText = "SELECT Id,Title,Platforms,WikiTitle,Series,SourceUrl FROM DiscoveryGames WHERE Id=$id"; c.Parameters.AddWithValue("$id", id);
            using var r = c.ExecuteReader(); return r.Read() ? new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)) : null;
        }
    }
    public DiscoveryGame? DiscoveryForWikiTitle(string title)
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand(); c.CommandText = "SELECT Id FROM DiscoveryGames WHERE WikiTitle=$title LIMIT 1"; c.Parameters.AddWithValue("$title", title);
            return c.ExecuteScalar() is string id ? Discovery(id) : null;
        }
    }
    public GameInsight? Insight(string id)
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand(); c.CommandText = "SELECT Tags,Series,SeriesSource,Model,DescriptionHash,Views,ViewsMonth,UpdatedAt FROM GameInsights WHERE GameId=$id"; c.Parameters.AddWithValue("$id", id);
            using var r = c.ExecuteReader(); return r.Read() ? new(id, JsonSerializer.Deserialize(r.GetString(0), RetroJsonContext.Default.ListTagEvidence) ?? [], r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetInt64(5), r.GetString(6), DateTimeOffset.Parse(r.GetString(7))) : null;
        }
    }
    public (IReadOnlyList<MetadataCard> Games, long Total) BrowseMetadataPage(string scope, string tag, string search, bool popular, int page, int size = 24, bool supportedOnly = false,
        IReadOnlyDictionary<string, string>? libraryAliases = null, IReadOnlySet<string>? systems = null)
    {
        size = Math.Clamp(size, 1, 48); page = Math.Max(0, page);
        lock (_gate)
        {
            EnsureMetadata(); EnsureDescriptions(); EnsureDisplayNames();
            RegisterSupportedCatalogPlatforms();
            string aliases = scope == "discovery" ? "{}" :
                JsonSerializer.Serialize(libraryAliases ?? BrowseLibrary([]).Aliases, RetroJsonContext.Default.LibraryAliasMap);
            string source = """
                WITH aliases AS (SELECT key AS Id, value AS CardId FROM json_each($aliases) WHERE key IS NOT NULL),
                cards AS (
                  SELECT p.Id, COALESCE(n.DisplayTitle,p.Title) AS Title, p.SystemName AS System, p.Local,
                    0 AS Discovery, '' AS KnownSeries, '' AS KnownSeriesSource, g.Id AS MetadataId, g.Title AS OriginalTitle
                  FROM Games g LEFT JOIN aliases a ON a.Id=g.Id
                  JOIN Games p ON p.Id=COALESCE(a.CardId,g.Id)
                  LEFT JOIN GameDisplayNames n ON n.GameId=p.Id AND n.OriginalTitle=p.Title
                  WHERE $scope<>'discovery' AND ($scope<>'local' OR g.Local=1)
                  UNION ALL
                  SELECT d.Id,d.Title,d.Platforms,0,1,d.Series,CASE WHEN d.SourceUrl LIKE 'https://en.wikipedia.org/%' THEN 'Wikipedia infobox' ELSE 'Wikidata' END,d.Id,d.Title FROM DiscoveryGames d
                  WHERE $scope IN ('all','discovery') AND ($scope='discovery' OR NOT EXISTS
                    (SELECT 1 FROM Games g LEFT JOIN GameDescriptions gd ON gd.GameId=g.Id
                     LEFT JOIN GameDisplayNames n ON n.GameId=g.Id AND n.OriginalTitle=g.Title
                     WHERE lower(g.Title)=lower(d.Title) OR lower(n.DisplayTitle)=lower(d.Title)
                       OR gd.SourceTitle=d.WikiTitle OR n.SourceId=d.Id))
                ), matches AS (
                  SELECT c.Id,c.Title,c.System,c.Local,c.Discovery,c.KnownSeries,i.GameId,i.Tags,i.Series,i.SeriesSource,
                    i.Model,i.DescriptionHash,i.Views,i.ViewsMonth,i.UpdatedAt,c.KnownSeriesSource,
                    ROW_NUMBER() OVER (PARTITION BY c.Discovery,c.Id ORDER BY i.GameId IS NULL,
                        c.Id<>c.MetadataId,c.MetadataId) AS CopyNumber
                  FROM cards c LEFT JOIN GameInsights i ON i.GameId=c.MetadataId
                  WHERE ($search='' OR instr(lower(c.Title||' '||c.OriginalTitle||' '||COALESCE(NULLIF(i.Series,''),c.KnownSeries)),lower($search))>0)
                   AND ($supported=0 OR retrohub_supported_platforms(c.System)=1)
                   AND retrohub_catalog_systems_match(c.System,$systems)=1
                   AND ($tag='' OR ($tag='Unclassified' AND (i.Tags IS NULL OR json_array_length(i.Tags)=0) AND NOT EXISTS (SELECT 1 FROM WikipediaTags w WHERE w.GameId=c.MetadataId))
                     OR EXISTS (SELECT 1 FROM json_each(i.Tags) t WHERE json_extract(t.value,'$.tag')=$tag)
                     OR EXISTS (SELECT 1 FROM WikipediaTags w WHERE w.GameId=c.MetadataId AND w.Tag=$tag))
                )
                """;
            void Bind(SqliteCommand c)
            {
                c.Parameters.AddWithValue("$scope", scope); c.Parameters.AddWithValue("$tag", tag); c.Parameters.AddWithValue("$search", search);
                c.Parameters.AddWithValue("$supported", supportedOnly?1:0);
                c.Parameters.AddWithValue("$aliases", aliases);
                c.Parameters.AddWithValue("$systems", BindCatalogSystems(systems));
            }
            using var count = _db.CreateCommand(); count.CommandText = source + "SELECT COUNT(*) FROM matches WHERE CopyNumber=1"; Bind(count);
            long total = (long)count.ExecuteScalar()!;
            using var command = _db.CreateCommand();
            command.CommandText = source + "SELECT * FROM matches WHERE CopyNumber=1"
                + (popular ? " ORDER BY CASE WHEN ViewsMonth=$month THEN COALESCE(Views,-1) ELSE -1 END DESC,Title,Id" : " ORDER BY Title,Id") + " LIMIT $size OFFSET $offset";
            Bind(command); if (popular) command.Parameters.AddWithValue("$month", MetadataPopularity.Month(DateTimeOffset.UtcNow));
            command.Parameters.AddWithValue("$size", size); command.Parameters.AddWithValue("$offset", (long)page * size);
            using var r = command.ExecuteReader(); var rows = new List<MetadataCard>();
            while (r.Read())
            {
                GameInsight? insight = !r.IsDBNull(6) ? new(r.GetString(0), JsonSerializer.Deserialize(r.GetString(7), RetroJsonContext.Default.ListTagEvidence) ?? [], r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.IsDBNull(12) ? null : r.GetInt64(12), r.GetString(13), DateTimeOffset.Parse(r.GetString(14)))
                    : r.GetString(5).Length > 0 ? new(r.GetString(0), [], r.GetString(5), r.GetString(15), "", "", null, "", DateTimeOffset.MinValue) : null;
                rows.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(4) != 0, r.GetInt64(3) != 0, insight));
            }
            return (rows, total);
        }
    }
    public void RequeueUntagged()
    {
        lock (_gate) { EnsureMetadata(); Execute("UPDATE MetadataJobs SET Status='pending',RetryAt='' WHERE Status IN ('done','awaiting-model') AND GameId IN (SELECT GameId FROM GameInsights WHERE Model='')"); }
    }
    public void RefreshMetadataMonth(string month)
    {
        lock (_gate) { EnsureMetadata(); Execute("UPDATE MetadataJobs SET Status='pending',RetryAt='' WHERE Status='done' AND GameId IN (SELECT GameId FROM GameInsights WHERE ViewsMonth<>$month)", ("$month", month)); }
    }
    public void SaveInsight(GameInsight insight)
    {
        lock (_gate)
        {
            EnsureMetadata(); Execute("INSERT INTO GameInsights (GameId,Tags,Series,SeriesSource,Model,DescriptionHash,Views,ViewsMonth,UpdatedAt) VALUES ($id,$tags,$series,$source,$model,$hash,$views,$month,$at) ON CONFLICT(GameId) DO UPDATE SET Tags=excluded.Tags,Series=excluded.Series,SeriesSource=excluded.SeriesSource,Model=excluded.Model,DescriptionHash=excluded.DescriptionHash,Views=excluded.Views,ViewsMonth=excluded.ViewsMonth,UpdatedAt=excluded.UpdatedAt",
                ("$id", insight.GameId), ("$tags", JsonSerializer.Serialize(insight.Tags, RetroJsonContext.Default.ListTagEvidence)), ("$series", insight.Series), ("$source", insight.SeriesSource),
                ("$model", insight.Model), ("$hash", insight.DescriptionHash), ("$views", (object?)insight.Views ?? DBNull.Value), ("$month", insight.ViewsMonth), ("$at", insight.UpdatedAt.ToString("O")));
            BumpMetadata();
        }
    }
    public IReadOnlyDictionary<string, GameInsight> Insights()
    {
        lock (_gate)
        {
            EnsureMetadata(); using var c = _db.CreateCommand(); c.CommandText = "SELECT GameId,Tags,Series,SeriesSource,Model,DescriptionHash,Views,ViewsMonth,UpdatedAt FROM GameInsights";
            using var r = c.ExecuteReader(); var result = new Dictionary<string, GameInsight>();
            while (r.Read()) result[r.GetString(0)] = new(r.GetString(0), JsonSerializer.Deserialize(r.GetString(1), RetroJsonContext.Default.ListTagEvidence) ?? [], r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.GetString(7), DateTimeOffset.Parse(r.GetString(8)));
            return result;
        }
    }
    public IReadOnlyList<MetadataCard> BrowseMetadata(string scope, string tag, string search, bool popular)
    {
        var insights = Insights(); var library = BrowseLibrary([]).Games;
        IEnumerable<MetadataCard> cards = library.Where(g => scope != "local" || g.Local).Select(g => new MetadataCard(g.Id, g.Title, g.SystemName, false, g.Local, insights.GetValueOrDefault(g.Id)));
        if (scope == "discovery") cards = [];
        if (scope is "all" or "discovery")
        {
            var owned = library.Select(g => WikipediaDescriptions.SearchTitle(g.Title)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            cards = cards.Concat(DiscoveryGames().Where(g => scope == "discovery" || !owned.Contains(g.Title)).Select(g => new MetadataCard(g.Id, g.Title, g.Platforms, true, false, insights.GetValueOrDefault(g.Id))));
        }
        if (tag == "Unclassified") cards = cards.Where(c => c.Insight is null || c.Insight.Tags.Count == 0);
        else if (tag.Length > 0) cards = cards.Where(c => c.Insight?.Tags.Any(t => t.Tag == tag) == true);
        if (search.Length > 0) cards = cards.Where(c => c.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || c.Insight?.Series.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
        return popular ? cards.OrderByDescending(c => c.Insight?.ViewsMonth == MetadataPopularity.Month(DateTimeOffset.UtcNow) ? c.Insight.Views ?? -1 : -1).ThenBy(c => c.Title).ToArray() : cards.OrderBy(c => c.Title).ToArray();
    }
}

public interface IMetadataRequestGate
{
    Task WaitAsync(CancellationToken ct);
    void BackOff(TimeSpan delay);
}
public sealed class CatalogMetadataGate(Catalog catalog, TimeSpan interval, Func<DateTimeOffset>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null) : IMetadataRequestGate
{
    static readonly SemaphoreSlim Gate = new(1, 1);
    DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    public async Task WaitAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var wait = catalog.ClaimMetadataRequest(Now, interval < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : interval);
                if (wait <= TimeSpan.Zero) break;
                await (delay ?? Task.Delay)(wait, ct);
            }
        }
        finally { Gate.Release(); }
    }
    public void BackOff(TimeSpan amount)
    {
        catalog.BackOffArtworkUntil(Now.Add(amount));
    }
}
