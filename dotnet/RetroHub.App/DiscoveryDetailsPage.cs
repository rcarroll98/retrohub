using RetroHub.Sync;

namespace RetroHub.App;

public sealed class DiscoveryDetailsPage : ContentPage
{
    readonly AppState _state; readonly string _id;
    readonly string? _collectionId;
    readonly VerticalStackLayout _body = new() { Padding = 0, Spacing = 18 };
    public DiscoveryDetailsPage(AppState state, string id,string? collectionId=null)
    { _state = state; _id = id; _collectionId=collectionId; Title = "Discovery"; BackgroundColor = LibraryPresentation.Background; Content = new ScrollView { Content = _body }; }
    protected override void OnAppearing() { base.OnAppearing(); _state.LibraryChanged += Changed; Refresh(); }
    protected override void OnDisappearing() { _state.LibraryChanged -= Changed; base.OnDisappearing(); }
    void Changed() => Dispatcher.Dispatch(Refresh);
    void Refresh()
    {
        var catalog = _state.Catalog; var game = catalog?.Discovery(_id); if (game is null || catalog is null) return;
        Title = game.Title; _body.Clear();
        _body.Add(LibraryPresentation.Hero(new LibraryEntry(game.Id,game.Title,game.Platforms,false,"Discovery",false),catalog:catalog));
        _body.Add(WikipediaCoverService.Attribution(catalog,game.Id));
        _body.Add(Text("Global discovery · metadata only. This entry does not include a ROM or a playable installation."));
        _body.Add(Text(game.Platforms));
        if(_collectionId is { } collectionId)
        {
            string evidence=catalog.GeneratedCollectionEvidence(collectionId,_id);
            var details=new VerticalStackLayout { Spacing=12,Padding=new Thickness(24,8) };
            var collection=catalog.GeneratedCollections(supportedOnly:true).FirstOrDefault(c=>c.Id==collectionId);
            details.Add(Text(collection?.Name??"Collection evidence"));
            details.Add(Text(evidence.Length>0?evidence:"This membership is no longer published or is awaiting review."));
            details.Add(Text("Review estimates are model judgments, not calibrated probabilities."));
            _body.Add(LibraryPresentation.Disclosure("Why this game? · spoilers",details));
        }
        var description = catalog.Description(_id);
        _body.Add(LibraryPresentation.Heading("About this game"));
        _body.Add(Text(catalog.SpoilerFreeAbout(new LibraryEntry(game.Id,game.Title,game.Platforms,false,"Discovery",false),description)));
        if(description is { Text.Length:>0 }) _body.Add(LibraryPresentation.Disclosure("Full Wikipedia text · spoilers",Text(description.Text)));
        var insight = catalog.Insight(_id);
        var sourceTags = catalog.WikipediaTags(_id);
        _body.Add(Text("Wikipedia tags · " + (sourceTags.Count > 0 ? string.Join(" · ", sourceTags) : "Not classified")));
        string factsText = catalog.WikipediaFactsText(_id); if (factsText.Length > 0) _body.Add(Text(factsText));
        _body.Add(Text("AI-suggested tags · " + (insight?.Tags.Count > 0 ? string.Join(" · ", insight.Tags.Select(t => t.Tag)) : "Unclassified")));
        string factsSource = game.SourceUrl.StartsWith("https://en.wikipedia.org/", StringComparison.Ordinal) ? "Wikipedia infobox" : "Wikidata";
        _body.Add(Text("Series · " + (insight?.Series.Length > 0 ? insight.Series + " (" + insight.SeriesSource + ")" : game.Series.Length > 0 ? game.Series + " (" + factsSource + ")" : "Unknown")));
        _body.Add(Text(insight?.Views is { } views ? $"Wikipedia interest · {views:N0} article views during {insight.ViewsMonth}. This is not sales or review data." : "Wikipedia interest · unknown"));
        if (insight?.Model.Length > 0) _body.Add(Text("Tags suggested by local model · " + insight.Model));
        if(insight?.Tags.Count>0)
        {
            var tagEvidence=new VerticalStackLayout { Spacing=10 };
            foreach(var evidence in insight.Tags) tagEvidence.Add(Text(evidence.Tag+": “"+evidence.Evidence+"”"));
            _body.Add(LibraryPresentation.Disclosure("AI tag evidence · spoilers",tagEvidence));
        }
        AddLink("Wikipedia contributors · CC BY-SA 4.0", "https://en.wikipedia.org/wiki/" + Uri.EscapeDataString(game.WikiTitle.Replace(' ', '_')));
        AddLink(factsSource == "Wikidata" ? "Wikidata series/platform source · CC0" : "Wikipedia infobox source · CC BY-SA", game.SourceUrl);
        if (insight?.ViewsMonth.Length > 0) AddLink("Wikipedia page-view source", MetadataPopularity.Url(description?.SourceTitle ?? game.WikiTitle, insight.ViewsMonth));
        var queue = Chrome.Plain(new Button { Text = "Queue metadata" });
        queue.Clicked += (_, _) => { catalog.EnqueueMetadata(_id, true); catalog.SetMetadataJob(_id, "pending", DateTimeOffset.UtcNow); queue.Text = "Queued · enable/resume metadata processing in Options"; queue.IsEnabled = false; };
        _body.Add(queue);
    }
    void AddLink(string label, string url)
    { var button = Chrome.Plain(new Button { Text = label }); button.Clicked += async (_, _) => await Launcher.Default.OpenAsync(url); _body.Add(button); }
    static Label Text(string text, int size = 16) => new() { Text = text, TextColor = Palette.Text, FontSize = size, Margin=new Thickness(24,0), LineBreakMode = LineBreakMode.WordWrap };
}
