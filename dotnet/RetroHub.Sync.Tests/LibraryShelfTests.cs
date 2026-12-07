namespace RetroHub.Sync.Tests;

public sealed class LibraryShelfTests
{
    [Fact]
    public void Last_played_leads_with_the_continue_game_then_newer_plays()
    {
        var games = new[]
        {
            Game("a", "Animal Crossing", "gamecube"),
            Game("b", "Beyond Good & Evil", "ps2"),
            Game("e", "Exit", "psp"),
            Game("g", "Gran Turismo", "ps2")
        };

        var played = LibraryShelves.LastPlayed(games, ["g", "b", "missing", "g"], "e");

        Assert.Equal(["e", "g", "b"], played.Select(game => game.Id).ToArray());
    }

    [Fact]
    public void Last_played_is_empty_when_nothing_was_played()
    {
        var games = new[] { Game("a", "Animal Crossing", "gamecube") };

        Assert.Empty(LibraryShelves.LastPlayed(games, [], null));
    }

    [Fact]
    public void A_played_game_stays_on_its_console_shelf()
    {
        var games = new[]
        {
            Game("e", "Exit", "psp"),
            Game("a", "Animal Crossing", "gamecube")
        };

        var played = LibraryShelves.LastPlayed(games, ["e"], "e");
        var shelves = LibraryShelves.Consoles(games);

        Assert.Equal("e", Assert.Single(played).Id);
        Assert.Equal(["GameCube", "PlayStation Portable"], shelves.Select(shelf => shelf.Heading).ToArray());
        Assert.Equal("e", Assert.Single(shelves[1].Games).Id);
    }

    [Fact]
    public void Console_shelves_follow_the_catalog_and_skip_empty_systems()
    {
        var games = new[]
        {
            Game("a", "Animal Crossing", "gamecube"),
            Game("b", "Beyond Good & Evil", "ps2"),
            Game("d", "Downstream Panic!", "psp"),
            Game("m", "Escape from Monkey Island", "ps2"),
            Game("q", "Quest", "gba"),
            Game("h", "Halo", "xbox"),
            Game("p", "Party", "wii"),
            Game("z", "Zelda", "gamecube"),
            Game("n", "Note", "nes"),
            Game("r", "Brew", "homebrew")
        };

        var shelves = LibraryShelves.Consoles(games);

        Assert.Equal(
            ["GameCube", "PlayStation 2", "PlayStation Portable", "Wii", "Game Boy Advance", "Xbox", "Homebrew", "nes"],
            shelves.Select(shelf => shelf.Heading).ToArray());
        Assert.All(shelves, shelf => Assert.NotEmpty(shelf.Games));
        Assert.Equal(["Animal Crossing", "Zelda"], shelves[0].Games.Select(game => game.Title).ToArray());
        Assert.Equal(["Beyond Good & Evil", "Escape from Monkey Island"], shelves[1].Games.Select(game => game.Title).ToArray());
    }

    [Fact]
    public void Extension_aliases_share_one_console_heading()
    {
        var games = new[]
        {
            Game("a", "Disc", "iso"),
            Game("b", "Compressed", "cso"),
            Game("c", "Cube", "gcm")
        };

        var shelves = LibraryShelves.Consoles(games);

        Assert.Equal(["GameCube", "PlayStation 2"], shelves.Select(shelf => shelf.Heading).ToArray());
        Assert.Equal(2, shelves[1].Games.Count);
    }

    [Fact]
    public void One_console_does_not_invent_the_others()
    {
        var shelves = LibraryShelves.Consoles([Game("a", "Animal Crossing", "gamecube")]);

        var shelf = Assert.Single(shelves);
        Assert.Equal("GameCube", shelf.Heading);
    }

    [Fact]
    public async Task Console_frequency_counts_sessions_across_games_and_rom_aliases()
    {
        await using var node = TestNode.Create();
        var catalog = node.Node.Catalog;
        var now = DateTimeOffset.UtcNow;
        catalog.CheckpointPlay("cube-session", "cube", TimeSpan.FromHours(2), now);
        catalog.CheckpointPlay("xbox-session", "xbox", TimeSpan.FromMinutes(20), now);
        catalog.CheckpointPlay("psp-session", "gran-turismo", TimeSpan.FromMinutes(1), now);
        catalog.CheckpointPlay("psp-session", "gran-turismo", TimeSpan.FromMinutes(2), now);
        catalog.CheckpointPlay("psp-alias-session", "gran-turismo-copy", TimeSpan.FromMinutes(1), now);
        catalog.CheckpointPlay("psp-other-session", "exit", TimeSpan.FromMinutes(1), now);
        catalog.CheckpointPlay("failed-launch", "ps2", TimeSpan.Zero, now);
        var games = new[]
        {
            Game("cube", "Animal Crossing", "gamecube"), Game("ps2", "Beyond Good & Evil", "ps2"),
            Game("gran-turismo", "Gran Turismo", "psp"), Game("exit", "Exit", "psp"), Game("xbox", "Halo", "xbox")
        };

        var counts = catalog.PlaySessionCounts(new Dictionary<string, string> { ["gran-turismo-copy"] = "gran-turismo" });
        var shelves = LibraryShelves.Consoles(games, counts);

        Assert.Equal(2, counts["gran-turismo"]);
        Assert.False(counts.ContainsKey("ps2"));
        Assert.Equal(["PlayStation Portable", "GameCube", "Xbox", "PlayStation 2"], shelves.Select(shelf => shelf.Heading));
    }

    [Fact]
    public void Game_frequency_orders_by_session_count_then_title()
    {
        var games = new[]
        {
            Game("zelda", "Zelda", "gamecube"), Game("chibi", "Chibi-Robo!", "gamecube"),
            Game("animal", "Animal Crossing", "gamecube"), Game("luigi", "Luigi's Mansion", "gamecube"),
            Game("batman", "Batman", "gamecube")
        };
        var counts = new Dictionary<string, long> { ["zelda"] = 4, ["luigi"] = 2, ["chibi"] = 2 };

        Assert.Equal(["animal", "batman", "chibi", "luigi", "zelda"], LibraryShelves.OrderGames(games).Select(game => game.Id));
        Assert.Equal(["zelda", "chibi", "luigi", "animal", "batman"], LibraryShelves.OrderGames(games, counts).Select(game => game.Id));
    }

    static LibraryEntry Game(string id, string title, string system) =>
        new(id, title, system, true, "", false);
}
