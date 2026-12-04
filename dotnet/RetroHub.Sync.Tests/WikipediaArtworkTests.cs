using System.Net;
using System.Text;

namespace RetroHub.Sync.Tests;

public sealed class WikipediaArtworkTests
{
    sealed class Gate:IMetadataRequestGate
    {
        public int Calls;
        public Task WaitAsync(CancellationToken ct) { Calls++; ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        public void BackOff(TimeSpan delay) { }
    }
    sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> response):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var result=response(request); result.RequestMessage=request; return Task.FromResult(result);
        }
    }
    static HttpResponseMessage Json(string text)=>new(HttpStatusCode.OK) { Content=new StringContent(text,Encoding.UTF8,"application/json") };
    [Fact]
    public async Task Lead_image_download_preserves_attribution_and_uses_shared_gate()
    {
        var gate=new Gate(); int step=0;
        using var http=new HttpClient(new Handler(request=>
        {
            step++;
            if(step==1) { Assert.Contains("pilicense=any",request.RequestUri!.Query); return Json("""{"query":{"pages":[{"pageimage":"Example cover.png"}]}}"""); }
            if(step==2) return Json("""{"query":{"pages":[{"imageinfo":[{"thumburl":"https://upload.wikimedia.org/wikipedia/en/thumb/a/ab/Example.png/400px-Example.png","descriptionurl":"https://en.wikipedia.org/wiki/File:Example_cover.png","extmetadata":{"Artist":{"value":"<b>Example artist</b>"},"LicenseShortName":{"value":"Non-free"}}}]}]}}""");
            return new(HttpStatusCode.OK) { Content=new ByteArrayContent([137,80,78,71,13,10,26,10,0]) { Headers={ContentType=new("image/png")} } };
        }));
        var client=new WikipediaArtworkClient(http,gate);
        var image=await client.FindAsync("Example (video game)",CancellationToken.None);
        Assert.NotNull(image); Assert.Equal("Example artist",image.Artist); Assert.Equal("Non-free",image.License);
        var download=await client.DownloadAsync(image,CancellationToken.None);
        Assert.Equal(".png",download.Extension); Assert.Equal(3,gate.Calls);
        using var c=Catalog.Open(":memory:","test","test");
        string id="wiki_123456789012345678901234";
        c.SaveWikipediaArtwork(id,image,download.Extension);
        Assert.Equal(image,c.WikipediaArtwork(id)!.Value.Image);
    }
    [Fact]
    public async Task Missing_image_keeps_fallback_and_non_image_payload_is_rejected()
    {
        using var missing=new HttpClient(new Handler(_=>Json("""{"query":{"pages":[{"title":"No image"}]}}""")));
        Assert.Null(await new WikipediaArtworkClient(missing,new Gate()).FindAsync("No image",CancellationToken.None));
        using var html=new HttpClient(new Handler(_=>new(HttpStatusCode.OK) { Content=new StringContent("<html>Not an image</html>") }));
        var image=new WikipediaImage("File:Example","https://upload.wikimedia.org/wikipedia/en/example.png","https://en.wikipedia.org/wiki/File:Example","","");
        await Assert.ThrowsAsync<IOException>(()=>new WikipediaArtworkClient(html,new Gate()).DownloadAsync(image,CancellationToken.None));
    }
    [Theory]
    [InlineData("http://upload.wikimedia.org/image.png")]
    [InlineData("https://upload.wikimedia.org.evil.example/image.png")]
    [InlineData("https://127.0.0.1/image.png")]
    [InlineData("https://upload.wikimedia.org:8443/image.png")]
    public void Unexpected_image_hosts_are_rejected(string url)=>Assert.False(WikipediaArtworkClient.AllowedImageUrl(url));
}
