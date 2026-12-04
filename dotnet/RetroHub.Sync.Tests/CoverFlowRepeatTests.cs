namespace RetroHub.Sync.Tests;

public class CoverFlowRepeatTests
{
    [Fact] public void HoldingGraduallyIncreasesSpeedWithoutAnUnboundedRepeatRate()
    {
        Assert.Equal(240,CoverFlowRepeat.IntervalMilliseconds(0));
        Assert.Equal(240,CoverFlowRepeat.IntervalMilliseconds(420));
        int previous=240;
        for(int ms=420;ms<10000;ms+=20)
        {
            int interval=CoverFlowRepeat.IntervalMilliseconds(ms);
            Assert.InRange(interval,100,previous);previous=interval;
        }
        Assert.Equal(100,previous);
        Assert.InRange(CoverFlowRepeat.IntervalMilliseconds(1320),160,180);
    }
}
