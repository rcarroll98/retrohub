using System.Text.RegularExpressions;

namespace RetroHub.Sync;

public sealed record FallbackCoverSpec(string Title,string Genre,string Symbol,string Dark,string Accent,string Key)
{
    public static FallbackCoverSpec Create(string title,string system,string sourceGenres)
    {
        // Generic genre symbols, never a list of game/franchise names.
        (string Genre,string Symbol,string Pattern)[] choices=[
            ("Fighting","fist",@"\bfighting\b|\bbeat[ -]?(?:'|’)?em[ -]?up\b|\bbrawler\b"),
            ("Racing","wheel",@"\bracing\b|\bdriving\b"),
            ("Platform","jump",@"\bplatform(?:er|ing)?\b"),
            ("Shooter","target",@"\bshooter\b|\bshoot[ -]?(?:'|’)?em[ -]?up\b"),
            ("Puzzle","puzzle",@"\bpuzzle\b"),
            ("Strategy","pawn",@"\bstrategy\b|\btactic(?:al|s)?\b"),
            ("Sports","ball",@"\bsports?\b"),
            ("Role-playing","sword",@"\brole[- ]playing\b|\brpg\b"),
            ("Adventure","compass",@"\badventure\b"),
            ("Action","bolt",@"\baction\b"),
            ("Simulation","sliders",@"\bsimulation\b")];
        var match=choices.FirstOrDefault(c=>Regex.IsMatch(sourceGenres,c.Pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
        string genre=match.Genre??"",symbol=match.Symbol??"gamepad",clean=GameNames.Clean(title);
        var theme=ArtworkRecipe.Theme(system);
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("genre-cover-v1\n"+clean+"\n"+genre+"\n"+symbol+"\n"+theme.Dark+"\n"+theme.Accent))).ToLowerInvariant();
        return new(clean,genre,symbol,theme.Dark,theme.Accent,key);
    }
}

public sealed partial class Catalog
{
    public FallbackCoverSpec FallbackCover(LibraryEntry game)
    {
        var source=Discovery(game.Id);
        if(source is null&&Description(game.Id) is { SourceTitle.Length:>0 } description)source=DiscoveryForWikiTitle(description.SourceTitle);
        string id=source?.Id??game.Id;
        string genres=WikipediaFactsText(id).Split('\n').FirstOrDefault(s=>s.StartsWith("Genres · ",StringComparison.Ordinal))??"";
        return FallbackCoverSpec.Create(game.Title,game.SystemName,genres+" "+string.Join(" ",WikipediaTags(id)));
    }
}
