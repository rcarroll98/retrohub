namespace RetroHub.Sync.Tests;

public sealed class ScreenScraperTests
{
    static readonly ScreenScraperCredentials Creds = new("user", "p@ss word&x", "dev", " devsecret ");

    [Theory]
    [InlineData("gamecube", 13)]
    [InlineData("gc", 13)]
    [InlineData("gcm", 13)]
    [InlineData("dol", 13)]
    [InlineData("tgc", 13)]
    [InlineData("GameCube", 13)]
    [InlineData("wii", 16)]
    [InlineData("wbfs", 16)]
    [InlineData("rvz", 16)]
    [InlineData("wia", 16)]
    [InlineData("gcz", 16)]
    [InlineData("wad", 16)]
    [InlineData("ps2", 58)]
    [InlineData("iso", 58)]
    [InlineData("cso", 58)]
    [InlineData("chd", 58)]
    [InlineData("gba", 12)]
    [InlineData("psp", 61)]
    [InlineData("PSP", 61)]
    [InlineData("pbp", 61)]
    [InlineData("xbox", 32)]
    [InlineData("xiso", 32)]
    public void Catalog_systems_use_the_public_screenscraper_ids(string system, int id)
    {
        Assert.True(ScreenScraper.TrySystemId(system, out var mapped));
        Assert.Equal(id, mapped);
    }

    [Theory]
    [InlineData("homebrew")]
    [InlineData("nes")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_systems_are_not_given_an_id(string? system)
    {
        Assert.False(ScreenScraper.TrySystemId(system, out _));
    }

    [Fact]
    public void Search_url_is_refused_without_a_developer_id_or_password()
    {
        Assert.Null(ScreenScraper.SearchUrl(new ScreenScraperCredentials("user", "pw", "", "dp"), "gamecube", "Sunshine"));
        Assert.Null(ScreenScraper.SearchUrl(new ScreenScraperCredentials("user", "pw", "dev", "  "), "gamecube", "Sunshine"));
        Assert.Null(ScreenScraper.SearchUrl(Creds, "homebrew", "Brew"));
        Assert.Null(ScreenScraper.SearchUrl(Creds, "gamecube", "  "));
    }

    [Fact]
    public void Search_url_asks_for_one_library_title_on_its_system()
    {
        var url = ScreenScraper.SearchUrl(Creds, "wii", "Super Mario Sunshine");

        Assert.NotNull(url);
        var uri = new Uri(url);
        Assert.Equal("https://api.screenscraper.fr/api2/jeuRecherche.php", uri.GetLeftPart(UriPartial.Path));
        Assert.DoesNotContain("jeuInfos", uri.AbsolutePath, StringComparison.Ordinal);
        var query = Query(uri.Query);
        Assert.Equal("dev", query["devid"]);
        Assert.Equal(" devsecret ", query["devpassword"]);
        Assert.Equal("RetroHub", query["softname"]);
        Assert.Equal("json", query["output"]);
        Assert.Equal("user", query["ssid"]);
        Assert.Equal("p@ss word&x", query["sspassword"]);
        Assert.Equal("16", query["systemeid"]);
        Assert.Equal("Super Mario Sunshine", query["recherche"]);

        var anonymous = ScreenScraper.SearchUrl(new ScreenScraperCredentials(" ", " ", "dev", "pw"), "gba", "Quest");
        var anonQuery = Query(new Uri(anonymous!).Query);
        Assert.Equal("12", anonQuery["systemeid"]);
        Assert.False(anonQuery.ContainsKey("ssid"));
        Assert.False(anonQuery.ContainsKey("sspassword"));
    }

    [Fact]
    public void Missing_developer_credentials_are_named_before_any_request()
    {
        var missing = ScreenScraper.RequiredCredentials(new ScreenScraperCredentials("user", "pw", "", "secret"));
        var userOnly = ScreenScraper.RequiredCredentials(new ScreenScraperCredentials("", "", "dev", "secret"));

        Assert.Contains("developer id", missing, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("developer password", missing, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not called", missing, StringComparison.OrdinalIgnoreCase);
        Assert.Null(userOnly);
    }

    [Fact]
    public void All_system_and_title_stay_inside_the_library()
    {
        var games = new[]
        {
            Game("a", "Sunshine", "gamecube"),
            Game("b", "Wind Waker", "gcm"),
            Game("c", "Halo", "xbox"),
            Game("d", "Party", "wbfs"),
            Game("e", "Brew", "homebrew")
        };

        Assert.Equal(["a", "b", "c", "d", "e"], Ids(ScreenScraper.Choose(games, ScreenScrapeScope.All, null, null)));
        Assert.Equal(["a", "b"], Ids(ScreenScraper.Choose(games, ScreenScrapeScope.System, "GameCube", null)));
        Assert.Equal(["d"], Ids(ScreenScraper.Choose(games, ScreenScrapeScope.System, "Wii", "a")));
        Assert.Equal(["c"], Ids(ScreenScraper.Choose(games, ScreenScrapeScope.Title, "Xbox", "c")));
        Assert.Empty(ScreenScraper.Choose(games, ScreenScrapeScope.System, "PlayStation 2", null));
        Assert.Empty(ScreenScraper.Choose(games, ScreenScrapeScope.Title, "Xbox", "missing"));
    }

    [Fact]
    public void Box_art_matches_the_title_and_prefers_a_world_2d_box()
    {
        const string json = """
            {
              "response": {
                "jeux": [
                  {
                    "id": "1",
                    "noms": [ { "region": "us", "text": "Other Game" } ],
                    "medias": [
                      { "type": "box-2D", "region": "wor", "url": "https://www.screenscraper.fr/api2/mediaJeu.php?media=other" }
                    ]
                  },
                  {
                    "id": "2",
                    "noms": [
                      { "region": "ss", "text": "Super Mario Sunshine" },
                      { "region": "us", "text": "Super Mario Sunshine" }
                    ],
                    "medias": [
                      { "type": "wheel", "region": "wor", "url": "https://www.screenscraper.fr/api2/mediaJeu.php?media=wheel" },
                      { "type": "box-2D", "region": "eu", "url": "https://www.screenscraper.fr/api2/mediaJeu.php?media=box-2D(eu)" },
                      { "type": "box-2D", "region": "wor", "url": "https://www.screenscraper.fr/api2/mediaJeu.php?media=box-2D(wor)", "format": "png" }
                    ]
                  }
                ]
              }
            }
            """;

        var match = ScreenScraper.Match(json, "Super Mario Sunshine (USA)");

        Assert.True(match.Found);
        Assert.Equal("https://www.screenscraper.fr/api2/mediaJeu.php?media=box-2D(wor)", match.BoxUrl);
        Assert.False(ScreenScraper.Match(json, "Mario").Found);
    }

    [Fact]
    public void A_2d_side_is_used_only_when_the_front_box_is_missing()
    {
        const string json = """
            { "response": { "jeu": {
              "noms": { "region": "us", "text": "Halo" },
              "medias": { "type": "box-2D-side", "region": "us", "url": "https://api.screenscraper.fr/api2/mediaJeu.php?media=side" }
            } } }
            """;

        var match = ScreenScraper.Match(json, "Halo");

        Assert.True(match.Found);
        Assert.Contains("media=side", match.BoxUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void Media_urls_stay_on_screenscraper_and_keep_an_existing_developer_id()
    {
        var kept = ScreenScraper.AuthorizedMedia(
            "https://api.screenscraper.fr/api2/mediaJeu.php?devid=keep&devpassword=keeppass&media=box-2D(us)",
            Creds);
        var added = ScreenScraper.AuthorizedMedia(
            "https://www.screenscraper.fr/api2/mediaJeu.php?media=box-2D(wor)",
            Creds);

        Assert.NotNull(kept);
        Assert.Equal("keep", Query(kept.Query)["devid"]);
        Assert.Equal("keeppass", Query(kept.Query)["devpassword"]);
        Assert.NotNull(added);
        var query = Query(added.Query);
        Assert.Equal("dev", query["devid"]);
        Assert.Equal(" devsecret ", query["devpassword"]);
        Assert.Equal("user", query["ssid"]);
        Assert.Equal("p@ss word&x", query["sspassword"]);
        Assert.Equal("box-2D(wor)", query["media"]);
        Assert.Null(ScreenScraper.AuthorizedMedia("https://example.com/box.png", Creds));
        Assert.Null(ScreenScraper.AuthorizedMedia("https://screenscraper.fr.evil.com/box.png", Creds));
    }

    [Fact]
    public void Quota_and_rate_limits_stop_and_a_successful_body_does_not()
    {
        Assert.Equal(ScreenScraperHalt.RateLimit, ScreenScraper.HaltFor(429, ""));
        Assert.Equal(ScreenScraperHalt.Quota, ScreenScraper.HaltFor(430, ""));
        Assert.Equal(ScreenScraperHalt.Quota, ScreenScraper.HaltFor(431, ""));
        Assert.Equal(ScreenScraperHalt.Quota, ScreenScraper.HaltFor(400, "Votre quota de scrape est dépassé"));
        Assert.Equal(ScreenScraperHalt.Credentials, ScreenScraper.HaltFor(403, ""));
        Assert.Equal(ScreenScraperHalt.None, ScreenScraper.HaltFor(200, "synopsis mentions quota inside the game text"));
        Assert.Equal(
            "Updated 1 game, missed Brew (no ScreenScraper system id), stopped because ScreenScraper returned HTTP 429.",
            ScreenScraper.Summary(1, ["Brew (no ScreenScraper system id)"], ScreenScraper.StopSentence(ScreenScraperHalt.RateLimit)));
    }

    [Fact]
    public void Cover_bytes_keep_png_or_jpg()
    {
        var png = new byte[32];
        png[0] = 0x89;
        png[1] = 0x50;
        png[2] = 0x4E;
        png[3] = 0x47;
        var jpg = new byte[32];
        jpg[0] = 0xFF;
        jpg[1] = 0xD8;
        jpg[2] = 0xFF;

        Assert.Equal(".png", ScreenScraper.ImageExtension(png));
        Assert.Equal(".jpg", ScreenScraper.ImageExtension(jpg));
        Assert.Null(ScreenScraper.ImageExtension("GIF89a-not-a-cover!!"u8));
    }

    static LibraryEntry Game(string id, string title, string system) =>
        new(id, title, system, true, "", false);

    static string[] Ids(IReadOnlyList<LibraryEntry> games) => games.Select(game => game.Id).ToArray();

    static Dictionary<string, string> Query(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var cut = part.IndexOf('=');
            map[Uri.UnescapeDataString(part[..cut])] = Uri.UnescapeDataString(part[(cut + 1)..]);
        }
        return map;
    }
}
