using RetroHub.Sync;
using RetroHub.App;

using var catalog=Catalog.Open(":memory:","preview","preview");
int number=0;
foreach(var (title,genre) in new[]{("Driving game","Racing"),("Fighting game","Beat 'em up"),("Platform game","Platformer")})
{
    string id="wiki_"+(++number).ToString().PadLeft(24,'0');
    catalog.ImportOfflineWikipedia(new(id,title,title,"A game.","GameCube","","","","",genre,"","https://en.wikipedia.org/wiki/Example"));
    string? path=FallbackCovers.PathFor(new(id,title,"gamecube",false,"",false),catalog);
    if(path is null)throw new IOException("Cover renderer did not produce an image.");
    Console.WriteLine(genre+" · "+path);
}

namespace RetroHub.App
{
    // Preview-only cache location; the app uses MAUI's platform cache directory.
    static class FileSystem { public static string CacheDirectory=>Path.GetFullPath("native/build/genre-cover-preview"); }
}
