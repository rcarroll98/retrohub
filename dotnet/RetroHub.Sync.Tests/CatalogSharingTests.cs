namespace RetroHub.Sync.Tests;

public sealed class CatalogSharingTests
{
    [Fact]
    public async Task Legacy_inventory_does_not_advertise_new_optional_tables()
    {
        await using var pc=TestNode.Create();await using var phone=TestNode.Create();await TestNode.Pair(pc,phone);
        foreach(string path in new[]{"/v1/catalog","/v2/catalog"})
        {
            var headers=RequestSigning.Headers(phone.Node.Catalog.DeviceId,phone.Node.Credentials.LocalCredential,"GET",path,[],null,DateTimeOffset.UtcNow);
            headers[DeviceIdentity.SignatureHeader]=DeviceIdentity.Sign(phone.Node.Credentials.LocalSigningKey,RequestSigning.Canonical("GET",path,long.Parse(headers[RequestSigning.TimestampHeader]),[],null));
            var response=await HttpExchange.SendAsync("127.0.0.1",pc.Node.Port,"GET",path,[],headers,CancellationToken.None);
            Assert.Equal(200,response.Status);
            var inventory=System.Text.Json.JsonSerializer.Deserialize<List<CatalogTable>>(response.Body,JsonOptions.Value)!;
            Assert.Equal(path.StartsWith("/v2"),inventory.Any(t=>t.Name=="GameAbout"));
            Assert.Equal(path.StartsWith("/v2"),inventory.Any(t=>t.Name=="GameDisplayNames"));
        }
    }
    static OfflineWikipediaGame Game(string id,string title)=>new(id,title,title,"Example is a spin-off of the Example series.","PSP","Example series","Developer","Publisher","2004","Action","Single-player","https://en.wikipedia.org/wiki/Example");
    [Fact]
    public async Task Paired_devices_merge_catalog_guides_and_images_both_ways_without_rom_downloads()
    {
        await using var pc=TestNode.Create(autoDownloadGames:false); await using var phone=TestNode.Create(autoDownloadGames:false);
        const string a="wiki_123456789012345678901234",b="wiki_223456789012345678901234";
        pc.Node.Catalog.ImportOfflineWikipedia(Game(a,"Example")); phone.Node.Catalog.ImportOfflineWikipedia(Game(b,"Second"));
        pc.Node.Catalog.SetMetadataValue("secret-local-setting","private");
        pc.Node.Catalog.SaveSeriesGuide("Example series",new(a,"spinoff","Example is a spin-off of the Example series.","none","",SeriesGuidePolicy.Hash(pc.Node.Catalog.CollectionInputText(a)),"model","Reviewed."));
        pc.Node.Catalog.SaveAbout(new(a,GameAboutPolicy.Hash(pc.Node.Catalog.AboutInputText(a)),"model",[]));
        string art=Path.Combine(pc.Root,"covers","wikipedia",a+".png"); Directory.CreateDirectory(Path.GetDirectoryName(art)!);
        byte[] png=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aGnQAAAAASUVORK5CYII="); File.WriteAllBytes(art,png);
        string banner=Path.Combine(phone.Root,"banners","generated",b+".png"); Directory.CreateDirectory(Path.GetDirectoryName(banner)!); File.WriteAllBytes(banner,png);
        await TestNode.Pair(pc,phone); await pc.Node.SyncWithAsync(phone.Node.Catalog.DeviceId);
        Assert.NotNull(phone.Node.Catalog.Discovery(a)); Assert.NotNull(pc.Node.Catalog.Discovery(b));
        Assert.Equal("spinoff",phone.Node.Catalog.SeriesGuides("Example series")[a].Role);
        Assert.NotNull(phone.Node.Catalog.About(a));
        Assert.Equal("",phone.Node.Catalog.MetadataValue("seriesStartingPoint-EXAMPLE SERIES"));
        Assert.Equal(png,File.ReadAllBytes(Path.Combine(phone.Root,"covers","wikipedia",a+".png")));
        Assert.Equal(png,File.ReadAllBytes(Path.Combine(pc.Root,"banners","generated",b+".png")));
        Assert.Equal("",phone.Node.Catalog.MetadataValue("secret-local-setting")); Assert.Empty(phone.Node.Catalog.Library());
        string hash=phone.Node.Catalog.SharedCatalogIndex().Single(t=>t.Name=="DiscoveryGames").Hash;
        await phone.Node.SyncWithAsync(pc.Node.Catalog.DeviceId);
        Assert.Equal(hash,phone.Node.Catalog.SharedCatalogIndex().Single(t=>t.Name=="DiscoveryGames").Hash);
    }
    [Fact]
    public void Private_tables_and_schema_changes_are_rejected_and_older_rows_do_not_replace_newer()
    {
        using var source=Catalog.Open(":memory:","test","test"); using var target=Catalog.Open(":memory:","other","other");
        const string id="wiki_123456789012345678901234"; source.ImportOfflineWikipedia(Game(id,"Example"));
        Assert.Throws<IOException>(()=>source.SharedCatalogPage("Devices",0));
        Assert.Throws<IOException>(()=>target.MergeSharedCatalogPage("DiscoveryGames",new(["Id"],[[id]])));
        target.SaveDescription(new(id,"Newer source","Example","https://en.wikipedia.org/wiki/Example",DateTimeOffset.UtcNow.AddHours(1)));
        target.MergeSharedCatalogPage("GameDescriptions",source.SharedCatalogPage("GameDescriptions",0));
        Assert.Equal("Newer source",target.Description(id)!.Text);
    }
}
