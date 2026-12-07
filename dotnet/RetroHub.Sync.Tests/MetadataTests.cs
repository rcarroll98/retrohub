using System.Net;
using System.Text;
using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class MetadataTests
{
    [Fact]
    public async Task Offline_wikipedia_import_is_idempotent_and_does_not_replace_online_progress()
    {
        await using var node = TestNode.Create(); var c = node.Node.Catalog;
        c.SetMetadataValue("discoveryCursor", "existing-cursor");
        var game = new OfflineWikipediaGame("wiki_123456789012345678901234", "Offline Game", "Offline Game", "An offline game description.",
            "GameCube", "Test series", "Developer", "Publisher", "2001", "Adventure", "Single-player", "https://en.wikipedia.org/wiki/Offline_Game");
        c.ImportOfflineWikipediaBatch([game, game]);
        Assert.Single(c.DiscoveryGames());
        Assert.Equal("An offline game description.", c.Description(game.Id)?.Text);
        Assert.Equal("existing-cursor", c.MetadataValue("discoveryCursor"));
        Assert.Contains("Adventure", c.WikipediaTags(game.Id));
        Assert.Contains("Single-player", c.WikipediaTags(game.Id));
        Assert.DoesNotContain("Platformer", c.WikipediaTags(game.Id));
        Assert.Equal(1, c.BrowseMetadataPage("discovery", "Adventure", "", false, 0).Total);
        Assert.Equal(0, c.BrowseMetadataPage("discovery", "Unclassified", "", false, 0).Total);
        Assert.Throws<ArgumentException>(() => c.ImportOfflineWikipedia(game with { SourceUrl = "https://example.com/wiki/Fake" }));
    }
    [Fact]
    public async Task Database_import_merges_metadata_preserves_library_and_rejects_self_import()
    {
        await using var node = TestNode.Create(); var c = node.Node.Catalog;
        string gameId = c.AddLocalGame("Owned game", "psp", new string('a', 64), 100);
        c.SetMetadataValue("discoveryCursor", "preserved");
        string source = Path.Combine(node.Root, "offline-source.db");
        using (var offline = Catalog.Open(source, "offline_source", "offline"))
            offline.ImportOfflineWikipedia(new("wiki_123456789012345678901234", "Imported", "Imported", "A game description.", "Xbox", "Series", "Developer", "Publisher", "2002", "Platformer, action", "Single-player", "https://en.wikipedia.org/wiki/Imported"));
        Assert.Equal(1, c.ImportWikipediaDatabase(source));
        Assert.Equal(1, c.ImportWikipediaDatabase(source));
        Assert.Equal(gameId, Assert.Single(c.Library()).Id);
        Assert.Single(c.DiscoveryGames()); Assert.Equal("preserved", c.MetadataValue("discoveryCursor"));
        Assert.Contains("Platformer", c.WikipediaTags(c.DiscoveryGames()[0].Id));
        Assert.Throws<ArgumentException>(() => c.ImportWikipediaDatabase(Path.Combine(node.Root, "retrohub.db")));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => c.ImportWikipediaDatabase(source, ct: canceled.Token));
    }
    [Fact]
    public async Task Public_request_spacing_persists_across_gate_instances_and_restart()
    {
        await using var node = TestNode.Create(); var now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero); var waits = new List<TimeSpan>();
        Task Delay(TimeSpan span, CancellationToken ct) { waits.Add(span); now += span; return Task.CompletedTask; }
        var gate = new CatalogMetadataGate(node.Node.Catalog, TimeSpan.FromMinutes(1), () => now, Delay);
        await gate.WaitAsync(default);
        using var reopened = Catalog.Open(Path.Combine(node.Root, "retrohub.db"), node.Node.Catalog.DeviceId, "test");
        await new CatalogMetadataGate(reopened, TimeSpan.FromMinutes(1), () => now, Delay).WaitAsync(default);
        Assert.Equal(TimeSpan.FromMinutes(1), Assert.Single(waits));
        gate.BackOff(TimeSpan.FromMinutes(5)); await gate.WaitAsync(default); Assert.Equal(TimeSpan.FromMinutes(5), waits.Last());
    }
    [Fact]
    public async Task Canceling_a_wait_does_not_consume_a_future_public_request_slot()
    {
        await using var node = TestNode.Create(); var now = DateTimeOffset.UtcNow;
        var gate = new CatalogMetadataGate(node.Node.Catalog, TimeSpan.FromMinutes(1), () => now);
        await gate.WaitAsync(default); string before = node.Node.Catalog.MetadataValue("nextRequest");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.WaitAsync(canceled.Token));
        Assert.Equal(before, node.Node.Catalog.MetadataValue("nextRequest"));
    }
    [Fact]
    public async Task Global_entries_stay_out_of_playable_games_and_browse_is_paginated()
    {
        await using var node = TestNode.Create(); var c = node.Node.Catalog;
        c.ImportDiscovery([new("wd_Q10", "Alpha", "GameCube", "Alpha (video game)", "Example series", "https://www.wikidata.org/wiki/Q10"),
            new("wd_Q20", "Beta", "PS2", "Beta", "", "https://www.wikidata.org/wiki/Q20"), new("wd_Q30", "Gamma", "Xbox", "Gamma", "", "https://www.wikidata.org/wiki/Q30")], "http://www.wikidata.org/entity/Q30");
        Assert.Empty(c.Library()); Assert.Empty(c.BuildManifest().Games);
        var first = c.BrowseMetadataPage("discovery", "", "", false, 0, 2); var second = c.BrowseMetadataPage("discovery", "", "", false, 1, 2);
        Assert.Equal(3, first.Total); Assert.Equal(2, first.Games.Count); Assert.Single(second.Games);
        Assert.Empty(first.Games.Select(g => g.Id).Intersect(second.Games.Select(g => g.Id)));
        Assert.Single(c.BrowseMetadataPage("discovery", "", "Example series", false, 0).Games);
        Assert.Equal("http://www.wikidata.org/entity/Q30", c.MetadataValue("discoveryCursor"));
    }
    [Fact]
    public async Task Tag_filters_local_scope_and_popularity_use_saved_data_and_unknown_is_not_zero()
    {
        await using var node = TestNode.Create(); var c = node.Node.Catalog;
        string id = c.AddLocalGame("Owned", "ps2", new string('a', 64), 1);
        c.ImportDiscovery([new("wd_Q20", "Discovery", "Xbox", "Discovery", "", "https://www.wikidata.org/wiki/Q20")], "http://www.wikidata.org/entity/Q20");
        c.SaveInsight(new("wd_Q20", [new("Racing", "racing game")], "", "", "local-model", "hash", 50, MetadataPopularity.Month(DateTimeOffset.UtcNow), DateTimeOffset.UtcNow));
        Assert.Single(c.BrowseMetadataPage("all", "Racing", "", false, 0).Games);
        Assert.Equal(id, Assert.Single(c.BrowseMetadataPage("local", "", "", false, 0).Games).Id);
        Assert.Equal("wd_Q20", c.BrowseMetadataPage("all", "", "", true, 0).Games[0].Id);
        Assert.Null(c.Insight(id));
    }
    [Fact]
    public async Task Discover_library_deduplicates_before_paging_and_filters_all_copies()
    {
        await using var node = TestNode.Create();
        var c = node.Node.Catalog;
        string local = c.AddLocalGame("Example (USA)", "psp", new string('a', 64), 1);
        c.UpsertPeer("peer", "peer.tailcat", 4321, "reached");
        c.ApplyRemote(new ManifestDocument { DeviceId = "peer", Games = [new() { Id = "revision",
            Title = "Example (Europe)", System = "psp", Sha256 = new string('b', 64), Size = 2 }] }, _ => false);
        c.SaveInsight(new("revision", [new("Racing", "racing game")], "", "", "local-model", "hash", null, "", DateTimeOffset.UtcNow));

        var page = c.BrowseMetadataPage("library", "", "Example", false, 0, 1);
        Assert.Equal(1, page.Total);
        Assert.Equal(local, Assert.Single(page.Games).Id);
        Assert.Empty(c.BrowseMetadataPage("library", "", "Example", false, 1, 1).Games);
        Assert.Equal(local, Assert.Single(c.BrowseMetadataPage("library", "Racing", "Europe", false, 0).Games).Id);
        Assert.Single(c.BrowseMetadataPage("local", "", "Example", false, 0).Games);
    }
    [Fact]
    public void Discover_feed_uses_recent_games_series_and_saved_tags_for_suggestions()
    {
        using var c = Catalog.Open(":memory:", "local", "Handheld");
        c.ImportDiscovery([
            new("wd_Q10", "Harbor Rally", "PSP", "Harbor Rally", "Harbor", "https://www.wikidata.org/wiki/Q10"),
            new("wd_Q11", "Harbor Rally 2", "PSP", "Harbor Rally 2", "Harbor", "https://www.wikidata.org/wiki/Q11"),
            new("wd_Q12", "City Circuit", "PSP", "City Circuit", "City Series", "https://www.wikidata.org/wiki/Q12"),
            new("wd_Q13", "Grid Speedway", "PSP", "Grid Speedway", "Grid Series", "https://www.wikidata.org/wiki/Q13"),
            new("wd_Q14", "City Rally", "PlayStation 5", "City Rally", "Harbor", "https://www.wikidata.org/wiki/Q14")
        ], "http://www.wikidata.org/entity/Q14");
        foreach (string id in new[] { "wd_Q10", "wd_Q11", "wd_Q12", "wd_Q13", "wd_Q14" })
            c.SaveInsight(new(id, [new("Racing", "racing")], "", "", "local-model", "hash", null, "", DateTimeOffset.UtcNow));
        var played = new LibraryEntry("local-game", "Harbor Rally", "psp", true, "", false);

        var feed = c.DiscoverFeed([played], "");

        Assert.Equal("For you", feed[0].Title);
        Assert.Equal("wd_Q11", feed[0].Cards[0].Game.Id);
        Assert.DoesNotContain(feed.SelectMany(row => row.Cards), card => card.Game.Id is "wd_Q10" or "wd_Q14");
        Assert.Contains(feed, row => row.Cards.Any(card => card.Series == "Harbor"));
        Assert.Contains(feed, row => row.Tag == "Racing");
        Assert.Contains(c.DiscoverFeed([], "Find me some racing games")[0].Cards, card => card.Game.Id == "wd_Q12");
        Assert.Empty(c.DiscoverFeed([], "Unrelatedword"));
    }
    [Fact]
    public async Task Completed_jobs_resume_without_repeating_and_untagged_can_be_requeued()
    {
        await using var node = TestNode.Create(); var c = node.Node.Catalog;
        c.EnqueueMetadata("a", false); c.EnqueueMetadata("b", true);
        Assert.Equal("a", c.NextMetadataJob(DateTimeOffset.UtcNow)!.GameId);
        c.SaveInsight(new("a", [], "", "", "", "hash", null, "2026-10", DateTimeOffset.UtcNow));
        c.SetMetadataJob("a", "done", DateTimeOffset.MaxValue); Assert.Equal("b", c.NextMetadataJob(DateTimeOffset.UtcNow)!.GameId);
        c.RequeueUntagged(); Assert.Equal("a", c.NextMetadataJob(DateTimeOffset.UtcNow)!.GameId);
    }
    [Fact]
    public void Llm_tags_require_allowed_names_and_exact_source_evidence_and_do_not_create_popularity()
    {
        const string source = "Alpha is a racing game. It is part of the Star Kart series.";
        var result = OllamaMetadata.Validate("""{"tags":[{"tag":"Racing","evidence":"racing game"},{"tag":"Horror","evidence":"haunted house"},{"tag":"Most popular","evidence":"racing game"}],"series":"Star Kart","series_evidence":"part of the Star Kart series","popularity":99999}""", source);
        Assert.Equal("Racing", Assert.Single(result.Tags).Tag); Assert.Equal("Star Kart", result.Series);
        var invented = OllamaMetadata.Validate("""{"tags":[],"series":"Invented","series_evidence":"Invented franchise"}""", source);
        Assert.Equal("", invented.Series);
        var hardware = OllamaMetadata.Validate("""{"tags":[{"tag":"Platformer","evidence":"GameCube platform"}],"series":"","series_evidence":""}""", "An adventure game for the GameCube platform.");
        Assert.Empty(hardware.Tags);
    }
    [Fact]
    public async Task Cloud_models_and_embedding_models_are_not_offered_as_local_taggers()
    {
        using var http = new HttpClient(new Fake(_ => new(HttpStatusCode.OK) { Content = new StringContent("""{"models":[{"name":"qwen3:4b"},{"name":"nomic-embed-text"},{"name":"remote-cloud","remote_host":"https://example.com"},{"name":"remote-alias","remote_model":"remote"}]}""") }));
        Assert.Equal("qwen3:4b", Assert.Single(await new OllamaMetadata(http, new("http://127.0.0.1:11434")).ModelsAsync(default)));
    }
    [Fact]
    public void Discovery_deduplicates_platform_rows_and_rejects_query_injection()
    {
        using var json = JsonDocument.Parse("""{"results":{"bindings":[{"game":{"value":"http://www.wikidata.org/entity/Q10"},"gameLabel":{"value":"Alpha"},"article":{"value":"https://en.wikipedia.org/wiki/Alpha"},"platformLabel":{"value":"GameCube"},"seriesLabel":{"value":"Star Kart"}},{"game":{"value":"http://www.wikidata.org/entity/Q10"},"gameLabel":{"value":"Alpha"},"article":{"value":"https://en.wikipedia.org/wiki/Alpha"},"platformLabel":{"value":"Xbox"}}]}}""");
        var page = WikidataDiscovery.Parse(json.RootElement, ""); var game = Assert.Single(page.Games);
        Assert.Contains("GameCube", game.Platforms); Assert.Contains("Xbox", game.Platforms); Assert.Equal("Star Kart", game.Series);
        Assert.Throws<IOException>(() => WikidataDiscovery.Query("\"} UNION {?x ?y ?z}"));
    }
    [Fact]
    public async Task Article_views_are_for_a_named_completed_month_and_missing_data_is_unknown()
    {
        Assert.Equal("2026-10", MetadataPopularity.Month(new(2026, 11, 19, 0, 0, 0, TimeSpan.Zero)));
        Assert.Contains("2026100100/2026103100", MetadataPopularity.Url("Test game", "2026-10"));
        using var missing = new HttpClient(new Fake(_ => new(HttpStatusCode.NotFound)));
        Assert.Null(await MetadataPopularity.GetAsync(missing, new NoWait(), "Test game", "2026-10", default));
        using var zero = new HttpClient(new Fake(_ => new(HttpStatusCode.OK) { Content = new StringContent("{\"items\":[{\"views\":0}]}", Encoding.UTF8, "application/json") }));
        Assert.Equal(0, await MetadataPopularity.GetAsync(zero, new NoWait(), "Test game", "2026-10", default));
    }
    sealed class NoWait : IMetadataRequestGate { public Task WaitAsync(CancellationToken ct) => Task.CompletedTask; public void BackOff(TimeSpan delay) { } }
    sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(response(request)); }
}
