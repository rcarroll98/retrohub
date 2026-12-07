namespace RetroHub.Sync.Tests;

public class UnifiedGamesTests
{
    static readonly string Hash=new('a',64),Other=new('b',64);
    [Fact]
    public void ExactCopiesHaveOneCardButKeepOriginalRowsAndHistories()
    {
        using var c=Catalog.Open(":memory:","local","Handheld");
        var a=c.AddLocalGame("Example","gamecube",Hash,100);
        var b=c.AddLocalGame("Example (USA)","gamecube",Hash,100);
        c.AddLocalGame("Example revision 2","gamecube",Other,100);
        c.AddLocalGame("Example","ps2",Hash,100);
        c.CheckpointPlay("sessionA",a,TimeSpan.FromMinutes(2),DateTimeOffset.UtcNow);
        c.CheckpointPlay("sessionB",b,TimeSpan.FromMinutes(3),DateTimeOffset.UtcNow);
        c.AddSnapshot("saveA",a,Other,"local",null,DateTimeOffset.UtcNow);
        c.AddSnapshot("saveB",b,Other,"local",null,DateTimeOffset.UtcNow);
        Assert.Equal(4,c.Library().Count);Assert.Equal(3,c.UnifiedLibrary().Count);
        Assert.Equal(c.UnifiedGame(a)!.Id,c.UnifiedGame(b)!.Id);
        Assert.Equal(TimeSpan.FromMinutes(5),c.UnifiedActivity(a).Played);
        Assert.Equal(2,c.UnifiedSnapshots(a).Count);
        Assert.Single(c.Snapshots(a));Assert.Single(c.Snapshots(b));
        Assert.Contains(c.UnifiedLibrary(),g=>g.SystemName=="ps2");
    }
    [Fact]
    public void BrowseCardsPreferInstalledVersionsAndKeepVersionSpecificSaves()
    {
        using var c = Catalog.Open(":memory:", "local", "Handheld");
        var installed = c.AddLocalGame("Example (USA)", "gamecube", Hash, 100);
        var otherConsole = c.AddLocalGame("Example", "ps2", new string('c', 64), 200);
        c.UpsertPeer("pc", "pc.tailcat", 1234, "reached");
        c.ApplyRemote(new() { DeviceId = "pc", Games = [new() { Id = "europe", Title = "Example (Europe)",
            System = "gcm", Sha256 = Other, Size = 120 }] }, _ => false);
        c.AddSnapshot("save-usa", installed, Hash, "local", null, DateTimeOffset.UtcNow);
        c.AddSnapshot("save-europe", "europe", Other, "pc", null, DateTimeOffset.UtcNow);

        var library = c.BrowseLibrary(["europe", installed]);

        Assert.Equal(2, library.Games.Count);
        Assert.Equal(installed, library.Aliases["europe"]);
        Assert.Equal(otherConsole, library.Aliases[otherConsole]);
        Assert.Equal([installed, "europe"], library.Versions[installed].Select(version => version.Game.Id));
        Assert.Equal("save-usa", Assert.Single(c.UnifiedSnapshots(installed)).Id);
        Assert.Equal("save-europe", Assert.Single(c.UnifiedSnapshots("europe")).Id);
        Assert.Equal(3, c.Library().Count);

        c.MarkGameDownloaded("europe");
        Assert.Equal("europe", c.BrowseLibrary(["europe", installed]).Aliases[installed]);
    }
    [Fact]
    public void OnlyAdvertisedLocalCopiesAreConfirmedAndRemovalClearsThem()
    {
        using var c=Catalog.Open(":memory:","local","Handheld");
        var id=c.AddLocalGame("Example","gamecube",Hash,100);
        c.UpsertPeer("pc","pc.tailcat",1234,"reached");c.SaveDeviceName("pc","Living room PC");
        var manifest=new ManifestDocument {DeviceId="pc",AvailableGameHashes=[Hash],Games=[new(){Id=id,Title="Example",System="gamecube",Sha256=Hash,Size=100}]};
        c.ApplyRemote(manifest,_=>true);
        c.SetSyncState("pc",DateTimeOffset.UtcNow,"test");
        var device=Assert.Single(c.GameDevices(id),d=>!d.Local);
        Assert.True(device.Confirmed);Assert.Equal("Online",device.Status);Assert.Equal("Living room PC",device.Name);
        c.UpdatePeerConnection(c.FindPeer("pc")!,"unreachable");
        Assert.Equal("Offline",c.GameDevices(id).Single(d=>!d.Local).Status);
        manifest.AvailableGameHashes=[];c.ApplyRemote(manifest,_=>true);
        Assert.DoesNotContain(c.GameDevices(id),d=>!d.Local);
    }
    [Fact]
    public void CachedCatalogFromLegacyClientIsNotProofOfPossessionOrOnlineStatus()
    {
        using var c=Catalog.Open(":memory:","local","Handheld");
        c.UpsertPeer("old","old.tailcat",1234,"reached");
        c.ApplyRemote(new(){DeviceId="old",Games=[new(){Id="game",Title="Example",System="gamecube",Sha256=Hash,Size=100}]},_=>false);
        var copy=Assert.Single(c.GameDevices("game"));
        Assert.False(copy.Confirmed);Assert.Equal("Status unknown",copy.Status);
        Assert.Empty(c.BuildManifest().AvailableGameHashes!);
    }
}
