using RetroHub.Sync;

string root = Directory.CreateTempSubdirectory("retrohub-metadata-smoke-").FullName;
try
{
    using var catalog = Catalog.Open(Path.Combine(root, "db"), Guid.NewGuid().ToString("N"), "isolated metadata test");
    using var remote = new HttpClient { Timeout = TimeSpan.FromSeconds(75) };
    using var local = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(3) };
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
    var gate = new CatalogMetadataGate(catalog, TimeSpan.FromMinutes(1));
    var game = new LibraryEntry("testgame", "Luigi's Mansion", "gamecube", false, "metadata only", false);
    Console.WriteLine("Fetching a public description into an isolated database.");
    var description = await new WikipediaDescriptions(remote, gate).GetExactAsync(catalog, game, "Luigi's Mansion", timeout.Token) ?? throw new Exception("No public description.");
    Console.WriteLine("Wikipedia source: " + description.SourceTitle);
    var tagger = new OllamaMetadata(local, new("http://127.0.0.1:11434"));
    var tags = await tagger.SuggestAsync("qwen3:4b", game.Title, description.Text, timeout.Token);
    Console.WriteLine("Local qwen3:4b tags: " + string.Join(", ", tags.Tags.Select(t => t.Tag)) + "; series: " + (tags.Series.Length > 0 ? tags.Series : "unknown"));
    if (tags.Tags.Count == 0) throw new Exception("The local model returned no supported, evidenced tags.");
    Console.WriteLine("Fetching article views, honoring the persisted one-minute public request interval.");
    string month = MetadataPopularity.Month(DateTimeOffset.UtcNow);
    long? views = await MetadataPopularity.GetAsync(remote, gate, description.SourceTitle, month, timeout.Token);
    Console.WriteLine("Article views for " + month + ": " + (views?.ToString() ?? "unknown / not provided"));
    Console.WriteLine("Fetching one global discovery page, again honoring the one-minute interval.");
    var page = await new WikidataDiscovery(remote, gate).NextAsync("", timeout.Token);
    catalog.ImportDiscovery(page.Games, page.Cursor);
    Console.WriteLine("Discovery rows: " + page.Games.Count + "; playable games: " + catalog.Library().Count);
    if (page.Games.Count == 0 || catalog.Library().Count != 0) throw new Exception("Discovery isolation check failed.");
    Console.WriteLine("PASS: free description, local evidenced tags, sourced interest data, global discovery, no ROMs or user database touched.");
}
finally
{
    string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
    string target = Path.GetFullPath(root);
    if (!target.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(target).StartsWith("retrohub-metadata-smoke-")) throw new Exception("Unsafe temporary cleanup path.");
    if (Directory.Exists(target)) Directory.Delete(target, true);
}
