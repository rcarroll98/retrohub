namespace RetroHub.Sync.Tests;

public class GameCardAvailabilityTests
{
    static GameDeviceCopy Peer(bool confirmed,string status)=>new("peer","PC",false,confirmed,status,null);
    [Fact]
    public void InstalledCopyAlwaysShowsCheckmark()=>Assert.Equal(GameCardAvailability.Installed,GameCardStatus.For(true,[Peer(true,"Offline")]));
    [Fact]
    public void ConfirmedOnlineSourceShowsCloudDownload()=>Assert.Equal(GameCardAvailability.Downloadable,GameCardStatus.For(false,[Peer(true,"Offline"),Peer(true,"Online")]));
    [Fact]
    public void LocalInventoryWinsOverOfflineSource()=>Assert.Equal(GameCardAvailability.Installed,
        GameCardStatus.For(false,[Peer(true,"Offline"),new("local","Handheld",true,true,"This device",null)]));
    [Fact]
    public void ConnectionAndInstallationChangesAreReevaluated()
    {
        Assert.Equal(GameCardAvailability.Unavailable,GameCardStatus.For(false,[Peer(true,"Offline")]));
        Assert.Equal(GameCardAvailability.Downloadable,GameCardStatus.For(false,[Peer(true,"Online")]));
        Assert.Equal(GameCardAvailability.Installed,GameCardStatus.For(true,[Peer(true,"Offline")]));
    }
    [Theory]
    [InlineData(true,"Offline")]
    [InlineData(true,"Status unknown")]
    [InlineData(false,"Online")]
    public void UnconfirmedOrUnavailableSourceDoesNotAdvertiseDownload(bool confirmed,string status)=>Assert.Equal(GameCardAvailability.Unavailable,GameCardStatus.For(false,[Peer(confirmed,status)]));
}
