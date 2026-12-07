using System.Text.Json;
using RetroHub.Sync;

namespace RetroHub.App;

internal interface IHorizontalFocus { bool MoveHorizontal(int direction); }

// A single native focus target owns the WebGL scene. Gameplay input never enters it.
sealed class RecentMediaScene : ContentView,IConsoleFocus,IHorizontalFocus
{
    internal const string ShrinkWrapPreference = "shrinkWrapRecentCases";
    static readonly SemaphoreSlim ImageWorkers=new(2,2);
    static readonly Lazy<Task<string>> SceneHtml=new(()=>Task.Run(async()=>
    {
        async Task<string> Asset(string name)
        {
            using var input=await FileSystem.OpenAppPackageFileAsync("recent-media/"+name);
            using var reader=new StreamReader(input);return await reader.ReadToEndAsync();
        }
        string engine=await Asset("three.min.js"),scene=await Asset("scene.js");
        return "<!doctype html><html><head><meta name='viewport' content='width=device-width,initial-scale=1,maximum-scale=1'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; script-src 'unsafe-inline'; img-src data:; style-src 'unsafe-inline'\"><style>:root{color-scheme:only light}html,body{margin:0;width:100%;height:100%;overflow:hidden;background:transparent}canvas{display:block;touch-action:pan-y}</style></head><body><script>"+engine+"</script><script>"+scene+"</script></body></html>";
    }));
    // Projected centre of the front cover in the bundled camera composition.
    internal const double CoverCenterFraction=.4;
    IReadOnlyList<LibraryEntry> games;
    readonly Catalog catalog;
    readonly Func<LibraryEntry,Task> open;
    readonly Action<VisualElement,LibraryEntry,bool> focusChanged;
    readonly WebView web=new() { BackgroundColor=Colors.Transparent,AutomationId="Recent3DWebView" };
    readonly Grid stage=new() { BackgroundColor=Colors.Transparent,IsClippedToBounds=true };
    readonly View preview;
    readonly ActivityIndicator spinner=new() {AutomationId="CoverFlowLoading",Color=Colors.White,
        WidthRequest=32,HeightRequest=32,HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.Center,
        IsVisible=false,IsRunning=false,InputTransparent=true};
    readonly Dictionary<string,CoverFlowImages.CaseTextures> preloadedImages=[];
    readonly bool shrinkWrap;
    Task? warmTask;
    CancellationTokenSource? warmWork;
    bool revealing;
    readonly Label title=new() {TextColor=Color.FromArgb("#92969D"),FontSize=Chrome.Dp(17),
        HorizontalTextAlignment=TextAlignment.Center,MaxLines=1,LineBreakMode=LineBreakMode.TailTruncation,
        Margin=Chrome.Thick(24,0,24,12),VerticalOptions=LayoutOptions.End,InputTransparent=true};
    readonly ContentView availability=new() {HorizontalOptions=LayoutOptions.Center,VerticalOptions=LayoutOptions.End,
        Margin=Chrome.Thick(0,0,0,40),InputTransparent=true};
    readonly AppState? state;
    int[] renderedGames=[];
    HashSet<string> loadedImages=[];
    int revision;
    int attachmentVersion;
    int captionRevision;
    string? captionId;
    bool populating,populateAgain,loading;
    string? backdrop;
    string? appliedBackdrop;
    bool updatingBackdrop;
    double previewOpacity=1;
    double appliedPreviewOpacity=double.NaN;
    public void SetPreviewOpacity(double opacity)
    {
        if(!OperatingSystem.IsWindows())return;
        previewOpacity=opacity;title.Opacity=opacity;availability.Opacity=opacity;
        _=ApplyBackdropAsync();
    }
    public void SetBackdrop(double width,double height,double x,double y,string image)
    {
        if(!OperatingSystem.IsWindows())return;
        backdrop=JsonSerializer.Serialize(new {width,height,x,y,image,
            background=LibraryPresentation.Background.ToRgbaHex()});
        _=ApplyBackdropAsync();
    }
    async Task ApplyBackdropAsync()
    {
        if(!ready||updatingBackdrop||backdrop is null||(backdrop==appliedBackdrop&&previewOpacity==appliedPreviewOpacity))return;
        updatingBackdrop=true;
        try
        {
            string? sent;
            double sentOpacity;
            do
            {
                sent=backdrop;
                sentOpacity=previewOpacity;
                await web.EvaluateJavaScriptAsync("window.retroMedia.backdrop("+sent+");window.retroMedia.preview("+sentOpacity.ToString(System.Globalization.CultureInfo.InvariantCulture)+")").WaitAsync(TimeSpan.FromSeconds(1));
                appliedBackdrop=sent;appliedPreviewOpacity=sentOpacity;
            }while(ready&&(sent!=backdrop||sentOpacity!=previewOpacity));
        }
        catch(Exception ex){System.Diagnostics.Debug.WriteLine("Cover Flow backdrop: "+ex.Message);}
        finally{updatingBackdrop=false;}
    }
    public bool IsRecent {get;}
    int selected; bool ready,focused,unsupported;
    CancellationTokenSource? work;
    TaskCompletionSource painted=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task PrepareForRevealAsync(CancellationToken token)
    {
        if(!ready&&!loading)await Load();
        await painted.Task.WaitAsync(token);
    }
    public VisualElement FocusElement=>this;
    public bool PrefersInitialFocus { get; }
    public string SelectedGameId=>games[selected].Id;
    public void RefreshEntries(IReadOnlyDictionary<string,LibraryEntry> current)
    {
        games=games.Select(game=>current.GetValueOrDefault(game.Id)??game).ToArray();
    }
    public RecentMediaScene(Catalog catalog,IReadOnlyList<LibraryEntry> games,Func<LibraryEntry,Task> open,Action<VisualElement,LibraryEntry,bool> focusChanged,string? selectedId=null,bool isRecent=true,AppState? state=null,string? identity=null,
        bool prefersInitialFocus=false)
    {
        this.catalog=catalog;this.games=games;this.open=open;this.focusChanged=focusChanged;
        IsRecent=isRecent;this.state=state;
        PrefersInitialFocus = isRecent || prefersInitialFocus;
        shrinkWrap = isRecent && Preferences.Get(ShrinkWrapPreference, false);
        selected=Math.Max(0,games.ToList().FindIndex(g=>g.Id==selectedId));
        AutomationId=identity??"RecentMediaScene";HeightRequest=DeviceInfo.Idiom==DeviceIdiom.Desktop?620:360;
        HorizontalOptions=LayoutOptions.Fill;
        preview=ArtworkService.Cover(games[selected],190,285,catalog);preview.HorizontalOptions=LayoutOptions.Center;preview.VerticalOptions=LayoutOptions.Center;
        preview.IsVisible=false;stage.Add(preview);web.Opacity=0;
        stage.Add(spinner);
        stage.Add(availability);stage.Add(title);UpdateCaption(false);
#if ANDROID
        web.HandlerChanged+=(_,_)=>
        {
            if(web.Handler?.PlatformView is Android.Webkit.WebView browser)
            {
                browser.Focusable=false;browser.FocusableInTouchMode=false;
                browser.SetBackgroundColor(Android.Graphics.Color.Transparent);
            }
        };
#elif WINDOWS
        web.HandlerChanged+=(_,_)=>
        {
            if(web.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.WebView2 browser)
            {
                void TransparentStage()
                {
                    browser.DefaultBackgroundColor=Microsoft.UI.Colors.Transparent;
                    // The scene owns its colours. Edge's inherited dark scheme
                    // otherwise paints an opaque grey page behind the canvas.
                    if(browser.CoreWebView2 is {} core)
                        core.Profile.PreferredColorScheme=Microsoft.Web.WebView2.Core.CoreWebView2PreferredColorScheme.Light;
                }
                TransparentStage();
                browser.CoreWebView2Initialized+=(_,_)=>TransparentStage();
                browser.NavigationCompleted+=(_,_)=>TransparentStage();
                browser.Loaded+=(_,_)=>TransparentStage();
            }
        };
#elif MACCATALYST
        web.HandlerChanged+=(_,_)=>
        {
            if(web.Handler?.PlatformView is WebKit.WKWebView browser)
            {browser.Opaque=false;browser.BackgroundColor=UIKit.UIColor.Clear;browser.ScrollView.BackgroundColor=UIKit.UIColor.Clear;}
        };
#endif
        Content=stage;
        SemanticProperties.SetDescription(this,"Recent games. Left and right select a game; confirm opens details.");
        web.Navigating+=async(_,e)=>
        {
            if(!e.Url.StartsWith("retrohub-scene://",StringComparison.OrdinalIgnoreCase))return;
            e.Cancel=true;
            if(!Uri.TryCreate(e.Url,UriKind.Absolute,out var uri))return;
            if(uri.Host=="ready") {loading=false;ready=true;await Populate();}
            else if(uri.Host=="painted")
            {
                await ApplyBackdropAsync();await RevealCoversAsync();painted.TrySetResult();
                Console.WriteLine($"Cover Flow painted {AutomationId} (baked/wrapped: {uri.AbsolutePath.Trim('/')})");
            }
            else if(uri.Host=="unsupported") Fallback();
            else if(int.TryParse(uri.AbsolutePath.Trim('/'),out int index)&&index>=0&&index<renderedGames.Length)
            {selected=renderedGames[index];Notify();if(uri.Host=="open")await open(games[selected]);else if(NeedsWindow())await Populate();}
        };
        Loaded+=(_,_)=>{attachmentVersion++;ArtworkLoadQueue.Add(this,"Cover Flow",EnsureSceneAsync,null);UpdateCaption(false);};
        // Overlay removal can briefly detach a still-visible row. Only release
        // it if this exact attachment remains gone after layout settles.
        Unloaded+=(_,_)=>
        {
            ArtworkLoadQueue.Remove(this);int version=++attachmentVersion;
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(150),()=>
            {
                if(IsLoaded||version!=attachmentVersion)return;
                Console.WriteLine($"Cover Flow released {AutomationId}");
                work?.Cancel();painted.TrySetCanceled();painted=new(TaskCreationOptions.RunContinuationsAsynchronously);
                warmWork?.Cancel();warmTask=null;preloadedImages.Clear();
                spinner.IsRunning=false;spinner.IsVisible=false;
                revision++;captionRevision++;captionId=null;loading=false;ready=false;web.Source=null;
            });
        };
    }
    public void PauseForNavigation()
    {
        // Hidden WebViews may never finish a queued JavaScript evaluation.
        // Release pending work while retaining already-uploaded cover textures.
        revision++;work?.Cancel();
    }
    async Task EnsureSceneAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(BootSequence.IsPlaying){await WarmAsync().WaitAsync(token);return;}
        if(ready)
        {
            try
            {
                string result=await web.EvaluateJavaScriptAsync("window.retroMedia ? window.retroMedia.resume() : false")
                    .WaitAsync(TimeSpan.FromSeconds(2),token);
                if(result.Trim('"').Equals("true",StringComparison.OrdinalIgnoreCase))
                {
                    if(work is null||work.IsCancellationRequested)work=new CancellationTokenSource();
                    await Populate().WaitAsync(token);
                    return;
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex){Console.WriteLine($"Cover Flow resume reload {AutomationId}: {ex.Message}");}
            // Android can retain the managed row after losing its WebGL page.
            revision++;work?.Cancel();ready=false;loading=false;web.Source=null;
        }
        if(work?.IsCancellationRequested==true)loading=false;
        await Load().WaitAsync(token);
    }
    Task WarmAsync()=>warmTask??=WarmImagesAsync();
    async Task WarmImagesAsync()
    {
        warmWork=new CancellationTokenSource();var token=warmWork.Token;
        var indices=CoverFlowWindow.Indices(games.Count,selected,true,radius:6);
        var images=await Task.WhenAll(indices.Select(async i=>
        {
            var game=games[i];
            string key=await Task.Run(()=>game.Id+":"+LibraryText.ArtworkRevision(game.Id),token);
            return (key,image:await ImageDataAsync(game,token));
        }));
        await SceneHtml.Value.WaitAsync(token);
        if(token.IsCancellationRequested)return;
        foreach(var item in images)preloadedImages[item.key]=item.image;
        Console.WriteLine($"Cover Flow images preloaded {AutomationId}");
    }
    async Task Load()
    {
        if(ready||loading||!IsLoaded)return;
        loading=true;work?.Cancel();var generation=new CancellationTokenSource();work=generation;
        unsupported=false;
        loadedImages.Clear();renderedGames=[];
        appliedBackdrop=null;
        web.AbortAnimation("CoverFlowAppear");spinner.AbortAnimation("FadeTo");
        if(!stage.Children.Contains(preview))stage.Children.Insert(0,preview);
        preview.IsVisible=false;web.Opacity=0;web.Scale=.96;web.TranslationY=Chrome.Dp(10);
        spinner.Opacity=1;spinner.IsVisible=true;spinner.IsRunning=true;revealing=false;
        try
        {
            if(warmTask is {} warming)await warming.WaitAsync(generation.Token);
            string html=await SceneHtml.Value.WaitAsync(generation.Token);
            if(generation.IsCancellationRequested||!ReferenceEquals(work,generation)||!IsLoaded)return;
            web.Source=new HtmlWebViewSource {Html=html};
            if(!stage.Children.Contains(web))stage.Children.Insert(1,web);
        }
        catch(OperationCanceledException){}
        catch(Exception e){Console.WriteLine($"Cover Flow load failed {AutomationId}: {e.Message}");Fallback();}
    }
    async Task Populate()
    {
        if(work is null)return;
        if(populating){populateAgain=true;return;}
        populating=true;int version=revision;var token=work.Token;
        try
        {
            int[] indices=CoverFlowWindow.Indices(games.Count,selected,true,radius:6);
            var retained=loadedImages.ToHashSet();
            var data=await Task.WhenAll(indices.Select(async i=>
            {
                token.ThrowIfCancellationRequested();var g=games[i];
                string key=await Task.Run(()=>g.Id+":"+LibraryText.ArtworkRevision(g.Id),token);
                var textures = retained.Contains(key) ? default : preloadedImages.TryGetValue(key, out var preloaded)
                    ? preloaded : await ImageDataAsync(g, token);
                return new { key, title = g.Title, image = textures.Image, reflection = textures.Reflection, wrapped = textures.Wrapped };
            })).WaitAsync(token);
            if(!ready||token.IsCancellationRequested||version!=revision)return;
            if(Array.IndexOf(indices,selected)<0){populateAgain=true;return;}
            renderedGames=indices;
            await web.EvaluateJavaScriptAsync("window.retroMedia.setItems("+JsonSerializer.Serialize(data)+","+Array.IndexOf(indices,selected)+");window.retroMedia.focus("+(focused?"true":"false")+")").WaitAsync(token);
            if(token.IsCancellationRequested||version!=revision||!ready)return;
            loadedImages=data.Select(item=>item.key).ToHashSet();
            preloadedImages.Clear();
        }
        catch(OperationCanceledException){}
        catch(Exception e){Console.WriteLine($"Cover Flow populate failed {AutomationId}: {e.Message}");Fallback();}
        finally{populating=false;if(populateAgain){populateAgain=false;if(ready)_=Populate();}}
    }
    async Task RevealCoversAsync()
    {
        if(revealing||web.Opacity>=1||!ready||work?.IsCancellationRequested!=false)return;
        revealing=true;int version=revision;
        web.AbortAnimation("CoverFlowAppear");
        new Animation(t=>{web.Opacity=t;web.Scale=.96+.04*t;web.TranslationY=Chrome.Dp(10)*(1-t);},
            easing:Easing.CubicOut).Commit(web,"CoverFlowAppear",length:220);
        await spinner.FadeToAsync(0,120,Easing.CubicOut);
        if(version!=revision)return;
        spinner.IsRunning=false;spinner.IsVisible=false;preview.IsVisible=false;
    }
    async Task<CoverFlowImages.CaseTextures> ImageDataAsync(LibraryEntry game,CancellationToken token)
    {
        await ImageWorkers.WaitAsync(token);
        try{return await Task.Run(()=>ImageData(game),token);}
        finally{ImageWorkers.Release();}
    }
    CoverFlowImages.CaseTextures ImageData(LibraryEntry game)
    {
        try
        {
            if((LibraryText.UnifiedCoverPath(game.Id,catalog)??FallbackCovers.PathFor(game,catalog)) is {} path)
                return CoverFlowImages.ReadCase(path, IsRecent, shrinkWrap);
        }
        catch(Exception e){Console.WriteLine($"Cover Flow image skipped {game.Id}: {e.Message}");}
        var theme=ArtworkRecipe.Theme(game.SystemName);
        string svg=$"<svg xmlns='http://www.w3.org/2000/svg' width='400' height='600'><rect width='400' height='600' fill='{theme.Dark}'/><path d='M200 220l60 80-60 80-60-80z' fill='none' stroke='{theme.Accent}' stroke-width='8'/></svg>";
        return new("data:image/svg+xml;base64,"+Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg)));
    }
    void Fallback()
    {
        painted.TrySetResult();
        spinner.IsRunning=false;spinner.IsVisible=false;
        loading=false;ready=false;unsupported=true;
        var cover=ArtworkService.Cover(games[selected],190,285,catalog);
        var host=new Grid { HorizontalOptions=LayoutOptions.Center,Children={cover} };
        var tap=new TapGestureRecognizer();tap.Tapped+=async(_,_)=>await open(games[selected]);host.GestureRecognizers.Add(tap);
        stage.Children.Remove(preview);stage.Children.Remove(web);
        foreach(var previous in stage.Children.OfType<Grid>().ToArray())stage.Children.Remove(previous);
        stage.Children.Insert(0,host);
    }
    void UpdateCaption(bool animate)
    {
        var game=games[selected];
        if(captionId==game.Id)return;
        captionId=game.Id;
        title.AbortAnimation("FadeTo");title.Text=games[selected].Title;
        if(animate){title.Opacity=.25;_=title.FadeToAsync(.85,240,Easing.CubicOut);}else title.Opacity=.85;
        if(!IsRecent&&state is not null)
            _=UpdateAvailabilityAsync(game,++captionRevision);
    }
    async Task UpdateAvailabilityAsync(LibraryEntry game,int version)
    {
        try
        {
            string key=await Task.Run(()=>catalog.GameFileHash(game.Id)??game.Id);
            if(version==captionRevision&&state is not null)
                availability.Content=new GameAvailabilityStrip(game,catalog,state,key,Chrome.Dp(150));
        }
        catch(Exception){} // A page may be torn down while its catalog closes.
    }
    void Notify()
    {
        UpdateCaption(true);
        SemanticProperties.SetDescription(this,games[selected].Title+". Left and right select a game; confirm opens details.");
        focusChanged(this,games[selected],focused);
    }
    public bool MoveHorizontal(int direction)
    {
        selected=CoverFlowWindow.Wrap(selected+Math.Sign(direction),games.Count);Notify();
        if(unsupported)Fallback();
        else if(ready)
        {
            int local=Array.IndexOf(renderedGames,selected);
            if(local<0)_=Populate();
            else {_=web.EvaluateJavaScriptAsync("window.retroMedia.select("+local+")");if(NeedsWindow())_=Populate();}
        }
        else if(web.Source is null)_=Load();
        return true;
    }
    bool NeedsWindow()
    {
        int local=Array.IndexOf(renderedGames,selected);
        return local<0||local!=renderedGames.Length/2;
    }
    public void SetControllerFocus(bool value)
    {
        focused=value;Notify();
        if(ready)_=web.EvaluateJavaScriptAsync("window.retroMedia.focus("+(value?"true":"false")+")");
    }
    public bool Invoke(){_=open(games[selected]);return true;}
}
