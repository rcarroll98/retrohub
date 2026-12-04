namespace RetroHub.Sync;

public enum GameDownloadPhase { Queued,Running,Completed,Paused,Failed }
public sealed record GameDownloadSnapshot(string Key,string GameId,GameDownloadPhase Phase,InstallTransferSnapshot Progress,string? Message)
{
    public bool Active=>Phase is GameDownloadPhase.Queued or GameDownloadPhase.Running;
}

// Application-owned work. Views only observe snapshots; leaving a page never
// owns or cancels the transfer. A single writer also avoids overcommitting disk.
public sealed class GameDownloads : IAsyncDisposable
{
    readonly object gate=new();
    readonly Dictionary<string,GameDownloadOperation> jobs=new(StringComparer.Ordinal);
    readonly SemaphoreSlim slot=new(1,1);
    bool disposed;
    public GameDownloadOperation Start(string key,string gameId,Func<GameDownloadOperation,CancellationToken,Task> transfer)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(jobs.TryGetValue(key,out var existing)&&existing.Snapshot().Active)return existing;
            var job=new GameDownloadOperation(key,gameId);jobs[key]=job;
            job.Begin(slot,transfer);return job;
        }
    }
    public GameDownloadSnapshot? Snapshot(string? key)
    {
        lock(gate)return key is not null&&jobs.TryGetValue(key,out var job)?job.Snapshot():null;
    }
    public void Cancel(string? key)
    {
        GameDownloadOperation? job;lock(gate)job=key is not null&&jobs.TryGetValue(key,out var found)?found:null;
        job?.Cancel();
    }
    public async ValueTask DisposeAsync()
    {
        GameDownloadOperation[] active;
        lock(gate){if(disposed)return;disposed=true;active=jobs.Values.ToArray();}
        foreach(var job in active)job.Cancel();
        await Task.WhenAll(active.Select(j=>j.Completion));slot.Dispose();
    }
}

public sealed class GameDownloadOperation : IProgress<FileDownloadProgress>
{
    readonly object gate=new();
    readonly CancellationTokenSource work=new();
    readonly string key,gameId;
    GameDownloadPhase phase=GameDownloadPhase.Queued;
    InstallTransferProgress? meter=new(0,0);
    InstallTransferSnapshot frozen=new(0,0,0,0,null);
    string? message="Queued for download";
    internal GameDownloadOperation(string key,string gameId){this.key=key;this.gameId=gameId;}
    public Task Completion {get;private set;}=Task.CompletedTask;
    public GameDownloadSnapshot Snapshot(){lock(gate)return new(key,gameId,phase,meter?.Snapshot()??frozen,message);}
    public void InitializeProgress(long existing,long total){lock(gate)meter=new(existing,total);}
    public void SetMessage(string text){lock(gate)message=text;}
    public void Report(FileDownloadProgress progress){lock(gate){if(phase!=GameDownloadPhase.Running)return;meter?.Report(progress);message=null;}}
    public void Cancel()
    {
        lock(gate)if(phase is not (GameDownloadPhase.Queued or GameDownloadPhase.Running))return;
        try{work.Cancel();}catch(ObjectDisposedException){}
    }
    internal void Begin(SemaphoreSlim slot,Func<GameDownloadOperation,CancellationToken,Task> transfer)=>Completion=Task.Run(async()=>
    {
        bool entered=false;
        try
        {
            await slot.WaitAsync(work.Token);entered=true;
            lock(gate){phase=GameDownloadPhase.Running;message="Checking available storage…";}
            await transfer(this,work.Token);
            Finish(GameDownloadPhase.Completed,"Installed. Select PLAY to start.");
        }
        catch(OperationCanceledException){Finish(GameDownloadPhase.Paused,"Download paused. Select INSTALL to resume.");}
        catch(Exception ex){Finish(GameDownloadPhase.Failed,ex.Message);}
        finally{if(entered)slot.Release();work.Dispose();}
    });
    void Finish(GameDownloadPhase state,string text)
    {
        lock(gate)
        {
            frozen=meter?.Snapshot()??frozen;
            if(state==GameDownloadPhase.Completed)frozen=frozen with {Received=frozen.Total,Fraction=1};
            meter=null;phase=state;message=text;
        }
    }
}
