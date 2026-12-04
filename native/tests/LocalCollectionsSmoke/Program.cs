using Microsoft.Data.Sqlite;
using RetroHub.Sync;

if(args.Length<2) throw new ArgumentException("Usage: LocalCollectionsSmoke <Wikipedia database> <installed local model>");
using var catalog=Catalog.Open(":memory:","collections-smoke","smoke");
if(args[0]=="--review-example")
{
    string id="wiki_123456789012345678901234";
    catalog.ImportOfflineWikipedia(new(id,"Review test fixture","Review test fixture","The game is a racing simulation. Music plays during racing competitions, but players steer and brake vehicles rather than matching inputs to musical beats.","PSP","","","","2001","Racing","Single-player","https://en.wikipedia.org/wiki/Example"));
    using var reviewHttp=new HttpClient { Timeout=TimeSpan.FromMinutes(4) };
    var sources=catalog.NextCollectionSources(args[1]);
    var result=await new SemanticCollectionPipeline(reviewHttp,new Uri("http://127.0.0.1:11434")).ReviewAsync(catalog,args[1],sources,
        [new("Rhythm gameplay","Games whose core gameplay requires timed inputs matched to musical beats.",[new(id,"Music plays during racing competitions")])],CancellationToken.None);
    catalog.SaveGeneratedCollections(args[1],sources,result);
    Console.WriteLine("Adversarial example verdict: "+result[0].Members[0].Verdict+" · "+result[0].Members[0].Reason);
    if(catalog.GeneratedCollections().Count>0) throw new InvalidOperationException("Reviewer incorrectly published the rhythm-game classification.");
    Console.WriteLine("Unsupported membership stayed out of public collections."); return;
}
using(var source=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=Path.GetFullPath(args[0]),Mode=SqliteOpenMode.ReadOnly,Pooling=false }.ToString()))
{
    source.Open(); using var c=source.CreateCommand();
    c.CommandText="SELECT d.Id,d.Title,d.WikiTitle,g.Body,d.Platforms,d.Series,g.SourceUrl FROM DiscoveryGames d JOIN GameDescriptions g ON g.GameId=d.Id WHERE length(g.Body)>500 ORDER BY d.Id LIMIT 3";
    using var r=c.ExecuteReader();
    while(r.Read()) catalog.ImportOfflineWikipedia(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),"","","","","",r.GetString(6)));
}
using var http=new HttpClient { Timeout=TimeSpan.FromMinutes(4) };
var batch=catalog.NextCollectionSources(args[1],3);
if(batch.Count==0) throw new InvalidOperationException("No source descriptions found.");
Console.WriteLine($"Testing {batch.Count} real Wikipedia descriptions with {args[1]}.");
var suggestions=await new SemanticCollectionPipeline(http,new Uri("http://127.0.0.1:11434")).GenerateReviewedAsync(catalog,args[1],batch,CancellationToken.None);
catalog.SaveGeneratedCollections(args[1],batch,suggestions);
foreach(var collection in catalog.GeneratedCollections()) Console.WriteLine($"{collection.Name}: {collection.Count} supported game(s)");
if(catalog.NextCollectionSources(args[1]).Count!=0) throw new InvalidOperationException("Batch progress did not persist.");
Console.WriteLine("Live response validated and saved; batch resume check passed. User database unchanged.");
