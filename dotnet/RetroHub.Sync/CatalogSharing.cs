namespace RetroHub.Sync;

public sealed record CatalogTable(string Name,string Hash,int Rows);
public sealed record CatalogPage(string[] Columns,List<string?[]> Rows);
public sealed record SharedArtwork(string Folder,string Name,string Hash,long Size,DateTimeOffset ModifiedAt);

public sealed partial class Catalog
{
    // Only public discovery data, never device identities, settings, paths or saves.
    internal static readonly string[] SharedTables=["DiscoveryGames","GameDescriptions","WikipediaFacts","WikipediaTags","WikipediaGameplay","GameInsights","GeneratedCollections","GeneratedCollectionMembers","CollectionReviewAudit","CollectionParents","SeriesGameGuides","WikipediaArtwork","GameAbout","GameDisplayNames"];
    internal string? ArtworkRoot=>_db.DataSource==":memory:"?null:Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_db.DataSource))!,"covers");
    void EnsureSharedCatalog()
    {
        EnsureGeneratedCollections(); EnsureWikipediaArtwork(); EnsureSeriesGuides(); EnsureGameAbout(); EnsureDisplayNames();
        Execute("CREATE TABLE IF NOT EXISTS WikipediaFacts(GameId TEXT PRIMARY KEY,Developer TEXT NOT NULL,Publisher TEXT NOT NULL,Release TEXT NOT NULL,Genres TEXT NOT NULL,Modes TEXT NOT NULL)");
    }
    (string Name,int Key)[] SharedColumns(string table)
    {
        if(!SharedTables.Contains(table)) throw new IOException("Unknown shared catalog table.");
        EnsureSharedCatalog(); using var c=_db.CreateCommand(); c.CommandText=$"PRAGMA table_info([{table}])";
        using var r=c.ExecuteReader(); var columns=new List<(string,int)>();
        while(r.Read()) columns.Add((r.GetString(1),r.GetInt32(5))); return columns.ToArray();
    }
    public CatalogPage SharedCatalogPage(string table,int offset,int count=20)
    {
        if(offset<0||count is <1 or >20) throw new IOException("Invalid catalog page.");
        lock(_gate)
        {
            var columns=SharedColumns(table); using var c=_db.CreateCommand();
            c.CommandText=$"SELECT * FROM [{table}] ORDER BY "+string.Join(",",columns.Where(c=>c.Key>0).OrderBy(c=>c.Key).Select(c=>$"[{c.Name}]"))+" LIMIT $count OFFSET $offset";
            c.Parameters.AddWithValue("$count",count); c.Parameters.AddWithValue("$offset",offset);
            using var r=c.ExecuteReader(); var rows=new List<string?[]>();
            while(r.Read())
            {
                var row=Enumerable.Range(0,r.FieldCount).Select(i=>r.IsDBNull(i)?null:Convert.ToString(r.GetValue(i),System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                int archive=Array.FindIndex(columns,c=>c.Name=="Archive"); if(archive>=0) row[archive]="";
                rows.Add(row);
            }
            return new(columns.Select(c=>c.Name).ToArray(),rows);
        }
    }
    public IReadOnlyList<CatalogTable> SharedCatalogIndex()
    {
        Dictionary<string,(string Name,int Key)[]> columns;
        lock(_gate)
        {
            columns=SharedTables.ToDictionary(t=>t,SharedColumns);
            if(_db.DataSource==":memory:") return Index(_db);
        }
        // Hash a read-only snapshot without monopolizing the UI's catalog lock.
        // A single streaming scan also avoids repeated OFFSET scans of large tables.
        using var snapshot=new SqliteConnection(new SqliteConnectionStringBuilder { DataSource=_db.DataSource,Mode=SqliteOpenMode.ReadOnly }.ToString());
        snapshot.Open(); using var transaction=snapshot.BeginTransaction(deferred:true);
        return Index(snapshot);
        IReadOnlyList<CatalogTable> Index(SqliteConnection connection)
        {
            var result=new List<CatalogTable>();
            foreach(string table in SharedTables)
            {
                var fields=columns[table]; int archive=Array.FindIndex(fields,c=>c.Name=="Archive"),count=0;
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var command=connection.CreateCommand(); command.CommandText=$"SELECT * FROM [{table}] ORDER BY "+string.Join(",",fields.Where(c=>c.Key>0).OrderBy(c=>c.Key).Select(c=>$"[{c.Name}]"));
                using var reader=command.ExecuteReader();
                while(reader.Read())
                {
                    var row=Enumerable.Range(0,reader.FieldCount).Select(i=>i==archive?"":reader.IsDBNull(i)?null:Convert.ToString(reader.GetValue(i),System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(row)); count++;
                }
                result.Add(new(table,Convert.ToHexString(hash.GetHashAndReset()),count));
            }
            return result;
        }
    }
    public void MergeSharedCatalogPage(string table,CatalogPage page)
    {
        lock(_gate)
        {
            var columns=SharedColumns(table);
            if(!page.Columns.SequenceEqual(columns.Select(c=>c.Name))||page.Rows.Count>20) throw new IOException("Incompatible catalog schema.");
            using var transaction=_db.BeginTransaction();
            foreach(var row in page.Rows)
            {
                if(row.Length!=columns.Length||row.Any(s=>s?.Length>1024*1024)) throw new IOException("Invalid catalog record.");
                using var lookup=_db.CreateCommand();
                lookup.CommandText=$"SELECT * FROM [{table}] WHERE "+string.Join(" AND ",columns.Select((c,i)=>(c,i)).Where(x=>x.c.Key>0).Select(x=>$"[{x.c.Name}]=$p{x.i}"));
                for(int i=0;i<row.Length;i++) if(columns[i].Key>0) lookup.Parameters.AddWithValue("$p"+i,(object?)row[i]??DBNull.Value);
                string?[]? existing=null; using(var r=lookup.ExecuteReader()) if(r.Read()) existing=Enumerable.Range(0,r.FieldCount).Select(i=>r.IsDBNull(i)?null:Convert.ToString(r.GetValue(i),System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                if(existing is not null)
                {
                    int time=Array.FindIndex(columns,c=>c.Name is "UpdatedAt" or "CheckedAt");
                    int compare=time>=0&&DateTimeOffset.TryParse(row[time],out var incoming)&&DateTimeOffset.TryParse(existing[time],out var previous)?incoming.CompareTo(previous):0;
                    // Stable tie-break makes repeated two-way merges converge.
                    if(compare<0||compare==0&&string.CompareOrdinal(JsonSerializer.Serialize(row),JsonSerializer.Serialize(existing))<=0) continue;
                }
                using var insert=_db.CreateCommand(); insert.CommandText=$"INSERT INTO [{table}] ("+string.Join(",",columns.Select(c=>$"[{c.Name}]"))+") VALUES ("+string.Join(",",row.Select((_,i)=>"$p"+i))+") ON CONFLICT DO UPDATE SET "+string.Join(",",columns.Where(c=>c.Key==0).Select(c=>$"[{c.Name}]=excluded.[{c.Name}]"));
                for(int i=0;i<row.Length;i++) insert.Parameters.AddWithValue("$p"+i,(object?)row[i]??DBNull.Value);
                insert.ExecuteNonQuery();
            }
            BumpMetadata(); transaction.Commit();
        }
    }
}

public sealed partial class PeerNode
{
    static bool ValidArt(SharedArtwork art)=>art.Folder is "" or "wikipedia" or "generated" or "banners" or "banners-generated"&&Identifiers.IsSha256(art.Hash)&&art.Size is >0 and <=16*1024*1024
        &&art.ModifiedAt<=DateTimeOffset.UtcNow.AddMinutes(5)&&art.ModifiedAt>=DateTimeOffset.UnixEpoch&&!art.Name.Contains('/')&&!art.Name.Contains('\\')&&Path.GetExtension(art.Name) is ".png" or ".jpg" or ".jpeg"&&Identifiers.IsId(Path.GetFileNameWithoutExtension(art.Name));
    static string ArtDirectory(string root,string folder)=>folder switch { "banners"=>Path.Combine(Path.GetDirectoryName(root)!,"banners"),"banners-generated"=>Path.Combine(Path.GetDirectoryName(root)!,"banners","generated"),_=>Path.Combine(root,folder) };
    List<SharedArtwork> SharedArt()
    {
        var result=new List<SharedArtwork>(); if(Catalog.ArtworkRoot is not { } root) return result;
        foreach(string folder in new[]{"","wikipedia","generated","banners","banners-generated"})
        {
            string directory=ArtDirectory(root,folder); if(!Directory.Exists(directory)||(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0) continue;
            foreach(string path in Directory.EnumerateFiles(directory))
            {
                var info=new FileInfo(path); var candidate=new SharedArtwork(folder,info.Name,new string('0',64),info.Length,info.LastWriteTimeUtc);
                if(!ValidArt(candidate)||(info.Attributes&FileAttributes.ReparsePoint)!=0) continue;
                using var input=File.OpenRead(path); string hash=Files.Import(input); result.Add(candidate with { Hash=hash });
            }
        }
        return result;
    }
    async Task SyncCatalogFromAsync(PeerRecord peer,CancellationToken ct)
    {
        var response=await SendSignedAsync(peer.MagicDns,peer.Port,"GET","/v2/catalog",[],null,ct);
        if(response.Status==404) response=await SendSignedAsync(peer.MagicDns,peer.Port,"GET","/v1/catalog",[],null,ct);
        if(response.Status==404) return; // Older peers still sync their saves normally.
        if(response.Status!=200) throw new PeerException(response.Status,"Catalog sync failed.");
        // Covers should arrive during the first exchange, even when the larger
        // metadata tables take several exchanges to finish.
        await SyncArtworkFromAsync(peer, ct);
        var tables=JsonSerializer.Deserialize(response.Body,RetroJsonContext.Default.ListCatalogTable)??[];
        var local=Catalog.SharedCatalogIndex().ToDictionary(t=>t.Name);
        foreach(var table in tables)
        {
            if(table.Rows is <0 or >200000||!Identifiers.IsSha256(table.Hash.ToLowerInvariant())) throw new IOException("Invalid catalog inventory.");
            if(!Catalog.SharedTables.Contains(table.Name)) continue; // Forward-compatible optional catalog tables.
            if(local[table.Name].Hash==table.Hash) continue;
            string checkpoint="catalogTransfer-"+peer.DeviceId+"-"+table.Name;
            string[] saved=Catalog.MetadataValue(checkpoint).Split(':');
            int resume=saved.Length==2&&saved[0]==table.Hash&&int.TryParse(saved[1],out int cursor)&&cursor>=0&&cursor<=table.Rows?cursor:0;
            for(int offset=resume;offset<table.Rows;offset+=20)
            {
                var page=await SendSignedAsync(peer.MagicDns,peer.Port,"GET",$"/v1/catalog/{table.Name}/{offset}",[],null,ct);
                if(page.Status!=200) throw new IOException("Catalog page unavailable.");
                EnsurePairingCurrent(peer);
                Catalog.MergeSharedCatalogPage(table.Name,JsonSerializer.Deserialize(page.Body,RetroJsonContext.Default.CatalogPage)??throw new IOException("Missing catalog page."));
                Catalog.SetMetadataValue(checkpoint,table.Hash+":"+Math.Min(offset+20,table.Rows));
            }
        }
        // Recommendations are derived from the synced guides when a series is
        // opened, and persisted by the background series worker.
    }

    async Task SyncArtworkFromAsync(PeerRecord peer, CancellationToken ct)
    {
        var artResponse=await SendSignedAsync(peer.MagicDns,peer.Port,"GET","/v1/catalog-art",[],null,ct);
        if(artResponse.Status==404) return;
        if(artResponse.Status!=200) throw new IOException("Artwork inventory unavailable.");
        var artwork=JsonSerializer.Deserialize(artResponse.Body,RetroJsonContext.Default.ListSharedArtwork)??[];
        if(artwork.Count>200000) throw new IOException("Artwork inventory too large.");
        if(Catalog.ArtworkRoot is not { } root) return;
        foreach(var art in artwork)
        {
            if(!ValidArt(art)) throw new IOException("Invalid artwork reference.");
            string directory=ArtDirectory(root,art.Folder); string path=Path.Combine(directory,art.Name);
            if(Directory.Exists(directory)&&(File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0||File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("Artwork path is a link.");
            if(File.Exists(path))
            {
                using var existing=File.OpenRead(path); string hash=Convert.ToHexString(SHA256.HashData(existing)).ToLowerInvariant();
                int time=File.GetLastWriteTimeUtc(path).CompareTo(art.ModifiedAt.UtcDateTime);
                if(hash==art.Hash||time>0||time==0&&string.CompareOrdinal(hash,art.Hash)>=0) continue;
            }
            await DownloadAsync(peer.MagicDns,peer.Port,art.Hash,ct,maximumBytes:16*1024*1024);
            EnsurePairingCurrent(peer); if(Files.Length(art.Hash)!=art.Size) throw new IOException("Artwork size mismatch.");
            using var input=Files.Open(art.Hash); byte[] magic=new byte[8]; if(input.Read(magic)<8||!(magic[0]==0x89&&magic[1]==0x50&&magic[2]==0x4e&&magic[3]==0x47||magic[0]==0xff&&magic[1]==0xd8&&magic[2]==0xff)) throw new IOException("Invalid artwork image.");
            input.Position=0; Directory.CreateDirectory(Path.GetDirectoryName(path)!); string temporary=path+".sync-"+Guid.NewGuid().ToString("N");
            try { using(var output=File.Create(temporary)) await input.CopyToAsync(output,ct); File.Move(temporary,path,true); File.SetLastWriteTimeUtc(path,art.ModifiedAt.UtcDateTime); }
            finally { if(File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    OutgoingResponse? SharedCatalogResponse(IncomingRequest request)
    {
        if(request.Method!="GET") return null;
        if(request.Path=="/v2/catalog") return OutgoingResponse.Json(200,"OK",Catalog.SharedCatalogIndex().ToList());
        // Old clients reject unknown tables. Keep their inventory unchanged so
        // a rolling app update cannot interrupt existing save/catalog sync.
        if(request.Path=="/v1/catalog") return OutgoingResponse.Json(200,"OK",Catalog.SharedCatalogIndex().Where(t=>t.Name is not("GameAbout" or "GameDisplayNames")).ToList());
        if(request.Path=="/v1/catalog-art") return OutgoingResponse.Json(200,"OK",SharedArt());
        if(request.Path.StartsWith("/v1/catalog/",StringComparison.Ordinal))
        {
            var parts=request.Path.Split('/'); if(parts.Length!=5||!int.TryParse(parts[4],out int offset)) throw new IOException("Invalid catalog page.");
            return OutgoingResponse.Json(200,"OK",Catalog.SharedCatalogPage(parts[3],offset));
        }
        return null;
    }
}
