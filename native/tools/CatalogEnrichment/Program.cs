using Microsoft.Data.Sqlite;
using RetroHub.Sync;
using System.Runtime.InteropServices;

if(args.Length is <4 or >5 || args[0] is not ("collections" or "artwork" or "export" or "hierarchy" or "descriptions" or "series-guide" or "series-guides" or "about")||(args[0]=="series-guide"&&args.Length!=5)) throw new ArgumentException("Usage: CatalogEnrichment <mode> <app data directory> <model> <control directory> [series name]");
string mode=args[0],root=Path.GetFullPath(args[1]),model=args[2],control=Path.GetFullPath(args[3]);
Directory.CreateDirectory(control);
string stopFile=Path.Combine(control,mode+".stop"),database=Path.Combine(root,"retrohub.db");
using var stop=new CancellationTokenSource();
using var watcher=new Timer(_=> { if(File.Exists(stopFile)) stop.Cancel(); },null,0,1000);
Console.CancelKeyPress+=(_,e)=> { e.Cancel=true; stop.Cancel(); };
void Log(string message) { Console.WriteLine($"{DateTimeOffset.Now:O} {message}"); Console.Out.Flush(); }
string deviceId,deviceName;
using(var read=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false }.ToString()))
{
    read.Open(); using var c=read.CreateCommand();
    c.CommandText="SELECT d.Id,d.Name FROM Devices d WHERE d.Id IN (SELECT DISTINCT HolderDeviceId FROM Games WHERE Local=1)";
    using var r=c.ExecuteReader(); if(!r.Read()) throw new IOException("Cannot identify the existing local device.");
    deviceId=r.GetString(0); deviceName=r.GetString(1); if(r.Read()) throw new IOException("Multiple local device identities found; refusing to guess.");
}
using var catalog=Catalog.Open(database,deviceId,deviceName);
using var http=new HttpClient(new LocalModelTrace(new SocketsHttpHandler { AllowAutoRedirect=false },mode=="hierarchy"?control:null)) { Timeout=TimeSpan.FromMinutes(mode is "collections" or "hierarchy" or "series-guide" or "series-guides" or "about"?5:1) };
bool Supported(string platforms)=>EmulatorChoice.SupportsCatalogPlatforms(platforms,RuntimeInformation.ProcessArchitecture);
var entries=new List<LibraryEntry>();
using(var read=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false }.ToString()))
{
    read.Open(); using var c=read.CreateCommand(); c.CommandText="SELECT Id,Title,Platforms FROM DiscoveryGames ORDER BY Title";
    using var r=c.ExecuteReader(); while(r.Read()) if(Supported(r.GetString(2))) entries.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),false,"Discovery",false));
}
Log($"Started {mode}; {entries.Count} supported discovery games. Stop by creating {stopFile}");
if(mode=="descriptions")
{
    int matched=0; var library=catalog.Library();
    foreach(var game in library)
    {
        stop.Token.ThrowIfCancellationRequested();
        if(catalog.OfflineDescriptionFor(game) is { Text.Length:>0 } description) { matched++; Log("Offline match: "+game.Title+" → "+description.SourceTitle); }
    }
    Log($"Offline descriptions ready: {matched}/{library.Count} library games. No public requests were made."); return;
}
if(mode=="export")
{
    _=catalog.CollectionDefinitions();
    var targets=new System.Text.Json.Nodes.JsonArray(entries.Select(e=>
    {
        var game=catalog.Discovery(e.Id)!;
        return(System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["id"]=game.Id,["wikiTitle"]=game.WikiTitle,["sourceUrl"]=game.SourceUrl };
    }).ToArray());
    File.WriteAllText(Path.Combine(control,"gameplay-targets.json"),targets.ToJsonString()); Log("Exported supported gameplay targets."); return;
}
try
{
    if(mode=="about")
    {
        var client=new WikipediaGameAbout(http,new Uri("http://127.0.0.1:11434"));
        // A playable ROM is stronger evidence of platform support than an
        // imported article's sometimes-flattened multi-platform infobox text.
        var owned=catalog.Library().Where(g=>Supported(g.SystemName)).Select(g=>
        {
            var description=catalog.OfflineDescriptionFor(g);
            var source=description is null?null:catalog.DiscoveryForWikiTitle(description.SourceTitle);
            return g with { Id=source?.Id??g.Id,Title=source?.Title??g.Title };
        }).ToArray();
        var queue=owned.Concat(entries).DistinctBy(g=>g.Id).ToArray();
        while(true)
        {
            int saved=0,cached=0,deferred=0;
            foreach(var game in queue)
            {
                stop.Token.ThrowIfCancellationRequested();
                if(catalog.About(game.Id) is { } previous&&previous.Model==model) { cached++; continue; }
                if(string.IsNullOrWhiteSpace(catalog.CollectionInputText(game.Id))) continue;
                string retryKey="aboutRetry-"+game.Id;
                if(DateTimeOffset.TryParse(catalog.MetadataValue(retryKey),out var retry)&&retry>DateTimeOffset.UtcNow) { deferred++; continue; }
                try
                {
                    Log("Writing and reviewing About · "+game.Title);
                    var result=await client.GenerateAsync(catalog,game.Id,model,stop.Token); saved++;
                    catalog.SetMetadataValue("aboutBackgroundProgress",$"{saved+cached}/{queue.Length} checked; {deferred} deferred; {DateTimeOffset.UtcNow:O}");
                    Log($"About saved · {game.Title} · {result.Sentences.Count} supported sentences · "+string.Join(" ",result.Sentences.Select(s=>s.Text)));
                }
                catch(Exception ex) when(ex is not OperationCanceledException||!stop.IsCancellationRequested)
                {
                    deferred++; catalog.SetMetadataValue(retryKey,DateTimeOffset.UtcNow.AddHours(12).ToString("O"));
                    Log("About deferred · "+game.Title+" · "+ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(15),stop.Token);
                }
                await Task.Delay(TimeSpan.FromSeconds(2),stop.Token);
            }
            Log("About pass complete. Rechecking changed sources in 30 minutes.");
            await Task.Delay(TimeSpan.FromMinutes(30),stop.Token);
        }
    }
    if(mode=="series-guides")
    {
        var client=new WikipediaSeriesGuide(http,new Uri("http://127.0.0.1:11434"));
        while(true)
        {
            try
            {
                if(!(await new OllamaMetadata(http,new Uri("http://127.0.0.1:11434")).ModelsAsync(stop.Token)).Contains(model)) throw new IOException("Configured local model is not installed.");
            }
            catch(Exception ex) when(ex is not OperationCanceledException||!stop.IsCancellationRequested)
            {
                Log("Local model unavailable; retrying in one minute · "+ex.Message);
                await Task.Delay(TimeSpan.FromMinutes(1),stop.Token); continue;
            }
            var shelves=catalog.SeriesShelves(); int completed=0,deferred=0;
            foreach(var shelf in shelves)
            {
                stop.Token.ThrowIfCancellationRequested();
                string retryKey="seriesGuideRetry-"+shelf.Name;
                if(DateTimeOffset.TryParse(catalog.MetadataValue(retryKey),out var retry)&&retry>DateTimeOffset.UtcNow) { deferred++; continue; }
                try
                {
                    await client.AnalyzeAsync(catalog,shelf.Name,model,Log,stop.Token);
                    completed++; catalog.SetMetadataValue("seriesGuideBackgroundProgress",$"{completed}/{shelves.Count} series checked; {deferred} deferred; {DateTimeOffset.UtcNow:O}");
                    Log($"Series saved · {shelf.Name} · {completed}/{shelves.Count}; deferred={deferred}");
                }
                catch(Exception ex) when(ex is not OperationCanceledException||!stop.IsCancellationRequested)
                {
                    deferred++; catalog.SetMetadataValue(retryKey,DateTimeOffset.UtcNow.AddHours(12).ToString("O"));
                    Log("Series deferred · "+shelf.Name+" · "+ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(15),stop.Token);
                }
            }
            Log("Series pass complete. Rechecking for new or changed Wikipedia sources in 30 minutes.");
            await Task.Delay(TimeSpan.FromMinutes(30),stop.Token);
        }
    }
    if(mode=="series-guide")
    {
        await new WikipediaSeriesGuide(http,new Uri("http://127.0.0.1:11434")).AnalyzeAsync(catalog,args[4],model,Log,stop.Token);
        foreach(var item in catalog.SeriesGuides(args[4])) Log($"Guide: {catalog.Discovery(item.Key)?.Title} · role={item.Value.Role} · beginner signal={item.Value.StartSignal}");
        return;
    }
    if(mode=="hierarchy") { Log($"Saved {await new OllamaCollectionHierarchy(http,new Uri("http://127.0.0.1:11434")).OrganizeAsync(catalog,model,stop.Token)} reviewed parent links."); return; }
    if(mode=="collections")
    {
        var client=new SemanticCollectionPipeline(http,new Uri("http://127.0.0.1:11434")); int processed=0,failures=0;
        var organizer=new OllamaCollectionHierarchy(http,new Uri("http://127.0.0.1:11434"));
        async Task Organize()
        {
            try { Log($"Hierarchy: saved {await organizer.OrganizeAsync(catalog,model,stop.Token)} reviewed parent links."); }
            catch(Exception ex) when(ex is not OperationCanceledException) { Log("Hierarchy deferred: "+ex.Message); }
        }
        await Organize();
        while(true)
        {
            stop.Token.ThrowIfCancellationRequested();
            var sources=catalog.NextCollectionSources(model,3,supportedOnly:true);
            if(sources.Count==0) { await Organize(); Log("No eligible descriptions remain. Deferred failures, if any, can be retried on a later run."); break; }
            Log($"Generating {sources.Count} descriptions with {model}; processed this run={processed}");
            try
            {
                var suggestions=await client.GenerateReviewedAsync(catalog,model,sources,stop.Token);
                catalog.SaveGeneratedCollections(model,sources,suggestions); processed+=sources.Count; failures=0;
                Log($"Saved reviewed batch; processed={processed}; supported collections={catalog.GeneratedCollections(supportedOnly:true).Count}; reviews={catalog.CollectionReviewCounts()}");
                if(processed%30==0) await Organize();
            }
            catch(Exception ex) when(ex is not OperationCanceledException || !stop.IsCancellationRequested)
            {
                Log("Batch not saved: "+ex.Message);
                if(ex is InvalidDataException or System.Text.Json.JsonException) catalog.DeferCollectionSources(model,sources,TimeSpan.FromHours(12));
                if(++failures>=3) { Log("Repeated errors: pausing 10 minutes before retry."); await Task.Delay(TimeSpan.FromMinutes(10),stop.Token); failures=0; }
                else await Task.Delay(TimeSpan.FromSeconds(15),stop.Token);
            }
            await Task.Delay(250,stop.Token);
        }
    }
    else
    {
        var client=new WikipediaArtworkClient(http,new CatalogArtworkGate(catalog),new CatalogArtworkGate(catalog,imageDownload:true));
        Log("Picture downloads: at least 30 seconds apart; image lookups: 10 seconds apart; server-requested backoff is honored.");
        var owned=catalog.Library().Where(g=>Supported(g.SystemName)).ToArray();
        var queue=owned.Concat(entries).DistinctBy(g=>g.Id).ToArray(); int saved=0,skipped=0,failed=0;
        foreach(var game in queue)
        {
            stop.Token.ThrowIfCancellationRequested();
            string retry=catalog.MetadataValue("artworkRetry-"+game.Id);
            if(DateTimeOffset.TryParse(retry,out var retryAt)&&retryAt>DateTimeOffset.UtcNow) { skipped++; continue; }
            var cache=catalog.WikipediaArtwork(game.Id);
            string PathFor(string ext)=>Path.Combine(root,"covers","wikipedia",game.Id+ext);
            if(cache is { } previous && ((previous.Extension.Length>0&&File.Exists(PathFor(previous.Extension))) || (previous.Extension.Length==0&&previous.Image.FileTitle.Length==0&&DateTimeOffset.UtcNow-previous.CheckedAt<TimeSpan.FromDays(7)))) { skipped++; continue; }
            string? title=catalog.Discovery(game.Id)?.WikiTitle??catalog.OfflineDescriptionFor(game)?.SourceTitle;
            if(string.IsNullOrWhiteSpace(title)) { skipped++; continue; }
            try
            {
                Log("Looking up artwork · "+game.Title);
                var image=cache is { Extension.Length:0,Image.FileTitle.Length:>0 } pending?pending.Image:await client.FindAsync(title,stop.Token);
                if(image is null) { catalog.SaveWikipediaArtwork(game.Id,null,""); skipped++; Log("No article image · "+game.Title); continue; }
                catalog.SaveWikipediaArtwork(game.Id,image,"");
                var download=await client.DownloadAsync(image,stop.Token);
                string path=PathFor(download.Extension),temporary=path+".bulk.tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                try { await File.WriteAllBytesAsync(temporary,download.Bytes,stop.Token); stop.Token.ThrowIfCancellationRequested(); File.Move(temporary,path,true); }
                finally { if(File.Exists(temporary)) File.Delete(temporary); }
                catalog.SaveWikipediaArtwork(game.Id,image,download.Extension); saved++;
                Log($"Artwork saved · {game.Title} · saved={saved}; skipped={skipped}; failed={failed}");
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { throw; }
            catch(Exception ex)
            {
                failed++; Log("Artwork deferred · "+game.Title+" · "+ex.Message);
                catalog.SetMetadataValue("artworkRetry-"+game.Id,DateTimeOffset.UtcNow.AddHours(12).ToString("O"));
            }
        }
        Log($"Artwork run completed; saved={saved}; skipped={skipped}; deferred={failed}");
    }
}
catch(OperationCanceledException) when(stop.IsCancellationRequested) { Log("Paused. Completed work is saved; restart the same command to resume."); }

sealed class LocalModelTrace(HttpMessageHandler inner,string? directory):DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var response=await base.SendAsync(request,ct);
        if(directory is not null&&request.RequestUri?.Host=="127.0.0.1"&&request.RequestUri.AbsolutePath=="/api/generate"&&response.IsSuccessStatusCode)
        {
            await response.Content.LoadIntoBufferAsync(256*1024,ct);
            using var doc=System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if(doc.RootElement.TryGetProperty("response",out var text))
                await File.WriteAllTextAsync(Path.Combine(directory,"hierarchy-response-"+Guid.NewGuid().ToString("N")+".json"),text.GetString()??"",ct);
        }
        return response;
    }
}
