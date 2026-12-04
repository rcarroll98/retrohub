using System.Net;
using System.Text;
using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class GameAboutTests
{
    const string Id="wiki_123456789012345678901234";
    const string Source="Example is a single-player puzzle game. Players rotate blocks to complete patterns. The hero dies at the end.";
    static Catalog Create()
    {
        var c=Catalog.Open(":memory:","test","test");
        c.ImportOfflineWikipedia(new(Id,"Example","Example",Source,"PSP","","Developer","Publisher","2004","Puzzle","Single-player","https://en.wikipedia.org/wiki/Example"));
        return c;
    }
    [Fact]
    public async Task Pipeline_reviews_every_sentence_omits_unproven_and_spoiling_claims_and_keeps_source()
    {
        using var catalog=Create();
        using var handler=new Responses(
            """{"sentences":[{"topic":"actions","text":"Players rotate blocks to complete patterns.","quote":"Players rotate blocks to complete patterns."},{"topic":"overview","text":"Example is a puzzle game.","quote":"Example is a single-player puzzle game."},{"topic":"mechanics","text":"The hero dies at the end.","quote":"The hero dies at the end."},{"topic":"modes","text":"The game supports online co-op.","quote":"Example is a single-player puzzle game."}]}""",
            """{"sentences":[{"index":0,"supported":true,"spoilerFree":true,"meetsRequirements":true},{"index":1,"supported":true,"spoilerFree":true,"meetsRequirements":true},{"index":2,"supported":true,"spoilerFree":false,"meetsRequirements":false},{"index":3,"supported":false,"spoilerFree":true,"meetsRequirements":true}]}""");
        using var http=new HttpClient(handler);
        var result=await new WikipediaGameAbout(http,new Uri("http://127.0.0.1:11434")).GenerateAsync(catalog,Id,"test-model",default);
        Assert.Equal(new[]{"overview","actions"},result.Sentences.Select(s=>s.Topic));
        var owned=new LibraryEntry("owned","Example (USA)","psp",true,"",false);
        string text=catalog.SpoilerFreeAbout(owned,catalog.OfflineDescriptionFor(owned));
        Assert.Equal("Example is a puzzle game. Players rotate blocks to complete patterns.",text);
        Assert.DoesNotContain("dies",text); Assert.DoesNotContain("co-op",text); Assert.DoesNotContain("unknown",text);
        Assert.Equal(Source,catalog.Description(Id)!.Text);
        Assert.Equal(2,handler.Requests.Count);
        Assert.All(handler.Requests,r=>Assert.Contains("OMIT any requirement",r.GetProperty("system").GetString()));
        Assert.Contains("strict reviewer",handler.Requests[1].GetProperty("system").GetString());
    }
    [Fact]
    public void Changed_source_invalidates_cache_and_rejects_stale_writes()
    {
        using var c=Create(); string hash=GameAboutPolicy.Hash(c.AboutInputText(Id));
        var about=new GameAbout(Id,hash,"model",[new("overview","Example is a puzzle game.","Example is a single-player puzzle game.")]);
        c.SaveAbout(about); Assert.NotNull(c.About(Id));
        c.SaveDescription(new(Id,"An updated Wikipedia source.","Example","https://en.wikipedia.org/wiki/Example",DateTimeOffset.UtcNow));
        Assert.Null(c.About(Id)); Assert.Throws<InvalidDataException>(()=>c.SaveAbout(about));
        Assert.DoesNotContain("updated Wikipedia",c.SpoilerFreeAbout(new(Id,"Example","psp",false,"",false),c.Description(Id)));
    }
    [Fact]
    public void Empty_result_is_cached_and_shared_with_no_missing_fact_filler()
    {
        using var c=Create(); using var peer=Create();
        c.SaveAbout(new(Id,GameAboutPolicy.Hash(c.AboutInputText(Id)),"model",[]));
        peer.MergeSharedCatalogPage("GameAbout",c.SharedCatalogPage("GameAbout",0));
        Assert.Empty(peer.About(Id)!.Sentences);
        Assert.DoesNotContain("not available",peer.SpoilerFreeAbout(new("missing","Unknown","psp",true,"",false)));
    }
    [Fact]
    public void Fabricated_quotes_and_incomplete_reviews_never_publish()
    {
        using var p=JsonDocument.Parse("""{"sentences":[{"topic":"overview","text":"It is an online game.","quote":"This exact quote does not exist."}]}""");
        using var r=JsonDocument.Parse("""{"sentences":[{"index":0,"supported":true,"spoilerFree":true,"meetsRequirements":true}]}""");
        Assert.Empty(GameAboutPolicy.Validate(Source,p.RootElement,r.RootElement));
        using var empty=JsonDocument.Parse("""{"sentences":[]}""");
        Assert.Throws<InvalidDataException>(()=>GameAboutPolicy.Validate(Source,p.RootElement,empty.RootElement));
    }
    sealed class Responses(params string[] responses):HttpMessageHandler
    {
        public List<JsonElement> Requests { get; }=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); Requests.Add(doc.RootElement.Clone());
            string response=responses[Requests.Count-1];
            return new(HttpStatusCode.OK) { Content=new StringContent(JsonSerializer.Serialize(new { response }),Encoding.UTF8,"application/json") };
        }
    }
}
