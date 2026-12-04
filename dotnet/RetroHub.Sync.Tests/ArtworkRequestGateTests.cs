namespace RetroHub.Sync.Tests;

public sealed class ArtworkRequestGateTests
{
    [Fact]
    public void Pictures_are_thirty_seconds_apart_even_when_lookup_requests_are_faster()
    {
        using var c=Catalog.Open(":memory:","test","test"); var now=DateTimeOffset.UtcNow;
        Assert.Equal(TimeSpan.Zero,c.ClaimArtworkRequest(now,TimeSpan.FromSeconds(10),imageDownload:true));
        Assert.Equal(TimeSpan.Zero,c.ClaimArtworkRequest(now.AddSeconds(10),TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(20),c.ClaimArtworkRequest(now.AddSeconds(10),TimeSpan.FromSeconds(10),imageDownload:true));
        Assert.Equal(TimeSpan.Zero,c.ClaimArtworkRequest(now.AddSeconds(30),TimeSpan.FromSeconds(10),imageDownload:true));
        Assert.Equal(TimeSpan.FromSeconds(30),c.ClaimArtworkRequest(now.AddSeconds(30),TimeSpan.FromSeconds(10),imageDownload:true));
        c.BackOffArtworkUntil(now.AddMinutes(5));
        Assert.Equal(TimeSpan.FromMinutes(4.5),c.ClaimArtworkRequest(now.AddSeconds(30),TimeSpan.FromSeconds(10),imageDownload:true));
    }
    [Fact]
    public void Artwork_uses_ten_seconds_without_changing_the_metadata_interval()
    {
        using var c=Catalog.Open(":memory:","test","test");
        var now=DateTimeOffset.UtcNow;
        Assert.Equal(TimeSpan.Zero,c.ClaimMetadataRequest(now,TimeSpan.FromMinutes(1)));
        Assert.Equal(TimeSpan.Zero,c.ClaimArtworkRequest(now,TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(10),c.ClaimArtworkRequest(now,TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.Zero,c.ClaimArtworkRequest(now.AddSeconds(10),TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromSeconds(50),c.ClaimMetadataRequest(now.AddSeconds(10),TimeSpan.FromMinutes(1)));
        c.BackOffArtworkUntil(now.AddMinutes(5));
        Assert.Equal(TimeSpan.FromMinutes(5),c.ClaimArtworkRequest(now,TimeSpan.FromSeconds(10)));
        Assert.Equal(TimeSpan.FromMinutes(5),c.ClaimMetadataRequest(now,TimeSpan.FromMinutes(1)));
    }
    [Fact]
    public async Task Gate_waits_and_does_not_reduce_a_server_requested_pause()
    {
        using var c=Catalog.Open(":memory:","test","test");
        var now=DateTimeOffset.UtcNow; var waits=new List<TimeSpan>();
        var gate=new CatalogArtworkGate(c,clock:()=>now,delay:(wait,_)=> { waits.Add(wait); now=now.Add(wait); return Task.CompletedTask; });
        await gate.WaitAsync(CancellationToken.None);
        await gate.WaitAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(10),Assert.Single(waits));
        gate.BackOff(TimeSpan.FromMinutes(5)); gate.BackOff(TimeSpan.FromSeconds(5));
        await gate.WaitAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMinutes(5),waits.Last());
    }
}
