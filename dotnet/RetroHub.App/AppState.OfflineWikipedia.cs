namespace RetroHub.App;

public sealed partial class AppState
{
    const string WikipediaCatalogVersion = "2026-08-source-tags-v1";
    readonly SemaphoreSlim _offlineImportGate = new(1, 1);
    public string WikipediaImportStatus { get; private set; } = "Offline Wikipedia catalog is ready to import.";

    public async Task ImportWikipediaCatalogAsync(string? sourcePath = null)
    {
        await _offlineImportGate.WaitAsync(_shutdown.Token);
        try
        {
            var catalog = Catalog ?? throw new InvalidOperationException("The library is not open yet.");
            bool bundled = sourcePath is null;
            if (bundled)
            {
                WikipediaImportStatus = "Preparing the bundled Wikipedia catalog…";
                sourcePath = Path.Combine(FileSystem.CacheDirectory, "wikipedia-catalog-import.db");
                using var package = await FileSystem.OpenAppPackageFileAsync("wikipedia-games.db");
                using var output = File.Create(sourcePath);
                await package.CopyToAsync(output, _shutdown.Token);
            }
            WikipediaImportStatus = "Importing Wikipedia game details…";
            int count = await Task.Run(() => catalog.ImportWikipediaDatabase(sourcePath!, n => WikipediaImportStatus = $"Importing Wikipedia game details · {n:N0} games", _shutdown.Token), _shutdown.Token);
            if (bundled) catalog.SetMetadataValue("bundledWikipedia", WikipediaCatalogVersion);
            WikipediaImportStatus = $"Imported {count:N0} games · descriptions and Wikipedia tags available offline.";
            LibraryChanged?.Invoke();
        }
        catch (Exception ex) { WikipediaImportStatus = "Import did not finish: " + ex.Message; throw; }
        finally { _offlineImportGate.Release(); }
    }
}
