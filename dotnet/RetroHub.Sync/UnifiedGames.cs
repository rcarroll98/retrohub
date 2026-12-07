namespace RetroHub.Sync;

public sealed record GameDeviceCopy(string DeviceId,string Name,bool Local,bool Confirmed,string Status,DateTimeOffset? ConfirmedAt);
public sealed record LibraryGameVersion(LibraryEntry Game, string FileTitle);

public sealed partial class Catalog
{
    static string ConsoleKey(string system)=>EmulatorChoice.KnownConsole(system)??system.Trim().ToLowerInvariant();
    public IReadOnlyDictionary<string,string> CanonicalGameIds()=>GameLocations()
        .GroupBy(g=>Identifiers.IsSha256(g.RomHash)?ConsoleKey(g.SystemName)+":"+g.RomHash:"id:"+g.Id)
        .SelectMany(group=>group.Select(g=>(g.Id,Canonical:group.Select(x=>x.Id).Min(StringComparer.Ordinal)!)))
        .ToDictionary(x=>x.Id,x=>x.Canonical);
    public GameActivity UnifiedActivity(string id)
    {
        var activity=MatchingGameIds(id).Select(Activity).ToArray();
        return new(TimeSpan.FromTicks(activity.Sum(a=>a.Played.Ticks)),activity.Max(a=>a.LastPlayed));
    }
    public IReadOnlyList<ManifestSnapshot> UnifiedSnapshots(string id)=>MatchingGameIds(id).SelectMany(Snapshots).DistinctBy(s=>s.Id).OrderByDescending(s=>s.CreatedAt).ToArray();
    public IReadOnlyList<GameStateRecord> UnifiedStates(string id)=>MatchingGameIds(id).SelectMany(StatesForGame).DistinctBy(s=>s.Id).OrderByDescending(s=>s.CreatedAt).ToArray();
    public IReadOnlyList<string> MatchingGameIds(string id)
    {
        lock(_gate)
        {
            var games=GameLocations();var game=games.FirstOrDefault(g=>g.Id==id);
            if(game is null||!Identifiers.IsSha256(game.RomHash))return [id];
            return games.Where(g=>g.RomHash==game.RomHash&&ConsoleKey(g.SystemName)==ConsoleKey(game.SystemName))
                .Select(g=>g.Id).Order(StringComparer.Ordinal).ToArray();
        }
    }
    public IReadOnlyList<LibraryEntry> UnifiedLibrary()
    {
        lock(_gate)
        {
            var files=GameLocations().ToDictionary(g=>g.Id);
            return Library().GroupBy(g=>files.TryGetValue(g.Id,out var file)&&Identifiers.IsSha256(file.RomHash)
                    ?ConsoleKey(g.SystemName)+":"+file.RomHash:"id:"+g.Id)
                .Select(group=>
                {
                    var first=group.OrderBy(g=>g.Id,StringComparer.Ordinal).First();
                    return first with { Title=GameNames.Clean(first.Title),Local=group.Any(g=>g.Local),Conflict=group.Any(g=>g.Conflict),
                        Availability=group.Any(g=>g.Local)?"Installed on this device":first.Availability };
                }).OrderBy(g=>g.Title,StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
    public LibraryEntry? UnifiedGame(string id)
    {
        var ids=MatchingGameIds(id).ToHashSet();return UnifiedLibrary().FirstOrDefault(g=>ids.Contains(g.Id));
    }

    public (IReadOnlyList<LibraryEntry> Games, IReadOnlyDictionary<string, string> Aliases,
        IReadOnlyDictionary<string, IReadOnlyList<LibraryGameVersion>> Versions) BrowseLibrary(
            IReadOnlyList<string> playedNewestFirst)
    {
        lock (_gate)
        {
            var exactCopies = CanonicalGameIds();
            var playedRanks = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < playedNewestFirst.Count; i++)
            {
                string id = playedNewestFirst[i];
                playedRanks.TryAdd(exactCopies.GetValueOrDefault(id, id), i);
            }

            // Browse grouping is based on what the user sees. Keep MatchingGameIds
            // and the save APIs tied to an exact ROM and console.
            var groups = UnifiedLibrary().GroupBy(game => (System: LibraryShelves.Heading(ConsoleKey(game.SystemName)).ToUpperInvariant(),
                Title: string.IsNullOrWhiteSpace(game.Title) ? game.Id : game.Title.Normalize().ToUpperInvariant()
                    .Replace('’', '\'').Replace('–', '-').Replace('—', '-')));
            var cards = new List<LibraryEntry>();
            var visibleIds = new Dictionary<string, string>(StringComparer.Ordinal);
            var versions = new Dictionary<string, IReadOnlyList<LibraryGameVersion>>(StringComparer.Ordinal);
            foreach (var group in groups)
            {
                var options = group.OrderByDescending(game => game.Local)
                    .ThenBy(game => playedRanks.GetValueOrDefault(game.Id, int.MaxValue))
                    .ThenBy(game => game.Id, StringComparer.Ordinal).ToArray();
                var primary = options[0];
                cards.Add(primary);
                foreach (var option in options) visibleIds[option.Id] = primary.Id;
                if (options.Length < 2) continue;

                var copies = options.Select(game => new LibraryGameVersion(game,
                    GameFileName(game.Id) ?? OriginalTitle(game.Id) ?? game.Title)).ToArray();
                var repeatedLabels = copies.GroupBy(copy => copy.FileTitle, StringComparer.OrdinalIgnoreCase)
                    .Where(label => label.Count() > 1).Select(label => label.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                versions[primary.Id] = copies.Select((copy, index) => repeatedLabels.Contains(copy.FileTitle)
                    ? copy with { FileTitle = $"{copy.FileTitle} · Copy {index + 1}" }
                    : copy).ToArray();
            }

            var aliases = exactCopies.ToDictionary(pair => pair.Key, pair => visibleIds.GetValueOrDefault(pair.Value, pair.Value));
            return (cards, aliases, versions);
        }
    }

    private string? OriginalTitle(string id)
    {
        using var command = _db.CreateCommand();
        command.CommandText = "SELECT Title FROM Games WHERE Id=$id";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as string;
    }
    void EnsureGameDevices()=>Execute("""
        CREATE TABLE IF NOT EXISTS GameDeviceInventory(DeviceId TEXT PRIMARY KEY,ConfirmedAt TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS GameDeviceFiles(DeviceId TEXT NOT NULL,RomHash TEXT NOT NULL,
          PRIMARY KEY(DeviceId,RomHash));
        """);
    void RecordGameDevices(ManifestDocument manifest)
    {
        if(manifest.AvailableGameHashes is null)return; // Older clients did not report actual possession.
        EnsureGameDevices();
        Execute("DELETE FROM GameDeviceFiles WHERE DeviceId=$id",("$id",manifest.DeviceId));
        var advertised=manifest.Games.Select(g=>g.Sha256).ToHashSet(StringComparer.Ordinal);
        foreach(string hash in manifest.AvailableGameHashes.Take(100000).Where(Identifiers.IsSha256).Distinct())
            if(advertised.Contains(hash))Execute("INSERT INTO GameDeviceFiles(DeviceId,RomHash) VALUES($id,$hash)",("$id",manifest.DeviceId),("$hash",hash));
        Execute("INSERT INTO GameDeviceInventory(DeviceId,ConfirmedAt) VALUES($id,$at) ON CONFLICT(DeviceId) DO UPDATE SET ConfirmedAt=excluded.ConfirmedAt",
            ("$id",manifest.DeviceId),("$at",DateTimeOffset.UtcNow.ToString("O")));
    }
    public IReadOnlyList<GameDeviceCopy> GameDevices(string id)
    {
        lock(_gate)
        {
            EnsureGameDevices();string? hash=GameFileHash(id);var result=new List<GameDeviceCopy>();
            var ids=MatchingGameIds(id).ToHashSet();
            if(Library().Any(g=>ids.Contains(g.Id)&&g.Local))result.Add(new(DeviceId,DeviceName(DeviceId),true,true,"This device",DateTimeOffset.UtcNow));
            foreach(var peer in ListPeers())
            {
                using var c=_db.CreateCommand();
                c.CommandText="SELECT ConfirmedAt,EXISTS(SELECT 1 FROM GameDeviceFiles f WHERE f.DeviceId=i.DeviceId AND f.RomHash=$hash) FROM GameDeviceInventory i WHERE DeviceId=$id";
                c.Parameters.AddWithValue("$hash",hash??"");c.Parameters.AddWithValue("$id",peer.DeviceId);
                bool known,has;DateTimeOffset? at;
                using(var r=c.ExecuteReader()){known=r.Read();at=known?DateTimeOffset.Parse(r.GetString(0)):null;has=known&&r.GetInt32(1)!=0;}
                if(known&&!has)continue;
                if(!known)
                {
                    using var holder=_db.CreateCommand();
                    holder.CommandText="SELECT count(*) FROM Games WHERE RomHash=$hash AND HolderDeviceId=$id";
                    holder.Parameters.AddWithValue("$hash",hash??"");holder.Parameters.AddWithValue("$id",peer.DeviceId);
                    if((long)holder.ExecuteScalar()! ==0)continue;
                }
                var seen=LastPeerSync(peer.DeviceId);
                string status=peer.ConnectionState=="unreachable"?"Offline":peer.ConnectionState=="reached"&&seen is {} sync&&DateTimeOffset.UtcNow-sync<TimeSpan.FromMinutes(2)?"Online":"Status unknown";
                result.Add(new(peer.DeviceId,DeviceName(peer.DeviceId),false,known,status,at??seen));
            }
            return result;
        }
    }
    public string GameDevicesText(string id)=>string.Join("\n",GameDevices(id).Select(d=>
        d.Name+" · "+d.Status+(d.Local?" · installed":d.Confirmed?" · game available":" · reported copy")+
        (d.Local||d.ConfirmedAt is null?"":" · last confirmed "+d.ConfirmedAt.Value.ToLocalTime().ToString("g"))));
}
