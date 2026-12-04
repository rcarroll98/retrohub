namespace RetroHub.Sync.Tests;

public class CoverFlowWindowTests
{
    [Fact] public void AlphabetStartsCenteredWithEndOfAlphabetOnLeft()
    {
        var window=CoverFlowWindow.Indices(26,0,true);
        Assert.Equal(new[]{22,23,24,25,0,1,2,3,4},window);
        Assert.Equal(25,CoverFlowWindow.Wrap(-1,26));Assert.Equal(0,CoverFlowWindow.Wrap(26,26));
    }
    [Fact] public void SmallLibrariesHaveUniqueCoversAndLinearWindowsRemainAvailable()
    {
        Assert.Equal(new[]{3,4,0,1,2},CoverFlowWindow.Indices(5,0,true));
        Assert.Equal(new[]{0},CoverFlowWindow.Indices(1,0,true));
        Assert.Empty(CoverFlowWindow.Indices(0,0,true));
        Assert.Equal(new[]{0,1,2,3,4},CoverFlowWindow.Indices(26,0,false));
    }
    [Fact] public void RecentHistoryCentersNewestAndWrapsToOldestOnLeft()
    {
        var games=Enumerable.Range(0,5).Select(i=>new LibraryEntry(i.ToString(),"Game "+i,"psp",true,"",false)).ToArray();
        var recent=LibraryShelves.LastPlayed(games,["0","1","2","3","4"],"0");
        var window=CoverFlowWindow.Indices(recent.Count,0,true,radius:6);
        int center=window.Length/2;
        Assert.Equal("0",recent[window[center]].Id);
        Assert.Equal("4",recent[window[center-1]].Id);
        Assert.Equal("1",recent[window[center+1]].Id);
        Assert.Equal(4,CoverFlowWindow.Wrap(-1,recent.Count));
        Assert.Equal(0,CoverFlowWindow.Wrap(5,recent.Count));
    }
    [Fact] public void PreloadWindowIncludesOffscreenNeighboursWhileRemainingBounded()
    {
        var window=CoverFlowWindow.Indices(100,0,true,radius:6);
        Assert.Equal(13,window.Length);Assert.Equal(0,window[6]);Assert.Equal(99,window[5]);
        Assert.Equal(window.Length,window.Distinct().Count());
    }
}
