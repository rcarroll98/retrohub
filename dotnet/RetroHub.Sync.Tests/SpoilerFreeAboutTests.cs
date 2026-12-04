namespace RetroHub.Sync.Tests;

public sealed class SpoilerFreeAboutTests
{
    [Fact]
    public void Overview_uses_structured_facts_and_never_narrative_even_in_first_sentence()
    {
        using var c=Catalog.Open(":memory:","test","test"); string id="wiki_123456789012345678901234";
        const string plot="The hero's secret identity is revealed in the first sentence. Their closest ally dies, and the ending reveals the final villain.";
        c.ImportOfflineWikipedia(new(id,"Example Game","Example Game",plot,"GameCube","","Developer","Publisher","2004","Third-person shooter","Single-player","https://en.wikipedia.org/wiki/Example_Game"));
        var owned=new LibraryEntry("library-game","Example Game (USA)","gamecube",true,"",false);
        var description=c.OfflineDescriptionFor(owned);
        var about=c.SpoilerFreeAbout(owned,description);
        Assert.Contains("Shooter",about); Assert.Contains("Single-player",about); Assert.Contains("2004",about); Assert.Contains("GameCube",about);
        Assert.DoesNotContain("secret",about); Assert.DoesNotContain("dies",about); Assert.DoesNotContain("ending",about);
        Assert.Equal(plot,c.Description(id)?.Text);
        Assert.Equal(plot,description?.Text);
        Assert.Equal(about,c.SpoilerFreeAbout(owned with { Id=id },c.Description(id)));
    }
    [Fact]
    public void Missing_metadata_does_not_fall_back_to_potentially_spoiling_prose()
    {
        using var c=Catalog.Open(":memory:","test","test");
        var game=new LibraryEntry("library-game","Unknown game","psp",true,"",false);
        var raw=new GameDescription(game.Id,"A character dies in the ending.","Unknown game","https://en.wikipedia.org/wiki/Example",DateTimeOffset.UtcNow);
        string about=c.SpoilerFreeAbout(game,raw);
        Assert.Contains("PlayStation Portable",about); Assert.DoesNotContain("dies",about); Assert.DoesNotContain("ending",about);
    }
}
