namespace RetroHub.Sync;

public sealed partial class Catalog
{
    public string SpoilerFreeAbout(LibraryEntry game,GameDescription? description=null)
    {
        // Reviewed About prose is separate from the original Wikipedia narrative.
        // Never fall back to trimming that narrative: even its first line may spoil.
        var source=Discovery(game.Id);
        if(source is null&&description is { SourceTitle.Length:>0 }) source=DiscoveryForWikiTitle(description.SourceTitle);
        string id=source?.Id??game.Id;
        if(About(id) is { Sentences.Count:>0 } about) return string.Join(" ",about.Sentences.Select(s=>s.Text.TrimEnd() is var t&&t.EndsWith('.')?t:t+"."));
        var tags=WikipediaTags(id);
        var lines=new List<string>();
        if(tags.Count>0) lines.Add(string.Join(" · ",tags));
        lines.Add("Platform · "+WikipediaDescriptions.Platform(game.SystemName));
        string year=WikipediaReleaseYear(id);
        if(year.Length>0) lines.Add("Release year · "+year);
        return string.Join("\n",lines);
    }
}
