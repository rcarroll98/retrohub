using RetroHub.Sync;

namespace RetroHub.App;

public sealed partial class AppState
{
    public GameDownloads Downloads {get;}=new();
    public async Task<GameDownloadOperation> StartGameInstallAsync(string id)
    {
        await EnsureAsync();
        string hash=await Task.Run(()=>Catalog?.GameFileHash(id)??throw new IOException("Game is not in the shared library."));
        if(!Identifiers.IsSha256(hash))throw new IOException("The source device must finish indexing this game.");
        return Downloads.Start(hash,id,async(job,ct)=>
        {
            var storage=await Task.Run(()=>GameInstallStorage.Read(this,id),ct);
            ct.ThrowIfCancellationRequested();
            if(storage.Total>0&&storage.Free is {} free&&storage.Required>free)
                throw new IOException($"Not enough space. Free {InstallDisplay.Size(storage.Required-free)} more to install this game.");
            job.InitializeProgress(storage.Existing,storage.Total);
            job.SetMessage(storage.Existing>0?"Connecting · resuming the saved download…":"Connecting to the device holding this game…");
            await DownloadGameAsync(id,job,ct);
            LibraryChanged?.Invoke();
        });
    }
}
