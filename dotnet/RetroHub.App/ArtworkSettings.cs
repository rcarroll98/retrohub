using RetroHub.Sync;

namespace RetroHub.App;

static class ArtworkSettings
{
    public static View Build(AppState state, CancellationToken close)
    {
        var stack = new VerticalStackLayout { Spacing = Chrome.Dp(10) };
        stack.Add(new Label { Text = "Artwork & descriptions", TextColor = Palette.Text, FontSize = Chrome.Dp(20) });
        AddChoice("Allow online Wikipedia fallback when a downloaded description is missing", "onlineDescriptionFallback", false);
        stack.Add(Note("Descriptions use the downloaded Wikipedia catalog first, without a network request or rate-limit wait. Punctuation and source-confirmed alternate titles are matched locally. Ambiguous matches are left unresolved."));
        AddChoice("Use Wikipedia article artwork when available", "wikipediaArtwork", true);
        stack.Add(Note("Article images are cached as you browse, with image-specific source and license details on the game page. Imported artwork is kept; AI artwork remains the fallback. Picture downloads run at least 30 seconds apart; image lookup requests run 10 seconds apart. Longer server-requested pauses are honored."));
        AddChoice("Subtle picture-color glow on controller selection", "artworkGlow", true);
        stack.Add(Note("Descriptions are cached on this device with a Wikipedia source link. No API key is needed. Only the game title and console are sent."));
#if WINDOWS
        AddChoice("Download missing Xbox 360 covers in the background", "xbox360WikipediaQueue", true);
        var enabled = AddChoice("Enable locally generated artwork on this PC", "localArtworkEnabled", false);
        var style = new Picker { Title = "Artwork style", TextColor = Palette.Text, AutomationId = "ArtworkStyle" };
        style.Items.Add("AI-designed SVG silhouette · two colors"); style.Items.Add("Local image model · silhouette");
        style.SelectedIndex = Preferences.Get("artworkStyle", "abstract") == "abstract" ? 0 : 1;
        stack.Add(style);
        stack.Add(Note("A local text model chooses the subject and draws the silhouette from the description. There are no predefined props, keyword lists, or game-specific shapes. SVG mode enforces two console colors. Image-model mode sends the AI-chosen subject to ComfyUI."));
        var textModels = new Picker { Title = "Local silhouette designer", TextColor = Palette.Text, AutomationId = "ArtworkTextModel" };
        string savedTextModel = Preferences.Get("localArtworkTextModel", Preferences.Get("metadataModel", ""));
        if (savedTextModel.Length > 0) { textModels.Items.Add(savedTextModel); textModels.SelectedIndex = 0; }
        var checkText = Chrome.Plain(new Button { Text = "Check local text models", AutomationId = "CheckArtworkTextModels" });
        textModels.SelectedIndexChanged += (_, _) => Preferences.Set("localArtworkTextModel", textModels.SelectedItem as string ?? "");
        var textStatus = Note("");
        checkText.Clicked += async (_, _) =>
        {
            checkText.IsEnabled = false;
            try
            {
                using var http = ArtworkService.ModelHttp();
                var endpoint = ArtworkRecipe.LocalEndpoint(Preferences.Get("metadataServer", "http://127.0.0.1:11434"), 11434);
                var available = await new OllamaMetadata(http, endpoint).ModelsAsync(close);
                textModels.Items.Clear(); foreach (string name in available) textModels.Items.Add(name);
                textModels.SelectedIndex = available.Contains(savedTextModel) ? available.ToList().IndexOf(savedTextModel) : available.Count > 0 ? 0 : -1;
                textStatus.Text = available.Count > 0 ? "Local text models ready. No model will be downloaded." : "No local text models found.";
            }
            catch (Exception ex) { textStatus.Text = "Local designer unavailable: " + ex.Message; }
            finally { checkText.IsEnabled = true; }
        };
        stack.Add(textModels); stack.Add(checkText); stack.Add(textStatus);
        var start = Chrome.Plain(new Button { Text = "Start installed local image server", AutomationId = "StartLocalArtwork", IsEnabled = LocalArtworkRuntime.Installed });
        var address = Chrome.Input("Local image server"); address.Text = Preferences.Get("localArtworkServer", "http://127.0.0.1:8188"); address.AutomationId = "LocalArtworkServer";
        var models = new Picker { Title = "Installed image checkpoint", TextColor = Palette.Text, BackgroundColor = Colors.Transparent, AutomationId = "LocalArtworkCheckpoint" };
        string saved = Preferences.Get("localArtworkCheckpoint", "");
        if (saved.Length == 0 && LocalArtworkRuntime.HasModel) saved = LocalArtworkRuntime.Checkpoint;
        if (saved.Length > 0) { models.Items.Add(saved); models.SelectedIndex = 0; }
        var status = Note(""); status.AutomationId = "LocalArtworkStatus";
        start.Clicked += async (_, _) =>
        {
            start.IsEnabled = false;
            try { await LocalArtworkRuntime.StartAsync(); address.Text = "http://127.0.0.1:8188"; enabled.IsChecked = true; status.Text = "Local server is starting. For AI illustration, select that style and choose Check local model."; }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { start.IsEnabled = LocalArtworkRuntime.Installed; }
        };
        var check = Chrome.Plain(new Button { Text = "Check local model", AutomationId = "CheckLocalArtwork" });
        var generate = Chrome.Plain(new Button { Text = "Generate missing artwork", AutomationId = "GenerateLocalArtwork" });
        var test = Chrome.Plain(new Button { Text = "Generate one test cover", AutomationId = "TestLocalArtwork" });
        var regenerate = Chrome.Plain(new Button { Text = "Regenerate generated covers", AutomationId = "RegenerateArtwork" });
        var cancel = Chrome.Plain(new Button { Text = "Cancel generation", IsVisible = false });
        CancellationTokenSource? work = null; bool busy = false;
        void State()
        {
            generate.IsEnabled = test.IsEnabled = regenerate.IsEnabled = enabled.IsChecked && !busy;
            check.IsEnabled = address.IsEnabled = models.IsEnabled = enabled.IsChecked && !busy && style.SelectedIndex == 1;
        }
        style.SelectedIndexChanged += (_, _) => { Preferences.Set("artworkStyle", style.SelectedIndex == 0 ? "abstract" : "ai"); State(); };
        enabled.CheckedChanged += (_, _) => State(); State();
        void Save()
        {
            if (style.SelectedIndex == 0) return;
            string endpoint = ArtworkRecipe.LocalEndpoint(address.Text?.Trim() ?? "").AbsoluteUri;
            Preferences.Set("localArtworkServer", endpoint);
            Preferences.Set("localArtworkCheckpoint", models.SelectedItem as string ?? "");
        }
        models.SelectedIndexChanged += (_, _) => Preferences.Set("localArtworkCheckpoint", models.SelectedItem as string ?? "");
        check.Clicked += async (_, _) =>
        {
            busy = true; State(); status.Text = "Checking the local image server…";
            try
            {
                Save(); using var http = ArtworkService.ModelHttp();
                var client = new ComfyArtworkClient(http, ArtworkRecipe.LocalEndpoint(address.Text ?? ""));
                var choices = await client.CheckpointsAsync(close); models.Items.Clear(); foreach (string model in choices) models.Items.Add(model);
                models.SelectedIndex = choices.Contains(saved) ? choices.ToList().IndexOf(saved) : choices.Count > 0 ? 0 : -1;
                status.Text = choices.Count > 0 ? "Local server is ready. Select a checkpoint, then generate missing artwork." : "No standard image checkpoint is installed on this server.";
            }
            catch (OperationCanceledException) { status.Text = "Canceled."; }
            catch (Exception) { status.Text = "Local image server unavailable. Start ComfyUI locally and check its address. No models were downloaded."; }
            finally { busy = false; State(); }
        };
        async Task Generate(int maximum, bool replace = false)
        {
            work = CancellationTokenSource.CreateLinkedTokenSource(close); busy = true; State(); cancel.IsVisible = true;
            try
            {
                Save(); var progress = new Progress<string>(text => { if (!close.IsCancellationRequested) status.Text = text; });
                await ArtworkService.GenerateMissingAsync(state, text => ((IProgress<string>)progress).Report(text), work.Token, maximum, replace);
            }
            catch (OperationCanceledException) { status.Text = "Generation canceled. Completed covers are kept."; }
            catch (Exception ex) { status.Text = "Artwork not generated: " + ex.Message; }
            finally { work.Dispose(); work = null; busy = false; cancel.IsVisible = false; State(); }
        }
        generate.Clicked += async (_, _) => await Generate(0);
        test.Clicked += async (_, _) => await Generate(1);
        regenerate.Clicked += async (_, _) => await Generate(0, true);
        cancel.Clicked += (_, _) => work?.Cancel();
        stack.Add(start); stack.Add(address); stack.Add(models); stack.Add(check); stack.Add(test); stack.Add(generate); stack.Add(regenerate); stack.Add(cancel); stack.Add(status);
        stack.Add(Note("Generates missing covers one at a time using free descriptions, low-poly prompts and console colors. Existing covers are never replaced. Cancel stops waiting and the remaining queue; a running model job may finish."));
#endif
        return stack;

        CheckBox AddChoice(string text, string key, bool fallback)
        {
            var choice = new CheckBox { IsChecked = Preferences.Get(key, fallback), Color = Palette.Accent, InputTransparent = true };
            choice.CheckedChanged += (_, args) => Preferences.Set(key, args.Value);
            var row = new Grid { ColumnSpacing = Chrome.Dp(8), ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
            row.Add(choice); row.Add(new Label { Text = text, TextColor = Palette.Text, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }, 1);
            var host = new ConsoleFocusHost { AutomationId = key, HorizontalOptions = LayoutOptions.Fill, Child = row,
                OnActivate = () => { choice.IsChecked = !choice.IsChecked; return Task.CompletedTask; } };
            SemanticProperties.SetDescription(host, text);
            stack.Add(host);
            return choice;
        }
    }
    static Label Note(string text) => new() { Text = text, TextColor = Palette.Muted, LineBreakMode = LineBreakMode.WordWrap };
}
