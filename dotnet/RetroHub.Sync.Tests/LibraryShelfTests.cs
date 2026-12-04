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

    static LibraryEntry Game(string id, string title, string system) =>
        new(id, title, system, true, "", false);
}
