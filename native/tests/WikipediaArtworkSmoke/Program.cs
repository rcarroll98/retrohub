using RetroHub.Sync;

if(args.Length!=2) throw new ArgumentException("Usage: WikipediaArtworkSmoke <exact Wikipedia article title> <output file base path>");
using var catalog=Catalog.Open(":memory:","artwork-smoke","smoke");
using var http=new HttpClient(new SocketsHttpHandler { AllowAutoRedirect=false }) { Timeout=TimeSpan.FromSeconds(45) };
var client=new WikipediaArtworkClient(http,new CatalogMetadataGate(catalog,TimeSpan.FromMinutes(1)));
Console.WriteLine("Looking up article artwork; public requests are spaced one minute apart.");
var image=await client.FindAsync(args[0],CancellationToken.None);
if(image is null) { Console.WriteLine("No article artwork available; the app keeps its fallback."); return; }
Console.WriteLine($"Found {image.FileTitle} · {image.License}. Download queued.");
var download=await client.DownloadAsync(image,CancellationToken.None);
string path=Path.GetFullPath(args[1]+download.Extension); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
await File.WriteAllBytesAsync(path,download.Bytes);
Console.WriteLine($"Saved {download.Bytes.Length} bytes to {path}\nSource: {image.FileUrl}");
