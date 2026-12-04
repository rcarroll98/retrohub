using Xunit;
namespace RetroHub.Sync.Tests;

public class VerticalFocusTests
{
    [Theory]
    [InlineData(20)]
    [InlineData(1050)]
    public void UpFromConsoleReturnsToWideRecentRow(double x)
    {
        FocusFrame origin=new(2,x,800,175,260);
        FocusFrame[] frames=[new(0,1050,0,200,50),new(1,0,90,1280,620),origin];
        Assert.Equal(1,VerticalFocus.Next(origin,frames,-1));
    }
    [Fact]
    public void AdjacentRowKeepsClosestColumn()
    {
        FocusFrame origin=new(0,220,100,175,260);
        FocusFrame[] frames=[origin,new(1,20,450,175,260),new(2,220,450,175,260)];
        Assert.Equal(2,VerticalFocus.Next(origin,frames,1));
    }
    [Fact]
    public void DetailsReturnToPlayAndDoNotWrapAboveIt()
    {
        FocusFrame play=new(0,20,300,170,46),source=new(1,20,700,1100,50);
        Assert.Equal(0,VerticalFocus.Next(source,[play,source],-1));
        Assert.Equal(-1,VerticalFocus.Next(play,[play,source],-1));
    }
}
