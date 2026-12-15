using Microsoft.Maui.Layouts;
using RetroHub.Sync;
#if MACCATALYST
using Foundation;
using UIKit;
#endif

namespace RetroHub.App;

static class FolderSettings
{
    public static async Task ShowAsync(Page page, AppState state)
    {
        try
        {
            await state.EnsureAsync();
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Options", ex.Message, "Close");
            return;
        }
        if (page.Navigation is null)
        {
            await page.DisplayAlertAsync("Options", "The settings dialog is not available.", "Close");
            return;
        }
        using var cancel = new CancellationTokenSource();
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var form = Build(page, state, cancel.Token, out var save);
        Func<Task>? destination=null;
        var shown = false;
        var modal = new OptionsSheet(form,state,() => closed.TrySetResult(),action=>{destination=action;closed.TrySetResult();});
        modal.Disappearing += (_, _) =>
        {
            if (shown)
                closed.TrySetResult();
        };
        try
        {
            // Keep options in the activity's main navigation window so Android
            // controller key/motion events use the same input route as Library.
            await page.Navigation.PushAsync(modal,false);
            shown = true;
            page.Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), ControllerNavigation.SyncVisible);
            await closed.Task;
        }
        finally
        {
            cancel.Cancel();
            try
            {
                await save();
            }
            catch (Exception)
            {
            }
            try
            {
                if (page.Navigation.NavigationStack.LastOrDefault() == modal)
                    await page.Navigation.PopAsync(false);
            }
            catch (Exception)
            {
            }
            ControllerNavigation.SyncVisible();
        }
        if(destination is not null) await destination();
    }

    static VerticalStackLayout Build(Page page, AppState state, CancellationToken cancel, out Func<Task> save)
    {
        var games = state.Catalog?.Library() ?? (IReadOnlyList<LibraryEntry>)Array.Empty<LibraryEntry>();
        var user = Account("ScreenScraper username", "ScreenScraperUser", false);
        var password = Account("ScreenScraper password", "ScreenScraperPassword", true);
        var developer = Account("ScreenScraper developer id", "ScreenScraperDeveloperId", false);
        var developerPassword = Account("ScreenScraper developer password", "ScreenScraperDeveloperPassword", true);
        user.Text = state.Credentials.ScreenScraperUser;
        password.Text = state.Credentials.ScreenScraperPassword;
        developer.Text = state.Credentials.ScreenScraperDeveloperId;
        developerPassword.Text = state.Credentials.ScreenScraperDeveloperPassword;

        var choice = Note("Choice: All");
        choice.AutomationId = "ScrapeChoice";
        var scope = ScreenScrapeScope.All;
        var all = ScopeButton("All", "ScrapeAll");
        var oneSystem = ScopeButton("One system", "ScrapeSystem");
        var oneTitle = ScopeButton("One title", "ScrapeTitle");
        all.Clicked += (_, _) =>
        {
            scope = ScreenScrapeScope.All;
            choice.Text = "Choice: All";
        };
        oneSystem.Clicked += (_, _) =>
        {
            scope = ScreenScrapeScope.System;
            choice.Text = "Choice: one system";
        };
        oneTitle.Clicked += (_, _) =>
        {
            scope = ScreenScrapeScope.Title;
            choice.Text = "Choice: one title";
        };

        var systemHeadings = new List<string>();
        var titleIds = new List<string>();
        var systemPicker = LibraryPicker("ScrapeSystemPicker", "System");
        var titlePicker = LibraryPicker("ScrapeTitlePicker", "Title");
        foreach (var shelf in LibraryShelves.Consoles(games))
        {
            systemHeadings.Add(shelf.Heading);
            systemPicker.Items.Add(shelf.Heading);
            foreach (var game in shelf.Games)
            {
                titleIds.Add(game.Id);
                titlePicker.Items.Add(TitleLine(game));
            }
        }
        SelectFirst(systemPicker, "No games in the library");
        SelectFirst(titlePicker, "No games in the library");

        var status = Note("");
        status.AutomationId = "ScrapeStatus";
        var gate = new SemaphoreSlim(1, 1);
        var busy = false;

        async Task SaveAsync()
        {
            await gate.WaitAsync();
            try
            {
                await state.Credentials.SaveScreenScraperAsync(
                    user.Text ?? "",
                    password.Text ?? "",
                    developer.Text ?? "",
                    developerPassword.Text ?? "");
            }
            finally
            {
                gate.Release();
            }
        }

        save = SaveAsync;

        void Line(string text)
        {
            if (cancel.IsCancellationRequested)
                return;
            try
            {
                page.Dispatcher.Dispatch(() =>
                {
                    if (!cancel.IsCancellationRequested)
                        status.Text = text;
                });
            }
            catch (Exception)
            {
            }
        }

        string? SelectedSystem()
        {
            var index = systemPicker.SelectedIndex;
            return index >= 0 && index < systemHeadings.Count ? systemHeadings[index] : null;
        }

        string? SelectedGame()
        {
            var index = titlePicker.SelectedIndex;
            return index >= 0 && index < titleIds.Count ? titleIds[index] : null;
        }

        ScreenScraperCredentials Read() => new(
            user.Text ?? "",
            password.Text ?? "",
            developer.Text ?? "",
            developerPassword.Text ?? "");

        async Task RunAsync()
        {
            if (busy)
                return;
            busy = true;
            try
            {
                var credentials = Read();
                var scopeNow = scope;
                var systemNow = SelectedSystem();
                var gameNow = SelectedGame();
                try
                {
                    await gate.WaitAsync(cancel);
                    try
                    {
                        await state.Credentials.SaveScreenScraperAsync(
                            credentials.UserName,
                            credentials.Password,
                            credentials.DeveloperId,
                            credentials.DeveloperPassword);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    status.Text = "Could not store the ScreenScraper credentials.";
                    return;
                }
                var blocked = ScreenScraper.RequiredCredentials(credentials);
                if (blocked is not null)
                {
                    status.Text = blocked;
                    return;
                }
                if (scopeNow == ScreenScrapeScope.System && systemNow is null)
                {
                    status.Text = "Choose a system from the library.";
                    return;
                }
                if (scopeNow == ScreenScrapeScope.Title && gameNow is null)
                {
                    status.Text = "Choose a title from the library.";
                    return;
                }
                status.Text = "Scraping the library.";
                try
                {
                    await state.ScanLibraryAsync();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    status.Text = ex.Message;
                    return;
                }
                var library = state.Catalog?.Library() ?? (IReadOnlyList<LibraryEntry>)Array.Empty<LibraryEntry>();
                var chosen = ScreenScraper.Choose(library, scopeNow, systemNow, gameNow);
                if (chosen.Count == 0)
                {
                    status.Text = scopeNow switch
                    {
                        ScreenScrapeScope.System => "That system has no games in the library.",
                        ScreenScrapeScope.Title => "That title is not in the library.",
                        _ => "No games in the library to scrape."
                    };
                    return;
                }
                var sentence = await ScreenScraperClient.ScrapeAsync(
                    chosen,
                    credentials,
                    Path.Combine(FileSystem.Current.AppDataDirectory, "covers"),
                    cancel,
                    Line);
                Line(sentence);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                status.Text = "ScreenScraper could not be reached.";
            }
            finally
            {
                busy = false;
            }
        }

        var scrape = Chrome.Primary(new Button { Text = "Scrape", AutomationId = "ScrapeButton" });
        scrape.Clicked += async (_, _) => await RunAsync();

        var stack = new VerticalStackLayout
        {
            Spacing = Chrome.Dp(14),
            Padding = Chrome.Thick(16, 8, 16, 12),
            BackgroundColor = Palette.Background,
            HorizontalOptions = LayoutOptions.Fill
        };
        var sections=new VerticalStackLayout();
        var artwork=ArtworkSettings.Build(state,cancel); artwork.AutomationId="OptionsArtwork";
        var metadata=MetadataSettings.Build(state,cancel); metadata.AutomationId="OptionsMetadata";
        sections.Add(artwork); sections.Add(metadata);
        stack.AutomationId="OptionsScreenScraper"; sections.Add(stack);
        stack.Add(Caption("ScreenScraper"));
        stack.Add(Note("Box art is requested for games already in the library. ScreenScraper requires a developer id and developer password before any request. Username and password are sent with that request when they are filled in."));
        stack.Add(Field("ScreenScraper username", user));
        stack.Add(Field("ScreenScraper password", password));
        stack.Add(Field("ScreenScraper developer id", developer));
        stack.Add(Field("ScreenScraper developer password", developerPassword));
        stack.Add(Caption("Scrape"));
        var scopes = new FlexLayout
        {
            Direction = FlexDirection.Row,
            Wrap = FlexWrap.Wrap,
            AlignItems = FlexAlignItems.Center,
            JustifyContent = FlexJustify.Start,
            HorizontalOptions = LayoutOptions.Fill
        };
        foreach (var scopeButton in new[] { all, oneSystem, oneTitle })
        {
            scopeButton.Margin = new Thickness(0, 0, Chrome.Dp(8), Chrome.Dp(8));
            scopes.Add(scopeButton);
        }
        stack.Add(scopes);
        stack.Add(choice);
        stack.Add(Note("Confirm cycles the focused system or title."));
        stack.Add(Field("System", Chrome.Field(systemPicker)));
        stack.Add(Field("Title", Chrome.Field(titlePicker)));
        stack.Add(scrape);
        stack.Add(status);
        stack=new VerticalStackLayout { Spacing=Chrome.Dp(14),Padding=Chrome.Thick(16,8,16,12),AutomationId="OptionsFolders" };
        sections.Add(stack);
        stack.Add(Note("PS2 and Xbox BIOS files sync automatically with paired devices. Choose your BIOS folder on one device; devices without a selected BIOS folder use the synced copy. Existing BIOS folders are kept. Xbox hard drives and EEPROMs do not transfer."));
        stack.Add(Note(state.BiosSyncText));
        var folderStatus = Note("");
        foreach (var system in SystemFolders.All)
        {
            var chosen = system;
            var path = Note(SystemFolders.Line(chosen));
            path.LineBreakMode = LineBreakMode.CharacterWrap;
            var button = Chrome.Plain(new Button { Text = "Choose folder" });
            button.Clicked += async (_, _) =>
            {
                  button.IsEnabled = false;
                try
                {
                    var error = await SystemFolders.PickAsync(chosen);
                    path.Text = SystemFolders.Line(chosen);
                    folderStatus.Text = error ?? "";
                      if (error is null)
                      {
                          folderStatus.Text = "Folder saved. Indexing games for your shared library…";
                          await state.ScanLibraryAsync();
                          await state.SyncAllAsync();
                          folderStatus.Text = chosen is LibrarySystem.PlayStation2Bios or LibrarySystem.XboxBios
                              ? state.BiosSyncText : "Folder saved in the database. Games are shared with paired devices.";
                      }
                }
                catch (Exception ex)
                {
                    folderStatus.Text = ex.Message;
                }
                  finally { button.IsEnabled = true; }
            };
            stack.Add(new VerticalStackLayout
            {
                Spacing = Chrome.Dp(4),
                HorizontalOptions = LayoutOptions.Fill,
                Children =
                {
                    Caption(SystemFolders.Name(chosen)),
                    path,
                    button
                }
            });
            stack.Add(Chrome.Rule());
        }
        stack.Add(folderStatus);
        return sections;
    }

    static Entry Account(string placeholder, string automationId, bool secret)
    {
        var entry = Chrome.Input(placeholder);
        entry.AutomationId = automationId;
        entry.IsPassword = secret;
        entry.IsSpellCheckEnabled = false;
        entry.IsTextPredictionEnabled = false;
        entry.HorizontalOptions = LayoutOptions.Fill;
        return entry;
    }

    static Button ScopeButton(string text, string automationId) =>
        Chrome.Plain(new Button { Text = text, AutomationId = automationId });

    static Picker LibraryPicker(string automationId, string title) => new()
    {
        AutomationId = automationId,
        Title = title,
        TextColor = Palette.Text,
        TitleColor = Palette.Muted,
        BackgroundColor = Colors.Transparent,
        FontSize = Chrome.Dp(16),
        MinimumHeightRequest = Chrome.Dp(44),
        HorizontalOptions = LayoutOptions.Fill
    };

    static void SelectFirst(Picker picker, string emptyTitle)
    {
        if (picker.Items.Count == 0)
        {
            picker.Title = emptyTitle;
            return;
        }
        picker.Title = "";
        picker.SelectedIndex = 0;
    }

    static string TitleLine(LibraryEntry game)
    {
        var title = game.Title.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (title.Length == 0)
            title = "Untitled";
        return title + " · " + LibraryShelves.Heading(game.SystemName);
    }

    static Label Caption(string text) => new()
    {
        Text = text,
        TextColor = Palette.Text,
        FontAttributes = FontAttributes.Bold,
        HorizontalTextAlignment = TextAlignment.Start,
        HorizontalOptions = LayoutOptions.Fill,
        LineBreakMode = LineBreakMode.WordWrap
    };

    static Label Note(string text) => new()
    {
        Text = text,
        TextColor = Palette.Muted,
        FontSize = Chrome.Dp(13),
        HorizontalTextAlignment = TextAlignment.Start,
        HorizontalOptions = LayoutOptions.Fill,
        LineBreakMode = LineBreakMode.WordWrap
    };

    static View Field(string caption, View input) => new VerticalStackLayout
    {
        Spacing = Chrome.Dp(4),
        HorizontalOptions = LayoutOptions.Fill,
        Children = { Caption(caption), input is Entry ? Chrome.Field(input) : input }
    };

    // Longest single-line label and placeholder, plus the Scrape scope row.
    // Help copy wraps inside this width. The sheet then clamps it to the window.
    static double PreferredWidth()
    {
        const string longest = "ScreenScraper developer password";
        var label = Measure(longest, Chrome.Dp(15), true);
        var entry = Measure(longest, Chrome.Dp(16), false) + Chrome.Dp(8) * 2 + Chrome.Dp(16);
        var buttons = ButtonWidth("All") + ButtonWidth("One system") + ButtonWidth("One title") + Chrome.Dp(8) * 2;
        var column = Math.Max(label, Math.Max(entry, buttons));
        var stroke = Math.Max(1, Chrome.Dp(1)) * 2;
        return Math.Ceiling(column + Chrome.Dp(16) * 2 + stroke + Chrome.Dp(16));
    }

    static double ButtonWidth(string text) =>
        Math.Max(Chrome.Dp(88), Math.Ceiling(Measure(text, Chrome.Dp(17), false) + Chrome.Dp(18) * 2));

    static double Measure(string text, double fontSize, bool bold)
    {
#if MACCATALYST
        try
        {
            using var native = new NSString(text);
            var font = bold
                ? UIFont.BoldSystemFontOfSize((System.Runtime.InteropServices.NFloat)fontSize)
                : UIFont.SystemFontOfSize((System.Runtime.InteropServices.NFloat)fontSize);
            if (font is null)
                return Math.Ceiling(text.Length * fontSize * 0.64);
            var width = native.GetSizeUsingAttributes(new UIStringAttributes { Font = font }).Width;
            if (width > 1)
                return width + 4;
        }
        catch (Exception)
        {
        }
#endif
        return Math.Ceiling(text.Length * fontSize * 0.64);
    }

    static void ConstrainText(Element element, double width)
    {
        if (element is Label label)
        {
            label.WidthRequest = width;
            label.MaximumWidthRequest = width;
        }
        if (element is IContentView content && content.PresentedContent is Element presented && !ReferenceEquals(presented, element))
            ConstrainText(presented, width);
        if (element is Layout layout)
        {
            foreach (var child in layout.Children)
            {
                if (child is Element childElement)
                    ConstrainText(childElement, width);
            }
        }
    }

    sealed class OptionsSheet : ContentPage, ISpatialFocus, IAppOptionsPage
    {
        readonly ContentView panel=new() { AutomationId="OptionsContent" };
        readonly ScrollView scroll=new() { VerticalScrollBarVisibility=ScrollBarVisibility.Never };
        readonly List<(Button Button,View Content)> categories=[];
        readonly Action close;
        public void Dismiss()=>close();
        public OptionsSheet(VerticalStackLayout sections,AppState state,Action close,Action<Func<Task>> navigate)
        {
            this.close=close;
            Title="Options"; AutomationId="AppOptionsScreen";
            BackgroundColor=LibraryPresentation.Background;
            NavigationPage.SetHasNavigationBar(this,false);
            var rail=new VerticalStackLayout { Spacing=6,Padding=new Thickness(12,14),BackgroundColor=LibraryPresentation.Panel };
            rail.Add(new Label { Text="OPTIONS",TextColor=Colors.White,FontAttributes=FontAttributes.Bold,Margin=new Thickness(8,0,0,12) });
            void Link(string label,Func<Task> action)
            {
                var button=Chrome.Plain(new Button { Text=label,HorizontalOptions=LayoutOptions.Fill });
                button.Clicked+=(_,_)=>navigate(action);rail.Add(button);
            }
            var home=Application.Current?.Windows.FirstOrDefault()?.Page is NavigationPage nav?nav.Navigation.NavigationStack.FirstOrDefault() as HomePage:null;
            if(home is not null)
            {
                Link("Library",()=>home.OpenSectionAsync(0));
                Link("Discover",()=>home.OpenSectionAsync(3));
                Link("Consoles",()=>home.OpenSectionAsync(1));
                Link("Peers",()=>home.OpenSectionAsync(2));
                rail.Add(Chrome.Rule());
            }
            var sectionViews=sections.Children.OfType<View>().ToDictionary(v=>v.AutomationId);
            sections.Clear(); // Views have exactly one native parent.
            void Category(string label,View content)
            {
                var button=Chrome.Plain(new Button { Text=label,AutomationId="Category"+label.Replace(" ",""),HorizontalOptions=LayoutOptions.Fill });
                button.Clicked+=(_,_)=>Select(content);categories.Add((button,content));rail.Add(button);
            }
            Category("Folders & BIOS",sectionViews["OptionsFolders"]);
            var emulators=new VerticalStackLayout { Padding=20,Spacing=12 };
            emulators.Add(new Label { Text="Emulator settings",TextColor=Colors.White,FontSize=22,FontAttributes=FontAttributes.Bold });
            foreach(var engine in new[]{EmulatorEngine.Dolphin,OperatingSystem.IsWindows()?EmulatorEngine.Pcsx2:EmulatorEngine.ArmsX2,EmulatorEngine.Ppsspp,EmulatorEngine.Xbox})
            {
                var selected=engine;var button=Chrome.Plain(new Button { Text=engine.ToString() });
                button.Clicked+=(_,_)=>navigate(()=>home is null?Task.CompletedTask:home.Navigation.PushAsync(new EmulatorSettingsPage(state,selected)));
                emulators.Add(button);
            }
            Category("Emulators",emulators);
            var library = new VerticalStackLayout { Padding = 20, Spacing = Chrome.Dp(10) };
            void AddLibraryOption(string key, string automationId, string label)
            {
                var sort = new CheckBox { IsChecked = Preferences.Get(key, false),
                    Color = Palette.Accent, InputTransparent = true };
                sort.CheckedChanged += (_, args) => Preferences.Set(key, args.Value);
                var row = new Grid { ColumnSpacing = Chrome.Dp(8), ColumnDefinitions =
                    { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
                row.Add(sort);
                row.Add(new Label { Text = label, TextColor = Palette.Text, VerticalOptions = LayoutOptions.Center }, 1);
                var option = new ConsoleFocusHost { AutomationId = automationId, Child = row,
                    OnActivate = () => { sort.IsChecked = !sort.IsChecked; return Task.CompletedTask; } };
                SemanticProperties.SetDescription(option, label);
                library.Add(option);
            }
            AddLibraryOption(HomePage.SortByPlayFrequency, "SortConsolesByPlayFrequency", "Most frequently played consoles first");
            AddLibraryOption(HomePage.SortGamesByPlayFrequency, "SortGamesByPlayFrequency", "Most frequently played games first within each console");
            library.Add(Note("Sorting uses the number of play sessions on this device."));
            AddLibraryOption(HomePage.DeviceSystemsOnly, "DeviceSystemsOnly", "Show only systems with games on this device");
            AddLibraryOption(RecentMediaScene.ShrinkWrapPreference, "ShrinkWrapRecentCases", "Show shrink wrap on Recent game cases");
            library.Add(Note("Shrink wrap uses Blender-rendered artwork when available."));
            Category("Library layout",library);
            Category("Artwork",sectionViews["OptionsArtwork"]);
            Category("Discovery & AI",sectionViews["OptionsMetadata"]);
            Category("ScreenScraper",sectionViews["OptionsScreenScraper"]);
            rail.Add(Chrome.Rule());
            var done=Chrome.Plain(new Button { Text="Back to games",AutomationId="OptionsClose" });done.Clicked+=(_,_)=>close();rail.Add(done);
            Link("Exit RetroHub", App.ExitFromLibraryAsync);
            scroll.Content=panel;
            var layout=new Grid { ColumnDefinitions={new ColumnDefinition(new GridLength(210)),new ColumnDefinition(GridLength.Star)},ColumnSpacing=16,Padding=12 };
            layout.Add(new ScrollView { Content=rail,VerticalScrollBarVisibility=ScrollBarVisibility.Never });layout.Add(scroll,1);
            Content=layout;
            SizeChanged+=(_,_)=>layout.ColumnDefinitions[0].Width=new GridLength(Math.Clamp(Width*.27,140,230));
            Select(sectionViews["OptionsFolders"]);
        }
        void Select(View content)
        {
            panel.Content=content;
            foreach(var item in categories)
            {
                bool selected=ReferenceEquals(item.Content,content);
                item.Button.BackgroundColor=selected?Color.FromArgb("#405265"):Colors.Transparent;
                item.Button.TextColor=Colors.White;
            }
            _=scroll.ScrollToAsync(0,0,false);
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(50),ControllerNavigation.SyncVisible);
        }
    }
}
