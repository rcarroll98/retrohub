using RetroHub.Sync;

namespace RetroHub.App;

internal sealed record GameInstallStorage(long Total,long Existing,long? Free)
{
    public long Required=>InstallDisplay.Required(Total,Existing);
    public static GameInstallStorage Read(AppState state,string id)
    {
        var game=state.Catalog?.GameLocations().FirstOrDefault(g=>g.Id==id);
        long size=Math.Max(0,game?.Size??0),existing=0;
        if(game is not null&&Identifiers.IsSha256(game.RomHash)&&state.Files is {} files)
        {
            if(files.Contains(game.RomHash)){size=files.Length(game.RomHash);existing=size;}
            else
            {
                var partial=new FileInfo(files.PartialPath(game.RomHash));
                if(partial.Exists)existing=partial.Length;
            }
        }
        long? free=null;
        try
        {
#if ANDROID
            using var storage=new Android.OS.StatFs(FileSystem.AppDataDirectory);free=storage.AvailableBytes;
#else
            free=new DriveInfo(Path.GetPathRoot(FileSystem.AppDataDirectory)!).AvailableFreeSpace;
#endif
        }
        catch(Exception){} // Unknown free space must not be presented as zero.
        return new(size,existing,free);
    }
}
