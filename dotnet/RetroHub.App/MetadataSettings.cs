using RetroHub.Sync;

namespace RetroHub.App;

static class MetadataSettings
{
    public static View Build(AppState state, CancellationToken closed)
    {
        var stack = new VerticalStackLayout { Spacing = Chrome.Dp(10) };
        stack.Add(Note("Tags & global discovery", true));
        stack.Add(Note("Open Discover beside Peers at the top to browse descriptions and tags. Library keeps your installed games and original shelves. Discovery contains metadata only; it does not supply game files."));
        var importStatus = Note(state.WikipediaImportStatus); importStatus.AutomationId = "WikipediaImportStatus";
        var import = Chrome.Plain(new Button { Text = "Import Wikipedia catalog file", AutomationId = "ImportWikipediaFile" });
        import.Clicked += async (_, _) =>
        {
            import.IsEnabled = false;
            try
            {
                var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose the RetroHub Wikipedia catalog (.db)" });
                if (file is null) return;
                string local = Path.Combine(FileSystem.CacheDirectory, "wikipedia-selected-import.db");
                using (var input = await file.OpenReadAsync())
                using (var output = File.Create(local)) await input.CopyToAsync(output, closed);
                await state.ImportWikipediaCatalogAsync(local);
            }
            catch (Exception ex) { importStatus.Text = "Import did not finish: " + ex.Message; }
            finally { import.IsEnabled = true; importStatus.Text = state.WikipediaImportStatus; }
        };
        stack.Add(import); stack.Add(importStatus);
#if WINDOWS
        var bundled = Chrome.Plain(new Button { Text = "Import bundled Wikipedia catalog", AutomationId = "ImportBundledWikipedia" });
        bundled.Clicked += async (_, _) =>
        {
            bundled.IsEnabled = false;
            try { await state.ImportWikipediaCatalogAsync(); }
            catch (Exception ex) { importStatus.Text = ex.Message; }
            finally { bundled.IsEnabled = true; importStatus.Text = state.WikipediaImportStatus; }
        };
        stack.Add(bundled);
        var run = Choice("Enable the slow metadata queue on this PC", "metadataQueueEnabled", false);
        Choice("Include global Wikidata discovery pages", "metadataGlobal", true);
        Choice("Use a local LLM for suggested tags", "metadataLocalTags", false);
        var address = Chrome.Input("Local Ollama server"); address.Text = Preferences.Get("metadataServer", "http://127.0.0.1:11434");
        var models = new Picker { Title = "Installed local text model", TextColor = Palette.Text, AutomationId = "MetadataModel" };
        string saved = Preferences.Get("metadataModel", ""); if (saved.Length > 0) { models.Items.Add(saved); models.SelectedIndex = 0; }
        var status = Note("");
        var runStatus = Note(state.MetadataStatus); runStatus.AutomationId = "MetadataQueueStatus";
        bool changing = false;
        run.CheckedChanged += async (_, _) =>
        {
            if (changing) return;
            try { await state.ConfigureMetadataAsync(); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        var check = Chrome.Plain(new Button { Text = "Check local text models", AutomationId = "CheckMetadataModels" });
        check.Clicked += async (_, _) =>
        {
            check.IsEnabled = false;
            try
            {
                Uri endpoint = ArtworkRecipe.LocalEndpoint(address.Text ?? ""); Preferences.Set("metadataServer", endpoint.AbsoluteUri);
                using var http = ArtworkService.ModelHttp(); var choices = await new OllamaMetadata(http, endpoint).ModelsAsync(closed);
                models.Items.Clear(); foreach (string name in choices) models.Items.Add(name);
                models.SelectedIndex = choices.Contains(saved) ? choices.ToList().IndexOf(saved) : -1;
                status.Text = choices.Count > 0 ? "Choose a local text model. No model will be downloaded." : "No supported local text models found.";
            }
            catch (Exception) { status.Text = "Local Ollama is unavailable. Start it locally, then check again."; }
            finally { check.IsEnabled = true; }
        };
        models.SelectedIndexChanged += (_, _) => Preferences.Set("metadataModel", models.SelectedItem as string ?? "");
        var resume = Chrome.Plain(new Button { Text = "Start / resume metadata queue", AutomationId = "ResumeMetadataQueue" });
        resume.Clicked += async (_, _) =>
        {
            try
            {
                Preferences.Set("metadataServer", ArtworkRecipe.LocalEndpoint(address.Text ?? "").AbsoluteUri);
                Preferences.Set("metadataModel", models.SelectedItem as string ?? ""); Preferences.Set("metadataQueueEnabled", true);
                changing = true; run.IsChecked = true; changing = false;
                state.Catalog?.RequeueUntagged(); await state.ConfigureMetadataAsync(); status.Text = state.MetadataStatus;
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        var pause = Chrome.Plain(new Button { Text = "Pause metadata queue" });
        pause.Clicked += async (_, _) => { Preferences.Set("metadataQueueEnabled", false); changing = true; run.IsChecked = false; changing = false; await state.ConfigureMetadataAsync(); status.Text = state.MetadataStatus; };
        stack.Add(address); stack.Add(models); stack.Add(check); stack.Add(resume); stack.Add(pause); stack.Add(status); stack.Add(runStatus);
        var collectionStatus=Note("Local AI creates collection names and memberships from imported Wikipedia descriptions. Each completed batch is saved; no preset collection lists or public requests are used.");
        var collections=Chrome.Plain(new Button { Text="Start / resume AI collections",AutomationId="GenerateCollections" });
        var stopCollections=Chrome.Plain(new Button { Text="Pause AI collections",IsEnabled=false });
        CancellationTokenSource? collectionRun=null;
        collections.Clicked+=async(_,_)=>
        {
            collections.IsEnabled=false; stopCollections.IsEnabled=true;
            collectionRun=CancellationTokenSource.CreateLinkedTokenSource(closed);
            try
            {
                var catalog=state.Catalog??throw new IOException("Catalog is not ready.");
                string model=models.SelectedItem as string??"";
                var endpoint=ArtworkRecipe.LocalEndpoint(address.Text??"",11434);
                Preferences.Set("metadataModel",model); Preferences.Set("metadataServer",endpoint.AbsoluteUri);
                using var http=new HttpClient { Timeout=TimeSpan.FromMinutes(5) };
                var client=new SemanticCollectionPipeline(http,endpoint); int processed=0;
                while(true)
                {
                    collectionRun.Token.ThrowIfCancellationRequested();
                    var sources=catalog.NextCollectionSources(model,supportedOnly:true);
                    if(sources.Count==0) { collectionStatus.Text="All available Wikipedia descriptions processed. Collections are saved in the database."; break; }
                    collectionStatus.Text=$"Creating collections · {sources.Count} games in this batch · {processed} processed this run";
                    var suggestions=await client.GenerateReviewedAsync(catalog,model,sources,collectionRun.Token);
                    collectionRun.Token.ThrowIfCancellationRequested();
                    catalog.SaveGeneratedCollections(model,sources,suggestions); processed+=sources.Count;
                    if(processed%30==0) await new OllamaCollectionHierarchy(http,endpoint).OrganizeAsync(catalog,model,collectionRun.Token);
                    collectionStatus.Text=$"Saved {catalog.GeneratedCollections().Count} collections · {processed} games processed this run";
                    await Task.Delay(100,collectionRun.Token);
                }
            }
            catch(OperationCanceledException) { collectionStatus.Text="Collection generation paused. Completed batches are saved; resume to continue."; }
            catch(Exception ex) { collectionStatus.Text="Collections paused: "+ex.Message+" Completed batches remain saved."; }
            finally { collectionRun.Dispose(); collectionRun=null; collections.IsEnabled=true; stopCollections.IsEnabled=false; }
        };
        stopCollections.Clicked+=(_,_)=>collectionRun?.Cancel();
        stack.Add(collections); stack.Add(stopCollections); stack.Add(collectionStatus);
        stack.Add(Note("At most one public request per minute, shared with description lookup; progress survives restarts. Global discovery grows in pages. New work pauses during gameplay. LLM tags are suggestions with source evidence. Popularity means Wikipedia article views for a named month, not sales, ratings or Steam data."));
        var timer = Application.Current!.Dispatcher.CreateTimer(); timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += (_, _) =>
        {
            if (closed.IsCancellationRequested) { timer.Stop(); return; }
            string next = state.Catalog?.MetadataValue("nextRequest") ?? "";
            importStatus.Text = state.WikipediaImportStatus;
            runStatus.Text = state.MetadataStatus + "\n" + state.Catalog?.MetadataCounts()
                + (DateTimeOffset.TryParse(next, out var at) && at > DateTimeOffset.UtcNow ? "\nNext public request · " + at.ToLocalTime().ToString("T") : "");
        };
        timer.Start(); closed.Register(() => Application.Current?.Dispatcher.Dispatch(timer.Stop));
#else
        stack.Add(Note("Global catalog building and local LLM tagging are configured in the Windows version. This device can browse metadata already stored in its own database."));
#endif
        return stack;

        CheckBox Choice(string text, string key, bool fallback)
        {
            var choice = new CheckBox { IsChecked = Preferences.Get(key, fallback), InputTransparent = true, Color = Palette.Accent };
            choice.CheckedChanged += (_, e) => Preferences.Set(key, e.Value);
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) } };
            row.Add(choice); row.Add(Note(text), 1);
            stack.Add(new ConsoleFocusHost { AutomationId = key, HorizontalOptions = LayoutOptions.Fill, Child = row, OnActivate = () => { choice.IsChecked = !choice.IsChecked; return Task.CompletedTask; } });
            return choice;
        }
    }
    static Label Note(string text, bool heading = false) => new() { Text = text, TextColor = heading ? Palette.Text : Palette.Muted, FontSize = Chrome.Dp(heading ? 20 : 14), LineBreakMode = LineBreakMode.WordWrap };
}
