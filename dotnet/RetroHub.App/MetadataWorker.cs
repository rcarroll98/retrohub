using RetroHub.Sync;

namespace RetroHub.App;

// No image generation or ROM downloads. The opted-in worker persists its queue
// and shares a one-minute public-request gate with on-demand descriptions.
sealed class MetadataWorker(Catalog catalog, Action changed, Func<Task<bool>> gameplay) : IAsyncDisposable
{
    readonly CancellationTokenSource _stop = new();
    readonly HttpClient _public = new() { Timeout = TimeSpan.FromSeconds(70) };
    readonly HttpClient _local = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromMinutes(3) };
    Task? _loop;
    public string Status { get; private set; } = "Ready.";
    public void Start() => _loop ??= Task.Run(() => RunAsync(_stop.Token));
    async Task RunAsync(CancellationToken ct)
    {
        var gate = new CatalogMetadataGate(catalog, TimeSpan.FromMinutes(1));
        var wikipedia = new WikipediaDescriptions(_public, gate);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (await gameplay()) { Status = "Paused during gameplay."; await Task.Delay(TimeSpan.FromSeconds(15), ct); continue; }
                catalog.EnqueueLibraryMetadata();
                catalog.RefreshMetadataMonth(MetadataPopularity.Month(DateTimeOffset.UtcNow));
                bool import = Preferences.Get("metadataGlobal", true) && catalog.MetadataValue("discoveryDone") != "yes"
                    && (!DateTimeOffset.TryParse(catalog.MetadataValue("nextDiscovery"), out var next) || next <= DateTimeOffset.UtcNow);
                if (import)
                {
                    try
                    {
                        Status = "Importing the next global discovery page (metadata only)…";
                        var page = await new WikidataDiscovery(_public, gate).NextAsync(catalog.MetadataValue("discoveryCursor"), ct);
                        catalog.ImportDiscovery(page.Games, page.Cursor);
                        if (page.Games.Count == 0) catalog.SetMetadataValue("discoveryDone", "yes");
                        catalog.SetMetadataValue("nextDiscovery", DateTimeOffset.UtcNow.AddHours(1).ToString("O")); changed();
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { Status = "Discovery paused: " + ex.Message; catalog.SetMetadataValue("nextDiscovery", DateTimeOffset.UtcNow.AddMinutes(15).ToString("O")); }
                }
                var job = catalog.NextMetadataJob(DateTimeOffset.UtcNow);
                if (job is null) { Status = "Waiting for more games or the next discovery page."; await Task.Delay(TimeSpan.FromSeconds(20), ct); continue; }
                try
                {
                    var discovery = job.Discovery ? catalog.Discovery(job.GameId) : null;
                    var game = job.Discovery && discovery is not null ? new LibraryEntry(discovery.Id, discovery.Title, discovery.Platforms, false, "Discovery only", false)
                        : catalog.Library().FirstOrDefault(g => g.Id == job.GameId);
                    if (game is null) { catalog.SetMetadataJob(job.GameId, "done", DateTimeOffset.MaxValue); continue; }
                    Status = "Getting Wikipedia metadata · " + game.Title;
                    var description = discovery is not null ? await wikipedia.GetExactAsync(catalog, game, discovery.WikiTitle, ct) : await wikipedia.GetAsync(catalog, game, ct);
                    if (description is not { Text.Length: > 0 }) { catalog.SetMetadataJob(game.Id, "no-description", DateTimeOffset.UtcNow.AddDays(7)); changed(); continue; }
                    string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(description.Text))).ToLowerInvariant();
                    var old = catalog.Insight(game.Id);
                    var facts = discovery ?? catalog.DiscoveryForWikiTitle(description.SourceTitle);
                    var tags = old?.DescriptionHash == hash ? old.Tags : [];
                    string series = facts?.Series.Length > 0 ? facts.Series : old?.Series ?? "", seriesSource = facts?.Series.Length > 0 ? (facts.SourceUrl.StartsWith("https://en.wikipedia.org/", StringComparison.Ordinal) ? "Wikipedia infobox" : "Wikidata") : old?.SeriesSource ?? "";
                    string model = old?.DescriptionHash == hash ? old.Model : ""; bool waiting = false;
                    if (Preferences.Get("metadataLocalTags", false))
                    {
                        if (await gameplay()) { catalog.SetMetadataJob(game.Id, "pending", DateTimeOffset.UtcNow.AddSeconds(30)); continue; }
                        string selected = Preferences.Get("metadataModel", "");
                        if (old?.DescriptionHash != hash || model != selected || model.Length == 0)
                        {
                            try
                            {
                                Status = "Local LLM tags · " + game.Title;
                                var client = new OllamaMetadata(_local, ArtworkRecipe.LocalEndpoint(Preferences.Get("metadataServer", "http://127.0.0.1:11434")));
                                var suggested = await client.SuggestAsync(selected, game.Title, description.Text, ct);
                                tags = suggested.Tags; model = selected;
                                if (string.IsNullOrEmpty(facts?.Series)) { series = suggested.Series; seriesSource = series.Length > 0 ? "AI suggestion from Wikipedia text" : ""; }
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException) { waiting = true; Status = "Tags waiting for a local model: " + ex.Message; }
                        }
                    }
                    string month = MetadataPopularity.Month(DateTimeOffset.UtcNow);
                    long? views = old?.ViewsMonth == month ? old.Views : null;
                    var insight = new GameInsight(game.Id, tags, series, seriesSource, model, hash, views, old?.ViewsMonth ?? "", DateTimeOffset.UtcNow);
                    catalog.SaveInsight(insight); changed(); // Keep tags even if interrupted during the next rate-limit wait.
                    if (old?.ViewsMonth != month)
                    {
                        Status = "Getting Wikipedia article views · " + game.Title;
                        views = await MetadataPopularity.GetAsync(_public, gate, description.SourceTitle, month, ct);
                        catalog.SaveInsight(insight with { Views = views, ViewsMonth = month, UpdatedAt = DateTimeOffset.UtcNow });
                    }
                    catalog.SetMetadataJob(game.Id, waiting ? "awaiting-model" : "done", waiting ? DateTimeOffset.UtcNow.AddDays(1) : DateTimeOffset.MaxValue);
                    Status = waiting ? "Metadata saved; local tags pending." : "Saved metadata · " + game.Title; changed();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                { Status = "Will retry: " + ex.Message; catalog.SetMetadataJob(job.GameId, "retry", DateTimeOffset.UtcNow.AddMinutes(15)); changed(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Status = "Paused. Queue progress is saved."; }
        catch (Exception ex) { Status = "Metadata queue stopped: " + ex.Message; }
    }
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel(); if (_loop is not null) await _loop;
        _public.Dispose(); _local.Dispose(); _stop.Dispose();
    }
}
