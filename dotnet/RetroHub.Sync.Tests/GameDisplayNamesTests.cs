namespace RetroHub.Sync.Tests;

public sealed class GameDisplayNamesTests
{
    [Theory]
    [InlineData("Luigi's Mansion (USA).nkit.iso","Luigi's Mansion")]
    [InlineData("Gran Turismo (USA) (En,Fr,Es) (v1.00).iso","Gran Turismo")]
    [InlineData("Example (2005 video game)","Example")]
    public void Rom_metadata_is_removed_from_display_only(string source,string expected)=>Assert.Equal(expected,GameNames.Clean(source));
    [Fact]
    public void Catalog_match_is_persisted_without_renaming_source_or_manifest()
    {
        using var c=Catalog.Open(":memory:","test","test");
        const string wiki="wiki_123456789012345678901234";
        c.ImportOfflineWikipedia(new(wiki,"Luigi's Mansion","Luigi's Mansion","Luigi's Mansion is an action-adventure game.","GameCube","","Nintendo","Nintendo","2001","Action-adventure","Single-player","https://en.wikipedia.org/wiki/Luigi%27s_Mansion"));
        string id=c.AddFolderGame("Luigi's Mansion (USA).nkit.iso","gamecube","/roms/original.nkit.iso",123);
        c.RefreshDisplayNames();
        Assert.Equal("Luigi's Mansion",c.Library().Single().Title);
        Assert.Equal("Luigi's Mansion (USA).nkit.iso",c.GameLocations().Single().Title);
        Assert.Equal("/roms/original.nkit.iso",c.GameLocations().Single().SourcePath);
        var row=c.SharedCatalogPage("GameDisplayNames",0).Rows.Single();
        Assert.Equal(id,row[0]);Assert.Equal(wiki,row[3]);
    }
}
