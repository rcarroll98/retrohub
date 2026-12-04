namespace RetroHub.Sync.Tests;

public class OutlineGlowTests
{
    [Fact]
    public void SameDistanceFromStraightAndCornerEdgesHasSameFade()
    {
        const int n=41;var mask=new byte[n*n];
        for(int y=15;y<=20;y++)for(int x=15;x<=20;x++)mask[y*n+x]=255;
        var glow=OutlineGlow.Alpha(mask,n,n,10);
        Assert.Equal(glow[20*n+25],glow[24*n+23]); // 5 pixels vs a 3-4-5 corner.
        Assert.Equal(glow[25*n+20],glow[20*n+25]);
        Assert.True(glow[20*n+22]>glow[20*n+25]);Assert.Equal(0,glow[20*n+32]);
    }
    [Fact]
    public void EmptyAndInternalCounterMasksDoNotProduceRectangleHalos()
    {
        const int n=31;var mask=new byte[n*n];Assert.All(OutlineGlow.Alpha(mask,n,n,6),x=>Assert.Equal(0,x));
        for(int y=8;y<=22;y++)for(int x=8;x<=22;x++)if(x is 8 or 22||y is 8 or 22)mask[y*n+x]=255;
        var glow=OutlineGlow.Alpha(mask,n,n,6);
        Assert.Equal(glow[15*n+10],glow[15*n+6]);Assert.Equal(0,glow[0]);
    }
}
