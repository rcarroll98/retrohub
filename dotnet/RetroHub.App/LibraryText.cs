using System.Runtime.InteropServices;
using RetroHub.Sync;

namespace RetroHub.App;

static class LibraryText
{
    public static LibraryEntry? FindRecent(Catalog? catalog, IReadOnlyList<LibraryEntry> games)
    {
        var id = RecentPlay.Id;
        if (id is null || catalog is null)
            return null;
        foreach (var game in games)
        {
            if (game.Id == id)
                return game;
        }
        if(catalog.UnifiedGame(id) is {} unified&&games.FirstOrDefault(g=>g.Id==unified.Id) is {} match)return match;
        RecentPlay.Forget(id);
        return null;
    }

    public static bool CanPlay(LibraryEntry game) =>
        game.Local && EmulatorChoice.For(game.SystemName, RuntimeInformation.ProcessArchitecture) is not null;

    public static string SystemLabel(string systemName)
    {
        switch (systemName.Trim().ToLowerInvariant())
        {
            case "gamecube":
            case "gc":
            case "gcm":
            case "dol":
            case "tgc":
                return "GameCube";
            case "wii":
            case "wbfs":
            case "rvz":
            case "wia":
            case "gcz":
            case "wad":
                return "Wii";
            case "ps2":
            case "iso":
            case "cso":
            case "chd":
                return "PlayStation 2";
            case "gba":
                return "GBA";
            case "psp":
            case "pbp":
                return "PlayStation Portable";
            case "xbox":
            case "xiso":
                return "Xbox";
            case "xbox360":
            case "xbox 360":
                return "Xbox 360";
            case "homebrew":
                return "Homebrew";
            default:
                return string.IsNullOrWhiteSpace(systemName) ? "System" : systemName.Trim();
        }
    }

    public static string ContinueEyebrow(LibraryEntry game) =>
        "Continue playing · " + SystemLabel(game.SystemName);

    public static string SaveLine(Catalog catalog, LibraryEntry game)
    {
        if (game.Conflict)
            return "Both save branches kept.";
        if (catalog.SingleTip(game.Id) is not null)
            return "Local save available";
        if (!game.Local)
            return game.Availability;
        return "No local save yet";
    }

    // Only art the app itself has stored. ROM folders are not scanned for box images.
    public static string? UnifiedCoverPath(string gameId,Catalog? catalog)
    {
        var path=CoverPath(gameId);
        if(path is not null||catalog is null)return path;
        return catalog.MatchingGameIds(gameId).Select(CoverPath).FirstOrDefault(p=>p is not null);
    }
    public static string? CoverPath(string gameId)
    {
        if (!Identifiers.IsId(gameId)) return null;
        try
        {
            var directory = Path.Combine(FileSystem.Current.AppDataDirectory, "covers");
            if (!Directory.Exists(directory))
                return null;
            foreach (var name in new[] { gameId + ".png", gameId + ".jpg", gameId + ".jpeg" })
            {
                var path = Path.Combine(directory, name);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 0 && info.Length <= 8 * 1024 * 1024)
                    return path;
            }
            if(Preferences.Get("wikipediaArtwork",true))
            foreach(string extension in new[]{".jpg",".png"})
            {
                string wiki=Path.Combine(directory,"wikipedia",gameId+extension); var wikiInfo=new FileInfo(wiki);
                if(wikiInfo.Exists&&wikiInfo.Length is >0 and <=4*1024*1024) return wiki;
            }
            string generated = Path.Combine(directory, "generated", gameId + ".png");
            var generatedInfo = new FileInfo(generated);
            if (generatedInfo.Exists && generatedInfo.Length is > 0 and <= 8 * 1024 * 1024) return generated;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        return null;
    }
    public static string? BannerPath(string gameId)
    {
        if (!Identifiers.IsId(gameId)) return null;
        string root=Path.Combine(FileSystem.Current.AppDataDirectory,"banners");
        try
        {
            foreach(string folder in new[]{root,Path.Combine(root,"generated")})
            foreach(string extension in new[]{".png",".jpg",".jpeg"})
            {
                string path=Path.Combine(folder,gameId+extension); var file=new FileInfo(path);
                if(file.Exists&&file.Length is >0 and <=16777216) return path;
            }
        }
        catch(IOException){} catch(UnauthorizedAccessException){}
        return null;
    }
    public static string ArtworkRevision(string id)
    {
        try { return string.Join(":",new[]{CoverPath(id),BannerPath(id)}.Select(p=>p is null?0:new FileInfo(p).LastWriteTimeUtc.Ticks)); }
        catch(IOException) { return ""; }
    }
}
