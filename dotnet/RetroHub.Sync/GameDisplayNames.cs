using System.Text.RegularExpressions;

namespace RetroHub.Sync;

public static class GameNames
{
    public static string Clean(string title)
    {
        string value=Regex.Replace(title,@"(?:\.(?:nkit|iso|gcm|rvz|chd|cso|wbfs|xiso|pbp|gba|gcz|wia))+$","",RegexOptions.IgnoreCase);
        value=Regex.Replace(value,@"\s*\[(?:[^\]]*)\]","");
        value=Regex.Replace(value,@"\s*\((?:USA|Europe|Japan|World|UK|Australia|En(?:,[A-Za-z]{2})*|(?:19|20)\d{2}(?: video game)?|video game|[Vv]\d[^)]*|Rev[^)]*|Disc[^)]*)\)","",RegexOptions.IgnoreCase);
        return Regex.Replace(value,@"\s+"," ").Trim();
    }
}

public sealed partial class Catalog
{
    void EnsureDisplayNames()=>Execute("CREATE TABLE IF NOT EXISTS GameDisplayNames(GameId TEXT PRIMARY KEY,OriginalTitle TEXT NOT NULL,DisplayTitle TEXT NOT NULL,SourceId TEXT NOT NULL,UpdatedAt TEXT NOT NULL)");
    public void RefreshDisplayNames()
    {
        lock(_gate)
        {
            EnsureDisplayNames(); var games=new List<LibraryEntry>();
            using(var command=_db.CreateCommand())
            {
                command.CommandText="SELECT g.Id,g.Title,g.SystemName FROM Games g LEFT JOIN GameDisplayNames n ON n.GameId=g.Id WHERE n.GameId IS NULL OR n.OriginalTitle<>g.Title OR n.SourceId=''";
                using var r=command.ExecuteReader(); while(r.Read()) games.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),false,"",false));
            }
            foreach(var game in games)
            {
                var description=OfflineDescriptionFor(game);
                var source=description is null?null:DiscoveryForWikiTitle(description.SourceTitle);
                string title=GameNames.Clean(source?.Title??game.Title);
                if(title.Length==0) title=game.Title;
                Execute("INSERT INTO GameDisplayNames VALUES($id,$original,$display,$source,$at) ON CONFLICT(GameId) DO UPDATE SET OriginalTitle=excluded.OriginalTitle,DisplayTitle=excluded.DisplayTitle,SourceId=excluded.SourceId,UpdatedAt=excluded.UpdatedAt",
                    ("$id",game.Id),("$original",game.Title),("$display",title),("$source",source?.Id??""),("$at",DateTimeOffset.UtcNow.ToString("O")));
            }
            if(games.Count>0) BumpMetadata();
        }
    }
}
