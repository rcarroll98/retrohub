using RetroHub.Sync;
using System.Diagnostics;

if (args.Length != 1) throw new ArgumentException("Pass the generated RetroHub Wikipedia database.");
string source = Path.GetFullPath(args[0]);
string copy = Path.Combine(Path.GetTempPath(), "retrohub-wikipedia-test-" + Guid.NewGuid().ToString("N") + ".db");
File.Copy(source, copy);
try
{
    using var catalog = Catalog.Open(copy, "wikipedia_smoke", "Wikipedia smoke test");
    var timer = Stopwatch.StartNew();
    int imported = catalog.ImportWikipediaDatabase(source);
    Check(imported > 28000, "App metadata-only database import");
    var first = catalog.BrowseMetadataPage("discovery", "", "", false, 0);
    var second = catalog.BrowseMetadataPage("discovery", "", "", false, 1);
    Check(first.Total > 28000 && first.Games.Count == 24, "Full catalog and first page");
    Check(second.Total == first.Total && !first.Games.Select(g => g.Id).Intersect(second.Games.Select(g => g.Id)).Any(), "Pagination without overlap");
    Check(catalog.BrowseMetadataPage("local", "", "", false, 0).Total == 0 && catalog.Library().Count == 0, "Discovery never appears as installed games");
    foreach (string title in new[] { "Luigi's Mansion", "Jet Set Radio Future", "Gran Turismo (2009 video game)", "Beyond Good & Evil (video game)" })
    {
        string id = catalog.DiscoveryForWikiTitle(title)?.Id ?? throw new Exception("Missing " + title);
        var results = catalog.BrowseMetadataPage("discovery", "", title, false, 0);
        Check(results.Games.Any(g => g.Id == id), "Search: " + title);
        Check(catalog.Description(id)?.Text.Length > 100, "Description: " + title);
    }
    var unclassified = catalog.BrowseMetadataPage("discovery", "Unclassified", "", false, 0);
    Check(unclassified.Total < first.Total, "Source tags are browsable immediately without AI");
    string luigi = catalog.DiscoveryForWikiTitle("Luigi's Mansion")!.Id;
    Check(catalog.WikipediaTags(luigi).Contains("Adventure"), "Luigi Wikipedia Adventure tag");
    Check(catalog.BrowseMetadataPage("discovery", "Adventure", "Luigi's Mansion", false, 0).Games.Any(g => g.Id == luigi), "Wikipedia tag filter");
    Check(catalog.WikipediaFactsText(luigi).Contains("Nintendo"), "Developer/release detail reader");
    Check(catalog.BrowseMetadataPage("discovery", "", "Luigi's Mansion", false, 0).Games.First(g => g.Id == luigi).Insight?.SeriesSource == "Wikipedia infobox", "Correct source attribution");
    var interest = catalog.BrowseMetadataPage("discovery", "", "", true, 0);
    Check(interest.Games.All(g => g.Insight?.Views is null), "No fabricated popularity data");
    Check(catalog.BrowseMetadataPage("discovery", "", "Luigi", false, 0).Total > 1, "Related title/series search");
    Console.WriteLine($"PASS: {first.Total:N0} entries read through RetroHub catalog APIs in {timer.ElapsedMilliseconds} ms. Original database unchanged.");
}
finally
{
    foreach (string suffix in new[] { "", "-wal", "-shm" })
        if (File.Exists(copy + suffix)) File.Delete(copy + suffix);
}
static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    Console.WriteLine("PASS: " + name);
}
