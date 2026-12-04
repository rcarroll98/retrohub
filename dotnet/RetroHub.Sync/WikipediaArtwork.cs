namespace RetroHub.Sync;

public sealed record WikipediaImage(string FileTitle,string ImageUrl,string FileUrl,string Artist,string License);

public sealed partial class Catalog
{
    void EnsureWikipediaArtwork()=>Execute("CREATE TABLE IF NOT EXISTS WikipediaArtwork (GameId TEXT PRIMARY KEY,FileTitle TEXT NOT NULL,ImageUrl TEXT NOT NULL,FileUrl TEXT NOT NULL,Artist TEXT NOT NULL,License TEXT NOT NULL,Extension TEXT NOT NULL,CheckedAt TEXT NOT NULL)");
    public (WikipediaImage Image,string Extension,DateTimeOffset CheckedAt)? WikipediaArtwork(string id)
    {
        lock(_gate)
        {
            EnsureWikipediaArtwork(); using var c=_db.CreateCommand(); c.CommandText="SELECT FileTitle,ImageUrl,FileUrl,Artist,License,Extension,CheckedAt FROM WikipediaArtwork WHERE GameId=$id"; c.Parameters.AddWithValue("$id",id);
            using var r=c.ExecuteReader(); return r.Read()?(new WikipediaImage(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4)),r.GetString(5),DateTimeOffset.Parse(r.GetString(6))):null;
        }
    }
    public void SaveWikipediaArtwork(string id,WikipediaImage? image,string extension)
    {
        if(!Identifiers.IsId(id) || extension is not ("" or ".png" or ".jpg")) throw new ArgumentException("Invalid artwork cache entry.");
        lock(_gate)
        {
            EnsureWikipediaArtwork(); Execute("INSERT INTO WikipediaArtwork VALUES ($id,$file,$image,$url,$artist,$license,$extension,$at) ON CONFLICT(GameId) DO UPDATE SET FileTitle=excluded.FileTitle,ImageUrl=excluded.ImageUrl,FileUrl=excluded.FileUrl,Artist=excluded.Artist,License=excluded.License,Extension=excluded.Extension,CheckedAt=excluded.CheckedAt",
                ("$id",id),("$file",image?.FileTitle??""),("$image",image?.ImageUrl??""),("$url",image?.FileUrl??""),("$artist",image?.Artist??""),("$license",image?.License??""),("$extension",extension),("$at",DateTimeOffset.UtcNow.ToString("O")));
        }
    }
}

public sealed class WikipediaArtworkClient(HttpClient http,IMetadataRequestGate gate,IMetadataRequestGate? downloadGate=null)
{
    public async Task<WikipediaImage?> FindAsync(string wikiTitle,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(wikiTitle)||wikiTitle.Length>500||wikiTitle.Contains('|')) return null;
        string url="https://en.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&redirects=1&prop=pageimages&piprop=name&pilicense=any&titles="+Uri.EscapeDataString(wikiTitle);
        using var page=await MetadataHttp.GetAsync(http,url,gate,ct);
        if(page is null||!page.RootElement.TryGetProperty("query",out var query)) return null;
        string? file=null;
        foreach(var item in query.GetProperty("pages").EnumerateArray())
            if(item.TryGetProperty("pageimage",out var image)) { file=image.GetString(); break; }
        if(string.IsNullOrWhiteSpace(file)) return null;
        url="https://en.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&prop=imageinfo&iiprop=url%7Cextmetadata&iiurlwidth=400&titles="+Uri.EscapeDataString("File:"+file);
        using var info=await MetadataHttp.GetAsync(http,url,gate,ct);
        if(info is null||!info.RootElement.TryGetProperty("query",out query)) return null;
        foreach(var item in query.GetProperty("pages").EnumerateArray())
        {
            if(!item.TryGetProperty("imageinfo",out var images)||images.GetArrayLength()==0) continue;
            var image=images[0]; string thumbnail=image.TryGetProperty("thumburl",out var thumb)?thumb.GetString()??"":"";
            string fileUrl=image.TryGetProperty("descriptionurl",out var description)?description.GetString()??"":"";
            if(!AllowedImageUrl(thumbnail)||!AllowedFileUrl(fileUrl)) return null;
            string Field(string key)
            {
                if(!image.TryGetProperty("extmetadata",out var metadata)||!metadata.TryGetProperty(key,out var field)||!field.TryGetProperty("value",out var value)) return "";
                string text=WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(value.GetString()??"", "<[^>]*>"," ")).Trim();
                return text[..Math.Min(text.Length,2000)];
            }
            return new("File:"+file,thumbnail,fileUrl,Field("Artist"),Field("LicenseShortName"));
        }
        return null;
    }
    public static bool AllowedImageUrl(string url)=>Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Host=="upload.wikimedia.org"&&uri.IsDefaultPort&&uri.UserInfo.Length==0;
    public static bool AllowedFileUrl(string url)=>Uri.TryCreate(url,UriKind.Absolute,out var uri)&&uri.Scheme=="https"&&uri.Host is "en.wikipedia.org" or "commons.wikimedia.org"&&uri.IsDefaultPort&&uri.UserInfo.Length==0;
    public async Task<(byte[] Bytes,string Extension)> DownloadAsync(WikipediaImage image,CancellationToken ct)
    {
        if(!AllowedImageUrl(image.ImageUrl)) throw new IOException("Unexpected Wikipedia image host.");
        await (downloadGate??gate).WaitAsync(ct);
        using var request=new HttpRequestMessage(HttpMethod.Get,image.ImageUrl);
        request.Headers.TryAddWithoutValidation("User-Agent","RetroHub/1.0 (personal game-library artwork; Wikimedia client)");
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if((int)response.StatusCode is 429 or 503) { gate.BackOff(response.Headers.RetryAfter?.Delta??TimeSpan.FromMinutes(5)); throw new IOException("Wikipedia requested a pause."); }
        response.EnsureSuccessStatusCode();
        if(!AllowedImageUrl(response.RequestMessage?.RequestUri?.AbsoluteUri??"")) throw new IOException("Unexpected image redirect.");
        var bytes=await MetadataHttp.ReadAsync(response.Content,4*1024*1024,ct);
        string mime=response.Content.Headers.ContentType?.MediaType??"";
        if(mime=="image/png"&&bytes.Length>8&&bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})) return(bytes,".png");
        if(mime=="image/jpeg"&&bytes.Length>3&&bytes[0]==255&&bytes[1]==216&&bytes[2]==255) return(bytes,".jpg");
        throw new IOException("Unsupported Wikipedia thumbnail format.");
    }
}
