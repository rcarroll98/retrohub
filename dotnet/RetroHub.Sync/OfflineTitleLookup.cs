using System.Globalization;
using System.Text.RegularExpressions;

namespace RetroHub.Sync;

public static class OfflineWikipediaTitles
{
    public static string TextKey(string text)
    {
        text=text.Replace("&"," and ").Replace("'","").Replace("’","").Normalize(NormalizationForm.FormD);
        text=new string(text.Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant();
        return Regex.Replace(text,@"[^\p{L}\p{N}]+"," ").Trim();
    }
    public static string[] LibraryKeys(string title)
    {
        string raw=Regex.Replace(title,@"\([^)]*\)|\[[^\]]*\]"," ");
        raw=Regex.Replace(raw.Trim(),@"(?:\.(?:nkit|iso|gcm|rvz|chd|cso|wbfs|xiso|pbp))+$","",RegexOptions.IgnoreCase);
        raw=Regex.Replace(raw,@"^(.+?),\s*(The|An|A)(?=\s*[-:]|$)","$2 $1",RegexOptions.IgnoreCase);
        return new[]{TextKey(raw),TextKey(WikipediaDescriptions.SearchTitle(title))}.Where(s=>s.Length>0).Distinct().ToArray();
    }
    public static bool ConfirmsAlias(string requested,string sourceTitle,string text)
    {
        var end=Regex.Match(text,@"[.!?]\s");
        string lead=TextKey(text[..(end.Success?end.Index:Math.Min(1200,text.Length))]);
        string subject=LibraryKeys(sourceTitle).FirstOrDefault()??"";
        if(subject.Length==0||!lead.StartsWith(subject+" ",StringComparison.Ordinal)) return false;
        return LibraryKeys(requested).Where(k=>k.Split(' ').Length>=3).Any(k=>Regex.IsMatch(lead,@"\b(?:also known as|known as|released as|released under the title|also titled|originally titled|alternatively titled|marketed as|retitled)\s+"+Regex.Escape(k)+@"\b"));
    }
    public static bool MatchesCachedTitle(string requested,GameDescription cached)=>LibraryKeys(requested).Intersect(LibraryKeys(cached.SourceTitle)).Any()||ConfirmsAlias(requested,cached.SourceTitle,cached.Text);
}

public sealed partial class Catalog
{
    void EnsureOfflineTitleIndex()
    {
        EnsureMetadata(); EnsureDescriptions();
        Execute("""
            CREATE TABLE IF NOT EXISTS WikipediaTitleIndex(GameId TEXT PRIMARY KEY,NameKey TEXT NOT NULL,WikiKey TEXT NOT NULL,IntroKey TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS WikipediaNames ON WikipediaTitleIndex(NameKey);
            CREATE INDEX IF NOT EXISTS WikipediaArticleNames ON WikipediaTitleIndex(WikiKey);
            CREATE TRIGGER IF NOT EXISTS InvalidateWikipediaTitleText AFTER UPDATE OF Body ON GameDescriptions WHEN old.Body<>new.Body BEGIN
                DELETE FROM WikipediaTitleIndex WHERE GameId=new.GameId;
            END;
            CREATE TRIGGER IF NOT EXISTS InvalidateWikipediaTitleName AFTER UPDATE OF Title,WikiTitle ON DiscoveryGames WHEN old.Title<>new.Title OR old.WikiTitle<>new.WikiTitle BEGIN
                DELETE FROM WikipediaTitleIndex WHERE GameId=new.Id;
            END;
            """);
        while(true)
        {
            var missing=new List<(string Id,string Name,string Wiki,string Intro)>();
            using(var c=_db.CreateCommand())
            {
                c.CommandText="SELECT d.Id,d.Title,d.WikiTitle,substr(g.Body,1,1200) FROM DiscoveryGames d JOIN GameDescriptions g ON g.GameId=d.Id LEFT JOIN WikipediaTitleIndex i ON i.GameId=d.Id WHERE i.GameId IS NULL LIMIT 1000";
                using var r=c.ExecuteReader(); while(r.Read()) missing.Add((r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3)));
            }
            if(missing.Count==0) break;
            var rows=missing.Select(r=>(r.Id,Name:OfflineWikipediaTitles.LibraryKeys(r.Name).FirstOrDefault()??"",Wiki:OfflineWikipediaTitles.LibraryKeys(r.Wiki).FirstOrDefault()??"",Intro:OfflineWikipediaTitles.TextKey(r.Intro))).ToArray();
            using var transaction=_db.BeginTransaction(); using var insert=_db.CreateCommand(); insert.Transaction=transaction;
            insert.CommandText="INSERT OR REPLACE INTO WikipediaTitleIndex VALUES ($id,$name,$wiki,$intro)";
            foreach(string p in new[]{"$id","$name","$wiki","$intro"}) insert.Parameters.AddWithValue(p,"");
            foreach(var row in rows)
            {
                insert.Parameters["$id"].Value=row.Id; insert.Parameters["$name"].Value=row.Name; insert.Parameters["$wiki"].Value=row.Wiki; insert.Parameters["$intro"].Value=row.Intro; insert.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }
    GameDescription? MatchOfflineDescription(LibraryEntry game)
    {
        EnsureOfflineTitleIndex(); var keys=OfflineWikipediaTitles.LibraryKeys(game.Title); if(keys.Length==0) return null;
        string key=keys[0],alternative=keys.Last();
        string platform=WikipediaDescriptions.Platform(game.SystemName);
        string year=Regex.Match(game.Title,@"\(((?:19|20)\d{2})\)").Groups[1].Value;
        List<GameDescription> Find(bool aliases)
        {
            using var c=_db.CreateCommand();
            c.CommandText="SELECT d.WikiTitle,d.Platforms,g.Body,g.SourceUrl FROM WikipediaTitleIndex i JOIN DiscoveryGames d ON d.Id=i.GameId JOIN GameDescriptions g ON g.GameId=d.Id WHERE length(g.Body)>0 AND "+
                (aliases?"(instr(' '||i.IntroKey||' ',' '||$key||' ')>0 OR instr(' '||i.IntroKey||' ',' '||$alternative||' ')>0)":"(i.NameKey IN ($key,$alternative) OR i.WikiKey IN ($key,$alternative))");
            c.Parameters.AddWithValue("$key",key); c.Parameters.AddWithValue("$alternative",alternative);
            using var r=c.ExecuteReader(); var matches=new List<GameDescription>();
            while(r.Read())
            {
                if(!EmulatorChoice.CatalogIncludesPlatform(r.GetString(1),platform)) continue;
                if(aliases&&!OfflineWikipediaTitles.ConfirmsAlias(game.Title,r.GetString(0),r.GetString(2))) continue;
                string candidateYear=Regex.Match(r.GetString(0),@"\(((?:19|20)\d{2})\b").Groups[1].Value;
                if(year.Length>0&&candidateYear.Length>0&&year!=candidateYear) continue;
                matches.Add(new(game.Id,r.GetString(2),r.GetString(0),r.GetString(3),DateTimeOffset.UtcNow));
            }
            return matches.DistinctBy(m=>m.SourceTitle).ToList();
        }
        var exact=Find(false);
        if(exact.Count==1) return exact[0];
        if(exact.Count>1) return null;
        // Alternate subtitles must be explicitly present in the downloaded lead,
        // not merely resemble a title. Short generic phrases are never alias matches.
        if(keys.Any(k=>k.Split(' ').Length<3)) return null;
        var aliases=Find(true); return aliases.Count==1?aliases[0]:null;
    }
}
