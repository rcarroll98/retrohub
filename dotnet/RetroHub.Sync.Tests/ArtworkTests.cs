using System.Net;
using System.Text;
using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class ArtworkTests
{
    static readonly LibraryEntry Game = new("artgame", "Star Kart (USA)", "gamecube", false, "Remote", false);
    [Fact]
    public void Portrait_cover_and_wide_banner_share_the_ai_plan_without_stretching()
    {
        const string json="""{"subject":"compass","evidence":"wind-powered compass","shapes":[{"cutout":false,"smooth":true,"points":[[10,10],[90,10],[90,90],[10,90]]}]}""";
        var plan=OllamaSilhouette.Validate(json,"A wind-powered compass guides players.","local");
        foreach(var (format,width,height) in new[]{(ArtworkFormat.Cover,512,768),(ArtworkFormat.Banner,1536,512)})
        {
            byte[] image=AbstractArtwork.Render(Game,plan,format);
            Assert.Equal(width,System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(16,4)));
            Assert.Equal(height,System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(20,4)));
            string svg=AbstractArtwork.Svg(Game,plan,format);
            Assert.Contains($"viewBox=\"0 0 {width} {height}\"",svg);
            Assert.Contains(" Q",svg);
            var workflow=ArtworkRecipe.Workflow("local.safetensors",Game,plan.Subject,format);
            Assert.Equal(width,workflow["5"]!["inputs"]!["width"]!.GetValue<int>());
            Assert.Equal(height,workflow["5"]!["inputs"]!["height"]!.GetValue<int>());
        }
    }
    [Fact]
    public void Model_can_mix_smooth_curves_and_crisp_shapes_without_extra_colors()
    {
        const string json = """{"subject":"compass","evidence":"wind-powered compass","shapes":[{"cutout":false,"smooth":true,"points":[[10,10],[90,10],[90,90],[10,90]]},{"cutout":true,"smooth":false,"points":[[40,40],[60,40],[60,60],[40,60]]}]}""";
        var plan=OllamaSilhouette.Validate(json,"A wind-powered compass guides players.","local");
        string svg=AbstractArtwork.Svg(Game,plan);
        Assert.Contains(" Q",svg); Assert.Contains("<polygon",svg);
        var sharp=plan with { Shapes=plan.Shapes.Select(s=>s with { Smooth=false }).ToArray() };
        Assert.DoesNotContain(" Q",AbstractArtwork.Svg(Game,sharp));
        byte[] curved=AbstractArtwork.Render(Game,plan),angular=AbstractArtwork.Render(Game,sharp);
        Assert.False(curved.SequenceEqual(angular));
        int offset=8; using var compressed=new MemoryStream();
        while(offset<curved.Length)
        {
            int length=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(curved.AsSpan(offset,4));
            if(Encoding.ASCII.GetString(curved,offset+4,4)=="IDAT") compressed.Write(curved,offset+8,length);
            offset+=length+12;
        }
        compressed.Position=0; using var z=new System.IO.Compression.ZLibStream(compressed,System.IO.Compression.CompressionMode.Decompress);
        using var raw=new MemoryStream(); z.CopyTo(raw); byte[] pixels=raw.ToArray(); var colors=new HashSet<int>();
        for(int y=0;y<320;y++) for(int x=0;x<512;x++) { int p=y*1537+1+x*3; colors.Add(pixels[p]<<16|pixels[p+1]<<8|pixels[p+2]); }
        Assert.Equal(2,colors.Count);
    }
    [Fact]
    public async Task Designer_uses_local_model_output_and_detects_reasoning_support()
    {
        const string plan = """{"subject":"wind-powered compass","evidence":"wind-powered compass","shapes":[{"cutout":false,"points":[[10,20],[80,20],[50,90]]}]}""";
        int attempts=0;
        var api = new FakeApi(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/tags" => Json("""{"models":[{"name":"local-designer"}]}"""),
            "/api/show" => Json("""{"capabilities":["completion","thinking"]}"""),
            "/api/generate" => Json(JsonSerializer.Serialize(new { response = ++attempts == 1 ? plan.Replace("wind-powered compass","unsupported claim") : plan })),
            _ => throw new Exception("Unexpected request")
        });
        using var http = new HttpClient(api);
        var result = await new OllamaSilhouette(http,new Uri("http://127.0.0.1:11434/")).GenerateAsync("local-designer", "A previously unknown game", "Players guide a wind-powered compass through storms.", default);
        Assert.Equal("wind-powered compass",result.Subject); Assert.Equal(3,result.Shapes[0].Points.Count);
        Assert.All(api.Requests,r=>Assert.Equal("127.0.0.1",r.Host));
        using var body=JsonDocument.Parse(api.PostBody!); Assert.False(body.RootElement.GetProperty("think").GetBoolean());
        Assert.Contains("previously unknown game",body.RootElement.GetProperty("prompt").GetString());
        Assert.Equal(2,attempts); Assert.Contains("previous JSON was invalid",body.RootElement.GetProperty("prompt").GetString());
    }
    [Fact]
    public void Shared_silhouette_prompt_uses_console_colors_and_a_source_prop()
    {
        string vacuum = ArtworkRecipe.Prompt(Game, "Catch ghosts using a vacuum cleaner.");
        string racing = ArtworkRecipe.Prompt(Game with { SystemName = "psp" }, "A racing game.");
        Assert.Contains("vacuum cleaner", vacuum); Assert.Contains("lavender silhouette", vacuum);
        Assert.Contains("A racing game.", racing); Assert.Contains("steel blue silhouette", racing);
        foreach (string prompt in new[] { vacuum, racing })
        { Assert.Contains("Exactly two solid colors", prompt); Assert.Contains("No shading", prompt); Assert.Contains("no decorative lines", prompt); }
    }
    [Theory]
    [InlineData("Luigi's Mansion (USA).nkit", "Luigi's Mansion")]
    [InlineData("Gran Turismo (USA) (En,Fr,Es) (v1.00)", "Gran Turismo")]
    [InlineData("JSRF - Jet Set Radio Future (USA)", "Jet Set Radio Future")]
    public void Free_search_uses_the_game_name_without_dump_region_or_file_tags(string raw, string expected) => Assert.Equal(expected, WikipediaDescriptions.SearchTitle(raw));

    [Theory]
    [InlineData("https://example.com/")]
    [InlineData("http://192.168.1.5:8188/")]
    [InlineData("http://127.0.0.1:8188/?redirect=cloud")]
    [InlineData("file:///tmp/model")]
    public void Image_generation_cannot_be_configured_to_send_descriptions_to_a_remote_server(string address) =>
        Assert.Throws<IOException>(() => ArtworkRecipe.LocalEndpoint(address));

    [Fact]
    public void Localhost_is_normalized_and_prompts_include_the_description_and_system_palette()
    {
        Assert.Equal("127.0.0.1", ArtworkRecipe.LocalEndpoint("http://localhost:8188").Host);
        var graph = ArtworkRecipe.Workflow("installed.safetensors", Game, "A racer in a floating city.");
        string prompt = graph["6"]!["inputs"]!["text"]!.GetValue<string>();
        Assert.Contains("Exactly two solid colors", prompt);
        Assert.Contains("lavender", prompt); Assert.Contains("deep violet", prompt);
        Assert.Contains("no logos", prompt);
        Assert.Equal(512, graph["5"]!["inputs"]!["width"]!.GetValue<int>());
        Assert.Equal(320, graph["5"]!["inputs"]!["height"]!.GetValue<int>());
        Assert.Equal("installed.safetensors", graph["4"]!["inputs"]!["ckpt_name"]!.GetValue<string>());
    }
    [Fact]
    public void Model_supplied_geometry_is_rendered_without_subject_templates()
    {
        const string text = "Players guide a wind-powered compass through storms.";
        const string json = """{"subject":"wind-powered compass","evidence":"wind-powered compass","shapes":[{"cutout":false,"points":[[10,20],[80,20],[50,90]]},{"cutout":true,"points":[[40,40],[55,40],[50,55]]}]}""";
        var plan=OllamaSilhouette.Validate(json,text,"local-model");
        byte[] first=AbstractArtwork.Render(Game,plan);
        Assert.Equal(first,AbstractArtwork.Render(Game with { Id="another-game" },plan));
        Assert.Equal(512,System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(first.AsSpan(16,4)));
        Assert.Equal(320,System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(first.AsSpan(20,4)));
        string svg=AbstractArtwork.Svg(Game,plan);
        var erased=plan with { Shapes = [plan.Shapes[0], plan.Shapes[0] with { Cutout=true }] };
        Assert.Throws<IOException>(()=>AbstractArtwork.Render(Game,erased));
        Assert.DoesNotContain("script",svg); Assert.DoesNotContain("stroke",svg);
        Assert.Contains(ArtworkRecipe.Theme(Game.SystemName).Accent,svg);
        Assert.Throws<IOException>(()=>OllamaSilhouette.Validate(json.Replace("wind-powered compass","unsupported object"),text,"local-model"));
        Assert.Throws<IOException>(()=>OllamaSilhouette.Validate(json.Replace("[10,20]","[110,20]"),text,"local-model"));
        Assert.Throws<IOException>(()=>OllamaSilhouette.Validate(json.Replace("false","true"),text,"local-model"));
    }

    [Fact]
    public async Task Artwork_reuses_offline_wikipedia_description_for_the_matching_console()
    {
        await using var node = TestNode.Create(); var c = node.Node.Catalog;
        c.ImportOfflineWikipedia(new("wiki_123456789012345678901234", "Star Kart", "Star Kart", "A kart racer on GameCube.", "GameCube", "", "", "", "", "Racing", "Single-player", "https://en.wikipedia.org/wiki/Star_Kart"));
        var description = c.OfflineDescriptionFor(Game);
        Assert.Equal("A kart racer on GameCube.", description?.Text);
        Assert.Equal(Game.Id, description?.GameId);
        Assert.Equal(description, c.Description(Game.Id));
        Assert.Null(c.OfflineDescriptionFor(Game with { Id = "wrongconsole", SystemName = "psp" }));
    }

    [Fact]
    public void Glow_uses_picture_colors_instead_of_white_or_black_margins()
    {
        uint[] pixels = Enumerable.Repeat(0xFFFFFFu, 100).Concat(Enumerable.Repeat(0u, 100)).Concat(Enumerable.Repeat(0x50B428u, 20)).ToArray();
        Assert.Equal("#50B428", ArtworkColors.Dominant(pixels, "#000000"));
        Assert.Equal("#123456", ArtworkColors.Dominant([0, 0xFFFFFF], "#123456"));
    }

    [Fact]
    public async Task Free_description_is_matched_cached_and_attributed_without_an_api_key()
    {
        await using var node = TestNode.Create();
        var api = new FakeApi(request => request.RequestUri!.AbsolutePath.Contains("api.php")
            ? Json("""{"query":{"search":[{"title":"Star Kart (video game)"},{"title":"An unrelated studio"}]}}""")
            : Json("""{"type":"standard","title":"Star Kart (video game)","description":"2004 racing video game","extract":"Star Kart is a racing video game for GameCube set in a floating city."}"""));
        using var http = new HttpClient(api); var service = new WikipediaDescriptions(http);
        var description = await service.GetAsync(node.Node.Catalog, Game, CancellationToken.None);
        Assert.Contains("floating city", description!.Text);
        Assert.StartsWith("https://en.wikipedia.org/wiki/", description.SourceUrl);
        Assert.Equal(2, api.Calls);
        Assert.Equal(description, await service.GetAsync(node.Node.Catalog, Game, CancellationToken.None));
        Assert.Equal(2, api.Calls);
        Assert.All(api.Requests, r => Assert.Equal("en.wikipedia.org", r.Host));
        Assert.DoesNotContain("api_key", api.Requests[0].Query);
    }

    [Fact]
    public async Task Ambiguous_or_series_results_do_not_invent_a_game_description()
    {
        await using var node = TestNode.Create();
        var api = new FakeApi(request => request.RequestUri!.AbsolutePath.Contains("api.php")
            ? Json("""{"query":{"search":[{"title":"Star Kart"}]}}""")
            : Json("""{"type":"standard","title":"Star Kart","description":"Video game series","extract":"Star Kart is a series of games."}"""));
        using var http = new HttpClient(api);
        var result = await new WikipediaDescriptions(http).GetAsync(node.Node.Catalog, Game, CancellationToken.None);
        Assert.Equal("", result!.Text);
        await new WikipediaDescriptions(http).GetAsync(node.Node.Catalog, Game, CancellationToken.None);
        Assert.Equal(2, api.Calls);
    }

    [Fact]
    public async Task Local_model_workflow_polls_only_its_own_job_and_returns_the_png()
    {
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j0f8AAAAASUVORK5CYII=");
        var api = new FakeApi(request => request.RequestUri!.AbsolutePath switch
        {
            "/prompt" => Json("""{"prompt_id":"our-job"}"""),
            "/history/our-job" => Json("""{"our-job":{"outputs":{"9":{"images":[{"filename":"cover.png","subfolder":"RetroHub","type":"output"}]}}}}"""),
            "/view" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(png) },
            _ => throw new Exception("Unexpected model request")
        });
        using var http = new HttpClient(api);
        var model = new ComfyArtworkClient(http, new("http://127.0.0.1:8188"));
        Assert.Equal(png, await model.GenerateAsync("installed.safetensors", Game, "A racing game in a floating city.", CancellationToken.None));
        Assert.All(api.Requests, r => Assert.Equal("127.0.0.1", r.Host));
        Assert.Contains("gentle curves", api.PostBody!);
    }

    [Fact]
    public async Task Missing_description_never_queues_an_image_job()
    {
        var api = new FakeApi(_ => throw new Exception("Must not contact the model")); using var http = new HttpClient(api);
        var model = new ComfyArtworkClient(http, new("http://127.0.0.1:8188"));
        await Assert.ThrowsAsync<IOException>(() => model.GenerateAsync("model", Game, "", CancellationToken.None));
        Assert.Equal(0, api.Calls);
    }
    static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    sealed class FakeApi(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls; public List<Uri> Requests = []; public string? PostBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Requests.Add(request.RequestUri!);
            if (request.Content is not null) PostBody = await request.Content.ReadAsStringAsync(ct);
            return reply(request);
        }
    }
}
