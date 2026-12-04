namespace RetroHub.Sync;

public sealed record OfflineWikipediaGame(string Id, string Title, string WikiTitle, string Description,
    string Platforms, string Series, string Developer, string Publisher, string Release, string Genres,
    string Modes, string SourceUrl);

public sealed partial class Catalog
{
    public GameDescription? OfflineDescriptionFor(LibraryEntry game)
    {
        if (Description(game.Id) is { Text.Length: > 0 } cached)
        {
            if(OfflineWikipediaTitles.MatchesCachedTitle(game.Title,cached)) return cached;
            // Cached descriptions are replaceable metadata, not saves or user-authored notes.
            // Never keep showing a different game's article merely because it was cached.
            SaveDescription(new(game.Id,"","","",DateTimeOffset.UtcNow));
        }
        lock (_gate)
        {
            var best=MatchOfflineDescription(game);
            if (best is not null) SaveDescription(best);
            return best;
        }
    }
    public int ImportWikipediaDatabase(string path, Action<int>? progress = null, CancellationToken ct = default)
    {
        if (Path.GetFullPath(path).Equals(Path.GetFullPath(_db.DataSource), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a separate Wikipedia catalog to import.");
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        source.Open();
        using var command = source.CreateCommand();
        command.CommandText = """
            SELECT d.Id,d.Title,d.WikiTitle,g.Body,d.Platforms,d.Series,f.Developer,f.Publisher,f.Release,f.Genres,f.Modes,g.SourceUrl
            FROM DiscoveryGames d JOIN GameDescriptions g ON g.GameId=d.Id JOIN WikipediaFacts f ON f.GameId=d.Id ORDER BY d.Id
            """;
        using var reader = command.ExecuteReader();
        int count = 0; var batch = new List<OfflineWikipediaGame>();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            batch.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), reader.GetString(7), reader.GetString(8), reader.GetString(9), reader.GetString(10), reader.GetString(11)));
            if (batch.Count < 250) continue;
            ImportOfflineWikipediaBatch(batch); count += batch.Count; batch.Clear(); progress?.Invoke(count);
        }
        ct.ThrowIfCancellationRequested(); ImportOfflineWikipediaBatch(batch); count += batch.Count; progress?.Invoke(count);
        return count;
    }

    public IReadOnlyList<string> WikipediaTags(string id)
    {
        lock (_gate)
        {
            EnsureMetadata(); using var command = _db.CreateCommand();
            command.CommandText = "SELECT Tag FROM WikipediaTags WHERE GameId=$id ORDER BY Tag"; command.Parameters.AddWithValue("$id", id);
            using var reader = command.ExecuteReader(); var tags = new List<string>();
            while (reader.Read()) tags.Add(reader.GetString(0)); return tags;
        }
    }

    public string WikipediaFactsText(string id)
    {
        lock (_gate)
        {
            using var exists = _db.CreateCommand(); exists.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='WikipediaFacts'";
            if ((long)exists.ExecuteScalar()! == 0) return "";
            using var command = _db.CreateCommand(); command.CommandText = "SELECT Developer,Publisher,Release,Genres,Modes FROM WikipediaFacts WHERE GameId=$id"; command.Parameters.AddWithValue("$id", id);
            using var reader = command.ExecuteReader(); if (!reader.Read()) return "";
            string[] labels = ["Developer", "Publisher", "Release", "Genres", "Players"];
            return string.Join("\n", Enumerable.Range(0, labels.Length).Where(i => reader.GetString(i).Length > 0).Select(i => labels[i] + " · " + reader.GetString(i)));
        }
    }

    public string WikipediaReleaseYear(string id)
    {
        lock (_gate)
        {
            using var exists = _db.CreateCommand();
            exists.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='WikipediaFacts'";
            if ((long)exists.ExecuteScalar()! == 0) return "";
            using var command = _db.CreateCommand();
            command.CommandText = "SELECT Release FROM WikipediaFacts WHERE GameId=$id";
            command.Parameters.AddWithValue("$id", id);
            string release = command.ExecuteScalar() as string ?? "";
            // Multiple regional dates may be present: show the earliest stated release year.
            var years = System.Text.RegularExpressions.Regex.Matches(release, @"\b(?:19|20)\d{2}\b")
                .Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
            return years.FirstOrDefault() ?? "";
        }
    }
    public string WikipediaGameplayText(string id,int maximum=1200)
    {
        lock(_gate)
        {
            using var exists=_db.CreateCommand(); exists.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='WikipediaGameplay'";
            if((long)exists.ExecuteScalar()! ==0) return "";
            using var c=_db.CreateCommand(); c.CommandText="SELECT Body FROM WikipediaGameplay WHERE GameId=$id"; c.Parameters.AddWithValue("$id",id);
            string text=c.ExecuteScalar() as string??""; return text[..Math.Min(text.Length,Math.Clamp(maximum,0,16000))];
        }
    }

    static IEnumerable<(string Tag, string Evidence)> SourceTags(OfflineWikipediaGame game)
    {
        string genres = game.Genres.ToLowerInvariant(), modes = game.Modes.ToLowerInvariant();
        (string Tag, string[] Terms)[] map = [
            ("Action", ["action"]), ("Adventure", ["adventure"]), ("RPG", ["role-playing", "role playing", "rpg"]),
            ("Racing", ["racing"]), ("Platformer", ["platform", "platformer", "platforming"]), ("Puzzle", ["puzzle"]), ("Strategy", ["strategy", "tactics", "tactical"]),
            ("Simulation", ["simulation", "sim racing"]), ("Sports", ["sports"]), ("Shooter", ["shooter", "shoot 'em up"]),
            ("Horror", ["horror"]), ("Stealth", ["stealth"]), ("Fighting", ["fighting"]), ("Rhythm", ["rhythm"]),
            ("Exploration", ["exploration"]), ("Open World", ["open world", "open-world"]), ("Sci-Fi", ["science fiction", "sci-fi"]), ("Fantasy", ["fantasy"])];
        foreach (var (tag, terms) in map)
            if (terms.Any(term => System.Text.RegularExpressions.Regex.IsMatch(genres, @"(?<!\w)" + System.Text.RegularExpressions.Regex.Escape(term) + @"(?!\w)"))) yield return (tag, game.Genres);
        if (modes.Contains("single-player") || modes.Contains("single player")) yield return ("Single-player", game.Modes);
        if (modes.Contains("multiplayer") || modes.Contains("multi-player")) yield return ("Multiplayer", game.Modes);
        if (modes.Contains("co-op") || modes.Contains("cooperative")) yield return ("Co-op", game.Modes);
    }
    public void ImportOfflineWikipediaBatch(IReadOnlyList<OfflineWikipediaGame> games)
    {
        lock (_gate)
        {
            using var transaction = _db.BeginTransaction();
            foreach (var game in games) ImportOfflineWikipedia(game);
            transaction.Commit();
        }
    }
    // Import only discovery metadata, never playable Games, saves, devices or the online discovery cursor.
    public void ImportOfflineWikipedia(OfflineWikipediaGame game)
    {
        if (!Identifiers.IsId(game.Id) || !(game.Id.StartsWith("wiki_", StringComparison.Ordinal) || game.Id.StartsWith("wd_Q", StringComparison.Ordinal))
            || game.Title.Length is 0 or > 300 || !Uri.TryCreate(game.SourceUrl, UriKind.Absolute, out var url)
            || url.Scheme != "https" || url.Host != "en.wikipedia.org" || !url.AbsolutePath.StartsWith("/wiki/", StringComparison.Ordinal))
            throw new ArgumentException("Invalid offline Wikipedia record.");
        lock (_gate)
        {
            EnsureMetadata();
            string id = DiscoveryForWikiTitle(game.WikiTitle)?.Id ?? game.Id;
            Execute("""
                INSERT INTO DiscoveryGames (Id,Title,Platforms,WikiTitle,Series,SourceUrl)
                VALUES ($id,$title,$platforms,$wiki,$series,$url)
                ON CONFLICT(Id) DO UPDATE SET Title=excluded.Title,Platforms=excluded.Platforms,WikiTitle=excluded.WikiTitle,Series=excluded.Series,SourceUrl=excluded.SourceUrl
                """, ("$id", id), ("$title", game.Title), ("$platforms", game.Platforms), ("$wiki", game.WikiTitle), ("$series", game.Series), ("$url", game.SourceUrl));
            Execute("""
                CREATE TABLE IF NOT EXISTS WikipediaFacts (GameId TEXT PRIMARY KEY,Developer TEXT NOT NULL,Publisher TEXT NOT NULL,Release TEXT NOT NULL,Genres TEXT NOT NULL,Modes TEXT NOT NULL);
                INSERT INTO WikipediaFacts VALUES ($id,$developer,$publisher,$release,$genres,$modes)
                ON CONFLICT(GameId) DO UPDATE SET Developer=excluded.Developer,Publisher=excluded.Publisher,Release=excluded.Release,Genres=excluded.Genres,Modes=excluded.Modes
                """, ("$id", id), ("$developer", game.Developer), ("$publisher", game.Publisher), ("$release", game.Release), ("$genres", game.Genres), ("$modes", game.Modes));
            SaveDescription(new(id, game.Description, game.WikiTitle, game.SourceUrl, DateTimeOffset.UtcNow));
            Execute("DELETE FROM WikipediaTags WHERE GameId=$id", ("$id", id));
            foreach (var (tag, evidence) in SourceTags(game))
                Execute("INSERT INTO WikipediaTags VALUES ($id,$tag,$evidence)", ("$id", id), ("$tag", tag), ("$evidence", evidence));
            EnqueueMetadata(id, true);
            BumpMetadata();
        }
    }
}
