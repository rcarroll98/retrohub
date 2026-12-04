namespace RetroHub.Sync.Tests;

public sealed class FallbackCoverSpecTests
{
    [Theory]
    [InlineData("Racing simulation","wheel","Racing")]
    [InlineData("Beat 'em up","fist","Fighting")]
    [InlineData("Platformer","jump","Platform")]
    public void Genre_evidence_selects_a_shared_symbol(string genres,string symbol,string label)
    {
        var spec=FallbackCoverSpec.Create("Example (USA).iso","gamecube",genres);
        Assert.Equal("Example",spec.Title);Assert.Equal(symbol,spec.Symbol);Assert.Equal(label,spec.Genre);
    }
    [Fact]
    public void Missing_metadata_does_not_guess_a_genre_from_a_game_name()
    {
        var spec=FallbackCoverSpec.Create("Batman Racing Adventure","gamecube","");
        Assert.Equal("gamepad",spec.Symbol);Assert.Equal("",spec.Genre);
    }
    [Fact]
    public void Cache_is_deterministic_and_changes_with_title_genre_or_console()
    {
        var a=FallbackCoverSpec.Create("Example","gamecube","Racing");
        Assert.Equal(a,FallbackCoverSpec.Create("Example","gamecube","Driving"));
        Assert.NotEqual(a.Key,FallbackCoverSpec.Create("Second","gamecube","Racing").Key);
        Assert.NotEqual(a.Key,FallbackCoverSpec.Create("Example","gamecube","Fighting").Key);
        Assert.NotEqual(a.Key,FallbackCoverSpec.Create("Example","ps2","Racing").Key);
    }
    [Fact]
    public void Flattened_infobox_platforms_still_match_the_owned_game_genre()
    {
        using var c=Catalog.Open(":memory:","test","test");
        string id="wiki_123456789012345678901234";
        c.ImportOfflineWikipedia(new(id,"Example: Fighting","Example: Fighting","Example: Fighting is a game.","Xbox PlayStation 2 Game Boy Advance GameCube","","","","2003","Action, beat 'em up","","https://en.wikipedia.org/wiki/Example"));
        var game=new LibraryEntry("owned","Example - Fighting (USA)","gamecube",true,"",false);
        Assert.NotNull(c.OfflineDescriptionFor(game));
        Assert.Equal("fist",c.FallbackCover(game).Symbol);
    }
}
