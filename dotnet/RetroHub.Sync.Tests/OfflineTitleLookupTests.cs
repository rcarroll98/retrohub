using System.Net;

namespace RetroHub.Sync.Tests;

public sealed class OfflineTitleLookupTests
{
    static OfflineWikipediaGame Source(string id,string title,string text,string platform="GameCube")=>new(id,title,title,text,platform,"","","","2003","Action","Single-player","https://en.wikipedia.org/wiki/Example");
    [Fact]
    public async Task Alternate_title_in_downloaded_lead_matches_without_any_network_request()
    {
        using var c=Catalog.Open(":memory:","test","test");
        c.ImportOfflineWikipedia(Source("wiki_123456789012345678901234","Conflict: Desert Storm II","Conflict: Desert Storm II (known as Conflict: Desert Storm II - Back to Baghdad in North America) is a tactical shooter video game."));
        var game=new LibraryEntry("library-game","Conflict - Desert Storm II - Back to Baghdad (USA).nkit","gamecube",true,"",false);
        using var http=new HttpClient(new NeverNetwork());
        var description=await new WikipediaDescriptions(http).GetAsync(c,game,CancellationToken.None);
        Assert.Equal("Conflict: Desert Storm II",description?.SourceTitle);
        Assert.Equal(game.Id,description?.GameId);
    }
    [Fact]
    public void Incidental_mentions_are_not_aliases_and_bad_cached_matches_are_discarded()
    {
        using var c=Catalog.Open(":memory:","test","test");
        c.ImportOfflineWikipedia(Source("wiki_123456789012345678901234","Space Battle Squadron","Space Battle Squadron is a handheld game. It shares an engine with Space Hero Unleashed.","PSP"));
        var game=new LibraryEntry("library-game","Space Hero Unleashed (USA)","psp",true,"",false);
        c.SaveDescription(new(game.Id,"Space Battle Squadron is a handheld game. It shares an engine with Space Hero Unleashed.","Space Battle Squadron","https://en.wikipedia.org/wiki/Example",DateTimeOffset.UtcNow));
        Assert.Null(c.OfflineDescriptionFor(game));
        Assert.Equal("",c.Description(game.Id)?.Text);
    }
    [Fact]
    public void Ambiguous_titles_and_wrong_platforms_are_not_guessed()
    {
        using var c=Catalog.Open(":memory:","test","test");
        c.ImportOfflineWikipediaBatch([Source("wiki_123456789012345678901234","Test Game (2001 video game)","A game."),Source("wiki_123456789012345678901235","Test Game (2003 video game)","Another game.")]);
        var game=new LibraryEntry("library-game","Test Game (USA)","gamecube",true,"",false);
        Assert.Null(c.OfflineDescriptionFor(game));
        Assert.Equal("Test Game (2003 video game)",c.OfflineDescriptionFor(game with { Title="Test Game (2003)",Id="dated-game" })?.SourceTitle);
        Assert.Null(c.OfflineDescriptionFor(game with { Id="wrong-console",SystemName="wii" }));
        c.ImportOfflineWikipedia(Source("wiki_123456789012345678901236","Another Game","A game on Wii U.","Wii U"));
        Assert.Null(c.OfflineDescriptionFor(game with { Id="wii-u-mismatch",Title="Another Game",SystemName="wii" }));
    }
    [Fact]
    public void Punctuation_accents_and_filename_tags_are_normalized_but_sequel_numbers_survive()
    {
        using var c=Catalog.Open(":memory:","test","test");
        c.ImportOfflineWikipedia(Source("wiki_123456789012345678901234","Pokémon: Hero & Friend II","A video game."));
        var game=new LibraryEntry("library-game","Pokemon - Hero and Friend II (USA).nkit.iso","gamecube",true,"",false);
        Assert.NotNull(c.OfflineDescriptionFor(game));
        Assert.Null(c.OfflineDescriptionFor(game with { Id="different-sequel",Title="Pokemon - Hero and Friend III" }));
    }
    sealed class NeverNetwork:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>throw new InvalidOperationException("Offline lookup must not use HTTP.");
    }
}
