using Microsoft.Data.Sqlite;
using RetroHub.Sync;
using System.Text.Json;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: RetroHub.WikipediaImport <extracted-wikipedia.sqlite> <new-retrohub-catalog.db>");
    return 2;
}
if (File.Exists(args[1]))
{
    Console.Error.WriteLine("Choose a NEW output database. This command never modifies your live RetroHub catalog.");
    return 2;
}
using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = args[0], Mode = SqliteOpenMode.ReadOnly }.ToString());
source.Open();
using var catalog = Catalog.Open(args[1], "wikipedia_import", "Offline Wikipedia catalog");
using var command = source.CreateCommand();
command.CommandText = "SELECT Json FROM Articles ORDER BY Id";
using var reader = command.ExecuteReader();
int count = 0;
var batch = new List<OfflineWikipediaGame>();
while (reader.Read())
{
    using var json = JsonDocument.Parse(reader.GetString(0));
    var record = json.RootElement;
    string Get(string key) => record.GetProperty(key).GetString() ?? "";
    batch.Add(new(Get("id"), Get("title"), Get("wiki_title"), Get("description"), Get("platforms"),
        Get("series"), Get("developer"), Get("publisher"), Get("release"), Get("genres"), Get("modes"), Get("source_url")));
    if (batch.Count == 500) { catalog.ImportOfflineWikipediaBatch(batch); batch.Clear(); }
    if (++count % 1000 == 0) Console.WriteLine($"Imported {count:N0} game articles");
}
catalog.ImportOfflineWikipediaBatch(batch);
Console.WriteLine($"Imported {count:N0} game articles to {Path.GetFullPath(args[1])}; no ROMs, saves or pairings included.");
return 0;
