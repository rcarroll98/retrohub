using RetroHub.Sync;
using UraniumUI.Dialogs;

namespace RetroHub.App;

public class HomePage : ContentPage, ISpatialFocus
{
    readonly AppState _state;
    readonly bool _wide;
    readonly ContentView _continueSlot = new();
    readonly VerticalStackLayout _library = new() { Spacing = Chrome.Dp(22) };
    readonly List<VisualElement> _consoleShelves=[];
    readonly Dictionary<string,string> _shelfSelections=[];
    RecentMediaScene? _recentScene;
    readonly BoxView _libraryStartSpace=new() {Color=Colors.Transparent,InputTransparent=true};
    bool _recentFocused=true;
    double _rowFadeTarget=1;
    readonly BoxView _libraryEndSpace = new() { Color=Colors.Transparent,InputTransparent=true };
    readonly Label _peers = new()
    {
        AutomationId = "PeerStatus",
        TextColor = Palette.Muted,
        FontSize = Chrome.Dp(14),
        HorizontalTextAlignment = TextAlignment.Start,
        HorizontalOptions = LayoutOptions.Start
    };
    readonly Label _notice = new()
    {
        TextColor = Palette.Text,
        FontSize = Chrome.Dp(13),
        HorizontalTextAlignment = TextAlignment.Start,
        IsVisible = false
    };
    readonly ScrollView _pageScroll = new()
    {
        AutomationId="LibraryPageScroll",
        Orientation = ScrollOrientation.Vertical,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Never
    };
    Label? _eyebrow;
    Label? _continueTitle;
    Label? _continueStatus;
    string? _continueId;
    string? _continueSystem;
    bool _continueCanPlay;
    string? _librarySignature;
    BootSplash? _boot;
    readonly TaskCompletionSource _initialLibraryReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _showRevision;
    ConsolesPage? _consoleSection;
    PeersPage? _peerSection;
    HomePage? _discoverSection;
    readonly bool _discover;
    bool _changingSection;
    readonly Picker _metadataScope = new() { Title = "Catalog", TextColor = Palette.Text, AutomationId = "TagViewScope" };
    readonly Picker _metadataTag = new() { Title = "Tag", TextColor = Palette.Text, AutomationId = "TagViewFilter" };
    readonly Picker _metadataSort = new() { Title = "Sort", TextColor = Palette.Text, AutomationId = "TagViewSort" };
    readonly Entry _metadataSearch = Chrome.Input("Search game title or series");
    View? _metadataControls;
    int _metadataPage, _searchVersion;

    View BuildMetadataControls()
    {
        foreach (string scope in new[] { "All catalog games", "My paired library", "On this device", "Global discovery" }) _metadataScope.Items.Add(scope);
        _metadataScope.SelectedIndex = Math.Clamp(Preferences.Get("metadataBrowseScope", 0), 0, 3);
        _metadataTag.Items.Add("All tags"); _metadataTag.Items.Add("Unclassified"); foreach (string tag in OllamaMetadata.Tags.Order()) _metadataTag.Items.Add(tag); _metadataTag.SelectedIndex = 0;
        _metadataSort.Items.Add("Title"); _metadataSort.Items.Add("Wikipedia interest"); _metadataSort.SelectedIndex = 0;
        void Changed()
        { _metadataPage = 0; _librarySignature = null; if (_state.Catalog is not null) Show(); }
        _metadataScope.SelectedIndexChanged += (_, _) => { Preferences.Set("metadataBrowseScope", _metadataScope.SelectedIndex); Changed(); };
        _metadataTag.SelectedIndexChanged += (_, _) => Changed(); _metadataSort.SelectedIndexChanged += (_, _) => Changed();
        _metadataSearch.TextChanged += (_, _) => { int version = ++_searchVersion; Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(220), () => { if (version == _searchVersion) Changed(); }); };
        var filters = new FlexLayout { Direction = Microsoft.Maui.Layouts.FlexDirection.Row, Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        foreach (var picker in new[] { _metadataScope, _metadataTag, _metadataSort }) { picker.WidthRequest = Chrome.Dp(_wide ? 210 : 150); picker.Margin = Chrome.Thick(0, 0, 8, 8); filters.Add(picker); }
        var field = Chrome.Field(_metadataSearch); field.WidthRequest = Chrome.Dp(_wide ? 280 : 220); filters.Add(field);
        return new VerticalStackLayout { Spacing = Chrome.Dp(8), Children =
        {
            new Label { Text = "Tags", TextColor = Palette.Text, FontSize = Chrome.Dp(21), FontAttributes = FontAttributes.Bold },
            filters,
            new Label { Text = "Wikipedia genre/player tags and optional AI suggestions · search by title or series. Discovery entries contain no game files.", TextColor = Palette.Muted, FontSize = Chrome.Dp(12) }
        }};
    }

    void ShowMetadataCatalog(Catalog catalog)
    {
        if (_metadataPage == 0 && string.IsNullOrWhiteSpace(_metadataSearch.Text) && _metadataTag.SelectedIndex <= 0 && _metadataScope.SelectedIndex is 0 or 3)
            ShowCuratedCollections(catalog);
        string scope = _metadataScope.SelectedIndex switch { 1 => "library", 2 => "local", 3 => "discovery", _ => "all" };
        string tag = _metadataTag.SelectedIndex > 0 ? _metadataTag.SelectedItem as string ?? "" : "";
        var page = catalog.BrowseMetadataPage(scope, tag, _metadataSearch.Text?.Trim() ?? "", _metadataSort.SelectedIndex == 1, _metadataPage, supportedOnly:true);
        _library.Add(new Label { Text = $"{page.Total:N0} matching games · supported emulator systems · page {_metadataPage + 1}", TextColor = Palette.Muted });
        var grid = new FlexLayout { Direction = Microsoft.Maui.Layouts.FlexDirection.Row, Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Start };
        var owned = catalog.Library().ToDictionary(g => g.Id);
        foreach (var card in page.Games)
        {
            View cell;
            if (!card.Discovery && owned.TryGetValue(card.Id, out var game)) cell = GameCell(catalog, game, false);
            else
            {
                var display = new LibraryEntry(card.Id, card.Title, card.System, false, "Discovery metadata", false);
                var column = new VerticalStackLayout { Spacing = 6, WidthRequest = CellWidth };
                column.Add(ArtworkService.Cover(display, CellWidth, CoverHeight,catalog));
                column.Add(new Label { Text = card.Title, FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Palette.Text, HeightRequest = 40, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation });
                string year = catalog.WikipediaReleaseYear(card.Id);
                string platform = LibraryText.SystemLabel(card.System);
                column.Add(new Label { Text = year.Length > 0 ? year + " · " + platform : platform, TextColor = Palette.Muted, FontSize = 12, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation });
                var sourceTags = catalog.WikipediaTags(card.Id);
                string tagText = sourceTags.Count > 0 ? string.Join(" · ",sourceTags.Take(2)) : card.Insight?.Tags.Count > 0 ? "AI · " + string.Join(" · ",card.Insight.Tags.Take(2).Select(t=>t.Tag)) : "";
                column.Add(new Label { Text = tagText, TextColor = Palette.Muted, FontSize = 12, HeightRequest = 32, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation });
                var host = new ConsoleFocusHost { LiftOnFocus=true, Inset=0, Child = column, AutomationId = "Discovery-" + card.Id, OnActivate = () => Navigation.PushAsync(new DiscoveryDetailsPage(_state, card.Id)) };
                host.FocusChanged = focused => FocusArtwork(host, display, focused); cell = host;
            }
            cell.Margin = new Thickness(0, 0, 18, 20); grid.Add(cell);
        }
        _library.Add(grid);
        if (page.Games.Count == 0) _library.Add(new Label { Text = "No matching games yet. Enable the slow metadata queue in Options to grow the discovery catalog and add tags.", TextColor = Palette.Muted });
        var controls = new HorizontalStackLayout { Spacing = Chrome.Dp(12) };
        var previous = Chrome.Plain(new Button { Text = "Previous page", IsEnabled = _metadataPage > 0 });
        previous.Clicked += (_, _) => { _metadataPage--; _librarySignature = null; Show(); };
        var next = Chrome.Plain(new Button { Text = "Next page", IsEnabled = ((long)_metadataPage + 1) * 24 < page.Total });
        next.Clicked += (_, _) => { _metadataPage++; _librarySignature = null; Show(); };
        controls.Add(previous); controls.Add(next); _library.Add(controls);
    }
    void ShowCuratedCollections(Catalog catalog)
    {
        _library.Add(LibraryPresentation.Heading("AI collections"));
        _library.Add(new Label { Text="Local AI collections · exact source quotes and a separate meaning review. Uncertain memberships stay hidden.",FontSize=12,TextColor=Palette.Muted });
        _library.Add(LibraryLink("Browse all series", "BrowseAllSeries",()=>Navigation.PushAsync(new CollectionBrowserPage(_state,"series"))));
        var collections=catalog.FeaturedCollections();
        if(collections.Count==0) _library.Add(new Label { Text="Collections are growing. Featured shelves appear when at least three supported games qualify. Smaller themes remain in Browse all AI collections.",FontSize=14,TextColor=Palette.Muted });
        foreach(var collection in collections.Take(8))
        {
            var section=new VerticalStackLayout { Spacing=8 };
            section.Add(LibraryPresentation.Heading(collection.Name));
            section.Add(new Label { Text=collection.Description,FontSize=13,TextColor=Palette.Muted });
            section.Add(LibraryLink($"View all · {collection.Count} games","Collection-"+collection.Id,()=>Navigation.PushAsync(new CollectionBrowserPage(_state,"generated",collection.Id))));
            var row=new HorizontalStackLayout { Spacing=14,Padding=new Thickness(4,12,4,8) };
            foreach(var game in catalog.GeneratedCollectionGames(collection.Id,supportedOnly:true).Take(10))
            {
                var display=new LibraryEntry(game.Id,game.Title,game.Platforms,false,"Discovery metadata",false);
                var host=new ConsoleFocusHost { LiftOnFocus=true,Inset=0,AutomationId="Collection-"+collection.Id+"-"+game.Id,
                    Child=LibraryPresentation.Poster(display,CellWidth,CoverHeight,catalog),OnActivate=()=>Navigation.PushAsync(new DiscoveryDetailsPage(_state,game.Id,collection.Id)) };
                host.FocusChanged=focused=>FocusArtwork(host,display,focused); row.Add(host);
            }
            section.Add(new ScrollView { Orientation=ScrollOrientation.Horizontal,Content=row }); _library.Add(section);
        }
        _library.Add(LibraryLink("Browse all AI collections","AllAiCollections",()=>Navigation.PushAsync(new CollectionBrowserPage(_state,"generated"))));
    }
    readonly Grid _artGlow = new() { BackgroundColor = Colors.Transparent, InputTransparent = true, Opacity = 0 };
    readonly Image _windowsBackdrop=new() {Aspect=Aspect.Fill,InputTransparent=true};
    double _windowsGlowOpacity;
    string? _windowsBackdropKey,_windowsBackdropData;
    bool UsesWindowsBackdrop=>OperatingSystem.IsWindows()&&!_discover;
    double GlowOpacity
    {
        get=>UsesWindowsBackdrop?_windowsGlowOpacity:_artGlow.Opacity;
        set
        {
            if(UsesWindowsBackdrop){_windowsGlowOpacity=value;UpdateSceneBackdrops();}
            else _artGlow.Opacity=value;
        }
    }
    VisualElement? _glowOwner;
    string? _glowGame;
    Color _glowColor = Colors.Transparent;

    void FocusArtwork(VisualElement host, LibraryEntry game, bool focused)
    {
        if(focused&&!_discover){_recentFocused=host is RecentMediaScene {IsRecent:true};UpdateConsolePreview();}
        if (!focused)
        {
            if (ReferenceEquals(_glowOwner, host))
            {
                _glowOwner = null;
                Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50), () =>
                {
                    if (_glowOwner is not null) return;
                    _artGlow.AbortAnimation("ArtworkGlow");
                    new Animation(v => GlowOpacity = v, GlowOpacity, 0, Easing.CubicOut)
                        .Commit(_artGlow, "ArtworkGlow", length: 180);
                });
            }
            return;
        }
        if (!Preferences.Get("artworkGlow", true)) return;
        _glowOwner = host;
        _glowGame=game.Id;
        SetGlow(ArtworkRecipe.Theme(game.SystemName).Accent);
        _ = RefineAsync();
        async Task RefineAsync()
        {
            string color = await ArtworkPalette.ForGameAsync(game);
            if (ReferenceEquals(_glowOwner, host)&&_glowGame==game.Id) SetGlow(color);
        }
    }
    void UpdateCoverFlowViewport()
    {
        _libraryStartSpace.HeightRequest=OperatingSystem.IsWindows()?0:Math.Max(0,_pageScroll.Height*.25);
        _libraryStartSpace.IsVisible=!OperatingSystem.IsWindows();
        if(_pageScroll.Height>100 && _recentScene is {} recent)
            {
                recent.HeightRequest=Math.Max(220,_pageScroll.Height*.66);
                recent.Margin=Thickness.Zero;
            }
        foreach(var shelf in _consoleShelves.OfType<Layout>())
            foreach(var scene in shelf.Children.OfType<RecentMediaScene>())
                scene.HeightRequest=Math.Max(220,_pageScroll.Height*.66);
        UpdateConsolePreview();
        UpdateSceneBackdrops();
    }
    void UpdateSceneBackdrops()
    {
        if(!OperatingSystem.IsWindows()||_discover||_artGlow.Width<=0||_artGlow.Height<=0)return;
        int strength=(int)Math.Round(GlowOpacity*255);
        string key=_glowColor.ToRgbaHex()+":"+strength;
        if(key!=_windowsBackdropKey)
        {
            var frame=WindowLibraryBackdrop.Render(_glowColor,strength/255d);
            _windowsBackdropKey=key;_windowsBackdropData=frame.DataUri;
            _windowsBackdrop.Source=ImageSource.FromStream(()=>new MemoryStream(frame.Png,false));
        }
        var scenes=_consoleShelves.OfType<Layout>().SelectMany(shelf=>shelf.Children.OfType<RecentMediaScene>());
        if(_recentScene is {} recent)scenes=scenes.Prepend(recent);
        foreach(var scene in scenes)
        {
            double x=0,y=0;Element? child=scene;
            while(child is VisualElement view&&!ReferenceEquals(child,_artGlow.Parent))
            {
                x+=view.X;y+=view.Y;child=view.Parent;
                if(child is ScrollView scroll){x-=scroll.ScrollX;y-=scroll.ScrollY;}
            }
            if(!ReferenceEquals(child,_artGlow.Parent)||y+scene.Height<0||y>_artGlow.Height)continue;
            scene.SetBackdrop(_artGlow.Width,_artGlow.Height,x,y,_windowsBackdropData!);
        }
    }
    void UpdateConsolePreview()
    {
        double target=_recentFocused&&_recentScene is not null&&_pageScroll.ScrollY<_pageScroll.Height*.35?.5:1;
        if(target==_rowFadeTarget)return;
        _rowFadeTarget=target;_library.AbortAnimation("ConsolePreviewFade");
        double from=_consoleShelves.FirstOrDefault() is Layout {Children.Count:>0} first&&OperatingSystem.IsWindows()?first.Children[0].Opacity:_consoleShelves.FirstOrDefault()?.Opacity??1;
        new Animation(v=>{foreach(var shelf in _consoleShelves)SetShelfPreview(shelf,v);},from,target,Easing.CubicOut)
            .Commit(_library,"ConsolePreviewFade",length:180);
    }
    static void SetShelfPreview(VisualElement shelf,double opacity)
    {
        if(!OperatingSystem.IsWindows()){shelf.Opacity=opacity;return;}
        // Fade the art, not the opaque backdrop needed by WinUI's WebView.
        shelf.Opacity=1;
        if(shelf is not Layout layout)return;
        foreach(var child in layout.Children)
            if(child is RecentMediaScene scene)scene.SetPreviewOpacity(opacity);
            else if(child is VisualElement visual)visual.Opacity=opacity;
    }
    void SetGlow(string hex)
    {
        Color target = Color.FromArgb(hex), start = _glowColor;
        _artGlow.AbortAnimation("ArtworkGlow");
        if (!UsesWindowsBackdrop&&_artGlow.Background is not RadialGradientBrush)
            _artGlow.Background = new RadialGradientBrush
        {
            Center = new Point(.5, .36), Radius = .95,
            GradientStops = new GradientStopCollection
            {
                new GradientStop(Colors.Transparent, 0),
                new GradientStop(Colors.Transparent, .55f),
                new GradientStop(Colors.Transparent, 1)
            }
        };
        var brush = _artGlow.Background as RadialGradientBrush;
        double opacity = GlowOpacity;
        new Animation(t =>
        {
            _glowColor = new Color((float)(start.Red+(target.Red-start.Red)*t),
                (float)(start.Green+(target.Green-start.Green)*t), (float)(start.Blue+(target.Blue-start.Blue)*t));
            if(brush is not null)
            {
                brush.GradientStops[0].Color = _glowColor.WithAlpha(.14f);
                brush.GradientStops[1].Color = _glowColor.WithAlpha(.055f);
            }
            GlowOpacity = opacity+(1-opacity)*t;
        }, easing: Easing.CubicOut).Commit(_artGlow, "ArtworkGlow", length: 260);
    }

    internal async Task ChangeSectionAsync(int direction)
    {
        var current = Navigation.NavigationStack.LastOrDefault();
        int section = current is HomePage home ? (home._discover ? 3 : 0) : current is ConsolesPage ? 1 : current is PeersPage ? 2 : -1;
        if (section < 0) return;
        await OpenSectionAsync(SectionTriggers.Next(section, direction));
    }

    internal async Task OpenSectionAsync(int section)
    {
        if (_changingSection || Navigation.ModalStack.Count != 0) return;
        _changingSection = true;
        try
        {
            if (section == 0) await Navigation.PopToRootAsync(false);
            else
            {
                Page target = section == 1 ? _consoleSection ??= new ConsolesPage(_state) : section == 2 ? _peerSection ??= new PeersPage(_state) : _discoverSection ??= new HomePage(_state, discover: true);
                var current = Navigation.NavigationStack.LastOrDefault();
                if (ReferenceEquals(current, target)) return;
                if (ReferenceEquals(current, Navigation.NavigationStack.FirstOrDefault())) await Navigation.PushAsync(target, false);
                else if (current is ConsolesPage or PeersPage || current is HomePage { _discover: true })
                {
                    Navigation.InsertPageBefore(target, current);
                    await Navigation.PopAsync(false);
                }
            }
            ControllerNavigation.SyncVisible();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Section navigation: " + ex.Message); }
        finally { _changingSection = false; }
    }

    public HomePage(AppState state, bool discover = false)
    {
        _state = state;
        _discover = discover;
        if(UsesWindowsBackdrop){_artGlow.Add(_windowsBackdrop);_artGlow.Opacity=1;}
        _wide = DeviceInfo.Idiom == DeviceIdiom.Desktop;
        Title = discover ? "Discover" : "RetroHub";
        AutomationId = discover ? "DiscoverScreen" : "HomeScreen";
        BackgroundColor = LibraryPresentation.Background;
        NavigationPage.SetHasNavigationBar(this, false);

        _library.Padding = Chrome.Thick(0, 4, 0, 0);
        _metadataControls = BuildMetadataControls(); _metadataControls.IsVisible = _discover;

        _peers.FontSize=_wide?11:Chrome.Dp(12);
        _peers.MaxLines=1;
        var root = new VerticalStackLayout
        {
            Padding=_wide&&_discover?new Thickness(24,18):Chrome.Thick(18,12),
            Spacing=_wide?16:Chrome.Dp(14)
        };
        Label? optionsHint=null;
        if(_discover) { root.Add(Header()); root.Add(Tabs()); }
        else
        {
            optionsHint=new Label { Text="SELECT · Options",TextColor=Colors.White,FontSize=_wide?15:Chrome.Dp(14),
                AutomationId="OptionsShortcutHint",InputTransparent=true,
                HorizontalOptions=LayoutOptions.End,VerticalOptions=LayoutOptions.End,Margin=Chrome.Thick(18,18),
                Shadow=new Shadow { Brush=Brush.White,Radius=12,Opacity=.6f,Offset=new Point(0,0) } };
        }
        if(_discover) root.Add(_metadataControls);
        root.Add(_library); root.Add(_notice);
        _pageScroll.Content = root;
        _pageScroll.SizeChanged+=(_,_)=>{_libraryEndSpace.HeightRequest=Math.Max(0,(_pageScroll.Height-CoverHeight)/2);UpdateCoverFlowViewport();};
        _pageScroll.Scrolled+=(_,_)=>{UpdateConsolePreview();UpdateSceneBackdrops();};
        _artGlow.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(Opacity))UpdateSceneBackdrops();};
        var shell = new Grid
        {
            BackgroundColor = LibraryPresentation.Background,
            RowDefinitions = { new RowDefinition(GridLength.Star) }
        };
        shell.Add(_artGlow);
        shell.Add(_pageScroll);
        if(optionsHint is not null)shell.Add(optionsHint);
        _boot = _discover ? null : BootSequence.CreateColdStart();
        if (_boot is not null)
        {
            _pageScroll.InputTransparent = true;
            // Keep native WebViews drawing behind the fully opaque intro, so
            // their first visible frame is ready before the crossfade begins.
            _pageScroll.Opacity=.01;
            var glass=new BoxView {Color=Colors.White,Opacity=0,InputTransparent=true};
            shell.Add(glass);
            _boot.PrepareLibraryAsync=async token=>
            {
                await _initialLibraryReady.Task.WaitAsync(token);
                ControllerNavigation.PrepareBootReveal();
                var first=_recentScene??_consoleShelves.OfType<Layout>()
                    .SelectMany(shelf=>shelf.Children.OfType<RecentMediaScene>()).FirstOrDefault();
                if(first is not null)await first.PrepareForRevealAsync(token);
            };
            _boot.TransitionStarting+=length=>
            {
                ControllerNavigation.PrepareBootReveal();
                _pageScroll.AbortAnimation("BootLibraryReveal");
                new Animation(t=>
                {
                    _pageScroll.Opacity=t;
                    _pageScroll.Scale=1+.015*(1-t);
                    double phase=1-Math.Cbrt(1-t);
                    glass.Opacity=.06*Math.Sin(Math.PI*phase);
                },easing:Easing.CubicOut).Commit(_pageScroll,"BootLibraryReveal",length:length);
            };
            _boot.Dismissed += (_, _) =>
            {
                _pageScroll.AbortAnimation("BootLibraryReveal");
                _pageScroll.Opacity=1;_pageScroll.Scale=1;
                BootReveal.Blur(_pageScroll,0);glass.Opacity=0;shell.Remove(glass);
                _pageScroll.InputTransparent = false;
                _boot = null;
            };
            shell.Add(_boot);
        }
        Content = shell;
        Show();
    }

    double CellWidth => _wide ? 176 : Chrome.Dp(130);
    double CoverHeight => CellWidth*1.5;

    protected override async void OnAppearing()
    {
        _state.LibraryChanged -= OnSharedLibraryChanged;
        _state.LibraryChanged += OnSharedLibraryChanged;
        _boot?.EnsureStarted();
        base.OnAppearing();
        // Returning from Install/details does not always raise Loaded again.
        // Recheck visible WebGL scenes before scanning or syncing the catalog.
        ArtworkLoadQueue.RefreshMetadata();
        try
        {
            await _state.EnsureAsync();
            if (!_discover) await _state.ScanLibraryAsync();
            await ShowAsync();
            _initialLibraryReady.TrySetResult();
            if (!_discover) await _state.SyncAllAsync();
        }
        catch (Exception ex)
        {
            await ShowAsync();
            _initialLibraryReady.TrySetResult();
            _notice.Text = ex.Message;
            _notice.IsVisible = true;
            return;
        }
        await ShowAsync();
    }

    protected override void OnDisappearing()
    {
        _recentScene?.PauseForNavigation();
        foreach(var shelf in _consoleShelves.OfType<Layout>())
            foreach(var scene in shelf.Children.OfType<RecentMediaScene>())scene.PauseForNavigation();
        _artGlow.AbortAnimation("ArtworkGlow");
        _glowOwner = null; GlowOpacity = 0;
        _state.LibraryChanged -= OnSharedLibraryChanged;
        base.OnDisappearing();
    }
    void OnSharedLibraryChanged() => Dispatcher.Dispatch(()=>{ArtworkLoadQueue.RefreshMetadata();Show();});

    void Show()=>_=ShowAsync();
    async Task ShowAsync()
    {
        int version=++_showRevision;
        var catalog = _state.Catalog;
        try
        {
        var snapshot=await Task.Run(()=>
        {
            var games=catalog?.UnifiedLibrary()??(IReadOnlyList<LibraryEntry>)Array.Empty<LibraryEntry>();
            var aliases=catalog?.CanonicalGameIds()??(IReadOnlyDictionary<string,string>)new Dictionary<string,string>();
            return (Games:games,Aliases:aliases,Peers:PeerConnectionStatus.Summary(catalog?.ListPeers()??[]));
        });
        if(version!=_showRevision||!ReferenceEquals(catalog,_state.Catalog))return;
        ShowLibrary(catalog,snapshot.Games,snapshot.Aliases);
        _peers.Text=snapshot.Peers;
        if (_state.LastError is { Length: > 0 } error)
        {
            _notice.Text = error;
            _notice.IsVisible = true;
        }
        else
        {
            _notice.IsVisible = false;
            _notice.Text = "";
        }
        }
        catch(Exception ex)
        {
            if(version!=_showRevision)return;
            _notice.Text=ex.Message;_notice.IsVisible=true;
        }
    }

    void ShowContinue(Catalog? catalog, LibraryEntry? game)
    {
        var id = game?.Id;
        var system = game?.SystemName;
        var canPlay = game is not null && LibraryText.CanPlay(game);
        if (_continueId == id && _continueSystem == system && _continueCanPlay == canPlay && _continueTitle is not null)
        {
            if (game is not null && catalog is not null)
            {
                _eyebrow!.Text = LibraryText.ContinueEyebrow(game);
                _continueTitle.Text = game.Title;
                _continueStatus!.Text = LibraryText.SaveLine(catalog, game);
            }
            return;
        }
        _continueId = id;
        _continueSystem = system;
        _continueCanPlay = canPlay;
        _continueSlot.Content = BuildContinue(catalog, game);
    }

    View BuildContinue(Catalog? catalog, LibraryEntry? game)
    {
        _eyebrow = new Label
        {
            AutomationId = "ContinueEyebrow",
            Text = game is null ? "Continue playing" : LibraryText.ContinueEyebrow(game),
            TextColor = Palette.Muted,
            FontSize = Chrome.Dp(13),
            HorizontalTextAlignment = TextAlignment.Start
        };
        _continueTitle = new Label
        {
            AutomationId = "ContinueTitle",
            Text = game?.Title ?? "Nothing recent yet",
            TextColor = Palette.Text,
            FontSize = Chrome.Dp(_wide ? 30 : 24),
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            HorizontalTextAlignment = TextAlignment.Start,
            MaxLines = 2
        };
        _continueStatus = new Label
        {
            AutomationId = "ContinueStatus",
            Text = game is null || catalog is null
                ? "Play a game from your library and it will show up here."
                : LibraryText.SaveLine(catalog, game),
            TextColor = Palette.Muted,
            FontSize = Chrome.Dp(14),
            HorizontalTextAlignment = TextAlignment.Start
        };
        var block = new VerticalStackLayout
        {
            AutomationId = "ContinueCard",
            Spacing = Chrome.Dp(6),
            HorizontalOptions = LayoutOptions.Fill,
            Children = { _eyebrow, _continueTitle, _continueStatus }
        };
        if (game is not null && LibraryText.CanPlay(game))
        {
            var play = new ConsoleFocusHost
            {
                AutomationId = "PlayButton",
                PrefersInitialFocus = true,
                FillOnFocus = true,
                HorizontalOptions = LayoutOptions.Start,
                OnActivate = () => PlayAsync(game)
            };
            play.FocusChanged = focused => FocusArtwork(play, game, focused);
            play.Child = new Label
            {
                Text = "Play",
                TextColor = Palette.Accent,
                FontSize = _wide?16:Chrome.Dp(17),
                HorizontalTextAlignment = TextAlignment.Center,
                Padding = Chrome.Thick(18, 12)
            };
            block.Add(play);
        }
        return block;
    }

    void ShowLibrary(Catalog? catalog, IReadOnlyList<LibraryEntry> games,IReadOnlyDictionary<string,string> aliases)
    {
        bool tags = _discover;
        if (_metadataControls is not null) _metadataControls.IsVisible = tags;
        var signature = Signature(catalog, games) + "#tags=" + tags + "#" + (tags ? catalog?.MetadataValue("revision") + _metadataScope.SelectedIndex + ":" + _metadataTag.SelectedIndex + ":" + _metadataSort.SelectedIndex + ":" + _metadataSearch.Text + ":" + _metadataPage : "");
        if (signature == _librarySignature)
        {
            var current=games.ToDictionary(game=>game.Id);
            _recentScene?.RefreshEntries(current);
            foreach(var shelf in _consoleShelves.OfType<Layout>())
                foreach(var scene in shelf.Children.OfType<RecentMediaScene>())scene.RefreshEntries(current);
            return;
        }
        if(_librarySignature is {} previous)
        {
            int changed=0;while(changed<Math.Min(previous.Length,signature.Length)&&previous[changed]==signature[changed])changed++;
            Console.WriteLine($"Library layout update at {changed}: {previous.Substring(changed,Math.Min(80,previous.Length-changed))} => {signature.Substring(changed,Math.Min(80,signature.Length-changed))}");
        }
        _librarySignature = signature;
        var restoreView=ControllerNavigation.PreserveView(this);
        string? recentSelection=_recentScene?.SelectedGameId;
        foreach(var shelf in _consoleShelves.OfType<Layout>())
            foreach(var scene in shelf.Children.OfType<RecentMediaScene>())
                _shelfSelections[scene.AutomationId]=scene.SelectedGameId;
        _library.Children.Clear();
        _recentScene=null;
        _consoleShelves.Clear();
        if (tags && catalog is not null) { ShowMetadataCatalog(catalog);restoreView(); return; }
        if (catalog is null || games.Count == 0)
        {
            _library.Add(new Label
            {
                Text = catalog is null ? "The local library is not open yet." : "No games on this device yet.",
                TextColor = Palette.Muted,
                HorizontalTextAlignment = TextAlignment.Start,
                HorizontalOptions = LayoutOptions.Start
            });
            return;
        }

        _library.Add(_libraryStartSpace);
        string Canonical(string id)=>aliases.TryGetValue(id,out var canonical)?canonical:id;
        var played = LibraryShelves.LastPlayed(games, RecentPlay.Ids.Select(Canonical).Distinct().ToArray(),RecentPlay.Id is {} last?Canonical(last):null);
        if(recentSelection is not null)recentSelection=Canonical(recentSelection);
        if(played.Count>0)
        {
            RecentMediaScene? recentScene=null;
            recentScene=new RecentMediaScene(catalog,played,g=>OpenDetailsAsync(g,recentScene),FocusArtwork,recentSelection);
            recentScene.SizeChanged+=(_,_)=>UpdateSceneBackdrops();
            _recentScene=recentScene;
            var heading=ConsoleHeading.Recent();SemanticProperties.SetDescription(heading,"Recent");
            _library.Add(new VerticalStackLayout {Spacing=Chrome.Dp(8),Children={heading,recentScene}});
        }
        foreach (var console in LibraryShelves.Consoles(games))
        {
            var shelf=Shelf(console.Heading,"Section-"+console.Heading,console.Games,catalog,recent:false);
            SetShelfPreview(shelf,_rowFadeTarget);_consoleShelves.Add(shelf);_library.Add(shelf);
        }
        _library.Add(_libraryEndSpace);
        UpdateCoverFlowViewport();
        restoreView();
    }

    Task OpenDetailsAsync(LibraryEntry game,VisualElement? selected)
    {
        ControllerNavigation.RememberSelection(this,selected);
        return Navigation.PushAsync(new GameDetailsPage(_state,game));
    }

    View Shelf(string heading, string automationId, IReadOnlyList<LibraryEntry> games, Catalog catalog, bool recent)
    {
        games=games.OrderBy(game=>game.Title,StringComparer.CurrentCultureIgnoreCase).ToArray();
        var block=new VerticalStackLayout {Spacing=Chrome.Dp(8)};
        if(games.Count==0)return block;
        block.Add(ConsoleHeading.Create(heading,games[0].SystemName,automationId));
        _shelfSelections.TryGetValue(automationId+"Flow",out var selected);
        RecentMediaScene? flow=null;
        flow=new RecentMediaScene(catalog,games,g=>OpenDetailsAsync(g,flow),FocusArtwork,selected,
            isRecent:false,state:_state,identity:automationId+"Flow");
        flow.SizeChanged+=(_,_)=>UpdateSceneBackdrops();
        block.Add(flow);
        block.Add(Chrome.Rule());
        return block;
    }

    static string Signature(Catalog? catalog, IReadOnlyList<LibraryEntry> games)
    {
        if (catalog is null)
            return "";
        var parts = new string[games.Count];
        for (var i = 0; i < games.Count; i++)
        {
            var game = games[i];
            // Artwork and save status refresh in place through ArtworkLoadQueue.
            // Rebuilding rows here discards their preloaded WebGL scenes.
            parts[i] = game.Id + ":" + game.SystemName + ":" + game.Title;
        }
        return string.Join("|", parts) + "#" + (RecentPlay.Id ?? "") + "#" + string.Join(",", RecentPlay.Ids);
    }

    View FeaturedCell(Catalog catalog,LibraryEntry game)
    {
        var activity=catalog.Activity(game.Id);
        var info=new VerticalStackLayout { Padding=new Thickness(14,10),Spacing=4,HeightRequest=88,BackgroundColor=LibraryPresentation.Panel };
        info.Add(new Label { Text="TIME PLAYED",FontSize=11,FontAttributes=FontAttributes.Bold,TextColor=Palette.Muted });
        info.Add(new Label { Text=$"{activity.Played.TotalHours:0.0} hours · "+LibraryText.SystemLabel(game.SystemName),FontSize=12,TextColor=Palette.Text,MaxLines=1 });
        var column=new VerticalStackLayout { Spacing=0,WidthRequest=CellWidth*2+14,Children={LibraryPresentation.Hero(game,true,catalog),info} };
        var host=new ConsoleFocusHost { LiftOnFocus=true,Inset=0,Child=column,AutomationId="Featured-"+game.Id,OnActivate=()=>Navigation.PushAsync(new GameDetailsPage(_state,game)) };
        host.FocusChanged=focused=>FocusArtwork(host,game,focused); return host;
    }

    View GameCell(Catalog catalog, LibraryEntry game, bool recent)
    {
        var column = new VerticalStackLayout
        {
            Spacing = Chrome.Dp(4),
            WidthRequest = CellWidth,
            HorizontalOptions = LayoutOptions.Start
        };
        column.Add(LibraryPresentation.Poster(game,CellWidth,CoverHeight,catalog));
        column.Spacing=0;
        string fileKey=catalog.GameFileHash(game.Id)??game.Id;
        column.Add(new GameAvailabilityStrip(game,catalog,_state,fileKey,CellWidth));
        var canPlay = LibraryText.CanPlay(game);
        var mark = recent ? "Recent" : "";
        var host = new ConsoleFocusHost
        {
            LiftOnFocus = true,
            AutomationId = mark + "Cover-" + LibraryText.SystemLabel(game.SystemName)+"-"+(catalog.GameFileHash(game.Id)??game.Id),
            Inset=0,
        };
        host.OnActivate=()=>OpenDetailsAsync(game,host);
        host.FocusChanged = focused => FocusArtwork(host, game, focused);
        host.Child = column;
        return host;
    }

    ConsoleFocusHost LibraryLink(string text, string automationId, Func<Task> action)
    {
        var link = new ConsoleFocusHost
        {
            AutomationId = automationId,
            Inset = Chrome.Dp(4),
            OnActivate = action
        };
        link.Child = new Label
        {
            Text = text,
            TextColor = Palette.Text,
            FontSize = _wide ? 11 : Chrome.Dp(12),
            HorizontalTextAlignment = TextAlignment.Start
        };
        return link;
    }

    View Header()
    {
        var brand = new Label
        {
            Text = "RetroHub",
            TextColor = Palette.Text,
            FontSize = _wide ? 22 : Chrome.Dp(20),
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Start
        };
        var settings = new ConsoleFocusHost
        {
            AutomationId = "SettingsButton",
            Inset = _wide?6:Chrome.Dp(6),
            OnActivate = EditFoldersAsync
        };
        settings.Child = new Label
        {
            Text = "Options",
            TextColor = Palette.Text,
            FontSize = _wide?16:Chrome.Dp(17),
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Start
        };
        var bar = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            }
        };
        var identity=new VerticalStackLayout { Spacing=4,Children={brand,_peers} };
        bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        bar.ColumnSpacing=_wide?14:Chrome.Dp(8);
        bar.Add(identity); bar.Add(LibraryHeader(true),1); bar.Add(settings,2);
        return bar;
    }

    View Tabs()
    {
        return new HorizontalStackLayout
        {
            Spacing = Chrome.Dp(_wide ? 16 : 12),
            Children =
            {
                Tab("Library", "TabLibrary", !_discover, () => _discover ? OpenSectionAsync(0) : _pageScroll.ScrollToAsync(0, 0, true)),
                Tab("Consoles", "TabConsoles", false, () => OpenSectionAsync(1)),
                Tab("Peers", "TabPeers", false, () => OpenSectionAsync(2)),
                Tab("Discover", "TabDiscover", _discover, () => _discover ? _pageScroll.ScrollToAsync(0, 0, true) : OpenSectionAsync(3)),
                Tab("Settings", "TabSettings", false, () => Navigation.PushAsync(new EmulatorSettingsPage(_state)))
            }
        };
    }

    ConsoleFocusHost Tab(string text, string automationId, bool selected, Func<Task> action)
    {
        var host = new ConsoleFocusHost
        {
            AutomationId = automationId,
            Inset = _wide?6:Chrome.Dp(6),
            OnActivate = action
        };
        host.Child = new Label
        {
            Text = text,
            TextColor = selected ? Palette.Text : Palette.Muted,
            FontSize = _wide ? 16 : Chrome.Dp(16),
            FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None,
            HorizontalTextAlignment = TextAlignment.Start
        };
        return host;
    }

    View LibraryHeader(bool compact=false)
    {
        var title = new Label
        {
            Text = "Library",
            TextColor = Palette.Text,
            FontSize = _wide ? 22 : Chrome.Dp(20),
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Start
        };
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto)
            },
            ColumnSpacing = Chrome.Dp(12)
        };
        title.IsVisible=!compact; row.Add(title);
        var add = TextAction("Add", "AddGame", AddFileAsync);
        var sync = TextAction("Sync", "SyncLibrary", SyncAsync);
        Grid.SetColumn(add, 1);
        Grid.SetColumn(sync, 2);
        row.Add(add);
        row.Add(sync);
        return row;
    }

    ConsoleFocusHost TextAction(string text, string automationId, Func<Task> action)
    {
        var host = new ConsoleFocusHost
        {
            AutomationId = automationId,
            Inset = _wide?6:Chrome.Dp(6),
            OnActivate = action
        };
        host.Child = new Label
        {
            Text = text,
            TextColor = Palette.Text,
            FontSize = _wide?16:Chrome.Dp(17),
            HorizontalTextAlignment = TextAlignment.Start
        };
        return host;
    }

    internal Task OpenOptionsAsync()=>EditFoldersAsync();
    async Task EditFoldersAsync()
    {
        await FolderSettings.ShowAsync(this, _state);
        try
        {
            await _state.EnsureAsync();
            Show();
        }
        catch (Exception ex)
        {
            _notice.Text = ex.Message;
            _notice.IsVisible = true;
        }
    }

    LibraryEntry Fresh(LibraryEntry game)
    {
        var catalog = _state.Catalog;
        if (catalog is null)
            return game;
        foreach (var entry in catalog.Library())
        {
            if (entry.Id == game.Id)
                return entry;
        }
        return game;
    }

    async Task PlayAsync(LibraryEntry game)
    {
        var current = Fresh(game);
        if (!LibraryText.CanPlay(current))
            return;
        await Navigation.PushAsync(new EmulatorPage(_state, current));
    }

    async Task AddFileAsync()
    {
        try
        {
            await _state.EnsureAsync();
            var picked = await FilePicker.Default.PickAsync();
            if (picked is null || _state.Files is null || _state.Catalog is null)
                return;
            var roots = SystemFolders.GameRoots();
            if (FolderLibrary.FolderSystem(picked.FullPath, roots) is not null)
            {
                await _state.ScanLibraryAsync([picked.FullPath]);
            }
            else
            {
                await using var stream = await picked.OpenReadAsync();
                var hash = _state.Files.Import(stream);
                var system = EmulatorChoice.SystemForFile(picked.FileName);
                _state.Catalog.AddLocalGame(Path.GetFileNameWithoutExtension(picked.FileName), system, hash, _state.Files.Length(hash));
                await _state.ScanLibraryAsync();
            }
            _librarySignature = null;
            Show();
        }
        catch (Exception ex)
        {
            _notice.Text = ex.Message;
            _notice.IsVisible = true;
        }
    }

    async Task RemoveAsync(LibraryEntry game)
    {
        try
        {
            await _state.EnsureAsync();
            if (_state.Catalog is null)
                return;
            if (!await ConfirmRemoveAsync())
                return;
            _state.Catalog.RemoveGame(game.Id);
            RecentPlay.Forget(game.Id);
            _librarySignature = null;
            Show();
        }
        catch (Exception ex)
        {
            _notice.Text = ex.Message;
            _notice.IsVisible = true;
        }
    }

    async Task<bool> ConfirmRemoveAsync()
    {
        var services = Handler?.MauiContext?.Services;
        if (services?.GetService<IDialogService>() is DefaultDialogService dialog)
        {
            dialog.WithPage(this);
            var content = new VerticalStackLayout
            {
                BackgroundColor = Palette.Background,
                Padding = Chrome.Thick(16, 8, 16, 12),
                Children =
                {
                    new Label
                    {
                        Text = "The file stays on disk.",
                        TextColor = Palette.Muted,
                        FontSize = Chrome.Dp(13),
                        HorizontalTextAlignment = TextAlignment.Start
                    }
                }
            };
            var pending = dialog.DisplayViewAsync("Remove this game from the library?", content, "Remove", "Cancel");
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), ControllerNavigation.SyncVisible);
            try
            {
                return await pending;
            }
            finally
            {
                ControllerNavigation.SyncVisible();
            }
        }

        return await DisplayAlertAsync("Remove this game from the library?", "The file stays on disk.", "Remove", "Cancel");
    }

    async Task ImportSaveAsync(LibraryEntry game)
    {
        try
        {
            await _state.EnsureAsync();
            var picked = await FilePicker.Default.PickAsync();
            if (picked is null || _state.Files is null || _state.Catalog is null || _state.Node is null)
                return;
            await using var stream = await picked.OpenReadAsync();
            var hash = _state.Files.Import(stream);
            _state.Catalog.NoteFile(hash, _state.Files.Length(hash));
            var parent = _state.Catalog.SingleTip(game.Id);
            _state.Catalog.AddSnapshot(
                Guid.NewGuid().ToString("N"),
                game.Id,
                hash,
                _state.Credentials.LocalDeviceId,
                parent,
                DateTimeOffset.UtcNow);
            _librarySignature = null;
            Show();
        }
        catch (Exception ex)
        {
            _notice.Text = ex.Message;
            _notice.IsVisible = true;
        }
    }

    async Task SyncAsync()
    {
        string? failure = null;
        try
        {
            await _state.EnsureAsync();
            await _state.SyncAllAsync();
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }
        _librarySignature = null;
        Show();
        if (failure is not null)
        {
            _notice.Text = failure;
            _notice.IsVisible = true;
        }
    }
}
