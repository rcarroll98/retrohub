using System.Net;
using RetroHub.Sync;

namespace RetroHub.App;

static class ArtworkService
{
    static readonly HttpClient Descriptions = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(25) };
    static readonly SemaphoreSlim Generation = new(1, 1);
    public static async Task<GameDescription?> DescribeAsync(Catalog catalog, LibraryEntry game, CancellationToken ct)
    {
        var offline=await Task.Run(()=>catalog.OfflineDescriptionFor(game),ct);
        if(offline is { Text.Length:>0 }) return offline;
        if(!Preferences.Get("onlineDescriptionFallback",false)) return offline;
        return await new WikipediaDescriptions(Descriptions,new CatalogMetadataGate(catalog,TimeSpan.FromMinutes(1))).GetAsync(catalog,game,ct);
    }

    public static View Cover(LibraryEntry game, double width, double height, Catalog? catalog=null)
    {
        string revision="";
        var host=new ContentView { WidthRequest=width,HeightRequest=height,Content=CachedCover(game,width,height,false) };
        async Task RefreshLocal(CancellationToken ct)
        {
            // SQLite may be busy syncing and Skia may need to render a new PNG.
            // Neither operation may hold up the Android input dispatcher.
            var result=await Task.Run(()=>
            {
                ct.ThrowIfCancellationRequested();
                string? path=LibraryText.UnifiedCoverPath(game.Id,catalog)??FallbackCovers.PathFor(game,catalog);
                return (Path:path,Revision:LibraryText.ArtworkRevision(game.Id)+"#"+path);
            },ct);
            if(ct.IsCancellationRequested||!host.IsLoaded)return;
            string updated=result.Revision;
            if(updated==revision) return;
            revision=updated;
            host.Content=CachedCover(game,width,height,path:result.Path);
        }
        host.Loaded+=(_,_)=>ArtworkLoadQueue.Add(host,game.Title,RefreshLocal,
            catalog is null||!Preferences.Get("wikipediaArtwork",true)?null:async ct=>
            {
                await WikipediaCoverService.FetchAsync(catalog,game,ct);
                if(!ct.IsCancellationRequested) await RefreshLocal(ct);
            });
        host.Unloaded+=(_,_)=>ArtworkLoadQueue.Remove(host);
        return host;
    }
    static View CachedCover(LibraryEntry game,double width,double height,bool loadImage=true,string? path=null)
    {
        var theme = ArtworkRecipe.Theme(game.SystemName);
        path??=loadImage?LibraryText.CoverPath(game.Id):null;
        if (loadImage && path is not null)
            return new Image { Source = ImageSource.FromFile(path), WidthRequest = width, HeightRequest = height, Aspect = Aspect.AspectFit,HorizontalOptions=LayoutOptions.Start,BackgroundColor=Color.FromArgb(theme.Dark) };
        return new Border
        {
            WidthRequest = width, HeightRequest = height, StrokeThickness = 0, BackgroundColor = Color.FromArgb(theme.Dark),
            Padding = Chrome.Thick(16), Content = new VerticalStackLayout
            {
                VerticalOptions = LayoutOptions.Center, Spacing = Chrome.Dp(6), Children =
                {
                    new Label { Text = "◇", FontSize = Chrome.Dp(30), TextColor = Color.FromArgb(theme.Accent), HorizontalTextAlignment = TextAlignment.Center }
                }
            }
        };
    }

#if WINDOWS
    public static HttpClient ModelHttp() => new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) };
    public static async Task GenerateMissingAsync(AppState state, Action<string> progress, CancellationToken ct, int maximum = 0, bool replaceGenerated = false)
    {
        if (!Preferences.Get("localArtworkEnabled", false)) throw new IOException("Enable local artwork generation first.");
        await Generation.WaitAsync(ct);
        try
        {
            await state.EnsureAsync();
            var catalog = state.Catalog ?? throw new IOException("Library is unavailable.");
            string generatedRoot = Path.Combine(FileSystem.Current.AppDataDirectory, "covers", "generated");
            bool IsGenerated(string? path) => path is not null && Path.GetDirectoryName(Path.GetFullPath(path))!.Equals(Path.GetFullPath(generatedRoot), StringComparison.OrdinalIgnoreCase);
            var games = catalog.Library().Where(g => replaceGenerated ? IsGenerated(LibraryText.CoverPath(g.Id)) : LibraryText.CoverPath(g.Id) is null || LibraryText.BannerPath(g.Id) is null).Take(maximum > 0 ? maximum : int.MaxValue).ToArray();
            if (games.Length == 0) { progress("All games already have artwork."); return; }
            using var http = ModelHttp();
            using var textHttp = ModelHttp(); textHttp.Timeout = TimeSpan.FromMinutes(4);
            Uri textEndpoint = ArtworkRecipe.LocalEndpoint(Preferences.Get("metadataServer", "http://127.0.0.1:11434"), 11434);
            var textModels = await new OllamaMetadata(textHttp, textEndpoint).ModelsAsync(ct);
            string textModel = Preferences.Get("localArtworkTextModel", Preferences.Get("metadataModel", ""));
            if (!textModels.Contains(textModel)) textModel = textModels.FirstOrDefault() ?? throw new IOException("No local text model is available. Check local text models in Artwork options.");
            Preferences.Set("localArtworkTextModel", textModel);
            var designer = new OllamaSilhouette(textHttp, textEndpoint);
            bool minimal = Preferences.Get("artworkStyle", "abstract") == "abstract";
            ComfyArtworkClient? model = null;
            string checkpoint = Preferences.Get("localArtworkCheckpoint", "");
            if (!minimal)
            {
                model = new ComfyArtworkClient(http, ArtworkRecipe.LocalEndpoint(Preferences.Get("localArtworkServer", "http://127.0.0.1:8188")));
                var installed = await model.CheckpointsAsync(ct);
                if (!installed.Contains(checkpoint)) throw new IOException("Check the local server and select an installed checkpoint before generating.");
            }
            int generated = 0, skipped = 0;
            foreach (var game in games)
            {
                ct.ThrowIfCancellationRequested();
                if (!Identifiers.IsId(game.Id)) { skipped++; continue; }
                progress($"Getting description · {game.Title}");
                var description = catalog.OfflineDescriptionFor(game) ?? await DescribeAsync(catalog, game, ct);
                if (description is null || description.Text.Length == 0) { skipped++; continue; }
                progress($"Generating {generated + 1} / {games.Length} · {game.Title}");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMinutes(10));
                progress("Local AI is choosing the subject and designing the silhouette · " + game.Title);
                var plan = await designer.GenerateAsync(textModel, game.Title, description.Text, timeout.Token);
                byte[] image = minimal ? await Task.Run(() => AbstractArtwork.Render(game, plan,ArtworkFormat.Cover), timeout.Token) : await model!.GenerateAsync(checkpoint, game, plan.Subject, timeout.Token,ArtworkFormat.Cover);
                byte[] banner = minimal ? await Task.Run(() => AbstractArtwork.Render(game, plan,ArtworkFormat.Banner), timeout.Token) : await model!.GenerateAsync(checkpoint, game, plan.Subject, timeout.Token,ArtworkFormat.Banner);
                ct.ThrowIfCancellationRequested();
                string? existing = LibraryText.CoverPath(game.Id);
                bool saveCover=existing is null || (replaceGenerated && IsGenerated(existing));
                string root = Path.Combine(FileSystem.Current.AppDataDirectory, "covers", "generated"); Directory.CreateDirectory(root);
                string destination = Path.Combine(root, game.Id + ".png"), temporary = destination + ".tmp";
                if (saveCover && existing is not null)
                {
                    string backup = Path.Combine(root, "previous"); Directory.CreateDirectory(backup);
                    File.Copy(existing, Path.Combine(backup, game.Id + "." + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + ".png"));
                }
                try { if(saveCover) { await File.WriteAllBytesAsync(temporary, image, ct); File.Move(temporary, destination, true); } }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                if (saveCover && minimal) await File.WriteAllTextAsync(Path.ChangeExtension(destination, ".svg"), AbstractArtwork.Svg(game, plan,ArtworkFormat.Cover), ct);
                if(saveCover) await File.WriteAllTextAsync(Path.ChangeExtension(destination, ".plan.json"), System.Text.Json.JsonSerializer.Serialize(plan), ct);
                string bannerRoot=Path.Combine(FileSystem.Current.AppDataDirectory,"banners","generated"); Directory.CreateDirectory(bannerRoot);
                string bannerPath=Path.Combine(bannerRoot,game.Id+".png");
                if(LibraryText.BannerPath(game.Id) is null || (replaceGenerated && string.Equals(LibraryText.BannerPath(game.Id),bannerPath,StringComparison.OrdinalIgnoreCase)))
                {
                    if(File.Exists(bannerPath)) { string previous=Path.Combine(bannerRoot,"previous"); Directory.CreateDirectory(previous); File.Copy(bannerPath,Path.Combine(previous,game.Id+"."+DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+".png")); }
                    try { await File.WriteAllBytesAsync(bannerPath+".tmp",banner,ct); File.Move(bannerPath+".tmp",bannerPath,true); }
                    finally { if(File.Exists(bannerPath+".tmp")) File.Delete(bannerPath+".tmp"); }
                    if(minimal) await File.WriteAllTextAsync(Path.ChangeExtension(bannerPath,".svg"),AbstractArtwork.Svg(game,plan,ArtworkFormat.Banner),ct);
                }
                generated++;
            }
            progress($"Updated {generated} portrait cover / wide banner sets; skipped {skipped}.");
        }
        finally { Generation.Release(); }
    }
#endif
}
