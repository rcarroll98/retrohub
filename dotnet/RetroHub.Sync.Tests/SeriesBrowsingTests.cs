namespace RetroHub.Sync.Tests;

public sealed class SeriesBrowsingTests
{
    [Fact]
    public void Series_grid_counts_and_platform_badges_reflect_supported_catalog_coverage()
    {
        using var c=Catalog.Open(":memory:","test","test");
        OfflineWikipediaGame Game(string suffix,string platform,string series)=>new("wiki_12345678901234567890123"+suffix,"Game "+suffix,"Game "+suffix,"An adventure game.",platform,series,"","","2001","Adventure","Single-player","https://en.wikipedia.org/wiki/Example");
        c.ImportOfflineWikipediaBatch([Game("1","PlayStation 2, Windows","Example"),Game("2","PlayStation Portable","example"),Game("3","Xbox 360","Example")]);
        var shelf=Assert.Single(c.SeriesShelves());
        Assert.Equal(2,shelf.Games.Count); Assert.Equal(new[]{"ps2","psp"},shelf.Systems);
        Assert.Equal(3,Assert.Single(c.SeriesShelves(supportedOnly:false)).Games.Count);
        Assert.Equal(3,c.CollectionGames("series","Example").Count);
    }
    [Fact]
    public void Release_year_sort_is_stable_and_keeps_unknown_years_last_in_both_directions()
    {
        using var c=Catalog.Open(":memory:","test","test");
        OfflineWikipediaGame Game(string suffix,string title,string release)=>new("wiki_12345678901234567890123"+suffix,title,title,"An adventure game.","PSP","Example","","",release,"Adventure","Single-player","https://en.wikipedia.org/wiki/Example");
        c.ImportOfflineWikipediaBatch([Game("1","Alpha","JP: 2003; US: 2004"),Game("2","Beta","2001"),Game("3","Gamma","Unknown"),Game("4","Delta","2003")]);
        var games=c.CollectionGames("series","Example");
        Assert.Equal(new[]{"Beta","Alpha","Delta","Gamma"},c.OrderSeriesGames(games,SeriesOrder.OldestFirst).Select(g=>g.Title));
        Assert.Equal(new[]{"Alpha","Delta","Beta","Gamma"},c.OrderSeriesGames(games,SeriesOrder.NewestFirst).Select(g=>g.Title));
        Assert.Equal(new[]{"Alpha","Beta","Delta","Gamma"},c.OrderSeriesGames(games,SeriesOrder.Title).Select(g=>g.Title));
    }
}
