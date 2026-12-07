namespace RetroHub.Sync;
public sealed record CuratedGame(string Id,string Title,string Platforms);
public sealed record SeriesShelf(string Name,IReadOnlyList<CuratedGame> Games,IReadOnlyList<string> Systems);
public enum SeriesOrder { OldestFirst,NewestFirst,Title }
public sealed partial class Catalog
{
    public IReadOnlyList<SeriesShelf> SeriesShelves(bool supportedOnly=true, IReadOnlySet<string>? systems=null)
    {
        lock(_gate)
        {
            EnsureMetadata(); RegisterSupportedCatalogPlatforms(); using var c=_db.CreateCommand();
            c.CommandText="SELECT trim(Series),Id,Title,Platforms FROM DiscoveryGames WHERE trim(Series)<>'' AND ($supported=0 OR retrohub_supported_platforms(Platforms)=1) AND retrohub_catalog_systems_match(Platforms,$systems)=1 ORDER BY Series,Title";
            c.Parameters.AddWithValue("$supported",supportedOnly?1:0);
            c.Parameters.AddWithValue("$systems",BindCatalogSystems(systems)); using var r=c.ExecuteReader();
            var groups=new Dictionary<string,List<CuratedGame>>(StringComparer.OrdinalIgnoreCase);
            while(r.Read())
            {
                string series=r.GetString(0); if(!groups.TryGetValue(series,out var list)) groups[series]=list=[];
                list.Add(new(r.GetString(1),r.GetString(2),r.GetString(3)));
            }
            return groups.Select(g=>new SeriesShelf(g.Key,g.Value,g.Value.SelectMany(v=>EmulatorChoice.SupportedCatalogSystems(v.Platforms,System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture)).Where(system=>systems is null||systems.Contains(system)).Distinct().Order().ToArray()))
                .OrderByDescending(s=>s.Games.Count).ThenBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
    public IReadOnlyList<CuratedGame> OrderSeriesGames(IReadOnlyList<CuratedGame> games,SeriesOrder order)
    {
        if(order==SeriesOrder.Title) return games.OrderBy(g=>g.Title,StringComparer.OrdinalIgnoreCase).ToArray();
        var dated=games.Select(g=>(Game:g,Year:int.TryParse(WikipediaReleaseYear(g.Id),out int year)?(int?)year:null));
        return (order==SeriesOrder.NewestFirst?dated.OrderBy(g=>g.Year is null).ThenByDescending(g=>g.Year):dated.OrderBy(g=>g.Year is null).ThenBy(g=>g.Year))
            .ThenBy(g=>g.Game.Title,StringComparer.OrdinalIgnoreCase).Select(g=>g.Game).ToArray();
    }
    public IReadOnlyList<(string Name,int Games)> SeriesCollections(bool supportedOnly=false)
    {
        lock(_gate)
        {
            EnsureMetadata(); RegisterSupportedCatalogPlatforms(); using var c=_db.CreateCommand();
            c.CommandText="SELECT trim(Series),COUNT(*) FROM DiscoveryGames WHERE trim(Series)<>'' AND ($supported=0 OR retrohub_supported_platforms(Platforms)=1) GROUP BY trim(Series) COLLATE NOCASE ORDER BY COUNT(*) DESC,trim(Series)";
            c.Parameters.AddWithValue("$supported",supportedOnly?1:0);
            using var r=c.ExecuteReader(); var result=new List<(string,int)>();
            while(r.Read()) result.Add((r.GetString(0),r.GetInt32(1)));
            return result;
        }
    }
    public IReadOnlyList<CuratedGame> CollectionGames(string kind,string name,bool supportedOnly=false, IReadOnlySet<string>? systems=null)
    {
        if(kind!="series") return [];
        lock(_gate)
        {
            EnsureMetadata(); RegisterSupportedCatalogPlatforms(); using var c=_db.CreateCommand();
            c.CommandText="SELECT Id,Title,Platforms FROM DiscoveryGames WHERE trim(Series)=$name COLLATE NOCASE AND ($supported=0 OR retrohub_supported_platforms(Platforms)=1) AND retrohub_catalog_systems_match(Platforms,$systems)=1 ORDER BY Title";
            c.Parameters.AddWithValue("$supported",supportedOnly?1:0);
            c.Parameters.AddWithValue("$systems",BindCatalogSystems(systems));
            c.Parameters.AddWithValue("$name",name); using var r=c.ExecuteReader(); var result=new List<CuratedGame>();
            while(r.Read()) result.Add(new(r.GetString(0),r.GetString(1),r.GetString(2)));
            return result;
        }
    }
}
