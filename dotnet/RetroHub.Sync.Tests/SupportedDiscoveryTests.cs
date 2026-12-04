using System.Runtime.InteropServices;

namespace RetroHub.Sync.Tests;

public sealed class SupportedDiscoveryTests
{
    [Theory]
    [InlineData("Windows, PlayStation 2, Xbox",true)]
    [InlineData("Nintendo GameCube; Wii",true)]
    [InlineData("PlayStation Portable",true)]
    [InlineData("Xbox 360, Xbox One, Xbox Series X/S",false)]
    [InlineData("Wii U, Nintendo Switch",false)]
    [InlineData("PlayStation, PlayStation 3, PlayStation 5",false)]
    [InlineData("Windows, Android, iOS",false)]
    [InlineData("",false)]
    [InlineData("Xbox PlayStation 2 Game Boy Advance GameCube",true)]
    [InlineData("Windows PlayStation 2 Xbox 360 PlayStation 3",true)]
    [InlineData("Xbox 360 Xbox One Xbox Series X/S Wii U PlayStation 3",false)]
    [InlineData("Xbox Live Arcade",false)]
    public void Platform_match_uses_whole_tokens(string platforms,bool supported)
        =>Assert.Equal(supported,EmulatorChoice.SupportsCatalogPlatforms(platforms,Architecture.X64));

    [Fact]
    public void Filtering_precedes_pagination_and_keeps_collection_and_series_counts_consistent()
    {
        using var c=Catalog.Open(":memory:","test","test");
        OfflineWikipediaGame Game(string suffix,string title,string platform)=>new("wiki_12345678901234567890123"+suffix,title,title,"The game explores clockwork cities.",platform,"Example series","","","2001","Adventure","Single-player","https://en.wikipedia.org/wiki/Example");
        var unsupported=Game("1","A unsupported","Xbox 360");
        var supported=Game("2","B supported","PlayStation 2");
        c.ImportOfflineWikipediaBatch([unsupported,supported]);
        var batch=c.NextCollectionSources("model");
        c.SaveGeneratedCollections("model",batch,[new("Mechanical worlds","Clockwork settings.",[new(unsupported.Id,"clockwork cities","supported",.95,"Test evidence review","test-review"),new(supported.Id,"clockwork cities","supported",.95,"Test evidence review","test-review")])]);
        var page=c.BrowseMetadataPage("discovery","","",false,0,1,supportedOnly:true);
        Assert.Equal(1,page.Total); Assert.Equal(supported.Id,Assert.Single(page.Games).Id);
        Assert.Empty(c.BrowseMetadataPage("discovery","","",false,1,1,supportedOnly:true).Games);
        Assert.Equal(2,c.BrowseMetadataPage("discovery","","",false,0).Total);
        Assert.Equal(1,Assert.Single(c.SeriesCollections(supportedOnly:true)).Games);
        Assert.Equal(supported.Id,Assert.Single(c.CollectionGames("series","Example series",supportedOnly:true)).Id);
        var collection=Assert.Single(c.GeneratedCollections(supportedOnly:true));
        Assert.Equal(1,collection.Count);
        Assert.Equal(supported.Id,Assert.Single(c.GeneratedCollectionGames(collection.Id,supportedOnly:true)).Id);
        Assert.Equal(2,Assert.Single(c.GeneratedCollections()).Count);
    }
}
