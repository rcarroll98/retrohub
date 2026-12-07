using RetroHub.Sync;
using UraniumUI.Dialogs;

namespace RetroHub.App;

public class HomePage : ContentPage, ISpatialFocus
{
    internal const string SortByPlayFrequency = "sortConsolesByPlayFrequency";
    internal const string SortGamesByPlayFrequency = "sortGamesByPlayFrequency";
    internal const string DeviceSystemsOnly = "libraryDeviceSystemsOnly";
    readonly AppState _state;
    readonly bool _wide;
    readonly ContentView _continueSlot = new();
    readonly VerticalStackLayout _library = new() { Spacing = Chrome.Dp(22) };
    readonly List<VisualElement> _consoleShelves=[];
    readonly Dictionary<string,string> _shelfSelections=[];
    IReadOnlyDictionary<string, IReadOnlyList<LibraryGameVersion>> _gameVersions =
        new Dictionary<string, IReadOnlyList<LibraryGameVersion>>();
    RecentMediaScene? _recentScene;
    readonly BoxView _libraryStartSpace=new() {Color=Colors.Transparent,InputTransparent=true};
    bool _recentFocused=true;
    double _rowFadeTarget=1;
    readonly BoxView _libraryEndSpace = new() { Color=Colors.Transparent,InputTransparent=true };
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
    readonly Entry _metadataSearch = Chrome.Input("Search titles or describe a game");
    bool _browseCatalog;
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
        filters.Add(TextAction("Add game", "AddGame", AddFileAsync));
        filters.Add(TextAction("Sync", "SyncLibrary", SyncAsync));
        filters.IsVisible = false;
        var tools = new Grid { ColumnSpacing = Chrome.Dp(12), ColumnDefinitions =
            { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Auto) } };
        tools.Add(Chrome.Field(_metadataSearch));
        var filtersAction = TextAction("Filters", "DiscoverFilters", () =>
        {
            UnfocusInput(_metadataSearch);
            filters.IsVisible = !filters.IsVisible;
            ControllerNavigation.SyncVisible();
            return Task.CompletedTask;
        });
        var catalogAction = TextAction("Browse catalog", "DiscoverCatalog", () => Task.CompletedTask);
        catalogAction.OnActivate = () =>
        {
            _browseCatalog = !_browseCatalog;
            if (catalogAction.Child is Label label) label.Text = _browseCatalog ? "Show feed" : "Browse catalog";
            Changed();
            return Task.CompletedTask;
        };
        tools.Add(filtersAction, 1);
        tools.Add(catalogAction, 2);
        return new VerticalStackLayout { Spacing = Chrome.Dp(8), Children = { tools, filters } };
    }

    void ShowMetadataCatalog(Catalog catalog, IReadOnlyList<LibraryEntry> games, IReadOnlyList<DiscoverFeedRow> feed,
        (IReadOnlyList<MetadataCard> Games, long Total) page, bool showCatalog, IReadOnlySet<string>? systems)
    {
        var links = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        if (feed.Count > 0) ShowDiscoverFeed(catalog, games, feed, links);
        if (!showCatalog)
        {
            if (systems is { Count: 0 }) _library.Add(new Label { Text = "Add a game on this device to see its system here.", TextColor = Palette.Muted });
            ShowCuratedCollections(catalog, links, systems);
            _library.Add(links);
            return;
        }
        if (page.Games.Count == 0)
        {
            if (feed.Count == 0)
                _library.Add(new Label { Text = "No matching games", TextColor = Palette.Muted });
            if (links.Children.Count > 0) _library.Add(links);
            return;
        }
        var owned = games.ToDictionary(g => g.Id);
        var results = page.Games.Select(card => !card.Discovery && owned.TryGetValue(card.Id, out var game) ? game :
            new LibraryEntry(card.Id, card.Title, card.System, false, "Discovery metadata", false)).ToArray();
        string title = page.Total == 1 ? "1 matching game" : $"{page.Total:N0} matching games";
        AddDiscoverShelf(catalog, title, "Discover-CatalogResults", results,
            game => owned.TryGetValue(game.Id, out var copy) ? OpenDetailsAsync(copy, null) :
                Navigation.PushAsync(new DiscoveryDetailsPage(_state, game.Id)), page.Games.All(card => !card.Discovery));
        if (links.Children.Count > 0) _library.Add(links);
        if (page.Total <= 24) return;
        var controls = new HorizontalStackLayout { Spacing = Chrome.Dp(12) };
        if (_metadataPage > 0) controls.Add(LibraryLink("Previous page", "DiscoverPrevious", () => ChangeCatalogPage(-1)));
        if (((long)_metadataPage + 1) * 24 < page.Total) controls.Add(LibraryLink("Next page", "DiscoverNext", () => ChangeCatalogPage(1)));
        _library.Add(controls);
    }

    Task ChangeCatalogPage(int direction)
    {
        _metadataPage += direction;
        _librarySignature = null;
        return ShowAsync();
    }

    void ShowDiscoverFeed(Catalog catalog, IReadOnlyList<LibraryEntry> library, IReadOnlyList<DiscoverFeedRow> feed, Layout links)
    {
        var installed = library.Where(game => game.Local).ToLookup(game => OfflineWikipediaTitles.TextKey(game.Title));
        foreach (var shelf in feed)
        {
            var cards = shelf.Cards.ToDictionary(item => item.Game.Id);
            var entries = shelf.Cards.Select(item => new LibraryEntry(item.Game.Id, item.Series ?? item.Game.Title,
                item.Game.Platforms, false, "Discovery", false)).ToArray();
            if (entries.Length > 0) AddDiscoverShelf(catalog, shelf.Title, "Feed-" + shelf.Title, entries, game =>
            {
                var card = cards[game.Id];
                if (card.Series is { } series) return Navigation.PushAsync(new CollectionBrowserPage(_state, "series", series));
                var local = installed[OfflineWikipediaTitles.TextKey(card.Game.Title)].FirstOrDefault(entry =>
                    EmulatorChoice.CatalogIncludesPlatform(card.Game.Platforms, entry.SystemName));
                return local is not null ? OpenDetailsAsync(local, null) :
                    Navigation.PushAsync(new DiscoveryDetailsPage(_state, game.Id));
            });
            if (shelf.Tag is { } tag)
                links.Add(LibraryLink("Browse " + tag, "FeedTag-" + tag, () =>
                {
                    if (!_metadataTag.Items.Contains(tag)) _metadataTag.Items.Add(tag);
                    _metadataSearch.Text = "";
                    _metadataTag.SelectedItem = tag;
                    return Task.CompletedTask;
                }));
        }
    }

    void ShowCuratedCollections(Catalog catalog, Layout links, IReadOnlySet<string>? systems)
    {
        foreach (var collection in catalog.FeaturedCollections(systems: systems).Take(2))
        {
            var entries = catalog.GeneratedCollectionGames(collection.Id, supportedOnly: true, systems: systems).Take(10)
                .Select(game => new LibraryEntry(game.Id, game.Title, game.Platforms, false, "Discovery", false)).ToArray();
            if (entries.Length == 0) continue;
            AddDiscoverShelf(catalog, collection.Name, "Collection-" + collection.Id, entries,
                game => Navigation.PushAsync(new DiscoveryDetailsPage(_state, game.Id, collection.Id)));
            links.Add(LibraryLink($"View {collection.Name}", "OpenCollection-" + collection.Id,
                () => Navigation.PushAsync(new CollectionBrowserPage(_state, "generated", collection.Id))));
        }
        links.Add(LibraryLink("Browse all series", "BrowseAllSeries", () => Navigation.PushAsync(new CollectionBrowserPage(_state, "series"))));
        links.Add(LibraryLink("AI collections", "AllAiCollections", () => Navigation.PushAsync(new CollectionBrowserPage(_state, "generated"))));
    }

    internal bool IsDiscover => _discover;
    internal bool IsDiscoverScroll(ScrollView scroll) => _discover && ReferenceEquals(scroll, _pageScroll);
    internal bool IsFirstDiscoverShelf(VisualElement scene) => _consoleShelves.Count > 0 && ReferenceEquals(scene.Parent, _consoleShelves[0]);

    internal void UnfocusInput(VisualElement input)
    {
#if ANDROID
        if (_discover && FocusDiscoverRoot() is { } root && input is Entry && Platform.CurrentActivity?.Window is { } window)
            AndroidX.Core.View.WindowCompat.GetInsetsController(window, root)?.Hide(AndroidX.Core.View.WindowInsetsCompat.Type.Ime());
#endif
        input.Unfocus();
    }

#if ANDROID
    Android.Views.ViewGroup? FocusDiscoverRoot()
    {
        if (Content.Handler?.PlatformView is not Android.Views.ViewGroup root)
            return null;
        // Keep native Android focus on the page while the D-pad owns the highlight.
        // Clearing the only editable view can otherwise send native focus back to Search.
        root.FocusableInTouchMode = true;
        root.DescendantFocusability = Android.Views.DescendantFocusability.BeforeDescendants;
        return root.RequestFocus() ? root : null;
    }
#endif

    void AddDiscoverShelf(Catalog catalog, string title, string id, IReadOnlyList<LibraryEntry> games,
        Func<LibraryEntry, Task> open, bool showAvailability = false)
    {
        var block = new VerticalStackLayout { Spacing = Chrome.Dp(8) };
        block.Add(ConsoleHeading.ShelfTitle(title, id));
        var sceneId = id + "Flow";
        RecentMediaScene? flow = null;
        flow = new RecentMediaScene(catalog, games, game =>
        {
            ControllerNavigation.RememberSelection(this, flow);
            return open(game);
        }, FocusArtwork, _shelfSelections.GetValueOrDefault(sceneId), isRecent: false,
            state: showAvailability ? _state : null, identity: sceneId, prefersInitialFocus: _consoleShelves.Count == 0);
        flow.SizeChanged += (_, _) => UpdateSceneBackdrops();
        block.Add(flow);
        block.Add(Chrome.Rule());
        _consoleShelves.Add(block);
        _library.Add(block);
    }


    readonly Grid _artGlow = new() { BackgroundColor = Colors.Transparent, InputTransparent = true, Opacity = 0 };
    readonly Image _windowsBackdrop=new() {Aspect=Aspect.Fill,InputTransparent=true};
    double _windowsGlowOpacity;
    string? _windowsBackdropKey,_windowsBackdropData;
    bool UsesWindowsBackdrop=>OperatingSystem.IsWindows();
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
        _libraryStartSpace.HeightRequest=Math.Max(0,_pageScroll.Height*.25);
        if(_pageScroll.Height>100 && _recentScene is {} recent)
            {
                recent.HeightRequest=Math.Max(220,_pageScroll.Height*.66);
                recent.Margin=Thickness.Zero;
            }
        foreach(var shelf in _consoleShelves.OfType<Layout>())
            foreach(var scene in shelf.Children.OfType<RecentMediaScene>())
                // Discover's search stays above the row. Leave room for the
                // selected game's caption and the shared footer on handhelds.
                scene.HeightRequest=Math.Max(220,_pageScroll.Height*(_discover ? .52 : .66));
        UpdateConsolePreview();
        UpdateSceneBackdrops();
    }
    void UpdateSceneBackdrops()
    {
        if(!UsesWindowsBackdrop||_artGlow.Width<=0||_artGlow.Height<=0)return;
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

    internal Task SwitchLibraryViewAsync(int direction)
    {
        if (direction == 0 || _discover == (direction > 0))
            return Task.CompletedTask;
        return OpenSectionAsync(direction > 0 ? 3 : 0, direction);
    }

    internal async Task OpenSectionAsync(int section, int slideDirection = 0)
    {
        if (Navigation.NavigationStack.FirstOrDefault() is HomePage root && !ReferenceEquals(root, this))
        {
            await root.OpenSectionAsync(section, slideDirection);
            return;
        }
        if (_changingSection || Navigation.ModalStack.Count != 0) return;
        _changingSection = true;
        ScrollView? slide = null;
        try
        {
            var current = Navigation.NavigationStack.LastOrDefault();
            Page target = section switch
            {
                0 => this,
                1 => _consoleSection ??= new ConsolesPage(_state),
                2 => _peerSection ??= new PeersPage(_state),
                _ => _discoverSection ??= new HomePage(_state, discover: true)
            };
            if (ReferenceEquals(current, target)) return;
            if (slideDirection != 0 && current is HomePage from && target is HomePage to)
            {
                slide = to._pageScroll;
                slide.TranslationX = Math.Sign(slideDirection) * Math.Min(Chrome.Dp(200), from.Width * .22);
                slide.Opacity = .35;
            }
            if (section == 0) await Navigation.PopToRootAsync(false);
            else if (ReferenceEquals(current, Navigation.NavigationStack.FirstOrDefault()))
                await Navigation.PushAsync(target, false);
            else if (current is ConsolesPage or PeersPage || current is HomePage { _discover: true })
            {
                Navigation.InsertPageBefore(target, current);
                await Navigation.PopAsync(false);
            }
            ControllerNavigation.SyncVisible();
            if (slide is not null)
                await Task.WhenAll(slide.TranslateToAsync(0, 0, 240, Easing.CubicOut),
                    slide.FadeToAsync(1, 210, Easing.CubicOut));
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Section navigation: " + ex.Message); }
        finally
        {
            if (slide is not null)
            {
                slide.TranslationX = 0;
                slide.Opacity = 1;
            }
            _changingSection = false;
        }
    }

    View LibraryViewHint()
    {
        var hint = new HorizontalStackLayout { Spacing = Chrome.Dp(12),
            HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.End, Margin = Chrome.Thick(18, 18) };
        hint.Add(ViewLabel("LB · Library", "LibraryViewShortcut", -1));
        hint.Add(ViewLabel("Discover · RB", "DiscoverViewShortcut", 1));
        var options = Text("SELECT · Options", "OptionsShortcutHint", Colors.White);
        var optionsTap = new TapGestureRecognizer();
        optionsTap.Tapped += (_, _) => ControllerNavigation.ToggleAppOptions();
        options.GestureRecognizers.Add(optionsTap);
        hint.Add(options);
        return hint;

        Label ViewLabel(string text, string id, int direction)
        {
            bool current = _discover == (direction > 0);
            var label = Text(text, id, current ? Colors.White : Palette.Muted);
            if (current)
            {
                label.FontAttributes = FontAttributes.Bold;
                label.InputTransparent = true;
                SemanticProperties.SetDescription(label, (_discover ? "Discover" : "Library") + ", current view");
            }
            else
            {
                var tap = new TapGestureRecognizer();
                tap.Tapped += async (_, _) => await SwitchLibraryViewAsync(direction);
                label.GestureRecognizers.Add(tap);
            }
            return label;
        }

        Label Text(string text, string id, Color color) => new() { Text = text, AutomationId = id,
            TextColor = color, FontSize = _wide ? 15 : Chrome.Dp(14),
            Shadow = new Shadow { Brush = Brush.White, Radius = 12, Opacity = .6f, Offset = new Point(0, 0) } };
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
#if ANDROID
        SafeAreaEdges = SafeAreaEdges.None;
        _pageScroll.SafeAreaEdges = SafeAreaEdges.None;
#endif
        NavigationPage.SetHasNavigationBar(this, false);

        _library.Padding = Chrome.Thick(0, 4, 0, 0);
        var root = new VerticalStackLayout
        {
            Padding=Chrome.Thick(18,12),
            Spacing=_wide?16:Chrome.Dp(14)
        };
        if (_discover) root.Add(BuildMetadataControls());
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
#if ANDROID
        shell.SafeAreaEdges = SafeAreaEdges.None;
#endif
        shell.Add(_artGlow);
        shell.Add(_pageScroll);
        shell.Add(LibraryViewHint());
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
#if ANDROID
        if (_discover) shell.Loaded += (_, _) => FocusDiscoverRoot();
#endif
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
        bool sortConsoles = !_discover && Preferences.Get(SortByPlayFrequency, false);
        bool sortGames = !_discover && Preferences.Get(SortGamesByPlayFrequency, false);
        bool onlyDeviceSystems = Preferences.Get(DeviceSystemsOnly, false);
        var playedNewestFirst = RecentPlay.Ids;
        bool showFeed = _discover && !_browseCatalog && _metadataPage == 0 && _metadataTag.SelectedIndex <= 0 && _metadataScope.SelectedIndex is 0 or 3;
        string feedQuery = _metadataSearch.Text?.Trim() ?? "";
        string scope = _metadataScope.SelectedIndex switch { 1 => "library", 2 => "local", 3 => "discovery", _ => "all" };
        string tag = _metadataTag.SelectedIndex > 0 ? _metadataTag.SelectedItem as string ?? "" : "";
        bool popular = _metadataSort.SelectedIndex == 1;
        int pageIndex = _metadataPage;
        bool showCatalog = _discover && (_browseCatalog || feedQuery.Length > 0 || tag.Length > 0 || popular || scope is "local" or "library");
        try
        {
        var snapshot=await Task.Run(()=>
        {
            var library = catalog?.BrowseLibrary(playedNewestFirst);
            var games = library?.Games ?? Array.Empty<LibraryEntry>();
            var systems = onlyDeviceSystems ? LibraryShelves.DeviceSystems(games) : null;
            if (systems is not null)
                games = games.Where(game => systems.Contains(ConsoleFolders.SystemFromName(game.SystemName) ?? game.SystemName.Trim().ToLowerInvariant())).ToArray();
            var aliases = library?.Aliases ?? new Dictionary<string, string>();
            var counts = sortConsoles || sortGames ? catalog?.PlaySessionCounts(aliases) : null;
            var shelves = _discover ? Array.Empty<LibraryShelves.Shelf>() : LibraryShelves.Consoles(games, sortConsoles ? counts : null)
                .Select(shelf => shelf with { Games = LibraryShelves.OrderGames(shelf.Games, sortGames ? counts : null) })
                .ToArray();
            var feed = showFeed && catalog is not null
                ? catalog.DiscoverFeed(LibraryShelves.LastPlayed(games,
                    playedNewestFirst.Select(id => aliases.GetValueOrDefault(id, id)).Distinct().ToArray(), null), feedQuery, systems)
                : Array.Empty<DiscoverFeedRow>();
            var page = showCatalog && catalog is not null
                ? catalog.BrowseMetadataPage(scope, tag, feedQuery, popular, pageIndex, supportedOnly: true, libraryAliases: aliases, systems: systems)
                : ((IReadOnlyList<MetadataCard>)Array.Empty<MetadataCard>(), 0L);
            return (Games:games,Aliases:aliases,Shelves:shelves,Versions:library?.Versions,Feed:feed,Page:page,Systems:systems);
        });
        if(version!=_showRevision||!ReferenceEquals(catalog,_state.Catalog))return;
        _gameVersions = snapshot.Versions ?? new Dictionary<string, IReadOnlyList<LibraryGameVersion>>();
        ShowLibrary(catalog,snapshot.Games,snapshot.Aliases,snapshot.Shelves,snapshot.Feed,snapshot.Page,showCatalog,snapshot.Systems);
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

    void ShowLibrary(Catalog? catalog, IReadOnlyList<LibraryEntry> games,IReadOnlyDictionary<string,string> aliases,
        IReadOnlyList<LibraryShelves.Shelf> shelves,IReadOnlyList<DiscoverFeedRow> feed,(IReadOnlyList<MetadataCard> Games,long Total) page,bool showCatalog,IReadOnlySet<string>? systems)
    {
        bool tags = _discover;
        var signature = Signature(catalog, games) + "#tags=" + tags + "#" + (tags ? catalog?.MetadataValue("revision") + _metadataScope.SelectedIndex + ":" + _metadataTag.SelectedIndex + ":" + _metadataSort.SelectedIndex + ":" + _metadataSearch.Text + ":" + _metadataPage + ":" + _browseCatalog : "");
        if (systems is not null) signature += "#deviceSystems=" + string.Join('|', systems.Order());
        if (!tags) signature += "#" + string.Join('|', shelves.Select(shelf =>
            shelf.Heading + ":" + string.Join(',', shelf.Games.Select(game => game.Id)))) +
            "#wrap=" + Preferences.Get(RecentMediaScene.ShrinkWrapPreference, false);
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
        var restoreView=ControllerNavigation.PreserveView(this, preferCoverFlow: tags && _consoleShelves.Count == 0);
        _librarySignature = signature;
        string? recentSelection=_recentScene?.SelectedGameId;
        foreach(var shelf in _consoleShelves.OfType<Layout>())
            foreach(var scene in shelf.Children.OfType<RecentMediaScene>())
                _shelfSelections[scene.AutomationId]=aliases.GetValueOrDefault(scene.SelectedGameId, scene.SelectedGameId);
        _library.Children.Clear();
        _recentScene=null;
        _consoleShelves.Clear();
        if (tags && catalog is not null)
        {
            ShowMetadataCatalog(catalog, games, feed, page, showCatalog, systems);
            _library.Add(_libraryEndSpace);
            UpdateCoverFlowViewport();
            restoreView();
            return;
        }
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

        if (!OperatingSystem.IsAndroid() && !OperatingSystem.IsWindows())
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
        foreach (var console in shelves)
        {
            var shelf=Shelf(console.Heading,"Section-"+console.Heading,console.Games,catalog);
            SetShelfPreview(shelf,_rowFadeTarget);_consoleShelves.Add(shelf);_library.Add(shelf);
        }
        _library.Add(_libraryEndSpace);
        UpdateCoverFlowViewport();
        restoreView();
    }

    Task OpenDetailsAsync(LibraryEntry game,VisualElement? selected)
    {
        ControllerNavigation.RememberSelection(this,selected);
        return Navigation.PushAsync(new GameDetailsPage(_state,game,_gameVersions.GetValueOrDefault(game.Id)));
    }

    View Shelf(string heading, string automationId, IReadOnlyList<LibraryEntry> games, Catalog catalog)
    {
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
