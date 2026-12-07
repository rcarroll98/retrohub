using RetroHub.Sync;

namespace RetroHub.App;

static class WikipediaCoverService
{
    static readonly SemaphoreSlim Queue=new(1,1);
    static readonly HttpClient Http=new(new SocketsHttpHandler { AllowAutoRedirect=false }) { Timeout=TimeSpan.FromSeconds(45) };
    public static Task FetchAsync(Catalog catalog,LibraryEntry game,CancellationToken ct)=>
        Task.Run(()=>FetchCoreAsync(catalog,game,ct),ct);
    static async Task FetchCoreAsync(Catalog catalog,LibraryEntry game,CancellationToken ct)
    {
        if(!Preferences.Get("wikipediaArtwork",true)||!Identifiers.IsId(game.Id)) return;
        await Queue.WaitAsync(ct);
        try
        {
            var cached=catalog.WikipediaArtwork(game.Id);
            if(cached is { } entry)
            {
                if(entry.Extension.Length>0&&File.Exists(PathFor(game.Id,entry.Extension))) return;
                if(entry.Extension.Length==0&&entry.Image.FileTitle.Length==0&&DateTimeOffset.UtcNow-entry.CheckedAt<TimeSpan.FromDays(7)) return;
            }
            var article=catalog.Discovery(game.Id)?.WikiTitle??catalog.OfflineDescriptionFor(game)?.SourceTitle;
            if(string.IsNullOrWhiteSpace(article)) return;
            var client=new WikipediaArtworkClient(Http,new CatalogArtworkGate(catalog),new CatalogArtworkGate(catalog,imageDownload:true));
            var image=cached is { Extension.Length:0,Image.FileTitle.Length:>0 } pending?pending.Image:await client.FindAsync(article,ct);
            if(image is null) { catalog.SaveWikipediaArtwork(game.Id,null,""); return; }
            catalog.SaveWikipediaArtwork(game.Id,image,"");
            var download=await client.DownloadAsync(image,ct);
            string path=PathFor(game.Id,download.Extension); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary=path+".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary,download.Bytes,ct); ct.ThrowIfCancellationRequested();
                File.Move(temporary,path,true); catalog.SaveWikipediaArtwork(game.Id,image,download.Extension);
            }
            finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { Queue.Release(); }
    }
    static string PathFor(string id,string extension)=>Path.Combine(FileSystem.Current.AppDataDirectory,"covers","wikipedia",id+extension);

#if WINDOWS
    internal static async Task DownloadXbox360CatalogAsync(Catalog catalog, Action changed, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (Preferences.Get("wikipediaArtwork", true) && Preferences.Get("xbox360WikipediaQueue", true))
                {
                    var library = catalog.UnifiedLibrary().Where(game => ConsoleFolders.SystemFromName(game.SystemName) == "xbox360");
                    var discovery = catalog.DiscoveryGames()
                        .Where(game => EmulatorChoice.CatalogIncludesPlatform(game.Platforms, "xbox360"))
                        .Select(game => new LibraryEntry(game.Id, game.Title, game.Platforms, false, "Discovery only", false));
                    var articles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var game in library.Concat(discovery))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!Preferences.Get("wikipediaArtwork", true) || !Preferences.Get("xbox360WikipediaQueue", true)) break;
                        string? article = catalog.Discovery(game.Id)?.WikiTitle ?? catalog.OfflineDescriptionFor(game)?.SourceTitle;
                        if (string.IsNullOrWhiteSpace(article) || !articles.Add(article)) continue;
                        string? current = LibraryText.UnifiedCoverPath(game.Id, catalog);
                        if (current is not null && Path.GetDirectoryName(current) == Path.GetDirectoryName(PathFor(game.Id, ".jpg"))) continue;
                        try
                        {
                            await FetchCoreAsync(catalog, game, ct);
                            if (catalog.WikipediaArtwork(game.Id) is { Extension.Length: > 0 }) changed();
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                        {
                            System.Diagnostics.Debug.WriteLine("Xbox 360 Wikipedia artwork: " + ex.Message);
                            await Task.Delay(TimeSpan.FromMinutes(2), ct);
                            break;
                        }
                    }
                }
                await Task.Delay(TimeSpan.FromMinutes(2), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Xbox 360 artwork queue: " + ex.Message); }
    }
#endif

    public static View Attribution(Catalog catalog,string gameId)
    {
        var box=new VerticalStackLayout { Spacing=4 }; var text=new Label { FontSize=12,TextColor=Palette.Muted };
        var link=new Button { Text="Wikipedia image source & license",FontSize=12 };
        string url=""; link.Clicked+=async(_,_)=> { if(WikipediaArtworkClient.AllowedFileUrl(url)) await Launcher.Default.OpenAsync(url); };
        box.Add(text); box.Add(link);
        bool refreshing=false;
        async void Refresh()
        {
            if(refreshing)return;refreshing=true;
            try
            {
            var data=await Task.Run(()=>
            {
                var selected=LibraryText.UnifiedCoverPath(gameId,catalog);
                var owner=catalog.MatchingGameIds(gameId).FirstOrDefault(id=>LibraryText.CoverPath(id)==selected)??gameId;
                return (Cache:catalog.WikipediaArtwork(owner),Selected:selected);
            });
            var cache=data.Cache;
            string? selected=data.Selected;
            bool available=Preferences.Get("wikipediaArtwork",true)&&cache is { Extension.Length:>0 }&&selected is not null&&
                string.Equals(Path.GetDirectoryName(selected),Path.Combine(FileSystem.Current.AppDataDirectory,"covers","wikipedia"),StringComparison.OrdinalIgnoreCase);
            box.IsVisible=available;
            if(cache is { } entry&&available)
            {
                url=entry.Image.FileUrl;
                text.Text="Wikipedia cover artwork · "+entry.Image.FileTitle+"\n"+entry.Image.Artist+"\n"+(entry.Image.License.Length>0?entry.Image.License:"See source for image usage terms");
            }
            }
            catch(Exception){box.IsVisible=false;}
            finally{refreshing=false;}
        }
        // Keep a visible host even before an image finishes downloading.
        var host=new ContentView { Content=box };
        var timer=Application.Current!.Dispatcher.CreateTimer(); timer.Interval=TimeSpan.FromSeconds(3); timer.Tick+=(_,_)=>Refresh();
        host.Loaded+=(_,_)=> { Refresh(); timer.Start(); }; host.Unloaded+=(_,_)=>timer.Stop();
        box.IsVisible=false; return host;
    }
}
